// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Text.RegularExpressions;
using System.Xml.Linq;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;

namespace TimeNotch.Metadata.Nfo;

public sealed class NfoMetadataPlugin : ITimeNotchPlugin
{
    public PluginManifest Manifest { get; } = new()
    {
        Id = "metadata.nfo",
        Name = "TMM / Kodi Standard NFO & Filename Metadata Provider",
        Version = "1.0.0",
        Axes = [PluginExtensionAxis.MetadataProvider],
        Description = "Parses tinyMediaManager and Kodi standard tvshow.nfo / <episode>.nfo XML files (including multi-platform uniqueid tags and in-season specials) with filename regex fallback."
    };

    public void Register(IPluginRegistrar registrar)
    {
        registrar.RegisterMetadataProvider(new NfoMetadataProvider());
        registrar.RegisterMetadataProvider(new FilenameFallbackMetadataProvider());
    }
}

public sealed class NfoMetadataProvider : IMetadataProvider
{
    public string PluginId => "metadata.nfo";
    public int Priority => 10;

    public async Task<MediaSeries?> ResolveSeriesMetadataAsync(
        string seriesDirectoryPath,
        string mountId,
        CancellationToken ct = default)
    {
        var nfoPath = Path.Combine(seriesDirectoryPath, "tvshow.nfo");
        if (!File.Exists(nfoPath))
        {
            nfoPath = Path.Combine(seriesDirectoryPath, "movie.nfo");
            if (!File.Exists(nfoPath))
            {
                return null;
            }
        }

        try
        {
            var xmlText = await File.ReadAllTextAsync(nfoPath, ct);
            var doc = XDocument.Parse(SanitizeXml(xmlText));
            var root = doc.Root;
            if (root is null)
            {
                return null;
            }

            var title = ReadChild(root, "title") ?? Path.GetFileName(seriesDirectoryPath);
            var originalTitle = ReadChild(root, "originaltitle");
            var englishTitle = ReadChild(root, "english_title");
            var year = ParseInt(ReadChild(root, "year")) ?? ExtractYearFromFolderName(Path.GetFileName(seriesDirectoryPath));
            var providerIds = ParseProviderIds(root);

            var genresAndTags = root.Elements("genre")
                .Concat(root.Elements("tag"))
                .Select(e => e.Value.Trim())
                .ToList();

            var isAnime = genresAndTags.Any(g =>
                              g.Contains("anime", StringComparison.OrdinalIgnoreCase) ||
                              g.Contains("動畫", StringComparison.OrdinalIgnoreCase) ||
                              g.Contains("动画", StringComparison.OrdinalIgnoreCase) ||
                              g.Contains("アニメーション", StringComparison.OrdinalIgnoreCase)) ||
                          !string.IsNullOrWhiteSpace(providerIds.MalId) ||
                          !string.IsNullOrWhiteSpace(providerIds.AniDbId) ||
                          !string.IsNullOrWhiteSpace(providerIds.AniListId) ||
                          !string.IsNullOrWhiteSpace(providerIds.BangumiId);

            return new MediaSeries
            {
                Title = title,
                OriginalTitle = originalTitle,
                EnglishTitle = englishTitle,
                Year = year,
                IsAnime = isAnime,
                ProviderIds = providerIds,
                StorageMountId = mountId,
                RootPath = seriesDirectoryPath
            };
        }
        catch
        {
            return null;
        }
    }

