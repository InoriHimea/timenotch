// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Globalization;
using System.Text.RegularExpressions;
using TimeNotch.Contracts.Models;

namespace TimeNotch.Core.Arbitration;

public sealed record ArbitrationSourceOption(
    Guid CandidateId,
    SegmentKind Kind,
    string ProviderId,
    string DisplayName,
    string Badge,
    SegmentOriginKind OriginKind,
    double StartSeconds,
    double EndSeconds,
    double DurationSeconds,
    double Confidence,
    bool IsCurrentWinner,
    double? DeltaStartSeconds,
    double? DeltaEndSeconds,
    string? Note);

public sealed record DoubleCreditsPlan(
    double Part1StartSeconds,
    double Part1EndSeconds,
    double Part2StartSeconds,
    double Part2EndSeconds,
    double FullStartSeconds,
    double FullEndSeconds,
    double SplitPointSeconds,
    string SplitEvidence,
    string DetectionSummary,
    string Part1SourceLabel,
    string Part2SourceLabel);

public sealed record KindArbitrationAdvisory(
    SegmentKind Kind,
    bool NeedsManualArbitration,
    bool HasCrossSourceMismatch,
    string? ReasonSummary,
    IReadOnlyList<ArbitrationSourceOption> CredibleSources,
    DoubleCreditsPlan? DoubleCreditsPlan);

public static partial class ArbitrationAdvisoryBuilder
{
    public const double DoubleCreditsMinCombinedSpanSeconds = 95.0;
    public const double DoubleCreditsMaxCombinedSpanSeconds = 260.0;
    public const double DoubleCreditsMinPartSpanSeconds = 20.0;
    public const double DoubleCreditsMinLeadDivergenceSeconds = 25.0;
    public const double DoubleCreditsMaxAdjacentGapSeconds = 20.0;
    public const double DoubleCreditsMaxAdjacentOverlapSeconds = 15.0;

    [GeneratedRegex(@"double-ed-split=(\d+(?:\.\d+)?)-(\d+(?:\.\d+)?)(?:\(([^)]+)\))?", RegexOptions.CultureInvariant)]
    private static partial Regex SplitNoteRegex();

