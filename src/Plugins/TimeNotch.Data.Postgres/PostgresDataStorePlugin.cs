// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TimeNotch.Contracts.Models;
using TimeNotch.Contracts.Spi;

namespace TimeNotch.Data.Postgres;

public sealed class PostgresDataStorePlugin(string connectionString, string? schema = null) : ITimeNotchPlugin
{
    public PostgresDataStorePlugin()
        : this(
            Environment.GetEnvironmentVariable("TIMENOTCH_POSTGRES_CONNECTION")
            ?? Environment.GetEnvironmentVariable("TIMENOTCH_CONNECTION_STRING")
            ?? "Host=localhost;Port=5432;Database=timenotch;Username=timenotch;Password=timenotch",
            Environment.GetEnvironmentVariable("TIMENOTCH_POSTGRES_SCHEMA"))
    {
    }

    public PluginManifest Manifest { get; } = new()
    {
        Id = "datastore.postgres",
        Name = "PostgreSQL Data Store (Npgsql)",
        Version = "1.0.0",
        Axes = [PluginExtensionAxis.DataStore],
        Description = "PostgreSQL EF Core (Npgsql) data store plugin with JSONB metadata columns and retry-on-failure for shared PostgreSQL 15/16/17 instances."
    };

    public void Register(IPluginRegistrar registrar)
    {
        registrar.RegisterDataStoreProvider(new PostgresDataStoreProvider(connectionString, schema));
    }
}

