import { useState } from "react";
import { describe, expect, it, vi, beforeEach } from "vitest";
import { fireEvent, render, screen, within } from "@testing-library/react";
import { TimelineStore } from "../features/timeline/timelineStore";
import { consolidateTurnActivities } from "../features/timeline/App";
import { MarkdownContent } from "../features/timeline/MarkdownContent";
import { TurnActivityCard } from "../features/timeline/TurnActivityCard";
import { ToolCallCard } from "../features/timeline/ToolCallCard";
import { SubagentCard } from "../features/timeline/SubagentCard";
import { type SubagentEntry } from "../protocol/types";
import { PlanReadyCard } from "../features/timeline/PlanCards";
import { FilesChangedCard } from "../features/timeline/FilesChangedCard";
import {
  type TurnActivityEntry,
  type ToolCallEntry,
  type PlanReadyEntry,
  type FilesChangedEntry,
} from "../protocol/types";

describe("TimelineStore", () => {
  it("clears prior transcript when replay has an empty event list", () => {
    const store = new TimelineStore();
    const posted: Record<string, unknown>[] = [];
    store.handleCommand(
      {
        command: "replay",
        sessionId: "s-clear",
        revision: "rev-full",
        renderGeneration: 1,
        replayComplete: true,
        events: [
          { type: "RESET_TIMELINE" },
          { type: "USER_MESSAGE", messageId: "u1", text: "keep me", seq: 0 },
          {
            type: "STATIC_ASSISTANT_HTML",
            messageId: "a1",
            markdown: "visible context",
            seq: 1,
          },
        ],
      },
      (p) => posted.push(p)
    );
    expect(store.getSnapshot().entries).toHaveLength(2);

    store.handleCommand(
      {
        command: "replay",
        sessionId: "s-clear",
        revision: "rev-empty",
        renderGeneration: 2,
        replayComplete: true,
        events: [],
      },
      (p) => posted.push(p)
    );

    expect(store.getSnapshot().entries).toEqual([]);
    expect(posted.some((p) => p.type === "replayComplete" && p.renderGeneration === 2)).toBe(true);
  });

  it("orders entries strictly by seq and appends streaming command output", () => {
    const store = new TimelineStore();
    const posted: Record<string, unknown>[] = [];
    store.handleCommand(
      {
        command: "replay",
        sessionId: "s1",
        revision: "rev-1",
        renderGeneration: 1,
        replayComplete: true,
        events: [
          { type: "RESET_TIMELINE" },
          { type: "ASSISTANT_STREAM_TEXT", messageId: "a1", text: "## Hello **world**", seq: 20 },
          { type: "USER_MESSAGE", messageId: "u1", text: "go on", seq: 10 },
          {
            type: "TURN_ACTIVITY",
            entryId: "act-1",
            seq: 15,
            commandCount: 1,
            durationMs: 34000,
            items: [
              {
                kind: "command",
                verb: "Ran",
                detail: "查看工作目录结构",
                command: "ls -la",
                toolCallId: "c1",
                status: "running",
              },
            ],
          },
        ],
      },
      (p) => posted.push(p)
    );

    store.handleEvent({ type: "TURN_ACTIVITY_OUTPUT", toolCallId: "c1", delta: "src/\n" });

    const snap = store.getSnapshot();
    expect(snap.entries.map((e) => e.kind)).toEqual(["user", "turnActivity", "assistant"]);
    const act = snap.entries[1] as TurnActivityEntry;
    expect(act.items[0].body).toBe("src/\n");
    expect(posted.some((p) => p.type === "replayComplete" && p.renderGeneration === 1)).toBe(true);
  });

  it("inserts a prepended history page above the rows already on screen", () => {
    const store = new TimelineStore();
    const posted: Record<string, unknown>[] = [];
    const TURN_BAND = 1_000_000;

    // What the page already rendered: one turn projected from band 0.
    store.handleCommand(
      {
        command: "replay",
        sessionId: "s-prepend",
        revision: "rev-live",
        renderGeneration: 1,
        replayComplete: true,
        events: [
          { type: "RESET_TIMELINE" },
          { type: "USER_MESSAGE", messageId: "u2", text: "newest", seq: 0 },
          { type: "STATIC_ASSISTANT_HTML", messageId: "a2", markdown: "newest reply", seq: 2_000 },
        ],
      },
      (p) => posted.push(p)
    );

    // The older page is also projected from band 0 and reports the bands it occupies, so the rows
    // on screen have to be lifted by that much before the page is merged.
    store.handleCommand(
      {
        command: "prepend",
        hasOlderMessages: false,
        turnShift: 2,
        events: [
          { type: "USER_MESSAGE", messageId: "u0", text: "oldest", seq: 0 },
          { type: "STATIC_ASSISTANT_HTML", messageId: "a0", markdown: "oldest reply", seq: 2_000 },
          { type: "USER_MESSAGE", messageId: "u1", text: "older", seq: TURN_BAND },
          {
            type: "STATIC_ASSISTANT_HTML",
            messageId: "a1",
            markdown: "older reply",
            seq: TURN_BAND + 2_000,
          },
        ],
      },
      (p) => posted.push(p)
    );

    const snap = store.getSnapshot();
    expect(snap.entries.map((entry) => entry.key)).toEqual([
      "msg:u0",
      "msg:a0",
      "msg:u1",
      "msg:a1",
      "msg:u2",
      "msg:a2",
    ]);
    // Nothing collided, so the sequence stays strictly rising for the next live turn.
    const seqs = snap.entries.map((entry) => entry.seq);
    expect([...seqs].sort((a, b) => a - b)).toEqual(seqs);
    expect(new Set(seqs).size).toBe(seqs.length);
    expect(snap.hasOlderMessages).toBe(false);
  });

  it("places a live second turn after a policy-banded first-turn replay", () => {
    const store = new TimelineStore();
    store.handleCommand(
      {
        command: "replay",
        sessionId: "s1",
        revision: "r1",
        renderGeneration: 1,
        replayComplete: true,
        events: [
          { type: "RESET_TIMELINE" },
          { type: "USER_MESSAGE", messageId: "u1", text: "first", seq: 0 },
          {
            type: "TURN_ACTIVITY",
            entryId: "activity:u1:0",
            seq: 1_002_000,
            exploredFileCount: 1,
            items: [{ kind: "read", verb: "Read", detail: "a.ts", toolCallId: "t1" }],
          },
          {
            type: "STATIC_ASSISTANT_HTML",
            messageId: "a1",
            markdown: "done turn 1",
            seq: 1_002_001,
          },
          {
            type: "FILES_CHANGED",
            entryId: "files:u1",
            seq: 1_800_000,
            files: [{ path: "a.ts", added: 1, removed: 0 }],
          },
        ],
      },
      () => {}
    );

    // Live second turn without host seq — must still sort after turn 1.
    store.handleEvent({ type: "USER_MESSAGE", messageId: "u2", text: "second" });
    store.handleEvent({
      type: "TURN_ACTIVITY",
      entryId: "activity:u2:0",
      items: [{ kind: "command", verb: "Ran", detail: "echo hi", toolCallId: "c2" }],
    });
    store.handleEvent({
      type: "ASSISTANT_STREAM_TEXT",
      messageId: "a2",
      text: "done turn 2",
    });

    const kinds = store.getSnapshot().entries.map((e) => e.kind);
    expect(kinds).toEqual([
      "user",
      "turnActivity",
      "assistant",
      "filesChanged",
      "user",
      "turnActivity",
      "assistant",
    ]);
    expect(store.getSnapshot().entries.map((e) => (e as { messageId?: string }).messageId || e.key)).toEqual([
      "u1",
      "activity:u1:0",
      "a1",
      "files:u1",
      "u2",
      "activity:u2:0",
      "a2",
    ]);
  });

  it("restores session snapshot on matching revision and misses on mismatch", () => {
    const store = new TimelineStore();
    const posted: Record<string, unknown>[] = [];
    store.handleCommand(
      {
        command: "replay",
        sessionId: "s1",
        revision: "r1",
        renderGeneration: 1,
        replayComplete: true,
        events: [{ type: "USER_MESSAGE", messageId: "u1", text: "hi", seq: 1 }],
      },
      (p) => posted.push(p)
    );

    store.handleCommand(
      { command: "switchSession", sessionId: "s2", revision: "r2", renderGeneration: 2 },
      (p) => posted.push(p)
    );
    expect(posted[posted.length - 1].type).toBe("snapshotMiss");

    store.handleCommand(
      { command: "switchSession", sessionId: "s1", revision: "r1", renderGeneration: 3 },
      (p) => posted.push(p)
    );
    expect(posted[posted.length - 1].type).toBe("snapshotRestored");
    expect(store.getSnapshot().entries).toHaveLength(1);
  });

  it("paints a cached session immediately when switchSession omits revision", () => {
    const store = new TimelineStore();
    const posted: Record<string, unknown>[] = [];
    store.handleCommand(
      {
        command: "replay",
        sessionId: "s1",
        revision: "r1",
        renderGeneration: 1,
        replayComplete: true,
        events: [{ type: "USER_MESSAGE", messageId: "u1", text: "cached", seq: 1 }],
      },
      (p) => posted.push(p)
    );
    store.handleCommand(
      {
        command: "replay",
        sessionId: "s2",
        revision: "r2",
        renderGeneration: 2,
        replayComplete: true,
        events: [{ type: "USER_MESSAGE", messageId: "u2", text: "other", seq: 1 }],
      },
      (p) => posted.push(p)
    );

    store.handleCommand(
      { command: "switchSession", sessionId: "s1", renderGeneration: 3 },
      (p) => posted.push(p)
    );
    expect(posted[posted.length - 1].type).toBe("snapshotRestored");
    expect((store.getSnapshot().entries[0] as { text?: string }).text).toBe("cached");
  });

  it("keeps the previous session on screen until a miss replay completes", () => {
    const store = new TimelineStore();
    const posted: Record<string, unknown>[] = [];
    store.handleCommand(
      {
        command: "replay",
        sessionId: "s1",
        revision: "r1",
        renderGeneration: 1,
        replayComplete: true,
        events: [{ type: "USER_MESSAGE", messageId: "u1", text: "keep me", seq: 1 }],
      },
      (p) => posted.push(p)
    );

    store.handleCommand(
      { command: "switchSession", sessionId: "s2", revision: "r2", renderGeneration: 2 },
      (p) => posted.push(p)
    );
    expect(store.getSnapshot().entries).toHaveLength(1);
    expect((store.getSnapshot().entries[0] as { text?: string }).text).toBe("keep me");

    store.handleCommand(
      {
        command: "replay",
        sessionId: "s2",
        renderGeneration: 2,
        replayComplete: false,
        events: [
          { type: "RESET_TIMELINE" },
          { type: "USER_MESSAGE", messageId: "u2", text: "incoming", seq: 0 },
        ],
      },
      (p) => posted.push(p)
    );
    expect((store.getSnapshot().entries[0] as { text?: string }).text).toBe("keep me");

    store.handleCommand(
      {
        command: "append",
        renderGeneration: 2,
        replayComplete: true,
        revision: "r2",
        events: [
          {
            type: "STATIC_ASSISTANT_HTML",
            messageId: "a2",
            markdown: "done",
            seq: 2_000,
          },
        ],
      },
      (p) => posted.push(p)
    );
    expect(store.getSnapshot().sessionId).toBe("s2");
    expect(store.getSnapshot().entries.map((e) => e.kind)).toEqual(["user", "assistant"]);
  });

  it("does not restore a prepend-shifted snapshot against the original page revision", () => {
    const store = new TimelineStore();
    const posted: Record<string, unknown>[] = [];
    const TURN_BAND = 1_000_000;

    store.handleCommand(
      {
        command: "replay",
        sessionId: "s-prepend",
        revision: "rev-page",
        renderGeneration: 1,
        replayComplete: true,
        events: [
          { type: "RESET_TIMELINE" },
          { type: "USER_MESSAGE", messageId: "u2", text: "newest", seq: 0 },
          { type: "STATIC_ASSISTANT_HTML", messageId: "a2", markdown: "newest reply", seq: 2_000 },
        ],
      },
      (p) => posted.push(p)
    );

    store.handleCommand(
      {
        command: "prepend",
        hasOlderMessages: false,
        turnShift: 2,
        events: [
          { type: "USER_MESSAGE", messageId: "u0", text: "oldest", seq: 0 },
          { type: "STATIC_ASSISTANT_HTML", messageId: "a0", markdown: "oldest reply", seq: 2_000 },
          { type: "USER_MESSAGE", messageId: "u1", text: "older", seq: TURN_BAND },
          {
            type: "STATIC_ASSISTANT_HTML",
            messageId: "a1",
            markdown: "older reply",
            seq: TURN_BAND + 2_000,
          },
        ],
      },
      (p) => posted.push(p)
    );

    store.handleCommand(
      { command: "switchSession", sessionId: "s-other", revision: "rev-other", renderGeneration: 2 },
      (p) => posted.push(p)
    );
    store.handleCommand(
      { command: "switchSession", sessionId: "s-prepend", revision: "rev-page", renderGeneration: 3 },
      (p) => posted.push(p)
    );
    expect(posted[posted.length - 1].type).toBe("snapshotMiss");
  });

  it("keeps a live follow-up user bubble after the restored timeline", () => {
    const store = new TimelineStore();
    store.handleCommand(
      {
        command: "replay",
        sessionId: "s1",
        revision: "r1",
        renderGeneration: 1,
        replayComplete: true,
        events: [
          { type: "RESET_TIMELINE" },
          { type: "USER_MESSAGE", messageId: "u1", text: "first", seq: 0 },
          {
            type: "STATIC_ASSISTANT_HTML",
            messageId: "a1",
            markdown: "done",
            seq: 1_002_000,
          },
        ],
      },
      () => {}
    );

    // Host seq numbered on a shorter window than the rows on screen.
    store.handleCommand(
      {
        command: "event",
        events: [{ type: "USER_MESSAGE", messageId: "u2", text: "continue", seq: 0 }],
      },
      () => {}
    );

    expect(store.getSnapshot().entries.map((entry) => entry.key)).toEqual([
      "msg:u1",
      "msg:a1",
      "msg:u2",
    ]);
    const seqs = store.getSnapshot().entries.map((entry) => entry.seq);
    expect(seqs[2]).toBeGreaterThan(seqs[1]);
  });
});

