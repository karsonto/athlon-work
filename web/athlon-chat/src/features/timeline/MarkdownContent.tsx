import {
  isValidElement,
  memo,
  useEffect,
  useMemo,
  useState,
  type ReactElement,
  type ReactNode,
} from "react";
import ReactMarkdown, { defaultUrlTransform, type Components } from "react-markdown";
import remarkGfm from "remark-gfm";
import hljs from "highlight.js/lib/core";
import javascript from "highlight.js/lib/languages/javascript";
import typescript from "highlight.js/lib/languages/typescript";
import python from "highlight.js/lib/languages/python";
import csharp from "highlight.js/lib/languages/csharp";
import java from "highlight.js/lib/languages/java";
import cpp from "highlight.js/lib/languages/cpp";
import go from "highlight.js/lib/languages/go";
import rust from "highlight.js/lib/languages/rust";
import bash from "highlight.js/lib/languages/bash";
import powershell from "highlight.js/lib/languages/powershell";
import json from "highlight.js/lib/languages/json";
import yaml from "highlight.js/lib/languages/yaml";
import xml from "highlight.js/lib/languages/xml";
import css from "highlight.js/lib/languages/css";
import sql from "highlight.js/lib/languages/sql";
import markdown from "highlight.js/lib/languages/markdown";
import diff from "highlight.js/lib/languages/diff";
import { Check, Copy, Eye } from "lucide-react";
import { escapeHtml } from "@athlon/shared";
import { postToHost } from "../../protocol/bridge";
import { timelineStore } from "./timelineStore";
import { t } from "../../utils/i18n";

hljs.registerLanguage("javascript", javascript);
hljs.registerLanguage("js", javascript);
hljs.registerLanguage("jsx", javascript);
hljs.registerLanguage("typescript", typescript);
hljs.registerLanguage("ts", typescript);
hljs.registerLanguage("tsx", typescript);
hljs.registerLanguage("python", python);
hljs.registerLanguage("py", python);
hljs.registerLanguage("csharp", csharp);
hljs.registerLanguage("cs", csharp);
hljs.registerLanguage("java", java);
hljs.registerLanguage("cpp", cpp);
hljs.registerLanguage("c", cpp);
hljs.registerLanguage("go", go);
hljs.registerLanguage("rust", rust);
hljs.registerLanguage("rs", rust);
hljs.registerLanguage("bash", bash);
hljs.registerLanguage("sh", bash);
hljs.registerLanguage("zsh", bash);
hljs.registerLanguage("shell", bash);
hljs.registerLanguage("powershell", powershell);
hljs.registerLanguage("ps1", powershell);
hljs.registerLanguage("json", json);
hljs.registerLanguage("yaml", yaml);
hljs.registerLanguage("yml", yaml);
hljs.registerLanguage("html", xml);
hljs.registerLanguage("xml", xml);
hljs.registerLanguage("xaml", xml);
hljs.registerLanguage("css", css);
hljs.registerLanguage("sql", sql);
hljs.registerLanguage("markdown", markdown);
hljs.registerLanguage("md", markdown);
hljs.registerLanguage("diff", diff);

let mermaidLoadPromise: Promise<boolean> | null = null;
let mermaidSeq = 0;

function getMermaidTheme(): string {
  return window.__chatAssets?.theme || "dark";
}

function ensureMermaidLoaded(): Promise<boolean> {
  if (mermaidLoadPromise) return mermaidLoadPromise;
  mermaidLoadPromise = new Promise((resolve) => {
    if (window.mermaid) {
      try {
        window.mermaid.initialize({
          startOnLoad: false,
          securityLevel: "strict",
          theme: getMermaidTheme(),
        });
      } catch {
        // ignore
      }
      resolve(true);
      return;
    }
    const cfg = window.__chatAssets;
    if (!cfg?.mermaidBase) {
      resolve(false);
      return;
    }
    const script = document.createElement("script");
    script.src = `${cfg.mermaidBase}${cfg.mermaid || "mermaid.min.js"}${cfg.cache || ""}`;
    script.onload = () => {
      try {
        window.mermaid?.initialize({
          startOnLoad: false,
          securityLevel: "strict",
          theme: getMermaidTheme(),
        });
      } catch {
        // ignore
      }
      resolve(Boolean(window.mermaid));
    };
    script.onerror = () => resolve(false);
    document.head.appendChild(script);
  });
  return mermaidLoadPromise;
}

function highlightCode(code: string, language: string): string {
  const lang = language.toLowerCase();
  if (lang && hljs.getLanguage(lang)) {
    try {
      return hljs.highlight(code, { language: lang }).value;
    } catch {
      return escapeHtml(code);
    }
  }
  return escapeHtml(code);
}

/**
 * Highlight results are pure in (code, language). A streaming assistant message re-runs
 * MarkdownContent on every token, and without this memo each delta would re-highlight every
 * fence in the document (hljs on a large block is tens of milliseconds). Bounded LRU keeps the
 * map from growing across sessions while still covering the hot "one block being streamed" case.
 */
const HIGHLIGHT_CACHE_LIMIT = 128;
const highlightCache = new Map<string, string>();

function highlightCodeCached(code: string, language: string): string {
  const key = `${language}\u0000${code}`;
  const hit = highlightCache.get(key);
  if (hit !== undefined) {
    // Re-insert so the LRU order reflects the most recent use.
    highlightCache.delete(key);
    highlightCache.set(key, hit);
    return hit;
  }
  const value = highlightCode(code, language);
  highlightCache.set(key, value);
  if (highlightCache.size > HIGHLIGHT_CACHE_LIMIT) {
    const oldest = highlightCache.keys().next().value;
    if (oldest !== undefined) highlightCache.delete(oldest);
  }
  return value;
}

