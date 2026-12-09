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
| 实库验证 | 2026-12-03 已完成 PostgreSQL 16 共享库实测（`V-006` 结案）。 |

## [已交付] F-011 — 实时新文件入库、范围扫描重建、海报墙与多模态季级共识精度加固（2026-12-07）

### 需求与实现范围

- 实现 `FileSystemWatcher` + NFS/SMB 轻量轮询 + Webhook 定向入库（含写入稳定门控）与 6 级范围 × 3 种策略（`Incremental` / `RebuildAuto` / `RebuildAll`）扫描重建，严格保护 `ManualUser` 人工锁定与墓碑。
- 升级为 Tofa 风格深色海报墙、多级封面解析与剧集元数据自定义弹窗，并在精修台提供直连/FFmpeg 分片流播、多音轨/多字幕切换与「跳过片头」实测 HUD。
- v1.0.1 ~ v1.0.3 持续加固识别精度：禁用默认盲猜预告、新增 Chromaprint 全季多邻集集群投票与 EOF 吸附、引入 `SeasonConsensusProfile` 过滤历史漂移 `.edl` 与单源社区噪声，并确立 `chapter (350) > chromaprint (325) > ExternalSeed (300)` 仲裁顺序。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Core/`、`src/Plugins/TimeNotch.Analyzers.BuiltIn/`、`src/TimeNotch.Server/`、`web/`（v1.0.0 ~ v1.0.3）。 |
| 本地与现网验证 | 2026-12-07 GitHub Actions Release 构建推送 `ghcr.io/inorihimea/timenotch:1.0.3`，已在 Unraid 实机对真实番剧库完成全季 `RebuildAuto` 精度实测通过。 |

## [已交付] F-012 — 全局默认投递策略、零 CPU Remux/HEVC Copy 流播与 60 FPS 精修播控（2026-12-07）

### 需求与实现范围

- 新增 `DeliveryPolicyResolver` 与 `/api/v1/delivery-policy/global`（支持保存并一键全库重投射），各播放器连接器默认继承全局共享投递策略（含分类型 Intro/Credits/Recap/Preview/Commercial 偏移、尾护栏与首集策略），开启「独立覆写」后可按播放器单独定制且安全兼容既有配置。
- 优化 `MediaArtworkAndStreamService` 流式输出：H.264/HEVC 寻址保持 `-c:v copy`（HEVC 自动打 `hvc1` 标签且不兼容浏览器自动降级转码）、安全音轨免重编码复制，显著降低播放卡顿与 CPU 占用。
- 工作台播放头改为 60 FPS `requestAnimationFrame` DOM Ref 驱动，新增视频底部缓冲/片段进度条与顶层 `z-30` 标尺红针拖拽定位。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Contracts/`、`src/TimeNotch.Core/Delivery/`、`src/TimeNotch.Server/`、`web/src/app/connections/page.tsx`、`web/src/components/Workbench.tsx`（v1.0.4）。 |
| 本地与现网验证 | 2026-12-07 `dotnet test -c Release` 47/47 通过、`tsc --noEmit` 0 错误，GitHub Actions 发布 `1.0.4` 并在 Unraid 实机验证 `/delivery-policy/global` 与 `canRemuxHevcCopy` 正常。 |

## [已交付] F-013 — 检测精度基准与自动化回归评测套件（2026-12-07）

### 需求与实现范围

