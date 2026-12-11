export function t(key: string, fallback = ""): string {
  const map = typeof window !== "undefined" ? window.__chatI18n : undefined;
  if (map && typeof map[key] === "string" && map[key].length > 0) {
    return map[key];
  }
  return fallback || key;
}

export function formatSeconds(durationMs: number): string {
  const secs = Math.max(1, Math.round(durationMs / 1000));
  const unit = t("seconds", "s");
  return `${secs}${unit === "seconds" ? "s" : unit}`;
}

export function formatWorkedFor(durationMs?: number | null): string {
  if (!durationMs || durationMs <= 0) return "";
  const secondsLabel = formatSeconds(durationMs);
  return t("workedFor", "Worked for {0}").replace("{0}", secondsLabel);
}

export function formatResponseDuration(durationMs?: number | null): string {
  if (!durationMs || durationMs <= 0) return "";
  const secondsLabel = formatSeconds(durationMs);
  return t("responseDuration", "Took {0}").replace("{0}", secondsLabel);
}

export function toSpeakableText(markdown: string): string {
  if (!markdown) return "";
  return markdown
    .replace(/```[\s\S]*?```/g, " ")
    .replace(/`([^`]+)`/g, "$1")
    .replace(/!\[[^\]]*\]\([^)]*\)/g, " ")
    .replace(/\[([^\]]+)\]\([^)]*\)/g, "$1")
    .replace(/[#>*_~|-]+/g, " ")
    .replace(/\s+/g, " ")
    .trim();
}

const FILE_TYPE_TOKENS: Record<string, string> = {
  cs: "csharp",
  csx: "csharp",
  csproj: "project",
  fsproj: "project",
  vbproj: "project",
  sln: "solution",
  slnx: "solution",
  props: "msbuild",
  targets: "msbuild",
  md: "markdown",
  markdown: "markdown",
  json: "json",
  jsonc: "json",
  xml: "xml",
  xaml: "xml",
  axaml: "xml",
  resx: "xml",
  config: "config",
  html: "html",
  htm: "html",
  css: "css",
  scss: "css",
  less: "css",
  js: "javascript",
  mjs: "javascript",
  cjs: "javascript",
  jsx: "javascript",
  ts: "typescript",
  tsx: "typescript",
  py: "python",
  sh: "shell",
  bash: "shell",
  zsh: "shell",
  ps1: "shell",
  bat: "shell",
  cmd: "shell",
  yml: "yaml",
  yaml: "yaml",
  dockerfile: "docker",
  png: "image",
  jpg: "image",
  jpeg: "image",
  gif: "image",
  svg: "image",
  webp: "image",
  ico: "image",
};

export function getFileBadgeInfo(filePath: string): { label: string; token?: string } {
  const base = String(filePath || "").split(/[\\/]/).pop() || "";
  const dot = base.lastIndexOf(".");
  const ext = (dot > 0 ? base.slice(dot + 1) : base).toLowerCase();
  return {
    label: (ext === "dockerfile" ? "DK" : ext.slice(0, 4)).toUpperCase() || "•",
    token: FILE_TYPE_TOKENS[ext],
  };
}
