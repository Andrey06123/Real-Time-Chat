import { icons } from "./icons.js";

const KEY = "rtc.theme";

export function currentTheme() {
  return document.documentElement.getAttribute("data-theme") === "dark" ? "dark" : "light";
}

export function setTheme(theme) {
  document.documentElement.setAttribute("data-theme", theme);
  try { localStorage.setItem(KEY, theme); } catch { /* storage unavailable */ }
}

/** Wires a button to toggle light/dark mode and keeps its icon in sync. */
export function bindThemeToggle(button) {
  const render = () => {
    const dark = currentTheme() === "dark";
    button.innerHTML = dark ? icons.sun : icons.moon;
    button.title = dark ? "Switch to light mode" : "Switch to dark mode";
    button.setAttribute("aria-label", button.title);
  };
  button.addEventListener("click", () => {
    setTheme(currentTheme() === "dark" ? "light" : "dark");
    render();
  });
  render();
}
