import { api } from "./api.js";
import { h, avatar, debounce, toast } from "./dom.js";
import { icons } from "./icons.js";

/** Opens a modal dialog. Returns a `close` function. */
export function openModal({ title, body, footer = [], onClose }) {
  const previouslyFocused = document.activeElement;
  const closeBtn = h("button", { class: "icon-btn", type: "button", "aria-label": "Close", html: icons.close });
  const dialog = h("div", { class: "modal", role: "dialog", "aria-modal": "true", "aria-label": title },
    h("div", { class: "modal-header" }, h("h3", {}, title), closeBtn),
    h("div", { class: "modal-body" }, body),
    footer.length ? h("div", { class: "modal-footer" }, footer) : null);
  const backdrop = h("div", { class: "modal-backdrop" }, dialog);

  const onKey = (e) => { if (e.key === "Escape") close(); };
  function close() {
    backdrop.remove();
    document.removeEventListener("keydown", onKey);
    onClose?.();
    previouslyFocused?.focus?.();
  }

  closeBtn.addEventListener("click", close);
  backdrop.addEventListener("mousedown", (e) => { if (e.target === backdrop) close(); });
  document.addEventListener("keydown", onKey);
  document.body.append(backdrop);
  (dialog.querySelector("input, textarea, .modal-footer .btn") ?? closeBtn).focus();
  return close;
}

export function confirmDialog({ title, message, confirmText = "Confirm", danger = false }) {
  return new Promise((resolve) => {
    let result = false;
    const ok = h("button", { class: `btn ${danger ? "btn-danger" : ""}`, type: "button" }, confirmText);
    const cancel = h("button", { class: "btn btn-ghost", type: "button" }, "Cancel");
    const close = openModal({ title, body: h("p", {}, message), footer: [cancel, ok], onClose: () => resolve(result) });
    ok.addEventListener("click", () => { result = true; close(); });
    cancel.addEventListener("click", close);
    ok.focus();
  });
}

/**
 * User search + pick widget.
 * @param {{ multi: boolean, exclude?: Set<string>, onPick?: (user) => void }} opts
 */
function userPicker({ multi, exclude = new Set(), onPick }) {
  const selected = new Map();
  const input = h("input", { class: "input", type: "search", placeholder: "Search people by username", "aria-label": "Search people" });
  const list = h("div", { class: "pick-list" });
  const chips = h("div", { class: "chips" });
  let lastResults = [];

  const renderChips = () => {
    chips.replaceChildren(...[...selected.values()].map((u) =>
      h("span", { class: "chip" }, u.username,
        h("button", { type: "button", "aria-label": `Remove ${u.username}`, onclick: () => { selected.delete(u.id); renderChips(); renderList(); } }, "×"))));
  };

  const renderList = () => {
    if (!input.value.trim()) {
      list.replaceChildren(h("div", { class: "empty" }, "Type to search for people."));
      return;
    }
    const users = lastResults.filter((u) => !exclude.has(u.id));
    if (!users.length) {
      list.replaceChildren(h("div", { class: "empty" }, "No matching users."));
      return;
    }
    list.replaceChildren(...users.map((u) =>
      h("button", {
        class: `pick-item ${selected.has(u.id) ? "selected" : ""}`, type: "button",
        onclick: () => {
          if (!multi) return onPick?.(u);
          if (selected.has(u.id)) selected.delete(u.id); else selected.set(u.id, u);
          renderChips(); renderList();
        },
      },
      avatar(u.username, { url: u.avatarUrl, online: u.isOnline, size: "sm" }),
      h("span", { class: "grow" }, u.username),
      multi && selected.has(u.id) ? "✓" : null)));
  };

  const search = debounce(async () => {
    const q = input.value.trim();
    if (!q) { lastResults = []; renderList(); return; }
    try {
      lastResults = await api.searchUsers(q);
      if (input.value.trim() === q) renderList();
    } catch (err) {
      toast(err.message, "error");
    }
  }, 250);

  input.addEventListener("input", search);
  renderList();
  return { element: h("div", {}, input, multi ? chips : null, list), selected };
}

