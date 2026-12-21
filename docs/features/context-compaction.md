# Context Compression

Athlon uses a **single CONTEXT CHECKPOINT** path (Codex-style), not a multi-tier prune ladder.

Before each model call, `CompactionTurnMiddleware` → `PreCompletionPipeline` decides whether to checkpoint. When it does, `ConversationCompactor` replaces session history with:

1. A summary placeholder (`SummaryResumePrefix` + CONTEXT CHECKPOINT body)
2. Optional `[session-handoff]` note (file side-channel)
3. When **no** handoff note is on disk: recent **real user** messages within `RetainRecentUserMaxTokens` (default 20 000; Overflow/Force uses `OverflowRetainRecentUserMaxTokens`, default 8 000), plus a pairing-safe active-turn tail within `RetainActiveTurnTailMaxTokens` (default 16 000; Overflow/Force uses `OverflowRetainActiveTurnTailMaxTokens`, default 6 000)
4. When a handoff note **is** present: **`SummarizeAll`** — no verbatim user/tail retain. The note already holds the task skeleton (`append_note` before `compact`), so an oversized active turn is fully replaced by summary + note.

Without a handoff note, the summary input is every message before the tail (retained users included), so assistant answers and tool results between retained users are summarized rather than dropped.

Both retain budgets are also capped to a share of the history budget (25% for users, 20% for the tail), so small windows or large tool catalogs still leave room under the trigger. Before calling the summary model, a proactive checkpoint projects the compacted utilization; if it would stay at or above the target even with the Overflow budgets, or would only re-summarize earlier checkpoints, it is skipped (`compaction_ineffective` / `nothing_new_to_summarize`). Forced, manual and provider-overflow checkpoints always run.

System / runtime context are **not** stored in session messages. Each round still gets canonical context via `PrepareForTurn` + `BuildRuntimeContext` + `ModelMessagesForApiBuilder`.

## When checkpoint runs

There is exactly **one** trigger family: measured utilization against a threshold. There is no separate static (message-count / fixed-token) path.

| Trigger | Behavior |
|---------|----------|
| `TotalUtilization >= ThresholdUtilization` | Checkpoint |
| Overflow (`context_length`) / Force / Manual | Checkpoint with tighter user retention |
| `FixedOverhead >= 0.85 * UsablePromptWindow` | Skip empty history compact (`fixed_overhead_dominates`) |

### Threshold: two lower bounds

`ContextBudgetCalculator.Compute` derives the trigger as the **lower** of two bounds:

```
messageBudget     = ContextWindowTokens - ReservedOutput
headroomTokens    = min(dynamicCompaction.headroomTokens, messageBudget - 1)
pressureBudget    = messageBudget - headroomTokens
thresholdTokens   = floor(min(ContextWindowTokens * targetUtilization, pressureBudget))
```

The window fraction is the policy target; the pressure budget is the reality check. A checkpoint that leaves less than `headroomTokens` of room would immediately re-trigger, so the smaller bound wins. `HeadroomTokens` defaults to **8 192** — this aligns the *structure* (two lower bounds), not the 65 536 default seen in other harnesses, which targets much larger windows.

`ContextCompactionSettings.FindRetentionOverflowProblem(contextWindow, reservedOutput)` reports a configuration where the retention budget is at or above the trigger, i.e. every checkpoint would re-trigger immediately. It is a read-only check: settings deserialize from a user file, so the caller decides whether to warn or fail.

Pressure bands Elevated/High remain for UI metering only; they do **not** run truncate/re-evict before compact.

## Convergence rules

Three rules make a checkpoint provably useful. All three come from the replay-aware reference implementation; Athlon adapts their *failure semantics* (see below).

1. **A summary must be smaller than the span it replaces.** If `EstimateCompactedTokens(summary + retainedTail) >= estimate(prefix)`, the checkpoint is **not** committed and is logged as `summary_not_smaller`. Both sides are priced with the same estimator and the same `requestHistoryHygiene` settings.
2. **Every pass re-measures.** The retry loop (`CompactionRetryLimit`, default 1 extra pass) recomputes utilization from the post-compaction messages before deciding to loop again; it never reuses a stale budget.
3. **Truncation is evaluated from the re-measured budget.** `PreCompletionPipeline` decides "did pruning already drop us below the trigger" from the current snapshot rather than reconstructing a before/after crossing.

> **Failure semantics differ from the reference implementation on purpose.** The reference *throws* when a summary is not smaller. Athlon returns `Compacted = false` and records the reason, because compaction runs inside `OnBeforeModelRoundAsync` and throwing would abort the whole turn.

## Summary

