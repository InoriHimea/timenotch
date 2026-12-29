// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Text.Json;
using TimeNotch.Analyzers.BuiltIn.FFmpeg;
using TimeNotch.Analyzers.BuiltIn.Seeds;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Metadata.Nfo;
using TimeNotch.Storage.BuiltIn;
using Xunit;

namespace TimeNotch.Tests;

public sealed class EdlAndNfoAndPathRemapperTests
{
    [Fact]
    public void EdlSeedImporter_InverseOffsetAndTailBufferRestoration()
    {
        const long durationMs = 1_440_000; // 1440s
        const string edl = """
            # Historical intro-skipper export with +1s start offset & duration-5s tail cap
            91.000	180.000	2
            1351.000	1435.000	2
            """;

        var opts = new EdlImportOptions
        {
            InverseOffsetEnabled = true,
            HistoricalStartOffsetSeconds = 1.0,
            HistoricalEndOffsetSeconds = 0.0,
            RestoreTailBufferTruncation = true,
            HistoricalTailBufferSeconds = 5.0
        };

        var candidates = EdlSeedImporter.ParseEdlContent(edl, Guid.NewGuid(), durationMs, opts, "S01E01.edl");
        Assert.Equal(2, candidates.Count);

        var intro = Assert.Single(candidates, c => c.Kind == SegmentKind.Intro);
        Assert.Equal(90.0, intro.StartSeconds);
        Assert.Equal(180.0, intro.EndSeconds);
        Assert.Equal(-1.0, intro.Provenance.AppliedInverseOffsetStartSec);

        var credits = Assert.Single(candidates, c => c.Kind == SegmentKind.Credits);
        Assert.Equal(1350.0, credits.StartSeconds);
        Assert.Equal(1440.0, credits.EndSeconds);
        Assert.True(credits.Provenance.RestoredTailCap);
        Assert.Equal(SegmentOriginKind.ExternalSeed, credits.Provenance.OriginKind);
    }

