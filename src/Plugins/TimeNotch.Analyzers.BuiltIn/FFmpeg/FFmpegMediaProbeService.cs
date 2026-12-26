// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: 2025-2026 rlauuzo, AbandonedCart, Kilian von Pflugk (intro-skipper GPL-3.0, combined under GPLv3 Sec. 13)
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TimeNotch.Analyzers.BuiltIn.FFmpeg;

public sealed record EmbeddedChapterInfo(
    int Index,
    double StartSeconds,
    double EndSeconds,
    string Title);

public sealed record MediaProbeResult(
    long DurationMs,
    IReadOnlyList<EmbeddedChapterInfo> Chapters);

public sealed record BlackIntervalInfo(
    double StartSeconds,
    double EndSeconds,
    double DurationSeconds);

public sealed record SilenceIntervalInfo(
    double StartSeconds,
    double EndSeconds,
    double DurationSeconds);

public sealed record SubtitleCueInfo(
    double StartSeconds,
    double EndSeconds,
    string CleanText);

public sealed record KeyframeVisualPage(
    double TimeSeconds,
    int BlackPercentage,
    int LumaMin,
    int LumaLow,
    int LumaHigh,
    int LumaMax,
    double Saturation,
    double FrameDifference)
{
    public bool IsLettered => (LumaMax - LumaLow) >= 60;
    public bool IsSolidWhite => LumaMin >= 235 && LumaLow >= 235 && LumaHigh >= 235 && LumaMax >= 235;
    public bool IsCardLike =>
        !IsSolidWhite &&
        (LumaHigh - LumaLow) <= 8 &&
        Math.Max(LumaMax - LumaHigh, LumaLow - LumaMin) >= 60 &&
        Saturation < 96.0;
    public bool IsRollPage => BlackPercentage >= 70 && LumaLow <= 18 && Saturation < 0.25 && IsLettered;
}

public sealed partial class FFmpegMediaProbeService
{
    /// <summary>
    /// Duration in seconds of one Chromaprint fingerprint point (hop duration).
    /// Chromaprint uses integer division <c>4096 / 3 = 1365</c> samples at 11025 Hz (≈ 0.12381s).
    /// Ported from upstream intro-skipper commits 1380a65 / f011738.
    /// </summary>
    public const double ChromaprintSampleDuration = 1365.0 / 11025.0;
    private bool? _cudaSupported;
    private bool? _vaapiSupported;

    public string FFmpegExecutable { get; set; } = Environment.GetEnvironmentVariable("TIMENOTCH_FFMPEG_PATH") ?? "ffmpeg";
    public string FFprobeExecutable { get; set; } = Environment.GetEnvironmentVariable("TIMENOTCH_FFPROBE_PATH") ?? "ffprobe";

