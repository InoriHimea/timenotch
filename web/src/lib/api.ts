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

export type BackgroundJobKind = "ScanAndAnalyze" | "PullConnectorSeeds" | "ProjectAll" | "RegistryPush";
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
    pagesBaseUrl?: string;
    lastSyncedCommitSha?: string;
    lastSyncedAtUtc?: string;
  };
  recentJournals: ProjectionJournalDto[];
}

export const SCAN_COMPLETED_EVENT = "timenotch:scan-completed";
export const JOB_STARTED_EVENT = "timenotch:job-started";

export function notifyJobStarted(job: BackgroundJobSnapshot) {
  if (typeof window !== "undefined") {
    window.dispatchEvent(new CustomEvent(JOB_STARTED_EVENT, { detail: job }));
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
    ...init,
    headers
  });

  if (!res.ok) {
    const raw = await res.text().catch(() => res.statusText);
    let parsedMessage = raw;
    try {
      const json = JSON.parse(raw) as { error?: string; message?: string; title?: string };
      parsedMessage = json.error ?? json.message ?? json.title ?? raw;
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
  ExternalSeed: "外部种子 (.edl/存量)",
  LocalAnalysis: "系统本地多模态分析",
  ThirdPartyPlatform: "第三方社区平台"
};
