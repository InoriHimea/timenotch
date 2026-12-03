// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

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
}
