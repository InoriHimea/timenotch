// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Collections.Concurrent;
using System.Text.Json;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.Orchestration;

namespace TimeNotch.Server;

public sealed class BuiltInTriggersPlugin : ITimeNotchPlugin
{
    public PluginManifest Manifest { get; } = new()
    {
        Id = "triggers.webhook",
        Name = "Inbound Webhook Trigger Parser (Jellyfin / Sonarr / TMM / Generic)",
        Version = "1.0.0",
        Axes = [PluginExtensionAxis.TriggerSource],
        Description = "Parses Jellyfin ItemAdded, Sonarr OnDownload, tinyMediaManager, and generic webhook payloads into quiet-period debounced scan tasks."
    };

    public void Register(IPluginRegistrar registrar)
    {
        registrar.RegisterTriggerSource(new InboundWebhookTriggerSource());
    }
}

public sealed class InboundWebhookTriggerSource : ITriggerSource
{
    public string PluginId => "trigger.webhook";

    public InboundTriggerEvent? ParseWebhookPayload(string sourceType, string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;

            string? path = TryGetString(root, "Path")
                           ?? TryGetString(root, "ItemPath")
                           ?? TryGetString(root, "path");

            if (path is null &&
                root.TryGetProperty("episodeFile", out var ef) &&
                ef.ValueKind == JsonValueKind.Object)
            {
                path = TryGetString(ef, "path") ?? TryGetString(ef, "relativePath");
            }

            var eventType = TryGetString(root, "NotificationType")
                            ?? TryGetString(root, "eventType")
                            ?? TryGetString(root, "event")
                            ?? "ItemAdded";

            var tmdb = TryGetString(root, "Provider_tmdb") ?? TryGetString(root, "tmdbId");
            var tvdb = TryGetString(root, "Provider_tvdb") ?? TryGetString(root, "tvdbId");
            var imdb = TryGetString(root, "Provider_imdb") ?? TryGetString(root, "imdbId");

            if (root.TryGetProperty("series", out var sObj) && sObj.ValueKind == JsonValueKind.Object)
            {
                tvdb ??= TryGetString(sObj, "tvdbId");
                tmdb ??= TryGetString(sObj, "tmdbId");
                imdb ??= TryGetString(sObj, "imdbId");
            }

            return new InboundTriggerEvent(
                sourceType,
                eventType,
                path,
                new ExternalProviderIds
                {
                    TmdbId = tmdb,
                    TvdbId = tvdb,
                    ImdbId = imdb
                },
                DateTimeOffset.UtcNow);
        }
        catch
        {
            return null;
        }
    }

    private static string? TryGetString(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el))
        {
            return null;
        }

        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.ToString(),
            _ => null
        };
    }
}

public sealed record MountWatcherStatusDto(
    string MountId,
    string MountName,
    StorageKind Kind,
    bool WatchEnabled,
    string ActiveStrategy,
    int QuietPeriodSeconds,
    int PollingIntervalSeconds,
    bool Healthy,
    string? Note);

public sealed record PendingIngestFileDto(
    string FullPath,
    string FileName,
    string MountId,
    string Source,
    long LastSeenSizeBytes,
    DateTimeOffset ReadyAtUtc,
    double SecondsRemaining);

public sealed record RecentIngestEventDto(
    DateTimeOffset ProcessedAtUtc,
    string Source,
    int FilesProcessed,
    int SegmentsSaved,
    int ProjectedOperations,
    string Summary);

public sealed record IngestStatusSnapshotDto(
    bool WatcherActive,
    int ActiveMountCount,
    int PendingStabilizingCount,
    int IncrementalSweepMinutes,
    DateTimeOffset? NextSweepUtc,
    IReadOnlyList<MountWatcherStatusDto> Mounts,
    IReadOnlyList<PendingIngestFileDto> PendingFiles,
    IReadOnlyList<RecentIngestEventDto> RecentEvents);

public sealed class RealtimeIngestTracker
{
    private sealed class PendingFileState
    {
        public required string FullPath { get; init; }
        public required string MountId { get; init; }
        public required string Source { get; init; }
        public long LastSeenSizeBytes { get; set; }
        public DateTime LastSeenWriteUtc { get; set; }
        public int QuietPeriodSeconds { get; set; }
        public DateTimeOffset ReadyAtUtc { get; set; }
    }

