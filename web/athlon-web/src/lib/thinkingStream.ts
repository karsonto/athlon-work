/** Angle-bracket tags as escapes so tooling never treats them as markup. */
const START_TAGS = ["\u003credacted_thinking\u003e", "\u003cthink\u003e"];
const END_TAGS = ["\u003c/redacted_thinking\u003e", "\u003c/think\u003e"];

type Phase = "outside" | "inside" | "after";

/**
 * Routes streamed delta.content think blocks into the reasoning channel.
 * Mirrors Athlon.Agent.Infrastructure.Chat.EmbeddedThinkingStreamSplitter.
 */
export class ThinkingStreamSplitter {
  private hold = "";
  private phase: Phase = "outside";
  private holdAmbiguousOutside: boolean;

  constructor(holdAmbiguousOutside = false) {
    this.holdAmbiguousOutside = holdAmbiguousOutside;
  }

  /** Dedicated reasoning_content already streaming — remaining content is the answer. */
  allowOutsideAsContent() {
    this.holdAmbiguousOutside = false;
  }

  push(chunk: string, onContent: (text: string) => void, onReasoning: (text: string) => void) {
    if (!chunk) return;
    this.hold += chunk;
    this.drain(onContent, onReasoning, false);
  }

  complete(onContent: (text: string) => void, onReasoning: (text: string) => void) {
    this.drain(onContent, onReasoning, true);
  }

  private drain(
    onContent: (text: string) => void,
    onReasoning: (text: string) => void,
    flush: boolean,
  ) {
    while (this.hold.length > 0) {
      const text = this.hold;
      if (this.phase === "outside") {
        const start = indexOfAny(text, START_TAGS);
        const end = indexOfAny(text, END_TAGS);

        if (start.index >= 0 && (end.index < 0 || start.index < end.index)) {
          if (start.index > 0) onContent(text.slice(0, start.index));
          this.hold = text.slice(start.index + start.tag!.length);
          this.phase = "inside";
          continue;
        }

        if (end.index >= 0) {
          const thinking = text.slice(0, end.index);
          if (thinking) onReasoning(thinking);
          this.hold = text.slice(end.index + end.tag!.length);
          this.phase = "after";
          continue;
        }

        if (flush) {
          onContent(text);
          this.hold = "";
          return;
        }

        if (this.holdAmbiguousOutside) {
          return;
        }

        const safe = text.length - longestPartialTagSuffix(text);
        if (safe > 0) {
          onContent(text.slice(0, safe));
          this.hold = text.slice(safe);
        }
        return;
      }

      if (this.phase === "inside") {
        const end = indexOfAny(text, END_TAGS);
        if (end.index >= 0) {
          if (end.index > 0) onReasoning(text.slice(0, end.index));
          this.hold = text.slice(end.index + end.tag!.length);
          this.phase = "after";
          continue;
        }

        if (flush) {
          if (text) onReasoning(text);
          this.hold = "";
          this.phase = "after";
          return;
        }

        const safe = text.length - longestPartialSuffix(text, END_TAGS);
        if (safe > 0) {
          onReasoning(text.slice(0, safe));
          this.hold = text.slice(safe);
        }
        return;
      }

      onContent(text);
      this.hold = "";
      return;
    }
  }
}

function indexOfAny(text: string, tags: string[]): { index: number; tag: string | null } {
  let best = -1;
  let matched: string | null = null;
  for (const tag of tags) {
    const index = text.toLowerCase().indexOf(tag.toLowerCase());
    if (index < 0) continue;
    if (best < 0 || index < best) {
      best = index;
      matched = tag;
    }
  }
  return { index: best, tag: matched };
}

function longestPartialSuffix(text: string, tags: string[]) {
  let max = 0;
  for (const tag of tags) {
    const limit = Math.min(tag.length - 1, text.length);
    for (let len = limit; len >= 1; len--) {
      if (tag.toLowerCase().startsWith(text.slice(-len).toLowerCase())) {
        max = Math.max(max, len);
        break;
      }
    }
  }
  return max;
}

function longestPartialTagSuffix(text: string) {
  return Math.max(longestPartialSuffix(text, START_TAGS), longestPartialSuffix(text, END_TAGS));
}

export function readReasoningDelta(delta: Record<string, unknown> | undefined): string {
  if (!delta) return "";
  for (const key of ["reasoning_content", "reasoning", "reasoning_text", "thinking"]) {
    const value = delta[key];
    if (typeof value === "string" && value.length > 0) {
      return value;
    }
  }
  return "";
}
