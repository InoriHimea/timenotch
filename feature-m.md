# 已交付特性归档

> 约定（2026-12-02）：本文件记录已交付特性，明确区分实现、本地/单测验证、发布、部署与现网实证状态；尚未取得真实验证的已交付事项统一由 `VERIFY.md` 跟踪。不设手工目录，`grep '^## '` 是唯一索引。

## [已交付] F-001 — 七大扩展轴微内核架构与五级血缘仲裁引擎（2026-12-02）

### 需求与实现范围

- `TimeNotch.Core` 仅依赖零外部依赖的 `TimeNotch.Contracts`，以统一 `ITimeNotchPlugin` SPI 挂载存储、数据库、元数据、分析器、中央库、连接器与触发器 7 大扩展轴，同时支持 `.NET AssemblyLoadContext` 动态加载与跨语言 `HTTP/JSON` 外部插件。
- `ProvenanceArbiter` 强制执行五级来源优先级（`ManualUser` > `CentralRegistry` > `ExternalSeed` > `LocalAnalysis` > `ThirdPartyPlatform`）、`±1500ms` 时长变体桶隔离、墓碑防再生与人工锁定不可变保护，并自动标记多源一致（`AutoConfirmed`）或分歧冲突（`Conflicted`）。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Contracts/`、`src/TimeNotch.Core/`、`src/Plugins/TimeNotch.Data.Sqlite/`、`src/Plugins/TimeNotch.Storage.BuiltIn/`。 |
| 本地验证 | 2026-12-02 `dotnet test TimeNotch.sln` 通过（`ProvenanceArbiterTests` 5 项、`SqliteDataStoreAndEngine` 端到端 1 项及路径映射/AES-GCM 加密测试全部通过）。 |
| 发布与部署 | 未发版、未部署生产容器。 |

## [已交付] F-002 — 多模态本地分析器、CJK 字幕预告与 .edl 逆偏移种子导入（2026-12-02）

### 需求与实现范围

- 解耦并移植内嵌章节、Chromaprint 音频指纹、关键帧视觉/卡片片尾、CJK 多语种前情/下集预告字幕、动漫预告派生，以及 `IntroDB` / `TheIntroDB` / `AniSkip + ARM` 限流社区源回退链。
- `EdlSeedImporter` 支持导入既有 `.edl` 文件时自动逆向抵消历史首尾偏移，并识别还原历史 `duration - 5s` 尾缓冲截断。
- 2026-12-02 在 `TimeNotchEngine` 修复批处理内 `DurationMs` 滞后刷新，使同轮派生分析器首扫生效。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/Plugins/TimeNotch.Analyzers.BuiltIn/`、`src/Plugins/TimeNotch.Metadata.Nfo/`。 |
| 本地验证 | 2026-12-02 单测通过（`EdlSeedImporter` 逆偏移与 `-5s` 还原、`NfoMetadataProvider` 多平台 ID 与 specials、`SubtitleCueAnalyzer` CJK 预告与 `EmbeddedChapterAnalyzer` 均通过）。 |
| 真实媒体验证 | 未在真实大体积 MKV/NAS 媒体库运行 FFmpeg/fpcalc/NVDEC，转入 `VERIFY.md`。 |

## [已交付] F-003 — 多播放器差异化策略投射管线（Jellyfin / Silo / Tofa / .edl）（2026-12-02）

### 需求与实现范围

- 库内始终保存无偏移原始秒数，下发时经 `DeliveryPolicyPipeline` 实时按连接器独立策略转换：支持全局与分类型 `Offset`、`duration - 5s` 片尾/预告护栏、首集片头策略、`Tofa` `Credits → outro`、`Silo` `Credits → recap`（避开强制下一集遮罩）及幂等哈希去重流水。
- `EdlSidecarConnector` 通过 `edl-managed.json` 严格执行所有权保护，清空片段时绝不误删非 TimeNotch 生成的用户原生 `.edl`。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Core/Delivery/DeliveryPolicyPipeline.cs`、`src/Plugins/TimeNotch.Connectors.BuiltIn/BuiltInConnectorsPlugin.cs`。 |
| 本地验证 | 2026-12-02 `DeliveryPolicyAndConnectorsTests` 4 项单测全部通过（覆盖 Silo `ED→recap`、首集抑制、Tofa 分类型偏移与尾护栏、EDL 托管保护）。 |
| 现网实测 | 尚未对接真实运行中的 Jellyfin / Silo / Tofa 实例验证 HTTP 下发，转入 `VERIFY.md`。 |

## [已交付] F-004 — 零成本 Git + GitHub Pages 静态中央库与模板（2026-12-02）

### 需求与实现范围

- `GitHubRegistryPlugin` 将符合准入来源与置信度门槛的片段剥离一切本地路径/密钥，按 `tmdb / bangumi / tvdb` 模 100 分桶输出确定性排序 JSON，通过单次原子 Git Trees Commit 推送，并支持拉取时按 `±1500ms` 时长变体精准回填。
- 配套 `deploy/registry-template/` 提供 JSON Schema、跨 ID 静态查找指针编译脚本与 GitHub Actions 发布流水线。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/Plugins/TimeNotch.Registry.GitHub/`、`deploy/registry-template/`。 |
| 本地验证 | 2026-12-02 单测通过（验证零路径泄露、第三方来源默认过滤、分桶路径与 BD/TV 时长变体隔离）。 |
| 现网实测 | 尚未在真实 GitHub 仓库与 Pages 站点验证推送/回填，转入 `VERIFY.md`。 |