    private readonly ConcurrentDictionary<string, PendingFileState> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, MountWatcherStatusDto> _mountStatuses = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<RecentIngestEventDto> _recent = new();
    private volatile int _mountsVersion;

    public int MountsVersion => _mountsVersion;
    public bool WatcherActive { get; set; }
    public int IncrementalSweepMinutes { get; set; }
    public DateTimeOffset? NextSweepUtc { get; set; }

    public void NotifyMountsChanged() => Interlocked.Increment(ref _mountsVersion);

    public void SetMountStatuses(IEnumerable<MountWatcherStatusDto> statuses)
    {
        _mountStatuses.Clear();
        foreach (var s in statuses)
        {
            _mountStatuses[s.MountId] = s;
        }
    }

    public bool EnqueueCandidateFile(string fullPath, string mountId, string source, int quietPeriodSeconds)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || TimeNotchEngine.IsIgnoredPath(fullPath))
        {
            return false;
        }

        if (!TimeNotchEngine.IsSupportedMediaExtension(fullPath) && !TimeNotchEngine.IsSupportedSidecarExtension(fullPath))
        {
            return false;
        }

        long size = 0;
        DateTime writeUtc = DateTime.UtcNow;
        try
        {
            if (File.Exists(fullPath))
            {
                var fi = new FileInfo(fullPath);
                size = fi.Length;
                writeUtc = fi.LastWriteTimeUtc;
            }
        }
        catch
        {
            // File may still be opening; stability check will verify later
        }

        var quiet = Math.Clamp(quietPeriodSeconds, 2, 300);
        var readyAt = DateTimeOffset.UtcNow.AddSeconds(quiet);

        _pending.AddOrUpdate(
            fullPath,
            _ => new PendingFileState
            {
                FullPath = fullPath,
                MountId = mountId,
                Source = source,
                LastSeenSizeBytes = size,
                LastSeenWriteUtc = writeUtc,
                QuietPeriodSeconds = quiet,
                ReadyAtUtc = readyAt
            },
            (_, existing) =>
            {
                existing.LastSeenSizeBytes = size;
                existing.LastSeenWriteUtc = writeUtc;
                existing.QuietPeriodSeconds = quiet;
                existing.ReadyAtUtc = readyAt;
                return existing;
            });

        return true;
    }

    /// <summary>
    /// Drains pending files whose quiet period has elapsed AND whose size/mtime/read-lock have stabilized.
    /// Still-writing files are automatically extended instead of triggering premature FFmpeg errors.
    /// </summary>
    public IReadOnlyList<(string FullPath, string Source)> DrainStableFiles(DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var stable = new List<(string FullPath, string Source)>();

        foreach (var kv in _pending)
        {
            var state = kv.Value;
            if (state.ReadyAtUtc > now)
            {
                continue;
            }

            if (!File.Exists(state.FullPath))
            {
                _pending.TryRemove(kv.Key, out _);
                continue;
            }

            FileInfo fi;
            try
            {
                fi = new FileInfo(state.FullPath);
            }
            catch
            {
                state.ReadyAtUtc = now.AddSeconds(Math.Clamp(state.QuietPeriodSeconds, 5, 30));
                continue;
            }

            if (fi.Length <= 0 || fi.Length != state.LastSeenSizeBytes || fi.LastWriteTimeUtc != state.LastSeenWriteUtc)
            {
                state.LastSeenSizeBytes = fi.Length;
                state.LastSeenWriteUtc = fi.LastWriteTimeUtc;
                state.ReadyAtUtc = now.AddSeconds(Math.Clamp(state.QuietPeriodSeconds, 5, 30));
                continue;
            }

            // Ensure writer has released exclusive lock
            if (!CanOpenForSharedRead(state.FullPath))
            {
                state.ReadyAtUtc = now.AddSeconds(10);
                continue;
            }

            if (_pending.TryRemove(kv.Key, out _))
            {
                stable.Add((state.FullPath, state.Source));
            }
        }

        return stable;
    }

    public void RecordRecentEvent(string source, ScanAndAnalyzeSummary summary)
    {
        _recent.Enqueue(new RecentIngestEventDto(
            DateTimeOffset.UtcNow,
            source,
            summary.AnalyzedFiles,
            summary.CanonicalSegmentsSaved,
            summary.ProjectedOperations,
            $"处理 {summary.AnalyzedFiles} 个新文件，落库 {summary.CanonicalSegmentsSaved} 条时间轴，投射 {summary.ProjectedOperations} 次"));

        while (_recent.Count > 25 && _recent.TryDequeue(out _))
        {
        }
    }

    public IngestStatusSnapshotDto Snapshot()
    {
        var now = DateTimeOffset.UtcNow;
        var pending = _pending.Values
            .OrderBy(p => p.ReadyAtUtc)
            .Select(p => new PendingIngestFileDto(
                p.FullPath,
                Path.GetFileName(p.FullPath),
                p.MountId,
                p.Source,
                p.LastSeenSizeBytes,
                p.ReadyAtUtc,
                Math.Round(Math.Max(0, (p.ReadyAtUtc - now).TotalSeconds), 1)))
            .ToList();

        var mounts = _mountStatuses.Values.OrderBy(m => m.MountName, StringComparer.OrdinalIgnoreCase).ToList();
        return new IngestStatusSnapshotDto(
            WatcherActive,
            mounts.Count(m => m.WatchEnabled && m.Healthy),
            pending.Count,
            IncrementalSweepMinutes,
            NextSweepUtc,
            mounts,
            pending,
            [.. _recent.Reverse()]);
    }

    private static bool CanOpenForSharedRead(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return fs.Length > 0;
        }
        catch
        {
            return false;
        }
    }
}

