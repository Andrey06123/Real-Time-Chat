// Applied synchronously in <head> to avoid a flash of the wrong theme.
(function () {
  var stored = null;
  try { stored = localStorage.getItem("rtc.theme"); } catch (e) { /* storage unavailable */ }
  var theme = stored || (window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light");
  document.documentElement.setAttribute("data-theme", theme);
})();
