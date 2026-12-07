// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using TimeNotch.Analyzers.BuiltIn.FFmpeg;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.Orchestration;
using TimeNotch.Core.PluginHost;
using TimeNotch.Data.Sqlite;
using TimeNotch.Metadata.Nfo;
using TimeNotch.Server;
using TimeNotch.Storage.BuiltIn;
using Xunit;

namespace TimeNotch.Tests;

public sealed class RealtimeIngestAndScopedScanTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "timenotch-v1-test-" + Guid.NewGuid().ToString("N"));

    public RealtimeIngestAndScopedScanTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, true); } catch { /* ignore */ }
    }

    private sealed class StubAnalyzer(string pluginId, Func<AnalysisBatchContext, IReadOnlyList<SegmentCandidate>> produce) : ISegmentAnalyzer
    {
        public int InvocationCount { get; private set; }
        public List<IReadOnlyList<Guid>> SeenBatchFileIds { get; } = [];
        public string PluginId => pluginId;
        public int ExecutionOrder => 10;
        public IReadOnlyList<SegmentKind> SupportedKinds => [SegmentKind.Intro, SegmentKind.Credits];

        public Task<IReadOnlyList<SegmentCandidate>> AnalyzeBatchAsync(AnalysisBatchContext context, CancellationToken ct = default)
        {
            InvocationCount++;
            SeenBatchFileIds.Add([.. context.Files.Select(f => f.MediaFileId)]);
            return Task.FromResult(produce(context));
        }
    }

    private sealed class StubAnalyzerPlugin(ISegmentAnalyzer analyzer) : ITimeNotchPlugin
    {
        public PluginManifest Manifest { get; } = new()
        {
            Id = "test.stub-analyzer",
            Name = "Stub Analyzer",
            Version = "1.0.0",
            Axes = [PluginExtensionAxis.SegmentAnalyzer]
        };

        public void Register(IPluginRegistrar registrar) => registrar.RegisterSegmentAnalyzer(analyzer);
    }

    private async Task<(TimeNotchEngine Engine, SqliteDataStoreProvider Store, string MediaRoot, StorageMountConfig Mount)> CreateHarnessAsync(
        ISegmentAnalyzer analyzer)
    {
        var dbPath = Path.Combine(_tempRoot, "db", "test.db");
        var mediaRoot = Path.Combine(_tempRoot, "media");
        Directory.CreateDirectory(mediaRoot);

        var store = new SqliteDataStoreProvider($"Data Source={dbPath}");
        await store.InitializeAsync();

        var reg = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
        reg.LoadPlugin(new BuiltInStoragePlugin(new AesGcmSecretProtector(Path.Combine(_tempRoot, ".key"))));
        reg.LoadPlugin(new NfoMetadataPlugin());
        reg.LoadPlugin(new StubAnalyzerPlugin(analyzer));

        var mount = new StorageMountConfig
        {
            MountId = "m-local",
            Name = "Local Anime",
            Kind = StorageKind.Local,
            LocalMountPath = mediaRoot,
            Enabled = true,
            WatchEnabled = true
        };
        await store.Settings.UpsertStorageMountAsync(mount);
        await store.Settings.SaveRegistryConfigAsync(new RegistrySyncConfig { Enabled = false, AutoPullBeforeLocalAnalysis = false });

        var engine = new TimeNotchEngine(
            reg,
            store,
            new BidirectionalPathRemapper(),
            NullLogger<TimeNotchEngine>.Instance);

        return (engine, store, mediaRoot, mount);
    }

    [Fact]
    public async Task IncrementalScanSkipsUnchangedFilesAndProcessIncomingHandlesOnlyNewFileWithSeasonContext()
    {
        var chromaprintStub = new StubAnalyzer("analyzer.chromaprint", ctx =>
            ctx.Files.Select(f => new SegmentCandidate
            {
                MediaFileId = f.MediaFileId,
                Kind = SegmentKind.Intro,
                StartSeconds = 12,
                EndSeconds = 102,
                DurationMs = 1_440_000,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.LocalAnalysis,
                    ProviderId = "analyzer.chromaprint",
                    Confidence = 0.92
                }
            }).ToList());

        var (engine, store, mediaRoot, _) = await CreateHarnessAsync(chromaprintStub);

        var seasonDir = Path.Combine(mediaRoot, "Frieren", "Season 01");
        Directory.CreateDirectory(seasonDir);
        var ep1 = Path.Combine(seasonDir, "Frieren - S01E01.mkv");
        var ep2 = Path.Combine(seasonDir, "Frieren - S01E02.mkv");
        await File.WriteAllBytesAsync(ep1, new byte[2048]);
        await File.WriteAllBytesAsync(ep2, new byte[2048]);

        // 1. First-run Incremental scan -> analyzes both episodes
        var first = await engine.ScanAndAnalyzeScopedAsync(new ScanScopeRequest
        {
            Scope = ScanScopeKind.AllMounts,
            Mode = ScanExecutionMode.Incremental,
            QueryCommunity = false
        });
        Assert.Equal(2, first.AnalyzedFiles);
        Assert.Equal(0, first.SkippedUnchangedFiles);
        Assert.Equal(2, first.CanonicalSegmentsSaved);
        Assert.Equal(1, chromaprintStub.InvocationCount);

        // 2. Second Incremental scan with no changes -> skips both untouched files (0 analyzer runs!)
        var second = await engine.ScanAndAnalyzeScopedAsync(new ScanScopeRequest
        {
            Scope = ScanScopeKind.AllMounts,
            Mode = ScanExecutionMode.Incremental,
            QueryCommunity = false
        });
        Assert.Equal(0, second.AnalyzedFiles);
        Assert.Equal(2, second.SkippedUnchangedFiles);
        Assert.Equal(1, chromaprintStub.InvocationCount);

        // 3. New episode lands -> ProcessIncomingFilePathsAsync analyzes ONLY ep3 while giving Chromaprint all 3 sibling files!
        var ep3 = Path.Combine(seasonDir, "Frieren - S01E03.mkv");
        await File.WriteAllBytesAsync(ep3, new byte[2048]);

        var incoming = await engine.ProcessIncomingFilePathsAsync([ep3], "FileSystemWatcher");
        Assert.Equal(1, incoming.AnalyzedFiles);
        Assert.Equal(1, incoming.CanonicalSegmentsSaved);
        Assert.Equal(2, chromaprintStub.InvocationCount);
        Assert.Equal(3, chromaprintStub.SeenBatchFileIds.Last().Count); // All 3 season files provided as context!
    }

    [Fact]
    public async Task ScopedRebuildAutoProtectsManualSegmentsAndTombstonesWhileRebuildAllCanWipeWhenExplicit()
    {
        double introStart = 10;
        var stub = new StubAnalyzer("analyzer.chapter", ctx =>
            ctx.Files.SelectMany(f => new[]
            {
                new SegmentCandidate
                {
                    MediaFileId = f.MediaFileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = introStart,
                    EndSeconds = introStart + 90,
                    DurationMs = 1_440_000,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.LocalAnalysis,
                        ProviderId = "analyzer.chapter",
                        Confidence = 0.9
                    }
                },
                new SegmentCandidate
                {
                    MediaFileId = f.MediaFileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1320,
                    EndSeconds = 1410,
                    DurationMs = 1_440_000,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.LocalAnalysis,
                        ProviderId = "analyzer.chapter",
                        Confidence = 0.9
                    }
                }
            }).ToList());

        var (engine, store, mediaRoot, _) = await CreateHarnessAsync(stub);

        var showADir = Path.Combine(mediaRoot, "ShowA", "Season 01");
        var showBDir = Path.Combine(mediaRoot, "ShowB", "Season 01");
        Directory.CreateDirectory(showADir);
        Directory.CreateDirectory(showBDir);
        await File.WriteAllBytesAsync(Path.Combine(showADir, "ShowA - S01E01.mkv"), new byte[2048]);
        await File.WriteAllBytesAsync(Path.Combine(showBDir, "ShowB - S01E01.mkv"), new byte[2048]);

        await engine.ScanAndAnalyzeScopedAsync(new ScanScopeRequest
        {
            Scope = ScanScopeKind.AllMounts,
            Mode = ScanExecutionMode.Incremental,
            QueryCommunity = false
        });

        var files = await store.MediaCatalog.ListMediaFilesAsync();
        var fileA = files.Single(f => f.CanonicalPath.Contains("ShowA"));
        var fileB = files.Single(f => f.CanonicalPath.Contains("ShowB"));

        // Manually edit ShowA Intro and tombstone ShowA Credits
        await engine.SaveManualSegmentAsync(fileA.MediaFileId, SegmentKind.Intro, 25, 115);
        await engine.DeleteSegmentWithTombstoneAsync(fileA.MediaFileId, SegmentKind.Credits);

        // Now change detector output and rebuild ONLY ShowA with RebuildAuto
        introStart = 42;
        var rebuildA = await engine.ScanAndAnalyzeScopedAsync(new ScanScopeRequest
        {
            Scope = ScanScopeKind.Series,
            SeriesId = fileA.SeriesId,
            Mode = ScanExecutionMode.RebuildAuto,
            QueryCommunity = false
        });
        Assert.Equal(1, rebuildA.AnalyzedFiles);

        var segsA = await store.Segments.GetSegmentsForFileAsync(fileA.MediaFileId);
        Assert.Single(segsA);
        Assert.Equal(25, segsA[0].StartSeconds); // ManualUser strictly protected!
        Assert.Equal(SegmentOriginKind.ManualUser, segsA[0].Provenance.OriginKind);
        Assert.True(await store.Tombstones.HasTombstoneAsync(fileA.MediaFileId, SegmentKind.Credits)); // Tombstone intact!

        // ShowB was outside scope -> untouched (still at 10s!)
        var segsB = await store.Segments.GetSegmentsForFileAsync(fileB.MediaFileId);
        Assert.Equal(10, segsB.Single(s => s.Kind == SegmentKind.Intro).StartSeconds);

        // Explicit RebuildAll with PreserveManualSegments = false wipes manual & tombstones in ShowA
        await engine.ScanAndAnalyzeScopedAsync(new ScanScopeRequest
        {
            Scope = ScanScopeKind.Series,
            SeriesId = fileA.SeriesId,
            Mode = ScanExecutionMode.RebuildAll,
            PreserveManualSegments = false,
            QueryCommunity = false
        });
        var segsAAfterWipe = await store.Segments.GetSegmentsForFileAsync(fileA.MediaFileId);
        Assert.Equal(42, segsAAfterWipe.Single(s => s.Kind == SegmentKind.Intro).StartSeconds);
        Assert.Contains(segsAAfterWipe, s => s.Kind == SegmentKind.Credits);
    }

    [Fact]
    public async Task BatchVerifyAndSeasonTemplateApplyAdjustCreditsRelativeToDurationAndProtectManual()
    {
        var stub = new StubAnalyzer("analyzer.stub", _ => []);
        var (engine, store, mediaRoot, _) = await CreateHarnessAsync(stub);

        var series = await store.MediaCatalog.UpsertSeriesAsync(new MediaSeries
        {
            Title = "Demo Show",
            RootPath = Path.Combine(mediaRoot, "Demo Show"),
            StorageMountId = "m-local"
        });

        var ep1 = await store.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
        {
            SeriesId = series.SeriesId,
            SeriesTitle = series.Title,
            SeasonNumber = 1,
            EpisodeNumber = 1,
            Title = "EP01",
            StorageMountId = "m-local",
            RelativePath = "Demo Show/EP01.mkv",
            CanonicalPath = Path.Combine(mediaRoot, "Demo Show", "EP01.mkv"),
            DurationMs = 1_440_000 // 24:00
        });
        var ep2 = await store.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
        {
            SeriesId = series.SeriesId,
            SeriesTitle = series.Title,
            SeasonNumber = 1,
            EpisodeNumber = 2,
            Title = "EP02",
            StorageMountId = "m-local",
            RelativePath = "Demo Show/EP02.mkv",
            CanonicalPath = Path.Combine(mediaRoot, "Demo Show", "EP02.mkv"),
            DurationMs = 1_500_000 // 25:00 (+60s longer)
        });
        var ep3 = await store.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
        {
            SeriesId = series.SeriesId,
            SeriesTitle = series.Title,
            SeasonNumber = 1,
            EpisodeNumber = 3,
            Title = "EP03",
            StorageMountId = "m-local",
            RelativePath = "Demo Show/EP03.mkv",
            CanonicalPath = Path.Combine(mediaRoot, "Demo Show", "EP03.mkv"),
            DurationMs = 1_440_000
        });

        // EP01 has Intro 60..150 and Credits 1320..1410 (120s..30s from end)
        await engine.SaveManualSegmentAsync(ep1.MediaFileId, SegmentKind.Intro, 60, 150);
        await engine.SaveManualSegmentAsync(ep1.MediaFileId, SegmentKind.Credits, 1320, 1410);

        // EP03 already has manual Intro -> should be skipped when overwriteManual=false
        await engine.SaveManualSegmentAsync(ep3.MediaFileId, SegmentKind.Intro, 5, 95);

        var applied = await engine.BatchApplySegmentTemplateAsync(
            ep1.MediaFileId,
            [ep2.MediaFileId, ep3.MediaFileId],
            [SegmentKind.Intro, SegmentKind.Credits],
            relativeTailForCredits: true,
            overwriteManual: false,
            projectAfter: false);

        Assert.Equal(2, applied.FilesAffected);
        Assert.Equal(3, applied.SegmentsUpdated); // EP02 Intro+Credits + EP03 Credits
        Assert.Equal(1, applied.SkippedProtected); // EP03 manual Intro preserved!

        var ep2Segs = await store.Segments.GetSegmentsForFileAsync(ep2.MediaFileId);
        Assert.Equal(60, ep2Segs.Single(s => s.Kind == SegmentKind.Intro).StartSeconds);
        // Relative tail on 1500s file: 1500 - 120 = 1380 .. 1500 - 30 = 1470
        var ep2Credits = ep2Segs.Single(s => s.Kind == SegmentKind.Credits);
        Assert.Equal(1380, ep2Credits.StartSeconds);
        Assert.Equal(1470, ep2Credits.EndSeconds);

        // BatchVerify promotes AutoConfirmed segment to UserVerified
        await store.Segments.UpsertCanonicalSegmentAsync(new CanonicalSegment
        {
            MediaFileId = ep3.MediaFileId,
            SeriesId = series.SeriesId,
            Kind = SegmentKind.Recap,
            StartSeconds = 0,
            EndSeconds = 40,
            DurationMs = 1_440_000,
            Provenance = new SegmentProvenance
            {
                OriginKind = SegmentOriginKind.LocalAnalysis,
                ProviderId = "local",
                Confidence = 0.85,
                VerificationState = SegmentVerificationState.AutoConfirmed
            }
        });
        var verified = await engine.BatchVerifyFilesAsync([ep3.MediaFileId], [SegmentKind.Recap], projectAfter: false);
        Assert.Equal(1, verified.SegmentsUpdated);
        var recap = (await store.Segments.GetSegmentsForFileAsync(ep3.MediaFileId)).Single(s => s.Kind == SegmentKind.Recap);
        Assert.Equal(SegmentVerificationState.UserVerified, recap.Provenance.VerificationState);
    }

    [Fact]
    public async Task RealtimeIngestTrackerWaitsForWriteStabilityBeforeReleasingFile()
    {
        var tracker = new RealtimeIngestTracker();
        var filePath = Path.Combine(_tempRoot, "incoming - S01E04.mkv");
        await File.WriteAllBytesAsync(filePath, new byte[1024]);

        Assert.True(tracker.EnqueueCandidateFile(filePath, "m1", "FileSystemWatcher", quietPeriodSeconds: 2));

        // Simulate file still growing when quiet period expires -> must NOT release yet!
        await File.WriteAllBytesAsync(filePath, new byte[4096]);
        var firstDrain = tracker.DrainStableFiles(DateTimeOffset.UtcNow.AddSeconds(10));
        Assert.Empty(firstDrain);
        Assert.Equal(1, tracker.Snapshot().PendingStabilizingCount);

        // Now file stops growing -> next drain after extended quiet window releases it cleanly!
        var secondDrain = tracker.DrainStableFiles(DateTimeOffset.UtcNow.AddSeconds(40));
        Assert.Single(secondDrain);
        Assert.Equal(filePath, secondDrain[0].FullPath);
        Assert.Equal(0, tracker.Snapshot().PendingStabilizingCount);
    }

    [Fact]
    public async Task CustomArtworkOverridesLocalPosterAndMultiSidecarSubtitlesSelectPerTrack()
    {
        var dataDir = Path.Combine(_tempRoot, "art-data");
        var seriesDir = Path.Combine(_tempRoot, "art-media", "MyShow");
        Directory.CreateDirectory(seriesDir);

        var localPoster = Path.Combine(seriesDir, "poster.jpg");
        await File.WriteAllBytesAsync(localPoster, new byte[512]);

        var videoPath = Path.Combine(seriesDir, "MyShow - S01E01.mkv");
        await File.WriteAllBytesAsync(videoPath, new byte[256]);
        await File.WriteAllTextAsync(Path.Combine(seriesDir, "MyShow - S01E01.chs.srt"), """
            1
            00:00:01,000 --> 00:00:03,000
            简体中文字幕测试
            """);
        await File.WriteAllTextAsync(Path.Combine(seriesDir, "MyShow - S01E01.eng.srt"), """
            1
            00:00:01,000 --> 00:00:03,000
            English Subtitle Test
            """);

        var svc = new MediaArtworkAndStreamService(
            dataDir,
            new FFmpegMediaProbeService(),
            () => new HttpClient(),
            NullLogger<MediaArtworkAndStreamService>.Instance);

        var series = new MediaSeries { Title = "MyShow", RootPath = seriesDir };

        // Custom artwork overrides local poster.jpg
        await svc.SaveCustomSeriesArtworkAsync(series.SeriesId, ArtworkKind.Poster, new byte[600], "image/png");
        Assert.True(svc.HasCustomArtwork(series.SeriesId, ArtworkKind.Poster));
        var resolvedCustom = await svc.ResolveSeriesArtworkAsync(series, ArtworkKind.Poster);
        Assert.NotNull(resolvedCustom);
        Assert.Equal("custom", resolvedCustom.Source);
        Assert.Equal("image/png", resolvedCustom.ContentType);

        // Clearing custom artwork falls back cleanly to local poster.jpg
        svc.ClearCustomSeriesArtwork(series.SeriesId, ArtworkKind.Poster);
        Assert.False(svc.HasCustomArtwork(series.SeriesId, ArtworkKind.Poster));
        var resolvedLocal = await svc.ResolveSeriesArtworkAsync(series, ArtworkKind.Poster);
        Assert.NotNull(resolvedLocal);
        Assert.Equal("local-file", resolvedLocal.Source);

        // Multi-sidecar subtitle probe & per-track WebVTT selection
        var file = new MediaFileItem
        {
            Title = "EP1",
            StorageMountId = "m1",
            RelativePath = "MyShow/MyShow - S01E01.mkv",
            CanonicalPath = videoPath,
            DurationMs = 120_000
        };
        var pbInfo = await svc.ProbePlaybackInfoAsync(file);
        Assert.True(pbInfo.HasSubtitles);
        Assert.NotNull(pbInfo.SubtitleTracks);
        Assert.Equal(2, pbInfo.SubtitleTracks!.Count);

        var chsTrack = pbInfo.SubtitleTracks.Single(t => t.Language == "zh-CN");
        var engTrack = pbInfo.SubtitleTracks.Single(t => t.Language == "en");

        var vttChs = await svc.BuildWebVttAsync(file, trackId: chsTrack.TrackId);
        var vttEng = await svc.BuildWebVttAsync(file, trackId: engTrack.TrackId);
        Assert.Contains("简体中文字幕测试", vttChs);
        Assert.DoesNotContain("English Subtitle Test", vttChs);
        Assert.Contains("English Subtitle Test", vttEng);
        Assert.DoesNotContain("简体中文字幕测试", vttEng);
    }

    [Fact]
    public void OptionalAuthServiceEnforcesPasswordApiKeyAndWebhookSecretOnlyWhenConfigured()
    {
        // Default disabled -> completely transparent
        var disabled = new OptionalAuthService(adminPassword: "", apiKey: "", webhookSecret: "");
        Assert.False(disabled.AuthRequired);
        Assert.True(disabled.IsRequestAuthenticated(new DefaultHttpContext().Request));
        Assert.True(disabled.VerifyWebhookSecret(new DefaultHttpContext().Request));

        // Enabled -> enforces secrets
        var enabled = new OptionalAuthService(adminPassword: "secret-pass", apiKey: "api-123", webhookSecret: "wh-999");
        Assert.True(enabled.AuthRequired);
        Assert.False(enabled.IsRequestAuthenticated(new DefaultHttpContext().Request));

        // Valid API key header
        var apiCtx = new DefaultHttpContext();
        apiCtx.Request.Headers["X-Api-Key"] = "api-123";
        Assert.True(enabled.IsRequestAuthenticated(apiCtx.Request));

        // Signed session token round-trip
        Assert.True(enabled.VerifyAdminPassword("secret-pass"));
        Assert.False(enabled.VerifyAdminPassword("wrong"));
        var token = enabled.IssueSessionToken();
        Assert.True(enabled.ValidateSessionToken(token));
        Assert.False(enabled.ValidateSessionToken(token + "tampered"));

        // Webhook secret via query or header
        var badWh = new DefaultHttpContext();
        Assert.False(enabled.VerifyWebhookSecret(badWh.Request));
        var okWh = new DefaultHttpContext();
        okWh.Request.Headers["X-TimeNotch-Secret"] = "wh-999";
        Assert.True(enabled.VerifyWebhookSecret(okWh.Request));
    }

    [Fact]
    public void SingleLineEdlWithoutDurationClassifiesOpAsIntroAndArbiterDeduplicatesCommercialOverlap()
    {
        var fileId = Guid.NewGuid();
        // Exact Re:Zero S01E83 single-line OP EDL with fileDurationMs == 0 on initial pass
        var parsed = TimeNotch.Analyzers.BuiltIn.Seeds.EdlSeedImporter.ParseEdlContent(
            "92.802 173.329 2\n",
            fileId,
            fileDurationMs: 0,
            new EdlImportOptions(),
            "S01E83.edl");

        Assert.Single(parsed);
        Assert.Equal(SegmentKind.Intro, parsed[0].Kind);

        // Even if a stale Commercial overlaps a stronger Intro, ProvenanceArbiter drops the shadowed Commercial
        var file = new MediaFileItem
        {
            MediaFileId = fileId,
            Title = "Good Loser",
            StorageMountId = "m1",
            RelativePath = "S01E83.mp4",
            CanonicalPath = "/media/S01E83.mp4",
            DurationMs = 1_470_032
        };

        var outcome = TimeNotch.Core.Arbitration.ProvenanceArbiter.ArbitrateForFile(
            file,
            existingSegments: [],
            candidates:
            [
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 87.307,
                    EndSeconds = 177.215,
                    DurationMs = 1_470_032,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.LocalAnalysis, ProviderId = "analyzer.chromaprint", Confidence = 0.97 }
                },
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Commercial,
                    StartSeconds = 92.802,
                    EndSeconds = 173.329,
                    DurationMs = 1_470_032,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ExternalSeed, ProviderId = "seed.edl", Confidence = 0.90 }
                }
            ],
            tombstonedKinds: new HashSet<SegmentKind>());

        Assert.Single(outcome.WinningSegments);
        Assert.Equal(SegmentKind.Intro, outcome.WinningSegments[0].Kind);
    }

    [Fact]
    public void CommunitySanityGuardrailsRejectMisplacedTimestampsAndReclassifyZeroSecondShortIntroToRecap()
    {
        var fileId = Guid.NewGuid();
        var file = new MediaFileItem
        {
            MediaFileId = fileId,
            Title = "Re:Zero Ep",
            StorageMountId = "m1",
            RelativePath = "ep.mp4",
            CanonicalPath = "/media/ep.mp4",
            DurationMs = 1_440_000 // 24:00
        };

        var outcome = TimeNotch.Core.Arbitration.ProvenanceArbiter.ArbitrateForFile(
            file,
            existingSegments: [],
            candidates:
            [
                // Bogus second-half Intro (like S01E70 1151-1199s) -> must be rejected
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 1151,
                    EndSeconds = 1199,
                    DurationMs = 1_440_000,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ThirdPartyPlatform, ProviderId = "community.theintrodb", Confidence = 0.80 }
                },
                // Bogus first-half Credits (like S01E82 55-71s) -> must be rejected
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 55,
                    EndSeconds = 71,
                    DurationMs = 1_440_000,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ThirdPartyPlatform, ProviderId = "community.theintrodb", Confidence = 0.80 }
                },
                // Oversized 166s 00:00 third-party Intro (like S01E67) -> must be rejected
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 0,
                    EndSeconds = 166,
                    DurationMs = 1_440_000,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ThirdPartyPlatform, ProviderId = "community.theintrodb", Confidence = 0.80 }
                },
                // Short 52s 00:00 third-party "Intro" (like S01E76 Recap) -> reclassified to Recap!
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 0,
                    EndSeconds = 52,
                    DurationMs = 1_440_000,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ThirdPartyPlatform, ProviderId = "community.theintrodb", Confidence = 0.80 }
                },
                // Valid late Credits -> kept!
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1335,
                    EndSeconds = 1425,
                    DurationMs = 1_440_000,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ThirdPartyPlatform, ProviderId = "community.theintrodb", Confidence = 0.80 }
                }
            ],
            tombstonedKinds: new HashSet<SegmentKind>());

        Assert.Equal(2, outcome.WinningSegments.Count);
        Assert.Contains(outcome.WinningSegments, s => s.Kind == SegmentKind.Recap && s.StartSeconds == 0 && s.EndSeconds == 52);
        Assert.Contains(outcome.WinningSegments, s => s.Kind == SegmentKind.Credits && s.StartSeconds == 1335);
        Assert.DoesNotContain(outcome.WinningSegments, s => s.Kind == SegmentKind.Intro);
    }

    [Fact]
    public void BlackIntervalCreditsDetector_RejectsIsolatedFadesAndAcceptsDenseBlackCredits()
    {
        // Re:Zero S01E67 failure case: 1s title card at 18:44 + 1s fade at 23:39 across 295s of normal plot
        var sparseFades = new[]
        {
            new TimeNotch.Analyzers.BuiltIn.FFmpeg.BlackIntervalInfo(1124.6, 1125.5, 0.9),
            new TimeNotch.Analyzers.BuiltIn.FFmpeg.BlackIntervalInfo(1419.0, 1420.0, 1.0)
        };
        var rejected = TimeNotch.Analyzers.BuiltIn.Analyzers.KeyframeCreditsAnalyzer.DetectCreditsFromBlackIntervals(
            sparseFades,
            fileDurationSeconds: 1420.065,
            mediaKind: MediaKind.Episode);
        Assert.Null(rejected);

        // Genuine dense black-screen credits roll (22:10 - 23:38, brief logo break in middle, >=60% black coverage)
        var denseCredits = new[]
        {
            new TimeNotch.Analyzers.BuiltIn.FFmpeg.BlackIntervalInfo(1330.0, 1365.0, 35.0),
            new TimeNotch.Analyzers.BuiltIn.FFmpeg.BlackIntervalInfo(1370.0, 1418.0, 48.0)
        };
        var accepted = TimeNotch.Analyzers.BuiltIn.Analyzers.KeyframeCreditsAnalyzer.DetectCreditsFromBlackIntervals(
            denseCredits,
            fileDurationSeconds: 1420.0,
            mediaKind: MediaKind.Episode);
        Assert.NotNull(accepted);
        Assert.Equal(1330.0, accepted.Value.StartSeconds);
        Assert.Equal(1420.0, accepted.Value.EndSeconds);
    }

    [Fact]
    public void SignalStatsAndKeyframeDetector_RejectBrightAnimeFramesWithDarkShadowsAndAcceptTrueDarkCredits()
    {
        // Bright colorful anime scene whose 10th-percentile YLOW is <= 28 (e.g. black bar / dark jacket)
        // must NOT be treated as 60%+ black credits.
        var brightStderr = """
            [Parsed_metadata_2 @ 0x1] frame:0    pts:0    pts_time:10.000
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YMIN=16
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YLOW=18
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YAVG=138.4
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YHIGH=210
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YMAX=235
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.SATAVG=44.2
            [Parsed_metadata_2 @ 0x1] frame:1    pts:1    pts_time:25.000
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YMIN=16
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YLOW=20
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YAVG=125.0
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YHIGH=198
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YMAX=235
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.SATAVG=39.8
            [Parsed_metadata_2 @ 0x1] frame:2    pts:2    pts_time:42.000
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YMIN=16
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YLOW=19
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YAVG=142.0
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YHIGH=220
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YMAX=235
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.SATAVG=51.0
            """;
        var brightPages = TimeNotch.Analyzers.BuiltIn.FFmpeg.FFmpegMediaProbeService.ParseSignalStatsOutput(brightStderr, 1360.0, 28);
        Assert.All(brightPages, p => Assert.Equal(0, p.BlackPercentage));
        Assert.Null(TimeNotch.Analyzers.BuiltIn.Analyzers.KeyframeCreditsAnalyzer.DetectCreditsFromKeyframePages(brightPages, 1420.0));

        // True white-text-on-black scrolling credits (low YAVG, low SATAVG, high YMAX text)
        var creditsStderr = """
            [Parsed_metadata_2 @ 0x1] frame:0    pts:0    pts_time:10.000
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YMIN=16
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YLOW=16
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YAVG=24.5
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YHIGH=36
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YMAX=230
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.SATAVG=1.2
            [Parsed_metadata_2 @ 0x1] frame:1    pts:1    pts_time:22.000
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YMIN=16
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YLOW=16
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YAVG=26.0
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YHIGH=40
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YMAX=232
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.SATAVG=1.5
            [Parsed_metadata_2 @ 0x1] frame:2    pts:2    pts_time:35.000
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YMIN=16
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YLOW=16
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YAVG=23.0
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YHIGH=32
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YMAX=228
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.SATAVG=0.9
            [Parsed_metadata_2 @ 0x1] frame:3    pts:3    pts_time:48.000
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YMIN=16
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YLOW=16
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YAVG=22.0
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YHIGH=30
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.YMAX=225
            [Parsed_metadata_2 @ 0x1] lavfi.signalstats.SATAVG=0.8
            """;
        var creditPages = TimeNotch.Analyzers.BuiltIn.FFmpeg.FFmpegMediaProbeService.ParseSignalStatsOutput(creditsStderr, 1360.0, 28);
        var found = TimeNotch.Analyzers.BuiltIn.Analyzers.KeyframeCreditsAnalyzer.DetectCreditsFromKeyframePages(creditPages, 1420.0);
        Assert.NotNull(found);
        Assert.Equal(1370.0, found.Value.StartSeconds);
        Assert.Equal(1420.0, found.Value.EndSeconds);
    }

    [Fact]
    public void ArbiterRejectsOversizedHeuristicCreditsAndPrioritizesEmbeddedChaptersOverLegacyEdl()
    {
        var fileId = Guid.NewGuid();
        var file = new MediaFileItem
        {
            MediaFileId = fileId,
            Title = "Episode",
            MediaKind = MediaKind.Episode,
            StorageMountId = "m1",
            RelativePath = "ep.mkv",
            CanonicalPath = "/media/ep.mkv",
            DurationMs = 1_430_000
        };

        // 1. Oversized 295s heuristic Credits (analyzer.keyframe_roll) must be rejected
        var oversized = TimeNotch.Core.Arbitration.ProvenanceArbiter.ArbitrateForFile(
            file,
            existingSegments: [],
            candidates:
            [
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1124.6,
                    EndSeconds = 1420.1,
                    DurationMs = 1_430_000,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.LocalAnalysis, ProviderId = "analyzer.keyframe_roll", Confidence = 0.78 }
                }
            ],
            tombstonedKinds: new HashSet<SegmentKind>());
        Assert.Empty(oversized.WinningSegments);

        // 2. High-confidence embedded MKV chapter (90.0s, conf=0.98) beats trimmed legacy .edl (80.5s, conf=0.90)
        var chapterVsEdl = TimeNotch.Core.Arbitration.ProvenanceArbiter.ArbitrateForFile(
            file,
            existingSegments: [],
            candidates:
            [
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1302.42,
                    EndSeconds = 1384.01,
                    DurationMs = 1_430_000,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ExternalSeed, ProviderId = "seed.edl", Confidence = 0.90 }
                },
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1298.96,
                    EndSeconds = 1389.01,
                    DurationMs = 1_430_000,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.LocalAnalysis, ProviderId = "analyzer.chapter", Confidence = 0.98 }
                }
            ],
            tombstonedKinds: new HashSet<SegmentKind>());

        var winner = Assert.Single(chapterVsEdl.WinningSegments);
        Assert.Equal("analyzer.chapter", winner.Provenance.ProviderId);
        Assert.Equal(1298.96, winner.StartSeconds);
        Assert.Equal(1389.01, winner.EndSeconds);

        // 3. CentralRegistry still outranks analyzer.chapter
        var registryVsChapter = TimeNotch.Core.Arbitration.ProvenanceArbiter.ArbitrateForFile(
            file,
            existingSegments: [],
            candidates:
            [
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1298.96,
                    EndSeconds = 1389.01,
                    DurationMs = 1_430_000,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.LocalAnalysis, ProviderId = "analyzer.chapter", Confidence = 0.98 }
                },
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1299.00,
                    EndSeconds = 1389.00,
                    DurationMs = 1_430_000,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.CentralRegistry, ProviderId = "registry.github", Confidence = 0.95 }
                }
            ],
            tombstonedKinds: new HashSet<SegmentKind>());

        Assert.Equal("registry.github", Assert.Single(registryVsChapter.WinningSegments).Provenance.ProviderId);
    }

    [Fact]
    public void ChromaprintBeatsLegacyEdlAndSeasonConsensusRejectsUncorroboratedDriftedOrSingleSourceNoise()
    {
        var fileId = Guid.NewGuid();
        var file = new MediaFileItem
        {
            MediaFileId = fileId,
            SeriesId = Guid.NewGuid(),
            SeriesTitle = "Re:Zero",
            MediaKind = MediaKind.Episode,
            SeasonNumber = 1,
            EpisodeNumber = 68,
            Title = "Episode 68",
            StorageMountId = "mnt-1",
            RelativePath = "rezero/S01E68.mkv",
            CanonicalPath = "/media/rezero/S01E68.mkv",
            DurationMs = 1_420_106
        };

        var driftedConsensus = new TimeNotch.Core.Arbitration.SeasonConsensusProfile(
            TotalSeasonEpisodes: 19,
            ByKind: new Dictionary<SegmentKind, TimeNotch.Core.Arbitration.SeasonKindConsensus>
            {
                [SegmentKind.Intro] = new(StrongLocalEpisodeCount: 10, MedianSpanSeconds: 89.3, EdlSystematicallyDrifted: true, MedianEdlBoundaryDriftSeconds: 10.0),
                [SegmentKind.Credits] = new(StrongLocalEpisodeCount: 10, MedianSpanSeconds: 88.4, EdlSystematicallyDrifted: true, MedianEdlBoundaryDriftSeconds: 4.9)
            });

        // 1. S01E68 scenario: full 89s Chromaprint Intro beats 79s trimmed .edl;
        //    uncorroborated drifted 31s .edl Credits is rejected;
        //    uncorroborated single-source TheIntroDB 103s Credits (S01E77) is rejected.
        var s68 = TimeNotch.Core.Arbitration.ProvenanceArbiter.ArbitrateForFile(
            file,
            existingSegments: [],
            candidates:
            [
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 145.68,
                    EndSeconds = 224.72,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ExternalSeed, ProviderId = "seed.edl", Confidence = 0.90 }
                },
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 140.68,
                    EndSeconds = 229.72,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.LocalAnalysis, ProviderId = "analyzer.chromaprint", Confidence = 0.955 }
                },
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1342.0,
                    EndSeconds = 1373.0,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ExternalSeed, ProviderId = "seed.edl", Confidence = 0.90 }
                },
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1330.0,
                    EndSeconds = 1433.0,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ThirdPartyPlatform, ProviderId = "community.theintrodb", Confidence = 0.80 }
                }
            ],
            tombstonedKinds: new HashSet<SegmentKind>(),
            seasonConsensus: driftedConsensus);

        var introWinner = Assert.Single(s68.WinningSegments);
        Assert.Equal(SegmentKind.Intro, introWinner.Kind);
        Assert.Equal("analyzer.chromaprint", introWinner.Provenance.ProviderId);
        Assert.Equal(140.68, introWinner.StartSeconds);
        Assert.Equal(229.72, introWinner.EndSeconds);

        // 2. S01E76 scenario: uncorroborated 0:00-52s ThirdParty Intro on locally-covered season is dropped
        //    rather than reclassified to a false Recap.
        var s76 = TimeNotch.Core.Arbitration.ProvenanceArbiter.ArbitrateForFile(
            file,
            existingSegments: [],
            candidates:
            [
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 0.0,
                    EndSeconds = 52.03,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ThirdPartyPlatform, ProviderId = "community.theintrodb", Confidence = 0.80 }
                }
            ],
            tombstonedKinds: new HashSet<SegmentKind>(),
            seasonConsensus: driftedConsensus);
        Assert.Empty(s76.WinningSegments);

        // 3. Clean (non-drifted) .edl matching season span is still accepted when local detection misses a special ED,
        //    and multi-provider agreeing community sources are also accepted.
        var cleanConsensus = new TimeNotch.Core.Arbitration.SeasonConsensusProfile(
            TotalSeasonEpisodes: 12,
            ByKind: new Dictionary<SegmentKind, TimeNotch.Core.Arbitration.SeasonKindConsensus>
            {
                [SegmentKind.Credits] = new(StrongLocalEpisodeCount: 10, MedianSpanSeconds: 90.0, EdlSystematicallyDrifted: false, MedianEdlBoundaryDriftSeconds: 0.8)
            });

        var cleanEdl = TimeNotch.Core.Arbitration.ProvenanceArbiter.ArbitrateForFile(
            file,
            existingSegments: [],
            candidates:
            [
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1330.0,
                    EndSeconds = 1420.0,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ExternalSeed, ProviderId = "seed.edl", Confidence = 0.90 }
                }
            ],
            tombstonedKinds: new HashSet<SegmentKind>(),
            seasonConsensus: cleanConsensus);
        Assert.Equal("seed.edl", Assert.Single(cleanEdl.WinningSegments).Provenance.ProviderId);

        // 4. Tiny 16s ExternalSeed Intro (like S01E82) is rejected even without season consensus.
        var tinyEdl = TimeNotch.Core.Arbitration.ProvenanceArbiter.ArbitrateForFile(
            file,
            existingSegments: [],
            candidates:
            [
                new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 55.0,
                    EndSeconds = 71.0,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.ExternalSeed, ProviderId = "seed.edl", Confidence = 0.90 }
                }
            ],
            tombstonedKinds: new HashSet<SegmentKind>());
        Assert.Empty(tinyEdl.WinningSegments);
    }

    [Fact]
    public async Task ChromaprintConsensusTrimsSinglePairOutlierAndDerivedPreviewIsDisabledByDefault()
    {
        // 1. Multi-neighbor consensus trims a noisy single-pair match that leaked 6s of pre-OP silence
        var matches = new[]
        {
            new TimeNotch.Analyzers.BuiltIn.Analyzers.ChromaprintSeasonAnalyzer.SharedRegionMatch(119.0, 218.0, 0, 0, 0.91), // noisy pair
            new TimeNotch.Analyzers.BuiltIn.Analyzers.ChromaprintSeasonAnalyzer.SharedRegionMatch(125.0, 215.0, 0, 0, 0.94),
            new TimeNotch.Analyzers.BuiltIn.Analyzers.ChromaprintSeasonAnalyzer.SharedRegionMatch(124.8, 214.9, 0, 0, 0.95),
            new TimeNotch.Analyzers.BuiltIn.Analyzers.ChromaprintSeasonAnalyzer.SharedRegionMatch(125.1, 215.1, 0, 0, 0.93)
        };

        var consensus = TimeNotch.Analyzers.BuiltIn.Analyzers.ChromaprintSeasonAnalyzer.SelectConsensusMatch(matches);
        Assert.NotNull(consensus);
        Assert.InRange(consensus!.Value.LhsStartSeconds, 124.7, 125.1);
        Assert.InRange(consensus.Value.LhsEndSeconds, 214.8, 215.2);
        Assert.True(consensus.Value.Confidence >= 0.94);

        // 2. AnimePreviewDeriverAnalyzer must NOT blindly fabricate Preview segments by default
        var fileId = Guid.NewGuid();
        var series = new MediaSeries { SeriesId = Guid.NewGuid(), Title = "Re:Zero", RootPath = "/media/rezero", IsAnime = true };
        var file = new MediaFileItem
        {
            MediaFileId = fileId,
            SeriesId = series.SeriesId,
            Title = "S01E68",
            StorageMountId = "mnt-1",
            RelativePath = "rezero/S01E68.mkv",
            CanonicalPath = "/media/rezero/S01E68.mkv",
            DurationMs = 1_420_000
        };
        var existing = new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>
        {
            [fileId] =
            [
                new CanonicalSegment
                {
                    MediaFileId = fileId,
                    SeriesId = series.SeriesId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1290.0,
                    EndSeconds = 1380.0,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.LocalAnalysis, ProviderId = "analyzer.chromaprint", Confidence = 0.95 }
                }
            ]
        };

        var deriver = new TimeNotch.Analyzers.BuiltIn.Analyzers.AnimePreviewDeriverAnalyzer();
        var defaultResult = await deriver.AnalyzeBatchAsync(
            new AnalysisBatchContext(series, 1, [file], existing, new Dictionary<string, string>()));
        Assert.Empty(defaultResult);

        var optInResult = await deriver.AnalyzeBatchAsync(
            new AnalysisBatchContext(series, 1, [file], existing, new Dictionary<string, string> { ["enableDerivedPreview"] = "true" }));
        var preview = Assert.Single(optInResult);
        Assert.Equal(SegmentKind.Preview, preview.Kind);
        Assert.Equal(1380.0, preview.StartSeconds);
        Assert.Equal(1420.0, preview.EndSeconds);
    }
}
