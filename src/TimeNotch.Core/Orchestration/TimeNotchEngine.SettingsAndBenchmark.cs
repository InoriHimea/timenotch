// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Text.Json;
using Microsoft.Extensions.Logging;
using TimeNotch.Contracts.Models;
using TimeNotch.Core.Arbitration;
using TimeNotch.Core.Benchmark;
using TimeNotch.Core.Delivery;

namespace TimeNotch.Core.Orchestration;

public sealed record ReviewQueueItem(
    Guid MediaFileId,
    Guid? SeriesId,
    string SeriesTitle,
    string EpisodeLabel,
    int? SeasonNumber,
    int? EpisodeNumber,
    long DurationMs,
    string Reason,
    SegmentKind? Kind,
    double? StartSeconds,
    double? EndSeconds,
    double? Confidence,
    string? ProviderId,
    SegmentOriginKind? OriginKind,
    SegmentVerificationState? VerificationState,
    int SegmentCount);

public sealed record ReviewQueueResponse(
    int TotalFiles,
    int VerifiedFiles,
    int ConflictedCount,
    int LowConfidenceCount,
    int UncoveredCount,
    IReadOnlyList<ReviewQueueItem> Items);

public sealed partial class TimeNotchEngine
{
    public async Task<ConnectorDeliveryPolicy> GetGlobalDeliveryPolicyAsync(CancellationToken ct = default)
    {
        var raw = await dataStore.Settings.GetKeyValueAsync(DeliveryPolicyResolver.GlobalPolicySettingKey, ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new ConnectorDeliveryPolicy();
        }

        try
        {
            return JsonSerializer.Deserialize<ConnectorDeliveryPolicy>(raw, PolicyJsonOptions)
                   ?? new ConnectorDeliveryPolicy();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to deserialize global delivery policy; falling back to defaults.");
            return new ConnectorDeliveryPolicy();
        }
    }

    public async Task<ConnectorDeliveryPolicy> SaveGlobalDeliveryPolicyAsync(
        ConnectorDeliveryPolicy policy,
        CancellationToken ct = default)
    {
        var normalized = policy with { OverrideGlobalPolicy = null };
        var json = JsonSerializer.Serialize(normalized, PolicyJsonOptions);
        await dataStore.Settings.SetKeyValueAsync(DeliveryPolicyResolver.GlobalPolicySettingKey, json, ct);
        return normalized;
    }

    public async Task<GlobalAnalyzerSettings> GetGlobalAnalyzerSettingsAsync(CancellationToken ct = default)
    {
        var raw = await dataStore.Settings.GetKeyValueAsync(GlobalAnalyzerSettings.SettingsKey, ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new GlobalAnalyzerSettings();
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<GlobalAnalyzerSettings>(raw, PolicyJsonOptions)
                         ?? new GlobalAnalyzerSettings();
            return NormalizeAnalyzerSettings(parsed);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to deserialize global analyzer settings; falling back to defaults.");
            return new GlobalAnalyzerSettings();
        }
    }

    public async Task<GlobalAnalyzerSettings> SaveGlobalAnalyzerSettingsAsync(
        GlobalAnalyzerSettings settings,
        CancellationToken ct = default)
    {
        var normalized = NormalizeAnalyzerSettings(settings ?? new GlobalAnalyzerSettings());
        var json = JsonSerializer.Serialize(normalized, PolicyJsonOptions);
        await dataStore.Settings.SetKeyValueAsync(GlobalAnalyzerSettings.SettingsKey, json, ct);
        return normalized;
    }

    public static GlobalAnalyzerSettings NormalizeAnalyzerSettings(GlobalAnalyzerSettings s)
    {
        var edl = s.DefaultEdlImport ?? new EdlImportOptions();
        return s with
        {
            ChromaprintConsensusClusterToleranceSeconds = Math.Clamp(s.ChromaprintConsensusClusterToleranceSeconds, 2.0, 60.0),
            ChromaprintEofSnapWindowSeconds = Math.Clamp(s.ChromaprintEofSnapWindowSeconds, 0.0, 15.0),
            BoundarySnapSearchRadiusSeconds = Math.Clamp(s.BoundarySnapSearchRadiusSeconds, 0.5, 10.0),
            SilenceNoiseThresholdDb = Math.Clamp(s.SilenceNoiseThresholdDb, -70.0, -15.0),
            SilenceMinDurationSeconds = Math.Clamp(s.SilenceMinDurationSeconds, 0.05, 3.0),
            BlackDetectMinDurationSeconds = Math.Clamp(s.BlackDetectMinDurationSeconds, 0.04, 2.0),
            DefaultEdlImport = edl with
            {
                HistoricalStartOffsetSeconds = Math.Clamp(edl.HistoricalStartOffsetSeconds, -30.0, 30.0),
                HistoricalEndOffsetSeconds = Math.Clamp(edl.HistoricalEndOffsetSeconds, -30.0, 30.0),
                HistoricalTailBufferSeconds = Math.Clamp(edl.HistoricalTailBufferSeconds, 0.0, 30.0),
                TailRestoreToleranceSeconds = Math.Clamp(edl.TailRestoreToleranceSeconds, 0.1, 5.0)
            }
        };
    }

