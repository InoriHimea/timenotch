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

        foreach (var group in candidates.GroupBy(c => c.Kind))
        {
            var kind = group.Key;
            var validCandidates = group
                .Where(c => c.EndSeconds > c.StartSeconds && (c.EndSeconds - c.StartSeconds) >= 1.0)
                .Where(c => DurationVariantMatcher.IsMatch(file.DurationMs, c.DurationMs, durationToleranceMs))
                .ToList();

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

            // Rule 3: Rank candidates by OriginKind tier -> internal analyzer sub-priority -> Confidence -> Recency
            var ranked = validCandidates
                .OrderByDescending(c => (int)c.Provenance.OriginKind)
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

        return new ArbitrationOutcome(
            [.. winners.OrderBy(w => w.StartSeconds)],
            blockedByTombstone,
            protectedByManual);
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
