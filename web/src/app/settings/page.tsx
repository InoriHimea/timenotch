"use client";

import React, { useCallback, useEffect, useMemo, useState } from "react";
import Link from "next/link";
import {
  Activity,
  AudioWaveform,
  CheckCircle2,
  Download,
  ExternalLink,
  FileCode2,
  FlaskConical,
  Play,
  RotateCcw,
  Save,
  SlidersHorizontal
} from "lucide-react";
import {
  apiFetch,
  BenchmarkDatasetDto,
  BenchmarkEvaluationReportDto,
  DoubleCreditsSkipStrategy,
  GlobalAnalyzerSettingsDto,
  HardwareTranscodeMode,
  KIND_LABELS
} from "@/lib/api";
import { Eyebrow, Field, Notice, PageHeader, SkeletonCard, StatusBadge, Switch } from "@/components/ui";
import { OperationsAndSecuritySection } from "@/components/OperationsAndSecuritySection";
import { useToast } from "@/components/ToastProvider";

const DEFAULT_ANALYZER_SETTINGS: GlobalAnalyzerSettingsDto = {
  enableChapterAnalyzer: true,
  enableChromaprintAnalyzer: true,
  enableKeyframeCreditsAnalyzer: true,
  enableSubtitleCueAnalyzer: true,
  enableDerivedPreview: false,
  enableCommunitySources: true,
  enableEdlSeedImport: true,
  chromaprintConsensusClusterToleranceSeconds: 15,
  chromaprintEofSnapWindowSeconds: 4,
  enableBoundarySnapToCut: true,
  boundarySnapSearchRadiusSeconds: 3.5,
  silenceNoiseThresholdDb: -40,
  silenceMinDurationSeconds: 0.25,
  blackDetectMinDurationSeconds: 0.15,
  doubleCreditsSkipStrategy: "PromptManual",
  playbackTranscodeMode: "Auto",
  vaapiDevicePath: "/dev/dri/renderD128",
  defaultEdlImport: {
    inverseOffsetEnabled: true,
    historicalStartOffsetSeconds: 0,
    historicalEndOffsetSeconds: 0,
    restoreTailBufferTruncation: true,
    historicalTailBufferSeconds: 5,
    tailRestoreToleranceSeconds: 0.6
  }
};

function SwitchOptionRow({
  title,
  description,
  checked,
  onChange
}: {
  title: string;
  description?: string;
  checked: boolean;
  onChange: (next: boolean) => void;
}) {
  return (
    <div
      role="button"
      tabIndex={0}
      onClick={() => onChange(!checked)}
      onKeyDown={(e) => {
        if (e.key === "Enter" || e.key === " ") {
          e.preventDefault();
          onChange(!checked);
        }
      }}
      className={`flex ${description ? "items-start" : "items-center"} justify-between gap-4 rounded-[10px] px-3.5 py-3 cursor-pointer transition-colors`}
      style={{
        backgroundColor: "var(--surface-2)",
        border: checked
          ? "1px solid color-mix(in srgb, var(--accent) 26%, var(--line))"
          : "1px solid var(--line)"
      }}
    >
      <div className="min-w-0 flex-1 space-y-0.5">
        <div className="text-[13.5px] font-medium leading-snug" style={{ color: "var(--ink)" }}>
          {title}
        </div>
        {description && (
          <div className="text-[12px] leading-relaxed" style={{ color: "var(--ink-3)" }}>
            {description}
          </div>
        )}
      </div>
      <div className={`${description ? "pt-0.5" : ""} shrink-0`}>
        <Switch checked={checked} onChange={onChange} ariaLabel={title} />
      </div>
    </div>
  );
}

