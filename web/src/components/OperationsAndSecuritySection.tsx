"use client";

import React, { useCallback, useEffect, useState } from "react";
import { Database, Download, HardDrive, RefreshCw, ShieldAlert, ShieldCheck, Trash2 } from "lucide-react";
import { apiFetch, BackupsListResponseDto, getApiBase, SystemMetricsDto } from "@/lib/api";
import { Eyebrow, Notice, StatusBadge } from "@/components/ui";
import { useToast } from "@/components/ToastProvider";

function formatBytes(bytes: number): string {
  if (!Number.isFinite(bytes) || bytes <= 0) return "0 B";
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

function formatUptime(sec: number): string {
  const s = Math.max(0, Math.floor(sec));
  const d = Math.floor(s / 86400);
  const h = Math.floor((s % 86400) / 3600);
  const m = Math.floor((s % 3600) / 60);
  if (d > 0) return `${d}天 ${h}小时 ${m}分`;
  if (h > 0) return `${h}小时 ${m}分`;
  return `${m}分 ${s % 60}秒`;
}

export function OperationsAndSecuritySection() {
  const { pushToast } = useToast();
  const [metrics, setMetrics] = useState<SystemMetricsDto | null>(null);
  const [backups, setBackups] = useState<BackupsListResponseDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [creating, setCreating] = useState(false);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const [m, b] = await Promise.all([
        apiFetch<SystemMetricsDto>("/system/metrics"),
        apiFetch<BackupsListResponseDto>("/system/backups")
      ]);
      setMetrics(m);
      setBackups(b);
    } catch (err) {
      pushToast(`加载运维指标失败：${err instanceof Error ? err.message : String(err)}`, "error", 3500);
    } finally {
      setLoading(false);
    }
  }, [pushToast]);

  useEffect(() => {
    void load();
  }, [load]);

  const handleCreateBackup = async () => {
    setCreating(true);
    try {
      const created = await apiFetch<{ fileName: string; sizeBytes: number }>("/system/backups", {
        method: "POST"
      });
      pushToast(`在线热备份成功：${created.fileName} (${formatBytes(created.sizeBytes)})`, "ok", 3500);
      await load();
    } catch (err) {
      pushToast(`备份失败：${err instanceof Error ? err.message : String(err)}`, "error", 4000);
    } finally {
      setCreating(false);
    }
  };

  const handleDeleteBackup = async (fileName: string) => {
    if (!window.confirm(`确定删除备份文件 ${fileName} 吗？`)) return;
    try {
      await apiFetch(`/system/backups/${encodeURIComponent(fileName)}`, { method: "DELETE" });
      pushToast(`已删除备份 ${fileName}`, "info");
      await load();
    } catch (err) {
      pushToast(`删除失败：${err instanceof Error ? err.message : String(err)}`, "error");
    }
  };

  const apiBase = getApiBase();

  return (
    <div className="grid grid-cols-1 xl:grid-cols-2 gap-6 items-stretch">
      {/* Card: Runtime Metrics & Security Posture */}
      <section className="card min-w-0 flex flex-col gap-4">
        <div className="flex items-start justify-between gap-3">
          <div className="min-w-0">
            <Eyebrow>OBSERVABILITY &amp; SECURITY</Eyebrow>
            <h2
              className="font-display text-[17px] flex items-center gap-2 mt-1"
              style={{ color: "var(--ink)" }}
            >
              {metrics?.security.authRequired ? (
                <ShieldCheck className="w-4 h-4 shrink-0" style={{ color: "var(--ok)" }} />
              ) : (
                <ShieldAlert className="w-4 h-4 shrink-0" style={{ color: "var(--warn)" }} />
              )}
              <span>运行指标与访问安全状态</span>
            </h2>
          </div>
          <button type="button" onClick={load} disabled={loading} className="btn btn--soft-accent btn--sm">
            <RefreshCw className={`w-3.5 h-3.5 ${loading ? "animate-spin" : ""}`} />
            刷新
          </button>
        </div>

        {metrics && (
          <>
            <div className="grid grid-cols-2 sm:grid-cols-4 gap-2.5">
              {[
                ["运行时长", formatUptime(metrics.uptimeSeconds)],
                ["数据库体积", formatBytes(metrics.databaseSizeBytes)],
                ["投递成功率", `${(metrics.projections.successRate * 100).toFixed(1)}%`],
                ["任务队列", `运行 ${metrics.jobs.activeCount} / 排队 ${metrics.jobs.queuedCount}`],
                ["剧集 / 文件", `${metrics.catalog.seriesCount} / ${metrics.catalog.filesCount}`],
                ["已确认片段", String(metrics.catalog.verifiedSegmentsCount)],
                ["投递失败流水", String(metrics.projections.failedCount)],
                ["墓碑保护数", String(metrics.catalog.tombstonesCount)]
              ].map(([k, v]) => (
                <div
                  key={k}
                  className="rounded-[10px] px-3 py-2.5 min-w-0"
                  style={{ backgroundColor: "var(--surface-2)", border: "1px solid var(--line)" }}
                >
                  <div className="text-[11px] truncate" style={{ color: "var(--ink-3)" }}>
                    {k}
                  </div>
                  <div
                    className="font-mono-tech tabular-nums text-[13px] font-semibold mt-0.5 truncate"
                    style={{ color: "var(--ink)" }}
                  >
                    {v}
                  </div>
                </div>
              ))}
            </div>

            {metrics.security.publicUnauthenticatedAllowed ? (
              <Notice tone="error">
                <strong>危险：未启用鉴权且已显式允许公网访问：</strong>
                已设置 <code className="font-mono-tech">TIMENOTCH_ALLOW_PUBLIC_UNAUTHENTICATED=true</code>，任何网络都可无需登录访问
                控制台、媒体流（<code className="font-mono-tech">/api/v1/files/*/stream</code>）与全部管理接口。请立即设置{" "}
                <code className="font-mono-tech">TIMENOTCH_ADMIN_PASSWORD</code> 和/或{" "}
                <code className="font-mono-tech">TIMENOTCH_API_KEY</code>，并移除该放行开关。
              </Notice>
            ) : metrics.security.mediaStreamExposedWithoutAuth ? (
              <Notice tone="warn">
                <strong>当前未启用访问鉴权（仅限内网模式）：</strong>
                控制台与媒体流接口（<code className="font-mono-tech">/api/v1/files/*/stream</code>
                ）仅接受回环 / 私网 / Tailscale 来源，经反代或隧道转发的公网请求会被拒绝（HTTP 403）。如需从公网访问，请在容器环境变量中设置{" "}
                <code className="font-mono-tech">TIMENOTCH_ADMIN_PASSWORD</code>（Web 锁屏密码）和/或{" "}
                <code className="font-mono-tech">TIMENOTCH_API_KEY</code>，并为 Webhook 配置{" "}
                <code className="font-mono-tech">TIMENOTCH_WEBHOOK_SECRET</code>。
              </Notice>
            ) : (
              <Notice tone="ok">
                <strong>访问鉴权已启用：</strong>
                Web 密码登录（{metrics.security.passwordLoginEnabled ? "已开启" : "未开启"}）· API Key（
                {metrics.security.apiKeyEnabled ? "已开启" : "未开启"}）· Webhook 密钥（
                {metrics.security.webhookSecretEnabled ? "已开启" : "未开启"}）。
              </Notice>
            )}
          </>
        )}
      </section>

      {/* Card: SQLite Online Hot Backup */}
      <section className="card min-w-0 flex flex-col gap-4">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div className="min-w-0">
            <Eyebrow>SQLITE VACUUM INTO · HOT BACKUP</Eyebrow>
            <h2
              className="font-display text-[17px] flex items-center gap-2 mt-1"
              style={{ color: "var(--ink)" }}
            >
              <Database className="w-4 h-4 shrink-0" style={{ color: "var(--accent)" }} />
              <span>SQLite 在线热备份与轮转</span>
            </h2>
          </div>
          <div className="flex flex-wrap items-center gap-2 shrink-0">
            <StatusBadge tone={backups?.supported ? "ok" : "muted"}>
              {backups?.supported ? `每 ${backups.intervalHours}h · 留 ${backups.retentionCount} 份` : "非 SQLite 模式"}
            </StatusBadge>
            <button
              type="button"
              disabled={creating || !backups?.supported}
              onClick={handleCreateBackup}
              className="btn btn--ok"
            >
              <HardDrive className="w-3.5 h-3.5" />
              {creating ? "备份中…" : "立即热备份"}
            </button>
          </div>
        </div>

        <p className="text-[13px] leading-relaxed" style={{ color: "var(--ink-2)" }}>
          使用 SQLite <code className="font-mono-tech">VACUUM INTO</code> 在不停服、不中断写入的情况下生成一致性快照至数据目录{" "}
          <code className="font-mono-tech">backups/</code>；下载接口严格隔离主密钥{" "}
          <code className="font-mono-tech">.master.key</code>。
        </p>

        {!backups || backups.backups.length === 0 ? (
          <div
            className="text-[12.5px] py-6 px-4 text-center rounded-[10px]"
            style={{
              color: "var(--ink-3)",
              backgroundColor: "var(--surface-2)",
              border: "1px dashed var(--line-strong)"
            }}
          >
            尚无历史热备份文件，可点击右上角「立即热备份」生成第一份快照。
          </div>
        ) : (
          <div
            className="max-h-56 overflow-y-auto tn-divide-y rounded-[10px]"
            style={{ backgroundColor: "var(--surface-2)", border: "1px solid var(--line)" }}
          >
            {backups.backups.map((b) => (
              <div key={b.fileName} className="px-3.5 py-2.5 flex items-center justify-between gap-3 text-[12.5px]">
                <div className="min-w-0">
                  <div className="font-mono-tech truncate font-medium" style={{ color: "var(--ink)" }}>
                    {b.fileName}
                  </div>
                  <div className="text-[11.5px] font-mono-tech tabular-nums mt-0.5" style={{ color: "var(--ink-3)" }}>
                    {formatBytes(b.sizeBytes)} · {new Date(b.createdAtUtc).toLocaleString()}
                  </div>
                </div>
                <div className="flex items-center gap-1.5 shrink-0">
                  <a
                    href={`${apiBase}/system/backups/${encodeURIComponent(b.fileName)}/download`}
                    className="btn btn--soft-ok btn--sm"
                    download={b.fileName}
                  >
                    <Download className="w-3.5 h-3.5" />
                    下载
                  </a>
                  <button
                    type="button"
                    onClick={() => void handleDeleteBackup(b.fileName)}
                    className="btn-danger-ghost !px-2.5"
                    aria-label={`删除 ${b.fileName}`}
                  >
                    <Trash2 className="w-3.5 h-3.5" />
                  </button>
                </div>
              </div>
            ))}
          </div>
        )}
      </section>
    </div>
  );
}
