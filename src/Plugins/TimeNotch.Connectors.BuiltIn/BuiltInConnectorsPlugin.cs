// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: 2025-2026 InoriHimea, rlauuzo, AbandonedCart (EdlFileWriter & MediaSegmentsApi interoperability)

using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;

namespace TimeNotch.Connectors.BuiltIn;

public sealed class BuiltInConnectorsPlugin(
    ISecretProtector secretProtector,
    Func<HttpClient>? httpClientFactory = null,
    string? dataDir = null) : ITimeNotchPlugin
{
    public BuiltInConnectorsPlugin()
        : this(new PassthroughSecretProtector(), () => new HttpClient(), "data")
    {
    }

    public PluginManifest Manifest { get; } = new()
    {
        Id = "connectors.builtin",
        Name = "Built-in Jellyfin / Silo / Tofa / EDL Target Connectors",
        Version = "1.0.0",
        Axes = [PluginExtensionAxis.SegmentConnector],
        Description = "Projects canonical segments with per-player policies to Jellyfin (/MediaSegmentsApi), Silo (/api/v2/markers), Tofa (/api/v1/.../quickview/segments), and MPlayer/Kodi .edl sidecar files."
    };

    public void Register(IPluginRegistrar registrar)
    {
        var factory = httpClientFactory ?? (() => new HttpClient());
        registrar.RegisterSegmentConnector(new JellyfinSegmentConnector(secretProtector, factory));
        registrar.RegisterSegmentConnector(new SiloSegmentConnector(secretProtector, factory));
        registrar.RegisterSegmentConnector(new TofaSegmentConnector(secretProtector, factory));
        registrar.RegisterSegmentConnector(new EdlSidecarConnector(dataDir ?? "data"));
    }

    private sealed class PassthroughSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string Unprotect(string protectedPayload) => protectedPayload;
    }
}

// ============================================================================
// 1. Jellyfin Connector (/MediaSegments + /MediaSegmentsApi with If-Match: *)
// ============================================================================

