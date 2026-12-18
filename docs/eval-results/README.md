# Agent eval results

Offline evaluation output from the AgentEval harness under `tools/agent-eval/`.
These snapshots are kept as the only record of SFT fine-tuning effectiveness — not read at runtime.

| File | What it measures |
|------|------------------|
| `eval-results-base.json` | Baseline model, before any SFT |
| `eval-results-qwen3-sft.json` | Qwen3 after SFT |
| `eval-results-qwen3-sft-gpu.json` | Qwen3 SFT, GPU inference |
| `eval-results-qwen3-sft-optimized-checkpoint50-gpu.json` | Optimized run, checkpoint 50 |
| `eval-results-qwen3-sft-optimized-final-gpu.json` | Optimized run, final checkpoint |

To reproduce, run the eval harness in `tools/agent-eval/` against the corresponding model config.
New runs write machine-local output (see `tools/agent-eval/config.json`, git-ignored).
Only promote a result here when it is meant to be the reference for a shipped model.
