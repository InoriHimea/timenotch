// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using TimeNotch.Contracts.Models;
using TimeNotch.Core.Delivery;
using TimeNotch.Core.Orchestration;

namespace TimeNotch.Server.Endpoints;

public sealed record ReconcileRequestDto
{
    public Guid? SeriesId { get; init; }
    public bool AutoRepair { get; init; } = false;
    public double ToleranceSeconds { get; init; } = DeliveryReconciler.DefaultToleranceSeconds;
}

public static class ReconcileEndpoints
{
    public static void MapReconcileEndpoints(
        this RouteGroupBuilder api,
        TimeNotchEngine engine,
        BackgroundJobCoordinator jobCoordinator)
    {
        api.MapGet("/connectors/{id}/reconcile/latest", async (string id, CancellationToken ct) =>
        {
            var report = await engine.GetLastReconcileReportAsync(id, ct);
            return report is null ? Results.Ok(new { hasReport = false, report = (ConnectorReconcileReport?)null })
                                  : Results.Ok(new { hasReport = true, report });
        });

        api.MapPost("/connectors/{id}/reconcile", async (string id, ReconcileRequestDto? dto, CancellationToken ct) =>
        {
            try
            {
                var report = await engine.ReconcileConnectorAsync(
                    id,
                    seriesId: dto?.SeriesId,
                    autoRepair: dto?.AutoRepair ?? false,
                    toleranceSeconds: dto?.ToleranceSeconds ?? DeliveryReconciler.DefaultToleranceSeconds,
                    ct: ct);
                return Results.Ok(report);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapPost("/jobs/reconcile/{id}", (string id, ReconcileRequestDto? dto) =>
        {
            var autoRepair = dto?.AutoRepair ?? false;
            var tolerance = dto?.ToleranceSeconds ?? DeliveryReconciler.DefaultToleranceSeconds;
            var label = autoRepair ? $"对账并修复连接器 ({id})" : $"回读对账连接器 ({id})";

            var job = jobCoordinator.Enqueue(
                BackgroundJobKind.ReconcileConnector,
                label,
                async (progress, runCt) =>
                {
                    var report = await engine.ReconcileConnectorAsync(
                        id,
                        seriesId: dto?.SeriesId,
                        autoRepair: autoRepair,
                        toleranceSeconds: tolerance,
                        ct: runCt,
                        onProgress: progress.Report);

                    var msg = $"核验 {report.TotalChecked} 集：一致 {report.SyncedCount} / 漂移 {report.DriftedCount} / 缺失 {report.MissingCount} / 多余 {report.ExtraOnTargetCount} / 失败 {report.FailedCount}" +
                              (report.RepairedCount > 0 ? $"（已自动修复 {report.RepairedCount} 集）" : "");
                    return new BackgroundJobWorkResult(msg, []);
                });

            return Results.Accepted($"/api/v1/jobs/{job.JobId}", job);
        });

        api.MapPost("/projections/retry-failed", async (string? connectorId, CancellationToken ct) =>
        {
            var summary = await engine.RetryFailedProjectionsAsync(connectorId, ct);
            return Results.Ok(summary);
        });
    }
}