public sealed class JellyfinSegmentConnector(
    ISecretProtector secretProtector,
    Func<HttpClient> httpClientFactory) : ISegmentConnector
{
    private const long TicksPerSecond = 10_000_000L;
    private static readonly TimeSpan SeriesCacheTtl = TimeSpan.FromMinutes(2);
    private readonly ConcurrentDictionary<string, (DateTimeOffset LoadedAtUtc, string? JellyfinSeriesId)> _seriesIdCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTimeOffset LoadedAtUtc, List<JellyfinEpisodeEntry> Episodes)> _seriesEpisodesCache = new(StringComparer.Ordinal);

    private sealed record JellyfinEpisodeEntry(
        string Id,
        string? Path,
        string? Name,
        string? SeriesName,
        int? SeasonNumber,
        int? EpisodeNumber);

    public string PluginId => "connector.jellyfin";
    public string DisplayName => "Jellyfin Media Server";

    public async Task<ConnectorHealthResult> TestConnectionAsync(ConnectorInstanceConfig config, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(config.BaseUrl))
        {
            return new ConnectorHealthResult(false, "Jellyfin", "-", "BaseUrl is required.");
        }

        using var client = CreateClient(config);
        var resp = await client.GetAsync("/System/Info", ct);
        if (!resp.IsSuccessStatusCode)
        {
            return new ConnectorHealthResult(false, "Jellyfin", "-", $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");
        }

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var name = doc.RootElement.TryGetProperty("ServerName", out var sn) ? sn.GetString() ?? "Jellyfin" : "Jellyfin";
        var ver = doc.RootElement.TryGetProperty("Version", out var v) ? v.GetString() ?? "" : "";
        return new ConnectorHealthResult(true, name, ver, "Connected to Jellyfin.");
    }

    public async Task<TargetMediaBinding?> ResolveTargetMediaAsync(
        ConnectorInstanceConfig config,
        MediaSeries? series,
        MediaFileItem file,
        StorageMountConfig? mount,
        IPathRemapper pathRemapper,
        CancellationToken ct = default)
    {
        if (config.ExtraSettings.TryGetValue($"item:{file.MediaFileId}", out var pinnedId) && !string.IsNullOrWhiteSpace(pinnedId))
        {
            return new TargetMediaBinding(pinnedId, null, "pinned");
        }

        using var client = CreateClient(config);
        var targetPath = mount is not null
            ? pathRemapper.MapHubToTarget(file.CanonicalPath, mount, config.ConnectorId)
            : file.CanonicalPath;
        var normTargetPath = NormalizePath(targetPath);
        var fileName = Path.GetFileName(normTargetPath);

        // 1. Series-scoped resolution (prevents cross-series S01E01 collisions on generic titles like "第1话"
        //    and succeeds even when file.Title is an unscraped release filename without .nfo).
        if (file.MediaKind != MediaKind.Movie && series is not null)
        {
            var jfSeriesId = await TryResolveJellyfinSeriesIdAsync(client, config, series, mount, pathRemapper, ct);
            if (!string.IsNullOrWhiteSpace(jfSeriesId))
            {
                var episodes = await GetOrLoadSeriesEpisodesAsync(client, config, jfSeriesId, ct);
                var matchedInSeries = MatchWithinVerifiedSeries(episodes, file, normTargetPath, fileName);
                if (matchedInSeries is not null)
                {
                    return matchedInSeries;
                }
            }
        }

        // 2. Direct /Items query (Movies, standalone files, or minimal/mock Jellyfin servers) with strict
        //    two-phase matching: Phase A checks exact Path across ALL items first; Phase B enforces SeriesName guard.
        var includeType = file.MediaKind == MediaKind.Movie ? "Movie" : "Episode";
        var searchTerms = new List<string>();
        if (!string.IsNullOrWhiteSpace(file.Title))
        {
            searchTerms.Add(file.Title);
        }

        var fallbackSeriesTitle = series?.Title ?? file.SeriesTitle;
        if (file.MediaKind != MediaKind.Movie &&
            !string.IsNullOrWhiteSpace(fallbackSeriesTitle) &&
            !searchTerms.Contains(fallbackSeriesTitle, StringComparer.OrdinalIgnoreCase))
        {
            searchTerms.Add(fallbackSeriesTitle);
        }

        var expectedSeriesTitles = new[] { series?.Title, series?.OriginalTitle, series?.EnglishTitle, file.SeriesTitle }
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(NormalizeTitleKey)
            .Where(t => t.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var rawTerm in searchTerms)
        {
            var url = $"/Items?Recursive=true&IncludeItemTypes={includeType}&Fields=ProviderIds,Path,SeriesName,OriginalTitle&Limit=50&SearchTerm={Uri.EscapeDataString(rawTerm)}";
            using var resp = await client.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
            {
                continue;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("Items", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var binding = MatchDirectSearchItems(items, series, file, normTargetPath, expectedSeriesTitles);
            if (binding is not null)
            {
                return binding;
            }
        }

        return null;
    }

    private async Task<string?> TryResolveJellyfinSeriesIdAsync(
        HttpClient client,
        ConnectorInstanceConfig config,
        MediaSeries series,
        StorageMountConfig? mount,
        IPathRemapper pathRemapper,
        CancellationToken ct)
    {
        var cacheKey = $"{config.ConnectorId}|{config.BaseUrl}|{series.SeriesId:N}";
        if (_seriesIdCache.TryGetValue(cacheKey, out var cached) &&
            DateTimeOffset.UtcNow - cached.LoadedAtUtc < SeriesCacheTtl)
        {
            return cached.JellyfinSeriesId;
        }

        var mappedSeriesRoot = !string.IsNullOrWhiteSpace(series.RootPath)
            ? NormalizePath(mount is not null
                ? pathRemapper.MapHubToTarget(series.RootPath, mount, config.ConnectorId)
                : series.RootPath)
            : null;

        var wantedTitles = new[] { series.Title, series.OriginalTitle, series.EnglishTitle }
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(NormalizeTitleKey)
            .Where(t => t.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var queries = new List<string>();
        var providerFilters = new List<string>();
        if (!string.IsNullOrWhiteSpace(series.ProviderIds.TmdbId)) providerFilters.Add($"tmdb.{series.ProviderIds.TmdbId.Trim()}");
        if (!string.IsNullOrWhiteSpace(series.ProviderIds.TvdbId)) providerFilters.Add($"tvdb.{series.ProviderIds.TvdbId.Trim()}");
        if (!string.IsNullOrWhiteSpace(series.ProviderIds.ImdbId)) providerFilters.Add($"imdb.{series.ProviderIds.ImdbId.Trim()}");
        if (providerFilters.Count > 0)
        {
            queries.Add($"/Items?Recursive=true&IncludeItemTypes=Series&Fields=ProviderIds,Path,OriginalTitle&Limit=25&AnyProviderIdEquals={Uri.EscapeDataString(string.Join(',', providerFilters))}");
        }

        foreach (var title in new[] { series.Title, series.OriginalTitle }.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            queries.Add($"/Items?Recursive=true&IncludeItemTypes=Series&Fields=ProviderIds,Path,OriginalTitle&Limit=25&SearchTerm={Uri.EscapeDataString(title!)}");
        }

        string? resolvedId = null;
        foreach (var url in queries)
        {
            using var resp = await client.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
            {
                continue;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("Items", out var arr) || arr.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            string? byProviderId = null;
            string? byPath = null;
            var byTitle = new List<string>();

            foreach (var item in arr.EnumerateArray())
            {
                // Only treat actual Series containers as series matches (mock servers may return Episode rows for all /Items requests)
                var itemType = item.TryGetProperty("Type", out var typeEl) ? typeEl.GetString() : null;
                if (!string.Equals(itemType, "Series", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var id = item.TryGetProperty("Id", out var idEl) ? idEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                if (ProviderIdsMatch(item, series.ProviderIds))
                {
                    byProviderId ??= id;
                }

                var itemPath = item.TryGetProperty("Path", out var pEl) ? pEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(mappedSeriesRoot) &&
                    !string.IsNullOrWhiteSpace(itemPath) &&
                    string.Equals(NormalizePath(itemPath), mappedSeriesRoot, StringComparison.OrdinalIgnoreCase))
                {
                    byPath ??= id;
                }

                var name = item.TryGetProperty("Name", out var nEl) ? nEl.GetString() : null;
                var orig = item.TryGetProperty("OriginalTitle", out var oEl) ? oEl.GetString() : null;
                if ((!string.IsNullOrWhiteSpace(name) && wantedTitles.Contains(NormalizeTitleKey(name))) ||
                    (!string.IsNullOrWhiteSpace(orig) && wantedTitles.Contains(NormalizeTitleKey(orig))))
                {
                    byTitle.Add(id);
                }
            }

            resolvedId = byProviderId ?? byPath ?? (byTitle.Count == 1 ? byTitle[0] : null);
            if (!string.IsNullOrWhiteSpace(resolvedId))
            {
                break;
            }
        }

        _seriesIdCache[cacheKey] = (DateTimeOffset.UtcNow, resolvedId);
        return resolvedId;
    }

    private async Task<List<JellyfinEpisodeEntry>> GetOrLoadSeriesEpisodesAsync(
        HttpClient client,
        ConnectorInstanceConfig config,
        string jellyfinSeriesId,
        CancellationToken ct)
    {
        var cacheKey = $"{config.ConnectorId}|{config.BaseUrl}|{jellyfinSeriesId}";
        if (_seriesEpisodesCache.TryGetValue(cacheKey, out var cached) &&
            DateTimeOffset.UtcNow - cached.LoadedAtUtc < SeriesCacheTtl)
        {
            return cached.Episodes;
        }

        var list = new List<JellyfinEpisodeEntry>();
        var url = $"/Items?ParentId={Uri.EscapeDataString(jellyfinSeriesId)}&Recursive=true&IncludeItemTypes=Episode&Fields=ProviderIds,Path,SeriesName&Limit=500";
        using var resp = await client.GetAsync(url, ct);
        if (resp.IsSuccessStatusCode)
        {
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("Items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in items.EnumerateArray())
                {
                    var id = el.TryGetProperty("Id", out var idEl) ? idEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        continue;
                    }

                    list.Add(new JellyfinEpisodeEntry(
                        Id: id,
                        Path: el.TryGetProperty("Path", out var pEl) ? pEl.GetString() : null,
                        Name: el.TryGetProperty("Name", out var nEl) ? nEl.GetString() : null,
                        SeriesName: el.TryGetProperty("SeriesName", out var snEl) ? snEl.GetString() : null,
                        SeasonNumber: el.TryGetProperty("ParentIndexNumber", out var sEl) && sEl.ValueKind == JsonValueKind.Number ? sEl.GetInt32() : null,
                        EpisodeNumber: el.TryGetProperty("IndexNumber", out var eEl) && eEl.ValueKind == JsonValueKind.Number ? eEl.GetInt32() : null));
                }
            }
        }

        if (list.Count > 0)
        {
            _seriesEpisodesCache[cacheKey] = (DateTimeOffset.UtcNow, list);
        }

        return list;
    }

    private static TargetMediaBinding? MatchWithinVerifiedSeries(
        List<JellyfinEpisodeEntry> episodes,
        MediaFileItem file,
        string normTargetPath,
        string fileName)
    {
        if (episodes.Count == 0)
        {
            return null;
        }

        // 1. Exact mapped path or relative suffix match
        var byPath = episodes.FirstOrDefault(e =>
            !string.IsNullOrWhiteSpace(e.Path) && PathsMatch(e.Path!, normTargetPath, file.RelativePath));
        if (byPath is not null)
        {
            return new TargetMediaBinding(byPath.Id, null, "path");
        }

        // 2. Unique filename match within this series
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            var byFile = episodes
                .Where(e => !string.IsNullOrWhiteSpace(e.Path) &&
                            string.Equals(Path.GetFileName(NormalizePath(e.Path!)), fileName, StringComparison.OrdinalIgnoreCase))
                .Take(2)
                .ToList();
            if (byFile.Count == 1)
            {
                return new TargetMediaBinding(byFile[0].Id, null, "jellyfin_series_filename");
            }
        }

        // 3. Unique (Season, Episode) match within this verified series
        if (file.SeasonNumber.HasValue && file.EpisodeNumber.HasValue)
        {
            var bySe = episodes
                .Where(e => e.SeasonNumber == file.SeasonNumber && e.EpisodeNumber == file.EpisodeNumber)
                .Take(2)
                .ToList();
            if (bySe.Count == 1)
            {
                return new TargetMediaBinding(bySe[0].Id, null, "season_episode");
            }
        }

        return null;
    }

    private static TargetMediaBinding? MatchDirectSearchItems(
        JsonElement items,
        MediaSeries? series,
        MediaFileItem file,
        string normTargetPath,
        HashSet<string> expectedSeriesTitles)
    {
        var parsed = items.EnumerateArray().ToList();
        if (parsed.Count == 0)
        {
            return null;
        }

        // Phase A: Check exact mapped path (and qualified relative path suffix) across ALL returned items FIRST
        foreach (var item in parsed)
        {
            var id = item.TryGetProperty("Id", out var idEl) ? idEl.GetString() : null;
            var jfPath = item.TryGetProperty("Path", out var pEl) ? pEl.GetString() : null;
            if (!string.IsNullOrWhiteSpace(id) &&
                !string.IsNullOrWhiteSpace(jfPath) &&
                string.Equals(NormalizePath(jfPath), normTargetPath, StringComparison.OrdinalIgnoreCase))
            {
                return new TargetMediaBinding(id, null, "path");
            }
        }

        if (!string.IsNullOrWhiteSpace(file.RelativePath) &&
            (file.RelativePath.Contains('/') || file.RelativePath.Contains('\\')))
        {
            var relMatches = new List<string>();
            foreach (var item in parsed)
            {
                var id = item.TryGetProperty("Id", out var idEl) ? idEl.GetString() : null;
                var jfPath = item.TryGetProperty("Path", out var pEl) ? pEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(id) &&
                    !string.IsNullOrWhiteSpace(jfPath) &&
                    PathsMatch(jfPath, normTargetPath, file.RelativePath))
                {
                    relMatches.Add(id);
                }
            }

            if (relMatches.Count == 1)
            {
                return new TargetMediaBinding(relMatches[0], null, "path");
            }
        }

        // Phase B: Movie provider/title match OR Series-guarded (Season, Episode) match
        if (file.MediaKind == MediaKind.Movie)
        {
            var targetIds = series?.ProviderIds.HasAny == true ? series.ProviderIds : file.EpisodeProviderIds;
            foreach (var item in parsed)
            {
                var id = item.TryGetProperty("Id", out var idEl) ? idEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(id) && ProviderIdsMatch(item, targetIds))
                {
                    return new TargetMediaBinding(id, null, "provider_id");
                }
            }

            var wantedMovieKey = NormalizeTitleKey(file.Title);
            if (wantedMovieKey.Length > 0)
            {
                var movieMatches = parsed
                    .Select(el => (
                        Id: el.TryGetProperty("Id", out var idEl) ? idEl.GetString() : null,
                        Name: el.TryGetProperty("Name", out var nEl) ? nEl.GetString() : null))
                    .Where(x => !string.IsNullOrWhiteSpace(x.Id) &&
                                !string.IsNullOrWhiteSpace(x.Name) &&
                                NormalizeTitleKey(x.Name) == wantedMovieKey)
                    .Take(2)
                    .ToList();
                if (movieMatches.Count == 1)
                {
                    return new TargetMediaBinding(movieMatches[0].Id!, null, "movie_title");
                }
            }

            return null;
        }

        if (!file.SeasonNumber.HasValue || !file.EpisodeNumber.HasValue)
        {
            return null;
        }

        var seCandidates = new List<string>();
        foreach (var item in parsed)
        {
            var id = item.TryGetProperty("Id", out var idEl) ? idEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            var season = item.TryGetProperty("ParentIndexNumber", out var sEl) && sEl.ValueKind == JsonValueKind.Number ? sEl.GetInt32() : (int?)null;
            var episode = item.TryGetProperty("IndexNumber", out var eEl) && eEl.ValueKind == JsonValueKind.Number ? eEl.GetInt32() : (int?)null;
            if (season != file.SeasonNumber || episode != file.EpisodeNumber)
            {
                continue;
            }

            // Anti-cross-series guard: if Jellyfin specifies SeriesName and we know our series title(s),
            // reject items belonging to a different series!
            var itemSeriesName = item.TryGetProperty("SeriesName", out var snEl) ? snEl.GetString() : null;
            if (!string.IsNullOrWhiteSpace(itemSeriesName) &&
                expectedSeriesTitles.Count > 0 &&
                !expectedSeriesTitles.Contains(NormalizeTitleKey(itemSeriesName)))
            {
                continue;
            }

            seCandidates.Add(id);
        }

        return seCandidates.Count == 1
            ? new TargetMediaBinding(seCandidates[0], null, "season_episode")
            : null;
    }

    private static bool ProviderIdsMatch(JsonElement item, ExternalProviderIds expected)
    {
        if (!expected.HasAny ||
            !item.TryGetProperty("ProviderIds", out var pids) ||
            pids.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var prop in pids.EnumerateObject())
        {
            var val = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : prop.Value.ToString();
            if (string.IsNullOrWhiteSpace(val))
            {
                continue;
            }

            if (prop.Name.Equals("Tmdb", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(expected.TmdbId) &&
                string.Equals(val.Trim(), expected.TmdbId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (prop.Name.Equals("Tvdb", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(expected.TvdbId) &&
                string.Equals(val.Trim(), expected.TvdbId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (prop.Name.Equals("Imdb", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(expected.ImdbId) &&
                string.Equals(val.Trim(), expected.ImdbId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool PathsMatch(string remotePath, string normTargetPath, string relativePath)
    {
        var normRemote = NormalizePath(remotePath);
        if (string.Equals(normRemote, normTargetPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(relativePath))
        {
            var normRel = "/" + relativePath.Replace('\\', '/').TrimStart('/');
            if (normRemote.EndsWith(normRel, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeTitleKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    public async Task<IReadOnlyList<SegmentCandidate>> PullExistingSegmentsAsync(
        ConnectorInstanceConfig config,
        MediaFileItem file,
        TargetMediaBinding binding,
        CancellationToken ct = default)
    {
        using var client = CreateClient(config);
        var resp = await client.GetAsync($"/MediaSegments/{binding.TargetItemId}", ct);
        if (!resp.IsSuccessStatusCode)
        {
            return [];
        }

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var arr = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement
            : doc.RootElement.TryGetProperty("Items", out var items) ? items : default;

        if (arr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<SegmentCandidate>();
        foreach (var el in arr.EnumerateArray())
        {
            var typeStr = el.TryGetProperty("Type", out var t) ? t.GetString() : null;
            var startTicks = el.TryGetProperty("StartTicks", out var st) && st.TryGetInt64(out var sv) ? sv : -1;
            var endTicks = el.TryGetProperty("EndTicks", out var et) && et.TryGetInt64(out var ev) ? ev : -1;
            if (startTicks < 0 || endTicks <= startTicks)
            {
                continue;
            }

            var kind = typeStr?.ToLowerInvariant() switch
            {
                "intro" => SegmentKind.Intro,
                "outro" => SegmentKind.Credits,
                "recap" => SegmentKind.Recap,
                "preview" => SegmentKind.Preview,
                "commercial" => SegmentKind.Commercial,
                _ => (SegmentKind?)null
            };

            if (kind.HasValue)
            {
                list.Add(new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId,
                    Kind = kind.Value,
                    StartSeconds = startTicks / (double)TicksPerSecond,
                    EndSeconds = endTicks / (double)TicksPerSecond,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.ExternalSeed,
                        ProviderId = "seed.player_import",
                        Confidence = 0.85,
                        UpstreamReference = $"jellyfin:{binding.TargetItemId}"
                    }
                });
            }
        }

        return list;
    }

    public async Task PushSegmentsAsync(
        ConnectorInstanceConfig config,
        MediaFileItem file,
        StorageMountConfig? mount,
        TargetMediaBinding binding,
        IReadOnlyList<ProjectedSegmentPayload> projectedSegments,
        CancellationToken ct = default)
    {
        using var client = CreateClient(config);
        var itemGuid = Guid.TryParse(binding.TargetItemId, out var g) ? g : Guid.Empty;

        var body = projectedSegments.Select(p => new
        {
            ItemId = itemGuid,
            Type = p.TargetKindName,
            StartTicks = (long)Math.Round(p.StartSeconds * TicksPerSecond),
            EndTicks = (long)Math.Round(p.EndSeconds * TicksPerSecond)
        }).ToArray();

        using var req = new HttpRequestMessage(HttpMethod.Put, $"/MediaSegmentsApi/{binding.TargetItemId}")
        {
            Content = JsonContent.Create(body)
        };
        req.Headers.TryAddWithoutValidation("If-Match", "*");

        var resp = await client.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
    }

    private HttpClient CreateClient(ConnectorInstanceConfig config)
    {
        var client = httpClientFactory();
        client.BaseAddress = new Uri(config.BaseUrl!.TrimEnd('/'));
        client.Timeout = TimeSpan.FromSeconds(20);
        if (!string.IsNullOrWhiteSpace(config.EncryptedAuthSecret))
        {
            var token = secretProtector.Unprotect(config.EncryptedAuthSecret);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"MediaBrowser Token=\"{token}\"");
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-Emby-Token", token);
        }

        return client;
    }

    private static string NormalizePath(string p) => p.Replace('\\', '/').TrimEnd('/');
}

// ============================================================================
// 2. Silo Connector (PUT /api/v2/markers/files/{file_id} — MarkerUpdate OpenAPI)
// ============================================================================

public sealed class SiloSegmentConnector(
    ISecretProtector secretProtector,
    Func<HttpClient> httpClientFactory) : ISegmentConnector
{
    private static readonly TimeSpan CatalogCacheTtl = TimeSpan.FromMinutes(2);
    private readonly ConcurrentDictionary<string, (DateTimeOffset LoadedAtUtc, List<SiloCatalogEntry> Items)> _catalogCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTimeOffset LoadedAtUtc, List<SiloItemFileEntry> Files)> _itemFilesCache = new(StringComparer.Ordinal);

    private sealed record SiloVersionEntry(string FileId, string? FilePath);
    private sealed record SiloCatalogEntry(
        string ContentId,
        string? SeriesId,
        string? Type,
        string? Title,
        string? SeriesTitle,
        string? TmdbId,
        string? TvdbId,
        string? ImdbId,
        int? SeasonNumber,
        int? EpisodeNumber,
        List<SiloVersionEntry> Versions);
    private sealed record SiloItemFileEntry(string FileId, string? FilePath, int? SeasonNumber, int? EpisodeNumber);

    public string PluginId => "connector.silo";
    public string DisplayName => "Silo Media Server";

    public async Task<ConnectorHealthResult> TestConnectionAsync(ConnectorInstanceConfig config, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(config.BaseUrl))
        {
            return new ConnectorHealthResult(false, "Silo", "-", "BaseUrl is required.");
        }

        using var client = CreateClient(config);
        var resp = await client.GetAsync("/api/v2/libraries", ct);
        return resp.IsSuccessStatusCode
            ? new ConnectorHealthResult(true, "Silo", "v2", "Connected to Silo API v2.")
            : new ConnectorHealthResult(false, "Silo", "v2", $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");
    }

    public async Task<TargetMediaBinding?> ResolveTargetMediaAsync(
        ConnectorInstanceConfig config,
        MediaSeries? series,
        MediaFileItem file,
        StorageMountConfig? mount,
        IPathRemapper pathRemapper,
        CancellationToken ct = default)
    {
        if (config.ExtraSettings.TryGetValue($"file:{file.MediaFileId}", out var pinnedFileId) && !string.IsNullOrWhiteSpace(pinnedFileId))
        {
            return new TargetMediaBinding(pinnedFileId, pinnedFileId, "pinned_file_id");
        }

        using var client = CreateClient(config);
        var targetPath = mount is not null
            ? pathRemapper.MapHubToTarget(file.CanonicalPath, mount, config.ConnectorId)
            : file.CanonicalPath;
        var normTargetPath = NormalizePath(targetPath);
        var fileName = Path.GetFileName(normTargetPath);

        // 1. Official Silo v2 Admin Catalog (/api/v2/admin/catalog/items?include_file_paths=true + /api/v2/admin/items/{id}/files)
        var catalog = await GetOrLoadCatalogAsync(client, config, ct);
        if (catalog.Count > 0)
        {
            // 1a. Direct version file_path match
            foreach (var item in catalog)
            {
                foreach (var v in item.Versions)
                {
                    if (!string.IsNullOrWhiteSpace(v.FilePath) &&
                        PathsMatch(v.FilePath, normTargetPath, file.RelativePath))
                    {
                        return new TargetMediaBinding(item.ContentId, v.FileId, "silo_admin_catalog_path");
                    }
                }
            }

            // 1b. Direct episode item match by external ID (tmdb/tvdb/imdb) + S/E
            var matchedContainers = FindMatchingCatalogItems(catalog, series, file);
            foreach (var candidate in matchedContainers)
            {
                if (candidate.Versions.Count > 0 &&
                    ((file.MediaKind == MediaKind.Movie && string.Equals(candidate.Type, "movie", StringComparison.OrdinalIgnoreCase)) ||
                     (candidate.SeasonNumber == file.SeasonNumber && candidate.EpisodeNumber == file.EpisodeNumber)))
                {
                    var picked = PickVersionByPath(candidate.Versions, normTargetPath, fileName);
                    if (picked is not null)
                    {
                        return new TargetMediaBinding(candidate.ContentId, picked.FileId, "silo_admin_catalog_episode");
                    }
                }
            }

            // 1c. Series/movie container match -> query /api/v2/admin/items/{content_id}/files
            var containerIds = matchedContainers
                .SelectMany(c => new[] { c.ContentId, c.SeriesId })
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .Take(4);

            foreach (var containerId in containerIds)
            {
                var files = await GetOrLoadItemFilesAsync(client, config, containerId!, ct);
                var matchedFile = MatchSiloItemFile(files, file, normTargetPath, fileName);
                if (matchedFile is not null)
                {
                    return new TargetMediaBinding(containerId!, matchedFile.FileId, "silo_admin_item_files");
                }
            }

            // 1d. Last-resort unique filename match across catalog versions
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                var byName = catalog
                    .SelectMany(c => c.Versions.Select(v => (c.ContentId, Version: v)))
                    .Where(x => !string.IsNullOrWhiteSpace(x.Version.FilePath) &&
                                string.Equals(Path.GetFileName(NormalizePath(x.Version.FilePath!)), fileName, StringComparison.OrdinalIgnoreCase))
                    .Take(2)
                    .ToList();
                if (byName.Count == 1)
                {
                    return new TargetMediaBinding(byName[0].ContentId, byName[0].Version.FileId, "silo_admin_catalog_filename");
                }
            }
        }

        // 2. Fallback for legacy/mock Silo servers exposing /api/v2/search
        var q = Uri.EscapeDataString(series?.Title ?? file.Title);
        var searchResp = await client.GetAsync($"/api/v2/search?q={q}", ct);
        if (searchResp.IsSuccessStatusCode)
        {
            using var doc = JsonDocument.Parse(await searchResp.Content.ReadAsStringAsync(ct));
            if (TryExtractSiloFileId(doc.RootElement, targetPath, file.SeasonNumber, file.EpisodeNumber, out var fileId))
            {
                return new TargetMediaBinding(fileId!, fileId, "silo_catalog");
            }
        }

        return null;
    }

    private async Task<List<SiloCatalogEntry>> GetOrLoadCatalogAsync(HttpClient client, ConnectorInstanceConfig config, CancellationToken ct)
    {
        var cacheKey = $"{config.ConnectorId}|{config.BaseUrl}";
        if (_catalogCache.TryGetValue(cacheKey, out var cached) &&
            DateTimeOffset.UtcNow - cached.LoadedAtUtc < CatalogCacheTtl)
        {
            return cached.Items;
        }

        var items = new List<SiloCatalogEntry>();
        string? cursor = null;

        for (var page = 0; page < 25; page++)
        {
            var url = "/api/v2/admin/catalog/items?limit=200&include_file_paths=true" +
                      (string.IsNullOrWhiteSpace(cursor) ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
            using var resp = await client.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
            {
                break;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    var contentId = ReadJsonString(el, "content_id") ?? ReadJsonString(el, "id");
                    if (string.IsNullOrWhiteSpace(contentId))
                    {
                        continue;
                    }

                    var versions = new List<SiloVersionEntry>();
                    if (el.TryGetProperty("versions", out var vArr) && vArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var vEl in vArr.EnumerateArray())
                        {
                            var fid = ReadJsonString(vEl, "file_id") ?? ReadJsonString(vEl, "id");
                            if (!string.IsNullOrWhiteSpace(fid))
                            {
                                versions.Add(new SiloVersionEntry(fid, ReadJsonString(vEl, "file_path") ?? ReadJsonString(vEl, "path")));
                            }
                        }
                    }

                    items.Add(new SiloCatalogEntry(
                        ContentId: contentId,
                        SeriesId: ReadJsonString(el, "series_id"),
                        Type: ReadJsonString(el, "type"),
                        Title: ReadJsonString(el, "title"),
                        SeriesTitle: ReadJsonString(el, "series_title"),
                        TmdbId: ReadJsonString(el, "tmdb_id"),
                        TvdbId: ReadJsonString(el, "tvdb_id"),
                        ImdbId: ReadJsonString(el, "imdb_id"),
                        SeasonNumber: ReadJsonInt(el, "season_number"),
                        EpisodeNumber: ReadJsonInt(el, "episode_number"),
                        Versions: versions));
                }
            }

            var hasMore = doc.RootElement.TryGetProperty("page", out var pageEl) &&
                          pageEl.ValueKind == JsonValueKind.Object &&
                          pageEl.TryGetProperty("has_more", out var hm) &&
                          hm.ValueKind == JsonValueKind.True;
            cursor = hasMore ? ReadJsonString(pageEl, "next_cursor") : null;
            if (!hasMore || string.IsNullOrWhiteSpace(cursor))
            {
                break;
            }
        }

        if (items.Count > 0)
        {
            _catalogCache[cacheKey] = (DateTimeOffset.UtcNow, items);
        }

        return items;
    }

    private async Task<List<SiloItemFileEntry>> GetOrLoadItemFilesAsync(
        HttpClient client,
        ConnectorInstanceConfig config,
        string contentId,
        CancellationToken ct)
    {
        var cacheKey = $"{config.ConnectorId}|{contentId}";
        if (_itemFilesCache.TryGetValue(cacheKey, out var cached) &&
            DateTimeOffset.UtcNow - cached.LoadedAtUtc < CatalogCacheTtl)
        {
            return cached.Files;
        }

        var files = new List<SiloItemFileEntry>();
        string? cursor = null;

        for (var page = 0; page < 15; page++)
        {
            var url = $"/api/v2/admin/items/{Uri.EscapeDataString(contentId)}/files?limit=200" +
                      (string.IsNullOrWhiteSpace(cursor) ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
            using var resp = await client.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
            {
                break;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    var fid = ReadJsonString(el, "id") ?? ReadJsonString(el, "file_id");
                    if (string.IsNullOrWhiteSpace(fid))
                    {
                        continue;
                    }

                    files.Add(new SiloItemFileEntry(
                        FileId: fid,
                        FilePath: ReadJsonString(el, "file_path") ?? ReadJsonString(el, "path"),
                        SeasonNumber: ReadJsonInt(el, "season_number"),
                        EpisodeNumber: ReadJsonInt(el, "episode_number")));
                }
            }

            var hasMore = doc.RootElement.TryGetProperty("page", out var pageEl) &&
                          pageEl.ValueKind == JsonValueKind.Object &&
                          pageEl.TryGetProperty("has_more", out var hm) &&
                          hm.ValueKind == JsonValueKind.True;
            cursor = hasMore ? ReadJsonString(pageEl, "next_cursor") : null;
            if (!hasMore || string.IsNullOrWhiteSpace(cursor))
            {
                break;
            }
        }

        _itemFilesCache[cacheKey] = (DateTimeOffset.UtcNow, files);
        return files;
    }

    private static List<SiloCatalogEntry> FindMatchingCatalogItems(
        List<SiloCatalogEntry> catalog,
        MediaSeries? series,
        MediaFileItem file)
    {
        var tmdb = series?.ProviderIds.TmdbId?.Trim();
        var tvdb = series?.ProviderIds.TvdbId?.Trim();
        var imdb = series?.ProviderIds.ImdbId?.Trim();

        var byId = catalog.Where(c =>
            (!string.IsNullOrWhiteSpace(tmdb) && string.Equals(c.TmdbId, tmdb, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(tvdb) && string.Equals(c.TvdbId, tvdb, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(imdb) && string.Equals(c.ImdbId, imdb, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (byId.Count > 0)
        {
            return byId;
        }

        var wantedTitles = new[] { series?.Title, series?.OriginalTitle, series?.EnglishTitle, file.SeriesTitle, file.Title }
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(NormalizeTitleKey)
            .Where(t => t.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (wantedTitles.Count == 0)
        {
            return [];
        }

        return catalog.Where(c =>
            (!string.IsNullOrWhiteSpace(c.Title) && wantedTitles.Contains(NormalizeTitleKey(c.Title))) ||
            (!string.IsNullOrWhiteSpace(c.SeriesTitle) && wantedTitles.Contains(NormalizeTitleKey(c.SeriesTitle))))
            .ToList();
    }

    private static SiloVersionEntry? PickVersionByPath(List<SiloVersionEntry> versions, string normTargetPath, string fileName)
    {
        return versions.FirstOrDefault(v =>
                   !string.IsNullOrWhiteSpace(v.FilePath) &&
                   string.Equals(NormalizePath(v.FilePath!), normTargetPath, StringComparison.OrdinalIgnoreCase))
               ?? versions.FirstOrDefault(v =>
                   !string.IsNullOrWhiteSpace(v.FilePath) &&
                   !string.IsNullOrWhiteSpace(fileName) &&
                   string.Equals(Path.GetFileName(NormalizePath(v.FilePath!)), fileName, StringComparison.OrdinalIgnoreCase))
               ?? versions.FirstOrDefault();
    }

    private static SiloItemFileEntry? MatchSiloItemFile(
        List<SiloItemFileEntry> files,
        MediaFileItem file,
        string normTargetPath,
        string fileName)
    {
        if (files.Count == 0)
        {
            return null;
        }

        // Exact mapped path or relative suffix match
        var byPath = files.FirstOrDefault(f =>
            !string.IsNullOrWhiteSpace(f.FilePath) && PathsMatch(f.FilePath!, normTargetPath, file.RelativePath));
        if (byPath is not null)
        {
            return byPath;
        }

        // Exact filename match within the matched series
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            var byName = files.FirstOrDefault(f =>
                !string.IsNullOrWhiteSpace(f.FilePath) &&
                string.Equals(Path.GetFileName(NormalizePath(f.FilePath!)), fileName, StringComparison.OrdinalIgnoreCase));
            if (byName is not null)
            {
                return byName;
            }
        }

        // Season + episode match (or single file for movie)
        if (file.MediaKind == MediaKind.Movie)
        {
            return files.FirstOrDefault();
        }

        return files.FirstOrDefault(f =>
            f.SeasonNumber == file.SeasonNumber && f.EpisodeNumber == file.EpisodeNumber);
    }

    private static bool PathsMatch(string remotePath, string normTargetPath, string relativePath)
    {
        var normRemote = NormalizePath(remotePath);
        if (string.Equals(normRemote, normTargetPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(relativePath))
        {
            var normRel = "/" + relativePath.Replace('\\', '/').TrimStart('/');
            if (normRemote.EndsWith(normRel, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizePath(string p) => p.Replace('\\', '/').TrimEnd('/');

    private static string NormalizeTitleKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    private static string? ReadJsonString(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v) || v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }
        return v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString();
    }

    private static int? ReadJsonInt(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v))
        {
            return null;
        }
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n))
        {
            return n;
        }
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var parsed))
        {
            return parsed;
        }
        return null;
    }

    public async Task<IReadOnlyList<SegmentCandidate>> PullExistingSegmentsAsync(
        ConnectorInstanceConfig config,
        MediaFileItem file,
        TargetMediaBinding binding,
        CancellationToken ct = default)
    {
        var fileId = binding.TargetFileId ?? binding.TargetItemId;
        using var client = CreateClient(config);
        var resp = await client.GetAsync($"/api/v2/markers/files/{Uri.EscapeDataString(fileId)}", ct);
        if (!resp.IsSuccessStatusCode)
        {
            return [];
        }

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var list = new List<SegmentCandidate>();
        ReadSiloSlot(doc.RootElement, "intro", SegmentKind.Intro, file, fileId, list);
        ReadSiloSlot(doc.RootElement, "credits", SegmentKind.Credits, file, fileId, list);
        ReadSiloSlot(doc.RootElement, "recap", SegmentKind.Recap, file, fileId, list);
        ReadSiloSlot(doc.RootElement, "preview", SegmentKind.Preview, file, fileId, list);
        return list;
    }

    public async Task PushSegmentsAsync(
        ConnectorInstanceConfig config,
        MediaFileItem file,
        StorageMountConfig? mount,
        TargetMediaBinding binding,
        IReadOnlyList<ProjectedSegmentPayload> projectedSegments,
        CancellationToken ct = default)
    {
        var fileId = binding.TargetFileId ?? binding.TargetItemId;
        var payload = BuildMarkerUpdateBody(projectedSegments);

        using var client = CreateClient(config);
        var json = JsonSerializer.Serialize(payload);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        var resp = await client.PutAsync($"/api/v2/markers/files/{Uri.EscapeDataString(fileId)}", content, ct);
        resp.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Builds exact Silo OpenAPI `MarkerUpdate` JSON object (`additionalProperties: false`).
    /// </summary>
    public static Dictionary<string, object?> BuildMarkerUpdateBody(IReadOnlyList<ProjectedSegmentPayload> projectedSegments)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["intro"] = null,
            ["credits"] = null,
            ["recap"] = null,
            ["preview"] = null
        };

        foreach (var seg in projectedSegments)
        {
            var slot = seg.TargetKindName.ToLowerInvariant();
            if (!body.ContainsKey(slot))
            {
                continue;
            }

            body[slot] = new Dictionary<string, double>
            {
                ["start_seconds"] = Math.Round(seg.StartSeconds, 3),
                ["end_seconds"] = Math.Round(seg.EndSeconds, 3)
            };
        }

        return body;
    }

    private HttpClient CreateClient(ConnectorInstanceConfig config)
    {
        var client = httpClientFactory();
        client.BaseAddress = new Uri(config.BaseUrl!.TrimEnd('/'));
        client.Timeout = TimeSpan.FromSeconds(20);
        if (!string.IsNullOrWhiteSpace(config.EncryptedAuthSecret))
        {
            var token = secretProtector.Unprotect(config.EncryptedAuthSecret);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (!string.IsNullOrWhiteSpace(config.ProfileId))
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-Profile-Id", config.ProfileId);
        }

        return client;
    }

    private static void ReadSiloSlot(
        JsonElement root,
        string slot,
        SegmentKind kind,
        MediaFileItem file,
        string fileId,
        List<SegmentCandidate> target)
    {
        if (!root.TryGetProperty(slot, out var el) || el.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var start = el.TryGetProperty("start_seconds", out var s) && s.TryGetDouble(out var sv) ? sv : -1;
        var end = el.TryGetProperty("end_seconds", out var e) && e.TryGetDouble(out var ev) ? ev : -1;
        if (start >= 0 && end > start)
        {
            target.Add(new SegmentCandidate
            {
                MediaFileId = file.MediaFileId,
                Kind = kind,
                StartSeconds = start,
                EndSeconds = end,
                DurationMs = file.DurationMs,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.ExternalSeed,
                    ProviderId = "seed.player_import",
                    Confidence = 0.85,
                    UpstreamReference = $"silo:file:{fileId}:{slot}"
                }
            });
        }
    }

    private static bool TryExtractSiloFileId(
        JsonElement el,
        string expectedPath,
        int? season,
        int? episode,
        out string? fileId)
    {
        fileId = null;
        if (el.ValueKind == JsonValueKind.Object)
        {
            var fid = el.TryGetProperty("file_id", out var fEl) ? fEl.ToString() : null;
            var path = el.TryGetProperty("path", out var pEl) ? pEl.GetString() : null;
            if (!string.IsNullOrWhiteSpace(fid) &&
                !string.IsNullOrWhiteSpace(path) &&
                string.Equals(path.Replace('\\', '/'), expectedPath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                fileId = fid;
                return true;
            }

            foreach (var prop in el.EnumerateObject())
            {
                if (TryExtractSiloFileId(prop.Value, expectedPath, season, episode, out fileId))
                {
                    return true;
                }
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (TryExtractSiloFileId(item, expectedPath, season, episode, out fileId))
                {
                    return true;
                }
            }
        }

        return false;
    }
}

// ============================================================================
// 3. Tofa Connector (/api/v1/media/{mediaFileId}/quickview/segments, 1e7 ticks)
// ============================================================================

public sealed class TofaSegmentConnector(
    ISecretProtector secretProtector,
    Func<HttpClient> httpClientFactory) : ISegmentConnector
{
    public const long TofaTicksPerSecond = 10_000_000L;

    private static readonly TimeSpan FilesCacheTtl = TimeSpan.FromMinutes(2);
    private readonly ConcurrentDictionary<string, (DateTimeOffset LoadedAtUtc, List<TofaFileIndexEntry> Items)> _filesCache = new(StringComparer.Ordinal);

    private sealed record TofaFileIndexEntry(
        string MediaId,
        string MediaFileId,
        string? MediaType,
        string? Title,
        string? TmdbId,
        string? TvdbId,
        string? ImdbId,
        int? SeasonNumber,
        int? EpisodeNumber);

    public string PluginId => "connector.tofa";
    public string DisplayName => "Tofa Media Server";

    public async Task<ConnectorHealthResult> TestConnectionAsync(ConnectorInstanceConfig config, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(config.BaseUrl))
        {
            return new ConnectorHealthResult(false, "Tofa", "-", "BaseUrl is required.");
        }

        using var client = CreateClient(config);
        var resp = await client.GetAsync("/api/v1/libraries", ct);
        return resp.IsSuccessStatusCode
            ? new ConnectorHealthResult(true, "Tofa", "v1", "Connected to Tofa API v1.")
            : new ConnectorHealthResult(false, "Tofa", "v1", $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");
    }

    public async Task<TargetMediaBinding?> ResolveTargetMediaAsync(
        ConnectorInstanceConfig config,
        MediaSeries? series,
        MediaFileItem file,
        StorageMountConfig? mount,
        IPathRemapper pathRemapper,
        CancellationToken ct = default)
    {
        if (config.ExtraSettings.TryGetValue($"media_file:{file.MediaFileId}", out var pinnedMfId) &&
            !string.IsNullOrWhiteSpace(pinnedMfId))
        {
            config.ExtraSettings.TryGetValue($"media:{file.MediaFileId}", out var pinnedMediaId);
            return new TargetMediaBinding(pinnedMediaId ?? pinnedMfId, pinnedMfId, "pinned_media_file_id");
        }

        using var client = CreateClient(config);
        var targetPath = mount is not null
            ? pathRemapper.MapHubToTarget(file.CanonicalPath, mount, config.ConnectorId)
            : file.CanonicalPath;
        var normTargetPath = targetPath.Replace('\\', '/').TrimEnd('/');
        var fileName = Path.GetFileName(normTargetPath);

        // 1. Primary: Exact TMDB ID lookup (/api/v1/media/by-tmdb/{tmdb_id})
        var tmdbId = series?.ProviderIds.TmdbId?.Trim();
        if (!string.IsNullOrWhiteSpace(tmdbId))
        {
            var qs = new List<string>();
            if (file.MediaKind == MediaKind.Movie)
            {
                qs.Add("media_type=movie");
            }
            else
            {
                if (file.SeasonNumber.HasValue) qs.Add($"season={file.SeasonNumber.Value}");
                if (file.EpisodeNumber.HasValue) qs.Add($"episode={file.EpisodeNumber.Value}");
            }

            var url = $"/api/v1/media/by-tmdb/{Uri.EscapeDataString(tmdbId)}" +
                      (qs.Count > 0 ? $"?{string.Join('&', qs)}" : "");
            using var tmdbResp = await client.GetAsync(url, ct);
            if (tmdbResp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await tmdbResp.Content.ReadAsStringAsync(ct));
                var mediaId = ReadJsonString(doc.RootElement, "media_id");
                if (!string.IsNullOrWhiteSpace(mediaId) &&
                    doc.RootElement.TryGetProperty("files", out var filesArr) &&
                    filesArr.ValueKind == JsonValueKind.Array)
                {
                    var mfIds = filesArr.EnumerateArray()
                        .Select(f => ReadJsonString(f, "media_file_id"))
                        .Where(id => !string.IsNullOrWhiteSpace(id))
                        .Cast<string>()
                        .ToList();

                    if (mfIds.Count == 1)
                    {
                        return new TargetMediaBinding(mediaId, mfIds[0], "tofa_by_tmdb");
                    }

                    if (mfIds.Count > 1)
                    {
                        // Multi-version episode: disambiguate via segments-overview file_path
                        var disambiguated = await ResolveFromSegmentsOverviewAsync(client, mediaId, file, normTargetPath, fileName, ct);
                        return disambiguated ?? new TargetMediaBinding(mediaId, mfIds[0], "tofa_by_tmdb");
                    }
                }
            }
        }

        // 2. Secondary: Cached /api/v1/media/files index (supports tvdb/imdb/tmdb/title without search language mismatch)
        var indexedFiles = await GetOrLoadMediaFilesIndexAsync(client, config, ct);
        if (indexedFiles.Count > 0)
        {
            var tvdbId = series?.ProviderIds.TvdbId?.Trim();
            var imdbId = series?.ProviderIds.ImdbId?.Trim();

            var byExtId = indexedFiles.Where(item =>
                ((!string.IsNullOrWhiteSpace(tmdbId) && string.Equals(item.TmdbId, tmdbId, StringComparison.OrdinalIgnoreCase)) ||
                 (!string.IsNullOrWhiteSpace(tvdbId) && string.Equals(item.TvdbId, tvdbId, StringComparison.OrdinalIgnoreCase)) ||
                 (!string.IsNullOrWhiteSpace(imdbId) && string.Equals(item.ImdbId, imdbId, StringComparison.OrdinalIgnoreCase))) &&
                ((file.MediaKind == MediaKind.Movie && string.Equals(item.MediaType, "movie", StringComparison.OrdinalIgnoreCase)) ||
                 (item.SeasonNumber == file.SeasonNumber && item.EpisodeNumber == file.EpisodeNumber)))
                .ToList();

            if (byExtId.Count == 1)
            {
                return new TargetMediaBinding(byExtId[0].MediaId, byExtId[0].MediaFileId, "tofa_media_files_id");
            }
            if (byExtId.Count > 1)
            {
                var disambiguated = await ResolveFromSegmentsOverviewAsync(client, byExtId[0].MediaId, file, normTargetPath, fileName, ct);
                return disambiguated ?? new TargetMediaBinding(byExtId[0].MediaId, byExtId[0].MediaFileId, "tofa_media_files_id");
            }

            var wantedTitles = new[] { series?.Title, series?.OriginalTitle, series?.EnglishTitle, file.SeriesTitle, file.Title }
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(NormalizeTitleKey)
                .Where(t => t.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (wantedTitles.Count > 0)
            {
                var byTitle = indexedFiles.Where(item =>
                    !string.IsNullOrWhiteSpace(item.Title) &&
                    wantedTitles.Contains(NormalizeTitleKey(item.Title)) &&
                    ((file.MediaKind == MediaKind.Movie && string.Equals(item.MediaType, "movie", StringComparison.OrdinalIgnoreCase)) ||
                     (item.SeasonNumber == file.SeasonNumber && item.EpisodeNumber == file.EpisodeNumber)))
                    .ToList();

                if (byTitle.Count > 0)
                {
                    return new TargetMediaBinding(byTitle[0].MediaId, byTitle[0].MediaFileId, "tofa_media_files_title");
                }
            }
        }

        // 3. Tertiary: /api/v1/search + segments-overview fallback
        var queries = new[] { series?.OriginalTitle, series?.Title, file.Title }
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(2);

        foreach (var rawQuery in queries)
        {
            var q = Uri.EscapeDataString(rawQuery!);
            using var searchResp = await client.GetAsync($"/api/v1/search?q={q}", ct);
            if (!searchResp.IsSuccessStatusCode)
            {
                continue;
            }

            using var searchDoc = JsonDocument.Parse(await searchResp.Content.ReadAsStringAsync(ct));
            var mediaIds = ExtractCandidateIds(searchDoc.RootElement);

            foreach (var mediaId in mediaIds.Take(5))
            {
                var binding = await ResolveFromSegmentsOverviewAsync(client, mediaId, file, normTargetPath, fileName, ct);
                if (binding is not null)
                {
                    return binding;
                }
            }
        }

        return null;
    }

    private async Task<List<TofaFileIndexEntry>> GetOrLoadMediaFilesIndexAsync(
        HttpClient client,
        ConnectorInstanceConfig config,
        CancellationToken ct)
    {
        var cacheKey = $"{config.ConnectorId}|{config.BaseUrl}";
        if (_filesCache.TryGetValue(cacheKey, out var cached) &&
            DateTimeOffset.UtcNow - cached.LoadedAtUtc < FilesCacheTtl)
        {
            return cached.Items;
        }

        var list = new List<TofaFileIndexEntry>();
        string? after = null;

        for (var page = 0; page < 20; page++)
        {
            var url = "/api/v1/media/files?limit=500" +
                      (string.IsNullOrWhiteSpace(after) ? "" : $"&after={Uri.EscapeDataString(after)}");
            using var resp = await client.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
            {
                break;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    var mediaId = ReadJsonString(el, "media_id");
                    var mfId = ReadJsonString(el, "media_file_id");
                    if (string.IsNullOrWhiteSpace(mediaId) || string.IsNullOrWhiteSpace(mfId))
                    {
                        continue;
                    }

                    list.Add(new TofaFileIndexEntry(
                        MediaId: mediaId,
                        MediaFileId: mfId,
                        MediaType: ReadJsonString(el, "media_type"),
                        Title: ReadJsonString(el, "title"),
                        TmdbId: ReadJsonString(el, "tmdb_id"),
                        TvdbId: ReadJsonString(el, "tvdb_id"),
                        ImdbId: ReadJsonString(el, "imdb_id"),
                        SeasonNumber: ReadJsonInt(el, "season_number"),
                        EpisodeNumber: ReadJsonInt(el, "episode_number")));
                }
            }

            after = ReadJsonString(doc.RootElement, "next_after");
            if (string.IsNullOrWhiteSpace(after))
            {
                break;
            }
        }

        if (list.Count > 0)
        {
            _filesCache[cacheKey] = (DateTimeOffset.UtcNow, list);
        }

        return list;
    }

    private static async Task<TargetMediaBinding?> ResolveFromSegmentsOverviewAsync(
        HttpClient client,
        string mediaId,
        MediaFileItem file,
        string normTargetPath,
        string fileName,
        CancellationToken ct)
    {
        using var ovResp = await client.GetAsync($"/api/v1/media/{Uri.EscapeDataString(mediaId)}/quickview/segments-overview", ct);
        if (!ovResp.IsSuccessStatusCode)
        {
            return null;
        }

        using var ovDoc = JsonDocument.Parse(await ovResp.Content.ReadAsStringAsync(ct));
        if (!ovDoc.RootElement.TryGetProperty("files", out var filesArr) || filesArr.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        TargetMediaBinding? seFallback = null;
        foreach (var fEl in filesArr.EnumerateArray())
        {
            var mfId = ReadJsonString(fEl, "media_file_id");
            if (string.IsNullOrWhiteSpace(mfId))
            {
                continue;
            }

            var remotePath = ReadJsonString(fEl, "file_path");
            if (!string.IsNullOrWhiteSpace(remotePath))
            {
                var normRemote = remotePath.Replace('\\', '/').TrimEnd('/');
                if (string.Equals(normRemote, normTargetPath, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(fileName) &&
                     string.Equals(Path.GetFileName(normRemote), fileName, StringComparison.OrdinalIgnoreCase)))
                {
                    return new TargetMediaBinding(mediaId, mfId, "segments_overview_path");
                }
            }

            var sn = ReadJsonInt(fEl, "season_number");
            var en = ReadJsonInt(fEl, "episode_number");

            if (seFallback is null &&
                ((file.MediaKind == MediaKind.Movie && sn is null) ||
                 (sn == file.SeasonNumber && en == file.EpisodeNumber)))
            {
                seFallback = new TargetMediaBinding(mediaId, mfId, "segments_overview");
            }
        }

        return seFallback;
    }

    public async Task<IReadOnlyList<SegmentCandidate>> PullExistingSegmentsAsync(
        ConnectorInstanceConfig config,
        MediaFileItem file,
        TargetMediaBinding binding,
        CancellationToken ct = default)
    {
        var mediaFileId = binding.TargetFileId ?? binding.TargetItemId;
        using var client = CreateClient(config);

        // 1. Direct per-file segments endpoint (/api/v1/media/{media_file_id}/quickview/segments)
        using var directResp = await client.GetAsync($"/api/v1/media/{Uri.EscapeDataString(mediaFileId)}/quickview/segments", ct);
        if (directResp.IsSuccessStatusCode)
        {
            using var directDoc = JsonDocument.Parse(await directResp.Content.ReadAsStringAsync(ct));
            if (directDoc.RootElement.TryGetProperty("items", out var itemsArr) && itemsArr.ValueKind == JsonValueKind.Array)
            {
                return ParseTofaSegmentsArray(itemsArr, file, mediaFileId);
            }
        }

        // 2. Fallback: segments-overview
        using var resp = await client.GetAsync($"/api/v1/media/{Uri.EscapeDataString(binding.TargetItemId)}/quickview/segments-overview", ct);
        if (!resp.IsSuccessStatusCode)
        {
            return [];
        }

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("files", out var filesArr) || filesArr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        foreach (var fEl in filesArr.EnumerateArray())
        {
            var mfId = ReadJsonString(fEl, "media_file_id");
            if (mfId == mediaFileId &&
                fEl.TryGetProperty("segments", out var segArr) &&
                segArr.ValueKind == JsonValueKind.Array)
            {
                return ParseTofaSegmentsArray(segArr, file, mediaFileId);
            }
        }

        return [];
    }

    private static List<SegmentCandidate> ParseTofaSegmentsArray(JsonElement segArr, MediaFileItem file, string mediaFileId)
    {
        var list = new List<SegmentCandidate>();
        foreach (var seg in segArr.EnumerateArray())
        {
            var segType = seg.TryGetProperty("segment_type", out var st) ? st.GetString() : null;
            var startTicks = seg.TryGetProperty("start_ticks", out var sEl) && sEl.TryGetInt64(out var sv) ? sv : -1;
            var endTicks = seg.TryGetProperty("end_ticks", out var eEl) && eEl.TryGetInt64(out var ev) ? ev : -1;
            if (startTicks < 0 || endTicks <= startTicks)
            {
                continue;
            }

            var kind = segType switch
            {
                "intro" => SegmentKind.Intro,
                "outro" => SegmentKind.Credits,
                "recap" => SegmentKind.Recap,
                "preview" => SegmentKind.Preview,
                "commercial" => SegmentKind.Commercial,
                _ => (SegmentKind?)null
            };

            if (kind.HasValue)
            {
                list.Add(new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId,
                    Kind = kind.Value,
                    StartSeconds = startTicks / (double)TofaTicksPerSecond,
                    EndSeconds = endTicks / (double)TofaTicksPerSecond,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.ExternalSeed,
                        ProviderId = "seed.player_import",
                        Confidence = 0.85,
                        UpstreamReference = $"tofa:file:{mediaFileId}:{segType}"
                    }
                });
            }
        }

        return list;
    }

    public async Task PushSegmentsAsync(
        ConnectorInstanceConfig config,
        MediaFileItem file,
        StorageMountConfig? mount,
        TargetMediaBinding binding,
        IReadOnlyList<ProjectedSegmentPayload> projectedSegments,
        CancellationToken ct = default)
    {
        var mediaFileId = binding.TargetFileId ?? binding.TargetItemId;
        using var client = CreateClient(config);

        // Fetch existing segment IDs via direct endpoint first, falling back to segments-overview
        var existingByType = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var directResp = await client.GetAsync($"/api/v1/media/{Uri.EscapeDataString(mediaFileId)}/quickview/segments", ct);
        if (directResp.IsSuccessStatusCode)
        {
            using var directDoc = JsonDocument.Parse(await directResp.Content.ReadAsStringAsync(ct));
            if (directDoc.RootElement.TryGetProperty("items", out var itemsArr) && itemsArr.ValueKind == JsonValueKind.Array)
            {
                CollectExistingSegmentIds(itemsArr, existingByType);
            }
        }
        else
        {
            using var ovResp = await client.GetAsync($"/api/v1/media/{Uri.EscapeDataString(binding.TargetItemId)}/quickview/segments-overview", ct);
            if (ovResp.IsSuccessStatusCode)
            {
                using var ovDoc = JsonDocument.Parse(await ovResp.Content.ReadAsStringAsync(ct));
                if (ovDoc.RootElement.TryGetProperty("files", out var filesArr) && filesArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var fEl in filesArr.EnumerateArray())
                    {
                        if (ReadJsonString(fEl, "media_file_id") == mediaFileId &&
                            fEl.TryGetProperty("segments", out var segs) && segs.ValueKind == JsonValueKind.Array)
                        {
                            CollectExistingSegmentIds(segs, existingByType);
                        }
                    }
                }
            }
        }

        var desiredTypes = projectedSegments.Select(p => p.TargetKindName).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Delete removed segment types
        foreach (var (segType, segId) in existingByType)
        {
            if (!desiredTypes.Contains(segType))
            {
                var delResp = await client.DeleteAsync(
                    $"/api/v1/media/{Uri.EscapeDataString(mediaFileId)}/quickview/segments/{Uri.EscapeDataString(segId)}",
                    ct);
                delResp.EnsureSuccessStatusCode();
            }
        }

        // Upsert desired segment types
        foreach (var p in projectedSegments)
        {
            var startTicks = (long)Math.Round(p.StartSeconds * TofaTicksPerSecond);
            var endTicks = (long)Math.Round(p.EndSeconds * TofaTicksPerSecond);

            if (existingByType.TryGetValue(p.TargetKindName, out var existingId))
            {
                var putResp = await client.PutAsJsonAsync(
                    $"/api/v1/media/{Uri.EscapeDataString(mediaFileId)}/quickview/segments/{Uri.EscapeDataString(existingId)}",
                    new { start_ticks = startTicks, end_ticks = endTicks },
                    ct);
                putResp.EnsureSuccessStatusCode();
            }
            else
            {
                var postResp = await client.PostAsJsonAsync(
                    $"/api/v1/media/{Uri.EscapeDataString(mediaFileId)}/quickview/segments",
                    new { segment_type = p.TargetKindName, start_ticks = startTicks, end_ticks = endTicks },
                    ct);
                postResp.EnsureSuccessStatusCode();
            }
        }
    }

    private static void CollectExistingSegmentIds(JsonElement segs, Dictionary<string, string> existingByType)
    {
        foreach (var s in segs.EnumerateArray())
        {
            var id = ReadJsonString(s, "id");
            var st = ReadJsonString(s, "segment_type");
            if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(st))
            {
                existingByType[st] = id;
            }
        }
    }

    private HttpClient CreateClient(ConnectorInstanceConfig config)
    {
        var client = httpClientFactory();
        client.BaseAddress = new Uri(config.BaseUrl!.TrimEnd('/'));
        client.Timeout = TimeSpan.FromSeconds(20);
        if (!string.IsNullOrWhiteSpace(config.EncryptedAuthSecret))
        {
            var token = secretProtector.Unprotect(config.EncryptedAuthSecret);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (!string.IsNullOrWhiteSpace(config.ProfileId))
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("X-Profile-Id", config.ProfileId);
        }

        return client;
    }

    private static string NormalizeTitleKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    private static string? ReadJsonString(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v) || v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }
        return v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString();
    }

    private static int? ReadJsonInt(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v))
        {
            return null;
        }
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n))
        {
            return n;
        }
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var parsed))
        {
            return parsed;
        }
        return null;
    }

    private static List<string> ExtractCandidateIds(JsonElement el)
    {
        var ids = new List<string>();
        void Walk(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                if (node.TryGetProperty("id", out var idEl))
                {
                    var s = idEl.ToString();
                    if (!string.IsNullOrWhiteSpace(s) && !ids.Contains(s))
                    {
                        ids.Add(s);
                    }
                }

                foreach (var p in node.EnumerateObject())
                {
                    Walk(p.Value);
                }
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in node.EnumerateArray())
                {
                    Walk(item);
                }
            }
        }

        Walk(el);
        return ids;
    }
}

