// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;

namespace TimeNotch.Core.PluginHost;

public sealed class IsolatedPluginLoadContext(string pluginPath) : AssemblyLoadContext(isCollectible: true)
{
    private readonly AssemblyDependencyResolver _resolver = new(pluginPath);

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name is not null &&
            assemblyName.Name.StartsWith("TimeNotch.Contracts", StringComparison.OrdinalIgnoreCase))
        {
            return null; // Always bind against host's shared Contracts assembly
        }

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        return path is not null ? LoadFromAssemblyPath(path) : null;
    }
}

public sealed class TimeNotchPluginRegistry(ILogger<TimeNotchPluginRegistry> logger) : IPluginRegistrar
{
    private readonly List<PluginManifest> _manifests = [];
    private readonly List<IStorageBackend> _storageBackends = [];
    private readonly List<IDataStoreProvider> _dataStores = [];
    private readonly List<IMetadataProvider> _metadataProviders = [];
    private readonly List<ISegmentAnalyzer> _analyzers = [];
    private readonly List<ICommunitySegmentSource> _communitySources = [];
    private readonly List<ISeedImporter> _seedImporters = [];
    private readonly List<IRegistrySyncProvider> _registryProviders = [];
    private readonly List<ISegmentConnector> _connectors = [];
    private readonly List<IDeliveryPolicyRule> _policyRules = [];
    private readonly List<ITriggerSource> _triggers = [];
    private readonly List<INotificationChannel> _notifications = [];
    private readonly List<IsolatedPluginLoadContext> _loadContexts = [];

    public IReadOnlyList<PluginManifest> Manifests => _manifests;
    public IReadOnlyList<IStorageBackend> StorageBackends => _storageBackends;
    public IReadOnlyList<IDataStoreProvider> DataStoreProviders => _dataStores;
    public IReadOnlyList<IMetadataProvider> MetadataProviders => [.. _metadataProviders.OrderBy(p => p.Priority)];
    public IReadOnlyList<ISegmentAnalyzer> SegmentAnalyzers => [.. _analyzers.OrderBy(a => a.ExecutionOrder)];
    public IReadOnlyList<ICommunitySegmentSource> CommunitySources => [.. _communitySources.OrderBy(c => c.Priority)];
    public IReadOnlyList<ISeedImporter> SeedImporters => _seedImporters;
    public IReadOnlyList<IRegistrySyncProvider> RegistrySyncProviders => _registryProviders;
    public IReadOnlyList<ISegmentConnector> SegmentConnectors => _connectors;
    public IReadOnlyList<IDeliveryPolicyRule> DeliveryPolicyRules => [.. _policyRules.OrderBy(r => r.Order)];
    public IReadOnlyList<ITriggerSource> TriggerSources => _triggers;
    public IReadOnlyList<INotificationChannel> NotificationChannels => _notifications;

    public void LoadPlugin(ITimeNotchPlugin plugin)
    {
        if (_manifests.Any(m => string.Equals(m.Id, plugin.Manifest.Id, StringComparison.OrdinalIgnoreCase)))
        {
            logger.LogWarning("Skipping duplicate plugin registration for {PluginId}", plugin.Manifest.Id);
            return;
        }

        _manifests.Add(plugin.Manifest);
        plugin.Register(this);
        logger.LogInformation(
            "Registered plugin {PluginId} ({Name} v{Version}, Mode={Mode}, Axes={Axes})",
            plugin.Manifest.Id,
            plugin.Manifest.Name,
            plugin.Manifest.Version,
            plugin.Manifest.RuntimeMode,
            string.Join(",", plugin.Manifest.Axes));
    }

