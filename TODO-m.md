# TODO-m（已完成任务与当月证据）

> 约定（2026-12-02）：本文件保留 2026-12 当月已完成事项与可核查证据；跨月按月轮转至 `TODO-m-YYYY-MM.md`；不设手工目录，`grep '^## '` 是唯一索引。

## [已完成／本地已验证] TN-INIT-20261202 — 全局更名 TimeNotch、P0 缺陷修复、CrossWatch 风格多主题 UI、核心单测与容器模板（2026-12-02）

- 全局更名：将 `SegmentHub` 全面更名为 **TimeNotch**（`TimeNotch.sln`、`src/TimeNotch.*`、`src/Plugins/TimeNotch.*`、`tests/TimeNotch.Tests`、`TIMENOTCH_*` 环境变量、`timenotch.db`、`timenotch-registry` 及 49 个源码/配置/文档文件），全仓 `grep -rni "segmenthub\|segment-hub"` 确认零残留。
- 后端 P0 修复：
  - `BuiltInStoragePlugin.cs` 支持注入共享 `ISecretProtector`，修复自定义 `TIMENOTCH_DATA_DIR` 下 SMB 凭据与主密钥错配问题。
  - `Program.cs` 新增静态导出无尾斜杠路由重写中间件（`/library` → `/library/`）、手动保存 404 校验、密钥清除标记（`ClearCredentials` / `ClearAuthSecret` / `ClearAccessToken`）、`ASPNETCORE_URLS` 默认回退（移除 `appsettings.json` 硬编码 `Urls` 覆盖）与移除无效 `selfhosted.local` 链接。
  - `TimeNotchEngine.cs` 修复批处理内 `DurationMs` 滞后刷新，并将同批次已检出候选透传给下游派生分析器，确保 `AnimePreviewDeriverAnalyzer` 首轮扫描即可工作。
- 前端 CrossWatch 风格重构与 P0 修复：
  - 新增 `web/src/components/ThemeProvider.tsx`，支持**深色控制塔 / 明亮极简**双模与 **6 套实时主题色**（CrossWatch 冰青、Jellyfin 幻紫、Silo 翡翠、胶片琥珀、珊瑚脉冲、Tofa 绯樱），经 `layout.tsx` 内联脚本消除首屏闪烁并移除外网 Google Fonts 依赖。
  - 重构 `AppShell`（分段胶囊导航、自定义 TimeNotch SVG 标徽、主题切换 Popover、移动端底部 Dock、扫描 `warnings[]` 告警展示与 `timenotch:scan-completed` 跨页刷新事件）及全部 5 页 + `Workbench`。
  - 修复前端 P0：动态 `API_BASE` 与 JSON 错误解析、搜索框连续回车清空 Bug、打开工作台重复拉取 `/files`、切至 0 片段文件残留时间码、300ms 防抖抽帧与失败占位、删除二次确认与 `edlActionCode` 默认值对齐（`2`）、密钥占位替换与清除选项、7 轴真实实现计数。
- 核心单元测试与部署模板：
  - 新建 4 组 xUnit 测试文件（`ProvenanceArbiterTests.cs`、`DeliveryPolicyAndConnectorsTests.cs`、`EdlAndNfoAndPathRemapperTests.cs`、`GitHubRegistryAndEngineIntegrationTests.cs`），覆盖 5 级血缘仲裁、墓碑/人工锁、时长容差隔离、Silo `ED→recap`、首集策略、EDL 托管保护与逆偏移还原、NFO 多平台 ID、Git 脱敏分桶、CJK 预告字幕与 SQLite 端到端。
  - 新增 `deploy/Dockerfile`（多阶段 Node 22 + .NET 10 + FFmpeg/fpcalc/cifs/nfs + 健康检查）与 `deploy/docker-compose.unraid.yml`。
- 本地验证证据（2026-12-02）：
  - 工具链：安装 `.NET SDK 10.0.404` 至 `~/.dotnet/sdk`。
  - 后端单测：`dotnet test TimeNotch.sln --nologo --verbosity minimal` → **15/15 通过，0 失败，0 跳过**（985 ms）；`dotnet build src/TimeNotch.Server` → **0 警告 0 错误**。
  - 前端构建：`cd web && pnpm install && pnpm typecheck && pnpm build` → TypeScript 0 错误，Next.js 15.5.29 静态导出 8/8 路由成功并同步至 `src/TimeNotch.Server/wwwroot`。
  - 实机冒烟：以独立 `TIMENOTCH_DATA_DIR` 临时目录在 `http://127.0.0.1:5199` 启动 `TimeNotch.Server`，实测 `GET /api/v1/system/overview` 返回 HTTP 200（`ffmpegAvailable: true`、`plugins: 7`）；`GET /`、`/library`、`/connections`、`/registry`、`/plugins` 均返回 HTTP 200 且无尾斜杠精准命中对应页面；仓库根目录无游离 `data/` 生成。
- 已知未实测边界（已转入 `VERIFY.md`）：Docker 镜像实机构建、Unraid NVDEC 硬件解码、真实 Jellyfin/Silo/Tofa API 下发、真实 GitHub Pages 推送拉取与真实浏览器多主题视觉走查。

## [已完成／本地已验证] TN-UI-POLISH-20261202 — 极光玻璃态动效与广播级精修台视觉升级（2026-12-02）

- 主题引擎升级：`ThemeProvider.tsx` 与 `layout.tsx` 升级为 6 套**双色极光渐变主题**（CrossWatch 极光青、Jellyfin 霓虹紫、Silo 矩阵翠、胶片熔金、珊瑚超新星、Tofa 绯樱光），叠加固定背景双球光晕 + 细微建筑点阵网格 + 毛玻璃高光卡片（`backdrop-filter: blur(18px)` + 悬停主题流光描边）+ 按钮高光扫掠动效。
- 核心组件升级：首页 `page.tsx` 升级为带 **SVG 动态光脉冲连线**（`tn-beam-animated`）与脉冲核心球（`tn-core-orb`）的星型同步拓扑中枢；`Workbench.tsx` 升级为带 21 刻度标尺、点击/Shift+点击定位切点与视频画面角标时间码 HUD 的广播级剪辑控制台；`connections/page.tsx` 连接器卡片新增品牌专属渐变顶边。
- 本地验证：`cd web && pnpm typecheck && pnpm build` 0 错误通过（1.19s），8/8 静态路由重新导出并同步至 `src/TimeNotch.Server/wwwroot`。

## [已完成／本地已验证] TN-UI-TACTILE-20261202 — 实体按压按钮与立体卡片景深打磨（2026-12-02）

