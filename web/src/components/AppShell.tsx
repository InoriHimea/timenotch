"use client";

import React, { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import {
  Activity,
  Check,
  Film,
  FolderSearch,
  GitBranch,
  History,
  Link2,
  Lock,
  LogOut,
  Moon,
  Palette,
  Puzzle,
  Radio,
  RefreshCw,
  Search,
  SlidersHorizontal,
  Sparkles,
  Square,
  Sun,
  X
} from "lucide-react";
import {
  apiFetch,
  AUTH_REQUIRED_EVENT,
  AuthStatusDto,
  BackgroundJobSnapshot,
  IngestStatusSnapshotDto,
  JOB_STARTED_EVENT,
  NETWORK_RESTRICTED_EVENT,
  OPEN_SCOPED_SCAN_EVENT,
  OverviewResponse,
  SCAN_COMPLETED_EVENT,
  ScanTriggerRequest
} from "@/lib/api";
import { ACCENT_PRESETS, useTheme } from "@/components/ThemeProvider";
import { useToast } from "@/components/ToastProvider";
import { ScopedScanModal } from "@/components/ScopedScanModal";

const NAV_ITEMS = [
  { href: "/", label: "总览", short: "总览", icon: Activity },
  { href: "/library/", label: "剧集库", short: "剧集库", icon: Film },
  { href: "/connections/", label: "连接与策略", short: "连接器", icon: Link2 },
  { href: "/registry/", label: "中央库", short: "中央库", icon: GitBranch },
  { href: "/plugins/", label: "插件", short: "插件", icon: Puzzle },
  { href: "/settings/", label: "系统设置", short: "设置", icon: SlidersHorizontal }
];

function TimeNotchMark() {
  return (
    <div
      className="w-8 h-8 rounded-[9px] flex items-center justify-center relative shrink-0 transition-transform duration-200 group-hover:scale-105"
      style={{
        backgroundColor: "var(--accent-soft)",
        border: "1px solid color-mix(in srgb, var(--accent) 32%, transparent)"
      }}
    >
      <svg width="20" height="20" viewBox="0 0 32 32" fill="none" aria-hidden="true">
        <path
          d="M4 16H10.5L13.8 9.5L18.2 22.5L21.5 16H28"
          stroke="var(--accent)"
          strokeWidth="2.8"
          strokeLinecap="round"
          strokeLinejoin="round"
        />
        <circle cx="13.8" cy="9.5" r="2.2" fill="var(--accent)" />
        <circle cx="18.2" cy="22.5" r="2.2" fill="var(--accent)" />
      </svg>
    </div>
  );
}

export function AppShell({ children }: { children: React.ReactNode }) {
  const pathname = usePathname();
  const router = useRouter();
  const { mode, accent, preset, setMode, setAccent } = useTheme();
  const { pushToast } = useToast();
  const [overview, setOverview] = useState<OverviewResponse | null>(null);
  const [ingestStatus, setIngestStatus] = useState<IngestStatusSnapshotDto | null>(null);
  const [authStatus, setAuthStatus] = useState<AuthStatusDto | null>(null);
  const [networkRestrictedError, setNetworkRestrictedError] = useState<string | null>(null);
  const [loginPassword, setLoginPassword] = useState("");
  const [loginError, setLoginError] = useState<string | null>(null);
  const [loggingIn, setLoggingIn] = useState(false);
  const [scanModalOpen, setScanModalOpen] = useState(false);
  const [scanModalPreset, setScanModalPreset] = useState<Partial<ScanTriggerRequest> | undefined>(undefined);
  const [activeJob, setActiveJob] = useState<BackgroundJobSnapshot | null>(null);
  const [banner, setBanner] = useState<{ tone: "ok" | "warn" | "error"; text: string; warnings?: string[] } | null>(null);
  const [themeOpen, setThemeOpen] = useState(false);
  const [jobsOpen, setJobsOpen] = useState(false);
  const [recentJobs, setRecentJobs] = useState<BackgroundJobSnapshot[]>([]);
  const [scrolled, setScrolled] = useState(false);
  const [globalSearch, setGlobalSearch] = useState("");
  const globalSearchRef = useRef<HTMLInputElement | null>(null);

  const popoverRef = useRef<HTMLDivElement | null>(null);
  const jobsPopoverRef = useRef<HTMLDivElement | null>(null);

  // GPU-composited sliding nav pill indicator
  const navRef = useRef<HTMLElement | null>(null);
  const navLinkRefs = useRef<Record<string, HTMLAnchorElement | null>>({});
  const [navClip, setNavClip] = useState<string>("inset(0 100% 0 0 round 8px)");
  const [navReady, setNavReady] = useState(false);

  const activeNavHref =
    NAV_ITEMS.find((item) =>
      item.href === "/" ? pathname === "/" : pathname.startsWith(item.href.replace(/\/$/, ""))
    )?.href ?? "/";

  const measureNav = useCallback(() => {
    const nav = navRef.current;
    const activeEl = navLinkRefs.current[activeNavHref];
    if (!nav || !activeEl) return;
    const cRect = nav.getBoundingClientRect();
    const aRect = activeEl.getBoundingClientRect();
    if (cRect.width === 0) return;
    const innerLeft = Math.max(0, aRect.left - cRect.left - 3);
    const innerRight = Math.max(0, cRect.right - aRect.right - 3);
    setNavClip(`inset(0px ${innerRight.toFixed(1)}px 0px ${innerLeft.toFixed(1)}px round 8px)`);
    setNavReady(true);
  }, [activeNavHref]);

  useLayoutEffect(() => {
    measureNav();
    const ro = typeof ResizeObserver !== "undefined" ? new ResizeObserver(measureNav) : null;
    if (ro && navRef.current) ro.observe(navRef.current);
    return () => ro?.disconnect();
  }, [measureNav]);

  useEffect(() => {
    const onScroll = () => setScrolled(window.scrollY > 8);
    onScroll();
    window.addEventListener("scroll", onScroll, { passive: true });
    return () => window.removeEventListener("scroll", onScroll);
  }, []);

  const refreshOverview = useCallback(() => {
    apiFetch<OverviewResponse>("/system/overview")
      .then((ov) => {
        setOverview(ov);
        if (ov.activeJob) {
          setActiveJob(ov.activeJob);
        }
      })
      .catch(() => {});
    apiFetch<IngestStatusSnapshotDto>("/ingest/status")
      .then((st) => setIngestStatus(st))
      .catch(() => {});
  }, []);

  const checkAuth = useCallback(() => {
    apiFetch<AuthStatusDto>("/auth/status")
      .then((st) => {
        setNetworkRestrictedError(null);
        setAuthStatus(st);
      })
      .catch(() => {});
  }, []);

  useEffect(() => {
    checkAuth();
    const onAuthReq = () => checkAuth();
    const onNetworkRestricted = (ev: Event) => {
      const custom = ev as CustomEvent<string | undefined>;
      setNetworkRestrictedError(
        custom.detail ||
          "TimeNotch 未启用鉴权，仅允许内网访问。请设置 TIMENOTCH_ADMIN_PASSWORD 或 TIMENOTCH_API_KEY 后再从公网访问。"
      );
    };
    const onOpenScan = (ev: Event) => {
      const custom = ev as CustomEvent<Partial<ScanTriggerRequest> | undefined>;
      setScanModalPreset(custom.detail ?? {});
      setScanModalOpen(true);
    };
    window.addEventListener(AUTH_REQUIRED_EVENT, onAuthReq);
    window.addEventListener(NETWORK_RESTRICTED_EVENT, onNetworkRestricted);
    window.addEventListener(OPEN_SCOPED_SCAN_EVENT, onOpenScan);
    return () => {
      window.removeEventListener(AUTH_REQUIRED_EVENT, onAuthReq);
      window.removeEventListener(NETWORK_RESTRICTED_EVENT, onNetworkRestricted);
      window.removeEventListener(OPEN_SCOPED_SCAN_EVENT, onOpenScan);
    };
  }, [checkAuth]);

  useEffect(() => {
    if (networkRestrictedError) return;
    if (authStatus && authStatus.authRequired && !authStatus.authenticated) return;
    refreshOverview();
  }, [pathname, refreshOverview, authStatus, networkRestrictedError]);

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
          const tone =
            latest.status === "Failed"
              ? "error"
              : latest.status === "Cancelled" || warnings.length > 0
                ? "warn"
                : "ok";
          const summaryText = `${latest.label}：${latest.message ?? latest.phase}`;
          setBanner({ tone, text: summaryText, warnings });
          pushToast(summaryText, tone, 3600);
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
  }, [activeJobId, activeJobRunning, refreshOverview, pushToast]);

  useEffect(() => {
    function handleOutside(e: MouseEvent) {
      if (popoverRef.current && !popoverRef.current.contains(e.target as Node)) {
        setThemeOpen(false);
      }
      if (jobsPopoverRef.current && !jobsPopoverRef.current.contains(e.target as Node)) {
        setJobsOpen(false);
      }
    }
    function handleEsc(e: KeyboardEvent) {
      if (e.key === "Escape") {
        setThemeOpen(false);
        setJobsOpen(false);
      }
    }
    if (themeOpen || jobsOpen) {
      document.addEventListener("mousedown", handleOutside);
      document.addEventListener("keydown", handleEsc);
      return () => {
        document.removeEventListener("mousedown", handleOutside);
        document.removeEventListener("keydown", handleEsc);
      };
    }
  }, [themeOpen, jobsOpen]);

  useEffect(() => {
    const onGlobalKey = (e: KeyboardEvent) => {
      if (e.key !== "/" || e.metaKey || e.ctrlKey || e.altKey) return;
      if (pathname.startsWith("/library")) return; // Library page manages its own "/" focus
      const tag = (e.target as HTMLElement | null)?.tagName;
      if (tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT") return;
      if (globalSearchRef.current) {
        e.preventDefault();
        globalSearchRef.current.focus();
      }
    };
    window.addEventListener("keydown", onGlobalKey);
    return () => window.removeEventListener("keydown", onGlobalKey);
  }, [pathname]);

  const loadRecentJobs = useCallback(() => {
    apiFetch<BackgroundJobSnapshot[]>("/jobs?limit=20")
      .then((list) => setRecentJobs(list))
      .catch(() => {});
    apiFetch<IngestStatusSnapshotDto>("/ingest/status")
      .then((st) => setIngestStatus(st))
      .catch(() => {});
  }, []);

  useEffect(() => {
    if (!jobsOpen) return;
    loadRecentJobs();
    const timer = window.setInterval(loadRecentJobs, 2000);
    return () => window.clearInterval(timer);
  }, [jobsOpen, loadRecentJobs]);

  async function handleLogin(e: React.FormEvent) {
    e.preventDefault();
    setLoggingIn(true);
    setLoginError(null);
    try {
      await apiFetch("/auth/login", {
        method: "POST",
        body: JSON.stringify({ password: loginPassword })
      });
      setLoginPassword("");
      checkAuth();
      refreshOverview();
      pushToast("登录成功", "ok");
    } catch (err) {
      setLoginError(err instanceof Error ? err.message : "密码验证失败");
    } finally {
      setLoggingIn(false);
    }
  }

  async function handleLogout() {
    await apiFetch("/auth/logout", { method: "POST" }).catch(() => {});
    setThemeOpen(false);
    checkAuth();
    pushToast("已退出登录", "info");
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
      {/* Tofa-Inspired Single-Row Sticky Frosted Command Bar */}
      <header
        className="sticky top-0 z-30 transition-shadow duration-200"
        style={{
          backgroundColor: "var(--tn-glass)",
          backdropFilter: "blur(14px)",
          WebkitBackdropFilter: "blur(14px)",
          borderBottom: "1px solid var(--line)",
          boxShadow: scrolled ? "var(--shadow-2)" : "none"
        }}
      >
        <div className="max-w-[1440px] mx-auto px-4 sm:px-6 h-[60px] flex items-center justify-between gap-3">
          <div className="flex items-center gap-4 lg:gap-6 min-w-0">
            <Link href="/" className="flex items-center gap-2.5 shrink-0 group">
              <TimeNotchMark />
              <div className="flex items-center gap-2">
                <span className="font-display text-[17px] sm:text-[18px] leading-none tracking-tight" style={{ color: "var(--ink)" }}>
                  Time<span style={{ color: "var(--accent-text)" }}>Notch</span>
                </span>
                <span
                  className="hidden sm:inline-flex items-center gap-1 font-mono-tech text-[10px] px-1.5 py-0.5 rounded-[5px]"
                  style={{
                    backgroundColor: "var(--surface-2)",
                    border: "1px solid var(--line)",
                    color: "var(--ink-3)"
                  }}
                  title={`FFmpeg: ${overview?.ffmpegAvailable ? "就绪" : "待命"} · ${overview?.dataStorePlugin ?? "SQLite (WAL)"}`}
                >
                  <span
                    className="w-1.5 h-1.5 rounded-full"
                    style={{ backgroundColor: overview?.ffmpegAvailable ? "var(--ok)" : "var(--warn)" }}
                  />
                  v{overview?.version ?? "1.2.10"}
                </span>
              </div>
            </Link>

            {/* Desktop Navigation with GPU Sliding Indicator */}
            <nav
              ref={navRef}
              className="hidden lg:flex cw-segmented cw-segmented--sliding"
              aria-label="主导航"
            >
              <div
                aria-hidden="true"
                className="cw-seg-indicator"
                style={{ clipPath: navClip, opacity: navReady ? 1 : 0 }}
              />
              {NAV_ITEMS.map((item) => {
                const Icon = item.icon;
                const active = item.href === activeNavHref;
                return (
                  <Link
                    key={item.href}
                    href={item.href}
                    ref={(el) => {
                      navLinkRefs.current[item.href] = el;
                    }}
                    className={`cw-seg-item ${active ? "cw-seg-item-active" : ""}`}
                  >
                    <Icon className="w-3.5 h-3.5" style={{ color: active ? "var(--accent-text)" : undefined }} />
                    <span>{item.label}</span>
                  </Link>
                );
              })}
            </nav>
          </div>

          <div className="flex items-center gap-1.5 sm:gap-2 shrink-0">
            {/* Global Tofa-style Quick Search */}
            <form
              onSubmit={(e) => {
                e.preventDefault();
                const q = globalSearch.trim();
                router.push(q ? `/library/?q=${encodeURIComponent(q)}` : "/library/");
              }}
              className="hidden md:flex relative w-[200px] xl:w-[260px]"
            >
              <Search
                className="w-3.5 h-3.5 absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none"
                style={{ color: "var(--ink-3)" }}
              />
              <input
                ref={globalSearchRef}
                value={globalSearch}
                onChange={(e) => setGlobalSearch(e.target.value)}
                placeholder="搜索剧集、单集…"
                aria-label="全局搜索剧集"
                className="w-full h-[36px] rounded-full pl-8 pr-8 text-[12.5px] outline-none transition-all"
                style={{
                  backgroundColor: "var(--surface)",
                  border: "1px solid var(--line-strong)",
                  color: "var(--ink)"
                }}
              />
              {globalSearch ? (
                <button
                  type="button"
                  onClick={() => setGlobalSearch("")}
                  aria-label="清空搜索"
                  className="absolute right-2.5 top-1/2 -translate-y-1/2 cursor-pointer"
                  style={{ color: "var(--ink-3)" }}
                >
                  <X className="w-3.5 h-3.5" />
                </button>
              ) : (
                <kbd
                  className="absolute right-2.5 top-1/2 -translate-y-1/2 font-mono-tech text-[10px] px-1.5 py-0.5 rounded-[5px] pointer-events-none"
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
            {/* Background Jobs History Popover */}
            <div className="relative" ref={jobsPopoverRef}>
              <button
                type="button"
                onClick={() => {
                  setThemeOpen(false);
                  setJobsOpen((v) => !v);
                }}
                className="btn btn--secondary px-2.5 sm:px-3"
                aria-label="后台任务队列与历史"
                title="后台任务队列与历史记录"
              >
                <History className="w-4 h-4" style={{ color: activeJobRunning ? "var(--accent)" : "var(--ink-2)" }} />
                {(overview?.counts.activeJobs ?? 0) > 0 && (
                  <span
                    className="font-mono-tech text-[11px] font-semibold px-1.5 py-0.5 rounded-full"
                    style={{ backgroundColor: "var(--accent-soft)", color: "var(--accent-text)" }}
                  >
                    {overview?.counts.activeJobs}
                  </span>
                )}
              </button>

              {jobsOpen && (
                <div
                  className="absolute top-full right-0 mt-2.5 w-[380px] max-w-[92vw] card p-4 z-50"
                  style={{ backgroundColor: "var(--surface)", boxShadow: "var(--shadow-3)" }}
                >
                  <div className="flex items-center justify-between mb-2">
                    <div className="flex items-center gap-1.5">
                      <History className="w-3.5 h-3.5" style={{ color: "var(--ink-3)" }} />
                      <span className="font-mono-tech text-[11px] font-semibold uppercase" style={{ color: "var(--ink-3)" }}>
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

                  {/* Runtime Telemetry Summary inside Jobs Popover */}
                  <div
                    className="flex flex-wrap items-center justify-between gap-2 px-2.5 py-1.5 rounded-[8px] mb-2 font-mono-tech text-[10.5px]"
                    style={{ backgroundColor: "var(--surface-2)", border: "1px solid var(--line)", color: "var(--ink-3)" }}
                  >
                    <span>{overview?.dataStorePlugin ?? "SQLite (WAL)"}</span>
                    <span>
                      FFMPEG{" "}
                      <strong style={{ color: overview?.ffmpegAvailable ? "var(--ok-fg)" : "var(--warn-fg)" }}>
                        {overview?.ffmpegAvailable ? "READY" : "STANDBY"}
                      </strong>
                    </span>
                    <span>WEBHOOK: {overview?.counts.webhookQueuePending ?? 0}</span>
                  </div>

                  {/* Realtime Ingest Watcher Strip */}
                  {ingestStatus && (
                    <div
                      className="flex items-center justify-between gap-2 px-2.5 py-1.5 rounded-[8px] mb-3 text-[11px]"
                      style={{
                        backgroundColor: "color-mix(in srgb, var(--ok) 10%, var(--surface-2))",
                        border: "1px solid color-mix(in srgb, var(--ok) 24%, transparent)",
                        color: "var(--ink-2)"
                      }}
                    >
                      <span className="inline-flex items-center gap-1.5 font-medium">
                        <Radio className="w-3 h-3" style={{ color: "var(--ok)" }} />
                        新入库即时监听：{ingestStatus.activeMountCount} 挂载
                      </span>
                      <span className="font-mono-tech text-[10.5px]" style={{ color: "var(--ink-3)" }}>
                        {ingestStatus.pendingStabilizingCount > 0
                          ? `${ingestStatus.pendingStabilizingCount} 稳定中`
                          : "实时待命"}
                      </span>
                    </div>
                  )}

                  <div className="max-h-[380px] overflow-y-auto flex flex-col gap-2.5">
                    {recentJobs.length === 0 && (
                      <div className="py-6 text-center text-[12.5px]" style={{ color: "var(--ink-3)" }}>
                        暂无后台任务记录。触发扫描、拉取种子、全量下发或中央库推送后将在此追踪。
                      </div>
                    )}
                    {recentJobs.map((j) => {
                      const running = j.status === "Queued" || j.status === "Running";
                      const toneColor =
                        j.status === "Succeeded"
                          ? "var(--ok-fg)"
                          : j.status === "Failed"
                            ? "var(--danger-fg)"
                            : running
                              ? "var(--accent-text)"
                              : "var(--warn-fg)";
                      return (
                        <div key={j.jobId} className="cw-card-subtle p-3 flex flex-col gap-1.5">
                          <div className="flex items-center justify-between gap-2">
                            <span className="text-[12.5px] font-semibold truncate" style={{ color: "var(--ink)" }}>
                              {j.label}
                            </span>
                            <span className="font-mono-tech text-[11px] font-semibold uppercase shrink-0" style={{ color: toneColor }}>
                              {j.status}
                            </span>
                          </div>
                          <div className="font-mono-tech text-[11px] flex items-center justify-between gap-2" style={{ color: "var(--ink-3)" }}>
                            <span className="truncate">{j.phase}</span>
                            <span className="shrink-0">
                              {j.totalItems > 0 ? `${j.processedItems}/${j.totalItems} (${j.percent}%)` : `${j.percent}%`}
                            </span>
                          </div>
                          {running && (
                            <div className="h-[5px] rounded-full overflow-hidden" style={{ backgroundColor: "var(--tn-surface-2)" }}>
                              <div
                                className="h-full rounded-full bg-aurora transition-transform origin-left duration-300"
                                style={{
                                  transform: `scaleX(${(j.totalItems > 0 ? Math.max(5, j.percent) : 35) / 100})`
                                }}
                              />
                            </div>
                          )}
                          {j.message && (
                            <div className="text-[11.5px] leading-snug" style={{ color: "var(--ink-2)" }}>
                              {j.message}
                            </div>
                          )}
                          <div className="flex items-center justify-between gap-2 pt-1 font-mono-tech text-[11px]" style={{ color: "var(--ink-3)" }}>
                            <span>{new Date(j.createdAtUtc).toLocaleTimeString("zh-CN")}</span>
                            {running && (
                              <button
                                type="button"
                                onClick={() => cancelJobById(j.jobId)}
                                className="btn-danger-ghost py-0.5 px-2 text-[11px]"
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

            {/* Theme & Accent Switcher */}
            <div className="relative" ref={popoverRef}>
              <button
                type="button"
                onClick={() => {
                  setJobsOpen(false);
                  setThemeOpen((v) => !v);
                }}
                className="btn btn--secondary px-2.5 sm:px-3"
                aria-label="切换主题与配色"
                title="外观与主题色工坊"
              >
                <Palette className="w-4 h-4" style={{ color: "var(--ink-2)" }} />
                <span
                  className="w-3.5 h-3.5 rounded-full"
                  style={{
                    backgroundColor: preset.swatch,
                    border: "1px solid rgba(28, 25, 23, 0.16)"
                  }}
                />
              </button>

              {themeOpen && (
                <div
                  className="absolute top-full right-0 mt-2.5 w-[310px] card p-4 z-50"
                  style={{ backgroundColor: "var(--surface)", boxShadow: "var(--shadow-3)" }}
                >
                  <div className="flex items-center justify-between mb-3">
                    <div className="flex items-center gap-1.5">
                      <Sparkles className="w-3.5 h-3.5" style={{ color: "var(--ink-3)" }} />
                      <span className="font-mono-tech text-[11px] font-semibold uppercase" style={{ color: "var(--ink-3)" }}>
                        APPEARANCE · 外观与强调色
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

                  <div className="grid grid-cols-2 gap-1 p-1 rounded-[10px] mb-3.5" style={{ backgroundColor: "var(--tn-seg-bg)" }}>
                    <button
                      type="button"
                      onClick={() => setMode("light")}
                      className={`flex items-center justify-center gap-1.5 py-1.5 rounded-[7px] text-[12.5px] font-medium cursor-pointer transition-all ${
                        mode === "light" ? "cw-seg-item-active" : ""
                      }`}
                    >
                      <Sun className="w-3.5 h-3.5" /> 浅色模式
                    </button>
                    <button
                      type="button"
                      onClick={() => setMode("dark")}
                      className={`flex items-center justify-center gap-1.5 py-1.5 rounded-[7px] text-[12.5px] font-medium cursor-pointer transition-all ${
                        mode === "dark" ? "cw-seg-item-active" : ""
                      }`}
                    >
                      <Moon className="w-3.5 h-3.5" /> 深色模式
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
                          className="flex items-center gap-2.5 p-2.5 rounded-[9px] text-left cursor-pointer transition-colors"
                          style={{
                            backgroundColor: active
                              ? mode === "light"
                                ? p.accentSoftLight
                                : p.accentSoftDark
                              : "var(--surface-2)",
                            border: active ? `1px solid ${p.accent}` : "1px solid var(--line)"
                          }}
                        >
                          <span
                            className="w-5 h-5 rounded-full flex items-center justify-center shrink-0"
                            style={{
                              backgroundColor: p.swatch,
                              color: p.onAccent
                            }}
                          >
                            {active && <Check className="w-3 h-3 tn-check-pop" />}
                          </span>
                          <div className="min-w-0">
                            <div className="text-[12px] font-semibold truncate" style={{ color: "var(--ink)" }}>
                              {p.name}
                            </div>
                            <div className="text-[11px] truncate" style={{ color: "var(--ink-3)" }}>
                              {p.tagline}
                            </div>
                          </div>
                        </button>
                      );
                    })}
                  </div>
                  {authStatus?.authRequired && authStatus.authenticated && (
                    <div className="mt-3 pt-3 flex items-center justify-between" style={{ borderTop: "1px solid var(--line)" }}>
                      <span className="text-[11.5px]" style={{ color: "var(--ink-3)" }}>管理员会话已验证</span>
                      <button
                        type="button"
                        onClick={handleLogout}
                        className="btn-ghost text-[11.5px] px-2.5 py-1 inline-flex items-center gap-1"
                        style={{ color: "var(--danger)" }}
                      >
                        <LogOut className="w-3 h-3" /> 退出登录
                      </button>
                    </div>
                  )}
                </div>
              )}
            </div>

            {/* Scoped Scan / Rebuild Modal Trigger */}
            <button
              type="button"
              onClick={() => {
                setScanModalPreset({});
                setScanModalOpen(true);
              }}
              className={`btn btn--accent px-3 sm:px-4 ${activeJobRunning ? "btn--scanning" : ""}`}
              title="日常新入库自动即时处理；点此进行首次建库或指定范围重建"
            >
              {activeJobRunning ? (
                <RefreshCw className="w-3.5 h-3.5 animate-spin" />
              ) : (
                <FolderSearch className="w-3.5 h-3.5" />
              )}
              <span className="hidden sm:inline">
                {activeJobRunning ? `任务执行中 ${Math.round(activeJob?.percent ?? 0)}%` : "扫描 / 重建"}
              </span>
              <span className="sm:hidden">{activeJobRunning ? "运行中" : "扫描"}</span>
            </button>
          </div>
        </div>
      </header>

      <ScopedScanModal
        open={scanModalOpen}
        preset={scanModalPreset}
        onClose={() => setScanModalOpen(false)}
      />

      {/* Secure-by-default LAN-only Network Gate (rendered when accessed from a public IP without auth) */}
      {networkRestrictedError && (
        <div
          className="fixed inset-0 z-50 flex items-center justify-center p-4"
          style={{ backgroundColor: "var(--bg)" }}
        >
          <div
            className="w-full max-w-[440px] rounded-[16px] p-6 flex flex-col gap-4"
            style={{
              backgroundColor: "var(--surface)",
              border: "1px solid var(--line-strong)",
              boxShadow: "var(--shadow-3)"
            }}
          >
            <div className="flex items-center gap-3">
              <div
                className="w-10 h-10 rounded-[11px] flex items-center justify-center shrink-0"
                style={{ backgroundColor: "var(--warn-soft)", color: "var(--warn)" }}
              >
                <Lock className="w-5 h-5" />
              </div>
              <div>
                <h1 className="font-display text-[18px]" style={{ color: "var(--ink)" }}>
                  仅限内网访问（未启用鉴权）
                </h1>
                <p className="text-[12px]" style={{ color: "var(--ink-3)" }}>
                  公网访问已被安全默认值拦截（HTTP 403）
                </p>
              </div>
            </div>
            <p className="text-[13px] leading-relaxed" style={{ color: "var(--ink-2)" }}>
              {networkRestrictedError}
            </p>
            <div
              className="rounded-[10px] p-3 text-[12px] leading-relaxed font-mono-tech"
              style={{ backgroundColor: "var(--surface-2)", border: "1px solid var(--line)", color: "var(--ink-2)" }}
            >
              TIMENOTCH_ADMIN_PASSWORD=&lt;强密码&gt;
            </div>
            <button
              type="button"
              onClick={() => checkAuth()}
              className="btn btn--accent py-2.5 text-[13px] justify-center"
            >
              重新检测连接
            </button>
          </div>
        </div>
      )}

      {/* Optional Zero-Friction Auth Gate (only rendered when TIMENOTCH_ADMIN_PASSWORD / API_KEY is enabled) */}
      {authStatus?.authRequired && !authStatus.authenticated && (
        <div
          className="fixed inset-0 z-50 flex items-center justify-center p-4"
          style={{ backgroundColor: "var(--bg)" }}
        >
          <form
            onSubmit={handleLogin}
            className="w-full max-w-[380px] rounded-[16px] p-6 flex flex-col gap-4"
            style={{
              backgroundColor: "var(--surface)",
              border: "1px solid var(--line-strong)",
              boxShadow: "var(--shadow-3)"
            }}
          >
            <div className="flex items-center gap-3">
              <div
                className="w-10 h-10 rounded-[11px] flex items-center justify-center shrink-0"
                style={{ backgroundColor: "var(--accent-soft)", color: "var(--accent-text)" }}
              >
                <Lock className="w-5 h-5" />
              </div>
              <div>
                <h1 className="font-display text-[19px]" style={{ color: "var(--ink)" }}>TimeNotch 访问验证</h1>
                <p className="text-[12px]" style={{ color: "var(--ink-3)" }}>
                  已开启管理员保护，请输入密码继续
                </p>
              </div>
            </div>
            {authStatus.passwordLoginEnabled ? (
              <>
                <input
                  type="password"
                  value={loginPassword}
                  onChange={(e) => setLoginPassword(e.target.value)}
                  placeholder="输入 TIMENOTCH_ADMIN_PASSWORD"
                  className="input-cw text-[13.5px] py-2.5"
                  autoFocus
                  required
                />
                {loginError && (
                  <div className="text-[12px]" style={{ color: "var(--danger)" }}>{loginError}</div>
                )}
                <button type="submit" disabled={loggingIn} className="btn btn--accent py-2.5 text-[13px] justify-center">
                  {loggingIn ? "验证中…" : "解锁控制台"}
                </button>
              </>
            ) : (
              <div className="text-[12.5px] leading-relaxed" style={{ color: "var(--ink-2)" }}>
                当前仅配置了 <code className="font-mono-tech">TIMENOTCH_API_KEY</code>。请在请求头携带{" "}
                <code className="font-mono-tech">X-Api-Key</code>，或配置{" "}
                <code className="font-mono-tech">TIMENOTCH_ADMIN_PASSWORD</code> 启用浏览器登录。
              </div>
            )}
          </form>
        </div>
      )}

      {/* Live Async Background Job Progress Strip */}
      {activeJob && (activeJob.status === "Queued" || activeJob.status === "Running") && (
        <div
          className="px-4 sm:px-6 py-3 backdrop-blur-md"
          style={{
            backgroundColor: "var(--tn-bg-elevated)",
            borderBottom: "1px solid color-mix(in srgb, var(--accent) 40%, var(--line))"
          }}
        >
          <div className="max-w-[1280px] mx-auto flex flex-col gap-2">
            <div className="flex flex-wrap items-center justify-between gap-3">
              <div className="flex items-center gap-2.5 min-w-0">
                <RefreshCw className="w-3.5 h-3.5 animate-spin shrink-0" style={{ color: "var(--accent)" }} />
                <span className="text-[13px] font-semibold truncate" style={{ color: "var(--ink)" }}>
                  {activeJob.label}
                </span>
                <span className="font-mono-tech text-[11.5px] truncate" style={{ color: "var(--ink-2)" }}>
                  · {activeJob.phase}
                </span>
              </div>
              <div className="flex items-center gap-3 shrink-0">
                <span className="font-mono-tech text-[12px] font-semibold" style={{ color: "var(--accent-text)" }}>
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
            <div className="h-[5px] rounded-full overflow-hidden" style={{ backgroundColor: "var(--tn-surface-2)" }}>
              <div
                className="h-full rounded-full bg-aurora transition-transform origin-left duration-300"
                style={{
                  transform: `scaleX(${(activeJob.totalItems > 0 ? Math.max(4, activeJob.percent) : 35) / 100})`
                }}
              />
            </div>
          </div>
        </div>
      )}

      {/* Job Completion / Warning Banner */}
      {banner && (
        <div
          className="px-4 sm:px-6 py-2.5 text-[13.5px] backdrop-blur-md"
          style={{
            backgroundColor:
              banner.tone === "ok"
                ? "var(--ok-soft)"
                : banner.tone === "warn"
                  ? "var(--warn-soft)"
                  : "var(--danger-soft)",
            color:
              banner.tone === "ok"
                ? "var(--ok-fg)"
                : banner.tone === "warn"
                  ? "var(--warn-fg)"
                  : "var(--danger-fg)",
            borderBottom: "1px solid var(--line)"
          }}
        >
          <div className="max-w-[1280px] mx-auto flex flex-col gap-1">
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

      <main key={pathname} className="flex-1 tn-page-enter">
        {children}
      </main>

      {/* Compressed Single-Line Footer */}
      <footer
        className="mt-10"
        style={{
          backgroundColor: "var(--tn-bg-elevated)",
          borderTop: "1px solid var(--line)"
        }}
      >
        <div className="max-w-[1440px] mx-auto px-4 sm:px-6 py-4 flex flex-col sm:flex-row items-start sm:items-center justify-between gap-2.5 text-[12.5px]">
          <div className="flex flex-wrap items-center gap-x-2.5 gap-y-1" style={{ color: "var(--ink-3)" }}>
            <span className="font-mono-tech font-semibold uppercase tracking-[0.06em]" style={{ color: "var(--ink-2)" }}>
              TIMENOTCH
            </span>
            <span className="opacity-40">·</span>
            <span>独立媒体片段时间轴中枢 · Jellyfin / Silo / Tofa / .edl &amp; Git 静态中央库</span>
          </div>
          <Link
            href="/plugins/"
            className="font-mono-tech text-[12px] font-medium hover:underline shrink-0"
            style={{ color: "var(--ink-2)" }}
          >
            AGPL-3.0 声明
          </Link>
        </div>
      </footer>

      {/* Mobile Floating Dock (<1024px) */}
      <nav
        className="lg:hidden fixed bottom-3 inset-x-3 z-40 rounded-[14px] px-1.5 py-1.5 grid grid-cols-6 gap-1"
        style={{
          backgroundColor: "var(--tn-glass)",
          backdropFilter: "blur(12px)",
          WebkitBackdropFilter: "blur(12px)",
          border: "1px solid var(--line-strong)",
          boxShadow: "var(--shadow-3)"
        }}
        aria-label="移动端底部导航"
      >
        {NAV_ITEMS.map((item) => {
          const Icon = item.icon;
          const active = item.href === activeNavHref;
          return (
            <Link
              key={item.href}
              href={item.href}
              className="flex flex-col items-center justify-center gap-0.5 min-h-[44px] py-1.5 rounded-[10px] text-[11px] font-medium transition-colors"
              style={{
                backgroundColor: active ? "var(--accent-soft)" : "transparent",
                color: active ? "var(--accent-text)" : "var(--ink-3)",
                border: active ? "1px solid color-mix(in srgb, var(--accent) 30%, transparent)" : "1px solid transparent"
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
