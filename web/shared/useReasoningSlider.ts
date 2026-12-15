import { useCallback, useMemo } from "react";
import {
  REASONING_OPTIONS,
  REASONING_SLIDER_LEVELS,
  reasoningEffortFromClientY,
  reasoningEffortFromKeyboard,
  reasoningEffortIndex,
  resolveReasoningOption,
  type ReasoningEffort,
  type ReasoningOption,
} from "./reasoning";

export type UseReasoningSliderResult = {
  current: ReasoningOption;
  index: number;
  pct: number;
  options: readonly ReasoningOption[];
  levels: readonly ReasoningOption[];
  pickFromClientY: (clientY: number, track: HTMLElement) => void;
  onTrackKeyDown: (event: { key: string; preventDefault: () => void }) => void;
  select: (effort: ReasoningEffort) => void;
};

/**
 * Headless reasoning slider state shared by athlon-web / athlon-chat composers.
 * Callers own open/close UI and styling.
 */
export function useReasoningSlider(
  effort: string | null | undefined,
  onChange: (effort: ReasoningEffort) => void,
): UseReasoningSliderResult {
  const current = useMemo(() => resolveReasoningOption(effort), [effort]);
  const index = reasoningEffortIndex(current.id);
  const pct = (index / (REASONING_OPTIONS.length - 1)) * 100;

  const pickFromClientY = useCallback(
    (clientY: number, track: HTMLElement) => {
      const next = reasoningEffortFromClientY(clientY, track);
      if (next !== current.id) {
        onChange(next);
      }
    },
    [current.id, onChange],
  );

  const onTrackKeyDown = useCallback(
    (event: { key: string; preventDefault: () => void }) => {
      const next = reasoningEffortFromKeyboard(event.key, index);
      if (!next) return;
      event.preventDefault();
      if (next !== current.id) {
        onChange(next);
      }
    },
    [current.id, index, onChange],
  );

  const select = useCallback(
    (next: ReasoningEffort) => {
      if (next !== current.id) {
        onChange(next);
      }
    },
    [current.id, onChange],
  );

  return {
    current,
    index,
    pct,
    options: REASONING_OPTIONS,
    levels: REASONING_SLIDER_LEVELS,
    pickFromClientY,
    onTrackKeyDown,
    select,
  };
}