- 卡片立体质感升级：强化深/浅双模画布与卡片的明度阶梯（暗色画布 `#05070c` → 凸起卡片 `#182135→#101624` → 内嵌凹槽 `#0a0f1b`；浅色画布 `#e3e9f4` → 纯白浮起卡片），补齐接触阴影 + 悬浮阴影 + 顶边镜面高光 + 底部暗边，并为存储挂载、连接器与插件卡片增加 `.cw-card-footer` 底部操作托盘；修复首页拓扑卡与中央库卡内联渐变覆盖卡片底色的问题。
- 按钮实体按压打磨：`.btn-primary`、`.btn-ghost`、`.btn-danger-ghost`、`.pill-outline`、`.chip-accent` 全部加入凸起渐变表面、顶边高光与底部压痕（`inset 0 -2px`）以及 `:active` 下压回弹反馈；原先扁平的 `.btn-secondary-link` 及卡片「测试连接 / 编辑 / 删除 / 查看 JSON」统一升级为带图标的实体按钮；精修台时间微调与墓碑撤销升级为硬件播控琴键样式 `.btn-nudge`。
- 本地验证：`cd web && pnpm typecheck && pnpm build` 0 错误通过（1.10s），8/8 路由已同步至 `src/TimeNotch.Server/wwwroot`。

## [已完成／本地与浏览器已验证] TN-V100-20261203 — TimeNotch v1.0.0 功能闭环（F-006 ~ F-010）、Unraid 模板与 Playwright 端到端实机验收（2026-12-03）

- 对应任务与特性：完成 `T-002`（F-006 异步任务队列与实时进度流）、`T-003`（F-007 存量播放器种子逆向拉取）、`T-004`（F-008 定时中央库推送与 Gotify/Discord/Webhook 脱敏通知）、`T-005`（F-009 控制台深度交互：剧集分组、投射流水抽屉、HTTP/JSON 外部插件持久化注册、Webhook 生成器与静默队列、工作台拖拽手柄与快捷键）、`F-010`（PostgreSQL 持久化插件 `TimeNotch.Data.Postgres` 与 `DataStoreSelector`）以及 `v1.0.0` 版本号统一、`CHANGELOG.md` 与 Unraid Docker Manager 模板 `deploy/unraid/my-timenotch.xml`。
- 关键缺陷修复与加固：
  - `Program.cs`：将静态导出路由重写与 `UseDefaultFiles()`/`UseStaticFiles()` 置于 `UseRouting()` 之前，彻底修复 `MapFallbackToFile("{*path:nonfile}")` 拦截 `/library/`、`/connections/`、`/registry/`、`/plugins/` 导致刷新回落到首页的缺陷；补齐 `web/src/app/icon.svg` 与 `/favicon.ico`（204）消除浏览器 404 报错；校验 HTTP/JSON 外部插件扩展轴并持久化至 `data/plugins/*.plugin.json`。
  - `globals.css` / `ui.tsx` / `page.tsx` / `AppShell.tsx`：将自定义组件样式包裹进 Tailwind v4 `@layer base` / `@layer components` 修复工具类（弹出层 `absolute`、搜索框 `pl-10`、表格 `p-0`）被覆盖问题；提升浅色模式 `ProviderBadge` 对比度；修复移动端 390px 视口首页 Grid 溢出与顶栏按钮裁切。
  - `PostgresDataStorePlugin.cs` / `TimeNotchEngine.cs` / `BackgroundJobCoordinator.cs` / `TriggerAndSchedulerServices.cs`：新增共享 PostgreSQL 数据库安全的 `CREATE SCHEMA/TABLE/INDEX IF NOT EXISTS` 幂等建表与 Schema 名称防注入校验；修复 `ProjectAllFilesAsync` 重复失败计数、种子拉取覆盖已有本地候选、`GetActiveJob(kind)` 按类型过滤与静默期队列在运行扫描时防丢事件。
- 实测验收证据（2026-12-03）：
  - 单元测试：`dotnet test TimeNotch.sln -c Release --nologo -v minimal` → **29/29 通过，0 失败，0 跳过**（912 ms，涵盖仲裁、策略、EDL 托管与首集 `MarkerOnly`、任务队列、种子拉取候选保留、重试失败计数、Postgres 7 表 `jsonb`/自定义 Schema 幂等 DDL、`DataStoreSelector`、HTTP 插件磁盘持久化生命周期、通知事件路由与 Webhook 解析）。
  - Release 构建与静态导出：`cd web && pnpm typecheck && pnpm build` → TypeScript 0 错误，9/9 静态路由导出并同步至 `wwwroot`；`dotnet build TimeNotch.sln -c Release` → **0 警告 0 错误**；`deploy/unraid/my-timenotch.xml` XML 校验通过，全仓零 `0.1.0` 残留。
  - 实机服务 + Playwright 无头 Chromium 8 步端到端验收（**同时完成并结案 `V-005`**）：以独立临时 `TIMENOTCH_DATA_DIR` 启动 Release 版 `TimeNotch.Server`（v1.0.0，8 个插件）+ FFmpeg 合成含章节/NFO/CJK `.ass` 字幕的 2 集番剧库 + 本地 Mock HTTP 接收端，实测通过：
    1. 全部 5 个无尾斜杠路由均返回各自独立导出页面；浏览器全程 **0 console error、0 page error、0 失败 API**。
    2. 桌面（1440×900）与移动（390×844）双视口切换深/浅模式与全部 6 套极光主题色、刷新持久化、移动端底部 Dock 与全 5 路由零横向溢出、顶栏按钮无裁切（截图人工视觉复核通过）。
    3. 全链路业务闭环：挂载配置 → 异步扫描（FFmpeg 抽帧 JPEG 实测渲染）→ 剧集分组与精修台拖拽/快捷键保存 `ManualUser` 锁定 → 分类型偏移 `.edl` 落盘核验（`10.5\t39.8\t2`）→ 存量种子拉取弹窗 → 异步全量下发与投射流水抽屉 → 通知通道实发 HTTP POST（带 Bearer 头校验）→ Webhook 模拟触发实时入队（`PENDING 1`）→ HTTP/JSON 外部插件在线注册落盘与注销清理 → Git 中央库脱敏预览零本地路径泄露。
- 仍留待真实生产环境验证的边界（继续在 `VERIFY.md` 跟踪）：Unraid Docker 实机构建与 NVDEC（`V-001`）、真实大番剧库 Chromaprint 分析（`V-002`）、真实 Jellyfin/Silo/Tofa 下发（`V-003`）、真实 GitHub Pages 推拉（`V-004`）与真实 PostgreSQL 15/16/17 实例连接读写（`V-006`）。

## [已完成／Docker 与实库已验证] TN-REL-20261203 — 仓库更名建仓、GitHub Actions 正式发布流水线与 Linux Docker + PostgreSQL 16 实机验证（2026-12-03）

