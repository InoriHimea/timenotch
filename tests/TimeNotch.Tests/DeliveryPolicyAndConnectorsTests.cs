// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Net;
using System.Text;
using TimeNotch.Connectors.BuiltIn;
using TimeNotch.Contracts.Spi;
using TimeNotch.Contracts.Models;
using TimeNotch.Core.Delivery;
using Xunit;

namespace TimeNotch.Tests;

public sealed class DeliveryPolicyAndConnectorsTests
{
    private static MediaFileItem MakeEpisode(int epNumber = 2, long durationMs = 1_440_000) => new()
    {
        MediaFileId = Guid.NewGuid(),
        SeriesId = Guid.NewGuid(),
        Title = $"Episode {epNumber:D2}",
        SeasonNumber = 1,
        EpisodeNumber = epNumber,
        StorageMountId = "mnt-1",
        RelativePath = $"Anime/Season 01/S01E{epNumber:D2}.mkv",
        CanonicalPath = $"/media/Anime/Season 01/S01E{epNumber:D2}.mkv",
        DurationMs = durationMs
    };

    private static CanonicalSegment MakeSeg(Guid fileId, SegmentKind kind, double start, double end, long durationMs = 1_440_000) => new()
    {
        MediaFileId = fileId,
        Kind = kind,
        StartSeconds = start,
        EndSeconds = end,
        DurationMs = durationMs,
        Provenance = new SegmentProvenance
        {
            OriginKind = SegmentOriginKind.LocalAnalysis,
            ProviderId = "analyzer.chapter",
            Confidence = 0.95
        }
    };

    [Fact]
    public void SiloPolicy_RemapToRecapPureSkip_MapsCreditsToRecapAndBuildsStrictPayload()
    {
        var pipeline = new DeliveryPolicyPipeline();
        var file = MakeEpisode(epNumber: 3, durationMs: 1_440_000);
        var connector = new ConnectorInstanceConfig
        {
            ConnectorId = "silo-1",
            PluginId = "connector.silo",
            Name = "Silo",
            Policy = new ConnectorDeliveryPolicy
            {
                SiloCreditsMode = SiloCreditsDeliveryMode.RemapToRecapPureSkip,
                OutroTailBufferSeconds = 5.0
            }
        };

        var canonical = new[]
        {
            MakeSeg(file.MediaFileId, SegmentKind.Recap, 0, 35),
            MakeSeg(file.MediaFileId, SegmentKind.Intro, 40, 130),
            MakeSeg(file.MediaFileId, SegmentKind.Credits, 1345, 1440)
        };

        var projected = pipeline.Transform(connector, null, file, canonical);
        Assert.Equal(2, projected.Count);
        Assert.Contains(projected, p => p.TargetKindName == "intro" && p.StartSeconds == 40 && p.EndSeconds == 130);
        // Credits remapped to "recap" and clamped to duration - 5s (1435s), replacing early recap slot
        var remapped = Assert.Single(projected, p => p.TargetKindName == "recap");
        Assert.Equal(SegmentKind.Credits, remapped.SourceKind);
        Assert.Equal(1345, remapped.StartSeconds);
        Assert.Equal(1435, remapped.EndSeconds);

        var markerBody = SiloSegmentConnector.BuildMarkerUpdateBody(projected);
        Assert.NotNull(markerBody["intro"]);
        Assert.Null(markerBody["credits"]);
        Assert.NotNull(markerBody["recap"]);
        Assert.Null(markerBody["preview"]);
    }

    [Fact]
    public void FirstEpisodeIntroPolicy_SuppressesEpisodeOneIntroOnly()
    {
        var pipeline = new DeliveryPolicyPipeline();
        var connector = new ConnectorInstanceConfig
        {
            ConnectorId = "jf-1",
            PluginId = "connector.jellyfin",
            Name = "Jellyfin",
            Policy = new ConnectorDeliveryPolicy
            {
                FirstEpisodeIntroMode = FirstEpisodeIntroMode.SuppressSkip
            }
        };

        var ep1 = MakeEpisode(epNumber: 1);
        var ep2 = MakeEpisode(epNumber: 2);

        var ep1Out = pipeline.Transform(connector, null, ep1, [MakeSeg(ep1.MediaFileId, SegmentKind.Intro, 90, 180)]);
        var ep2Out = pipeline.Transform(connector, null, ep2, [MakeSeg(ep2.MediaFileId, SegmentKind.Intro, 90, 180)]);

        Assert.Empty(ep1Out);
        var ep2Intro = Assert.Single(ep2Out);
        Assert.Equal("Intro", ep2Intro.TargetKindName);
    }

