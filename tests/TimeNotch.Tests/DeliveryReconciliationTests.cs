// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using Microsoft.Extensions.Logging.Abstractions;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.Delivery;
using TimeNotch.Core.Orchestration;
using TimeNotch.Core.PluginHost;
using TimeNotch.Data.Sqlite;
using TimeNotch.Storage.BuiltIn;
using Xunit;

namespace TimeNotch.Tests;

public sealed class DeliveryReconciliationTests
{
    [Fact]
    public void CompareTargetSegments_DetectsSyncedDriftedMissingExtraAndSiloRecapRemap()
    {
        var prov = new SegmentProvenance { OriginKind = SegmentOriginKind.LocalAnalysis, ProviderId = "analyzer.chapter" };

        // Silo pure-skip mode: Credits remapped to 'recap'
        var expected = new[]
        {
            new ProjectedSegmentPayload { SourceKind = SegmentKind.Intro, TargetKindName = "intro", StartSeconds = 90.0, EndSeconds = 180.0, Provenance = prov },
            new ProjectedSegmentPayload { SourceKind = SegmentKind.Credits, TargetKindName = "recap", StartSeconds = 1320.0, EndSeconds = 1410.0, Provenance = prov }
        };

        var actualSynced = new[]
        {
            new SegmentCandidate { MediaFileId = Guid.NewGuid(), Kind = SegmentKind.Intro, StartSeconds = 90.3, EndSeconds = 179.8, Provenance = prov },
            new SegmentCandidate { MediaFileId = Guid.NewGuid(), Kind = SegmentKind.Recap, StartSeconds = 1320.2, EndSeconds = 1410.0, Provenance = prov }
        };

        var (statusSynced, _) = DeliveryReconciler.CompareTargetSegments("connector.silo", expected, actualSynced, toleranceSeconds: 1.0);
        Assert.Equal(ReconcileItemStatus.Synced, statusSynced);

        // Drifted Intro (+4s)
        var actualDrifted = new[]
        {
            new SegmentCandidate { MediaFileId = Guid.NewGuid(), Kind = SegmentKind.Intro, StartSeconds = 94.0, EndSeconds = 180.0, Provenance = prov },
            new SegmentCandidate { MediaFileId = Guid.NewGuid(), Kind = SegmentKind.Recap, StartSeconds = 1320.0, EndSeconds = 1410.0, Provenance = prov }
        };
        var (statusDrifted, diffsDrifted) = DeliveryReconciler.CompareTargetSegments("connector.silo", expected, actualDrifted, toleranceSeconds: 1.0);
        Assert.Equal(ReconcileItemStatus.Drifted, statusDrifted);
        Assert.Contains(diffsDrifted, d => d.TargetKind == "intro" && d.Status == ReconcileItemStatus.Drifted);

        // Missing recap
        var actualMissing = new[]
        {
            new SegmentCandidate { MediaFileId = Guid.NewGuid(), Kind = SegmentKind.Intro, StartSeconds = 90.0, EndSeconds = 180.0, Provenance = prov }
        };
        var (statusMissing, diffsMissing) = DeliveryReconciler.CompareTargetSegments("connector.silo", expected, actualMissing, toleranceSeconds: 1.0);
        Assert.Equal(ReconcileItemStatus.Missing, statusMissing);
        Assert.Contains(diffsMissing, d => d.TargetKind == "recap" && d.Status == ReconcileItemStatus.Missing);

        // Extra preview on target
        var actualExtra = new[]
        {
            new SegmentCandidate { MediaFileId = Guid.NewGuid(), Kind = SegmentKind.Intro, StartSeconds = 90.0, EndSeconds = 180.0, Provenance = prov },
            new SegmentCandidate { MediaFileId = Guid.NewGuid(), Kind = SegmentKind.Recap, StartSeconds = 1320.0, EndSeconds = 1410.0, Provenance = prov },
            new SegmentCandidate { MediaFileId = Guid.NewGuid(), Kind = SegmentKind.Preview, StartSeconds = 1415.0, EndSeconds = 1435.0, Provenance = prov }
        };
        var (statusExtra, diffsExtra) = DeliveryReconciler.CompareTargetSegments("connector.silo", expected, actualExtra, toleranceSeconds: 1.0);
        Assert.Equal(ReconcileItemStatus.ExtraOnTarget, statusExtra);
        Assert.Contains(diffsExtra, d => d.TargetKind == "preview" && d.Status == ReconcileItemStatus.ExtraOnTarget);
    }

    [Fact]
    public async Task ReconcileConnectorAsync_DetectsDriftAndAutoRepairsTargetPlayer()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tn-reconcile-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new SqliteDataStoreProvider($"Data Source={Path.Combine(tempDir, "reconcile.db")}");
            await store.InitializeAsync();

            var fakeConn = new InMemoryTargetConnector();
            var registry = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
            registry.RegisterSegmentConnector(fakeConn);

            var engine = new TimeNotchEngine(registry, store, new BidirectionalPathRemapper(), NullLogger<TimeNotchEngine>.Instance);

