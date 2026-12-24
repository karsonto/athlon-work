(function () {
  "use strict";
  if (window.__athlonRecord && window.__athlonRecord.__version === "1") return;

  function cssEscape(value) {
    if (window.CSS && typeof CSS.escape === "function") return CSS.escape(value);
    return String(value).replace(/[^a-zA-Z0-9_-]/g, "\\$&");
  }

  function visibleText(el) {
    var text = (el.innerText || el.textContent || "").replace(/\s+/g, " ").trim();
    return text.length > 80 ? text.slice(0, 79) + "…" : text;
  }

  function selectorFor(el) {
    if (!el || el.nodeType !== 1) return "";
    if (el.id) return "#" + cssEscape(el.id);
    var name = el.getAttribute("name");
    if (name) return el.tagName.toLowerCase() + "[name=\"" + name.replace(/"/g, "\\\"") + "\"]";
    var testId = el.getAttribute("data-testid") || el.getAttribute("data-test");
    if (testId) return "[data-testid=\"" + testId.replace(/"/g, "\\\"") + "\"]";
    var parts = [];
    var node = el;
    while (node && node.nodeType === 1 && parts.length < 5) {
      var part = node.tagName.toLowerCase();
      var parent = node.parentElement;
      if (parent) {
        var siblings = Array.prototype.filter.call(parent.children, function (child) {
          return child.tagName === node.tagName;
        });
        if (siblings.length > 1) part += ":nth-of-type(" + (siblings.indexOf(node) + 1) + ")";
      }
      parts.unshift(part);
      if (node.id) {
        parts[0] = "#" + cssEscape(node.id);
        break;
      }
      node = parent;
    }
    return parts.join(" > ");
  }

  function fieldValue(el) {
    if (!el) return "";
    var type = (el.getAttribute("type") || "").toLowerCase();
    if (type === "password" || type === "hidden") return "***";
    if (el.isContentEditable) return visibleText(el);
    if (typeof el.value === "string") return el.value;
    return "";
  }

  function describe(el) {
    if (!el || el.nodeType !== 1) el = document.body;
    return {
      role: el.getAttribute("role") || el.tagName.toLowerCase(),
      name: el.getAttribute("aria-label") || el.getAttribute("name") || el.getAttribute("placeholder") || "",
      text: visibleText(el),
      selector: selectorFor(el),
      value: fieldValue(el),
      inputType: (el.getAttribute("type") || "").toLowerCase()
    };
  }

  function post(payload) {
    if (!window.__athlonRecord.enabled) return;
    try {
      payload.source = "athlon-record";
      payload.url = location.href;
      payload.title = document.title || "";
      payload.t = Date.now();
      chrome.webview.postMessage(JSON.stringify(payload));
    } catch (e) {}
  }

  function onClick(e) {
    var info = describe(e.target);
    post({ kind: "action", action: "click", role: info.role, name: info.name, text: info.text, selector: info.selector });
  }

  function onChange(e) {
    var info = describe(e.target);
    post({
      kind: "action",
      action: "type",
      role: info.role,
      name: info.name,
      text: info.text,
      selector: info.selector,
      value: info.value,
      inputType: info.inputType
    });
  }

  function onKey(e) {
    if (e.key !== "Enter" && e.key !== "Escape" && e.key !== "Tab") return;
    var info = describe(e.target);
    post({ kind: "action", action: "press", role: info.role, name: info.name, text: info.text, selector: info.selector, value: e.key });
  }

  function onSubmit(e) {
    var info = describe(e.target);
    post({ kind: "action", action: "submit", role: info.role, name: info.name, text: info.text, selector: info.selector });
  }

  document.addEventListener("click", onClick, true);
  document.addEventListener("change", onChange, true);
  document.addEventListener("keydown", onKey, true);
  document.addEventListener("submit", onSubmit, true);

  window.__athlonRecord = {
    __version: "1",
    enabled: false,
    setEnabled: function (value) { window.__athlonRecord.enabled = !!value; }
  };
})();
