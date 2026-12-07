// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;

namespace TimeNotch.Core.Delivery;

public static class DeliveryPolicyResolver
{
    public const string GlobalPolicySettingKey = "delivery.global_policy";

    private static readonly HashSet<SegmentKind> DefaultEnabledKinds =
    [
        SegmentKind.Intro,
        SegmentKind.Credits,
        SegmentKind.Recap,
        SegmentKind.Preview
    ];

    public static bool IsOverridingGlobal(ConnectorDeliveryPolicy? policy)
    {
        if (policy is null)
        {
            return false;
        }

        if (policy.OverrideGlobalPolicy.HasValue)
        {
            return policy.OverrideGlobalPolicy.Value;
        }

        // Legacy persisted connector (before v1.0.4): treat as overriding if the user previously
        // customized any shared delivery field away from defaults so upgrades never silently change behavior.
        if (Math.Abs(policy.StartOffsetSeconds) > 1e-6 ||
            Math.Abs(policy.EndOffsetSeconds) > 1e-6 ||
            Math.Abs(policy.OutroTailBufferSeconds - 5.0) > 1e-6 ||
            Math.Abs(policy.MinDurationSeconds - 3.0) > 1e-6 ||
            policy.FirstEpisodeIntroMode != FirstEpisodeIntroMode.Normal ||
            policy.OverwriteManualTargetEdits)
        {
            return true;
        }

        if (policy.PerKindStartOffset.Any(kv => Math.Abs(kv.Value) > 1e-6) ||
            policy.PerKindEndOffset.Any(kv => Math.Abs(kv.Value) > 1e-6))
        {
            return true;
        }

        var kinds = policy.EnabledKinds ?? DefaultEnabledKinds;
        if (kinds.Count != DefaultEnabledKinds.Count || !kinds.SetEquals(DefaultEnabledKinds))
        {
            return true;
        }

        return false;
    }

    public static ConnectorDeliveryPolicy ResolveEffectivePolicy(
        ConnectorDeliveryPolicy connectorPolicy,
        ConnectorDeliveryPolicy? globalPolicy)
    {
        if (globalPolicy is null || IsOverridingGlobal(connectorPolicy))
        {
            return connectorPolicy;
        }

        // Inherit all shared delivery settings from global policy while preserving connector-specific fields.
        return globalPolicy with
        {
            OverrideGlobalPolicy = false,
            SiloCreditsMode = connectorPolicy.SiloCreditsMode,
            EdlActionCode = connectorPolicy.EdlActionCode
        };
    }

    public static ConnectorInstanceConfig ApplyEffectivePolicy(
        ConnectorInstanceConfig connector,
        ConnectorDeliveryPolicy? globalPolicy)
    {
        var effective = ResolveEffectivePolicy(connector.Policy, globalPolicy);
        return ReferenceEquals(effective, connector.Policy)
            ? connector
            : connector with { Policy = effective };
    }
}

public sealed class DeliveryPolicyPipeline
{
    private readonly IReadOnlyList<IDeliveryPolicyRule> _rules;

    public DeliveryPolicyPipeline(IEnumerable<IDeliveryPolicyRule>? extraRules = null)
    {
        var builtIn = new IDeliveryPolicyRule[]
        {
            new EnabledKindsPolicyRule(),
            new FirstEpisodeIntroPolicyRule(),
            new TargetKindMappingAndSiloCreditsRule(),
            new OffsetAndOutroTailBufferRule()
        };

        _rules = [.. builtIn.Concat(extraRules ?? []).OrderBy(r => r.Order)];
    }

    public IReadOnlyList<ProjectedSegmentPayload> Transform(
        ConnectorInstanceConfig connector,
        MediaSeries? series,
        MediaFileItem file,
        IReadOnlyList<CanonicalSegment> canonicalSegments)
    {
        var ctx = new DeliveryTransformContext(connector, series, file, canonicalSegments);

        IReadOnlyList<ProjectedSegmentPayload> current = canonicalSegments
            .OrderBy(s => s.StartSeconds)
            .Select(s => new ProjectedSegmentPayload
            {
                SourceKind = s.Kind,
                TargetKindName = s.Kind.ToString().ToLowerInvariant(),
                StartSeconds = s.StartSeconds,
                EndSeconds = s.EndSeconds,
                EdlActionCode = connector.Policy.EdlActionCode,
                Provenance = s.Provenance
            })
            .ToList();

        foreach (var rule in _rules)
        {
            current = rule.Apply(ctx, current);
        }

        return current;
    }