describe("MarkdownContent", () => {
  beforeEach(() => {
    window.chrome = {
      webview: {
        postMessage: vi.fn(),
        addEventListener: vi.fn(),
      },
    };
  });

  it("renders streaming markdown headings, bold, tables, code blocks and intercepts links", () => {
    const md = [
      "## 标题",
      "",
      "这是 **Lingshu Agent**，参考 [文档](https://example.com)。",
      "",
      "| Col1 | Col2 |",
      "| --- | --- |",
      "| A | B |",
      "",
      "```ts",
      "const x = 1;",
      "```",
    ].join("\n");

    render(<MarkdownContent content={md} streaming={true} />);

    expect(screen.getByRole("heading", { level: 2, name: "标题" })).toBeInTheDocument();
    expect(screen.getByText("Lingshu Agent").tagName).toBe("STRONG");
    expect(screen.getByRole("table")).toBeInTheDocument();
    expect(screen.getByText("ts")).toBeInTheDocument();

    const link = screen.getByRole("link", { name: "文档" });
    fireEvent.click(link);
    expect(window.chrome?.webview?.postMessage).toHaveBeenCalledWith({
      type: "openUrl",
      url: "https://example.com",
    });
  });

  it("preserves athlon:// deep links and posts openUrl without using that href", () => {
    const md = "[放大 Trace](athlon://team-trace?taskId=tm_abc)";
    render(<MarkdownContent content={md} />);

    const link = screen.getByRole("link", { name: "放大 Trace" });
    expect(link.getAttribute("href")).toBe("#");
    expect(link.getAttribute("data-athlon-href")).toBe(
      "athlon://team-trace?taskId=tm_abc"
    );

    fireEvent.click(link);
    expect(window.chrome?.webview?.postMessage).toHaveBeenCalledWith({
      type: "openUrl",
      url: "athlon://team-trace?taskId=tm_abc",
    });
  });
});

