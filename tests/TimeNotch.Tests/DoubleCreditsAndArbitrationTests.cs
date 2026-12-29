// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using TimeNotch.Contracts.Models;
using TimeNotch.Core.Arbitration;
using TimeNotch.Core.Orchestration;
using Xunit;

namespace TimeNotch.Tests;

public sealed class DoubleCreditsAndArbitrationTests
{
    private static MediaFileItem MakeFinaleFile(long durationMs = 1_439_940) => new()
    {
        MediaFileId = Guid.NewGuid(),
        SeriesId = Guid.NewGuid(),
        Title = "Iceblade S02E12",
        SeasonNumber = 2,
        EpisodeNumber = 12,
        StorageMountId = "mnt-1",
        RelativePath = "Iceblade/Season 2/S02E12.mp4",
        CanonicalPath = "/media/Iceblade/Season 2/S02E12.mp4",
        DurationMs = durationMs
    };

    private static SegmentCandidate MakeCandidate(
        Guid fileId,
        SegmentKind kind,
        double start,
        double end,
        SegmentOriginKind origin,
        string providerId,
        double confidence,
        long durationMs = 1_439_940) => new()
    {
        MediaFileId = fileId,
        Kind = kind,
        StartSeconds = start,
        EndSeconds = end,
        DurationMs = durationMs,
        Provenance = new SegmentProvenance
        {
            OriginKind = origin,
            ProviderId = providerId,
            Confidence = confidence
        }
    };

    [Fact]
    public void CrossTierMismatch_IcebladeS02E12_FlagsConflictedAndRefinesDoubleCreditsSplitFromFfmpegCut()
    {
        var file = MakeFinaleFile();
        var candidates = new[]
        {
            MakeCandidate(file.MediaFileId, SegmentKind.Credits, 1352.822, 1409.279, SegmentOriginKind.LocalAnalysis, "analyzer.chromaprint", 0.962),
            MakeCandidate(file.MediaFileId, SegmentKind.Credits, 1269.0, 1403.0, SegmentOriginKind.ThirdPartyPlatform, "community.theintrodb", 0.80),
            MakeCandidate(file.MediaFileId, SegmentKind.Credits, 1268.997, 1280.175, SegmentOriginKind.ExternalSeed, "seed.edl", 0.90)
        };

        // Real FFmpeg blackdetect + silencedetect output captured on S02E12 starting from windowStart=1284s
        const string ffmpegStderr = """
            [silencedetect @ 0x55d85ba95780] silence_start: 52.5185
            [blackdetect @ 0x55d85bb06480] black_start:51.5222 black_end:53.983 black_duration:2.46079
            [silencedetect @ 0x55d85ba95780] silence_end: 54.4668 | silence_duration: 1.94829
            """;

        var probedCut = TimeNotchEngine.ParseBestTransitionCutFromFfmpegStderr(
            ffmpegStderr,
            windowStartSeconds: 1284.0,
            preferredNearSeconds: 1352.822);

        Assert.NotNull(probedCut);
        Assert.Equal("black+silence", probedCut.Value.Evidence);
        Assert.InRange(probedCut.Value.TransitionStartSeconds, 1335.4, 1335.6);
        Assert.InRange(probedCut.Value.TransitionEndSeconds, 1337.9, 1338.1);

        var plan = ArbitrationAdvisoryBuilder.DetectDoubleCreditsPlan(candidates, file.DurationMs / 1000.0, probedCut);
        Assert.NotNull(plan);
        Assert.Equal(1269.0, plan.Part1StartSeconds);
        Assert.InRange(plan.Part1EndSeconds, 1335.4, 1335.6);
        Assert.InRange(plan.Part2StartSeconds, 1337.9, 1338.1);
        Assert.Equal(1403.0, plan.Part2EndSeconds); // prefers TheIntroDB visual end over Chromaprint epilogue bleed
        Assert.Equal(1269.0, plan.FullStartSeconds);
        Assert.Equal(1403.0, plan.FullEndSeconds);

        // PromptManual keeps standard winner (Chromaprint) but flags Conflicted and preserves split tag
        var outcome = ProvenanceArbiter.ArbitrateForFile(
            file,
            [],
            candidates,
            new HashSet<SegmentKind>(),
            doubleCreditsStrategy: DoubleCreditsSkipStrategy.PromptManual,
            doubleCreditsPlan: plan);

        var winner = Assert.Single(outcome.WinningSegments);
        Assert.Equal(SegmentVerificationState.Conflicted, winner.Provenance.VerificationState);
        Assert.Contains("double-ed-split=", winner.Provenance.UpstreamReference ?? string.Empty);

        // BuildForFile reconstructs the exact FFmpeg-refined split from UpstreamReference without re-running FFmpeg
        var advisories = ArbitrationAdvisoryBuilder.BuildForFile(file, outcome.WinningSegments, candidates);
        var creditsAdv = Assert.Single(advisories);
        Assert.Equal(SegmentKind.Credits, creditsAdv.Kind);
        Assert.True(creditsAdv.NeedsManualArbitration);
        Assert.True(creditsAdv.HasCrossSourceMismatch);
        Assert.NotNull(creditsAdv.DoubleCreditsPlan);
        Assert.Equal("black+silence", creditsAdv.DoubleCreditsPlan.SplitEvidence);
        Assert.InRange(creditsAdv.DoubleCreditsPlan.Part1EndSeconds, 1335.4, 1335.6);
        Assert.InRange(creditsAdv.DoubleCreditsPlan.Part2StartSeconds, 1337.9, 1338.1);
        Assert.Contains(creditsAdv.CredibleSources, s => s.ProviderId == "analyzer.chromaprint" && s.IsCurrentWinner);
        Assert.Contains(creditsAdv.CredibleSources, s => s.ProviderId == "community.theintrodb" && !s.IsCurrentWinner);
        Assert.Contains("83.8s", creditsAdv.ReasonSummary ?? string.Empty);
        // Noisy 11s .edl fragment is filtered when stronger sources exist
        Assert.DoesNotContain(creditsAdv.CredibleSources, s => s.ProviderId == "seed.edl");
    }