public sealed class QuietPeriodSchedulerHostedService(
    TimeNotchEngine engine,
    BackgroundJobCoordinator jobs,
    RealtimeIngestTracker ingestTracker,
    ILogger<QuietPeriodSchedulerHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (jobs.HasActiveJob(BackgroundJobKind.ScanAndAnalyze) || jobs.HasActiveJob(BackgroundJobKind.RealtimeIngest))
            {
                continue;
            }

            var ready = engine.WebhookQueue.DrainReady();
            if (ready.Count == 0)
            {
                continue;
            }

            var triggers = ready.Select(r => r.Trigger).ToList();
            logger.LogInformation("Draining {Count} matured quiet-period webhook events into targeted realtime ingest", triggers.Count);
            jobs.Enqueue(
                BackgroundJobKind.RealtimeIngest,
                $"Webhook 即时处理 ({triggers.Count} 事件)",
                async (progress, ct) =>
                {
                    var summary = await engine.ProcessWebhookTriggersAsync(triggers, ct, progress.Report);
                    ingestTracker.RecordRecentEvent("Webhook", summary);
                    return new BackgroundJobWorkResult(
                        $"即时处理完成：分析 {summary.AnalyzedFiles} 个新/变更文件（跳过未变更 {summary.SkippedUnchangedFiles} 个），仲裁保存 {summary.CanonicalSegmentsSaved} 条时间轴，投射 {summary.ProjectedOperations} 次。",
                        summary.Warnings);
                });
        }
    }
}

