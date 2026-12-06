"use client";

import React, { useCallback, useEffect, useState } from "react";
import { ChevronDown, CloudUpload, ExternalLink, Eye, RefreshCw } from "lucide-react";
import {
  apiFetch,
  BackgroundJobSnapshot,
  notifyJobStarted,
  ORIGIN_LABELS,
  SCAN_COMPLETED_EVENT,
  SegmentOriginKind
} from "@/lib/api";
import { CopyButton, Eyebrow, Notice, PageHeader, StatusBadge, Tooltip } from "@/components/ui";
import { useToast } from "@/components/ToastProvider";

interface RegistryConfig {
  providerPluginId: string;
  repositoryOwner: string;
  repositoryName: string;
  branch: string;
  pagesBaseUrl?: string;
  enabled: boolean;
  autoPullBeforeLocalAnalysis: boolean;
  autoPushBatch: boolean;
  allowedPushOrigins: SegmentOriginKind[];
  minConfidenceToPush: number;
  durationToleranceMs: number;
  lastSyncedCommitSha?: string;
  lastSyncedAtUtc?: string;
  hasAccessToken: boolean;
  isOverriddenByEnv: boolean;
  activeEnvOverrides: string[];
  syncIntervalMinutes: number;
  managedByEnvironment: boolean;
  defaultRepository: string;
  defaultPagesBaseUrl: string;
}

interface PreviewResponse {
  packCount: number;
  packs: Array<{ relativeGitPath: string; jsonContent: string }>;
}

const ENV_SPEC: Array<{ name: string; defaultVal: string; desc: string }> = [
  {
    name: "TIMENOTCH_REGISTRY_REPO",
    defaultVal: "InoriHimea/timenotch-registry",
    desc: "替换为自定义 GitHub 仓库（owner/repo），Pages 地址自动推导"
  },
  {
    name: "TIMENOTCH_REGISTRY_PAGES_URL",
    defaultVal: "https://inorihimea.github.io/timenotch-registry",
    desc: "自定义静态 Pages 基址（GitHub Pages / Cloudflare Pages / 自托管）"
  },
  {
    name: "TIMENOTCH_REGISTRY_BRANCH",
    defaultVal: "main",
    desc: "Git Trees 原子提交的目标分支"
  },
  {
    name: "TIMENOTCH_REGISTRY_TOKEN",
    defaultVal: "（留空 = 只读拉取）",
    desc: "Fine-Grained PAT（Contents: Read & Write），注入后解锁回推备份"
  },
  {
    name: "TIMENOTCH_REGISTRY_ENABLED",
    defaultVal: "true",
    desc: "设为 false 可彻底关闭中央库拉取与推送"
  },
  {
    name: "TIMENOTCH_REGISTRY_AUTO_PULL",
    defaultVal: "true",
    desc: "本地分析前是否优先从静态 Pages 回填时间轴"
  },
  {
    name: "TIMENOTCH_REGISTRY_AUTO_PUSH",
    defaultVal: "false",
    desc: "设为 true 开启定时批量推送（需同时配置令牌，零 diff 自动跳过）"
  },
  {
    name: "TIMENOTCH_REGISTRY_SYNC_INTERVAL_MINUTES",
    defaultVal: "360",
    desc: "定时推送检查周期（分钟，最低 5）"
  }
];

function HighlightedYaml({ code }: { code: string }) {
  const lines = code.split("\n");
  return (
    <pre className="font-mono-tech text-[11.5px] mt-3 whitespace-pre leading-[1.7] overflow-x-auto tn-scroll-dark pb-1">
      {lines.map((line, i) => {
        const trimmed = line.trimStart();
        if (trimmed.startsWith("#")) {
          return (
            <div key={i} style={{ color: "#8b95a7" }}>
              {line}
            </div>
          );
        }
        const colonIdx = line.indexOf(":");
        if (colonIdx > 0) {
          const keyPart = line.slice(0, colonIdx + 1);
          const valPart = line.slice(colonIdx + 1);
          return (
            <div key={i}>
              <span style={{ color: "#fbbf24" }}>{keyPart}</span>
              <span style={{ color: valPart.includes('"') ? "#34d399" : "#e2e8f0" }}>{valPart}</span>
            </div>
          );
        }
        return (
          <div key={i} style={{ color: "#cbd5e1" }}>
            {line || " "}
          </div>
        );
      })}
    </pre>
  );
}

