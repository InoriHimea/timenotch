"use client";

import React, { useCallback, useEffect, useState } from "react";
import { Plus, PlugZap, Trash2 } from "lucide-react";
import { apiFetch } from "@/lib/api";
import { Eyebrow, Field, Notice, PageHeader } from "@/components/ui";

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
  { value: "SegmentConnector", label: "SegmentConnector · 播放器连接器（/health /resolve /pull /push）" },
  { value: "NotificationChannel", label: "NotificationChannel · 事件通知通道（/notify）" }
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
  const [plugins, setPlugins] = useState<PluginsResponse | null>(null);
  const [notices, setNotices] = useState<NoticesResponse | null>(null);
  const [draft, setDraft] = useState<HttpPluginDraft | null>(null);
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
      setDraft(null);
      setMsg({
        tone: "ok",
        text: `外部 HTTP/JSON 插件「${draft.name.trim()}」已注册并持久化写入 data/plugins/，重启后自动保留。`
      });
      await load();
    } catch (e) {
      setMsg({ tone: "error", text: e instanceof Error ? e.message : "注册外部插件失败" });
    } finally {
      setBusy(false);
    }
  }

  async function unregisterHttpPlugin(id: string, name: string) {
    if (!window.confirm(`确定注销外部 HTTP/JSON 插件「${name}」(${id}) 吗？\n对应的 .plugin.json 清单文件也会一并移除。`)) {
      return;
    }
    setBusy(true);
    try {
      await apiFetch(`/plugins/http-register/${encodeURIComponent(id)}`, { method: "DELETE" });
      setMsg({ tone: "ok", text: `已注销外部插件「${name}」。` });
      await load();
    } catch (e) {
      setMsg({ tone: "error", text: e instanceof Error ? e.message : "注销失败" });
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
          <button type="button" onClick={() => setDraft(emptyDraft())} className="btn-primary">
            <Plus className="w-4 h-4" /> 注册 HTTP/JSON 外部插件
          </button>
        }
      />

      <div className="max-w-[1380px] mx-auto px-5 sm:px-6 flex flex-col gap-10">
        {msg && <Notice tone={msg.tone}>{msg.text}</Notice>}

        {/* Interactive HTTP/JSON External Plugin Registration Form (F-009) */}
        {draft && (
          <section className="cw-card grid md:grid-cols-2 gap-4" style={{ borderColor: "var(--tn-accent)" }}>
            <div className="md:col-span-2 flex items-center justify-between gap-3">
              <div>
                <Eyebrow tone="accent">HTTP/JSON PLUGIN REGISTRY · 跨语言外部插件注册</Eyebrow>
                <div className="text-[13px] mt-1" style={{ color: "var(--tn-text-secondary)" }}>
                  注册后立即生效并写入 <span className="font-mono-tech">data/plugins/&lt;id&gt;.plugin.json</span>，连接器类插件会直接出现在「连接与策略」的可选列表中。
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
            <Field label="HTTP 服务端点 Base URL" hint="支持 http:// 或 https://，TimeNotch 会调用 /health /resolve /pull /push 或 /notify">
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
              <button type="button" onClick={registerHttpPlugin} disabled={busy} className="btn-primary">
                <PlugZap className="w-4 h-4" /> 注册并持久化
              </button>
              <button type="button" onClick={() => setDraft(null)} className="btn-ghost">
                取消
              </button>
            </div>
          </section>
        )}

        {/* Seven Extension Axes */}
        <section className="cw-card">
          <Eyebrow tone="accent">SEVEN EXTENSION AXES · 七大微内核扩展轴</Eyebrow>
          <div className="divide-y mt-4" style={{ borderColor: "var(--tn-border)" }}>
            {AXES.map(([axis, label, desc], i) => (
              <div
                key={axis}
                className="grid grid-cols-[36px_1fr_auto] md:grid-cols-[48px_190px_1fr_72px] gap-4 py-3.5 items-center"
                style={{ borderColor: "var(--tn-border)" }}
              >
                <span className="font-mono-tech text-[12px]" style={{ color: "var(--tn-accent)" }}>
                  {String(i + 1).padStart(2, "0")}
                </span>
                <div>
                  <div className="text-[15px] font-medium" style={{ color: "var(--tn-text)" }}>
                    {label}
                  </div>
                  <div className="font-mono-tech text-[10.5px] uppercase" style={{ color: "var(--tn-text-muted)" }}>
                    {axis}
                  </div>
                </div>
                <div className="hidden md:block text-[13.5px]" style={{ color: "var(--tn-text-secondary)" }}>
                  {desc}
                </div>
                <span className="font-mono-tech text-[14px] text-right font-semibold" style={{ color: "var(--tn-text)" }}>
                  {getAxisCount(axis)}
                </span>
              </div>
            ))}
          </div>
        </section>

        {/* Loaded Plugin Bundles */}
        <section>
          <Eyebrow tone="accent">LOADED PLUGIN BUNDLES · {plugins?.manifests.length ?? 0}</Eyebrow>
          <div className="grid md:grid-cols-2 xl:grid-cols-3 gap-4 mt-4">
            {plugins?.manifests.map((m) => (
              <div key={m.id} className="cw-card cw-card-interactive flex flex-col gap-3">
                <div className="flex items-center justify-between gap-2">
                  <span className="font-mono-tech text-[11px] uppercase truncate" style={{ color: "var(--tn-text-muted)" }}>
                    {m.id}
                  </span>
                  <span
                    className="font-mono-tech text-[10.5px] uppercase px-2 py-0.5 rounded shrink-0"
                    style={{ backgroundColor: "var(--tn-accent-soft)", color: "var(--tn-accent)" }}
                  >
                    {m.runtimeMode}
                  </span>
                </div>
                <div className="font-display text-[18px] leading-[1.25]" style={{ color: "var(--tn-text)" }}>
                  {m.name}
                </div>
                <p className="text-[13px]" style={{ color: "var(--tn-text-secondary)" }}>
                  {m.description || "外部 HTTP/JSON 扩展插件"}
                </p>
                {m.endpointUrl && (
                  <div className="font-mono-tech text-[11px] break-all" style={{ color: "var(--tn-accent)" }}>
                    → {m.endpointUrl}
                  </div>
                )}
                <div className="flex flex-wrap gap-1.5 pb-1">
                  {m.axes.map((a) => (
                    <span key={a} className="chip-accent font-mono-tech text-[10px] uppercase">
                      {a}
                    </span>
                  ))}
                </div>
                <div className="cw-card-footer justify-between font-mono-tech text-[11px]" style={{ color: "var(--tn-text-muted)" }}>
                  <span>v{m.version} · {m.license}</span>
                  {m.runtimeMode === "HttpJsonRpc" && (
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => unregisterHttpPlugin(m.id, m.name)}
                      className="btn-danger-ghost py-1 px-2.5 text-[11px]"
                    >
                      <Trash2 className="w-3 h-3" /> 注销
                    </button>
                  )}
                </div>
              </div>
            ))}
          </div>

          <div className="cw-console mt-5">
            <Eyebrow tone="light">EXTERNAL PLUGINS · 外部插件协议说明</Eyebrow>
            <p className="text-[13.5px] text-slate-300 mt-2.5">
              除点击上方按钮在线注册外，也可将实现了 <span className="font-mono-tech text-white">ITimeNotchPlugin</span> 的{" "}
              <span className="font-mono-tech text-white">*.dll</span> 或描述 HTTP 端点的{" "}
              <span className="font-mono-tech text-white">*.plugin.json</span> 放入{" "}
              <span className="font-mono-tech text-white">data/plugins/</span> 重启后自动加载。HTTP 插件需实现{" "}
              <span className="font-mono-tech">/health</span>、<span className="font-mono-tech">/resolve</span>、
              <span className="font-mono-tech">/pull</span>、<span className="font-mono-tech">/push</span>（连接器）或{" "}
              <span className="font-mono-tech">/notify</span>（通知）接口。数据库后端支持通过环境变量{" "}
              <span className="font-mono-tech text-white">TIMENOTCH_DATASTORE=postgres</span> +{" "}
              <span className="font-mono-tech text-white">TIMENOTCH_POSTGRES_CONNECTION</span> 切换至内置 PostgreSQL 插件。
            </p>
          </div>
        </section>

        {/* Open Source Notices */}
        {notices && (
          <section id="notices" className="cw-card">
            <Eyebrow tone="accent">OPEN SOURCE NOTICES</Eyebrow>
            <h2 className="font-display text-[26px] mt-2" style={{ color: "var(--tn-text)" }}>
              关于与开源声明
            </h2>
            <p className="text-[14.5px] mt-3 max-w-[900px]" style={{ color: "var(--tn-text)" }}>
              {notices.project} 以 <strong>{notices.license}</strong> 协议开源发布。通过网络向用户提供服务时，须同步提供对应的完整源代码。
            </p>
            <p className="text-[13.5px] mt-2 max-w-[900px]" style={{ color: "var(--tn-text-secondary)" }}>
              {notices.gplSection13Notice}
            </p>
            <div className="divide-y mt-6" style={{ borderColor: "var(--tn-border)" }}>
              {notices.upstreamProjects.map((p) => (
                <div
                  key={p.name}
                  className="grid md:grid-cols-[minmax(0,1.2fr)_minmax(0,2fr)_180px] gap-3 py-4 items-center"
                  style={{ borderColor: "var(--tn-border)" }}
                >
                  <div>
                    {p.url ? (
                      <a
                        href={p.url}
                        target="_blank"
                        rel="noreferrer"
                        className="text-[15px] font-medium hover:underline"
                        style={{ color: "var(--tn-accent)" }}
                      >
                        {p.name}
                      </a>
                    ) : (
                      <span className="text-[15px] font-medium" style={{ color: "var(--tn-text)" }}>
                        {p.name}
                      </span>
                    )}
                  </div>
                  <div className="text-[13.5px]" style={{ color: "var(--tn-text-secondary)" }}>
                    {p.role}
                  </div>
                  <div className="font-mono-tech text-[11.5px] md:text-right" style={{ color: "var(--tn-text-muted)" }}>
                    {p.license}
                  </div>
                </div>
              ))}
            </div>
            <p className="text-[12.5px] mt-4" style={{ color: "var(--tn-text-muted)" }}>
              完整版权行与依赖许可清单见仓库根目录下的 THIRD_PARTY_NOTICES.md 与 LICENSE。
            </p>
          </section>
        )}
      </div>
    </div>
  );
}
