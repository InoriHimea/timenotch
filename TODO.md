# TODO

> 约定（2026-12-02 对齐全局规范）：本文件只放未完成事项与当前状态；已完成事项与当月证据移入 `TODO-m.md`；在途/提议特性见 `feature.md`，已交付特性见 `feature-m.md`；已交付但尚未取得真实验证的事项放 `VERIFY.md`。
> 读取规则：任务开始先 `grep -n '^## '` 取节清单，只整读目标节，跨节改动才整读；不设手工目录（节标题即目录，`grep '^## '` 是唯一索引）；单条不超过 3 个分句。
> 维护边界：不向公开仓库提交敏感凭据或内网隐私拓扑；任何 NAS / Unraid 停服、部署或改库须另取当次明确许可。

`T-001` ~ `T-026`、`T-027A`、`T-028`、`T-029` 已结案归档至 `TODO-m.md`（Unraid 现网已运行 `v1.2.0`，`V-002` 已结案）。当前仅余需用户提供凭据或显式开启的可选现网收口项。

## [待用户凭据/决策] T-027B — 收口 V-003 连接器凭据、V-004 中央库首推与可选 NVDEC（2026-12-09）

- V-003：在现网 `/connections/` 为 Jellyfin / Silo / Tofa 填入有效 API Key/Token（当前均返回 `HTTP 401 Unauthorized`），随后挑选单集触发下发 + 对账核验 `Synced`。
- V-004：先在现网 `/library/?view=review` 人工核验几部代表剧集（当前 `verifiedSegments: 0`），并在容器环境变量注入仅具 `InoriHimea/timenotch-registry` 写权限的 Fine-Grained PAT 后触发首次脱敏推送与 Pages 回填校验。
- 可选安全/硬件项：如需公网反代访问请在 Unraid 模板配置 `TIMENOTCH_ADMIN_PASSWORD`；如需收口 `V-001` NVDEC 项可为容器开启 `--runtime=nvidia` 透传宿主机 GPU。
