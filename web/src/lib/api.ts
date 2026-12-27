export type SegmentKind = "Intro" | "Credits" | "Recap" | "Preview" | "Commercial";
export type SegmentOriginKind =
  | "ManualUser"
  | "CentralRegistry"
  | "ExternalSeed"
  | "LocalAnalysis"
  | "ThirdPartyPlatform";
export type SegmentVerificationState =
  | "Unverified"
  | "AutoConfirmed"
  | "UserVerified"
  | "Conflicted";

export interface SegmentProvenance {
  originKind: SegmentOriginKind;
  providerId: string;
  confidence: number;
  verificationState: SegmentVerificationState;
  analyzerVersion?: string;
  upstreamReference?: string;
  appliedInverseOffsetStartSec?: number;
  appliedInverseOffsetEndSec?: number;
  restoredTailCap?: boolean;
  createdAtUtc: string;
  verifiedAtUtc?: string;
}

export interface SegmentDto {
  segmentId: string;
  kind: SegmentKind;
  startSeconds: number;
  endSeconds: number;
  durationMs: number;
  provenance: SegmentProvenance;
  badge: string;
  updatedAtUtc?: string;
}

export interface ExternalProviderIdsDto {
  tmdbId?: string;
  tvdbId?: string;
  imdbId?: string;
  malId?: string;
  aniListId?: string;
  aniDbId?: string;
  bangumiId?: string;
  traktId?: string;
}

export interface MediaSeriesDto {
  seriesId: string;
  title: string;
  originalTitle?: string;
  englishTitle?: string;
  year?: number;
  isAnime: boolean;
  providerIds: ExternalProviderIdsDto;
  storageMountId?: string;
  rootPath: string;
  updatedAtUtc: string;
}

export interface MediaFileDto {
  mediaFileId: string;
  seriesId?: string;
  seriesTitle?: string;
  mediaKind: "Episode" | "Movie" | "Special";
  seasonNumber?: number;
  episodeNumber?: number;
  airsBeforeSeason?: number;
  airsBeforeEpisode?: number;
  title: string;
  originalTitle?: string;
  storageMountId: string;
  relativePath: string;
  canonicalPath: string;
  durationMs: number;
  fileSizeBytes: number;
  hasSidecarEdl: boolean;
  hasSidecarNfo: boolean;
  lastAnalyzedUtc?: string;
}

export interface FileWithSegmentsRow {
  file: MediaFileDto;
  segments: SegmentDto[];
}

export interface SeriesCatalogItemDto {
  series: MediaSeriesDto;
  episodeCount: number;
  seasonNumbers: number[];
  coveredEpisodeCount: number;
  coveragePercent: number;
  totalSegmentCount: number;
  verifiedSegmentCount: number;
  conflictedSegmentCount: number;
  allEpisodesCovered: boolean;
  allSegmentsVerified: boolean;
  segmentKindCounts: Record<string, number>;
  origins: string[];
  firstFileId?: string;
  firstConflictedFileId?: string;
  latestUpdatedUtc: string;
  posterUrl: string;
  backdropUrl: string;
  hasLocalPoster: boolean;
  hasLocalBackdrop: boolean;
  hasCustomPoster?: boolean;
  hasCustomBackdrop?: boolean;
}

export interface PlaybackAudioTrackDto {
  streamIndex: number;
  audioIndex: number;
  codec?: string;
  language?: string;
  title?: string;
  channels?: number;
  isDefault: boolean;
}

export interface PlaybackSubtitleTrackDto {
  trackId: string;
  source: "sidecar" | "embedded";
  streamIndex?: number;
  codec?: string;
  language?: string;
  title?: string;
  isDefault: boolean;
}

export interface PlaybackInfoDto {
  mediaFileId: string;
  fileExists: boolean;
  directPlay: boolean;
  canRemuxVideoCopy: boolean;
  canRemuxHevcCopy?: boolean;
  canCopyAudio?: boolean;
  transcodeEncoder?: string;
  availableHardwareEncoders?: string[];
  hasStyledAssSubtitles?: boolean;
  durationSeconds: number;
  width?: number;
  height?: number;
  videoCodec?: string;
  audioCodec?: string;
  pixelFormat?: string;
  hasAudio: boolean;
  hasSubtitles: boolean;
  audioTracks?: PlaybackAudioTrackDto[];
  subtitleTracks?: PlaybackSubtitleTrackDto[];
  streamUrl: string;
  subtitlesUrl?: string;
}

