"use client";

import React, { useMemo, useState } from "react";
import { AlertTriangle, Check, Film, Play, Sparkles } from "lucide-react";
import { getApiBase, SegmentKind, SeriesCatalogItemDto } from "@/lib/api";
import { SEGMENT_KIND_TOKENS } from "@/components/SegmentRibbon";

const POSTER_PALETTES = [
  ["#16213e", "#0f3460", "#14b8a6"],
  ["#1f1d36", "#3f3351", "#e94560"],
  ["#14213d", "#264653", "#f59e0b"],
  ["#1b1b2f", "#162447", "#6366f1"],
  ["#18222f", "#243b55", "#38bdf8"],
  ["#23192d", "#412a4d", "#fb7185"],
  ["#122620", "#1b4332", "#34d399"],
  ["#261c15", "#4a2c1d", "#fb923c"]
] as const;

const KIND_ORDER: SegmentKind[] = ["Recap", "Intro", "Credits", "Preview", "Commercial"];

function hashTitle(text: string): number {
  let h = 2166136261;
  for (let i = 0; i < text.length; i++) {
    h ^= text.charCodeAt(i);
    h = Math.imul(h, 16777619);
  }
  return Math.abs(h);
}

export function SeriesPosterFallback({
  title,
  originalTitle,
  year,
  isAnime,
  compact = false
}: {
  title: string;
  originalTitle?: string;
  year?: number;
  isAnime?: boolean;
  compact?: boolean;
}) {
  const [c1, c2, glow] = useMemo(() => {
    const idx = hashTitle(title) % POSTER_PALETTES.length;
    return POSTER_PALETTES[idx];
  }, [title]);

  return (
    <div
      className="absolute inset-0 flex flex-col justify-between p-3.5 select-none overflow-hidden"
      style={{
        background: `linear-gradient(155deg, ${c1} 0%, ${c2} 55%, #090c12 100%)`
      }}
    >
      {/* Ambient cinematic lens flare */}
      <div
        aria-hidden="true"
        className="absolute -top-10 -right-10 w-36 h-36 rounded-full blur-2xl opacity-35 pointer-events-none"
        style={{ backgroundColor: glow }}
      />
      <div
        aria-hidden="true"
        className="absolute -bottom-12 -left-10 w-32 h-32 rounded-full blur-2xl opacity-20 pointer-events-none"
        style={{ backgroundColor: glow }}
      />

      <div className="relative z-10 flex items-center justify-between pt-6">
        <span
          className="font-mono-tech text-[9.5px] uppercase tracking-[0.14em] px-1.5 py-0.5 rounded"
          style={{
            backgroundColor: "rgba(255,255,255,0.08)",
            border: "1px solid rgba(255,255,255,0.14)",
            color: "rgba(255,255,255,0.78)"
          }}
        >
          {isAnime ? "ANIME" : "SERIES"}
        </span>
        {year && (
          <span className="font-mono-tech text-[10px] text-white/60 tabular-nums">{year}</span>
        )}
      </div>

      <div className="relative z-10 my-auto py-2">
        <div
          className={`font-display text-white leading-tight line-clamp-3 ${
            compact ? "text-[14px]" : "text-[16px]"
          }`}
          style={{ textShadow: "0 2px 12px rgba(0,0,0,0.45)" }}
        >
          {title}
        </div>
        {originalTitle && originalTitle !== title && !compact && (
          <div className="text-[11px] text-white/60 mt-1 line-clamp-2 leading-snug">
            {originalTitle}
          </div>
        )}
      </div>

      <div className="relative z-10 flex items-center gap-1.5 text-white/45 font-mono-tech text-[9.5px] pb-3">
        <Film className="w-3 h-3 shrink-0" />
        <span className="truncate">TIMENOTCH</span>
      </div>
    </div>
  );
}

