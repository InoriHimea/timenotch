"use client";

import React, { useMemo, useState } from "react";
import { AlertTriangle, Check, Eye, GitCompareArrows, Scissors, SplitSquareHorizontal } from "lucide-react";
import { DoubleCreditsSkipStrategy, formatTimecode, SegmentKind } from "@/lib/api";
import type {
  ArbitrationSourceOptionDto,
  DoubleCreditsPlanDto,
  KindArbitrationAdvisoryDto
} from "@/components/workbench/types";

const STRATEGY_LABELS: Record<DoubleCreditsSkipStrategy, string> = {
  PromptManual: "提示人工仲裁",
  SkipBoth: "全跳过",
  SkipFirstOnly: "只跳过第一段",
  SkipSecondOnly: "只跳过第二段"
};

function formatSignedDelta(delta?: number | null): string | null {
  if (delta === null || delta === undefined || Math.abs(delta) < 0.5) return null;
  return `${delta > 0 ? "+" : ""}${delta.toFixed(1)}s`;
}

export function ArbitrationAndDoubleEdPanel({
  activeKind,
  advisory,
  globalDoubleCreditsStrategy,
  currentStartSeconds,
  currentEndSeconds,
  currentPlayheadSeconds,
  busy,
  onPreviewRange,
  onApplyAndLock
}: {
  activeKind: SegmentKind;
  advisory?: KindArbitrationAdvisoryDto | null;
  globalDoubleCreditsStrategy?: DoubleCreditsSkipStrategy;
  currentStartSeconds: number | null;
  currentEndSeconds: number | null;
  currentPlayheadSeconds: number;
  busy: boolean;
  onPreviewRange: (kind: SegmentKind, startSeconds: number, endSeconds: number, toastLabel: string) => void;
  onApplyAndLock: (kind: SegmentKind, startSeconds: number, endSeconds: number, toastLabel: string) => Promise<void>;
}) {
  const [manualSplitOpen, setManualSplitOpen] = useState(false);
  const [customSplitSec, setCustomSplitSec] = useState<number | null>(null);

  const detectedPlan = activeKind === "Credits" ? advisory?.doubleCreditsPlan ?? null : null;

  // Build effective Double-ED plan (either auto-detected with optional user-adjusted split point,
  // or manually split from the current Credits IN/OUT range).
  const effectiveDoublePlan = useMemo<DoubleCreditsPlanDto | null>(() => {
    if (activeKind !== "Credits") return null;

    if (detectedPlan) {
      if (
        customSplitSec !== null &&
        customSplitSec > detectedPlan.fullStartSeconds + 5 &&
        customSplitSec < detectedPlan.fullEndSeconds - 5
      ) {
        return {
          ...detectedPlan,
          part1EndSeconds: customSplitSec,
          part2StartSeconds: customSplitSec,
          splitPointSeconds: customSplitSec,
          splitEvidence: "manual:playhead"
        };
      }
      return detectedPlan;
    }

    if (
      manualSplitOpen &&
      currentStartSeconds !== null &&
      currentEndSeconds !== null &&
      currentEndSeconds - currentStartSeconds >= 20
    ) {
      const fallbackMid = (currentStartSeconds + currentEndSeconds) * 0.5;
      const split =
        customSplitSec !== null &&
        customSplitSec > currentStartSeconds + 5 &&
        customSplitSec < currentEndSeconds - 5
          ? customSplitSec
          : Math.round(fallbackMid * 1000) / 1000;
      return {
        part1StartSeconds: currentStartSeconds,
        part1EndSeconds: split,
        part2StartSeconds: split,
        part2EndSeconds: currentEndSeconds,
        fullStartSeconds: currentStartSeconds,
        fullEndSeconds: currentEndSeconds,
        splitPointSeconds: split,
        splitEvidence: customSplitSec !== null ? "manual:playhead" : "manual:midpoint",
        detectionSummary: "手动双 ED 分段模式：可将播放头定位到两段转场处点击「设为分界点」，再选择跳过方案。",
        part1SourceLabel: "第一段片尾",
        part2SourceLabel: "第二段片尾"
      };
    }

    return null;
  }, [activeKind, detectedPlan, manualSplitOpen, currentStartSeconds, currentEndSeconds, customSplitSec]);

  const showArbitrationCard = Boolean(
    advisory &&
      (advisory.needsManualArbitration ||
        advisory.hasCrossSourceMismatch ||
        advisory.credibleSources.length >= 2)
  );

  const canOpenManualSplit =
    activeKind === "Credits" &&
    !detectedPlan &&
    currentStartSeconds !== null &&
    currentEndSeconds !== null &&
    currentEndSeconds - currentStartSeconds >= 20;

  if (!showArbitrationCard && !effectiveDoublePlan && !canOpenManualSplit) {
    return null;
  }

  const setSplitFromPlayhead = () => {
    const startBound = effectiveDoublePlan?.fullStartSeconds ?? currentStartSeconds;
    const endBound = effectiveDoublePlan?.fullEndSeconds ?? currentEndSeconds;
    if (startBound === null || endBound === null) return;
    if (currentPlayheadSeconds <= startBound + 5 || currentPlayheadSeconds >= endBound - 5) {
      return;
    }
    setCustomSplitSec(Math.round(currentPlayheadSeconds * 1000) / 1000);
  };

  const doubleEdOptions = effectiveDoublePlan
    ? [
        {
          key: "both" as const,
          title: "全跳过",
          subtitle: "第一段 + 第二段一次跳过",
          start: effectiveDoublePlan.fullStartSeconds,
          end: effectiveDoublePlan.fullEndSeconds
        },
        {
          key: "part1" as const,
          title: "只跳过第一段",
          subtitle: "跳过前段，保留第二段",
          start: effectiveDoublePlan.part1StartSeconds,
          end: effectiveDoublePlan.part1EndSeconds
        },
        {
          key: "part2" as const,
          title: "只跳过第二段",
          subtitle: "保留第一段，跳过后段",
          start: effectiveDoublePlan.part2StartSeconds,
          end: effectiveDoublePlan.part2EndSeconds
        }
      ]
    : [];

  return (
    <div className="flex flex-col gap-3">
      {/* 1. Cross-source mismatch / Manual Arbitration Card */}
      {showArbitrationCard && advisory && (
        <div
          className="rounded-[11px] p-3 flex flex-col gap-2.5"
          style={{
            backgroundColor: advisory.needsManualArbitration
              ? "rgba(245, 158, 11, 0.09)"
              : "rgba(255, 255, 255, 0.035)",
            border: advisory.needsManualArbitration
              ? "1px solid rgba(245, 158, 11, 0.42)"
              : "1px solid rgba(255, 255, 255, 0.10)"
          }}
        >
          <div className="flex items-start justify-between gap-2">
            <div className="flex items-center gap-1.5 min-w-0">
              {advisory.needsManualArbitration ? (
                <AlertTriangle className="w-4 h-4 text-amber-400 shrink-0" />
              ) : (
                <GitCompareArrows className="w-4 h-4 text-cyan-300 shrink-0" />
              )}
              <span className="text-[12.5px] font-semibold text-white truncate">
                {advisory.needsManualArbitration
                  ? advisory.doubleCreditsPlan
                    ? "检测到双段式 ED · 建议人工仲裁"
                    : "多源不匹配 · 待人工仲裁"
                  : `可信参考源对比 (${advisory.credibleSources.length})`}
              </span>
            </div>
            {advisory.needsManualArbitration && (
              <span className="font-mono-tech text-[9.5px] px-1.5 py-0.5 rounded bg-amber-500/20 text-amber-200 border border-amber-400/35 shrink-0">
                CONFLICT
              </span>
            )}
          </div>

          {advisory.reasonSummary && (
            <p className="text-[11.5px] leading-relaxed text-slate-300">{advisory.reasonSummary}</p>
          )}

          {advisory.credibleSources.length > 0 && (
            <div className="flex flex-col gap-1.5">
              {advisory.credibleSources.map((src: ArbitrationSourceOptionDto) => {
                const ds = formatSignedDelta(src.deltaStartSeconds);
                const de = formatSignedDelta(src.deltaEndSeconds);
                return (
                  <div
                    key={src.candidateId}
                    className="rounded-[8px] px-2.5 py-2 flex flex-col gap-1.5"
                    style={{
                      backgroundColor: src.isCurrentWinner
                        ? "rgba(16, 185, 129, 0.10)"
                        : "rgba(0, 0, 0, 0.28)",
                      border: src.isCurrentWinner
                        ? "1px solid rgba(16, 185, 129, 0.35)"
                        : "1px solid rgba(255, 255, 255, 0.08)"
                    }}
                  >
                    <div className="flex items-center justify-between gap-2">
                      <div className="flex items-center gap-1.5 min-w-0">
                        <span className="text-[11.5px] font-medium text-white truncate">{src.displayName}</span>
                        {src.isCurrentWinner && (
                          <span className="font-mono-tech text-[9px] px-1 py-0.5 rounded bg-emerald-500/20 text-emerald-200 shrink-0">
                            当前生效
                          </span>
                        )}
                      </div>
                      <span className="font-mono-tech text-[10.5px] text-slate-400 shrink-0 tabular-nums">
                        {(src.confidence * 100).toFixed(0)}% · {src.durationSeconds.toFixed(0)}s
                      </span>
                    </div>

                    <div className="flex items-center justify-between gap-2 flex-wrap">
                      <div className="flex items-center gap-1.5 font-mono-tech text-[11px] text-slate-200 tabular-nums">
                        <span>
                          {formatTimecode(src.startSeconds)} – {formatTimecode(src.endSeconds)}
                        </span>
                        {!src.isCurrentWinner && (ds || de) && (
                          <span className="text-[10px] text-amber-300">
                            ({ds ? `起${ds}` : ""}
                            {ds && de ? " / " : ""}
                            {de ? `终${de}` : ""})
                          </span>
                        )}
                      </div>

                      <div className="flex items-center gap-1">
                        <button
                          type="button"
                          disabled={busy}
                          onClick={() =>
                            onPreviewRange(
                              src.kind,
                              src.startSeconds,
                              src.endSeconds,
                              `已预览 ${src.displayName} (${formatTimecode(src.startSeconds)}–${formatTimecode(src.endSeconds)})`
                            )
                          }
                          className="btn-nudge px-2 py-0.5 text-[10.5px] inline-flex items-center gap-1"
                        >
                          <Eye className="w-3 h-3" /> 预览
                        </button>
                        <button
                          type="button"
                          disabled={busy}
                          onClick={() =>
                            onApplyAndLock(
                              src.kind,
                              src.startSeconds,
                              src.endSeconds,
                              `已采纳 ${src.displayName} 并锁定为人工仲裁结果`
                            )
                          }
                          className="px-2 py-0.5 rounded-[6px] text-[10.5px] font-medium inline-flex items-center gap-1 cursor-pointer disabled:opacity-50"
                          style={{
                            backgroundColor: "var(--accent)",
                            color: "#ffffff"
                          }}
                        >
                          <Check className="w-3 h-3" /> 采纳并锁定
                        </button>
                      </div>
                    </div>
                  </div>
                );
              })}
            </div>
          )}
        </div>
      )}

      {/* 2. Double-ED Skip Strategy Card (auto-detected OR manual split toggle on Credits) */}
      {effectiveDoublePlan ? (
        <div
          className="rounded-[11px] p-3 flex flex-col gap-2.5"
          style={{
            backgroundColor: "rgba(56, 189, 248, 0.08)",
            border: "1px solid rgba(56, 189, 248, 0.34)"
          }}
        >
          <div className="flex items-center justify-between gap-2 flex-wrap">
            <div className="flex items-center gap-1.5">
              <SplitSquareHorizontal className="w-4 h-4 text-sky-300 shrink-0" />
              <span className="text-[12.5px] font-semibold text-white">双 ED 跳过方案</span>
            </div>
            <div className="flex items-center gap-1.5">
              {globalDoubleCreditsStrategy && (
                <span className="font-mono-tech text-[9.5px] px-1.5 py-0.5 rounded bg-white/8 text-slate-300">
                  全局默认：{STRATEGY_LABELS[globalDoubleCreditsStrategy]}
                </span>
              )}
              {!detectedPlan && (
                <button
                  type="button"
                  onClick={() => {
                    setManualSplitOpen(false);
                    setCustomSplitSec(null);
                  }}
                  className="font-mono-tech text-[10px] text-slate-400 hover:text-white cursor-pointer"
                >
                  收起
                </button>
              )}
            </div>
          </div>

          {/* 2-segment breakdown bar */}
          <div className="rounded-[8px] bg-black/35 border border-white/10 p-2 flex flex-col gap-1.5">
            <div className="grid grid-cols-2 gap-1.5 font-mono-tech text-[10.5px]">
              <div className="rounded-[6px] px-2 py-1 bg-amber-500/15 border border-amber-400/30 text-amber-100">
                <div className="text-[9.5px] text-amber-300/90">第一段 ({(effectiveDoublePlan.part1EndSeconds - effectiveDoublePlan.part1StartSeconds).toFixed(0)}s)</div>
                <div className="tabular-nums">
                  {formatTimecode(effectiveDoublePlan.part1StartSeconds)}–{formatTimecode(effectiveDoublePlan.part1EndSeconds)}
                </div>
              </div>
              <div className="rounded-[6px] px-2 py-1 bg-sky-500/15 border border-sky-400/30 text-sky-100">
                <div className="text-[9.5px] text-sky-300/90">第二段 ({(effectiveDoublePlan.part2EndSeconds - effectiveDoublePlan.part2StartSeconds).toFixed(0)}s)</div>
                <div className="tabular-nums">
                  {formatTimecode(effectiveDoublePlan.part2StartSeconds)}–{formatTimecode(effectiveDoublePlan.part2EndSeconds)}
                </div>
              </div>
            </div>
            <div className="flex items-center justify-between gap-2 text-[10.5px] text-slate-400">
              <span className="font-mono-tech truncate">
                分界点 {formatTimecode(effectiveDoublePlan.splitPointSeconds)} ({effectiveDoublePlan.splitEvidence})
              </span>
              <button
                type="button"
                disabled={
                  currentPlayheadSeconds <= effectiveDoublePlan.fullStartSeconds + 5 ||
                  currentPlayheadSeconds >= effectiveDoublePlan.fullEndSeconds - 5
                }
                onClick={setSplitFromPlayhead}
                title="将视频播放头移到两段片尾交界处后点击"
                className="btn-nudge px-2 py-0.5 text-[10px] inline-flex items-center gap-1 disabled:opacity-40 shrink-0"
              >
                <Scissors className="w-3 h-3" /> 播放头设为分界
              </button>
            </div>
          </div>

          {/* 3 Skip Mode Options */}
          <div className="flex flex-col gap-1.5">
            {doubleEdOptions.map((opt) => {
              const isCurrentRange =
                currentStartSeconds !== null &&
                currentEndSeconds !== null &&
                Math.abs(currentStartSeconds - opt.start) <= 1.0 &&
                Math.abs(currentEndSeconds - opt.end) <= 1.0;
              return (
                <div
                  key={opt.key}
                  className="rounded-[8px] px-2.5 py-2 flex items-center justify-between gap-2 flex-wrap"
                  style={{
                    backgroundColor: isCurrentRange ? "rgba(56, 189, 248, 0.16)" : "rgba(0, 0, 0, 0.28)",
                    border: isCurrentRange
                      ? "1px solid rgba(56, 189, 248, 0.5)"
                      : "1px solid rgba(255, 255, 255, 0.08)"
                  }}
                >
                  <div className="min-w-0">
                    <div className="flex items-center gap-1.5">
                      <span className="text-[12px] font-semibold text-white">{opt.title}</span>
                      <span className="font-mono-tech text-[10.5px] text-sky-200 tabular-nums">
                        {formatTimecode(opt.start)}–{formatTimecode(opt.end)} ({(opt.end - opt.start).toFixed(0)}s)
                      </span>
                    </div>
                    <div className="text-[10.5px] text-slate-400">{opt.subtitle}</div>
                  </div>
                  <div className="flex items-center gap-1 shrink-0">
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() =>
                        onPreviewRange(
                          "Credits",
                          opt.start,
                          opt.end,
                          `已预览双 ED 方案「${opt.title}」(${formatTimecode(opt.start)}–${formatTimecode(opt.end)})`
                        )
                      }
                      className="btn-nudge px-2 py-0.5 text-[10.5px]"
                    >
                      预览
                    </button>
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() =>
                        onApplyAndLock(
                          "Credits",
                          opt.start,
                          opt.end,
                          `已应用双 ED 方案「${opt.title}」并锁定下发`
                        )
                      }
                      className="px-2 py-0.5 rounded-[6px] text-[10.5px] font-medium cursor-pointer disabled:opacity-50"
                      style={{
                        backgroundColor: "var(--accent)",
                        color: "#ffffff"
                      }}
                    >
                      应用并锁定
                    </button>
                  </div>
                </div>
              );
            })}
          </div>
        </div>
      ) : (
        canOpenManualSplit && (
          <button
            type="button"
            onClick={() => setManualSplitOpen(true)}
            className="w-full py-1.5 px-3 rounded-[9px] border border-dashed border-sky-400/35 bg-sky-500/[0.06] hover:bg-sky-500/[0.12] text-[11.5px] text-sky-200 flex items-center justify-center gap-1.5 cursor-pointer transition-colors"
          >
            <SplitSquareHorizontal className="w-3.5 h-3.5" />
            <span>本集存在双段式片尾？点击按分界点拆分并选择跳过方案</span>
          </button>
        )
      )}
    </div>
  );
}
