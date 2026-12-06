# VERIFY（待验证事项）

> 约定（2026-12-02）：本文件只放已交付但尚未在真实运行环境取得实证的事项，与 `TODO.md` 同属任务账本。节标题格式 `[状态] 标题（日期）`，节标题即目录，`grep '^## '` 是唯一索引。
> 每条写清验证对象、只读/非破坏验证方法、通过标准与当前状态。验证通过后将结果迁入当月 `TODO-m.md` 并从本文件删除；验证失败则记入 `TODO.md`。

## [待验证] V-001 — Unraid XML 模板实机部署与 NVIDIA NVDEC 硬件解码实测（2026-12-03）

- 对象：`deploy/unraid/my-timenotch.xml`、`deploy/docker-compose.unraid.yml` 与可选 NVIDIA NVDEC 透传（F-005 / T-006）。
- 待验证：在 Unraid Docker Manager 导入 `my-timenotch.xml` 拉取 GHCR 正式镜像启动；若启用 `--runtime=nvidia`，确认容器内 FFmpeg NVDEC 硬件解码生效且与宿主机共享卷权限无冲突。
- 当前状态：通用 Linux x86_64 Docker 多阶段构建、`ffmpeg 6.1.1`/`chromaprint`/`fpcalc 1.5.1`/`mount.cifs`/`mount.nfs`、健康检查转绿、5 条静态路由及重启持久化（SQLite 与 PostgreSQL 16 双模式）均已实测通过；尚余 Unraid 宿主机模板实机导入与 NVDEC 实测。
- 方法：在 Unraid 测试环境导入模板启动容器，只读检查 `docker inspect --format '{{.State.Health.Status}}'`、访问 WebUI 并观察 GPU 解码日志。
- 通过标准：容器 `Up (healthy)`、重启后配置与加密凭据不失效、开启 NVDEC 时抽帧/黑场检测零回退报错。

## [待验证] V-002 — 真实大体积番剧媒体库多模态分析精度实测（2026-12-03）

- 对象：`TimeNotch.Analyzers.BuiltIn`（章节 / Chromaprint / Keyframe / CJK 字幕 / AnimePreviewDeriver）与 `TimeNotch.Metadata.Nfo`（F-002 / F-006）。
- 待验证：对真实多集大体积番剧目录（含 `tvshow.nfo`、`.ass` 中日文字幕、无章节多季番剧的 Chromaprint 音频指纹与片尾）执行异步扫描，验证实际媒体码率/编码下的识别准确率、吞吐耗时与首轮预告派生效果。
- 当前状态：已在 Docker 容器内完成无章节合成双集 MKV 的真实 Chromaprint (`analyzer.chromaprint`) 音频指纹对齐与 CJK `.ass` 预告识别实测；尚待在真实大体积 NAS 番剧库检验长期精度。
- 方法：使用只读挂载指向 1 季测试番剧触发 `POST /api/v1/jobs/scan`，在精修台核对候选取值与 FFmpeg 实时抽帧画面。
- 通过标准：无异常报错，OP/ED/Preview 切点误差在可接受范围且帧预览清晰准确。

## [待验证] V-003 — 真实 Jellyfin / Silo / Tofa 连接器下发、拉取种子与 Silo ED→recap 播放实测（2026-12-03）

- 对象：`TimeNotch.Connectors.BuiltIn`、`DeliveryPolicyPipeline` 与 `PullSeedsFromConnectorAsync`（F-003 / F-007）。
- 待验证：配置真实测试实例的 API Key/Token 后点击「测试连接」、「拉取种子」并下发单集时间轴，验证 Jellyfin `/MediaSegmentsApi`、Silo `/api/v2/markers/files`（特别是 `ED → recap` 避开下一集遮罩）与 Tofa `/quickview/segments` 均准确读写。
- 当前状态：已完成策略转换、payload 序列化单测与本地 EDL/Mock 端到端验收；尚未对接真实运行中的 Jellyfin / Silo / Tofa 实例。
- 方法：挑选单集测试剧集通过精修台保存后，只读查询目标播放器 API 与客户端播放跳过按钮表现。
- 通过标准：投射流水状态为 `Synced`，目标播放器客户端按各自独立偏移与护栏正常显示跳过。

## [待验证] V-004 — 真实 GitHub 仓库原子推送与非空数据包 Pages 回填（2026-12-03）

- 对象：`TimeNotch.Registry.GitHub`、`RegistryConfigResolver` 与公开中央库 `InoriHimea/timenotch-registry`（F-004 / F-008）。
- 待验证：通过环境变量 `TIMENOTCH_REGISTRY_TOKEN` 注入细粒度 PAT 后执行一次异步推送，验证 Git Trees 单次原子提交写入非空剧集数据包、GitHub Actions 自动重编 `_site/v1/` 及清空本地库后从 Pages 秒级回填。
- 当前状态：已完成脱敏打包、时长变体匹配、环境变量覆盖解析单测；已创建开源中央库 `InoriHimea/timenotch-registry` 并成功部署 GitHub Pages（`https://inorihimea.github.io/timenotch-registry/v1/catalog.json`、首页与 Schema 均实测 HTTP 200）；尚待注入真实写权限 PAT 完成一次非空推送与回填实测。
- 方法：在容器注入 `TIMENOTCH_REGISTRY_TOKEN` 触发 `POST /api/v1/jobs/registry-push`，核对仓库提交历史与 `https://inorihimea.github.io/timenotch-registry/v1/catalog.json` 中零本地路径/密钥。
- 通过标准：单次 commit 成功、Pages 静态索引包含对应剧集、跨 ID 回填命中准确。
