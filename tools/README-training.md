# Athlon 离线训练数据

采集 → 校验 → 导出 → 外部 TRL 训练。**不在 App 内做在线 RL。**

## 1. 采集

设置 → **训练数据采集** 打开。旁路写入：

| 文件 | 用途 |
|------|------|
| `~/.athlon-agent/training-data/sft-traces-*.jsonl` | SFT（纠错 / 成功 turn / 全会话） |
| `dpo-preference-*.jsonl` | DPO（参数修复 / tool-selection） |
| `reward-trajectories-*.jsonl` | GRPO / 过滤用 reward |
| `dpo-preference-*.jsonl`（含 `athlon-web-pairwise`） | Athlon Web 双回答选优 |
| `feedback-*.jsonl` | 遗留反馈行（桌面赞踩已移除） |
| `~/.athlon-agent/sessions/<id>/attempts.jsonl` | attempt 级事件 |

## 2. 校验

```bash
python tools/validate-training-data.py --dir ~/.athlon-agent/training-data
```

## 3. 导出

```bash
python tools/export-training-dataset.py \
  --dir ~/.athlon-agent/training-data \
  --out ~/.athlon-agent/training-data/exports/run1
```

产出 `sft/`、`dpo/`、`reward/`、`feedback/`、`holdout/` 与 `manifest.json`。可选 `--eval-results tools/agent-eval/results.json`。

## 4. TRL 示例（仓库外 GPU）

```bash
# SFT
python -c "
from datasets import load_dataset
from trl import SFTTrainer, SFTConfig
ds = load_dataset('json', data_files='.../exports/run1/sft/train.jsonl', split='train')
# trainer = SFTTrainer(model=..., args=SFTConfig(...), train_dataset=ds)
print(len(ds))
"

# DPO
python -c "
from datasets import load_dataset
from trl import DPOTrainer, DPOConfig
ds = load_dataset('json', data_files='.../exports/run1/dpo/train.jsonl', split='train')
print(ds[0].keys())  # prompt / chosen / rejected
"
```

详情见 [docs/development/training-data-flywheel.md](../docs/development/training-data-flywheel.md)。