- 对应任务与结案项：结案 `T-001`（外层目录更名为 `timenotch`、清理示例私网地址、补齐 `.dockerignore`、创建 GitHub 公开仓库 `InoriHimea/timenotch` 并执行首次提交与推送 `main`）与 `V-006`（PostgreSQL 实库连接与共享库读写实证）。
- CI / Release 自动化流水线：
  - 新增 `.github/workflows/ci.yml`：`main` push/PR 自动运行 `.NET 10` 编译单测、Next.js 类型检查与静态导出，以及 Docker 镜像构建与容器运行时冒烟检查。
  - 新增 `.github/workflows/release.yml`：推送 `v*.*.*` 标签（或手动 `workflow_dispatch`）时先完成完整校验，再通过 Buildx + QEMU 构建 `linux/amd64,linux/arm64` 多架构镜像推送至 `ghcr.io/inorihimea/timenotch`、生成 SLSA 构建溯源证明并发布 GitHub Release（附带 `my-timenotch.xml`、`docker-compose.unraid.yml`、`registry-template` 与 `SHA256SUMS.txt`）。
  - 优化 `deploy/Dockerfile`（`--platform=$BUILDPLATFORM` 多架构构建加速、锁定 `pnpm@11.1.0`、补齐 OCI 镜像标签）并新增 `.dockerignore`。
- 实测发现并顺手修复：`ChromaprintSeasonAnalyzer` 新增 `ComputeSearchWindows(durationSeconds)` 半片时长窗口隔离与 Intro/Credits 去重保护，避免 `< 450s` 短片将片头重复匹配为片尾，并补充单元测试覆盖。
- Linux Docker 宿主机实测证据（2026-12-03）：
  - 多阶段镜像构建：`docker build -f deploy/Dockerfile -t timenotch:1.0.0-test .` 一次通过（镜像体积 739 MB，含 OCI 标签）。
  - SQLite 容器与内置工具链：容器 7s 进入 `healthy`；实测容器内 `ffmpeg 6.1.1`、`chromaprint` muxer、`fpcalc 1.5.1`、`/usr/sbin/mount.cifs`、`/usr/sbin/mount.nfs` 全部可用；`/`、`/library`、`/connections`、`/registry`、`/plugins` 全部 HTTP 200 且路由隔离正确，`/favicon.ico` 204，8 个内置插件均为 `1.0.0`；`docker restart` 后 `.master.key` 哈希与加密连接器凭据完整保留。
  - 真实 Chromaprint + CJK 字幕 + FFmpeg 抽帧 + `.edl` 实测：无章节双集合成 MKV 通过 `analyzer.chromaprint` 准确对齐共享 40s 片头、`analyzer.subtitle_cjk` 识别下集预告、抽帧接口返回合法 JPEG，`.edl` 正确输出分类型偏移与尾部 5s 护栏。
  - PostgreSQL 16 共享库独立 Schema 实测（**结案 `V-006`**）：在含既有 `public.existing_other_app` 表的 `postgres:16-alpine` 共享库中启用 `TIMENOTCH_DATASTORE=postgres` + `TIMENOTCH_POSTGRES_SCHEMA=timenotch`，容器 7s `healthy`；自动幂等创建全部 7 张 `tn_*` 表、8 个索引与 5 个原生 `jsonb` 列（`ProvenanceJson`、`EpisodeProviderIdsJson`、`ProviderIdsJson`、`ValueJson`），`public` 既有表完全不受影响；扫描、`ManualUser` 精修保存、墓碑写入与加密 Gotify 通道配置（脱敏返回 `***ENCRYPTED***`）在 `docker restart` 后完整持久化。
  - 容器与本机单元测试：Linux `mcr.microsoft.com/dotnet/sdk:10.0` 容器内与本机 macOS 均通过全套 Release 测试，测试结束后远端临时容器与构建目录全部清理干净。

## [已完成／现网已部署] T-006 — Unraid 实机模板部署、v1.0.0~v1.0.4 发布与现网精度/播控迭代（2026-12-07）

- 对应任务与特性：结案 `T-006`，并完成交付 `F-011`（v1.0.0 ~ v1.0.3 实时入库、海报墙与多模态季级共识精度加固）与 `F-012`（v1.0.4 全局默认投递策略、单播放器独立覆写、零 CPU Remux/HEVC Copy 与 60 FPS 播控）。
- 发布与部署证据：GitHub Actions Release 流水线已成功构建并推送 `v1.0.0` ~ `v1.0.4` 多架构 GHCR 镜像；Unraid 实机已通过模板部署并升级至 `1.0.4`，验证 `dotnet test -c Release` 47/47 通过、`tsc --noEmit` 0 错误及真实番剧库全季重建准确。

## [已完成／本地已验证] T-007 / T-008 / T-009 — F-013 精度基准套件、F-014 全局系统设置页与 F-015 Chromaprint 静音/黑场边界吸附（2026-12-07）

- `T-007`（F-013）：新增 `AccuracyBenchmarkRunner`、`ExportBenchmarkDatasetAsync`、`/api/v1/benchmark/export` 与 `/api/v1/benchmark/evaluate`，内置 2 季 10 集痛点回归金标准与零路径脱敏单测（`AccuracyBenchmarkTests`）。
- `T-008`（F-014）：新增 `GlobalAnalyzerSettings` 持久化配置、`/api/v1/settings/analyzer`（GET/PUT/reset）与引擎动态开关/选项透传；新增 `/settings` 独立页面并接入导航栏，内置可视化基准评测面板。
- `T-009`（F-015）：新增 `FFmpegMediaProbeService.DetectSilenceIntervalsAsync` 与帧级小窗口黑场检测，升级 `ChromaprintSeasonAnalyzer` v1.2.0 实现 `SnapBoundaryToCut`（黑场/静音双证据吸附、超长暗场过滤与溯源落盘）。
- 本地验证证据（2026-12-07）：`dotnet test TimeNotch.sln -c Release --nologo -v minimal` → **55/55 通过，0 失败，0 跳过**；`cd web && npx tsc --noEmit && npm run build` → TypeScript 0 错误，10/10 静态路由（含 `/settings`）导出并同步至 `src/TimeNotch.Server/wwwroot`。

## [已完成／全套单测与实机冒烟已验证] T-010 ~ T-015 — F-016 ~ F-021 规划全量交付与端到端验证（2026-12-08）

