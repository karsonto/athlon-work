function ensureToolApprovalPanel(card, event) {
  const body = card.querySelector('.tool-body');
  if (!body) return null;

  let panel = body.querySelector('.tool-approval');
  if (panel) return panel;

  panel = document.createElement('div');
  panel.className = 'tool-approval';
  body.prepend(panel);

  const title = document.createElement('div');
  title.className = 'tool-approval-title';
  title.dataset.i18n = 'approvalTitle';
  title.textContent = t('approvalTitle');
  panel.appendChild(title);

  const description = document.createElement('div');
  description.className = 'tool-approval-description';
  description.dataset.i18n = 'approvalDescription';
  description.textContent = t('approvalDescription');
  panel.appendChild(description);

  const argumentsPre = document.createElement('pre');
  argumentsPre.className = 'tool-pre tool-approval-arguments';
  panel.appendChild(argumentsPre);

  const actions = document.createElement('div');
  actions.className = 'tool-approval-actions';
  const deny = document.createElement('button');
  deny.type = 'button';
  deny.className = 'tool-approval-button deny';
  deny.dataset.i18n = 'deny';
  deny.textContent = t('deny');
  const approve = document.createElement('button');
  approve.type = 'button';
  approve.className = 'tool-approval-button approve';
  approve.dataset.i18n = 'approve';
  approve.textContent = t('approve');

  function submit(approved) {
    deny.disabled = true;
    approve.disabled = true;
    post({ type: 'toolApproval', toolCallId: event.toolCallId, approved: approved });
  }
  deny.addEventListener('click', function () { submit(false); });
  approve.addEventListener('click', function () { submit(true); });
  actions.appendChild(deny);
  actions.appendChild(approve);
  panel.appendChild(actions);
  return panel;
}

function showToolApproval(event) {
  let card = getToolCard(event.toolCallId);
  if (!card) {
    createToolCard(event.toolCallId, event.toolName);
    card = getToolCard(event.toolCallId);
  }
  if (!card) return;

  card.open = true;
  card.dataset.awaitingApproval = 'true';
  const badge = card.querySelector('.tool-status');
  if (badge) {
    badge.textContent = t('approvalPending');
    badge.className = 'tool-status running';
  }

  const panel = ensureToolApprovalPanel(card, event);
  const argumentsPre = panel && panel.querySelector('.tool-approval-arguments');
  if (argumentsPre) argumentsPre.textContent = event.arguments || '';
  const argsPre = card.querySelector('.tool-args');
  if (argsPre && event.arguments) argsPre.textContent = event.arguments;
  scrollToBottom(true);
}

function resolveToolApproval(event) {
  const card = getToolCard(event.toolCallId);
  const panel = card && card.querySelector('.tool-approval');
  if (!card || !panel) return;

  delete card.dataset.awaitingApproval;
  const badge = card.querySelector('.tool-status');
  if (badge) {
    badge.textContent = t(event.approved ? 'allowedStatus' : 'deniedStatus');
    badge.className = 'tool-status ' + (event.approved ? 'success' : 'failed');
  }
  const actions = panel.querySelector('.tool-approval-actions');
  if (actions) actions.remove();
  let result = panel.querySelector('.tool-approval-result');
  if (!result) {
    result = document.createElement('div');
    result.className = 'tool-approval-result';
    panel.appendChild(result);
  }
  const decisionKey = event.approved ? 'approved' : 'denied';
  result.dataset.i18n = decisionKey;
  result.textContent = t(decisionKey);
  result.className = 'tool-approval-result ' + decisionKey;
}

function renderDiffLines(lines) {
  if (!lines || !lines.length) {
    return '<div class="diff-empty">' + escapeHtml(t('noDiffAvailable')) + '</div>';
  }
  return lines.map(function (line) {
    var kind = (line.kind || '').toLowerCase();
    if (kind === 'collapsed') {
      var label = (t('unmodifiedLines') || '{0} unmodified lines').replace('{0}', String(line.count || 0));
      return '<div class="diff-line collapsed">' + escapeHtml(label) + '</div>';
    }
    var css = kind === 'added' ? 'add'
      : kind === 'removed' ? 'del'
      : kind === 'hunkheader' ? 'hunk'
      : kind === 'header' ? 'header'
      : 'ctx';
    var prefix = kind === 'added' ? '+'
      : kind === 'removed' ? '-'
      : kind === 'hunkheader' || kind === 'header' ? ''
      : ' ';
    return '<div class="diff-line ' + css + '">' +
      '<span class="diff-line-prefix">' + escapeHtml(prefix) + '</span>' +
      '<span class="diff-line-text">' + escapeHtml(line.text || '') + '</span></div>';
  }).join('');
}

function filesChangedTitle(count) {
  if (count === 1) return t('filesChangedOne') || '1 File Changed';
  return (t('filesChangedMany') || '{0} Files Changed').replace('{0}', String(count));
}

function joinSummaryParts(parts) {
  if (!parts.length) return '';
  if (parts.length === 1) return parts[0];
  if (parts.length === 2) return parts[0] + ', ' + parts[1];
  return parts.slice(0, -1).join(', ') + ', ' + parts[parts.length - 1];
}

