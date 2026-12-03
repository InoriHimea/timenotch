"use client";

import React, { Suspense, useCallback, useEffect, useMemo, useState } from "react";
import { useRouter, useSearchParams } from "next/navigation";
import { FolderTree, List, RotateCcw, Search } from "lucide-react";
import {
  apiFetch,
  FileWithSegmentsRow,
  formatTimecode,
  MediaSeriesDto,
  ORIGIN_LABELS,
  SCAN_COMPLETED_EVENT,
  SegmentKind,
  SegmentOriginKind,
  SegmentVerificationState
} from "@/lib/api";
import { EmptyState, Eyebrow, KindChip, Notice, PageHeader, ProvenanceBadge } from "@/components/ui";
import { Workbench } from "@/components/Workbench";

const ORIGINS: SegmentOriginKind[] = ["ManualUser", "CentralRegistry", "ExternalSeed", "LocalAnalysis", "ThirdPartyPlatform"];
const KINDS: SegmentKind[] = ["Intro", "Credits", "Recap", "Preview", "Commercial"];
const VERIFICATIONS: Array<{ value: SegmentVerificationState; label: string }> = [
  { value: "UserVerified", label: "人工确认" },
  { value: "AutoConfirmed", label: "多源一致" },
  { value: "Conflicted", label: "存在冲突" },
  { value: "Unverified", label: "未确认" }
];