    public async Task<MediaFileItem?> ResolveMediaFileMetadataAsync(
        StorageFileEntry file,
        StorageMountConfig mount,
        MediaSeries? parentSeries,
        CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(file.FullPath) ?? mount.LocalMountPath;
        var baseName = Path.GetFileNameWithoutExtension(file.FullPath);
        var episodeNfoPath = Path.Combine(dir, baseName + ".nfo");
        var edlPath = Path.Combine(dir, baseName + ".edl");

        if (!File.Exists(episodeNfoPath))
        {
            return null;
        }

        try
        {
            var xmlText = await File.ReadAllTextAsync(episodeNfoPath, ct);
            var doc = XDocument.Parse(SanitizeXml(xmlText));
            var root = doc.Root;
            if (root is null)
            {
                return null;
            }

            var isMovie = root.Name.LocalName.Equals("movie", StringComparison.OrdinalIgnoreCase);
            var season = ParseInt(ReadChild(root, "season"));
            var episode = ParseInt(ReadChild(root, "episode"));
            var airsBeforeSeason = ParseInt(ReadChild(root, "airsbefore_season")) ?? ParseInt(ReadChild(root, "displayseason"));
            var airsBeforeEpisode = ParseInt(ReadChild(root, "airsbefore_episode")) ?? ParseInt(ReadChild(root, "displayepisode"));

            if (season is null || episode is null)
            {
                var (fnSeason, fnEpisode) = FilenameParser.ParseSeasonEpisode(baseName, dir);
                season ??= fnSeason;
                episode ??= fnEpisode;
            }

            var kind = isMovie
                ? MediaKind.Movie
                : season == 0
                    ? MediaKind.Special
                    : MediaKind.Episode;

            var title = ReadChild(root, "title") ?? baseName;
            var originalTitle = ReadChild(root, "originaltitle");
            var showTitle = ReadChild(root, "showtitle") ?? parentSeries?.Title;
            var providerIds = ParseProviderIds(root);

            return new MediaFileItem
            {
                SeriesId = parentSeries?.SeriesId,
                SeriesTitle = showTitle,
                MediaKind = kind,
                SeasonNumber = season,
                EpisodeNumber = episode,
                AirsBeforeSeason = airsBeforeSeason > 0 ? airsBeforeSeason : null,
                AirsBeforeEpisode = airsBeforeEpisode > 0 ? airsBeforeEpisode : null,
                Title = title,
                OriginalTitle = originalTitle,
                StorageMountId = mount.MountId,
                RelativePath = file.RelativePath,
                CanonicalPath = file.FullPath,
                FileSizeBytes = file.SizeBytes,
                LastWriteUtc = file.LastWriteUtc,
                EpisodeProviderIds = providerIds,
                HasSidecarEdl = File.Exists(edlPath),
                HasSidecarNfo = true
            };
        }
        catch
        {
            return null;
        }
    }

    public static ExternalProviderIds ParseProviderIds(XElement root)
    {
        string? tmdb = ReadChild(root, "tmdbid");
        string? tvdb = ReadChild(root, "tvdbid");
        string? imdb = ReadChild(root, "imdb_id") ?? ReadChild(root, "imdbid");
        string? mal = ReadChild(root, "malid");
        string? anilist = ReadChild(root, "anilistid");
        string? anidb = ReadChild(root, "anidbid");
        string? bangumi = ReadChild(root, "bangumiid") ?? ReadChild(root, "bgmid");
        string? trakt = ReadChild(root, "traktid");
        var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Legacy <id> tag: if starts with tt -> IMDb, otherwise often TVDB on episodes/shows
        var legacyId = ReadChild(root, "id");
        if (!string.IsNullOrWhiteSpace(legacyId))
        {
            if (legacyId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
            {
                imdb ??= legacyId;
            }
            else if (tvdb is null && legacyId.All(char.IsDigit))
            {
                tvdb = legacyId;
            }
        }

        foreach (var uid in root.Elements("uniqueid"))
        {
            var typeAttr = uid.Attribute("type")?.Value?.Trim();
            var val = uid.Value?.Trim();
            if (string.IsNullOrWhiteSpace(typeAttr) || string.IsNullOrWhiteSpace(val))
            {
                continue;
            }

            switch (typeAttr.ToLowerInvariant())
            {
                case "tmdb":
                case "themoviedb":
                    tmdb = val;
                    break;
                case "tvdb":
                case "thetvdb":
                    tvdb = val;
                    break;
                case "imdb":
                    imdb = val;
                    break;
                case "mal":
                case "myanimelist":
                    mal = val;
                    break;
                case "anilist":
                    anilist = val;
                    break;
                case "anidb":
                    anidb = val;
                    break;
                case "bgm":
                case "bangumi":
                    bangumi = val;
                    break;
                case "trakt":
                    trakt = val;
                    break;
                default:
                    extra[typeAttr] = val;
                    break;
            }
        }

        return new ExternalProviderIds
        {
            TmdbId = tmdb,
            TvdbId = tvdb,
            ImdbId = imdb,
            MalId = mal,
            AniListId = anilist,
            AniDbId = anidb,
            BangumiId = bangumi,
            TraktId = trakt,
            Extra = extra
        };
    }

    private static string? ReadChild(XElement root, string localName)
    {
        var val = root.Elements()
            .FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))
            ?.Value
            ?.Trim();
        return string.IsNullOrWhiteSpace(val) ? null : val;
    }

    private static int? ParseInt(string? raw) =>
        int.TryParse(raw, out var n) && n >= 0 ? n : null;

    private static int? ExtractYearFromFolderName(string folderName)
    {
        var m = Regex.Match(folderName, @"\((19\d{2}|20\d{2})\)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var y) ? y : null;
    }

    private static string SanitizeXml(string xml)
    {
        // Strip UTF-8 BOM or stray control chars if present
        return xml.TrimStart('\uFEFF', '\u200B', ' ', '\t', '\r', '\n');
    }
}

public sealed class FilenameFallbackMetadataProvider : IMetadataProvider
{
    public string PluginId => "metadata.filename";
    public int Priority => 100;

