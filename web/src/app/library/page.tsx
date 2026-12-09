"use client";

import React, { Suspense, useCallback, useEffect, useMemo, useRef, useState } from "react";
import { useRouter, useSearchParams } from "next/navigation";
import {
  ChevronRight,
  Film,
  FolderSearch,
  Inbox,
  LayoutGrid,
  List,
  Play,
  Radio,
  RotateCcw,
  Search,
  X
} from "lucide-react";
import {
  apiFetch,
  FileWithSegmentsRow,
  formatTimecode,
  getApiBase,
  IngestStatusSnapshotDto,
  KIND_LABELS,
  openScopedScanModal,
  ORIGIN_LABELS,
  ReviewQueueResponseDto,
  SCAN_COMPLETED_EVENT,
  SegmentKind,
  SegmentOriginKind,
  SegmentVerificationState,
  SeriesCatalogItemDto
} from "@/lib/api";
import {
  EmptyState,
  Eyebrow,
  KindChip,
  Notice,
  ProvenanceBadge,
  SkeletonRows,
  SlidingSegmented
} from "@/components/ui";
import { SegmentRibbon } from "@/components/SegmentRibbon";
import { SeriesPosterCard } from "@/components/SeriesPosterCard";
import { SeriesDetailView } from "@/components/SeriesDetailView";
import { Workbench } from "@/components/Workbench";

const ORIGINS: SegmentOriginKind[] = [
  "ManualUser",
  "CentralRegistry",
  "ExternalSeed",
  "LocalAnalysis",
  "ThirdPartyPlatform"
];
const KINDS: SegmentKind[] = ["Intro", "Credits", "Recap", "Preview", "Commercial"];
const VERIFICATIONS: Array<{ value: SegmentVerificationState; label: string }> = [
  { value: "UserVerified", label: "人工确认" },
  { value: "AutoConfirmed", label: "多源一致" },
  { value: "Conflicted", label: "存在冲突" },
  { value: "Unverified", label: "未确认" }
];

type SortKey = "recent" | "title" | "year" | "coverage" | "conflicts";
type CoverageFilter = "all" | "covered" | "incomplete";
type MediaTypeFilter = "all" | "anime" | "series";

