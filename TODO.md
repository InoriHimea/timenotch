# TODO

> 约定（2026-12-02 对齐全局规范）：本文件只放未完成事项与当前状态；已完成事项与当月证据移入 `TODO-m.md`；在途/提议特性见 `feature.md`，已交付特性见 `feature-m.md`；已交付但尚未取得真实验证的事项放 `VERIFY.md`。
> 读取规则：任务开始先 `grep -n '^## '` 取节清单，只整读目标节，跨节改动才整读；不设手工目录（节标题即目录，`grep '^## '` 是唯一索引）；单条不超过 3 个分句。
> 维护边界：不向公开仓库提交敏感凭据或内网隐私拓扑；任何 NAS / Unraid 停服、部署或改库须另取当次明确许可。

## [待处理] T-006 — Unraid 实机导入模板部署与发布标签决策（2026-12-03）

- 状态：待本人决定与部署许可；Linux Docker 多阶段构建、SQLite/Chromaprint/PostgreSQL 16 容器实测及 GitHub Actions 正式发布工作流（`.github/workflows/ci.yml`、`release.yml`）均已就绪并完成 `main` 首次提交推送。
- 范围：确认 CI 通过后决定是否推送 `v1.0.0` 标签由 GitHub Actions 发布多架构 GHCR 镜像与 GitHub Release，并在获批后于 Unraid 导入 `deploy/unraid/my-timenotch.xml` 完成实机部署及剩余 `VERIFY.md` 项实证。
