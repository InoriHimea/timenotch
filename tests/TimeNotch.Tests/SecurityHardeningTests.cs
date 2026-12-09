// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using TimeNotch.Server;
using Xunit;

namespace TimeNotch.Tests;

public sealed class SecurityHardeningTests
{
    [Fact]
    public void LegacyPathDerivedSessionToken_IsRejected()
    {
        // Pre-1.2.0 hosts signed sessions with SHA256("<dataDir>/.master.key") - a public, predictable value.
        var legacyKey = SHA256.HashData(Encoding.UTF8.GetBytes("/config/.master.key"));
        var exp = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds();
        using var hmac = new HMACSHA256(legacyKey);
        var sig = Base64Url(hmac.ComputeHash(Encoding.UTF8.GetBytes($"tn1.{exp}")));
        var forgedLegacy = $"tn1.{exp}.{sig}";

        var auth = new OptionalAuthService(
            adminPassword: "pw", apiKey: "", webhookSecret: "",
            signingKey: RandomNumberGenerator.GetBytes(32));

        Assert.False(auth.ValidateSessionToken(forgedLegacy));
    }

    [Fact]
    public void SessionTokens_AreBoundToSigningKeyAndPassword()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var a = new OptionalAuthService(adminPassword: "pw-1", apiKey: "", webhookSecret: "", signingKey: key);
        var token = a.IssueSessionToken();
        Assert.StartsWith("tn2.", token);

        // Same key + same password (e.g. after restart) -> still valid
        var restarted = new OptionalAuthService(adminPassword: "pw-1", apiKey: "", webhookSecret: "", signingKey: key);
        Assert.True(restarted.ValidateSessionToken(token));

        // Password rotation -> previously issued sessions are invalidated
        var rotated = new OptionalAuthService(adminPassword: "pw-2", apiKey: "", webhookSecret: "", signingKey: key);
        Assert.False(rotated.ValidateSessionToken(token));

        // Different installation key -> cannot be replayed
        var otherInstall = new OptionalAuthService(adminPassword: "pw-1", apiKey: "", webhookSecret: "",
            signingKey: RandomNumberGenerator.GetBytes(32));
        Assert.False(otherInstall.ValidateSessionToken(token));

        // Expiry tampering breaks the signature; absurd expiry values never throw
        var parts = token.Split('.');
        Assert.False(a.ValidateSessionToken($"{parts[0]}.{long.Parse(parts[1]) + 999999}.{parts[2]}.{parts[3]}"));
        Assert.False(a.ValidateSessionToken($"tn2.{long.MaxValue}.00.abc"));
        Assert.False(a.ValidateSessionToken("tn2.-5.00.abc"));

