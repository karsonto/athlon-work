import { useEffect, useState } from "react";
import { ChevronDown, ChevronRight, Brain } from "lucide-react";
import type { AgentTraceStep } from "../types";

interface ThoughtPanelProps {
  steps: AgentTraceStep[];
}

/** Collapsible Thought body — separate from the answer bubble and tool trace. */
export function ThoughtPanel({ steps }: ThoughtPanelProps) {
  const [open, setOpen] = useState(true);
  const text = steps
    .map((s) => (s.summary || "").trim())
    .filter(Boolean)
    .join("\n\n");
  const streaming = steps.some((s) => s.type === "reasoning") && text.length > 0;

  useEffect(() => {
    if (streaming) setOpen(true);
  }, [streaming, text.length]);

  if (!text) return null;

  return (
    <div className="mb-3 overflow-hidden rounded-2xl border border-orange-200/80 bg-orange-50/50 dark:border-orange-500/25 dark:bg-orange-950/20">
      <button
        type="button"
        className="flex w-full items-center gap-2 px-3 py-2.5 text-left text-xs font-medium text-orange-900 transition hover:bg-orange-100/50 dark:text-orange-100 dark:hover:bg-orange-900/25"
        onClick={() => setOpen((v) => !v)}
      >
        {open ? <ChevronDown size={14} /> : <ChevronRight size={14} />}
        <Brain size={14} className="shrink-0 text-orange-600 dark:text-orange-300" />
        <span className="min-w-0 flex-1 truncate">Thought</span>
      </button>
      {open ? (
        <div className="max-h-56 overflow-y-auto border-t border-orange-200/70 px-3 py-2.5 text-[12px] leading-5 whitespace-pre-wrap text-orange-950/90 dark:border-orange-500/20 dark:text-orange-50/90">
          {text}
        </div>
      ) : null}
    </div>
  );
}

export function splitAgentTrace(steps: AgentTraceStep[] | undefined): {
  thoughts: AgentTraceStep[];
  tools: AgentTraceStep[];
} {
  if (!steps || steps.length === 0) return { thoughts: [], tools: [] };
  const thoughts: AgentTraceStep[] = [];
  const tools: AgentTraceStep[] = [];
  for (const step of steps) {
    if (step.type === "reasoning") thoughts.push(step);
    else tools.push(step);
  }
  return { thoughts, tools };
}