export interface ArtworkRefreshResultDto {
  refreshed: boolean;
  hasPoster: boolean;
  posterSource?: string;
  hasBackdrop: boolean;
  backdropSource?: string;
  hasCustomPoster?: boolean;
  hasCustomBackdrop?: boolean;
}

export type MountWatchMode = "Auto" | "FileSystemWatcher" | "Polling";
export type ScanScopeKind = "AllMounts" | "Mount" | "Series" | "Season" | "File" | "PathPrefix";
export type ScanExecutionMode = "Incremental" | "RebuildAuto" | "RebuildAll";

export interface ScanTriggerRequest {
  scope?: ScanScopeKind;
  mode?: ScanExecutionMode;
  mountId?: string;
  seriesId?: string;
  seasonNumber?: number;
  mediaFileId?: string;
  pathPrefix?: string;
  importEdlSeeds?: boolean;
  queryCommunity?: boolean;
  projectAfterScan?: boolean;
  preserveManualSegments?: boolean;
}

export interface MountWatcherStatusDto {
  mountId: string;
  mountName: string;
  kind: "Local" | "Nfs" | "Smb";
  watchEnabled: boolean;
  activeStrategy: string;
  quietPeriodSeconds: number;
  pollingIntervalSeconds: number;
  healthy: boolean;
  note?: string;
}

export interface PendingIngestFileDto {
  fullPath: string;
  fileName: string;
  mountId: string;
  source: string;
  lastSeenSizeBytes: number;
  readyAtUtc: string;
  secondsRemaining: number;
}

export interface RecentIngestEventDto {
  processedAtUtc: string;
  source: string;
  filesProcessed: number;
  segmentsSaved: number;
  projectedOperations: number;
  summary: string;
}

export interface IngestStatusSnapshotDto {
  watcherActive: boolean;
  activeMountCount: number;
  pendingStabilizingCount: number;
  incrementalSweepMinutes: number;
  nextSweepUtc?: string;
  mounts: MountWatcherStatusDto[];
  pendingFiles: PendingIngestFileDto[];
  recentEvents: RecentIngestEventDto[];
}

export interface AuthStatusDto {
  authRequired: boolean;
  authenticated: boolean;
  passwordLoginEnabled: boolean;
  apiKeyEnabled: boolean;
  webhookSecretEnabled: boolean;
  networkRestricted?: boolean;
  publicUnauthenticatedAllowed?: boolean;
}

export interface BatchOperationSummaryDto {
  filesAffected: number;
  segmentsUpdated: number;
  skippedProtected: number;
  projectedOperations: number;
  warnings: string[];
}

export type BackgroundJobKind = "ScanAndAnalyze" | "RealtimeIngest" | "PullConnectorSeeds" | "ProjectAll" | "RegistryPush";
export type BackgroundJobStatus = "Queued" | "Running" | "Succeeded" | "Failed" | "Cancelled";

export interface BackgroundJobSnapshot {
  jobId: string;
  kind: BackgroundJobKind;
  status: BackgroundJobStatus;
  label: string;
  phase: string;
  processedItems: number;
  totalItems: number;
  percent: number;
  createdAtUtc: string;
  startedAtUtc?: string;
  finishedAtUtc?: string;
  message?: string;
  warnings: string[];
}

export interface ProjectionJournalDto {
  journalId: string;
  connectorId: string;
  mediaFileId: string;
  targetItemId?: string;
  targetFileId?: string;
  kind: SegmentKind;
  projectedKind: string;
  projectedStartSeconds: number;
  projectedEndSeconds: number;
  payloadHash: string;
  status: string;
  lastError?: string;
  attemptCount: number;
  projectedAtUtc: string;
}

export type NotificationChannelKind = "Gotify" | "Discord" | "GenericWebhook";

