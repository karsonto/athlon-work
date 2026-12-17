import { describe, it, expect, vi } from "vitest";
import { act, render, screen } from "@testing-library/react";
import { ActivitySparkIcon } from "../features/timeline/icons/ActivitySparkIcon";
import { ThinkingOrbIcon } from "../features/timeline/icons/ThinkingOrbIcon";
import { ThinkingIndicator } from "../features/timeline/ThinkingIndicator";
import { TurnActivityCard } from "../features/timeline/TurnActivityCard";
import type { TurnActivityEntry } from "../protocol/types";

vi.mock("../protocol/bridge", () => ({
  postToHost: vi.fn(),
}));

describe("activity animations", () => {
  it("renders five spark dots for running sessions", () => {
    const { container } = render(<ActivitySparkIcon />);
    expect(container.querySelectorAll(".activity-spark-dot")).toHaveLength(5);
  });

  it("renders eight orb particles for thinking", () => {
    const { container } = render(<ThinkingOrbIcon />);
    expect(container.querySelectorAll(".thinking-orb-dot")).toHaveLength(8);
  });

  it("shows ThinkingIndicator copy", () => {
    render(<ThinkingIndicator />);
    expect(screen.getByTestId("thinking-indicator").textContent).toMatch(/Thinking/);
  });

  it("uses thinking orb when turn has no tools yet", () => {
    const entry: TurnActivityEntry = {
      kind: "turnActivity",
      key: "a1",
      seq: 1,
      items: [],
      editedFileCount: 0,
      exploredFileCount: 0,
      searchCount: 0,
      commandCount: 0,
      thoughtCount: 0,
      totalAdded: 0,
      totalRemoved: 0,
      durationMs: 0,
      upsert: true,
    };
    const { container } = render(<TurnActivityCard entry={entry} />);
    expect(container.querySelector(".thinking-orb")).toBeTruthy();
    expect(container.querySelector(".turn-activity.is-thinking")).toBeTruthy();
  });

  it("uses wrench summary when tools are present", () => {
    const entry: TurnActivityEntry = {
      kind: "turnActivity",
      key: "a2",
      seq: 2,
      items: [
        {
          kind: "command",
          verb: "Ran",
          detail: "ls",
          status: "succeeded",
        },
      ],
      editedFileCount: 0,
      exploredFileCount: 0,
      searchCount: 0,
      commandCount: 1,
      thoughtCount: 0,
      totalAdded: 0,
      totalRemoved: 0,
      durationMs: 1200,
      upsert: true,
    };
    const { container } = render(<TurnActivityCard entry={entry} />);
    expect(container.querySelector(".thinking-orb")).toBeNull();
    expect(container.querySelector(".turn-activity-wrench")).toBeTruthy();
  });

  it("ticks Worked for while the activity fold is still live", () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date("2026-05-01T12:00:00Z"));
    const entry: TurnActivityEntry = {
      kind: "turnActivity",
      key: "a3",
      seq: 3,
      items: [
        {
          kind: "command",
          verb: "Ran",
          detail: "sleep",
          status: "running",
        },
      ],
      editedFileCount: 0,
      exploredFileCount: 0,
      searchCount: 0,
      commandCount: 1,
      thoughtCount: 0,
      totalAdded: 0,
      totalRemoved: 0,
      durationMs: 1000,
      upsert: true,
    };
    render(<TurnActivityCard entry={entry} />);
    expect(screen.getByText("Worked for 1s")).toBeInTheDocument();
    act(() => {
      vi.advanceTimersByTime(3000);
    });
    expect(screen.getByText("Worked for 4s")).toBeInTheDocument();
    vi.useRealTimers();
  });
});
