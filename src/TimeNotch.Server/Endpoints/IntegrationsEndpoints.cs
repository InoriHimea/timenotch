// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Text.Json;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.Orchestration;
using TimeNotch.Core.PluginHost;
using TimeNotch.Server.Models;

namespace TimeNotch.Server.Endpoints;

public static class IntegrationsEndpoints
{
    public static void MapIntegrationsEndpoints(
        this RouteGroupBuilder api,
        IDataStoreProvider dataStore,
        TimeNotchPluginRegistry pluginRegistry,
        TimeNotchEngine engine,
        ISecretProtector secretProtector,
        ConfiguredMultiChannelNotifier multiNotifier,
        OptionalAuthService authService,
        string extPluginsDir)
    {
        // --- Outbound Notification Channels (Gotify / Discord / Generic Webhook — F-008) ---

        api.MapGet("/notifications", async (CancellationToken ct) =>
        {
            var list = await NotificationSettingsStore.ListAsync(dataStore.Settings, ct);
            return Results.Ok(list.Select(c => c with
            {
                EncryptedToken = string.IsNullOrWhiteSpace(c.EncryptedToken) ? null : "***ENCRYPTED***"
            }));
        });

        api.MapPost("/notifications", async (NotificationChannelUpsertDto dto, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Name) || string.IsNullOrWhiteSpace(dto.EndpointUrl))
            {
                return Results.BadRequest(new { error = "通道名称与目标 URL 不能为空。" });
            }

            var list = await NotificationSettingsStore.ListAsync(dataStore.Settings, ct);
            var existing = list.FirstOrDefault(c => c.ChannelId == dto.ChannelId);

            var encryptedToken = dto.ClearToken
                ? null
                : !string.IsNullOrWhiteSpace(dto.PlainToken) && dto.PlainToken != "***ENCRYPTED***"
                    ? secretProtector.Protect(dto.PlainToken)
                    : existing?.EncryptedToken;

            var channel = new NotificationChannelConfig
            {
                ChannelId = string.IsNullOrWhiteSpace(dto.ChannelId) ? Guid.NewGuid().ToString("N")[..12] : dto.ChannelId,
                Name = dto.Name.Trim(),
                Kind = dto.Kind,
                EndpointUrl = dto.EndpointUrl.Trim(),
                EncryptedToken = encryptedToken,
                Enabled = dto.Enabled,
                NotifyOnScanComplete = dto.NotifyOnScanComplete,
                NotifyOnConflicts = dto.NotifyOnConflicts,
                NotifyOnProjectionError = dto.NotifyOnProjectionError,
                NotifyOnRegistryPush = dto.NotifyOnRegistryPush
            };

            list.RemoveAll(c => c.ChannelId == channel.ChannelId);
            list.Add(channel);
            await NotificationSettingsStore.SaveAsync(dataStore.Settings, list, ct);

            return Results.Ok(channel with { EncryptedToken = encryptedToken is null ? null : "***ENCRYPTED***" });
        });

        api.MapDelete("/notifications/{channelId}", async (string channelId, CancellationToken ct) =>
        {
            var list = await NotificationSettingsStore.ListAsync(dataStore.Settings, ct);
            list.RemoveAll(c => c.ChannelId == channelId);
            await NotificationSettingsStore.SaveAsync(dataStore.Settings, list, ct);
            return Results.Ok(new { deleted = true });
        });

        api.MapPost("/notifications/{channelId}/test", async (string channelId, CancellationToken ct) =>
        {
            var list = await NotificationSettingsStore.ListAsync(dataStore.Settings, ct);
            var ch = list.FirstOrDefault(c => c.ChannelId == channelId);
            if (ch is null)
            {
                return Results.NotFound(new { error = "通知通道不存在。" });
            }

            var (sent, message) = await multiNotifier.SendTestAsync(ch, ct);
            return Results.Ok(new { sent, message });
        });

        api.MapGet("/journals", async (
            string? connectorId,
            Guid? mediaFileId,
            ProjectionStatus? status,
            int? limit,
            CancellationToken ct) =>
        {
            var list = await dataStore.Projections.ListJournalsAsync(connectorId, mediaFileId, ct);
            IEnumerable<ProjectionJournalEntry> filtered = list;
            if (status.HasValue)
            {
                filtered = filtered.Where(j => j.Status == status.Value);
            }

            if (limit is > 0)
            {
                filtered = filtered.Take(Math.Clamp(limit.Value, 1, 1000));
            }

            return Results.Ok(filtered.ToList());
        });

        // --- Central Git + GitHub Pages Registry (Built-in Open-Source Default + Env Overrides) ---

        api.MapGet("/registry/config", async (CancellationToken ct) =>
        {
            var persisted = await dataStore.Settings.GetRegistryConfigAsync(ct);
            var resolved = RegistryConfigResolver.Resolve(persisted);
            var cfg = resolved.Config;
            return Results.Ok(new
            {
                cfg.ProviderPluginId,
                cfg.RepositoryOwner,
                cfg.RepositoryName,
                cfg.Branch,
                cfg.PagesBaseUrl,
                cfg.Enabled,
                cfg.AutoPullBeforeLocalAnalysis,
                cfg.AutoPushBatch,
                cfg.AllowedPushOrigins,
                cfg.MinConfidenceToPush,
                cfg.DurationToleranceMs,
                cfg.LastSyncedCommitSha,
                cfg.LastSyncedAtUtc,
                hasAccessToken = resolved.HasAccessToken,
                isOverriddenByEnv = resolved.IsOverriddenByEnv,
                activeEnvOverrides = resolved.ActiveEnvOverrides,
                syncIntervalMinutes = resolved.SyncIntervalMinutes,
                managedByEnvironment = true,
                defaultRepository = $"{RegistrySyncConfig.DefaultRepositoryOwner}/{RegistrySyncConfig.DefaultRepositoryName}",
                defaultPagesBaseUrl = RegistrySyncConfig.DefaultPagesBaseUrl
            });
        });

        api.MapPut("/registry/config", () => Results.Json(
            new
            {
                error = "Git 中央库已内置默认开源仓库（InoriHimea/timenotch-registry），无需在界面配置；如需替换或授权推送，请通过 TIMENOTCH_REGISTRY_* 环境变量修改。"
            },
            statusCode: StatusCodes.Status405MethodNotAllowed));

        api.MapPost("/registry/preview", async (bool? all, CancellationToken ct) =>
        {
            var cfg = RegistryConfigResolver.Resolve(await dataStore.Settings.GetRegistryConfigAsync(ct)).Config;
            var provider = pluginRegistry.RegistrySyncProviders.FirstOrDefault(
                p => p.PluginId.Equals(cfg.ProviderPluginId, StringComparison.OrdinalIgnoreCase));
            if (provider is null) return Results.BadRequest(new { error = "Registry provider plugin not found." });

            var allSeries = await dataStore.MediaCatalog.ListSeriesAsync(ct);
            var allFiles = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
            var allSegments = await dataStore.Segments.ListSegmentsAsync(ct: ct);
            var packs = provider.BuildSanitizedPacks(cfg, allSeries, allFiles, allSegments);
            return Results.Ok(new { packCount = packs.Count, packs = (all ?? false) ? packs : packs.Take(20).ToList() });
        });

        api.MapPost("/registry/push", async (CancellationToken ct) =>
        {
            var resolved = RegistryConfigResolver.Resolve(await dataStore.Settings.GetRegistryConfigAsync(ct));
            var cfg = resolved.Config;
            if (!cfg.Enabled)
            {
                return Results.BadRequest(new { error = "Git 中央库已被环境变量 TIMENOTCH_REGISTRY_ENABLED=false 禁用。" });
            }

            if (!resolved.HasAccessToken)
            {
                return Results.BadRequest(new
                {
                    error = "当前为只读拉取模式；如需推送备份，请通过环境变量 TIMENOTCH_REGISTRY_TOKEN 提供 GitHub 访问令牌。"
                });
            }

            var provider = pluginRegistry.RegistrySyncProviders.FirstOrDefault(
                p => p.PluginId.Equals(cfg.ProviderPluginId, StringComparison.OrdinalIgnoreCase));
            if (provider is null) return Results.BadRequest(new { error = "Registry provider plugin not found." });

            var allSeries = await dataStore.MediaCatalog.ListSeriesAsync(ct);
            var allFiles = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
            var allSegments = await dataStore.Segments.ListSegmentsAsync(ct: ct);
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
                    "TimeNotch Git 中央库备份完成",
                    $"{summary.Message}（{summary.SeriesCount} 部剧集，{summary.UpdatedPaths.Count} 个脱敏文件）",
                    new Dictionary<string, string>
                    {
                        ["commitSha"] = summary.CommitSha,
                        ["seriesCount"] = summary.SeriesCount.ToString()
                    },
                    ct);
            }

            return Results.Ok(summary);
        });

        // --- Plugins & Open Source Notices ---

        api.MapGet("/plugins", () => Results.Ok(new
        {
            manifests = pluginRegistry.Manifests,
            connectors = pluginRegistry.SegmentConnectors.Select(c => new { c.PluginId, c.DisplayName }),
            analyzers = pluginRegistry.SegmentAnalyzers.Select(a => new { a.PluginId, a.ExecutionOrder, a.SupportedKinds }),
            communitySources = pluginRegistry.CommunitySources.Select(s => new { s.PluginId, s.Priority }),
            metadataProviders = pluginRegistry.MetadataProviders.Select(m => new { m.PluginId, m.Priority }),
            storageBackends = pluginRegistry.StorageBackends.Select(b => new { b.PluginId, b.SupportedKind }),
            notificationChannels = pluginRegistry.NotificationChannels.Select(n => new { n.PluginId })
        }));

        api.MapPost("/plugins/http-register", async (PluginManifest manifest, IHttpClientFactory httpFactory, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(manifest.Id) || string.IsNullOrWhiteSpace(manifest.Name))
            {
                return Results.BadRequest(new { error = "插件 ID 与名称不能为空。" });
            }

            if (string.IsNullOrWhiteSpace(manifest.EndpointUrl) ||
                !Uri.TryCreate(manifest.EndpointUrl.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return Results.BadRequest(new { error = "EndpointUrl 必须是有效的 http:// 或 https:// 地址。" });
            }

            if (manifest.Axes is null || manifest.Axes.Count == 0)
            {
                return Results.BadRequest(new { error = "请至少选择一个扩展轴（SegmentConnector 或 NotificationChannel）。" });
            }

            var unsupportedAxes = manifest.Axes
                .Where(a => a is not (PluginExtensionAxis.SegmentConnector or PluginExtensionAxis.NotificationChannel))
                .ToList();
            if (unsupportedAxes.Count > 0)
            {
                return Results.BadRequest(new
                {
                    error = $"HTTP/JSON 跨语言插件目前仅支持 SegmentConnector 与 NotificationChannel 扩展轴，不支持：{string.Join(", ", unsupportedAxes)}。"
                });
            }

            var normalized = manifest with
            {
                Id = manifest.Id.Trim(),
                Name = manifest.Name.Trim(),
                Version = string.IsNullOrWhiteSpace(manifest.Version) ? "1.0.0" : manifest.Version.Trim(),
                EndpointUrl = manifest.EndpointUrl.Trim(),
                RuntimeMode = PluginRuntimeMode.HttpJsonRpc
            };

            if (!pluginRegistry.RegisterHttpJsonPlugin(normalized, () => httpFactory.CreateClient()))
            {
                return Results.Conflict(new { error = $"插件 ID「{normalized.Id}」已存在，请先注销或更换 ID。" });
            }

            var safeFileName = SanitizePluginFileName(normalized.Id);
            var manifestPath = Path.Combine(extPluginsDir, $"{safeFileName}.plugin.json");
            var json = JsonSerializer.Serialize(normalized, TimeNotchPluginRegistry.PluginJsonOptions);
            await File.WriteAllTextAsync(manifestPath, json, ct);

            return Results.Ok(normalized);
        });

        api.MapDelete("/plugins/http-register/{pluginId}", (string pluginId) =>
        {
            var removed = pluginRegistry.UnregisterHttpJsonPlugin(pluginId);
            if (!removed)
            {
                return Results.NotFound(new { error = $"未找到可注销的外部 HTTP/JSON 插件「{pluginId}」（内置插件不可注销）。" });
            }

            var safeFileName = SanitizePluginFileName(pluginId);
            var manifestPath = Path.Combine(extPluginsDir, $"{safeFileName}.plugin.json");
            if (File.Exists(manifestPath))
            {
                File.Delete(manifestPath);
            }

            return Results.Ok(new { unregistered = true, pluginId });
        });

        static string SanitizePluginFileName(string id)
        {
            var chars = id.Trim().Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_').ToArray();
            return new string(chars);
        }

        api.MapGet("/about/notices", () => Results.Ok(new
        {
            project = "TimeNotch",
            license = "GNU Affero General Public License v3.0 (AGPL-3.0-or-later)",
            gplSection13Notice = "Incorporates and decouples media analysis algorithms and community lookup logic from intro-skipper (GPL-3.0) under Section 13 of GNU GPLv3 / AGPLv3, preserving all upstream copyright notices.",
            upstreamProjects = new[]
            {
                new { name = "intro-skipper/intro-skipper", license = "GPL-3.0 (combined via Sec. 13)", url = "https://github.com/intro-skipper/intro-skipper", role = "Chromaprint audio fingerprint, keyframe credits/cards, blackframe, chapter & subtitle analyzer foundations" },
                new { name = "InoriHimea/intro-skipper", license = "GPL-3.0 (combined via Sec. 13)", url = "https://github.com/InoriHimea/intro-skipper", role = "CJK anime preview regexes, AniSkip + ARM multi-season MAL mapping, OutroTailBuffer & .edl enhancements" },
                new { name = "CrossWatch (cenodude/CrossWatch)", license = "MIT", url = "https://github.com/cenodude/CrossWatch", role = "Standalone multi-server star-topology hub & sync journal architectural inspiration" },
                new { name = "Jellyfin", license = "GPL-2.0 / GPL-3.0", url = "https://github.com/jellyfin/jellyfin", role = "HTTP REST /MediaSegments & /MediaSegmentsApi interoperability" },
                new { name = "Silo & Tofa", license = "HTTP API Interoperability", url = "", role = "HTTP REST /api/v2/markers & /api/v1/media/.../quickview/segments interoperability" },
                new { name = "tinyMediaManager & Kodi NFO", license = "Apache-2.0", url = "https://www.tinymediamanager.org/", role = "Standard tvshow.nfo & <episode>.nfo XML schema compatibility" },
                new { name = "FFmpeg & Chromaprint", license = "LGPL-2.1+ / GPL-2.0+ / MIT", url = "https://ffmpeg.org/", role = "External CLI media probing, audio fingerprinting & keyframe visual trait extraction" },
                new { name = "AniSkip / TheIntroDB / IntroDB / ARM", license = "Community APIs", url = "https://arm.haglund.dev/", role = "Optional third-party community timestamp lookup & cross-platform anime ID mapping" }
            }
        }));

        // --- Inbound Quiet-Period Webhooks ---

        api.MapGet("/webhooks/queue", () => Results.Ok(new
        {
            quietPeriodSeconds = engine.WebhookQueue.QuietPeriod.TotalSeconds,
            pendingCount = engine.WebhookQueue.PendingCount,
            items = engine.WebhookQueue.SnapshotPending()
        }));

        api.MapPost("/webhooks/{source}", async (string source, HttpRequest request, CancellationToken ct) =>
        {
            if (!authService.VerifyWebhookSecret(request))
            {
                return Results.Json(new { error = "Webhook Secret 校验失败（请检查 ?secret= 或 X-TimeNotch-Secret）。" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            using var reader = new StreamReader(request.Body);
            var body = await reader.ReadToEndAsync(ct);

            InboundTriggerEvent? parsed = null;
            foreach (var triggerPlugin in pluginRegistry.TriggerSources)
            {
                parsed = triggerPlugin.ParseWebhookPayload(source, body);
                if (parsed is not null) break;
            }

            parsed ??= new InboundTriggerEvent(source, "GenericPing", null, null, DateTimeOffset.UtcNow);
            var queued = engine.WebhookQueue.Enqueue(parsed);
            return Results.Accepted(value: new
            {
                queued = true,
                queued.Key,
                queued.ReadyAtUtc,
                quietPeriodSeconds = engine.WebhookQueue.QuietPeriod.TotalSeconds
            });
        });

    }
}
