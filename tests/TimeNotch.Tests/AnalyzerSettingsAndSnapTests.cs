// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using Microsoft.Extensions.Logging.Abstractions;
using TimeNotch.Analyzers.BuiltIn.Analyzers;
using TimeNotch.Analyzers.BuiltIn.FFmpeg;
using TimeNotch.Contracts.Models;
using TimeNotch.Core.Orchestration;
using TimeNotch.Core.PluginHost;
using TimeNotch.Data.Sqlite;
using TimeNotch.Storage.BuiltIn;
using Xunit;

namespace TimeNotch.Tests;

public sealed class AnalyzerSettingsAndSnapTests
{
    [Fact]
    public async Task GlobalAnalyzerSettings_PersistsAndClampsOutOfRangeValues()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tn-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new SqliteDataStoreProvider($"Data Source={Path.Combine(tempDir, "settings.db")}");
            await store.InitializeAsync();
            var registry = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
            var engine = new TimeNotchEngine(registry, store, new BidirectionalPathRemapper(), NullLogger<TimeNotchEngine>.Instance);

            var defaults = await engine.GetGlobalAnalyzerSettingsAsync();
            Assert.True(defaults.EnableChapterAnalyzer);
            Assert.True(defaults.EnableChromaprintAnalyzer);
            Assert.False(defaults.EnableDerivedPreview);
            Assert.True(defaults.EnableBoundarySnapToCut);
            Assert.Equal(3.5, defaults.BoundarySnapSearchRadiusSeconds);

            var saved = await engine.SaveGlobalAnalyzerSettingsAsync(new GlobalAnalyzerSettings
            {
                EnableDerivedPreview = true,
                EnableCommunitySources = false,
                EnableBoundarySnapToCut = true,
                BoundarySnapSearchRadiusSeconds = 999.0, // clamped to 10.0
                SilenceNoiseThresholdDb = -5.0, // clamped to -15.0
                ChromaprintConsensusClusterToleranceSeconds = 0.2, // clamped to 2.0
                DefaultEdlImport = new EdlImportOptions
                {
                    HistoricalStartOffsetSeconds = 2.0,
                    HistoricalEndOffsetSeconds = -3.0,
                    HistoricalTailBufferSeconds = 5.0
                }
            });

            Assert.True(saved.EnableDerivedPreview);
            Assert.False(saved.EnableCommunitySources);
            Assert.Equal(10.0, saved.BoundarySnapSearchRadiusSeconds);
            Assert.Equal(-15.0, saved.SilenceNoiseThresholdDb);
            Assert.Equal(2.0, saved.ChromaprintConsensusClusterToleranceSeconds);

            var reloaded = await engine.GetGlobalAnalyzerSettingsAsync();
            Assert.Equal(saved, reloaded);

            var opts = TimeNotchEngine.BuildAnalyzerOptionsDictionary(reloaded);
            Assert.Equal("true", opts["enableDerivedPreview"]);
            Assert.Equal("true", opts["chromaprint.snapToCut"]);
            Assert.Equal("10", opts["chromaprint.snapRadiusSec"]);
            Assert.Equal("-15", opts["chromaprint.silenceNoiseDb"]);
            Assert.Equal("2", opts["chromaprint.clusterToleranceSec"]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ParseSilenceDetectOutput_ExtractsCompleteAndTrailingSilenceIntervals()
    {
        const string sampleStderr = """
            [silencedetect @ 0x7f] silence_start: 1.250
            [silencedetect @ 0x7f] silence_end: 2.050 | silence_duration: 0.800
            [silencedetect @ 0x7f] silence_start: 5.500
            """;

        var intervals = FFmpegMediaProbeService.ParseSilenceDetectOutput(
            sampleStderr,
            windowOffsetSeconds: 100.0,
            windowDurationSeconds: 7.0);

        Assert.Equal(2, intervals.Count);
        Assert.Equal(101.25, intervals[0].StartSeconds, 3);
        Assert.Equal(102.05, intervals[0].EndSeconds, 3);
        Assert.Equal(0.8, intervals[0].DurationSeconds, 3);

        Assert.Equal(105.5, intervals[1].StartSeconds, 3);
        Assert.Equal(107.0, intervals[1].EndSeconds, 3);
        Assert.Equal(1.5, intervals[1].DurationSeconds, 3);
    }

    [Fact]
    public void SnapBoundaryToCut_PrefersBlackCutWithSilenceCorroboration()
    {
        // Chromaprint says OP starts at 141.2s; real black transition is 140.00-140.40s + silence 139.8-140.3s
        var blacks = new[] { new BlackIntervalInfo(140.0, 140.4, 0.4) };
        var silences = new[] { new SilenceIntervalInfo(139.8, 140.3, 0.5) };

        var startSnap = ChromaprintSeasonAnalyzer.SnapBoundaryToCut(
            rawSeconds: 141.2,
            isStartBoundary: true,
            searchRadiusSeconds: 3.5,
            blacks,
            silences);

        Assert.Equal(140.0, startSnap.SnappedSeconds, 3);
        Assert.Equal(-1.2, startSnap.DeltaSeconds, 3);
        Assert.Equal("black+silence", startSnap.Evidence);

        // End boundary snaps to black End (resumed content first frame)
        var endBlacks = new[] { new BlackIntervalInfo(229.6, 230.0, 0.4) };
        var endSnap = ChromaprintSeasonAnalyzer.SnapBoundaryToCut(
            rawSeconds: 228.9,
            isStartBoundary: false,
            searchRadiusSeconds: 3.5,
            endBlacks,
            []);

        Assert.Equal(230.0, endSnap.SnappedSeconds, 3);
        Assert.Equal("black", endSnap.Evidence);
    }

    [Fact]
    public void SnapBoundaryToCut_FallsBackToSilenceAndIgnoresLongDarkScenes()
    {
        // Long 12s dark scene must be ignored as not a transition cut
        var longDark = new[] { new BlackIntervalInfo(135.0, 147.0, 12.0) };
        var silences = new[] { new SilenceIntervalInfo(139.2, 140.2, 1.0) };

        var snap = ChromaprintSeasonAnalyzer.SnapBoundaryToCut(
            rawSeconds: 141.1,
            isStartBoundary: true,
            searchRadiusSeconds: 3.5,
            longDark,
            silences);

        Assert.Equal("silence", snap.Evidence);
        Assert.Equal(140.05, snap.SnappedSeconds, 3);
    }

    [Fact]
    public void SnapBoundaryToCut_LeavesRawBoundaryUntouchedWhenNoCutExists()
    {
        var snap = ChromaprintSeasonAnalyzer.SnapBoundaryToCut(
            rawSeconds: 140.5,
            isStartBoundary: true,
            searchRadiusSeconds: 3.5,
            [],
            []);

        Assert.Equal(140.5, snap.SnappedSeconds, 3);
        Assert.Equal(0, snap.DeltaSeconds, 3);
        Assert.Equal("none", snap.Evidence);
    }
}
