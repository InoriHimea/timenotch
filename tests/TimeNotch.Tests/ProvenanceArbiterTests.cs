// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using TimeNotch.Contracts.Models;
using TimeNotch.Core.Arbitration;
using Xunit;

namespace TimeNotch.Tests;

public sealed class ProvenanceArbiterTests
{
    private static MediaFileItem MakeFile(long durationMs = 1_440_000) => new()
    {
        MediaFileId = Guid.NewGuid(),
        SeriesId = Guid.NewGuid(),
        Title = "Episode 01",
        SeasonNumber = 1,
        EpisodeNumber = 1,
        StorageMountId = "mnt-1",
        RelativePath = "Show/Season 01/S01E01.mkv",
        CanonicalPath = "/media/Show/Season 01/S01E01.mkv",
        DurationMs = durationMs
    };

    private static SegmentCandidate MakeCandidate(
        Guid fileId,
        SegmentKind kind,
        double start,
        double end,
        SegmentOriginKind origin,
        string providerId,
        double confidence = 0.9,
        long durationMs = 1_440_000) => new()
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
    public void Arbitrate_RespectsFiveTierProvenanceHierarchy()
    {
        var file = MakeFile();
        var candidates = new[]
        {
            MakeCandidate(file.MediaFileId, SegmentKind.Intro, 95, 185, SegmentOriginKind.ThirdPartyPlatform, "community.aniskip", 0.99),
            MakeCandidate(file.MediaFileId, SegmentKind.Intro, 92, 182, SegmentOriginKind.LocalAnalysis, "analyzer.chromaprint", 0.95),
            MakeCandidate(file.MediaFileId, SegmentKind.Intro, 90, 180, SegmentOriginKind.ExternalSeed, "seed.edl", 0.90),
            MakeCandidate(file.MediaFileId, SegmentKind.Intro, 88, 178, SegmentOriginKind.CentralRegistry, "registry.github", 0.85)
        };

        var outcome = ProvenanceArbiter.ArbitrateForFile(file, [], candidates, new HashSet<SegmentKind>());

        var winner = Assert.Single(outcome.WinningSegments);
        Assert.Equal(SegmentOriginKind.CentralRegistry, winner.Provenance.OriginKind);
        Assert.Equal(88, winner.StartSeconds);
        Assert.Equal(178, winner.EndSeconds);
    }

    [Fact]
    public void Arbitrate_ProtectsManualUserSegmentAgainstAutomatedCandidates()
    {
        var file = MakeFile();
        var manual = new CanonicalSegment
        {
            MediaFileId = file.MediaFileId,
            SeriesId = file.SeriesId,
            Kind = SegmentKind.Intro,
            StartSeconds = 12.5,
            EndSeconds = 102.5,
            DurationMs = file.DurationMs,
            Provenance = new SegmentProvenance
            {
                OriginKind = SegmentOriginKind.ManualUser,
                ProviderId = "user.workbench",
                Confidence = 1.0,
                VerificationState = SegmentVerificationState.UserVerified
            }
        };

        var autoCandidates = new[]
        {
            MakeCandidate(file.MediaFileId, SegmentKind.Intro, 20, 110, SegmentOriginKind.CentralRegistry, "registry.github", 0.99),
            MakeCandidate(file.MediaFileId, SegmentKind.Intro, 25, 115, SegmentOriginKind.LocalAnalysis, "analyzer.chapter", 1.0)
        };

        var outcome = ProvenanceArbiter.ArbitrateForFile(file, [manual], autoCandidates, new HashSet<SegmentKind>());

        Assert.Contains(SegmentKind.Intro, outcome.ProtectedByManualLock);
        var winner = Assert.Single(outcome.WinningSegments);
        Assert.Equal(12.5, winner.StartSeconds);
        Assert.Equal(102.5, winner.EndSeconds);
        Assert.Equal(SegmentOriginKind.ManualUser, winner.Provenance.OriginKind);
    }

    [Fact]
    public void Arbitrate_TombstoneBlocksAutomatedCreationButAllowsManualOverride()
    {
        var file = MakeFile();
        var tombstones = new HashSet<SegmentKind> { SegmentKind.Credits };

        var autoOnly = new[]
        {
            MakeCandidate(file.MediaFileId, SegmentKind.Credits, 1300, 1390, SegmentOriginKind.LocalAnalysis, "analyzer.keyframe", 0.95)
        };

        var blocked = ProvenanceArbiter.ArbitrateForFile(file, [], autoOnly, tombstones);
        Assert.Empty(blocked.WinningSegments);
        Assert.Contains(SegmentKind.Credits, blocked.BlockedByTombstone);

        var withManual = new[]
        {
            autoOnly[0],
            MakeCandidate(file.MediaFileId, SegmentKind.Credits, 1310, 1400, SegmentOriginKind.ManualUser, "user.workbench", 1.0)
        };

        var allowed = ProvenanceArbiter.ArbitrateForFile(file, [], withManual, tombstones);
        Assert.Empty(allowed.BlockedByTombstone);
        var winner = Assert.Single(allowed.WinningSegments);
        Assert.Equal(SegmentOriginKind.ManualUser, winner.Provenance.OriginKind);
        Assert.Equal(SegmentVerificationState.UserVerified, winner.Provenance.VerificationState);
    }

