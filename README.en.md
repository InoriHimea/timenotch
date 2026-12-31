# TimeNotch

**Standalone media timeline sync hub** — detect, refine and govern **Intro / Credits / Recap / Preview** segments once, then deliver them to every player you run: **Jellyfin, Silo, Tofa, and Kodi / Infuse (`.edl`)**.

[![Version](https://img.shields.io/badge/Version-1.2.10-10b981.svg)](./CHANGELOG.md)
[![License: AGPL v3](https://img.shields.io/badge/License-AGPL_v3-0b0d12.svg)](./LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-06b6d4.svg)](https://dotnet.microsoft.com/)

[中文文档](./README.md) · [Changelog](./CHANGELOG.md) · [Contributing](./CONTRIBUTING.md) · [Security](./SECURITY.md)

---

## Screenshots

| Control Tower Overview | Poster Wall & Review Queue |
| :---: | :---: |
| ![TimeNotch Overview](./docs/assets/screenshot-overview.png) | ![TimeNotch Library](./docs/assets/screenshot-library.png) |

| Frame-Accurate Cinema Workbench | Multi-Player Delivery Policies |
| :---: | :---: |
| ![TimeNotch Cinema Workbench](./docs/assets/screenshot-workbench.png) | ![TimeNotch Connections](./docs/assets/screenshot-connections.png) |

---

## Why TimeNotch?

If you run more than one media server or client, every one of them keeps its own (often inconsistent) idea of where the opening and ending are. Just as [CrossWatch](https://github.com/cenodude/CrossWatch) centralizes *watch state*, TimeNotch is the **single source of truth for skip segments**:

- **Analyze once, deliver everywhere.** Run Chromaprint audio fingerprinting, keyframe/black-frame vision, embedded chapters and CJK subtitle cues on one node (GPU optional). The library stores lossless *canonical* timestamps; each player receives a tailored projection (per-kind offsets, `duration − 5s` guardrails, first-episode rules, Silo `Credits → recap` mapping to avoid its autoplay overlay).
- **Provenance-aware arbitration.** Every segment records where it came from — `ManualUser` > `CentralRegistry` > embedded chapters > high-confidence Chromaprint > `ExternalSeed` > other local analysis > third-party platforms — plus the source duration (±1.5 s buckets) so BD and TV/Web releases never get mixed up. Your manual edits always win.
- **Season consensus.** Multi-episode fingerprint voting, silence/black-frame *snap-to-cut*, and sanity guardrails filter drifted legacy `.edl` seeds and noisy community guesses.
- **New files are processed instantly.** File-system watchers (local), lightweight polling (NFS/SMB) and Jellyfin / Sonarr / TMM webhooks analyze only the new episode, borrowing the rest of the season as fingerprint context.
- **Cinema workbench.** A poster wall plus a full-screen player with frame-level IN/OUT handles, live "Skip Intro" preview, batch season nudges, undo/redo and audit history.
- **Delivery reconciliation.** Read back what each player actually stores, detect drift/missing/extra segments and repair in one click.
- **Shared central registry.** A zero-config, GitHub Pages–hosted static registry ([InoriHimea/timenotch-registry](https://github.com/InoriHimea/timenotch-registry)) back-fills timestamps before local analysis; sanitized pushes are opt-in.
- **Microkernel with 7 plugin axes** (storage, data store, metadata, analyzers, registry, connectors, triggers/notifications) loadable as .NET DLLs or language-agnostic HTTP/JSON manifests.

## Supported Targets

| Player / format | Delivery | Read-back & seed import |
| :--- | :--- | :--- |
| Jellyfin (Media Segments; writes via the `/MediaSegmentsApi` endpoint) | ✅ | ✅ |
| Silo | ✅ (incl. `Credits → recap`) | ✅ |
| Tofa | ✅ | ✅ |
| Kodi / Infuse `.edl` sidecars | ✅ | ✅ (inverse offset restore) |

Community sources: AniSkip, TheIntroDB, IntroDB. Metadata: TMM/Kodi `.nfo`, TMDB (optional key), AniList, Bangumi, Jikan, TVMaze.

## Quick Start (Docker)

```yaml
services:
  timenotch:
    image: ghcr.io/inorihimea/timenotch:latest
    container_name: timenotch
    ports:
      - "5180:5180"
    volumes:
      - ./config:/config            # database, .master.key, .session.key, plugins, backups
      - /path/to/media:/media:ro    # your library (read-only is fine; .edl delivery needs rw)
    environment:
      TIMENOTCH_ADMIN_PASSWORD: "change-me"   # strongly recommended
    restart: unless-stopped
```

Open `http://<host>:5180`, add a storage mount, run the first scan, then add your player connectors. Unraid users can import [`deploy/unraid/timenotch-ca.xml`](./deploy/unraid/timenotch-ca.xml) (`:latest`) or [`deploy/unraid/my-timenotch.xml`](./deploy/unraid/my-timenotch.xml) (pinned release); a fuller compose file (PostgreSQL, VAAPI / NVIDIA NVDEC, proxy) lives in [`deploy/docker-compose.unraid.yml`](./deploy/docker-compose.unraid.yml). See [`docs/LAUNCH_AND_CA.md`](./docs/LAUNCH_AND_CA.md) for Unraid Community Applications details.

> [!IMPORTANT]
> **Secure by default (≥ 1.2.0):** with no password/API key configured, the API only answers loopback, private LAN and Tailscale clients; requests forwarded from the public internet by a reverse proxy or tunnel get HTTP 403. Set `TIMENOTCH_ADMIN_PASSWORD` (and `TIMENOTCH_WEBHOOK_SECRET` for webhooks) before exposing TimeNotch remotely. See [SECURITY.md](./SECURITY.md).

## Key Environment Variables

| Variable | Default | Purpose |
| :--- | :--- | :--- |
| `TIMENOTCH_DATA_DIR` | `./data` (`/config` in Docker) | Persistent data directory |
| `TIMENOTCH_ADMIN_PASSWORD` | — | Web login password (signed session cookie, login rate limited) |
| `TIMENOTCH_API_KEY` | — | API key via `X-Api-Key`, `Bearer` or `?apiKey=` |
| `TIMENOTCH_WEBHOOK_SECRET` | — | Required on inbound `/api/v1/webhooks/{source}` from untrusted networks |
| `TIMENOTCH_ALLOW_PUBLIC_UNAUTHENTICATED` | `false` | **Not recommended.** Allow unauthenticated public access |
| `TIMENOTCH_CORS_ORIGINS` | — | Comma-separated cross-origin allow-list (same-origin only by default) |
| `TIMENOTCH_DATASTORE` | `sqlite` | `sqlite` (WAL) or `postgres` |
| `TIMENOTCH_POSTGRES_CONNECTION` / `TIMENOTCH_POSTGRES_SCHEMA` | — | PostgreSQL connection and optional dedicated schema |
| `TIMENOTCH_REGISTRY_REPO` / `TIMENOTCH_REGISTRY_TOKEN` | official registry / — | Custom registry mirror; fine-grained PAT enables sanitized pushes |
| `TIMENOTCH_REGISTRY_AUTO_PULL` / `TIMENOTCH_REGISTRY_AUTO_PUSH` | `true` / `false` | Registry back-fill before analysis / scheduled pushes |
| `TIMENOTCH_TMDB_API_KEY` | — | Optional TMDB key for artwork |
| `TIMENOTCH_BACKUP_INTERVAL_HOURS` / `TIMENOTCH_BACKUP_RETENTION_COUNT` | — | SQLite online hot backups |

The full list (with Chinese descriptions) is in the [Chinese README](./README.md#环境变量与-postgresql-切换).

## Building from Source

```bash
pnpm --dir web install && pnpm --dir web build   # static console -> src/TimeNotch.Server/wwwroot
dotnet test TimeNotch.sln
dotnet run --project src/TimeNotch.Server         # http://localhost:5180
```

See [CONTRIBUTING.md](./CONTRIBUTING.md) for the development workflow.

## Roadmap

Current focus (see [`feature.md`](./feature.md), Chinese): secure defaults and community infrastructure → a real-world golden dataset with analyzer-level regression → a contribution & trust model for the central registry → Unraid Community Applications and a pull-based Jellyfin provider. New extension axes (WebDAV/S3, Plex, Telegram/ntfy) are driven by real user demand — open a feature request describing your setup.

## License & Credits

TimeNotch is licensed under the **[GNU AGPL-3.0-or-later](./LICENSE)**. Analyzer algorithms, CJK subtitle enhancements and community-source adapters are adapted from GPL-3.0 projects, combined under GPLv3 §13 with original notices preserved — see [THIRD_PARTY_NOTICES.md](./THIRD_PARTY_NOTICES.md):

- [intro-skipper/intro-skipper](https://github.com/intro-skipper/intro-skipper) & ConfusedPolarBear (GPL-3.0)
- [InoriHimea/intro-skipper](https://github.com/InoriHimea/intro-skipper) (GPL-3.0)
- [CrossWatch](https://github.com/cenodude/CrossWatch) (MIT, architectural inspiration)
- Jellyfin, Silo, Tofa, tinyMediaManager, FFmpeg / Chromaprint, AniSkip / TheIntroDB / IntroDB / ARM
