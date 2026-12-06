// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 InoriHimea (intro-skipper GPL-3.0, combined under GPLv3 Sec. 13)

using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;

namespace TimeNotch.Analyzers.BuiltIn.Community;

public abstract class RateLimitedCommunitySource(
    Func<HttpClient> httpClientFactory,
    TimeSpan minInterval)
{
    public const string DefaultUserAgent = "TimeNotch/1.0.0 (+https://github.com/InoriHimea/timenotch)";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _lastRequestUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _coolDownUntilUtc = DateTimeOffset.MinValue;

    protected async Task<JsonDocument?> GetJsonRateLimitedAsync(string url, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (now < _coolDownUntilUtc)
            {
                return null;
            }

            var elapsed = now - _lastRequestUtc;
            if (elapsed < minInterval)
            {
                await Task.Delay(minInterval - elapsed, ct);
            }

            using var client = httpClientFactory();
            client.Timeout = TimeSpan.FromSeconds(15);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);

            using var resp = await client.SendAsync(req, ct);
            _lastRequestUtc = DateTimeOffset.UtcNow;

            if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retryDelta = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(5);
                _coolDownUntilUtc = DateTimeOffset.UtcNow.Add(retryDelta);
                return null;
            }

            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await resp.Content.ReadAsStringAsync(ct);
            return string.IsNullOrWhiteSpace(json) ? null : JsonDocument.Parse(json);
        }
        finally
        {
            _gate.Release();
        }
    }
}

// ============================================================================
// 1. IntroDB (https://api.introdb.app/segments)
// ============================================================================

public sealed class IntroDbCommunitySource(Func<HttpClient> httpClientFactory)
    : RateLimitedCommunitySource(httpClientFactory, TimeSpan.FromMilliseconds(1000)), ICommunitySegmentSource
{
    public string PluginId => "community.introdb";
    public int Priority => 10;

    public async Task<IReadOnlyList<SegmentCandidate>> QueryAsync(
        MediaSeries? series,
        MediaFileItem file,
        CancellationToken ct = default)
    {
        var imdb = series?.ProviderIds.ImdbId ?? file.EpisodeProviderIds.ImdbId;
        if (string.IsNullOrWhiteSpace(imdb))
        {
            return [];
        }

        string url;
        if (file.MediaKind == MediaKind.Movie)
        {
            url = $"https://api.introdb.app/segments?imdb_id={Uri.EscapeDataString(imdb)}&is_movie=true";
        }
        else if (file.SeasonNumber is >= 1 && file.EpisodeNumber is >= 1)
        {
            url = $"https://api.introdb.app/segments?imdb_id={Uri.EscapeDataString(imdb)}&season={file.SeasonNumber}&episode={file.EpisodeNumber}";
        }
        else
        {
            return [];
        }

        using var doc = await GetJsonRateLimitedAsync(url, ct);
        if (doc is null)
        {
            return [];
        }

        var results = new List<SegmentCandidate>();
        TryReadIntroDbRange(doc.RootElement, "intro", SegmentKind.Intro, file, results);
        TryReadIntroDbRange(doc.RootElement, "outro", SegmentKind.Credits, file, results);
        return results;
    }

    private static void TryReadIntroDbRange(
        JsonElement root,
        string propName,
        SegmentKind kind,
        MediaFileItem file,
        List<SegmentCandidate> target)
    {
        if (!root.TryGetProperty(propName, out var el) || el.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (el.TryGetProperty("start_sec", out var sProp) && sProp.TryGetDouble(out var start) &&
            el.TryGetProperty("end_sec", out var eProp) && eProp.TryGetDouble(out var end) &&
            end > start && start >= 0)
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
                    OriginKind = SegmentOriginKind.ThirdPartyPlatform,
                    ProviderId = "community.introdb",
                    Confidence = 0.75
                }
            });
        }
    }
}

// ============================================================================
// 2. TheIntroDB (https://api.theintrodb.org/v4/media)
// ============================================================================

