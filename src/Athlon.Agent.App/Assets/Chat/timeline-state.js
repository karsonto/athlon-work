const state = {
  currentAssistantEl: null,
  currentReasoningEl: null,
  assistantStarted: {},
  reasoningStarted: {},
  toolCalls: new Map(),
  trackReasoningDuration: true,
  reasoningStartAt: {},
  reasoningFinalizedMs: {},
  batching: false,
  pendingEnhancementRoots: [],
  scrollFrame: 0,
  scrollForcePending: false,
  autoScrollEnabled: true,
  // True while a programmatic pin writes scrollTop, so that scroll event does not
  // clear follow-the-bottom.
  applyingPin: false,
  pinClearFrame: 0,
  batchTarget: null,
  hasOlderMessages: false,
  loadingOlder: false,
  lastScrollHeight: undefined,
  // Timeline entries keyed by their stable id (messageId / toolCallId / turn anchor). Each record
  // remembers the seq it was placed at so an update rewrites content in place instead of moving
  // the bubble. This map — not the DOM — is the source of truth for what the timeline contains.
  entries: new Map(),
  // Live ordering cursor, mirroring C# TimelineOrderPolicy for events that arrive without an
  // explicit seq. Replay always sends seq, so this only drives the live stream.
  liveTurn: 0,
  liveTurnStarted: false,
  liveContentOrdinal: 0,
  // performance.now() when the first replay batch of the current render arrived, so the final
  // replayComplete can report the in-page render time back to C# (session-switch profiling).
  replayStartAt: 0,
  // Per-session scroll positions, so switching back to a conversation restores where the user was
  // reading. Populated lazily by saveScroll.
  scrollBySession: {},
  // Session whose timeline is currently mounted (drives which slot saveScroll writes to).
  currentSessionId: null,
  // Non-null while a replay is restoring a saved position: scrollToBottom is suppressed until the
  // replay completes so the restore (not the auto-scroll) wins.
  pendingRestoreTop: null,
  // Content revision of the timeline currently mounted. C# sends the same fingerprint it caches
  // replay shards under, so a saved session DOM snapshot can be restored only while the content it
  // was rendered from is still current (any mismatch means the session changed -> replay instead).
  renderedRevision: null,
  // Non-null while an atomic (off-screen) replay is being assembled across replay/append batches.
  // The visible #messages tree stays mounted until commitAtomicReplay swaps in the fragment.
  atomicReplay: null
};

/** Rollback switch: off when Ui.ChatRenderAtomicReplay is false (injected as "0"). */
function isAtomicReplayEnabled() {
  var cfg = window.__chatAssets || {};
  return cfg.atomicReplay !== '0' && cfg.atomicReplay !== false && cfg.atomicReplay !== 0;
}

function t(key) {
  return (window.__chatI18n && window.__chatI18n[key]) || key;
}

function applyChatI18n() {
  document.querySelectorAll('.code-btn').forEach(function (btn) {
    if (btn.classList.contains('copied')) return;
    if (btn.dataset.i18n === 'preview') {
      btn.textContent = t('preview');
      return;
    }
    btn.textContent = t('copy');
  });
  document.querySelectorAll('[data-i18n]').forEach(function (element) {
    element.textContent = t(element.dataset.i18n);
  });
  // Play buttons carry their label in aria-label, and the icon depends on the current state, so a
  // language switch must re-apply both rather than just swapping text content.
  document.querySelectorAll('.message-action-btn[data-tts-state]').forEach(function (button) {
    setPlayButtonState(button, button.dataset.ttsState || 'idle');
  });
  document.querySelectorAll('.reasoning-label').forEach(function (label) {
    const row = label.closest('.reasoning-row');
    const messageId = row && row.dataset.messageId;
    if (messageId && state.reasoningFinalizedMs[messageId] !== undefined) {
      finalizeReasoningLabel(messageId);
    } else if (messageId && state.reasoningStartAt[messageId]) {
      updateReasoningThinkingLabel(messageId);
    } else if (!label.textContent || label.textContent.indexOf('思考') >= 0 || label.textContent.indexOf('Think') >= 0) {
      label.textContent = t('thinking');
    }
  });
}

function cssEscape(value) {
  if (window.CSS && typeof CSS.escape === 'function') return CSS.escape(String(value));
  return String(value).replace(/\\/g, '\\\\').replace(/"/g, '\\"');
}

function decodeBase64Utf8(b64) {
  const binary = atob(b64);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
  return new TextDecoder('utf-8').decode(bytes);
}

function resolveEventMarkdown(event) {
  if (event && event.markdownB64) return decodeBase64Utf8(event.markdownB64);
  if (event && event.markdown) return event.markdown;
  if (event && event.content) return event.content;
  return '';
}

function resolveEventHtml(event) {
  if (event && event.htmlB64) return decodeBase64Utf8(event.htmlB64);
  return (event && event.html) || '';
}

function resolveRenderedHtml(event, fallbackText) {
  const html = resolveEventHtml(event);
  if (html) return html;
  return '<pre>' + escapeHtml(resolveEventMarkdown(event) || fallbackText || '') + '</pre>';
}

function escapeHtml(text) {
  const div = document.createElement('div');
  div.textContent = text == null ? '' : String(text);
  return div.innerHTML;
}

function post(payload) {
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.postMessage(payload);
  }
}

/**
 * Reports a page-side failure or anomaly to C# so it lands in the log.
 *
 * The timeline's catch blocks only wrote to console.warn, which nothing reads in the packaged app,
 * so a replay that parsed half its events or a render that produced no rows was indistinguishable
 * from one that worked. `kind` is a stable token the C# side logs verbatim; `detail` is free-form
 * and truncated because this is an observability channel, not a data path.
 */
function reportRenderIssue(kind, detail) {
  try {
    post({
      type: 'renderIssue',
      kind: String(kind || 'unknown'),
      detail: detail == null ? '' : String(detail).slice(0, 300)
    });
  } catch (e) { /* reporting must never break the render */ }
}

var pendingToolDetailRequests = Object.create(null);
var toolDetailRequestSeq = 0;

// Streaming scroll coalescing: only write scrollTop during a pinned auto-scroll when the
// content grew by at least SCROLL_MERGE_THRESHOLD px. Sub-threshold growth (per-token
// height changes) is skipped to avoid forcing layout on every token.
var SCROLL_MERGE_THRESHOLD = 24;

// Code-highlight chunking: processing every `<pre>` at once during an endBatch can block
// the main thread on long conversations. We enqueue pre nodes and flush them in small
// slices via requestIdleCallback (falling back to setTimeout(0)), keeping the final
// highlighting result identical while spreading the work across idle frames.
var CODE_ENHANCE_BATCH_SIZE = 24;
var pendingEnhanceQueue = [];
var enhanceScheduled = false;

function requestToolDetailForEntry(entry, detailPanel) {
  if (!entry || entry.dataset.hydrated === '1' || entry.dataset.loading === '1') return;
  var messageId = entry.dataset.messageId || '';
  var toolCallId = entry.dataset.toolCallId || '';
  if (!messageId && !toolCallId) return;
  entry.dataset.loading = '1';
  if (detailPanel) detailPanel.textContent = '…';
  var requestId = 'td-' + (++toolDetailRequestSeq);
  pendingToolDetailRequests[requestId] = { entry: entry, panel: detailPanel };
  post({
    type: 'requestToolDetail',
    requestId: requestId,
    messageId: messageId || null,
    toolCallId: toolCallId || null
  });
}

