import { api, getSession, clearSession } from "./api.js";
import { createHub } from "./hub.js";
import { icons } from "./icons.js";
import { bindThemeToggle } from "./theme.js";
import {
  h, avatar, richText, highlight, formatTime, formatDay, formatShort, formatLastSeen, sameDay, toast, debounce,
} from "./dom.js";
import { newRoomModal, newDirectModal, browseRoomsModal, inviteModal, confirmDialog } from "./modals.js";

// ==========================================================================
// Bootstrapping
// ==========================================================================
const session = getSession();
if (!session) window.location.replace("/");

const me = session?.user;
const $ = (id) => document.getElementById(id);

const el = {
  app: $("app"),
  convList: $("conv-list"),
  convFilter: $("conv-filter"),
  welcome: $("welcome"),
  chatView: $("chat-view"),
  chatAvatar: $("chat-avatar"),
  chatName: $("chat-name"),
  chatSubtitle: $("chat-subtitle"),
  messages: $("messages"),
  messagesInner: $("messages-inner"),
  sentinel: $("load-sentinel"),
  typing: $("typing"),
  composer: $("composer"),
  composerInput: $("composer-input"),
  members: $("members"),
  membersTitle: $("members-title"),
  membersList: $("members-list"),
  membersFooter: $("members-footer"),
  searchBar: $("search-bar"),
  searchInput: $("search-input"),
  searchResults: $("search-results"),
  banner: $("conn-banner"),
  connDot: $("conn-dot"),
  connText: $("conn-text"),
};

const GROUP_WINDOW_MS = 5 * 60 * 1000;
const TYPING_THROTTLE_MS = 3000;
const TYPING_IDLE_MS = 4000;
const TYPING_EXPIRE_MS = 6000;
const LAST_CONV_KEY = "rtc.lastConversation";

// ==========================================================================
// State
// ==========================================================================
const state = {
  conversations: new Map(), // id -> ConversationSummaryDto
  activeId: null,
  detail: null,             // ConversationDetailDto of the active conversation
  messages: [],             // MessageDto[] of the active conversation (oldest first)
  hasMore: false,
  cursor: null,
  loadingOlder: false,
  ready: false,             // initial scroll done; enables infinite scroll
  online: new Set(),        // user ids known to be online
  typing: new Map(),        // conversationId -> Map(userId -> { username, timer })
  editingId: null,
  editDraft: "",
  filter: "",
  membersOpen: window.matchMedia("(min-width: 1101px)").matches,
  loadToken: 0,             // guards against out-of-order async loads when switching conversations
};

let typingSentAt = 0;
let typingIdleTimer = null;

// ==========================================================================
// Hub
// ==========================================================================
const hub = createHub(() => getSession()?.token ?? "", {
  MessageReceived: onMessageReceived,
  MessageEdited: onMessageEdited,
  MessageDeleted: onMessageDeleted,
  UserTyping: onUserTyping,
  UserOnline: (p) => setPresence(p.userId, true, p.lastSeenAt),
  UserOffline: (p) => setPresence(p.userId, false, p.lastSeenAt),
  ReadReceipt: onReadReceipt,
  ConversationAdded: onConversationAdded,
  ConversationRemoved: onConversationRemoved,
  MemberJoined: onMembershipChanged,
  MemberLeft: onMembershipChanged,
}, onConnectionState);

function onConnectionState(status, resumed) {
  const labels = { connecting: "Connecting…", connected: "Online", reconnecting: "Reconnecting…", disconnected: "Offline — retrying" };
  el.connText.textContent = labels[status];
  el.connDot.className = `status-dot ${status === "connected" ? "online" : status === "reconnecting" || status === "connecting" ? "reconnecting" : ""}`;
  el.banner.hidden = status === "connected" || status === "connecting";
  el.banner.textContent = labels[status];

  // The server never sends our own presence to us, so track it from the connection state.
  if (status === "connected") state.online.add(me.id); else state.online.delete(me.id);
  renderHeader();
  renderMembers();

  // After a reconnect we may have missed events: resync everything.
  if (status === "connected" && resumed) resync();
}

async function resync() {
  await loadConversations();
  if (state.activeId && state.conversations.has(state.activeId)) {
    await openConversation(state.activeId, { keepPanels: true });
  }
}

// ==========================================================================
// Conversations sidebar
// ==========================================================================
async function loadConversations() {
  try {
    const list = await api.conversations();
    state.conversations = new Map(list.map((c) => [c.id, c]));
    for (const c of list) {
      if (c.otherUserId) {
        if (c.isOtherOnline) state.online.add(c.otherUserId); else state.online.delete(c.otherUserId);
      }
    }
    renderSidebar();
  } catch (err) {
    toast(err.message, "error");
  }
}

