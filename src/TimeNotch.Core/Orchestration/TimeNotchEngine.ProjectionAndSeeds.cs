// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using Microsoft.Extensions.Logging;
using TimeNotch.Contracts.Models;
using TimeNotch.Core.Arbitration;
using TimeNotch.Core.Delivery;

namespace TimeNotch.Core.Orchestration;

public sealed partial class TimeNotchEngine
{
    /// <summary>
    /// Pulls existing segments from a configured player connector (Jellyfin / Silo / Tofa / External)
    /// as ExternalSeed candidates with optional inverse-offset &amp; tail-5s normalization.
    /// ManualUser segments and Tombstones remain strictly protected by ProvenanceArbiter.
    /// </summary>
    public async Task<SeedPullSummary> PullSeedsFromConnectorAsync(
        string connectorId,
        EdlImportOptions? normalizeOptions = null,
        CancellationToken ct = default,
        Action<string, int, int>? onProgress = null)
    {
        var warnings = new List<string>();
        var connConfig = (await dataStore.Settings.ListConnectorsAsync(ct))
            .FirstOrDefault(c => c.ConnectorId == connectorId)
            ?? throw new InvalidOperationException($"Connector '{connectorId}' not found.");

        var connector = registry.SegmentConnectors.FirstOrDefault(
            c => c.PluginId.Equals(connConfig.PluginId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Connector plugin '{connConfig.PluginId}' is not registered.");

        var mounts = await dataStore.Settings.ListStorageMountsAsync(ct);
        var mountsById = mounts.ToDictionary(m => m.MountId, StringComparer.OrdinalIgnoreCase);
        var files = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
        var regConfig = RegistryConfigResolver.Resolve(
            await dataStore.Settings.GetRegistryConfigAsync(ct)).Config;

        var seriesCache = new Dictionary<Guid, MediaSeries?>();
        var checkedCount = 0;
        var matchedCount = 0;
        var importedCandidates = 0;
        var savedCanonical = 0;

        onProgress?.Invoke($"从 {connConfig.Name} 拉取存量时间轴种子", 0, Math.Max(1, files.Count));

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            checkedCount++;

            MediaSeries? series = null;
            if (file.SeriesId.HasValue && !seriesCache.TryGetValue(file.SeriesId.Value, out series))
            {
                series = await dataStore.MediaCatalog.GetSeriesAsync(file.SeriesId.Value, ct);
                seriesCache[file.SeriesId.Value] = series;
            }

            mountsById.TryGetValue(file.StorageMountId, out var mount);

            try
            {
                var binding = await connector.ResolveTargetMediaAsync(connConfig, series, file, mount, pathRemapper, ct);
                if (binding is null)
                {
                    onProgress?.Invoke($"拉取 {connConfig.Name} 种子 ({checkedCount}/{files.Count})", checkedCount, Math.Max(1, files.Count));
                    continue;
                }

                matchedCount++;
                var rawPulled = await connector.PullExistingSegmentsAsync(connConfig, file, binding, ct);
                var normalized = NormalizePulledSeeds(rawPulled, file, normalizeOptions, connConfig.Name);

                if (normalized.Count > 0)
                {
                    importedCandidates += normalized.Count;
                    var existingCandidates = await dataStore.Segments.GetCandidatesForFileAsync(file.MediaFileId, ct);
                    var sourceRef = $"player:{connConfig.Name}";
                    var mergedCandidates = existingCandidates
                        .Where(c => !(c.Provenance.OriginKind == SegmentOriginKind.ExternalSeed &&
                                      string.Equals(c.Provenance.UpstreamReference, sourceRef, StringComparison.OrdinalIgnoreCase)))
                        .Concat(normalized)
                        .ToList();
                    await dataStore.Segments.SaveCandidatesAsync(file.MediaFileId, mergedCandidates, ct);

                    var existing = await dataStore.Segments.GetSegmentsForFileAsync(file.MediaFileId, ct);
                    var tombstones = (await dataStore.Tombstones.ListTombstonesAsync(file.MediaFileId, ct))
                        .Select(t => t.Kind)
                        .ToHashSet();

                    var outcome = ProvenanceArbiter.ArbitrateForFile(
                        file,
                        existing,
                        normalized,
                        tombstones,
                        regConfig.DurationToleranceMs);

                    var winningKinds = outcome.WinningSegments.Select(w => w.Kind).ToHashSet();
                    foreach (var priorSeg in existing)
                    {
                        if (priorSeg.Provenance.OriginKind != SegmentOriginKind.ManualUser &&
                            !winningKinds.Contains(priorSeg.Kind))
                        {
                            await dataStore.Segments.DeleteCanonicalSegmentAsync(file.MediaFileId, priorSeg.Kind, ct);
                        }
                    }

                    foreach (var winner in outcome.WinningSegments)
                    {
                        await dataStore.Segments.UpsertCanonicalSegmentAsync(winner, ct);
                        savedCanonical++;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                warnings.Add($"{file.Title}: {ex.Message}");
            }

            onProgress?.Invoke($"拉取 {connConfig.Name} 种子 ({checkedCount}/{files.Count})", checkedCount, Math.Max(1, files.Count));
        }

        return new SeedPullSummary(
            connConfig.ConnectorId,
            connConfig.Name,
            checkedCount,
            matchedCount,
            importedCandidates,
            savedCanonical,
            warnings);
    }

    public async Task<ProjectAllSummary> ProjectScopeAsync(
        Guid? seriesId = null,
        int? seasonNumber = null,
        IReadOnlyList<Guid>? mediaFileIds = null,
        bool force = true,
        CancellationToken ct = default,
        Action<string, int, int>? onProgress = null)
    {
        List<MediaFileItem> files;
        if (mediaFileIds is { Count: > 0 })
        {
            files = [];
            foreach (var id in mediaFileIds.Distinct())
            {
                var f = await dataStore.MediaCatalog.GetMediaFileAsync(id, ct);
                if (f is not null) files.Add(f);
            }
        }
        else if (seriesId.HasValue)
        {
            var allInSeries = await dataStore.MediaCatalog.ListMediaFilesAsync(seriesId: seriesId.Value, ct: ct);
            files = seasonNumber.HasValue
                ? [.. allInSeries.Where(f => f.EffectiveSeasonNumber == seasonNumber.Value || f.SeasonNumber == seasonNumber.Value)]
                : [.. allInSeries];
        }
        else
        {
            files = [.. await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct)];
        }

        var totalOps = 0;
        var failedOps = 0;

        onProgress?.Invoke($"定向多端下发 ({files.Count} 个文件)", 0, Math.Max(1, files.Count));

        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var file = files[i];
            var (succeeded, failed) = await ProjectFileToEnabledConnectorsDetailedAsync(file.MediaFileId, force: force, ct);
            totalOps += succeeded;
            failedOps += failed;
            onProgress?.Invoke($"下发 {file.SeriesTitle ?? file.Title}", i + 1, Math.Max(1, files.Count));
        }

        if (failedOps > 0)
        {
            await DispatchNotificationsAsync(
                "projection_error",
                $"TimeNotch 多端下发存在 {failedOps} 次失败",
                $"共处理 {files.Count} 个媒体文件，成功投射 {totalOps} 次，失败 {failedOps} 次，请在控制台「投射流水」排查。",
                new Dictionary<string, string>
                {
                    ["event"] = "projection_error",
                    ["filesProcessed"] = files.Count.ToString(),
                    ["projectedOperations"] = totalOps.ToString(),
                    ["failedOperations"] = failedOps.ToString()
                },
                ct);
        }

        return new ProjectAllSummary(files.Count, totalOps, failedOps);
    }

    public Task<ProjectAllSummary> ProjectAllFilesAsync(
        CancellationToken ct = default,
        Action<string, int, int>? onProgress = null)
        => ProjectScopeAsync(null, null, null, force: true, ct, onProgress);

    public async Task<BatchOperationSummary> BatchVerifyFilesAsync(
        IReadOnlyList<Guid> mediaFileIds,
        IReadOnlyCollection<SegmentKind>? kinds = null,
        bool projectAfter = true,
        CancellationToken ct = default)
    {
        var filesAffected = 0;
        var segmentsUpdated = 0;
        var projectedOps = 0;
        var warnings = new List<string>();
        var kindFilter = kinds is { Count: > 0 } ? kinds.ToHashSet() : null;

        foreach (var fileId in mediaFileIds.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            var segs = await dataStore.Segments.GetSegmentsForFileAsync(fileId, ct);
            var touched = false;
            foreach (var seg in segs)
            {
                if (kindFilter is not null && !kindFilter.Contains(seg.Kind)) continue;
                if (seg.Provenance.VerificationState == SegmentVerificationState.UserVerified &&
                    seg.Provenance.OriginKind == SegmentOriginKind.ManualUser)
                {
                    continue;
                }

                var updated = seg with
                {
                    Provenance = seg.Provenance with
                    {
                        OriginKind = SegmentOriginKind.ManualUser,
                        VerificationState = SegmentVerificationState.UserVerified,
                        Confidence = 1.0,
                        VerifiedAtUtc = DateTimeOffset.UtcNow
                    },
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                };
                await dataStore.Segments.UpsertCanonicalSegmentAsync(updated, ct);
                segmentsUpdated++;
                touched = true;
            }

            if (touched)
            {
                filesAffected++;
                if (projectAfter)
                {
                    projectedOps += await ProjectFileToEnabledConnectorsAsync(fileId, force: true, ct);
                }
            }
        }

        return new BatchOperationSummary(filesAffected, segmentsUpdated, 0, projectedOps, warnings);
    }

    public async Task<BatchOperationSummary> BatchApplySegmentTemplateAsync(
        Guid sourceMediaFileId,
        IReadOnlyList<Guid> targetMediaFileIds,
        IReadOnlyCollection<SegmentKind> kinds,
        bool relativeTailForCredits = true,
        bool overwriteManual = false,
        bool projectAfter = true,
        CancellationToken ct = default)
    {
        var sourceFile = await dataStore.MediaCatalog.GetMediaFileAsync(sourceMediaFileId, ct)
                         ?? throw new InvalidOperationException($"Source file {sourceMediaFileId} not found.");
        var sourceSegs = (await dataStore.Segments.GetSegmentsForFileAsync(sourceMediaFileId, ct))
            .Where(s => kinds.Contains(s.Kind))
            .ToList();

        if (sourceSegs.Count == 0)
        {
            return new BatchOperationSummary(0, 0, 0, 0, ["源单集不存在所选类型的片段，未执行套用。"]);
        }

        var sourceDurSec = sourceFile.DurationMs / 1000.0;
        var filesAffected = 0;
        var segmentsUpdated = 0;
        var skippedProtected = 0;
        var projectedOps = 0;
        var warnings = new List<string>();

        foreach (var targetId in targetMediaFileIds.Distinct().Where(id => id != sourceMediaFileId))
        {
            ct.ThrowIfCancellationRequested();
            var targetFile = await dataStore.MediaCatalog.GetMediaFileAsync(targetId, ct);
            if (targetFile is null) continue;

            var targetDurSec = targetFile.DurationMs / 1000.0;
            var existing = await dataStore.Segments.GetSegmentsForFileAsync(targetId, ct);
            var tombstones = (await dataStore.Tombstones.ListTombstonesAsync(targetId, ct)).Select(t => t.Kind).ToHashSet();
            var touched = false;

            foreach (var src in sourceSegs)
            {
                var prior = existing.FirstOrDefault(s => s.Kind == src.Kind);
                var isProtected = tombstones.Contains(src.Kind) ||
                                  prior?.Provenance.OriginKind == SegmentOriginKind.ManualUser;
                if (isProtected && !overwriteManual)
                {
                    skippedProtected++;
                    continue;
                }

                double start = src.StartSeconds;
                double end = src.EndSeconds;

                if (relativeTailForCredits &&
                    src.Kind is SegmentKind.Credits or SegmentKind.Preview &&
                    sourceDurSec > 30 && targetDurSec > 30)
                {
                    var distStartFromEnd = Math.Max(0, sourceDurSec - src.StartSeconds);
                    var distEndFromEnd = Math.Max(0, sourceDurSec - src.EndSeconds);
                    start = Math.Max(0, targetDurSec - distStartFromEnd);
                    end = Math.Clamp(targetDurSec - distEndFromEnd, start + 1, targetDurSec);
                }
                else if (targetDurSec > 0)
                {
                    start = Math.Clamp(start, 0, Math.Max(0, targetDurSec - 1));
                    end = Math.Clamp(end, start + 1, targetDurSec);
                }

                if (end - start < 2.0)
                {
                    warnings.Add($"{targetFile.Title} 的 {src.Kind} 套用后区间过短，已跳过。");
                    continue;
                }

                await dataStore.Tombstones.RemoveTombstoneAsync(targetId, src.Kind, ct);
                var applied = new CanonicalSegment
                {
                    SegmentId = prior?.SegmentId ?? Guid.NewGuid(),
                    MediaFileId = targetId,
                    SeriesId = targetFile.SeriesId,
                    Kind = src.Kind,
                    StartSeconds = Math.Round(start, 3),
                    EndSeconds = Math.Round(end, 3),
                    DurationMs = targetFile.DurationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.ManualUser,
                        ProviderId = "user.season_template",
                        Confidence = 1.0,
                        VerificationState = SegmentVerificationState.UserVerified,
                        UpstreamReference = $"template:{sourceMediaFileId:N}",
                        CreatedAtUtc = prior?.Provenance.CreatedAtUtc ?? DateTimeOffset.UtcNow,
                        VerifiedAtUtc = DateTimeOffset.UtcNow
                    },
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                };

                await dataStore.Segments.UpsertCanonicalSegmentAsync(applied, ct);
                segmentsUpdated++;
                touched = true;
            }

            if (touched)
            {
                filesAffected++;
                if (projectAfter)
                {
                    projectedOps += await ProjectFileToEnabledConnectorsAsync(targetId, force: true, ct);
                }
            }
        }

        return new BatchOperationSummary(filesAffected, segmentsUpdated, skippedProtected, projectedOps, warnings);
    }

