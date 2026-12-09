// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;

namespace TimeNotch.Registry.GitHub;

public sealed class GitHubRegistryPlugin(
    ISecretProtector secretProtector,
    Func<HttpClient>? httpClientFactory = null) : ITimeNotchPlugin
{
    public GitHubRegistryPlugin()
        : this(new PassthroughProtector(), () => new HttpClient())
    {
    }

    public PluginManifest Manifest { get; } = new()
    {
        Id = "registry.github",
        Name = "Git + GitHub Pages Static Central Registry",
        Version = "1.0.0",
        Axes = [PluginExtensionAxis.RegistrySync],
        Description = "Synchronizes sanitized canonical segment packs to a sharded Git repository via single atomic GitHub Git Trees commits and pulls instant multi-ID lookups from GitHub Pages / Cloudflare Pages."
    };

    public void Register(IPluginRegistrar registrar)
    {
        registrar.RegisterRegistrySyncProvider(
            new GitHubRegistryProvider(secretProtector, httpClientFactory ?? (() => new HttpClient())));
    }

    private sealed class PassthroughProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string Unprotect(string protectedPayload) => protectedPayload;
    }
}

// ============================================================================
// Public Deterministic Central Registry Pack DTOs (Zero Local Paths / Secrets)
// ============================================================================

public sealed record RegistrySeriesMetaPack
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("title")]
    public required string Title { get; init; }

    [JsonPropertyName("original_title")]
    public string? OriginalTitle { get; init; }

    [JsonPropertyName("english_title")]
    public string? EnglishTitle { get; init; }

    [JsonPropertyName("year")]
    public int? Year { get; init; }

    [JsonPropertyName("is_anime")]
    public bool IsAnime { get; init; }

    [JsonPropertyName("ids")]
    public required Dictionary<string, string> Ids { get; init; }
}

public sealed record RegistrySeasonPack
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("namespace")]
    public required string Namespace { get; init; }

    [JsonPropertyName("primary_id")]
    public required string PrimaryId { get; init; }

    [JsonPropertyName("season")]
    public required int Season { get; init; }

    [JsonPropertyName("episodes")]
    public required IReadOnlyList<RegistryEpisodeEntry> Episodes { get; init; }
}

public sealed record RegistryEpisodeEntry
{
    [JsonPropertyName("episode")]
    public required int Episode { get; init; }

    [JsonPropertyName("variants")]
    public required IReadOnlyList<RegistryVariantEntry> Variants { get; init; }
}

public sealed record RegistryVariantEntry
{
    [JsonPropertyName("duration_ms")]
    public required long DurationMs { get; init; }

    [JsonPropertyName("segments")]
    public required IReadOnlyList<RegistrySegmentEntry> Segments { get; init; }
}

public sealed record RegistrySegmentEntry
{
    [JsonPropertyName("kind")]
    public required string Kind { get; init; }

    [JsonPropertyName("start_sec")]
    public required double StartSeconds { get; init; }

    [JsonPropertyName("end_sec")]
    public required double EndSeconds { get; init; }

    [JsonPropertyName("origin")]
    public required string Origin { get; init; }

    [JsonPropertyName("provider")]
    public required string Provider { get; init; }

    [JsonPropertyName("confidence")]
    public required double Confidence { get; init; }

    [JsonPropertyName("verified")]
    public required bool Verified { get; init; }
}