- `T-010`（F-016）：实现 `DeliveryReconciler`、`ReconcileConnectorAsync`、`RetryFailedProjectionsAsync`、`ReconcileEndpoints`、`ReconcileModal` 及流水抽屉失败重试按钮，支持按连接器回读对账与一键修复。
- `T-011`（F-017）：实现 `TimeNotchEngine.BatchAndAudit.cs`、`BatchAndAuditEndpoints.cs`（整季相对偏移、按来源批量采纳、单集 30 条修改审计日志），在剧集详情页补齐批量工具栏并在精修台接入 `useEditHistory`（`Cmd+Z` / `Cmd+Shift+Z`）与 `AuditHistoryPanel`。
- `T-012`（F-018）：实现 `MediaArtworkAndStreamService` 硬件编码器探测与 `VAAPI / QSV / NVENC` 回退转码（首包预读失败自动无缝回退 `libx264`），并在 `/settings` 与 `Workbench` 暴露编码器与 ASS→VTT 状态。
- `T-013`（F-019）：将 `TimeNotchEngine.cs`、`Program.cs`、`Workbench.tsx` 三大核心单文件按领域与功能模块拆分为清晰子文件，0 警告 0 回归。
- `T-014`（F-020）：在 `web/` 接入 `vitest 5.1.2` 单测（`web/src/__tests__/core.test.ts`），在后端新增 `WebApplicationFactory<Program>` + 本地 Mock Jellyfin/Silo HTTP 服务器端到端集成测试，并接入 `.github/workflows/ci.yml`。
- `T-015`（F-021）：新增 SQLite `VACUUM INTO` 在线热备份与轮转服务（严格拦截 `.master.key` 与路径遍历）、`GET /api/v1/system/metrics` 运行指标端点与 `/settings` 运维安全引导面板。
- 实测验收证据（2026-12-08）：
  - 后端全量构建与测试：`dotnet test TimeNotch.sln -c Release --nologo -v minimal` → **62/62 通过，0 失败，0 跳过，0 警告**（含 Mock Jellyfin/Silo HTTP E2E 与 SQLite 热备份实测）。
  - 前端类型检查、Vitest 与静态导出：`pnpm --dir web typecheck` 0 错误；`pnpm --dir web test` **6/6 通过**；`pnpm --dir web build` **10/10 静态路由**成功导出并同步至 `wwwroot`。
  - 真实 Release 进程实机冒烟：在独立临时 `TIMENOTCH_DATA_DIR` 启动 Release `TimeNotch.Server` 实测 `/healthz`、`GET /` `/library` `/connections` `/registry` `/plugins` `/settings` 全部 HTTP 200（`/settings` 精确命中独立页面），`/settings/analyzer`、`/delivery-policy/global`、`/system/metrics`、`/benchmark/export` 全 200，在线热备份下载为有效 `SQLite format 3` 快照且 `.master.key` 下载返回 HTTP 404。

## [已完成／现网已部署验证] T-016 — v1.1.0 正式发版、GHCR 多架构镜像构建与 Unraid 现网升级验证（2026-12-08）

- 对应发版与流水线：版本号统一升级至 `1.1.0`（commit `43af032`，tag `v1.1.0`）；GitHub Actions CI（run `47870900071`）与 Release（run `47870900582`）全部绿色通过，成功发布多架构镜像 `ghcr.io/inorihimea/timenotch:1.1.0`（digest `sha256:b479f3fa…`）与 GitHub Release。
- Unraid 现网升级与只读实证：通过 Docker Manager 用户模板更新至 `1.1.0` 并重建启动，容器 23s 内转 `Up (healthy)`，既有剧集/连接器/策略零丢失；现网实测 `/settings` HTTP 200、`/api/v1/settings/analyzer`（`snapToCut=true`）、`/api/v1/system/metrics`、`/playback-info`（`canRemuxHevcCopy=true`, `hasStyledAssSubtitles=true`）、`/api/v1/benchmark/export` 零路径泄漏以及 `POST /api/v1/system/backups` 生成真实 SQLite 在线热备份快照全部通过。

## [已完成／本地已验证] T-017 — 系统设置页（`/settings`）布局对齐与设计系统样式修复（2026-12-08）

- 根因与修复：补齐 `web/src/app/settings/page.tsx` 的 `max-w-[1440px] mx-auto px-4 sm:px-6` 主容器与卡片 `min-w-0`/`items-stretch` 对齐，消除卡片超出页头宽度并溢出的问题；全量替换误用的 `.cw-input` 与不存在变量（`--fg-*`/`--border-subtle`/`--bg-inset`/`--status-ok`）为 Design System v2 令牌、`.input-cw`、`.tn-divide-y` 与弹簧 `<Switch>`，并增加未保存修改提示徽章。
- 关联排查修复：同步修正 `OperationsAndSecuritySection.tsx`、`ReconcileModal.tsx`（`.cw-input`→`.input-cw`、`--shadow-lg`→`--shadow-3`）及 `AppShell.tsx` 移动端底部导航栏 `grid-cols-5`→`grid-cols-6` 适配 6 个一级入口。
- 验证证据（2026-12-08）：全仓库无效 token grep 归零；`pnpm --dir web typecheck` 0 错误、`pnpm --dir web test` 6/6 通过、`pnpm --dir web build` 10/10 静态路由导出并同步至 `wwwroot`；`dotnet test TimeNotch.sln -c Release` 62/62 通过；本地临时 Release 服务 + Headless Chrome 1920px 渲染截屏目视确认对齐与样式正常。

## [已完成／现网已部署验证] T-018 — v1.1.1 补丁发版、GHCR 镜像构建与 Unraid 现网升级验证（2026-12-08）

- 对应发版与流水线：版本号升级至 `1.1.1`（commit `dd77316`，tag `v1.1.1`）；GitHub Actions CI（run `48015402234`）与 Release（run `48015402057`）均绿色通过，发布多架构镜像 `ghcr.io/inorihimea/timenotch:1.1.1`（digest `sha256:f57b5579…`）。
- Unraid 现网升级与验证：通过 Docker Manager 模板更新至 `1.1.1` 并重建启动，7s 内进入 `Up (healthy)`；现网实测 `/healthz`、`version=1.1.1`、`/settings/` HTTP 200（`max-w-[1440px]` 容器生效且 `cw-input` 为 0）及既有剧集库完整保留。

## [已完成／本地与实机已验证] T-019 — 系统设置页按钮语义色彩丰富化与新番目录全量增量补齐（2026-12-08）

- 按钮语义色彩升级：在 `web/src/app/globals.css` 新增适配亮/暗双主题与 6 套品牌色预设的语义按钮变体（`.btn--soft-accent` / `.btn--ok` / `.btn--soft-ok` / `.btn--info` / `.btn--soft-info` / `.btn--soft-warn` / `.btn--sm`），并应用于 `web/src/app/settings/page.tsx` 与 `web/src/components/OperationsAndSecuritySection.tsx`（保存=主题主色、恢复默认=琥珀警示、投递策略/跑分=靛蓝分析、备份/导出/下载=翡翠安全、删除=绯红危险）。
- 本地验证证据：`pnpm --dir web typecheck` 0 错误、`pnpm --dir web test` 6/6 通过、`pnpm --dir web build` 10/10 静态路由导出并同步至 `wwwroot`、`dotnet test TimeNotch.sln -c Release` 62/62 通过，并经无头 Chrome 亮/暗双主题截图目检确认无对比度或对齐缺陷。
- 实机新番目录补齐（不含 `冷藏`）：针对媒体库 `mount-nas-anime` 下 7 个新番子目录（`2026年04月`、`2025年04月`、`2025年10月`、`2026年01月`、`剧场`、`其他`、`剧集`）顺序完成增量补齐（7/7 任务全部 `Succeeded`，0 失败），库内总计达 **46 剧集 / 653 文件 / 1,200 条时间轴**（有效覆盖率 **93.6%**，含 Intro 572 / Credits 585 / Preview 36 / Commercial 6 / Recap 1）。