function turnActivityToolCount(event) {
  var items = (event && event.items) || [];
  var count = 0;
  for (var i = 0; i < items.length; i++) {
    if (items[i] && items[i].kind !== 'thought') count++;
  }
  if (count > 0) return count;
  return (event.exploredFileCount || 0)
    + (event.searchCount || 0)
    + (event.commandCount || 0)
    + (event.editedFileCount || 0);
}

function turnActivitySummaryText(event) {
  var toolCount = turnActivityToolCount(event);
  if (toolCount === 1) return t('toolsUsedOne') || '1 tool used';
  if (toolCount > 1) return (t('toolsUsedMany') || '{0} tools used').replace('{0}', String(toolCount));
  var thoughts = event.thoughtCount || 0;
  if (thoughts === 1) return t('thoughtsOne') || 'Thought';
  if (thoughts > 1) return (t('thoughtsMany') || '{0} thoughts').replace('{0}', String(thoughts));
  var items = event.items || [];
  if (items.length) {
    var first = items[0] || {};
    var line = ((first.verb || '') + ' ' + (first.detail || first.path || '')).trim();
    if (line) {
      if (items.length === 1) return line;
      return line.replace(/…+\s*$/u, '') + '…';
    }
  }
  return t('thinking') || 'Working…';
}

/**
 * Stable key for the turn-activity fold. Prefers the C#-supplied entryId (which is anchored to the
 * turn's user message) so a live fold and its replayed twin share one key. Falls back to the live
 * turn index for events that predate the entryId field.
 */
function turnActivityEntryKey(event) {
  if (event && event.entryId) return event.entryId;
  return 'activity:' + state.liveTurn;
}

/**
 * Stable key for the files-changed card. Same anchoring rule as the activity fold.
 */
function filesChangedEntryKey(event) {
  if (event && event.entryId) return event.entryId;
  return 'files:' + state.liveTurn;
}

/**
 * Renders (or refreshes) one file-edit card in the timeline.
 *
 * Every file edit is its own card, keyed by the tool call id C# derives from the transcript, so a
 * live publish and its replayed twin are the same entry and overwrite in place instead of stacking.
 * Replay carries the edit's own content seq; a live card claims the next content slot so it lands
 * where the edit happened rather than being deferred to the end of the turn.
 */
function appendFilesChangedCard(event) {
  state.currentAssistantEl = null;
  state.currentReasoningEl = null;
  var files = event.files || [];
  var key = filesChangedEntryKey(event);
  var existingRow = getEntryRow(key);

  if (!files.length && !existingRow) return;

  var hasExplicitSeq = event && typeof event.seq === 'number' && isFinite(event.seq);
  var row = existingRow;
  var card;
  var expanded = false;
  if (row) {
    card = row.querySelector('.files-changed-card');
    if (!card) {
      row = null;
    } else {
      expanded = card.getAttribute('data-expanded') === '1';
      card.innerHTML = '';
    }
  }

  if (!row) {
    row = document.createElement('div');
    row.className = 'message-row assistant files-changed-host';
    card = document.createElement('div');
    card.className = 'files-changed-card';
    row.appendChild(card);
    registerEntry(key, row, hasExplicitSeq ? event.seq : nextLiveContentSeq());
  } else if (hasExplicitSeq) {
    insertBySeq(row, event.seq);
  }

  if (!files.length) {
    updateEmptyStateVisibility();
    return;
  }

  card.setAttribute('data-turn-key', key);
  if (expanded) card.setAttribute('data-expanded', '1');

  var header = document.createElement('div');
  header.className = 'files-changed-header';
  var title = document.createElement('div');
  title.className = 'files-changed-title';
  title.textContent = filesChangedTitle(files.length);
  header.appendChild(title);
  var total = createDiffCounts('files-changed-total', sumFileCounts(files, 'added'), sumFileCounts(files, 'removed'));
  if (total) header.appendChild(total);
  var review = document.createElement('button');
  review.type = 'button';
  review.className = 'files-changed-review';
  review.textContent = t('filesChangedReview') || 'Review';
  review.addEventListener('click', function (e) {
    e.preventDefault();
    e.stopPropagation();
    post({ type: 'reviewFiles', entryId: key, path: '' });
  });
  header.appendChild(review);
  card.appendChild(header);

  var list = document.createElement('div');
  list.className = 'files-changed-list';
  card.appendChild(list);

  function renderRows(showAll) {
    list.innerHTML = '';
    var visible = showAll || files.length <= 4 ? files : files.slice(0, 4);
    visible.forEach(function (file) {
      var item = document.createElement('div');
      item.className = 'files-changed-item';
      item.setAttribute('data-path', file.path || '');

      var button = document.createElement('button');
      button.type = 'button';
      button.className = 'files-changed-row';
      button.title = file.path || file.displayName || '';

      button.appendChild(createFileTypeBadge(file.path || file.displayName || ''));

      var name = document.createElement('span');
      name.className = 'files-changed-name';
      name.textContent = file.displayName || file.path || '';
      button.appendChild(name);

      button.appendChild(
        createDiffCounts('files-changed-counts', file.added, file.removed) ||
        createDiffCounts('files-changed-counts', 0, 0, true));
      button.addEventListener('click', function (e) {
        e.preventDefault();
        e.stopPropagation();
        post({ type: 'reviewFiles', entryId: key, path: file.path || '' });
      });
      item.appendChild(button);
      list.appendChild(item);
    });

    if (!showAll && files.length > 4) {
      var more = document.createElement('button');
      more.type = 'button';
      more.className = 'files-changed-more';
      more.textContent = (t('filesChangedShowMore') || 'Show {0} more').replace('{0}', String(files.length - 4));
      more.addEventListener('click', function (e) {
        e.preventDefault();
        e.stopPropagation();
        card.setAttribute('data-expanded', '1');
        renderRows(true);
      });
      list.appendChild(more);
    }
  }

  renderRows(expanded);
  updateEmptyStateVisibility();
  scrollToBottom();
}