function sortedConversations() {
  return [...state.conversations.values()].sort((a, b) =>
    new Date(b.lastMessage?.createdAt ?? b.createdAt) - new Date(a.lastMessage?.createdAt ?? a.createdAt));
}

function conversationAvatar(c, size = "") {
  if (c.type === "Direct") return avatar(c.name, { url: c.avatarUrl, online: state.online.has(c.otherUserId), size });
  return avatar(c.name, { room: true, roomIcon: icons.hash, size });
}

function previewText(c) {
  const m = c.lastMessage;
  if (!m) return c.type === "Direct" ? "Say hello 👋" : "No messages yet";
  const who = m.senderId === me.id ? "You: " : c.type === "Direct" ? "" : `${m.senderUsername}: `;
  return who + (m.isDeleted ? "message deleted" : m.content.replace(/\s+/g, " "));
}

function renderSidebar() {
  const filter = state.filter.toLowerCase();
  const items = sortedConversations().filter((c) => !filter || c.name.toLowerCase().includes(filter));

  if (!items.length) {
    el.convList.replaceChildren(h("div", { class: "empty" },
      state.conversations.size ? "No conversations match your filter." : "No conversations yet. Create a room or browse public rooms."));
  } else {
    const rooms = items.filter((c) => c.type !== "Direct");
    const directs = items.filter((c) => c.type === "Direct");
    el.convList.replaceChildren(
      rooms.length ? h("div", { class: "section-label" }, "Rooms") : null,
      ...rooms.map(renderConversationItem),
      directs.length ? h("div", { class: "section-label" }, "Direct messages") : null,
      ...directs.map(renderConversationItem));
  }

  const totalUnread = [...state.conversations.values()].reduce((n, c) => n + c.unreadCount, 0);
  document.title = totalUnread ? `(${totalUnread}) Real-Time Chat` : "Real-Time Chat";
}

function renderConversationItem(c) {
  const unread = c.unreadCount > 0 && c.id !== state.activeId;
  return h("button", {
    class: `conv-item ${c.id === state.activeId ? "active" : ""} ${unread ? "unread" : ""}`,
    type: "button",
    "aria-current": c.id === state.activeId ? "true" : null,
    onclick: () => openConversation(c.id),
  },
  conversationAvatar(c),
  h("div", { class: "conv-body" },
    h("div", { class: "conv-top" },
      h("span", { class: "conv-name" }, c.name),
      c.type === "PrivateRoom" ? h("span", { class: "lock", html: icons.lock, title: "Private room" }) : null,
      h("span", { class: "conv-time" }, formatShort(c.lastMessage?.createdAt ?? c.createdAt))),
    h("div", { class: "conv-bottom" },
      h("span", { class: "conv-preview" }, typingSummary(c.id) ?? previewText(c)),
      unread ? h("span", { class: "badge", "aria-label": `${c.unreadCount} unread` }, c.unreadCount > 99 ? "99+" : c.unreadCount) : null)));
}

function upsertConversation(summary) {
  state.conversations.set(summary.id, summary);
  if (summary.otherUserId && summary.isOtherOnline) state.online.add(summary.otherUserId);
  renderSidebar();
}

// ==========================================================================
// Opening a conversation
// ==========================================================================
async function openConversation(id, { keepPanels = false } = {}) {
  const token = ++state.loadToken;
  const switching = state.activeId !== id;

  state.activeId = id;
  try { localStorage.setItem(LAST_CONV_KEY, id); } catch { /* storage unavailable */ }

  if (switching) {
    state.messages = [];
    state.detail = null;
    state.editingId = null;
    state.ready = false;
    closeSearch();
    el.composerInput.value = "";
    autoGrow();
  }

  el.welcome.hidden = true;
  el.chatView.hidden = false;
  el.members.hidden = false;
  if (!keepPanels) el.app.classList.remove("sidebar-open");
  applyMembersPanel();
  renderSidebar();
  renderHeader();

  try {
    const [detail, page] = await Promise.all([api.conversation(id), api.messages(id)]);
    if (token !== state.loadToken) return;

    state.detail = detail;
    for (const m of detail.members) {
      if (m.isOnline) state.online.add(m.userId); else state.online.delete(m.userId);
    }
    if (hub.connected) state.online.add(me.id);
    state.messages = page.items;
    state.hasMore = page.hasMore;
    state.cursor = page.nextCursor;
    state.ready = false;

    renderHeader();
    renderMembers();
    renderMessages();
    renderTyping();
    scrollToBottom();
    requestAnimationFrame(() => { state.ready = true; maybeMarkRead(); });
    if (switching && window.matchMedia("(min-width: 761px)").matches) el.composerInput.focus();
  } catch (err) {
    if (token !== state.loadToken) return;
    toast(err.message, "error");
    if (err.status === 403 || err.status === 404) {
      state.conversations.delete(id);
      closeConversation();
    }
  }
}

