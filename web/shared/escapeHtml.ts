export function escapeHtml(value: string): string {
  return value.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
}

export function extractMarkdownLanguage(className?: string): string {
  return className?.replace("language-", "").trim() || "";
}
