# Security Policy

## Supported Versions

Only the latest minor release line receives security fixes.

| Version | Supported |
| :--- | :--- |
| 1.2.x | ✅ |
| < 1.2 | ❌ — please upgrade (see advisory below) |

## Reporting a Vulnerability

**Please do not open public issues for security problems.**

Report privately via GitHub **[Private Vulnerability Reporting](https://github.com/InoriHimea/timenotch/security/advisories/new)** (Security tab → "Report a vulnerability"). Include:

- affected version / image digest and deployment shape (Docker, Unraid, reverse proxy, tunnel);
- reproduction steps or a proof of concept;
- impact assessment (what an attacker can read, change or execute).

You can expect an acknowledgement within **7 days**. Fixes are released as patch versions with a GitHub Security Advisory crediting the reporter (unless you prefer to stay anonymous).

## Deployment Hardening Checklist

TimeNotch manages your media library paths, player API tokens and SMB credentials. Treat it like any other admin console:

1. **Set `TIMENOTCH_ADMIN_PASSWORD` and/or `TIMENOTCH_API_KEY`** before exposing the service beyond your LAN. Without them, TimeNotch (≥ 1.2.0) only answers loopback / private-network / Tailscale clients and rejects proxied public traffic with HTTP 403.
2. **Set `TIMENOTCH_WEBHOOK_SECRET`** if Jellyfin / Sonarr / TMM webhooks traverse untrusted networks.
3. **Terminate TLS** at a reverse proxy (Caddy, Nginx Proxy Manager, Traefik, Cloudflare Tunnel) for any remote access.
4. **Back up `/config`**, but never publish `.master.key` (encrypts stored credentials) or `.session.key` (signs login sessions).
5. Do **not** set `TIMENOTCH_ALLOW_PUBLIC_UNAUTHENTICATED=true` unless another layer (VPN, SSO proxy) authenticates every request.

## Known Advisories

### Session cookie forgery in versions < 1.2.0

Versions before 1.2.0 derived the session-cookie signing key from the *path* of `.master.key` (e.g. `/config/.master.key`) rather than from secret material. Because the source code is public, anyone able to reach an instance with `TIMENOTCH_ADMIN_PASSWORD` set could forge a valid login cookie. **Upgrade to 1.2.0 or later**; the new release signs sessions with a random per-installation `.session.key` bound to the current admin password, and all old sessions are invalidated on upgrade (users simply log in again).

Instances that used `TIMENOTCH_API_KEY` (header/query key) were not affected by the cookie forgery. Instances with no auth configured were openly accessible by design in < 1.2.0.
