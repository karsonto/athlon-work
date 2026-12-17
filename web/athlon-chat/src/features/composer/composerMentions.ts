export type MentionKind = "file" | "skill" | "mcp";

export interface MentionSpan {
  start: number;
  length: number;
  insertText: string;
  displayName: string;
  relativePath: string;
  kind: MentionKind;
}

export interface ExcludeRange {
  start: number;
  end: number;
}

export type EditorSegment =
  | { type: "text"; text: string }
  | { type: "mention"; span: MentionSpan; label: string };

const SKILL_PREFIX = "//skill:";
const MCP_PREFIX = "//mcp:";
const CHIP_ATTR = "data-mention-insert";
const KIND_ATTR = "data-mention-kind";

export function normalizeInsertKey(insertText: string): string {
  return insertText.endsWith(" ") ? insertText.slice(0, -1) : insertText;
}

export function skillChipLabel(displayName: string): string {
  return `/skills:${displayName}`;
}

export function mentionLabel(
  span: MentionSpan,
  displayOverrides?: Map<string, string>
): string {
  const key = normalizeInsertKey(span.insertText);
  const override = displayOverrides?.get(key);
  if (span.kind === "skill") {
    return skillChipLabel(override ?? span.displayName);
  }
  return override ?? span.displayName;
}

export function parseMentions(
  composerText: string,
  excludeStart = -1,
  excludeEnd = -1
): MentionSpan[] {
  if (!composerText) return [];

  const spans: MentionSpan[] = [];
  let i = 0;
  while (i < composerText.length) {
    const file = tryReadFileMention(composerText, i, excludeStart, excludeEnd);
    if (file) {
      spans.push(file);
      i += file.length;
      continue;
    }

    const skill = tryReadPrefixedMention(
      composerText,
      i,
      SKILL_PREFIX,
      "skill",
      excludeStart,
      excludeEnd
    );
    if (skill) {
      spans.push(skill);
      i += skill.length;
      continue;
    }

    const mcp = tryReadPrefixedMention(
      composerText,
      i,
      MCP_PREFIX,
      "mcp",
      excludeStart,
      excludeEnd
    );
    if (mcp) {
      spans.push(mcp);
      i += mcp.length;
      continue;
    }

    i += 1;
  }

  return spans;
}

export function toSegments(
  composerText: string,
  exclude?: ExcludeRange | null,
  displayOverrides?: Map<string, string>
): EditorSegment[] {
  if (!composerText) return [];

  const mentions = parseMentions(
    composerText,
    exclude?.start ?? -1,
    exclude?.end ?? -1
  );
  const segments: EditorSegment[] = [];
  let i = 0;
  let mentionIndex = 0;

  while (i < composerText.length) {
    if (mentionIndex < mentions.length && mentions[mentionIndex].start === i) {
      const span = mentions[mentionIndex];
      segments.push({
        type: "mention",
        span,
        label: mentionLabel(span, displayOverrides),
      });
      i += span.length;
      mentionIndex += 1;
      continue;
    }

    const nextMention =
      mentionIndex < mentions.length ? mentions[mentionIndex].start : composerText.length;
    segments.push({ type: "text", text: composerText.slice(i, nextMention) });
    i = nextMention;
  }

  return segments;
}

/** Active incomplete @query or //skill://mcp token at caret — keep as plain text. */
export function getActiveExcludeRange(
  text: string,
  caretIndex: number
): ExcludeRange | null {
  const at = tryGetAtQuerySpan(text, caretIndex);
  if (at) return at;

  const slash = tryGetDoubleSlashMentionSpan(text, caretIndex);
  if (slash) return slash;

  return null;
}

export function tryGetAtQuerySpan(
  text: string,
  caretIndex: number
): ExcludeRange | null {
  if (!text) return null;
  const safeCaret = clamp(caretIndex, 0, text.length);
  let index = safeCaret - 1;
  while (index >= 0) {
    const c = text[index];
    if (/\s/.test(c)) break;
    if (c === "@") {
      if (index > 0 && isEmbeddedAtSign(text[index - 1])) {
        index -= 1;
        continue;
      }
      const queryStart = index + 1;
      if (queryStart < safeCaret && containsMentionBreak(text, queryStart, safeCaret)) {
        return null;
      }
      return { start: index, end: safeCaret };
    }
    index -= 1;
  }
  return null;
}