function sumFileCounts(files, field) {
  return files.reduce(function (sum, file) { return sum + (Number(file && file[field]) || 0); }, 0);
}

/** "+N -M" span pair; returns null when both are zero unless keepEmpty (keeps row layout stable). */
function createDiffCounts(className, added, removed, keepEmpty) {
  added = Number(added) || 0;
  removed = Number(removed) || 0;
  if (!added && !removed && !keepEmpty) return null;
  var counts = document.createElement('span');
  counts.className = className;
  if (added > 0) {
    var a = document.createElement('span');
    a.className = 'turn-activity-add';
    a.textContent = '+' + added;
    counts.appendChild(a);
  }
  if (removed > 0) {
    var d = document.createElement('span');
    d.className = 'turn-activity-del';
    d.textContent = '-' + removed;
    counts.appendChild(d);
  }
  return counts;
}

/** Extension -> --file-icon-* token, matching the composer chip palette ChatHtmlBuilder injects. */
var FILE_TYPE_TOKENS = {
  cs: 'csharp', csx: 'csharp',
  csproj: 'project', fsproj: 'project', vbproj: 'project', sln: 'solution', slnx: 'solution',
  props: 'msbuild', targets: 'msbuild',
  md: 'markdown', markdown: 'markdown',
  json: 'json', jsonc: 'json',
  xml: 'xml', xaml: 'xml', axaml: 'xml', resx: 'xml', config: 'config',
  html: 'html', htm: 'html', css: 'css', scss: 'css', less: 'css',
  js: 'javascript', mjs: 'javascript', cjs: 'javascript', jsx: 'javascript',
  ts: 'typescript', tsx: 'typescript',
  py: 'python', sh: 'shell', bash: 'shell', zsh: 'shell', ps1: 'shell', bat: 'shell', cmd: 'shell',
  yml: 'yaml', yaml: 'yaml', dockerfile: 'docker',
  png: 'image', jpg: 'image', jpeg: 'image', gif: 'image', svg: 'image', webp: 'image', ico: 'image'
};

function createFileTypeBadge(path) {
  var base = String(path || '').split(/[\\/]/).pop() || '';
  var dot = base.lastIndexOf('.');
  var ext = (dot > 0 ? base.slice(dot + 1) : base).toLowerCase();
  var badge = document.createElement('span');
  badge.className = 'files-changed-badge';
  badge.setAttribute('aria-hidden', 'true');
  var token = FILE_TYPE_TOKENS[ext];
  if (token) badge.style.setProperty('--ft-color', 'var(--file-icon-' + token + ', var(--file-icon-file))');
  badge.textContent = (ext === 'dockerfile' ? 'DK' : ext.slice(0, 4)).toUpperCase() || '•';
  return badge;
}

function formatWorkedFor(durationMs) {
  if (!durationMs || durationMs <= 0) return '';
  var secondsLabel = formatReasoningSeconds(durationMs);
  return (t('workedFor') || 'Worked for {0}').replace('{0}', secondsLabel);
}

function syncTurnActivityChevron(details) {
  if (!details) return;
  var chevron = details.querySelector('.turn-activity-chevron');
  if (chevron) {
    chevron.setAttribute('data-open', details.open ? '1' : '0');
  }
  var row = details.closest('.turn-activity-host');
  if (row) syncTurnActivityToggleAll(row);
}

function isTurnActivityAllExpanded(row) {
  var details = row && row.querySelector('.turn-activity');
  if (!details || !details.open) return false;
  var expandable = details.querySelectorAll('.turn-activity-item.is-expandable');
  if (!expandable.length) return true;
  for (var i = 0; i < expandable.length; i++) {
    if (!expandable[i].classList.contains('open')) return false;
  }
  return true;
}

function syncTurnActivityToggleAll(row) {
  if (!row) return;
  var btn = row.querySelector('.turn-activity-toggle-all');
  if (!btn) return;
  var expanded = isTurnActivityAllExpanded(row);
  btn.classList.toggle('is-expanded', expanded);
  btn.setAttribute('aria-expanded', expanded ? 'true' : 'false');
  var label = btn.querySelector('.turn-activity-toggle-label');
  if (label) {
    label.textContent = expanded
      ? (t('collapseAll') || 'Collapse all')
      : (t('expandAll') || 'Expand all');
  }
}

