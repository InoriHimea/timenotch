"use client";

import React, { useCallback, useEffect, useRef, useState } from "react";
import Link from "next/link";
import { usePathname } from "next/navigation";
import {
  Activity,
  Check,
  Film,
  GitBranch,
  History,
  Link2,
  Moon,
  Palette,
  Play,
  Puzzle,
  RefreshCw,
  Sparkles,
  Square,
  Sun,
  X
} from "lucide-react";
import {
  apiFetch,
  BackgroundJobSnapshot,
  JOB_STARTED_EVENT,
  OverviewResponse,
  SCAN_COMPLETED_EVENT
} from "@/lib/api";
import { ACCENT_PRESETS, useTheme } from "@/components/ThemeProvider";

const NAV_ITEMS = [
  { href: "/", label: "总览中枢", short: "总览", icon: Activity },
  { href: "/library/", label: "剧集与精修", short: "精修台", icon: Film },
  { href: "/connections/", label: "连接与策略", short: "连接器", icon: Link2 },
  { href: "/registry/", label: "Git 中央库", short: "中央库", icon: GitBranch },
  { href: "/plugins/", label: "插件与声明", short: "插件", icon: Puzzle }
];

function TimeNotchMark() {
  return (
    <div
      className="w-9 h-9 rounded-[11px] flex items-center justify-center relative shrink-0"
      style={{
        backgroundImage: "linear-gradient(135deg, var(--tn-accent-soft), var(--tn-accent-soft-2))",
        border: "1px solid color-mix(in srgb, var(--tn-accent) 48%, transparent)",
        boxShadow: "0 0 20px -6px var(--tn-accent-glow)"
      }}
    >
      <svg width="22" height="22" viewBox="0 0 32 32" fill="none" aria-hidden="true">
        <defs>
          <linearGradient id="tnGrad" x1="4" y1="6" x2="28" y2="26" gradientUnits="userSpaceOnUse">
            <stop offset="0%" stopColor="var(--tn-accent)" />
            <stop offset="100%" stopColor="var(--tn-accent-2)" />
          </linearGradient>
        </defs>
        <path
          d="M4 16H10.5L13.8 9.5L18.2 22.5L21.5 16H28"
          stroke="url(#tnGrad)"
          strokeWidth="2.8"
          strokeLinecap="round"
          strokeLinejoin="round"
        />
        <circle cx="13.8" cy="9.5" r="2.2" fill="var(--tn-accent)" />
        <circle cx="18.2" cy="22.5" r="2.2" fill="var(--tn-accent-2)" />
      </svg>
    </div>
  );
}

