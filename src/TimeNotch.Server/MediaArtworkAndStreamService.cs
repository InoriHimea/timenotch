// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using TimeNotch.Analyzers.BuiltIn.FFmpeg;
using TimeNotch.Contracts.Models;

namespace TimeNotch.Server;

public enum ArtworkKind
{
    Poster,
    Backdrop
}

public sealed record ResolvedArtwork(
    string FilePath,
    string ContentType,
    string Source);

public sealed record PlaybackAudioTrack(
    int StreamIndex,
    int AudioIndex,
    string? Codec,
    string? Language,
    string? Title,
    int? Channels,
    bool IsDefault);

public sealed record PlaybackSubtitleTrack(
    string TrackId,
    string Source,
    int? StreamIndex,
    string? Codec,
    string? Language,
    string? Title,
    bool IsDefault);

public sealed record PlaybackStreamInfo(
    bool FileExists,
    bool DirectPlay,
    bool CanRemuxVideoCopy,
    double DurationSeconds,
    int? Width,
    int? Height,
    string? VideoCodec,
    string? AudioCodec,
    string? PixelFormat,
    bool HasAudio,
    bool HasSubtitles,
    string ContentType,
    IReadOnlyList<PlaybackAudioTrack>? AudioTracks = null,
    IReadOnlyList<PlaybackSubtitleTrack>? SubtitleTracks = null,
    bool CanRemuxHevcCopy = false,
    bool CanCopyAudio = false,
    string TranscodeEncoder = "libx264",
    IReadOnlyList<string>? AvailableHardwareEncoders = null,
    bool HasStyledAssSubtitles = false);

