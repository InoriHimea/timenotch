"use client";

import React, { useState } from "react";
import { AlertTriangle, Check } from "lucide-react";
import { formatTimecode, SegmentDto, SegmentKind } from "@/lib/api";

export const SEGMENT_KIND_TOKENS: Record<
  SegmentKind,
  { color: string; fg: string; soft: string; line: string; short: string; zh: string }
> = {
  Intro: {
    color: "var(--k-intro)",
    fg: "var(--k-intro-fg)",
    soft: "var(--k-intro-soft)",
    line: "var(--k-intro-line)",
    short: "INTRO",
    zh: "片头"
  },
  Credits: {
    color: "var(--k-credits)",
    fg: "var(--k-credits-fg)",
    soft: "var(--k-credits-soft)",
    line: "var(--k-credits-line)",
    short: "CREDITS",
    zh: "片尾"
  },
  Recap: {
    color: "var(--k-recap)",
    fg: "var(--k-recap-fg)",
    soft: "var(--k-recap-soft)",
    line: "var(--k-recap-line)",
    short: "RECAP",
    zh: "前情"
  },
  Preview: {
    color: "var(--k-preview)",
    fg: "var(--k-preview-fg)",
    soft: "var(--k-preview-soft)",
    line: "var(--k-preview-line)",
    short: "PREVIEW",
    zh: "预告"
  },
  Commercial: {
    color: "var(--k-commercial)",
    fg: "var(--k-commercial-fg)",
    soft: "var(--k-commercial-soft)",
    line: "var(--k-commercial-line)",
    short: "AD",
    zh: "广告"
  }
};

