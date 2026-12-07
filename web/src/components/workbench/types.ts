import type { MediaFileDto, SegmentDto, SegmentKind, SegmentProvenance } from "@/lib/api";

export interface CandidateDto {
  candidateId: string;
  kind: SegmentKind;
  startSeconds: number;
  endSeconds: number;
  durationMs: number;
  provenance: SegmentProvenance;
  badge: string;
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
}
