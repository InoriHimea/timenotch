"use client";

import React, { useEffect, useState } from "react";
import { createPortal } from "react-dom";
import {
  Image as ImageIcon,
  Link2,
  RefreshCw,
  RotateCcw,
  Save,
  Sliders,
  Upload,
  X
} from "lucide-react";
import { apiFetch, getApiBase, SeriesCatalogItemDto } from "@/lib/api";
import { useToast } from "@/components/ToastProvider";

interface SeriesMetadataModalProps {
  open: boolean;
  item: SeriesCatalogItemDto;
  onClose: () => void;
  onSaved: () => void;
}

export function SeriesMetadataModal({ open, item, onClose, onSaved }: SeriesMetadataModalProps) {
  const { pushToast } = useToast();
  const [mounted, setMounted] = useState(false);
  const [tab, setTab] = useState<"metadata" | "artwork">("metadata");

  // Metadata fields
  const [title, setTitle] = useState(item.series.title);
  const [originalTitle, setOriginalTitle] = useState(item.series.originalTitle ?? "");
  const [englishTitle, setEnglishTitle] = useState(item.series.englishTitle ?? "");
  const [year, setYear] = useState(item.series.year ? String(item.series.year) : "");
  const [isAnime, setIsAnime] = useState(item.series.isAnime);
  const [tmdbId, setTmdbId] = useState(item.series.providerIds.tmdbId ?? "");
  const [tvdbId, setTvdbId] = useState(item.series.providerIds.tvdbId ?? "");
  const [imdbId, setImdbId] = useState(item.series.providerIds.imdbId ?? "");
  const [aniListId, setAniListId] = useState(item.series.providerIds.aniListId ?? "");
  const [malId, setMalId] = useState(item.series.providerIds.malId ?? "");
  const [bangumiId, setBangumiId] = useState(item.series.providerIds.bangumiId ?? "");
  const [refreshAfterSave, setRefreshAfterSave] = useState(true);
  const [savingMeta, setSavingMeta] = useState(false);

  // Artwork override fields
  const [artKind, setArtKind] = useState<"poster" | "backdrop">("poster");
  const [imageUrl, setImageUrl] = useState("");
  const [uploading, setUploading] = useState(false);
  const [previewNonce, setPreviewNonce] = useState(0);

  useEffect(() => setMounted(true), []);

  useEffect(() => {
    if (!open) return;
    setTitle(item.series.title);
    setOriginalTitle(item.series.originalTitle ?? "");
    setEnglishTitle(item.series.englishTitle ?? "");
    setYear(item.series.year ? String(item.series.year) : "");
    setIsAnime(item.series.isAnime);
    setTmdbId(item.series.providerIds.tmdbId ?? "");
    setTvdbId(item.series.providerIds.tvdbId ?? "");
    setImdbId(item.series.providerIds.imdbId ?? "");
    setAniListId(item.series.providerIds.aniListId ?? "");
    setMalId(item.series.providerIds.malId ?? "");
    setBangumiId(item.series.providerIds.bangumiId ?? "");
    setImageUrl("");
  }, [open, item]);

  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") onClose();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [open, onClose]);

  async function saveMetadata(e: React.FormEvent) {
    e.preventDefault();
    setSavingMeta(true);
    try {
      await apiFetch(`/series/${item.series.seriesId}/metadata`, {
        method: "PUT",
        body: JSON.stringify({
          title,
          originalTitle,
          englishTitle,
          year: year.trim() ? Number(year) : null,
          isAnime,
          providerIds: {
            tmdbId: tmdbId.trim() || null,
            tvdbId: tvdbId.trim() || null,
            imdbId: imdbId.trim() || null,
            aniListId: aniListId.trim() || null,
            malId: malId.trim() || null,
            bangumiId: bangumiId.trim() || null
          },
          refreshArtwork: refreshAfterSave
        })
      });
      pushToast(refreshAfterSave ? "元数据已保存，并已刷新海报匹配" : "元数据已保存", "ok");
      setPreviewNonce((n) => n + 1);
      onSaved();
      onClose();
    } catch (err) {
      pushToast(`保存失败：${err instanceof Error ? err.message : "未知错误"}`, "error");
    } finally {
      setSavingMeta(false);
    }
  }

  async function applyImageUrl() {
    if (!imageUrl.trim()) {
      pushToast("请粘贴有效的图片 URL", "warn");
      return;
    }
    setUploading(true);
    try {
      await apiFetch(`/series/${item.series.seriesId}/artwork/custom`, {
        method: "POST",
        body: JSON.stringify({ kind: artKind, imageUrl: imageUrl.trim() })
      });
      pushToast(`已替换自定义${artKind === "poster" ? "海报" : "背景图"}`, "ok");
      setImageUrl("");
      setPreviewNonce((n) => n + 1);
      onSaved();
    } catch (err) {
      pushToast(`替换失败：${err instanceof Error ? err.message : "下载失败"}`, "error");
    } finally {
      setUploading(false);
    }
  }

  async function uploadImageFile(file: File) {
    setUploading(true);
    try {
      const form = new FormData();
      form.append("kind", artKind);
      form.append("file", file);
      const res = await fetch(`${getApiBase()}/series/${item.series.seriesId}/artwork/custom`, {
        method: "POST",
        credentials: "include",
        body: form
      });
      if (!res.ok) {
        const txt = await res.text().catch(() => res.statusText);
        throw new Error(txt);
      }
      pushToast(`已上传自定义${artKind === "poster" ? "海报" : "背景图"}`, "ok");
      setPreviewNonce((n) => n + 1);
      onSaved();
    } catch (err) {
      pushToast(`上传失败：${err instanceof Error ? err.message : "格式不支持"}`, "error");
    } finally {
      setUploading(false);
    }
  }

  async function resetCustomArtwork() {
    setUploading(true);
    try {
      await apiFetch(`/series/${item.series.seriesId}/artwork/custom?kind=${artKind}`, {
        method: "DELETE"
      });
      pushToast(`已清除自定义${artKind === "poster" ? "海报" : "背景图"}，恢复自动解析`, "info");
      setPreviewNonce((n) => n + 1);
      onSaved();
    } catch (err) {
      pushToast(`恢复失败：${err instanceof Error ? err.message : "未知错误"}`, "error");
    } finally {
      setUploading(false);
    }
  }

  if (!open || !mounted) return null;

  const previewSrc =
    artKind === "poster"
      ? `${getApiBase()}/series/${item.series.seriesId}/poster?v=${previewNonce}`
      : `${getApiBase()}/series/${item.series.seriesId}/backdrop?v=${previewNonce}`;

  return createPortal(
    <div
      className="fixed inset-0 z-50 flex items-center justify-center p-4"
      style={{ backgroundColor: "rgba(5, 8, 14, 0.72)", backdropFilter: "blur(6px)" }}
      onClick={onClose}
    >
      <div
        role="dialog"
        aria-modal="true"
        aria-label="编辑剧集元数据与封面"
        className="w-full max-w-[640px] max-h-[90vh] overflow-y-auto rounded-[16px] flex flex-col"
        style={{
          backgroundColor: "var(--surface)",
          border: "1px solid var(--line-strong)",
          boxShadow: "var(--shadow-3)"
        }}
        onClick={(e) => e.stopPropagation()}
      >
        <div
          className="px-5 py-4 flex items-center justify-between gap-3 sticky top-0 z-10"
          style={{ backgroundColor: "var(--surface)", borderBottom: "1px solid var(--line)" }}
        >
          <div className="flex items-center gap-2.5">
            <div
              className="w-8 h-8 rounded-[9px] flex items-center justify-center shrink-0"
              style={{ backgroundColor: "var(--accent-soft)", color: "var(--accent-text)" }}
            >
              <Sliders className="w-4 h-4" />
            </div>
            <div>
              <h2 className="font-display text-[17px] leading-tight" style={{ color: "var(--ink)" }}>
                元数据与封面纠偏
              </h2>
              <p className="text-[12px] mt-0.5 truncate max-w-[400px]" style={{ color: "var(--ink-3)" }}>
                {item.series.title}
              </p>
            </div>
          </div>
          <button type="button" onClick={onClose} className="btn btn--ghost p-1.5" aria-label="关闭元数据弹窗">
            <X className="w-4 h-4" />
          </button>
        </div>

        {/* Tabs */}
        <div className="px-5 pt-3 flex items-center gap-2">
          <button
            type="button"
            onClick={() => setTab("metadata")}
            className={`px-3 py-1.5 rounded-[8px] text-[12.5px] font-medium inline-flex items-center gap-1.5 transition-colors`}
            style={{
              backgroundColor: tab === "metadata" ? "var(--accent-soft)" : "var(--surface-2)",
              color: tab === "metadata" ? "var(--accent-text)" : "var(--ink-2)",
              border: tab === "metadata" ? "1px solid color-mix(in srgb, var(--accent) 40%, transparent)" : "1px solid var(--line)"
            }}
          >
            <Sliders className="w-3.5 h-3.5" />
            标题与外部 ID
          </button>
          <button
            type="button"
            onClick={() => setTab("artwork")}
            className="px-3 py-1.5 rounded-[8px] text-[12.5px] font-medium inline-flex items-center gap-1.5 transition-colors"
            style={{
              backgroundColor: tab === "artwork" ? "var(--accent-soft)" : "var(--surface-2)",
              color: tab === "artwork" ? "var(--accent-text)" : "var(--ink-2)",
              border: tab === "artwork" ? "1px solid color-mix(in srgb, var(--accent) 40%, transparent)" : "1px solid var(--line)"
            }}
          >
            <ImageIcon className="w-3.5 h-3.5" />
            自定义海报 / 背景图
          </button>
        </div>

        {tab === "metadata" ? (
          <form onSubmit={saveMetadata} className="p-5 flex flex-col gap-4">
            <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
              <label className="sm:col-span-2 flex flex-col gap-1">
                <span className="text-[11.5px] font-medium" style={{ color: "var(--ink-2)" }}>主标题</span>
                <input className="input-cw text-[13px] py-1.5" value={title} onChange={(e) => setTitle(e.target.value)} required />
              </label>
              <label className="flex flex-col gap-1">
                <span className="text-[11.5px] font-medium" style={{ color: "var(--ink-2)" }}>年份</span>
                <input
                  type="number"
                  className="input-cw text-[13px] py-1.5 font-mono-tech"
                  value={year}
                  onChange={(e) => setYear(e.target.value)}
                  placeholder="2024"
                />
              </label>
            </div>

            <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
              <label className="flex flex-col gap-1">
                <span className="text-[11.5px] font-medium" style={{ color: "var(--ink-2)" }}>原名（日文 / 原标题）</span>
                <input className="input-cw text-[13px] py-1.5" value={originalTitle} onChange={(e) => setOriginalTitle(e.target.value)} />
              </label>
              <label className="flex flex-col gap-1">
                <span className="text-[11.5px] font-medium" style={{ color: "var(--ink-2)" }}>英文名（用于 TMDB / AniList / TVMaze 匹配）</span>
                <input className="input-cw text-[13px] py-1.5" value={englishTitle} onChange={(e) => setEnglishTitle(e.target.value)} />
              </label>
            </div>

            <label className="inline-flex items-center gap-2 text-[12.5px] cursor-pointer" style={{ color: "var(--ink-2)" }}>
              <input type="checkbox" checked={isAnime} onChange={(e) => setIsAnime(e.target.checked)} />
              标记为番剧 / 动画（开启 AniList / Bangumi / AniSkip / 番剧预告推导优先）
            </label>

            <div className="pt-2" style={{ borderTop: "1px solid var(--line)" }}>
              <div className="text-[12px] font-semibold mb-2.5" style={{ color: "var(--ink)" }}>
                外部数据库 ID（用于精准拉取海报、社区时间轴与中央库匹配）
              </div>
              <div className="grid grid-cols-2 sm:grid-cols-3 gap-2.5">
                {[
                  { label: "TMDB ID", val: tmdbId, set: setTmdbId, ph: "例如 209867" },
                  { label: "TVDB ID", val: tvdbId, set: setTvdbId, ph: "例如 424536" },
                  { label: "IMDb ID", val: imdbId, set: setImdbId, ph: "例如 tt22248376" },
                  { label: "AniList ID", val: aniListId, set: setAniListId, ph: "例如 154587" },
                  { label: "MAL ID", val: malId, set: setMalId, ph: "例如 52991" },
                  { label: "Bangumi ID", val: bangumiId, set: setBangumiId, ph: "例如 400602" }
                ].map((f) => (
                  <label key={f.label} className="flex flex-col gap-1">
                    <span className="text-[11px] font-mono-tech" style={{ color: "var(--ink-3)" }}>{f.label}</span>
                    <input
                      className="input-cw text-[12.5px] py-1.5 font-mono-tech"
                      value={f.val}
                      onChange={(e) => f.set(e.target.value)}
                      placeholder={f.ph}
                    />
                  </label>
                ))}
              </div>
            </div>

            <label className="inline-flex items-center gap-2 text-[12.5px] cursor-pointer" style={{ color: "var(--ink-2)" }}>
              <input type="checkbox" checked={refreshAfterSave} onChange={(e) => setRefreshAfterSave(e.target.checked)} />
              保存后自动清除旧海报缓存并按新 ID 重新匹配海报
            </label>

            <div className="flex items-center justify-end gap-2 pt-2" style={{ borderTop: "1px solid var(--line)" }}>
              <button type="button" onClick={onClose} className="btn btn--secondary text-[12.5px] px-3 py-1.5 min-h-[34px]">取消</button>
              <button type="submit" disabled={savingMeta} className="btn btn--accent text-[12.5px] px-4 py-1.5 min-h-[34px] inline-flex items-center gap-1.5">
                {savingMeta ? <RefreshCw className="w-3.5 h-3.5 animate-spin" /> : <Save className="w-3.5 h-3.5" />}
                保存元数据
              </button>
            </div>
          </form>
        ) : (
          <div className="p-5 flex flex-col gap-4">
            <div className="flex items-center justify-between gap-2">
              <div className="flex items-center gap-2">
                {(["poster", "backdrop"] as const).map((k) => (
                  <button
                    key={k}
                    type="button"
                    onClick={() => setArtKind(k)}
                    className="px-3 py-1 rounded-[7px] text-[12px] font-medium"
                    style={{
                      backgroundColor: artKind === k ? "var(--accent-soft)" : "var(--surface-2)",
                      color: artKind === k ? "var(--accent-text)" : "var(--ink-2)",
                      border: artKind === k ? "1px solid color-mix(in srgb, var(--accent) 40%, transparent)" : "1px solid var(--line)"
                    }}
                  >
                    {k === "poster" ? "竖版海报 (2:3)" : "横版背景图 (16:9)"}
                  </button>
                ))}
              </div>
              <button
                type="button"
                onClick={resetCustomArtwork}
                disabled={uploading}
                className="btn btn--secondary text-[12px] px-2.5 py-1 min-h-[30px] inline-flex items-center gap-1"
              >
                <RotateCcw className="w-3.5 h-3.5" />
                恢复自动匹配
              </button>
            </div>

            <div className="grid grid-cols-1 sm:grid-cols-3 gap-4 items-start">
              <div
                className={`rounded-[10px] overflow-hidden relative ${artKind === "poster" ? "aspect-[2/3]" : "aspect-video sm:col-span-2"}`}
                style={{ backgroundColor: "var(--surface-2)", border: "1px solid var(--line)" }}
              >
                {/* eslint-disable-next-line @next/next/no-img-element */}
                <img
                  src={previewSrc}
                  alt={artKind === "poster" ? "海报预览" : "背景预览"}
                  className="w-full h-full object-cover"
                />
              </div>

              <div className={`${artKind === "poster" ? "sm:col-span-2" : "sm:col-span-1"} flex flex-col gap-3`}>
                <div
                  className="p-3 rounded-[10px] flex flex-col gap-2"
                  style={{ backgroundColor: "var(--surface-2)", border: "1px solid var(--line)" }}
                >
                  <div className="text-[12px] font-semibold flex items-center gap-1.5" style={{ color: "var(--ink)" }}>
                    <Upload className="w-3.5 h-3.5" style={{ color: "var(--accent-text)" }} />
                    上传本地图片
                  </div>
                  <p className="text-[11px]" style={{ color: "var(--ink-3)" }}>
                    支持 JPG / PNG / WebP（≤ 12MB），仅存放在 TimeNotch 数据目录，不修改原始媒体文件夹。
                  </p>
                  <label className="btn btn--secondary text-[12px] py-1.5 px-3 min-h-[34px] inline-flex items-center justify-center gap-1.5 cursor-pointer">
                    <Upload className="w-3.5 h-3.5" />
                    {uploading ? "上传中…" : "选择图片文件"}
                    <input
                      type="file"
                      accept="image/jpeg,image/png,image/webp"
                      className="hidden"
                      disabled={uploading}
                      onChange={(e) => {
                        const f = e.target.files?.[0];
                        if (f) uploadImageFile(f);
                        e.target.value = "";
                      }}
                    />
                  </label>
                </div>

                <div
                  className="p-3 rounded-[10px] flex flex-col gap-2"
                  style={{ backgroundColor: "var(--surface-2)", border: "1px solid var(--line)" }}
                >
                  <div className="text-[12px] font-semibold flex items-center gap-1.5" style={{ color: "var(--ink)" }}>
                    <Link2 className="w-3.5 h-3.5" style={{ color: "var(--accent-text)" }} />
                    或粘贴图片链接
                  </div>
                  <input
                    type="url"
                    value={imageUrl}
                    onChange={(e) => setImageUrl(e.target.value)}
                    placeholder="https://image.tmdb.org/t/p/w500/..."
                    className="input-cw text-[12px] py-1.5"
                  />
                  <button
                    type="button"
                    onClick={applyImageUrl}
                    disabled={uploading || !imageUrl.trim()}
                    className="btn btn--accent text-[12px] py-1.5 px-3 min-h-[34px] inline-flex items-center justify-center gap-1.5"
                  >
                    {uploading ? <RefreshCw className="w-3.5 h-3.5 animate-spin" /> : <Save className="w-3.5 h-3.5" />}
                    下载并应用
                  </button>
                </div>
              </div>
            </div>
          </div>
        )}
      </div>
    </div>,
    document.body
  );
}
