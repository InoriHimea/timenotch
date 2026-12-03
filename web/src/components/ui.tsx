"use client";

import React from "react";
import { SegmentKind, SegmentOriginKind, SegmentVerificationState } from "@/lib/api";

export function Eyebrow({
  children,
  tone = "muted"
}: {
  children: React.ReactNode;
  tone?: "muted" | "accent" | "light";
}) {
  const style: React.CSSProperties =
    tone === "accent"
      ? { color: "var(--tn-accent)" }
      : tone === "light"
        ? { color: "#94a3b8" }
        : { color: "var(--tn-text-muted)" };

  return (
    <div className="font-mono-tech text-[11px] uppercase tracking-[0.08em]" style={style}>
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
  eyebrow: string;
  title: string;
  lead?: string;
  actions?: React.ReactNode;
}) {
  return (
    <section className="max-w-[1380px] mx-auto px-5 sm:px-6 pt-8 pb-6 flex flex-col lg:flex-row lg:items-end justify-between gap-5">
      <div className="max-w-[820px]">
        <div className="inline-flex items-center gap-2 rounded-full px-3 py-1 mb-3" style={{ backgroundColor: "var(--tn-accent-soft)", border: "1px solid color-mix(in srgb, var(--tn-accent) 32%, transparent)" }}>
          <span className="w-1.5 h-1.5 rounded-full" style={{ backgroundColor: "var(--tn-accent)", boxShadow: "0 0 8px var(--tn-accent)" }} />
          <Eyebrow tone="accent">{eyebrow}</Eyebrow>
        </div>
        <h1 className="font-display text-[32px] sm:text-[42px] text-aurora">
          {title}
        </h1>
        {lead && (
          <p className="text-[14.5px] leading-[1.65] mt-2.5" style={{ color: "var(--tn-text-secondary)" }}>
            {lead}
          </p>
        )}
      </div>
      {actions && <div className="flex flex-wrap items-center gap-3 shrink-0">{actions}</div>}
    </section>
  );
}

export function KindChip({ kind, active = true }: { kind: SegmentKind; active?: boolean }) {
  return (
    <span className={`chip-accent font-mono-tech text-[11px] uppercase ${active ? "chip-accent-active" : ""}`}>
      {kind}
    </span>
  );
}

const ORIGIN_DOT: Record<SegmentOriginKind, string> = {
  ManualUser: "#10b981",
  CentralRegistry: "#38bdf8",
  ExternalSeed: "#a855f7",
  LocalAnalysis: "#f59e0b",
  ThirdPartyPlatform: "#94a3b8"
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
      className="inline-flex items-center gap-1.5 rounded-[7px] px-2 py-0.5 font-mono-tech text-[11px] uppercase whitespace-nowrap"
      style={{
        backgroundColor: "var(--tn-surface-2)",
        border: "1px solid var(--tn-border-strong)",
        color: "var(--tn-text-secondary)"
      }}
    >
      <span
        className="w-1.5 h-1.5 rounded-full shrink-0"
        style={{ backgroundColor: ORIGIN_DOT[origin], boxShadow: `0 0 8px ${ORIGIN_DOT[origin]}` }}
      />
      <span>{label}</span>
      {verification === "Conflicted" && <span style={{ color: "var(--tn-err-text)" }}>· CONFLICT</span>}
      {verification === "AutoConfirmed" && <span style={{ color: "var(--tn-ok-text)" }}>· AGREED</span>}
    </span>
  );
}

const PROVIDER_COLORS: Record<string, { bg: string; border: string; fg: string; label: string }> = {
  "connector.jellyfin": { bg: "rgba(139, 92, 246, 0.15)", border: "rgba(139, 92, 246, 0.42)", fg: "var(--tn-prov-jf-fg)", label: "JELLYFIN" },
  "connector.silo": { bg: "rgba(16, 185, 129, 0.15)", border: "rgba(16, 185, 129, 0.42)", fg: "var(--tn-prov-silo-fg)", label: "SILO" },
  "connector.tofa": { bg: "rgba(244, 63, 94, 0.15)", border: "rgba(244, 63, 94, 0.42)", fg: "var(--tn-prov-tofa-fg)", label: "TOFA" },
  "connector.edl": { bg: "rgba(245, 158, 11, 0.15)", border: "rgba(245, 158, 11, 0.42)", fg: "var(--tn-prov-edl-fg)", label: ".EDL" }
};

