"use client";

import React, { useCallback, useEffect, useState } from "react";
import {
  Bell,
  Download,
  HardDrive,
  History,
  Link2,
  Pencil,
  PlugZap,
  Plus,
  Radio,
  RefreshCw,
  Send,
  SlidersHorizontal,
  Trash2
} from "lucide-react";
import {
  apiFetch,
  BackgroundJobSnapshot,
  NotificationChannelDto,
  notifyJobStarted,
  SCAN_COMPLETED_EVENT,
  SegmentKind,
  WebhookQueueResponse
} from "@/lib/api";
import { EmptyState, Eyebrow, Field, Notice, PageHeader, ProviderBadge, Toggle } from "@/components/ui";
import { ProjectionJournalDrawer } from "@/components/ProjectionJournalDrawer";
import { PullSeedsConnectorTarget, PullSeedsModal } from "@/components/PullSeedsModal";
import { NotificationsAndWebhooksSection } from "@/components/NotificationsAndWebhooksSection";

type StorageKind = "Local" | "Nfs" | "Smb" | "ExternalPlugin";
type FirstEpisodeIntroMode = "Normal" | "SuppressSkip" | "MarkerOnly";
type SiloCreditsDeliveryMode = "NativeCredits" | "RemapToRecapPureSkip" | "Disabled";

interface PathMapping {
  targetKey: string;
  hubPrefix: string;
  targetPrefix: string;
}

interface Mount {
  mountId?: string;
  name: string;
  kind: StorageKind;
  sourceUriOrUnc?: string;
  localMountPath: string;
  encryptedCredentials?: string;
  plainCredentials?: string;
  clearCredentials?: boolean;
  readOnly: boolean;
  enabled: boolean;
  pathMappings: PathMapping[];
}

interface Policy {
  enabledKinds: SegmentKind[];
  startOffsetSeconds: number;
  endOffsetSeconds: number;
  perKindStartOffset?: Partial<Record<SegmentKind, number>>;
  perKindEndOffset?: Partial<Record<SegmentKind, number>>;
  minDurationSeconds: number;
  outroTailBufferSeconds: number;
  firstEpisodeIntroMode: FirstEpisodeIntroMode;
  siloCreditsMode: SiloCreditsDeliveryMode;
  edlActionCode: number;
}

interface Connector {
  connectorId?: string;
  pluginId: string;
  name: string;
  baseUrl?: string;
  encryptedAuthSecret?: string;
  plainAuthSecret?: string;
  clearAuthSecret?: boolean;
  profileId?: string;
  enabled: boolean;
  autoProjectOnChange: boolean;
  policy: Policy;
}

interface PluginConnectorOption {
  pluginId: string;
  displayName: string;
}

const BUILTIN_CONNECTOR_HINTS: Record<string, string> = {
  "connector.jellyfin": "PUT /MediaSegmentsApi · API Key",
  "connector.silo": "PUT /api/v2/markers/files · Bearer + X-Profile-Id",
  "connector.tofa": "/api/v1/media/…/quickview/segments · Bearer",
  "connector.edl": "Kodi / Infuse / MPV · 仅管理自己写出的文件"
};

const FALLBACK_CONNECTOR_TYPES: PluginConnectorOption[] = [
  { pluginId: "connector.jellyfin", displayName: "Jellyfin" },
  { pluginId: "connector.silo", displayName: "Silo" },
  { pluginId: "connector.tofa", displayName: "Tofa" },
  { pluginId: "connector.edl", displayName: ".edl 侧车" }
];

const ALL_KINDS: SegmentKind[] = ["Intro", "Credits", "Recap", "Preview", "Commercial"];

const defaultPolicy = (pluginId: string): Policy => ({
  enabledKinds: ["Intro", "Credits", "Recap", "Preview"],
  startOffsetSeconds: 0,
  endOffsetSeconds: 0,
  perKindStartOffset: {},
  perKindEndOffset: {},
  minDurationSeconds: 3,
  outroTailBufferSeconds: 5,
  firstEpisodeIntroMode: "Normal",
  siloCreditsMode: pluginId === "connector.silo" ? "RemapToRecapPureSkip" : "NativeCredits",
  edlActionCode: 2
});

function cleanOffsetMap(map?: Partial<Record<SegmentKind, number>>): Partial<Record<SegmentKind, number>> {
  const out: Partial<Record<SegmentKind, number>> = {};
  if (!map) return out;
  for (const k of ALL_KINDS) {
    const val = map[k];
    if (typeof val === "number" && Number.isFinite(val) && Math.abs(val) > 1e-6) {
      out[k] = val;
    }
  }
  return out;
}

const emptyMount = (): Mount => ({
  name: "",
  kind: "Local",
  localMountPath: "",
  readOnly: true,
  enabled: true,
  pathMappings: []
});