// ============================================================================
// 4. Sidecar .edl Connector (Atomic UTF-8 + edl-managed.json Ownership Safety)
// ============================================================================

public sealed class EdlSidecarConnector(string dataDirectory) : ISegmentConnector
{
    private readonly SemaphoreSlim _manifestLock = new(1, 1);
    private string ManifestFilePath => Path.Combine(dataDirectory, "edl-managed.json");

    public string PluginId => "connector.edl";
    public string DisplayName => "MPlayer / Kodi / Infuse .edl Sidecar";

    public Task<ConnectorHealthResult> TestConnectionAsync(ConnectorInstanceConfig config, CancellationToken ct = default) =>
        Task.FromResult(new ConnectorHealthResult(true, "EDL Sidecar Writer", "1.0", "Managed .edl sidecar writer active."));

    public Task<TargetMediaBinding?> ResolveTargetMediaAsync(
        ConnectorInstanceConfig config,
        MediaSeries? series,
        MediaFileItem file,
        StorageMountConfig? mount,
        IPathRemapper pathRemapper,
        CancellationToken ct = default)
    {
        var edlPath = Path.ChangeExtension(file.CanonicalPath, ".edl");
        return Task.FromResult<TargetMediaBinding?>(new TargetMediaBinding(edlPath, edlPath, "sidecar_path"));
    }

