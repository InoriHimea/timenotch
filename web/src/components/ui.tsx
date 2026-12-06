"use client";

import React, { useEffect, useLayoutEffect, useRef, useState } from "react";
import { Check, Clipboard, Loader2, X } from "lucide-react";
import { SegmentKind, SegmentOriginKind, SegmentVerificationState } from "@/lib/api";
import { SEGMENT_KIND_TOKENS } from "@/components/SegmentRibbon";
import { useToast } from "@/components/ToastProvider";

export function Eyebrow({
  children,
  tone = "muted"
}: {
  children: React.ReactNode;
  tone?: "muted" | "accent" | "light";
}) {
  const style: React.CSSProperties =
    tone === "light"
      ? { color: "#b6becf" }
      : tone === "accent"
        ? { color: "var(--accent-text)" }
        : { color: "var(--ink-3)" };

  return (
    <div className="font-mono-tech text-[11px] font-semibold uppercase tracking-[0.07em]" style={style}>
      {children}
    </div>
  );
}

export function PageHeader({
  eyebrow,
  title,
  lead,
  actions
}: {
  eyebrow?: string;
  title: string;
  lead?: string;
  actions?: React.ReactNode;
}) {
  return (
    <section className="max-w-[1440px] mx-auto px-4 sm:px-6 pt-5 pb-4">
      <div className="flex flex-col lg:flex-row lg:items-end justify-between gap-4">
        <div className="max-w-[66ch]">
          {eyebrow && (
            <div className="mb-1">
              <Eyebrow tone="accent">{eyebrow}</Eyebrow>
            </div>
          )}
          <h1
            className="font-display text-[24px] sm:text-[28px] tracking-[-0.025em]"
            style={{ color: "var(--ink)" }}
          >
            {title}
          </h1>
          {lead && (
            <p className="text-[13.5px] leading-[1.55] mt-1.5" style={{ color: "var(--ink-2)" }}>
              {lead}
            </p>
          )}
        </div>
        {actions && <div className="flex flex-wrap items-center gap-2.5 shrink-0">{actions}</div>}
      </div>
      <div className="mt-4 h-px w-full" style={{ backgroundColor: "var(--line)" }} aria-hidden="true" />
    </section>
  );
}

export function KindChip({
  kind,
  active = true,
  showCheck = false,
  size = "sm"
}: {
  kind: SegmentKind;
  active?: boolean;
  showCheck?: boolean;
  size?: "xs" | "sm";
}) {
  const meta = SEGMENT_KIND_TOKENS[kind] ?? SEGMENT_KIND_TOKENS.Intro;
  return (
    <span
      className={`inline-flex items-center gap-1.5 rounded-[6px] font-mono-tech font-semibold uppercase tracking-wide whitespace-nowrap transition-colors ${
        size === "xs" ? "text-[10.5px] px-1.5 py-0.5" : "text-[11px] px-2 py-0.5"
      }`}
      style={
        active
          ? {
              backgroundColor: meta.soft,
              border: `1px solid ${meta.line}`,
              color: meta.fg
            }
          : {
              backgroundColor: "var(--surface-2)",
              border: "1px solid var(--line)",
              color: "var(--ink-3)"
            }
      }
    >
      <span
        className="w-1.5 h-1.5 rounded-full shrink-0"
        style={{ backgroundColor: active ? meta.color : "var(--ink-3)" }}
      />
      <span>{meta.short}</span>
      {showCheck && active && <Check className="w-3 h-3 tn-check-pop" />}
    </span>
  );
}

export type StatusTone = "online" | "ok" | "warn" | "danger" | "muted" | "accent";