public sealed class MediaArtworkAndStreamService
{
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp"];
    private static readonly string[] PosterBaseNames = ["poster", "folder", "cover", "show", "season-all-poster", "season01-poster"];
    private static readonly string[] BackdropBaseNames = ["fanart", "backdrop", "landscape", "background", "banner"];
    private static readonly HashSet<string> TextSubtitleCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "subrip", "srt", "ass", "ssa", "webvtt", "mov_text", "text"
    };

    private readonly string _cacheDir;
    private readonly string _customDir;
    private readonly FFmpegMediaProbeService _ffmpegProbe;
    private readonly SemaphoreSlim _hwProbeLock = new(1, 1);
    private IReadOnlyList<string>? _availableHwEncoders;
    private readonly ConcurrentDictionary<HardwareTranscodeMode, bool> _failedHwEncoders = new();
    private readonly Func<HttpClient> _httpClientFactory;
    private readonly ILogger<MediaArtworkAndStreamService> _logger;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _fetchLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PlaybackStreamInfo> _probeCache = new(StringComparer.OrdinalIgnoreCase);

    public MediaArtworkAndStreamService(
        string dataDir,
        FFmpegMediaProbeService ffmpegProbe,
        Func<HttpClient> httpClientFactory,
        ILogger<MediaArtworkAndStreamService> logger)
    {
        _cacheDir = Path.Combine(dataDir, "artwork-cache");
        _customDir = Path.Combine(dataDir, "artwork-custom");
        Directory.CreateDirectory(_cacheDir);
        Directory.CreateDirectory(_customDir);
        _ffmpegProbe = ffmpegProbe;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public bool HasLocalArtwork(MediaSeries series, ArtworkKind kind)
        => FindCustomArtwork(series.SeriesId, kind) is not null || FindLocalSeriesArtwork(series.RootPath, kind) is not null;

    public bool HasCustomArtwork(Guid seriesId, ArtworkKind kind)
        => FindCustomArtwork(seriesId, kind) is not null;

    public void ClearSeriesArtworkCache(Guid seriesId)
    {
        var prefix = seriesId.ToString("N");
        foreach (var file in Directory.EnumerateFiles(_cacheDir, $"{prefix}-*"))
        {
            try { File.Delete(file); } catch { /* ignore */ }
        }
    }

    public void ClearCustomSeriesArtwork(Guid seriesId, ArtworkKind? kind = null)
    {
        var prefix = kind.HasValue
            ? $"{seriesId:N}-{(kind.Value == ArtworkKind.Poster ? "poster" : "backdrop")}.*"
            : $"{seriesId:N}-*";
        foreach (var file in Directory.EnumerateFiles(_customDir, prefix))
        {
            try { File.Delete(file); } catch { /* ignore */ }
        }
    }

    public async Task<ResolvedArtwork> SaveCustomSeriesArtworkAsync(
        Guid seriesId,
        ArtworkKind kind,
        byte[] bytes,
        string contentType,
        CancellationToken ct = default)
    {
        if (bytes.Length < 128 || bytes.Length > 12 * 1024 * 1024)
        {
            throw new InvalidOperationException("图片大小需在 128B 至 12MB 之间。");
        }

        var ext = contentType.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/webp" => ".webp",
            "image/jpeg" or "image/jpg" => ".jpg",
            _ => throw new InvalidOperationException($"不支持的图片格式: {contentType}（仅支持 JPG/PNG/WebP）。")
        };

        ClearCustomSeriesArtwork(seriesId, kind);
        var tag = kind == ArtworkKind.Poster ? "poster" : "backdrop";
        var path = Path.Combine(_customDir, $"{seriesId:N}-{tag}{ext}");
        await File.WriteAllBytesAsync(path, bytes, ct);
        return new ResolvedArtwork(path, GetMimeType(ext), "custom");
    }

    public async Task<ResolvedArtwork?> SaveCustomSeriesArtworkFromUrlAsync(
        Guid seriesId,
        ArtworkKind kind,
        string url,
        CancellationToken ct = default)
    {
        if (!IsHttpUrl(url))
        {
            throw new InvalidOperationException("请输入有效的 HTTP/HTTPS 图片链接。");
        }

        using var http = _httpClientFactory();
        http.Timeout = TimeSpan.FromSeconds(10);
        using var resp = await http.GetAsync(url.Trim(), ct);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"下载图片失败：HTTP {(int)resp.StatusCode}");
        }

        var contentType = resp.Content.Headers.ContentType?.MediaType ?? "image/jpeg";
        if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"目标地址返回的不是图片（{contentType}）。");
        }

        var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
        return await SaveCustomSeriesArtworkAsync(seriesId, kind, bytes, contentType, ct);
    }

    public async Task<ResolvedArtwork?> ResolveSeriesArtworkAsync(
        MediaSeries series,
        ArtworkKind kind,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        // 0. Always honor user-uploaded / custom overridden artwork first
        var custom = FindCustomArtwork(series.SeriesId, kind);
        if (custom is not null)
        {
            return custom;
        }

        // 1. Prefer local sidecar artwork (Kodi / TMM / Jellyfin standard)
        var local = FindLocalSeriesArtwork(series.RootPath, kind);
        if (local is not null)
        {
            return local;
        }

        if (forceRefresh)
        {
            ClearSeriesArtworkCache(series.SeriesId);
        }

        // 2. Check cached downloaded artwork
        var cached = FindCachedArtwork(series.SeriesId, kind);
        if (cached is not null)
        {
            return cached;
        }

        // 3. Respect short negative cache so offline environments stay instant
        var missPath = GetMissMarkerPath(series.SeriesId, kind);
        if (!forceRefresh && File.Exists(missPath))
        {
            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(missPath);
            if (age < TimeSpan.FromMinutes(30))
            {
                return null;
            }
        }

        var lockKey = $"{series.SeriesId:N}:{kind}";
        var gate = _fetchLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            // Double-check cache after acquiring lock
            cached = FindCachedArtwork(series.SeriesId, kind);
            if (cached is not null)
            {
                return cached;
            }

            // 4. Try NFO <thumb> / <fanart> URLs first
            var nfoUrl = TryExtractNfoArtworkUrl(series.RootPath, kind);
            if (!string.IsNullOrWhiteSpace(nfoUrl))
            {
                var saved = await DownloadAndCacheAsync(series.SeriesId, kind, nfoUrl, "nfo-url", ct);
                if (saved is not null)
                {
                    return saved;
                }
            }

            // 5. Try public metadata artwork providers (AniList -> Bangumi -> Jikan MAL)
            var (posterUrl, backdropUrl) = await FetchPublicArtworkUrlsAsync(series, ct);
            if (!string.IsNullOrWhiteSpace(posterUrl))
            {
                await DownloadAndCacheAsync(series.SeriesId, ArtworkKind.Poster, posterUrl, "metadata-api", ct);
            }
            if (!string.IsNullOrWhiteSpace(backdropUrl))
            {
                await DownloadAndCacheAsync(series.SeriesId, ArtworkKind.Backdrop, backdropUrl, "metadata-api", ct);
            }

            cached = FindCachedArtwork(series.SeriesId, kind);
            if (cached is not null)
            {
                return cached;
            }

            // Record negative cache miss
            try { await File.WriteAllTextAsync(missPath, DateTimeOffset.UtcNow.ToString("O"), ct); } catch { /* ignore */ }
            return null;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ResolvedArtwork?> ResolveEpisodeStillAsync(MediaFileItem file, CancellationToken ct = default)
    {
        // 1. Local sidecar episode thumbnail (e.g. "Episode - S01E01-thumb.jpg" or "Episode - S01E01.jpg")
        if (!string.IsNullOrWhiteSpace(file.CanonicalPath))
        {
            var dir = Path.GetDirectoryName(file.CanonicalPath);
            var stem = Path.GetFileNameWithoutExtension(file.CanonicalPath);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) && !string.IsNullOrWhiteSpace(stem))
            {
                foreach (var suffix in new[] { "-thumb", "" })
                {
                    foreach (var ext in ImageExtensions)
                    {
                        var candidate = Path.Combine(dir, stem + suffix + ext);
                        if (File.Exists(candidate))
                        {
                            return new ResolvedArtwork(candidate, GetMimeType(ext), "local-sidecar");
                        }
                    }
                }
            }
        }

        // 2. Cached FFmpeg still
        var cachePath = Path.Combine(_cacheDir, $"still-{file.MediaFileId:N}.jpg");
        if (File.Exists(cachePath))
        {
            return new ResolvedArtwork(cachePath, "image/jpeg", "cache");
        }

        if (!File.Exists(file.CanonicalPath))
        {
            return null;
        }

        var lockKey = $"still:{file.MediaFileId:N}";
        var gate = _fetchLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (File.Exists(cachePath))
            {
                return new ResolvedArtwork(cachePath, "image/jpeg", "cache");
            }

            var durationSec = file.DurationMs / 1000.0;
            // Pick a representative non-black frame around 22% into the episode (capped at 3 min)
            var seekSec = durationSec > 20 ? Math.Min(durationSec * 0.22, 180.0) : Math.Max(1.0, durationSec * 0.25);
            var jpeg = await _ffmpegProbe.ExtractThumbnailJpegAsync(file.CanonicalPath, seekSec, 480, ct);
            if (jpeg is null && seekSec > 2.0)
            {
                jpeg = await _ffmpegProbe.ExtractThumbnailJpegAsync(file.CanonicalPath, 1.0, 480, ct);
            }

            if (jpeg is null || jpeg.Length == 0)
            {
                return null;
            }

            await File.WriteAllBytesAsync(cachePath, jpeg, ct);
            return new ResolvedArtwork(cachePath, "image/jpeg", "ffmpeg-still");
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<PlaybackStreamInfo> ProbePlaybackInfoAsync(MediaFileItem file, CancellationToken ct = default)
    {
        if (!File.Exists(file.CanonicalPath))
        {
            return new PlaybackStreamInfo(
                false, false, false,
                file.DurationMs / 1000.0,
                null, null, null, null, null,
                false, false, "video/mp4");
        }

        var cacheKey = $"{file.CanonicalPath}|{file.LastWriteUtc.Ticks}";
        if (_probeCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var ext = Path.GetExtension(file.CanonicalPath).ToLowerInvariant();
        string? videoCodec = null;
        string? audioCodec = null;
        string? pixFmt = null;
        int? width = null;
        int? height = null;
        bool hasAudio = false;
        double durationSec = file.DurationMs / 1000.0;
        var audioTracks = new List<PlaybackAudioTrack>();
        var subtitleTracks = new List<PlaybackSubtitleTrack>();

        // 1. Detect sidecar subtitles first (zero FFmpeg demux cost!)
        var sidecars = ListSidecarSubtitlePaths(file.CanonicalPath);
        for (var i = 0; i < sidecars.Count; i++)
        {
            var p = sidecars[i];
            var subExt = Path.GetExtension(p).TrimStart('.').ToLowerInvariant();
            var label = BuildSidecarSubtitleLabel(file.CanonicalPath, p, i);
            subtitleTracks.Add(new PlaybackSubtitleTrack(
                TrackId: $"sidecar:{i}",
                Source: "sidecar",
                StreamIndex: null,
                Codec: subExt,
                Language: InferLanguageTag(Path.GetFileNameWithoutExtension(p)),
                Title: label,
                IsDefault: i == 0));
        }

        try
        {
            var psi = new ProcessStartInfo(_ffmpegProbe.FFprobeExecutable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in new[]
                     {
                         "-v", "error",
                         "-show_entries", "stream=index,codec_type,codec_name,pix_fmt,width,height,channels,duration,r_frame_rate,avg_frame_rate:stream_tags=language,title,DURATION,NUMBER_OF_FRAMES:stream_disposition=default,attached_pic:format=duration",
                         "-of", "json",
                         file.CanonicalPath
                     })
            {
                psi.ArgumentList.Add(arg);
            }

            using var proc = Process.Start(psi);
            if (proc is not null)
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                var stdout = await proc.StandardOutput.ReadToEndAsync(cts.Token);
                await proc.WaitForExitAsync(cts.Token);

                if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(stdout))
                {
                    using var doc = JsonDocument.Parse(stdout);
                    var resolvedDur = FFmpegMediaProbeService.ResolveEffectiveDurationSeconds(doc.RootElement);
                    if (resolvedDur > 0)
                    {
                        durationSec = resolvedDur;
                    }

                    if (doc.RootElement.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
                    {
                        var audioIdx = 0;
                        foreach (var st in streams.EnumerateArray())
                        {
                            var type = st.TryGetProperty("codec_type", out var ctEl) ? ctEl.GetString() : null;
                            var codec = st.TryGetProperty("codec_name", out var cnEl) ? cnEl.GetString() : null;
                            var streamIdx = st.TryGetProperty("index", out var ixEl) && ixEl.TryGetInt32(out var ix) ? ix : 0;
                            string? lang = null;
                            string? title = null;
                            if (st.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
                            {
                                lang = tags.TryGetProperty("language", out var lEl) ? lEl.GetString() : null;
                                title = tags.TryGetProperty("title", out var tEl) ? tEl.GetString() : null;
                            }
                            var isDefault = st.TryGetProperty("disposition", out var disp) &&
                                            disp.ValueKind == JsonValueKind.Object &&
                                            disp.TryGetProperty("default", out var defEl) &&
                                            defEl.TryGetInt32(out var defVal) && defVal == 1;

                            if (type == "video" && videoCodec is null)
                            {
                                videoCodec = codec;
                                pixFmt = st.TryGetProperty("pix_fmt", out var pfEl) ? pfEl.GetString() : null;
                                if (st.TryGetProperty("width", out var wEl) && wEl.TryGetInt32(out var w)) width = w;
                                if (st.TryGetProperty("height", out var hEl) && hEl.TryGetInt32(out var h)) height = h;
                            }
                            else if (type == "audio")
                            {
                                hasAudio = true;
                                audioCodec ??= codec;
                                int? channels = st.TryGetProperty("channels", out var chEl) && chEl.TryGetInt32(out var ch) ? ch : null;
                                audioTracks.Add(new PlaybackAudioTrack(
                                    StreamIndex: streamIdx,
                                    AudioIndex: audioIdx,
                                    Codec: codec,
                                    Language: lang,
                                    Title: title,
                                    Channels: channels,
                                    IsDefault: isDefault || audioIdx == 0));
                                audioIdx++;
                            }
                            else if (type == "subtitle" && (string.IsNullOrWhiteSpace(codec) || TextSubtitleCodecs.Contains(codec)))
                            {
                                subtitleTracks.Add(new PlaybackSubtitleTrack(
                                    TrackId: $"embedded:{streamIdx}",
                                    Source: "embedded",
                                    StreamIndex: streamIdx,
                                    Codec: codec,
                                    Language: lang,
                                    Title: string.IsNullOrWhiteSpace(title) ? $"内嵌字幕 #{streamIdx}" : title,
                                    IsDefault: subtitleTracks.Count == 0 && isDefault));
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "ffprobe playback inspection failed for {Path}", file.CanonicalPath);
        }

        var hasSubtitles = subtitleTracks.Count > 0;
        var videoIsH2648Bit = string.Equals(videoCodec, "h264", StringComparison.OrdinalIgnoreCase) &&
                              (string.IsNullOrWhiteSpace(pixFmt) || pixFmt.Equals("yuv420p", StringComparison.OrdinalIgnoreCase));
        var videoIsHevc = string.Equals(videoCodec, "hevc", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(videoCodec, "h265", StringComparison.OrdinalIgnoreCase);

        var audioBrowserSafe = !hasAudio || audioCodec is "aac" or "mp3" or "opus" or "vorbis" or "flac";
        var audioMp4CopySafe = !hasAudio || audioCodec is "aac" or "mp3" or "opus";
        var containerBrowserSafe = ext is ".mp4" or ".m4v" or ".webm" or ".mov";
        var videoBrowserSafe = videoIsH2648Bit ||
                               (ext == ".webm" && videoCodec is "vp8" or "vp9" or "av1");

        var directPlay = containerBrowserSafe && videoBrowserSafe && audioBrowserSafe;
        var contentType = ext switch
        {
            ".webm" => "video/webm",
            ".mov" => "video/quicktime",
            _ => "video/mp4"
        };

        var hasStyledAss = subtitleTracks.Any(t =>
            string.Equals(t.Codec, "ass", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Codec, "ssa", StringComparison.OrdinalIgnoreCase));

        var availableHw = await ProbeAvailableHardwareEncodersAsync(ct);

        var info = new PlaybackStreamInfo(
            FileExists: true,
            DirectPlay: directPlay,
            CanRemuxVideoCopy: videoIsH2648Bit,
            DurationSeconds: durationSec,
            Width: width,
            Height: height,
            VideoCodec: videoCodec,
            AudioCodec: audioCodec,
            PixelFormat: pixFmt,
            HasAudio: hasAudio,
            HasSubtitles: hasSubtitles,
            ContentType: contentType,
            AudioTracks: audioTracks,
            SubtitleTracks: subtitleTracks,
            CanRemuxHevcCopy: videoIsHevc,
            CanCopyAudio: audioMp4CopySafe,
            TranscodeEncoder: ResolveEffectiveEncoderName(HardwareTranscodeMode.Auto, availableHw, ResolveVaapiDevicePath(null)),
            AvailableHardwareEncoders: availableHw,
            HasStyledAssSubtitles: hasStyledAss);

        _probeCache[cacheKey] = info;
        return info;
    }

    public async Task<IReadOnlyList<string>> ProbeAvailableHardwareEncodersAsync(CancellationToken ct = default)
    {
        if (_availableHwEncoders is not null)
        {
            return _availableHwEncoders;
        }

        await _hwProbeLock.WaitAsync(ct);
        try
        {
            if (_availableHwEncoders is not null)
            {
                return _availableHwEncoders;
            }

            var detected = new List<string>();
            try
            {
                var psi = new ProcessStartInfo(_ffmpegProbe.FFmpegExecutable)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                psi.ArgumentList.Add("-hide_banner");
                psi.ArgumentList.Add("-encoders");

                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(5));
                    var stdout = await proc.StandardOutput.ReadToEndAsync(cts.Token);
                    await proc.WaitForExitAsync(cts.Token);

                    var hasNvidiaDevice = File.Exists("/dev/nvidia0") || File.Exists("/dev/nvidiactl");
                    var hasDriDevice = Directory.Exists("/dev/dri") && Directory.EnumerateFiles("/dev/dri", "renderD*").Any();

                    if (stdout.Contains("h264_nvenc", StringComparison.OrdinalIgnoreCase) && hasNvidiaDevice)
                    {
                        detected.Add("h264_nvenc");
                    }
                    if (stdout.Contains("h264_qsv", StringComparison.OrdinalIgnoreCase) && hasDriDevice)
                    {
                        detected.Add("h264_qsv");
                    }
                    if (stdout.Contains("h264_vaapi", StringComparison.OrdinalIgnoreCase) && hasDriDevice)
                    {
                        detected.Add("h264_vaapi");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Hardware encoder probe failed; defaulting to software libx264.");
            }

            _availableHwEncoders = detected;
            return _availableHwEncoders;
        }
        finally
        {
            _hwProbeLock.Release();
        }
    }

    /// <summary>
    /// Resolves the best VAAPI-capable DRI render node. On dual-GPU hosts where /dev/dri/renderD128 belongs to
    /// NVIDIA and /dev/dri/renderD129 belongs to Intel i915/xe or AMD amdgpu, prefers the non-NVIDIA render node.
    /// </summary>
    public static string ResolveVaapiDevicePath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) &&
            !string.Equals(configuredPath.Trim(), "/dev/dri/renderD128", StringComparison.Ordinal) &&
            File.Exists(configuredPath.Trim()))
        {
            return configuredPath.Trim();
        }

        if (Directory.Exists("/dev/dri"))
        {
            var renderNodes = Directory.EnumerateFiles("/dev/dri", "renderD*")
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToList();

            if (renderNodes.Count > 0)
            {
                foreach (var node in renderNodes)
                {
                    var name = Path.GetFileName(node);
                    var driverLink = $"/sys/class/drm/{name}/device/driver";
                    try
                    {
                        var target = File.ResolveLinkTarget(driverLink, returnFinalTarget: true)?.Name;
                        if (!string.IsNullOrWhiteSpace(target) &&
                            (target.Equals("i915", StringComparison.OrdinalIgnoreCase) ||
                             target.Equals("xe", StringComparison.OrdinalIgnoreCase) ||
                             target.Equals("amdgpu", StringComparison.OrdinalIgnoreCase)))
                        {
                            return node;
                        }
                    }
                    catch
                    {
                        // ignore sysfs errors
                    }
                }

                foreach (var node in renderNodes)
                {
                    var name = Path.GetFileName(node);
                    var driverLink = $"/sys/class/drm/{name}/device/driver";
                    try
                    {
                        var target = File.ResolveLinkTarget(driverLink, returnFinalTarget: true)?.Name;
                        if (string.IsNullOrWhiteSpace(target) ||
                            (!target.Contains("nvidia", StringComparison.OrdinalIgnoreCase) &&
                             !target.Contains("nouveau", StringComparison.OrdinalIgnoreCase)))
                        {
                            return node;
                        }
                    }
                    catch
                    {
                        return node;
                    }
                }

                return renderNodes[0];
            }
        }

        return string.IsNullOrWhiteSpace(configuredPath) ? "/dev/dri/renderD128" : configuredPath.Trim();
    }

    public HardwareTranscodeMode ResolveEffectiveTranscodeMode(
        HardwareTranscodeMode requestedMode,
        IReadOnlyList<string> availableEncoders,
        string vaapiDevicePath = "/dev/dri/renderD128")
    {
        if (requestedMode == HardwareTranscodeMode.Software)
        {
            return HardwareTranscodeMode.Software;
        }

        var effectiveVaapiDevice = ResolveVaapiDevicePath(vaapiDevicePath);

        bool CanUse(HardwareTranscodeMode mode, string encoderName)
        {
            if (_failedHwEncoders.ContainsKey(mode))
            {
                return false;
            }
            if (mode == HardwareTranscodeMode.Vaapi && !File.Exists(effectiveVaapiDevice))
            {
                return false;
            }
            return availableEncoders.Contains(encoderName, StringComparer.OrdinalIgnoreCase);
        }

        if (requestedMode == HardwareTranscodeMode.Nvenc)
            return CanUse(HardwareTranscodeMode.Nvenc, "h264_nvenc") ? HardwareTranscodeMode.Nvenc : HardwareTranscodeMode.Software;
        if (requestedMode == HardwareTranscodeMode.Qsv)
            return CanUse(HardwareTranscodeMode.Qsv, "h264_qsv") ? HardwareTranscodeMode.Qsv : HardwareTranscodeMode.Software;
        if (requestedMode == HardwareTranscodeMode.Vaapi)
            return CanUse(HardwareTranscodeMode.Vaapi, "h264_vaapi") ? HardwareTranscodeMode.Vaapi : HardwareTranscodeMode.Software;

        // Auto priority: NVENC -> VAAPI (works out-of-the-box with Linux Intel/AMD VA drivers) -> QSV -> Software
        if (CanUse(HardwareTranscodeMode.Nvenc, "h264_nvenc")) return HardwareTranscodeMode.Nvenc;
        if (CanUse(HardwareTranscodeMode.Vaapi, "h264_vaapi")) return HardwareTranscodeMode.Vaapi;
        if (CanUse(HardwareTranscodeMode.Qsv, "h264_qsv")) return HardwareTranscodeMode.Qsv;
        return HardwareTranscodeMode.Software;
    }

    public string ResolveEffectiveEncoderName(
        HardwareTranscodeMode requestedMode,
        IReadOnlyList<string> availableEncoders,
        string vaapiDevicePath = "/dev/dri/renderD128") =>
        ResolveEffectiveTranscodeMode(requestedMode, availableEncoders, vaapiDevicePath) switch
        {
            HardwareTranscodeMode.Nvenc => "h264_nvenc",
            HardwareTranscodeMode.Qsv => "h264_qsv",
            HardwareTranscodeMode.Vaapi => "h264_vaapi",
            _ => "libx264"
        };

    public static IReadOnlyList<string> BuildTranscodeArguments(
        string filePath,
        double startSeconds,
        PlaybackStreamInfo info,
        int selectedAudioIdx,
        bool forceVideoTranscode,
        bool allowHevcCopy,
        HardwareTranscodeMode transcodeMode,
        string vaapiDevicePath = "/dev/dri/renderD128")
    {
        var clampedStart = Math.Max(0, startSeconds);
        var useH264Copy = !forceVideoTranscode && info.CanRemuxVideoCopy;
        var useHevcCopy = !forceVideoTranscode && !useH264Copy && allowHevcCopy && info.CanRemuxHevcCopy;
        var useVideoCopy = useH264Copy || useHevcCopy;

        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error"
        };

        if (useVideoCopy)
        {
            args.AddRange(["-fflags", "+genpts"]);
        }
        else if (transcodeMode == HardwareTranscodeMode.Vaapi)
        {
            args.AddRange(["-vaapi_device", string.IsNullOrWhiteSpace(vaapiDevicePath) ? "/dev/dri/renderD128" : vaapiDevicePath]);
        }

        if (clampedStart > 0.05)
        {
            args.Add("-ss");
            args.Add(clampedStart.ToString("0.###", CultureInfo.InvariantCulture));
        }

        args.Add("-i");
        args.Add(filePath);
        args.Add("-map");
        args.Add("0:v:0");

        if (info.HasAudio)
        {
            args.Add("-map");
            args.Add($"0:a:{selectedAudioIdx}?");
        }

        if (useH264Copy)
        {
            args.AddRange(["-c:v", "copy"]);
        }
        else if (useHevcCopy)
        {
            args.AddRange(["-c:v", "copy", "-tag:v", "hvc1"]);
        }
        else
        {
            switch (transcodeMode)
            {
                case HardwareTranscodeMode.Nvenc:
                    args.AddRange([
                        "-c:v", "h264_nvenc",
                        "-preset", "p1",
                        "-tune", "ull",
                        "-rc", "vbr",
                        "-cq", "25",
                        "-g", "30",
                        "-pix_fmt", "yuv420p",
                        "-vf", "scale='min(1280,iw)':-2"
                    ]);
                    break;
                case HardwareTranscodeMode.Qsv:
                    args.AddRange([
                        "-c:v", "h264_qsv",
                        "-preset", "veryfast",
                        "-global_quality", "24",
                        "-g", "30",
                        "-vf", "scale='min(1280,iw)':-2"
                    ]);
                    break;
                case HardwareTranscodeMode.Vaapi:
                    args.AddRange([
                        "-vf", "format=nv12,hwupload,scale_vaapi=w='min(1280,iw)':h=-2",
                        "-c:v", "h264_vaapi",
                        "-qp", "24",
                        "-g", "30"
                    ]);
                    break;
                default:
                    args.AddRange([
                        "-c:v", "libx264",
                        "-preset", "ultrafast",
                        "-tune", "zerolatency",
                        "-crf", "24",
                        "-g", "30",
                        "-keyint_min", "15",
                        "-sc_threshold", "0",
                        "-pix_fmt", "yuv420p",
                        "-vf", "scale='min(1280,iw)':-2"
                    ]);
                    break;
            }
        }

        if (info.HasAudio)
        {
            var selectedTrackCodec = info.AudioTracks?
                .FirstOrDefault(t => t.AudioIndex == selectedAudioIdx)?.Codec
                ?? info.AudioCodec;
            var canCopySelectedAudio = !forceVideoTranscode &&
                                       selectedTrackCodec is "aac" or "mp3" or "opus";
            if (canCopySelectedAudio)
            {
                args.AddRange(["-c:a", "copy"]);
            }
            else
            {
                args.AddRange(["-c:a", "aac", "-b:a", "160k", "-ac", "2"]);
            }
        }
        else
        {
            args.Add("-an");
        }

        if (clampedStart > 0.05)
        {
            args.AddRange(["-avoid_negative_ts", "make_zero"]);
        }

        args.AddRange([
            "-sn",
            "-dn",
            "-movflags", "frag_keyframe+empty_moov+default_base_moof",
            "-frag_duration", "500000",
            "-f", "mp4",
            "pipe:1"
        ]);

        return args;
    }

    public async Task StreamTranscodedMp4Async(
        MediaFileItem file,
        double startSeconds,
        PlaybackStreamInfo info,
        HttpResponse response,
        CancellationToken ct,
        int? audioOrderIndex = null,
        bool forceVideoTranscode = false,
        bool allowHevcCopy = false,
        HardwareTranscodeMode requestedTranscodeMode = HardwareTranscodeMode.Auto,
        string vaapiDevicePath = "/dev/dri/renderD128")
    {
        var selectedAudioIdx = Math.Max(0, audioOrderIndex ?? 0);
        var effectiveVaapiDevice = ResolveVaapiDevicePath(vaapiDevicePath);
        var availableHw = await ProbeAvailableHardwareEncodersAsync(ct);
        var effectiveMode = ResolveEffectiveTranscodeMode(requestedTranscodeMode, availableHw, effectiveVaapiDevice);

        var streamed = await TryStreamWithModeAsync(
            file, startSeconds, info, selectedAudioIdx, forceVideoTranscode, allowHevcCopy, effectiveMode, effectiveVaapiDevice, response, ct);

        if (!streamed && effectiveMode != HardwareTranscodeMode.Software && !ct.IsCancellationRequested)
        {
            _failedHwEncoders[effectiveMode] = true;
            _logger.LogWarning(
                "Hardware transcode ({Mode}) failed to produce initial MP4 bytes for {File}; transparently falling back to software libx264.",
                effectiveMode, file.Title);

            await TryStreamWithModeAsync(
                file, startSeconds, info, selectedAudioIdx, forceVideoTranscode, allowHevcCopy, HardwareTranscodeMode.Software, vaapiDevicePath, response, ct);
        }
    }

    private async Task<bool> TryStreamWithModeAsync(
        MediaFileItem file,
        double startSeconds,
        PlaybackStreamInfo info,
        int selectedAudioIdx,
        bool forceVideoTranscode,
        bool allowHevcCopy,
        HardwareTranscodeMode mode,
        string vaapiDevicePath,
        HttpResponse response,
        CancellationToken ct)
    {
        var args = BuildTranscodeArguments(
            file.CanonicalPath,
            startSeconds,
            info,
            selectedAudioIdx,
            forceVideoTranscode,
            allowHevcCopy,
            mode,
            vaapiDevicePath);

        var psi = new ProcessStartInfo(_ffmpegProbe.FFmpegExecutable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start ffmpeg for media streaming.");
        var stderrTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);

        var firstBuffer = new byte[64 * 1024];
        try
        {
            var firstRead = await proc.StandardOutput.BaseStream.ReadAsync(firstBuffer.AsMemory(), ct);
            if (firstRead <= 0)
            {
                await proc.WaitForExitAsync(CancellationToken.None);
                var err = await stderrTask;
                if (!string.IsNullOrWhiteSpace(err))
                {
                    _logger.LogDebug("ffmpeg stream mode {Mode} exited with no output: {Err}", mode, err.Trim());
                }
                return false;
            }

            response.ContentType = "video/mp4";
            response.Headers.CacheControl = "no-store";
            await response.Body.WriteAsync(firstBuffer.AsMemory(0, firstRead), ct);
            await proc.StandardOutput.BaseStream.CopyToAsync(response.Body, 64 * 1024, ct);
            await response.Body.FlushAsync(ct);
            return true;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
        catch (IOException)
        {
            return true;
        }
        finally
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // ignore
            }
            _ = stderrTask;
        }
    }

    public async Task<string?> BuildWebVttAsync(MediaFileItem file, CancellationToken ct = default, string? trackId = null)
    {
        IReadOnlyList<SubtitleCueInfo> cues;

        if (!string.IsNullOrWhiteSpace(trackId) && trackId.StartsWith("sidecar:", StringComparison.OrdinalIgnoreCase))
        {
            var sidecars = ListSidecarSubtitlePaths(file.CanonicalPath);
            if (!int.TryParse(trackId["sidecar:".Length..], out var idx) || idx < 0 || idx >= sidecars.Count)
            {
                return null;
            }

            var text = await File.ReadAllTextAsync(sidecars[idx], ct);
            cues = FFmpegMediaProbeService.ParseSubtitleText(text, Path.GetExtension(sidecars[idx]));
        }
        else if (!string.IsNullOrWhiteSpace(trackId) && trackId.StartsWith("embedded:", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(trackId["embedded:".Length..], out var streamIdx) || !File.Exists(file.CanonicalPath))
            {
                return null;
            }

            var vtt = await ExtractEmbeddedWebVttAsync(file.CanonicalPath, streamIdx, ct);
            if (string.IsNullOrWhiteSpace(vtt))
            {
                return null;
            }

            cues = FFmpegMediaProbeService.ParseSubtitleText(vtt, ".vtt");
        }
        else
        {
            cues = await _ffmpegProbe.ExtractSubtitleCuesAsync(file.CanonicalPath, ct);
        }

        if (cues.Count == 0)
        {
            return null;
        }

        var sb = new StringBuilder();
        sb.AppendLine("WEBVTT");
        sb.AppendLine();

        foreach (var cue in cues)
        {
            sb.Append(FormatVttTimestamp(cue.StartSeconds));
            sb.Append(" --> ");
            sb.AppendLine(FormatVttTimestamp(cue.EndSeconds));
            sb.AppendLine(cue.CleanText);
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private async Task<string?> ExtractEmbeddedWebVttAsync(string filePath, int streamIndex, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(_ffmpegProbe.FFmpegExecutable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in new[]
                     {
                         "-hide_banner", "-loglevel", "error",
                         "-i", filePath,
                         "-map", $"0:{streamIndex}",
                         "-c:s", "webvtt",
                         "-f", "webvtt",
                         "-"
                     })
            {
                psi.ArgumentList.Add(arg);
            }

            using var proc = Process.Start(psi);
            if (proc is null) return null;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            var stdout = await proc.StandardOutput.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            return proc.ExitCode == 0 ? stdout : null;
        }
        catch
        {
            return null;
        }
    }

    private static List<string> ListSidecarSubtitlePaths(string mediaFilePath)
    {
        var dir = Path.GetDirectoryName(mediaFilePath);
        var stem = Path.GetFileNameWithoutExtension(mediaFilePath);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || string.IsNullOrWhiteSpace(stem))
        {
            return [];
        }

        return Directory.EnumerateFiles(dir)
            .Where(p =>
            {
                var fn = Path.GetFileName(p);
                var subExt = Path.GetExtension(p).ToLowerInvariant();
                return fn.StartsWith(stem, StringComparison.OrdinalIgnoreCase) &&
                       subExt is ".ass" or ".ssa" or ".srt" or ".vtt";
            })
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string BuildSidecarSubtitleLabel(string mediaPath, string subtitlePath, int index)
    {
        var mediaStem = Path.GetFileNameWithoutExtension(mediaPath);
        var subStem = Path.GetFileNameWithoutExtension(subtitlePath);
        var ext = Path.GetExtension(subtitlePath).TrimStart('.').ToUpperInvariant();
        var suffix = subStem.Length > mediaStem.Length
            ? subStem[mediaStem.Length..].TrimStart('.', '_', '-', ' ')
            : "";
        return string.IsNullOrWhiteSpace(suffix) ? $"外挂字幕 #{index + 1} ({ext})" : $"{suffix} ({ext})";
    }

    private static string? InferLanguageTag(string stem)
    {
        var lower = stem.ToLowerInvariant();
        if (lower.Contains(".chs") || lower.Contains(".zh-cn") || lower.Contains(".sc") || lower.Contains("简")) return "zh-CN";
        if (lower.Contains(".cht") || lower.Contains(".zh-tw") || lower.Contains(".tc") || lower.Contains("繁")) return "zh-TW";
        if (lower.Contains(".jpn") || lower.Contains(".ja")) return "ja";
        if (lower.Contains(".eng") || lower.Contains(".en")) return "en";
        return null;
    }

    private ResolvedArtwork? FindCustomArtwork(Guid seriesId, ArtworkKind kind)
    {
        var tag = kind == ArtworkKind.Poster ? "poster" : "backdrop";
        foreach (var ext in ImageExtensions)
        {
            var p = Path.Combine(_customDir, $"{seriesId:N}-{tag}{ext}");
            if (File.Exists(p))
            {
                return new ResolvedArtwork(p, GetMimeType(ext), "custom");
            }
        }
        return null;
    }

    private static string FormatVttTimestamp(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds:000}";
    }

    private static ResolvedArtwork? FindLocalSeriesArtwork(string? rootPath, ArtworkKind kind)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
        {
            return null;
        }

        var baseNames = kind == ArtworkKind.Poster ? PosterBaseNames : BackdropBaseNames;
        var filesInRoot = Directory.EnumerateFiles(rootPath)
            .Select(p => (Path: p, Name: Path.GetFileNameWithoutExtension(p), Ext: Path.GetExtension(p).ToLowerInvariant()))
            .Where(x => ImageExtensions.Contains(x.Ext))
            .ToList();

        foreach (var candidate in baseNames)
        {
            var match = filesInRoot.FirstOrDefault(f => f.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase));
            if (match.Path is not null)
            {
                return new ResolvedArtwork(match.Path, GetMimeType(match.Ext), "local-file");
            }
        }

        return null;
    }

    private ResolvedArtwork? FindCachedArtwork(Guid seriesId, ArtworkKind kind)
    {
        var tag = kind == ArtworkKind.Poster ? "poster" : "backdrop";
        foreach (var ext in ImageExtensions)
        {
            var p = Path.Combine(_cacheDir, $"{seriesId:N}-{tag}{ext}");
            if (File.Exists(p))
            {
                return new ResolvedArtwork(p, GetMimeType(ext), "cache");
            }
        }
        return null;
    }

    private string GetMissMarkerPath(Guid seriesId, ArtworkKind kind)
    {
        var tag = kind == ArtworkKind.Poster ? "poster" : "backdrop";
        return Path.Combine(_cacheDir, $"{seriesId:N}-{tag}.miss");
    }

    private static string? TryExtractNfoArtworkUrl(string? rootPath, ArtworkKind kind)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
        {
            return null;
        }

        var nfoPath = Path.Combine(rootPath, "tvshow.nfo");
        if (!File.Exists(nfoPath))
        {
            nfoPath = Path.Combine(rootPath, "movie.nfo");
            if (!File.Exists(nfoPath))
            {
                return null;
            }
        }

        try
        {
            var xml = File.ReadAllText(nfoPath).TrimStart('\uFEFF', '\u200B', ' ', '\t', '\r', '\n');
            var doc = XDocument.Parse(xml);
            var root = doc.Root;
            if (root is null) return null;

            if (kind == ArtworkKind.Poster)
            {
                var posterThumb = root.Elements("thumb")
                    .FirstOrDefault(e =>
                        string.Equals(e.Attribute("aspect")?.Value, "poster", StringComparison.OrdinalIgnoreCase) &&
                        IsHttpUrl(e.Value))
                    ?? root.Elements("thumb").FirstOrDefault(e => IsHttpUrl(e.Value));
                return posterThumb?.Value.Trim();
            }
            else
            {
                var fanartThumb = root.Element("fanart")?.Elements("thumb").FirstOrDefault(e => IsHttpUrl(e.Value))
                    ?? root.Elements("thumb").FirstOrDefault(e =>
                        string.Equals(e.Attribute("aspect")?.Value, "fanart", StringComparison.OrdinalIgnoreCase) &&
                        IsHttpUrl(e.Value));
                return fanartThumb?.Value.Trim();
            }
        }
        catch
        {
            return null;
        }
    }

    private async Task<(string? PosterUrl, string? BackdropUrl)> FetchPublicArtworkUrlsAsync(
        MediaSeries series,
        CancellationToken ct)
    {
        string? poster = null;
        string? backdrop = null;

        using var http = _httpClientFactory();
        http.Timeout = TimeSpan.FromSeconds(4.5);
        if (!http.DefaultRequestHeaders.UserAgent.Any())
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("TimeNotch/1.0 (https://github.com/InoriHimea/timenotch)");
        }

        // 0. Optional TMDB API (high-res multi-language poster & backdrop for TV/Movies/Anime when TIMENOTCH_TMDB_API_KEY is set)
        var tmdbKey = Environment.GetEnvironmentVariable("TIMENOTCH_TMDB_API_KEY")?.Trim();
        if (!string.IsNullOrWhiteSpace(tmdbKey))
        {
            var (tmdbPoster, tmdbBackdrop) = await TryFetchTmdbArtworkAsync(http, tmdbKey, series, ct);
            poster ??= tmdbPoster;
            backdrop ??= tmdbBackdrop;
        }

        // 1. AniList GraphQL (free, fast, returns high-res poster + banner!)
        if ((string.IsNullOrWhiteSpace(poster) || string.IsNullOrWhiteSpace(backdrop)) &&
            (series.IsAnime ||
             !string.IsNullOrWhiteSpace(series.ProviderIds.AniListId) ||
             !string.IsNullOrWhiteSpace(series.ProviderIds.MalId)))
        {
            try
            {
                object? variables = null;
                string? query = null;

                if (int.TryParse(series.ProviderIds.AniListId, out var alId))
                {
                    query = "query ($id: Int) { Media(id: $id, type: ANIME) { coverImage { extraLarge large } bannerImage } }";
                    variables = new { id = alId };
                }
                else if (int.TryParse(series.ProviderIds.MalId, out var malId))
                {
                    query = "query ($idMal: Int) { Media(idMal: $idMal, type: ANIME) { coverImage { extraLarge large } bannerImage } }";
                    variables = new { idMal = malId };
                }
                else
                {
                    var searchName = series.EnglishTitle ?? series.OriginalTitle ?? series.Title;
                    if (!string.IsNullOrWhiteSpace(searchName))
                    {
                        query = "query ($search: String) { Media(search: $search, type: ANIME) { coverImage { extraLarge large } bannerImage } }";
                        variables = new { search = searchName };
                    }
                }

                if (query is not null && variables is not null)
                {
                    using var resp = await http.PostAsJsonAsync("https://graphql.anilist.co", new { query, variables }, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                        if (doc.RootElement.TryGetProperty("data", out var dataEl) &&
                            dataEl.TryGetProperty("Media", out var mediaEl) &&
                            mediaEl.ValueKind == JsonValueKind.Object)
                        {
                            if (mediaEl.TryGetProperty("coverImage", out var ci) && ci.ValueKind == JsonValueKind.Object)
                            {
                                poster = (ci.TryGetProperty("extraLarge", out var xl) ? xl.GetString() : null)
                                         ?? (ci.TryGetProperty("large", out var lg) ? lg.GetString() : null);
                            }
                            if (mediaEl.TryGetProperty("bannerImage", out var bi) && bi.ValueKind == JsonValueKind.String)
                            {
                                backdrop = bi.GetString();
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "AniList artwork lookup skipped for {Title}", series.Title);
            }
        }

        // 2. Bangumi fallback if poster still missing and BangumiId exists
        if (string.IsNullOrWhiteSpace(poster) && int.TryParse(series.ProviderIds.BangumiId, out var bgmId))
        {
            try
            {
                using var resp = await http.GetAsync($"https://api.bgm.tv/v0/subjects/{bgmId}", ct);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.TryGetProperty("images", out var imgs) && imgs.ValueKind == JsonValueKind.Object)
                    {
                        poster = (imgs.TryGetProperty("large", out var lg) ? lg.GetString() : null)
                                 ?? (imgs.TryGetProperty("common", out var cm) ? cm.GetString() : null);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Bangumi artwork lookup skipped for {Title}", series.Title);
            }
        }

        // 3. Jikan MAL fallback if poster still missing and MalId exists
        if (string.IsNullOrWhiteSpace(poster) && int.TryParse(series.ProviderIds.MalId, out var jikanMalId))
        {
            try
            {
                using var resp = await http.GetAsync($"https://api.jikan.moe/v4/anime/{jikanMalId}", ct);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.TryGetProperty("data", out var dataEl) &&
                        dataEl.TryGetProperty("images", out var imgs) &&
                        imgs.TryGetProperty("jpg", out var jpg))
                    {
                        poster = (jpg.TryGetProperty("large_image_url", out var lg) ? lg.GetString() : null)
                                 ?? (jpg.TryGetProperty("image_url", out var im) ? im.GetString() : null);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Jikan artwork lookup skipped for {Title}", series.Title);
            }
        }

        // 4. TVMaze free no-key fallback (great for non-anime TV series when TMDB key is not configured)
        if (string.IsNullOrWhiteSpace(poster))
        {
            try
            {
                string? tvMazeUrl = null;
                if (!string.IsNullOrWhiteSpace(series.ProviderIds.ImdbId))
                {
                    tvMazeUrl = $"https://api.tvmaze.com/lookup/shows?imdb={Uri.EscapeDataString(series.ProviderIds.ImdbId)}";
                }
                else if (!string.IsNullOrWhiteSpace(series.ProviderIds.TvdbId))
                {
                    tvMazeUrl = $"https://api.tvmaze.com/lookup/shows?thetvdb={Uri.EscapeDataString(series.ProviderIds.TvdbId)}";
                }
                else
                {
                    var q = series.EnglishTitle ?? series.OriginalTitle ?? series.Title;
                    if (!string.IsNullOrWhiteSpace(q))
                    {
                        tvMazeUrl = $"https://api.tvmaze.com/singlesearch/shows?q={Uri.EscapeDataString(q)}";
                    }
                }

                if (tvMazeUrl is not null)
                {
                    using var resp = await http.GetAsync(tvMazeUrl, ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                        if (doc.RootElement.TryGetProperty("image", out var imgEl) && imgEl.ValueKind == JsonValueKind.Object)
                        {
                            poster = (imgEl.TryGetProperty("original", out var orig) ? orig.GetString() : null)
                                     ?? (imgEl.TryGetProperty("medium", out var med) ? med.GetString() : null);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "TVMaze artwork lookup skipped for {Title}", series.Title);
            }
        }

        return (poster, backdrop);
    }

    private async Task<(string? PosterUrl, string? BackdropUrl)> TryFetchTmdbArtworkAsync(
        HttpClient http,
        string apiKeyOrBearer,
        MediaSeries series,
        CancellationToken ct)
    {
        try
        {
            var isBearer = apiKeyOrBearer.Length > 45 && apiKeyOrBearer.Contains('.');
            async Task<JsonDocument?> SendTmdbAsync(string pathAndQuery)
            {
                var sep = pathAndQuery.Contains('?') ? '&' : '?';
                var url = isBearer
                    ? $"https://api.themoviedb.org/3{pathAndQuery}"
                    : $"https://api.themoviedb.org/3{pathAndQuery}{sep}api_key={Uri.EscapeDataString(apiKeyOrBearer)}";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (isBearer)
                {
                    req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKeyOrBearer);
                }

                using var resp = await http.SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode) return null;
                return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            }

            JsonElement? hit = null;
            JsonDocument? activeDoc = null;

            if (int.TryParse(series.ProviderIds.TmdbId, out var tmdbId))
            {
                activeDoc = await SendTmdbAsync($"/tv/{tmdbId}?language=zh-CN")
                            ?? await SendTmdbAsync($"/movie/{tmdbId}?language=zh-CN");
                if (activeDoc is not null) hit = activeDoc.RootElement;
            }
            else
            {
                var q = Uri.EscapeDataString(series.Title);
                var yearParam = series.Year.HasValue ? $"&first_air_date_year={series.Year.Value}" : "";
                activeDoc = await SendTmdbAsync($"/search/tv?query={q}{yearParam}&language=zh-CN");
                if (activeDoc is not null &&
                    activeDoc.RootElement.TryGetProperty("results", out var results) &&
                    results.ValueKind == JsonValueKind.Array &&
                    results.GetArrayLength() > 0)
                {
                    hit = results[0];
                }
            }

            if (hit.HasValue)
            {
                var pPath = hit.Value.TryGetProperty("poster_path", out var pp) ? pp.GetString() : null;
                var bPath = hit.Value.TryGetProperty("backdrop_path", out var bp) ? bp.GetString() : null;
                var posterUrl = !string.IsNullOrWhiteSpace(pPath) ? $"https://image.tmdb.org/t/p/w500{pPath}" : null;
                var backdropUrl = !string.IsNullOrWhiteSpace(bPath) ? $"https://image.tmdb.org/t/p/w1280{bPath}" : null;
                activeDoc?.Dispose();
                return (posterUrl, backdropUrl);
            }

            activeDoc?.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "TMDB artwork lookup skipped for {Title}", series.Title);
        }

        return (null, null);
    }

    private async Task<ResolvedArtwork?> DownloadAndCacheAsync(
        Guid seriesId,
        ArtworkKind kind,
        string url,
        string source,
        CancellationToken ct)
    {
        if (!IsHttpUrl(url))
        {
            return null;
        }

        try
        {
            using var http = _httpClientFactory();
            http.Timeout = TimeSpan.FromSeconds(6);
            using var resp = await http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            var contentType = resp.Content.Headers.ContentType?.MediaType ?? "image/jpeg";
            if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length < 256 || bytes.Length > 10 * 1024 * 1024)
            {
                return null;
            }

            var ext = contentType.ToLowerInvariant() switch
            {
                "image/png" => ".png",
                "image/webp" => ".webp",
                _ => ".jpg"
            };

            var tag = kind == ArtworkKind.Poster ? "poster" : "backdrop";
            var path = Path.Combine(_cacheDir, $"{seriesId:N}-{tag}{ext}");
            await File.WriteAllBytesAsync(path, bytes, ct);

            var miss = GetMissMarkerPath(seriesId, kind);
            if (File.Exists(miss))
            {
                try { File.Delete(miss); } catch { /* ignore */ }
            }

            return new ResolvedArtwork(path, GetMimeType(ext), source);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to download artwork from {Url}", url);
            return null;
        }
    }

    private static bool IsHttpUrl(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) &&
        Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static string GetMimeType(string ext) => ext.ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".webp" => "image/webp",
        _ => "image/jpeg"
    };
}
