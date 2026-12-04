// Theme preference: System, Light or Dark. The choice is the only thing this
// page keeps in localStorage, and index.html applies it before the first paint.
const storageKey = "nemreader-theme";
const choices = ["system", "light", "dark"];
const darkQuery =
  typeof window.matchMedia === "function" ? window.matchMedia("(prefers-color-scheme: dark)") : null;

let preference = "system";

const read = () => {
  try {
    const saved = window.localStorage.getItem(storageKey);
    return choices.includes(saved) ? saved : "system";
  } catch {
    return "system";
  }
};

const resolve = () => {
  if (preference === "system") {
    return darkQuery?.matches ? "dark" : "light";
  }

  return preference;
};

const apply = () => {
  const root = document.documentElement;
  const theme = resolve();

  root.dataset.theme = theme;
  root.dataset.themePreference = preference;
  root.style.colorScheme = theme;

  const meta = document.getElementById("theme-color");
  if (meta) {
    meta.setAttribute("content", theme === "dark" ? "#020617" : "#f8fafc");
  }

  window.dispatchEvent(new CustomEvent("nemreader:theme", { detail: { theme, preference } }));
};

// Reads the saved choice, follows the OS when System is selected, and returns
// the active preference.
export function initialize() {
  preference = read();

  if (darkQuery?.addEventListener) {
    darkQuery.addEventListener("change", () => {
      if (preference === "system") {
        apply();
      }
    });
  }

  apply();
  return preference;
}

// Stores and applies an explicit preference, and returns what was applied.
export function set(next) {
  if (!choices.includes(next)) {
    return preference;
  }

  preference = next;

  try {
    window.localStorage.setItem(storageKey, next);
  } catch {
    // Storage can be blocked; the choice still applies to this tab.
  }

  apply();
  return preference;
}