export function AppShell({ children }: { children: React.ReactNode }) {
  const pathname = usePathname();
  const { mode, accent, preset, setMode, setAccent } = useTheme();
  const [overview, setOverview] = useState<OverviewResponse | null>(null);
  const [activeJob, setActiveJob] = useState<BackgroundJobSnapshot | null>(null);
  const [launching, setLaunching] = useState(false);
  const [banner, setBanner] = useState<{ tone: "ok" | "warn" | "error"; text: string; warnings?: string[] } | null>(null);
  const [themeOpen, setThemeOpen] = useState(false);
  const [jobsOpen, setJobsOpen] = useState(false);
  const [recentJobs, setRecentJobs] = useState<BackgroundJobSnapshot[]>([]);
  const popoverRef = useRef<HTMLDivElement | null>(null);
  const jobsPopoverRef = useRef<HTMLDivElement | null>(null);

  const refreshOverview = useCallback(() => {
    apiFetch<OverviewResponse>("/system/overview")
      .then((ov) => {
        setOverview(ov);
        if (ov.activeJob) {
          setActiveJob(ov.activeJob);
        }
      })
      .catch(() => {});
  }, []);

  useEffect(() => {
    refreshOverview();
  }, [pathname, refreshOverview]);

  // Listen for jobs triggered by any subpage (Pull Seeds, Project All, etc.)
  useEffect(() => {
    const onJobStarted = (ev: Event) => {
      const custom = ev as CustomEvent<BackgroundJobSnapshot>;
      if (custom.detail) {
        setBanner(null);
        setActiveJob(custom.detail);
      }
    };
    window.addEventListener(JOB_STARTED_EVENT, onJobStarted);
    return () => window.removeEventListener(JOB_STARTED_EVENT, onJobStarted);
  }, []);

  // Poll active background job until terminal state
  const activeJobId = activeJob?.jobId;
  const activeJobRunning = activeJob?.status === "Queued" || activeJob?.status === "Running";

  useEffect(() => {
    if (!activeJobId || !activeJobRunning) return;
    let alive = true;
    const timer = window.setInterval(async () => {
      try {
        const latest = await apiFetch<BackgroundJobSnapshot>(`/jobs/${activeJobId}`);
        if (!alive) return;
        setActiveJob(latest);
        if (latest.status !== "Queued" && latest.status !== "Running") {
          window.clearInterval(timer);
          const warnings = latest.warnings ?? [];
          setBanner({
            tone:
              latest.status === "Failed"
                ? "error"
                : latest.status === "Cancelled" || warnings.length > 0
                  ? "warn"
                  : "ok",
            text: `${latest.label}：${latest.message ?? latest.phase}`,
            warnings
          });
          setActiveJob(null);
          refreshOverview();
          window.dispatchEvent(new CustomEvent(SCAN_COMPLETED_EVENT, { detail: latest }));
        }
      } catch {
        // transient poll error; retry next tick
      }
    }, 1000);

    return () => {
      alive = false;
      window.clearInterval(timer);
    };
  }, [activeJobId, activeJobRunning, refreshOverview]);

  useEffect(() => {
    function handleOutside(e: MouseEvent) {
      if (popoverRef.current && !popoverRef.current.contains(e.target as Node)) {
        setThemeOpen(false);
      }
      if (jobsPopoverRef.current && !jobsPopoverRef.current.contains(e.target as Node)) {
        setJobsOpen(false);
      }
    }
    if (themeOpen || jobsOpen) {
      document.addEventListener("mousedown", handleOutside);
      return () => document.removeEventListener("mousedown", handleOutside);
    }
  }, [themeOpen, jobsOpen]);

  const loadRecentJobs = useCallback(() => {
    apiFetch<BackgroundJobSnapshot[]>("/jobs?limit=20")
      .then((list) => setRecentJobs(list))
      .catch(() => {});
  }, []);

  useEffect(() => {
    if (!jobsOpen) return;
    loadRecentJobs();
    const timer = window.setInterval(loadRecentJobs, 2000);
    return () => window.clearInterval(timer);
  }, [jobsOpen, loadRecentJobs]);

  async function triggerGlobalScan() {
    setLaunching(true);
    setBanner(null);
    try {
      const job = await apiFetch<BackgroundJobSnapshot>("/jobs/scan", {
        method: "POST",
        body: JSON.stringify({})
      });
      setActiveJob(job);
    } catch (e) {
      setBanner({
        tone: "error",
        text: `启动扫描任务失败：${e instanceof Error ? e.message : "请先配置存储挂载路径"}`
      });
    } finally {
      setLaunching(false);
    }
  }

  async function cancelJobById(jobId: string) {
    try {
      await apiFetch(`/jobs/${jobId}/cancel`, { method: "POST" });
      loadRecentJobs();
    } catch {
      // ignore if already finished
    }
  }

  async function cancelActiveJob() {
    if (!activeJob) return;
    await cancelJobById(activeJob.jobId);
  }

  return (
    <div className="min-h-screen flex flex-col pb-24 lg:pb-0 overflow-x-clip">
      {/* Top Cyber Telemetry Strip */}
      <div
        className="h-[32px] px-5 flex items-center justify-between text-[11px] font-mono-tech backdrop-blur-md"
        style={{
          backgroundColor: "var(--tn-bg-elevated)",
          borderBottom: "1px solid var(--tn-border)",
          color: "var(--tn-text-muted)"
        }}
      >
        <div className="flex items-center gap-3 truncate">
          <span className="inline-flex items-center gap-1.5 font-semibold" style={{ color: "var(--tn-accent)" }}>
            <span
              className="w-1.5 h-1.5 rounded-full animate-pulse"
              style={{ backgroundColor: "var(--tn-accent)", boxShadow: "0 0 8px var(--tn-accent)" }}
            />
            TIMENOTCH v{overview?.version ?? "1.0.0"}
          </span>
          <span className="hidden sm:inline opacity-40">/</span>
          <span className="hidden sm:inline">{overview?.dataStorePlugin ?? "SQLite (WAL)"}</span>
          <span className="hidden md:inline opacity-40">/</span>
          <span className="hidden md:inline">
            FFMPEG{" "}
            <strong style={{ color: overview?.ffmpegAvailable ? "var(--tn-ok-text)" : "var(--tn-warn-text)" }}>
              {overview?.ffmpegAvailable ? "● READY" : "○ STANDBY"}
            </strong>
          </span>
        </div>
        <div className="flex items-center gap-3 shrink-0">
          <span>WEBHOOK QUEUE: {overview?.counts.webhookQueuePending ?? 0}</span>
          <Link href="/plugins/" className="hover:underline" style={{ color: "var(--tn-text-secondary)" }}>
            AGPL-3.0
          </Link>
        </div>
      </div>

      {/* Floating Frosted Command Bar */}
      <header
        className="sticky top-0 z-30 backdrop-blur-xl"
        style={{
          backgroundColor: "var(--tn-glass)",
          borderBottom: "1px solid var(--tn-border)"
        }}
      >
        <div className="max-w-[1380px] mx-auto px-3.5 sm:px-6 h-[68px] flex items-center justify-between gap-2 sm:gap-4">
          <Link href="/" className="flex items-center gap-2.5 sm:gap-3 shrink-0 group">
            <TimeNotchMark />
            <div className="flex flex-col">
              <span className="font-display text-[18px] sm:text-[19px] leading-none tracking-tight" style={{ color: "var(--tn-text)" }}>
                Time<span style={{ color: "var(--tn-accent)" }}>Notch</span>
              </span>
              <span className="hidden sm:block font-mono-tech text-[10px] mt-1 tracking-[0.14em]" style={{ color: "var(--tn-text-muted)" }}>
                TIMELINE SYNC HUB
              </span>
            </div>
          </Link>

          <nav className="hidden lg:flex cw-segmented" aria-label="主导航">
            {NAV_ITEMS.map((item) => {
              const Icon = item.icon;
              const active =
                item.href === "/"
                  ? pathname === "/"
                  : pathname.startsWith(item.href.replace(/\/$/, ""));
              return (
                <Link
                  key={item.href}
                  href={item.href}
                  className={`cw-seg-item ${active ? "cw-seg-item-active" : ""}`}
                >
                  <Icon className="w-3.5 h-3.5" />
                  <span>{item.label}</span>
                </Link>
              );
            })}
          </nav>

          <div className="flex items-center gap-1.5 sm:gap-2.5 shrink-0">
            {/* Background Jobs History Popover (F-006) */}
            <div className="relative" ref={jobsPopoverRef}>
              <button
                type="button"
                onClick={() => {
                  setThemeOpen(false);
                  setJobsOpen((v) => !v);
                }}
                className="btn-ghost px-2.5 sm:px-3 py-2"
                aria-label="后台任务队列与历史"
                title="后台任务队列与历史记录"
              >
                <History className="w-4 h-4" style={{ color: activeJobRunning ? "var(--tn-accent)" : undefined }} />
                {(overview?.counts.activeJobs ?? 0) > 0 && (
                  <span
                    className="font-mono-tech text-[10.5px] font-semibold px-1.5 py-0.5 rounded-full"
                    style={{ backgroundColor: "var(--tn-accent-soft)", color: "var(--tn-accent)" }}
                  >
                    {overview?.counts.activeJobs}
                  </span>
                )}
              </button>

              {jobsOpen && (
                <div
                  className="absolute top-full right-0 mt-2.5 w-[380px] max-w-[92vw] cw-card p-4 z-50"
                  style={{ backgroundColor: "var(--tn-surface-solid)" }}
                >
                  <div className="flex items-center justify-between mb-3">
                    <div className="flex items-center gap-1.5">
                      <History className="w-3.5 h-3.5" style={{ color: "var(--tn-accent)" }} />
                      <span className="font-mono-tech text-[11px] uppercase" style={{ color: "var(--tn-text-secondary)" }}>
                        JOB QUEUE · 后台任务记录
                      </span>
                    </div>
                    <div className="flex items-center gap-1.5">
                      <button type="button" onClick={loadRecentJobs} className="btn-secondary-link px-2 py-1 text-[11px]">
                        <RefreshCw className="w-3 h-3" />
                      </button>
                      <button
                        type="button"
                        onClick={() => setJobsOpen(false)}
                        className="btn-secondary-link px-2 py-1"
                        aria-label="关闭任务记录面板"
                      >
                        <X className="w-3.5 h-3.5" />
                      </button>
                    </div>
                  </div>

                  <div className="max-h-[380px] overflow-y-auto flex flex-col gap-2.5">
                    {recentJobs.length === 0 && (
                      <div className="py-6 text-center text-[12.5px]" style={{ color: "var(--tn-text-muted)" }}>
                        暂无后台任务记录。触发扫描、拉取种子、全量下发或中央库推送后将在此追踪。
                      </div>
                    )}
                    {recentJobs.map((j) => {
                      const running = j.status === "Queued" || j.status === "Running";
                      const toneColor =
                        j.status === "Succeeded"
                          ? "var(--tn-ok-text)"
                          : j.status === "Failed"
                            ? "var(--tn-err-text)"
                            : running
                              ? "var(--tn-accent)"
                              : "var(--tn-warn-text)";
                      return (
                        <div key={j.jobId} className="cw-card-subtle p-3 flex flex-col gap-1.5">
                          <div className="flex items-center justify-between gap-2">
                            <span className="text-[12.5px] font-semibold truncate" style={{ color: "var(--tn-text)" }}>
                              {j.label}
                            </span>
                            <span className="font-mono-tech text-[10.5px] font-semibold uppercase shrink-0" style={{ color: toneColor }}>
                              {j.status}
                            </span>
                          </div>
                          <div className="font-mono-tech text-[11px] flex items-center justify-between gap-2" style={{ color: "var(--tn-text-muted)" }}>
                            <span className="truncate">{j.phase}</span>
                            <span className="shrink-0">
                              {j.totalItems > 0 ? `${j.processedItems}/${j.totalItems} (${j.percent}%)` : `${j.percent}%`}
                            </span>
                          </div>
                          {running && (
                            <div className="h-[5px] rounded-full overflow-hidden" style={{ backgroundColor: "var(--tn-bg)" }}>
                              <div
                                className="h-full rounded-full bg-aurora transition-all"
                                style={{ width: `${j.totalItems > 0 ? Math.max(5, j.percent) : 35}%` }}
                              />
                            </div>
                          )}
                          {j.message && (
                            <div className="text-[11.5px] leading-snug" style={{ color: "var(--tn-text-secondary)" }}>
                              {j.message}
                            </div>
                          )}
                          <div className="flex items-center justify-between gap-2 pt-1 font-mono-tech text-[10px]" style={{ color: "var(--tn-text-muted)" }}>
                            <span>{new Date(j.createdAtUtc).toLocaleTimeString("zh-CN")}</span>
                            {running && (
                              <button
                                type="button"
                                onClick={() => cancelJobById(j.jobId)}
                                className="btn-danger-ghost py-0.5 px-2 text-[10.5px]"
                              >
                                <Square className="w-2.5 h-2.5" /> 取消
                              </button>
                            )}
                          </div>
                        </div>
                      );
                    })}
                  </div>
                </div>
              )}
            </div>

            <div className="relative" ref={popoverRef}>
              <button
                type="button"
                onClick={() => {
                  setJobsOpen(false);
                  setThemeOpen((v) => !v);
                }}
                className="btn-ghost px-2.5 sm:px-3 py-2"
                aria-label="切换主题与配色"
                title="外观与主题色工坊"
              >
                <Palette className="w-4 h-4" style={{ color: "var(--tn-accent)" }} />
                <span
                  className="w-4 h-4 rounded-full border border-white/30"
                  style={{
                    backgroundImage: `linear-gradient(135deg, ${preset.swatch}, ${preset.swatch2})`,
                    boxShadow: `0 0 10px ${preset.accentGlow}`
                  }}
                />
              </button>

              {themeOpen && (
                <div
                  className="absolute top-full right-0 mt-2.5 w-[310px] cw-card p-4 z-50"
                  style={{ backgroundColor: "var(--tn-surface-solid)" }}
                >
                  <div className="flex items-center justify-between mb-3">
                    <div className="flex items-center gap-1.5">
                      <Sparkles className="w-3.5 h-3.5" style={{ color: "var(--tn-accent)" }} />
                      <span className="font-mono-tech text-[11px] uppercase" style={{ color: "var(--tn-text-secondary)" }}>
                        THEME STUDIO · 极光配色
                      </span>
                    </div>
                    <button
                      type="button"
                      onClick={() => setThemeOpen(false)}
                      className="btn-secondary-link px-2 py-1"
                      aria-label="关闭主题面板"
                    >
                      <X className="w-3.5 h-3.5" />
                    </button>
                  </div>

                  <div className="grid grid-cols-2 gap-1.5 p-1 rounded-[11px] mb-3.5" style={{ backgroundColor: "var(--tn-card-well)" }}>
                    <button
                      type="button"
                      onClick={() => setMode("dark")}
                      className={`flex items-center justify-center gap-1.5 py-1.5 rounded-[8px] text-[12.5px] font-medium cursor-pointer transition-all ${
                        mode === "dark" ? "cw-seg-item-active" : ""
                      }`}
                    >
                      <Moon className="w-3.5 h-3.5" /> 深色玻璃态
                    </button>
                    <button
                      type="button"
                      onClick={() => setMode("light")}
                      className={`flex items-center justify-center gap-1.5 py-1.5 rounded-[8px] text-[12.5px] font-medium cursor-pointer transition-all ${
                        mode === "light" ? "cw-seg-item-active" : ""
                      }`}
                    >
                      <Sun className="w-3.5 h-3.5" /> 明亮磨砂
                    </button>
                  </div>

                  <div className="grid grid-cols-2 gap-2">
                    {ACCENT_PRESETS.map((p) => {
                      const active = accent === p.id;
                      return (
                        <button
                          key={p.id}
                          type="button"
                          onClick={() => setAccent(p.id)}
                          className="flex items-center gap-2.5 p-2.5 rounded-[11px] text-left cursor-pointer transition-all"
                          style={{
                            background: active
                              ? `linear-gradient(125deg, ${p.accentSoft}, ${p.accentSoft2})`
                              : "var(--tn-card-well)",
                            border: active ? `1px solid ${p.accent}` : "1px solid var(--tn-border)",
                            boxShadow: active ? `0 0 18px -6px ${p.accentGlow}` : undefined
                          }}
                        >
                          <span
                            className="w-6 h-6 rounded-full flex items-center justify-center shrink-0 border border-white/25"
                            style={{
                              backgroundImage: `linear-gradient(135deg, ${p.swatch}, ${p.swatch2})`,
                              color: p.onAccent
                            }}
                          >
                            {active && <Check className="w-3.5 h-3.5" />}
                          </span>
                          <div className="min-w-0">
                            <div className="text-[12px] font-semibold truncate" style={{ color: "var(--tn-text)" }}>
                              {p.name}
                            </div>
                            <div className="text-[10px] truncate" style={{ color: "var(--tn-text-muted)" }}>
                              {p.tagline}
                            </div>
                          </div>
                        </button>
                      );
                    })}
                  </div>
                </div>
              )}
            </div>

            <button
              type="button"
              onClick={triggerGlobalScan}
              disabled={launching || activeJobRunning}
              className="btn-primary px-3 sm:px-[18px]"
            >
              {launching || activeJobRunning ? (
                <RefreshCw className="w-3.5 h-3.5 animate-spin" />
              ) : (
                <Play className="w-3.5 h-3.5" />
              )}
              <span className="hidden sm:inline">
                {activeJobRunning ? `任务执行中 ${Math.round(activeJob?.percent ?? 0)}%` : "立即扫描分析"}
              </span>
              <span className="sm:hidden">{activeJobRunning ? "运行中" : "扫描"}</span>
            </button>
          </div>
        </div>
      </header>

      {/* Live Async Background Job Progress Strip (F-006) */}
      {activeJob && (activeJob.status === "Queued" || activeJob.status === "Running") && (
        <div
          className="px-5 sm:px-6 py-3 backdrop-blur-md"
          style={{
            backgroundColor: "var(--tn-bg-elevated)",
            borderBottom: "1px solid color-mix(in srgb, var(--tn-accent) 40%, var(--tn-border))"
          }}
        >
          <div className="max-w-[1380px] mx-auto flex flex-col gap-2">
            <div className="flex flex-wrap items-center justify-between gap-3">
              <div className="flex items-center gap-2.5 min-w-0">
                <RefreshCw className="w-3.5 h-3.5 animate-spin shrink-0" style={{ color: "var(--tn-accent)" }} />
                <span className="text-[13px] font-semibold truncate" style={{ color: "var(--tn-text)" }}>
                  {activeJob.label}
                </span>
                <span className="font-mono-tech text-[11.5px] truncate" style={{ color: "var(--tn-text-secondary)" }}>
                  · {activeJob.phase}
                </span>
              </div>
              <div className="flex items-center gap-3 shrink-0">
                <span className="font-mono-tech text-[12px] font-semibold" style={{ color: "var(--tn-accent)" }}>
                  {activeJob.totalItems > 0
                    ? `${activeJob.processedItems}/${activeJob.totalItems} (${activeJob.percent}%)`
                    : activeJob.status === "Queued"
                      ? "排队中"
                      : "执行中…"}
                </span>
                <button type="button" onClick={cancelActiveJob} className="btn-danger-ghost py-1 px-2.5 text-[11.5px]">
                  <Square className="w-3 h-3" /> 取消任务
                </button>
              </div>
            </div>
            <div className="h-[6px] rounded-full overflow-hidden" style={{ backgroundColor: "var(--tn-card-well)" }}>
              <div
                className="h-full rounded-full bg-aurora transition-all duration-300"
                style={{
                  width: `${activeJob.totalItems > 0 ? Math.max(4, activeJob.percent) : 35}%`,
                  boxShadow: "0 0 12px var(--tn-accent-glow)"
                }}
              />
            </div>
          </div>
        </div>
      )}

      {/* Job Completion / Warning Banner */}
      {banner && (
        <div
          className="px-5 sm:px-6 py-2.5 text-[13.5px] backdrop-blur-md"
          style={{
            backgroundColor:
              banner.tone === "ok"
                ? "var(--tn-ok-bg)"
                : banner.tone === "warn"
                  ? "var(--tn-warn-bg)"
                  : "var(--tn-err-bg)",
            color:
              banner.tone === "ok"
                ? "var(--tn-ok-text)"
                : banner.tone === "warn"
                  ? "var(--tn-warn-text)"
                  : "var(--tn-err-text)",
            borderBottom: "1px solid var(--tn-border)"
          }}
        >
          <div className="max-w-[1380px] mx-auto flex flex-col gap-1">
            <div className="flex items-center justify-between gap-4">
              <span>{banner.text}</span>
              <button
                type="button"
                onClick={() => setBanner(null)}
                className="btn-secondary-link py-1 px-2.5 text-[11.5px] shrink-0"
              >
                关闭
              </button>
            </div>
            {banner.warnings && banner.warnings.length > 0 && (
              <ul className="font-mono-tech text-[11.5px] list-disc pl-5 opacity-90">
                {banner.warnings.slice(0, 5).map((w, i) => (
                  <li key={i}>{w}</li>
                ))}
                {banner.warnings.length > 5 && <li>另有 {banner.warnings.length - 5} 条警告…</li>}
              </ul>
            )}
          </div>
        </div>
      )}

      <main className="flex-1">{children}</main>

      <footer
        className="mt-16 backdrop-blur-md"
        style={{
          backgroundColor: "var(--tn-bg-elevated)",
          borderTop: "1px solid var(--tn-border)"
        }}
      >
        <div className="max-w-[1380px] mx-auto px-5 sm:px-6 py-8 flex flex-col md:flex-row items-start md:items-center justify-between gap-6">
          <div>
            <div className="font-mono-tech text-[11px] uppercase" style={{ color: "var(--tn-accent)" }}>
              TIMENOTCH · SINGLE SOURCE OF TIMELINE TRUTH
            </div>
            <p className="text-[13.5px] mt-1.5" style={{ color: "var(--tn-text-secondary)" }}>
              与 CrossWatch 对偶协同的独立媒体片段时间轴中枢 · 支持 Jellyfin / Silo / Tofa / .edl 与 GitHub Pages 静态中央库
            </p>
          </div>
          <div className="flex flex-wrap gap-3 text-[12.5px]">
            <Link href="/connections/" className="btn-secondary-link">连接与策略</Link>
            <Link href="/registry/" className="btn-secondary-link">Git 静态中央库</Link>
            <Link href="/plugins/" className="btn-secondary-link">GNU AGPL-3.0 声明</Link>
          </div>
        </div>
      </footer>

      {/* Mobile Floating Glass Dock */}
      <nav
        className="lg:hidden fixed bottom-3 inset-x-3 z-40 rounded-[16px] backdrop-blur-xl px-1.5 py-1.5 grid grid-cols-5 gap-1"
        style={{
          backgroundColor: "var(--tn-glass)",
          border: "1px solid var(--tn-border-strong)",
          boxShadow: "0 16px 36px -12px rgba(0, 0, 0, 0.7)"
        }}
        aria-label="移动端底部导航"
      >
        {NAV_ITEMS.map((item) => {
          const Icon = item.icon;
          const active =
            item.href === "/"
              ? pathname === "/"
              : pathname.startsWith(item.href.replace(/\/$/, ""));
          return (
            <Link
              key={item.href}
              href={item.href}
              className="flex flex-col items-center justify-center gap-0.5 py-1.5 rounded-[11px] text-[11px] font-medium transition-all"
              style={{
                background: active
                  ? "linear-gradient(125deg, var(--tn-accent-soft), var(--tn-accent-soft-2))"
                  : "transparent",
                color: active ? "var(--tn-accent)" : "var(--tn-text-muted)",
                border: active ? "1px solid color-mix(in srgb, var(--tn-accent) 36%, transparent)" : "1px solid transparent"
              }}
            >
              <Icon className="w-4 h-4" />
              <span>{item.short}</span>
            </Link>
          );
        })}
      </nav>
    </div>
  );
}
