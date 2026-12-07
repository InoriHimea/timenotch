// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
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
    IReadOnlyList<string> Warnings,
    int AnalyzedFiles = 0,
    int SkippedUnchangedFiles = 0,
    string ScopeDescription = "全库");

public sealed record BatchOperationSummary(
    int FilesAffected,
    int SegmentsUpdated,
    int SkippedProtected,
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
    private static readonly HashSet<string> SupportedMediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".ts", ".m2ts", ".webm", ".mov", ".wmv"
    };

    private static readonly HashSet<string> SupportedSidecarExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".nfo", ".edl", ".ass", ".ssa", ".srt", ".vtt"
    };

    private static readonly HashSet<string> IgnoredFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "@eaDir", "#recycle", ".Trash", ".Spotlight-V100", "extrafanart", "extrathumbs", "trailers"
    };

    public static bool IsSupportedMediaExtension(string path)
        => SupportedMediaExtensions.Contains(Path.GetExtension(path));

    public static bool IsSupportedSidecarExtension(string path)
        => SupportedSidecarExtensions.Contains(Path.GetExtension(path));

    public static bool IsIgnoredPath(string path)
    {
        var parts = path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        return parts.Any(p => IgnoredFolderNames.Contains(p));
    }

    public QuietPeriodDebounceQueue WebhookQueue { get; } = new();

    public DeliveryPolicyPipeline PolicyPipeline => new(registry.DeliveryPolicyRules);

    private static readonly JsonSerializerOptions PolicyJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public async Task<ConnectorDeliveryPolicy> GetGlobalDeliveryPolicyAsync(CancellationToken ct = default)
    {
        var raw = await dataStore.Settings.GetKeyValueAsync(DeliveryPolicyResolver.GlobalPolicySettingKey, ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new ConnectorDeliveryPolicy();
        }

        try
        {
            return JsonSerializer.Deserialize<ConnectorDeliveryPolicy>(raw, PolicyJsonOptions)
                   ?? new ConnectorDeliveryPolicy();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to deserialize global delivery policy; falling back to defaults.");
            return new ConnectorDeliveryPolicy();
        }
    }

    public async Task<ConnectorDeliveryPolicy> SaveGlobalDeliveryPolicyAsync(
        ConnectorDeliveryPolicy policy,
        CancellationToken ct = default)
    {
        var normalized = policy with { OverrideGlobalPolicy = null };
        var json = JsonSerializer.Serialize(normalized, PolicyJsonOptions);
        await dataStore.Settings.SetKeyValueAsync(DeliveryPolicyResolver.GlobalPolicySettingKey, json, ct);
        return normalized;
    }

    public Task<ScanAndAnalyzeSummary> ScanAndAnalyzeMountAsync(
        string? mountId = null,
        bool importEdlSeeds = true,
        bool queryCommunity = true,
        EdlImportOptions? edlOptions = null,
        CancellationToken ct = default,
        Action<string, int, int>? onProgress = null)
    {
        var request = new ScanScopeRequest
        {
            Scope = string.IsNullOrWhiteSpace(mountId) ? ScanScopeKind.AllMounts : ScanScopeKind.Mount,
            Mode = ScanExecutionMode.Incremental,
            MountId = mountId,
            ImportEdlSeeds = importEdlSeeds,
            QueryCommunity = queryCommunity,
            EdlOptions = edlOptions
        };
        return ScanAndAnalyzeScopedAsync(request, ct, onProgress);
    }

    /// <summary>
    /// Scoped scan and rebuild engine.
    /// - Incremental: only analyzes new / never-analyzed / modified files; skips unchanged files.
    /// - RebuildAuto: forces re-analysis of all files in scope while strictly preserving ManualUser segments &amp; tombstones.
    /// - RebuildAll: wipes and rebuilds all segments in scope (optionally preserving ManualUser segments).
    /// </summary>
    public async Task<ScanAndAnalyzeSummary> ScanAndAnalyzeScopedAsync(
        ScanScopeRequest request,
        CancellationToken ct = default,
        Action<string, int, int>? onProgress = null)
    {
        var warnings = new List<string>();
        var allMounts = (await dataStore.Settings.ListStorageMountsAsync(ct))
            .Where(m => m.Enabled)
            .ToList();

        var scopeLabel = await DescribeScopeAsync(request, ct);
        var scannedFiles = 0;
        var updatedSeries = 0;
        var changedOrNewFileIds = new HashSet<Guid>();
        var seriesCacheByDir = new Dictionary<string, MediaSeries>(StringComparer.OrdinalIgnoreCase);

        // Step 1: Discover / refresh filesystem entries only within the requested scope
        if (request.Scope == ScanScopeKind.File && request.MediaFileId.HasValue)
        {
            var existing = await dataStore.MediaCatalog.GetMediaFileAsync(request.MediaFileId.Value, ct);
            if (existing is null)
            {
                warnings.Add($"MediaFile {request.MediaFileId} not found.");
                return new ScanAndAnalyzeSummary(0, 0, 0, 0, 0, warnings, 0, 0, scopeLabel);
            }

            onProgress?.Invoke($"检查单集文件 {existing.Title}", 0, 1);
            var mount = allMounts.FirstOrDefault(m => m.MountId == existing.StorageMountId);
            if (mount is not null && File.Exists(existing.CanonicalPath))
            {
                var fi = new FileInfo(existing.CanonicalPath);
                var raw = new StorageFileEntry(
                    existing.CanonicalPath,
                    existing.RelativePath,
                    fi.Length,
                    new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero));
                var (upserted, seriesUpdated, changed) = await IngestSingleDiskEntryAsync(mount, raw, seriesCacheByDir, ct);
                scannedFiles++;
                if (seriesUpdated) updatedSeries++;
                if (upserted is not null && changed) changedOrNewFileIds.Add(upserted.MediaFileId);
            }
        }
        else if (request.Scope is ScanScopeKind.Series or ScanScopeKind.Season && request.SeriesId.HasValue)
        {
            var series = await dataStore.MediaCatalog.GetSeriesAsync(request.SeriesId.Value, ct);
            if (series is null)
            {
                warnings.Add($"Series {request.SeriesId} not found.");
                return new ScanAndAnalyzeSummary(0, 0, 0, 0, 0, warnings, 0, 0, scopeLabel);
            }

            onProgress?.Invoke($"巡检剧集目录 {series.Title}", 0, 1);
            var mount = allMounts.FirstOrDefault(m => m.MountId == series.StorageMountId)
                        ?? FindOwningMount(allMounts, series.RootPath);

            if (mount is not null && Directory.Exists(series.RootPath))
            {
                foreach (var raw in EnumerateMediaEntriesUnderDirectory(mount.LocalMountPath, series.RootPath))
                {
                    ct.ThrowIfCancellationRequested();
                    scannedFiles++;
                    var (upserted, seriesUpdated, changed) = await IngestSingleDiskEntryAsync(mount, raw, seriesCacheByDir, ct);
                    if (seriesUpdated) updatedSeries++;
                    if (upserted is not null && changed) changedOrNewFileIds.Add(upserted.MediaFileId);
                }
            }
        }
        else if (request.Scope == ScanScopeKind.PathPrefix && !string.IsNullOrWhiteSpace(request.PathPrefix))
        {
            var normalizedPrefix = Path.GetFullPath(request.PathPrefix);
            var mount = (!string.IsNullOrWhiteSpace(request.MountId)
                            ? allMounts.FirstOrDefault(m => m.MountId == request.MountId)
                            : null)
                        ?? FindOwningMount(allMounts, normalizedPrefix);

            if (mount is null)
            {
                warnings.Add($"No enabled mount matches path prefix '{request.PathPrefix}'.");
                return new ScanAndAnalyzeSummary(0, 0, 0, 0, 0, warnings, 0, 0, scopeLabel);
            }

            onProgress?.Invoke($"巡检指定目录 {normalizedPrefix}", 0, 1);
            if (File.Exists(normalizedPrefix) && IsSupportedMediaExtension(normalizedPrefix))
            {
                var fi = new FileInfo(normalizedPrefix);
                var rel = Path.GetRelativePath(mount.LocalMountPath, normalizedPrefix);
                var raw = new StorageFileEntry(normalizedPrefix, rel, fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero));
                scannedFiles++;
                var (upserted, seriesUpdated, changed) = await IngestSingleDiskEntryAsync(mount, raw, seriesCacheByDir, ct);
                if (seriesUpdated) updatedSeries++;
                if (upserted is not null && changed) changedOrNewFileIds.Add(upserted.MediaFileId);
            }
            else if (Directory.Exists(normalizedPrefix))
            {
                foreach (var raw in EnumerateMediaEntriesUnderDirectory(mount.LocalMountPath, normalizedPrefix))
                {
                    ct.ThrowIfCancellationRequested();
                    scannedFiles++;
                    var (upserted, seriesUpdated, changed) = await IngestSingleDiskEntryAsync(mount, raw, seriesCacheByDir, ct);
                    if (seriesUpdated) updatedSeries++;
                    if (upserted is not null && changed) changedOrNewFileIds.Add(upserted.MediaFileId);
                }
            }
        }
        else
        {
            var targetMounts = request.Scope == ScanScopeKind.Mount && !string.IsNullOrWhiteSpace(request.MountId)
                ? allMounts.Where(m => m.MountId == request.MountId).ToList()
                : allMounts;

            onProgress?.Invoke("检查存储挂载并枚举媒体文件", 0, Math.Max(1, targetMounts.Count));

            foreach (var mount in targetMounts)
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
                    var (upserted, seriesUpdated, changed) = await IngestSingleDiskEntryAsync(mount, rawFile, seriesCacheByDir, ct);
                    if (seriesUpdated) updatedSeries++;
                    if (upserted is not null && changed) changedOrNewFileIds.Add(upserted.MediaFileId);
                }
            }
        }

        // Step 2: Select in-scope catalog files
        var scopedFiles = await SelectScopedCatalogFilesAsync(request, ct);

        // Step 3: Apply execution mode (Incremental skips already-analyzed unchanged files)
        List<MediaFileItem> filesToAnalyze;
        var skippedUnchanged = 0;

        if (request.Mode == ScanExecutionMode.Incremental)
        {
            filesToAnalyze = [];
            foreach (var f in scopedFiles)
            {
                if (f.LastAnalyzedUtc is null || changedOrNewFileIds.Contains(f.MediaFileId))
                {
                    filesToAnalyze.Add(f);
                }
                else
                {
                    skippedUnchanged++;
                }
            }
        }
        else
        {
            filesToAnalyze = scopedFiles;
        }

        return await AnalyzeAndProjectTargetFilesAsync(
            filesToAnalyze,
            request,
            scannedFiles,
            updatedSeries,
            skippedUnchanged,
            scopeLabel,
            warnings,
            notifyWhenFinished: true,
            ct,
            onProgress);
    }

    /// <summary>
    /// Immediately processes one or more newly landed or modified file paths (from FileSystemWatcher,
    /// NFS/SMB incremental polling, or Webhook HintPath) without rescanning untouched library files.
    /// Sibling episodes in the same season are loaded as read-only reference context for Chromaprint matching.
    /// </summary>
    public async Task<ScanAndAnalyzeSummary> ProcessIncomingFilePathsAsync(
        IReadOnlyList<string> rawPaths,
        string sourceLabel = "新入库即时处理",
        CancellationToken ct = default,
        Action<string, int, int>? onProgress = null)
    {
        var warnings = new List<string>();
        var mounts = (await dataStore.Settings.ListStorageMountsAsync(ct))
            .Where(m => m.Enabled)
            .ToList();

        var resolvedMediaPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in rawPaths.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            var candidate = raw.Trim();
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                // Try reverse-mapping target path (e.g. Jellyfin /data/anime -> Hub /media/anime)
                var remapped = pathRemapper.MapTargetToHub(candidate, mounts, "*");
                if (File.Exists(remapped) || Directory.Exists(remapped))
                {
                    candidate = remapped;
                }
                else
                {
                    foreach (var connector in await dataStore.Settings.ListConnectorsAsync(ct))
                    {
                        var byConn = pathRemapper.MapTargetToHub(candidate, mounts, connector.ConnectorId);
                        if (File.Exists(byConn) || Directory.Exists(byConn))
                        {
                            candidate = byConn;
                            break;
                        }
                    }
                }
            }

            if (IsIgnoredPath(candidate))
            {
                continue;
            }

            if (Directory.Exists(candidate))
            {
                var mount = FindOwningMount(mounts, candidate);
                if (mount is not null)
                {
                    foreach (var entry in EnumerateMediaEntriesUnderDirectory(mount.LocalMountPath, candidate))
                    {
                        resolvedMediaPaths.Add(entry.FullPath);
                    }
                }

                continue;
            }

            if (!File.Exists(candidate))
            {
                continue;
            }

            if (IsSupportedMediaExtension(candidate))
            {
                resolvedMediaPaths.Add(Path.GetFullPath(candidate));
            }
            else if (IsSupportedSidecarExtension(candidate))
            {
                // Sidecar (.nfo / .edl / .ass / .srt) landed -> locate sibling video(s)
                var dir = Path.GetDirectoryName(candidate);
                var stem = Path.GetFileNameWithoutExtension(candidate);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    var isTvShowNfo = string.Equals(Path.GetFileName(candidate), "tvshow.nfo", StringComparison.OrdinalIgnoreCase);
                    foreach (var sibling in Directory.EnumerateFiles(dir))
                    {
                        if (!IsSupportedMediaExtension(sibling)) continue;
                        if (isTvShowNfo || Path.GetFileNameWithoutExtension(sibling).Equals(stem, StringComparison.OrdinalIgnoreCase))
                        {
                            resolvedMediaPaths.Add(Path.GetFullPath(sibling));
                        }
                    }
                }
            }
        }

        if (resolvedMediaPaths.Count == 0)
        {
            return new ScanAndAnalyzeSummary(0, 0, 0, 0, 0, warnings, 0, 0, sourceLabel);
        }

        var seriesCacheByDir = new Dictionary<string, MediaSeries>(StringComparer.OrdinalIgnoreCase);
        var targetFiles = new List<MediaFileItem>();
        var updatedSeries = 0;

        onProgress?.Invoke($"{sourceLabel}：解析 {resolvedMediaPaths.Count} 个新入库文件", 0, resolvedMediaPaths.Count);

        foreach (var mediaPath in resolvedMediaPaths)
        {
            ct.ThrowIfCancellationRequested();
            var mount = FindOwningMount(mounts, mediaPath);
            if (mount is null)
            {
                warnings.Add($"Incoming file '{mediaPath}' does not belong to any enabled storage mount.");
                continue;
            }

            var fi = new FileInfo(mediaPath);
            if (!fi.Exists || fi.Length == 0)
            {
                continue;
            }

            var rel = Path.GetRelativePath(mount.LocalMountPath, mediaPath);
            var rawEntry = new StorageFileEntry(mediaPath, rel, fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero));
            var (upserted, seriesUpdated, _) = await IngestSingleDiskEntryAsync(mount, rawEntry, seriesCacheByDir, ct);
            if (seriesUpdated) updatedSeries++;
            if (upserted is not null)
            {
                targetFiles.Add(upserted);
            }
        }

        var request = new ScanScopeRequest
        {
            Scope = ScanScopeKind.File,
            Mode = ScanExecutionMode.Incremental,
            ImportEdlSeeds = true,
            QueryCommunity = true,
            ProjectAfterScan = true,
            PreserveManualSegments = true
        };

        return await AnalyzeAndProjectTargetFilesAsync(
            targetFiles,
            request,
            scannedFiles: targetFiles.Count,
            updatedSeries: updatedSeries,
            skippedUnchanged: 0,
            scopeLabel: sourceLabel,
            warnings: warnings,
            notifyWhenFinished: true,
            ct,
            onProgress);
    }

    /// <summary>
    /// Processes matured webhook triggers precisely by HintPath or ProviderIds, avoiding unnecessary full-library rescans.
    /// </summary>
    public async Task<ScanAndAnalyzeSummary> ProcessWebhookTriggersAsync(
        IReadOnlyList<InboundTriggerEvent> triggers,
        CancellationToken ct = default,
        Action<string, int, int>? onProgress = null)
    {
        var hintPaths = triggers
            .Where(t => !string.IsNullOrWhiteSpace(t.HintPath))
            .Select(t => t.HintPath!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var totalScanned = 0;
        var totalSeries = 0;
        var totalCandidates = 0;
        var totalSaved = 0;
        var totalProjected = 0;
        var totalAnalyzed = 0;
        var totalSkipped = 0;
        var warnings = new List<string>();
        var handledAnyTargeted = false;

        if (hintPaths.Count > 0)
        {
            var pathSummary = await ProcessIncomingFilePathsAsync(
                hintPaths,
                $"Webhook 即时处理 ({hintPaths.Count} 路径)",
                ct,
                onProgress);
            totalScanned += pathSummary.ScannedFiles;
            totalSeries += pathSummary.UpdatedSeries;
            totalCandidates += pathSummary.GeneratedCandidates;
            totalSaved += pathSummary.CanonicalSegmentsSaved;
            totalProjected += pathSummary.ProjectedOperations;
            totalAnalyzed += pathSummary.AnalyzedFiles;
            totalSkipped += pathSummary.SkippedUnchangedFiles;
            warnings.AddRange(pathSummary.Warnings);
            if (pathSummary.ScannedFiles > 0)
            {
                handledAnyTargeted = true;
            }
        }

        // Match provider IDs to known series if no file paths resolved
        if (!handledAnyTargeted)
        {
            var allSeries = await dataStore.MediaCatalog.ListSeriesAsync(ct);
            var matchedSeriesIds = new HashSet<Guid>();
            foreach (var trigger in triggers)
            {
                if (trigger.ProviderIds is null) continue;
                var match = allSeries.FirstOrDefault(s =>
                    (!string.IsNullOrWhiteSpace(trigger.ProviderIds.TmdbId) && string.Equals(s.ProviderIds.TmdbId, trigger.ProviderIds.TmdbId, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(trigger.ProviderIds.TvdbId) && string.Equals(s.ProviderIds.TvdbId, trigger.ProviderIds.TvdbId, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(trigger.ProviderIds.ImdbId) && string.Equals(s.ProviderIds.ImdbId, trigger.ProviderIds.ImdbId, StringComparison.OrdinalIgnoreCase)));
                if (match is not null)
                {
                    matchedSeriesIds.Add(match.SeriesId);
                }
            }

            foreach (var sid in matchedSeriesIds)
            {
                handledAnyTargeted = true;
                var sSummary = await ScanAndAnalyzeScopedAsync(new ScanScopeRequest
                {
                    Scope = ScanScopeKind.Series,
                    Mode = ScanExecutionMode.Incremental,
                    SeriesId = sid
                }, ct, onProgress);
                totalScanned += sSummary.ScannedFiles;
                totalSeries += sSummary.UpdatedSeries;
                totalCandidates += sSummary.GeneratedCandidates;
                totalSaved += sSummary.CanonicalSegmentsSaved;
                totalProjected += sSummary.ProjectedOperations;
                totalAnalyzed += sSummary.AnalyzedFiles;
                totalSkipped += sSummary.SkippedUnchangedFiles;
                warnings.AddRange(sSummary.Warnings);
            }
        }

        // Final fallback: incremental scan across mounts (still skips already-analyzed unchanged files!)
        if (!handledAnyTargeted)
        {
            return await ScanAndAnalyzeScopedAsync(new ScanScopeRequest
            {
                Scope = ScanScopeKind.AllMounts,
                Mode = ScanExecutionMode.Incremental
            }, ct, onProgress);
        }

        return new ScanAndAnalyzeSummary(
            totalScanned,
            totalSeries,
            totalCandidates,
            totalSaved,
            totalProjected,
            warnings,
            totalAnalyzed,
            totalSkipped,
            "Webhook 定向即时处理");
    }

    private async Task<ScanAndAnalyzeSummary> AnalyzeAndProjectTargetFilesAsync(
        IReadOnlyList<MediaFileItem> targetFiles,
        ScanScopeRequest request,
        int scannedFiles,
        int updatedSeries,
        int skippedUnchanged,
        string scopeLabel,
        List<string> warnings,
        bool notifyWhenFinished,
        CancellationToken ct,
        Action<string, int, int>? onProgress)
    {
        if (targetFiles.Count == 0)
        {
            onProgress?.Invoke($"无需重复分析（已跳过 {skippedUnchanged} 个未变更文件）", 1, 1);
            return new ScanAndAnalyzeSummary(
                scannedFiles,
                updatedSeries,
                0,
                0,
                0,
                warnings,
                AnalyzedFiles: 0,
                SkippedUnchangedFiles: skippedUnchanged,
                ScopeDescription: scopeLabel);
        }

        var totalCandidates = 0;
        var savedCanonical = 0;
        var projectedOps = 0;
        var targetIdSet = targetFiles.Select(f => f.MediaFileId).ToHashSet();

        // Pre-clean segments in Rebuild modes before running analyzers
        if (request.Mode is ScanExecutionMode.RebuildAuto or ScanExecutionMode.RebuildAll)
        {
            foreach (var f in targetFiles)
            {
                var prior = await dataStore.Segments.GetSegmentsForFileAsync(f.MediaFileId, ct);
                foreach (var seg in prior)
                {
                    var isManual = seg.Provenance.OriginKind == SegmentOriginKind.ManualUser;
                    if (isManual && (request.Mode == ScanExecutionMode.RebuildAuto || request.PreserveManualSegments))
                    {
                        continue;
                    }

                    await dataStore.Segments.DeleteCanonicalSegmentAsync(f.MediaFileId, seg.Kind, ct);
                }

                if (request.Mode == ScanExecutionMode.RebuildAll && !request.PreserveManualSegments)
                {
                    var tombstones = await dataStore.Tombstones.ListTombstonesAsync(f.MediaFileId, ct);
                    foreach (var tb in tombstones)
                    {
                        await dataStore.Tombstones.RemoveTombstoneAsync(f.MediaFileId, tb.Kind, ct);
                    }
                }
            }
        }

        var registryConfig = RegistryConfigResolver.Resolve(
            await dataStore.Settings.GetRegistryConfigAsync(ct)).Config;
        var totalTargetFiles = targetFiles.Count;
        var processedFiles = 0;
        var conflictsDetected = 0;
        onProgress?.Invoke($"开始按季分析与仲裁 ({totalTargetFiles} 个目标文件)", 0, Math.Max(1, totalTargetFiles));

        foreach (var group in targetFiles.GroupBy(f => (f.SeriesId, Season: f.EffectiveSeasonNumber)))
        {
            ct.ThrowIfCancellationRequested();
            var groupTargets = group.OrderBy(f => f.EpisodeNumber ?? int.MaxValue).ToList();
            var series = group.Key.SeriesId.HasValue
                ? await dataStore.MediaCatalog.GetSeriesAsync(group.Key.SeriesId.Value, ct)
                : null;

            // Load full season sibling files as read-only reference context so single-episode Chromaprint
            // can cross-match against existing episodes without re-arbitrating or re-projecting old episodes!
            List<MediaFileItem> seasonContextFiles;
            if (group.Key.SeriesId.HasValue)
            {
                var allSeriesFiles = await dataStore.MediaCatalog.ListMediaFilesAsync(seriesId: group.Key.SeriesId.Value, ct: ct);
                var siblings = allSeriesFiles
                    .Where(f => f.EffectiveSeasonNumber == group.Key.Season)
                    .OrderBy(f => f.EpisodeNumber ?? int.MaxValue)
                    .ToList();
                var byId = siblings.ToDictionary(f => f.MediaFileId);
                foreach (var t in groupTargets) byId[t.MediaFileId] = t;
                seasonContextFiles = [.. byId.Values.OrderBy(f => f.EpisodeNumber ?? int.MaxValue)];
            }
            else
            {
                seasonContextFiles = groupTargets;
            }

            var groupLabel = series is not null
                ? $"分析 {series.Title} S{(group.Key.Season ?? 1):D2}"
                : $"分析批次 ({groupTargets.Count} 集)";
            onProgress?.Invoke(groupLabel, processedFiles, Math.Max(1, totalTargetFiles));

            var existingByFile = new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>();
            var candidatesByFile = seasonContextFiles.ToDictionary(f => f.MediaFileId, _ => new List<SegmentCandidate>());

            foreach (var f in seasonContextFiles)
            {
                existingByFile[f.MediaFileId] = await dataStore.Segments.GetSegmentsForFileAsync(f.MediaFileId, ct);
            }

            // 1. Central Registry Pull (target files only)
            if (registryConfig.Enabled && registryConfig.AutoPullBeforeLocalAnalysis && series is not null)
            {
                var regProvider = registry.RegistrySyncProviders.FirstOrDefault(
                    p => p.PluginId.Equals(registryConfig.ProviderPluginId, StringComparison.OrdinalIgnoreCase));
                if (regProvider is not null)
                {
                    try
                    {
                        var pulled = await regProvider.PullSeasonCandidatesAsync(registryConfig, series, groupTargets, ct);
                        foreach (var c in pulled)
                        {
                            if (targetIdSet.Contains(c.MediaFileId) && candidatesByFile.TryGetValue(c.MediaFileId, out var list))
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

            // 2. External Seed Importers (.edl with inverse-offset & tail-5s restoration) — target files only
            if (request.ImportEdlSeeds)
            {
                var effEdlOptions = request.EdlOptions ?? new EdlImportOptions();
                foreach (var importer in registry.SeedImporters)
                {
                    foreach (var f in groupTargets)
                    {
                        var seeds = await importer.ImportForFileAsync(f, effEdlOptions, ct);
                        candidatesByFile[f.MediaFileId].AddRange(seeds);
                        totalCandidates += seeds.Count;
                    }
                }
            }

            // 3. Local Multi-Modal Analyzers (with full season context for Chromaprint, only collecting target outputs)
            var sharedOptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var analyzer in registry.SegmentAnalyzers)
            {
                try
                {
                    // Refresh any files whose DurationMs was probed and persisted by an earlier analyzer
                    for (var i = 0; i < seasonContextFiles.Count; i++)
                    {
                        if (seasonContextFiles[i].DurationMs <= 0)
                        {
                            var refreshed = await dataStore.MediaCatalog.GetMediaFileAsync(seasonContextFiles[i].MediaFileId, ct);
                            if (refreshed is { DurationMs: > 0 })
                            {
                                seasonContextFiles[i] = refreshed;
                            }
                        }
                    }

                    // Merge persisted canonical segments with in-flight candidates so downstream derived
                    // analyzers (e.g., AnimePreviewDeriverAnalyzer) can see newly detected Credits on first pass.
                    var effectiveExistingByFile = new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>(existingByFile.Count);
                    foreach (var f in seasonContextFiles)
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
                                .OrderByDescending(ProvenanceArbiter.GetEffectiveTierScore)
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

                    // Only Chromaprint needs cross-episode sibling context; single-file analyzers run only on target files
                    var analyzerFiles = analyzer.PluginId.Contains("chromaprint", StringComparison.OrdinalIgnoreCase)
                        ? seasonContextFiles
                        : groupTargets;

                    var batchCtx = new AnalysisBatchContext(
                        series,
                        group.Key.Season,
                        analyzerFiles,
                        effectiveExistingByFile,
                        sharedOptions);

                    var found = await analyzer.AnalyzeBatchAsync(batchCtx, ct);
                    foreach (var c in found)
                    {
                        if (targetIdSet.Contains(c.MediaFileId) && candidatesByFile.TryGetValue(c.MediaFileId, out var list))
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

            // 4. Community Sources Fallback (target files still missing Intro or Credits)
            if (request.QueryCommunity)
            {
                foreach (var f in groupTargets)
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

            // 5. Build season-level consensus profile & run Provenance Arbitration + Projection (target files only!)
            var seasonConsensus = BuildSeasonConsensusProfile(seasonContextFiles, existingByFile, candidatesByFile);

            foreach (var f in groupTargets)
            {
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
                    registryConfig.DurationToleranceMs,
                    seasonConsensus);

                var winningKinds = outcome.WinningSegments.Select(w => w.Kind).ToHashSet();
                foreach (var priorSeg in existingByFile[latestFile.MediaFileId])
                {
                    if (priorSeg.Provenance.OriginKind != SegmentOriginKind.ManualUser &&
                        !winningKinds.Contains(priorSeg.Kind))
                    {
                        await dataStore.Segments.DeleteCanonicalSegmentAsync(latestFile.MediaFileId, priorSeg.Kind, ct);
                    }
                }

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

                if (request.ProjectAfterScan)
                {
                    var forceProject = request.Mode is ScanExecutionMode.RebuildAuto or ScanExecutionMode.RebuildAll;
                    projectedOps += await ProjectFileToEnabledConnectorsAsync(latestFile.MediaFileId, force: forceProject, ct);
                }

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
            warnings,
            AnalyzedFiles: processedFiles,
            SkippedUnchangedFiles: skippedUnchanged,
            ScopeDescription: scopeLabel);

        if (notifyWhenFinished && (processedFiles > 0 || savedCanonical > 0 || conflictsDetected > 0 || warnings.Count > 0))
        {
            var eventType = conflictsDetected > 0 ? "scan_conflicts" : "scan_complete";
            await DispatchNotificationsAsync(
                eventType,
                conflictsDetected > 0
                    ? $"TimeNotch {scopeLabel}完成（含 {conflictsDetected} 条片段冲突）"
                    : $"TimeNotch {scopeLabel}完成",
                $"分析 {processedFiles} 个文件（跳过未变更 {skippedUnchanged} 个），仲裁保存 {savedCanonical} 条时间轴，完成 {projectedOps} 次多端投射" +
                (conflictsDetected > 0 ? $"，发现 {conflictsDetected} 条待复核冲突" : "") +
                (warnings.Count > 0 ? $"，{warnings.Count} 条警告" : "") + "。",
                new Dictionary<string, string>
                {
                    ["event"] = eventType,
                    ["scope"] = scopeLabel,
                    ["scannedFiles"] = scannedFiles.ToString(),
                    ["analyzedFiles"] = processedFiles.ToString(),
                    ["skippedUnchangedFiles"] = skippedUnchanged.ToString(),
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

    internal static SeasonConsensusProfile? BuildSeasonConsensusProfile(
        IReadOnlyList<MediaFileItem> seasonFiles,
        IReadOnlyDictionary<Guid, IReadOnlyList<CanonicalSegment>> existingByFile,
        IReadOnlyDictionary<Guid, List<SegmentCandidate>> candidatesByFile)
    {
        if (seasonFiles.Count < 3)
        {
            return null;
        }

        var byKind = new Dictionary<SegmentKind, SeasonKindConsensus>();
        var allSeasonEdlDrifts = new List<double>();
        var perKindStats = new Dictionary<SegmentKind, (int StrongCount, double MedianSpan, List<double> Drifts)>();

        foreach (var kind in new[] { SegmentKind.Intro, SegmentKind.Credits })
        {
            var strongSpans = new List<double>();
            var edlBoundaryDrifts = new List<double>();

            foreach (var file in seasonFiles)
            {
                var fileCands = candidatesByFile.TryGetValue(file.MediaFileId, out var list) ? list : [];
                var fileExisting = existingByFile.TryGetValue(file.MediaFileId, out var segs) ? segs : [];

                // Strong local evidence: high-confidence embedded chapter (>=0.95) or chromaprint (>=0.85)
                var strongLocal = fileCands
                    .Where(c => c.Kind == kind && IsStrongLocalEvidence(c.Provenance))
                    .OrderByDescending(ProvenanceArbiter.GetEffectiveTierScore)
                    .ThenByDescending(c => c.Provenance.Confidence)
                    .Select(c => ((double Start, double End)?)(c.StartSeconds, c.EndSeconds))
                    .FirstOrDefault();

                if (strongLocal is null)
                {
                    strongLocal = fileExisting
                        .Where(s => s.Kind == kind && IsStrongLocalEvidence(s.Provenance))
                        .OrderByDescending(s => s.Provenance.Confidence)
                        .Select(s => ((double Start, double End)?)(s.StartSeconds, s.EndSeconds))
                        .FirstOrDefault();
                }

                if (strongLocal is null || strongLocal.Value.End <= strongLocal.Value.Start)
                {
                    continue;
                }

                strongSpans.Add(strongLocal.Value.End - strongLocal.Value.Start);

                var edl = fileCands.FirstOrDefault(c =>
                    c.Kind == kind &&
                    c.Provenance.OriginKind == SegmentOriginKind.ExternalSeed);
                if (edl is not null)
                {
                    var drift = Math.Abs(edl.StartSeconds - strongLocal.Value.Start) +
                                Math.Abs(edl.EndSeconds - strongLocal.Value.End);
                    edlBoundaryDrifts.Add(drift);
                    allSeasonEdlDrifts.Add(drift);
                }
            }

            if (strongSpans.Count >= 3)
            {
                perKindStats[kind] = (strongSpans.Count, ComputeMedian(strongSpans), edlBoundaryDrifts);
            }
        }

        var seasonWideMedianDrift = allSeasonEdlDrifts.Count > 0 ? ComputeMedian(allSeasonEdlDrifts) : 0.0;
        var seasonWideEdlDrifted = allSeasonEdlDrifts.Count >= 3 && seasonWideMedianDrift >= 4.0;

        foreach (var (kind, stats) in perKindStats)
        {
            var medianDrift = stats.Drifts.Count > 0 ? ComputeMedian(stats.Drifts) : seasonWideMedianDrift;
            var edlDrifted = seasonWideEdlDrifted ||
                             (stats.Drifts.Count >= 3 && medianDrift >= 4.0) ||
                             (stats.Drifts.Count >= 2 && medianDrift >= 5.0);

            byKind[kind] = new SeasonKindConsensus(
                StrongLocalEpisodeCount: stats.StrongCount,
                MedianSpanSeconds: Math.Round(stats.MedianSpan, 2),
                EdlSystematicallyDrifted: edlDrifted,
                MedianEdlBoundaryDriftSeconds: Math.Round(medianDrift, 2));
        }

        return byKind.Count > 0 ? new SeasonConsensusProfile(seasonFiles.Count, byKind) : null;
    }

    private static bool IsStrongLocalEvidence(SegmentProvenance provenance)
    {
        if (provenance.OriginKind != SegmentOriginKind.LocalAnalysis)
        {
            return false;
        }

        return (provenance.ProviderId.Equals("analyzer.chapter", StringComparison.OrdinalIgnoreCase) && provenance.Confidence >= 0.95) ||
               (provenance.ProviderId.Equals("analyzer.chromaprint", StringComparison.OrdinalIgnoreCase) && provenance.Confidence >= 0.85);
    }

    private static double ComputeMedian(List<double> values)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        values.Sort();
        var mid = values.Count / 2;
        return values.Count % 2 == 1
            ? values[mid]
            : (values[mid - 1] + values[mid]) * 0.5;
    }

    private async Task<(MediaFileItem? File, bool SeriesUpdated, bool ChangedOrNew)> IngestSingleDiskEntryAsync(
        StorageMountConfig mount,
        StorageFileEntry rawFile,
        Dictionary<string, MediaSeries> seriesCacheByDir,
        CancellationToken ct)
    {
        var seriesUpdated = false;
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
                        // Preserve any manually curated provider IDs / titles if series already exists
                        var existingSeriesList = await dataStore.MediaCatalog.ListSeriesAsync(ct);
                        var existingSeries = existingSeriesList.FirstOrDefault(s =>
                            string.Equals(s.RootPath, resolved.RootPath, StringComparison.OrdinalIgnoreCase));
                        if (existingSeries is not null)
                        {
                            resolved = resolved with
                            {
                                SeriesId = existingSeries.SeriesId,
                                ProviderIds = MergeProviderIds(existingSeries.ProviderIds, resolved.ProviderIds)
                            };
                        }

                        parentSeries = await dataStore.MediaCatalog.UpsertSeriesAsync(resolved, ct);
                        seriesCacheByDir[seriesDir] = parentSeries;
                        seriesUpdated = true;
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
            return (null, seriesUpdated, false);
        }

        var existingFile = await dataStore.MediaCatalog.FindMediaFileByPathAsync(fileItem.CanonicalPath, ct);
        var changedOrNew = existingFile is null ||
                           existingFile.LastAnalyzedUtc is null ||
                           existingFile.FileSizeBytes != rawFile.SizeBytes ||
                           Math.Abs((existingFile.LastWriteUtc - rawFile.LastWriteUtc).TotalSeconds) > 2.0 ||
                           existingFile.HasSidecarEdl != fileItem.HasSidecarEdl ||
                           existingFile.HasSidecarNfo != fileItem.HasSidecarNfo;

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
        return (fileItem, seriesUpdated, changedOrNew);
    }

    private static ExternalProviderIds MergeProviderIds(ExternalProviderIds existing, ExternalProviderIds resolved) =>
        new()
        {
            TmdbId = !string.IsNullOrWhiteSpace(existing.TmdbId) ? existing.TmdbId : resolved.TmdbId,
            TvdbId = !string.IsNullOrWhiteSpace(existing.TvdbId) ? existing.TvdbId : resolved.TvdbId,
            ImdbId = !string.IsNullOrWhiteSpace(existing.ImdbId) ? existing.ImdbId : resolved.ImdbId,
            AniListId = !string.IsNullOrWhiteSpace(existing.AniListId) ? existing.AniListId : resolved.AniListId,
            MalId = !string.IsNullOrWhiteSpace(existing.MalId) ? existing.MalId : resolved.MalId,
            AniDbId = !string.IsNullOrWhiteSpace(existing.AniDbId) ? existing.AniDbId : resolved.AniDbId,
            BangumiId = !string.IsNullOrWhiteSpace(existing.BangumiId) ? existing.BangumiId : resolved.BangumiId,
            TraktId = !string.IsNullOrWhiteSpace(existing.TraktId) ? existing.TraktId : resolved.TraktId
        };

    private async Task<List<MediaFileItem>> SelectScopedCatalogFilesAsync(ScanScopeRequest request, CancellationToken ct)
    {
        if (request.Scope == ScanScopeKind.File && request.MediaFileId.HasValue)
        {
            var single = await dataStore.MediaCatalog.GetMediaFileAsync(request.MediaFileId.Value, ct);
            return single is null ? [] : [single];
        }

        if (request.Scope == ScanScopeKind.Series && request.SeriesId.HasValue)
        {
            return [.. await dataStore.MediaCatalog.ListMediaFilesAsync(seriesId: request.SeriesId.Value, ct: ct)];
        }

        if (request.Scope == ScanScopeKind.Season && request.SeriesId.HasValue)
        {
            var allInSeries = await dataStore.MediaCatalog.ListMediaFilesAsync(seriesId: request.SeriesId.Value, ct: ct);
            return [.. allInSeries.Where(f => !request.SeasonNumber.HasValue || f.EffectiveSeasonNumber == request.SeasonNumber.Value || f.SeasonNumber == request.SeasonNumber.Value)];
        }

        var all = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);

        if (request.Scope == ScanScopeKind.Mount && !string.IsNullOrWhiteSpace(request.MountId))
        {
            return [.. all.Where(f => string.Equals(f.StorageMountId, request.MountId, StringComparison.OrdinalIgnoreCase))];
        }

        if (request.Scope == ScanScopeKind.PathPrefix && !string.IsNullOrWhiteSpace(request.PathPrefix))
        {
            var norm = Path.GetFullPath(request.PathPrefix).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return [.. all.Where(f =>
                f.CanonicalPath.Equals(norm, StringComparison.OrdinalIgnoreCase) ||
                f.CanonicalPath.StartsWith(norm + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                f.CanonicalPath.StartsWith(norm + "/", StringComparison.OrdinalIgnoreCase))];
        }

        return [.. all];
    }

    private async Task<string> DescribeScopeAsync(ScanScopeRequest request, CancellationToken ct)
    {
        var modeSuffix = request.Mode switch
        {
            ScanExecutionMode.Incremental => "增量补齐",
            ScanExecutionMode.RebuildAuto => "重建自动片段",
            ScanExecutionMode.RebuildAll => "彻底重建",
            _ => "扫描"
        };

        return request.Scope switch
        {
            ScanScopeKind.File when request.MediaFileId.HasValue =>
                $"单集{(await dataStore.MediaCatalog.GetMediaFileAsync(request.MediaFileId.Value, ct))?.Title ?? request.MediaFileId.Value.ToString()[..8]} · {modeSuffix}",
            ScanScopeKind.Season when request.SeriesId.HasValue =>
                $"{(await dataStore.MediaCatalog.GetSeriesAsync(request.SeriesId.Value, ct))?.Title ?? "剧集"} S{(request.SeasonNumber ?? 1):D2} · {modeSuffix}",
            ScanScopeKind.Series when request.SeriesId.HasValue =>
                $"{(await dataStore.MediaCatalog.GetSeriesAsync(request.SeriesId.Value, ct))?.Title ?? "剧集"} · {modeSuffix}",
            ScanScopeKind.Mount when !string.IsNullOrWhiteSpace(request.MountId) =>
                $"挂载 {request.MountId} · {modeSuffix}",
            ScanScopeKind.PathPrefix when !string.IsNullOrWhiteSpace(request.PathPrefix) =>
                $"指定路径 · {modeSuffix}",
            _ => $"全库 · {modeSuffix}"
        };
    }

    private static StorageMountConfig? FindOwningMount(IReadOnlyList<StorageMountConfig> mounts, string fullPath)
    {
        var normalized = Path.GetFullPath(fullPath);
        return mounts
            .OrderByDescending(m => m.LocalMountPath.Length)
            .FirstOrDefault(m =>
            {
                var root = Path.GetFullPath(m.LocalMountPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return normalized.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                       normalized.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            });
    }

    private static IEnumerable<StorageFileEntry> EnumerateMediaEntriesUnderDirectory(string mountRoot, string targetDir)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System
        };

        foreach (var fullPath in Directory.EnumerateFiles(targetDir, "*.*", options))
        {
            if (IsIgnoredPath(fullPath) || !IsSupportedMediaExtension(fullPath))
            {
                continue;
            }

            FileInfo fi;
            try
            {
                fi = new FileInfo(fullPath);
                if (!fi.Exists || fi.Length == 0) continue;
            }
            catch
            {
                continue;
            }

            yield return new StorageFileEntry(
                fullPath,
                Path.GetRelativePath(mountRoot, fullPath),
                fi.Length,
                new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero));
        }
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
