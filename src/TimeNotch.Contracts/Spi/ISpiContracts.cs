// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using TimeNotch.Contracts.Models;

namespace TimeNotch.Contracts.Spi;

// ============================================================================
// Dual-Mode Plugin Manifest & Entrypoint
// ============================================================================

public sealed record PluginManifest
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Version { get; init; }
    public string Author { get; init; } = "TimeNotch";
    public string License { get; init; } = "AGPL-3.0-or-later";
    public PluginRuntimeMode RuntimeMode { get; init; } = PluginRuntimeMode.BuiltInAssembly;
    public required IReadOnlyList<PluginExtensionAxis> Axes { get; init; }
    public string Description { get; init; } = "";
    public string? EndpointUrl { get; init; }
    public Dictionary<string, string> Capabilities { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public interface IPluginRegistrar
{
    void RegisterStorageBackend(IStorageBackend backend);
    void RegisterDataStoreProvider(IDataStoreProvider provider);
    void RegisterMetadataProvider(IMetadataProvider provider);
    void RegisterSegmentAnalyzer(ISegmentAnalyzer analyzer);
    void RegisterCommunitySource(ICommunitySegmentSource source);
    void RegisterSeedImporter(ISeedImporter importer);
    void RegisterRegistrySyncProvider(IRegistrySyncProvider provider);
    void RegisterSegmentConnector(ISegmentConnector connector);
    void RegisterDeliveryPolicyRule(IDeliveryPolicyRule rule);
    void RegisterTriggerSource(ITriggerSource trigger);
    void RegisterNotificationChannel(INotificationChannel channel);
}

public interface ITimeNotchPlugin
{
    PluginManifest Manifest { get; }
    void Register(IPluginRegistrar registrar);
}

// ============================================================================
// Axis 1: Storage Backend, Path Remapping, & Credential Protection
// ============================================================================

public sealed record StorageFileEntry(
    string FullPath,
    string RelativePath,
    long SizeBytes,
    DateTimeOffset LastWriteUtc);

public sealed record StorageHealthResult(
    bool Healthy,
    string Message,
    long? FreeBytes = null);

public interface IStorageBackend
{
    string PluginId { get; }
    StorageKind SupportedKind { get; }
    Task<StorageHealthResult> EnsureMountedAndHealthyAsync(StorageMountConfig mount, CancellationToken ct = default);
    Task<IReadOnlyList<StorageFileEntry>> EnumerateMediaFilesAsync(StorageMountConfig mount, CancellationToken ct = default);
    Task<Stream> OpenReadAsync(StorageMountConfig mount, string fullOrRelativePath, CancellationToken ct = default);
    Task WriteTextFileAtomicAsync(StorageMountConfig mount, string fullPath, string content, CancellationToken ct = default);
    Task DeleteFileIfExistsAsync(StorageMountConfig mount, string fullPath, CancellationToken ct = default);
}

public interface IPathRemapper
{
    string MapHubToTarget(string hubPath, StorageMountConfig mount, string targetConnectorId);
    string MapTargetToHub(string targetPath, IEnumerable<StorageMountConfig> mounts, string targetConnectorId);
}

public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string protectedPayload);
}

// ============================================================================
// Axis 2: Data Store Provider & Domain Repositories
// ============================================================================

public interface IDataStoreProvider
{
    string PluginId { get; }
    string DisplayName { get; }
    Task InitializeAsync(CancellationToken ct = default);
    IMediaCatalogStore MediaCatalog { get; }
    ISegmentStore Segments { get; }
    IProjectionStore Projections { get; }
    ITombstoneStore Tombstones { get; }
    ISettingsStore Settings { get; }
}

public interface IMediaCatalogStore
{
    Task<MediaSeries> UpsertSeriesAsync(MediaSeries series, CancellationToken ct = default);
    Task<IReadOnlyList<MediaSeries>> ListSeriesAsync(CancellationToken ct = default);
    Task<MediaSeries?> GetSeriesAsync(Guid seriesId, CancellationToken ct = default);
    Task<MediaFileItem> UpsertMediaFileAsync(MediaFileItem item, CancellationToken ct = default);
    Task<MediaFileItem?> GetMediaFileAsync(Guid mediaFileId, CancellationToken ct = default);
    Task<MediaFileItem?> FindMediaFileByPathAsync(string canonicalPath, CancellationToken ct = default);
    Task<IReadOnlyList<MediaFileItem>> ListMediaFilesAsync(Guid? seriesId = null, int? seasonNumber = null, CancellationToken ct = default);
}

