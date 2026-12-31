// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using Microsoft.Extensions.Logging.Abstractions;
using TimeNotch.Analyzers.BuiltIn.Analyzers;
using TimeNotch.Analyzers.BuiltIn.FFmpeg;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.Orchestration;
using TimeNotch.Core.PluginHost;
using TimeNotch.Data.Sqlite;
using TimeNotch.Storage.BuiltIn;
using Xunit;

namespace TimeNotch.Tests;

public sealed class AnalyzerSettingsAndSnapTests
{
    [Fact]
    public async Task GlobalAnalyzerSettings_PersistsAndClampsOutOfRangeValues()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tn-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new SqliteDataStoreProvider($"Data Source={Path.Combine(tempDir, "settings.db")}");
            await store.InitializeAsync();
            var registry = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
            var engine = new TimeNotchEngine(registry, store, new BidirectionalPathRemapper(), NullLogger<TimeNotchEngine>.Instance);

            var defaults = await engine.GetGlobalAnalyzerSettingsAsync();
            Assert.True(defaults.EnableChapterAnalyzer);
            Assert.True(defaults.EnableChromaprintAnalyzer);
            Assert.False(defaults.EnableDerivedPreview);
            Assert.True(defaults.EnableBoundarySnapToCut);
            Assert.Equal(3.5, defaults.BoundarySnapSearchRadiusSeconds);

            var saved = await engine.SaveGlobalAnalyzerSettingsAsync(new GlobalAnalyzerSettings
            {
                EnableDerivedPreview = true,
                EnableCommunitySources = false,
                EnableBoundarySnapToCut = true,
                BoundarySnapSearchRadiusSeconds = 999.0, // clamped to 10.0
                SilenceNoiseThresholdDb = -5.0, // clamped to -15.0
                ChromaprintConsensusClusterToleranceSeconds = 0.2, // clamped to 2.0
                DefaultEdlImport = new EdlImportOptions
                {
                    HistoricalStartOffsetSeconds = 2.0,
                    HistoricalEndOffsetSeconds = -3.0,
                    HistoricalTailBufferSeconds = 5.0
                }
            });

            Assert.True(saved.EnableDerivedPreview);
            Assert.False(saved.EnableCommunitySources);
            Assert.Equal(10.0, saved.BoundarySnapSearchRadiusSeconds);
            Assert.Equal(-15.0, saved.SilenceNoiseThresholdDb);
            Assert.Equal(2.0, saved.ChromaprintConsensusClusterToleranceSeconds);

            var reloaded = await engine.GetGlobalAnalyzerSettingsAsync();
            Assert.Equal(saved, reloaded);

