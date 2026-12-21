export interface ImageAttachmentItem {
  dataUrl?: string;
  url?: string;
  fileName?: string;
  mimeType?: string;
}

export interface DiffLineItem {
  kind: string;
  text: string;
  count?: number | null;
}

export interface TurnActivityItem {
  kind: string;
  verb?: string;
  detail?: string;
  path?: string | null;
  added?: number;
  removed?: number;
  body?: string | null;
  command?: string | null;
  status?: string | null;
  statusLabel?: string | null;
  messageId?: string | null;
  toolCallId?: string | null;
  lines?: DiffLineItem[] | null;
  /** Live sub-agent card fields, overlaid onto a tool-fold item. */
  subagentTitle?: string;
  subagentRole?: string;
  activityVerb?: string | null;
  activityDetail?: string | null;
  exploredFileCount?: number;
  phase?: string;
}

export interface FileChangedItem {
  path: string;
  added?: number;
  removed?: number;
  lines?: DiffLineItem[] | null;
}

export interface PlanClarifyQuestionOption {
  id: string;
  label: string;
  description?: string;
}

export interface PlanClarifyQuestion {
  id: string;
  question: string;
  options?: PlanClarifyQuestionOption[];
  allowMultiple?: boolean;
}

export interface AguiEvent {
  type: string;
  seq?: number | null;
  entryId?: string | null;
  upsert?: boolean;
  messageId?: string;
  id?: string;
  text?: string;
  content?: string;
  markdown?: string;
  markdownB64?: string;
  html?: string;
  htmlB64?: string;
  delta?: string;
  createIfMissing?: boolean;
  streaming?: boolean;
  responseDurationMs?: number | null;
  durationMs?: number;
  startedAt?: string | null;
  images?: ImageAttachmentItem[];
  files?: FileChangedItem[];
  items?: TurnActivityItem[];
  editedFileCount?: number;
  exploredFileCount?: number;
  searchCount?: number;
  commandCount?: number;
  thoughtCount?: number;
  totalAdded?: number;
  totalRemoved?: number;
  toolCallId?: string;
  toolCallName?: string;
  role?: string;
  activityVerb?: string | null;
  activityDetail?: string | null;
  phase?: string;
  toolName?: string;
  arguments?: string;
  approved?: boolean;
  status?: string;
  running?: boolean;
  title?: string;
  summary?: string;
  header?: string;
  detail?: string;
  detailsLabel?: string;
  requestId?: string;
  questions?: PlanClarifyQuestion[];
  answers?: Record<string, string[]>;
  notes?: string;
  runId?: string;
  overview?: string;
  filePath?: string;
  todos?: PlanTodoItem[];
  built?: boolean;
  canAct?: boolean;
}

export interface HostWebMessageCommand {
  command: string;
  events?: AguiEvent[];
  hasOlderMessages?: boolean;
  sessionId?: string;
  revision?: string;
  renderGeneration?: number;
  replayComplete?: boolean;
  messageId?: string;
  toolCallId?: string;
  body?: string;
  state?: string;
  error?: string;
}

export interface UserEntry {
  kind: "user";
  key: string;
  seq: number;
  messageId: string;
  text: string;
  images: ImageAttachmentItem[];
  /** Host wall-clock string, typically `yyyy-MM-dd HH:mm:ss` (China). */
  startedAt?: string | null;
  /** Same turn key as following turnActivity; used to host Expand/Collapse all. */
  turnKey?: string;
  showExpandAll?: boolean;
}

export interface AssistantEntry {
  kind: "assistant";
  key: string;
  seq: number;
  messageId: string;
  markdown: string;
  html?: string;
  streaming: boolean;
  responseDurationMs?: number | null;
}

