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
}