    public Task<MediaSeries?> ResolveSeriesMetadataAsync(string seriesDirectoryPath, string mountId, CancellationToken ct = default)
    {
        var dirName = Path.GetFileName(seriesDirectoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(dirName))
        {
            return Task.FromResult<MediaSeries?>(null);
        }

        var yearMatch = Regex.Match(dirName, @"\((19\d{2}|20\d{2})\)");
        int? year = yearMatch.Success && int.TryParse(yearMatch.Groups[1].Value, out var y) ? y : null;
        var cleanTitle = Regex.Replace(dirName, @"\s*\((19\d{2}|20\d{2})\)\s*$", "").Trim();

        return Task.FromResult<MediaSeries?>(new MediaSeries
        {
            Title = string.IsNullOrWhiteSpace(cleanTitle) ? dirName : cleanTitle,
            Year = year,
            IsAnime = true,
            StorageMountId = mountId,
            RootPath = seriesDirectoryPath
        });
    }

    public Task<MediaFileItem?> ResolveMediaFileMetadataAsync(
        StorageFileEntry file,
        StorageMountConfig mount,
        MediaSeries? parentSeries,
        CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(file.FullPath) ?? mount.LocalMountPath;
        var baseName = Path.GetFileNameWithoutExtension(file.FullPath);
        var (season, episode) = FilenameParser.ParseSeasonEpisode(baseName, dir);
        var edlPath = Path.Combine(dir, baseName + ".edl");
        var nfoPath = Path.Combine(dir, baseName + ".nfo");

        var kind = season is null && episode is null
            ? MediaKind.Movie
            : season == 0
                ? MediaKind.Special
                : MediaKind.Episode;

        return Task.FromResult<MediaFileItem?>(new MediaFileItem
        {
            SeriesId = parentSeries?.SeriesId,
            SeriesTitle = parentSeries?.Title,
            MediaKind = kind,
            SeasonNumber = season,
            EpisodeNumber = episode,
            Title = baseName,
            StorageMountId = mount.MountId,
            RelativePath = file.RelativePath,
            CanonicalPath = file.FullPath,
            FileSizeBytes = file.SizeBytes,
            LastWriteUtc = file.LastWriteUtc,
            HasSidecarEdl = File.Exists(edlPath),
            HasSidecarNfo = File.Exists(nfoPath)
        });
    }
}

public static partial class FilenameParser
{
    [GeneratedRegex(@"[Ss](\d{1,3})\s*[Ee](\d{1,4})", RegexOptions.Compiled)]
    private static partial Regex StandardSxxExxRegex();

    [GeneratedRegex(@"(?<=^|\s)-\s*(\d{1,4})(?:\s*v\d+)?(?=\s*(?:[\]\[\(\-]|$))", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex AnimeDashEpisodeRegex();

    [GeneratedRegex(@"\[\s*(\d{1,4})(?:\s*v\d+)?\s*\]", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex AnimeBracketEpisodeRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:[Ee][Pp]?\.?\s*(\d{1,4})(?:\s*v\d+)?|第\s*(\d{1,4})\s*[话話集回])(?=\s*(?:[\]\[\(\-_]|$))", RegexOptions.Compiled)]
    private static partial Regex AnimeExplicitEpisodeRegex();

    [GeneratedRegex(@"Season\s*(\d{1,3})", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SeasonFolderRegex();

    public static (int? Season, int? Episode) ParseSeasonEpisode(string baseFileName, string directoryPath)
    {
        var m = StandardSxxExxRegex().Match(baseFileName);
        if (m.Success)
        {
            return (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        }

        int? folderSeason = null;
        var folderName = Path.GetFileName(directoryPath);
        if (folderName.Equals("Specials", StringComparison.OrdinalIgnoreCase) ||
            folderName.Equals("SP", StringComparison.OrdinalIgnoreCase))
        {
            folderSeason = 0;
        }
        else
        {
            var sm = SeasonFolderRegex().Match(folderName);
            if (sm.Success)
            {
                folderSeason = int.Parse(sm.Groups[1].Value);
            }
        }

        var ep = TryMatchValidEpisode(AnimeDashEpisodeRegex(), baseFileName)
                 ?? TryMatchValidEpisode(AnimeBracketEpisodeRegex(), baseFileName)
                 ?? TryMatchValidEpisode(AnimeExplicitEpisodeRegex(), baseFileName);
        if (ep.HasValue)
        {
            return (folderSeason ?? 1, ep.Value);
        }

        return (folderSeason, null);
    }

    private static int? TryMatchValidEpisode(Regex regex, string input)
    {
        foreach (Match match in regex.Matches(input))
        {
            for (var g = 1; g < match.Groups.Count; g++)
            {
                if (!match.Groups[g].Success)
                {
                    continue;
                }

                if (int.TryParse(match.Groups[g].Value, out var ep) && ep is >= 0 and < 1900)
                {
                    return ep;
                }
            }
        }

        return null;
    }
}
