import { describe, expect, it } from "vitest";
import { render, screen } from "@testing-library/react";
import { ClarificationAnswerBubble } from "../features/timeline/ClarificationAnswerBubble";
import { UserMessageRow } from "../features/timeline/UserMessageRow";
import { parseClarificationAnswers } from "../features/timeline/clarificationAnswers";
import type { UserEntry } from "../protocol/types";

describe("parseClarificationAnswers", () => {
  it("parses questions, chips and notes from FormatUserAnswer text", () => {
    const parsed = parseClarificationAnswers(`Clarification answers:
- Which approach?: Refactor, Rewrite
- Target platform?: Web
- Additional notes: Prefer incremental rollout`);

    expect(parsed).toEqual({
      items: [
        { prompt: "Which approach?", answers: ["Refactor", "Rewrite"], unanswered: false },
        { prompt: "Target platform?", answers: ["Web"], unanswered: false },
      ],
      notes: "Prefer incremental rollout",
    });
  });

  it("marks unanswered options and rejects ordinary user text", () => {
    expect(
      parseClarificationAnswers(`Clarification answers:
- Prefer dark mode?: (no option selected)`)
    ).toEqual({
      items: [{ prompt: "Prefer dark mode?", answers: [], unanswered: true }],
      notes: null,
    });
    expect(parseClarificationAnswers("Just a normal message")).toBeNull();
  });
});

describe("ClarificationAnswerBubble", () => {
  it("renders structured chips instead of raw text", () => {
    render(
      <ClarificationAnswerBubble
        data={{
          items: [{ prompt: "Which approach?", answers: ["Refactor"], unanswered: false }],
          notes: "Ship this week",
        }}
      />
    );

    expect(screen.getByRole("group", { name: /Clarification answers/i })).toBeInTheDocument();
    expect(screen.getByText("Which approach?")).toBeInTheDocument();
    expect(screen.getByText("Refactor")).toBeInTheDocument();
    expect(screen.getByText("Ship this week")).toBeInTheDocument();
  });
});

describe("UserMessageRow clarification", () => {
  it("swaps plain clarification text for the answer bubble", () => {
    const entry: UserEntry = {
      kind: "user",
      key: "msg:u1",
      seq: 1,
      messageId: "u1",
      text: `Clarification answers:
- Which approach?: Refactor
- Additional notes: Keep tests`,
      images: [],
    };

    const { container } = render(<UserMessageRow entry={entry} />);
    expect(container.querySelector(".clarification-answer-bubble")).toBeTruthy();
    expect(container.querySelector(".user-text")).toBeNull();
    expect(screen.getByText("Refactor")).toBeInTheDocument();
    expect(screen.getByText("Keep tests")).toBeInTheDocument();
  });
});
