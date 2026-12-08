// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Globalization;
using TimeNotch.Analyzers.BuiltIn.FFmpeg;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;

namespace TimeNotch.Analyzers.BuiltIn.Seeds;

/// <summary>
/// Imports existing MPlayer/Kodi sidecar .edl files with inverse-offset normalization and
/// automatic restoration of historical 'duration - 5s' tail-buffer truncations.
/// </summary>
public sealed class EdlSeedImporter(
    FFmpegMediaProbeService? ffmpeg = null,
    IDataStoreProvider? dataStore = null) : ISeedImporter
{
    public EdlSeedImporter()
        : this(null, null)
    {
    }

    public string PluginId => "seed.edl";

    public async Task<IReadOnlyList<SegmentCandidate>> ImportForFileAsync(
        MediaFileItem file,
        EdlImportOptions options,
        CancellationToken ct = default)
    {
        var edlPath = Path.ChangeExtension(file.CanonicalPath, ".edl");
        if (!File.Exists(edlPath))
        {
            return [];
        }

        var effectiveDurationMs = file.DurationMs;
        if (effectiveDurationMs <= 0 && ffmpeg is not null && File.Exists(file.CanonicalPath))
        {
            try
            {
                var probe = await ffmpeg.ProbeDurationAndChaptersAsync(file.CanonicalPath, ct);
                if (probe is { DurationMs: > 0 })
                {
                    effectiveDurationMs = probe.DurationMs;
                    if (dataStore is not null)
                    {
                        await dataStore.MediaCatalog.UpsertMediaFileAsync(file with { DurationMs = effectiveDurationMs }, ct);
                    }
                }
            }
            catch
            {
                // Fallback to unknown-duration heuristic classification below
            }
        }

        var content = await File.ReadAllTextAsync(edlPath, ct);
        return ParseEdlContent(content, file.MediaFileId, effectiveDurationMs, options, Path.GetFileName(edlPath));
    }

    public static IReadOnlyList<SegmentCandidate> ParseEdlContent(
        string edlText,
        Guid mediaFileId,
        long fileDurationMs,
        EdlImportOptions options,
        string? sourceName = null)
    {
        if (string.IsNullOrWhiteSpace(edlText))
        {
            return [];
        }

        var rawEntries = new List<(double Start, double End, int Action)>();
        foreach (var rawLine in edlText.Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
            {
                continue;
            }

            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
            {
                continue;
            }

            if (!double.TryParse(tokens[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var start) ||
                !double.TryParse(tokens[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var end) ||
                end <= start)
            {
                continue;
            }

            var action = tokens.Length >= 3 && int.TryParse(tokens[2], out var act) ? act : 2;
            rawEntries.Add((start, end, action));
        }

        if (rawEntries.Count == 0)
        {
            return [];
        }

        rawEntries.Sort((a, b) => a.Start.CompareTo(b.Start));
        var hasKnownDuration = fileDurationMs > 0;
        var fileDurationSec = hasKnownDuration
            ? fileDurationMs / 1000.0
            : Math.Max(rawEntries.Max(e => e.End) + 5.0, 1440.0);

        var results = new List<SegmentCandidate>(rawEntries.Count);

        for (var idx = 0; idx < rawEntries.Count; idx++)
        {
            var (rawStart, rawEnd, _) = rawEntries[idx];
            if (hasKnownDuration && rawStart >= fileDurationSec - 1.0)
            {
                continue;
            }

            var clampedEnd = hasKnownDuration ? Math.Min(rawEnd, fileDurationSec) : rawEnd;
            if (clampedEnd <= rawStart)
            {
                continue;
            }

            var kind = ClassifyEdlRange(rawStart, clampedEnd, idx, rawEntries, fileDurationSec, hasKnownDuration);

            var normStart = rawStart;
            var normEnd = clampedEnd;
            double? appliedStartInv = null;
            double? appliedEndInv = null;
            var restoredTail = false;

            if (options.InverseOffsetEnabled)
            {
                if (Math.Abs(options.HistoricalStartOffsetSeconds) > 1e-6 && normStart > 0.001)
                {
                    normStart = Math.Max(0.0, normStart - options.HistoricalStartOffsetSeconds);
                    appliedStartInv = -options.HistoricalStartOffsetSeconds;
                }

                if (Math.Abs(options.HistoricalEndOffsetSeconds) > 1e-6)
                {
                    normEnd = Math.Min(fileDurationSec, normEnd - options.HistoricalEndOffsetSeconds);
                    appliedEndInv = -options.HistoricalEndOffsetSeconds;
                }
            }

            // Detect & restore historical `duration - 5s` OutroTailBuffer truncation on Credits/Preview
            if (options.RestoreTailBufferTruncation &&
                fileDurationMs > 0 &&
                (kind == SegmentKind.Credits || kind == SegmentKind.Preview) &&
                options.HistoricalTailBufferSeconds > 0)
            {
                var remainingTail = fileDurationSec - normEnd;
                if (Math.Abs(remainingTail - options.HistoricalTailBufferSeconds) <= options.TailRestoreToleranceSeconds)
                {
                    normEnd = fileDurationSec;
                    restoredTail = true;
                }
            }

            var normSpan = normEnd - normStart;
            if (normSpan <= 0)
            {
                continue;
            }

            // Reject absurdly long fallback Commercial ranges (e.g. corrupt container EOF exported into legacy .edl)
            if (kind == SegmentKind.Commercial)
            {
                var maxCommercialSpan = hasKnownDuration
                    ? Math.Min(300.0, fileDurationSec * 0.25)
                    : 300.0;
                if (normSpan < 3.0 || normSpan > maxCommercialSpan)
                {
                    continue;
                }
            }

            results.Add(new SegmentCandidate
            {
                MediaFileId = mediaFileId,
                Kind = kind,
                StartSeconds = Math.Round(normStart, 3),
                EndSeconds = Math.Round(normEnd, 3),
                DurationMs = fileDurationMs,
                Provenance = new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.ExternalSeed,
                    ProviderId = "seed.edl",
                    Confidence = 0.90,
                    UpstreamReference = sourceName ?? "sidecar.edl",
                    AppliedInverseOffsetStartSec = appliedStartInv,
                    AppliedInverseOffsetEndSec = appliedEndInv,
                    RestoredTailCap = restoredTail
                }
            });
        }

        return results;
    }

    private static SegmentKind ClassifyEdlRange(
        double start,
        double end,
        int index,
        List<(double Start, double End, int Action)> all,
        double durationSec,
        bool hasKnownDuration)
    {
        // When real video duration is unknown (fileDurationMs == 0), never fabricate a tiny duration from
        // a single OP entry (e.g. 92.8–173.3s -> 178s) and misclassify it as mid-roll Commercial.
        if (!hasKnownDuration)
        {
            if (index == 0 && start <= 5.0 && all.Count >= 2 && all[1].Start < 480.0)
            {
                return SegmentKind.Recap;
            }

            if (start < 480.0 && end < 660.0)
            {
                return SegmentKind.Intro;
            }

            if (index > 0 && all[index - 1].Start >= 900.0 && (end - start) <= 60.0)
            {
                return SegmentKind.Preview;
            }

            if (start >= 900.0)
            {
                return SegmentKind.Credits;
            }

            return SegmentKind.Commercial;
        }

        // Early segment followed by another early segment -> first is Recap, second is Intro
        if (index == 0 && start <= 5.0 && all.Count >= 2 && all[1].Start < durationSec * 0.40)
        {
            return SegmentKind.Recap;
        }

        if (start < durationSec * 0.45 && end < durationSec * 0.55)
        {
            return SegmentKind.Intro;
        }

        // Trailing short segment after a late Credits segment -> Preview
        if (index > 0 && all[index - 1].Start >= durationSec * 0.55 && (end - start) <= 60.0 && (durationSec - end) <= 10.0)
        {
            return SegmentKind.Preview;
        }

        if (start >= durationSec * 0.55)
        {
            return SegmentKind.Credits;
        }

        return SegmentKind.Commercial;
    }
}