export interface NotificationChannelDto {
  channelId?: string;
  name: string;
  kind: NotificationChannelKind;
  endpointUrl: string;
  encryptedToken?: string;
  plainToken?: string;
  clearToken?: boolean;
  enabled: boolean;
  notifyOnScanComplete: boolean;
  notifyOnConflicts: boolean;
  notifyOnProjectionError: boolean;
  notifyOnRegistryPush: boolean;
}

export interface EdlImportOptionsDto {
  inverseOffsetEnabled: boolean;
  historicalStartOffsetSeconds: number;
  historicalEndOffsetSeconds: number;
  restoreTailBufferTruncation: boolean;
  historicalTailBufferSeconds: number;
  tailRestoreToleranceSeconds: number;
}

export interface WebhookQueueItemDto {
  key: string;
  readyAtUtc: string;
  trigger: {
    sourceName: string;
    eventType: string;
    hintPath?: string;
    receivedAtUtc: string;
  };
}

export interface WebhookQueueResponse {
  quietPeriodSeconds: number;
  pendingCount: number;
  items: WebhookQueueItemDto[];
}

export interface OverviewResponse {
  version: string;
  license: string;
  ffmpegAvailable: boolean;
  dataStorePlugin: string;
  dataStoreId?: string;
  supportedDataStores?: string[];
  registrySyncIntervalMinutes?: number;
  counts: {
    series: number;
    files: number;
    segments: number;
    verifiedSegments: number;
    conflictedSegments: number;
    mounts: number;
    connectors: number;
    plugins: number;
    notificationChannels?: number;
    webhookQueuePending: number;
    activeJobs?: number;
  };
  activeJob?: BackgroundJobSnapshot | null;
  byOrigin: Record<string, number>;
  byKind: Record<string, number>;
  registry: {
    enabled: boolean;
    repositoryOwner: string;
    repositoryName: string;
    branch?: string;
    pagesBaseUrl?: string;
    hasAccessToken?: boolean;
    isOverriddenByEnv?: boolean;
    lastSyncedCommitSha?: string;
    lastSyncedAtUtc?: string;
  };
  recentJournals: ProjectionJournalDto[];
}

export interface EdlImportOptionsDto {
  inverseOffsetEnabled: boolean;
  historicalStartOffsetSeconds: number;
  historicalEndOffsetSeconds: number;
  restoreTailBufferTruncation: boolean;
  historicalTailBufferSeconds: number;
  tailRestoreToleranceSeconds: number;
}

export type HardwareTranscodeMode = "Auto" | "Software" | "Vaapi" | "Qsv" | "Nvenc";
export type DoubleCreditsSkipStrategy = "PromptManual" | "SkipBoth" | "SkipFirstOnly" | "SkipSecondOnly";

export interface GlobalAnalyzerSettingsDto {
  enableChapterAnalyzer: boolean;
  enableChromaprintAnalyzer: boolean;
  enableKeyframeCreditsAnalyzer: boolean;
  enableSubtitleCueAnalyzer: boolean;
  enableDerivedPreview: boolean;
  enableCommunitySources: boolean;
  enableEdlSeedImport: boolean;
  chromaprintConsensusClusterToleranceSeconds: number;
  chromaprintEofSnapWindowSeconds: number;
  enableBoundarySnapToCut: boolean;
  boundarySnapSearchRadiusSeconds: number;
  silenceNoiseThresholdDb: number;
  silenceMinDurationSeconds: number;
  blackDetectMinDurationSeconds: number;
  doubleCreditsSkipStrategy?: DoubleCreditsSkipStrategy;
  playbackTranscodeMode?: HardwareTranscodeMode;
  vaapiDevicePath?: string;
  defaultEdlImport: EdlImportOptionsDto;
}

export interface BenchmarkExpectedSegmentDto {
  kind: SegmentKind;
  startSeconds: number;
  endSeconds: number;
}

export interface BenchmarkCandidateInputDto {
  kind: SegmentKind;
  startSeconds: number;
  endSeconds: number;
  durationMs: number;
  originKind: SegmentOriginKind;
  providerId: string;
  confidence: number;
}

