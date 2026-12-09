# 待实现特性（Feature）

> 约定（2026-12-02）：本文件只放本项目尚待实现或提议的特性范围、技术方案与边界，不承诺排期；已交付特性整节移入 `feature-m.md`；具体执行与发版任务在 `TODO.md` 跟踪，已部署待真实验证事项在 `VERIFY.md` 跟踪。
> 读取规则：不建手工目录，`grep '^## '` 是唯一索引；单条叙述不超过 3 个分句。

`F-001` ~ `F-024` 已全部交付并归档于 `feature-m.md`；`V-001` ~ `V-006` 全部现网实证已收口。以下为面向 `v1.3+` 社区开源增长的中长期提议特性；WebDAV/S3、Plex、Telegram/ntfy 等新扩展轴冻结至有真实社区需求再立项。

## [提议] F-025B — 社区免 Token 贡献工作流与上游回馈（2026-12-09）

### 需求与边界

- 基础已交付：`InoriHimea/timenotch-registry` 已完成 `validate-registry.mjs`、`validate-pr.yml`、`trust_tier` 与首批 10 部真实番剧种子上线，`POST /api/v1/registry/preview?all=true` 支持免 PAT 全量脱敏导出。
- 待扩展体验：在 `/registry/` 增加「下载脱敏贡献包（`.zip`/`.json`）」一键导出，或引入专用 GitHub App（Device Flow OAuth）支持社区用户零手动 PAT 一键发 PR；评估与 AniSkip / TheIntroDB 的双向数据回馈。

## [提议] F-026 — 分发与生态：Unraid CA 上架与 Jellyfin 拉取式 Provider（2026-12-09）

### 需求与边界

- 上架物料已全部就绪：`deploy/unraid/timenotch-ca.xml`、`docs/assets/icon.png`（512×512 PNG）、4 张脱敏 README 界面截图与 `docs/LAUNCH_AND_CA.md`（含 Unraid 论坛支持帖、Reddit 与中文社区首发文案）均已落地；下一步按 `docs/LAUNCH_AND_CA.md` 发支持帖并提交 Unraid CA 仓库。
- 评估轻量 Jellyfin `MediaSegmentProvider` 插件，由 Jellyfin 主动向 TimeNotch 拉取片段，替代单向推送。
- Plex 不立项（无官方标记写入接口，立项前需重新核实）。
