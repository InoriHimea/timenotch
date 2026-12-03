// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using Microsoft.Extensions.Logging.Abstractions;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.Orchestration;
using TimeNotch.Core.PluginHost;
using TimeNotch.Data.Sqlite;
using TimeNotch.Storage.BuiltIn;
using Xunit;

namespace TimeNotch.Tests;

public sealed class JobsSeedsAndNotificationsTests
{
    [Fact]
    public async Task BackgroundJobCoordinator_SerializesTracksProgressAndSupportsCancellation()
    {
        using var coordinator = new BackgroundJobCoordinator(NullLogger<BackgroundJobCoordinator>.Instance);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var job1 = coordinator.Enqueue(
            BackgroundJobKind.ScanAndAnalyze,
            "Job 1",
            async (progress, ct) =>
            {
                progress.Report("Phase A", 1, 2);
                await gate.Task.WaitAsync(ct);
                progress.Report("Phase B", 2, 2);
                return new BackgroundJobWorkResult("Done 1");
            });

        var job2 = coordinator.Enqueue(
            BackgroundJobKind.PullConnectorSeeds,
            "Job 2",
            async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return new BackgroundJobWorkResult("Should cancel");
            });

        // Wait briefly for job1 to enter Running while job2 stays Queued
        await WaitUntilAsync(() => coordinator.GetJob(job1.JobId)?.Status == BackgroundJobStatus.Running);
        Assert.Equal(BackgroundJobStatus.Queued, coordinator.GetJob(job2.JobId)?.Status);
        Assert.True(coordinator.HasActiveJob(BackgroundJobKind.ScanAndAnalyze));

        // Cancel job2 while queued
        Assert.True(coordinator.CancelJob(job2.JobId));

        // Release job1 -> should succeed, job2 should become Cancelled
        gate.SetResult();
        await WaitUntilAsync(() =>
            coordinator.GetJob(job1.JobId)?.Status == BackgroundJobStatus.Succeeded &&
            coordinator.GetJob(job2.JobId)?.Status == BackgroundJobStatus.Cancelled);

