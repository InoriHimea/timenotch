# Third-Party Open Source Notices & Attributions

**TimeNotch** is licensed under the **GNU Affero General Public License v3.0 (AGPL-3.0-only or later)** — see [LICENSE](./LICENSE).

In accordance with **Section 13 of the GNU General Public License v3.0 (GPL-3.0)** and **Section 13 of the GNU Affero General Public License v3.0 (AGPL-3.0)**, this project incorporates, adapts, and decouples media analysis algorithms and community lookup logic originally licensed under **GPL-3.0** into an AGPL-3.0 network server work. All original copyright notices and attributions are preserved in full below and within the corresponding source files.

---

## 1. Core Upstream Code & Architectural Lineage

### 1.1 `intro-skipper/intro-skipper`
- **Repository**: <https://github.com/intro-skipper/intro-skipper>
- **Original Lineage**: Forked from `ConfusedPolarBear/intro-skipper`
- **License**: GNU General Public License v3.0 (`GPL-3.0`), combined under GPLv3 Section 13 with `AGPL-3.0`
- **Copyright**:
  - `SPDX-FileCopyrightText: 2019 dkanada, Phallacy; 2021 Cody Robibero; 2022-2023 ConfusedPolarBear; 2023 Péter Tombor`
  - `SPDX-FileCopyrightText: 2024-2026 rlauuzo, AbandonedCart, Kilian von Pflugk; 2024 CasuallyFilthy, Xameon42, theMasterpc; 2026 mani`
- **Scope in TimeNotch**:
  - Chromaprint inverted-XOR audio fingerprint matching & sliding-window shift search (`ChromaprintAnalyzer`)
  - Keyframe visual traits, scrolling credits, styled card-run credits, cut-start refinement & black-frame detection (`KeyframeCreditsAnalyzer`, `BlackFrameAnalyzer`)
  - Embedded chapter expression matching, subtitle cue detection, and timestamp snapping (`ChapterAnalyzer`, `SubtitleAnalyzer`, `TimeAdjustmentHelper`, `AnimePreviewDeriver`)
  - MPlayer/Kodi `.edl` sidecar semantics, tombstone exclusion safety, and projection state machine concepts

### 1.2 `InoriHimea/intro-skipper` (Enhanced Fork)
- **Repository**: <https://github.com/InoriHimea/intro-skipper> (`12.0 / v12.0.8.0-inori-edlaniskip`)
- **License**: GNU General Public License v3.0 (`GPL-3.0`), combined under GPLv3 Section 13 with `AGPL-3.0`
- **Copyright**: `SPDX-FileCopyrightText: Copyright (C) 2025-2026 InoriHimea`
- **Scope in TimeNotch**:
  - CJK (Chinese / Japanese / Korean) anime next-episode preview subtitle regexes (`次回予告` / `下集预告` / `다음 화 예고`)
  - `AniSkip` + `arm.haglund.dev` multi-season MyAnimeList ID resolution and `TheIntroDB` / `IntroDB` community fallback chain
  - `OutroTailBufferSeconds` (`duration - 5s`) tail clamping and `.edl` synchronization enhancements

---

## 2. Architectural & Ecosystem Inspiration / Interoperability References

| Project / Service | URL | License / Terms | Relationship to TimeNotch |
| :--- | :--- | :--- | :--- |
| **CrossWatch** (`cenodude/CrossWatch`) | <https://github.com/cenodude/CrossWatch> | MIT License | Architectural inspiration for the standalone multi-server star-topology hub model & connector sync journal |
| **Jellyfin** (`jellyfin/jellyfin`) | <https://github.com/jellyfin/jellyfin> | GPL-2.0 / GPL-3.0 (Server API client interoperability) | Interoperates via standard HTTP REST `/MediaSegments` & `ItemAdded` webhook |
| **Silo** | Self-hosted Media Server | HTTP API Interoperability | Interoperates via HTTP REST `/api/v2/markers/files/{file_id}/{segment}` |
| **Tofa** | Self-hosted Media Server | HTTP API Interoperability | Interoperates via HTTP REST `/api/v1/media/{media_file_id}/quickview/segments` |
| **tinyMediaManager (TMM)** / **Kodi NFO** | <https://www.tinymediamanager.org/> | Apache-2.0 / Kodi NFO XML Spec | Standard `tvshow.nfo` & `<episode>.nfo` XML schema compatibility in `TimeNotch.Metadata.Nfo` |
| **FFmpeg & Chromaprint (`fpcalc`)** | <https://ffmpeg.org/> / <https://acoustid.org/chromaprint> | LGPL-2.1+ / GPL-2.0+ / MIT | Invoked as external CLI subprocess (`ffmpeg` / `ffprobe`), no static linking |

---

## 3. Third-Party Community Segment & ID Mapping Services

TimeNotch optionally queries external community databases when explicitly enabled by the user. TimeNotch records strict `ThirdPartyPlatform` provenance on such segments and prevents unverified re-distribution unless explicitly configured:

- **AniSkip** (<https://api.aniskip.com/>) — Anime OP/ED/Recap/Preview community timestamps
- **TheIntroDB** (<https://theintrodb.org/>) — Community intro/credits timestamps by TMDB ID
- **IntroDB** (<https://introdb.app/>) — Community television intro database
- **Anime Relations Mapping (`arm.haglund.dev`)** (<https://arm.haglund.dev/>) — Cross-platform TMDB / TVDB / AniDB / MyAnimeList / AniList season ID resolution

---

## 4. Runtime & Framework Dependencies

### Backend (.NET 10)
- **.NET Runtime & ASP.NET Core** — MIT License (Microsoft Corporation)
- **Entity Framework Core & Microsoft.Data.Sqlite** — MIT License (Microsoft Corporation)
- **xUnit.net** — Apache License 2.0 (.NET Foundation)

### Frontend (Next.js Static Export)
- **Next.js & React** — MIT License (Vercel, Inc. / Meta Platforms, Inc.)
- **Tailwind CSS** — MIT License (Tailwind Labs, Inc.)
- **Lucide Icons (`lucide-react`)** — ISC License (Lucide Contributors)
- **Google Fonts (`Space Grotesk`, `Inter`, `Noto Sans SC`, `JetBrains Mono`)** — SIL Open Font License 1.1
