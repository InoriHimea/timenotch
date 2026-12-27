// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

namespace TimeNotch.Contracts.Models;

public sealed record PathPrefixMapping
{
    public string TargetKey { get; init; } = "*";
    public required string HubPrefix { get; init; }
    public required string TargetPrefix { get; init; }
}

public enum MountWatchMode
{
    Auto,
    FileSystemWatcher,
    Polling
}

public enum ScanScopeKind
{
    AllMounts,
    Mount,
    Series,
    Season,
    File,
    PathPrefix
}

public enum ScanExecutionMode
{
    Incremental,
    RebuildAuto,
    RebuildAll
}

public sealed record StorageMountConfig
{
    public string MountId { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public required string Name { get; init; }
    public StorageKind Kind { get; init; } = StorageKind.Local;
    public string? SourceUriOrUnc { get; init; }
    public required string LocalMountPath { get; init; }
    public string? EncryptedCredentials { get; init; }
    public bool ReadOnly { get; init; }
    public bool Enabled { get; init; } = true;
    public List<PathPrefixMapping> PathMappings { get; init; } = [];
    public bool WatchEnabled { get; init; } = true;
    public MountWatchMode WatchMode { get; init; } = MountWatchMode.Auto;
    public int PollingIntervalSeconds { get; init; } = 60;
    public int IngestQuietPeriodSeconds { get; init; } = 15;
}

public sealed record ScanScopeRequest
{
    public ScanScopeKind Scope { get; init; } = ScanScopeKind.AllMounts;
    public ScanExecutionMode Mode { get; init; } = ScanExecutionMode.Incremental;
    public string? MountId { get; init; }
    public Guid? SeriesId { get; init; }
    public int? SeasonNumber { get; init; }
    public Guid? MediaFileId { get; init; }
    public string? PathPrefix { get; init; }
    public bool ImportEdlSeeds { get; init; } = true;
    public bool QueryCommunity { get; init; } = true;
    public bool ProjectAfterScan { get; init; } = true;
    public bool PreserveManualSegments { get; init; } = true;
    public EdlImportOptions? EdlOptions { get; init; }
}

public sealed record ConnectorDeliveryPolicy
{
    /// <summary>
    /// When false, shared delivery fields (EnabledKinds, offsets, OutroTailBufferSeconds, MinDurationSeconds,
    /// FirstEpisodeIntroMode, OverwriteManualTargetEdits) inherit from the global delivery policy while keeping
    /// connector-specific fields (SiloCreditsMode, EdlActionCode). When true, this connector overrides them.
    /// Null preserves backward compatibility for legacy persisted configs (auto-detected from non-default values).
    /// </summary>
    public bool? OverrideGlobalPolicy { get; init; }

    public HashSet<SegmentKind> EnabledKinds { get; init; } =
    [
        SegmentKind.Intro,
        SegmentKind.Credits,
        SegmentKind.Recap,
        SegmentKind.Preview
    ];

