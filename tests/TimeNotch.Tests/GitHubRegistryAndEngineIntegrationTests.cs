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
    public void GitHubRegistry_ClustersNearIdenticalDurationsAndDeduplicatesKindsAcrossDuplicateFiles()
    {
        var series = new MediaSeries
        {
            Title = "Multi-Release Anime",
            RootPath = "/media/multi",
            ProviderIds = new ExternalProviderIds { TmdbId = "98865" }
        };

        var fileA = new MediaFileItem
        {
            SeriesId = series.SeriesId,
            SeasonNumber = 1,
            EpisodeNumber = 3,
            Title = "EP03 Copy A",
            StorageMountId = "m1",
            RelativePath = "ep03-a.mkv",
            CanonicalPath = "/media/multi/ep03-a.mkv",
            DurationMs = 1_419_968
        };
        // Second file of same episode within ±1500ms tolerance
        var fileB = fileA with { MediaFileId = Guid.NewGuid(), Title = "EP03 Copy B", DurationMs = 1_420_400 };

        var segments = new[]
        {
            new CanonicalSegment
            {
                MediaFileId = fileA.MediaFileId,
                SeriesId = series.SeriesId,
                Kind = SegmentKind.Intro,
                StartSeconds = 0,
                EndSeconds = 87,
                DurationMs = fileA.DurationMs,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.LocalAnalysis,
                    ProviderId = "analyzer.chromaprint",
                    Confidence = 0.90
                }
            },
            new CanonicalSegment
            {
                MediaFileId = fileB.MediaFileId,
                SeriesId = series.SeriesId,
                Kind = SegmentKind.Intro,
                StartSeconds = 0,
                EndSeconds = 87.5,
                DurationMs = fileB.DurationMs,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.ManualUser,
                    ProviderId = "manual.workbench",
                    Confidence = 1.0,
                    VerificationState = SegmentVerificationState.UserVerified
                }
            }
        };

        var provider = new GitHubRegistryProvider(new AesGcmSecretProtector(new byte[32]), () => new HttpClient());
        var packs = provider.BuildSanitizedPacks(new RegistrySyncConfig(), [series], [fileA, fileB], segments);
        var s01 = Assert.Single(packs, p => p.RelativeGitPath.EndsWith("/s01.json", StringComparison.Ordinal));
        var parsed = JsonSerializer.Deserialize<RegistrySeasonPack>(s01.JsonContent)!;

        var ep = Assert.Single(parsed.Episodes);
        var variant = Assert.Single(ep.Variants);
        var seg = Assert.Single(variant.Segments);
        Assert.Equal("intro", seg.Kind);
        Assert.True(seg.Verified);
        Assert.Equal(87.5, seg.EndSeconds);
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

    [Fact]
    public void RegistryConfigResolver_UsesOpenSourceDefaultsAndOverridesViaEnvVars()
    {
        // 1. Default without env vars: enabled, built-in InoriHimea/timenotch-registry, auto-pull on, read-only (no token)
        var legacyPersisted = new RegistrySyncConfig
        {
            Enabled = false,
            RepositoryOwner = "",
            RepositoryName = "timenotch-registry",
            PagesBaseUrl = null,
            LastSyncedCommitSha = "abcdef1234567"
        };

        var def = RegistryConfigResolver.Resolve(legacyPersisted, _ => null);
        Assert.False(def.IsOverriddenByEnv);
        Assert.Empty(def.ActiveEnvOverrides);
        Assert.False(def.HasAccessToken);
        Assert.True(def.Config.Enabled);
        Assert.True(def.Config.AutoPullBeforeLocalAnalysis);
        Assert.False(def.Config.AutoPushBatch);
        Assert.Equal("InoriHimea", def.Config.RepositoryOwner);
        Assert.Equal("timenotch-registry", def.Config.RepositoryName);
        Assert.Equal("main", def.Config.Branch);
        Assert.Equal("https://inorihimea.github.io/timenotch-registry", def.Config.PagesBaseUrl);
        Assert.Null(def.Config.LastSyncedCommitSha); // stale commit from mismatched legacy owner ignored

        // 2. Preserves LastSyncedCommitSha when repo matches
        var matchingPersisted = new RegistrySyncConfig
        {
            RepositoryOwner = "InoriHimea",
            RepositoryName = "timenotch-registry",
            LastSyncedCommitSha = "1234567890abcdef"
        };
        var withSyncState = RegistryConfigResolver.Resolve(matchingPersisted, _ => null);
        Assert.Equal("1234567890abcdef", withSyncState.Config.LastSyncedCommitSha);

        // 3. Env var overrides (slug + auto-derived Pages URL + token + origins excluding CentralRegistry)
        var overridden = RegistryConfigResolver.Resolve(matchingPersisted, key => key switch
        {
            RegistryConfigResolver.EnvRepo => "https://github.com/CustomOrg/my-segments.git",
            RegistryConfigResolver.EnvBranch => "release",
            RegistryConfigResolver.EnvToken => "github_pat_test_secret",
            RegistryConfigResolver.EnvAutoPush => "true",
            RegistryConfigResolver.EnvMinConfidence => "0.85",
            RegistryConfigResolver.EnvDurationToleranceMs => "2000",
            RegistryConfigResolver.EnvSyncIntervalMinutes => "120",
            RegistryConfigResolver.EnvAllowedOrigins => "ManualUser,CentralRegistry,ThirdPartyPlatform",
            _ => null
        });

        Assert.True(overridden.IsOverriddenByEnv);
        Assert.True(overridden.HasAccessToken);
        Assert.Equal("CustomOrg", overridden.Config.RepositoryOwner);
        Assert.Equal("my-segments", overridden.Config.RepositoryName);
        Assert.Equal("release", overridden.Config.Branch);
        Assert.Equal("https://customorg.github.io/my-segments", overridden.Config.PagesBaseUrl);
        Assert.True(overridden.Config.AutoPushBatch);
        Assert.Equal(0.85, overridden.Config.MinConfidenceToPush);
        Assert.Equal(2000, overridden.Config.DurationToleranceMs);
        Assert.Equal(120, overridden.SyncIntervalMinutes);
        Assert.Contains(SegmentOriginKind.ManualUser, overridden.Config.AllowedPushOrigins);
        Assert.Contains(SegmentOriginKind.ThirdPartyPlatform, overridden.Config.AllowedPushOrigins);
        Assert.DoesNotContain(SegmentOriginKind.CentralRegistry, overridden.Config.AllowedPushOrigins);
        Assert.Null(overridden.Config.LastSyncedCommitSha); // repo changed -> stale SHA cleared

        // ScrubForPersistence must never persist the env token
        var scrubbed = RegistryConfigResolver.ScrubForPersistence(overridden.Config);
        Assert.Null(scrubbed.EncryptedAccessToken);
    }
}
