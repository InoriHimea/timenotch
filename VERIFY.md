# VERIFY（待验证事项）

> 约定（2026-12-02）：本文件只放已交付但尚未在真实运行环境取得实证的事项，与 `TODO.md` 同属任务账本。节标题格式 `[状态] 标题（日期）`，节标题即目录，`grep '^## '` 是唯一索引。
> 每条写清验证对象、只读/非破坏验证方法、通过标准与当前状态。验证通过后将结果迁入当月 `TODO-m.md` 并从本文件删除；验证失败则记入 `TODO.md`。

## [部分验证] V-001 — Unraid NVIDIA NVDEC 硬件解码透传实测（2026-12-09 更新）

- 对象：`deploy/unraid/my-timenotch.xml`、`deploy/docker-compose.unraid.yml` 的可选 NVIDIA NVDEC 透传（F-005 / F-018）。
- 当前状态：Unraid Docker Manager 模板导入、`ghcr.io/inorihimea/timenotch:1.1.0`～`1.2.0` 多轮升级、`Up (healthy)`、SQLite 热备份、重启持久化与 `.master.key`/`.session.key` `0600` 权限均已实机通过；仅余在 Unraid 宿主机启用 `--runtime=nvidia` 后的 NVDEC 硬件解码实测。
- 方法：为容器开启 `--runtime=nvidia` 与 NVIDIA 环境变量后重启，只读核查 `/api/v1/files/{id}/playback-info` 与抽帧/黑场检测日志。
- 通过标准：容器 `Up (healthy)`，开启 NVDEC 时抽帧/转码与黑场检测零回退报错。

## [待验证] V-003 — 真实 Jellyfin / Silo / Tofa 连接器下发、拉取种子与 Silo ED→recap 播放实测（2026-12-09 更新）

- 对象：`TimeNotch.Connectors.BuiltIn`、`DeliveryPolicyPipeline` 与 `PullSeedsFromConnectorAsync`（F-003 / F-007 / F-016）。
- 待验证：配置真实测试实例的有效 API Key/Token 后点击「测试连接」、「拉取种子」、下发单集时间轴并执行「对账」，验证 Jellyfin `/MediaSegmentsApi`、Silo `/api/v2/markers/files`（特别是 `ED → recap` 避开下一集遮罩）与 Tofa `/quickview/segments` 均准确读写。
- 当前状态：2026-12-09 现网实测 3 个连接器已注册且网络可达，但当前均返回 `HTTP 401 Unauthorized`（尚待填入有效 API Key/Token）。
- 方法：填入有效凭据后挑选单集测试剧集通过精修台保存，只读查询目标播放器 API 与对账状态。
- 通过标准：测试连接成功、投射流水与对账状态均为 `Synced`，客户端按独立偏移与护栏正常显示跳过。

## [待验证] V-004 — 真实 GitHub 仓库原子推送与非空数据包 Pages 回填（2026-12-09 更新）

- 对象：`TimeNotch.Registry.GitHub`、`RegistryConfigResolver` 与公开中央库 `InoriHimea/timenotch-registry`（F-004 / F-008 / F-025）。
- 待验证：通过环境变量 `TIMENOTCH_REGISTRY_TOKEN` 注入细粒度 PAT 后执行一次异步推送，验证 Git Trees 单次原子提交写入非空剧集数据包、`validate-registry.mjs` 校验通过、GitHub Actions 自动重编 `_site/v1/` 及清空本地库后从 Pages 秒级回填。
- 当前状态：公开中央库 `InoriHimea/timenotch-registry` 已部署 GitHub Pages 并于 2026-12-09 上线 `validate-registry.mjs`、`validate-pr.yml` 与 `trust_tier` 索引（实测构建通过且 `catalog.json` HTTP 200）；尚待容器注入写权限 PAT 并对人工核验剧集执行首次非空推送。
- 方法：注入 `TIMENOTCH_REGISTRY_TOKEN` 触发 `POST /api/v1/jobs/registry-push`，核对提交历史、`validate-registry.mjs` 通过与 `catalog.json` 零本地路径/密钥。
- 通过标准：单次 commit 成功、Pages 静态索引包含对应剧集与 `trust_tier`、跨 ID 回填命中准确。
