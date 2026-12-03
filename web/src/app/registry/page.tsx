"use client";

import React, { useCallback, useEffect, useState } from "react";
import { CloudUpload, Eye, RefreshCw } from "lucide-react";
import {
  apiFetch,
  BackgroundJobSnapshot,
  notifyJobStarted,
  ORIGIN_LABELS,
  OverviewResponse,
  SCAN_COMPLETED_EVENT,
  SegmentOriginKind
} from "@/lib/api";
import { Eyebrow, Field, Notice, PageHeader, Toggle } from "@/components/ui";

interface RegistryConfig {
  providerPluginId: string;
  repositoryOwner: string;
  repositoryName: string;
  branch: string;
  pagesBaseUrl?: string;
  encryptedAccessToken?: string;
  plainAccessToken?: string;
  clearAccessToken?: boolean;
  enabled: boolean;
  autoPullBeforeLocalAnalysis: boolean;
  autoPushBatch: boolean;
  allowedPushOrigins: SegmentOriginKind[];
  minConfidenceToPush: number;
  durationToleranceMs: number;
  lastSyncedCommitSha?: string;
  lastSyncedAtUtc?: string;
}

interface PreviewResponse {
  packCount: number;
  packs: Array<{ relativeGitPath: string; jsonContent: string }>;
}

const PUSHABLE: SegmentOriginKind[] = ["ManualUser", "ExternalSeed", "LocalAnalysis", "ThirdPartyPlatform"];