## [已交付] F-005 — CrossWatch 风格多主题 Web 控制台与单容器打包模板（2026-12-02）

### 需求与实现范围

- 以 **TimeNotch** 品牌对齐 CrossWatch 交互范式：顶部遥测条 + 毛玻璃分段胶囊导航 + 星型拓扑概览 + 移动端底部 Dock + 帧级卡槽精修台（300ms 防抖 FFmpeg 抽帧），零外网字体依赖适配离线内网。
- 内置 `ThemeProvider` 与顶部主题切换面板，支持**深色玻璃态 / 明亮磨砂**双模与 **6 套双色极光渐变主题**（CrossWatch 极光青、Jellyfin 霓虹紫、Silo 矩阵翠、胶片熔金、珊瑚超新星、Tofa 绯樱光）实时切换与持久化；首页配备动态 SVG 光脉冲星型拓扑，精修台配备刻度标尺点击定位与画面角标 HUD。
- 新增 `deploy/Dockerfile` 与 `deploy/docker-compose.unraid.yml`，并在 `Program.cs` 修复无尾斜杠静态路由回退。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`web/`、`src/TimeNotch.Server/Program.cs`、`deploy/Dockerfile`、`deploy/docker-compose.unraid.yml`、`deploy/unraid/my-timenotch.xml`。 |
| 本地与浏览器验证 | 2026-12-03 Playwright 真实无头 Chromium 端到端验收通过：桌面（1440×900）与移动（390×844）双视口、深浅双模及 6 套极光主题切换持久化、5 路由无尾斜杠精准命中与零横向溢出均已实证（`V-005` 结案）。 |
| 容器现网实测 | 尚未在 Linux/Unraid 宿主实机构建 Docker 镜像与验证 NVDEC，继续由 `VERIFY.md`（`V-001`）跟踪。 |

## [已交付] F-006 — 异步扫描任务队列与实时进度流（2026-12-03）

### 需求与实现范围

- 在 `TimeNotch.Core` 新增严格 FIFO 单工作线程 `BackgroundJobCoordinator`，提供阶段进度上报、排队与运行中协作式取消（`POST /api/v1/jobs/{id}/cancel`）及按任务类型防重入查重（`GetActiveJob(kind)`）。
- 服务端暴露 `/api/v1/jobs`、`/api/v1/jobs/{id}` 与异步触发端点 `/jobs/scan`、`/jobs/project-all`、`/jobs/pull-seeds/{id}`、`/jobs/registry-push`；`QuietPeriodSchedulerHostedService` 在存在运行中扫描任务时保留已到期 Webhook 队列避免漏扫。
- 前端 `AppShell` 集成顶部实时任务进度条、可取消按钮及右上角后台任务队列历史弹窗。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Core/Orchestration/BackgroundJobCoordinator.cs`、`src/TimeNotch.Server/Program.cs`、`src/TimeNotch.Server/TriggerAndSchedulerServices.cs`、`web/src/components/AppShell.tsx`。 |
| 本地与浏览器验证 | 2026-12-03 xUnit 单测（串行调度/进度/取消/按类型查重）与 Playwright 实机浏览器触发扫描/全量下发/种子拉取并核验任务历史弹窗均通过。 |
| 现网实测 | 待真实大型媒体库高耗时扫描与取消实测（随 `V-002` 合并跟踪）。 |

## [已交付] F-007 — 存量播放器片段逆向导入种子（Pull Seeds）（2026-12-03）

### 需求与实现范围

- 在 `TimeNotchEngine.PullSeedsFromConnectorAsync` 与 `POST /api/v1/connectors/{id}/pull-seeds` / `/jobs/pull-seeds/{id}` 接入存量片段逆向拉取，支持历史起止偏移逆归一、`-5s` 尾缓冲还原，并以 `ExternalSeed` 参与仲裁。
- 拉取合并候选池时保留该集既有本地分析候选，且严格遵守 `±1500ms` 时长容差、`ManualUser` 不可变锁与墓碑防护。
- 前端新增 `PullSeedsModal` 弹窗并集成至「连接与策略」各连接器卡片，一键提交后台任务并在顶栏追踪进度。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Core/Orchestration/TimeNotchEngine.cs`、`src/TimeNotch.Server/Program.cs`、`web/src/components/PullSeedsModal.tsx`、`web/src/app/connections/page.tsx`。 |
| 本地与浏览器验证 | 2026-12-03 xUnit 单测（逆偏移、`-5s` 还原、人工锁/墓碑保护、保留既有候选）及 Playwright 浏览器端到端弹窗拉取流程均通过。 |
| 现网实测 | 尚未对接真实运行中的 Jellyfin / Silo / Tofa 拉取存量数据，随 `V-003` 跟踪。 |

