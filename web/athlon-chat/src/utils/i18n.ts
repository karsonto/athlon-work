export function t(key: string, fallback = ""): string {
  const map = typeof window !== "undefined" ? window.__chatI18n : undefined;
  if (map && typeof map[key] === "string" && map[key].length > 0) {
    return map[key];
  }
  return fallback || key;
}

export function formatSeconds(durationMs: number): string {
  const secs = Math.max(1, Math.round(durationMs / 1000));
  // Host i18n (`Chat_Seconds`) is a format template like "{0}秒" / "{0}s".
  const template = t("seconds", "{0}s");
  if (template.includes("{0}")) {
    return template.replace("{0}", String(secs));
  }
  // Legacy unit-only strings ("s" / "秒").
  return `${secs}${template === "seconds" ? "s" : template}`;
}

export function formatWorkedFor(durationMs?: number | null): string {
  if (!durationMs || durationMs <= 0) return "";
  const secondsLabel = formatSeconds(durationMs);
  return t("workedFor", "Worked for {0}").replace("{0}", secondsLabel);
}

export function formatThoughtWithDuration(durationMs?: number | null): string {
  if (!durationMs || durationMs <= 0) {
    return t("thought", "Thought");
  }
  const secondsLabel = formatSeconds(durationMs);
  return t("thoughtWithDuration", "Thought for {0}").replace("{0}", secondsLabel);
}

function parseHostDate(startedAt?: string | null): Date | null {
  if (!startedAt) return null;
  const match = startedAt.match(
    /^(\d{4})-(\d{2})-(\d{2})[ T](\d{2}):(\d{2})(?::(\d{2}))?/
  );
  if (!match) return null;
  const date = new Date(
    Number(match[1]),
    Number(match[2]) - 1,
    Number(match[3]),
    Number(match[4]),
    Number(match[5]),
    Number(match[6] || 0)
  );
  return Number.isNaN(date.getTime()) ? null : date;
}

export function calendarDayKey(startedAt?: string | null): string {
  if (!startedAt) return "";
  const match = startedAt.match(/^(\d{4})-(\d{2})-(\d{2})/);
  return match ? `${match[1]}-${match[2]}-${match[3]}` : "";
}

/** Day chip above a turn, matching Alma's quiet date divider. */
export function formatDayLabel(startedAt?: string | null): string {
  const date = parseHostDate(startedAt);
  if (!date) return "";
  const today = new Date();
  const startOf = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
  const diffDays = Math.round((startOf(today) - startOf(date)) / 86_400_000);
  if (diffDays === 0) return t("today", "Today");
  if (diffDays === 1) return t("yesterday", "Yesterday");
  return date.toLocaleDateString(undefined, {
    month: "short",
    day: "numeric",
    year: date.getFullYear() === today.getFullYear() ? undefined : "numeric",
  });
}

/** Formats host `startedAt` (`yyyy-MM-dd HH:mm:ss`) like Alma: `11:53 PM`. */
export function formatMessageTime(startedAt?: string | null): string {
  if (!startedAt) return "";
  const date = parseHostDate(startedAt);
  if (!date) return startedAt;
  return date.toLocaleTimeString(undefined, {
    hour: "numeric",
    minute: "2-digit",
  });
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
