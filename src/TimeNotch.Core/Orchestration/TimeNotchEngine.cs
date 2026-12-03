// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.Arbitration;
using TimeNotch.Core.Delivery;
using TimeNotch.Core.PluginHost;

namespace TimeNotch.Core.Orchestration;

public sealed record QueuedTriggerItem(
    string Key,
    InboundTriggerEvent Trigger,
    DateTimeOffset ReadyAtUtc);

/// <summary>
/// Enforces a quiet period (default 60s) on inbound webhooks so video files, .nfo metadata, and .ass subtitles
/// finish writing over NFS/SMB before analysis begins.
/// </summary>
public sealed class QuietPeriodDebounceQueue
{
    private readonly ConcurrentDictionary<string, QueuedTriggerItem> _pending = new(StringComparer.OrdinalIgnoreCase);

    public TimeSpan QuietPeriod { get; set; } = TimeSpan.FromSeconds(60);

    public int PendingCount => _pending.Count;

    public QueuedTriggerItem Enqueue(InboundTriggerEvent trigger)
    {
        var key = !string.IsNullOrWhiteSpace(trigger.HintPath)
            ? trigger.HintPath.Trim()
            : trigger.ProviderIds?.TmdbId ?? trigger.ProviderIds?.TvdbId ?? Guid.NewGuid().ToString("N");

        var readyAt = DateTimeOffset.UtcNow.Add(QuietPeriod);
        var item = new QueuedTriggerItem(key, trigger, readyAt);
        _pending[key] = item;
        return item;
    }

    public IReadOnlyList<QueuedTriggerItem> DrainReady(DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var ready = new List<QueuedTriggerItem>();

        foreach (var kv in _pending)
        {
            if (kv.Value.ReadyAtUtc <= now && _pending.TryRemove(kv.Key, out var removed))
            {
                ready.Add(removed);
            }
        }

        return ready;
    }

    public IReadOnlyList<QueuedTriggerItem> SnapshotPending() => [.. _pending.Values.OrderBy(v => v.ReadyAtUtc)];
}

public sealed record ScanAndAnalyzeSummary(
    int ScannedFiles,
    int UpdatedSeries,
    int GeneratedCandidates,
    int CanonicalSegmentsSaved,
    int ProjectedOperations,
    IReadOnlyList<string> Warnings);

public sealed record SeedPullSummary(
    string ConnectorId,
    string ConnectorName,
    int FilesChecked,
    int MatchedFiles,
    int ImportedCandidates,
    int CanonicalSegmentsSaved,
    IReadOnlyList<string> Warnings);

public sealed record ProjectAllSummary(
    int FilesProcessed,
    int ProjectedOperations,
    int FailedOperations);