- 在 `src/TimeNotch.Core/Benchmark/AccuracyBenchmarkRunner.cs` 建立金标准模型（`BenchmarkDataset`）与确定性评测器，计算 Precision、Recall、F1、容差内命中率、边界 MAE/P95/Max 误差及分类型与逐条偏差明细。
- 在 `TimeNotchEngine.ExportBenchmarkDatasetAsync` 与 `GET /api/v1/benchmark/export`、`POST /api/v1/benchmark/evaluate` 实现脱敏金标准一键导出（彻底剥离路径与隐私凭据，排除 `ManualUser` 候选防泄题）与在线跑分，并在 `/settings` 页面提供可视化导出与评测面板。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Core/Benchmark/AccuracyBenchmarkRunner.cs`、`src/TimeNotch.Core/Orchestration/TimeNotchEngine.cs`、`src/TimeNotch.Server/Program.cs`、`web/src/app/settings/page.tsx`。 |
| 本地验证 | 2026-12-07 `AccuracyBenchmarkTests` 3 项（含 2 季 10 集痛点回归基准、FP/FN/漂移指标验算、零路径脱敏导出校验）全部通过。 |
| 发布与部署 | 已在本地构建就绪，待统一发版部署。 |

## [已交付] F-014 — 全局系统设置页与分析器参数可视化配置（2026-12-07）

### 需求与实现范围

- 新增持久化 `GlobalAnalyzerSettings` 模型（`Settings` 表键 `analyzer.global_config`）与 `GET/PUT /api/v1/settings/analyzer`、`POST /api/v1/settings/analyzer/reset` 接口，并由 `TimeNotchEngine` 自动钳制越界参数、控制各模态分析器与社区源/`.edl` 开关，实时透传至分析器 `Options`。
- 新增独立前端页面 `web/src/app/settings/page.tsx` 并接入 `AppShell` 胶囊导航与移动端 Dock，可视化管理分析器开关、Chromaprint 聚类与吸附阈值、默认 `.edl` 逆偏移配置及精度基准评测工作台。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Contracts/Models/DeliveryAndConfigModels.cs`、`src/TimeNotch.Core/Orchestration/TimeNotchEngine.cs`、`src/TimeNotch.Server/Program.cs`、`web/src/lib/api.ts`、`web/src/components/AppShell.tsx`、`web/src/app/settings/page.tsx`。 |
| 本地验证 | 2026-12-07 `AnalyzerSettingsAndSnapTests` 持久化与越界钳制单测通过；`npx tsc --noEmit` 0 错误；Next.js 10/10 静态路由导出并同步至 `wwwroot`。 |
| 发布与部署 | 已在本地构建就绪，待统一发版部署。 |

## [已交付] F-015 — Chromaprint 边界静音/黑场精修吸附（Snap-to-Cut）（2026-12-07）

### 需求与实现范围

- 在 `FFmpegMediaProbeService` 新增轻量音频静音检测 `DetectSilenceIntervalsAsync` / `ParseSilenceDetectOutput`，并增强 `DetectBlackIntervalsAsync` 支持局部窗口精确帧级黑场转场检测（`accurateFrames: true`，最小黑场降至 `0.04s`）。
- 升级 `ChromaprintSeasonAnalyzer` 至 `v1.2.0`，在多集共识与贴首/贴底处理后执行可选 `±3.5s` 局部窗口 `SnapBoundaryToCut`（优先短黑场切点，静音谷次之，双命中标为 `black+silence`，无特征保持原值，忽略超长暗场与非法跨度），并将吸附偏移证据写入 `Provenance.UpstreamReference`。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/Plugins/TimeNotch.Analyzers.BuiltIn/FFmpeg/FFmpegMediaProbeService.cs`、`src/Plugins/TimeNotch.Analyzers.BuiltIn/Analyzers/LocalMultiModalAnalyzers.cs`。 |
| 本地验证 | 2026-12-07 `dotnet test TimeNotch.sln -c Release` 55/55 全通过（覆盖 `silencedetect` 解析、黑场+静音双证据、长暗场过滤与无特征保原）。 |
| 真实媒体验证 | 待发版部署后在真实 NAS 番剧库全季 `RebuildAuto` 验证边界误差收敛效果。 |

## [已交付] F-016 — 播放器投递回读校验与对账修复（Delivery Reconciliation）（2026-12-08）

### 需求与实现范围

- 新增 `DeliveryReconciler`、`TimeNotchEngine.ReconcileConnectorAsync`、`GetLastReconcileReportAsync` 与 `RetryFailedProjectionsAsync`，支持从目标播放器回读实际片段并与按生效策略计算出的期望值逐槽位比对（精确对齐 Silo `ED→recap` 纯跳过槽位），产出 `Synced / Drifted / Missing / ExtraOnTarget / UnresolvedTarget / Failed` 报告并支持一键自动修复。
- 新增 `ReconcileEndpoints`（`GET /connectors/{id}/reconcile/latest`、`POST /connectors/{id}/reconcile`、`POST /jobs/reconcile/{id}`、`POST /projections/retry-failed`）；前端新增 `ReconcileModal` 对账弹窗、连接器卡片「对账」按钮及投射流水抽屉「重试失败」按钮。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Core/Delivery/DeliveryReconciler.cs`、`src/TimeNotch.Core/Orchestration/TimeNotchEngine.Reconcile.cs`、`src/TimeNotch.Server/Endpoints/ReconcileEndpoints.cs`、`web/src/components/ReconcileModal.tsx`、`web/src/app/connections/page.tsx`、`web/src/components/ProjectionJournalDrawer.tsx`。 |
| 本地与 E2E 验证 | 2026-12-08 `DeliveryReconciliationTests` 与 `EndToEndServerAndMockPlayersTests`（Mock Jellyfin 篡改漂移检测 + 一键自动修复回正）全部通过。 |