export default function RegistryPage() {
  const [cfg, setCfg] = useState<RegistryConfig | null>(null);
  const [preview, setPreview] = useState<PreviewResponse | null>(null);
  const [openPack, setOpenPack] = useState<string | null>(null);
  const [msg, setMsg] = useState<{ tone: "ok" | "error" | "info"; text: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const [syncIntervalMinutes, setSyncIntervalMinutes] = useState<number>(360);

  const loadConfig = useCallback(async () => {
    const [c, ov] = await Promise.all([
      apiFetch<RegistryConfig>("/registry/config"),
      apiFetch<OverviewResponse>("/system/overview").catch(() => null)
    ]);
    setCfg({ ...c, plainAccessToken: "", clearAccessToken: false });
    if (ov?.registrySyncIntervalMinutes) {
      setSyncIntervalMinutes(ov.registrySyncIntervalMinutes);
    }
  }, []);

  useEffect(() => {
    loadConfig().catch((e) => setMsg({ tone: "error", text: e instanceof Error ? e.message : "加载失败" }));
    const onDone = () => {
      void loadConfig();
    };
    window.addEventListener(SCAN_COMPLETED_EVENT, onDone);
    return () => window.removeEventListener(SCAN_COMPLETED_EVENT, onDone);
  }, [loadConfig]);

  async function save() {
    if (!cfg) return;
    setBusy(true);
    try {
      const saved = await apiFetch<RegistryConfig>("/registry/config", { method: "PUT", body: JSON.stringify(cfg) });
      setCfg({ ...saved, plainAccessToken: "", clearAccessToken: false });
      setMsg({ tone: "ok", text: "中央库配置已保存，访问令牌已通过 AES-GCM 加密存储。" });
    } catch (e) {
      setMsg({ tone: "error", text: e instanceof Error ? e.message : "保存失败" });
    } finally {
      setBusy(false);
    }
  }

  async function runPreview() {
    setBusy(true);
    try {
      setPreview(await apiFetch<PreviewResponse>("/registry/preview", { method: "POST" }));
    } catch (e) {
      setMsg({ tone: "error", text: e instanceof Error ? e.message : "预览失败" });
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
    } catch (e) {
      setMsg({ tone: "error", text: e instanceof Error ? e.message : "推送失败" });
    } finally {
      setBusy(false);
    }
  }

  return (
    <div>
      <PageHeader
        eyebrow="CENTRAL REGISTRY · GIT + GITHUB PAGES"
        title="零成本静态中央库"
        lead="TimeNotch 会自动脱敏（剥离一切本地路径、NAS 地址与密钥），按 TMDB / Bangumi / TVDB 分桶整理成确定性排序的 JSON，经单次原子 Commit 推送到你的 Git 仓库并发布至 GitHub Pages。"
        actions={
          <>
            <button type="button" onClick={runPreview} disabled={busy} className="btn-ghost">
              <Eye className="w-3.5 h-3.5" /> 预览脱敏数据包
            </button>
            <button type="button" onClick={push} disabled={busy || !cfg?.enabled} className="btn-primary">
              {busy ? <RefreshCw className="w-3.5 h-3.5 animate-spin" /> : <CloudUpload className="w-3.5 h-3.5" />}
              立即推送备份
            </button>
          </>
        }
      />

      <div className="max-w-[1380px] mx-auto px-5 sm:px-6 flex flex-col gap-8">
        {msg && <Notice tone={msg.tone}>{msg.text}</Notice>}

        {cfg && (
          <section className="grid lg:grid-cols-[1.35fr_1fr] gap-6">
            <div className="cw-card grid md:grid-cols-2 gap-4">
              <div className="md:col-span-2 flex flex-wrap gap-5 pb-2" style={{ borderBottom: "1px solid var(--tn-border)" }}>
                <Toggle checked={cfg.enabled} onChange={(v) => setCfg({ ...cfg, enabled: v })} label="启用中央库同步" />
                <Toggle
                  checked={cfg.autoPullBeforeLocalAnalysis}
                  onChange={(v) => setCfg({ ...cfg, autoPullBeforeLocalAnalysis: v })}
                  label="本地分析前先拉取中央库"
                />
                <Toggle
                  checked={cfg.autoPushBatch}
                  onChange={(v) => setCfg({ ...cfg, autoPushBatch: v })}
                  label={`定时批量推送（每 ${syncIntervalMinutes} 分钟，零 diff 自动跳过）`}
                />
              </div>

              <Field label="仓库所有者">
                <input
                  className="input-cw font-mono-tech"
                  value={cfg.repositoryOwner}
                  onChange={(e) => setCfg({ ...cfg, repositoryOwner: e.target.value })}
                  placeholder="InoriHimea"
                />
              </Field>
              <Field label="仓库名称">
                <input
                  className="input-cw font-mono-tech"
                  value={cfg.repositoryName}
                  onChange={(e) => setCfg({ ...cfg, repositoryName: e.target.value })}
                />
              </Field>
              <Field label="分支">
                <input
                  className="input-cw font-mono-tech"
                  value={cfg.branch}
                  onChange={(e) => setCfg({ ...cfg, branch: e.target.value })}
                />
              </Field>
              <Field label="Pages 静态地址" hint="例如 https://inorihimea.github.io/timenotch-registry">
                <input
                  className="input-cw font-mono-tech"
                  value={cfg.pagesBaseUrl ?? ""}
                  onChange={(e) => setCfg({ ...cfg, pagesBaseUrl: e.target.value })}
                />
              </Field>
              <div className="md:col-span-2">
                <Field
                  label="GitHub 细粒度访问令牌"
                  hint={
                    cfg.encryptedAccessToken
                      ? "已加密保存；留空保持不变，或输入新令牌覆盖"
                      : "仅需目标仓库 Contents: Read & Write 权限，经 AES-GCM 加密存储"
                  }
                >
                  <input
                    type="password"
                    className="input-cw font-mono-tech"
                    placeholder={cfg.encryptedAccessToken ? "已加密保存（留空保持不变）" : "github_pat_..."}
                    value={cfg.plainAccessToken ?? ""}
                    onChange={(e) => setCfg({ ...cfg, plainAccessToken: e.target.value, clearAccessToken: false })}
                  />
                </Field>
                {cfg.encryptedAccessToken && (
                  <div className="mt-2">
                    <Toggle
                      checked={Boolean(cfg.clearAccessToken)}
                      onChange={(v) => setCfg({ ...cfg, clearAccessToken: v, plainAccessToken: "" })}
                      label="清除已保存的访问令牌"
                    />
                  </div>
                )}
              </div>

              <Field label="最低置信度">
                <input
                  type="number"
                  step="0.05"
                  min="0"
                  max="1"
                  className="input-cw font-mono-tech"
                  value={cfg.minConfidenceToPush}
                  onChange={(e) => setCfg({ ...cfg, minConfidenceToPush: Number(e.target.value) || 0 })}
                />
              </Field>
              <Field label="时长变体容差（毫秒）" hint="区分 BD 版与 TV / WebRip 版（默认 ±1500ms）">
                <input
                  type="number"
                  step="100"
                  className="input-cw font-mono-tech"
                  value={cfg.durationToleranceMs}
                  onChange={(e) => setCfg({ ...cfg, durationToleranceMs: Number(e.target.value) || 1500 })}
                />
              </Field>

              <div className="md:col-span-2 pt-3" style={{ borderTop: "1px solid var(--tn-border)" }}>
                <Eyebrow>PUSH ADMISSION · 允许上传的来源</Eyebrow>
                <div className="flex flex-wrap gap-2 mt-2.5">
                  {PUSHABLE.map((o) => {
                    const on = cfg.allowedPushOrigins.includes(o);
                    return (
                      <button
                        key={o}
                        type="button"
                        className={`pill-outline ${on ? "pill-outline-active" : ""}`}
                        onClick={() =>
                          setCfg({
                            ...cfg,
                            allowedPushOrigins: on
                              ? cfg.allowedPushOrigins.filter((x) => x !== o)
                              : [...cfg.allowedPushOrigins, o]
                          })
                        }
                      >
                        {ORIGIN_LABELS[o]}
                      </button>
                    );
                  })}
                </div>
                <p className="text-[12px] mt-2" style={{ color: "var(--tn-text-muted)" }}>
                  从中央库拉回的数据不会被重复上传。第三方社区数据默认不上传，仅在需要完整镜像备份时勾选。
                </p>
              </div>

              <div className="md:col-span-2 pt-2">
                <button type="button" onClick={save} disabled={busy} className="btn-primary">
                  保存配置
                </button>
              </div>
            </div>

            <div className="flex flex-col gap-5">
              <div className="cw-console">
                <Eyebrow tone="light">REPOSITORY LAYOUT</Eyebrow>
                <pre className="font-mono-tech text-[12px] text-slate-300 mt-3 whitespace-pre-wrap leading-[1.65]">{`timenotch-registry/
├── schema/v1.season-pack.schema.json
├── data/series/tmdb/83/30983/
│   ├── meta.json      # 跨平台 ID 字典
│   └── s01.json       # 集 → 时长变体 → 片段 + 来源
├── scripts/build-static-pages.mjs
└── .github/workflows/publish-pages.yml

Pages 静态接口：
/v1/series/tmdb/30983/s01.json
/v1/lookup/{tvdb|mal|bangumi|imdb}/{id}.json
/v1/catalog.json`}</pre>
              </div>

              <div className="cw-card">
                <Eyebrow tone="accent">BOOTSTRAP · 一键初始化</Eyebrow>
                <p className="text-[13.5px] mt-2.5" style={{ color: "var(--tn-text-secondary)" }}>
                  将仓库内 <span className="font-mono-tech">deploy/registry-template/</span> 的内容复制到新的 GitHub 仓库，并在
                  Settings → Pages 中把构建来源设为 GitHub Actions。
                </p>
                {cfg.lastSyncedCommitSha && (
                  <div className="font-mono-tech text-[11.5px] mt-3" style={{ color: "var(--tn-text-muted)" }}>
                    LAST SYNC {cfg.lastSyncedCommitSha.slice(0, 7)} ·{" "}
                    {cfg.lastSyncedAtUtc ? new Date(cfg.lastSyncedAtUtc).toLocaleString("zh-CN") : ""}
                  </div>
                )}
              </div>
            </div>
          </section>
        )}

        {preview && (
          <section className="cw-card">
            <div className="flex items-center justify-between gap-3 mb-3">
              <Eyebrow tone="accent">SANITIZED PACK PREVIEW · 共 {preview.packCount} 个文件</Eyebrow>
              {preview.packCount > preview.packs.length && (
                <span className="font-mono-tech text-[11px]" style={{ color: "var(--tn-text-muted)" }}>
                  仅展示前 {preview.packs.length} 个文件预览
                </span>
              )}
            </div>
            <div className="divide-y" style={{ borderColor: "var(--tn-border)" }}>
              {preview.packs.map((p) => (
                <div key={p.relativeGitPath}>
                  <div className="py-2.5 flex items-center justify-between gap-3">
                    <span className="font-mono-tech text-[12.5px] truncate" style={{ color: "var(--tn-text)" }}>
                      {p.relativeGitPath}
                    </span>
                    <button
                      type="button"
                      onClick={() => setOpenPack(openPack === p.relativeGitPath ? null : p.relativeGitPath)}
                      className="btn-secondary-link shrink-0"
                    >
                      {openPack === p.relativeGitPath ? "收起 JSON" : "查看 JSON"}
                    </button>
                  </div>
                  {openPack === p.relativeGitPath && (
                    <pre className="cw-console font-mono-tech text-[12px] text-slate-300 mb-3 overflow-x-auto max-h-[420px]">
                      {p.jsonContent}
                    </pre>
                  )}
                </div>
              ))}
            </div>
          </section>
        )}
      </div>
    </div>
  );
}
