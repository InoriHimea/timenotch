# TODO

> 约定（2026-12-02 对齐全局规范）：本文件只放未完成事项与当前状态；已完成事项与当月证据移入 `TODO-m.md`；在途/提议特性见 `feature.md`，已交付特性见 `feature-m.md`；已交付但尚未取得真实验证的事项放 `VERIFY.md`。
> 读取规则：任务开始先 `grep -n '^## '` 取节清单，只整读目标节，跨节改动才整读；不设手工目录（节标题即目录，`grep '^## '` 是唯一索引）；单条不超过 3 个分句。
> 维护边界：不向公开仓库提交敏感凭据或内网隐私拓扑；任何 NAS / Unraid 停服、部署或改库须另取当次明确许可。

`T-001` ~ `T-026`、`T-028`、`T-029` 已结案归档至 `TODO-m.md`（`v1.2.0` 已发布）。当前仅剩涉及现网/外部仓库环境的 `T-027`。

## [待用户环境] T-027 — Unraid 现网升级 v1.2.0、收口 V-003/V-004 与实库 Golden 样本入仓（2026-12-09）

- Unraid 现网升级：将现网容器升级至 `ghcr.io/inorihimea/timenotch:1.2.0`，确认内网访问、待复核收件箱与安全状态提示正常（如有公网反代，同步确认已配置 `TIMENOTCH_ADMIN_PASSWORD`）。
- V-003：在现网对 Jellyfin / Silo / Tofa 各选一集执行下发 + 对账回读并记录证据（若现网已长期使用，补证据即可结案）。
- V-004：注入具 `Contents: Read & Write` 权限的 PAT，推送现网已人工核验剧集作为中央库种子，并将 `deploy/registry-template` 的 `validate-registry.mjs` + `validate-pr.yml` 同步至 `InoriHimea/timenotch-registry`。
- 实库样本（可选）：从现网只读导出脱敏 `GET /api/v1/benchmark/export` 放入 `tests/TimeNotch.Tests/Fixtures/` 自动纳入 CI 回归。
- 边界：均涉及现网或外部仓库操作，须另取当次明确许可。
