/** VS Code / Seti-style file icons: colored glyphs by language kind. */

export type FileIconKind =
  | "placeholder"
  | "folder"
  | "file"
  | "csharp"
  | "project"
  | "solution"
  | "markdown"
  | "json"
  | "xml"
  | "html"
  | "css"
  | "javascript"
  | "typescript"
  | "python"
  | "shell"
  | "powershell"
  | "git"
  | "yaml"
  | "docker"
  | "image"
  | "msbuild"
  | "config"
  | "react"
  | "vue"
  | "rust"
  | "go"
  | "java"
  | "lock"
  | "env";

/** Seti-inspired palette (works on dark and light via opacity on fills). */
const COLORS: Record<FileIconKind, string> = {
  placeholder: "#71717A",
  folder: "#DCB67A",
  file: "#AEAEAE",
  csharp: "#519ABA",
  project: "#8B5CF6",
  solution: "#C5C5C5",
  markdown: "#519ABA",
  json: "#CBCB41",
  xml: "#E37933",
  html: "#E37933",
  css: "#519ABA",
  javascript: "#CBCB41",
  typescript: "#519ABA",
  python: "#519ABA",
  shell: "#4EAA25",
  powershell: "#217EBB",
  git: "#F05032",
  yaml: "#CB171E",
  docker: "#2496ED",
  image: "#A74C9B",
  msbuild: "#F5B041",
  config: "#6D8086",
  react: "#61DAFB",
  vue: "#41B883",
  rust: "#DEA584",
  go: "#00ADD8",
  java: "#B07219",
  lock: "#A1A1AA",
  env: "#ECD53F",
};

export function resolveFileIconKind(
  name: string,
  opts?: { isDirectory?: boolean; isPlaceholder?: boolean; iconKind?: string | null }
): FileIconKind {
  if (opts?.isPlaceholder) return "placeholder";
  if (opts?.isDirectory) return "folder";

  const fromHost = normalizeHostKind(opts?.iconKind);
  if (fromHost) return fromHost;

  const fileName = (name || "").trim();
  if (!fileName) return "file";
  const lower = fileName.toLowerCase();

  if (lower === ".gitignore" || lower === ".gitattributes" || lower === ".gitmodules") return "git";
  if (lower === "dockerfile" || lower.endsWith(".dockerfile")) return "docker";
  if (
    lower === "directory.build.props" ||
    lower === "directory.build.targets" ||
    lower === "directory.packages.props"
  ) {
    return "msbuild";
  }
  if (lower === "package-lock.json" || lower === "yarn.lock" || lower === "pnpm-lock.yaml") return "lock";
  if (lower === ".env" || lower.startsWith(".env.")) return "env";
  if (lower.startsWith("readme")) return "markdown";

  const dot = lower.lastIndexOf(".");
  const ext = dot >= 0 ? lower.slice(dot) : "";
  switch (ext) {
    case ".cs":
      return "csharp";
    case ".csproj":
      return "project";
    case ".sln":
    case ".slnx":
      return "solution";
    case ".md":
    case ".markdown":
      return "markdown";
    case ".json":
    case ".jsonc":
      return "json";
    case ".xml":
    case ".xaml":
    case ".axaml":
    case ".cshtml":
    case ".razor":
    case ".resx":
    case ".props":
    case ".targets":
      return "xml";
    case ".html":
    case ".htm":
      return "html";
    case ".css":
    case ".scss":
    case ".less":
      return "css";
    case ".js":
    case ".mjs":
    case ".cjs":
      return "javascript";
    case ".jsx":
      return "react";
    case ".ts":
      return "typescript";
    case ".tsx":
      return "react";
    case ".vue":
      return "vue";
    case ".py":
    case ".pyw":
      return "python";
    case ".rs":
      return "rust";
    case ".go":
      return "go";
    case ".java":
      return "java";
    case ".sh":
    case ".bash":
    case ".zsh":
    case ".bat":
    case ".cmd":
      return "shell";
    case ".ps1":
    case ".psm1":
    case ".psd1":
      return "powershell";
    case ".yml":
    case ".yaml":
      return "yaml";
    case ".png":
    case ".jpg":
    case ".jpeg":
    case ".gif":
    case ".webp":
    case ".svg":
    case ".ico":
      return "image";
    case ".config":
    case ".ini":
    case ".cfg":
    case ".conf":
    case ".toml":
      return "config";
    default:
      return "file";
  }
}

function normalizeHostKind(kind?: string | null): FileIconKind | null {
  if (!kind) return null;
  const k = kind.toLowerCase();
  const map: Record<string, FileIconKind> = {
    placeholder: "placeholder",
    folder: "folder",
    file: "file",
    csharp: "csharp",
    project: "project",
    solution: "solution",
    markdown: "markdown",
    json: "json",
    xml: "xml",
    html: "html",
    css: "css",
    javascript: "javascript",
    typescript: "typescript",
    python: "python",
    shell: "shell",
    powershell: "powershell",
    git: "git",
    yaml: "yaml",
    docker: "docker",
    image: "image",
    msbuild: "msbuild",
    config: "config",
  };
  return map[k] ?? null;
}