public interface ISegmentStore
{
    Task<CanonicalSegment> UpsertCanonicalSegmentAsync(CanonicalSegment segment, CancellationToken ct = default);
    Task SaveCandidatesAsync(Guid mediaFileId, IEnumerable<SegmentCandidate> candidates, CancellationToken ct = default);
    Task<IReadOnlyList<CanonicalSegment>> GetSegmentsForFileAsync(Guid mediaFileId, CancellationToken ct = default);
    Task<IReadOnlyList<SegmentCandidate>> GetCandidatesForFileAsync(Guid mediaFileId, CancellationToken ct = default);
    Task<IReadOnlyList<CanonicalSegment>> ListSegmentsAsync(
        SegmentOriginKind? originFilter = null,
        SegmentKind? kindFilter = null,
        Guid? seriesId = null,
        CancellationToken ct = default);
    Task DeleteCanonicalSegmentAsync(Guid mediaFileId, SegmentKind kind, CancellationToken ct = default);

    Task<CachedAudioFingerprint?> GetAudioFingerprintAsync(
        Guid mediaFileId,
        string windowKey,
        long expectedFileSizeBytes,
        long expectedLastWriteUtcTicks,
        double expectedWindowStartSeconds,
        double expectedWindowDurationSeconds,
        CancellationToken ct = default) => Task.FromResult<CachedAudioFingerprint?>(null);

    Task UpsertAudioFingerprintAsync(
        CachedAudioFingerprint entry,
        CancellationToken ct = default) => Task.CompletedTask;
}

public interface IProjectionStore
{
    Task UpsertJournalAsync(ProjectionJournalEntry entry, CancellationToken ct = default);
    Task<IReadOnlyList<ProjectionJournalEntry>> ListJournalsAsync(string? connectorId = null, Guid? mediaFileId = null, CancellationToken ct = default);
}

public interface ITombstoneStore
{
    Task UpsertTombstoneAsync(SegmentTombstone tombstone, CancellationToken ct = default);
    Task RemoveTombstoneAsync(Guid mediaFileId, SegmentKind kind, CancellationToken ct = default);
    Task<bool> HasTombstoneAsync(Guid mediaFileId, SegmentKind kind, CancellationToken ct = default);
    Task<IReadOnlyList<SegmentTombstone>> ListTombstonesAsync(Guid? mediaFileId = null, CancellationToken ct = default);
}

public interface ISettingsStore
{
    Task<IReadOnlyList<StorageMountConfig>> ListStorageMountsAsync(CancellationToken ct = default);
    Task UpsertStorageMountAsync(StorageMountConfig mount, CancellationToken ct = default);
    Task DeleteStorageMountAsync(string mountId, CancellationToken ct = default);

    Task<IReadOnlyList<ConnectorInstanceConfig>> ListConnectorsAsync(CancellationToken ct = default);
    Task UpsertConnectorAsync(ConnectorInstanceConfig connector, CancellationToken ct = default);
    Task DeleteConnectorAsync(string connectorId, CancellationToken ct = default);

    Task<RegistrySyncConfig> GetRegistryConfigAsync(CancellationToken ct = default);
    Task SaveRegistryConfigAsync(RegistrySyncConfig config, CancellationToken ct = default);

    Task<string?> GetKeyValueAsync(string key, CancellationToken ct = default);
    Task SetKeyValueAsync(string key, string value, CancellationToken ct = default);
}

// ============================================================================
// Axis 3: Metadata Provider (Fallback Chain)
// ============================================================================

public interface IMetadataProvider
{
    string PluginId { get; }
    int Priority { get; }
    Task<MediaSeries?> ResolveSeriesMetadataAsync(string seriesDirectoryPath, string mountId, CancellationToken ct = default);
    Task<MediaFileItem?> ResolveMediaFileMetadataAsync(
        StorageFileEntry file,
        StorageMountConfig mount,
        MediaSeries? parentSeries,
        CancellationToken ct = default);
}

// ============================================================================
// Axis 4: Segment Analyzers, Community Sources, & Seed Importers
// ============================================================================

public sealed record AnalysisBatchContext(
    MediaSeries? Series,
    int? SeasonNumber,
    IReadOnlyList<MediaFileItem> Files,
    IReadOnlyDictionary<Guid, IReadOnlyList<CanonicalSegment>> ExistingSegmentsByFile,
    Dictionary<string, string> Options,
    IReadOnlySet<Guid>? TargetFileIds = null);