        // Expired tokens are rejected
        var expired = a.IssueSessionToken(TimeSpan.FromSeconds(-10));
        Assert.False(a.ValidateSessionToken(expired));
    }

    [Fact]
    public void SigningKeyFile_IsRandomPersistentAndOwnerOnly()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"tn-sec-{Guid.NewGuid():N}");
        try
        {
            var path = Path.Combine(dir, ".session.key");
            var first = OptionalAuthService.LoadOrCreateSigningKey(path);
            var second = OptionalAuthService.LoadOrCreateSigningKey(path);
            Assert.Equal(32, first.Length);
            Assert.Equal(first, second);

            var otherDir = Path.Combine(dir, "other", ".session.key");
            Assert.NotEqual(first, OptionalAuthService.LoadOrCreateSigningKey(otherDir));

            if (!OperatingSystem.IsWindows())
            {
                var mode = File.GetUnixFileMode(path);
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
            }

            // Corrupted file -> regenerated rather than crashing startup
            File.WriteAllText(path, "not-base64!!");
            Assert.Equal(32, OptionalAuthService.LoadOrCreateSigningKey(path).Length);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.5", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.50.10", true)]
    [InlineData("169.254.1.1", true)]
    [InlineData("100.100.1.1", true)]   // Tailscale CGNAT
    [InlineData("100.128.0.1", false)]
    [InlineData("fd7a:115c:a1e0::1", true)] // Tailscale ULA
    [InlineData("fe80::1", true)]
    [InlineData("::ffff:192.168.1.2", true)]
    [InlineData("::ffff:8.8.8.8", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("2001:4860:4860::8888", false)]
    public void IsPrivateOrLocal_ClassifiesAddresses(string ip, bool expected)
        => Assert.Equal(expected, NetworkAccessGuard.IsPrivateOrLocal(IPAddress.Parse(ip)));

    [Fact]
    public void IsPrivateNetworkRequest_InspectsPeerAndForwardedChain()
    {
        static DefaultHttpContext Ctx(string? remote, params (string Name, string Value)[] headers)
        {
            var ctx = new DefaultHttpContext();
            ctx.Connection.RemoteIpAddress = remote is null ? null : IPAddress.Parse(remote);
            foreach (var (name, value) in headers)
            {
                ctx.Request.Headers[name] = value;
            }

            return ctx;
        }

        Assert.True(NetworkAccessGuard.IsPrivateNetworkRequest(Ctx(null)));
        Assert.True(NetworkAccessGuard.IsPrivateNetworkRequest(Ctx("192.168.1.20")));
        Assert.False(NetworkAccessGuard.IsPrivateNetworkRequest(Ctx("203.0.113.9")));

        // LAN reverse proxy forwarding an internet client -> rejected
        Assert.False(NetworkAccessGuard.IsPrivateNetworkRequest(Ctx("172.18.0.2", ("X-Forwarded-For", "203.0.113.9, 172.18.0.1"))));
        Assert.False(NetworkAccessGuard.IsPrivateNetworkRequest(Ctx("127.0.0.1", ("CF-Connecting-IP", "198.51.100.7"))));
        Assert.False(NetworkAccessGuard.IsPrivateNetworkRequest(Ctx("127.0.0.1", ("X-Real-IP", "198.51.100.7:4433"))));
        Assert.False(NetworkAccessGuard.IsPrivateNetworkRequest(Ctx("127.0.0.1", ("Forwarded", "for=\"[2001:db8:cafe::17]:4711\";proto=https"))));
        Assert.False(NetworkAccessGuard.IsPrivateNetworkRequest(Ctx("127.0.0.1", ("Forwarded", "for=unknown"))));

        // LAN reverse proxy forwarding a LAN client -> allowed
        Assert.True(NetworkAccessGuard.IsPrivateNetworkRequest(Ctx("172.18.0.2", ("X-Forwarded-For", "192.168.1.30:51000"))));
        Assert.True(NetworkAccessGuard.IsPrivateNetworkRequest(Ctx("127.0.0.1", ("Forwarded", "for=10.0.0.4;proto=http"))));

        // A public peer cannot launder itself by spoofing a private X-Forwarded-For
        Assert.False(NetworkAccessGuard.IsPrivateNetworkRequest(Ctx("203.0.113.9", ("X-Forwarded-For", "192.168.1.1"))));
    }

    [Fact]
    public void LoginThrottle_LocksOutAfterRepeatedFailuresAndRecovers()
    {
        var now = DateTimeOffset.UtcNow;
        var throttle = new LoginAttemptThrottle(maxFailures: 3, window: TimeSpan.FromMinutes(15), clock: () => now);

        for (var i = 0; i < 3; i++)
        {
            Assert.False(throttle.IsLockedOut("1.2.3.4", out _));
            throttle.RecordFailure("1.2.3.4");
        }

        Assert.True(throttle.IsLockedOut("1.2.3.4", out var retryAfter));
        Assert.InRange(retryAfter, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15));
        Assert.False(throttle.IsLockedOut("5.6.7.8", out _));

        now = now.AddMinutes(16);
        Assert.False(throttle.IsLockedOut("1.2.3.4", out _));

        throttle.RecordFailure("1.2.3.4");
        throttle.Reset("1.2.3.4");
        Assert.False(throttle.IsLockedOut("1.2.3.4", out _));
    }

    private static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

[Collection("ServerE2E")]
public sealed class SecurityHardeningServerTests
{
    private static readonly string[] AuthEnvVars =
    [
        "TIMENOTCH_DATA_DIR", "TIMENOTCH_ADMIN_PASSWORD", "TIMENOTCH_API_KEY",
        "TIMENOTCH_WEBHOOK_SECRET", NetworkAccessGuard.AllowPublicEnvVar, "TIMENOTCH_CORS_ORIGINS"
    ];

    [Fact]
    public async Task UnauthenticatedInstance_RejectsPublicClients_AndCorsIsNotWildcard()
    {
        await WithServerAsync(new Dictionary<string, string?>(), async client =>
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/system/overview")).StatusCode);

            var publicReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/overview");
            publicReq.Headers.Add("X-Forwarded-For", "203.0.113.50");
            var publicResp = await client.SendAsync(publicReq);
            Assert.Equal(HttpStatusCode.Forbidden, publicResp.StatusCode);
            Assert.Contains("networkRestricted", await publicResp.Content.ReadAsStringAsync());

            // Health probe stays reachable for Docker/K8s regardless of source
            var healthReq = new HttpRequestMessage(HttpMethod.Get, "/healthz");
            healthReq.Headers.Add("X-Forwarded-For", "203.0.113.50");
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(healthReq)).StatusCode);