export interface BenchmarkEpisodeCaseDto {
  episodeKey: string;
  seasonNumber: number;
  episodeNumber: number;
  durationMs: number;
  expected: BenchmarkExpectedSegmentDto[];
  candidates: BenchmarkCandidateInputDto[];
}

export interface BenchmarkSeasonCaseDto {
  label: string;
  mediaKind: string;
  episodes: BenchmarkEpisodeCaseDto[];
}

export interface BenchmarkDatasetDto {
  name: string;
  schemaVersion: string;
  exportedAtUtc: string;
  boundaryToleranceSeconds: number;
  seasons: BenchmarkSeasonCaseDto[];
}

export interface BenchmarkMismatchDetailDto {
  seasonLabel: string;
  episodeKey: string;
  kind: SegmentKind;
  issueType: string;
  expectedStart?: number | null;
  expectedEnd?: number | null;
  predictedStart?: number | null;
  predictedEnd?: number | null;
  startErrorSeconds?: number | null;
  endErrorSeconds?: number | null;
  predictedProviderId?: string | null;
}

export interface BenchmarkKindMetricsDto {
  expectedCount: number;
  predictedCount: number;
  truePositives: number;
  falsePositives: number;
  falseNegatives: number;
  withinToleranceCount: number;
  precision: number;
  recall: number;
  f1Score: number;
  boundaryMaeSeconds: number;
  boundaryP95Seconds: number;
}

export interface BenchmarkEvaluationReportDto {
  datasetName: string;
  evaluatedAtUtc: string;
  toleranceSeconds: number;
  totalSeasons: number;
  totalEpisodes: number;
  totalExpectedSegments: number;
  totalPredictedSegments: number;
  truePositives: number;
  falsePositives: number;
  falseNegatives: number;
  withinToleranceCount: number;
  precision: number;
  recall: number;
  f1Score: number;
  withinToleranceRate: number;
  startMaeSeconds: number;
  endMaeSeconds: number;
  boundaryMaeSeconds: number;
  boundaryP95Seconds: number;
  maxBoundaryErrorSeconds: number;
  byKind: Record<string, BenchmarkKindMetricsDto>;
  mismatches: BenchmarkMismatchDetailDto[];
}

export type ReconcileItemStatus =
  | "Synced"
  | "Drifted"
  | "Missing"
  | "ExtraOnTarget"
  | "UnresolvedTarget"
  | "Failed";

export interface ReconcileSegmentDiffDto {
  targetKind: string;
  expectedStartSeconds?: number | null;
  expectedEndSeconds?: number | null;
  actualStartSeconds?: number | null;
  actualEndSeconds?: number | null;
  maxDeltaSeconds?: number | null;
  status: ReconcileItemStatus;
}

export interface ReconcileFileItemDto {
  mediaFileId: string;
  title: string;
  seriesTitle?: string | null;
  seasonNumber?: number | null;
  episodeNumber?: number | null;
  status: ReconcileItemStatus;
  repaired: boolean;
  message?: string | null;
  diffs: ReconcileSegmentDiffDto[];
}

export interface ConnectorReconcileReportDto {
  connectorId: string;
  connectorName: string;
  pluginId: string;
  checkedAtUtc: string;
  toleranceSeconds: number;
  autoRepair: boolean;
  totalChecked: number;
  syncedCount: number;
  driftedCount: number;
  missingCount: number;
  extraOnTargetCount: number;
  unresolvedCount: number;
  failedCount: number;
  repairedCount: number;
  items: ReconcileFileItemDto[];
}

export interface SegmentAuditEntryDto {
  auditId: string;
  mediaFileId: string;
  kind: SegmentKind;
  action: string;
  oldStartSeconds?: number | null;
  oldEndSeconds?: number | null;
  newStartSeconds?: number | null;
  newEndSeconds?: number | null;
  providerId?: string | null;
  note?: string | null;
  timestampUtc: string;
}

export interface BackupFileInfoDto {
  fileName: string;
  sizeBytes: number;
  createdAtUtc: string;
}