function ensureTurnActivityToolbar(row) {
  var toolbar = row.querySelector('.turn-activity-toolbar');
  if (toolbar) return toolbar;
  toolbar = document.createElement('div');
  toolbar.className = 'turn-activity-toolbar';
  var btn = document.createElement('button');
  btn.type = 'button';
  btn.className = 'turn-activity-toggle-all';
  btn.setAttribute('aria-expanded', 'false');
  var icon = document.createElement('span');
  icon.className = 'turn-activity-toggle-icon';
  icon.setAttribute('aria-hidden', 'true');
  var label = document.createElement('span');
  label.className = 'turn-activity-toggle-label';
  label.textContent = t('expandAll') || 'Expand all';
  btn.appendChild(icon);
  btn.appendChild(label);
  btn.addEventListener('click', function (e) {
    e.preventDefault();
    e.stopPropagation();
    var details = row.querySelector('.turn-activity');
    if (!details) return;
    var expand = !isTurnActivityAllExpanded(row);
    details.open = expand;
    details.classList.toggle('is-expanded', expand);
    details.querySelectorAll('.turn-activity-item.is-expandable').forEach(function (entry) {
      entry.classList.toggle('open', expand);
      if (expand && entry.dataset.hydrated === '0') {
        var panel = entry.querySelector('.turn-activity-tool-detail');
        if (panel) requestToolDetailForEntry(entry, panel);
      }
    });
    syncTurnActivityChevron(details);
    if (expand) scrollTurnActivityThoughts(details);
    scrollToBottom();
  });
  toolbar.appendChild(btn);
  row.insertBefore(toolbar, row.firstChild);
  return toolbar;
}

function scrollTurnActivityThoughts(details) {
  if (!details || !details.open) return;
  details.querySelectorAll('.turn-activity-thought').forEach(function (el) {
    el.scrollTop = el.scrollHeight;
  });
}

function findTurnActivityEntry(toolCallId) {
  if (!toolCallId) return null;
  var entries = document.querySelectorAll('.turn-activity-item[data-tool-call-id]');
  var match = null;
  for (var i = 0; i < entries.length; i++) {
    if (entries[i].dataset.toolCallId === toolCallId) {
      match = entries[i];
    }
  }
  return match;
}

function appendTurnActivityOutput(event) {
  var toolCallId = event && event.toolCallId;
  var delta = event && event.delta || '';
  if (!toolCallId || !delta) return;
  var entry = findTurnActivityEntry(toolCallId);
  if (!entry) return;

  var panel = entry.querySelector('.turn-activity-tool-detail');
  if (!panel) {
    var card = entry.querySelector('.turn-activity-cmd-card');
    panel = document.createElement('pre');
    panel.className = card
      ? 'turn-activity-tool-detail turn-activity-cmd-output'
      : 'turn-activity-tool-detail';
    entry.dataset.toolCallId = toolCallId;
    entry.dataset.hydrated = '1';
    if (card) card.appendChild(panel);
    else entry.appendChild(panel);
  }

  panel.classList.remove('is-empty');
  entry.classList.add('open');
  panel.textContent += delta;
  panel.scrollTop = panel.scrollHeight;

  var details = entry.closest('details.turn-activity');
  if (details && !details.open) {
    details.open = true;
  }
  syncTurnActivityChevron(details);
  scrollToBottom();
}

function renderActivityLineContent(line, item) {
  line.innerHTML = '';
  var verbText = item.verb || '';
  var detailText = item.detail || item.path || '';
  if (verbText) {
    var verbEl = document.createElement('span');
    verbEl.className = 'turn-activity-verb';
    verbEl.textContent = verbText;
    line.appendChild(verbEl);
  }
  if (detailText) {
    var detailEl = document.createElement('span');
    detailEl.className = 'turn-activity-detail';
    detailEl.textContent = detailText;
    line.appendChild(detailEl);
  }
}

function setActivityStatus(button, item) {
  var existing = button.querySelector('.turn-activity-status');
  if (!item.status || item.status === 'succeeded') {
    if (existing) existing.remove();
    return;
  }
  var status = existing;
  if (!status) {
    status = document.createElement('span');
    var chevron = button.querySelector('.turn-activity-item-chevron');
    if (chevron) button.insertBefore(status, chevron);
    else button.appendChild(status);
  }
  applyToolStatusBadge(status, item.status);
  // applyToolStatusBadge replaces className, which would hide this badge from the next lookup
  // and leave the previous label on the row.
  status.classList.add('turn-activity-status');
  if (item.statusLabel) status.textContent = item.statusLabel;
}

function commandStillRunning(item) {
  return item.kind === 'command' && (item.status === 'running' || item.status === 'preparing');
}