function closeConversation() {
  state.activeId = null;
  state.detail = null;
  state.messages = [];
  try { localStorage.removeItem(LAST_CONV_KEY); } catch { /* storage unavailable */ }
  el.chatView.hidden = true;
  el.members.hidden = true;
  el.welcome.hidden = false;
  el.app.classList.remove("members-open");
  renderSidebar();
}

function renderHeader() {
  const c = state.conversations.get(state.activeId);
  if (!c) return;
  el.chatAvatar.replaceChildren(conversationAvatar(c, "lg"));
  el.chatName.textContent = c.type === "Direct" ? c.name : `# ${c.name}`;

  let subtitle;
  if (c.type === "Direct") {
    const other = state.detail?.members.find((m) => m.userId === c.otherUserId);
    subtitle = state.online.has(c.otherUserId) ? "Online" : formatLastSeen(other?.lastSeenAt);
  } else {
    const members = state.detail?.members ?? [];
    const online = members.filter((m) => state.online.has(m.userId)).length;
    const count = members.length || c.memberCount;
    subtitle = `${c.type === "PrivateRoom" ? "Private" : "Public"} room · ${count} member${count === 1 ? "" : "s"}${members.length ? ` · ${online} online` : ""}`;
  }
  el.chatSubtitle.textContent = subtitle;
}

// ==========================================================================
// Messages
// ==========================================================================
function isNearBottom(threshold = 120) {
  const m = el.messages;
  return m.scrollHeight - m.scrollTop - m.clientHeight < threshold;
}

function scrollToBottom() {
  el.messages.scrollTop = el.messages.scrollHeight;
}

function renderMessages() {
  const nodes = [];
  if (!state.hasMore) {
    nodes.push(h("div", { class: "history-start" }, state.messages.length ? "This is the beginning of the conversation." : "No messages yet — say something!"));
  } else if (state.loadingOlder) {
    nodes.push(h("div", { class: "loading-older" }, "Loading older messages…"));
  }

  const lastOwn = [...state.messages].reverse().find((m) => m.senderId === me.id && !m.isDeleted);
  let prev = null;

  for (const msg of state.messages) {
    if (!prev || !sameDay(prev.createdAt, msg.createdAt)) {
      nodes.push(h("div", { class: "day-separator" }, formatDay(msg.createdAt)));
      prev = null;
    }
    const grouped = prev && prev.senderId === msg.senderId && !prev.isDeleted
      && new Date(msg.createdAt) - new Date(prev.createdAt) < GROUP_WINDOW_MS;
    nodes.push(renderMessage(msg, grouped, msg === lastOwn));
    prev = msg;
  }
  el.messagesInner.replaceChildren(...nodes);
}

function renderMessage(msg, grouped, isLastOwn) {
  const own = msg.senderId === me.id;
  const editing = state.editingId === msg.id;

  let content;
  if (msg.isDeleted) {
    content = h("div", { class: "bubble" }, "This message was deleted");
  } else if (editing) {
    content = renderEditBox(msg);
  } else {
    content = h("div", { class: "bubble" }, richText(msg.content));
  }

  const actions = own && !msg.isDeleted && !editing
    ? h("div", { class: "msg-actions" },
        h("button", { type: "button", title: "Edit", "aria-label": "Edit message", html: icons.edit, onclick: () => startEdit(msg) }),
        h("button", { type: "button", class: "danger", title: "Delete", "aria-label": "Delete message", html: icons.trash, onclick: () => deleteMessage(msg) }))
    : null;

  return h("div", {
    class: `msg ${own ? "own" : ""} ${grouped ? "grouped" : ""} ${msg.isDeleted ? "deleted" : ""}`,
    dataset: { id: msg.id },
  },
  avatar(msg.senderUsername, { url: msg.senderAvatarUrl, size: "sm" }),
  h("div", { class: "msg-col" },
    h("div", { class: "msg-meta" },
      h("span", { class: "msg-author" }, own ? "You" : msg.senderUsername),
      h("time", { class: "msg-time", datetime: msg.createdAt, title: new Date(msg.createdAt).toLocaleString() }, formatTime(msg.createdAt))),
    content,
    msg.editedAt && !msg.isDeleted && !editing
      ? h("div", { class: "edited", title: new Date(msg.editedAt).toLocaleString() }, "edited")
      : null,
    isLastOwn ? renderSeen(msg) : null),
  actions);
}

