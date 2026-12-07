// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using TimeNotch.Contracts.Models;

namespace TimeNotch.Server.Models;

// ============================================================================
// Request DTOs
// ============================================================================

public sealed record AuthLoginDto(string Password);

public sealed record SweepScheduleUpdateDto(int IncrementalSweepMinutes);

public sealed record IngestPathTriggerDto(string Path);

public sealed record CustomArtworkUrlDto(string Kind, string ImageUrl);

public sealed record SeriesMetadataUpdateDto(
    string? Title,
    string? OriginalTitle,
    string? EnglishTitle,
    int? Year,
    bool? IsAnime,
    ExternalProviderIds? ProviderIds,
    bool? RefreshArtwork = true);

public sealed record ScopedActionDto(
    int? SeasonNumber = null,
    ScanExecutionMode? Mode = null,
    bool? ImportEdlSeeds = null,
    bool? QueryCommunity = null,
    bool? ProjectAfterScan = null,
    bool? PreserveManualSegments = null);

public sealed record ScopedProjectDto(
    int? SeasonNumber = null,
    bool? Force = true);

public sealed record BatchVerifyDto(
    List<Guid> MediaFileIds,
    List<SegmentKind>? Kinds = null,
    bool? ProjectAfter = true);

public sealed record BatchProjectDto(
    List<Guid> MediaFileIds,
    bool? Force = true);

public sealed record BatchApplyTemplateDto(
    Guid SourceMediaFileId,
    List<Guid> TargetMediaFileIds,
    List<SegmentKind> Kinds,
    bool? RelativeTailForCredits = true,
    bool? OverwriteManual = false,
    bool? ProjectAfter = true);

public sealed record ManualSegmentSaveDto(
    SegmentKind Kind,
    double StartSeconds,
    double EndSeconds);

public sealed record StorageMountUpsertDto(
    string? MountId,
    string Name,
    StorageKind Kind,
    string? SourceUriOrUnc,
    string LocalMountPath,
    string? PlainCredentials,
    bool ReadOnly,
    bool Enabled,
    List<PathPrefixMapping>? PathMappings,
    bool ClearCredentials = false,
    bool? WatchEnabled = null,
    MountWatchMode? WatchMode = null,
    int? PollingIntervalSeconds = null,
    int? IngestQuietPeriodSeconds = null);

public sealed record ScanTriggerDto(
    string? MountId = null,
    bool ImportEdlSeeds = true,
    bool QueryCommunity = true,
    EdlImportOptions? EdlOptions = null,
    ScanScopeKind? Scope = null,
    ScanExecutionMode? Mode = null,
    Guid? SeriesId = null,
    int? SeasonNumber = null,
    Guid? MediaFileId = null,
    string? PathPrefix = null,
    bool ProjectAfterScan = true,
    bool PreserveManualSegments = true);

public sealed record GlobalDeliveryPolicySaveDto(
    ConnectorDeliveryPolicy? Policy,
    bool ReprojectAll = false);

public sealed record ConnectorUpsertDto(
    string? ConnectorId,
    string PluginId,
    string Name,
    string? BaseUrl,
    string? PlainAuthSecret,
    string? ProfileId,
    bool Enabled,
    bool AutoProjectOnChange,
    ConnectorDeliveryPolicy? Policy,
    Dictionary<string, string>? ExtraSettings,
    bool ClearAuthSecret = false);

public sealed record SeedPullRequestDto(
    EdlImportOptions? NormalizeOptions = null);

public sealed record NotificationChannelUpsertDto(
    string? ChannelId,
    string Name,
    NotificationChannelKind Kind,
    string EndpointUrl,
    string? PlainToken,
    bool Enabled = true,
    bool NotifyOnScanComplete = true,
    bool NotifyOnConflicts = true,
    bool NotifyOnProjectionError = true,
    bool NotifyOnRegistryPush = true,
    bool ClearToken = false);