export function tryGetSlashQuerySpan(
  text: string,
  caretIndex: number
): ExcludeRange | null {
  if (!text) return null;
  const safeCaret = clamp(caretIndex, 0, text.length);
  const word = tryGetCurrentWordSpan(text, safeCaret);
  if (!word) return null;
  if (text[word.start] !== "/") return null;
  if (word.start + 1 < text.length && text[word.start + 1] === "/") return null;
  if (containsMentionBreak(text, word.start + 1, safeCaret)) return null;
  return { start: word.start, end: safeCaret };
}

export function detectCompletionMode(
  text: string,
  caretIndex: number
): "at" | "slash" | null {
  if (tryGetAtQuerySpan(text, caretIndex)) return "at";
  if (tryGetSlashQuerySpan(text, caretIndex)) return "slash";
  return null;
}

export function hydrateEditor(
  root: HTMLElement,
  composerText: string,
  displayOverrides?: Map<string, string>,
  exclude?: ExcludeRange | null
): void {
  root.replaceChildren();
  if (!composerText) return;

  const segments = toSegments(composerText, exclude, displayOverrides);
  for (const segment of segments) {
    if (segment.type === "text") {
      appendPlainText(root, segment.text);
      continue;
    }

    root.appendChild(createChipElement(segment.span, segment.label));
  }

  // Trailing contentEditable=false chips leave nowhere for Chromium/WebView2 to type.
  ensureEditableTail(root);
}

export function countMentionChips(root: HTMLElement | null | undefined): number {
  if (!root) return 0;
  return root.querySelectorAll(`[${CHIP_ATTR}]`).length;
}

function ensureEditableTail(root: HTMLElement): void {
  const last = root.lastChild;
  if (
    last &&
    last.nodeType === Node.ELEMENT_NODE &&
    (last as HTMLElement).hasAttribute(CHIP_ATTR)
  ) {
    root.appendChild(document.createTextNode(""));
  }
}

export function serializeEditor(root: HTMLElement): string {
  let out = "";
  const walk = (node: Node) => {
    if (node.nodeType === Node.TEXT_NODE) {
      out += normalizeNewlines(node.textContent ?? "");
      return;
    }
    if (node.nodeType !== Node.ELEMENT_NODE) return;
    const el = node as HTMLElement;
    if (el.hasAttribute(CHIP_ATTR)) {
      out += el.getAttribute(CHIP_ATTR) ?? "";
      return;
    }
    if (el.tagName === "BR") {
      out += "\n";
      return;
    }
    if (el.tagName === "DIV" || el.tagName === "P") {
      // Chromium inserts <div> for new lines inside contenteditable.
      if (out.length > 0 && !out.endsWith("\n") && el.previousSibling) {
        out += "\n";
      }
    }
    for (const child of Array.from(el.childNodes)) {
      walk(child);
    }
  };

  for (const child of Array.from(root.childNodes)) {
    walk(child);
  }

  // Avoid a trailing newline that browsers add as a trailing empty block.
  if (out.endsWith("\n") && root.childNodes.length > 0) {
    const last = root.lastChild;
    if (
      last &&
      last.nodeType === Node.ELEMENT_NODE &&
      ((last as HTMLElement).tagName === "DIV" || (last as HTMLElement).tagName === "P") &&
      !(last as HTMLElement).hasAttribute(CHIP_ATTR) &&
      ((last as HTMLElement).textContent ?? "") === ""
    ) {
      out = out.slice(0, -1);
    }
  }

  return out;
}

export function getSerializedCaretOffset(root: HTMLElement): number {
  const sel = window.getSelection();
  if (!sel || sel.rangeCount === 0) return serializeEditor(root).length;
  const range = sel.getRangeAt(0);
  if (!root.contains(range.startContainer) && range.startContainer !== root) {
    return serializeEditor(root).length;
  }

  const pre = document.createRange();
  pre.selectNodeContents(root);
  pre.setEnd(range.startContainer, range.startOffset);
  return measureSerializedLength(pre.cloneContents());
}

