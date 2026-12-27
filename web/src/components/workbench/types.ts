import type {
  DoubleCreditsSkipStrategy,
  MediaFileDto,
  SegmentDto,
  SegmentKind,
  SegmentOriginKind,
  SegmentProvenance
} from "@/lib/api";

export interface CandidateDto {
  candidateId: string;
  kind: SegmentKind;
  startSeconds: number;
  endSeconds: number;
  durationMs: number;
  provenance: SegmentProvenance;
  badge: string;
}

export interface ArbitrationSourceOptionDto {
  candidateId: string;
  kind: SegmentKind;
  providerId: string;
  displayName: string;
  badge: string;
  originKind: SegmentOriginKind;
  startSeconds: number;
  endSeconds: number;
  durationSeconds: number;
  confidence: number;
  isCurrentWinner: boolean;
  deltaStartSeconds?: number | null;
  deltaEndSeconds?: number | null;
  note?: string | null;
}

export interface DoubleCreditsPlanDto {
  part1StartSeconds: number;
  part1EndSeconds: number;
  part2StartSeconds: number;
  part2EndSeconds: number;
  fullStartSeconds: number;
  fullEndSeconds: number;
  splitPointSeconds: number;
  splitEvidence: string;
  detectionSummary: string;
  part1SourceLabel: string;
  part2SourceLabel: string;
}

export interface KindArbitrationAdvisoryDto {
  kind: SegmentKind;
  needsManualArbitration: boolean;
  hasCrossSourceMismatch: boolean;
  reasonSummary?: string | null;
  credibleSources: ArbitrationSourceOptionDto[];
  doubleCreditsPlan?: DoubleCreditsPlanDto | null;
}

export interface PolicyPreview {
  connectorId: string;
  name: string;
  pluginId: string;
  overrideGlobalPolicy?: boolean;
  projected: Array<{ sourceKind: SegmentKind; targetKindName: string; startSeconds: number; endSeconds: number }>;
}

export interface FileDetail {
  file: MediaFileDto;
  series?: { seriesId: string; title: string };
  segments: SegmentDto[];
  candidates: CandidateDto[];
  tombstones: Array<{ kind: SegmentKind; reason: string; createdAtUtc: string }>;
  policyPreviews: PolicyPreview[];
  arbitrationAdvisories?: KindArbitrationAdvisoryDto[];
  doubleCreditsSkipStrategy?: DoubleCreditsSkipStrategy;
}