function renderSeen(msg) {
  const readers = (state.detail?.members ?? [])
    .filter((m) => m.userId !== me.id && (m.lastReadMessageId ?? 0) >= msg.id);
  if (!readers.length) return null;
  const c = state.conversations.get(state.activeId);
  const text = c?.type === "Direct"
    ? "Seen"
    : `Seen by ${readers.slice(0, 3).map((r) => r.username).join(", ")}${readers.length > 3 ? ` +${readers.length - 3}` : ""}`;
  return h("div", { class: "seen" }, text);
}

function renderEditBox(msg) {
  const textarea = h("textarea", { class: "input", "aria-label": "Edit message", maxlength: "4000" });
  textarea.value = state.editDraft;
  textarea.addEventListener("input", () => { state.editDraft = textarea.value; });
  textarea.addEventListener("keydown", (e) => {
    if (e.key === "Enter" && !e.shiftKey) { e.preventDefault(); saveEdit(msg); }
    if (e.key === "Escape") { e.preventDefault(); cancelEdit(); }
  });
  queueMicrotask(() => { textarea.focus(); textarea.setSelectionRange(textarea.value.length, textarea.value.length); });
  return h("div", { class: "edit-box" },
    textarea,
    h("div", { class: "row" },
      h("span", {}, "Enter to save · Esc to cancel"),
      h("button", { class: "btn btn-ghost btn-sm", type: "button", onclick: cancelEdit }, "Cancel"),
      h("button", { class: "btn btn-sm", type: "button", onclick: () => saveEdit(msg) }, "Save")));
}

function rerenderPreservingScroll() {
  const atBottom = isNearBottom();
  const top = el.messages.scrollTop;
  renderMessages();
  if (atBottom) scrollToBottom(); else el.messages.scrollTop = top;
}

function startEdit(msg) {
  state.editingId = msg.id;
  state.editDraft = msg.content;
  rerenderPreservingScroll();
}

function cancelEdit() {
  state.editingId = null;
  state.editDraft = "";
  rerenderPreservingScroll();
  el.composerInput.focus();
}

async function saveEdit(msg) {
  const content = state.editDraft.trim();
  if (!content) { toast("Message cannot be empty.", "error"); return; }
  if (content === msg.content) { cancelEdit(); return; }
  try {
    const updated = await hub.invoke("EditMessage", msg.id, content);
    state.editingId = null;
    state.editDraft = "";
    onMessageEdited(updated);
  } catch (err) {
    toast(err.message, "error");
  }
}

async function deleteMessage(msg) {
  const ok = await confirmDialog({ title: "Delete message?", message: "This message will be removed for everyone.", confirmText: "Delete", danger: true });
  if (!ok) return;
  try {
    await hub.invoke("DeleteMessage", msg.id);
  } catch (err) {
    toast(err.message, "error");
  }
}

// ---------- Infinite scroll ----------
const olderObserver = new IntersectionObserver((entries) => {
  if (entries.some((e) => e.isIntersecting)) loadOlder();
}, { root: el.messages, rootMargin: "200px 0px 0px 0px" });
olderObserver.observe(el.sentinel);

async function loadOlder() {
  if (!state.ready || !state.hasMore || state.loadingOlder || !state.activeId) return;
  const id = state.activeId;
  const token = state.loadToken;
  state.loadingOlder = true;
  renderMessagesKeepingAnchor();

  try {
    const page = await api.messages(id, state.cursor);
    if (token !== state.loadToken) return;
    const known = new Set(state.messages.map((m) => m.id));
    state.messages = [...page.items.filter((m) => !known.has(m.id)), ...state.messages];
    state.hasMore = page.hasMore;
    state.cursor = page.nextCursor;
  } catch (err) {
    toast(err.message, "error");
  } finally {
    if (token === state.loadToken) {
      state.loadingOlder = false;
      renderMessagesKeepingAnchor();
    }
  }
}

