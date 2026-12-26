// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.PluginHost;
using TimeNotch.Data.Postgres;
using TimeNotch.Data.Sqlite;
using TimeNotch.Server;
using Xunit;

namespace TimeNotch.Tests;

public sealed class PostgresPluginsAndServerFeaturesTests
{
    [Fact]
    public void PostgresDataStorePlugin_GeneratesCompleteIdempotentSchemaWithJsonbAndCustomSchema()
    {
        var provider = new PostgresDataStoreProvider(
            "Host=127.0.0.1;Port=5432;Database=timenotch;Username=tn;Password=secret",
            "timenotch");

        Assert.Equal("datastore.postgres", provider.PluginId);
        Assert.Equal("PostgreSQL (timenotch)", provider.DisplayName);

        var rawDdl = provider.GenerateSchemaSql();
        var idempotentDdl = provider.GenerateIdempotentSchemaSql();

        foreach (var table in new[]
        {
            "tn_series",
            "tn_media_files",
            "tn_canonical_segments",
            "tn_segment_candidates",
            "tn_tombstones",
            "tn_projection_journals",
            "tn_settings",
            "tn_audio_fingerprints"
        })
        {
            Assert.Contains(table, rawDdl, StringComparison.Ordinal);
            Assert.Contains($"CREATE TABLE IF NOT EXISTS timenotch.{table}", idempotentDdl, StringComparison.Ordinal);
        }

        Assert.Contains("jsonb", idempotentDdl, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CREATE UNIQUE INDEX IF NOT EXISTS", idempotentDdl, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("timenotch", idempotentDdl, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("bad; DROP TABLE tn_series;--")]
    [InlineData("123invalid")]
    [InlineData("bad-schema")]
    public void PostgresDataStoreProvider_RejectsInvalidSchemaIdentifier(string invalidSchema)
    {
        Assert.Throws<ArgumentException>(() =>
            new PostgresDataStoreProvider("Host=127.0.0.1;Database=tn;Username=u;Password=p", invalidSchema));
    }

    [Fact]
    public void DataStoreSelector_SelectsSqliteOrPostgresAndValidatesConfig()
    {
        var emptyConfig = new ConfigurationBuilder().Build();
        var tempDir = Path.Combine(Path.GetTempPath(), $"tn-sel-{Guid.NewGuid():N}");

        // Default -> SQLite
        var def = DataStoreSelector.CreatePlugin(tempDir, emptyConfig, _ => null);
        Assert.IsType<SqliteDataStorePlugin>(def);
        Assert.Equal("1.0.0", def.Manifest.Version);

        // Postgres with valid env vars -> PostgresDataStorePlugin
        var pg = DataStoreSelector.CreatePlugin(tempDir, emptyConfig, key => key switch
        {
            "TIMENOTCH_DATASTORE" => "postgres",
            "TIMENOTCH_POSTGRES_CONNECTION" => "Host=192.168.1.10;Port=5432;Database=timenotch;Username=tn;Password=pw",
            "TIMENOTCH_POSTGRES_SCHEMA" => "timenotch",
            _ => null
        });
        Assert.IsType<PostgresDataStorePlugin>(pg);
        Assert.Equal("1.0.0", pg.Manifest.Version);

        // Postgres without connection string -> throws
        Assert.Throws<InvalidOperationException>(() =>
            DataStoreSelector.CreatePlugin(tempDir, emptyConfig, key => key == "TIMENOTCH_DATASTORE" ? "postgres" : null));

        // Unsupported datastore -> throws
        Assert.Throws<InvalidOperationException>(() =>
            DataStoreSelector.CreatePlugin(tempDir, emptyConfig, key => key == "TIMENOTCH_DATASTORE" ? "mongodb" : null));
    }

    [Fact]
    public void HttpJsonPlugin_RegisterPersistLoadAndUnregisterLifecycle()
    {
        var tempPluginsDir = Path.Combine(Path.GetTempPath(), $"tn-extplug-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempPluginsDir);
        try
        {
            var manifest = new PluginManifest
            {
                Id = "connector.plex-bridge",
                Name = "Plex HTTP Bridge",
                Version = "1.0.0",
                Author = "Community",
                RuntimeMode = PluginRuntimeMode.HttpJsonRpc,
                Axes = [PluginExtensionAxis.SegmentConnector, PluginExtensionAxis.NotificationChannel],
                EndpointUrl = "http://127.0.0.1:9999",
                Description = "Bridge test"
            };

            var registry = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
            Assert.True(registry.RegisterHttpJsonPlugin(manifest, () => new HttpClient()));
            Assert.False(registry.RegisterHttpJsonPlugin(manifest, () => new HttpClient())); // duplicate rejected
            Assert.Contains(registry.SegmentConnectors, c => c.PluginId == "connector.plex-bridge");
            Assert.Contains(registry.NotificationChannels, n => n.PluginId == "connector.plex-bridge");

            // Unregister removes manifest and bridged implementations
            Assert.True(registry.UnregisterHttpJsonPlugin("connector.plex-bridge"));
            Assert.DoesNotContain(registry.Manifests, m => m.Id == "connector.plex-bridge");
            Assert.DoesNotContain(registry.SegmentConnectors, c => c.PluginId == "connector.plex-bridge");
            Assert.DoesNotContain(registry.NotificationChannels, n => n.PluginId == "connector.plex-bridge");

            // Persist to disk and reload in fresh registry
            var json = JsonSerializer.Serialize(manifest, TimeNotchPluginRegistry.PluginJsonOptions);
            File.WriteAllText(Path.Combine(tempPluginsDir, "connector.plex-bridge.plugin.json"), json);

            var reloaded = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
            var count = reloaded.LoadExternalDirectory(tempPluginsDir, () => new HttpClient());
            Assert.Equal(1, count);
            Assert.Contains(reloaded.SegmentConnectors, c => c.PluginId == "connector.plex-bridge");
            Assert.Contains(reloaded.NotificationChannels, n => n.PluginId == "connector.plex-bridge");
        }
        finally
        {
            Directory.Delete(tempPluginsDir, recursive: true);
        }
    }

    [Fact]
    public void ConfiguredMultiChannelNotifier_EventRoutingFiltersAccurately()
    {
        var ch = new NotificationChannelConfig
        {
            Name = "Alerts Only",
            Kind = NotificationChannelKind.Gotify,
            EndpointUrl = "https://gotify.example.com",
            NotifyOnScanComplete = false,
            NotifyOnConflicts = true,
            NotifyOnProjectionError = true,
            NotifyOnRegistryPush = false
        };

        Assert.False(ConfiguredMultiChannelNotifier.ShouldDeliver(ch, "scan_complete"));
        Assert.True(ConfiguredMultiChannelNotifier.ShouldDeliver(ch, "scan_conflicts"));
        Assert.True(ConfiguredMultiChannelNotifier.ShouldDeliver(ch, "projection_error"));
        Assert.False(ConfiguredMultiChannelNotifier.ShouldDeliver(ch, "registry_push"));
        Assert.True(ConfiguredMultiChannelNotifier.ShouldDeliver(ch, "test"));
    }

    [Fact]
    public void InboundWebhookTriggerSource_ParsesJellyfinSonarrAndRejectsInvalidJson()
    {
        var parser = new InboundWebhookTriggerSource();

        var jf = parser.ParseWebhookPayload(
            "jellyfin",
            """{"NotificationType":"ItemAdded","ItemPath":"/media/anime/Show/S01E01.mkv","Provider_tmdb":"12345"}""");
        Assert.NotNull(jf);
        Assert.Equal("jellyfin", jf!.SourceName);
        Assert.Equal("ItemAdded", jf.EventType);
        Assert.Equal("/media/anime/Show/S01E01.mkv", jf.HintPath);
        Assert.Equal("12345", jf.ProviderIds?.TmdbId);

        var sonarr = parser.ParseWebhookPayload(
            "sonarr",
            """{"eventType":"Download","episodeFile":{"path":"/media/anime/Show/S01E02.mkv"},"series":{"tvdbId":67890}}""");
        Assert.NotNull(sonarr);
        Assert.Equal("Download", sonarr!.EventType);
        Assert.Equal("/media/anime/Show/S01E02.mkv", sonarr.HintPath);
        Assert.Equal("67890", sonarr.ProviderIds?.TvdbId);

        Assert.Null(parser.ParseWebhookPayload("generic", "not-json"));
        Assert.Null(parser.ParseWebhookPayload("generic", ""));
    }

    [Fact]
    public void Chromaprint_SearchWindows_KeepIntroAndCreditsDisjointOnShortAndStandardEpisodes()
    {
        // Short 200s episode: Intro in [0, 100], Credits in [100, 200] (no overlap)
        var (shortIntroEnd, shortCredStart) = TimeNotch.Analyzers.BuiltIn.Analyzers.ChromaprintSeasonAnalyzer.ComputeSearchWindows(200);
        Assert.Equal(100, shortIntroEnd);
        Assert.Equal(100, shortCredStart);
        Assert.True(shortIntroEnd <= shortCredStart);

        // Standard 1440s (24m) anime episode: Intro in [0, 360], Credits in [990, 1440]
        var (stdIntroEnd, stdCredStart) = TimeNotch.Analyzers.BuiltIn.Analyzers.ChromaprintSeasonAnalyzer.ComputeSearchWindows(1440);
        Assert.Equal(360, stdIntroEnd);
        Assert.Equal(990, stdCredStart);
        Assert.True(stdIntroEnd < stdCredStart);
    }
}