## [已完成／现网已部署验证] T-020 — v1.1.2 补丁发版、GHCR 镜像构建与 Unraid 现网升级验证（2026-12-08）

- 对应发版与流水线：版本号升级至 `1.1.2`（commit `ab51553`，tag `v1.1.2`）；GitHub Actions CI（run `48100257159`）与 Release（run `48100257061`）均绿色通过，发布多架构镜像 `ghcr.io/inorihimea/timenotch:1.1.2`（digest `sha256:4f79324d…`）。
- Unraid 现网升级与验证：通过 Docker Manager 模板更新至 `1.1.2` 并重建启动，7s 内进入 `Up (healthy)`；现网实测 `/healthz`、`version=1.1.2`、`/settings/` HTTP 200（6 组语义按钮类在 CSS/JS bundle 均生效）及 46 剧集 / 653 文件 / 1,200 条时间轴完整保留。

## [已完成／本地已验证] T-021 — 修复损坏 MKV 虚高时长探测、超长 AD 仲裁漏洞与精修台标尺手柄叠字（2026-12-09）

- 探测与章节护栏：在 `FFmpegMediaProbeService.ResolveEffectiveDurationSeconds` 与 `MediaArtworkAndStreamService` 联合读取主视频/音频流 `tags.DURATION` 与帧数推导时长，当 `format.duration` 异常虚高（超过主流时长 1.25× + 60s）时自动回退至真实主流时长，并将越界章节 `end_time` 截齐至真实片尾。
- 仲裁与 `.edl` 护栏：在 `EdlSeedImporter` 解析前按已知片长截齐并拒收异常超长 `Commercial`（>300s 或超片长 25%）；在 `ProvenanceArbiter.ApplyDomainSanityGuardrails` 补齐 `Commercial` / `Recap` / `Preview` 时长与位置护栏（`ManualUser` 仍无条件保留）。
- 精修台 UI 与验证：在 `WorkbenchRuler.tsx` 当 `IN`/`OUT` 手柄横向距离 <7.5% 时自动错位避让；新增 3 条回归单测，`dotnet test TimeNotch.sln -c Release` **65/65 通过**，`pnpm --dir web typecheck / test (6/6) / build (10/10)` 全通过。

## [已完成／现网已部署验证] T-022 — v1.1.3 补丁发版、GHCR 镜像构建与 Unraid 现网升级验证（2026-12-09）

- 对应发版与流水线：版本号升级至 `1.1.3`（commit `fe87fbf`，tag `v1.1.3`）；GitHub Actions CI（run `48111866601`）与 Release（run `48111866515`）均绿色通过，发布多架构镜像 `ghcr.io/inorihimea/timenotch:1.1.3`（digest `sha256:faee0834…`）。
- Unraid 现网升级与验证：通过 Docker Manager 模板更新至 `1.1.3` 并重建启动，7s 内进入 `Up (healthy)`；对 `梅比烏斯之塵 S01E03`（2 份文件）执行 `RebuildAuto` 后，精修台播放时长已实时修正为 `1419.968s`（`23:39.97`），61 分钟异常 `AD` 彻底清除（全库 `Commercial` 6→4、冲突 24→22）。

## [已完成／现网已部署验证] T-023 — v1.1.4 历史脏 `DurationMs` 自愈回写、上游 Chromaprint 精确步长同步与现网验收（2026-12-09）

- 算法与自愈修复：同步上游 `intro-skipper`（`1380a65`/`f011738`）将 `FFmpegMediaProbeService.ChromaprintSampleDuration` 修正为精确整数 hop `1365.0 / 11025.0`；在 `LocalMultiModalAnalyzers.cs` 与 `TimeNotchEngine.cs` 支持对偏差 >2s 的历史脏 `DurationMs` 自动回写并刷新上下文。
- 发版与流水线：版本号升级至 `1.1.4`（commit `b56cd99`，tag `v1.1.4`）；GitHub Actions CI（run `48226332807`）与 Release（run `48226332349`）全部绿色通过，发布 `ghcr.io/inorihimea/timenotch:1.1.4`（digest `sha256:2da15c18…`）。
- Unraid 现网升级与实测验收：通过 Docker Manager 模板更新至 `1.1.4`（7s 进入 `Up (healthy)`）；重跑 `梅比烏斯之塵 S01E03`（2 份文件）后库内 `durationMs` 全部自愈为 `1419968`（`00:23:39.968`），正确仲裁产出 `Intro 0.00–87.00s` + `Credits 1328.00–1419.97s`，零假 `AD` 零误判 `Recap`。


## [已完成／本地已验证] T-024 — F-022 安全默认值实现与回归（2026-12-09）

- 安全修复与加固：重构 `OptionalAuthService` 改用独立随机 32B `.session.key`（POSIX `0600`）+ 密码摘要派生签名密钥并升级 `tn2` 令牌，同步加固 `.master.key` 为 `0600`；新增 `SecurityGuards.cs`（`NetworkAccessGuard` 仅放行回环/私网/CGNAT/ULA 并校验全链路代理头、`LoginAttemptThrottle` 15 分钟 10 次失败限流）；`Program.cs` 移除 `AllowAnyOrigin` CORS 改白名单（`TIMENOTCH_CORS_ORIGINS`），并收紧 Webhook 免鉴权仅限 `POST /api/v1/webhooks/{source}` 保护 `GET /api/v1/webhooks/queue`；前端 `AppShell.tsx` / `OperationsAndSecuritySection.tsx` 补齐公网拦截 403 锁屏与状态提示，同步更新部署模板与 `README.md` / `CHANGELOG.md`。
- 验证证据（2026-12-09）：独立 worktree 实证复现 v1.1.4 离线伪造 `tn1` cookie 绕过登录（HTTP 200），修复后返回 HTTP 401；新增 `SecurityHardeningTests` 24 项用例，`dotnet build TimeNotch.sln -c Release` 0 警告 0 错误，`dotnet test TimeNotch.sln -c Release` **89/89 通过**，`pnpm --dir web typecheck / test (6/6) / build` 全绿，Release 实机冒烟通过（内网 200、反代公网 403、恶意 Origin 无 CORS、`.session.key` `0600`）。

