(function () {
  'use strict';

  var PAGE_SIZE = 12;

  var CHECK_ICON = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" ' +
    'stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M5 12.5l4.5 4.5L19 7.5"></path></svg>';

  var state = {
    items: [],
    installed: {},
    installing: {},
    query: '',
    category: '',
    position: '',
    sort: '',
    page: 1,
    detailId: null,
    catalogMessage: '',
    catalogError: false,
    installError: ''
  };

  function post(payload) {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage(payload);
    }
  }

  function escapeHtml(text) {
    return String(text == null ? '' : text)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  function trimmed(value) {
    return String(value == null ? '' : value).trim();
  }

  function displayName(item) {
    return trimmed(item && (item.name || item.englishName));
  }

  function identifier(item) {
    var english = trimmed(item && item.englishName);
    return english && english.toLowerCase() !== displayName(item).toLowerCase() ? english : '';
  }

  function initial(item) {
    var name = displayName(item);
    return name ? name.charAt(0).toUpperCase() : '?';
  }

  function formatSize(bytes) {
    var n = Number(bytes);
    if (!n || n < 0) return '';
    if (n < 1024) return n + ' B';
    if (n < 1024 * 1024) return (n / 1024).toFixed(n < 10 * 1024 ? 1 : 0) + ' KB';
    return (n / (1024 * 1024)).toFixed(1) + ' MB';
  }

  function isInstalled(item) {
    if (item && item.installed === true) return true;
    var keys = [item.englishName, item.name, item.id];
    for (var i = 0; i < keys.length; i++) {
      var key = trimmed(keys[i]).toLowerCase();
      if (key && state.installed[key]) return true;
    }
    return false;
  }

  function findItem(id) {
    var wanted = String(id == null ? '' : id);
    for (var i = 0; i < state.items.length; i++) {
      if (String(state.items[i].id) === wanted) return state.items[i];
    }
    return null;
  }

  function uniqueValues(items, field) {
    var seen = [];
    items.forEach(function (item) {
      var value = trimmed(item[field]);
      if (value && seen.indexOf(value) < 0) seen.push(value);
    });
    seen.sort(function (a, b) { return a.localeCompare(b, 'zh'); });
    return seen;
  }

  function matchesQueryAndPosition(item) {
    if (state.position && trimmed(item.position) !== state.position) return false;
    var q = state.query.trim().toLowerCase();
    if (!q) return true;
    var hay = [item.name, item.englishName, item.description, item.category, item.position]
      .join(' ')
      .toLowerCase();
    return hay.indexOf(q) >= 0;
  }

  function filteredItems() {
    var items = state.items.filter(function (item) {
      if (state.category && trimmed(item.category) !== state.category) return false;
      return matchesQueryAndPosition(item);
    });
    if (state.sort === 'name') {
      items.sort(function (a, b) { return displayName(a).localeCompare(displayName(b), 'zh'); });
    } else if (state.sort === 'category') {
      items.sort(function (a, b) {
        var byCat = trimmed(a.category).localeCompare(trimmed(b.category), 'zh');
        return byCat || displayName(a).localeCompare(displayName(b), 'zh');
      });
    }
    return items;
  }

  function hasActiveFilters() {
    return !!(state.query.trim() || state.category || state.position);
  }

  function actionOf(item) {
    var action = String(item && item.availability || '').toLowerCase();
    if (action === 'update' || action === 'installed' || action === 'use') return action;
    return isInstalled(item) ? 'installed' : 'use';
  }

  function actionHtml(item) {
    var action = actionOf(item);
    var pending = state.installing[item.id];
    if (pending) {
      return '<button type="button" class="btn btn-primary" disabled>' +
        (pending === 'update' ? '更新中…' : '安装中…') + '</button>';
    }
    if (action === 'installed') {
      return '<span class="installed-mark">' + CHECK_ICON + '已安装</span>';
    }
    var label = action === 'update' ? '更新' : '安装';
    var cls = action === 'update' ? 'btn btn-secondary' : 'btn btn-primary';
    return '<button type="button" class="' + cls + '" data-action="add" data-id="' +
      escapeHtml(item.id) + '" data-mode="' + action + '">' + label + '</button>';
  }

  function metaLine(item) {
    var parts = [trimmed(item.category), trimmed(item.position)].filter(Boolean);
    return parts.map(escapeHtml).join('<span class="meta-sep">·</span>');
  }

  function renderTabs() {
    var host = document.getElementById('categoryTabs');
    if (!host) return;
    var pool = state.items.filter(matchesQueryAndPosition);
    var cats = uniqueValues(state.items, 'category');
    if (state.category && cats.indexOf(state.category) < 0) state.category = '';
    var tabs = [{ value: '', label: '全部', count: pool.length }].concat(cats.map(function (c) {
      return {
        value: c,
        label: c,
        count: pool.filter(function (item) { return trimmed(item.category) === c; }).length
      };
    }));
    host.innerHTML = tabs.map(function (tab) {
      var active = tab.value === state.category;
      return '<button type="button" role="tab" aria-selected="' + active + '" class="tab' +
        (active ? ' active' : '') + '" data-action="category" data-value="' + escapeHtml(tab.value) + '">' +
        escapeHtml(tab.label) + '<span class="tab-count">' + tab.count + '</span></button>';
    }).join('');
  }

  function renderPositionFilter() {
    var select = document.getElementById('positionFilter');
    if (!select) return;
    var positions = uniqueValues(state.items, 'position');
    if (state.position && positions.indexOf(state.position) < 0) state.position = '';
    select.hidden = positions.length === 0;
    select.innerHTML = '<option value="">全部岗位</option>' + positions.map(function (p) {
      return '<option value="' + escapeHtml(p) + '"' + (p === state.position ? ' selected' : '') + '>' +
        escapeHtml(p) + '</option>';
    }).join('');
  }

  function renderStatus(items) {
    var el = document.getElementById('status');
    if (!el) return;
    var html = '';
    if (state.catalogMessage) {
      html = state.catalogError
        ? '<p class="status-title">技能列表加载失败</p><p class="status-text">' + escapeHtml(state.catalogMessage) + '</p>'
        : '<p class="status-title">' + escapeHtml(state.catalogMessage) + '</p>';
    } else if (state.items.length && !items.length) {
      html = '<p class="status-title">没有匹配的技能</p>' +
        '<p class="status-text">换个关键词，或清除筛选条件后再试。</p>' +
        (hasActiveFilters() ? '<button type="button" class="btn btn-secondary" data-action="clear">清除筛选</button>' : '');
    }
    el.className = 'status' + (state.catalogError ? ' error' : '');
    el.hidden = !html;
    el.innerHTML = html;
  }

  function renderGrid(items) {
    var grid = document.getElementById('grid');
    if (!grid) return;
    if (!items.length) {
      grid.innerHTML = '';
      renderPager(0);
      return;
    }
    var pages = Math.max(1, Math.ceil(items.length / PAGE_SIZE));
    state.page = Math.min(Math.max(state.page, 1), pages);
    var start = (state.page - 1) * PAGE_SIZE;
    grid.innerHTML = items.slice(start, start + PAGE_SIZE).map(function (item) {
      var id = identifier(item);
      return '<article class="skill-card" tabindex="0" data-action="detail" data-id="' + escapeHtml(item.id) + '">' +
        '<div class="card-top">' +
        '<div class="skill-icon" aria-hidden="true">' + escapeHtml(initial(item)) + '</div>' +
        '<div class="card-title">' +
        '<h3 class="card-name" title="' + escapeHtml(displayName(item)) + '">' + escapeHtml(displayName(item)) + '</h3>' +
        (id ? '<span class="card-id">' + escapeHtml(id) + '</span>' : '') +
        '</div>' +
        '</div>' +
        '<p class="card-desc">' + escapeHtml(trimmed(item.description) || '暂无说明') + '</p>' +
        '<div class="card-foot">' +
        '<span class="card-meta">' + metaLine(item) + '</span>' +
        actionHtml(item) +
        '</div>' +
        '</article>';
    }).join('');
    renderPager(pages);
  }

  function renderPager(pages) {
    var pager = document.getElementById('pager');
    if (!pager) return;
    if (pages <= 1) {
      pager.hidden = true;
      pager.innerHTML = '';
      return;
    }
    pager.hidden = false;
    var html = '<button type="button" class="page-btn" aria-label="上一页" data-action="page" data-page="' +
      (state.page - 1) + '"' + (state.page <= 1 ? ' disabled' : '') + '>‹</button>';
    pageTokens(state.page, pages).forEach(function (token) {
      if (token === '…') {
        html += '<span class="page-gap">…</span>';
        return;
      }
      var active = token === state.page ? ' active' : '';
      html += '<button type="button" class="page-btn' + active + '" data-action="page" data-page="' + token + '">' +
        token + '</button>';
    });
    html += '<button type="button" class="page-btn" aria-label="下一页" data-action="page" data-page="' +
      (state.page + 1) + '"' + (state.page >= pages ? ' disabled' : '') + '>›</button>';
    pager.innerHTML = html;
  }

  function pageTokens(current, pages) {
    if (pages <= 7) {
      var all = [];
      for (var i = 1; i <= pages; i++) all.push(i);
      return all;
    }
    var tokens = [1];
    var start = Math.max(2, current - 1);
    var end = Math.min(pages - 1, current + 1);
    if (start > 2) tokens.push('…');
    for (var n = start; n <= end; n++) tokens.push(n);
    if (end < pages - 1) tokens.push('…');
    tokens.push(pages);
    return tokens;
  }

  function metaRow(label, valueHtml) {
    return valueHtml ? '<dt>' + escapeHtml(label) + '</dt><dd>' + valueHtml + '</dd>' : '';
  }

  function renderDrawer() {
    var drawer = document.getElementById('drawer');
    var backdrop = document.getElementById('drawerBackdrop');
    var body = document.getElementById('drawerBody');
    if (!drawer || !backdrop || !body) return;
    var item = state.detailId ? findItem(state.detailId) : null;
    if (!item) {
      drawer.hidden = true;
      drawer.setAttribute('aria-hidden', 'true');
      backdrop.hidden = true;
      body.innerHTML = '';
      return;
    }
    drawer.hidden = false;
    drawer.setAttribute('aria-hidden', 'false');
    backdrop.hidden = false;
    var id = identifier(item);
    var action = actionOf(item);
    var hint = state.installing[item.id]
      ? ''
      : action === 'installed'
        ? '已在本地可用，新对话中可直接调用。'
        : action === 'update' ? '有新版本可用。' : '安装后在新对话中可用。';
    var rows = metaRow('分类', escapeHtml(trimmed(item.category))) +
      metaRow('岗位', escapeHtml(trimmed(item.position))) +
      metaRow('版本', item.commitSeq ? escapeHtml(String(item.commitSeq)) : '') +
      metaRow('大小', escapeHtml(formatSize(item.packageSize)));
    body.innerHTML =
      '<div class="detail-head">' +
      '<div class="skill-icon" aria-hidden="true">' + escapeHtml(initial(item)) + '</div>' +
      '<div><h2 class="detail-name">' + escapeHtml(displayName(item)) + '</h2>' +
      (id ? '<div class="detail-id">' + escapeHtml(id) + '</div>' : '') + '</div>' +
      '</div>' +
      '<div class="detail-actions">' + actionHtml(item) +
      (hint ? '<span class="detail-hint">' + hint + '</span>' : '') + '</div>' +
      '<section class="detail-section"><h3>说明</h3><p class="detail-copy">' +
      escapeHtml(trimmed(item.description) || '暂无说明') + '</p></section>' +
      (rows ? '<section class="detail-section"><h3>信息</h3><dl class="meta-list">' + rows + '</dl></section>' : '');
  }

  function openDetail(id) {
    state.detailId = id;
    renderDrawer();
  }

  function closeDetail() {
    state.detailId = null;
    renderDrawer();
  }

  function renderInstallError() {
    var el = document.getElementById('status');
    if (!el || !state.installError || !el.hidden) return;
    el.className = 'status error';
    el.hidden = false;
    el.innerHTML = '<p class="status-title">安装失败</p><p class="status-text">' +
      escapeHtml(state.installError) + '</p>' +
      '<button type="button" class="btn btn-secondary" data-action="dismiss">知道了</button>';
  }

  function render() {
    var items = filteredItems();
    var total = document.getElementById('totalCount');
    if (total) total.textContent = state.items.length ? state.items.length + ' 个技能' : '';
    renderTabs();
    renderPositionFilter();
    renderStatus(items);
    renderInstallError();
    renderGrid(items);
    renderDrawer();
  }

  function decodeBase64Utf8(b64) {
    var binary = atob(b64 || '');
    var bytes = new Uint8Array(binary.length);
    for (var i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
    return new TextDecoder('utf-8').decode(bytes);
  }

  function applyThemeTokensToRoot(tokensCss) {
    var root = document.documentElement;
    tokensCss.replace(/(--[\w-]+)\s*:\s*([^;]+);/g, function (_, name, value) {
      root.style.setProperty(name.trim(), value.trim());
    });
  }

  function syncThemeSurfaces() {
    var bg = getComputedStyle(document.documentElement).getPropertyValue('--hub-bg').trim()
      || getComputedStyle(document.documentElement).getPropertyValue('--bg').trim();
    var text = getComputedStyle(document.documentElement).getPropertyValue('--hub-text').trim()
      || getComputedStyle(document.documentElement).getPropertyValue('--text').trim();
    if (bg) {
      document.documentElement.style.backgroundColor = bg;
      document.body.style.backgroundColor = bg;
    }
    if (text) document.body.style.color = text;
  }

  function themeScheme() {
    var root = document.documentElement;
    var scheme = getComputedStyle(root).getPropertyValue('--hub-scheme').trim();
    if (scheme === 'dark' || scheme === 'light') return scheme;
    var bg = getComputedStyle(root).getPropertyValue('--hub-bg').trim();
    var hex = bg.replace('#', '');
    if (hex.length === 3) hex = hex[0] + hex[0] + hex[1] + hex[1] + hex[2] + hex[2];
    if (!/^[0-9a-fA-F]{6}/.test(hex)) return 'light';
    var r = parseInt(hex.slice(0, 2), 16);
    var g = parseInt(hex.slice(2, 4), 16);
    var b = parseInt(hex.slice(4, 6), 16);
    return (r * 299 + g * 587 + b * 114) / 1000 < 140 ? 'dark' : 'light';
  }

  function applyThemeUpdate(tokensB64) {
    var tokensCss = decodeBase64Utf8(tokensB64);
    var tokensEl = document.getElementById('skill-hub-theme-tokens');
    if (tokensEl) tokensEl.textContent = tokensCss;
    applyThemeTokensToRoot(tokensCss);
    var scheme = themeScheme();
    document.documentElement.dataset.theme = scheme;
    document.documentElement.style.colorScheme = scheme;
    syncThemeSurfaces();
  }

  function markInstalled(names, id) {
    (names || []).forEach(function (name) {
      var key = trimmed(name).toLowerCase();
      if (key) state.installed[key] = true;
    });
    if (id) {
      state.items.forEach(function (item) {
        if (item && String(item.id) === String(id)) {
          item.installed = true;
          item.availability = 'installed';
        }
      });
    }
  }

  function onHostMessage(data) {
    if (typeof data === 'string') {
      try { data = JSON.parse(data); } catch (e) { return; }
    }
    if (!data || !data.type) return;
    if (data.type === 'theme' && data.tokensB64) {
      applyThemeUpdate(data.tokensB64);
      return;
    }
    if (data.type === 'catalog') {
      state.items = data.error ? [] : (data.items || []);
      state.installed = {};
      state.installing = {};
      state.installError = '';
      state.page = 1;
      state.catalogError = !!data.error;
      state.catalogMessage = data.error || (state.items.length ? '' : (data.emptyMessage || '暂无可用技能。'));
      (data.installed || []).forEach(function (name) {
        var key = trimmed(name).toLowerCase();
        if (key) state.installed[key] = true;
      });
      state.items.forEach(function (item) {
        if (item && item.installed) {
          markInstalled([item.englishName, item.name, item.id], item.id);
        }
      });
      if (state.detailId && !findItem(state.detailId)) state.detailId = null;
      render();
      return;
    }
    if (data.type === 'installResult') {
      var resultId = data.id == null ? '' : String(data.id);
      if (resultId) delete state.installing[resultId];
      else state.installing = {};
      if (data.ok) {
        markInstalled([data.englishName, data.name, data.id], resultId);
      } else if (data.error) {
        state.installError = String(data.error);
      }
      render();
    }
  }

  function beginInstall(id, mode) {
    if (!id) return;
    state.installError = '';
    state.installing[id] = mode === 'update' ? 'update' : 'use';
    render();
    post({ type: 'add', id: id, mode: state.installing[id] });
  }

  function handleAction(btn) {
    var action = btn.getAttribute('data-action');
    if (action === 'add') {
      beginInstall(btn.getAttribute('data-id'), btn.getAttribute('data-mode'));
    } else if (action === 'detail') {
      openDetail(btn.getAttribute('data-id'));
    } else if (action === 'category') {
      state.category = btn.getAttribute('data-value') || '';
      state.page = 1;
      render();
    } else if (action === 'page') {
      var page = Number(btn.getAttribute('data-page'));
      if (!page || page < 1) return;
      state.page = page;
      render();
      document.getElementById('content').scrollIntoView({ block: 'start' });
    } else if (action === 'clear') {
      state.query = '';
      state.category = '';
      state.position = '';
      state.page = 1;
      document.getElementById('search').value = '';
      render();
    } else if (action === 'dismiss') {
      state.installError = '';
      render();
    }
  }

  function onClick(e) {
    var btn = e.target.closest('[data-action]');
    if (!btn || btn.disabled) return;
    handleAction(btn);
  }

  document.getElementById('search').addEventListener('input', function (e) {
    state.query = e.target.value || '';
    state.page = 1;
    render();
  });
  document.getElementById('positionFilter').addEventListener('change', function (e) {
    state.position = e.target.value || '';
    state.page = 1;
    render();
  });
  document.getElementById('sortFilter').addEventListener('change', function (e) {
    state.sort = e.target.value || '';
    state.page = 1;
    render();
  });
  document.getElementById('manageBtn').addEventListener('click', function () {
    post({ type: 'manage' });
  });
  document.getElementById('drawerClose').addEventListener('click', closeDetail);
  document.getElementById('drawerBackdrop').addEventListener('click', closeDetail);
  document.addEventListener('keydown', function (e) {
    if (e.key === 'Escape') {
      closeDetail();
      return;
    }
    if (e.key === 'Enter' && e.target && e.target.classList && e.target.classList.contains('skill-card')) {
      openDetail(e.target.getAttribute('data-id'));
      return;
    }
    var typing = e.target && (e.target.tagName === 'INPUT' || e.target.tagName === 'SELECT');
    if (e.key === '/' && !typing && !state.detailId) {
      e.preventDefault();
      document.getElementById('search').focus();
    }
  });
  document.getElementById('app').addEventListener('click', onClick);
  document.getElementById('drawer').addEventListener('click', onClick);

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', function (event) {
      onHostMessage(event.data);
    });
  }

  window.applyThemeUpdate = applyThemeUpdate;
  post({ type: 'ready' });
})();
