// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Text.Json;
using Microsoft.Extensions.Logging;
using TimeNotch.Contracts.Models;

namespace TimeNotch.Core.Orchestration;

public sealed record SegmentAuditEntry(
    Guid AuditId,
    Guid MediaFileId,
    SegmentKind Kind,
    string Action,
    double? OldStartSeconds,
    double? OldEndSeconds,
    double? NewStartSeconds,
    double? NewEndSeconds,
    string? ProviderId,
    string? Note,
    DateTimeOffset TimestampUtc);

public sealed partial class TimeNotchEngine
{
    private const string AuditSettingKeyPrefix = "audit.file.";
    private const int MaxAuditEntriesPerFile = 30;

    public async Task<IReadOnlyList<SegmentAuditEntry>> GetFileAuditHistoryAsync(
        Guid mediaFileId,
        CancellationToken ct = default)
    {
        var raw = await dataStore.Settings.GetKeyValueAsync(AuditSettingKeyPrefix + mediaFileId.ToString("N"), ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<SegmentAuditEntry>>(raw, PolicyJsonOptions) ?? [];
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to deserialize audit log for file {FileId}", mediaFileId);
            return [];
        }
    }

    internal async Task AppendFileAuditAsync(
        Guid mediaFileId,
        SegmentKind kind,
        string action,
        double? oldStart,
        double? oldEnd,
        double? newStart,
        double? newEnd,
        string? providerId,
        string? note,
        CancellationToken ct = default)
    {
        var list = (await GetFileAuditHistoryAsync(mediaFileId, ct)).ToList();
        list.Insert(0, new SegmentAuditEntry(
            Guid.NewGuid(),
            mediaFileId,
            kind,
            action,
            oldStart.HasValue ? Math.Round(oldStart.Value, 3) : null,
            oldEnd.HasValue ? Math.Round(oldEnd.Value, 3) : null,
            newStart.HasValue ? Math.Round(newStart.Value, 3) : null,
            newEnd.HasValue ? Math.Round(newEnd.Value, 3) : null,
            providerId,
            note,
            DateTimeOffset.UtcNow));

        if (list.Count > MaxAuditEntriesPerFile)
        {
            list = list.Take(MaxAuditEntriesPerFile).ToList();
        }

        var json = JsonSerializer.Serialize(list, PolicyJsonOptions);
        await dataStore.Settings.SetKeyValueAsync(AuditSettingKeyPrefix + mediaFileId.ToString("N"), json, ct);
    }

    /// <summary>
    /// Shifts the start/end timestamps of an existing segment kind across multiple files by relative deltas.
    /// Protects ManualUser/UserVerified segments and tombstones by default unless overwriteManual is true.
    /// </summary>
    public async Task<BatchOperationSummary> BatchNudgeSegmentsAsync(
        IReadOnlyList<Guid> mediaFileIds,
        SegmentKind kind,
        double startDeltaSeconds,
        double endDeltaSeconds,
        bool overwriteManual = false,
        bool lockAsVerified = false,
        bool projectAfter = true,
        CancellationToken ct = default)
    {
        var updated = 0;
        var skipped = 0;
        var projectedOps = 0;

        foreach (var fileId in mediaFileIds.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            var file = await dataStore.MediaCatalog.GetMediaFileAsync(fileId, ct);
            if (file is null)
            {
                skipped++;
                continue;
            }

            if (await dataStore.Tombstones.HasTombstoneAsync(fileId, kind, ct))
            {
                skipped++;
                continue;
            }

            var existing = (await dataStore.Segments.GetSegmentsForFileAsync(fileId, ct))
                .FirstOrDefault(s => s.Kind == kind);
            if (existing is null)
            {
                skipped++;
                continue;
            }

            var isProtected = existing.Provenance.OriginKind == SegmentOriginKind.ManualUser ||
                              existing.Provenance.VerificationState == SegmentVerificationState.UserVerified;
            if (isProtected && !overwriteManual)
            {
                skipped++;
                continue;
            }

            var durSec = file.DurationMs > 0 ? file.DurationMs / 1000.0 : double.MaxValue;
            var newStart = Math.Clamp(existing.StartSeconds + startDeltaSeconds, 0.0, durSec);
            var newEnd = Math.Clamp(existing.EndSeconds + endDeltaSeconds, 0.0, durSec);
            if (newEnd - newStart < 3.0)
            {
                skipped++;
                continue;
            }

            var updatedSeg = existing with
            {
                StartSeconds = Math.Round(newStart, 3),
                EndSeconds = Math.Round(newEnd, 3),
                Provenance = lockAsVerified
                    ? existing.Provenance with
                    {
                        OriginKind = SegmentOriginKind.ManualUser,
                        ProviderId = "user.batch_nudge",
                        VerificationState = SegmentVerificationState.UserVerified,
                        Confidence = 1.0,
                        VerifiedAtUtc = DateTimeOffset.UtcNow
                    }
                    : existing.Provenance,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };

            await dataStore.Segments.UpsertCanonicalSegmentAsync(updatedSeg, ct);
            await AppendFileAuditAsync(
                fileId,
                kind,
                "BatchNudge",
                existing.StartSeconds,
                existing.EndSeconds,
                updatedSeg.StartSeconds,
                updatedSeg.EndSeconds,
                updatedSeg.Provenance.ProviderId,
                $"Δstart={startDeltaSeconds:+0.##;-0.##;0}s, Δend={endDeltaSeconds:+0.##;-0.##;0}s",
                ct);

            updated++;
            if (projectAfter)
            {
                projectedOps += await ProjectFileToEnabledConnectorsAsync(fileId, force: true, ct);
            }
        }

        return new BatchOperationSummary(mediaFileIds.Count, updated, skipped, projectedOps, []);
    }

