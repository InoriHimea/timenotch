// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Text.Json;
using System.Text.Json.Serialization;
using TimeNotch.Contracts.Models;
using TimeNotch.Core.Arbitration;
using TimeNotch.Core.Orchestration;

namespace TimeNotch.Core.Benchmark;

public sealed record BenchmarkExpectedSegment(
    SegmentKind Kind,
    double StartSeconds,
    double EndSeconds);

public sealed record BenchmarkCandidateInput(
    SegmentKind Kind,
    double StartSeconds,
    double EndSeconds,
    long DurationMs,
    SegmentOriginKind OriginKind,
    string ProviderId,
    double Confidence = 0.95,
    string? UpstreamReference = null);

public sealed record BenchmarkEpisodeCase(
    string EpisodeKey,
    int SeasonNumber,
    int EpisodeNumber,
    long DurationMs,
    IReadOnlyList<BenchmarkExpectedSegment> Expected,
    IReadOnlyList<BenchmarkCandidateInput> Candidates);

public sealed record BenchmarkSeasonCase(
    string Label,
    MediaKind MediaKind,
    IReadOnlyList<BenchmarkEpisodeCase> Episodes,
    MediaContentProfile? ContentProfile = null);

public sealed record BenchmarkDataset(
    string Name,
    string SchemaVersion,
    DateTimeOffset ExportedAtUtc,
    double BoundaryToleranceSeconds,
    IReadOnlyList<BenchmarkSeasonCase> Seasons);

public sealed record BenchmarkMismatchDetail(
    string SeasonLabel,
    string EpisodeKey,
    SegmentKind Kind,
    string IssueType,
    double? ExpectedStart,
    double? ExpectedEnd,
    double? PredictedStart,
    double? PredictedEnd,
    double? StartErrorSeconds,
    double? EndErrorSeconds,
    string? PredictedProviderId);

public sealed record BenchmarkKindMetrics(
    int ExpectedCount,
    int PredictedCount,
    int TruePositives,
    int FalsePositives,
    int FalseNegatives,
    int WithinToleranceCount,
    double Precision,
    double Recall,
    double F1Score,
    double BoundaryMaeSeconds,
    double BoundaryP95Seconds);

public sealed record BenchmarkEvaluationReport(
    string DatasetName,
    DateTimeOffset EvaluatedAtUtc,
    double ToleranceSeconds,
    int TotalSeasons,
    int TotalEpisodes,
    int TotalExpectedSegments,
    int TotalPredictedSegments,
    int TruePositives,
    int FalsePositives,
    int FalseNegatives,
    int WithinToleranceCount,
    double Precision,
    double Recall,
    double F1Score,
    double WithinToleranceRate,
    double StartMaeSeconds,
    double EndMaeSeconds,
    double BoundaryMaeSeconds,
    double BoundaryP95Seconds,
    double MaxBoundaryErrorSeconds,
    IReadOnlyDictionary<SegmentKind, BenchmarkKindMetrics> ByKind,
    IReadOnlyList<BenchmarkMismatchDetail> Mismatches);

public sealed record BenchmarkProfileComparisonReport(
    string DatasetName,
    BenchmarkEvaluationReport Baseline,
    BenchmarkEvaluationReport Candidate,
    double DeltaF1,
    double DeltaPrecision,
    double DeltaRecall,
    double DeltaWithinToleranceRate,
    double DeltaBoundaryMaeSeconds,
    double DeltaBoundaryP95Seconds,
    IReadOnlyList<BenchmarkMismatchDetail> ResolvedMismatches,
    IReadOnlyList<BenchmarkMismatchDetail> RegressedMismatches);

public static class AccuracyBenchmarkRunner
{
    public const string CurrentSchemaVersion = "1.1";
    public const double DefaultToleranceSeconds = 2.0;

    private static readonly JsonSerializerOptions DatasetJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static BenchmarkDataset ParseDatasetJson(string json)
    {
        var dataset = JsonSerializer.Deserialize<BenchmarkDataset>(json, DatasetJsonOptions);
        return dataset ?? throw new InvalidDataException("Benchmark dataset JSON deserialized to null.");
    }

