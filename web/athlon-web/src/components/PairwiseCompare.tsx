import { MarkdownContent } from "./MarkdownContent";
import type { ChatMessage } from "../types";

interface PairwiseCompareProps {
  optionA: ChatMessage;
  optionB: ChatMessage;
  isStreaming: boolean;
  temperatureA: number;
  temperatureB: number;
  onChoose: (choice: "A" | "B") => void;
  onCopyNotice: (message: string) => void;
}

function OptionCard({
  label,
  message,
  isStreaming,
  disabled,
  onChoose,
  onCopyNotice,
}: {
  label: string;
  message: ChatMessage;
  isStreaming: boolean;
  disabled: boolean;
  onChoose: () => void;
  onCopyNotice: (message: string) => void;
}) {
  const empty = !message.content.trim() && !message.reasoning?.trim();
  const ready = !disabled && !empty;

  return (
    <div className="flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden rounded-3xl border border-line bg-surface-2/80 shadow-sm dark:bg-surface">
      <div className="shrink-0 px-5 pb-1 pt-4 text-sm font-medium text-fg-muted">{label}</div>
      <div className="min-h-0 flex-1 overflow-y-auto px-5 py-3 text-[15px] leading-7 text-fg">
        {empty && isStreaming ? (
          <div className="flex h-8 items-center gap-1.5 text-xs text-fg-subtle" aria-label="正在生成">
            {[0, 150, 300].map((delay) => (
              <span
                key={delay}
                className="h-1.5 w-1.5 animate-typing rounded-full bg-fg-subtle"
                style={{ animationDelay: `${delay}ms` }}
              />
            ))}
            <span className="ml-1">加载回答可能需要一些时间</span>
          </div>
        ) : (
          <MarkdownContent
            content={message.content || "（空回复）"}
            onCopy={onCopyNotice}
            onPreviewHtml={() => undefined}
          />
        )}
      </div>
      <div className="shrink-0 px-5 pb-5 pt-2">
        <button
          type="button"
          disabled={!ready}
          onClick={onChoose}
          className={[
            "w-full rounded-full px-4 py-2.5 text-sm font-medium transition",
            ready
              ? "bg-sky-600 text-white hover:bg-sky-500 dark:bg-sky-500 dark:hover:bg-sky-400"
              : "cursor-not-allowed bg-surface text-fg-subtle ring-1 ring-inset ring-line",
          ].join(" ")}
        >
          此回答更实用
        </button>
      </div>
    </div>
  );
}

/** Gemini 风格：居中标题 + 双栏选项卡 + 底部「此回答更实用」。 */
export function PairwiseCompare({
  optionA,
  optionB,
  isStreaming,
  temperatureA,
  temperatureB,
  onChoose,
  onCopyNotice,
}: PairwiseCompareProps) {
  return (
    <div className="mx-auto flex min-h-0 w-full max-w-6xl flex-1 animate-fade-in flex-col px-4 pb-2 pt-4 sm:px-6">
      <div className="mx-auto mb-5 max-w-xl shrink-0 text-center">
        <h2 className="text-xl font-semibold tracking-tight text-fg sm:text-2xl">哪一个回答更实用?</h2>
        <p className="mt-2 text-sm leading-relaxed text-fg-muted">
          你的选择会协助 Athlon 提供更实用的回答。加载回答可能需要一些时间。
        </p>
        <p className="mt-1.5 text-[11px] tabular-nums text-fg-subtle">
          A temp={temperatureA.toFixed(2)} · B temp={temperatureB.toFixed(2)}
        </p>
      </div>

      <div className="grid min-h-0 flex-1 gap-4 md:grid-cols-2 md:gap-5">
        <OptionCard
          label="选项 A"
          message={optionA}
          isStreaming={isStreaming}
          disabled={isStreaming}
          onChoose={() => onChoose("A")}
          onCopyNotice={onCopyNotice}
        />
        <OptionCard
          label="选项 B"
          message={optionB}
          isStreaming={isStreaming}
          disabled={isStreaming}
          onChoose={() => onChoose("B")}
          onCopyNotice={onCopyNotice}
        />
      </div>
    </div>
  );
}

/** B 相对 A 的温度偏移，保证同 prompt 下两条回复有差异。 */
export function pairwiseAlternateTemperature(base: number): number {
  const bumped = base < 0.35 ? base + 0.55 : base + 0.35;
  return Math.min(1.2, Math.max(0, Number(bumped.toFixed(2))));
}