## [已交付] F-017 — 季级批量时间编辑、来源批处理与工作台撤销/审计历史（2026-12-08）

### 需求与实现范围

- 新增 `TimeNotchEngine.BatchAndAudit.cs` 与 `BatchAndAuditEndpoints.cs`：实现 `POST /api/v1/files/batch/nudge`（整季相对偏移，默认保护 `ManualUser` 与墓碑）、`POST /api/v1/files/batch/adopt-provider`（按候选来源批量采纳）与 `GET /api/v1/files/{id}/audit-history`（最近 30 条单集修改审计记录）。
- 在剧集详情页（`SeriesDetailView`）接入「批量微调 ±s」与「按来源采纳」面板；在精修台新增 `useEditHistory` 本地 Undo/Redo 栈（`Cmd/Ctrl+Z` / `Cmd/Ctrl+Shift+Z`）与 `AuditHistoryPanel` 一键回填历史时间码。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Core/Orchestration/TimeNotchEngine.BatchAndAudit.cs`、`src/TimeNotch.Server/Endpoints/BatchAndAuditEndpoints.cs`、`web/src/components/SeriesDetailView.tsx`、`web/src/components/workbench/useEditHistory.ts`、`web/src/components/workbench/AuditHistoryPanel.tsx`。 |
| 本地验证 | 2026-12-08 `BatchEditAndAuditTests` 与前端 Vitest `useEditHistory` 栈单测全部通过。 |

## [已交付] F-018 — 播放器硬件转码回退（VAAPI / QSV / NVENC）与字幕增强（2026-12-08）

### 需求与实现范围

- 扩展 `GlobalAnalyzerSettings` 支持 `PlaybackTranscodeMode`（`Auto / Software / Vaapi / Qsv / Nvenc`）与 `VaapiDevicePath`；升级 `MediaArtworkAndStreamService` 实现启动期可用硬件编码器探测、按后端组装 GPU 参数及首包预读自动回退 `libx264`（确保硬件初始化失败零黑屏）。
- 在 `/playback-info` 透出实际回退编码器与 `hasStyledAssSubtitles` 标记；在 `/settings` 与 `Workbench` 播放徽章中可视化配置与展示加速路径和 ASS→VTT 状态。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Contracts/Models/DeliveryAndConfigModels.cs`、`src/TimeNotch.Server/MediaArtworkAndStreamService.cs`、`src/TimeNotch.Server/Program.cs`、`web/src/app/settings/page.tsx`、`web/src/components/Workbench.tsx`。 |
| 本地验证 | 2026-12-08 `MediaArtworkAndStreamTests`（覆盖 HEVC Copy、NVENC、VAAPI、QSV、Software 参数构造）通过；真实 GPU/核显编码待 Unraid 宿主部署后实证。 |

## [已交付] F-019 — 核心超大文件模块化拆分重构（2026-12-08）

### 需求与实现范围

- 将 `TimeNotchEngine` 拆分为 5 个职责内聚的 `partial` 文件（核心入库分析、投射与种子拉取、批量编辑与审计、回读对账、全局设置与基准导出）。
- 将 `Program.cs` 拆出 `Models/ServerDtos.cs` 与 5 个领域端点模块（`SettingsAndBenchmarkEndpoints`、`ReconcileEndpoints`、`BatchAndAuditEndpoints`、`IntegrationsEndpoints`、`OperationsEndpoints`）并公开 `public partial class Program;`。
- 将 `Workbench.tsx` 拆出 `web/src/components/workbench/`（`types.ts`、`useEditHistory.ts`、`AuditHistoryPanel.tsx`、`WorkbenchInspectorTabs.tsx`、`WorkbenchRuler.tsx`），保持全部公开路由与行为 100% 兼容。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现与验证 | 2026-12-08 全解耦编译 0 警告 0 错误，全套 62 项后端测试、6 项 Vitest 与 10/10 静态导出全部通过。 |

