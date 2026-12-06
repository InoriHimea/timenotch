"use client";

import React, { createContext, useContext, useEffect, useMemo, useState } from "react";

export type SurfaceMode = "dark" | "light";

export type AccentThemeId = "mint" | "amber" | "cyan" | "violet" | "emerald" | "coral" | "rose";

export interface AccentPreset {
  id: AccentThemeId;
  name: string;
  tagline: string;
  swatch: string;
  swatch2: string;
  accent: string;
  accent2: string;
  accentHover: string;
  accentTextLight: string;
  accentTextDark: string;
  accentSoftLight: string;
  accentSoftDark: string;
  accentSoft2: string;
  accentGlow: string;
  onAccent: string;
}

export const ACCENT_PRESETS: AccentPreset[] = [
  {
    id: "mint",
    name: "Tofa 翠青",
    tagline: "影院黑 · 极净海报墙",
    swatch: "#2dd4bf",
    swatch2: "#10b981",
    accent: "#14b8a6",
    accent2: "#10b981",
    accentHover: "#0d9488",
    accentTextLight: "#0f766e",
    accentTextDark: "#2dd4bf",
    accentSoftLight: "rgba(20, 184, 166, 0.12)",
    accentSoftDark: "rgba(45, 212, 191, 0.16)",
    accentSoft2: "rgba(16, 185, 129, 0.10)",
    accentGlow: "rgba(45, 212, 191, 0.30)",
    onAccent: "#052e2b"
  },
  {
    id: "amber",
    name: "胶片琥珀",
    tagline: "暖纸 · 专业剪辑台",
    swatch: "#d97706",
    swatch2: "#b45309",
    accent: "#d97706",
    accent2: "#b45309",
    accentHover: "#b45309",
    accentTextLight: "#b45309",
    accentTextDark: "#fbbf24",
    accentSoftLight: "rgba(217, 119, 6, 0.12)",
    accentSoftDark: "rgba(245, 158, 11, 0.16)",
    accentSoft2: "rgba(180, 83, 9, 0.09)",
    accentGlow: "rgba(217, 119, 6, 0.28)",
    onAccent: "#ffffff"
  },
  {
    id: "cyan",
    name: "CrossWatch 冰青",
    tagline: "冰青 · 状态强调",
    swatch: "#06b6d4",
    swatch2: "#3b82f6",
    accent: "#06b6d4",
    accent2: "#3b82f6",
    accentHover: "#0891b2",
    accentTextLight: "#0e7490",
    accentTextDark: "#22d3ee",
    accentSoftLight: "rgba(6, 182, 212, 0.12)",
    accentSoftDark: "rgba(6, 182, 212, 0.16)",
    accentSoft2: "rgba(59, 130, 246, 0.10)",
    accentGlow: "rgba(6, 182, 212, 0.28)",
    onAccent: "#ffffff"
  },
  {
    id: "violet",
    name: "Jellyfin 幻紫",
    tagline: "幻紫 · 状态强调",
    swatch: "#7c3aed",
    swatch2: "#a855f7",
    accent: "#7c3aed",
    accent2: "#a855f7",
    accentHover: "#6d28d9",
    accentTextLight: "#6d28d9",
    accentTextDark: "#c4b5fd",
    accentSoftLight: "rgba(124, 58, 237, 0.11)",
    accentSoftDark: "rgba(124, 58, 237, 0.17)",
    accentSoft2: "rgba(168, 85, 247, 0.09)",
    accentGlow: "rgba(124, 58, 237, 0.28)",
    onAccent: "#ffffff"
  },
  {
    id: "emerald",
    name: "Silo 翡翠",
    tagline: "翡翠 · 状态强调",
    swatch: "#059669",
    swatch2: "#10b981",
    accent: "#059669",
    accent2: "#10b981",
    accentHover: "#047857",
    accentTextLight: "#047857",
    accentTextDark: "#34d399",
    accentSoftLight: "rgba(5, 150, 105, 0.11)",
    accentSoftDark: "rgba(16, 185, 129, 0.16)",
    accentSoft2: "rgba(16, 185, 129, 0.09)",
    accentGlow: "rgba(5, 150, 105, 0.26)",
    onAccent: "#ffffff"
  },
  {
    id: "coral",
    name: "珊瑚朱砂",
    tagline: "暖橙红 · 状态强调",
    swatch: "#ea580c",
    swatch2: "#dc2626",
    accent: "#ea580c",
    accent2: "#dc2626",
    accentHover: "#c2410c",
    accentTextLight: "#c2410c",
    accentTextDark: "#fb923c",
    accentSoftLight: "rgba(234, 88, 12, 0.11)",
    accentSoftDark: "rgba(234, 88, 12, 0.16)",
    accentSoft2: "rgba(220, 38, 38, 0.08)",
    accentGlow: "rgba(234, 88, 12, 0.26)",
    onAccent: "#ffffff"
  },
  {
    id: "rose",
    name: "Tofa 绯樱",
    tagline: "绯红 · 状态强调",
    swatch: "#e11d48",
    swatch2: "#be123c",
    accent: "#e11d48",
    accent2: "#be123c",
    accentHover: "#be123c",
    accentTextLight: "#be123c",
    accentTextDark: "#fb7185",
    accentSoftLight: "rgba(225, 29, 72, 0.10)",
    accentSoftDark: "rgba(244, 63, 94, 0.16)",
    accentSoft2: "rgba(190, 18, 60, 0.08)",
    accentGlow: "rgba(225, 29, 72, 0.26)",
    onAccent: "#ffffff"
  }
];

