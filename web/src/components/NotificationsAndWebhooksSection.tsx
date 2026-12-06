"use client";

import React, { useEffect, useRef, useState } from "react";
import { Bell, ChevronDown, Pencil, Play, Plus, Radio, RefreshCw, Send, Trash2 } from "lucide-react";
import {
  apiFetch,
  formatEnumLabel,
  NotificationChannelDto,
  NotificationChannelKind,
  WebhookQueueResponse
} from "@/lib/api";
import {
  ActionButton,
  CopyButton,
  EmptyState,
  Eyebrow,
  Field,
  StatusBadge,
  Switch,
  Toggle,
  Tooltip
} from "@/components/ui";
import { useToast } from "@/components/ToastProvider";

const CHANNEL_KINDS: Array<{
  kind: NotificationChannelKind;
  label: string;
  placeholder: string;
  tokenHint: string;
  accent: string;
}> = [
  {
    kind: "Gotify",
    label: "Gotify",
    placeholder: "https://gotify.example.com",
    tokenHint: "Gotify Application Token（将经 X-Gotify-Key 发送并 AES-GCM 加密保存）",
    accent: "#06b6d4"
  },
  {
    kind: "Discord",
    label: "Discord Webhook",
    placeholder: "https://discord.com/api/webhooks/...",
    tokenHint: "Discord Webhook URL 已内置凭据，Token 可留空",
    accent: "#6366f1"
  },
  {
    kind: "GenericWebhook",
    label: "通用 Webhook",
    placeholder: "https://hooks.example.com/timenotch",
    tokenHint: "可选 Bearer Token（将放入 Authorization: Bearer 头）",
    accent: "#059669"
  }
];

const WEBHOOK_SOURCES: Array<{
  source: string;
  label: string;
  desc: string;
  samplePayload: Record<string, unknown>;
}> = [
  {
    source: "jellyfin",
    label: "Jellyfin Webhook 插件",
    desc: "订阅 ItemAdded 事件，新剧入库自动静默防抖后分析",
    samplePayload: { NotificationType: "ItemAdded", ItemPath: "/media/anime/Demo/S01E01.mkv" }
  },
  {
    source: "sonarr",
    label: "Sonarr / Radarr",
    desc: "在 Connect → Webhook 勾选 On Download / On Upgrade",
    samplePayload: { eventType: "Download", episodeFile: { path: "/media/anime/Demo/S01E01.mkv" } }
  },
  {
    source: "tmm",
    label: "tinyMediaManager",
    desc: "刮削生成 tvshow.nfo 与单集 NFO 后触发分析",
    samplePayload: { event: "MetadataUpdated", path: "/media/anime/Demo/tvshow.nfo" }
  },
  {
    source: "generic",
    label: "通用 HTTP POST 触发器",
    desc: "适用于自定义脚本、rclone、qBittorrent 完成钩子",
    samplePayload: { event: "ManualWebhookTest", path: "/media/anime/Demo/S01E01.mkv" }
  }
];

const emptyChannel = (kind: NotificationChannelKind = "Gotify"): NotificationChannelDto => ({
  name: kind === "Gotify" ? "自托管 Gotify" : kind === "Discord" ? "Discord 通知" : "通用 Webhook",
  kind,
  endpointUrl: "",
  plainToken: "",
  clearToken: false,
  enabled: true,
  notifyOnScanComplete: true,
  notifyOnConflicts: true,
  notifyOnProjectionError: true,
  notifyOnRegistryPush: true
});