const MermaidBlock = memo(function MermaidBlock({
  source,
  themeVersion,
  streaming,
}: {
  source: string;
  themeVersion: number;
  streaming?: boolean;
}) {
  const [svg, setSvg] = useState<string | null>(null);

  useEffect(() => {
    if (streaming || !source.trim()) return;
    let cancelled = false;
    ensureMermaidLoaded().then(async (loaded) => {
      if (!loaded || cancelled || !window.mermaid) return;
      try {
        window.mermaid.initialize({
          startOnLoad: false,
          securityLevel: "strict",
          theme: getMermaidTheme(),
        });
        const id = `mermaid-${++mermaidSeq}`;
        const res = await window.mermaid.render(id, source);
        if (!cancelled && res?.svg) {
          setSvg(res.svg);
        }
      } catch {
        if (!cancelled) setSvg(null);
      }
    });
    return () => {
      cancelled = true;
    };
  }, [source, themeVersion, streaming]);

  if (svg) {
    return (
      <div
        className="mermaid-figure"
        dangerouslySetInnerHTML={{ __html: svg }}
      />
    );
  }

  return (
    <pre className="mermaid">
      <code>{source}</code>
    </pre>
  );
});

const CodeBlock = memo(function CodeBlock({
  code,
  language,
}: {
  code: string;
  language: string;
}) {
  const [copied, setCopied] = useState(false);
  const highlighted = useMemo(() => highlightCodeCached(code, language), [code, language]);
  const langKey = language.toLowerCase();
  const canPreview = langKey === "html";

  useEffect(() => {
    if (!copied) return;
    const id = window.setTimeout(() => setCopied(false), 1600);
    return () => window.clearTimeout(id);
  }, [copied]);

  const handleCopy = () => {
    postToHost({ type: "copy", text: code });
    if (navigator.clipboard?.writeText) {
      navigator.clipboard.writeText(code).catch(() => {});
    }
    setCopied(true);
  };

  return (
    <div className="code-block">
      <div className="code-block-header">
        <span className="code-block-lang">{language || t("code", "code")}</span>
        <div className="code-block-actions">
          {canPreview ? (
            <button
              type="button"
              className="code-btn"
              onClick={() => postToHost({ type: "preview", html: code })}
            >
              <Eye size={12} />
              <span>{t("preview", "Preview")}</span>
            </button>
          ) : null}
          <button
            type="button"
            className={`code-btn${copied ? " copied" : ""}`}
            onClick={handleCopy}
          >
            {copied ? <Check size={12} /> : <Copy size={12} />}
            <span>{copied ? t("copied", "Copied") : t("copy", "Copy")}</span>
          </button>
        </div>
      </div>
      <pre>
        <code
          className={language ? `hljs language-${language}` : "hljs"}
          dangerouslySetInnerHTML={{ __html: highlighted }}
        />
      </pre>
    </div>
  );
});

export interface MarkdownContentProps {
  content: string;
  streaming?: boolean;
  themeVersion?: number;
  className?: string;
}

/** Keep athlon:// deep links; defaultUrlTransform strips unknown schemes to "". */
export function chatUrlTransform(url: string): string {
  if (url.startsWith("athlon://")) {
    return url;
  }
  return defaultUrlTransform(url);
}

export const MarkdownContent = memo(function MarkdownContent({
  content,
  streaming = false,
  themeVersion = 0,
  className = "",
}: MarkdownContentProps) {
  const components = useMemo<Components>(
    () => ({
      pre({ children }) {
        const child = isValidElement(children)
          ? (children as ReactElement<{ className?: string; children?: ReactNode }>)
          : null;
        const code = String(child?.props.children ?? "").replace(/\n$/, "");
        const match = (child?.props.className || "").match(/language-([\w#+-]+)/i);
        const language = match ? match[1] : "";
        if (language.toLowerCase() === "mermaid") {
          return (
            <MermaidBlock
              source={code}
              themeVersion={themeVersion}
              streaming={streaming}
            />
          );
        }
        return <CodeBlock code={code} language={language} />;
      },
      code({ children, className: codeClass }) {
        if (codeClass && codeClass.includes("language-")) {
          return <code className={codeClass}>{children}</code>;
        }
        return <code className="inline-code">{children}</code>;
      },
      table({ children }) {
        return (
          <div className="table-wrap">
            <table>{children}</table>
          </div>
        );
      },
      a({ href, children }) {
        const isHash = !href || href.startsWith("#");
        // Never put custom schemes in the real href — WebView2 maps them to
        // about:blank#blocked and blanks the chat shell before openUrl can run.
        return (
          <a
            href={isHash ? href || "#" : "#"}
            title={!isHash ? href : undefined}
            data-athlon-href={!isHash ? href : undefined}
            className="md-link"
            onClick={(e) => {
              if (isHash) return;
              e.preventDefault();
              e.stopPropagation();
              postToHost({ type: "openUrl", url: href });
            }}
          >
            {children}
          </a>
        );
      },
      img({ src, alt }) {
        if (!src) return null;
        return (
          <img
            src={src}
            alt={alt || ""}
            className="md-image"
            onClick={() => timelineStore.openLightbox(src, alt || "")}
          />
        );
      },
    }),
    // Only the `pre` renderer reads `themeVersion` / `streaming` (to pick MermaidBlock props).
    // Keying the whole components map on them rebuilt every renderer on each streamed token.
    [themeVersion, streaming]
  );

  return (
    <div className={`md-root ${className}`.trim()}>
      <ReactMarkdown
        remarkPlugins={[remarkGfm]}
        urlTransform={chatUrlTransform}
        components={components}
      >
        {content}
      </ReactMarkdown>
    </div>
  );
});
