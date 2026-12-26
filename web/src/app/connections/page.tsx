"use client";

import React, { useCallback, useEffect, useRef, useState } from "react";
import {
  AlertTriangle,
  Bell,
  ChevronDown,
  Download,
  FolderSearch,
  HardDrive,
  History,
  Link2,
  MoreHorizontal,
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
  formatEnumLabel,
  IngestStatusSnapshotDto,
  MountWatchMode,
  NotificationChannelDto,
  notifyJobStarted,
  openScopedScanModal,
  SCAN_COMPLETED_EVENT,
  SegmentKind,
  WebhookQueueResponse
} from "@/lib/api";
import {
  ActionButton,
  EmptyState,
  Eyebrow,
  Field,
  KindChip,
  Notice,
  PageHeader,
  ProviderBadge,
  SlidingSegmented,
  StatusBadge,
  Switch,
  Toggle,
  Tooltip
} from "@/components/ui";
import { useToast } from "@/components/ToastProvider";
import { ProjectionJournalDrawer } from "@/components/ProjectionJournalDrawer";
import { PullSeedsConnectorTarget, PullSeedsModal } from "@/components/PullSeedsModal";
import { ReconcileConnectorTarget, ReconcileModal } from "@/components/ReconcileModal";
import { NotificationsAndWebhooksSection } from "@/components/NotificationsAndWebhooksSection";

type StorageKind = "Local" | "Nfs" | "Smb" | "ExternalPlugin";
type FirstEpisodeIntroMode = "Normal" | "SuppressSkip" | "MarkerOnly";
type SiloCreditsDeliveryMode = "NativeCredits" | "RemapToRecapPureSkip" | "Disabled";
type ConnectionsTab = "all" | "storage" | "connectors" | "notifications" | "webhooks";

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
  watchEnabled?: boolean;
  watchMode?: MountWatchMode;
  pollingIntervalSeconds?: number;
  ingestQuietPeriodSeconds?: number;
}