function applyToolDetailPayload(payload) {
  if (!payload) return;
  var requestId = payload.requestId || '';
  var pending = requestId ? pendingToolDetailRequests[requestId] : null;
  var text = payload.content || '';
  if (pending) {
    delete pendingToolDetailRequests[requestId];
    if (pending.panel) {
      pending.panel.textContent = text || '(empty)';
    } else if (pending.entry && pending.entry.classList.contains('tool')) {
      var result = pending.entry.querySelector('.tool-result');
      var html = pending.entry.querySelector('.tool-result-html');
      if (result && html) {
        result.style.display = 'block';
        html.textContent = text;
      }
    }
    if (pending.entry) {
      pending.entry.dataset.hydrated = '1';
      delete pending.entry.dataset.loading;
    }
    return;
  }

  var toolCallId = payload.toolCallId || '';
  if (toolCallId) {
    var card = getToolCard(toolCallId);
    if (card) {
      var cardResult = card.querySelector('.tool-result');
      var cardHtml = card.querySelector('.tool-result-html');
      if (cardResult && cardHtml) {
        cardResult.style.display = 'block';
        cardHtml.textContent = text;
      }
      card.dataset.hydrated = '1';
      delete card.dataset.loading;
      if (payload.messageId) card.dataset.messageId = payload.messageId;
    }
  }

  if (payload.messageId) {
    var entries = document.querySelectorAll(
      '.turn-activity-item[data-message-id="' + payload.messageId + '"]');
    entries.forEach(function (entry) {
      var panel = entry.querySelector('.turn-activity-tool-detail');
      if (panel) panel.textContent = text || '(empty)';
      entry.dataset.hydrated = '1';
      delete entry.dataset.loading;
    });
  }
}

function requestToolDetailForToolCard(card) {
  if (!card || card.dataset.hydrated === '1' || card.dataset.loading === '1') return;
  var messageId = card.dataset.messageId || '';
  var toolCallId = card.getAttribute('data-tool-call-id') || '';
  if (!messageId && !toolCallId) return;
  card.dataset.loading = '1';
  var requestId = 'td-' + (++toolDetailRequestSeq);
  pendingToolDetailRequests[requestId] = { entry: card, panel: null };
  post({
    type: 'requestToolDetail',
    requestId: requestId,
    messageId: messageId || null,
    toolCallId: toolCallId || null
  });
}

const copyIconSvg =
  '<svg width="16" height="16" viewBox="0 0 16 16" fill="none" xmlns="http://www.w3.org/2000/svg" aria-hidden="true">' +
    '<rect x="5" y="5" width="9" height="9" rx="1.5" stroke="currentColor" stroke-width="1.25"></rect>' +
    '<rect x="2" y="2" width="9" height="9" rx="1.5" stroke="currentColor" stroke-width="1.25" fill="var(--chat-bg)"></rect>' +
  '</svg>';

const forkIconSvg =
  '<svg width="16" height="16" viewBox="0 0 16 16" fill="none" xmlns="http://www.w3.org/2000/svg" aria-hidden="true">' +
    '<circle cx="4" cy="3.5" r="1.5" stroke="currentColor" stroke-width="1.25"></circle>' +
    '<circle cx="4" cy="12.5" r="1.5" stroke="currentColor" stroke-width="1.25"></circle>' +
    '<circle cx="12" cy="8" r="1.5" stroke="currentColor" stroke-width="1.25"></circle>' +
    '<path d="M4 5v6M4 8h5.2a2.3 2.3 0 0 0 2.3-2.3V6.5" stroke="currentColor" stroke-width="1.25" stroke-linecap="round"></path>' +
  '</svg>';

function createForkButton(messageId) {
  const btn = document.createElement('button');
  btn.type = 'button';
  btn.className = 'message-action-btn';
  btn.setAttribute('aria-label', t('fork') || 'Fork');
  btn.innerHTML = forkIconSvg;
  btn.addEventListener('click', function (e) {
    e.preventDefault();
    e.stopPropagation();
    post({ type: 'forkChat', messageId: messageId });
  });
  return btn;
}

const downloadIconSvg =
  '<svg width="16" height="16" viewBox="0 0 16 16" fill="none" xmlns="http://www.w3.org/2000/svg" aria-hidden="true">' +
    '<path d="M8 2.5v7M5.5 7.5 8 10l2.5-2.5" stroke="currentColor" stroke-width="1.25" stroke-linecap="round" stroke-linejoin="round"></path>' +
    '<path d="M3 12.5h10" stroke="currentColor" stroke-width="1.25" stroke-linecap="round"></path>' +
  '</svg>';

function ensureDownloadButton(row) {
  if (!row || !row.classList.contains('assistant-row')) return;
  const actions = row.querySelector('.message-actions');
  if (!actions || actions.querySelector('[data-download]')) return;
  actions.appendChild(createDownloadButton(row.dataset.messageId || ''));
}

function createDownloadButton(messageId) {
  const wrap = document.createElement('span');
  wrap.className = 'message-download';
  const btn = document.createElement('button');
  btn.type = 'button';
  btn.className = 'message-action-btn';
  btn.dataset.download = '1';
  btn.setAttribute('aria-label', t('download') || '下载');
  btn.setAttribute('aria-expanded', 'false');
  btn.innerHTML = downloadIconSvg;
  const menu = document.createElement('div');
  menu.className = 'message-download-menu';
  menu.hidden = true;
  menu.appendChild(createDownloadItem(t('downloadMarkdown') || 'Markdown', 'markdown'));
  menu.appendChild(createDownloadItem(t('downloadWord') || 'Word', 'docx'));
  btn.addEventListener('click', function (e) {
    e.preventDefault();
    e.stopPropagation();
    const open = menu.hidden;
    closeDownloadMenus();
    if (!open) return;
    positionDownloadMenu(btn, menu);
    btn.setAttribute('aria-expanded', 'true');
  });
  menu.addEventListener('click', function (e) {
    const item = e.target.closest('[data-format]');
    if (!item || !messageId) return;
    e.preventDefault();
    e.stopPropagation();
    menu.hidden = true;
    btn.setAttribute('aria-expanded', 'false');
    post({ type: 'downloadReport', messageId: messageId, format: item.getAttribute('data-format') });
  });
  wrap.appendChild(btn);
  wrap.appendChild(menu);
  return wrap;
}

function createDownloadItem(label, format) {
  const item = document.createElement('button');
  item.type = 'button';
  item.className = 'message-download-item';
  item.dataset.format = format;
  item.textContent = label;
  return item;
}

function closeDownloadMenus() {
  document.querySelectorAll('.message-download-menu').forEach(function (menu) {
    menu.hidden = true;
    const btn = menu.parentNode && menu.parentNode.querySelector('[data-download]');
    if (btn) btn.setAttribute('aria-expanded', 'false');
  });
}

function positionDownloadMenu(btn, menu) {
  menu.style.left = '-9999px';
  menu.style.top = '0px';
  menu.hidden = false;
  const rect = btn.getBoundingClientRect();
  const menuRect = menu.getBoundingClientRect();
  let top = rect.bottom + 4;
  if (top + menuRect.height > window.innerHeight - 8) {
    top = Math.max(8, rect.top - menuRect.height - 4);
  }
  let left = rect.left;
  if (left + menuRect.width > window.innerWidth - 8) {
    left = Math.max(8, window.innerWidth - menuRect.width - 8);
  }
  menu.style.left = left + 'px';
  menu.style.top = top + 'px';
}

document.addEventListener('click', closeDownloadMenus);
const chatScroll = document.getElementById('chat-scroll');
if (chatScroll) chatScroll.addEventListener('scroll', closeDownloadMenus, { passive: true });

