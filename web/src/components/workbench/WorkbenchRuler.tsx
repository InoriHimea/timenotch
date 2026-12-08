"use client";

import React from "react";
import { formatTimecode, SegmentDto, SegmentKind } from "@/lib/api";
import { SEGMENT_KIND_TOKENS } from "@/components/SegmentRibbon";

const RULER_TICKS = Array.from({ length: 21 }, (_, i) => i * 5);

export function WorkbenchRuler({
  rulerRef,
  rulerPlayedFillRef,
  rulerPlayheadRef,
  rulerPlayheadLabelRef,
  durationSec,
  currentTimeSec,
  activeKind,
  timelineSegments,
  previewStart,
  previewEnd,
  hoverTime,
  scrubbingBar,
  onSetHoverTimeNull,
  onStartScrub,
  onMoveScrub,
  onEndScrub,
  onSelectKindAndSeek,
  onNudge,
  onStartDragHandle,
  onMoveDragHandle,
  onEndDragHandle
}: {
  rulerRef: React.RefObject<HTMLDivElement | null>;
  rulerPlayedFillRef: React.RefObject<HTMLDivElement | null>;
  rulerPlayheadRef: React.RefObject<HTMLDivElement | null>;
  rulerPlayheadLabelRef: React.RefObject<HTMLSpanElement | null>;
  durationSec: number;
  currentTimeSec: number;
  activeKind: SegmentKind;
  timelineSegments: SegmentDto[];
  previewStart: number | null;
  previewEnd: number | null;
  hoverTime: { source: "video" | "ruler"; sec: number; pct: number } | null;
  scrubbingBar: "video" | "ruler" | null;
  onSetHoverTimeNull: () => void;
  onStartScrub: (e: React.PointerEvent<HTMLDivElement>) => void;
  onMoveScrub: (e: React.PointerEvent<HTMLDivElement>) => void;
  onEndScrub: (e: React.PointerEvent<HTMLDivElement>) => void;
  onSelectKindAndSeek: (kind: SegmentKind, startSeconds: number) => void;
  onNudge: (which: "start" | "end", delta: number) => void;
  onStartDragHandle: (which: "start" | "end", e: React.PointerEvent<HTMLDivElement>) => void;
  onMoveDragHandle: (which: "start" | "end", e: React.PointerEvent<HTMLDivElement>) => void;
  onEndDragHandle: (e: React.PointerEvent<HTMLDivElement>) => void;
}) {
  const inPct =
    durationSec > 0 && previewStart !== null
      ? Math.max(0, Math.min(100, (previewStart / durationSec) * 100))
      : null;
  const outPct =
    durationSec > 0 && previewEnd !== null
      ? Math.max(0, Math.min(100, (previewEnd / durationSec) * 100))
      : null;
  const handlesCrowded = inPct !== null && outPct !== null && Math.abs(outPct - inPct) < 7.5;
  const inLabelShiftClass = !handlesCrowded
    ? ""
    : inPct! < 4
      ? "translate-x-1"
      : outPct! > 96
        ? "-translate-x-5"
        : "-translate-x-2.5";
  const outLabelShiftClass = !handlesCrowded
    ? ""
    : inPct! < 4
      ? "translate-x-5"
      : outPct! > 96
        ? "-translate-x-1"
        : "translate-x-2.5";

  return (
    <div className="pt-1">
      <div className="flex items-center justify-between text-[10.5px] font-mono-tech text-slate-400 mb-5 gap-2 flex-wrap">
        <span>TIMELINE NOTCH RULER</span>
        <span>点击标尺跳转播放 · 拖拽 IN/OUT 手柄微调 · 快捷键 Space / I / O / [ ] / , . / Cmd+Z / Cmd+S</span>
      </div>

      <div
        ref={rulerRef}
        onPointerDown={onStartScrub}
        onPointerMove={onMoveScrub}
        onPointerUp={onEndScrub}
        onPointerCancel={onEndScrub}
        onPointerLeave={() => {
          if (scrubbingBar !== "ruler") onSetHoverTimeNull();
        }}
        className="relative h-[68px] rounded-[11px] border border-white/12 overflow-visible cursor-pointer select-none touch-none"
        style={{ backgroundColor: "var(--tn-workbench-track)" }}
      >
        {/* Inner clipped layer */}
        <div className="absolute inset-0 rounded-[11px] overflow-hidden">
          {durationSec > 0 && (
            <div
              ref={rulerPlayedFillRef}
              aria-hidden="true"
              className="absolute inset-y-0 left-0 pointer-events-none"
              style={{
                width: `${Math.max(0, Math.min(100, (currentTimeSec / durationSec) * 100))}%`,
                background: "linear-gradient(90deg, rgba(255,77,109,0.06), rgba(255,77,109,0.16))"
              }}
            />
          )}
          {RULER_TICKS.map((pct) => (
            <div
              key={pct}
              className="absolute top-0 w-px pointer-events-none"
              style={{
                left: `${pct}%`,
                height: pct % 25 === 0 ? "13px" : "7px",
                backgroundColor: pct % 25 === 0 ? "rgba(255,255,255,0.28)" : "rgba(255,255,255,0.12)"
              }}
            />
          ))}

          {timelineSegments.map((s) => {
            if (durationSec <= 0) return null;
            const left = (s.startSeconds / durationSec) * 100;
            const width = Math.max(0.9, ((s.endSeconds - s.startSeconds) / durationSec) * 100);
            const isActive = s.kind === activeKind;
            const meta = SEGMENT_KIND_TOKENS[s.kind] ?? SEGMENT_KIND_TOKENS.Intro;
            return (
              <button
                key={s.segmentId}
                type="button"
                onPointerDown={(ev) => ev.stopPropagation()}
                onClick={(ev) => {
                  ev.stopPropagation();
                  onSelectKindAndSeek(s.kind, s.startSeconds);
                }}
                className="absolute top-3.5 bottom-2 rounded-[6px] cursor-pointer flex items-center justify-center overflow-hidden transition-all"
                style={{
                  left: `${left}%`,
                  width: `${width}%`,
                  backgroundColor: isActive ? meta.color : `color-mix(in srgb, ${meta.color} 30%, transparent)`,
                  border: `1px solid ${meta.color}`,
                  color: "#ffffff"
                }}
                title={`${meta.zh} ${formatTimecode(s.startSeconds)}–${formatTimecode(s.endSeconds)}（点击定位播放）`}
              >
                <span className="font-mono-tech text-[10.5px] font-bold uppercase truncate px-1">{meta.short}</span>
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

        {/* Hover crosshair + timecode preview */}
        {hoverTime?.source === "ruler" && (
          <div
            aria-hidden="true"
            className="absolute top-0 bottom-0 w-px bg-white/40 z-25 pointer-events-none"
            style={{ left: `${hoverTime.pct}%` }}
          >
            <span className="absolute -top-6 -translate-x-1/2 px-1.5 py-0.5 rounded-[4px] bg-black/90 border border-white/20 font-mono-tech text-[10px] text-slate-200 tabular-nums whitespace-nowrap">
              {formatTimecode(hoverTime.sec)}
            </span>
          </div>
        )}

        {/* High-Visibility Live Video Playhead Indicator (z-30, ABOVE IN/OUT handles, 60 FPS ref-driven) */}
        {durationSec > 0 && (
          <div
            ref={rulerPlayheadRef}
            aria-hidden="true"
            className="absolute -top-2 -bottom-1 w-[2.5px] -ml-[1.25px] z-30 pointer-events-none flex flex-col items-center"
            style={{
              left: `${Math.max(0, Math.min(100, (currentTimeSec / durationSec) * 100))}%`
            }}
          >
            <span
              className="w-0 h-0 -mt-0.5 shrink-0"
              style={{
                borderLeft: "6px solid transparent",
                borderRight: "6px solid transparent",
                borderTop: "8px solid #ff4d6d",
                filter: "drop-shadow(0 0 4px rgba(255,77,109,0.95))"
              }}
            />
            <span
              className="w-[2.5px] flex-1 rounded-full"
              style={{
                backgroundColor: "#ff4d6d",
                boxShadow: "0 0 10px rgba(255,77,109,0.95)"
              }}
            />
            <span
              ref={rulerPlayheadLabelRef}
              className="px-1.5 py-0.5 mt-0.5 rounded-[4px] bg-[#ff4d6d] text-white font-mono-tech text-[9.5px] font-bold tabular-nums whitespace-nowrap shadow-md"
            >
              {formatTimecode(currentTimeSec)}
            </span>
          </div>
        )}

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
                onNudge("start", (e.key === "ArrowRight" ? 1 : -1) * (e.shiftKey ? 1 : 0.1));
              }
            }}
            onPointerDown={(e) => onStartDragHandle("start", e)}
            onPointerMove={(e) => onMoveDragHandle("start", e)}
            onPointerUp={onEndDragHandle}
            onPointerCancel={onEndDragHandle}
            className="absolute top-[-4px] bottom-[-4px] w-[14px] -ml-[7px] z-20 cursor-ew-resize group flex flex-col items-center justify-between"
            style={{ left: `${Math.max(0, Math.min(100, (previewStart / durationSec) * 100))}%` }}
            title={`拖拽调整入点 (${formatTimecode(previewStart)})`}
          >
            <span
              className={`px-1.5 py-0.5 -mt-5 rounded-[5px] font-mono-tech text-[10px] font-bold whitespace-nowrap pointer-events-none transition-transform ${inLabelShiftClass}`}
              style={{ backgroundColor: "var(--accent)", color: "var(--on-accent)" }}
            >
              IN
            </span>
            <span
              className="w-[5px] flex-1 rounded-full my-0.5 transition-transform group-hover:scale-x-125"
              style={{ backgroundColor: "var(--accent)", border: "1px solid #ffffff" }}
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
                onNudge("end", (e.key === "ArrowRight" ? 1 : -1) * (e.shiftKey ? 1 : 0.1));
              }
            }}
            onPointerDown={(e) => onStartDragHandle("end", e)}
            onPointerMove={(e) => onMoveDragHandle("end", e)}
            onPointerUp={onEndDragHandle}
            onPointerCancel={onEndDragHandle}
            className="absolute top-[-4px] bottom-[-4px] w-[14px] -ml-[7px] z-20 cursor-ew-resize group flex flex-col items-center justify-between"
            style={{ left: `${Math.max(0, Math.min(100, (previewEnd / durationSec) * 100))}%` }}
            title={`拖拽调整出点 (${formatTimecode(previewEnd)})`}
          >
            <span
              className={`px-1.5 py-0.5 -mt-5 rounded-[5px] font-mono-tech text-[10px] font-bold whitespace-nowrap pointer-events-none transition-transform ${outLabelShiftClass}`}
              style={{ backgroundColor: "var(--accent-2)", color: "var(--on-accent)" }}
            >
              OUT
            </span>
            <span
              className="w-[5px] flex-1 rounded-full my-0.5 transition-transform group-hover:scale-x-125"
              style={{ backgroundColor: "var(--accent-2)", border: "1px solid #ffffff" }}
            />
          </div>
        )}
      </div>

      <div className="flex justify-between font-mono-tech text-[10.5px] text-slate-400 mt-5 tabular-nums">
        <span>00:00.000</span>
        <span>{formatTimecode(durationSec * 0.25)}</span>
        <span>{formatTimecode(durationSec * 0.5)}</span>
        <span>{formatTimecode(durationSec * 0.75)}</span>
        <span>{formatTimecode(durationSec)}</span>
      </div>
    </div>
  );
}