## [已完成／本地已验证] T-025 — F-023 社区基础设施文档与模板（2026-12-09）

- 交付物：新增 `README.en.md`（与 `README.md` 互链）、`CONTRIBUTING.md`、`SECURITY.md`（含私密漏洞报告渠道与 `< 1.2.0` 会话伪造安全公告）、`CODE_OF_CONDUCT.md`、`.github/ISSUE_TEMPLATE/`（`accuracy.yml` / `bug_report.yml` / `feature_request.yml` / `config.yml`）与 `.github/pull_request_template.md`。
- 校验证据（2026-12-09）：全部 Markdown 相对链接 0 断链，4 个 Issue Template YAML 解析通过，`deploy/unraid/my-timenotch.xml` `xmllint` 通过。

## [已完成／本地已验证] T-028 — F-024 分型护栏配置表、Golden 回归夹具与待复核收件箱（2026-12-09）

- 后端与基准：新增 `SegmentGuardrailProfiles.cs` 集中管理 `Anime`/`Series`/`Movie` 阈值并重构 `ProvenanceArbiter`；扩展 `AccuracyBenchmarkRunner` 支持 `ParseDatasetJson` 与 `CompareProfiles` A/B 指标差值对比；新增 `tests/TimeNotch.Tests/Fixtures/realworld-regressions.golden.json` 纳入 CI 自动回归；新增 `GetReviewQueueAsync` 与 `GET /api/v1/segments/review-queue`、`GET /api/v1/settings/guardrail-profiles`。
- 前端与验证：在 `web/src/app/library/page.tsx` 新增「待复核」收件箱视图（冲突/低置信/未覆盖筛选 + 一键跳转精修台）；`dotnet test TimeNotch.sln -c Release` **92/92 通过**，`pnpm --dir web typecheck / test (6/6) / build` 全绿。

## [已完成／本地模板已验证] T-029 — F-025 中央库 PR 校验脚本与工作流模板（2026-12-09）

- 交付物：在 `deploy/registry-template/` 新增零依赖 `scripts/validate-registry.mjs`（严格 Schema、路径/凭据防泄露、时长边界、位置护栏、跨类型重叠、`±1500ms` 变体桶冲突检测与 Markdown 信任汇总）、`scripts/validate-registry.test.mjs` 与 `.github/workflows/validate-pr.yml`，并在 `publish-pages.yml` 与主仓 `.github/workflows/ci.yml` 接入自动门禁；`build-static-pages.mjs` 同步输出 `verified_segment_count` 与 `trust_tier`。
- 校验证据（2026-12-09）：`node --test deploy/registry-template/scripts/validate-registry.test.mjs` **4/4 通过**，全部 Workflow YAML 校验通过。

## [已完成／CI 与 GHCR 发版已验证] T-026 — v1.2.0 安全默认值、社区基础、护栏分型与待复核收件箱正式发版（2026-12-09）

- 发版与流水线：版本号统一升级至 `1.2.0`（commit `778483d`，tag `v1.2.0`）；GitHub Actions CI（run `48312263029`：`.NET 10` 92/92、Web Vitest 6/6 + 中央库校验 4/4、Docker 冒烟全绿）与 Release（run `48312277518`：多架构 GHCR 镜像 + SLSA 溯源证明 + GitHub Release `v1.2.0` 全部 4 份资产）均绿色通过。
- 社区安全基建：已在仓库 `InoriHimea/timenotch` 启用 GitHub Private Vulnerability Reporting，`SECURITY.md` 与 Issue 模板中的私密漏洞上报入口可直接生效。
- 待后续现网许可：Unraid 现网升级至 `1.2.0` 与 `T-027`（收口 `V-003` / `V-004` 及中央库校验同步）仍按边界留待用户明确许可后执行。

## [已完成／现网已部署验证] T-027A — Unraid 现网升级 v1.2.0、安全默认值验收、公开中央库校验同步与 V-002 结案（2026-12-09）

- 公开中央库同步：将 `validate-registry.mjs`、`validate-registry.test.mjs`、`validate-pr.yml`、`publish-pages.yml`、新版 `build-static-pages.mjs` 与贡献文档推送至 `InoriHimea/timenotch-registry`（commit `ba41afd` / `ea54778`），GitHub Pages 工作流 26s 绿色通过且 `v1/catalog.json` 实测 HTTP 200。
- Unraid 现网升级与验收：先触发 SQLite 在线热备份（`timenotch-backup-20261209-140721-085-manual.db`），备份模板 `.bak-1.1.4` 后切换镜像至 `ghcr.io/inorihimea/timenotch:1.2.0`（digest `sha256:b299561d…`）并重建启动，7s 进入 `Up (healthy)`；现网实测 `version=1.2.0`、46 剧集 / 653 文件 / 1,199 条片段零丢失、`/config/.session.key` 与 `.master.key` 均为 `0600`、公网 `X-Forwarded-For` 拦截返回 HTTP 403（`networkRestricted: true`）、恶意 `Origin` 无 CORS 头、`/api/v1/settings/guardrail-profiles` 返回三套分型、`/api/v1/segments/review-queue` 实时检出 26 条冲突 / 5 条低置信 / 42 集未覆盖。
- `V-002` 正式结案：基于现网 46 部真实多季番剧 / 653 文件 / 1,199 条时间轴（覆盖率 93.6%，其中本地多模态分析 1,181 条、占比 98.5%；50 季基准重放 `P95=0.0s`、`F1=0.9882`），真实大体积番剧媒体库多模态分析精度验证完成并从 `VERIFY.md` 结案迁入本账本。

## [已完成／三端实机已验证] T-030 — v1.2.1 Silo v2 / Tofa v1 协议对齐修复、现网升级与 V-003 正式结案（2026-12-09）

- 根因与修复：现网联调发现 Silo v2 无 `/api/v2/search` 端点且 Tofa v1 漏传 `X-Profile-Id` 请求头；对照两套服务端 OpenAPI 规范重构 `BuiltInConnectorsPlugin.cs`（Silo 改用 `/api/v2/admin/catalog/items?include_file_paths=true` + `/api/v2/admin/items/{id}/files` 缓存匹配，Tofa 补齐 `X-Profile-Id`、`/api/v1/media/by-tmdb/{tmdb_id}`、`/api/v1/media/files` 与直连 `/api/v1/media/{media_file_id}/quickview/segments`），新增 2 项回归单测（**94/94 通过**）。
- 发版与现网部署：发布 `v1.2.1`（commit `563157d`，Release run `48332200032` 全绿，`ghcr.io/inorihimea/timenotch:1.2.1` digest `sha256:057a0437…`）；Unraid 备份模板 `.bak-1.2.0` 后升级重建，6s 进入 `Up (healthy)`。
- `V-003` 正式结案：三大连接器测试连接全绿（Jellyfin 12.4.0 / Silo v2 / Tofa v1），三端共有剧集全季 13/13 集零未匹配；对 S01E02 执行单集投射（`projectedOperations=3, failedOperations=0`）并只读对账回读：Jellyfin（`intro` + `outro`）、Silo（`intro` + `ED→recap` 纯跳过且自动清理旧 `credits`）、Tofa（`intro` + `outro`）全部返回 **`Synced`（最大偏移 `0.000s`）**，`V-003` 从 `VERIFY.md` 结案迁入本账本。

