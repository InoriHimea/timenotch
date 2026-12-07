// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using TimeNotch.Contracts.Models;

namespace TimeNotch.Core.Arbitration;

public sealed record ArbitrationOutcome(
    IReadOnlyList<CanonicalSegment> WinningSegments,
    IReadOnlyList<SegmentKind> BlockedByTombstone,
    IReadOnlyList<SegmentKind> ProtectedByManualLock);

public static class ProvenanceArbiter
{
    private const double AgreementToleranceSec = 1.5;
    private const double ConflictThresholdSec = 4.0;

    public static ArbitrationOutcome ArbitrateForFile(
        MediaFileItem file,
        IReadOnlyList<CanonicalSegment> existingSegments,
        IReadOnlyList<SegmentCandidate> candidates,
        ISet<SegmentKind> tombstonedKinds,
        long durationToleranceMs = DurationVariantMatcher.DefaultToleranceMs)
    {
        var existingByKind = existingSegments.ToDictionary(s => s.Kind);
        var winners = new List<CanonicalSegment>();
        var blockedByTombstone = new List<SegmentKind>();
        var protectedByManual = new List<SegmentKind>();
        var fileDurSec = file.DurationMs / 1000.0;

        // Normalize & filter automated/third-party candidates with domain sanity guardrails
        // (ManualUser candidates are NEVER filtered or reclassified).
        var sanitizedCandidates = new List<SegmentCandidate>(candidates.Count);
        foreach (var cand in candidates)
        {
            if (cand.EndSeconds <= cand.StartSeconds || (cand.EndSeconds - cand.StartSeconds) < 1.0)
            {
                continue;
            }

            if (!DurationVariantMatcher.IsMatch(file.DurationMs, cand.DurationMs, durationToleranceMs))
            {
                continue;
            }

            var normalized = ApplyDomainSanityGuardrails(cand, fileDurSec, file.MediaKind);
            if (normalized is not null)
            {
                sanitizedCandidates.Add(normalized);
            }
        }

        foreach (var group in sanitizedCandidates.GroupBy(c => c.Kind))
        {
            var kind = group.Key;
            var validCandidates = group.ToList();

            if (validCandidates.Count == 0)
            {
                continue;
            }

            var hasManualCandidate = validCandidates.Any(c => c.Provenance.OriginKind == SegmentOriginKind.ManualUser);

            // Rule 1: Tombstone blocks all non-manual re-creation
            if (tombstonedKinds.Contains(kind) && !hasManualCandidate)
            {
                blockedByTombstone.Add(kind);
                continue;
            }

            // Rule 2: Existing ManualUser or UserVerified segment is immutable against automated runs
            if (existingByKind.TryGetValue(kind, out var existing) &&
                (existing.Provenance.OriginKind == SegmentOriginKind.ManualUser ||
                 existing.Provenance.VerificationState == SegmentVerificationState.UserVerified) &&
                !hasManualCandidate)
            {
                protectedByManual.Add(kind);
                winners.Add(existing);
                continue;
            }

            // Rule 3: Rank candidates by effective tier -> internal analyzer sub-priority -> Confidence -> Recency
            var ranked = validCandidates
                .OrderByDescending(GetEffectiveTierScore)
                .ThenByDescending(c => GetProviderSubPriority(c.Provenance.ProviderId))
                .ThenByDescending(c => c.Provenance.Confidence)
                .ThenByDescending(c => c.Provenance.CreatedAtUtc)
                .ToList();

            var top = ranked[0];
            var verification = DetermineVerificationState(top, ranked);

            // Preserve existing SegmentId if updating the same file+kind
            var segmentId = existingByKind.TryGetValue(kind, out var prev) ? prev.SegmentId : Guid.NewGuid();

            winners.Add(new CanonicalSegment
            {
                SegmentId = segmentId,
                MediaFileId = file.MediaFileId,
                SeriesId = file.SeriesId,
                Kind = kind,
                StartSeconds = Math.Round(top.StartSeconds, 3),
                EndSeconds = Math.Round(top.EndSeconds, 3),
                DurationMs = file.DurationMs > 0 ? file.DurationMs : top.DurationMs,
                Provenance = top.Provenance with
                {
                    VerificationState = verification
                },
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });
        }

        // Preserve any untouched existing segments not represented in incoming candidate groups
        foreach (var kv in existingByKind)
        {
            if (winners.All(w => w.Kind != kv.Key) && !tombstonedKinds.Contains(kv.Key))
            {
                winners.Add(kv.Value);
            }
        }

        // Cross-kind overlap deduplication: drop lower-priority automated Commercial/Recap/ThirdParty
        // segments that heavily overlap (>= 50%) a stronger Intro/Credits segment.
        winners = DeduplicateCrossKindOverlaps(winners);

        return new ArbitrationOutcome(
            [.. winners.OrderBy(w => w.StartSeconds)],
            blockedByTombstone,
            protectedByManual);
    }