export function SeriesPosterCard({
  item,
  index = 0,
  artworkVersion = 0,
  onSelect
}: {
  item: SeriesCatalogItemDto;
  index?: number;
  artworkVersion?: number;
  onSelect: (seriesId: string) => void;
}) {
  const [imgFailed, setImgFailed] = useState(false);
  const [imgLoaded, setImgLoaded] = useState(false);

  const posterSrc = useMemo(() => {
    const base = getApiBase();
    const qs = artworkVersion > 0 ? `?v=${artworkVersion}` : "";
    return `${base}/series/${item.series.seriesId}/poster${qs}`;
  }, [item.series.seriesId, artworkVersion]);

  const activeKinds = useMemo(
    () => KIND_ORDER.filter((k) => (item.segmentKindCounts[k] ?? 0) > 0),
    [item.segmentKindCounts]
  );

  const hasConflict = item.conflictedSegmentCount > 0;
  const isFullVerified = item.allSegmentsVerified && item.allEpisodesCovered;

  // Tofa-style top-left status badge styling
  const scoreBadgeStyle: React.CSSProperties = hasConflict
    ? {
        backgroundColor: "rgba(225, 29, 72, 0.90)",
        color: "#ffffff",
        border: "1px solid rgba(255, 255, 255, 0.18)"
      }
    : item.coveragePercent === 100
      ? {
          backgroundColor: "rgba(16, 185, 129, 0.90)",
          color: "#032219",
          border: "1px solid rgba(255, 255, 255, 0.16)"
        }
      : item.coveragePercent > 0
        ? {
            backgroundColor: "rgba(217, 119, 6, 0.90)",
            color: "#ffffff",
            border: "1px solid rgba(255, 255, 255, 0.16)"
          }
        : {
            backgroundColor: "rgba(15, 23, 42, 0.80)",
            color: "#cbd5e1",
            border: "1px solid rgba(255, 255, 255, 0.14)"
          };

  return (
    <button
      type="button"
      onClick={() => onSelect(item.series.seriesId)}
      className="tn-poster-card tn-stagger group w-full"
      style={{ "--i": Math.min(index, 14) } as React.CSSProperties}
      aria-label={`查看剧集 ${item.series.title}`}
    >
      <div className="tn-poster-frame">
        {/* Fallback only rendered while loading or if poster image unavailable */}
        {(!imgLoaded || imgFailed) && (
          <SeriesPosterFallback
            title={item.series.title}
            originalTitle={item.series.originalTitle}
            year={item.series.year}
            isAnime={item.series.isAnime}
          />
        )}

        {!imgFailed && (
          // eslint-disable-next-line @next/next/no-img-element
          <img
            src={posterSrc}
            alt={item.series.title}
            loading={index < 12 ? "eager" : "lazy"}
            decoding={index < 12 ? "sync" : "async"}
            onLoad={() => setImgLoaded(true)}
            onError={() => setImgFailed(true)}
            className={`tn-poster-img absolute inset-0 z-[2] ${imgLoaded ? "opacity-100" : "opacity-0"}`}
          />
        )}

        {/* Top-left Tofa-style coverage / conflict badge */}
        <div
          className="absolute top-2 left-2 z-10 inline-flex items-center gap-1 rounded-[6px] px-1.5 py-0.5 font-mono-tech text-[10.5px] font-bold tabular-nums shadow-sm backdrop-blur-sm"
          style={scoreBadgeStyle}
          title={
            hasConflict
              ? `存在 ${item.conflictedSegmentCount} 处时间轴冲突待复核`
              : `已覆盖 ${item.coveredEpisodeCount}/${item.episodeCount} 集（${item.coveragePercent}%）`
          }
        >
          {hasConflict ? (
            <>
              <AlertTriangle className="w-3 h-3" />
              <span>{item.conflictedSegmentCount}</span>
            </>
          ) : (
            <span>{item.coveragePercent}%</span>
          )}
        </div>

        {/* Top-right Tofa-style episode count or verified checkmark */}
        <div
          className="absolute top-2 right-2 z-10 min-w-[22px] h-[22px] px-1.5 rounded-[6px] inline-flex items-center justify-center font-mono-tech text-[10.5px] font-bold tabular-nums shadow-sm backdrop-blur-md"
          style={
            isFullVerified
              ? {
                  backgroundColor: "var(--accent)",
                  color: "var(--on-accent)"
                }
              : {
                  backgroundColor: "rgba(10, 14, 22, 0.78)",
                  color: "#f3f5f8",
                  border: "1px solid rgba(255, 255, 255, 0.16)"
                }
          }
          title={
            isFullVerified
              ? `全部 ${item.episodeCount} 集 · ${item.totalSegmentCount} 条片段已人工确认`
              : `共 ${item.episodeCount} 集 · ${item.totalSegmentCount} 条片段`
          }
        >
          {isFullVerified ? <Check className="w-3 h-3" strokeWidth={3} /> : item.episodeCount}
        </div>

        {/* Bottom micro segment-kind indicator strip (always visible at bottom of poster) */}
        <div
          className="absolute inset-x-0 bottom-0 z-10 px-2 pb-2 pt-7 flex flex-col gap-1 pointer-events-none"
          style={{
            background: "linear-gradient(180deg, transparent 0%, rgba(6, 9, 15, 0.86) 100%)"
          }}
        >
          {activeKinds.length > 0 && (
            <div className="flex items-center gap-1">
              {activeKinds.map((k) => {
                const tok = SEGMENT_KIND_TOKENS[k];
                return (
                  <span
                    key={k}
                    className="h-[3.5px] flex-1 rounded-full"
                    style={{ backgroundColor: tok.color }}
                    title={`${tok.zh}: ${item.segmentKindCounts[k]} 条`}
                  />
                );
              })}
            </div>
          )}
        </div>

        {/* Hover Cinematic Quick Overlay */}
        <div className="tn-poster-hover-overlay z-20 flex flex-col justify-end p-2.5">
          <div className="flex flex-wrap gap-1 mb-2">
            {activeKinds.slice(0, 3).map((k) => {
              const tok = SEGMENT_KIND_TOKENS[k];
              return (
                <span
                  key={k}
                  className="font-mono-tech text-[9.5px] font-semibold uppercase px-1.5 py-0.5 rounded bg-black/65 text-white border border-white/15"
                >
                  {tok.short} {item.segmentKindCounts[k]}
                </span>
              );
            })}
          </div>
          <div
            className="w-full py-1.5 px-2.5 rounded-[8px] flex items-center justify-center gap-1.5 text-[11.5px] font-semibold shadow-md"
            style={{
              backgroundColor: "var(--accent)",
              color: "var(--on-accent)"
            }}
          >
            <Play className="w-3 h-3 fill-current" />
            <span>查看片段与播放</span>
          </div>
        </div>
      </div>

      {/* Tofa-style crisp title + metadata underneath poster */}
      <div className="px-0.5 min-w-0">
        <div
          className="text-[13px] font-semibold leading-[1.35] line-clamp-2 transition-colors group-hover:text-[var(--accent-text)]"
          style={{ color: "var(--ink)" }}
        >
          {item.series.title}
        </div>
        <div className="flex items-center justify-between gap-1.5 mt-1 font-mono-tech text-[11px]" style={{ color: "var(--ink-3)" }}>
          <span className="truncate tabular-nums">
            {item.series.year ?? "—"} · {item.episodeCount} 集
          </span>
          {item.verifiedSegmentCount > 0 && (
            <span
              className="inline-flex items-center gap-0.5 shrink-0"
              style={{ color: "var(--accent-text)" }}
              title={`已人工确认 ${item.verifiedSegmentCount} 条片段`}
            >
              <Sparkles className="w-2.5 h-2.5" />
              {item.verifiedSegmentCount}
            </span>
          )}
        </div>
      </div>
    </button>
  );
}
