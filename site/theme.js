"use strict";

(() => {
  const key = "octelyo-theme";
  const root = document.documentElement;
  const modes = ["system", "dark", "light"];
  const explicit = (value) => value === "light" || value === "dark";
  const apply = (value) => {
    if (explicit(value)) root.dataset.theme = value;
    else delete root.dataset.theme;
  };

  // Runs synchronously before first paint to prevent theme flash.
  try { apply(localStorage.getItem(key)); } catch { /* CSS follows system theme. */ }

  document.addEventListener("DOMContentLoaded", () => {
    const control = document.querySelector("[data-theme-control]");
    if (!control) return;
    const icons = [...control.querySelectorAll("[data-theme-icon]")];
    const currentMode = () => root.dataset.theme || "system";
    const render = () => {
      const mode = currentMode();
      for (const icon of icons) {
        icon.hidden = icon.dataset.themeIcon !== mode;
        if (!icon.hidden) {
          control.title = icon.dataset.label;
          control.setAttribute("aria-label", icon.dataset.label);
        }
      }
    };
    render();
    control.hidden = false;
    control.addEventListener("click", () => {
      const value = modes[(modes.indexOf(currentMode()) + 1) % modes.length];
      apply(value);
      render();
      try {
        if (explicit(value)) localStorage.setItem(key, value);
        else localStorage.removeItem(key);
      } catch { /* Choice still applies for this view. */ }
    });
  }, { once: true });
})();