function CountdownRing({
  readyAtUtc,
  windowSeconds,
  nowMs
}: {
  readyAtUtc: string;
  windowSeconds: number;
  nowMs: number;
}) {
  const total = Math.max(1, windowSeconds);
  const targetMs = Date.parse(readyAtUtc);
  const remainingSec = Number.isFinite(targetMs) ? Math.max(0, Math.ceil((targetMs - nowMs) / 1000)) : 0;
  const fraction = Math.max(0, Math.min(1, remainingSec / total));
  const radius = 15;
  const circumference = 2 * Math.PI * radius;
  const dashOffset = circumference * (1 - fraction);

  return (
    <div
      className="relative w-10 h-10 shrink-0 flex items-center justify-center"
      title={`距自动调度剩余 ${remainingSec} 秒`}
      aria-label={`静默倒计时剩余 ${remainingSec} 秒`}
    >
      <svg width="40" height="40" viewBox="0 0 40 40" className="-rotate-90" aria-hidden="true">
        <circle
          cx="20"
          cy="20"
          r={radius}
          fill="none"
          stroke="rgba(255,255,255,0.12)"
          strokeWidth="2.5"
        />
        <circle
          cx="20"
          cy="20"
          r={radius}
          fill="none"
          stroke="var(--accent)"
          strokeWidth="2.5"
          strokeLinecap="round"
          strokeDasharray={circumference}
          strokeDashoffset={dashOffset}
          style={{ transition: "stroke-dashoffset 0.85s linear" }}
        />
      </svg>
      <span className="absolute font-mono-tech text-[10.5px] font-semibold text-slate-100 tabular-nums">
        {remainingSec}s
      </span>
    </div>
  );
}

function RadarEmptyIllustration() {
  return (
    <svg width="72" height="72" viewBox="0 0 72 72" fill="none" aria-hidden="true" className="mx-auto mb-3 opacity-85">
      <circle cx="36" cy="36" r="30" stroke="rgba(255,255,255,0.12)" strokeWidth="1" strokeDasharray="3 3" />
      <circle cx="36" cy="36" r="20" stroke="rgba(255,255,255,0.16)" strokeWidth="1" />
      <circle cx="36" cy="36" r="10" stroke="var(--accent)" strokeOpacity="0.45" strokeWidth="1" />
      <path d="M36 6V14M36 58V66M6 36H14M58 36H66" stroke="rgba(255,255,255,0.18)" strokeWidth="1.2" strokeLinecap="round" />
      <path
        d="M36 36L54 22"
        stroke="var(--accent)"
        strokeWidth="1.6"
        strokeLinecap="round"
      />
      <circle cx="36" cy="36" r="3" fill="var(--accent)" />
      <circle cx="51" cy="24" r="2" fill="var(--ok)" />
    </svg>
  );
}

