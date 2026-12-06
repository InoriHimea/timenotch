"use client";

import React, { useEffect } from "react";

const RIPPLE_SELECTOR =
  ".btn, .btn-primary, .btn-ghost, .btn-secondary-link, .btn-danger-ghost";

export function InteractionEffects() {
  useEffect(() => {
    const prefersReduced = () =>
      window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;

    const handlePointerDown = (e: PointerEvent) => {
      if (prefersReduced()) return;
      const target = (e.target as HTMLElement | null)?.closest(RIPPLE_SELECTOR) as HTMLElement | null;
      if (!target || (target as HTMLButtonElement).disabled) return;

      const rect = target.getBoundingClientRect();
      const rx = `${Math.round(e.clientX - rect.left)}px`;
      const ry = `${Math.round(e.clientY - rect.top)}px`;
      target.style.setProperty("--rx", rx);
      target.style.setProperty("--ry", ry);
      target.classList.remove("is-rippling");
      // Force reflow so rapid consecutive clicks restart the ripple cleanly
      void target.offsetWidth;
      target.classList.add("is-rippling");

      window.setTimeout(() => {
        target.classList.remove("is-rippling");
      }, 480);
    };

    const handlePointerMove = (e: PointerEvent) => {
      if (e.pointerType === "touch" || prefersReduced()) return;
      const card = (e.target as HTMLElement | null)?.closest("[data-spotlight]") as HTMLElement | null;
      if (!card) return;
      const rect = card.getBoundingClientRect();
      card.style.setProperty("--mx", `${Math.round(e.clientX - rect.left)}px`);
      card.style.setProperty("--my", `${Math.round(e.clientY - rect.top)}px`);
    };

    document.addEventListener("pointerdown", handlePointerDown, { passive: true });
    document.addEventListener("pointermove", handlePointerMove, { passive: true });
    return () => {
      document.removeEventListener("pointerdown", handlePointerDown);
      document.removeEventListener("pointermove", handlePointerMove);
    };
  }, []);

  return null;
}