const STORAGE_MODE_KEY = "timenotch.surface";
const STORAGE_ACCENT_KEY = "timenotch.accent";

interface ThemeContextValue {
  mode: SurfaceMode;
  accent: AccentThemeId;
  preset: AccentPreset;
  setMode: (mode: SurfaceMode) => void;
  toggleMode: () => void;
  setAccent: (accent: AccentThemeId) => void;
}

const ThemeContext = createContext<ThemeContextValue | null>(null);

function applyThemeToDom(mode: SurfaceMode, accent: AccentThemeId) {
  if (typeof document === "undefined") return;
  const root = document.documentElement;
  root.dataset.theme = mode;
  root.dataset.accent = accent;
  const p = ACCENT_PRESETS.find((x) => x.id === accent) ?? ACCENT_PRESETS[0];
  const accentText = mode === "light" ? p.accentTextLight : p.accentTextDark;
  const accentSoft = mode === "light" ? p.accentSoftLight : p.accentSoftDark;

  // Sync both new design tokens (--accent*) and legacy (--tn-accent*)
  root.style.setProperty("--accent", p.accent);
  root.style.setProperty("--accent-2", p.accent2);
  root.style.setProperty("--accent-hover", p.accentHover);
  root.style.setProperty("--accent-text", accentText);
  root.style.setProperty("--accent-soft", accentSoft);
  root.style.setProperty("--accent-soft-2", p.accentSoft2);
  root.style.setProperty("--accent-glow", p.accentGlow);
  root.style.setProperty("--on-accent", p.onAccent);

  root.style.setProperty("--tn-accent", p.accent);
  root.style.setProperty("--tn-accent-2", p.accent2);
  root.style.setProperty("--tn-accent-hover", p.accentHover);
  root.style.setProperty("--tn-accent-text", accentText);
  root.style.setProperty("--tn-accent-soft", accentSoft);
  root.style.setProperty("--tn-accent-soft-2", p.accentSoft2);
  root.style.setProperty("--tn-accent-glow", p.accentGlow);
  root.style.setProperty("--tn-on-accent", p.onAccent);
}

export function ThemeProvider({ children }: { children: React.ReactNode }) {
  const [mode, setModeState] = useState<SurfaceMode>("dark");
  const [accent, setAccentState] = useState<AccentThemeId>("mint");

  useEffect(() => {
    try {
      const savedMode = localStorage.getItem(STORAGE_MODE_KEY) as SurfaceMode | null;
      const savedAccent = localStorage.getItem(STORAGE_ACCENT_KEY) as AccentThemeId | null;
      const initialMode: SurfaceMode = savedMode === "light" || savedMode === "dark" ? savedMode : "dark";
      const initialAccent: AccentThemeId = ACCENT_PRESETS.some((p) => p.id === savedAccent)
        ? (savedAccent as AccentThemeId)
        : "mint";
      setModeState(initialMode);
      setAccentState(initialAccent);
      applyThemeToDom(initialMode, initialAccent);
    } catch {
      applyThemeToDom("dark", "mint");
    }
  }, []);

  const setMode = (next: SurfaceMode) => {
    setModeState(next);
    applyThemeToDom(next, accent);
    try {
      localStorage.setItem(STORAGE_MODE_KEY, next);
    } catch {
      // ignore storage quota errors
    }
  };

  const setAccent = (next: AccentThemeId) => {
    setAccentState(next);
    applyThemeToDom(mode, next);
    try {
      localStorage.setItem(STORAGE_ACCENT_KEY, next);
    } catch {
      // ignore storage quota errors
    }
  };

  const toggleMode = () => setMode(mode === "dark" ? "light" : "dark");

  const preset = useMemo(
    () => ACCENT_PRESETS.find((p) => p.id === accent) ?? ACCENT_PRESETS[0],
    [accent]
  );

  return (
    <ThemeContext.Provider value={{ mode, accent, preset, setMode, toggleMode, setAccent }}>
      {children}
    </ThemeContext.Provider>
  );
}

export function useTheme() {
  const ctx = useContext(ThemeContext);
  if (!ctx) {
    throw new Error("useTheme must be used inside ThemeProvider");
  }
  return ctx;
}
