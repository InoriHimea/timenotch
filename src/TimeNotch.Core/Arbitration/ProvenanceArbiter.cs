// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using TimeNotch.Contracts.Models;

namespace TimeNotch.Core.Arbitration;

public sealed record SeasonKindConsensus(
    int StrongLocalEpisodeCount,
    double MedianSpanSeconds,
    bool EdlSystematicallyDrifted,
    double MedianEdlBoundaryDriftSeconds);

public sealed record SeasonConsensusProfile(
    int TotalSeasonEpisodes,
    IReadOnlyDictionary<SegmentKind, SeasonKindConsensus> ByKind);

public sealed record ArbitrationOutcome(
    IReadOnlyList<CanonicalSegment> WinningSegments,
    IReadOnlyList<SegmentKind> BlockedByTombstone,
    IReadOnlyList<SegmentKind> ProtectedByManualLock);

public static class ProvenanceArbiter
{
    public static ArbitrationOutcome ArbitrateForFile(
        MediaFileItem file,
        IReadOnlyList<CanonicalSegment> existingSegments,
        IReadOnlyList<SegmentCandidate> candidates,
        ISet<SegmentKind> tombstonedKinds,
        long durationToleranceMs = DurationVariantMatcher.DefaultToleranceMs,
        SeasonConsensusProfile? seasonConsensus = null,
        SegmentGuardrailProfile? guardrailProfile = null,
        DoubleCreditsSkipStrategy doubleCreditsStrategy = DoubleCreditsSkipStrategy.PromptManual,
        DoubleCreditsPlan? doubleCreditsPlan = null)
    {
        var existingByKind = existingSegments.ToDictionary(s => s.Kind);
        var winners = new List<CanonicalSegment>();
        var blockedByTombstone = new List<SegmentKind>();
        var protectedByManual = new List<SegmentKind>();
        var fileDurSec = file.DurationMs / 1000.0;
        var profile = guardrailProfile ?? SegmentGuardrailProfile.Resolve(file.MediaKind, fileDurSec);

        // Track which kinds have authoritative or local analysis corroboration on this exact file
        // (checked after duration & domain sanity validation).
        var durationMatched = new List<SegmentCandidate>(candidates.Count);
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

            durationMatched.Add(cand);
        }

        var localCorroboratedKinds = new HashSet<SegmentKind>();
        foreach (var cand in durationMatched)
        {
            if (cand.Provenance.OriginKind is SegmentOriginKind.ManualUser or SegmentOriginKind.CentralRegistry or SegmentOriginKind.LocalAnalysis)
            {
                var checkedLocal = ApplyDomainSanityGuardrails(cand, fileDurSec, profile);
                if (checkedLocal is not null)
                {
                    localCorroboratedKinds.Add(checkedLocal.Kind);
                }
            }
        }

