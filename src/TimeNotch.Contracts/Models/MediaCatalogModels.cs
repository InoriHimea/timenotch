// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

namespace TimeNotch.Contracts.Models;

public sealed record MediaSeries
{
    public Guid SeriesId { get; init; } = Guid.NewGuid();
    public required string Title { get; init; }
    public string? OriginalTitle { get; init; }
    public string? EnglishTitle { get; init; }
    public int? Year { get; init; }
    public bool IsAnime { get; init; } = true;
    public ExternalProviderIds ProviderIds { get; init; } = new();
    public string? StorageMountId { get; init; }
    public required string RootPath { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record MediaFileItem
{
    public Guid MediaFileId { get; init; } = Guid.NewGuid();
    public Guid? SeriesId { get; init; }
    public string? SeriesTitle { get; init; }
    public MediaKind MediaKind { get; init; } = MediaKind.Episode;
    public int? SeasonNumber { get; init; }
    public int? EpisodeNumber { get; init; }
    public int? AirsBeforeSeason { get; init; }
    public int? AirsBeforeEpisode { get; init; }
    public required string Title { get; init; }
    public string? OriginalTitle { get; init; }
    public required string StorageMountId { get; init; }
    public required string RelativePath { get; init; }
    public required string CanonicalPath { get; init; }
    public long DurationMs { get; init; }
    public long FileSizeBytes { get; init; }
    public DateTimeOffset LastWriteUtc { get; init; } = DateTimeOffset.UtcNow;
    public ExternalProviderIds EpisodeProviderIds { get; init; } = new();
    public bool HasSidecarEdl { get; init; }
    public bool HasSidecarNfo { get; init; }
    public DateTimeOffset? LastAnalyzedUtc { get; init; }

    /// <summary>
    /// Effective season used for season-batch Chromaprint / AniSkip grouping (maps in-season specials via AirsBeforeSeason).
    /// </summary>
    public int? EffectiveSeasonNumber =>
        SeasonNumber is 0 && AirsBeforeSeason is > 0
            ? AirsBeforeSeason
            : SeasonNumber;
}
