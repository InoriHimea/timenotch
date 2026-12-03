"use client";

import React, { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { Check, ImageOff, Scissors, Trash2, X } from "lucide-react";
import {
  apiFetch,
  formatTimecode,
  getApiBase,
  KIND_LABELS,
  MediaFileDto,
  parseTimecode,
  SegmentDto,
  SegmentKind,
  SegmentProvenance
} from "@/lib/api";
import { Eyebrow, KindChip, Notice, ProvenanceBadge, ProviderBadge } from "@/components/ui";

interface CandidateDto {
  candidateId: string;
  kind: SegmentKind;
  startSeconds: number;
  endSeconds: number;
  durationMs: number;
  provenance: SegmentProvenance;
  badge: string;
}

interface PolicyPreview {
  connectorId: string;
  name: string;
  pluginId: string;
  projected: Array<{ sourceKind: SegmentKind; targetKindName: string; startSeconds: number; endSeconds: number }>;
}

interface FileDetail {
  file: MediaFileDto;
  series?: { title: string };
  segments: SegmentDto[];
  candidates: CandidateDto[];
  tombstones: Array<{ kind: SegmentKind; reason: string; createdAtUtc: string }>;
  policyPreviews: PolicyPreview[];
}

const ALL_KINDS: SegmentKind[] = ["Recap", "Intro", "Credits", "Preview", "Commercial"];
const RULER_TICKS = Array.from({ length: 21 }, (_, i) => i * 5);

function useDebouncedValue<T>(value: T, delayMs: number): T {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const id = window.setTimeout(() => setDebounced(value), delayMs);
    return () => window.clearTimeout(id);
  }, [value, delayMs]);
  return debounced;
}

