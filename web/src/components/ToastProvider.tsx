"use client";

import React, { createContext, useCallback, useContext, useState } from "react";
import { AlertCircle, CheckCircle2, Info, X } from "lucide-react";

export type ToastTone = "ok" | "warn" | "error" | "info";

interface ToastItem {
  id: number;
  tone: ToastTone;
  message: string;
}

interface ToastContextValue {
  pushToast: (message: string, tone?: ToastTone, durationMs?: number) => void;
}

const ToastContext = createContext<ToastContextValue | null>(null);

let nextToastId = 1;

export function ToastProvider({ children }: { children: React.ReactNode }) {
  const [toasts, setToasts] = useState<ToastItem[]>([]);

  const dismiss = useCallback((id: number) => {
    setToasts((prev) => prev.filter((t) => t.id !== id));
  }, []);

  const pushToast = useCallback((message: string, tone: ToastTone = "ok", durationMs = 2600) => {
    const id = nextToastId++;
    setToasts((prev) => [...prev.slice(-3), { id, tone, message }]);
    window.setTimeout(() => {
      setToasts((prev) => prev.filter((t) => t.id !== id));
    }, durationMs);
  }, []);

  return (
    <ToastContext.Provider value={{ pushToast }}>
      {children}
      <div
        className="fixed bottom-20 lg:bottom-5 right-4 z-[60] flex flex-col gap-2 pointer-events-none max-w-[360px] w-[calc(100vw-2rem)]"
        aria-live="polite"
        aria-atomic="false"
      >
        {toasts.map((t) => {
          const Icon =
            t.tone === "ok" ? CheckCircle2 : t.tone === "error" || t.tone === "warn" ? AlertCircle : Info;
          const color =
            t.tone === "ok"
              ? "var(--ok)"
              : t.tone === "warn"
                ? "var(--warn)"
                : t.tone === "error"
                  ? "var(--danger)"
                  : "var(--accent)";
          return (
            <div
              key={t.id}
              className="tn-toast-enter pointer-events-auto flex items-center gap-2.5 rounded-[12px] px-3.5 py-2.5 text-[13px] font-medium"
              style={{
                backgroundColor: "var(--surface)",
                color: "var(--ink)",
                border: "1px solid var(--line-strong)",
                boxShadow: "var(--shadow-3)"
              }}
              role="status"
            >
              <Icon className="w-4 h-4 shrink-0" style={{ color }} />
              <span className="flex-1 leading-snug">{t.message}</span>
              <button
                type="button"
                onClick={() => dismiss(t.id)}
                className="p-1 rounded-md opacity-60 hover:opacity-100 cursor-pointer"
                aria-label="关闭提示"
                style={{ color: "var(--ink-2)" }}
              >
                <X className="w-3.5 h-3.5" />
              </button>
            </div>
          );
        })}
      </div>
    </ToastContext.Provider>
  );
}

export function useToast() {
  const ctx = useContext(ToastContext);
  if (!ctx) {
    return {
      pushToast: () => {}
    };
  }
  return ctx;
}
