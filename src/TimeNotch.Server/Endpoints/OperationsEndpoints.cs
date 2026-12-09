// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.Orchestration;

namespace TimeNotch.Server.Endpoints;

public static class OperationsEndpoints
{
    private static readonly DateTimeOffset ServerStartedAtUtc = DateTimeOffset.UtcNow;

    public static void MapOperationsEndpoints(
        this RouteGroupBuilder api,
        IDataStoreProvider dataStore,
        BackgroundJobCoordinator jobCoordinator,
        SqliteBackupService backupService,
        OptionalAuthService authService)
    {
        api.MapGet("/system/metrics", async (NetworkAccessGuard networkGuard, CancellationToken ct) =>
        {
            var series = await dataStore.MediaCatalog.ListSeriesAsync(ct);
            var files = await dataStore.MediaCatalog.ListMediaFilesAsync(null, null, ct);
            var segments = await dataStore.Segments.ListSegmentsAsync(ct: ct);
            var tombstones = await dataStore.Tombstones.ListTombstonesAsync(null, ct);
            var journals = await dataStore.Projections.ListJournalsAsync(null, null, ct);
            var jobs = jobCoordinator.ListJobs(100);
            var backups = backupService.ListBackups();

            var syncedJournals = journals.Count(j => j.Status == ProjectionStatus.Synced);
            var failedJournals = journals.Count(j => j.Status == ProjectionStatus.Failed);
            var skippedJournals = journals.Count(j => j.Status is ProjectionStatus.SkippedByPolicy or ProjectionStatus.Deleted);
            var attempted = syncedJournals + failedJournals;
            var successRate = attempted > 0 ? Math.Round((double)syncedJournals / attempted, 4) : 1.0;

            return Results.Ok(new
            {
                startedAtUtc = ServerStartedAtUtc,
                uptimeSeconds = Math.Round((DateTimeOffset.UtcNow - ServerStartedAtUtc).TotalSeconds, 1),
                dataStoreId = dataStore.PluginId,
                databaseSizeBytes = backupService.GetDatabaseSizeBytes(),
                backup = new
                {
                    supported = backupService.IsSupported,
                    intervalHours = backupService.IntervalHours,
                    retentionCount = backupService.RetentionCount,
                    backupCount = backups.Count,
                    lastBackupAtUtc = backups.FirstOrDefault()?.CreatedAtUtc
                },
                jobs = new
                {
                    activeCount = jobs.Count(j => j.Status == BackgroundJobStatus.Running),
                    queuedCount = jobs.Count(j => j.Status == BackgroundJobStatus.Queued),
                    succeededCount = jobs.Count(j => j.Status == BackgroundJobStatus.Succeeded),
                    failedCount = jobs.Count(j => j.Status == BackgroundJobStatus.Failed),
                    totalRecorded = jobs.Count
                },
                projections = new
                {
                    totalJournals = journals.Count,
                    syncedCount = syncedJournals,
                    failedCount = failedJournals,
                    skippedCount = skippedJournals,
                    successRate
                },
                catalog = new
                {
                    seriesCount = series.Count,
                    filesCount = files.Count,
                    segmentsCount = segments.Count,
                    verifiedSegmentsCount = segments.Count(s => s.Provenance.VerificationState == SegmentVerificationState.UserVerified),
                    conflictedSegmentsCount = segments.Count(s => s.Provenance.VerificationState == SegmentVerificationState.Conflicted),
                    tombstonesCount = tombstones.Count
                },
                security = new
                {
                    authRequired = authService.AuthRequired,
                    passwordLoginEnabled = authService.PasswordLoginEnabled,
                    apiKeyEnabled = authService.ApiKeyEnabled,
                    webhookSecretEnabled = authService.WebhookSecretEnabled,
                    mediaStreamExposedWithoutAuth = !authService.AuthRequired,
                    networkRestricted = !authService.AuthRequired && !networkGuard.AllowPublicUnauthenticated,
                    publicUnauthenticatedAllowed = !authService.AuthRequired && networkGuard.AllowPublicUnauthenticated
                }
            });
        });

        api.MapGet("/system/backups", () =>
        {
            return Results.Ok(new
            {
                supported = backupService.IsSupported,
                intervalHours = backupService.IntervalHours,
                retentionCount = backupService.RetentionCount,
                databaseSizeBytes = backupService.GetDatabaseSizeBytes(),
                backups = backupService.ListBackups()
            });
        });

        api.MapPost("/system/backups", async (CancellationToken ct) =>
        {
            try
            {
                var created = await backupService.CreateBackupAsync("manual", ct);
                return Results.Ok(created);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapGet("/system/backups/{fileName}/download", (string fileName) =>
        {
            if (!backupService.TryGetSafeBackupPath(fileName, out var fullPath))
            {
                return Results.NotFound(new { error = "备份文件不存在或文件名不合法。" });
            }

            return Results.File(fullPath, "application/x-sqlite3", fileDownloadName: Path.GetFileName(fullPath));
        });

        api.MapDelete("/system/backups/{fileName}", (string fileName) =>
        {
            return backupService.DeleteBackup(fileName)
                ? Results.Ok(new { deleted = true, fileName })
                : Results.NotFound(new { error = "备份文件不存在或文件名不合法。" });
        });
    }
}