export interface TurnActivityEntry {
  kind: "turnActivity";
  key: string;
  seq: number;
  items: TurnActivityItem[];
  editedFileCount: number;
  exploredFileCount: number;
  searchCount: number;
  commandCount: number;
  thoughtCount: number;
  totalAdded: number;
  totalRemoved: number;
  durationMs: number;
  upsert: boolean;
  /** Same user/compaction turn; used for turn-scoped Expand all. */
  turnKey?: string;
  /** Only the first activity fold in a turn shows the Expand all control. */
  showExpandAll?: boolean;
}

export interface FilesChangedEntry {
  kind: "filesChanged";
  key: string;
  seq: number;
  files: FileChangedItem[];
}

export interface SubagentEntry {
  kind: "subagent";
  key: string;
  seq: number;
  toolCallId: string;
  title: string;
  role: string;
  activityVerb?: string | null;
  activityDetail?: string | null;
  exploredFileCount: number;
  phase: string;
}

export interface ToolCallEntry {
  kind: "toolCall";
  key: string;
  seq: number;
  toolCallId: string;
  toolName: string;
  args: string;
  output: string;
  resultMarkdown: string;
  resultHtml: string;
  images: ImageAttachmentItem[];
  status: "running" | "success" | "failed";
  awaitingApproval: boolean;
  approvalArgs?: string;
  approvalDecision?: "approved" | "denied";
}

export interface CompactionEntry {
  kind: "compaction";
  key: string;
  seq: number;
  id: string;
  messageId?: string;
  title: string;
  summary: string;
  header: string;
  detail: string;
  detailsLabel: string;
  status: string;
  running: boolean;
}

export interface PlanClarifyEntry {
  kind: "planClarify";
  key: string;
  seq: number;
  requestId: string;
  questions: PlanClarifyQuestion[];
  resolved: boolean;
  answers?: Record<string, string[]>;
  notes?: string;
}

export interface PlanTodoItem {
  id: string;
  content: string;
}

export interface PlanReadyEntry {
  kind: "planReady";
  key: string;
  seq: number;
  runId: string;
  title: string;
  markdown: string;
  filePath?: string;
  overview?: string;
  todos?: PlanTodoItem[];
  /** True after Build consumed the plan (actions should be hidden). */
  built?: boolean;
  /** True only while the run is awaiting Build/Revise confirmation. */
  canAct?: boolean;
}

export interface OverflowNoticeEntry {
  kind: "overflowNotice";
  key: string;
  seq: number;
  text: string;
}

export type TimelineEntry =
  | UserEntry
  | AssistantEntry
  | TurnActivityEntry
  | FilesChangedEntry
  | SubagentEntry
  | ToolCallEntry
  | CompactionEntry
  | PlanClarifyEntry
  | PlanReadyEntry
  | OverflowNoticeEntry;

export type TtsPlaybackState = "idle" | "playing" | "error";

export interface TimelineState {
  entries: TimelineEntry[];
  hasOlderMessages: boolean;
  loadingOlder: boolean;
  ttsEnabled: boolean;
  ttsMessageId: string | null;
  ttsState: TtsPlaybackState;
  lightboxSrc: string | null;
  lightboxAlt: string;
  i18nVersion: number;
  themeVersion: number;
  scrollRequestCount: number;
  forceScroll: boolean;
  pendingScrollTop: number | null;
  sessionId: string | null;
}

export function decodeBase64Utf8(b64: string): string {
  const binary = atob(b64);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) {
    bytes[i] = binary.charCodeAt(i);
  }
  return new TextDecoder("utf-8").decode(bytes);
}

export function resolveEventMarkdown(event?: AguiEvent | null): string {
  if (!event) return "";
  if (event.markdownB64) return decodeBase64Utf8(event.markdownB64);
  if (event.markdown) return event.markdown;
  if (event.content) return event.content;
  if (event.overview) return event.overview;
  return "";
}

export function resolveEventHtml(event?: AguiEvent | null): string {
  if (!event) return "";
  if (event.htmlB64) return decodeBase64Utf8(event.htmlB64);
  return event.html || "";
}
