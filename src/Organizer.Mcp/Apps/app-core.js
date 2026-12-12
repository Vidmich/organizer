// Shared part of Organizer's MCP App pages, inlined into each page when it is served (see OrganizerApps):
// JSON-RPC with the host over postMessage (MCP Apps protocol 2026-01-26), the host's theme, size
// reporting, server tool calls and small DOM helpers. A page calls App.start({ onInput, onResult }).
"use strict";
const App = (() => {
  let nextId = 1;
  const pending = new Map();
  const handlers = {};
  let context = {};

  const post = (message) => window.parent.postMessage({ jsonrpc: "2.0", ...message }, "*");
  const request = (method, params) => new Promise((resolve, reject) => {
    const id = nextId++;
    pending.set(id, { resolve, reject });
    post({ id, method, params });
  });
  const notify = (method, params) => post({ method, params });

  window.addEventListener("message", (event) => {
    if (event.source !== window.parent) return;
    const m = event.data;
    if (!m || m.jsonrpc !== "2.0") return;
    if (m.method === undefined && m.id !== undefined) {
      const waiting = pending.get(m.id);
      if (!waiting) return;
      pending.delete(m.id);
      m.error ? waiting.reject(m.error) : waiting.resolve(m.result);
      return;
    }
    switch (m.method) {
      case "ui/notifications/tool-input": handlers.onInput && handlers.onInput((m.params && m.params.arguments) || {}); break;
      case "ui/notifications/tool-result": handlers.onResult && handlers.onResult(m.params); break;
      case "ui/notifications/tool-cancelled": handlers.onCancelled && handlers.onCancelled(m.params); break;
      case "ui/notifications/host-context-changed": applyContext(m.params); break;
      case "ui/resource-teardown": post({ id: m.id, result: {} }); break;
    }
  });

  // The host's theme: its variables override the page's fallbacks.
  function applyContext(changed) {
    if (!changed) return;
    context = { ...context, ...changed };
    if (changed.theme) document.documentElement.style.colorScheme = changed.theme;
    const variables = changed.styles && changed.styles.variables;
    if (variables) for (const [name, value] of Object.entries(variables)) if (value) document.documentElement.style.setProperty(name, value);
  }

  /** The tool's result as data: structured content, or the JSON text for clients that send only that. Null on an error. */
  function data(result) {
    if (!result || result.isError) return null;
    if (result.structuredContent !== undefined && result.structuredContent !== null) {
      const s = result.structuredContent;
      return s && typeof s === "object" && !Array.isArray(s) && Array.isArray(s.result) && Object.keys(s).length === 1 ? s.result : s;
    }
    const text = (result.content || []).filter(c => c.type === "text").map(c => c.text).join("");
    try { return JSON.parse(text); } catch { return null; }
  }

  /** The text of a result (an error message). */
  const text = (result) => ((result && result.content) || []).map(c => c.text || "").join(" ").trim();

  /** Calls a server tool through the host; resolves to its data, rejects with its error text. */
  async function callTool(name, args) {
    const result = await request("tools/call", { name, arguments: args });
    const value = data(result);
    if (value === null) throw new Error(text(result) || `${name} failed.`);
    return value;
  }

  /** Opens an organizer:// link through the host; false when the host does not open it. */
  async function openLink(url) {
    try { await request("ui/open-link", { url }); return true; } catch { return false; }
  }

  function el(tag, attrs, ...children) {
    const e = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v === undefined || v === null || v === false) continue;
      if (k === "class") e.className = v;
      else if (k.startsWith("on")) e.addEventListener(k.slice(2), v);
      else if (v === true) e.setAttribute(k, "");
      else e.setAttribute(k, v);
    }
    for (const child of children.flat()) if (child !== null && child !== undefined && child !== false) e.append(child);
    return e;
  }

  const statusColors = { planned: "#38bdf8", open: "#22c55e", "in-progress": "#f59e0b", resolved: "#8b5cf6", closed: "#6b7280", archived: "#a8a29e" };
  const priorityColors = { low: "#60a5fa", medium: "#94a3b8", high: "#fb923c", critical: "#ef4444" };
  const dot = (color) => el("span", { class: "dot", style: `background:${color || "#888"}` });
  const link = (item) => `organizer://${encodeURIComponent(item.project)}/${encodeURIComponent(item.list)}/${item.id}`;

  /** "3 min ago" from an ISO time; the exact time goes in a tooltip. */
  function ago(iso) {
    const t = new Date(iso), s = (Date.now() - t) / 1000;
    if (isNaN(s)) return "";
    if (s < 60) return "just now";
    if (s < 3600) return `${Math.floor(s / 60)} min ago`;
    if (s < 86400) return `${Math.floor(s / 3600)} h ago`;
    if (s < 86400 * 30) return `${Math.floor(s / 86400)} days ago`;
    return t.toLocaleDateString();
  }

  async function start(pageHandlers, info) {
    Object.assign(handlers, pageHandlers);
    try {
      const init = await request("ui/initialize", {
        appInfo: info || { name: "organizer", version: "1.0.0" },
        appCapabilities: { availableDisplayModes: ["inline"] },
        protocolVersion: "2026-01-26",
      });
      applyContext(init && init.hostContext);
    } finally {
      notify("ui/notifications/initialized", {});
    }
    const report = () => notify("ui/notifications/size-changed", { height: Math.ceil(document.documentElement.getBoundingClientRect().height) });
    new ResizeObserver(report).observe(document.body);
    report();
  }

  return { start, callTool, openLink, data, text, el, dot, link, ago, statusColors, priorityColors, context: () => context };
})();