## [已完成／现网与中央库全链路已验证] T-031 — v1.2.2/v1.2.3 Intel VAAPI 双显卡硬编修复、中央库免 PAT 首推与 V-001/V-004 正式结案（2026-12-09）

- `V-004` 正式结案：通过现网 `POST /api/v1/registry/preview` 导出首批 **10 部脱敏番剧（227 条时间轴）**，经 `validate-registry.mjs` 校验 0 错误 0 警告后免容器 PAT 推送至 `InoriHimea/timenotch-registry`（`6219b87`）；GitHub Actions（run `48337291954`）绿色通过，实测 `https://inorihimea.github.io/timenotch-registry/v1/catalog.json`（`count: 10`）、跨平台索引 `v1/lookup/tmdb/203737.json` 与季包 `v1/series/tmdb/203737/s01.json` 秒级回填全部命中。同步在 `POST /api/v1/registry/preview?all=true` 支持全量脱敏导出。
- `V-001` 正式结案：Unraid 容器模板开启 `--device=/dev/dri` 后实测定位到两项通用 Linux/双显卡硬编问题并连续发布 `v1.2.2`（`d449750`，run `48337901088`：`amd64` 镜像预装 `intel-media-va-driver` / `mesa-va-drivers` + `ResolveVaapiDevicePath` 自动识别非 NVIDIA 的 `i915`/`xe`/`amdgpu` 渲染节点）与 `v1.2.3`（`ea8243c`，run `48342620620`：将 VAAPI 滤镜链改为开源驱动兼容的 `scale='min(1280,iw)':-2,format=nv12,hwupload` 消除 `scale_vaapi` VPP 依赖）。Unraid 现网升级至 `ghcr.io/inorihimea/timenotch:1.2.3`（digest `sha256:9dfd1e45…`）后 6s 转 `Up (healthy)`，实测 `/playback-info` 自动选中 `h264_vaapi`，强制硬件转码流（`?transcode=true&start=100`）6 秒稳定输出 12 MB fMP4 且**零回退警告、零报错**。
- `VERIFY.md` 清零：`V-001` ~ `V-006` 全部结案。

## [已完成／本地单测与发版流水线已验证] T-032 — v1.2.4 Chromaprint 压台词 OP 共识修复与短片尾 Preview 静音拆分识别（2026-12-14）

- 根因排查：针对现网真实番剧《冰劍的魔術師將要統一世界》S02（6/9 对手集 OP 前段压台词导致 `SelectConsensusMatch` 中心点拆簇 + 中位数单向截断，干净集 S02E10 丢失前 39s OP）与《和沒有信徒的女神大人一起攻略異世界》/《偵探已經，死了。 S02》（90s ED + 1.5–2.35s 静音谷 + 5s 固定音效下集预告卡被 Chromaprint 桥接吞入 94.6s Credits，且 `PreviewMinSpanSec=5.0s` 与 `eofSnapWindowSec` 拦截 3–5s 短预告）完成逐帧/逐点指纹实证定位。
- 算法与护栏修复：升级 `ChromaprintSeasonAnalyzer` 至 `v1.3.0`（重叠连通聚类 + 严格多数紧密带宽/双集背书外包络边界解析；`ShouldSnapCreditsToEof` 校验指纹尾部截止距离；新增 `TrySplitSwallowedTailPreview` + 全季一致性背书 `ConfirmSeasonTailPreviews` 输出 `analyzer.chromaprint_tail_preview`）；统一 `Preview` 最小时长护栏与字幕/派生下限至 `3.0s`，并在 `ProvenanceArbiter` 明确其优先级位于章节与字幕预告之下。
- 验证与发版：新增 6 组真实场景回归单测，`.NET 10` 全套 **101/101 通过**；版本号升至 `1.2.4` 并打 tag `v1.2.4` 推送发版（Unraid 现网待用户明确许可后升级重分析验收）。

## [已完成／全套单测与发版流水线已验证] T-033 — v1.2.5 追番缺口自动回填、Chromaprint 指纹缓存、Jellyfin 防串台与上游核心修复移植（2026-12-26）

- 追番回填与阵列降载：在 SQLite / PostgreSQL 双存储插件新增幂等建表的 `AudioFingerprints` / `tn_audio_fingerprints` 二进制指纹缓存（按文件大小、修改时间与窗口自动失效），在 `AnalysisBatchContext` 引入 `TargetFileIds` 跳过已完备旧集的冗余 FFmpeg 切点精修（零唤醒 Unraid 休眠旧盘），并在新集入库解锁同季缺口集（如 `E01→E02` 或换曲 `E13→E14`）时自动提权回填仲裁与多端投射。
- 连接器与上游 `intro-skipper` 同步：重构 `JellyfinSegmentConnector` 为「剧集 ProviderId/标题定界 → `ParentId` 分集匹配 + 全列表路径优先与 `SeriesName` 防串台」两阶段解析；修复 `SignalStatLineRegex` 漏写 `YAVG` 缺陷，并完整移植上游 `#1175/#1176`（滤镜 token 日志隔离与黑场区间裁剪防标签伪造）、`#1210`（HEVC Dolby Vision RPU `-bsf:v filter_units=remove_types=62` 容错重试）、`#1208`（挂载离线/仲裁完成前禁止提前抹除旧片段）及 PR `#1199`（字幕前情提要按章节与 `+2s` 黑场转场定位终点替代 `+45s` 硬编码），同步补齐 Linux 分析扫描 VAAPI 渲染节点识别。
- 验证与发版：新增 `Batch1UpstreamSyncAndBackfillTests`（覆盖旧库平滑升级、追番回填与零重复提取、离线保护、日志防伪与 DV 重试、PR `#1199` 双场景与 Jellyfin 防串台），`.NET 10` 全套 **107/107 通过**，前端 Vitest **6/6** 与中央库校验 **4/4** 全绿；发布 `v1.2.5`。

## [已完成／全套单测与发版流水线已验证] T-034 — v1.2.6 Chromaprint 搭档 OP/ED 互认过滤、多集季孤立短离群拦截与失效缓存防自匹配（2026-12-27）