function createCopyButton(onCopy) {
  const btn = document.createElement('button');
  btn.type = 'button';
  btn.className = 'message-action-btn';
  btn.setAttribute('aria-label', t('copy'));
  btn.innerHTML = copyIconSvg;
  btn.addEventListener('click', function (e) {
    e.preventDefault();
    e.stopPropagation();
    onCopy(btn);
  });
  return btn;
}

function copyMessageText(text, button) {
  if (!text) return;
  post({ type: 'copy', text: text });
  if (!button) return;
  button.classList.add('copied');
  button.setAttribute('aria-label', t('copied'));
  setTimeout(function () {
    button.classList.remove('copied');
    button.setAttribute('aria-label', t('copy'));
  }, 1600);
}

function resolveRowCopyText(row) {
  if (!row) return '';
  if (row.dataset.copyText) return row.dataset.copyText;
  const userText = row.querySelector('.user-text');
  if (userText) return userText.textContent || '';
  const content = row.querySelector('.message-content');
  return content ? (content.innerText || '') : '';
}

function updateCopyText(row, text) {
  if (!row) return;
  row.dataset.copyText = text == null ? '' : String(text);
}

// ---- Read aloud (TTS) -------------------------------------------------------
// Audio is synthesized and played by the desktop process, so this side only owns the button state
// machine; C# answers with ttsState commands (loading / playing / ended / error).

/**
 * Strips Markdown syntax so the synthesizer reads prose rather than punctuation. Code is dropped
 * entirely: reading source aloud is never what the user wants.
 */