export function ProviderBadge({ pluginId }: { pluginId: string }) {
  const meta = PROVIDER_COLORS[pluginId.toLowerCase()] ?? {
    bg: "var(--tn-accent-soft)",
    border: "color-mix(in srgb, var(--tn-accent) 40%, transparent)",
    fg: "var(--tn-accent)",
    label: pluginId.replace(/^connector\./, "").toUpperCase()
  };

  return (
    <span
      className="inline-flex items-center gap-1.5 rounded-[7px] px-2.5 py-0.5 font-mono-tech text-[10.5px] font-semibold uppercase tracking-wider"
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
    <div
      className="cw-card cw-card-interactive overflow-hidden flex flex-col justify-between gap-3.5"
      style={
        highlight
          ? {
              borderColor: "color-mix(in srgb, var(--tn-accent) 52%, transparent)",
              backgroundImage: "radial-gradient(240px 140px at 100% 0%, var(--tn-accent-soft), transparent 72%), var(--tn-card-bg)"
            }
          : {
              backgroundImage: "radial-gradient(200px 120px at 100% 0%, var(--tn-accent-soft-2), transparent 74%), var(--tn-card-bg)"
            }
      }
    >
      {highlight && (
        <div
          className="h-[3px] -mx-5 -mt-5 mb-1"
          style={{ backgroundImage: "linear-gradient(90deg, var(--tn-accent), var(--tn-accent-2))" }}
        />
      )}
      <div className="flex items-center justify-between gap-2">
        <Eyebrow>{label}</Eyebrow>
        {icon && (
          <span
            className="w-9 h-9 rounded-[11px] flex items-center justify-center shrink-0"
            style={{
              backgroundImage: "linear-gradient(135deg, var(--tn-accent-soft), var(--tn-accent-soft-2))",
              border: "1px solid color-mix(in srgb, var(--tn-accent) 36%, transparent)",
              boxShadow: "inset 0 1px 0 rgba(255,255,255,0.22), 0 4px 10px -4px var(--tn-accent-glow)",
              color: "var(--tn-accent)"
            }}
          >
            {icon}
          </span>
        )}
      </div>
      <div>
        <div
          className={`font-display text-[36px] leading-none tabular-nums ${highlight ? "text-aurora" : ""}`}
          style={highlight ? undefined : { color: "var(--tn-text)" }}
        >
          {value}
        </div>
        {hint && (
          <div
            className="text-[12.5px] mt-3 pt-2.5"
            style={{ color: "var(--tn-text-muted)", borderTop: "1px solid var(--tn-border)" }}
          >
            {hint}
          </div>
        )}
      </div>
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
      <span className="text-[12.5px] font-medium" style={{ color: "var(--tn-text-secondary)" }}>
        {label}
      </span>
      {children}
      {hint && (
        <span className="text-[11.5px]" style={{ color: "var(--tn-text-muted)" }}>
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
  return (
    <button
      type="button"
      onClick={() => onChange(!checked)}
      className="inline-flex items-center gap-2.5 text-[13.5px] cursor-pointer"
      style={{ color: "var(--tn-text)" }}
      aria-pressed={checked}
    >
      <span
        className="w-10 h-5.5 rounded-full relative transition-all shrink-0"
        style={{
          backgroundImage: checked ? "linear-gradient(115deg, var(--tn-accent), var(--tn-accent-2))" : undefined,
          backgroundColor: checked ? undefined : "var(--tn-surface-hover)",
          border: "1px solid var(--tn-border-strong)",
          boxShadow: checked ? "0 0 12px -2px var(--tn-accent-glow)" : undefined
        }}
      >
        <span
          className={`absolute top-0.5 w-4 h-4 rounded-full transition-all ${checked ? "left-[20px]" : "left-0.5"}`}
          style={{ backgroundColor: checked ? "var(--tn-on-accent)" : "var(--tn-text-muted)" }}
        />
      </span>
      <span>{label}</span>
    </button>
  );
}

export function EmptyState({
  title,
  body,
  action
}: {
  title: string;
  body: string;
  action?: React.ReactNode;
}) {
  return (
    <div className="cw-card flex flex-col items-start gap-3">
      <div className="font-display text-[20px]" style={{ color: "var(--tn-text)" }}>
        {title}
      </div>
      <p className="text-[14px] max-w-[640px]" style={{ color: "var(--tn-text-secondary)" }}>
        {body}
      </p>
      {action}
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
      backgroundColor: "var(--tn-ok-bg)",
      color: "var(--tn-ok-text)",
      border: "1px solid var(--tn-ok-border)"
    },
    warn: {
      backgroundColor: "var(--tn-warn-bg)",
      color: "var(--tn-warn-text)",
      border: "1px solid var(--tn-warn-border)"
    },
    error: {
      backgroundColor: "var(--tn-err-bg)",
      color: "var(--tn-err-text)",
      border: "1px solid var(--tn-err-border)"
    },
    info: {
      backgroundColor: "var(--tn-info-bg)",
      color: "var(--tn-info-text)",
      border: "1px solid var(--tn-info-border)"
    }
  };
  return (
    <div className="rounded-[12px] px-4 py-3 text-[13.5px] backdrop-blur-md" style={styles[tone]}>
      {children}
    </div>
  );
}