export function StatusBadge({
  tone,
  children,
  pulse = false
}: {
  tone: StatusTone;
  children: React.ReactNode;
  pulse?: boolean;
}) {
  const styles: Record<StatusTone, { bg: string; border: string; fg: string; dot: string }> = {
    online: {
      bg: "var(--ok-soft)",
      border: "var(--ok-line)",
      fg: "var(--ok-fg)",
      dot: "var(--ok)"
    },
    ok: {
      bg: "var(--ok-soft)",
      border: "var(--ok-line)",
      fg: "var(--ok-fg)",
      dot: "var(--ok)"
    },
    warn: {
      bg: "var(--warn-soft)",
      border: "var(--warn-line)",
      fg: "var(--warn-fg)",
      dot: "var(--warn)"
    },
    danger: {
      bg: "var(--danger-soft)",
      border: "var(--danger-line)",
      fg: "var(--danger-fg)",
      dot: "var(--danger)"
    },
    accent: {
      bg: "var(--accent-soft)",
      border: "color-mix(in srgb, var(--accent) 34%, transparent)",
      fg: "var(--accent-text)",
      dot: "var(--accent)"
    },
    muted: {
      bg: "var(--surface-2)",
      border: "var(--line-strong)",
      fg: "var(--ink-3)",
      dot: "var(--ink-3)"
    }
  };
  const s = styles[tone];

  return (
    <span
      className="inline-flex items-center gap-1.5 rounded-full px-2.5 py-0.5 font-mono-tech text-[11px] font-semibold uppercase tracking-wide whitespace-nowrap"
      style={{
        backgroundColor: s.bg,
        border: `1px solid ${s.border}`,
        color: s.fg
      }}
    >
      <span
        className={`tn-status-dot ${tone === "online" || pulse ? "tn-status-dot--online" : ""}`}
        style={{ backgroundColor: s.dot }}
      />
      {children}
    </span>
  );
}

export function Switch({
  checked,
  onChange,
  label,
  disabled = false,
  ariaLabel
}: {
  checked: boolean;
  onChange: (next: boolean) => void;
  label?: string;
  disabled?: boolean;
  ariaLabel?: string;
}) {
  return (
    <span className="inline-flex items-center gap-2.5">
      <button
        type="button"
        role="switch"
        aria-checked={checked}
        aria-label={ariaLabel ?? label ?? "切换开关"}
        disabled={disabled}
        onClick={(e) => {
          e.stopPropagation();
          if (!disabled) onChange(!checked);
        }}
        className="tn-switch"
        style={{ opacity: disabled ? 0.5 : 1 }}
      >
        <span className="tn-switch-thumb" />
      </button>
      {label && (
        <span
          className="text-[13.5px] cursor-pointer select-none"
          style={{ color: "var(--ink)" }}
          onClick={() => !disabled && onChange(!checked)}
        >
          {label}
        </span>
      )}
    </span>
  );
}

export function Tooltip({
  content,
  children,
  align = "center"
}: {
  content: string;
  children: React.ReactNode;
  align?: "left" | "center" | "right";
}) {
  const [open, setOpen] = useState(false);
  const posClass =
    align === "left"
      ? "left-0"
      : align === "right"
        ? "right-0"
        : "left-1/2 -translate-x-1/2";

  return (
    <span
      className="relative inline-flex"
      onMouseEnter={() => setOpen(true)}
      onMouseLeave={() => setOpen(false)}
      onFocus={() => setOpen(true)}
      onBlur={() => setOpen(false)}
    >
      {children}
      {open && content && (
        <span
          role="tooltip"
          className={`absolute bottom-full mb-2 ${posClass} z-50 pointer-events-none px-2.5 py-1.5 rounded-[8px] text-[11.5px] font-medium whitespace-nowrap max-w-[260px]`}
          style={{
            backgroundColor: "var(--surface-3)",
            color: "#f4f4f6",
            border: "1px solid rgba(255,255,255,0.14)",
            boxShadow: "0 10px 24px -6px rgba(0,0,0,0.42)"
          }}
        >
          {content}
        </span>
      )}
    </span>
  );
}

export function CopyButton({
  value,
  label,
  toastMessage = "已复制到剪贴板",
  className = "btn btn--icon",
  size = "sm"
}: {
  value: string;
  label?: string;
  toastMessage?: string;
  className?: string;
  size?: "xs" | "sm";
}) {
  const [copied, setCopied] = useState(false);
  const { pushToast } = useToast();

  async function handleCopy(e: React.MouseEvent) {
    e.stopPropagation();
    try {
      await navigator.clipboard.writeText(value);
      setCopied(true);
      pushToast(toastMessage, "ok");
      window.setTimeout(() => setCopied(false), 1500);
    } catch {
      pushToast("复制失败，请手动选中复制", "error");
    }
  }

  return (
    <button
      type="button"
      onClick={handleCopy}
      className={className}
      aria-label={label ?? "复制"}
      title={copied ? "已复制" : label ?? "复制"}
    >
      {copied ? (
        <Check className={`${size === "xs" ? "w-3 h-3" : "w-3.5 h-3.5"} tn-check-pop`} style={{ color: "var(--ok)" }} />
      ) : (
        <Clipboard className={size === "xs" ? "w-3 h-3" : "w-3.5 h-3.5"} />
      )}
      {label && <span>{copied ? "已复制" : label}</span>}
    </button>
  );
}