describe("TurnActivityCard", () => {
  it("streams file write body line-by-line in a Wrote panel", () => {
    const entry: TurnActivityEntry = {
      kind: "turnActivity",
      key: "activity:write",
      seq: 11,
      editedFileCount: 1,
      exploredFileCount: 0,
      searchCount: 0,
      commandCount: 0,
      thoughtCount: 0,
      totalAdded: 0,
      totalRemoved: 0,
      durationMs: 0,
      upsert: true,
      items: [
        {
          kind: "edited",
          verb: "Writing",
          detail: "src/render.sh",
          path: "src/render.sh",
          body: "#!/bin/bash\nset -euo pipefail\n",
          status: "running",
          toolCallId: "fw1",
        },
      ],
    };

    render(<TurnActivityCard entry={entry} />);

    // Running writes stay folded by default (Ui.AutoExpandRunningTools defaults off);
    // open the fold and the item to reach the streamed body.
    fireEvent.click(screen.getByRole("button", { name: /Expand all/i }));

    expect(screen.getByText("Wrote")).toBeInTheDocument();
    expect(screen.getByText("src/render.sh")).toBeInTheDocument();
    expect(screen.getByText("+2")).toBeInTheDocument();
    expect(screen.getByText("#!/bin/bash")).toBeInTheDocument();
    expect(screen.getByText("set -euo pipefail")).toBeInTheDocument();
  });

  it("renders minimal tool count, external worked-for divider, expand-all and split command card", () => {
    const entry: TurnActivityEntry = {
      kind: "turnActivity",
      key: "activity:1",
      seq: 10,
      editedFileCount: 0,
      exploredFileCount: 1,
      searchCount: 0,
      commandCount: 1,
      thoughtCount: 0,
      totalAdded: 0,
      totalRemoved: 0,
      durationMs: 34000,
      upsert: false,
      items: [
        {
          kind: "command",
          verb: "Ran",
          detail: "查看工作目录结构",
          command: "ls -la /repo",
          body: "755 src/\n755 tests/",
          status: "succeeded",
          statusLabel: "Succeeded",
          toolCallId: "c1",
        },
        {
          kind: "read",
          verb: "Read",
          detail: "README.md",
          status: "failed",
          statusLabel: "Failed",
          toolCallId: "c2",
        },
      ],
    };

    render(<TurnActivityCard entry={entry} />);

    // Collapsed by default, but worked-for divider is always visible
    expect(screen.getByText("2 tools used")).toBeInTheDocument();
    expect(screen.getByText("Worked for 34s")).toBeInTheDocument();
    expect(screen.queryByText("ls -la /repo")).not.toBeInTheDocument();

    // Expand all opens both fold and command card
    fireEvent.click(screen.getByRole("button", { name: /Expand all/i }));
    expect(screen.getByText("Collapse all")).toBeInTheDocument();
    expect(screen.getByText("ls -la /repo")).toBeInTheDocument();
    expect(screen.getByText(/755 src\//)).toBeInTheDocument();

    // Succeeded item omits status badge; failed item keeps status badge
    expect(screen.queryByText("Succeeded")).not.toBeInTheDocument();
    expect(screen.getByText("Failed")).toBeInTheDocument();
  });

  it("keeps Collapse all after live stream output patches", () => {
    const base: TurnActivityEntry = {
      kind: "turnActivity",
      key: "activity:live",
      seq: 12,
      editedFileCount: 0,
      exploredFileCount: 0,
      searchCount: 0,
      commandCount: 1,
      thoughtCount: 0,
      totalAdded: 0,
      totalRemoved: 0,
      durationMs: 1000,
      upsert: true,
      items: [
        {
          kind: "command",
          verb: "Ran",
          detail: "tail -f log",
          command: "tail -f log",
          body: "line 1\n",
          status: "running",
          toolCallId: "c-live",
        },
      ],
    };

    const { rerender } = render(<TurnActivityCard entry={base} />);
    // Running commands stay folded by default; open once to see the live body.
    expect(screen.queryByText("line 1")).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: /Expand all/i }));
    expect(screen.getByText("line 1")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: /Collapse all/i }));
    expect(screen.queryByText("line 1")).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Expand all/i })).toBeInTheDocument();

    rerender(
      <TurnActivityCard
        entry={{
          ...base,
          durationMs: 2500,
          items: [
            {
              ...base.items[0],
              body: "line 1\nline 2\n",
            },
          ],
        }}
      />
    );

    expect(screen.queryByText("line 1")).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Expand all/i })).toBeInTheDocument();
  });

  it("turn Expand all expands every activity fold in the same turn", () => {
    const first: TurnActivityEntry = {
      kind: "turnActivity",
      key: "activity:a",
      seq: 10,
      editedFileCount: 0,
      exploredFileCount: 1,
      searchCount: 0,
      commandCount: 0,
      thoughtCount: 0,
      totalAdded: 0,
      totalRemoved: 0,
      durationMs: 1000,
      upsert: false,
      turnKey: "turn:1",
      showExpandAll: true,
      items: [{ kind: "read", verb: "Read", detail: "a.ts", toolCallId: "t1", body: "alpha" }],
    };
    const second: TurnActivityEntry = {
      ...first,
      key: "activity:b",
      seq: 20,
      showExpandAll: false,
      items: [{ kind: "read", verb: "Read", detail: "b.ts", toolCallId: "t2", body: "beta" }],
    };

    function Harness() {
      const [cmd, setCmd] = useState<{ generation: number; expand: boolean } | undefined>();
      return (
        <>
          <TurnActivityCard
            entry={first}
            turnExpand={cmd}
            onToggleTurnExpand={(expand) =>
              setCmd((prev) => ({ generation: (prev?.generation ?? 0) + 1, expand }))
            }
          />
          <TurnActivityCard entry={second} turnExpand={cmd} />
        </>
      );
    }

    render(<Harness />);
    expect(screen.queryByText("alpha")).not.toBeInTheDocument();
    expect(screen.queryByText("beta")).not.toBeInTheDocument();
    expect(screen.getAllByRole("button", { name: /Expand all/i })).toHaveLength(1);

    fireEvent.click(screen.getByRole("button", { name: /Expand all/i }));
    expect(screen.getByText("alpha")).toBeInTheDocument();
    expect(screen.getByText("beta")).toBeInTheDocument();
  });

  it("keeps interleaved TURN_ACTIVITY folds and puts one Expand all on the user rail", () => {
    const store = new TimelineStore();
    store.handleCommand(
      {
        command: "replay",
        sessionId: "s1",
        revision: "r1",
        events: [
          { type: "RESET_TIMELINE" },
          { type: "USER_MESSAGE", messageId: "u1", text: "first turn", seq: 10 },
          {
            type: "TURN_ACTIVITY",
            entryId: "activity:u1:0",
            seq: 20,
            exploredFileCount: 1,
            durationMs: 12000,
            items: [{ kind: "read", verb: "Read", detail: "a.ts", toolCallId: "t1" }],
          },
          { type: "STATIC_ASSISTANT_HTML", messageId: "a1", markdown: "Step 1", seq: 30 },
          {
            type: "TURN_ACTIVITY",
            entryId: "activity:u1:1",
            seq: 40,
            commandCount: 1,
            durationMs: 18000,
            items: [{ kind: "command", verb: "Ran", detail: "test", command: "npm test", toolCallId: "t2" }],
          },
          { type: "STATIC_ASSISTANT_HTML", messageId: "a2", markdown: "Done", seq: 50 },
          { type: "USER_MESSAGE", messageId: "u2", text: "second turn", seq: 60 },
          {
            type: "TURN_ACTIVITY",
            entryId: "activity:u2:0",
            seq: 70,
            searchCount: 1,
            durationMs: 5000,
            items: [{ kind: "searched", verb: "Searched", detail: "foo", toolCallId: "t3" }],
          },
        ],
      },
      () => {}
    );

    const prepared = consolidateTurnActivities(store.getSnapshot().entries);
    expect(prepared.map((e) => e.kind)).toEqual([
      "user",
      "turnActivity",
      "assistant",
      "turnActivity",
      "assistant",
      "user",
      "turnActivity",
    ]);

    const first = prepared[1] as TurnActivityEntry;
    const second = prepared[3] as TurnActivityEntry;
    const third = prepared[6] as TurnActivityEntry;
    // Expand all is forwarded to the user rail (see consolidateTurnActivities), so the
    // activity folds themselves must not carry a second control.
    const railExpand = (index: number) =>
      Boolean((prepared[index] as { showExpandAll?: boolean }).showExpandAll);
    const railTurnKey = (index: number) =>
      (prepared[index] as { turnKey?: string }).turnKey;
    expect(railExpand(0)).toBe(true);
    expect(railTurnKey(0)).toBe(first.turnKey);
    expect(first.showExpandAll).toBe(false);
    expect(second.showExpandAll).toBe(false);
    expect(first.turnKey).toBe(second.turnKey);
    expect(first.items).toHaveLength(1);
    expect(second.items).toHaveLength(1);
    expect(second.durationMs).toBe(18000);
    expect(railExpand(5)).toBe(true);
    expect(railTurnKey(5)).toBe(third.turnKey);
    expect(third.showExpandAll).toBe(false);
    expect(third.turnKey).not.toBe(first.turnKey);
    expect(third.durationMs).toBe(5000);
  });
});