        // Normalize & filter automated/third-party candidates with season consensus + domain sanity guardrails
        // (ManualUser candidates are NEVER filtered or reclassified).
        var sanitizedCandidates = new List<SegmentCandidate>(durationMatched.Count);
        foreach (var cand in durationMatched)
        {
            if (ShouldRejectBySeasonConsensus(cand, durationMatched, localCorroboratedKinds, seasonConsensus, profile))
            {
                continue;
            }

            var normalized = ApplyDomainSanityGuardrails(cand, fileDurSec, profile);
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
            var verification = DetermineVerificationState(top, ranked, profile);
            var resolvedStart = top.StartSeconds;
            var resolvedEnd = top.EndSeconds;
            var resolvedProvenance = top.Provenance with
            {
                VerificationState = verification
            };

            if (kind == SegmentKind.Credits && !hasManualCandidate)
            {
                var effectiveDoublePlan = doubleCreditsPlan ??
                    ArbitrationAdvisoryBuilder.DetectDoubleCreditsPlan(validCandidates, fileDurSec);

                if (effectiveDoublePlan is not null)
                {
                    var splitTag = effectiveDoublePlan.SplitEvidence is not ("candidate:boundary" or "candidate:adjacent")
                        ? ArbitrationAdvisoryBuilder.FormatSplitTag(
                            effectiveDoublePlan.Part1EndSeconds,
                            effectiveDoublePlan.Part2StartSeconds,
                            effectiveDoublePlan.SplitEvidence)
                        : null;

                    var combinedRef = string.IsNullOrWhiteSpace(splitTag)
                        ? resolvedProvenance.UpstreamReference
                        : string.IsNullOrWhiteSpace(resolvedProvenance.UpstreamReference)
                            ? splitTag
                            : $"{resolvedProvenance.UpstreamReference}|{splitTag}";

                    switch (doubleCreditsStrategy)
                    {
                        case DoubleCreditsSkipStrategy.SkipBoth:
                            resolvedStart = effectiveDoublePlan.FullStartSeconds;
                            resolvedEnd = effectiveDoublePlan.FullEndSeconds;
                            resolvedProvenance = resolvedProvenance with
                            {
                                ProviderId = "arbiter.double_credits.both",
                                VerificationState = SegmentVerificationState.Conflicted,
                                UpstreamReference = combinedRef
                            };
                            break;
                        case DoubleCreditsSkipStrategy.SkipFirstOnly:
                            resolvedStart = effectiveDoublePlan.Part1StartSeconds;
                            resolvedEnd = effectiveDoublePlan.Part1EndSeconds;
                            resolvedProvenance = resolvedProvenance with
                            {
                                ProviderId = "arbiter.double_credits.part1",
                                VerificationState = SegmentVerificationState.Conflicted,
                                UpstreamReference = combinedRef
                            };
                            break;
                        case DoubleCreditsSkipStrategy.SkipSecondOnly:
                            resolvedStart = effectiveDoublePlan.Part2StartSeconds;
                            resolvedEnd = effectiveDoublePlan.Part2EndSeconds;
                            resolvedProvenance = resolvedProvenance with
                            {
                                ProviderId = "arbiter.double_credits.part2",
                                VerificationState = SegmentVerificationState.Conflicted,
                                UpstreamReference = combinedRef
                            };
                            break;
                        case DoubleCreditsSkipStrategy.PromptManual:
                        default:
                            resolvedProvenance = resolvedProvenance with
                            {
                                VerificationState = SegmentVerificationState.Conflicted,
                                UpstreamReference = combinedRef
                            };
                            break;
                    }
                }
            }

            // Preserve existing SegmentId if updating the same file+kind
            var segmentId = existingByKind.TryGetValue(kind, out var prev) ? prev.SegmentId : Guid.NewGuid();

            winners.Add(new CanonicalSegment
            {
                SegmentId = segmentId,
                MediaFileId = file.MediaFileId,
                SeriesId = file.SeriesId,
                Kind = kind,
                StartSeconds = Math.Round(resolvedStart, 3),
                EndSeconds = Math.Round(resolvedEnd, 3),
                DurationMs = file.DurationMs > 0 ? file.DurationMs : top.DurationMs,
                Provenance = resolvedProvenance,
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
        winners = DeduplicateCrossKindOverlaps(winners, profile);

        return new ArbitrationOutcome(
            [.. winners.OrderBy(w => w.StartSeconds)],
            blockedByTombstone,
            protectedByManual);
    }

    public static int GetEffectiveTierScore(SegmentCandidate candidate)
    {
        if (candidate.Provenance.OriginKind == SegmentOriginKind.LocalAnalysis)
        {
            // Authoritative container-embedded OP/ED chapters (analyzer.chapter, high confidence) are authored
            // directly for the exact media file and outrank legacy sidecar/imported seeds (e.g. .edl),
            // while still deferring to CentralRegistry and ManualUser.
            if (candidate.Provenance.ProviderId.Equals("analyzer.chapter", StringComparison.OrdinalIgnoreCase) &&
                candidate.Provenance.Confidence >= 0.95)
            {
                return (int)SegmentOriginKind.ExternalSeed + 50; // 350: between ExternalSeed (300) and CentralRegistry (400)
            }

            // High-confidence cross-episode Chromaprint audio fingerprints match the exact full-length OP/ED
            // audio track without legacy ±5s .edl padding/truncation drift, so they outrank ExternalSeed (300)
            // while deferring to embedded chapters (350), CentralRegistry (400), and ManualUser (500).
            if (candidate.Kind is SegmentKind.Intro or SegmentKind.Credits &&
                candidate.Provenance.ProviderId.Equals("analyzer.chromaprint", StringComparison.OrdinalIgnoreCase) &&
                candidate.Provenance.Confidence >= 0.85)
            {
                return (int)SegmentOriginKind.ExternalSeed + 25; // 325: between ExternalSeed (300) and analyzer.chapter (350)
            }
        }

        return (int)candidate.Provenance.OriginKind;
    }

    private static bool ShouldRejectBySeasonConsensus(
        SegmentCandidate candidate,
        IReadOnlyList<SegmentCandidate> allFileCandidates,
        ISet<SegmentKind> localCorroboratedKinds,
        SeasonConsensusProfile? seasonConsensus,
        SegmentGuardrailProfile profile)
    {
        if (seasonConsensus is null ||
            candidate.Kind is not (SegmentKind.Intro or SegmentKind.Credits) ||
            candidate.Provenance.OriginKind is SegmentOriginKind.ManualUser or SegmentOriginKind.CentralRegistry or SegmentOriginKind.LocalAnalysis)
        {
            return false;
        }

        if (!seasonConsensus.ByKind.TryGetValue(candidate.Kind, out var consensus) ||
            consensus.StrongLocalEpisodeCount < profile.SeasonConsensusMinStrongEpisodes)
        {
            return false;
        }

        // If this episode already has local/authoritative evidence for this kind, keep all candidates
        // so tier ranking & agreement/conflict verification can operate normally.
        if (localCorroboratedKinds.Contains(candidate.Kind))
        {
            return false;
        }

        var span = candidate.EndSeconds - candidate.StartSeconds;

        if (candidate.Provenance.OriginKind == SegmentOriginKind.ExternalSeed)
        {
            // When sibling episodes prove this season's sidecar .edl files are systematically drifted
            // (e.g. legacy Intro Skipper ±5s trimmed/noisy seeds), never trust uncorroborated .edl guesses
            // on episodes where local chapters/chromaprint/keyframe found no OP/ED.
            if (consensus.EdlSystematicallyDrifted)
            {
                return true;
            }

            if (consensus.MedianSpanSeconds > 0 &&
                (span < Math.Max(profile.SeasonConsensusMinSpanSec, consensus.MedianSpanSeconds * profile.SeasonConsensusMinSpanRatio) ||
                 span > consensus.MedianSpanSeconds * profile.SeasonConsensusMaxSpanRatio))
            {
                return true;
            }
        }
        else if (candidate.Provenance.OriginKind == SegmentOriginKind.ThirdPartyPlatform)
        {
            if (consensus.MedianSpanSeconds > 0 &&
                (span < Math.Max(profile.SeasonConsensusMinSpanSec, consensus.MedianSpanSeconds * profile.SeasonConsensusMinSpanRatio) ||
                 span > consensus.MedianSpanSeconds * profile.SeasonConsensusMaxSpanRatio))
            {
                return true;
            }

            // On a season where local analyzers reliably find OP/ED (>= 3 episodes), an episode with
            // zero local detection is overwhelmingly a no-OP/no-ED or overlaid-credits episode.
            // Reject single-source crowdsourced guesses unless >= 2 independent community providers agree.
            var hasIndependentCommunityAgreement = allFileCandidates.Any(other =>
                other.Kind == candidate.Kind &&
                other.Provenance.OriginKind == SegmentOriginKind.ThirdPartyPlatform &&
                !string.Equals(other.Provenance.ProviderId, candidate.Provenance.ProviderId, StringComparison.OrdinalIgnoreCase) &&
                Math.Abs(other.StartSeconds - candidate.StartSeconds) <= profile.CommunityAgreementToleranceSec &&
                Math.Abs(other.EndSeconds - candidate.EndSeconds) <= profile.CommunityAgreementToleranceSec);

            if (!hasIndependentCommunityAgreement)
            {
                return true;
            }
        }

        return false;
    }

    public static SegmentCandidate? ApplyDomainSanityGuardrails(
        SegmentCandidate candidate,
        double fileDurSec,
        SegmentGuardrailProfile profile)
    {
        if (candidate.Provenance.OriginKind == SegmentOriginKind.ManualUser)
        {
            return candidate;
        }

        var span = candidate.EndSeconds - candidate.StartSeconds;
        var isThirdParty = candidate.Provenance.OriginKind == SegmentOriginKind.ThirdPartyPlatform;
        var isExternalSeed = candidate.Provenance.OriginKind == SegmentOriginKind.ExternalSeed;
        var isHeuristicVisual = candidate.Provenance.OriginKind == SegmentOriginKind.LocalAnalysis &&
            candidate.Provenance.ProviderId.StartsWith("analyzer.keyframe", StringComparison.OrdinalIgnoreCase);

        if (fileDurSec >= profile.MinFileDurationForGuardrailsSec)
        {
            if (candidate.Kind == SegmentKind.Intro)
            {
                // Intro cannot sit in the second half of an episode
                if (candidate.StartSeconds > fileDurSec * profile.IntroMaxStartRatio ||
                    candidate.EndSeconds > fileDurSec * profile.IntroMaxEndRatio)
                {
                    return null;
                }

                if (isExternalSeed && (span < profile.IntroExternalSeedMinSpanSec || span > profile.IntroExternalSeedMaxSpanSec))
                {
                    return null;
                }

                if (isThirdParty)
                {
                    // Guard against noisy crowdsourced TheIntroDB blobs or tiny false blips
                    if (span > profile.IntroThirdPartyMaxSpanSec || span < profile.IntroThirdPartyMinSpanSec)
                    {
                        return null;
                    }

                    // A short uncorroborated third-party "Intro" starting right at 00:00 is almost always a
                    // Recap / cold-open summary (standard TV anime OPs are ~85–95s). Reclassify to Recap.
                    if (profile.IntroZeroStartReclassifyRecapMaxSpanSec > 0 &&
                        candidate.StartSeconds <= profile.IntroZeroStartThresholdSec &&
                        span < profile.IntroZeroStartReclassifyRecapMaxSpanSec)
                    {
                        return candidate with { Kind = SegmentKind.Recap };
                    }

                    // Non-00:00 third-party Intro shorter than threshold is almost always a misaligned/noisy entry
                    if (candidate.StartSeconds > profile.IntroZeroStartThresholdSec &&
                        span < profile.IntroThirdPartyNonZeroMinSpanSec)
                    {
                        return null;
                    }
                }
            }
            else if (candidate.Kind == SegmentKind.Credits)
            {
                // Credits cannot sit in the first half of an episode
                if (candidate.StartSeconds < fileDurSec * profile.CreditsMinStartRatio)
                {
                    return null;
                }

                if (isExternalSeed && (span < profile.CreditsExternalSeedMinSpanSec || span > profile.CreditsExternalSeedMaxSpanSec))
                {
                    return null;
                }

                if (isThirdParty && (span < profile.CreditsThirdPartyMinSpanSec || span > profile.CreditsThirdPartyMaxSpanSec))
                {
                    return null;
                }

                if (isHeuristicVisual)
                {
                    var maxHeuristicSpan = Math.Min(profile.CreditsHeuristicMaxSpanSec, fileDurSec * profile.CreditsHeuristicMaxDurationRatio);
                    if (span < profile.CreditsHeuristicMinSpanSec || span > maxHeuristicSpan)
                    {
                        return null;
                    }
                }
            }
            else if (candidate.Kind == SegmentKind.Commercial)
            {
                var maxCommercialSpan = Math.Min(profile.CommercialMaxSpanSec, fileDurSec * profile.CommercialMaxDurationRatio);
                if (span < profile.CommercialMinSpanSec || span > maxCommercialSpan)
                {
                    return null;
                }
            }
            else if (candidate.Kind == SegmentKind.Recap)
            {
                var maxRecapSpan = Math.Min(profile.RecapMaxSpanSec, fileDurSec * profile.RecapMaxDurationRatio);
                if (span < profile.RecapMinSpanSec || span > maxRecapSpan || candidate.StartSeconds > fileDurSec * profile.RecapMaxStartRatio)
                {
                    return null;
                }
            }
            else if (candidate.Kind == SegmentKind.Preview)
            {
                var maxPreviewSpan = Math.Min(profile.PreviewMaxSpanSec, fileDurSec * profile.PreviewMaxDurationRatio);
                if (span < profile.PreviewMinSpanSec || span > maxPreviewSpan || candidate.StartSeconds < fileDurSec * profile.PreviewMinStartRatio)
                {
                    return null;
                }
            }
        }

        return candidate;
    }

    private static List<CanonicalSegment> DeduplicateCrossKindOverlaps(List<CanonicalSegment> winners, SegmentGuardrailProfile profile)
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
                    overlapRatio >= profile.CommercialOverlapDropRatio)
                {
                    dropIndices.Add(i);
                    break;
                }

                // Third-party Recap/Intro overlapping a stronger Intro/Credits on the same span
                if (a.Provenance.OriginKind == SegmentOriginKind.ThirdPartyPlatform &&
                    b.Kind is SegmentKind.Intro or SegmentKind.Credits &&
                    overlapRatio >= profile.ThirdPartyOverlapDropRatio &&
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

        if (providerId.Equals("analyzer.chromaprint_tail_preview", StringComparison.OrdinalIgnoreCase))
        {
            return 28;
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
        IReadOnlyList<SegmentCandidate> ranked,
        SegmentGuardrailProfile profile)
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
                Math.Abs(p.StartSeconds - top.StartSeconds) <= profile.AgreementToleranceSec &&
                Math.Abs(p.EndSeconds - top.EndSeconds) <= profile.AgreementToleranceSec))
        {
            return SegmentVerificationState.AutoConfirmed;
        }