function createTurnActivityEntry(item) {
  var hasDiff = item.lines && item.lines.length;
  var hasThought = item.kind === 'thought' && item.body;
  var isCommand = item.kind === 'command';
  var hasDetail = isCommand || Boolean(item.body || item.messageId || item.toolCallId);
  var isExpandable = Boolean(hasDiff || hasDetail);
  var entry = document.createElement('div');
  entry.className = 'turn-activity-item'
    + (hasDiff ? ' has-diff' : '')
    + (hasThought ? ' has-thought' : '')
    + (isCommand ? ' is-command' : '')
    + (isExpandable ? ' is-expandable' : '');

  if (hasThought) {
    var thoughtLabel = document.createElement('div');
    thoughtLabel.className = 'turn-activity-thought-label';
    thoughtLabel.textContent = item.verb || (t('thought') || 'Thought');
    entry.appendChild(thoughtLabel);

    var thought = document.createElement('div');
    thought.className = 'turn-activity-thought';
    thought.textContent = item.body || '';
    entry.appendChild(thought);
    return entry;
  }

  var button = document.createElement('button');
  button.type = 'button';
  button.className = 'turn-activity-row';
  button.title = item.command || item.path || item.detail || '';

  var line = document.createElement('span');
  line.className = 'turn-activity-line';
  renderActivityLineContent(line, item);
  button.appendChild(line);

  if (item.status) setActivityStatus(button, item);

  if (isExpandable) {
    var itemChevron = document.createElement('span');
    itemChevron.className = 'turn-activity-item-chevron';
    itemChevron.setAttribute('aria-hidden', 'true');
    button.appendChild(itemChevron);
  }

  entry.appendChild(button);

  if (hasDiff) {
    var diff = document.createElement('div');
    diff.className = 'turn-activity-diff';
    diff.innerHTML = renderDiffLines(item.lines);
    button.addEventListener('click', function (e) {
      e.preventDefault();
      e.stopPropagation();
      entry.classList.toggle('open');
      syncTurnActivityToggleAll(entry.closest('.turn-activity-host'));
      scrollToBottom();
    });
    entry.appendChild(diff);
  } else if (isCommand) {
    var cmdCard = document.createElement('div');
    cmdCard.className = 'turn-activity-cmd-card';

    if (item.command) {
      var cmdHeader = document.createElement('div');
      cmdHeader.className = 'turn-activity-cmd-header';
      var promptSpan = document.createElement('span');
      promptSpan.className = 'turn-activity-cmd-prompt';
      promptSpan.textContent = '$';
      var cmdText = document.createElement('span');
      cmdText.className = 'turn-activity-cmd-text';
      cmdText.textContent = item.command;
      cmdHeader.appendChild(promptSpan);
      cmdHeader.appendChild(cmdText);
      cmdCard.appendChild(cmdHeader);
    }

    var cmdOutput = document.createElement('pre');
    cmdOutput.className = 'turn-activity-tool-detail turn-activity-cmd-output';
    if (item.body) {
      cmdOutput.textContent = item.body;
      entry.dataset.hydrated = '1';
    } else if (item.messageId || item.toolCallId) {
      cmdOutput.textContent = '';
      cmdOutput.classList.add('is-empty');
      entry.dataset.hydrated = item.command ? '1' : '0';
    } else {
      cmdOutput.classList.add('is-empty');
      entry.dataset.hydrated = '1';
    }
    if (item.messageId) entry.dataset.messageId = item.messageId;
    if (item.toolCallId) entry.dataset.toolCallId = item.toolCallId;
    cmdCard.appendChild(cmdOutput);

    if (item.body && commandStillRunning(item)) {
      entry.classList.add('open');
      cmdOutput.scrollTop = cmdOutput.scrollHeight;
    }

    button.addEventListener('click', function (e) {
      e.preventDefault();
      e.stopPropagation();
      var opening = !entry.classList.contains('open');
      entry.classList.toggle('open');
      if (opening && entry.dataset.hydrated !== '1') {
        cmdOutput.classList.remove('is-empty');
        requestToolDetailForEntry(entry, cmdOutput);
      }
      syncTurnActivityToggleAll(entry.closest('.turn-activity-host'));
      scrollToBottom();
    });
    entry.appendChild(cmdCard);
  } else if (hasDetail) {
    var detailPanel = document.createElement('pre');
    detailPanel.className = 'turn-activity-tool-detail';
    if (item.body) {
      detailPanel.textContent = item.body;
      entry.dataset.hydrated = '1';
    } else {
      detailPanel.textContent = '…';
      entry.dataset.hydrated = '0';
    }
    if (item.messageId) entry.dataset.messageId = item.messageId;
    if (item.toolCallId) entry.dataset.toolCallId = item.toolCallId;
    button.addEventListener('click', function (e) {
      e.preventDefault();
      e.stopPropagation();
      var opening = !entry.classList.contains('open');
      entry.classList.toggle('open');
      if (opening && entry.dataset.hydrated !== '1') {
        requestToolDetailForEntry(entry, detailPanel);
      }
      syncTurnActivityToggleAll(entry.closest('.turn-activity-host'));
      scrollToBottom();
    });
    entry.appendChild(detailPanel);
  }

  return entry;
}

