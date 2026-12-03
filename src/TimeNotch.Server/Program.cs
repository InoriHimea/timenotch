// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Text.Json;
using System.Text.Json.Serialization;
using TimeNotch.Analyzers.BuiltIn;
using TimeNotch.Analyzers.BuiltIn.FFmpeg;
using TimeNotch.Connectors.BuiltIn;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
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
builder.Services.AddHostedService<QuietPeriodSchedulerHostedService>();
builder.Services.AddHostedService<RegistryBatchSyncHostedService>();

var app = builder.Build();

// Initialize active data store (SQLite WAL / PostgreSQL)
var dataStore = app.Services.GetRequiredService<IDataStoreProvider>();
await dataStore.InitializeAsync();

var pluginRegistry = app.Services.GetRequiredService<TimeNotchPluginRegistry>();
var engine = app.Services.GetRequiredService<TimeNotchEngine>();
var jobCoordinator = app.Services.GetRequiredService<BackgroundJobCoordinator>();
var multiNotifier = app.Services.GetRequiredService<ConfiguredMultiChannelNotifier>();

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

// ============================================================================
// REST API v1
// ============================================================================

var api = app.MapGroup("/api/v1");

api.MapGet("/system/overview", async (CancellationToken ct) =>
{
    var series = await dataStore.MediaCatalog.ListSeriesAsync(ct);
    var files = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
    var segments = await dataStore.Segments.ListSegmentsAsync(ct: ct);
    var mounts = await dataStore.Settings.ListStorageMountsAsync(ct);
    var connectors = await dataStore.Settings.ListConnectorsAsync(ct);
    var journals = await dataStore.Projections.ListJournalsAsync(ct: ct);
    var regConfig = await dataStore.Settings.GetRegistryConfigAsync(ct);
    var notifChannels = await NotificationSettingsStore.ListAsync(dataStore.Settings, ct);
    var ffmpegReady = await ffmpegProbe.IsAvailableAsync(ct);
    var rawRegMinutes = Environment.GetEnvironmentVariable("TIMENOTCH_REGISTRY_SYNC_INTERVAL_MINUTES");
    var registrySyncIntervalMinutes = int.TryParse(rawRegMinutes, out var rm) && rm >= 5 ? rm : 360;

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
        version = "1.0.0",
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
            regConfig.PagesBaseUrl,
            regConfig.LastSyncedCommitSha,
            regConfig.LastSyncedAtUtc
        },
        recentJournals = journals.Take(12)
    });
});

// --- Media Library & Provenance Workbench ---

api.MapGet("/series", async (CancellationToken ct) =>
    Results.Ok(await dataStore.MediaCatalog.ListSeriesAsync(ct)));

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

    var policyPreviews = connectors.Select(conn => new
    {
        conn.ConnectorId,
        conn.Name,
        conn.PluginId,
        projected = engine.PolicyPipeline.Transform(conn, series, file, segments)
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
        PathMappings = dto.PathMappings ?? []
    };

    await dataStore.Settings.UpsertStorageMountAsync(mount, ct);
    return Results.Ok(mount with { EncryptedCredentials = encryptedCreds is null ? null : "***ENCRYPTED***" });
});

api.MapDelete("/mounts/{mountId}", async (string mountId, CancellationToken ct) =>
{
    await dataStore.Settings.DeleteStorageMountAsync(mountId, ct);
    return Results.Ok(new { deleted = true });
});

api.MapPost("/mounts/scan", async (ScanTriggerDto? dto, CancellationToken ct) =>
{
    var summary = await engine.ScanAndAnalyzeMountAsync(
        dto?.MountId,
        dto?.ImportEdlSeeds ?? true,
        dto?.QueryCommunity ?? true,
        dto?.EdlOptions,
        ct);
    return Results.Ok(summary);
});

// --- Target Connectors & Per-Player Policies ---

