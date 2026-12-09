# TODO

> 约定（2026-12-02 对齐全局规范）：本文件只放未完成事项与当前状态；已完成事项与当月证据移入 `TODO-m.md`；在途/提议特性见 `feature.md`，已交付特性见 `feature-m.md`；已交付但尚未取得真实验证的事项放 `VERIFY.md`。
> 读取规则：任务开始先 `grep -n '^## '` 取节清单，只整读目标节，跨节改动才整读；不设手工目录（节标题即目录，`grep '^## '` 是唯一索引）；单条不超过 3 个分句。
> 维护边界：不向公开仓库提交敏感凭据或内网隐私拓扑；任何 NAS / Unraid 停服、部署或改库须另取当次明确许可。

## T-023（进行中）：`v1.1.4` 历史脏 `DurationMs` 自愈回写、上游 Chromaprint 精确步长同步与现网验收

- **算法与自愈修复**：合并上游 `intro-skipper` `1380a65`/`f011738` 将 `ChromaprintSampleDuration` 修正为 `1365.0 / 11025.0`；在 `LocalMultiModalAnalyzers.cs` 与 `TimeNotchEngine.cs` 放宽为探测值与库值偏差 >2s 即回写刷新内存上下文，确保历史脏时长重扫即自愈。
- **发版与验收**：统一升级至 `1.1.4`，通过 CI/Release 后升级 Unraid 并重跑 `梅比烏斯之塵 S01E03` 确认库内 `durationMs` 恢复 `1419968ms` 且 `Intro` + `Credits` 双命中。