    public static string ComputePayloadHash(IReadOnlyList<ProjectedSegmentPayload> payloads)
    {
        var normalized = payloads
            .OrderBy(p => p.TargetKindName, StringComparer.Ordinal)
            .ThenBy(p => p.StartSeconds)
            .Select(p => new
            {
                p.SourceKind,
                p.TargetKindName,
                Start = Math.Round(p.StartSeconds, 3),
                End = Math.Round(p.EndSeconds, 3),
                p.EdlActionCode
            });

        var json = JsonSerializer.Serialize(normalized);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexStringLower(hash)[..24];
    }
}

public sealed class EnabledKindsPolicyRule : IDeliveryPolicyRule
{
    public string RuleId => "policy.enabled_kinds";
    public int Order => 100;

    public IReadOnlyList<ProjectedSegmentPayload> Apply(
        DeliveryTransformContext context,
        IReadOnlyList<ProjectedSegmentPayload> current)
    {
        var enabled = context.Connector.Policy.EnabledKinds;
        return [.. current.Where(p => enabled.Contains(p.SourceKind))];
    }
}

public sealed class FirstEpisodeIntroPolicyRule : IDeliveryPolicyRule
{
    public string RuleId => "policy.first_episode_intro";
    public int Order => 200;

    public IReadOnlyList<ProjectedSegmentPayload> Apply(
        DeliveryTransformContext context,
        IReadOnlyList<ProjectedSegmentPayload> current)
    {
        if (context.File.EpisodeNumber != 1)
        {
            return current;
        }

        if (context.Connector.Policy.FirstEpisodeIntroMode == FirstEpisodeIntroMode.SuppressSkip)
        {
            return [.. current.Where(p => p.SourceKind != SegmentKind.Intro)];
        }

        if (context.Connector.Policy.FirstEpisodeIntroMode == FirstEpisodeIntroMode.MarkerOnly &&
            context.Connector.PluginId.Equals("connector.edl", StringComparison.OrdinalIgnoreCase))
        {
            // Force EDL scene marker (code 2) instead of auto-cut (0) or commercial auto-skip (3) on Episode 1
            return
            [
                .. current.Select(p => p.SourceKind == SegmentKind.Intro
                    ? p with { EdlActionCode = 2 }
                    : p)
            ];
        }

        return current;
    }
}

public sealed class TargetKindMappingAndSiloCreditsRule : IDeliveryPolicyRule
{
    public string RuleId => "policy.target_kind_and_silo_credits";
    public int Order => 300;