    private static int GetEffectiveTierScore(SegmentCandidate candidate)
    {
        // Authoritative container-embedded OP/ED chapters (analyzer.chapter, high confidence) are authored
        // directly for the exact media file and outrank legacy sidecar/imported seeds (e.g. .edl),
        // while still deferring to CentralRegistry and ManualUser.
        if (candidate.Provenance.OriginKind == SegmentOriginKind.LocalAnalysis &&
            candidate.Provenance.ProviderId.Equals("analyzer.chapter", StringComparison.OrdinalIgnoreCase) &&
            candidate.Provenance.Confidence >= 0.95)
        {
            return (int)SegmentOriginKind.ExternalSeed + 50; // 350: between ExternalSeed (300) and CentralRegistry (400)
        }

        return (int)candidate.Provenance.OriginKind;
    }

    private static SegmentCandidate? ApplyDomainSanityGuardrails(
        SegmentCandidate candidate,
        double fileDurSec,
        MediaKind mediaKind)
    {
        if (candidate.Provenance.OriginKind == SegmentOriginKind.ManualUser)
        {
            return candidate;
        }

        var span = candidate.EndSeconds - candidate.StartSeconds;
        var isThirdParty = candidate.Provenance.OriginKind == SegmentOriginKind.ThirdPartyPlatform;
        var isHeuristicVisual = candidate.Provenance.OriginKind == SegmentOriginKind.LocalAnalysis &&
            candidate.Provenance.ProviderId.StartsWith("analyzer.keyframe", StringComparison.OrdinalIgnoreCase);

        if (fileDurSec >= 300.0)
        {
            if (candidate.Kind == SegmentKind.Intro)
            {
                // Intro cannot sit in the second half of an episode
                if (candidate.StartSeconds > fileDurSec * 0.50 || candidate.EndSeconds > fileDurSec * 0.58)
                {
                    return null;
                }

                if (isThirdParty)
                {
                    // Guard against noisy crowdsourced TheIntroDB blobs (e.g. 0:00–2:46 cold open + recap)
                    // or tiny false blips (e.g. 26s mid-scene blip)
                    if (span > 135.0 || span < 20.0)
                    {
                        return null;
                    }

                    // A < 65s uncorroborated third-party "Intro" starting right at 00:00 is almost always a
                    // Recap / cold-open summary (standard TV anime OPs are ~85–95s). Reclassify to Recap so
                    // it does not falsely masquerade as Intro.
                    if (candidate.StartSeconds <= 2.0 && span < 65.0)
                    {
                        return candidate with { Kind = SegmentKind.Recap };
                    }

                    // Non-00:00 third-party Intro shorter than 35s is almost always a misaligned/noisy entry
                    if (candidate.StartSeconds > 2.0 && span < 35.0)
                    {
                        return null;
                    }
                }
            }
            else if (candidate.Kind == SegmentKind.Credits)
            {
                // Credits cannot sit in the first half of an episode
                if (candidate.StartSeconds < fileDurSec * 0.55)
                {
                    return null;
                }

                if (isThirdParty && (span < 15.0 || span > 240.0))
                {
                    return null;
                }

                if (isHeuristicVisual)
                {
                    var maxHeuristicSpan = mediaKind == MediaKind.Movie
                        ? Math.Min(600.0, fileDurSec * 0.22)
                        : Math.Min(180.0, fileDurSec * 0.16);
                    if (span < 20.0 || span > maxHeuristicSpan)
                    {
                        return null;
                    }
                }
            }
        }

        return candidate;
    }