public sealed class GitHubRegistryProvider(
    ISecretProtector secretProtector,
    Func<HttpClient> httpClientFactory) : IRegistrySyncProvider
{
    private static readonly JsonSerializerOptions PackJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string PluginId => "registry.github";

    public static (string Namespace, string PrimaryId, string Bucket)? ResolvePrimaryShard(ExternalProviderIds ids)
    {
        if (!string.IsNullOrWhiteSpace(ids.TmdbId) && long.TryParse(ids.TmdbId, out var tmdbNum))
        {
            return ("tmdb", ids.TmdbId.Trim(), (Math.Abs(tmdbNum) % 100).ToString("D2"));
        }

        if (!string.IsNullOrWhiteSpace(ids.BangumiId) && long.TryParse(ids.BangumiId, out var bgmNum))
        {
            return ("bangumi", ids.BangumiId.Trim(), (Math.Abs(bgmNum) % 100).ToString("D2"));
        }

        if (!string.IsNullOrWhiteSpace(ids.TvdbId) && long.TryParse(ids.TvdbId, out var tvdbNum))
        {
            return ("tvdb", ids.TvdbId.Trim(), (Math.Abs(tvdbNum) % 100).ToString("D2"));
        }

        return null;
    }

    public IReadOnlyList<RegistryFilePackEntry> BuildSanitizedPacks(
        RegistrySyncConfig config,
        IReadOnlyList<MediaSeries> allSeries,
        IReadOnlyList<MediaFileItem> allFiles,
        IReadOnlyList<CanonicalSegment> allSegments)
    {
        var seriesById = allSeries.ToDictionary(s => s.SeriesId);
        var filesById = allFiles.ToDictionary(f => f.MediaFileId);

        var eligibleSegments = allSegments
            .Where(s => config.AllowedPushOrigins.Contains(s.Provenance.OriginKind))
            .Where(s => s.Provenance.OriginKind == SegmentOriginKind.ManualUser ||
                        s.Provenance.Confidence >= config.MinConfidenceToPush)
            .ToList();

        var packs = new List<RegistryFilePackEntry>();
        var emittedSeriesMeta = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var groupedBySeriesSeason = eligibleSegments
            .Where(s => filesById.ContainsKey(s.MediaFileId))
            .Select(s => (Segment: s, File: filesById[s.MediaFileId]))
            .Where(x => x.File.SeriesId.HasValue && seriesById.ContainsKey(x.File.SeriesId.Value) && x.File.EpisodeNumber.HasValue)
            .GroupBy(x => (SeriesId: x.File.SeriesId!.Value, Season: x.File.SeasonNumber ?? 1));

        foreach (var group in groupedBySeriesSeason.OrderBy(g => g.Key.SeriesId).ThenBy(g => g.Key.Season))
        {
            var series = seriesById[group.Key.SeriesId];
            var shard = ResolvePrimaryShard(series.ProviderIds);
            if (shard is null)
            {
                continue;
            }

            var baseDir = $"data/series/{shard.Value.Namespace}/{shard.Value.Bucket}/{shard.Value.PrimaryId}";
            if (emittedSeriesMeta.Add(baseDir))
            {
                var idsDict = BuildSanitizedIdDictionary(series.ProviderIds);
                var metaPack = new RegistrySeriesMetaPack
                {
                    Title = series.Title,
                    OriginalTitle = series.OriginalTitle,
                    EnglishTitle = series.EnglishTitle,
                    Year = series.Year,
                    IsAnime = series.IsAnime,
                    Ids = idsDict
                };
                packs.Add(new RegistryFilePackEntry($"{baseDir}/meta.json", JsonSerializer.Serialize(metaPack, PackJsonOptions) + "\n"));
            }

            var episodes = group
                .GroupBy(x => x.File.EpisodeNumber!.Value)
                .OrderBy(eg => eg.Key)
                .Select(eg =>
                {
                    // Cluster files whose durations fall within ±1500ms into a single variant bucket so
                    // duplicate/multi-release files of the same cut never collide or emit duplicate kinds.
                    var orderedByDur = eg
                        .Select(v => (DurMs: v.Segment.DurationMs > 0 ? v.Segment.DurationMs : v.File.DurationMs, Item: v))
                        .Where(x => x.DurMs > 0)
                        .OrderBy(x => x.DurMs)
                        .ToList();

                    var clusters = new List<(long AnchorDurMs, List<(CanonicalSegment Segment, MediaFileItem File)> Items)>();
                    foreach (var entry in orderedByDur)
                    {
                        if (clusters.Count == 0 ||
                            Math.Abs(entry.DurMs - clusters[^1].AnchorDurMs) > DurationVariantMatcher.DefaultToleranceMs)
                        {
                            clusters.Add((entry.DurMs, [entry.Item]));
                        }
                        else
                        {
                            clusters[^1].Items.Add(entry.Item);
                        }
                    }

                    var variants = clusters
                        .Select(cluster =>
                        {
                            var deduped = cluster.Items
                                .GroupBy(s => s.Segment.Kind)
                                .Select(kg => kg
                                    .OrderByDescending(s => s.Segment.Provenance.VerificationState == SegmentVerificationState.UserVerified)
                                    .ThenByDescending(s => (int)s.Segment.Provenance.OriginKind)
                                    .ThenByDescending(s => s.Segment.Provenance.Confidence)
                                    .ThenByDescending(s => s.Segment.UpdatedAtUtc)
                                    .First())
                                .OrderBy(s => s.Segment.StartSeconds)
                                .ThenBy(s => s.Segment.Kind)
                                .Select(s => new RegistrySegmentEntry
                                {
                                    Kind = s.Segment.Kind.ToString().ToLowerInvariant(),
                                    StartSeconds = Math.Round(s.Segment.StartSeconds, 3),
                                    EndSeconds = Math.Round(s.Segment.EndSeconds, 3),
                                    Origin = s.Segment.Provenance.OriginKind.ToString(),
                                    Provider = s.Segment.Provenance.ProviderId,
                                    Confidence = Math.Round(s.Segment.Provenance.Confidence, 3),
                                    Verified = s.Segment.Provenance.VerificationState == SegmentVerificationState.UserVerified
                                })
                                .ToList();

                            return new RegistryVariantEntry
                            {
                                DurationMs = cluster.AnchorDurMs,
                                Segments = deduped
                            };
                        })
                        .ToList();

                    return new RegistryEpisodeEntry
                    {
                        Episode = eg.Key,
                        Variants = variants
                    };
                })
                .ToList();

            var seasonPack = new RegistrySeasonPack
            {
                Namespace = shard.Value.Namespace,
                PrimaryId = shard.Value.PrimaryId,
                Season = group.Key.Season,
                Episodes = episodes
            };

            var seasonFile = $"{baseDir}/s{group.Key.Season:D2}.json";
            packs.Add(new RegistryFilePackEntry(seasonFile, JsonSerializer.Serialize(seasonPack, PackJsonOptions) + "\n"));
        }

        return [.. packs.OrderBy(p => p.RelativeGitPath, StringComparer.Ordinal)];
    }

    public async Task<IReadOnlyList<SegmentCandidate>> PullSeasonCandidatesAsync(
        RegistrySyncConfig config,
        MediaSeries series,
        IReadOnlyList<MediaFileItem> seasonFiles,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(config.PagesBaseUrl) || seasonFiles.Count == 0)
        {
            return [];
        }

        var season = seasonFiles[0].SeasonNumber ?? 1;
        var baseUrl = config.PagesBaseUrl.TrimEnd('/');
        using var client = httpClientFactory();
        client.Timeout = TimeSpan.FromSeconds(15);
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "TimeNotch/1.0.0");

        RegistrySeasonPack? pack = null;
        var shard = ResolvePrimaryShard(series.ProviderIds);
        if (shard is not null)
        {
            var directUrl = $"{baseUrl}/v1/series/{shard.Value.Namespace}/{shard.Value.PrimaryId}/s{season:D2}.json";
            var directResp = await client.GetAsync(directUrl, ct);
            if (directResp.IsSuccessStatusCode)
            {
                pack = await directResp.Content.ReadFromJsonAsync<RegistrySeasonPack>(cancellationToken: ct);
            }
        }

        if (pack is null)
        {
            // Try cross-ID static pointer lookup (/v1/lookup/{tmdb|tvdb|bangumi|mal|imdb|anilist}/{id}.json)
            var lookups = new (string Source, string? Id)[]
            {
                ("tmdb", series.ProviderIds.TmdbId),
                ("tvdb", series.ProviderIds.TvdbId),
                ("bangumi", series.ProviderIds.BangumiId),
                ("mal", series.ProviderIds.MalId),
                ("imdb", series.ProviderIds.ImdbId),
                ("anilist", series.ProviderIds.AniListId)
            };

            foreach (var (src, id) in lookups)
            {
                if (string.IsNullOrWhiteSpace(id)) continue;
                var ptrResp = await client.GetAsync($"{baseUrl}/v1/lookup/{src}/{Uri.EscapeDataString(id.Trim())}.json", ct);
                if (!ptrResp.IsSuccessStatusCode) continue;
                using var ptrDoc = JsonDocument.Parse(await ptrResp.Content.ReadAsStringAsync(ct));
                if (ptrDoc.RootElement.TryGetProperty("series_base", out var sbProp) && !string.IsNullOrWhiteSpace(sbProp.GetString()))
                {
                    var fallbackUrl = $"{baseUrl}/{sbProp.GetString()!.TrimStart('/')}/s{season:D2}.json";
                    var resp = await client.GetAsync(fallbackUrl, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        pack = await resp.Content.ReadFromJsonAsync<RegistrySeasonPack>(cancellationToken: ct);
                        if (pack is not null) break;
                    }
                }
            }
        }

        if (pack is null)
        {
            return [];
        }

        return MatchPackToSeasonFiles(pack, seasonFiles, config.DurationToleranceMs);
    }

    public static IReadOnlyList<SegmentCandidate> MatchPackToSeasonFiles(
        RegistrySeasonPack pack,
        IReadOnlyList<MediaFileItem> seasonFiles,
        long durationToleranceMs = DurationVariantMatcher.DefaultToleranceMs)
    {
        var results = new List<SegmentCandidate>();
        var epMap = pack.Episodes.ToDictionary(e => e.Episode);

        foreach (var file in seasonFiles)
        {
            if (!file.EpisodeNumber.HasValue || !epMap.TryGetValue(file.EpisodeNumber.Value, out var epEntry))
            {
                continue;
            }

            // Pick best duration variant within ±toleranceMs
            var matchingVariant = epEntry.Variants
                .Where(v => DurationVariantMatcher.IsMatch(file.DurationMs, v.DurationMs, durationToleranceMs))
                .OrderBy(v => file.DurationMs > 0 && v.DurationMs > 0 ? Math.Abs(file.DurationMs - v.DurationMs) : 0)
                .FirstOrDefault();

            if (matchingVariant is null)
            {
                continue;
            }

            foreach (var seg in matchingVariant.Segments)
            {
                if (!Enum.TryParse<SegmentKind>(seg.Kind, ignoreCase: true, out var kind))
                {
                    continue;
                }

                results.Add(new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId,
                    Kind = kind,
                    StartSeconds = seg.StartSeconds,
                    EndSeconds = seg.EndSeconds,
                    DurationMs = matchingVariant.DurationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.CentralRegistry,
                        ProviderId = "registry.github",
                        Confidence = seg.Confidence,
                        VerificationState = seg.Verified
                            ? SegmentVerificationState.AutoConfirmed
                            : SegmentVerificationState.Unverified,
                        UpstreamReference = $"{pack.Namespace}:{pack.PrimaryId}:s{pack.Season:D2}e{epEntry.Episode:D2}"
                    }
                });
            }
        }

        return results;
    }

    public async Task<RegistryPushSummary> PushSanitizedBatchAsync(
        RegistrySyncConfig config,
        IReadOnlyList<MediaSeries> allSeries,
        IReadOnlyList<MediaFileItem> allFiles,
        IReadOnlyList<CanonicalSegment> allSegments,
        CancellationToken ct = default)
    {
        var packs = BuildSanitizedPacks(config, allSeries, allFiles, allSegments);
        if (packs.Count == 0)
        {
            return new RegistryPushSummary(false, 0, 0, null, "No eligible segments matched the push filter.", []);
        }

        if (string.IsNullOrWhiteSpace(config.RepositoryOwner) ||
            string.IsNullOrWhiteSpace(config.RepositoryName) ||
            string.IsNullOrWhiteSpace(config.EncryptedAccessToken))
        {
            return new RegistryPushSummary(
                false,
                packs.Count(p => p.RelativeGitPath.EndsWith("meta.json", StringComparison.Ordinal)),
                allSegments.Count,
                null,
                "当前为只读拉取模式；如需推送至 Git 中央库，请设置环境变量 TIMENOTCH_REGISTRY_TOKEN（如需自定义仓库可同时设置 TIMENOTCH_REGISTRY_REPO）。",
                [.. packs.Select(p => p.RelativeGitPath)]);
        }

        var token = secretProtector.Unprotect(config.EncryptedAccessToken);
        using var client = httpClientFactory();
        client.BaseAddress = new Uri("https://api.github.com");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "TimeNotch/1.0.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");

        var repoPath = $"/repos/{config.RepositoryOwner}/{config.RepositoryName}";

        // 1. Resolve current branch HEAD SHA
        var refResp = await client.GetAsync($"{repoPath}/git/ref/heads/{config.Branch}", ct);
        refResp.EnsureSuccessStatusCode();
        using var refDoc = JsonDocument.Parse(await refResp.Content.ReadAsStringAsync(ct));
        var headCommitSha = refDoc.RootElement.GetProperty("object").GetProperty("sha").GetString()!;

        // 2. Resolve base tree SHA
        var commitResp = await client.GetAsync($"{repoPath}/git/commits/{headCommitSha}", ct);
        commitResp.EnsureSuccessStatusCode();
        using var commitDoc = JsonDocument.Parse(await commitResp.Content.ReadAsStringAsync(ct));
        var baseTreeSha = commitDoc.RootElement.GetProperty("tree").GetProperty("sha").GetString()!;

        // 3. Create single Git Tree containing all updated JSON pack files
        var treeEntries = packs.Select(p => new
        {
            path = p.RelativeGitPath,
            mode = "100644",
            type = "blob",
            content = p.JsonContent
        }).ToArray();

        var createTreeResp = await client.PostAsJsonAsync(
            $"{repoPath}/git/trees",
            new { base_tree = baseTreeSha, tree = treeEntries },
            ct);
        createTreeResp.EnsureSuccessStatusCode();
        using var newTreeDoc = JsonDocument.Parse(await createTreeResp.Content.ReadAsStringAsync(ct));
        var newTreeSha = newTreeDoc.RootElement.GetProperty("sha").GetString()!;

        if (string.Equals(newTreeSha, baseTreeSha, StringComparison.OrdinalIgnoreCase))
        {
            return new RegistryPushSummary(
                false,
                packs.Count(p => p.RelativeGitPath.EndsWith("meta.json", StringComparison.Ordinal)),
                0,
                headCommitSha,
                "Central registry is already up to date (zero diff).",
                []);
        }

        // 4. Create single atomic commit & advance branch ref
        var seriesCount = packs.Count(p => p.RelativeGitPath.EndsWith("meta.json", StringComparison.Ordinal));
        var createCommitResp = await client.PostAsJsonAsync(
            $"{repoPath}/git/commits",
            new
            {
                message = $"chore(segments): sync {seriesCount} series ({packs.Count} files) via TimeNotch",
                tree = newTreeSha,
                parents = new[] { headCommitSha }
            },
            ct);
        createCommitResp.EnsureSuccessStatusCode();
        using var createdCommitDoc = JsonDocument.Parse(await createCommitResp.Content.ReadAsStringAsync(ct));
        var newCommitSha = createdCommitDoc.RootElement.GetProperty("sha").GetString()!;

        var updateRefResp = await client.PatchAsJsonAsync(
            $"{repoPath}/git/refs/heads/{config.Branch}",
            new { sha = newCommitSha, force = false },
            ct);
        updateRefResp.EnsureSuccessStatusCode();

        return new RegistryPushSummary(
            true,
            seriesCount,
            allSegments.Count,
            newCommitSha,
            $"Pushed {packs.Count} sanitized files in single commit {newCommitSha[..7]}.",
            [.. packs.Select(p => p.RelativeGitPath)]);
    }

    private static Dictionary<string, string> BuildSanitizedIdDictionary(ExternalProviderIds ids)
    {
        var dict = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(ids.TmdbId)) dict["tmdb"] = ids.TmdbId;
        if (!string.IsNullOrWhiteSpace(ids.TvdbId)) dict["tvdb"] = ids.TvdbId;
        if (!string.IsNullOrWhiteSpace(ids.ImdbId)) dict["imdb"] = ids.ImdbId;
        if (!string.IsNullOrWhiteSpace(ids.MalId)) dict["mal"] = ids.MalId;
        if (!string.IsNullOrWhiteSpace(ids.AniListId)) dict["anilist"] = ids.AniListId;
        if (!string.IsNullOrWhiteSpace(ids.AniDbId)) dict["anidb"] = ids.AniDbId;
        if (!string.IsNullOrWhiteSpace(ids.BangumiId)) dict["bangumi"] = ids.BangumiId;
        return new Dictionary<string, string>(dict, StringComparer.Ordinal);
    }
}