/** Re-renders while keeping the visible content stationary (content is being added above). */
function renderMessagesKeepingAnchor() {
  const before = el.messages.scrollHeight - el.messages.scrollTop;
  renderMessages();
  el.messages.scrollTop = el.messages.scrollHeight - before;
}

// ---------- Hub event handlers ----------
function onMessageReceived(msg) {
  const c = state.conversations.get(msg.conversationId);
  if (!c) {
    // A conversation we don't know yet (e.g. a brand new DM): fetch its summary.
    api.summary(msg.conversationId).then(upsertConversation).catch(() => {});
    return;
  }

  c.lastMessage = msg;
  clearTyping(msg.conversationId, msg.senderId);

  if (msg.conversationId === state.activeId) {
    if (!state.messages.some((m) => m.id === msg.id)) {
      const stick = isNearBottom() || msg.senderId === me.id;
      state.messages.push(msg);
      renderMessages();
      if (stick) scrollToBottom();
    }
    if (msg.senderId === me.id) c.lastReadMessageId = Math.max(c.lastReadMessageId ?? 0, msg.id);
    else maybeMarkRead();
  } else if (msg.senderId !== me.id) {
    c.unreadCount += 1;
  }
  renderSidebar();
}

function onMessageEdited(msg) {
  const c = state.conversations.get(msg.conversationId);
  if (c?.lastMessage?.id === msg.id) { c.lastMessage = msg; renderSidebar(); }
  if (msg.conversationId !== state.activeId) return;
  const i = state.messages.findIndex((m) => m.id === msg.id);
  if (i >= 0) {
    state.messages[i] = msg;
    rerenderPreservingScroll();
  }
}

function onMessageDeleted({ conversationId, messageId }) {
  const c = state.conversations.get(conversationId);
  if (c?.lastMessage?.id === messageId) {
    c.lastMessage = { ...c.lastMessage, isDeleted: true, content: "" };
    renderSidebar();
  }
  if (conversationId !== state.activeId) {
    // Unread counts exclude deleted messages; refresh the summary to stay accurate.
    if (c && c.unreadCount > 0) api.summary(conversationId).then(upsertConversation).catch(() => {});
    return;
  }
  const msg = state.messages.find((m) => m.id === messageId);
  if (msg) {
    msg.isDeleted = true;
    msg.content = "";
    if (state.editingId === messageId) state.editingId = null;
    rerenderPreservingScroll();
  }
}

function onReadReceipt({ conversationId, userId, messageId }) {
  if (userId === me.id) {
    // Read in another tab: clear the badge here too.
    const c = state.conversations.get(conversationId);
    if (c) {
      c.lastReadMessageId = Math.max(c.lastReadMessageId ?? 0, messageId);
      if (conversationId !== state.activeId) api.summary(conversationId).then(upsertConversation).catch(() => {});
    }
    return;
  }
  if (conversationId !== state.activeId || !state.detail) return;
  const member = state.detail.members.find((m) => m.userId === userId);
  if (member && (member.lastReadMessageId ?? 0) < messageId) {
    member.lastReadMessageId = messageId;
    rerenderPreservingScroll();
  }
}

async function onConversationAdded(conversationId) {
  try {
    const summary = await api.summary(conversationId);
    const isNew = !state.conversations.has(conversationId);
    upsertConversation(summary);
    // Creators are admins and already see their room; only notify people who were added by someone else.
    if (isNew && summary.type !== "Direct" && summary.myRole !== "Admin") toast(`You were added to #${summary.name}`);
  } catch { /* ignore */ }
}

