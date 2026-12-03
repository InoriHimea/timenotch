"use client";

import React, { useCallback, useEffect, useMemo, useState } from "react";
import Link from "next/link";
import { AlertTriangle, CheckCircle2, ExternalLink, Filter, RefreshCw, Search, X } from "lucide-react";
import { apiFetch, formatTimecode, ProjectionJournalDto } from "@/lib/api";
import { Eyebrow, Notice, ProviderBadge } from "@/components/ui";

interface ConnectorLite {
  connectorId: string;
  name: string;
  pluginId: string;
}

const STATUS_FILTERS: Array<{ value: string; label: string }> = [
  { value: "", label: "全部状态" },
  { value: "Synced", label: "Synced · 已同步" },
  { value: "Failed", label: "Failed · 失败" },
  { value: "SkippedByPolicy", label: "Skipped · 跳过/未匹配" },
  { value: "Deleted", label: "Deleted · 已清空" }
];

export function ProjectionJournalDrawer({
  open,
  onClose,
  initialConnectorId = ""
}: {
  open: boolean;
  onClose: () => void;
  initialConnectorId?: string;
}) {
  const [journals, setJournals] = useState<ProjectionJournalDto[]>([]);
  const [connectors, setConnectors] = useState<ConnectorLite[]>([]);
  const [connectorFilter, setConnectorFilter] = useState(initialConnectorId);
  const [statusFilter, setStatusFilter] = useState("");
  const [keyword, setKeyword] = useState("");
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (open) {
      setConnectorFilter(initialConnectorId);
    }
  }, [open, initialConnectorId]);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const qs = new URLSearchParams({ limit: "500" });
      if (connectorFilter) qs.set("connectorId", connectorFilter);
      if (statusFilter) qs.set("status", statusFilter);

      const [jList, cList] = await Promise.all([
        apiFetch<ProjectionJournalDto[]>(`/journals?${qs.toString()}`),
        apiFetch<ConnectorLite[]>("/connectors").catch(() => [])
      ]);
      setJournals(jList);
      setConnectors(cList);
      setError(null);
    } catch (e) {
      setError(e instanceof Error ? e.message : "加载投射流水失败");
    } finally {
      setLoading(false);
    }
  }, [connectorFilter, statusFilter]);

  useEffect(() => {
    if (!open) return;
    void load();
  }, [open, load]);

  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") onClose();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [open, onClose]);

  const connectorById = useMemo(
    () => new Map(connectors.map((c) => [c.connectorId, c])),
    [connectors]
  );

  const visible = useMemo(() => {
    const kw = keyword.trim().toLowerCase();
    if (!kw) return journals;
    return journals.filter((j) => {
      const conn = connectorById.get(j.connectorId);
      return (
        j.connectorId.toLowerCase().includes(kw) ||
        (conn?.name.toLowerCase().includes(kw) ?? false) ||
        j.kind.toLowerCase().includes(kw) ||
        j.projectedKind.toLowerCase().includes(kw) ||
        j.mediaFileId.toLowerCase().includes(kw) ||
        (j.targetItemId?.toLowerCase().includes(kw) ?? false) ||
        (j.lastError?.toLowerCase().includes(kw) ?? false) ||
        j.payloadHash.toLowerCase().includes(kw)
      );
    });
  }, [journals, keyword, connectorById]);

  const stats = useMemo(
    () => ({
      total: visible.length,
      synced: visible.filter((j) => j.status === "Synced").length,
      failed: visible.filter((j) => j.status === "Failed").length,
      skipped: visible.filter((j) => j.status === "SkippedByPolicy" || j.status === "Deleted").length
    }),
    [visible]
  );

  if (!open) return null;

  return (
    <div
      className="fixed inset-0 z-50 flex justify-end bg-black/65 backdrop-blur-sm"
      onClick={onClose}
      role="dialog"
      aria-modal="true"
      aria-label="多端投射流水抽屉"
    >
      <div
        className="w-full max-w-[820px] h-full flex flex-col overflow-hidden border-l"
        style={{
          backgroundColor: "var(--tn-bg-elevated)",
          borderColor: "var(--tn-border-strong)",
          boxShadow: "-24px 0 64px -16px rgba(0,0,0,0.75)"
        }}
        onClick={(e) => e.stopPropagation()}
      >
        {/* Drawer Header */}
        <div
          className="px-6 py-5 flex items-start justify-between gap-4 shrink-0"
          style={{ borderBottom: "1px solid var(--tn-border)" }}
        >
          <div>
            <div className="flex items-center gap-2">
              <Filter className="w-3.5 h-3.5" style={{ color: "var(--tn-accent)" }} />
              <Eyebrow tone="accent">PROJECTION JOURNAL · 独立多端投射流水</Eyebrow>
            </div>
            <h2 className="font-display text-[22px] mt-1" style={{ color: "var(--tn-text)" }}>
              投射流水与故障排查
            </h2>
            <p className="text-[12.5px] mt-1" style={{ color: "var(--tn-text-muted)" }}>
              按连接器、状态与关键词筛选每一次幂等哈希下发记录；点击条目直达该集精修台。
            </p>
          </div>
          <div className="flex items-center gap-2 shrink-0">
            <button type="button" onClick={load} disabled={loading} className="btn-ghost py-2 px-3">
              <RefreshCw className={`w-3.5 h-3.5 ${loading ? "animate-spin" : ""}`} />
              刷新
            </button>
            <button type="button" onClick={onClose} className="btn-ghost p-2" aria-label="关闭投射流水抽屉">
              <X className="w-4 h-4" />
            </button>
          </div>
        </div>

        {/* Filter Bar */}
        <div
          className="px-6 py-4 flex flex-col gap-3 shrink-0"
          style={{ backgroundColor: "var(--tn-card-well)", borderBottom: "1px solid var(--tn-border)" }}
        >
          <div className="grid sm:grid-cols-[200px_1fr] gap-3">
            <select
              className="input-cw"
              value={connectorFilter}
              onChange={(e) => setConnectorFilter(e.target.value)}
              aria-label="按连接器筛选"
            >
              <option value="">全部连接器 ({connectors.length})</option>
              {connectors.map((c) => (
                <option key={c.connectorId} value={c.connectorId}>
                  {c.name} ({c.connectorId})
                </option>
              ))}
            </select>
            <div className="relative">
              <Search
                className="w-4 h-4 absolute left-3.5 top-1/2 -translate-y-1/2"
                style={{ color: "var(--tn-text-muted)" }}
              />
              <input
                className="input-cw pl-10"
                value={keyword}
                onChange={(e) => setKeyword(e.target.value)}
                placeholder="搜索连接器、目标类型、错误原因、文件 ID 或哈希…"
              />
            </div>
          </div>

          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex flex-wrap gap-1.5">
              {STATUS_FILTERS.map((sf) => (
                <button
                  key={sf.value || "all"}
                  type="button"
                  onClick={() => setStatusFilter(sf.value)}
                  className={`pill-outline text-[11.5px] ${statusFilter === sf.value ? "pill-outline-active" : ""}`}
                >
                  {sf.label}
                </button>
              ))}
            </div>
            <div className="font-mono-tech text-[11px] flex items-center gap-3" style={{ color: "var(--tn-text-muted)" }}>
              <span>TOTAL {stats.total}</span>
              <span style={{ color: "var(--tn-ok-text)" }}>OK {stats.synced}</span>
              <span style={{ color: stats.failed > 0 ? "var(--tn-err-text)" : "var(--tn-text-muted)" }}>
                ERR {stats.failed}
              </span>
            </div>
          </div>
        </div>

        {/* Scrollable Journal Feed */}
        <div className="flex-1 overflow-y-auto px-6 py-4 flex flex-col gap-3">
          {error && <Notice tone="error">{error}</Notice>}

          {!loading && visible.length === 0 && (
            <div className="cw-card text-center py-10">
              <div className="font-display text-[17px]" style={{ color: "var(--tn-text)" }}>
                没有匹配的投射流水
              </div>
              <p className="text-[13px] mt-1.5" style={{ color: "var(--tn-text-muted)" }}>
                请放宽筛选条件，或先完成媒体扫描 / 强制全量重新下发。
              </p>
            </div>
          )}

          {visible.map((j) => {
            const conn = connectorById.get(j.connectorId);
            const isOk = j.status === "Synced";
            const isErr = j.status === "Failed";
            return (
              <div key={j.journalId} className="cw-card-subtle flex flex-col gap-2">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div className="flex flex-wrap items-center gap-2">
                    <span
                      className="inline-flex items-center gap-1 font-mono-tech text-[10.5px] font-semibold uppercase px-2 py-0.5 rounded-[6px]"
                      style={{
                        backgroundColor: isOk
                          ? "var(--tn-ok-bg)"
                          : isErr
                            ? "var(--tn-err-bg)"
                            : "var(--tn-warn-bg)",
                        color: isOk
                          ? "var(--tn-ok-text)"
                          : isErr
                            ? "var(--tn-err-text)"
                            : "var(--tn-warn-text)"
                      }}
                    >
                      {isOk ? <CheckCircle2 className="w-3 h-3" /> : isErr ? <AlertTriangle className="w-3 h-3" /> : null}
                      {j.status}
                    </span>
                    {conn ? (
                      <>
                        <ProviderBadge pluginId={conn.pluginId} />
                        <span className="text-[13.5px] font-medium" style={{ color: "var(--tn-text)" }}>
                          {conn.name}
                        </span>
                      </>
                    ) : (
                      <span className="font-mono-tech text-[12px]" style={{ color: "var(--tn-text-secondary)" }}>
                        {j.connectorId}
                      </span>
                    )}
                  </div>
                  <div className="flex items-center gap-2">
                    <span className="font-mono-tech text-[11px]" style={{ color: "var(--tn-text-muted)" }}>
                      {new Date(j.projectedAtUtc).toLocaleString("zh-CN")}
                    </span>
                    <Link
                      href={`/library/?file=${j.mediaFileId}`}
                      onClick={onClose}
                      className="btn-secondary-link py-1 px-2.5 text-[11.5px]"
                    >
                      精修台 <ExternalLink className="w-3 h-3" />
                    </Link>
                  </div>
                </div>

                <div className="flex flex-wrap items-center justify-between gap-2 font-mono-tech text-[12px]">
                  <span style={{ color: "var(--tn-text-secondary)" }}>
                    {j.kind} →{" "}
                    <strong style={{ color: "var(--tn-accent)" }}>{j.projectedKind}</strong>
                    {" · "}
                    {formatTimecode(j.projectedStartSeconds)}–{formatTimecode(j.projectedEndSeconds)}
                  </span>
                  <span className="text-[11px]" style={{ color: "var(--tn-text-muted)" }}>
                    HASH {j.payloadHash.slice(0, 8)} · TRY #{j.attemptCount}
                    {j.targetItemId ? ` · ITEM ${j.targetItemId.slice(0, 12)}` : ""}
                  </span>
                </div>

                {j.lastError && (
                  <div
                    className="rounded-[8px] px-3 py-2 font-mono-tech text-[11.5px] break-all"
                    style={{
                      backgroundColor: "var(--tn-err-bg)",
                      color: "var(--tn-err-text)",
                      border: "1px solid var(--tn-err-border)"
                    }}
                  >
                    {j.lastError}
                  </div>
                )}
              </div>
            );
          })}
        </div>
      </div>
    </div>
  );
}
