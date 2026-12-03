"use client";

import React, { createContext, useContext, useEffect, useMemo, useState } from "react";

export type SurfaceMode = "dark" | "light";

export type AccentThemeId = "cyan" | "violet" | "emerald" | "amber" | "coral" | "rose";

export interface AccentPreset {
  id: AccentThemeId;
  name: string;
  tagline: string;
  swatch: string;
  swatch2: string;
  accent: string;
  accent2: string;
  accentHover: string;
  accentSoft: string;
  accentSoft2: string;
  accentGlow: string;
  onAccent: string;
}

export const ACCENT_PRESETS: AccentPreset[] = [
  {
    id: "cyan",
    name: "CrossWatch 极光青",
    tagline: "冰青 → 电光蓝",
    swatch: "#06b6d4",
    swatch2: "#3b82f6",
    accent: "#06b6d4",
    accent2: "#3b82f6",
    accentHover: "#22d3ee",
    accentSoft: "rgba(6, 182, 212, 0.16)",
    accentSoft2: "rgba(59, 130, 246, 0.14)",
    accentGlow: "rgba(6, 182, 212, 0.42)",
    onAccent: "#03131a"
  },
  {
    id: "violet",
    name: "Jellyfin 霓虹紫",
    tagline: "幻紫 → 赛博洋红",
    swatch: "#8b5cf6",
    swatch2: "#d946ef",
    accent: "#8b5cf6",
    accent2: "#d946ef",
    accentHover: "#a78bfa",
    accentSoft: "rgba(139, 92, 246, 0.18)",
    accentSoft2: "rgba(217, 70, 239, 0.14)",
    accentGlow: "rgba(139, 92, 246, 0.44)",
    onAccent: "#ffffff"
  },
  {
    id: "emerald",
    name: "Silo 矩阵翠",
    tagline: "翡翠 → 量子青",
    swatch: "#10b981",
    swatch2: "#06b6d4",
    accent: "#10b981",
    accent2: "#06b6d4",
    accentHover: "#34d399",
    accentSoft: "rgba(16, 185, 129, 0.17)",
    accentSoft2: "rgba(6, 182, 212, 0.14)",
    accentGlow: "rgba(16, 185, 129, 0.40)",
    onAccent: "#021912"
  },
  {
    id: "amber",
    name: "胶片熔金",
    tagline: "琥珀 → 炽热橙",
    swatch: "#f59e0b",
    swatch2: "#f97316",
    accent: "#f59e0b",
    accent2: "#f97316",
    accentHover: "#fbbf24",
    accentSoft: "rgba(245, 158, 11, 0.17)",
    accentSoft2: "rgba(249, 115, 22, 0.14)",
    accentGlow: "rgba(245, 158, 11, 0.42)",
    onAccent: "#1f1102"
  },
  {
    id: "coral",
    name: "珊瑚超新星",
    tagline: "珊瑚 → 绯红脉冲",
    swatch: "#ff6b52",
    swatch2: "#ec4899",
    accent: "#ff6b52",
    accent2: "#ec4899",
    accentHover: "#ff8570",
    accentSoft: "rgba(255, 107, 82, 0.17)",
    accentSoft2: "rgba(236, 72, 153, 0.14)",
    accentGlow: "rgba(255, 107, 82, 0.42)",
    onAccent: "#ffffff"
  },
  {
    id: "rose",
    name: "Tofa 绯樱光",
    tagline: "绯红 → 紫罗兰",
    swatch: "#f43f5e",
    swatch2: "#a855f7",
    accent: "#f43f5e",
    accent2: "#a855f7",
    accentHover: "#fb7185",
    accentSoft: "rgba(244, 63, 94, 0.17)",
    accentSoft2: "rgba(168, 85, 247, 0.14)",
    accentGlow: "rgba(244, 63, 94, 0.42)",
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
  root.style.setProperty("--tn-accent", p.accent);
  root.style.setProperty("--tn-accent-2", p.accent2);
  root.style.setProperty("--tn-accent-hover", p.accentHover);
  root.style.setProperty("--tn-accent-soft", p.accentSoft);
  root.style.setProperty("--tn-accent-soft-2", p.accentSoft2);
  root.style.setProperty("--tn-accent-glow", p.accentGlow);
  root.style.setProperty("--tn-on-accent", p.onAccent);
}

export function ThemeProvider({ children }: { children: React.ReactNode }) {
  const [mode, setModeState] = useState<SurfaceMode>("dark");
  const [accent, setAccentState] = useState<AccentThemeId>("cyan");

  useEffect(() => {
    try {
      const savedMode = localStorage.getItem(STORAGE_MODE_KEY) as SurfaceMode | null;
      const savedAccent = localStorage.getItem(STORAGE_ACCENT_KEY) as AccentThemeId | null;
      const initialMode: SurfaceMode = savedMode === "light" || savedMode === "dark" ? savedMode : "dark";
      const initialAccent: AccentThemeId = ACCENT_PRESETS.some((p) => p.id === savedAccent)
        ? (savedAccent as AccentThemeId)
        : "cyan";
      setModeState(initialMode);
      setAccentState(initialAccent);
      applyThemeToDom(initialMode, initialAccent);
    } catch {
      applyThemeToDom("dark", "cyan");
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