function onConversationRemoved(conversationId) {
  const c = state.conversations.get(conversationId);
  state.conversations.delete(conversationId);
  if (conversationId === state.activeId) {
    closeConversation();
    if (c) toast(`You are no longer a member of ${c.type === "Direct" ? c.name : `#${c.name}`}.`);
  }
  renderSidebar();
}

const refreshActiveDetail = debounce(async () => {
  if (!state.activeId) return;
  const id = state.activeId;
  try {
    const [detail, summary] = await Promise.all([api.conversation(id), api.summary(id)]);
    if (id !== state.activeId) return;
    state.detail = detail;
    state.conversations.set(id, summary);
    renderHeader();
    renderMembers();
    renderSidebar();
  } catch { /* ignore: membership may have been revoked */ }
}, 150);

function onMembershipChanged({ conversationId, userId }) {
  if (userId === me.id) return; // handled by ConversationAdded/Removed
  const c = state.conversations.get(conversationId);
  if (conversationId === state.activeId) refreshActiveDetail();
  else if (c) api.summary(conversationId).then(upsertConversation).catch(() => {});
}

// ---------- Read tracking ----------
function maybeMarkRead() {
  if (!state.ready || !state.activeId || document.visibilityState !== "visible" || !isNearBottom(60)) return;
  const c = state.conversations.get(state.activeId);
  const last = state.messages[state.messages.length - 1];
  if (!c || !last) return;

  const alreadyRead = (c.lastReadMessageId ?? 0) >= last.id;
  if (alreadyRead && c.unreadCount === 0) return;

  c.unreadCount = 0;
  c.lastReadMessageId = Math.max(c.lastReadMessageId ?? 0, last.id);
  renderSidebar();
  if (!alreadyRead && hub.connected) {
    hub.invoke("MarkAsRead", state.activeId, last.id).catch(() => {});
  }
}

el.messages.addEventListener("scroll", debounce(maybeMarkRead, 150));
document.addEventListener("visibilitychange", maybeMarkRead);
window.addEventListener("focus", maybeMarkRead);

// ==========================================================================
// Composer & typing
// ==========================================================================
function autoGrow() {
  const t = el.composerInput;
  t.style.height = "auto";
  t.style.height = `${Math.min(t.scrollHeight, 160)}px`;
}

function notifyTyping() {
  if (!state.activeId) return;
  const now = Date.now();
  if (now - typingSentAt > TYPING_THROTTLE_MS) {
    typingSentAt = now;
    hub.send("StartTyping", state.activeId);
  }
  clearTimeout(typingIdleTimer);
  const id = state.activeId;
  typingIdleTimer = setTimeout(() => stopTyping(id), TYPING_IDLE_MS);
}

function stopTyping(conversationId = state.activeId) {
  clearTimeout(typingIdleTimer);
  if (typingSentAt && conversationId) hub.send("StopTyping", conversationId);
  typingSentAt = 0;
}

el.composerInput.addEventListener("input", () => {
  autoGrow();
  if (el.composerInput.value.trim()) notifyTyping(); else stopTyping();
});

el.composerInput.addEventListener("keydown", (e) => {
  if (e.key === "Enter" && !e.shiftKey && !e.isComposing) {
    e.preventDefault();
    el.composer.requestSubmit();
  } else if (e.key === "ArrowUp" && !el.composerInput.value) {
    // Quick-edit your last message, like most chat apps.
    const last = [...state.messages].reverse().find((m) => m.senderId === me.id && !m.isDeleted);
    if (last) { e.preventDefault(); startEdit(last); }
  }
});

el.composer.addEventListener("submit", async (e) => {
  e.preventDefault();
  const content = el.composerInput.value.trim();
  if (!content || !state.activeId) return;
  if (!hub.connected) { toast("You are offline. Your message was not sent.", "error"); return; }

  const id = state.activeId;
  el.composerInput.value = "";
  autoGrow();
  stopTyping(id);

  try {
    const msg = await hub.invoke("SendMessage", id, content);
    onMessageReceived(msg); // in case the group broadcast arrives late
  } catch (err) {
    toast(err.message, "error");
    if (!el.composerInput.value) { el.composerInput.value = content; autoGrow(); }
  }
});

function onUserTyping({ conversationId, userId, username, isTyping }) {
  if (userId === me.id) return;
  if (isTyping) {
    let map = state.typing.get(conversationId);
    if (!map) state.typing.set(conversationId, (map = new Map()));
    clearTimeout(map.get(userId)?.timer);
    map.set(userId, { username, timer: setTimeout(() => clearTyping(conversationId, userId), TYPING_EXPIRE_MS) });
  } else {
    clearTyping(conversationId, userId, false);
  }
  renderTyping();
  renderSidebar();
}

function clearTyping(conversationId, userId, render = true) {
  const map = state.typing.get(conversationId);
  if (!map?.has(userId)) return;
  clearTimeout(map.get(userId).timer);
  map.delete(userId);
  if (!map.size) state.typing.delete(conversationId);
  if (render) { renderTyping(); renderSidebar(); }
}

function typingNames(conversationId) {
  return [...(state.typing.get(conversationId)?.values() ?? [])].map((t) => t.username);
}

function typingSummary(conversationId) {
  const names = typingNames(conversationId);
  if (!names.length) return null;
  return names.length === 1 ? `${names[0]} is typing…` : "Several people are typing…";
}

function renderTyping() {
  const names = typingNames(state.activeId);
  if (!names.length) { el.typing.replaceChildren(); return; }
  const text = names.length === 1 ? `${names[0]} is typing`
    : names.length === 2 ? `${names[0]} and ${names[1]} are typing`
    : "Several people are typing";
  el.typing.replaceChildren(h("span", { class: "typing-dots", "aria-hidden": "true" }, h("i"), h("i"), h("i")), text);
}

// ==========================================================================
// Members panel & presence
// ==========================================================================
function setPresence(userId, online, lastSeenAt) {
  if (online) state.online.add(userId); else state.online.delete(userId);
  const member = state.detail?.members.find((m) => m.userId === userId);
  if (member) { member.isOnline = online; if (lastSeenAt) member.lastSeenAt = lastSeenAt; }
  renderSidebar();
  renderHeader();
  renderMembers();
}

function applyMembersPanel() {
  el.app.classList.toggle("members-open", state.membersOpen && !!state.activeId);
  $("members-toggle").classList.toggle("active", state.membersOpen);
}

function renderMembers() {
  const d = state.detail;
  const c = state.conversations.get(state.activeId);
  if (!d || !c) { el.membersList.replaceChildren(); el.membersFooter.replaceChildren(); return; }

  const myRole = d.members.find((m) => m.userId === me.id)?.role;
  const isAdmin = myRole === "Admin";
  const isRoom = d.type !== "Direct";

  const members = [...d.members].sort((a, b) =>
    (b.role === "Admin") - (a.role === "Admin")
    || state.online.has(b.userId) - state.online.has(a.userId)
    || a.username.localeCompare(b.username));

  el.membersTitle.textContent = `Members · ${members.length}`;
  el.membersList.replaceChildren(...members.map((m) => {
    const online = state.online.has(m.userId);
    const canRemove = isRoom && isAdmin && m.userId !== me.id;
    return h("div", { class: "member" },
      avatar(m.username, { url: m.avatarUrl, online, size: "sm" }),
      h("div", { class: "member-info" },
        h("div", { class: "member-name" }, m.userId === me.id ? `${m.username} (you)` : m.username),
        h("div", { class: "member-sub" }, online ? "Online" : formatLastSeen(m.lastSeenAt))),
      isRoom && m.role === "Admin" ? h("span", { class: "role-tag" }, "Admin") : null,
      m.userId !== me.id && isRoom
        ? h("button", { class: "icon-btn", type: "button", title: `Message ${m.username}`, "aria-label": `Message ${m.username}`, html: icons.message, onclick: () => startDirect(m.userId) })
        : null,
      canRemove
        ? h("button", { class: "icon-btn remove", type: "button", title: `Remove ${m.username}`, "aria-label": `Remove ${m.username}`, html: icons.userMinus, onclick: () => removeMember(m) })
        : null);
  }));

  const footer = [];
  if (isRoom && (d.type === "PublicRoom" || isAdmin)) {
    footer.push(h("button", { class: "btn btn-ghost btn-block", type: "button", onclick: () => inviteModal(d.id, d.members.map((m) => m.userId), (added) => {
      toast(added.length ? `Invited ${added.length} ${added.length === 1 ? "person" : "people"}.` : "Everyone selected is already a member.");
      refreshActiveDetail();
    }) }, h("span", { html: icons.userPlus, style: "display:inline-grid;width:18px" }), "Invite people"));
  }
  if (isRoom) {
    footer.push(h("button", { class: "btn btn-ghost btn-block", type: "button", onclick: leaveRoom },
      h("span", { html: icons.door, style: "display:inline-grid;width:18px" }), "Leave room"));
  }
  el.membersFooter.replaceChildren(...footer);
  el.membersFooter.hidden = footer.length === 0;
}

async function removeMember(member) {
  const ok = await confirmDialog({ title: `Remove ${member.username}?`, message: `${member.username} will lose access to this room.`, confirmText: "Remove", danger: true });
  if (!ok) return;
  try {
    await api.removeMember(state.activeId, member.userId);
    refreshActiveDetail();
  } catch (err) {
    toast(err.message, "error");
  }
}

async function leaveRoom() {
  const c = state.conversations.get(state.activeId);
  if (!c) return;
  const ok = await confirmDialog({ title: `Leave #${c.name}?`, message: c.type === "PrivateRoom" ? "You will need a new invitation to rejoin." : "You can rejoin from Browse rooms.", confirmText: "Leave", danger: true });
  if (!ok) return;
  try {
    await api.leave(c.id);
    onConversationRemoved(c.id);
  } catch (err) {
    toast(err.message, "error");
  }
}

async function startDirect(userId) {
  try {
    const summary = await api.direct(userId);
    upsertConversation(summary);
    openConversation(summary.id);
  } catch (err) {
    toast(err.message, "error");
  }
}

// ==========================================================================
// Message search
// ==========================================================================
function openSearch() {
  el.searchBar.hidden = false;
  $("search-toggle").classList.add("active");
  el.searchInput.focus();
}

function closeSearch() {
  el.searchBar.hidden = true;
  el.searchResults.hidden = true;
  el.searchInput.value = "";
  $("search-toggle").classList.remove("active");
}

const runSearch = debounce(async () => {
  const q = el.searchInput.value.trim();
  const id = state.activeId;
  if (!q || !id) { el.searchResults.hidden = true; return; }
  try {
    const results = await api.searchMessages(id, q);
    if (id !== state.activeId || el.searchInput.value.trim() !== q) return;
    el.searchResults.hidden = false;
    el.searchResults.replaceChildren(...(results.length
      ? results.map((m) => h("div", { class: "search-result" },
          h("div", { class: "meta" }, `${m.senderUsername} · ${formatDay(m.createdAt)} ${formatTime(m.createdAt)}`),
          h("div", {}, highlight(m.content, q))))
      : [h("div", { class: "empty" }, "No messages found.")]));
  } catch (err) {
    toast(err.message, "error");
  }
}, 300);

el.searchInput.addEventListener("input", runSearch);
el.searchInput.addEventListener("keydown", (e) => { if (e.key === "Escape") closeSearch(); });

// ==========================================================================
// Chrome: buttons, theme, responsive panels
// ==========================================================================
function setIcon(id, icon, label) {
  const b = $(id);
  b.innerHTML = icon;
  if (label) b.append(document.createTextNode(label));
}

setIcon("logout-btn", icons.logout);
setIcon("new-room-btn", icons.plus, "Room");
setIcon("new-dm-btn", icons.message, "DM");
setIcon("browse-btn", icons.compass, "Browse");
setIcon("open-sidebar", icons.menu);
setIcon("search-toggle", icons.search);
setIcon("search-close", icons.close);
setIcon("members-toggle", icons.users);
setIcon("members-close", icons.close);
setIcon("send-btn", icons.send);
$("welcome-logo").innerHTML = icons.logo;
for (const b of document.querySelectorAll(".sidebar-actions svg")) b.style.cssText = "width:16px;height:16px";
bindThemeToggle($("theme-toggle"));

$("me-avatar").replaceChildren(avatar(me?.username, { url: me?.avatarUrl }));
$("me-name").textContent = me?.username ?? "";

$("logout-btn").addEventListener("click", async () => {
  clearSession();
  try { await hub.stop(); } catch { /* ignore */ }
  window.location.replace("/");
});

const openSummary = (summary) => { upsertConversation(summary); openConversation(summary.id); };
$("new-room-btn").addEventListener("click", () => newRoomModal(openSummary));
$("new-dm-btn").addEventListener("click", () => newDirectModal(openSummary));
$("browse-btn").addEventListener("click", () => browseRoomsModal(openSummary));

$("search-toggle").addEventListener("click", () => (el.searchBar.hidden ? openSearch() : closeSearch()));
$("search-close").addEventListener("click", closeSearch);

$("members-toggle").addEventListener("click", () => { state.membersOpen = !state.membersOpen; applyMembersPanel(); });
$("members-close").addEventListener("click", () => { state.membersOpen = false; applyMembersPanel(); });

$("open-sidebar").addEventListener("click", () => el.app.classList.add("sidebar-open"));
$("welcome-open-sidebar").addEventListener("click", () => el.app.classList.add("sidebar-open"));
$("scrim").addEventListener("click", () => {
  el.app.classList.remove("sidebar-open");
  if (!window.matchMedia("(min-width: 1101px)").matches) { state.membersOpen = false; applyMembersPanel(); }
});

el.convFilter.addEventListener("input", () => { state.filter = el.convFilter.value.trim(); renderSidebar(); });

// Keep "last seen" labels fresh.
setInterval(() => { renderHeader(); renderMembers(); }, 60_000);

// ==========================================================================
// Start
// ==========================================================================
(async function init() {
  if (!session) return;
  await loadConversations();
  hub.start();

  let last = null;
  try { last = localStorage.getItem(LAST_CONV_KEY); } catch { /* storage unavailable */ }
  if (last && state.conversations.has(last)) openConversation(last);
  else if (window.matchMedia("(max-width: 760px)").matches) el.app.classList.add("sidebar-open");
})();