    [Fact]
    public void FirstEpisodeIntroPolicy_MarkerOnly_ForcesEdlSceneMarkerOnEpisodeOneOnly()
    {
        var pipeline = new DeliveryPolicyPipeline();
        var connector = new ConnectorInstanceConfig
        {
            ConnectorId = "edl-marker-test",
            PluginId = "connector.edl",
            Name = "EDL",
            Policy = new ConnectorDeliveryPolicy
            {
                FirstEpisodeIntroMode = FirstEpisodeIntroMode.MarkerOnly,
                EdlActionCode = 3
            }
        };

        var ep1 = MakeEpisode(epNumber: 1);
        var ep2 = MakeEpisode(epNumber: 2);

        var ep1Out = pipeline.Transform(connector, null, ep1, [MakeSeg(ep1.MediaFileId, SegmentKind.Intro, 90, 180)]);
        var ep2Out = pipeline.Transform(connector, null, ep2, [MakeSeg(ep2.MediaFileId, SegmentKind.Intro, 90, 180)]);

        Assert.Equal(2, Assert.Single(ep1Out).EdlActionCode);
        Assert.Equal(3, Assert.Single(ep2Out).EdlActionCode);
    }

    [Fact]
    public void TofaAndOffsets_AppliesGlobalAndPerKindOffsetsWithTailGuardrail()
    {
        var pipeline = new DeliveryPolicyPipeline();
        var file = MakeEpisode(epNumber: 4, durationMs: 1_440_000);
        var connector = new ConnectorInstanceConfig
        {
            ConnectorId = "tofa-1",
            PluginId = "connector.tofa",
            Name = "Tofa",
            Policy = new ConnectorDeliveryPolicy
            {
                StartOffsetSeconds = 0.5,
                EndOffsetSeconds = -0.5,
                PerKindStartOffset = new Dictionary<SegmentKind, double> { [SegmentKind.Intro] = 0.5 },
                OutroTailBufferSeconds = 5.0
            }
        };

        var canonical = new[]
        {
            MakeSeg(file.MediaFileId, SegmentKind.Intro, 90.0, 180.0),
            MakeSeg(file.MediaFileId, SegmentKind.Credits, 1340.0, 1439.0)
        };

        var projected = pipeline.Transform(connector, null, file, canonical);
        var intro = Assert.Single(projected, p => p.TargetKindName == "intro");
        var outro = Assert.Single(projected, p => p.TargetKindName == "outro");

        Assert.Equal(91.0, intro.StartSeconds);
        Assert.Equal(179.5, intro.EndSeconds);
        Assert.Equal(1340.5, outro.StartSeconds);
        Assert.Equal(1435.0, outro.EndSeconds);
    }

    [Fact]
    public async Task EdlSidecarConnector_WritesManagedEdlAndProtectsUnmanagedEdlOnClear()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"timenotch-edl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var dataDir = Path.Combine(tempRoot, "data");
            var mediaDir = Path.Combine(tempRoot, "media");
            Directory.CreateDirectory(mediaDir);

            var managedVideo = Path.Combine(mediaDir, "ep01.mkv");
            var unmanagedVideo = Path.Combine(mediaDir, "ep02.mkv");
            var unmanagedEdl = Path.ChangeExtension(unmanagedVideo, ".edl");
            await File.WriteAllTextAsync(unmanagedEdl, "10\t90\t3\n");

            var connector = new EdlSidecarConnector(dataDir);
            var cfg = new ConnectorInstanceConfig
            {
                ConnectorId = "edl-1",
                PluginId = "connector.edl",
                Name = "EDL"
            };

            var mount = new StorageMountConfig
            {
                MountId = "m1",
                Name = "Local",
                LocalMountPath = mediaDir,
                ReadOnly = false
            };