function syncTurnActivityEntry(entry, item) {
  if (item.kind === 'thought') {
    var thought = entry.querySelector('.turn-activity-thought');
    if (thought) thought.textContent = item.body || '';
    var label = entry.querySelector('.turn-activity-thought-label');
    if (label) label.textContent = item.verb || (t('thought') || 'Thought');
    return;
  }

  var line = entry.querySelector('.turn-activity-line');
  if (line) renderActivityLineContent(line, item);
  var button = entry.querySelector('.turn-activity-row');
  if (button) {
    button.title = item.command || item.path || item.detail || '';
    setActivityStatus(button, item);
  }

  if (item.kind === 'command' && item.command) {
    var cmdCard = entry.querySelector('.turn-activity-cmd-card');
    if (cmdCard) {
      var cmdText = cmdCard.querySelector('.turn-activity-cmd-text');
      if (cmdText) {
        cmdText.textContent = item.command;
      } else {
        var cmdHeader = document.createElement('div');
        cmdHeader.className = 'turn-activity-cmd-header';
        var promptSpan = document.createElement('span');
        promptSpan.className = 'turn-activity-cmd-prompt';
        promptSpan.textContent = '$';
        cmdText = document.createElement('span');
        cmdText.className = 'turn-activity-cmd-text';
        cmdText.textContent = item.command;
        cmdHeader.appendChild(promptSpan);
        cmdHeader.appendChild(cmdText);
        cmdCard.insertBefore(cmdHeader, cmdCard.firstChild);
      }
    }
  }

  var panel = entry.querySelector('.turn-activity-tool-detail');
  if (commandStillRunning(item)) {
    if (item.body) entry.classList.add('open');
    return;
  }
  if (panel && item.body) {
    panel.classList.remove('is-empty');
    panel.textContent = item.body;
    entry.dataset.hydrated = '1';
    if (item.kind === 'command') {
      panel.scrollTop = panel.scrollHeight;
    }
  }
  var diff = entry.querySelector('.turn-activity-diff');
  if (diff && item.lines && item.lines.length) {
    diff.innerHTML = renderDiffLines(item.lines);
  }
}

function findActivityEntry(body, item, thoughtCursor, plainCursor) {
  if (item.kind === 'thought') {
    var thoughts = body.querySelectorAll('.turn-activity-item.has-thought');
    return thoughts[thoughtCursor] || null;
  }
  if (item.toolCallId) {
    var nodes = body.querySelectorAll('.turn-activity-item[data-tool-call-id]');
    for (var i = 0; i < nodes.length; i++) {
      if (nodes[i].dataset.toolCallId === item.toolCallId) return nodes[i];
    }
    return null;
  }
  var plains = body.querySelectorAll('.turn-activity-item:not(.has-thought):not([data-tool-call-id])');
  return plains[plainCursor] || null;
}

function syncActivityDuration(row, durationMs) {
  if (!row) return;
  var workedFor = formatWorkedFor(durationMs);
  var divider = row.querySelector('.turn-activity-divider');
  if (!workedFor) {
    if (divider) divider.remove();
    return;
  }
  if (!divider) {
    divider = document.createElement('div');
    divider.className = 'turn-activity-divider';
    var duration = document.createElement('span');
    duration.className = 'turn-activity-duration';
    divider.appendChild(duration);
    row.appendChild(divider);
  }
  var durationEl = divider.querySelector('.turn-activity-duration');
  if (durationEl) durationEl.textContent = workedFor;
}

function finishTurnActivityFold(row, details, event, items, keepOpen) {
  var openForCommand = event.upsert === true && items.some(function (item) {
    return commandStillRunning(item) && item.body;
  });
  details.open = keepOpen || openForCommand;
  if (details.open) {
    details.classList.add('is-expanded');
  } else {
    details.classList.remove('is-expanded');
  }
  syncActivityDuration(row, event.durationMs);
  syncTurnActivityChevron(details);
  updateEmptyStateVisibility();
  scrollTurnActivityThoughts(details);
  scrollToBottom();
}

function fillTurnActivityDetails(details, event, items) {
  details.innerHTML = '';
  var summary = document.createElement('summary');
  var summaryText = document.createElement('span');
  summaryText.className = 'turn-activity-summary-text';
  summaryText.textContent = turnActivitySummaryText(event);
  summary.appendChild(summaryText);

  var chevron = document.createElement('span');
  chevron.className = 'turn-activity-chevron';
  chevron.setAttribute('aria-hidden', 'true');
  summary.appendChild(chevron);
  details.appendChild(summary);

  var body = document.createElement('div');
  body.className = 'turn-activity-body';
  items.forEach(function (item) {
    body.appendChild(createTurnActivityEntry(item));
  });
  details.appendChild(body);
}

function updateTurnActivityDetails(details, event, items) {
  var summaryText = details.querySelector('.turn-activity-summary-text');
  if (summaryText) summaryText.textContent = turnActivitySummaryText(event);
  var body = details.querySelector('.turn-activity-body');
  if (!body) {
    fillTurnActivityDetails(details, event, items);
    return;
  }
  var wanted = [];
  var thoughtCursor = 0;
  var plainCursor = 0;
  items.forEach(function (item) {
    var existing = findActivityEntry(body, item, thoughtCursor, plainCursor);
    if (item.kind === 'thought') thoughtCursor++;
    else if (!item.toolCallId) plainCursor++;
    if (!existing) existing = createTurnActivityEntry(item);
    else syncTurnActivityEntry(existing, item);
    wanted.push(existing);
  });
  body.querySelectorAll('.turn-activity-item').forEach(function (entry) {
    if (wanted.indexOf(entry) < 0) entry.remove();
  });
  wanted.forEach(function (entry) {
    body.appendChild(entry);
  });
}

/**
 * Renders (or refreshes) the turn-activity fold at its seq slot.
 *
 * The fold is keyed by the turn and the fold's index within it, so a live fold that keeps growing
 * and the fold rebuilt from the transcript are the same entry: the second render overwrites the
 * first's contents and leaves the row where it is. No "insert after the last user row" step is
 * needed — the fold and the content bubbles share one seq stream, so a fold sits exactly between
 * the replies it ran between rather than at a fixed slot ahead of the whole turn.
 */