interface Policy {
  overrideGlobalPolicy?: boolean;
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
  overrideGlobalPolicy: false,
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

function resolveEffectivePolicy(connPolicy: Policy, globalPolicy: Policy): Policy {
  if (connPolicy.overrideGlobalPolicy) {
    return connPolicy;
  }
  return {
    ...globalPolicy,
    overrideGlobalPolicy: false,
    siloCreditsMode: connPolicy.siloCreditsMode,
    edlActionCode: connPolicy.edlActionCode
  };
}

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

function formatPreviewClock(seconds: number): string {
  const totalTenths = Math.max(0, Math.round(seconds * 10));
  const mins = Math.floor(totalTenths / 600);
  const secs = (totalTenths % 600) / 10;
  return `${String(mins).padStart(2, "0")}:${secs.toFixed(1).padStart(4, "0")}`;
}

function formatSignedSec(value: number): string {
  const rounded = Math.round(value * 10) / 10;
  return `${rounded >= 0 ? "+" : ""}${rounded}s`;
}

function getPositiveEndOffsetKinds(policy: Policy): { kind: SegmentKind; netEnd: number }[] {
  const result: { kind: SegmentKind; netEnd: number }[] = [];
  for (const k of policy.enabledKinds) {
    const netEnd = (policy.endOffsetSeconds || 0) + (policy.perKindEndOffset?.[k] ?? 0);
    if (netEnd > 1e-6) {
      result.push({ kind: k, netEnd: Math.round(netEnd * 100) / 100 });
    }
  }
  return result;
}

function PolicyOffsetPreviewAndGuard({
  policy,
  onFlipGlobalEndOffset
}: {
  policy: Policy;
  onFlipGlobalEndOffset?: () => void;
}) {
  const sampleDuration = 1420; // 23:40.0
  const introRawStart = 30;
  const introRawEnd = 120;
  const creditsRawStart = 1330;
  const creditsRawEnd = 1420;

  const introStartOff = (policy.startOffsetSeconds || 0) + (policy.perKindStartOffset?.Intro ?? 0);
  const introEndOff = (policy.endOffsetSeconds || 0) + (policy.perKindEndOffset?.Intro ?? 0);
  const introStart = Math.max(0, Math.min(sampleDuration, introRawStart + introStartOff));
  const introEnd = Math.max(0, Math.min(sampleDuration, introRawEnd + introEndOff));
  const introDur = introEnd - introStart;
  const introDropped = introDur <= 1e-6 || introDur < (policy.minDurationSeconds || 0);

  const creditsStartOff = (policy.startOffsetSeconds || 0) + (policy.perKindStartOffset?.Credits ?? 0);
  const creditsEndOff = (policy.endOffsetSeconds || 0) + (policy.perKindEndOffset?.Credits ?? 0);
  const tailBuffer = Math.max(0, policy.outroTailBufferSeconds || 0);
  const tailCap = tailBuffer > 0 ? sampleDuration - tailBuffer : sampleDuration;
  const creditsStart = Math.max(0, Math.min(sampleDuration, creditsRawStart + creditsStartOff));
  const creditsUnclampedEnd = creditsRawEnd + creditsEndOff;
  const creditsEnd = Math.max(0, Math.min(sampleDuration, creditsUnclampedEnd, tailCap));
  const creditsClampedByTail = tailBuffer > 0 && creditsUnclampedEnd > tailCap + 1e-6;
  const creditsDur = creditsEnd - creditsStart;
  const creditsDropped = creditsDur <= 1e-6 || creditsDur < (policy.minDurationSeconds || 0);

  const positiveEndKinds = getPositiveEndOffsetKinds(policy);
  const hasPositiveEnd =
    positiveEndKinds.length > 0 || (policy.enabledKinds.length === 0 && (policy.endOffsetSeconds || 0) > 1e-6);

  return (
    <div className="md:col-span-2 flex flex-col gap-2.5">
      {hasPositiveEnd && (
        <Notice tone="warn">
          <div className="flex flex-wrap items-start justify-between gap-2.5">
            <div className="flex items-start gap-2 min-w-0 flex-1">
              <AlertTriangle className="w-4 h-4 shrink-0 mt-0.5" />
              <div className="text-[12.5px] leading-relaxed">
                <div className="font-semibold">
                  检测到正数结束偏移（
                  {positiveEndKinds.length > 0
                    ? positiveEndKinds.map((x) => `${x.kind} ${formatSignedSec(x.netEnd)}`).join("、")
                    : `全局 ${formatSignedSec(policy.endOffsetSeconds)}`}
                  ）
                </div>
                <div className="mt-0.5 opacity-90">
                  结束偏移为<strong>正数</strong>会把结束点往后推，跳过区间会<strong>多切掉正片开头</strong>。若希望提前结束跳过（例如常见「前 2 后 5」），结束偏移请填<strong>负数</strong>（如{" "}
                  <code className="font-mono-tech">-5</code>）。片尾护栏仅对触底片尾生效，不会作用于 OP。
                </div>
              </div>
            </div>
            {onFlipGlobalEndOffset && (policy.endOffsetSeconds || 0) > 1e-6 && (
              <button
                type="button"
                onClick={onFlipGlobalEndOffset}
                className="btn btn--secondary btn-ghost py-1 px-2.5 text-[12px] shrink-0"
              >
                改为 −{Math.abs(policy.endOffsetSeconds)}s
              </button>
            )}
          </div>
        </Notice>
      )}

      <div className="cw-card-subtle p-3 flex flex-col gap-2">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <Eyebrow>OFFSET PREVIEW · 实时投递算例（以 23:40 动画为例）</Eyebrow>
          <span className="font-mono-tech text-[11px]" style={{ color: "var(--ink-3)" }}>
            原始零偏移 → 实际下发至播放器 / .edl
          </span>
        </div>
        <div className="grid sm:grid-cols-2 gap-2 font-mono-tech text-[11.5px] tabular-nums">
          <div
            className="rounded-[8px] px-2.5 py-2 flex flex-col gap-1"
            style={{ backgroundColor: "var(--surface-1)", border: "1px solid var(--line)" }}
          >
            <div className="flex items-center justify-between gap-2">
              <KindChip kind="Intro" size="xs" active={policy.enabledKinds.includes("Intro")} />
              <span style={{ color: "var(--ink-3)" }}>90.0s OP 样例</span>
            </div>
            <div style={{ color: "var(--ink-2)" }}>
              {formatPreviewClock(introRawStart)}→{formatPreviewClock(introRawEnd)}
              <span className="mx-1.5" style={{ color: "var(--ink-3)" }}>⇒</span>
              {introDropped ? (
                <span style={{ color: "var(--warn-fg)" }}>短于 {policy.minDurationSeconds}s（不下发）</span>
              ) : (
                <strong style={{ color: introEndOff > 1e-6 ? "var(--warn-fg)" : "var(--ink)" }}>
                  {formatPreviewClock(introStart)}→{formatPreviewClock(introEnd)}
                </strong>
              )}
            </div>
            <div className="text-[11px]" style={{ color: introEndOff > 1e-6 ? "var(--warn-fg)" : "var(--ink-3)" }}>
              {introStartOff >= 0 ? `前留 ${introStartOff.toFixed(1)}s` : `提前 ${Math.abs(introStartOff).toFixed(1)}s 起跳`}
              {" · "}
              {introEndOff <= 0
                ? `后留 ${Math.abs(introEndOff).toFixed(1)}s`
                : `⚠ 结束延后 +${introEndOff.toFixed(1)}s（侵入正片）`}
              {!introDropped ? ` · 净跳 ${introDur.toFixed(1)}s` : ""}
            </div>
          </div>

          <div
            className="rounded-[8px] px-2.5 py-2 flex flex-col gap-1"
            style={{ backgroundColor: "var(--surface-1)", border: "1px solid var(--line)" }}
          >
            <div className="flex items-center justify-between gap-2">
              <KindChip kind="Credits" size="xs" active={policy.enabledKinds.includes("Credits")} />
              <span style={{ color: "var(--ink-3)" }}>90.0s 触底 ED 样例</span>
            </div>
            <div style={{ color: "var(--ink-2)" }}>
              {formatPreviewClock(creditsRawStart)}→{formatPreviewClock(creditsRawEnd)}
              <span className="mx-1.5" style={{ color: "var(--ink-3)" }}>⇒</span>
              {creditsDropped ? (
                <span style={{ color: "var(--warn-fg)" }}>短于 {policy.minDurationSeconds}s（不下发）</span>
              ) : (
                <strong style={{ color: "var(--ink)" }}>
                  {formatPreviewClock(creditsStart)}→{formatPreviewClock(creditsEnd)}
                </strong>
              )}
            </div>
            <div className="text-[11px]" style={{ color: "var(--ink-3)" }}>
              {creditsStartOff >= 0 ? `前留 ${creditsStartOff.toFixed(1)}s` : `提前 ${Math.abs(creditsStartOff).toFixed(1)}s 起跳`}
              {" · "}
              {creditsClampedByTail
                ? `尾端护栏 −${tailBuffer.toFixed(1)}s 截断`
                : `尾端留 ${(sampleDuration - creditsEnd).toFixed(1)}s`}
              {!creditsDropped ? ` · 净跳 ${creditsDur.toFixed(1)}s` : ""}
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}

const emptyMount = (): Mount => ({
  name: "",
  kind: "Local",
  localMountPath: "",
  readOnly: true,
  enabled: true,
  pathMappings: [],
  watchEnabled: true,
  watchMode: "Auto",
  pollingIntervalSeconds: 60,
  ingestQuietPeriodSeconds: 15
});

export default function ConnectionsPage() {
  const { pushToast } = useToast();
  const [activeTab, setActiveTab] = useState<ConnectionsTab>("all");
  const [mounts, setMounts] = useState<Mount[]>([]);
  const [connectors, setConnectors] = useState<Connector[]>([]);
  const [globalPolicy, setGlobalPolicy] = useState<Policy>(defaultPolicy("global"));
  const [globalPolicyDraft, setGlobalPolicyDraft] = useState<Policy>(defaultPolicy("global"));
  const [globalPolicyOpen, setGlobalPolicyOpen] = useState(false);
  const [savingGlobalPolicy, setSavingGlobalPolicy] = useState(false);
  const [notifications, setNotifications] = useState<NotificationChannelDto[]>([]);
  const [webhookQueue, setWebhookQueue] = useState<WebhookQueueResponse | null>(null);
  const [ingestStatus, setIngestStatus] = useState<IngestStatusSnapshotDto | null>(null);
  const [savingSweep, setSavingSweep] = useState(false);
  const [connectorTypes, setConnectorTypes] = useState<PluginConnectorOption[]>(FALLBACK_CONNECTOR_TYPES);
  const [mountDraft, setMountDraft] = useState<Mount | null>(null);
  const [connDraft, setConnDraft] = useState<Connector | null>(null);
  const [notifDraftOpen, setNotifDraftOpen] = useState(false);
  const [pullTarget, setPullTarget] = useState<PullSeedsConnectorTarget | null>(null);
  const [reconcileTarget, setReconcileTarget] = useState<ReconcileConnectorTarget | null>(null);
  const [journalOpen, setJournalOpen] = useState(false);
  const [journalConnectorId, setJournalConnectorId] = useState("");
  const [addConnMenuOpen, setAddConnMenuOpen] = useState(false);
  const [openOverflowId, setOpenOverflowId] = useState<string | null>(null);
  const [togglingId, setTogglingId] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [msg, setMsg] = useState<{ tone: "ok" | "error" | "info"; text: string } | null>(null);

  const addConnMenuRef = useRef<HTMLDivElement | null>(null);
  const overflowRootRef = useRef<HTMLDivElement | null>(null);

  const load = useCallback(async () => {
    try {
      const [m, c, p, n, wq, ing, gp] = await Promise.all([
        apiFetch<Mount[]>("/mounts"),
        apiFetch<Connector[]>("/connectors"),
        apiFetch<{ connectors?: PluginConnectorOption[] }>("/plugins").catch(() => ({ connectors: undefined })),
        apiFetch<NotificationChannelDto[]>("/notifications").catch(() => []),
        apiFetch<WebhookQueueResponse>("/webhooks/queue").catch(() => null),
        apiFetch<IngestStatusSnapshotDto>("/ingest/status").catch(() => null),
        apiFetch<Policy>("/delivery-policy/global").catch(() => null)
      ]);
      setMounts(m);
      setConnectors(c);
      setNotifications(n);
      setWebhookQueue(wq);
      setIngestStatus(ing);
      if (gp) {
        const normGp: Policy = {
          ...defaultPolicy("global"),
          ...gp,
          perKindStartOffset: gp.perKindStartOffset ?? {},
          perKindEndOffset: gp.perKindEndOffset ?? {}
        };
        setGlobalPolicy(normGp);
        setGlobalPolicyDraft(normGp);
      }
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

  useEffect(() => {
    if (!addConnMenuOpen && !openOverflowId) return;
    const onDown = (e: MouseEvent) => {
      const target = e.target as Node;
      if (addConnMenuOpen && addConnMenuRef.current && !addConnMenuRef.current.contains(target)) {
        setAddConnMenuOpen(false);
      }
      if (openOverflowId && overflowRootRef.current && !overflowRootRef.current.contains(target)) {
        setOpenOverflowId(null);
      }
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") {
        setAddConnMenuOpen(false);
        setOpenOverflowId(null);
      }
    };
    document.addEventListener("mousedown", onDown);
    window.addEventListener("keydown", onKey);
    return () => {
      document.removeEventListener("mousedown", onDown);
      window.removeEventListener("keydown", onKey);
    };
  }, [addConnMenuOpen, openOverflowId]);

  function handleTabChange(next: ConnectionsTab) {
    setActiveTab(next);
    window.requestAnimationFrame(() => {
      const targetId =
        next === "all"
          ? "connections-top"
          : next === "storage"
            ? "section-storage"
            : next === "connectors"
              ? "section-connectors"
              : next === "notifications"
                ? "section-notifications"
                : "section-webhooks";
      const el = document.getElementById(targetId);
      if (el) {
        const rect = el.getBoundingClientRect();
        if (rect.top < 110 || rect.top > window.innerHeight * 0.65) {
          el.scrollIntoView({ behavior: "smooth", block: "start" });
        }
      }
    });
  }

  async function saveMount() {
    if (!mountDraft) return;
    if (!mountDraft.name.trim() || !mountDraft.localMountPath.trim()) {
      setMsg({ tone: "error", text: "请填写挂载名称与容器内挂载路径。" });
      return;
    }
    const isNewMount = !mountDraft.mountId;
    setBusy(true);
    try {
      const saved = await apiFetch<Mount>("/mounts", { method: "POST", body: JSON.stringify(mountDraft) });
      setMountDraft(null);
      setMsg({
        tone: "ok",
        text: isNewMount
          ? "新存储挂载已保存并启动实时入库监听！建议立即执行一次「首次初始化扫描」以建库，后续新文件将自动即时处理。"
          : "存储挂载已保存，凭据已通过 AES-GCM 加密存储，监听配置已即时生效。"
      });
      pushToast(isNewMount ? "存储挂载已创建并开启实时监听" : "存储挂载已保存", "ok");
      await load();
      if (isNewMount && saved.mountId) {
        openScopedScanModal({ scope: "Mount", mountId: saved.mountId, mode: "Incremental" });
      }
    } catch (e) {
      setMsg({ tone: "error", text: e instanceof Error ? e.message : "保存失败" });
    } finally {
      setBusy(false);
    }
  }

  async function updateSweepSchedule(minutes: number) {
    setSavingSweep(true);
    try {
      await apiFetch("/ingest/sweep-schedule", {
        method: "PUT",
        body: JSON.stringify({ incrementalSweepMinutes: minutes })
      });
      pushToast(minutes > 0 ? `已开启兜底增量巡检：每 ${minutes} 分钟` : "已关闭定时巡检（仅使用实时监听与 Webhook）", "ok");
      await load();
    } catch (e) {
      pushToast(e instanceof Error ? e.message : "保存巡检设置失败", "error");
    } finally {
      setSavingSweep(false);
    }
  }

  async function toggleMountEnabled(m: Mount, nextEnabled: boolean) {
    const id = m.mountId ?? m.name;
    setTogglingId(`mount:${id}`);
    try {
      await apiFetch("/mounts", {
        method: "POST",
        body: JSON.stringify({ ...m, enabled: nextEnabled, plainCredentials: "", clearCredentials: false })
      });
      pushToast(nextEnabled ? `已启用挂载「${m.name}」` : `已暂停挂载「${m.name}」`, "ok");
      await load();
    } catch (e) {
      const errText = e instanceof Error ? e.message : "切换挂载状态失败";
      setMsg({ tone: "error", text: errText });
      pushToast(errText, "error");
    } finally {
      setTogglingId(null);
    }
  }

  async function saveGlobalPolicy(reprojectAll: boolean) {
    setSavingGlobalPolicy(true);
    try {
      const cleaned: Policy = {
        ...globalPolicyDraft,
        perKindStartOffset: cleanOffsetMap(globalPolicyDraft.perKindStartOffset),
        perKindEndOffset: cleanOffsetMap(globalPolicyDraft.perKindEndOffset)
      };
      const res = await apiFetch<{ policy: Policy; job?: BackgroundJobSnapshot | null }>("/delivery-policy/global", {
        method: "PUT",
        body: JSON.stringify({ policy: cleaned, reprojectAll })
      });
      if (res.job) {
        notifyJobStarted(res.job);
      }
      setMsg({
        tone: "ok",
        text: reprojectAll
          ? "全局默认下发策略已保存，并已入队全库重投射任务。"
          : "全局默认下发策略已保存（未开启独立覆写的连接器将自动继承）。"
      });
      pushToast(reprojectAll ? "全局策略已保存，正在全库重投射" : "全局默认下发策略已保存", "ok");
      setGlobalPolicyOpen(false);
      await load();
    } catch (e) {
      const errText = e instanceof Error ? e.message : "保存全局策略失败";
      setMsg({ tone: "error", text: errText });
      pushToast(errText, "error");
    } finally {
      setSavingGlobalPolicy(false);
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
      pushToast("连接器策略已保存", "ok");
      await load();
    } catch (e) {
      setMsg({ tone: "error", text: e instanceof Error ? e.message : "保存失败" });
    } finally {
      setBusy(false);
    }
  }

  async function toggleConnectorEnabled(c: Connector, nextEnabled: boolean) {
    const id = c.connectorId ?? c.name;
    setTogglingId(`conn:${id}`);
    try {
      const payload: Connector = {
        ...c,
        enabled: nextEnabled,
        plainAuthSecret: "",
        clearAuthSecret: false,
        policy: {
          ...c.policy,
          perKindStartOffset: cleanOffsetMap(c.policy.perKindStartOffset),
          perKindEndOffset: cleanOffsetMap(c.policy.perKindEndOffset)
        }
      };
      await apiFetch("/connectors", { method: "POST", body: JSON.stringify(payload) });
      pushToast(nextEnabled ? `已启用连接器「${c.name}」` : `已暂停连接器「${c.name}」`, "ok");
      await load();
    } catch (e) {
      const errText = e instanceof Error ? e.message : "切换连接器状态失败";
      setMsg({ tone: "error", text: errText });
      pushToast(errText, "error");
    } finally {
      setTogglingId(null);
    }
  }

  async function testConnector(id: string): Promise<boolean> {
    try {
      const r = await apiFetch<{ connected: boolean; serverName: string; version: string; message: string }>(
        `/connectors/${id}/test`,
        { method: "POST" }
      );
      const summary = `${r.serverName} ${r.version}：${r.message}`;
      setMsg({ tone: r.connected ? "ok" : "error", text: summary });
      pushToast(summary, r.connected ? "ok" : "error");
      return r.connected;
    } catch (e) {
      const errText = e instanceof Error ? e.message : "连接测试失败";
      setMsg({ tone: "error", text: errText });
      pushToast(errText, "error");
      return false;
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
      pushToast(`全量下发任务已入队 (#${job.jobId})`, "ok");
    } catch (e) {
      const errText = e instanceof Error ? e.message : "下发失败";
      setMsg({ tone: "error", text: errText });
      pushToast(errText, "error");
    } finally {
      setBusy(false);
    }
  }

  async function remove(path: string, label: string) {
    if (!window.confirm(`确定删除「${label}」吗？此操作不可撤销。`)) {
      return;
    }
    setBusy(true);
    setOpenOverflowId(null);
    try {
      await apiFetch(path, { method: "DELETE" });
      setMsg({ tone: "ok", text: `已删除「${label}」。` });
      pushToast(`已删除「${label}」`, "ok");
      await load();
    } catch (e) {
      const errText = e instanceof Error ? e.message : "删除失败";
      setMsg({ tone: "error", text: errText });
      pushToast(errText, "error");
    } finally {
      setBusy(false);
    }
  }

  const totalCount = mounts.length + connectors.length + notifications.length;
  const tabOptions: Array<{
    value: ConnectionsTab;
    label: string;
    icon?: React.ReactNode;
    badge?: React.ReactNode;
  }> = [
    {
      value: "all",
      label: "全部",
      badge: <span className="font-mono-tech text-[10.5px] opacity-75 tabular-nums">{totalCount}</span>
    },
    {
      value: "storage",
      label: "存储",
      icon: <HardDrive className="w-3.5 h-3.5" />,
      badge: <span className="font-mono-tech text-[10.5px] opacity-75 tabular-nums">{mounts.length}</span>
    },
    {
      value: "connectors",
      label: "播放器",
      icon: <Link2 className="w-3.5 h-3.5" />,
      badge: <span className="font-mono-tech text-[10.5px] opacity-75 tabular-nums">{connectors.length}</span>
    },
    {
      value: "notifications",
      label: "通知",
      icon: <Bell className="w-3.5 h-3.5" />,
      badge: <span className="font-mono-tech text-[10.5px] opacity-75 tabular-nums">{notifications.length}</span>
    },
    {
      value: "webhooks",
      label: "Webhook",
      icon: <Radio className="w-3.5 h-3.5" />,
      badge: (
        <span className="font-mono-tech text-[10.5px] opacity-75 tabular-nums">
          {webhookQueue?.pendingCount ?? 0}
        </span>
      )
    }
  ];

  return (
    <div id="connections-top">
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
              className="btn btn--secondary btn-ghost"
            >
              <History className="w-3.5 h-3.5" /> 投射流水
            </button>
            <button
              type="button"
              onClick={projectAll}
              disabled={busy}
              className={
                mountDraft || connDraft || notifDraftOpen || pullTarget
                  ? "btn btn--secondary btn-ghost"
                  : "btn btn--primary btn-primary"
              }
            >
              {busy ? <RefreshCw className="w-3.5 h-3.5 animate-spin" /> : <Send className="w-3.5 h-3.5" />}
              强制全量重新下发
            </button>
          </>
        }
      />

      <div className="max-w-[1440px] mx-auto px-4 sm:px-6 flex flex-col gap-8">
        {msg && <Notice tone={msg.tone}>{msg.text}</Notice>}

        {/* Sticky Frosted Segmented Navigation Bar */}
        <div
          className="sticky top-[66px] z-20 rounded-[14px] px-2.5 py-2 flex items-center justify-between gap-3"
          style={{
            backgroundColor: "color-mix(in srgb, var(--surface) 84%, transparent)",
            backdropFilter: "blur(14px)",
            WebkitBackdropFilter: "blur(14px)",
            border: "1px solid var(--line)",
            boxShadow: "var(--shadow-sm)"
          }}
        >
          <div className="max-w-full overflow-x-auto">
            <SlidingSegmented<ConnectionsTab>
              ariaLabel="连接与策略分类视图"
              value={activeTab}
              onChange={handleTabChange}
              options={tabOptions}
              className="whitespace-nowrap shrink-0"
            />
          </div>
          <div className="hidden lg:flex items-center gap-2 font-mono-tech text-[11px] shrink-0 pr-1" style={{ color: "var(--ink-3)" }}>
            <span className="tabular-nums">
              ONLINE {connectors.filter((c) => c.enabled).length}/{connectors.length}
            </span>
            <span>·</span>
            <span className="tabular-nums">
              QUEUE {webhookQueue?.pendingCount ?? 0}
            </span>
          </div>
        </div>

        {/* Storage Mounts */}
        {(activeTab === "all" || activeTab === "storage") && (
          <section id="section-storage" className="scroll-mt-[132px] flex flex-col gap-5">
            <div className="flex flex-wrap items-end justify-between gap-4">
              <div>
                <Eyebrow>STORAGE BACKENDS · LOCAL / NFS / SMB / REALTIME INGEST</Eyebrow>
                <h2 className="font-display text-[20px] mt-1" style={{ color: "var(--ink)" }}>
                  存储挂载与新入库即时处理
                </h2>
              </div>
              <div className="flex flex-wrap items-center gap-2">
                <button
                  type="button"
                  onClick={() => openScopedScanModal({ scope: "AllMounts", mode: "Incremental" })}
                  className="btn btn--secondary btn-ghost text-[12.5px]"
                >
                  <FolderSearch className="w-3.5 h-3.5" /> 首次扫描 / 范围重建
                </button>
                <button
                  type="button"
                  onClick={() => setMountDraft(emptyMount())}
                  className="btn btn--secondary btn-ghost"
                >
                  <Plus className="w-4 h-4" /> 添加挂载
                </button>
              </div>
            </div>

            {/* Realtime Ingest & Optional Safety-Net Incremental Sweep Bar */}
            {ingestStatus && (
              <div
                className="rounded-[12px] px-4 py-3 flex flex-wrap items-center justify-between gap-3"
                style={{
                  backgroundColor: "var(--surface)",
                  border: "1px solid var(--line)"
                }}
              >
                <div className="flex flex-wrap items-center gap-2.5 text-[12.5px]">
                  <Radio className="w-4 h-4 shrink-0" style={{ color: ingestStatus.watcherActive ? "var(--ok)" : "var(--ink-3)" }} />
                  <span className="font-semibold" style={{ color: "var(--ink)" }}>
                    新入库即时处理{ingestStatus.watcherActive ? "运行中" : "未启动"}
                  </span>
                  <span style={{ color: "var(--ink-3)" }}>
                    · 监听 {ingestStatus.activeMountCount} 个挂载
                    {ingestStatus.pendingStabilizingCount > 0
                      ? ` · ${ingestStatus.pendingStabilizingCount} 个新文件稳定检测中`
                      : " · Local 走系统监听，NFS/SMB 自动增量轮询"}
                  </span>
                </div>

                <div className="flex items-center gap-2 text-[12px]">
                  <span style={{ color: "var(--ink-3)" }}>兜底增量巡检：</span>
                  <select
                    aria-label="兜底定时增量巡检周期"
                    disabled={savingSweep}
                    value={ingestStatus.incrementalSweepMinutes}
                    onChange={(e) => void updateSweepSchedule(Number(e.target.value))}
                    className="tn-filter-select text-[12px] py-1"
                  >
                    <option value={0}>关闭（仅实时监听 + Webhook）</option>
                    <option value={60}>每 60 分钟（仅增量）</option>
                    <option value={360}>每 6 小时（仅增量）</option>
                    <option value={1440}>每 24 小时（仅增量）</option>
                  </select>
                </div>
              </div>
            )}

            {mounts.length === 0 && !mountDraft && (
              <EmptyState
                title="还没有存储挂载"
                body="添加一个媒体目录（如 /media/anime）。若容器内尚未挂载 NFS / SMB 共享，可填写共享地址由 TimeNotch 自动挂载。"
              />
            )}

            <div className="grid md:grid-cols-2 xl:grid-cols-3 gap-4">
              {mounts.map((m, idx) => {
                const mountKey = m.mountId ?? m.name;
                return (
                  <div
                    key={mountKey}
                    data-spotlight="true"
                    style={{ "--i": idx } as React.CSSProperties}
                    className={`card cw-card card--interactive cw-card-interactive tn-stagger flex flex-col gap-3 ${
                      !m.enabled ? "card--disabled" : ""
                    }`}
                  >
                    <div className="flex items-center justify-between gap-2">
                      <span className="font-mono-tech text-[11px] uppercase" style={{ color: "var(--ink-3)" }}>
                        {formatEnumLabel(m.kind)} · {m.readOnly ? "Read-Only" : "Read-Write"}
                      </span>
                      <div className="flex items-center gap-2 shrink-0">
                        <StatusBadge tone={m.enabled ? "online" : "muted"}>
                          {m.enabled ? "ACTIVE" : "PAUSED"}
                        </StatusBadge>
                        <Switch
                          checked={m.enabled}
                          disabled={togglingId === `mount:${mountKey}` || busy}
                          ariaLabel={`切换挂载 ${m.name} 启用状态`}
                          onChange={(next) => void toggleMountEnabled(m, next)}
                        />
                      </div>
                    </div>
                    <div className="font-display text-[19px] truncate" style={{ color: "var(--ink)" }}>
                      {m.name}
                    </div>
                    <div
                      className="font-mono-tech text-[12px] break-all rounded-[8px] px-2.5 py-1.5"
                      style={{
                        backgroundColor: "var(--surface-2)",
                        border: "1px solid var(--line)",
                        color: "var(--ink-2)"
                      }}
                    >
                      {m.localMountPath}
                    </div>
                    {m.sourceUriOrUnc && (
                      <div className="font-mono-tech text-[11px] break-all" style={{ color: "var(--ink-3)" }}>
                        ← {m.sourceUriOrUnc}
                      </div>
                    )}
                    {m.pathMappings.length > 0 && (
                      <div className="pt-2.5 flex flex-col gap-1" style={{ borderTop: "1px solid var(--line)" }}>
                        {m.pathMappings.map((pm, i) => (
                          <div key={i} className="font-mono-tech text-[11px] break-all" style={{ color: "var(--ink-3)" }}>
                            [{pm.targetKey}] {pm.hubPrefix} → {pm.targetPrefix}
                          </div>
                        ))}
                      </div>
                    )}
                    <div className="font-mono-tech text-[11px] flex flex-wrap items-center gap-1.5" style={{ color: "var(--ink-3)" }}>
                      <Radio
                        className="w-3 h-3 shrink-0"
                        style={{ color: m.watchEnabled !== false && m.enabled ? "var(--ok)" : "var(--ink-3)" }}
                      />
                      <span>
                        {m.watchEnabled === false
                          ? "即时监听已关闭"
                          : `即时入库 (${m.watchMode === "Polling" || (m.watchMode !== "FileSystemWatcher" && m.kind !== "Local") ? `每 ${m.pollingIntervalSeconds ?? 60}s 轮询` : "实时监听"} · 静默 ${m.ingestQuietPeriodSeconds ?? 15}s)`}
                      </span>
                    </div>
                    <div className="cw-card-footer">
                      <button
                        type="button"
                        onClick={() =>
                          openScopedScanModal({
                            scope: "Mount",
                            mountId: m.mountId,
                            mode: "Incremental"
                          })
                        }
                        className="btn btn--secondary btn-secondary-link py-1.5 px-3 text-[12.5px]"
                        title="仅针对此挂载执行首次增量扫描或按需重建"
                      >
                        <FolderSearch className="w-3.5 h-3.5" /> 扫描
                      </button>
                      <button
                        type="button"
                        onClick={() => setMountDraft({ ...m, plainCredentials: "", clearCredentials: false })}
                        className="btn btn--secondary btn-secondary-link py-1.5 px-3 text-[12.5px]"
                      >
                        <Pencil className="w-3.5 h-3.5" /> 编辑
                      </button>
                      <button
                        type="button"
                        disabled={busy}
                        onClick={() => remove(`/mounts/${m.mountId}`, m.name)}
                        className="btn btn--danger btn-danger-ghost py-1.5 px-3 text-[12.5px] ml-auto"
                      >
                        <Trash2 className="w-3.5 h-3.5" /> 删除
                      </button>
                    </div>
                  </div>
                );
              })}
            </div>

            {mountDraft && (
              <div className="card cw-card grid md:grid-cols-2 gap-4" style={{ borderColor: "var(--line-strong)" }}>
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
                    hint={
                      mountDraft.kind === "Nfs"
                        ? "例如 192.168.1.10:/volume1/Download/Anime"
                        : "例如 //192.168.1.10/Anime"
                    }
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
                      placeholder={
                        mountDraft.encryptedCredentials ? "已加密保存（留空保持不变）" : "username=...,password=..."
                      }
                      value={mountDraft.plainCredentials ?? ""}
                      onChange={(e) =>
                        setMountDraft({ ...mountDraft, plainCredentials: e.target.value, clearCredentials: false })
                      }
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

                <div className="md:col-span-2 pt-3 grid sm:grid-cols-3 gap-3" style={{ borderTop: "1px solid var(--line)" }}>
                  <div className="sm:col-span-3 flex items-center justify-between gap-2">
                    <div>
                      <Eyebrow>REALTIME INGEST · 新入库即时监听</Eyebrow>
                      <p className="text-[12px] mt-0.5" style={{ color: "var(--ink-3)" }}>
                        新文件落地并稳定后自动分析与投射；重扫仅在首次建库或手动重建时使用。
                      </p>
                    </div>
                    <Toggle
                      checked={mountDraft.watchEnabled ?? true}
                      onChange={(v) => setMountDraft({ ...mountDraft, watchEnabled: v })}
                      label="开启实时监听"
                    />
                  </div>
                  {(mountDraft.watchEnabled ?? true) && (
                    <>
                      <Field label="感知方式">
                        <select
                          className="input-cw text-[12.5px]"
                          value={mountDraft.watchMode ?? "Auto"}
                          onChange={(e) => setMountDraft({ ...mountDraft, watchMode: e.target.value as MountWatchMode })}
                        >
                          <option value="Auto">Auto（Local 实时 / NFS·SMB 轻量轮询）</option>
                          <option value="FileSystemWatcher">强制系统实时监听 (inotify)</option>
                          <option value="Polling">强制轻量目录增量轮询</option>
                        </select>
                      </Field>
                      <Field label="写入稳定静默期 (秒)" hint="确保下载/复制完成后再分析">
                        <input
                          type="number"
                          min={2}
                          max={300}
                          className="input-cw font-mono-tech"
                          value={mountDraft.ingestQuietPeriodSeconds ?? 15}
                          onChange={(e) => setMountDraft({ ...mountDraft, ingestQuietPeriodSeconds: Number(e.target.value) || 15 })}
                        />
                      </Field>
                      <Field label="轮询检测间隔 (秒)" hint="仅在 Polling 模式生效">
                        <input
                          type="number"
                          min={10}
                          max={3600}
                          className="input-cw font-mono-tech"
                          value={mountDraft.pollingIntervalSeconds ?? 60}
                          onChange={(e) => setMountDraft({ ...mountDraft, pollingIntervalSeconds: Number(e.target.value) || 60 })}
                        />
                      </Field>
                    </>
                  )}
                </div>

                <div className="md:col-span-2 pt-3" style={{ borderTop: "1px solid var(--line)" }}>
                  <Eyebrow>PATH REMAPPING · 跨容器路径映射</Eyebrow>
                  <p className="text-[12.5px] mt-1" style={{ color: "var(--ink-3)" }}>
                    播放器看到的路径与 TimeNotch 不同时填写前缀映射。目标键可填连接器 ID，或用 * 匹配全部。
                  </p>
                  {mountDraft.pathMappings.map((pm, i) => (
                    <div key={i} className="grid grid-cols-1 sm:grid-cols-[110px_1fr_1fr_auto] gap-2.5 mt-2.5">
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
                        className="btn btn--danger btn-danger-ghost px-2.5"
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
                    className="btn btn--secondary btn-secondary-link text-[12.5px] py-1.5 px-3 mt-2.5"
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
                  <button type="button" onClick={saveMount} disabled={busy} className="btn btn--primary btn-primary">
                    保存挂载
                  </button>
                  <button type="button" onClick={() => setMountDraft(null)} className="btn btn--secondary btn-ghost">
                    取消
                  </button>
                </div>
              </div>
            )}
          </section>
        )}

        {/* Target Connectors */}
        {(activeTab === "all" || activeTab === "connectors") && (
          <section id="section-connectors" className="scroll-mt-[132px] flex flex-col gap-5">
            <div className="flex flex-wrap items-end justify-between gap-4">
              <div>
                <Eyebrow>TARGET CONNECTORS · 差异化策略投射</Eyebrow>
                <h2 className="font-display text-[20px] mt-1" style={{ color: "var(--ink)" }}>
                  播放器连接器
                </h2>
              </div>

              {/* Consolidated "+ 添加连接器" Dropdown */}
              <div ref={addConnMenuRef} className="relative">
                <button
                  type="button"
                  aria-haspopup="menu"
                  aria-expanded={addConnMenuOpen}
                  onClick={() => setAddConnMenuOpen((v) => !v)}
                  className="btn btn--secondary btn-ghost"
                >
                  <Plus className="w-3.5 h-3.5" />
                  添加连接器
                  <ChevronDown
                    className="w-3.5 h-3.5 transition-transform duration-150"
                    style={{ transform: addConnMenuOpen ? "rotate(180deg)" : "rotate(0deg)" }}
                  />
                </button>
                {addConnMenuOpen && (
                  <div
                    role="menu"
                    className="tn-dropdown-menu absolute left-0 sm:left-auto sm:right-0 top-full mt-2 w-[280px] p-1.5"
                  >
                    <div className="px-2.5 py-1.5 font-mono-tech text-[10.5px] uppercase tracking-wider" style={{ color: "var(--ink-3)" }}>
                      选择目标连接器类型
                    </div>
                    {connectorTypes.map((t) => (
                      <button
                        key={t.pluginId}
                        type="button"
                        role="menuitem"
                        onClick={() => {
                          setAddConnMenuOpen(false);
                          setConnDraft({
                            pluginId: t.pluginId,
                            name: t.displayName,
                            enabled: true,
                            autoProjectOnChange: true,
                            policy: defaultPolicy(t.pluginId)
                          });
                        }}
                        className="w-full text-left px-2.5 py-2 rounded-[8px] flex flex-col gap-1 transition-colors cursor-pointer hover:bg-[var(--surface-2)]"
                      >
                        <div className="flex items-center justify-between gap-2">
                          <span className="text-[13px] font-medium" style={{ color: "var(--ink)" }}>
                            {t.displayName}
                          </span>
                          <ProviderBadge pluginId={t.pluginId} />
                        </div>
                        <span className="font-mono-tech text-[10.5px] truncate" style={{ color: "var(--ink-3)" }}>
                          {BUILTIN_CONNECTOR_HINTS[t.pluginId] ?? t.pluginId}
                        </span>
                      </button>
                    ))}
                  </div>
                )}
              </div>
            </div>

            {/* Global Default Delivery Policy Card (Intro/Outro Offsets, Tail Buffer, First Episode Rule) */}
            <div className="card cw-card flex flex-col gap-3.5" style={{ borderColor: globalPolicyOpen ? "var(--line-strong)" : undefined }}>
              <div className="flex flex-wrap items-center justify-between gap-3">
                <div className="min-w-0">
                  <Eyebrow>GLOBAL DELIVERY POLICY · 全局默认下发策略（Intro / Outro Offset）</Eyebrow>
                  <div className="text-[13px] mt-1" style={{ color: "var(--ink-2)" }}>
                    所有播放器默认继承此全局偏移与片尾护栏；仅在单个连接器开启「独立覆写」时采用该播放器自己的配置。
                  </div>
                </div>
                <button
                  type="button"
                  onClick={() => setGlobalPolicyOpen((v) => !v)}
                  className="btn btn--secondary btn-ghost py-1.5 px-3 text-[12.5px] shrink-0"
                >
                  <SlidersHorizontal className="w-3.5 h-3.5" />
                  {globalPolicyOpen ? "收起全局配置" : "编辑全局偏移与策略"}
                </button>
              </div>

              <div className="flex flex-wrap items-center gap-1.5 font-mono-tech text-[11px]">
                {globalPolicy.enabledKinds.map((k) => (
                  <KindChip key={`gp-${k}`} kind={k} size="xs" active />
                ))}
                <Tooltip content={`全局默认偏移：开始 ${globalPolicy.startOffsetSeconds >= 0 ? "+" : ""}${globalPolicy.startOffsetSeconds}s / 结束 ${globalPolicy.endOffsetSeconds >= 0 ? "+" : ""}${globalPolicy.endOffsetSeconds}s`}>
                  <span
                    className="chip-accent tabular-nums cursor-help"
                    style={
                      getPositiveEndOffsetKinds(globalPolicy).length > 0 || globalPolicy.endOffsetSeconds > 1e-6
                        ? {
                            backgroundColor: "var(--warn-soft)",
                            borderColor: "var(--warn-line)",
                            color: "var(--warn-fg)"
                          }
                        : undefined
                    }
                  >
                    GLOBAL OFFSET {globalPolicy.startOffsetSeconds >= 0 ? "+" : ""}
                    {globalPolicy.startOffsetSeconds}s / {globalPolicy.endOffsetSeconds >= 0 ? "+" : ""}
                    {globalPolicy.endOffsetSeconds}s
                    {(getPositiveEndOffsetKinds(globalPolicy).length > 0 || globalPolicy.endOffsetSeconds > 1e-6) && " ⚠"}
                  </span>
                </Tooltip>
                <Tooltip content={`全局片尾护栏：触底时截止于总时长 − ${globalPolicy.outroTailBufferSeconds}s`}>
                  <span className="chip-accent tabular-nums cursor-help">
                    TAIL −{globalPolicy.outroTailBufferSeconds}s
                  </span>
                </Tooltip>
                {globalPolicy.firstEpisodeIntroMode !== "Normal" && (
                  <span className="chip-accent">EP1 {formatEnumLabel(globalPolicy.firstEpisodeIntroMode)}</span>
                )}
                {ALL_KINDS.map((k) => {
                  const ks = globalPolicy.perKindStartOffset?.[k] ?? 0;
                  const ke = globalPolicy.perKindEndOffset?.[k] ?? 0;
                  if (Math.abs(ks) < 1e-6 && Math.abs(ke) < 1e-6) return null;
                  return (
                    <span key={`gpk-${k}`} className="chip-accent chip-accent-active tabular-nums">
                      {k} {ks >= 0 ? "+" : ""}
                      {ks}s/{ke >= 0 ? "+" : ""}
                      {ke}s
                    </span>
                  );
                })}
              </div>

              {globalPolicyOpen && (
                <div className="grid md:grid-cols-2 gap-4 pt-3" style={{ borderTop: "1px solid var(--line)" }}>
                  <div className="md:col-span-2">
                    <Eyebrow>默认下发片段类型</Eyebrow>
                    <div className="flex flex-wrap gap-2 mt-2">
                      {ALL_KINDS.map((k) => {
                        const on = globalPolicyDraft.enabledKinds.includes(k);
                        return (
                          <button
                            key={`gp-kind-${k}`}
                            type="button"
                            className="cursor-pointer"
                            onClick={() =>
                              setGlobalPolicyDraft({
                                ...globalPolicyDraft,
                                enabledKinds: on
                                  ? globalPolicyDraft.enabledKinds.filter((x) => x !== k)
                                  : [...globalPolicyDraft.enabledKinds, k]
                              })
                            }
                          >
                            <KindChip kind={k} active={on} showCheck />
                          </button>
                        );
                      })}
                    </div>
                  </div>

                  <Field label="全局开始偏移（秒）" hint="正数 = 晚一点开始跳过；叠加到全部片段">
                    <input
                      type="number"
                      step="0.1"
                      className="input-cw font-mono-tech"
                      value={globalPolicyDraft.startOffsetSeconds}
                      onChange={(e) =>
                        setGlobalPolicyDraft({
                          ...globalPolicyDraft,
                          startOffsetSeconds: Number(e.target.value) || 0
                        })
                      }
                    />
                  </Field>
                  <Field label="全局结束偏移（秒）" hint="负数 = 提前结束跳过（如 -5 保留最后 5s）；正数会延后并切入正片">
                    <input
                      type="number"
                      step="0.1"
                      className="input-cw font-mono-tech"
                      value={globalPolicyDraft.endOffsetSeconds}
                      onChange={(e) =>
                        setGlobalPolicyDraft({
                          ...globalPolicyDraft,
                          endOffsetSeconds: Number(e.target.value) || 0
                        })
                      }
                    />
                  </Field>
                  <Field label="片尾护栏 Outro Tail Buffer（秒）" hint="片尾 / 预告触底时截止于 总时长 − N 秒">
                    <input
                      type="number"
                      step="0.5"
                      className="input-cw font-mono-tech"
                      value={globalPolicyDraft.outroTailBufferSeconds}
                      onChange={(e) =>
                        setGlobalPolicyDraft({
                          ...globalPolicyDraft,
                          outroTailBufferSeconds: Number(e.target.value) || 0
                        })
                      }
                    />
                  </Field>
                  <Field label="最短片段（秒）" hint="应用偏移后短于此值的片段不下发">
                    <input
                      type="number"
                      step="0.5"
                      className="input-cw font-mono-tech"
                      value={globalPolicyDraft.minDurationSeconds}
                      onChange={(e) =>
                        setGlobalPolicyDraft({
                          ...globalPolicyDraft,
                          minDurationSeconds: Number(e.target.value) || 0
                        })
                      }
                    />
                  </Field>
                  <Field label="第一集片头策略">
                    <select
                      className="input-cw"
                      value={globalPolicyDraft.firstEpisodeIntroMode}
                      onChange={(e) =>
                        setGlobalPolicyDraft({
                          ...globalPolicyDraft,
                          firstEpisodeIntroMode: e.target.value as FirstEpisodeIntroMode
                        })
                      }
                    >
                      <option value="Normal">正常跳过</option>
                      <option value="SuppressSkip">第一集不下发片头</option>
                      <option value="MarkerOnly">仅标记（EDL 强制动作码 2）</option>
                    </select>
                  </Field>

                  <div className="md:col-span-2 pt-2" style={{ borderTop: "1px solid var(--line)" }}>
                    <Eyebrow>分类型独立偏移（Intro / Outro Start &amp; End Offset，叠加在全局偏移之上）</Eyebrow>
                    <div className="grid sm:grid-cols-2 lg:grid-cols-5 gap-2.5 mt-2.5">
                      {ALL_KINDS.map((k) => (
                        <div key={`gpk-in-${k}`} className="cw-card-subtle p-2.5 flex flex-col gap-1.5">
                          <KindChip kind={k} size="xs" active />
                          <div className="grid grid-cols-2 gap-1.5">
                            <input
                              type="number"
                              step="0.1"
                              aria-label={`全局 ${k} 开始偏移`}
                              placeholder="起 0"
                              className="input-cw font-mono-tech text-[12px] px-2 py-1.5"
                              value={globalPolicyDraft.perKindStartOffset?.[k] ?? ""}
                              onChange={(e) => {
                                const raw = e.target.value;
                                const nextMap = { ...(globalPolicyDraft.perKindStartOffset ?? {}) };
                                if (raw === "") delete nextMap[k];
                                else nextMap[k] = Number(raw) || 0;
                                setGlobalPolicyDraft({ ...globalPolicyDraft, perKindStartOffset: nextMap });
                              }}
                            />
                            <input
                              type="number"
                              step="0.1"
                              aria-label={`全局 ${k} 结束偏移`}
                              placeholder="止 0"
                              className="input-cw font-mono-tech text-[12px] px-2 py-1.5"
                              value={globalPolicyDraft.perKindEndOffset?.[k] ?? ""}
                              onChange={(e) => {
                                const raw = e.target.value;
                                const nextMap = { ...(globalPolicyDraft.perKindEndOffset ?? {}) };
                                if (raw === "") delete nextMap[k];
                                else nextMap[k] = Number(raw) || 0;
                                setGlobalPolicyDraft({ ...globalPolicyDraft, perKindEndOffset: nextMap });
                              }}
                            />
                          </div>
                        </div>
                      ))}
                    </div>
                  </div>

                  <PolicyOffsetPreviewAndGuard
                    policy={globalPolicyDraft}
                    onFlipGlobalEndOffset={() =>
                      setGlobalPolicyDraft({
                        ...globalPolicyDraft,
                        endOffsetSeconds: -Math.abs(globalPolicyDraft.endOffsetSeconds)
                      })
                    }
                  />

                  <div className="md:col-span-2 flex flex-wrap gap-2.5 pt-2">
                    <button
                      type="button"
                      disabled={savingGlobalPolicy}
                      onClick={() => void saveGlobalPolicy(false)}
                      className="btn btn--primary btn-primary"
                    >
                      保存全局策略
                    </button>
                    <button
                      type="button"
                      disabled={savingGlobalPolicy}
                      onClick={() => void saveGlobalPolicy(true)}
                      className="btn btn--secondary btn-ghost"
                    >
                      <Send className="w-3.5 h-3.5" />
                      保存并全库重投射
                    </button>
                    <button
                      type="button"
                      onClick={() => {
                        setGlobalPolicyDraft(globalPolicy);
                        setGlobalPolicyOpen(false);
                      }}
                      className="btn btn--secondary btn-ghost"
                    >
                      取消
                    </button>
                  </div>
                </div>
              )}
            </div>

            {connectors.length === 0 && !connDraft && (
              <EmptyState
                title="还没有播放器连接器"
                body="添加 Jellyfin、Silo、Tofa、.edl 或第三方 HTTP 插件连接器。每个目标拥有独立偏移量、首集策略与片尾映射规则。"
              />
            )}

            <div ref={overflowRootRef} className="grid md:grid-cols-2 gap-4">
              {connectors.map((c, idx) => {
                const topAccent =
                  c.pluginId === "connector.jellyfin"
                    ? "#7c3aed"
                    : c.pluginId === "connector.silo"
                      ? "#059669"
                      : c.pluginId === "connector.tofa"
                        ? "#e11d48"
                        : c.pluginId === "connector.edl"
                          ? "#d97706"
                          : "var(--accent)";
                const connKey = c.connectorId ?? c.name;
                const menuOpen = openOverflowId === connKey;
                const effPolicy = resolveEffectivePolicy(c.policy, globalPolicy);
                const isOverride = Boolean(c.policy.overrideGlobalPolicy);
                return (
                  <div
                    key={connKey}
                    data-spotlight="true"
                    style={{ "--i": idx } as React.CSSProperties}
                    className={`card cw-card card--interactive cw-card-interactive tn-stagger flex flex-col gap-3.5 ${
                      !c.enabled ? "card--disabled" : ""
                    } ${menuOpen ? "card--menu-open" : ""}`}
                  >
                    <div className="tn-card-top-bar" style={{ backgroundColor: topAccent }} />

                    <div className="flex items-start justify-between gap-3">
                      <div className="min-w-0">
                        <div className="flex flex-wrap items-center gap-2">
                          <ProviderBadge pluginId={c.pluginId} />
                          <StatusBadge tone={c.enabled ? "online" : "muted"}>
                            {c.enabled ? "ONLINE" : "DISABLED"}
                          </StatusBadge>
                          <span
                            className={`chip-accent text-[10.5px] font-mono-tech ${
                              isOverride ? "chip-accent-active" : ""
                            }`}
                          >
                            {isOverride ? "独立覆写" : "继承全局"}
                          </span>
                        </div>
                        <div className="font-display text-[18px] mt-1.5 truncate" style={{ color: "var(--ink)" }}>
                          {c.name}
                        </div>
                        {c.baseUrl && (
                          <div className="font-mono-tech text-[11.5px] truncate mt-0.5" style={{ color: "var(--ink-3)" }}>
                            {c.baseUrl}
                          </div>
                        )}
                      </div>

                      <div className="shrink-0 pt-0.5">
                        <Switch
                          checked={c.enabled}
                          disabled={togglingId === `conn:${connKey}` || busy}
                          ariaLabel={`切换连接器 ${c.name} 启用状态`}
                          onChange={(next) => void toggleConnectorEnabled(c, next)}
                        />
                      </div>
                    </div>

                    {/* Compact Monospace Policy Chips with Tooltips (showing effective resolved values) */}
                    <div className="flex flex-wrap items-center gap-1.5 font-mono-tech text-[11px]">
                      {effPolicy.enabledKinds.map((k) => (
                        <KindChip key={k} kind={k} size="xs" active />
                      ))}
                      <Tooltip content={`${isOverride ? "播放器独立偏移" : "继承全局偏移"}：开始 ${effPolicy.startOffsetSeconds >= 0 ? "+" : ""}${effPolicy.startOffsetSeconds}s / 结束 ${effPolicy.endOffsetSeconds >= 0 ? "+" : ""}${effPolicy.endOffsetSeconds}s`}>
                        <span className="chip-accent tabular-nums cursor-help">
                          OFFSET {effPolicy.startOffsetSeconds >= 0 ? "+" : ""}
                          {effPolicy.startOffsetSeconds}s / {effPolicy.endOffsetSeconds >= 0 ? "+" : ""}
                          {effPolicy.endOffsetSeconds}s
                        </span>
                      </Tooltip>
                      <Tooltip content={`片尾护栏：片尾/预告触底时截止于总时长 − ${effPolicy.outroTailBufferSeconds}s`}>
                        <span className="chip-accent tabular-nums cursor-help">
                          TAIL −{effPolicy.outroTailBufferSeconds}s
                        </span>
                      </Tooltip>
                      {c.pluginId === "connector.silo" && (
                        <Tooltip content="Silo 片尾映射策略（RemapToRecap 避免触发下一集遮罩）">
                          <span className="chip-accent chip-accent-active cursor-help">
                            {formatEnumLabel(effPolicy.siloCreditsMode)}
                          </span>
                        </Tooltip>
                      )}
                      {effPolicy.firstEpisodeIntroMode !== "Normal" && (
                        <Tooltip content="第一集片头下发策略">
                          <span className="chip-accent cursor-help">
                            EP1 {formatEnumLabel(effPolicy.firstEpisodeIntroMode)}
                          </span>
                        </Tooltip>
                      )}
                      {ALL_KINDS.map((k) => {
                        const ks = effPolicy.perKindStartOffset?.[k] ?? 0;
                        const ke = effPolicy.perKindEndOffset?.[k] ?? 0;
                        if (Math.abs(ks) < 1e-6 && Math.abs(ke) < 1e-6) return null;
                        return (
                          <Tooltip key={`pk-${k}`} content={`${k} 分类型叠加偏移`}>
                            <span className="chip-accent tabular-nums cursor-help">
                              {k} {ks >= 0 ? "+" : ""}
                              {ks}s/{ke >= 0 ? "+" : ""}
                              {ke}s
                            </span>
                          </Tooltip>
                        );
                      })}
                    </div>

                    <div className="cw-card-footer">
                      <ActionButton
                        disabled={busy || !c.connectorId}
                        className="btn btn--secondary btn-secondary-link py-1.5 px-3 text-[12.5px]"
                        successText="已连通"
                        errorText="连接失败"
                        onAction={() => testConnector(c.connectorId!)}
                      >
                        <span className="inline-flex items-center gap-1.5">
                          <PlugZap className="w-3.5 h-3.5" /> 测试连接
                        </span>
                      </ActionButton>

                      <div className="flex items-center gap-1.5">
                        <Tooltip content="回读对账与漂移修复">
                          <button
                            type="button"
                            disabled={busy}
                            aria-label={`对账 ${c.name}`}
                            className="btn btn--secondary btn-ghost text-xs py-1.5 px-2.5"
                            onClick={() =>
                              setReconcileTarget({
                                connectorId: c.connectorId!,
                                name: c.name,
                                pluginId: c.pluginId
                              })
                            }
                          >
                            对账
                          </button>
                        </Tooltip>
                        <Tooltip content="拉取种子（存量片段逆向导入）">
                          <button
                            type="button"
                            disabled={busy}
                            aria-label={`从 ${c.name} 拉取种子`}
                            className="btn btn--icon"
                            onClick={() =>
                              setPullTarget({
                                connectorId: c.connectorId!,
                                name: c.name,
                                pluginId: c.pluginId
                              })
                            }
                          >
                            <Download className="w-3.5 h-3.5" />
                          </button>
                        </Tooltip>

                        <Tooltip content="投射流水与排错">
                          <button
                            type="button"
                            aria-label={`查看 ${c.name} 投射流水`}
                            className="btn btn--icon"
                            onClick={() => {
                              setJournalConnectorId(c.connectorId ?? "");
                              setJournalOpen(true);
                            }}
                          >
                            <History className="w-3.5 h-3.5" />
                          </button>
                        </Tooltip>

                        <Tooltip content="编辑连接器与下发偏移策略">
                          <button
                            type="button"
                            aria-label={`编辑 ${c.name} 策略`}
                            className="btn btn--secondary btn-ghost py-1.5 px-2.5 text-[12px] inline-flex items-center gap-1.5"
                            onClick={() =>
                              setConnDraft({
                                ...c,
                                policy: {
                                  ...c.policy,
                                  overrideGlobalPolicy: Boolean(c.policy.overrideGlobalPolicy),
                                  perKindStartOffset: c.policy.perKindStartOffset ?? {},
                                  perKindEndOffset: c.policy.perKindEndOffset ?? {}
                                },
                                plainAuthSecret: "",
                                clearAuthSecret: false
                              })
                            }
                          >
                            <SlidersHorizontal className="w-3.5 h-3.5" />
                            <span>策略</span>
                          </button>
                        </Tooltip>
                      </div>

                      {/* Overflow "⋯" Menu */}
                      <div className="relative ml-auto">
                        <button
                          type="button"
                          aria-label={`${c.name} 更多操作`}
                          aria-haspopup="menu"
                          aria-expanded={menuOpen}
                          className="btn btn--icon"
                          onClick={() => setOpenOverflowId((cur) => (cur === connKey ? null : connKey))}
                        >
                          <MoreHorizontal className="w-4 h-4" />
                        </button>
                        {menuOpen && (
                          <div
                            role="menu"
                            className="tn-dropdown-menu absolute right-0 bottom-full mb-2 w-[176px] p-1.5"
                          >
                            <button
                              type="button"
                              role="menuitem"
                              onClick={() => {
                                setOpenOverflowId(null);
                                setConnDraft({
                                  ...c,
                                  policy: {
                                    ...c.policy,
                                    perKindStartOffset: c.policy.perKindStartOffset ?? {},
                                    perKindEndOffset: c.policy.perKindEndOffset ?? {}
                                  },
                                  plainAuthSecret: "",
                                  clearAuthSecret: false
                                });
                              }}
                              className="w-full text-left px-2.5 py-1.5 rounded-[8px] text-[12.5px] flex items-center gap-2 cursor-pointer hover:bg-[var(--surface-2)]"
                              style={{ color: "var(--ink)" }}
                            >
                              <SlidersHorizontal className="w-3.5 h-3.5" style={{ color: "var(--ink-3)" }} />
                              编辑策略
                            </button>
                            <button
                              type="button"
                              role="menuitem"
                              disabled={busy}
                              onClick={() => void remove(`/connectors/${c.connectorId}`, c.name)}
                              className="w-full text-left px-2.5 py-1.5 rounded-[8px] text-[12.5px] flex items-center gap-2 cursor-pointer hover:bg-[var(--danger-soft)]"
                              style={{ color: "var(--danger-fg)" }}
                            >
                              <Trash2 className="w-3.5 h-3.5" />
                              删除连接器
                            </button>
                          </div>
                        )}
                      </div>
                    </div>
                  </div>
                );
              })}
            </div>

            {connDraft && (
              <div className="card cw-card grid md:grid-cols-2 gap-4" style={{ borderColor: "var(--line-strong)" }}>
                <div className="md:col-span-2 flex items-center justify-between gap-3">
                  <div>
                    <ProviderBadge pluginId={connDraft.pluginId} />
                    <div className="text-[12.5px] mt-1.5" style={{ color: "var(--ink-3)" }}>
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
                        placeholder={
                          connDraft.encryptedAuthSecret ? "已加密保存（留空保持不变）" : "粘贴 API Key / Bearer Token"
                        }
                        value={connDraft.plainAuthSecret ?? ""}
                        onChange={(e) =>
                          setConnDraft({ ...connDraft, plainAuthSecret: e.target.value, clearAuthSecret: false })
                        }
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

                <div className="md:col-span-2 pt-3 flex flex-col gap-3" style={{ borderTop: "1px solid var(--line)" }}>
                  <div className="flex flex-wrap items-center justify-between gap-3">
                    <Eyebrow>DELIVERY POLICY · 下发偏移与护栏策略</Eyebrow>
                    <Toggle
                      checked={Boolean(connDraft.policy.overrideGlobalPolicy)}
                      onChange={(v) => {
                        if (v && !connDraft.policy.overrideGlobalPolicy) {
                          setConnDraft({
                            ...connDraft,
                            policy: {
                              ...globalPolicy,
                              overrideGlobalPolicy: true,
                              siloCreditsMode: connDraft.policy.siloCreditsMode,
                              edlActionCode: connDraft.policy.edlActionCode,
                              perKindStartOffset: { ...(globalPolicy.perKindStartOffset ?? {}) },
                              perKindEndOffset: { ...(globalPolicy.perKindEndOffset ?? {}) }
                            }
                          });
                        } else {
                          setConnDraft({
                            ...connDraft,
                            policy: { ...connDraft.policy, overrideGlobalPolicy: v }
                          });
                        }
                      }}
                      label="开启本播放器独立覆写"
                    />
                  </div>

                  {!connDraft.policy.overrideGlobalPolicy ? (
                    <Notice tone="info">
                      当前自动继承<strong>全局默认下发策略</strong>（偏移{" "}
                      {globalPolicy.startOffsetSeconds >= 0 ? "+" : ""}
                      {globalPolicy.startOffsetSeconds}s / {globalPolicy.endOffsetSeconds >= 0 ? "+" : ""}
                      {globalPolicy.endOffsetSeconds}s，片尾护栏 −{globalPolicy.outroTailBufferSeconds}s）。如需为本播放器单独定制偏移或片段类型，请打开上方「开启本播放器独立覆写」。
                    </Notice>
                  ) : (
                    <div className="flex flex-wrap gap-2">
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
                            <KindChip kind={k} active={on} showCheck />
                          </button>
                        );
                      })}
                    </div>
                  )}
                </div>

                {Boolean(connDraft.policy.overrideGlobalPolicy) && (
                  <>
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
                    <Field label="结束偏移（秒）" hint="负数 = 提前结束跳过（如 -5 保留最后 5s）；正数会延后并切入正片">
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
                    <div className="md:col-span-2 pt-3" style={{ borderTop: "1px solid var(--line)" }}>
                      <Eyebrow>PER-KIND OFFSETS · 分类型独立偏移微调（可选，叠加在全局偏移之上）</Eyebrow>
                      <div className="grid sm:grid-cols-2 lg:grid-cols-5 gap-2.5 mt-2.5">
                        {ALL_KINDS.map((k) => (
                          <div key={k} className="cw-card-subtle p-2.5 flex flex-col gap-1.5">
                            <KindChip kind={k} size="xs" active />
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
                    <PolicyOffsetPreviewAndGuard
                      policy={connDraft.policy}
                      onFlipGlobalEndOffset={() =>
                        setConnDraft({
                          ...connDraft,
                          policy: {
                            ...connDraft.policy,
                            endOffsetSeconds: -Math.abs(connDraft.policy.endOffsetSeconds)
                          }
                        })
                      }
                    />
                  </>
                )}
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
                  <button type="button" onClick={saveConnector} disabled={busy} className="btn btn--primary btn-primary">
                    保存连接器
                  </button>
                  <button type="button" onClick={() => setConnDraft(null)} className="btn btn--secondary btn-ghost">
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
          onDraftOpenChange={setNotifDraftOpen}
        />
      </div>

      <PullSeedsModal
        connector={pullTarget}
        onClose={() => setPullTarget(null)}
        onStarted={(job) => {
          setMsg({
            tone: "ok",
            text: `已提交「${job.label}」后台任务（#${job.jobId}），可在顶部实时进度条查看导入结果。`
          });
          pushToast(`已提交「${job.label}」(#${job.jobId})`, "ok");
        }}
      />

      <ReconcileModal
        connector={reconcileTarget}
        onClose={() => setReconcileTarget(null)}
      />

      <ProjectionJournalDrawer
        open={journalOpen}
        onClose={() => setJournalOpen(false)}
        initialConnectorId={journalConnectorId}
      />
    </div>
  );
}
