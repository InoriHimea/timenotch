"use client";

import React, { useCallback, useEffect, useState } from "react";
import { ChevronDown, Plus, PlugZap, Scale, Terminal, Trash2 } from "lucide-react";
import { apiFetch, formatEnumLabel } from "@/lib/api";
import { CountUpNumber, Eyebrow, Field, Notice, PageHeader, StatusBadge } from "@/components/ui";
import { useToast } from "@/components/ToastProvider";

interface PluginManifest {
  id: string;
  name: string;
  version: string;
  author: string;
  license: string;
  runtimeMode: string;
  axes: string[];
  description: string;
  endpointUrl?: string;
}

interface PluginsResponse {
  manifests: PluginManifest[];
  connectors: Array<{ pluginId: string; displayName: string }>;
  analyzers: Array<{ pluginId: string; executionOrder: number; supportedKinds: string[] }>;
  communitySources: Array<{ pluginId: string; priority: number }>;
  metadataProviders: Array<{ pluginId: string; priority: number }>;
  storageBackends: Array<{ pluginId: string; supportedKind: string }>;
  notificationChannels?: Array<{ pluginId: string }>;
}

interface NoticesResponse {
  project: string;
  license: string;
  gplSection13Notice: string;
  upstreamProjects: Array<{ name: string; license: string; url: string; role: string }>;
}

const AXES = [
  ["StorageBackend", "存储后端", "Local / NFS / SMB → WebDAV、S3、OpenList、rclone"],
  ["DataStore", "数据库", "SQLite WAL / PostgreSQL (Npgsql) → MySQL"],
  ["MetadataProvider", "元数据", "TMM / Kodi NFO → TMM API、.vsmeta、bangumi.ini"],
  ["SegmentAnalyzer", "分析器与社区源", "章节 / 音频指纹 / 关键帧 / 字幕 / 社区源 → AI 视觉、弹幕高能点"],
  ["RegistrySync", "中央库", "GitHub Pages → Gitea、Cloudflare R2"],
  ["SegmentConnector", "连接器", "Jellyfin / Silo / Tofa / EDL → Plex、Emby、Stash"],
  ["TriggerSource", "触发与通知", "Webhook 静默期队列 / Gotify / Discord / Webhook → Telegram、ntfy"]
] as const;

const HTTP_AXES = [
  { value: "SegmentConnector", label: "Segment Connector · 播放器连接器（/health /resolve /pull /push）" },
  { value: "NotificationChannel", label: "Notification Channel · 事件通知通道（/notify）" }
] as const;

interface HttpPluginDraft {
  id: string;
  name: string;
  version: string;
  author: string;
  endpointUrl: string;
  axes: string[];
  description: string;
}

const emptyDraft = (): HttpPluginDraft => ({
  id: "",
  name: "",
  version: "1.0.0",
  author: "Custom",
  endpointUrl: "",
  axes: ["SegmentConnector"],
  description: ""
});

