(() => {
  const TerminalCtor = window.Terminal;
  const FitAddonCtor = (window.FitAddon && (window.FitAddon.FitAddon || window.FitAddon)) || window.FitAddon;
  const SearchAddonCtor = (window.SearchAddon && (window.SearchAddon.SearchAddon || window.SearchAddon)) || window.SearchAddon;

  if (typeof TerminalCtor !== "function") {
    post({ type: "log", message: "xterm Terminal constructor missing" });
    return;
  }

  let fontSize = 12;
  const term = new TerminalCtor({
    cursorBlink: true,
    fontFamily: 'Consolas, "Cascadia Mono", "Cascadia Code", monospace',
    fontSize,
    scrollback: 5000,
    allowProposedApi: true,
  });

  const fitAddon = typeof FitAddonCtor === "function" ? new FitAddonCtor() : null;
  const searchAddon = typeof SearchAddonCtor === "function" ? new SearchAddonCtor() : null;
  if (fitAddon) term.loadAddon(fitAddon);
  if (searchAddon) term.loadAddon(searchAddon);

  const host = document.getElementById("term");
  const searchBar = document.getElementById("searchBar");
  const searchInput = document.getElementById("searchInput");
  term.open(host);

  function post(msg) {
    try {
      if (window.chrome && window.chrome.webview && window.chrome.webview.postMessage) {
        window.chrome.webview.postMessage(msg);
      }
    } catch (_) {
      // ignore
    }
  }

  function fitAndNotify() {
    try {
      if (fitAddon) fitAddon.fit();
    } catch (_) {
      // ignore until cells measure
    }
    post({
      type: "resize",
      cols: term.cols,
      rows: term.rows,
    });
  }

  term.onData((data) => post({ type: "data", data }));
  term.onResize((size) => post({ type: "resize", cols: size.cols, rows: size.rows }));
  term.onTitleChange((title) => post({ type: "title", title: title || "" }));

  const ro = new ResizeObserver(() => fitAndNotify());
  ro.observe(host);

  function showSearch(visible) {
    searchBar.classList.toggle("visible", !!visible);
    if (visible) {
      searchInput.focus();
      searchInput.select();
    } else if (searchAddon && searchAddon.clearDecorations) {
      try { searchAddon.clearDecorations(); } catch (_) {}
      term.focus();
    }
  }

  function runSearch(direction) {
    if (!searchAddon) return;
    const query = searchInput.value || "";
    if (!query) return;
    try {
      if (direction < 0) searchAddon.findPrevious(query);
      else searchAddon.findNext(query);
    } catch (_) {
      // ignore
    }
  }

  document.getElementById("searchPrev").addEventListener("click", () => runSearch(-1));
  document.getElementById("searchNext").addEventListener("click", () => runSearch(1));
  document.getElementById("searchClose").addEventListener("click", () => showSearch(false));
  searchInput.addEventListener("keydown", (e) => {
    if (e.key === "Enter") {
      e.preventDefault();
      runSearch(e.shiftKey ? -1 : 1);
    } else if (e.key === "Escape") {
      e.preventDefault();
      showSearch(false);
    }
  });

  window.addEventListener("keydown", (e) => {
    const mod = e.ctrlKey || e.metaKey;
    if (mod && (e.key === "=" || e.key === "+")) {
      e.preventDefault();
      fontSize = Math.min(28, fontSize + 1);
      term.options.fontSize = fontSize;
      fitAndNotify();
    } else if (mod && e.key === "-") {
      e.preventDefault();
      fontSize = Math.max(8, fontSize - 1);
      term.options.fontSize = fontSize;
      fitAndNotify();
    } else if (mod && e.key === "0") {
      e.preventDefault();
      fontSize = 12;
      term.options.fontSize = fontSize;
      fitAndNotify();
    } else if (mod && (e.key === "f" || e.key === "F")) {
      e.preventDefault();
      showSearch(true);
    } else if (e.key === "Escape" && searchBar.classList.contains("visible")) {
      showSearch(false);
    }
  }, true);

  function applyTheme(theme) {
    if (!theme) return;
    term.options.theme = {
      background: theme.background || "#0C0C0C",
      foreground: theme.foreground || "#CCCCCC",
      cursor: theme.cursor || theme.foreground || "#CCCCCC",
      selectionBackground: theme.selectionBackground || "#264F78",
      black: theme.ansi && theme.ansi[0],
      red: theme.ansi && theme.ansi[1],
      green: theme.ansi && theme.ansi[2],
      yellow: theme.ansi && theme.ansi[3],
      blue: theme.ansi && theme.ansi[4],
      magenta: theme.ansi && theme.ansi[5],
      cyan: theme.ansi && theme.ansi[6],
      white: theme.ansi && theme.ansi[7],
      brightBlack: theme.ansi && theme.ansi[8],
      brightRed: theme.ansi && theme.ansi[9],
      brightGreen: theme.ansi && theme.ansi[10],
      brightYellow: theme.ansi && theme.ansi[11],
      brightBlue: theme.ansi && theme.ansi[12],
      brightMagenta: theme.ansi && theme.ansi[13],
      brightCyan: theme.ansi && theme.ansi[14],
      brightWhite: theme.ansi && theme.ansi[15],
    };
    if (theme.background) {
      document.body.style.background = theme.background;
    }
    if (theme.scrollThumb) {
      document.documentElement.style.setProperty("--scroll-thumb", theme.scrollThumb);
    }
  }

  function handleHostMessage(raw) {
    let msg = raw;
    if (typeof raw === "string") {
      try { msg = JSON.parse(raw); } catch (_) { return; }
    }
    if (!msg || typeof msg !== "object") return;
    switch (msg.type) {
      case "write":
        if (typeof msg.data === "string" && msg.data.length) term.write(msg.data);
        break;
      case "theme":
        applyTheme(msg.theme || msg);
        break;
      case "fontSize":
        if (typeof msg.size === "number" && msg.size > 0) {
          fontSize = msg.size;
          term.options.fontSize = fontSize;
          fitAndNotify();
        }
        break;
      case "clear":
        term.clear();
        term.reset();
        break;
      case "find":
        showSearch(true);
        if (typeof msg.query === "string") {
          searchInput.value = msg.query;
          runSearch(1);
        }
        break;
      case "findNext":
        runSearch(1);
        break;
      case "focus":
        term.focus();
        break;
      default:
        break;
    }
  }

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener("message", (e) => handleHostMessage(e.data));
  }

  // Initial fit after layout.
  requestAnimationFrame(() => {
    fitAndNotify();
    post({ type: "ready", cols: term.cols, rows: term.rows });
    term.focus();
  });
})();
