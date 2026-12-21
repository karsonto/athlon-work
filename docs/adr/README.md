# 架构决策记录（ADR）

本目录记录**已落地或已被阻塞**的结构性决策，供下一个会话直接接手。
一条 ADR = 一次决策：背景 / 选择 / 被否方案 / 边界（禁改点）/ 回滚方式。

## 命名与写法

- 文件名：`NNNN-短横线小写标题.md`，四位序号，不复用、不重排。
- 语言：中文（与 `docs/development/`、`docs/refactor/` 一致）；代码符号、路径、命令保持原文。
- 每条 ADR 必含：**状态**（已采纳 / 已阻塞 / 已否决）、**背景**、**选择**、**被否方案**、**边界与禁改点**、**依据**、**回滚方式**。
- ADR 只记录决策与边界，**不复述代码**。落点行号会漂移：一律按符号 `grep` 定位。
- 本轮（round-01）所有改动**未经编译与测试**，ADR 中的「依据」一律是静态论证；
  任何 ADR 都不得被解读为「构建通过 / 测试通过」。

## 索引

| # | 标题 | 状态 | 关联 |
|---|------|------|------|
| [0001](0001-narrow-host-interface-for-code-block-copy-notice.md) | 用窄接口切断「代码块复制提示」对 `MainShellViewModel` 的具体类型依赖 | 已采纳（静态验证，未编译） | R1 / F5；`docs/refactor/round-01-plan.md` §3 |
| [0002](0002-split-f4-into-r2a-and-r2b.md) | 把 F4 拆成 R2a（纯解析，已落地）与 R2b（触盘 IO，本轮阻塞） | 部分采纳：R2a 已采纳；R2b 已阻塞 🔒 | R2a / R2b；`docs/refactor/round-01-plan.md` §4-§6 |
| [0003](0003-event-sourced-session-surface.md) | 会话事件日志 + Surface 投影（人机双轨），对齐 DSH；**cutover 完成** | 已采纳 | compaction stage-6；`docs/features/context-compaction.md` |

## 与其它文档的分工

| 文档 | 负责什么 |
|------|----------|
| `AGENTS.md` | 改哪里、别改什么（导航级硬规则） |
| `docs/architecture.md` | 当前分层与依赖规则、已知债务 |
| `CONTRIBUTING.md` | 提交/测试/文件的**可执行门槛** |
| `docs/refactor/round-01-plan.md` | 本轮逐条配方、验收门槛、执行结果、补跑清单 |
| **本目录** | 决策为什么这样定、被否了什么、怎么回滚 |

新增 ADR 时同步在**本文件索引表**加一行，否则视为未记录。
