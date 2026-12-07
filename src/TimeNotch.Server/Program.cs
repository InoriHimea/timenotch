// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Text.Json;
using System.Text.Json.Serialization;
using TimeNotch.Analyzers.BuiltIn;
using TimeNotch.Analyzers.BuiltIn.FFmpeg;
using TimeNotch.Connectors.BuiltIn;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.Delivery;
using TimeNotch.Core.Orchestration;
using TimeNotch.Core.PluginHost;
using TimeNotch.Metadata.Nfo;
using TimeNotch.Registry.GitHub;
using TimeNotch.Server;
using TimeNotch.Storage.BuiltIn;

var builder = WebApplication.CreateBuilder(args);

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")) &&
    string.IsNullOrWhiteSpace(builder.Configuration["urls"]) &&
    !args.Any(a => a.StartsWith("--urls", StringComparison.OrdinalIgnoreCase)))
{
    builder.WebHost.UseUrls("http://0.0.0.0:5180");
}

builder.Services.ConfigureHttpJsonOptions(opts =>
{
    opts.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    opts.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

builder.Services.AddCors(opts =>
{
    opts.AddDefaultPolicy(policy =>
        policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod());
});

builder.Services.AddHttpClient();

var dataDir = Environment.GetEnvironmentVariable("TIMENOTCH_DATA_DIR")
              ?? builder.Configuration["TimeNotch:DataDir"]
              ?? Path.Combine(Directory.GetCurrentDirectory(), "data");
Directory.CreateDirectory(dataDir);

var extPluginsDir = Path.Combine(dataDir, "plugins");
Directory.CreateDirectory(extPluginsDir);

var dataStorePlugin = DataStoreSelector.CreatePlugin(dataDir, builder.Configuration);

var secretProtector = new AesGcmSecretProtector(Path.Combine(dataDir, ".master.key"));
var pathRemapper = new BidirectionalPathRemapper();
var ffmpegProbe = new FFmpegMediaProbeService();

builder.Services.AddSingleton<ISecretProtector>(secretProtector);
builder.Services.AddSingleton<IPathRemapper>(pathRemapper);
builder.Services.AddSingleton(ffmpegProbe);
builder.Services.AddSingleton<BackgroundJobCoordinator>();

builder.Services.AddSingleton(sp =>
{
    var regLogger = sp.GetRequiredService<ILogger<TimeNotchPluginRegistry>>();
    var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
    var registry = new TimeNotchPluginRegistry(regLogger);

    // Dogfooding all 7 SPIs via the exact same plugin registration contract
    registry.LoadPlugin(dataStorePlugin);
    var activeStore = registry.DataStoreProviders[0];

    registry.LoadPlugin(new BuiltInStoragePlugin(secretProtector));
    registry.LoadPlugin(new NfoMetadataPlugin());
    registry.LoadPlugin(new BuiltInAnalyzersPlugin(ffmpegProbe, activeStore, () => httpFactory.CreateClient()));
    registry.LoadPlugin(new BuiltInConnectorsPlugin(secretProtector, () => httpFactory.CreateClient(), dataDir));
    registry.LoadPlugin(new GitHubRegistryPlugin(secretProtector, () => httpFactory.CreateClient()));
    registry.LoadPlugin(new BuiltInTriggersPlugin());

    var notifierLogger = sp.GetRequiredService<ILogger<ConfiguredMultiChannelNotifier>>();
    var notifier = new ConfiguredMultiChannelNotifier(activeStore, secretProtector, () => httpFactory.CreateClient(), notifierLogger);
    registry.LoadPlugin(new BuiltInNotificationsPlugin(notifier));

    // Load optional external .NET DLL & HTTP/JSON plugins from data/plugins
    registry.LoadExternalDirectory(extPluginsDir, () => httpFactory.CreateClient());

    return registry;
});

builder.Services.AddSingleton<IDataStoreProvider>(sp =>
    sp.GetRequiredService<TimeNotchPluginRegistry>().DataStoreProviders[0]);
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<TimeNotchPluginRegistry>().NotificationChannels
        .OfType<ConfiguredMultiChannelNotifier>()
        .First());

builder.Services.AddSingleton<TimeNotchEngine>();
builder.Services.AddSingleton<RealtimeIngestTracker>();
builder.Services.AddSingleton(sp => new OptionalAuthService(signingSeed: Path.Combine(dataDir, ".master.key")));
builder.Services.AddSingleton(sp => new MediaArtworkAndStreamService(
    dataDir,
    ffmpegProbe,
    () => sp.GetRequiredService<IHttpClientFactory>().CreateClient(),
    sp.GetRequiredService<ILogger<MediaArtworkAndStreamService>>()));
builder.Services.AddHostedService<QuietPeriodSchedulerHostedService>();
builder.Services.AddHostedService<MediaIngestWatcherHostedService>();
builder.Services.AddHostedService<IncrementalSweepSchedulerHostedService>();
builder.Services.AddHostedService<RegistryBatchSyncHostedService>();

var app = builder.Build();

// Initialize active data store (SQLite WAL / PostgreSQL)
var dataStore = app.Services.GetRequiredService<IDataStoreProvider>();
await dataStore.InitializeAsync();

var pluginRegistry = app.Services.GetRequiredService<TimeNotchPluginRegistry>();
var engine = app.Services.GetRequiredService<TimeNotchEngine>();
var artworkStreamService = app.Services.GetRequiredService<MediaArtworkAndStreamService>();
var jobCoordinator = app.Services.GetRequiredService<BackgroundJobCoordinator>();
var multiNotifier = app.Services.GetRequiredService<ConfiguredMultiChannelNotifier>();
var ingestTracker = app.Services.GetRequiredService<RealtimeIngestTracker>();
var authService = app.Services.GetRequiredService<OptionalAuthService>();

// ============================================================================
// Static Next.js Export Hosting (wwwroot/) — MUST run before UseRouting() so
// MapFallbackToFile("{*path:nonfile}") does not intercept /library/, /connections/, etc.
// ============================================================================

app.Use(async (context, next) =>
{
    var reqPath = context.Request.Path.Value;
    if (!string.IsNullOrEmpty(reqPath) &&
        !reqPath.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) &&
        !Path.HasExtension(reqPath))
    {
        var webRoot = app.Environment.WebRootPath;
        if (!string.IsNullOrWhiteSpace(webRoot))
        {
            var rel = reqPath.Trim('/');
            var candidateIndex = string.IsNullOrEmpty(rel)
                ? Path.Combine(webRoot, "index.html")
                : Path.Combine(webRoot, rel, "index.html");
            if (File.Exists(candidateIndex))
            {
                context.Request.Path = string.IsNullOrEmpty(rel)
                    ? "/index.html"
                    : $"/{rel}/index.html";
            }
        }
    }

    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();
app.UseCors();

// Optional zero-friction authentication middleware (disabled by default unless TIMENOTCH_ADMIN_PASSWORD or TIMENOTCH_API_KEY is set)
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? "";
    if (!authService.AuthRequired ||
        !path.StartsWith("/api/v1/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/api/v1/auth/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/api/v1/webhooks/", StringComparison.OrdinalIgnoreCase))
    {
        await next();
        return;
    }

    if (authService.IsRequestAuthenticated(context.Request))
    {
        await next();
        return;
    }

    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
    await context.Response.WriteAsJsonAsync(new
    {
        error = "需要登录或提供有效 API Key 才能访问 TimeNotch API。",
        authRequired = true,
        passwordLoginEnabled = authService.PasswordLoginEnabled,
        apiKeyEnabled = authService.ApiKeyEnabled
    });
});

// Lightweight unauthenticated health probe for Docker/Kubernetes HEALTHCHECK
app.MapGet("/healthz", () => Results.Ok(new { status = "ok", utc = DateTimeOffset.UtcNow }));

// ============================================================================
// REST API v1
// ============================================================================

var api = app.MapGroup("/api/v1");

// --- Optional Auth Endpoints ---

api.MapGet("/auth/status", (HttpRequest request) => Results.Ok(new
{
    authRequired = authService.AuthRequired,
    authenticated = authService.IsRequestAuthenticated(request),
    passwordLoginEnabled = authService.PasswordLoginEnabled,
    apiKeyEnabled = authService.ApiKeyEnabled,
    webhookSecretEnabled = authService.WebhookSecretEnabled
}));

api.MapPost("/auth/login", (AuthLoginDto dto, HttpResponse response) =>
{
    if (!authService.AuthRequired)
    {
        return Results.Ok(new { authenticated = true, authRequired = false });
    }

    if (!authService.PasswordLoginEnabled || !authService.VerifyAdminPassword(dto.Password))
    {
        return Results.Json(new { error = "管理员密码不正确。" }, statusCode: StatusCodes.Status401Unauthorized);
    }

    var token = authService.IssueSessionToken();
    response.Cookies.Append(OptionalAuthService.SessionCookieName, token, new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Path = "/",
        MaxAge = TimeSpan.FromDays(14)
    });
    return Results.Ok(new { authenticated = true, authRequired = true });
});

api.MapPost("/auth/logout", (HttpResponse response) =>
{
    response.Cookies.Delete(OptionalAuthService.SessionCookieName, new CookieOptions { Path = "/" });
    return Results.Ok(new { authenticated = false });
});

// --- Realtime Ingest & Incremental Sweep Status ---

api.MapGet("/ingest/status", () => Results.Ok(ingestTracker.Snapshot()));

api.MapPut("/ingest/sweep-schedule", async (SweepScheduleUpdateDto dto, CancellationToken ct) =>
{
    var minutes = dto.IncrementalSweepMinutes <= 0 ? 0 : Math.Clamp(dto.IncrementalSweepMinutes, 15, 10080);
    await dataStore.Settings.SetKeyValueAsync(IncrementalSweepSchedulerHostedService.SettingKey, minutes.ToString(), ct);
    ingestTracker.IncrementalSweepMinutes = minutes;
    ingestTracker.NextSweepUtc = minutes > 0 ? DateTimeOffset.UtcNow.AddMinutes(minutes) : null;
    return Results.Ok(new
    {
        incrementalSweepMinutes = minutes,
        nextSweepUtc = ingestTracker.NextSweepUtc
    });
});