    public static string FormatSplitTag(double transitionStartSec, double transitionEndSec, string evidence) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"double-ed-split={transitionStartSec:0.00}-{transitionEndSec:0.00}({evidence})");

    public static (double TransitionStartSeconds, double TransitionEndSeconds, string Evidence)? TryParseSplitTag(string? upstreamReference)
    {
        if (string.IsNullOrWhiteSpace(upstreamReference))
        {
            return null;
        }

        var m = SplitNoteRegex().Match(upstreamReference);
        if (!m.Success ||
            !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var start) ||
            !double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var end) ||
            end < start)
        {
            return null;
        }

        var evidence = m.Groups[3].Success && !string.IsNullOrWhiteSpace(m.Groups[3].Value)
            ? m.Groups[3].Value
            : "transition";
        return (start, end, evidence);
    }

    public static bool IsCredibleSource(SegmentCandidate candidate)
    {
        if (candidate.EndSeconds <= candidate.StartSeconds || candidate.EndSeconds - candidate.StartSeconds < 3.0)
        {
            return false;
        }

        return candidate.Provenance.OriginKind switch
        {
            SegmentOriginKind.ManualUser => true,
            SegmentOriginKind.CentralRegistry => true,
            SegmentOriginKind.LocalAnalysis => candidate.Provenance.Confidence >= 0.70,
            SegmentOriginKind.ThirdPartyPlatform => candidate.Provenance.Confidence >= 0.70,
            SegmentOriginKind.ExternalSeed => candidate.Provenance.Confidence >= 0.75,
            _ => false
        };
    }

    public static bool IsCrossTierConflictEligiblePeer(SegmentCandidate candidate) =>
        candidate.Provenance.OriginKind switch
        {
            SegmentOriginKind.ManualUser => true,
            SegmentOriginKind.CentralRegistry => true,
            SegmentOriginKind.LocalAnalysis => candidate.Provenance.Confidence >= 0.75,
            SegmentOriginKind.ThirdPartyPlatform => candidate.Provenance.Confidence >= 0.75,
            _ => false
        };

    public static string GetProviderDisplayName(string providerId) =>
        providerId.ToLowerInvariant() switch
        {
            "analyzer.chromaprint" => "本地音频指纹 (Chromaprint)",
            "analyzer.chapter" => "内嵌章节 (Chapter)",
            "analyzer.keyframe" or "analyzer.keyframe_roll" or "analyzer.keyframe_card" => "本地视觉片尾 (Keyframe)",
            "analyzer.subtitle_cjk" => "本地字幕线索 (Subtitle)",
            "analyzer.chromaprint_tail_preview" => "片尾静音拆分预告",
            "community.theintrodb" => "TheIntroDB 社区库",
            "community.introdb" => "IntroDB 社区库",
            "community.aniskip" => "AniSkip 社区库",
            "registry.github" => "GitHub 中央库",
            "seed.edl" => "本地 .edl 种子",
            "user.workbench" => "人工精修锁定",
            "arbiter.double_credits.both" => "双 ED 自动策略 (全跳过)",
            "arbiter.double_credits.part1" => "双 ED 自动策略 (仅第一段)",
            "arbiter.double_credits.part2" => "双 ED 自动策略 (仅第二段)",
            _ => providerId
        };

    /// <summary>
    /// Detects a double-credits structure (e.g. finale black-background Staff Roll + standard Cast ED)
    /// from either:
    ///   (A) A broad composite source (such as TheIntroDB / Chapter / CentralRegistry covering both parts)
    ///       plus a narrower local source covering only Part 2 or Part 1; or
    ///   (B) Two disjoint/adjacent credible Credits candidates.
    /// Optionally refines the Part 1 / Part 2 split boundary using a probed black+silence transition cut.
    /// </summary>
    public static DoubleCreditsPlan? DetectDoubleCreditsPlan(
        IReadOnlyList<SegmentCandidate> creditsCandidates,
        double fileDurationSeconds,
        (double TransitionStartSeconds, double TransitionEndSeconds, string Evidence)? probedSplit = null)
    {
        var credible = creditsCandidates
            .Where(c => c.Kind == SegmentKind.Credits &&
                        IsCrossTierConflictEligiblePeer(c) &&
                        c.EndSeconds > c.StartSeconds &&
                        c.EndSeconds - c.StartSeconds >= DoubleCreditsMinPartSpanSeconds &&
                        (fileDurationSeconds <= 0 || c.StartSeconds >= fileDurationSeconds * 0.50))
            .ToList();

        if (credible.Count < 2)
        {
            return null;
        }

        // Pattern A: Broad composite candidate + narrower candidate starting >= 25s later (or ending >= 25s earlier)
        var broadCandidates = credible
            .Where(c =>
            {
                var span = c.EndSeconds - c.StartSeconds;
                return span >= DoubleCreditsMinCombinedSpanSeconds && span <= DoubleCreditsMaxCombinedSpanSeconds;
            })
            .OrderByDescending(c => c.EndSeconds - c.StartSeconds)
            .ThenByDescending(ProvenanceArbiter.GetEffectiveTierScore)
            .ToList();

        foreach (var broad in broadCandidates)
        {
            // Case A1: Narrow covers Part 2 (starts >= 25s after broad.Start, ends near or slightly past broad.End)
            var part2Candidate = credible
                .Where(c =>
                    !ReferenceEquals(c, broad) &&
                    !string.Equals(c.Provenance.ProviderId, broad.Provenance.ProviderId, StringComparison.OrdinalIgnoreCase) &&
                    c.StartSeconds - broad.StartSeconds >= DoubleCreditsMinLeadDivergenceSeconds &&
                    c.StartSeconds < broad.EndSeconds - DoubleCreditsMinPartSpanSeconds &&
                    c.EndSeconds >= broad.EndSeconds - 15.0 &&
                    c.EndSeconds <= broad.EndSeconds + 20.0)
                .OrderByDescending(ProvenanceArbiter.GetEffectiveTierScore)
                .ThenByDescending(c => c.Provenance.Confidence)
                .FirstOrDefault();

            if (part2Candidate is not null)
            {
                // When local pure-audio Chromaprint starts earlier than a community/curated visual source
                // (e.g. an extended finale OP-as-ED song fading in over the final scene or title logo before
                // the visual staff roll begins), treat it as a normal boundary arbitration conflict rather than
                // fabricating a two-part Double-ED plan whose "Part 1" would skip plot/title scenes.
                var isAudioLeadInVsCurated =
                    broad.Provenance.ProviderId.Equals("analyzer.chromaprint", StringComparison.OrdinalIgnoreCase) &&
                    (part2Candidate.Provenance.OriginKind is SegmentOriginKind.ThirdPartyPlatform or SegmentOriginKind.CentralRegistry ||
                     part2Candidate.Provenance.ProviderId.Equals("analyzer.chapter", StringComparison.OrdinalIgnoreCase) ||
                     broad.Provenance.UpstreamReference?.Contains("extended-stitch", StringComparison.OrdinalIgnoreCase) == true);
                if (isAudioLeadInVsCurated)
                {
                    continue;
                }

                var part1Start = broad.StartSeconds;
                // When broad is a human-curated source (TheIntroDB/Chapter/Registry) and narrow is Chromaprint
                // whose audio bleeds into an epilogue, prefer broad.EndSeconds as the visual credits end.
                var endPoint = part2Candidate.Provenance.ProviderId.Equals("analyzer.chromaprint", StringComparison.OrdinalIgnoreCase) &&
                               part2Candidate.EndSeconds > broad.EndSeconds &&
                               part2Candidate.EndSeconds - broad.EndSeconds <= 20.0
                    ? broad.EndSeconds
                    : Math.Max(broad.EndSeconds, part2Candidate.EndSeconds);

                double part1End;
                double part2Start;
                string splitEvidence;

                if (probedSplit.HasValue &&
                    probedSplit.Value.TransitionStartSeconds >= part1Start + DoubleCreditsMinPartSpanSeconds &&
                    probedSplit.Value.TransitionEndSeconds <= Math.Min(endPoint - DoubleCreditsMinPartSpanSeconds, part2Candidate.StartSeconds + 8.0))
                {
                    part1End = probedSplit.Value.TransitionStartSeconds;
                    part2Start = probedSplit.Value.TransitionEndSeconds;
                    splitEvidence = probedSplit.Value.Evidence;
                }
                else
                {
                    part1End = part2Candidate.StartSeconds;
                    part2Start = part2Candidate.StartSeconds;
                    splitEvidence = "candidate:boundary";
                }

                if (part1End - part1Start >= DoubleCreditsMinPartSpanSeconds &&
                    endPoint - part2Start >= DoubleCreditsMinPartSpanSeconds)
                {
                    return new DoubleCreditsPlan(
                        Part1StartSeconds: Math.Round(part1Start, 3),
                        Part1EndSeconds: Math.Round(part1End, 3),
                        Part2StartSeconds: Math.Round(part2Start, 3),
                        Part2EndSeconds: Math.Round(endPoint, 3),
                        FullStartSeconds: Math.Round(part1Start, 3),
                        FullEndSeconds: Math.Round(endPoint, 3),
                        SplitPointSeconds: Math.Round((part1End + part2Start) * 0.5, 3),
                        SplitEvidence: splitEvidence,
                        DetectionSummary: $"检测到双段式片尾：{GetProviderDisplayName(broad.Provenance.ProviderId)} 覆盖全段 ({FormatMmSs(part1Start)}–{FormatMmSs(endPoint)})，{GetProviderDisplayName(part2Candidate.Provenance.ProviderId)} 命中后段 ({FormatMmSs(part2Start)}–{FormatMmSs(endPoint)})。",
                        Part1SourceLabel: GetProviderDisplayName(broad.Provenance.ProviderId),
                        Part2SourceLabel: GetProviderDisplayName(part2Candidate.Provenance.ProviderId));
                }
            }

            // Case A2: Narrow covers Part 1 (starts near broad.Start, ends >= 25s before broad.End)
            var part1Candidate = credible
                .Where(c =>
                    !ReferenceEquals(c, broad) &&
                    !string.Equals(c.Provenance.ProviderId, broad.Provenance.ProviderId, StringComparison.OrdinalIgnoreCase) &&
                    Math.Abs(c.StartSeconds - broad.StartSeconds) <= 12.0 &&
                    broad.EndSeconds - c.EndSeconds >= DoubleCreditsMinLeadDivergenceSeconds &&
                    c.EndSeconds - broad.StartSeconds >= DoubleCreditsMinPartSpanSeconds)
                .OrderByDescending(ProvenanceArbiter.GetEffectiveTierScore)
                .ThenByDescending(c => c.Provenance.Confidence)
                .FirstOrDefault();

            if (part1Candidate is not null)
            {
                var part1Start = Math.Min(broad.StartSeconds, part1Candidate.StartSeconds);
                var part1End = probedSplit.HasValue &&
                               probedSplit.Value.TransitionStartSeconds >= part1Start + DoubleCreditsMinPartSpanSeconds &&
                               probedSplit.Value.TransitionEndSeconds <= broad.EndSeconds - DoubleCreditsMinPartSpanSeconds
                    ? probedSplit.Value.TransitionStartSeconds
                    : part1Candidate.EndSeconds;
                var part2Start = probedSplit.HasValue &&
                                 probedSplit.Value.TransitionStartSeconds >= part1Start + DoubleCreditsMinPartSpanSeconds &&
                                 probedSplit.Value.TransitionEndSeconds <= broad.EndSeconds - DoubleCreditsMinPartSpanSeconds
                    ? probedSplit.Value.TransitionEndSeconds
                    : part1Candidate.EndSeconds;
                var splitEvidence = probedSplit.HasValue ? probedSplit.Value.Evidence : "candidate:boundary";

                return new DoubleCreditsPlan(
                    Part1StartSeconds: Math.Round(part1Start, 3),
                    Part1EndSeconds: Math.Round(part1End, 3),
                    Part2StartSeconds: Math.Round(part2Start, 3),
                    Part2EndSeconds: Math.Round(broad.EndSeconds, 3),
                    FullStartSeconds: Math.Round(part1Start, 3),
                    FullEndSeconds: Math.Round(broad.EndSeconds, 3),
                    SplitPointSeconds: Math.Round((part1End + part2Start) * 0.5, 3),
                    SplitEvidence: splitEvidence,
                    DetectionSummary: $"检测到双段式片尾：{GetProviderDisplayName(part1Candidate.Provenance.ProviderId)} 命中前段 ({FormatMmSs(part1Start)}–{FormatMmSs(part1End)})，{GetProviderDisplayName(broad.Provenance.ProviderId)} 覆盖全段至 {FormatMmSs(broad.EndSeconds)}。",
                    Part1SourceLabel: GetProviderDisplayName(part1Candidate.Provenance.ProviderId),
                    Part2SourceLabel: GetProviderDisplayName(broad.Provenance.ProviderId));
            }
        }

        // Pattern B: Two adjacent / disjoint Credits candidates (e.g. Keyframe Staff Roll + Chromaprint Cast ED)
        var ordered = credible.OrderBy(c => c.StartSeconds).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            for (var j = i + 1; j < ordered.Count; j++)
            {
                var first = ordered[i];
                var second = ordered[j];
                var gap = second.StartSeconds - first.EndSeconds;
                var combinedSpan = second.EndSeconds - first.StartSeconds;
                if (gap >= -DoubleCreditsMaxAdjacentOverlapSeconds &&
                    gap <= DoubleCreditsMaxAdjacentGapSeconds &&
                    combinedSpan >= 60.0 &&
                    combinedSpan <= DoubleCreditsMaxCombinedSpanSeconds &&
                    second.EndSeconds - first.EndSeconds >= DoubleCreditsMinPartSpanSeconds &&
                    second.StartSeconds - first.StartSeconds >= DoubleCreditsMinPartSpanSeconds)
                {
                    var p1End = gap < 0 ? second.StartSeconds : first.EndSeconds;
                    var p2Start = second.StartSeconds;
                    if (p1End - first.StartSeconds < DoubleCreditsMinPartSpanSeconds ||
                        second.EndSeconds - p2Start < DoubleCreditsMinPartSpanSeconds)
                    {
                        continue;
                    }

                    return new DoubleCreditsPlan(
                        Part1StartSeconds: Math.Round(first.StartSeconds, 3),
                        Part1EndSeconds: Math.Round(p1End, 3),
                        Part2StartSeconds: Math.Round(p2Start, 3),
                        Part2EndSeconds: Math.Round(second.EndSeconds, 3),
                        FullStartSeconds: Math.Round(first.StartSeconds, 3),
                        FullEndSeconds: Math.Round(second.EndSeconds, 3),
                        SplitPointSeconds: Math.Round((p1End + p2Start) * 0.5, 3),
                        SplitEvidence: "candidate:adjacent",
                        DetectionSummary: $"检测到两段相邻片尾：第一段 {GetProviderDisplayName(first.Provenance.ProviderId)} ({FormatMmSs(first.StartSeconds)}–{FormatMmSs(p1End)}) + 第二段 {GetProviderDisplayName(second.Provenance.ProviderId)} ({FormatMmSs(p2Start)}–{FormatMmSs(second.EndSeconds)})。",
                        Part1SourceLabel: GetProviderDisplayName(first.Provenance.ProviderId),
                        Part2SourceLabel: GetProviderDisplayName(second.Provenance.ProviderId));
                }
            }
        }

        return null;
    }

    public static IReadOnlyList<KindArbitrationAdvisory> BuildForFile(
        MediaFileItem file,
        IReadOnlyList<CanonicalSegment> segments,
        IReadOnlyList<SegmentCandidate> candidates,
        SegmentGuardrailProfile? guardrailProfile = null)
    {
        var fileDurSec = file.DurationMs / 1000.0;
        var profile = guardrailProfile ?? SegmentGuardrailProfile.Resolve(file.MediaKind, fileDurSec);
        var segByKind = segments.ToDictionary(s => s.Kind);
        var allKinds = segments.Select(s => s.Kind)
            .Concat(candidates.Select(c => c.Kind))
            .Distinct()
            .OrderBy(k => k)
            .ToList();

        var advisories = new List<KindArbitrationAdvisory>(allKinds.Count);

        foreach (var kind in allKinds)
        {
            segByKind.TryGetValue(kind, out var winner);
            var rawKindCands = candidates
                .Where(c => c.Kind == kind && IsCredibleSource(c))
                .ToList();

            // Deduplicate near-identical candidates from the same provider, keeping the highest confidence / newest
            var deduped = rawKindCands
                .OrderByDescending(ProvenanceArbiter.GetEffectiveTierScore)
                .ThenByDescending(c => c.Provenance.Confidence)
                .ThenByDescending(c => c.Provenance.CreatedAtUtc)
                .Aggregate(new List<SegmentCandidate>(), (acc, cand) =>
                {
                    var duplicate = acc.Any(existing =>
                        string.Equals(existing.Provenance.ProviderId, cand.Provenance.ProviderId, StringComparison.OrdinalIgnoreCase) &&
                        Math.Abs(existing.StartSeconds - cand.StartSeconds) <= 2.0 &&
                        Math.Abs(existing.EndSeconds - cand.EndSeconds) <= 2.0);
                    if (!duplicate)
                    {
                        acc.Add(cand);
                    }
                    return acc;
                });

            // When stronger non-EDL sources exist, drop tiny noisy .edl slices (< 15s) from credible options
            var hasNonSeedSource = deduped.Any(c => c.Provenance.OriginKind != SegmentOriginKind.ExternalSeed);
            if (hasNonSeedSource)
            {
                deduped = deduped
                    .Where(c => c.Provenance.OriginKind != SegmentOriginKind.ExternalSeed ||
                                (c.EndSeconds - c.StartSeconds) >= 15.0)
                    .ToList();
            }

            DoubleCreditsPlan? doubleCreditsPlan = null;
            if (kind == SegmentKind.Credits)
            {
                var splitHint = TryParseSplitTag(winner?.Provenance.UpstreamReference);
                doubleCreditsPlan = DetectDoubleCreditsPlan(deduped, fileDurSec, splitHint);
            }

            var hasCrossSourceMismatch = false;
            string? mismatchDetail = null;

            if (winner is not null)
            {
                var crossPeers = deduped
                    .Where(c => IsCrossTierConflictEligiblePeer(c) &&
                                !string.Equals(c.Provenance.ProviderId, winner.Provenance.ProviderId, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                foreach (var peer in crossPeers)
                {
                    var threshold = peer.Provenance.OriginKind == winner.Provenance.OriginKind
                        ? profile.ConflictThresholdSec
                        : profile.CrossTierConflictThresholdSec;
                    var ds = Math.Abs(peer.StartSeconds - winner.StartSeconds);
                    var de = Math.Abs(peer.EndSeconds - winner.EndSeconds);
                    if (ds >= threshold || de >= threshold)
                    {
                        hasCrossSourceMismatch = true;
                        var deltaKind = ds >= de
                            ? string.Create(CultureInfo.InvariantCulture, $"起点相差 {ds:0.0}s")
                            : string.Create(CultureInfo.InvariantCulture, $"终点相差 {de:0.0}s");
                        mismatchDetail ??= $"{GetProviderDisplayName(winner.Provenance.ProviderId)} ({FormatMmSs(winner.StartSeconds)}–{FormatMmSs(winner.EndSeconds)}) 与 {GetProviderDisplayName(peer.Provenance.ProviderId)} ({FormatMmSs(peer.StartSeconds)}–{FormatMmSs(peer.EndSeconds)}) {deltaKind}";
                    }
                }
            }

            var isManuallyLocked = winner is not null &&
                                   (winner.Provenance.OriginKind == SegmentOriginKind.ManualUser ||
                                    winner.Provenance.VerificationState == SegmentVerificationState.UserVerified);

            var needsManualArbitration = !isManuallyLocked &&
                                         (winner?.Provenance.VerificationState == SegmentVerificationState.Conflicted ||
                                          hasCrossSourceMismatch ||
                                          doubleCreditsPlan is not null);

            string? reasonSummary = null;
            if (doubleCreditsPlan is not null && mismatchDetail is not null)
            {
                reasonSummary = $"{mismatchDetail}；{doubleCreditsPlan.DetectionSummary}";
            }
            else if (doubleCreditsPlan is not null)
            {
                reasonSummary = doubleCreditsPlan.DetectionSummary;
            }
            else if (mismatchDetail is not null)
            {
                reasonSummary = $"{mismatchDetail}，建议人工对比可信源后锁定。";
            }
            else if (winner?.Provenance.VerificationState == SegmentVerificationState.Conflicted)
            {
                reasonSummary = "多源仲裁结果存在显著偏差，建议人工确认。";
            }

            var sourceOptions = deduped.Select(c =>
            {
                var isWinner = winner is not null &&
                               string.Equals(c.Provenance.ProviderId, winner.Provenance.ProviderId, StringComparison.OrdinalIgnoreCase) &&
                               Math.Abs(c.StartSeconds - winner.StartSeconds) <= 0.5 &&
                               Math.Abs(c.EndSeconds - winner.EndSeconds) <= 0.5;
                double? deltaStart = winner is not null ? Math.Round(c.StartSeconds - winner.StartSeconds, 1) : null;
                double? deltaEnd = winner is not null ? Math.Round(c.EndSeconds - winner.EndSeconds, 1) : null;
                return new ArbitrationSourceOption(
                    CandidateId: c.CandidateId,
                    Kind: c.Kind,
                    ProviderId: c.Provenance.ProviderId,
                    DisplayName: GetProviderDisplayName(c.Provenance.ProviderId),
                    Badge: c.Provenance.ToBadgeLabel(),
                    OriginKind: c.Provenance.OriginKind,
                    StartSeconds: Math.Round(c.StartSeconds, 3),
                    EndSeconds: Math.Round(c.EndSeconds, 3),
                    DurationSeconds: Math.Round(c.EndSeconds - c.StartSeconds, 1),
                    Confidence: Math.Round(c.Provenance.Confidence, 3),
                    IsCurrentWinner: isWinner,
                    DeltaStartSeconds: deltaStart,
                    DeltaEndSeconds: deltaEnd,
                    Note: c.Provenance.UpstreamReference);
            }).ToList();

            advisories.Add(new KindArbitrationAdvisory(
                Kind: kind,
                NeedsManualArbitration: needsManualArbitration,
                HasCrossSourceMismatch: hasCrossSourceMismatch,
                ReasonSummary: reasonSummary,
                CredibleSources: sourceOptions,
                DoubleCreditsPlan: doubleCreditsPlan));
        }

        return advisories;
    }

    private static string FormatMmSs(double seconds)
    {
        var s = Math.Max(0, seconds);
        var mins = (int)(s / 60);
        var rem = s - mins * 60;
        return string.Create(CultureInfo.InvariantCulture, $"{mins:D2}:{rem:00.0}");
    }
}