    [Fact]
    public async Task NfoMetadataProvider_ParsesMultiPlatformIdsAndSpecialsPlacement()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"timenotch-nfo-{Guid.NewGuid():N}");
        var seriesDir = Path.Combine(tempRoot, "Frieren (2023)");
        var specialsDir = Path.Combine(seriesDir, "Specials");
        Directory.CreateDirectory(specialsDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(seriesDir, "tvshow.nfo"), """
                <?xml version="1.0" encoding="utf-8"?>
                <tvshow>
                  <title>葬送的芙莉莲</title>
                  <originaltitle>葬送のフリーレン</originaltitle>
                  <year>2023</year>
                  <genre>动画</genre>
                  <uniqueid type="tmdb" default="true">209867</uniqueid>
                  <uniqueid type="tvdb">424536</uniqueid>
                  <uniqueid type="mal">52991</uniqueid>
                  <uniqueid type="bangumi">400602</uniqueid>
                </tvshow>
                """);

            var spVideo = Path.Combine(specialsDir, "Frieren - S00E01.mkv");
            await File.WriteAllTextAsync(spVideo, "");
            await File.WriteAllTextAsync(Path.ChangeExtension(spVideo, ".nfo"), """
                <?xml version="1.0" encoding="utf-8"?>
                <episodedetails>
                  <title>特别篇 OVA</title>
                  <season>0</season>
                  <episode>1</episode>
                  <airsbefore_season>1</airsbefore_season>
                  <airsbefore_episode>10</airsbefore_episode>
                </episodedetails>
                """);

            var provider = new NfoMetadataProvider();
            var series = await provider.ResolveSeriesMetadataAsync(seriesDir, "mnt-1");
            Assert.NotNull(series);
            Assert.Equal("葬送的芙莉莲", series!.Title);
            Assert.True(series.IsAnime);
            Assert.Equal("209867", series.ProviderIds.TmdbId);
            Assert.Equal("52991", series.ProviderIds.MalId);
            Assert.Equal("400602", series.ProviderIds.BangumiId);

            var mount = new StorageMountConfig { MountId = "mnt-1", Name = "Anime", LocalMountPath = tempRoot };
            var fileEntry = new StorageFileEntry(spVideo, "Frieren (2023)/Specials/Frieren - S00E01.mkv", 0, DateTimeOffset.UtcNow);
            var ep = await provider.ResolveMediaFileMetadataAsync(fileEntry, mount, series);
            Assert.NotNull(ep);
            Assert.Equal(MediaKind.Special, ep!.MediaKind);
            Assert.Equal(0, ep.SeasonNumber);
            Assert.Equal(1, ep.EffectiveSeasonNumber);
            Assert.True(ep.HasSidecarNfo);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void PathRemapperAndAesGcmSecretProtector_RoundTripCorrectly()
    {
        var remapper = new BidirectionalPathRemapper();
        var mount = new StorageMountConfig
        {
            MountId = "mnt-1",
            Name = "NAS",
            LocalMountPath = "/media/anime",
            PathMappings =
            [
                new PathPrefixMapping { TargetKey = "jf-1", HubPrefix = "/media/anime", TargetPrefix = "/data/anime" },
                new PathPrefixMapping { TargetKey = "*", HubPrefix = "/media/anime", TargetPrefix = @"\\nas\anime" }
            ]
        };

        var jfMapped = remapper.MapHubToTarget("/media/anime/Show/S01E01.mkv", mount, "jf-1");
        Assert.Equal("/data/anime/Show/S01E01.mkv", jfMapped);
        Assert.Equal("/media/anime/Show/S01E01.mkv", remapper.MapTargetToHub(jfMapped, [mount], "jf-1"));

        var uncMapped = remapper.MapHubToTarget("/media/anime/Show/S01E01.mkv", mount, "other");
        Assert.Equal(@"\\nas\anime\Show\S01E01.mkv", uncMapped);

        var key = new byte[32];
        for (var i = 0; i < key.Length; i++) key[i] = (byte)(i + 1);
        var protector = new AesGcmSecretProtector(key);
        var cipher = protector.Protect("super-secret-token");
        Assert.StartsWith("enc:v1:", cipher);
        Assert.NotEqual("super-secret-token", cipher);
        Assert.Equal("super-secret-token", protector.Unprotect(cipher));
    }

    [Fact]
    public void FFmpegProbe_ResolveEffectiveDuration_GuardsAgainstInflatedMkvContainerDuration()
    {
        // Real-world malformed MKV mux (e.g. broken subtitle timestamp inflating format.duration to 83m on a 23m40s episode)
        const string malformedJson = """
            {
              "streams": [
                {
                  "index": 0,
                  "codec_type": "video",
                  "r_frame_rate": "24000/1001",
                  "avg_frame_rate": "24000/1001",
                  "disposition": { "default": 1, "attached_pic": 0 },
                  "tags": { "DURATION": "00:23:39.920000000", "NUMBER_OF_FRAMES": "34044" }
                },
                {
                  "index": 1,
                  "codec_type": "audio",
                  "disposition": { "default": 1 },
                  "tags": { "DURATION": "00:23:39.968000000" }
                },
                {
                  "index": 2,
                  "codec_type": "subtitle",
                  "duration": "5023.390000"
                }
              ],
              "format": {
                "duration": "5023.390000"
              }
            }
            """;

        using (var doc = JsonDocument.Parse(malformedJson))
        {
            var resolved = FFmpegMediaProbeService.ResolveEffectiveDurationSeconds(doc.RootElement);
            Assert.InRange(resolved, 1419.90, 1420.05);
        }

        // Normal MKV where format.duration matches primary stream should remain untouched
        const string normalJson = """
            {
              "streams": [
                {
                  "index": 0,
                  "codec_type": "video",
                  "disposition": { "default": 1, "attached_pic": 0 },
                  "tags": { "DURATION": "00:23:40.000000000" }
                }
              ],
              "format": {
                "duration": "1420.120000"
              }
            }
            """;

        using (var doc = JsonDocument.Parse(normalJson))
        {
            var resolved = FFmpegMediaProbeService.ResolveEffectiveDurationSeconds(doc.RootElement);
            Assert.Equal(1420.12, resolved, 2);
        }
    }

    [Fact]
    public void EdlSeedImporter_ClampsOverlongTailAndRejectsAbsurdCommercialSpans()
    {
        // When real video duration is resolved to 1419.97s, a legacy .edl entry exported with inflated EOF 5023.39s
        // must clamp to 1419.97s and classify cleanly as Credits instead of Commercial.
        const string legacyEdl = "1333 5023.39 2\n";
        var fixedFile = EdlSeedImporter.ParseEdlContent(legacyEdl, Guid.NewGuid(), 1_419_968, new EdlImportOptions(), "S01E03.edl");
        var credits = Assert.Single(fixedFile);
        Assert.Equal(SegmentKind.Credits, credits.Kind);
        Assert.Equal(1333.0, credits.StartSeconds, 2);
        Assert.Equal(1419.968, credits.EndSeconds, 2);

        // Even if container duration were inflated to 5023.39s, a 3690s fallback Commercial range must be rejected.
        var inflatedFile = EdlSeedImporter.ParseEdlContent(legacyEdl, Guid.NewGuid(), 5_023_390, new EdlImportOptions(), "S01E03.edl");
        Assert.Empty(inflatedFile);
    }

    [Theory]
    [InlineData("[ANi] 被放逐的作弊賦予魔術師享受隨心所欲的第二人生。 - 12 [1080P][Baha][WEB-DL][AAC AVC][CHT]", "/media/Show/Season 1", 1, 12)]
    [InlineData("[SubsPlease] Frieren - 28v2 (1080p) [ABCDEF12]", "/media/Show/Season 2", 2, 28)]
    [InlineData("[LoliHouse] Some Anime - 05 [WebRip 1080p HEVC-10bit AAC]", "/media/Show/Season 1", 1, 5)]
    [InlineData("[VCB-Studio] Show [04][Ma10p_1080p][x265_flac]", "/media/Show/Season 1", 1, 4)]
    [InlineData("[2026] Show [07][1080P]", "/media/Show/Season 1", 1, 7)]
    [InlineData("Show Name EP12 [1080P]", "/media/Show/Season 1", 1, 12)]
    [InlineData("某番 第12话 [1080P]", "/media/Show/Season 1", 1, 12)]
    [InlineData("Show - S02E09 - Title", "/media/Show/Season 2", 2, 9)]
    [InlineData("Spirited Away (2001)", "/media/Movies", null, null)]
    [InlineData("Movie - 2026 [1080P]", "/media/Movies", null, null)]
    [InlineData("Show - 12.5 [1080P]", "/media/Show/Season 1", 1, null)]
    [InlineData("Show - 2nd Anniversary [1080P]", "/media/Show/Season 1", 1, null)]
    [InlineData("Show HEVC-10bit [1080P]", "/media/Show/Season 1", 1, null)]
    public void FilenameParser_ParsesFansubFormatsAndRejectsYearsAndCodecs(
        string baseName,
        string dirPath,
        int? expectedSeason,
        int? expectedEpisode)
    {
        var (season, episode) = FilenameParser.ParseSeasonEpisode(baseName, dirPath);
        Assert.Equal(expectedSeason, season);
        Assert.Equal(expectedEpisode, episode);
    }
}