    [Fact]
    public void Arbitrate_RejectsDurationMismatchOutsideTolerance()
    {
        var bdFile = MakeFile(durationMs: 1_470_000); // BD cut is 30s longer than TV cut
        var tvCandidate = MakeCandidate(
            bdFile.MediaFileId,
            SegmentKind.Intro,
            60,
            150,
            SegmentOriginKind.CentralRegistry,
            "registry.github",
            0.95,
            durationMs: 1_440_000);

        var outcome = ProvenanceArbiter.ArbitrateForFile(bdFile, [], [tvCandidate], new HashSet<SegmentKind>(), durationToleranceMs: 1500);
        Assert.Empty(outcome.WinningSegments);
    }

    [Fact]
    public void Arbitrate_MarksAutoConfirmedOnPeerAgreementAndConflictedOnDivergence()
    {
        var file = MakeFile();

        var agreeing = new[]
        {
            MakeCandidate(file.MediaFileId, SegmentKind.Intro, 90.0, 180.0, SegmentOriginKind.LocalAnalysis, "analyzer.chapter", 0.95),
            MakeCandidate(file.MediaFileId, SegmentKind.Intro, 90.8, 179.4, SegmentOriginKind.LocalAnalysis, "analyzer.chromaprint", 0.92)
        };

        var confirmed = ProvenanceArbiter.ArbitrateForFile(file, [], agreeing, new HashSet<SegmentKind>());
        Assert.Equal(SegmentVerificationState.AutoConfirmed, Assert.Single(confirmed.WinningSegments).Provenance.VerificationState);

        var conflicting = new[]
        {
            MakeCandidate(file.MediaFileId, SegmentKind.Intro, 90.0, 180.0, SegmentOriginKind.LocalAnalysis, "analyzer.chapter", 0.95),
            MakeCandidate(file.MediaFileId, SegmentKind.Intro, 120.0, 210.0, SegmentOriginKind.LocalAnalysis, "analyzer.chromaprint", 0.88)
        };

        var conflictOutcome = ProvenanceArbiter.ArbitrateForFile(file, [], conflicting, new HashSet<SegmentKind>());
        Assert.Equal(SegmentVerificationState.Conflicted, Assert.Single(conflictOutcome.WinningSegments).Provenance.VerificationState);
    }

    [Fact]
    public void Arbitrate_RejectsOversizedCommercialAndMisplacedRecapOrPreview_WhilePreservingValidAndManual()
    {
        var file = MakeFile(durationMs: 1_440_000);

        var bogusAd = MakeCandidate(file.MediaFileId, SegmentKind.Commercial, 600, 1200, SegmentOriginKind.ExternalSeed, "seed.edl", 0.90);
        var validAd = MakeCandidate(file.MediaFileId, SegmentKind.Commercial, 664, 714, SegmentOriginKind.ExternalSeed, "seed.edl", 0.90);
        var lateRecap = MakeCandidate(file.MediaFileId, SegmentKind.Recap, 900, 960, SegmentOriginKind.ExternalSeed, "seed.edl", 0.90);
        var earlyPreview = MakeCandidate(file.MediaFileId, SegmentKind.Preview, 100, 140, SegmentOriginKind.LocalAnalysis, "analyzer.subtitle_cjk", 0.85);

        var outcome = ProvenanceArbiter.ArbitrateForFile(
            file,
            [],
            [bogusAd, lateRecap, earlyPreview],
            new HashSet<SegmentKind>());
        Assert.Empty(outcome.WinningSegments);

        var validOutcome = ProvenanceArbiter.ArbitrateForFile(file, [], [validAd], new HashSet<SegmentKind>());
        var adWinner = Assert.Single(validOutcome.WinningSegments);
        Assert.Equal(SegmentKind.Commercial, adWinner.Kind);
        Assert.Equal(664, adWinner.StartSeconds);

        // Manual user segments are always preserved unconditionally
        var manualLongAd = MakeCandidate(file.MediaFileId, SegmentKind.Commercial, 600, 1200, SegmentOriginKind.ManualUser, "user.workbench", 1.0);
        var manualOutcome = ProvenanceArbiter.ArbitrateForFile(file, [], [manualLongAd], new HashSet<SegmentKind>());
        Assert.Single(manualOutcome.WinningSegments);
    }
}