export default function SettingsPage() {
  const { pushToast } = useToast();
  const [settings, setSettings] = useState<GlobalAnalyzerSettingsDto>(DEFAULT_ANALYZER_SETTINGS);
  const [savedSnapshot, setSavedSnapshot] = useState<string>("");
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [resetting, setResetting] = useState(false);

  // Accuracy benchmark state (F-013)
  const [verifiedOnly, setVerifiedOnly] = useState(true);
  const [toleranceSec, setToleranceSec] = useState(1.5);
  const [benchBusy, setBenchBusy] = useState(false);
  const [exportedDataset, setExportedDataset] = useState<BenchmarkDatasetDto | null>(null);
  const [benchReport, setBenchReport] = useState<BenchmarkEvaluationReportDto | null>(null);
  const [customDatasetJson, setCustomDatasetJson] = useState("");
  const [showCustomJson, setShowCustomJson] = useState(false);

  const loadSettings = useCallback(async () => {
    setLoading(true);
    try {
      const data = await apiFetch<GlobalAnalyzerSettingsDto>("/settings/analyzer");
      setSettings(data);
      setSavedSnapshot(JSON.stringify(data));
    } catch (err) {
      pushToast(`加载全局分析设置失败：${err instanceof Error ? err.message : String(err)}`, "error", 4000);
    } finally {
      setLoading(false);
    }
  }, [pushToast]);

  useEffect(() => {
    void loadSettings();
  }, [loadSettings]);

  const hasUnsavedChanges = useMemo(
    () => Boolean(savedSnapshot) && JSON.stringify(settings) !== savedSnapshot,
    [settings, savedSnapshot]
  );

  const handleSave = async () => {
    setSaving(true);
    try {
      const saved = await apiFetch<GlobalAnalyzerSettingsDto>("/settings/analyzer", {
        method: "PUT",
        body: JSON.stringify(settings)
      });
      setSettings(saved);
      setSavedSnapshot(JSON.stringify(saved));
      pushToast("全局分析器设置已保存，后续入库、扫描与重建立即生效", "ok");
    } catch (err) {
      pushToast(`保存失败：${err instanceof Error ? err.message : String(err)}`, "error", 4000);
    } finally {
      setSaving(false);
    }
  };

  const handleReset = async () => {
    setResetting(true);
    try {
      const saved = await apiFetch<GlobalAnalyzerSettingsDto>("/settings/analyzer/reset", {
        method: "POST"
      });
      setSettings(saved);
      setSavedSnapshot(JSON.stringify(saved));
      pushToast("已恢复出厂推荐默认参数", "ok");
    } catch (err) {
      pushToast(`恢复默认失败：${err instanceof Error ? err.message : String(err)}`, "error", 4000);
    } finally {
      setResetting(false);
    }
  };

  const handleExportAndEvaluate = async (downloadFile: boolean) => {
    setBenchBusy(true);
    try {
      const ds = await apiFetch<BenchmarkDatasetDto>(
        `/benchmark/export?verifiedOnly=${verifiedOnly}&includeCandidates=true&toleranceSeconds=${toleranceSec}`
      );
      setExportedDataset(ds);

      if (downloadFile) {
        const blob = new Blob([JSON.stringify(ds, null, 2)], { type: "application/json" });
        const url = URL.createObjectURL(blob);
        const a = document.createElement("a");
        a.href = url;
        a.download = `timenotch-golden-benchmark-${new Date().toISOString().slice(0, 10)}.json`;
        a.click();
        URL.revokeObjectURL(url);
        pushToast(`脱敏金标准快照已导出（共 ${ds.seasons.length} 季，已剥离本地路径）`, "ok", 3500);
      }

      if (ds.seasons.length > 0) {
        const report = await apiFetch<BenchmarkEvaluationReportDto>("/benchmark/evaluate", {
          method: "POST",
          body: JSON.stringify(ds)
        });
        setBenchReport(report);
        if (!downloadFile) {
          pushToast(
            `评测完成：F1 ${(report.f1Score * 100).toFixed(1)}% · MAE ${report.boundaryMaeSeconds.toFixed(2)}s · FP ${report.falsePositives} / FN ${report.falseNegatives}`,
            "ok",
            4000
          );
        }
      } else {
        setBenchReport(null);
        pushToast(
          verifiedOnly
            ? "暂无人工确认（ManualUser）片段；可先在精修台确认几集，或取消勾选“仅导出人工确认”。"
            : "当前库内尚未入库媒体文件。",
          "warn",
          4000
        );
      }
    } catch (err) {
      pushToast(`基准评测执行失败：${err instanceof Error ? err.message : String(err)}`, "error", 4000);
    } finally {
      setBenchBusy(false);
    }
  };

  const handleEvaluateCustomJson = async () => {
    if (!customDatasetJson.trim()) return;
    setBenchBusy(true);
    try {
      const parsed = JSON.parse(customDatasetJson) as BenchmarkDatasetDto;
      const report = await apiFetch<BenchmarkEvaluationReportDto>("/benchmark/evaluate", {
        method: "POST",
        body: JSON.stringify(parsed)
      });
      setBenchReport(report);
      pushToast(
        `自定义金标准评测完成：F1 ${(report.f1Score * 100).toFixed(1)}% · 容差内命中 ${(report.withinToleranceRate * 100).toFixed(1)}%`,
        "ok",
        4000
      );
    } catch (err) {
      pushToast(`JSON 解析或评测失败：${err instanceof Error ? err.message : String(err)}`, "error", 4000);
    } finally {
      setBenchBusy(false);
    }
  };

  const updateEdl = <K extends keyof GlobalAnalyzerSettingsDto["defaultEdlImport"]>(
    key: K,
    value: GlobalAnalyzerSettingsDto["defaultEdlImport"][K]
  ) => {
    setSettings((prev) => ({
      ...prev,
      defaultEdlImport: {
        ...prev.defaultEdlImport,
        [key]: value
      }
    }));
  };

  const enabledAnalyzerCount = [
    settings.enableChapterAnalyzer,
    settings.enableChromaprintAnalyzer,
    settings.enableKeyframeCreditsAnalyzer,
    settings.enableSubtitleCueAnalyzer,
    settings.enableDerivedPreview,
    settings.enableEdlSeedImport,
    settings.enableCommunitySources
  ].filter(Boolean).length;

  return (
    <div id="settings-top" className="pb-6">
      <PageHeader
        eyebrow="SYSTEM CONFIGURATION · ANALYZERS & BENCHMARK"
        title="全局系统设置"
        lead="统一配置多模态分析器开关、Chromaprint 静音/黑场边界吸附、历史 .edl 逆偏移还原与精度回归基准。"
        actions={
          <>
            {hasUnsavedChanges && <StatusBadge tone="warn">有未保存修改</StatusBadge>}
            <Link href="/connections/" className="btn btn--soft-info">
              <ExternalLink className="w-3.5 h-3.5" />
              全局投递策略
            </Link>
            <button
              type="button"
              onClick={handleReset}
              disabled={loading || resetting || saving}
              className="btn btn--soft-warn"
            >
              <RotateCcw className="w-3.5 h-3.5" />
              {resetting ? "重置中…" : "恢复推荐默认"}
            </button>
            <button
              type="button"
              onClick={handleSave}
              disabled={loading || saving}
              className="btn btn--accent"
            >
              <Save className="w-3.5 h-3.5" />
              {saving ? "保存中…" : "保存全局配置"}
            </button>
          </>
        }
      />

      <div className="max-w-[1440px] mx-auto px-4 sm:px-6 flex flex-col gap-6">
        {loading ? (
          <div className="grid grid-cols-1 xl:grid-cols-2 gap-6">
            <SkeletonCard lines={6} />
            <SkeletonCard lines={6} />
          </div>
        ) : (
          <div className="grid grid-cols-1 xl:grid-cols-2 gap-6 items-stretch">
            {/* Card 1: Multi-modal analyzer switches */}
            <section className="card min-w-0 flex flex-col gap-4">
              <div className="flex items-start justify-between gap-3">
                <div className="min-w-0">
                  <Eyebrow>ANALYZER PIPELINE</Eyebrow>
                  <h2
                    className="font-display text-[17px] flex items-center gap-2 mt-1"
                    style={{ color: "var(--ink)" }}
                  >
                    <SlidersHorizontal className="w-4 h-4 shrink-0" style={{ color: "var(--accent)" }} />
                    <span>分析器与来源开关</span>
                  </h2>
                </div>
                <StatusBadge tone="accent">{enabledAnalyzerCount}/7 已启用</StatusBadge>
              </div>

              <div className="flex flex-col gap-2.5">
                {(
                  [
                    [
                      "enableChapterAnalyzer",
                      "内嵌容器章节（analyzer.chapter）",
                      "读取 MKV/MP4 内置 OP/ED/Preview 章节标记，置信度最高（350）。"
                    ],
                    [
                      "enableChromaprintAnalyzer",
                      "Chromaprint 全季音频指纹（analyzer.chromaprint）",
                      "跨多集聚类投票提取精确 OP/ED 共享片段，支持静音/黑场切点精修（325）。"
                    ],
                    [
                      "enableKeyframeCreditsAnalyzer",
                      "关键帧与黑场片尾视觉检测（analyzer.keyframe）",
                      "对高密度暗场滚屏片尾执行连续聚合识别，作为无指纹单集兜底。"
                    ],
                    [
                      "enableSubtitleCueAnalyzer",
                      "CJK 多语种字幕预告/前情识别（analyzer.subtitle_cjk）",
                      "扫描内嵌与外挂 .ass/.srt 中的「下集预告 / 次回予告 / 前情提要」台词。"
                    ],
                    [
                      "enableDerivedPreview",
                      "片尾后尾段盲猜下集预告（analyzer.derived_preview）",
                      "默认关闭：防止把 Re:Zero 等番剧的片尾后 C-part 正片误标为下集预告。"
                    ],
                    [
                      "enableEdlSeedImport",
                      "存量 .edl 旁挂文件种子导入（seed.edl）",
                      "扫描媒体同目录既有 .edl 并执行逆偏移还原，季级漂移时自动受共识过滤约束。"
                    ],
                    [
                      "enableCommunitySources",
                      "社区片头库回退链（TheIntroDB / IntroDB / AniSkip）",
                      "仅在本地缺失 Intro/Credits 时补充查询，并受季级单源噪声防护过滤。"
                    ]
                  ] as const
                ).map(([key, title, desc]) => (
                  <SwitchOptionRow
                    key={key}
                    title={title}
                    description={desc}
                    checked={Boolean(settings[key])}
                    onChange={(next) => setSettings((prev) => ({ ...prev, [key]: next }))}
                  />
                ))}
              </div>
            </section>

            {/* Card 2: Chromaprint & Snap-to-Cut precision + HW transcode */}
            <section className="card min-w-0 flex flex-col gap-4">
              <div className="flex items-start justify-between gap-3">
                <div className="min-w-0">
                  <Eyebrow>CHROMAPRINT · SNAP-TO-CUT</Eyebrow>
                  <h2
                    className="font-display text-[17px] flex items-center gap-2 mt-1"
                    style={{ color: "var(--ink)" }}
                  >
                    <AudioWaveform className="w-4 h-4 shrink-0" style={{ color: "var(--accent)" }} />
                    <span>音频指纹与静音/黑场边界精修</span>
                  </h2>
                </div>
                <StatusBadge tone={settings.enableBoundarySnapToCut ? "ok" : "muted"}>
                  {settings.enableBoundarySnapToCut ? "边界吸附已启用" : "仅原始指纹边界"}
                </StatusBadge>
              </div>

              <SwitchOptionRow
                title="启用静音/黑场切点吸附（Snap-to-Cut）"
                description="Chromaprint 得出多集共识边界后，在起止点附近窗口执行轻量 FFmpeg silencedetect + blackdetect，消除 ±1~2s 指纹窗口抖动。"
                checked={settings.enableBoundarySnapToCut}
                onChange={(next) => setSettings((prev) => ({ ...prev, enableBoundarySnapToCut: next }))}
              />

              <div className="grid grid-cols-1 sm:grid-cols-2 gap-4">
                <Field label="边界吸附搜索半径（秒）" hint="建议 2.5 ~ 4.5s，默认 3.5s">
                  <input
                    type="number"
                    step="0.5"
                    min={0.5}
                    max={10}
                    value={settings.boundarySnapSearchRadiusSeconds}
                    onChange={(e) =>
                      setSettings((prev) => ({
                        ...prev,
                        boundarySnapSearchRadiusSeconds: Number(e.target.value) || 3.5
                      }))
                    }
                    className="input-cw font-mono-tech tabular-nums"
                  />
                </Field>
                <Field label="静音判定阈值（dB）" hint="越低越严格，默认 -40 dB">
                  <input
                    type="number"
                    step="1"
                    min={-70}
                    max={-15}
                    value={settings.silenceNoiseThresholdDb}
                    onChange={(e) =>
                      setSettings((prev) => ({
                        ...prev,
                        silenceNoiseThresholdDb: Number(e.target.value) || -40
                      }))
                    }
                    className="input-cw font-mono-tech tabular-nums"
                  />
                </Field>
                <Field label="最短静音时长（秒）" hint="过滤瞬时音谷，默认 0.25s">
                  <input
                    type="number"
                    step="0.05"
                    min={0.05}
                    max={3}
                    value={settings.silenceMinDurationSeconds}
                    onChange={(e) =>
                      setSettings((prev) => ({
                        ...prev,
                        silenceMinDurationSeconds: Number(e.target.value) || 0.25
                      }))
                    }
                    className="input-cw font-mono-tech tabular-nums"
                  />
                </Field>
                <Field label="黑场转场最小时长（秒）" hint="捕获场景黑屏切点，默认 0.15s">
                  <input
                    type="number"
                    step="0.05"
                    min={0.04}
                    max={2}
                    value={settings.blackDetectMinDurationSeconds}
                    onChange={(e) =>
                      setSettings((prev) => ({
                        ...prev,
                        blackDetectMinDurationSeconds: Number(e.target.value) || 0.15
                      }))
                    }
                    className="input-cw font-mono-tech tabular-nums"
                  />
                </Field>
                <Field label="全季共识聚类容差（秒）" hint="同季多集指纹聚类窗口，默认 15s">
                  <input
                    type="number"
                    step="1"
                    min={2}
                    max={60}
                    value={settings.chromaprintConsensusClusterToleranceSeconds}
                    onChange={(e) =>
                      setSettings((prev) => ({
                        ...prev,
                        chromaprintConsensusClusterToleranceSeconds: Number(e.target.value) || 15
                      }))
                    }
                    className="input-cw font-mono-tech tabular-nums"
                  />
                </Field>
                <Field label="片尾贴底吸附窗口（秒）" hint="片尾距 EOF 在此秒数内自动贴齐，默认 4s">
                  <input
                    type="number"
                    step="0.5"
                    min={0}
                    max={15}
                    value={settings.chromaprintEofSnapWindowSeconds}
                    onChange={(e) =>
                      setSettings((prev) => ({
                        ...prev,
                        chromaprintEofSnapWindowSeconds: Number(e.target.value) || 4
                      }))
                    }
                    className="input-cw font-mono-tech tabular-nums"
                  />
                </Field>
              </div>

              <div
                className="pt-4 grid grid-cols-1 sm:grid-cols-2 gap-4"
                style={{ borderTop: "1px solid var(--line)" }}
              >
                <Field
                  label="精修台硬件转码回退"
                  hint="浏览器不支持 HEVC 直通时优先启用 GPU/核显，异常自动回退 CPU x264"
                >
                  <select
                    value={settings.playbackTranscodeMode ?? "Auto"}
                    onChange={(e) =>
                      setSettings((prev) => ({
                        ...prev,
                        playbackTranscodeMode: e.target.value as HardwareTranscodeMode
                      }))
                    }
                    className="input-cw"
                  >
                    <option value="Auto">Auto · 自动探测（GPU 优先 → CPU）</option>
                    <option value="Nvenc">NVIDIA NVENC（h264_nvenc）</option>
                    <option value="Qsv">Intel Quick Sync（h264_qsv）</option>
                    <option value="Vaapi">Linux VAAPI（h264_vaapi）</option>
                    <option value="Software">纯软件 CPU（libx264 ultrafast）</option>
                  </select>
                </Field>
                <Field label="VAAPI 渲染设备路径" hint="Unraid/Linux 透传核显默认 /dev/dri/renderD128">
                  <input
                    type="text"
                    value={settings.vaapiDevicePath ?? "/dev/dri/renderD128"}
                    onChange={(e) =>
                      setSettings((prev) => ({
                        ...prev,
                        vaapiDevicePath: e.target.value
                      }))
                    }
                    className="input-cw font-mono-tech text-[13px]"
                  />
                </Field>
                <Field
                  label="双段式片尾（双 ED）默认跳过方案"
                  hint="如最终话出现「黑底 Staff 表 + 常规 ED」双段片尾时的默认自动仲裁策略（均可在精修台单集覆盖）"
                >
                  <select
                    value={settings.doubleCreditsSkipStrategy ?? "PromptManual"}
                    onChange={(e) =>
                      setSettings((prev) => ({
                        ...prev,
                        doubleCreditsSkipStrategy: e.target.value as DoubleCreditsSkipStrategy
                      }))
                    }
                    className="input-cw"
                  >
                    <option value="PromptManual">仅标冲突并提示人工仲裁（推荐默认）</option>
                    <option value="SkipBoth">全跳过 · 合并跳过第一段 + 第二段</option>
                    <option value="SkipFirstOnly">只跳过第一段 · 跳过前段，保留第二段</option>
                    <option value="SkipSecondOnly">只跳过第二段 · 保留第一段，跳过后段</option>
                  </select>
                </Field>
              </div>
            </section>

            {/* Card 3: Default .edl Inverse-Offset Options */}
            <section className="card min-w-0 flex flex-col gap-4">
              <div className="flex items-start justify-between gap-3">
                <div className="min-w-0">
                  <Eyebrow>LEGACY EDL SEED NORMALIZATION</Eyebrow>
                  <h2
                    className="font-display text-[17px] flex items-center gap-2 mt-1"
                    style={{ color: "var(--ink)" }}
                  >
                    <FileCode2 className="w-4 h-4 shrink-0" style={{ color: "var(--accent)" }} />
                    <span>默认 .edl 种子逆偏移还原</span>
                  </h2>
                </div>
                <StatusBadge tone="accent">入库自动归一</StatusBadge>
              </div>

              <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
                <SwitchOptionRow
                  title="启用历史首尾偏移逆抵消"
                  checked={settings.defaultEdlImport.inverseOffsetEnabled}
                  onChange={(next) => updateEdl("inverseOffsetEnabled", next)}
                />
                <SwitchOptionRow
                  title="还原历史片尾 -5s 缓冲截断"
                  checked={settings.defaultEdlImport.restoreTailBufferTruncation}
                  onChange={(next) => updateEdl("restoreTailBufferTruncation", next)}
                />
              </div>

              <div className="grid grid-cols-1 sm:grid-cols-2 gap-4">
                <Field label="历史起始偏移（秒）" hint="旧插件导出时曾加过的 Start Offset">
                  <input
                    type="number"
                    step="0.5"
                    min={-30}
                    max={30}
                    value={settings.defaultEdlImport.historicalStartOffsetSeconds}
                    onChange={(e) => updateEdl("historicalStartOffsetSeconds", Number(e.target.value) || 0)}
                    className="input-cw font-mono-tech tabular-nums"
                  />
                </Field>
                <Field label="历史结束偏移（秒）" hint="旧插件导出时曾加过的 End Offset">
                  <input
                    type="number"
                    step="0.5"
                    min={-30}
                    max={30}
                    value={settings.defaultEdlImport.historicalEndOffsetSeconds}
                    onChange={(e) => updateEdl("historicalEndOffsetSeconds", Number(e.target.value) || 0)}
                    className="input-cw font-mono-tech tabular-nums"
                  />
                </Field>
                <Field label="历史片尾缓冲（秒）" hint="典型值为 5.0 秒">
                  <input
                    type="number"
                    step="0.5"
                    min={0}
                    max={30}
                    value={settings.defaultEdlImport.historicalTailBufferSeconds}
                    onChange={(e) => updateEdl("historicalTailBufferSeconds", Number(e.target.value) || 5)}
                    className="input-cw font-mono-tech tabular-nums"
                  />
                </Field>
                <Field label="片尾还原匹配容差（秒）" hint="距 duration - buffer 在此范围内还原至 EOF">
                  <input
                    type="number"
                    step="0.1"
                    min={0.1}
                    max={5}
                    value={settings.defaultEdlImport.tailRestoreToleranceSeconds}
                    onChange={(e) => updateEdl("tailRestoreToleranceSeconds", Number(e.target.value) || 0.6)}
                    className="input-cw font-mono-tech tabular-nums"
                  />
                </Field>
              </div>

              <Notice tone="info">
                <strong>单库无损原则：</strong>
                TimeNotch 数据库始终保存零偏移原始切点；各播放器的片头/片尾跳过偏移（Intro/Outro Offset）统一在「连接与策略」页面的全局投递策略与单播放器覆写中实时生效。
              </Notice>
            </section>

            {/* Card 4: Accuracy Benchmark & Golden Dataset Evaluation (F-013) */}
            <section className="card min-w-0 flex flex-col gap-4">
              <div className="flex items-start justify-between gap-3">
                <div className="min-w-0">
                  <Eyebrow>ACCURACY BENCHMARK</Eyebrow>
                  <h2
                    className="font-display text-[17px] flex items-center gap-2 mt-1"
                    style={{ color: "var(--ink)" }}
                  >
                    <FlaskConical className="w-4 h-4 shrink-0" style={{ color: "var(--accent)" }} />
                    <span>检测精度金标准与回归评测</span>
                  </h2>
                </div>
                <StatusBadge tone="ok">零路径脱敏</StatusBadge>
              </div>

              <p className="text-[13px] leading-relaxed" style={{ color: "var(--ink-2)" }}>
                从库内已人工确认（ManualUser）的片段导出脱敏金标准快照（不包含任何本地路径或密钥），并在当前仲裁与季级共识规则下计算
                Precision / Recall / F1 / 边界 MAE 与 P95 误差。
              </p>

              <div
                className="flex flex-wrap items-center justify-between gap-3 rounded-[10px] px-3.5 py-2.5"
                style={{ backgroundColor: "var(--surface-2)", border: "1px solid var(--line)" }}
              >
                <Switch
                  checked={verifiedOnly}
                  onChange={setVerifiedOnly}
                  label="仅导出人工确认（ManualUser）剧集"
                />
                <label className="inline-flex items-center gap-2 text-[12.5px]" style={{ color: "var(--ink-2)" }}>
                  <span>边界容差</span>
                  <input
                    type="number"
                    step="0.5"
                    min={0.5}
                    max={10}
                    value={toleranceSec}
                    onChange={(e) => setToleranceSec(Number(e.target.value) || 1.5)}
                    className="input-cw font-mono-tech tabular-nums !w-20 !min-h-[32px] !py-1 !px-2.5 text-[12.5px]"
                  />
                  <span>秒</span>
                </label>
              </div>

              <div className="flex flex-wrap items-center gap-2.5">
                <button
                  type="button"
                  disabled={benchBusy}
                  onClick={() => void handleExportAndEvaluate(false)}
                  className="btn btn--info"
                >
                  <Play className="w-3.5 h-3.5" />
                  {benchBusy ? "评测中…" : "一键跑分（当前库）"}
                </button>
                <button
                  type="button"
                  disabled={benchBusy}
                  onClick={() => void handleExportAndEvaluate(true)}
                  className="btn btn--soft-ok"
                >
                  <Download className="w-3.5 h-3.5" />
                  导出脱敏金标准 JSON
                </button>
                <button
                  type="button"
                  onClick={() => setShowCustomJson((v) => !v)}
                  className="btn btn--soft-info"
                >
                  {showCustomJson ? "收起外部 JSON" : "粘贴外部金标准评测"}
                </button>
              </div>

              {showCustomJson && (
                <div className="flex flex-col gap-2.5">
                  <textarea
                    rows={5}
                    value={customDatasetJson}
                    onChange={(e) => setCustomDatasetJson(e.target.value)}
                    placeholder="粘贴导出的 timenotch-golden-benchmark.json 内容…"
                    className="input-cw font-mono-tech text-[12px] min-h-[120px]"
                  />
                  <div>
                    <button
                      type="button"
                      disabled={benchBusy || !customDatasetJson.trim()}
                      onClick={() => void handleEvaluateCustomJson()}
                      className="btn btn--info"
                    >
                      <Activity className="w-3.5 h-3.5" />
                      评测此 JSON 数据集
                    </button>
                  </div>
                </div>
              )}

              {benchReport && (
                <div className="flex flex-col gap-3 pt-3" style={{ borderTop: "1px solid var(--line)" }}>
                  <div className="flex flex-wrap items-center justify-between gap-2 text-[12.5px]">
                    <span className="font-medium flex items-center gap-1.5" style={{ color: "var(--ink)" }}>
                      <CheckCircle2 className="w-4 h-4 shrink-0" style={{ color: "var(--ok)" }} />
                      <span>
                        {benchReport.datasetName}（{benchReport.totalSeasons} 季 / {benchReport.totalEpisodes} 集）
                      </span>
                    </span>
                    <span className="font-mono-tech text-[11.5px]" style={{ color: "var(--ink-3)" }}>
                      容差 ±{benchReport.toleranceSeconds}s
                    </span>
                  </div>

                  <div className="grid grid-cols-2 sm:grid-cols-4 gap-2.5">
                    {[
                      ["F1 分数", `${(benchReport.f1Score * 100).toFixed(1)}%`],
                      ["容差内命中", `${(benchReport.withinToleranceRate * 100).toFixed(1)}%`],
                      ["边界 MAE", `${benchReport.boundaryMaeSeconds.toFixed(2)}s`],
                      ["P95 误差", `${benchReport.boundaryP95Seconds.toFixed(2)}s`],
                      ["精确率 P", `${(benchReport.precision * 100).toFixed(1)}%`],
                      ["召回率 R", `${(benchReport.recall * 100).toFixed(1)}%`],
                      ["误检 FP", String(benchReport.falsePositives)],
                      ["漏检 FN", String(benchReport.falseNegatives)]
                    ].map(([k, v]) => (
                      <div
                        key={k}
                        className="rounded-[10px] px-3 py-2.5"
                        style={{ backgroundColor: "var(--surface-2)", border: "1px solid var(--line)" }}
                      >
                        <div className="text-[11px]" style={{ color: "var(--ink-3)" }}>
                          {k}
                        </div>
                        <div
                          className="font-mono-tech tabular-nums text-[14px] font-semibold mt-0.5"
                          style={{ color: "var(--ink)" }}
                        >
                          {v}
                        </div>
                      </div>
                    ))}
                  </div>

                  {benchReport.mismatches.length > 0 && (
                    <div
                      className="max-h-48 overflow-auto rounded-[10px]"
                      style={{ border: "1px solid var(--line)" }}
                    >
                      <table className="w-full text-[12px]">
                        <thead
                          style={{
                            backgroundColor: "var(--surface-2)",
                            color: "var(--ink-3)",
                            borderBottom: "1px solid var(--line)"
                          }}
                        >
                          <tr>
                            <th className="text-left font-medium px-3 py-2">剧集</th>
                            <th className="text-left font-medium px-3 py-2">类型</th>
                            <th className="text-left font-medium px-3 py-2">问题</th>
                            <th className="text-left font-medium px-3 py-2">期望 → 预测</th>
                          </tr>
                        </thead>
                        <tbody className="tn-divide-y">
                          {benchReport.mismatches.slice(0, 30).map((m, i) => (
                            <tr key={`${m.episodeKey}-${m.kind}-${i}`}>
                              <td className="px-3 py-2 font-mono-tech" style={{ color: "var(--ink)" }}>
                                {m.seasonLabel} {m.episodeKey}
                              </td>
                              <td className="px-3 py-2" style={{ color: "var(--ink-2)" }}>
                                {KIND_LABELS[m.kind] ?? m.kind}
                              </td>
                              <td className="px-3 py-2" style={{ color: "var(--warn-fg)" }}>
                                {m.issueType}
                              </td>
                              <td className="px-3 py-2 font-mono-tech text-[11.5px]" style={{ color: "var(--ink-2)" }}>
                                {m.expectedStart != null ? `${m.expectedStart}–${m.expectedEnd}s` : "—"} →{" "}
                                {m.predictedStart != null ? `${m.predictedStart}–${m.predictedEnd}s` : "—"}
                              </td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    </div>
                  )}

                  {exportedDataset && benchReport.mismatches.length === 0 && (
                    <Notice tone="ok">
                      所有期望片段均零误检、零漏检且落在 ±{benchReport.toleranceSeconds}s 容差范围内。
                    </Notice>
                  )}
                </div>
              )}
            </section>
          </div>
        )}

        <OperationsAndSecuritySection />
      </div>
    </div>
  );
}