export function ActionButton({
  onAction,
  children,
  className = "btn btn--secondary",
  disabled = false,
  successText,
  errorText
}: {
  onAction: () => Promise<boolean | void>;
  children: React.ReactNode;
  className?: string;
  disabled?: boolean;
  successText?: string;
  errorText?: string;
}) {
  const [phase, setPhase] = useState<"idle" | "loading" | "ok" | "err">("idle");

  async function handleClick(e: React.MouseEvent) {
    e.stopPropagation();
    if (disabled || phase === "loading") return;
    setPhase("loading");
    try {
      const result = await onAction();
      setPhase(result === false ? "err" : "ok");
    } catch {
      setPhase("err");
    }
    window.setTimeout(() => setPhase("idle"), 1500);
  }

  return (
    <button
      type="button"
      onClick={handleClick}
      disabled={disabled || phase === "loading"}
      className={className}
    >
      {phase === "loading" && <Loader2 className="w-3.5 h-3.5 animate-spin" />}
      {phase === "ok" && <Check className="w-3.5 h-3.5 tn-check-pop" style={{ color: "var(--ok)" }} />}
      {phase === "err" && <X className="w-3.5 h-3.5 tn-check-pop" style={{ color: "var(--danger)" }} />}
      <span>
        {phase === "ok" && successText
          ? successText
          : phase === "err" && errorText
            ? errorText
            : children}
      </span>
    </button>
  );
}

export function CountUpNumber({
  value,
  durationMs = 600,
  className = ""
}: {
  value: number;
  durationMs?: number;
  className?: string;
}) {
  const [display, setDisplay] = useState(value);
  const prevRef = useRef(0);

  useEffect(() => {
    const reduced =
      typeof window !== "undefined" &&
      window.matchMedia &&
      window.matchMedia("(prefers-reduced-motion: reduce)").matches;

    if (reduced || durationMs <= 0) {
      setDisplay(value);
      prevRef.current = value;
      return;
    }

    const from = prevRef.current;
    const to = value;
    if (from === to) {
      setDisplay(to);
      return;
    }

    let rafId = 0;
    const start = performance.now();
    const tick = (now: number) => {
      const progress = Math.min(1, (now - start) / durationMs);
      const eased = 1 - Math.pow(1 - progress, 3);
      setDisplay(Math.round(from + (to - from) * eased));
      if (progress < 1) {
        rafId = requestAnimationFrame(tick);
      } else {
        prevRef.current = to;
      }
    };
    rafId = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(rafId);
  }, [value, durationMs]);

  return <span className={`tabular-nums ${className}`}>{display.toLocaleString("zh-CN")}</span>;
}

export interface SegmentedOption<T extends string> {
  value: T;
  label: React.ReactNode;
  icon?: React.ReactNode;
  badge?: React.ReactNode;
}

