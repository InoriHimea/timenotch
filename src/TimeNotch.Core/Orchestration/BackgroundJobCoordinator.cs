// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using TimeNotch.Contracts.Models;

namespace TimeNotch.Core.Orchestration;

public sealed record BackgroundJobWorkResult(
    string Message,
    IReadOnlyList<string>? Warnings = null);

public sealed class JobProgressReporter(Action<string, int, int> onUpdate)
{
    public void Report(string phase, int processed, int total) => onUpdate(phase, processed, total);
}

/// <summary>
/// Strictly FIFO single-worker queue for heavy media analysis, seed import, projection, and registry sync jobs.
/// Provides live phase progress, cooperative cancellation (both queued and running), and re-entrancy guards.
/// </summary>
public sealed class BackgroundJobCoordinator : IDisposable
{
    private const int MaxRetainedJobs = 50;
    private readonly ILogger<BackgroundJobCoordinator> _logger;
    private readonly ConcurrentDictionary<string, JobRecord> _jobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> _order = new();
    private readonly Channel<QueuedWork> _channel = Channel.CreateUnbounded<QueuedWork>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _consumerTask;
    private bool _disposed;

    private sealed record QueuedWork(
        JobRecord Record,
        Func<JobProgressReporter, CancellationToken, Task<BackgroundJobWorkResult>> Work);

    private sealed class JobRecord
    {
        public readonly object Sync = new();
        public required BackgroundJobSnapshot Snapshot;
        public required CancellationTokenSource Cts;
    }

    public BackgroundJobCoordinator(ILogger<BackgroundJobCoordinator> logger)
    {
        _logger = logger;
        _consumerTask = Task.Run(ConsumeLoopAsync);
    }

    public int ActiveCount => _jobs.Values.Count(j =>
    {
        lock (j.Sync)
        {
            return j.Snapshot.Status is BackgroundJobStatus.Queued or BackgroundJobStatus.Running;
        }
    });

    public bool HasActiveJob(BackgroundJobKind kind, string? label = null) =>
        _jobs.Values.Any(j =>
        {
            lock (j.Sync)
            {
                return j.Snapshot.Kind == kind &&
                       j.Snapshot.Status is BackgroundJobStatus.Queued or BackgroundJobStatus.Running &&
                       (label is null || string.Equals(j.Snapshot.Label, label, StringComparison.OrdinalIgnoreCase));
            }
        });

    public BackgroundJobSnapshot? GetActiveJob(BackgroundJobKind? kind = null) =>
        _jobs.Values
            .Select(ReadSnapshot)
            .Where(s => s.Status is BackgroundJobStatus.Running or BackgroundJobStatus.Queued &&
                        (!kind.HasValue || s.Kind == kind.Value))
            .OrderByDescending(s => s.Status == BackgroundJobStatus.Running)
            .ThenBy(s => s.CreatedAtUtc)
            .FirstOrDefault();

    public IReadOnlyList<BackgroundJobSnapshot> ListJobs(int limit = 30) =>
        [.. _jobs.Values
            .Select(ReadSnapshot)
            .OrderByDescending(s => s.CreatedAtUtc)
            .Take(Math.Clamp(limit, 1, MaxRetainedJobs))];

    public BackgroundJobSnapshot? GetJob(string jobId) =>
        _jobs.TryGetValue(jobId, out var rec) ? ReadSnapshot(rec) : null;

    public bool CancelJob(string jobId)
    {
        if (!_jobs.TryGetValue(jobId, out var rec))
        {
            return false;
        }

        lock (rec.Sync)
        {
            if (rec.Snapshot.Status == BackgroundJobStatus.Queued)
            {
                rec.Snapshot = rec.Snapshot with
                {
                    Status = BackgroundJobStatus.Cancelled,
                    Phase = "已取消",
                    FinishedAtUtc = DateTimeOffset.UtcNow,
                    Message = "任务在排队期间已被取消。"
                };
                try { rec.Cts.Cancel(); } catch (ObjectDisposedException) { /* ignore */ }
                return true;
            }

            if (rec.Snapshot.Status == BackgroundJobStatus.Running)
            {
                rec.Snapshot = rec.Snapshot with
                {
                    Phase = "正在取消…",
                    Message = "已请求取消任务"
                };
                try { rec.Cts.Cancel(); } catch (ObjectDisposedException) { /* ignore */ }
                return true;
            }

            return false;
        }
    }