function appendTurnActivityCard(event) {
  state.currentAssistantEl = null;
  state.currentReasoningEl = null;
  var items = event.items || [];
  if (!items.length && !(event.exploredFileCount || event.searchCount || event.commandCount || event.thoughtCount)) {
    return;
  }

  var key = turnActivityEntryKey(event);
  // A replayed fold carries its own seq. A live fold claims the next content slot the first time
  // it is created and keeps that slot across upserts, so the fold and the bubble that follows it
  // interleave exactly as they streamed.
  var seq = resolveEventSeq(event, undefined);
  var row = getEntryRow(key);
  var details = row ? row.querySelector('.turn-activity') : null;
  // Preserve a fold the user already opened; a fresh/replayed fold starts collapsed.
  var keepOpen = !!(details && details.open && event.upsert === true);

  if (!details) {
    row = document.createElement('div');
    row.className = 'message-row assistant turn-activity-host';
    ensureTurnActivityToolbar(row);
    details = document.createElement('details');
    details.className = 'turn-activity';
    details.addEventListener('toggle', function () {
      syncTurnActivityChevron(details);
      if (details.open) {
        details.classList.add('is-expanded');
        scrollTurnActivityThoughts(details);
        scrollToBottom();
      } else {
        details.classList.remove('is-expanded');
      }
    });
    row.appendChild(details);
    registerEntry(key, row, seq === undefined ? nextLiveContentSeq() : seq);
    fillTurnActivityDetails(details, event, items);
  } else if (event.upsert === true) {
    ensureTurnActivityToolbar(row);
    if (seq !== undefined) insertBySeq(row, seq);
    updateTurnActivityDetails(details, event, items);
  } else {
    ensureTurnActivityToolbar(row);
    if (seq !== undefined) insertBySeq(row, seq);
    fillTurnActivityDetails(details, event, items);
  }

  finishTurnActivityFold(row, details, event, items, keepOpen);
}


function upsertCompactionCheckpoint(event) {
  const id = event.id || 'compaction';
  const key = 'compaction:' + id;
  const seq = resolveEventSeq(event, SEQ_COMPACTION);
  let row = getEntryRow(key);
  let details = row ? row.querySelector('.compaction-checkpoint') : null;
  if (!details) {
    state.currentAssistantEl = null;
    state.currentReasoningEl = null;
    row = document.createElement('div');
    row.className = 'message-row assistant compaction-row';
    details = document.createElement('details');
    details.className = 'compaction-checkpoint';
    details.dataset.compactionId = id;
    details.innerHTML =
      '<summary><span class="compaction-title"></span><span class="tool-status"></span></summary>' +
      '<div class="compaction-body">' +
      '<div class="compaction-summary"></div>' +
      '<details class="compaction-tech"><summary class="compaction-tech-label"></summary>' +
      '<pre class="compaction-detail"></pre></details>' +
      '</div>';
    row.appendChild(details);
    registerEntry(key, row, seq);
  } else {
    insertBySeq(row, seq);
  }
  const title = details.querySelector('.compaction-title');
  if (title) title.textContent = event.title || '';
  applyToolStatusBadge(
    details.querySelector('.tool-status'),
    event.running ? 'running' : (event.status || 'succeeded'));
  const summary = details.querySelector('.compaction-summary');
  if (summary) {
    summary.textContent = event.summary || '';
    summary.style.display = event.summary ? 'block' : 'none';
  }
  const tech = details.querySelector('.compaction-tech');
  const techLabel = details.querySelector('.compaction-tech-label');
  const detail = details.querySelector('.compaction-detail');
  if (techLabel) techLabel.textContent = event.detailsLabel || '';
  const techText = [event.header, event.detail].filter(Boolean).join('\n\n');
  if (detail) detail.textContent = techText;
  if (tech) tech.style.display = techText && !event.running ? 'block' : 'none';
  scrollToBottom();
}

function isPlanSpecialTool(name) {
  return name === 'ask_plan_clarification' || name === 'publish_plan';
}

function getPlanClarifyCard(requestId) {
  if (!requestId) return null;
  return document.querySelector('.plan-clarify-card[data-request-id="' + cssEscape(requestId) + '"]');
}

