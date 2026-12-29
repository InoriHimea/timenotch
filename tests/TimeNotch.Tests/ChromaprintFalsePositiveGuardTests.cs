using TimeNotch.Analyzers.BuiltIn.Analyzers;
using TimeNotch.Analyzers.BuiltIn.FFmpeg;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Data.Sqlite;
using Xunit;

namespace TimeNotch.Tests;

public sealed class ChromaprintFalsePositiveGuardTests : IDisposable
{
    private readonly string _tempRoot;

    public ChromaprintFalsePositiveGuardTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"timenotch-fp-guard-{Guid.NewGuid():N}");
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
            // ignore cleanup errors on temp files
        }
    }

    [Fact]
    public async Task OpLessFinale_MatchingOnePartnerBumperAndBgmOutsidePartnerOp_IsRejectedInFullAndIncrementalScan()
    {
        // Reproduces 《重生者的魔法一定要特别》 S02E12:
        // E01-E05 share a 90s OP at 88..178s + identical 4s Baha bumper at 0..4s.
        // E03 and E06 ALSO share 19s of quiet ambient BGM at 4..23s (total 0..23s overlap).
        // E06 has NO OP -> must NOT produce a false 0..23s Intro in either full-season or incremental mode!
        var files = Enumerable.Range(1, 6)
            .Select(ep => MakeEpisode(ep, durationMs: 1_425_000))
            .ToList();

        var analyzer = new ChromaprintSeasonAnalyzer(
            new FFmpegMediaProbeService(),
            fingerprintExtractorOverride: (file, windowKey, _, durSec, _) =>
            {
                if (windowKey != "intro")
                {
                    return Task.FromResult(Array.Empty<uint>());
                }

                var totalPts = ToPoints(durSec);
                var fp = BuildUniqueNoise(totalPts, (uint)file.EpisodeNumber! * 7919u + 17u);

                // Shared 4s publisher bumper (0..4s) on ALL episodes
                StampRegion(fp, 0, ToPoints(4.0), 0xBABA0001u);

                // Shared 90s real OP (88..178s) on E01..E05 only
                if (file.EpisodeNumber <= 5)
                {
                    StampRegion(fp, ToPoints(88.0), ToPoints(90.0), 0xCAFE1111u);
                }

                // Accidental 19s shared BGM (4..23s) between E03 and OP-less E06
                if (file.EpisodeNumber is 3 or 6)
                {
                    StampRegion(fp, ToPoints(4.0), ToPoints(19.0), 0x511E2222u);
                }

                return Task.FromResult(fp);
            });

        // 1. Full-season scan
        var fullCtx = new AnalysisBatchContext(
            MakeSeries("ReturnerMagic"),
            SeasonNumber: 2,
            files,
            new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>(),
            new Dictionary<string, string> { ["chromaprint.snapToCut"] = "false" });

        var fullResults = await analyzer.AnalyzeBatchAsync(fullCtx);
        var fullIntros = fullResults.Where(c => c.Kind == SegmentKind.Intro).ToDictionary(c => c.MediaFileId);

        for (var i = 0; i < 5; i++)
        {
            Assert.True(fullIntros.ContainsKey(files[i].MediaFileId), $"E0{i + 1} should detect its 90s OP");
            var seg = fullIntros[files[i].MediaFileId];
            Assert.InRange(seg.EndSeconds - seg.StartSeconds, 87.0, 92.0);
        }

        Assert.False(fullIntros.ContainsKey(files[5].MediaFileId), "OP-less E06 must NOT emit false 0..23s Intro");

        // 2. Single-episode incremental scan (E01..E05 already persisted with their 90s OP, E06 newly arrived)
        var existing = files.Take(5).ToDictionary(
            f => f.MediaFileId,
            f => (IReadOnlyList<CanonicalSegment>)
            [
                new CanonicalSegment
                {
                    MediaFileId = f.MediaFileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 88.0,
                    EndSeconds = 178.0,
                    DurationMs = f.DurationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.LocalAnalysis,
                        ProviderId = "analyzer.chromaprint",
                        Confidence = 0.95
                    }
                }
            ]);

        var incCtx = new AnalysisBatchContext(
            MakeSeries("ReturnerMagic"),
            SeasonNumber: 2,
            files,
            existing,
            new Dictionary<string, string> { ["chromaprint.snapToCut"] = "false" },
            TargetFileIds: new HashSet<Guid> { files[5].MediaFileId });

        var incResults = await analyzer.AnalyzeBatchAsync(incCtx);
        Assert.DoesNotContain(incResults, c => c.MediaFileId == files[5].MediaFileId && c.Kind == SegmentKind.Intro);
    }

    [Fact]
    public async Task TwoOpLessEpisodes_MutuallyMatchingShortBumperAndBgmInEstablished90sSeason_AreBothRejected()
    {
        // E01..E04 have established 90s OP; BOTH E05 and E06 lack OP and mutually share 0..23s bumper+BGM.
        // Reciprocal check alone sees E05<->E06 mutual overlap, so IsIsolatedShortSeasonOutlier must catch both!
        var files = Enumerable.Range(1, 6)
            .Select(ep => MakeEpisode(ep, durationMs: 1_425_000))
            .ToList();

        var analyzer = new ChromaprintSeasonAnalyzer(
            new FFmpegMediaProbeService(),
            fingerprintExtractorOverride: (file, windowKey, _, durSec, _) =>
            {
                if (windowKey != "intro")
                {
                    return Task.FromResult(Array.Empty<uint>());
                }

                var fp = BuildUniqueNoise(ToPoints(durSec), (uint)file.EpisodeNumber! * 3571u + 9u);
                if (file.EpisodeNumber <= 4)
                {
                    StampRegion(fp, ToPoints(60.0), ToPoints(90.0), 0xA1A10000u);
                }
                else
                {
                    // E05 & E06 share only a 23s bumper+BGM at 0..23s
                    StampRegion(fp, 0, ToPoints(23.0), 0xBAD02323u);
                }

                return Task.FromResult(fp);
            });

        var ctx = new AnalysisBatchContext(
            MakeSeries("TwoOpLessShow"),
            SeasonNumber: 1,
            files,
            new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>(),
            new Dictionary<string, string> { ["chromaprint.snapToCut"] = "false" });

        var results = await analyzer.AnalyzeBatchAsync(ctx);
        var intros = results.Where(c => c.Kind == SegmentKind.Intro).ToDictionary(c => c.MediaFileId);

        Assert.Equal(4, intros.Count);
        Assert.False(intros.ContainsKey(files[4].MediaFileId));
        Assert.False(intros.ContainsKey(files[5].MediaFileId));
    }

    [Fact]
    public async Task LegitimateTwoEpisodeAiringStart_CourTwoOpSwitch_AndWholeSeasonShortOp_AreAllPreserved()
    {
        // 1. 2-episode newly airing show with short 25s OP -> MUST succeed (no >=3 established baseline)
        var twoEpFiles = new[] { MakeEpisode(1), MakeEpisode(2) };
        var twoEpAnalyzer = new ChromaprintSeasonAnalyzer(
            new FFmpegMediaProbeService(),
            fingerprintExtractorOverride: (file, windowKey, _, durSec, _) =>
            {
                if (windowKey != "intro") return Task.FromResult(Array.Empty<uint>());
                var fp = BuildUniqueNoise(ToPoints(durSec), (uint)file.EpisodeNumber! * 997u);
                StampRegion(fp, ToPoints(15.0), ToPoints(25.0), 0x11223344u);
                return Task.FromResult(fp);
            });

        var twoEpRes = await twoEpAnalyzer.AnalyzeBatchAsync(new AnalysisBatchContext(
            MakeSeries("NewAiring"),
            1,
            twoEpFiles,
            new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>(),
            new Dictionary<string, string> { ["chromaprint.snapToCut"] = "false" }));
        Assert.Equal(2, twoEpRes.Count(c => c.Kind == SegmentKind.Intro));

        // 2. 2-cour OP2 switch: E01..E05 have 90s OP1, E06 & E07 introduce a brand new 90s OP2
        var courFiles = Enumerable.Range(1, 7).Select(ep => MakeEpisode(ep)).ToList();
        var courAnalyzer = new ChromaprintSeasonAnalyzer(
            new FFmpegMediaProbeService(),
            fingerprintExtractorOverride: (file, windowKey, _, durSec, _) =>
            {
                if (windowKey != "intro") return Task.FromResult(Array.Empty<uint>());
                var fp = BuildUniqueNoise(ToPoints(durSec), (uint)file.EpisodeNumber! * 2027u);
                if (file.EpisodeNumber <= 5)
                {
                    StampRegion(fp, ToPoints(45.0), ToPoints(90.0), 0x01010101u);
                }
                else
                {
                    StampRegion(fp, ToPoints(70.0), ToPoints(90.0), 0x02020202u);
                }

                return Task.FromResult(fp);
            });

        var courRes = await courAnalyzer.AnalyzeBatchAsync(new AnalysisBatchContext(
            MakeSeries("TwoCourAnime"),
            1,
            courFiles,
            new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>(),
            new Dictionary<string, string> { ["chromaprint.snapToCut"] = "false" }));
        Assert.Equal(7, courRes.Count(c => c.Kind == SegmentKind.Intro));

        // 3. Whole-season short 30s OP across 5 episodes -> MUST succeed
        var shortOpFiles = Enumerable.Range(1, 5).Select(ep => MakeEpisode(ep)).ToList();
        var shortOpAnalyzer = new ChromaprintSeasonAnalyzer(
            new FFmpegMediaProbeService(),
            fingerprintExtractorOverride: (file, windowKey, _, durSec, _) =>
            {
                if (windowKey != "intro") return Task.FromResult(Array.Empty<uint>());
                var fp = BuildUniqueNoise(ToPoints(durSec), (uint)file.EpisodeNumber! * 4093u);
                StampRegion(fp, ToPoints(5.0), ToPoints(30.0), 0x30303030u);
                return Task.FromResult(fp);
            });

        var shortOpRes = await shortOpAnalyzer.AnalyzeBatchAsync(new AnalysisBatchContext(
            MakeSeries("ShortOpShow"),
            1,
            shortOpFiles,
            new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>(),
            new Dictionary<string, string> { ["chromaprint.snapToCut"] = "false" }));
        Assert.Equal(5, shortOpRes.Count(c => c.Kind == SegmentKind.Intro));
    }

    [Fact]
    public async Task SameEpisodeMultiVersionAndDeletedGhostCache_DoNotSelfMatchAsFakeIntro()
    {
        // 1. Multi-version copies of S01E01 (1080p + 4K, identical audio) must not self-match
        var ep1a = MakeEpisode(1, canonicalPath: "/media/Show/S01E01-1080p.mkv");
        var ep1b = MakeEpisode(1, canonicalPath: "/media/Show/S01E01-4K.mkv");
        var sharedFullTrack = BuildUniqueNoise(ToPoints(356.0), 0x9999u);

        var mvAnalyzer = new ChromaprintSeasonAnalyzer(
            new FFmpegMediaProbeService(),
            fingerprintExtractorOverride: (_, windowKey, _, _, _) =>
                Task.FromResult(windowKey == "intro" ? sharedFullTrack : Array.Empty<uint>()));

        var mvRes = await mvAnalyzer.AnalyzeBatchAsync(new AnalysisBatchContext(
            MakeSeries("MultiVersionShow"),
            1,
            [ep1a, ep1b],
            new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>(),
            new Dictionary<string, string> { ["chromaprint.snapToCut"] = "false" }));
        Assert.Empty(mvRes);

        // 2. Unparsed duplicate (EpisodeNumber == null) with identical full-window audio must also be skipped
        var dupA = MakeEpisode(null, canonicalPath: "/media/Show/[ANi] Show - 24.mp4");
        var dupB = MakeEpisode(12, canonicalPath: "/media/Show/Show - S02E12.mp4");
        var dupRes = await mvAnalyzer.AnalyzeBatchAsync(new AnalysisBatchContext(
            MakeSeries("UnparsedDupShow"),
            2,
            [dupA, dupB],
            new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>(),
            new Dictionary<string, string> { ["chromaprint.snapToCut"] = "false" }));
        Assert.Empty(dupRes);

        // 3. Stale deleted/renamed ghost row with cached SQLite fingerprint must NOT serve cache when file no longer exists
        var dbPath = Path.Combine(_tempRoot, "ghost-cache.db");
        var store = new SqliteDataStoreProvider($"Data Source={dbPath}");
        await store.InitializeAsync();

        var missingGhost = MakeEpisode(null, canonicalPath: Path.Combine(_tempRoot, "renamed-away-24.mp4"));
        var existingFilePath = Path.Combine(_tempRoot, "S02E12.mp4");
        await File.WriteAllBytesAsync(existingFilePath, new byte[4096]);
        var existingReal = MakeEpisode(12, canonicalPath: existingFilePath);

        var (introEnd, creditsStart) = ChromaprintSeasonAnalyzer.ComputeSearchWindows(existingReal.DurationMs / 1000.0);
        var creditsDur = existingReal.DurationMs / 1000.0 - creditsStart;
        var sharedCreditsTrack = BuildUniqueNoise(ToPoints(creditsDur), 0x8888u);

        await store.Segments.UpsertAudioFingerprintAsync(new CachedAudioFingerprint
        {
            MediaFileId = missingGhost.MediaFileId,
            WindowKey = "intro",
            FileSizeBytes = missingGhost.FileSizeBytes,
            LastWriteUtcTicks = missingGhost.LastWriteUtc.UtcTicks,
            WindowStartSeconds = 0,
            WindowDurationSeconds = introEnd,
            Points = sharedFullTrack
        });
        await store.Segments.UpsertAudioFingerprintAsync(new CachedAudioFingerprint
        {
            MediaFileId = missingGhost.MediaFileId,
            WindowKey = "credits",
            FileSizeBytes = missingGhost.FileSizeBytes,
            LastWriteUtcTicks = missingGhost.LastWriteUtc.UtcTicks,
            WindowStartSeconds = creditsStart,
            WindowDurationSeconds = creditsDur,
            Points = sharedCreditsTrack
        });
        await store.Segments.UpsertAudioFingerprintAsync(new CachedAudioFingerprint
        {
            MediaFileId = existingReal.MediaFileId,
            WindowKey = "intro",
            FileSizeBytes = existingReal.FileSizeBytes,
            LastWriteUtcTicks = existingReal.LastWriteUtc.UtcTicks,
            WindowStartSeconds = 0,
            WindowDurationSeconds = introEnd,
            Points = sharedFullTrack
        });
        await store.Segments.UpsertAudioFingerprintAsync(new CachedAudioFingerprint
        {
            MediaFileId = existingReal.MediaFileId,
            WindowKey = "credits",
            FileSizeBytes = existingReal.FileSizeBytes,
            LastWriteUtcTicks = existingReal.LastWriteUtc.UtcTicks,
            WindowStartSeconds = creditsStart,
            WindowDurationSeconds = creditsDur,
            Points = sharedCreditsTrack
        });

        // Production mode (fingerprintExtractorOverride == null) with a nonexistent ffmpeg path to prove
        // neither the missing ghost row nor the cache-backed existing file shells out to ffmpeg.
        var prodAnalyzer = new ChromaprintSeasonAnalyzer(
            new FFmpegMediaProbeService { FFmpegExecutable = "/nonexistent/ffmpeg" },
            store);
        var ghostRes = await prodAnalyzer.AnalyzeBatchAsync(new AnalysisBatchContext(
            MakeSeries("GhostCacheShow"),
            2,
            [missingGhost, existingReal],
            new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>(),
            new Dictionary<string, string> { ["chromaprint.snapToCut"] = "false" }));
        Assert.Empty(ghostRes);
    }

    [Fact]
    public async Task CreditsLessFinale_MatchingOnePartnerNonEdBgm_IsRejectedReciprocally()
    {
        // E01..E05 share a 90s ED at 1330..1420s (offset 355..445s inside credits window 975..1425s).
        // E06 has NO standard ED, but accidentally shares 22s of dramatic BGM with E03 at 1100..1122s
        // (offset 125..147s inside credits window). E06 must NOT emit a false Credits segment!
        var files = Enumerable.Range(1, 6)
            .Select(ep => MakeEpisode(ep, durationMs: 1_425_000))
            .ToList();

        var analyzer = new ChromaprintSeasonAnalyzer(
            new FFmpegMediaProbeService(),
            fingerprintExtractorOverride: (file, windowKey, _, durSec, _) =>
            {
                if (windowKey != "credits")
                {
                    return Task.FromResult(Array.Empty<uint>());
                }

                var fp = BuildUniqueNoise(ToPoints(durSec), (uint)file.EpisodeNumber! * 6131u + 5u);
                if (file.EpisodeNumber <= 5)
                {
                    StampRegion(fp, ToPoints(355.0), ToPoints(90.0), 0xEDED9090u);
                }

                if (file.EpisodeNumber is 3 or 6)
                {
                    StampRegion(fp, ToPoints(125.0), ToPoints(22.0), 0xB6B62222u);
                }

                return Task.FromResult(fp);
            });

        var res = await analyzer.AnalyzeBatchAsync(new AnalysisBatchContext(
            MakeSeries("FinaleInsertSongShow"),
            1,
            files,
            new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>(),
            new Dictionary<string, string> { ["chromaprint.snapToCut"] = "false" }));

        var credits = res.Where(c => c.Kind == SegmentKind.Credits).ToDictionary(c => c.MediaFileId);
        Assert.Equal(5, credits.Count);
        Assert.False(credits.ContainsKey(files[5].MediaFileId), "Credits-less finale must not emit false non-ED BGM match");
    }

    [Fact]
    public async Task OpAsEdFinaleAndPremiere_MatchesSiblingVerifiedOpIntoCredits_WhileRejectingShortBgm()
    {
        // 1. Finale OP-as-ED (reproduces 《和沒有信徒的女神大人一起攻略異世界》 S01E12):
        // E01..E05 have 90s OP at 65..155s and 90s ED at 1325..1415s.
        // E06 has NO OP and NO regular ED, instead plays the 90s OP song at 1229..1316s (offset 259..346s
        // inside credits window 970..1420s), followed by a 103s post-ED epilogue.
        var files = Enumerable.Range(1, 6)
            .Select(ep => MakeEpisode(ep, durationMs: 1_420_000))
            .ToList();

        var analyzer = new ChromaprintSeasonAnalyzer(
            new FFmpegMediaProbeService(),
            fingerprintExtractorOverride: (file, windowKey, _, durSec, _) =>
            {
                var fp = BuildUniqueNoise(ToPoints(durSec), (uint)file.EpisodeNumber! * 8191u + (windowKey == "intro" ? 1u : 2u));
                if (windowKey == "intro")
                {
                    if (file.EpisodeNumber <= 5)
                    {
                        StampRegion(fp, ToPoints(65.0), ToPoints(90.0), 0x0909A5E0u);
                    }
                }
                else
                {
                    if (file.EpisodeNumber <= 5)
                    {
                        StampRegion(fp, ToPoints(355.0), ToPoints(90.0), 0xEDED1234u);
                    }
                    else
                    {
                        // E06 plays the OP song during credits window at 1229..1316s (970 + 259 = 1229s)
                        StampRegion(fp, ToPoints(259.0), ToPoints(87.0), 0x0909A5E0u);
                    }
                }

                return Task.FromResult(fp);
            });

        // Incremental single-episode scan (E01..E05 already persisted with OP + ED, E06 newly arrived)
        var existing = files.Take(5).ToDictionary(
            f => f.MediaFileId,
            f => (IReadOnlyList<CanonicalSegment>)
            [
                new CanonicalSegment
                {
                    MediaFileId = f.MediaFileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 65.0,
                    EndSeconds = 155.0,
                    DurationMs = f.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.LocalAnalysis, ProviderId = "analyzer.chromaprint", Confidence = 0.96 }
                },
                new CanonicalSegment
                {
                    MediaFileId = f.MediaFileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1325.0,
                    EndSeconds = 1415.0,
                    DurationMs = f.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.LocalAnalysis, ProviderId = "analyzer.chromaprint", Confidence = 0.96 }
                }
            ]);

        var incRes = await analyzer.AnalyzeBatchAsync(new AnalysisBatchContext(
            MakeSeries("ZeroBelievers"),
            1,
            files,
            existing,
            new Dictionary<string, string> { ["chromaprint.snapToCut"] = "false" },
            TargetFileIds: new HashSet<Guid> { files[5].MediaFileId }));

        Assert.DoesNotContain(incRes, c => c.MediaFileId == files[5].MediaFileId && c.Kind == SegmentKind.Intro);
        var opAsEd = Assert.Single(incRes, c => c.MediaFileId == files[5].MediaFileId && c.Kind == SegmentKind.Credits);
        Assert.InRange(opAsEd.StartSeconds, 1228.0, 1230.5);
        Assert.InRange(opAsEd.EndSeconds, 1314.5, 1317.5);
        Assert.Equal("op-as-ed", opAsEd.Provenance.UpstreamReference);

        // 2. Two-episode airing premiere: E01 plays OP at the end as ED, E02 plays normal OP at start
        var ep1 = MakeEpisode(1, durationMs: 1_420_000);
        var ep2 = MakeEpisode(2, durationMs: 1_420_000);
        var premiereAnalyzer = new ChromaprintSeasonAnalyzer(
            new FFmpegMediaProbeService(),
            fingerprintExtractorOverride: (file, windowKey, _, durSec, _) =>
            {
                var fp = BuildUniqueNoise(ToPoints(durSec), (uint)file.EpisodeNumber! * 1301u + (windowKey == "intro" ? 3u : 4u));
                if (file.EpisodeNumber == 2 && windowKey == "intro")
                {
                    StampRegion(fp, ToPoints(60.0), ToPoints(90.0), 0x0909BBBBu);
                }
                else if (file.EpisodeNumber == 1 && windowKey == "credits")
                {
                    StampRegion(fp, ToPoints(350.0), ToPoints(90.0), 0x0909BBBBu);
                }

                return Task.FromResult(fp);
            });

        var ep2Existing = new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>
        {
            [ep2.MediaFileId] =
            [
                new CanonicalSegment
                {
                    MediaFileId = ep2.MediaFileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 60.0,
                    EndSeconds = 150.0,
                    DurationMs = ep2.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.LocalAnalysis, ProviderId = "analyzer.chromaprint", Confidence = 0.96 }
                }
            ]
        };

        var premRes = await premiereAnalyzer.AnalyzeBatchAsync(new AnalysisBatchContext(
            MakeSeries("PremiereOpAsEd"),
            1,
            [ep1, ep2],
            ep2Existing,
            new Dictionary<string, string> { ["chromaprint.snapToCut"] = "false" },
            TargetFileIds: new HashSet<Guid> { ep1.MediaFileId }));
        var premEd = Assert.Single(premRes, c => c.MediaFileId == ep1.MediaFileId && c.Kind == SegmentKind.Credits);
        Assert.Equal("op-as-ed", premEd.Provenance.UpstreamReference);

        // 3. Negative guard: short 25s clip of OP/BGM in finale tail (< 45s) must NOT trigger OP-as-ED
        var shortBgmAnalyzer = new ChromaprintSeasonAnalyzer(
            new FFmpegMediaProbeService(),
            fingerprintExtractorOverride: (file, windowKey, _, durSec, _) =>
            {
                var fp = BuildUniqueNoise(ToPoints(durSec), (uint)file.EpisodeNumber! * 9001u + (windowKey == "intro" ? 5u : 6u));
                if (windowKey == "intro" && file.EpisodeNumber <= 5)
                {
                    StampRegion(fp, ToPoints(65.0), ToPoints(90.0), 0x0909CCCCu);
                }
                else if (windowKey == "credits" && file.EpisodeNumber == 6)
                {
                    StampRegion(fp, ToPoints(260.0), ToPoints(25.0), 0x0909CCCCu);
                }

                return Task.FromResult(fp);
            });

        var negRes = await shortBgmAnalyzer.AnalyzeBatchAsync(new AnalysisBatchContext(
            MakeSeries("ShortBgmGuard"),
            1,
            files,
            existing,
            new Dictionary<string, string> { ["chromaprint.snapToCut"] = "false" },
            TargetFileIds: new HashSet<Guid> { files[5].MediaFileId }));
        Assert.DoesNotContain(negRes, c => c.MediaFileId == files[5].MediaFileId && c.Kind == SegmentKind.Credits);
    }

    [Fact]
    public void KeyframeCreditsAnalyzer_StrongFinaleBlackRollWith103sEpilogue_IsDetectedWhileShortDarkSceneIsRejected()
    {
        const double dur = 1420.03;

        // 1. Keyframe visual pages: 85s black-bg lettered roll (1231..1316s) + stray dark epilogue frame at 1390s
        var pages = new List<KeyframeVisualPage>();
        for (var t = 1231.0; t <= 1316.0; t += 8.5)
        {
            pages.Add(new KeyframeVisualPage(t, BlackPercentage: 92, LumaMin: 16, LumaLow: 16, LumaHigh: 20, LumaMax: 235, Saturation: 0.1, FrameDifference: 2.0));
        }
        // Bright epilogue frames + one stray dark transition at 1390s
        pages.Add(new KeyframeVisualPage(1340.0, 5, 40, 80, 180, 230, 55.0, 12.0));
        pages.Add(new KeyframeVisualPage(1390.0, 95, 16, 16, 18, 220, 0.1, 1.0));
        pages.Add(new KeyframeVisualPage(1410.0, 10, 45, 90, 190, 235, 60.0, 10.0));

        var rollDetected = KeyframeCreditsAnalyzer.DetectCreditsFromKeyframePages(pages, dur, MediaKind.Episode);
        Assert.NotNull(rollDetected);
        Assert.InRange(rollDetected.Value.StartSeconds, 1230.0, 1232.0);
        Assert.InRange(rollDetected.Value.EndSeconds, 1315.0, 1317.0);

        // 2. Dense black intervals covering 1231..1317s (103s epilogue tail) -> detected
        var finaleBlacks = new[]
        {
            new BlackIntervalInfo(1231.4, 1245.0, 13.6),
            new BlackIntervalInfo(1247.0, 1264.0, 17.0),
            new BlackIntervalInfo(1268.0, 1289.0, 21.0),
            new BlackIntervalInfo(1292.0, 1316.9, 24.9)
        };
        var blackDetected = KeyframeCreditsAnalyzer.DetectCreditsFromBlackIntervals(finaleBlacks, dur, MediaKind.Episode);
        Assert.NotNull(blackDetected);
        Assert.InRange(blackDetected.Value.StartSeconds, 1231.0, 1232.0);
        Assert.InRange(blackDetected.Value.EndSeconds, 1316.0, 1317.5);

        // 3. Short 30s dark scene far from EOF (110s tail) -> STILL rejected!
        var shortDarkScene = new[]
        {
            new BlackIntervalInfo(1280.0, 1294.0, 14.0),
            new BlackIntervalInfo(1296.0, 1310.0, 14.0)
        };
        Assert.Null(KeyframeCreditsAnalyzer.DetectCreditsFromBlackIntervals(shortDarkScene, dur, MediaKind.Episode));
    }

    [Fact]
    public void FindSharedRegion_StitchesExtendedFinaleEdit_AcrossInsertedVerse2Bridge()
    {
        // Reference TV-size 90s song inside rhs at [30s..120s]
        var rhs = BuildUniqueNoise(ToPoints(150), 9101);
        var tvSong = BuildUniqueNoise(ToPoints(90), 55555);
        Array.Copy(tvSong, 0, rhs, ToPoints(30), tvSong.Length);

        // Target finale plays an extended 110s edit inside lhs:
        //   [75s..142s] (67s) = tvSong[7s..74s] (Verse 1 + Chorus 1)
        //   [142s..164s] (22s) = unique full-version Verse 2 / bridge (not in TV-size)
        //   [164s..185s] (21s) = tvSong[65s..86s] (Final Chorus tail + Outro, +31s net shift)
        var lhs = BuildUniqueNoise(ToPoints(260), 9202);
        Array.Copy(tvSong, ToPoints(7), lhs, ToPoints(75), ToPoints(67));
        Array.Copy(tvSong, ToPoints(65), lhs, ToPoints(164), ToPoints(21));

        // Default (allowExtendedStitch: false, used for Intro): returns only the 67s primary run
        var unstitched = ChromaprintSeasonAnalyzer.FindSharedRegion(lhs, rhs, 15.0, 180.0, allowExtendedStitch: false);
        Assert.NotNull(unstitched);
        Assert.False(unstitched!.Value.IsExtendedStitch);
        Assert.InRange(unstitched.Value.LhsStartSeconds, 74.0, 76.0);
        Assert.InRange(unstitched.Value.LhsEndSeconds, 141.0, 143.0);

        // Extended stitch enabled (used for Credits / OP-as-ED): stitches across the 22s bridge to 185s!
        var stitched = ChromaprintSeasonAnalyzer.FindSharedRegion(lhs, rhs, 15.0, 180.0, allowExtendedStitch: true);
        Assert.NotNull(stitched);
        Assert.True(stitched!.Value.IsExtendedStitch);
        Assert.InRange(stitched.Value.LhsStartSeconds, 74.0, 76.0);
        Assert.InRange(stitched.Value.LhsEndSeconds, 184.0, 186.0);
        Assert.InRange(stitched.Value.Confidence, 0.90, 0.97);

        // Symmetric backward stitch: shorter head (25s) + 20s bridge + longer tail (50s)
        var lhsBack = BuildUniqueNoise(ToPoints(260), 9303);
        Array.Copy(tvSong, ToPoints(0), lhsBack, ToPoints(60), ToPoints(25));
        Array.Copy(tvSong, ToPoints(35), lhsBack, ToPoints(105), ToPoints(50));
        var backStitched = ChromaprintSeasonAnalyzer.FindSharedRegion(lhsBack, rhs, 15.0, 180.0, allowExtendedStitch: true);
        Assert.NotNull(backStitched);
        Assert.True(backStitched!.Value.IsExtendedStitch);
        Assert.InRange(backStitched.Value.LhsStartSeconds, 59.0, 61.0);
        Assert.InRange(backStitched.Value.LhsEndSeconds, 154.0, 156.0);

        // Negative guard: repeating Verse 1 from the start (not advancing into rhs tail) must NOT stitch
        var lhsRepeatHead = BuildUniqueNoise(ToPoints(260), 9404);
        Array.Copy(tvSong, ToPoints(0), lhsRepeatHead, ToPoints(60), ToPoints(60));
        Array.Copy(tvSong, ToPoints(0), lhsRepeatHead, ToPoints(140), ToPoints(22));
        var noStitchRepeat = ChromaprintSeasonAnalyzer.FindSharedRegion(lhsRepeatHead, rhs, 15.0, 180.0, allowExtendedStitch: true);
        Assert.NotNull(noStitchRepeat);
        Assert.False(noStitchRepeat!.Value.IsExtendedStitch);
        Assert.InRange(noStitchRepeat.Value.LhsEndSeconds, 119.0, 121.0);
    }

    [Fact]
    public async Task FinaleExtendedOpAsEd_StitchesFullCreditsAndTagsExtendedStitch()
    {
        var series = MakeSeries("Extended Finale OP-as-ED Anime");
        const long durationMs = 1_420_000; // 1420s
        var ep1 = MakeEpisode(1, durationMs);
        var ep2 = MakeEpisode(2, durationMs);
        var ep3 = MakeEpisode(3, durationMs);
        var ep12 = MakeEpisode(12, durationMs); // Finale: no OP, extended OP-as-ED + 87s epilogue

        var opSong = BuildUniqueNoise(ToPoints(90), 80801);
        var edSong = BuildUniqueNoise(ToPoints(90), 80802);

        var fps = new Dictionary<(Guid, string), uint[]>();
        var (introEnd, credStart) = ChromaprintSeasonAnalyzer.ComputeSearchWindows(1420.0);
        var introLen = ToPoints(introEnd);
        var credLen = ToPoints(1420.0 - credStart);

        foreach (var (ep, seed) in new[] { (ep1, 101u), (ep2, 202u), (ep3, 303u) })
        {
            var introFp = BuildUniqueNoise(introLen, seed * 11);
            Array.Copy(opSong, 0, introFp, ToPoints(45), opSong.Length);
            fps[(ep.MediaFileId, "intro")] = introFp;

            var credFp = BuildUniqueNoise(credLen, seed * 29);
            Array.Copy(edSong, 0, credFp, ToPoints(1330 - credStart), edSong.Length);
            fps[(ep.MediaFileId, "credits")] = credFp;
        }

        // E12 has no OP; credits window plays extended OP-as-ED:
        //   1222..1289s (67s) = opSong[7..74s], 22s unique bridge, 1311..1332s (21s) = opSong[65..86s]
        fps[(ep12.MediaFileId, "intro")] = BuildUniqueNoise(introLen, 99911);
        var ep12CredFp = BuildUniqueNoise(credLen, 99929);
        Array.Copy(opSong, ToPoints(7), ep12CredFp, ToPoints(1222 - credStart), ToPoints(67));
        Array.Copy(opSong, ToPoints(65), ep12CredFp, ToPoints(1311 - credStart), ToPoints(21));
        fps[(ep12.MediaFileId, "credits")] = ep12CredFp;

        var analyzer = new ChromaprintSeasonAnalyzer(
            new FFmpegMediaProbeService { FFmpegExecutable = "/nonexistent/ffmpeg" },
            fingerprintExtractorOverride: (file, key, _, _, _) => Task.FromResult(fps[(file.MediaFileId, key)]));

        var ctx = new AnalysisBatchContext(
            series,
            1,
            [ep1, ep2, ep3, ep12],
            new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>(),
            new Dictionary<string, string> { ["chromaprint.snapToCut"] = "false" },
            new HashSet<Guid> { ep12.MediaFileId });

        var results = await analyzer.AnalyzeBatchAsync(ctx);
        Assert.DoesNotContain(results, c => c.MediaFileId == ep12.MediaFileId && c.Kind == SegmentKind.Intro);

        var e12Credits = Assert.Single(results, c => c.MediaFileId == ep12.MediaFileId && c.Kind == SegmentKind.Credits);
        Assert.InRange(e12Credits.StartSeconds, 1221.0, 1223.5);
        Assert.InRange(e12Credits.EndSeconds, 1331.0, 1333.5);
        Assert.Contains("op-as-ed", e12Credits.Provenance.UpstreamReference ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Contains("extended-stitch", e12Credits.Provenance.UpstreamReference ?? "", StringComparison.OrdinalIgnoreCase);
    }

    private static MediaSeries MakeSeries(string title) =>
        new()
        {
            Title = title,
            IsAnime = true,
            RootPath = $"/media/{title}"
        };

    private static MediaFileItem MakeEpisode(int? episodeNumber, long durationMs = 1_425_000, string? canonicalPath = null) =>
        new()
        {
            MediaFileId = Guid.NewGuid(),
            SeriesId = Guid.NewGuid(),
            MediaKind = MediaKind.Episode,
            SeasonNumber = 1,
            EpisodeNumber = episodeNumber,
            Title = episodeNumber.HasValue ? $"E{episodeNumber.Value:D2}" : "Unparsed",
            StorageMountId = "m-test",
            RelativePath = $"show/S01E{episodeNumber ?? 99:D2}.mp4",
            CanonicalPath = canonicalPath ?? $"/media/show/S01E{episodeNumber ?? 99:D2}.mp4",
            DurationMs = durationMs,
            FileSizeBytes = 4096,
            LastWriteUtc = new DateTimeOffset(2026, 12, 27, 0, 0, 0, TimeSpan.Zero)
        };

    private static int ToPoints(double seconds) =>
        (int)Math.Round(seconds / FFmpegMediaProbeService.ChromaprintSampleDuration);

    private static uint[] BuildUniqueNoise(int length, uint seed)
    {
        var arr = new uint[length];
        var state = seed == 0 ? 1u : seed;
        for (var i = 0; i < length; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            arr[i] = state;
        }
        return arr;
    }

    private static void StampRegion(uint[] target, int startIndex, int count, uint seed)
    {
        var state = seed == 0 ? 1u : seed;
        var end = Math.Min(target.Length, startIndex + count);
        for (var i = Math.Max(0, startIndex); i < end; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            target[i] = state;
        }
    }
}