describe("ToolCallCard & PlanReadyCard", () => {
  beforeEach(() => {
    window.chrome = {
      webview: {
        postMessage: vi.fn(),
        addEventListener: vi.fn(),
      },
    };
  });

  it("posts toolApproval on Approve click", () => {
    const entry: ToolCallEntry = {
      kind: "toolCall",
      key: "tool:t1",
      seq: 1,
      toolCallId: "t1",
      toolName: "execute_command",
      args: "rm -rf tmp",
      output: "",
      resultMarkdown: "",
      images: [],
      status: "running",
      awaitingApproval: true,
      approvalArgs: "rm -rf tmp",
    };
    render(<ToolCallCard entry={entry} themeVersion={0} />);
    fireEvent.click(screen.getByRole("button", { name: "Approve" }));
    expect(window.chrome?.webview?.postMessage).toHaveBeenCalledWith({
      type: "toolApproval",
      toolCallId: "t1",
      approved: true,
    });
  });

  it("renders approval arguments once while awaiting approval", () => {
    const entry: ToolCallEntry = {
      kind: "toolCall",
      key: "tool:t2",
      seq: 1,
      toolCallId: "t2",
      toolName: "execute_command",
      args: "rm -rf tmp",
      output: "",
      resultMarkdown: "",
      images: [],
      status: "running",
      awaitingApproval: true,
      approvalArgs: "rm -rf tmp",
    };
    const { container } = render(<ToolCallCard entry={entry} themeVersion={0} />);
    expect(container.querySelectorAll(".tool-approval-arguments")).toHaveLength(1);
    expect(container.querySelectorAll(".tool-args")).toHaveLength(0);
    expect(container.textContent?.match(/rm -rf tmp/g)).toHaveLength(1);
  });

  it("shows a resolved decision only in the summary badge", () => {
    const entry: ToolCallEntry = {
      kind: "toolCall",
      key: "tool:t3",
      seq: 1,
      toolCallId: "t3",
      toolName: "execute_command",
      args: "rm -rf tmp",
      output: "",
      resultMarkdown: "",
      images: [],
      status: "failed",
      awaitingApproval: false,
      approvalDecision: "denied",
    };
    const { container } = render(<ToolCallCard entry={entry} themeVersion={0} />);
    // A resolved card is collapsed by default, so the body starts empty.
    expect(container.querySelectorAll(".tool-args")).toHaveLength(0);
    fireEvent.click(container.querySelector(".tool-card-summary") as Element);
    expect(screen.getAllByText("Denied")).toHaveLength(1);
    expect(container.querySelectorAll(".tool-args")).toHaveLength(1);
  });

  it("posts planBuild on Build click", () => {
    const entry: PlanReadyEntry = {
      kind: "planReady",
      key: "plan:r1",
      seq: 2,
      runId: "r1",
      title: "Refactor Plan",
      markdown: "- Step 1",
      canAct: true,
      todos: [{ id: "t1", content: "Wire composer" }],
    };
    render(<PlanReadyCard entry={entry} themeVersion={0} />);
    expect(screen.getByText("Wire composer")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Build" }));
    expect(window.chrome?.webview?.postMessage).toHaveBeenCalledWith({
      type: "planBuild",
      runId: "r1",
    });
  });

  it("hides Build/Revise when built", () => {
    const entry: PlanReadyEntry = {
      kind: "planReady",
      key: "plan:r2",
      seq: 3,
      runId: "r2",
      title: "Done Plan",
      markdown: "- Done",
      built: true,
      canAct: false,
    };
    render(<PlanReadyCard entry={entry} themeVersion={0} />);
    expect(screen.getByText("Built")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Build" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Revise" })).toBeNull();
  });

  it("posts reviewFiles with entryId for Review and file rows", () => {
    const entry: FilesChangedEntry = {
      kind: "filesChanged",
      key: "files:turn-1",
      seq: 3,
      files: [
        { path: "src/a.ts", added: 2, removed: 1 },
        { path: "src/b.ts", added: 1, removed: 0 },
      ],
    };
    render(<FilesChangedCard entry={entry} />);

    fireEvent.click(screen.getByRole("button", { name: "Review" }));
    expect(window.chrome?.webview?.postMessage).toHaveBeenCalledWith({
      type: "reviewFiles",
      entryId: "files:turn-1",
      path: "",
    });

    fireEvent.click(screen.getByTitle("src/a.ts"));
    expect(window.chrome?.webview?.postMessage).toHaveBeenCalledWith({
      type: "reviewFiles",
      entryId: "files:turn-1",
      path: "src/a.ts",
    });
  });

  it("collapses and expands the files-changed list from the header", () => {
    const entry: FilesChangedEntry = {
      kind: "filesChanged",
      key: "files:turn-2",
      seq: 4,
      files: [{ path: "src/a.ts", added: 2, removed: 1 }],
    };
    render(<FilesChangedCard entry={entry} />);

    expect(screen.getByTitle("src/a.ts")).toBeInTheDocument();
    const collapse = screen.getByRole("button", { name: "Collapse files" });
    expect(collapse).toHaveAttribute("aria-expanded", "true");

    fireEvent.click(collapse);
    expect(screen.queryByTitle("src/a.ts")).toBeNull();
    const expand = screen.getByRole("button", { name: "Expand files" });
    expect(expand).toHaveAttribute("aria-expanded", "false");
    // Review stays reachable while the list is folded away.
    expect(screen.getByRole("button", { name: "Review" })).toBeInTheDocument();

    fireEvent.click(expand);
    expect(screen.getByTitle("src/a.ts")).toBeInTheDocument();
  });
});