function LibraryInner() {
  const router = useRouter();
  const params = useSearchParams();
  const origin = params.get("origin") as SegmentOriginKind | null;
  const kind = params.get("kind") as SegmentKind | null;
  const verification = params.get("verification") as SegmentVerificationState | null;
  const seriesId = params.get("seriesId");
  const qParam = params.get("q") ?? "";
  const selectedFile = params.get("file");
  const viewParam = params.get("view");

  const [viewMode, setViewMode] = useState<"posters" | "episodes" | "review">(
    viewParam === "review" ? "review" : viewParam === "episodes" ? "episodes" : "posters"
  );
  const [reviewFilter, setReviewFilter] = useState<"all" | "Conflicted" | "LowConfidence" | "Uncovered">("all");
  const [reviewQueue, setReviewQueue] = useState<ReviewQueueResponseDto | null>(null);
  const [query, setQuery] = useState(qParam);
  const [yearFilter, setYearFilter] = useState<string>("all");
  const [mediaTypeFilter, setMediaTypeFilter] = useState<MediaTypeFilter>("all");
  const [coverageFilter, setCoverageFilter] = useState<CoverageFilter>("all");
  const [sortBy, setSortBy] = useState<SortKey>("recent");
  const [artworkVersion, setArtworkVersion] = useState(0);

  const [studioFocus, setStudioFocus] = useState<{ kind?: SegmentKind; seekSec?: number }>({});
  const [catalog, setCatalog] = useState<SeriesCatalogItemDto[] | null>(null);
  const [rows, setRows] = useState<FileWithSegmentsRow[] | null>(null);
  const [ingestStatus, setIngestStatus] = useState<IngestStatusSnapshotDto | null>(null);
  const [error, setError] = useState<string | null>(null);
  const searchInputRef = useRef<HTMLInputElement | null>(null);

  useEffect(() => {
    setQuery(qParam);
  }, [qParam]);

  // Global "/" shortcut focuses library search when studio modal is not open
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (selectedFile) return;
      if (e.key !== "/" || e.metaKey || e.ctrlKey || e.altKey) return;
      const tag = (e.target as HTMLElement | null)?.tagName;
      if (tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT") return;
      e.preventDefault();
      searchInputRef.current?.focus();
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [selectedFile]);

  const updateParams = useCallback(
    (patch: Record<string, string | null>) => {
      const next = new URLSearchParams(params.toString());
      for (const [k, v] of Object.entries(patch)) {
        if (v === null || v === "") {
          next.delete(k);
        } else {
          next.set(k, v);
        }
      }
      const qs = next.toString();
      router.replace(qs ? `/library/?${qs}` : "/library/", { scroll: false });
    },
    [params, router]
  );

  const clearAllFilters = () => {
    setQuery("");
    setYearFilter("all");
    setMediaTypeFilter("all");
    setCoverageFilter("all");
    const next = new URLSearchParams();
    if (selectedFile) next.set("file", selectedFile);
    const qs = next.toString();
    router.replace(qs ? `/library/?${qs}` : "/library/", { scroll: false });
  };

  const load = useCallback(() => {
    const qs = new URLSearchParams();
    if (seriesId) qs.set("seriesId", seriesId);
    if (origin) qs.set("origin", origin);
    if (kind) qs.set("kind", kind);
    if (verification) qs.set("verification", verification);
    if (qParam) qs.set("q", qParam);

    Promise.all([
      apiFetch<SeriesCatalogItemDto[]>("/series/catalog"),
      apiFetch<FileWithSegmentsRow[]>(`/files?${qs.toString()}`),
      apiFetch<IngestStatusSnapshotDto>("/ingest/status").catch(() => null),
      apiFetch<ReviewQueueResponseDto>("/segments/review-queue?limit=200").catch(() => null)
    ])
      .then(([cat, fileRows, ing, rq]) => {
        setCatalog(cat);
        setRows(fileRows);
        setIngestStatus(ing);
        setReviewQueue(rq);
        setError(null);
      })
      .catch((e) => setError(e instanceof Error ? e.message : "加载失败"));
  }, [seriesId, origin, kind, verification, qParam]);

  useEffect(() => {
    load();
    window.addEventListener(SCAN_COMPLETED_EVENT, load);
    return () => window.removeEventListener(SCAN_COMPLETED_EVENT, load);
  }, [load]);

  const availableYears = useMemo(() => {
    if (!catalog) return [];
    const set = new Set<number>();
    for (const item of catalog) {
      if (item.series.year) set.add(item.series.year);
    }
    return Array.from(set).sort((a, b) => b - a);
  }, [catalog]);

  // Series IDs matched by current episode-level filters (origin / kind / verification / q)
  const matchedSeriesIdsFromRows = useMemo(() => {
    if (!rows) return null;
    const set = new Set<string>();
    for (const r of rows) {
      if (r.file.seriesId) set.add(r.file.seriesId);
    }
    return set;
  }, [rows]);

  const hasEpisodeQueryFilters = Boolean(origin || kind || verification || qParam);

  const filteredCatalog = useMemo(() => {
    if (!catalog) return [];
    const kw = query.trim().toLowerCase();

    const list = catalog.filter((item) => {
      if (hasEpisodeQueryFilters && matchedSeriesIdsFromRows) {
        const titleHit =
          kw.length > 0 &&
          (item.series.title.toLowerCase().includes(kw) ||
            (item.series.originalTitle?.toLowerCase().includes(kw) ?? false) ||
            (item.series.englishTitle?.toLowerCase().includes(kw) ?? false));
        if (!matchedSeriesIdsFromRows.has(item.series.seriesId) && !titleHit) {
          return false;
        }
      } else if (kw.length > 0) {
        const hit =
          item.series.title.toLowerCase().includes(kw) ||
          (item.series.originalTitle?.toLowerCase().includes(kw) ?? false) ||
          (item.series.englishTitle?.toLowerCase().includes(kw) ?? false);
        if (!hit) return false;
      }

      if (yearFilter !== "all" && String(item.series.year ?? "") !== yearFilter) {
        return false;
      }

      if (mediaTypeFilter === "anime" && !item.series.isAnime) return false;
      if (mediaTypeFilter === "series" && item.series.isAnime) return false;

      if (coverageFilter === "covered" && item.coveragePercent < 100) return false;
      if (coverageFilter === "incomplete" && item.coveragePercent === 100 && item.conflictedSegmentCount === 0) {
        return false;
      }

      return true;
    });

    return [...list].sort((a, b) => {
      switch (sortBy) {
        case "title":
          return a.series.title.localeCompare(b.series.title, "zh-CN");
        case "year":
          return (b.series.year ?? 0) - (a.series.year ?? 0);
        case "coverage":
          return b.coveragePercent - a.coveragePercent || b.episodeCount - a.episodeCount;
        case "conflicts":
          return b.conflictedSegmentCount - a.conflictedSegmentCount || b.episodeCount - a.episodeCount;
        case "recent":
        default:
          return new Date(b.latestUpdatedUtc).getTime() - new Date(a.latestUpdatedUtc).getTime();
      }
    });
  }, [
    catalog,
    query,
    hasEpisodeQueryFilters,
    matchedSeriesIdsFromRows,
    yearFilter,
    mediaTypeFilter,
    coverageFilter,
    sortBy
  ]);

  const activeCatalogItem = useMemo(
    () => (seriesId && catalog ? catalog.find((c) => c.series.seriesId === seriesId) ?? null : null),
    [seriesId, catalog]
  );

  // Episodes belonging to the active series (or selected file's series) for Prev/Next switcher in Studio
  const studioSeriesEpisodes = useMemo(() => {
    if (!rows) return [];
    if (seriesId) {
      return [...rows].sort((a, b) => {
        const sa = a.file.seasonNumber ?? 999;
        const sb = b.file.seasonNumber ?? 999;
        if (sa !== sb) return sa - sb;
        return (a.file.episodeNumber ?? 9999) - (b.file.episodeNumber ?? 9999);
      });
    }
    if (!selectedFile) return [];
    const current = rows.find((r) => r.file.mediaFileId === selectedFile);
    if (!current?.file.seriesId) return [];
    return rows
      .filter((r) => r.file.seriesId === current.file.seriesId)
      .sort((a, b) => {
        const sa = a.file.seasonNumber ?? 999;
        const sb = b.file.seasonNumber ?? 999;
        if (sa !== sb) return sa - sb;
        return (a.file.episodeNumber ?? 9999) - (b.file.episodeNumber ?? 9999);
      });
  }, [rows, seriesId, selectedFile]);

  const openEpisodeStudio = useCallback(
    (mediaFileId: string, initialKind?: SegmentKind, initialSeekSeconds?: number) => {
      setStudioFocus({ kind: initialKind, seekSec: initialSeekSeconds });
      updateParams({ file: mediaFileId });
    },
    [updateParams]
  );

  const activeFilterCount = [
    origin,
    kind,
    verification,
    qParam,
    yearFilter !== "all" ? yearFilter : null,
    mediaTypeFilter !== "all" ? mediaTypeFilter : null,
    coverageFilter !== "all" ? coverageFilter : null
  ].filter(Boolean).length;

  const totalEpisodesInCatalog = useMemo(
    () => (catalog ?? []).reduce((acc, c) => acc + c.episodeCount, 0),
    [catalog]
  );

  return (
    <div className="max-w-[1440px] mx-auto px-4 sm:px-6 py-5 sm:py-6 flex flex-col gap-5">
      {/* If a specific series is selected, show the full Tofa-style Series Detail & Associated Segments Workspace */}
      {seriesId && activeCatalogItem ? (
        <SeriesDetailView
          catalogItem={activeCatalogItem}
          episodes={rows ?? []}
          selectedFileId={selectedFile}
          artworkVersion={artworkVersion}
          onBack={() => updateParams({ seriesId: null })}
          onOpenEpisode={openEpisodeStudio}
          onArtworkRefreshed={() => setArtworkVersion((v) => v + 1)}
          onDataChanged={load}
        />
      ) : (
        <>
          {/* Tofa-Style Compact Library Header Row */}
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="flex items-center gap-3 flex-wrap">
              <h1 className="font-display text-[22px] sm:text-[26px] tracking-tight" style={{ color: "var(--ink)" }}>
                剧集库
              </h1>
              <span className="font-mono-tech text-[12.5px] tabular-nums" style={{ color: "var(--ink-3)" }}>
                {catalog ? `${filteredCatalog.length} 部剧集 · ${totalEpisodesInCatalog} 集` : "加载中…"}
              </span>
              {ingestStatus?.watcherActive && (
                <span
                  className="inline-flex items-center gap-1.5 px-2.5 py-0.5 rounded-full text-[11px] font-medium"
                  style={{
                    backgroundColor: "color-mix(in srgb, var(--ok) 12%, var(--surface))",
                    border: "1px solid color-mix(in srgb, var(--ok) 30%, transparent)",
                    color: "var(--ok-fg)"
                  }}
                  title="新文件落地会自动经过写入稳定检测后即时分析并投射"
                >
                  <Radio className="w-3 h-3" />
                  即时入库监听中 ({ingestStatus.activeMountCount})
                  {ingestStatus.pendingStabilizingCount > 0 ? ` · ${ingestStatus.pendingStabilizingCount} 待稳定` : ""}
                </span>
              )}
            </div>

            <div className="flex flex-wrap items-center gap-2.5">
              <button
                type="button"
                onClick={() => openScopedScanModal({ scope: "AllMounts", mode: "Incremental" })}
                className="btn btn--secondary py-1.5 px-3 text-[12px] min-h-[34px]"
                title="首次建库或指定范围重建片段"
              >
                <FolderSearch className="w-3.5 h-3.5" />
                <span>指定范围扫描</span>
              </button>
              <SlidingSegmented
                ariaLabel="视图模式"
                value={viewMode}
                onChange={setViewMode}
                options={[
                  { value: "posters", label: "海报墙", icon: <LayoutGrid className="w-3.5 h-3.5" /> },
                  { value: "episodes", label: "单集列表", icon: <List className="w-3.5 h-3.5" /> },
                  {
                    value: "review",
                    label:
                      reviewQueue &&
                      reviewQueue.conflictedCount + reviewQueue.lowConfidenceCount + reviewQueue.uncoveredCount > 0
                        ? `待复核 (${reviewQueue.conflictedCount + reviewQueue.lowConfidenceCount + reviewQueue.uncoveredCount})`
                        : "待复核",
                    icon: <Inbox className="w-3.5 h-3.5" />
                  }
                ]}
              />
            </div>
          </div>

          {/* Tofa-Style Compact Filter & Sort Strip */}
          <section className="flex flex-col gap-3">
            <div className="flex flex-wrap items-center justify-between gap-2.5">
              {/* Left Compact Dropdown Filters */}
              <div className="flex flex-wrap items-center gap-2">
                <select
                  aria-label="按片段类型筛选"
                  value={kind ?? ""}
                  onChange={(e) => updateParams({ kind: e.target.value || null })}
                  className={`tn-filter-select ${kind ? "tn-filter-select--active" : ""}`}
                >
                  <option value="">全部片段类型</option>
                  {KINDS.map((k) => (
                    <option key={k} value={k}>
                      {KIND_LABELS[k]}
                    </option>
                  ))}
                </select>

                <select
                  aria-label="按来源血缘筛选"
                  value={origin ?? ""}
                  onChange={(e) => updateParams({ origin: e.target.value || null })}
                  className={`tn-filter-select ${origin ? "tn-filter-select--active" : ""}`}
                >
                  <option value="">全部血缘来源</option>
                  {ORIGINS.map((o) => (
                    <option key={o} value={o}>
                      {ORIGIN_LABELS[o]}
                    </option>
                  ))}
                </select>

                <select
                  aria-label="按校验状态筛选"
                  value={verification ?? ""}
                  onChange={(e) => updateParams({ verification: e.target.value || null })}
                  className={`tn-filter-select ${verification ? "tn-filter-select--active" : ""}`}
                >
                  <option value="">全部校验状态</option>
                  {VERIFICATIONS.map((v) => (
                    <option key={v.value} value={v.value}>
                      {v.label}
                    </option>
                  ))}
                </select>

                {availableYears.length > 0 && (
                  <select
                    aria-label="按年份筛选"
                    value={yearFilter}
                    onChange={(e) => setYearFilter(e.target.value)}
                    className={`tn-filter-select ${yearFilter !== "all" ? "tn-filter-select--active" : ""}`}
                  >
                    <option value="all">全部年份</option>
                    {availableYears.map((y) => (
                      <option key={y} value={String(y)}>
                        {y} 年
                      </option>
                    ))}
                  </select>
                )}

                <select
                  aria-label="按作品类型筛选"
                  value={mediaTypeFilter}
                  onChange={(e) => setMediaTypeFilter(e.target.value as MediaTypeFilter)}
                  className={`tn-filter-select ${mediaTypeFilter !== "all" ? "tn-filter-select--active" : ""}`}
                >
                  <option value="all">全部类型</option>
                  <option value="anime">动画 Anime</option>
                  <option value="series">剧集 Series</option>
                </select>

                {activeFilterCount > 0 && (
                  <button
                    type="button"
                    onClick={clearAllFilters}
                    className="btn btn--ghost py-1 px-2.5 text-[12px] min-h-[34px]"
                  >
                    <RotateCcw className="w-3.5 h-3.5" /> 重置 ({activeFilterCount})
                  </button>
                )}
              </div>

              {/* Right Quick Search + Coverage Pill + Sort */}
              <div className="flex flex-wrap items-center gap-2">
                <form
                  onSubmit={(e) => {
                    e.preventDefault();
                    updateParams({ q: query.trim() || null });
                  }}
                  className="relative w-full sm:w-[210px]"
                >
                  <Search
                    className="w-3.5 h-3.5 absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none"
                    style={{ color: "var(--ink-3)" }}
                  />
                  <input
                    ref={searchInputRef}
                    value={query}
                    onChange={(e) => setQuery(e.target.value)}
                    placeholder="过滤剧集或单集…"
                    className="input-cw min-h-[34px] h-[34px] py-1 pl-8 pr-8 text-[12.5px]"
                  />
                  {query ? (
                    <button
                      type="button"
                      onClick={() => {
                        setQuery("");
                        updateParams({ q: null });
                      }}
                      className="absolute right-2.5 top-1/2 -translate-y-1/2 cursor-pointer"
                      style={{ color: "var(--ink-3)" }}
                      aria-label="清除搜索关键词"
                    >
                      <X className="w-3.5 h-3.5" />
                    </button>
                  ) : (
                    <kbd
                      className="hidden sm:inline-flex items-center justify-center absolute right-2.5 top-1/2 -translate-y-1/2 px-1 py-0.5 rounded font-mono-tech text-[10px] pointer-events-none"
                      style={{
                        backgroundColor: "var(--surface-2)",
                        border: "1px solid var(--line)",
                        color: "var(--ink-3)"
                      }}
                    >
                      /
                    </kbd>
                  )}
                </form>

                {/* Tofa-style Coverage Status Segmented Pill */}
                <div
                  className="inline-flex items-center p-0.5 rounded-[9px]"
                  style={{ backgroundColor: "var(--surface)", border: "1px solid var(--line-strong)" }}
                  role="group"
                  aria-label="覆盖状态筛选"
                >
                  {(
                    [
                      { id: "all", label: "全部" },
                      { id: "covered", label: "已覆盖" },
                      { id: "incomplete", label: "待完善" }
                    ] as const
                  ).map((tab) => {
                    const active = coverageFilter === tab.id;
                    return (
                      <button
                        key={tab.id}
                        type="button"
                        onClick={() => setCoverageFilter(tab.id)}
                        className="px-2.5 py-1 rounded-[7px] text-[12px] font-medium cursor-pointer transition-colors"
                        style={
                          active
                            ? { backgroundColor: "var(--accent)", color: "var(--on-accent)" }
                            : { color: "var(--ink-3)" }
                        }
                      >
                        {tab.label}
                      </button>
                    );
                  })}
                </div>

                <select
                  aria-label="剧集排序方式"
                  value={sortBy}
                  onChange={(e) => setSortBy(e.target.value as SortKey)}
                  className="tn-filter-select"
                >
                  <option value="recent">最近更新</option>
                  <option value="title">标题 A-Z</option>
                  <option value="year">年份新到旧</option>
                  <option value="coverage">覆盖率优先</option>
                  <option value="conflicts">冲突优先</option>
                </select>
              </div>
            </div>
          </section>

          {error && <Notice tone="error">{error}</Notice>}

          {/* Loading Skeleton */}
          {catalog === null && !error && (
            <div className="grid grid-cols-2 sm:grid-cols-3 md:grid-cols-4 lg:grid-cols-5 xl:grid-cols-6 gap-4">
              {Array.from({ length: 12 }).map((_, i) => (
                <div key={i} className="flex flex-col gap-2">
                  <div className="aspect-[2/3] rounded-[11px] tn-skeleton" />
                  <div className="h-3.5 w-4/5 rounded tn-skeleton" />
                  <div className="h-3 w-1/2 rounded tn-skeleton" />
                </div>
              ))}
            </div>
          )}

          {/* VIEW 1: TOFA-STYLE SERIES POSTER WALL */}
          {catalog !== null && viewMode === "posters" && (
            <>
              {filteredCatalog.length === 0 ? (
                <EmptyState
                  title="没有匹配的剧集海报"
                  body="可以重置筛选条件，或在「连接与策略」配置存储挂载并点击右上角「立即扫描分析」收录剧集。"
                  action={
                    activeFilterCount > 0 ? (
                      <button type="button" onClick={clearAllFilters} className="btn btn--secondary">
                        <RotateCcw className="w-3.5 h-3.5" /> 清除全部筛选
                      </button>
                    ) : undefined
                  }
                />
              ) : (
                <section
                  aria-label="剧集海报墙"
                  className="grid grid-cols-2 sm:grid-cols-3 md:grid-cols-4 lg:grid-cols-5 xl:grid-cols-6 2xl:grid-cols-7 gap-x-4 gap-y-6"
                >
                  {filteredCatalog.map((item, idx) => (
                    <SeriesPosterCard
                      key={item.series.seriesId}
                      item={item}
                      index={idx}
                      artworkVersion={artworkVersion}
                      onSelect={(id) => updateParams({ seriesId: id })}
                    />
                  ))}
                </section>
              )}
            </>
          )}

          {/* VIEW 2: FLAT EPISODE LIST WITH MINI STILLS & INTERACTIVE SEGMENT RIBBON */}
          {rows !== null && viewMode === "episodes" && (
            <section className="flex flex-col gap-3">
              {rows.length === 0 ? (
                <EmptyState
                  title="没有符合条件的单集"
                  body="可以清除当前筛选条件，或前往「连接与策略」添加存储挂载后启动扫描。"
                  action={
                    activeFilterCount > 0 ? (
                      <button type="button" onClick={clearAllFilters} className="btn btn--secondary">
                        <RotateCcw className="w-3.5 h-3.5" /> 重置筛选条件
                      </button>
                    ) : undefined
                  }
                />
              ) : (
                <div className="card p-0 overflow-hidden">
                  <div
                    className="hidden md:grid grid-cols-[148px_minmax(0,1.4fr)_minmax(0,2.8fr)_110px] gap-5 px-5 py-3 font-mono-tech text-[11px] font-semibold uppercase"
                    style={{
                      backgroundColor: "var(--surface-2)",
                      color: "var(--ink-3)",
                      borderBottom: "1px solid var(--line)"
                    }}
                  >
                    <span>STILL</span>
                    <span>EPISODE</span>
                    <span>SEGMENT RIBBON · PROVENANCE</span>
                    <span className="text-right">ACTION</span>
                  </div>

                  <div className="tn-divide-y">
                    {rows.map(({ file, segments }) => {
                      const epCode =
                        file.seasonNumber != null && file.episodeNumber != null
                          ? `S${String(file.seasonNumber).padStart(2, "0")}E${String(file.episodeNumber).padStart(2, "0")}`
                          : undefined;
                      const isSelected = selectedFile === file.mediaFileId;

                      return (
                        <div
                          key={file.mediaFileId}
                          className={`group grid md:grid-cols-[148px_minmax(0,1.4fr)_minmax(0,2.8fr)_110px] gap-3.5 md:gap-5 px-4 sm:px-5 py-3.5 items-center transition-colors border-l-[3px] ${
                            isSelected
                              ? "border-l-[var(--accent)]"
                              : "border-l-transparent hover:border-l-[var(--accent)] hover:bg-[var(--surface-2)]"
                          }`}
                          style={isSelected ? { backgroundColor: "var(--accent-soft)" } : undefined}
                        >
                          {/* Mini 16:9 Still */}
                          <button
                            type="button"
                            onClick={() => openEpisodeStudio(file.mediaFileId)}
                            className="relative w-full md:w-[148px] aspect-video rounded-[8px] overflow-hidden bg-slate-900 border border-white/10 cursor-pointer group/st"
                            aria-label={`播放 ${file.title}`}
                          >
                            <div className="absolute inset-0 flex items-center justify-center text-slate-600">
                              <Film className="w-5 h-5" />
                            </div>
                            {/* eslint-disable-next-line @next/next/no-img-element */}
                            <img
                              src={`${getApiBase()}/files/${file.mediaFileId}/still`}
                              alt={file.title}
                              loading="lazy"
                              className="relative z-10 w-full h-full object-cover"
                              onError={(e) => {
                                e.currentTarget.style.display = "none";
                              }}
                            />
                            <span className="absolute inset-0 z-20 flex items-center justify-center bg-black/25 opacity-0 group-hover/st:opacity-100 transition-opacity">
                              <span
                                className="w-8 h-8 rounded-full flex items-center justify-center"
                                style={{ backgroundColor: "var(--accent)", color: "var(--on-accent)" }}
                              >
                                <Play className="w-3.5 h-3.5 fill-current ml-0.5" />
                              </span>
                            </span>
                          </button>

                          {/* Episode Meta */}
                          <div className="min-w-0">
                            <div className="flex items-center gap-1.5 font-mono-tech text-[11px]" style={{ color: "var(--ink-3)" }}>
                              {file.seriesId ? (
                                <button
                                  type="button"
                                  onClick={() => updateParams({ seriesId: file.seriesId! })}
                                  className="hover:underline truncate cursor-pointer"
                                  style={{ color: "var(--accent-text)" }}
                                >
                                  {file.seriesTitle ?? "未归属剧集"}
                                </button>
                              ) : (
                                <span className="truncate">{file.seriesTitle ?? "未归属剧集"}</span>
                              )}
                              {epCode && <span className="shrink-0">· {epCode}</span>}
                            </div>
                            <button
                              type="button"
                              onClick={() => openEpisodeStudio(file.mediaFileId)}
                              className="text-[14.5px] font-semibold mt-0.5 truncate block max-w-full hover:underline cursor-pointer text-left"
                              style={{ color: "var(--ink)" }}
                            >
                              {file.title}
                            </button>
                            <div className="flex flex-wrap items-center gap-1.5 mt-1.5">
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
                            </div>
                          </div>

                          {/* Segment Ribbon + Chips */}
                          <div className="flex flex-col gap-2 min-w-0">
                            <SegmentRibbon
                              segments={segments}
                              durationMs={file.durationMs}
                              onSelectSegment={(seg) => openEpisodeStudio(file.mediaFileId, seg.kind, seg.startSeconds)}
                            />
                            {segments.length === 0 ? (
                              <span className="text-[12px]" style={{ color: "var(--ink-3)" }}>
                                尚无时间轴 · 点击播放精修手动标记
                              </span>
                            ) : (
                              <div className="flex flex-wrap gap-1.5">
                                {segments.map((s) => (
                                  <button
                                    key={s.segmentId}
                                    type="button"
                                    onClick={() => openEpisodeStudio(file.mediaFileId, s.kind, s.startSeconds)}
                                    className="inline-flex items-center gap-1.5 cursor-pointer hover:opacity-85"
                                  >
                                    <KindChip kind={s.kind} size="xs" />
                                    <span className="font-mono-tech text-[11.5px] tabular-nums" style={{ color: "var(--ink)" }}>
                                      {formatTimecode(s.startSeconds)}–{formatTimecode(s.endSeconds)}
                                    </span>
                                    <ProvenanceBadge
                                      origin={s.provenance.originKind}
                                      label={s.badge}
                                      verification={s.provenance.verificationState}
                                    />
                                  </button>
                                ))}
                              </div>
                            )}
                          </div>

                          {/* Duration & Edit CTA */}
                          <div className="flex md:flex-col items-center md:items-end justify-between md:justify-center gap-1.5">
                            <span className="font-mono-tech text-[12px] tabular-nums" style={{ color: "var(--ink-2)" }}>
                              {formatTimecode(file.durationMs / 1000)}
                            </span>
                            <button
                              type="button"
                              onClick={() => openEpisodeStudio(file.mediaFileId)}
                              className="inline-flex items-center gap-1 font-mono-tech text-[11.5px] font-semibold cursor-pointer hover:underline"
                              style={{ color: "var(--accent-text)" }}
                            >
                              播放精修 <ChevronRight className="w-3.5 h-3.5" />
                            </button>
                          </div>
                        </div>
                      );
                    })}
                  </div>
                </div>
              )}

              <Eyebrow>
                {rows.length} EPISODES · {filteredCatalog.length} SERIES
              </Eyebrow>
            </section>
          )}

          {/* VIEW 3: PRIORITIZED REVIEW QUEUE INBOX (conflicts -> low confidence -> uncovered) */}
          {viewMode === "review" && (
            <section className="flex flex-col gap-3">
              <div className="flex flex-wrap items-center justify-between gap-2.5">
                <div className="flex flex-wrap items-center gap-1.5">
                  {(
                    [
                      {
                        id: "all" as const,
                        label: `全部 (${
                          reviewQueue
                            ? reviewQueue.conflictedCount + reviewQueue.lowConfidenceCount + reviewQueue.uncoveredCount
                            : 0
                        })`
                      },
                      { id: "Conflicted" as const, label: `存在冲突 (${reviewQueue?.conflictedCount ?? 0})` },
                      { id: "LowConfidence" as const, label: `低置信度 (${reviewQueue?.lowConfidenceCount ?? 0})` },
                      { id: "Uncovered" as const, label: `尚未覆盖 (${reviewQueue?.uncoveredCount ?? 0})` }
                    ] as const
                  ).map((tab) => {
                    const active = reviewFilter === tab.id;
                    return (
                      <button
                        key={tab.id}
                        type="button"
                        onClick={() => setReviewFilter(tab.id)}
                        className="px-3 py-1.5 rounded-[8px] text-[12px] font-medium cursor-pointer transition-colors"
                        style={
                          active
                            ? { backgroundColor: "var(--accent)", color: "var(--on-accent)" }
                            : { backgroundColor: "var(--surface-2)", color: "var(--ink-2)", border: "1px solid var(--line)" }
                        }
                      >
                        {tab.label}
                      </button>
                    );
                  })}
                </div>
                {reviewQueue && (
                  <span className="font-mono-tech text-[11.5px] tabular-nums" style={{ color: "var(--ink-3)" }}>
                    已人工确认 {reviewQueue.verifiedFiles} / {reviewQueue.totalFiles} 集 · 保存后自动进入基准测试集
                  </span>
                )}
              </div>

              {(() => {
                const items = (reviewQueue?.items ?? []).filter(
                  (it) => reviewFilter === "all" || it.reason === reviewFilter
                );
                if (items.length === 0) {
                  return (
                    <EmptyState
                      title="待复核队列已清空"
                      body="当前筛选条件下没有冲突、低置信度或未覆盖的文件。已人工确认的片段可在「设置 → 精度基准」导出为脱敏回归数据集。"
                    />
                  );
                }
                return (
                  <div className="card p-0 overflow-hidden">
                    <div className="tn-divide-y">
                      {items.map((item, idx) => {
                        const reasonTone =
                          item.reason === "Conflicted"
                            ? { bg: "var(--danger-soft)", fg: "var(--danger-fg)", label: "多源冲突" }
                            : item.reason === "LowConfidence"
                              ? { bg: "var(--warn-soft)", fg: "var(--warn-fg)", label: "低置信度" }
                              : { bg: "var(--surface-2)", fg: "var(--ink-2)", label: "尚未覆盖" };

                        return (
                          <div
                            key={`${item.mediaFileId}-${item.kind ?? "none"}-${idx}`}
                            className="px-4 py-3 flex flex-wrap items-center justify-between gap-3 transition-colors hover:bg-[var(--surface-2)]"
                          >
                            <div className="flex flex-wrap items-center gap-2.5 min-w-0">
                              <span
                                className="px-2 py-0.5 rounded-full text-[11px] font-semibold shrink-0"
                                style={{ backgroundColor: reasonTone.bg, color: reasonTone.fg }}
                              >
                                {reasonTone.label}
                              </span>
                              <span className="font-medium text-[13.5px] truncate" style={{ color: "var(--ink)" }}>
                                {item.seriesTitle}
                              </span>
                              <span className="font-mono-tech text-[12px]" style={{ color: "var(--ink-3)" }}>
                                {item.episodeLabel}
                              </span>
                              {item.kind && <KindChip kind={item.kind} size="xs" />}
                              {item.startSeconds != null && item.endSeconds != null && (
                                <span className="font-mono-tech text-[12px] tabular-nums" style={{ color: "var(--ink-2)" }}>
                                  {formatTimecode(item.startSeconds)}–{formatTimecode(item.endSeconds)}
                                </span>
                              )}
                              {item.confidence != null && (
                                <span className="font-mono-tech text-[11.5px] tabular-nums" style={{ color: "var(--ink-3)" }}>
                                  置信度 {(item.confidence * 100).toFixed(0)}%
                                  {item.providerId ? ` · ${item.providerId}` : ""}
                                </span>
                              )}
                            </div>
                            <button
                              type="button"
                              onClick={() => openEpisodeStudio(item.mediaFileId, item.kind, item.startSeconds)}
                              className="btn btn--soft-accent btn--sm"
                            >
                              <Play className="w-3 h-3" />
                              打开精修台核对
                            </button>
                          </div>
                        );
                      })}
                    </div>
                  </div>
                );
              })()}
            </section>
          )}
        </>
      )}

      {/* Full-Viewport Cinema Video Player & Segment Workbench Modal */}
      {selectedFile && (
        <Workbench
          mediaFileId={selectedFile}
          initialKind={studioFocus.kind}
          initialSeekSeconds={studioFocus.seekSec}
          seriesEpisodes={studioSeriesEpisodes}
          onSelectEpisode={(nextId) => {
            setStudioFocus({});
            updateParams({ file: nextId });
          }}
          onClose={() => {
            setStudioFocus({});
            updateParams({ file: null });
          }}
          onChanged={load}
        />
      )}
    </div>
  );
}

export default function LibraryPage() {
  return (
    <Suspense
      fallback={
        <div className="max-w-[1440px] mx-auto px-6 py-10">
          <div className="card">
            <SkeletonRows count={4} />
          </div>
        </div>
      }
    >
      <LibraryInner />
    </Suspense>
  );
}
