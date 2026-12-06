"use client";

import React, { useEffect, useMemo, useState } from "react";
import { createPortal } from "react-dom";
import {
  AlertTriangle,
  CheckCircle2,
  FolderSearch,
  HardDrive,
  Layers,
  Play,
  Radio,
  RefreshCw,
  ShieldCheck,
  Sparkles,
  X
} from "lucide-react";
import {
  apiFetch,
  BackgroundJobSnapshot,
  IngestStatusSnapshotDto,
  notifyJobStarted,
  ScanExecutionMode,
  ScanScopeKind,
  ScanTriggerRequest,
  SeriesCatalogItemDto
} from "@/lib/api";
import { useToast } from "@/components/ToastProvider";

interface MountOption {
  mountId: string;
  name: string;
  kind: string;
  localMountPath: string;
  enabled: boolean;
}

interface ScopedScanModalProps {
  open: boolean;
  preset?: Partial<ScanTriggerRequest>;
  onClose: () => void;
}

export function ScopedScanModal({ open, preset, onClose }: ScopedScanModalProps) {
  const { pushToast } = useToast();
  const [mounts, setMounts] = useState<MountOption[]>([]);
  const [catalog, setCatalog] = useState<SeriesCatalogItemDto[]>([]);
  const [ingest, setIngest] = useState<IngestStatusSnapshotDto | null>(null);

  const [scope, setScope] = useState<ScanScopeKind>("AllMounts");
  const [mode, setMode] = useState<ScanExecutionMode>("Incremental");
  const [mountId, setMountId] = useState<string>("");
  const [seriesId, setSeriesId] = useState<string>("");
  const [seasonNumber, setSeasonNumber] = useState<string>("");
  const [pathPrefix, setPathPrefix] = useState<string>("");
  const [importEdlSeeds, setImportEdlSeeds] = useState(true);
  const [queryCommunity, setQueryCommunity] = useState(true);
  const [projectAfterScan, setProjectAfterScan] = useState(true);
  const [preserveManual, setPreserveManual] = useState(true);
  const [confirmWipeManual, setConfirmWipeManual] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [mounted, setMounted] = useState(false);

  useEffect(() => {
    setMounted(true);
  }, []);

  useEffect(() => {
    if (!open) return;
    setScope(preset?.scope ?? (preset?.seriesId ? (preset.seasonNumber !== undefined ? "Season" : "Series") : preset?.mountId ? "Mount" : "AllMounts"));
    setMode(preset?.mode ?? "Incremental");
    setMountId(preset?.mountId ?? "");
    setSeriesId(preset?.seriesId ?? "");
    setSeasonNumber(preset?.seasonNumber !== undefined ? String(preset.seasonNumber) : "");
    setPathPrefix(preset?.pathPrefix ?? "");
    setImportEdlSeeds(preset?.importEdlSeeds ?? true);
    setQueryCommunity(preset?.queryCommunity ?? true);
    setProjectAfterScan(preset?.projectAfterScan ?? true);
    setPreserveManual(preset?.preserveManualSegments ?? true);
    setConfirmWipeManual(false);

    Promise.all([
      apiFetch<MountOption[]>("/mounts").catch(() => []),
      apiFetch<SeriesCatalogItemDto[]>("/series/catalog").catch(() => []),
      apiFetch<IngestStatusSnapshotDto>("/ingest/status").catch(() => null)
    ]).then(([mList, sList, ing]) => {
      setMounts(mList);
      setCatalog(sList);
      setIngest(ing);
      if (!preset?.mountId && mList.length > 0) {
        setMountId(mList[0].mountId);
      }
      if (!preset?.seriesId && sList.length > 0) {
        setSeriesId(sList[0].series.seriesId);
      }
    });
  }, [open, preset]);

  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") onClose();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [open, onClose]);

  const selectedSeries = useMemo(
    () => catalog.find((c) => c.series.seriesId === seriesId) ?? null,
    [catalog, seriesId]
  );

  useEffect(() => {
    if (scope === "Season" && selectedSeries && selectedSeries.seasonNumbers.length > 0) {
      if (!seasonNumber || !selectedSeries.seasonNumbers.includes(Number(seasonNumber))) {
        setSeasonNumber(String(selectedSeries.seasonNumbers[0]));
      }
    }
  }, [scope, selectedSeries, seasonNumber]);

  const needsManualWipeConfirm = mode === "RebuildAll" && !preserveManual;

  async function handleStart() {
    if (needsManualWipeConfirm && !confirmWipeManual) {
      pushToast("请先勾选二次确认，允许清除人工核验片段与墓碑锁。", "warn");
      return;
    }

    const payload: ScanTriggerRequest = {
      scope,
      mode,
      mountId: scope === "Mount" ? mountId || undefined : undefined,
      seriesId: scope === "Series" || scope === "Season" ? seriesId || undefined : undefined,
      seasonNumber: scope === "Season" && seasonNumber !== "" ? Number(seasonNumber) : undefined,
      pathPrefix: scope === "PathPrefix" ? pathPrefix.trim() || undefined : undefined,
      importEdlSeeds,
      queryCommunity,
      projectAfterScan,
      preserveManualSegments: mode === "RebuildAll" ? preserveManual : true
    };

    if (scope === "Mount" && !payload.mountId) {
      pushToast("请选择目标存储挂载。", "warn");
      return;
    }
    if ((scope === "Series" || scope === "Season") && !payload.seriesId) {
      pushToast("请选择目标剧集。", "warn");
      return;
    }
    if (scope === "PathPrefix" && !payload.pathPrefix) {
      pushToast("请输入要扫描的目录路径。", "warn");
      return;
    }

    setSubmitting(true);
    try {
      const job = await apiFetch<BackgroundJobSnapshot>("/jobs/scan", {
        method: "POST",
        body: JSON.stringify(payload)
      });
      notifyJobStarted(job);
      pushToast(`已启动：${job.label}`, "info");
      onClose();
    } catch (e) {
      pushToast(`启动失败：${e instanceof Error ? e.message : "请检查配置"}`, "error");
    } finally {
      setSubmitting(false);
    }
  }

  if (!open || !mounted) return null;

  return createPortal(
    <div
      className="fixed inset-0 z-50 flex items-center justify-center p-4"
      style={{ backgroundColor: "rgba(5, 8, 14, 0.72)", backdropFilter: "blur(6px)" }}
      onClick={onClose}
    >
      <div
        role="dialog"
        aria-modal="true"
        aria-label="首次扫描与指定范围重建"
        className="w-full max-w-[660px] max-h-[90vh] overflow-y-auto rounded-[16px] flex flex-col"
        style={{
          backgroundColor: "var(--surface)",
          border: "1px solid var(--line-strong)",
          boxShadow: "var(--shadow-3)"
        }}
        onClick={(e) => e.stopPropagation()}
      >
        {/* Header */}
        <div
          className="px-5 py-4 flex items-center justify-between gap-3 sticky top-0 z-10"
          style={{
            backgroundColor: "var(--surface)",
            borderBottom: "1px solid var(--line)"
          }}
        >
          <div className="flex items-center gap-2.5 min-w-0">
            <div
              className="w-8 h-8 rounded-[9px] flex items-center justify-center shrink-0"
              style={{ backgroundColor: "var(--accent-soft)", color: "var(--accent-text)" }}
            >
              <FolderSearch className="w-4 h-4" />
            </div>
            <div>
              <h2 className="font-display text-[17px] leading-tight" style={{ color: "var(--ink)" }}>
                首次扫描与指定范围重建
              </h2>
              <p className="text-[12px] mt-0.5" style={{ color: "var(--ink-3)" }}>
                新入库文件会自动即时处理；此处仅用于首次建库或按范围重算时间轴
              </p>
            </div>
          </div>
          <button type="button" onClick={onClose} className="btn btn--ghost p-1.5" aria-label="关闭扫描弹窗">
            <X className="w-4 h-4" />
          </button>
        </div>

        <div className="p-5 flex flex-col gap-5">
          {/* Realtime Ingest Status Banner */}
          <div
            className="rounded-[11px] px-3.5 py-2.5 flex flex-wrap items-center justify-between gap-2 text-[12px]"
            style={{
              backgroundColor: "color-mix(in srgb, var(--ok) 10%, var(--surface-2))",
              border: "1px solid color-mix(in srgb, var(--ok) 28%, transparent)"
            }}
          >
            <div className="flex items-center gap-2">
              <Radio className="w-3.5 h-3.5 shrink-0" style={{ color: "var(--ok)" }} />
              <span className="font-medium" style={{ color: "var(--ink)" }}>
                新入库即时处理{ingest?.watcherActive ? "运行中" : "待命"}
              </span>
              <span style={{ color: "var(--ink-2)" }}>
                · 已监听 {ingest?.activeMountCount ?? 0} 个挂载
                {ingest && ingest.pendingStabilizingCount > 0
                  ? ` · ${ingest.pendingStabilizingCount} 个新文件写入稳定中`
                  : " · 落地即自动分析与投射"}
              </span>
            </div>
            {ingest && ingest.incrementalSweepMinutes > 0 && (
              <span className="font-mono-tech text-[11px]" style={{ color: "var(--ink-3)" }}>
                兜底增量巡检：每 {ingest.incrementalSweepMinutes} 分钟
              </span>
            )}
          </div>

          {/* Step 1: Scope Selection */}
          <div className="flex flex-col gap-2.5">
            <label className="text-[12px] font-semibold tracking-wide" style={{ color: "var(--ink-2)" }}>
              1. 选择处理范围
            </label>
            <div className="grid grid-cols-2 sm:grid-cols-5 gap-2">
              {(
                [
                  { id: "AllMounts", label: "全部挂载", sub: "首次建库" },
                  { id: "Mount", label: "指定挂载", sub: "单个存储" },
                  { id: "Series", label: "指定剧集", sub: "整部作品" },
                  { id: "Season", label: "指定季", sub: "单季精准" },
                  { id: "PathPrefix", label: "指定路径", sub: "子目录" }
                ] as { id: ScanScopeKind; label: string; sub: string }[]
              ).map((item) => {
                const active = scope === item.id;
                return (
                  <button
                    key={item.id}
                    type="button"
                    onClick={() => setScope(item.id)}
                    className="text-left px-3 py-2 rounded-[10px] transition-all"
                    style={{
                      backgroundColor: active ? "var(--accent-soft)" : "var(--surface-2)",
                      border: active
                        ? "1px solid color-mix(in srgb, var(--accent) 45%, transparent)"
                        : "1px solid var(--line)",
                      color: active ? "var(--accent-text)" : "var(--ink)"
                    }}
                  >
                    <div className="text-[12.5px] font-semibold leading-tight">{item.label}</div>
                    <div className="text-[10.5px] mt-0.5" style={{ color: active ? "var(--accent-text)" : "var(--ink-3)" }}>
                      {item.sub}
                    </div>
                  </button>
                );
              })}
            </div>

            {scope === "Mount" && (
              <div className="flex items-center gap-2 pt-1">
                <HardDrive className="w-4 h-4 shrink-0" style={{ color: "var(--ink-3)" }} />
                <select
                  value={mountId}
                  onChange={(e) => setMountId(e.target.value)}
                  className="input-cw text-[13px] py-2 flex-1"
                  aria-label="选择目标挂载"
                >
                  {mounts.length === 0 ? (
                    <option value="">暂无已配置的存储挂载</option>
                  ) : (
                    mounts.map((m) => (
                      <option key={m.mountId} value={m.mountId}>
                        {m.name} ({m.kind} · {m.localMountPath})
                      </option>
                    ))
                  )}
                </select>
              </div>
            )}

            {(scope === "Series" || scope === "Season") && (
              <div className="grid grid-cols-1 sm:grid-cols-3 gap-2 pt-1">
                <select
                  value={seriesId}
                  onChange={(e) => setSeriesId(e.target.value)}
                  className={`input-cw text-[13px] py-2 ${scope === "Season" ? "sm:col-span-2" : "sm:col-span-3"}`}
                  aria-label="选择目标剧集"
                >
                  {catalog.length === 0 ? (
                    <option value="">暂无已入库剧集</option>
                  ) : (
                    catalog.map((c) => (
                      <option key={c.series.seriesId} value={c.series.seriesId}>
                        {c.series.title} ({c.episodeCount} 集 · 覆盖 {c.coveragePercent}%)
                      </option>
                    ))
                  )}
                </select>
                {scope === "Season" && (
                  <select
                    value={seasonNumber}
                    onChange={(e) => setSeasonNumber(e.target.value)}
                    className="input-cw text-[13px] py-2"
                    aria-label="选择目标季"
                  >
                    {(selectedSeries?.seasonNumbers ?? [1]).map((s) => (
                      <option key={s} value={String(s)}>
                        {s === 0 ? "特别篇 (S00)" : `第 ${s} 季 (S${String(s).padStart(2, "0")})`}
                      </option>
                    ))}
                  </select>
                )}
              </div>
            )}

            {scope === "PathPrefix" && (
              <input
                type="text"
                value={pathPrefix}
                onChange={(e) => setPathPrefix(e.target.value)}
                placeholder="输入挂载内的剧集或单季绝对路径，例如 /media/anime/葬送的芙莉莲"
                className="input-cw text-[13px] py-2 mt-1"
              />
            )}
          </div>

          {/* Step 2: Mode Selection */}
          <div className="flex flex-col gap-2.5">
            <label className="text-[12px] font-semibold tracking-wide" style={{ color: "var(--ink-2)" }}>
              2. 选择执行策略
            </label>
            <div className="grid grid-cols-1 gap-2">
              {(
                [
                  {
                    id: "Incremental" as ScanExecutionMode,
                    icon: Sparkles,
                    title: "仅补齐新文件（首次建库 / 增量）",
                    desc: "跳过已分析且未变动的文件，仅处理从未入库或大小/时间变化的新文件，零浪费算力。",
                    tone: "var(--accent-text)"
                  },
                  {
                    id: "RebuildAuto" as ScanExecutionMode,
                    icon: RefreshCw,
                    title: "重建自动片段（严格保护人工核验）",
                    desc: "重新拉取中央库/社区源并重跑多模态检测，刷新该范围内所有自动片段；保留手工精修与墓碑锁。",
                    tone: "var(--info)"
                  },
                  {
                    id: "RebuildAll" as ScanExecutionMode,
                    icon: AlertTriangle,
                    title: "彻底清空并重建该范围片段",
                    desc: "用于更换片源或重新生成整部/整季时间轴；默认仍可选择保留人工核验片段。",
                    tone: "var(--warn)"
                  }
                ]
              ).map((m) => {
                const active = mode === m.id;
                const Icon = m.icon;
                return (
                  <button
                    key={m.id}
                    type="button"
                    onClick={() => setMode(m.id)}
                    className="text-left p-3 rounded-[11px] flex items-start gap-3 transition-all"
                    style={{
                      backgroundColor: active ? "var(--accent-soft)" : "var(--surface-2)",
                      border: active
                        ? "1px solid color-mix(in srgb, var(--accent) 45%, transparent)"
                        : "1px solid var(--line)"
                    }}
                  >
                    <Icon className="w-4 h-4 mt-0.5 shrink-0" style={{ color: active ? "var(--accent-text)" : m.tone }} />
                    <div className="min-w-0 flex-1">
                      <div className="text-[13px] font-semibold flex items-center gap-2" style={{ color: "var(--ink)" }}>
                        {m.title}
                        {active && <CheckCircle2 className="w-3.5 h-3.5" style={{ color: "var(--accent-text)" }} />}
                      </div>
                      <p className="text-[11.5px] mt-0.5 leading-relaxed" style={{ color: "var(--ink-3)" }}>
                        {m.desc}
                      </p>
                    </div>
                  </button>
                );
              })}
            </div>
          </div>

          {/* Step 3: Options */}
          <div
            className="rounded-[11px] p-3.5 flex flex-col gap-2.5"
            style={{ backgroundColor: "var(--surface-2)", border: "1px solid var(--line)" }}
          >
            <div className="flex flex-wrap items-center gap-x-5 gap-y-2 text-[12.5px]" style={{ color: "var(--ink-2)" }}>
              <label className="inline-flex items-center gap-2 cursor-pointer">
                <input type="checkbox" checked={importEdlSeeds} onChange={(e) => setImportEdlSeeds(e.target.checked)} />
                导入侧车 `.edl` 种子
              </label>
              <label className="inline-flex items-center gap-2 cursor-pointer">
                <input type="checkbox" checked={queryCommunity} onChange={(e) => setQueryCommunity(e.target.checked)} />
                查询社区源（AniSkip / IntroDB）
              </label>
              <label className="inline-flex items-center gap-2 cursor-pointer">
                <input type="checkbox" checked={projectAfterScan} onChange={(e) => setProjectAfterScan(e.target.checked)} />
                完成后自动多端投射
              </label>
            </div>

            {mode === "RebuildAll" && (
              <div className="pt-2 flex flex-col gap-2" style={{ borderTop: "1px solid var(--line)" }}>
                <label className="inline-flex items-center gap-2 text-[12.5px] cursor-pointer" style={{ color: "var(--ink)" }}>
                  <input
                    type="checkbox"
                    checked={preserveManual}
                    onChange={(e) => {
                      setPreserveManual(e.target.checked);
                      if (e.target.checked) setConfirmWipeManual(false);
                    }}
                  />
                  <ShieldCheck className="w-3.5 h-3.5" style={{ color: "var(--ok)" }} />
                  保留已人工核验（ManualUser）片段与墓碑锁（推荐）
                </label>

                {needsManualWipeConfirm && (
                  <label
                    className="inline-flex items-center gap-2 text-[12px] px-2.5 py-2 rounded-[8px] cursor-pointer"
                    style={{
                      backgroundColor: "color-mix(in srgb, var(--danger) 12%, transparent)",
                      border: "1px solid color-mix(in srgb, var(--danger) 35%, transparent)",
                      color: "var(--danger)"
                    }}
                  >
                    <input
                      type="checkbox"
                      checked={confirmWipeManual}
                      onChange={(e) => setConfirmWipeManual(e.target.checked)}
                    />
                    我已确认：清空该范围内包括人工精修与墓碑锁在内的所有旧数据并重建
                  </label>
                )}
              </div>
            )}
          </div>
        </div>

        {/* Footer */}
        <div
          className="px-5 py-3.5 flex items-center justify-between gap-3 sticky bottom-0"
          style={{
            backgroundColor: "var(--surface)",
            borderTop: "1px solid var(--line)"
          }}
        >
          <span className="text-[11.5px] flex items-center gap-1.5" style={{ color: "var(--ink-3)" }}>
            <Layers className="w-3.5 h-3.5" />
            后台异步执行，可在顶栏任务中心实时查看进度或取消
          </span>
          <div className="flex items-center gap-2">
            <button type="button" onClick={onClose} className="btn btn--secondary text-[12.5px] px-3 py-1.5 min-h-[34px]">
              取消
            </button>
            <button
              type="button"
              onClick={handleStart}
              disabled={submitting || (needsManualWipeConfirm && !confirmWipeManual)}
              className="btn btn--accent text-[12.5px] px-4 py-1.5 min-h-[34px] inline-flex items-center gap-1.5"
            >
              {submitting ? <RefreshCw className="w-3.5 h-3.5 animate-spin" /> : <Play className="w-3.5 h-3.5" />}
              开始执行
            </button>
          </div>
        </div>
      </div>
    </div>,
    document.body
  );
}
