// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Text.Json;
using Microsoft.Extensions.Logging;
using TimeNotch.Contracts.Models;
using TimeNotch.Core.Delivery;

namespace TimeNotch.Core.Orchestration;

public sealed partial class TimeNotchEngine
{
    public async Task<ConnectorReconcileReport?> GetLastReconcileReportAsync(
        string connectorId,
        CancellationToken ct = default)
    {
        var raw = await dataStore.Settings.GetKeyValueAsync(DeliveryReconciler.LastReportKeyPrefix + connectorId, ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ConnectorReconcileReport>(raw, PolicyJsonOptions);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to deserialize cached reconcile report for connector {ConnectorId}", connectorId);
            return null;
        }
    }

    /// <summary>
    /// Reads back actual segments from a target player connector and compares them against
    /// TimeNotch's effective policy-projected expectations, optionally repairing drifted/missing items.
    /// </summary>
    public async Task<ConnectorReconcileReport> ReconcileConnectorAsync(
        string connectorId,
        Guid? seriesId = null,
        bool autoRepair = false,
        double toleranceSeconds = DeliveryReconciler.DefaultToleranceSeconds,
        CancellationToken ct = default,
        Action<string, int, int>? onProgress = null)
    {
        var connectors = await dataStore.Settings.ListConnectorsAsync(ct);
        var rawConnConfig = connectors.FirstOrDefault(c => c.ConnectorId.Equals(connectorId, StringComparison.OrdinalIgnoreCase))
                            ?? throw new KeyNotFoundException($"Connector '{connectorId}' not found.");

        var connector = registry.SegmentConnectors.FirstOrDefault(
                            c => c.PluginId.Equals(rawConnConfig.PluginId, StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException($"Connector plugin '{rawConnConfig.PluginId}' is not loaded.");

        var globalPolicy = await GetGlobalDeliveryPolicyAsync(ct);
        var connConfig = DeliveryPolicyResolver.ApplyEffectivePolicy(rawConnConfig, globalPolicy);

        var mounts = (await dataStore.Settings.ListStorageMountsAsync(ct))
            .ToDictionary(m => m.MountId, StringComparer.OrdinalIgnoreCase);
        var seriesById = (await dataStore.MediaCatalog.ListSeriesAsync(ct))
            .ToDictionary(s => s.SeriesId);
        var files = await dataStore.MediaCatalog.ListMediaFilesAsync(seriesId, null, ct);

        var pipeline = PolicyPipeline;
        var items = new List<ReconcileFileItem>();
        var synced = 0;
        var drifted = 0;
        var missing = 0;
        var extra = 0;
        var unresolved = 0;
        var failed = 0;
        var repaired = 0;

        var total = files.Count;
        var processed = 0;
        onProgress?.Invoke($"开始回读校验 {connConfig.Name}", 0, Math.Max(1, total));

        foreach (var file in files.OrderBy(f => f.SeriesTitle).ThenBy(f => f.SeasonNumber ?? 0).ThenBy(f => f.EpisodeNumber ?? 0))
        {
            ct.ThrowIfCancellationRequested();
            processed++;

            var canonical = await dataStore.Segments.GetSegmentsForFileAsync(file.MediaFileId, ct);
            var series = file.SeriesId.HasValue && seriesById.TryGetValue(file.SeriesId.Value, out var s) ? s : null;
            var expected = pipeline.Transform(connConfig, series, file, canonical);

            // Skip completely empty files with no canonical segments and no prior journal on this connector
            if (expected.Count == 0)
            {
                var prior = await dataStore.Projections.ListJournalsAsync(connConfig.ConnectorId, file.MediaFileId, ct);
                if (prior.Count == 0)
                {
                    continue;
                }
            }

            onProgress?.Invoke($"校验 {connConfig.Name}: {file.Title}", processed, Math.Max(1, total));
            mounts.TryGetValue(file.StorageMountId, out var mount);

            try
            {
                var binding = await connector.ResolveTargetMediaAsync(connConfig, series, file, mount, pathRemapper, ct);
                if (binding is null)
                {
                    unresolved++;
                    items.Add(new ReconcileFileItem(
                        file.MediaFileId,
                        file.Title,
                        file.SeriesTitle,
                        file.SeasonNumber,
                        file.EpisodeNumber,
                        ReconcileItemStatus.UnresolvedTarget,
                        false,
                        "目标播放器未匹配到此文件",
                        []));
                    continue;
                }

                var actual = await connector.PullExistingSegmentsAsync(connConfig, file, binding, ct);
                var (status, diffs) = DeliveryReconciler.CompareTargetSegments(
                    connConfig.PluginId,
                    expected,
                    actual,
                    toleranceSeconds);

                var didRepair = false;
                var message = status switch
                {
                    ReconcileItemStatus.Synced => "已与目标播放器一致",
                    ReconcileItemStatus.Drifted => "对端时间码与期望投射存在偏移",
                    ReconcileItemStatus.Missing => "对端缺失部分或全部片段",
                    ReconcileItemStatus.ExtraOnTarget => "对端存在多余残留片段",
                    _ => null
                };

                if (autoRepair && status is ReconcileItemStatus.Drifted or ReconcileItemStatus.Missing or ReconcileItemStatus.ExtraOnTarget)
                {
                    await connector.PushSegmentsAsync(connConfig, file, mount, binding, expected, ct);
                    var payloadHash = DeliveryPolicyPipeline.ComputePayloadHash(expected);
                    if (expected.Count == 0)
                    {
                        await dataStore.Projections.UpsertJournalAsync(new ProjectionJournalEntry
                        {
                            ConnectorId = connConfig.ConnectorId,
                            MediaFileId = file.MediaFileId,
                            TargetItemId = binding.TargetItemId,
                            TargetFileId = binding.TargetFileId,
                            Kind = SegmentKind.Intro,
                            ProjectedKind = "cleared",
                            PayloadHash = payloadHash,
                            Status = ProjectionStatus.Synced,
                            AttemptCount = 1,
                            ProjectedAtUtc = DateTimeOffset.UtcNow
                        }, ct);
                    }
                    else
                    {
                        foreach (var p in expected)
                        {
                            await dataStore.Projections.UpsertJournalAsync(new ProjectionJournalEntry
                            {
                                ConnectorId = connConfig.ConnectorId,
                                MediaFileId = file.MediaFileId,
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

                    didRepair = true;
                    repaired++;
                    synced++;
                    status = ReconcileItemStatus.Synced;
                    message = "已自动重推修复并与期望一致";
                }
                else
                {
                    switch (status)
                    {
                        case ReconcileItemStatus.Synced: synced++; break;
                        case ReconcileItemStatus.Drifted: drifted++; break;
                        case ReconcileItemStatus.Missing: missing++; break;
                        case ReconcileItemStatus.ExtraOnTarget: extra++; break;
                    }
                }

                items.Add(new ReconcileFileItem(
                    file.MediaFileId,
                    file.Title,
                    file.SeriesTitle,
                    file.SeasonNumber,
                    file.EpisodeNumber,
                    status,
                    didRepair,
                    message,
                    diffs));
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogWarning(ex, "Reconcile failed for {ConnectorName} / {File}", connConfig.Name, file.Title);
                items.Add(new ReconcileFileItem(
                    file.MediaFileId,
                    file.Title,
                    file.SeriesTitle,
                    file.SeasonNumber,
                    file.EpisodeNumber,
                    ReconcileItemStatus.Failed,
                    false,
                    ex.Message,
                    []));
            }
        }

        var report = new ConnectorReconcileReport(
            ConnectorId: connConfig.ConnectorId,
            ConnectorName: connConfig.Name,
            PluginId: connConfig.PluginId,
            CheckedAtUtc: DateTimeOffset.UtcNow,
            ToleranceSeconds: toleranceSeconds,
            AutoRepair: autoRepair,
            TotalChecked: items.Count,
            SyncedCount: synced,
            DriftedCount: drifted,
            MissingCount: missing,
            ExtraOnTargetCount: extra,
            UnresolvedCount: unresolved,
            FailedCount: failed,
            RepairedCount: repaired,
            Items: items);

        var summaryJson = JsonSerializer.Serialize(report, PolicyJsonOptions);
        await dataStore.Settings.SetKeyValueAsync(DeliveryReconciler.LastReportKeyPrefix + connConfig.ConnectorId, summaryJson, ct);
        return report;
    }

    /// <summary>
    /// Retries all failed projection journal entries (globally or scoped to a single connector).
    /// </summary>
    public async Task<ProjectAllSummary> RetryFailedProjectionsAsync(
        string? connectorId = null,
        CancellationToken ct = default,
        Action<string, int, int>? onProgress = null)
    {
        var journals = await dataStore.Projections.ListJournalsAsync(connectorId, null, ct);
        var failedFileIds = journals
            .Where(j => j.Status == ProjectionStatus.Failed)
            .Select(j => j.MediaFileId)
            .Distinct()
            .ToList();

        var totalOps = 0;
        var totalFailed = 0;
        var processed = 0;
        onProgress?.Invoke($"重试失败投射 ({failedFileIds.Count} 集)", 0, Math.Max(1, failedFileIds.Count));

        foreach (var fileId in failedFileIds)
        {
            ct.ThrowIfCancellationRequested();
            processed++;
            onProgress?.Invoke($"重试投射 {processed}/{failedFileIds.Count}", processed, Math.Max(1, failedFileIds.Count));
            var (ops, fail) = await ProjectFileToEnabledConnectorsDetailedAsync(fileId, force: true, ct: ct);
            totalOps += ops;
            totalFailed += fail;
        }

        return new ProjectAllSummary(failedFileIds.Count, totalOps, totalFailed);
    }
}
