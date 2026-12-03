// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: 2025-2026 InoriHimea, rlauuzo, AbandonedCart (EdlFileWriter & MediaSegmentsApi interoperability)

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

        var includeType = file.MediaKind == MediaKind.Movie ? "Movie" : "Episode";
        var searchTerm = Uri.EscapeDataString(file.Title);
        var url = $"/Items?Recursive=true&IncludeItemTypes={includeType}&Fields=ProviderIds,Path&Limit=50&SearchTerm={searchTerm}";

        var resp = await client.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("Items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in items.EnumerateArray())
        {
            var id = item.TryGetProperty("Id", out var idEl) ? idEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            var jfPath = item.TryGetProperty("Path", out var pEl) ? pEl.GetString() : null;
            if (!string.IsNullOrWhiteSpace(jfPath) &&
                string.Equals(NormalizePath(jfPath), NormalizePath(targetPath), StringComparison.OrdinalIgnoreCase))
            {
                return new TargetMediaBinding(id, null, "path");
            }

            var season = item.TryGetProperty("ParentIndexNumber", out var sEl) && sEl.ValueKind == JsonValueKind.Number ? sEl.GetInt32() : (int?)null;
            var episode = item.TryGetProperty("IndexNumber", out var eEl) && eEl.ValueKind == JsonValueKind.Number ? eEl.GetInt32() : (int?)null;
            if (season == file.SeasonNumber && episode == file.EpisodeNumber)
            {
                return new TargetMediaBinding(id, null, "season_episode");
            }
        }

        return null;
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

        var q = Uri.EscapeDataString(series?.Title ?? file.Title);
        var searchResp = await client.GetAsync($"/api/v2/search?q={q}", ct);
        if (!searchResp.IsSuccessStatusCode)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(await searchResp.Content.ReadAsStringAsync(ct));
        if (TryExtractSiloFileId(doc.RootElement, targetPath, file.SeasonNumber, file.EpisodeNumber, out var fileId))
        {
            return new TargetMediaBinding(fileId!, fileId, "silo_catalog");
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
        var q = Uri.EscapeDataString(series?.Title ?? file.Title);
        var searchResp = await client.GetAsync($"/api/v1/search?q={q}", ct);
        if (!searchResp.IsSuccessStatusCode)
        {
            return null;
        }

        using var searchDoc = JsonDocument.Parse(await searchResp.Content.ReadAsStringAsync(ct));
        var mediaIds = ExtractCandidateIds(searchDoc.RootElement);

        foreach (var mediaId in mediaIds.Take(5))
        {
            var ovResp = await client.GetAsync($"/api/v1/media/{Uri.EscapeDataString(mediaId)}/quickview/segments-overview", ct);
            if (!ovResp.IsSuccessStatusCode)
            {
                continue;
            }

            using var ovDoc = JsonDocument.Parse(await ovResp.Content.ReadAsStringAsync(ct));
            if (!ovDoc.RootElement.TryGetProperty("files", out var filesArr) || filesArr.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var fEl in filesArr.EnumerateArray())
            {
                var mfId = fEl.TryGetProperty("media_file_id", out var mProp) ? mProp.ToString() : null;
                if (string.IsNullOrWhiteSpace(mfId))
                {
                    continue;
                }

                int? sn = fEl.TryGetProperty("season_number", out var sProp) && sProp.ValueKind == JsonValueKind.Number ? sProp.GetInt32() : null;
                int? en = fEl.TryGetProperty("episode_number", out var eProp) && eProp.ValueKind == JsonValueKind.Number ? eProp.GetInt32() : null;

                if ((file.MediaKind == MediaKind.Movie && sn is null) ||
                    (sn == file.SeasonNumber && en == file.EpisodeNumber))
                {
                    return new TargetMediaBinding(mediaId, mfId, "segments_overview");
                }
            }
        }

        return null;
    }

    public async Task<IReadOnlyList<SegmentCandidate>> PullExistingSegmentsAsync(
        ConnectorInstanceConfig config,
        MediaFileItem file,
        TargetMediaBinding binding,
        CancellationToken ct = default)
    {
        using var client = CreateClient(config);
        var resp = await client.GetAsync($"/api/v1/media/{Uri.EscapeDataString(binding.TargetItemId)}/quickview/segments-overview", ct);
        if (!resp.IsSuccessStatusCode)
        {
            return [];
        }

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("files", out var filesArr) || filesArr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<SegmentCandidate>();
        foreach (var fEl in filesArr.EnumerateArray())
        {
            var mfId = fEl.TryGetProperty("media_file_id", out var mProp) ? mProp.ToString() : null;
            if (mfId != binding.TargetFileId ||
                !fEl.TryGetProperty("segments", out var segArr) ||
                segArr.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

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
                            UpstreamReference = $"tofa:file:{mfId}:{segType}"
                        }
                    });
                }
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

        // Fetch existing segment IDs from segments-overview if TargetItemId != TargetFileId
        var existingByType = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ovResp = await client.GetAsync($"/api/v1/media/{Uri.EscapeDataString(binding.TargetItemId)}/quickview/segments-overview", ct);
        if (ovResp.IsSuccessStatusCode)
        {
            using var ovDoc = JsonDocument.Parse(await ovResp.Content.ReadAsStringAsync(ct));
            if (ovDoc.RootElement.TryGetProperty("files", out var filesArr) && filesArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var fEl in filesArr.EnumerateArray())
                {
                    if ((fEl.TryGetProperty("media_file_id", out var mProp) ? mProp.ToString() : null) == mediaFileId &&
                        fEl.TryGetProperty("segments", out var segs) && segs.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var s in segs.EnumerateArray())
                        {
                            var id = s.TryGetProperty("id", out var idEl) ? idEl.ToString() : null;
                            var st = s.TryGetProperty("segment_type", out var stEl) ? stEl.GetString() : null;
                            if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(st))
                            {
                                existingByType[st] = id;
                            }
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

        return client;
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
