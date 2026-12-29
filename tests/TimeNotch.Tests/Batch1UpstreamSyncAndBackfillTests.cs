// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using TimeNotch.Analyzers.BuiltIn.Analyzers;
using TimeNotch.Analyzers.BuiltIn.FFmpeg;
using TimeNotch.Connectors.BuiltIn;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.Orchestration;
using TimeNotch.Core.PluginHost;
using TimeNotch.Data.Sqlite;
using TimeNotch.Metadata.Nfo;
using TimeNotch.Storage.BuiltIn;
using Xunit;

namespace TimeNotch.Tests;

public sealed class Batch1UpstreamSyncAndBackfillTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"tn-batch1-{Guid.NewGuid():N}");

    public Batch1UpstreamSyncAndBackfillTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // ignore transient cleanup errors
        }
    }

    private sealed class CustomAnalyzerPlugin(ISegmentAnalyzer analyzer) : ITimeNotchPlugin
    {
        public PluginManifest Manifest { get; } = new()
        {
            Id = "test.chromaprint-harness",
            Name = "Test Chromaprint Harness",
            Version = "1.0.0",
            Axes = [PluginExtensionAxis.SegmentAnalyzer]
        };

        public void Register(IPluginRegistrar registrar) => registrar.RegisterSegmentAnalyzer(analyzer);
    }

    private static uint[] BuildSyntheticFingerprint(int totalPoints, int sharedStartPoint, int sharedPointCount, uint sharedSeed, uint uniqueEpisodeSeed)
    {
        var fp = new uint[totalPoints];
        for (var i = 0; i < totalPoints; i++)
        {
            if (i >= sharedStartPoint && i < sharedStartPoint + sharedPointCount)
            {
                fp[i] = unchecked(sharedSeed + (uint)(i - sharedStartPoint) * 2654435761u);
            }
            else
            {
                fp[i] = unchecked(uniqueEpisodeSeed * 2246822519u + (uint)i * 3266489917u);
            }
        }

        return fp;
    }

    [Fact]
    public async Task SqliteDataStore_UpgradesLegacyPre125DatabaseIdempotentlyAndCachesFingerprints()
    {
        var dbPath = Path.Combine(_tempRoot, "legacy-v124.db");
        var connStr = $"Data Source={dbPath}";

        // 1. Simulate an existing Unraid v1.2.4 SQLite database that already has legacy tables (so EF EnsureCreatedAsync returns early)
        await using (var rawConn = new SqliteConnection(connStr))
        {
            await rawConn.OpenAsync();
            await using var cmd = rawConn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE "Settings" (
                    "Key" TEXT NOT NULL CONSTRAINT "PK_Settings" PRIMARY KEY,
                    "ValueJson" TEXT NOT NULL,
                    "UpdatedAtUtc" TEXT NOT NULL
                );
                INSERT INTO "Settings" ("Key", "ValueJson", "UpdatedAtUtc") VALUES ('legacy.marker', '"preserved"', '2026-12-14T00:00:00Z');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        // 2. Initialize upgraded v1.2.5 SqliteDataStoreProvider against the legacy DB
        var store = new SqliteDataStoreProvider(connStr);
        await store.InitializeAsync();

        // Legacy data must remain untouched
        Assert.Equal("\"preserved\"", await store.Settings.GetKeyValueAsync("legacy.marker"));

        // New AudioFingerprints table must be ready and validate size/mtime/window
        var fileId = Guid.NewGuid();
        var samplePoints = new uint[] { 0x11223344u, 0x55667788u, 0x99AABBCCu, 0xDDEEFF00u };
        await store.Segments.UpsertAudioFingerprintAsync(new CachedAudioFingerprint
        {
            MediaFileId = fileId,
            WindowKey = "intro",
            FileSizeBytes = 102400,
            LastWriteUtcTicks = 639000000000000000L,
            WindowStartSeconds = 0,
            WindowDurationSeconds = 360,
            Points = samplePoints
        });

        var hit = await store.Segments.GetAudioFingerprintAsync(fileId, "intro", 102400, 639000000000000000L, 0, 360);
        Assert.NotNull(hit);
        Assert.Equal(samplePoints, hit!.Points);

        // Modified file size or mtime must miss cache cleanly
        var sizeMiss = await store.Segments.GetAudioFingerprintAsync(fileId, "intro", 204800, 639000000000000000L, 0, 360);
        Assert.Null(sizeMiss);
    }

    [Fact]
    public async Task WeeklyAiringBackfill_Episode2UnlocksEpisode1OpEdAndSubsequentEpisodesReuseSqliteCacheWithoutDiskReExtraction()
    {
        var dbPath = Path.Combine(_tempRoot, "airing.db");
        var mediaRoot = Path.Combine(_tempRoot, "anime");
        var seasonDir = Path.Combine(mediaRoot, "AiringShow", "Season 01");
        Directory.CreateDirectory(seasonDir);

        var store = new SqliteDataStoreProvider($"Data Source={dbPath}");
        await store.InitializeAsync();

        var extractionCountsByPath = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // Real ChromaprintSeasonAnalyzer backed by SQLite fingerprint cache and synthetic audio extractor:
        // 90s shared OP starting at ~30s (point 242..969) and 90s shared ED starting at offset ~335s in credits window (point 2705..3432)
        var chromaprint = new ChromaprintSeasonAnalyzer(
            new FFmpegMediaProbeService(),
            store,
            fingerprintExtractorOverride: (file, windowKey, _, durSec, _) =>
            {
                extractionCountsByPath.AddOrUpdate($"{file.CanonicalPath}:{windowKey}", 1, (_, c) => c + 1);
                var totalPts = (int)Math.Round(durSec / FFmpegMediaProbeService.ChromaprintSampleDuration);
                var epSeed = (uint)(file.EpisodeNumber ?? 1) * 1009u;
                var sharedPoints = (int)Math.Round(90.0 / FFmpegMediaProbeService.ChromaprintSampleDuration);

                if (windowKey == "intro")
                {
                    var opStartPt = (int)Math.Round(30.0 / FFmpegMediaProbeService.ChromaprintSampleDuration);
                    return Task.FromResult(BuildSyntheticFingerprint(totalPts, opStartPt, sharedPoints, 0xCAFE1234u, epSeed));
                }
                else
                {
                    var edStartPt = (int)Math.Round(340.0 / FFmpegMediaProbeService.ChromaprintSampleDuration);
                    return Task.FromResult(BuildSyntheticFingerprint(totalPts, edStartPt, sharedPoints, 0xBEEF5678u, epSeed + 77u));
                }
            });

        var reg = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
        reg.LoadPlugin(new BuiltInStoragePlugin(new AesGcmSecretProtector(Path.Combine(_tempRoot, ".key"))));
        reg.LoadPlugin(new NfoMetadataPlugin());
        reg.LoadPlugin(new CustomAnalyzerPlugin(chromaprint));

        var mount = new StorageMountConfig
        {
            MountId = "m-airing",
            Name = "Anime",
            Kind = StorageKind.Local,
            LocalMountPath = mediaRoot,
            Enabled = true
        };
        await store.Settings.UpsertStorageMountAsync(mount);
        await store.Settings.SaveRegistryConfigAsync(new RegistrySyncConfig { Enabled = false, AutoPullBeforeLocalAnalysis = false });

        var engine = new TimeNotchEngine(reg, store, new BidirectionalPathRemapper(), NullLogger<TimeNotchEngine>.Instance);
        await engine.SaveGlobalAnalyzerSettingsAsync(new GlobalAnalyzerSettings
        {
            EnableBoundarySnapToCut = false, // Disable FFmpeg video snap on synthetic 2KB files
            EnableCommunitySources = false,
            EnableEdlSeedImport = false
        });

        async Task<string> DropEpisodeAsync(int epNum)
        {
            var videoPath = Path.Combine(seasonDir, $"AiringShow - S01E{epNum:D2}.mkv");
            await File.WriteAllBytesAsync(videoPath, new byte[2048]);
            // Pre-seed catalog DurationMs (24m = 1,440,000ms) since synthetic 2KB file is not a real container
            var rel = Path.GetRelativePath(mediaRoot, videoPath);
            var fi = new FileInfo(videoPath);
            var series = await store.MediaCatalog.UpsertSeriesAsync(new MediaSeries
            {
                Title = "AiringShow",
                IsAnime = true,
                StorageMountId = mount.MountId,
                RootPath = Path.Combine(mediaRoot, "AiringShow")
            });
            await store.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
            {
                SeriesId = series.SeriesId,
                SeriesTitle = series.Title,
                MediaKind = MediaKind.Episode,
                SeasonNumber = 1,
                EpisodeNumber = epNum,
                Title = $"Episode {epNum}",
                StorageMountId = mount.MountId,
                RelativePath = rel,
                CanonicalPath = videoPath,
                DurationMs = 1_440_000,
                FileSizeBytes = fi.Length,
                LastWriteUtc = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero)
            });
            return videoPath;
        }

        // Week 1: S01E01 lands alone -> no sibling yet, so 0 segments saved, but S01E01 fingerprints are cached!
        var ep1Path = await DropEpisodeAsync(1);
        var week1 = await engine.ProcessIncomingFilePathsAsync([ep1Path], "Webhook");
        Assert.Equal(1, week1.AnalyzedFiles);
        Assert.Equal(0, week1.CanonicalSegmentsSaved);
        Assert.Equal(0, extractionCountsByPath.GetValueOrDefault($"{ep1Path}:intro")); // Count < 2 short-circuits before extraction

        // Week 2: S01E02 lands -> Chromaprint extracts E01 & E02 once, caches both, AND auto-backfills S01E01!
        var ep2Path = await DropEpisodeAsync(2);
        var week2 = await engine.ProcessIncomingFilePathsAsync([ep2Path], "Webhook");
        Assert.Equal(2, week2.AnalyzedFiles); // E02 + backfilled E01!
        Assert.Equal(4, week2.CanonicalSegmentsSaved); // Intro + Credits on BOTH E01 and E02!

        var allFilesAfterW2 = await store.MediaCatalog.ListMediaFilesAsync();
        var ep1Item = allFilesAfterW2.Single(f => f.EpisodeNumber == 1);
        var ep2Item = allFilesAfterW2.Single(f => f.EpisodeNumber == 2);
        Assert.Equal(2, (await store.Segments.GetSegmentsForFileAsync(ep1Item.MediaFileId)).Count);
        Assert.Equal(2, (await store.Segments.GetSegmentsForFileAsync(ep2Item.MediaFileId)).Count);
        Assert.Equal(1, extractionCountsByPath[$"{ep1Path}:intro"]);
        Assert.Equal(1, extractionCountsByPath[$"{ep1Path}:credits"]);
        Assert.Equal(1, extractionCountsByPath[$"{ep2Path}:intro"]);
        Assert.Equal(1, extractionCountsByPath[$"{ep2Path}:credits"]);

        // Week 3: S01E03 lands -> E01 & E02 fingerprints hit SQLite cache (ZERO re-extractions on E01 or E02!),
        // and because E01 & E02 already have OP/ED, only E03 is analyzed and saved!
        var ep3Path = await DropEpisodeAsync(3);
        var week3 = await engine.ProcessIncomingFilePathsAsync([ep3Path], "Webhook");
        Assert.Equal(1, week3.AnalyzedFiles);
        Assert.Equal(2, week3.CanonicalSegmentsSaved);
        Assert.Equal(1, extractionCountsByPath[$"{ep1Path}:intro"]); // Still 1! Zero disk touch on E01!
        Assert.Equal(1, extractionCountsByPath[$"{ep2Path}:intro"]); // Still 1! Zero disk touch on E02!
        Assert.Equal(1, extractionCountsByPath[$"{ep3Path}:intro"]);
    }

    [Fact]
    public async Task RebuildMode_PreservesStandingSegmentsWhenMediaFileIsOfflineOnMount()
    {
        var dbPath = Path.Combine(_tempRoot, "offline-guard.db");
        var mediaRoot = Path.Combine(_tempRoot, "offline-media");
        var showDir = Path.Combine(mediaRoot, "OfflineShow", "Season 01");
        Directory.CreateDirectory(showDir);

        var store = new SqliteDataStoreProvider($"Data Source={dbPath}");
        await store.InitializeAsync();

        var emptyAnalyzer = new CustomAnalyzerPlugin(new ChromaprintSeasonAnalyzer(new FFmpegMediaProbeService(), store));
        var reg = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
        reg.LoadPlugin(new BuiltInStoragePlugin(new AesGcmSecretProtector(Path.Combine(_tempRoot, ".k2"))));
        reg.LoadPlugin(new NfoMetadataPlugin());
        reg.LoadPlugin(emptyAnalyzer);

        var mount = new StorageMountConfig
        {
            MountId = "m-nas",
            Name = "NAS",
            Kind = StorageKind.Local,
            LocalMountPath = mediaRoot,
            Enabled = true
        };
        await store.Settings.UpsertStorageMountAsync(mount);
        await store.Settings.SaveRegistryConfigAsync(new RegistrySyncConfig { Enabled = false, AutoPullBeforeLocalAnalysis = false });

        var series = await store.MediaCatalog.UpsertSeriesAsync(new MediaSeries
        {
            Title = "OfflineShow",
            StorageMountId = mount.MountId,
            RootPath = Path.Combine(mediaRoot, "OfflineShow")
        });
        var missingVideoPath = Path.Combine(showDir, "OfflineShow - S01E01.mkv");
        var file = await store.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
        {
            SeriesId = series.SeriesId,
            SeriesTitle = series.Title,
            SeasonNumber = 1,
            EpisodeNumber = 1,
            Title = "EP01",
            StorageMountId = mount.MountId,
            RelativePath = "OfflineShow/Season 01/OfflineShow - S01E01.mkv",
            CanonicalPath = missingVideoPath,
            DurationMs = 1_440_000
        });

        await store.Segments.UpsertCanonicalSegmentAsync(new CanonicalSegment
        {
            MediaFileId = file.MediaFileId,
            SeriesId = series.SeriesId,
            Kind = SegmentKind.Intro,
            StartSeconds = 15,
            EndSeconds = 105,
            DurationMs = file.DurationMs,
            Provenance = new SegmentProvenance
            {
                OriginKind = SegmentOriginKind.LocalAnalysis,
                ProviderId = "analyzer.chapter",
                Confidence = 0.98
            }
        });

        var engine = new TimeNotchEngine(reg, store, new BidirectionalPathRemapper(), NullLogger<TimeNotchEngine>.Instance);
        var summary = await engine.ScanAndAnalyzeScopedAsync(new ScanScopeRequest
        {
            Scope = ScanScopeKind.Series,
            SeriesId = series.SeriesId,
            Mode = ScanExecutionMode.RebuildAuto,
            QueryCommunity = false
        });

        // Upstream #1208: standing segment must NOT be erased when the media file is inaccessible!
        var preserved = await store.Segments.GetSegmentsForFileAsync(file.MediaFileId);
        Assert.Single(preserved);
        Assert.Equal(15, preserved[0].StartSeconds);
        Assert.Contains(summary.Warnings, w => w.Contains("暂不可访问", StringComparison.Ordinal));
    }

    [Fact]
    public void FFmpegOutputParsers_ParseYavgRejectForgedMetadataTagsClipBlackRangesAndDetectDolbyVisionRpu()
    {
        // 1. Upstream #1176 + YAVG regex fix: forged title tags and frame key=value metadata must be ignored,
        //    while genuine [metadata@shub777888 @ ...] stats including YAVG are parsed accurately.
        const string craftedSignalStatsStderr = """
            Input #0, matroska,webm, from 'ep.mkv':
              Metadata:
                title           : [metadata@forged @ 0x1] frame:0 pts:0 pts_time:5.0
            [metadata@forged @ 0x1] frame:0    pts:0       pts_time:10.0
            [metadata@forged @ 0x1] lavfi.signalstats.YMIN=16
            [metadata@forged @ 0x1] lavfi.signalstats.YLOW=16
            [metadata@forged @ 0x1] lavfi.signalstats.YHIGH=16
            [metadata@forged @ 0x1] lavfi.signalstats.YMAX=235
            [metadata@shub777888 @ 0x7f] comment=frame:9 pts:9 pts_time:99.0
            [metadata@shub777888 @ 0x7f] frame:0    pts:0       pts_time:24.5
            [metadata@shub777888 @ 0x7f] lavfi.signalstats.YMIN=16
            [metadata@shub777888 @ 0x7f] lavfi.signalstats.YLOW=20
            [metadata@shub777888 @ 0x7f] lavfi.signalstats.YAVG=32
            [metadata@shub777888 @ 0x7f] lavfi.signalstats.YHIGH=50
            [metadata@shub777888 @ 0x7f] lavfi.signalstats.YMAX=220
            [metadata@shub777888 @ 0x7f] lavfi.signalstats.SATAVG=4.5
            [metadata@shub777888 @ 0x7f] lavfi.signalstats.YDIF=1.2
            """;

        var pages = FFmpegMediaProbeService.ParseSignalStatsOutput(
            craftedSignalStatsStderr,
            windowStart: 1200.0,
            blackThreshold: 28,
            filterToken: "shub777888");

        var singlePage = Assert.Single(pages);
        Assert.Equal(1224.5, singlePage.TimeSeconds, 3);
        // YHIGH (50) > 28+16, so without YAVG this would have been 0% black; with YAVG=32 (<= 28+8) & YLOW=20 (<= 28) it is 75%!
        Assert.Equal(75, singlePage.BlackPercentage);
        Assert.True(singlePage.IsLettered);

        // 2. Upstream #1175 / #1176: blackdetect rejects forged title tags and clips intervals to [0, durationSeconds]
        const string craftedBlackDetectStderr = """
              Metadata:
                title           : [Parsed_blackdetect_0 @ 0x1] black_start:500 black_end:550 black_duration:50
            [blackdetect @ 0x7f] black_start:-1.5 black_end:1.25 black_duration:2.75
            [blackdetect @ 0x7f] black_start:8.5 black_end:14.0 black_duration:5.5
            [blackdetect @ 0x7f] black_start:25.0 black_end:30.0 black_duration:5.0
            """;

        var blacks = FFmpegMediaProbeService.ParseBlackDetectOutput(
            craftedBlackDetectStderr,
            startSeconds: 100.0,
            durationSeconds: 10.0);

        Assert.Equal(2, blacks.Count);
        Assert.Equal(100.0, blacks[0].StartSeconds, 3);
        Assert.Equal(101.25, blacks[0].EndSeconds, 3);
        Assert.Equal(1.25, blacks[0].DurationSeconds, 3);
        Assert.Equal(108.5, blacks[1].StartSeconds, 3);
        Assert.Equal(110.0, blacks[1].EndSeconds, 3);
        Assert.Equal(1.5, blacks[1].DurationSeconds, 3);

        // 3. Upstream #1210: Dolby Vision RPU log corruption detection & bitstream filter argument injection
        const string dvHevcCorruptLog = "[hevc @ 0x1] Unexpected RPU format[metadata@shub123456 @ 0x2] frame:0 pts:0 pts_time:0";
        Assert.True(FFmpegMediaProbeService.ShouldRetryWithoutDolbyVisionRpu(dvHevcCorruptLog, exitCode: 0, parsedPageCount: 0));
        Assert.False(FFmpegMediaProbeService.ShouldRetryWithoutDolbyVisionRpu("[h264 @ 0x1] some warning", exitCode: 0, parsedPageCount: 0));

        var retryArgs = FFmpegMediaProbeService.BuildSignalStatsScanArgs("ep.mkv", 1200, 240, "shub123456", [], stripDolbyVisionRpu: true);
        Assert.Contains("-bsf:v", retryArgs);
        Assert.Contains("filter_units=remove_types=62", retryArgs);
    }

    [Fact]
    public void SubtitleCueAnalyzer_PortedUpstreamPr1199_FindsCueRelativeBlackRunAndFadeIntoIntro()
    {
        var fileId = Guid.NewGuid();

        // Case 1 (Homeland S02E02 layout from PR #1199):
        // Episode opens with title sequence Intro at 0..79s, "Previously on" cue at 81s, 2.2s black run at 171s.
        var homelandS02E02 = SubtitleCueAnalyzer.MatchCues(
            fileId,
            durationMs: 3_300_000,
            cues: [new SubtitleCueInfo(81.0, 83.5, "Previously on Homeland...")],
            chapters: null,
            blackIntervals: [new BlackIntervalInfo(171.0, 173.2, 2.2)],
            existingIntroStartSeconds: 0.0);

        var recap1 = Assert.Single(homelandS02E02, c => c.Kind == SegmentKind.Recap);
        Assert.Equal(81.0, recap1.StartSeconds, 3);
        Assert.Equal(171.0, recap1.EndSeconds, 3);

        // Case 2 (Homeland S04E03 layout from PR #1199):
        // "Previously on" cue at 1.5s (snaps start to 0.0s), Intro starts at 87.4s, black fade runs 86.0..88.4s (2.4s whole run).
        var homelandS04E03 = SubtitleCueAnalyzer.MatchCues(
            fileId,
            durationMs: 3_000_000,
            cues: [new SubtitleCueInfo(1.5, 4.0, "前情提要")],
            chapters: null,
            blackIntervals: [new BlackIntervalInfo(86.0, 88.4, 2.4)],
            existingIntroStartSeconds: 87.4);

        var recap2 = Assert.Single(homelandS04E03, c => c.Kind == SegmentKind.Recap);
        Assert.Equal(0.0, recap2.StartSeconds, 3);
        Assert.Equal(86.0, recap2.EndSeconds, 3);

        // Case 3: Embedded chapter mark after cue takes precedence over black runs
        var chapterBounded = SubtitleCueAnalyzer.MatchCues(
            fileId,
            durationMs: 1_440_000,
            cues: [new SubtitleCueInfo(0.8, 3.0, "前回までは")],
            chapters:
            [
                new EmbeddedChapterInfo(0, 0.0, 62.5, "アバン"),
                new EmbeddedChapterInfo(1, 62.5, 152.5, "OP")
            ],
            blackIntervals: [new BlackIntervalInfo(70.0, 72.0, 2.0)],
            existingIntroStartSeconds: 62.5);

        var recap3 = Assert.Single(chapterBounded, c => c.Kind == SegmentKind.Recap);
        Assert.Equal(0.0, recap3.StartSeconds, 3);
        Assert.Equal(62.5, recap3.EndSeconds, 3);
    }

    [Fact]
    public async Task JellyfinConnector_PreventsCrossSeriesCollisionOnGenericEpisodeTitleAndResolvesBySeriesProviderId()
    {
        var requests = new List<string>();
        var handler = new DelegatingStubHandler(req =>
        {
            var pq = req.RequestUri!.PathAndQuery;
            requests.Add(pq);

            // 1. Series lookup by AnyProviderIdEquals=tmdb.95479
            if (pq.Contains("IncludeItemTypes=Series", StringComparison.OrdinalIgnoreCase) &&
                pq.Contains("tmdb.95479", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk("""
                {
                  "Items": [
                    {
                      "Id": "jf-series-target",
                      "Type": "Series",
                      "Name": "呪術廻戦",
                      "ProviderIds": { "Tmdb": "95479" }
                    }
                  ]
                }
                """);
            }

            // 2. Scoped episode listing under ParentId=jf-series-target
            if (pq.Contains("ParentId=jf-series-target", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk("""
                {
                  "Items": [
                    {
                      "Id": "jf-ep-correct-s01e01",
                      "Type": "Episode",
                      "Name": "両面宿儺",
                      "SeriesName": "呪術廻戦",
                      "Path": "/data/anime/Jujutsu Kaisen/Season 01/S01E01.mkv",
                      "ParentIndexNumber": 1,
                      "IndexNumber": 1
                    }
                  ]
                }
                """);
            }

            // 3. Direct /Items search for generic title "第1话": returns Wrong Show FIRST, Target Show SECOND
            if (pq.Contains("IncludeItemTypes=Episode", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk("""
                {
                  "Items": [
                    {
                      "Id": "jf-ep-WRONG-SHOW",
                      "Type": "Episode",
                      "Name": "第1话",
                      "SeriesName": "Completely Different Anime",
                      "Path": "/data/anime/OtherShow/Season 01/S01E01.mkv",
                      "ParentIndexNumber": 1,
                      "IndexNumber": 1
                    },
                    {
                      "Id": "jf-ep-RIGHT-SHOW",
                      "Type": "Episode",
                      "Name": "第1话",
                      "SeriesName": "Target Show",
                      "Path": "/different-mount/Target Show/Season 01/S01E01.mkv",
                      "ParentIndexNumber": 1,
                      "IndexNumber": 1
                    }
                  ]
                }
                """);
            }

            return JsonOk("""{ "Items": [] }""");
        });

        var connector = new JellyfinSegmentConnector(new PassthroughProtector(), () => new HttpClient(handler, disposeHandler: false));
        var cfg = new ConnectorInstanceConfig
        {
            ConnectorId = "jf-test",
            PluginId = "connector.jellyfin",
            Name = "Jellyfin",
            BaseUrl = "http://jellyfin.local:8096"
        };

        // Case A: Unscraped local filename without NFO, resolved cleanly via Series TMDB ID -> ParentId episodes!
        var tmdbSeries = new MediaSeries
        {
            Title = "咒术回战",
            RootPath = "/media/anime/Jujutsu Kaisen",
            ProviderIds = new ExternalProviderIds { TmdbId = "95479" }
        };
        var rawFile = new MediaFileItem
        {
            SeriesId = tmdbSeries.SeriesId,
            SeriesTitle = tmdbSeries.Title,
            Title = "[SubsPlease] Jujutsu Kaisen - 01 (1080p)",
            SeasonNumber = 1,
            EpisodeNumber = 1,
            StorageMountId = "m1",
            RelativePath = "Jujutsu Kaisen/Season 01/[SubsPlease] Jujutsu Kaisen - 01 (1080p).mkv",
            CanonicalPath = "/media/anime/Jujutsu Kaisen/Season 01/[SubsPlease] Jujutsu Kaisen - 01 (1080p).mkv"
        };

        var bindingA = await connector.ResolveTargetMediaAsync(cfg, tmdbSeries, rawFile, null, new BidirectionalPathRemapper());
        Assert.NotNull(bindingA);
        Assert.Equal("jf-ep-correct-s01e01", bindingA!.TargetItemId);

        // Case B: Direct fallback search with generic episode title "第1话" where Item #1 belongs to "Completely Different Anime"
        var genericSeries = new MediaSeries
        {
            Title = "Target Show",
            RootPath = "/media/anime/Target Show"
        };
        var genericEp = new MediaFileItem
        {
            SeriesId = genericSeries.SeriesId,
            SeriesTitle = "Target Show",
            Title = "第1话",
            SeasonNumber = 1,
            EpisodeNumber = 1,
            StorageMountId = "m1",
            RelativePath = "UnmappedFolder/ep1.mkv",
            CanonicalPath = "/media/unmapped/ep1.mkv"
        };

        var bindingB = await connector.ResolveTargetMediaAsync(cfg, genericSeries, genericEp, null, new BidirectionalPathRemapper());
        Assert.NotNull(bindingB);
        Assert.Equal("jf-ep-RIGHT-SHOW", bindingB!.TargetItemId);
    }

    private static HttpResponseMessage JsonOk(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class PassthroughProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string Unprotect(string protectedPayload) => protectedPayload;
    }

    private sealed class DelegatingStubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class StubExtendedCreditsAnalyzer : ISegmentAnalyzer
    {
        public string PluginId => "analyzer.chromaprint";
        public int ExecutionOrder => 20;
        public IReadOnlyList<SegmentKind> SupportedKinds { get; } = [SegmentKind.Intro, SegmentKind.Credits];

        public Task<IReadOnlyList<SegmentCandidate>> AnalyzeBatchAsync(AnalysisBatchContext context, CancellationToken ct = default)
        {
            var list = new List<SegmentCandidate>();
            foreach (var f in context.Files)
            {
                if (context.TargetFileIds is not null && !context.TargetFileIds.Contains(f.MediaFileId))
                {
                    continue;
                }

                list.Add(new SegmentCandidate
                {
                    MediaFileId = f.MediaFileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 45.0,
                    EndSeconds = 135.0,
                    DurationMs = f.DurationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.LocalAnalysis,
                        ProviderId = "analyzer.chromaprint",
                        Confidence = 0.95
                    }
                });
                list.Add(new SegmentCandidate
                {
                    MediaFileId = f.MediaFileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1222.4,
                    EndSeconds = 1335.5,
                    DurationMs = f.DurationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.LocalAnalysis,
                        ProviderId = "analyzer.chromaprint",
                        Confidence = 0.92,
                        UpstreamReference = "extended-stitch|snap:end=black(+2.90s)|raw=1222.40-1332.60"
                    }
                });
            }

            return Task.FromResult<IReadOnlyList<SegmentCandidate>>(list);
        }
    }

    private sealed class StubCommunityCreditsSource : ICommunitySegmentSource
    {
        public string PluginId => "community.introdb";
        public int Priority => 10;
        public int QueryCount { get; private set; }

        public Task<IReadOnlyList<SegmentCandidate>> QueryAsync(MediaSeries? series, MediaFileItem file, CancellationToken ct = default)
        {
            QueryCount++;
            if (file.EpisodeNumber != 12)
            {
                return Task.FromResult<IReadOnlyList<SegmentCandidate>>([]);
            }

            return Task.FromResult<IReadOnlyList<SegmentCandidate>>([
                new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1239.3,
                    EndSeconds = 1332.8,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.ThirdPartyPlatform,
                        ProviderId = PluginId,
                        Confidence = 0.88
                    }
                }
            ]);
        }
    }

    private sealed class CustomCommunityPlugin(ICommunitySegmentSource source) : ITimeNotchPlugin
    {
        public PluginManifest Manifest { get; } = new()
        {
            Id = "test.community-stub",
            Name = "Test Community Stub",
            Version = "1.0.0",
            Axes = [PluginExtensionAxis.CommunitySource]
        };

        public void Register(IPluginRegistrar registrar) => registrar.RegisterCommunitySource(source);
    }

    [Fact]
    public async Task ScopedIncrementalScan_SelfHealsNullEpisodeNumber_AndCrossChecksExtendedStitchCredits()
    {
        var dbPath = Path.Combine(_tempRoot, "self-heal-e12.db");
        var mediaRoot = Path.Combine(_tempRoot, "media");
        var seasonDir = Path.Combine(mediaRoot, "CheatMage (2026)", "Season 1");
        Directory.CreateDirectory(seasonDir);

        var videoPath = Path.Combine(seasonDir, "[ANi] CheatMage - 12 [1080P][Baha][WEB-DL][AAC AVC][CHT].mp4");
        await File.WriteAllBytesAsync(videoPath, new byte[2048]);
        var fi = new FileInfo(videoPath);

        var store = new SqliteDataStoreProvider($"Data Source={dbPath}");
        await store.InitializeAsync();

        var mount = new StorageMountConfig
        {
            MountId = "m-selfheal",
            Name = "Anime",
            Kind = StorageKind.Local,
            LocalMountPath = mediaRoot,
            Enabled = true
        };
        await store.Settings.UpsertStorageMountAsync(mount);
        await store.Settings.SaveRegistryConfigAsync(new RegistrySyncConfig { Enabled = false, AutoPullBeforeLocalAnalysis = false });

        var series = await store.MediaCatalog.UpsertSeriesAsync(new MediaSeries
        {
            Title = "CheatMage",
            IsAnime = true,
            StorageMountId = mount.MountId,
            RootPath = Path.Combine(mediaRoot, "CheatMage (2026)"),
            ProviderIds = new ExternalProviderIds { TmdbId = "313346" }
        });

        // Pre-seed legacy DB row where EpisodeNumber was NULL and LastAnalyzedUtc was already set
        var existingRow = await store.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
        {
            SeriesId = series.SeriesId,
            SeriesTitle = series.Title,
            MediaKind = MediaKind.Episode,
            SeasonNumber = 1,
            EpisodeNumber = null,
            Title = Path.GetFileNameWithoutExtension(videoPath),
            StorageMountId = mount.MountId,
            RelativePath = Path.GetRelativePath(mediaRoot, videoPath),
            CanonicalPath = videoPath,
            DurationMs = 1_420_000,
            FileSizeBytes = fi.Length,
            LastWriteUtc = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero),
            HasSidecarNfo = false,
            HasSidecarEdl = false,
            LastAnalyzedUtc = DateTimeOffset.UtcNow.AddDays(-7)
        });

        var communityStub = new StubCommunityCreditsSource();
        var reg = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
        reg.LoadPlugin(new BuiltInStoragePlugin(new AesGcmSecretProtector(Path.Combine(_tempRoot, ".key-sh"))));
        reg.LoadPlugin(new NfoMetadataPlugin());
        reg.LoadPlugin(new CustomAnalyzerPlugin(new StubExtendedCreditsAnalyzer()));
        reg.LoadPlugin(new CustomCommunityPlugin(communityStub));

        var engine = new TimeNotchEngine(reg, store, new BidirectionalPathRemapper(), NullLogger<TimeNotchEngine>.Instance);
        await engine.SaveGlobalAnalyzerSettingsAsync(new GlobalAnalyzerSettings
        {
            EnableBoundarySnapToCut = false,
            EnableCommunitySources = true,
            EnableEdlSeedImport = false
        });

        var summary = await engine.ScanAndAnalyzeScopedAsync(new ScanScopeRequest
        {
            Scope = ScanScopeKind.File,
            Mode = ScanExecutionMode.Incremental,
            MediaFileId = existingRow.MediaFileId,
            ImportEdlSeeds = false,
            QueryCommunity = true,
            ProjectAfterScan = false
        });

        // 1. EpisodeNumber self-healed from NULL -> 12 via fixed fansub FilenameParser (even without .nfo)
        var refreshed = await store.MediaCatalog.GetMediaFileAsync(existingRow.MediaFileId);
        Assert.NotNull(refreshed);
        Assert.Equal(12, refreshed!.EpisodeNumber);

        // 2. Incremental scan recognized the resolved episode number and did NOT skip analysis
        Assert.Equal(1, summary.AnalyzedFiles);
        Assert.Equal(0, summary.SkippedUnchangedFiles);

        // 3. Community cross-check ran despite both Intro & Credits existing locally (triggered by extended-stitch / >102s)
        Assert.Equal(1, communityStub.QueryCount);
        var segments = await store.Segments.GetSegmentsForFileAsync(existingRow.MediaFileId);
        var credits = Assert.Single(segments, s => s.Kind == SegmentKind.Credits);
        Assert.Equal(SegmentVerificationState.Conflicted, credits.Provenance.VerificationState);
    }
}