    /// <summary>
    /// Replays season consensus profiling and ProvenanceArbiter over all episodes in a benchmark dataset,
    /// then scores predicted winners against the golden expected segments.
    /// </summary>
    public static BenchmarkEvaluationReport EvaluateArbitration(
        BenchmarkDataset dataset,
        SegmentGuardrailProfile? guardrailOverride = null)
    {
        ArgumentNullException.ThrowIfNull(dataset);

        var predictions = new Dictionary<string, IReadOnlyList<(BenchmarkExpectedSegment Segment, string? ProviderId)>>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var season in dataset.Seasons)
        {
            var syntheticFiles = new List<MediaFileItem>(season.Episodes.Count);
            var candidatesByFile = new Dictionary<Guid, List<SegmentCandidate>>();
            var existingByFile = new Dictionary<Guid, IReadOnlyList<CanonicalSegment>>();
            var keyByFileId = new Dictionary<Guid, string>();

            foreach (var ep in season.Episodes)
            {
                var fileId = Guid.NewGuid();
                var file = new MediaFileItem
                {
                    MediaFileId = fileId,
                    StorageMountId = "benchmark",
                    Title = $"{season.Label} {ep.EpisodeKey}",
                    RelativePath = $"{season.Label}/{ep.EpisodeKey}.mkv",
                    CanonicalPath = $"/benchmark/{season.Label}/{ep.EpisodeKey}.mkv",
                    MediaKind = season.MediaKind,
                    SeriesTitle = season.Label,
                    SeasonNumber = ep.SeasonNumber,
                    EpisodeNumber = ep.EpisodeNumber,
                    DurationMs = ep.DurationMs
                };

                syntheticFiles.Add(file);
                existingByFile[fileId] = [];
                keyByFileId[fileId] = MakeEpisodeCompositeKey(season.Label, ep.EpisodeKey);

                var fileCandidates = ep.Candidates.Select(c => new SegmentCandidate
                {
                    MediaFileId = fileId,
                    Kind = c.Kind,
                    StartSeconds = c.StartSeconds,
                    EndSeconds = c.EndSeconds,
                    DurationMs = c.DurationMs > 0 ? c.DurationMs : ep.DurationMs,
                    Provenance = new SegmentProvenance
                    {
                        OriginKind = c.OriginKind,
                        ProviderId = c.ProviderId,
                        Confidence = c.Confidence,
                        UpstreamReference = c.UpstreamReference
                    }
                }).ToList();

                candidatesByFile[fileId] = fileCandidates;
            }

            var consensus = TimeNotchEngine.BuildSeasonConsensusProfile(syntheticFiles, existingByFile, candidatesByFile);

            foreach (var file in syntheticFiles)
            {
                var effectiveProfile = guardrailOverride
                    ?? (season.ContentProfile.HasValue ? SegmentGuardrailProfile.For(season.ContentProfile.Value) : null);

                var outcome = ProvenanceArbiter.ArbitrateForFile(
                    file,
                    [],
                    candidatesByFile[file.MediaFileId],
                    new HashSet<SegmentKind>(),
                    seasonConsensus: consensus,
                    guardrailProfile: effectiveProfile);

                predictions[keyByFileId[file.MediaFileId]] = outcome.WinningSegments
                    .Select(s => (new BenchmarkExpectedSegment(s.Kind, s.StartSeconds, s.EndSeconds), (string?)s.Provenance.ProviderId))
                    .ToList();
            }
        }

