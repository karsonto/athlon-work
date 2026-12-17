# Context Compression

Athlon uses a **single CONTEXT CHECKPOINT** path (Codex-style), not a multi-tier prune ladder.

Before each model call, `CompactionTurnMiddleware` → `PreCompletionPipeline` decides whether to checkpoint. When it does, `ConversationCompactor` replaces session history with:

1. A summary placeholder (`SummaryResumePrefix` + CONTEXT CHECKPOINT body)
2. Optional `[session-handoff]` note (file side-channel)
3. When **no** handoff note is on disk: recent **real user** messages within `RetainRecentUserMaxTokens` (default 20 000; Overflow/Force uses `OverflowRetainRecentUserMaxTokens`, default 8 000), plus a pairing-safe active-turn tail within `RetainActiveTurnTailMaxTokens` (default 16 000; Overflow/Force uses `OverflowRetainActiveTurnTailMaxTokens`, default 6 000)
4. When a handoff note **is** present: **`SummarizeAll`** — no verbatim user/tail retain. The note already holds the task skeleton (`append_note` before `compact`), so an oversized active turn is fully replaced by summary + note.

Without a handoff note, the summary input is every message before the tail (retained users included), so assistant answers and tool results between retained users are summarized rather than dropped.

Both retain budgets are also capped to a share of the history budget (25% for users, 20% for the tail), so small windows or large tool catalogs still leave room under the trigger. Before calling the summary model, a proactive checkpoint projects the compacted utilization; if it would stay at or above `TargetUtilization` even with the Overflow budgets, or would only re-summarize earlier checkpoints, it is skipped (`compaction_ineffective` / `nothing_new_to_summarize`). Forced, manual and provider-overflow checkpoints always run.

System / runtime context are **not** stored in session messages. Each round still gets canonical context via `PrepareForTurn` + `BuildRuntimeContext` + `ModelMessagesForApiBuilder`.

## When checkpoint runs

| Trigger | Behavior |
|---------|----------|
| Dynamic on + `TotalUtilization >= TargetUtilization` (default 80%) | Checkpoint |
| Overflow (`context_length`) / Force / Manual | Checkpoint with tighter user retention |
| `FixedOverhead >= 0.85 * UsablePromptWindow` | Skip empty history compact (`fixed_overhead_dominates`) |

Pressure bands Elevated/High remain for UI metering only; they do **not** run truncate/re-evict before compact.

## Summary

- Built-in CONTEXT CHECKPOINT / handoff prompt (settings `summaryPrompt` is ignored).
- Overflow/Force: LLM empty/failure → retry once → `TemplateSummaryBuilder`.
- Critical: failure → skip (`summary_failed`).
- `CompactionQualityWarnAfterCount` (default 2): warn when a session accumulates many summaries.

## Still orthogonal (kept)

- Per-tool `ToolResultEvictor` on tool return
- `RequestHistoryHygiene` on the outbound API payload
- `SessionHandoffNote` / `session_note_append`

## Configuration

`~/.athlon-agent/config/settings.json` → `contextCompaction`:

- `retainRecentUserMaxTokens`, `overflowRetainRecentUserMaxTokens`
- `retainActiveTurnTailMaxTokens`, `overflowRetainActiveTurnTailMaxTokens`
- `compactionQualityWarnAfterCount`
- `enableTemplateSummaryOnOverflowFailure`, `fixedOverheadDominatesRatio`
- `dynamicCompaction.targetUtilization`, `contextWindowTokens`

Removed (no longer used): middle-cut, pressure prune divisors, semantic protected-tail / must_preserve / plan-user reattach multi-path, PreCompletion truncateArgs.
