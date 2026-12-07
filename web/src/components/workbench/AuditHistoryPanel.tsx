"use client";

import React, { useEffect, useState } from "react";
import { History, RotateCcw } from "lucide-react";
import { apiFetch, formatTimecode, KIND_LABELS, SegmentAuditEntryDto, SegmentKind } from "@/lib/api";
import { Eyebrow } from "@/components/ui";

const ACTION_LABELS: Record<string, string> = {
  ManualCreate: "人工新建",
  ManualUpdate: "人工修改",
  ManualDeleteTombstone: "删除并设墓碑",
  BatchNudge: "批量相对偏移",
  BatchAdoptProvider: "按来源批量采纳"
};

export function AuditHistoryPanel({
  mediaFileId,
  refreshTick,
  onRestore
}: {
  mediaFileId: string;
  refreshTick: number;
  onRestore: (kind: SegmentKind, startSeconds: number, endSeconds: number) => void;
}) {
  const [entries, setEntries] = useState<SegmentAuditEntryDto[]>([]);
  const [loading, setLoading] = useState(false);

  useEffect(() => {
    let active = true;
    setLoading(true);
    apiFetch<SegmentAuditEntryDto[]>(`/files/${mediaFileId}/audit-history`)
      .then((res) => {
        if (active) setEntries(res);
      })
      .catch(() => {
        if (active) setEntries([]);
      })
      .finally(() => {
        if (active) setLoading(false);
      });
    return () => {
      active = false;
    };
  }, [mediaFileId, refreshTick]);

  return (
    <div className="pt-3 border-t border-white/10 space-y-2">
      <div className="flex items-center justify-between">
        <div className="flex items-center gap-1.5">
          <History className="w-3.5 h-3.5 text-slate-400" />
          <Eyebrow tone="light">AUDIT LOG · 修改审计历史</Eyebrow>
        </div>
        <span className="font-mono-tech text-[10.5px] text-slate-400">{entries.length} 条</span>
      </div>

      {loading ? (
        <div className="text-[11.5px] text-slate-400">读取修改历史中…</div>
      ) : entries.length === 0 ? (
        <div className="text-[11.5px] text-slate-500">暂无人工或批量修改记录。</div>
      ) : (
        <div className="space-y-1.5 max-h-56 overflow-y-auto pr-1">
          {entries.map((entry) => {
            const restoreStart = entry.newStartSeconds ?? entry.oldStartSeconds;
            const restoreEnd = entry.newEndSeconds ?? entry.oldEndSeconds;
            const canRestore = restoreStart != null && restoreEnd != null && restoreEnd > restoreStart;
            return (
              <div
                key={entry.auditId}
                className="rounded-[8px] p-2 bg-white/[0.03] border border-white/10 text-[11px] space-y-1"
              >
                <div className="flex items-center justify-between gap-2">
                  <span className="font-medium text-slate-200">
                    {KIND_LABELS[entry.kind] ?? entry.kind} · {ACTION_LABELS[entry.action] ?? entry.action}
                  </span>
                  <span className="text-[10px] text-slate-400 font-mono-tech">
                    {new Date(entry.timestampUtc).toLocaleTimeString()}
                  </span>
                </div>
                <div className="font-mono-tech text-[10.5px] text-slate-300">
                  {entry.oldStartSeconds != null && entry.oldEndSeconds != null
                    ? `${formatTimecode(entry.oldStartSeconds)}–${formatTimecode(entry.oldEndSeconds)}`
                    : "无"}{" "}
                  →{" "}
                  {entry.newStartSeconds != null && entry.newEndSeconds != null
                    ? `${formatTimecode(entry.newStartSeconds)}–${formatTimecode(entry.newEndSeconds)}`
                    : "已删除"}
                </div>
                <div className="flex items-center justify-between gap-2">
                  <span className="text-[10px] text-slate-400 truncate">{entry.note ?? entry.providerId ?? ""}</span>
                  {canRestore && (
                    <button
                      type="button"
                      onClick={() => onRestore(entry.kind, restoreStart!, restoreEnd!)}
                      className="inline-flex items-center gap-1 text-[10.5px] text-cyan-300 hover:text-cyan-200 shrink-0 cursor-pointer"
                    >
                      <RotateCcw className="w-3 h-3" /> 回填
                    </button>
                  )}
                </div>
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
}
