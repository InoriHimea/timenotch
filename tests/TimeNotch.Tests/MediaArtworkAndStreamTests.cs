// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using Microsoft.Extensions.Logging.Abstractions;
using TimeNotch.Analyzers.BuiltIn.FFmpeg;
using TimeNotch.Contracts.Models;
using TimeNotch.Server;
using Xunit;

namespace TimeNotch.Tests;

public sealed class MediaArtworkAndStreamTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "timenotch-art-test-" + Guid.NewGuid().ToString("N"));

    public MediaArtworkAndStreamTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, true); } catch { /* ignore */ }
    }

    [Fact]
    public async Task ResolvesLocalPosterAndBackdropFilesFirst()
    {
        var dataDir = Path.Combine(_tempRoot, "data");
        var seriesDir = Path.Combine(_tempRoot, "media", "Test Show");
        Directory.CreateDirectory(seriesDir);

        var posterPath = Path.Combine(seriesDir, "poster.jpg");
        var backdropPath = Path.Combine(seriesDir, "fanart.png");
        await File.WriteAllBytesAsync(posterPath, new byte[512]);
        await File.WriteAllBytesAsync(backdropPath, new byte[512]);

        var svc = new MediaArtworkAndStreamService(
            dataDir,
            new FFmpegMediaProbeService(),
            () => new HttpClient(),
            NullLogger<MediaArtworkAndStreamService>.Instance);

        var series = new MediaSeries
        {
            Title = "Test Show",
            RootPath = seriesDir
        };

        Assert.True(svc.HasLocalArtwork(series, ArtworkKind.Poster));
        Assert.True(svc.HasLocalArtwork(series, ArtworkKind.Backdrop));

        var resolvedPoster = await svc.ResolveSeriesArtworkAsync(series, ArtworkKind.Poster);
        var resolvedBackdrop = await svc.ResolveSeriesArtworkAsync(series, ArtworkKind.Backdrop);

        Assert.NotNull(resolvedPoster);
        Assert.Equal(posterPath, resolvedPoster.FilePath);
        Assert.Equal("image/jpeg", resolvedPoster.ContentType);

        Assert.NotNull(resolvedBackdrop);
        Assert.Equal(backdropPath, resolvedBackdrop.FilePath);
        Assert.Equal("image/png", resolvedBackdrop.ContentType);
    }

    [Fact]
    public async Task ResolvesLocalEpisodeStillAndBuildsWebVttFromSidecarAss()
    {
        var dataDir = Path.Combine(_tempRoot, "data");
        var epDir = Path.Combine(_tempRoot, "media", "Show", "Season 01");
        Directory.CreateDirectory(epDir);

        var videoPath = Path.Combine(epDir, "Show - S01E01.mkv");
        var thumbPath = Path.Combine(epDir, "Show - S01E01-thumb.jpg");
        var assPath = Path.Combine(epDir, "Show - S01E01.zh.ass");

        await File.WriteAllBytesAsync(thumbPath, new byte[512]);
        await File.WriteAllTextAsync(assPath, """
            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: 0,0:00:05.50,0:00:09.25,Default,,0,0,0,,{\i1}片头测试字幕{\i0}
            """);

        var svc = new MediaArtworkAndStreamService(
            dataDir,
            new FFmpegMediaProbeService(),
            () => new HttpClient(),
            NullLogger<MediaArtworkAndStreamService>.Instance);

        var file = new MediaFileItem
        {
            Title = "Episode 1",
            StorageMountId = "m1",
            RelativePath = "Show/Season 01/Show - S01E01.mkv",
            CanonicalPath = videoPath,
            DurationMs = 180_000
        };

        var still = await svc.ResolveEpisodeStillAsync(file);
        Assert.NotNull(still);
        Assert.Equal(thumbPath, still.FilePath);

        var vtt = await svc.BuildWebVttAsync(file);
        Assert.NotNull(vtt);
        Assert.StartsWith("WEBVTT", vtt);
        Assert.Contains("00:00:05.500 --> 00:00:09.250", vtt);
        Assert.Contains("片头测试字幕", vtt);

        var probe = await svc.ProbePlaybackInfoAsync(file);
        Assert.False(probe.FileExists);
    }

    [Fact]
    public void BuildTranscodeArguments_SupportsNvencVaapiQsvAndSoftwareFallback()
    {
        var hevcInfo = new PlaybackStreamInfo(
            FileExists: true,
            DirectPlay: false,
            CanRemuxVideoCopy: false,
            DurationSeconds: 1440,
            Width: 1920,
            Height: 1080,
            VideoCodec: "hevc",
            AudioCodec: "aac",
            PixelFormat: "yuv420p10le",
            HasAudio: true,
            HasSubtitles: true,
            ContentType: "video/mp4",
            CanRemuxHevcCopy: true,
            CanCopyAudio: true);

        // 1. Native HEVC copy when browser supports hvc1
        var copyArgs = MediaArtworkAndStreamService.BuildTranscodeArguments(
            "/media/ep01.mkv", 120.0, hevcInfo, 0, forceVideoTranscode: false, allowHevcCopy: true, HardwareTranscodeMode.Nvenc);
        Assert.Contains("copy", copyArgs);
        Assert.Contains("hvc1", copyArgs);

        // 2. NVENC hardware fallback when HEVC copy disabled
        var nvencArgs = MediaArtworkAndStreamService.BuildTranscodeArguments(
            "/media/ep01.mkv", 120.0, hevcInfo, 0, forceVideoTranscode: false, allowHevcCopy: false, HardwareTranscodeMode.Nvenc);
        Assert.Contains("h264_nvenc", nvencArgs);
        Assert.Contains("-avoid_negative_ts", nvencArgs);

        // 3. VAAPI hardware fallback includes -vaapi_device & hwupload
        var vaapiArgs = MediaArtworkAndStreamService.BuildTranscodeArguments(
            "/media/ep01.mkv", 0, hevcInfo, 0, forceVideoTranscode: true, allowHevcCopy: false, HardwareTranscodeMode.Vaapi, "/dev/dri/renderD129");
        Assert.Contains("-vaapi_device", vaapiArgs);
        Assert.Contains("/dev/dri/renderD129", vaapiArgs);
        Assert.Contains("h264_vaapi", vaapiArgs);

        // 4. QSV hardware fallback
        var qsvArgs = MediaArtworkAndStreamService.BuildTranscodeArguments(
            "/media/ep01.mkv", 0, hevcInfo, 0, forceVideoTranscode: true, allowHevcCopy: false, HardwareTranscodeMode.Qsv);
        Assert.Contains("h264_qsv", qsvArgs);

        // 5. Software libx264 fallback
        var swArgs = MediaArtworkAndStreamService.BuildTranscodeArguments(
            "/media/ep01.mkv", 0, hevcInfo, 0, forceVideoTranscode: true, allowHevcCopy: false, HardwareTranscodeMode.Software);
        Assert.Contains("libx264", swArgs);
    }
}