    public BackgroundJobSnapshot Enqueue(
        BackgroundJobKind kind,
        string label,
        Func<JobProgressReporter, CancellationToken, Task<BackgroundJobWorkResult>> work)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var jobId = Guid.NewGuid().ToString("N")[..12];
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token);
        var initial = new BackgroundJobSnapshot
        {
            JobId = jobId,
            Kind = kind,
            Status = BackgroundJobStatus.Queued,
            Label = label,
            Phase = "等待队列调度",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        var record = new JobRecord { Snapshot = initial, Cts = cts };
        _jobs[jobId] = record;
        _order.Enqueue(jobId);
        TrimOldJobs();

        _channel.Writer.TryWrite(new QueuedWork(record, work));
        return initial;
    }

    private async Task ConsumeLoopAsync()
    {
        try
        {
            await foreach (var item in _channel.Reader.ReadAllAsync(_shutdownCts.Token))
            {
                await ExecuteJobAsync(item.Record, item.Work);
            }
        }
        catch (OperationCanceledException)
        {
            // Coordinator disposed
        }
    }

    private async Task ExecuteJobAsync(
        JobRecord record,
        Func<JobProgressReporter, CancellationToken, Task<BackgroundJobWorkResult>> work)
    {
        CancellationToken token;
        lock (record.Sync)
        {
            if (record.Snapshot.Status == BackgroundJobStatus.Cancelled || record.Cts.IsCancellationRequested)
            {
                record.Snapshot = record.Snapshot with
                {
                    Status = BackgroundJobStatus.Cancelled,
                    Phase = "已取消",
                    FinishedAtUtc = record.Snapshot.FinishedAtUtc ?? DateTimeOffset.UtcNow,
                    Message = record.Snapshot.Message ?? "任务已被取消。"
                };
                record.Cts.Dispose();
                return;
            }

            record.Snapshot = record.Snapshot with
            {
                Status = BackgroundJobStatus.Running,
                Phase = "准备执行",
                StartedAtUtc = DateTimeOffset.UtcNow
            };
            token = record.Cts.Token;
        }

        try
        {
            var reporter = new JobProgressReporter((phase, processed, total) =>
            {
                lock (record.Sync)
                {
                    if (record.Snapshot.Status == BackgroundJobStatus.Running)
                    {
                        record.Snapshot = record.Snapshot with
                        {
                            Phase = phase,
                            ProcessedItems = processed,
                            TotalItems = total
                        };
                    }
                }
            });

            var result = await work(reporter, token);

            lock (record.Sync)
            {
                record.Snapshot = record.Snapshot with
                {
                    Status = BackgroundJobStatus.Succeeded,
                    Phase = "已完成",
                    ProcessedItems = record.Snapshot.TotalItems > 0 ? record.Snapshot.TotalItems : record.Snapshot.ProcessedItems,
                    FinishedAtUtc = DateTimeOffset.UtcNow,
                    Message = result.Message,
                    Warnings = result.Warnings ?? []
                };
            }
        }
        catch (OperationCanceledException)
        {
            lock (record.Sync)
            {
                record.Snapshot = record.Snapshot with
                {
                    Status = BackgroundJobStatus.Cancelled,
                    Phase = "已取消",
                    FinishedAtUtc = DateTimeOffset.UtcNow,
                    Message = "任务已被用户或宿主取消。"
                };
            }
        }
        catch (Exception ex)
        {
            var snap = ReadSnapshot(record);
            _logger.LogWarning(ex, "Background job {JobId} ({Label}) failed", snap.JobId, snap.Label);
            lock (record.Sync)
            {
                record.Snapshot = record.Snapshot with
                {
                    Status = BackgroundJobStatus.Failed,
                    Phase = "执行失败",
                    FinishedAtUtc = DateTimeOffset.UtcNow,
                    Message = ex.Message
                };
            }
        }
        finally
        {
            lock (record.Sync)
            {
                record.Cts.Dispose();
            }
        }
    }

    private static BackgroundJobSnapshot ReadSnapshot(JobRecord record)
    {
        lock (record.Sync)
        {
            return record.Snapshot;
        }
    }

    private void TrimOldJobs()
    {
        var guard = _order.Count;
        while (_order.Count > MaxRetainedJobs && guard-- > 0 && _order.TryDequeue(out var oldestId))
        {
            if (_jobs.TryGetValue(oldestId, out var rec))
            {
                var status = ReadSnapshot(rec).Status;
                if (status is BackgroundJobStatus.Queued or BackgroundJobStatus.Running)
                {
                    _order.Enqueue(oldestId);
                    continue;
                }
            }

            _jobs.TryRemove(oldestId, out _);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _channel.Writer.TryComplete();
        _shutdownCts.Cancel();
        foreach (var rec in _jobs.Values)
        {
            lock (rec.Sync)
            {
                try { rec.Cts.Cancel(); } catch (ObjectDisposedException) { /* ignore */ }
            }
        }

        try { _consumerTask.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
        _shutdownCts.Dispose();
    }
}