## [已交付] F-020 — 前端自动化测试与 Mock 播放器端到端集成测试（2026-12-08）

### 需求与实现范围

- 在 `web/` 接入 `vitest`（`web/vitest.config.mts` + `web/src/__tests__/core.test.ts`）覆盖时间码编解码、枚举格式化与工作台 Undo/Redo 栈。
- 在 `tests/TimeNotch.Tests/EndToEndServerAndMockPlayersTests.cs` 引入 `Microsoft.AspNetCore.Mvc.Testing`（`WebApplicationFactory<Program>`）与本地 Mock Jellyfin/Silo HTTP 服务器，完整实测鉴权握手、带偏移投递、Silo `ED→recap`、篡改漂移检测、自动修复、审计历史与基准导出全链路，并纳入 `.github/workflows/ci.yml`。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现与验证 | 2026-12-08 `dotnet test -c Release` 62/62 通过，`pnpm --dir web test` 6/6 通过，CI 流水线已同步补齐 `/settings` 路由冒烟与 Vitest 门禁。 |

## [已交付] F-021 — 运维加固：SQLite 自动热备份、运行指标接口与安全引导（2026-12-08）

### 需求与实现范围

- 新增 `SqliteBackupService` 与 `SqliteBackupHostedService`：通过 SQLite `VACUUM INTO` 执行在线一致性热备份与自动轮转（`TIMENOTCH_BACKUP_INTERVAL_HOURS` / `TIMENOTCH_BACKUP_RETENTION_COUNT`），下载端点严格白名单校验隔离 `.master.key`。
- 新增 `OperationsEndpoints`（`GET /api/v1/system/metrics`、`GET/POST/DELETE /api/v1/system/backups`、安全下载接口）与前端 `OperationsAndSecuritySection`，在 `/settings` 展示运行指标、未鉴权 `/stream` 暴露警告与一键热备份管理。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Server/SqliteBackupService.cs`、`src/TimeNotch.Server/Endpoints/OperationsEndpoints.cs`、`web/src/components/OperationsAndSecuritySection.tsx`、`web/src/app/settings/page.tsx`。 |
| 本地与实机冒烟 | 2026-12-08 `OperationsBackupAndMetricsTests` 与真实 Release 服务进程冒烟均通过（验证热备份 SQLite 3 文件头有效、轮转生效、`.master.key` 下载返回 HTTP 404）。 |

## [已交付] F-022 — 安全默认值：会话签名修复、未鉴权仅限内网与登录限流（2026-12-09）

### 需求与实现范围

- 修复 `OptionalAuthService` 会话签名缺陷：废弃以 `.master.key` 路径字符串作 HMAC 种子，改用数据目录独立随机 `.session.key`（POSIX `0600`）混入管理员密码摘要派生密钥，令牌升级 `tn2` 前缀与随机 nonce（改密立即失效旧会话，同步加固 `.master.key` 为 `0600`）。
- 新增 `SecurityGuards.cs`（`NetworkAccessGuard` + `LoginAttemptThrottle`）：未配置鉴权时 `/api/*` 仅允许回环/私网/CGNAT(Tailscale)/ULA（同步检查 `X-Forwarded-For`/`X-Real-IP`/`CF-Connecting-IP`/`True-Client-IP`/`Forwarded`），公网来源返回 HTTP 403 并由前端展示明确锁屏提示（`TIMENOTCH_ALLOW_PUBLIC_UNAUTHENTICATED=true` 可显式放行）；收紧 Webhook 免鉴权仅限 `POST /api/v1/webhooks/{source}`，保护 `GET /api/v1/webhooks/queue`；登录失败按 IP 15 分钟 10 次限流（HTTP 429）。
- 移除 `AllowAnyOrigin` 全开 CORS，默认仅同源，`TIMENOTCH_CORS_ORIGINS` 显式白名单（开发环境自动放行 `:3000`）。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Server/OptionalAuthService.cs`、`src/TimeNotch.Server/SecurityGuards.cs`、`src/TimeNotch.Server/Program.cs`、`src/TimeNotch.Server/Endpoints/OperationsEndpoints.cs`、`src/Plugins/TimeNotch.Storage.BuiltIn/BuiltInStoragePlugin.cs`、`web/src/lib/api.ts`、`web/src/components/AppShell.tsx`、`web/src/components/OperationsAndSecuritySection.tsx`、`deploy/docker-compose.unraid.yml`、`deploy/unraid/my-timenotch.xml`。 |
| 本地与实机冒烟 | 2026-12-09 新增 `SecurityHardeningTests`（24 项用例，总计 89/89 通过）；独立 worktree 实证复现 v1.1.4 伪造 cookie 绕过鉴权（HTTP 200），修复后返回 HTTP 401；Release 实机冒烟验证内网 200、公网反代 403、恶意 Origin 无 CORS、`.session.key` 权限 `0600`。 |

## [已交付] F-023 — 社区基础设施：英文文档、贡献指南、安全策略与 Issue 模板（2026-12-09）

### 需求与实现范围

- 新增英文 `README.en.md`（与中文 `README.md` 互链）、`CONTRIBUTING.md`、`SECURITY.md`（含私密漏洞报告渠道与 `< 1.2.0` 会话伪造公告）与 `CODE_OF_CONDUCT.md`。
- 新增 `.github/ISSUE_TEMPLATE/`（`accuracy.yml` 引导附带脱敏 benchmark 导出、`bug_report.yml`、`feature_request.yml`、`config.yml`）与 `.github/pull_request_template.md`。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现与校验 | 2026-12-09 全部文档与模板落地，Markdown 相对链接检查 0 断链，YAML/XML 校验通过。 |

## [已交付] F-024 — 真实测试集、分型护栏配置表与待复核收件箱（2026-12-09）

### 需求与实现范围

- 新增 `SegmentGuardrailProfile`（`Anime` / `Series` / `Movie` 自动分型），将原散落于 `ProvenanceArbiter` 的阈值集中收敛为可审阅、可对比配置表，并暴露 `GET /api/v1/settings/guardrail-profiles`。
- 扩展 `AccuracyBenchmarkRunner` 新增 `ParseDatasetJson` 与 `CompareProfiles`（输出 F1 / Precision / Recall / MAE / P95 差值及已修复/新回归列表）；新增 `tests/TimeNotch.Tests/Fixtures/realworld-regressions.golden.json`（覆盖 v1.0.1–v1.1.4 现网踩坑：漂移 EDL、损坏时长超长 AD、00:00 社区 Recap 误标、无 OP/ED 集、45 分钟剧集与剧场版电影）并在 CI 自动加载全部 `Fixtures/*.golden.json`。
- 新增 `TimeNotchEngine.GetReviewQueueAsync`、`GET /api/v1/segments/review-queue` 与剧集库 `/library/`「待复核」收件箱视图，按 `Conflicted` → `LowConfidence` → `Uncovered` 排序，一键直达精修台形成人工标注回流基准闭环。

### 状态与证据

| 层次 | 状态与证据边界 |
| --- | --- |
| 实现 | 已完成：`src/TimeNotch.Core/Arbitration/SegmentGuardrailProfiles.cs`、`src/TimeNotch.Core/Arbitration/ProvenanceArbiter.cs`、`src/TimeNotch.Core/Benchmark/AccuracyBenchmarkRunner.cs`、`src/TimeNotch.Core/Orchestration/TimeNotchEngine.SettingsAndBenchmark.cs`、`src/TimeNotch.Server/Endpoints/SettingsAndBenchmarkEndpoints.cs`、`web/src/lib/api.ts`、`web/src/app/library/page.tsx`、`tests/TimeNotch.Tests/Fixtures/realworld-regressions.golden.json`。 |
| 本地测试 | 2026-12-09 `dotnet test TimeNotch.sln -c Release` **92/92 通过**（含外部 golden JSON 自动回归、Profile A/B 对比与 Review Queue 单测、HTTP E2E），`pnpm --dir web typecheck / test (6/6) / build` 全绿。 |