api.MapPost("/ingest/trigger-path", (IngestPathTriggerDto dto) =>
{
    if (string.IsNullOrWhiteSpace(dto.Path))
    {
        return Results.BadRequest(new { error = "Path is required." });
    }

    var job = jobCoordinator.Enqueue(
        BackgroundJobKind.RealtimeIngest,
        $"即时处理: {Path.GetFileName(dto.Path)}",
        async (progress, ct) =>
        {
            var summary = await engine.ProcessIncomingFilePathsAsync([dto.Path], "手动即时入库", ct, progress.Report);
            ingestTracker.RecordRecentEvent("手动即时入库", summary);
            return new BackgroundJobWorkResult(
                $"即时处理完成：分析 {summary.AnalyzedFiles} 个文件，落库 {summary.CanonicalSegmentsSaved} 条时间轴，投射 {summary.ProjectedOperations} 次。",
                summary.Warnings);
        });
    return Results.Accepted($"/api/v1/jobs/{job.JobId}", job);
});

api.MapGet("/system/overview", async (CancellationToken ct) =>
{
    var series = await dataStore.MediaCatalog.ListSeriesAsync(ct);
    var files = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
    var segments = await dataStore.Segments.ListSegmentsAsync(ct: ct);
    var mounts = await dataStore.Settings.ListStorageMountsAsync(ct);
    var connectors = await dataStore.Settings.ListConnectorsAsync(ct);
    var journals = await dataStore.Projections.ListJournalsAsync(ct: ct);
    var persistedRegConfig = await dataStore.Settings.GetRegistryConfigAsync(ct);
    var resolvedRegistry = RegistryConfigResolver.Resolve(persistedRegConfig);
    var regConfig = resolvedRegistry.Config;
    var notifChannels = await NotificationSettingsStore.ListAsync(dataStore.Settings, ct);
    var ffmpegReady = await ffmpegProbe.IsAvailableAsync(ct);
    var registrySyncIntervalMinutes = resolvedRegistry.SyncIntervalMinutes;

    var byOrigin = Enum.GetValues<SegmentOriginKind>()
        .ToDictionary(
            o => o.ToString(),
            o => segments.Count(s => s.Provenance.OriginKind == o));

    var byKind = Enum.GetValues<SegmentKind>()
        .ToDictionary(
            k => k.ToString(),
            k => segments.Count(s => s.Kind == k));

    return Results.Ok(new
    {
        version = "1.0.4",
        license = "GNU AGPL-3.0",
        ffmpegAvailable = ffmpegReady,
        dataStorePlugin = dataStore.DisplayName,
        dataStoreId = dataStore.PluginId,
        supportedDataStores = new[] { "sqlite", "postgres" },
        registrySyncIntervalMinutes,
        counts = new
        {
            series = series.Count,
            files = files.Count,
            segments = segments.Count,
            verifiedSegments = segments.Count(s => s.Provenance.VerificationState == SegmentVerificationState.UserVerified),
            conflictedSegments = segments.Count(s => s.Provenance.VerificationState == SegmentVerificationState.Conflicted),
            mounts = mounts.Count,
            connectors = connectors.Count,
            plugins = pluginRegistry.Manifests.Count,
            notificationChannels = notifChannels.Count,
            webhookQueuePending = engine.WebhookQueue.PendingCount,
            activeJobs = jobCoordinator.ActiveCount
        },
        activeJob = jobCoordinator.GetActiveJob(),
        byOrigin,
        byKind,
        registry = new
        {
            regConfig.Enabled,
            regConfig.RepositoryOwner,
            regConfig.RepositoryName,
            regConfig.Branch,
            regConfig.PagesBaseUrl,
            hasAccessToken = resolvedRegistry.HasAccessToken,
            isOverriddenByEnv = resolvedRegistry.IsOverriddenByEnv,
            regConfig.LastSyncedCommitSha,
            regConfig.LastSyncedAtUtc
        },
        recentJournals = journals.Take(12)
    });
});

// --- Media Library & Provenance Workbench ---

api.MapGet("/series", async (CancellationToken ct) =>
    Results.Ok(await dataStore.MediaCatalog.ListSeriesAsync(ct)));

api.MapGet("/series/catalog", async (CancellationToken ct) =>
{
    var allSeries = await dataStore.MediaCatalog.ListSeriesAsync(ct);
    var allFiles = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
    var allSegments = await dataStore.Segments.ListSegmentsAsync(ct: ct);

    var filesBySeries = allFiles
        .Where(f => f.SeriesId.HasValue)
        .GroupBy(f => f.SeriesId!.Value)
        .ToDictionary(
            g => g.Key,
            g => g.OrderBy(x => x.SeasonNumber ?? 999).ThenBy(x => x.EpisodeNumber ?? 9999).ThenBy(x => x.Title).ToList());

    var segsByFile = allSegments
        .GroupBy(s => s.MediaFileId)
        .ToDictionary(g => g.Key, g => g.OrderBy(x => x.StartSeconds).ToList());

    var catalog = allSeries.Select(s =>
    {
        filesBySeries.TryGetValue(s.SeriesId, out var sFiles);
        sFiles ??= [];

        var seasonNumbers = sFiles
            .Where(f => f.SeasonNumber.HasValue)
            .Select(f => f.SeasonNumber!.Value)
            .Distinct()
            .OrderBy(n => n)
            .ToList();

        var totalSegs = 0;
        var verifiedSegs = 0;
        var conflictedSegs = 0;
        var coveredFiles = 0;
        var kindCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var origins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Guid? firstConflictedFileId = null;
        var latestTouch = s.UpdatedAtUtc;

        foreach (var f in sFiles)
        {
            if (f.LastWriteUtc > latestTouch) latestTouch = f.LastWriteUtc;
            if (f.LastAnalyzedUtc.HasValue && f.LastAnalyzedUtc.Value > latestTouch) latestTouch = f.LastAnalyzedUtc.Value;

            if (segsByFile.TryGetValue(f.MediaFileId, out var fSegs) && fSegs.Count > 0)
            {
                coveredFiles++;
                totalSegs += fSegs.Count;
                foreach (var seg in fSegs)
                {
                    if (seg.UpdatedAtUtc > latestTouch) latestTouch = seg.UpdatedAtUtc;
                    var k = seg.Kind.ToString();
                    kindCounts[k] = kindCounts.TryGetValue(k, out var c) ? c + 1 : 1;
                    origins.Add(seg.Provenance.OriginKind.ToString());
                    if (seg.Provenance.VerificationState == SegmentVerificationState.UserVerified)
                    {
                        verifiedSegs++;
                    }
                    else if (seg.Provenance.VerificationState == SegmentVerificationState.Conflicted)
                    {
                        conflictedSegs++;
                        firstConflictedFileId ??= f.MediaFileId;
                    }
                }
            }
        }

        var coveragePercent = sFiles.Count > 0 ? (int)Math.Round((double)coveredFiles / sFiles.Count * 100.0) : 0;

        return new
        {
            series = s,
            episodeCount = sFiles.Count,
            seasonNumbers,
            coveredEpisodeCount = coveredFiles,
            coveragePercent,
            totalSegmentCount = totalSegs,
            verifiedSegmentCount = verifiedSegs,
            conflictedSegmentCount = conflictedSegs,
            allEpisodesCovered = sFiles.Count > 0 && coveredFiles == sFiles.Count,
            allSegmentsVerified = totalSegs > 0 && verifiedSegs == totalSegs,
            segmentKindCounts = kindCounts,
            origins = origins.ToList(),
            firstFileId = sFiles.FirstOrDefault()?.MediaFileId,
            firstConflictedFileId,
            latestUpdatedUtc = latestTouch,
            posterUrl = $"/api/v1/series/{s.SeriesId}/poster",
            backdropUrl = $"/api/v1/series/{s.SeriesId}/backdrop",
            hasLocalPoster = artworkStreamService.HasLocalArtwork(s, ArtworkKind.Poster),
            hasLocalBackdrop = artworkStreamService.HasLocalArtwork(s, ArtworkKind.Backdrop),
            hasCustomPoster = artworkStreamService.HasCustomArtwork(s.SeriesId, ArtworkKind.Poster),
            hasCustomBackdrop = artworkStreamService.HasCustomArtwork(s.SeriesId, ArtworkKind.Backdrop)
        };
    })
    .OrderByDescending(x => x.latestUpdatedUtc)
    .ToList();

    return Results.Ok(catalog);
});

api.MapGet("/series/{seriesId:guid}/poster", async (Guid seriesId, bool? refresh, HttpResponse response, CancellationToken ct) =>
{
    var series = await dataStore.MediaCatalog.GetSeriesAsync(seriesId, ct);
    if (series is null) return Results.NotFound();

    var art = await artworkStreamService.ResolveSeriesArtworkAsync(series, ArtworkKind.Poster, refresh == true, ct);
    if (art is null) return Results.NotFound();

    response.Headers.CacheControl = refresh == true ? "no-cache" : "public, max-age=3600";
    return Results.File(art.FilePath, art.ContentType);
});

api.MapGet("/series/{seriesId:guid}/backdrop", async (Guid seriesId, bool? refresh, HttpResponse response, CancellationToken ct) =>
{
    var series = await dataStore.MediaCatalog.GetSeriesAsync(seriesId, ct);
    if (series is null) return Results.NotFound();

    var art = await artworkStreamService.ResolveSeriesArtworkAsync(series, ArtworkKind.Backdrop, refresh == true, ct)
              ?? await artworkStreamService.ResolveSeriesArtworkAsync(series, ArtworkKind.Poster, false, ct);
    if (art is null) return Results.NotFound();

    response.Headers.CacheControl = refresh == true ? "no-cache" : "public, max-age=3600";
    return Results.File(art.FilePath, art.ContentType);
});

