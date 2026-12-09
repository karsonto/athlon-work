# Training Data Flywheel — Developer Guide

> Athlon 从真实 Agent 交互旁路采集 **可直接训练** 的离线数据（SFT / DPO / reward / feedback），
> 再导出给外部 TRL。**不在 WPF / AgentRuntime 内做在线 PPO/GRPO。**

## Overview

开启 `TrainingData.Enabled` 后，turn 结束、会话切换、消息赞踩等路径会异步写入 JSONL。
默认关闭时不创建 collector、不跑提取器，主对话行为不变。

```
  AgentRuntime turns ──► session.json / conversation
       │                      │
       ├── attempts.jsonl     │
       ├── feedback.jsonl     │
       └── RecordTurn/Session ▼
                    CorrectionDetector / TurnTrajectoryExtractor / RewardLabeler
                              ▼
              ~/.athlon-agent/training-data/{sft,dpo,reward,feedback}-*.jsonl
                              ▼
              tools/export-training-dataset.py → exports/<runId>/
                              ▼
                         external TRL / eval
```

## Outputs

```
~/.athlon-agent/training-data/
├── sft-traces-YYYY-MM-DD.jsonl
├── dpo-preference-YYYY-MM-DD.jsonl
├── reward-trajectories-YYYY-MM-DD.jsonl
├── feedback-YYYY-MM-DD.jsonl
└── exports/<runId>/
    ├── sft/train.jsonl
    ├── dpo/train.jsonl
    ├── reward/train.jsonl
    ├── feedback/feedback.jsonl
    ├── holdout/sft.jsonl
    └── manifest.json

~/.athlon-agent/sessions/<sessionId>/attempts.jsonl
```

每条样本 `metadata` 尽量含：`source`、`sessionId`、`outcome`、`model`、`schemaVersion`、`toolsUsed` / `errorClass`（适用时）。

## Detection & extraction

| Source tag | 何时产出 | 文件 |
|------------|----------|------|
| `agent-correction` | 同名工具失败→用户纠正→成功 | SFT |
| `agent-correction-dpo` | 同上，拆成 prompt/chosen/rejected | DPO |
| `tool-selection-dpo` | **不同名**工具失败→纠正→成功 | DPO |
| `overflow-recovery` | 超时/停止 →「继续」→ 完成 | SFT |
| `agent-success-turn` | 无 Error、含 tool_call 的成功 turn（独立采样率） | SFT |
| full session | 会话切换/新建时 `RecordSessionAsync`（去重） | SFT |
| `turn-reward` | Completed / Cancelled / Failed / MaxToolRounds | reward |
| `athlon-web-pairwise` | Athlon Web 双回答选优（同 prompt 的 A/B） | DPO（运行时完整正文） |

`RewardLabeler` 写入可验证字段：`tool_success_rate`、`first_tool_success`、`error_then_recover`、
`user_correction_needed`、`turn_outcome`、`heuristic_score`、`has_tools`；`errorClass` 分桶
`not_found` / `permission` / `parse` / `timeout` / `other`。

## Configuration

`AppSettings.TrainingData`（Settings UI 可开关）：

| 字段 | 默认 | 含义 |
|------|------|------|
| `Enabled` | false | 总开关；关则不创建 store |
| `OutputDirectory` | `~/.athlon-agent/training-data` | 输出根目录 |
| `SampleRate` | 1.0 | 纠错/DPO/会话 SFT 采样 |
| `SuccessTurnSampleRate` | 0.2 | 成功工具 turn 独立采样 |
| `CaptureSuccessfulTurns` | true | 成功 turn SFT + 相关 reward |
| `CaptureFailedTurns` | true | 取消/失败/溢出负向 reward |
| `CaptureSessionSft` | true | 切会话写全会话 SFT |
| `CaptureAttempts` | true | `sessions/*/attempts.jsonl` |
| `RedactSecrets` | true | 脱敏 API key / 家目录路径 |

## Integration points

| 入口 | 位置 |
|------|------|
| Turn 完成/取消/max rounds | `AgentRuntime` → `RecordTurnAsync(session, outcome)` |
| 会话切换 / 新会话 | `MainShellViewModel` → `AgentRuntime.TryRecordSessionTrainingDataAsync` |
| Attempt 落盘 | `AttemptEventRecorder` → `attempts.jsonl` |
| Athlon Web 双回答选优 | `POST /v1/training/dpo` → `dpo-preference-*.jsonl`（需启用训练采集） |

写入全程 try/catch；失败只打日志，不打断对话。

## Tooling

```bash
# 校验（含 reward / feedback schema）
python tools/validate-training-data.py --dir ~/.athlon-agent/training-data

# 导出 TRL 就绪包（去重、脱敏、holdout、feedback→DPO）
python tools/export-training-dataset.py \
  --dir ~/.athlon-agent/training-data \
  --out ~/.athlon-agent/training-data/exports/run1

# 训练入口说明
# tools/README-training.md
```

## Extending

1. 在 `CorrectionDetector` 增加纯检测函数  
2. 在 `TurnTrajectoryExtractor` 切片并打 `metadata.source`  
3. 在 `TrainingSampleStore.RecordTurnAsync` 注册（注意采样与 outcome 分支）  
4. 扩展 `validate-training-data.py` / 导出 manifest 的 source 统计  
5. 更新本文与 Settings 文案，避免宣称未实现的路径  

## Safety

- 默认关闭；建议仅内网/自愿开启  
- `RedactSecrets` 与导出资脱敏是硬要求  
- 成功 turn 用独立采样率，避免正样本淹没纠错对  
- schemaVersion 升级时保持旧字段可读，新字段可选  