public interface ISegmentAnalyzer
{
    string PluginId { get; }
    int ExecutionOrder { get; }
    IReadOnlyList<SegmentKind> SupportedKinds { get; }
    Task<IReadOnlyList<SegmentCandidate>> AnalyzeBatchAsync(AnalysisBatchContext context, CancellationToken ct = default);
}

public interface ICommunitySegmentSource
{
    string PluginId { get; }
    int Priority { get; }
    Task<IReadOnlyList<SegmentCandidate>> QueryAsync(
        MediaSeries? series,
        MediaFileItem file,
        CancellationToken ct = default);
}

public interface ISeedImporter
{
    string PluginId { get; }
    Task<IReadOnlyList<SegmentCandidate>> ImportForFileAsync(
        MediaFileItem file,
        EdlImportOptions options,
        CancellationToken ct = default);
}

// ============================================================================
// Axis 5: Central Registry Sync Provider (Git / Static Pages)
// ============================================================================

public sealed record RegistryFilePackEntry(
    string RelativeGitPath,
    string JsonContent);

public sealed record RegistryPushSummary(
    bool Pushed,
    int SeriesCount,
    int SegmentCount,
    string? CommitSha,
    string Message,
    IReadOnlyList<string> UpdatedPaths);

public interface IRegistrySyncProvider
{
    string PluginId { get; }
    Task<IReadOnlyList<SegmentCandidate>> PullSeasonCandidatesAsync(
        RegistrySyncConfig config,
        MediaSeries series,
        IReadOnlyList<MediaFileItem> seasonFiles,
        CancellationToken ct = default);

    IReadOnlyList<RegistryFilePackEntry> BuildSanitizedPacks(
        RegistrySyncConfig config,
        IReadOnlyList<MediaSeries> allSeries,
        IReadOnlyList<MediaFileItem> allFiles,
        IReadOnlyList<CanonicalSegment> allSegments);

    Task<RegistryPushSummary> PushSanitizedBatchAsync(
        RegistrySyncConfig config,
        IReadOnlyList<MediaSeries> allSeries,
        IReadOnlyList<MediaFileItem> allFiles,
        IReadOnlyList<CanonicalSegment> allSegments,
        CancellationToken ct = default);
}

// ============================================================================
// Axis 6: Target Connectors & Delivery Policy Rules
// ============================================================================

public sealed record ConnectorHealthResult(
    bool Connected,
    string ServerName,
    string Version,
    string Message);

public sealed record TargetMediaBinding(
    string TargetItemId,
    string? TargetFileId,
    string MatchedBy);

public sealed record DeliveryTransformContext(
    ConnectorInstanceConfig Connector,
    MediaSeries? Series,
    MediaFileItem File,
    IReadOnlyList<CanonicalSegment> CanonicalSegments);

public interface IDeliveryPolicyRule
{
    string RuleId { get; }
    int Order { get; }
    IReadOnlyList<ProjectedSegmentPayload> Apply(
        DeliveryTransformContext context,
        IReadOnlyList<ProjectedSegmentPayload> current);
}

public interface ISegmentConnector
{
    string PluginId { get; }
    string DisplayName { get; }
    Task<ConnectorHealthResult> TestConnectionAsync(ConnectorInstanceConfig config, CancellationToken ct = default);
    Task<TargetMediaBinding?> ResolveTargetMediaAsync(
        ConnectorInstanceConfig config,
        MediaSeries? series,
        MediaFileItem file,
        StorageMountConfig? mount,
        IPathRemapper pathRemapper,
        CancellationToken ct = default);
    Task<IReadOnlyList<SegmentCandidate>> PullExistingSegmentsAsync(
        ConnectorInstanceConfig config,
        MediaFileItem file,
        TargetMediaBinding binding,
        CancellationToken ct = default);
    Task PushSegmentsAsync(
        ConnectorInstanceConfig config,
        MediaFileItem file,
        StorageMountConfig? mount,
        TargetMediaBinding binding,
        IReadOnlyList<ProjectedSegmentPayload> projectedSegments,
        CancellationToken ct = default);
}

// ============================================================================
// Axis 7: Inbound Triggers & Outbound Notifications
// ============================================================================

public sealed record InboundTriggerEvent(
    string SourceName,
    string EventType,
    string? HintPath,
    ExternalProviderIds? ProviderIds,
    DateTimeOffset ReceivedAtUtc);

public interface ITriggerSource
{
    string PluginId { get; }
    InboundTriggerEvent? ParseWebhookPayload(string sourceType, string rawJson);
}

public interface INotificationChannel
{
    string PluginId { get; }
    Task NotifyAsync(string title, string message, Dictionary<string, string>? metadata = null, CancellationToken ct = default);
}