function LibraryInner() {
  const router = useRouter();
  const params = useSearchParams();
  const origin = params.get("origin") as SegmentOriginKind | null;
  const kind = params.get("kind") as SegmentKind | null;
  const verification = params.get("verification") as SegmentVerificationState | null;
  const seriesId = params.get("seriesId");
  const qParam = params.get("q") ?? "";
  const selectedFile = params.get("file");

  const [viewMode, setViewMode] = useState<"episodes" | "series">("episodes");
  const [query, setQuery] = useState(qParam);
  const [seriesList, setSeriesList] = useState<MediaSeriesDto[]>([]);
  const [rows, setRows] = useState<FileWithSegmentsRow[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    setQuery(qParam);
  }, [qParam]);

  const updateParam = useCallback(
    (key: string, value: string | null, toggle = false) => {
      const next = new URLSearchParams(params.toString());
      if (value === null || (toggle && next.get(key) === value)) {
        next.delete(key);
      } else {
        next.set(key, value);
      }
      const qs = next.toString();
      router.replace(qs ? `/library/?${qs}` : "/library/", { scroll: false });
    },
    [params, router]
  );

  const clearAllFilters = () => {
    setQuery("");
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
      apiFetch<FileWithSegmentsRow[]>(`/files?${qs.toString()}`),
      apiFetch<MediaSeriesDto[]>("/series").catch(() => [])
    ])
      .then(([fileRows, allSeries]) => {
        setRows(fileRows);
        setSeriesList(allSeries);
        setError(null);
      })
      .catch((e) => setError(e instanceof Error ? e.message : "加载失败"));
  }, [seriesId, origin, kind, verification, qParam]);

  useEffect(() => {
    load();
    window.addEventListener(SCAN_COMPLETED_EVENT, load);
    return () => window.removeEventListener(SCAN_COMPLETED_EVENT, load);
  }, [load]);

  const seriesById = useMemo(
    () => new Map(seriesList.map((s) => [s.seriesId, s])),
    [seriesList]
  );

  const groupedBySeries = useMemo(() => {
    if (!rows) return [];
    const map = new Map<string, { series: MediaSeriesDto | null; title: string; items: FileWithSegmentsRow[] }>();
    for (const row of rows) {
      const key = row.file.seriesId ?? "__ungrouped__";
      let entry = map.get(key);
      if (!entry) {
        const meta = row.file.seriesId ? (seriesById.get(row.file.seriesId) ?? null) : null;
        entry = {
          series: meta,
          title: meta?.title ?? row.file.seriesTitle ?? "未归属剧集 / 电影",
          items: []
        };
        map.set(key, entry);
      }
      entry.items.push(row);
    }
    return Array.from(map.entries()).map(([key, val]) => ({ key, ...val }));
  }, [rows, seriesById]);

  const hasActiveFilters = Boolean(seriesId || origin || kind || verification || qParam);
  const activeSeriesMeta = seriesId ? seriesById.get(seriesId) : null;

  return (
    <div>
      <PageHeader
        eyebrow="LIBRARY · 剧集分组与时间轴精修"
        title="剧集与时间轴精修"
        lead="支持「单集列表」与「剧集分组」双视图切换。点击任意一集进入广播级精修台（支持 [ / ] / , / . 键盘微调与 Cmd+S 快捷保存）。"
        actions={
          <div className="cw-segmented">
            <button
              type="button"
              onClick={() => setViewMode("episodes")}
              className={`cw-seg-item ${viewMode === "episodes" ? "cw-seg-item-active" : ""}`}
            >
              <List className="w-3.5 h-3.5" /> 单集列表
            </button>
            <button
              type="button"
              onClick={() => setViewMode("series")}
              className={`cw-seg-item ${viewMode === "series" ? "cw-seg-item-active" : ""}`}
            >
              <FolderTree className="w-3.5 h-3.5" /> 剧集分组 ({groupedBySeries.length})
            </button>
          </div>
        }
      />

      <div className="max-w-[1380px] mx-auto px-5 sm:px-6 flex flex-col gap-6">
        {/* Filter Card */}
        <section className="cw-card flex flex-col gap-4">
          <div className="flex flex-col sm:flex-row gap-3">
            <form
              onSubmit={(e) => {
                e.preventDefault();
                updateParam("q", query.trim() || null, false);
              }}
              className="relative flex-1"
            >
              <Search
                className="w-4 h-4 absolute left-3.5 top-1/2 -translate-y-1/2"
                style={{ color: "var(--tn-text-muted)" }}
              />
              <input
                value={query}
                onChange={(e) => setQuery(e.target.value)}
                placeholder="按作品名、单集标题或相对路径搜索，回车确认"
                className="input-cw pl-10"
              />
            </form>
            {hasActiveFilters && (
              <button type="button" onClick={clearAllFilters} className="btn-ghost shrink-0">
                <RotateCcw className="w-3.5 h-3.5" /> 清除筛选
              </button>
            )}
          </div>

          {activeSeriesMeta && (
            <div className="flex flex-wrap items-center gap-2">
              <span className="font-mono-tech text-[11px]" style={{ color: "var(--tn-text-muted)" }}>
                SERIES
              </span>
              <button
                type="button"
                onClick={() => updateParam("seriesId", null, false)}
                className="pill-outline pill-outline-active"
              >
                {activeSeriesMeta.title} ×
              </button>
            </div>
          )}

          <div className="flex flex-col gap-3 pt-1">
            <div className="flex flex-wrap items-center gap-2">
              <span className="font-mono-tech text-[11px] w-[66px]" style={{ color: "var(--tn-text-muted)" }}>
                ORIGIN
              </span>
              {ORIGINS.map((o) => (
                <button
                  key={o}
                  type="button"
                  onClick={() => updateParam("origin", o, true)}
                  className={`pill-outline ${origin === o ? "pill-outline-active" : ""}`}
                >
                  {ORIGIN_LABELS[o]}
                </button>
              ))}
            </div>
            <div className="flex flex-wrap items-center gap-2">
              <span className="font-mono-tech text-[11px] w-[66px]" style={{ color: "var(--tn-text-muted)" }}>
                KIND
              </span>
              {KINDS.map((k) => (
                <button key={k} type="button" onClick={() => updateParam("kind", k, true)} className="cursor-pointer">
                  <KindChip kind={k} active={kind === k} />
                </button>
              ))}
            </div>
            <div className="flex flex-wrap items-center gap-2">
              <span className="font-mono-tech text-[11px] w-[66px]" style={{ color: "var(--tn-text-muted)" }}>
                STATE
              </span>
              {VERIFICATIONS.map((v) => (
                <button
                  key={v.value}
                  type="button"
                  onClick={() => updateParam("verification", v.value, true)}
                  className={`pill-outline ${verification === v.value ? "pill-outline-active" : ""}`}
                >
                  {v.label}
                </button>
              ))}
            </div>
          </div>
        </section>

        {selectedFile && (
          <Workbench
            mediaFileId={selectedFile}
            onClose={() => updateParam("file", null, false)}
            onChanged={load}
          />
        )}

        <section>
          {error && <Notice tone="error">{error}</Notice>}
          {rows && rows.length === 0 && (
            <EmptyState
              title="没有符合条件的剧集"
              body="如果媒体库还是空的，请先到「连接与策略」添加本地、NFS 或 SMB 挂载，再点击右上角「立即扫描分析」。"
            />
          )}

          {/* Series Grouped View (F-009) */}
          {rows && rows.length > 0 && viewMode === "series" && (
            <div className="grid md:grid-cols-2 xl:grid-cols-3 gap-4">
              {groupedBySeries.map((g) => {
                const segCount = g.items.reduce((acc, r) => acc + r.segments.length, 0);
                const coveredCount = g.items.filter((r) => r.segments.length > 0).length;
                const pct = g.items.length > 0 ? Math.round((coveredCount / g.items.length) * 100) : 0;
                const pids = g.series?.providerIds;
                return (
                  <div key={g.key} className="cw-card cw-card-interactive flex flex-col gap-3">
                    <div className="flex items-start justify-between gap-2">
                      <div className="min-w-0">
                        <div className="font-display text-[18px] truncate" style={{ color: "var(--tn-text)" }}>
                          {g.title}
                        </div>
                        {g.series?.originalTitle && g.series.originalTitle !== g.title && (
                          <div className="text-[12px] truncate mt-0.5" style={{ color: "var(--tn-text-muted)" }}>
                            {g.series.originalTitle}
                          </div>
                        )}
                      </div>
                      {g.series?.year && (
                        <span className="font-mono-tech text-[11px] shrink-0" style={{ color: "var(--tn-text-muted)" }}>
                          {g.series.year}
                        </span>
                      )}
                    </div>

                    {pids && (
                      <div className="flex flex-wrap gap-1.5 font-mono-tech text-[10px]">
                        {pids.tmdbId && <span className="chip-accent">TMDB:{pids.tmdbId}</span>}
                        {pids.tvdbId && <span className="chip-accent">TVDB:{pids.tvdbId}</span>}
                        {pids.malId && <span className="chip-accent">MAL:{pids.malId}</span>}
                        {pids.bangumiId && <span className="chip-accent">BGM:{pids.bangumiId}</span>}
                      </div>
                    )}

                    <div>
                      <div className="flex justify-between font-mono-tech text-[11px] mb-1.5" style={{ color: "var(--tn-text-secondary)" }}>
                        <span>{g.items.length} 集 · {segCount} 片段</span>
                        <span style={{ color: "var(--tn-accent)" }}>{pct}% 已覆盖</span>
                      </div>
                      <div className="h-[7px] rounded-full overflow-hidden" style={{ backgroundColor: "var(--tn-card-well)" }}>
                        <div className="h-full rounded-full bg-aurora" style={{ width: `${pct}%` }} />
                      </div>
                    </div>

                    <div className="cw-card-footer justify-between">
                      {g.series ? (
                        <button
                          type="button"
                          onClick={() => {
                            updateParam("seriesId", g.series!.seriesId, false);
                            setViewMode("episodes");
                          }}
                          className="btn-secondary-link"
                        >
                          查看本剧单集 ({g.items.length})
                        </button>
                      ) : (
                        <button
                          type="button"
                          onClick={() => setViewMode("episodes")}
                          className="btn-secondary-link"
                        >
                          切换单集列表
                        </button>
                      )}
                      {g.items[0] && (
                        <button
                          type="button"
                          onClick={() => {
                            updateParam("file", g.items[0].file.mediaFileId, false);
                            window.scrollTo({ top: 0, behavior: "smooth" });
                          }}
                          className="btn-ghost py-1.5 px-3 text-[12px]"
                        >
                          精修首集
                        </button>
                      )}
                    </div>
                  </div>
                );
              })}
            </div>
          )}

          {/* Episode Flat Table View */}
          {rows && rows.length > 0 && viewMode === "episodes" && (
            <div className="cw-card p-0 overflow-hidden">
              <div
                className="hidden md:grid grid-cols-[minmax(0,2fr)_minmax(0,3fr)_110px] gap-6 px-5 py-3 font-mono-tech text-[11px] uppercase"
                style={{
                  backgroundColor: "var(--tn-card-well)",
                  color: "var(--tn-text-muted)",
                  borderBottom: "1px solid var(--tn-border)"
                }}
              >
                <span>EPISODE</span>
                <span>SEGMENTS · PROVENANCE</span>
                <span className="text-right">DURATION</span>
              </div>
              <div className="divide-y" style={{ borderColor: "var(--tn-border)" }}>
                {rows.map(({ file, segments }) => {
                  const isSelected = selectedFile === file.mediaFileId;
                  return (
                    <button
                      key={file.mediaFileId}
                      type="button"
                      onClick={() => {
                        if (isSelected) {
                          updateParam("file", null, false);
                        } else {
                          updateParam("file", file.mediaFileId, false);
                          window.scrollTo({ top: 0, behavior: "smooth" });
                        }
                      }}
                      className="w-full text-left grid md:grid-cols-[minmax(0,2fr)_minmax(0,3fr)_110px] gap-3 md:gap-6 px-5 py-4 transition-colors cursor-pointer hover:bg-[var(--tn-surface-2)]"
                      style={
                        isSelected
                          ? {
                              backgroundColor: "var(--tn-accent-soft)",
                              borderLeft: "3px solid var(--tn-accent)"
                            }
                          : undefined
                      }
                    >
                      <div className="min-w-0">
                        <div className="font-mono-tech text-[11.5px]" style={{ color: "var(--tn-text-muted)" }}>
                          {file.seriesTitle ?? "未归属剧集"}
                          {file.seasonNumber != null &&
                            file.episodeNumber != null &&
                            ` · S${String(file.seasonNumber).padStart(2, "0")}E${String(file.episodeNumber).padStart(2, "0")}`}
                        </div>
                        <div className="text-[15.5px] font-medium mt-0.5 truncate" style={{ color: "var(--tn-text)" }}>
                          {file.title}
                        </div>
                        <div className="flex gap-2 mt-1">
                          {file.hasSidecarNfo && (
                            <span
                              className="font-mono-tech text-[10px] px-1.5 py-0.5 rounded"
                              style={{ backgroundColor: "var(--tn-surface-2)", color: "var(--tn-text-muted)" }}
                            >
                              NFO
                            </span>
                          )}
                          {file.hasSidecarEdl && (
                            <span
                              className="font-mono-tech text-[10px] px-1.5 py-0.5 rounded"
                              style={{ backgroundColor: "var(--tn-accent-soft)", color: "var(--tn-accent)" }}
                            >
                              EDL
                            </span>
                          )}
                        </div>
                      </div>
                      <div className="flex flex-col gap-1.5 min-w-0 justify-center">
                        {segments.length === 0 && (
                          <span className="text-[13px]" style={{ color: "var(--tn-text-muted)" }}>
                            尚无时间轴
                          </span>
                        )}
                        {segments.map((s) => (
                          <div key={s.segmentId} className="flex flex-wrap items-center gap-2">
                            <span
                              className="font-mono-tech text-[11px] uppercase w-[72px] font-semibold"
                              style={{ color: "var(--tn-accent)" }}
                            >
                              {s.kind}
                            </span>
                            <span className="font-mono-tech text-[12.5px]" style={{ color: "var(--tn-text)" }}>
                              {formatTimecode(s.startSeconds)}–{formatTimecode(s.endSeconds)}
                            </span>
                            <ProvenanceBadge
                              origin={s.provenance.originKind}
                              label={s.badge}
                              verification={s.provenance.verificationState}
                            />
                          </div>
                        ))}
                      </div>
                      <div
                        className="font-mono-tech text-[12.5px] md:text-right self-center"
                        style={{ color: "var(--tn-text-secondary)" }}
                      >
                        {formatTimecode(file.durationMs / 1000)}
                      </div>
                    </button>
                  );
                })}
              </div>
            </div>
          )}
          {rows && (
            <div className="mt-3">
              <Eyebrow>{rows.length} EPISODES · {groupedBySeries.length} SERIES</Eyebrow>
            </div>
          )}
        </section>
      </div>
    </div>
  );
}

export default function LibraryPage() {
  return (
    <Suspense
      fallback={
        <div className="max-w-[1380px] mx-auto px-6 py-16 font-mono-tech text-[12px]" style={{ color: "var(--tn-text-muted)" }}>
          LOADING LIBRARY…
        </div>
      }
    >
      <LibraryInner />
    </Suspense>
  );
}