export function setSerializedCaretOffset(root: HTMLElement, offset: number): void {
  const target = Math.max(0, offset);
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_TEXT);
  let remaining = target;
  let lastText: Text | null = null;

  const commit = (range: Range) => {
    const sel = window.getSelection();
    sel?.removeAllRanges();
    sel?.addRange(range);
    // WebView2 often drops the caret blink unless the editable is focused after
    // selection is restored (chip accept, hydrate, popup click).
    if (document.activeElement !== root) {
      root.focus({ preventScroll: true });
    }
  };

  while (walker.nextNode()) {
    const node = walker.currentNode;
    if (node.nodeType === Node.ELEMENT_NODE) {
      const el = node as HTMLElement;
      if (el.hasAttribute(CHIP_ATTR)) {
        const insert = el.getAttribute(CHIP_ATTR) ?? "";
        if (remaining <= 0) {
          placeCaret(root, el, "before");
          return;
        }
        if (remaining < insert.length) {
          placeCaret(root, el, remaining <= insert.length / 2 ? "before" : "after");
          return;
        }
        remaining -= insert.length;
        // Skip chip descendants.
        walker.currentNode = el;
        continue;
      }
      if (el.tagName === "BR") {
        if (remaining <= 0) {
          placeCaret(root, el, "before");
          return;
        }
        remaining -= 1;
      }
      continue;
    }

    if (node.nodeType === Node.TEXT_NODE) {
      const text = normalizeNewlines(node.textContent ?? "");
      lastText = node as Text;
      if (remaining <= text.length) {
        const range = document.createRange();
        range.setStart(node, Math.min(remaining, (node.textContent ?? "").length));
        range.collapse(true);
        commit(range);
        return;
      }
      remaining -= text.length;
    }
  }

  const range = document.createRange();
  if (lastText) {
    range.setStart(lastText, lastText.textContent?.length ?? 0);
  } else {
    range.selectNodeContents(root);
  }
  range.collapse(false);
  commit(range);
}

function createChipElement(span: MentionSpan, label: string): HTMLSpanElement {
  const chip = document.createElement("span");
  chip.className = `composer-mention-chip kind-${span.kind}`;
  chip.contentEditable = "false";
  chip.setAttribute(CHIP_ATTR, span.insertText);
  chip.setAttribute(KIND_ATTR, span.kind);
  chip.setAttribute("title", span.relativePath || span.displayName);
  chip.setAttribute("data-mention-label", label);

  const badge = document.createElement("span");
  badge.className = "composer-mention-chip-badge";
  badge.textContent = span.kind === "skill" ? "Skill" : span.kind === "mcp" ? "MCP" : "File";

  const name = document.createElement("span");
  name.className = "composer-mention-chip-name";
  name.textContent = label;

  chip.append(badge, name);
  return chip;
}

function appendPlainText(root: HTMLElement, text: string): void {
  const parts = text.split("\n");
  parts.forEach((part, index) => {
    if (part) root.appendChild(document.createTextNode(part));
    if (index < parts.length - 1) {
      root.appendChild(document.createElement("br"));
    }
  });
}

function measureSerializedLength(fragment: DocumentFragment): number {
  let out = 0;
  const walk = (node: Node) => {
    if (node.nodeType === Node.TEXT_NODE) {
      out += normalizeNewlines(node.textContent ?? "").length;
      return;
    }
    if (node.nodeType !== Node.ELEMENT_NODE) return;
    const el = node as HTMLElement;
    if (el.hasAttribute(CHIP_ATTR)) {
      out += (el.getAttribute(CHIP_ATTR) ?? "").length;
      return;
    }
    if (el.tagName === "BR") {
      out += 1;
      return;
    }
    for (const child of Array.from(el.childNodes)) walk(child);
  };
  for (const child of Array.from(fragment.childNodes)) walk(child);
  return out;
}

function placeCaret(root: HTMLElement, el: HTMLElement, where: "before" | "after"): void {
  const range = document.createRange();
  if (where === "before") {
    range.setStartBefore(el);
  } else {
    // Prefer an editable text node after the chip when present.
    const next = el.nextSibling;
    if (next && next.nodeType === Node.TEXT_NODE) {
      range.setStart(next, 0);
    } else {
      // Ensure there is an editable tail so the caret is visible after a chip.
      if (!el.nextSibling) {
        el.parentElement?.appendChild(document.createTextNode(""));
      }
      const after = el.nextSibling;
      if (after && after.nodeType === Node.TEXT_NODE) {
        range.setStart(after, 0);
      } else {
        range.setStartAfter(el);
      }
    }
  }
  range.collapse(true);
  const sel = window.getSelection();
  sel?.removeAllRanges();
  sel?.addRange(range);
  if (document.activeElement !== root) {
    root.focus({ preventScroll: true });
  }
}

