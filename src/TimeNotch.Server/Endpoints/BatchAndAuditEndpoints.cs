// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using TimeNotch.Contracts.Models;
using TimeNotch.Core.Orchestration;

namespace TimeNotch.Server.Endpoints;

public sealed record BatchNudgeDto
{
    public List<Guid> MediaFileIds { get; init; } = [];
    public SegmentKind Kind { get; init; } = SegmentKind.Intro;
    public double StartDeltaSeconds { get; init; }
    public double EndDeltaSeconds { get; init; }
    public bool OverwriteManual { get; init; } = false;
    public bool LockAsVerified { get; init; } = false;
    public bool ProjectAfter { get; init; } = true;
}

public sealed record BatchAdoptProviderDto
{
    public List<Guid> MediaFileIds { get; init; } = [];
    public SegmentKind Kind { get; init; } = SegmentKind.Intro;
    public string ProviderId { get; init; } = string.Empty;
    public bool OverwriteManual { get; init; } = false;
    public bool LockAsVerified { get; init; } = false;
    public bool ProjectAfter { get; init; } = true;
}

public static class BatchAndAuditEndpoints
{
    public static void MapBatchAndAuditEndpoints(
        this RouteGroupBuilder api,
        TimeNotchEngine engine)
    {
        api.MapPost("/files/batch/nudge", async (BatchNudgeDto dto, CancellationToken ct) =>
        {
            if (dto.MediaFileIds is null || dto.MediaFileIds.Count == 0)
            {
                return Results.BadRequest(new { error = "请至少选择一集文件。" });
            }

            var summary = await engine.BatchNudgeSegmentsAsync(
                dto.MediaFileIds,
                dto.Kind,
                dto.StartDeltaSeconds,
                dto.EndDeltaSeconds,
                dto.OverwriteManual,
                dto.LockAsVerified,
                dto.ProjectAfter,
                ct);
            return Results.Ok(summary);
        });

        api.MapPost("/files/batch/adopt-provider", async (BatchAdoptProviderDto dto, CancellationToken ct) =>
        {
            if (dto.MediaFileIds is null || dto.MediaFileIds.Count == 0)
            {
                return Results.BadRequest(new { error = "请至少选择一集文件。" });
            }

            if (string.IsNullOrWhiteSpace(dto.ProviderId))
            {
                return Results.BadRequest(new { error = "请指定要采纳的候选来源（providerId）。" });
            }

            var summary = await engine.BatchAdoptProviderAsync(
                dto.MediaFileIds,
                dto.Kind,
                dto.ProviderId,
                dto.OverwriteManual,
                dto.LockAsVerified,
                dto.ProjectAfter,
                ct);
            return Results.Ok(summary);
        });

        api.MapGet("/files/{id:guid}/audit-history", async (Guid id, CancellationToken ct) =>
        {
            var entries = await engine.GetFileAuditHistoryAsync(id, ct);
            return Results.Ok(entries);
        });
    }
}
