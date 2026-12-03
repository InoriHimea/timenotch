# Changelog

All notable changes to **TimeNotch** are documented in this file.

## [1.0.0] - 2026-12-03

First full-featured, production-ready release of **TimeNotch** (Standalone Media Timeline Sync Hub).

### Added

- **Microkernel & 7-Axis SPI Architecture (`F-001`)**:
  - Zero-dependency `TimeNotch.Contracts` and pure `TimeNotch.Core` host with 5-tier provenance arbitration (`ManualUser` > `CentralRegistry` > `ExternalSeed` > `LocalAnalysis` > `ThirdPartyPlatform`), `±1500ms` duration variant isolation, tombstone protection, and `.NET AssemblyLoadContext` + `HTTP/JSON` dual-mode plugin loading.
- **Multi-Modal Local Analyzers & Seed Importers (`F-002`)**:
  - Embedded chapter analyzer, Chromaprint audio fingerprint analyzer, keyframe visual/credits analyzer, CJK anime preview/recap subtitle analyzer, anime preview deriver, community fallback chain (`IntroDB`, `TheIntroDB`, `AniSkip + ARM`), TMM/Kodi `.nfo` metadata parser, and `.edl` seed importer with inverse-offset & tail-buffer (`-5s`) restoration.
- **Per-Player Delivery Policy Pipeline (`F-003`)**:
  - Lossless canonical timestamps transformed per connector on delivery: Jellyfin, Silo (`Credits → recap` pure-skip mode), Tofa (`Credits → outro`), and ownership-protected `.edl` sidecars; global and per-kind start/end offsets, `OutroTailBufferSeconds` guardrail, `FirstEpisodeIntroMode` (`Normal` / `SuppressSkip` / `MarkerOnly`), and idempotent payload-hash journals.
- **Zero-Cost Git + GitHub Pages Central Registry (`F-004`)**:
  - Path/secret-sanitized deterministic JSON season packs sharded by `tmdb / bangumi / tvdb`, single-commit atomic Git Trees push, `±1500ms` duration variant pull, and `deploy/registry-template/` GitHub Actions site builder.
- **Asynchronous Background Job Coordinator (`F-006`)**:
  - FIFO single-worker `BackgroundJobCoordinator` with live progress tracking, cooperative cancellation (`POST /api/v1/jobs/{id}/cancel`), kind-specific deduplication, and non-blocking `/jobs/scan`, `/jobs/project-all`, `/jobs/pull-seeds/{id}`, and `/jobs/registry-push` endpoints.
- **Pull Existing Player Seeds (`F-007`)**:
  - `POST /api/v1/connectors/{id}/pull-seeds` and async `POST /api/v1/jobs/pull-seeds/{id}` plus Web UI Pull Seeds modal with inverse-offset & tail-5s restoration options, merging candidates safely without overwriting `ManualUser` locks, tombstones, or existing local analysis candidates.
- **Scheduled Central Registry Auto-Push & Multi-Channel Notifications (`F-008`)**:
  - `RegistryBatchSyncHostedService` periodic auto-push (zero-diff skip) and built-in **Gotify**, **Discord**, and **Generic Webhook** sanitized event notification channels (`/api/v1/notifications` CRUD + test delivery) with Web UI configuration.
- **CrossWatch-Style Interactive Web Console (`F-005`, `F-009`)**:
  - Dark Glass / Light Frosted modes + 6 aurora accent themes with zero-FOUC persistence and mobile floating bottom Dock.
  - Series-grouped library view, Broadcast NLE Workbench with live FFmpeg frame preview, draggable IN/OUT handles, and keyboard shortcuts (`[`/`]`/`,`/`.`, `ArrowLeft`/`ArrowRight`, `Cmd+S`, `Esc`).
  - Independent filterable Projection Journal drawer, top-bar Job Queue history popover, Per-Kind Offset policy editor, interactive HTTP/JSON external plugin registration with `data/plugins/*.plugin.json` persistence, and Webhook URL generator with live quiet-period queue panel.
- **PostgreSQL Data Store Plugin (`F-010`)**:
  - `src/Plugins/TimeNotch.Data.Postgres` (`Npgsql.EntityFrameworkCore.PostgreSQL`) with JSONB columns, retry-on-failure, custom schema support (`TIMENOTCH_POSTGRES_SCHEMA`), and idempotent `IF NOT EXISTS` initialization for shared PostgreSQL 15/16/17 instances via `TIMENOTCH_DATASTORE=postgres`.
- **Unraid & Container Deployment Templates**:
  - Multi-stage `deploy/Dockerfile`, `deploy/docker-compose.unraid.yml`, and Unraid Docker Manager XML template `deploy/unraid/my-timenotch.xml`.

### Fixed

- Fixed ASP.NET Core static route middleware ordering so `MapFallbackToFile("{*path:nonfile}")` never intercepts exported Next.js subroutes (`/library/`, `/connections/`, `/registry/`, `/plugins/`).
- Wrapped custom CSS classes in Tailwind v4 `@layer components` / `@layer base` so utility classes (`absolute`, `pl-10`, `p-0`, compact padding) take proper precedence.
- Improved Light-mode `ProviderBadge` contrast and mobile (`390px`) header spacing / grid `minmax(0, 1fr)` overflow handling across all 5 routes.
- Fixed `QuietPeriodSchedulerHostedService` to avoid draining/dropping matured webhook events while a scan is already running, and fixed `ProjectAllFilesAsync` retry failure counting.
