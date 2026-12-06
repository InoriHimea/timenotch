"use client";

import React, { useCallback, useEffect, useMemo, useState } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  AlertTriangle,
  ArrowRight,
  ArrowUpRight,
  Clock,
  Cpu,
  Film,
  GitBranch,
  HardDrive,
  LayoutGrid,
  Plug,
  Radio,
  Sparkles
} from "lucide-react";
import {
  apiFetch,
  FileWithSegmentsRow,
  formatEnumLabel,
  formatTimecode,
  ORIGIN_LABELS,
  OverviewResponse,
  ProjectionJournalDto,
  SCAN_COMPLETED_EVENT,
  SegmentKind,
  SegmentOriginKind,
  SeriesCatalogItemDto
} from "@/lib/api";
import {
  CountUpNumber,
  Eyebrow,
  KindChip,
  Notice,
  SkeletonCard,
  StatusBadge
} from "@/components/ui";
import { ProjectionJournalDrawer } from "@/components/ProjectionJournalDrawer";
import { SEGMENT_KIND_TOKENS } from "@/components/SegmentRibbon";
import { SeriesPosterCard } from "@/components/SeriesPosterCard";

const ORIGIN_ORDER: SegmentOriginKind[] = [
  "ManualUser",
  "CentralRegistry",
  "ExternalSeed",
  "LocalAnalysis",
  "ThirdPartyPlatform"
];

const TARGET_NODES = [
  { id: "jellyfin", pluginId: "connector.jellyfin", label: "JELLYFIN", color: "#7c3aed", y: 26 },
  { id: "silo", pluginId: "connector.silo", label: "SILO", color: "#059669", y: 58 },
  { id: "tofa", pluginId: "connector.tofa", label: "TOFA", color: "#e11d48", y: 90 },
  { id: "edl", pluginId: "connector.edl", label: ".EDL", color: "#d97706", y: 122 }
] as const;

interface FoldedJournalRow {
  key: string;
  latest: ProjectionJournalDto;
  count: number;
  seriesLabel: string;
  episodeCode?: string;
}

function formatShortTime(iso: string): string {
  try {
    return new Date(iso).toLocaleTimeString("zh-CN", {
      hour: "2-digit",
      minute: "2-digit",
      second: "2-digit",
      hour12: false
    });
  } catch {
    return "--:--:--";
  }
}