- Built-in CONTEXT CHECKPOINT / handoff prompt (settings `summaryPrompt` is ignored).
- Overflow/Force: LLM empty/failure → retry once → `TemplateSummaryBuilder`.
- Non-overflow failure → skip (`summary_failed`), with exponential backoff (`summary_cooldown`) so a broken summary model is not retried every round.
- `CompactionQualityWarnAfterCount` (default 2): warn when a session accumulates many summaries.

## Compaction audit trail

Each committed checkpoint appends one `CompactionSurfaceRecord` to the session side channel
(`{sessionDir}/compaction.jsonl`), recording the summary message id, the **ids of every message
the summary replaced**, the ids retained verbatim, and the token counts before/after.

This is a separate file, not part of `session.json` or `conversation.jsonl`. Sessions written
before the feature have no such file and read back as "no records", so their behaviour is
unchanged; downgrading loses only the audit trail. A malformed trailing line (a crash mid-append)
is skipped rather than making the session unreadable. Recording failure never fails the checkpoint.

Query it with `session_history action=surface_records`. To recover original message bodies, use
`history_search_transcripts` / `history_read_transcript` — compaction still archives the full
pre-compaction history as a transcript file.

> **Event log + surface (ADR 0003, cutover).** `events.jsonl` is the only history write path.
> Compaction appends `surfaceOp: replace`, then optional audit/handoff MessageAppend rows; Messages
> is rewritten from `SurfaceProjector.ProjectModelSurface`. Outbound / budgets use
> `SessionSurfaceAccess.ResolveModelAsync`. The **human track** is append-origin (+ Summary
> checkpoints). Clear/Delete/CommitMessage go through `SessionSurfaceAccess`. `conversation.jsonl`
> is display materialization only. Truncate-args is ephemeral budget-only; outbound shrink is
> `RequestHistoryHygiene`.
>
> **Fork.** Expands Summary placeholders, then seeds the new session's `events.jsonl` from the
> expanded prefix. Missing expander entries leave the Summary and toast.

## Observability (event surface)

- `AgentSession.SurfaceGeneration` bumps when the Messages projection cache is rewritten;
  session-switch navigation drops the cached first display page when generation advances.
- Drift between `SurfaceProjector.ProjectModelSurface(log)` and `session.Messages` is a hard
  failure in `SurfaceProjectorTests` / `SessionSurfaceAccessTests`.
- Expand-compaction toast / unresolved summary ids measure human-track restore health.

## Still orthogonal (kept)

- Per-tool `ToolResultEvictor` on tool return
- `RequestHistoryHygiene` on the outbound API payload
- `SessionHandoffNote` / `session_note_append`

## Configuration

`~/.athlon-agent/config/settings.json` → `contextCompaction`:

- `retainRecentUserMaxTokens`, `overflowRetainRecentUserMaxTokens`
- `retainActiveTurnTailMaxTokens`, `overflowRetainActiveTurnTailMaxTokens`
- `compactionRetryLimit`, `compactionQualityWarnAfterCount`
- `enableTemplateSummaryOnOverflowFailure`, `fixedOverheadDominatesRatio`
- `contextWindowTokens`, `keepMessages`
- `dynamicCompaction.enabled`, `targetUtilization`, `headroomTokens`

Settings UI (React → `settings.patch`) exposes the product knobs:

- `compactionEnabled` / `dynamicCompactionEnabled`
- `compactTargetUtilizationPercent` (percent form of `targetUtilization`, default 80)
- `compactHeadroomTokens` / `compactionRetryLimit` / `contextWindowTokens`
- hygiene / tool-storm toggles and `maxToolScreenshots` (orthogonal to checkpoint)

### Removed

- **middle-cut** (`middleCutOnRetrySkipped`, `middleCutKeepHeadMessages`, `middleCutKeepTailMessages`,
  `middleCutMaxPerRun`, `CompactionStrategy.MiddleCutOnRetrySkipped`, the hidden-summary middle span).
  It was the only deterministic, non-LLM shrink path. With it gone, an overflow whose checkpoint
  cannot shrink the payload now ends the turn with the original provider error; the retry
  convergence loop is the only recovery mechanism.
- **static threshold path** (`triggerMessages`, `triggerTokens`, `compactTriggerRatio`,
  `ConversationCutoffPlanner.ShouldCompact`, `ContextPressureEvaluator.MeetsStaticCompactThreshold`,
  the `PreCompletionPipeline` static branch and its settings UI field). `dynamicCompaction.enabled`
  is no longer a switch between two trigger families — disabling it means no measured budget exists,
  so only an explicit force or manual request compacts.
- `keepTokens` (unused token-based cutoff; `keepMessages` is the live parameter).
- Pressure prune divisors, semantic protected-tail / must_preserve / plan-user reattach multi-path.
