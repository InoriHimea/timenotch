// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Globalization;

namespace TimeNotch.Contracts.Models;

public sealed record ResolvedRegistryConfig(
    RegistrySyncConfig Config,
    bool IsOverriddenByEnv,
    IReadOnlyList<string> ActiveEnvOverrides,
    bool HasAccessToken,
    int SyncIntervalMinutes);

/// <summary>
/// Resolves the active Git + GitHub Pages Central Registry configuration from built-in open-source defaults
/// (InoriHimea/timenotch-registry) overridden exclusively by TIMENOTCH_REGISTRY_* environment variables,
/// while preserving only non-secret sync telemetry (LastSyncedCommitSha / LastSyncedAtUtc) from persistence.
/// </summary>
public static class RegistryConfigResolver
{
    public const string EnvEnabled = "TIMENOTCH_REGISTRY_ENABLED";
    public const string EnvRepo = "TIMENOTCH_REGISTRY_REPO";
    public const string EnvOwner = "TIMENOTCH_REGISTRY_OWNER";
    public const string EnvName = "TIMENOTCH_REGISTRY_NAME";
    public const string EnvBranch = "TIMENOTCH_REGISTRY_BRANCH";
    public const string EnvPagesUrl = "TIMENOTCH_REGISTRY_PAGES_URL";
    public const string EnvToken = "TIMENOTCH_REGISTRY_TOKEN";
    public const string EnvAutoPull = "TIMENOTCH_REGISTRY_AUTO_PULL";
    public const string EnvAutoPush = "TIMENOTCH_REGISTRY_AUTO_PUSH";
    public const string EnvMinConfidence = "TIMENOTCH_REGISTRY_MIN_CONFIDENCE";
    public const string EnvDurationToleranceMs = "TIMENOTCH_REGISTRY_DURATION_TOLERANCE_MS";
    public const string EnvAllowedOrigins = "TIMENOTCH_REGISTRY_ALLOWED_ORIGINS";
    public const string EnvSyncIntervalMinutes = "TIMENOTCH_REGISTRY_SYNC_INTERVAL_MINUTES";

    public static ResolvedRegistryConfig Resolve(
        RegistrySyncConfig? persistedState = null,
        Func<string, string?>? getEnv = null)
    {
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var overrides = new List<string>();

        var owner = RegistrySyncConfig.DefaultRepositoryOwner;
        var name = RegistrySyncConfig.DefaultRepositoryName;
        var branch = RegistrySyncConfig.DefaultBranch;
        var enabled = true;
        var autoPull = true;
        var autoPush = false;
        var minConfidence = 0.75;
        var durationToleranceMs = DurationVariantMatcher.DefaultToleranceMs;
        var syncIntervalMinutes = 360;
        var allowedOrigins = new HashSet<SegmentOriginKind>
        {
            SegmentOriginKind.ManualUser,
            SegmentOriginKind.LocalAnalysis,
            SegmentOriginKind.ExternalSeed
        };

        var rawRepo = TrimOrNull(env(EnvRepo));
        if (rawRepo is not null && TryParseRepoSlug(rawRepo, out var parsedOwner, out var parsedName))
        {
            owner = parsedOwner;
            name = parsedName;
            overrides.Add(EnvRepo);
        }

        var rawOwner = TrimOrNull(env(EnvOwner));
        if (rawOwner is not null)
        {
            owner = rawOwner;
            overrides.Add(EnvOwner);
        }

        var rawName = TrimOrNull(env(EnvName));
        if (rawName is not null)
        {
            name = rawName;
            overrides.Add(EnvName);
        }

        var rawBranch = TrimOrNull(env(EnvBranch));
        if (rawBranch is not null)
        {
            branch = rawBranch;
            overrides.Add(EnvBranch);
        }

        string pagesBaseUrl;
        var rawPagesUrl = TrimOrNull(env(EnvPagesUrl));
        if (rawPagesUrl is not null)
        {
            pagesBaseUrl = rawPagesUrl.TrimEnd('/');
            overrides.Add(EnvPagesUrl);
        }
        else
        {
            pagesBaseUrl = BuildDefaultPagesUrl(owner, name);
        }

        var rawToken = TrimOrNull(env(EnvToken));
        if (rawToken is not null)
        {
            overrides.Add(EnvToken);
        }

        if (TryParseBool(env(EnvEnabled), out var parsedEnabled))
        {
            enabled = parsedEnabled;
            overrides.Add(EnvEnabled);
        }

        if (TryParseBool(env(EnvAutoPull), out var parsedAutoPull))
        {
            autoPull = parsedAutoPull;
            overrides.Add(EnvAutoPull);
        }

        if (TryParseBool(env(EnvAutoPush), out var parsedAutoPush))
        {
            autoPush = parsedAutoPush;
            overrides.Add(EnvAutoPush);
        }

        var rawMinConf = TrimOrNull(env(EnvMinConfidence));
        if (rawMinConf is not null &&
            double.TryParse(rawMinConf, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedConf))
        {
            minConfidence = Math.Clamp(parsedConf, 0.0, 1.0);
            overrides.Add(EnvMinConfidence);
        }

        var rawTolerance = TrimOrNull(env(EnvDurationToleranceMs));
        if (rawTolerance is not null &&
            long.TryParse(rawTolerance, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedTol) &&
            parsedTol > 0)
        {
            durationToleranceMs = parsedTol;
            overrides.Add(EnvDurationToleranceMs);
        }

        var rawOrigins = TrimOrNull(env(EnvAllowedOrigins));
        if (rawOrigins is not null)
        {
            var parsedOrigins = new HashSet<SegmentOriginKind>();
            foreach (var part in rawOrigins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Enum.TryParse<SegmentOriginKind>(part, ignoreCase: true, out var kind) &&
                    kind != SegmentOriginKind.CentralRegistry)
                {
                    parsedOrigins.Add(kind);
                }
            }

            if (parsedOrigins.Count > 0)
            {
                allowedOrigins = parsedOrigins;
                overrides.Add(EnvAllowedOrigins);
            }
        }