function toSpeakableText(markdown) {
  if (!markdown) return '';
  let text = String(markdown);

  // Fenced code blocks: keep nothing, they are not prose.
  text = text.replace(/```[\s\S]*?```/g, ' ');
  text = text.replace(/~~~[\s\S]*?~~~/g, ' ');
  // Inline code: keep the content, drop the backticks.
  text = text.replace(/`([^`]*)`/g, '$1');
  // Images: drop entirely; links: keep the label text.
  text = text.replace(/!\[[^\]]*\]\([^)]*\)/g, ' ');
  text = text.replace(/\[([^\]]*)\]\([^)]*\)/g, '$1');
  // Headings, blockquotes, list markers, emphasis.
  text = text.replace(/^\s{0,3}#{1,6}\s+/gm, '');
  text = text.replace(/^\s{0,3}>\s?/gm, '');
  text = text.replace(/^\s{0,3}[-*+]\s+/gm, '');
  text = text.replace(/^\s{0,3}\d+\.\s+/gm, '');
  text = text.replace(/(\*\*|__)(.*?)\1/g, '$2');
  text = text.replace(/(\*|_)(.*?)\1/g, '$2');
  text = text.replace(/~~(.*?)~~/g, '$1');
  // Horizontal rules and remaining table pipes.
  text = text.replace(/^\s{0,3}([-*_])\s*(\1\s*){2,}$/gm, ' ');
  text = text.replace(/^\s*\|.*\|\s*$/gm, ' ');
  // Collapse whitespace so the synthesizer does not receive long runs of blanks.
  return text.replace(/[ \t]+/g, ' ').replace(/\n{2,}/g, '\n').trim();
}

const playIconSvg =
  '<svg width="16" height="16" viewBox="0 0 16 16" fill="none" xmlns="http://www.w3.org/2000/svg" aria-hidden="true">' +
    '<path d="M5.5 3.6v8.8a.6.6 0 0 0 .92.5l6.9-4.4a.6.6 0 0 0 0-1L6.42 3.1a.6.6 0 0 0-.92.5Z" fill="currentColor"></path>' +
  '</svg>';

const stopIconSvg =
  '<svg width="16" height="16" viewBox="0 0 16 16" fill="none" xmlns="http://www.w3.org/2000/svg" aria-hidden="true">' +
    '<rect x="4" y="4" width="8" height="8" rx="1.5" fill="currentColor"></rect>' +
  '</svg>';

function ttsEnabled() {
  return !!(window.__chatTts && window.__chatTts.enabled);
}

function setPlayButtonState(button, buttonState) {
  if (!button) return;
  button.dataset.ttsState = buttonState;
  button.classList.toggle('playing', buttonState === 'loading' || buttonState === 'playing');
  button.classList.toggle('tts-error', buttonState === 'error');
  button.innerHTML = buttonState === 'loading' || buttonState === 'playing' ? stopIconSvg : playIconSvg;
  button.setAttribute('aria-label', buttonState === 'loading' || buttonState === 'playing' ? t('stop') : t('play'));
}

function createPlayButton(row) {
  const btn = document.createElement('button');
  btn.type = 'button';
  btn.className = 'message-action-btn';
  btn.addEventListener('click', function (e) {
    e.preventDefault();
    e.stopPropagation();
    const current = btn.dataset.ttsState || 'idle';
    if (current === 'loading' || current === 'playing') {
      post({ type: 'stopAudio', messageId: row.dataset.messageId || '' });
      setPlayButtonState(btn, 'idle');
      return;
    }

    const text = toSpeakableText(resolveRowCopyText(row));
    if (!text) return;
    resetOtherPlayButtons(row);
    setPlayButtonState(btn, 'loading');
    post({ type: 'playAudio', messageId: row.dataset.messageId || '', text: text });
  });
  setPlayButtonState(btn, 'idle');
  return btn;
}

/**
 * Only one message can be read at a time, so starting a new one must visually reset the others
 * instead of waiting for C#'s stop confirmation.
 */
function resetOtherPlayButtons(exceptRow) {
  document.querySelectorAll('.message-row').forEach(function (row) {
    if (row === exceptRow) return;
    const button = row.querySelector('.message-action-btn[data-tts-state]');
    if (button && button.dataset.ttsState !== 'idle') {
      setPlayButtonState(button, 'idle');
    }
  });
}

function findPlayButton(messageId) {
  if (!messageId) return null;
  const row = document.querySelector(
    '.message-row[data-message-id="' + cssEscape(messageId) + '"]');
  return row ? row.querySelector('.message-action-btn[data-tts-state]') : null;
}

/**
 * Applies a ttsState command from C#. `ended` and `error` both return the button to idle; an error
 * also surfaces the message, since a silent failure would look like a broken button.
 */
function applyTtsState(command) {
  const button = findPlayButton(command.messageId);
  if (!button) return;

  const nextState = command.state === 'loading' || command.state === 'playing'
    ? command.state
    : 'idle';
  if (nextState === 'loading' || nextState === 'playing') {
    resetOtherPlayButtons(button.closest('.message-row'));
  }

  setPlayButtonState(button, nextState);
  if (command.state === 'error') {
    const message = command.error ? t('ttsFailed').replace('{0}', command.error) : t('ttsFailed');
    button.title = message;
    button.classList.add('tts-error');
  } else {
    button.title = '';
  }
}

/** Rebuilds buttons after the enabled flag changes (settings save) without reloading the page. */
function applyChatTtsConfig() {
  document.querySelectorAll('.message-row').forEach(function (row) {
    const existing = row.querySelector('.message-action-btn[data-tts-state]');
    const isAssistant = row.classList.contains('assistant-row');
    if (ttsEnabled() && isAssistant && !existing) {
      const actions = row.querySelector('.message-actions');
      if (actions) actions.appendChild(createPlayButton(row));
      return;
    }

    if (!ttsEnabled() && existing) {
      existing.remove();
    }
  });
}

function feedbackEnabled() {
  return !!(window.__chatFeedback && window.__chatFeedback.enabled);
}

function applyChatFeedbackConfig() {
  document.querySelectorAll('.message-row.assistant-row').forEach(function (row) {
    const existing = row.querySelector('.message-action-btn[data-feedback]');
    const actions = row.querySelector('.message-actions');
    if (!actions) return;
    if (feedbackEnabled() && !existing && row.dataset.messageId) {
      const buttons = createFeedbackButtons(row.dataset.messageId);
      buttons.forEach(function (btn) { actions.appendChild(btn); });
      return;
    }
    if (!feedbackEnabled() && existing) {
      row.querySelectorAll('.message-action-btn[data-feedback]').forEach(function (btn) {
        btn.remove();
      });
    }
  });
}

function createFeedbackButtons(messageId) {
  const i18n = window.__chatI18n || {};
  return [
    createFeedbackButton(messageId, 'up', i18n.feedbackUp || 'Helpful', '👍'),
    createFeedbackButton(messageId, 'down', i18n.feedbackDown || 'Not helpful', '👎')
  ];
}

function createFeedbackButton(messageId, rating, label, glyph) {
  const button = document.createElement('button');
  button.type = 'button';
  button.className = 'message-action-btn';
  button.setAttribute('data-feedback', rating);
  button.title = label;
  button.setAttribute('aria-label', label);
  button.textContent = glyph;
  button.addEventListener('click', function (event) {
    event.preventDefault();
    event.stopPropagation();
    post({ type: 'messageFeedback', messageId: messageId, rating: rating });
    button.classList.add('feedback-sent');
    const sibling = button.parentElement
      && button.parentElement.querySelector('.message-action-btn[data-feedback]:not([data-feedback="' + rating + '"])');
    if (sibling) sibling.classList.remove('feedback-sent');
  });
  return button;
}

function createMessageActions(row) {
  const actions = document.createElement('div');
  actions.className = 'message-actions';
  if (row.classList.contains('user') && row.dataset.messageId) {
    actions.appendChild(createForkButton(row.dataset.messageId));
  }
  actions.appendChild(createCopyButton(function (button) {
    copyMessageText(resolveRowCopyText(row), button);
  }));
  // Read aloud is assistant-only; user messages have nothing to speak.
  if (ttsEnabled() && row.classList.contains('assistant-row')) {
    actions.appendChild(createPlayButton(row));
  }
  if (feedbackEnabled() && row.classList.contains('assistant-row') && row.dataset.messageId) {
    createFeedbackButtons(row.dataset.messageId).forEach(function (btn) {
      actions.appendChild(btn);
    });
  }
  return actions;
}

function getChatScroller() {
  return document.getElementById('chat-scroll');
}

function getMessageRoot() {
  return state.batchTarget || document.getElementById('messages');
}

/**
 * Mirror of C# TimelineOrderPolicy. Both sides compute the same number for the same entry, so a
 * live bubble and its replayed twin land in the identical slot. Keep these constants in sync with
 * src/Athlon.Agent.App/Services/TimelineOrderPolicy.cs.
 */
var SEQ_TURN_BAND = 1000000;
var SEQ_USER = 0;
var SEQ_CONTENT = 2000;
var SEQ_FILES = 800000;
var SEQ_COMPACTION = 900000;
/**
 * Gap left for an older page when it is prepended. Older pages are shifted below the current
 * minimum by this much (plus their own span), which is far wider than any real turn band.
 */
var SEQ_PAGE_GAP = 1000000;

function seqForTurn(turnIndex, offset) {
  return Math.max(0, turnIndex) * SEQ_TURN_BAND + offset;
}

/**
 * Advances the live cursor to a new turn. Called when a user message opens a turn; replay never
 * calls this because its events already carry explicit seqs.
 */
function beginLiveTurn() {
  if (state.liveTurnStarted) state.liveTurn += 1;
  state.liveTurnStarted = true;
  state.liveContentOrdinal = 0;
  return state.liveTurn;
}

/**
 * Re-anchors the live cursor after a replay so live events that follow continue the numbering the
 * replay used. Without this, a mid-turn reload would place the next live card in the wrong turn
 * band and stack a duplicate beside the replayed one.
 */
function syncLiveCursorFromSeq(maxSeq) {
  if (typeof maxSeq !== 'number' || !isFinite(maxSeq) || maxSeq < 0) return;
  state.liveTurn = Math.floor(maxSeq / SEQ_TURN_BAND);
  state.liveTurnStarted = true;
  var withinContent = maxSeq - seqForTurn(state.liveTurn, SEQ_CONTENT);
  state.liveContentOrdinal = withinContent >= 0 ? withinContent + 1 : 0;
}

/** Next content slot (tool card / assistant reply) inside the current live turn. */
function nextLiveContentSeq() {
  return seqForTurn(state.liveTurn, SEQ_CONTENT + (state.liveContentOrdinal++));
}

/**
 * Places (or moves) a row so that #messages is always ascending by data-seq. This is the only
 * positioning decision in the timeline: no "insert after the last user row", no scanning for a
 * previous card to adopt. A missing seq keeps the node appended, which is what the tests and the
 * shell's inline replay rely on when they feed events without ordering metadata.
 */
function insertBySeq(row, seq) {
  var root = getMessageRoot();
  if (!root || !row) return;
  if (seq === undefined || seq === null || isNaN(seq)) {
    if (row.parentNode !== root) root.appendChild(row);
    return;
  }

  row.setAttribute('data-seq', String(seq));
  var inRoot = row.parentNode === root;

  // Fast path: a new node whose seq is at or past the last child appends in O(1). Replay and the
  // live stream both emit ascending seqs, so this is the hot path and keeps a full replay linear.
  var last = root.lastElementChild;
  if (!inRoot && (!last || Number(last.getAttribute('data-seq')) <= seq)) {
    root.appendChild(row);
    return;
  }

  // Fast path: already in place relative to its immediate neighbours.
  var previous = row.previousElementSibling;
  var next = row.nextElementSibling;
  if (inRoot
      && (!previous || Number(previous.getAttribute('data-seq')) <= seq)
      && (!next || Number(next.getAttribute('data-seq')) >= seq)) {
    return;
  }

  var children = root.children;
  var anchor = null;
  var found = false;
  for (var i = children.length - 1; i >= 0; i--) {
    var candidate = children[i];
    if (candidate === row) continue;
    var candidateSeq = Number(candidate.getAttribute('data-seq'));
    if (isNaN(candidateSeq) || candidateSeq <= seq) {
      anchor = candidate.nextElementSibling;
      found = true;
      break;
    }
  }

  // Every existing child sorts after this one: it belongs at the front.
  if (!found) anchor = children.length > 0 ? children[0] : null;

  if (anchor === row) return;
  root.insertBefore(row, anchor);
}

/**
 * Registers a timeline entry and inserts it at its seq. Returns the existing element when the key
 * is already present so callers can update content in place without reordering the timeline.
 */
function registerEntry(key, row, seq) {
  var normalized = key || '';
  var existing = normalized ? state.entries.get(normalized) : null;
  if (existing && existing.el && existing.el !== row) {
    return existing;
  }

  if (normalized) {
    state.entries.set(normalized, { el: row, seq: seq });
  }

  insertBySeq(row, seq);
  return null;
}

/** The row currently registered for a key, if any. */
function getEntryRow(key) {
  if (!key) return null;
  var record = state.entries.get(key);
  return record ? record.el : null;
}

/** Removes a keyed entry and its row from the timeline. */
function removeEntry(key) {
  if (!key) return false;
  var record = state.entries.get(key);
  if (!record) return false;
  state.entries.delete(key);
  if (record.el && record.el.parentNode) record.el.parentNode.removeChild(record.el);
  return true;
}

/**
 * Resolves the seq an event should be placed at. Replay and the C# live dispatcher always send an
 * explicit seq; a missing seq falls back to the JSON key order the shell test fixtures use.
 */
function resolveEventSeq(event, fallbackOffset) {
  if (event && typeof event.seq === 'number' && isFinite(event.seq)) return event.seq;
  if (fallbackOffset === undefined) return undefined;
  return seqForTurn(state.liveTurn, fallbackOffset);
}

function isNearBottom() {
  const scroller = getChatScroller();
  return !scroller || scroller.scrollHeight - scroller.scrollTop - scroller.clientHeight <= 80;
}

function hasActiveSelection() {
  const selection = window.getSelection && window.getSelection();
  return !!selection && !selection.isCollapsed && String(selection).length > 0;
}

function scrollToBottom(force) {
  // While a replay is restoring a saved position, suppress auto-scroll so the restore wins.
  if (state.pendingRestoreTop !== null) return;
  // Keep the force intention across batches: a later non-force call must not drop it,
  // and a force call must win past autoScrollEnabled / active selection.
  if (!force && !state.scrollForcePending && (!state.autoScrollEnabled || hasActiveSelection())) return;
  if (force) state.scrollForcePending = true;
  if (state.batching || state.scrollFrame) return;
  state.scrollFrame = requestAnimationFrame(function () {
    state.scrollFrame = 0;
    const shouldForce = state.scrollForcePending;
    state.scrollForcePending = false;
    const scroller = getChatScroller();
    if (state.batching) {
      // Batch in progress: preserve the force intention for the next endBatch.
      if (shouldForce) state.scrollForcePending = true;
      return;
    }
    if (!scroller
        || (!shouldForce && (!state.autoScrollEnabled || hasActiveSelection()))) {
      state.lastScrollHeight = undefined;
      return;
    }
    const newHeight = scroller.scrollHeight;
    // During streaming the height grows by a little each token. Reading scrollHeight
    // forces a layout; guard that we only write scrollTop when the content actually
    // grew by more than a small threshold while already pinned to the bottom. This
    // avoids re-laying-out the whole timeline on every streamed token. On failure the
    // original semantics (always snap to bottom) are preserved.
    if (!shouldForce && state.lastScrollHeight !== undefined) {
      const grew = newHeight - state.lastScrollHeight;
      if (grew > 0 && grew < SCROLL_MERGE_THRESHOLD && isNearBottom()) {
        state.lastScrollHeight = newHeight;
        return;
      }
    }
    pinScroller(scroller, newHeight);
  });
}

function pinScroller(scroller, height) {
  state.applyingPin = true;
  scroller.scrollTop = height;
  state.lastScrollHeight = scroller.scrollHeight;
  state.lastPinnedTop = scroller.scrollTop;
  if (state.pinClearFrame) cancelAnimationFrame(state.pinClearFrame);
  // If the position did not change, no scroll event arrives to clear the flag.
  state.pinClearFrame = requestAnimationFrame(function () {
    state.pinClearFrame = 0;
    state.applyingPin = false;
  });
}

function noteUserScroll(scroller) {
  if (state.applyingPin) {
    state.applyingPin = false;
    if (state.pinClearFrame) {
      cancelAnimationFrame(state.pinClearFrame);
      state.pinClearFrame = 0;
    }
    return;
  }
  var top = scroller.scrollTop;
  var movedUp = state.lastPinnedTop !== undefined && top < state.lastPinnedTop - 1;
  state.lastPinnedTop = top;
  if (movedUp) state.autoScrollEnabled = false;
  else if (isNearBottom()) state.autoScrollEnabled = true;
}

function bindPinController() {
  var scroller = getChatScroller();
  var root = document.getElementById('messages');
  if (!scroller) return;
  state.lastPinnedTop = scroller.scrollTop;
  scroller.addEventListener('scroll', function () {
    noteUserScroll(scroller);
    if (typeof maybeLoadOlderOnScroll === 'function') maybeLoadOlderOnScroll();
  }, { passive: true });
  scroller.addEventListener('wheel', function (e) {
    if (e.deltaY < 0) state.autoScrollEnabled = false;
  }, { passive: true });
  scroller.addEventListener('touchmove', function () {
    if (!isNearBottom()) state.autoScrollEnabled = false;
  }, { passive: true });
  document.addEventListener('selectionchange', function () {
    if (hasActiveSelection()) state.autoScrollEnabled = false;
    else if (isNearBottom()) state.autoScrollEnabled = true;
  });
  if (!root || typeof ResizeObserver !== 'function') return;
  var frame = 0;
  var observer = new ResizeObserver(function () {
    if (state.pendingRestoreTop !== null || !state.autoScrollEnabled || hasActiveSelection()) return;
    if (frame) return;
    frame = requestAnimationFrame(function () {
      frame = 0;
      if (state.pendingRestoreTop !== null || !state.autoScrollEnabled || hasActiveSelection()) return;
      var current = getChatScroller();
      if (!current) return;
      if (isNearBottom() && current.scrollHeight - (state.lastScrollHeight || 0) < SCROLL_MERGE_THRESHOLD) {
        state.lastScrollHeight = current.scrollHeight;
        return;
      }
      pinScroller(current, current.scrollHeight);
    });
  });
  observer.observe(root);
}

/** Remembers a session's current scroll position before switching away from it. */
function saveScroll(sessionId) {
  if (!sessionId) return;
  const scroller = getChatScroller();
  if (!scroller) return;
  state.scrollBySession[sessionId] = scroller.scrollTop;
}

/** Restores a session's saved scroll position; a session with nothing saved is left untouched. */
function restoreScroll(sessionId) {
  const scroller = getChatScroller();
  if (!scroller) return;
  const saved = sessionId ? state.scrollBySession[sessionId] : undefined;
  if (typeof saved === 'number') {
    const maxTop = Math.max(0, scroller.scrollHeight - scroller.clientHeight);
    state.applyingPin = true;
    scroller.scrollTop = Math.min(saved, maxTop);
    state.lastPinnedTop = scroller.scrollTop;
  }
  state.autoScrollEnabled = isNearBottom();
}

/**
 * Called when the first replay batch for a session arrives: stash the outgoing session's scroll
 * and arm a restore for the incoming one. A cold session arms null, so the normal scroll-to-bottom
 * still runs and the timeline opens at the latest turn.
 */
function beginReplayScroll(sessionId) {
  if (sessionId) {
    if (state.currentSessionId && state.currentSessionId !== sessionId) {
      saveScroll(state.currentSessionId);
    }
    state.currentSessionId = sessionId;
  }
  const saved = sessionId ? state.scrollBySession[sessionId] : undefined;
  state.pendingRestoreTop = (typeof saved === 'number') ? saved : null;
}

/**
 * Per-session DOM snapshots.
 *
 * A snapshot keeps a session's rendered rows in a detached container plus the session-scoped part
 * of `state`, so switching back moves the existing nodes into #messages instead of rebuilding the
 * timeline (no Markdown / highlight / Mermaid work, node identity and listeners preserved).
 *
 * This is deliberately conservative: C# sends the content revision it expects, and a snapshot is
 * restored only when its revision matches, so any content change misses and the caller falls back
 * to the normal full replay. Rows are only ever moved out of #messages when switching *away*, so a
 * displayed session is never emptied.
 */
var SESSION_SNAPSHOT_LIMIT = 4;
var sessionSnapshots = new Map();

/** Session-scoped pieces of `state`, swapped in and out with a snapshot. */
var SESSION_SCOPED_KEYS = [
  'entries',
  'toolCalls',
  'liveTurn',
  'liveTurnStarted',
  'liveContentOrdinal',
  'assistantStarted',
  'reasoningStarted',
  'reasoningStartAt',
  'reasoningFinalizedMs',
  'currentAssistantEl',
  'currentReasoningEl',
  'hasOlderMessages',
  'lastScrollHeight'
];

function captureSessionState() {
  var captured = {};
  for (var i = 0; i < SESSION_SCOPED_KEYS.length; i++) {
    captured[SESSION_SCOPED_KEYS[i]] = state[SESSION_SCOPED_KEYS[i]];
  }
  return captured;
}

function applySessionState(captured) {
  if (!captured) return;
  for (var i = 0; i < SESSION_SCOPED_KEYS.length; i++) {
    var key = SESSION_SCOPED_KEYS[i];
    if (Object.prototype.hasOwnProperty.call(captured, key)) state[key] = captured[key];
  }
}

/** True when a restorable snapshot exists and its revision matches the one C# expects. */
function hasSessionSnapshot(sessionId, revision) {
  var entry = sessionId ? sessionSnapshots.get(sessionId) : null;
  if (!entry || !entry.revision) return false;
  if (revision && revision !== entry.revision) return false;
  return true;
}

/** Moves the currently mounted rows into a session's snapshot and records its scroll + state. */
function saveSessionSnapshot(sessionId, revision) {
  if (!sessionId) return null;
  var root = document.getElementById('messages');
  if (!root) return null;
  var entry = sessionSnapshots.get(sessionId) || { container: document.createElement('div') };
  while (root.firstChild) {
    entry.container.appendChild(root.firstChild);
  }
  if (!entry.container.firstChild) {
    sessionSnapshots.delete(sessionId);
    return null;
  }
  var scroller = getChatScroller();
  entry.scrollTop = scroller ? scroller.scrollTop : 0;
  entry.state = captureSessionState();
  entry.revision = revision || state.renderedRevision || null;
  // Re-insert so the least recently used session is the one evicted first.
  sessionSnapshots.delete(sessionId);
  sessionSnapshots.set(sessionId, entry);
  while (sessionSnapshots.size > SESSION_SNAPSHOT_LIMIT) {
    var oldest = sessionSnapshots.keys().next().value;
    sessionSnapshots.delete(oldest);
  }
  return entry;
}

/** Moves a saved snapshot back into #messages. False when nothing was (or may be) restored. */
function restoreSessionSnapshot(sessionId, revision) {
  if (!hasSessionSnapshot(sessionId, revision)) return false;
  var entry = sessionSnapshots.get(sessionId);
  var root = document.getElementById('messages');
  if (!root) return false;
  while (root.firstChild) {
    root.removeChild(root.firstChild);
  }
  var fragment = document.createDocumentFragment();
  while (entry.container.firstChild) {
    fragment.appendChild(entry.container.firstChild);
  }
  root.appendChild(fragment);
  applySessionState(entry.state);
  // Restored nodes kept their enhanced state, so only the lazy highlighter observer is re-armed;
  // enhanceCodeBlocks / renderMermaidBlocks are deliberately NOT re-run on this path.
  if (codeObserver) {
    var codes = root.querySelectorAll('pre > code');
    for (var i = 0; i < codes.length; i++) {
      if (!codes[i].dataset.hljsDone) codeObserver.observe(codes[i]);
    }
  }
  var scroller = getChatScroller();
  if (scroller) {
    var maxTop = Math.max(0, scroller.scrollHeight - scroller.clientHeight);
    state.applyingPin = true;
    scroller.scrollTop = Math.min(entry.scrollTop, maxTop);
    state.lastPinnedTop = scroller.scrollTop;
  }
  state.autoScrollEnabled = isNearBottom();
  updateEmptyStateVisibility();
  return true;
}

/**
 * Stashes the outgoing session and restores the incoming one when it is a revision match.
 * Returns true when the swap happened; false means the caller must run a full replay.
 */
function switchSessionSnapshot(sessionId, revision) {
  if (!sessionId) return false;
  if (state.currentSessionId && state.currentSessionId !== sessionId) {
    saveSessionSnapshot(state.currentSessionId);
  }
  if (!restoreSessionSnapshot(sessionId, revision)) {
    return false;
  }
  state.currentSessionId = sessionId;
  state.pendingRestoreTop = null;
  return true;
}

/** Drops a session's snapshot (content changed, session closed, or a replay rebuilt the DOM). */
function invalidateSessionSnapshot(sessionId) {
  if (sessionId) {
    sessionSnapshots.delete(sessionId);
  } else {
    sessionSnapshots.clear();
  }
}

function updateEmptyStateVisibility() {
  if (state.batching) return;
  const emptyState = document.getElementById('empty-state');
  const root = document.getElementById('messages');
  if (!emptyState || !root) return;
  emptyState.style.display = root.children.length === 0 ? 'flex' : 'none';
}

function findAssistantBubbleRow(messageId) {
  if (!messageId) return null;
  const selector = '.message-row.assistant-row[data-message-id="' + cssEscape(messageId) + '"]';
  // Prefer the active batch root (DocumentFragment during prepend/append) — nodes there
  // are not queryable via document until attached.
  const root = getMessageRoot();
  if (root && root.querySelector) {
    const inRoot = root.querySelector(selector);
    if (inRoot) return inRoot;
  }
  return document.querySelector(selector);
}

function enhanceTeamTraceBubbles(root) {
  if (!root || !root.querySelectorAll) return;
  root.querySelectorAll('a[href^="athlon://team-trace"]').forEach(function (anchor) {
    if (anchor.dataset.traceBubble === '1') return;
    anchor.dataset.traceBubble = '1';
    anchor.classList.add('team-trace-bubble');
    if (!anchor.textContent || !String(anchor.textContent).trim()) {
      anchor.textContent = t('teamsTraceOpen') || 'Expand Trace';
    }
    var parent = anchor.parentElement;
    if (parent
      && parent.tagName === 'P'
      && parent.childNodes.length === 1
      && parent.parentElement) {
      parent.replaceWith(anchor);
    }

    var host = anchor.closest('.message-content') || anchor.closest('.md-root') || anchor.parentElement;
    if (!host || host.dataset.traceCard === '1') return;
    // Promote live Trace preview bubbles (marker or Teams heading) into a clickable card.
    // Final summary bubbles keep a compact CTA only.
    var hasPreviewMarker = false;
    for (var i = 0; i < host.childNodes.length; i++) {
      var node = host.childNodes[i];
      if (node.nodeType === 8 && node.nodeValue && node.nodeValue.indexOf('athlon-team-trace:') >= 0) {
        hasPreviewMarker = true;
        break;
      }
    }
    var heading = host.querySelector('h1, h2, h3, h4');
    var headingText = heading && heading.textContent ? String(heading.textContent).trim() : '';
    var looksLikePreview = hasPreviewMarker
      || host.innerHTML.indexOf('athlon-team-trace:') >= 0
      || /^Teams\s*·/.test(headingText);
    if (!looksLikePreview) return;

    host.dataset.traceCard = '1';
    host.classList.add('team-trace-card');
    var statusText = '';
    var strong = host.querySelector('strong, b');
    if (strong && strong.textContent) statusText = String(strong.textContent).trim().toLowerCase();
    if (statusText.indexOf('running') >= 0) host.classList.add('is-running');
    else if (statusText.indexOf('fail') >= 0 || statusText.indexOf('cancel') >= 0) host.classList.add('is-failed');
    else if (statusText.indexOf('succeed') >= 0 || statusText.indexOf('completed') >= 0) host.classList.add('is-done');
    else if (statusText.indexOf('await') >= 0) host.classList.add('is-waiting');

    host.addEventListener('click', function (event) {
      var target = event.target;
      if (target && target.closest && target.closest('a')) return;
      event.preventDefault();
      if (typeof anchor.click === 'function') anchor.click();
      else window.location.href = anchor.getAttribute('href');
    });
  });
}

/** Soft visual-line width for long runs without newlines (CJK-friendly character count). */
var STREAM_SOFT_LINE_CHARS = 96;
var STREAM_MD_CROSSFADE_MS = 200;

function prefersReducedStreamMotion() {
  try {
    return !!(window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches);
  } catch (e) {
    return false;
  }
}

/** Split accumulated stream text into complete lines + optional trailing pending fragment. */
function splitStreamVisualLines(text) {
  var raw = text == null ? '' : String(text);
  var soft = STREAM_SOFT_LINE_CHARS;
  var complete = [];
  var pending = '';
  var parts = raw.split('\n');
  for (var i = 0; i < parts.length; i++) {
    var chunk = parts[i];
    var isLast = i === parts.length - 1;
    // Soft-wrap overlong segments so a single fence/paragraph still reveals progressively.
    while (chunk.length > soft) {
      complete.push(chunk.slice(0, soft));
      chunk = chunk.slice(soft);
    }
    if (isLast) {
      pending = chunk;
    } else {
      complete.push(chunk);
    }
  }
  return { complete: complete, pending: pending };
}

function ensureStreamLinesHost(contentNode) {
  if (!contentNode) return null;
  var host = contentNode.querySelector('.stream-lines');
  if (host) return host;
  contentNode.innerHTML = '';
  delete contentNode.dataset.mdHtml;
  contentNode.classList.add('md-root');
  host = document.createElement('div');
  host.className = 'stream-lines';
  contentNode.appendChild(host);
  contentNode.dataset.streamActive = '1';
  delete contentNode.dataset.streamDone;
  return host;
}

/**
 * Live streaming body: reveal complete lines with blur-fade; keep the trailing fragment pending.
 * Finalize still swaps to Markdown via applyAssistantHtml(streaming: false).
 */
function applyAssistantStreamText(messageId, text, createIfMissing, seq) {
  var row = findAssistantBubbleRow(messageId);
  // JSON null must not win over nextLiveContentSeq — otherwise the bubble has no data-seq and
  // later activity/files cards with real seqs can sort after it.
  var placeSeq = (typeof seq === 'number' && isFinite(seq)) ? seq : undefined;
  if (!row && createIfMissing) {
    row = createAssistantRow(messageId);
    registerEntry('msg:' + messageId, row, placeSeq === undefined ? nextLiveContentSeq() : placeSeq);
    state.assistantStarted[messageId] = true;
    state.currentAssistantEl = row;
  } else if (row && placeSeq !== undefined) {
    insertBySeq(row, placeSeq);
  }
  if (!row) return;

  var contentNode = row.querySelector('.bubble > .message-content');
  if (!contentNode) return;
  // Late stream patches after finalize must not resurrect the line layer.
  if (contentNode.dataset.streamDone === '1') return;

  var host = ensureStreamLinesHost(contentNode);
  if (!host) return;

  var split = splitStreamVisualLines(text);
  var reduceMotion = prefersReducedStreamMotion();
  var pendingEl = host.querySelector('.stream-line.is-pending');
  var existingComplete = host.querySelectorAll('.stream-line:not(.is-pending)');
  var already = existingComplete.length;

  // Insert new complete lines *before* the pending blur fragment so the soft-focus tail
  // always stays at the bottom of the stream host.
  for (var i = already; i < split.complete.length; i++) {
    var line = document.createElement('div');
    line.className = 'stream-line' + (reduceMotion ? '' : ' stream-line-enter');
    line.textContent = split.complete[i];
    if (pendingEl) host.insertBefore(line, pendingEl);
    else host.appendChild(line);
  }

  // Drop surplus complete lines if the host sent a shorter snapshot (rare).
  var completeNodes = host.querySelectorAll('.stream-line:not(.is-pending)');
  while (completeNodes.length > split.complete.length) {
    host.removeChild(completeNodes[completeNodes.length - 1]);
    completeNodes = host.querySelectorAll('.stream-line:not(.is-pending)');
  }

  pendingEl = host.querySelector('.stream-line.is-pending');
  if (split.pending) {
    if (!pendingEl) {
      pendingEl = document.createElement('div');
      pendingEl.className = 'stream-line is-pending';
      host.appendChild(pendingEl);
    } else if (pendingEl.nextSibling) {
      // Keep the blur tail last even if an earlier path appended after it.
      host.appendChild(pendingEl);
    }
    if (pendingEl.textContent !== split.pending) {
      pendingEl.textContent = split.pending;
    }
  } else if (pendingEl) {
    host.removeChild(pendingEl);
  }

  state.assistantStarted[messageId] = true;
  state.currentAssistantEl = row;
  updateEmptyStateVisibility();
  scrollToBottom();
}

function applyMarkdownHtml(node, html, enhance) {
  if (!node) return;
  node.classList.add('md-root');
  var nextHtml = html || '';
  // Streaming patches often re-post the same accumulated HTML; skipping identical writes avoids
  // tearing down the bubble's child tree (and the layout it triggers) for no visible change.
  if (node.dataset.mdHtml === nextHtml) {
    if (enhance === false) return;
    // Same markup, but a finalize pass still needs highlight / Mermaid.
  } else {
    node.dataset.mdHtml = nextHtml;
    node.innerHTML = nextHtml;
  }
  if (enhance === false) return;
  enhanceTeamTraceBubbles(node);
  if (state.batching) {
    state.pendingEnhancementRoots.push(node);
  } else {
    enhanceCodeBlocksNow(node);
    scheduleMermaidRender(node);
  }
}

function enhanceStreamMarkdownRoot(node, enhance) {
  if (!node || enhance === false) return;
  enhanceTeamTraceBubbles(node);
  if (state.batching) state.pendingEnhancementRoots.push(node);
  else {
    enhanceCodeBlocksNow(node);
    scheduleMermaidRender(node);
  }
}

function crossfadeStreamLinesToMarkdown(contentNode, html, enhance) {
  if (!contentNode) return;
  var reduceMotion = prefersReducedStreamMotion();
  var nextHtml = html || '';
  // Idempotent: a second finalize must refresh the entering layer, not stack another copy.
  var existingMd = contentNode.querySelector('.stream-md-enter');
  if (existingMd) {
    contentNode.dataset.streamDone = '1';
    delete contentNode.dataset.streamActive;
    contentNode.dataset.mdHtml = nextHtml;
    existingMd.innerHTML = nextHtml;
    enhanceStreamMarkdownRoot(existingMd, enhance);
    return;
  }
  if (contentNode.dataset.streamDone === '1' && !contentNode.querySelector('.stream-lines')) {
    applyMarkdownHtml(contentNode, nextHtml, enhance !== false);
    return;
  }

  var lines = contentNode.querySelector('.stream-lines');
  contentNode.dataset.streamDone = '1';
  delete contentNode.dataset.streamActive;
  contentNode.dataset.mdHtml = nextHtml;

  if (!lines || reduceMotion) {
    contentNode.classList.remove('is-stream-crossfading');
    contentNode.innerHTML = nextHtml;
    contentNode.classList.add('md-root');
    enhanceStreamMarkdownRoot(contentNode, enhance);
    return;
  }

  // Overlay: lines fade out in-place while Markdown owns layout height — never stack two
  // full copies of the reply as sibling blocks (that reads as "duplicate output").
  contentNode.classList.add('is-stream-crossfading', 'md-root');
  var md = document.createElement('div');
  md.className = 'md-root stream-md-enter';
  md.innerHTML = nextHtml;
  lines.classList.add('stream-lines-exit');
  contentNode.appendChild(md);
  enhanceStreamMarkdownRoot(md, enhance);

  window.setTimeout(function () {
    if (!contentNode.isConnected) return;
    if (lines.parentNode === contentNode) contentNode.removeChild(lines);
    // Flatten: move md children into contentNode so selectors stay `.message-content`.
    while (md.firstChild) contentNode.insertBefore(md.firstChild, md);
    if (md.parentNode === contentNode) contentNode.removeChild(md);
    contentNode.classList.remove('is-stream-crossfading');
    contentNode.classList.add('md-root');
  }, STREAM_MD_CROSSFADE_MS);
}

function applyAssistantHtml(messageId, html, createIfMissing, streaming, responseDurationMs, seq) {
  let row = findAssistantBubbleRow(messageId);
  // Treat JSON null like "missing" so live finalize still claims a content slot.
  var placeSeq = (typeof seq === 'number' && isFinite(seq)) ? seq : undefined;
  if (!row && createIfMissing) {
    row = createAssistantRow(messageId);
    // A live assistant bubble claims the next content slot; a replayed one carries its seq so it
    // lands in the same place the streamed bubble occupied.
    registerEntry('msg:' + messageId, row, placeSeq === undefined ? nextLiveContentSeq() : placeSeq);
    state.assistantStarted[messageId] = true;
    state.currentAssistantEl = row;
  } else if (row && placeSeq !== undefined) {
    insertBySeq(row, placeSeq);
  }
  if (!row) return;
  // Query content on the row itself — do not re-query document (breaks DocumentFragment batches).
  var contentNode = row.querySelector('.bubble > .message-content');
  var nextHtml = html || '';
  var hasStreamLines = !!(contentNode && contentNode.querySelector('.stream-lines'));
  var midCrossfade = !!(contentNode && contentNode.querySelector('.stream-md-enter'));

  if (streaming === true) {
    // Legacy streaming HTML path (tests / old hosts): fall back to plain markdown patch.
    var sameHtml = !!(contentNode && contentNode.dataset.mdHtml === nextHtml);
    applyMarkdownHtml(contentNode, nextHtml, false);
    updateEmptyStateVisibility();
    if (!sameHtml) scrollToBottom();
    return;
  }

  // Finalize: crossfade once from the line layer; later STATIC_ASSISTANT_HTML is idempotent.
  if (hasStreamLines || midCrossfade) {
    crossfadeStreamLinesToMarkdown(contentNode, nextHtml, true);
  } else {
    applyMarkdownHtml(contentNode, nextHtml, true);
  }

  // The files-changed card take its own seq slot, so no reordering is needed here.
  setMessageMeta(row, formatResponseDuration(responseDurationMs));
  ensureDownloadButton(row);
  updateEmptyStateVisibility();
  scrollToBottom();
}

const codeObserver = typeof IntersectionObserver === 'function'
  ? new IntersectionObserver(function (entries, observer) {
      entries.forEach(function (entry) {
        if (!entry.isIntersecting) return;
        const code = entry.target;
        observer.unobserve(code);
        if (typeof hljs !== 'undefined' && !code.dataset.hljsDone) {
          try {
            hljs.highlightElement(code);
            code.dataset.hljsDone = '1';
          } catch (e) {}
        }
      });
    }, { root: document.getElementById('chat-scroll'), rootMargin: '200px 0px' })
  : null;

function enhanceOneCodeBlock(pre, index) {
  // Guard against stale nodes: a resetTimeline() between enqueue and flush detaches the
  // pre from the DOM, and a pre already wrapped in a .code-block must never be re-wrapped.
  if (!pre.isConnected || pre.closest('.code-block')) return;
  // Markdig marks a ```mermaid fence as <pre class="mermaid"> (no <code> child). It renders
  // through renderMermaidBlocks(), and a code-block header would fight the SVG.
  if (pre.classList && pre.classList.contains('mermaid')) return;
  const code = pre.querySelector('code');
  if (!code) return;

  const raw = code.textContent || '';
  const className = code.className || '';
  const match = className.match(/language-([\w#+-]+)/i);
  const language = match ? match[1] : t('code');

  if (String(language).toLowerCase() === 'mermaid') {
    // Diagrams render through renderMermaidBlocks(); a code-block header would fight the SVG.
    return;
  }

  const wrapper = document.createElement('div');
  wrapper.className = 'code-block';

  const header = document.createElement('div');
  header.className = 'code-block-header';

  const label = document.createElement('span');
  label.textContent = language;

  const actions = document.createElement('div');
  actions.className = 'code-block-actions';

  const langKey = (match ? match[1] : '').toLowerCase();
  if (langKey === 'html' || langKey === 'htm') {
    const previewBtn = document.createElement('button');
    previewBtn.type = 'button';
    previewBtn.className = 'code-btn';
    previewBtn.dataset.i18n = 'preview';
    previewBtn.textContent = t('preview');
    previewBtn.addEventListener('click', function () {
      post({ type: 'preview', html: raw });
    });
    actions.appendChild(previewBtn);
  }

  const copyBtn = document.createElement('button');
  copyBtn.type = 'button';
  copyBtn.className = 'code-btn';
  copyBtn.textContent = t('copy');
  copyBtn.addEventListener('click', function () {
    post({ type: 'copy', text: raw, blockId: String(index) });
    copyBtn.textContent = t('copied');
    copyBtn.classList.add('copied');
    setTimeout(function () {
      copyBtn.textContent = t('copy');
      copyBtn.classList.remove('copied');
    }, 1600);
  });
  actions.appendChild(copyBtn);

  header.appendChild(label);
  header.appendChild(actions);

  pre.parentNode.insertBefore(wrapper, pre);
  wrapper.appendChild(header);
  wrapper.appendChild(pre);
  if (codeObserver) {
    codeObserver.observe(code);
  } else if (typeof hljs !== 'undefined' && !code.dataset.hljsDone) {
    try {
      hljs.highlightElement(code);
      code.dataset.hljsDone = '1';
    } catch (e) {}
  }
}

function flushEnhanceQueue() {
  enhanceScheduled = false;
  const slice = pendingEnhanceQueue.splice(0, CODE_ENHANCE_BATCH_SIZE);
  for (let i = 0; i < slice.length; i++) {
    enhanceOneCodeBlock(slice[i].pre, slice[i].index);
  }
  if (pendingEnhanceQueue.length > 0) {
    scheduleEnhanceFlush();
  }
}

function scheduleEnhanceFlush() {
  if (enhanceScheduled) return;
  enhanceScheduled = true;
  if (typeof requestIdleCallback === 'function') {
    requestIdleCallback(function () { flushEnhanceQueue(); }, { timeout: 400 });
  } else {
    setTimeout(function () { flushEnhanceQueue(); }, 0);
  }
}

bindPinController();

// --- Mermaid diagrams -------------------------------------------------------
// The bundled runtime (~2.5 MB) is lazy-loaded the first time a ```mermaid block appears.
