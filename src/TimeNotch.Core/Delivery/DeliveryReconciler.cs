// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using TimeNotch.Contracts.Models;

namespace TimeNotch.Core.Delivery;

public static class DeliveryReconciler
{
    public const string LastReportKeyPrefix = "reconcile.last.";
    public const double DefaultToleranceSeconds = 1.0;

    public static string MapActualKindToTargetSlot(string pluginId, SegmentKind kind)
    {
        if (pluginId.Equals("connector.jellyfin", StringComparison.OrdinalIgnoreCase))
        {
            return kind switch
            {
                SegmentKind.Intro => "intro",
                SegmentKind.Credits => "outro",
                SegmentKind.Recap => "recap",
                SegmentKind.Preview => "preview",
                SegmentKind.Commercial => "commercial",
                _ => kind.ToString().ToLowerInvariant()
            };
        }

        if (pluginId.Equals("connector.tofa", StringComparison.OrdinalIgnoreCase))
        {
            return kind switch
            {
                SegmentKind.Intro => "intro",
                SegmentKind.Credits => "outro",
                SegmentKind.Recap => "recap",
                SegmentKind.Preview => "preview",
                SegmentKind.Commercial => "commercial",
                _ => kind.ToString().ToLowerInvariant()
            };
        }

        if (pluginId.Equals("connector.silo", StringComparison.OrdinalIgnoreCase))
        {
            return kind switch
            {
                SegmentKind.Intro => "intro",
                SegmentKind.Credits => "credits",
                SegmentKind.Recap => "recap",
                SegmentKind.Preview => "preview",
                _ => kind.ToString().ToLowerInvariant()
            };
        }

        return kind.ToString().ToLowerInvariant();
    }

    public static (ReconcileItemStatus Status, IReadOnlyList<ReconcileSegmentDiff> Diffs) CompareTargetSegments(
        string pluginId,
        IReadOnlyList<ProjectedSegmentPayload> expected,
        IReadOnlyList<SegmentCandidate> actualFromTarget,
        double toleranceSeconds = DefaultToleranceSeconds)
    {
        var tol = Math.Clamp(toleranceSeconds, 0.05, 10.0);

        var expectedBySlot = expected
            .GroupBy(e => e.TargetKindName.ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.StartSeconds).First(), StringComparer.OrdinalIgnoreCase);

        var actualBySlot = actualFromTarget
            .GroupBy(a => MapActualKindToTargetSlot(pluginId, a.Kind))
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.StartSeconds).First(), StringComparer.OrdinalIgnoreCase);

        var allSlots = expectedBySlot.Keys
            .Union(actualBySlot.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var diffs = new List<ReconcileSegmentDiff>(allSlots.Count);
        var hasDrifted = false;
        var hasMissing = false;
        var hasExtra = false;

        foreach (var slot in allSlots)
        {
            var hasExp = expectedBySlot.TryGetValue(slot, out var exp);
            var hasAct = actualBySlot.TryGetValue(slot, out var act);

            if (hasExp && hasAct)
            {
                var startDelta = Math.Abs(exp!.StartSeconds - act!.StartSeconds);
                var endDelta = Math.Abs(exp.EndSeconds - act.EndSeconds);
                var maxDelta = Math.Max(startDelta, endDelta);
                var status = maxDelta <= tol ? ReconcileItemStatus.Synced : ReconcileItemStatus.Drifted;
                if (status == ReconcileItemStatus.Drifted)
                {
                    hasDrifted = true;
                }

                diffs.Add(new ReconcileSegmentDiff(
                    slot,
                    Math.Round(exp.StartSeconds, 3),
                    Math.Round(exp.EndSeconds, 3),
                    Math.Round(act.StartSeconds, 3),
                    Math.Round(act.EndSeconds, 3),
                    Math.Round(maxDelta, 3),
                    status));
            }
            else if (hasExp && !hasAct)
            {
                hasMissing = true;
                diffs.Add(new ReconcileSegmentDiff(
                    slot,
                    Math.Round(exp!.StartSeconds, 3),
                    Math.Round(exp.EndSeconds, 3),
                    null,
                    null,
                    null,
                    ReconcileItemStatus.Missing));
            }
            else if (!hasExp && hasAct)
            {
                hasExtra = true;
                diffs.Add(new ReconcileSegmentDiff(
                    slot,
                    null,
                    null,
                    Math.Round(act!.StartSeconds, 3),
                    Math.Round(act.EndSeconds, 3),
                    null,
                    ReconcileItemStatus.ExtraOnTarget));
            }
        }

        var overall = hasMissing
            ? ReconcileItemStatus.Missing
            : hasDrifted
                ? ReconcileItemStatus.Drifted
                : hasExtra
                    ? ReconcileItemStatus.ExtraOnTarget
                    : ReconcileItemStatus.Synced;

        return (overall, diffs);
    }
}
