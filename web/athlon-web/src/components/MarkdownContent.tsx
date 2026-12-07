import { isValidElement, memo, useEffect, useMemo, useState } from "react";
import type { ReactElement, ReactNode } from "react";
import ReactMarkdown from "react-markdown";
import remarkGfm from "remark-gfm";
import hljs from "highlight.js/lib/core";
import javascript from "highlight.js/lib/languages/javascript";
import typescript from "highlight.js/lib/languages/typescript";
import python from "highlight.js/lib/languages/python";
import java from "highlight.js/lib/languages/java";
import cpp from "highlight.js/lib/languages/cpp";
import json from "highlight.js/lib/languages/json";
import xml from "highlight.js/lib/languages/xml";
import markdown from "highlight.js/lib/languages/markdown";
import type { Components } from "react-markdown";
import { Check, Copy, Eye } from "lucide-react";

hljs.registerLanguage("javascript", javascript);
hljs.registerLanguage("js", javascript);
hljs.registerLanguage("typescript", typescript);
hljs.registerLanguage("ts", typescript);
hljs.registerLanguage("python", python);
hljs.registerLanguage("py", python);
hljs.registerLanguage("java", java);
hljs.registerLanguage("cpp", cpp);
hljs.registerLanguage("c", cpp);
hljs.registerLanguage("json", json);
hljs.registerLanguage("html", xml);
hljs.registerLanguage("xml", xml);
hljs.registerLanguage("markdown", markdown);
hljs.registerLanguage("md", markdown);

const AUTO_DETECT_MAX_LENGTH = 4000;

interface MarkdownContentProps {
  content: string;
  onCopy?: (message: string) => void;
  onPreviewHtml?: (code: string) => void;
}

export async function copyTextToClipboard(text: string) {
  if (navigator.clipboard?.writeText && window.isSecureContext) {
    await navigator.clipboard.writeText(text);
    return;
  }

  const textarea = document.createElement("textarea");
  textarea.value = text;
  textarea.setAttribute("readonly", "");
  textarea.style.position = "fixed";
  textarea.style.top = "0";
  textarea.style.left = "0";
  textarea.style.opacity = "0";
  document.body.appendChild(textarea);
  textarea.focus();
  textarea.select();

  const success = document.execCommand("copy");
  document.body.removeChild(textarea);

  if (!success) {
    throw new Error("Clipboard copy command failed");
  }
}

function extractLanguage(className?: string) {
  return className?.replace("language-", "").trim() || "";
}

function escapeHtml(value: string) {
  return value
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;");
}

function highlightCode(code: string, language: string) {
  if (language && hljs.getLanguage(language)) {
    return hljs.highlight(code, { language }).value;
  }
  if (!language && code.length <= AUTO_DETECT_MAX_LENGTH) {
    return hljs.highlightAuto(code).value;
  }
  return escapeHtml(code);
}

function InlineCode({ children }: { children?: ReactNode }) {
  return (
    <code className="rounded-md bg-surface-2 px-1.5 py-0.5 font-mono text-[0.875em] font-normal text-fg">
      {children}
    </code>
  );
}

interface CodeBlockProps {
  code: string;
  language: string;
  onCopy?: (message: string) => void;
  onPreviewHtml?: (code: string) => void;
}

const CodeBlock = memo(function CodeBlock({ code, language, onCopy, onPreviewHtml }: CodeBlockProps) {
  const [copied, setCopied] = useState(false);
  const highlighted = useMemo(() => highlightCode(code, language), [code, language]);

  useEffect(() => {
    if (!copied) {
      return;
    }
    const timeoutId = window.setTimeout(() => setCopied(false), 1600);
    return () => window.clearTimeout(timeoutId);
  }, [copied]);

  const handleCopy = () => {
    copyTextToClipboard(code)
      .then(() => {
        setCopied(true);
        onCopy?.("代码已复制到剪贴板");
      })
      .catch((error) => {
        console.error("复制失败:", error);
        onCopy?.("复制失败，请手动选择代码");
      });
  };

  return (
    <div className="not-prose my-4 overflow-hidden rounded-xl border border-zinc-800 bg-[#0d1117]">
      <div className="flex items-center justify-between bg-white/[0.03] px-4 py-1.5 text-xs text-zinc-400">
        <span className="font-mono lowercase">{language || "code"}</span>
        <div className="flex items-center gap-1">
          {language === "html" ? (
            <button
              type="button"
              className="inline-flex items-center gap-1 rounded-md px-2 py-1 transition hover:bg-white/10 hover:text-zinc-100"
              onClick={() => onPreviewHtml?.(code)}
            >
              <Eye size={13} />
              预览
            </button>
          ) : null}
          <button
            type="button"
            className={[
              "inline-flex items-center gap-1 rounded-md px-2 py-1 transition",
              copied ? "text-emerald-400" : "hover:bg-white/10 hover:text-zinc-100",
            ].join(" ")}
            onClick={handleCopy}
          >
            {copied ? <Check size={13} /> : <Copy size={13} />}
            {copied ? "已复制" : "复制"}
          </button>
        </div>
      </div>
      <pre className="m-0 overflow-x-auto p-4 text-[13px] leading-6 text-zinc-100">
        <code className="hljs bg-transparent! p-0! font-mono" dangerouslySetInnerHTML={{ __html: highlighted }} />
      </pre>
    </div>
  );
});

export const MarkdownContent = memo(function MarkdownContent({
  content,
  onCopy,
  onPreviewHtml,
}: MarkdownContentProps) {
  const components = useMemo<Components>(
    () => ({
      pre({ children }) {
        const child = isValidElement(children)
          ? (children as ReactElement<{ className?: string; children?: ReactNode }>)
          : null;
        const code = String(child?.props.children ?? "").replace(/\n$/, "");
        return (
          <CodeBlock
            code={code}
            language={extractLanguage(child?.props.className)}
            onCopy={onCopy}
            onPreviewHtml={onPreviewHtml}
          />
        );
      },
      code({ children }) {
        return <InlineCode>{children}</InlineCode>;
      },
      table({ children }) {
        return (
          <div className="not-prose my-4 overflow-x-auto rounded-xl border border-line">
            <table className="min-w-full border-collapse text-sm">{children}</table>
          </div>
        );
      },
      th({ children }) {
        return <th className="bg-surface-2 px-3 py-2 text-left font-semibold text-fg">{children}</th>;
      },
      td({ children }) {
        return <td className="border-t border-line px-3 py-2 align-top text-fg">{children}</td>;
      },
      a({ href, children }) {
        return (
          <a href={href} target="_blank" rel="noreferrer">
            {children}
          </a>
        );
      },
    }),
    [onCopy, onPreviewHtml],
  );

  return (
    <div className="prose prose-slate max-w-none break-words text-fg dark:prose-invert prose-headings:font-semibold prose-headings:text-fg prose-h1:text-2xl prose-h2:text-xl prose-h3:text-lg prose-p:leading-7 prose-a:font-medium prose-a:text-brand-fg prose-a:underline-offset-2 prose-strong:text-fg prose-blockquote:border-l-brand prose-blockquote:font-normal prose-blockquote:not-italic prose-blockquote:text-fg-muted prose-li:my-1 prose-hr:border-line">
      <ReactMarkdown remarkPlugins={[remarkGfm]} components={components}>
        {content}
      </ReactMarkdown>
    </div>
  );
});
