# Changelog

All notable changes to **TimeNotch** are documented in this file.

## [1.2.10] - 2026-12-31

Improved post-ED preview title-card splitting for dialogue-overlaid endings and single-file incremental rebuilds.

### Fixed

- **Dialogue-Overlaid ED Tail-Preview Split & Single-File Corroboration (`ChromaprintSeasonAnalyzer` v1.7.1)**:
  - Lowered `TailPreviewMinCombinedCreditsSeconds` from `92.5s` to `82.0s` (while keeping the `>= 75.0s` pre-split Credits guardrail, `>= 0.8s` silence valley, `>= 1.8s` post-silence active audio, and multi-episode duration consistency check) so episodes whose opening 3–10 seconds of ED music are masked by dialogue still cleanly split out recurring 3–20s post-ED next-episode preview cards instead of swallowing them to EOF (which caused `-5s` end offsets to land past the real ED end).
  - Added lightweight bounded sibling tail-silence corroboration (probing up to 3 nearby EOF-pinned siblings' final 22s without mutating non-target files) when a single-file or incremental rebuild detects a swallowed tail preview while prior siblings still hold legacy unsplit EOF Credits.

## [1.2.9] - 2026-12-30

Extended finale song multi-lag Chromaprint stitching (for Verse 2 / bridge insertions), fansub absolute episode filename parsing & self-healing metadata refresh, and broader community boundary cross-checking.

### Added

- **Multi-Lag Extended Song Stitching (`ChromaprintSeasonAnalyzer` v1.7.0)**:
  - Enabled `allowExtendedStitch` on Credits and OP-as-ED matching so finale episodes that play an extended full-version edit of the OP/ED (e.g. Verse 1 + Chorus 1 → 20–55s inserted Verse 2/bridge → Final Chorus tail + Outro shifted by +10–80s) automatically stitch both high-confidence lag runs (`>= 12s`, `Confidence >= 0.82`, monotonic progression toward the reference song tail/head) instead of truncating halfway through the credits roll, tagged `extended-stitch` in provenance.
- **Extended Credits Community Cross-Check (`TimeNotchEngine`)**:
  - Expanded community source cross-checking beyond short local segments (`< 70s` Credits / `< 65s` Intro) to also cross-verify unusually long (`> 102s`) or `extended-stitch` local Credits against community sources.

### Fixed

- **Fansub Filename Episode Parsing & Self-Healing Metadata Refresh (`NfoMetadataPlugin` / `TimeNotchEngine`)**:
  - Fixed `FilenameParser` so common fansub release names like `[ANi] Title - 12 [1080P][Baha]...`, `[SubsPlease] Title - 28v2 (1080p)`, `[VCB-Studio] Title [04]`, `EP12`, and `第12话` reliably extract `EpisodeNumber` before `.nfo` sidecars exist, while iterating past year tags (`[2026]`) and rejecting resolution/codec/decimal tokens (`1080P`, `HEVC-10bit`, `12.5`, `2nd`).
  - Added mount fallback on scoped single-file scans, `EpisodeProviderIds` preservation on re-ingest, and change detection whenever a previously `null` `SeasonNumber`/`EpisodeNumber` resolves to a concrete value so incremental scans self-heal missing metadata, community lookups, and Jellyfin bindings automatically.
- **Audio Lead-In vs Visual Credits Arbitration Guard (`ArbitrationAdvisoryBuilder`)**:
  - Prevented extended pure-audio Chromaprint matches starting over a closing scene or title card from being misclassified as a two-part Double-ED plan when compared against community/curated visual credits; they now cleanly surface as standard cross-source manual arbitration options.

## [1.2.8] - 2026-12-28

Automatic OP-as-ED cross-window audio detection for anime premieres & finales, extended epilogue tolerance for strong black-background visual credits rolls, and arbitration summary decimal formatting fix.

### Added

- **OP-as-ED Cross-Window Audio Fingerprint Fallback (`ChromaprintSeasonAnalyzer` v1.6.0)**:
  - When an episode (commonly anime Episode 1 or Season Finale) omits the regular ED song and instead plays the season's OP theme over ending credits, `ChromaprintSeasonAnalyzer` now reuses already-cached sibling `intro` fingerprints at zero extra FFmpeg decode cost to match `creditsWindow ↔ sibling.introWindow`, strictly gated by sibling verified OP reciprocal overlap, `>= 45s` duration, and multi-partner corroboration (or 1 partner in 2-episode seasons), tagged `op-as-ed` in provenance.
- **Extended Epilogue Tolerance & Multi-Run Roll Selection (`KeyframeCreditsAnalyzer` v1.1.0)**:
  - Fixed `DetectCreditsFromKeyframePages` so a stray dark transition frame inside a post-ED epilogue no longer overwrites a preceding contiguous black-background staff roll.
  - Extended post-credits epilogue tail tolerance from `45s` / `65s` to `135s` exclusively for strong, dense black-background finale rolls (`>= 55s` span, high roll-frame/black coverage on `>= 20m` episodes) while keeping strict `45s` limits for short runs.

### Fixed

- **Arbitration Mismatch Summary Decimal Formatting (`ArbitrationAdvisoryBuilder`)**:
  - Fixed `{ds:0.1}` / `{de:0.1}` custom numeric format typo in `ReasonSummary` to `{ds:0.0}` / `{de:0.0}` (`CultureInfo.InvariantCulture`).

## [1.2.7] - 2026-12-27

Cross-source mismatch detection with guided manual arbitration across credible sources, plus automatic double-ED (two-part finale credits) split detection and multi-mode skip strategies (`SkipBoth`, `SkipFirstOnly`, `SkipSecondOnly`, `PromptManual`).

### Added

- **Cross-Source Credible Mismatch Detection & Guided Manual Arbitration (`ProvenanceArbiter`, `ArbitrationAdvisoryBuilder`, `TimeNotchEngine`)**:
  - Extended `ProvenanceArbiter` with `CrossTierConflictThresholdSec` (`12s`) so material divergence between credible sources across provenance tiers (e.g. local `Chromaprint` vs `TheIntroDB`/`IntroDB`/`AniSkip` or `CentralRegistry`, excluding legacy `.edl` noise) automatically flags `Conflicted` and queues the episode for manual review.
  - Extended `TimeNotchEngine` to automatically cross-check community sources on normal-length episodes (`>= 15m`) whose local `Credits` (`< 70s`) or `Intro` (`< 65s`) appears truncated, surfacing alternative credible sources instead of silently hiding them.
  - Added `arbitrationAdvisories` and `doubleCreditsSkipStrategy` to `GET /api/v1/files/{id}` with ranked credible source options, start/end deltas, and diagnostic summaries.
- **Double-ED Detection & Multi-Mode Skip Strategies (`DoubleCreditsSkipStrategy`, `ArbitrationAndDoubleEdPanel`)**:
  - Added `ArbitrationAdvisoryBuilder.DetectDoubleCreditsPlan` to recognize both composite+narrow and adjacent two-part finale credits, with targeted narrow-window FFmpeg black+silence transition probing (`ParseBestTransitionCutFromFfmpegStderr`) persisted via `double-ed-split=` metadata for zero-overhead UI reload.
  - Added global `DoubleCreditsSkipStrategy` setting (`PromptManual` / `SkipBoth` / `SkipFirstOnly` / `SkipSecondOnly`) in `/settings` and an interactive **Manual Arbitration & Double-ED Skip Strategy** panel in `Workbench` (`全跳过` / `只跳过第一段` / `只跳过第二段`, playhead custom split point, plus one-click preview and adopt-and-lock for any credible source).

## [1.2.6] - 2026-12-27

Eliminates Chromaprint false-positive Intro/Credits hits on OP-less or ED-less episodes caused by publisher bumpers + incidental BGM matches, stale renamed ghost fingerprint cache rows, or multi-version duplicate audio tracks.

### Fixed

- **Chromaprint Reciprocal Partner Corroboration & Multi-Episode Isolated Outlier Guard (`ChromaprintSeasonAnalyzer` v1.5.0)**:
  - Split Intro and Credits consensus selection into a two-pass in-memory verification step before FFmpeg boundary snapping: `FilterNonReciprocalPartnerMatches` drops any pairwise match whose partner interval (`RhsStartSeconds..RhsEndSeconds`) fails to substantively overlap that partner's own persisted or consensus OP/ED region (preventing an OP-less episode from matching a sibling's non-OP publisher bumper + opening BGM when that sibling's actual OP sits elsewhere).
  - Added `IsIsolatedShortSeasonOutlier` to reject single-partner short matches (`< 45s` and `< 55%` of the season's established `>= 3`-episode median OP/ED duration), blocking two OP-less/ED-less episodes from mutually validating an incidental bumper/BGM clip while preserving 2-episode newly airing starts, 2-cour full-length OP2/ED2 switches, whole-season short OPs, and multi-partner dialogue-overlaid OP matches.
  - Hardened `GetOrExtractFingerprintAsync` to refuse serving cached `AudioFingerprints` rows whose `CanonicalPath` no longer exists on disk (preventing renamed/deleted ghost rows from self-matching their renamed file bit-for-bit), and added `IsSameLogicalEpisode` + `IsFullWindowDuplicateAudio` guards to skip cross-comparing multi-version or identical-track duplicates of the same episode.

## [1.2.5] - 2026-12-26

Weekly airing season-gap auto-backfill, persistent SQLite/PostgreSQL Chromaprint fingerprint caching (eliminating spun-down Unraid array disk wakeups), Jellyfin anti-cross-series target matching, and upstream `intro-skipper` core analyzer & FFmpeg hardening (`#1175`, `#1176`, `#1199`, `#1208`, `#1210`).

### Added

- **Persistent Chromaprint Audio Fingerprint Cache & Target-Scoped Refinement (`ISegmentStore`, `SqliteDataStoreProvider`, `PostgresDataStoreProvider`, `ChromaprintSeasonAnalyzer` v1.4.0)**:
  - Added compact binary little-endian `uint[]` fingerprint caching (`AudioFingerprints` / `tn_audio_fingerprints`, keyed by `(MediaFileId, WindowKey)` and validated against `FileSizeBytes`, `LastWriteUtc`, and search window bounds) with automatic idempotent `CREATE TABLE IF NOT EXISTS` schema upgrades on existing v1.2.4 SQLite and PostgreSQL databases.
  - Added `TargetFileIds` to `AnalysisBatchContext` so reference sibling episodes that already hold `Intro`/`Credits` skip redundant outer-loop matching and FFmpeg `blackdetect`/`silencedetect` runs (while preserving their persisted tail-preview durations as read-only season corroboration), preventing spun-down Unraid array drives from waking up on every single incoming episode.
- **Weekly Airing & Cour-Transition Gap Auto-Backfill (`TimeNotchEngine`, `ChromaprintSeasonAnalyzer`)**:
  - When a newly landed episode (e.g. `S01E02` after lone `S01E01`, `S01E03` after a cold-open premiere, or cour-2 `E14` after `E13`) unlocks Chromaprint consensus for a previously ingested sibling still lacking `Intro` or `Credits` (and without a tombstone), `TimeNotchEngine` automatically promotes that sibling into backfill arbitration and multi-player projection without requiring a manual season rebuild.
- **Linux Intel/AMD VAAPI Hardware Decode Support for Video Analysis Scans (`FFmpegMediaProbeService`)**:
  - Extended `GetBestHwAccelArgsAsync` on Linux to detect non-NVIDIA Intel (`i915`/`xe`) and AMD (`amdgpu`) DRI render nodes for `blackdetect` and keyframe visual scans (alongside `TIMENOTCH_HWACCEL=vaapi`) with automatic software retry fallback.
- **Delivery Policy Offset Live Preview & Positive End-Offset Guard (`web/src/app/connections/page.tsx`)**:
  - Added `PolicyOffsetPreviewAndGuard` to both global and per-connector policy editors, rendering a real-time 23:40 OP/ED offset projection preview and a one-click sign-flip warning when a positive `EndOffsetSeconds` would cut into resumed episode content.

### Fixed

- **Jellyfin Anti-Cross-Series & Unscraped Filename Target Resolution (`JellyfinSegmentConnector`)**:
  - Added cached two-stage series resolution (matching `Series` by `TMDB/TVDB/IMDb` provider IDs, mapped root path, or normalized title, then resolving episodes under `ParentId={seriesId}`) so raw unscraped release filenames without `.nfo` still match reliably.
  - Hardened direct `/Items` fallback search to evaluate exact normalized `Path` / `RelativePath` across all returned items before considering `(Season, Episode)`, and added a `SeriesName` guard to prevent generic episode titles (e.g. `"第1话"` / `"Episode 1"`) from cross-matching an unrelated series' `S01E01`.
- **Cue-Relative Black-Run & Chapter End Detection for Subtitle Recaps (`SubtitleCueAnalyzer` v1.1.0, ported from upstream `intro-skipper` PR `#1199`)**:
  - Replaced hardcoded `StartSeconds + 45.0s` recap endings with embedded chapter marks and cue-relative black-transition scanning (ignoring opening title sequences at or before the recap cue and scanning `+2.0s` past the boundary so fades into an ensuing `Intro` count at their full duration).
- **FFmpeg Filter Log Isolation, `YAVG` Parsing & Dolby Vision RPU Retry (`FFmpegMediaProbeService`, ported from upstream `#1175` / `#1176` / `#1210`)**:
  - Fixed `SignalStatLineRegex` omitting `YAVG` (which previously kept `yAvg` permanently `null` during dark-roll classification).
  - Scoped `ParseSignalStatsOutput` strictly to the per-scan `[metadata@{token} @ ...]` filter instance (rejecting `key=value` frame metadata headers) and added `ParseBlackDetectOutput` context validation + `[0, durationSeconds]` range clipping so container `title` tags can no longer forge keyframes or black intervals.
  - Added automatic HEVC `-bsf:v filter_units=remove_types=62` retry when Dolby Vision RPU decoder warnings (`Unexpected RPU format`) corrupt adjacent FFmpeg filter log headers.
- **Non-Destructive Atomic Rebuild Guard (`TimeNotchEngine`, ported from upstream `#1208`)**:
  - Removed upfront DB segment erasure prior to analysis in `RebuildAuto` / `RebuildAll`; standing segments are now preserved in the database when a media file is offline/unreachable on a NAS mount or until per-file arbitration completes.

## [1.2.4] - 2026-12-14

Fix Chromaprint asymmetric OP/ED truncation on dialogue-overlaid seasons, add season-corroborated silence-separated short post-ED preview splitting, and unify short preview duration guardrails (`>= 3.0s`).

### Fixed

- **Chromaprint Overlap Clustering & Corroborated Outer-Envelope Consensus (`ChromaprintSeasonAnalyzer` v1.3.0)**:
  - Replaced center-only `±15s` clustering with overlap-aware connected-component clustering (`|centerA - centerB| <= tol` or overlap `>= 50%` of shorter match) so nested partner-truncated matches of the same OP/ED remain in one consensus cluster instead of discarding full-length matches.
  - Replaced naive boundary medians with strict-majority tight-band mode (`> 50%` within `2.0s`, defending against 1–2 pair silence or shared-preview bleeds) falling back to a 2-partner corroborated outer envelope when partner dialogue overlays cause asymmetric truncation, recovering full ~90s OPs on clean episodes.
- **Short Post-ED Preview Recognition & EOF Snap Guard (`ChromaprintSeasonAnalyzer`, `SegmentGuardrailProfile`, `SubtitleCueAnalyzer`, `AnimePreviewDeriverAnalyzer`, `ProvenanceArbiter`)**:
  - Updated `ShouldSnapCreditsToEof` to snap Credits to file EOF only when the matched region actually reaches near the end of Chromaprint's extracted fingerprint (`<= 1.25s`), preventing unique-audio 3–4s previews from being swallowed into Credits.
  - Added `TrySplitSwallowedTailPreview` + season-level `ConfirmSeasonTailPreviews` to split recurring silence-separated 3–20s next-episode preview cards (e.g. ~90s ED + `>= 0.8s` silence valley + ~5s preview card) that Chromaprint previously bridged into a single `~95s` EOF Credits block, emitting `analyzer.chromaprint_tail_preview` (`Preview`) ranked below embedded chapters and subtitle cues.
  - Aligned minimum `Preview` duration from `5.0s` to `3.0s` across `SegmentGuardrailProfile.PreviewMinSpanSec`, `SubtitleCueAnalyzer.MinimumPreviewSeconds`, and `AnimePreviewDeriverAnalyzer` to match `EmbeddedChapterAnalyzer`.
- **Central Registry Multi-File Variant Clustering & Deduplication (`GitHubRegistryPlugin`)**:
  - Updated `BuildSanitizedPacks` to cluster near-identical file durations (`±1500ms`) into a single variant bucket and deduplicate segments per `SegmentKind` (preferring `UserVerified` > higher `OriginKind` > higher `Confidence`), preventing duplicate kinds or colliding variant buckets when an episode has multiple video releases in the library.

## [1.2.3] - 2026-12-09

Fix VAAPI filter chain compatibility with open-source `intel-media-va-driver` (removes `scale_vaapi` VPP shader dependency).

### Fixed

- **VAAPI `h264_vaapi` Filter Chain (`MediaArtworkAndStreamService`)**:
  - Switched the VAAPI video filter from `format=nv12,hwupload,scale_vaapi=...` to `scale='min(1280,iw)':-2,format=nv12,hwupload`, eliminating `VAProfile is not supported` failures on Intel GPUs running Debian/Ubuntu's open-source `intel-media-va-driver` so `h264_vaapi` encodes directly on GPU with zero software fallback.

## [1.2.2] - 2026-12-09

Intel/AMD Linux VAAPI hardware transcoding fixes for dual-GPU hosts and full-pack zero-PAT registry export.

### Fixed

- **VAAPI Hardware Transcode Drivers & Dual-GPU DRI Node Selection**:
  - Bundled `intel-media-va-driver` and `mesa-va-drivers` on `linux/amd64` in `deploy/Dockerfile` so VAAPI works out of the box when `/dev/dri` is passed through.
  - Added `MediaArtworkAndStreamService.ResolveVaapiDevicePath` to inspect `/sys/class/drm/renderD*/device/driver` and automatically select the Intel (`i915`/`xe`) or AMD (`amdgpu`) render node on dual-GPU hosts where `/dev/dri/renderD128` belongs to NVIDIA, and prioritized `VAAPI` ahead of `QSV` in `Auto` mode for standard Linux containers.

### Added

- **Full Sanitized Registry Pack Export (`?all=true`)**:
  - Extended `POST /api/v1/registry/preview?all=true` to return all sanitized registry packs (without requiring `TIMENOTCH_REGISTRY_TOKEN`) for zero-PAT PR contributions.

## [1.2.1] - 2026-12-09

Real-world Silo v2 and Tofa v1 connector resolution fixes validated against live server OpenAPI specifications.

### Fixed

- **Silo v2 Target Resolution (`SiloSegmentConnector`)**:
  - Replaced the non-existent `/api/v2/search` lookup with Silo's official `/api/v2/admin/catalog/items?include_file_paths=true` + `/api/v2/admin/items/{id}/files` resolution (with short-lived in-memory caching, path/relative-path matching, `tmdb_id`/`tvdb_id`/`imdb_id` + `(season, episode)` matching, and normalized title matching, retaining `/api/v2/search` fallback for mocks).
- **Tofa v1 Profile Header, TMDB/Catalog Resolution & Direct Segments Endpoint (`TofaSegmentConnector`)**:
  - Attached `X-Profile-Id` header when `ProfileId` is configured.
  - Added primary exact lookup via `/api/v1/media/by-tmdb/{tmdb_id}` and cached `/api/v1/media/files` catalog index fallback (eliminating Traditional/Simplified Chinese search-title mismatches), plus direct `GET /api/v1/media/{media_file_id}/quickview/segments` reads in `PullExistingSegmentsAsync` and `PushSegmentsAsync`.

## [1.2.0] - 2026-12-09

Secure-by-default authentication & network hardening (`F-022`), open-source community infrastructure (`F-023`), data-driven guardrail profiles & review queue (`F-024`), and central registry PR validation (`F-025`).

### Security

- **Session Cookie Forgery Fix (`OptionalAuthService`)**:
  - Replaced the predictable `.master.key` file-path signing seed with a per-installation 32-byte random `.session.key` (`0600` permissions on POSIX) mixed with the SHA-256 digest of `TIMENOTCH_ADMIN_PASSWORD`, and upgraded session tokens to prefix `tn2` with a random per-token nonce. Rotating `TIMENOTCH_ADMIN_PASSWORD` now immediately invalidates all existing sessions, and pre-1.2.0 `tn1` cookies are rejected (users simply sign in again).
  - Hardened `.master.key` creation in `AesGcmSecretProtector` to `0600` on POSIX filesystems.
- **Secure-by-Default LAN-Only Access Guard (`NetworkAccessGuard`)**:
  - When neither `TIMENOTCH_ADMIN_PASSWORD` nor `TIMENOTCH_API_KEY` is configured, `/api/*` now only serves loopback, RFC 1918 private LAN, link-local, CGNAT (Tailscale `100.64.0.0/10`) and IPv6 ULA clients, inspecting both the peer IP and forwarded proxy headers (`X-Forwarded-For`, `X-Real-IP`, `CF-Connecting-IP`, `True-Client-IP`, RFC 7239 `Forwarded`). Public-network requests receive HTTP 403 (`networkRestricted: true`) and a clear lock screen in the Web console until auth is configured (or `TIMENOTCH_ALLOW_PUBLIC_UNAUTHENTICATED=true` is explicitly opted in).
  - Restricted the webhook auth exemption to inbound `POST /api/v1/webhooks/{source}` only so `GET /api/v1/webhooks/queue` remains protected by standard authentication.
- **CORS Allow-List & Login Rate Limiting**:
  - Replaced wildcard `AllowAnyOrigin()` CORS with same-origin-only by default, plus explicit `TIMENOTCH_CORS_ORIGINS` allow-listing (and automatic `:3000` dev server allowance in `Development`).
  - Added per-client sliding-window failed-login throttling (`LoginAttemptThrottle`: 10 failures per 15 minutes, returning HTTP 429 with `Retry-After`).

### Added

- **Community & Open-Source Documentation (`F-023`)**:
  - Added English README (`README.en.md`) cross-linked with `README.md`, `CONTRIBUTING.md`, `SECURITY.md` (with private vulnerability reporting and `< 1.2.0` session-cookie advisory), `CODE_OF_CONDUCT.md`, GitHub issue forms (detection accuracy with sanitized benchmark export, bug report, feature request) and PR template.
  - Updated `/api/v1/auth/status`, `/api/v1/system/metrics`, `OperationsAndSecuritySection`, `AppShell`, `deploy/docker-compose.unraid.yml`, and `deploy/unraid/my-timenotch.xml` to reflect LAN-only and public-unauthenticated states.
- **Data-Driven Guardrail Profiles, Golden Fixtures & Review Queue (`F-024`)**:
  - Centralized `ProvenanceArbiter` thresholds into `SegmentGuardrailProfile` (`Anime` / `Series` / `Movie`, auto-resolved by media kind & duration) and exposed `GET /api/v1/settings/guardrail-profiles`.
  - Extended `AccuracyBenchmarkRunner` with `ParseDatasetJson`, `CompareProfiles` (A/B before/after F1/MAE/mismatch deltas), and auto-discovered `tests/TimeNotch.Tests/Fixtures/*.golden.json` regression fixtures (`realworld-regressions.golden.json` covering v1.0.1–v1.1.4 production pitfalls across Anime, 45-min TV Series, and Movies).
  - Added prioritized Review Queue (`GET /api/v1/segments/review-queue` + "待复核" view in `/library/`) ordering `Conflicted` → `LowConfidence` → `Uncovered` items with one-click jump into the Workbench so manual fixes feed directly into golden exports.
- **Central Registry PR Validation & Trust Model (`F-025` Foundation)**:
  - Added `deploy/registry-template/scripts/validate-registry.mjs` (+ `validate-registry.test.mjs` & `.github/workflows/validate-pr.yml`) enforcing strict schema, privacy/leak checks, duration bounds, positional guardrails, cross-kind overlap checks, `±1500ms` variant-bucket collision detection, and Markdown trust summaries on every PR and before Pages publish; added `verified_segment_count` / `trust_tier` to `catalog.json`.

## [1.1.4] - 2026-12-09

Legacy catalog duration self-healing and upstream `intro-skipper` Chromaprint hop precision fix.

### Fixed

- **Legacy Catalog `DurationMs` Self-Healing**:
  - Updated `ChapterAnalyzer` (`LocalMultiModalAnalyzers.cs`) and `TimeNotchEngine.cs` so re-scanning or running `RebuildAuto` on previously ingested files with stale/inflated `DurationMs` (deviation `> 2s`) persists the corrected stream duration back to the catalog and refreshes in-flight season context before arbitration.
- **Chromaprint Hop Constant Precision (ported from `intro-skipper` `1380a65` / `f011738`)**:
  - Updated `FFmpegMediaProbeService.ChromaprintSampleDuration` from `4096.0 / 11025.0 / 3.0` to Chromaprint's exact integer hop `1365.0 / 11025.0` (`≈ 0.12381s`), eliminating ~0.15s linear drift across a 10-minute fingerprint window.

## [1.1.3] - 2026-12-09

Malformed MKV duration immunity, Commercial/Recap/Preview arbitration guardrails, and Workbench ruler polish.

### Fixed

- **Inflated MKV Container Duration Immunity**:
  - Added `FFmpegMediaProbeService.ResolveEffectiveDurationSeconds` (shared with `MediaArtworkAndStreamService`) to cross-check primary video/audio stream `tags.DURATION` and frame-count duration against `format.duration`, falling back to true stream duration when malformed muxes inflate container EOF (e.g. broken subtitle timestamps) and clamping out-of-bounds chapter `end_time` to real EOF.
- **EDL & Arbiter Sanity Guardrails (`Commercial` / `Recap` / `Preview`)**:
  - Updated `EdlSeedImporter` to clamp overlong `.edl` tail boundaries against true file duration before classification and reject oversized fallback `Commercial` ranges (`> 300s` or `> 25%` of duration).
  - Added duration and position sanity guardrails for `Commercial`, `Recap`, and `Preview` in `ProvenanceArbiter.ApplyDomainSanityGuardrails` (while continuing to preserve `ManualUser` edits unconditionally).
- **Workbench Timeline Ruler**:
  - Prevented `IN` and `OUT` handle badge text overlap in `WorkbenchRuler.tsx` when editing narrow segments relative to total video duration.

## [1.1.2] - 2026-12-08

Semantic button color enrichment patch for Design System v2 and `/settings`.

### Changed

- **Design System v2 Semantic Button Palette**:
  - Added theme-aware semantic button variants in `globals.css` (`.btn--soft-accent`, `.btn--ok`, `.btn--soft-ok`, `.btn--info`, `.btn--soft-info`, `.btn--soft-warn`, and compact `.btn--sm`), fully harmonized with Light/Dark themes and all 6 accent color presets.
  - Upgraded action buttons on `/settings` (`settings/page.tsx`) and `OperationsAndSecuritySection.tsx` with clear semantic visual hierarchy (Brand Accent for primary Save, Soft Indigo for Navigation/JSON input, Solid Indigo for Benchmark execution, Soft Amber for Reset defaults, Solid/Soft Emerald for Hot Backup & Export/Download, and Crimson for Delete).

## [1.1.1] - 2026-12-08

UI alignment and Design System v2 polish patch for `/settings` and companion v1.1.0 components.

### Fixed

- **Settings Page (`/settings`) Layout & Design System Alignment**:
  - Wrapped `/settings` main body inside `max-w-[1440px] mx-auto px-4 sm:px-6` with equal-height (`items-stretch`) and `min-w-0` cards, fixing horizontal overflow and edge misalignment relative to `PageHeader` and navigation.
  - Replaced invalid `.cw-input` class and non-existent CSS custom properties (`--fg-*`, `--border-subtle`, `--bg-inset`, `--status-ok`) in `settings/page.tsx` and `OperationsAndSecuritySection.tsx` with Design System v2 tokens (`--ink*`, `--line`, `--surface-2`, `--ok`), `.input-cw`, `.tn-divide-y`, and spring-animated `<Switch>` controls, plus added an unsaved-changes badge.
- **Companion v1.1.0 UI Fixes**:
  - Fixed tolerance input styling (`.cw-input` → `.input-cw`) and dialog shadow (`--shadow-lg` → `--shadow-3`) in `ReconcileModal.tsx`.
  - Updated mobile floating Dock grid in `AppShell.tsx` from `grid-cols-5` to `grid-cols-6` so all 6 top-level navigation items stay on a single row.

## [1.1.0] - 2026-12-08

Full-lifecycle trust, configurability, hardware transcoding, modular architecture, automated testing, and operational resilience release (`F-013` ~ `F-021`).

### Added

- **Accuracy Benchmark & Golden Dataset Regression Suite (`F-013`)**:
  - Added `AccuracyBenchmarkRunner` (`TimeNotch.Core.Benchmark`) to replay season consensus profiling and `ProvenanceArbiter` against sanitized golden datasets, computing Precision, Recall, F1, within-tolerance rate, Boundary MAE/P95/Max error, per-kind metrics, and mismatch diagnostics.
  - Added `GET /api/v1/benchmark/export` (strictly strips local paths/secrets and excludes manual candidates from replay) and `POST /api/v1/benchmark/evaluate`, plus a built-in golden regression test suite and `/settings` benchmark runner UI.
- **Global System Settings Page & Analyzer Configuration (`F-014`)**:
  - Added persisted `GlobalAnalyzerSettings` (`analyzer.global_config`), `GET/PUT /api/v1/settings/analyzer`, `POST /api/v1/settings/analyzer/reset`, and dynamic engine option injection for all built-in analyzers, community sources, and default `.edl` inverse-offset normalization.
  - Added dedicated `/settings` Web Console route integrated into top navigation and mobile Dock.
- **Chromaprint Silence & Black-Frame Boundary Snap-to-Cut (`F-015`)**:
  - Added lightweight local-window `FFmpegMediaProbeService.DetectSilenceIntervalsAsync` and accurate-frame `blackdetect` support.
  - Upgraded `ChromaprintSeasonAnalyzer` to `v1.2.0` with `SnapBoundaryToCut` (`±3.5s` default radius, prefers short scene-cut black transitions corroborated by silence valleys, ignores long dark scenes, keeps raw boundary untouched when no clean cut exists, and logs snap provenance in `UpstreamReference`).
- **Delivery Reconciliation & Failed Projection Retry (`F-016`)**:
  - Added `DeliveryReconciler` and `TimeNotchEngine.ReconcileConnectorAsync` to read back actual segments from Jellyfin, Silo (including `ED → recap` pure-skip slot alignment), Tofa, and `.edl` sidecars and detect `Synced / Drifted / Missing / ExtraOnTarget / Failed` items with one-click auto-repair.
  - Added `GET /api/v1/connectors/{id}/reconcile/latest`, `POST /api/v1/connectors/{id}/reconcile`, `POST /api/v1/jobs/reconcile/{id}`, `POST /api/v1/projections/retry-failed`, `ReconcileModal` on `/connections`, and a Retry Failed button in `ProjectionJournalDrawer`.
- **Season Batch Nudge, Provider Batch Adoption & Workbench Undo / Audit History (`F-017`)**:
  - Added `POST /api/v1/files/batch/nudge`, `POST /api/v1/files/batch/adopt-provider`, and `GET /api/v1/files/{id}/audit-history` (last 30 edits per file, preserving `ManualUser` locks and tombstones by default).
  - Added batch relative nudge & provider adoption controls in `SeriesDetailView`, plus local Undo/Redo stack (`Cmd/Ctrl+Z`, `Cmd/Ctrl+Shift+Z`) and clickable `AuditHistoryPanel` restore in `Workbench`.
- **Hardware Transcode Fallback (`VAAPI / QSV / NVENC`) & ASS Subtitle Indicator (`F-018`)**:
  - Upgraded `MediaArtworkAndStreamService` with hardware encoder probing, configurable `Auto / Software / Vaapi / Qsv / Nvenc` fallback transcoding, transparent first-chunk fallback to `libx264` on hardware init error, and `transcodeEncoder` / `hasStyledAssSubtitles` telemetry in `/playback-info`.
- **Frontend Vitest Suite & Mock-Player HTTP E2E Integration Tests (`F-020`)**:
  - Added Vitest (`web/vitest.config.mts`, `web/src/__tests__/core.test.ts`) and `WebApplicationFactory<Program>` + local Mock Jellyfin/Silo HTTP Server end-to-end tests (`EndToEndServerAndMockPlayersTests`), integrated into `.github/workflows/ci.yml` alongside `/settings` container route smoke checks.
- **SQLite Online Hot Backup, Runtime Metrics & Security Guide (`F-021`)**:
  - Added `SqliteBackupService` & `SqliteBackupHostedService` using SQLite `VACUUM INTO` with automatic retention rotation (`TIMENOTCH_BACKUP_INTERVAL_HOURS`, `TIMENOTCH_BACKUP_RETENTION_COUNT`) and strict traversal/filename whitelisting isolating `.master.key`.
  - Added `GET /api/v1/system/metrics`, `GET/POST/DELETE /api/v1/system/backups`, safe download endpoint, and `OperationsAndSecuritySection` on `/settings` (including unauthenticated `/stream` exposure alert).

### Changed

- **Modular Refactoring of Monolithic Core Files (`F-019`)**:
  - Split `TimeNotchEngine` into 5 focused partial files, extracted `Models/ServerDtos.cs` and 5 domain `Endpoints/*.cs` modules from `Program.cs` (with `public partial class Program;`), and extracted `web/src/components/workbench/` (`types.ts`, `useEditHistory.ts`, `AuditHistoryPanel.tsx`, `WorkbenchInspectorTabs.tsx`, `WorkbenchRuler.tsx`) from `Workbench.tsx`.

## [1.0.4] - 2026-12-07

Global Default Delivery Policy (with per-connector override), instant 0-CPU video remux/HEVC copy streaming, 60 FPS playhead, drag-to-scrubbing, and high-visibility current-position markers.

### Added

- **Global Default Delivery Policy with Per-Connector Override**:
  - Added `GET /api/v1/delivery-policy/global` and `PUT /api/v1/delivery-policy/global` (with optional one-click full-library re-projection) and `DeliveryPolicyResolver` (`TimeNotch.Core.Delivery`).
  - Connectors inherit global shared delivery policy (enabled kinds, global Start/End offsets, per-kind Intro/Credits/Recap/Preview/Commercial offsets, Outro Tail Buffer, MinDuration, First Episode Intro mode) by default while preserving connector-specific fields (`SiloCreditsMode`, `EdlActionCode`). Enabling "开启本播放器独立覆写" overrides them per player; legacy customized connectors auto-migrate safely without silent regression.
  - Added prominent Global Delivery Policy card + `继承全局` / `独立覆写` badges and labeled `策略` edit button on `/connections`, plus inheritance status in Workbench projection previews.
- **High-Visibility 60 FPS Playhead & Interactive Video Scrubber**:
  - Added a dedicated bottom video progress scrubber bar displaying buffered range, colored segment overlays, played fill, glowing playhead knob, and hover timecode tooltip.
  - Upgraded the `TIMELINE NOTCH RULER` playhead to top-layer `z-30` (above `IN`/`OUT` handles) with a crimson needle cap, vertical laser line, played-region tint, live timecode pill, hover crosshair, and click-and-drag scrubbing.

### Improved

- **Player Fluency & Zero-CPU Remux / HEVC Copy Streaming**:
  - Upgraded `MediaArtworkAndStreamService.StreamTranscodedMp4Async` to keep `-c:v copy` on seeks for H.264 MKVs (instead of falling back to CPU `libx264` on every seek), support native GPU HEVC 8-bit/10-bit copy (`-c:v copy -tag:v hvc1`) when the browser natively supports `hvc1` fMP4 (with automatic fallback to H.264 transcode on playback error), copy browser-safe audio (`aac`/`mp3`/`opus`) without re-encoding, and add `-avoid_negative_ts make_zero` + short 1s GOP for fast startup.
  - Replaced 4 FPS `onTimeUpdate` full-tree React re-renders with a 60 FPS `requestAnimationFrame` DOM-ref playhead loop, bound global `keydown` listeners once via ref, and fixed `seekTo` hook dependencies.

## [1.0.3] - 2026-12-07

Precision & season-consensus accuracy upgrade: stops blind Preview guessing, promotes high-confidence Chromaprint above legacy `.edl` seeds, adds multi-neighbor consensus + EOF snap, and filters uncorroborated drifted seeds / single-source community noise.

### Fixed

- **False-positive `Preview` on post-credits plot scenes (`analyzer.derived_preview`)**:
  - Disabled blind post-credits tail guessing in `AnimePreviewDeriverAnalyzer` by default (opt-in only via `enableDerivedPreview = true`). `Preview` segments now require real evidence (embedded chapters, CJK/multilingual subtitle cues, central registry, or manual verification), eliminating C-part plot mislabeling and chapter/preview overlap.
- **Legacy drifted `.edl` sidecars and single-source community noise on no-OP/no-ED episodes**:
  - Added `SeasonConsensusProfile` (`TimeNotchEngine.BuildSeasonConsensusProfile`) and consensus filtering in `ProvenanceArbiter`: when a season has strong local coverage (`>= 3` episodes matched by `analyzer.chapter` or `analyzer.chromaprint`), uncorroborated drifted legacy `.edl` entries (e.g. `±5s` trimmed Intro Skipper seeds), span outliers, and single-source crowdsourced guesses on locally-unmatched episodes (such as overlaid-credits or plot-only episodes) are automatically filtered out.
  - Added `ExternalSeed` domain sanity bounds (`25s–150s` for Intro; `25s–180s` for episode Credits / `<= 600s` for movies).

### Changed

- **High-confidence `analyzer.chromaprint` (`>= 0.85`) now outranks legacy `ExternalSeed` (`seed.edl`)**:
  - Arbitration priority order is now `ManualUser (500)` > `CentralRegistry (400)` > `analyzer.chapter (350)` > `analyzer.chromaprint (325)` > `ExternalSeed (300)` > other `LocalAnalysis (200)` > `ThirdPartyPlatform (100)`.
- **Chromaprint multi-neighbor consensus & EOF snap (`ChromaprintSeasonAnalyzer` v1.1.0)**:
  - Aggregates matches across all sibling episodes using cluster voting + median boundaries (`SelectConsensusMatch`) instead of stopping on the first neighbor match, trimming incidental single-pair silence/drift.
  - Snaps Chromaprint `Credits` ending within `4.0s` of file duration to exact EOF to compensate for Chromaprint's ~2.7s trailing FFT window.

## [1.0.2] - 2026-12-07

Credits visual-detector accuracy patch and embedded chapter priority upgrade.

### Fixed

- **False-positive multi-minute `Credits` on episodes without standalone EDs (`analyzer.keyframe_roll`)**:
  - Replaced the sparse black-interval fallback (which blindly bridged `first.StartSeconds` to `last.EndSeconds` across 3–5 minutes of normal episode plot whenever any two 0.1s black transitions appeared) with contiguous high-density clustering (`d >= 0.4s`, gap `<= 8s`, black coverage `>= 60%`, span `25s–180s` for TV episodes).
  - Fixed `FFmpegMediaProbeService.ParseSignalStatsOutput` to determine frame darkness from `YHIGH` / mean luminance (`YAVG`) instead of 10th-percentile `YLOW`, preventing bright colorful anime scenes with dark shadows/borders from being classified as `60%` black scrolling credits.
  - Tightened `KeyframeCreditsAnalyzer.DetectCreditsFromKeyframePages` (requires `>= 3` low-saturation dark pages, `>= 25s` span, ending near EOF) and guarded `AnimePreviewDeriverAnalyzer` against deriving fake previews from `< 25s` credits slivers.
- **Heuristic visual credits sanity guardrails in `ProvenanceArbiter`**:
  - Rejects `analyzer.keyframe*` candidates outside physically plausible credits lengths (`20s–180s` or `<= 16%` of duration for episodes; `<= 22%` / `600s` for movies).

### Changed

- **Embedded container chapters (`analyzer.chapter`) now outrank legacy `.edl` sidecars**:
  - High-confidence container-embedded OP/ED chapters (`analyzer.chapter`, `Confidence >= 0.95`, e.g. frame-accurate `90.0s` MKV chapters) now rank above `ExternalSeed` (`seed.edl`) while still deferring to `CentralRegistry` and `ManualUser`.

## [1.0.1] - 2026-12-07

Real-world production accuracy patch based on first Unraid deployment testing.

### Fixed

- **Single-line `.edl` OP misclassified as `Commercial (AD)`**:
  - `EdlSeedImporter` now probes actual media duration via `FFmpegMediaProbeService` (and persists `DurationMs`) whenever `file.DurationMs <= 0` on initial pass, instead of fabricating duration from `maxEnd + 5s`.
  - Hardened unknown-duration `.edl` classification so early single-line OP markers (`< 8m`) always classify as `Intro` rather than mid-roll `Commercial`.
- **Cross-kind overlap deduplication in `ProvenanceArbiter`**:
  - Automatically drops lower-priority automated `Commercial` (or shadowed third-party) segments that overlap `>= 50%` with a winning `Intro`, `Credits`, `Recap`, or `Preview` segment, and prunes stale shadowed auto rows from the store.
- **Community source (`TheIntroDB` / `IntroDB` / `AniSkip`) sanity guardrails**:
  - Rejects physically misplaced third-party segments (second-half `Intro`, first-half `Credits`, oversized `> 135s` cold-open blobs, and `< 35s` mid-scene noise).
  - Reclassifies uncorroborated `< 65s` third-party segments starting at `00:00` from `Intro` to `Recap` so episode recaps do not falsely masquerade as anime OPs.
  - Added native `recap` and `preview` array parsing for `TheIntroDB` v4 responses.

## [1.0.0] - 2026-12-07

First full-featured, production-ready release of **TimeNotch** (Standalone Media Timeline Sync Hub).

### Added

- **Real-Time New-File Ingest & Scoped Scan / Rebuild Engine**:
  - Automatic real-time ingestion of newly landed media & sidecar files: `FileSystemWatcher` for Local mounts, lightweight metadata-diff polling for NFS/SMB mounts, and targeted `HintPath` / `ProviderIds` routing for Jellyfin / Sonarr / TMM webhooks — guarded by a write-stability gate (quiet period + size/mtime stability + shared read check).
  - Newly ingested files are analyzed immediately with read-only sibling season context (so Chromaprint matches cross-episode OP/ED without re-analyzing or re-projecting untouched episodes).
  - Scoped Scan & Rebuild modal and API (`AllMounts` / `Mount` / `Series` / `Season` / `File` / `PathPrefix`) with 3 explicit strategies: `Incremental` (first-run / new & changed files only), `RebuildAuto` (strictly preserves `ManualUser` segments & tombstones), and `RebuildAll` (with explicit confirmation guard).
  - Optional safety-net `IncrementalSweepSchedulerHostedService` (`TIMENOTCH_INCREMENTAL_SWEEP_MINUTES`, disabled by default).
- **Tofa-Style Poster Wall, Series Detail & Cinema Playback Studio**:
  - Obsidian dark cinema theme (`Tofa 翠青` default accent + 6 presets, full Light/Dark parity) with high-density 2:3 vertical poster wall, coverage/conflict corner badges, and quick 1-click toggle to flat episode list.
  - Multi-tier artwork resolution (`Custom Override` → `Local Sidecar` → `Disk Cache` → `.nfo` → optional `TMDB API` → `AniList / Bangumi / Jikan` → free no-key `TVMaze` fallback) + FFmpeg episode still extraction.
  - Series Metadata & Custom Artwork modal (`PUT /api/v1/series/{id}/metadata`, `POST/DELETE /api/v1/series/{id}/artwork/custom`) for fixing Provider IDs and uploading or linking custom posters/backdrops without mutating media folders.
  - Full-viewport Cinema Playback & Segment Studio with native `<video>` direct play + FFmpeg fragmented MP4 seekable streaming, multi-audio & multi-subtitle (sidecar + embedded) track switching, volume slider, 1-click Force Transcode fallback, PiP/Fullscreen, live **「跳过片头」** interactive HUD pill, pre-roll skip tester, keyboard marking (`I`/`O`/`Q`/`E`/`Space`/`Cmd+S`), and top-bar single-episode re-analyze / project actions.
  - Batch management in Series Detail: multi-select episodes for batch user-verification locking, batch projection, and **Season Timing Template Apply** (with relative tail-duration alignment for Credits/Preview and automatic protection of manual segments/tombstones).
- **Microkernel & 7-Axis SPI Architecture (`F-001`)**:
  - Zero-dependency `TimeNotch.Contracts` and pure `TimeNotch.Core` host with 5-tier provenance arbitration (`ManualUser` > `CentralRegistry` > `ExternalSeed` > `LocalAnalysis` > `ThirdPartyPlatform`), `±1500ms` duration variant isolation, tombstone protection, and `.NET AssemblyLoadContext` + `HTTP/JSON` dual-mode plugin loading.
- **Multi-Modal Local Analyzers & Seed Importers (`F-002`)**:
  - Embedded chapter analyzer, Chromaprint audio fingerprint analyzer, keyframe visual/credits analyzer, CJK anime preview/recap subtitle analyzer, anime preview deriver, community fallback chain (`IntroDB`, `TheIntroDB`, `AniSkip + ARM`), TMM/Kodi `.nfo` metadata parser, and `.edl` seed importer with inverse-offset & tail-buffer (`-5s`) restoration.
- **Per-Player Delivery Policy Pipeline (`F-003`)**:
  - Lossless canonical timestamps transformed per connector on delivery: Jellyfin, Silo (`Credits → recap` pure-skip mode), Tofa (`Credits → outro`), and ownership-protected `.edl` sidecars; global and per-kind start/end offsets, `OutroTailBufferSeconds` guardrail, `FirstEpisodeIntroMode` (`Normal` / `SuppressSkip` / `MarkerOnly`), and idempotent payload-hash journals.
- **Zero-Config Built-In Open-Source Git + GitHub Pages Central Registry (`F-004`)**:
  - Pre-wired read-only backfill against `InoriHimea/timenotch-registry` (`https://inorihimea.github.io/timenotch-registry`) with zero UI setup; optional `TIMENOTCH_REGISTRY_*` environment variable overrides for self-hosted mirrors and single-commit atomic Git Trees push.
- **Asynchronous Background Job Coordinator, Pull Seeds & Notifications (`F-006`, `F-007`, `F-008`)**:
  - FIFO `BackgroundJobCoordinator` with live progress tracking, cooperative cancellation, `RealtimeIngest` job type, Pull Existing Player Seeds modal, scheduled Central Registry auto-push, and built-in **Gotify**, **Discord**, and **Generic Webhook** notification channels.
- **Optional Zero-Friction Authentication & Health Probe**:
  - Disabled by default for open LAN use; supports `TIMENOTCH_ADMIN_PASSWORD` (signed HttpOnly cookie + Web UI lock screen), `TIMENOTCH_API_KEY` (`X-Api-Key` / Bearer), `TIMENOTCH_WEBHOOK_SECRET` (inbound webhook verification), and unauthenticated `GET /healthz` container probe.
- **PostgreSQL Data Store Plugin (`F-010`) & Unraid Deployment Templates**:
  - `src/Plugins/TimeNotch.Data.Postgres` (`Npgsql.EntityFrameworkCore.PostgreSQL` + JSONB + custom schema) alongside default SQLite WAL.
  - Multi-stage multi-arch `deploy/Dockerfile` (`linux/amd64`, `linux/arm64`), `deploy/docker-compose.unraid.yml`, and Unraid Docker Manager template `deploy/unraid/my-timenotch.xml`.

### Fixed

- Fixed ASP.NET Core static route middleware ordering so `MapFallbackToFile("{*path:nonfile}")` never intercepts exported Next.js subroutes (`/library/`, `/connections/`, `/registry/`, `/plugins/`).
- Wrapped custom CSS classes in Tailwind v4 `@layer components` / `@layer base` so utility classes (`absolute`, `pl-10`, `p-0`, compact padding) take proper precedence.
- Improved Light-mode `ProviderBadge` contrast and mobile (`390px`) header spacing / grid `minmax(0, 1fr)` overflow handling across all 5 routes.
- Fixed `QuietPeriodSchedulerHostedService` to avoid draining/dropping matured webhook events while a scan is already running, and fixed `ProjectAllFilesAsync` retry failure counting.