        return ScorePredictions(dataset, predictions);
    }

    /// <summary>
    /// Compares two guardrail profiles against the same golden dataset, reporting metric deltas and
    /// exact mismatch regressions/resolutions so threshold edits always carry before/after evidence.
    /// </summary>
    public static BenchmarkProfileComparisonReport CompareProfiles(
        BenchmarkDataset dataset,
        SegmentGuardrailProfile baselineProfile,
        SegmentGuardrailProfile candidateProfile)
    {
        var baseline = EvaluateArbitration(dataset, baselineProfile);
        var candidate = EvaluateArbitration(dataset, candidateProfile);

        static string Key(BenchmarkMismatchDetail m) => $"{m.SeasonLabel}::{m.EpisodeKey}::{m.Kind}::{m.IssueType}";

        var baselineKeys = baseline.Mismatches.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidateKeys = candidate.Mismatches.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var resolved = baseline.Mismatches.Where(m => !candidateKeys.Contains(Key(m))).ToList();
        var regressed = candidate.Mismatches.Where(m => !baselineKeys.Contains(Key(m))).ToList();

        return new BenchmarkProfileComparisonReport(
            DatasetName: dataset.Name,
            Baseline: baseline,
            Candidate: candidate,
            DeltaF1: Math.Round(candidate.F1Score - baseline.F1Score, 4),
            DeltaPrecision: Math.Round(candidate.Precision - baseline.Precision, 4),
            DeltaRecall: Math.Round(candidate.Recall - baseline.Recall, 4),
            DeltaWithinToleranceRate: Math.Round(candidate.WithinToleranceRate - baseline.WithinToleranceRate, 4),
            DeltaBoundaryMaeSeconds: Math.Round(candidate.BoundaryMaeSeconds - baseline.BoundaryMaeSeconds, 3),
            DeltaBoundaryP95Seconds: Math.Round(candidate.BoundaryP95Seconds - baseline.BoundaryP95Seconds, 3),
            ResolvedMismatches: resolved,
            RegressedMismatches: regressed);
    }

    public static BenchmarkEvaluationReport EvaluatePredictions(
        BenchmarkDataset dataset,
        IReadOnlyDictionary<string, IReadOnlyList<BenchmarkExpectedSegment>> predictionsByCompositeKey)
    {
        var wrapped = predictionsByCompositeKey.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<(BenchmarkExpectedSegment Segment, string? ProviderId)>)kv.Value
                .Select(s => (s, (string?)null))
                .ToList(),
            StringComparer.OrdinalIgnoreCase);

        return ScorePredictions(dataset, wrapped);
    }

    public static string MakeEpisodeCompositeKey(string seasonLabel, string episodeKey) =>
        $"{seasonLabel}::{episodeKey}";

    private static BenchmarkEvaluationReport ScorePredictions(
        BenchmarkDataset dataset,
        IReadOnlyDictionary<string, IReadOnlyList<(BenchmarkExpectedSegment Segment, string? ProviderId)>> predictions)
    {
        var tolerance = dataset.BoundaryToleranceSeconds > 0 ? dataset.BoundaryToleranceSeconds : DefaultToleranceSeconds;
        var mismatches = new List<BenchmarkMismatchDetail>();

        var startErrors = new List<double>();
        var endErrors = new List<double>();
        var boundaryErrors = new List<double>();

        var kindAccum = new Dictionary<SegmentKind, KindAccumulator>();
        KindAccumulator GetAccum(SegmentKind kind)
        {
            if (!kindAccum.TryGetValue(kind, out var acc))
            {
                acc = new KindAccumulator();
                kindAccum[kind] = acc;
            }
            return acc;
        }

        var totalEpisodes = 0;
        var totalExpected = 0;
        var totalPredicted = 0;
        var totalTp = 0;
        var totalFp = 0;
        var totalFn = 0;
        var totalWithinTol = 0;

        foreach (var season in dataset.Seasons)
        {
            foreach (var ep in season.Episodes)
            {
                totalEpisodes++;
                var compositeKey = MakeEpisodeCompositeKey(season.Label, ep.EpisodeKey);
                var expectedByKind = ep.Expected.ToDictionary(e => e.Kind);
                var predictedList = predictions.TryGetValue(compositeKey, out var list) ? list : [];
                var predictedByKind = predictedList.ToDictionary(p => p.Segment.Kind);

                var allKinds = expectedByKind.Keys.Union(predictedByKind.Keys);
                foreach (var kind in allKinds)
                {
                    var acc = GetAccum(kind);
                    var hasExp = expectedByKind.TryGetValue(kind, out var exp);
                    var hasPred = predictedByKind.TryGetValue(kind, out var pred);

                    if (hasExp)
                    {
                        totalExpected++;
                        acc.ExpectedCount++;
                    }

                    if (hasPred)
                    {
                        totalPredicted++;
                        acc.PredictedCount++;
                    }

                    if (hasExp && hasPred)
                    {
                        totalTp++;
                        acc.TruePositives++;

                        var startErr = Math.Abs(pred.Segment.StartSeconds - exp!.StartSeconds);
                        var endErr = Math.Abs(pred.Segment.EndSeconds - exp.EndSeconds);
                        var avgBoundaryErr = (startErr + endErr) / 2.0;

                        startErrors.Add(startErr);
                        endErrors.Add(endErr);
                        boundaryErrors.Add(startErr);
                        boundaryErrors.Add(endErr);
                        acc.BoundaryErrors.Add(startErr);
                        acc.BoundaryErrors.Add(endErr);

                        if (startErr <= tolerance && endErr <= tolerance)
                        {
                            totalWithinTol++;
                            acc.WithinToleranceCount++;
                        }
                        else
                        {
                            mismatches.Add(new BenchmarkMismatchDetail(
                                season.Label,
                                ep.EpisodeKey,
                                kind,
                                "BoundaryDrift",
                                Math.Round(exp.StartSeconds, 2),
                                Math.Round(exp.EndSeconds, 2),
                                Math.Round(pred.Segment.StartSeconds, 2),
                                Math.Round(pred.Segment.EndSeconds, 2),
                                Math.Round(startErr, 2),
                                Math.Round(endErr, 2),
                                pred.ProviderId));
                        }
                    }
                    else if (hasPred && !hasExp)
                    {
                        totalFp++;
                        acc.FalsePositives++;
                        mismatches.Add(new BenchmarkMismatchDetail(
                            season.Label,
                            ep.EpisodeKey,
                            kind,
                            "FalsePositive",
                            null,
                            null,
                            Math.Round(pred.Segment.StartSeconds, 2),
                            Math.Round(pred.Segment.EndSeconds, 2),
                            null,
                            null,
                            pred.ProviderId));
                    }
                    else if (hasExp && !hasPred)
                    {
                        totalFn++;
                        acc.FalseNegatives++;
                        mismatches.Add(new BenchmarkMismatchDetail(
                            season.Label,
                            ep.EpisodeKey,
                            kind,
                            "FalseNegative",
                            Math.Round(exp!.StartSeconds, 2),
                            Math.Round(exp.EndSeconds, 2),
                            null,
                            null,
                            null,
                            null,
                            null));
                    }
                }
            }
        }

        var (precision, recall, f1) = ComputePrf(totalTp, totalFp, totalFn);
        var byKind = kindAccum.ToDictionary(
            kv => kv.Key,
            kv =>
            {
                var a = kv.Value;
                var (p, r, f) = ComputePrf(a.TruePositives, a.FalsePositives, a.FalseNegatives);
                return new BenchmarkKindMetrics(
                    a.ExpectedCount,
                    a.PredictedCount,
                    a.TruePositives,
                    a.FalsePositives,
                    a.FalseNegatives,
                    a.WithinToleranceCount,
                    Math.Round(p, 4),
                    Math.Round(r, 4),
                    Math.Round(f, 4),
                    Math.Round(Mean(a.BoundaryErrors), 3),
                    Math.Round(Percentile(a.BoundaryErrors, 0.95), 3));
            });

        return new BenchmarkEvaluationReport(
            DatasetName: dataset.Name,
            EvaluatedAtUtc: DateTimeOffset.UtcNow,
            ToleranceSeconds: tolerance,
            TotalSeasons: dataset.Seasons.Count,
            TotalEpisodes: totalEpisodes,
            TotalExpectedSegments: totalExpected,
            TotalPredictedSegments: totalPredicted,
            TruePositives: totalTp,
            FalsePositives: totalFp,
            FalseNegatives: totalFn,
            WithinToleranceCount: totalWithinTol,
            Precision: Math.Round(precision, 4),
            Recall: Math.Round(recall, 4),
            F1Score: Math.Round(f1, 4),
            WithinToleranceRate: totalExpected > 0 ? Math.Round((double)totalWithinTol / totalExpected, 4) : 1.0,
            StartMaeSeconds: Math.Round(Mean(startErrors), 3),
            EndMaeSeconds: Math.Round(Mean(endErrors), 3),
            BoundaryMaeSeconds: Math.Round(Mean(boundaryErrors), 3),
            BoundaryP95Seconds: Math.Round(Percentile(boundaryErrors, 0.95), 3),
            MaxBoundaryErrorSeconds: boundaryErrors.Count > 0 ? Math.Round(boundaryErrors.Max(), 3) : 0.0,
            ByKind: byKind,
            Mismatches: mismatches);
    }

    private static (double Precision, double Recall, double F1) ComputePrf(int tp, int fp, int fn)
    {
        var precision = tp + fp > 0 ? (double)tp / (tp + fp) : 1.0;
        var recall = tp + fn > 0 ? (double)tp / (tp + fn) : 1.0;
        var f1 = precision + recall > 0 ? 2 * precision * recall / (precision + recall) : 0.0;
        return (precision, recall, f1);
    }

    private static double Mean(List<double> values) =>
        values.Count == 0 ? 0.0 : values.Average();

    private static double Percentile(List<double> values, double p)
    {
        if (values.Count == 0)
        {
            return 0.0;
        }

        var sorted = values.OrderBy(v => v).ToArray();
        var index = (int)Math.Ceiling(p * sorted.Length) - 1;
        index = Math.Clamp(index, 0, sorted.Length - 1);
        return sorted[index];
    }

    private sealed class KindAccumulator
    {
        public int ExpectedCount;
        public int PredictedCount;
        public int TruePositives;
        public int FalsePositives;
        public int FalseNegatives;
        public int WithinToleranceCount;
        public List<double> BoundaryErrors { get; } = [];
    }
}
