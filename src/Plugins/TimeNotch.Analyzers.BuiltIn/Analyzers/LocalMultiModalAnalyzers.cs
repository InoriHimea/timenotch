// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: 2022-2023 ConfusedPolarBear (intro-skipper GPL-3.0, combined under GPLv3 Sec. 13)
// SPDX-FileCopyrightText: 2024-2026 rlauuzo, AbandonedCart, Kilian von Pflugk, mani (intro-skipper GPL-3.0, combined under GPLv3 Sec. 13)
// SPDX-FileCopyrightText: 2025-2026 InoriHimea

using System.Numerics;
using System.Text.RegularExpressions;
using TimeNotch.Analyzers.BuiltIn.FFmpeg;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;

namespace TimeNotch.Analyzers.BuiltIn.Analyzers;

// ============================================================================
// 1. Embedded Chapter Analyzer (Ported from ChapterAnalyzer + SponsorBlock)
// ============================================================================

public sealed partial class EmbeddedChapterAnalyzer(
    FFmpegMediaProbeService ffmpeg,
    IDataStoreProvider? dataStore = null) : ISegmentAnalyzer
{
    public const string Version = "1.0.0";

    public string PluginId => "analyzer.chapter";
    public int ExecutionOrder => 10;
    public IReadOnlyList<SegmentKind> SupportedKinds { get; } =
    [
        SegmentKind.Intro,
        SegmentKind.Credits,
        SegmentKind.Recap,
        SegmentKind.Preview,
        SegmentKind.Commercial
    ];

    public async Task<IReadOnlyList<SegmentCandidate>> AnalyzeBatchAsync(
        AnalysisBatchContext context,
        CancellationToken ct = default)
    {
        var results = new List<SegmentCandidate>();

        foreach (var file in context.Files)
        {
            ct.ThrowIfCancellationRequested();
            var probe = await ffmpeg.ProbeDurationAndChaptersAsync(file.CanonicalPath, ct);
            if (probe is null)
            {
                continue;
            }

            if (probe.DurationMs > 0 &&
                (file.DurationMs <= 0 || Math.Abs(probe.DurationMs - file.DurationMs) > 2000) &&
                dataStore is not null)
            {
                await dataStore.MediaCatalog.UpsertMediaFileAsync(file with { DurationMs = probe.DurationMs }, ct);
            }

            var effDurationMs = probe.DurationMs > 0 ? probe.DurationMs : file.DurationMs;
            if (probe.Chapters.Count == 0)
            {
                continue;
            }

            results.AddRange(MatchChapters(file.MediaFileId, effDurationMs, probe.Chapters));
        }

        return results;
    }

    public static IReadOnlyList<SegmentCandidate> MatchChapters(
        Guid mediaFileId,
        long durationMs,
        IReadOnlyList<EmbeddedChapterInfo> chapters)
    {
        var candidates = new List<SegmentCandidate>();
        var matchedSingleKinds = new HashSet<SegmentKind>();

        // Scan forward for Intro, Recap, Commercial
        for (var i = 0; i < chapters.Count; i++)
        {
            var ch = chapters[i];
            var kind = ClassifyChapterTitle(ch.Title);
            if (kind is null or SegmentKind.Credits or SegmentKind.Preview)
            {
                continue;
            }

            if (kind != SegmentKind.Commercial && matchedSingleKinds.Contains(kind.Value))
            {
                continue;
            }

            var len = ch.EndSeconds - ch.StartSeconds;
            if (!IsReasonableDuration(kind.Value, len))
            {
                continue;
            }

            matchedSingleKinds.Add(kind.Value);
            candidates.Add(CreateChapterCandidate(mediaFileId, durationMs, kind.Value, ch));
        }

        // Scan reversed for Credits & Preview (matching intro-skipper's ChapterAnalyzer)
        for (var i = chapters.Count - 1; i >= 0; i--)
        {
            var ch = chapters[i];
            var kind = ClassifyChapterTitle(ch.Title);
            if (kind is not (SegmentKind.Credits or SegmentKind.Preview))
            {
                continue;
            }

            if (matchedSingleKinds.Contains(kind.Value))
            {
                continue;
            }

            var len = ch.EndSeconds - ch.StartSeconds;
            if (!IsReasonableDuration(kind.Value, len))
            {
                continue;
            }

            matchedSingleKinds.Add(kind.Value);
            candidates.Add(CreateChapterCandidate(mediaFileId, durationMs, kind.Value, ch));
        }

        return candidates;
    }

    public static SegmentKind? ClassifyChapterTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var trimmed = title.Trim();
        if (trimmed.StartsWith("[SponsorBlock]:", StringComparison.OrdinalIgnoreCase))
        {
            var sb = trimmed["[SponsorBlock]:".Length..].Trim().ToLowerInvariant();
            return sb switch
            {
                "intro" => SegmentKind.Intro,
                "outro" or "endcards/credits" => SegmentKind.Credits,
                "preview" => SegmentKind.Preview,
                "recap" => SegmentKind.Recap,
                _ => SegmentKind.Commercial
            };
        }

        if (IntroChapterRegex().IsMatch(trimmed)) return SegmentKind.Intro;
        if (CreditsChapterRegex().IsMatch(trimmed)) return SegmentKind.Credits;
        if (PreviewChapterRegex().IsMatch(trimmed)) return SegmentKind.Preview;
        if (RecapChapterRegex().IsMatch(trimmed)) return SegmentKind.Recap;
        if (CommercialChapterRegex().IsMatch(trimmed)) return SegmentKind.Commercial;
        return null;
    }

    private static bool IsReasonableDuration(SegmentKind kind, double len) => kind switch
    {
        SegmentKind.Intro => len is >= 10 and <= 240,
        SegmentKind.Credits => len is >= 10 and <= 900,
        SegmentKind.Recap => len is >= 5 and <= 240,
        SegmentKind.Preview => len is >= 3 and <= 120,
        SegmentKind.Commercial => len is >= 3 and <= 300,
        _ => false
    };

    private static SegmentCandidate CreateChapterCandidate(
        Guid mediaFileId,
        long durationMs,
        SegmentKind kind,
        EmbeddedChapterInfo ch) => new()
    {
        MediaFileId = mediaFileId,
        Kind = kind,
        StartSeconds = ch.StartSeconds,
        EndSeconds = ch.EndSeconds,
        DurationMs = durationMs,
        Provenance = new SegmentProvenance
        {
            OriginKind = SegmentOriginKind.LocalAnalysis,
            ProviderId = "analyzer.chapter",
            Confidence = 0.98,
            AnalyzerVersion = Version,
            UpstreamReference = ch.Title
        }
    };

    [GeneratedRegex(@"(^[\s0-9.\u266A-]*|/\s*)((Intro|Introduction)(\s+Start)?:?$|(OP[0-9]*|Opening|Abertura|\u30AA\u30FC\u30D7\u30CB\u30F3\u30B0|片頭|片头|(Main\s+)?Titles?)(\s+(Theme|Song|Music|Credits|Titles?|Sequences?|Start))?(?![\s:]+End)\s*($|[-\u2013\u2014/:(]))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex IntroChapterRegex();

    [GeneratedRegex(@"(^[0-9.\s\u266A]*|[+,;:]\s*)((The\s+)?Credits?|(Mixed\s+)?(ED[0-9]*(v[0-9]+)?|Ending)|Outro|Closing|Cast\s+List|Abspann|Encerramento|\u30A8\u30F3\u30C7\u30A3\u30F3\u30B0|片尾)(\s+(Theme|Song|Music|Start))?(?![\s:]+End)\s*($|:|[-\u2013\u2014]\s)|(^|[^a-z])(End|Ending|Closing|Early|Final)\s+(Credits?|Titles?)(?![a-z])(?![\s:]+End)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex CreditsChapterRegex();

    [GeneratedRegex(@"(^|\s)(Preview|PV|Sneak\s?Peek|Coming\s?(Up|Soon)|Next\s+(time|on|episode)|次回予告|下集预告|下集預告|Extra|Teaser|Trailer)(?![\s:]+End)(\s|:|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex PreviewChapterRegex();

    [GeneratedRegex(@"(^|[-\u2013\u2014|:.()\[\]])\s*(Recap(?![a-z])(?![\s:]+End)|前情提要|前回|あらすじ|(Last(\s+(time|week|episode|season))?|Catch[ -]?up),?\s+on(?![a-z])|(Summary|Previously|Previous\s+episode|Earlier|Last\s+(time|week|episode|season)|Catch[ -]?up|(The\s+)?(Story|Road)\s+so\s+far)(?![\s:]+End)\s*($|[-\u2013\u2014|:.()\[\]\u2026]))|(^|\s)Previously,?\s+(on|in)(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex RecapChapterRegex();

    [GeneratedRegex(@"(^|\s)(Ad(vert(isement)?)?|Commercial|Intermission|Sponsor)(?![\s:]+End)(\s|:|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex CommercialChapterRegex();
}

// ============================================================================
// 2. Chromaprint Audio Fingerprint Analyzer (Ported Inverted-XOR PopCount Math)
// ============================================================================

public sealed class ChromaprintSeasonAnalyzer(
    FFmpegMediaProbeService ffmpeg,
    IDataStoreProvider? dataStore = null,
    Func<MediaFileItem, string, double, double, CancellationToken, Task<uint[]>>? fingerprintExtractorOverride = null,
    Func<MediaFileItem, double, double, double, double, CancellationToken, Task<IReadOnlyList<SilenceIntervalInfo>>>? tailSilenceProbeOverride = null) : ISegmentAnalyzer
{
    public const string Version = "1.7.1";
    public const int MaxPointBitDifferences = 6;
    public const int InvertedIndexShift = 2;
    public const double MaximumTimeSkipSeconds = 3.5;
    public const double BridgeMinimumRunSeconds = 8.0;
    public const double BridgeMaximumGapShare = 0.5;
    public const double MinimumIntroSeconds = 15.0;
    public const double MaximumIntroSeconds = 120.0;
    public const double MinimumCreditsSeconds = 15.0;
    public const double OpAsEdMinimumDurationSeconds = 45.0;
    public const double ExtendedStitchMinExtensionSeconds = 12.0;
    public const double ExtendedStitchMinConfidence = 0.82;
    public const double ExtendedStitchMinGapSeconds = 5.0;
    public const double ExtendedStitchMaxGapSeconds = 65.0;
    public const double ExtendedStitchMinInsertedSeconds = 8.0;
    public const double ExtendedStitchMaxInsertedSeconds = 80.0;
    public const double ExtendedStitchMinRhsProgressionSeconds = 4.0;
    public const double ExtendedStitchMaxRhsJumpGapSeconds = 15.0;
    public const double ExtendedStitchMinRhsStartFraction = 0.40;
    public const double ExtendedStitchMaxCombinedSeconds = 180.0;
    public const double MaximumCreditsWindowSeconds = 450.0;
    public const double CreditsEofSnapToleranceSeconds = 4.0;
    public const double CreditsEofFingerprintMarginSeconds = 1.25;
    public const double IntroStartSnapToleranceSeconds = 3.5;
    public const double ReciprocalPartnerMinOverlapSeconds = 10.0;
    public const double IsolatedOutlierMaxDurationSeconds = 45.0;
    public const double IsolatedOutlierMinSeasonDurationRatio = 0.55;
    public const int IsolatedOutlierMinEstablishedSeasonEpisodes = 3;
    public const int DuplicateAudioMinWindowPoints = 1200;
    public const double DuplicateAudioMinMatchRatio = 0.85;
    public const double DefaultSnapSearchRadiusSeconds = 3.5;
    public const double DefaultSilenceNoiseDb = -40.0;
    public const double DefaultSilenceMinDurationSeconds = 0.25;
    public const double DefaultBlackMinDurationSeconds = 0.15;
    public const double TailPreviewMinCombinedCreditsSeconds = 82.0;
    public const double TailPreviewMaxCombinedCreditsSeconds = 115.0;
    public const double TailPreviewMinCreditsBeforeSplitSeconds = 75.0;
    public const double TailPreviewMaxCreditsBeforeSplitSeconds = 100.0;
    public const double TailPreviewMinDurationSeconds = 3.0;
    public const double TailPreviewMaxDurationSeconds = 20.0;
    public const double TailPreviewMinSilenceGapSeconds = 0.8;
    public const double TailPreviewSingleEpisodeMinSilenceGapSeconds = 1.2;
    public const double TailPreviewMinActiveAudioSeconds = 1.8;

    public string PluginId => "analyzer.chromaprint";
    public int ExecutionOrder => 20;
    public IReadOnlyList<SegmentKind> SupportedKinds { get; } = [SegmentKind.Intro, SegmentKind.Credits, SegmentKind.Preview];

    public readonly record struct BoundarySnapResult(
        double SnappedSeconds,
        double DeltaSeconds,
        string Evidence);

    public readonly record struct TailPreviewSplitCandidate(
        double SplitSeconds,
        double PreviewDurationSeconds,
        double SilenceGapSeconds,
        double ActiveAudioAfterSilenceSeconds);

    public async Task<IReadOnlyList<SegmentCandidate>> AnalyzeBatchAsync(
        AnalysisBatchContext context,
        CancellationToken ct = default)
    {
        if (context.Files.Count < 2)
        {
            return [];
        }

        var clusterToleranceSec = ReadDoubleOption(context.Options, "chromaprint.clusterToleranceSec", 15.0, 2.0, 60.0);
        var eofSnapWindowSec = ReadDoubleOption(context.Options, "chromaprint.eofSnapWindowSec", CreditsEofSnapToleranceSeconds, 0.0, 15.0);
        var enableSnapToCut = ReadBoolOption(context.Options, "chromaprint.snapToCut", true);
        var snapRadiusSec = ReadDoubleOption(context.Options, "chromaprint.snapRadiusSec", DefaultSnapSearchRadiusSeconds, 0.5, 10.0);
        var silenceNoiseDb = ReadDoubleOption(context.Options, "chromaprint.silenceNoiseDb", DefaultSilenceNoiseDb, -70.0, -15.0);
        var silenceMinDurSec = ReadDoubleOption(context.Options, "chromaprint.silenceMinDurSec", DefaultSilenceMinDurationSeconds, 0.05, 3.0);
        var blackMinDurSec = ReadDoubleOption(context.Options, "chromaprint.blackMinDurSec", DefaultBlackMinDurationSeconds, 0.04, 2.0);

        var introFingerprints = new Dictionary<Guid, uint[]>();
        var creditsFingerprints = new Dictionary<Guid, (double WindowStart, uint[] Points)>();

        foreach (var file in context.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (file.DurationMs <= 0)
            {
                continue;
            }

            var durSec = file.DurationMs / 1000.0;
            var (introWindowEnd, creditsStart) = ComputeSearchWindows(durSec);
            var introFp = await GetOrExtractFingerprintAsync(file, "intro", 0, introWindowEnd, ct);
            if (introFp.Length > 0)
            {
                introFingerprints[file.MediaFileId] = introFp;
            }

            var creditsWinDur = durSec - creditsStart;
            if (creditsWinDur >= MinimumCreditsSeconds)
            {
                var creditsFp = await GetOrExtractFingerprintAsync(file, "credits", creditsStart, creditsWinDur, ct);
                if (creditsFp.Length > 0)
                {
                    creditsFingerprints[file.MediaFileId] = (creditsStart, creditsFp);
                }
            }
        }

        var candidates = new List<SegmentCandidate>();
        var detectedIntroEnds = new Dictionary<Guid, double>();
        var orderedFiles = context.Files.Where(f => f.DurationMs > 0).ToList();
        var targetFilter = context.TargetFileIds;

        // Compare across all season neighbors for Intro consensus using a two-pass reciprocal filter:
        // Pass 1 computes raw pairwise matches and records each partner's own Intro region (either persisted
        // or raw consensus). Pass 2 drops non-reciprocal matches that landed outside a partner's actual OP
        // (e.g. a shared 4s publisher bumper + 19s ambient BGM when the partner's real OP is at 88-178s)
        // and rejects single-partner short outliers in seasons with an established >=3-episode OP duration.
        // Non-target reference siblings that ALREADY have an Intro skip outer matching & FFmpeg snap-to-cut.
        var partnerIntroRegions = new Dictionary<Guid, (double StartSeconds, double EndSeconds)>();
        var establishedIntroDurations = new List<double>();
        var rawIntroPairMatches = new Dictionary<Guid, List<PartnerRegionMatch>>();

        for (var i = 0; i < orderedFiles.Count; i++)
        {
            var lhsFile = orderedFiles[i];
            var isTarget = targetFilter is null || targetFilter.Contains(lhsFile.MediaFileId);
            context.ExistingSegmentsByFile.TryGetValue(lhsFile.MediaFileId, out var lhsExisting);
            var existingIntro = lhsExisting?.FirstOrDefault(s => s.Kind == SegmentKind.Intro);

            if (!isTarget && existingIntro is not null)
            {
                detectedIntroEnds[lhsFile.MediaFileId] = existingIntro.EndSeconds;
                partnerIntroRegions[lhsFile.MediaFileId] = (existingIntro.StartSeconds, existingIntro.EndSeconds);
                var existingDur = existingIntro.EndSeconds - existingIntro.StartSeconds;
                if (existingDur >= MinimumIntroSeconds)
                {
                    establishedIntroDurations.Add(existingDur);
                }
                continue;
            }

            if (!introFingerprints.TryGetValue(lhsFile.MediaFileId, out var lhsFp))
            {
                continue;
            }

            var pairMatches = new List<PartnerRegionMatch>();
            for (var j = 0; j < orderedFiles.Count; j++)
            {
                if (i == j)
                {
                    continue;
                }

                var rhsFile = orderedFiles[j];
                if (IsSameLogicalEpisode(lhsFile, rhsFile) ||
                    !introFingerprints.TryGetValue(rhsFile.MediaFileId, out var rhsFp) ||
                    IsFullWindowDuplicateAudio(lhsFp, rhsFp))
                {
                    continue;
                }

                var match = FindSharedRegion(lhsFp, rhsFp, MinimumIntroSeconds, MaximumIntroSeconds);
                if (match is not null)
                {
                    pairMatches.Add(new PartnerRegionMatch(rhsFile.MediaFileId, match.Value));
                }
            }

            rawIntroPairMatches[lhsFile.MediaFileId] = pairMatches;
            var rawConsensus = SelectConsensusMatchWithSupport(pairMatches.Select(p => p.Match).ToList(), clusterToleranceSec);
            if (rawConsensus is not null)
            {
                partnerIntroRegions[lhsFile.MediaFileId] = (
                    rawConsensus.Value.Match.LhsStartSeconds,
                    rawConsensus.Value.Match.LhsEndSeconds);
            }
        }

        var verifiedIntroConsensus = new Dictionary<Guid, ConsensusMatchResult>();
        foreach (var (fileId, pairMatches) in rawIntroPairMatches)
        {
            var reciprocalMatches = FilterNonReciprocalPartnerMatches(pairMatches, partnerIntroRegions);
            var verified = SelectConsensusMatchWithSupport(reciprocalMatches, clusterToleranceSec);
            if (verified is null)
            {
                continue;
            }

            verifiedIntroConsensus[fileId] = verified.Value;
            if (verified.Value.SupportingPartnerCount >= 2)
            {
                var dur = verified.Value.Match.LhsEndSeconds - verified.Value.Match.LhsStartSeconds;
                if (dur >= MinimumIntroSeconds)
                {
                    establishedIntroDurations.Add(dur);
                }
            }
        }

        for (var i = 0; i < orderedFiles.Count; i++)
        {
            var lhsFile = orderedFiles[i];
            if (!verifiedIntroConsensus.TryGetValue(lhsFile.MediaFileId, out var consensusResult))
            {
                continue;
            }

            var consensus = consensusResult.Match;
            var candDur = consensus.LhsEndSeconds - consensus.LhsStartSeconds;
            if (IsIsolatedShortSeasonOutlier(candDur, consensusResult.SupportingPartnerCount, establishedIntroDurations))
            {
                continue;
            }

            var durSec = lhsFile.DurationMs / 1000.0;
            var rawStart = consensus.LhsStartSeconds <= IntroStartSnapToleranceSeconds ? 0.0 : consensus.LhsStartSeconds;
            var rawEnd = consensus.LhsEndSeconds;

            var (finalStart, finalEnd, snapNote) = enableSnapToCut
                ? await RefineSegmentBoundariesAsync(
                    lhsFile.CanonicalPath,
                    durSec,
                    SegmentKind.Intro,
                    rawStart,
                    rawEnd,
                    snapRadiusSec,
                    silenceNoiseDb,
                    silenceMinDurSec,
                    blackMinDurSec,
                    ct)
                : (rawStart, rawEnd, null);

            candidates.Add(new SegmentCandidate
            {
                MediaFileId = lhsFile.MediaFileId,
                Kind = SegmentKind.Intro,
                StartSeconds = Math.Round(finalStart, 3),
                EndSeconds = Math.Round(finalEnd, 3),
                DurationMs = lhsFile.DurationMs,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.LocalAnalysis,
                    ProviderId = "analyzer.chromaprint",
                    Confidence = consensus.Confidence,
                    AnalyzerVersion = Version,
                    UpstreamReference = snapNote
                }
            });
            detectedIntroEnds[lhsFile.MediaFileId] = finalEnd;
        }

        // Compare across all season neighbors for Credits consensus + EOF FFT-tail snap using the same
        // two-pass reciprocal partner corroboration and multi-episode isolated outlier guard.
        // Non-target reference siblings that ALREADY have Credits skip FFmpeg snap/silence calls while contributing
        // their persisted tail-preview duration as read-only season corroboration evidence.
        var creditsEntries = new List<(
            MediaFileItem File,
            double DurationSeconds,
            double FinalStart,
            double FinalEnd,
            double Confidence,
            string? SnapNote,
            bool PinnedToEof,
            TailPreviewSplitCandidate? TailPreviewSplit)>();
        var priorSiblingsTailPreviews = new Dictionary<Guid, TailPreviewSplitCandidate>();
        var priorUncheckedEofSiblings = new List<(MediaFileItem File, double DurationSeconds, double CreditsStartSeconds)>();
        var priorSiblingsEofCreditsCount = 0;

        var isAnimeSeason = context.Series?.IsAnime != false;
        var partnerCreditsRegions = new Dictionary<Guid, (double StartSeconds, double EndSeconds)>();
        var establishedCreditsDurations = new List<double>();
        var rawCreditsPairMatches = new Dictionary<Guid, List<PartnerRegionMatch>>();

        for (var i = 0; i < orderedFiles.Count; i++)
        {
            var lhsFile = orderedFiles[i];
            var durSec = lhsFile.DurationMs / 1000.0;
            var isTarget = targetFilter is null || targetFilter.Contains(lhsFile.MediaFileId);
            context.ExistingSegmentsByFile.TryGetValue(lhsFile.MediaFileId, out var lhsExisting);
            var existingCredits = lhsExisting?.FirstOrDefault(s => s.Kind == SegmentKind.Credits);

            if (!isTarget && existingCredits is not null)
            {
                partnerCreditsRegions[lhsFile.MediaFileId] = (existingCredits.StartSeconds, existingCredits.EndSeconds);
                var existingDur = existingCredits.EndSeconds - existingCredits.StartSeconds;
                if (existingDur >= MinimumCreditsSeconds)
                {
                    establishedCreditsDurations.Add(existingDur);
                }

                var existingPreview = lhsExisting?.FirstOrDefault(s => s.Kind == SegmentKind.Preview);
                if (existingPreview is not null &&
                    durSec - existingPreview.EndSeconds <= 1.5 &&
                    Math.Abs(existingPreview.StartSeconds - existingCredits.EndSeconds) <= 1.5)
                {
                    var pDur = existingPreview.EndSeconds - existingPreview.StartSeconds;
                    if (pDur is >= TailPreviewMinDurationSeconds and <= TailPreviewMaxDurationSeconds)
                    {
                        priorSiblingsEofCreditsCount++;
                        priorSiblingsTailPreviews[lhsFile.MediaFileId] = new TailPreviewSplitCandidate(
                            existingPreview.StartSeconds,
                            Math.Round(pDur, 3),
                            TailPreviewMinSilenceGapSeconds,
                            Math.Round(pDur, 3));
                    }
                }
                else if (durSec - existingCredits.EndSeconds <= 1.0)
                {
                    priorSiblingsEofCreditsCount++;
                    var existingSpan = durSec - existingCredits.StartSeconds;
                    if (isAnimeSeason &&
                        lhsFile.MediaKind == MediaKind.Episode &&
                        durSec < 2200.0 &&
                        existingSpan >= TailPreviewMinCombinedCreditsSeconds &&
                        existingSpan <= TailPreviewMaxCombinedCreditsSeconds)
                    {
                        priorUncheckedEofSiblings.Add((lhsFile, durSec, existingCredits.StartSeconds));
                    }
                }

                continue;
            }

            if (!creditsFingerprints.TryGetValue(lhsFile.MediaFileId, out var lhsCred))
            {
                continue;
            }

            var maxDur = Math.Max(MinimumCreditsSeconds + 1, durSec - lhsCred.WindowStart - 1.0);
            var pairMatches = new List<PartnerRegionMatch>();
            for (var j = 0; j < orderedFiles.Count; j++)
            {
                if (i == j)
                {
                    continue;
                }

                var rhsFile = orderedFiles[j];
                if (IsSameLogicalEpisode(lhsFile, rhsFile) ||
                    !creditsFingerprints.TryGetValue(rhsFile.MediaFileId, out var rhsCred) ||
                    IsFullWindowDuplicateAudio(lhsCred.Points, rhsCred.Points))
                {
                    continue;
                }

                var match = FindSharedRegion(lhsCred.Points, rhsCred.Points, MinimumCreditsSeconds, maxDur, allowExtendedStitch: true);
                if (match is not null)
                {
                    var credStart = lhsCred.WindowStart + match.Value.LhsStartSeconds;
                    if (detectedIntroEnds.TryGetValue(lhsFile.MediaFileId, out var introEnd) && credStart < introEnd)
                    {
                        continue;
                    }

                    pairMatches.Add(new PartnerRegionMatch(rhsFile.MediaFileId, match.Value));
                }
            }

            rawCreditsPairMatches[lhsFile.MediaFileId] = pairMatches;
            var rawConsensus = SelectConsensusMatchWithSupport(pairMatches.Select(p => p.Match).ToList(), clusterToleranceSec);
            if (rawConsensus is not null)
            {
                partnerCreditsRegions[lhsFile.MediaFileId] = (
                    lhsCred.WindowStart + rawConsensus.Value.Match.LhsStartSeconds,
                    lhsCred.WindowStart + rawConsensus.Value.Match.LhsEndSeconds);
            }
        }

        var verifiedCreditsConsensus = new Dictionary<Guid, ConsensusMatchResult>();
        foreach (var (fileId, pairMatches) in rawCreditsPairMatches)
        {
            var reciprocalMatches = FilterNonReciprocalPartnerMatches(
                pairMatches,
                partnerCreditsRegions,
                partnerWindowOffsetResolver: pid => creditsFingerprints.TryGetValue(pid, out var rc) ? rc.WindowStart : 0.0);
            var verified = SelectConsensusMatchWithSupport(reciprocalMatches, clusterToleranceSec);
            if (verified is null)
            {
                continue;
            }

            verifiedCreditsConsensus[fileId] = verified.Value;
            if (verified.Value.SupportingPartnerCount >= 2)
            {
                var dur = verified.Value.Match.LhsEndSeconds - verified.Value.Match.LhsStartSeconds;
                if (dur >= MinimumCreditsSeconds)
                {
                    establishedCreditsDurations.Add(dur);
                }
            }
        }

        var acceptedCreditsConsensus = new Dictionary<Guid, ConsensusMatchResult>();
        var opAsEdFileIds = new HashSet<Guid>();

        foreach (var (fileId, cr) in verifiedCreditsConsensus)
        {
            var candDur = cr.Match.LhsEndSeconds - cr.Match.LhsStartSeconds;
            if (!IsIsolatedShortSeasonOutlier(candDur, cr.SupportingPartnerCount, establishedCreditsDurations))
            {
                acceptedCreditsConsensus[fileId] = cr;
            }
        }

        // OP-as-ED cross-window fallback (common in anime episode 1 & season finales, e.g. OP played over
        // ending credits followed by a long epilogue). Reuses already-cached sibling intro fingerprints at
        // zero extra FFmpeg cost, strictly gated by sibling verified OP reciprocal overlap & >= 45s duration.
        if (partnerIntroRegions.Count > 0)
        {
            var requiredOpAsEdPartners = partnerIntroRegions.Count >= 3 ? 2 : 1;
            for (var i = 0; i < orderedFiles.Count; i++)
            {
                var lhsFile = orderedFiles[i];
                if (acceptedCreditsConsensus.ContainsKey(lhsFile.MediaFileId) ||
                    !creditsFingerprints.TryGetValue(lhsFile.MediaFileId, out var lhsCred))
                {
                    continue;
                }

                var isTarget = targetFilter is null || targetFilter.Contains(lhsFile.MediaFileId);
                context.ExistingSegmentsByFile.TryGetValue(lhsFile.MediaFileId, out var lhsExisting);
                if (!isTarget && lhsExisting?.Any(s => s.Kind == SegmentKind.Credits) == true)
                {
                    continue;
                }

                var opAsEdPairMatches = new List<PartnerRegionMatch>();
                for (var j = 0; j < orderedFiles.Count; j++)
                {
                    if (i == j)
                    {
                        continue;
                    }

                    var rhsFile = orderedFiles[j];
                    if (IsSameLogicalEpisode(lhsFile, rhsFile) ||
                        !partnerIntroRegions.ContainsKey(rhsFile.MediaFileId) ||
                        !introFingerprints.TryGetValue(rhsFile.MediaFileId, out var rhsIntroFp) ||
                        IsFullWindowDuplicateAudio(lhsCred.Points, rhsIntroFp))
                    {
                        continue;
                    }

                    var match = FindSharedRegion(lhsCred.Points, rhsIntroFp, OpAsEdMinimumDurationSeconds, MaximumIntroSeconds, allowExtendedStitch: true);
                    if (match is not null)
                    {
                        var credStart = lhsCred.WindowStart + match.Value.LhsStartSeconds;
                        if (detectedIntroEnds.TryGetValue(lhsFile.MediaFileId, out var introEnd) && credStart < introEnd)
                        {
                            continue;
                        }

                        opAsEdPairMatches.Add(new PartnerRegionMatch(rhsFile.MediaFileId, match.Value));
                    }
                }

                if (opAsEdPairMatches.Count == 0)
                {
                    continue;
                }

                var reciprocalOpAsEd = FilterNonReciprocalPartnerMatches(opAsEdPairMatches, partnerIntroRegions);
                var opAsEdConsensus = SelectConsensusMatchWithSupport(reciprocalOpAsEd, clusterToleranceSec);
                if (opAsEdConsensus is not null &&
                    opAsEdConsensus.Value.SupportingPartnerCount >= requiredOpAsEdPartners &&
                    (opAsEdConsensus.Value.Match.LhsEndSeconds - opAsEdConsensus.Value.Match.LhsStartSeconds) >= OpAsEdMinimumDurationSeconds)
                {
                    acceptedCreditsConsensus[lhsFile.MediaFileId] = opAsEdConsensus.Value;
                    opAsEdFileIds.Add(lhsFile.MediaFileId);
                }
            }
        }

        for (var i = 0; i < orderedFiles.Count; i++)
        {
            var lhsFile = orderedFiles[i];
            if (!acceptedCreditsConsensus.TryGetValue(lhsFile.MediaFileId, out var consensusResult) ||
                !creditsFingerprints.TryGetValue(lhsFile.MediaFileId, out var lhsCred))
            {
                continue;
            }

            var consensus = consensusResult.Match;
            var isOpAsEd = opAsEdFileIds.Contains(lhsFile.MediaFileId);

            var durSec = lhsFile.DurationMs / 1000.0;
            var credStart = lhsCred.WindowStart + consensus.LhsStartSeconds;
            var credEnd = lhsCred.WindowStart + consensus.LhsEndSeconds;
            var fpEndSec = lhsCred.WindowStart + Math.Max(0, lhsCred.Points.Length - 1) * FFmpegMediaProbeService.ChromaprintSampleDuration;

            // Chromaprint's FFT window stops emitting fingerprints ~2.75s before stream EOF.
            // Only snap Credits to EOF when the matched region actually reached the end of the
            // extracted fingerprint (avoid swallowing unique-audio 3-4s post-ED previews).
            if (ShouldSnapCreditsToEof(durSec, credEnd, fpEndSec, eofSnapWindowSec))
            {
                credEnd = durSec;
            }

            var (finalStart, finalEnd, snapNote) = enableSnapToCut
                ? await RefineSegmentBoundariesAsync(
                    lhsFile.CanonicalPath,
                    durSec,
                    SegmentKind.Credits,
                    credStart,
                    credEnd,
                    snapRadiusSec,
                    silenceNoiseDb,
                    silenceMinDurSec,
                    blackMinDurSec,
                    ct)
                : (credStart, credEnd, null);

            if (isOpAsEd)
            {
                snapNote = string.IsNullOrWhiteSpace(snapNote) ? "op-as-ed" : $"op-as-ed|{snapNote}";
            }

            if (consensus.IsExtendedStitch)
            {
                snapNote = string.IsNullOrWhiteSpace(snapNote) ? "extended-stitch" : $"extended-stitch|{snapNote}";
            }

            var pinnedToEof = durSec - finalEnd <= 0.5;
            TailPreviewSplitCandidate? tailSplit = null;

            // Detect silence-separated recurring short preview cards (e.g. ~90s ED + 1.5-2.5s silence + ~5s preview sting)
            // that Chromaprint bridged into one EOF Credits block.
            var totalCreditsSpan = finalEnd - finalStart;
            if (enableSnapToCut &&
                isAnimeSeason &&
                lhsFile.MediaKind == MediaKind.Episode &&
                durSec < 2200.0 &&
                pinnedToEof &&
                totalCreditsSpan >= TailPreviewMinCombinedCreditsSeconds &&
                totalCreditsSpan <= TailPreviewMaxCombinedCreditsSeconds &&
                (tailSilenceProbeOverride is not null || File.Exists(lhsFile.CanonicalPath)))
            {
                var tailWindowStart = Math.Max(finalStart + 70.0, durSec - 22.0);
                var tailWindowDur = durSec - tailWindowStart;
                if (tailWindowDur >= 6.0)
                {
                    try
                    {
                        var tailSilences = tailSilenceProbeOverride is not null
                            ? await tailSilenceProbeOverride(lhsFile, tailWindowStart, tailWindowDur, silenceNoiseDb, TailPreviewMinSilenceGapSeconds, ct)
                            : await ffmpeg.DetectSilenceIntervalsAsync(
                                lhsFile.CanonicalPath,
                                tailWindowStart,
                                tailWindowDur,
                                noiseDb: silenceNoiseDb,
                                minDurationSeconds: TailPreviewMinSilenceGapSeconds,
                                ct: ct);
                        tailSplit = TrySplitSwallowedTailPreview(finalStart, durSec, tailSilences);
                    }
                    catch
                    {
                        // Non-fatal: keep unsplit Credits
                    }
                }
            }

            creditsEntries.Add((
                lhsFile,
                durSec,
                finalStart,
                finalEnd,
                consensus.Confidence,
                snapNote,
                pinnedToEof,
                tailSplit));
        }

        // Require season-level corroboration before committing silence-separated tail preview splits.
        // During single-file or incremental rebuilds where prior siblings still hold legacy unsplit EOF
        // Credits (no Preview yet), probe up to 3 nearby EOF siblings' final 22s for corroboration
        // without emitting candidates for non-target files.
        var eofCreditsCount = priorSiblingsEofCreditsCount + creditsEntries.Count(e => e.PinnedToEof);
        var combinedRawSplits = new Dictionary<Guid, TailPreviewSplitCandidate>(priorSiblingsTailPreviews);
        foreach (var entry in creditsEntries.Where(e => e.TailPreviewSplit.HasValue))
        {
            combinedRawSplits[entry.File.MediaFileId] = entry.TailPreviewSplit!.Value;
        }

        if (enableSnapToCut &&
            combinedRawSplits.Count == 1 &&
            eofCreditsCount >= 2 &&
            priorUncheckedEofSiblings.Count > 0)
        {
            var seedEntry = creditsEntries.FirstOrDefault(e => e.TailPreviewSplit.HasValue);
            var seedSplit = combinedRawSplits.Values.First();
            var probedSiblings = 0;

            foreach (var sib in priorUncheckedEofSiblings
                .Where(s => seedEntry.File is null || !IsSameLogicalEpisode(seedEntry.File, s.File))
                .OrderBy(s => seedEntry.File?.EpisodeNumber is int targetEp && s.File.EpisodeNumber is int sibEp
                    ? Math.Abs(sibEp - targetEp)
                    : int.MaxValue))
            {
                if (probedSiblings >= 3)
                {
                    break;
                }

                if (tailSilenceProbeOverride is null && !File.Exists(sib.File.CanonicalPath))
                {
                    continue;
                }

                var tailWindowStart = Math.Max(sib.CreditsStartSeconds + 70.0, sib.DurationSeconds - 22.0);
                var tailWindowDur = sib.DurationSeconds - tailWindowStart;
                if (tailWindowDur < 6.0)
                {
                    continue;
                }

                probedSiblings++;
                try
                {
                    var sibSilences = tailSilenceProbeOverride is not null
                        ? await tailSilenceProbeOverride(sib.File, tailWindowStart, tailWindowDur, silenceNoiseDb, TailPreviewMinSilenceGapSeconds, ct)
                        : await ffmpeg.DetectSilenceIntervalsAsync(
                            sib.File.CanonicalPath,
                            tailWindowStart,
                            tailWindowDur,
                            noiseDb: silenceNoiseDb,
                            minDurationSeconds: TailPreviewMinSilenceGapSeconds,
                            ct: ct);
                    var sibSplit = TrySplitSwallowedTailPreview(sib.CreditsStartSeconds, sib.DurationSeconds, sibSilences);
                    if (sibSplit.HasValue)
                    {
                        combinedRawSplits[sib.File.MediaFileId] = sibSplit.Value;
                        if (Math.Abs(sibSplit.Value.PreviewDurationSeconds - seedSplit.PreviewDurationSeconds) <= 2.0)
                        {
                            break;
                        }
                    }
                }
                catch
                {
                    // Non-fatal: continue probing remaining siblings
                }
            }
        }

        var confirmedTailSplits = ConfirmSeasonTailPreviews(
            combinedRawSplits,
            eofCreditsCount);

        foreach (var entry in creditsEntries)
        {
            var credEnd = entry.FinalEnd;
            var credNote = entry.SnapNote;

            if (confirmedTailSplits.TryGetValue(entry.File.MediaFileId, out var split))
            {
                credEnd = split.SplitSeconds;
                var splitTag = string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"tail-split:{split.SplitSeconds:0.00}s(silence={split.SilenceGapSeconds:0.00}s)");
                credNote = string.IsNullOrWhiteSpace(credNote) ? splitTag : $"{credNote}|{splitTag}";

                candidates.Add(new SegmentCandidate
                {
                    MediaFileId = entry.File.MediaFileId,
                    Kind = SegmentKind.Preview,
                    StartSeconds = Math.Round(split.SplitSeconds, 3),
                    EndSeconds = Math.Round(entry.DurationSeconds, 3),
                    DurationMs = entry.File.DurationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.LocalAnalysis,
                        ProviderId = "analyzer.chromaprint_tail_preview",
                        Confidence = 0.86,
                        AnalyzerVersion = Version,
                        UpstreamReference = string.Create(
                            System.Globalization.CultureInfo.InvariantCulture,
                            $"tail-preview:silence({split.SilenceGapSeconds:0.00}s)|active({split.ActiveAudioAfterSilenceSeconds:0.00}s)")
                    }
                });
            }

            candidates.Add(new SegmentCandidate
            {
                MediaFileId = entry.File.MediaFileId,
                Kind = SegmentKind.Credits,
                StartSeconds = Math.Round(entry.FinalStart, 3),
                EndSeconds = Math.Round(credEnd, 3),
                DurationMs = entry.File.DurationMs,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.LocalAnalysis,
                    ProviderId = "analyzer.chromaprint",
                    Confidence = entry.Confidence,
                    AnalyzerVersion = Version,
                    UpstreamReference = credNote
                }
            });
        }

        return candidates;
    }

    private async Task<uint[]> GetOrExtractFingerprintAsync(
        MediaFileItem file,
        string windowKey,
        double startSeconds,
        double durationSeconds,
        CancellationToken ct)
    {
        if (durationSeconds <= 1.0)
        {
            return [];
        }

        // Never serve cached fingerprints for stale/renamed ghost rows whose media file no longer exists on disk,
        // otherwise a newly renamed episode could self-match its own stale ghost row bit-for-bit.
        if (fingerprintExtractorOverride is null && !File.Exists(file.CanonicalPath))
        {
            return [];
        }

        if (dataStore is not null)
        {
            var cached = await dataStore.Segments.GetAudioFingerprintAsync(
                file.MediaFileId,
                windowKey,
                file.FileSizeBytes,
                file.LastWriteUtc.UtcTicks,
                startSeconds,
                durationSeconds,
                ct);
            if (cached is not null && cached.Points.Length > 0)
            {
                return cached.Points;
            }
        }

        var extracted = fingerprintExtractorOverride is not null
            ? await fingerprintExtractorOverride(file, windowKey, startSeconds, durationSeconds, ct)
            : await ffmpeg.ExtractChromaprintAsync(file.CanonicalPath, startSeconds, durationSeconds, ct);

        if (extracted.Length > 0 && dataStore is not null)
        {
            await dataStore.Segments.UpsertAudioFingerprintAsync(new CachedAudioFingerprint
            {
                MediaFileId = file.MediaFileId,
                WindowKey = windowKey,
                FileSizeBytes = file.FileSizeBytes,
                LastWriteUtcTicks = file.LastWriteUtc.UtcTicks,
                WindowStartSeconds = startSeconds,
                WindowDurationSeconds = durationSeconds,
                Points = extracted
            }, ct);
        }

        return extracted;
    }

    public static (double IntroWindowEnd, double CreditsWindowStart) ComputeSearchWindows(double durationSeconds)
    {
        if (durationSeconds <= 0)
        {
            return (0, 0);
        }

        var half = durationSeconds * 0.5;
        var introWindowEnd = Math.Min(durationSeconds >= 300 ? durationSeconds * 0.25 : half, 600.0);
        var creditsWindowStart = Math.Max(half, durationSeconds - MaximumCreditsWindowSeconds);
        return (introWindowEnd, creditsWindowStart);
    }

    public readonly record struct SharedRegionMatch(
        double LhsStartSeconds,
        double LhsEndSeconds,
        double RhsStartSeconds,
        double RhsEndSeconds,
        double Confidence,
        bool IsExtendedStitch = false);

    public readonly record struct PartnerRegionMatch(
        Guid PartnerId,
        SharedRegionMatch Match);

    public readonly record struct ConsensusMatchResult(
        SharedRegionMatch Match,
        int SupportingPartnerCount);

    public static bool IsSameLogicalEpisode(MediaFileItem lhs, MediaFileItem rhs) =>
        lhs.EpisodeNumber.HasValue &&
        rhs.EpisodeNumber.HasValue &&
        lhs.EpisodeNumber.Value == rhs.EpisodeNumber.Value &&
        lhs.EffectiveSeasonNumber == rhs.EffectiveSeasonNumber;

    public static bool IsFullWindowDuplicateAudio(ReadOnlySpan<uint> lhs, ReadOnlySpan<uint> rhs)
    {
        var count = Math.Min(lhs.Length, rhs.Length);
        if (count < DuplicateAudioMinWindowPoints)
        {
            return false;
        }

        var matched = 0;
        for (var i = 0; i < count; i++)
        {
            if (BitOperations.PopCount(lhs[i] ^ rhs[i]) <= MaxPointBitDifferences)
            {
                matched++;
            }
        }

        return (double)matched / count >= DuplicateAudioMinMatchRatio;
    }

    /// <summary>
    /// Drops pairwise matches whose matched partner interval does not substantively overlap that partner's own
    /// known/consensus OP or ED region (preventing an OP-less episode from matching a partner's non-OP bumper or BGM).
    /// </summary>
    public static List<SharedRegionMatch> FilterNonReciprocalPartnerMatches(
        IReadOnlyList<PartnerRegionMatch> matches,
        IReadOnlyDictionary<Guid, (double StartSeconds, double EndSeconds)> partnerRegions,
        double rhsWindowOffsetSeconds = 0.0,
        Func<Guid, double>? partnerWindowOffsetResolver = null)
    {
        if (matches.Count == 0)
        {
            return [];
        }

        var kept = new List<SharedRegionMatch>(matches.Count);
        foreach (var pm in matches)
        {
            if (!partnerRegions.TryGetValue(pm.PartnerId, out var partnerRegion))
            {
                kept.Add(pm.Match);
                continue;
            }

            var offset = partnerWindowOffsetResolver?.Invoke(pm.PartnerId) ?? rhsWindowOffsetSeconds;
            var rhsStart = offset + pm.Match.RhsStartSeconds;
            var rhsEnd = offset + pm.Match.RhsEndSeconds;
            var matchLen = rhsEnd - rhsStart;
            if (matchLen <= 0)
            {
                continue;
            }

            var overlap = Math.Min(rhsEnd, partnerRegion.EndSeconds) - Math.Max(rhsStart, partnerRegion.StartSeconds);
            var minRequired = Math.Min(ReciprocalPartnerMinOverlapSeconds, matchLen * 0.5);
            if (overlap >= minRequired)
            {
                kept.Add(pm.Match);
            }
        }

        return kept;
    }

    /// <summary>
    /// Rejects single-partner short outliers (e.g. two OP-less episodes sharing a 23s publisher bumper + BGM)
    /// when the season already has an established consensus OP/ED duration from at least 3 episodes.
    /// Legitimate 2-episode airing starts, 2-cour full-length OP2/ED2 switches, whole-season short OPs,
    /// and multi-partner truncated dialogue-overlay matches are all preserved.
    /// </summary>
    public static bool IsIsolatedShortSeasonOutlier(
        double candidateDurationSeconds,
        int supportingPartnerCount,
        IReadOnlyList<double> establishedSeasonDurations)
    {
        if (supportingPartnerCount > 1 ||
            establishedSeasonDurations.Count < IsolatedOutlierMinEstablishedSeasonEpisodes)
        {
            return false;
        }

        var seasonMedian = ComputeMedian(establishedSeasonDurations);
        return candidateDurationSeconds < IsolatedOutlierMaxDurationSeconds &&
               candidateDurationSeconds < seasonMedian * IsolatedOutlierMinSeasonDurationRatio;
    }

    /// <summary>
    /// Aggregates matches across multiple sibling episodes into a single consensus region.
    /// Uses overlap-aware connected-component clustering so nested truncated matches of the same OP/ED
    /// stay in one cluster, then resolves each boundary via strict-majority tight mode (defending against
    /// single/double-pair silence or shared-preview bleed) with fallback to a 2-partner corroborated outer
    /// envelope when partner dialogue overlays cause asymmetric one-sided truncation.
    /// </summary>
    public static SharedRegionMatch? SelectConsensusMatch(
        IReadOnlyList<SharedRegionMatch> matches,
        double clusterToleranceSeconds = 15.0) =>
        SelectConsensusMatchWithSupport(matches, clusterToleranceSeconds)?.Match;

    public static ConsensusMatchResult? SelectConsensusMatchWithSupport(
        IReadOnlyList<SharedRegionMatch> matches,
        double clusterToleranceSeconds = 15.0)
    {
        if (matches.Count == 0)
        {
            return null;
        }

        if (matches.Count == 1)
        {
            return new ConsensusMatchResult(matches[0], 1);
        }

        var clusters = BuildOverlapClusters(matches, clusterToleranceSeconds);

        var bestCluster = clusters
            .OrderByDescending(c => c.Count)
            .ThenByDescending(c => c.Average(m => m.Confidence))
            .ThenByDescending(c => c.Max(m => m.LhsEndSeconds - m.LhsStartSeconds))
            .First();

        if (bestCluster.Count >= 3)
        {
            var resolvedStart = ResolveConsensusBoundary(
                bestCluster.Select(m => m.LhsStartSeconds),
                isStart: true);
            var resolvedEnd = ResolveConsensusBoundary(
                bestCluster.Select(m => m.LhsEndSeconds),
                isStart: false);

            if (resolvedEnd <= resolvedStart)
            {
                resolvedStart = ComputeMedian(bestCluster.Select(m => m.LhsStartSeconds));
                resolvedEnd = ComputeMedian(bestCluster.Select(m => m.LhsEndSeconds));
            }

            if (resolvedEnd > resolvedStart)
            {
                var boostedConf = Math.Clamp(Math.Round(bestCluster.Average(m => m.Confidence) + 0.015, 3), 0.75, 0.98);
                var isStitched = bestCluster.Any(m =>
                    m.IsExtendedStitch &&
                    Math.Abs(m.LhsStartSeconds - resolvedStart) <= 5.0 &&
                    Math.Abs(m.LhsEndSeconds - resolvedEnd) <= 5.0);
                return new ConsensusMatchResult(
                    new SharedRegionMatch(resolvedStart, resolvedEnd, 0, 0, boostedConf, isStitched),
                    bestCluster.Count);
            }
        }

        // For 2-match clusters, prefer the longer match when confidences are comparable (within 0.02)
        // so one partner-truncated match does not override a full-length match.
        var maxConf = bestCluster.Max(m => m.Confidence);
        var chosen = bestCluster
            .Where(m => maxConf - m.Confidence <= 0.02)
            .OrderByDescending(m => m.LhsEndSeconds - m.LhsStartSeconds)
            .ThenByDescending(m => m.Confidence)
            .First();
        return new ConsensusMatchResult(chosen, bestCluster.Count);
    }

    private static List<List<SharedRegionMatch>> BuildOverlapClusters(
        IReadOnlyList<SharedRegionMatch> matches,
        double centerToleranceSeconds)
    {
        var n = matches.Count;
        var parent = new int[n];
        for (var i = 0; i < n; i++)
        {
            parent[i] = i;
        }

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        void Union(int a, int b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (ra != rb)
            {
                parent[ra] = rb;
            }
        }

        for (var i = 0; i < n; i++)
        {
            var a = matches[i];
            var centerA = (a.LhsStartSeconds + a.LhsEndSeconds) * 0.5;
            var durA = a.LhsEndSeconds - a.LhsStartSeconds;

            for (var j = i + 1; j < n; j++)
            {
                var b = matches[j];
                var centerB = (b.LhsStartSeconds + b.LhsEndSeconds) * 0.5;
                var durB = b.LhsEndSeconds - b.LhsStartSeconds;
                var overlap = Math.Min(a.LhsEndSeconds, b.LhsEndSeconds) - Math.Max(a.LhsStartSeconds, b.LhsStartSeconds);
                var shorter = Math.Min(durA, durB);

                if (Math.Abs(centerA - centerB) <= centerToleranceSeconds ||
                    (shorter > 0 && overlap >= shorter * 0.5))
                {
                    Union(i, j);
                }
            }
        }

        var groups = new Dictionary<int, List<SharedRegionMatch>>();
        for (var i = 0; i < n; i++)
        {
            var root = Find(i);
            if (!groups.TryGetValue(root, out var list))
            {
                list = [];
                groups[root] = list;
            }
            list.Add(matches[i]);
        }

        return [.. groups.Values];
    }

    private static double ResolveConsensusBoundary(
        IEnumerable<double> rawValues,
        bool isStart,
        double modeWindowSeconds = 2.0,
        double corroboratedEdgeToleranceSeconds = 2.0)
    {
        var sorted = rawValues.OrderBy(v => v).ToArray();
        var n = sorted.Length;
        if (n == 0)
        {
            return 0;
        }

        if (n == 1)
        {
            return sorted[0];
        }

        // 1. Check for a strict-majority (> 50%) tight band within modeWindowSeconds.
        //    Tie-break by smallest spread first, then outermost boundary.
        int bestStartIdx = 0;
        int bestCount = 0;
        double bestSpread = double.MaxValue;

        for (var i = 0; i < n; i++)
        {
            var j = i;
            while (j + 1 < n && sorted[j + 1] - sorted[i] <= modeWindowSeconds)
            {
                j++;
            }

            var count = j - i + 1;
            var spread = sorted[j] - sorted[i];
            var better = count > bestCount ||
                         (count == bestCount && spread < bestSpread - 1e-6) ||
                         (count == bestCount && Math.Abs(spread - bestSpread) <= 1e-6 &&
                          (isStart ? sorted[i] < sorted[bestStartIdx] : sorted[j] > sorted[bestStartIdx + bestCount - 1]));

            if (better)
            {
                bestStartIdx = i;
                bestCount = count;
                bestSpread = spread;
            }
        }

        if (bestCount * 2 > n)
        {
            return ComputeMedian(sorted.Skip(bestStartIdx).Take(bestCount));
        }

        // 2. No tight majority (asymmetric partner truncation, e.g. dialogue overlaid on part of OP/ED):
        //    select the outermost boundary corroborated by at least 2 independent partners within tolerance.
        if (isStart)
        {
            for (var i = 0; i < n; i++)
            {
                var j = i;
                while (j + 1 < n && sorted[j + 1] - sorted[i] <= corroboratedEdgeToleranceSeconds)
                {
                    j++;
                }

                if (j - i + 1 >= 2)
                {
                    return ComputeMedian(sorted.Skip(i).Take(j - i + 1));
                }
            }
        }
        else
        {
            for (var i = n - 1; i >= 0; i--)
            {
                var j = i;
                while (j - 1 >= 0 && sorted[i] - sorted[j - 1] <= corroboratedEdgeToleranceSeconds)
                {
                    j--;
                }

                if (i - j + 1 >= 2)
                {
                    return ComputeMedian(sorted.Skip(j).Take(i - j + 1));
                }
            }
        }

        return ComputeMedian(sorted);
    }

    public static bool ShouldSnapCreditsToEof(
        double fileDurationSeconds,
        double matchedCreditsEndSeconds,
        double fingerprintEndSeconds,
        double eofSnapWindowSeconds)
    {
        if (eofSnapWindowSeconds <= 0 || fileDurationSeconds <= 0 || matchedCreditsEndSeconds <= 0)
        {
            return false;
        }

        if (fileDurationSeconds - matchedCreditsEndSeconds > eofSnapWindowSeconds)
        {
            return false;
        }

        // Only snap to EOF when the matched region reached near the end of Chromaprint's emitted
        // fingerprint (FFT stops ~2.75s before EOF). If audio diverged earlier, preserve the tail.
        return fingerprintEndSeconds <= 0 ||
               fingerprintEndSeconds - matchedCreditsEndSeconds <= CreditsEofFingerprintMarginSeconds;
    }

    /// <summary>
    /// Detects when a Chromaprint EOF Credits block (~82–115s, allowing for dialogue overlap at ED start)
    /// has swallowed a short (3–20s) recurring post-ED preview title card separated by a clean silence
    /// valley (>= 0.8s) followed by substantial non-silent audio (>= 1.8s).
    /// </summary>
    public static TailPreviewSplitCandidate? TrySplitSwallowedTailPreview(
        double creditsStartSeconds,
        double fileDurationSeconds,
        IReadOnlyList<SilenceIntervalInfo> tailSilences)
    {
        var totalSpan = fileDurationSeconds - creditsStartSeconds;
        if (fileDurationSeconds <= 0 ||
            totalSpan < TailPreviewMinCombinedCreditsSeconds ||
            totalSpan > TailPreviewMaxCombinedCreditsSeconds ||
            tailSilences.Count == 0)
        {
            return null;
        }

        var ordered = tailSilences
            .Where(s => s.EndSeconds > s.StartSeconds && s.DurationSeconds > 0)
            .OrderBy(s => s.StartSeconds)
            .ToList();

        TailPreviewSplitCandidate? best = null;

        for (var i = 0; i < ordered.Count; i++)
        {
            var s = ordered[i];
            if (s.DurationSeconds < TailPreviewMinSilenceGapSeconds)
            {
                continue;
            }

            // Must sit near the end of the episode (leaving room for a 3-20s preview card)
            if (s.StartSeconds < creditsStartSeconds + TailPreviewMinCreditsBeforeSplitSeconds - 2.5 ||
                s.EndSeconds > fileDurationSeconds - 2.0)
            {
                continue;
            }

            // Compute active (non-silent) audio after this silence valley until EOF
            var remainingTotal = fileDurationSeconds - s.EndSeconds;
            var trailingSilenceAfter = 0.0;
            for (var j = i + 1; j < ordered.Count; j++)
            {
                var nextStart = Math.Max(s.EndSeconds, ordered[j].StartSeconds);
                var nextEnd = Math.Min(fileDurationSeconds, ordered[j].EndSeconds);
                if (nextEnd > nextStart)
                {
                    trailingSilenceAfter += nextEnd - nextStart;
                }
            }

            var activeAudio = remainingTotal - trailingSilenceAfter;
            if (activeAudio < TailPreviewMinActiveAudioSeconds)
            {
                continue;
            }

            // Place split just before preview audio starts (matching visual card fade-in inside the silence valley)
            var splitSec = Math.Round(Math.Max(s.StartSeconds, s.EndSeconds - Math.Min(0.50, s.DurationSeconds * 0.25)), 3);
            var edSpan = splitSec - creditsStartSeconds;
            var previewSpan = fileDurationSeconds - splitSec;

            if (edSpan < TailPreviewMinCreditsBeforeSplitSeconds ||
                edSpan > TailPreviewMaxCreditsBeforeSplitSeconds ||
                previewSpan < TailPreviewMinDurationSeconds ||
                previewSpan > TailPreviewMaxDurationSeconds)
            {
                continue;
            }

            if (best is null || s.DurationSeconds > best.Value.SilenceGapSeconds)
            {
                best = new TailPreviewSplitCandidate(
                    splitSec,
                    Math.Round(previewSpan, 3),
                    Math.Round(s.DurationSeconds, 3),
                    Math.Round(activeAudio, 3));
            }
        }

        return best;
    }

    /// <summary>
    /// Confirms silence-separated tail preview splits at the season level so a single anomalous
    /// pause inside one episode's ED never triggers a false Preview split.
    /// </summary>
    public static Dictionary<Guid, TailPreviewSplitCandidate> ConfirmSeasonTailPreviews(
        IReadOnlyDictionary<Guid, TailPreviewSplitCandidate> rawSplits,
        int eofCreditsEpisodeCount,
        double previewDurationToleranceSeconds = 2.0)
    {
        if (rawSplits.Count == 0)
        {
            return [];
        }

        if (eofCreditsEpisodeCount <= 1)
        {
            return rawSplits
                .Where(kv => kv.Value.SilenceGapSeconds >= TailPreviewSingleEpisodeMinSilenceGapSeconds)
                .ToDictionary(kv => kv.Key, kv => kv.Value);
        }

        if (rawSplits.Count < 2)
        {
            return [];
        }

        // Find the largest duration-consistent cluster of tail previews across the season
        var items = rawSplits.ToList();
        List<KeyValuePair<Guid, TailPreviewSplitCandidate>> bestGroup = [];

        foreach (var seed in items)
        {
            var group = items
                .Where(other => Math.Abs(other.Value.PreviewDurationSeconds - seed.Value.PreviewDurationSeconds) <= previewDurationToleranceSeconds)
                .ToList();
            if (group.Count > bestGroup.Count)
            {
                bestGroup = group;
            }
        }

        if (bestGroup.Count < 2)
        {
            return [];
        }

        return bestGroup.ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    private static double ComputeMedian(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        if (sorted.Length == 0)
        {
            return 0;
        }

        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[mid]
            : (sorted[mid - 1] + sorted[mid]) * 0.5;
    }

    private async Task<(double StartSeconds, double EndSeconds, string? SnapNote)> RefineSegmentBoundariesAsync(
        string filePath,
        double durationSeconds,
        SegmentKind kind,
        double rawStart,
        double rawEnd,
        double searchRadiusSec,
        double silenceNoiseDb,
        double silenceMinDurSec,
        double blackMinDurSec,
        CancellationToken ct)
    {
        if (!File.Exists(filePath) || durationSeconds <= 0 || rawEnd <= rawStart)
        {
            return (rawStart, rawEnd, null);
        }

        var startSnap = new BoundarySnapResult(rawStart, 0, "none");
        var endSnap = new BoundarySnapResult(rawEnd, 0, "none");

        // Skip start snap if already pinned to 0.0s
        if (rawStart > 0.5)
        {
            var winStart = Math.Max(0, rawStart - searchRadiusSec);
            var winDur = Math.Min(durationSeconds, rawStart + searchRadiusSec) - winStart;
            if (winDur >= 1.0)
            {
                try
                {
                    var blacks = await ffmpeg.DetectBlackIntervalsAsync(
                        filePath, winStart, winDur,
                        minDurationSeconds: blackMinDurSec,
                        accurateFrames: true,
                        ct: ct);
                    var silences = await ffmpeg.DetectSilenceIntervalsAsync(
                        filePath, winStart, winDur,
                        noiseDb: silenceNoiseDb,
                        minDurationSeconds: silenceMinDurSec,
                        ct: ct);
                    startSnap = SnapBoundaryToCut(rawStart, isStartBoundary: true, searchRadiusSec, blacks, silences);
                }
                catch
                {
                    // Non-fatal: keep raw Chromaprint boundary
                }
            }
        }

        // Skip end snap if already pinned to exact EOF
        if (durationSeconds - rawEnd > 0.5)
        {
            var winStart = Math.Max(0, rawEnd - searchRadiusSec);
            var winDur = Math.Min(durationSeconds, rawEnd + searchRadiusSec) - winStart;
            if (winDur >= 1.0)
            {
                try
                {
                    var blacks = await ffmpeg.DetectBlackIntervalsAsync(
                        filePath, winStart, winDur,
                        minDurationSeconds: blackMinDurSec,
                        accurateFrames: true,
                        ct: ct);
                    var silences = await ffmpeg.DetectSilenceIntervalsAsync(
                        filePath, winStart, winDur,
                        noiseDb: silenceNoiseDb,
                        minDurationSeconds: silenceMinDurSec,
                        ct: ct);
                    endSnap = SnapBoundaryToCut(rawEnd, isStartBoundary: false, searchRadiusSec, blacks, silences);
                }
                catch
                {
                    // Non-fatal: keep raw Chromaprint boundary
                }
            }
        }

        var snappedStart = Math.Clamp(startSnap.SnappedSeconds, 0, durationSeconds);
        var snappedEnd = Math.Clamp(endSnap.SnappedSeconds, 0, durationSeconds);

        // Safety guardrail: ensure snapped span stays physically plausible
        var minSpan = kind == SegmentKind.Intro ? MinimumIntroSeconds : MinimumCreditsSeconds;
        var maxSpan = kind == SegmentKind.Intro ? 180.0 : 240.0;
        var newSpan = snappedEnd - snappedStart;
        if (snappedEnd <= snappedStart || newSpan < minSpan || newSpan > maxSpan)
        {
            return (rawStart, rawEnd, null);
        }

        var parts = new List<string>(2);
        if (startSnap.Evidence != "none")
        {
            parts.Add($"start={startSnap.Evidence}({startSnap.DeltaSeconds:+0.00;-0.00;0.00}s)");
        }
        if (endSnap.Evidence != "none")
        {
            parts.Add($"end={endSnap.Evidence}({endSnap.DeltaSeconds:+0.00;-0.00;0.00}s)");
        }

        if (parts.Count == 0)
        {
            return (rawStart, rawEnd, null);
        }

        var note = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"snap:{string.Join(',', parts)}|raw={rawStart:0.00}-{rawEnd:0.00}");
        return (snappedStart, snappedEnd, note);
    }

    /// <summary>
    /// Pure algorithmic boundary snapper (unit-testable without FFmpeg).
    /// Prefers short scene-cut black transitions over audio silence valleys; returns rawSeconds untouched when
    /// no reliable cut exists within searchRadiusSeconds.
    /// </summary>
    public static BoundarySnapResult SnapBoundaryToCut(
        double rawSeconds,
        bool isStartBoundary,
        double searchRadiusSeconds,
        IReadOnlyList<BlackIntervalInfo> blackIntervals,
        IReadOnlyList<SilenceIntervalInfo> silenceIntervals)
    {
        var radius = Math.Clamp(searchRadiusSeconds, 0.5, 10.0);

        // 1. Evaluate scene-cut black intervals (ignore long > 4s dark scenes that are not transition cuts)
        double? bestBlackCut = null;
        var bestBlackDist = double.MaxValue;
        foreach (var b in blackIntervals)
        {
            if (b.DurationSeconds <= 0 || b.DurationSeconds > 4.0)
            {
                continue;
            }

            // For Start boundary, snapping to black Start catches the transition cleanly;
            // for End boundary, snapping to black End lands directly on the first frame of resumed content.
            var preferredEdge = isStartBoundary ? b.StartSeconds : b.EndSeconds;
            var alternateEdge = isStartBoundary ? b.EndSeconds : b.StartSeconds;

            var cut = Math.Abs(preferredEdge - rawSeconds) <= radius
                ? preferredEdge
                : Math.Abs(alternateEdge - rawSeconds) <= radius
                    ? alternateEdge
                    : (double?)null;

            if (cut.HasValue)
            {
                var dist = Math.Abs(cut.Value - rawSeconds);
                if (dist < bestBlackDist)
                {
                    bestBlackDist = dist;
                    bestBlackCut = cut.Value;
                }
            }
        }

        // 2. Evaluate audio silence valleys
        double? bestSilenceCut = null;
        var bestSilenceDist = double.MaxValue;
        foreach (var s in silenceIntervals)
        {
            if (s.DurationSeconds <= 0 || s.DurationSeconds > 6.0)
            {
                continue;
            }

            // Start boundary: align just before music starts (end of silence valley, preserving prior dialogue tail).
            // End boundary: align just before resumed dialogue (end of silence valley minus tiny 0.1s safety margin).
            var cut = isStartBoundary
                ? Math.Max(s.StartSeconds, s.EndSeconds - Math.Min(0.15, s.DurationSeconds * 0.25))
                : Math.Max(s.StartSeconds, s.EndSeconds - Math.Min(0.10, s.DurationSeconds * 0.25));

            var dist = Math.Abs(cut - rawSeconds);
            if (dist <= radius && dist < bestSilenceDist)
            {
                bestSilenceDist = dist;
                bestSilenceCut = cut;
            }
        }

        if (bestBlackCut.HasValue)
        {
            var corroboratedBySilence = bestSilenceCut.HasValue && Math.Abs(bestSilenceCut.Value - bestBlackCut.Value) <= 0.75;
            var delta = bestBlackCut.Value - rawSeconds;
            return new BoundarySnapResult(
                Math.Round(bestBlackCut.Value, 3),
                Math.Round(delta, 3),
                corroboratedBySilence ? "black+silence" : "black");
        }

        if (bestSilenceCut.HasValue)
        {
            var delta = bestSilenceCut.Value - rawSeconds;
            return new BoundarySnapResult(
                Math.Round(bestSilenceCut.Value, 3),
                Math.Round(delta, 3),
                "silence");
        }

        return new BoundarySnapResult(rawSeconds, 0, "none");
    }

    private static double ReadDoubleOption(
        IReadOnlyDictionary<string, string>? options,
        string key,
        double fallback,
        double min,
        double max)
    {
        if (options is not null &&
            options.TryGetValue(key, out var raw) &&
            double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            return Math.Clamp(parsed, min, max);
        }

        return fallback;
    }

    private static bool ReadBoolOption(
        IReadOnlyDictionary<string, string>? options,
        string key,
        bool fallback)
    {
        if (options is not null &&
            options.TryGetValue(key, out var raw) &&
            bool.TryParse(raw, out var parsed))
        {
            return parsed;
        }

        return fallback;
    }

    /// <summary>
    /// Pure algorithmic entry point (directly unit-testable without FFmpeg).
    /// When <paramref name="allowExtendedStitch"/> is true (used for Credits / OP-as-ED matching),
    /// detects special finale extended song edits (e.g. Verse 1 + inserted full-version Verse 2/bridge + Outro)
    /// by stitching a high-confidence shifted tail/head continuation from the same inverted-index shift set.
    /// </summary>
    public static SharedRegionMatch? FindSharedRegion(
        ReadOnlySpan<uint> lhs,
        ReadOnlySpan<uint> rhs,
        double minDurationSec = MinimumIntroSeconds,
        double maxDurationSec = MaximumIntroSeconds,
        bool allowExtendedStitch = false)
    {
        if (lhs.Length == 0 || rhs.Length == 0)
        {
            return null;
        }

        var shifts = DiscoverIndexShifts(lhs, rhs);
        var searchMinDur = allowExtendedStitch
            ? Math.Min(minDurationSec, ExtendedStitchMinExtensionSeconds)
            : minDurationSec;
        var shiftRuns = allowExtendedStitch ? new List<SharedRegionMatch>() : null;

        SharedRegionMatch? best = null;
        double bestLen = 0;

        foreach (var shift in shifts)
        {
            var contiguous = FindContiguousAtShift(lhs, rhs, shift, searchMinDur, maxDurationSec);
            if (contiguous is null)
            {
                continue;
            }

            shiftRuns?.Add(contiguous.Value);

            var len = contiguous.Value.LhsEndSeconds - contiguous.Value.LhsStartSeconds;
            if (len >= minDurationSec && len <= maxDurationSec && len > bestLen)
            {
                bestLen = len;
                best = contiguous;
            }
        }

        if (best is null || !allowExtendedStitch || shiftRuns is null || shiftRuns.Count < 2)
        {
            return best;
        }

        var maxStitchedDur = Math.Min(
            lhs.Length * FFmpegMediaProbeService.ChromaprintSampleDuration,
            Math.Max(maxDurationSec, ExtendedStitchMaxCombinedSeconds));
        return TryStitchExtendedMatch(best.Value, shiftRuns, Math.Min(maxStitchedDur, ExtendedStitchMaxCombinedSeconds))
               ?? best;
    }

    private static SharedRegionMatch? TryStitchExtendedMatch(
        SharedRegionMatch primary,
        IReadOnlyList<SharedRegionMatch> candidateRuns,
        double maxCombinedSeconds)
    {
        SharedRegionMatch? bestExt = null;
        double bestExtConf = 0;
        double bestExtDur = 0;

        foreach (var candidate in candidateRuns)
        {
            var extDur = candidate.LhsEndSeconds - candidate.LhsStartSeconds;
            if (extDur < ExtendedStitchMinExtensionSeconds ||
                candidate.Confidence < ExtendedStitchMinConfidence)
            {
                continue;
            }

            var (first, second) = primary.LhsStartSeconds <= candidate.LhsStartSeconds
                ? (primary, candidate)
                : (candidate, primary);

            var lhsGap = second.LhsStartSeconds - first.LhsEndSeconds;
            if (lhsGap < ExtendedStitchMinGapSeconds || lhsGap > ExtendedStitchMaxGapSeconds)
            {
                continue;
            }

            var insertedSec = (second.LhsStartSeconds - first.LhsStartSeconds) -
                              (second.RhsStartSeconds - first.RhsStartSeconds);
            if (insertedSec < ExtendedStitchMinInsertedSeconds || insertedSec > ExtendedStitchMaxInsertedSeconds)
            {
                continue;
            }

            var firstRhsDur = first.RhsEndSeconds - first.RhsStartSeconds;
            if (second.RhsEndSeconds < first.RhsEndSeconds + ExtendedStitchMinRhsProgressionSeconds ||
                first.RhsStartSeconds > second.RhsStartSeconds - ExtendedStitchMinRhsProgressionSeconds ||
                second.RhsStartSeconds > first.RhsEndSeconds + ExtendedStitchMaxRhsJumpGapSeconds ||
                second.RhsStartSeconds < first.RhsStartSeconds + firstRhsDur * ExtendedStitchMinRhsStartFraction)
            {
                continue;
            }

            var combinedDur = second.LhsEndSeconds - first.LhsStartSeconds;
            if (combinedDur > maxCombinedSeconds)
            {
                continue;
            }

            // Prefer the exact sample-aligned shift (highest bit similarity); break ties within 0.02 by longer extension.
            var better = bestExt is null ||
                         candidate.Confidence > bestExtConf + 0.02 ||
                         (Math.Abs(candidate.Confidence - bestExtConf) <= 0.02 && extDur > bestExtDur);
            if (better)
            {
                bestExt = candidate;
                bestExtConf = candidate.Confidence;
                bestExtDur = extDur;
            }
        }

        if (bestExt is null)
        {
            return null;
        }

        var (head, tail) = primary.LhsStartSeconds <= bestExt.Value.LhsStartSeconds
            ? (primary, bestExt.Value)
            : (bestExt.Value, primary);
        var primaryDur = primary.LhsEndSeconds - primary.LhsStartSeconds;
        var weightedConf = Math.Clamp(
            Math.Round((primary.Confidence * primaryDur + bestExt.Value.Confidence * bestExtDur) / Math.Max(1.0, primaryDur + bestExtDur), 3),
            0.75,
            0.97);

        return new SharedRegionMatch(
            head.LhsStartSeconds,
            tail.LhsEndSeconds,
            head.RhsStartSeconds,
            tail.RhsEndSeconds,
            weightedConf,
            IsExtendedStitch: true);
    }

    private static HashSet<int> DiscoverIndexShifts(ReadOnlySpan<uint> lhs, ReadOnlySpan<uint> rhs)
    {
        var lhsIndex = new Dictionary<uint, int>(lhs.Length);
        for (var i = 0; i < lhs.Length; i++)
        {
            lhsIndex[lhs[i]] = i;
        }

        var rhsIndex = new Dictionary<uint, int>(rhs.Length);
        for (var i = 0; i < rhs.Length; i++)
        {
            rhsIndex[rhs[i]] = i;
        }

        var shifts = new HashSet<int>();
        foreach (var (point, lhsPos) in lhsIndex)
        {
            for (var delta = -InvertedIndexShift; delta <= InvertedIndexShift; delta++)
            {
                var modified = unchecked((uint)(point + delta));
                if (rhsIndex.TryGetValue(modified, out var rhsPos))
                {
                    shifts.Add(rhsPos - lhsPos);
                }
            }
        }

        return shifts;
    }

    private static SharedRegionMatch? FindContiguousAtShift(
        ReadOnlySpan<uint> lhs,
        ReadOnlySpan<uint> rhs,
        int shift,
        double minDurationSec,
        double maxDurationSec)
    {
        var leftOffset = shift < 0 ? -shift : 0;
        var rightOffset = shift > 0 ? shift : 0;
        var upperLimit = Math.Min(lhs.Length - leftOffset, rhs.Length - rightOffset);
        if (upperLimit <= 0)
        {
            return null;
        }

        var runs = new List<(int Start, int End, int MatchedPoints, int TotalBitDiff)>();

        for (var i = 0; i < upperLimit; i++)
        {
            var lhsPos = i + leftOffset;
            var rhsPos = i + rightOffset;
            var diffBits = BitOperations.PopCount(lhs[lhsPos] ^ rhs[rhsPos]);
            if (diffBits > MaxPointBitDifferences)
            {
                continue;
            }

            if (runs.Count > 0 &&
                (lhsPos - runs[^1].End) * FFmpegMediaProbeService.ChromaprintSampleDuration <= MaximumTimeSkipSeconds)
            {
                var prev = runs[^1];
                runs[^1] = (prev.Start, lhsPos, prev.MatchedPoints + 1, prev.TotalBitDiff + diffBits);
            }
            else
            {
                runs.Add((lhsPos, lhsPos, 1, diffBits));
            }
        }

        if (runs.Count == 0)
        {
            return null;
        }

        // Bridge adjacent runs (matching intro-skipper BridgeMinimumRunDuration=8.0s, gap<=0.5*shorter)
        var bridged = true;
        while (bridged && runs.Count > 1)
        {
            bridged = false;
            for (var i = 0; i < runs.Count - 1; i++)
            {
                var left = runs[i];
                var right = runs[i + 1];
                var leftDur = (left.End - left.Start) * FFmpegMediaProbeService.ChromaprintSampleDuration;
                var rightDur = (right.End - right.Start) * FFmpegMediaProbeService.ChromaprintSampleDuration;
                var shorter = Math.Min(leftDur, rightDur);
                var gap = (right.Start - left.End) * FFmpegMediaProbeService.ChromaprintSampleDuration;
                var combinedDur = (right.End - left.Start) * FFmpegMediaProbeService.ChromaprintSampleDuration;

                if (shorter >= BridgeMinimumRunSeconds &&
                    gap <= shorter * BridgeMaximumGapShare &&
                    combinedDur <= maxDurationSec)
                {
                    runs[i] = (left.Start, right.End, left.MatchedPoints + right.MatchedPoints, left.TotalBitDiff + right.TotalBitDiff);
                    runs.RemoveAt(i + 1);
                    bridged = true;
                    break;
                }
            }
        }

        var bestRun = runs
            .Select(r => (Run: r, Duration: (r.End - r.Start) * FFmpegMediaProbeService.ChromaprintSampleDuration))
            .Where(x => x.Duration >= minDurationSec && x.Duration <= maxDurationSec)
            .OrderByDescending(x => x.Duration)
            .FirstOrDefault();

        if (bestRun.Duration < minDurationSec)
        {
            return null;
        }

        var posShift = rightOffset - leftOffset;
        var lhsStart = bestRun.Run.Start * FFmpegMediaProbeService.ChromaprintSampleDuration;
        var lhsEnd = bestRun.Run.End * FFmpegMediaProbeService.ChromaprintSampleDuration;
        var rhsStart = (bestRun.Run.Start + posShift) * FFmpegMediaProbeService.ChromaprintSampleDuration;
        var rhsEnd = (bestRun.Run.End + posShift) * FFmpegMediaProbeService.ChromaprintSampleDuration;

        var avgBitSimilarity = 1.0 - ((double)bestRun.Run.TotalBitDiff / (Math.Max(1, bestRun.Run.MatchedPoints) * 32.0));
        var confidence = Math.Clamp(Math.Round(avgBitSimilarity, 3), 0.75, 0.97);

        return new SharedRegionMatch(lhsStart, lhsEnd, rhsStart, rhsEnd, confidence);
    }
}

// ============================================================================
// 3. Keyframe Credits Visual & Card Analyzer (Ported KeyframeScan + CardRunFinder)
// ============================================================================

public sealed class KeyframeCreditsAnalyzer(FFmpegMediaProbeService ffmpeg) : ISegmentAnalyzer
{
    public const string Version = "1.1.0";
    public const double MinimumCreditsSeconds = 25.0;
    public const double MaximumRunGapSeconds = 15.0;
    public const double MaximumBlackGapSeconds = 8.0;
    public const double MinimumBlackCoverageRatio = 0.60;
    public const double MaximumTailAfterCreditsSeconds = 45.0;
    public const double StrongFinaleRollMinSpanSeconds = 55.0;
    public const double StrongFinaleRollMinBlackSeconds = 35.0;
    public const double StrongFinaleRollMinCoverageRatio = 0.65;
    public const double StrongFinaleRollMaxTailSeconds = 135.0;

    public string PluginId => "analyzer.keyframe";
    public int ExecutionOrder => 30;
    public IReadOnlyList<SegmentKind> SupportedKinds { get; } = [SegmentKind.Credits];

    public async Task<IReadOnlyList<SegmentCandidate>> AnalyzeBatchAsync(
        AnalysisBatchContext context,
        CancellationToken ct = default)
    {
        var results = new List<SegmentCandidate>();

        foreach (var file in context.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (file.DurationMs <= 0)
            {
                continue;
            }

            // Skip expensive video decode if chapter already resolved Credits
            if (context.ExistingSegmentsByFile.TryGetValue(file.MediaFileId, out var existing) &&
                existing.Any(s => s.Kind == SegmentKind.Credits && s.Provenance.OriginKind >= SegmentOriginKind.LocalAnalysis))
            {
                continue;
            }

            var durSec = file.DurationMs / 1000.0;
            var windowDur = file.MediaKind == MediaKind.Movie ? Math.Min(900.0, durSec * 0.25) : Math.Min(300.0, durSec * 0.25);
            var windowStart = Math.Max(0, durSec - windowDur);

            var pages = await ffmpeg.ScanKeyframeVisualStatsAsync(file.CanonicalPath, windowStart, durSec - windowStart, ct: ct);
            var detected = DetectCreditsFromKeyframePages(pages, durSec, file.MediaKind);
            if (detected is not null)
            {
                results.Add(new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = detected.Value.StartSeconds,
                    EndSeconds = detected.Value.EndSeconds,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.LocalAnalysis,
                        ProviderId = detected.Value.ProviderId,
                        Confidence = detected.Value.Confidence,
                        AnalyzerVersion = Version
                    }
                });
                continue;
            }

            // Contiguous high-density black-interval fallback (never bridges isolated fades across plot)
            var blackIntervals = await ffmpeg.DetectBlackIntervalsAsync(file.CanonicalPath, windowStart, durSec - windowStart, ct: ct);
            var blackDetected = DetectCreditsFromBlackIntervals(blackIntervals, durSec, file.MediaKind);
            if (blackDetected is not null)
            {
                results.Add(new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId,
                    Kind = SegmentKind.Credits,
                    StartSeconds = blackDetected.Value.StartSeconds,
                    EndSeconds = blackDetected.Value.EndSeconds,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.LocalAnalysis,
                        ProviderId = blackDetected.Value.ProviderId,
                        Confidence = blackDetected.Value.Confidence,
                        AnalyzerVersion = Version
                    }
                });
            }
        }

        return results;
    }

    public static double GetMaxCreditsSpanSeconds(double fileDurationSeconds, MediaKind mediaKind)
    {
        if (mediaKind == MediaKind.Movie)
        {
            return Math.Min(600.0, fileDurationSeconds * 0.22);
        }

        return Math.Min(180.0, fileDurationSeconds * 0.16);
    }

    public static (double StartSeconds, double EndSeconds, string ProviderId, double Confidence)? DetectCreditsFromBlackIntervals(
        IReadOnlyList<BlackIntervalInfo> blackIntervals,
        double fileDurationSeconds,
        MediaKind mediaKind = MediaKind.Episode)
    {
        if (blackIntervals.Count == 0 || fileDurationSeconds < 60.0)
        {
            return null;
        }

        var earliestAllowed = fileDurationSeconds >= 300.0 ? fileDurationSeconds * 0.65 : fileDurationSeconds * 0.50;
        var valid = blackIntervals
            .Where(b => b.DurationSeconds >= 0.4 && b.EndSeconds > b.StartSeconds && b.StartSeconds >= earliestAllowed)
            .OrderBy(b => b.StartSeconds)
            .ToList();

        if (valid.Count == 0)
        {
            return null;
        }

        // Group adjacent black intervals into dense contiguous clusters instead of blindly bridging first..last
        var clusters = new List<(double Start, double End, double BlackDuration)>();
        var curStart = valid[0].StartSeconds;
        var curEnd = valid[0].EndSeconds;
        var curBlack = valid[0].DurationSeconds;

        for (var i = 1; i < valid.Count; i++)
        {
            var next = valid[i];
            if (next.StartSeconds - curEnd <= MaximumBlackGapSeconds)
            {
                curEnd = Math.Max(curEnd, next.EndSeconds);
                curBlack += next.DurationSeconds;
            }
            else
            {
                clusters.Add((curStart, curEnd, curBlack));
                curStart = next.StartSeconds;
                curEnd = next.EndSeconds;
                curBlack = next.DurationSeconds;
            }
        }
        clusters.Add((curStart, curEnd, curBlack));

        var maxCreditsSpan = GetMaxCreditsSpanSeconds(fileDurationSeconds, mediaKind);

        for (var i = clusters.Count - 1; i >= 0; i--)
        {
            var cluster = clusters[i];
            var tailAfter = fileDurationSeconds - cluster.End;
            var endSec = tailAfter <= 15.0 ? fileDurationSeconds : cluster.End;
            var span = endSec - cluster.Start;
            if (span < MinimumCreditsSeconds || span > maxCreditsSpan)
            {
                continue;
            }

            var coverage = cluster.BlackDuration / Math.Max(1.0, span);
            var isStrongFinaleRoll =
                fileDurationSeconds >= 1200.0 &&
                span >= StrongFinaleRollMinSpanSeconds &&
                cluster.BlackDuration >= StrongFinaleRollMinBlackSeconds &&
                coverage >= StrongFinaleRollMinCoverageRatio;
            var effectiveMaxTail = isStrongFinaleRoll
                ? StrongFinaleRollMaxTailSeconds
                : MaximumTailAfterCreditsSeconds;

            if (tailAfter > effectiveMaxTail)
            {
                continue;
            }

            if (cluster.BlackDuration >= 15.0 && coverage >= MinimumBlackCoverageRatio)
            {
                return (cluster.Start, endSec, "analyzer.keyframe_roll", 0.78);
            }
        }

        return null;
    }

    public static (double StartSeconds, double EndSeconds, string ProviderId, double Confidence)? DetectCreditsFromKeyframePages(
        IReadOnlyList<KeyframeVisualPage> pages,
        double fileDurationSeconds,
        MediaKind mediaKind = MediaKind.Episode)
    {
        if (pages.Count < 3 || fileDurationSeconds < 60.0)
        {
            return null;
        }

        var maxCreditsSpan = GetMaxCreditsSpanSeconds(fileDurationSeconds, mediaKind);
        var defaultMaxTail = mediaKind == MediaKind.Movie ? 120.0 : 65.0;

        // Pass A: Scrolling / Black-background lettered credits (collect all contiguous runs so a stray dark frame
        // in a post-ED epilogue never overwrites a genuine 60-90s finale black-background staff roll).
        var rollRuns = new List<(int StartIdx, int EndIdx, int LetteredCount)>();
        int? rollStartIdx = null;
        int rollEndIdx = -1;
        var letteredCount = 0;

        for (var i = 0; i < pages.Count; i++)
        {
            var p = pages[i];
            var isRollCandidate = (p.BlackPercentage >= 70 && p.IsLettered && p.Saturation < 25.0) || p.IsRollPage;
            if (isRollCandidate)
            {
                if (rollStartIdx is null)
                {
                    rollStartIdx = i;
                    letteredCount = 1;
                }
                else if (p.TimeSeconds - pages[rollEndIdx].TimeSeconds <= MaximumRunGapSeconds)
                {
                    letteredCount++;
                }
                else
                {
                    rollRuns.Add((rollStartIdx.Value, rollEndIdx, letteredCount));
                    rollStartIdx = i;
                    letteredCount = 1;
                }

                rollEndIdx = i;
            }
        }

        if (rollStartIdx is not null)
        {
            rollRuns.Add((rollStartIdx.Value, rollEndIdx, letteredCount));
        }

        for (var r = rollRuns.Count - 1; r >= 0; r--)
        {
            var run = rollRuns[r];
            if (run.EndIdx <= run.StartIdx || run.LetteredCount < 3)
            {
                continue;
            }

            var spanPages = run.EndIdx - run.StartIdx + 1;
            var startSec = pages[run.StartIdx].TimeSeconds;
            var endSec = pages[run.EndIdx].TimeSeconds;
            if (fileDurationSeconds - endSec <= 15.0)
            {
                endSec = fileDurationSeconds;
            }

            var span = endSec - startSec;
            var tailAfter = fileDurationSeconds - endSec;
            var isStrongFinaleRoll =
                fileDurationSeconds >= 1200.0 &&
                span >= StrongFinaleRollMinSpanSeconds &&
                run.LetteredCount >= 6 &&
                run.LetteredCount * 3 >= spanPages * 2;
            var effectiveMaxTail = isStrongFinaleRoll
                ? Math.Max(defaultMaxTail, StrongFinaleRollMaxTailSeconds)
                : defaultMaxTail;

            if (span >= MinimumCreditsSeconds &&
                span <= maxCreditsSpan &&
                tailAfter <= effectiveMaxTail &&
                run.LetteredCount * 2 >= spanPages)
            {
                return (startSec, endSec, "analyzer.keyframe_roll", 0.88);
            }
        }

        // Pass B: Non-black styled credit cards (CardRunFinder)
        int? cardStartIdx = null;
        int cardEndIdx = -1;
        var cardPages = 0;

        for (var i = 0; i < pages.Count; i++)
        {
            var p = pages[i];
            if (p.IsCardLike)
            {
                if (cardStartIdx is null || p.TimeSeconds - pages[cardEndIdx].TimeSeconds > MaximumRunGapSeconds)
                {
                    cardStartIdx = i;
                    cardPages = 1;
                }
                else
                {
                    cardPages++;
                }

                cardEndIdx = i;
            }
        }

        if (cardStartIdx is not null && cardEndIdx > cardStartIdx.Value && cardPages >= 3)
        {
            var spanCount = cardEndIdx - cardStartIdx.Value + 1;
            var startSec = pages[cardStartIdx.Value].TimeSeconds;
            var endSec = pages[cardEndIdx].TimeSeconds;
            if (fileDurationSeconds - endSec <= 15.0)
            {
                endSec = fileDurationSeconds;
            }

            var span = endSec - startSec;
            if (span >= MinimumCreditsSeconds &&
                span <= maxCreditsSpan &&
                (fileDurationSeconds - endSec) <= defaultMaxTail &&
                (double)cardPages / spanCount >= 0.5)
            {
                return (startSec, endSec, "analyzer.keyframe_card", 0.84);
            }
        }

        return null;
    }
}

// ============================================================================
// 4. Subtitle Cue Analyzer (Ported CJK + Multilingual Recap & Preview Regex)
// ============================================================================

public sealed partial class SubtitleCueAnalyzer(FFmpegMediaProbeService ffmpeg) : ISegmentAnalyzer
{
    public const string Version = "1.1.0";
    public const double MinimumRecapSeconds = 15.0;
    public const double MaximumRecapSeconds = 120.0;
    public const double MaximumSeriesRecapSeconds = 180.0;
    public const double MinimumRecapEndingBlackSeconds = 1.5;
    public const double RecapBlackScanExtensionSeconds = 2.0;
    public const double DefaultFallbackRecapSpanSeconds = 45.0;
    public const double MinimumPreviewSeconds = 3.0;
    public const double MaximumPreviewSeconds = 90.0;

    public string PluginId => "analyzer.subtitle_cjk";
    public int ExecutionOrder => 40;
    public IReadOnlyList<SegmentKind> SupportedKinds { get; } = [SegmentKind.Recap, SegmentKind.Preview];

    public async Task<IReadOnlyList<SegmentCandidate>> AnalyzeBatchAsync(
        AnalysisBatchContext context,
        CancellationToken ct = default)
    {
        var results = new List<SegmentCandidate>();

        foreach (var file in context.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (file.DurationMs <= 0)
            {
                continue;
            }

            var cues = await ffmpeg.ExtractSubtitleCuesAsync(file.CanonicalPath, ct);
            if (cues.Count == 0)
            {
                continue;
            }

            double? existingIntroStart = null;
            if (context.ExistingSegmentsByFile.TryGetValue(file.MediaFileId, out var existingSegs))
            {
                var intro = existingSegs
                    .Where(s => s.Kind == SegmentKind.Intro)
                    .OrderBy(s => s.StartSeconds)
                    .FirstOrDefault();
                existingIntroStart = intro?.StartSeconds;
            }

            IReadOnlyList<EmbeddedChapterInfo>? chapters = null;
            IReadOnlyList<BlackIntervalInfo>? recapBlacks = null;

            var durSec = file.DurationMs / 1000.0;
            var recapWindowEnd = Math.Min(durSec * 0.25, 600.0);
            var recapCue = cues
                .Where(c => c.StartSeconds >= 0 && c.StartSeconds < recapWindowEnd)
                .FirstOrDefault(c => SubtitleRecapRegex().IsMatch(c.CleanText));

            if (recapCue is not null && File.Exists(file.CanonicalPath))
            {
                var probe = await ffmpeg.ProbeDurationAndChaptersAsync(file.CanonicalPath, ct);
                chapters = probe?.Chapters;

                var (_, earliestEnd, latestEnd) = ComputeRecapSearchBounds(recapCue.StartSeconds, durSec, existingIntroStart);
                if (latestEnd >= earliestEnd &&
                    (chapters is null || !chapters.Any(ch => ch.StartSeconds >= earliestEnd && ch.StartSeconds <= latestEnd)))
                {
                    // Upstream PR #1199: scan from cue range and extend RecapBlackScanExtensionSeconds (2.0s)
                    // past latestEnd (capped at file duration) so a black fade into an Intro counts whole.
                    var scanStart = Math.Max(0.0, earliestEnd - 1.0);
                    var scanEnd = Math.Min(durSec, latestEnd + RecapBlackScanExtensionSeconds);
                    if (scanEnd - scanStart >= 1.0)
                    {
                        try
                        {
                            recapBlacks = await ffmpeg.DetectBlackIntervalsAsync(
                                file.CanonicalPath,
                                scanStart,
                                scanEnd - scanStart,
                                minDurationSeconds: 0.4,
                                accurateFrames: true,
                                ct: ct);
                        }
                        catch
                        {
                            // Non-fatal: fall back to Intro boundary / conservative span
                        }
                    }
                }
            }

            results.AddRange(MatchCues(
                file.MediaFileId,
                file.DurationMs,
                cues,
                chapters,
                recapBlacks,
                existingIntroStart));
        }

        return results;
    }

    public static (double RecapStart, double EarliestEnd, double LatestEnd) ComputeRecapSearchBounds(
        double cueStartSeconds,
        double fileDurationSeconds,
        double? existingIntroStartSeconds = null)
    {
        var recapStart = cueStartSeconds <= 5.0 ? 0.0 : cueStartSeconds;
        var earliestEnd = cueStartSeconds + MinimumRecapSeconds;
        var maxRecapSpan = fileDurationSeconds >= 2200.0 ? MaximumSeriesRecapSeconds : MaximumRecapSeconds;

        // Upstream PR #1199: measure maximum recap duration relative to cueStart (not 0:00), and ignore any
        // opening title sequence (Intro) that started at or before the recap cue.
        var latestEnd = Math.Min(fileDurationSeconds, cueStartSeconds + maxRecapSpan);
        if (existingIntroStartSeconds.HasValue && existingIntroStartSeconds.Value > cueStartSeconds + 1.0)
        {
            latestEnd = Math.Min(latestEnd, existingIntroStartSeconds.Value);
        }

        return (recapStart, earliestEnd, latestEnd);
    }

    public static double? ResolveRecapEndSeconds(
        double cueStartSeconds,
        double fileDurationSeconds,
        IReadOnlyList<EmbeddedChapterInfo>? chapters = null,
        IReadOnlyList<BlackIntervalInfo>? blackIntervals = null,
        double? existingIntroStartSeconds = null)
    {
        var (recapStart, earliestEnd, latestEnd) = ComputeRecapSearchBounds(
            cueStartSeconds,
            fileDurationSeconds,
            existingIntroStartSeconds);

        if (latestEnd < earliestEnd)
        {
            return null;
        }

        // 1. Prefer exact embedded chapter boundary after the cue
        if (chapters is { Count: > 0 })
        {
            var chapterMark = chapters
                .Select(c => c.StartSeconds)
                .Where(t => t >= earliestEnd && t <= latestEnd)
                .OrderBy(t => t)
                .FirstOrDefault();
            if (chapterMark >= earliestEnd)
            {
                return Math.Round(chapterMark, 3);
            }
        }

        var introFollowsCue = existingIntroStartSeconds.HasValue &&
                              existingIntroStartSeconds.Value >= earliestEnd &&
                              existingIntroStartSeconds.Value <= latestEnd + 0.5;

        // 2. First qualifying ending black run starting at or before latestEnd (including runs that fade into Intro)
        if (blackIntervals is not null)
        {
            foreach (var b in blackIntervals.OrderBy(x => x.StartSeconds))
            {
                if (b.StartSeconds < earliestEnd || b.StartSeconds > latestEnd)
                {
                    continue;
                }

                if (b.DurationSeconds >= MinimumRecapEndingBlackSeconds)
                {
                    return Math.Round(b.StartSeconds, 3);
                }

                // Short fade (>= 0.5s) landing right at the start of an ensuing Intro
                if (introFollowsCue &&
                    b.DurationSeconds >= 0.5 &&
                    b.EndSeconds >= existingIntroStartSeconds!.Value - 0.5)
                {
                    return Math.Round(b.StartSeconds, 3);
                }
            }

            if (introFollowsCue)
            {
                return Math.Round(existingIntroStartSeconds!.Value, 3);
            }

            // Black scan completed with no qualifying transition and no adjacent Intro -> fall back only if conservative window fits
            var scannedFallback = Math.Min(latestEnd, cueStartSeconds + DefaultFallbackRecapSpanSeconds);
            return scannedFallback - recapStart >= MinimumRecapSeconds ? Math.Round(scannedFallback, 3) : null;
        }

        // 3. Offline / pure unit-test fallback (no black-interval scan executed)
        if (introFollowsCue)
        {
            return Math.Round(existingIntroStartSeconds!.Value, 3);
        }

        var estEnd = Math.Min(latestEnd, cueStartSeconds + DefaultFallbackRecapSpanSeconds);
        return estEnd - recapStart >= MinimumRecapSeconds ? Math.Round(estEnd, 3) : null;
    }

    public static IReadOnlyList<SegmentCandidate> MatchCues(
        Guid mediaFileId,
        long durationMs,
        IReadOnlyList<SubtitleCueInfo> cues,
        IReadOnlyList<EmbeddedChapterInfo>? chapters = null,
        IReadOnlyList<BlackIntervalInfo>? blackIntervals = null,
        double? existingIntroStartSeconds = null)
    {
        var output = new List<SegmentCandidate>();
        var durSec = durationMs / 1000.0;
        var recapWindowEnd = Math.Min(durSec * 0.25, 600.0);

        // 1. Recap: earliest matching cue in opening window
        var recapCue = cues
            .Where(c => c.StartSeconds >= 0 && c.StartSeconds < recapWindowEnd)
            .FirstOrDefault(c => SubtitleRecapRegex().IsMatch(c.CleanText));

        if (recapCue is not null)
        {
            var recapStart = recapCue.StartSeconds <= 5.0 ? 0.0 : recapCue.StartSeconds;
            var resolvedEnd = ResolveRecapEndSeconds(
                recapCue.StartSeconds,
                durSec,
                chapters,
                blackIntervals,
                existingIntroStartSeconds);

            if (resolvedEnd.HasValue && resolvedEnd.Value - recapStart >= MinimumRecapSeconds)
            {
                output.Add(new SegmentCandidate
                {
                    MediaFileId = mediaFileId,
                    Kind = SegmentKind.Recap,
                    StartSeconds = recapStart,
                    EndSeconds = resolvedEnd.Value,
                    DurationMs = durationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.LocalAnalysis,
                        ProviderId = "analyzer.subtitle_cjk",
                        Confidence = 0.86,
                        AnalyzerVersion = Version,
                        UpstreamReference = recapCue.CleanText
                    }
                });
            }
        }

        // 2. Preview: latest matching cue in [durSec - MaximumPreviewSeconds, durSec)
        var previewCue = cues
            .Where(c => c.StartSeconds >= Math.Max(0, durSec - MaximumPreviewSeconds) && c.StartSeconds < durSec)
            .OrderByDescending(c => c.StartSeconds)
            .FirstOrDefault(c => SubtitlePreviewRegex().IsMatch(c.CleanText));

        if (previewCue is not null && (durSec - previewCue.StartSeconds) >= MinimumPreviewSeconds)
        {
            output.Add(new SegmentCandidate
            {
                MediaFileId = mediaFileId,
                Kind = SegmentKind.Preview,
                StartSeconds = previewCue.StartSeconds,
                EndSeconds = durSec,
                DurationMs = durationMs,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.LocalAnalysis,
                    ProviderId = "analyzer.subtitle_cjk",
                    Confidence = 0.92,
                    AnalyzerVersion = Version,
                    UpstreamReference = previewCue.CleanText
                }
            });
        }

        return output;
    }

    [GeneratedRegex(@"\bpreviously\s+on|^\W*(?:zuvor\s+bei|zuletzt\s+bei|was\s+bisher\s+geschah|bisher\s+bei|anteriormente|previamente|précédemment|wat\s+voorafging)|episodio?\s+precedent[ei]|^\W*前回までは|前情提要|지난\s*이야기\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    public static partial Regex SubtitleRecapRegex();

    [GeneratedRegex(@"\b(?:here(?:'|’)?s|now)\s+the\s+preview\b|^[^A-Za-z0-9\u00C0-\u024F\u3040-\u30FF\u4E00-\u9FFF\uAC00-\uD7A3]*(?:\[[^\]]*\]|\([^)]*\)|（[^）]*）|【[^】]*】|[^\s:：]+[:：])?\s*(?:next\s+time\b|(?:次回予告|下[集回][預预]告|다음\s*(?:화|이야기)\s*예고)(?=$|[\s:：!！?？…。「『【\]）】\-—~～,，、.]|第))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    public static partial Regex SubtitlePreviewRegex();
}

// ============================================================================
// 5. Anime Preview Deriver (Ported from AnimePreviewDeriver)
// ============================================================================

public sealed class AnimePreviewDeriverAnalyzer : ISegmentAnalyzer
{
    public const string Version = "1.1.0";
    public string PluginId => "analyzer.derived_preview";
    public int ExecutionOrder => 50;
    public IReadOnlyList<SegmentKind> SupportedKinds { get; } = [SegmentKind.Preview];

    public Task<IReadOnlyList<SegmentCandidate>> AnalyzeBatchAsync(
        AnalysisBatchContext context,
        CancellationToken ct = default)
    {
        // Disabled by default: blind post-credits tail guessing mislabels C-part story scenes / epilogues
        // (very common in anime like Re:Zero) as Previews. Preview segments should come from real evidence
        // (embedded chapters, CJK/multilingual subtitle cues, central registry, or manual verification)
        // unless explicitly opted in via context.Options["enableDerivedPreview"] = "true".
        if (!context.Options.TryGetValue("enableDerivedPreview", out var optIn) ||
            !optIn.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<IReadOnlyList<SegmentCandidate>>([]);
        }

        if (context.Series is { IsAnime: false })
        {
            return Task.FromResult<IReadOnlyList<SegmentCandidate>>([]);
        }

        var results = new List<SegmentCandidate>();
        foreach (var file in context.Files)
        {
            if (file.DurationMs <= 0 ||
                !context.ExistingSegmentsByFile.TryGetValue(file.MediaFileId, out var existing))
            {
                continue;
            }

            if (existing.Any(s => s.Kind == SegmentKind.Preview))
            {
                continue;
            }

            var credits = existing
                .Where(s => s.Kind == SegmentKind.Credits)
                .OrderByDescending(s => s.EndSeconds)
                .FirstOrDefault();

            if (credits is null || (credits.EndSeconds - credits.StartSeconds) < 25.0)
            {
                continue;
            }

            var durSec = file.DurationMs / 1000.0;
            var tail = durSec - credits.EndSeconds;
            if (tail is >= 3.0 and <= 60.0)
            {
                results.Add(new SegmentCandidate
                {
                    MediaFileId = file.MediaFileId,
                    Kind = SegmentKind.Preview,
                    StartSeconds = credits.EndSeconds,
                    EndSeconds = durSec,
                    DurationMs = file.DurationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.LocalAnalysis,
                        ProviderId = "analyzer.derived_preview",
                        Confidence = 0.72,
                        AnalyzerVersion = Version
                    }
                });
            }
        }

        return Task.FromResult<IReadOnlyList<SegmentCandidate>>(results);
    }
}
