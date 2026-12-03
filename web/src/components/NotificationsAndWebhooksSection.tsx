"use client";

import React, { useEffect, useState } from "react";
import { Bell, Check, Copy, Pencil, Plus, Radio, RefreshCw, Send, Trash2 } from "lucide-react";
import {
  apiFetch,
  NotificationChannelDto,
  NotificationChannelKind,
  WebhookQueueResponse
} from "@/lib/api";
import { EmptyState, Eyebrow, Field, Toggle } from "@/components/ui";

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
    accent: "linear-gradient(90deg, #06b6d4, #3b82f6)"
  },
  {
    kind: "Discord",
    label: "Discord Webhook",
    placeholder: "https://discord.com/api/webhooks/...",
    tokenHint: "Discord Webhook URL 已内置凭据，Token 可留空",
    accent: "linear-gradient(90deg, #6366f1, #a855f7)"
  },
  {
    kind: "GenericWebhook",
    label: "通用 Webhook",
    placeholder: "https://hooks.example.com/timenotch",
    tokenHint: "可选 Bearer Token（将放入 Authorization: Bearer 头）",
    accent: "linear-gradient(90deg, #10b981, #14b8a6)"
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

export function NotificationsAndWebhooksSection({
  showNotifications,
  showWebhooks,
  notifications,
  webhookQueue,
  onRefresh,
  onMessage
}: {
  showNotifications: boolean;
  showWebhooks: boolean;
  notifications: NotificationChannelDto[];
  webhookQueue: WebhookQueueResponse | null;
  onRefresh: () => Promise<void>;
  onMessage: (m: { tone: "ok" | "error" | "info"; text: string }) => void;
}) {
  const [draft, setDraft] = useState<NotificationChannelDto | null>(null);
  const [busy, setBusy] = useState(false);
  const [origin, setOrigin] = useState("http://localhost:5180");
  const [copiedSource, setCopiedSource] = useState<string | null>(null);

  useEffect(() => {
    if (typeof window !== "undefined") {
      setOrigin(window.location.origin);
    }
  }, []);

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
      await onRefresh();
    } catch (e) {
      onMessage({ tone: "error", text: e instanceof Error ? e.message : "保存通知通道失败" });
    } finally {
      setBusy(false);
    }
  }

  async function testChannel(ch: NotificationChannelDto) {
    if (!ch.channelId) return;
    setBusy(true);
    try {
      const r = await apiFetch<{ sent: boolean; message: string }>(`/notifications/${ch.channelId}/test`, {
        method: "POST"
      });
      onMessage({ tone: r.sent ? "ok" : "error", text: r.message });
    } catch (e) {
      onMessage({ tone: "error", text: e instanceof Error ? e.message : "测试通知发送失败" });
    } finally {
      setBusy(false);
    }
  }

  async function deleteChannel(ch: NotificationChannelDto) {
    if (!ch.channelId) return;
    if (!window.confirm(`确定删除通知通道「${ch.name}」吗？`)) return;
    setBusy(true);
    try {
      await apiFetch(`/notifications/${ch.channelId}`, { method: "DELETE" });
      onMessage({ tone: "ok", text: `已删除通知通道「${ch.name}」。` });
      await onRefresh();
    } catch (e) {
      onMessage({ tone: "error", text: e instanceof Error ? e.message : "删除通知通道失败" });
    } finally {
      setBusy(false);
    }
  }

  async function copyWebhookUrl(source: string) {
    const url = `${origin}/api/v1/webhooks/${source}`;
    try {
      await navigator.clipboard.writeText(url);
      setCopiedSource(source);
      window.setTimeout(() => setCopiedSource((cur) => (cur === source ? null : cur)), 1800);
    } catch {
      onMessage({ tone: "info", text: `请手动复制 Webhook 地址：${url}` });
    }
  }

  async function sendTestWebhook(source: string, payload: Record<string, unknown>) {
    setBusy(true);
    try {
      const res = await apiFetch<{ key: string; readyAtUtc: string; quietPeriodSeconds: number }>(
        `/webhooks/${source}`,
        {
          method: "POST",
          body: JSON.stringify(payload)
        }
      );
      onMessage({
        tone: "ok",
        text: `已模拟入队 ${source} Webhook（防抖键 ${res.key}），将在 ${res.quietPeriodSeconds}s 静默期后自动调度扫描。`
      });
      await onRefresh();
    } catch (e) {
      onMessage({ tone: "error", text: e instanceof Error ? e.message : "模拟 Webhook 失败" });
    } finally {
      setBusy(false);
    }
  }

  const activeKindMeta = CHANNEL_KINDS.find((k) => k.kind === (draft?.kind ?? "Gotify")) ?? CHANNEL_KINDS[0];

  return (
    <>
      {showNotifications && (
        <section className="flex flex-col gap-5">
          <div className="flex flex-wrap items-end justify-between gap-4">
            <div>
              <Eyebrow tone="accent">NOTIFICATIONS · 多通道脱敏事件通知</Eyebrow>
              <h2 className="font-display text-[22px] mt-1" style={{ color: "var(--tn-text)" }}>
                通知通道
              </h2>
            </div>
            <div className="flex flex-wrap gap-2">
              {CHANNEL_KINDS.map((k) => (
                <button
                  key={k.kind}
                  type="button"
                  className="btn-ghost"
                  onClick={() => setDraft(emptyChannel(k.kind))}
                >
                  <Plus className="w-3.5 h-3.5" /> {k.label}
                </button>
              ))}
            </div>
          </div>

          {notifications.length === 0 && !draft && (
            <EmptyState
              title="还没有配置通知通道"
              body="可接入自托管 Gotify、Discord Webhook 或通用 HTTP 回调。消息正文严格脱敏，仅含剧集名、计数与状态摘要，绝不泄露本地路径或凭据。"
            />
          )}

          <div className="grid md:grid-cols-2 xl:grid-cols-3 gap-4">
            {notifications.map((ch) => {
              const meta = CHANNEL_KINDS.find((k) => k.kind === ch.kind) ?? CHANNEL_KINDS[2];
              return (
                <div key={ch.channelId} className="cw-card cw-card-interactive overflow-hidden flex flex-col gap-3">
                  <div className="h-[3px] -mx-5 -mt-5 mb-1" style={{ backgroundImage: meta.accent }} />
                  <div className="flex items-center justify-between gap-2">
                    <span className="chip-accent font-mono-tech text-[10px] uppercase">{ch.kind}</span>
                    <span
                      className="inline-flex items-center gap-1.5 font-mono-tech text-[10.5px]"
                      style={{ color: ch.enabled ? "var(--tn-ok-text)" : "var(--tn-text-muted)" }}
                    >
                      <span
                        className="w-2 h-2 rounded-full"
                        style={{ backgroundColor: ch.enabled ? "#10b981" : "#64748b" }}
                      />
                      {ch.enabled ? "ACTIVE" : "PAUSED"}
                    </span>
                  </div>
                  <div className="font-display text-[19px] truncate" style={{ color: "var(--tn-text)" }}>
                    {ch.name}
                  </div>
                  <div className="font-mono-tech text-[11.5px] break-all" style={{ color: "var(--tn-text-muted)" }}>
                    {ch.endpointUrl}
                  </div>
                  <div className="flex flex-wrap gap-1.5 font-mono-tech text-[10px]">
                    {ch.notifyOnScanComplete && <span className="chip-accent chip-accent-active">扫描完成</span>}
                    {ch.notifyOnConflicts && <span className="chip-accent chip-accent-active">冲突告警</span>}
                    {ch.notifyOnProjectionError && <span className="chip-accent chip-accent-active">投射失败</span>}
                    {ch.notifyOnRegistryPush && <span className="chip-accent chip-accent-active">中央库推送</span>}
                  </div>
                  <div className="cw-card-footer">
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => testChannel(ch)}
                      className="btn-secondary-link"
                    >
                      <Bell className="w-3.5 h-3.5" /> 测试发送
                    </button>
                    <button
                      type="button"
                      onClick={() => setDraft({ ...ch, plainToken: "", clearToken: false })}
                      className="btn-secondary-link"
                    >
                      <Pencil className="w-3.5 h-3.5" /> 编辑
                    </button>
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => deleteChannel(ch)}
                      className="btn-danger-ghost ml-auto"
                    >
                      <Trash2 className="w-3.5 h-3.5" /> 删除
                    </button>
                  </div>
                </div>
              );
            })}
          </div>

          {draft && (
            <div className="cw-card grid md:grid-cols-2 gap-4" style={{ borderColor: "var(--tn-accent)" }}>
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

              <div className="md:col-span-2 pt-3" style={{ borderTop: "1px solid var(--tn-border)" }}>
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
                <button type="button" onClick={saveChannel} disabled={busy} className="btn-primary">
                  保存通知通道
                </button>
                <button type="button" onClick={() => setDraft(null)} className="btn-ghost">
                  取消
                </button>
              </div>
            </div>
          )}
        </section>
      )}

      {showWebhooks && (
        <section className="flex flex-col gap-5">
          <div className="flex flex-wrap items-end justify-between gap-4">
            <div>
              <Eyebrow tone="accent">INBOUND WEBHOOKS · 静默期防抖触发器</Eyebrow>
              <h2 className="font-display text-[22px] mt-1" style={{ color: "var(--tn-text)" }}>
                Webhook 接入地址与静默队列
              </h2>
            </div>
            <button type="button" onClick={() => void onRefresh()} disabled={busy} className="btn-ghost">
              <RefreshCw className={`w-3.5 h-3.5 ${busy ? "animate-spin" : ""}`} /> 刷新队列状态
            </button>
          </div>

          <div className="grid lg:grid-cols-[1.25fr_1fr] gap-5">
            {/* Webhook URL Generator */}
            <div className="cw-card flex flex-col gap-3.5">
              <Eyebrow>ENDPOINT GENERATOR · 一键复制 Webhook 地址</Eyebrow>
              <p className="text-[13px]" style={{ color: "var(--tn-text-secondary)" }}>
                入站事件会自动进入 <strong>{webhookQueue?.quietPeriodSeconds ?? 60} 秒</strong>{" "}
                静默防抖队列，等待 MKV、.nfo 与 .ass 字幕全部落盘后再并批调度分析。
              </p>
              <div className="divide-y" style={{ borderColor: "var(--tn-border)" }}>
                {WEBHOOK_SOURCES.map((w) => {
                  const fullUrl = `${origin}/api/v1/webhooks/${w.source}`;
                  const copied = copiedSource === w.source;
                  return (
                    <div key={w.source} className="py-3 flex flex-col gap-2" style={{ borderColor: "var(--tn-border)" }}>
                      <div className="flex flex-wrap items-center justify-between gap-2">
                        <div>
                          <div className="text-[14.5px] font-medium" style={{ color: "var(--tn-text)" }}>
                            {w.label}
                          </div>
                          <div className="text-[12px]" style={{ color: "var(--tn-text-muted)" }}>
                            {w.desc}
                          </div>
                        </div>
                        <div className="flex items-center gap-2">
                          <button
                            type="button"
                            onClick={() => void copyWebhookUrl(w.source)}
                            className="btn-secondary-link py-1 px-2.5 text-[11.5px]"
                          >
                            {copied ? <Check className="w-3 h-3" /> : <Copy className="w-3 h-3" />}
                            {copied ? "已复制" : "复制 URL"}
                          </button>
                          <button
                            type="button"
                            disabled={busy}
                            onClick={() => void sendTestWebhook(w.source, w.samplePayload)}
                            className="btn-secondary-link py-1 px-2.5 text-[11.5px]"
                          >
                            <Send className="w-3 h-3" /> 模拟触发
                          </button>
                        </div>
                      </div>
                      <div
                        className="font-mono-tech text-[11.5px] px-3 py-1.5 rounded-[8px] break-all"
                        style={{
                          backgroundColor: "var(--tn-card-well)",
                          color: "var(--tn-accent)",
                          border: "1px solid var(--tn-border)"
                        }}
                      >
                        POST {fullUrl}
                      </div>
                    </div>
                  );
                })}
              </div>
            </div>

            {/* Live Quiet-Period Queue Console */}
            <div className="cw-console flex flex-col gap-3">
              <div className="flex items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  <Radio className="w-3.5 h-3.5" style={{ color: "var(--tn-accent)" }} />
                  <Eyebrow tone="light">QUIET-PERIOD QUEUE · 待触发队列</Eyebrow>
                </div>
                <span className="font-mono-tech text-[11px]" style={{ color: "var(--tn-accent)" }}>
                  PENDING {webhookQueue?.pendingCount ?? 0}
                </span>
              </div>
              <div className="font-mono-tech text-[11px] text-slate-400">
                DEBOUNCE WINDOW: {webhookQueue?.quietPeriodSeconds ?? 60}s · 与后台扫描队列共享防重入互斥
              </div>
              <div className="divide-y divide-white/10 mt-1 flex-1">
                {(!webhookQueue || webhookQueue.items.length === 0) && (
                  <div className="py-8 text-center text-[13px] text-slate-400">
                    当前静默防抖队列为空。点击左侧「模拟触发」或由 Jellyfin / Sonarr 推送入库事件后将在此实时显示。
                  </div>
                )}
                {webhookQueue?.items.map((item) => (
                  <div key={item.key} className="py-3 flex flex-col gap-1">
                    <div className="flex items-center justify-between gap-2 font-mono-tech text-[11.5px]">
                      <span className="uppercase font-semibold" style={{ color: "var(--tn-accent)" }}>
                        {item.trigger.sourceName} · {item.trigger.eventType}
                      </span>
                      <span className="text-slate-400">
                        READY {new Date(item.readyAtUtc).toLocaleTimeString("zh-CN")}
                      </span>
                    </div>
                    <div className="font-mono-tech text-[11.5px] text-slate-200 break-all">
                      {item.trigger.hintPath || item.key}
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
