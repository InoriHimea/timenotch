# Unraid Community Applications & Community Launch Kit

Ready-to-use checklist and launch copy for publishing **TimeNotch** to Unraid Community Applications (CA) and self-hosted / media-server communities.

---

## 1. Unraid Community Applications Submission Checklist

All repository-side prerequisites are already in place:

- [x] **CA XML Template**: [`deploy/unraid/timenotch-ca.xml`](../deploy/unraid/timenotch-ca.xml) (`ghcr.io/inorihimea/timenotch:latest`, `TemplateURL` self-referenced, `Icon` PNG, `ReadMe`, `Support`, `Overview`, `Category`, `WebUI`, `Requires`)
- [x] **512×512 PNG Icon**: [`docs/assets/icon.png`](./assets/icon.png) (`https://raw.githubusercontent.com/InoriHimea/timenotch/main/docs/assets/icon.png`)
- [x] **Multi-arch GHCR images**: `linux/amd64` + `linux/arm64` with `:latest` rolling tag & SLSA provenance
- [x] **Secure by default**: Unauthenticated instances only accept LAN/Tailscale clients (HTTP 403 on proxied public traffic)
- [x] **English documentation & security policy**: [`README.en.md`](../README.en.md), [`SECURITY.md`](../SECURITY.md), [`CONTRIBUTING.md`](../CONTRIBUTING.md)

### Steps to Submit to Unraid CA

1. **Create a support thread** in the Unraid Forums (*Docker Containers* section) using the template in Section 2 below, and copy its thread URL.
2. **Update `<Support>`** in `deploy/unraid/timenotch-ca.xml` to that Unraid Forum thread URL (CA prefers a forum thread over GitHub Issues/Discussions).
3. **Host or point a CA template repo**:
   - Either point CA directly at `https://github.com/InoriHimea/timenotch` (branch `main`, folder `deploy/unraid/` — note: keep only CA templates in that folder or create a dedicated `InoriHimea/unraid-templates` repo containing `timenotch.xml` copied from `deploy/unraid/timenotch-ca.xml`).
   - Creating a small `InoriHimea/unraid-templates` repo with just `timenotch.xml` is the cleanest CA practice so `my-timenotch.xml` (version-pinned) doesn't show up as a duplicate entry in CA.
4. **Submit the repository** in the official Unraid Community Applications submission thread on the Unraid Forums.

---

## 2. Unraid Forums Support Thread Template (English)

**Title**: `[Support] InoriHimea - TimeNotch (Standalone Media Timeline Sync Hub for Jellyfin / Silo / Tofa / .edl)`

```markdown
### Overview
**TimeNotch** is an open-source (AGPL-3.0) **standalone media timeline sync hub** — a Single Source of Truth for **Intro, Credits, Recap, and Preview** skip segments across multiple media servers (**Jellyfin, Silo, Tofa, and Kodi/Infuse `.edl`**).

Just as CrossWatch centralizes watch state across players, TimeNotch detects skip segments once (Chromaprint audio fingerprinting, embedded chapters, keyframe/black-frame vision, CJK subtitle cues + community fallbacks), lets you fine-tune them in a frame-accurate cinema workbench, and projects tailored offsets/rules to each player.

### Highlights
- **Analyze once, deliver everywhere**: per-player start/end offsets, `duration - 5s` tail guardrails, first-episode rules, and Silo `Credits -> recap` pure-skip mapping (avoids the autoplay next-episode overlay).
- **5-level provenance & duration buckets**: `ManualUser` edits always win and are never overwritten; `±1500 ms` duration buckets prevent BD vs. TV/WebRip mix-ups.
- **Zero-config static central registry**: pre-populated with sanitized community packs hosted on GitHub Pages (`InoriHimea/timenotch-registry`) with automated PR validation.
- **Reconciliation & Review Queue**: read back what each player actually stores to detect/repair drift, and review conflicts/low-confidence segments in one inbox.
- **Hardware transcode ready**: pass `--device=/dev/dri` in Extra Parameters for Intel/AMD VAAPI (auto-detects the non-NVIDIA render node on dual-GPU Unraid servers) or `--runtime=nvidia` for NVENC.
- **Secure by default**: without `TIMENOTCH_ADMIN_PASSWORD` or `TIMENOTCH_API_KEY`, the API only answers loopback / LAN / Tailscale clients (proxied public traffic gets HTTP 403).

### Links
- **GitHub**: https://github.com/InoriHimea/timenotch
- **English README**: https://github.com/InoriHimea/timenotch/blob/main/README.en.md
- **Central Registry**: https://github.com/InoriHimea/timenotch-registry
- **Security Policy**: https://github.com/InoriHimea/timenotch/blob/main/SECURITY.md

### Notes for Unraid Users
- Mount your media share `:ro` unless you enable the `.edl` sidecar writer (`:rw`).
- For public reverse-proxy access, set `TIMENOTCH_ADMIN_PASSWORD` (and `TIMENOTCH_WEBHOOK_SECRET` for Jellyfin/Sonarr webhooks).
- Built-in SQLite WAL works out of the box (with automatic online hot backups); PostgreSQL 15/16/17 is also supported via `TIMENOTCH_DATASTORE=postgres`.
```

---

## 3. Reddit Launch Post (`r/selfhosted` & `r/jellyfin`)

**Title**: `I built TimeNotch — a standalone Skip Intro / Credits / Preview timeline hub for Jellyfin, Silo, Tofa & .edl (AGPL-3.0)`

