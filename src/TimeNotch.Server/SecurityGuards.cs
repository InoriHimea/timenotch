// SPDX-License-Identifier: AGPL-3.0-or-later
// SPDX-FileCopyrightText: Copyright (C) 2026 InoriHimea and contributors

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace TimeNotch.Server;

/// <summary>
/// Secure-by-default network guard. When no authentication is configured, TimeNotch only serves its API to
/// loopback / private LAN / CGNAT (Tailscale) / IPv6 ULA clients. Requests whose direct peer or any forwarded
/// hop (X-Forwarded-For, X-Real-IP, CF-Connecting-IP, Forwarded) is a public address are rejected, so a
/// reverse proxy or tunnel that exposes an unauthenticated instance to the internet fails closed.
/// </summary>
public sealed class NetworkAccessGuard
{
    public const string AllowPublicEnvVar = "TIMENOTCH_ALLOW_PUBLIC_UNAUTHENTICATED";

    public NetworkAccessGuard(bool? allowPublicUnauthenticated = null)
    {
        AllowPublicUnauthenticated = allowPublicUnauthenticated
                                     ?? IsTruthy(Environment.GetEnvironmentVariable(AllowPublicEnvVar));
    }

    public bool AllowPublicUnauthenticated { get; }

    /// <summary>
    /// Returns true when the request originates (directly and through every declared proxy hop) from a
    /// non-public network.
    /// </summary>
    public static bool IsPrivateNetworkRequest(HttpContext context)
    {
        var remote = context.Connection.RemoteIpAddress;

        // In-process TestServer / Unix sockets have no remote IP: treat as local.
        if (remote is not null && !IsPrivateOrLocal(remote))
        {
            return false;
        }

        foreach (var hop in EnumerateForwardedAddresses(context.Request.Headers))
        {
            if (!IPAddress.TryParse(hop, out var ip))
            {
                // Unparseable/obfuscated hop identifiers ("unknown", "_hidden") cannot be proven private.
                return false;
            }

            if (!IsPrivateOrLocal(ip))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsPrivateOrLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10 ||                                   // 10.0.0.0/8
                   (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||    // 172.16.0.0/12
                   (b[0] == 192 && b[1] == 168) ||                 // 192.168.0.0/16
                   (b[0] == 169 && b[1] == 254) ||                 // 169.254.0.0/16 link-local
                   (b[0] == 100 && b[1] >= 64 && b[1] <= 127);     // 100.64.0.0/10 CGNAT (Tailscale)
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            return address.IsIPv6LinkLocal ||
                   (b[0] & 0xFE) == 0xFC;                          // fc00::/7 unique local
        }

        return false;
    }

    internal static IEnumerable<string> EnumerateForwardedAddresses(IHeaderDictionary headers)
    {
        foreach (var name in new[] { "X-Forwarded-For", "X-Real-IP", "CF-Connecting-IP", "True-Client-IP" })
        {
            foreach (var value in headers[name])
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    yield return StripPort(part);
                }
            }
        }

        // RFC 7239: Forwarded: for=192.0.2.60;proto=http, for="[2001:db8::1]:4711"
        foreach (var value in headers["Forwarded"])
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            foreach (var element in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                foreach (var pair in element.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (pair.StartsWith("for=", StringComparison.OrdinalIgnoreCase))
                    {
                        yield return StripPort(pair[4..].Trim('"'));
                    }
                }
            }
        }
    }

    private static string StripPort(string raw)
    {
        var s = raw.Trim().Trim('"');
        if (s.StartsWith('['))
        {
            var close = s.IndexOf(']');
            return close > 0 ? s[1..close] : s;
        }

        // IPv4 with port ("1.2.3.4:5678"); bare IPv6 contains multiple colons and is left untouched.
        var firstColon = s.IndexOf(':');
        if (firstColon > 0 && firstColon == s.LastIndexOf(':'))
        {
            return s[..firstColon];
        }

        return s;
    }

    private static bool IsTruthy(string? raw)
        => !string.IsNullOrWhiteSpace(raw) &&
           (raw.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) ||
            raw.Trim() == "1" ||
            raw.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// In-memory per-client failed login throttle (sliding window). Successful logins clear the client's record.
/// </summary>
public sealed class LoginAttemptThrottle
{
    private readonly int _maxFailures;
    private readonly TimeSpan _window;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _failures = new(StringComparer.Ordinal);

    public LoginAttemptThrottle(int maxFailures = 10, TimeSpan? window = null, Func<DateTimeOffset>? clock = null)
    {
        _maxFailures = Math.Max(1, maxFailures);
        _window = window ?? TimeSpan.FromMinutes(15);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public bool IsLockedOut(string clientKey, out TimeSpan retryAfter)
    {
        retryAfter = TimeSpan.Zero;
        if (!_failures.TryGetValue(clientKey, out var queue))
        {
            return false;
        }

        lock (queue)
        {
            Prune(queue);
            if (queue.Count < _maxFailures)
            {
                return false;
            }

            retryAfter = queue.Peek() + _window - _clock();
            if (retryAfter < TimeSpan.Zero)
            {
                retryAfter = TimeSpan.Zero;
            }

            return true;
        }
    }

    public void RecordFailure(string clientKey)
    {
        var queue = _failures.GetOrAdd(clientKey, _ => new Queue<DateTimeOffset>());
        lock (queue)
        {
            Prune(queue);
            queue.Enqueue(_clock());
        }

        // Opportunistic cleanup to bound memory under credential-stuffing from many addresses.
        if (_failures.Count > 4096)
        {
            foreach (var (key, q) in _failures)
            {
                lock (q)
                {
                    Prune(q);
                    if (q.Count == 0)
                    {
                        _failures.TryRemove(key, out _);
                    }
                }
            }
        }
    }

    public void Reset(string clientKey) => _failures.TryRemove(clientKey, out _);

    public static string ClientKey(HttpContext context)
        => context.Connection.RemoteIpAddress?.ToString() ?? "local";

    private void Prune(Queue<DateTimeOffset> queue)
    {
        var cutoff = _clock() - _window;
        while (queue.Count > 0 && queue.Peek() < cutoff)
        {
            queue.Dequeue();
        }
    }
}
