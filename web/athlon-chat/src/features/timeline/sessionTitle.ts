/**
 * Default / placeholder session titles are not real conversation names.
 * New Chat creates AgentSession.Create("New Chat"), which must still show the
 * centered empty hero until the first message arrives.
 */
export function isPlaceholderSessionTitle(title: string | null | undefined): boolean {
  const trimmed = (title ?? "").trim();
  if (!trimmed) return true;
  return /^new\s*chat$/i.test(trimmed);
}

/** Empty timeline + no real session name → centered welcome + composer. */
export function shouldShowEmptyComposerHero(
  hasChatMessages: boolean,
  currentSessionTitle: string | null | undefined
): boolean {
  return !hasChatMessages && isPlaceholderSessionTitle(currentSessionTitle);
}
