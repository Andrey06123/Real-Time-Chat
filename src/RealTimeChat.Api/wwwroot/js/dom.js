// Small DOM helpers. All user content goes through text nodes — never innerHTML.

/**
 * Creates an element. `attrs` supports: class, dataset, on<Event> handlers, html (trusted static markup only),
 * and any other attribute. Children may be strings, nodes, arrays, null/false (skipped).
 */
export function h(tag, attrs = {}, ...children) {
  const el = document.createElement(tag);
  for (const [key, value] of Object.entries(attrs ?? {})) {
    if (value === null || value === undefined || value === false) continue;
    if (key === "class") el.className = value;
    else if (key === "dataset") Object.assign(el.dataset, value);
    else if (key === "html") el.innerHTML = value;
    else if (key.startsWith("on") && typeof value === "function") el.addEventListener(key.slice(2).toLowerCase(), value);
    else if (value === true) el.setAttribute(key, "");
    else el.setAttribute(key, String(value));
  }
  append(el, children);
  return el;
}

function append(el, children) {
  for (const child of children) {
    if (child === null || child === undefined || child === false) continue;
    if (Array.isArray(child)) append(el, child);
    else el.append(child instanceof Node ? child : document.createTextNode(String(child)));
  }
}

const PALETTE = ["#5b5bd6", "#e5484d", "#12a594", "#f76b15", "#8e4ec6", "#0090ff", "#d6409f", "#46a758", "#ab6400", "#3e63dd"];

export function colorFor(text) {
  let hash = 0;
  for (const ch of text ?? "") hash = (hash * 31 + ch.charCodeAt(0)) | 0;
  return PALETTE[Math.abs(hash) % PALETTE.length];
}

/** Initials avatar with optional image overlay and presence dot. */
export function avatar(name, { url = null, online = null, size = "", room = false, roomIcon = "" } = {}) {
  const el = h("div", { class: `avatar ${size} ${room ? "room" : ""}`.trim() });
  if (room) {
    el.innerHTML = roomIcon;
  } else {
    el.style.background = colorFor(name);
    el.textContent = (name ?? "?").slice(0, 1);
    if (url) {
      const img = h("img", { src: url, alt: "", loading: "lazy", referrerpolicy: "no-referrer" });
      img.addEventListener("error", () => img.remove());
      el.append(img);
    }
  }
  if (online !== null) el.append(h("span", { class: `dot ${online ? "online" : ""}`, title: online ? "Online" : "Offline" }));
  return el;
}

const URL_RE = /(https?:\/\/[^\s<>"']+[^\s<>"'.,;:!?)\]])/g;

/** Renders message text with clickable http(s) links, safely. */
export function richText(text) {
  const frag = document.createDocumentFragment();
  let last = 0;
  for (const match of text.matchAll(URL_RE)) {
    if (match.index > last) frag.append(text.slice(last, match.index));
    frag.append(h("a", { href: match[0], target: "_blank", rel: "noopener noreferrer" }, match[0]));
    last = match.index + match[0].length;
  }
  if (last < text.length) frag.append(text.slice(last));
  return frag;
}

/** Renders `text` with case-insensitive matches of `query` wrapped in <mark>. */
export function highlight(text, query) {
  const frag = document.createDocumentFragment();
  if (!query) { frag.append(text); return frag; }
  const lower = text.toLowerCase();
  const q = query.toLowerCase();
  let i = 0;
  for (;;) {
    const j = lower.indexOf(q, i);
    if (j < 0) break;
    frag.append(text.slice(i, j), h("mark", {}, text.slice(j, j + q.length)));
    i = j + q.length;
  }
  frag.append(text.slice(i));
  return frag;
}

// ---------- Time formatting ----------
const timeFmt = new Intl.DateTimeFormat(undefined, { hour: "2-digit", minute: "2-digit" });
const dayFmt = new Intl.DateTimeFormat(undefined, { weekday: "long", month: "long", day: "numeric" });
const shortDateFmt = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric" });

export const formatTime = (iso) => timeFmt.format(new Date(iso));

export function sameDay(a, b) {
  const x = new Date(a), y = new Date(b);
  return x.getFullYear() === y.getFullYear() && x.getMonth() === y.getMonth() && x.getDate() === y.getDate();
}

export function formatDay(iso) {
  const d = new Date(iso);
  const today = new Date();
  const yesterday = new Date(); yesterday.setDate(today.getDate() - 1);
  if (sameDay(d, today)) return "Today";
  if (sameDay(d, yesterday)) return "Yesterday";
  return dayFmt.format(d);
}

/** Compact timestamp for the sidebar: time today, weekday this week, otherwise date. */
export function formatShort(iso) {
  const d = new Date(iso);
  const now = new Date();
  if (sameDay(d, now)) return timeFmt.format(d);
  if (now - d < 6 * 86400000) return d.toLocaleDateString(undefined, { weekday: "short" });
  return shortDateFmt.format(d);
}

export function formatLastSeen(iso) {
  if (!iso) return "Offline";
  const diff = (Date.now() - new Date(iso).getTime()) / 1000;
  if (diff < 60) return "Last seen just now";
  if (diff < 3600) return `Last seen ${Math.floor(diff / 60)} min ago`;
  if (diff < 86400) return `Last seen ${Math.floor(diff / 3600)} h ago`;
  return `Last seen ${shortDateFmt.format(new Date(iso))}`;
}

// ---------- Toasts ----------
export function toast(message, type = "info", ms = 3500) {
  let host = document.querySelector(".toasts");
  if (!host) {
    host = h("div", { class: "toasts", role: "status", "aria-live": "polite" });
    document.body.append(host);
  }
  const el = h("div", { class: `toast ${type === "error" ? "error" : ""}` }, message);
  host.append(el);
  setTimeout(() => el.remove(), ms);
}

export function debounce(fn, ms) {
  let t;
  return (...args) => { clearTimeout(t); t = setTimeout(() => fn(...args), ms); };
}