        if (peers.Any(p =>
                p.Provenance.OriginKind == top.Provenance.OriginKind &&
                p.Provenance.Confidence >= 0.75 &&
                (Math.Abs(p.StartSeconds - top.StartSeconds) >= profile.ConflictThresholdSec ||
                 Math.Abs(p.EndSeconds - top.EndSeconds) >= profile.ConflictThresholdSec)))
        {
            return SegmentVerificationState.Conflicted;
        }

        // Cross-tier credible disagreement (e.g. LocalAnalysis Chromaprint vs ThirdPartyPlatform TheIntroDB
        // or CentralRegistry differing by >= 12s): flag as Conflicted so the user is prompted to arbitrate.
        if (ArbitrationAdvisoryBuilder.IsCrossTierConflictEligiblePeer(top) &&
            peers.Any(p =>
                p.Provenance.OriginKind != top.Provenance.OriginKind &&
                ArbitrationAdvisoryBuilder.IsCrossTierConflictEligiblePeer(p) &&
                (Math.Abs(p.StartSeconds - top.StartSeconds) >= profile.CrossTierConflictThresholdSec ||
                 Math.Abs(p.EndSeconds - top.EndSeconds) >= profile.CrossTierConflictThresholdSec)))
        {
            return SegmentVerificationState.Conflicted;
        }

        return top.Provenance.VerificationState;
    }
}