export default function ConnectionsPage() {
  const [activeTab, setActiveTab] = useState<"all" | "storage" | "connectors" | "notifications" | "webhooks">("all");
  const [mounts, setMounts] = useState<Mount[]>([]);
  const [connectors, setConnectors] = useState<Connector[]>([]);
  const [notifications, setNotifications] = useState<NotificationChannelDto[]>([]);
  const [webhookQueue, setWebhookQueue] = useState<WebhookQueueResponse | null>(null);
  const [connectorTypes, setConnectorTypes] = useState<PluginConnectorOption[]>(FALLBACK_CONNECTOR_TYPES);
  const [mountDraft, setMountDraft] = useState<Mount | null>(null);
  const [connDraft, setConnDraft] = useState<Connector | null>(null);
  const [pullTarget, setPullTarget] = useState<PullSeedsConnectorTarget | null>(null);
  const [journalOpen, setJournalOpen] = useState(false);
  const [journalConnectorId, setJournalConnectorId] = useState("");
  const [busy, setBusy] = useState(false);
  const [msg, setMsg] = useState<{ tone: "ok" | "error" | "info"; text: string } | null>(null);

  const load = useCallback(async () => {
    try {
      const [m, c, p, n, wq] = await Promise.all([
        apiFetch<Mount[]>("/mounts"),
        apiFetch<Connector[]>("/connectors"),
        apiFetch<{ connectors?: PluginConnectorOption[] }>("/plugins").catch(() => ({ connectors: undefined })),
        apiFetch<NotificationChannelDto[]>("/notifications").catch(() => []),
        apiFetch<WebhookQueueResponse>("/webhooks/queue").catch(() => null)
      ]);
      setMounts(m);
      setConnectors(c);
      setNotifications(n);
      setWebhookQueue(wq);
      if (p.connectors && p.connectors.length > 0) {
        setConnectorTypes(p.connectors);
      }
    } catch (e) {
      setMsg({ tone: "error", text: e instanceof Error ? e.message : "加载失败" });
    }
  }, []);

  useEffect(() => {
    void load();
    const onDone = () => {
      void load();
    };
    window.addEventListener(SCAN_COMPLETED_EVENT, onDone);
    return () => window.removeEventListener(SCAN_COMPLETED_EVENT, onDone);
  }, [load]);

  async function saveMount() {
    if (!mountDraft) return;
    if (!mountDraft.name.trim() || !mountDraft.localMountPath.trim()) {
      setMsg({ tone: "error", text: "请填写挂载名称与容器内挂载路径。" });
      return;
    }
    setBusy(true);
    try {
      await apiFetch("/mounts", { method: "POST", body: JSON.stringify(mountDraft) });
      setMountDraft(null);
      setMsg({ tone: "ok", text: "存储挂载已保存，凭据已通过 AES-GCM 加密存储。" });
      await load();
    } catch (e) {
      setMsg({ tone: "error", text: e instanceof Error ? e.message : "保存失败" });
    } finally {
      setBusy(false);
    }
  }

  async function saveConnector() {
    if (!connDraft) return;
    if (!connDraft.name.trim()) {
      setMsg({ tone: "error", text: "请填写连接器名称。" });
      return;
    }
    setBusy(true);
    try {
      const payload: Connector = {
        ...connDraft,
        policy: {
          ...connDraft.policy,
          perKindStartOffset: cleanOffsetMap(connDraft.policy.perKindStartOffset),
          perKindEndOffset: cleanOffsetMap(connDraft.policy.perKindEndOffset)
        }
      };
      await apiFetch("/connectors", { method: "POST", body: JSON.stringify(payload) });
      setConnDraft(null);
      setMsg({ tone: "ok", text: "连接器与差异化下发策略已保存。" });
      await load();
    } catch (e) {
      setMsg({ tone: "error", text: e instanceof Error ? e.message : "保存失败" });
    } finally {
      setBusy(false);
    }
  }

  async function testConnector(id: string) {
    setBusy(true);
    try {
      const r = await apiFetch<{ connected: boolean; serverName: string; version: string; message: string }>(
        `/connectors/${id}/test`,
        { method: "POST" }
      );
      setMsg({ tone: r.connected ? "ok" : "error", text: `${r.serverName} ${r.version}：${r.message}` });
    } catch (e) {
      setMsg({ tone: "error", text: e instanceof Error ? e.message : "连接测试失败" });
    } finally {
      setBusy(false);
    }
  }

  async function projectAll() {
    setBusy(true);
    setMsg({ tone: "info", text: "正在将强制全量多端重新下发任务提交至后台队列…" });
    try {
      const job = await apiFetch<BackgroundJobSnapshot>("/jobs/project-all", {
        method: "POST"
      });
      notifyJobStarted(job);
      setMsg({ tone: "ok", text: `全量下发任务已入队（#${job.jobId}），可在顶部实时进度条查看投射进展。` });
    } catch (e) {
      setMsg({ tone: "error", text: e instanceof Error ? e.message : "下发失败" });
    } finally {
      setBusy(false);
    }
  }

  async function remove(path: string, label: string) {
    if (!window.confirm(`确定删除「${label}」吗？此操作不可撤销。`)) {
      return;
    }
    setBusy(true);
    try {
      await apiFetch(path, { method: "DELETE" });
      setMsg({ tone: "ok", text: `已删除「${label}」。` });
      await load();
    } catch (e) {
      setMsg({ tone: "error", text: e instanceof Error ? e.message : "删除失败" });
    } finally {
      setBusy(false);
    }
  }

  return (
    <div>
      <PageHeader
        eyebrow="CONNECTIONS · 存储挂载与播放器策略"
        title="连接与策略"
        lead="对标 CrossWatch 的连接器管理方式：上方配置媒体输入挂载与跨容器路径映射，下方为 Jellyfin、Silo、Tofa 与 .edl 独立配置偏移量、片尾护栏与映射策略。"
        actions={
          <>
            <button
              type="button"
              onClick={() => {
                setJournalConnectorId("");
                setJournalOpen(true);
              }}
              className="btn-ghost"
            >
              <History className="w-3.5 h-3.5" /> 投射流水
            </button>
            <button type="button" onClick={projectAll} disabled={busy} className="btn-primary">
              {busy ? <RefreshCw className="w-3.5 h-3.5 animate-spin" /> : <Send className="w-3.5 h-3.5" />}
              强制全量重新下发
            </button>
          </>
        }
      />

      <div className="max-w-[1380px] mx-auto px-5 sm:px-6 flex flex-col gap-8">
        {msg && <Notice tone={msg.tone}>{msg.text}</Notice>}

        {/* CrossWatch-style Segmented View Tabs */}
        <div className="flex flex-wrap items-center justify-between gap-4">
          <div className="cw-segmented flex-wrap">
            <button
              type="button"
              onClick={() => setActiveTab("all")}
              className={`cw-seg-item ${activeTab === "all" ? "cw-seg-item-active" : ""}`}
              style={activeTab === "all" ? { color: "var(--tn-accent)" } : undefined}
            >
              全部视图 ({mounts.length + connectors.length + notifications.length})
            </button>
            <button
              type="button"
              onClick={() => setActiveTab("storage")}
              className={`cw-seg-item ${activeTab === "storage" ? "cw-seg-item-active" : ""}`}
              style={activeTab === "storage" ? { color: "var(--tn-accent)" } : undefined}
            >
              <HardDrive className="w-3.5 h-3.5" /> 存储挂载 ({mounts.length})
            </button>
            <button
              type="button"
              onClick={() => setActiveTab("connectors")}
              className={`cw-seg-item ${activeTab === "connectors" ? "cw-seg-item-active" : ""}`}
              style={activeTab === "connectors" ? { color: "var(--tn-accent)" } : undefined}
            >
              <Link2 className="w-3.5 h-3.5" /> 播放器连接器 ({connectors.length})
            </button>
            <button
              type="button"
              onClick={() => setActiveTab("notifications")}
              className={`cw-seg-item ${activeTab === "notifications" ? "cw-seg-item-active" : ""}`}
              style={activeTab === "notifications" ? { color: "var(--tn-accent)" } : undefined}
            >
              <Bell className="w-3.5 h-3.5" /> 通知通道 ({notifications.length})
            </button>
            <button
              type="button"
              onClick={() => setActiveTab("webhooks")}
              className={`cw-seg-item ${activeTab === "webhooks" ? "cw-seg-item-active" : ""}`}
              style={activeTab === "webhooks" ? { color: "var(--tn-accent)" } : undefined}
            >
              <Radio className="w-3.5 h-3.5" /> Webhook 触发 ({webhookQueue?.pendingCount ?? 0})
            </button>
          </div>
        </div>

        {/* Storage Mounts */}
        {(activeTab === "all" || activeTab === "storage") && (
          <section className="flex flex-col gap-5">
            <div className="flex items-end justify-between gap-4">
              <div>
                <Eyebrow tone="accent">STORAGE BACKENDS · LOCAL / NFS / SMB / PLUGIN</Eyebrow>
                <h2 className="font-display text-[22px] mt-1" style={{ color: "var(--tn-text)" }}>
                  存储挂载
                </h2>
              </div>
              <button type="button" onClick={() => setMountDraft(emptyMount())} className="btn-ghost">
                <Plus className="w-4 h-4" /> 添加挂载
              </button>
            </div>

            {mounts.length === 0 && !mountDraft && (
              <EmptyState
                title="还没有存储挂载"
                body="添加一个媒体目录（如 /media/anime）。若容器内尚未挂载 NFS / SMB 共享，可填写共享地址由 TimeNotch 自动挂载。"
              />
            )}

            <div className="grid md:grid-cols-2 xl:grid-cols-3 gap-4">
              {mounts.map((m) => (
                <div key={m.mountId} className="cw-card cw-card-interactive flex flex-col gap-3">
                  <div className="flex items-center justify-between">
                    <span className="font-mono-tech text-[11px] uppercase" style={{ color: "var(--tn-text-muted)" }}>
                      {m.kind} · {m.readOnly ? "READ-ONLY" : "READ-WRITE"}
                    </span>
                    <span
                      className="inline-flex items-center gap-1.5 font-mono-tech text-[10.5px]"
                      style={{ color: m.enabled ? "var(--tn-ok-text)" : "var(--tn-text-muted)" }}
                    >
                      <span
                        className="w-2 h-2 rounded-full"
                        style={{ backgroundColor: m.enabled ? "#10b981" : "#64748b" }}
                      />
                      {m.enabled ? "ACTIVE" : "PAUSED"}
                    </span>
                  </div>
                  <div className="font-display text-[19px]" style={{ color: "var(--tn-text)" }}>
                    {m.name}
                  </div>
                  <div className="font-mono-tech text-[12px] break-all" style={{ color: "var(--tn-text-secondary)" }}>
                    {m.localMountPath}
                  </div>
                  {m.sourceUriOrUnc && (
                    <div className="font-mono-tech text-[11px] break-all" style={{ color: "var(--tn-text-muted)" }}>
                      ← {m.sourceUriOrUnc}
                    </div>
                  )}
                  {m.pathMappings.length > 0 && (
                    <div className="pt-2.5 flex flex-col gap-1" style={{ borderTop: "1px solid var(--tn-border)" }}>
                      {m.pathMappings.map((pm, i) => (
                        <div key={i} className="font-mono-tech text-[11px] break-all" style={{ color: "var(--tn-text-muted)" }}>
                          [{pm.targetKey}] {pm.hubPrefix} → {pm.targetPrefix}
                        </div>
                      ))}
                    </div>
                  )}
                  <div className="cw-card-footer">
                    <button
                      type="button"
                      onClick={() => setMountDraft({ ...m, plainCredentials: "", clearCredentials: false })}
                      className="btn-secondary-link"
                    >
                      <Pencil className="w-3.5 h-3.5" /> 编辑
                    </button>
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => remove(`/mounts/${m.mountId}`, m.name)}
                      className="btn-danger-ghost ml-auto"
                    >
                      <Trash2 className="w-3.5 h-3.5" /> 删除
                    </button>
                  </div>
                </div>
              ))}
            </div>

            {mountDraft && (
              <div className="cw-card grid md:grid-cols-2 gap-4" style={{ borderColor: "var(--tn-accent)" }}>
                <Field label="名称">
                  <input
                    className="input-cw"
                    value={mountDraft.name}
                    onChange={(e) => setMountDraft({ ...mountDraft, name: e.target.value })}
                    placeholder="例如：群晖番剧库"
                  />
                </Field>
                <Field label="存储类型">
                  <select
                    className="input-cw"
                    value={mountDraft.kind}
                    onChange={(e) => setMountDraft({ ...mountDraft, kind: e.target.value as StorageKind })}
                  >
                    <option value="Local">Local 本地 / 宿主已挂载</option>
                    <option value="Nfs">NFS</option>
                    <option value="Smb">SMB / CIFS</option>
                    <option value="ExternalPlugin">ExternalPlugin 外部存储插件</option>
                  </select>
                </Field>
                <Field label="容器内挂载路径" hint="TimeNotch 实际读取文件的路径">
                  <input
                    className="input-cw font-mono-tech"
                    value={mountDraft.localMountPath}
                    onChange={(e) => setMountDraft({ ...mountDraft, localMountPath: e.target.value })}
                    placeholder="/media/anime"
                  />
                </Field>
                {mountDraft.kind !== "Local" && (
                  <Field
                    label="共享地址"
                    hint={mountDraft.kind === "Nfs" ? "例如 192.168.1.10:/volume1/Download/Anime" : "例如 //192.168.1.10/Anime"}
                  >
                    <input
                      className="input-cw font-mono-tech"
                      value={mountDraft.sourceUriOrUnc ?? ""}
                      onChange={(e) => setMountDraft({ ...mountDraft, sourceUriOrUnc: e.target.value })}
                    />
                  </Field>
                )}
                {mountDraft.kind === "Smb" && (
                  <Field
                    label="SMB 凭据"
                    hint={
                      mountDraft.encryptedCredentials
                        ? "已加密保存；留空保持不变，或输入新值覆盖"
                        : "格式：username=xxx,password=yyy（AES-GCM 加密存储）"
                    }
                  >
                    <input
                      type="password"
                      className="input-cw font-mono-tech"
                      placeholder={mountDraft.encryptedCredentials ? "已加密保存（留空保持不变）" : "username=...,password=..."}
                      value={mountDraft.plainCredentials ?? ""}
                      onChange={(e) => setMountDraft({ ...mountDraft, plainCredentials: e.target.value, clearCredentials: false })}
                    />
                  </Field>
                )}
                <div className="flex flex-col gap-3 justify-center">
                  <Toggle
                    checked={mountDraft.readOnly}
                    onChange={(v) => setMountDraft({ ...mountDraft, readOnly: v })}
                    label="只读挂载（禁止写入 .edl）"
                  />
                  <Toggle
                    checked={mountDraft.enabled}
                    onChange={(v) => setMountDraft({ ...mountDraft, enabled: v })}
                    label="启用"
                  />
                  {mountDraft.encryptedCredentials && (
                    <Toggle
                      checked={Boolean(mountDraft.clearCredentials)}
                      onChange={(v) => setMountDraft({ ...mountDraft, clearCredentials: v, plainCredentials: "" })}
                      label="清除已保存凭据"
                    />
                  )}
                </div>

                <div className="md:col-span-2 pt-3" style={{ borderTop: "1px solid var(--tn-border)" }}>
                  <Eyebrow>PATH REMAPPING · 跨容器路径映射</Eyebrow>
                  <p className="text-[12.5px] mt-1" style={{ color: "var(--tn-text-muted)" }}>
                    播放器看到的路径与 TimeNotch 不同时填写前缀映射。目标键可填连接器 ID，或用 * 匹配全部。
                  </p>
                  {mountDraft.pathMappings.map((pm, i) => (
                    <div key={i} className="grid grid-cols-[110px_1fr_1fr_auto] gap-2.5 mt-2.5">
                      <input
                        className="input-cw font-mono-tech"
                        value={pm.targetKey}
                        onChange={(e) => {
                          const next = [...mountDraft.pathMappings];
                          next[i] = { ...pm, targetKey: e.target.value };
                          setMountDraft({ ...mountDraft, pathMappings: next });
                        }}
                      />
                      <input
                        className="input-cw font-mono-tech"
                        placeholder="Hub 前缀"
                        value={pm.hubPrefix}
                        onChange={(e) => {
                          const next = [...mountDraft.pathMappings];
                          next[i] = { ...pm, hubPrefix: e.target.value };
                          setMountDraft({ ...mountDraft, pathMappings: next });
                        }}
                      />
                      <input
                        className="input-cw font-mono-tech"
                        placeholder="目标前缀"
                        value={pm.targetPrefix}
                        onChange={(e) => {
                          const next = [...mountDraft.pathMappings];
                          next[i] = { ...pm, targetPrefix: e.target.value };
                          setMountDraft({ ...mountDraft, pathMappings: next });
                        }}
                      />
                      <button
                        type="button"
                        className="btn-danger-ghost px-2.5"
                        aria-label="删除映射规则"
                        onClick={() =>
                          setMountDraft({
                            ...mountDraft,
                            pathMappings: mountDraft.pathMappings.filter((_, j) => j !== i)
                          })
                        }
                      >
                        <Trash2 className="w-4 h-4" />
                      </button>
                    </div>
                  ))}
                  <button
                    type="button"
                    className="btn-secondary-link text-[13px] mt-2.5"
                    onClick={() =>
                      setMountDraft({
                        ...mountDraft,
                        pathMappings: [
                          ...mountDraft.pathMappings,
                          { targetKey: "*", hubPrefix: mountDraft.localMountPath, targetPrefix: "" }
                        ]
                      })
                    }
                  >
                    + 添加映射规则
                  </button>
                </div>

                <div className="md:col-span-2 flex gap-3 pt-2">
                  <button type="button" onClick={saveMount} disabled={busy} className="btn-primary">
                    保存挂载
                  </button>
                  <button type="button" onClick={() => setMountDraft(null)} className="btn-ghost">
                    取消
                  </button>
                </div>
              </div>
            )}
          </section>
        )}

        {/* Target Connectors */}
        {(activeTab === "all" || activeTab === "connectors") && (
          <section className="flex flex-col gap-5">
            <div className="flex flex-wrap items-end justify-between gap-4">
              <div>
                <Eyebrow tone="accent">TARGET CONNECTORS · 差异化策略投射</Eyebrow>
                <h2 className="font-display text-[22px] mt-1" style={{ color: "var(--tn-text)" }}>
                  播放器连接器
                </h2>
              </div>
              <div className="flex flex-wrap gap-2">
                {connectorTypes.map((t) => (
                  <button
                    key={t.pluginId}
                    type="button"
                    className="btn-ghost"
                    onClick={() =>
                      setConnDraft({
                        pluginId: t.pluginId,
                        name: t.displayName,
                        enabled: true,
                        autoProjectOnChange: true,
                        policy: defaultPolicy(t.pluginId)
                      })
                    }
                  >
                    <Plus className="w-3.5 h-3.5" /> {t.displayName}
                  </button>
                ))}
              </div>
            </div>

            {connectors.length === 0 && !connDraft && (
              <EmptyState
                title="还没有播放器连接器"
                body="添加 Jellyfin、Silo、Tofa、.edl 或第三方 HTTP 插件连接器。每个目标拥有独立偏移量、首集策略与片尾映射规则。"
              />
            )}

            <div className="grid md:grid-cols-2 gap-4">
              {connectors.map((c) => {
                const topAccent =
                  c.pluginId === "connector.jellyfin"
                    ? "linear-gradient(90deg, #8b5cf6, #d946ef)"
                    : c.pluginId === "connector.silo"
                      ? "linear-gradient(90deg, #10b981, #06b6d4)"
                      : c.pluginId === "connector.tofa"
                        ? "linear-gradient(90deg, #f43f5e, #a855f7)"
                        : c.pluginId === "connector.edl"
                          ? "linear-gradient(90deg, #f59e0b, #f97316)"
                          : "linear-gradient(90deg, var(--tn-accent), var(--tn-accent-2))";
                return (
                <div key={c.connectorId} className="cw-card cw-card-interactive overflow-hidden flex flex-col gap-3.5">
                  <div className="h-[3px] -mx-5 -mt-5 mb-1" style={{ backgroundImage: topAccent }} />
                  <div className="flex items-start justify-between gap-3">
                    <div className="min-w-0">
                      <div className="flex items-center gap-2">
                        <ProviderBadge pluginId={c.pluginId} />
                        <span
                          className="font-mono-tech text-[10.5px]"
                          style={{ color: c.enabled ? "var(--tn-ok-text)" : "var(--tn-text-muted)" }}
                        >
                          {c.enabled ? "ONLINE" : "DISABLED"}
                        </span>
                      </div>
                      <div className="font-display text-[19px] mt-1.5 truncate" style={{ color: "var(--tn-text)" }}>
                        {c.name}
                      </div>
                      {c.baseUrl && (
                        <div className="font-mono-tech text-[11.5px] truncate mt-0.5" style={{ color: "var(--tn-text-muted)" }}>
                          {c.baseUrl}
                        </div>
                      )}
                    </div>
                  </div>

                  <div className="flex flex-wrap gap-1.5 font-mono-tech text-[10.5px] uppercase">
                    {c.policy.enabledKinds.map((k) => (
                      <span key={k} className="chip-accent chip-accent-active text-[10px]">
                        {k}
                      </span>
                    ))}
                    <span className="chip-accent">
                      OFFSET {c.policy.startOffsetSeconds >= 0 ? "+" : ""}
                      {c.policy.startOffsetSeconds}s / {c.policy.endOffsetSeconds >= 0 ? "+" : ""}
                      {c.policy.endOffsetSeconds}s
                    </span>
                    <span className="chip-accent">TAIL −{c.policy.outroTailBufferSeconds}s</span>
                    {c.pluginId === "connector.silo" && (
                      <span className="chip-accent" style={{ borderColor: "var(--tn-accent)", color: "var(--tn-accent)" }}>
                        {c.policy.siloCreditsMode === "RemapToRecapPureSkip" ? "ED → RECAP" : c.policy.siloCreditsMode}
                      </span>
                    )}
                    {c.policy.firstEpisodeIntroMode !== "Normal" && (
                      <span className="chip-accent">EP1 {c.policy.firstEpisodeIntroMode}</span>
                    )}
                    {ALL_KINDS.map((k) => {
                      const ks = c.policy.perKindStartOffset?.[k] ?? 0;
                      const ke = c.policy.perKindEndOffset?.[k] ?? 0;
                      if (Math.abs(ks) < 1e-6 && Math.abs(ke) < 1e-6) return null;
                      return (
                        <span key={`pk-${k}`} className="chip-accent">
                          {k} {ks >= 0 ? "+" : ""}
                          {ks}s/{ke >= 0 ? "+" : ""}
                          {ke}s
                        </span>
                      );
                    })}
                  </div>

                  <div className="cw-card-footer">
                    <button
                      type="button"
                      disabled={busy}
                      className="btn-secondary-link"
                      onClick={() => testConnector(c.connectorId!)}
                    >
                      <PlugZap className="w-3.5 h-3.5" /> 测试连接
                    </button>
                    <button
                      type="button"
                      disabled={busy}
                      className="btn-secondary-link"
                      onClick={() =>
                        setPullTarget({
                          connectorId: c.connectorId!,
                          name: c.name,
                          pluginId: c.pluginId
                        })
                      }
                    >
                      <Download className="w-3.5 h-3.5" /> 拉取种子
                    </button>
                    <button
                      type="button"
                      className="btn-secondary-link"
                      onClick={() => {
                        setJournalConnectorId(c.connectorId ?? "");
                        setJournalOpen(true);
                      }}
                    >
                      <History className="w-3.5 h-3.5" /> 流水
                    </button>
                    <button
                      type="button"
                      className="btn-secondary-link"
                      onClick={() =>
                        setConnDraft({
                          ...c,
                          policy: {
                            ...c.policy,
                            perKindStartOffset: c.policy.perKindStartOffset ?? {},
                            perKindEndOffset: c.policy.perKindEndOffset ?? {}
                          },
                          plainAuthSecret: "",
                          clearAuthSecret: false
                        })
                      }
                    >
                      <SlidersHorizontal className="w-3.5 h-3.5" /> 编辑策略
                    </button>
                    <button
                      type="button"
                      disabled={busy}
                      className="btn-danger-ghost ml-auto"
                      onClick={() => remove(`/connectors/${c.connectorId}`, c.name)}
                    >
                      <Trash2 className="w-3.5 h-3.5" /> 删除
                    </button>
                  </div>
                </div>
                );
              })}
            </div>

            {connDraft && (
              <div className="cw-card grid md:grid-cols-2 gap-4" style={{ borderColor: "var(--tn-accent)" }}>
                <div className="md:col-span-2 flex items-center justify-between gap-3">
                  <div>
                    <ProviderBadge pluginId={connDraft.pluginId} />
                    <div className="text-[12.5px] mt-1.5" style={{ color: "var(--tn-text-muted)" }}>
                      {BUILTIN_CONNECTOR_HINTS[connDraft.pluginId] ?? `外部连接器插件 (${connDraft.pluginId})`}
                    </div>
                  </div>
                </div>

                <Field label="名称">
                  <input
                    className="input-cw"
                    value={connDraft.name}
                    onChange={(e) => setConnDraft({ ...connDraft, name: e.target.value })}
                  />
                </Field>
                {connDraft.pluginId !== "connector.edl" && (
                  <>
                    <Field label="服务地址">
                      <input
                        className="input-cw font-mono-tech"
                        value={connDraft.baseUrl ?? ""}
                        onChange={(e) => setConnDraft({ ...connDraft, baseUrl: e.target.value })}
                        placeholder="http://192.168.1.10:8096"
                      />
                    </Field>
                    <Field
                      label="API Key / Token"
                      hint={
                        connDraft.encryptedAuthSecret
                          ? "已加密保存；留空保持不变，或输入新值覆盖"
                          : "AES-GCM 加密存储，界面不会回显明文"
                      }
                    >
                      <input
                        type="password"
                        className="input-cw font-mono-tech"
                        placeholder={connDraft.encryptedAuthSecret ? "已加密保存（留空保持不变）" : "粘贴 API Key / Bearer Token"}
                        value={connDraft.plainAuthSecret ?? ""}
                        onChange={(e) => setConnDraft({ ...connDraft, plainAuthSecret: e.target.value, clearAuthSecret: false })}
                      />
                    </Field>
                  </>
                )}
                {connDraft.pluginId === "connector.silo" && (
                  <Field label="X-Profile-Id" hint="使用账号级 API Key 时可留空">
                    <input
                      className="input-cw font-mono-tech"
                      value={connDraft.profileId ?? ""}
                      onChange={(e) => setConnDraft({ ...connDraft, profileId: e.target.value })}
                    />
                  </Field>
                )}

                <div className="md:col-span-2 pt-3" style={{ borderTop: "1px solid var(--tn-border)" }}>
                  <Eyebrow>DELIVERY POLICY · 下发策略</Eyebrow>
                  <div className="flex flex-wrap gap-2 mt-2.5">
                    {ALL_KINDS.map((k) => {
                      const on = connDraft.policy.enabledKinds.includes(k);
                      return (
                        <button
                          key={k}
                          type="button"
                          className="cursor-pointer"
                          onClick={() =>
                            setConnDraft({
                              ...connDraft,
                              policy: {
                                ...connDraft.policy,
                                enabledKinds: on
                                  ? connDraft.policy.enabledKinds.filter((x) => x !== k)
                                  : [...connDraft.policy.enabledKinds, k]
                              }
                            })
                          }
                        >
                          <span className={`chip-accent font-mono-tech text-[11px] uppercase ${on ? "chip-accent-active" : ""}`}>
                            {k}
                          </span>
                        </button>
                      );
                    })}
                  </div>
                </div>

                <Field label="开始偏移（秒）" hint="正数 = 晚一点开始跳过">
                  <input
                    type="number"
                    step="0.1"
                    className="input-cw font-mono-tech"
                    value={connDraft.policy.startOffsetSeconds}
                    onChange={(e) =>
                      setConnDraft({
                        ...connDraft,
                        policy: { ...connDraft.policy, startOffsetSeconds: Number(e.target.value) || 0 }
                      })
                    }
                  />
                </Field>
                <Field label="结束偏移（秒）" hint="负数 = 提前结束跳过，保留衔接画面">
                  <input
                    type="number"
                    step="0.1"
                    className="input-cw font-mono-tech"
                    value={connDraft.policy.endOffsetSeconds}
                    onChange={(e) =>
                      setConnDraft({
                        ...connDraft,
                        policy: { ...connDraft.policy, endOffsetSeconds: Number(e.target.value) || 0 }
                      })
                    }
                  />
                </Field>
                <Field label="片尾护栏（秒）" hint="片尾 / 预告触底时截止于 总时长 − N 秒">
                  <input
                    type="number"
                    step="0.5"
                    className="input-cw font-mono-tech"
                    value={connDraft.policy.outroTailBufferSeconds}
                    onChange={(e) =>
                      setConnDraft({
                        ...connDraft,
                        policy: { ...connDraft.policy, outroTailBufferSeconds: Number(e.target.value) || 0 }
                      })
                    }
                  />
                </Field>
                <Field label="最短片段（秒）">
                  <input
                    type="number"
                    step="0.5"
                    className="input-cw font-mono-tech"
                    value={connDraft.policy.minDurationSeconds}
                    onChange={(e) =>
                      setConnDraft({
                        ...connDraft,
                        policy: { ...connDraft.policy, minDurationSeconds: Number(e.target.value) || 0 }
                      })
                    }
                  />
                </Field>
                <Field label="第一集片头">
                  <select
                    className="input-cw"
                    value={connDraft.policy.firstEpisodeIntroMode}
                    onChange={(e) =>
                      setConnDraft({
                        ...connDraft,
                        policy: { ...connDraft.policy, firstEpisodeIntroMode: e.target.value as FirstEpisodeIntroMode }
                      })
                    }
                  >
                    <option value="Normal">正常跳过</option>
                    <option value="SuppressSkip">第一集不下发片头</option>
                    <option value="MarkerOnly">仅标记（EDL 强制动作码 2）</option>
                  </select>
                </Field>
                <div className="md:col-span-2 pt-3" style={{ borderTop: "1px solid var(--tn-border)" }}>
                  <Eyebrow>PER-KIND OFFSETS · 分类型独立偏移微调（可选，叠加在全局偏移之上）</Eyebrow>
                  <div className="grid sm:grid-cols-2 lg:grid-cols-5 gap-2.5 mt-2.5">
                    {ALL_KINDS.map((k) => (
                      <div key={k} className="cw-card-subtle p-2.5 flex flex-col gap-1.5">
                        <span className="font-mono-tech text-[10.5px] font-semibold uppercase" style={{ color: "var(--tn-accent)" }}>
                          {k}
                        </span>
                        <div className="grid grid-cols-2 gap-1.5">
                          <input
                            type="number"
                            step="0.1"
                            aria-label={`${k} 开始偏移`}
                            placeholder="起 0"
                            className="input-cw font-mono-tech text-[12px] px-2 py-1.5"
                            value={connDraft.policy.perKindStartOffset?.[k] ?? ""}
                            onChange={(e) => {
                              const raw = e.target.value;
                              const nextMap = { ...(connDraft.policy.perKindStartOffset ?? {}) };
                              if (raw === "") delete nextMap[k];
                              else nextMap[k] = Number(raw) || 0;
                              setConnDraft({
                                ...connDraft,
                                policy: { ...connDraft.policy, perKindStartOffset: nextMap }
                              });
                            }}
                          />
                          <input
                            type="number"
                            step="0.1"
                            aria-label={`${k} 结束偏移`}
                            placeholder="止 0"
                            className="input-cw font-mono-tech text-[12px] px-2 py-1.5"
                            value={connDraft.policy.perKindEndOffset?.[k] ?? ""}
                            onChange={(e) => {
                              const raw = e.target.value;
                              const nextMap = { ...(connDraft.policy.perKindEndOffset ?? {}) };
                              if (raw === "") delete nextMap[k];
                              else nextMap[k] = Number(raw) || 0;
                              setConnDraft({
                                ...connDraft,
                                policy: { ...connDraft.policy, perKindEndOffset: nextMap }
                              });
                            }}
                          />
                        </div>
                      </div>
                    ))}
                  </div>
                </div>
                {connDraft.pluginId === "connector.silo" && (
                  <Field label="Silo 片尾处理" hint="映射为 recap：跳过 ED 进入 C 段/预告，不弹下一集遮罩">
                    <select
                      className="input-cw"
                      value={connDraft.policy.siloCreditsMode}
                      onChange={(e) =>
                        setConnDraft({
                          ...connDraft,
                          policy: { ...connDraft.policy, siloCreditsMode: e.target.value as SiloCreditsDeliveryMode }
                        })
                      }
                    >
                      <option value="RemapToRecapPureSkip">ED → recap 纯跳过（推荐番剧）</option>
                      <option value="NativeCredits">原生 credits（触发下一集遮罩）</option>
                      <option value="Disabled">不下发片尾</option>
                    </select>
                  </Field>
                )}
                {connDraft.pluginId === "connector.edl" && (
                  <Field label="EDL 动作码" hint="2 = 场景标记（默认兼容 intro-skipper），3 = 商业广告自动跳过">
                    <select
                      className="input-cw"
                      value={connDraft.policy.edlActionCode}
                      onChange={(e) =>
                        setConnDraft({
                          ...connDraft,
                          policy: { ...connDraft.policy, edlActionCode: Number(e.target.value) }
                        })
                      }
                    >
                      <option value={2}>2 · Scene Marker（默认）</option>
                      <option value={3}>3 · Commercial Break</option>
                      <option value={0}>0 · Cut</option>
                    </select>
                  </Field>
                )}

                <div className="md:col-span-2 flex flex-wrap gap-6 pt-1">
                  <Toggle
                    checked={connDraft.enabled}
                    onChange={(v) => setConnDraft({ ...connDraft, enabled: v })}
                    label="启用"
                  />
                  <Toggle
                    checked={connDraft.autoProjectOnChange}
                    onChange={(v) => setConnDraft({ ...connDraft, autoProjectOnChange: v })}
                    label="时间轴变化时自动下发"
                  />
                  {connDraft.encryptedAuthSecret && (
                    <Toggle
                      checked={Boolean(connDraft.clearAuthSecret)}
                      onChange={(v) => setConnDraft({ ...connDraft, clearAuthSecret: v, plainAuthSecret: "" })}
                      label="清除已保存密钥"
                    />
                  )}
                </div>

                <div className="md:col-span-2 flex gap-3 pt-2">
                  <button type="button" onClick={saveConnector} disabled={busy} className="btn-primary">
                    保存连接器
                  </button>
                  <button type="button" onClick={() => setConnDraft(null)} className="btn-ghost">
                    取消
                  </button>
                </div>
              </div>
            )}
          </section>
        )}

        {/* Notifications (F-008) & Inbound Webhook Queue (F-009) */}
        <NotificationsAndWebhooksSection
          showNotifications={activeTab === "all" || activeTab === "notifications"}
          showWebhooks={activeTab === "all" || activeTab === "webhooks"}
          notifications={notifications}
          webhookQueue={webhookQueue}
          onRefresh={load}
          onMessage={setMsg}
        />
      </div>

      <PullSeedsModal
        connector={pullTarget}
        onClose={() => setPullTarget(null)}
        onStarted={(job) =>
          setMsg({
            tone: "ok",
            text: `已提交「${job.label}」后台任务（#${job.jobId}），可在顶部实时进度条查看导入结果。`
          })
        }
      />

      <ProjectionJournalDrawer
        open={journalOpen}
        onClose={() => setJournalOpen(false)}
        initialConnectorId={journalConnectorId}
      />
    </div>
  );
}