export default function OverviewPage() {
  const router = useRouter();
  const [data, setData] = useState<OverviewResponse | null>(null);
  const [catalog, setCatalog] = useState<SeriesCatalogItemDto[]>([]);
  const [fileRows, setFileRows] = useState<FileWithSegmentsRow[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [journalOpen, setJournalOpen] = useState(false);
  const [hoveredTarget, setHoveredTarget] = useState<string | null>(null);
  const [barsReady, setBarsReady] = useState(false);

  const load = useCallback(() => {
    Promise.all([
      apiFetch<OverviewResponse>("/system/overview"),
      apiFetch<FileWithSegmentsRow[]>("/files").catch(() => []),
      apiFetch<SeriesCatalogItemDto[]>("/series/catalog").catch(() => [])
    ])
      .then(([res, files, cat]) => {
        setData(res);
        setFileRows(files);
        setCatalog(cat);
        setError(null);
        requestAnimationFrame(() => setBarsReady(true));
      })
      .catch((e) => setError(e instanceof Error ? e.message : "无法连接 TimeNotch 服务端"));
  }, []);

  useEffect(() => {
    load();
    window.addEventListener(SCAN_COMPLETED_EVENT, load);
    return () => window.removeEventListener(SCAN_COMPLETED_EVENT, load);
  }, [load]);

  const fileLookup = useMemo(() => {
    const map = new Map<string, FileWithSegmentsRow["file"]>();
    for (const r of fileRows) {
      map.set(r.file.mediaFileId, r.file);
    }
    return map;
  }, [fileRows]);

  const foldedJournals = useMemo<FoldedJournalRow[]>(() => {
    const raw = data?.recentJournals ?? [];
    const grouped = new Map<string, FoldedJournalRow>();
    for (const j of raw) {
      const f = fileLookup.get(j.mediaFileId);
      const seriesLabel = f?.seriesTitle ?? f?.title ?? j.mediaFileId.slice(0, 8);
      const episodeCode =
        f?.seasonNumber != null && f?.episodeNumber != null
          ? `S${String(f.seasonNumber).padStart(2, "0")}E${String(f.episodeNumber).padStart(2, "0")}`
          : undefined;
      const key = `${j.connectorId}::${f?.seriesId ?? f?.seriesTitle ?? j.mediaFileId}::${j.kind}::${j.projectedKind}::${j.status}`;
      const existing = grouped.get(key);
      if (!existing) {
        grouped.set(key, {
          key,
          latest: j,
          count: 1,
          seriesLabel,
          episodeCode
        });
      } else {
        existing.count += 1;
      }
    }
    return Array.from(grouped.values());
  }, [data?.recentJournals, fileLookup]);

  const totalSegments = data?.counts.segments ?? 0;
  const conflictedCount = data?.counts.conflictedSegments ?? 0;
  const isScanning =
    data?.activeJob?.status === "Queued" || data?.activeJob?.status === "Running";

  const kpiCards = [
    {
      href: "/library/",
      label: "已收录剧集",
      value: data?.counts.series ?? 0,
      hint: `${data?.counts.files ?? 0} 个媒体文件已索引`,
      icon: Film,
      tone: "default" as const
    },
    {
      href: "/library/",
      label: "权威时间轴",
      value: totalSegments,
      hint: `${data?.counts.verifiedSegments ?? 0} 条人工确认锁定`,
      icon: Clock,
      tone: "accent" as const
    },
    {
      href: "/library/?verification=Conflicted",
      label: "待处理冲突",
      value: conflictedCount,
      hint: conflictedCount > 0 ? "同级来源相差 ≥ 4s · 立即复核" : "当前零冲突 · 状态健康",
      icon: AlertTriangle,
      tone: conflictedCount > 0 ? ("danger" as const) : ("default" as const)
    },
    {
      href: "/connections/",
      label: "连接器与插件",
      value: data?.counts.connectors ?? 0,
      hint: `${data?.counts.plugins ?? 0} 插件 · ${data?.counts.mounts ?? 0} 挂载 · ${data?.counts.notificationChannels ?? 0} 通知`,
      icon: Plug,
      tone: "default" as const
    }
  ];

  return (
    <div className="max-w-[1440px] mx-auto px-4 sm:px-6 py-5 sm:py-6 flex flex-col gap-6">
      {/* Compact Studio Header */}
      <section className="flex flex-col lg:flex-row lg:items-end justify-between gap-4">
        <div className="max-w-[68ch]">
          <Eyebrow tone="accent">OVERVIEW · 独立媒体片段时间轴中枢</Eyebrow>
          <h1
            className="font-display text-[24px] sm:text-[28px] tracking-[-0.025em] mt-1"
            style={{ color: "var(--ink)" }}
          >
            一次分析，多端精准跳过。
          </h1>
          <p className="text-[13.5px] leading-relaxed mt-1.5" style={{ color: "var(--ink-2)" }}>
            统一接管 Jellyfin / Silo / Tofa / .edl 的片头、片尾、前情与预告时间轴，支持海报墙直览、实时试播修改与 Git 静态中央库归档。
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-2.5 shrink-0">
          <Link href="/library/" className="btn btn--accent">
            <LayoutGrid className="w-4 h-4" /> 进入剧集海报墙 <ArrowRight className="w-4 h-4" />
          </Link>
          <Link href="/connections/" className="btn btn--secondary">
            配置连接与策略
          </Link>
        </div>
      </section>

      <div className="flex flex-col gap-6">
        {error && <Notice tone="error">服务端连接失败：{error}</Notice>}

        {/* Row 1: 4 Independent Interactive KPI Cards */}
        <section className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-5">
          {!data
            ? Array.from({ length: 4 }).map((_, i) => <SkeletonCard key={i} />)
            : kpiCards.map((item, idx) => {
                const Icon = item.icon;
                const isDanger = item.tone === "danger";
                const isAccent = item.tone === "accent";
                return (
                  <Link
                    key={item.label}
                    href={item.href}
                    data-spotlight
                    className="card card--interactive tn-stagger group flex flex-col justify-between gap-3"
                    style={
                      {
                        "--i": idx,
                        borderLeft: isDanger ? "3px solid var(--danger)" : undefined
                      } as React.CSSProperties
                    }
                  >
                    <div className="flex items-center justify-between gap-2">
                      <span className="inline-flex items-center gap-2">
                        <span
                          className="w-8 h-8 rounded-[9px] flex items-center justify-center shrink-0"
                          style={{
                            backgroundColor: isDanger
                              ? "var(--danger-soft)"
                              : isAccent
                                ? "var(--accent-soft)"
                                : "var(--surface-2)",
                            color: isDanger
                              ? "var(--danger-fg)"
                              : isAccent
                                ? "var(--accent-text)"
                                : "var(--ink-2)"
                          }}
                        >
                          <Icon className="w-4 h-4" />
                        </span>
                        <span className="text-[13px] font-medium" style={{ color: "var(--ink-2)" }}>
                          {item.label}
                        </span>
                      </span>
                      <ArrowUpRight
                        className="w-4 h-4 transition-transform duration-200 group-hover:translate-x-0.5 group-hover:-translate-y-0.5"
                        style={{ color: "var(--ink-3)" }}
                      />
                    </div>

                    <div
                      className="font-display text-[32px] leading-none tracking-tight"
                      style={{
                        color: isDanger
                          ? "var(--danger-fg)"
                          : isAccent
                            ? "var(--accent-text)"
                            : "var(--ink)"
                      }}
                    >
                      <CountUpNumber value={item.value} />
                    </div>

                    <div
                      className="text-[12.5px] leading-snug"
                      style={{
                        color: isDanger
                          ? "var(--danger-fg)"
                          : isAccent
                            ? "var(--accent-text)"
                            : "var(--ink-3)"
                      }}
                    >
                      {item.hint}
                    </div>
                  </Link>
                );
              })}
        </section>

        {/* Row 1.5: Recent Series Poster Shelf (Tofa-Style Quick Access) */}
        {catalog.length > 0 && (
          <section className="flex flex-col gap-3.5">
            <div className="flex items-center justify-between gap-3">
              <div className="flex items-center gap-2.5">
                <Film className="w-4 h-4" style={{ color: "var(--accent-text)" }} />
                <h2 className="font-display text-[17px]" style={{ color: "var(--ink)" }}>
                  近期剧集海报
                </h2>
                <span className="font-mono-tech text-[11.5px] tabular-nums" style={{ color: "var(--ink-3)" }}>
                  {catalog.length} 部
                </span>
              </div>
              <Link href="/library/" className="btn-secondary-link text-[12.5px]">
                查看全部海报墙 <ArrowRight className="w-3.5 h-3.5" />
              </Link>
            </div>
            <div className="grid grid-cols-2 sm:grid-cols-3 md:grid-cols-4 lg:grid-cols-6 xl:grid-cols-7 gap-4">
              {catalog.slice(0, 7).map((item, idx) => (
                <SeriesPosterCard
                  key={item.series.seriesId}
                  item={item}
                  index={idx}
                  onSelect={(id) => router.push(`/library/?seriesId=${id}`)}
                />
              ))}
            </div>
          </section>
        )}

        {/* Row 2: Full-Width Live Sync Topology Interactive Flowchart */}
        <section className="card overflow-hidden">
          <div className="flex flex-wrap items-center justify-between gap-3 mb-5">
            <div className="flex items-center gap-2.5">
              <Radio className="w-4 h-4" style={{ color: "var(--accent)" }} />
              <Eyebrow>LIVE SYNC TOPOLOGY · 星型投射中枢</Eyebrow>
              {isScanning ? (
                <StatusBadge tone="accent" pulse>
                  SYNCING
                </StatusBadge>
              ) : (
                <StatusBadge tone="online">ONLINE</StatusBadge>
              )}
            </div>
            <Link href="/connections/" className="btn-secondary-link text-[12.5px]">
              配置挂载与目标 <ArrowRight className="w-3.5 h-3.5" />
            </Link>
          </div>

          <div className="grid lg:grid-cols-[1fr_76px_1.28fr_88px_1.15fr] items-center gap-4 lg:gap-0">
            {/* Left Node: Ingest */}
            <div className="cw-card-subtle min-w-0 flex flex-col gap-2.5">
              <div className="flex items-center justify-between">
                <span className="font-mono-tech text-[11px] font-semibold uppercase" style={{ color: "var(--ink-3)" }}>
                  INGEST · 媒体与元数据
                </span>
                <HardDrive className="w-4 h-4" style={{ color: "var(--ink-3)" }} />
              </div>
              <div className="font-display text-[17px]" style={{ color: "var(--ink)" }}>
                Local / NFS / SMB
              </div>
              <div className="font-mono-tech text-[12px]" style={{ color: "var(--ink-2)" }}>
                {data ? `${data.counts.mounts} 存储挂载 · ${data.counts.files} 文件` : "读取中…"}
              </div>
              <div className="flex flex-wrap gap-1.5 pt-1">
                <span className="chip-accent">NFO</span>
                <span className="chip-accent">.EDL SEED</span>
                <span className="chip-accent">FFMPEG</span>
              </div>
            </div>

            {/* SVG Flow Connector 1: Ingest -> Core */}
            <div className="hidden lg:flex flex-col items-center justify-center" aria-hidden="true">
              <svg width="76" height="44" viewBox="0 0 76 44" fill="none">
                <line
                  x1="0"
                  y1="22"
                  x2="68"
                  y2="22"
                  stroke="var(--accent)"
                  strokeWidth="1.5"
                  strokeOpacity="0.22"
                />
                <line
                  x1="0"
                  y1="22"
                  x2="68"
                  y2="22"
                  stroke="var(--accent)"
                  strokeWidth={isScanning ? "2.6" : "2"}
                  strokeLinecap="round"
                  className={isScanning ? "flow-line--fast" : "flow-line"}
                />
                <path
                  d="M63 17L71 22L63 27"
                  stroke="var(--accent)"
                  strokeWidth="1.8"
                  strokeLinecap="round"
                  strokeLinejoin="round"
                />
              </svg>
              <span className="font-mono-tech text-[10.5px] uppercase tracking-wider -mt-1" style={{ color: "var(--ink-3)" }}>
                ANALYZE
              </span>
            </div>

            {/* Center Node: TimeNotch Core (Largest, soft amber breathing aura) */}
            <div
              className="rounded-[13px] p-5 min-w-0 flex flex-col gap-2.5 relative overflow-hidden"
              style={{
                backgroundColor: "var(--surface)",
                border: "1px solid color-mix(in srgb, var(--accent) 42%, var(--line))",
                borderLeft: "3.5px solid var(--accent)",
                boxShadow: "var(--shadow-2)"
              }}
            >
              <div
                aria-hidden="true"
                className="tn-core-breathe pointer-events-none absolute -right-10 -top-10 w-40 h-40 rounded-full"
                style={{
                  background: "radial-gradient(circle, color-mix(in srgb, var(--accent) 24%, transparent), transparent 70%)"
                }}
              />
              <div className="relative z-10 flex items-center justify-between">
                <span className="font-mono-tech text-[11px] font-semibold uppercase" style={{ color: "var(--accent-text)" }}>
                  CANONICAL TRUTH ENGINE
                </span>
                <Cpu className="w-4 h-4" style={{ color: "var(--accent)" }} />
              </div>
              <div className="relative z-10 font-display text-[21px]" style={{ color: "var(--ink)" }}>
                TimeNotch Core
              </div>
              <div className="relative z-10 font-mono-tech text-[12px]" style={{ color: "var(--ink-2)" }}>
                五级血缘仲裁 · 无损 Raw 秒数 · {data?.counts.plugins ?? 8} 微内核插件
              </div>
              <div className="relative z-10 flex flex-wrap items-center gap-2 pt-0.5 font-mono-tech text-[11px]" style={{ color: "var(--accent-text)" }}>
                <span>±1500ms 变体隔离</span>
                <span className="opacity-40">·</span>
                <span>墓碑保护</span>
                <span className="opacity-40">·</span>
                <span>幂等哈希</span>
              </div>
            </div>

            {/* SVG Multi-Branch Flow Connector 2: Core -> 4 Targets */}
            <div className="hidden lg:flex flex-col items-center justify-center" aria-hidden="true">
              <svg width="88" height="148" viewBox="0 0 88 148" fill="none">
                {TARGET_NODES.map((t) => {
                  const isActive = hoveredTarget === t.id;
                  const dimmed = hoveredTarget !== null && !isActive;
                  const d = `M 0 74 C 36 74, 46 ${t.y}, 86 ${t.y}`;
                  return (
                    <g key={t.id}>
                      <path
                        d={d}
                        stroke={isActive ? t.color : "var(--accent)"}
                        strokeWidth={isActive ? 2.4 : 1.5}
                        strokeOpacity={dimmed ? 0.14 : isActive ? 0.35 : 0.22}
                        fill="none"
                      />
                      <path
                        d={d}
                        stroke={isActive ? t.color : "var(--accent)"}
                        strokeWidth={isActive ? 2.6 : isScanning ? 2.2 : 1.75}
                        strokeOpacity={dimmed ? 0.2 : 1}
                        strokeLinecap="round"
                        fill="none"
                        className={
                          isActive
                            ? "flow-line--highlight"
                            : isScanning
                              ? "flow-line--fast"
                              : "flow-line"
                        }
                      />
                    </g>
                  );
                })}
              </svg>
            </div>

            {/* Right Node: Targets with interactive branch highlight */}
            <div className="cw-card-subtle min-w-0 flex flex-col gap-2.5">
              <div className="flex items-center justify-between">
                <span className="font-mono-tech text-[11px] font-semibold uppercase" style={{ color: "var(--ink-3)" }}>
                  TARGETS · 差异化投射
                </span>
                <span className="font-mono-tech text-[11px] font-semibold" style={{ color: "var(--accent-text)" }}>
                  {data?.counts.connectors ?? 0} ACTIVE
                </span>
              </div>
              <div className="grid grid-cols-2 gap-2">
                {TARGET_NODES.map((t) => {
                  const active = hoveredTarget === t.id;
                  return (
                    <Link
                      key={t.id}
                      href="/connections/"
                      onMouseEnter={() => setHoveredTarget(t.id)}
                      onMouseLeave={() => setHoveredTarget(null)}
                      onFocus={() => setHoveredTarget(t.id)}
                      onBlur={() => setHoveredTarget(null)}
                      className="flex items-center justify-between gap-2 rounded-[9px] px-2.5 py-2 font-mono-tech text-[11px] font-semibold transition-all"
                      style={{
                        backgroundColor: active
                          ? `color-mix(in srgb, ${t.color} 14%, var(--surface))`
                          : "var(--surface)",
                        border: active
                          ? `1px solid ${t.color}`
                          : "1px solid var(--line)",
                        color: "var(--ink)"
                      }}
                    >
                      <span className="inline-flex items-center gap-1.5 truncate">
                        <span
                          className="w-2 h-2 rounded-full shrink-0"
                          style={{ backgroundColor: t.color }}
                        />
                        <span>{t.label}</span>
                      </span>
                      <span className="w-1.5 h-1.5 rounded-full shrink-0" style={{ backgroundColor: "var(--ok)" }} />
                    </Link>
                  );
                })}
              </div>
              <div className="font-mono-tech text-[11px] pt-0.5" style={{ color: "var(--ink-3)" }}>
                悬停目标查看链路 · 独立 Offset · ED → recap
              </div>
            </div>
          </div>
        </section>

        {/* Row 3: 12-Col Grid (7 cols Provenance Weight + 5 cols Central Registry & Taxonomy) */}
        <section className="grid lg:grid-cols-12 gap-5">
          <div className="card lg:col-span-7 min-w-0">
            <div className="flex items-end justify-between gap-4 mb-4">
              <div>
                <Eyebrow>PROVENANCE · 五级来源血缘分布</Eyebrow>
                <h2 className="font-display text-[19px] mt-1" style={{ color: "var(--ink)" }}>
                  数据来源权重与占比
                </h2>
              </div>
              <Link href="/library/" className="btn-secondary-link text-[12.5px]">
                按来源筛选
              </Link>
            </div>

            <div className="tn-divide-y">
              {ORIGIN_ORDER.map((origin, idx) => {
                const count = data?.byOrigin[origin] ?? 0;
                const pct = totalSegments > 0 ? (count / totalSegments) * 100 : 0;
                const isZero = count === 0;
                return (
                  <Link
                    key={origin}
                    href={`/library/?origin=${origin}`}
                    className="grid grid-cols-[40px_minmax(0,1fr)_auto] sm:grid-cols-[44px_175px_minmax(0,1fr)_88px] items-center gap-3 py-3 rounded-[9px] px-2.5 -mx-2.5 transition-all hover:bg-[var(--surface-2)]"
                    style={{ opacity: isZero ? 0.45 : 1 }}
                  >
                    <span
                      className="font-mono-tech text-[11px] font-semibold px-2 py-0.5 rounded-[6px] text-center"
                      style={{
                        backgroundColor: isZero ? "var(--surface-2)" : "var(--accent-soft)",
                        color: isZero ? "var(--ink-3)" : "var(--accent-text)"
                      }}
                    >
                      P{5 - idx}
                    </span>
                    <div className="min-w-0 text-[13.5px] font-medium truncate" style={{ color: "var(--ink)" }}>
                      {ORIGIN_LABELS[origin]}
                    </div>
                    <div
                      className="hidden sm:block h-[7px] rounded-full overflow-hidden"
                      style={{ backgroundColor: "var(--tn-surface-2)" }}
                    >
                      <div
                        className="h-full w-full rounded-full origin-left transition-transform duration-700"
                        style={{
                          transform: `scaleX(${barsReady ? Math.max(isZero ? 0 : 0.03, pct / 100) : 0})`,
                          background: "linear-gradient(90deg, var(--accent), color-mix(in srgb, var(--accent) 70%, #fbbf24))",
                          transitionTimingFunction: "var(--ease-out)"
                        }}
                      />
                    </div>
                    <div className="flex items-baseline justify-end gap-1.5 font-mono-tech tabular-nums">
                      <span className="text-[11.5px]" style={{ color: "var(--ink-3)" }}>
                        {Math.round(pct)}%
                      </span>
                      <span className="text-[13.5px] font-semibold" style={{ color: "var(--ink)" }}>
                        {count}
                      </span>
                    </div>
                  </Link>
                );
              })}
            </div>
          </div>

          <div className="lg:col-span-5 flex flex-col gap-5 min-w-0">
            {/* Central Registry Status */}
            <div className="card flex flex-col justify-between gap-4">
              <div>
                <div className="flex items-center justify-between gap-2">
                  <Eyebrow>CENTRAL REGISTRY · 静态中央库</Eyebrow>
                  <GitBranch className="w-4 h-4" style={{ color: "var(--ink-3)" }} />
                </div>
                <div className="flex flex-wrap items-center gap-2.5 mt-2">
                  <div className="font-display text-[19px]" style={{ color: "var(--ink)" }}>
                    {!data
                      ? "正在读取中央库状态…"
                      : !data.registry.enabled
                        ? "中央库同步已停用"
                        : data.registry.isOverriddenByEnv
                          ? "自定义中央库已生效"
                          : "开源中央库已就绪"}
                  </div>
                  {data && (
                    <StatusBadge
                      tone={
                        !data.registry.enabled
                          ? "muted"
                          : data.registry.hasAccessToken
                            ? "online"
                            : "ok"
                      }
                    >
                      {!data.registry.enabled
                        ? "DISABLED"
                        : data.registry.hasAccessToken
                          ? "READ / WRITE"
                          : "AUTO READ"}
                    </StatusBadge>
                  )}
                </div>
                <p className="text-[13px] mt-2 leading-relaxed" style={{ color: "var(--ink-2)" }}>
                  {data?.registry.repositoryOwner ? (
                    <>
                      <span className="font-mono-tech">
                        {data.registry.repositoryOwner}/{data.registry.repositoryName}
                      </span>
                      {" · "}
                      {data.registry.hasAccessToken ? "双向同步（已注入推送令牌）" : "免配置自动拉取回填"}
                    </>
                  ) : (
                    "默认内置开源静态中央库，无需配置即可在本地分析前自动回填，支持环境变量替换。"
                  )}
                </p>
                {data?.registry.lastSyncedCommitSha && (
                  <div className="font-mono-tech text-[11.5px] mt-2.5" style={{ color: "var(--accent-text)" }}>
                    LAST COMMIT {data.registry.lastSyncedCommitSha.slice(0, 7)}
                  </div>
                )}
              </div>
              <Link href="/registry/" className="btn btn--secondary self-start">
                查看中央库与预览
              </Link>
            </div>

            {/* Segment Taxonomy with Fixed 5 Semantic Colors */}
            <div className="card">
              <div className="flex items-center justify-between gap-2">
                <Eyebrow>TAXONOMY · 片段类型分布</Eyebrow>
                <span className="font-mono-tech text-[11px]" style={{ color: "var(--ink-3)" }}>
                  {totalSegments} TOTAL
                </span>
              </div>
              <div className="flex flex-wrap gap-2 mt-3.5">
                {(Object.entries(data?.byKind ?? {}) as Array<[SegmentKind, number]>).map(([kind, count]) => {
                  const meta = SEGMENT_KIND_TOKENS[kind];
                  return (
                    <Link
                      key={kind}
                      href={`/library/?kind=${kind}`}
                      className="inline-flex items-center gap-2 rounded-full px-3 py-1.5 font-mono-tech text-[11.5px] font-semibold transition-transform hover:-translate-y-0.5"
                      style={{
                        backgroundColor: meta?.soft ?? "var(--surface-2)",
                        border: `1px solid ${meta?.line ?? "var(--line)"}`,
                        color: meta?.fg ?? "var(--ink-2)"
                      }}
                    >
                      <span
                        className="w-2 h-2 rounded-full"
                        style={{ backgroundColor: meta?.color ?? "var(--accent)" }}
                      />
                      <span>{meta?.short ?? kind}</span>
                      <span
                        className="px-1.5 py-0.5 rounded-full text-[11px] tabular-nums"
                        style={{
                          backgroundColor: "color-mix(in srgb, var(--surface) 75%, transparent)",
                          color: meta?.fg ?? "var(--ink)"
                        }}
                      >
                        {count}
                      </span>
                    </Link>
                  );
                })}
              </div>
            </div>
          </div>
        </section>

        {/* Row 4: Dark Terminal Projection Journal (Sticky Header, Internal Scroll, Folded Rows) */}
        <section className="cw-console p-0 overflow-hidden">
          <div className="px-5 py-4 flex flex-wrap items-center justify-between gap-3 border-b border-white/10">
            <div className="flex items-center gap-2.5">
              <span className="tn-status-dot tn-status-dot--online" />
              <Eyebrow tone="light">PROJECTION JOURNAL · 最近多端投射流水</Eyebrow>
            </div>
            <div className="flex items-center gap-3">
              <span className="hidden sm:inline font-mono-tech text-[11px] text-zinc-400">
                IDEMPOTENT HASH · 已按剧集/类型折叠
              </span>
              <button
                type="button"
                onClick={() => setJournalOpen(true)}
                className="btn-nudge px-3 py-1.5 text-[11.5px]"
              >
                展开全部流水与筛选 <ArrowRight className="w-3 h-3" />
              </button>
            </div>
          </div>

          <div className="max-h-[320px] overflow-y-auto tn-scroll-dark">
            {/* Sticky Column Header */}
            <div
              className="sticky top-0 z-10 hidden sm:grid grid-cols-[96px_minmax(0,1fr)_170px_76px] gap-3 px-5 py-2.5 font-mono-tech text-[10.5px] uppercase tracking-wider text-zinc-400 border-b border-white/10"
              style={{ backgroundColor: "var(--surface-3)" }}
            >
              <span>STATUS</span>
              <span>TARGET · EPISODE · MAPPING</span>
              <span className="text-right">RANGE</span>
              <span className="text-right">TIME</span>
            </div>

            <div className="divide-y divide-white/8">
              {foldedJournals.length === 0 && (
                <div className="px-5 py-8 text-[13px] text-zinc-400 text-center">
                  尚无投射记录。完成扫描或在工作台保存时间轴后会自动按各连接器策略下发。
                </div>
              )}
              {foldedJournals.map((row) => {
                const j = row.latest;
                const statusColor =
                  j.status === "Synced"
                    ? "#6ee7b7"
                    : j.status === "Failed"
                      ? "#fda4af"
                      : "#cbd5e1";
                const statusBg =
                  j.status === "Synced"
                    ? "rgba(16, 185, 129, 0.16)"
                    : j.status === "Failed"
                      ? "rgba(239, 68, 68, 0.18)"
                      : "rgba(148, 163, 184, 0.16)";
                const targetFile = fileLookup.get(j.mediaFileId);
                const journalHref = targetFile?.seriesId
                  ? `/library/?seriesId=${targetFile.seriesId}&file=${j.mediaFileId}`
                  : `/library/?file=${j.mediaFileId}`;
                return (
                  <Link
                    key={row.key}
                    href={journalHref}
                    className="px-5 py-2.5 grid grid-cols-[88px_minmax(0,1fr)] sm:grid-cols-[96px_minmax(0,1fr)_170px_76px] gap-x-3 gap-y-1 items-center hover:bg-white/[0.045] transition-colors"
                  >
                    <span>
                      <span
                        className="inline-flex items-center px-2 py-0.5 rounded-full font-mono-tech text-[10.5px] font-semibold uppercase"
                        style={{ backgroundColor: statusBg, color: statusColor }}
                      >
                        {formatEnumLabel(j.status)}
                      </span>
                    </span>

                    <div className="flex flex-wrap items-center gap-x-2 gap-y-1 min-w-0 text-[12.5px] text-zinc-100">
                      <span className="font-mono-tech text-zinc-400 shrink-0">{j.connectorId}</span>
                      <span className="text-zinc-600">·</span>
                      <span className="truncate max-w-[190px] font-medium text-zinc-200">{row.seriesLabel}</span>
                      {row.episodeCode && (
                        <span className="font-mono-tech text-[11px] px-1.5 py-0.5 rounded bg-white/8 text-zinc-300">
                          {row.episodeCode}
                        </span>
                      )}
                      <span className="inline-flex items-center gap-1 font-mono-tech text-[11.5px]">
                        <KindChip kind={j.kind} size="xs" />
                        <span className="text-zinc-500">→</span>
                        <span className="font-semibold text-amber-300">{j.projectedKind}</span>
                      </span>
                      {row.count > 1 && (
                        <span className="font-mono-tech text-[10.5px] px-1.5 py-0.5 rounded-full bg-amber-500/20 text-amber-300 border border-amber-400/30">
                          ×{row.count}
                        </span>
                      )}
                      {j.lastError && <span className="text-rose-300 truncate">· {j.lastError}</span>}
                    </div>

                    <span className="col-span-2 sm:col-span-1 font-mono-tech text-[11.5px] text-zinc-300 sm:text-right tabular-nums">
                      {formatTimecode(j.projectedStartSeconds)}–{formatTimecode(j.projectedEndSeconds)}
                    </span>

                    <span className="hidden sm:inline font-mono-tech text-[11px] text-zinc-400 text-right tabular-nums">
                      {formatShortTime(j.projectedAtUtc)}
                    </span>
                  </Link>
                );
              })}
            </div>
          </div>
        </section>
      </div>

      <ProjectionJournalDrawer open={journalOpen} onClose={() => setJournalOpen(false)} />
    </div>
  );
}
