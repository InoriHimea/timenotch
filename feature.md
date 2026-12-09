# 待实现特性（Feature）

> 约定（2026-12-02）：本文件只放本项目尚待实现或提议的特性范围、技术方案与边界，不承诺排期；已交付特性整节移入 `feature-m.md`；具体执行与发版任务在 `TODO.md` 跟踪，已部署待真实验证事项在 `VERIFY.md` 跟踪。
> 读取规则：不建手工目录，`grep '^## '` 是唯一索引；单条叙述不超过 3 个分句。

`F-001` ~ `F-024` 已全部交付并归档于 `feature-m.md`。2026-12-09 起以「社区开源产品」为前提推进，WebDAV/S3、Plex、Telegram/ntfy 等新扩展轴冻结至有真实社区需求再立项。

## [部分交付] F-025 — 中央库贡献与信任模型（2026-12-09）

### 需求与边界

- 已落地本地模板并同步至公开中央库：`deploy/registry-template/` 与 `InoriHimea/timenotch-registry`（`ba41afd` / `ea54778`）均已上线 `validate-registry.mjs`（严格 Schema、隐私防泄露、边界/位置/重叠护栏、`±1500ms` 时长桶冲突检测、信任汇总）、`validate-pr.yml`、`build-static-pages.mjs`（`verified_segment_count` / `trust_tier`）与贡献文档，GitHub Pages 自动构建已验证通过。
- 剩余待完成：`V-004` 注入 PAT 完成现网非空种子推送，以及评估与 AniSkip / TheIntroDB 的双向回馈。

## [提议] F-026 — 分发与生态：Unraid CA 上架与 Jellyfin 拉取式 Provider（2026-12-09）

### 需求与边界

- 前置条件：`F-022` 发版（`v1.2.0`）且 `V-001` / `V-003` 完成；之后提交 Unraid Community Applications 模板。
- 评估轻量 Jellyfin `MediaSegmentProvider` 插件，由 Jellyfin 主动向 TimeNotch 拉取片段，替代单向推送。
- Plex 不立项（无官方标记写入接口，立项前需重新核实）。