function tryReadFileMention(
  composerText: string,
  index: number,
  excludeStart: number,
  excludeEnd: number
): MentionSpan | null {
  if (composerText[index] !== "@") return null;
  if (index > 0 && isEmbeddedAtSign(composerText[index - 1])) return null;

  const pathStart = index + 1;
  let pathEnd = pathStart;
  while (pathEnd < composerText.length && !/\s/.test(composerText[pathEnd])) {
    pathEnd += 1;
  }
  if (pathEnd === pathStart) return null;

  const relative = composerText.slice(pathStart, pathEnd).replace(/\\/g, "/");
  const length = includeTrailingSpace(composerText, index, pathEnd);
  if (isExcluded(index, length, excludeStart, excludeEnd)) return null;

  const displayPath = relative.replace(/\/+$/, "");
  const slash = displayPath.lastIndexOf("/");
  const displayName = slash >= 0 ? displayPath.slice(slash + 1) : displayPath;

  return {
    start: index,
    length,
    insertText: composerText.slice(index, index + length),
    displayName: displayName || displayPath,
    relativePath: relative,
    kind: "file",
  };
}

function tryReadPrefixedMention(
  composerText: string,
  index: number,
  prefix: string,
  kind: "skill" | "mcp",
  excludeStart: number,
  excludeEnd: number
): MentionSpan | null {
  if (!isWordStart(composerText, index)) return null;
  if (index + prefix.length >= composerText.length) return null;
  if (!composerText.startsWith(prefix, index)) return null;

  const idStart = index + prefix.length;
  if (idStart >= composerText.length || /\s/.test(composerText[idStart])) return null;

  let idEnd = idStart;
  while (idEnd < composerText.length && !/\s/.test(composerText[idEnd])) {
    idEnd += 1;
  }

  const id = composerText.slice(idStart, idEnd);
  const length = includeTrailingSpace(composerText, index, idEnd);
  if (isExcluded(index, length, excludeStart, excludeEnd)) return null;

  return {
    start: index,
    length,
    insertText: composerText.slice(index, index + length),
    displayName: id,
    relativePath: id,
    kind,
  };
}

function tryGetDoubleSlashMentionSpan(
  text: string,
  caretIndex: number
): ExcludeRange | null {
  if (!text) return null;
  const safeCaret = clamp(caretIndex, 0, text.length);
  const word = tryGetCurrentWordSpan(text, safeCaret);
  if (!word) return null;
  const token = text.slice(word.start, word.end);
  if (!token.startsWith(SKILL_PREFIX) && !token.startsWith(MCP_PREFIX)) return null;
  return { start: word.start, end: word.end };
}

function tryGetCurrentWordSpan(
  text: string,
  caretIndex: number
): { start: number; end: number } | null {
  if (!text || caretIndex <= 0) return null;
  let index = caretIndex - 1;
  while (index >= 0 && !/\s/.test(text[index])) {
    index -= 1;
  }
  const start = index + 1;
  if (start >= caretIndex) return null;
  return { start, end: caretIndex };
}

function includeTrailingSpace(text: string, start: number, tokenEnd: number): number {
  let length = tokenEnd - start;
  if (tokenEnd < text.length && text[tokenEnd] === " ") {
    length += 1;
  }
  return length;
}

function isExcluded(start: number, length: number, excludeStart: number, excludeEnd: number): boolean {
  return (
    excludeStart >= 0 &&
    excludeEnd > excludeStart &&
    start < excludeEnd &&
    start + length > excludeStart
  );
}

function isWordStart(text: string, index: number): boolean {
  return index === 0 || /\s/.test(text[index - 1]);
}

function isEmbeddedAtSign(previous: string): boolean {
  return /[A-Za-z0-9._-]/.test(previous);
}

function containsMentionBreak(text: string, start: number, endExclusive: number): boolean {
  for (let i = start; i < endExclusive; i++) {
    if (text[i] === " " || text[i] === "\t" || text[i] === "\r" || text[i] === "\n") {
      return true;
    }
  }
  return false;
}

function normalizeNewlines(text: string): string {
  return text.replace(/\r\n/g, "\n").replace(/\r/g, "\n");
}

function clamp(n: number, min: number, max: number): number {
  return Math.max(min, Math.min(max, n));
}
