// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

namespace TimeNotch.Contracts.Models;

public sealed record ExternalProviderIds
{
    public string? TmdbId { get; init; }
    public string? TvdbId { get; init; }
    public string? ImdbId { get; init; }
    public string? MalId { get; init; }
    public string? AniListId { get; init; }
    public string? AniDbId { get; init; }
    public string? BangumiId { get; init; }
    public string? TraktId { get; init; }
    public Dictionary<string, string> Extra { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public bool HasAny =>
        !string.IsNullOrWhiteSpace(TmdbId) ||
        !string.IsNullOrWhiteSpace(TvdbId) ||
        !string.IsNullOrWhiteSpace(ImdbId) ||
        !string.IsNullOrWhiteSpace(MalId) ||
        !string.IsNullOrWhiteSpace(AniListId) ||
        !string.IsNullOrWhiteSpace(AniDbId) ||
        !string.IsNullOrWhiteSpace(BangumiId) ||
        !string.IsNullOrWhiteSpace(TraktId) ||
        Extra.Count > 0;

    public ExternalProviderIds MergeWithFallback(ExternalProviderIds? fallback)
    {
        if (fallback is null)
        {
            return this;
        }

        var mergedExtra = new Dictionary<string, string>(fallback.Extra, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in Extra)
        {
            if (!string.IsNullOrWhiteSpace(kv.Value))
            {
                mergedExtra[kv.Key] = kv.Value;
            }
        }

        return new ExternalProviderIds
        {
            TmdbId = FirstNonEmpty(TmdbId, fallback.TmdbId),
            TvdbId = FirstNonEmpty(TvdbId, fallback.TvdbId),
            ImdbId = FirstNonEmpty(ImdbId, fallback.ImdbId),
            MalId = FirstNonEmpty(MalId, fallback.MalId),
            AniListId = FirstNonEmpty(AniListId, fallback.AniListId),
            AniDbId = FirstNonEmpty(AniDbId, fallback.AniDbId),
            BangumiId = FirstNonEmpty(BangumiId, fallback.BangumiId),
            TraktId = FirstNonEmpty(TraktId, fallback.TraktId),
            Extra = mergedExtra
        };
    }

    private static string? FirstNonEmpty(string? primary, string? secondary) =>
        !string.IsNullOrWhiteSpace(primary) ? primary.Trim() : secondary?.Trim();
}

public sealed record SegmentProvenance
{
    public required SegmentOriginKind OriginKind { get; init; }
    public required string ProviderId { get; init; }
    public double Confidence { get; init; } = 1.0;
    public SegmentVerificationState VerificationState { get; init; } = SegmentVerificationState.Unverified;
    public string? AnalyzerVersion { get; init; }
    public string? UpstreamReference { get; init; }
    public double? AppliedInverseOffsetStartSec { get; init; }
    public double? AppliedInverseOffsetEndSec { get; init; }
    public bool RestoredTailCap { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? VerifiedAtUtc { get; init; }

    public string ToBadgeLabel()
    {
        var suffix = ProviderId.Contains('.')
            ? ProviderId[(ProviderId.IndexOf('.') + 1)..].ToUpperInvariant()
            : ProviderId.ToUpperInvariant();

        return OriginKind switch
        {
            SegmentOriginKind.ManualUser => VerificationState == SegmentVerificationState.UserVerified
                ? "USER · VERIFIED"
                : $"USER · {suffix}",
            SegmentOriginKind.CentralRegistry => "REGISTRY · SYNCED",
            SegmentOriginKind.ExternalSeed => $"SEED · {suffix}",
            SegmentOriginKind.LocalAnalysis => $"LOCAL · {suffix}",
            SegmentOriginKind.ThirdPartyPlatform => $"COMMUNITY · {suffix}",
            _ => suffix
        };
    }
}

public sealed record CanonicalSegment
{
    public Guid SegmentId { get; init; } = Guid.NewGuid();
    public required Guid MediaFileId { get; init; }
    public Guid? SeriesId { get; init; }
    public required SegmentKind Kind { get; init; }
    public required double StartSeconds { get; init; }
    public required double EndSeconds { get; init; }
    public long DurationMs { get; init; }
    public string? AudioSignatureHash { get; init; }
    public required SegmentProvenance Provenance { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public double LengthSeconds => Math.Max(0, EndSeconds - StartSeconds);
}

public sealed record SegmentCandidate
{
    public Guid CandidateId { get; init; } = Guid.NewGuid();
    public required Guid MediaFileId { get; init; }
    public required SegmentKind Kind { get; init; }
    public required double StartSeconds { get; init; }
    public required double EndSeconds { get; init; }
    public long DurationMs { get; init; }
    public required SegmentProvenance Provenance { get; init; }
}

public sealed record SegmentTombstone
{
    public Guid TombstoneId { get; init; } = Guid.NewGuid();
    public required Guid MediaFileId { get; init; }
    public required SegmentKind Kind { get; init; }
    public string Reason { get; init; } = "Deleted by user";
    public string CreatedBy { get; init; } = "user";
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public static class DurationVariantMatcher
{
    public const long DefaultToleranceMs = 1500;

    public static bool IsMatch(long fileDurationMs, long candidateDurationMs, long toleranceMs = DefaultToleranceMs)
    {
        if (fileDurationMs <= 0 || candidateDurationMs <= 0)
        {
            return true;
        }

        return Math.Abs(fileDurationMs - candidateDurationMs) <= Math.Max(0, toleranceMs);
    }
}
