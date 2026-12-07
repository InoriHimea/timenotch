// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using Microsoft.Extensions.Logging.Abstractions;
using TimeNotch.Contracts.Models;
using TimeNotch.Core.Orchestration;
using TimeNotch.Core.PluginHost;
using TimeNotch.Data.Sqlite;
using TimeNotch.Storage.BuiltIn;
using Xunit;

namespace TimeNotch.Tests;

public sealed class BatchEditAndAuditTests
{
    [Fact]
    public async Task BatchNudgeAndAdoptProvider_ProtectManualAndWriteAuditHistory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tn-batch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new SqliteDataStoreProvider($"Data Source={Path.Combine(tempDir, "batch.db")}");
            await store.InitializeAsync();
            var registry = new TimeNotchPluginRegistry(NullLogger<TimeNotchPluginRegistry>.Instance);
            var engine = new TimeNotchEngine(registry, store, new BidirectionalPathRemapper(), NullLogger<TimeNotchEngine>.Instance);

            var series = await store.MediaCatalog.UpsertSeriesAsync(new MediaSeries
            {
                Title = "Batch Test Anime",
                RootPath = tempDir
            });

            var autoFile = await store.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
            {
                SeriesId = series.SeriesId,
                StorageMountId = "m1",
                Title = "S01E01",
                RelativePath = "S01E01.mkv",
                CanonicalPath = Path.Combine(tempDir, "S01E01.mkv"),
                MediaKind = MediaKind.Episode,
                SeriesTitle = series.Title,
                SeasonNumber = 1,
                EpisodeNumber = 1,
                DurationMs = 1_440_000
            });

            var manualFile = await store.MediaCatalog.UpsertMediaFileAsync(new MediaFileItem
            {
                SeriesId = series.SeriesId,
                StorageMountId = "m1",
                Title = "S01E02",
                RelativePath = "S01E02.mkv",
                CanonicalPath = Path.Combine(tempDir, "S01E02.mkv"),
                MediaKind = MediaKind.Episode,
                SeriesTitle = series.Title,
                SeasonNumber = 1,
                EpisodeNumber = 2,
                DurationMs = 1_440_000
            });

            await store.Segments.UpsertCanonicalSegmentAsync(new CanonicalSegment
            {
                MediaFileId = autoFile.MediaFileId,
                SeriesId = series.SeriesId,
                Kind = SegmentKind.Intro,
                StartSeconds = 90.0,
                EndSeconds = 180.0,
                DurationMs = autoFile.DurationMs,
                Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.LocalAnalysis, ProviderId = "analyzer.chromaprint", Confidence = 0.9 }
            });

            await engine.SaveManualSegmentAsync(manualFile.MediaFileId, SegmentKind.Intro, 95.0, 185.0);

            await store.Segments.SaveCandidatesAsync(autoFile.MediaFileId,
            [
                new SegmentCandidate
                {
                    MediaFileId = autoFile.MediaFileId,
                    Kind = SegmentKind.Intro,
                    StartSeconds = 88.0,
                    EndSeconds = 178.0,
                    DurationMs = autoFile.DurationMs,
                    Provenance = new SegmentProvenance { OriginKind = SegmentOriginKind.LocalAnalysis, ProviderId = "analyzer.chapter", Confidence = 0.98 }
                }
            ]);

            // 1. Batch nudge (+1.5s start, -0.5s end), default overwriteManual=false protects manualFile
            var nudgeRes = await engine.BatchNudgeSegmentsAsync(
                [autoFile.MediaFileId, manualFile.MediaFileId],
                SegmentKind.Intro,
                startDeltaSeconds: 1.5,
                endDeltaSeconds: -0.5,
                overwriteManual: false,
                projectAfter: false);

            Assert.Equal(1, nudgeRes.SegmentsUpdated);
            Assert.Equal(1, nudgeRes.SkippedProtected);

            var autoSeg = (await store.Segments.GetSegmentsForFileAsync(autoFile.MediaFileId)).Single();
            Assert.Equal(91.5, autoSeg.StartSeconds, 3);
            Assert.Equal(179.5, autoSeg.EndSeconds, 3);

            var manualSeg = (await store.Segments.GetSegmentsForFileAsync(manualFile.MediaFileId)).Single();
            Assert.Equal(95.0, manualSeg.StartSeconds, 3); // untouched!

            // 2. Batch adopt provider 'analyzer.chapter'
            var adoptRes = await engine.BatchAdoptProviderAsync(
                [autoFile.MediaFileId, manualFile.MediaFileId],
                SegmentKind.Intro,
                "analyzer.chapter",
                overwriteManual: false,
                lockAsVerified: true,
                projectAfter: false);

            Assert.Equal(1, adoptRes.SegmentsUpdated);
            Assert.Equal(1, adoptRes.SkippedProtected);

            var adoptedSeg = (await store.Segments.GetSegmentsForFileAsync(autoFile.MediaFileId)).Single();
            Assert.Equal(88.0, adoptedSeg.StartSeconds, 3);
            Assert.Equal(178.0, adoptedSeg.EndSeconds, 3);
            Assert.Equal("analyzer.chapter", adoptedSeg.Provenance.ProviderId);
            Assert.Equal(SegmentVerificationState.UserVerified, adoptedSeg.Provenance.VerificationState);

            // 3. Audit history recorded for both files
            var autoHistory = await engine.GetFileAuditHistoryAsync(autoFile.MediaFileId);
            Assert.Equal(2, autoHistory.Count);
            Assert.Equal("BatchAdoptProvider", autoHistory[0].Action);
            Assert.Equal("BatchNudge", autoHistory[1].Action);

            var manualHistory = await engine.GetFileAuditHistoryAsync(manualFile.MediaFileId);
            Assert.Single(manualHistory);
            Assert.Equal("ManualCreate", manualHistory[0].Action);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
