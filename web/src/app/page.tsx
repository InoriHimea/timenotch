"use client";

import React, { useCallback, useEffect, useState } from "react";
import Link from "next/link";
import {
  AlertTriangle,
  ArrowRight,
  CheckCircle2,
  Cpu,
  Film,
  GitBranch,
  HardDrive,
  Layers,
  Radio,
  Sparkles
} from "lucide-react";
import {
  apiFetch,
  formatTimecode,
  ORIGIN_LABELS,
  OverviewResponse,
  SCAN_COMPLETED_EVENT,
  SegmentOriginKind
} from "@/lib/api";
import { Eyebrow, Notice, PageHeader, ProviderBadge, StatCard } from "@/components/ui";
import { ProjectionJournalDrawer } from "@/components/ProjectionJournalDrawer";

const ORIGIN_ORDER: SegmentOriginKind[] = [
  "ManualUser",
  "CentralRegistry",
  "ExternalSeed",
  "LocalAnalysis",
  "ThirdPartyPlatform"
];

function AnimatedBeam({ label }: { label: string }) {
  return (
    <div className="hidden lg:flex flex-col items-center justify-center gap-1 px-1">
      <svg width="78" height="24" viewBox="0 0 78 24" fill="none" aria-hidden="true">
        <defs>
          <linearGradient id="beamGrad" x1="0" y1="12" x2="78" y2="12" gradientUnits="userSpaceOnUse">
            <stop offset="0%" stopColor="var(--tn-accent)" stopOpacity="0.35" />
            <stop offset="50%" stopColor="var(--tn-accent)" />
            <stop offset="100%" stopColor="var(--tn-accent-2)" />
          </linearGradient>
        </defs>
        <line x1="2" y1="12" x2="70" y2="12" stroke="url(#beamGrad)" strokeWidth="1.5" strokeOpacity="0.28" />
        <line
          x1="2"
          y1="12"
          x2="70"
          y2="12"
          stroke="url(#beamGrad)"
          strokeWidth="2.4"
          strokeLinecap="round"
          className="tn-beam-animated"
        />
        <path d="M67 7L74 12L67 17" stroke="var(--tn-accent-2)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
      </svg>
      <span className="font-mono-tech text-[9.5px] uppercase tracking-wider" style={{ color: "var(--tn-text-muted)" }}>
        {label}
      </span>
    </div>
  );
}

