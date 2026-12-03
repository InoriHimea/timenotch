// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TimeNotch.Analyzers.BuiltIn.Analyzers;
using TimeNotch.Analyzers.BuiltIn.FFmpeg;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;
using TimeNotch.Core.Orchestration;
using TimeNotch.Core.PluginHost;
using TimeNotch.Data.Sqlite;
using TimeNotch.Registry.GitHub;
using TimeNotch.Storage.BuiltIn;
using Xunit;

namespace TimeNotch.Tests;

public sealed class GitHubRegistryAndEngineIntegrationTests
{
    [Fact]
    public void GitHubRegistry_BuildsSanitizedShardedPacksAndMatchesDurationVariants()
    {
        var series = new MediaSeries
        {
            Title = "Bocchi the Rock!",
            Year = 2022,
            IsAnime = true,
            RootPath = "/secret/local/nas/path/bocchi",
            ProviderIds = new ExternalProviderIds
            {
                TmdbId = "203417",
                MalId = "47917",
                BangumiId = "328609"
            }
        };

        var tvFile = new MediaFileItem
        {
            SeriesId = series.SeriesId,
            SeriesTitle = series.Title,
            SeasonNumber = 1,
            EpisodeNumber = 1,
            Title = "Rolling Bocchi",
            StorageMountId = "mnt-1",
            RelativePath = "Bocchi/S01E01.mkv",
            CanonicalPath = "/secret/local/nas/path/bocchi/S01E01.mkv",
            DurationMs = 1_440_000
        };

        var bdFile = tvFile with { MediaFileId = Guid.NewGuid(), DurationMs = 1_470_000 };

        var segments = new[]
        {
            new CanonicalSegment
            {
                MediaFileId = tvFile.MediaFileId,
                SeriesId = series.SeriesId,
                Kind = SegmentKind.Intro,
                StartSeconds = 88.0,
                EndSeconds = 178.0,
                DurationMs = tvFile.DurationMs,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.ManualUser,
                    ProviderId = "user.workbench",
                    Confidence = 1.0,
                    VerificationState = SegmentVerificationState.UserVerified
                }
            },
            // ThirdPartyPlatform should be excluded by default AllowedPushOrigins
            new CanonicalSegment
            {
                MediaFileId = tvFile.MediaFileId,
                SeriesId = series.SeriesId,
                Kind = SegmentKind.Credits,
                StartSeconds = 1320.0,
                EndSeconds = 1410.0,
                DurationMs = tvFile.DurationMs,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.ThirdPartyPlatform,
                    ProviderId = "community.aniskip",
                    Confidence = 0.99
                }
            }
        };

        var provider = new GitHubRegistryProvider(new AesGcmSecretProtector(new byte[32]), () => new HttpClient());
        var cfg = new RegistrySyncConfig();
        var packs = provider.BuildSanitizedPacks(cfg, [series], [tvFile], segments);

        Assert.Equal(2, packs.Count);
        var metaPack = Assert.Single(packs, p => p.RelativeGitPath == "data/series/tmdb/17/203417/meta.json");
        var seasonPackFile = Assert.Single(packs, p => p.RelativeGitPath == "data/series/tmdb/17/203417/s01.json");

        // Zero local filesystem paths leaked
        Assert.DoesNotContain("/secret/local/nas", metaPack.JsonContent);
        Assert.DoesNotContain("/secret/local/nas", seasonPackFile.JsonContent);
        // ThirdPartyPlatform segment filtered out
        Assert.DoesNotContain("community.aniskip", seasonPackFile.JsonContent);

        // Pull matching respects ±1500ms duration bucket isolation (matches TV cut, skips BD cut)
        var parsedPack = JsonSerializer.Deserialize<RegistrySeasonPack>(seasonPackFile.JsonContent)!;
        var matched = GitHubRegistryProvider.MatchPackToSeasonFiles(parsedPack, [tvFile, bdFile], durationToleranceMs: 1500);
        var cand = Assert.Single(matched);
        Assert.Equal(tvFile.MediaFileId, cand.MediaFileId);
        Assert.Equal(SegmentOriginKind.CentralRegistry, cand.Provenance.OriginKind);
    }

    [Fact]
    public void CjkSubtitleAndChapterAnalyzers_DetectAnimePreviewAndOpEd()
    {
        var cues = new[]
        {
            new SubtitleCueInfo(10.0, 14.0, "前情提要：上一集"),
            new SubtitleCueInfo(1418.0, 1423.0, "【次回予告】第2話「また明日」")
        };

        var subCandidates = SubtitleCueAnalyzer.MatchCues(Guid.NewGuid(), 1_440_000, cues);
        Assert.Contains(subCandidates, c => c.Kind == SegmentKind.Recap);
        var preview = Assert.Single(subCandidates, c => c.Kind == SegmentKind.Preview);
        Assert.Equal(1418.0, preview.StartSeconds);
        Assert.Equal(1440.0, preview.EndSeconds);

        var chapters = new[]
        {
            new EmbeddedChapterInfo(0, 90.0, 180.0, "OP"),
            new EmbeddedChapterInfo(1, 1320.0, 1410.0, "Ending")
        };

        var chCandidates = EmbeddedChapterAnalyzer.MatchChapters(Guid.NewGuid(), 1_440_000, chapters);
        Assert.Contains(chCandidates, c => c.Kind == SegmentKind.Intro && c.StartSeconds == 90.0);
        Assert.Contains(chCandidates, c => c.Kind == SegmentKind.Credits && c.StartSeconds == 1320.0);
    }

    [Fact]
    public async Task SqliteDataStoreAndEngine_ManualEditTombstoneAndPreviewDerivationWorkEndToEnd()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"timenotch-e2e-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var dbPath = Path.Combine(tempRoot, "timenotch.db");
            var store = new SqliteDataStoreProvider($"Data Source={dbPath}");
            await store.InitializeAsync();

            var file = await store.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
            {
                Title = "Episode 01",
                SeasonNumber = 1,
                EpisodeNumber = 1,
                StorageMountId = "mnt-1",
                RelativePath = "Show/S01E01.mkv",
                CanonicalPath = "/media/Show/S01E01.mkv",
                DurationMs = 1_440_000
            });

            var registry = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
            var engine = new TimeNotchEngine(registry, store, new BidirectionalPathRemapper(), NullLogger<TimeNotchEngine>.Instance);

            var saved = await engine.SaveManualSegmentAsync(file.MediaFileId, SegmentKind.Intro, 88.5, 178.5);
            Assert.Equal(SegmentOriginKind.ManualUser, saved.Provenance.OriginKind);
            Assert.Equal(SegmentVerificationState.UserVerified, saved.Provenance.VerificationState);

            await engine.DeleteSegmentWithTombstoneAsync(file.MediaFileId, SegmentKind.Intro, "False positive");
            Assert.Empty(await store.Segments.GetSegmentsForFileAsync(file.MediaFileId));
            Assert.Single(await store.Tombstones.ListTombstonesAsync(file.MediaFileId));

            // Re-saving manually must clear the tombstone
            await engine.SaveManualSegmentAsync(file.MediaFileId, SegmentKind.Intro, 90.0, 180.0);
            Assert.Empty(await store.Tombstones.ListTombstonesAsync(file.MediaFileId));
            Assert.Single(await store.Segments.GetSegmentsForFileAsync(file.MediaFileId));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }
}
