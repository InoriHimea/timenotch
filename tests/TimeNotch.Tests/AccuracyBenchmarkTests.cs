// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TimeNotch.Contracts.Models;
using TimeNotch.Core.Arbitration;
using TimeNotch.Core.Benchmark;
using TimeNotch.Core.Delivery;
using TimeNotch.Core.Orchestration;
using TimeNotch.Core.PluginHost;
using TimeNotch.Data.Sqlite;
using TimeNotch.Storage.BuiltIn;
using Xunit;

namespace TimeNotch.Tests;

public sealed class AccuracyBenchmarkTests
{
    [Fact]
    public void RegressionGoldenSuite_MeetsZeroFpFnAndSubSecondMae()
    {
        var dataset = BuildRegressionGoldenDataset();
        var report = AccuracyBenchmarkRunner.EvaluateArbitration(dataset);

        Assert.Equal(2, report.TotalSeasons);
        Assert.Equal(10, report.TotalEpisodes);
        Assert.Equal(0, report.FalsePositives);
        Assert.Equal(0, report.FalseNegatives);
        Assert.Equal(1.0, report.Precision);
        Assert.Equal(1.0, report.Recall);
        Assert.Equal(1.0, report.F1Score);
        Assert.Equal(1.0, report.WithinToleranceRate);
        Assert.True(report.BoundaryMaeSeconds <= 0.5, $"Expected Boundary MAE <= 0.5s, got {report.BoundaryMaeSeconds}s");
        Assert.True(report.BoundaryP95Seconds <= 1.0, $"Expected Boundary P95 <= 1.0s, got {report.BoundaryP95Seconds}s");
        Assert.Empty(report.Mismatches);
        Assert.True(report.ByKind.ContainsKey(SegmentKind.Intro));
        Assert.True(report.ByKind.ContainsKey(SegmentKind.Credits));
    }

    [Fact]
    public void EvaluatePredictions_AccuratelyReportsFpFnAndBoundaryDrift()
    {
        var dataset = new BenchmarkDataset(
            Name: "Metric Verification",
            SchemaVersion: AccuracyBenchmarkRunner.CurrentSchemaVersion,
            ExportedAtUtc: DateTimeOffset.UtcNow,
            BoundaryToleranceSeconds: 1.5,
            Seasons:
            [
                new BenchmarkSeasonCase(
                    "MetricShow S01",
                    MediaKind.Episode,
                    [
                        new BenchmarkEpisodeCase(
                            "S01E01",
                            1,
                            1,
                            1_440_000,
                            Expected:
                            [
                                new BenchmarkExpectedSegment(SegmentKind.Intro, 90.0, 180.0),
                                new BenchmarkExpectedSegment(SegmentKind.Credits, 1320.0, 1410.0)
                            ],
                            Candidates: [])
                    ])
            ]);

        var key = AccuracyBenchmarkRunner.MakeEpisodeCompositeKey("MetricShow S01", "S01E01");
        var predictions = new Dictionary<string, IReadOnlyList<BenchmarkExpectedSegment>>
        {
            [key] =
            [
                new BenchmarkExpectedSegment(SegmentKind.Intro, 93.0, 181.0), // Drift: 3s start, 1s end
                new BenchmarkExpectedSegment(SegmentKind.Preview, 1415.0, 1435.0) // FP; Credits is FN
            ]
        };

        var report = AccuracyBenchmarkRunner.EvaluatePredictions(dataset, predictions);

        Assert.Equal(1, report.TruePositives);
        Assert.Equal(1, report.FalsePositives);
        Assert.Equal(1, report.FalseNegatives);
        Assert.Equal(0, report.WithinToleranceCount);
        Assert.Equal(0.5, report.Precision);
        Assert.Equal(0.5, report.Recall);
        Assert.Equal(0.5, report.F1Score);
        Assert.Equal(3.0, report.StartMaeSeconds);
        Assert.Equal(1.0, report.EndMaeSeconds);
        Assert.Equal(2.0, report.BoundaryMaeSeconds);
        Assert.Equal(3.0, report.MaxBoundaryErrorSeconds);
        Assert.Equal(3, report.Mismatches.Count);
        Assert.Contains(report.Mismatches, m => m.IssueType == "BoundaryDrift" && m.Kind == SegmentKind.Intro);
        Assert.Contains(report.Mismatches, m => m.IssueType == "FalsePositive" && m.Kind == SegmentKind.Preview);
        Assert.Contains(report.Mismatches, m => m.IssueType == "FalseNegative" && m.Kind == SegmentKind.Credits);
    }