function showPlanClarify(event) {
  if (!event || !event.requestId || !event.questions || !event.questions.length) return;
  var existing = getPlanClarifyCard(event.requestId);
  var card;
  if (existing) {
    card = existing;
  } else {
    state.currentAssistantEl = null;
    state.currentReasoningEl = null;
    var row = document.createElement('div');
    row.className = 'message-row assistant plan-row';
    card = document.createElement('div');
    card.className = 'plan-clarify-card';
    row.appendChild(card);
    getMessageRoot().appendChild(row);
    updateEmptyStateVisibility();
  }
  card.dataset.requestId = event.requestId;
  card.innerHTML = '';

  var title = document.createElement('div');
  title.className = 'plan-card-title';
  title.dataset.i18n = 'planClarifyTitle';
  title.textContent = t('planClarifyTitle');
  card.appendChild(title);

  (event.questions || []).forEach(function (question) {
    var block = document.createElement('div');
    block.className = 'plan-clarify-question';
    block.dataset.questionId = question.id || '';
    block.dataset.allowMultiple = question.allowMultiple ? '1' : '0';
    var prompt = document.createElement('div');
    prompt.className = 'plan-clarify-prompt';
    prompt.textContent = question.prompt || '';
    block.appendChild(prompt);
    var options = document.createElement('div');
    options.className = 'plan-clarify-options';
    (question.options || []).forEach(function (option) {
      var btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'plan-clarify-option';
      btn.dataset.optionId = option.id || '';
      btn.textContent = option.label || option.id || '';
      btn.addEventListener('click', function () {
        if (card.dataset.resolved === '1') return;
        if (block.dataset.allowMultiple === '1') {
          btn.classList.toggle('selected');
        } else {
          options.querySelectorAll('.plan-clarify-option').forEach(function (other) {
            other.classList.toggle('selected', other === btn);
          });
        }
      });
      options.appendChild(btn);
    });
    block.appendChild(options);
    card.appendChild(block);
  });

  if (event.allowFreeText !== false) {
    var note = document.createElement('textarea');
    note.className = 'plan-clarify-notes';
    note.rows = 2;
    note.placeholder = t('planClarifyNotes');
    note.dataset.i18nPlaceholder = 'planClarifyNotes';
    card.appendChild(note);
  }

  var actions = document.createElement('div');
  actions.className = 'plan-card-actions';
  var submit = document.createElement('button');
  submit.type = 'button';
  submit.className = 'plan-card-button primary';
  submit.dataset.i18n = 'planClarifySubmit';
  submit.textContent = t('planClarifySubmit');
  submit.addEventListener('click', function () {
    submitPlanClarify(card);
  });
  actions.appendChild(submit);
  card.appendChild(actions);

  if (event.resolved) {
    applyPlanClarifyResolved(card, event.summary);
  }
  scrollToBottom(true);
}

function submitPlanClarify(card) {
  if (!card || card.dataset.resolved === '1') return;
  var selections = {};
  var hasSelection = false;
  card.querySelectorAll('.plan-clarify-question').forEach(function (block) {
    var qid = block.dataset.questionId || '';
    var ids = [];
    block.querySelectorAll('.plan-clarify-option.selected').forEach(function (btn) {
      if (btn.dataset.optionId) ids.push(btn.dataset.optionId);
    });
    if (qid && ids.length) {
      selections[qid] = ids;
      hasSelection = true;
    }
  });
  var notes = card.querySelector('.plan-clarify-notes');
  var freeText = notes && notes.value ? String(notes.value).trim() : '';
  if (!hasSelection && !freeText) return;
  post({
    type: 'planClarifyAnswer',
    requestId: card.dataset.requestId,
    selections: selections,
    freeText: freeText
  });
}

function applyPlanClarifyResolved(card, summary) {
  if (!card) return;
  card.dataset.resolved = '1';
  card.classList.add('is-resolved');
  card.querySelectorAll('button, textarea').forEach(function (el) {
    el.disabled = true;
  });
  var interactive = card.querySelectorAll(
    '.plan-clarify-question, .plan-clarify-notes, .plan-card-actions');
  interactive.forEach(function (el) {
    el.style.display = 'none';
  });

  var result = card.querySelector('.plan-clarify-result');
  if (!result) {
    result = document.createElement('div');
    result.className = 'plan-clarify-result';
    card.appendChild(result);
  }

  var parsed = typeof tryParseClarificationAnswers === 'function'
    ? tryParseClarificationAnswers(summary)
    : null;
  if (parsed && typeof createClarificationAnswerContent === 'function') {
    result.className = 'plan-clarify-result plan-clarify-result-rich';
    result.replaceChildren(createClarificationAnswerContent(parsed));
    result.dataset.i18n = '';
  } else {
    result.className = 'plan-clarify-result';
    result.textContent = summary || t('planClarifyAnswered');
    result.dataset.i18n = summary ? '' : 'planClarifyAnswered';
  }
}

function resolvePlanClarify(event) {
  var card = getPlanClarifyCard(event && event.requestId);
  if (!card) return;
  applyPlanClarifyResolved(card, event && event.summary);
}

function resolvePlanMarkdown(event) {
  if (event && event.markdownB64) return decodeBase64Utf8(event.markdownB64);
  if (event && event.markdown) return event.markdown;
  if (event && event.overview) return event.overview;
  return '';
}

/** Stable entry key for a plan-ready card. Replay and the live dispatcher use the same run id. */
function planReadyEntryKey(event) {
  return 'plan:' + ((event && event.runId) || 'plan');
}

/** Removes a plan-ready card that is no longer the active plan. */
function clearPlanReady(event) {
  var runId = event && event.runId;
  if (runId) {
    if (!removeEntry('plan:' + runId)) removePlanReadyCardRows(runId);
  } else {
    document.querySelectorAll('.plan-ready-card').forEach(function (card) {
      var id = card.dataset.runId || 'plan';
      if (!removeEntry('plan:' + id)) removePlanReadyCardRows(id);
    });
  }
  updateEmptyStateVisibility();
}