    public async Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        try
        {
            var (exitCode, stdout, _) = await RunTextProcessAsync(FFmpegExecutable, ["-version"], TimeSpan.FromSeconds(5), ct);
            return exitCode == 0 && stdout.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public async Task<MediaProbeResult?> ProbeDurationAndChaptersAsync(string filePath, CancellationToken ct = default)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var (code, stdout, _) = await RunTextProcessAsync(
                FFprobeExecutable,
                ["-v", "error", "-show_format", "-show_streams", "-show_chapters", "-of", "json", filePath],
                TimeSpan.FromSeconds(15),
                ct);

            if (code != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                return null;
            }

            using var doc = JsonDocument.Parse(stdout);
            var effectiveDurSec = ResolveEffectiveDurationSeconds(doc.RootElement);
            var durationMs = effectiveDurSec > 0 ? (long)Math.Round(effectiveDurSec * 1000.0) : 0L;

            var chapters = new List<EmbeddedChapterInfo>();
            if (doc.RootElement.TryGetProperty("chapters", out var chArr) && chArr.ValueKind == JsonValueKind.Array)
            {
                var idx = 0;
                foreach (var ch in chArr.EnumerateArray())
                {
                    var start = ch.TryGetProperty("start_time", out var st) &&
                                double.TryParse(st.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var sVal)
                        ? sVal
                        : -1;
                    var end = ch.TryGetProperty("end_time", out var et) &&
                              double.TryParse(et.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var eVal)
                        ? eVal
                        : effectiveDurSec;

                    if (effectiveDurSec > 0)
                    {
                        if (start >= effectiveDurSec - 0.5)
                        {
                            continue;
                        }

                        if (end > effectiveDurSec)
                        {
                            end = effectiveDurSec;
                        }
                    }

                    if (start < 0 || end <= start)
                    {
                        continue;
                    }

                    string title = $"Chapter {idx + 1}";
                    if (ch.TryGetProperty("tags", out var tags) &&
                        tags.TryGetProperty("title", out var titleEl) &&
                        !string.IsNullOrWhiteSpace(titleEl.GetString()))
                    {
                        title = titleEl.GetString()!.Trim();
                    }

                    chapters.Add(new EmbeddedChapterInfo(idx++, start, end, title));
                }
            }

            return new MediaProbeResult(durationMs, chapters);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Resolves the true playable duration from ffprobe JSON. Guards against malformed MKV/Matroska muxes
    /// where a corrupt subtitle timestamp or duplicate track inflates container <c>format.duration</c> far beyond
    /// the primary video/audio stream's actual duration (e.g. 83m container header on a 23m40s anime episode).
    /// </summary>
    public static double ResolveEffectiveDurationSeconds(JsonElement root)
    {
        double formatDurSec = 0;
        if (root.TryGetProperty("format", out var fmt) &&
            fmt.TryGetProperty("duration", out var durProp) &&
            double.TryParse(durProp.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedFmt) &&
            parsedFmt > 0)
        {
            formatDurSec = parsedFmt;
        }

        double primaryVideoSec = 0;
        bool primaryVideoIsDefault = false;
        double primaryAudioSec = 0;
        bool primaryAudioIsDefault = false;

        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var st in streams.EnumerateArray())
            {
                var codecType = st.TryGetProperty("codec_type", out var ctEl) ? ctEl.GetString() : null;
                if (codecType is not ("video" or "audio"))
                {
                    continue;
                }

                var isAttachedPic = false;
                var isDefault = false;
                if (st.TryGetProperty("disposition", out var disp) && disp.ValueKind == JsonValueKind.Object)
                {
                    isAttachedPic = disp.TryGetProperty("attached_pic", out var apEl) &&
                                    apEl.TryGetInt32(out var apVal) && apVal == 1;
                    isDefault = disp.TryGetProperty("default", out var defEl) &&
                                defEl.TryGetInt32(out var defVal) && defVal == 1;
                }

                if (codecType == "video" && isAttachedPic)
                {
                    continue;
                }

                var streamSec = TryExtractIntrinsicStreamDurationSeconds(st, formatDurSec);
                if (streamSec <= 0)
                {
                    continue;
                }

                if (codecType == "video")
                {
                    if (primaryVideoSec <= 0 || (isDefault && !primaryVideoIsDefault))
                    {
                        primaryVideoSec = streamSec;
                        primaryVideoIsDefault = isDefault;
                    }
                }
                else if (codecType == "audio")
                {
                    if (primaryAudioSec <= 0 || (isDefault && !primaryAudioIsDefault))
                    {
                        primaryAudioSec = streamSec;
                        primaryAudioIsDefault = isDefault;
                    }
                }
            }
        }

        double streamRefSec = 0;
        if (primaryVideoSec > 30 && primaryAudioSec > 30)
        {
            var maxStream = Math.Max(primaryVideoSec, primaryAudioSec);
            if (Math.Abs(primaryVideoSec - primaryAudioSec) <= Math.Max(15.0, maxStream * 0.10))
            {
                streamRefSec = maxStream;
            }
            else
            {
                streamRefSec = primaryVideoSec;
            }
        }
        else if (primaryVideoSec > 30)
        {
            streamRefSec = primaryVideoSec;
        }
        else if (primaryAudioSec > 30)
        {
            streamRefSec = primaryAudioSec;
        }

        if (streamRefSec > 30 && (formatDurSec <= 0 || formatDurSec > streamRefSec * 1.25 + 60.0))
        {
            return streamRefSec;
        }

