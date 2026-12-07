"use client";

import React, { useMemo, useState } from "react";
import {
  AlertTriangle,
  ArrowLeft,
  CheckCircle2,
  CheckSquare,
  Copy,
  Film,
  FolderSearch,
  Image as ImageIcon,
  Play,
  RefreshCw,
  Scissors,
  Send,
  Sliders,
  Sparkles,
  Square
} from "lucide-react";
import {
  apiFetch,
  ArtworkRefreshResultDto,
  BackgroundJobSnapshot,
  BatchOperationSummaryDto,
  FileWithSegmentsRow,
  formatTimecode,
  getApiBase,
  KIND_LABELS,
  notifyJobStarted,
  openScopedScanModal,
  SegmentKind,
  SeriesCatalogItemDto
} from "@/lib/api";
import { KindChip, ProvenanceBadge, StatusBadge } from "@/components/ui";
import { SEGMENT_KIND_TOKENS, SegmentRibbon } from "@/components/SegmentRibbon";
import { SeriesPosterFallback } from "@/components/SeriesPosterCard";
import { SeriesMetadataModal } from "@/components/SeriesMetadataModal";
import { useToast } from "@/components/ToastProvider";

const ALL_KINDS: SegmentKind[] = ["Intro", "Credits", "Recap", "Preview", "Commercial"];

function formatShortDuration(ms: number): string {
  if (!ms || ms <= 0) return "--:--";
  const totalSec = Math.round(ms / 1000);
  const h = Math.floor(totalSec / 3600);
  const m = Math.floor((totalSec % 3600) / 60);
  const s = totalSec % 60;
  if (h > 0) {
    return `${h}:${String(m).padStart(2, "0")}:${String(s).padStart(2, "0")}`;
  }
  return `${String(m).padStart(2, "0")}:${String(s).padStart(2, "0")}`;
}

function EpisodeStill({
  mediaFileId,
  episodeCode,
  durationMs,
  title
}: {
  mediaFileId: string;
  episodeCode?: string;
  durationMs: number;
  title: string;
}) {
  const [failed, setFailed] = useState(false);
  const [loaded, setLoaded] = useState(false);
  const stillUrl = `${getApiBase()}/files/${mediaFileId}/still`;

  return (
    <div
      className="relative w-full sm:w-[216px] lg:w-[236px] aspect-video rounded-[10px] overflow-hidden shrink-0 border border-white/10 group/still"
      style={{ backgroundColor: "var(--surface-3)" }}
    >
      {/* Stylish fallback underneath */}
      <div className="absolute inset-0 flex flex-col items-center justify-center gap-1.5 bg-gradient-to-br from-slate-900 via-slate-900 to-slate-800 text-slate-500">
        <Film className="w-6 h-6 opacity-50" />
        <span className="font-mono-tech text-[10px] uppercase tracking-wider opacity-60">
          {episodeCode ?? "VIDEO"}
        </span>
      </div>

      {!failed && (
        // eslint-disable-next-line @next/next/no-img-element
        <img
          src={stillUrl}
          alt={title}
          loading="lazy"
          decoding="async"
          onLoad={() => setLoaded(true)}
          onError={() => setFailed(true)}
          className={`absolute inset-0 w-full h-full object-cover transition-all duration-300 group-hover/still:scale-105 ${
            loaded ? "opacity-100" : "opacity-0"
          }`}
        />
      )}

      {/* Episode code top-left */}
      {episodeCode && (
        <span className="absolute top-2 left-2 z-10 px-1.5 py-0.5 rounded-[5px] bg-black/75 border border-white/15 font-mono-tech text-[10.5px] font-bold text-white backdrop-blur-sm">
          {episodeCode}
        </span>
      )}

      {/* Duration pill bottom-right */}
      <span className="absolute bottom-2 right-2 z-10 px-1.5 py-0.5 rounded-[5px] bg-black/80 font-mono-tech text-[10.5px] font-semibold text-white/95 tabular-nums backdrop-blur-sm">
        {formatShortDuration(durationMs)}
      </span>

      {/* Center Play overlay */}
      <div className="absolute inset-0 z-10 flex items-center justify-center bg-black/25 opacity-0 group-hover/still:opacity-100 transition-opacity duration-200">
        <span
          className="w-11 h-11 rounded-full flex items-center justify-center shadow-xl transition-transform duration-200 group-hover/still:scale-105"
          style={{ backgroundColor: "var(--accent)", color: "var(--on-accent)" }}
        >
          <Play className="w-5 h-5 fill-current ml-0.5" />
        </span>
      </div>
    </div>
  );
}

