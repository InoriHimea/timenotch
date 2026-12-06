"use client";

import React, { useEffect, useState } from "react";
import { Download, RefreshCw, ShieldCheck, X } from "lucide-react";
import {
  apiFetch,
  BackgroundJobSnapshot,
  EdlImportOptionsDto,
  notifyJobStarted
} from "@/lib/api";
import { Eyebrow, Field, Notice, ProviderBadge, Toggle } from "@/components/ui";

export interface PullSeedsConnectorTarget {
  connectorId: string;
  name: string;
  pluginId: string;
}

const DEFAULT_OPTIONS: EdlImportOptionsDto = {
  inverseOffsetEnabled: false,
  historicalStartOffsetSeconds: 0,
  historicalEndOffsetSeconds: 0,
  restoreTailBufferTruncation: true,
  historicalTailBufferSeconds: 5,
  tailRestoreToleranceSeconds: 1.5
};

export function PullSeedsModal({
  connector,
  onClose,
  onStarted
}: {
  connector: PullSeedsConnectorTarget | null;
  onClose: () => void;
  onStarted: (job: BackgroundJobSnapshot) => void;
}) {
  const [opts, setOpts] = useState<EdlImportOptionsDto>(DEFAULT_OPTIONS);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (connector) {
      setOpts(DEFAULT_OPTIONS);
      setError(null);
    }
  }, [connector]);

  useEffect(() => {
    if (!connector) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape" && !busy) onClose();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [connector, busy, onClose]);

  if (!connector) return null;

  async function submit() {
    if (!connector) return;
    setBusy(true);
    setError(null);
    try {
      const job = await apiFetch<BackgroundJobSnapshot>(`/jobs/pull-seeds/${connector.connectorId}`, {
        method: "POST",
        body: JSON.stringify({ normalizeOptions: opts })
      });
      notifyJobStarted(job);
      onStarted(job);
      onClose();
    } catch (e) {
      setError(e instanceof Error ? e.message : "启动拉取种子任务失败");
    } finally {
      setBusy(false);
    }
  }

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center p-4 bg-black/65 backdrop-blur-sm"
      onClick={() => !busy && onClose()}
      role="dialog"
      aria-modal="true"
      aria-label="拉取存量播放器片段种子"
    >
      <div
        className="w-full max-w-[640px] card cw-card p-6 flex flex-col gap-5 max-h-[90vh] overflow-y-auto"
        style={{
          backgroundColor: "var(--surface)",
          borderColor: "var(--line-strong)",
          boxShadow: "var(--shadow-lg)"
        }}
        onClick={(e) => e.stopPropagation()}
      >
        <div className="flex items-start justify-between gap-4">
          <div>
            <div className="flex flex-wrap items-center gap-2">
              <ProviderBadge pluginId={connector.pluginId} />
              <Eyebrow>PULL SEEDS · 存量片段逆向导入</Eyebrow>
            </div>
            <h2 className="font-display text-[22px] mt-1.5" style={{ color: "var(--ink)" }}>
              从「{connector.name}」拉取历史片段
            </h2>
            <p className="text-[13px] mt-1" style={{ color: "var(--ink-2)" }}>
              将播放器中已积累的历史时间轴以 <span className="font-mono-tech">ExternalSeed</span>{" "}
              血缘导入候选池并参与仲裁，可还原历史偏移与尾缓冲截断。
            </p>
          </div>
          <button
            type="button"
            onClick={onClose}
            disabled={busy}
            className="btn btn--icon shrink-0"
            aria-label="关闭弹窗"
          >
            <X className="w-4 h-4" />
          </button>
        </div>

        <div
          className="rounded-[12px] p-3.5 flex items-start gap-2.5 text-[12.5px]"
          style={{
            backgroundColor: "var(--accent-soft)",
            border: "1px solid color-mix(in srgb, var(--accent) 32%, transparent)",
            color: "var(--ink-2)"
          }}
        >
          <ShieldCheck className="w-4 h-4 shrink-0 mt-0.5" style={{ color: "var(--accent-text)" }} />
          <span>
            安全边界：仅匹配当前媒体库已收录且时长容差在 ±1500ms 内的剧集；所有已锁定的{" "}
            <strong style={{ color: "var(--ink)" }}>ManualUser</strong> 人工精修片段与已写入墓碑的类型绝不会被覆盖。
          </span>
        </div>

        {error && <Notice tone="error">{error}</Notice>}

        <div className="flex flex-col gap-4">
          <div className="cw-card-subtle flex flex-col gap-3">
            <Toggle
              checked={opts.inverseOffsetEnabled}
              onChange={(v) => setOpts({ ...opts, inverseOffsetEnabled: v })}
              label="启用历史偏移逆向归一（还原无偏移原始时间轴）"
            />
            {opts.inverseOffsetEnabled && (
              <div className="grid sm:grid-cols-2 gap-3 pt-1">
                <Field label="历史开始偏移（秒）" hint="例如原插件设置过 +1.0s，导入时将减去 1.0s">
                  <input
                    type="number"
                    step="0.1"
                    className="input-cw font-mono-tech"
                    value={opts.historicalStartOffsetSeconds}
                    onChange={(e) =>
                      setOpts({ ...opts, historicalStartOffsetSeconds: Number(e.target.value) || 0 })
                    }
                  />
                </Field>
                <Field label="历史结束偏移（秒）" hint="例如原插件设置过 -0.5s，导入时将加回 0.5s">
                  <input
                    type="number"
                    step="0.1"
                    className="input-cw font-mono-tech"
                    value={opts.historicalEndOffsetSeconds}
                    onChange={(e) =>
                      setOpts({ ...opts, historicalEndOffsetSeconds: Number(e.target.value) || 0 })
                    }
                  />
                </Field>
              </div>
            )}
          </div>

          <div className="cw-card-subtle flex flex-col gap-3">
            <Toggle
              checked={opts.restoreTailBufferTruncation}
              onChange={(v) => setOpts({ ...opts, restoreTailBufferTruncation: v })}
              label="自动识别并还原历史片尾/预告尾缓冲截断（duration − N 秒）"
            />
            {opts.restoreTailBufferTruncation && (
              <div className="grid sm:grid-cols-2 gap-3 pt-1">
                <Field label="历史尾缓冲时长（秒）" hint="intro-skipper 默认 5 秒">
                  <input
                    type="number"
                    step="0.5"
                    min="0"
                    className="input-cw font-mono-tech"
                    value={opts.historicalTailBufferSeconds}
                    onChange={(e) =>
                      setOpts({ ...opts, historicalTailBufferSeconds: Number(e.target.value) || 0 })
                    }
                  />
                </Field>
                <Field label="还原匹配容差（秒）" hint="距片尾 N 秒 ± 容差内视为被截断">
                  <input
                    type="number"
                    step="0.1"
                    min="0.1"
                    className="input-cw font-mono-tech"
                    value={opts.tailRestoreToleranceSeconds}
                    onChange={(e) =>
                      setOpts({ ...opts, tailRestoreToleranceSeconds: Number(e.target.value) || 1.5 })
                    }
                  />
                </Field>
              </div>
            )}
          </div>
        </div>

        <div className="flex flex-wrap items-center justify-end gap-3 pt-3" style={{ borderTop: "1px solid var(--line)" }}>
          <button type="button" onClick={onClose} disabled={busy} className="btn btn--secondary btn-ghost">
            取消
          </button>
          <button type="button" onClick={submit} disabled={busy} className="btn btn--primary btn-primary">
            {busy ? <RefreshCw className="w-4 h-4 animate-spin" /> : <Download className="w-4 h-4" />}
            启动后台拉取任务
          </button>
        </div>
      </div>
    </div>
  );
}
