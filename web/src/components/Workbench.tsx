"use client";

import React, { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { createPortal } from "react-dom";
import {
  Check,
  ChevronLeft,
  ChevronRight,
  Cpu,
  FastForward,
  ImageOff,
  Loader2,
  Maximize2,
  Pause,
  PictureInPicture2,
  Play,
  RefreshCw,
  RotateCcw,
  Scissors,
  Send,
  SkipBack,
  SkipForward,
  Subtitles,
  Trash2,
  Volume2,
  VolumeX,
  X
} from "lucide-react";
import {
  apiFetch,
  FileWithSegmentsRow,
  formatTimecode,
  getApiBase,
  KIND_LABELS,
  MediaFileDto,
  parseTimecode,
  PlaybackInfoDto,
  SegmentDto,
  SegmentKind,
  SegmentProvenance
} from "@/lib/api";
import { Eyebrow, KindChip, Notice, ProvenanceBadge, ProviderBadge } from "@/components/ui";
import { SEGMENT_KIND_TOKENS } from "@/components/SegmentRibbon";
import { useToast } from "@/components/ToastProvider";

interface CandidateDto {
  candidateId: string;
  kind: SegmentKind;
  startSeconds: number;
  endSeconds: number;
  durationMs: number;
  provenance: SegmentProvenance;
  badge: string;
}

interface PolicyPreview {
  connectorId: string;
  name: string;
  pluginId: string;
  overrideGlobalPolicy?: boolean;
  projected: Array<{ sourceKind: SegmentKind; targetKindName: string; startSeconds: number; endSeconds: number }>;
}

interface FileDetail {
  file: MediaFileDto;
  series?: { seriesId: string; title: string };
  segments: SegmentDto[];
  candidates: CandidateDto[];
  tombstones: Array<{ kind: SegmentKind; reason: string; createdAtUtc: string }>;
  policyPreviews: PolicyPreview[];
}

const ALL_KINDS: SegmentKind[] = ["Recap", "Intro", "Credits", "Preview", "Commercial"];
const RULER_TICKS = Array.from({ length: 21 }, (_, i) => i * 5);
const PLAYBACK_RATES = [1, 1.25, 1.5, 2, 0.5];

function useDebouncedValue<T>(value: T, delayMs: number): T {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const id = window.setTimeout(() => setDebounced(value), delayMs);
    return () => window.clearTimeout(id);
  }, [value, delayMs]);
  return debounced;
}