        var final1 = coordinator.GetJob(job1.JobId)!;
        var final2 = coordinator.GetJob(job2.JobId)!;
        Assert.Equal(100, final1.Percent);
        Assert.Equal("Done 1", final1.Message);
        Assert.Equal(BackgroundJobStatus.Cancelled, final2.Status);
        Assert.Equal(0, coordinator.ActiveCount);
    }

    [Fact]
    public async Task BackgroundJobCoordinator_GetActiveJobFiltersByKind()
    {
        using var coordinator = new BackgroundJobCoordinator(NullLogger<BackgroundJobCoordinator>.Instance);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var scanJob = coordinator.Enqueue(
            BackgroundJobKind.ScanAndAnalyze,
            "Scan",
            async (_, ct) =>
            {
                await gate.Task.WaitAsync(ct);
                return new BackgroundJobWorkResult("ok");
            });

        var pushJob = coordinator.Enqueue(
            BackgroundJobKind.RegistryPush,
            "Push",
            (_, _) => Task.FromResult(new BackgroundJobWorkResult("ok")));

        await WaitUntilAsync(() => coordinator.GetJob(scanJob.JobId)?.Status == BackgroundJobStatus.Running);
        Assert.Equal(scanJob.JobId, coordinator.GetActiveJob(BackgroundJobKind.ScanAndAnalyze)?.JobId);
        Assert.Equal(pushJob.JobId, coordinator.GetActiveJob(BackgroundJobKind.RegistryPush)?.JobId);
        Assert.Null(coordinator.GetActiveJob(BackgroundJobKind.ProjectAll));

        gate.SetResult();
        await WaitUntilAsync(() => coordinator.ActiveCount == 0);
    }

    [Fact]
    public async Task PullSeedsFromConnector_PreservesExistingLocalCandidates_AndProjectAllCountsRetryFailures()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"timenotch-retry-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var store = new SqliteDataStoreProvider($"Data Source={Path.Combine(tempRoot, "tn.db")}");
            await store.InitializeAsync();

            var file = await store.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
            {
                Title = "Episode 03",
                SeasonNumber = 1,
                EpisodeNumber = 3,
                StorageMountId = "mnt-1",
                RelativePath = "Show/S01E03.mkv",
                CanonicalPath = "/media/Show/S01E03.mkv",
                DurationMs = 1_440_000
            });

            // Pre-existing local analysis candidate must survive seed pull
            await store.Segments.SaveCandidatesAsync(file.MediaFileId, [
                new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 88.0,
                    EndSeconds = 178.0,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.LocalAnalysis,
                        ProviderId = "analyzer.chromaprint",
                        Confidence = 0.88
                    }
                }
            ]);

            var registry = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
            registry.RegisterSegmentConnector(new StubPullConnector());
            registry.RegisterSegmentConnector(new AlwaysFailPushConnector());
            var engine = new TimeNotchEngine(registry, store, new BidirectionalPathRemapper(), NullLogger<TimeNotchEngine>.Instance);

            await store.Settings.UpsertConnectorAsync(new ConnectorInstanceConfig
            {
                ConnectorId = "jf-stub",
                PluginId = "connector.stub_pull",
                Name = "Stub Jellyfin",
                Enabled = false
            });
            await store.Settings.UpsertConnectorAsync(new ConnectorInstanceConfig
            {
                ConnectorId = "fail-conn",
                PluginId = "connector.always_fail",
                Name = "Failing Connector",
                Enabled = true
            });

            await engine.PullSeedsFromConnectorAsync("jf-stub");
            var candidates = await store.Segments.GetCandidatesForFileAsync(file.MediaFileId);
            Assert.Contains(candidates, c => c.Provenance.ProviderId == "analyzer.chromaprint");
            Assert.Contains(candidates, c => c.Provenance.OriginKind == SegmentOriginKind.ExternalSeed);

            // ProjectAll twice against always-failing connector: both runs must accurately report FailedOperations == 1
            var first = await engine.ProjectAllFilesAsync();
            var second = await engine.ProjectAllFilesAsync();
            Assert.Equal(1, first.FailedOperations);
            Assert.Equal(1, second.FailedOperations);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task PullSeedsFromConnector_AppliesInverseOffsetTailRestoreAndProtectsManualAndTombstone()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"timenotch-pull-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var store = new SqliteDataStoreProvider($"Data Source={Path.Combine(tempRoot, "tn.db")}");
            await store.InitializeAsync();

            var file = await store.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
            {
                Title = "Episode 02",
                SeasonNumber = 1,
                EpisodeNumber = 2,
                StorageMountId = "mnt-1",
                RelativePath = "Show/S01E02.mkv",
                CanonicalPath = "/media/Show/S01E02.mkv",
                DurationMs = 1_440_000
            });

            // Save a ManualUser Intro (must NOT be overwritten) & tombstone Recap (must remain blocked)
            var registry = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
            registry.RegisterSegmentConnector(new StubPullConnector());
            var engine = new TimeNotchEngine(registry, store, new BidirectionalPathRemapper(), NullLogger<TimeNotchEngine>.Instance);

            await engine.SaveManualSegmentAsync(file.MediaFileId, SegmentKind.Intro, 50.0, 140.0);
            await engine.DeleteSegmentWithTombstoneAsync(file.MediaFileId, SegmentKind.Recap, "No recap");

            await store.Settings.UpsertConnectorAsync(new ConnectorInstanceConfig
            {
                ConnectorId = "jf-stub",
                PluginId = "connector.stub_pull",
                Name = "Stub Jellyfin"
            });

            var opts = new EdlImportOptions
            {
                InverseOffsetEnabled = true,
                HistoricalStartOffsetSeconds = 1.0,
                HistoricalEndOffsetSeconds = 0.0,
                RestoreTailBufferTruncation = true,
                HistoricalTailBufferSeconds = 5.0
            };

            var summary = await engine.PullSeedsFromConnectorAsync("jf-stub", opts);
            Assert.Equal(1, summary.FilesChecked);
            Assert.Equal(1, summary.MatchedFiles);
            Assert.Equal(3, summary.ImportedCandidates);

            var segments = await store.Segments.GetSegmentsForFileAsync(file.MediaFileId);
            // Intro remained ManualUser 50-140
            var intro = Assert.Single(segments, s => s.Kind == SegmentKind.Intro);
            Assert.Equal(SegmentOriginKind.ManualUser, intro.Provenance.OriginKind);
            Assert.Equal(50.0, intro.StartSeconds);

            // Recap stayed blocked by tombstone
            Assert.DoesNotContain(segments, s => s.Kind == SegmentKind.Recap);

            // Credits imported as ExternalSeed with -1s inverse start & tail-5s restored to 1440s
            var credits = Assert.Single(segments, s => s.Kind == SegmentKind.Credits);
            Assert.Equal(SegmentOriginKind.ExternalSeed, credits.Provenance.OriginKind);
            Assert.Equal(1350.0, credits.StartSeconds);
            Assert.Equal(1440.0, credits.EndSeconds);
            Assert.True(credits.Provenance.RestoredTailCap);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task DispatchNotifications_InvokesRegisteredChannelsAndIsolatesFailures()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"timenotch-notify-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var store = new SqliteDataStoreProvider($"Data Source={Path.Combine(tempRoot, "tn.db")}");
            await store.InitializeAsync();

            var received = new List<(string Title, string Message, string Event)>();
            var registry = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
            registry.RegisterNotificationChannel(new FailingChannel());
            registry.RegisterNotificationChannel(new RecordingChannel(received));

            var engine = new TimeNotchEngine(registry, store, new BidirectionalPathRemapper(), NullLogger<TimeNotchEngine>.Instance);
            await engine.DispatchNotificationsAsync("scan_complete", "Scan OK", "10 files scanned");

            var msg = Assert.Single(received);
            Assert.Equal("Scan OK", msg.Title);
            Assert.Equal("10 files scanned", msg.Message);
            Assert.Equal("scan_complete", msg.Event);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 4000)
    {
        var deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);
        while (!predicate() && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(25);
        }
    }

    private sealed class StubPullConnector : ISegmentConnector
    {
        public string PluginId => "connector.stub_pull";
        public string DisplayName => "Stub Pull";

        public Task<ConnectorHealthResult> TestConnectionAsync(ConnectorInstanceConfig config, CancellationToken ct = default) =>
            Task.FromResult(new ConnectorHealthResult(true, "Stub", "1.0", "OK"));

        public Task<TargetMediaBinding?> ResolveTargetMediaAsync(
            ConnectorInstanceConfig config, MediaSeries? series, MediaFileItem file,
            StorageMountConfig? mount, IPathRemapper pathRemapper, CancellationToken ct = default) =>
            Task.FromResult<TargetMediaBinding?>(new TargetMediaBinding("item-1", null, "stub"));

        public Task<IReadOnlyList<SegmentCandidate>> PullExistingSegmentsAsync(
            ConnectorInstanceConfig config, MediaFileItem file, TargetMediaBinding binding, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SegmentCandidate>>(
            [
                new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId, Kind = SegmentKind.Intro,
                    StartSeconds = 91.0, EndSeconds = 180.0, DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ExternalSeed, ProviderId = "seed.player_import", Confidence = 0.85 }
                },
                new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId, Kind = SegmentKind.Recap,
                    StartSeconds = 0.0, EndSeconds = 30.0, DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ExternalSeed, ProviderId = "seed.player_import", Confidence = 0.85 }
                },
                new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId, Kind = SegmentKind.Credits,
                    StartSeconds = 1351.0, EndSeconds = 1435.0, DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ExternalSeed, ProviderId = "seed.player_import", Confidence = 0.85 }
                }
            ]);

        public Task PushSegmentsAsync(
            ConnectorInstanceConfig config, MediaFileItem file, StorageMountConfig? mount,
            TargetMediaBinding binding, IReadOnlyList<ProjectedSegmentPayload> projectedSegments, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class AlwaysFailPushConnector : ISegmentConnector
    {
        public string PluginId => "connector.always_fail";
        public string DisplayName => "Always Fail";

        public Task<ConnectorHealthResult> TestConnectionAsync(ConnectorInstanceConfig config, CancellationToken ct = default) =>
            Task.FromResult(new ConnectorHealthResult(false, "Fail", "1.0", "Down"));

        public Task<TargetMediaBinding?> ResolveTargetMediaAsync(
            ConnectorInstanceConfig config, MediaSeries? series, MediaFileItem file,
            StorageMountConfig? mount, IPathRemapper pathRemapper, CancellationToken ct = default) =>
            Task.FromResult<TargetMediaBinding?>(new TargetMediaBinding("item-fail", null, "stub"));

        public Task<IReadOnlyList<SegmentCandidate>> PullExistingSegmentsAsync(
            ConnectorInstanceConfig config, MediaFileItem file, TargetMediaBinding binding, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SegmentCandidate>>([]);

        public Task PushSegmentsAsync(
            ConnectorInstanceConfig config, MediaFileItem file, StorageMountConfig? mount,
            TargetMediaBinding binding, IReadOnlyList<ProjectedSegmentPayload> projectedSegments, CancellationToken ct = default) =>
            throw new HttpRequestException("Simulated 502 Bad Gateway");
    }

    private sealed class FailingChannel : INotificationChannel
    {
        public string PluginId => "notify.failing";
        public Task NotifyAsync(string title, string message, Dictionary<string, string>? metadata = null, CancellationToken ct = default) =>
            throw new HttpRequestException("Simulated timeout");
    }

    private sealed class RecordingChannel(List<(string Title, string Message, string Event)> sink) : INotificationChannel
    {
        public string PluginId => "notify.recording";
        public Task NotifyAsync(string title, string message, Dictionary<string, string>? metadata = null, CancellationToken ct = default)
        {
            sink.Add((title, message, metadata?.GetValueOrDefault("event") ?? ""));
            return Task.CompletedTask;
        }
    }
}
