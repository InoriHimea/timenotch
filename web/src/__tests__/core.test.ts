import { describe, expect, it } from "vitest";
import { formatEnumLabel, formatTimecode, parseTimecode } from "@/lib/api";
import {
  EditHistoryState,
  pushHistorySnapshot,
  redoHistorySnapshot,
  snapshotsEqual,
  undoHistorySnapshot
} from "@/components/workbench/useEditHistory";

describe("Timecode formatting and parsing", () => {
  it("formats seconds under and over one hour accurately", () => {
    expect(formatTimecode(0)).toBe("00:00.000");
    expect(formatTimecode(90.5)).toBe("01:30.500");
    expect(formatTimecode(3661.125)).toBe("01:01:01.125");
    expect(formatTimecode(-5)).toBe("00:00.000");
    expect(formatTimecode(Number.NaN)).toBe("00:00.000");
  });

  it("parses mm:ss.fff, hh:mm:ss.fff, and plain seconds", () => {
    expect(parseTimecode("01:30.500")).toBeCloseTo(90.5, 3);
    expect(parseTimecode("01:01:01.125")).toBeCloseTo(3661.125, 3);
    expect(parseTimecode("142.25")).toBeCloseTo(142.25, 3);
    expect(parseTimecode("   ")).toBeNull();
    expect(parseTimecode("invalid")).toBeNull();
  });

  it("round-trips formatted timecodes losslessly", () => {
    for (const sec of [0, 12.345, 140.62, 1470.0, 4012.789]) {
      const formatted = formatTimecode(sec);
      expect(parseTimecode(formatted)).toBeCloseTo(sec, 3);
    }
  });

  it("humanizes enum labels cleanly", () => {
    expect(formatEnumLabel("RemapToRecapPureSkip")).toBe("ED → Recap");
    expect(formatEnumLabel("SuppressSkip")).toBe("Suppress Skip");
    expect(formatEnumLabel("UnknownCustomEnum")).toContain("Unknown");
  });
});

describe("Workbench Undo / Redo history stack", () => {
  it("records deduplicated snapshots and restores in LIFO order", () => {
    let state: EditHistoryState = { past: [], future: [] };
    const snap1 = { kind: "Intro" as const, startText: "01:30.000", endText: "03:00.000" };
    const snap2 = { kind: "Intro" as const, startText: "01:31.000", endText: "03:00.000" };
    const current = { kind: "Intro" as const, startText: "01:32.000", endText: "03:00.000" };

    state = pushHistorySnapshot(state, snap1);
    state = pushHistorySnapshot(state, snap1); // duplicate ignored
    expect(state.past).toHaveLength(1);

    state = pushHistorySnapshot(state, snap2);
    expect(state.past).toHaveLength(2);

    const undo1 = undoHistorySnapshot(state, current);
    expect(undo1.restored).toEqual(snap2);
    expect(undo1.nextState.past).toHaveLength(1);
    expect(undo1.nextState.future).toEqual([current]);

    const undo2 = undoHistorySnapshot(undo1.nextState, undo1.restored!);
    expect(undo2.restored).toEqual(snap1);
    expect(undo2.nextState.past).toHaveLength(0);
    expect(undo2.nextState.future).toHaveLength(2);

    const redo1 = redoHistorySnapshot(undo2.nextState, undo2.restored!);
    expect(redo1.restored).toEqual(snap2);
    expect(snapshotsEqual(redo1.restored!, snap2)).toBe(true);
  });

  it("clears redo stack on new edit and respects maxDepth", () => {
    let state: EditHistoryState = {
      past: [{ kind: "Intro", startText: "00:10.000", endText: "01:40.000" }],
      future: [{ kind: "Intro", startText: "00:20.000", endText: "01:50.000" }]
    };

    for (let i = 0; i < 10; i++) {
      state = pushHistorySnapshot(
        state,
        { kind: "Credits", startText: `20:0${i}.000`, endText: "22:00.000" },
        5
      );
    }

    expect(state.future).toHaveLength(0);
    expect(state.past).toHaveLength(5);
  });
});
