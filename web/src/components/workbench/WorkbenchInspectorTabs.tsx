"use client";

import React from "react";
import { formatTimecode, SegmentKind } from "@/lib/api";
import { Eyebrow, KindChip, ProvenanceBadge, ProviderBadge } from "@/components/ui";
import { AuditHistoryPanel } from "@/components/workbench/AuditHistoryPanel";
import type { CandidateDto, FileDetail } from "@/components/workbench/types";

export type InspectorTabKey = "projections" | "candidates" | "canonical";

export function WorkbenchInspectorTabs({
  mediaFileId,
  detail,
  inspectorTab,
  setInspectorTab,
  busy,
  auditRefreshTick,
  onAdoptCandidate,
  onSelectKindAndSeek,
  onClearTombstone,
  onRestoreAudit
}: {
  mediaFileId: string;
  detail: FileDetail;
  inspectorTab: InspectorTabKey;
  setInspectorTab: (tab: InspectorTabKey) => void;
  busy: boolean;
  auditRefreshTick: number;
  onAdoptCandidate: (c: CandidateDto) => void;
  onSelectKindAndSeek: (kind: SegmentKind, startSeconds: number) => void;
  onClearTombstone: (kind: SegmentKind) => void;
  onRestoreAudit: (kind: SegmentKind, startSeconds: number, endSeconds: number) => void;
}) {
  return (
    <div className="flex flex-col gap-3 pt-2 border-t border-white/10">
      <div className="grid grid-cols-3 gap-1 p-1 rounded-[10px] bg-black/35 border border-white/10">
        <button
          type="button"
          onClick={() => setInspectorTab("projections")}
          className={`py-1.5 px-2 rounded-[7px] text-[11.5px] font-medium cursor-pointer transition-colors ${
            inspectorTab === "projections" ? "bg-white/12 text-white" : "text-slate-400 hover:text-slate-200"
          }`}
        >
          多端投射 ({detail.policyPreviews.length})
        </button>
        <button
          type="button"
          onClick={() => setInspectorTab("candidates")}
          className={`py-1.5 px-2 rounded-[7px] text-[11.5px] font-medium cursor-pointer transition-colors ${
            inspectorTab === "candidates" ? "bg-white/12 text-white" : "text-slate-400 hover:text-slate-200"
          }`}
        >
          候选源 ({detail.candidates.length})
        </button>
        <button
          type="button"
          onClick={() => setInspectorTab("canonical")}
          className={`py-1.5 px-2 rounded-[7px] text-[11.5px] font-medium cursor-pointer transition-colors ${
            inspectorTab === "canonical" ? "bg-white/12 text-white" : "text-slate-400 hover:text-slate-200"
          }`}
        >
          已存 ({detail.segments.length})
        </button>
      </div>

      {/* Tab 1: Per-connector projection previews */}
      {inspectorTab === "projections" && (
        <div className="flex flex-col gap-2.5">
          {detail.policyPreviews.length === 0 && (
            <div className="text-[12.5px] text-slate-400 py-2">尚未配置播放器连接器。</div>
          )}
          {detail.policyPreviews.map((p) => (
            <div
              key={p.connectorId}
              className="rounded-[10px] border border-white/10 p-3"
              style={{ backgroundColor: "var(--tn-workbench-track)" }}
            >
              <div className="flex items-center justify-between gap-2">
                <div className="flex items-center gap-1.5 min-w-0">
                  <span className="text-[13px] font-medium text-white truncate">{p.name}</span>
                  <span className="font-mono-tech text-[9.5px] px-1.5 py-0.5 rounded-[4px] bg-white/8 text-slate-300 shrink-0">
                    {p.overrideGlobalPolicy ? "独立覆写" : "继承全局"}
                  </span>
                </div>
                <ProviderBadge pluginId={p.pluginId} />
              </div>
              <div className="mt-2 space-y-1">
                {p.projected.length === 0 && (
                  <div className="font-mono-tech text-[11px] text-slate-500">按当前策略不下发</div>
                )}
                {p.projected.map((x, i) => (
                  <div key={i} className="flex items-center justify-between font-mono-tech text-[11.5px]">
                    <span className="uppercase" style={{ color: "var(--accent-text)" }}>
                      {x.sourceKind}
                      {x.targetKindName.toLowerCase() !== x.sourceKind.toLowerCase() && (
                        <span className="text-white"> → {x.targetKindName}</span>
                      )}
                    </span>
                    <span className="text-slate-300 tabular-nums">
                      {formatTimecode(x.startSeconds)}–{formatTimecode(x.endSeconds)}
                    </span>
                  </div>
                ))}
              </div>
            </div>
          ))}
        </div>
      )}

      {/* Tab 2: Raw Candidates (click to adopt & seek) */}
      {inspectorTab === "candidates" && (
        <div className="flex flex-col divide-y divide-white/10 border-y border-white/10">
          {detail.candidates.length === 0 && (
            <div className="py-3 text-[12.5px] text-slate-400">本次分析没有保留候选记录。</div>
          )}
          {detail.candidates.map((c) => (
            <button
              key={c.candidateId}
              type="button"
              onClick={() => onAdoptCandidate(c)}
              className="w-full py-2.5 px-2 rounded-[7px] flex items-center justify-between gap-2 text-left hover:bg-white/6 cursor-pointer"
            >
              <div className="min-w-0">
                <div className="flex items-center gap-1.5">
                  <KindChip kind={c.kind} size="xs" />
                  <span className="font-mono-tech text-[10.5px] text-slate-300 uppercase truncate">
                    {c.badge} · {(c.provenance.confidence * 100).toFixed(0)}%
                  </span>
                </div>
                {c.provenance.restoredTailCap && (
                  <div className="font-mono-tech text-[10px] text-emerald-300 mt-0.5">已还原 -5s 截尾</div>
                )}
                {c.provenance.upstreamReference?.startsWith("snap:") && (
                  <div className="font-mono-tech text-[10px] text-cyan-300 mt-0.5 truncate">
                    {c.provenance.upstreamReference}
                  </div>
                )}
              </div>
              <span className="font-mono-tech text-[11.5px] text-slate-200 shrink-0 tabular-nums">
                {formatTimecode(c.startSeconds)}–{formatTimecode(c.endSeconds)}
              </span>
            </button>
          ))}
        </div>
      )}

      {/* Tab 3: Canonical Segments, Tombstones & Audit History */}
      {inspectorTab === "canonical" && (
        <div className="flex flex-col gap-3">
          {detail.segments.length === 0 && (
            <div className="text-[12.5px] text-slate-400">当前无权威时间轴片段。</div>
          )}
          {detail.segments.map((s) => (
            <button
              key={s.segmentId}
              type="button"
              onClick={() => onSelectKindAndSeek(s.kind, s.startSeconds)}
              className="w-full text-left rounded-[9px] p-2.5 bg-white/[0.04] hover:bg-white/[0.08] border border-white/10 flex flex-col gap-1.5 cursor-pointer"
            >
              <div className="flex items-center justify-between gap-2">
                <KindChip kind={s.kind} size="xs" />
                <span className="font-mono-tech text-[12px] text-white tabular-nums">
                  {formatTimecode(s.startSeconds)} – {formatTimecode(s.endSeconds)}
                </span>
              </div>
              <ProvenanceBadge
                origin={s.provenance.originKind}
                label={s.badge}
                verification={s.provenance.verificationState}
              />
            </button>
          ))}

          {detail.tombstones.length > 0 && (
            <div className="pt-2 border-t border-white/10">
              <Eyebrow tone="light">TOMBSTONES · 点击撤销墓碑</Eyebrow>
              <div className="flex flex-wrap gap-2 mt-2">
                {detail.tombstones.map((t) => (
                  <button
                    key={t.kind}
                    type="button"
                    disabled={busy}
                    onClick={() => onClearTombstone(t.kind)}
                    className="btn-nudge font-mono-tech uppercase px-2.5 py-1"
                  >
                    {t.kind} · 撤销墓碑
                  </button>
                ))}
              </div>
            </div>
          )}

          <AuditHistoryPanel
            mediaFileId={mediaFileId}
            refreshTick={auditRefreshTick}
            onRestore={onRestoreAudit}
          />
        </div>
      )}
    </div>
  );
}