api.MapGet("/connectors", async (CancellationToken ct) =>
{
    var list = await dataStore.Settings.ListConnectorsAsync(ct);
    return Results.Ok(list.Select(c => c with
    {
        EncryptedAuthSecret = string.IsNullOrWhiteSpace(c.EncryptedAuthSecret) ? null : "***ENCRYPTED***"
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

    var label = string.IsNullOrWhiteSpace(dto?.MountId)
        ? "全库扫描与多模态分析"
        : $"挂载扫描 ({dto!.MountId})";

    var job = jobCoordinator.Enqueue(
        BackgroundJobKind.ScanAndAnalyze,
        label,
        async (progress, ct) =>
        {
            var summary = await engine.ScanAndAnalyzeMountAsync(
                dto?.MountId,
                dto?.ImportEdlSeeds ?? true,
                dto?.QueryCommunity ?? true,
                dto?.EdlOptions,
                ct,
                progress.Report);
            return new BackgroundJobWorkResult(
                $"扫描完成：巡检 {summary.ScannedFiles} 个文件，更新 {summary.UpdatedSeries} 部剧集，仲裁保存 {summary.CanonicalSegmentsSaved} 条时间轴，完成 {summary.ProjectedOperations} 次投射。",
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

api.MapPost("/jobs/registry-push", () =>
{
    if (jobCoordinator.HasActiveJob(BackgroundJobKind.RegistryPush))
    {
        return Results.Accepted(value: jobCoordinator.GetActiveJob(BackgroundJobKind.RegistryPush));
    }

    var job = jobCoordinator.Enqueue(
        BackgroundJobKind.RegistryPush,
        "手动推送 Git 静态中央库",
        async (progress, ct) =>
        {
            progress.Report("读取中央库配置与脱敏时间轴", 0, 2);
            var cfg = await dataStore.Settings.GetRegistryConfigAsync(ct);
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
                await dataStore.Settings.SaveRegistryConfigAsync(cfg with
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

// --- Central Git + GitHub Pages Registry ---

api.MapGet("/registry/config", async (CancellationToken ct) =>
{
    var cfg = await dataStore.Settings.GetRegistryConfigAsync(ct);
    return Results.Ok(cfg with
    {
        EncryptedAccessToken = string.IsNullOrWhiteSpace(cfg.EncryptedAccessToken) ? null : "***ENCRYPTED***"
    });
});

api.MapPut("/registry/config", async (RegistryConfigUpsertDto dto, CancellationToken ct) =>
{
    var current = await dataStore.Settings.GetRegistryConfigAsync(ct);
    var encryptedToken = dto.ClearAccessToken
        ? null
        : !string.IsNullOrWhiteSpace(dto.PlainAccessToken) && dto.PlainAccessToken != "***ENCRYPTED***"
            ? secretProtector.Protect(dto.PlainAccessToken)
            : current.EncryptedAccessToken;

    var updated = new RegistrySyncConfig
    {
        ProviderPluginId = dto.ProviderPluginId ?? "registry.github",
        RepositoryOwner = dto.RepositoryOwner ?? "",
        RepositoryName = dto.RepositoryName ?? "timenotch-registry",
        Branch = dto.Branch ?? "main",
        PagesBaseUrl = dto.PagesBaseUrl,
        EncryptedAccessToken = encryptedToken,
        Enabled = dto.Enabled,
        AutoPullBeforeLocalAnalysis = dto.AutoPullBeforeLocalAnalysis,
        AutoPushBatch = dto.AutoPushBatch,
        AllowedPushOrigins = dto.AllowedPushOrigins ?? current.AllowedPushOrigins,
        MinConfidenceToPush = dto.MinConfidenceToPush,
        DurationToleranceMs = dto.DurationToleranceMs > 0 ? dto.DurationToleranceMs : DurationVariantMatcher.DefaultToleranceMs,
        LastSyncedCommitSha = current.LastSyncedCommitSha,
        LastSyncedAtUtc = current.LastSyncedAtUtc
    };

    await dataStore.Settings.SaveRegistryConfigAsync(updated, ct);
    return Results.Ok(updated with { EncryptedAccessToken = encryptedToken is null ? null : "***ENCRYPTED***" });
});

api.MapPost("/registry/preview", async (CancellationToken ct) =>
{
    var cfg = await dataStore.Settings.GetRegistryConfigAsync(ct);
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
    var cfg = await dataStore.Settings.GetRegistryConfigAsync(ct);
    var provider = pluginRegistry.RegistrySyncProviders.FirstOrDefault(
        p => p.PluginId.Equals(cfg.ProviderPluginId, StringComparison.OrdinalIgnoreCase));
    if (provider is null) return Results.BadRequest(new { error = "Registry provider plugin not found." });

    var allSeries = await dataStore.MediaCatalog.ListSeriesAsync(ct);
    var allFiles = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
    var allSegments = await dataStore.Segments.ListSegmentsAsync(ct: ct);
    var summary = await provider.PushSanitizedBatchAsync(cfg, allSeries, allFiles, allSegments, ct);

    if (summary.Pushed && !string.IsNullOrWhiteSpace(summary.CommitSha))
    {
        await dataStore.Settings.SaveRegistryConfigAsync(cfg with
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

// ============================================================================
// Request DTOs
// ============================================================================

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
    bool ClearCredentials = false);

public sealed record ScanTriggerDto(
    string? MountId,
    bool ImportEdlSeeds = true,
    bool QueryCommunity = true,
    EdlImportOptions? EdlOptions = null);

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

public sealed record RegistryConfigUpsertDto(
    string? ProviderPluginId,
    string? RepositoryOwner,
    string? RepositoryName,
    string? Branch,
    string? PagesBaseUrl,
    string? PlainAccessToken,
    bool Enabled,
    bool AutoPullBeforeLocalAnalysis,
    bool AutoPushBatch,
    HashSet<SegmentOriginKind>? AllowedPushOrigins,
    double MinConfidenceToPush = 0.75,
    long DurationToleranceMs = 1500,
    bool ClearAccessToken = false);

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