function HighlightedTree({ code }: { code: string }) {
  const lines = code.split("\n");
  return (
    <pre className="font-mono-tech text-[11.5px] mt-3 whitespace-pre leading-[1.7] overflow-x-auto tn-scroll-dark pb-1">
      {lines.map((line, i) => {
        if (line.startsWith("/v1/")) {
          return (
            <div key={i} style={{ color: "#34d399" }}>
              {line}
            </div>
          );
        }
        if (line.startsWith("timenotch-registry/") || line.startsWith("Pages ")) {
          return (
            <div key={i} style={{ color: "#fbbf24" }}>
              {line}
            </div>
          );
        }
        const hashIdx = line.indexOf("#");
        if (hashIdx > -1) {
          return (
            <div key={i}>
              <span style={{ color: "#e2e8f0" }}>{line.slice(0, hashIdx)}</span>
              <span style={{ color: "#8b95a7" }}>{line.slice(hashIdx)}</span>
            </div>
          );
        }
        return (
          <div key={i} style={{ color: "#cbd5e1" }}>
            {line || " "}
          </div>
        );
      })}
    </pre>
  );
}

export default function RegistryPage() {
  const { pushToast } = useToast();
  const [cfg, setCfg] = useState<RegistryConfig | null>(null);
  const [preview, setPreview] = useState<PreviewResponse | null>(null);
  const [openPack, setOpenPack] = useState<string | null>(null);
  const [showAdvancedEnv, setShowAdvancedEnv] = useState(false);
  const [msg, setMsg] = useState<{ tone: "ok" | "error" | "info"; text: string } | null>(null);
  const [busy, setBusy] = useState(false);

  const loadConfig = useCallback(async () => {
    const c = await apiFetch<RegistryConfig>("/registry/config");
    setCfg(c);
  }, []);

  useEffect(() => {
    loadConfig().catch((e) => setMsg({ tone: "error", text: e instanceof Error ? e.message : "加载失败" }));
    const onDone = () => {
      void loadConfig();
    };
    window.addEventListener(SCAN_COMPLETED_EVENT, onDone);
    return () => window.removeEventListener(SCAN_COMPLETED_EVENT, onDone);
  }, [loadConfig]);

  async function runPreview() {
    setBusy(true);
    try {
      const data = await apiFetch<PreviewResponse>("/registry/preview", { method: "POST" });
      setPreview(data);
      pushToast(`已生成脱敏数据包预览（共 ${data.packCount} 个文件）`, "ok");
    } catch (e) {
      const errText = e instanceof Error ? e.message : "预览失败";
      setMsg({ tone: "error", text: errText });
      pushToast(errText, "error");
    } finally {
      setBusy(false);
    }
  }

  async function push() {
    setBusy(true);
    setMsg({ tone: "info", text: "已提交后台任务：构建脱敏数据包并通过 Git Trees API 生成单次原子提交…" });
    try {
      const job = await apiFetch<BackgroundJobSnapshot>("/jobs/registry-push", { method: "POST" });
      notifyJobStarted(job);
      setMsg({ tone: "ok", text: `中央库推送任务已入队（#${job.jobId}），可在顶部进度条实时查看结果。` });
      pushToast(`中央库推送任务已入队 (#${job.jobId})`, "ok");
    } catch (e) {
      const errText = e instanceof Error ? e.message : "推送失败";
      setMsg({ tone: "error", text: errText });
      pushToast(errText, "error");
    } finally {
      setBusy(false);
    }
  }

  const repoSlug = cfg ? `${cfg.repositoryOwner}/${cfg.repositoryName}` : "InoriHimea/timenotch-registry";
  const repoUrl = `https://github.com/${repoSlug}`;
  const pagesUrl = cfg?.pagesBaseUrl || "https://inorihimea.github.io/timenotch-registry";
  const canPush = Boolean(cfg?.enabled && cfg?.hasAccessToken);
  const activeSet = new Set(cfg?.activeEnvOverrides ?? []);

  const primaryEnvRows = ENV_SPEC.slice(0, 3);
  const advancedEnvRows = ENV_SPEC.slice(3);
  const overriddenAdvancedCount = advancedEnvRows.filter((r) => activeSet.has(r.name)).length;

  const dockerExample = cfg
    ? `# 默认无需任何环境变量即可自动拉取开源中央库：
#   ${cfg.defaultRepository}
#   ${cfg.defaultPagesBaseUrl}

# 如需替换为自建仓库并开启脱敏备份：
environment:
  TIMENOTCH_REGISTRY_REPO: "your-org/timenotch-registry"
  TIMENOTCH_REGISTRY_TOKEN: "github_pat_..."
  TIMENOTCH_REGISTRY_AUTO_PUSH: "true"
  # 可选：自定义 Pages / CDN 域名
  # TIMENOTCH_REGISTRY_PAGES_URL: "https://registry.example.com"`
    : "";

  const repoLayoutExample = `timenotch-registry/
├── schema/v1.season-pack.schema.json
├── data/series/tmdb/83/30983/
│   ├── meta.json      # 跨平台 ID 字典（零本地路径）
│   └── s01.json       # 集 → 时长变体 → 片段 + 来源
├── scripts/build-static-pages.mjs
└── .github/workflows/publish-pages.yml

Pages 静态接口：
/v1/series/tmdb/30983/s01.json
/v1/lookup/{tvdb|mal|bangumi|imdb}/{id}.json
/v1/catalog.json`;

  function renderEnvRow(item: { name: string; defaultVal: string; desc: string }, idx: number) {
    const overridden = activeSet.has(item.name);
    return (
      <div
        key={item.name}
        className="py-3 grid grid-cols-1 sm:grid-cols-[minmax(0,1.55fr)_minmax(0,0.85fr)_minmax(0,1.25fr)] gap-2 sm:gap-3 items-start sm:items-center"
        style={idx > 0 ? { borderTop: "1px solid var(--line)" } : undefined}
      >
        <div className="flex items-center gap-1.5 min-w-0">
          <code className="font-mono-tech text-[11px] font-medium truncate" title={item.name} style={{ color: "var(--ink)" }}>
            {item.name}
          </code>
          <CopyButton
            value={item.name}
            toastMessage={`已复制 ${item.name}`}
            size="xs"
            className="btn btn--icon !w-6 !h-6 shrink-0"
          />
        </div>
        <div className="flex items-center gap-1.5 min-w-0">
          {overridden ? (
            <StatusBadge tone="accent">已覆盖</StatusBadge>
          ) : (
            <code
              className="font-mono-tech text-[11px] px-2 py-0.5 rounded-[6px] truncate max-w-full"
              style={{
                backgroundColor: "var(--surface-2)",
                border: "1px solid var(--line)",
                color: "var(--ink-2)"
              }}
              title={item.defaultVal}
            >
              {item.defaultVal}
            </code>
          )}
        </div>
        <span className="text-[12px] leading-[1.5]" style={{ color: "var(--ink-2)" }}>
          {item.desc}
        </span>
      </div>
    );
  }

  return (
    <div>
      <PageHeader
        eyebrow="REGISTRY · 静态中央时间轴库"
        title="Git 静态中央库"
        lead="默认已内置官方开源静态中央库（InoriHimea/timenotch-registry），本地扫描前免配置自动拉取回填；如需切换自建镜像或开启脱敏回推，通过容器环境变量替换即可。"
        actions={
          <>
            <button type="button" onClick={runPreview} disabled={busy} className="btn btn--primary btn-primary">
              {busy ? <RefreshCw className="w-3.5 h-3.5 animate-spin" /> : <Eye className="w-3.5 h-3.5" />}
              预览脱敏数据包
            </button>
            <Tooltip
              align="right"
              content={
                canPush
                  ? "构建脱敏数据包并通过 Git Trees API 原子推送"
                  : "只读拉取模式：注入 TIMENOTCH_REGISTRY_TOKEN 后解锁推送"
              }
            >
              <button
                type="button"
                onClick={push}
                disabled={busy || !canPush}
                title={canPush ? "构建脱敏数据包并原子推送" : "只读拉取模式：设置 TIMENOTCH_REGISTRY_TOKEN 后可推送备份"}
                className="btn btn--secondary btn-ghost"
              >
                {busy ? (
                  <RefreshCw className="w-3.5 h-3.5 animate-spin" />
                ) : (
                  <CloudUpload className="w-3.5 h-3.5" style={{ color: canPush ? "var(--accent)" : undefined }} />
                )}
                立即推送备份
              </button>
            </Tooltip>
          </>
        }
      />

      <div className="max-w-[1440px] mx-auto px-4 sm:px-6 flex flex-col gap-6">
        {msg && <Notice tone={msg.tone}>{msg.text}</Notice>}

        {cfg && (
          <section className="grid lg:grid-cols-[1.35fr_1fr] gap-5 items-start">
            <div className="flex flex-col gap-5 min-w-0">
              {/* Active Effective Registry Status (Read-Only, Zero-Config) */}
              <div className="card cw-card flex flex-col gap-4">
                <div
                  className="flex flex-wrap items-center justify-between gap-2 pb-3"
                  style={{ borderBottom: "1px solid var(--line)" }}
                >
                  <div>
                    <Eyebrow>ACTIVE REGISTRY · 当前生效中央库</Eyebrow>
                    <div className="font-display text-[19px] mt-1" style={{ color: "var(--ink)" }}>
                      {!cfg.enabled
                        ? "中央库同步已停用"
                        : cfg.isOverriddenByEnv
                          ? "已通过环境变量自定义中央库"
                          : "内置开源中央库已就绪"}
                    </div>
                  </div>
                  <StatusBadge
                    tone={!cfg.enabled ? "muted" : cfg.isOverriddenByEnv ? "accent" : "ok"}
                    pulse={cfg.enabled}
                  >
                    {!cfg.enabled ? "DISABLED" : cfg.isOverriddenByEnv ? "ENV OVERRIDE" : "OPEN-SOURCE DEFAULT"}
                  </StatusBadge>
                </div>

                <div className="tn-divide-y">
                  <div className="py-2.5 flex flex-wrap items-center justify-between gap-2 text-[13px]">
                    <span style={{ color: "var(--ink-3)" }}>GitHub 仓库与分支</span>
                    <div className="inline-flex items-center gap-1.5 min-w-0">
                      <a
                        href={repoUrl}
                        target="_blank"
                        rel="noreferrer"
                        className="font-mono-tech inline-flex items-center gap-1.5 hover:underline break-all"
                        style={{ color: "var(--ink)" }}
                      >
                        {repoSlug}
                        <span style={{ color: "var(--ink-3)" }}>@{cfg.branch}</span>
                        <ExternalLink className="w-3.5 h-3.5 shrink-0" style={{ color: "var(--ink-3)" }} />
                      </a>
                      <CopyButton
                        value={repoSlug}
                        toastMessage="已复制 GitHub 仓库地址"
                        size="xs"
                        className="btn btn--icon !w-7 !h-7 shrink-0"
                      />
                    </div>
                  </div>

                  <div className="py-2.5 flex flex-wrap items-center justify-between gap-2 text-[13px]">
                    <span style={{ color: "var(--ink-3)" }}>Pages 静态接口基址</span>
                    <div className="inline-flex items-center gap-1.5 min-w-0">
                      <a
                        href={`${pagesUrl}/v1/catalog.json`}
                        target="_blank"
                        rel="noreferrer"
                        className="font-mono-tech inline-flex items-center gap-1.5 hover:underline break-all"
                        style={{ color: "var(--accent-text)" }}
                      >
                        {pagesUrl}
                        <ExternalLink className="w-3.5 h-3.5 shrink-0" />
                      </a>
                      <CopyButton
                        value={pagesUrl}
                        toastMessage="已复制 Pages 基址"
                        size="xs"
                        className="btn btn--icon !w-7 !h-7 shrink-0"
                      />
                    </div>
                  </div>

                  <div className="py-2.5 flex flex-wrap items-center justify-between gap-2 text-[13px]">
                    <span style={{ color: "var(--ink-3)" }}>拉取回填模式</span>
                    <div className="flex flex-wrap items-center gap-2">
                      <StatusBadge tone={cfg.enabled && cfg.autoPullBeforeLocalAnalysis ? "ok" : "muted"}>
                        {cfg.enabled && cfg.autoPullBeforeLocalAnalysis ? "自动启用" : "已关闭"}
                      </StatusBadge>
                      {cfg.enabled && cfg.autoPullBeforeLocalAnalysis && (
                        <span className="text-[12px]" style={{ color: "var(--ink-3)" }}>
                          本地分析前免配置查库
                        </span>
                      )}
                    </div>
                  </div>

                  <div className="py-2.5 flex flex-wrap items-center justify-between gap-2 text-[13px]">
                    <span style={{ color: "var(--ink-3)" }}>写入推送权限</span>
                    <div className="flex flex-wrap items-center gap-2">
                      <StatusBadge tone={cfg.hasAccessToken ? "ok" : "muted"}>
                        {cfg.hasAccessToken ? "已授权写入" : "只读"}
                      </StatusBadge>
                      <span className="text-[12px]" style={{ color: "var(--ink-3)" }}>
                        {cfg.hasAccessToken ? "TIMENOTCH_REGISTRY_TOKEN 已生效" : "未设置推送令牌"}
                      </span>
                    </div>
                  </div>

                  <div className="py-2.5 flex flex-wrap items-center justify-between gap-2 text-[13px]">
                    <span style={{ color: "var(--ink-3)" }}>定时批量推送</span>
                    <div className="flex flex-wrap items-center gap-2">
                      <StatusBadge
                        tone={cfg.enabled && cfg.autoPushBatch && cfg.hasAccessToken ? "ok" : "warn"}
                      >
                        {cfg.enabled && cfg.autoPushBatch && cfg.hasAccessToken ? "已开启" : "未开启"}
                      </StatusBadge>
                      <span className="text-[12px] tabular-nums" style={{ color: "var(--ink-3)" }}>
                        {cfg.enabled && cfg.autoPushBatch && cfg.hasAccessToken
                          ? `每 ${cfg.syncIntervalMinutes} 分钟 · 零 diff 自动跳过`
                          : cfg.autoPushBatch && !cfg.hasAccessToken
                            ? "待注入 TIMENOTCH_REGISTRY_TOKEN 后生效"
                            : "手动触发或设置 AUTO_PUSH=true"}
                      </span>
                    </div>
                  </div>

                  <div className="py-2.5 flex flex-wrap items-center justify-between gap-2 text-[13px]">
                    <span style={{ color: "var(--ink-3)" }}>脱敏打包阈值</span>
                    <span
                      className="font-mono-tech text-[12px] tabular-nums px-2 py-0.5 rounded-[6px]"
                      style={{
                        backgroundColor: "var(--surface-2)",
                        border: "1px solid var(--line)",
                        color: "var(--ink-2)"
                      }}
                    >
                      置信度 ≥ {cfg.minConfidenceToPush} · 变体容差 ±{cfg.durationToleranceMs}ms
                    </span>
                  </div>
                </div>

                <div className="pt-2.5 flex flex-wrap items-center gap-2" style={{ borderTop: "1px solid var(--line)" }}>
                  <span className="text-[12px] mr-1" style={{ color: "var(--ink-3)" }}>
                    允许打包来源：
                  </span>
                  {cfg.allowedPushOrigins.map((o) => (
                    <span key={o} className="chip-accent">
                      {ORIGIN_LABELS[o] ?? o}
                    </span>
                  ))}
                </div>

                {cfg.lastSyncedCommitSha && (
                  <div className="font-mono-tech text-[11.5px] pt-1 tabular-nums" style={{ color: "var(--accent-text)" }}>
                    LAST SYNC {cfg.lastSyncedCommitSha.slice(0, 7)}
                    {cfg.lastSyncedAtUtc ? ` · ${new Date(cfg.lastSyncedAtUtc).toLocaleString("zh-CN")}` : ""}
                  </div>
                )}
              </div>

              {/* Environment Variable Override Reference (Compact Table + Smooth Accordion) */}
              <div className="card cw-card flex flex-col gap-3">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <Eyebrow>ENVIRONMENT OVERRIDES · 环境变量替换</Eyebrow>
                  <StatusBadge tone={cfg.activeEnvOverrides.length > 0 ? "accent" : "muted"}>
                    {cfg.activeEnvOverrides.length > 0
                      ? `已覆盖 ${cfg.activeEnvOverrides.length} 项`
                      : "全部默认开源配置"}
                  </StatusBadge>
                </div>
                <p className="text-[13px]" style={{ color: "var(--ink-2)" }}>
                  无需在 Web 界面保存任何配置。如需切换到自建私有/Fork 仓库或开启脱敏回推，只需在 Docker / Unraid 模板中注入以下环境变量并重启容器：
                </p>

                {/* Semantic Table Header (visible on sm+) */}
                <div
                  className="hidden sm:grid sm:grid-cols-[minmax(0,1.55fr)_minmax(0,0.85fr)_minmax(0,1.25fr)] gap-3 pb-2 font-mono-tech text-[10.5px] uppercase tracking-wider"
                  style={{ color: "var(--ink-3)", borderBottom: "1px solid var(--line-strong)" }}
                >
                  <span>变量名</span>
                  <span>默认值</span>
                  <span>说明</span>
                </div>

                {/* Primary 3 env rows */}
                <div className="flex flex-col">
                  {primaryEnvRows.map((item, idx) => renderEnvRow(item, idx))}
                </div>

                {/* Advanced 5 env rows under smooth accordion */}
                <div className="pt-2" style={{ borderTop: "1px solid var(--line)" }}>
                  <button
                    type="button"
                    aria-expanded={showAdvancedEnv}
                    onClick={() => setShowAdvancedEnv((v) => !v)}
                    className="w-full flex items-center justify-between gap-2 py-1.5 text-[12.5px] font-medium cursor-pointer transition-colors"
                    style={{ color: "var(--ink-2)" }}
                  >
                    <span className="inline-flex items-center gap-2">
                      <span>高级变量</span>
                      <span
                        className="font-mono-tech text-[11px] px-1.5 py-0.5 rounded-full tabular-nums"
                        style={{
                          backgroundColor: "var(--surface-2)",
                          border: "1px solid var(--line)",
                          color: "var(--ink-3)"
                        }}
                      >
                        {advancedEnvRows.length}
                      </span>
                      {overriddenAdvancedCount > 0 && (
                        <span className="font-mono-tech text-[11px]" style={{ color: "var(--accent-text)" }}>
                          · 已覆盖 {overriddenAdvancedCount}
                        </span>
                      )}
                    </span>
                    <ChevronDown
                      className="w-4 h-4 transition-transform duration-200"
                      style={{
                        color: "var(--ink-3)",
                        transform: showAdvancedEnv ? "rotate(180deg)" : "rotate(0deg)"
                      }}
                    />
                  </button>

                  <div className="tn-accordion" data-open={showAdvancedEnv ? "true" : "false"}>
                    <div className="tn-accordion-inner">
                      <div className="pt-1 flex flex-col">
                        {advancedEnvRows.map((item, idx) => renderEnvRow(item, idx))}
                      </div>
                    </div>
                  </div>
                </div>
              </div>
            </div>

            {/* Right Sticky Column */}
            <div className="lg:sticky lg:top-[88px] self-start flex flex-col gap-5 min-w-0">
              <div className="cw-console">
                <div className="flex items-center justify-between gap-2 pb-2.5 border-b border-white/10">
                  <div className="flex items-center gap-2 min-w-0">
                    <Eyebrow tone="light">DOCKER / UNRAID OVERRIDE</Eyebrow>
                    <span className="font-mono-tech text-[10px] font-semibold px-1.5 py-0.5 rounded bg-white/10 text-amber-300">
                      YAML
                    </span>
                  </div>
                  <CopyButton
                    value={dockerExample}
                    toastMessage="已复制 Docker / Unraid 环境变量示例"
                    size="xs"
                    className="btn btn--icon !w-7 !h-7 !bg-white/5 !border-white/15 !text-slate-200 hover:!bg-white/10"
                  />
                </div>
                <HighlightedYaml code={dockerExample} />
              </div>

              <div className="cw-console">
                <div className="flex items-center justify-between gap-2 pb-2.5 border-b border-white/10">
                  <div className="flex items-center gap-2 min-w-0">
                    <Eyebrow tone="light">REPOSITORY LAYOUT</Eyebrow>
                    <span className="font-mono-tech text-[10px] font-semibold px-1.5 py-0.5 rounded bg-white/10 text-emerald-300">
                      TREE
                    </span>
                  </div>
                  <CopyButton
                    value={repoLayoutExample}
                    toastMessage="已复制仓库目录结构"
                    size="xs"
                    className="btn btn--icon !w-7 !h-7 !bg-white/5 !border-white/15 !text-slate-200 hover:!bg-white/10"
                  />
                </div>
                <HighlightedTree code={repoLayoutExample} />
              </div>

              <div className="card cw-card">
                <Eyebrow>SELF-HOST & CONTRIBUTE · 自建镜像与共建</Eyebrow>
                <p className="text-[13px] mt-2 leading-relaxed" style={{ color: "var(--ink-2)" }}>
                  可直接 Fork 官方开源中央库{" "}
                  <a
                    href={`https://github.com/${cfg.defaultRepository}`}
                    target="_blank"
                    rel="noreferrer"
                    className="font-mono-tech underline"
                    style={{ color: "var(--ink)" }}
                  >
                    {cfg.defaultRepository}
                  </a>{" "}
                  并在仓库 Settings → Pages 中选择 GitHub Actions，随后通过{" "}
                  <span className="font-mono-tech">TIMENOTCH_REGISTRY_REPO</span> 指向你的仓库即可独立托管。
                </p>
              </div>
            </div>
          </section>
        )}

        {preview && (
          <section className="card cw-card">
            <div className="flex flex-wrap items-center justify-between gap-3 mb-3">
              <Eyebrow>SANITIZED PACK PREVIEW · 共 {preview.packCount} 个文件</Eyebrow>
              {preview.packCount > preview.packs.length && (
                <span className="font-mono-tech text-[11px] tabular-nums" style={{ color: "var(--ink-3)" }}>
                  仅展示前 {preview.packs.length} 个文件预览
                </span>
              )}
            </div>
            {preview.packs.length === 0 && (
              <div className="py-6 text-[13px]" style={{ color: "var(--ink-3)" }}>
                当前暂无满足打包条件的剧集片段（需要具备 TMDB / Bangumi / TVDB 外部 ID 且达到推送置信度阈值）。
              </div>
            )}
            <div className="tn-divide-y">
              {preview.packs.map((p) => {
                const isOpen = openPack === p.relativeGitPath;
                return (
                  <div key={p.relativeGitPath}>
                    <div className="py-2.5 flex items-center justify-between gap-3">
                      <span className="font-mono-tech text-[12.5px] truncate" style={{ color: "var(--ink)" }}>
                        {p.relativeGitPath}
                      </span>
                      <div className="flex items-center gap-1.5 shrink-0">
                        <CopyButton
                          value={p.jsonContent}
                          toastMessage={`已复制 ${p.relativeGitPath}`}
                          size="xs"
                          className="btn btn--icon !w-7 !h-7"
                        />
                        <button
                          type="button"
                          onClick={() => setOpenPack(isOpen ? null : p.relativeGitPath)}
                          className="btn btn--secondary btn-secondary-link py-1 px-2.5 text-[12px] shrink-0"
                        >
                          {isOpen ? "收起 JSON" : "查看 JSON"}
                        </button>
                      </div>
                    </div>
                    {isOpen && (
                      <pre className="cw-console tn-scroll-dark font-mono-tech text-[12px] text-slate-200 mb-3 overflow-x-auto max-h-[420px]">
                        {p.jsonContent}
                      </pre>
                    )}
                  </div>
                );
              })}
            </div>
          </section>
        )}
      </div>
    </div>
  );
}