export function newRoomModal(onCreated) {
  const name = h("input", { class: "input", id: "room-name", maxlength: "64", placeholder: "e.g. design-team", required: true });
  const typeCard = (value, title, desc, checked) =>
    h("label", { class: "radio-card" },
      h("input", { type: "radio", name: "room-type", value, checked }),
      h("strong", {}, title), h("span", {}, desc));
  const picker = userPicker({ multi: true });
  const error = h("p", { class: "error-text", role: "alert" });
  const create = h("button", { class: "btn", type: "button" }, "Create room");
  const cancel = h("button", { class: "btn btn-ghost", type: "button" }, "Cancel");

  const body = h("div", {},
    h("div", { class: "field" }, h("label", { for: "room-name" }, "Room name"), name),
    h("div", { class: "field" }, h("label", {}, "Visibility"),
      h("div", { class: "radio-row" },
        typeCard("PublicRoom", "Public", "Anyone can find and join", true),
        typeCard("PrivateRoom", "Private", "Invite only", false))),
    h("div", { class: "field" }, h("label", {}, "Add people (optional)"), picker.element),
    error);

  const close = openModal({ title: "Create a room", body, footer: [cancel, create] });
  cancel.addEventListener("click", close);
  const submit = async () => {
    const roomName = name.value.trim();
    if (!roomName) { error.textContent = "Room name is required."; return; }
    create.disabled = true;
    try {
      const type = body.querySelector("input[name=room-type]:checked").value;
      const summary = await api.createRoom(roomName, type, [...picker.selected.keys()]);
      close();
      onCreated(summary);
    } catch (err) {
      error.textContent = err.message;
      create.disabled = false;
    }
  };
  create.addEventListener("click", submit);
  name.addEventListener("keydown", (e) => { if (e.key === "Enter") submit(); });
}

export function newDirectModal(onOpened) {
  let close;
  const picker = userPicker({
    multi: false,
    onPick: async (user) => {
      try {
        const summary = await api.direct(user.id);
        close();
        onOpened(summary);
      } catch (err) {
        toast(err.message, "error");
      }
    },
  });
  close = openModal({ title: "New direct message", body: picker.element });
}

export async function browseRoomsModal(onOpen) {
  const list = h("div", { class: "pick-list" }, h("div", { class: "empty" }, "Loading…"));
  const close = openModal({ title: "Public rooms", body: list });
  try {
    const rooms = await api.publicRooms();
    if (!rooms.length) {
      list.replaceChildren(h("div", { class: "empty" }, "No public rooms yet — create one!"));
      return;
    }
    list.replaceChildren(...rooms.map((room) => {
      const action = h("button", { class: `btn btn-sm ${room.isMember ? "btn-ghost" : ""}`, type: "button" }, room.isMember ? "Open" : "Join");
      action.addEventListener("click", async () => {
        action.disabled = true;
        try {
          const summary = room.isMember ? await api.summary(room.id) : await api.join(room.id);
          close();
          onOpen(summary);
        } catch (err) {
          toast(err.message, "error");
          action.disabled = false;
        }
      });
      return h("div", { class: "pick-item" },
        avatar(room.name, { room: true, roomIcon: icons.hash, size: "sm" }),
        h("div", { class: "grow" }, h("div", {}, room.name),
          h("div", { class: "member-sub" }, `${room.memberCount} member${room.memberCount === 1 ? "" : "s"}`)),
        action);
    }));
  } catch (err) {
    list.replaceChildren(h("div", { class: "empty" }, err.message));
  }
}

export function inviteModal(conversationId, existingMemberIds, onInvited) {
  const picker = userPicker({ multi: true, exclude: new Set(existingMemberIds) });
  const error = h("p", { class: "error-text", role: "alert" });
  const invite = h("button", { class: "btn", type: "button" }, "Invite");
  const cancel = h("button", { class: "btn btn-ghost", type: "button" }, "Cancel");
  const close = openModal({ title: "Invite people", body: h("div", {}, picker.element, error), footer: [cancel, invite] });
  cancel.addEventListener("click", close);
  invite.addEventListener("click", async () => {
    if (!picker.selected.size) { error.textContent = "Pick at least one person."; return; }
    invite.disabled = true;
    try {
      const added = await api.invite(conversationId, [...picker.selected.keys()]);
      close();
      onInvited(added);
    } catch (err) {
      error.textContent = err.message;
      invite.disabled = false;
    }
  });
}
