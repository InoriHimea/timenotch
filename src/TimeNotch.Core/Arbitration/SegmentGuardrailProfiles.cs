// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using TimeNotch.Contracts.Models;

namespace TimeNotch.Core.Arbitration;

/// <summary>
/// High-level content profile governing domain sanity guardrails. Separating Anime, live-action TV Series,
/// and Movies keeps thresholds explicit, auditable, and benchmark-comparable instead of scattering magic numbers.
/// </summary>
public enum MediaContentProfile
{
    Anime = 0,
    Series = 1,
    Movie = 2
}

/// <summary>
/// Centralized guardrail thresholds for <see cref="ProvenanceArbiter"/>.
/// Every change to these values should be evaluated with <see cref="TimeNotch.Core.Benchmark.AccuracyBenchmarkRunner.CompareProfiles"/>
/// against the golden regression suite.
/// </summary>
public sealed record SegmentGuardrailProfile
{
    public MediaContentProfile Profile { get; init; } = MediaContentProfile.Anime;

    /// <summary>Minimum file duration (seconds) before positional/span domain guardrails engage.</summary>
    public double MinFileDurationForGuardrailsSec { get; init; } = 300.0;

    // --- Intro guardrails ---
    public double IntroMaxStartRatio { get; init; } = 0.50;
    public double IntroMaxEndRatio { get; init; } = 0.58;
    public double IntroExternalSeedMinSpanSec { get; init; } = 25.0;
    public double IntroExternalSeedMaxSpanSec { get; init; } = 150.0;
    public double IntroThirdPartyMinSpanSec { get; init; } = 20.0;
    public double IntroThirdPartyMaxSpanSec { get; init; } = 135.0;
    public double IntroThirdPartyNonZeroMinSpanSec { get; init; } = 35.0;
    /// <summary>
    /// Uncorroborated third-party Intro starting at &lt;= <see cref="IntroZeroStartThresholdSec"/> and shorter
    /// than <see cref="IntroZeroStartReclassifyRecapMaxSpanSec"/> is reclassified to Recap (0 disables reclassification).
    /// </summary>
    public double IntroZeroStartThresholdSec { get; init; } = 2.0;
    public double IntroZeroStartReclassifyRecapMaxSpanSec { get; init; } = 65.0;

    // --- Credits guardrails ---
    public double CreditsMinStartRatio { get; init; } = 0.55;
    public double CreditsExternalSeedMinSpanSec { get; init; } = 25.0;
    public double CreditsExternalSeedMaxSpanSec { get; init; } = 180.0;
    public double CreditsThirdPartyMinSpanSec { get; init; } = 15.0;
    public double CreditsThirdPartyMaxSpanSec { get; init; } = 240.0;
    public double CreditsHeuristicMinSpanSec { get; init; } = 20.0;
    public double CreditsHeuristicMaxSpanSec { get; init; } = 180.0;
    public double CreditsHeuristicMaxDurationRatio { get; init; } = 0.16;

    // --- Commercial / Recap / Preview guardrails ---
    public double CommercialMinSpanSec { get; init; } = 3.0;
    public double CommercialMaxSpanSec { get; init; } = 300.0;
    public double CommercialMaxDurationRatio { get; init; } = 0.25;

    public double RecapMinSpanSec { get; init; } = 5.0;
    public double RecapMaxSpanSec { get; init; } = 300.0;
    public double RecapMaxDurationRatio { get; init; } = 0.35;
    public double RecapMaxStartRatio { get; init; } = 0.45;

    public double PreviewMinSpanSec { get; init; } = 3.0;
    public double PreviewMaxSpanSec { get; init; } = 180.0;
    public double PreviewMaxDurationRatio { get; init; } = 0.25;
    public double PreviewMinStartRatio { get; init; } = 0.55;

    // --- Season consensus & cross-kind overlap ---
    public int SeasonConsensusMinStrongEpisodes { get; init; } = 3;
    public double SeasonConsensusMinSpanSec { get; init; } = 30.0;
    public double SeasonConsensusMinSpanRatio { get; init; } = 0.55;
    public double SeasonConsensusMaxSpanRatio { get; init; } = 1.45;
    public double AgreementToleranceSec { get; init; } = 1.5;
    public double ConflictThresholdSec { get; init; } = 4.0;
    public double CrossTierConflictThresholdSec { get; init; } = 12.0;
    public double CommunityAgreementToleranceSec { get; init; } = 3.0;
    public double CommercialOverlapDropRatio { get; init; } = 0.50;
    public double ThirdPartyOverlapDropRatio { get; init; } = 0.60;

    /// <summary>Default profile tuned for ~24-minute TV anime episodes (standard ~90s OP / ~90s ED).</summary>
    public static SegmentGuardrailProfile Anime { get; } = new()
    {
        Profile = MediaContentProfile.Anime
    };

    /// <summary>
    /// Profile for longer live-action / prestige TV series (~40–70 min episodes), allowing wider cold-open
    /// intro placement and longer recaps while still guarding against mid-plot false positives.
    /// </summary>
    public static SegmentGuardrailProfile Series { get; } = new()
    {
        Profile = MediaContentProfile.Series,
        IntroExternalSeedMinSpanSec = 15.0,
        IntroExternalSeedMaxSpanSec = 180.0,
        IntroThirdPartyMinSpanSec = 15.0,
        IntroThirdPartyMaxSpanSec = 180.0,
        IntroThirdPartyNonZeroMinSpanSec = 20.0,
        // Live-action TV shows often have short 25-50s title cards right at 00:00; only reclassify very short <35s entries.
        IntroZeroStartReclassifyRecapMaxSpanSec = 35.0,
        CreditsExternalSeedMaxSpanSec = 240.0,
        CreditsThirdPartyMaxSpanSec = 300.0,
        CreditsHeuristicMaxSpanSec = 240.0,
        CreditsHeuristicMaxDurationRatio = 0.16,
        RecapMaxSpanSec = 360.0
    };

    /// <summary>
    /// Profile for feature-length movies &amp; theatrical anime films, allowing long rolling credits (up to 10 min / 22%).
    /// </summary>
    public static SegmentGuardrailProfile Movie { get; } = new()
    {
        Profile = MediaContentProfile.Movie,
        IntroExternalSeedMaxSpanSec = 240.0,
        IntroThirdPartyMaxSpanSec = 240.0,
        IntroZeroStartReclassifyRecapMaxSpanSec = 0.0, // Movies do not have episode recaps at 00:00
        CreditsExternalSeedMaxSpanSec = 600.0,
        CreditsThirdPartyMaxSpanSec = 600.0,
        CreditsHeuristicMaxSpanSec = 600.0,
        CreditsHeuristicMaxDurationRatio = 0.22,
        PreviewMaxSpanSec = 240.0
    };

    /// <summary>
    /// Resolves the guardrail profile for a media item. Episodes longer than 36 minutes default to
    /// <see cref="Series"/>; shorter episodes default to <see cref="Anime"/>; movies use <see cref="Movie"/>.
    /// </summary>
    public static SegmentGuardrailProfile Resolve(MediaKind mediaKind, double fileDurationSeconds)
    {
        if (mediaKind == MediaKind.Movie)
        {
            return Movie;
        }

        // Standard anime episodes are ~20-30 min (up to ~35 min for specials); live-action TV dramas are typically >= 38 min.
        if (fileDurationSeconds >= 2200.0)
        {
            return Series;
        }

        return Anime;
    }

    public static SegmentGuardrailProfile For(MediaContentProfile profile) => profile switch
    {
        MediaContentProfile.Movie => Movie,
        MediaContentProfile.Series => Series,
        _ => Anime
    };
}
