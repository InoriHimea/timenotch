// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using TimeNotch.Contracts.Models;
using TimeNotch.Core.Arbitration;
using TimeNotch.Core.Benchmark;
using TimeNotch.Core.Orchestration;
using TimeNotch.Server.Models;

namespace TimeNotch.Server.Endpoints;

public static class SettingsAndBenchmarkEndpoints
{
    public static void MapSettingsAndBenchmarkEndpoints(
        this RouteGroupBuilder api,
        TimeNotchEngine engine,
        BackgroundJobCoordinator jobCoordinator)
    {
        // --- Global Delivery Policy & Target Connectors ---

        api.MapGet("/delivery-policy/global", async (CancellationToken ct) =>
        {
            var policy = await engine.GetGlobalDeliveryPolicyAsync(ct);
            return Results.Ok(policy);
        });

        api.MapPut("/delivery-policy/global", async (GlobalDeliveryPolicySaveDto dto, CancellationToken ct) =>
        {
            var saved = await engine.SaveGlobalDeliveryPolicyAsync(dto.Policy ?? new ConnectorDeliveryPolicy(), ct);
            BackgroundJobSnapshot? job = null;

            if (dto.ReprojectAll)
            {
                job = jobCoordinator.Enqueue(
                    BackgroundJobKind.ProjectAll,
                    "全局下发策略变更 · 全库重投射",
                    async (progress, runCt) =>
                    {
                        var summary = await engine.ProjectScopeAsync(force: true, ct: runCt, onProgress: progress.Report);
                        return new BackgroundJobWorkResult(
                            $"完成：处理 {summary.FilesProcessed} 集，成功投射 {summary.ProjectedOperations} 次" +
                            (summary.FailedOperations > 0 ? $"，失败 {summary.FailedOperations} 次。" : "。"),
                            []);
                    });
            }

            return Results.Ok(new { policy = saved, job });
        });

        // --- Global Analyzer Settings ---

        api.MapGet("/settings/analyzer", async (CancellationToken ct) =>
        {
            var settings = await engine.GetGlobalAnalyzerSettingsAsync(ct);
            return Results.Ok(settings);
        });

        api.MapPut("/settings/analyzer", async (GlobalAnalyzerSettings settings, CancellationToken ct) =>
        {
            var saved = await engine.SaveGlobalAnalyzerSettingsAsync(settings ?? new GlobalAnalyzerSettings(), ct);
            return Results.Ok(saved);
        });

        api.MapPost("/settings/analyzer/reset", async (CancellationToken ct) =>
        {
            var saved = await engine.SaveGlobalAnalyzerSettingsAsync(new GlobalAnalyzerSettings(), ct);
            return Results.Ok(saved);
        });

        // --- Accuracy Benchmark & Golden Dataset Evaluation ---

        api.MapGet("/benchmark/export", async (Guid? seriesId, bool? verifiedOnly, bool? includeCandidates, double? toleranceSeconds, CancellationToken ct) =>
        {
            var dataset = await engine.ExportBenchmarkDatasetAsync(
                seriesId: seriesId,
                verifiedOnly: verifiedOnly ?? true,
                includeCandidates: includeCandidates ?? true,
                toleranceSeconds: toleranceSeconds ?? AccuracyBenchmarkRunner.DefaultToleranceSeconds,
                ct: ct);
            return Results.Ok(dataset);
        });

        api.MapPost("/benchmark/evaluate", (BenchmarkDataset dataset) =>
        {
            if (dataset is null || dataset.Seasons is null)
            {
                return Results.BadRequest(new { error = "Invalid benchmark dataset payload." });
            }

            var report = AccuracyBenchmarkRunner.EvaluateArbitration(dataset);
            return Results.Ok(report);
        });

        api.MapGet("/settings/guardrail-profiles", () => Results.Ok(new
        {
            anime = SegmentGuardrailProfile.Anime,
            series = SegmentGuardrailProfile.Series,
            movie = SegmentGuardrailProfile.Movie
        }));

        // --- Review Queue Inbox (conflicts, low-confidence automated segments, uncovered files) ---

        api.MapGet("/segments/review-queue", async (
            double? lowConfidenceThreshold,
            int? limit,
            string? reason,
            CancellationToken ct) =>
        {
            var queue = await engine.GetReviewQueueAsync(
                lowConfidenceThreshold: lowConfidenceThreshold ?? 0.85,
                limit: limit ?? 100,
                reasonFilter: reason,
                ct: ct);
            return Results.Ok(queue);
        });
    }
}