export default function OverviewPage() {
  const [data, setData] = useState<OverviewResponse | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [journalOpen, setJournalOpen] = useState(false);

  const load = useCallback(() => {
    apiFetch<OverviewResponse>("/system/overview")
      .then((res) => {
        setData(res);
        setError(null);
      })
      .catch((e) => setError(e instanceof Error ? e.message : "无法连接 TimeNotch 服务端"));
  }, []);

  useEffect(() => {
    load();
    window.addEventListener(SCAN_COMPLETED_EVENT, load);
    return () => window.removeEventListener(SCAN_COMPLETED_EVENT, load);
  }, [load]);

  const totalSegments = data?.counts.segments ?? 0;

  return (
    <div>
      <PageHeader
        eyebrow="TIMENOTCH · LIVE TIMELINE COMMAND"
        title="一次分析，多端精准跳过。"
        lead="统一接管家庭影音生态（Jellyfin / Silo / Tofa / Kodi & Infuse .edl）的片头、片尾、前情与预告时间轴：库内保留无损零偏移原始秒数，实时按播放器脾气转换并归档至你的 Git 静态中央库。"
        actions={
          <>
            <Link href="/library/" className="btn-primary">
              <Sparkles className="w-4 h-4" /> 进入精修工作台 <ArrowRight className="w-4 h-4" />
            </Link>
            <Link href="/connections/" className="btn-ghost">
              配置连接与策略
            </Link>
          </>
        }
      />

      <div className="max-w-[1380px] mx-auto px-5 sm:px-6 flex flex-col gap-7">
        {error && <Notice tone="error">服务端连接失败：{error}</Notice>}

        {/* Animated Star-Topology Sync Hub */}
        <section
          className="cw-card overflow-hidden"
          style={{
            backgroundImage:
              "radial-gradient(460px 200px at 50% 0%, var(--tn-accent-soft), transparent 72%), radial-gradient(380px 180px at 85% 100%, var(--tn-accent-soft-2), transparent 70%), var(--tn-card-bg)"
          }}
        >
          <div className="flex flex-wrap items-center justify-between gap-4 mb-5">
            <div className="flex items-center gap-2">
              <Radio className="w-4 h-4 animate-pulse" style={{ color: "var(--tn-accent)" }} />
              <Eyebrow tone="accent">LIVE SYNC TOPOLOGY · 星型流光投射中枢</Eyebrow>
            </div>
            <Link href="/connections/" className="btn-secondary-link text-[12.5px]">
              配置挂载与目标 <ArrowRight className="w-3.5 h-3.5" />
            </Link>
          </div>

          <div className="grid lg:grid-cols-[1fr_auto_1.25fr_auto_1.15fr] items-center gap-4">
            {/* Source Node */}
            <div className="cw-card-subtle min-w-0 flex flex-col gap-2.5">
              <div className="flex items-center justify-between">
                <span className="font-mono-tech text-[10px] uppercase" style={{ color: "var(--tn-text-muted)" }}>
                  INGEST · 媒体与元数据
                </span>
                <HardDrive className="w-4 h-4" style={{ color: "var(--tn-accent)" }} />
              </div>
              <div className="font-display text-[17px]" style={{ color: "var(--tn-text)" }}>
                Local / NFS / SMB
              </div>
              <div className="font-mono-tech text-[11.5px]" style={{ color: "var(--tn-text-secondary)" }}>
                {data ? `${data.counts.mounts} 存储挂载 · ${data.counts.files} 文件` : "读取中…"}
              </div>
              <div className="flex flex-wrap gap-1.5 pt-1">
                <span className="chip-accent text-[10px]">NFO</span>
                <span className="chip-accent text-[10px]">.EDL SEED</span>
                <span className="chip-accent text-[10px]">FFMPEG</span>
              </div>
            </div>

            <AnimatedBeam label="ANALYZE" />

            {/* Core Hub Orb Node */}
            <div
              className="rounded-[16px] p-5 tn-core-orb min-w-0 flex flex-col gap-2.5 relative overflow-hidden"
              style={{
                background: "linear-gradient(135deg, var(--tn-accent-soft), var(--tn-accent-soft-2))",
                border: "1px solid color-mix(in srgb, var(--tn-accent) 55%, transparent)"
              }}
            >
              <div className="flex items-center justify-between">
                <span className="font-mono-tech text-[10.5px] font-semibold uppercase" style={{ color: "var(--tn-accent)" }}>
                  CANONICAL TRUTH ENGINE
                </span>
                <Cpu className="w-4 h-4" style={{ color: "var(--tn-accent)" }} />
              </div>
              <div className="font-display text-[21px]" style={{ color: "var(--tn-text)" }}>
                TimeNotch Core
              </div>
              <div className="font-mono-tech text-[11.5px]" style={{ color: "var(--tn-text-secondary)" }}>
                五级血缘仲裁 · 无损 Raw 秒数 · {data?.counts.plugins ?? 7} 微内核插件
              </div>
              <div className="flex items-center gap-2 pt-1 font-mono-tech text-[10.5px]" style={{ color: "var(--tn-accent)" }}>
                <span>±1500ms 变体隔离</span>
                <span>·</span>
                <span>墓碑保护</span>
              </div>
            </div>

            <AnimatedBeam label="PROJECT" />

            {/* Target Connectors Node */}
            <div className="cw-card-subtle min-w-0 flex flex-col gap-2.5">
              <div className="flex items-center justify-between">
                <span className="font-mono-tech text-[10px] uppercase" style={{ color: "var(--tn-text-muted)" }}>
                  TARGETS · 差异化投射
                </span>
                <span className="font-mono-tech text-[11px]" style={{ color: "var(--tn-accent)" }}>
                  {data?.counts.connectors ?? 0} ACTIVE
                </span>
              </div>
              <div className="flex flex-wrap gap-1.5 pt-0.5">
                <ProviderBadge pluginId="connector.jellyfin" />
                <ProviderBadge pluginId="connector.silo" />
                <ProviderBadge pluginId="connector.tofa" />
                <ProviderBadge pluginId="connector.edl" />
              </div>
              <div className="font-mono-tech text-[11px] pt-1" style={{ color: "var(--tn-text-muted)" }}>
                独立 Offset · 片尾护栏 · ED → recap
              </div>
            </div>
          </div>
        </section>

        {/* Bento KPI Grid */}
        <section className="grid grid-cols-2 lg:grid-cols-4 gap-4">
          <StatCard
            label="已收录剧集"
            value={data ? data.counts.series : "—"}
            hint={`${data?.counts.files ?? 0} 个媒体文件`}
            icon={<Film className="w-4 h-4" />}
          />
          <StatCard
            label="权威时间轴"
            value={data ? totalSegments : "—"}
            hint={`${data?.counts.verifiedSegments ?? 0} 条人工确认锁定`}
            icon={<CheckCircle2 className="w-4 h-4" />}
            highlight
          />
          <Link href="/library/?verification=Conflicted" className="block">
            <StatCard
              label="待处理冲突"
              value={data ? data.counts.conflictedSegments : "—"}
              hint="点击直达冲突筛选（同级相差 ≥ 4s）"
              icon={<AlertTriangle className="w-4 h-4" />}
            />
          </Link>
          <StatCard
            label="连接器与插件"
            value={data ? data.counts.connectors : "—"}
            hint={`${data?.counts.plugins ?? 0} 个插件 · ${data?.counts.mounts ?? 0} 挂载 · ${data?.counts.notificationChannels ?? 0} 通知通道`}
            icon={<Layers className="w-4 h-4" />}
          />
        </section>

        {/* Provenance distribution + Central Registry */}
        <section className="grid lg:grid-cols-[1.45fr_1fr] gap-6">
          <div className="cw-card min-w-0">
            <div className="flex items-end justify-between gap-4 mb-4">
              <div>
                <Eyebrow tone="accent">PROVENANCE · 五级来源血缘分布</Eyebrow>
                <h2 className="font-display text-[21px] mt-1" style={{ color: "var(--tn-text)" }}>
                  数据来源权重与占比
                </h2>
              </div>
              <Link href="/library/" className="btn-secondary-link text-[12.5px]">
                按来源筛选
              </Link>
            </div>
            <div className="divide-y" style={{ borderColor: "var(--tn-border)" }}>
              {ORIGIN_ORDER.map((origin, idx) => {
                const count = data?.byOrigin[origin] ?? 0;
                const pct = totalSegments > 0 ? (count / totalSegments) * 100 : 0;
                return (
                  <Link
                    key={origin}
                    href={`/library/?origin=${origin}`}
                    className="grid grid-cols-[40px_minmax(0,1fr)_auto] sm:grid-cols-[48px_195px_minmax(0,1fr)_72px] items-center gap-3 py-3.5 rounded-[10px] px-2.5 -mx-2.5 transition-all hover:bg-[var(--tn-surface-2)]"
                    style={{ borderColor: "var(--tn-border)" }}
                  >
                    <span
                      className="font-mono-tech text-[11px] font-semibold px-2 py-0.5 rounded-[6px] text-center"
                      style={{ backgroundColor: "var(--tn-accent-soft)", color: "var(--tn-accent)" }}
                    >
                      P{5 - idx}
                    </span>
                    <div className="min-w-0">
                      <div className="text-[14px] font-medium truncate" style={{ color: "var(--tn-text)" }}>
                        {ORIGIN_LABELS[origin]}
                      </div>
                      <div className="font-mono-tech text-[10px] uppercase" style={{ color: "var(--tn-text-muted)" }}>
                        {origin}
                      </div>
                    </div>
                    <div
                      className="hidden sm:block h-[8px] rounded-full overflow-hidden"
                      style={{ backgroundColor: "var(--tn-surface-2)" }}
                    >
                      <div
                        className="h-full rounded-full bg-aurora transition-all"
                        style={{
                          width: `${pct}%`,
                          boxShadow: pct > 0 ? "0 0 12px var(--tn-accent-glow)" : undefined
                        }}
                      />
                    </div>
                    <span className="font-mono-tech text-[13.5px] font-semibold text-right tabular-nums" style={{ color: "var(--tn-text)" }}>
                      {count}
                    </span>
                  </Link>
                );
              })}
            </div>
          </div>

          {/* Right column: Central Registry + Segment Taxonomy */}
          <div className="flex flex-col gap-6 min-w-0">
            <div
              className="cw-card cw-card-interactive flex flex-col justify-between gap-5"
              style={{
                backgroundImage:
                  "radial-gradient(280px 140px at 100% 0%, var(--tn-accent-soft), transparent 72%), var(--tn-card-bg)"
              }}
            >
              <div>
                <div className="flex items-center justify-between gap-2">
                  <Eyebrow tone="accent">CENTRAL REGISTRY · 静态中央库</Eyebrow>
                  <GitBranch className="w-4 h-4" style={{ color: "var(--tn-accent)" }} />
                </div>
                <div className="font-display text-[22px] mt-2" style={{ color: "var(--tn-text)" }}>
                  {data?.registry.enabled ? "Git 中央库同步已启用" : "中央库尚未启用"}
                </div>
                <p className="text-[13.5px] mt-2" style={{ color: "var(--tn-text-secondary)" }}>
                  {data?.registry.repositoryOwner
                    ? `${data.registry.repositoryOwner}/${data.registry.repositoryName}`
                    : "配置 GitHub 仓库后，可将脱敏时间轴按 TMDB / Bangumi / TVDB 分桶以单次原子提交归档至 GitHub Pages。"}
                </p>
                {data?.registry.lastSyncedCommitSha && (
                  <div className="font-mono-tech text-[11.5px] mt-3" style={{ color: "var(--tn-accent)" }}>
                    LAST COMMIT {data.registry.lastSyncedCommitSha.slice(0, 7)}
                  </div>
                )}
              </div>
              <Link href="/registry/" className="btn-primary self-start">
                管理中央库
              </Link>
            </div>

            <div className="cw-card">
              <Eyebrow>TAXONOMY · 片段类型分布</Eyebrow>
              <div className="flex flex-wrap gap-2 mt-3.5">
                {Object.entries(data?.byKind ?? {}).map(([kind, count]) => (
                  <Link key={kind} href={`/library/?kind=${kind}`} className="pill-outline">
                    <span className="font-mono-tech uppercase text-[11.5px]">{kind}</span>
                    <span
                      className="font-mono-tech text-[11px] font-semibold px-1.5 py-0.5 rounded-[5px]"
                      style={{ backgroundColor: "var(--tn-accent-soft)", color: "var(--tn-accent)" }}
                    >
                      {count}
                    </span>
                  </Link>
                ))}
              </div>
            </div>
          </div>
        </section>

        {/* Projection Journal Feed */}
        <section className="cw-console overflow-hidden">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <Eyebrow tone="light">PROJECTION JOURNAL · 最近多端投射流水</Eyebrow>
            <div className="flex items-center gap-3">
              <span className="hidden sm:inline font-mono-tech text-[11px] text-slate-400">IDEMPOTENT HASH SYNC</span>
              <button
                type="button"
                onClick={() => setJournalOpen(true)}
                className="btn-nudge px-3 py-1.5 text-[11.5px]"
              >
                展开全部流水与筛选 <ArrowRight className="w-3 h-3" />
              </button>
            </div>
          </div>
          <div className="mt-4 divide-y divide-white/10">
            {(data?.recentJournals ?? []).length === 0 && (
              <div className="py-6 text-[13.5px] text-slate-400">
                尚无投射记录。完成扫描或在工作台保存时间轴后会自动按各连接器策略下发。
              </div>
            )}
            {(data?.recentJournals ?? []).map((j) => (
              <Link
                key={j.journalId}
                href={`/library/?file=${j.mediaFileId}`}
                className="py-3 grid grid-cols-[72px_minmax(0,1fr)] sm:grid-cols-[84px_minmax(0,1fr)_auto] gap-x-3 gap-y-1 items-center hover:bg-white/5 px-2.5 -mx-2.5 rounded-[9px] transition-colors"
              >
                <span
                  className="font-mono-tech text-[11px] font-semibold uppercase"
                  style={{
                    color:
                      j.status === "Synced"
                        ? "#6ee7b7"
                        : j.status === "Failed"
                          ? "#fda4af"
                          : "#94a3b8"
                  }}
                >
                  {j.status}
                </span>
                <span className="text-[13px] text-slate-100 truncate min-w-0">
                  <span className="font-mono-tech text-slate-400">{j.connectorId}</span> · {j.kind} →{" "}
                  <span className="font-mono-tech font-semibold" style={{ color: "var(--tn-accent)" }}>
                    {j.projectedKind}
                  </span>
                  {j.lastError && <span className="text-rose-300"> · {j.lastError}</span>}
                </span>
                <span className="col-span-2 sm:col-span-1 font-mono-tech text-[11.5px] text-slate-400">
                  {formatTimecode(j.projectedStartSeconds)}–{formatTimecode(j.projectedEndSeconds)}
                </span>
              </Link>
            ))}
          </div>
        </section>
      </div>

      <ProjectionJournalDrawer open={journalOpen} onClose={() => setJournalOpen(false)} />
    </div>
  );
}