internal sealed class PgSeriesEntity
{
    public Guid SeriesId { get; set; }
    public string Title { get; set; } = "";
    public string? OriginalTitle { get; set; }
    public string? EnglishTitle { get; set; }
    public int? Year { get; set; }
    public bool IsAnime { get; set; }
    public string? StorageMountId { get; set; }
    public string RootPath { get; set; } = "";
    public string ProviderIdsJson { get; set; } = "{}";
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class PgMediaFileEntity
{
    public Guid MediaFileId { get; set; }
    public Guid? SeriesId { get; set; }
    public string? SeriesTitle { get; set; }
    public MediaKind MediaKind { get; set; }
    public int? SeasonNumber { get; set; }
    public int? EpisodeNumber { get; set; }
    public int? AirsBeforeSeason { get; set; }
    public int? AirsBeforeEpisode { get; set; }
    public string Title { get; set; } = "";
    public string? OriginalTitle { get; set; }
    public string StorageMountId { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public string CanonicalPath { get; set; } = "";
    public long DurationMs { get; set; }
    public long FileSizeBytes { get; set; }
    public DateTimeOffset LastWriteUtc { get; set; }
    public string EpisodeProviderIdsJson { get; set; } = "{}";
    public bool HasSidecarEdl { get; set; }
    public bool HasSidecarNfo { get; set; }
    public DateTimeOffset? LastAnalyzedUtc { get; set; }
}

internal sealed class PgCanonicalSegmentEntity
{
    public Guid SegmentId { get; set; }
    public Guid MediaFileId { get; set; }
    public Guid? SeriesId { get; set; }
    public SegmentKind Kind { get; set; }
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
    public long DurationMs { get; set; }
    public string? AudioSignatureHash { get; set; }
    public SegmentOriginKind OriginKind { get; set; }
    public string ProviderId { get; set; } = "";
    public double Confidence { get; set; }
    public SegmentVerificationState VerificationState { get; set; }
    public string ProvenanceJson { get; set; } = "{}";
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class PgSegmentCandidateEntity
{
    public Guid CandidateId { get; set; }
    public Guid MediaFileId { get; set; }
    public SegmentKind Kind { get; set; }
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
    public long DurationMs { get; set; }
    public string ProvenanceJson { get; set; } = "{}";
}

internal sealed class PgTombstoneEntity
{
    public Guid TombstoneId { get; set; }
    public Guid MediaFileId { get; set; }
    public SegmentKind Kind { get; set; }
    public string Reason { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedAtUtc { get; set; }
}

internal sealed class PgProjectionJournalEntity
{
    public Guid JournalId { get; set; }
    public string ConnectorId { get; set; } = "";
    public Guid MediaFileId { get; set; }
    public string? TargetItemId { get; set; }
    public string? TargetFileId { get; set; }
    public SegmentKind Kind { get; set; }
    public string ProjectedKind { get; set; } = "";
    public double ProjectedStartSeconds { get; set; }
    public double ProjectedEndSeconds { get; set; }
    public string PayloadHash { get; set; } = "";
    public ProjectionStatus Status { get; set; }
    public string? LastError { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset ProjectedAtUtc { get; set; }
}

internal sealed class PgKeyValueSettingEntity
{
    public string Key { get; set; } = "";
    public string ValueJson { get; set; } = "";
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class PgAudioFingerprintCacheEntity
{
    public Guid MediaFileId { get; set; }
    public string WindowKey { get; set; } = "";
    public long FileSizeBytes { get; set; }
    public long LastWriteUtcTicks { get; set; }
    public double WindowStartSeconds { get; set; }
    public double WindowDurationSeconds { get; set; }
    public byte[] PointsBlob { get; set; } = [];
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class TimeNotchPostgresDbContext(
    DbContextOptions<TimeNotchPostgresDbContext> options,
    string schema) : DbContext(options)
{
    public DbSet<PgSeriesEntity> Series => Set<PgSeriesEntity>();
    public DbSet<PgMediaFileEntity> MediaFiles => Set<PgMediaFileEntity>();
    public DbSet<PgCanonicalSegmentEntity> CanonicalSegments => Set<PgCanonicalSegmentEntity>();
    public DbSet<PgSegmentCandidateEntity> Candidates => Set<PgSegmentCandidateEntity>();
    public DbSet<PgTombstoneEntity> Tombstones => Set<PgTombstoneEntity>();
    public DbSet<PgProjectionJournalEntity> ProjectionJournals => Set<PgProjectionJournalEntity>();
    public DbSet<PgKeyValueSettingEntity> Settings => Set<PgKeyValueSettingEntity>();
    public DbSet<PgAudioFingerprintCacheEntity> AudioFingerprints => Set<PgAudioFingerprintCacheEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        if (!string.IsNullOrWhiteSpace(schema) && !string.Equals(schema, "public", StringComparison.OrdinalIgnoreCase))
        {
            modelBuilder.HasDefaultSchema(schema);
        }

        modelBuilder.Entity<PgSeriesEntity>(e =>
        {
            e.ToTable("tn_series");
            e.HasKey(x => x.SeriesId);
            e.HasIndex(x => x.RootPath).IsUnique();
            e.Property(x => x.ProviderIdsJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<PgMediaFileEntity>(e =>
        {
            e.ToTable("tn_media_files");
            e.HasKey(x => x.MediaFileId);
            e.HasIndex(x => x.CanonicalPath).IsUnique();
            e.HasIndex(x => new { x.SeriesId, x.SeasonNumber, x.EpisodeNumber });
            e.Property(x => x.EpisodeProviderIdsJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<PgCanonicalSegmentEntity>(e =>
        {
            e.ToTable("tn_canonical_segments");
            e.HasKey(x => x.SegmentId);
            e.HasIndex(x => new { x.MediaFileId, x.Kind }).IsUnique();
            e.HasIndex(x => x.OriginKind);
            e.Property(x => x.ProvenanceJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<PgSegmentCandidateEntity>(e =>
        {
            e.ToTable("tn_segment_candidates");
            e.HasKey(x => x.CandidateId);
            e.HasIndex(x => x.MediaFileId);
            e.Property(x => x.ProvenanceJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<PgTombstoneEntity>(e =>
        {
            e.ToTable("tn_tombstones");
            e.HasKey(x => x.TombstoneId);
            e.HasIndex(x => new { x.MediaFileId, x.Kind }).IsUnique();
        });

        modelBuilder.Entity<PgProjectionJournalEntity>(e =>
        {
            e.ToTable("tn_projection_journals");
            e.HasKey(x => x.JournalId);
            e.HasIndex(x => new { x.ConnectorId, x.MediaFileId, x.Kind });
        });

        modelBuilder.Entity<PgKeyValueSettingEntity>(e =>
        {
            e.ToTable("tn_settings");
            e.HasKey(x => x.Key);
            e.Property(x => x.ValueJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<PgAudioFingerprintCacheEntity>(e =>
        {
            e.ToTable("tn_audio_fingerprints");
            e.HasKey(x => new { x.MediaFileId, x.WindowKey });
            e.HasIndex(x => x.MediaFileId);
        });
    }
}

public sealed class PostgresDataStoreProvider :
    IDataStoreProvider,
    IMediaCatalogStore,
    ISegmentStore,
    IProjectionStore,
    ITombstoneStore,
    ISettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly Regex ValidSchemaNameRegex = new("^[a-zA-Z_][a-zA-Z0-9_]{0,62}$", RegexOptions.Compiled);
    private static readonly Regex CreateTableRegex = new(@"\bCREATE\s+TABLE\s+(?!IF\s+NOT\s+EXISTS\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CreateUniqueIndexRegex = new(@"\bCREATE\s+UNIQUE\s+INDEX\s+(?!IF\s+NOT\s+EXISTS\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CreateIndexRegex = new(@"\bCREATE\s+INDEX\s+(?!IF\s+NOT\s+EXISTS\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private readonly DbContextOptions<TimeNotchPostgresDbContext> _dbOptions;
    private readonly string _schema;

    public PostgresDataStoreProvider(string connectionString, string? schema = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("PostgreSQL connection string is required.", nameof(connectionString));
        }

        _schema = string.IsNullOrWhiteSpace(schema) ? "public" : schema.Trim();
        if (!ValidSchemaNameRegex.IsMatch(_schema))
        {
            throw new ArgumentException(
                $"Invalid PostgreSQL schema name '{_schema}'. Only ASCII letters, digits, and underscores are allowed (must not start with a digit).",
                nameof(schema));
        }

        _dbOptions = new DbContextOptionsBuilder<TimeNotchPostgresDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure(maxRetryCount: 3))
            .Options;
    }

    public string PluginId => "datastore.postgres";
    public string DisplayName => _schema == "public" ? "PostgreSQL (Npgsql)" : $"PostgreSQL ({_schema})";
    public IMediaCatalogStore MediaCatalog => this;
    public ISegmentStore Segments => this;
    public IProjectionStore Projections => this;
    public ITombstoneStore Tombstones => this;
    public ISettingsStore Settings => this;

    private TimeNotchPostgresDbContext CreateDb() => new(_dbOptions, _schema);

    /// <summary>
    /// Generates the PostgreSQL DDL script for schema auditing, DBA pre-provisioning, or offline tests.
    /// </summary>
    public string GenerateSchemaSql()
    {
        using var db = CreateDb();
        return db.Database.GenerateCreateScript();
    }

    /// <summary>
    /// Generates an idempotent PostgreSQL DDL script safe to run against both brand-new databases
    /// and shared PostgreSQL instances that already contain tables from other applications.
    /// </summary>
    public string GenerateIdempotentSchemaSql()
    {
        var raw = GenerateSchemaSql();
        var sql = CreateTableRegex.Replace(raw, "CREATE TABLE IF NOT EXISTS ");
        sql = CreateUniqueIndexRegex.Replace(sql, "CREATE UNIQUE INDEX IF NOT EXISTS ");
        sql = CreateIndexRegex.Replace(sql, "CREATE INDEX IF NOT EXISTS ");

        if (!string.Equals(_schema, "public", StringComparison.OrdinalIgnoreCase) &&
            !sql.Contains($"CREATE SCHEMA", StringComparison.OrdinalIgnoreCase))
        {
            sql = $"CREATE SCHEMA IF NOT EXISTS \"{_schema}\";\n{sql}";
        }

        return sql;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var db = CreateDb();
        // EnsureCreated creates the database itself when absent, and creates tables on an empty database.
        await db.Database.EnsureCreatedAsync(ct);
        // When sharing an existing PostgreSQL database (which already has other tables), EnsureCreated
        // returns early without creating TimeNotch tables; run idempotent IF NOT EXISTS DDL to cover that case.
        var idempotentSql = GenerateIdempotentSchemaSql();
        await db.Database.ExecuteSqlRawAsync(idempotentSql, ct);
    }

    // ------------------------------------------------------------------------
    // IMediaCatalogStore
    // ------------------------------------------------------------------------

    public async Task<MediaSeries> UpsertSeriesAsync(MediaSeries series, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var existing = await db.Series.FirstOrDefaultAsync(
            s => s.SeriesId == series.SeriesId || s.RootPath == series.RootPath,
            ct);

        var effectiveId = existing?.SeriesId ?? series.SeriesId;
        var mergedIds = existing is not null
            ? series.ProviderIds.MergeWithFallback(Deserialize<ExternalProviderIds>(existing.ProviderIdsJson))
            : series.ProviderIds;
        var now = DateTimeOffset.UtcNow;

        if (existing is null)
        {
            db.Series.Add(new PgSeriesEntity
            {
                SeriesId = effectiveId,
                Title = series.Title,
                OriginalTitle = series.OriginalTitle,
                EnglishTitle = series.EnglishTitle,
                Year = series.Year,
                IsAnime = series.IsAnime,
                StorageMountId = series.StorageMountId,
                RootPath = series.RootPath,
                ProviderIdsJson = Serialize(mergedIds),
                UpdatedAtUtc = now
            });
        }
        else
        {
            existing.Title = series.Title;
            existing.OriginalTitle = series.OriginalTitle ?? existing.OriginalTitle;
            existing.EnglishTitle = series.EnglishTitle ?? existing.EnglishTitle;
            existing.Year = series.Year ?? existing.Year;
            existing.IsAnime = series.IsAnime;
            existing.StorageMountId = series.StorageMountId ?? existing.StorageMountId;
            existing.ProviderIdsJson = Serialize(mergedIds);
            existing.UpdatedAtUtc = now;
        }

        await db.SaveChangesAsync(ct);
        return series with { SeriesId = effectiveId, ProviderIds = mergedIds, UpdatedAtUtc = now };
    }

    public async Task<IReadOnlyList<MediaSeries>> ListSeriesAsync(CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var rows = await db.Series.AsNoTracking().ToListAsync(ct);
        return [.. rows.Select(MapSeries).OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase)];
    }

    public async Task<MediaSeries?> GetSeriesAsync(Guid seriesId, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var row = await db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.SeriesId == seriesId, ct);
        return row is null ? null : MapSeries(row);
    }

    public async Task<MediaFileItem> UpsertMediaFileAsync(MediaFileItem item, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var existing = await db.MediaFiles.FirstOrDefaultAsync(
            f => f.MediaFileId == item.MediaFileId || f.CanonicalPath == item.CanonicalPath,
            ct);

        var effectiveId = existing?.MediaFileId ?? item.MediaFileId;
        if (existing is null)
        {
            db.MediaFiles.Add(new PgMediaFileEntity
            {
                MediaFileId = effectiveId,
                SeriesId = item.SeriesId,
                SeriesTitle = item.SeriesTitle,
                MediaKind = item.MediaKind,
                SeasonNumber = item.SeasonNumber,
                EpisodeNumber = item.EpisodeNumber,
                AirsBeforeSeason = item.AirsBeforeSeason,
                AirsBeforeEpisode = item.AirsBeforeEpisode,
                Title = item.Title,
                OriginalTitle = item.OriginalTitle,
                StorageMountId = item.StorageMountId,
                RelativePath = item.RelativePath,
                CanonicalPath = item.CanonicalPath,
                DurationMs = item.DurationMs,
                FileSizeBytes = item.FileSizeBytes,
                LastWriteUtc = ToUtc(item.LastWriteUtc),
                EpisodeProviderIdsJson = Serialize(item.EpisodeProviderIds),
                HasSidecarEdl = item.HasSidecarEdl,
                HasSidecarNfo = item.HasSidecarNfo,
                LastAnalyzedUtc = ToUtc(item.LastAnalyzedUtc)
            });
        }
        else
        {
            existing.SeriesId = item.SeriesId ?? existing.SeriesId;
            existing.SeriesTitle = item.SeriesTitle ?? existing.SeriesTitle;
            existing.MediaKind = item.MediaKind;
            existing.SeasonNumber = item.SeasonNumber ?? existing.SeasonNumber;
            existing.EpisodeNumber = item.EpisodeNumber ?? existing.EpisodeNumber;
            existing.AirsBeforeSeason = item.AirsBeforeSeason ?? existing.AirsBeforeSeason;
            existing.AirsBeforeEpisode = item.AirsBeforeEpisode ?? existing.AirsBeforeEpisode;
            existing.Title = item.Title;
            existing.OriginalTitle = item.OriginalTitle ?? existing.OriginalTitle;
            existing.StorageMountId = item.StorageMountId;
            existing.RelativePath = item.RelativePath;
            existing.DurationMs = item.DurationMs > 0 ? item.DurationMs : existing.DurationMs;
            existing.FileSizeBytes = item.FileSizeBytes > 0 ? item.FileSizeBytes : existing.FileSizeBytes;
            existing.LastWriteUtc = ToUtc(item.LastWriteUtc);
            existing.EpisodeProviderIdsJson = Serialize(item.EpisodeProviderIds);
            existing.HasSidecarEdl = item.HasSidecarEdl;
            existing.HasSidecarNfo = item.HasSidecarNfo;
            existing.LastAnalyzedUtc = ToUtc(item.LastAnalyzedUtc) ?? existing.LastAnalyzedUtc;
        }

        await db.SaveChangesAsync(ct);
        return item with { MediaFileId = effectiveId };
    }

    public async Task<MediaFileItem?> GetMediaFileAsync(Guid mediaFileId, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var row = await db.MediaFiles.AsNoTracking().FirstOrDefaultAsync(f => f.MediaFileId == mediaFileId, ct);
        return row is null ? null : MapMediaFile(row);
    }

    public async Task<MediaFileItem?> FindMediaFileByPathAsync(string canonicalPath, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var row = await db.MediaFiles.AsNoTracking().FirstOrDefaultAsync(f => f.CanonicalPath == canonicalPath, ct);
        return row is null ? null : MapMediaFile(row);
    }

    public async Task<IReadOnlyList<MediaFileItem>> ListMediaFilesAsync(
        Guid? seriesId = null,
        int? seasonNumber = null,
        CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var q = db.MediaFiles.AsNoTracking().AsQueryable();
        if (seriesId.HasValue)
        {
            q = q.Where(f => f.SeriesId == seriesId.Value);
        }

        if (seasonNumber.HasValue)
        {
            q = q.Where(f => f.SeasonNumber == seasonNumber.Value);
        }

        var rows = await q.ToListAsync(ct);
        return
        [
            .. rows.Select(MapMediaFile)
                   .OrderBy(f => f.SeriesTitle ?? "")
                   .ThenBy(f => f.SeasonNumber ?? 0)
                   .ThenBy(f => f.EpisodeNumber ?? 0)
        ];
    }

    // ------------------------------------------------------------------------
    // ISegmentStore
    // ------------------------------------------------------------------------

    public async Task<CanonicalSegment> UpsertCanonicalSegmentAsync(CanonicalSegment segment, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var existing = await db.CanonicalSegments.FirstOrDefaultAsync(
            s => s.MediaFileId == segment.MediaFileId && s.Kind == segment.Kind,
            ct);

        var effectiveId = existing?.SegmentId ?? segment.SegmentId;
        var now = DateTimeOffset.UtcNow;
        if (existing is null)
        {
            db.CanonicalSegments.Add(new PgCanonicalSegmentEntity
            {
                SegmentId = effectiveId,
                MediaFileId = segment.MediaFileId,
                SeriesId = segment.SeriesId,
                Kind = segment.Kind,
                StartSeconds = segment.StartSeconds,
                EndSeconds = segment.EndSeconds,
                DurationMs = segment.DurationMs,
                AudioSignatureHash = segment.AudioSignatureHash,
                OriginKind = segment.Provenance.OriginKind,
                ProviderId = segment.Provenance.ProviderId,
                Confidence = segment.Provenance.Confidence,
                VerificationState = segment.Provenance.VerificationState,
                ProvenanceJson = Serialize(segment.Provenance),
                UpdatedAtUtc = now
            });
        }
        else
        {
            existing.SeriesId = segment.SeriesId ?? existing.SeriesId;
            existing.StartSeconds = segment.StartSeconds;
            existing.EndSeconds = segment.EndSeconds;
            existing.DurationMs = segment.DurationMs > 0 ? segment.DurationMs : existing.DurationMs;
            existing.AudioSignatureHash = segment.AudioSignatureHash ?? existing.AudioSignatureHash;
            existing.OriginKind = segment.Provenance.OriginKind;
            existing.ProviderId = segment.Provenance.ProviderId;
            existing.Confidence = segment.Provenance.Confidence;
            existing.VerificationState = segment.Provenance.VerificationState;
            existing.ProvenanceJson = Serialize(segment.Provenance);
            existing.UpdatedAtUtc = now;
        }

        await db.SaveChangesAsync(ct);
        return segment with { SegmentId = effectiveId, UpdatedAtUtc = now };
    }

    public async Task SaveCandidatesAsync(Guid mediaFileId, IEnumerable<SegmentCandidate> candidates, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var old = await db.Candidates.Where(c => c.MediaFileId == mediaFileId).ToListAsync(ct);
        if (old.Count > 0)
        {
            db.Candidates.RemoveRange(old);
        }

        foreach (var c in candidates)
        {
            db.Candidates.Add(new PgSegmentCandidateEntity
            {
                CandidateId = c.CandidateId,
                MediaFileId = mediaFileId,
                Kind = c.Kind,
                StartSeconds = c.StartSeconds,
                EndSeconds = c.EndSeconds,
                DurationMs = c.DurationMs,
                ProvenanceJson = Serialize(c.Provenance)
            });
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<CanonicalSegment>> GetSegmentsForFileAsync(Guid mediaFileId, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var rows = await db.CanonicalSegments.AsNoTracking()
            .Where(s => s.MediaFileId == mediaFileId)
            .ToListAsync(ct);
        return [.. rows.Select(MapSegment).OrderBy(s => s.StartSeconds)];
    }

    public async Task<IReadOnlyList<SegmentCandidate>> GetCandidatesForFileAsync(Guid mediaFileId, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var rows = await db.Candidates.AsNoTracking()
            .Where(c => c.MediaFileId == mediaFileId)
            .ToListAsync(ct);
        return
        [
            .. rows.Select(r => new SegmentCandidate
            {
                CandidateId = r.CandidateId,
                MediaFileId = r.MediaFileId,
                Kind = r.Kind,
                StartSeconds = r.StartSeconds,
                EndSeconds = r.EndSeconds,
                DurationMs = r.DurationMs,
                Provenance = Deserialize<SegmentProvenance>(r.ProvenanceJson) ?? new SegmentProvenance
                {
                    OriginKind = SegmentOriginKind.LocalAnalysis,
                    ProviderId = "unknown"
                }
            }).OrderByDescending(c => (int)c.Provenance.OriginKind).ThenByDescending(c => c.Provenance.Confidence)
        ];
    }

    public async Task<IReadOnlyList<CanonicalSegment>> ListSegmentsAsync(
        SegmentOriginKind? originFilter = null,
        SegmentKind? kindFilter = null,
        Guid? seriesId = null,
        CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var q = db.CanonicalSegments.AsNoTracking().AsQueryable();
        if (originFilter.HasValue)
        {
            q = q.Where(s => s.OriginKind == originFilter.Value);
        }

        if (kindFilter.HasValue)
        {
            q = q.Where(s => s.Kind == kindFilter.Value);
        }

        if (seriesId.HasValue)
        {
            q = q.Where(s => s.SeriesId == seriesId.Value);
        }

        var rows = await q.ToListAsync(ct);
        return [.. rows.Select(MapSegment).OrderByDescending(s => s.UpdatedAtUtc)];
    }

    public async Task DeleteCanonicalSegmentAsync(Guid mediaFileId, SegmentKind kind, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var rows = await db.CanonicalSegments
            .Where(s => s.MediaFileId == mediaFileId && s.Kind == kind)
            .ToListAsync(ct);
        if (rows.Count > 0)
        {
            db.CanonicalSegments.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<CachedAudioFingerprint?> GetAudioFingerprintAsync(
        Guid mediaFileId,
        string windowKey,
        long expectedFileSizeBytes,
        long expectedLastWriteUtcTicks,
        double expectedWindowStartSeconds,
        double expectedWindowDurationSeconds,
        CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var normKey = windowKey.Trim().ToLowerInvariant();
        var row = await db.AudioFingerprints.AsNoTracking()
            .FirstOrDefaultAsync(x => x.MediaFileId == mediaFileId && x.WindowKey == normKey, ct);
        if (row is null || row.PointsBlob.Length < sizeof(uint))
        {
            return null;
        }

        var entry = new CachedAudioFingerprint
        {
            MediaFileId = row.MediaFileId,
            WindowKey = row.WindowKey,
            FileSizeBytes = row.FileSizeBytes,
            LastWriteUtcTicks = row.LastWriteUtcTicks,
            WindowStartSeconds = row.WindowStartSeconds,
            WindowDurationSeconds = row.WindowDurationSeconds,
            Points = CachedAudioFingerprint.DecodePoints(row.PointsBlob),
            UpdatedAtUtc = row.UpdatedAtUtc
        };

        return entry.MatchesFileAndWindow(
            expectedFileSizeBytes,
            expectedLastWriteUtcTicks,
            expectedWindowStartSeconds,
            expectedWindowDurationSeconds)
            ? entry
            : null;
    }

    public async Task UpsertAudioFingerprintAsync(
        CachedAudioFingerprint entry,
        CancellationToken ct = default)
    {
        if (entry.Points.Length == 0)
        {
            return;
        }

        await using var db = CreateDb();
        var normKey = entry.WindowKey.Trim().ToLowerInvariant();
        var blob = CachedAudioFingerprint.EncodePoints(entry.Points);
        var now = DateTimeOffset.UtcNow;

        var existing = await db.AudioFingerprints
            .FirstOrDefaultAsync(x => x.MediaFileId == entry.MediaFileId && x.WindowKey == normKey, ct);
        if (existing is null)
        {
            db.AudioFingerprints.Add(new PgAudioFingerprintCacheEntity
            {
                MediaFileId = entry.MediaFileId,
                WindowKey = normKey,
                FileSizeBytes = entry.FileSizeBytes,
                LastWriteUtcTicks = entry.LastWriteUtcTicks,
                WindowStartSeconds = entry.WindowStartSeconds,
                WindowDurationSeconds = entry.WindowDurationSeconds,
                PointsBlob = blob,
                UpdatedAtUtc = now
            });
        }
        else
        {
            existing.FileSizeBytes = entry.FileSizeBytes;
            existing.LastWriteUtcTicks = entry.LastWriteUtcTicks;
            existing.WindowStartSeconds = entry.WindowStartSeconds;
            existing.WindowDurationSeconds = entry.WindowDurationSeconds;
            existing.PointsBlob = blob;
            existing.UpdatedAtUtc = now;
        }

        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------------
    // IProjectionStore
    // ------------------------------------------------------------------------

    public async Task UpsertJournalAsync(ProjectionJournalEntry entry, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var existing = await db.ProjectionJournals.FirstOrDefaultAsync(
            j => j.ConnectorId == entry.ConnectorId &&
                 j.MediaFileId == entry.MediaFileId &&
                 j.Kind == entry.Kind,
            ct);

        var projectedAt = ToUtc(entry.ProjectedAtUtc);
        if (existing is null)
        {
            db.ProjectionJournals.Add(new PgProjectionJournalEntity
            {
                JournalId = entry.JournalId,
                ConnectorId = entry.ConnectorId,
                MediaFileId = entry.MediaFileId,
                TargetItemId = entry.TargetItemId,
                TargetFileId = entry.TargetFileId,
                Kind = entry.Kind,
                ProjectedKind = entry.ProjectedKind,
                ProjectedStartSeconds = entry.ProjectedStartSeconds,
                ProjectedEndSeconds = entry.ProjectedEndSeconds,
                PayloadHash = entry.PayloadHash,
                Status = entry.Status,
                LastError = entry.LastError,
                AttemptCount = entry.AttemptCount,
                ProjectedAtUtc = projectedAt
            });
        }
        else
        {
            existing.TargetItemId = entry.TargetItemId ?? existing.TargetItemId;
            existing.TargetFileId = entry.TargetFileId ?? existing.TargetFileId;
            existing.ProjectedKind = entry.ProjectedKind;
            existing.ProjectedStartSeconds = entry.ProjectedStartSeconds;
            existing.ProjectedEndSeconds = entry.ProjectedEndSeconds;
            existing.PayloadHash = entry.PayloadHash;
            existing.Status = entry.Status;
            existing.LastError = entry.LastError;
            existing.AttemptCount = existing.AttemptCount + 1;
            existing.ProjectedAtUtc = projectedAt;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ProjectionJournalEntry>> ListJournalsAsync(
        string? connectorId = null,
        Guid? mediaFileId = null,
        CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var q = db.ProjectionJournals.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(connectorId))
        {
            q = q.Where(j => j.ConnectorId == connectorId);
        }

        if (mediaFileId.HasValue)
        {
            q = q.Where(j => j.MediaFileId == mediaFileId.Value);
        }

        var rows = await q.ToListAsync(ct);
        return
        [
            .. rows.Select(r => new ProjectionJournalEntry
            {
                JournalId = r.JournalId,
                ConnectorId = r.ConnectorId,
                MediaFileId = r.MediaFileId,
                TargetItemId = r.TargetItemId,
                TargetFileId = r.TargetFileId,
                Kind = r.Kind,
                ProjectedKind = r.ProjectedKind,
                ProjectedStartSeconds = r.ProjectedStartSeconds,
                ProjectedEndSeconds = r.ProjectedEndSeconds,
                PayloadHash = r.PayloadHash,
                Status = r.Status,
                LastError = r.LastError,
                AttemptCount = r.AttemptCount,
                ProjectedAtUtc = r.ProjectedAtUtc
            }).OrderByDescending(j => j.ProjectedAtUtc)
        ];
    }

    // ------------------------------------------------------------------------
    // ITombstoneStore
    // ------------------------------------------------------------------------

    public async Task UpsertTombstoneAsync(SegmentTombstone tombstone, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var existing = await db.Tombstones.FirstOrDefaultAsync(
            t => t.MediaFileId == tombstone.MediaFileId && t.Kind == tombstone.Kind,
            ct);

        if (existing is null)
        {
            db.Tombstones.Add(new PgTombstoneEntity
            {
                TombstoneId = tombstone.TombstoneId,
                MediaFileId = tombstone.MediaFileId,
                Kind = tombstone.Kind,
                Reason = tombstone.Reason,
                CreatedBy = tombstone.CreatedBy,
                CreatedAtUtc = ToUtc(tombstone.CreatedAtUtc)
            });
        }
        else
        {
            existing.Reason = tombstone.Reason;
            existing.CreatedBy = tombstone.CreatedBy;
            existing.CreatedAtUtc = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveTombstoneAsync(Guid mediaFileId, SegmentKind kind, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var rows = await db.Tombstones
            .Where(t => t.MediaFileId == mediaFileId && t.Kind == kind)
            .ToListAsync(ct);
        if (rows.Count > 0)
        {
            db.Tombstones.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<bool> HasTombstoneAsync(Guid mediaFileId, SegmentKind kind, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        return await db.Tombstones.AnyAsync(t => t.MediaFileId == mediaFileId && t.Kind == kind, ct);
    }

    public async Task<IReadOnlyList<SegmentTombstone>> ListTombstonesAsync(Guid? mediaFileId = null, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var q = db.Tombstones.AsNoTracking().AsQueryable();
        if (mediaFileId.HasValue)
        {
            q = q.Where(t => t.MediaFileId == mediaFileId.Value);
        }

        var rows = await q.ToListAsync(ct);
        return
        [
            .. rows.Select(r => new SegmentTombstone
            {
                TombstoneId = r.TombstoneId,
                MediaFileId = r.MediaFileId,
                Kind = r.Kind,
                Reason = r.Reason,
                CreatedBy = r.CreatedBy,
                CreatedAtUtc = r.CreatedAtUtc
            })
        ];
    }

    // ------------------------------------------------------------------------
    // ISettingsStore
    // ------------------------------------------------------------------------

    private const string MountsKey = "storage.mounts";
    private const string ConnectorsKey = "delivery.connectors";
    private const string RegistryKey = "registry.sync";

    public async Task<IReadOnlyList<StorageMountConfig>> ListStorageMountsAsync(CancellationToken ct = default)
    {
        var json = await GetKeyValueAsync(MountsKey, ct);
        return string.IsNullOrWhiteSpace(json) ? [] : Deserialize<List<StorageMountConfig>>(json) ?? [];
    }

    public async Task UpsertStorageMountAsync(StorageMountConfig mount, CancellationToken ct = default)
    {
        var list = (await ListStorageMountsAsync(ct)).ToList();
        var idx = list.FindIndex(m => m.MountId == mount.MountId);
        if (idx >= 0)
        {
            list[idx] = mount;
        }
        else
        {
            list.Add(mount);
        }

        await SetKeyValueAsync(MountsKey, Serialize(list), ct);
    }

    public async Task DeleteStorageMountAsync(string mountId, CancellationToken ct = default)
    {
        var list = (await ListStorageMountsAsync(ct)).Where(m => m.MountId != mountId).ToList();
        await SetKeyValueAsync(MountsKey, Serialize(list), ct);
    }

    public async Task<IReadOnlyList<ConnectorInstanceConfig>> ListConnectorsAsync(CancellationToken ct = default)
    {
        var json = await GetKeyValueAsync(ConnectorsKey, ct);
        return string.IsNullOrWhiteSpace(json) ? [] : Deserialize<List<ConnectorInstanceConfig>>(json) ?? [];
    }

    public async Task UpsertConnectorAsync(ConnectorInstanceConfig connector, CancellationToken ct = default)
    {
        var list = (await ListConnectorsAsync(ct)).ToList();
        var idx = list.FindIndex(c => c.ConnectorId == connector.ConnectorId);
        if (idx >= 0)
        {
            list[idx] = connector;
        }
        else
        {
            list.Add(connector);
        }

        await SetKeyValueAsync(ConnectorsKey, Serialize(list), ct);
    }

    public async Task DeleteConnectorAsync(string connectorId, CancellationToken ct = default)
    {
        var list = (await ListConnectorsAsync(ct)).Where(c => c.ConnectorId != connectorId).ToList();
        await SetKeyValueAsync(ConnectorsKey, Serialize(list), ct);
    }

    public async Task<RegistrySyncConfig> GetRegistryConfigAsync(CancellationToken ct = default)
    {
        var json = await GetKeyValueAsync(RegistryKey, ct);
        return string.IsNullOrWhiteSpace(json) ? new RegistrySyncConfig() : Deserialize<RegistrySyncConfig>(json) ?? new RegistrySyncConfig();
    }

    public Task SaveRegistryConfigAsync(RegistrySyncConfig config, CancellationToken ct = default) =>
        SetKeyValueAsync(RegistryKey, Serialize(config), ct);

    public async Task<string?> GetKeyValueAsync(string key, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var row = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == key, ct);
        return row?.ValueJson;
    }

    public async Task SetKeyValueAsync(string key, string value, CancellationToken ct = default)
    {
        await using var db = CreateDb();
        var existing = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
        var jsonPayload = EnsureValidJson(value);
        if (existing is null)
        {
            db.Settings.Add(new PgKeyValueSettingEntity
            {
                Key = key,
                ValueJson = jsonPayload,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });
        }
        else
        {
            existing.ValueJson = jsonPayload;
            existing.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(ct);
    }

    private static string EnsureValidJson(string value)
    {
        try
        {
            using var _ = JsonDocument.Parse(value);
            return value;
        }
        catch
        {
            return JsonSerializer.Serialize(value, JsonOpts);
        }
    }

    private static DateTimeOffset ToUtc(DateTimeOffset value) => value.ToUniversalTime();
    private static DateTimeOffset? ToUtc(DateTimeOffset? value) => value?.ToUniversalTime();

    private static MediaSeries MapSeries(PgSeriesEntity row) => new()
    {
        SeriesId = row.SeriesId,
        Title = row.Title,
        OriginalTitle = row.OriginalTitle,
        EnglishTitle = row.EnglishTitle,
        Year = row.Year,
        IsAnime = row.IsAnime,
        StorageMountId = row.StorageMountId,
        RootPath = row.RootPath,
        ProviderIds = Deserialize<ExternalProviderIds>(row.ProviderIdsJson) ?? new ExternalProviderIds(),
        UpdatedAtUtc = row.UpdatedAtUtc
    };

    private static MediaFileItem MapMediaFile(PgMediaFileEntity row) => new()
    {
        MediaFileId = row.MediaFileId,
        SeriesId = row.SeriesId,
        SeriesTitle = row.SeriesTitle,
        MediaKind = row.MediaKind,
        SeasonNumber = row.SeasonNumber,
        EpisodeNumber = row.EpisodeNumber,
        AirsBeforeSeason = row.AirsBeforeSeason,
        AirsBeforeEpisode = row.AirsBeforeEpisode,
        Title = row.Title,
        OriginalTitle = row.OriginalTitle,
        StorageMountId = row.StorageMountId,
        RelativePath = row.RelativePath,
        CanonicalPath = row.CanonicalPath,
        DurationMs = row.DurationMs,
        FileSizeBytes = row.FileSizeBytes,
        LastWriteUtc = row.LastWriteUtc,
        EpisodeProviderIds = Deserialize<ExternalProviderIds>(row.EpisodeProviderIdsJson) ?? new ExternalProviderIds(),
        HasSidecarEdl = row.HasSidecarEdl,
        HasSidecarNfo = row.HasSidecarNfo,
        LastAnalyzedUtc = row.LastAnalyzedUtc
    };

    private static CanonicalSegment MapSegment(PgCanonicalSegmentEntity row) => new()
    {
        SegmentId = row.SegmentId,
        MediaFileId = row.MediaFileId,
        SeriesId = row.SeriesId,
        Kind = row.Kind,
        StartSeconds = row.StartSeconds,
        EndSeconds = row.EndSeconds,
        DurationMs = row.DurationMs,
        AudioSignatureHash = row.AudioSignatureHash,
        Provenance = Deserialize<SegmentProvenance>(row.ProvenanceJson) ?? new SegmentProvenance
        {
            OriginKind = row.OriginKind,
            ProviderId = row.ProviderId,
            Confidence = row.Confidence,
            VerificationState = row.VerificationState
        },
        UpdatedAtUtc = row.UpdatedAtUtc
    };

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOpts);
    private static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonOpts);
}
