import { describe, expect, it } from "vitest";
import {
  detectCompletionMode,
  getActiveExcludeRange,
  hydrateEditor,
  mentionLabel,
  parseMentions,
  serializeEditor,
  skillChipLabel,
  toSegments,
} from "../components/composer/composerMentions";

describe("composerMentions", () => {
  it("parses @file, //skill, and //mcp tokens including trailing space", () => {
    const text = "see @src/App.tsx and //skill:clone then //mcp:github ";
    const spans = parseMentions(text);
    expect(spans.map((s) => s.kind)).toEqual(["file", "skill", "mcp"]);
    expect(spans[0].displayName).toBe("App.tsx");
    expect(spans[0].insertText).toBe("@src/App.tsx ");
    expect(spans[1].insertText).toBe("//skill:clone ");
    expect(spans[2].insertText).toBe("//mcp:github ");
  });

  it("excludes the active @ query while typing", () => {
    const text = "ping @App";
    const exclude = getActiveExcludeRange(text, text.length);
    expect(exclude).toEqual({ start: 5, end: 9 });
    expect(parseMentions(text, exclude!.start, exclude!.end)).toEqual([]);
  });

  it("detects slash vs at completion mode", () => {
    expect(detectCompletionMode("/clo", 4)).toBe("slash");
    expect(detectCompletionMode("use @fi", 7)).toBe("at");
    expect(detectCompletionMode("plain", 5)).toBeNull();
  });

  it("formats skill chips like Alma /skills:name", () => {
    expect(skillChipLabel("clone")).toBe("/skills:clone");
    const span = parseMentions("//skill:clone ")[0];
    expect(mentionLabel(span)).toBe("/skills:clone");
    expect(mentionLabel(span, new Map([["//skill:clone", "Clone Skill"]]))).toBe(
      "/skills:Clone Skill"
    );
  });

  it("hydrates chips and serializes back to token text", () => {
    const root = document.createElement("div");
    const text = "Use //skill:clone on @web/foo.ts please";
    hydrateEditor(root, text, new Map([["//skill:clone", "clone"]]));

    const chips = root.querySelectorAll(".composer-mention-chip");
    expect(chips).toHaveLength(2);
    expect(chips[0].classList.contains("kind-skill")).toBe(true);
    expect(chips[0].textContent).toContain("/skills:clone");
    expect(chips[1].classList.contains("kind-file")).toBe(true);
    expect(chips[1].textContent).toContain("foo.ts");

    expect(serializeEditor(root)).toBe(text);
  });

  it("keeps an editable text node after a trailing chip", () => {
    const root = document.createElement("div");
    hydrateEditor(root, "//skill:clone ", new Map([["//skill:clone", "clone"]]));
    expect(root.lastChild?.nodeType).toBe(Node.TEXT_NODE);
    expect(serializeEditor(root)).toBe("//skill:clone ");
  });

  it("keeps incomplete @query as plain text during hydrate", () => {
    const root = document.createElement("div");
    const text = "open @par";
    hydrateEditor(root, text, undefined, { start: 5, end: 9 });
    expect(root.querySelectorAll(".composer-mention-chip")).toHaveLength(0);
    expect(serializeEditor(root)).toBe(text);
  });

  it("builds text+mention segments in order", () => {
    const segments = toSegments("a //skill:x b");
    expect(segments.map((s) => s.type)).toEqual(["text", "mention", "text"]);
    expect(segments[0]).toMatchObject({ type: "text", text: "a " });
    expect(segments[2]).toMatchObject({ type: "text", text: "b" });
  });
});
