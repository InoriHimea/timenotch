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

    public OptionalAuthService(
        string? adminPassword = null,
        string? apiKey = null,
        string? webhookSecret = null,
        string? signingSeed = null)
    {
        _adminPassword = NormalizeSecret(adminPassword ?? Environment.GetEnvironmentVariable("TIMENOTCH_ADMIN_PASSWORD"));
        _apiKey = NormalizeSecret(apiKey ?? Environment.GetEnvironmentVariable("TIMENOTCH_API_KEY"));
        _webhookSecret = NormalizeSecret(webhookSecret ?? Environment.GetEnvironmentVariable("TIMENOTCH_WEBHOOK_SECRET"));

        var seed = signingSeed
                   ?? $"{_adminPassword ?? ""}|{_apiKey ?? ""}|timenotch-session-v1";
        _hmacKey = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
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
        var payload = $"tn1.{exp}";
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
        if (parts.Length != 3 || parts[0] != "tn1" || !long.TryParse(parts[1], out var exp))
        {
            return false;
        }

        if (DateTimeOffset.FromUnixTimeSeconds(exp) < DateTimeOffset.UtcNow)
        {
            return false;
        }

        var expectedSig = ComputeSignature($"{parts[0]}.{parts[1]}");
        return FixedTimeEquals(expectedSig, parts[2]);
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