export default function PluginsPage() {
  const { pushToast } = useToast();
  const [plugins, setPlugins] = useState<PluginsResponse | null>(null);
  const [notices, setNotices] = useState<NoticesResponse | null>(null);
  const [draft, setDraft] = useState<HttpPluginDraft | null>(null);
  const [protocolOpen, setProtocolOpen] = useState(false);
  const [noticesOpen, setNoticesOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [msg, setMsg] = useState<{ tone: "ok" | "error" | "info"; text: string } | null>(null);

  const load = useCallback(async () => {
    try {
      const [p, n] = await Promise.all([
        apiFetch<PluginsResponse>("/plugins"),
        apiFetch<NoticesResponse>("/about/notices")
      ]);
      setPlugins(p);
      setNotices(n);
    } catch (e) {
      setMsg({ tone: "error", text: e instanceof Error ? e.message : "加载失败" });
    }
  }, []);

  useEffect(() => {
    void load();
    if (typeof window !== "undefined" && window.location.hash === "#notices") {
      setNoticesOpen(true);
    }
  }, [load]);

  function getAxisCount(axis: string): number {
    if (!plugins) return 0;
    switch (axis) {
      case "StorageBackend":
        return plugins.storageBackends.length;
      case "MetadataProvider":
        return plugins.metadataProviders.length;
      case "SegmentAnalyzer":
        return plugins.analyzers.length + plugins.communitySources.length;
      case "SegmentConnector":
        return plugins.connectors.length;
      case "TriggerSource": {
        const triggerCount = plugins.manifests.filter((m) => m.axes.includes("TriggerSource")).length;
        const notifCount = plugins.notificationChannels?.length ?? 0;
        return triggerCount + notifCount;
      }
      default:
        return plugins.manifests.filter((m) => m.axes.includes(axis)).length;
    }
  }

  async function registerHttpPlugin() {
    if (!draft) return;
    if (!draft.id.trim() || !draft.name.trim() || !draft.endpointUrl.trim()) {
      setMsg({ tone: "error", text: "请完整填写插件 ID、名称与 HTTP 服务端点 URL。" });
      return;
    }
    if (draft.axes.length === 0) {
      setMsg({ tone: "error", text: "请至少选择一个扩展轴。" });
      return;
    }
    setBusy(true);
    try {
      await apiFetch("/plugins/http-register", {
        method: "POST",
        body: JSON.stringify({
          id: draft.id.trim(),
          name: draft.name.trim(),
          version: draft.version.trim() || "1.0.0",
          author: draft.author.trim() || "Custom",
          license: "Custom",
          runtimeMode: "HttpJsonRpc",
          axes: draft.axes,
          description: draft.description.trim(),
          endpointUrl: draft.endpointUrl.trim()
        })
      });
      const registeredName = draft.name.trim();
      setDraft(null);
      setMsg({
        tone: "ok",
        text: `外部 HTTP/JSON 插件「${registeredName}」已注册并持久化写入 data/plugins/，重启后自动保留。`
      });
      pushToast(`已注册外部插件「${registeredName}」`, "ok");
      await load();
    } catch (e) {
      const errText = e instanceof Error ? e.message : "注册外部插件失败";
      setMsg({ tone: "error", text: errText });
      pushToast(errText, "error");
    } finally {
      setBusy(false);
    }
  }

  async function unregisterHttpPlugin(id: string, name: string) {
    if (
      !window.confirm(
        `确定注销外部 HTTP/JSON 插件「${name}」(${id}) 吗？\n对应的 .plugin.json 清单文件也会一并移除。`
      )
    ) {
      return;
    }
    setBusy(true);
    try {
      await apiFetch(`/plugins/http-register/${encodeURIComponent(id)}`, { method: "DELETE" });
      setMsg({ tone: "ok", text: `已注销外部插件「${name}」。` });
      pushToast(`已注销外部插件「${name}」`, "ok");
      await load();
    } catch (e) {
      const errText = e instanceof Error ? e.message : "注销失败";
      setMsg({ tone: "error", text: errText });
      pushToast(errText, "error");
    } finally {
      setBusy(false);
    }
  }

  return (
    <div>
      <PageHeader
        eyebrow="MICROKERNEL · BUILT-INS AS PLUGINS"
        title="插件与开源声明"
        lead="TimeNotch 内核仅依赖契约层。存储、数据库、元数据、分析器、中央库、连接器与触发/通知全部以统一 SPI 注册：支持 .NET DLL 动态隔离加载，也支持可视化注册并持久化的跨语言 HTTP/JSON 插件。"
        actions={
          <button
            type="button"
            onClick={() => setDraft(emptyDraft())}
            className={draft ? "btn btn--secondary btn-ghost" : "btn btn--primary btn-primary"}
          >
            <Plus className="w-4 h-4" /> 注册 HTTP/JSON 外部插件
          </button>
        }
      />

      <div className="max-w-[1440px] mx-auto px-4 sm:px-6 flex flex-col gap-7">
        {msg && <Notice tone={msg.tone}>{msg.text}</Notice>}

        {/* Interactive HTTP/JSON External Plugin Registration Form (F-009) */}
        {draft && (
          <section className="card cw-card grid md:grid-cols-2 gap-4" style={{ borderColor: "var(--line-strong)" }}>
            <div className="md:col-span-2 flex items-center justify-between gap-3">
              <div>
                <Eyebrow>HTTP/JSON PLUGIN REGISTRY · 跨语言外部插件注册</Eyebrow>
                <div className="text-[13px] mt-1" style={{ color: "var(--ink-2)" }}>
                  注册后立即生效并写入 <span className="font-mono-tech">data/plugins/&lt;id&gt;.plugin.json</span>
                  ，连接器类插件会直接出现在「连接与策略」的可选列表中。
                </div>
              </div>
            </div>

            <Field label="插件 ID" hint="唯一标识，例如 connector.plex-bridge 或 notify.telegram">
              <input
                className="input-cw font-mono-tech"
                value={draft.id}
                onChange={(e) => setDraft({ ...draft, id: e.target.value })}
                placeholder="connector.plex-bridge"
              />
            </Field>
            <Field label="显示名称">
              <input
                className="input-cw"
                value={draft.name}
                onChange={(e) => setDraft({ ...draft, name: e.target.value })}
                placeholder="Plex HTTP Bridge"
              />
            </Field>
            <Field
              label="HTTP 服务端点 Base URL"
              hint="支持 http:// 或 https://，TimeNotch 会调用 /health /resolve /pull /push 或 /notify"
            >
              <input
                className="input-cw font-mono-tech"
                value={draft.endpointUrl}
                onChange={(e) => setDraft({ ...draft, endpointUrl: e.target.value })}
                placeholder="http://127.0.0.1:9095"
              />
            </Field>
            <div className="grid grid-cols-2 gap-3">
              <Field label="版本号">
                <input
                  className="input-cw font-mono-tech"
                  value={draft.version}
                  onChange={(e) => setDraft({ ...draft, version: e.target.value })}
                />
              </Field>
              <Field label="作者">
                <input
                  className="input-cw"
                  value={draft.author}
                  onChange={(e) => setDraft({ ...draft, author: e.target.value })}
                />
              </Field>
            </div>

            <div className="md:col-span-2">
              <Eyebrow>EXTENSION AXES · 选择扩展轴</Eyebrow>
              <div className="flex flex-wrap gap-2 mt-2.5">
                {HTTP_AXES.map((ax) => {
                  const on = draft.axes.includes(ax.value);
                  return (
                    <button
                      key={ax.value}
                      type="button"
                      className={`pill-outline ${on ? "pill-outline-active" : ""}`}
                      onClick={() =>
                        setDraft({
                          ...draft,
                          axes: on ? draft.axes.filter((x) => x !== ax.value) : [...draft.axes, ax.value]
                        })
                      }
                    >
                      {ax.label}
                    </button>
                  );
                })}
              </div>
            </div>

            <div className="md:col-span-2">
              <Field label="描述（可选）">
                <input
                  className="input-cw"
                  value={draft.description}
                  onChange={(e) => setDraft({ ...draft, description: e.target.value })}
                  placeholder="例如：将 TimeNotch 时间轴桥接同步至 Plex / Telegram Bot"
                />
              </Field>
            </div>

            <div className="md:col-span-2 flex gap-3 pt-2">
              <button type="button" onClick={registerHttpPlugin} disabled={busy} className="btn btn--primary btn-primary">
                <PlugZap className="w-4 h-4" /> 注册并持久化
              </button>
              <button type="button" onClick={() => setDraft(null)} className="btn btn--secondary btn-ghost">
                取消
              </button>
            </div>
          </section>
        )}

        {/* Seven Extension Axes — 4+3 Responsive Card Grid */}
        <section className="flex flex-col gap-3.5">
          <div className="flex flex-wrap items-end justify-between gap-2">
            <div>
              <Eyebrow>SEVEN EXTENSION AXES · 七大微内核扩展轴</Eyebrow>
              <h2 className="font-display text-[20px] mt-1" style={{ color: "var(--ink)" }}>
                微内核扩展轴总览
              </h2>
            </div>
            <span className="font-mono-tech text-[11.5px] tabular-nums" style={{ color: "var(--ink-3)" }}>
              7 AXES · {plugins?.manifests.length ?? 0} BUNDLES
            </span>
          </div>

          <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-12 gap-3.5">
            {AXES.map(([axis, label, desc], i) => {
              const spanClass = i < 4 ? "lg:col-span-3" : "lg:col-span-4";
              const count = getAxisCount(axis);
              return (
                <div
                  key={axis}
                  data-spotlight="true"
                  style={{ "--i": i } as React.CSSProperties}
                  className={`${spanClass} card cw-card card--interactive cw-card-interactive tn-stagger p-4 flex flex-col gap-2.5`}
                >
                  <div className="flex items-start justify-between gap-2">
                    <span
                      className="font-mono-tech text-[11px] font-semibold px-2 py-0.5 rounded-[6px]"
                      style={{
                        backgroundColor: "var(--accent-soft)",
                        color: "var(--accent-text)"
                      }}
                    >
                      {String(i + 1).padStart(2, "0")}
                    </span>
                    <CountUpNumber
                      value={count}
                      className="font-display text-[26px] leading-none"
                    />
                  </div>
                  <div>
                    <div className="text-[15px] font-semibold leading-snug" style={{ color: "var(--ink)" }}>
                      {label}
                    </div>
                    <div className="font-mono-tech text-[11px] mt-0.5" style={{ color: "var(--ink-3)" }}>
                      {formatEnumLabel(axis)}
                    </div>
                  </div>
                  <p className="text-[12px] leading-[1.55] mt-auto pt-1" style={{ color: "var(--ink-2)" }}>
                    {desc}
                  </p>
                </div>
              );
            })}
          </div>
        </section>

        {/* Loaded Plugin Bundles — Uniform 3-col Grid */}
        <section className="flex flex-col gap-3.5">
          <div className="flex flex-wrap items-end justify-between gap-2">
            <div>
              <Eyebrow>LOADED PLUGIN BUNDLES · 已加载插件包</Eyebrow>
              <h2 className="font-display text-[20px] mt-1 tabular-nums" style={{ color: "var(--ink)" }}>
                插件清单 ({plugins?.manifests.length ?? 0})
              </h2>
            </div>
          </div>

          <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4">
            {plugins?.manifests.map((m, idx) => (
              <div
                key={m.id}
                data-spotlight="true"
                style={{ "--i": idx } as React.CSSProperties}
                className="card cw-card card--interactive cw-card-interactive tn-stagger h-full flex flex-col gap-3"
              >
                <div className="flex items-center justify-between gap-2">
                  <span className="font-mono-tech text-[11px] truncate" style={{ color: "var(--ink-3)" }}>
                    {m.id}
                  </span>
                  <StatusBadge tone={m.runtimeMode === "HttpJsonRpc" ? "accent" : "muted"}>
                    {formatEnumLabel(m.runtimeMode)}
                  </StatusBadge>
                </div>

                <div className="font-display text-[17px] leading-[1.3]" style={{ color: "var(--ink)" }}>
                  {m.name}
                </div>

                <p className="text-[13px] leading-[1.55] flex-1" style={{ color: "var(--ink-2)" }}>
                  {m.description || "外部 HTTP/JSON 扩展插件"}
                </p>

                {m.endpointUrl && (
                  <div
                    className="font-mono-tech text-[11px] break-all px-2.5 py-1.5 rounded-[8px]"
                    style={{
                      backgroundColor: "var(--surface-2)",
                      border: "1px solid var(--line)",
                      color: "var(--accent-text)"
                    }}
                  >
                    → {m.endpointUrl}
                  </div>
                )}

                <div className="flex flex-wrap gap-1.5 pb-1">
                  {m.axes.map((a) => (
                    <span key={a} className="chip-accent font-mono-tech text-[11px]">
                      {formatEnumLabel(a)}
                    </span>
                  ))}
                </div>

                <div
                  className="cw-card-footer mt-auto justify-between font-mono-tech text-[11px] tabular-nums"
                  style={{ color: "var(--ink-3)" }}
                >
                  <span>
                    v{m.version} · {m.license}
                  </span>
                  {m.runtimeMode === "HttpJsonRpc" && (
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => unregisterHttpPlugin(m.id, m.name)}
                      className="btn btn--danger btn-danger-ghost py-1 px-2.5 text-[11px]"
                    >
                      <Trash2 className="w-3 h-3" /> 注销
                    </button>
                  )}
                </div>
              </div>
            ))}
          </div>

          {/* Collapsible External Plugin Protocol Console (Collapsed by default) */}
          <div className="cw-console mt-1">
            <button
              type="button"
              aria-expanded={protocolOpen}
              onClick={() => setProtocolOpen((v) => !v)}
              className="w-full flex items-center justify-between gap-3 text-left cursor-pointer"
            >
              <div className="flex flex-wrap items-center gap-2.5 min-w-0">
                <Terminal className="w-4 h-4 shrink-0" style={{ color: "var(--accent)" }} />
                <Eyebrow tone="light">EXTERNAL PLUGINS · 外部插件协议说明</Eyebrow>
                <span className="font-mono-tech text-[11px] text-slate-400 hidden sm:inline">
                  ITimeNotchPlugin (*.dll) · HTTP/JSON (*.plugin.json) · PostgreSQL SPI
                </span>
              </div>
              <span className="inline-flex items-center gap-1.5 font-mono-tech text-[11px] text-slate-300 shrink-0">
                <span>{protocolOpen ? "收起" : "展开说明"}</span>
                <ChevronDown
                  className="w-4 h-4 transition-transform duration-200"
                  style={{ transform: protocolOpen ? "rotate(180deg)" : "rotate(0deg)" }}
                />
              </span>
            </button>

            <div className="tn-accordion" data-open={protocolOpen ? "true" : "false"}>
              <div className="tn-accordion-inner">
                <div className="pt-3.5 mt-3.5 border-t border-white/10">
                  <p className="text-[13.5px] text-slate-300 leading-relaxed">
                    除点击上方按钮在线注册外，也可将实现了{" "}
                    <span className="font-mono-tech text-amber-300">ITimeNotchPlugin</span> 的{" "}
                    <span className="font-mono-tech text-white">*.dll</span> 或描述 HTTP 端点的{" "}
                    <span className="font-mono-tech text-white">*.plugin.json</span> 放入{" "}
                    <span className="font-mono-tech text-emerald-300">data/plugins/</span> 重启后自动加载。HTTP 插件需实现{" "}
                    <span className="font-mono-tech text-white">/health</span>、
                    <span className="font-mono-tech text-white">/resolve</span>、
                    <span className="font-mono-tech text-white">/pull</span>、
                    <span className="font-mono-tech text-white">/push</span>（连接器）或{" "}
                    <span className="font-mono-tech text-white">/notify</span>（通知）接口。数据库后端支持通过环境变量{" "}
                    <span className="font-mono-tech text-amber-300">TIMENOTCH_DATASTORE=postgres</span> +{" "}
                    <span className="font-mono-tech text-amber-300">TIMENOTCH_POSTGRES_CONNECTION</span> 切换至内置 PostgreSQL 插件。
                  </p>
                </div>
              </div>
            </div>
          </div>
        </section>

        {/* Collapsible Open Source Notices (Collapsed by default, auto-expands on #notices) */}
        {notices && (
          <section id="notices" className="card cw-card scroll-mt-[88px]">
            <button
              type="button"
              aria-expanded={noticesOpen}
              onClick={() => setNoticesOpen((v) => !v)}
              className="w-full flex items-center justify-between gap-4 text-left cursor-pointer"
            >
              <div className="min-w-0">
                <div className="flex flex-wrap items-center gap-2">
                  <Scale className="w-3.5 h-3.5 shrink-0" style={{ color: "var(--accent-text)" }} />
                  <Eyebrow>OPEN SOURCE NOTICES</Eyebrow>
                  <span
                    className="font-mono-tech text-[10.5px] px-2 py-0.5 rounded-[6px] tabular-nums"
                    style={{
                      backgroundColor: "var(--surface-2)",
                      border: "1px solid var(--line)",
                      color: "var(--ink-2)"
                    }}
                  >
                    AGPL-3.0 · {notices.upstreamProjects.length} 项上游依赖
                  </span>
                </div>
                <h2 className="font-display text-[20px] mt-1" style={{ color: "var(--ink)" }}>
                  关于与开源声明
                </h2>
              </div>
              <span
                className="inline-flex items-center gap-1.5 font-mono-tech text-[11.5px] shrink-0"
                style={{ color: "var(--ink-2)" }}
              >
                <span>{noticesOpen ? "收起" : "展开声明"}</span>
                <ChevronDown
                  className="w-4 h-4 transition-transform duration-200"
                  style={{
                    color: "var(--ink-3)",
                    transform: noticesOpen ? "rotate(180deg)" : "rotate(0deg)"
                  }}
                />
              </span>
            </button>

            <div className="tn-accordion" data-open={noticesOpen ? "true" : "false"}>
              <div className="tn-accordion-inner">
                <div className="pt-4 mt-4" style={{ borderTop: "1px solid var(--line)" }}>
                  <p className="text-[14px] max-w-[900px]" style={{ color: "var(--ink)" }}>
                    {notices.project} 以 <strong>{notices.license}</strong> 协议开源发布。通过网络向用户提供服务时，须同步提供对应的完整源代码。
                  </p>
                  <p className="text-[13px] mt-2 max-w-[900px] leading-relaxed" style={{ color: "var(--ink-2)" }}>
                    {notices.gplSection13Notice}
                  </p>

                  {/* Semantic Upstream Projects Table */}
                  <div
                    className="hidden md:grid md:grid-cols-[minmax(0,1.2fr)_minmax(0,2fr)_180px] gap-3 mt-5 pb-2 font-mono-tech text-[10.5px] uppercase tracking-wider"
                    style={{ color: "var(--ink-3)", borderBottom: "1px solid var(--line-strong)" }}
                  >
                    <span>上游项目</span>
                    <span>用途说明</span>
                    <span className="md:text-right">许可证</span>
                  </div>
                  <div className="tn-divide-y mt-2 md:mt-0">
                    {notices.upstreamProjects.map((p) => (
                      <div
                        key={p.name}
                        className="grid md:grid-cols-[minmax(0,1.2fr)_minmax(0,2fr)_180px] gap-2.5 md:gap-3 py-3.5 items-center"
                      >
                        <div>
                          {p.url ? (
                            <a
                              href={p.url}
                              target="_blank"
                              rel="noreferrer"
                              className="text-[14px] font-medium hover:underline"
                              style={{ color: "var(--accent-text)" }}
                            >
                              {p.name}
                            </a>
                          ) : (
                            <span className="text-[14px] font-medium" style={{ color: "var(--ink)" }}>
                              {p.name}
                            </span>
                          )}
                        </div>
                        <div className="text-[13px] leading-relaxed" style={{ color: "var(--ink-2)" }}>
                          {p.role}
                        </div>
                        <div className="md:text-right">
                          <span
                            className="inline-block font-mono-tech text-[11px] px-2 py-0.5 rounded-[6px]"
                            style={{
                              backgroundColor: "var(--surface-2)",
                              border: "1px solid var(--line)",
                              color: "var(--ink-2)"
                            }}
                          >
                            {p.license}
                          </span>
                        </div>
                      </div>
                    ))}
                  </div>
                  <p className="text-[12.5px] mt-4" style={{ color: "var(--ink-3)" }}>
                    完整版权行与依赖许可清单见仓库根目录下的{" "}
                    <span className="font-mono-tech">THIRD_PARTY_NOTICES.md</span> 与{" "}
                    <span className="font-mono-tech">LICENSE</span>。
                  </p>
                </div>
              </div>
            </div>
          </section>
        )}
      </div>
    </div>
  );
}