public sealed class TheIntroDbCommunitySource(Func<HttpClient> httpClientFactory)
    : RateLimitedCommunitySource(httpClientFactory, TimeSpan.FromMilliseconds(400)), ICommunitySegmentSource
{
    public string PluginId => "community.theintrodb";
    public int Priority => 20;

    public async Task<IReadOnlyList<SegmentCandidate>> QueryAsync(
        MediaSeries? series,
        MediaFileItem file,
        CancellationToken ct = default)
    {
        var ids = series?.ProviderIds ?? file.EpisodeProviderIds;
        var queries = new List<string>();

        if (!string.IsNullOrWhiteSpace(ids.TvdbId) && ids.TvdbId.All(char.IsDigit))
        {
            queries.Add($"tvdb_id={ids.TvdbId}");
        }

        if (!string.IsNullOrWhiteSpace(ids.TmdbId) && ids.TmdbId.All(char.IsDigit))
        {
            queries.Add($"tmdb_id={ids.TmdbId}");
        }

        if (!string.IsNullOrWhiteSpace(ids.ImdbId))
        {
            queries.Add($"imdb_id={Uri.EscapeDataString(ids.ImdbId)}");
        }

        foreach (var idParam in queries)
        {
            var url = $"https://api.theintrodb.org/v4/media?{idParam}";
            if (file.MediaKind != MediaKind.Movie)
            {
                if (file.SeasonNumber is null || file.EpisodeNumber is null)
                {
                    return [];
                }

                url += $"&season={file.SeasonNumber}&episode={file.EpisodeNumber}";
            }

            if (file.DurationMs > 0)
            {
                url += $"&duration_ms={file.DurationMs}";
            }

            url += "&details=true";

            using var doc = await GetJsonRateLimitedAsync(url, ct);
            if (doc is null || !doc.RootElement.TryGetProperty("type", out _))
            {
                continue;
            }

            long refDurMs = doc.RootElement.TryGetProperty("group_duration_ms", out var gd) && gd.TryGetInt64(out var gdVal)
                ? gdVal
                : file.DurationMs;

            // Enforce 5s release duration tolerance
            if (file.DurationMs > 0 && refDurMs > 0 && Math.Abs(file.DurationMs - refDurMs) > 5000)
            {
                continue;
            }

            var output = new List<SegmentCandidate>();
            ReadTheIntroDbArray(doc.RootElement, "intro", SegmentKind.Intro, file, refDurMs, output);
            ReadTheIntroDbArray(doc.RootElement, "credits", SegmentKind.Credits, file, refDurMs, output);
            ReadTheIntroDbArray(doc.RootElement, "recap", SegmentKind.Recap, file, refDurMs, output);
            ReadTheIntroDbArray(doc.RootElement, "preview", SegmentKind.Preview, file, refDurMs, output);
            if (output.Count > 0)
            {
                return output;
            }
        }

        return [];
    }

    private static void ReadTheIntroDbArray(
        JsonElement root,
        string propName,
        SegmentKind kind,
        MediaFileItem file,
        long refDurMs,
        List<SegmentCandidate> output)
    {
        if (!root.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var fileDurSec = (file.DurationMs > 0 ? file.DurationMs : refDurMs) / 1000.0;
        foreach (var item in arr.EnumerateArray())
        {
            var hasStart = item.TryGetProperty("start_ms", out var s) && s.ValueKind == JsonValueKind.Number;
            var hasEnd = item.TryGetProperty("end_ms", out var e) && e.ValueKind == JsonValueKind.Number;
            if (!hasStart && !hasEnd)
            {
                continue;
            }

            var startMs = hasStart ? s.GetDouble() : 0.0;
            var endMs = hasEnd ? e.GetDouble() : fileDurSec * 1000.0;
            var startSec = startMs / 1000.0;
            var endSec = endMs / 1000.0;

            if (endSec > startSec && endSec > 0 && (fileDurSec <= 0 || endSec <= fileDurSec + 5.0))
            {
                output.Add(new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId,
                    Kind = kind,
                    StartSeconds = startSec,
                    EndSeconds = endSec,
                    DurationMs = refDurMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.ThirdPartyPlatform,
                        ProviderId = "community.theintrodb",
                        Confidence = 0.80
                    }
                });
                break;
            }
        }
    }
}

// ============================================================================
// 3. AniSkip + ARM v2 Multi-Season MAL Resolver (arm.haglund.dev)
// ============================================================================