    public static Dictionary<string, string> BuildAnalyzerOptionsDictionary(GlobalAnalyzerSettings s) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["enableDerivedPreview"] = s.EnableDerivedPreview ? "true" : "false",
            ["chromaprint.clusterToleranceSec"] = s.ChromaprintConsensusClusterToleranceSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            ["chromaprint.eofSnapWindowSec"] = s.ChromaprintEofSnapWindowSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            ["chromaprint.snapToCut"] = s.EnableBoundarySnapToCut ? "true" : "false",
            ["chromaprint.snapRadiusSec"] = s.BoundarySnapSearchRadiusSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            ["chromaprint.silenceNoiseDb"] = s.SilenceNoiseThresholdDb.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            ["chromaprint.silenceMinDurSec"] = s.SilenceMinDurationSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            ["chromaprint.blackMinDurSec"] = s.BlackDetectMinDurationSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
        };

    private static bool IsAnalyzerEnabled(string pluginId, GlobalAnalyzerSettings settings) =>
        pluginId.ToLowerInvariant() switch
        {
            "analyzer.chapter" => settings.EnableChapterAnalyzer,
            "analyzer.chromaprint" => settings.EnableChromaprintAnalyzer,
            "analyzer.keyframe" => settings.EnableKeyframeCreditsAnalyzer,
            "analyzer.subtitle_cjk" => settings.EnableSubtitleCueAnalyzer,
            "analyzer.derived_preview" => settings.EnableDerivedPreview,
            _ => true
        };


    /// <summary>
    /// Exports a privacy-sanitized golden benchmark dataset from the local database.
    /// Strips all file paths, mount IDs, upstream URLs, and secrets; keeps only SxxExx keys, durations,
    /// canonical ground-truth segments, and anonymized candidate provenance for regression evaluation.
    /// </summary>
    public async Task<BenchmarkDataset> ExportBenchmarkDatasetAsync(
        Guid? seriesId = null,
        bool verifiedOnly = true,
        bool includeCandidates = true,
        double toleranceSeconds = AccuracyBenchmarkRunner.DefaultToleranceSeconds,
        CancellationToken ct = default)
    {
        var files = await dataStore.MediaCatalog.ListMediaFilesAsync(seriesId, null, ct);
        var seriesById = (await dataStore.MediaCatalog.ListSeriesAsync(ct)).ToDictionary(s => s.SeriesId);

        var seasons = new List<BenchmarkSeasonCase>();
        var seriesOrdinal = 0;

        var groups = files
            .OrderBy(f => f.SeriesId)
            .ThenBy(f => f.SeasonNumber ?? 0)
            .ThenBy(f => f.EpisodeNumber ?? 0)
            .GroupBy(f => (f.SeriesId, Season: f.SeasonNumber ?? 0));

        foreach (var group in groups)
        {
            var episodeCases = new List<BenchmarkEpisodeCase>();
            var hasVerifiedInSeason = false;

            foreach (var file in group)
            {
                var segments = await dataStore.Segments.GetSegmentsForFileAsync(file.MediaFileId, ct);
                var isVerifiedEpisode = segments.Any(s =>
                    s.Provenance.OriginKind == SegmentOriginKind.ManualUser ||
                    s.Provenance.VerificationState == SegmentVerificationState.UserVerified);

                if (isVerifiedEpisode)
                {
                    hasVerifiedInSeason = true;
                }

                if (verifiedOnly && !isVerifiedEpisode)
                {
                    continue;
                }

                var expected = segments
                    .OrderBy(s => s.Kind)
                    .Select(s => new BenchmarkExpectedSegment(
                        s.Kind,
                        Math.Round(s.StartSeconds, 3),
                        Math.Round(s.EndSeconds, 3)))
                    .ToList();

                var candInputs = new List<BenchmarkCandidateInput>();
                if (includeCandidates)
                {
                    var cands = await dataStore.Segments.GetCandidatesForFileAsync(file.MediaFileId, ct);
                    foreach (var c in cands)
                    {
                        // Exclude manual user entries from automated candidate replay so benchmark tests automation
                        if (c.Provenance.OriginKind == SegmentOriginKind.ManualUser)
                        {
                            continue;
                        }

                        candInputs.Add(new BenchmarkCandidateInput(
                            c.Kind,
                            Math.Round(c.StartSeconds, 3),
                            Math.Round(c.EndSeconds, 3),
                            c.DurationMs > 0 ? c.DurationMs : file.DurationMs,
                            c.Provenance.OriginKind,
                            c.Provenance.ProviderId,
                            Math.Round(c.Provenance.Confidence, 4),
                            SanitizeUpstreamReference(c.Provenance.UpstreamReference)));
                    }
                }

                var epKey = file.MediaKind == MediaKind.Movie
                    ? "MOVIE"
                    : $"S{(file.SeasonNumber ?? 0):D2}E{(file.EpisodeNumber ?? 0):D2}";

                episodeCases.Add(new BenchmarkEpisodeCase(
                    epKey,
                    file.SeasonNumber ?? 0,
                    file.EpisodeNumber ?? 0,
                    file.DurationMs,
                    expected,
                    candInputs));
            }

            if (episodeCases.Count == 0 || (verifiedOnly && !hasVerifiedInSeason))
            {
                continue;
            }

            seriesOrdinal++;
            var firstFile = group.First();
            var label = group.Key.SeriesId.HasValue && seriesById.TryGetValue(group.Key.SeriesId.Value, out var series)
                ? $"{SanitizeBenchmarkLabel(series.Title, seriesOrdinal)} S{group.Key.Season:D2}"
                : $"Series-{seriesOrdinal:D2} S{group.Key.Season:D2}";
            var avgDurationSec = episodeCases.Where(e => e.DurationMs > 0).Select(e => e.DurationMs / 1000.0).DefaultIfEmpty(0).Average();
            var contentProfile = SegmentGuardrailProfile.Resolve(firstFile.MediaKind, avgDurationSec).Profile;

            seasons.Add(new BenchmarkSeasonCase(
                label,
                firstFile.MediaKind,
                episodeCases,
                contentProfile));
        }

        return new BenchmarkDataset(
            Name: seriesId.HasValue ? $"TimeNotch Export ({seasons.FirstOrDefault()?.Label ?? "Series"})" : "TimeNotch Golden Snapshot",
            SchemaVersion: AccuracyBenchmarkRunner.CurrentSchemaVersion,
            ExportedAtUtc: DateTimeOffset.UtcNow,
            BoundaryToleranceSeconds: toleranceSeconds > 0 ? toleranceSeconds : AccuracyBenchmarkRunner.DefaultToleranceSeconds,
            Seasons: seasons);
    }

    /// <summary>
    /// Builds a prioritized "Review Queue" inbox surfacing conflicted segments, low-confidence automated segments,
    /// and uncovered files so manual reviews directly improve library coverage and feed golden benchmark exports.
    /// </summary>
    public async Task<ReviewQueueResponse> GetReviewQueueAsync(
        double lowConfidenceThreshold = 0.85,
        int limit = 100,
        string? reasonFilter = null,
        CancellationToken ct = default)
    {
        var files = await dataStore.MediaCatalog.ListMediaFilesAsync(ct: ct);
        var seriesById = (await dataStore.MediaCatalog.ListSeriesAsync(ct)).ToDictionary(s => s.SeriesId);
        var allSegments = await dataStore.Segments.ListSegmentsAsync(ct: ct);
        var allTombstones = await dataStore.Tombstones.ListTombstonesAsync(ct: ct);

        var segmentsByFile = allSegments.GroupBy(s => s.MediaFileId).ToDictionary(g => g.Key, g => g.ToList());
        var tombstonedFiles = allTombstones.Select(t => t.MediaFileId).ToHashSet();

        var conflicted = new List<ReviewQueueItem>();
        var lowConfidence = new List<ReviewQueueItem>();
        var uncovered = new List<ReviewQueueItem>();
        var verifiedFiles = 0;

        foreach (var file in files)
        {
            var segs = segmentsByFile.TryGetValue(file.MediaFileId, out var list) ? list : [];
            if (segs.Any(s => s.Provenance.OriginKind == SegmentOriginKind.ManualUser ||
                              s.Provenance.VerificationState == SegmentVerificationState.UserVerified))
            {
                verifiedFiles++;
            }

            var seriesTitle = file.SeriesId.HasValue && seriesById.TryGetValue(file.SeriesId.Value, out var sInfo)
                ? sInfo.Title
                : (file.SeriesTitle ?? file.Title);
            var epLabel = file.MediaKind == MediaKind.Movie
                ? "电影"
                : $"S{(file.SeasonNumber ?? 0):D2}E{(file.EpisodeNumber ?? 0):D2}";

            foreach (var seg in segs)
            {
                if (seg.Provenance.OriginKind == SegmentOriginKind.ManualUser ||
                    seg.Provenance.VerificationState == SegmentVerificationState.UserVerified)
                {
                    continue;
                }

                if (seg.Provenance.VerificationState == SegmentVerificationState.Conflicted)
                {
                    conflicted.Add(new ReviewQueueItem(
                        file.MediaFileId,
                        file.SeriesId,
                        seriesTitle,
                        epLabel,
                        file.SeasonNumber,
                        file.EpisodeNumber,
                        file.DurationMs,
                        "Conflicted",
                        seg.Kind,
                        seg.StartSeconds,
                        seg.EndSeconds,
                        seg.Provenance.Confidence,
                        seg.Provenance.ProviderId,
                        seg.Provenance.OriginKind,
                        seg.Provenance.VerificationState,
                        segs.Count));
                }
                else if (seg.Provenance.Confidence < lowConfidenceThreshold)
                {
                    lowConfidence.Add(new ReviewQueueItem(
                        file.MediaFileId,
                        file.SeriesId,
                        seriesTitle,
                        epLabel,
                        file.SeasonNumber,
                        file.EpisodeNumber,
                        file.DurationMs,
                        "LowConfidence",
                        seg.Kind,
                        seg.StartSeconds,
                        seg.EndSeconds,
                        seg.Provenance.Confidence,
                        seg.Provenance.ProviderId,
                        seg.Provenance.OriginKind,
                        seg.Provenance.VerificationState,
                        segs.Count));
                }
            }

            if (segs.Count == 0 && !tombstonedFiles.Contains(file.MediaFileId))
            {
                uncovered.Add(new ReviewQueueItem(
                    file.MediaFileId,
                    file.SeriesId,
                    seriesTitle,
                    epLabel,
                    file.SeasonNumber,
                    file.EpisodeNumber,
                    file.DurationMs,
                    "Uncovered",
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    0));
            }
        }

        conflicted = [.. conflicted.OrderBy(i => i.Confidence ?? 0).ThenBy(i => i.SeriesTitle).ThenBy(i => i.SeasonNumber).ThenBy(i => i.EpisodeNumber)];
        lowConfidence = [.. lowConfidence.OrderBy(i => i.Confidence ?? 0).ThenBy(i => i.SeriesTitle).ThenBy(i => i.SeasonNumber).ThenBy(i => i.EpisodeNumber)];
        uncovered = [.. uncovered.OrderBy(i => i.SeriesTitle).ThenBy(i => i.SeasonNumber).ThenBy(i => i.EpisodeNumber)];

        IEnumerable<ReviewQueueItem> merged = reasonFilter?.Trim().ToLowerInvariant() switch
        {
            "conflicted" => conflicted,
            "lowconfidence" => lowConfidence,
            "uncovered" => uncovered,
            _ => conflicted.Concat(lowConfidence).Concat(uncovered)
        };

        var capped = merged.Take(Math.Clamp(limit, 1, 500)).ToList();

        return new ReviewQueueResponse(
            TotalFiles: files.Count,
            VerifiedFiles: verifiedFiles,
            ConflictedCount: conflicted.Count,
            LowConfidenceCount: lowConfidence.Count,
            UncoveredCount: uncovered.Count,
            Items: capped);
    }

    private static string? SanitizeUpstreamReference(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        // Strip anything resembling a filesystem path, URI, or credential while keeping safe tags like "snap:black+silence"
        if (raw.Contains("://", StringComparison.Ordinal) ||
            raw.Contains('\\') ||
            raw.Contains('/') ||
            raw.Length > 120)
        {
            return null;
        }

        return raw.Trim();
    }

    private static string SanitizeBenchmarkLabel(string? rawTitle, int ordinal)
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return $"Series-{ordinal:D2}";
        }

        // Strip any accidental path separators so local filesystem layout never leaks into exported snapshots
        var clean = rawTitle.Replace('\\', ' ').Replace('/', ' ').Trim();
        return string.IsNullOrWhiteSpace(clean) ? $"Series-{ordinal:D2}" : clean;
    }

}
