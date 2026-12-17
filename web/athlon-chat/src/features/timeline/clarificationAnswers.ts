export interface ClarificationAnswerItem {
  prompt: string;
  answers: string[];
  unanswered: boolean;
}

export interface ClarificationAnswers {
  items: ClarificationAnswerItem[];
  notes: string | null;
}

const HEADER = /^Clarification answers:\s*$/i;
const NOTES = /^Additional notes:\s*(.*)$/i;
const NO_OPTION = /^\(no option selected\)$/i;

/**
 * Parses the plain-text payload produced by
 * <c>UserQuestion.FormatUserAnswer</c> into a structured card model.
 * Returns null when the text is not a clarification answer block.
 */
export function parseClarificationAnswers(text: string): ClarificationAnswers | null {
  const raw = text.replace(/^\uFEFF/, "").trim();
  if (!raw) return null;

  const lines = raw.split(/\r?\n/);
  if (!HEADER.test(lines[0] ?? "")) return null;

  const items: ClarificationAnswerItem[] = [];
  let notes: string | null = null;

  for (let i = 1; i < lines.length; i++) {
    const line = lines[i].trim();
    if (!line) continue;
    if (!line.startsWith("- ")) continue;

    const body = line.slice(2).trim();
    const notesMatch = body.match(NOTES);
    if (notesMatch) {
      const value = (notesMatch[1] || "").trim();
      if (value) notes = value;
      continue;
    }

    const sep = body.indexOf(": ");
    if (sep <= 0) continue;
    const prompt = body.slice(0, sep).trim();
    const answerPart = body.slice(sep + 2).trim();
    if (!prompt) continue;

    if (NO_OPTION.test(answerPart)) {
      items.push({ prompt, answers: [], unanswered: true });
      continue;
    }

    const answers = answerPart
      .split(",")
      .map((part) => part.trim())
      .filter(Boolean);
    items.push({ prompt, answers, unanswered: answers.length === 0 });
  }

  if (items.length === 0 && !notes) return null;
  return { items, notes };
}