            var opts = TimeNotchEngine.BuildAnalyzerOptionsDictionary(reloaded);
            Assert.Equal("true", opts["enableDerivedPreview"]);
            Assert.Equal("true", opts["chromaprint.snapToCut"]);
            Assert.Equal("10", opts["chromaprint.snapRadiusSec"]);
            Assert.Equal("-15", opts["chromaprint.silenceNoiseDb"]);
            Assert.Equal("2", opts["chromaprint.clusterToleranceSec"]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ParseSilenceDetectOutput_ExtractsCompleteAndTrailingSilenceIntervals()
    {
        const string sampleStderr = """
            [silencedetect @ 0x7f] silence_start: 1.250
            [silencedetect @ 0x7f] silence_end: 2.050 | silence_duration: 0.800
            [silencedetect @ 0x7f] silence_start: 5.500
            """;

        var intervals = FFmpegMediaProbeService.ParseSilenceDetectOutput(
            sampleStderr,
            windowOffsetSeconds: 100.0,
            windowDurationSeconds: 7.0);

        Assert.Equal(2, intervals.Count);
        Assert.Equal(101.25, intervals[0].StartSeconds, 3);
        Assert.Equal(102.05, intervals[0].EndSeconds, 3);
        Assert.Equal(0.8, intervals[0].DurationSeconds, 3);

        Assert.Equal(105.5, intervals[1].StartSeconds, 3);
        Assert.Equal(107.0, intervals[1].EndSeconds, 3);
        Assert.Equal(1.5, intervals[1].DurationSeconds, 3);
    }

    [Fact]
    public void SnapBoundaryToCut_PrefersBlackCutWithSilenceCorroboration()
    {
        // Chromaprint says OP starts at 141.2s; real black transition is 140.00-140.40s + silence 139.8-140.3s
        var blacks = new[] { new BlackIntervalInfo(140.0, 140.4, 0.4) };
        var silences = new[] { new SilenceIntervalInfo(139.8, 140.3, 0.5) };

        var startSnap = ChromaprintSeasonAnalyzer.SnapBoundaryToCut(
            rawSeconds: 141.2,
            isStartBoundary: true,
            searchRadiusSeconds: 3.5,
            blacks,
            silences);

        Assert.Equal(140.0, startSnap.SnappedSeconds, 3);
        Assert.Equal(-1.2, startSnap.DeltaSeconds, 3);
        Assert.Equal("black+silence", startSnap.Evidence);

        // End boundary snaps to black End (resumed content first frame)
        var endBlacks = new[] { new BlackIntervalInfo(229.6, 230.0, 0.4) };
        var endSnap = ChromaprintSeasonAnalyzer.SnapBoundaryToCut(
            rawSeconds: 228.9,
            isStartBoundary: false,
            searchRadiusSeconds: 3.5,
            endBlacks,
            []);

        Assert.Equal(230.0, endSnap.SnappedSeconds, 3);
        Assert.Equal("black", endSnap.Evidence);
    }

    [Fact]
    public void SnapBoundaryToCut_FallsBackToSilenceAndIgnoresLongDarkScenes()
    {
        // Long 12s dark scene must be ignored as not a transition cut
        var longDark = new[] { new BlackIntervalInfo(135.0, 147.0, 12.0) };
        var silences = new[] { new SilenceIntervalInfo(139.2, 140.2, 1.0) };

        var snap = ChromaprintSeasonAnalyzer.SnapBoundaryToCut(
            rawSeconds: 141.1,
            isStartBoundary: true,
            searchRadiusSeconds: 3.5,
            longDark,
            silences);

        Assert.Equal("silence", snap.Evidence);
        Assert.Equal(140.05, snap.SnappedSeconds, 3);
    }

    [Fact]
    public void SnapBoundaryToCut_LeavesRawBoundaryUntouchedWhenNoCutExists()
    {
        var snap = ChromaprintSeasonAnalyzer.SnapBoundaryToCut(
            rawSeconds: 140.5,
            isStartBoundary: true,
            searchRadiusSeconds: 3.5,
            [],
            []);

        Assert.Equal(140.5, snap.SnappedSeconds, 3);
        Assert.Equal(0, snap.DeltaSeconds, 3);
        Assert.Equal("none", snap.Evidence);
    }

    [Fact]
    public void SelectConsensusMatch_RecoversFullLengthIntroWhenMajorityPartnersHaveDialogueOverlay()
    {
        // Real-world S02E10 distribution: 6 partners have 25-73s of dialogue overlaid over the OP start,
        // 1 partner has 8s overlay + 2.7s post-OP bleed, and 2 clean partners match the full ~89s OP.
        var matches = new[]
        {
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(83.076, 136.314, 0, 0, 0.94),
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(104.990, 136.686, 0, 0, 0.94),
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(87.905, 135.695, 0, 0, 0.95),
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(108.581, 135.571, 0, 0, 0.95),
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(118.857, 135.695, 0, 0, 0.95),
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(45.933, 135.571, 0, 0, 0.95), // clean full OP
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(72.181, 135.819, 0, 0, 0.94),
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(55.838, 138.419, 0, 0, 0.94), // single-pair tail bleed
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(47.048, 135.695, 0, 0, 0.96)  // clean full OP
        };

        var consensus = ChromaprintSeasonAnalyzer.SelectConsensusMatch(matches, clusterToleranceSeconds: 15.0);
        Assert.NotNull(consensus);
        Assert.InRange(consensus!.Value.LhsStartSeconds, 45.9, 47.1);
        Assert.InRange(consensus.Value.LhsEndSeconds, 135.5, 136.0);
        Assert.True(consensus.Value.LhsEndSeconds - consensus.Value.LhsStartSeconds >= 88.5);
    }

    [Fact]
    public void SelectConsensusMatch_StrictMajorityModeDefendsAgainstDoubleOutlierBleed()
    {
        // Even if 2 pairs leak 6s of pre-OP silence and 3s of post-OP silence, a strict majority (6/8)
        // agreeing tightly on [125.0, 215.0] must keep boundaries anchored to the clean consensus.
        var matches = new[]
        {
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(119.0, 218.0, 0, 0, 0.91),
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(119.5, 217.5, 0, 0, 0.91),
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(125.0, 215.0, 0, 0, 0.94),
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(124.8, 214.9, 0, 0, 0.95),
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(125.1, 215.1, 0, 0, 0.93),
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(125.0, 215.0, 0, 0, 0.94),
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(124.9, 215.0, 0, 0, 0.94),
            new ChromaprintSeasonAnalyzer.SharedRegionMatch(125.2, 214.8, 0, 0, 0.93)
        };

        var consensus = ChromaprintSeasonAnalyzer.SelectConsensusMatch(matches);
        Assert.NotNull(consensus);
        Assert.InRange(consensus!.Value.LhsStartSeconds, 124.8, 125.2);
        Assert.InRange(consensus.Value.LhsEndSeconds, 214.8, 215.2);
    }

    [Fact]
    public void ShouldSnapCreditsToEof_OnlySnapsWhenMatchReachesFingerprintTail()
    {
        // Chromaprint FFT stops at ~1417.25s on a 1420.03s file: match reaching 1417.25s snaps to EOF
        Assert.True(ChromaprintSeasonAnalyzer.ShouldSnapCreditsToEof(
            fileDurationSeconds: 1420.03,
            matchedCreditsEndSeconds: 1417.25,
            fingerprintEndSeconds: 1417.25,
            eofSnapWindowSeconds: 4.0));

        // Match stopping at 1415.8s while fingerprint continued to 1417.25s means unique tail audio (short preview): do NOT swallow
        Assert.False(ChromaprintSeasonAnalyzer.ShouldSnapCreditsToEof(
            fileDurationSeconds: 1420.03,
            matchedCreditsEndSeconds: 1415.80,
            fingerprintEndSeconds: 1417.25,
            eofSnapWindowSeconds: 4.0));
    }

    [Fact]
    public void TrySplitSwallowedTailPreview_SplitsSilenceSeparatedShortPreviewCardAndIgnoresNormalEofEd()
    {
        // 1. Real-world pattern A (Zero-Believers Goddess): 90s ED + 2.35s silence + 4.49s preview card
        var goddessSilences = new[]
        {
            new SilenceIntervalInfo(1413.195, 1415.541, 2.346),
            new SilenceIntervalInfo(1419.412, 1420.032, 0.620)
        };
        var goddessSplit = ChromaprintSeasonAnalyzer.TrySplitSwallowedTailPreview(1325.387, 1420.032, goddessSilences);
        Assert.NotNull(goddessSplit);
        Assert.InRange(goddessSplit!.Value.SplitSeconds, 1414.8, 1415.3);
        Assert.InRange(goddessSplit.Value.PreviewDurationSeconds, 4.7, 5.2);

        // 2. Real-world pattern B (Tanmoshi S2): 90s ED + 1.51s silence + 4.35s preview card
        var tanmoshiSilences = new[]
        {
            new SilenceIntervalInfo(1414.161, 1415.673, 1.513),
            new SilenceIntervalInfo(1419.391, 1420.011, 0.620)
        };
        var tanmoshiSplit = ChromaprintSeasonAnalyzer.TrySplitSwallowedTailPreview(1325.398, 1420.023, tanmoshiSilences);
        Assert.NotNull(tanmoshiSplit);
        Assert.InRange(tanmoshiSplit!.Value.SplitSeconds, 1415.0, 1415.5);
        Assert.InRange(tanmoshiSplit.Value.PreviewDurationSeconds, 4.5, 5.0);

        // 3. Real-world pattern C (dialogue-overlaid ED start): ~3.5s or ~10s of ED intro masked by
        //    episode dialogue lowers combined Credits+Preview span to 85.7s–92.48s (< legacy 92.5s cap),
        //    while silence-separated ~6s next-episode title card still cleanly splits with >=75s ED before it.
        var dialogueOverlaidSilences = new[]
        {
            new SilenceIntervalInfo(1412.712, 1414.499, 1.787),
            new SilenceIntervalInfo(1419.884, 1419.989, 0.105)
        };
        var nearThresholdSplit = ChromaprintSeasonAnalyzer.TrySplitSwallowedTailPreview(1327.514, 1419.989, dialogueOverlaidSilences);
        Assert.NotNull(nearThresholdSplit);
        Assert.InRange(nearThresholdSplit!.Value.SplitSeconds, 1413.9, 1414.2);
        Assert.InRange(nearThresholdSplit.Value.PreviewDurationSeconds, 5.8, 6.1);

        var heavyOverlapSplit = ChromaprintSeasonAnalyzer.TrySplitSwallowedTailPreview(1334.326, 1419.989, dialogueOverlaidSilences);
        Assert.NotNull(heavyOverlapSplit);
        Assert.InRange(heavyOverlapSplit!.Value.SplitSeconds, 1413.9, 1414.2);
        Assert.InRange(heavyOverlapSplit.Value.PreviewDurationSeconds, 5.8, 6.1);

        // 4. Too-short ED (< 75s before split) must still NOT split even if total span >= 82s
        var shortEdBeforeSplitSilences = new[]
        {
            new SilenceIntervalInfo(1408.0, 1409.8, 1.8)
        };
        Assert.Null(ChromaprintSeasonAnalyzer.TrySplitSwallowedTailPreview(1336.0, 1420.0, shortEdBeforeSplitSilences));

        // 5. Normal 90s ED fading to EOF silence (no audio after silence) must NOT split
        var normalEdSilences = new[]
        {
            new SilenceIntervalInfo(1418.195, 1420.032, 1.837)
        };
        Assert.Null(ChromaprintSeasonAnalyzer.TrySplitSwallowedTailPreview(1330.117, 1420.032, normalEdSilences));
    }

    [Fact]
    public async Task SingleFileRebuild_CorroboratesTailPreviewAgainstLegacyUnsplitEofSiblingsWithoutMutatingSiblings()
    {
        var seriesId = Guid.NewGuid();
        var ep9Id = Guid.NewGuid();
        var ep10Id = Guid.NewGuid();
        var ep11Id = Guid.NewGuid();

        MediaFileItem MakeEp(Guid id, int epNum, long durationMs) => new()
        {
            MediaFileId = id,
            SeriesId = seriesId,
            MediaKind = MediaKind.Episode,
            SeasonNumber = 2,
            EpisodeNumber = epNum,
            Title = $"S02E{epNum:00}",
            StorageMountId = "mnt-1",
            RelativePath = $"sword/S02E{epNum:00}.mp4",
            CanonicalPath = $"/media/sword/S02E{epNum:00}.mp4",
            DurationMs = durationMs
        };

        var ep9 = MakeEp(ep9Id, 9, 1_420_075);
        var ep10 = MakeEp(ep10Id, 10, 1_419_989);
        var ep11 = MakeEp(ep11Id, 11, 1_420_075);

        // Build deterministic Chromaprint credits window (970s..1417.3s) sharing ED + recurring 6s preview sting from 1327.5s..EOF
        var hop = FFmpegMediaProbeService.ChromaprintSampleDuration;
        uint[] BuildCreditsFp(int seedOffset, double durSec)
        {
            var winStart = durSec - ChromaprintSeasonAnalyzer.MaximumCreditsWindowSeconds;
            var fpLen = (int)Math.Floor((durSec - 2.75 - winStart) / hop) + 1;
            var pts = new uint[fpLen];
            var sharedStartIdx = (int)Math.Round((1327.5 - winStart) / hop);
            for (var i = 0; i < fpLen; i++)
            {
                pts[i] = i >= sharedStartIdx
                    ? unchecked((uint)(0x1000_0001u + i * 2654435761u))
                    : unchecked((uint)(0x7000_0000u + (seedOffset * 10_000 + i) * 40503u));
            }
            return pts;
        }

        var probedSilenceIds = new List<Guid>();
        var analyzer = new ChromaprintSeasonAnalyzer(
            new FFmpegMediaProbeService(),
            fingerprintExtractorOverride: (file, windowKey, _, _, _) =>
            {
                if (windowKey == "intro") return Task.FromResult(Array.Empty<uint>());
                var seed = file.EpisodeNumber ?? 1;
                return Task.FromResult(BuildCreditsFp(seed, file.DurationMs / 1000.0));
            },
            tailSilenceProbeOverride: (file, _, _, _, _, _) =>
            {
                probedSilenceIds.Add(file.MediaFileId);
                IReadOnlyList<SilenceIntervalInfo> silences =
                [
                    new SilenceIntervalInfo(1412.795, 1414.582, 1.787),
                    new SilenceIntervalInfo(1419.884, file.DurationMs / 1000.0, 0.19)
                ];
                return Task.FromResult(silences);
            });

        // Legacy siblings (E09 & E10) still hold unsplit EOF Credits (no Preview) in DB
        var existingByFile = new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>
        {
            [ep9Id] =
            [
                new CanonicalSegment
                {
                    MediaFileId = ep9Id,
                    SeriesId = seriesId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1327.538,
                    EndSeconds = 1420.075,
                    DurationMs = ep9.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.LocalAnalysis, ProviderId = "analyzer.chromaprint", Confidence = 0.95 }
                }
            ],
            [ep10Id] =
            [
                new CanonicalSegment
                {
                    MediaFileId = ep10Id,
                    SeriesId = seriesId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = 1327.514,
                    EndSeconds = 1419.989,
                    DurationMs = ep10.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.LocalAnalysis, ProviderId = "analyzer.chromaprint", Confidence = 0.95 }
                }
            ]
        };