    [Theory]
    [InlineData(DoubleCreditsSkipStrategy.SkipBoth, 1269.0, 1403.0, "arbiter.double_credits.both")]
    [InlineData(DoubleCreditsSkipStrategy.SkipFirstOnly, 1269.0, 1335.522, "arbiter.double_credits.part1")]
    [InlineData(DoubleCreditsSkipStrategy.SkipSecondOnly, 1337.983, 1403.0, "arbiter.double_credits.part2")]
    public void DoubleCreditsSkipStrategy_AppliesConfiguredStrategyWhileFlaggingConflictedForReview(
        DoubleCreditsSkipStrategy strategy,
        double expectedStart,
        double expectedEnd,
        string expectedProviderId)
    {
        var file = MakeFinaleFile();
        var candidates = new[]
        {
            MakeCandidate(file.MediaFileId, SegmentKind.Credits, 1352.822, 1409.279, SegmentOriginKind.LocalAnalysis, "analyzer.chromaprint", 0.962),
            MakeCandidate(file.MediaFileId, SegmentKind.Credits, 1269.0, 1403.0, SegmentOriginKind.ThirdPartyPlatform, "community.theintrodb", 0.80)
        };
        var plan = ArbitrationAdvisoryBuilder.DetectDoubleCreditsPlan(
            candidates,
            file.DurationMs / 1000.0,
            (1335.522, 1337.983, "black+silence"));
        Assert.NotNull(plan);

        var outcome = ProvenanceArbiter.ArbitrateForFile(
            file,
            [],
            candidates,
            new HashSet<SegmentKind>(),
            doubleCreditsStrategy: strategy,
            doubleCreditsPlan: plan);

        var winner = Assert.Single(outcome.WinningSegments);
        Assert.Equal(expectedStart, winner.StartSeconds);
        Assert.Equal(expectedEnd, winner.EndSeconds);
        Assert.Equal(expectedProviderId, winner.Provenance.ProviderId);
        Assert.Equal(SegmentVerificationState.Conflicted, winner.Provenance.VerificationState);
    }

    [Fact]
    public void AdjacentDoubleCreditsCandidates_DetectPatternBAndManualLockClearsArbitrationPrompt()
    {
        var file = MakeFinaleFile();
        var candidates = new[]
        {
            MakeCandidate(file.MediaFileId, SegmentKind.Credits, 1269.0, 1336.0, SegmentOriginKind.LocalAnalysis, "analyzer.keyframe", 0.86),
            MakeCandidate(file.MediaFileId, SegmentKind.Credits, 1338.0, 1403.0, SegmentOriginKind.LocalAnalysis, "analyzer.chromaprint", 0.95)
        };

        var plan = ArbitrationAdvisoryBuilder.DetectDoubleCreditsPlan(candidates, file.DurationMs / 1000.0);
        Assert.NotNull(plan);
        Assert.Equal("candidate:adjacent", plan.SplitEvidence);
        Assert.Equal(1269.0, plan.Part1StartSeconds);
        Assert.Equal(1336.0, plan.Part1EndSeconds);
        Assert.Equal(1338.0, plan.Part2StartSeconds);
        Assert.Equal(1403.0, plan.Part2EndSeconds);
        Assert.Equal(1269.0, plan.FullStartSeconds);
        Assert.Equal(1403.0, plan.FullEndSeconds);

        // Once the user manually adopts a plan and locks it, NeedsManualArbitration becomes false
        var manualLocked = new CanonicalSegment
        {
            MediaFileId = file.MediaFileId,
            SeriesId = file.SeriesId,
            Kind = SegmentKind.Credits,
            StartSeconds = 1338.0,
            EndSeconds = 1403.0,
            DurationMs = file.DurationMs,
            Provenance = new SegmentProvenance
            {
                OriginKind = SegmentOriginKind.ManualUser,
                ProviderId = "user.workbench",
                Confidence = 1.0,
                VerificationState = SegmentVerificationState.UserVerified
            }
        };

        var advisories = ArbitrationAdvisoryBuilder.BuildForFile(file, [manualLocked], candidates);
        var creditsAdv = Assert.Single(advisories);
        Assert.False(creditsAdv.NeedsManualArbitration);
        Assert.NotNull(creditsAdv.DoubleCreditsPlan); // Still available if user wants to switch strategy later
    }

