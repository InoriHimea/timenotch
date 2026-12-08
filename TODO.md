# TODO

> 约定（2026-12-02 对齐全局规范）：本文件只放未完成事项与当前状态；已完成事项与当月证据移入 `TODO-m.md`；在途/提议特性见 `feature.md`，已交付特性见 `feature-m.md`；已交付但尚未取得真实验证的事项放 `VERIFY.md`。
> 读取规则：任务开始先 `grep -n '^## '` 取节清单，只整读目标节，跨节改动才整读；不设手工目录（节标题即目录，`grep '^## '` 是唯一索引）；单条不超过 3 个分句。
> 维护边界：不向公开仓库提交敏感凭据或内网隐私拓扑；任何 NAS / Unraid 停服、部署或改库须另取当次明确许可。

## [进行中] T-018 — v1.1.1 补丁发版、GHCR 多架构镜像构建与 Unraid 现网升级验证

- 版本号升级至 `1.1.1`（`Directory.Build.props`、`Program.cs`、`AppShell.tsx`、`README.md`、`CHANGELOG.md`、`deploy/unraid/my-timenotch.xml`），全量通过前端/后端测试后推送 `v1.1.1` tag 触发 CI 与 Release 流水线。
- 等待 `ghcr.io/inorihimea/timenotch:1.1.1` 发布完成，经 Unraid Docker Manager 模板升级现网容器并验证 `/settings`、`/api/v1/system/overview` 等核心接口正常。