            // Webhooks from the internet without a configured secret are rejected
            var whReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/generic")
            {
                Content = JsonContent.Create(new { path = "/media/x.mkv" })
            };
            whReq.Headers.Add("X-Forwarded-For", "203.0.113.50");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(whReq)).StatusCode);

            // Arbitrary websites must not be granted CORS access
            var corsReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/overview");
            corsReq.Headers.Add("Origin", "https://evil.example");
            var corsResp = await client.SendAsync(corsReq);
            Assert.False(corsResp.Headers.Contains("Access-Control-Allow-Origin"));

            var status = await client.GetFromJsonAsync<Dictionary<string, object>>("/api/v1/auth/status");
            Assert.Equal("True", status!["networkRestricted"].ToString(), ignoreCase: true);
        });
    }

    [Fact]
    public async Task ExplicitOptIn_AllowsPublicUnauthenticatedAccess_AndAllowListedCorsOrigin()
    {
        await WithServerAsync(new Dictionary<string, string?>
        {
            [NetworkAccessGuard.AllowPublicEnvVar] = "true",
            ["TIMENOTCH_CORS_ORIGINS"] = "https://console.example"
        }, async client =>
        {
            var publicReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/overview");
            publicReq.Headers.Add("X-Forwarded-For", "203.0.113.50");
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(publicReq)).StatusCode);

            var corsReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/overview");
            corsReq.Headers.Add("Origin", "https://console.example");
            var corsResp = await client.SendAsync(corsReq);
            Assert.Equal("https://console.example", corsResp.Headers.GetValues("Access-Control-Allow-Origin").Single());
        });
    }

    [Fact]
    public async Task PasswordProtectedInstance_AllowsAuthenticatedPublicClients_AndThrottlesLogin()
    {
        await WithServerAsync(new Dictionary<string, string?>
        {
            ["TIMENOTCH_ADMIN_PASSWORD"] = "correct-horse"
        }, async client =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/system/overview")).StatusCode);

            // Webhook queue is a management read (exposes media paths) and must not ride the webhook exemption
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/webhooks/queue")).StatusCode);

            // Forged legacy cookie (pre-1.2.0 predictable key) must not authenticate
            var forged = new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/overview");
            forged.Headers.Add("Cookie", $"{OptionalAuthService.SessionCookieName}=tn1.9999999999.AAAA");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(forged)).StatusCode);

            var ok = await client.PostAsJsonAsync("/api/v1/auth/login", new { password = "correct-horse" });
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            var cookie = ok.Headers.GetValues("Set-Cookie").First().Split(';')[0];

            // With auth configured, public clients are allowed once authenticated
            var authed = new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/overview");
            authed.Headers.Add("Cookie", cookie);
            authed.Headers.Add("X-Forwarded-For", "203.0.113.50");
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(authed)).StatusCode);

            HttpResponseMessage? last = null;
            for (var i = 0; i < 11; i++)
            {
                last = await client.PostAsJsonAsync("/api/v1/auth/login", new { password = $"wrong-{i}" });
            }

            Assert.Equal((HttpStatusCode)429, last!.StatusCode);
            Assert.True(last.Headers.Contains("Retry-After"));

            // Even the right password is refused while locked out
            var lockedOut = await client.PostAsJsonAsync("/api/v1/auth/login", new { password = "correct-horse" });
            Assert.Equal((HttpStatusCode)429, lockedOut.StatusCode);
        });
    }

    private static async Task WithServerAsync(Dictionary<string, string?> env, Func<HttpClient, Task> body)
    {
        var tempDataDir = Path.Combine(Path.GetTempPath(), $"tn-sec-e2e-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDataDir);
        var previous = AuthEnvVars.ToDictionary(k => k, Environment.GetEnvironmentVariable);

        try
        {
            foreach (var key in AuthEnvVars)
            {
                Environment.SetEnvironmentVariable(key, null);
            }

            Environment.SetEnvironmentVariable("TIMENOTCH_DATA_DIR", tempDataDir);
            foreach (var (key, value) in env)
            {
                Environment.SetEnvironmentVariable(key, value);
            }

            await using var factory = new WebApplicationFactory<Program>();
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            await body(client);
        }
        finally
        {
            foreach (var (key, value) in previous)
            {
                Environment.SetEnvironmentVariable(key, value);
            }

            try
            {
                Directory.Delete(tempDataDir, recursive: true);
            }
            catch (IOException)
            {
                // SQLite WAL handles may linger briefly on some platforms.
            }
        }
    }
}