/// <summary>
/// Watches enabled mounts for newly landed files (FileSystemWatcher for Local mounts, lightweight metadata-diff
/// polling for NFS/SMB mounts) and processes new arrivals immediately after write-stability verification.
/// </summary>
public sealed class MediaIngestWatcherHostedService(
    IDataStoreProvider dataStore,
    TimeNotchEngine engine,
    BackgroundJobCoordinator jobs,
    RealtimeIngestTracker tracker,
    ILogger<MediaIngestWatcherHostedService> logger) : BackgroundService
{
    private sealed class PollingState
    {
        public required StorageMountConfig Mount { get; set; }
        public DateTimeOffset NextPollUtc { get; set; }
        public bool BaselineInitialized { get; set; }
        public Dictionary<string, (long Size, long LastWriteTicks)> KnownFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<string, FileSystemWatcher> _fswByMount = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PollingState> _pollByMount = new(StringComparer.OrdinalIgnoreCase);
    private int _appliedMountsVersion = -1;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        tracker.WatcherActive = true;
        try
        {
            await ReconcileMountWatchersAsync(stoppingToken);

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
            var lastReconcileUtc = DateTimeOffset.UtcNow;

            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var now = DateTimeOffset.UtcNow;
                if (_appliedMountsVersion != tracker.MountsVersion || (now - lastReconcileUtc) > TimeSpan.FromMinutes(2))
                {
                    await ReconcileMountWatchersAsync(stoppingToken);
                    lastReconcileUtc = now;
                }

                // Run lightweight metadata-diff polls for polling-mode mounts (NFS/SMB)
                foreach (var pollState in _pollByMount.Values)
                {
                    if (now < pollState.NextPollUtc) continue;
                    pollState.NextPollUtc = now.AddSeconds(Math.Clamp(pollState.Mount.PollingIntervalSeconds, 10, 3600));
                    await PollMountForNewFilesAsync(pollState, stoppingToken);
                }

                // Drain stabilized newly landed files into immediate single-file/batch ingest
                if (!jobs.HasActiveJob(BackgroundJobKind.ScanAndAnalyze) && !jobs.HasActiveJob(BackgroundJobKind.RealtimeIngest))
                {
                    var stable = tracker.DrainStableFiles(now);
                    if (stable.Count > 0)
                    {
                        var paths = stable.Select(s => s.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        var sourceLabel = stable.Select(s => s.Source).Distinct().Count() == 1
                            ? stable[0].Source
                            : "实时监听";

                        logger.LogInformation("Detected {Count} newly stabilized file(s) via {Source}; starting realtime ingest", paths.Count, sourceLabel);
                        jobs.Enqueue(
                            BackgroundJobKind.RealtimeIngest,
                            paths.Count == 1
                                ? $"新入库即时处理: {Path.GetFileName(paths[0])}"
                                : $"新入库即时处理 ({paths.Count} 个文件)",
                            async (progress, ct) =>
                            {
                                var summary = await engine.ProcessIncomingFilePathsAsync(paths, sourceLabel, ct, progress.Report);
                                tracker.RecordRecentEvent(sourceLabel, summary);
                                return new BackgroundJobWorkResult(
                                    $"即时处理完成：处理 {summary.AnalyzedFiles} 个新文件，仲裁保存 {summary.CanonicalSegmentsSaved} 条时间轴，投射 {summary.ProjectedOperations} 次。",
                                    summary.Warnings);
                            });
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        finally
        {
            tracker.WatcherActive = false;
            DisposeAllWatchers();
        }
    }

    private async Task ReconcileMountWatchersAsync(CancellationToken ct)
    {
        var mounts = await dataStore.Settings.ListStorageMountsAsync(ct);
        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var statuses = new List<MountWatcherStatusDto>();

        foreach (var mount in mounts)
        {
            if (!mount.Enabled || !mount.WatchEnabled)
            {
                statuses.Add(new MountWatcherStatusDto(
                    mount.MountId, mount.Name, mount.Kind, false, "disabled",
                    mount.IngestQuietPeriodSeconds, mount.PollingIntervalSeconds, true,
                    mount.Enabled ? "已关闭自动监听" : "挂载已禁用"));
                continue;
            }

            var useFsw = mount.WatchMode == MountWatchMode.FileSystemWatcher ||
                         (mount.WatchMode == MountWatchMode.Auto && mount.Kind == StorageKind.Local);

            if (!Directory.Exists(mount.LocalMountPath))
            {
                statuses.Add(new MountWatcherStatusDto(
                    mount.MountId, mount.Name, mount.Kind, true,
                    useFsw ? "FileSystemWatcher" : "Polling",
                    mount.IngestQuietPeriodSeconds, mount.PollingIntervalSeconds, false,
                    $"目录不存在: {mount.LocalMountPath}"));
                continue;
            }

            activeIds.Add(mount.MountId);

            if (useFsw)
            {
                _pollByMount.Remove(mount.MountId);
                if (!_fswByMount.ContainsKey(mount.MountId))
                {
                    try
                    {
                        var fsw = CreateWatcherForMount(mount);
                        _fswByMount[mount.MountId] = fsw;
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "FileSystemWatcher failed for mount {Name}; falling back to lightweight polling", mount.Name);
                        EnsurePollingState(mount);
                        statuses.Add(new MountWatcherStatusDto(
                            mount.MountId, mount.Name, mount.Kind, true, "Polling (Fallback)",
                            mount.IngestQuietPeriodSeconds, mount.PollingIntervalSeconds, true,
                            "系统监听不可用，已自动回退轻量增量轮询"));
                        continue;
                    }
                }

                statuses.Add(new MountWatcherStatusDto(
                    mount.MountId, mount.Name, mount.Kind, true, "FileSystemWatcher",
                    mount.IngestQuietPeriodSeconds, mount.PollingIntervalSeconds, true,
                    $"实时监听中（静默稳定 {mount.IngestQuietPeriodSeconds}s）"));
            }
            else
            {
                if (_fswByMount.Remove(mount.MountId, out var oldFsw))
                {
                    oldFsw.Dispose();
                }

                EnsurePollingState(mount);
                statuses.Add(new MountWatcherStatusDto(
                    mount.MountId, mount.Name, mount.Kind, true, "Polling",
                    mount.IngestQuietPeriodSeconds, mount.PollingIntervalSeconds, true,
                    $"每 {mount.PollingIntervalSeconds}s 轻量增量检测（静默稳定 {mount.IngestQuietPeriodSeconds}s）"));
            }
        }

        // Remove watchers for deleted / disabled mounts
        foreach (var staleId in _fswByMount.Keys.Where(id => !activeIds.Contains(id)).ToList())
        {
            if (_fswByMount.Remove(staleId, out var old)) old.Dispose();
        }

        foreach (var staleId in _pollByMount.Keys.Where(id => !activeIds.Contains(id)).ToList())
        {
            _pollByMount.Remove(staleId);
        }

        tracker.SetMountStatuses(statuses);
        _appliedMountsVersion = tracker.MountsVersion;
    }

    private FileSystemWatcher CreateWatcherForMount(StorageMountConfig mount)
    {
        var fsw = new FileSystemWatcher(mount.LocalMountPath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
            InternalBufferSize = 64 * 1024
        };

        void OnPathEvent(string fullPath)
        {
            tracker.EnqueueCandidateFile(fullPath, mount.MountId, "FileSystemWatcher", mount.IngestQuietPeriodSeconds);
        }

        fsw.Created += (_, e) => OnPathEvent(e.FullPath);
        fsw.Changed += (_, e) => OnPathEvent(e.FullPath);
        fsw.Renamed += (_, e) => OnPathEvent(e.FullPath);
        fsw.Error += (_, e) => logger.LogWarning(e.GetException(), "FileSystemWatcher error on mount {Name}", mount.Name);
        fsw.EnableRaisingEvents = true;
        return fsw;
    }

    private void EnsurePollingState(StorageMountConfig mount)
    {
        if (_pollByMount.TryGetValue(mount.MountId, out var existing))
        {
            existing.Mount = mount;
            return;
        }

        _pollByMount[mount.MountId] = new PollingState
        {
            Mount = mount,
            NextPollUtc = DateTimeOffset.UtcNow.AddSeconds(5),
            BaselineInitialized = false
        };
    }

    private async Task PollMountForNewFilesAsync(PollingState state, CancellationToken ct)
    {
        if (!Directory.Exists(state.Mount.LocalMountPath))
        {
            return;
        }

        try
        {
            if (!state.BaselineInitialized)
            {
                // Seed baseline from DB catalog + existing disk files so startup never falsely triggers full re-ingest
                var catalogFiles = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
                foreach (var f in catalogFiles.Where(c => c.StorageMountId == state.Mount.MountId))
                {
                    state.KnownFiles[f.CanonicalPath] = (f.FileSizeBytes, f.LastWriteUtc.UtcTicks);
                }

                var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                foreach (var path in Directory.EnumerateFiles(state.Mount.LocalMountPath, "*.*", opts))
                {
                    if (TimeNotchEngine.IsIgnoredPath(path) || !TimeNotchEngine.IsSupportedMediaExtension(path)) continue;
                    var fi = new FileInfo(path);
                    if (!state.KnownFiles.ContainsKey(path))
                    {
                        // Files on disk that are NOT yet in DB catalog are genuinely new -> enqueue!
                        tracker.EnqueueCandidateFile(path, state.Mount.MountId, "增量轮询", state.Mount.IngestQuietPeriodSeconds);
                    }
                    state.KnownFiles[path] = (fi.Length, fi.LastWriteTimeUtc.Ticks);
                }

                state.BaselineInitialized = true;
                return;
            }

            var enumOpts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in Directory.EnumerateFiles(state.Mount.LocalMountPath, "*.*", enumOpts))
            {
                ct.ThrowIfCancellationRequested();
                if (TimeNotchEngine.IsIgnoredPath(path) || !TimeNotchEngine.IsSupportedMediaExtension(path)) continue;
                seen.Add(path);

                FileInfo fi;
                try { fi = new FileInfo(path); } catch { continue; }
                var sig = (fi.Length, fi.LastWriteTimeUtc.Ticks);
                if (!state.KnownFiles.TryGetValue(path, out var prev) || prev != sig)
                {
                    state.KnownFiles[path] = sig;
                    tracker.EnqueueCandidateFile(path, state.Mount.MountId, "增量轮询", state.Mount.IngestQuietPeriodSeconds);
                }
            }

            foreach (var gone in state.KnownFiles.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                state.KnownFiles.Remove(gone);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Lightweight incremental poll skipped for mount {Name}", state.Mount.Name);
        }
    }

    private void DisposeAllWatchers()
    {
        foreach (var fsw in _fswByMount.Values)
        {
            try { fsw.Dispose(); } catch { /* ignore */ }
        }
        _fswByMount.Clear();
    }
}

/// <summary>
/// Optional safety-net incremental sweep (strictly Incremental mode — skips all unchanged already-analyzed files).
/// Disabled by default (0 minutes); configurable via TIMENOTCH_INCREMENTAL_SWEEP_MINUTES or settings store.
/// </summary>
public sealed class IncrementalSweepSchedulerHostedService(
    IDataStoreProvider dataStore,
    TimeNotchEngine engine,
    BackgroundJobCoordinator jobs,
    RealtimeIngestTracker tracker,
    ILogger<IncrementalSweepSchedulerHostedService> logger) : BackgroundService
{
    public const string SettingKey = "scheduler.incrementalSweepMinutes";

    public static async Task<int> ResolveSweepMinutesAsync(IDataStoreProvider store, CancellationToken ct = default)
    {
        var dbVal = await store.Settings.GetKeyValueAsync(SettingKey, ct);
        if (!string.IsNullOrWhiteSpace(dbVal) && int.TryParse(dbVal.Trim(), out var parsedDb))
        {
            return parsedDb <= 0 ? 0 : Math.Clamp(parsedDb, 15, 10080);
        }

        var envVal = Environment.GetEnvironmentVariable("TIMENOTCH_INCREMENTAL_SWEEP_MINUTES");
        if (!string.IsNullOrWhiteSpace(envVal) && int.TryParse(envVal.Trim(), out var parsedEnv))
        {
            return parsedEnv <= 0 ? 0 : Math.Clamp(parsedEnv, 15, 10080);
        }

        return 0;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastSweepUtc = DateTimeOffset.UtcNow;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var intervalMin = await ResolveSweepMinutesAsync(dataStore, stoppingToken);
            tracker.IncrementalSweepMinutes = intervalMin;

            if (intervalMin <= 0)
            {
                tracker.NextSweepUtc = null;
                continue;
            }

            var next = lastSweepUtc.AddMinutes(intervalMin);
            tracker.NextSweepUtc = next;

            if (DateTimeOffset.UtcNow < next)
            {
                continue;
            }

            if (jobs.HasActiveJob(BackgroundJobKind.ScanAndAnalyze) || jobs.HasActiveJob(BackgroundJobKind.RealtimeIngest))
            {
                continue;
            }

            lastSweepUtc = DateTimeOffset.UtcNow;
            tracker.NextSweepUtc = lastSweepUtc.AddMinutes(intervalMin);
            logger.LogInformation("Triggering scheduled safety-net incremental sweep (every {Minutes} min)", intervalMin);

            jobs.Enqueue(
                BackgroundJobKind.ScanAndAnalyze,
                "定时增量兜底巡检",
                async (progress, ct) =>
                {
                    var summary = await engine.ScanAndAnalyzeScopedAsync(new ScanScopeRequest
                    {
                        Scope = ScanScopeKind.AllMounts,
                        Mode = ScanExecutionMode.Incremental
                    }, ct, progress.Report);
                    return new BackgroundJobWorkResult(
                        $"增量巡检完成：新分析 {summary.AnalyzedFiles} 个文件（跳过未变更 {summary.SkippedUnchangedFiles} 个），保存 {summary.CanonicalSegmentsSaved} 条时间轴，投射 {summary.ProjectedOperations} 次。",
                        summary.Warnings);
                });
        }
    }
}