            var series = await store.MediaCatalog.UpsertSeriesAsync(new MediaSeries
            {
                Title = "Reconcile Anime",
                RootPath = tempDir
            });
            var file = await store.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
            {
                SeriesId = series.SeriesId,
                StorageMountId = "m1",
                Title = "S01E01",
                RelativePath = "S01E01.mkv",
                CanonicalPath = Path.Combine(tempDir, "S01E01.mkv"),
                MediaKind = MediaKind.Episode,
                SeriesTitle = series.Title,
                SeasonNumber = 1,
                EpisodeNumber = 1,
                DurationMs = 1_440_000
            });

            await store.Segments.UpsertCanonicalSegmentAsync(new CanonicalSegment
            {
                MediaFileId = file.MediaFileId,
                SeriesId = series.SeriesId,
                Kind = SegmentKind.Intro,
                StartSeconds = 90.0,
                EndSeconds = 180.0,
                DurationMs = file.DurationMs,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.LocalAnalysis,
                    ProviderId = "analyzer.chapter",
                    Confidence = 0.99
                }
            });

            var connCfg = new ConnectorInstanceConfig
            {
                ConnectorId = "jf-test",
                PluginId = fakeConn.PluginId,
                Name = "Mock Jellyfin",
                BaseUrl = "http://localhost:8096",
                Enabled = true
            };
            await store.Settings.UpsertConnectorAsync(connCfg);

            // Target player currently has a drifted intro (96..180 instead of 90..180)
            fakeConn.RemoteSegments[file.MediaFileId] =
            [
                new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 96.0,
                    EndSeconds = 180.0,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ExternalSeed, ProviderId = "remote" }
                }
            ];

            // 1. Read-only reconcile detects drift
            var checkReport = await engine.ReconcileConnectorAsync(connCfg.ConnectorId, autoRepair: false);
            Assert.Equal(1, checkReport.TotalChecked);
            Assert.Equal(0, checkReport.SyncedCount);
            Assert.Equal(1, checkReport.DriftedCount);
            Assert.Equal(0, checkReport.RepairedCount);

            var cached = await engine.GetLastReconcileReportAsync(connCfg.ConnectorId);
            Assert.NotNull(cached);
            Assert.Equal(1, cached!.DriftedCount);

            // 2. Auto-repair pushes expected segments and updates target
            var repairReport = await engine.ReconcileConnectorAsync(connCfg.ConnectorId, autoRepair: true);
            Assert.Equal(1, repairReport.RepairedCount);
            Assert.Equal(1, repairReport.SyncedCount);
            Assert.Equal(0, repairReport.DriftedCount);

            // 3. Subsequent read-only reconcile confirms target is now Synced
            var verifyReport = await engine.ReconcileConnectorAsync(connCfg.ConnectorId, autoRepair: false);
            Assert.Equal(1, verifyReport.SyncedCount);
            Assert.Equal(0, verifyReport.DriftedCount);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private sealed class InMemoryTargetConnector : ISegmentConnector
    {
        public string PluginId => "connector.jellyfin";
        public string DisplayName => "Mock Jellyfin";
        public bool SupportsPullSeeds => true;

        public Dictionary<Guid, List<SegmentCandidate>> RemoteSegments { get; } = new();

        public Task<ConnectorHealthResult> TestConnectionAsync(ConnectorInstanceConfig config, CancellationToken ct = default)
            => Task.FromResult(new ConnectorHealthResult(true, "OK", "10.10.0", "Mock"));

        public Task<TargetMediaBinding?> ResolveTargetMediaAsync(
            ConnectorInstanceConfig config,
            MediaSeries? series,
            MediaFileItem file,
            StorageMountConfig? mount,
            IPathRemapper pathRemapper,
            CancellationToken ct = default)
            => Task.FromResult<TargetMediaBinding?>(new TargetMediaBinding(file.MediaFileId.ToString("N"), null, file.CanonicalPath));

        public Task<IReadOnlyList<SegmentCandidate>> PullExistingSegmentsAsync(
            ConnectorInstanceConfig config,
            MediaFileItem file,
            TargetMediaBinding binding,
            CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SegmentCandidate>>(
                RemoteSegments.TryGetValue(file.MediaFileId, out var list) ? list : []);

        public Task PushSegmentsAsync(
            ConnectorInstanceConfig config,
            MediaFileItem file,
            StorageMountConfig? mount,
            TargetMediaBinding binding,
            IReadOnlyList<ProjectedSegmentPayload> projectedSegments,
            CancellationToken ct = default)
        {
            RemoteSegments[file.MediaFileId] = projectedSegments.Select(p => new SegmentCandidate
            {
                MediaFileId = file.MediaFileId,
                Kind = p.SourceKind,
                StartSeconds = p.StartSeconds,
                EndSeconds = p.EndSeconds,
                DurationMs = file.DurationMs,
                Provenance = p.Provenance
            }).ToList();
            return Task.CompletedTask;
        }
    }
}
