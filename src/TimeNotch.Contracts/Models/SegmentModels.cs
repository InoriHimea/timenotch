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

public sealed record CachedAudioFingerprint
{
    public required Guid MediaFileId { get; init; }
    public required string WindowKey { get; init; }
    public required long FileSizeBytes { get; init; }
    public required long LastWriteUtcTicks { get; init; }
    public required double WindowStartSeconds { get; init; }
    public required double WindowDurationSeconds { get; init; }
    public required uint[] Points { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public bool MatchesFileAndWindow(
        long expectedFileSizeBytes,
        long expectedLastWriteUtcTicks,
        double expectedWindowStartSeconds,
        double expectedWindowDurationSeconds) =>
        Points.Length > 0 &&
        FileSizeBytes == expectedFileSizeBytes &&
        LastWriteUtcTicks == expectedLastWriteUtcTicks &&
        Math.Abs(WindowStartSeconds - expectedWindowStartSeconds) <= 0.5 &&
        Math.Abs(WindowDurationSeconds - expectedWindowDurationSeconds) <= 1.0;

    public static byte[] EncodePoints(ReadOnlySpan<uint> points)
    {
        if (points.IsEmpty)
        {
            return [];
        }

        var bytes = new byte[points.Length * sizeof(uint)];
        for (var i = 0; i < points.Length; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * sizeof(uint), sizeof(uint)), points[i]);
        }

        return bytes;
    }

    public static uint[] DecodePoints(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < sizeof(uint))
        {
            return [];
        }

        var count = bytes.Length / sizeof(uint);
        var points = new uint[count];
        for (var i = 0; i < count; i++)
        {
            points[i] = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(i * sizeof(uint), sizeof(uint)));
        }

        return points;
    }
}