    public async Task DispatchNotificationsAsync(
        string eventType,
        string title,
        string message,
        Dictionary<string, string>? metadata = null,
        CancellationToken ct = default)
    {
        var meta = metadata is not null
            ? new Dictionary<string, string>(metadata, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        meta["event"] = eventType;

        foreach (var channel in registry.NotificationChannels)
        {
            try
            {
                await channel.NotifyAsync(title, message, meta, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Notification channel {ChannelId} failed for event {Event}", channel.PluginId, eventType);
            }
        }
    }

    private static IReadOnlyList<SegmentCandidate> NormalizePulledSeeds(
        IReadOnlyList<SegmentCandidate> raw,
        MediaFileItem file,
        EdlImportOptions? options,
        string connectorName)
    {
        var durSec = file.DurationMs > 0 ? file.DurationMs / 1000.0 : 0.0;
        var result = new List<SegmentCandidate>(raw.Count);

        foreach (var item in raw)
        {
            var start = item.StartSeconds;
            var end = item.EndSeconds;
            double? invStart = null;
            double? invEnd = null;
            var restoredTail = false;

            if (options is { InverseOffsetEnabled: true })
            {
                if (Math.Abs(options.HistoricalStartOffsetSeconds) > 1e-6 && start > 0.001)
                {
                    start = Math.Max(0.0, start - options.HistoricalStartOffsetSeconds);
                    invStart = -options.HistoricalStartOffsetSeconds;
                }

                if (Math.Abs(options.HistoricalEndOffsetSeconds) > 1e-6)
                {
                    end = durSec > 0 ? Math.Min(durSec, end - options.HistoricalEndOffsetSeconds) : end - options.HistoricalEndOffsetSeconds;
                    invEnd = -options.HistoricalEndOffsetSeconds;
                }
            }

            if (options is { RestoreTailBufferTruncation: true } &&
                durSec > 0 &&
                (item.Kind == SegmentKind.Credits || item.Kind == SegmentKind.Preview) &&
                options.HistoricalTailBufferSeconds > 0)
            {
                var remainingTail = durSec - end;
                if (Math.Abs(remainingTail - options.HistoricalTailBufferSeconds) <= options.TailRestoreToleranceSeconds)
                {
                    end = durSec;
                    restoredTail = true;
                }
            }

            if (end <= start)
            {
                continue;
            }

            result.Add(item with
            {
                StartSeconds = Math.Round(start, 3),
                EndSeconds = Math.Round(end, 3),
                DurationMs = file.DurationMs > 0 ? file.DurationMs : item.DurationMs,
                Provenance = item.Provenance with
                {
                    OriginKind = SegmentOriginKind.ExternalSeed,
                    ProviderId = string.IsNullOrWhiteSpace(item.Provenance.ProviderId) ? "seed.player_import" : item.Provenance.ProviderId,
                    UpstreamReference = item.Provenance.UpstreamReference ?? $"player:{connectorName}",
                    AppliedInverseOffsetStartSec = invStart,
                    AppliedInverseOffsetEndSec = invEnd,
                    RestoredTailCap = restoredTail
                }
            });
        }

        return result;
    }

    public async Task<CanonicalSegment> SaveManualSegmentAsync(
        Guid mediaFileId,
        SegmentKind kind,
        double startSeconds,
        double endSeconds,
        CancellationToken ct = default)
    {
        var file = await dataStore.MediaCatalog.GetMediaFileAsync(mediaFileId, ct)
                   ?? throw new InvalidOperationException($"MediaFile {mediaFileId} not found.");

        // Explicit manual creation clears any prior tombstone for this kind
        await dataStore.Tombstones.RemoveTombstoneAsync(mediaFileId, kind, ct);

        var existing = (await dataStore.Segments.GetSegmentsForFileAsync(mediaFileId, ct))
            .FirstOrDefault(s => s.Kind == kind);

        var segment = new CanonicalSegment
        {
            SegmentId = existing?.SegmentId ?? Guid.NewGuid(),
            MediaFileId = mediaFileId,
            SeriesId = file.SeriesId,
            Kind = kind,
            StartSeconds = Math.Round(startSeconds, 3),
            EndSeconds = Math.Round(endSeconds, 3),
            DurationMs = file.DurationMs,
            Provenance = new SegmentProvenance
            {
                OriginKind = SegmentOriginKind.ManualUser,
                ProviderId = "user.workbench",
                Confidence = 1.0,
                VerificationState = SegmentVerificationState.UserVerified,
                CreatedAtUtc = existing?.Provenance.CreatedAtUtc ?? DateTimeOffset.UtcNow,
                VerifiedAtUtc = DateTimeOffset.UtcNow
            },
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        var saved = await dataStore.Segments.UpsertCanonicalSegmentAsync(segment, ct);
        await AppendFileAuditAsync(
            mediaFileId,
            kind,
            existing is null ? "ManualCreate" : "ManualUpdate",
            existing?.StartSeconds,
            existing?.EndSeconds,
            saved.StartSeconds,
            saved.EndSeconds,
            saved.Provenance.ProviderId,
            "精修台人工保存",
            ct);
        await ProjectFileToEnabledConnectorsAsync(mediaFileId, force: true, ct);
        return saved;
    }

    public async Task DeleteSegmentWithTombstoneAsync(
        Guid mediaFileId,
        SegmentKind kind,
        string reason = "Deleted in workbench",
        CancellationToken ct = default)
    {
        var existing = (await dataStore.Segments.GetSegmentsForFileAsync(mediaFileId, ct))
            .FirstOrDefault(s => s.Kind == kind);
        await dataStore.Segments.DeleteCanonicalSegmentAsync(mediaFileId, kind, ct);
        await dataStore.Tombstones.UpsertTombstoneAsync(new SegmentTombstone
        {
            MediaFileId = mediaFileId,
            Kind = kind,
            Reason = reason,
            CreatedBy = "user",
            CreatedAtUtc = DateTimeOffset.UtcNow
        }, ct);
        await AppendFileAuditAsync(
            mediaFileId,
            kind,
            "ManualDeleteTombstone",
            existing?.StartSeconds,
            existing?.EndSeconds,
            null,
            null,
            existing?.Provenance.ProviderId,
            reason,
            ct);

        await ProjectFileToEnabledConnectorsAsync(mediaFileId, force: true, ct);
    }

    public async Task<int> ProjectFileToEnabledConnectorsAsync(
        Guid mediaFileId,
        bool force = false,
        CancellationToken ct = default)
    {
        var (succeeded, _) = await ProjectFileToEnabledConnectorsDetailedAsync(mediaFileId, force, ct);
        return succeeded;
    }

    private async Task<(int Succeeded, int Failed)> ProjectFileToEnabledConnectorsDetailedAsync(
        Guid mediaFileId,
        bool force = false,
        CancellationToken ct = default)
    {
        var file = await dataStore.MediaCatalog.GetMediaFileAsync(mediaFileId, ct);
        if (file is null)
        {
            return (0, 0);
        }

        var series = file.SeriesId.HasValue
            ? await dataStore.MediaCatalog.GetSeriesAsync(file.SeriesId.Value, ct)
            : null;
        var mounts = await dataStore.Settings.ListStorageMountsAsync(ct);
        var mount = mounts.FirstOrDefault(m => m.MountId == file.StorageMountId);
        var canonical = await dataStore.Segments.GetSegmentsForFileAsync(mediaFileId, ct);
        var connectors = (await dataStore.Settings.ListConnectorsAsync(ct))
            .Where(c => c.Enabled && (force || c.AutoProjectOnChange))
            .ToList();

        var globalPolicy = await GetGlobalDeliveryPolicyAsync(ct);
        var operations = 0;
        var failed = 0;
        var pipeline = PolicyPipeline;

        foreach (var rawConnConfig in connectors)
        {
            var connConfig = DeliveryPolicyResolver.ApplyEffectivePolicy(rawConnConfig, globalPolicy);
            var connector = registry.SegmentConnectors.FirstOrDefault(
                c => c.PluginId.Equals(connConfig.PluginId, StringComparison.OrdinalIgnoreCase));
            if (connector is null)
            {
                continue;
            }

            var projected = pipeline.Transform(connConfig, series, file, canonical);
            var payloadHash = DeliveryPolicyPipeline.ComputePayloadHash(projected);

            if (!force)
            {
                var priorJournals = await dataStore.Projections.ListJournalsAsync(connConfig.ConnectorId, mediaFileId, ct);
                if (priorJournals.Any(j => j.Status == ProjectionStatus.Synced && j.PayloadHash == payloadHash))
                {
                    continue; // Idempotent skip
                }
            }

            try
            {
                var binding = await connector.ResolveTargetMediaAsync(connConfig, series, file, mount, pathRemapper, ct);
                if (binding is null)
                {
                    await dataStore.Projections.UpsertJournalAsync(new ProjectionJournalEntry
                    {
                        ConnectorId = connConfig.ConnectorId,
                        MediaFileId = mediaFileId,
                        Kind = SegmentKind.Intro,
                        ProjectedKind = "unmatched",
                        PayloadHash = payloadHash,
                        Status = ProjectionStatus.SkippedByPolicy,
                        LastError = "Target media item not matched on connector.",
                        AttemptCount = 1,
                        ProjectedAtUtc = DateTimeOffset.UtcNow
                    }, ct);
                    continue;
                }

                await connector.PushSegmentsAsync(connConfig, file, mount, binding, projected, ct);
                operations++;

                if (projected.Count == 0)
                {
                    await dataStore.Projections.UpsertJournalAsync(new ProjectionJournalEntry
                    {
                        ConnectorId = connConfig.ConnectorId,
                        MediaFileId = mediaFileId,
                        TargetItemId = binding.TargetItemId,
                        TargetFileId = binding.TargetFileId,
                        Kind = SegmentKind.Intro,
                        ProjectedKind = "cleared",
                        PayloadHash = payloadHash,
                        Status = ProjectionStatus.Deleted,
                        AttemptCount = 1,
                        ProjectedAtUtc = DateTimeOffset.UtcNow
                    }, ct);
                }
                else
                {
                    foreach (var p in projected)
                    {
                        await dataStore.Projections.UpsertJournalAsync(new ProjectionJournalEntry
                        {
                            ConnectorId = connConfig.ConnectorId,
                            MediaFileId = mediaFileId,
                            TargetItemId = binding.TargetItemId,
                            TargetFileId = binding.TargetFileId,
                            Kind = p.SourceKind,
                            ProjectedKind = p.TargetKindName,
                            ProjectedStartSeconds = p.StartSeconds,
                            ProjectedEndSeconds = p.EndSeconds,
                            PayloadHash = payloadHash,
                            Status = ProjectionStatus.Synced,
                            AttemptCount = 1,
                            ProjectedAtUtc = DateTimeOffset.UtcNow
                        }, ct);
                    }
                }
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogWarning(ex, "Projection to connector {ConnectorName} failed for {File}", connConfig.Name, file.Title);
                await dataStore.Projections.UpsertJournalAsync(new ProjectionJournalEntry
                {
                    ConnectorId = connConfig.ConnectorId,
                    MediaFileId = mediaFileId,
                    Kind = SegmentKind.Intro,
                    ProjectedKind = "error",
                    PayloadHash = payloadHash,
                    Status = ProjectionStatus.Failed,
                    LastError = ex.Message,
                    AttemptCount = 1,
                    ProjectedAtUtc = DateTimeOffset.UtcNow
                }, ct);
            }
        }

        return (operations, failed);
    }

}