export function SegmentRibbon({
  segments,
  durationMs,
  compact = false,
  onSelectSegment
}: {
  segments: SegmentDto[];
  durationMs: number;
  compact?: boolean;
  onSelectSegment?: (seg: SegmentDto) => void;
}) {
  const [hoveredId, setHoveredId] = useState<string | null>(null);
  const totalSec = durationMs > 0 ? durationMs / 1000 : 1440;
  const hovered = segments.find((s) => s.segmentId === hoveredId) ?? null;

  return (
    <div className="relative w-full">
      <div
        className="tn-ribbon-track"
        style={{ height: compact ? 6 : 8 }}
        role="img"
        aria-label={`时间轴片段分布，共 ${segments.length} 条片段`}
      >
        {/* Subtle quarter tick markers */}
        <span
          aria-hidden="true"
          className="absolute inset-y-0 left-1/4 w-px pointer-events-none"
          style={{ backgroundColor: "color-mix(in srgb, var(--ink) 10%, transparent)" }}
        />
        <span
          aria-hidden="true"
          className="absolute inset-y-0 left-1/2 w-px pointer-events-none"
          style={{ backgroundColor: "color-mix(in srgb, var(--ink) 12%, transparent)" }}
        />
        <span
          aria-hidden="true"
          className="absolute inset-y-0 left-3/4 w-px pointer-events-none"
          style={{ backgroundColor: "color-mix(in srgb, var(--ink) 10%, transparent)" }}
        />

        {segments.map((seg) => {
          const meta = SEGMENT_KIND_TOKENS[seg.kind] ?? SEGMENT_KIND_TOKENS.Intro;
          const startPct = Math.max(0, Math.min(98, (seg.startSeconds / totalSec) * 100));
          const rawWidthPct = ((seg.endSeconds - seg.startSeconds) / totalSec) * 100;
          const widthPct = Math.max(2.2, Math.min(100 - startPct, rawWidthPct));
          const state = seg.provenance.verificationState;
          const isConflict = state === "Conflicted";
          const isUnverified = state === "Unverified";
          const isVerified = state === "UserVerified";

          return (
            <span
              key={seg.segmentId}
              tabIndex={0}
              onMouseEnter={() => setHoveredId(seg.segmentId)}
              onMouseLeave={() => setHoveredId((prev) => (prev === seg.segmentId ? null : prev))}
              onFocus={() => setHoveredId(seg.segmentId)}
              onBlur={() => setHoveredId((prev) => (prev === seg.segmentId ? null : prev))}
              onClick={
                onSelectSegment
                  ? (ev) => {
                      ev.stopPropagation();
                      onSelectSegment(seg);
                    }
                  : undefined
              }
              className={`tn-ribbon-seg cursor-pointer ${
                isConflict ? "tn-ribbon-seg--conflict" : ""
              } ${isUnverified ? "tn-ribbon-seg--unverified" : ""}`}
              style={{
                left: `${startPct}%`,
                width: `${widthPct}%`,
                backgroundColor: isUnverified ? "transparent" : meta.color,
                color: meta.color
              }}
              aria-label={`${meta.short} ${formatTimecode(seg.startSeconds)} 到 ${formatTimecode(seg.endSeconds)}`}
            >
              {isVerified && !compact && (
                <span
                  aria-hidden="true"
                  className="absolute -top-2.5 right-0 w-3.5 h-3.5 rounded-full flex items-center justify-center"
                  style={{
                    backgroundColor: "var(--ok)",
                    color: "#ffffff",
                    boxShadow: "0 1px 2px rgba(0,0,0,0.25)"
                  }}
                >
                  <Check className="w-2.5 h-2.5" strokeWidth={3} />
                </span>
              )}
              {isConflict && !compact && (
                <span
                  aria-hidden="true"
                  className="absolute -top-2.5 right-0 w-3.5 h-3.5 rounded-full flex items-center justify-center"
                  style={{
                    backgroundColor: "var(--danger)",
                    color: "#ffffff",
                    boxShadow: "0 1px 2px rgba(0,0,0,0.25)"
                  }}
                >
                  <AlertTriangle className="w-2.5 h-2.5" strokeWidth={2.6} />
                </span>
              )}
            </span>
          );
        })}
      </div>

      {/* Hover / Focus Tooltip */}
      {hovered && (
        <div
          className="absolute left-0 -top-2 -translate-y-full z-20 pointer-events-none rounded-[9px] px-3 py-2 text-[11.5px] whitespace-nowrap"
          style={{
            backgroundColor: "var(--surface-3)",
            color: "#f4f4f6",
            border: "1px solid rgba(255,255,255,0.14)",
            boxShadow: "0 10px 24px -6px rgba(0,0,0,0.45)"
          }}
        >
          <div className="flex items-center gap-2">
            <span
              className="w-2 h-2 rounded-full"
              style={{ backgroundColor: SEGMENT_KIND_TOKENS[hovered.kind]?.color ?? "var(--accent)" }}
            />
            <span className="font-mono-tech font-semibold uppercase">
              {SEGMENT_KIND_TOKENS[hovered.kind]?.short} · {SEGMENT_KIND_TOKENS[hovered.kind]?.zh}
            </span>
            <span className="font-mono-tech text-[#c4cad8]">
              {formatTimecode(hovered.startSeconds)} → {formatTimecode(hovered.endSeconds)}
            </span>
            <span className="font-mono-tech text-[#959eb3]">
              ({Math.max(0, hovered.endSeconds - hovered.startSeconds).toFixed(1)}s)
            </span>
          </div>
          <div className="font-mono-tech text-[10.5px] mt-0.5 text-[#a1a9bc] flex items-center gap-2">
            <span>{hovered.badge}</span>
            <span>·</span>
            <span>
              {hovered.provenance.verificationState === "UserVerified"
                ? "人工锁定"
                : hovered.provenance.verificationState === "AutoConfirmed"
                  ? "多源一致"
                  : hovered.provenance.verificationState === "Conflicted"
                    ? "存在冲突"
                    : "待复核"}
            </span>
          </div>
        </div>
      )}
    </div>
  );
}