```markdown
If you run more than one media server or client (e.g. Jellyfin alongside Silo, Tofa, or Kodi/Infuse `.edl`), every server keeps its own inconsistent skip timestamps — and re-running audio fingerprinting on every server wastes CPU and drifts differently.

Inspired by how CrossWatch centralizes watch state, I built **TimeNotch**: a standalone **Single Source of Truth for skip segments** (Intro, Credits, Recap, Preview).

### What it does
- **Analyze once, project per player**: runs Chromaprint audio fingerprinting (with silence/black-frame *snap-to-cut* and multi-episode season consensus), embedded chapter parsing, keyframe credits detection, and CJK next-episode preview subtitle cues on one node. Stores lossless canonical timestamps and projects per-player offsets/tail buffers (including Silo's `Credits -> recap` remap so you can skip anime EDs without triggering the autoplay next-episode overlay).
- **Provenance arbitration + duration buckets**: every segment tracks where it came from (`ManualUser` > `CentralRegistry` > chapters > Chromaprint > `.edl` seeds > heuristics > community APIs) and matches within `±1.5 s` duration buckets so BD and TV/WebRip cuts never mix. Your manual edits are permanently locked.
- **Cinema Workbench + Review Queue**: poster wall, full-screen player (zero-CPU H.264/HEVC remux + VAAPI/NVENC fallback), IN/OUT frame handles, undo/redo, and a prioritized inbox surfacing conflicts and uncovered episodes.
- **Delivery Reconciliation**: reads back what Jellyfin (`/MediaSegments`), Silo (`/api/v2/markers`), and Tofa (`/quickview/segments`) actually have and repairs drift in one click.
- **Zero-config GitHub Pages Central Registry**: ships connected to `InoriHimea/timenotch-registry` (44+ anime series / 1,100+ sanitized segments so far, PR-validated for schema, privacy, bounds, overlaps, and variant bucket collisions).
- **Secure by default**: unauthenticated instances only answer LAN / Tailscale clients; proxied public requests get HTTP 403 until you set `TIMENOTCH_ADMIN_PASSWORD` or `TIMENOTCH_API_KEY`.

### Stack & Quick Start
Single container (`.NET 10` + static Next.js console + FFmpeg/fpcalc), SQLite WAL (with online `VACUUM INTO` hot backups) or PostgreSQL, `linux/amd64` + `linux/arm64`.

- GitHub: https://github.com/InoriHimea/timenotch
- English README: https://github.com/InoriHimea/timenotch/blob/main/README.en.md
- License: GNU AGPL-3.0

Feedback, accuracy reports (there's a sanitized benchmark JSON exporter in `/settings`), and ideas for what players/connectors to support next are very welcome!
```

---

## 4. 中文社区首发帖（Linux.do / V2EX）

**标题**：`开源了一个独立媒体时间轴中枢 TimeNotch：一次分析 OP/ED/预告，多端差异化同步到 Jellyfin / Silo / Tofa / .edl`

```markdown
家里同时跑 Jellyfin、Silo、Tofa 或 Kodi/Infuse（`.edl`）的同学应该都遇到过同一个痛点：每个播放器各自检测一套片头片尾，既重复吃 CPU，时间点还各偏各的，手动改完一个端另一个端还是错的。

受 CrossWatch 统一接管「观看进度」的启发，我做了 **TimeNotch（AGPL-3.0）**——一个独立的**片段时间轴唯一事实源（Single Source of Truth）**：

### 核心特点
1. **一次分析，多端差异化投射**：在主力节点（支持 Unraid Intel VAAPI / NVIDIA NVENC）用 Chromaprint 音频指纹（带静音/黑场吸附与季级共识）+ 内嵌章节 + 关键帧 + 中日韩字幕识别 `Intro / Credits / Recap / Preview`，库内保存无损零偏移时间轴，下发时按各播放器脾气单独转换偏移、尾缓冲与映射（例如针对 **Silo** 自动把番剧 `Credits` 映射为 `recap` 纯跳过，避开片尾强制连播遮罩）。
2. **五级来源血缘 + 片源时长桶**：`人工确认 > 中央库 > 内嵌章节 > 高置信 Chromaprint > .edl 种子 > 启发式 > 社区源`，人工精修永久锁定绝不被覆盖；`±1.5s` 时长分桶彻底杜绝 BD 版与 WebRip 串台。
3. **海报墙 + 影院精修台 + 待复核收件箱**：内置高密度海报墙、零 CPU Remux/HEVC 直通影院工作台、实时「跳过片头」试看、批量微调与撤销历史；「待复核」收件箱按冲突/低置信/未覆盖排序，点开直接精修。
4. **投递回读对账**：支持从 Jellyfin / Silo / Tofa 回读实际存储的片段，一键检测漂移并自动修复。
5. **零配置开源静态中央库**：开箱直连 GitHub Pages 托管的脱敏中央库（首批已上线 44 部番剧 / 1,147 条时间轴），自带 PR 自动校验脚本（Schema、隐私防泄露、重叠与时长桶碰撞拦截）。
6. **默认安全**：未配密码时仅响应内网 / Tailscale 来源，经反代暴露公网默认 HTTP 403 拦截；内置 SQLite 在线热备份与 PostgreSQL 15/16/17 双模式。

单容器（`amd64` / `arm64`）开箱即用，提供 Docker Compose 与 Unraid 模板：
- 项目仓库：https://github.com/InoriHimea/timenotch
- 开源静态中央库：https://github.com/InoriHimea/timenotch-registry

欢迎体验、提检测不准的脱敏基准反馈（`/settings` 可一键导出脱敏 JSON），也欢迎告诉我你们最希望优先适配哪些播放器或存储后端！
```
