import { api, getSession, saveSession } from "./api.js";
import { bindThemeToggle } from "./theme.js";
import { icons } from "./icons.js";

if (getSession()) window.location.replace("/chat.html");

bindThemeToggle(document.getElementById("theme-toggle"));
document.getElementById("brand-logo").innerHTML = icons.logo;

const tabs = {
  login: { tab: document.getElementById("tab-login"), form: document.getElementById("login-form") },
  register: { tab: document.getElementById("tab-register"), form: document.getElementById("register-form") },
};

function show(which) {
  for (const [key, { tab, form }] of Object.entries(tabs)) {
    const active = key === which;
    tab.classList.toggle("active", active);
    tab.setAttribute("aria-selected", String(active));
    form.hidden = !active;
  }
  tabs[which].form.querySelector("input")?.focus();
}

tabs.login.tab.addEventListener("click", () => show("login"));
tabs.register.tab.addEventListener("click", () => show("register"));

async function submit(form, errorEl, action) {
  const button = form.querySelector("button[type=submit]");
  errorEl.textContent = "";
  button.disabled = true;
  try {
    const auth = await action(new FormData(form));
    saveSession(auth);
    window.location.replace("/chat.html");
  } catch (err) {
    errorEl.textContent = err.message;
    button.disabled = false;
  }
}

tabs.login.form.addEventListener("submit", (e) => {
  e.preventDefault();
  submit(tabs.login.form, document.getElementById("login-error"), (data) => {
    const username = data.get("username").trim();
    const password = data.get("password");
    if (!username || !password) throw new Error("Enter your username and password.");
    return api.login(username, password);
  });
});

tabs.register.form.addEventListener("submit", (e) => {
  e.preventDefault();
  submit(tabs.register.form, document.getElementById("register-error"), (data) => {
    const username = data.get("username").trim();
    const email = data.get("email").trim();
    const password = data.get("password");
    if (username.length < 3) throw new Error("Username must be at least 3 characters.");
    if (!email.includes("@")) throw new Error("Enter a valid email address.");
    if (password.length < 8) throw new Error("Password must be at least 8 characters.");
    return api.register(username, email, password);
  });
});

tabs.login.form.querySelector("input").focus();
