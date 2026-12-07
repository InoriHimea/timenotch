"use client";

import { useCallback, useState } from "react";
import type { SegmentKind } from "@/lib/api";

export interface SegmentEditSnapshot {
  kind: SegmentKind;
  startText: string;
  endText: string;
}

export interface EditHistoryState {
  past: SegmentEditSnapshot[];
  future: SegmentEditSnapshot[];
}

export function snapshotsEqual(a: SegmentEditSnapshot, b: SegmentEditSnapshot): boolean {
  return a.kind === b.kind && a.startText === b.startText && a.endText === b.endText;
}

export function pushHistorySnapshot(
  state: EditHistoryState,
  previous: SegmentEditSnapshot,
  maxDepth = 50
): EditHistoryState {
  const last = state.past[state.past.length - 1];
  if (last && snapshotsEqual(last, previous)) {
    return state;
  }
  const nextPast = [...state.past, previous].slice(-maxDepth);
  return { past: nextPast, future: [] };
}

export function undoHistorySnapshot(
  state: EditHistoryState,
  current: SegmentEditSnapshot
): { nextState: EditHistoryState; restored: SegmentEditSnapshot | null } {
  if (state.past.length === 0) {
    return { nextState: state, restored: null };
  }
  const restored = state.past[state.past.length - 1];
  return {
    nextState: {
      past: state.past.slice(0, -1),
      future: [current, ...state.future].slice(0, 50)
    },
    restored
  };
}

export function redoHistorySnapshot(
  state: EditHistoryState,
  current: SegmentEditSnapshot
): { nextState: EditHistoryState; restored: SegmentEditSnapshot | null } {
  if (state.future.length === 0) {
    return { nextState: state, restored: null };
  }
  const restored = state.future[0];
  return {
    nextState: {
      past: [...state.past, current].slice(-50),
      future: state.future.slice(1)
    },
    restored
  };
}

export function useEditHistory(maxDepth = 50) {
  const [state, setState] = useState<EditHistoryState>({ past: [], future: [] });

  const record = useCallback(
    (previous: SegmentEditSnapshot) => {
      setState((prev) => pushHistorySnapshot(prev, previous, maxDepth));
    },
    [maxDepth]
  );

  const undo = useCallback(
    (current: SegmentEditSnapshot): SegmentEditSnapshot | null => {
      let restored: SegmentEditSnapshot | null = null;
      setState((prev) => {
        const res = undoHistorySnapshot(prev, current);
        restored = res.restored;
        return res.nextState;
      });
      return restored;
    },
    []
  );

  const redo = useCallback(
    (current: SegmentEditSnapshot): SegmentEditSnapshot | null => {
      let restored: SegmentEditSnapshot | null = null;
      setState((prev) => {
        const res = redoHistorySnapshot(prev, current);
        restored = res.restored;
        return res.nextState;
      });
      return restored;
    },
    []
  );

  const clear = useCallback(() => {
    setState({ past: [], future: [] });
  }, []);

  return {
    canUndo: state.past.length > 0,
    canRedo: state.future.length > 0,
    undoCount: state.past.length,
    redoCount: state.future.length,
    record,
    undo,
    redo,
    clear
  };
}
