// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using TimeNotch.Data.Sqlite;
using TimeNotch.Server;
using Xunit;

namespace TimeNotch.Tests;

[Collection("ServerE2E")]
public sealed class OperationsBackupAndMetricsTests
{
    [Fact]
    public async Task SqliteBackupService_CreatesValidVacuumBackupPrunesAndBlocksTraversal()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tn-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var prevKeep = Environment.GetEnvironmentVariable("TIMENOTCH_BACKUP_RETENTION_COUNT");
        Environment.SetEnvironmentVariable("TIMENOTCH_BACKUP_RETENTION_COUNT", "2");

        try
        {
            var dbPath = Path.Combine(tempDir, "timenotch.db");
            var store = new SqliteDataStoreProvider($"Data Source={dbPath}");
            await store.InitializeAsync();
            await store.Settings.SetKeyValueAsync("test.key", "hello-backup");

            // Create a sensitive key file that must NEVER be downloadable via backup API
            await File.WriteAllTextAsync(Path.Combine(tempDir, ".master.key"), "SUPER-SECRET");

            var svc = new SqliteBackupService(tempDir, "datastore.sqlite", NullLogger<SqliteBackupService>.Instance);
            Assert.True(svc.IsSupported);
            Assert.True(svc.GetDatabaseSizeBytes() > 0);

            var b1 = await svc.CreateBackupAsync("test1");
            await Task.Delay(30);
            var b2 = await svc.CreateBackupAsync("test2");
            await Task.Delay(30);
            var b3 = await svc.CreateBackupAsync("test3");

            Assert.True(b3.SizeBytes > 0);

            // Retention=2 prunes oldest automatically
            var list = svc.ListBackups();
            Assert.Equal(2, list.Count);
            Assert.Contains(list, b => b.FileName == b3.FileName);
            Assert.DoesNotContain(list, b => b.FileName == b1.FileName);

            // Safe path check passes for valid backup, rejects traversal and .master.key
            Assert.True(svc.TryGetSafeBackupPath(b3.FileName, out var safePath));
            Assert.True(File.Exists(safePath));

            Assert.False(svc.TryGetSafeBackupPath("../.master.key", out _));
            Assert.False(svc.TryGetSafeBackupPath(".master.key", out _));
            Assert.False(svc.TryGetSafeBackupPath("timenotch.db", out _));
            Assert.False(svc.TryGetSafeBackupPath("..\\timenotch.db", out _));

            // Verify the hot-backed-up SQLite file is actually readable and intact!
            var restoredStore = new SqliteDataStoreProvider($"Data Source={safePath}");
            var restoredVal = await restoredStore.Settings.GetKeyValueAsync("test.key");
            Assert.Equal("hello-backup", restoredVal);

            Assert.True(svc.DeleteBackup(b2.FileName));
            Assert.Single(svc.ListBackups());
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIMENOTCH_BACKUP_RETENTION_COUNT", prevKeep);
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
            }
        }
    }

    [Fact]
    public async Task OperationsEndpoints_MetricsAndBackupHttpFlowWorkAndBlockMasterKey()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tn-ops-http-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var prevDir = Environment.GetEnvironmentVariable("TIMENOTCH_DATA_DIR");
        Environment.SetEnvironmentVariable("TIMENOTCH_DATA_DIR", tempDir);

        try
        {
            await using var factory = new WebApplicationFactory<Program>();
            using var client = factory.CreateClient();

            // 1. Metrics endpoint
            var metricsResp = await client.GetAsync("/api/v1/system/metrics");
            Assert.Equal(HttpStatusCode.OK, metricsResp.StatusCode);
            using var metricsDoc = JsonDocument.Parse(await metricsResp.Content.ReadAsStringAsync());
            Assert.Equal("datastore.sqlite", metricsDoc.RootElement.GetProperty("dataStoreId").GetString());
            Assert.True(metricsDoc.RootElement.GetProperty("databaseSizeBytes").GetInt64() > 0);
            Assert.True(metricsDoc.RootElement.GetProperty("security").GetProperty("mediaStreamExposedWithoutAuth").GetBoolean());

            // 2. Create hot backup over HTTP
            var createResp = await client.PostAsync("/api/v1/system/backups", null);
            Assert.Equal(HttpStatusCode.OK, createResp.StatusCode);
            var created = await createResp.Content.ReadFromJsonAsync<BackupFileInfo>();
            Assert.NotNull(created);
            Assert.StartsWith("timenotch-backup-", created!.FileName);

            // 3. Download backup returns valid SQLite header ("SQLite format 3\0")
            var dlResp = await client.GetAsync($"/api/v1/system/backups/{Uri.EscapeDataString(created.FileName)}/download");
            Assert.Equal(HttpStatusCode.OK, dlResp.StatusCode);
            var bytes = await dlResp.Content.ReadAsByteArrayAsync();
            Assert.True(bytes.Length > 100);
            Assert.Equal("SQLite format 3", System.Text.Encoding.ASCII.GetString(bytes, 0, 15));

            // 4. Attempting to download .master.key or traverse fails with 404
            var badResp = await client.GetAsync("/api/v1/system/backups/.master.key/download");
            Assert.Equal(HttpStatusCode.NotFound, badResp.StatusCode);

            // 5. Delete backup
            var delResp = await client.DeleteAsync($"/api/v1/system/backups/{Uri.EscapeDataString(created.FileName)}");
            Assert.Equal(HttpStatusCode.OK, delResp.StatusCode);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIMENOTCH_DATA_DIR", prevDir);
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
            }
        }
    }
}