export function Workbench({
  mediaFileId,
  initialKind,
  initialSeekSeconds,
  seriesEpisodes = [],
  onSelectEpisode,
  onClose,
  onChanged
}: {
  mediaFileId: string;
  initialKind?: SegmentKind;
  initialSeekSeconds?: number;
  seriesEpisodes?: FileWithSegmentsRow[];
  onSelectEpisode?: (mediaFileId: string) => void;
  onClose: () => void;
  onChanged: () => void;
}) {
  const { pushToast } = useToast();
  const [detail, setDetail] = useState<FileDetail | null>(null);
  const [playbackInfo, setPlaybackInfo] = useState<PlaybackInfoDto | null>(null);
  const [activeKind, setActiveKind] = useState<SegmentKind>(initialKind ?? "Intro");
  const [startText, setStartText] = useState("");
  const [endText, setEndText] = useState("");
  const [thumbFailed, setThumbFailed] = useState<{ start: boolean; end: boolean }>({ start: false, end: false });
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ tone: "ok" | "error"; text: string } | null>(null);
  const [inspectorTab, setInspectorTab] = useState<"projections" | "candidates" | "canonical">("projections");

  // Video player state
  const videoRef = useRef<HTMLVideoElement | null>(null);
  const rulerRef = useRef<HTMLDivElement | null>(null);
  const scrubberRef = useRef<HTMLDivElement | null>(null);
  const currentTimeRef = useRef(0);
  const hudTimeRef = useRef<HTMLSpanElement | null>(null);
  const videoProgressFillRef = useRef<HTMLDivElement | null>(null);
  const videoProgressKnobRef = useRef<HTMLDivElement | null>(null);
  const videoBufferedRef = useRef<HTMLDivElement | null>(null);
  const rulerPlayheadRef = useRef<HTMLDivElement | null>(null);
  const rulerPlayedFillRef = useRef<HTMLDivElement | null>(null);
  const rulerPlayheadLabelRef = useRef<HTMLSpanElement | null>(null);
  const lastReactTimeSyncRef = useRef(0);
  const hevcFallbackTriedRef = useRef(false);

  const [streamOffsetSec, setStreamOffsetSec] = useState(0);
  const [streamKey, setStreamKey] = useState(0);
  const [currentTimeSec, setCurrentTimeSec] = useState(0);
  const [isPlaying, setIsPlaying] = useState(false);
  const [isBuffering, setIsBuffering] = useState(false);
  const [isMuted, setIsMuted] = useState(false);
  const [volume, setVolume] = useState(1);
  const [playbackRate, setPlaybackRate] = useState(1);
  const [forceTranscode, setForceTranscode] = useState(false);
  const [selectedAudioTrack, setSelectedAudioTrack] = useState<number>(0);
  const [selectedSubtitleTrack, setSelectedSubtitleTrack] = useState<string>("auto");
  const [subtitlesEnabled, setSubtitlesEnabled] = useState(true);
  const [actionBusy, setActionBusy] = useState<"analyze" | "project" | null>(null);
  const [videoError, setVideoError] = useState<string | null>(null);
  const [testSkipActive, setTestSkipActive] = useState(false);
  const [draggingHandle, setDraggingHandle] = useState<"start" | "end" | null>(null);
  const [scrubbingBar, setScrubbingBar] = useState<"video" | "ruler" | null>(null);
  const [hoverTime, setHoverTime] = useState<{ source: "video" | "ruler"; sec: number; pct: number } | null>(null);

  const supportsHevcMp4 = useMemo(() => {
    if (typeof document === "undefined") return false;
    try {
      const probe = document.createElement("video");
      return (
        probe.canPlayType('video/mp4; codecs="hvc1.1.6.L120.90"') !== "" ||
        probe.canPlayType('video/mp4; codecs="hvc1.2.4.L120.90"') !== ""
      );
    } catch {
      return false;
    }
  }, []);

  const pendingAutoPlayRef = useRef(false);
  const pendingDirectSeekRef = useRef<number | null>(null);
  const pendingScrubTargetRef = useRef<number | null>(null);

  // Lock background page scroll while Cinema Studio modal is open
  useEffect(() => {
    const prev = document.body.style.overflow;
    document.body.style.overflow = "hidden";
    return () => {
      document.body.style.overflow = prev;
    };
  }, []);

  const load = useCallback(async () => {
    const [d, pb] = await Promise.all([
      apiFetch<FileDetail>(`/files/${mediaFileId}`),
      apiFetch<PlaybackInfoDto>(`/files/${mediaFileId}/playback-info`).catch(() => null)
    ]);
    setDetail(d);
    setPlaybackInfo(pb);
    return { d, pb };
  }, [mediaFileId]);

  const selectKind = useCallback(
    (kind: SegmentKind, d: FileDetail | null = detail) => {
      setActiveKind(kind);
      const seg = d?.segments.find((s) => s.kind === kind);
      setStartText(seg ? formatTimecode(seg.startSeconds) : "");
      setEndText(seg ? formatTimecode(seg.endSeconds) : "");
      setThumbFailed({ start: false, end: false });
      setMessage(null);
    },
    [detail]
  );

  useEffect(() => {
    setDetail(null);
    setPlaybackInfo(null);
    setStartText("");
    setEndText("");
    setMessage(null);
    setVideoError(null);
    setIsPlaying(false);
    setTestSkipActive(false);
    setStreamOffsetSec(0);
    setCurrentTimeSec(0);
    currentTimeRef.current = 0;
    hevcFallbackTriedRef.current = false;
    setForceTranscode(false);
    setSelectedAudioTrack(0);
    setSelectedSubtitleTrack("auto");
    setStreamKey((k) => k + 1);

    load()
      .then(({ d, pb }) => {
        if (pb?.subtitleTracks && pb.subtitleTracks.length > 0) {
          const defSub = pb.subtitleTracks.find((t) => t.isDefault) ?? pb.subtitleTracks[0];
          setSelectedSubtitleTrack(defSub.trackId);
          setSubtitlesEnabled(true);
        } else {
          setSelectedSubtitleTrack("off");
        }
        const chosen =
          (initialKind && d.segments.find((s) => s.kind === initialKind)?.kind) ??
          initialKind ??
          d.segments[0]?.kind ??
          "Intro";
        selectKind(chosen, d);

        const targetSeek =
          typeof initialSeekSeconds === "number" && initialSeekSeconds > 0 ? initialSeekSeconds : null;
        if (targetSeek !== null && pb?.fileExists) {
          if (pb.directPlay) {
            pendingDirectSeekRef.current = targetSeek;
          } else {
            setStreamOffsetSec(targetSeek);
            setCurrentTimeSec(targetSeek);
            setStreamKey((k) => k + 1);
          }
        }
      })
      .catch((e) => setMessage({ tone: "error", text: e instanceof Error ? e.message : "加载失败" }));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mediaFileId]);

  const currentPlaybackInfo = playbackInfo?.mediaFileId === mediaFileId ? playbackInfo : null;
  const audioTracks = currentPlaybackInfo?.audioTracks ?? [];
  const subtitleTracks = currentPlaybackInfo?.subtitleTracks ?? [];
  const effectiveDirectPlay = Boolean(
    currentPlaybackInfo?.directPlay && !forceTranscode && selectedAudioTrack === 0
  );
  const effectiveHevcCopy = Boolean(
    !effectiveDirectPlay &&
      !forceTranscode &&
      currentPlaybackInfo?.canRemuxHevcCopy &&
      supportsHevcMp4
  );
  const effectiveH264Remux = Boolean(
    !effectiveDirectPlay && !forceTranscode && currentPlaybackInfo?.canRemuxVideoCopy
  );

  const durationSec = Math.max(
    currentPlaybackInfo?.durationSeconds ?? 0,
    (detail?.file.durationMs ?? 0) / 1000
  );

  const syncPlayheadDom = useCallback(
    (absSec: number) => {
      const clamped = Math.max(0, Math.min(durationSec || absSec, absSec));
      currentTimeRef.current = clamped;
      const pct = durationSec > 0 ? Math.max(0, Math.min(100, (clamped / durationSec) * 100)) : 0;
      const pctStr = `${pct.toFixed(4)}%`;
      const tc = formatTimecode(clamped);

      if (hudTimeRef.current) hudTimeRef.current.textContent = tc;
      if (videoProgressFillRef.current) videoProgressFillRef.current.style.width = pctStr;
      if (videoProgressKnobRef.current) videoProgressKnobRef.current.style.left = pctStr;
      if (rulerPlayheadRef.current) rulerPlayheadRef.current.style.left = pctStr;
      if (rulerPlayedFillRef.current) rulerPlayedFillRef.current.style.width = pctStr;
      if (rulerPlayheadLabelRef.current) rulerPlayheadLabelRef.current.textContent = tc;
    },
    [durationSec]
  );

  // 60 FPS smooth playhead loop driven directly on DOM refs (zero full-component React re-render spam)
  useEffect(() => {
    if (!isPlaying) return;
    let rafId = 0;

    const tick = (now: number) => {
      const v = videoRef.current;
      if (v && !v.paused && !scrubbingBar) {
        const raw = v.currentTime;
        const abs = effectiveDirectPlay ? raw : streamOffsetSec + raw;
        const clamped = Math.max(0, Math.min(durationSec || abs, abs));
        syncPlayheadDom(clamped);

        if (videoBufferedRef.current && durationSec > 0 && v.buffered.length > 0) {
          const bufEnd = v.buffered.end(v.buffered.length - 1);
          const absBuf = effectiveDirectPlay ? bufEnd : streamOffsetSec + bufEnd;
          const bufPct = Math.max(0, Math.min(100, (absBuf / durationSec) * 100));
          videoBufferedRef.current.style.width = `${bufPct.toFixed(3)}%`;
        }

        if (now - lastReactTimeSyncRef.current >= 220) {
          lastReactTimeSyncRef.current = now;
          setCurrentTimeSec(clamped);
        }
      }
      rafId = window.requestAnimationFrame(tick);
    };

    rafId = window.requestAnimationFrame(tick);
    return () => window.cancelAnimationFrame(rafId);
  }, [isPlaying, effectiveDirectPlay, streamOffsetSec, durationSec, scrubbingBar, syncPlayheadDom]);

  const apiBase = getApiBase();

  const videoSrc = useMemo(() => {
    if (!currentPlaybackInfo?.fileExists) return "";
    if (effectiveDirectPlay) {
      return `${apiBase}/files/${mediaFileId}/stream`;
    }
    const qs = new URLSearchParams();
    if (streamOffsetSec > 0.05) {
      qs.set("start", streamOffsetSec.toFixed(3));
    }
    if (forceTranscode) {
      qs.set("transcode", "true");
    } else if (effectiveHevcCopy) {
      qs.set("hevcCopy", "true");
    }
    if (selectedAudioTrack > 0) {
      qs.set("audioTrack", String(selectedAudioTrack));
    }
    qs.set("t", String(streamKey));
    return `${apiBase}/files/${mediaFileId}/stream?${qs.toString()}`;
  }, [apiBase, mediaFileId, currentPlaybackInfo, effectiveDirectPlay, effectiveHevcCopy, forceTranscode, selectedAudioTrack, streamOffsetSec, streamKey]);

  const subtitleSrc = useMemo(() => {
    if (!currentPlaybackInfo?.hasSubtitles || !subtitlesEnabled || selectedSubtitleTrack === "off") return null;
    if (selectedSubtitleTrack && selectedSubtitleTrack !== "auto") {
      return `${apiBase}/files/${mediaFileId}/subtitles.vtt?track=${encodeURIComponent(selectedSubtitleTrack)}`;
    }
    return `${apiBase}/files/${mediaFileId}/subtitles.vtt`;
  }, [apiBase, mediaFileId, currentPlaybackInfo?.hasSubtitles, subtitlesEnabled, selectedSubtitleTrack]);

  useEffect(() => {
    const v = videoRef.current;
    if (v) {
      v.volume = volume;
    }
  }, [volume]);

  const restartStreamAtCurrentTime = useCallback(
    (nextForceTranscode: boolean, nextAudioTrack: number) => {
      const wasPlaying = isPlaying;
      setForceTranscode(nextForceTranscode);
      setSelectedAudioTrack(nextAudioTrack);
      setVideoError(null);
      const willBeDirect = Boolean(currentPlaybackInfo?.directPlay && !nextForceTranscode && nextAudioTrack === 0);
      if (willBeDirect) {
        pendingDirectSeekRef.current = currentTimeSec;
        pendingAutoPlayRef.current = wasPlaying;
        setStreamOffsetSec(0);
      } else {
        setStreamOffsetSec(currentTimeSec);
        pendingAutoPlayRef.current = wasPlaying;
        setIsBuffering(true);
      }
      setStreamKey((k) => k + 1);
    },
    [currentPlaybackInfo?.directPlay, currentTimeSec, isPlaying]
  );

  async function handleReanalyzeEpisode() {
    setActionBusy("analyze");
    try {
      const res = await apiFetch<{ canonicalSegmentsSaved: number; projectedOperations: number }>(
        `/files/${mediaFileId}/analyze`,
        {
          method: "POST",
          body: JSON.stringify({ mode: "RebuildAuto", preserveManualSegments: true })
        }
      );
      await load();
      onChanged();
      pushToast(`本集重分析完成：落库 ${res.canonicalSegmentsSaved} 条时间轴，投射 ${res.projectedOperations} 次`, "ok");
    } catch (e) {
      pushToast(e instanceof Error ? e.message : "单集重分析失败", "error");
    } finally {
      setActionBusy(null);
    }
  }

  async function handleProjectEpisode() {
    setActionBusy("project");
    try {
      const res = await apiFetch<{ projectedOperations: number; failedOperations: number }>(
        `/files/${mediaFileId}/project`,
        {
          method: "POST",
          body: JSON.stringify({ force: true })
        }
      );
      await load();
      pushToast(
        `本集定向投射完成：成功 ${res.projectedOperations} 次` +
          (res.failedOperations > 0 ? `（${res.failedOperations} 次失败）` : ""),
        res.failedOperations > 0 ? "warn" : "ok"
      );
    } catch (e) {
      pushToast(e instanceof Error ? e.message : "单集投射失败", "error");
    } finally {
      setActionBusy(null);
    }
  }

  const seekTo = useCallback(
    (targetSeconds: number, autoPlay?: boolean) => {
      const clamped = Math.max(0, Math.min(durationSec || Infinity, targetSeconds));
      const video = videoRef.current;
      syncPlayheadDom(clamped);
      setCurrentTimeSec(clamped);
      setVideoError(null);

      if (!currentPlaybackInfo?.fileExists || !video) return;

      const shouldPlay = autoPlay ?? !video.paused;

      if (effectiveDirectPlay) {
        try {
          video.currentTime = clamped;
          if (shouldPlay) {
            void video.play().catch(() => {});
          }
        } catch {
          pendingDirectSeekRef.current = clamped;
          pendingAutoPlayRef.current = shouldPlay;
        }
        return;
      }

      // Fragmented MP4 remux/transcode stream:
      // If target is inside already-buffered window, seek natively without restarting FFmpeg!
      const rel = clamped - streamOffsetSec;
      if (rel >= 0 && video.seekable.length > 0) {
        const sStart = video.seekable.start(0);
        const sEnd = video.seekable.end(video.seekable.length - 1);
        if (rel >= sStart && rel <= sEnd - 0.15) {
          video.currentTime = rel;
          if (shouldPlay) {
            void video.play().catch(() => {});
          }
          return;
        }
      }

      // Otherwise restart server stream cleanly at exact target timestamp
      pendingAutoPlayRef.current = shouldPlay;
      setIsBuffering(true);
      setStreamOffsetSec(clamped);
      setStreamKey((k) => k + 1);
    },
    [durationSec, currentPlaybackInfo, effectiveDirectPlay, streamOffsetSec, syncPlayheadDom]
  );

  const togglePlayPause = useCallback(() => {
    const video = videoRef.current;
    if (!video || !playbackInfo?.fileExists) return;
    if (video.paused) {
      void video.play().catch(() => {});
    } else {
      video.pause();
    }
  }, [playbackInfo?.fileExists]);

  // Apply subtitle mode & playback rate changes to <video>
  useEffect(() => {
    const video = videoRef.current;
    if (!video) return;
    video.playbackRate = playbackRate;
  }, [playbackRate, videoSrc]);

  useEffect(() => {
    const video = videoRef.current;
    if (!video || !video.textTracks || video.textTracks.length === 0) return;
    for (let i = 0; i < video.textTracks.length; i++) {
      video.textTracks[i].mode = subtitlesEnabled ? "showing" : "hidden";
    }
  }, [subtitlesEnabled, videoSrc]);

  const previewStart = parseTimecode(startText);
  const previewEnd = parseTimecode(endText);
  const debouncedStart = useDebouncedValue(previewStart, 280);
  const debouncedEnd = useDebouncedValue(previewEnd, 280);
  const thumbBase = `${apiBase}/files/${mediaFileId}/thumbnail?t=`;

  // Auto-skip check during "Test Skip" preview mode
  useEffect(() => {
    if (!testSkipActive || !isPlaying || previewStart === null || previewEnd === null || previewEnd <= previewStart) {
      return;
    }
    if (currentTimeSec >= previewStart && currentTimeSec < previewEnd - 0.25) {
      setTestSkipActive(false);
      seekTo(previewEnd, true);
      pushToast(
        `试看跳过：${SEGMENT_KIND_TOKENS[activeKind]?.short ?? activeKind} (${(previewEnd - previewStart).toFixed(1)}s) → ${formatTimecode(previewEnd)}`,
        "ok",
        2400
      );
    }
  }, [testSkipActive, isPlaying, currentTimeSec, previewStart, previewEnd, activeKind, seekTo, pushToast]);

  // Detect active segment under playhead for live Tofa-style "Skip Segment" HUD pill
  const activePlayheadSegment = useMemo(() => {
    if (previewStart !== null && previewEnd !== null && previewEnd > previewStart) {
      if (currentTimeSec >= previewStart - 0.05 && currentTimeSec < previewEnd - 0.15) {
        return { kind: activeKind, startSeconds: previewStart, endSeconds: previewEnd };
      }
    }
    const found = (detail?.segments ?? []).find(
      (s) => currentTimeSec >= s.startSeconds - 0.05 && currentTimeSec < s.endSeconds - 0.15
    );
    return found ? { kind: found.kind, startSeconds: found.startSeconds, endSeconds: found.endSeconds } : null;
  }, [activeKind, currentTimeSec, detail?.segments, previewEnd, previewStart]);

  function adoptCandidate(c: CandidateDto) {
    setActiveKind(c.kind);
    setStartText(formatTimecode(c.startSeconds));
    setEndText(formatTimecode(c.endSeconds));
    setThumbFailed({ start: false, end: false });
    seekTo(c.startSeconds, false);
  }

  function nudge(which: "start" | "end", delta: number) {
    const current = parseTimecode(which === "start" ? startText : endText) ?? currentTimeSec;
    const next = Math.max(0, Math.min(durationSec || Infinity, current + delta));
    (which === "start" ? setStartText : setEndText)(formatTimecode(next));
    setThumbFailed((prev) => ({ ...prev, [which]: false }));
  }

  function markFromPlayhead(which: "start" | "end") {
    const ts = Math.max(0, Math.min(durationSec || Infinity, Math.round(currentTimeRef.current * 1000) / 1000));
    if (which === "start") {
      setStartText(formatTimecode(ts));
      setThumbFailed((prev) => ({ ...prev, start: false }));
      pushToast(`已将当前播放位置 ${formatTimecode(ts)} 设为入点 (IN)`, "info", 1800);
    } else {
      setEndText(formatTimecode(ts));
      setThumbFailed((prev) => ({ ...prev, end: false }));
      pushToast(`已将当前播放位置 ${formatTimecode(ts)} 设为出点 (OUT)`, "info", 1800);
    }
  }

  function handleTestSkipPreview() {
    if (previewStart === null || previewEnd === null || previewEnd <= previewStart) {
      setMessage({ tone: "error", text: "请先设置有效的入点与出点后再试看跳过效果。" });
      return;
    }
    const preRoll = Math.max(0, previewStart - 2.5);
    setTestSkipActive(true);
    seekTo(preRoll, true);
  }

  // Keyboard shortcuts: Space play/pause, I/O mark IN/OUT, Q/E jump to IN/OUT, [ ] / , . nudge, Cmd+S save, Esc close
  // Bound ONCE on mount via ref so 60 FPS playback never re-attaches global listeners!
  const keyDownHandlerRef = useRef<(e: KeyboardEvent) => void>(() => {});
  keyDownHandlerRef.current = (e: KeyboardEvent) => {
    if ((e.metaKey || e.ctrlKey) && e.key.toLowerCase() === "s") {
      e.preventDefault();
      if (!busy) void save();
      return;
    }
    const tag = (e.target as HTMLElement | null)?.tagName;
    if (tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT") {
      return;
    }
    if (e.key === "Escape") {
      e.preventDefault();
      onClose();
      return;
    }
    if (e.key === " " || e.code === "Space") {
      e.preventDefault();
      togglePlayPause();
      return;
    }
    const lower = e.key.toLowerCase();
    if (lower === "i") {
      e.preventDefault();
      markFromPlayhead("start");
      return;
    }
    if (lower === "o") {
      e.preventDefault();
      markFromPlayhead("end");
      return;
    }
    if (lower === "q" && previewStart !== null) {
      e.preventDefault();
      seekTo(previewStart);
      return;
    }
    if (lower === "e" && previewEnd !== null) {
      e.preventDefault();
      seekTo(previewEnd);
      return;
    }
    if (e.key === "ArrowLeft") {
      e.preventDefault();
      seekTo(Math.max(0, currentTimeRef.current - (e.shiftKey ? 10 : 2)));
      return;
    }
    if (e.key === "ArrowRight") {
      e.preventDefault();
      seekTo(Math.min(durationSec || Infinity, currentTimeRef.current + (e.shiftKey ? 10 : 2)));
      return;
    }
    const step = e.shiftKey ? 1 : 0.1;
    if (e.key === "[" || e.key === "{") {
      e.preventDefault();
      nudge("start", -step);
    } else if (e.key === "]" || e.key === "}") {
      e.preventDefault();
      nudge("start", step);
    } else if (e.key === "," || e.key === "<") {
      e.preventDefault();
      nudge("end", -step);
    } else if (e.key === "." || e.key === ">") {
      e.preventDefault();
      nudge("end", step);
    }
  };

  useEffect(() => {
    const listener = (e: KeyboardEvent) => keyDownHandlerRef.current(e);
    window.addEventListener("keydown", listener);
    return () => window.removeEventListener("keydown", listener);
  }, []);

  function calcTimeFromPointer(el: HTMLDivElement | null, clientX: number): { sec: number; pct: number } | null {
    if (!el || durationSec <= 0) return null;
    const rect = el.getBoundingClientRect();
    if (rect.width <= 0) return null;
    const ratio = Math.max(0, Math.min(1, (clientX - rect.left) / rect.width));
    return { sec: Math.round(ratio * durationSec * 1000) / 1000, pct: ratio * 100 };
  }

  function startScrub(source: "video" | "ruler", e: React.PointerEvent<HTMLDivElement>) {
    if (durationSec <= 0 || draggingHandle) return;
    if (source === "ruler" && (e.shiftKey || e.altKey)) {
      const pos = calcTimeFromPointer(e.currentTarget, e.clientX);
      if (!pos) return;
      if (e.shiftKey) {
        setEndText(formatTimecode(pos.sec));
        setThumbFailed((prev) => ({ ...prev, end: false }));
      } else {
        setStartText(formatTimecode(pos.sec));
        setThumbFailed((prev) => ({ ...prev, start: false }));
      }
      return;
    }
    e.preventDefault();
    e.currentTarget.setPointerCapture(e.pointerId);
    setScrubbingBar(source);
    const pos = calcTimeFromPointer(e.currentTarget, e.clientX);
    if (!pos) return;
    pendingScrubTargetRef.current = pos.sec;
    syncPlayheadDom(pos.sec);
    setHoverTime({ source, sec: pos.sec, pct: pos.pct });
    // DirectPlay MP4 can scrub video frames immediately; remux/transcode commits on pointer-up to avoid spawning FFmpeg per pixel
    if (effectiveDirectPlay && videoRef.current) {
      try {
        videoRef.current.currentTime = pos.sec;
      } catch {
        // ignore while metadata loading
      }
    }
  }

  function moveScrub(source: "video" | "ruler", e: React.PointerEvent<HTMLDivElement>) {
    const pos = calcTimeFromPointer(e.currentTarget, e.clientX);
    if (!pos) return;
    setHoverTime({ source, sec: pos.sec, pct: pos.pct });
    if (scrubbingBar !== source) return;
    pendingScrubTargetRef.current = pos.sec;
    syncPlayheadDom(pos.sec);
    if (effectiveDirectPlay && videoRef.current) {
      try {
        videoRef.current.currentTime = pos.sec;
      } catch {
        // ignore
      }
    }
  }

  function endScrub(source: "video" | "ruler", e: React.PointerEvent<HTMLDivElement>) {
    if (scrubbingBar !== source) return;
    if (e.currentTarget.hasPointerCapture(e.pointerId)) {
      e.currentTarget.releasePointerCapture(e.pointerId);
    }
    setScrubbingBar(null);
    const target = pendingScrubTargetRef.current;
    pendingScrubTargetRef.current = null;
    if (target !== null) {
      seekTo(target);
    }
  }

  function updateHandleFromPointer(which: "start" | "end", clientX: number) {
    if (!rulerRef.current || durationSec <= 0) return;
    const rect = rulerRef.current.getBoundingClientRect();
    const ratio = Math.max(0, Math.min(1, (clientX - rect.left) / rect.width));
    let ts = Math.round(ratio * durationSec * 1000) / 1000;
    const curStart = parseTimecode(startText);
    const curEnd = parseTimecode(endText);

    if (which === "start") {
      if (curEnd !== null && curEnd > 0.2) {
        ts = Math.min(ts, Math.max(0, curEnd - 0.1));
      }
      setStartText(formatTimecode(ts));
      setThumbFailed((prev) => ({ ...prev, start: false }));
    } else {
      if (curStart !== null) {
        ts = Math.max(ts, Math.min(durationSec, curStart + 0.1));
      }
      setEndText(formatTimecode(ts));
      setThumbFailed((prev) => ({ ...prev, end: false }));
    }
  }

  function startDragHandle(which: "start" | "end", e: React.PointerEvent<HTMLDivElement>) {
    e.stopPropagation();
    e.preventDefault();
    e.currentTarget.setPointerCapture(e.pointerId);
    setDraggingHandle(which);
    updateHandleFromPointer(which, e.clientX);
  }

  function moveDragHandle(which: "start" | "end", e: React.PointerEvent<HTMLDivElement>) {
    if (draggingHandle !== which) return;
    e.stopPropagation();
    updateHandleFromPointer(which, e.clientX);
  }

  function endDragHandle(e: React.PointerEvent<HTMLDivElement>) {
    if (draggingHandle === null) return;
    e.stopPropagation();
    if (e.currentTarget.hasPointerCapture(e.pointerId)) {
      e.currentTarget.releasePointerCapture(e.pointerId);
    }
    setDraggingHandle(null);
  }

  async function save() {
    const s = parseTimecode(startText);
    const e = parseTimecode(endText);
    if (s === null || e === null || e <= s) {
      setMessage({
        tone: "error",
        text: "时间码格式无效，或结束时间不晚于开始时间。支持 mm:ss.fff、hh:mm:ss.fff 或纯秒数。"
      });
      return;
    }
    if (durationSec > 0 && e > durationSec + 0.05) {
      setMessage({ tone: "error", text: `结束时间超出视频总时长 ${formatTimecode(durationSec)}。` });
      return;
    }
    setBusy(true);
    try {
      await apiFetch(`/files/${mediaFileId}/segments`, {
        method: "PUT",
        body: JSON.stringify({ kind: activeKind, startSeconds: s, endSeconds: e })
      });
      await load();
      onChanged();
      const okMsg = `${KIND_LABELS[activeKind]} 已锁定为人工确认，并已下发到已启用的连接器。`;
      setMessage({ tone: "ok", text: okMsg });
      pushToast(okMsg, "ok");
    } catch (err) {
      setMessage({ tone: "error", text: err instanceof Error ? err.message : "保存失败" });
    } finally {
      setBusy(false);
    }
  }

  async function remove() {
    if (!window.confirm(`确定删除 ${KIND_LABELS[activeKind]} 并写入墓碑吗？\n写入墓碑后，后续自动分析将不再生成该类型片段。`)) {
      return;
    }
    setBusy(true);
    try {
      await apiFetch(`/files/${mediaFileId}/segments/${activeKind}`, { method: "DELETE" });
      await load();
      onChanged();
      setStartText("");
      setEndText("");
      const msg = `已删除 ${KIND_LABELS[activeKind]}，并写入墓碑保护。`;
      setMessage({ tone: "ok", text: msg });
      pushToast(msg, "info");
    } catch (err) {
      setMessage({ tone: "error", text: err instanceof Error ? err.message : "删除失败" });
    } finally {
      setBusy(false);
    }
  }

  async function clearTombstone(kind: SegmentKind) {
    setBusy(true);
    try {
      await apiFetch(`/files/${mediaFileId}/tombstones/${kind}`, { method: "DELETE" });
      await load();
      onChanged();
      const msg = `已撤销 ${KIND_LABELS[kind]} 墓碑，后续扫描可重新分析。`;
      setMessage({ tone: "ok", text: msg });
      pushToast(msg, "ok");
    } catch (err) {
      setMessage({ tone: "error", text: err instanceof Error ? err.message : "撤销墓碑失败" });
    } finally {
      setBusy(false);
    }
  }

  const timelineSegments = useMemo(() => detail?.segments ?? [], [detail]);
  const spanSec =
    previewStart !== null && previewEnd !== null && previewEnd > previewStart ? previewEnd - previewStart : null;

  // Episode switcher prev/next calculation
  const currentEpisodeIndex = useMemo(
    () => seriesEpisodes.findIndex((r) => r.file.mediaFileId === mediaFileId),
    [seriesEpisodes, mediaFileId]
  );
  const prevEpisode = currentEpisodeIndex > 0 ? seriesEpisodes[currentEpisodeIndex - 1] : null;
  const nextEpisode =
    currentEpisodeIndex >= 0 && currentEpisodeIndex < seriesEpisodes.length - 1
      ? seriesEpisodes[currentEpisodeIndex + 1]
      : null;

  const epCode =
    detail?.file.seasonNumber != null && detail?.file.episodeNumber != null
      ? `S${String(detail.file.seasonNumber).padStart(2, "0")}E${String(detail.file.episodeNumber).padStart(2, "0")}`
      : null;

  const studioContent = (
    <div
      className="tn-studio-backdrop"
      role="dialog"
      aria-modal="true"
      aria-label="播放与片段精修工作台"
      onClick={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <div className="tn-studio-shell">
        {/* Top Studio Bar with Series Context & Prev/Next Episode Switcher */}
        <div className="px-4 sm:px-5 py-3 border-b border-white/10 flex flex-wrap items-center justify-between gap-3 shrink-0 bg-[#0d111b]">
          <div className="flex items-center gap-3 min-w-0">
            <div
              className="w-8 h-8 rounded-[9px] flex items-center justify-center shrink-0"
              style={{
                backgroundColor: "var(--accent-soft)",
                border: "1px solid color-mix(in srgb, var(--accent) 34%, transparent)",
                color: "var(--accent-text)"
              }}
            >
              <Scissors className="w-4 h-4" />
            </div>
            <div className="min-w-0">
              <div className="flex items-center gap-2 flex-wrap">
                <span className="font-display text-[15.5px] sm:text-[17px] text-white truncate">
                  {detail?.series?.title ?? detail?.file.seriesTitle ?? "加载中…"}
                </span>
                {epCode && (
                  <span
                    className="font-mono-tech text-[11px] font-bold px-1.5 py-0.5 rounded-[5px]"
                    style={{ backgroundColor: "var(--accent-soft)", color: "var(--accent-text)" }}
                  >
                    {epCode}
                  </span>
                )}
                {detail && (
                  <span className="text-[13px] text-slate-300 truncate max-w-[260px] sm:max-w-[380px]">
                    {detail.file.title}
                  </span>
                )}
              </div>
              <div className="font-mono-tech text-[10.5px] text-slate-400 flex flex-wrap items-center gap-2 mt-0.5">
                {currentPlaybackInfo?.fileExists && (
                  <span className={forceTranscode ? "text-amber-300" : "text-emerald-300"}>
                    {effectiveDirectPlay
                      ? "DIRECT PLAY"
                      : forceTranscode
                        ? "FORCE TRANSCODE"
                        : effectiveHevcCopy
                          ? "HEVC REMUX COPY"
                          : effectiveH264Remux
                            ? "H264 REMUX COPY"
                            : "MP4 STREAM"}
                    {currentPlaybackInfo.width && currentPlaybackInfo.height
                      ? ` · ${currentPlaybackInfo.width}×${currentPlaybackInfo.height}`
                      : ""}
                    {currentPlaybackInfo.videoCodec ? ` · ${currentPlaybackInfo.videoCodec.toUpperCase()}` : ""}
                  </span>
                )}
                {durationSec > 0 && <span>DURATION {formatTimecode(durationSec)}</span>}
                {spanSec !== null && (
                  <span style={{ color: "var(--accent-text)" }}>SPAN {spanSec.toFixed(2)}s</span>
                )}
              </div>
            </div>
          </div>

          <div className="flex items-center gap-1.5 sm:gap-2 shrink-0 flex-wrap justify-end">
            <button
              type="button"
              disabled={actionBusy !== null}
              onClick={handleReanalyzeEpisode}
              className="btn-nudge py-1.5 px-2.5 text-[11.5px] inline-flex items-center gap-1"
              title="仅重分析本集（严格保护人工核验与墓碑锁）"
            >
              <RefreshCw className={`w-3.5 h-3.5 ${actionBusy === "analyze" ? "animate-spin" : ""}`} />
              <span className="hidden sm:inline">重分析本集</span>
            </button>
            <button
              type="button"
              disabled={actionBusy !== null}
              onClick={handleProjectEpisode}
              className="btn-nudge py-1.5 px-2.5 text-[11.5px] inline-flex items-center gap-1"
              title="立即将本集时间轴投射到已启用播放器"
            >
              <Send className={`w-3.5 h-3.5 ${actionBusy === "project" ? "animate-pulse" : ""}`} />
              <span className="hidden sm:inline">仅投射本集</span>
            </button>
            {seriesEpisodes.length > 1 && onSelectEpisode && (
              <div className="flex items-center gap-1 rounded-[9px] p-1 bg-white/5 border border-white/10">
                <button
                  type="button"
                  disabled={!prevEpisode}
                  onClick={() => prevEpisode && onSelectEpisode(prevEpisode.file.mediaFileId)}
                  className="btn-nudge px-2 py-1 disabled:opacity-35"
                  title="上一集"
                  aria-label="上一集"
                >
                  <ChevronLeft className="w-3.5 h-3.5" />
                </button>
                <select
                  aria-label="切换本剧单集"
                  value={mediaFileId}
                  onChange={(e) => onSelectEpisode(e.target.value)}
                  className="bg-transparent text-[12px] text-slate-200 font-mono-tech outline-none px-1.5 max-w-[160px] cursor-pointer"
                >
                  {seriesEpisodes.map((row) => {
                    const code =
                      row.file.seasonNumber != null && row.file.episodeNumber != null
                        ? `S${String(row.file.seasonNumber).padStart(2, "0")}E${String(row.file.episodeNumber).padStart(2, "0")}`
                        : "";
                    return (
                      <option key={row.file.mediaFileId} value={row.file.mediaFileId} className="bg-[#0d111b] text-white">
                        {code ? `${code} · ${row.file.title}` : row.file.title}
                      </option>
                    );
                  })}
                </select>
                <button
                  type="button"
                  disabled={!nextEpisode}
                  onClick={() => nextEpisode && onSelectEpisode(nextEpisode.file.mediaFileId)}
                  className="btn-nudge px-2 py-1 disabled:opacity-35"
                  title="下一集"
                  aria-label="下一集"
                >
                  <ChevronRight className="w-3.5 h-3.5" />
                </button>
              </div>
            )}

            <button
              type="button"
              onClick={onClose}
              className="btn-nudge p-2"
              aria-label="关闭播放与精修工作台"
            >
              <X className="w-4 h-4" />
            </button>
          </div>
        </div>

        {/* Main Studio Body */}
        {!detail ? (
          <div className="p-10 flex flex-col items-center justify-center gap-3 flex-1">
            <Loader2 className="w-6 h-6 animate-spin" style={{ color: "var(--accent-text)" }} />
            <Eyebrow tone="light">LOADING CINEMA PLAYER &amp; SEGMENT STUDIO…</Eyebrow>
            {message && (
              <div className="mt-2 max-w-[460px]">
                <Notice tone="error">{message.text}</Notice>
              </div>
            )}
          </div>
        ) : (
          <div className="flex-1 min-h-0 overflow-y-auto lg:overflow-hidden grid lg:grid-cols-[minmax(0,1.55fr)_minmax(360px,1fr)]">
            {/* LEFT COLUMN: Cinema Video Player + Transport + Interactive NLE Timeline */}
            <div className="p-4 sm:p-5 flex flex-col gap-3.5 lg:overflow-y-auto tn-scroll-dark lg:border-r border-white/10">
              {/* Video Viewport */}
              <div className="relative w-full aspect-video rounded-[12px] overflow-hidden bg-black border border-white/12 shadow-2xl">
                {currentPlaybackInfo?.fileExists ? (
                  <video
                    ref={videoRef}
                    key={effectiveDirectPlay ? `${mediaFileId}-direct` : `${mediaFileId}-${streamKey}`}
                    src={videoSrc}
                    muted={isMuted}
                    playsInline
                    preload="auto"
                    crossOrigin="anonymous"
                    onLoadedMetadata={(e) => {
                      const v = e.currentTarget;
                      v.playbackRate = playbackRate;
                      v.volume = volume;
                      if (pendingDirectSeekRef.current !== null && effectiveDirectPlay) {
                        v.currentTime = pendingDirectSeekRef.current;
                        setCurrentTimeSec(pendingDirectSeekRef.current);
                        pendingDirectSeekRef.current = null;
                      }
                      if (pendingAutoPlayRef.current) {
                        pendingAutoPlayRef.current = false;
                        void v.play().catch(() => {});
                      }
                      setIsBuffering(false);
                    }}
                    onLoadedData={() => setIsBuffering(false)}
                    onCanPlay={() => setIsBuffering(false)}
                    onWaiting={() => setIsBuffering(true)}
                    onPlay={() => {
                      setIsPlaying(true);
                      setIsBuffering(false);
                    }}
                    onPause={() => setIsPlaying(false)}
                    onTimeUpdate={(e) => {
                      if (scrubbingBar) return;
                      const raw = e.currentTarget.currentTime;
                      const abs = effectiveDirectPlay ? raw : streamOffsetSec + raw;
                      const clamped = Math.max(0, Math.min(durationSec || abs, abs));
                      syncPlayheadDom(clamped);
                      if (!isPlaying) {
                        setCurrentTimeSec(clamped);
                      }
                    }}
                    onError={() => {
                      if (effectiveHevcCopy && !hevcFallbackTriedRef.current) {
                        hevcFallbackTriedRef.current = true;
                        pushToast("当前浏览器不支持 HEVC 10-bit 直封装硬解，已自动切换为 H.264 转码流", "info", 2800);
                        restartStreamAtCurrentTime(true, selectedAudioTrack);
                        return;
                      }
                      setIsBuffering(false);
                      setVideoError("当前媒体流暂不可播（可能编码器不兼容），可点击下方「强制转码」重试，或使用右侧双帧截图精修。");
                    }}
                    onClick={togglePlayPause}
                    className="w-full h-full object-contain cursor-pointer"
                  >
                    {subtitleSrc && (
                      <track
                        key={subtitleSrc}
                        kind="subtitles"
                        label="字幕"
                        src={subtitleSrc}
                        default={subtitlesEnabled}
                      />
                    )}
                  </video>
                ) : (
                  <div className="w-full h-full flex flex-col items-center justify-center gap-2 text-slate-400 p-6 text-center">
                    <ImageOff className="w-8 h-8 opacity-60" />
                    <div className="text-[13.5px] font-medium text-slate-300">
                      媒体文件暂不可访问（存储挂载未就绪）
                    </div>
                    <div className="font-mono-tech text-[11px] text-slate-500 max-w-[420px] truncate">
                      {detail.file.canonicalPath}
                    </div>
                  </div>
                )}

                {/* Buffering indicator */}
                {isBuffering && !videoError && (
                  <div className="absolute inset-0 flex items-center justify-center bg-black/35 pointer-events-none">
                    <div className="px-3 py-2 rounded-[10px] bg-black/75 border border-white/15 flex items-center gap-2 text-[12px] font-mono-tech text-white">
                      <Loader2 className="w-4 h-4 animate-spin" style={{ color: "var(--accent-text)" }} />
                      <span>正在定位视频流…</span>
                    </div>
                  </div>
                )}

                {/* Big Play overlay when paused & ready */}
                {playbackInfo?.fileExists && !isPlaying && !isBuffering && !videoError && (
                  <button
                    type="button"
                    onClick={togglePlayPause}
                    aria-label="播放视频"
                    className="absolute inset-0 flex items-center justify-center bg-black/15 hover:bg-black/25 transition-colors cursor-pointer group"
                  >
                    <span
                      className="w-14 h-14 rounded-full flex items-center justify-center shadow-2xl transition-transform group-hover:scale-105"
                      style={{ backgroundColor: "var(--accent)", color: "var(--on-accent)" }}
                    >
                      <Play className="w-6 h-6 fill-current ml-0.5" />
                    </span>
                  </button>
                )}

                {/* Video error ribbon */}
                {videoError && (
                  <div className="absolute inset-x-4 bottom-4 p-3 rounded-[10px] bg-rose-950/90 border border-rose-500/40 text-[12px] text-rose-200 flex items-center justify-between gap-3">
                    <span>{videoError}</span>
                    <button
                      type="button"
                      onClick={() => {
                        setVideoError(null);
                        setStreamKey((k) => k + 1);
                      }}
                      className="btn-nudge shrink-0"
                    >
                      <RotateCcw className="w-3 h-3" /> 重试
                    </button>
                  </div>
                )}

                {/* Top-left Playhead Timecode HUD (60 FPS ref-driven) */}
                <div className="absolute top-3 left-3 z-10 px-2.5 py-1 rounded-[7px] bg-black/75 border border-white/15 font-mono-tech text-[11.5px] text-white backdrop-blur-sm pointer-events-none tabular-nums flex items-center gap-1.5">
                  <span className="w-1.5 h-1.5 rounded-full bg-[#ff4d6d] shadow-[0_0_6px_#ff4d6d]" />
                  <span ref={hudTimeRef}>{formatTimecode(currentTimeSec)}</span>
                  <span className="text-slate-400">/ {formatTimecode(durationSec)}</span>
                </div>

                {/* Test-skip armed badge */}
                {testSkipActive && (
                  <div
                    className="absolute top-3 right-3 z-10 px-2.5 py-1 rounded-[7px] font-mono-tech text-[11px] font-semibold backdrop-blur-sm"
                    style={{ backgroundColor: "var(--accent)", color: "var(--on-accent)" }}
                  >
                    试看跳过已就绪 · 到达入点自动跳转
                  </div>
                )}

                {/* Tofa-Style Live "Skip Segment" Interactive HUD Pill */}
                {activePlayheadSegment && (
                  <button
                    type="button"
                    onClick={(e) => {
                      e.stopPropagation();
                      seekTo(activePlayheadSegment.endSeconds, true);
                      pushToast(
                        `已跳过 ${SEGMENT_KIND_TOKENS[activePlayheadSegment.kind]?.zh ?? activePlayheadSegment.kind}`,
                        "info",
                        1600
                      );
                    }}
                    className="tn-skip-pill absolute bottom-7 right-4 z-20 inline-flex items-center gap-2 px-3.5 py-2 rounded-[10px] text-[12.5px] font-semibold shadow-2xl cursor-pointer transition-transform hover:scale-105"
                    style={{
                      backgroundColor: "rgba(10, 14, 22, 0.88)",
                      border: `1.5px solid ${SEGMENT_KIND_TOKENS[activePlayheadSegment.kind]?.color ?? "var(--accent)"}`,
                      color: "#ffffff",
                      backdropFilter: "blur(8px)"
                    }}
                  >
                    <span
                      className="w-2 h-2 rounded-full"
                      style={{ backgroundColor: SEGMENT_KIND_TOKENS[activePlayheadSegment.kind]?.color }}
                    />
                    <span>
                      跳过{SEGMENT_KIND_TOKENS[activePlayheadSegment.kind]?.zh ?? activePlayheadSegment.kind}
                    </span>
                    <span className="font-mono-tech text-[11px] text-slate-300 tabular-nums">
                      → {formatTimecode(activePlayheadSegment.endSeconds)}
                    </span>
                    <SkipForward className="w-3.5 h-3.5" style={{ color: "var(--accent-text)" }} />
                  </button>
                )}

                {/* Dedicated Interactive Video Bottom Scrubber Progress Bar (with segment markers + 60 FPS playhead) */}
                {durationSec > 0 && (
                  <div
                    ref={scrubberRef}
                    onClick={(e) => e.stopPropagation()}
                    onPointerDown={(e) => {
                      e.stopPropagation();
                      startScrub("video", e);
                    }}
                    onPointerMove={(e) => moveScrub("video", e)}
                    onPointerUp={(e) => endScrub("video", e)}
                    onPointerCancel={(e) => endScrub("video", e)}
                    onPointerLeave={() => {
                      if (scrubbingBar !== "video") setHoverTime(null);
                    }}
                    className="absolute inset-x-0 bottom-0 z-20 px-3 pt-4 pb-2 bg-gradient-to-t from-black/85 via-black/40 to-transparent cursor-pointer select-none touch-none group/scrub"
                    title="点击或按住拖动进度条定位播放"
                  >
                    {hoverTime?.source === "video" && (
                      <div
                        className="absolute bottom-7 -translate-x-1/2 px-2 py-0.5 rounded-[5px] bg-black/90 border border-white/20 font-mono-tech text-[10.5px] text-white pointer-events-none tabular-nums shadow-lg whitespace-nowrap"
                        style={{ left: `${Math.max(4, Math.min(96, hoverTime.pct))}%` }}
                      >
                        {formatTimecode(hoverTime.sec)}
                      </div>
                    )}
                    <div className="relative h-[6px] group-hover/scrub:h-[8px] transition-all rounded-full bg-white/20 overflow-visible">
                      {/* Buffered bar */}
                      <div
                        ref={videoBufferedRef}
                        className="absolute inset-y-0 left-0 rounded-full bg-white/25 pointer-events-none"
                        style={{ width: "0%" }}
                      />
                      {/* Segment range highlights inside video progress bar */}
                      {timelineSegments.map((s) => {
                        const left = (s.startSeconds / durationSec) * 100;
                        const width = Math.max(0.6, ((s.endSeconds - s.startSeconds) / durationSec) * 100);
                        const meta = SEGMENT_KIND_TOKENS[s.kind] ?? SEGMENT_KIND_TOKENS.Intro;
                        return (
                          <div
                            key={`vbar-${s.segmentId}`}
                            className="absolute inset-y-0 rounded-full opacity-75 pointer-events-none"
                            style={{ left: `${left}%`, width: `${width}%`, backgroundColor: meta.color }}
                          />
                        );
                      })}
                      {/* Played fill (60 FPS ref-driven) */}
                      <div
                        ref={videoProgressFillRef}
                        className="absolute inset-y-0 left-0 rounded-full pointer-events-none"
                        style={{
                          width: `${Math.max(0, Math.min(100, (currentTimeSec / durationSec) * 100))}%`,
                          backgroundColor: "#ff4d6d"
                        }}
                      />
                      {/* Playhead circular knob (60 FPS ref-driven) */}
                      <div
                        ref={videoProgressKnobRef}
                        className="absolute top-1/2 -translate-y-1/2 -translate-x-1/2 w-3.5 h-3.5 rounded-full bg-[#ff4d6d] border-2 border-white shadow-[0_0_10px_rgba(255,77,109,0.95)] pointer-events-none transition-transform group-hover/scrub:scale-125"
                        style={{
                          left: `${Math.max(0, Math.min(100, (currentTimeSec / durationSec) * 100))}%`
                        }}
                      />
                    </div>
                  </div>
                )}
              </div>

              {/* Transport & Live Marking Action Strip */}
              <div className="flex flex-wrap items-center justify-between gap-2.5 rounded-[11px] px-3 py-2.5 bg-[#0b0f18] border border-white/10">
                {/* Playback transport controls */}
                <div className="flex flex-wrap items-center gap-1.5">
                  <button
                    type="button"
                    onClick={togglePlayPause}
                    disabled={!playbackInfo?.fileExists}
                    className="btn btn--accent py-1.5 px-3 min-h-[32px] text-[12px]"
                    title="播放 / 暂停 (Space)"
                  >
                    {isPlaying ? <Pause className="w-3.5 h-3.5" /> : <Play className="w-3.5 h-3.5 fill-current" />}
                    <span>{isPlaying ? "暂停" : "播放"}</span>
                  </button>
                  <button
                    type="button"
                    onClick={() => seekTo(Math.max(0, currentTimeRef.current - 5))}
                    className="btn-nudge font-mono-tech"
                    title="后退 5 秒"
                  >
                    -5s
                  </button>
                  <button
                    type="button"
                    onClick={() => seekTo(Math.min(durationSec, currentTimeRef.current + 5))}
                    className="btn-nudge font-mono-tech"
                    title="前进 5 秒"
                  >
                    +5s
                  </button>
                  <button
                    type="button"
                    onClick={() => setIsMuted((m) => !m)}
                    className="btn-nudge p-1.5"
                    aria-label={isMuted ? "取消静音" : "静音"}
                    title={isMuted ? "取消静音" : "静音"}
                  >
                    {isMuted || volume === 0 ? <VolumeX className="w-3.5 h-3.5" /> : <Volume2 className="w-3.5 h-3.5" />}
                  </button>
                  <input
                    type="range"
                    min={0}
                    max={1}
                    step={0.05}
                    value={isMuted ? 0 : volume}
                    onChange={(e) => {
                      const next = Number(e.target.value);
                      setVolume(next);
                      if (next > 0 && isMuted) setIsMuted(false);
                    }}
                    aria-label="音量调节"
                    className="w-16 accent-[var(--accent)] cursor-pointer hidden sm:block"
                  />
                  <button
                    type="button"
                    onClick={() => {
                      const nextIdx = (PLAYBACK_RATES.indexOf(playbackRate) + 1) % PLAYBACK_RATES.length;
                      setPlaybackRate(PLAYBACK_RATES[nextIdx]);
                    }}
                    className="btn-nudge font-mono-tech"
                    title="切换播放倍速"
                  >
                    {playbackRate}x
                  </button>

                  {audioTracks.length > 1 && (
                    <select
                      aria-label="切换音轨"
                      value={selectedAudioTrack}
                      onChange={(e) => restartStreamAtCurrentTime(forceTranscode, Number(e.target.value))}
                      className="btn-nudge font-mono-tech text-[11px] bg-[#0b0f18] cursor-pointer max-w-[130px]"
                      title="切换视频音轨"
                    >
                      {audioTracks.map((t) => (
                        <option key={t.streamIndex} value={t.audioIndex} className="bg-[#0d111b] text-white">
                          音轨 {t.audioIndex + 1}
                          {t.language ? ` · ${t.language.toUpperCase()}` : ""}
                          {t.title ? ` (${t.title})` : t.codec ? ` (${t.codec.toUpperCase()})` : ""}
                        </option>
                      ))}
                    </select>
                  )}

                  {subtitleTracks.length > 0 && (
                    <div className="inline-flex items-center gap-1">
                      <Subtitles className="w-3.5 h-3.5 text-slate-400 hidden sm:block" />
                      <select
                        aria-label="切换字幕轨"
                        value={subtitlesEnabled ? selectedSubtitleTrack : "off"}
                        onChange={(e) => {
                          const v = e.target.value;
                          if (v === "off") {
                            setSubtitlesEnabled(false);
                            setSelectedSubtitleTrack("off");
                          } else {
                            setSelectedSubtitleTrack(v);
                            setSubtitlesEnabled(true);
                          }
                        }}
                        className="btn-nudge font-mono-tech text-[11px] bg-[#0b0f18] cursor-pointer max-w-[150px]"
                        title="切换外挂或内嵌字幕轨"
                      >
                        <option value="off" className="bg-[#0d111b] text-white">字幕：关</option>
                        {subtitleTracks.map((st) => (
                          <option key={st.trackId} value={st.trackId} className="bg-[#0d111b] text-white">
                            {st.title ?? st.trackId}
                            {st.language ? ` [${st.language}]` : ""}
                          </option>
                        ))}
                      </select>
                    </div>
                  )}

                  <button
                    type="button"
                    onClick={() => restartStreamAtCurrentTime(!forceTranscode, selectedAudioTrack)}
                    className="btn-nudge text-[11px] inline-flex items-center gap-1"
                    style={
                      forceTranscode
                        ? { borderColor: "var(--warn)", color: "#fcd34d" }
                        : undefined
                    }
                    title="遇到浏览器黑屏、无声或音画不同步时开启强制转码"
                  >
                    <Cpu className="w-3 h-3" />
                    <span className="hidden md:inline">{forceTranscode ? "强制转码中" : "转码兜底"}</span>
                  </button>

                  <button
                    type="button"
                    onClick={() => {
                      const v = videoRef.current;
                      if (v && document.pictureInPictureEnabled) {
                        if (document.pictureInPictureElement) {
                          void document.exitPictureInPicture().catch(() => {});
                        } else {
                          void v.requestPictureInPicture().catch(() => {});
                        }
                      }
                    }}
                    className="btn-nudge p-1.5 hidden sm:inline-flex"
                    aria-label="画中画"
                    title="画中画播放"
                  >
                    <PictureInPicture2 className="w-3.5 h-3.5" />
                  </button>

                  <button
                    type="button"
                    onClick={() => {
                      const v = videoRef.current;
                      if (v?.requestFullscreen) {
                        void v.requestFullscreen().catch(() => {});
                      }
                    }}
                    className="btn-nudge p-1.5"
                    aria-label="全屏播放"
                    title="全屏播放"
                  >
                    <Maximize2 className="w-3.5 h-3.5" />
                  </button>
                </div>

                {/* Live Playhead-to-Marker Actions */}
                <div className="flex flex-wrap items-center gap-1.5">
                  <button
                    type="button"
                    onClick={() => markFromPlayhead("start")}
                    className="btn-nudge font-mono-tech"
                    style={{ borderColor: "color-mix(in srgb, var(--accent) 45%, rgba(255,255,255,0.16))" }}
                    title="将当前播放时刻设为入点 (快捷键 I)"
                  >
                    [ 设为入点 (I)
                  </button>
                  <button
                    type="button"
                    onClick={() => markFromPlayhead("end")}
                    className="btn-nudge font-mono-tech"
                    style={{ borderColor: "color-mix(in srgb, var(--accent-2) 45%, rgba(255,255,255,0.16))" }}
                    title="将当前播放时刻设为出点 (快捷键 O)"
                  >
                    设为出点 (O) ]
                  </button>
                  <button
                    type="button"
                    disabled={previewStart === null}
                    onClick={() => previewStart !== null && seekTo(previewStart)}
                    className="btn-nudge disabled:opacity-40"
                    aria-label="跳至入点"
                    title="跳至当前入点 (Q)"
                  >
                    <SkipBack className="w-3 h-3" /> 入点
                  </button>
                  <button
                    type="button"
                    disabled={previewEnd === null}
                    onClick={() => previewEnd !== null && seekTo(previewEnd)}
                    className="btn-nudge disabled:opacity-40"
                    aria-label="跳至出点"
                    title="跳至当前出点 (E)"
                  >
                    出点 <SkipForward className="w-3 h-3" />
                  </button>
                  <button
                    type="button"
                    disabled={previewStart === null || previewEnd === null || previewEnd <= previewStart}
                    onClick={handleTestSkipPreview}
                    className="btn-nudge disabled:opacity-40"
                    style={{ color: "var(--accent-text)" }}
                    title="从入点前 2.5 秒开始播放并自动跳过本段，验证衔接手感"
                  >
                    <FastForward className="w-3.5 h-3.5" /> 试看跳过
                  </button>
                </div>
              </div>

              {/* Interactive Broadcast Timeline Ruler with Playhead + Segment Blocks + Draggable IN/OUT Handles */}
              <div className="pt-1">
                <div className="flex items-center justify-between text-[10.5px] font-mono-tech text-slate-400 mb-5 gap-2 flex-wrap">
                  <span>TIMELINE NOTCH RULER</span>
                  <span>点击标尺跳转播放 · 拖拽 IN/OUT 手柄微调 · 快捷键 Space / I / O / [ ] / , . / Cmd+S</span>
                </div>

                <div
                  ref={rulerRef}
                  onPointerDown={(e) => startScrub("ruler", e)}
                  onPointerMove={(e) => moveScrub("ruler", e)}
                  onPointerUp={(e) => endScrub("ruler", e)}
                  onPointerCancel={(e) => endScrub("ruler", e)}
                  onPointerLeave={() => {
                    if (scrubbingBar !== "ruler") setHoverTime(null);
                  }}
                  className="relative h-[68px] rounded-[11px] border border-white/12 overflow-visible cursor-pointer select-none touch-none"
                  style={{ backgroundColor: "var(--tn-workbench-track)" }}
                >
                  {/* Inner clipped layer */}
                  <div className="absolute inset-0 rounded-[11px] overflow-hidden">
                    {/* Played region tint */}
                    {durationSec > 0 && (
                      <div
                        ref={rulerPlayedFillRef}
                        aria-hidden="true"
                        className="absolute inset-y-0 left-0 pointer-events-none"
                        style={{
                          width: `${Math.max(0, Math.min(100, (currentTimeSec / durationSec) * 100))}%`,
                          background: "linear-gradient(90deg, rgba(255,77,109,0.06), rgba(255,77,109,0.16))"
                        }}
                      />
                    )}
                    {RULER_TICKS.map((pct) => (
                      <div
                        key={pct}
                        className="absolute top-0 w-px pointer-events-none"
                        style={{
                          left: `${pct}%`,
                          height: pct % 25 === 0 ? "13px" : "7px",
                          backgroundColor: pct % 25 === 0 ? "rgba(255,255,255,0.28)" : "rgba(255,255,255,0.12)"
                        }}
                      />
                    ))}

                    {timelineSegments.map((s) => {
                      if (durationSec <= 0) return null;
                      const left = (s.startSeconds / durationSec) * 100;
                      const width = Math.max(0.9, ((s.endSeconds - s.startSeconds) / durationSec) * 100);
                      const isActive = s.kind === activeKind;
                      const meta = SEGMENT_KIND_TOKENS[s.kind] ?? SEGMENT_KIND_TOKENS.Intro;
                      return (
                        <button
                          key={s.segmentId}
                          type="button"
                          onPointerDown={(ev) => ev.stopPropagation()}
                          onClick={(ev) => {
                            ev.stopPropagation();
                            selectKind(s.kind);
                            seekTo(s.startSeconds);
                          }}
                          className="absolute top-3.5 bottom-2 rounded-[6px] cursor-pointer flex items-center justify-center overflow-hidden transition-all"
                          style={{
                            left: `${left}%`,
                            width: `${width}%`,
                            backgroundColor: isActive ? meta.color : `color-mix(in srgb, ${meta.color} 30%, transparent)`,
                            border: `1px solid ${meta.color}`,
                            color: "#ffffff"
                          }}
                          title={`${meta.zh} ${formatTimecode(s.startSeconds)}–${formatTimecode(s.endSeconds)}（点击定位播放）`}
                        >
                          <span className="font-mono-tech text-[10.5px] font-bold uppercase truncate px-1">{meta.short}</span>
                        </button>
                      );
                    })}

                    {/* Editing range highlight */}
                    {durationSec > 0 && previewStart !== null && previewEnd !== null && previewEnd > previewStart && (
                      <div
                        className="absolute top-0 bottom-0 border-x-2 border-dashed border-white/80 pointer-events-none"
                        style={{
                          left: `${(previewStart / durationSec) * 100}%`,
                          width: `${((previewEnd - previewStart) / durationSec) * 100}%`,
                          backgroundColor: "rgba(255,255,255,0.10)"
                        }}
                      />
                    )}
                  </div>

                  {/* Hover crosshair + timecode preview */}
                  {hoverTime?.source === "ruler" && (
                    <div
                      aria-hidden="true"
                      className="absolute top-0 bottom-0 w-px bg-white/40 z-25 pointer-events-none"
                      style={{ left: `${hoverTime.pct}%` }}
                    >
                      <span className="absolute -top-6 -translate-x-1/2 px-1.5 py-0.5 rounded-[4px] bg-black/90 border border-white/20 font-mono-tech text-[10px] text-slate-200 tabular-nums whitespace-nowrap">
                        {formatTimecode(hoverTime.sec)}
                      </span>
                    </div>
                  )}

                  {/* High-Visibility Live Video Playhead Indicator (z-30, ABOVE IN/OUT handles, 60 FPS ref-driven) */}
                  {durationSec > 0 && (
                    <div
                      ref={rulerPlayheadRef}
                      aria-hidden="true"
                      className="absolute -top-2 -bottom-1 w-[2.5px] -ml-[1.25px] z-30 pointer-events-none flex flex-col items-center"
                      style={{
                        left: `${Math.max(0, Math.min(100, (currentTimeSec / durationSec) * 100))}%`
                      }}
                    >
                      {/* Inverted triangle needle cap */}
                      <span
                        className="w-0 h-0 -mt-0.5 shrink-0"
                        style={{
                          borderLeft: "6px solid transparent",
                          borderRight: "6px solid transparent",
                          borderTop: "8px solid #ff4d6d",
                          filter: "drop-shadow(0 0 4px rgba(255,77,109,0.95))"
                        }}
                      />
                      {/* Bright laser playhead line */}
                      <span
                        className="w-[2.5px] flex-1 rounded-full"
                        style={{
                          backgroundColor: "#ff4d6d",
                          boxShadow: "0 0 10px rgba(255,77,109,0.95)"
                        }}
                      />
                      {/* Compact bottom playhead time pill */}
                      <span
                        ref={rulerPlayheadLabelRef}
                        className="px-1.5 py-0.5 mt-0.5 rounded-[4px] bg-[#ff4d6d] text-white font-mono-tech text-[9.5px] font-bold tabular-nums whitespace-nowrap shadow-md"
                      >
                        {formatTimecode(currentTimeSec)}
                      </span>
                    </div>
                  )}

                  {/* Draggable Cut-In Handle */}
                  {durationSec > 0 && previewStart !== null && (
                    <div
                      role="slider"
                      aria-label="拖拽调整入点时间"
                      aria-valuemin={0}
                      aria-valuemax={durationSec}
                      aria-valuenow={previewStart}
                      tabIndex={0}
                      onClick={(e) => e.stopPropagation()}
                      onKeyDown={(e) => {
                        if (e.key === "ArrowLeft" || e.key === "ArrowRight") {
                          e.preventDefault();
                          nudge("start", (e.key === "ArrowRight" ? 1 : -1) * (e.shiftKey ? 1 : 0.1));
                        }
                      }}
                      onPointerDown={(e) => startDragHandle("start", e)}
                      onPointerMove={(e) => moveDragHandle("start", e)}
                      onPointerUp={endDragHandle}
                      onPointerCancel={endDragHandle}
                      className="absolute top-[-4px] bottom-[-4px] w-[14px] -ml-[7px] z-20 cursor-ew-resize group flex flex-col items-center justify-between"
                      style={{ left: `${Math.max(0, Math.min(100, (previewStart / durationSec) * 100))}%` }}
                      title={`拖拽调整入点 (${formatTimecode(previewStart)})`}
                    >
                      <span
                        className="px-1.5 py-0.5 -mt-5 rounded-[5px] font-mono-tech text-[10px] font-bold whitespace-nowrap pointer-events-none"
                        style={{ backgroundColor: "var(--accent)", color: "var(--on-accent)" }}
                      >
                        IN
                      </span>
                      <span
                        className="w-[5px] flex-1 rounded-full my-0.5 transition-transform group-hover:scale-x-125"
                        style={{ backgroundColor: "var(--accent)", border: "1px solid #ffffff" }}
                      />
                    </div>
                  )}

                  {/* Draggable Cut-Out Handle */}
                  {durationSec > 0 && previewEnd !== null && (
                    <div
                      role="slider"
                      aria-label="拖拽调整出点时间"
                      aria-valuemin={0}
                      aria-valuemax={durationSec}
                      aria-valuenow={previewEnd}
                      tabIndex={0}
                      onClick={(e) => e.stopPropagation()}
                      onKeyDown={(e) => {
                        if (e.key === "ArrowLeft" || e.key === "ArrowRight") {
                          e.preventDefault();
                          nudge("end", (e.key === "ArrowRight" ? 1 : -1) * (e.shiftKey ? 1 : 0.1));
                        }
                      }}
                      onPointerDown={(e) => startDragHandle("end", e)}
                      onPointerMove={(e) => moveDragHandle("end", e)}
                      onPointerUp={endDragHandle}
                      onPointerCancel={endDragHandle}
                      className="absolute top-[-4px] bottom-[-4px] w-[14px] -ml-[7px] z-20 cursor-ew-resize group flex flex-col items-center justify-between"
                      style={{ left: `${Math.max(0, Math.min(100, (previewEnd / durationSec) * 100))}%` }}
                      title={`拖拽调整出点 (${formatTimecode(previewEnd)})`}
                    >
                      <span
                        className="px-1.5 py-0.5 -mt-5 rounded-[5px] font-mono-tech text-[10px] font-bold whitespace-nowrap pointer-events-none"
                        style={{ backgroundColor: "var(--accent-2)", color: "var(--on-accent)" }}
                      >
                        OUT
                      </span>
                      <span
                        className="w-[5px] flex-1 rounded-full my-0.5 transition-transform group-hover:scale-x-125"
                        style={{ backgroundColor: "var(--accent-2)", border: "1px solid #ffffff" }}
                      />
                    </div>
                  )}
                </div>

                <div className="flex justify-between font-mono-tech text-[10.5px] text-slate-400 mt-5 tabular-nums">
                  <span>00:00.000</span>
                  <span>{formatTimecode(durationSec * 0.25)}</span>
                  <span>{formatTimecode(durationSec * 0.5)}</span>
                  <span>{formatTimecode(durationSec * 0.75)}</span>
                  <span>{formatTimecode(durationSec)}</span>
                </div>
              </div>
            </div>

            {/* RIGHT COLUMN: Compact Precision Inspector + Dual Frame Monitors + Tabbed Panels */}
            <div className="p-4 sm:p-5 flex flex-col gap-4 lg:overflow-y-auto tn-scroll-dark bg-[#0d111b]/80">
              {/* Segment Kind Selector */}
              <div>
                <Eyebrow tone="light">SEGMENT KIND · 选择编辑片段类型</Eyebrow>
                <div className="flex flex-wrap gap-1.5 mt-2">
                  {ALL_KINDS.map((k) => {
                    const seg = detail.segments.find((s) => s.kind === k);
                    const meta = SEGMENT_KIND_TOKENS[k] ?? SEGMENT_KIND_TOKENS.Intro;
                    const active = k === activeKind;
                    return (
                      <button
                        key={k}
                        type="button"
                        onClick={() => {
                          selectKind(k);
                          if (seg) seekTo(seg.startSeconds);
                        }}
                        className="cursor-pointer"
                      >
                        <span
                          className="inline-flex items-center gap-1.5 rounded-[7px] px-2.5 py-1 font-mono-tech text-[11px] font-semibold uppercase transition-colors"
                          style={
                            active
                              ? {
                                  backgroundColor: `color-mix(in srgb, ${meta.color} 28%, transparent)`,
                                  border: `1px solid ${meta.color}`,
                                  color: "#ffffff"
                                }
                              : {
                                  backgroundColor: "rgba(255, 255, 255, 0.05)",
                                  border: "1px solid rgba(255, 255, 255, 0.12)",
                                  color: "#cbd5e1"
                                }
                          }
                        >
                          <span className="w-1.5 h-1.5 rounded-full" style={{ backgroundColor: meta.color }} />
                          <span>{meta.zh}</span>
                          {seg && <Check className="w-3 h-3" />}
                        </span>
                      </button>
                    );
                  })}
                </div>
              </div>

              {/* Dual Precision Timecode & Frame Verification Cards */}
              <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-1 xl:grid-cols-2 gap-3">
                {(["start", "end"] as const).map((which) => {
                  const text = which === "start" ? startText : endText;
                  const debouncedTs = which === "start" ? debouncedStart : debouncedEnd;
                  const failed = thumbFailed[which];
                  return (
                    <div
                      key={which}
                      className="rounded-[11px] border border-white/10 p-3 flex flex-col gap-2"
                      style={{ backgroundColor: "var(--tn-workbench-track)" }}
                    >
                      <div className="flex items-center justify-between gap-2">
                        <span className="font-mono-tech text-[10.5px] font-semibold uppercase text-slate-400">
                          {which === "start" ? "CUT IN · 入点" : "CUT OUT · 出点"}
                        </span>
                        <button
                          type="button"
                          onClick={() => markFromPlayhead(which)}
                          className="font-mono-tech text-[10px] px-1.5 py-0.5 rounded bg-white/8 hover:bg-white/15 text-slate-200 cursor-pointer"
                          title="从当前播放时刻填入"
                        >
                          取当前帧
                        </button>
                      </div>

                      <input
                        value={text}
                        onChange={(e) => {
                          (which === "start" ? setStartText : setEndText)(e.target.value);
                          setThumbFailed((prev) => ({ ...prev, [which]: false }));
                        }}
                        placeholder="mm:ss.fff"
                        aria-label={which === "start" ? "入点时间码" : "出点时间码"}
                        className="w-full bg-transparent border-b border-white/15 focus:border-[var(--accent)] outline-none font-mono-tech text-[21px] text-white py-0.5 tabular-nums"
                      />

                      <div className="grid grid-cols-6 gap-1">
                        {[-5, -1, -0.1, 0.1, 1, 5].map((d) => (
                          <button
                            key={d}
                            type="button"
                            onClick={() => nudge(which, d)}
                            className="btn-nudge px-1 py-1 text-[10px] font-mono-tech justify-center"
                          >
                            {d > 0 ? `+${d}` : d}
                          </button>
                        ))}
                      </div>

                      {/* Clickable FFmpeg Frame Monitor (click to seek video!) */}
                      <button
                        type="button"
                        onClick={() => debouncedTs !== null && seekTo(debouncedTs)}
                        disabled={debouncedTs === null}
                        className="relative rounded-[9px] overflow-hidden bg-black/70 border border-white/10 aspect-video flex items-center justify-center cursor-pointer group/frame disabled:cursor-default"
                        title={debouncedTs !== null ? `点击定位播放器到 ${formatTimecode(debouncedTs)}` : undefined}
                      >
                        <div className="absolute top-1.5 left-1.5 z-10 px-1.5 py-0.5 rounded bg-black/75 border border-white/15 font-mono-tech text-[9.5px] text-white tabular-nums">
                          {which === "start" ? "IN" : "OUT"} · {debouncedTs !== null ? formatTimecode(debouncedTs) : "--:--"}
                        </div>
                        {debouncedTs !== null && !failed ? (
                          // eslint-disable-next-line @next/next/no-img-element
                          <img
                            key={`${which}-${debouncedTs}`}
                            src={`${thumbBase}${debouncedTs}`}
                            alt={`${which} frame preview`}
                            className="w-full h-full object-cover transition-transform group-hover/frame:scale-105"
                            onError={() => setThumbFailed((prev) => ({ ...prev, [which]: true }))}
                          />
                        ) : (
                          <div className="flex flex-col items-center gap-1 text-slate-500 font-mono-tech text-[10px]">
                            <ImageOff className="w-4 h-4" />
                            <span>{failed ? "FRAME N/A" : "未设定"}</span>
                          </div>
                        )}
                      </button>
                    </div>
                  );
                })}
              </div>

              {/* Save & Delete Actions */}
              <div className="flex flex-wrap items-center gap-2.5">
                <button type="button" onClick={save} disabled={busy} className="btn btn--accent flex-1 justify-center">
                  <Check className="w-4 h-4" />
                  <span>{busy ? "保存中…" : "保存并锁定为人工确认"}</span>
                </button>
                {detail.segments.some((s) => s.kind === activeKind) && (
                  <button type="button" onClick={remove} disabled={busy} className="btn-danger-ghost">
                    <Trash2 className="w-4 h-4" /> 删除
                  </button>
                )}
              </div>

              {message && <Notice tone={message.tone}>{message.text}</Notice>}

              {/* Tabbed Secondary Inspector (Projections / Candidates / All & Tombstones) */}
              <div className="flex flex-col gap-3 pt-2 border-t border-white/10">
                <div className="grid grid-cols-3 gap-1 p-1 rounded-[10px] bg-black/35 border border-white/10">
                  <button
                    type="button"
                    onClick={() => setInspectorTab("projections")}
                    className={`py-1.5 px-2 rounded-[7px] text-[11.5px] font-medium cursor-pointer transition-colors ${
                      inspectorTab === "projections" ? "bg-white/12 text-white" : "text-slate-400 hover:text-slate-200"
                    }`}
                  >
                    多端投射 ({detail.policyPreviews.length})
                  </button>
                  <button
                    type="button"
                    onClick={() => setInspectorTab("candidates")}
                    className={`py-1.5 px-2 rounded-[7px] text-[11.5px] font-medium cursor-pointer transition-colors ${
                      inspectorTab === "candidates" ? "bg-white/12 text-white" : "text-slate-400 hover:text-slate-200"
                    }`}
                  >
                    候选源 ({detail.candidates.length})
                  </button>
                  <button
                    type="button"
                    onClick={() => setInspectorTab("canonical")}
                    className={`py-1.5 px-2 rounded-[7px] text-[11.5px] font-medium cursor-pointer transition-colors ${
                      inspectorTab === "canonical" ? "bg-white/12 text-white" : "text-slate-400 hover:text-slate-200"
                    }`}
                  >
                    已存 ({detail.segments.length})
                  </button>
                </div>

                {/* Tab 1: Per-connector projection previews */}
                {inspectorTab === "projections" && (
                  <div className="flex flex-col gap-2.5">
                    {detail.policyPreviews.length === 0 && (
                      <div className="text-[12.5px] text-slate-400 py-2">尚未配置播放器连接器。</div>
                    )}
                    {detail.policyPreviews.map((p) => (
                      <div
                        key={p.connectorId}
                        className="rounded-[10px] border border-white/10 p-3"
                        style={{ backgroundColor: "var(--tn-workbench-track)" }}
                      >
                        <div className="flex items-center justify-between gap-2">
                          <div className="flex items-center gap-1.5 min-w-0">
                            <span className="text-[13px] font-medium text-white truncate">{p.name}</span>
                            <span className="font-mono-tech text-[9.5px] px-1.5 py-0.5 rounded-[4px] bg-white/8 text-slate-300 shrink-0">
                              {p.overrideGlobalPolicy ? "独立覆写" : "继承全局"}
                            </span>
                          </div>
                          <ProviderBadge pluginId={p.pluginId} />
                        </div>
                        <div className="mt-2 space-y-1">
                          {p.projected.length === 0 && (
                            <div className="font-mono-tech text-[11px] text-slate-500">按当前策略不下发</div>
                          )}
                          {p.projected.map((x, i) => (
                            <div key={i} className="flex items-center justify-between font-mono-tech text-[11.5px]">
                              <span className="uppercase" style={{ color: "var(--accent-text)" }}>
                                {x.sourceKind}
                                {x.targetKindName.toLowerCase() !== x.sourceKind.toLowerCase() && (
                                  <span className="text-white"> → {x.targetKindName}</span>
                                )}
                              </span>
                              <span className="text-slate-300 tabular-nums">
                                {formatTimecode(x.startSeconds)}–{formatTimecode(x.endSeconds)}
                              </span>
                            </div>
                          ))}
                        </div>
                      </div>
                    ))}
                  </div>
                )}

                {/* Tab 2: Raw Candidates (click to adopt & seek) */}
                {inspectorTab === "candidates" && (
                  <div className="flex flex-col divide-y divide-white/10 border-y border-white/10">
                    {detail.candidates.length === 0 && (
                      <div className="py-3 text-[12.5px] text-slate-400">本次分析没有保留候选记录。</div>
                    )}
                    {detail.candidates.map((c) => (
                      <button
                        key={c.candidateId}
                        type="button"
                        onClick={() => adoptCandidate(c)}
                        className="w-full py-2.5 px-2 rounded-[7px] flex items-center justify-between gap-2 text-left hover:bg-white/6 cursor-pointer"
                      >
                        <div className="min-w-0">
                          <div className="flex items-center gap-1.5">
                            <KindChip kind={c.kind} size="xs" />
                            <span className="font-mono-tech text-[10.5px] text-slate-300 uppercase truncate">
                              {c.badge} · {(c.provenance.confidence * 100).toFixed(0)}%
                            </span>
                          </div>
                          {c.provenance.restoredTailCap && (
                            <div className="font-mono-tech text-[10px] text-emerald-300 mt-0.5">
                              已还原 -5s 截尾
                            </div>
                          )}
                        </div>
                        <span className="font-mono-tech text-[11.5px] text-slate-200 shrink-0 tabular-nums">
                          {formatTimecode(c.startSeconds)}–{formatTimecode(c.endSeconds)}
                        </span>
                      </button>
                    ))}
                  </div>
                )}

                {/* Tab 3: Canonical Segments & Tombstones */}
                {inspectorTab === "canonical" && (
                  <div className="flex flex-col gap-3">
                    {detail.segments.length === 0 && (
                      <div className="text-[12.5px] text-slate-400">当前无权威时间轴片段。</div>
                    )}
                    {detail.segments.map((s) => (
                      <button
                        key={s.segmentId}
                        type="button"
                        onClick={() => {
                          selectKind(s.kind);
                          seekTo(s.startSeconds);
                        }}
                        className="w-full text-left rounded-[9px] p-2.5 bg-white/[0.04] hover:bg-white/[0.08] border border-white/10 flex flex-col gap-1.5 cursor-pointer"
                      >
                        <div className="flex items-center justify-between gap-2">
                          <KindChip kind={s.kind} size="xs" />
                          <span className="font-mono-tech text-[12px] text-white tabular-nums">
                            {formatTimecode(s.startSeconds)} – {formatTimecode(s.endSeconds)}
                          </span>
                        </div>
                        <ProvenanceBadge
                          origin={s.provenance.originKind}
                          label={s.badge}
                          verification={s.provenance.verificationState}
                        />
                      </button>
                    ))}

                    {detail.tombstones.length > 0 && (
                      <div className="pt-2 border-t border-white/10">
                        <Eyebrow tone="light">TOMBSTONES · 点击撤销墓碑</Eyebrow>
                        <div className="flex flex-wrap gap-2 mt-2">
                          {detail.tombstones.map((t) => (
                            <button
                              key={t.kind}
                              type="button"
                              disabled={busy}
                              onClick={() => clearTombstone(t.kind)}
                              className="btn-nudge font-mono-tech uppercase px-2.5 py-1"
                            >
                              {t.kind} · 撤销墓碑
                            </button>
                          ))}
                        </div>
                      </div>
                    )}
                  </div>
                )}
              </div>
            </div>
          </div>
        )}
      </div>
    </div>
  );

  return typeof document !== "undefined" ? createPortal(studioContent, document.body) : studioContent;
}
