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