        var ctx = new AnalysisBatchContext(
            Series: new MediaSeries { SeriesId = seriesId, Title = "Sword", IsAnime = true, StorageMountId = "mnt-1", RootPath = "/media/sword" },
            SeasonNumber: 2,
            Files: [ep9, ep10, ep11],
            ExistingSegmentsByFile: existingByFile,
            Options: new Dictionary<string, string>(),
            TargetFileIds: new HashSet<Guid> { ep11Id });

        var candidates = await analyzer.AnalyzeBatchAsync(ctx);

        // Only target E11 gets emitted candidates; E09/E10 are NOT mutated
        Assert.All(candidates, c => Assert.Equal(ep11Id, c.MediaFileId));

        var credits = Assert.Single(candidates, c => c.Kind == SegmentKind.Credits);
        var preview = Assert.Single(candidates, c => c.Kind == SegmentKind.Preview);

        Assert.InRange(credits.EndSeconds, 1413.9, 1414.3);
        Assert.Equal(credits.EndSeconds, preview.StartSeconds, 3);
        Assert.Equal(1420.075, preview.EndSeconds, 3);
        Assert.Contains("tail-split:", credits.Provenance.UpstreamReference);

        // Verified E11 probed itself + nearest legacy EOF sibling (E10) and stopped once corroborated
        Assert.Contains(ep11Id, probedSilenceIds);
        Assert.Contains(ep10Id, probedSilenceIds);
        Assert.DoesNotContain(ep9Id, probedSilenceIds);
    }

    [Fact]
    public void ConfirmSeasonTailPreviews_RequiresMultiEpisodeCorroborationAcrossEofSeason()
    {
        var ep1 = Guid.NewGuid();
        var ep2 = Guid.NewGuid();
        var ep3 = Guid.NewGuid();

        // Single anomalous episode inside a 5-episode EOF season must NOT trigger a split
        var singleOnly = ChromaprintSeasonAnalyzer.ConfirmSeasonTailPreviews(
            new Dictionary<Guid, ChromaprintSeasonAnalyzer.TailPreviewSplitCandidate>
            {
                [ep1] = new(1415.04, 4.99, 2.35, 3.87)
            },
            eofCreditsEpisodeCount: 5);
        Assert.Empty(singleOnly);

        // Consistent ~5s tail preview across multiple episodes is corroborated and confirmed
        var corroborated = ChromaprintSeasonAnalyzer.ConfirmSeasonTailPreviews(
            new Dictionary<Guid, ChromaprintSeasonAnalyzer.TailPreviewSplitCandidate>
            {
                [ep1] = new(1415.04, 4.99, 2.35, 3.87),
                [ep2] = new(1415.08, 4.95, 2.34, 3.85),
                [ep3] = new(1408.00, 12.03, 1.10, 10.0) // unrelated outlier duration
            },
            eofCreditsEpisodeCount: 5);
        Assert.Equal(2, corroborated.Count);
        Assert.True(corroborated.ContainsKey(ep1));
        Assert.True(corroborated.ContainsKey(ep2));
        Assert.False(corroborated.ContainsKey(ep3));
    }

    [Fact]
    public void ShortPreview3To5Seconds_PassesArbiterAndDefersToSubtitleCue()
    {
        var file = new MediaFileItem
        {
            MediaFileId = Guid.NewGuid(),
            SeriesId = Guid.NewGuid(),
            MediaKind = MediaKind.Episode,
            Title = "S01E10",
            StorageMountId = "mnt-1",
            RelativePath = "goddess/S01E10.mp4",
            CanonicalPath = "/media/goddess/S01E10.mp4",
            DurationMs = 1_420_000
        };

        // 4.7s tail preview candidate must pass default Anime guardrail profile
        var tailPreview = new SegmentCandidate
        {
            MediaFileId = file.MediaFileId,
            Kind = SegmentKind.Preview,
            StartSeconds = 1415.3,
            EndSeconds = 1420.0,
            DurationMs = file.DurationMs,
            Provenance = new SegmentProvenance
            {
                OriginKind = SegmentOriginKind.LocalAnalysis,
                ProviderId = "analyzer.chromaprint_tail_preview",
                Confidence = 0.86
            }
        };

        var soloOutcome = TimeNotch.Core.Arbitration.ProvenanceArbiter.ArbitrateForFile(
            file, [], [tailPreview], new HashSet<SegmentKind>());
        var winner = Assert.Single(soloOutcome.WinningSegments);
        Assert.Equal(SegmentKind.Preview, winner.Kind);
        Assert.Equal(1415.3, winner.StartSeconds, 3);

        // When a subtitle cue preview also exists (e.g. 4.2s), subtitle cue outranks tail-preview heuristic
        var subCues = SubtitleCueAnalyzer.MatchCues(
            file.MediaFileId,
            file.DurationMs,
            [new SubtitleCueInfo(1415.8, 1419.5, "次回予告 第11話")]);
        var subPreview = Assert.Single(subCues);
        Assert.Equal(SegmentKind.Preview, subPreview.Kind);

        var combinedOutcome = TimeNotch.Core.Arbitration.ProvenanceArbiter.ArbitrateForFile(
            file, [], [tailPreview, subPreview], new HashSet<SegmentKind>());
        var combinedWinner = Assert.Single(combinedOutcome.WinningSegments);
        Assert.Equal("analyzer.subtitle_cjk", combinedWinner.Provenance.ProviderId);
    }
}