    public double StartOffsetSeconds { get; init; } = 0.0;
    public double EndOffsetSeconds { get; init; } = 0.0;
    public Dictionary<SegmentKind, double> PerKindStartOffset { get; init; } = [];
    public Dictionary<SegmentKind, double> PerKindEndOffset { get; init; } = [];
    public double MinDurationSeconds { get; init; } = 3.0;
    public double OutroTailBufferSeconds { get; init; } = 5.0;
    public FirstEpisodeIntroMode FirstEpisodeIntroMode { get; init; } = FirstEpisodeIntroMode.Normal;
    public SiloCreditsDeliveryMode SiloCreditsMode { get; init; } = SiloCreditsDeliveryMode.NativeCredits;
    public int EdlActionCode { get; init; } = 2;
    public bool OverwriteManualTargetEdits { get; init; } = false;
}

public sealed record ConnectorInstanceConfig
{
    public string ConnectorId { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public required string PluginId { get; init; }
    public required string Name { get; init; }
    public string? BaseUrl { get; init; }
    public string? EncryptedAuthSecret { get; init; }
    public string? ProfileId { get; init; }
    public bool Enabled { get; init; } = true;
    public bool AutoProjectOnChange { get; init; } = true;
    public ConnectorDeliveryPolicy Policy { get; init; } = new();
    public Dictionary<string, string> ExtraSettings { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record ProjectedSegmentPayload
{
    public required SegmentKind SourceKind { get; init; }
    public required string TargetKindName { get; init; }
    public required double StartSeconds { get; init; }
    public required double EndSeconds { get; init; }
    public int? EdlActionCode { get; init; }
    public required SegmentProvenance Provenance { get; init; }
}

public sealed record ProjectionJournalEntry
{
    public Guid JournalId { get; init; } = Guid.NewGuid();
    public required string ConnectorId { get; init; }
    public required Guid MediaFileId { get; init; }
    public string? TargetItemId { get; init; }
    public string? TargetFileId { get; init; }
    public required SegmentKind Kind { get; init; }
    public required string ProjectedKind { get; init; }
    public double ProjectedStartSeconds { get; init; }
    public double ProjectedEndSeconds { get; init; }
    public required string PayloadHash { get; init; }
    public ProjectionStatus Status { get; init; } = ProjectionStatus.Pending;
    public string? LastError { get; init; }
    public int AttemptCount { get; init; }
    public DateTimeOffset ProjectedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record RegistrySyncConfig
{
    public const string DefaultRepositoryOwner = "InoriHimea";
    public const string DefaultRepositoryName = "timenotch-registry";
    public const string DefaultBranch = "main";
    public const string DefaultPagesBaseUrl = "https://inorihimea.github.io/timenotch-registry";

    public string ProviderPluginId { get; init; } = "registry.github";
    public string RepositoryOwner { get; init; } = DefaultRepositoryOwner;
    public string RepositoryName { get; init; } = DefaultRepositoryName;
    public string Branch { get; init; } = DefaultBranch;
    public string? PagesBaseUrl { get; init; } = DefaultPagesBaseUrl;
    public string? EncryptedAccessToken { get; init; }
    public bool Enabled { get; init; } = true;
    public bool AutoPullBeforeLocalAnalysis { get; init; } = true;
    public bool AutoPushBatch { get; init; } = false;
    public HashSet<SegmentOriginKind> AllowedPushOrigins { get; init; } =
    [
        SegmentOriginKind.ManualUser,
        SegmentOriginKind.LocalAnalysis,
        SegmentOriginKind.ExternalSeed
    ];
    public double MinConfidenceToPush { get; init; } = 0.75;
    public long DurationToleranceMs { get; init; } = DurationVariantMatcher.DefaultToleranceMs;
    public string? LastSyncedCommitSha { get; init; }
    public DateTimeOffset? LastSyncedAtUtc { get; init; }
}

public sealed record EdlImportOptions
{
    public bool InverseOffsetEnabled { get; init; } = true;
    public double HistoricalStartOffsetSeconds { get; init; } = 0.0;
    public double HistoricalEndOffsetSeconds { get; init; } = 0.0;
    public bool RestoreTailBufferTruncation { get; init; } = true;
    public double HistoricalTailBufferSeconds { get; init; } = 5.0;
    public double TailRestoreToleranceSeconds { get; init; } = 0.6;
}

public enum HardwareTranscodeMode
{
    Auto,
    Software,
    Vaapi,
    Qsv,
    Nvenc
}

public enum DoubleCreditsSkipStrategy
{
    PromptManual,
    SkipBoth,
    SkipFirstOnly,
    SkipSecondOnly
}

public sealed record GlobalAnalyzerSettings
{
    public const string SettingsKey = "analyzer.global_config";

    public bool EnableChapterAnalyzer { get; init; } = true;
    public bool EnableChromaprintAnalyzer { get; init; } = true;
    public bool EnableKeyframeCreditsAnalyzer { get; init; } = true;
    public bool EnableSubtitleCueAnalyzer { get; init; } = true;
    public bool EnableDerivedPreview { get; init; } = false;
    public bool EnableCommunitySources { get; init; } = true;
    public bool EnableEdlSeedImport { get; init; } = true;

    public double ChromaprintConsensusClusterToleranceSeconds { get; init; } = 15.0;
    public double ChromaprintEofSnapWindowSeconds { get; init; } = 4.0;
    public bool EnableBoundarySnapToCut { get; init; } = true;
    public double BoundarySnapSearchRadiusSeconds { get; init; } = 3.5;
    public double SilenceNoiseThresholdDb { get; init; } = -40.0;
    public double SilenceMinDurationSeconds { get; init; } = 0.25;
    public double BlackDetectMinDurationSeconds { get; init; } = 0.15;

    public DoubleCreditsSkipStrategy DoubleCreditsSkipStrategy { get; init; } = DoubleCreditsSkipStrategy.PromptManual;

    public HardwareTranscodeMode PlaybackTranscodeMode { get; init; } = HardwareTranscodeMode.Auto;
    public string VaapiDevicePath { get; init; } = "/dev/dri/renderD128";

    public EdlImportOptions DefaultEdlImport { get; init; } = new();
}

public enum BackgroundJobKind
{
    ScanAndAnalyze,
    RealtimeIngest,
    PullConnectorSeeds,
    ProjectAll,
    RegistryPush,
    ReconcileConnector
}

public enum BackgroundJobStatus
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled
}

public sealed record BackgroundJobSnapshot
{
    public required string JobId { get; init; }
    public required BackgroundJobKind Kind { get; init; }
    public required BackgroundJobStatus Status { get; init; }
    public required string Label { get; init; }
    public string Phase { get; init; } = "Queued";
    public int ProcessedItems { get; init; }
    public int TotalItems { get; init; }
    public double Percent => TotalItems > 0
        ? Math.Round(Math.Clamp(ProcessedItems * 100.0 / TotalItems, 0, 100), 1)
        : Status == BackgroundJobStatus.Succeeded ? 100 : 0;
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAtUtc { get; init; }
    public DateTimeOffset? FinishedAtUtc { get; init; }
    public string? Message { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public enum NotificationChannelKind
{
    Gotify,
    Discord,
    GenericWebhook
}

public sealed record NotificationChannelConfig
{
    public string ChannelId { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public required string Name { get; init; }
    public NotificationChannelKind Kind { get; init; } = NotificationChannelKind.Gotify;
    public required string EndpointUrl { get; init; }
    public string? EncryptedToken { get; init; }
    public bool Enabled { get; init; } = true;
    public bool NotifyOnScanComplete { get; init; } = true;
    public bool NotifyOnConflicts { get; init; } = true;
    public bool NotifyOnProjectionError { get; init; } = true;
    public bool NotifyOnRegistryPush { get; init; } = true;
}

public enum ReconcileItemStatus
{
    Synced,
    Drifted,
    Missing,
    ExtraOnTarget,
    UnresolvedTarget,
    Failed
}

public sealed record ReconcileSegmentDiff(
    string TargetKind,
    double? ExpectedStartSeconds,
    double? ExpectedEndSeconds,
    double? ActualStartSeconds,
    double? ActualEndSeconds,
    double? MaxDeltaSeconds,
    ReconcileItemStatus Status);

public sealed record ReconcileFileItem(
    Guid MediaFileId,
    string Title,
    string? SeriesTitle,
    int? SeasonNumber,
    int? EpisodeNumber,
    ReconcileItemStatus Status,
    bool Repaired,
    string? Message,
    IReadOnlyList<ReconcileSegmentDiff> Diffs);

public sealed record ConnectorReconcileReport(
    string ConnectorId,
    string ConnectorName,
    string PluginId,
    DateTimeOffset CheckedAtUtc,
    double ToleranceSeconds,
    bool AutoRepair,
    int TotalChecked,
    int SyncedCount,
    int DriftedCount,
    int MissingCount,
    int ExtraOnTargetCount,
    int UnresolvedCount,
    int FailedCount,
    int RepairedCount,
    IReadOnlyList<ReconcileFileItem> Items);
