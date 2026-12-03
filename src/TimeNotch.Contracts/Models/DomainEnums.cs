// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

namespace TimeNotch.Contracts.Models;

public enum SegmentKind
{
    Intro = 0,
    Credits = 1,
    Recap = 2,
    Preview = 3,
    Commercial = 4
}

/// <summary>
/// Five-tier segment origin hierarchy. Higher numeric value takes arbitration precedence.
/// </summary>
public enum SegmentOriginKind
{
    ThirdPartyPlatform = 100,
    LocalAnalysis = 200,
    ExternalSeed = 300,
    CentralRegistry = 400,
    ManualUser = 500
}

public enum SegmentVerificationState
{
    Unverified = 0,
    AutoConfirmed = 1,
    UserVerified = 2,
    Conflicted = 3
}

public enum MediaKind
{
    Episode = 0,
    Movie = 1,
    Special = 2
}

public enum StorageKind
{
    Local = 0,
    Nfs = 1,
    Smb = 2,
    ExternalPlugin = 3
}

public enum ProjectionStatus
{
    Pending = 0,
    Synced = 1,
    Failed = 2,
    SkippedByPolicy = 3,
    Deleted = 4
}

public enum FirstEpisodeIntroMode
{
    Normal = 0,
    SuppressSkip = 1,
    MarkerOnly = 2
}

public enum SiloCreditsDeliveryMode
{
    /// <summary>
    /// Send Credits as native Silo 'credits' marker (triggers Silo Up Next overlay).
    /// </summary>
    NativeCredits = 0,

    /// <summary>
    /// Remap Credits to Silo 'recap' marker so anime ED skips cleanly to post-credits C-Part / Preview without Up Next overlay.
    /// </summary>
    RemapToRecapPureSkip = 1,

    /// <summary>
    /// Do not send Credits markers to Silo.
    /// </summary>
    Disabled = 2
}

public enum PluginExtensionAxis
{
    StorageBackend = 0,
    DataStore = 1,
    MetadataProvider = 2,
    SegmentAnalyzer = 3,
    CommunitySource = 4,
    SeedImporter = 5,
    RegistrySync = 6,
    SegmentConnector = 7,
    DeliveryPolicyRule = 8,
    TriggerSource = 9,
    NotificationChannel = 10
}

public enum PluginRuntimeMode
{
    BuiltInAssembly = 0,
    ExternalDotNetDll = 1,
    HttpJsonRpc = 2
}