            // 1. Write managed EDL then clear -> should remove managed file
            var managedFile = MakeEpisode(1) with { CanonicalPath = managedVideo };
            var managedBinding = await connector.ResolveTargetMediaAsync(cfg, null, managedFile, mount, new StubRemapper());
            await connector.PushSegmentsAsync(cfg, managedFile, mount, managedBinding!, [
                new ProjectedSegmentPayload
                {
                    SourceKind = SegmentKind.Intro,
                    TargetKindName = "intro",
                    StartSeconds = 85.25,
                    EndSeconds = 175.5,
                    EdlActionCode = 2,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.ManualUser,
                        ProviderId = "user.workbench",
                        Confidence = 1.0
                    }
                }
            ]);

            var managedEdl = Path.ChangeExtension(managedVideo, ".edl");
            Assert.True(File.Exists(managedEdl));
            Assert.Contains("85.25\t175.5\t2", await File.ReadAllTextAsync(managedEdl));

            await connector.PushSegmentsAsync(cfg, managedFile, mount, managedBinding!, []);
            Assert.False(File.Exists(managedEdl));

            // 2. Push empty to unmanaged EDL -> ownership guardrail must NOT delete user's file
            var unmanagedFile = MakeEpisode(2) with { CanonicalPath = unmanagedVideo };
            var unmanagedBinding = await connector.ResolveTargetMediaAsync(cfg, null, unmanagedFile, mount, new StubRemapper());
            await connector.PushSegmentsAsync(cfg, unmanagedFile, mount, unmanagedBinding!, []);
            Assert.True(File.Exists(unmanagedEdl));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void GlobalDeliveryPolicy_InheritsByDefaultPreservesPluginFieldsAndHonorsConnectorOverride()
    {
        var globalPolicy = new ConnectorDeliveryPolicy
        {
            StartOffsetSeconds = 1.0,
            EndOffsetSeconds = -1.5,
            PerKindStartOffset = new Dictionary<SegmentKind, double> { [SegmentKind.Intro] = 0.5 },
            OutroTailBufferSeconds = 6.0,
            FirstEpisodeIntroMode = FirstEpisodeIntroMode.SuppressSkip
        };

        // 1. Connector without override inherits global offsets/tail while preserving SiloCreditsMode
        var siloInheriting = new ConnectorDeliveryPolicy
        {
            OverrideGlobalPolicy = false,
            SiloCreditsMode = SiloCreditsDeliveryMode.RemapToRecapPureSkip
        };
        var effSilo = DeliveryPolicyResolver.ResolveEffectivePolicy(siloInheriting, globalPolicy);
        Assert.False(DeliveryPolicyResolver.IsOverridingGlobal(siloInheriting));
        Assert.Equal(1.0, effSilo.StartOffsetSeconds);
        Assert.Equal(-1.5, effSilo.EndOffsetSeconds);
        Assert.Equal(6.0, effSilo.OutroTailBufferSeconds);
        Assert.Equal(FirstEpisodeIntroMode.SuppressSkip, effSilo.FirstEpisodeIntroMode);
        Assert.Equal(SiloCreditsDeliveryMode.RemapToRecapPureSkip, effSilo.SiloCreditsMode);

        // 2. Connector with explicit override ignores global offsets and uses its own
        var jellyfinOverride = new ConnectorDeliveryPolicy
        {
            OverrideGlobalPolicy = true,
            StartOffsetSeconds = 2.0,
            EndOffsetSeconds = 3.0,
            OutroTailBufferSeconds = 5.0
        };
        var effJf = DeliveryPolicyResolver.ResolveEffectivePolicy(jellyfinOverride, globalPolicy);
        Assert.True(DeliveryPolicyResolver.IsOverridingGlobal(jellyfinOverride));
        Assert.Equal(2.0, effJf.StartOffsetSeconds);
        Assert.Equal(3.0, effJf.EndOffsetSeconds);
        Assert.Equal(5.0, effJf.OutroTailBufferSeconds);

        // 3. Legacy connector (OverrideGlobalPolicy == null) with non-default offsets auto-detects as override;
        //    legacy connector with default shared fields auto-inherits global policy.
        var legacyCustom = new ConnectorDeliveryPolicy { StartOffsetSeconds = 2.0, EndOffsetSeconds = 3.0 };
        var legacyDefault = new ConnectorDeliveryPolicy { SiloCreditsMode = SiloCreditsDeliveryMode.RemapToRecapPureSkip };
        Assert.True(DeliveryPolicyResolver.IsOverridingGlobal(legacyCustom));
        Assert.False(DeliveryPolicyResolver.IsOverridingGlobal(legacyDefault));
        Assert.Equal(2.0, DeliveryPolicyResolver.ResolveEffectivePolicy(legacyCustom, globalPolicy).StartOffsetSeconds);
        Assert.Equal(1.0, DeliveryPolicyResolver.ResolveEffectivePolicy(legacyDefault, globalPolicy).StartOffsetSeconds);
    }

    [Fact]
    public async Task SiloConnector_ResolvesViaAdminCatalogAndItemFiles_EvenAcrossDifferentRootPaths()
    {
        var handler = new StubHttpHandler(req =>
        {
            var path = req.RequestUri!.PathAndQuery;
            if (path.StartsWith("/api/v2/admin/catalog/items", StringComparison.Ordinal))
            {
                return JsonOk("""
                {
                  "items": [
                    {
                      "content_id": "series-abc",
                      "type": "series",
                      "title": "Demo Anime",
                      "tmdb_id": "90123",
                      "versions": []
                    }
                  ],
                  "page": { "has_more": false, "next_cursor": null }
                }
                """);
            }

            if (path.StartsWith("/api/v2/admin/items/series-abc/files", StringComparison.Ordinal))
            {
                return JsonOk("""
                {
                  "items": [
                    {
                      "id": "silo-file-e02",
                      "file_path": "/volume1/different-root/Demo/S01E02.mkv",
                      "season_number": 1,
                      "episode_number": 2
                    }
                  ],
                  "page": { "has_more": false, "next_cursor": null }
                }
                """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var connector = new SiloSegmentConnector(new StubProtector(), () => new HttpClient(handler, disposeHandler: false));
        var cfg = new ConnectorInstanceConfig
        {
            ConnectorId = "conn-silo-test",
            PluginId = "connector.silo",
            Name = "Silo",
            BaseUrl = "http://silo.local:8090",
            ProfileId = "profile-1"
        };
        var series = new MediaSeries
        {
            Title = "完全不同的繁體譯名",
            RootPath = "/media/anime/Demo",
            ProviderIds = new ExternalProviderIds { TmdbId = "90123" }
        };
        var file = MakeEpisode(2) with { CanonicalPath = "/media/anime/Demo/Season 1/S01E02.mkv", RelativePath = "Demo/Season 1/S01E02.mkv" };

        var binding = await connector.ResolveTargetMediaAsync(cfg, series, file, null, new StubRemapper());
        Assert.NotNull(binding);
        Assert.Equal("series-abc", binding!.TargetItemId);
        Assert.Equal("silo-file-e02", binding.TargetFileId);
        Assert.Equal("silo_admin_item_files", binding.MatchedBy);
    }

    [Fact]
    public async Task TofaConnector_SendsProfileHeader_ResolvesByTmdbAndPullsDirectSegments()
    {
        string? seenProfileHeader = null;
        var handler = new StubHttpHandler(req =>
        {
            if (req.Headers.TryGetValues("X-Profile-Id", out var vals))
            {
                seenProfileHeader = vals.FirstOrDefault();
            }

            var path = req.RequestUri!.PathAndQuery;
            if (path.StartsWith("/api/v1/media/by-tmdb/90123?season=1&episode=2", StringComparison.Ordinal))
            {
                return JsonOk("""
                {
                  "media_id": "tofa-media-1",
                  "files": [
                    { "media_file_id": "tofa-mf-e02" }
                  ]
                }
                """);
            }

            if (path.Equals("/api/v1/media/tofa-mf-e02/quickview/segments", StringComparison.Ordinal))
            {
                return JsonOk("""
                {
                  "items": [
                    { "id": "seg-1", "segment_type": "intro", "start_ticks": 800000000, "end_ticks": 1700000000 },
                    { "id": "seg-2", "segment_type": "outro", "start_ticks": 13300000000, "end_ticks": 14150000000 }
                  ]
                }
                """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var connector = new TofaSegmentConnector(new StubProtector(), () => new HttpClient(handler, disposeHandler: false));
        var cfg = new ConnectorInstanceConfig
        {
            ConnectorId = "conn-tofa-test",
            PluginId = "connector.tofa",
            Name = "Tofa",
            BaseUrl = "http://tofa.local:33333",
            ProfileId = "tofa-prof-42"
        };
        var series = new MediaSeries
        {
            Title = "Demo",
            RootPath = "/media/anime/Demo",
            ProviderIds = new ExternalProviderIds { TmdbId = "90123" }
        };
        var file = MakeEpisode(2);

        var binding = await connector.ResolveTargetMediaAsync(cfg, series, file, null, new StubRemapper());
        Assert.NotNull(binding);
        Assert.Equal("tofa-media-1", binding!.TargetItemId);
        Assert.Equal("tofa-mf-e02", binding.TargetFileId);
        Assert.Equal("tofa_by_tmdb", binding.MatchedBy);
        Assert.Equal("tofa-prof-42", seenProfileHeader);

        var pulled = await connector.PullExistingSegmentsAsync(cfg, file, binding);
        Assert.Equal(2, pulled.Count);
        Assert.Contains(pulled, s => s.Kind == SegmentKind.Intro && Math.Abs(s.StartSeconds - 80.0) < 0.01);
        Assert.Contains(pulled, s => s.Kind == SegmentKind.Credits && Math.Abs(s.EndSeconds - 1415.0) < 0.01);
    }

    private static HttpResponseMessage JsonOk(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class StubProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string Unprotect(string ciphertext) => ciphertext;
    }

    private sealed class StubRemapper : Contracts.Spi.IPathRemapper
    {
        public string MapHubToTarget(string hubPath, StorageMountConfig mount, string targetConnectorId) => hubPath;
        public string MapTargetToHub(string targetPath, IEnumerable<StorageMountConfig> mounts, string targetConnectorId) => targetPath;
    }
}