- 根因定位：现网排查无 OP 单集（如《重生者的魔法一定要特别》S02E12 等）误产出 `0.00–23.03s` 假片头，确认为全季共通 4s 片源版权头叠加与单集搭档开场 BGM 的偶发连续命中；原逻辑未校验搭档命中区间是否落在搭档自身 OP/ED 内，且多集季对孤立单对短匹配无离群拦截。
- 算法与防自匹配修复：升级 `ChromaprintSeasonAnalyzer` 至 `v1.5.0`，将 Intro 与 Credits 均升级为「两阶段搭档区间互认过滤（`FilterNonReciprocalPartnerMatches`）+ 多集季孤立短离群拦截（`IsIsolatedShortSeasonOutlier`）」，保留 2 集新番首播、半季换 OP/ED 及全季短 OP 零回归；同步增加缺失文件路径禁读 `AudioFingerprints` 缓存、同集多版本跳过（`IsSameLogicalEpisode`）与全窗口重复音轨跳过（`IsFullWindowDuplicateAudio`）。
- 验证与发版：新增 `ChromaprintFalsePositiveGuardTests` 覆盖 7 类正反场景，`.NET 10` 全套 **112/112 通过**，前端 typecheck/test/build 全绿；发布 `v1.2.6`。

## [已完成／全套单测与发版流水线已验证] T-035 — v1.2.7 跨源不匹配人工仲裁提示与双 ED 多策略跳过方案（2026-12-27）

- 跨源冲突与多可信源仲裁：在 `ProvenanceArbiter` 引入跨层级可信源分歧阈值（`CrossTierConflictThresholdSec = 12s`，过滤旧 `.edl` 漂移噪声），并在 `TimeNotchEngine` 对疑似截断的本地片头/片尾自动补充社区源交叉核验；新增 `ArbitrationAdvisoryBuilder` 向 `GET /api/v1/files/{id}` 输出 `arbitrationAdvisories`（含多可信源首尾偏差与诊断摘要）。
- 双 ED 识别与三档跳过方案：支持自动识别「宽组合源 + 窄常规 ED」及「两段相邻片尾」双 ED 结构并做窄窗口黑场+静音转场精确定界；在全局系统设置（`/settings`）新增 `DoubleCreditsSkipStrategy`（`PromptManual` / `SkipBoth` / `SkipFirstOnly` / `SkipSecondOnly`），并在精修台（`ArbitrationAndDoubleEdPanel`）提供多可信源一键预览/采纳锁定、双 ED 三档方案切换及播放头自定义分界点。
- 验证与发版：新增 `DoubleCreditsAndArbitrationTests`，`.NET 10` 全套 **118/118 通过**，前端 typecheck/Vitest **6/6**/静态导出与中央库校验 **4/4** 全绿；发布 `v1.2.7`。

## [已完成／全套单测与发版流水线已验证] T-036 — v1.2.8 OP-as-ED 跨窗口音频兜底、强黑底职员表长后日谈放宽与仲裁文案修正（2026-12-28）

- OP-as-ED 跨窗口兜底：升级 `ChromaprintSeasonAnalyzer` 至 `v1.6.0`，当单集（典型如首集 OP 后置或最终话把 OP 当 ED 播）未命中常规片尾曲时，直接零解码复用内存中已缓存的同季 `introFingerprints` 做 `creditsWindow ↔ sibling.introWindow` 跨窗口匹配，并受搭档真实 OP 区间互认、`≥ 45s` 时长与多集背书护栏约束，来源注记 `op-as-ed`。
- 视觉长后日谈与格式修正：升级 `KeyframeCreditsAnalyzer` 至 `v1.1.0`，修复后日谈偶发暗帧覆盖前序完整黑底滚动表的缺陷，并对强高密度长黑底滚动表（`≥ 55s`）放宽片尾后日谈容差至 `135s`（短片段保持 `45s`）；修正 `ArbitrationAdvisoryBuilder` 摘要中 `{ds:0.1}` 格式串笔误。
- 验证与发版：新增 OP-as-ED（最终话/2 集首播/短 BGM 负例）及强黑底长后日谈单测，`.NET 10` 全套 **120/120 通过**，前端与中央库校验全绿；发布 `v1.2.8`。

## [已完成／全套单测与发版流水线已验证] T-037 — v1.2.9 最终话加长曲多偏移续接、字幕组集号解析修复与扩展片尾跨源核验（2026-12-30）

- 字幕组集号解析与元数据自愈：重构 `FilenameParser`（支持 `[ANi] ... - 12 [1080P]` / `- 28v2 (1080p)` / `[04]` / `EP12` / `第12话` 且跳过 `[2026]` 等年份并避开码率/小数误判），同时在单集与增量扫描中支持挂载路径回退、`EpisodeProviderIds` 合并及缺失集号补全触发重分析，自动恢复社区源查询与 Jellyfin 匹配。
- 加长曲多偏移续接与仲裁护栏：升级 `ChromaprintSeasonAnalyzer` 至 `v1.7.0`，在片尾与 `OP-as-ED` 路径启用 `allowExtendedStitch`，复用既有偏移集合双向续接插入完整版第二段/间奏后的高置信尾段（注记 `extended-stitch`）；`TimeNotchEngine` 对 `extended-stitch` 或 `> 102s` 本地片尾主动拉取社区源交叉核验，且 `ArbitrationAdvisoryBuilder` 避免将音频提前渐入标题卡与视觉片尾起点的分歧误判为双段式 ED。
- 验证与发版：新增 17 条单测覆盖字幕组命名、加长曲多偏移续接、增量集号自愈与仲裁防误判，`.NET 10` 全套 **137/137 通过**，前端 typecheck/Vitest/静态导出与中央库校验全绿；发布 `v1.2.9`。

## [已完成／全套单测与发版流水线已验证] T-038 — v1.2.10 对白压前奏 ED 尾部《次回》预告拆分调宽与单集重扫跨集佐证（2026-12-31）

- 尾部预告拆分与单集佐证：升级 `ChromaprintSeasonAnalyzer` 至 `v1.7.1`，将 `TailPreviewMinCombinedCreditsSeconds` 从 `92.5s` 下调至 `82.0s`（保留 `>= 75.0s` 拆前 ED 时长、静音谷 `>= 0.8s`、尾音 `>= 1.8s` 与跨集一致时长佐证护栏），修复正片对白压过 ED 前奏 3–10s 导致合并时长卡边未能拆分尾部《次回》卡片、进而使 `-5s` 结束偏移落入预告卡片而非 ED 结尾的问题；同时在单集/增量重扫遇到旧版未拆分顶尾同季集时，最多轻量探测 3 集近邻末尾 22s 静音谷完成佐证且不改动非目标集。
- 验证与发版：补齐对白压前奏（`92.48s`/`85.66s`）、短于 `75s` 拒绝与单集重扫跨集佐证回归测试，`.NET 10` 全套 **138/138 通过**，前端 typecheck/Vitest/静态导出与中央库校验全绿；发布 `v1.2.10`。