export function NotificationsAndWebhooksSection({
  showNotifications,
  showWebhooks,
  notifications,
  webhookQueue,
  onRefresh,
  onMessage,
  onDraftOpenChange
}: {
  showNotifications: boolean;
  showWebhooks: boolean;
  notifications: NotificationChannelDto[];
  webhookQueue: WebhookQueueResponse | null;
  onRefresh: () => Promise<void>;
  onMessage: (m: { tone: "ok" | "error" | "info"; text: string }) => void;
  onDraftOpenChange?: (open: boolean) => void;
}) {
  const { pushToast } = useToast();
  const [draft, setDraft] = useState<NotificationChannelDto | null>(null);
  const [busy, setBusy] = useState(false);
  const [togglingId, setTogglingId] = useState<string | null>(null);
  const [addMenuOpen, setAddMenuOpen] = useState(false);
  const [origin, setOrigin] = useState("http://localhost:5180");
  const [nowMs, setNowMs] = useState<number>(() => Date.now());
  const addMenuRef = useRef<HTMLDivElement | null>(null);

  useEffect(() => {
    onDraftOpenChange?.(Boolean(draft));
  }, [draft, onDraftOpenChange]);

  useEffect(() => {
    if (typeof window !== "undefined") {
      setOrigin(window.location.origin);
    }
  }, []);

  useEffect(() => {
    if (!addMenuOpen) return;
    const onDown = (e: MouseEvent) => {
      if (addMenuRef.current && !addMenuRef.current.contains(e.target as Node)) {
        setAddMenuOpen(false);
      }
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") setAddMenuOpen(false);
    };
    document.addEventListener("mousedown", onDown);
    window.addEventListener("keydown", onKey);
    return () => {
      document.removeEventListener("mousedown", onDown);
      window.removeEventListener("keydown", onKey);
    };
  }, [addMenuOpen]);

  const queueItemCount = webhookQueue?.items.length ?? 0;

  useEffect(() => {
    if (queueItemCount === 0) return;
    setNowMs(Date.now());
    const id = window.setInterval(() => {
      setNowMs(Date.now());
    }, 1000);
    return () => window.clearInterval(id);
  }, [queueItemCount]);

  async function saveChannel() {
    if (!draft) return;
    if (!draft.name.trim() || !draft.endpointUrl.trim()) {
      onMessage({ tone: "error", text: "请填写通知通道名称与目标 URL。" });
      return;
    }
    setBusy(true);
    try {
      await apiFetch("/notifications", {
        method: "POST",
        body: JSON.stringify(draft)
      });
      setDraft(null);
      onMessage({ tone: "ok", text: "通知通道已保存，密钥已通过 AES-GCM 加密存储。" });
      pushToast("通知通道已保存", "ok");
      await onRefresh();
    } catch (e) {
      onMessage({ tone: "error", text: e instanceof Error ? e.message : "保存通知通道失败" });
    } finally {
      setBusy(false);
    }
  }

  async function toggleChannelEnabled(ch: NotificationChannelDto, nextEnabled: boolean) {
    const id = ch.channelId ?? ch.name;
    setTogglingId(id);
    try {
      await apiFetch("/notifications", {
        method: "POST",
        body: JSON.stringify({
          ...ch,
          enabled: nextEnabled,
          plainToken: "",
          clearToken: false
        })
      });
      pushToast(nextEnabled ? `已恢复通知通道「${ch.name}」` : `已暂停通知通道「${ch.name}」`, "ok");
      await onRefresh();
    } catch (e) {
      const errText = e instanceof Error ? e.message : "切换通知通道状态失败";
      onMessage({ tone: "error", text: errText });
      pushToast(errText, "error");
    } finally {
      setTogglingId(null);
    }
  }

  async function testChannel(ch: NotificationChannelDto): Promise<boolean> {
    if (!ch.channelId) return false;
    try {
      const r = await apiFetch<{ sent: boolean; message: string }>(`/notifications/${ch.channelId}/test`, {
        method: "POST"
      });
      onMessage({ tone: r.sent ? "ok" : "error", text: r.message });
      pushToast(r.message, r.sent ? "ok" : "error");
      return r.sent;
    } catch (e) {
      const errText = e instanceof Error ? e.message : "测试通知发送失败";
      onMessage({ tone: "error", text: errText });
      pushToast(errText, "error");
      return false;
    }
  }

  async function deleteChannel(ch: NotificationChannelDto) {
    if (!ch.channelId) return;
    if (!window.confirm(`确定删除通知通道「${ch.name}」吗？`)) return;
    setBusy(true);
    try {
      await apiFetch(`/notifications/${ch.channelId}`, { method: "DELETE" });
      onMessage({ tone: "ok", text: `已删除通知通道「${ch.name}」。` });
      pushToast(`已删除通知通道「${ch.name}」`, "ok");
      await onRefresh();
    } catch (e) {
      const errText = e instanceof Error ? e.message : "删除通知通道失败";
      onMessage({ tone: "error", text: errText });
      pushToast(errText, "error");
    } finally {
      setBusy(false);
    }
  }

  async function sendTestWebhook(source: string, payload: Record<string, unknown>): Promise<boolean> {
    try {
      const res = await apiFetch<{ key: string; readyAtUtc: string; quietPeriodSeconds: number }>(
        `/webhooks/${source}`,
        {
          method: "POST",
          body: JSON.stringify(payload)
        }
      );
      const text = `已模拟入队 ${source} Webhook（防抖键 ${res.key}），将在 ${res.quietPeriodSeconds}s 静默期后自动调度扫描。`;
      onMessage({ tone: "ok", text });
      pushToast(`已入队 ${source} Webhook（${res.quietPeriodSeconds}s 静默防抖）`, "ok");
      await onRefresh();
      return true;
    } catch (e) {
      const errText = e instanceof Error ? e.message : "模拟 Webhook 失败";
      onMessage({ tone: "error", text: errText });
      pushToast(errText, "error");
      return false;
    }
  }

  const activeKindMeta = CHANNEL_KINDS.find((k) => k.kind === (draft?.kind ?? "Gotify")) ?? CHANNEL_KINDS[0];

  return (
    <>
      {showNotifications && (
        <section id="section-notifications" className="scroll-mt-[132px] flex flex-col gap-5">
          <div className="flex flex-wrap items-end justify-between gap-4">
            <div>
              <Eyebrow>NOTIFICATIONS · 多通道脱敏事件通知</Eyebrow>
              <h2 className="font-display text-[20px] mt-1" style={{ color: "var(--ink)" }}>
                通知通道
              </h2>
            </div>

            {/* Consolidated "+ 添加通道" Dropdown */}
            <div ref={addMenuRef} className="relative">
              <button
                type="button"
                aria-haspopup="menu"
                aria-expanded={addMenuOpen}
                onClick={() => setAddMenuOpen((v) => !v)}
                className="btn btn--secondary btn-ghost"
              >
                <Plus className="w-3.5 h-3.5" />
                添加通道
                <ChevronDown
                  className="w-3.5 h-3.5 transition-transform duration-150"
                  style={{ transform: addMenuOpen ? "rotate(180deg)" : "rotate(0deg)" }}
                />
              </button>
              {addMenuOpen && (
                <div
                  role="menu"
                  className="tn-dropdown-menu absolute left-0 sm:left-auto sm:right-0 top-full mt-2 w-[264px] p-1.5"
                >
                  <div className="px-2.5 py-1.5 font-mono-tech text-[10.5px] uppercase tracking-wider" style={{ color: "var(--ink-3)" }}>
                    选择通知通道类型
                  </div>
                  {CHANNEL_KINDS.map((k) => (
                    <button
                      key={k.kind}
                      type="button"
                      role="menuitem"
                      onClick={() => {
                        setAddMenuOpen(false);
                        setDraft(emptyChannel(k.kind));
                      }}
                      className="w-full text-left px-2.5 py-2 rounded-[8px] flex flex-col gap-0.5 transition-colors cursor-pointer hover:bg-[var(--surface-2)]"
                    >
                      <div className="flex items-center gap-2">
                        <span className="w-2 h-2 rounded-full shrink-0" style={{ backgroundColor: k.accent }} />
                        <span className="text-[13px] font-medium" style={{ color: "var(--ink)" }}>
                          {k.label}
                        </span>
                      </div>
                      <span className="font-mono-tech text-[10.5px] pl-4 truncate" style={{ color: "var(--ink-3)" }}>
                        {k.placeholder}
                      </span>
                    </button>
                  ))}
                </div>
              )}
            </div>
          </div>

          {notifications.length === 0 && !draft && (
            <EmptyState
              title="还没有配置通知通道"
              body="可接入自托管 Gotify、Discord Webhook 或通用 HTTP 回调。消息正文严格脱敏，仅含剧集名、计数与状态摘要，绝不泄露本地路径或凭据。"
            />
          )}

          <div className="grid md:grid-cols-2 xl:grid-cols-3 gap-4">
            {notifications.map((ch, idx) => {
              const meta = CHANNEL_KINDS.find((k) => k.kind === ch.kind) ?? CHANNEL_KINDS[2];
              const chKey = ch.channelId ?? ch.name;
              const toggling = togglingId === chKey;
              return (
                <div
                  key={chKey}
                  data-spotlight="true"
                  style={{ "--i": idx } as React.CSSProperties}
                  className={`card cw-card card--interactive cw-card-interactive tn-stagger flex flex-col gap-3 ${
                    !ch.enabled ? "card--disabled" : ""
                  }`}
                >
                  <div className="tn-card-top-bar" style={{ backgroundColor: meta.accent }} />
                  <div className="flex items-center justify-between gap-2">
                    <div className="flex items-center gap-2 min-w-0">
                      <span className="chip-accent font-mono-tech text-[11px]">{formatEnumLabel(ch.kind)}</span>
                      <StatusBadge tone={ch.enabled ? "online" : "muted"}>
                        {ch.enabled ? "ACTIVE" : "PAUSED"}
                      </StatusBadge>
                    </div>
                    <Switch
                      checked={ch.enabled}
                      disabled={toggling || busy}
                      ariaLabel={`切换通知通道 ${ch.name} 启用状态`}
                      onChange={(next) => void toggleChannelEnabled(ch, next)}
                    />
                  </div>
                  <div className="font-display text-[18px] truncate" style={{ color: "var(--ink)" }}>
                    {ch.name}
                  </div>
                  <div className="font-mono-tech text-[11.5px] break-all" style={{ color: "var(--ink-3)" }}>
                    {ch.endpointUrl}
                  </div>
                  <div className="flex flex-wrap gap-1.5 font-mono-tech text-[11px]">
                    {ch.notifyOnScanComplete && <span className="chip-accent chip-accent-active">扫描完成</span>}
                    {ch.notifyOnConflicts && <span className="chip-accent chip-accent-active">冲突告警</span>}
                    {ch.notifyOnProjectionError && <span className="chip-accent chip-accent-active">投射失败</span>}
                    {ch.notifyOnRegistryPush && <span className="chip-accent chip-accent-active">中央库推送</span>}
                  </div>
                  <div className="cw-card-footer">
                    {!ch.enabled && (
                      <button
                        type="button"
                        disabled={toggling || busy}
                        onClick={() => void toggleChannelEnabled(ch, true)}
                        className="btn btn--primary btn-primary py-1.5 px-3 text-[12px]"
                      >
                        <Play className="w-3 h-3" /> 恢复
                      </button>
                    )}
                    <ActionButton
                      disabled={busy || !ch.channelId}
                      onAction={() => testChannel(ch)}
                      successText="已发送"
                      errorText="发送失败"
                      className="btn btn--secondary btn-secondary-link py-1.5 px-3 text-[12.5px]"
                    >
                      <span className="inline-flex items-center gap-1.5">
                        <Bell className="w-3.5 h-3.5" /> 测试发送
                      </span>
                    </ActionButton>
                    <div className="flex items-center gap-1.5 ml-auto">
                      <Tooltip content="编辑通道">
                        <button
                          type="button"
                          aria-label={`编辑通知通道 ${ch.name}`}
                          onClick={() => setDraft({ ...ch, plainToken: "", clearToken: false })}
                          className="btn btn--icon"
                        >
                          <Pencil className="w-3.5 h-3.5" />
                        </button>
                      </Tooltip>
                      <Tooltip content="删除通道">
                        <button
                          type="button"
                          disabled={busy}
                          aria-label={`删除通知通道 ${ch.name}`}
                          onClick={() => void deleteChannel(ch)}
                          className="btn btn--icon hover:!text-[var(--danger-fg)] hover:!border-[var(--danger-line)]"
                        >
                          <Trash2 className="w-3.5 h-3.5" />
                        </button>
                      </Tooltip>
                    </div>
                  </div>
                </div>
              );
            })}
          </div>

          {draft && (
            <div className="card cw-card grid md:grid-cols-2 gap-4" style={{ borderColor: "var(--line-strong)" }}>
              <Field label="通道名称">
                <input
                  className="input-cw"
                  value={draft.name}
                  onChange={(e) => setDraft({ ...draft, name: e.target.value })}
                  placeholder="例如：家庭 Gotify 推送"
                />
              </Field>
              <Field label="通道类型">
                <select
                  className="input-cw"
                  value={draft.kind}
                  onChange={(e) => setDraft({ ...draft, kind: e.target.value as NotificationChannelKind })}
                >
                  {CHANNEL_KINDS.map((k) => (
                    <option key={k.kind} value={k.kind}>
                      {k.label}
                    </option>
                  ))}
                </select>
              </Field>
              <Field label="目标 Endpoint URL">
                <input
                  className="input-cw font-mono-tech"
                  value={draft.endpointUrl}
                  onChange={(e) => setDraft({ ...draft, endpointUrl: e.target.value })}
                  placeholder={activeKindMeta.placeholder}
                />
              </Field>
              <Field
                label="访问令牌 / Token（可选）"
                hint={draft.encryptedToken ? "已加密保存；留空保持不变，或输入新值覆盖" : activeKindMeta.tokenHint}
              >
                <input
                  type="password"
                  className="input-cw font-mono-tech"
                  value={draft.plainToken ?? ""}
                  placeholder={draft.encryptedToken ? "已加密保存（留空保持不变）" : "粘贴 App Token / Bearer Token"}
                  onChange={(e) => setDraft({ ...draft, plainToken: e.target.value, clearToken: false })}
                />
              </Field>

              <div className="md:col-span-2 pt-3" style={{ borderTop: "1px solid var(--line)" }}>
                <Eyebrow>SUBSCRIBED EVENTS · 订阅事件</Eyebrow>
                <div className="flex flex-wrap gap-5 mt-3">
                  <Toggle
                    checked={draft.notifyOnScanComplete}
                    onChange={(v) => setDraft({ ...draft, notifyOnScanComplete: v })}
                    label="扫描分析完成"
                  />
                  <Toggle
                    checked={draft.notifyOnConflicts}
                    onChange={(v) => setDraft({ ...draft, notifyOnConflicts: v })}
                    label="发现片段冲突"
                  />
                  <Toggle
                    checked={draft.notifyOnProjectionError}
                    onChange={(v) => setDraft({ ...draft, notifyOnProjectionError: v })}
                    label="多端投射失败"
                  />
                  <Toggle
                    checked={draft.notifyOnRegistryPush}
                    onChange={(v) => setDraft({ ...draft, notifyOnRegistryPush: v })}
                    label="Git 中央库推送完成"
                  />
                </div>
              </div>

              <div className="md:col-span-2 flex flex-wrap gap-6 pt-1">
                <Toggle
                  checked={draft.enabled}
                  onChange={(v) => setDraft({ ...draft, enabled: v })}
                  label="启用该通知通道"
                />
                {draft.encryptedToken && (
                  <Toggle
                    checked={Boolean(draft.clearToken)}
                    onChange={(v) => setDraft({ ...draft, clearToken: v, plainToken: "" })}
                    label="清除已保存 Token"
                  />
                )}
              </div>

              <div className="md:col-span-2 flex gap-3 pt-2">
                <button type="button" onClick={saveChannel} disabled={busy} className="btn btn--primary btn-primary">
                  保存通知通道
                </button>
                <button type="button" onClick={() => setDraft(null)} className="btn btn--secondary btn-ghost">
                  取消
                </button>
              </div>
            </div>
          )}
        </section>
      )}

      {showWebhooks && (
        <section id="section-webhooks" className="scroll-mt-[132px] flex flex-col gap-5">
          <div className="flex flex-wrap items-end justify-between gap-4">
            <div>
              <Eyebrow>INBOUND WEBHOOKS · 静默期防抖触发器</Eyebrow>
              <h2 className="font-display text-[20px] mt-1" style={{ color: "var(--ink)" }}>
                Webhook 接入地址与静默队列
              </h2>
            </div>
            <button
              type="button"
              onClick={() => void onRefresh()}
              disabled={busy}
              className="btn btn--secondary btn-ghost"
            >
              <RefreshCw className={`w-3.5 h-3.5 ${busy ? "animate-spin" : ""}`} /> 刷新队列状态
            </button>
          </div>

          <div className="grid lg:grid-cols-[1.25fr_1fr] gap-5 items-start">
            {/* Webhook URL Generator */}
            <div className="card cw-card flex flex-col gap-3.5">
              <Eyebrow>ENDPOINT GENERATOR · 一键复制 Webhook 地址</Eyebrow>
              <p className="text-[13px]" style={{ color: "var(--ink-2)" }}>
                入站事件会自动进入 <strong className="tabular-nums">{webhookQueue?.quietPeriodSeconds ?? 60} 秒</strong>{" "}
                静默防抖队列，等待 MKV、.nfo 与 .ass 字幕全部落盘后再并批调度分析。
              </p>
              <div className="tn-divide-y">
                {WEBHOOK_SOURCES.map((w) => {
                  const fullUrl = `${origin}/api/v1/webhooks/${w.source}`;
                  return (
                    <div key={w.source} className="py-3.5 first:pt-1 last:pb-1 flex flex-col gap-2">
                      <div className="flex flex-wrap items-center justify-between gap-2">
                        <div>
                          <div className="text-[14.5px] font-medium" style={{ color: "var(--ink)" }}>
                            {w.label}
                          </div>
                          <div className="text-[12px]" style={{ color: "var(--ink-3)" }}>
                            {w.desc}
                          </div>
                        </div>
                        <ActionButton
                          disabled={busy}
                          onAction={() => sendTestWebhook(w.source, w.samplePayload)}
                          successText="已入队"
                          errorText="触发失败"
                          className="btn btn--secondary btn-secondary-link py-1 px-2.5 text-[11.5px]"
                        >
                          <span className="inline-flex items-center gap-1.5">
                            <Send className="w-3 h-3" /> 模拟触发
                          </span>
                        </ActionButton>
                      </div>
                      <div
                        className="flex items-center justify-between gap-2 pl-3 pr-1.5 py-1.5 rounded-[10px]"
                        style={{
                          backgroundColor: "var(--surface-2)",
                          border: "1px solid var(--line)"
                        }}
                      >
                        <code
                          className="font-mono-tech text-[11.5px] break-all min-w-0"
                          style={{ color: "var(--ink)" }}
                        >
                          <span style={{ color: "var(--accent-text)" }}>POST</span> {fullUrl}
                        </code>
                        <CopyButton
                          value={fullUrl}
                          toastMessage={`已复制 ${w.label} Webhook 地址`}
                          size="xs"
                          className="btn btn--icon shrink-0 !w-7 !h-7"
                        />
                      </div>
                    </div>
                  );
                })}
              </div>
            </div>

            {/* Live Quiet-Period Queue Console (compressed to content height, sticky on desktop) */}
            <div className="cw-console self-start lg:sticky lg:top-[132px] flex flex-col gap-3">
              <div className="flex items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  <Radio className="w-3.5 h-3.5" style={{ color: "var(--accent)" }} />
                  <Eyebrow tone="light">QUIET-PERIOD QUEUE · 待触发队列</Eyebrow>
                </div>
                <span
                  className="font-mono-tech text-[11px] font-semibold px-2 py-0.5 rounded-full tabular-nums whitespace-nowrap shrink-0"
                  style={{
                    backgroundColor: queueItemCount > 0 ? "rgba(245,158,11,0.16)" : "rgba(255,255,255,0.08)",
                    color: queueItemCount > 0 ? "var(--accent)" : "#94a3b8"
                  }}
                >
                  PENDING {webhookQueue?.pendingCount ?? 0}
                </span>
              </div>
              <div className="font-mono-tech text-[11px] text-slate-400 tabular-nums">
                DEBOUNCE WINDOW: {webhookQueue?.quietPeriodSeconds ?? 60}s · 与后台扫描队列共享防重入互斥
              </div>
              <div className="mt-1 flex flex-col">
                {(!webhookQueue || webhookQueue.items.length === 0) && (
                  <div className="py-7 px-3 text-center">
                    <RadarEmptyIllustration />
                    <div className="font-mono-tech text-[12.5px] text-slate-200 font-medium">
                      等待入库事件…
                    </div>
                    <p className="text-[12px] text-slate-400 mt-1.5 leading-relaxed">
                      点击左侧「模拟触发」或由 Jellyfin / Sonarr 推送入库事件后，将在此显示 60s 静默防抖倒计时。
                    </p>
                  </div>
                )}
                {webhookQueue?.items.map((item, idx) => (
                  <div
                    key={item.key}
                    className={`py-3 flex items-center gap-3 ${idx > 0 ? "border-t border-white/10" : ""}`}
                  >
                    <CountdownRing
                      readyAtUtc={item.readyAtUtc}
                      windowSeconds={webhookQueue.quietPeriodSeconds ?? 60}
                      nowMs={nowMs}
                    />
                    <div className="min-w-0 flex-1 flex flex-col gap-1">
                      <div className="flex flex-wrap items-center justify-between gap-2 font-mono-tech text-[11.5px]">
                        <span className="uppercase font-semibold" style={{ color: "var(--accent)" }}>
                          {item.trigger.sourceName} · {item.trigger.eventType}
                        </span>
                        <span className="text-slate-400 tabular-nums">
                          READY {new Date(item.readyAtUtc).toLocaleTimeString("zh-CN")}
                        </span>
                      </div>
                      <div className="font-mono-tech text-[11.5px] text-slate-200 break-all">
                        {item.trigger.hintPath || item.key}
                      </div>
                    </div>
                  </div>
                ))}
              </div>
            </div>
          </div>
        </section>
      )}
    </>
  );
}