export function SlidingSegmented<T extends string>({
  options,
  value,
  onChange,
  ariaLabel,
  className = ""
}: {
  options: SegmentedOption<T>[];
  value: T;
  onChange: (next: T) => void;
  ariaLabel?: string;
  className?: string;
}) {
  const containerRef = useRef<HTMLDivElement | null>(null);
  const itemRefs = useRef<Record<string, HTMLButtonElement | null>>({});
  const [clipPath, setClipPath] = useState<string>("inset(0 100% 0 0 round 8px)");
  const [ready, setReady] = useState(false);

  const measure = () => {
    const container = containerRef.current;
    const activeEl = itemRefs.current[value];
    if (!container || !activeEl) return;
    const cRect = container.getBoundingClientRect();
    const aRect = activeEl.getBoundingClientRect();
    const innerLeft = Math.max(0, aRect.left - cRect.left - 3);
    const innerRight = Math.max(0, cRect.right - aRect.right - 3);
    setClipPath(`inset(0px ${innerRight.toFixed(1)}px 0px ${innerLeft.toFixed(1)}px round 8px)`);
    setReady(true);
  };

  useLayoutEffect(() => {
    measure();
    const ro = typeof ResizeObserver !== "undefined" ? new ResizeObserver(measure) : null;
    if (ro && containerRef.current) ro.observe(containerRef.current);
    return () => ro?.disconnect();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [value, options.length]);

  return (
    <div
      ref={containerRef}
      role="tablist"
      aria-label={ariaLabel}
      className={`cw-segmented cw-segmented--sliding ${className}`}
    >
      <div
        aria-hidden="true"
        className="cw-seg-indicator"
        style={{ clipPath, opacity: ready ? 1 : 0 }}
      />
      {options.map((opt) => {
        const active = opt.value === value;
        return (
          <button
            key={opt.value}
            ref={(el) => {
              itemRefs.current[opt.value] = el;
            }}
            type="button"
            role="tab"
            aria-selected={active}
            onClick={() => onChange(opt.value)}
            className={`cw-seg-item ${active ? "cw-seg-item-active" : ""}`}
          >
            {opt.icon}
            <span>{opt.label}</span>
            {opt.badge}
          </button>
        );
      })}
    </div>
  );
}

export function SkeletonCard({ lines = 3 }: { lines?: number }) {
  return (
    <div className="card flex flex-col gap-3">
      <div className="tn-skeleton h-3.5 w-24" />
      <div className="tn-skeleton h-8 w-20" />
      {Array.from({ length: Math.max(1, lines - 2) }).map((_, i) => (
        <div key={i} className="tn-skeleton h-3 w-4/5" />
      ))}
    </div>
  );
}

export function SkeletonRows({ count = 4 }: { count?: number }) {
  return (
    <div className="tn-divide-y">
      {Array.from({ length: count }).map((_, i) => (
        <div key={i} className="py-4 flex flex-col gap-2.5">
          <div className="flex items-center justify-between gap-4">
            <div className="tn-skeleton h-4 w-56" />
            <div className="tn-skeleton h-4 w-20" />
          </div>
          <div className="tn-skeleton h-2 w-full rounded-full" />
          <div className="flex gap-2">
            <div className="tn-skeleton h-5 w-24" />
            <div className="tn-skeleton h-5 w-28" />
          </div>
        </div>
      ))}
    </div>
  );
}

const ORIGIN_DOT: Record<SegmentOriginKind, string> = {
  ManualUser: "#10b981",
  CentralRegistry: "#0284c7",
  ExternalSeed: "#7c3aed",
  LocalAnalysis: "#d97706",
  ThirdPartyPlatform: "#71717a"
};

export function ProvenanceBadge({
  origin,
  label,
  verification
}: {
  origin: SegmentOriginKind;
  label: string;
  verification?: SegmentVerificationState;
}) {
  return (
    <span
      className="inline-flex items-center gap-1.5 rounded-[6px] px-2 py-0.5 font-mono-tech text-[11px] uppercase whitespace-nowrap"
      style={{
        backgroundColor: "var(--surface-2)",
        border: "1px solid var(--line)",
        color: "var(--ink-2)"
      }}
    >
      <span
        className="w-1.5 h-1.5 rounded-full shrink-0"
        style={{ backgroundColor: ORIGIN_DOT[origin] }}
      />
      <span>{label}</span>
      {verification === "Conflicted" && <span style={{ color: "var(--danger-fg)" }}>· CONFLICT</span>}
      {verification === "AutoConfirmed" && <span style={{ color: "var(--ok-fg)" }}>· AGREED</span>}
    </span>
  );
}

const PROVIDER_COLORS: Record<string, { bg: string; border: string; fg: string; label: string }> = {
  "connector.jellyfin": {
    bg: "rgba(124, 58, 237, 0.10)",
    border: "rgba(124, 58, 237, 0.28)",
    fg: "var(--tn-prov-jf-fg)",
    label: "JELLYFIN"
  },
  "connector.silo": {
    bg: "rgba(5, 150, 105, 0.10)",
    border: "rgba(5, 150, 105, 0.28)",
    fg: "var(--tn-prov-silo-fg)",
    label: "SILO"
  },
  "connector.tofa": {
    bg: "rgba(225, 29, 72, 0.10)",
    border: "rgba(225, 29, 72, 0.28)",
    fg: "var(--tn-prov-tofa-fg)",
    label: "TOFA"
  },
  "connector.edl": {
    bg: "rgba(217, 119, 6, 0.11)",
    border: "rgba(217, 119, 6, 0.30)",
    fg: "var(--tn-prov-edl-fg)",
    label: ".EDL"
  }
};

export function ProviderBadge({ pluginId }: { pluginId: string }) {
  const meta = PROVIDER_COLORS[pluginId.toLowerCase()] ?? {
    bg: "var(--accent-soft)",
    border: "color-mix(in srgb, var(--accent) 30%, transparent)",
    fg: "var(--accent-text)",
    label: pluginId.replace(/^connector\./, "").toUpperCase()
  };

  return (
    <span
      className="inline-flex items-center gap-1.5 rounded-[6px] px-2 py-0.5 font-mono-tech text-[11px] font-semibold uppercase tracking-wide"
      style={{ backgroundColor: meta.bg, border: `1px solid ${meta.border}`, color: meta.fg }}
    >
      <span className="w-1.5 h-1.5 rounded-full" style={{ backgroundColor: meta.fg }} />
      {meta.label}
    </span>
  );
}

export function StatCard({
  label,
  value,
  hint,
  icon,
  highlight = false
}: {
  label: string;
  value: React.ReactNode;
  hint?: string;
  icon?: React.ReactNode;
  highlight?: boolean;
}) {
  return (
    <div className="card flex flex-col justify-between gap-2" data-spotlight>
      <div className="flex items-center justify-between gap-2">
        <div className="text-[12.5px] font-medium" style={{ color: "var(--ink-3)" }}>
          {label}
        </div>
        {icon}
      </div>
      <div
        className="font-display text-[30px] leading-none tabular-nums"
        style={{ color: highlight ? "var(--accent-text)" : "var(--ink)" }}
      >
        {value}
      </div>
      {hint && (
        <div className="text-[12px]" style={{ color: "var(--ink-3)" }}>
          {hint}
        </div>
      )}
    </div>
  );
}

export function Field({
  label,
  children,
  hint
}: {
  label: string;
  children: React.ReactNode;
  hint?: string;
}) {
  return (
    <label className="flex flex-col gap-1.5">
      <span className="text-[12.5px] font-medium" style={{ color: "var(--ink-2)" }}>
        {label}
      </span>
      {children}
      {hint && (
        <span className="text-[11.5px]" style={{ color: "var(--ink-3)" }}>
          {hint}
        </span>
      )}
    </label>
  );
}

export function Toggle({
  checked,
  onChange,
  label
}: {
  checked: boolean;
  onChange: (v: boolean) => void;
  label: string;
}) {
  return <Switch checked={checked} onChange={onChange} label={label} />;
}

export function EmptyState({
  title,
  body,
  action,
  illustration
}: {
  title: string;
  body: string;
  action?: React.ReactNode;
  illustration?: React.ReactNode;
}) {
  return (
    <div className="card flex flex-col items-center text-center justify-center py-10 px-6 gap-3">
      {illustration ?? (
        <svg width="56" height="40" viewBox="0 0 56 40" fill="none" aria-hidden="true" className="opacity-70">
          <rect x="2" y="16" width="52" height="8" rx="4" stroke="var(--line-strong)" strokeWidth="1.5" />
          <rect x="9" y="17.5" width="12" height="5" rx="2.5" fill="var(--k-intro)" opacity="0.7" />
          <rect x="35" y="17.5" width="10" height="5" rx="2.5" fill="var(--k-credits)" opacity="0.7" />
          <path d="M28 8V32" stroke="var(--accent)" strokeWidth="1.5" strokeDasharray="3 3" />
        </svg>
      )}
      <div className="font-display text-[17px]" style={{ color: "var(--ink)" }}>
        {title}
      </div>
      <p className="text-[13.5px] max-w-[46ch]" style={{ color: "var(--ink-2)" }}>
        {body}
      </p>
      {action && <div className="mt-1">{action}</div>}
    </div>
  );
}

export function Notice({
  tone,
  children
}: {
  tone: "ok" | "warn" | "error" | "info";
  children: React.ReactNode;
}) {
  const styles: Record<typeof tone, React.CSSProperties> = {
    ok: {
      backgroundColor: "var(--ok-soft)",
      color: "var(--ok-fg)",
      border: "1px solid var(--ok-line)"
    },
    warn: {
      backgroundColor: "var(--warn-soft)",
      color: "var(--warn-fg)",
      border: "1px solid var(--warn-line)"
    },
    error: {
      backgroundColor: "var(--danger-soft)",
      color: "var(--danger-fg)",
      border: "1px solid var(--danger-line)"
    },
    info: {
      backgroundColor: "var(--surface-2)",
      color: "var(--ink-2)",
      border: "1px solid var(--line-strong)"
    }
  };
  return (
    <div className="rounded-[10px] px-4 py-3 text-[13.5px]" style={styles[tone]}>
      {children}
    </div>
  );
}