    [Fact]
    public async Task ExportBenchmarkDatasetAsync_SanitizesPathsAndFiltersVerifiedOnly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tn-bench-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var dataStore = new SqliteDataStoreProvider($"Data Source={Path.Combine(tempDir, "bench.db")}");
            await dataStore.InitializeAsync();
            var registry = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
            var engine = new TimeNotchEngine(registry, dataStore, new BidirectionalPathRemapper(), NullLogger<TimeNotchEngine>.Instance);

            var series = await dataStore.MediaCatalog.UpsertSeriesAsync(new MediaSeries
            {
                Title = "Sensitive/Path\\Anime",
                RootPath = "/mnt/private-nas/anime/secret-folder"
            });

            var verifiedFile = await dataStore.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
            {
                SeriesId = series.SeriesId,
                StorageMountId = "mount-1",
                Title = "S01E01",
                RelativePath = "Season 01/Secret.S01E01.mkv",
                CanonicalPath = "/mnt/private-nas/anime/secret-folder/Season 01/Secret.S01E01.mkv",
                MediaKind = MediaKind.Episode,
                SeriesTitle = series.Title,
                SeasonNumber = 1,
                EpisodeNumber = 1,
                DurationMs = 1_440_000
            });

            var unverifiedFile = await dataStore.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
            {
                SeriesId = series.SeriesId,
                StorageMountId = verifiedFile.StorageMountId,
                Title = "S01E02",
                RelativePath = "Season 01/Secret.S01E02.mkv",
                CanonicalPath = "/mnt/private-nas/anime/secret-folder/Season 01/Secret.S01E02.mkv",
                MediaKind = MediaKind.Episode,
                SeriesTitle = series.Title,
                SeasonNumber = 1,
                EpisodeNumber = 2,
                DurationMs = 1_440_000
            });

            await dataStore.Segments.UpsertCanonicalSegmentAsync(new CanonicalSegment
            {
                MediaFileId = verifiedFile.MediaFileId,
                SeriesId = series.SeriesId,
                Kind = SegmentKind.Intro,
                StartSeconds = 85.0,
                EndSeconds = 175.0,
                DurationMs = 1_440_000,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.ManualUser,
                    ProviderId = "manual.workbench",
                    VerificationState = SegmentVerificationState.UserVerified,
                    Confidence = 1.0
                }
            });

            await dataStore.Segments.SaveCandidatesAsync(verifiedFile.MediaFileId,
            [
                new SegmentCandidate
                {
                    MediaFileId = verifiedFile.MediaFileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 85.4,
                    EndSeconds = 174.8,
                    DurationMs = 1_440_000,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.LocalAnalysis,
                        ProviderId = "analyzer.chromaprint",
                        Confidence = 0.92,
                        UpstreamReference = "/mnt/private-nas/should-never-leak"
                    }
                },
                new SegmentCandidate
                {
                    MediaFileId = verifiedFile.MediaFileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 85.0,
                    EndSeconds = 175.0,
                    DurationMs = 1_440_000,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = SegmentOriginKind.ManualUser,
                        ProviderId = "manual.workbench",
                        Confidence = 1.0
                    }
                }
            ]);

            await dataStore.Segments.UpsertCanonicalSegmentAsync(new CanonicalSegment
            {
                MediaFileId = unverifiedFile.MediaFileId,
                SeriesId = series.SeriesId,
                Kind = SegmentKind.Intro,
                StartSeconds = 90.0,
                EndSeconds = 180.0,
                DurationMs = 1_440_000,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.LocalAnalysis,
                    ProviderId = "analyzer.chromaprint",
                    Confidence = 0.90
                }
            });

            var dataset = await engine.ExportBenchmarkDatasetAsync(verifiedOnly: true);

            Assert.Single(dataset.Seasons);
            var season = dataset.Seasons[0];
            Assert.Single(season.Episodes);
            Assert.Equal("S01E01", season.Episodes[0].EpisodeKey);
            Assert.Single(season.Episodes[0].Candidates); // ManualUser candidate excluded
            Assert.Equal("analyzer.chromaprint", season.Episodes[0].Candidates[0].ProviderId);

            var json = JsonSerializer.Serialize(dataset);
            Assert.DoesNotContain("private-nas", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Secret.S01E01", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("should-never-leak", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("/", season.Label);
            Assert.DoesNotContain("\\", season.Label);

            var report = AccuracyBenchmarkRunner.EvaluateArbitration(dataset);
            Assert.Equal(1.0, report.F1Score);
            Assert.Equal(1.0, report.WithinToleranceRate);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static BenchmarkDataset BuildRegressionGoldenDataset()
    {
        const long dur = 1_470_000; // 24m30s

        // Season A: Drifted legacy .edl season with a no-ED episode (S01E03) and an oversized .edl ED episode (S01E05)
        var seasonAEpisodes = new List<BenchmarkEpisodeCase>();
        for (var ep = 1; ep <= 6; ep++)
        {
            var isNoEd = ep == 3;
            var hasOversizedEdl = ep == 5;

            var expected = new List<BenchmarkExpectedSegment>
            {
                new(SegmentKind.Intro, 140.0, 230.0)
            };
            if (!isNoEd)
            {
                expected.Add(new BenchmarkExpectedSegment(SegmentKind.Credits, 1378.0, 1470.0));
            }

            var cands = new List<BenchmarkCandidateInput>
            {
                // High-confidence Chromaprint Intro (within 0.4s of truth)
                new(SegmentKind.Intro, 140.2, 229.8, dur, SegmentOriginKind.LocalAnalysis, "analyzer.chromaprint", 0.93),
                // Legacy drifted .edl Intro (+5s trim)
                new(SegmentKind.Intro, 145.0, 225.0, dur, SegmentOriginKind.ExternalSeed, "seed.edl", 0.90)
            };

            if (!isNoEd)
            {
                cands.Add(new BenchmarkCandidateInput(SegmentKind.Credits, 1378.4, 1470.0, dur, SegmentOriginKind.LocalAnalysis, "analyzer.chromaprint", 0.91));
                cands.Add(new BenchmarkCandidateInput(
                    SegmentKind.Credits,
                    hasOversizedEdl ? 1290.5 : 1383.0,
                    hasOversizedEdl ? 1470.0 : 1465.0,
                    dur,
                    SegmentOriginKind.ExternalSeed,
                    "seed.edl",
                    0.90));
            }
            else
            {
                // Episode without standalone ED: drifted .edl false positive + single-source community noise
                cands.Add(new BenchmarkCandidateInput(SegmentKind.Credits, 1360.0, 1450.0, dur, SegmentOriginKind.ExternalSeed, "seed.edl", 0.90));
                cands.Add(new BenchmarkCandidateInput(SegmentKind.Credits, 1358.0, 1448.0, dur, SegmentOriginKind.ThirdPartyPlatform, "community.theintrodb", 0.85));
            }

            seasonAEpisodes.Add(new BenchmarkEpisodeCase($"S01E{ep:D2}", 1, ep, dur, expected, cands));
        }

        // Season B: Mixed MKV chapters + Chromaprint fallback + overlapping third-party commercial noise
        var seasonBEpisodes = new List<BenchmarkEpisodeCase>();
        for (var ep = 1; ep <= 4; ep++)
        {
            var chapterMissing = ep == 4;
            var expected = new List<BenchmarkExpectedSegment>
            {
                new(SegmentKind.Intro, 60.0, 150.0),
                new(SegmentKind.Credits, 1350.0, 1440.0)
            };

            var cands = new List<BenchmarkCandidateInput>
            {
                new(SegmentKind.Intro, 65.0, 145.0, dur, SegmentOriginKind.ExternalSeed, "seed.edl", 0.90),
                new(SegmentKind.Credits, 1355.0, 1435.0, dur, SegmentOriginKind.ExternalSeed, "seed.edl", 0.90),
                // Overlapping third-party Commercial noise on Intro
                new(SegmentKind.Commercial, 62.0, 148.0, dur, SegmentOriginKind.ThirdPartyPlatform, "community.introdb", 0.70)
            };

            if (!chapterMissing)
            {
                cands.Add(new BenchmarkCandidateInput(SegmentKind.Intro, 60.0, 150.0, dur, SegmentOriginKind.LocalAnalysis, "analyzer.chapter", 0.98));
                cands.Add(new BenchmarkCandidateInput(SegmentKind.Credits, 1350.0, 1440.0, dur, SegmentOriginKind.LocalAnalysis, "analyzer.chapter", 0.98));
            }
            else
            {
                cands.Add(new BenchmarkCandidateInput(SegmentKind.Intro, 60.3, 149.8, dur, SegmentOriginKind.LocalAnalysis, "analyzer.chromaprint", 0.91));
                cands.Add(new BenchmarkCandidateInput(SegmentKind.Credits, 1350.4, 1440.0, dur, SegmentOriginKind.LocalAnalysis, "analyzer.chromaprint", 0.90));
            }

            seasonBEpisodes.Add(new BenchmarkEpisodeCase($"S02E{ep:D2}", 2, ep, dur, expected, cands));
        }

        return new BenchmarkDataset(
            Name: "TimeNotch Built-In Golden Regression Suite",
            SchemaVersion: AccuracyBenchmarkRunner.CurrentSchemaVersion,
            ExportedAtUtc: DateTimeOffset.UtcNow,
            BoundaryToleranceSeconds: 1.5,
            Seasons:
            [
                new BenchmarkSeasonCase("GoldenDriftedSeason S01", MediaKind.Episode, seasonAEpisodes),
                new BenchmarkSeasonCase("GoldenChapterHybrid S02", MediaKind.Episode, seasonBEpisodes)
            ]);
    }

    [Fact]
    public void ExternalGoldenJsonFixtures_AllPassWithZeroFpFnAndSubSecondMae()
    {
        var fixturesDir = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        Assert.True(Directory.Exists(fixturesDir), $"Expected golden fixtures directory at {fixturesDir}");

        var files = Directory.GetFiles(fixturesDir, "*.golden.json", SearchOption.AllDirectories);
        Assert.NotEmpty(files);

        foreach (var file in files)
        {
            var json = File.ReadAllText(file);
            var dataset = AccuracyBenchmarkRunner.ParseDatasetJson(json);
            var report = AccuracyBenchmarkRunner.EvaluateArbitration(dataset);

            Assert.True(report.TotalEpisodes > 0, $"Fixture {Path.GetFileName(file)} had no episodes.");
            Assert.Equal(0, report.FalsePositives);
            Assert.Equal(0, report.FalseNegatives);
            Assert.Equal(1.0, report.F1Score);
            Assert.Equal(1.0, report.WithinToleranceRate);
            Assert.True(report.BoundaryMaeSeconds <= 0.5, $"Fixture {Path.GetFileName(file)} MAE {report.BoundaryMaeSeconds}s > 0.5s");
        }
    }

    [Fact]
    public void GuardrailProfileResolverAndComparison_QuantifiesBeforeAfterDeltas()
    {
        Assert.Equal(MediaContentProfile.Anime, SegmentGuardrailProfile.Resolve(MediaKind.Episode, 1440).Profile);
        Assert.Equal(MediaContentProfile.Series, SegmentGuardrailProfile.Resolve(MediaKind.Episode, 2820).Profile);
        Assert.Equal(MediaContentProfile.Movie, SegmentGuardrailProfile.Resolve(MediaKind.Movie, 6600).Profile);

        var fixturesDir = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var dataset = AccuracyBenchmarkRunner.ParseDatasetJson(
            File.ReadAllText(Path.Combine(fixturesDir, "realworld-regressions.golden.json")));

        // Force overly tight Anime profile on the Movie season -> misses 8-min movie credits (FN) and misclassifies 40s movie intro
        var movieOnly = dataset with { Seasons = dataset.Seasons.Where(s => s.MediaKind == MediaKind.Movie).ToList() };
        var comparison = AccuracyBenchmarkRunner.CompareProfiles(
            movieOnly,
            baselineProfile: SegmentGuardrailProfile.Anime,
            candidateProfile: SegmentGuardrailProfile.Movie);

        Assert.True(comparison.DeltaF1 > 0, $"Expected Movie profile to improve F1 over Anime on movies (delta={comparison.DeltaF1})");
        Assert.Equal(1.0, comparison.Candidate.F1Score);
        Assert.NotEmpty(comparison.ResolvedMismatches);
        Assert.Empty(comparison.RegressedMismatches);
    }

    [Fact]
    public async Task ReviewQueue_PrioritizesConflictsLowConfidenceAndUncoveredExcludingVerifiedAndTombstoned()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tn-rq-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new SqliteDataStoreProvider($"Data Source={Path.Combine(tempDir, "rq.db")}");
            await store.InitializeAsync();
            var registry = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
            var engine = new TimeNotchEngine(registry, store, new BidirectionalPathRemapper(), NullLogger<TimeNotchEngine>.Instance);

            var series = await store.MediaCatalog.UpsertSeriesAsync(new MediaSeries
            {
                Title = "ReviewQueue Test",
                RootPath = "/media/review-queue"
            });

            MediaFileItem MakeFile(int ep) => new()
            {
                SeriesId = series.SeriesId,
                StorageMountId = "m1",
                Title = $"EP{ep:D2}",
                RelativePath = $"ep{ep:D2}.mkv",
                CanonicalPath = $"/media/ep{ep:D2}.mkv",
                MediaKind = MediaKind.Episode,
                SeriesTitle = series.Title,
                SeasonNumber = 1,
                EpisodeNumber = ep,
                DurationMs = 1440_000
            };

            var fConflict = await store.MediaCatalog.UpsertMediaFileAsync(MakeFile(1));
            var fLowConf = await store.MediaCatalog.UpsertMediaFileAsync(MakeFile(2));
            var fUncovered = await store.MediaCatalog.UpsertMediaFileAsync(MakeFile(3));
            var fVerified = await store.MediaCatalog.UpsertMediaFileAsync(MakeFile(4));
            var fTombstoned = await store.MediaCatalog.UpsertMediaFileAsync(MakeFile(5));

            await store.Segments.UpsertCanonicalSegmentAsync(new CanonicalSegment
            {
                MediaFileId = fConflict.MediaFileId,
                SeriesId = series.SeriesId,
                Kind = SegmentKind.Intro,
                StartSeconds = 60,
                EndSeconds = 150,
                DurationMs = fConflict.DurationMs,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.LocalAnalysis,
                    ProviderId = "analyzer.chromaprint",
                    Confidence = 0.78,
                    VerificationState = SegmentVerificationState.Conflicted
                }
            });

            await store.Segments.UpsertCanonicalSegmentAsync(new CanonicalSegment
            {
                MediaFileId = fLowConf.MediaFileId,
                SeriesId = series.SeriesId,
                Kind = SegmentKind.Credits,
                StartSeconds = 1350,
                EndSeconds = 1440,
                DurationMs = fLowConf.DurationMs,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.LocalAnalysis,
                    ProviderId = "analyzer.keyframe_roll",
                    Confidence = 0.65,
                    VerificationState = SegmentVerificationState.Unverified
                }
            });

            await store.Segments.UpsertCanonicalSegmentAsync(new CanonicalSegment
            {
                MediaFileId = fVerified.MediaFileId,
                SeriesId = series.SeriesId,
                Kind = SegmentKind.Intro,
                StartSeconds = 60,
                EndSeconds = 150,
                DurationMs = fVerified.DurationMs,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.ManualUser,
                    ProviderId = "manual.user",
                    Confidence = 0.50, // even low confidence manual edits are never queued
                    VerificationState = SegmentVerificationState.UserVerified
                }
            });

            await store.Tombstones.UpsertTombstoneAsync(new SegmentTombstone
            {
                MediaFileId = fTombstoned.MediaFileId,
                Kind = SegmentKind.Intro,
                Reason = "No OP on this episode"
            });

            var queue = await engine.GetReviewQueueAsync();
            Assert.Equal(5, queue.TotalFiles);
            Assert.Equal(1, queue.VerifiedFiles);
            Assert.Equal(1, queue.ConflictedCount);
            Assert.Equal(1, queue.LowConfidenceCount);
            Assert.Equal(1, queue.UncoveredCount);
            Assert.Equal(3, queue.Items.Count);
            Assert.Equal("Conflicted", queue.Items[0].Reason);
            Assert.Equal(fConflict.MediaFileId, queue.Items[0].MediaFileId);
            Assert.Equal("LowConfidence", queue.Items[1].Reason);
            Assert.Equal(fLowConf.MediaFileId, queue.Items[1].MediaFileId);
            Assert.Equal("Uncovered", queue.Items[2].Reason);
            Assert.Equal(fUncovered.MediaFileId, queue.Items[2].MediaFileId);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
