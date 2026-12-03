# TimeNotch

**独立媒体片段时间轴中枢（Standalone Media Timeline Sync Hub）** —— 与 **CrossWatch** 对偶协同，面向多播放器生态（**Jellyfin / Silo / Tofa / Kodi & Infuse `.edl`**）的片头（Intro）、片尾（Credits）、前情提要（Recap）与下集预告（Preview）**统一检测、帧级卡槽精修、来源血缘治理、Git 静态中央库备份与差异化策略投射引擎**。

[![Version](https://img.shields.io/badge/Version-1.0.0-10b981.svg)](./CHANGELOG.md)
[![License: AGPL v3](https://img.shields.io/badge/License-AGPL_v3-0b0d12.svg)](./LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-06b6d4.svg)](https://dotnet.microsoft.com/)
[![Next.js Static](https://img.shields.io/badge/Web_UI-CrossWatch_Style_%2B_Themes-151a25.svg)](./web)

---

## 核心设计理念

在多媒体服务器并存（如同时运行 Jellyfin、Silo、Tofa、Kodi/Infuse）的家庭影音架构中，正如 **CrossWatch** 统一接管「观看进度与历史状态」，**TimeNotch** 作为独立的**唯一时间轴事实源（Single Source of Truth）**统一接管所有视频的片段时间轴：

1. **一次分析，多端差异化投射**：在拥有独立 GPU（如 Unraid NVDEC）或高性能 CPU 的节点完成音频指纹、关键帧视觉与字幕识别，库内始终保存**无损零偏移（Canonical Raw）**秒数，下发时按每个播放器的脾气实时转换（如独立启停首集跳过、独立前后 `Offset`、`duration - 5s` 护栏、以及针对 **Silo** 将番剧 `Credits` 映射为 `recap` 以避开片尾强制连播遮罩）。
2. **全链路微内核 SPI（内置即插件）**：`TimeNotch.Core` 仅依赖 `TimeNotch.Contracts`，围绕**存储后端、数据库、元数据、检测分析器、中央库同步、播放器连接器、触发与通知** 7 大扩展轴提供 `.NET .dll` 动态加载与跨语言 `HTTP/JSON Manifest` 双模插件机制。
3. **五级结构化数据血缘（Provenance）与多片源变体桶**：每条片段强制记录来源血缘（`ManualUser` > `CentralRegistry` > `ExternalSeed` > `LocalAnalysis` > `ThirdPartyPlatform`）及片源总时长 `duration_ms`（`±1500ms` 容差匹配 BD 版与 TV/WebRip 版，杜绝跨版本串台）。
4. **零成本 Git + GitHub Pages 静态中央库备份**：支持将脱敏后的时间轴按 `tmdb / tvdb / mal / bangumi` 分桶归档并以单次原子 Git Trees Commit 推送至 GitHub 仓库；配套 [`deploy/registry-template`](./deploy/registry-template) 自动通过 GitHub Actions 构建跨平台 ID 静态指针索引与静态检索页，重装或迁移时秒级无损回填。

---

## 七大可插拔微内核 SPI 架构

| 扩展轴 | 核心契约 (`TimeNotch.Contracts`) | 内置默认插件 (`src/Plugins/`) | 可无缝扩展方向 |
| :--- | :--- | :--- | :--- |
| **1. 存储后端** | `IStorageBackend` / `IPathRemapper` | `Local`、`NFS`、`SMB/CIFS`（AES-GCM 凭据加密与双向路径前缀映射） | WebDAV、S3/MinIO、OpenList(AList)、rclone |
| **2. 数据库存储** | `IDataStoreProvider` + 领域仓储 | `TimeNotch.Data.Sqlite`（EF Core SQLite WAL）、`TimeNotch.Data.Postgres`（EF Core Npgsql + JSONB + 独立 Schema） | MySQL / MariaDB |
| **3. 元数据提供者** | `IMetadataProvider` | `TimeNotch.Metadata.Nfo`（TMM/Kodi `tvshow.nfo` & `<ep>.nfo`）+ 连接器目录聚合 | TMM HTTP API、`.vsmeta`、`bangumi.ini` |
| **4. 片段分析与种子源** | `ISegmentAnalyzer` / `ICommunitySegmentSource` / `ISeedImporter` | Chromaprint、Keyframe 视觉/卡片、章节、CJK 字幕、预告推导；`AniSkip`/`TheIntroDB`/`IntroDB`；`.edl` 与存量播放器（Pull Seeds）逆偏移导入 | AI 视觉/音频推理模型、弹幕高能点识别 |
| **5. 中央库同步** | `IRegistrySyncProvider` | `TimeNotch.Registry.GitHub`（Git Trees 批量脱敏推送 + 定时自动同步 + Pages 静态拉取） | Gitea/GitLab Pages、Cloudflare KV/R2 |
| **6. 播放器连接器与策略** | `ISegmentConnector` / `IDeliveryPolicyRule` | `Jellyfin`、`Silo`（含 `ED→recap`）、`Tofa`、`.edl` 侧车；全局/分类型 Offset、护栏、首集策略与异步队列 | Plex、Emby、Stash、自定义 HTTP/JSON 插件 |
| **7. 触发与通知** | `ITriggerSource` / `INotificationChannel` | 入站 Webhook（Jellyfin/Sonarr/TMM 60s 静默期防抖）+ 内置 Gotify / Discord / 通用 Webhook 脱敏通知 | Telegram、ntfy、Bark |

---

## 仓库目录结构

```text
timenotch/
├── docs/DESIGN.md                           # 视觉与交互设计系统规范
├── src/
│   ├── TimeNotch.Contracts/                # 零依赖微内核契约、血缘模型与双模插件协议
│   ├── TimeNotch.Core/                     # 纯内核：分析编排、血缘仲裁、双模插件宿主、策略转换管线
│   ├── Plugins/
│   │   ├── TimeNotch.Data.Sqlite/          # 内置 SQLite WAL 数据持久化插件
│   │   ├── TimeNotch.Data.Postgres/        # 内置 PostgreSQL (Npgsql + JSONB + Schema) 数据持久化插件
│   │   ├── TimeNotch.Storage.BuiltIn/      # 内置 Local / NFS / SMB 存储与路径映射插件
│   │   ├── TimeNotch.Metadata.Nfo/         # 内置 TMM/Kodi .nfo 解析与特殊篇归属插件
│   │   ├── TimeNotch.Analyzers.BuiltIn/    # 内置 FFmpeg/Chromaprint/Keyframe/Chapter/CJK字幕/社区源/.edl逆偏移导入
│   │   ├── TimeNotch.Connectors.BuiltIn/   # 内置 Jellyfin / Silo / Tofa / .edl 四大目标连接器
│   │   └── TimeNotch.Registry.GitHub/      # 内置 Git + GitHub Pages 静态中央库双向同步插件
│   └── TimeNotch.Server/                   # .NET 10 Kestrel 宿主：REST API、后台任务队列、通知调度、Webhook 与静态控制台
├── web/                                     # Next.js (App Router + Static Export) 中文管理控制台
├── tests/TimeNotch.Tests/                  # xUnit 核心仲裁、策略、任务队列、Postgres Schema、插件与集成测试套件
└── deploy/
    ├── Dockerfile                           # 单容器多阶段构建镜像（含 FFmpeg/fpcalc/cifs/nfs）
    ├── docker-compose.unraid.yml            # Unraid (SQLite/PostgreSQL + NVIDIA NVDEC + Proxy) 部署模板
    ├── unraid/my-timenotch.xml              # Unraid Docker Manager XML 模板
    └── registry-template/                   # Git 静态中央库一键初始化模板（JSON Schema + GitHub Actions）
```

---

## 快速构建与运行

### 本地开发与测试
```bash
# 1. 构建前端静态控制台并同步至 Server/wwwroot
cd web && pnpm install && pnpm build && cd ..

# 2. 编译并运行全套单元测试
dotnet test TimeNotch.sln

# 3. 启动单进程服务端（默认监听 http://localhost:5180）
dotnet run --project src/TimeNotch.Server
```

### 环境变量与 PostgreSQL 切换

- `TIMENOTCH_DATA_DIR`：持久化数据目录（默认 `./data`，容器内为 `/config`），保存 `.master.key`、SQLite 库与外部 `plugins/` 清单。
- `TIMENOTCH_DATASTORE`：数据库插件选择，`sqlite`（默认 WAL）或 `postgres`（Npgsql）。
- `TIMENOTCH_POSTGRES_CONNECTION`：当 `TIMENOTCH_DATASTORE=postgres` 时必填的 PostgreSQL 连接串；可选 `TIMENOTCH_POSTGRES_SCHEMA` 指定独立 Schema（共享 `postgresql17` 实例时自动以幂等 `IF NOT EXISTS` 建表）。
- `TIMENOTCH_REGISTRY_SYNC_INTERVAL_MINUTES`：Git 静态中央库定时自动推送检查周期（单位分钟，最低 5，默认 360，零 diff 自动跳过）。

### Docker / Unraid 部署
参见 [`deploy/docker-compose.unraid.yml`](./deploy/docker-compose.unraid.yml) 与 Unraid Docker Manager 模板 [`deploy/unraid/my-timenotch.xml`](./deploy/unraid/my-timenotch.xml)。

---

## 开源许可与致谢（AGPL-3.0）

本项目采用 **[GNU Affero General Public License v3.0 (AGPL-3.0)](./LICENSE)** 开源发布。

本项目在分析器算法、CJK 字幕增强与社区源适配上承袭并解耦自以下优秀开源项目（依据 GNU GPLv3 第 13 条合法组合并完整保留原始版权声明，详见 [`THIRD_PARTY_NOTICES.md`](./THIRD_PARTY_NOTICES.md)）：
- **[intro-skipper/intro-skipper](https://github.com/intro-skipper/intro-skipper)** & **ConfusedPolarBear**（GPL-3.0）
- **[InoriHimea/intro-skipper](https://github.com/InoriHimea/intro-skipper)**（GPL-3.0，CJK 字幕识别、`AniSkip` 多季映射与 `.edl` 增强）
- **[CrossWatch](https://github.com/cenodude/CrossWatch)**（MIT，独立多端星型同步架构启发）
- **Jellyfin**、**Silo**、**Tofa**、**tinyMediaManager**、**FFmpeg / Chromaprint**、**AniSkip / TheIntroDB / IntroDB / ARM (`arm.haglund.dev`)**