export function SeriesDetailView({
  catalogItem,
  episodes,
  selectedFileId,
  artworkVersion,
  onBack,
  onOpenEpisode,
  onArtworkRefreshed,
  onDataChanged
}: {
  catalogItem: SeriesCatalogItemDto;
  episodes: FileWithSegmentsRow[];
  selectedFileId: string | null;
  artworkVersion: number;
  onBack: () => void;
  onOpenEpisode: (mediaFileId: string, initialKind?: SegmentKind, initialSeekSeconds?: number) => void;
  onArtworkRefreshed: () => void;
  onDataChanged?: () => void;
}) {
  const { pushToast } = useToast();
  const [activeSeason, setActiveSeason] = useState<number | "all">("all");
  const [kindFilter, setKindFilter] = useState<SegmentKind | null>(null);
  const [onlyMissing, setOnlyMissing] = useState(false);
  const [posterFailed, setPosterFailed] = useState(false);
  const [posterLoaded, setPosterLoaded] = useState(false);
  const [backdropFailed, setBackdropFailed] = useState(false);
  const [refreshingArt, setRefreshingArt] = useState(false);
  const [projectingSeries, setProjectingSeries] = useState(false);
  const [busyEpisodeId, setBusyEpisodeId] = useState<string | null>(null);
  const [metaModalOpen, setMetaModalOpen] = useState(false);

  // Batch Select & Season Template state
  const [selectMode, setSelectMode] = useState(false);
  const [selectedIds, setSelectedIds] = useState<Set<string>>(new Set());
  const [batchBusy, setBatchBusy] = useState(false);
  const [templateOpen, setTemplateOpen] = useState(false);
  const [templateSourceId, setTemplateSourceId] = useState<string>("");
  const [templateKinds, setTemplateKinds] = useState<SegmentKind[]>(["Intro", "Credits"]);
  const [relativeTail, setRelativeTail] = useState(true);
  const [overwriteManual, setOverwriteManual] = useState(false);

  // Batch relative nudge & provider adoption (F-017)
  const [nudgeOpen, setNudgeOpen] = useState(false);
  const [nudgeKind, setNudgeKind] = useState<SegmentKind>("Intro");
  const [nudgeStartDelta, setNudgeStartDelta] = useState(0);
  const [nudgeEndDelta, setNudgeEndDelta] = useState(0);
  const [nudgeLockVerified, setNudgeLockVerified] = useState(false);

  const [adoptOpen, setAdoptOpen] = useState(false);
  const [adoptKind, setAdoptKind] = useState<SegmentKind>("Intro");
  const [adoptProviderId, setAdoptProviderId] = useState("analyzer.chromaprint");
  const [adoptLockVerified, setAdoptLockVerified] = useState(false);

  const series = catalogItem.series;
  const apiBase = getApiBase();
  const artQs = artworkVersion > 0 ? `?v=${artworkVersion}` : "";
  const posterSrc = `${apiBase}/series/${series.seriesId}/poster${artQs}`;
  const backdropSrc = `${apiBase}/series/${series.seriesId}/backdrop${artQs}`;

  const sortedEpisodes = useMemo(() => {
    return [...episodes].sort((a, b) => {
      const sa = a.file.seasonNumber ?? 999;
      const sb = b.file.seasonNumber ?? 999;
      if (sa !== sb) return sa - sb;
      const ea = a.file.episodeNumber ?? 9999;
      const eb = b.file.episodeNumber ?? 9999;
      if (ea !== eb) return ea - eb;
      return a.file.title.localeCompare(b.file.title);
    });
  }, [episodes]);

  const seasonTabs = useMemo(() => {
    const map = new Map<number, number>();
    for (const row of sortedEpisodes) {
      const s = row.file.seasonNumber ?? 1;
      map.set(s, (map.get(s) ?? 0) + 1);
    }
    return Array.from(map.entries()).sort((a, b) => a[0] - b[0]);
  }, [sortedEpisodes]);

  const filteredEpisodes = useMemo(() => {
    return sortedEpisodes.filter((row) => {
      if (activeSeason !== "all" && (row.file.seasonNumber ?? 1) !== activeSeason) {
        return false;
      }
      if (kindFilter && !row.segments.some((s) => s.kind === kindFilter)) {
        return false;
      }
      if (onlyMissing && row.segments.length > 0) {
        return false;
      }
      return true;
    });
  }, [sortedEpisodes, activeSeason, kindFilter, onlyMissing]);

  const primaryEpisodeId =
    catalogItem.firstConflictedFileId ?? sortedEpisodes[0]?.file.mediaFileId ?? null;

  async function handleRefreshArtwork() {
    setRefreshingArt(true);
    try {
      const res = await apiFetch<ArtworkRefreshResultDto>(`/series/${series.seriesId}/artwork/refresh`, {
        method: "POST"
      });
      setPosterFailed(false);
      setPosterLoaded(false);
      setBackdropFailed(false);
      onArtworkRefreshed();
      pushToast(
        res.hasPoster
          ? `已刷新剧集海报与背景（来源：${res.posterSource ?? "远端"}）`
          : "未检索到新的海报图，可在剧集目录放置 poster.jpg / fanart.jpg",
        res.hasPoster ? "ok" : "info"
      );
    } catch (e) {
      pushToast(e instanceof Error ? e.message : "刷新海报失败", "error");
    } finally {
      setRefreshingArt(false);
    }
  }

  async function handleProjectSeries() {
    setProjectingSeries(true);
    try {
      const job = await apiFetch<BackgroundJobSnapshot>(`/series/${series.seriesId}/project`, {
        method: "POST",
        body: JSON.stringify({
          seasonNumber: activeSeason === "all" ? null : activeSeason,
          force: true
        })
      });
      notifyJobStarted(job);
      pushToast(
        activeSeason === "all"
          ? `已启动定向投射：${series.title}`
          : `已启动定向投射：${series.title} S${String(activeSeason).padStart(2, "0")}`,
        "info"
      );
    } catch (e) {
      pushToast(e instanceof Error ? e.message : "启动定向投射失败", "error");
    } finally {
      setProjectingSeries(false);
    }
  }

  async function handleSingleEpisodeAnalyze(fileId: string, title: string) {
    setBusyEpisodeId(fileId);
    try {
      const res = await apiFetch<{ canonicalSegmentsSaved: number; projectedOperations: number }>(
        `/files/${fileId}/analyze`,
        {
          method: "POST",
          body: JSON.stringify({ mode: "RebuildAuto", preserveManualSegments: true })
        }
      );
      pushToast(`${title}：重分析完成（保存 ${res.canonicalSegmentsSaved} 条片段，投射 ${res.projectedOperations} 次）`, "ok");
      onDataChanged?.();
    } catch (e) {
      pushToast(e instanceof Error ? e.message : "单集重分析失败", "error");
    } finally {
      setBusyEpisodeId(null);
    }
  }

  async function handleSingleEpisodeProject(fileId: string, title: string) {
    setBusyEpisodeId(fileId);
    try {
      const res = await apiFetch<{ projectedOperations: number; failedOperations: number }>(
        `/files/${fileId}/project`,
        {
          method: "POST",
          body: JSON.stringify({ force: true })
        }
      );
      pushToast(
        `${title}：已投射 ${res.projectedOperations} 次` + (res.failedOperations > 0 ? `（${res.failedOperations} 次失败）` : ""),
        res.failedOperations > 0 ? "warn" : "ok"
      );
    } catch (e) {
      pushToast(e instanceof Error ? e.message : "单集投射失败", "error");
    } finally {
      setBusyEpisodeId(null);
    }
  }

  function toggleEpisodeSelected(fileId: string) {
    setSelectedIds((prev) => {
      const next = new Set(prev);
      if (next.has(fileId)) next.delete(fileId);
      else next.add(fileId);
      return next;
    });
  }

  function toggleSelectAllFiltered() {
    if (selectedIds.size === filteredEpisodes.length && filteredEpisodes.length > 0) {
      setSelectedIds(new Set());
    } else {
      setSelectedIds(new Set(filteredEpisodes.map((r) => r.file.mediaFileId)));
    }
  }

  async function handleBatchVerify() {
    if (selectedIds.size === 0) return;
    setBatchBusy(true);
    try {
      const res = await apiFetch<BatchOperationSummaryDto>("/files/batch/verify", {
        method: "POST",
        body: JSON.stringify({ mediaFileIds: Array.from(selectedIds), projectAfter: true })
      });
      pushToast(`批量锁定完成：更新 ${res.filesAffected} 集 / ${res.segmentsUpdated} 条片段，投射 ${res.projectedOperations} 次`, "ok");
      onDataChanged?.();
    } catch (e) {
      pushToast(e instanceof Error ? e.message : "批量锁定失败", "error");
    } finally {
      setBatchBusy(false);
    }
  }

  async function handleBatchProject() {
    if (selectedIds.size === 0) return;
    setBatchBusy(true);
    try {
      const job = await apiFetch<BackgroundJobSnapshot>("/files/batch/project", {
        method: "POST",
        body: JSON.stringify({ mediaFileIds: Array.from(selectedIds), force: true })
      });
      notifyJobStarted(job);
      pushToast(`已启动批量投射 (${selectedIds.size} 集)`, "info");
    } catch (e) {
      pushToast(e instanceof Error ? e.message : "批量投射失败", "error");
    } finally {
      setBatchBusy(false);
    }
  }

  async function handleApplyTemplate() {
    if (!templateSourceId || selectedIds.size === 0 || templateKinds.length === 0) {
      pushToast("请选择源参考集、目标集与至少一种片段类型", "warn");
      return;
    }
    setBatchBusy(true);
    try {
      const res = await apiFetch<BatchOperationSummaryDto>("/files/batch/apply-template", {
        method: "POST",
        body: JSON.stringify({
          sourceMediaFileId: templateSourceId,
          targetMediaFileIds: Array.from(selectedIds),
          kinds: templateKinds,
          relativeTailForCredits: relativeTail,
          overwriteManual,
          projectAfter: true
        })
      });
      pushToast(
        `模板套用完成：更新 ${res.filesAffected} 集 / ${res.segmentsUpdated} 条片段` +
          (res.skippedProtected > 0 ? `（跳过受保护 ${res.skippedProtected} 条）` : ""),
        "ok"
      );
      setTemplateOpen(false);
      onDataChanged?.();
    } catch (e) {
      pushToast(e instanceof Error ? e.message : "模板套用失败", "error");
    } finally {
      setBatchBusy(false);
    }
  }

  async function handleBatchNudge() {
    if (selectedIds.size === 0 || (nudgeStartDelta === 0 && nudgeEndDelta === 0)) {
      pushToast("请选择目标集并输入非零偏移秒数", "warn");
      return;
    }
    setBatchBusy(true);
    try {
      const res = await apiFetch<BatchOperationSummaryDto>("/files/batch/nudge", {
        method: "POST",
        body: JSON.stringify({
          mediaFileIds: Array.from(selectedIds),
          kind: nudgeKind,
          startDeltaSeconds: nudgeStartDelta,
          endDeltaSeconds: nudgeEndDelta,
          overwriteManual,
          lockAsVerified: nudgeLockVerified,
          projectAfter: true
        })
      });
      pushToast(
        `批量偏移完成：更新 ${res.segmentsUpdated} 集` +
          (res.skippedProtected > 0 ? `，跳过 ${res.skippedProtected} 集（受保护或缺失）` : ""),
        "ok"
      );
      setNudgeOpen(false);
      onDataChanged?.();
    } catch (e) {
      pushToast(e instanceof Error ? e.message : "批量偏移失败", "error");
    } finally {
      setBatchBusy(false);
    }
  }

  async function handleBatchAdoptProvider() {
    if (selectedIds.size === 0 || !adoptProviderId.trim()) {
      pushToast("请选择目标集与来源标识", "warn");
      return;
    }
    setBatchBusy(true);
    try {
      const res = await apiFetch<BatchOperationSummaryDto>("/files/batch/adopt-provider", {
        method: "POST",
        body: JSON.stringify({
          mediaFileIds: Array.from(selectedIds),
          kind: adoptKind,
          providerId: adoptProviderId.trim(),
          overwriteManual,
          lockAsVerified: adoptLockVerified,
          projectAfter: true
        })
      });
      pushToast(
        `来源批处理完成：采纳 ${res.segmentsUpdated} 集` +
          (res.skippedProtected > 0 ? `，跳过 ${res.skippedProtected} 集` : ""),
        "ok"
      );
      setAdoptOpen(false);
      onDataChanged?.();
    } catch (e) {
      pushToast(e instanceof Error ? e.message : "按来源采纳失败", "error");
    } finally {
      setBatchBusy(false);
    }
  }

  const pids = series.providerIds;

  return (
    <div className="flex flex-col gap-5">
      <SeriesMetadataModal
        open={metaModalOpen}
        item={catalogItem}
        onClose={() => setMetaModalOpen(false)}
        onSaved={() => {
          setPosterFailed(false);
          setPosterLoaded(false);
          setBackdropFailed(false);
          onArtworkRefreshed();
          onDataChanged?.();
        }}
      />

      {/* Top Breadcrumb & Scoped Series Utilities */}
      <div className="flex flex-wrap items-center justify-between gap-3">
        <button
          type="button"
          onClick={onBack}
          className="btn btn--secondary py-1.5 px-3 text-[12.5px] min-h-[34px]"
        >
          <ArrowLeft className="w-3.5 h-3.5" />
          <span>返回海报墙</span>
        </button>

        <div className="flex flex-wrap items-center gap-2">
          <button
            type="button"
            onClick={() => setMetaModalOpen(true)}
            className="btn btn--ghost py-1.5 px-3 text-[12px] min-h-[34px]"
          >
            <Sliders className="w-3.5 h-3.5" />
            <span>元数据 / 封面</span>
          </button>
          <button
            type="button"
            onClick={handleRefreshArtwork}
            disabled={refreshingArt}
            className="btn btn--ghost py-1.5 px-3 text-[12px] min-h-[34px]"
          >
            <ImageIcon className={`w-3.5 h-3.5 ${refreshingArt ? "animate-pulse" : ""}`} />
            <span>{refreshingArt ? "刷新海报中…" : "刷新海报"}</span>
          </button>
          <button
            type="button"
            onClick={handleProjectSeries}
            disabled={projectingSeries}
            className="btn btn--ghost py-1.5 px-3 text-[12px] min-h-[34px]"
          >
            <Send className={`w-3.5 h-3.5 ${projectingSeries ? "animate-pulse" : ""}`} />
            <span>{activeSeason === "all" ? "仅投射本剧" : `仅投射 S${String(activeSeason).padStart(2, "0")}`}</span>
          </button>
          <button
            type="button"
            onClick={() =>
              openScopedScanModal({
                scope: activeSeason === "all" ? "Series" : "Season",
                mode: "RebuildAuto",
                seriesId: series.seriesId,
                seasonNumber: activeSeason === "all" ? undefined : activeSeason
              })
            }
            className="btn btn--secondary py-1.5 px-3 text-[12px] min-h-[34px]"
          >
            <FolderSearch className="w-3.5 h-3.5" />
            <span>{activeSeason === "all" ? "范围重建本剧" : `重建第 ${activeSeason} 季`}</span>
          </button>
          <button
            type="button"
            onClick={() => {
              setSelectMode((v) => {
                if (v) {
                  setSelectedIds(new Set());
                  setTemplateOpen(false);
                }
                return !v;
              });
            }}
            className={`btn py-1.5 px-3 text-[12px] min-h-[34px] ${selectMode ? "btn--accent" : "btn--ghost"}`}
          >
            <CheckSquare className="w-3.5 h-3.5" />
            <span>{selectMode ? "退出批量" : "批量管理"}</span>
          </button>
        </div>
      </div>

      {/* Cinematic Series Hero Banner */}
      <section className="tn-series-hero">
        {/* Backdrop layer */}
        <div className="absolute inset-0 overflow-hidden pointer-events-none">
          {!backdropFailed ? (
            // eslint-disable-next-line @next/next/no-img-element
            <img
              src={backdropSrc}
              alt=""
              onError={() => setBackdropFailed(true)}
              className="w-full h-full object-cover scale-105 opacity-30 blur-[3px]"
            />
          ) : !posterFailed ? (
            // eslint-disable-next-line @next/next/no-img-element
            <img
              src={posterSrc}
              alt=""
              className="w-full h-full object-cover scale-110 opacity-22 blur-[18px]"
            />
          ) : null}
          <div
            className="absolute inset-0"
            style={{
              background:
                "linear-gradient(95deg, color-mix(in srgb, var(--surface) 94%, transparent) 0%, color-mix(in srgb, var(--surface) 78%, transparent) 52%, color-mix(in srgb, var(--surface) 88%, transparent) 100%)"
            }}
          />
          <div
            className="absolute inset-0"
            style={{
              background:
                "linear-gradient(180deg, transparent 0%, color-mix(in srgb, var(--surface) 95%, transparent) 100%)"
            }}
          />
        </div>

        <div className="relative z-10 p-5 sm:p-7 flex flex-col md:flex-row gap-6 items-start">
          {/* Crisp 2:3 Series Poster */}
          <div
            className="w-[128px] sm:w-[158px] aspect-[2/3] rounded-[11px] overflow-hidden shrink-0 shadow-2xl border border-white/15 relative"
            style={{ backgroundColor: "var(--surface-2)" }}
          >
            {(!posterLoaded || posterFailed) && (
              <SeriesPosterFallback
                title={series.title}
                originalTitle={series.originalTitle}
                year={series.year}
                isAnime={series.isAnime}
                compact
              />
            )}
            {!posterFailed && (
              // eslint-disable-next-line @next/next/no-img-element
              <img
                src={posterSrc}
                alt={series.title}
                onLoad={() => setPosterLoaded(true)}
                onError={() => setPosterFailed(true)}
                className={`absolute inset-0 z-[2] w-full h-full object-cover transition-opacity duration-200 ${
                  posterLoaded ? "opacity-100" : "opacity-0"
                }`}
              />
            )}
          </div>

          {/* Series Metadata & Segment Summary */}
          <div className="flex-1 min-w-0 flex flex-col gap-3.5">
            <div>
              <div className="flex flex-wrap items-center gap-2 mb-1.5">
                <span
                  className="font-mono-tech text-[10.5px] font-semibold uppercase px-2 py-0.5 rounded-[6px]"
                  style={{
                    backgroundColor: "var(--accent-soft)",
                    color: "var(--accent-text)",
                    border: "1px solid color-mix(in srgb, var(--accent) 30%, transparent)"
                  }}
                >
                  {series.isAnime ? "ANIME" : "TV SERIES"}
                </span>
                {series.year && (
                  <span className="font-mono-tech text-[12px] tabular-nums" style={{ color: "var(--ink-2)" }}>
                    {series.year}
                  </span>
                )}
                <span className="font-mono-tech text-[12px]" style={{ color: "var(--ink-3)" }}>
                  · {catalogItem.episodeCount} 集 · {catalogItem.totalSegmentCount} 条片段
                </span>
                {catalogItem.conflictedSegmentCount > 0 ? (
                  <StatusBadge tone="danger" pulse>
                    {catalogItem.conflictedSegmentCount} 处冲突
                  </StatusBadge>
                ) : catalogItem.allSegmentsVerified && catalogItem.allEpisodesCovered ? (
                  <StatusBadge tone="online">全集已锁定</StatusBadge>
                ) : null}
              </div>

              <h1 className="font-display text-[24px] sm:text-[30px] leading-tight" style={{ color: "var(--ink)" }}>
                {series.title}
              </h1>
              {(series.originalTitle || series.englishTitle) && (
                <p className="text-[13.5px] mt-1 truncate" style={{ color: "var(--ink-3)" }}>
                  {[series.originalTitle, series.englishTitle]
                    .filter((t) => t && t !== series.title)
                    .join(" · ")}
                </p>
              )}
            </div>

            {/* External Provider IDs */}
            {pids && (
              <div className="flex flex-wrap items-center gap-1.5 font-mono-tech text-[11px]">
                {pids.tmdbId && <span className="chip-accent">TMDB:{pids.tmdbId}</span>}
                {pids.tvdbId && <span className="chip-accent">TVDB:{pids.tvdbId}</span>}
                {pids.malId && <span className="chip-accent">MAL:{pids.malId}</span>}
                {pids.aniListId && <span className="chip-accent">AniList:{pids.aniListId}</span>}
                {pids.bangumiId && <span className="chip-accent">BGM:{pids.bangumiId}</span>}
                {pids.imdbId && <span className="chip-accent">IMDb:{pids.imdbId}</span>}
              </div>
            )}

            {/* Coverage Progress & Segment Breakdown */}
            <div className="flex flex-col gap-2 max-w-[680px]">
              <div className="flex items-center justify-between font-mono-tech text-[11.5px]" style={{ color: "var(--ink-2)" }}>
                <span>
                  时间轴覆盖：{catalogItem.coveredEpisodeCount} / {catalogItem.episodeCount} 集
                  {catalogItem.verifiedSegmentCount > 0 && (
                    <span className="ml-2" style={{ color: "var(--accent-text)" }}>
                      · {catalogItem.verifiedSegmentCount} 条人工确认
                    </span>
                  )}
                </span>
                <span className="font-semibold tabular-nums" style={{ color: "var(--accent-text)" }}>
                  {catalogItem.coveragePercent}%
                </span>
              </div>
              <div className="h-[6px] rounded-full overflow-hidden" style={{ backgroundColor: "var(--tn-surface-2)" }}>
                <div
                  className="h-full rounded-full bg-aurora origin-left transition-transform duration-500"
                  style={{ transform: `scaleX(${catalogItem.coveragePercent / 100})` }}
                />
              </div>

              {/* Interactive Segment Kind Filter Pills */}
              <div className="flex flex-wrap items-center gap-1.5 pt-1">
                {ALL_KINDS.map((k) => {
                  const cnt = catalogItem.segmentKindCounts[k] ?? 0;
                  if (cnt === 0) return null;
                  const active = kindFilter === k;
                  return (
                    <button
                      key={k}
                      type="button"
                      onClick={() => setKindFilter(active ? null : k)}
                      className="inline-flex items-center gap-1 cursor-pointer transition-transform active:scale-95"
                      title={`仅显示包含 ${SEGMENT_KIND_TOKENS[k].zh} 的单集`}
                    >
                      <KindChip kind={k} active={active || kindFilter === null} showCheck={active} size="xs" />
                      <span
                        className="font-mono-tech text-[10.5px] -ml-0.5 mr-1 tabular-nums"
                        style={{ color: active ? "var(--accent-text)" : "var(--ink-3)" }}
                      >
                        ×{cnt}
                      </span>
                    </button>
                  );
                })}
                {catalogItem.episodeCount > catalogItem.coveredEpisodeCount && (
                  <button
                    type="button"
                    onClick={() => setOnlyMissing((v) => !v)}
                    className={`pill-outline text-[11px] py-0.5 px-2 ${onlyMissing ? "pill-outline-active" : ""}`}
                  >
                    仅看未标记 ({catalogItem.episodeCount - catalogItem.coveredEpisodeCount})
                  </button>
                )}
              </div>
            </div>

            {/* Hero Primary CTA Row */}
            <div className="flex flex-wrap items-center gap-2.5 pt-1">
              {primaryEpisodeId && (
                <button
                  type="button"
                  onClick={() => onOpenEpisode(primaryEpisodeId)}
                  className="btn btn--accent"
                >
                  <Play className="w-4 h-4 fill-current" />
                  <span>
                    {catalogItem.firstConflictedFileId ? "优先播放并复核冲突集" : "播放并精修时间轴"}
                  </span>
                </button>
              )}
              <span
                className="font-mono-tech text-[11px] truncate max-w-[360px]"
                style={{ color: "var(--ink-3)" }}
                title={series.rootPath}
              >
                {series.rootPath}
              </span>
            </div>
          </div>
        </div>
      </section>

      {/* Season Tabs & Episode Header */}
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div className="flex flex-wrap items-center gap-2">
          <h2 className="font-display text-[18px]" style={{ color: "var(--ink)" }}>
            分集与片段标记
          </h2>
          <span className="font-mono-tech text-[12px] tabular-nums" style={{ color: "var(--ink-3)" }}>
            ({filteredEpisodes.length} / {sortedEpisodes.length})
          </span>

          {seasonTabs.length > 1 && (
            <div className="flex flex-wrap items-center gap-1.5 ml-2">
              <button
                type="button"
                onClick={() => setActiveSeason("all")}
                className={`pill-outline ${activeSeason === "all" ? "pill-outline-active" : ""}`}
              >
                全部 ({sortedEpisodes.length})
              </button>
              {seasonTabs.map(([sNum, cnt]) => (
                <button
                  key={sNum}
                  type="button"
                  onClick={() => setActiveSeason(sNum)}
                  className={`pill-outline ${activeSeason === sNum ? "pill-outline-active" : ""}`}
                >
                  {sNum === 0 ? `特别篇 (${cnt})` : `第 ${sNum} 季 (${cnt})`}
                </button>
              ))}
            </div>
          )}
        </div>

        {(kindFilter || onlyMissing) && (
          <button
            type="button"
            onClick={() => {
              setKindFilter(null);
              setOnlyMissing(false);
            }}
            className="btn-secondary-link text-[12px]"
          >
            显示全部单集
          </button>
        )}
      </div>

      {/* Batch Operations Bar (visible in Select Mode) */}
      {selectMode && (
        <section
          className="rounded-[12px] p-3.5 flex flex-col gap-3"
          style={{
            backgroundColor: "var(--surface)",
            border: "1px solid color-mix(in srgb, var(--accent) 42%, var(--line))"
          }}
        >
          <div className="flex flex-wrap items-center justify-between gap-2.5">
            <div className="flex items-center gap-2.5">
              <button
                type="button"
                onClick={toggleSelectAllFiltered}
                className="btn btn--secondary py-1 px-2.5 text-[12px] min-h-[32px]"
              >
                {selectedIds.size === filteredEpisodes.length && filteredEpisodes.length > 0 ? "取消全选" : `全选当前 (${filteredEpisodes.length})`}
              </button>
              <span className="font-mono-tech text-[12px]" style={{ color: "var(--ink-2)" }}>
                已选 <strong style={{ color: "var(--accent-text)" }}>{selectedIds.size}</strong> 集
              </span>
            </div>

            <div className="flex flex-wrap items-center gap-2">
              <button
                type="button"
                onClick={handleBatchVerify}
                disabled={batchBusy || selectedIds.size === 0}
                className="btn btn--secondary py-1 px-3 text-[12px] min-h-[32px]"
              >
                <CheckCircle2 className="w-3.5 h-3.5" /> 批量锁定审核
              </button>
              <button
                type="button"
                onClick={handleBatchProject}
                disabled={batchBusy || selectedIds.size === 0}
                className="btn btn--secondary py-1 px-3 text-[12px] min-h-[32px]"
              >
                <Send className="w-3.5 h-3.5" /> 批量投射
              </button>
              <button
                type="button"
                onClick={() => {
                  if (!templateSourceId) {
                    const firstWithSegs = sortedEpisodes.find((e) => e.segments.length > 0);
                    if (firstWithSegs) setTemplateSourceId(firstWithSegs.file.mediaFileId);
                  }
                  setTemplateOpen((v) => !v);
                  setNudgeOpen(false);
                  setAdoptOpen(false);
                }}
                disabled={selectedIds.size === 0}
                className={`btn py-1 px-3 text-[12px] min-h-[32px] ${templateOpen ? "btn--accent" : "btn--secondary"}`}
              >
                <Copy className="w-3.5 h-3.5" /> 同季模板套用
              </button>
              <button
                type="button"
                onClick={() => {
                  setNudgeOpen((v) => !v);
                  setTemplateOpen(false);
                  setAdoptOpen(false);
                }}
                disabled={selectedIds.size === 0}
                className={`btn py-1 px-3 text-[12px] min-h-[32px] ${nudgeOpen ? "btn--accent" : "btn--secondary"}`}
              >
                批量微调 ±s
              </button>
              <button
                type="button"
                onClick={() => {
                  setAdoptOpen((v) => !v);
                  setTemplateOpen(false);
                  setNudgeOpen(false);
                }}
                disabled={selectedIds.size === 0}
                className={`btn py-1 px-3 text-[12px] min-h-[32px] ${adoptOpen ? "btn--accent" : "btn--secondary"}`}
              >
                按来源采纳
              </button>
            </div>
          </div>

          {nudgeOpen && (
            <div className="pt-3 flex flex-col gap-3" style={{ borderTop: "1px solid var(--line)" }}>
              <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
                <label className="flex flex-col gap-1">
                  <span className="text-[11.5px] font-medium" style={{ color: "var(--ink-2)" }}>片段类型</span>
                  <select
                    value={nudgeKind}
                    onChange={(e) => setNudgeKind(e.target.value as SegmentKind)}
                    className="input-cw text-[12.5px] py-1.5"
                  >
                    {(["Intro", "Credits", "Recap", "Preview", "Commercial"] as SegmentKind[]).map((k) => (
                      <option key={k} value={k}>{KIND_LABELS[k]}</option>
                    ))}
                  </select>
                </label>
                <label className="flex flex-col gap-1">
                  <span className="text-[11.5px] font-medium" style={{ color: "var(--ink-2)" }}>起点相对偏移（秒，支持负值）</span>
                  <input
                    type="number"
                    step="0.5"
                    value={nudgeStartDelta}
                    onChange={(e) => setNudgeStartDelta(Number(e.target.value) || 0)}
                    className="input-cw text-[12.5px] py-1.5"
                  />
                </label>
                <label className="flex flex-col gap-1">
                  <span className="text-[11.5px] font-medium" style={{ color: "var(--ink-2)" }}>终点相对偏移（秒，支持负值）</span>
                  <input
                    type="number"
                    step="0.5"
                    value={nudgeEndDelta}
                    onChange={(e) => setNudgeEndDelta(Number(e.target.value) || 0)}
                    className="input-cw text-[12.5px] py-1.5"
                  />
                </label>
              </div>
              <div className="flex flex-wrap items-center justify-between gap-3">
                <div className="flex flex-wrap items-center gap-4 text-[12px]" style={{ color: "var(--ink-2)" }}>
                  <label className="inline-flex items-center gap-1.5 cursor-pointer">
                    <input type="checkbox" checked={overwriteManual} onChange={(e) => setOverwriteManual(e.target.checked)} />
                    覆写已人工锁定（ManualUser）集
                  </label>
                  <label className="inline-flex items-center gap-1.5 cursor-pointer">
                    <input type="checkbox" checked={nudgeLockVerified} onChange={(e) => setNudgeLockVerified(e.target.checked)} />
                    微调后锁定为人工确认
                  </label>
                </div>
                <button type="button" disabled={batchBusy} onClick={handleBatchNudge} className="btn btn--primary text-[12px] py-1.5 px-3.5">
                  应用偏移到已选 {selectedIds.size} 集
                </button>
              </div>
            </div>
          )}

          {adoptOpen && (
            <div className="pt-3 flex flex-col gap-3" style={{ borderTop: "1px solid var(--line)" }}>
              <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
                <label className="flex flex-col gap-1">
                  <span className="text-[11.5px] font-medium" style={{ color: "var(--ink-2)" }}>片段类型</span>
                  <select
                    value={adoptKind}
                    onChange={(e) => setAdoptKind(e.target.value as SegmentKind)}
                    className="input-cw text-[12.5px] py-1.5"
                  >
                    {(["Intro", "Credits", "Recap", "Preview", "Commercial"] as SegmentKind[]).map((k) => (
                      <option key={k} value={k}>{KIND_LABELS[k]}</option>
                    ))}
                  </select>
                </label>
                <label className="flex flex-col gap-1">
                  <span className="text-[11.5px] font-medium" style={{ color: "var(--ink-2)" }}>采纳的候选来源（ProviderId）</span>
                  <select
                    value={adoptProviderId}
                    onChange={(e) => setAdoptProviderId(e.target.value)}
                    className="input-cw text-[12.5px] py-1.5"
                  >
                    <option value="analyzer.chapter">analyzer.chapter（内嵌章节）</option>
                    <option value="analyzer.chromaprint">analyzer.chromaprint（音频指纹）</option>
                    <option value="analyzer.keyframe">analyzer.keyframe（黑场/关键帧）</option>
                    <option value="analyzer.subtitle_cjk">analyzer.subtitle_cjk（字幕预告）</option>
                    <option value="seed.edl">seed.edl（历史 .edl）</option>
                    <option value="community.">community.*（社区源）</option>
                  </select>
                </label>
              </div>
              <div className="flex flex-wrap items-center justify-between gap-3">
                <div className="flex flex-wrap items-center gap-4 text-[12px]" style={{ color: "var(--ink-2)" }}>
                  <label className="inline-flex items-center gap-1.5 cursor-pointer">
                    <input type="checkbox" checked={overwriteManual} onChange={(e) => setOverwriteManual(e.target.checked)} />
                    覆写已人工锁定集
                  </label>
                  <label className="inline-flex items-center gap-1.5 cursor-pointer">
                    <input type="checkbox" checked={adoptLockVerified} onChange={(e) => setAdoptLockVerified(e.target.checked)} />
                    采纳后锁定为 UserVerified
                  </label>
                </div>
                <button type="button" disabled={batchBusy} onClick={handleBatchAdoptProvider} className="btn btn--primary text-[12px] py-1.5 px-3.5">
                  从候选池批量采纳到 {selectedIds.size} 集
                </button>
              </div>
            </div>
          )}

          {templateOpen && (
            <div
              className="pt-3 flex flex-col gap-3"
              style={{ borderTop: "1px solid var(--line)" }}
            >
              <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
                <label className="flex flex-col gap-1">
                  <span className="text-[11.5px] font-medium" style={{ color: "var(--ink-2)" }}>
                    1. 选择参考模板集（复制其片段时间轴）
                  </span>
                  <select
                    value={templateSourceId}
                    onChange={(e) => setTemplateSourceId(e.target.value)}
                    className="input-cw text-[12.5px] py-1.5"
                  >
                    <option value="">选择参考集…</option>
                    {sortedEpisodes
                      .filter((r) => r.segments.length > 0)
                      .map((r) => (
                        <option key={r.file.mediaFileId} value={r.file.mediaFileId}>
                          S{String(r.file.seasonNumber ?? 1).padStart(2, "0")}E{String(r.file.episodeNumber ?? 0).padStart(2, "0")} · {r.file.title} ({r.segments.map((s) => s.kind).join("/")})
                        </option>
                      ))}
                  </select>
                </label>

                <div className="flex flex-col gap-1">
                  <span className="text-[11.5px] font-medium" style={{ color: "var(--ink-2)" }}>
                    2. 选择要套用的片段类型
                  </span>
                  <div className="flex flex-wrap items-center gap-1.5 pt-1">
                    {(["Intro", "Credits", "Recap", "Preview"] as SegmentKind[]).map((k) => {
                      const on = templateKinds.includes(k);
                      return (
                        <button
                          key={k}
                          type="button"
                          onClick={() =>
                            setTemplateKinds((prev) => (on ? prev.filter((x) => x !== k) : [...prev, k]))
                          }
                          className="cursor-pointer"
                        >
                          <KindChip kind={k} active={on} showCheck={on} size="xs" />
                        </button>
                      );
                    })}
                  </div>
                </div>
              </div>

              <div className="flex flex-wrap items-center justify-between gap-3">
                <div className="flex flex-wrap items-center gap-4 text-[12px]" style={{ color: "var(--ink-2)" }}>
                  <label className="inline-flex items-center gap-1.5 cursor-pointer">
                    <input type="checkbox" checked={relativeTail} onChange={(e) => setRelativeTail(e.target.checked)} />
                    片尾 / 预告按距结尾相对时长对齐（适配不同集长）
                  </label>
                  <label className="inline-flex items-center gap-1.5 cursor-pointer">
                    <input type="checkbox" checked={overwriteManual} onChange={(e) => setOverwriteManual(e.target.checked)} />
                    覆盖已人工核验的集
                  </label>
                </div>

                <button
                  type="button"
                  onClick={handleApplyTemplate}
                  disabled={batchBusy || !templateSourceId || templateKinds.length === 0}
                  className="btn btn--accent py-1.5 px-4 text-[12px] min-h-[34px]"
                >
                  {batchBusy ? <RefreshCw className="w-3.5 h-3.5 animate-spin" /> : <Copy className="w-3.5 h-3.5" />}
                  套用到已选 {selectedIds.size} 集
                </button>
              </div>
            </div>
          )}
        </section>
      )}

      {/* Associated Episode Cards with 16:9 Still + Segment Ribbon + Click-to-Play */}
      <div className="flex flex-col gap-3">
        {filteredEpisodes.map(({ file, segments }) => {
          const epCode =
            file.seasonNumber != null && file.episodeNumber != null
              ? `S${String(file.seasonNumber).padStart(2, "0")}E${String(file.episodeNumber).padStart(2, "0")}`
              : undefined;
          const hasConflict = segments.some((s) => s.provenance.verificationState === "Conflicted");
          const allVerified = segments.length > 0 && segments.every((s) => s.provenance.verificationState === "UserVerified");
          const isSelected = selectedFileId === file.mediaFileId;
          const isChecked = selectedIds.has(file.mediaFileId);
          const isBusy = busyEpisodeId === file.mediaFileId;

          return (
            <div
              key={file.mediaFileId}
              className={`tn-episode-card p-3.5 sm:p-4 flex flex-col sm:flex-row gap-4 items-stretch sm:items-center ${
                isSelected || isChecked ? "ring-2 ring-[var(--accent)]" : ""
              }`}
              style={{
                borderLeft: hasConflict
                  ? "3px solid var(--danger)"
                  : allVerified
                    ? "3px solid var(--ok)"
                    : undefined
              }}
            >
              {selectMode && (
                <button
                  type="button"
                  onClick={() => toggleEpisodeSelected(file.mediaFileId)}
                  aria-label={`选择 ${file.title}`}
                  className="shrink-0 self-start sm:self-center p-1 rounded-[6px] cursor-pointer"
                  style={{ color: isChecked ? "var(--accent-text)" : "var(--ink-3)" }}
                >
                  {isChecked ? <CheckSquare className="w-5 h-5" /> : <Square className="w-5 h-5" />}
                </button>
              )}
              {/* Clickable 16:9 Still Thumbnail -> Opens Player Studio */}
              <button
                type="button"
                onClick={() => onOpenEpisode(file.mediaFileId)}
                className="text-left cursor-pointer focus:outline-none"
                aria-label={`播放并精修 ${epCode ?? ""} ${file.title}`}
              >
                <EpisodeStill
                  mediaFileId={file.mediaFileId}
                  episodeCode={epCode}
                  durationMs={file.durationMs}
                  title={file.title}
                />
              </button>

              {/* Middle: Title + Visual Segment Ribbon + Clickable Segment Marker Chips */}
              <div className="flex-1 min-w-0 flex flex-col gap-2.5">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div className="min-w-0 flex items-center gap-2 flex-wrap">
                    <button
                      type="button"
                      onClick={() => onOpenEpisode(file.mediaFileId)}
                      className="text-[15.5px] font-semibold truncate hover:underline cursor-pointer text-left"
                      style={{ color: "var(--ink)" }}
                    >
                      {file.title}
                    </button>
                    {file.hasSidecarNfo && (
                      <span
                        className="font-mono-tech text-[10px] px-1.5 py-0.5 rounded"
                        style={{ backgroundColor: "var(--surface-2)", color: "var(--ink-3)", border: "1px solid var(--line)" }}
                      >
                        NFO
                      </span>
                    )}
                    {file.hasSidecarEdl && (
                      <span
                        className="font-mono-tech text-[10px] font-semibold px-1.5 py-0.5 rounded"
                        style={{ backgroundColor: "var(--accent-soft)", color: "var(--accent-text)" }}
                      >
                        EDL
                      </span>
                    )}
                    {allVerified && (
                      <span
                        className="inline-flex items-center gap-1 font-mono-tech text-[10.5px] font-semibold px-1.5 py-0.5 rounded"
                        style={{ backgroundColor: "var(--ok-soft)", color: "var(--ok-fg)" }}
                      >
                        <CheckCircle2 className="w-3 h-3" /> 已锁定
                      </span>
                    )}
                    {hasConflict && (
                      <span
                        className="inline-flex items-center gap-1 font-mono-tech text-[10.5px] font-semibold px-1.5 py-0.5 rounded"
                        style={{ backgroundColor: "var(--danger-soft)", color: "var(--danger-fg)" }}
                      >
                        <AlertTriangle className="w-3 h-3" /> 冲突待复核
                      </span>
                    )}
                  </div>
                </div>

                {/* Proportional Visual Segment Ribbon (click any colored bar to jump straight to that segment!) */}
                <SegmentRibbon
                  segments={segments}
                  durationMs={file.durationMs}
                  onSelectSegment={(seg) => onOpenEpisode(file.mediaFileId, seg.kind, seg.startSeconds)}
                />

                {/* Clickable Associated Segment Markers */}
                {segments.length === 0 ? (
                  <div className="flex items-center gap-2 text-[12.5px]" style={{ color: "var(--ink-3)" }}>
                    <Sparkles className="w-3.5 h-3.5" />
                    <span>尚未标记任何片段 · 点击右侧「播放精修」边看边标入/出点</span>
                  </div>
                ) : (
                  <div className="flex flex-wrap items-center gap-2">
                    {segments.map((seg) => (
                      <button
                        key={seg.segmentId}
                        type="button"
                        onClick={() => onOpenEpisode(file.mediaFileId, seg.kind, seg.startSeconds)}
                        className="inline-flex items-center gap-1.5 px-2 py-1 rounded-[8px] transition-colors cursor-pointer hover:brightness-110"
                        style={{
                          backgroundColor: "var(--surface-2)",
                          border: "1px solid var(--line)"
                        }}
                        title={`点击播放并精修 ${SEGMENT_KIND_TOKENS[seg.kind]?.zh ?? seg.kind}`}
                      >
                        <KindChip kind={seg.kind} size="xs" />
                        <span className="font-mono-tech text-[11.5px] tabular-nums" style={{ color: "var(--ink)" }}>
                          {formatTimecode(seg.startSeconds)}–{formatTimecode(seg.endSeconds)}
                        </span>
                        <ProvenanceBadge
                          origin={seg.provenance.originKind}
                          label={seg.badge}
                          verification={seg.provenance.verificationState}
                        />
                      </button>
                    ))}
                  </div>
                )}
              </div>

              {/* Right CTA Button + Per-Episode Scoped Quick Actions */}
              <div className="flex sm:flex-col items-center sm:items-end justify-between sm:justify-center gap-2 shrink-0 pt-2 sm:pt-0 border-t sm:border-t-0 border-[var(--line)]">
                <button
                  type="button"
                  onClick={() => onOpenEpisode(file.mediaFileId)}
                  className={`btn text-[12.5px] py-2 px-3.5 min-h-[38px] ${
                    hasConflict ? "btn-danger-ghost" : "btn--secondary"
                  }`}
                >
                  {hasConflict ? (
                    <>
                      <AlertTriangle className="w-3.5 h-3.5" />
                      <span>复核冲突</span>
                    </>
                  ) : (
                    <>
                      <Scissors className="w-3.5 h-3.5" />
                      <span>播放与精修</span>
                    </>
                  )}
                </button>
                <div className="flex items-center gap-1">
                  <button
                    type="button"
                    disabled={isBusy}
                    onClick={() => handleSingleEpisodeAnalyze(file.mediaFileId, file.title)}
                    className="btn-ghost text-[11px] py-1 px-2 inline-flex items-center gap-1"
                    title="仅重分析本集（严格保护人工核验与墓碑锁）"
                  >
                    <RefreshCw className={`w-3 h-3 ${isBusy ? "animate-spin" : ""}`} />
                    <span>重分析</span>
                  </button>
                  <button
                    type="button"
                    disabled={isBusy}
                    onClick={() => handleSingleEpisodeProject(file.mediaFileId, file.title)}
                    className="btn-ghost text-[11px] py-1 px-2 inline-flex items-center gap-1"
                    title="仅投射本集到已启用播放器"
                  >
                    <Send className="w-3 h-3" />
                    <span>投射</span>
                  </button>
                </div>
              </div>
            </div>
          );
        })}
      </div>
    </div>
  );
}
