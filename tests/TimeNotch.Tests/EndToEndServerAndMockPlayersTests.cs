// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.Benchmark;
using TimeNotch.Core.Orchestration;
using Xunit;

namespace TimeNotch.Tests;

[Collection("ServerE2E")]
public sealed class EndToEndServerAndMockPlayersTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task FullHttpPipeline_WithMockJellyfinAndSilo_ProjectsReconcilesRepairsAndBenchmarks()
    {
        var tempDataDir = Path.Combine(Path.GetTempPath(), $"tn-e2e-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDataDir);

        var prevDataDir = Environment.GetEnvironmentVariable("TIMENOTCH_DATA_DIR");
        Environment.SetEnvironmentVariable("TIMENOTCH_DATA_DIR", tempDataDir);

        await using var mockPlayer = new MockPlayerHttpServer();
        mockPlayer.Start();

        try
        {
            await using var factory = new WebApplicationFactory<Program>();
            using var client = factory.CreateClient();

            // 1. Health & overview
            var healthResp = await client.GetAsync("/healthz");
            Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);

            var overviewResp = await client.GetAsync("/api/v1/system/overview");
            Assert.Equal(HttpStatusCode.OK, overviewResp.StatusCode);

            // 2. Global analyzer settings GET -> PUT -> RESET
            var putAnalyzer = await client.PutAsJsonAsync("/api/v1/settings/analyzer", new GlobalAnalyzerSettings
            {
                EnableDerivedPreview = true,
                EnableBoundarySnapToCut = true,
                BoundarySnapSearchRadiusSeconds = 4.0,
                PlaybackTranscodeMode = HardwareTranscodeMode.Vaapi
            }, WebJson);
            putAnalyzer.EnsureSuccessStatusCode();
            var savedAnalyzer = await putAnalyzer.Content.ReadFromJsonAsync<GlobalAnalyzerSettings>(WebJson);
            Assert.True(savedAnalyzer!.EnableDerivedPreview);
            Assert.Equal(HardwareTranscodeMode.Vaapi, savedAnalyzer.PlaybackTranscodeMode);

            var resetAnalyzer = await client.PostAsync("/api/v1/settings/analyzer/reset", null);
            resetAnalyzer.EnsureSuccessStatusCode();
            var defaultedAnalyzer = await resetAnalyzer.Content.ReadFromJsonAsync<GlobalAnalyzerSettings>(WebJson);
            Assert.False(defaultedAnalyzer!.EnableDerivedPreview);

            // 3. Global delivery policy: +2s start offset for Intro
            var putPolicy = await client.PutAsJsonAsync("/api/v1/delivery-policy/global", new
            {
                policy = new ConnectorDeliveryPolicy
                {
                    PerKindStartOffset = new Dictionary<SegmentKind, double> { [SegmentKind.Intro] = 2.0 },
                    OutroTailBufferSeconds = 5.0
                },
                reprojectAll = false
            }, WebJson);
            putPolicy.EnsureSuccessStatusCode();

            // 4. Seed catalog item directly into app's IDataStoreProvider
            Guid fileId;
            var jellyfinItemGuid = Guid.NewGuid().ToString("D");
            const string siloFileId = "silo-file-101";
            var mediaPath = Path.Combine(tempDataDir, "MockShow", "Season 01", "MockShow - S01E01.mkv");

            using (var scope = factory.Services.CreateScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IDataStoreProvider>();
                var series = await store.MediaCatalog.UpsertSeriesAsync(new MediaSeries
                {
                    Title = "MockShow",
                    RootPath = Path.Combine(tempDataDir, "MockShow")
                });
                var file = await store.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
                {
                    SeriesId = series.SeriesId,
                    StorageMountId = "m-e2e",
                    Title = "MockShow S01E01",
                    RelativePath = "MockShow/Season 01/MockShow - S01E01.mkv",
                    CanonicalPath = mediaPath,
                    MediaKind = MediaKind.Episode,
                    SeriesTitle = series.Title,
                    SeasonNumber = 1,
                    EpisodeNumber = 1,
                    DurationMs = 1_440_000
                });
                fileId = file.MediaFileId;
            }

            mockPlayer.JellyfinItemId = jellyfinItemGuid;
            mockPlayer.JellyfinItemPath = mediaPath;
            mockPlayer.SiloFileId = siloFileId;

            // 5. Create Jellyfin & Silo connectors pointing to local MockPlayerHttpServer
            var createJf = await client.PostAsJsonAsync("/api/v1/connectors", new
            {
                connectorId = "jf-e2e",
                pluginId = "connector.jellyfin",
                name = "E2E Mock Jellyfin",
                baseUrl = mockPlayer.BaseUrl,
                plainAuthSecret = "jf-secret-token",
                enabled = true,
                autoProjectOnChange = true,
                policy = new ConnectorDeliveryPolicy { OverrideGlobalPolicy = false }
            }, WebJson);
            createJf.EnsureSuccessStatusCode();

            var createSilo = await client.PostAsJsonAsync("/api/v1/connectors", new
            {
                connectorId = "silo-e2e",
                pluginId = "connector.silo",
                name = "E2E Mock Silo",
                baseUrl = mockPlayer.BaseUrl,
                plainAuthSecret = "silo-secret-token",
                enabled = true,
                autoProjectOnChange = true,
                policy = new ConnectorDeliveryPolicy
                {
                    OverrideGlobalPolicy = false,
                    SiloCreditsMode = SiloCreditsDeliveryMode.RemapToRecapPureSkip
                },
                extraSettings = new Dictionary<string, string> { [$"file:{fileId}"] = siloFileId }
            }, WebJson);
            createSilo.EnsureSuccessStatusCode();

            // 6. Test live HTTP handshake against Mock Jellyfin & Mock Silo
            var testJf = await client.PostAsync("/api/v1/connectors/jf-e2e/test", null);
            testJf.EnsureSuccessStatusCode();
            var jfHealth = await testJf.Content.ReadFromJsonAsync<ConnectorHealthResult>(WebJson);
            Assert.True(jfHealth!.Connected);

            var testSilo = await client.PostAsync("/api/v1/connectors/silo-e2e/test", null);
            testSilo.EnsureSuccessStatusCode();
            var siloHealth = await testSilo.Content.ReadFromJsonAsync<ConnectorHealthResult>(WebJson);
            Assert.True(siloHealth!.Connected);

            // 7. Save Intro (90..180) and Credits (1350..1440) -> triggers real HTTP projection!
            var saveIntro = await client.PutAsJsonAsync($"/api/v1/files/{fileId}/segments", new
            {
                kind = SegmentKind.Intro,
                startSeconds = 90.0,
                endSeconds = 180.0
            }, WebJson);
            saveIntro.EnsureSuccessStatusCode();

            var saveCredits = await client.PutAsJsonAsync($"/api/v1/files/{fileId}/segments", new
            {
                kind = SegmentKind.Credits,
                startSeconds = 1350.0,
                endSeconds = 1440.0
            }, WebJson);
            saveCredits.EnsureSuccessStatusCode();

            // Verify Mock Jellyfin received Intro shifted by +2s global offset (92..180) and Outro capped at duration-5s (1350..1435)
            Assert.True(mockPlayer.JellyfinSegments.TryGetValue(jellyfinItemGuid, out var jfPushed));
            Assert.Contains(jfPushed!, s => s.Type.Equals("Intro", StringComparison.OrdinalIgnoreCase) && Math.Abs(s.StartSeconds - 92.0) < 0.05 && Math.Abs(s.EndSeconds - 180.0) < 0.05);
            Assert.Contains(jfPushed!, s => s.Type.Equals("Outro", StringComparison.OrdinalIgnoreCase) && Math.Abs(s.StartSeconds - 1350.0) < 0.05 && Math.Abs(s.EndSeconds - 1435.0) < 0.05);

            // Verify Mock Silo received Credits remapped to 'recap' slot!
            Assert.True(mockPlayer.SiloMarkers.TryGetValue(siloFileId, out var siloPushed));
            Assert.True(siloPushed!.ContainsKey("intro"));
            Assert.True(siloPushed.ContainsKey("recap"));
            Assert.False(siloPushed.ContainsKey("credits"));

            // 8. Verify audit history endpoint
            var auditList = await client.GetFromJsonAsync<List<SegmentAuditEntry>>($"/api/v1/files/{fileId}/audit-history", WebJson);
            Assert.NotNull(auditList);
            Assert.Equal(2, auditList!.Count);

            // 9. Reconcile Jellyfin (initially Synced)
            var reconOkResp = await client.PostAsJsonAsync("/api/v1/connectors/jf-e2e/reconcile", new { autoRepair = false }, WebJson);
            reconOkResp.EnsureSuccessStatusCode();
            var reconOk = await reconOkResp.Content.ReadFromJsonAsync<ConnectorReconcileReport>(WebJson);
            Assert.Equal(1, reconOk!.SyncedCount);
            Assert.Equal(0, reconOk.DriftedCount);

            // 10. Tamper with Mock Jellyfin's Intro (+6s drift), reconcile detects Drifted, then autoRepair fixes it!
            mockPlayer.JellyfinSegments[jellyfinItemGuid] =
            [
                new MockJfSegment("Intro", 98.0, 180.0),
                new MockJfSegment("Outro", 1350.0, 1435.0)
            ];

            var reconDriftResp = await client.PostAsJsonAsync("/api/v1/connectors/jf-e2e/reconcile", new { autoRepair = false }, WebJson);
            reconDriftResp.EnsureSuccessStatusCode();
            var reconDrift = await reconDriftResp.Content.ReadFromJsonAsync<ConnectorReconcileReport>(WebJson);
            Assert.Equal(1, reconDrift!.DriftedCount);
            Assert.Equal(0, reconDrift.SyncedCount);

            var reconRepairResp = await client.PostAsJsonAsync("/api/v1/connectors/jf-e2e/reconcile", new { autoRepair = true }, WebJson);
            reconRepairResp.EnsureSuccessStatusCode();
            var reconRepair = await reconRepairResp.Content.ReadFromJsonAsync<ConnectorReconcileReport>(WebJson);
            Assert.Equal(1, reconRepair!.RepairedCount);
            Assert.Equal(1, reconRepair.SyncedCount);
            Assert.Equal(0, reconRepair.DriftedCount);

            // 11. Benchmark export (sanitized) + evaluate round-trip
            var exportedDs = await client.GetFromJsonAsync<BenchmarkDataset>("/api/v1/benchmark/export?verifiedOnly=true", WebJson);
            Assert.NotNull(exportedDs);
            Assert.Single(exportedDs!.Seasons);
            var exportedJson = JsonSerializer.Serialize(exportedDs, WebJson);
            Assert.DoesNotContain(tempDataDir, exportedJson, StringComparison.OrdinalIgnoreCase);

            var evalResp = await client.PostAsJsonAsync("/api/v1/benchmark/evaluate", exportedDs, WebJson);
            evalResp.EnsureSuccessStatusCode();
            var evalReport = await evalResp.Content.ReadFromJsonAsync<BenchmarkEvaluationReport>(WebJson);
            Assert.Equal(1, evalReport!.TotalEpisodes);

            // 8. Guardrail profiles & Review Queue HTTP endpoints
            var profilesJson = await client.GetStringAsync("/api/v1/settings/guardrail-profiles");
            Assert.Contains("\"anime\"", profilesJson, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"series\"", profilesJson, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"movie\"", profilesJson, StringComparison.OrdinalIgnoreCase);

            var reviewQueue = await client.GetFromJsonAsync<ReviewQueueResponse>("/api/v1/segments/review-queue", WebJson);
            Assert.NotNull(reviewQueue);
            Assert.Equal(1, reviewQueue!.TotalFiles);
            Assert.Equal(1, reviewQueue.VerifiedFiles);
            Assert.Equal(0, reviewQueue.ConflictedCount);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIMENOTCH_DATA_DIR", prevDataDir);
            if (Directory.Exists(tempDataDir))
            {
                try { Directory.Delete(tempDataDir, recursive: true); } catch { /* ignore */ }
            }
        }
    }

    private sealed record MockJfSegment(string Type, double StartSeconds, double EndSeconds);

    private sealed class MockPlayerHttpServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();
        private Task? _loopTask;

        public string BaseUrl { get; private set; } = string.Empty;
        public string JellyfinItemId { get; set; } = Guid.NewGuid().ToString("D");
        public string JellyfinItemPath { get; set; } = string.Empty;
        public string SiloFileId { get; set; } = "silo-1";

        public ConcurrentDictionary<string, List<MockJfSegment>> JellyfinSegments { get; } = new(StringComparer.OrdinalIgnoreCase);
        public ConcurrentDictionary<string, Dictionary<string, (double Start, double End)>> SiloMarkers { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Start()
        {
            var port = GetFreePort();
            BaseUrl = $"http://127.0.0.1:{port}";
            _listener.Prefixes.Add($"{BaseUrl}/");
            _listener.Start();
            _loopTask = Task.Run(() => ServeLoopAsync(_cts.Token));
        }

        private async Task ServeLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync();
                }
                catch
                {
                    break;
                }

                try
                {
                    await HandleRequestAsync(ctx);
                }
                catch
                {
                    ctx.Response.StatusCode = 500;
                    ctx.Response.Close();
                }
            }
        }

        private async Task HandleRequestAsync(HttpListenerContext ctx)
        {
            var path = ctx.Request.Url?.AbsolutePath ?? "/";
            var method = ctx.Request.HttpMethod.ToUpperInvariant();

            if (path.Equals("/System/Info", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(ctx, new { ServerName = "MockJellyfin", Version = "10.10.3" });
                return;
            }

            if (path.Equals("/Items", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(ctx, new
                {
                    Items = new[]
                    {
                        new { Id = JellyfinItemId, Path = JellyfinItemPath, ParentIndexNumber = 1, IndexNumber = 1 }
                    }
                });
                return;
            }

            if (path.StartsWith("/MediaSegmentsApi/", StringComparison.OrdinalIgnoreCase) && method == "PUT")
            {
                var itemId = path["/MediaSegmentsApi/".Length..];
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var raw = await reader.ReadToEndAsync();
                using var doc = JsonDocument.Parse(raw);
                var list = new List<MockJfSegment>();
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var type = (el.TryGetProperty("type", out var t1) ? t1 : el.GetProperty("Type")).GetString() ?? "Intro";
                    var start = (el.TryGetProperty("startTicks", out var s1) ? s1 : el.GetProperty("StartTicks")).GetInt64() / 10_000_000.0;
                    var end = (el.TryGetProperty("endTicks", out var e1) ? e1 : el.GetProperty("EndTicks")).GetInt64() / 10_000_000.0;
                    list.Add(new MockJfSegment(type, start, end));
                }
                JellyfinSegments[itemId] = list;
                await WriteJsonAsync(ctx, new { ok = true });
                return;
            }

            if (path.StartsWith("/MediaSegments/", StringComparison.OrdinalIgnoreCase) && method == "GET")
            {
                var itemId = path["/MediaSegments/".Length..];
                var segs = JellyfinSegments.TryGetValue(itemId, out var list) ? list : [];
                await WriteJsonAsync(ctx, new
                {
                    Items = segs.Select(s => new
                    {
                        Type = s.Type,
                        StartTicks = (long)Math.Round(s.StartSeconds * 10_000_000),
                        EndTicks = (long)Math.Round(s.EndSeconds * 10_000_000)
                    })
                });
                return;
            }

            if (path.Equals("/api/v2/libraries", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(ctx, new[] { new { id = "lib-1", name = "Anime" } });
                return;
            }

            if (path.StartsWith("/api/v2/markers/files/", StringComparison.OrdinalIgnoreCase))
            {
                var fileId = Uri.UnescapeDataString(path["/api/v2/markers/files/".Length..]);
                if (method == "PUT")
                {
                    using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                    var raw = await reader.ReadToEndAsync();
                    using var doc = JsonDocument.Parse(raw);
                    var map = new Dictionary<string, (double Start, double End)>(StringComparer.OrdinalIgnoreCase);
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.Object)
                        {
                            var s = prop.Value.GetProperty("start_seconds").GetDouble();
                            var e = prop.Value.GetProperty("end_seconds").GetDouble();
                            map[prop.Name] = (s, e);
                        }
                    }
                    SiloMarkers[fileId] = map;
                    await WriteJsonAsync(ctx, new { ok = true });
                    return;
                }

                if (method == "GET")
                {
                    var map = SiloMarkers.TryGetValue(fileId, out var m) ? m : new();
                    var respObj = new Dictionary<string, object?>
                    {
                        ["intro"] = map.TryGetValue("intro", out var i) ? new { start_seconds = i.Start, end_seconds = i.End } : null,
                        ["credits"] = map.TryGetValue("credits", out var c) ? new { start_seconds = c.Start, end_seconds = c.End } : null,
                        ["recap"] = map.TryGetValue("recap", out var r) ? new { start_seconds = r.Start, end_seconds = r.End } : null,
                        ["preview"] = map.TryGetValue("preview", out var p) ? new { start_seconds = p.Start, end_seconds = p.End } : null
                    };
                    await WriteJsonAsync(ctx, respObj);
                    return;
                }
            }

            ctx.Response.StatusCode = 404;
            ctx.Response.Close();
        }

        private static async Task WriteJsonAsync(HttpListenerContext ctx, object payload)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/json";
            ctx.Response.ContentLength64 = bytes.Length;
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }

        private static int GetFreePort()
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            return ((IPEndPoint)l.LocalEndpoint).Port;
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { /* ignore */ }
            _listener.Close();
            if (_loopTask is not null)
            {
                try { await _loopTask; } catch { /* ignore */ }
            }
            _cts.Dispose();
        }
    }
}
