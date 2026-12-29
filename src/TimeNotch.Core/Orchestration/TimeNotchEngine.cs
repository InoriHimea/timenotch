// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.Arbitration;
using TimeNotch.Core.Benchmark;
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

public sealed partial class TimeNotchEngine(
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
            var mount = allMounts.FirstOrDefault(m => m.MountId == existing.StorageMountId)
                        ?? FindOwningMount(allMounts, existing.CanonicalPath);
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
        var isRebuildMode = request.Mode is ScanExecutionMode.RebuildAuto or ScanExecutionMode.RebuildAll;
        var clearManualAndTombstones = request.Mode == ScanExecutionMode.RebuildAll && !request.PreserveManualSegments;

        var registryConfig = RegistryConfigResolver.Resolve(
            await dataStore.Settings.GetRegistryConfigAsync(ct)).Config;
        var analyzerSettings = await GetGlobalAnalyzerSettingsAsync(ct);
        var sharedAnalyzerOptions = BuildAnalyzerOptionsDictionary(analyzerSettings);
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

            var dbExistingByFile = new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>();
            var existingByFile = new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>();
            var candidatesByFile = seasonContextFiles.ToDictionary(f => f.MediaFileId, _ => new List<SegmentCandidate>());
            var backfilledSiblingIds = new HashSet<Guid>();
            var backfilledSiblings = new List<MediaFileItem>();

            foreach (var f in seasonContextFiles)
            {
                var persisted = await dataStore.Segments.GetSegmentsForFileAsync(f.MediaFileId, ct);
                dbExistingByFile[f.MediaFileId] = persisted;

                // Upstream #1208 safety: never erase standing segments in the database before probing/arbitration
                // completes. In Rebuild modes, filter the in-memory baseline passed to analyzers & arbiter instead,
                // and atomically replace DB rows per file only after a valid analysis pass finishes.
                if (isRebuildMode && targetIdSet.Contains(f.MediaFileId))
                {
                    existingByFile[f.MediaFileId] = clearManualAndTombstones
                        ? []
                        : persisted
                            .Where(s => s.Provenance.OriginKind == SegmentOriginKind.ManualUser ||
                                        (request.Mode == ScanExecutionMode.RebuildAuto &&
                                         s.Provenance.VerificationState == SegmentVerificationState.UserVerified))
                            .ToList();
                }
                else
                {
                    existingByFile[f.MediaFileId] = persisted;
                }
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
            if (request.ImportEdlSeeds && analyzerSettings.EnableEdlSeedImport)
            {
                var effEdlOptions = request.EdlOptions ?? analyzerSettings.DefaultEdlImport ?? new EdlImportOptions();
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
            var sharedOptions = new Dictionary<string, string>(sharedAnalyzerOptions, StringComparer.OrdinalIgnoreCase);

            foreach (var analyzer in registry.SegmentAnalyzers)
            {
                if (!IsAnalyzerEnabled(analyzer.PluginId, analyzerSettings))
                {
                    continue;
                }
                try
                {
                    // Refresh any files whose DurationMs was newly probed or self-healed by an earlier analyzer
                    for (var i = 0; i < seasonContextFiles.Count; i++)
                    {
                        var refreshed = await dataStore.MediaCatalog.GetMediaFileAsync(seasonContextFiles[i].MediaFileId, ct);
                        if (refreshed is { DurationMs: > 0 } && refreshed.DurationMs != seasonContextFiles[i].DurationMs)
                        {
                            seasonContextFiles[i] = refreshed;
                        }
                    }

                    for (var i = 0; i < groupTargets.Count; i++)
                    {
                        var refreshed = await dataStore.MediaCatalog.GetMediaFileAsync(groupTargets[i].MediaFileId, ct);
                        if (refreshed is { DurationMs: > 0 } && refreshed.DurationMs != groupTargets[i].DurationMs)
                        {
                            groupTargets[i] = refreshed;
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
                        sharedOptions,
                        targetIdSet);

                    var found = await analyzer.AnalyzeBatchAsync(batchCtx, ct);
                    foreach (var c in found)
                    {
                        if (!candidatesByFile.TryGetValue(c.MediaFileId, out var list))
                        {
                            continue;
                        }

                        if (targetIdSet.Contains(c.MediaFileId))
                        {
                            list.Add(c);
                            totalCandidates++;
                        }
                        else if (request.Mode == ScanExecutionMode.Incremental &&
                                 c.Kind is SegmentKind.Intro or SegmentKind.Credits or SegmentKind.Preview &&
                                 existingByFile.TryGetValue(c.MediaFileId, out var sibExisting) &&
                                 sibExisting.All(s => s.Kind != c.Kind) &&
                                 !await dataStore.Tombstones.HasTombstoneAsync(c.MediaFileId, c.Kind, ct))
                        {
                            // Weekly airing / cour-transition backfill: a previously ingested sibling that lacked
                            // Intro/Credits (e.g. S01E01 before S01E02 arrived, or E13 before E14 arrived) just
                            // matched against the newly arrived episode -> promote for backfill arbitration & projection!
                            list.Add(c);
                            totalCandidates++;
                            if (backfilledSiblingIds.Add(c.MediaFileId))
                            {
                                var sibFile = seasonContextFiles.FirstOrDefault(x => x.MediaFileId == c.MediaFileId);
                                if (sibFile is not null)
                                {
                                    backfilledSiblings.Add(sibFile);
                                    totalTargetFiles++;
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Analyzer {AnalyzerId} reported warning on season batch", analyzer.PluginId);
                    warnings.Add($"Analyzer {analyzer.PluginId}: {ex.Message}");
                }
            }

            // 4. Community Sources Fallback & Cross-Check (target files missing Intro/Credits OR showing
            //    suspiciously short/truncated local Intro/Credits that may signal a double-ED or dialogue-cut mismatch)
            if (request.QueryCommunity && analyzerSettings.EnableCommunitySources)
            {
                foreach (var f in groupTargets)
                {
                    var currentFileCandidates = candidatesByFile[f.MediaFileId];
                    var existingForFile = existingByFile[f.MediaFileId];
                    var hasIntro = currentFileCandidates.Any(c => c.Kind == SegmentKind.Intro) ||
                                   existingForFile.Any(s => s.Kind == SegmentKind.Intro);
                    var hasCredits = currentFileCandidates.Any(c => c.Kind == SegmentKind.Credits) ||
                                     existingForFile.Any(s => s.Kind == SegmentKind.Credits);

                    var fileDurSec = f.DurationMs / 1000.0;
                    var localCreditsMaxSpan = currentFileCandidates
                        .Where(c => c.Kind == SegmentKind.Credits && c.Provenance.OriginKind == SegmentOriginKind.LocalAnalysis)
                        .Select(c => c.EndSeconds - c.StartSeconds)
                        .DefaultIfEmpty(0)
                        .Max();
                    var localIntroMaxSpan = currentFileCandidates
                        .Where(c => c.Kind == SegmentKind.Intro && c.Provenance.OriginKind == SegmentOriginKind.LocalAnalysis)
                        .Select(c => c.EndSeconds - c.StartSeconds)
                        .DefaultIfEmpty(0)
                        .Max();
                    var hasExtendedStitchCredits = currentFileCandidates.Any(c =>
                        c.Kind == SegmentKind.Credits &&
                        c.Provenance.OriginKind == SegmentOriginKind.LocalAnalysis &&
                        c.Provenance.UpstreamReference?.Contains("extended-stitch", StringComparison.OrdinalIgnoreCase) == true);
                    var needsBoundaryCrossCheck = fileDurSec >= 900.0 &&
                        ((localCreditsMaxSpan > 0 && (localCreditsMaxSpan < 70.0 || localCreditsMaxSpan > 102.0)) ||
                         hasExtendedStitchCredits ||
                         (localIntroMaxSpan > 0 && localIntroMaxSpan < 65.0));

                    if (hasIntro && hasCredits && !needsBoundaryCrossCheck)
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

            // 5. Build season-level consensus profile & run Provenance Arbitration + Projection (target & backfilled files!)
            var seasonConsensus = BuildSeasonConsensusProfile(seasonContextFiles, existingByFile, candidatesByFile);
            var filesToCommit = groupTargets
                .Concat(backfilledSiblings)
                .OrderBy(x => x.EpisodeNumber ?? int.MaxValue)
                .ToList();

            foreach (var f in filesToCommit)
            {
                var latestFile = await dataStore.MediaCatalog.GetMediaFileAsync(f.MediaFileId, ct) ?? f;
                var fileCandidates = candidatesByFile[f.MediaFileId];
                var dbPriorSegments = dbExistingByFile.TryGetValue(latestFile.MediaFileId, out var dbPrior) ? dbPrior : [];
                var isBackfilledSibling = backfilledSiblingIds.Contains(latestFile.MediaFileId);

                // Upstream #1208 inconclusive probe guard: never erase standing DB segments during a rebuild when
                // the media file is currently unreachable/offline on the mount and produced zero replacement candidates.
                if (isRebuildMode &&
                    dbPriorSegments.Count > 0 &&
                    fileCandidates.Count == 0 &&
                    !File.Exists(latestFile.CanonicalPath))
                {
                    warnings.Add($"跳过重建 {latestFile.Title}：媒体文件暂不可访问（{latestFile.CanonicalPath}），已保留原有 {dbPriorSegments.Count} 条片段。");
                    processedFiles++;
                    onProgress?.Invoke(groupLabel, processedFiles, Math.Max(1, totalTargetFiles));
                    continue;
                }

                if (fileCandidates.Count > 0)
                {
                    if (isBackfilledSibling)
                    {
                        var priorCands = await dataStore.Segments.GetCandidatesForFileAsync(latestFile.MediaFileId, ct);
                        var backfilledKinds = fileCandidates.Select(c => c.Kind).ToHashSet();
                        var mergedCands = priorCands
                            .Where(c => !(backfilledKinds.Contains(c.Kind) &&
                                          c.Provenance.ProviderId.StartsWith("analyzer.chromaprint", StringComparison.OrdinalIgnoreCase)))
                            .Concat(fileCandidates)
                            .ToList();
                        await dataStore.Segments.SaveCandidatesAsync(latestFile.MediaFileId, mergedCands, ct);
                    }
                    else
                    {
                        await dataStore.Segments.SaveCandidatesAsync(latestFile.MediaFileId, fileCandidates, ct);
                    }
                }

                var tombstones = await dataStore.Tombstones.ListTombstonesAsync(latestFile.MediaFileId, ct);
                if (clearManualAndTombstones && tombstones.Count > 0)
                {
                    foreach (var tb in tombstones)
                    {
                        await dataStore.Tombstones.RemoveTombstoneAsync(latestFile.MediaFileId, tb.Kind, ct);
                    }
                    tombstones = [];
                }

                var tombstonedKinds = tombstones.Select(t => t.Kind).ToHashSet();

                // Detect double-ED structure and optionally refine the Part 1 / Part 2 transition boundary
                // via a single targeted black+silence probe on the narrow gap between Part 1 start and Part 2 start.
                var latestFileDurSec = latestFile.DurationMs / 1000.0;
                var doubleCreditsPlan = ArbitrationAdvisoryBuilder.DetectDoubleCreditsPlan(fileCandidates, latestFileDurSec);
                if (doubleCreditsPlan is not null &&
                    doubleCreditsPlan.SplitEvidence == "candidate:boundary" &&
                    analyzerSettings.EnableBoundarySnapToCut &&
                    File.Exists(latestFile.CanonicalPath))
                {
                    var winStart = doubleCreditsPlan.Part1StartSeconds + 15.0;
                    var winEnd = Math.Min(latestFileDurSec - 15.0, doubleCreditsPlan.Part2StartSeconds + 5.0);
                    if (winEnd - winStart >= 5.0)
                    {
                        var probedCut = await ProbeTransitionCutWithFfmpegAsync(
                            latestFile.CanonicalPath,
                            winStart,
                            winEnd - winStart,
                            doubleCreditsPlan.Part2StartSeconds,
                            ct);
                        if (probedCut.HasValue)
                        {
                            doubleCreditsPlan = ArbitrationAdvisoryBuilder.DetectDoubleCreditsPlan(
                                fileCandidates,
                                latestFileDurSec,
                                probedCut) ?? doubleCreditsPlan;
                        }
                    }
                }

                var outcome = ProvenanceArbiter.ArbitrateForFile(
                    latestFile,
                    existingByFile[latestFile.MediaFileId],
                    fileCandidates,
                    tombstonedKinds,
                    registryConfig.DurationToleranceMs,
                    seasonConsensus,
                    doubleCreditsStrategy: analyzerSettings.DoubleCreditsSkipStrategy,
                    doubleCreditsPlan: doubleCreditsPlan);

                var winningKinds = outcome.WinningSegments.Select(w => w.Kind).ToHashSet();
                foreach (var priorSeg in dbPriorSegments)
                {
                    var protectManual = priorSeg.Provenance.OriginKind == SegmentOriginKind.ManualUser && !clearManualAndTombstones;
                    if (!protectManual && !winningKinds.Contains(priorSeg.Kind))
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
        var resolvedMissingEpisodeOrSeason = existingFile is not null &&
            ((fileItem.EpisodeNumber.HasValue && existingFile.EpisodeNumber != fileItem.EpisodeNumber) ||
             (fileItem.SeasonNumber.HasValue && existingFile.SeasonNumber != fileItem.SeasonNumber));
        var changedOrNew = existingFile is null ||
                           existingFile.LastAnalyzedUtc is null ||
                           existingFile.FileSizeBytes != rawFile.SizeBytes ||
                           Math.Abs((existingFile.LastWriteUtc - rawFile.LastWriteUtc).TotalSeconds) > 2.0 ||
                           existingFile.HasSidecarEdl != fileItem.HasSidecarEdl ||
                           existingFile.HasSidecarNfo != fileItem.HasSidecarNfo ||
                           resolvedMissingEpisodeOrSeason;

        if (existingFile is not null)
        {
            fileItem = fileItem with
            {
                MediaFileId = existingFile.MediaFileId,
                DurationMs = fileItem.DurationMs > 0 ? fileItem.DurationMs : existingFile.DurationMs,
                EpisodeProviderIds = fileItem.EpisodeProviderIds.HasAny
                    ? MergeProviderIds(fileItem.EpisodeProviderIds, existingFile.EpisodeProviderIds)
                    : existingFile.EpisodeProviderIds,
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

    private static readonly Regex BlackDetectLineRegex = new(
        @"black_start:(?<start>\d+(?:\.\d+)?)\s+black_end:(?<end>\d+(?:\.\d+)?)\s+black_duration:(?<dur>\d+(?:\.\d+)?)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SilenceStartLineRegex = new(
        @"silence_start:\s*(?<start>-?\d+(?:\.\d+)?)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SilenceEndLineRegex = new(
        @"silence_end:\s*(?<end>-?\d+(?:\.\d+)?)\s*\|\s*silence_duration:\s*(?<dur>\d+(?:\.\d+)?)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static (double TransitionStartSeconds, double TransitionEndSeconds, string Evidence)? ParseBestTransitionCutFromFfmpegStderr(
        string stderr,
        double windowStartSeconds,
        double preferredNearSeconds)
    {
        if (string.IsNullOrWhiteSpace(stderr))
        {
            return null;
        }

        var blacks = new List<(double Start, double End, double Dur)>();
        var silences = new List<(double Start, double End, double Dur)>();
        double? pendingSilenceStart = null;

        foreach (var rawLine in stderr.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            var bm = BlackDetectLineRegex.Match(line);
            if (bm.Success &&
                double.TryParse(bm.Groups["start"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var bs) &&
                double.TryParse(bm.Groups["end"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var be) &&
                double.TryParse(bm.Groups["dur"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var bd) &&
                bd is >= 0.4 and <= 10.0)
            {
                blacks.Add((windowStartSeconds + bs, windowStartSeconds + be, bd));
                continue;
            }

            var sm = SilenceStartLineRegex.Match(line);
            if (sm.Success &&
                double.TryParse(sm.Groups["start"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ss))
            {
                pendingSilenceStart = Math.Max(0, ss);
                continue;
            }

            var em = SilenceEndLineRegex.Match(line);
            if (em.Success &&
                double.TryParse(em.Groups["end"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var se) &&
                double.TryParse(em.Groups["dur"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var sd) &&
                sd is >= 0.4 and <= 10.0)
            {
                var startVal = pendingSilenceStart ?? Math.Max(0, se - sd);
                silences.Add((windowStartSeconds + startVal, windowStartSeconds + se, sd));
                pendingSilenceStart = null;
            }
        }

        // Prefer a clean black+silence transition closest to preferredNearSeconds
        var blackPlusSilence = blacks
            .Where(b => silences.Any(s => s.Start <= b.End + 1.5 && s.End >= b.Start - 1.5))
            .OrderBy(b => Math.Abs(b.End - preferredNearSeconds))
            .FirstOrDefault();

        if (blackPlusSilence.Dur > 0)
        {
            return (Math.Round(blackPlusSilence.Start, 3), Math.Round(blackPlusSilence.End, 3), "black+silence");
        }

        var blackOnly = blacks
            .OrderBy(b => Math.Abs(b.End - preferredNearSeconds))
            .FirstOrDefault();
        if (blackOnly.Dur > 0)
        {
            return (Math.Round(blackOnly.Start, 3), Math.Round(blackOnly.End, 3), "black");
        }

        var silenceOnly = silences
            .Where(s => s.Dur >= 0.8)
            .OrderBy(s => Math.Abs(s.End - preferredNearSeconds))
            .FirstOrDefault();
        if (silenceOnly.Dur > 0)
        {
            return (Math.Round(silenceOnly.Start, 3), Math.Round(silenceOnly.End, 3), "silence");
        }

        return null;
    }

    private static async Task<(double TransitionStartSeconds, double TransitionEndSeconds, string Evidence)?> ProbeTransitionCutWithFfmpegAsync(
        string filePath,
        double windowStartSeconds,
        double windowDurationSeconds,
        double preferredNearSeconds,
        CancellationToken ct)
    {
        try
        {
            var ffmpegExe = Environment.GetEnvironmentVariable("TIMENOTCH_FFMPEG_PATH") ?? "ffmpeg";
            var psi = new ProcessStartInfo(ffmpegExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-loglevel");
            psi.ArgumentList.Add("info");
            psi.ArgumentList.Add("-ss");
            psi.ArgumentList.Add(windowStartSeconds.ToString("0.###", CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(filePath);
            psi.ArgumentList.Add("-t");
            psi.ArgumentList.Add(windowDurationSeconds.ToString("0.###", CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("-vf");
            psi.ArgumentList.Add("blackdetect=d=0.4:pix_th=0.10");
            psi.ArgumentList.Add("-af");
            psi.ArgumentList.Add("silencedetect=n=-38dB:d=0.4");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("null");
            psi.ArgumentList.Add("-");

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return null;
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));

            var errTask = proc.StandardError.ReadToEndAsync(cts.Token);
            var outTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            var stderr = await errTask;
            _ = await outTask;

            return ParseBestTransitionCutFromFfmpegStderr(stderr, windowStartSeconds, preferredNearSeconds);
        }
        catch
        {
            return null;
        }
    }
}