    [Fact]
    public void MinorCrossTierJitterOrDriftedEdlSeed_DoesNotTriggerFalseCrossTierConflict()
    {
        var file = MakeFinaleFile();
        var candidates = new[]
        {
            MakeCandidate(file.MediaFileId, SegmentKind.Intro, 90.0, 180.0, SegmentOriginKind.LocalAnalysis, "analyzer.chromaprint", 0.95),
            MakeCandidate(file.MediaFileId, SegmentKind.Intro, 95.0, 184.0, SegmentOriginKind.ThirdPartyPlatform, "community.theintrodb", 0.85), // 5s jitter < 12s
            MakeCandidate(file.MediaFileId, SegmentKind.Intro, 70.0, 160.0, SegmentOriginKind.ExternalSeed, "seed.edl", 0.90) // legacy drifted .edl
        };

        var outcome = ProvenanceArbiter.ArbitrateForFile(file, [], candidates, new HashSet<SegmentKind>());
        var winner = Assert.Single(outcome.WinningSegments);
        Assert.NotEqual(SegmentVerificationState.Conflicted, winner.Provenance.VerificationState);
    }

    [Fact]
    public void ExtendedAudioLeadInVsCommunityVisualCredits_FlagsConflictWithoutFakeDoubleEdPlan()
    {
        // Real-world finale pattern: extended OP-as-ED song fades in over the closing scene + title logo (1214s),
        // while the visual black-background staff roll starts at 1239.3s and ends at 1332.8s.
        // Should prompt manual arbitration between local audio & community visual timestamps, NOT fabricate a Double-ED plan.
        var file = MakeFinaleFile();
        var chromaprintCand = new SegmentCandidate
        {
            MediaFileId = file.MediaFileId,
            Kind = SegmentKind.Credits,
            StartSeconds = 1214.0,
            EndSeconds = 1335.5,
            DurationMs = file.DurationMs,
            Provenance = new SegmentProvenance
            {
                OriginKind = SegmentOriginKind.LocalAnalysis,
                ProviderId = "analyzer.chromaprint",
                Confidence = 0.92,
                UpstreamReference = "extended-stitch|snap:end=black(+2.90s)|raw=1214.00-1332.60"
            }
        };
        var introDbCand = MakeCandidate(file.MediaFileId, SegmentKind.Credits, 1239.3, 1332.8, SegmentOriginKind.ThirdPartyPlatform, "community.introdb", 0.88);
        var theIntroDbCand = MakeCandidate(file.MediaFileId, SegmentKind.Credits, 1239.9, 1333.8, SegmentOriginKind.ThirdPartyPlatform, "community.theintrodb", 0.80);

        var candidates = new[] { chromaprintCand, introDbCand, theIntroDbCand };
        var outcome = ProvenanceArbiter.ArbitrateForFile(file, [], candidates, new HashSet<SegmentKind>());
        var winner = Assert.Single(outcome.WinningSegments);
        Assert.Equal(SegmentVerificationState.Conflicted, winner.Provenance.VerificationState);

        var advisories = ArbitrationAdvisoryBuilder.BuildForFile(file, outcome.WinningSegments, candidates);
        var creditsAdv = Assert.Single(advisories);
        Assert.True(creditsAdv.NeedsManualArbitration);
        Assert.True(creditsAdv.HasCrossSourceMismatch);
        Assert.Null(creditsAdv.DoubleCreditsPlan);
        Assert.Equal(3, creditsAdv.CredibleSources.Count);
        Assert.Contains("起点相差 25.3s", creditsAdv.ReasonSummary ?? "");
    }
}