        return formatDurSec;
    }

    private static double TryExtractIntrinsicStreamDurationSeconds(JsonElement stream, double formatDurSec)
    {
        // 1. Prefer explicit Matroska/mkvmerge per-stream DURATION tag (immune to broken subtitle EOF skew)
        if (stream.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in tags.EnumerateObject())
            {
                if (prop.Name.Equals("DURATION", StringComparison.OrdinalIgnoreCase) ||
                    prop.Name.StartsWith("DURATION-", StringComparison.OrdinalIgnoreCase))
                {
                    var tagSec = TryParseFfprobeDurationTag(prop.Value.GetString());
                    if (tagSec > 0)
                    {
                        return tagSec;
                    }
                }
            }

            // 2. Fallback: exact video duration derived from NUMBER_OF_FRAMES / frame rate
            if (tags.TryGetProperty("NUMBER_OF_FRAMES", out var framesEl) &&
                long.TryParse(framesEl.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var frames) &&
                frames > 0)
            {
                var fps = TryParseRationalFps(stream, "avg_frame_rate") ?? TryParseRationalFps(stream, "r_frame_rate");
                if (fps is > 1.0 and < 240.0)
                {
                    return frames / fps.Value;
                }
            }
        }

        // 3. Fallback: stream.duration (e.g. MP4/MOV tkhd/mdhd track duration) when meaningfully distinct from inflated format duration
        if (stream.TryGetProperty("duration", out var durEl) &&
            double.TryParse(durEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var stDur) &&
            stDur > 0 &&
            (formatDurSec <= 0 || Math.Abs(stDur - formatDurSec) > 1.0))
        {
            return stDur;
        }

        return 0;
    }

    private static double TryParseFfprobeDurationTag(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 0;
        }

        var trimmed = raw.Trim();
        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var plainSec) && plainSec > 0)
        {
            return plainSec;
        }

        // Format: HH:MM:SS.fffffffff (mkvmerge writes 9 fractional digits; TimeSpan supports up to 7)
        var parts = trimmed.Split(':');
        if (parts.Length == 3 &&
            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hh) &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mm) &&
            double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var ss) &&
            hh >= 0 && mm >= 0 && ss >= 0)
        {
            return hh * 3600.0 + mm * 60.0 + ss;
        }

        return 0;
    }

    private static double? TryParseRationalFps(JsonElement stream, string propertyName)
    {
        if (!stream.TryGetProperty(propertyName, out var prop))
        {
            return null;
        }

        var raw = prop.GetString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var slash = raw.IndexOf('/');
        if (slash > 0 &&
            double.TryParse(raw[..slash], NumberStyles.Float, CultureInfo.InvariantCulture, out var num) &&
            double.TryParse(raw[(slash + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var den) &&
            num > 0 && den > 0)
        {
            return num / den;
        }

        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var direct) && direct > 0)
        {
            return direct;
        }

        return null;
    }

    public async Task<uint[]> ExtractChromaprintAsync(
        string filePath,
        double startSeconds,
        double durationSeconds,
        CancellationToken ct = default)
    {
        if (!File.Exists(filePath) || durationSeconds <= 1.0)
        {
            return [];
        }

        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "warning",
            "-ss", startSeconds.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", filePath,
            "-t", durationSeconds.ToString("0.###", CultureInfo.InvariantCulture),
            "-ac", "2",
            "-f", "chromaprint",
            "-fp_format", "raw",
            "-"
        };

        var (exitCode, rawStdout, _) = await RunBinaryStdoutProcessAsync(
            FFmpegExecutable,
            args,
            TimeSpan.FromSeconds(180),
            ct);

        if (exitCode != 0 || rawStdout.Length < 4 || rawStdout.Length % 4 != 0)
        {
            return [];
        }

        var count = rawStdout.Length / 4;
        var points = new uint[count];
        for (var i = 0; i < count; i++)
        {
            points[i] = BinaryPrimitives.ReadUInt32LittleEndian(rawStdout.AsSpan(i * 4, 4));
        }

        return points;
    }

    public async Task<IReadOnlyList<BlackIntervalInfo>> DetectBlackIntervalsAsync(
        string filePath,
        double startSeconds,
        double durationSeconds,
        int blackThreshold = 28,
        int minBlackPercent = 90,
        double minDurationSeconds = 0.4,
        bool accurateFrames = false,
        CancellationToken ct = default)
    {
        if (!File.Exists(filePath) || durationSeconds <= 0.5)
        {
            return [];
        }

        var pixTh = Math.Clamp((blackThreshold - 16.0) / 219.0, 0.0, 1.0).ToString("0.####", CultureInfo.InvariantCulture);
        var picTh = Math.Clamp(minBlackPercent / 100.0, 0.0, 1.0).ToString("0.####", CultureInfo.InvariantCulture);
        var minDur = Math.Clamp(minDurationSeconds, 0.04, 5.0).ToString("0.###", CultureInfo.InvariantCulture);

        var hwArgs = await GetBestHwAccelArgsAsync(ct);
        var (_, _, stderr) = await RunWithHwFallbackAsync(
            hwArgs,
            extraHw =>
            {
                var args = new List<string>
                {
                    "-hide_banner",
                    "-loglevel", "info"
                };
                args.AddRange(extraHw);
                args.Add("-ss");
                args.Add(startSeconds.ToString("0.###", CultureInfo.InvariantCulture));
                if (!accurateFrames)
                {
                    args.Add("-skip_frame");
                    args.Add("noref");
                }
                args.Add("-i");
                args.Add(filePath);
                args.Add("-t");
                args.Add(durationSeconds.ToString("0.###", CultureInfo.InvariantCulture));
                args.Add("-an");
                args.Add("-dn");
                args.Add("-sn");
                args.Add("-vf");
                args.Add($"blackdetect=d={minDur}:pix_th={pixTh}:pic_th={picTh}");
                args.Add("-f");
                args.Add("null");
                args.Add("-");
                return args;
            },
            TimeSpan.FromSeconds(accurateFrames ? 30 : 180),
            ct);

        return ParseBlackDetectOutput(stderr, startSeconds, durationSeconds);
    }

    /// <summary>
    /// Parses FFmpeg <c>blackdetect</c> log output while guarding against forged container metadata lines
    /// and clipping every interval strictly to the scanned <c>[startSeconds, startSeconds + durationSeconds]</c> range
    /// (ported from upstream intro-skipper #1175 / #1176).
    /// </summary>
    public static IReadOnlyList<BlackIntervalInfo> ParseBlackDetectOutput(
        string stderr,
        double startSeconds,
        double durationSeconds)
    {
        if (string.IsNullOrWhiteSpace(stderr) || durationSeconds <= 0)
        {
            return [];
        }

        var list = new List<BlackIntervalInfo>();
        foreach (var rawLine in stderr.Split('\n'))
        {
            var line = rawLine.Trim();
            // Reject container/stream tag dumps that do not originate from FFmpeg's blackdetect filter context
            if (!line.StartsWith("[blackdetect", StringComparison.OrdinalIgnoreCase) &&
                !line.StartsWith("[Parsed_blackdetect", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (Match m in BlackDetectRegex().Matches(line))
            {
                if (double.TryParse(m.Groups["start"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) &&
                    double.TryParse(m.Groups["end"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var e))
                {
                    var clampedStart = Math.Max(0.0, s);
                    var clampedEnd = Math.Min(durationSeconds, e);
                    if (clampedEnd > clampedStart)
                    {
                        list.Add(new BlackIntervalInfo(
                            Math.Round(startSeconds + clampedStart, 4),
                            Math.Round(startSeconds + clampedEnd, 4),
                            Math.Round(clampedEnd - clampedStart, 4)));
                    }
                }
            }
        }

        return list;
    }

    public async Task<IReadOnlyList<SilenceIntervalInfo>> DetectSilenceIntervalsAsync(
        string filePath,
        double startSeconds,
        double durationSeconds,
        double noiseDb = -40.0,
        double minDurationSeconds = 0.25,
        CancellationToken ct = default)
    {
        if (!File.Exists(filePath) || durationSeconds <= 0.5)
        {
            return [];
        }

        var clampedNoise = Math.Clamp(noiseDb, -70.0, -15.0).ToString("0.#", CultureInfo.InvariantCulture);
        var clampedDur = Math.Clamp(minDurationSeconds, 0.05, 5.0).ToString("0.###", CultureInfo.InvariantCulture);

        var (_, _, stderr) = await RunTextProcessAsync(
            FFmpegExecutable,
            [
                "-hide_banner",
                "-loglevel", "info",
                "-ss", Math.Max(0, startSeconds).ToString("0.###", CultureInfo.InvariantCulture),
                "-i", filePath,
                "-t", durationSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                "-vn", "-dn", "-sn",
                "-af", $"silencedetect=n={clampedNoise}dB:d={clampedDur}",
                "-f", "null", "-"
            ],
            TimeSpan.FromSeconds(30),
            ct);

        return ParseSilenceDetectOutput(stderr, Math.Max(0, startSeconds), durationSeconds);
    }

    public static IReadOnlyList<SilenceIntervalInfo> ParseSilenceDetectOutput(
        string stderr,
        double windowOffsetSeconds = 0.0,
        double? windowDurationSeconds = null)
    {
        if (string.IsNullOrWhiteSpace(stderr))
        {
            return [];
        }

        var list = new List<SilenceIntervalInfo>();
        double? pendingStart = null;

        foreach (var line in stderr.Split('\n'))
        {
            var startMatch = SilenceStartRegex().Match(line);
            if (startMatch.Success &&
                double.TryParse(startMatch.Groups["start"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
            {
                pendingStart = Math.Max(0, s);
                continue;
            }

            var endMatch = SilenceEndRegex().Match(line);
            if (endMatch.Success &&
                double.TryParse(endMatch.Groups["end"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var e) &&
                double.TryParse(endMatch.Groups["duration"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            {
                var startVal = pendingStart ?? Math.Max(0, e - d);
                if (e > startVal)
                {
                    list.Add(new SilenceIntervalInfo(windowOffsetSeconds + startVal, windowOffsetSeconds + e, d));
                }
                pendingStart = null;
            }
        }

        if (pendingStart.HasValue && windowDurationSeconds.HasValue && windowDurationSeconds.Value > pendingStart.Value)
        {
            var dur = windowDurationSeconds.Value - pendingStart.Value;
            list.Add(new SilenceIntervalInfo(
                windowOffsetSeconds + pendingStart.Value,
                windowOffsetSeconds + windowDurationSeconds.Value,
                dur));
        }

        return list;
    }

    public async Task<IReadOnlyList<KeyframeVisualPage>> ScanKeyframeVisualStatsAsync(
        string filePath,
        double startSeconds,
        double durationSeconds,
        int blackThreshold = 28,
        CancellationToken ct = default)
    {
        if (!File.Exists(filePath) || durationSeconds <= 1.0)
        {
            return [];
        }

        var token = $"shub{Random.Shared.Next(100000, 999999)}";
        var hwArgs = await GetBestHwAccelArgsAsync(ct);
        var (code, _, stderr) = await RunWithHwFallbackAsync(
            hwArgs,
            extraHw => BuildSignalStatsScanArgs(filePath, startSeconds, durationSeconds, token, extraHw, stripDolbyVisionRpu: false),
            TimeSpan.FromSeconds(240),
            ct);

        var pages = (code != 0 && string.IsNullOrWhiteSpace(stderr))
            ? []
            : ParseSignalStatsOutput(stderr, startSeconds, blackThreshold, token);

        // Upstream #1210: FFmpeg's HEVC decoder logs unfinished lines without '\n' on unparseable
        // Dolby Vision RPU metadata ("[hevc @ ...] Unexpected RPU format"), corrupting filter headers.
        // Retry once with HEVC NAL type 62 (Dolby Vision RPU) stripped; never replace valid results with an empty rerun.
        if (ShouldRetryWithoutDolbyVisionRpu(stderr, code, pages.Count))
        {
            var retryToken = $"shub{Random.Shared.Next(100000, 999999)}";
            var (retryCode, _, retryStderr) = await RunWithHwFallbackAsync(
                hwArgs,
                extraHw => BuildSignalStatsScanArgs(filePath, startSeconds, durationSeconds, retryToken, extraHw, stripDolbyVisionRpu: true),
                TimeSpan.FromSeconds(240),
                ct);

            if (retryCode == 0 || !string.IsNullOrWhiteSpace(retryStderr))
            {
                var retryPages = ParseSignalStatsOutput(retryStderr, startSeconds, blackThreshold, retryToken);
                if (retryPages.Count > pages.Count)
                {
                    return retryPages;
                }
            }
        }

        return pages;
    }

    public static IReadOnlyList<string> BuildSignalStatsScanArgs(
        string filePath,
        double startSeconds,
        double durationSeconds,
        string filterToken,
        IReadOnlyList<string> extraHwArgs,
        bool stripDolbyVisionRpu)
    {
        List<string> args =
        [
            "-hide_banner",
            "-loglevel", "info",
            ..extraHwArgs,
            "-skip_frame", "nokey",
            "-ss", startSeconds.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", filePath,
            "-t", durationSeconds.ToString("0.###", CultureInfo.InvariantCulture)
        ];

        if (stripDolbyVisionRpu)
        {
            args.AddRange(["-bsf:v", "filter_units=remove_types=62"]);
        }

        args.AddRange([
            "-an", "-dn", "-sn",
            "-vf", $"format=yuv420p,signalstats,metadata@{filterToken}=print",
            "-f", "null", "-"
        ]);
        return args;
    }

    public static bool ShouldRetryWithoutDolbyVisionRpu(string stderr, int exitCode, int parsedPageCount)
    {
        if (string.IsNullOrWhiteSpace(stderr))
        {
            return false;
        }

        var isHevcStream = stderr.Contains("[hevc @", StringComparison.OrdinalIgnoreCase) ||
                           stderr.Contains("Video: hevc", StringComparison.OrdinalIgnoreCase);
        if (!isHevcStream)
        {
            return false;
        }

        if (stderr.Contains("Unexpected RPU format", StringComparison.OrdinalIgnoreCase) ||
            stderr.Contains("dovi_rpu", StringComparison.OrdinalIgnoreCase) ||
            stderr.Contains("Dolby Vision RPU", StringComparison.OrdinalIgnoreCase) ||
            stderr.Contains("RPU", StringComparison.Ordinal) && stderr.Contains("[metadata@shub", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return exitCode != 0 && parsedPageCount == 0;
    }

    public async Task<byte[]?> ExtractThumbnailJpegAsync(
        string filePath,
        double timestampSeconds,
        int width = 320,
        CancellationToken ct = default)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        var (exitCode, jpegBytes, _) = await RunBinaryStdoutProcessAsync(
            FFmpegExecutable,
            [
                "-hide_banner",
                "-loglevel", "error",
                "-ss", Math.Max(0, timestampSeconds).ToString("0.###", CultureInfo.InvariantCulture),
                "-i", filePath,
                "-frames:v", "1",
                "-vf", $"scale={width}:-2",
                "-q:v", "5",
                "-f", "image2pipe",
                "-vcodec", "mjpeg",
                "-"
            ],
            TimeSpan.FromSeconds(15),
            ct);

        return exitCode == 0 && jpegBytes.Length > 0 ? jpegBytes : null;
    }

    public async Task<IReadOnlyList<SubtitleCueInfo>> ExtractSubtitleCuesAsync(string filePath, CancellationToken ct = default)
    {
        var cues = new List<SubtitleCueInfo>();
        var dir = Path.GetDirectoryName(filePath);
        var stem = Path.GetFileNameWithoutExtension(filePath);

        // 1. Prefer sidecar .ass / .ssa / .srt / .vtt files first (zero FFmpeg demux cost!)
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            var sidecars = Directory.EnumerateFiles(dir)
                .Where(p =>
                {
                    var fn = Path.GetFileName(p);
                    var ext = Path.GetExtension(p).ToLowerInvariant();
                    return fn.StartsWith(stem, StringComparison.OrdinalIgnoreCase) &&
                           ext is ".ass" or ".ssa" or ".srt" or ".vtt";
                })
                .ToList();

            foreach (var sidecar in sidecars)
            {
                var content = await File.ReadAllTextAsync(sidecar, ct);
                cues.AddRange(ParseSubtitleText(content, Path.GetExtension(sidecar)));
            }

            if (cues.Count > 0)
            {
                return [.. cues.OrderBy(c => c.StartSeconds)];
            }
        }

        // 2. Fallback to embedded text subtitle extraction via FFmpeg WebVTT muxer
        if (!File.Exists(filePath))
        {
            return cues;
        }

        try
        {
            var (code, vttText, _) = await RunTextProcessAsync(
                FFmpegExecutable,
                [
                    "-hide_banner",
                    "-loglevel", "error",
                    "-i", filePath,
                    "-map", "0:s:0",
                    "-c:s", "webvtt",
                    "-f", "webvtt",
                    "-"
                ],
                TimeSpan.FromSeconds(45),
                ct);

            if (code == 0 && !string.IsNullOrWhiteSpace(vttText))
            {
                cues.AddRange(ParseSubtitleText(vttText, ".vtt"));
            }
        }
        catch
        {
            // Ignore when file has no text subtitle streams or PGS bitmap subtitles
        }

        return [.. cues.OrderBy(c => c.StartSeconds)];
    }

    public static IReadOnlyList<SubtitleCueInfo> ParseSubtitleText(string rawText, string extension)
    {
        var cues = new List<SubtitleCueInfo>();
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return cues;
        }

        if (extension.Equals(".ass", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".ssa", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var line in rawText.Split('\n'))
            {
                var trimmed = line.Trim();
                if (!trimmed.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Dialogue: Layer,Start,End,Style,Name,MarginL,MarginR,MarginV,Effect,Text
                var parts = trimmed["Dialogue:".Length..].Split(',', 10);
                if (parts.Length < 10)
                {
                    continue;
                }

                if (TryParseSubtitleTimestamp(parts[1].Trim(), out var s) &&
                    TryParseSubtitleTimestamp(parts[2].Trim(), out var e) &&
                    e > s)
                {
                    var clean = NormalizeSubtitleMarkup(parts[9]);
                    if (!string.IsNullOrWhiteSpace(clean))
                    {
                        cues.Add(new SubtitleCueInfo(s, e, clean));
                    }
                }
            }

            return cues;
        }

        // SRT / WebVTT block parser
        var lines = rawText.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var arrowIdx = lines[i].IndexOf("-->", StringComparison.Ordinal);
            if (arrowIdx <= 0)
            {
                continue;
            }

            var left = lines[i][..arrowIdx].Trim();
            var right = lines[i][(arrowIdx + 3)..].Trim().Split(' ')[0].Trim();
            if (!TryParseSubtitleTimestamp(left, out var s) || !TryParseSubtitleTimestamp(right, out var e) || e <= s)
            {
                continue;
            }

            var sb = new StringBuilder();
            i++;
            while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]))
            {
                if (sb.Length > 0)
                {
                    sb.Append(' ');
                }

                sb.Append(lines[i].Trim());
                i++;
            }

            var clean = NormalizeSubtitleMarkup(sb.ToString());
            if (!string.IsNullOrWhiteSpace(clean))
            {
                cues.Add(new SubtitleCueInfo(s, e, clean));
            }
        }

        return cues;
    }

    public static string NormalizeSubtitleMarkup(string text)
    {
        var withoutAssEvents = text.Replace(@"\N", " ").Replace(@"\n", " ").Replace(@"\h", " ");
        var stripped = SubtitleTagStripRegex().Replace(withoutAssEvents, " ");
        return string.Join(' ', stripped.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static bool TryParseSubtitleTimestamp(string raw, out double seconds)
    {
        seconds = 0;
        var normalized = raw.Replace(',', '.');
        var parts = normalized.Split(':');
        if (parts.Length is < 2 or > 3)
        {
            return false;
        }

        if (parts.Length == 3 &&
            int.TryParse(parts[0], out var h) &&
            int.TryParse(parts[1], out var m) &&
            double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
        {
            seconds = h * 3600 + m * 60 + s;
            return true;
        }

        if (parts.Length == 2 &&
            int.TryParse(parts[0], out var m2) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s2))
        {
            seconds = m2 * 60 + s2;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Parses FFmpeg <c>signalstats,metadata@{filterToken}=print</c> output while rejecting lines from other
    /// log contexts (container title tags) and decoder-attached key=value frame metadata (upstream #1176).
    /// </summary>
    public static List<KeyframeVisualPage> ParseSignalStatsOutput(
        string stderr,
        double windowStart,
        int blackThreshold,
        string? filterToken = null)
    {
        var pages = new List<KeyframeVisualPage>();
        if (string.IsNullOrWhiteSpace(stderr))
        {
            return pages;
        }

        var requiredPrefix = !string.IsNullOrWhiteSpace(filterToken)
            ? $"[metadata@{filterToken} @ "
            : null;

        double? currentPts = null;
        int yMin = 16, yLow = 16, yHigh = 16, yMax = 16;
        double? yAvg = null;
        double satAvg = 0, yDif = 0;

        void FlushCurrent()
        {
            if (currentPts is null)
            {
                return;
            }

            // Use 90th-percentile luminance (YHIGH) or mean luminance (YAVG) rather than 10th-percentile
            // YLOW alone, so bright anime scenes with dark shadows/borders are never marked as 60% black.
            var blackPct = yHigh <= blackThreshold
                ? 95
                : yAvg.HasValue && yAvg.Value <= blackThreshold + 8 && yLow <= blackThreshold
                    ? 75
                    : !yAvg.HasValue && yHigh <= blackThreshold + 16 && yLow <= blackThreshold
                        ? 70
                        : 0;

            pages.Add(new KeyframeVisualPage(
                windowStart + currentPts.Value,
                blackPct,
                yMin,
                yLow,
                yHigh,
                yMax,
                satAvg,
                yDif));
        }

        foreach (var rawLine in stderr.Split('\n'))
        {
            var line = rawLine.Trim();
            string messagePart;

            if (requiredPrefix is not null)
            {
                var prefixIdx = line.IndexOf(requiredPrefix, StringComparison.Ordinal);
                if (prefixIdx < 0)
                {
                    continue;
                }

                // Only accept when the filter context begins at line start (ignoring CR/progress residue, never mid-tag)
                if (prefixIdx > 0 && line[..prefixIdx].Contains(':', StringComparison.Ordinal))
                {
                    continue;
                }

                var closeBracket = line.IndexOf(']', prefixIdx + requiredPrefix.Length);
                if (closeBracket < 0)
                {
                    continue;
                }

                messagePart = line[(closeBracket + 1)..].Trim();
            }
            else
            {
                if (line.StartsWith('['))
                {
                    var closeBracket = line.IndexOf(']');
                    if (closeBracket < 0 ||
                        (!line.StartsWith("[metadata", StringComparison.OrdinalIgnoreCase) &&
                         !line.StartsWith("[Parsed_metadata", StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    messagePart = line[(closeBracket + 1)..].Trim();
                }
                else
                {
                    messagePart = line;
                }
            }

            // Upstream #1176: decoder-attached frame metadata (e.g. PNG text chunks) prints as key=value;
            // a real metadata=print frame header ("frame:N pts:M pts_time:T") never contains '='.
            if (!messagePart.Contains('=', StringComparison.Ordinal))
            {
                var ptsMatch = MetadataPtsRegex().Match(messagePart);
                if (ptsMatch.Success &&
                    double.TryParse(ptsMatch.Groups["time"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var t))
                {
                    if (t >= 0)
                    {
                        FlushCurrent();
                        currentPts = t;
                        yMin = yLow = yHigh = yMax = 16;
                        yAvg = null;
                        satAvg = yDif = 0;
                    }
                    continue;
                }
            }

            if (currentPts is null)
            {
                continue;
            }

            var statMatch = SignalStatLineRegex().Match(messagePart);
            if (statMatch.Success &&
                double.TryParse(statMatch.Groups["val"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            {
                switch (statMatch.Groups["name"].Value)
                {
                    case "YMIN": yMin = (int)Math.Round(v); break;
                    case "YLOW": yLow = (int)Math.Round(v); break;
                    case "YAVG": yAvg = v; break;
                    case "YHIGH": yHigh = (int)Math.Round(v); break;
                    case "YMAX": yMax = (int)Math.Round(v); break;
                    case "SATAVG": satAvg = v; break;
                    case "YDIF": yDif = v; break;
                }
            }
        }

        FlushCurrent();
        return pages;
    }

    private async ValueTask<string[]> GetBestHwAccelArgsAsync(CancellationToken ct)
    {
        var mode = Environment.GetEnvironmentVariable("TIMENOTCH_HWACCEL")?.Trim().ToLowerInvariant();
        if (mode == "none" || mode == "software")
        {
            return [];
        }

        if (OperatingSystem.IsMacOS())
        {
            return ["-hwaccel", "videotoolbox"];
        }

        if (OperatingSystem.IsLinux())
        {
            if (_cudaSupported is null || _vaapiSupported is null)
            {
                try
                {
                    var (code, stdout, _) = await RunTextProcessAsync(FFmpegExecutable, ["-hwaccels"], TimeSpan.FromSeconds(5), ct);
                    _cudaSupported = code == 0 && stdout.Contains("cuda", StringComparison.OrdinalIgnoreCase);
                    _vaapiSupported = code == 0 && stdout.Contains("vaapi", StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                    _cudaSupported = false;
                    _vaapiSupported = false;
                }
            }

            if (mode == "vaapi" && _vaapiSupported == true)
            {
                var vaapiNode = ResolveLinuxVaapiRenderNode();
                if (vaapiNode is not null)
                {
                    return ["-hwaccel", "vaapi", "-hwaccel_device", vaapiNode];
                }
            }

            if (mode != "vaapi" && _cudaSupported == true && (File.Exists("/dev/nvidia0") || File.Exists("/dev/nvidiactl") || mode == "cuda"))
            {
                return ["-hwaccel", "cuda"];
            }

            if (_vaapiSupported == true)
            {
                var vaapiNode = ResolveLinuxVaapiRenderNode();
                if (vaapiNode is not null)
                {
                    return ["-hwaccel", "vaapi", "-hwaccel_device", vaapiNode];
                }
            }
        }

        return [];
    }

    private static string? ResolveLinuxVaapiRenderNode()
    {
        if (!Directory.Exists("/dev/dri"))
        {
            return null;
        }

        var nodes = Directory.EnumerateFiles("/dev/dri", "renderD*")
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        if (nodes.Count == 0)
        {
            return null;
        }

        foreach (var node in nodes)
        {
            var name = Path.GetFileName(node);
            try
            {
                var driver = File.ResolveLinkTarget($"/sys/class/drm/{name}/device/driver", returnFinalTarget: true)?.Name;
                if (!string.IsNullOrWhiteSpace(driver) &&
                    (driver.Equals("i915", StringComparison.OrdinalIgnoreCase) ||
                     driver.Equals("xe", StringComparison.OrdinalIgnoreCase) ||
                     driver.Equals("amdgpu", StringComparison.OrdinalIgnoreCase)))
                {
                    return node;
                }
            }
            catch
            {
                // ignore sysfs lookup errors
            }
        }

        return null;
    }

    private async Task<(int ExitCode, string Stdout, string Stderr)> RunWithHwFallbackAsync(
        string[] hwArgs,
        Func<string[], IReadOnlyList<string>> buildArgs,
        TimeSpan timeout,
        CancellationToken ct)
    {
        if (hwArgs.Length > 0)
        {
            var res = await RunTextProcessAsync(FFmpegExecutable, buildArgs([.. hwArgs, "-xerror"]), timeout, ct);
            if (res.ExitCode == 0)
            {
                return res;
            }
        }

        return await RunTextProcessAsync(FFmpegExecutable, buildArgs([]), timeout, ct);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunTextProcessAsync(
        string exe,
        IReadOnlyList<string> args,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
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

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {exe}");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        try
        {
            var outTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var errTask = proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            return (proc.ExitCode, await outTask, await errTask);
        }
        catch
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw;
        }
    }

    private static async Task<(int ExitCode, byte[] Stdout, string Stderr)> RunBinaryStdoutProcessAsync(
        string exe,
        IReadOnlyList<string> args,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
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

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {exe}");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        try
        {
            await using var ms = new MemoryStream();
            var copyTask = proc.StandardOutput.BaseStream.CopyToAsync(ms, cts.Token);
            var errTask = proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            await copyTask;
            return (proc.ExitCode, ms.ToArray(), await errTask);
        }
        catch
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw;
        }
    }

    [GeneratedRegex(@"black_start:(?<start>[-+]?(?:\d+(?:\.\d*)?|\.\d+))\s+black_end:(?<end>[-+]?(?:\d+(?:\.\d*)?|\.\d+))\s+black_duration:(?<duration>[-+]?(?:\d+(?:\.\d*)?|\.\d+))", RegexOptions.Compiled)]
    private static partial Regex BlackDetectRegex();

    [GeneratedRegex(@"silence_start:\s*(?<start>[-+]?(?:\d+(?:\.\d*)?|\.\d+))", RegexOptions.Compiled)]
    private static partial Regex SilenceStartRegex();

    [GeneratedRegex(@"silence_end:\s*(?<end>[-+]?(?:\d+(?:\.\d*)?|\.\d+))\s*\|\s*silence_duration:\s*(?<duration>[-+]?(?:\d+(?:\.\d*)?|\.\d+))", RegexOptions.Compiled)]
    private static partial Regex SilenceEndRegex();

    [GeneratedRegex(@"^frame:\s*\d+\s+pts:\s*-?\d+\s+pts_time:(?<time>-?[0-9]+(?:\.[0-9]+)?)$", RegexOptions.Compiled)]
    private static partial Regex MetadataPtsRegex();

    [GeneratedRegex(@"^lavfi\.signalstats\.(?<name>YMIN|YLOW|YAVG|YHIGH|YMAX|SATAVG|YDIF)=(?<val>[-+]?[0-9]+(?:\.[0-9]+)?)$", RegexOptions.Compiled)]
    private static partial Regex SignalStatLineRegex();

    [GeneratedRegex(@"<[^>]*>|\{[^}]*\}", RegexOptions.Compiled)]
    private static partial Regex SubtitleTagStripRegex();
}
