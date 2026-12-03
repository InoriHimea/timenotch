// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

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

public sealed class QuietPeriodSchedulerHostedService(
    TimeNotchEngine engine,
    BackgroundJobCoordinator jobs,
    ILogger<QuietPeriodSchedulerHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (jobs.HasActiveJob(BackgroundJobKind.ScanAndAnalyze))
            {
                // Preserve matured webhook events in queue until the active scan completes
                continue;
            }

            var ready = engine.WebhookQueue.DrainReady();
            if (ready.Count == 0)
            {
                continue;
            }

            logger.LogInformation("Draining {Count} matured quiet-period webhook events into background scan queue", ready.Count);
            jobs.Enqueue(
                BackgroundJobKind.ScanAndAnalyze,
                $"Webhook 静默期触发扫描 ({ready.Count} 事件)",
                async (progress, ct) =>
                {
                    var summary = await engine.ScanAndAnalyzeMountAsync(ct: ct, onProgress: progress.Report);
                    return new BackgroundJobWorkResult(
                        $"扫描完成：巡检 {summary.ScannedFiles} 个文件，仲裁保存 {summary.CanonicalSegmentsSaved} 条时间轴，投射 {summary.ProjectedOperations} 次。",
                        summary.Warnings);
                });
        }
    }
}