api.MapPost("/series/{seriesId:guid}/artwork/refresh", async (Guid seriesId, CancellationToken ct) =>
{
    var series = await dataStore.MediaCatalog.GetSeriesAsync(seriesId, ct);
    if (series is null) return Results.NotFound();

    artworkStreamService.ClearSeriesArtworkCache(seriesId);
    var poster = await artworkStreamService.ResolveSeriesArtworkAsync(series, ArtworkKind.Poster, true, ct);
    var backdrop = await artworkStreamService.ResolveSeriesArtworkAsync(series, ArtworkKind.Backdrop, true, ct);

    return Results.Ok(new
    {
        refreshed = true,
        hasPoster = poster is not null,
        posterSource = poster?.Source,
        hasBackdrop = backdrop is not null,
        backdropSource = backdrop?.Source,
        hasCustomPoster = artworkStreamService.HasCustomArtwork(seriesId, ArtworkKind.Poster),
        hasCustomBackdrop = artworkStreamService.HasCustomArtwork(seriesId, ArtworkKind.Backdrop)
    });
});

api.MapPut("/series/{seriesId:guid}/metadata", async (Guid seriesId, SeriesMetadataUpdateDto dto, CancellationToken ct) =>
{
    var existing = await dataStore.MediaCatalog.GetSeriesAsync(seriesId, ct);
    if (existing is null) return Results.NotFound();

    var updated = existing with
    {
        Title = string.IsNullOrWhiteSpace(dto.Title) ? existing.Title : dto.Title.Trim(),
        OriginalTitle = dto.OriginalTitle is null ? existing.OriginalTitle : (string.IsNullOrWhiteSpace(dto.OriginalTitle) ? null : dto.OriginalTitle.Trim()),
        EnglishTitle = dto.EnglishTitle is null ? existing.EnglishTitle : (string.IsNullOrWhiteSpace(dto.EnglishTitle) ? null : dto.EnglishTitle.Trim()),
        Year = dto.Year ?? existing.Year,
        IsAnime = dto.IsAnime ?? existing.IsAnime,
        ProviderIds = dto.ProviderIds is null
            ? existing.ProviderIds
            : new ExternalProviderIds
            {
                TmdbId = TrimOrNull(dto.ProviderIds.TmdbId),
                TvdbId = TrimOrNull(dto.ProviderIds.TvdbId),
                ImdbId = TrimOrNull(dto.ProviderIds.ImdbId),
                AniListId = TrimOrNull(dto.ProviderIds.AniListId),
                MalId = TrimOrNull(dto.ProviderIds.MalId),
                AniDbId = TrimOrNull(dto.ProviderIds.AniDbId),
                BangumiId = TrimOrNull(dto.ProviderIds.BangumiId),
                TraktId = TrimOrNull(dto.ProviderIds.TraktId)
            },
        UpdatedAtUtc = DateTimeOffset.UtcNow
    };

    var saved = await dataStore.MediaCatalog.UpsertSeriesAsync(updated, ct);
    if (dto.RefreshArtwork == true)
    {
        artworkStreamService.ClearSeriesArtworkCache(seriesId);
        await artworkStreamService.ResolveSeriesArtworkAsync(saved, ArtworkKind.Poster, true, ct);
        await artworkStreamService.ResolveSeriesArtworkAsync(saved, ArtworkKind.Backdrop, true, ct);
    }

    return Results.Ok(saved);
});