    public Task<IReadOnlyList<SegmentCandidate>> PullExistingSegmentsAsync(
        ConnectorInstanceConfig config,
        MediaFileItem file,
        TargetMediaBinding binding,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SegmentCandidate>>([]);

    public async Task PushSegmentsAsync(
        ConnectorInstanceConfig config,
        MediaFileItem file,
        StorageMountConfig? mount,
        TargetMediaBinding binding,
        IReadOnlyList<ProjectedSegmentPayload> projectedSegments,
        CancellationToken ct = default)
    {
        if (mount is { ReadOnly: true })
        {
            throw new InvalidOperationException($"Cannot write .edl on read-only mount '{mount.Name}'.");
        }

        var edlPath = binding.TargetFileId ?? Path.ChangeExtension(file.CanonicalPath, ".edl");

        await _manifestLock.WaitAsync(ct);
        try
        {
            var managed = await LoadManagedManifestAsync(ct);

            if (projectedSegments.Count == 0)
            {
                // Ownership guardrail: ONLY delete .edl if TimeNotch created/managed it!
                if (managed.ContainsKey(edlPath) && File.Exists(edlPath))
                {
                    File.Delete(edlPath);
                }

                if (managed.Remove(edlPath))
                {
                    await SaveManagedManifestAsync(managed, ct);
                }

                return;
            }

            var content = FormatEdlLines(projectedSegments, config.Policy.EdlActionCode);
            var tmpPath = $"{edlPath}.tmp";
            await File.WriteAllTextAsync(tmpPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);
            File.Move(tmpPath, edlPath, overwrite: true);

            managed[edlPath] = file.CanonicalPath;
            await SaveManagedManifestAsync(managed, ct);
        }
        finally
        {
            _manifestLock.Release();
        }
    }

    public static string FormatEdlLines(IReadOnlyList<ProjectedSegmentPayload> segments, int defaultAction = 2)
    {
        var sb = new StringBuilder();
        foreach (var s in segments.OrderBy(x => x.StartSeconds))
        {
            var action = s.EdlActionCode ?? defaultAction;
            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "{0:0.###}\t{1:0.###}\t{2}\n",
                s.StartSeconds,
                s.EndSeconds,
                action);
        }

        return sb.ToString();
    }

    private async Task<Dictionary<string, string>> LoadManagedManifestAsync(CancellationToken ct)
    {
        if (!File.Exists(ManifestFilePath))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var json = await File.ReadAllTextAsync(ManifestFilePath, ct);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                   ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private async Task SaveManagedManifestAsync(Dictionary<string, string> manifest, CancellationToken ct)
    {
        Directory.CreateDirectory(dataDirectory);
        var json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(ManifestFilePath, json, ct);
    }
}
