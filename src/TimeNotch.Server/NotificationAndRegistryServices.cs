// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.Orchestration;
using TimeNotch.Core.PluginHost;

namespace TimeNotch.Server;

public static class NotificationSettingsStore
{
    public const string Key = "notifications:channels";
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public static async Task<List<NotificationChannelConfig>> ListAsync(ISettingsStore settings, CancellationToken ct = default)
    {
        var raw = await settings.GetKeyValueAsync(Key, ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<NotificationChannelConfig>>(raw, JsonOpts) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static Task SaveAsync(ISettingsStore settings, List<NotificationChannelConfig> channels, CancellationToken ct = default) =>
        settings.SetKeyValueAsync(Key, JsonSerializer.Serialize(channels, JsonOpts), ct);
}

public sealed class BuiltInNotificationsPlugin(ConfiguredMultiChannelNotifier notifier) : ITimeNotchPlugin
{
    public PluginManifest Manifest { get; } = new()
    {
        Id = "notifications.builtin",
        Name = "Built-in Notification Channels (Gotify / Discord / Webhook)",
        Version = "1.0.0",
        Axes = [PluginExtensionAxis.NotificationChannel],
        Description = "Dispatches sanitized scan, conflict, projection error, and Git central registry push notifications to Gotify, Discord, and generic webhooks."
    };

    public void Register(IPluginRegistrar registrar)
    {
        registrar.RegisterNotificationChannel(notifier);
    }
}

public sealed class ConfiguredMultiChannelNotifier(
    IDataStoreProvider dataStore,
    ISecretProtector secretProtector,
    Func<HttpClient> httpClientFactory,
    ILogger<ConfiguredMultiChannelNotifier> logger) : INotificationChannel
{
    public string PluginId => "notification.builtin_multi";

    public async Task NotifyAsync(
        string title,
        string message,
        Dictionary<string, string>? metadata = null,
        CancellationToken ct = default)
    {
        var channels = await NotificationSettingsStore.ListAsync(dataStore.Settings, ct);
        if (channels.Count == 0)
        {
            return;
        }

        var eventType = metadata is not null && metadata.TryGetValue("event", out var ev) ? ev : "generic";

        foreach (var ch in channels.Where(c => c.Enabled && ShouldDeliver(c, eventType)))
        {
            try
            {
                await SendToChannelAsync(ch, title, message, metadata, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Notification delivery failed for channel {Name} ({Kind})", ch.Name, ch.Kind);
            }
        }
    }

    public async Task<(bool Sent, string Message)> SendTestAsync(
        NotificationChannelConfig channel,
        CancellationToken ct = default)
    {
        try
        {
            await SendToChannelAsync(
                channel,
                "TimeNotch 通知测试",
                $"来自 TimeNotch 的测试消息：通道「{channel.Name}」({channel.Kind}) 已连通。",
                new Dictionary<string, string> { ["event"] = "test" },
                ct);
            return (true, $"已成功向「{channel.Name}」发送测试通知。");
        }
        catch (Exception ex)
        {
            return (false, $"通知发送失败：{ex.Message}");
        }
    }

    public static bool ShouldDeliver(NotificationChannelConfig ch, string eventType) => eventType switch
    {
        "scan_complete" => ch.NotifyOnScanComplete,
        "scan_conflicts" => ch.NotifyOnScanComplete || ch.NotifyOnConflicts,
        "projection_error" => ch.NotifyOnProjectionError,
        "registry_push" => ch.NotifyOnRegistryPush,
        "test" => true,
        _ => true
    };

    public async Task SendToChannelAsync(
        NotificationChannelConfig channel,
        string title,
        string message,
        Dictionary<string, string>? metadata,
        CancellationToken ct)
    {
        using var client = httpClientFactory();
        client.Timeout = TimeSpan.FromSeconds(15);

        var token = string.IsNullOrWhiteSpace(channel.EncryptedToken)
            ? null
            : secretProtector.Unprotect(channel.EncryptedToken);

        var eventType = metadata is not null && metadata.TryGetValue("event", out var ev) ? ev : "generic";

        switch (channel.Kind)
        {
            case NotificationChannelKind.Gotify:
            {
                var baseUrl = channel.EndpointUrl.TrimEnd('/');
                var url = baseUrl.EndsWith("/message", StringComparison.OrdinalIgnoreCase)
                    ? baseUrl
                    : $"{baseUrl}/message";
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = JsonContent.Create(new
                    {
                        title,
                        message,
                        priority = eventType is "projection_error" or "scan_conflicts" ? 7 : 5
                    })
                };
                if (!string.IsNullOrWhiteSpace(token))
                {
                    req.Headers.TryAddWithoutValidation("X-Gotify-Key", token);
                }

                var resp = await client.SendAsync(req, ct);
                resp.EnsureSuccessStatusCode();
                break;
            }

            case NotificationChannelKind.Discord:
            {
                var color = eventType switch
                {
                    "projection_error" => 0xf43f5e,
                    "scan_conflicts" => 0xf59e0b,
                    "registry_push" => 0x10b981,
                    _ => 0x06b6d4
                };

                var resp = await client.PostAsJsonAsync(
                    channel.EndpointUrl,
                    new
                    {
                        username = "TimeNotch",
                        embeds = new[]
                        {
                            new
                            {
                                title,
                                description = message,
                                color,
                                timestamp = DateTimeOffset.UtcNow.ToString("O")
                            }
                        }
                    },
                    ct);
                resp.EnsureSuccessStatusCode();
                break;
            }

            default:
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, channel.EndpointUrl)
                {
                    Content = JsonContent.Create(new
                    {
                        source = "TimeNotch",
                        @event = eventType,
                        title,
                        message,
                        metadata,
                        timestampUtc = DateTimeOffset.UtcNow
                    })
                };
                if (!string.IsNullOrWhiteSpace(token))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                }

                var resp = await client.SendAsync(req, ct);
                resp.EnsureSuccessStatusCode();
                break;
            }
        }
    }
}