    /// <summary>
    /// Adopts the best candidate from a specific provider (e.g. analyzer.chapter, analyzer.chromaprint, seed.edl)
    /// across multiple files for a given segment kind.
    /// </summary>
    public async Task<BatchOperationSummary> BatchAdoptProviderAsync(
        IReadOnlyList<Guid> mediaFileIds,
        SegmentKind kind,
        string providerId,
        bool overwriteManual = false,
        bool lockAsVerified = false,
        bool projectAfter = true,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(providerId))
        {
            throw new ArgumentException("providerId is required.", nameof(providerId));
        }

        var needle = providerId.Trim();
        var updated = 0;
        var skipped = 0;
        var projectedOps = 0;

        foreach (var fileId in mediaFileIds.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            var file = await dataStore.MediaCatalog.GetMediaFileAsync(fileId, ct);
            if (file is null)
            {
                skipped++;
                continue;
            }

            if (await dataStore.Tombstones.HasTombstoneAsync(fileId, kind, ct))
            {
                skipped++;
                continue;
            }

            var existing = (await dataStore.Segments.GetSegmentsForFileAsync(fileId, ct))
                .FirstOrDefault(s => s.Kind == kind);
            var isProtected = existing is not null &&
                              (existing.Provenance.OriginKind == SegmentOriginKind.ManualUser ||
                               existing.Provenance.VerificationState == SegmentVerificationState.UserVerified);
            if (isProtected && !overwriteManual)
            {
                skipped++;
                continue;
            }

            var candidates = await dataStore.Segments.GetCandidatesForFileAsync(fileId, ct);
            var match = candidates
                .Where(c => c.Kind == kind &&
                            (c.Provenance.ProviderId.Equals(needle, StringComparison.OrdinalIgnoreCase) ||
                             c.Provenance.ProviderId.StartsWith(needle, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(c => c.Provenance.Confidence)
                .FirstOrDefault();

            if (match is null || match.EndSeconds <= match.StartSeconds)
            {
                skipped++;
                continue;
            }

            var prov = lockAsVerified
                ? match.Provenance with
                {
                    VerificationState = SegmentVerificationState.UserVerified,
                    VerifiedAtUtc = DateTimeOffset.UtcNow
                }
                : match.Provenance;

            var adopted = new CanonicalSegment
            {
                SegmentId = existing?.SegmentId ?? Guid.NewGuid(),
                MediaFileId = fileId,
                SeriesId = file.SeriesId,
                Kind = kind,
                StartSeconds = Math.Round(match.StartSeconds, 3),
                EndSeconds = Math.Round(match.EndSeconds, 3),
                DurationMs = file.DurationMs > 0 ? file.DurationMs : match.DurationMs,
                Provenance = prov,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };

            await dataStore.Segments.UpsertCanonicalSegmentAsync(adopted, ct);
            await AppendFileAuditAsync(
                fileId,
                kind,
                "BatchAdoptProvider",
                existing?.StartSeconds,
                existing?.EndSeconds,
                adopted.StartSeconds,
                adopted.EndSeconds,
                adopted.Provenance.ProviderId,
                $"采纳来源 {needle}",
                ct);

            updated++;
            if (projectAfter)
            {
                projectedOps += await ProjectFileToEnabledConnectorsAsync(fileId, force: true, ct);
            }
        }

        return new BatchOperationSummary(mediaFileIds.Count, updated, skipped, projectedOps, []);
    }
}