function FolderGlyph({ color, open }: { color: string; open?: boolean }) {
  return open ? (
    <svg width="16" height="16" viewBox="0 0 16 16" aria-hidden="true">
      <path
        fill={color}
        d="M1.5 3.5A1.5 1.5 0 0 1 3 2h3.2c.4 0 .77.2 1 .52L8 3.5h5A1.5 1.5 0 0 1 14.5 5v7A1.5 1.5 0 0 1 13 13.5H3A1.5 1.5 0 0 1 1.5 12V3.5z"
        opacity="0.95"
      />
      <path
        fill={color}
        d="M1.5 6.2h13V12A1.5 1.5 0 0 1 13 13.5H3A1.5 1.5 0 0 1 1.5 12V6.2z"
        opacity="0.75"
      />
    </svg>
  ) : (
    <svg width="16" height="16" viewBox="0 0 16 16" aria-hidden="true">
      <path
        fill={color}
        d="M1.5 3.5A1.5 1.5 0 0 1 3 2h3.2c.4 0 .77.2 1 .52L8 3.5h5A1.5 1.5 0 0 1 14.5 5v7A1.5 1.5 0 0 1 13 13.5H3A1.5 1.5 0 0 1 1.5 12V3.5z"
      />
    </svg>
  );
}

function isLightColor(hex: string): boolean {
  const h = hex.replace("#", "");
  if (h.length !== 6) return false;
  const r = parseInt(h.slice(0, 2), 16);
  const g = parseInt(h.slice(2, 4), 16);
  const b = parseInt(h.slice(4, 6), 16);
  return (r * 299 + g * 587 + b * 114) / 1000 > 160;
}

function DocGlyph({ color, label }: { color: string; label?: string }) {
  const ink = isLightColor(color) ? "#1a1a1a" : "#f8f8f8";
  return (
    <svg width="16" height="16" viewBox="0 0 16 16" aria-hidden="true" className="ws-file-glyph">
      <path
        fill={color}
        d="M3.5 1.5h5.2L12.5 5.3V14a.5.5 0 0 1-.5.5H3.5A.5.5 0 0 1 3 14V2a.5.5 0 0 1 .5-.5z"
        opacity="0.95"
      />
      <path fill={color} d="M8.7 1.5v3.3h3.3" opacity="0.45" />
      {label ? (
        <text
          x="8"
          y="12.1"
          textAnchor="middle"
          fill={ink}
          fontSize={label.length > 2 ? 4.1 : 5.1}
          fontWeight="700"
          fontFamily="Segoe UI, system-ui, sans-serif"
        >
          {label}
        </text>
      ) : null}
    </svg>
  );
}

function kindLabel(kind: FileIconKind): string | undefined {
  switch (kind) {
    case "csharp":
      return "C#";
    case "project":
      return "proj";
    case "solution":
      return "sln";
    case "markdown":
      return "MD";
    case "json":
      return "{}";
    case "xml":
      return "XML";
    case "html":
      return "HTML";
    case "css":
      return "CSS";
    case "javascript":
      return "JS";
    case "typescript":
      return "TS";
    case "python":
      return "PY";
    case "shell":
      return "SH";
    case "powershell":
      return "PS";
    case "yaml":
      return "YML";
    case "docker":
      return "DK";
    case "image":
      return "IMG";
    case "msbuild":
      return "MS";
    case "config":
      return "CFG";
    case "react":
      return "RX";
    case "vue":
      return "VUE";
    case "rust":
      return "RS";
    case "go":
      return "GO";
    case "java":
      return "JV";
    case "lock":
      return "LCK";
    case "env":
      return "ENV";
    case "git":
      return "GIT";
    default:
      return undefined;
  }
}

export function FileTypeIcon({
  name,
  isDirectory,
  isExpanded,
  isPlaceholder,
  iconKind,
}: {
  name: string;
  isDirectory?: boolean;
  isExpanded?: boolean;
  isPlaceholder?: boolean;
  iconKind?: string | null;
}) {
  const kind = resolveFileIconKind(name, { isDirectory, isPlaceholder, iconKind });
  const color = COLORS[kind];

  if (kind === "folder") {
    return (
      <span className="ws-file-icon" title={kind}>
        <FolderGlyph color={color} open={isExpanded} />
      </span>
    );
  }

  return (
    <span className="ws-file-icon" title={kind}>
      <DocGlyph color={color} label={kindLabel(kind)} />
    </span>
  );
}