export interface BackupsListResponseDto {
  supported: boolean;
  intervalHours: number;
  retentionCount: number;
  databaseSizeBytes: number;
  backups: BackupFileInfoDto[];
}

export interface SystemMetricsDto {
  startedAtUtc: string;
  uptimeSeconds: number;
  dataStoreId: string;
  databaseSizeBytes: number;
  backup: {
    supported: boolean;
    intervalHours: number;
    retentionCount: number;
    backupCount: number;
    lastBackupAtUtc?: string | null;
  };
  jobs: {
    activeCount: number;
    queuedCount: number;
    succeededCount: number;
    failedCount: number;
    totalRecorded: number;
  };
  projections: {
    totalJournals: number;
    syncedCount: number;
    failedCount: number;
    skippedCount: number;
    successRate: number;
  };
  catalog: {
    seriesCount: number;
    filesCount: number;
    segmentsCount: number;
    verifiedSegmentsCount: number;
    conflictedSegmentsCount: number;
    tombstonesCount: number;
  };
  security: {
    authRequired: boolean;
    passwordLoginEnabled: boolean;
    apiKeyEnabled: boolean;
    webhookSecretEnabled: boolean;
    mediaStreamExposedWithoutAuth: boolean;
    /** No auth configured: API only serves loopback / private-network clients (secure default since 1.2.0). */
    networkRestricted?: boolean;
    /** No auth configured AND TIMENOTCH_ALLOW_PUBLIC_UNAUTHENTICATED=true: reachable from any network. */
    publicUnauthenticatedAllowed?: boolean;
  };
}

export interface ReviewQueueItemDto {
  mediaFileId: string;
  seriesId?: string;
  seriesTitle: string;
  episodeLabel: string;
  seasonNumber?: number;
  episodeNumber?: number;
  durationMs: number;
  reason: "Conflicted" | "LowConfidence" | "Uncovered";
  kind?: SegmentKind;
  startSeconds?: number;
  endSeconds?: number;
  confidence?: number;
  providerId?: string;
  originKind?: SegmentOriginKind;
  verificationState?: SegmentVerificationState;
  segmentCount: number;
}

export interface ReviewQueueResponseDto {
  totalFiles: number;
  verifiedFiles: number;
  conflictedCount: number;
  lowConfidenceCount: number;
  uncoveredCount: number;
  items: ReviewQueueItemDto[];
}

export const SCAN_COMPLETED_EVENT = "timenotch:scan-completed";
export const JOB_STARTED_EVENT = "timenotch:job-started";
export const OPEN_SCOPED_SCAN_EVENT = "timenotch:open-scoped-scan";
export const AUTH_REQUIRED_EVENT = "timenotch:auth-required";
export const NETWORK_RESTRICTED_EVENT = "timenotch:network-restricted";

export function notifyJobStarted(job: BackgroundJobSnapshot) {
  if (typeof window !== "undefined") {
    window.dispatchEvent(new CustomEvent(JOB_STARTED_EVENT, { detail: job }));
  }
}

export function openScopedScanModal(preset?: Partial<ScanTriggerRequest>) {
  if (typeof window !== "undefined") {
    window.dispatchEvent(new CustomEvent(OPEN_SCOPED_SCAN_EVENT, { detail: preset ?? {} }));
  }
}

export function getApiBase(): string {
  const configured = process.env.NEXT_PUBLIC_API_BASE;
  if (configured && configured.trim().length > 0) {
    return configured.replace(/\/$/, "");
  }
  if (typeof window !== "undefined" && window.location.port === "3000") {
    return `${window.location.protocol}//${window.location.hostname}:5180/api/v1`;
  }
  return "/api/v1";
}

