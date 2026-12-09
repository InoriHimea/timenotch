// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Security.Cryptography;
using System.Text;

namespace TimeNotch.Server;

public sealed class OptionalAuthService
{
    public const string SessionCookieName = "timenotch_session";

    private readonly string? _adminPassword;
    private readonly string? _apiKey;
    private readonly string? _webhookSecret;
    private readonly byte[] _hmacKey;

    private const string TokenPrefix = "tn2";

    /// <param name="signingKey">
    /// Secret random key material (>= 32 bytes) used to sign session cookies. When omitted, an ephemeral
    /// random key is generated (sessions do not survive restarts). Production hosts must pass the contents of
    /// <see cref="LoadOrCreateSigningKey"/>; never derive it from public/predictable data such as file paths.
    /// </param>
    public OptionalAuthService(
        string? adminPassword = null,
        string? apiKey = null,
        string? webhookSecret = null,
        byte[]? signingKey = null)
    {
        _adminPassword = NormalizeSecret(adminPassword ?? Environment.GetEnvironmentVariable("TIMENOTCH_ADMIN_PASSWORD"));
        _apiKey = NormalizeSecret(apiKey ?? Environment.GetEnvironmentVariable("TIMENOTCH_API_KEY"));
        _webhookSecret = NormalizeSecret(webhookSecret ?? Environment.GetEnvironmentVariable("TIMENOTCH_WEBHOOK_SECRET"));

        var keyMaterial = signingKey is { Length: >= 32 } ? signingKey : RandomNumberGenerator.GetBytes(32);

        // Bind the session signature to the current admin password so rotating the password invalidates
        // every previously issued session cookie.
        var passwordDigest = SHA256.HashData(Encoding.UTF8.GetBytes(_adminPassword ?? ""));
        using var kdf = new HMACSHA256(keyMaterial);
        _hmacKey = kdf.ComputeHash(
            [.. Encoding.UTF8.GetBytes("timenotch-session-v2|"), .. passwordDigest]);
    }

    /// <summary>
    /// Loads (or creates on first run) a dedicated 32-byte random session signing key stored next to the data store.
    /// </summary>
    public static byte[] LoadOrCreateSigningKey(string keyFilePath)
    {
        if (File.Exists(keyFilePath))
        {
            try
            {
                var existing = Convert.FromBase64String(File.ReadAllText(keyFilePath).Trim());
                if (existing.Length >= 32)
                {
                    return existing;
                }
            }
            catch (FormatException)
            {
                // Corrupted key file -> regenerate below (only invalidates existing sessions).
            }
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(keyFilePath));
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var key = RandomNumberGenerator.GetBytes(32);
        File.WriteAllText(keyFilePath, Convert.ToBase64String(key));
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(keyFilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception)
            {
                // Best effort on filesystems that do not support POSIX modes (e.g. some SMB shares).
            }
        }

        return key;
    }

    public bool PasswordLoginEnabled => _adminPassword is not null;
    public bool ApiKeyEnabled => _apiKey is not null;
    public bool AuthRequired => PasswordLoginEnabled || ApiKeyEnabled;
    public bool WebhookSecretEnabled => _webhookSecret is not null;

    public bool VerifyAdminPassword(string? password)
        => _adminPassword is not null && FixedTimeEquals(_adminPassword, password);

    public bool VerifyApiKey(string? provided)
        => _apiKey is not null && FixedTimeEquals(_apiKey, provided);

    public bool VerifyWebhookSecret(HttpRequest request)
    {
        if (!WebhookSecretEnabled)
        {
            return true;
        }

        var fromHeader = request.Headers["X-TimeNotch-Secret"].FirstOrDefault();
        if (FixedTimeEquals(_webhookSecret!, fromHeader))
        {
            return true;
        }

        var fromQuery = request.Query["secret"].FirstOrDefault();
        if (FixedTimeEquals(_webhookSecret!, fromQuery))
        {
            return true;
        }

        var bearer = ExtractBearer(request);
        if (FixedTimeEquals(_webhookSecret!, bearer))
        {
            return true;
        }

        return false;
    }

    public string IssueSessionToken(TimeSpan? lifetime = null)
    {
        var exp = DateTimeOffset.UtcNow.Add(lifetime ?? TimeSpan.FromDays(14)).ToUnixTimeSeconds();
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        var payload = $"{TokenPrefix}.{exp}.{nonce}";
        var sig = ComputeSignature(payload);
        return $"{payload}.{sig}";
    }

    public bool ValidateSessionToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var parts = token.Split('.');
        if (parts.Length != 4 || parts[0] != TokenPrefix || !long.TryParse(parts[1], out var exp))
        {
            return false;
        }

        if (exp <= 0 || exp > DateTimeOffset.MaxValue.ToUnixTimeSeconds() ||
            DateTimeOffset.FromUnixTimeSeconds(exp) < DateTimeOffset.UtcNow)
        {
            return false;
        }

        var expectedSig = ComputeSignature($"{parts[0]}.{parts[1]}.{parts[2]}");
        return FixedTimeEquals(expectedSig, parts[3]);
    }

    public bool IsRequestAuthenticated(HttpRequest request)
    {
        if (!AuthRequired)
        {
            return true;
        }

        if (ApiKeyEnabled)
        {
            var headerKey = request.Headers["X-Api-Key"].FirstOrDefault();
            if (VerifyApiKey(headerKey))
            {
                return true;
            }

            var bearer = ExtractBearer(request);
            if (VerifyApiKey(bearer))
            {
                return true;
            }

            // Allow media element (<video>/<img/>/<track/>) requests to authenticate via ?apiKey= when only API key is enabled
            var queryKey = request.Query["apiKey"].FirstOrDefault();
            if (VerifyApiKey(queryKey))
            {
                return true;
            }
        }

        if (PasswordLoginEnabled)
        {
            var cookie = request.Cookies[SessionCookieName];
            if (ValidateSessionToken(cookie))
            {
                return true;
            }
        }

        return false;
    }

    private string ComputeSignature(string payload)
    {
        using var hmac = new HMACSHA256(_hmacKey);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static string? ExtractBearer(HttpRequest request)
    {
        var auth = request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(auth) || !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return auth["Bearer ".Length..].Trim();
    }

    private static string? NormalizeSecret(string? raw)
        => string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();

    private static bool FixedTimeEquals(string expected, string? actual)
    {
        if (string.IsNullOrEmpty(actual))
        {
            return false;
        }

        var a = Encoding.UTF8.GetBytes(expected);
        var b = Encoding.UTF8.GetBytes(actual);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}