    /// <summary>
    /// Discovers external .NET plugin DLLs (*.Plugin.dll) and cross-language HTTP/JSON manifests (*.plugin.json).
    /// </summary>
    public int LoadExternalDirectory(string directoryPath, Func<HttpClient>? httpClientFactory = null)
    {
        if (!Directory.Exists(directoryPath))
        {
            return 0;
        }

        var loaded = 0;

        foreach (var dllPath in Directory.EnumerateFiles(directoryPath, "*.dll", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(dllPath).StartsWith("TimeNotch.Contracts", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                var alc = new IsolatedPluginLoadContext(dllPath);
                var assembly = alc.LoadFromAssemblyPath(Path.GetFullPath(dllPath));
                var pluginTypes = assembly
                    .GetExportedTypes()
                    .Where(t => !t.IsAbstract && typeof(ITimeNotchPlugin).IsAssignableFrom(t))
                    .ToList();

                if (pluginTypes.Count == 0)
                {
                    alc.Unload();
                    continue;
                }

                _loadContexts.Add(alc);
                foreach (var type in pluginTypes)
                {
                    if (Activator.CreateInstance(type) is ITimeNotchPlugin instance)
                    {
                        LoadPlugin(instance);
                        loaded++;
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed loading external .NET plugin assembly from {DllPath}", dllPath);
            }
        }

        foreach (var manifestFile in Directory.EnumerateFiles(directoryPath, "*.plugin.json", SearchOption.AllDirectories))
        {
            try
            {
                var json = File.ReadAllText(manifestFile);
                var manifest = JsonSerializer.Deserialize<PluginManifest>(json, PluginJsonOptions);

                if (manifest is not null && !string.IsNullOrWhiteSpace(manifest.EndpointUrl))
                {
                    if (RegisterHttpJsonPlugin(manifest, httpClientFactory ?? (() => new HttpClient())))
                    {
                        loaded++;
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed loading external HTTP/JSON plugin manifest {ManifestFile}", manifestFile);
            }
        }

        return loaded;
    }

    public static readonly JsonSerializerOptions PluginJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public bool RegisterHttpJsonPlugin(PluginManifest manifest, Func<HttpClient> httpClientFactory)
    {
        var normalized = manifest with { RuntimeMode = PluginRuntimeMode.HttpJsonRpc };
        if (_manifests.Any(m => string.Equals(m.Id, normalized.Id, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        _manifests.Add(normalized);
        if (normalized.Axes.Contains(PluginExtensionAxis.SegmentConnector))
        {
            RegisterSegmentConnector(new HttpJsonExternalConnector(normalized, httpClientFactory));
        }

        if (normalized.Axes.Contains(PluginExtensionAxis.NotificationChannel))
        {
            RegisterNotificationChannel(new HttpJsonExternalNotificationChannel(normalized, httpClientFactory));
        }

        logger.LogInformation("Registered HTTP/JSON external plugin {PluginId} -> {Endpoint}", normalized.Id, normalized.EndpointUrl);
        return true;
    }

    public bool UnregisterHttpJsonPlugin(string pluginId)
    {
        var existing = _manifests.FirstOrDefault(m =>
            string.Equals(m.Id, pluginId, StringComparison.OrdinalIgnoreCase) &&
            m.RuntimeMode == PluginRuntimeMode.HttpJsonRpc);
        if (existing is null)
        {
            return false;
        }

        _manifests.Remove(existing);
        _connectors.RemoveAll(c => string.Equals(c.PluginId, pluginId, StringComparison.OrdinalIgnoreCase));
        _notifications.RemoveAll(n => string.Equals(n.PluginId, pluginId, StringComparison.OrdinalIgnoreCase));
        logger.LogInformation("Unregistered HTTP/JSON external plugin {PluginId}", pluginId);
        return true;
    }

    public void RegisterStorageBackend(IStorageBackend backend) => _storageBackends.Add(backend);
    public void RegisterDataStoreProvider(IDataStoreProvider provider) => _dataStores.Add(provider);
    public void RegisterMetadataProvider(IMetadataProvider provider) => _metadataProviders.Add(provider);
    public void RegisterSegmentAnalyzer(ISegmentAnalyzer analyzer) => _analyzers.Add(analyzer);
    public void RegisterCommunitySource(ICommunitySegmentSource source) => _communitySources.Add(source);
    public void RegisterSeedImporter(ISeedImporter importer) => _seedImporters.Add(importer);
    public void RegisterRegistrySyncProvider(IRegistrySyncProvider provider) => _registryProviders.Add(provider);
    public void RegisterSegmentConnector(ISegmentConnector connector) => _connectors.Add(connector);
    public void RegisterDeliveryPolicyRule(IDeliveryPolicyRule rule) => _policyRules.Add(rule);
    public void RegisterTriggerSource(ITriggerSource trigger) => _triggers.Add(trigger);
    public void RegisterNotificationChannel(INotificationChannel channel) => _notifications.Add(channel);
}

internal sealed class HttpJsonExternalConnector(PluginManifest manifest, Func<HttpClient> httpClientFactory) : ISegmentConnector
{
    public string PluginId => manifest.Id;
    public string DisplayName => manifest.Name;

    public async Task<ConnectorHealthResult> TestConnectionAsync(ConnectorInstanceConfig config, CancellationToken ct = default)
    {
        using var client = httpClientFactory();
        var url = $"{manifest.EndpointUrl!.TrimEnd('/')}/health";
        var resp = await client.PostAsJsonAsync(url, new { config.ConnectorId, config.BaseUrl }, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<ConnectorHealthResult>(cancellationToken: ct)
               ?? new ConnectorHealthResult(true, manifest.Name, manifest.Version, "OK");
    }

    public async Task<TargetMediaBinding?> ResolveTargetMediaAsync(
        ConnectorInstanceConfig config,
        MediaSeries? series,
        MediaFileItem file,
        StorageMountConfig? mount,
        IPathRemapper pathRemapper,
        CancellationToken ct = default)
    {
        using var client = httpClientFactory();
        var mappedPath = mount is not null
            ? pathRemapper.MapHubToTarget(file.CanonicalPath, mount, config.ConnectorId)
            : file.CanonicalPath;
        var url = $"{manifest.EndpointUrl!.TrimEnd('/')}/resolve";
        var resp = await client.PostAsJsonAsync(url, new { config, series, file, mappedPath }, ct);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        return await resp.Content.ReadFromJsonAsync<TargetMediaBinding>(cancellationToken: ct);
    }

    public async Task<IReadOnlyList<SegmentCandidate>> PullExistingSegmentsAsync(
        ConnectorInstanceConfig config,
        MediaFileItem file,
        TargetMediaBinding binding,
        CancellationToken ct = default)
    {
        using var client = httpClientFactory();
        var url = $"{manifest.EndpointUrl!.TrimEnd('/')}/pull";
        var resp = await client.PostAsJsonAsync(url, new { config, file, binding }, ct);
        if (!resp.IsSuccessStatusCode)
        {
            return [];
        }

        return await resp.Content.ReadFromJsonAsync<List<SegmentCandidate>>(cancellationToken: ct) ?? [];
    }

    public async Task PushSegmentsAsync(
        ConnectorInstanceConfig config,
        MediaFileItem file,
        StorageMountConfig? mount,
        TargetMediaBinding binding,
        IReadOnlyList<ProjectedSegmentPayload> projectedSegments,
        CancellationToken ct = default)
    {
        using var client = httpClientFactory();
        var url = $"{manifest.EndpointUrl!.TrimEnd('/')}/push";
        var resp = await client.PostAsJsonAsync(url, new { config, file, binding, projectedSegments }, ct);
        resp.EnsureSuccessStatusCode();
    }
}

internal sealed class HttpJsonExternalNotificationChannel(PluginManifest manifest, Func<HttpClient> httpClientFactory) : INotificationChannel
{
    public string PluginId => manifest.Id;

    public async Task NotifyAsync(string title, string message, Dictionary<string, string>? metadata = null, CancellationToken ct = default)
    {
        using var client = httpClientFactory();
        var url = $"{manifest.EndpointUrl!.TrimEnd('/')}/notify";
        await client.PostAsJsonAsync(url, new { title, message, metadata }, ct);
    }
}