    private static List<CanonicalSegment> DeduplicateCrossKindOverlaps(List<CanonicalSegment> winners)
    {
        if (winners.Count <= 1)
        {
            return winners;
        }

        var dropIndices = new HashSet<int>();
        for (var i = 0; i < winners.Count; i++)
        {
            var a = winners[i];
            if (a.Provenance.OriginKind == SegmentOriginKind.ManualUser)
            {
                continue;
            }

            for (var j = 0; j < winners.Count; j++)
            {
                if (i == j || dropIndices.Contains(j)) continue;
                var b = winners[j];

                var overlap = Math.Min(a.EndSeconds, b.EndSeconds) - Math.Max(a.StartSeconds, b.StartSeconds);
                if (overlap <= 0) continue;

                var aLen = Math.Max(1e-6, a.EndSeconds - a.StartSeconds);
                var overlapRatio = overlap / aLen;

                // Automated Commercial heavily overlapping an Intro / Credits / Recap / Preview is almost always
                // a misclassified duplicate (e.g. single-line .edl parsed without duration).
                if (a.Kind == SegmentKind.Commercial &&
                    b.Kind is SegmentKind.Intro or SegmentKind.Credits or SegmentKind.Recap or SegmentKind.Preview &&
                    overlapRatio >= 0.50)
                {
                    dropIndices.Add(i);
                    break;
                }

                // Third-party Recap/Intro overlapping a stronger Intro/Credits on the same span
                if (a.Provenance.OriginKind == SegmentOriginKind.ThirdPartyPlatform &&
                    b.Kind is SegmentKind.Intro or SegmentKind.Credits &&
                    overlapRatio >= 0.60 &&
                    ((int)b.Provenance.OriginKind > (int)a.Provenance.OriginKind ||
                     b.Provenance.Confidence > a.Provenance.Confidence))
                {
                    dropIndices.Add(i);
                    break;
                }
            }
        }

        if (dropIndices.Count == 0)
        {
            return winners;
        }

        var filtered = new List<CanonicalSegment>(winners.Count - dropIndices.Count);
        for (var i = 0; i < winners.Count; i++)
        {
            if (!dropIndices.Contains(i))
            {
                filtered.Add(winners[i]);
            }
        }

        return filtered;
    }

    private static int GetProviderSubPriority(string providerId)
    {
        if (providerId.Equals("analyzer.chapter", StringComparison.OrdinalIgnoreCase))
        {
            return 50;
        }

        if (providerId.Equals("analyzer.chromaprint", StringComparison.OrdinalIgnoreCase))
        {
            return 40;
        }

        if (providerId.StartsWith("analyzer.keyframe", StringComparison.OrdinalIgnoreCase))
        {
            return 35;
        }

        if (providerId.StartsWith("analyzer.subtitle", StringComparison.OrdinalIgnoreCase))
        {
            return 30;
        }

        if (providerId.Equals("community.theintrodb", StringComparison.OrdinalIgnoreCase))
        {
            return 25;
        }

        if (providerId.Equals("community.introdb", StringComparison.OrdinalIgnoreCase))
        {
            return 20;
        }

        if (providerId.Equals("community.aniskip", StringComparison.OrdinalIgnoreCase))
        {
            return 15;
        }

        return 10;
    }

    private static SegmentVerificationState DetermineVerificationState(
        SegmentCandidate top,
        IReadOnlyList<SegmentCandidate> ranked)
    {
        if (top.Provenance.OriginKind == SegmentOriginKind.ManualUser ||
            top.Provenance.VerificationState == SegmentVerificationState.UserVerified)
        {
            return SegmentVerificationState.UserVerified;
        }

        var peers = ranked
            .Skip(1)
            .Where(c => !string.Equals(c.Provenance.ProviderId, top.Provenance.ProviderId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (peers.Any(p =>
                Math.Abs(p.StartSeconds - top.StartSeconds) <= AgreementToleranceSec &&
                Math.Abs(p.EndSeconds - top.EndSeconds) <= AgreementToleranceSec))
        {
            return SegmentVerificationState.AutoConfirmed;
        }

        if (peers.Any(p =>
                p.Provenance.OriginKind == top.Provenance.OriginKind &&
                p.Provenance.Confidence >= 0.75 &&
                (Math.Abs(p.StartSeconds - top.StartSeconds) >= ConflictThresholdSec ||
                 Math.Abs(p.EndSeconds - top.EndSeconds) >= ConflictThresholdSec)))
        {
            return SegmentVerificationState.Conflicted;
        }

        return top.Provenance.VerificationState;
    }
}