public sealed class AniSkipCommunitySource(Func<HttpClient> httpClientFactory)
    : RateLimitedCommunitySource(httpClientFactory, TimeSpan.FromMilliseconds(500)), ICommunitySegmentSource
{
    private readonly ConcurrentDictionary<string, int?> _armCache = new(StringComparer.OrdinalIgnoreCase);

    public string PluginId => "community.aniskip";
    public int Priority => 30;

    public async Task<IReadOnlyList<SegmentCandidate>> QueryAsync(
        MediaSeries? series,
        MediaFileItem file,
        CancellationToken ct = default)
    {
        var ep = file.MediaKind == MediaKind.Movie ? 1 : file.EpisodeNumber;
        if (ep is null or < 1)
        {
            return [];
        }

        var malId = await ResolveSeasonMalIdAsync(series, file, ct);
        if (malId is null or <= 0)
        {
            return [];
        }

        var url = $"https://api.aniskip.com/v2/skip-times/{malId}/{ep}?types=op&types=ed&types=mixed-op&types=mixed-ed&episodeLength=0";
        using var doc = await GetJsonRateLimitedAsync(url, ct);
        if (doc is null ||
            !doc.RootElement.TryGetProperty("results", out var results) ||
            results.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var candidates = new List<SegmentCandidate>();
        var hasOp = false;
        var hasEd = false;

        foreach (var item in results.EnumerateArray())
        {
            var skipType = item.TryGetProperty("skipType", out var st) ? st.GetString() : null;
            if (skipType is null || !item.TryGetProperty("interval", out var interval))
            {
                continue;
            }

            if (!interval.TryGetProperty("startTime", out var sEl) || !sEl.TryGetDouble(out var start) ||
                !interval.TryGetProperty("endTime", out var eEl) || !eEl.TryGetDouble(out var end) ||
                end <= start)
            {
                continue;
            }

            var epLenSec = item.TryGetProperty("episodeLength", out var el) && el.TryGetDouble(out var lVal) ? lVal : 0;
            var refDurMs = epLenSec > 0 ? (long)Math.Round(epLenSec * 1000.0) : file.DurationMs;

            if (file.DurationMs > 0 && refDurMs > 0 && Math.Abs(file.DurationMs - refDurMs) > 5000)
            {
                continue;
            }

            if ((skipType == "op" || (skipType == "mixed-op" && !hasOp)) && !hasOp)
            {
                hasOp = skipType == "op";
                candidates.RemoveAll(c => c.Kind == SegmentKind.Intro);
                candidates.Add(new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = start,
                    EndSeconds = end,
                    DurationMs = refDurMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.ThirdPartyPlatform,
                        ProviderId = "community.aniskip",
                        Confidence = 0.78,
                        UpstreamReference = $"mal:{malId}:ep{ep}:{skipType}"
                    }
                });
            }
            else if ((skipType == "ed" || (skipType == "mixed-ed" && !hasEd)) && !hasEd)
            {
                hasEd = skipType == "ed";
                candidates.RemoveAll(c => c.Kind == SegmentKind.Credits);
                candidates.Add(new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = start,
                    EndSeconds = end,
                    DurationMs = refDurMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.ThirdPartyPlatform,
                        ProviderId = "community.aniskip",
                        Confidence = 0.78,
                        UpstreamReference = $"mal:{malId}:ep{ep}:{skipType}"
                    }
                });
            }
        }

        return candidates;
    }

    private async Task<int?> ResolveSeasonMalIdAsync(MediaSeries? series, MediaFileItem file, CancellationToken ct)
    {
        var ids = series?.ProviderIds ?? file.EpisodeProviderIds;
        var season = file.EffectiveSeasonNumber ?? 1;

        // Season 1 or Movie can directly use series MalId
        if ((season == 1 || file.MediaKind == MediaKind.Movie) &&
            int.TryParse(ids.MalId, out var directMal) && directMal > 0)
        {
            return directMal;
        }

        // Single-season AniList / AniDB lookup via ARM v2
        if (season == 1 || file.MediaKind == MediaKind.Movie)
        {
            if (!string.IsNullOrWhiteSpace(ids.AniListId))
            {
                var found = await QueryArmSingleAsync("anilist", ids.AniListId, ct);
                if (found.HasValue) return found;
            }

            if (!string.IsNullOrWhiteSpace(ids.AniDbId))
            {
                var found = await QueryArmSingleAsync("anidb", ids.AniDbId, ct);
                if (found.HasValue) return found;
            }
        }

        // Multi-season lookup via ARM v2 (thetvdb -> themoviedb -> imdb) with split-cour ambiguity guard
        if (!string.IsNullOrWhiteSpace(ids.TvdbId))
        {
            var found = await QueryArmSeriesSeasonAsync("thetvdb", ids.TvdbId, season, file.MediaKind == MediaKind.Movie, ct);
            if (found.HasValue) return found;
        }

        if (!string.IsNullOrWhiteSpace(ids.TmdbId))
        {
            var found = await QueryArmSeriesSeasonAsync("themoviedb", ids.TmdbId, season, file.MediaKind == MediaKind.Movie, ct);
            if (found.HasValue) return found;
        }

        if (!string.IsNullOrWhiteSpace(ids.ImdbId))
        {
            var found = await QueryArmSeriesSeasonAsync("imdb", ids.ImdbId, season, file.MediaKind == MediaKind.Movie, ct);
            if (found.HasValue) return found;
        }

        return null;
    }

    private async Task<int?> QueryArmSingleAsync(string source, string id, CancellationToken ct)
    {
        var cacheKey = $"single:{source}:{id}";
        if (_armCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        using var doc = await GetJsonRateLimitedAsync($"https://arm.haglund.dev/api/v2/ids?source={source}&id={Uri.EscapeDataString(id)}", ct);
        int? result = doc is not null &&
                      doc.RootElement.TryGetProperty("myanimelist", out var malProp) &&
                      malProp.ValueKind == JsonValueKind.Number &&
                      malProp.TryGetInt32(out var mal) && mal > 0
            ? mal
            : null;

        _armCache[cacheKey] = result;
        return result;
    }

    private async Task<int?> QueryArmSeriesSeasonAsync(string source, string id, int season, bool isMovie, CancellationToken ct)
    {
        var cacheKey = $"multi:{source}:{id}:s{season}:m{isMovie}";
        if (_armCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        using var doc = await GetJsonRateLimitedAsync($"https://arm.haglund.dev/api/v2/{source}?id={Uri.EscapeDataString(id)}", ct);
        if (doc is null)
        {
            return null;
        }

        var items = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement.EnumerateArray().ToList()
            : [doc.RootElement];

        var matchedMalIds = new HashSet<int>();
        foreach (var entry in items)
        {
            if (!entry.TryGetProperty("myanimelist", out var malEl) ||
                malEl.ValueKind != JsonValueKind.Number ||
                !malEl.TryGetInt32(out var malId) || malId <= 0)
            {
                continue;
            }

            var media = entry.TryGetProperty("media", out var mEl) ? mEl.GetString() : null;
            int? tvdbSeason = entry.TryGetProperty("thetvdb-season", out var ts) && ts.ValueKind == JsonValueKind.Number ? ts.GetInt32() : null;
            int? tmdbSeason = entry.TryGetProperty("themoviedb-season", out var ms) && ms.ValueKind == JsonValueKind.Number ? ms.GetInt32() : null;

            if (isMovie)
            {
                if (string.Equals(media, "MOVIE", StringComparison.OrdinalIgnoreCase) ||
                    (media is null && tvdbSeason is null && tmdbSeason is null))
                {
                    matchedMalIds.Add(malId);
                }
            }
            else if (!string.Equals(media, "MOVIE", StringComparison.OrdinalIgnoreCase))
            {
                var seasonMatches = source switch
                {
                    "thetvdb" => tvdbSeason == season || (tvdbSeason is null && tmdbSeason is null && season == 1),
                    "themoviedb" => tmdbSeason == season || (tmdbSeason is null && tvdbSeason is null && season == 1),
                    _ => tvdbSeason == season || tmdbSeason == season || (tvdbSeason is null && tmdbSeason is null && season == 1)
                };

                if (seasonMatches)
                {
                    matchedMalIds.Add(malId);
                }
            }
        }

        // Split-cour guard: refuse ambiguous mappings when multiple distinct MAL IDs match the same season
        int? resolved = matchedMalIds.Count == 1 ? matchedMalIds.First() : null;
        _armCache[cacheKey] = resolved;
        return resolved;
    }
}