## [已交付] F-008 — 定时批量推送中央库与多通道事件通知（2026-12-03）

### 需求与实现范围

- 新增 `RegistryBatchSyncHostedService` 按 `TIMENOTCH_REGISTRY_SYNC_INTERVAL_MINUTES`（默认 360 分钟）自动触发脱敏批量推送并跳过零 diff 提交。
- 新增 `BuiltInNotificationsPlugin` 与 `ConfiguredMultiChannelNotifier`，内置 Gotify、Discord 与通用 Webhook 三大脱敏事件通道，支持扫描完成、冲突告警、投射失败、中央库推送四类事件独立订阅与 `/api/v1/notifications` 增删改查/测试接口。
- 前端 `NotificationsAndWebhooksSection` 提供完整的通知通道可视化管理、AES-GCM 加密 Token 保护与「测试发送」入口。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Server/NotificationAndRegistryServices.cs`、`src/TimeNotch.Server/Program.cs`、`web/src/components/NotificationsAndWebhooksSection.tsx`。 |
| 本地与浏览器验证 | 2026-12-03 xUnit 单测（事件路由、异常隔离）及 Playwright 端到端创建通知通道并实发 HTTP POST（含 Bearer 头校验）至本地 Mock 接收端验证通过。 |
| 现网实测 | 尚未对接真实自托管 Gotify / Discord Webhook 生产通道。 |

## [已交付] F-009 — 控制台深度交互增强（剧集视图、流水抽屉、外部插件注册、Webhook 面板与工作台手柄）（2026-12-03）

### 需求与实现范围

- 剧集页支持「单集列表 / 剧集分组」双视图；精修台新增指针可拖拽 IN/OUT 手柄（含键盘 `ArrowLeft`/`ArrowRight`、`[`/`]`/`,`/`.`, `Cmd+S`, `Esc`）。
- 新增独立可筛选 `ProjectionJournalDrawer` 投射流水抽屉（首页与连接器页均可直达）；连接器策略编辑器开放分类型独立偏移（`PerKindStartOffset`/`PerKindEndOffset`）与 EDL 首集 `MarkerOnly` 动作码说明。
- 插件页提供 HTTP/JSON 外部插件可视化注册/注销表单并将清单持久化写入 `data/plugins/*.plugin.json`；连接器页新增 Webhook URL 一键复制生成器、模拟触发与实时静默防抖队列监控面板。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`web/src/components/ProjectionJournalDrawer.tsx`、`web/src/components/Workbench.tsx`、`web/src/components/NotificationsAndWebhooksSection.tsx`、`web/src/app/plugins/page.tsx`、`web/src/app/connections/page.tsx`、`src/TimeNotch.Core/PluginHost/TimeNotchPluginRegistry.cs`。 |
| 本地与浏览器验证 | 2026-12-03 xUnit 单测及 Playwright 端到端实测全部交互（含 FFmpeg 真实 JPEG 抽帧、拖拽与快捷键微调、插件落盘持久化与注销清理、Webhook 入队与流水抽屉筛选）零报错通过。 |

## [已交付] F-010 — PostgreSQL 数据持久化插件（2026-12-03）

### 需求与实现范围

- 新增独立插件项目 `src/Plugins/TimeNotch.Data.Postgres`，基于 `Npgsql.EntityFrameworkCore.PostgreSQL` 完整实现 `IDataStoreProvider` 5 大仓储，使用 `jsonb` 字段、重试机制与可配独立 Schema（`TIMENOTCH_POSTGRES_SCHEMA`）。
- 新增 `DataStoreSelector` 支持经 `TIMENOTCH_DATASTORE=postgres` + `TIMENOTCH_POSTGRES_CONNECTION` 切换数据库，并在 `InitializeAsync` 中叠加幂等 `CREATE TABLE/INDEX IF NOT EXISTS` 建表脚本，兼容共享 PostgreSQL 15/16/17 实例。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/Plugins/TimeNotch.Data.Postgres/PostgresDataStorePlugin.cs`、`src/TimeNotch.Server/DataStoreSelector.cs`、`deploy/unraid/my-timenotch.xml`、`deploy/docker-compose.unraid.yml`。 |
| 本地验证 | 2026-12-03 xUnit 单测通过（验证 7 表 `jsonb` 与唯一索引 DDL 生成、自定义 Schema 幂等脚本、非法 Schema 名称防注入拦截及 `DataStoreSelector` 切换校验）。 |
| 实库验证 | 本机未运行 PostgreSQL 实例，实库连接与共享库读写验证转入 `VERIFY.md`（`V-006`）。 |
