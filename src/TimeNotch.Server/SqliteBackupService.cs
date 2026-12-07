// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace TimeNotch.Server;

public sealed record BackupFileInfo(
    string FileName,
    long SizeBytes,
    DateTimeOffset CreatedAtUtc);

public sealed partial class SqliteBackupService
{
    private readonly string _dataDir;
    private readonly string _backupDir;
    private readonly string _dbFilePath;
    private readonly bool _isSqliteMode;
    private readonly ILogger<SqliteBackupService> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public int IntervalHours { get; }
    public int RetentionCount { get; }
    public bool IsSupported => _isSqliteMode && File.Exists(_dbFilePath);

    public SqliteBackupService(
        string dataDir,
        string dataStorePluginId,
        ILogger<SqliteBackupService> logger)
    {
        _dataDir = dataDir;
        _backupDir = Path.Combine(dataDir, "backups");
        _dbFilePath = Path.Combine(dataDir, "timenotch.db");
        _isSqliteMode = dataStorePluginId.Equals("datastore.sqlite", StringComparison.OrdinalIgnoreCase);
        _logger = logger;

        IntervalHours = int.TryParse(Environment.GetEnvironmentVariable("TIMENOTCH_BACKUP_INTERVAL_HOURS"), out var hrs)
            ? Math.Clamp(hrs, 0, 720)
            : 24;
        RetentionCount = int.TryParse(Environment.GetEnvironmentVariable("TIMENOTCH_BACKUP_RETENTION_COUNT"), out var keep)
            ? Math.Clamp(keep, 1, 100)
            : 7;

        Directory.CreateDirectory(_backupDir);
    }

    public long GetDatabaseSizeBytes()
    {
        if (!_isSqliteMode || !File.Exists(_dbFilePath))
        {
            return 0;
        }

        long total = new FileInfo(_dbFilePath).Length;
        var wal = _dbFilePath + "-wal";
        if (File.Exists(wal))
        {
            total += new FileInfo(wal).Length;
        }
        return total;
    }

    public IReadOnlyList<BackupFileInfo> ListBackups()
    {
        if (!Directory.Exists(_backupDir))
        {
            return [];
        }

        return Directory.EnumerateFiles(_backupDir, "timenotch-backup-*.db")
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.CreationTimeUtc)
            .Select(f => new BackupFileInfo(f.Name, f.Length, new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero)))
            .ToList();
    }

    public async Task<BackupFileInfo> CreateBackupAsync(string reason = "manual", CancellationToken ct = default)
    {
        if (!_isSqliteMode)
        {
            throw new InvalidOperationException("在线 SQLite 热备份仅适用于 SQLite 数据源（PostgreSQL 请使用 pg_dump）。");
        }

        if (!File.Exists(_dbFilePath))
        {
            throw new FileNotFoundException("SQLite 数据库文件尚未创建。", _dbFilePath);
        }

        await _lock.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(_backupDir);
            var safeTag = Regex.Replace(reason ?? "manual", @"[^a-zA-Z0-9\-]", "").ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(safeTag)) safeTag = "manual";
            if (safeTag.Length > 16) safeTag = safeTag[..16];

            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
            var fileName = $"timenotch-backup-{stamp}-{safeTag}.db";
            var targetPath = Path.Combine(_backupDir, fileName);

            var csb = new SqliteConnectionStringBuilder
            {
                DataSource = _dbFilePath,
                Mode = SqliteOpenMode.ReadWrite
            };

            await using (var conn = new SqliteConnection(csb.ToString()))
            {
                await conn.OpenAsync(ct);
                await using var cmd = conn.CreateCommand();
                var escapedPath = targetPath.Replace("'", "''");
                cmd.CommandText = $"VACUUM INTO '{escapedPath}';";
                await cmd.ExecuteNonQueryAsync(ct);
            }

            PruneOldBackups();

            var fi = new FileInfo(targetPath);
            _logger.LogInformation("Created SQLite hot backup {FileName} ({SizeBytes} bytes)", fi.Name, fi.Length);
            return new BackupFileInfo(fi.Name, fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero));
        }
        finally
        {
            _lock.Release();
        }
    }

    public bool TryGetSafeBackupPath(string fileName, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.Contains("..", StringComparison.Ordinal) ||
            fileName.Contains('/') ||
            fileName.Contains('\\') ||
            !BackupFileNameRegex().IsMatch(fileName))
        {
            return false;
        }

        var candidate = Path.GetFullPath(Path.Combine(_backupDir, fileName));
        var normalizedDir = Path.GetFullPath(_backupDir) + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(normalizedDir, StringComparison.Ordinal) || !File.Exists(candidate))
        {
            return false;
        }

        fullPath = candidate;
        return true;
    }

    public bool DeleteBackup(string fileName)
    {
        if (!TryGetSafeBackupPath(fileName, out var fullPath))
        {
            return false;
        }

        File.Delete(fullPath);
        return true;
    }

    private void PruneOldBackups()
    {
        var all = Directory.EnumerateFiles(_backupDir, "timenotch-backup-*.db")
            .Select(p => new FileInfo(p))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();

        foreach (var stale in all.Skip(RetentionCount))
        {
            try
            {
                stale.Delete();
                _logger.LogDebug("Pruned old SQLite backup {FileName}", stale.Name);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to prune old backup {FileName}", stale.Name);
            }
        }
    }

    [GeneratedRegex(@"^timenotch-backup-[0-9]{8}-[0-9]{6}(?:-[0-9]{3})?(?:-[a-z0-9\-]+)?\.db$", RegexOptions.Compiled)]
    private static partial Regex BackupFileNameRegex();
}

public sealed class SqliteBackupHostedService(
    SqliteBackupService backupService,
    ILogger<SqliteBackupHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!backupService.IsSupported || backupService.IntervalHours <= 0)
        {
            return;
        }

        try
        {
            await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var period = TimeSpan.FromHours(backupService.IntervalHours);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await backupService.CreateBackupAsync("scheduled", stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Scheduled SQLite hot backup failed.");
            }

            try
            {
                await Task.Delay(period, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