api.MapPost("/series/{seriesId:guid}/artwork/custom", async (Guid seriesId, HttpRequest request, CancellationToken ct) =>
{
    var series = await dataStore.MediaCatalog.GetSeriesAsync(seriesId, ct);
    if (series is null) return Results.NotFound();

    try
    {
        if (request.HasFormContentType)
        {
            var form = await request.ReadFormAsync(ct);
            var kindStr = form["kind"].FirstOrDefault() ?? "poster";
            var kind = kindStr.Equals("backdrop", StringComparison.OrdinalIgnoreCase) ? ArtworkKind.Backdrop : ArtworkKind.Poster;
            var uploadedFile = form.Files.FirstOrDefault();
            if (uploadedFile is null || uploadedFile.Length == 0)
            {
                return Results.BadRequest(new { error = "请选择要上传的图片文件。" });
            }

            await using var ms = new MemoryStream();
            await uploadedFile.CopyToAsync(ms, ct);
            var saved = await artworkStreamService.SaveCustomSeriesArtworkAsync(
                seriesId,
                kind,
                ms.ToArray(),
                uploadedFile.ContentType ?? "image/jpeg",
                ct);
            return Results.Ok(new { saved = true, kind = kind.ToString().ToLowerInvariant(), source = saved.Source });
        }

        var dto = await request.ReadFromJsonAsync<CustomArtworkUrlDto>(ct);
        if (dto is null || string.IsNullOrWhiteSpace(dto.ImageUrl))
        {
            return Results.BadRequest(new { error = "请提供图片 URL 或上传图片文件。" });
        }

        var urlKind = string.Equals(dto.Kind, "backdrop", StringComparison.OrdinalIgnoreCase) ? ArtworkKind.Backdrop : ArtworkKind.Poster;
        var res = await artworkStreamService.SaveCustomSeriesArtworkFromUrlAsync(seriesId, urlKind, dto.ImageUrl, ct);
        return Results.Ok(new { saved = res is not null, kind = urlKind.ToString().ToLowerInvariant(), source = res?.Source });
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

api.MapDelete("/series/{seriesId:guid}/artwork/custom", async (Guid seriesId, string? kind, CancellationToken ct) =>
{
    var series = await dataStore.MediaCatalog.GetSeriesAsync(seriesId, ct);
    if (series is null) return Results.NotFound();

    ArtworkKind? parsed = kind?.ToLowerInvariant() switch
    {
        "poster" => ArtworkKind.Poster,
        "backdrop" => ArtworkKind.Backdrop,
        _ => null
    };
    artworkStreamService.ClearCustomSeriesArtwork(seriesId, parsed);
    return Results.Ok(new { cleared = true });
});

api.MapPost("/series/{seriesId:guid}/analyze", async (Guid seriesId, ScopedActionDto? dto, CancellationToken ct) =>
{
    var series = await dataStore.MediaCatalog.GetSeriesAsync(seriesId, ct);
    if (series is null) return Results.NotFound();

    var mode = dto?.Mode ?? ScanExecutionMode.RebuildAuto;
    var hasSeason = dto?.SeasonNumber.HasValue == true;
    var request = new ScanScopeRequest
    {
        Scope = hasSeason ? ScanScopeKind.Season : ScanScopeKind.Series,
        Mode = mode,
        SeriesId = seriesId,
        SeasonNumber = dto?.SeasonNumber,
        ImportEdlSeeds = dto?.ImportEdlSeeds ?? true,
        QueryCommunity = dto?.QueryCommunity ?? true,
        ProjectAfterScan = dto?.ProjectAfterScan ?? true,
        PreserveManualSegments = dto?.PreserveManualSegments ?? true
    };

    var label = hasSeason
        ? $"{series.Title} S{dto!.SeasonNumber!.Value:D2} ({DescribeModeShort(mode)})"
        : $"{series.Title} ({DescribeModeShort(mode)})";

    var job = jobCoordinator.Enqueue(
        BackgroundJobKind.ScanAndAnalyze,
        label,
        async (progress, runCt) =>
        {
            var summary = await engine.ScanAndAnalyzeScopedAsync(request, runCt, progress.Report);
            return new BackgroundJobWorkResult(
                $"完成：分析 {summary.AnalyzedFiles} 集（跳过未变更 {summary.SkippedUnchangedFiles} 集），落库 {summary.CanonicalSegmentsSaved} 条时间轴，投射 {summary.ProjectedOperations} 次。",
                summary.Warnings);
        });

    return Results.Accepted($"/api/v1/jobs/{job.JobId}", job);
});

api.MapPost("/series/{seriesId:guid}/project", async (Guid seriesId, ScopedProjectDto? dto, CancellationToken ct) =>
{
    var series = await dataStore.MediaCatalog.GetSeriesAsync(seriesId, ct);
    if (series is null) return Results.NotFound();

    var label = dto?.SeasonNumber.HasValue == true
        ? $"定向投射 {series.Title} S{dto.SeasonNumber.Value:D2}"
        : $"定向投射 {series.Title}";

    var job = jobCoordinator.Enqueue(
        BackgroundJobKind.ProjectAll,
        label,
        async (progress, runCt) =>
        {
            var summary = await engine.ProjectScopeAsync(seriesId, dto?.SeasonNumber, null, dto?.Force ?? true, runCt, progress.Report);
            return new BackgroundJobWorkResult(
                $"定向投射完成：处理 {summary.FilesProcessed} 集，成功 {summary.ProjectedOperations} 次" +
                (summary.FailedOperations > 0 ? $"（{summary.FailedOperations} 次失败）" : "") + "。");
        });

    return Results.Accepted($"/api/v1/jobs/{job.JobId}", job);
});

api.MapGet("/files", async (
    Guid? seriesId,
    SegmentOriginKind? origin,
    SegmentKind? kind,
    SegmentVerificationState? verification,
    string? q,
    CancellationToken ct) =>
{
    var files = await dataStore.MediaCatalog.ListMediaFilesAsync(seriesId, ct: ct);
    var segments = await dataStore.Segments.ListSegmentsAsync(seriesId: seriesId, ct: ct);
    var segsByFile = segments.GroupBy(s => s.MediaFileId).ToDictionary(g => g.Key, g => g.OrderBy(x => x.StartSeconds).ToList());

    var filtered = files.Where(f =>
    {
        if (!string.IsNullOrWhiteSpace(q))
        {
            var kw = q.Trim();
            var hit = f.Title.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                      (f.SeriesTitle?.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false) ||
                      f.RelativePath.Contains(kw, StringComparison.OrdinalIgnoreCase);
            if (!hit) return false;
        }

        segsByFile.TryGetValue(f.MediaFileId, out var fSegs);
        fSegs ??= [];

        if (origin.HasValue && !fSegs.Any(s => s.Provenance.OriginKind == origin.Value)) return false;
        if (kind.HasValue && !fSegs.Any(s => s.Kind == kind.Value)) return false;
        if (verification.HasValue && !fSegs.Any(s => s.Provenance.VerificationState == verification.Value)) return false;

        return true;
    }).Select(f =>
    {
        segsByFile.TryGetValue(f.MediaFileId, out var fSegs);
        fSegs ??= [];
        return new
        {
            file = f,
            segments = fSegs.Select(s => new
            {
                s.SegmentId,
                s.Kind,
                s.StartSeconds,
                s.EndSeconds,
                s.DurationMs,
                s.Provenance,
                badge = s.Provenance.ToBadgeLabel(),
                s.UpdatedAtUtc
            })
        };
    });

    return Results.Ok(filtered);
});

api.MapGet("/files/{mediaFileId:guid}", async (Guid mediaFileId, CancellationToken ct) =>
{
    var file = await dataStore.MediaCatalog.GetMediaFileAsync(mediaFileId, ct);
    if (file is null) return Results.NotFound();

    var series = file.SeriesId.HasValue ? await dataStore.MediaCatalog.GetSeriesAsync(file.SeriesId.Value, ct) : null;
    var segments = await dataStore.Segments.GetSegmentsForFileAsync(mediaFileId, ct);
    var candidates = await dataStore.Segments.GetCandidatesForFileAsync(mediaFileId, ct);
    var tombstones = await dataStore.Tombstones.ListTombstonesAsync(mediaFileId, ct);
    var connectors = await dataStore.Settings.ListConnectorsAsync(ct);
    var globalPolicy = await engine.GetGlobalDeliveryPolicyAsync(ct);

    var policyPreviews = connectors.Select(conn =>
    {
        var effectiveConn = DeliveryPolicyResolver.ApplyEffectivePolicy(conn, globalPolicy);
        return new
        {
            conn.ConnectorId,
            conn.Name,
            conn.PluginId,
            overrideGlobalPolicy = DeliveryPolicyResolver.IsOverridingGlobal(conn.Policy),
            projected = engine.PolicyPipeline.Transform(effectiveConn, series, file, segments)
        };
    });

    return Results.Ok(new
    {
        file,
        series,
        segments = segments.Select(s => new
        {
            s.SegmentId,
            s.Kind,
            s.StartSeconds,
            s.EndSeconds,
            s.DurationMs,
            s.Provenance,
            badge = s.Provenance.ToBadgeLabel(),
            s.UpdatedAtUtc
        }),
        candidates = candidates.Select(c => new
        {
            c.CandidateId,
            c.Kind,
            c.StartSeconds,
            c.EndSeconds,
            c.DurationMs,
            c.Provenance,
            badge = c.Provenance.ToBadgeLabel()
        }),
        tombstones,
        policyPreviews
    });
});

api.MapPut("/files/{mediaFileId:guid}/segments", async (
    Guid mediaFileId,
    ManualSegmentSaveDto body,
    CancellationToken ct) =>
{
    if (body.EndSeconds <= body.StartSeconds || body.StartSeconds < 0)
    {
        return Results.BadRequest(new { error = "EndSeconds must be greater than StartSeconds." });
    }

    var file = await dataStore.MediaCatalog.GetMediaFileAsync(mediaFileId, ct);
    if (file is null)
    {
        return Results.NotFound(new { error = $"MediaFile {mediaFileId} not found." });
    }

    var saved = await engine.SaveManualSegmentAsync(mediaFileId, body.Kind, body.StartSeconds, body.EndSeconds, ct);
    return Results.Ok(new
    {
        saved.SegmentId,
        saved.Kind,
        saved.StartSeconds,
        saved.EndSeconds,
        saved.Provenance,
        badge = saved.Provenance.ToBadgeLabel()
    });
});

api.MapDelete("/files/{mediaFileId:guid}/segments/{kind}", async (
    Guid mediaFileId,
    SegmentKind kind,
    CancellationToken ct) =>
{
    await engine.DeleteSegmentWithTombstoneAsync(mediaFileId, kind, "Deleted in Web Workbench", ct);
    return Results.Ok(new { deleted = true, mediaFileId, kind });
});

api.MapDelete("/files/{mediaFileId:guid}/tombstones/{kind}", async (
    Guid mediaFileId,
    SegmentKind kind,
    CancellationToken ct) =>
{
    await dataStore.Tombstones.RemoveTombstoneAsync(mediaFileId, kind, ct);
    return Results.Ok(new { cleared = true });
});

api.MapGet("/files/{mediaFileId:guid}/thumbnail", async (
    Guid mediaFileId,
    double t,
    CancellationToken ct) =>
{
    var file = await dataStore.MediaCatalog.GetMediaFileAsync(mediaFileId, ct);
    if (file is null) return Results.NotFound();

    var jpeg = await ffmpegProbe.ExtractThumbnailJpegAsync(file.CanonicalPath, t, 320, ct);
    if (jpeg is null) return Results.NotFound();

    return Results.File(jpeg, "image/jpeg");
});

api.MapGet("/files/{mediaFileId:guid}/still", async (
    Guid mediaFileId,
    HttpResponse response,
    CancellationToken ct) =>
{
    var file = await dataStore.MediaCatalog.GetMediaFileAsync(mediaFileId, ct);
    if (file is null) return Results.NotFound();

    var still = await artworkStreamService.ResolveEpisodeStillAsync(file, ct);
    if (still is null) return Results.NotFound();

    response.Headers.CacheControl = "public, max-age=86400";
    return Results.File(still.FilePath, still.ContentType);
});

api.MapGet("/files/{mediaFileId:guid}/playback-info", async (Guid mediaFileId, CancellationToken ct) =>
{
    var file = await dataStore.MediaCatalog.GetMediaFileAsync(mediaFileId, ct);
    if (file is null) return Results.NotFound();

    var info = await artworkStreamService.ProbePlaybackInfoAsync(file, ct);
    return Results.Ok(new
    {
        mediaFileId,
        info.FileExists,
        info.DirectPlay,
        info.CanRemuxVideoCopy,
        info.CanRemuxHevcCopy,
        info.CanCopyAudio,
        info.DurationSeconds,
        info.Width,
        info.Height,
        info.VideoCodec,
        info.AudioCodec,
        info.PixelFormat,
        info.HasAudio,
        info.HasSubtitles,
        audioTracks = info.AudioTracks ?? [],
        subtitleTracks = info.SubtitleTracks ?? [],
        streamUrl = $"/api/v1/files/{mediaFileId}/stream",
        subtitlesUrl = info.HasSubtitles ? $"/api/v1/files/{mediaFileId}/subtitles.vtt" : null
    });
});

api.MapGet("/files/{mediaFileId:guid}/stream", async (
    Guid mediaFileId,
    double? start,
    bool? transcode,
    bool? hevcCopy,
    int? audioTrack,
    HttpContext httpContext,
    CancellationToken ct) =>
{
    var file = await dataStore.MediaCatalog.GetMediaFileAsync(mediaFileId, ct);
    if (file is null || !File.Exists(file.CanonicalPath))
    {
        return Results.NotFound(new { error = "媒体文件不存在或挂载离线。" });
    }

    var info = await artworkStreamService.ProbePlaybackInfoAsync(file, ct);
    var requestingNonDefaultAudio = audioTrack.HasValue && audioTrack.Value > 0;
    if (info.DirectPlay && transcode != true && !requestingNonDefaultAudio && (start is null || start <= 0.01))
    {
        return Results.File(file.CanonicalPath, info.ContentType, enableRangeProcessing: true);
    }

    await artworkStreamService.StreamTranscodedMp4Async(
        file,
        start ?? 0,
        info,
        httpContext.Response,
        ct,
        audioOrderIndex: audioTrack,
        forceVideoTranscode: transcode == true,
        allowHevcCopy: hevcCopy == true);
    return Results.Empty;
});

api.MapGet("/files/{mediaFileId:guid}/subtitles.vtt", async (Guid mediaFileId, string? track, CancellationToken ct) =>
{
    var file = await dataStore.MediaCatalog.GetMediaFileAsync(mediaFileId, ct);
    if (file is null) return Results.NotFound();

    var vtt = await artworkStreamService.BuildWebVttAsync(file, ct, track);
    if (string.IsNullOrWhiteSpace(vtt)) return Results.NotFound();

    return Results.Text(vtt, "text/vtt; charset=utf-8");
});

api.MapPost("/files/{mediaFileId:guid}/analyze", async (Guid mediaFileId, ScopedActionDto? dto, CancellationToken ct) =>
{
    var file = await dataStore.MediaCatalog.GetMediaFileAsync(mediaFileId, ct);
    if (file is null) return Results.NotFound();

    var mode = dto?.Mode ?? ScanExecutionMode.RebuildAuto;
    var request = new ScanScopeRequest
    {
        Scope = ScanScopeKind.File,
        Mode = mode,
        MediaFileId = mediaFileId,
        ImportEdlSeeds = dto?.ImportEdlSeeds ?? true,
        QueryCommunity = dto?.QueryCommunity ?? true,
        ProjectAfterScan = dto?.ProjectAfterScan ?? true,
        PreserveManualSegments = dto?.PreserveManualSegments ?? true
    };

    var summary = await engine.ScanAndAnalyzeScopedAsync(request, ct);
    return Results.Ok(summary);
});

api.MapPost("/files/{mediaFileId:guid}/project", async (Guid mediaFileId, ScopedProjectDto? dto, CancellationToken ct) =>
{
    var file = await dataStore.MediaCatalog.GetMediaFileAsync(mediaFileId, ct);
    if (file is null) return Results.NotFound();

    var summary = await engine.ProjectScopeAsync(null, null, [mediaFileId], dto?.Force ?? true, ct);
    return Results.Ok(summary);
});

api.MapPost("/files/batch/verify", async (BatchVerifyDto dto, CancellationToken ct) =>
{
    if (dto.MediaFileIds is null || dto.MediaFileIds.Count == 0)
    {
        return Results.BadRequest(new { error = "请至少选择一个媒体文件。" });
    }

    var summary = await engine.BatchVerifyFilesAsync(dto.MediaFileIds, dto.Kinds, dto.ProjectAfter ?? true, ct);
    return Results.Ok(summary);
});

api.MapPost("/files/batch/project", (BatchProjectDto dto) =>
{
    if (dto.MediaFileIds is null || dto.MediaFileIds.Count == 0)
    {
        return Results.BadRequest(new { error = "请至少选择一个媒体文件。" });
    }

    var job = jobCoordinator.Enqueue(
        BackgroundJobKind.ProjectAll,
        $"批量定向投射 ({dto.MediaFileIds.Count} 集)",
        async (progress, runCt) =>
        {
            var summary = await engine.ProjectScopeAsync(null, null, dto.MediaFileIds, dto.Force ?? true, runCt, progress.Report);
            return new BackgroundJobWorkResult(
                $"批量投射完成：处理 {summary.FilesProcessed} 集，成功 {summary.ProjectedOperations} 次" +
                (summary.FailedOperations > 0 ? $"（{summary.FailedOperations} 次失败）" : "") + "。");
        });

    return Results.Accepted($"/api/v1/jobs/{job.JobId}", job);
});

api.MapPost("/files/batch/apply-template", async (BatchApplyTemplateDto dto, CancellationToken ct) =>
{
    if (dto.TargetMediaFileIds is null || dto.TargetMediaFileIds.Count == 0 || dto.Kinds is null || dto.Kinds.Count == 0)
    {
        return Results.BadRequest(new { error = "请选择目标单集及至少一种片段类型。" });
    }

    try
    {
        var summary = await engine.BatchApplySegmentTemplateAsync(
            dto.SourceMediaFileId,
            dto.TargetMediaFileIds,
            dto.Kinds,
            dto.RelativeTailForCredits ?? true,
            dto.OverwriteManual ?? false,
            dto.ProjectAfter ?? true,
            ct);
        return Results.Ok(summary);
    }
    catch (InvalidOperationException ex)
    {
        return Results.NotFound(new { error = ex.Message });
    }
});

// --- Storage Mounts & Manual Scan ---

api.MapGet("/mounts", async (CancellationToken ct) =>
{
    var mounts = await dataStore.Settings.ListStorageMountsAsync(ct);
    return Results.Ok(mounts.Select(m => m with
    {
        EncryptedCredentials = string.IsNullOrWhiteSpace(m.EncryptedCredentials) ? null : "***ENCRYPTED***"
    }));
});

api.MapPost("/mounts", async (StorageMountUpsertDto dto, CancellationToken ct) =>
{
    var existing = (await dataStore.Settings.ListStorageMountsAsync(ct))
        .FirstOrDefault(m => m.MountId == dto.MountId);

    var encryptedCreds = dto.ClearCredentials
        ? null
        : !string.IsNullOrWhiteSpace(dto.PlainCredentials) && dto.PlainCredentials != "***ENCRYPTED***"
            ? secretProtector.Protect(dto.PlainCredentials)
            : existing?.EncryptedCredentials;

    var mount = new StorageMountConfig
    {
        MountId = string.IsNullOrWhiteSpace(dto.MountId) ? Guid.NewGuid().ToString("N")[..12] : dto.MountId,
        Name = dto.Name,
        Kind = dto.Kind,
        SourceUriOrUnc = dto.SourceUriOrUnc,
        LocalMountPath = dto.LocalMountPath,
        EncryptedCredentials = encryptedCreds,
        ReadOnly = dto.ReadOnly,
        Enabled = dto.Enabled,
        PathMappings = dto.PathMappings ?? [],
        WatchEnabled = dto.WatchEnabled ?? existing?.WatchEnabled ?? true,
        WatchMode = dto.WatchMode ?? existing?.WatchMode ?? MountWatchMode.Auto,
        PollingIntervalSeconds = Math.Clamp(dto.PollingIntervalSeconds ?? existing?.PollingIntervalSeconds ?? 60, 10, 3600),
        IngestQuietPeriodSeconds = Math.Clamp(dto.IngestQuietPeriodSeconds ?? existing?.IngestQuietPeriodSeconds ?? 15, 2, 300)
    };

    await dataStore.Settings.UpsertStorageMountAsync(mount, ct);
    ingestTracker.NotifyMountsChanged();
    return Results.Ok(mount with { EncryptedCredentials = encryptedCreds is null ? null : "***ENCRYPTED***" });
});

api.MapDelete("/mounts/{mountId}", async (string mountId, CancellationToken ct) =>
{
    await dataStore.Settings.DeleteStorageMountAsync(mountId, ct);
    ingestTracker.NotifyMountsChanged();
    return Results.Ok(new { deleted = true });
});

api.MapPost("/mounts/scan", async (ScanTriggerDto? dto, CancellationToken ct) =>
{
    var request = ToScanScopeRequest(dto);
    var summary = await engine.ScanAndAnalyzeScopedAsync(request, ct);
    return Results.Ok(summary);
});

// --- Global Delivery Policy & Target Connectors ---

api.MapGet("/delivery-policy/global", async (CancellationToken ct) =>
{
    var policy = await engine.GetGlobalDeliveryPolicyAsync(ct);
    return Results.Ok(policy);
});

api.MapPut("/delivery-policy/global", async (GlobalDeliveryPolicySaveDto dto, CancellationToken ct) =>
{
    var saved = await engine.SaveGlobalDeliveryPolicyAsync(dto.Policy ?? new ConnectorDeliveryPolicy(), ct);
    BackgroundJobSnapshot? job = null;

    if (dto.ReprojectAll)
    {
        job = jobCoordinator.Enqueue(
            BackgroundJobKind.ProjectAll,
            "全局下发策略变更 · 全库重投射",
            async (progress, runCt) =>
            {
                var summary = await engine.ProjectScopeAsync(force: true, ct: runCt, onProgress: progress.Report);
                return new BackgroundJobWorkResult(
                    $"完成：处理 {summary.FilesProcessed} 集，成功投射 {summary.ProjectedOperations} 次" +
                    (summary.FailedOperations > 0 ? $"，失败 {summary.FailedOperations} 次。" : "。"),
                    []);
            });
    }

    return Results.Ok(new { policy = saved, job });
});

api.MapGet("/connectors", async (CancellationToken ct) =>
{
    var list = await dataStore.Settings.ListConnectorsAsync(ct);
    return Results.Ok(list.Select(c => c with
    {
        EncryptedAuthSecret = string.IsNullOrWhiteSpace(c.EncryptedAuthSecret) ? null : "***ENCRYPTED***",
        Policy = c.Policy with { OverrideGlobalPolicy = DeliveryPolicyResolver.IsOverridingGlobal(c.Policy) }
    }));
});

api.MapPost("/connectors", async (ConnectorUpsertDto dto, CancellationToken ct) =>
{
    var existing = (await dataStore.Settings.ListConnectorsAsync(ct))
        .FirstOrDefault(c => c.ConnectorId == dto.ConnectorId);

    var encryptedAuth = dto.ClearAuthSecret
        ? null
        : !string.IsNullOrWhiteSpace(dto.PlainAuthSecret) && dto.PlainAuthSecret != "***ENCRYPTED***"
            ? secretProtector.Protect(dto.PlainAuthSecret)
            : existing?.EncryptedAuthSecret;

    var config = new ConnectorInstanceConfig
    {
        ConnectorId = string.IsNullOrWhiteSpace(dto.ConnectorId) ? Guid.NewGuid().ToString("N")[..12] : dto.ConnectorId,
        PluginId = dto.PluginId,
        Name = dto.Name,
        BaseUrl = dto.BaseUrl,
        EncryptedAuthSecret = encryptedAuth,
        ProfileId = dto.ProfileId,
        Enabled = dto.Enabled,
        AutoProjectOnChange = dto.AutoProjectOnChange,
        Policy = dto.Policy ?? new ConnectorDeliveryPolicy(),
        ExtraSettings = dto.ExtraSettings ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    };

    await dataStore.Settings.UpsertConnectorAsync(config, ct);
    return Results.Ok(config with { EncryptedAuthSecret = encryptedAuth is null ? null : "***ENCRYPTED***" });
});

api.MapDelete("/connectors/{connectorId}", async (string connectorId, CancellationToken ct) =>
{
    await dataStore.Settings.DeleteConnectorAsync(connectorId, ct);
    return Results.Ok(new { deleted = true });
});

api.MapPost("/connectors/{connectorId}/test", async (string connectorId, CancellationToken ct) =>
{
    var config = (await dataStore.Settings.ListConnectorsAsync(ct))
        .FirstOrDefault(c => c.ConnectorId == connectorId);
    if (config is null) return Results.NotFound();

    var impl = pluginRegistry.SegmentConnectors.FirstOrDefault(
        c => c.PluginId.Equals(config.PluginId, StringComparison.OrdinalIgnoreCase));
    if (impl is null) return Results.BadRequest(new { error = $"Connector plugin {config.PluginId} not found." });

    return Results.Ok(await impl.TestConnectionAsync(config, ct));
});

api.MapPost("/connectors/project-all", async (CancellationToken ct) =>
{
    var summary = await engine.ProjectAllFilesAsync(ct);
    return Results.Ok(summary);
});

api.MapPost("/connectors/{connectorId}/pull-seeds", async (
    string connectorId,
    SeedPullRequestDto? dto,
    CancellationToken ct) =>
{
    try
    {
        var summary = await engine.PullSeedsFromConnectorAsync(connectorId, dto?.NormalizeOptions, ct);
        return Results.Ok(summary);
    }
    catch (InvalidOperationException ex)
    {
        return Results.NotFound(new { error = ex.Message });
    }
});

// --- Asynchronous Background Jobs & Live Progress (F-006) ---

api.MapGet("/jobs", (int? limit) =>
    Results.Ok(jobCoordinator.ListJobs(limit ?? 30)));

api.MapGet("/jobs/{jobId}", (string jobId) =>
{
    var job = jobCoordinator.GetJob(jobId);
    return job is null ? Results.NotFound(new { error = $"Job '{jobId}' not found." }) : Results.Ok(job);
});

api.MapPost("/jobs/{jobId}/cancel", (string jobId) =>
{
    var cancelled = jobCoordinator.CancelJob(jobId);
    return cancelled
        ? Results.Ok(new { cancelled = true, job = jobCoordinator.GetJob(jobId) })
        : Results.BadRequest(new { error = "任务不存在或已完成，无法取消。" });
});

api.MapPost("/jobs/scan", (ScanTriggerDto? dto) =>
{
    if (jobCoordinator.HasActiveJob(BackgroundJobKind.ScanAndAnalyze))
    {
        return Results.Accepted(value: jobCoordinator.GetActiveJob(BackgroundJobKind.ScanAndAnalyze));
    }

    var request = ToScanScopeRequest(dto);
    var scopeTag = request.Scope switch
    {
        ScanScopeKind.Mount => $"挂载 ({request.MountId})",
        ScanScopeKind.Series => "指定剧集",
        ScanScopeKind.Season => $"指定季 S{(request.SeasonNumber ?? 1):D2}",
        ScanScopeKind.File => "指定单集",
        ScanScopeKind.PathPrefix => "指定目录",
        _ => "全库"
    };
    var label = $"{scopeTag} · {DescribeModeShort(request.Mode)}";

    var job = jobCoordinator.Enqueue(
        BackgroundJobKind.ScanAndAnalyze,
        label,
        async (progress, ct) =>
        {
            var summary = await engine.ScanAndAnalyzeScopedAsync(request, ct, progress.Report);
            return new BackgroundJobWorkResult(
                $"{summary.ScopeDescription}完成：分析 {summary.AnalyzedFiles} 个文件（跳过未变更 {summary.SkippedUnchangedFiles} 个），仲裁保存 {summary.CanonicalSegmentsSaved} 条时间轴，完成 {summary.ProjectedOperations} 次投射。",
                summary.Warnings);
        });

    return Results.Accepted($"/api/v1/jobs/{job.JobId}", job);
});

api.MapPost("/jobs/project-all", () =>
{
    var job = jobCoordinator.Enqueue(
        BackgroundJobKind.ProjectAll,
        "强制全量多端重新下发",
        async (progress, ct) =>
        {
            var summary = await engine.ProjectAllFilesAsync(ct, progress.Report);
            return new BackgroundJobWorkResult(
                $"全量下发完成：处理 {summary.FilesProcessed} 个文件，完成 {summary.ProjectedOperations} 次投射" +
                (summary.FailedOperations > 0 ? $"（{summary.FailedOperations} 次失败）" : "") + "。");
        });

    return Results.Accepted($"/api/v1/jobs/{job.JobId}", job);
});

api.MapPost("/jobs/pull-seeds/{connectorId}", async (
    string connectorId,
    SeedPullRequestDto? dto,
    CancellationToken ct) =>
{
    var config = (await dataStore.Settings.ListConnectorsAsync(ct))
        .FirstOrDefault(c => c.ConnectorId == connectorId);
    if (config is null)
    {
        return Results.NotFound(new { error = $"Connector '{connectorId}' not found." });
    }

    var job = jobCoordinator.Enqueue(
        BackgroundJobKind.PullConnectorSeeds,
        $"从 {config.Name} 拉取存量种子",
        async (progress, runCt) =>
        {
            var summary = await engine.PullSeedsFromConnectorAsync(connectorId, dto?.NormalizeOptions, runCt, progress.Report);
            return new BackgroundJobWorkResult(
                $"拉取完成：检查 {summary.FilesChecked} 集，匹配 {summary.MatchedFiles} 集，导入 {summary.ImportedCandidates} 条候选，仲裁落库 {summary.CanonicalSegmentsSaved} 条时间轴。",
                summary.Warnings);
        });

    return Results.Accepted($"/api/v1/jobs/{job.JobId}", job);
});

api.MapPost("/jobs/registry-push", async (CancellationToken preCt) =>
{
    if (jobCoordinator.HasActiveJob(BackgroundJobKind.RegistryPush))
    {
        return Results.Accepted(value: jobCoordinator.GetActiveJob(BackgroundJobKind.RegistryPush));
    }

    var preResolved = RegistryConfigResolver.Resolve(await dataStore.Settings.GetRegistryConfigAsync(preCt));
    if (!preResolved.Config.Enabled)
    {
        return Results.BadRequest(new { error = "Git 中央库已被环境变量 TIMENOTCH_REGISTRY_ENABLED=false 禁用。" });
    }

    if (!preResolved.HasAccessToken)
    {
        return Results.BadRequest(new
        {
            error = "当前为开源中央库只读拉取模式；如需推送备份，请通过环境变量 TIMENOTCH_REGISTRY_TOKEN 提供 GitHub 访问令牌（并可通过 TIMENOTCH_REGISTRY_REPO 指定目标仓库）。"
        });
    }

    var job = jobCoordinator.Enqueue(
        BackgroundJobKind.RegistryPush,
        "手动推送 Git 静态中央库",
        async (progress, ct) =>
        {
            progress.Report("读取中央库配置与脱敏时间轴", 0, 2);
            var resolved = RegistryConfigResolver.Resolve(await dataStore.Settings.GetRegistryConfigAsync(ct));
            var cfg = resolved.Config;
            var provider = pluginRegistry.RegistrySyncProviders.FirstOrDefault(
                p => p.PluginId.Equals(cfg.ProviderPluginId, StringComparison.OrdinalIgnoreCase));
            if (provider is null)
            {
                return new BackgroundJobWorkResult("未找到已注册的中央库提供者插件。");
            }

            var allSeries = await dataStore.MediaCatalog.ListSeriesAsync(ct);
            var allFiles = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
            var allSegments = await dataStore.Segments.ListSegmentsAsync(ct: ct);
            progress.Report("推送单次原子 Git Trees Commit", 1, 2);

            var summary = await provider.PushSanitizedBatchAsync(cfg, allSeries, allFiles, allSegments, ct);
            if (summary.Pushed && !string.IsNullOrWhiteSpace(summary.CommitSha))
            {
                await dataStore.Settings.SaveRegistryConfigAsync(
                    RegistryConfigResolver.ScrubForPersistence(cfg) with
                    {
                        LastSyncedCommitSha = summary.CommitSha,
                        LastSyncedAtUtc = DateTimeOffset.UtcNow
                    }, ct);

                await engine.DispatchNotificationsAsync(
                    "registry_push",
                    "TimeNotch Git 中央库备份完成",
                    $"{summary.Message}（{summary.SeriesCount} 部剧集，{summary.UpdatedPaths.Count} 个脱敏文件）",
                    new Dictionary<string, string>
                    {
                        ["commitSha"] = summary.CommitSha,
                        ["seriesCount"] = summary.SeriesCount.ToString(),
                        ["fileCount"] = summary.UpdatedPaths.Count.ToString()
                    },
                    ct);
            }

            progress.Report("中央库同步完成", 2, 2);
            return new BackgroundJobWorkResult(
                summary.Pushed
                    ? $"{summary.Message}（{summary.SeriesCount} 部剧集，{summary.UpdatedPaths.Count} 个脱敏文件）"
                    : summary.Message);
        });

    return Results.Accepted($"/api/v1/jobs/{job.JobId}", job);
});

// --- Outbound Notification Channels (Gotify / Discord / Generic Webhook — F-008) ---

api.MapGet("/notifications", async (CancellationToken ct) =>
{
    var list = await NotificationSettingsStore.ListAsync(dataStore.Settings, ct);
    return Results.Ok(list.Select(c => c with
    {
        EncryptedToken = string.IsNullOrWhiteSpace(c.EncryptedToken) ? null : "***ENCRYPTED***"
    }));
});

api.MapPost("/notifications", async (NotificationChannelUpsertDto dto, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(dto.Name) || string.IsNullOrWhiteSpace(dto.EndpointUrl))
    {
        return Results.BadRequest(new { error = "通道名称与目标 URL 不能为空。" });
    }

    var list = await NotificationSettingsStore.ListAsync(dataStore.Settings, ct);
    var existing = list.FirstOrDefault(c => c.ChannelId == dto.ChannelId);

    var encryptedToken = dto.ClearToken
        ? null
        : !string.IsNullOrWhiteSpace(dto.PlainToken) && dto.PlainToken != "***ENCRYPTED***"
            ? secretProtector.Protect(dto.PlainToken)
            : existing?.EncryptedToken;

    var channel = new NotificationChannelConfig
    {
        ChannelId = string.IsNullOrWhiteSpace(dto.ChannelId) ? Guid.NewGuid().ToString("N")[..12] : dto.ChannelId,
        Name = dto.Name.Trim(),
        Kind = dto.Kind,
        EndpointUrl = dto.EndpointUrl.Trim(),
        EncryptedToken = encryptedToken,
        Enabled = dto.Enabled,
        NotifyOnScanComplete = dto.NotifyOnScanComplete,
        NotifyOnConflicts = dto.NotifyOnConflicts,
        NotifyOnProjectionError = dto.NotifyOnProjectionError,
        NotifyOnRegistryPush = dto.NotifyOnRegistryPush
    };

    list.RemoveAll(c => c.ChannelId == channel.ChannelId);
    list.Add(channel);
    await NotificationSettingsStore.SaveAsync(dataStore.Settings, list, ct);

    return Results.Ok(channel with { EncryptedToken = encryptedToken is null ? null : "***ENCRYPTED***" });
});

api.MapDelete("/notifications/{channelId}", async (string channelId, CancellationToken ct) =>
{
    var list = await NotificationSettingsStore.ListAsync(dataStore.Settings, ct);
    list.RemoveAll(c => c.ChannelId == channelId);
    await NotificationSettingsStore.SaveAsync(dataStore.Settings, list, ct);
    return Results.Ok(new { deleted = true });
});

api.MapPost("/notifications/{channelId}/test", async (string channelId, CancellationToken ct) =>
{
    var list = await NotificationSettingsStore.ListAsync(dataStore.Settings, ct);
    var ch = list.FirstOrDefault(c => c.ChannelId == channelId);
    if (ch is null)
    {
        return Results.NotFound(new { error = "通知通道不存在。" });
    }

    var (sent, message) = await multiNotifier.SendTestAsync(ch, ct);
    return Results.Ok(new { sent, message });
});

api.MapGet("/journals", async (
    string? connectorId,
    Guid? mediaFileId,
    ProjectionStatus? status,
    int? limit,
    CancellationToken ct) =>
{
    var list = await dataStore.Projections.ListJournalsAsync(connectorId, mediaFileId, ct);
    IEnumerable<ProjectionJournalEntry> filtered = list;
    if (status.HasValue)
    {
        filtered = filtered.Where(j => j.Status == status.Value);
    }

    if (limit is > 0)
    {
        filtered = filtered.Take(Math.Clamp(limit.Value, 1, 1000));
    }

    return Results.Ok(filtered.ToList());
});

// --- Central Git + GitHub Pages Registry (Built-in Open-Source Default + Env Overrides) ---

api.MapGet("/registry/config", async (CancellationToken ct) =>
{
    var persisted = await dataStore.Settings.GetRegistryConfigAsync(ct);
    var resolved = RegistryConfigResolver.Resolve(persisted);
    var cfg = resolved.Config;
    return Results.Ok(new
    {
        cfg.ProviderPluginId,
        cfg.RepositoryOwner,
        cfg.RepositoryName,
        cfg.Branch,
        cfg.PagesBaseUrl,
        cfg.Enabled,
        cfg.AutoPullBeforeLocalAnalysis,
        cfg.AutoPushBatch,
        cfg.AllowedPushOrigins,
        cfg.MinConfidenceToPush,
        cfg.DurationToleranceMs,
        cfg.LastSyncedCommitSha,
        cfg.LastSyncedAtUtc,
        hasAccessToken = resolved.HasAccessToken,
        isOverriddenByEnv = resolved.IsOverriddenByEnv,
        activeEnvOverrides = resolved.ActiveEnvOverrides,
        syncIntervalMinutes = resolved.SyncIntervalMinutes,
        managedByEnvironment = true,
        defaultRepository = $"{RegistrySyncConfig.DefaultRepositoryOwner}/{RegistrySyncConfig.DefaultRepositoryName}",
        defaultPagesBaseUrl = RegistrySyncConfig.DefaultPagesBaseUrl
    });
});

api.MapPut("/registry/config", () => Results.Json(
    new
    {
        error = "Git 中央库已内置默认开源仓库（InoriHimea/timenotch-registry），无需在界面配置；如需替换或授权推送，请通过 TIMENOTCH_REGISTRY_* 环境变量修改。"
    },
    statusCode: StatusCodes.Status405MethodNotAllowed));

api.MapPost("/registry/preview", async (CancellationToken ct) =>
{
    var cfg = RegistryConfigResolver.Resolve(await dataStore.Settings.GetRegistryConfigAsync(ct)).Config;
    var provider = pluginRegistry.RegistrySyncProviders.FirstOrDefault(
        p => p.PluginId.Equals(cfg.ProviderPluginId, StringComparison.OrdinalIgnoreCase));
    if (provider is null) return Results.BadRequest(new { error = "Registry provider plugin not found." });

    var allSeries = await dataStore.MediaCatalog.ListSeriesAsync(ct);
    var allFiles = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
    var allSegments = await dataStore.Segments.ListSegmentsAsync(ct: ct);
    var packs = provider.BuildSanitizedPacks(cfg, allSeries, allFiles, allSegments);
    return Results.Ok(new { packCount = packs.Count, packs = packs.Take(20) });
});

api.MapPost("/registry/push", async (CancellationToken ct) =>
{
    var resolved = RegistryConfigResolver.Resolve(await dataStore.Settings.GetRegistryConfigAsync(ct));
    var cfg = resolved.Config;
    if (!cfg.Enabled)
    {
        return Results.BadRequest(new { error = "Git 中央库已被环境变量 TIMENOTCH_REGISTRY_ENABLED=false 禁用。" });
    }

    if (!resolved.HasAccessToken)
    {
        return Results.BadRequest(new
        {
            error = "当前为只读拉取模式；如需推送备份，请通过环境变量 TIMENOTCH_REGISTRY_TOKEN 提供 GitHub 访问令牌。"
        });
    }

    var provider = pluginRegistry.RegistrySyncProviders.FirstOrDefault(
        p => p.PluginId.Equals(cfg.ProviderPluginId, StringComparison.OrdinalIgnoreCase));
    if (provider is null) return Results.BadRequest(new { error = "Registry provider plugin not found." });

    var allSeries = await dataStore.MediaCatalog.ListSeriesAsync(ct);
    var allFiles = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
    var allSegments = await dataStore.Segments.ListSegmentsAsync(ct: ct);
    var summary = await provider.PushSanitizedBatchAsync(cfg, allSeries, allFiles, allSegments, ct);

    if (summary.Pushed && !string.IsNullOrWhiteSpace(summary.CommitSha))
    {
        await dataStore.Settings.SaveRegistryConfigAsync(
            RegistryConfigResolver.ScrubForPersistence(cfg) with
            {
                LastSyncedCommitSha = summary.CommitSha,
                LastSyncedAtUtc = DateTimeOffset.UtcNow
            }, ct);

        await engine.DispatchNotificationsAsync(
            "registry_push",
            "TimeNotch Git 中央库备份完成",
            $"{summary.Message}（{summary.SeriesCount} 部剧集，{summary.UpdatedPaths.Count} 个脱敏文件）",
            new Dictionary<string, string>
            {
                ["commitSha"] = summary.CommitSha,
                ["seriesCount"] = summary.SeriesCount.ToString()
            },
            ct);
    }

    return Results.Ok(summary);
});

// --- Plugins & Open Source Notices ---

api.MapGet("/plugins", () => Results.Ok(new
{
    manifests = pluginRegistry.Manifests,
    connectors = pluginRegistry.SegmentConnectors.Select(c => new { c.PluginId, c.DisplayName }),
    analyzers = pluginRegistry.SegmentAnalyzers.Select(a => new { a.PluginId, a.ExecutionOrder, a.SupportedKinds }),
    communitySources = pluginRegistry.CommunitySources.Select(s => new { s.PluginId, s.Priority }),
    metadataProviders = pluginRegistry.MetadataProviders.Select(m => new { m.PluginId, m.Priority }),
    storageBackends = pluginRegistry.StorageBackends.Select(b => new { b.PluginId, b.SupportedKind }),
    notificationChannels = pluginRegistry.NotificationChannels.Select(n => new { n.PluginId })
}));

api.MapPost("/plugins/http-register", async (PluginManifest manifest, IHttpClientFactory httpFactory, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(manifest.Id) || string.IsNullOrWhiteSpace(manifest.Name))
    {
        return Results.BadRequest(new { error = "插件 ID 与名称不能为空。" });
    }

    if (string.IsNullOrWhiteSpace(manifest.EndpointUrl) ||
        !Uri.TryCreate(manifest.EndpointUrl.Trim(), UriKind.Absolute, out var uri) ||
        (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
    {
        return Results.BadRequest(new { error = "EndpointUrl 必须是有效的 http:// 或 https:// 地址。" });
    }

    if (manifest.Axes is null || manifest.Axes.Count == 0)
    {
        return Results.BadRequest(new { error = "请至少选择一个扩展轴（SegmentConnector 或 NotificationChannel）。" });
    }

    var unsupportedAxes = manifest.Axes
        .Where(a => a is not (PluginExtensionAxis.SegmentConnector or PluginExtensionAxis.NotificationChannel))
        .ToList();
    if (unsupportedAxes.Count > 0)
    {
        return Results.BadRequest(new
        {
            error = $"HTTP/JSON 跨语言插件目前仅支持 SegmentConnector 与 NotificationChannel 扩展轴，不支持：{string.Join(", ", unsupportedAxes)}。"
        });
    }

    var normalized = manifest with
    {
        Id = manifest.Id.Trim(),
        Name = manifest.Name.Trim(),
        Version = string.IsNullOrWhiteSpace(manifest.Version) ? "1.0.0" : manifest.Version.Trim(),
        EndpointUrl = manifest.EndpointUrl.Trim(),
        RuntimeMode = PluginRuntimeMode.HttpJsonRpc
    };

    if (!pluginRegistry.RegisterHttpJsonPlugin(normalized, () => httpFactory.CreateClient()))
    {
        return Results.Conflict(new { error = $"插件 ID「{normalized.Id}」已存在，请先注销或更换 ID。" });
    }

    var safeFileName = SanitizePluginFileName(normalized.Id);
    var manifestPath = Path.Combine(extPluginsDir, $"{safeFileName}.plugin.json");
    var json = JsonSerializer.Serialize(normalized, TimeNotchPluginRegistry.PluginJsonOptions);
    await File.WriteAllTextAsync(manifestPath, json, ct);

    return Results.Ok(normalized);
});

api.MapDelete("/plugins/http-register/{pluginId}", (string pluginId) =>
{
    var removed = pluginRegistry.UnregisterHttpJsonPlugin(pluginId);
    if (!removed)
    {
        return Results.NotFound(new { error = $"未找到可注销的外部 HTTP/JSON 插件「{pluginId}」（内置插件不可注销）。" });
    }

    var safeFileName = SanitizePluginFileName(pluginId);
    var manifestPath = Path.Combine(extPluginsDir, $"{safeFileName}.plugin.json");
    if (File.Exists(manifestPath))
    {
        File.Delete(manifestPath);
    }

    return Results.Ok(new { unregistered = true, pluginId });
});

static string SanitizePluginFileName(string id)
{
    var chars = id.Trim().Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_').ToArray();
    return new string(chars);
}

api.MapGet("/about/notices", () => Results.Ok(new
{
    project = "TimeNotch",
    license = "GNU Affero General Public License v3.0 (AGPL-3.0-or-later)",
    gplSection13Notice = "Incorporates and decouples media analysis algorithms and community lookup logic from intro-skipper (GPL-3.0) under Section 13 of GNU GPLv3 / AGPLv3, preserving all upstream copyright notices.",
    upstreamProjects = new[]
    {
        new { name = "intro-skipper/intro-skipper", license = "GPL-3.0 (combined via Sec. 13)", url = "https://github.com/intro-skipper/intro-skipper", role = "Chromaprint audio fingerprint, keyframe credits/cards, blackframe, chapter & subtitle analyzer foundations" },
        new { name = "InoriHimea/intro-skipper", license = "GPL-3.0 (combined via Sec. 13)", url = "https://github.com/InoriHimea/intro-skipper", role = "CJK anime preview regexes, AniSkip + ARM multi-season MAL mapping, OutroTailBuffer & .edl enhancements" },
        new { name = "CrossWatch (cenodude/CrossWatch)", license = "MIT", url = "https://github.com/cenodude/CrossWatch", role = "Standalone multi-server star-topology hub & sync journal architectural inspiration" },
        new { name = "Jellyfin", license = "GPL-2.0 / GPL-3.0", url = "https://github.com/jellyfin/jellyfin", role = "HTTP REST /MediaSegments & /MediaSegmentsApi interoperability" },
        new { name = "Silo & Tofa", license = "HTTP API Interoperability", url = "", role = "HTTP REST /api/v2/markers & /api/v1/media/.../quickview/segments interoperability" },
        new { name = "tinyMediaManager & Kodi NFO", license = "Apache-2.0", url = "https://www.tinymediamanager.org/", role = "Standard tvshow.nfo & <episode>.nfo XML schema compatibility" },
        new { name = "FFmpeg & Chromaprint", license = "LGPL-2.1+ / GPL-2.0+ / MIT", url = "https://ffmpeg.org/", role = "External CLI media probing, audio fingerprinting & keyframe visual trait extraction" },
        new { name = "AniSkip / TheIntroDB / IntroDB / ARM", license = "Community APIs", url = "https://arm.haglund.dev/", role = "Optional third-party community timestamp lookup & cross-platform anime ID mapping" }
    }
}));

// --- Inbound Quiet-Period Webhooks ---

api.MapGet("/webhooks/queue", () => Results.Ok(new
{
    quietPeriodSeconds = engine.WebhookQueue.QuietPeriod.TotalSeconds,
    pendingCount = engine.WebhookQueue.PendingCount,
    items = engine.WebhookQueue.SnapshotPending()
}));

api.MapPost("/webhooks/{source}", async (string source, HttpRequest request, CancellationToken ct) =>
{
    if (!authService.VerifyWebhookSecret(request))
    {
        return Results.Json(new { error = "Webhook Secret 校验失败（请检查 ?secret= 或 X-TimeNotch-Secret）。" }, statusCode: StatusCodes.Status401Unauthorized);
    }

    using var reader = new StreamReader(request.Body);
    var body = await reader.ReadToEndAsync(ct);

    InboundTriggerEvent? parsed = null;
    foreach (var triggerPlugin in pluginRegistry.TriggerSources)
    {
        parsed = triggerPlugin.ParseWebhookPayload(source, body);
        if (parsed is not null) break;
    }

    parsed ??= new InboundTriggerEvent(source, "GenericPing", null, null, DateTimeOffset.UtcNow);
    var queued = engine.WebhookQueue.Enqueue(parsed);
    return Results.Accepted(value: new
    {
        queued = true,
        queued.Key,
        queued.ReadyAtUtc,
        quietPeriodSeconds = engine.WebhookQueue.QuietPeriod.TotalSeconds
    });
});

// Return 204 for legacy /favicon.ico requests when browsers also probe alongside SVG icon
app.MapGet("/favicon.ico", () => Results.NoContent());
app.MapFallbackToFile("index.html");

app.Run();

static string? TrimOrNull(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

static string DescribeModeShort(ScanExecutionMode mode) => mode switch
{
    ScanExecutionMode.Incremental => "增量补齐",
    ScanExecutionMode.RebuildAuto => "重建自动片段",
    ScanExecutionMode.RebuildAll => "彻底重建",
    _ => "扫描"
};

static ScanScopeRequest ToScanScopeRequest(ScanTriggerDto? dto)
{
    if (dto is null)
    {
        return new ScanScopeRequest();
    }

    var inferredScope = dto.Scope ?? (
        dto.MediaFileId.HasValue ? ScanScopeKind.File :
        dto.SeriesId.HasValue && dto.SeasonNumber.HasValue ? ScanScopeKind.Season :
        dto.SeriesId.HasValue ? ScanScopeKind.Series :
        !string.IsNullOrWhiteSpace(dto.PathPrefix) ? ScanScopeKind.PathPrefix :
        !string.IsNullOrWhiteSpace(dto.MountId) ? ScanScopeKind.Mount :
        ScanScopeKind.AllMounts);

    return new ScanScopeRequest
    {
        Scope = inferredScope,
        Mode = dto.Mode ?? ScanExecutionMode.Incremental,
        MountId = dto.MountId,
        SeriesId = dto.SeriesId,
        SeasonNumber = dto.SeasonNumber,
        MediaFileId = dto.MediaFileId,
        PathPrefix = dto.PathPrefix,
        ImportEdlSeeds = dto.ImportEdlSeeds,
        QueryCommunity = dto.QueryCommunity,
        ProjectAfterScan = dto.ProjectAfterScan,
        PreserveManualSegments = dto.PreserveManualSegments,
        EdlOptions = dto.EdlOptions
    };
}

// ============================================================================
// Request DTOs
// ============================================================================

public sealed record AuthLoginDto(string Password);

public sealed record SweepScheduleUpdateDto(int IncrementalSweepMinutes);

public sealed record IngestPathTriggerDto(string Path);

public sealed record CustomArtworkUrlDto(string Kind, string ImageUrl);

public sealed record SeriesMetadataUpdateDto(
    string? Title,
    string? OriginalTitle,
    string? EnglishTitle,
    int? Year,
    bool? IsAnime,
    ExternalProviderIds? ProviderIds,
    bool? RefreshArtwork = true);

public sealed record ScopedActionDto(
    int? SeasonNumber = null,
    ScanExecutionMode? Mode = null,
    bool? ImportEdlSeeds = null,
    bool? QueryCommunity = null,
    bool? ProjectAfterScan = null,
    bool? PreserveManualSegments = null);

public sealed record ScopedProjectDto(
    int? SeasonNumber = null,
    bool? Force = true);

public sealed record BatchVerifyDto(
    List<Guid> MediaFileIds,
    List<SegmentKind>? Kinds = null,
    bool? ProjectAfter = true);

public sealed record BatchProjectDto(
    List<Guid> MediaFileIds,
    bool? Force = true);

public sealed record BatchApplyTemplateDto(
    Guid SourceMediaFileId,
    List<Guid> TargetMediaFileIds,
    List<SegmentKind> Kinds,
    bool? RelativeTailForCredits = true,
    bool? OverwriteManual = false,
    bool? ProjectAfter = true);

public sealed record ManualSegmentSaveDto(
    SegmentKind Kind,
    double StartSeconds,
    double EndSeconds);

public sealed record StorageMountUpsertDto(
    string? MountId,
    string Name,
    StorageKind Kind,
    string? SourceUriOrUnc,
    string LocalMountPath,
    string? PlainCredentials,
    bool ReadOnly,
    bool Enabled,
    List<PathPrefixMapping>? PathMappings,
    bool ClearCredentials = false,
    bool? WatchEnabled = null,
    MountWatchMode? WatchMode = null,
    int? PollingIntervalSeconds = null,
    int? IngestQuietPeriodSeconds = null);

public sealed record ScanTriggerDto(
    string? MountId = null,
    bool ImportEdlSeeds = true,
    bool QueryCommunity = true,
    EdlImportOptions? EdlOptions = null,
    ScanScopeKind? Scope = null,
    ScanExecutionMode? Mode = null,
    Guid? SeriesId = null,
    int? SeasonNumber = null,
    Guid? MediaFileId = null,
    string? PathPrefix = null,
    bool ProjectAfterScan = true,
    bool PreserveManualSegments = true);

public sealed record GlobalDeliveryPolicySaveDto(
    ConnectorDeliveryPolicy? Policy,
    bool ReprojectAll = false);

public sealed record ConnectorUpsertDto(
    string? ConnectorId,
    string PluginId,
    string Name,
    string? BaseUrl,
    string? PlainAuthSecret,
    string? ProfileId,
    bool Enabled,
    bool AutoProjectOnChange,
    ConnectorDeliveryPolicy? Policy,
    Dictionary<string, string>? ExtraSettings,
    bool ClearAuthSecret = false);

public sealed record SeedPullRequestDto(
    EdlImportOptions? NormalizeOptions = null);

public sealed record NotificationChannelUpsertDto(
    string? ChannelId,
    string Name,
    NotificationChannelKind Kind,
    string EndpointUrl,
    string? PlainToken,
    bool Enabled = true,
    bool NotifyOnScanComplete = true,
    bool NotifyOnConflicts = true,
    bool NotifyOnProjectionError = true,
    bool NotifyOnRegistryPush = true,
    bool ClearToken = false);
