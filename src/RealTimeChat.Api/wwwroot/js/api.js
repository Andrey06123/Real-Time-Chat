// Thin REST client: attaches the JWT, unwraps ProblemDetails errors and handles session expiry.

const SESSION_KEY = "rtc.session";

export class ApiError extends Error {
  constructor(status, message) {
    super(message);
    this.status = status;
  }
}

export function getSession() {
  try {
    const raw = localStorage.getItem(SESSION_KEY);
    if (!raw) return null;
    const session = JSON.parse(raw);
    if (!session?.token || new Date(session.expiresAt) <= new Date()) {
      localStorage.removeItem(SESSION_KEY);
      return null;
    }
    return session;
  } catch {
    return null;
  }
}

export function saveSession(auth) {
  const session = { token: auth.token, expiresAt: auth.expiresAt, user: auth.user };
  try { localStorage.setItem(SESSION_KEY, JSON.stringify(session)); } catch { /* storage unavailable */ }
  return session;
}

export function clearSession() {
  try { localStorage.removeItem(SESSION_KEY); } catch { /* storage unavailable */ }
}

async function request(path, { method = "GET", body, auth = true } = {}) {
  const headers = { Accept: "application/json" };
  if (body !== undefined) headers["Content-Type"] = "application/json";
  if (auth) {
    const session = getSession();
    if (session) headers.Authorization = `Bearer ${session.token}`;
  }

  let response;
  try {
    response = await fetch(path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  } catch {
    throw new ApiError(0, "Network error — check your connection.");
  }

  if (response.status === 401 && auth) {
    clearSession();
    window.location.replace("/");
    throw new ApiError(401, "Your session has expired.");
  }

  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    try {
      const problem = await response.json();
      if (problem?.title) message = problem.title;
      if (problem?.errors) message = Object.values(problem.errors).flat().join(" ");
    } catch { /* not JSON */ }
    throw new ApiError(response.status, message);
  }

  if (response.status === 204) return null;
  const text = await response.text();
  return text ? JSON.parse(text) : null;
}

const enc = encodeURIComponent;

export const api = {
  register: (username, email, password) => request("/api/auth/register", { method: "POST", body: { username, email, password }, auth: false }),
  login: (username, password) => request("/api/auth/login", { method: "POST", body: { username, password }, auth: false }),

  me: () => request("/api/users/me"),
  searchUsers: (q) => request(`/api/users/search?q=${enc(q)}`),

  conversations: () => request("/api/conversations"),
  publicRooms: () => request("/api/conversations/public"),
  conversation: (id) => request(`/api/conversations/${id}`),
  summary: (id) => request(`/api/conversations/${id}/summary`),
  createRoom: (name, type, memberIds) => request("/api/conversations", { method: "POST", body: { name, type, memberIds } }),
  direct: (userId) => request(`/api/conversations/direct/${userId}`, { method: "POST" }),
  join: (id) => request(`/api/conversations/${id}/join`, { method: "POST" }),
  leave: (id) => request(`/api/conversations/${id}/leave`, { method: "POST" }),
  invite: (id, userIds) => request(`/api/conversations/${id}/invite`, { method: "POST", body: { userIds } }),
  removeMember: (id, userId) => request(`/api/conversations/${id}/members/${userId}`, { method: "DELETE" }),

  messages: (id, before, limit = 30) =>
    request(`/api/conversations/${id}/messages?limit=${limit}${before ? `&before=${before}` : ""}`),
  searchMessages: (id, q) => request(`/api/conversations/${id}/messages/search?q=${enc(q)}`),
};