public sealed class TimeNotchEngine(
    TimeNotchPluginRegistry registry,
    IDataStoreProvider dataStore,
    IPathRemapper pathRemapper,
    ILogger<TimeNotchEngine> logger)
{
    public QuietPeriodDebounceQueue WebhookQueue { get; } = new();

    public DeliveryPolicyPipeline PolicyPipeline => new(registry.DeliveryPolicyRules);

    public async Task<ScanAndAnalyzeSummary> ScanAndAnalyzeMountAsync(
        string? mountId = null,
        bool importEdlSeeds = true,
        bool queryCommunity = true,
        EdlImportOptions? edlOptions = null,
        CancellationToken ct = default,
        Action<string, int, int>? onProgress = null)
    {
        var warnings = new List<string>();
        var mounts = (await dataStore.Settings.ListStorageMountsAsync(ct))
            .Where(m => m.Enabled && (mountId is null || m.MountId == mountId))
            .ToList();

        onProgress?.Invoke("检查存储挂载并枚举媒体文件", 0, Math.Max(1, mounts.Count));

        var scannedFiles = 0;
        var updatedSeries = 0;
        var totalCandidates = 0;
        var savedCanonical = 0;
        var projectedOps = 0;

        var seriesCacheByDir = new Dictionary<string, MediaSeries>(StringComparer.OrdinalIgnoreCase);
        var touchedSeriesIds = new HashSet<Guid>();

        foreach (var mount in mounts)
        {
            var backend = registry.StorageBackends.FirstOrDefault(b => b.SupportedKind == mount.Kind);
            if (backend is null)
            {
                warnings.Add($"No storage backend registered for kind {mount.Kind} (mount {mount.Name}).");
                continue;
            }

            var health = await backend.EnsureMountedAndHealthyAsync(mount, ct);
            if (!health.Healthy)
            {
                warnings.Add($"Mount {mount.Name} unhealthy: {health.Message}");
                continue;
            }

            var rawFiles = await backend.EnumerateMediaFilesAsync(mount, ct);
            foreach (var rawFile in rawFiles)
            {
                ct.ThrowIfCancellationRequested();
                scannedFiles++;

                var seriesDir = ResolveSeriesDirectory(mount.LocalMountPath, rawFile.FullPath);
                MediaSeries? parentSeries = null;
                if (seriesDir is not null)
                {
                    if (!seriesCacheByDir.TryGetValue(seriesDir, out parentSeries))
                    {
                        foreach (var metaProvider in registry.MetadataProviders)
                        {
                            var resolved = await metaProvider.ResolveSeriesMetadataAsync(seriesDir, mount.MountId, ct);
                            if (resolved is not null)
                            {
                                parentSeries = await dataStore.MediaCatalog.UpsertSeriesAsync(resolved, ct);
                                seriesCacheByDir[seriesDir] = parentSeries;
                                updatedSeries++;
                                break;
                            }
                        }
                    }
                }

                MediaFileItem? fileItem = null;
                foreach (var metaProvider in registry.MetadataProviders)
                {
                    fileItem = await metaProvider.ResolveMediaFileMetadataAsync(rawFile, mount, parentSeries, ct);
                    if (fileItem is not null)
                    {
                        break;
                    }
                }

                if (fileItem is null)
                {
                    continue;
                }

                var existingFile = await dataStore.MediaCatalog.FindMediaFileByPathAsync(fileItem.CanonicalPath, ct);
                if (existingFile is not null)
                {
                    fileItem = fileItem with
                    {
                        MediaFileId = existingFile.MediaFileId,
                        DurationMs = fileItem.DurationMs > 0 ? fileItem.DurationMs : existingFile.DurationMs,
                        LastAnalyzedUtc = existingFile.LastAnalyzedUtc
                    };
                }

                fileItem = await dataStore.MediaCatalog.UpsertMediaFileAsync(fileItem, ct);
                if (fileItem.SeriesId.HasValue)
                {
                    touchedSeriesIds.Add(fileItem.SeriesId.Value);
                }
            }
        }

        // Run batch analysis grouped by (SeriesId, EffectiveSeasonNumber)
        var allCatalogFiles = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
        var targetFiles = mountId is null
            ? allCatalogFiles
            : [.. allCatalogFiles.Where(f => f.StorageMountId == mountId)];

        var registryConfig = await dataStore.Settings.GetRegistryConfigAsync(ct);
        var totalTargetFiles = targetFiles.Count;
        var processedFiles = 0;
        var conflictsDetected = 0;
        onProgress?.Invoke($"开始按季分析与仲裁 ({totalTargetFiles} 个文件)", 0, Math.Max(1, totalTargetFiles));

        foreach (var group in targetFiles.GroupBy(f => (f.SeriesId, Season: f.EffectiveSeasonNumber)))
        {
            ct.ThrowIfCancellationRequested();
            var seasonFiles = group.OrderBy(f => f.EpisodeNumber ?? int.MaxValue).ToList();
            var series = group.Key.SeriesId.HasValue
                ? await dataStore.MediaCatalog.GetSeriesAsync(group.Key.SeriesId.Value, ct)
                : null;
            var groupLabel = series is not null
                ? $"分析 {series.Title} S{(group.Key.Season ?? 1):D2}"
                : $"分析批次 ({seasonFiles.Count} 集)";
            onProgress?.Invoke(groupLabel, processedFiles, Math.Max(1, totalTargetFiles));

            var existingByFile = new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>();
            var candidatesByFile = seasonFiles.ToDictionary(f => f.MediaFileId, _ => new List<SegmentCandidate>());

            foreach (var f in seasonFiles)
            {
                existingByFile[f.MediaFileId] = await dataStore.Segments.GetSegmentsForFileAsync(f.MediaFileId, ct);
            }

            // 1. Central Registry Pull (if enabled)
            if (registryConfig.Enabled && registryConfig.AutoPullBeforeLocalAnalysis && series is not null)
            {
                var regProvider = registry.RegistrySyncProviders.FirstOrDefault(
                    p => p.PluginId.Equals(registryConfig.ProviderPluginId, StringComparison.OrdinalIgnoreCase));
                if (regProvider is not null)
                {
                    try
                    {
                        var pulled = await regProvider.PullSeasonCandidatesAsync(registryConfig, series, seasonFiles, ct);
                        foreach (var c in pulled)
                        {
                            if (candidatesByFile.TryGetValue(c.MediaFileId, out var list))
                            {
                                list.Add(c);
                                totalCandidates++;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"Registry pull warning for {series.Title}: {ex.Message}");
                    }
                }
            }

            // 2. External Seed Importers (.edl with inverse-offset & tail-5s restoration)
            if (importEdlSeeds)
            {
                var effEdlOptions = edlOptions ?? new EdlImportOptions();
                foreach (var importer in registry.SeedImporters)
                {
                    foreach (var f in seasonFiles)
                    {
                        var seeds = await importer.ImportForFileAsync(f, effEdlOptions, ct);
                        candidatesByFile[f.MediaFileId].AddRange(seeds);
                        totalCandidates += seeds.Count;
                    }
                }
            }

            // 3. Local Multi-Modal Analyzers (Chapter -> Chromaprint -> Keyframe -> Subtitle -> Preview Deriver)
            var sharedOptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var analyzer in registry.SegmentAnalyzers)
            {
                try
                {
                    // Refresh any files whose DurationMs was probed and persisted by an earlier analyzer
                    for (var i = 0; i < seasonFiles.Count; i++)
                    {
                        if (seasonFiles[i].DurationMs <= 0)
                        {
                            var refreshed = await dataStore.MediaCatalog.GetMediaFileAsync(seasonFiles[i].MediaFileId, ct);
                            if (refreshed is { DurationMs: > 0 })
                            {
                                seasonFiles[i] = refreshed;
                            }
                        }
                    }

                    // Merge persisted canonical segments with in-flight candidates so downstream derived
                    // analyzers (e.g., AnimePreviewDeriverAnalyzer) can see newly detected Credits on first pass.
                    var effectiveExistingByFile = new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>(existingByFile.Count);
                    foreach (var f in seasonFiles)
                    {
                        var merged = existingByFile[f.MediaFileId].ToList();
                        var existingKinds = merged.Select(s => s.Kind).ToHashSet();
                        foreach (var candGroup in candidatesByFile[f.MediaFileId].GroupBy(c => c.Kind))
                        {
                            if (existingKinds.Contains(candGroup.Key))
                            {
                                continue;
                            }

                            var best = candGroup
                                .OrderByDescending(c => (int)c.Provenance.OriginKind)
                                .ThenByDescending(c => c.Provenance.Confidence)
                                .First();

                            merged.Add(new CanonicalSegment
                            {
                                MediaFileId = f.MediaFileId,
                                SeriesId = f.SeriesId,
                                Kind = best.Kind,
                                StartSeconds = best.StartSeconds,
                                EndSeconds = best.EndSeconds,
                                DurationMs = f.DurationMs > 0 ? f.DurationMs : best.DurationMs,
                                Provenance = best.Provenance
                            });
                        }

                        effectiveExistingByFile[f.MediaFileId] = merged;
                    }

                    var batchCtx = new AnalysisBatchContext(
                        series,
                        group.Key.Season,
                        seasonFiles,
                        effectiveExistingByFile,
                        sharedOptions);

                    var found = await analyzer.AnalyzeBatchAsync(batchCtx, ct);
                    foreach (var c in found)
                    {
                        if (candidatesByFile.TryGetValue(c.MediaFileId, out var list))
                        {
                            list.Add(c);
                            totalCandidates++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Analyzer {AnalyzerId} reported warning on season batch", analyzer.PluginId);
                    warnings.Add($"Analyzer {analyzer.PluginId}: {ex.Message}");
                }
            }

            // 4. Community Sources Fallback (for files still missing Intro or Credits)
            if (queryCommunity)
            {
                foreach (var f in seasonFiles)
                {
                    var currentFileCandidates = candidatesByFile[f.MediaFileId];
                    var hasIntro = currentFileCandidates.Any(c => c.Kind == SegmentKind.Intro) ||
                                   existingByFile[f.MediaFileId].Any(s => s.Kind == SegmentKind.Intro);
                    var hasCredits = currentFileCandidates.Any(c => c.Kind == SegmentKind.Credits) ||
                                     existingByFile[f.MediaFileId].Any(s => s.Kind == SegmentKind.Credits);

                    if (hasIntro && hasCredits)
                    {
                        continue;
                    }

                    foreach (var community in registry.CommunitySources)
                    {
                        try
                        {
                            var commCandidates = await community.QueryAsync(series, f, ct);
                            currentFileCandidates.AddRange(commCandidates);
                            totalCandidates += commCandidates.Count;
                        }
                        catch (Exception ex)
                        {
                            logger.LogDebug(ex, "Community source {SourceId} lookup skipped for {File}", community.PluginId, f.Title);
                        }
                    }
                }
            }

            // 5. Provenance Arbitration & Persistence + Connector Projection
            foreach (var f in seasonFiles)
            {
                // Refresh DurationMs in case FFmpeg analyzer probed it
                var latestFile = await dataStore.MediaCatalog.GetMediaFileAsync(f.MediaFileId, ct) ?? f;
                var fileCandidates = candidatesByFile[f.MediaFileId];
                if (fileCandidates.Count > 0)
                {
                    await dataStore.Segments.SaveCandidatesAsync(latestFile.MediaFileId, fileCandidates, ct);
                }

                var tombstones = await dataStore.Tombstones.ListTombstonesAsync(latestFile.MediaFileId, ct);
                var tombstonedKinds = tombstones.Select(t => t.Kind).ToHashSet();

                var outcome = ProvenanceArbiter.ArbitrateForFile(
                    latestFile,
                    existingByFile[latestFile.MediaFileId],
                    fileCandidates,
                    tombstonedKinds,
                    registryConfig.DurationToleranceMs);

                foreach (var winner in outcome.WinningSegments)
                {
                    if (winner.Provenance.VerificationState == SegmentVerificationState.Conflicted)
                    {
                        conflictsDetected++;
                    }
                    await dataStore.Segments.UpsertCanonicalSegmentAsync(winner, ct);
                    savedCanonical++;
                }

                await dataStore.MediaCatalog.UpsertMediaFileAsync(
                    latestFile with { LastAnalyzedUtc = DateTimeOffset.UtcNow },
                    ct);

                projectedOps += await ProjectFileToEnabledConnectorsAsync(latestFile.MediaFileId, force: false, ct);
                processedFiles++;
                onProgress?.Invoke(groupLabel, processedFiles, Math.Max(1, totalTargetFiles));
            }
        }

        var summary = new ScanAndAnalyzeSummary(
            scannedFiles,
            updatedSeries,
            totalCandidates,
            savedCanonical,
            projectedOps,
            warnings);

        if (scannedFiles > 0 || savedCanonical > 0 || conflictsDetected > 0 || warnings.Count > 0)
        {
            var eventType = conflictsDetected > 0 ? "scan_conflicts" : "scan_complete";
            await DispatchNotificationsAsync(
                eventType,
                conflictsDetected > 0
                    ? $"TimeNotch 扫描完成（含 {conflictsDetected} 条片段冲突）"
                    : "TimeNotch 扫描分析完成",
                $"巡检 {scannedFiles} 个文件，更新 {updatedSeries} 部剧集，仲裁保存 {savedCanonical} 条时间轴，完成 {projectedOps} 次多端投射" +
                (conflictsDetected > 0 ? $"，发现 {conflictsDetected} 条待复核冲突" : "") +
                (warnings.Count > 0 ? $"，{warnings.Count} 条警告" : "") + "。",
                new Dictionary<string, string>
                {
                    ["event"] = eventType,
                    ["scannedFiles"] = scannedFiles.ToString(),
                    ["updatedSeries"] = updatedSeries.ToString(),
                    ["canonicalSegmentsSaved"] = savedCanonical.ToString(),
                    ["projectedOperations"] = projectedOps.ToString(),
                    ["conflicts"] = conflictsDetected.ToString(),
                    ["warnings"] = warnings.Count.ToString()
                },
                ct);
        }

        return summary;
    }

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
        var regConfig = await dataStore.Settings.GetRegistryConfigAsync(ct);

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

    public async Task<ProjectAllSummary> ProjectAllFilesAsync(
        CancellationToken ct = default,
        Action<string, int, int>? onProgress = null)
    {
        var files = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
        var totalOps = 0;
        var failedOps = 0;

        onProgress?.Invoke($"强制全量下发 ({files.Count} 个文件)", 0, Math.Max(1, files.Count));

        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var file = files[i];
            var (succeeded, failed) = await ProjectFileToEnabledConnectorsDetailedAsync(file.MediaFileId, force: true, ct);
            totalOps += succeeded;
            failedOps += failed;

            onProgress?.Invoke($"下发 {file.SeriesTitle ?? file.Title}", i + 1, Math.Max(1, files.Count));
        }

        if (failedOps > 0)
        {
            await DispatchNotificationsAsync(
                "projection_error",
                $"TimeNotch 全量下发存在 {failedOps} 次失败",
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
        await ProjectFileToEnabledConnectorsAsync(mediaFileId, force: true, ct);
        return saved;
    }

    public async Task DeleteSegmentWithTombstoneAsync(
        Guid mediaFileId,
        SegmentKind kind,
        string reason = "Deleted in workbench",
        CancellationToken ct = default)
    {
        await dataStore.Segments.DeleteCanonicalSegmentAsync(mediaFileId, kind, ct);
        await dataStore.Tombstones.UpsertTombstoneAsync(new SegmentTombstone
        {
            MediaFileId = mediaFileId,
            Kind = kind,
            Reason = reason,
            CreatedBy = "user",
            CreatedAtUtc = DateTimeOffset.UtcNow
        }, ct);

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

        var operations = 0;
        var failed = 0;
        var pipeline = PolicyPipeline;

        foreach (var connConfig in connectors)
        {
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

    private static string? ResolveSeriesDirectory(string mountRoot, string fullFilePath)
    {
        var dir = Path.GetDirectoryName(fullFilePath);
        while (!string.IsNullOrWhiteSpace(dir) && dir.StartsWith(mountRoot, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(Path.Combine(dir, "tvshow.nfo")))
            {
                return dir;
            }

            var folderName = Path.GetFileName(dir);
            if (folderName.StartsWith("Season ", StringComparison.OrdinalIgnoreCase) ||
                folderName.Equals("Specials", StringComparison.OrdinalIgnoreCase) ||
                folderName.StartsWith("SP", StringComparison.OrdinalIgnoreCase))
            {
                var parent = Path.GetDirectoryName(dir);
                if (!string.IsNullOrWhiteSpace(parent) && parent.Length >= mountRoot.Length)
                {
                    return parent;
                }
            }

            if (string.Equals(dir.TrimEnd(Path.DirectorySeparatorChar), mountRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            var next = Path.GetDirectoryName(dir);
            if (next is null || string.Equals(next.TrimEnd(Path.DirectorySeparatorChar), mountRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                return dir;
            }

            dir = next;
        }

        return Path.GetDirectoryName(fullFilePath);
    }
}