    public IReadOnlyList<ProjectedSegmentPayload> Apply(
        DeliveryTransformContext context,
        IReadOnlyList<ProjectedSegmentPayload> current)
    {
        var pluginId = context.Connector.PluginId;
        var policy = context.Connector.Policy;
        var hasRealRecap = current.Any(p => p.SourceKind == SegmentKind.Recap);
        var output = new List<ProjectedSegmentPayload>(current.Count);

        foreach (var item in current)
        {
            if (pluginId.Equals("connector.silo", StringComparison.OrdinalIgnoreCase))
            {
                if (item.SourceKind == SegmentKind.Commercial)
                {
                    // Silo MarkerUpdate supports intro/credits/recap/preview only
                    continue;
                }

                if (item.SourceKind == SegmentKind.Credits)
                {
                    if (policy.SiloCreditsMode == SiloCreditsDeliveryMode.Disabled)
                    {
                        continue;
                    }

                    if (policy.SiloCreditsMode == SiloCreditsDeliveryMode.RemapToRecapPureSkip)
                    {
                        // Remap anime ED to Silo 'recap' so skipping jumps cleanly to C-Part / duration-5s without Up Next overlay.
                        // If the episode also has an early Recap, RemapToRecapPureSkip prioritizes ED skip when no conflict or replaces recap slot.
                        if (hasRealRecap)
                        {
                            output.RemoveAll(existing => existing.TargetKindName == "recap");
                        }

                        output.Add(item with { TargetKindName = "recap" });
                        continue;
                    }
                }

                output.Add(item with
                {
                    TargetKindName = item.SourceKind switch
                    {
                        SegmentKind.Intro => "intro",
                        SegmentKind.Credits => "credits",
                        SegmentKind.Recap => "recap",
                        SegmentKind.Preview => "preview",
                        _ => "intro"
                    }
                });
                continue;
            }

            if (pluginId.Equals("connector.tofa", StringComparison.OrdinalIgnoreCase))
            {
                // Verified against Tofa frontend bundle: Credits must be named "outro"
                output.Add(item with
                {
                    TargetKindName = item.SourceKind switch
                    {
                        SegmentKind.Intro => "intro",
                        SegmentKind.Credits => "outro",
                        SegmentKind.Recap => "recap",
                        SegmentKind.Preview => "preview",
                        SegmentKind.Commercial => "commercial",
                        _ => "intro"
                    }
                });
                continue;
            }

            if (pluginId.Equals("connector.jellyfin", StringComparison.OrdinalIgnoreCase))
            {
                output.Add(item with
                {
                    TargetKindName = item.SourceKind switch
                    {
                        SegmentKind.Intro => "Intro",
                        SegmentKind.Credits => "Outro",
                        SegmentKind.Recap => "Recap",
                        SegmentKind.Preview => "Preview",
                        SegmentKind.Commercial => "Commercial",
                        _ => "Intro"
                    }
                });
                continue;
            }

            output.Add(item);
        }

        return output;
    }
}

public sealed class OffsetAndOutroTailBufferRule : IDeliveryPolicyRule
{
    public string RuleId => "policy.offset_and_tail_buffer";
    public int Order => 400;

    public IReadOnlyList<ProjectedSegmentPayload> Apply(
        DeliveryTransformContext context,
        IReadOnlyList<ProjectedSegmentPayload> current)
    {
        var policy = context.Connector.Policy;
        var fileDurationSec = context.File.DurationMs > 0
            ? context.File.DurationMs / 1000.0
            : (double?)null;

        var result = new List<ProjectedSegmentPayload>(current.Count);

        foreach (var item in current)
        {
            var startDelta = policy.StartOffsetSeconds +
                             (policy.PerKindStartOffset.TryGetValue(item.SourceKind, out var ks) ? ks : 0.0);
            var endDelta = policy.EndOffsetSeconds +
                           (policy.PerKindEndOffset.TryGetValue(item.SourceKind, out var ke) ? ke : 0.0);

            var start = Math.Max(0.0, item.StartSeconds + startDelta);
            var end = item.EndSeconds + endDelta;

            if (fileDurationSec is > 0)
            {
                end = Math.Min(end, fileDurationSec.Value);

                // Apply OutroTailBufferSeconds guardrail when Credits/Preview extends into the final tail buffer window
                if ((item.SourceKind == SegmentKind.Credits || item.SourceKind == SegmentKind.Preview) &&
                    policy.OutroTailBufferSeconds > 0 &&
                    fileDurationSec.Value > policy.OutroTailBufferSeconds + policy.MinDurationSeconds)
                {
                    var maxSafeEnd = fileDurationSec.Value - policy.OutroTailBufferSeconds;
                    if (end > maxSafeEnd && start < maxSafeEnd)
                    {
                        end = maxSafeEnd;
                    }
                }
            }

            if (end - start < Math.Max(0.5, policy.MinDurationSeconds))
            {
                continue;
            }

            result.Add(item with
            {
                StartSeconds = Math.Round(start, 3),
                EndSeconds = Math.Round(end, 3)
            });
        }

        return result;
    }
}