export async function apiFetch<T>(path: string, init?: RequestInit): Promise<T> {
  const headers: Record<string, string> = {
    ...((init?.headers as Record<string, string> | undefined) ?? {})
  };
  if (init?.body !== undefined && !("Content-Type" in headers)) {
    headers["Content-Type"] = "application/json";
  }

  const res = await fetch(`${getApiBase()}${path}`, {
    credentials: "include",
    ...init,
    headers
  });

  if (res.status === 401 && typeof window !== "undefined" && !path.startsWith("/auth/")) {
    window.dispatchEvent(new CustomEvent(AUTH_REQUIRED_EVENT));
  }

  if (!res.ok) {
    const raw = await res.text().catch(() => res.statusText);
    let parsedMessage = raw;
    try {
      const json = JSON.parse(raw) as {
        error?: string;
        message?: string;
        title?: string;
        networkRestricted?: boolean;
      };
      parsedMessage = json.error ?? json.message ?? json.title ?? raw;
      if (res.status === 403 && json.networkRestricted && typeof window !== "undefined") {
        window.dispatchEvent(new CustomEvent(NETWORK_RESTRICTED_EVENT, { detail: parsedMessage }));
      }
    } catch {
      // keep raw text
    }
    throw new Error(parsedMessage || `HTTP ${res.status}`);
  }

  return res.json() as Promise<T>;
}

export function formatTimecode(seconds: number): string {
  if (!Number.isFinite(seconds) || seconds < 0) return "00:00.000";
  const hrs = Math.floor(seconds / 3600);
  const mins = Math.floor((seconds % 3600) / 60);
  const secs = seconds % 60;
  const secStr = secs.toFixed(3).padStart(6, "0");
  return hrs > 0
    ? `${String(hrs).padStart(2, "0")}:${String(mins).padStart(2, "0")}:${secStr}`
    : `${String(mins).padStart(2, "0")}:${secStr}`;
}

export function parseTimecode(input: string): number | null {
  const trimmed = input.trim();
  if (!trimmed) return null;
  if (/^\d+(\.\d+)?$/.test(trimmed)) {
    return Number(trimmed);
  }
  const parts = trimmed.split(":");
  if (parts.length < 2 || parts.length > 3) return null;
  let total = 0;
  for (const part of parts) {
    const n = Number(part);
    if (!Number.isFinite(n) || n < 0) return null;
    total = total * 60 + n;
  }
  return Math.round(total * 1000) / 1000;
}

export const KIND_LABELS: Record<SegmentKind, string> = {
  Intro: "INTRO · 片头",
  Credits: "CREDITS · 片尾",
  Recap: "RECAP · 前情",
  Preview: "PREVIEW · 预告",
  Commercial: "AD · 广告"
};

export const ORIGIN_LABELS: Record<SegmentOriginKind, string> = {
  ManualUser: "人工精修锁定",
  CentralRegistry: "Git 中央库回填",
  ExternalSeed: "外部种子 (.edl / 存量)",
  LocalAnalysis: "系统本地多模态分析",
  ThirdPartyPlatform: "第三方社区平台"
};

const ENUM_DISPLAY_MAP: Record<string, string> = {
  ManualUser: "Manual User",
  CentralRegistry: "Central Registry",
  ExternalSeed: "External Seed",
  LocalAnalysis: "Local Analysis",
  ThirdPartyPlatform: "Third-Party Platform",
  StorageBackend: "Storage Backend",
  DataStore: "Data Store",
  MetadataProvider: "Metadata Provider",
  SegmentAnalyzer: "Segment Analyzer",
  CommunitySource: "Community Source",
  SeedImporter: "Seed Importer",
  RegistrySync: "Registry Sync",
  SegmentConnector: "Segment Connector",
  TriggerSource: "Trigger Source",
  NotificationChannel: "Notification Channel",
  BuiltInAssembly: "Built-in",
  DynamicDotNetAssembly: ".NET DLL",
  HttpJsonRpc: "HTTP / JSON",
  GenericWebhook: "Generic Webhook",
  ExternalPlugin: "External Plugin",
  SuppressSkip: "Suppress Skip",
  MarkerOnly: "Marker Only",
  NativeCredits: "Native Credits",
  RemapToRecapPureSkip: "ED → Recap",
  SkippedByPolicy: "Skipped"
};

export function formatEnumLabel(value: string): string {
  if (!value) return value;
  if (ENUM_DISPLAY_MAP[value]) return ENUM_DISPLAY_MAP[value];
  return value.replace(/([a-z0-9])([A-Z])/g, "$1 $2");
}