export function Workbench({
  mediaFileId,
  onClose,
  onChanged
}: {
  mediaFileId: string;
  onClose: () => void;
  onChanged: () => void;
}) {
  const [detail, setDetail] = useState<FileDetail | null>(null);
  const [activeKind, setActiveKind] = useState<SegmentKind>("Intro");
  const [startText, setStartText] = useState("");
  const [endText, setEndText] = useState("");
  const [thumbFailed, setThumbFailed] = useState<{ start: boolean; end: boolean }>({ start: false, end: false });
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ tone: "ok" | "error"; text: string } | null>(null);
  const [draggingHandle, setDraggingHandle] = useState<"start" | "end" | null>(null);
  const rulerRef = useRef<HTMLDivElement | null>(null);

  const load = useCallback(async () => {
    const d = await apiFetch<FileDetail>(`/files/${mediaFileId}`);
    setDetail(d);
    return d;
  }, [mediaFileId]);

  const selectKind = useCallback(
    (kind: SegmentKind, d: FileDetail | null = detail) => {
      setActiveKind(kind);
      const seg = d?.segments.find((s) => s.kind === kind);
      setStartText(seg ? formatTimecode(seg.startSeconds) : "");
      setEndText(seg ? formatTimecode(seg.endSeconds) : "");
      setThumbFailed({ start: false, end: false });
      setMessage(null);
    },
    [detail]
  );

  useEffect(() => {
    setDetail(null);
    setStartText("");
    setEndText("");
    setMessage(null);
    load()
      .then((d) => {
        const first = d.segments[0];
        selectKind(first ? first.kind : "Intro", d);
      })
      .catch((e) => setMessage({ tone: "error", text: e instanceof Error ? e.message : "加载失败" }));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mediaFileId]);

  const durationSec = (detail?.file.durationMs ?? 0) / 1000;

  function adoptCandidate(c: CandidateDto) {
    setActiveKind(c.kind);
    setStartText(formatTimecode(c.startSeconds));
    setEndText(formatTimecode(c.endSeconds));
    setThumbFailed({ start: false, end: false });
  }

  function nudge(which: "start" | "end", delta: number) {
    const current = parseTimecode(which === "start" ? startText : endText) ?? 0;
    const next = Math.max(0, Math.min(durationSec || Infinity, current + delta));
    (which === "start" ? setStartText : setEndText)(formatTimecode(next));
    setThumbFailed((prev) => ({ ...prev, [which]: false }));
  }

  // Keyboard shortcuts for broadcast NLE speed ([ / ] Cut-In, , / . Cut-Out, Shift = ±1s, Cmd+S save, Esc close)
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if ((e.metaKey || e.ctrlKey) && e.key.toLowerCase() === "s") {
        e.preventDefault();
        if (!busy) void save();
        return;
      }
      const tag = (e.target as HTMLElement | null)?.tagName;
      if (tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT") {
        return;
      }
      if (e.key === "Escape") {
        onClose();
        return;
      }
      const step = e.shiftKey ? 1 : 0.1;
      if (e.key === "[" || e.key === "{") {
        e.preventDefault();
        nudge("start", -step);
      } else if (e.key === "]" || e.key === "}") {
        e.preventDefault();
        nudge("start", step);
      } else if (e.key === "," || e.key === "<") {
        e.preventDefault();
        nudge("end", -step);
      } else if (e.key === "." || e.key === ">") {
        e.preventDefault();
        nudge("end", step);
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  });

  function handleRulerClick(e: React.MouseEvent<HTMLDivElement>) {
    if (durationSec <= 0 || draggingHandle) return;
    const rect = e.currentTarget.getBoundingClientRect();
    const ratio = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
    const ts = Math.round(ratio * durationSec * 1000) / 1000;
    if (e.shiftKey) {
      setEndText(formatTimecode(ts));
      setThumbFailed((prev) => ({ ...prev, end: false }));
    } else {
      setStartText(formatTimecode(ts));
      setThumbFailed((prev) => ({ ...prev, start: false }));
    }
  }

  function updateHandleFromPointer(which: "start" | "end", clientX: number) {
    if (!rulerRef.current || durationSec <= 0) return;
    const rect = rulerRef.current.getBoundingClientRect();
    const ratio = Math.max(0, Math.min(1, (clientX - rect.left) / rect.width));
    let ts = Math.round(ratio * durationSec * 1000) / 1000;
    const curStart = parseTimecode(startText);
    const curEnd = parseTimecode(endText);

    if (which === "start") {
      if (curEnd !== null && curEnd > 0.2) {
        ts = Math.min(ts, Math.max(0, curEnd - 0.1));
      }
      setStartText(formatTimecode(ts));
      setThumbFailed((prev) => ({ ...prev, start: false }));
    } else {
      if (curStart !== null) {
        ts = Math.max(ts, Math.min(durationSec, curStart + 0.1));
      }
      setEndText(formatTimecode(ts));
      setThumbFailed((prev) => ({ ...prev, end: false }));
    }
  }

  function startDragHandle(which: "start" | "end", e: React.PointerEvent<HTMLDivElement>) {
    e.stopPropagation();
    e.preventDefault();
    e.currentTarget.setPointerCapture(e.pointerId);
    setDraggingHandle(which);
    updateHandleFromPointer(which, e.clientX);
  }

  function moveDragHandle(which: "start" | "end", e: React.PointerEvent<HTMLDivElement>) {
    if (draggingHandle !== which) return;
    e.stopPropagation();
    updateHandleFromPointer(which, e.clientX);
  }

  function endDragHandle(e: React.PointerEvent<HTMLDivElement>) {
    if (draggingHandle === null) return;
    e.stopPropagation();
    if (e.currentTarget.hasPointerCapture(e.pointerId)) {
      e.currentTarget.releasePointerCapture(e.pointerId);
    }
    setDraggingHandle(null);
  }

  async function save() {
    const s = parseTimecode(startText);
    const e = parseTimecode(endText);
    if (s === null || e === null || e <= s) {
      setMessage({
        tone: "error",
        text: "时间码格式无效，或结束时间不晚于开始时间。支持 mm:ss.fff、hh:mm:ss.fff 或纯秒数。"
      });
      return;
    }
    if (durationSec > 0 && e > durationSec + 0.01) {
      setMessage({ tone: "error", text: `结束时间超出视频总时长 ${formatTimecode(durationSec)}。` });
      return;
    }
    setBusy(true);
    try {
      await apiFetch(`/files/${mediaFileId}/segments`, {
        method: "PUT",
        body: JSON.stringify({ kind: activeKind, startSeconds: s, endSeconds: e })
      });
      await load();
      onChanged();
      setMessage({
        tone: "ok",
        text: `${KIND_LABELS[activeKind]} 已锁定为人工确认，并已强制下发到所有已启用的连接器。`
      });
    } catch (err) {
      setMessage({ tone: "error", text: err instanceof Error ? err.message : "保存失败" });
    } finally {
      setBusy(false);
    }
  }

  async function remove() {
    if (!window.confirm(`确定删除 ${KIND_LABELS[activeKind]} 并写入墓碑吗？\n写入墓碑后，后续自动分析将不再生成该类型片段。`)) {
      return;
    }
    setBusy(true);
    try {
      await apiFetch(`/files/${mediaFileId}/segments/${activeKind}`, { method: "DELETE" });
      await load();
      onChanged();
      setStartText("");
      setEndText("");
      setMessage({
        tone: "ok",
        text: `已删除 ${KIND_LABELS[activeKind]}，并写入墓碑：之后的自动分析不会再生成此片段。`
      });
    } catch (err) {
      setMessage({ tone: "error", text: err instanceof Error ? err.message : "删除失败" });
    } finally {
      setBusy(false);
    }
  }

  async function clearTombstone(kind: SegmentKind) {
    setBusy(true);
    try {
      await apiFetch(`/files/${mediaFileId}/tombstones/${kind}`, { method: "DELETE" });
      await load();
      onChanged();
      setMessage({ tone: "ok", text: `已撤销 ${KIND_LABELS[kind]} 墓碑，后续扫描可重新分析。` });
    } catch (err) {
      setMessage({ tone: "error", text: err instanceof Error ? err.message : "撤销墓碑失败" });
    } finally {
      setBusy(false);
    }
  }

  const previewStart = parseTimecode(startText);
  const previewEnd = parseTimecode(endText);
  const debouncedStart = useDebouncedValue(previewStart, 300);
  const debouncedEnd = useDebouncedValue(previewEnd, 300);
  const thumbBase = `${getApiBase()}/files/${mediaFileId}/thumbnail?t=`;

  const timelineSegments = useMemo(() => detail?.segments ?? [], [detail]);
  const spanSec =
    previewStart !== null && previewEnd !== null && previewEnd > previewStart ? previewEnd - previewStart : null;

  if (!detail) {
    return (
      <div className="cw-workbench">
        <Eyebrow tone="light">LOADING NLE WORKBENCH…</Eyebrow>
        {message && (
          <div className="mt-4">
            <Notice tone="error">{message.text}</Notice>
          </div>
        )}
      </div>
    );
  }

  return (
    <div className="cw-workbench">
      {/* Header */}
      <div className="flex items-start justify-between gap-4">
        <div className="min-w-0">
          <div className="flex items-center gap-2">
            <Scissors className="w-3.5 h-3.5" style={{ color: "var(--tn-accent)" }} />
            <Eyebrow tone="accent">BROADCAST NLE WORKBENCH · 帧级卡槽精修台</Eyebrow>
          </div>
          <div className="font-display text-[25px] text-white mt-1.5 truncate">
            {detail.series?.title ?? detail.file.seriesTitle ?? ""}{" "}
            {detail.file.seasonNumber != null && detail.file.episodeNumber != null && (
              <span className="font-mono-tech text-[16px]" style={{ color: "var(--tn-accent)" }}>
                S{String(detail.file.seasonNumber).padStart(2, "0")}E{String(detail.file.episodeNumber).padStart(2, "0")}
              </span>
            )}
          </div>
          <div className="text-[13.5px] text-slate-300 mt-0.5 truncate">{detail.file.title}</div>
          <div className="font-mono-tech text-[11px] text-slate-400 mt-1.5 flex flex-wrap items-center gap-2">
            <span>DURATION {formatTimecode(durationSec)}</span>
            {spanSec !== null && (
              <span
                className="px-2 py-0.5 rounded-[5px]"
                style={{ backgroundColor: "var(--tn-accent-soft)", color: "var(--tn-accent)" }}
              >
                SPAN {spanSec.toFixed(2)}s
              </span>
            )}
            <span className="truncate opacity-80">{detail.file.relativePath}</span>
          </div>
        </div>
        <button
          type="button"
          onClick={onClose}
          className="btn-nudge p-2"
          aria-label="关闭工作台"
        >
          <X className="w-4 h-4" />
        </button>
      </div>

      {/* Interactive Broadcast Timeline Ruler with Draggable Handles */}
      <div className="mt-6">
        <div className="flex items-center justify-between text-[10.5px] font-mono-tech text-slate-400 mb-1.5 gap-2 flex-wrap">
          <span>TIMELINE NOTCH RULER</span>
          <span>拖拽入/出点手柄 或 点击标尺定位 · 快捷键 [ ] 入点 / , . 出点 / Cmd+S 保存</span>
        </div>
        <div
          ref={rulerRef}
          onClick={handleRulerClick}
          className="relative h-[74px] rounded-[12px] border border-white/12 overflow-visible cursor-crosshair select-none touch-none"
          style={{ backgroundColor: "var(--tn-workbench-track)" }}
        >
          {/* Inner clipped layer for ticks and bars */}
          <div className="absolute inset-0 rounded-[12px] overflow-hidden">
            {/* Ruler tick marks */}
            {RULER_TICKS.map((pct) => (
              <div
                key={pct}
                className="absolute top-0 w-px pointer-events-none"
                style={{
                  left: `${pct}%`,
                  height: pct % 25 === 0 ? "14px" : "8px",
                  backgroundColor: pct % 25 === 0 ? "rgba(255,255,255,0.28)" : "rgba(255,255,255,0.12)"
                }}
              />
            ))}

            {timelineSegments.map((s) => {
              if (durationSec <= 0) return null;
              const left = (s.startSeconds / durationSec) * 100;
              const width = Math.max(0.8, ((s.endSeconds - s.startSeconds) / durationSec) * 100);
              const isActive = s.kind === activeKind;
              return (
                <button
                  key={s.segmentId}
                  type="button"
                  onClick={(ev) => {
                    ev.stopPropagation();
                    selectKind(s.kind);
                  }}
                  className="absolute top-4 bottom-2 rounded-[6px] cursor-pointer flex items-center justify-center overflow-hidden transition-all"
                  style={{
                    left: `${left}%`,
                    width: `${width}%`,
                    backgroundImage: isActive
                      ? "linear-gradient(115deg, var(--tn-accent), var(--tn-accent-2))"
                      : undefined,
                    backgroundColor: isActive ? undefined : "var(--tn-accent-soft)",
                    border: "1.5px solid var(--tn-accent)",
                    boxShadow: isActive ? "0 0 18px -4px var(--tn-accent-glow)" : undefined,
                    color: isActive ? "var(--tn-on-accent)" : "#ffffff"
                  }}
                  title={`${s.kind} ${formatTimecode(s.startSeconds)}–${formatTimecode(s.endSeconds)}`}
                >
                  <span className="font-mono-tech text-[10px] font-bold uppercase truncate px-1">{s.kind}</span>
                </button>
              );
            })}

            {durationSec > 0 && previewStart !== null && previewEnd !== null && previewEnd > previewStart && (
              <div
                className="absolute top-0 bottom-0 border-x-2 border-dashed border-white/80 pointer-events-none"
                style={{
                  left: `${(previewStart / durationSec) * 100}%`,
                  width: `${((previewEnd - previewStart) / durationSec) * 100}%`,
                  backgroundColor: "rgba(255,255,255,0.10)"
                }}
              />
            )}
          </div>

          {/* Draggable Cut-In Handle */}
          {durationSec > 0 && previewStart !== null && (
            <div
              role="slider"
              aria-label="拖拽调整入点时间"
              aria-valuemin={0}
              aria-valuemax={durationSec}
              aria-valuenow={previewStart}
              tabIndex={0}
              onClick={(e) => e.stopPropagation()}
              onKeyDown={(e) => {
                if (e.key === "ArrowLeft" || e.key === "ArrowRight") {
                  e.preventDefault();
                  nudge("start", (e.key === "ArrowRight" ? 1 : -1) * (e.shiftKey ? 1 : 0.1));
                }
              }}
              onPointerDown={(e) => startDragHandle("start", e)}
              onPointerMove={(e) => moveDragHandle("start", e)}
              onPointerUp={endDragHandle}
              onPointerCancel={endDragHandle}
              className="absolute top-[-4px] bottom-[-4px] w-[14px] -ml-[7px] z-20 cursor-ew-resize group flex flex-col items-center justify-between"
              style={{ left: `${Math.max(0, Math.min(100, (previewStart / durationSec) * 100))}%` }}
              title={`拖拽调整入点 (${formatTimecode(previewStart)})`}
            >
              <span
                className="px-1.5 py-0.5 -mt-6 rounded-[5px] font-mono-tech text-[9.5px] font-bold whitespace-nowrap pointer-events-none transition-opacity"
                style={{
                  backgroundColor: "var(--tn-accent)",
                  color: "var(--tn-on-accent)",
                  opacity: draggingHandle === "start" ? 1 : 0.85,
                  boxShadow: "0 4px 12px var(--tn-accent-glow)"
                }}
              >
                IN
              </span>
              <span
                className="w-[6px] flex-1 rounded-full my-0.5 transition-transform group-hover:scale-x-125"
                style={{
                  backgroundColor: "var(--tn-accent)",
                  border: "1.5px solid #ffffff",
                  boxShadow: "0 0 12px var(--tn-accent-glow)"
                }}
              />
            </div>
          )}

          {/* Draggable Cut-Out Handle */}
          {durationSec > 0 && previewEnd !== null && (
            <div
              role="slider"
              aria-label="拖拽调整出点时间"
              aria-valuemin={0}
              aria-valuemax={durationSec}
              aria-valuenow={previewEnd}
              tabIndex={0}
              onClick={(e) => e.stopPropagation()}
              onKeyDown={(e) => {
                if (e.key === "ArrowLeft" || e.key === "ArrowRight") {
                  e.preventDefault();
                  nudge("end", (e.key === "ArrowRight" ? 1 : -1) * (e.shiftKey ? 1 : 0.1));
                }
              }}
              onPointerDown={(e) => startDragHandle("end", e)}
              onPointerMove={(e) => moveDragHandle("end", e)}
              onPointerUp={endDragHandle}
              onPointerCancel={endDragHandle}
              className="absolute top-[-4px] bottom-[-4px] w-[14px] -ml-[7px] z-20 cursor-ew-resize group flex flex-col items-center justify-between"
              style={{ left: `${Math.max(0, Math.min(100, (previewEnd / durationSec) * 100))}%` }}
              title={`拖拽调整出点 (${formatTimecode(previewEnd)})`}
            >
              <span
                className="px-1.5 py-0.5 -mt-6 rounded-[5px] font-mono-tech text-[9.5px] font-bold whitespace-nowrap pointer-events-none transition-opacity"
                style={{
                  backgroundColor: "var(--tn-accent-2)",
                  color: "var(--tn-on-accent)",
                  opacity: draggingHandle === "end" ? 1 : 0.85,
                  boxShadow: "0 4px 12px var(--tn-accent-glow)"
                }}
              >
                OUT
              </span>
              <span
                className="w-[6px] flex-1 rounded-full my-0.5 transition-transform group-hover:scale-x-125"
                style={{
                  backgroundColor: "var(--tn-accent-2)",
                  border: "1.5px solid #ffffff",
                  boxShadow: "0 0 12px var(--tn-accent-glow)"
                }}
              />
            </div>
          )}
        </div>
        <div className="flex justify-between font-mono-tech text-[11px] text-slate-400 mt-1.5">
          <span>00:00.000</span>
          <span>{formatTimecode(durationSec * 0.25)}</span>
          <span>{formatTimecode(durationSec * 0.5)}</span>
          <span>{formatTimecode(durationSec * 0.75)}</span>
          <span>{formatTimecode(durationSec)}</span>
        </div>
      </div>

      {/* Kind Selector */}
      <div className="flex flex-wrap gap-2 mt-5">
        {ALL_KINDS.map((k) => {
          const has = detail.segments.some((s) => s.kind === k);
          return (
            <button key={k} type="button" onClick={() => selectKind(k)} className="cursor-pointer">
              <span className={`chip-accent font-mono-tech text-[11px] uppercase ${k === activeKind ? "chip-accent-active" : ""}`}>
                {k}
                {has && <Check className="w-3 h-3" />}
              </span>
            </button>
          );
        })}
      </div>

      {/* Dual Broadcast HUD Frame Monitors */}
      <div className="grid lg:grid-cols-2 gap-5 mt-5">
        {(["start", "end"] as const).map((which) => {
          const text = which === "start" ? startText : endText;
          const debouncedTs = which === "start" ? debouncedStart : debouncedEnd;
          const failed = thumbFailed[which];
          return (
            <div
              key={which}
              className="rounded-[14px] border border-white/12 p-4"
              style={{ backgroundColor: "var(--tn-workbench-track)" }}
            >
              <div className="flex items-center justify-between gap-2 flex-wrap">
                <Eyebrow tone="accent">{which === "start" ? "CUT IN · 入点" : "CUT OUT · 出点"}</Eyebrow>
                <div className="flex flex-wrap gap-1.5">
                  {[-5, -1, -0.1, 0.1, 1, 5].map((d) => (
                    <button
                      key={d}
                      type="button"
                      onClick={() => nudge(which, d)}
                      className="btn-nudge font-mono-tech"
                    >
                      {d > 0 ? `+${d}` : d}s
                    </button>
                  ))}
                </div>
              </div>
              <input
                value={text}
                onChange={(e) => {
                  (which === "start" ? setStartText : setEndText)(e.target.value);
                  setThumbFailed((prev) => ({ ...prev, [which]: false }));
                }}
                placeholder="mm:ss.fff"
                className="mt-2.5 w-full bg-transparent border-b border-white/15 focus:border-[var(--tn-accent)] outline-none font-mono-tech text-[28px] text-white py-1"
              />
              <div className="relative mt-3.5 rounded-[12px] overflow-hidden bg-black/70 border border-white/12 aspect-video flex items-center justify-center">
                {/* Corner HUD Timecode Badge */}
                <div className="absolute top-2.5 left-2.5 z-10 px-2 py-0.5 rounded-[6px] bg-black/70 backdrop-blur-md border border-white/15 font-mono-tech text-[10.5px] text-white">
                  {which === "start" ? "IN" : "OUT"} · {debouncedTs !== null ? formatTimecode(debouncedTs) : "--:--.---"}
                </div>
                <div
                  className="absolute top-2.5 right-2.5 z-10 px-2 py-0.5 rounded-[6px] bg-black/70 backdrop-blur-md border border-white/15 font-mono-tech text-[10px] uppercase"
                  style={{ color: "var(--tn-accent)" }}
                >
                  {activeKind}
                </div>

                {debouncedTs !== null && !failed ? (
                  // eslint-disable-next-line @next/next/no-img-element
                  <img
                    key={`${which}-${debouncedTs}`}
                    src={`${thumbBase}${debouncedTs}`}
                    alt={`${which} frame preview`}
                    className="w-full h-full object-cover"
                    onError={() => setThumbFailed((prev) => ({ ...prev, [which]: true }))}
                  />
                ) : (
                  <div className="flex flex-col items-center gap-1.5 text-slate-500 font-mono-tech text-[11px]">
                    <ImageOff className="w-5 h-5" />
                    <span>{failed ? "FFMPEG FRAME UNAVAILABLE" : "NO FRAME"}</span>
                  </div>
                )}
              </div>
            </div>
          );
        })}
      </div>

      {/* Actions */}
      <div className="flex flex-wrap items-center gap-3 mt-5">
        <button type="button" onClick={save} disabled={busy} className="btn-primary">
          <Check className="w-4 h-4" /> 保存并锁定为人工确认
        </button>
        {detail.segments.some((s) => s.kind === activeKind) && (
          <button type="button" onClick={remove} disabled={busy} className="btn-danger-ghost">
            <Trash2 className="w-4 h-4" /> 删除并写入墓碑
          </button>
        )}
      </div>

      {message && (
        <div className="mt-4">
          <Notice tone={message.tone}>{message.text}</Notice>
        </div>
      )}

      {/* Candidates */}
      <div className="mt-8">
        <Eyebrow tone="light">CANDIDATES · 各来源原始候选（点击采用）</Eyebrow>
        <div className="mt-2.5 divide-y divide-white/10 border-y border-white/10">
          {detail.candidates.length === 0 && (
            <div className="py-3.5 text-[13px] text-slate-400">本次分析没有保留候选记录。</div>
          )}
          {detail.candidates.map((c) => (
            <button
              key={c.candidateId}
              type="button"
              onClick={() => adoptCandidate(c)}
              className="w-full py-2.5 px-2.5 -mx-2.5 rounded-[8px] grid grid-cols-[100px_1fr_auto] gap-3 items-center text-left hover:bg-white/5 cursor-pointer"
            >
              <span className="font-mono-tech text-[11px] font-semibold uppercase" style={{ color: "var(--tn-accent)" }}>
                {c.kind}
              </span>
              <span className="font-mono-tech text-[11px] text-slate-200 uppercase truncate">
                {c.badge} · {(c.provenance.confidence * 100).toFixed(0)}%
                {c.provenance.restoredTailCap && <span className="text-emerald-300"> · 已还原 -5s 截尾</span>}
              </span>
              <span className="font-mono-tech text-[12px] text-slate-300">
                {formatTimecode(c.startSeconds)} – {formatTimecode(c.endSeconds)}
              </span>
            </button>
          ))}
        </div>
      </div>

      {/* Tombstones */}
      {detail.tombstones.length > 0 && (
        <div className="mt-6">
          <Eyebrow tone="light">TOMBSTONES · 已拒绝的片段类型（点击撤销）</Eyebrow>
          <div className="flex flex-wrap gap-2 mt-2.5">
            {detail.tombstones.map((t) => (
              <button
                key={t.kind}
                type="button"
                disabled={busy}
                onClick={() => clearTombstone(t.kind)}
                className="btn-nudge font-mono-tech uppercase px-3 py-1.5"
                title="点击撤销墓碑，允许自动分析重新生成"
              >
                {t.kind} · 撤销墓碑
              </button>
            ))}
          </div>
        </div>
      )}

      {/* Per-connector projection preview */}
      <div className="mt-8">
        <Eyebrow tone="light">PROJECTION PREVIEW · 各播放器差异化投射预览</Eyebrow>
        <div className="grid md:grid-cols-2 gap-3.5 mt-3">
          {detail.policyPreviews.length === 0 && (
            <div className="text-[13px] text-slate-400">尚未配置连接器。</div>
          )}
          {detail.policyPreviews.map((p) => (
            <div
              key={p.connectorId}
              className="rounded-[12px] border border-white/12 p-4"
              style={{ backgroundColor: "var(--tn-workbench-track)" }}
            >
              <div className="flex items-center justify-between gap-2">
                <span className="text-[14.5px] font-medium text-white">{p.name}</span>
                <ProviderBadge pluginId={p.pluginId} />
              </div>
              <div className="mt-3 space-y-1.5">
                {p.projected.length === 0 && (
                  <div className="font-mono-tech text-[11px] text-slate-400">按当前策略不下发任何片段</div>
                )}
                {p.projected.map((x, i) => (
                  <div key={i} className="flex items-center justify-between font-mono-tech text-[12px]">
                    <span className="uppercase" style={{ color: "var(--tn-accent)" }}>
                      {x.sourceKind}
                      {x.targetKindName.toLowerCase() !== x.sourceKind.toLowerCase() && (
                        <span className="text-white"> → {x.targetKindName}</span>
                      )}
                    </span>
                    <span className="text-slate-300">
                      {formatTimecode(x.startSeconds)}–{formatTimecode(x.endSeconds)}
                    </span>
                  </div>
                ))}
              </div>
            </div>
          ))}
        </div>
      </div>

      {/* Current canonical segments */}
      <div className="mt-8">
        <Eyebrow tone="light">CANONICAL · 库内无损原始时间轴</Eyebrow>
        <div className="flex flex-col gap-2 mt-2.5">
          {detail.segments.length === 0 && (
            <div className="text-[13px] text-slate-400">当前无权威时间轴片段。</div>
          )}
          {detail.segments.map((s) => (
            <div key={s.segmentId} className="flex flex-wrap items-center gap-3">
              <KindChip kind={s.kind} />
              <span className="font-mono-tech text-[13px] text-white">
                {formatTimecode(s.startSeconds)} – {formatTimecode(s.endSeconds)}
              </span>
              <ProvenanceBadge
                origin={s.provenance.originKind}
                label={s.badge}
                verification={s.provenance.verificationState}
              />
            </div>
          ))}
        </div>
      </div>
    </div>
  );
}
