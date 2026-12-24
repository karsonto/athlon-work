export const SKILLHUB_GRID_GAP = 12;
export const SKILLHUB_MIN_CARD_WIDTH = 280;
export const SKILLHUB_FALLBACK_CARD_HEIGHT = 156;

export function computeSkillHubPageSize(options: {
  width: number;
  height: number;
  gap?: number;
  minCardWidth?: number;
  cardHeight?: number;
}): number {
  const gap = options.gap ?? SKILLHUB_GRID_GAP;
  const minCardWidth = options.minCardWidth ?? SKILLHUB_MIN_CARD_WIDTH;
  const cardHeight = Math.max(1, options.cardHeight ?? SKILLHUB_FALLBACK_CARD_HEIGHT);
  const width = Math.max(0, options.width);
  const height = Math.max(0, options.height);
  const columns = Math.max(1, Math.floor((width + gap) / (minCardWidth + gap)));
  const rows = Math.max(1, Math.floor((height + gap) / (cardHeight + gap)));
  return columns * rows;
}