describe("SubagentCard", () => {
  beforeEach(() => {
    window.chrome = {
      webview: {
        postMessage: vi.fn(),
        addEventListener: vi.fn(),
      },
    };
  });

  it("upserts one card and shows the running explorer layout", () => {
    const store = new TimelineStore();
    store.handleEvent({
      type: "SUBAGENT_CARD",
      toolCallId: "s1",
      title: "Find record frame drag bug",
      role: "Explorer",
      activityVerb: "searching",
      activityDetail: "recording frame UI",
      exploredFileCount: 2,
      phase: "running",
    });
    store.handleEvent({
      type: "SUBAGENT_CARD",
      toolCallId: "s1",
      phase: "succeeded",
      exploredFileCount: 2,
    });
    const cards = store.getSnapshot().entries.filter((entry) => entry.kind === "subagent");
    expect(cards).toHaveLength(1);
    expect(cards[0]).toMatchObject({ phase: "succeeded", title: "Find record frame drag bug" });

    const display = consolidateTurnActivities(store.getSnapshot().entries);
    expect(display.some((entry) => entry.kind === "subagent")).toBe(false);
    const activity = display.find((entry) => entry.kind === "turnActivity") as TurnActivityEntry;
    expect(activity.items[0]).toMatchObject({
      kind: "subagent",
      phase: "succeeded",
      subagentTitle: "Find record frame drag bug",
      subagentRole: "Explorer",
    });
    const { container } = render(<TurnActivityCard entry={activity} />);
    fireEvent.click(container.querySelector(".turn-activity-summary") as HTMLButtonElement);
    expect(container.querySelector(".turn-activity-body .subagent-card")).toBeTruthy();
    expect(container.querySelector(".subagent-row")).toBeNull();

    const running: SubagentEntry = {
      kind: "subagent",
      key: "subagent:s1",
      seq: 1,
      toolCallId: "s1",
      title: "Find record frame drag bug",
      role: "Explorer",
      activityVerb: "searching",
      activityDetail: "recording frame UI",
      exploredFileCount: 2,
      phase: "running",
    };
    const { container: runningCard } = render(<SubagentCard entry={running} />);
    const runningView = within(runningCard);
    expect(runningView.getByText("Find record frame drag bug")).toBeTruthy();
    expect(runningView.getByText("Explorer")).toBeTruthy();
    expect(runningView.getByText("Searching recording frame UI")).toBeTruthy();
    expect(runningView.getByText("Exploring 2 files")).toBeTruthy();
    expect(runningView.getByText("Waiting for subagent")).toBeTruthy();
    fireEvent.click(runningView.getByRole("button", { name: "Stop" }));
    expect(window.chrome?.webview?.postMessage).toHaveBeenCalledWith({
      type: "stopSubagent",
      toolCallId: "s1",
    });
  });

  it("keeps the card inside an existing tool fold", () => {
    const store = new TimelineStore();
    store.handleEvent({
      type: "TURN_ACTIVITY",
      entryId: "activity:u1:0",
      seq: 10,
      upsert: true,
      items: [
        { kind: "read", verb: "Read", detail: "a.ts", toolCallId: "t1", status: "succeeded" },
        {
          kind: "subagent",
          verb: "Explorer",
          detail: "Find record frame drag bug",
          toolCallId: "s1",
          status: "running",
        },
      ],
    });
    store.handleEvent({
      type: "SUBAGENT_CARD",
      seq: 11,
      toolCallId: "s1",
      title: "Find record frame drag bug",
      role: "Explorer",
      activityVerb: "searching",
      activityDetail: "recording frame UI",
      exploredFileCount: 2,
      phase: "running",
    });

    const display = consolidateTurnActivities(store.getSnapshot().entries);
    expect(display).toHaveLength(1);
    expect(display[0].kind).toBe("turnActivity");
    const activity = display[0] as TurnActivityEntry;
    expect(activity.items.map((item) => item.kind)).toEqual(["read", "subagent"]);
    expect(activity.items[1]).toMatchObject({
      activityVerb: "searching",
      exploredFileCount: 2,
      phase: "running",
    });

    const { container } = render(<TurnActivityCard entry={activity} />);
    const body = container.querySelector(".turn-activity-body");
    expect(body?.querySelector(".subagent-card")).toBeTruthy();
    expect(container.querySelector(".message-row.subagent-row")).toBeNull();
  });
});

describe("formatWorkedFor i18n", () => {
  it("fills Chat_Seconds / Chat_WorkedFor {0} templates from the host", async () => {
    const { formatWorkedFor } = await import("../utils/i18n");
    const prev = window.__chatI18n;
    window.__chatI18n = {
      seconds: "{0}秒",
      workedFor: "工作了 {0}",
    };
    expect(formatWorkedFor(34000)).toBe("工作了 34秒");
    window.__chatI18n = {
      seconds: "{0}s",
      workedFor: "Worked for {0}",
    };
    expect(formatWorkedFor(34000)).toBe("Worked for 34s");
    window.__chatI18n = prev;
  });
});