public sealed class RegistryBatchSyncHostedService(
    IDataStoreProvider dataStore,
    TimeNotchPluginRegistry pluginRegistry,
    TimeNotchEngine engine,
    BackgroundJobCoordinator jobs,
    ILogger<RegistryBatchSyncHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var initialResolved = RegistryConfigResolver.Resolve();
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(initialResolved.SyncIntervalMinutes));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var persisted = await dataStore.Settings.GetRegistryConfigAsync(stoppingToken);
                var resolved = RegistryConfigResolver.Resolve(persisted);
                var cfg = resolved.Config;
                if (!cfg.Enabled || !cfg.AutoPushBatch || !resolved.HasAccessToken || jobs.HasActiveJob(BackgroundJobKind.RegistryPush))
                {
                    continue;
                }

                jobs.Enqueue(
                    BackgroundJobKind.RegistryPush,
                    "定时批量推送 Git 中央库",
                    async (progress, ct) =>
                    {
                        progress.Report("构建脱敏中央库数据包", 0, 2);
                        var provider = pluginRegistry.RegistrySyncProviders.FirstOrDefault(
                            p => p.PluginId.Equals(cfg.ProviderPluginId, StringComparison.OrdinalIgnoreCase));
                        if (provider is null)
                        {
                            return new BackgroundJobWorkResult("未找到已注册的中央库提供者插件。");
                        }

                        var allSeries = await dataStore.MediaCatalog.ListSeriesAsync(ct);
                        var allFiles = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
                        var allSegments = await dataStore.Segments.ListSegmentsAsync(ct: ct);
                        progress.Report("推送至 Git Trees API", 1, 2);

                        var summary = await provider.PushSanitizedBatchAsync(cfg, allSeries, allFiles, allSegments, ct);
                        if (summary.Pushed && !string.IsNullOrWhiteSpace(summary.CommitSha))
                        {
                            await dataStore.Settings.SaveRegistryConfigAsync(
                                RegistryConfigResolver.ScrubForPersistence(cfg) with
                                {
                                    LastSyncedCommitSha = summary.CommitSha,
                                    LastSyncedAtUtc = DateTimeOffset.UtcNow
                                }, ct);

                            await engine.DispatchNotificationsAsync(
                                "registry_push",
                                "TimeNotch Git 中央库自动备份完成",
                                $"{summary.Message}（{summary.SeriesCount} 部剧集，{summary.UpdatedPaths.Count} 个脱敏文件）",
                                new Dictionary<string, string>
                                {
                                    ["commitSha"] = summary.CommitSha,
                                    ["seriesCount"] = summary.SeriesCount.ToString(),
                                    ["fileCount"] = summary.UpdatedPaths.Count.ToString()
                                },
                                ct);
                        }

                        progress.Report("中央库同步完成", 2, 2);
                        return new BackgroundJobWorkResult(summary.Message);
                    });
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Scheduled registry batch sync check failed");
            }
        }
    }
}