        var rawInterval = TrimOrNull(env(EnvSyncIntervalMinutes));
        if (rawInterval is not null &&
            int.TryParse(rawInterval, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMin) &&
            parsedMin >= 5)
        {
            syncIntervalMinutes = parsedMin;
            overrides.Add(EnvSyncIntervalMinutes);
        }

        var sameRepo = persistedState is not null &&
                       string.Equals(persistedState.RepositoryOwner, owner, StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(persistedState.RepositoryName, name, StringComparison.OrdinalIgnoreCase);

        var config = new RegistrySyncConfig
        {
            ProviderPluginId = "registry.github",
            RepositoryOwner = owner,
            RepositoryName = name,
            Branch = branch,
            PagesBaseUrl = pagesBaseUrl,
            EncryptedAccessToken = rawToken,
            Enabled = enabled,
            AutoPullBeforeLocalAnalysis = autoPull,
            AutoPushBatch = autoPush,
            AllowedPushOrigins = allowedOrigins,
            MinConfidenceToPush = minConfidence,
            DurationToleranceMs = durationToleranceMs,
            LastSyncedCommitSha = sameRepo ? persistedState?.LastSyncedCommitSha : null,
            LastSyncedAtUtc = sameRepo ? persistedState?.LastSyncedAtUtc : null
        };

        return new ResolvedRegistryConfig(
            config,
            overrides.Count > 0,
            overrides,
            rawToken is not null,
            syncIntervalMinutes);
    }

    public static RegistrySyncConfig ScrubForPersistence(RegistrySyncConfig config) =>
        config with { EncryptedAccessToken = null };

    public static string BuildDefaultPagesUrl(string owner, string name) =>
        $"https://{owner.Trim().ToLowerInvariant()}.github.io/{name.Trim()}";

    public static bool TryParseRepoSlug(string input, out string owner, out string name)
    {
        owner = "";
        name = "";
        var cleaned = input.Trim();
        if (cleaned.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned["https://github.com/".Length..];
        }
        else if (cleaned.StartsWith("http://github.com/", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned["http://github.com/".Length..];
        }

        if (cleaned.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^4];
        }

        cleaned = cleaned.Trim('/');
        var parts = cleaned.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
        {
            return false;
        }

        owner = parts[0];
        name = parts[1];
        return true;
    }

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool TryParseBool(string? raw, out bool result)
    {
        result = false;
        var s = TrimOrNull(raw);
        if (s is null)
        {
            return false;
        }

        if (s.Equals("true", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("1", StringComparison.Ordinal) ||
            s.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            result = true;
            return true;
        }

        if (s.Equals("false", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("0", StringComparison.Ordinal) ||
            s.Equals("no", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            result = false;
            return true;
        }

        return false;
    }
}
