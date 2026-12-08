"use client";

import React, { useCallback, useEffect, useState } from "react";
import { CheckCircle2, RefreshCw, ShieldCheck, Wrench, X } from "lucide-react";
import {
  apiFetch,
  ConnectorReconcileReportDto,
  formatTimecode,
  ReconcileItemStatus
} from "@/lib/api";
import { Eyebrow, StatusBadge } from "@/components/ui";
import { useToast } from "@/components/ToastProvider";

export interface ReconcileConnectorTarget {
  connectorId: string;
  name: string;
  pluginId: string;
}

const STATUS_META: Record<ReconcileItemStatus, { label: string; tone: "ok" | "warn" | "danger" | "muted" }> = {
  Synced: { label: "一致", tone: "ok" },
  Drifted: { label: "漂移", tone: "warn" },
  Missing: { label: "缺失", tone: "danger" },
  ExtraOnTarget: { label: "对端多余", tone: "warn" },
  UnresolvedTarget: { label: "未匹配", tone: "muted" },
  Failed: { label: "错误", tone: "danger" }
};

export function ReconcileModal({
  connector,
  onClose
}: {
  connector: ReconcileConnectorTarget | null;
  onClose: () => void;
}) {
  const { pushToast } = useToast();
  const [report, setReport] = useState<ConnectorReconcileReportDto | null>(null);
  const [loading, setLoading] = useState(false);
  const [running, setRunning] = useState(false);
  const [toleranceSec, setToleranceSec] = useState(1.0);
  const [onlyIssues, setOnlyIssues] = useState(true);

  const loadLatest = useCallback(async () => {
    if (!connector) return;
    setLoading(true);
    try {
      const res = await apiFetch<{ hasReport: boolean; report: ConnectorReconcileReportDto | null }>(
        `/connectors/${encodeURIComponent(connector.connectorId)}/reconcile/latest`
      );
      setReport(res.report ?? null);
    } catch {
      setReport(null);
    } finally {
      setLoading(false);
    }
  }, [connector]);

  useEffect(() => {
    if (connector) {
      void loadLatest();
    } else {
      setReport(null);
    }
  }, [connector, loadLatest]);

  if (!connector) return null;

  const runReconcile = async (autoRepair: boolean) => {
    setRunning(true);
    try {
      const res = await apiFetch<ConnectorReconcileReportDto>(
        `/connectors/${encodeURIComponent(connector.connectorId)}/reconcile`,
        {
          method: "POST",
          body: JSON.stringify({ autoRepair, toleranceSeconds: toleranceSec })
        }
      );
      setReport(res);
      const issues = res.driftedCount + res.missingCount + res.extraOnTargetCount + res.failedCount;
      pushToast(
        autoRepair
          ? `对账修复完成：修复 ${res.repairedCount} 集，当前一致 ${res.syncedCount}/${res.totalChecked}`
          : `回读对账完成：一致 ${res.syncedCount}/${res.totalChecked}${issues > 0 ? `，发现 ${issues} 项差异` : ""}`,
        issues > 0 ? "warn" : "ok",
        4000
      );
    } catch (err) {
      pushToast(`对账失败：${err instanceof Error ? err.message : String(err)}`, "error", 4000);
    } finally {
      setRunning(false);
    }
  };

  const visibleItems = (report?.items ?? []).filter((it) => !onlyIssues || it.status !== "Synced");
  const issueCount =
    (report?.driftedCount ?? 0) +
    (report?.missingCount ?? 0) +
    (report?.extraOnTargetCount ?? 0) +
    (report?.failedCount ?? 0);

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/60 backdrop-blur-sm"
      onClick={onClose}
      role="dialog"
      aria-modal="true"
      aria-label="播放器投递回读对账"
    >
      <div
        className="w-full max-w-[860px] max-h-[88vh] flex flex-col rounded-2xl overflow-hidden border"
        style={{
          backgroundColor: "var(--surface)",
          borderColor: "var(--line-strong)",
          boxShadow: "var(--shadow-3)"
        }}
        onClick={(e) => e.stopPropagation()}
      >
        <div
          className="px-6 py-4 flex items-start justify-between gap-4 shrink-0"
          style={{ borderBottom: "1px solid var(--line)" }}
        >
          <div>
            <div className="flex items-center gap-2">
              <ShieldCheck className="w-4 h-4" style={{ color: "var(--accent)" }} />
              <Eyebrow>DELIVERY RECONCILIATION · 回读对账与自动修复</Eyebrow>
            </div>
            <h2 className="font-display text-[20px] mt-1" style={{ color: "var(--ink)" }}>
              {connector.name}
            </h2>
            <p className="text-xs mt-1" style={{ color: "var(--ink-3)" }}>
              从目标播放器实时回读已写入片段，逐集比对生效策略后的期望时间码，定位篡改/漂移/漏写并一键修复。
            </p>
          </div>
          <button type="button" onClick={onClose} className="btn btn--icon" aria-label="关闭对账弹窗">
            <X className="w-4 h-4" />
          </button>
        </div>

        <div
          className="px-6 py-3 flex flex-wrap items-center justify-between gap-3 shrink-0"
          style={{ backgroundColor: "var(--surface-2)", borderBottom: "1px solid var(--line)" }}
        >
          <div className="flex flex-wrap items-center gap-3 text-xs">
            <label className="inline-flex items-center gap-1.5" style={{ color: "var(--ink-2)" }}>
              <span>时间容差</span>
              <input
                type="number"
                step="0.2"
                min={0.1}
                max={5}
                value={toleranceSec}
                onChange={(e) => setToleranceSec(Number(e.target.value) || 1.0)}
                className="input-cw font-mono-tech tabular-nums !w-20 !min-h-[32px] !py-1 !px-2.5 text-xs"
              />
              <span>秒</span>
            </label>
            <label className="inline-flex items-center gap-1.5 cursor-pointer" style={{ color: "var(--ink-2)" }}>
              <input
                type="checkbox"
                checked={onlyIssues}
                onChange={(e) => setOnlyIssues(e.target.checked)}
                className="h-3.5 w-3.5 accent-[var(--accent)]"
              />
              仅显示存在差异/异常项
            </label>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <button
              type="button"
              disabled={running}
              onClick={() => void runReconcile(false)}
              className="btn-ghost text-xs"
            >
              <RefreshCw className={`w-3.5 h-3.5 ${running ? "animate-spin" : ""}`} />
              {running ? "回读校验中…" : "仅回读校验"}
            </button>
            <button
              type="button"
              disabled={running}
              onClick={() => void runReconcile(true)}
              className="btn-primary text-xs"
            >
              <Wrench className="w-3.5 h-3.5" />
              对账并修复全部差异
            </button>
          </div>
        </div>

        <div className="p-6 overflow-y-auto space-y-4 flex-1">
          {loading ? (
            <div className="text-center py-8 text-sm" style={{ color: "var(--ink-3)" }}>
              正在读取最近对账记录…
            </div>
          ) : !report ? (
            <div className="text-center py-10 text-sm space-y-2" style={{ color: "var(--ink-3)" }}>
              <div>该连接器尚未执行过回读对账。</div>
              <div className="text-xs">点击上方「仅回读校验」即可无副作用比对目标端全部片段。</div>
            </div>
          ) : (
            <>
              <div className="grid grid-cols-3 sm:grid-cols-6 gap-2">
                {[
                  ["核验总计", String(report.totalChecked)],
                  ["一致", String(report.syncedCount)],
                  ["漂移", String(report.driftedCount)],
                  ["缺失", String(report.missingCount)],
                  ["多余", String(report.extraOnTargetCount)],
                  ["已修复", String(report.repairedCount)]
                ].map(([label, val]) => (
                  <div
                    key={label}
                    className="p-2.5 rounded-lg border"
                    style={{ backgroundColor: "var(--surface-2)", borderColor: "var(--line)" }}
                  >
                    <div className="text-[11px]" style={{ color: "var(--ink-3)" }}>{label}</div>
                    <div className="text-sm font-mono font-semibold mt-0.5" style={{ color: "var(--ink)" }}>
                      {val}
                    </div>
                  </div>
                ))}
              </div>

              <div className="flex items-center justify-between text-xs" style={{ color: "var(--ink-3)" }}>
                <span>上次检查：{new Date(report.checkedAtUtc).toLocaleString()}</span>
                {issueCount === 0 ? (
                  <span className="inline-flex items-center gap-1" style={{ color: "var(--ok)" }}>
                    <CheckCircle2 className="w-3.5 h-3.5" /> 对端完全一致
                  </span>
                ) : (
                  <span style={{ color: "var(--warn)" }}>共 {issueCount} 集存在差异或失败</span>
                )}
              </div>

              {visibleItems.length === 0 ? (
                <div className="text-center py-6 text-xs" style={{ color: "var(--ink-3)" }}>
                  当前筛选条件下无差异项。
                </div>
              ) : (
                <div className="space-y-2">
                  {visibleItems.slice(0, 100).map((it) => {
                    const meta = STATUS_META[it.status] ?? { label: it.status, tone: "muted" as const };
                    return (
                      <div
                        key={it.mediaFileId}
                        className="p-3 rounded-xl border space-y-2"
                        style={{ backgroundColor: "var(--surface-2)", borderColor: "var(--line)" }}
                      >
                        <div className="flex items-center justify-between gap-2">
                          <div className="min-w-0">
                            <div className="text-xs font-medium truncate" style={{ color: "var(--ink)" }}>
                              {it.seriesTitle ? `${it.seriesTitle} · ` : ""}
                              {it.seasonNumber != null && it.episodeNumber != null
                                ? `S${String(it.seasonNumber).padStart(2, "0")}E${String(it.episodeNumber).padStart(2, "0")} `
                                : ""}
                              {it.title}
                            </div>
                            {it.message && (
                              <div className="text-[11px] mt-0.5" style={{ color: "var(--ink-3)" }}>
                                {it.message}
                              </div>
                            )}
                          </div>
                          <div className="flex items-center gap-1.5 shrink-0">
                            {it.repaired && <StatusBadge tone="ok">已修复</StatusBadge>}
                            <StatusBadge tone={meta.tone}>{meta.label}</StatusBadge>
                          </div>
                        </div>

                        {it.diffs.length > 0 && (
                          <div className="grid grid-cols-1 sm:grid-cols-2 gap-1.5 pt-1">
                            {it.diffs.map((d, idx) => (
                              <div
                                key={`${d.targetKind}-${idx}`}
                                className="px-2.5 py-1.5 rounded-lg text-[11px] font-mono flex items-center justify-between gap-2"
                                style={{ backgroundColor: "var(--surface)", border: "1px solid var(--line)" }}
                              >
                                <span className="uppercase font-semibold">{d.targetKind}</span>
                                <span>
                                  期望{" "}
                                  {d.expectedStartSeconds != null && d.expectedEndSeconds != null
                                    ? `${formatTimecode(d.expectedStartSeconds)}–${formatTimecode(d.expectedEndSeconds)}`
                                    : "无"}{" "}
                                  / 实际{" "}
                                  {d.actualStartSeconds != null && d.actualEndSeconds != null
                                    ? `${formatTimecode(d.actualStartSeconds)}–${formatTimecode(d.actualEndSeconds)}`
                                    : "无"}
                                </span>
                              </div>
                            ))}
                          </div>
                        )}
                      </div>
                    );
                  })}
                </div>
              )}
            </>
          )}
        </div>
      </div>
    </div>
  );
}
