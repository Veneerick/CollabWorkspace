// Per-browser conveniences: remembered name and recently opened workspaces.
// Every access is wrapped because storage can be blocked (private windows, strict settings).
const NAME = "collab.name";
const RECENT = "collab.recent";

export function getName() {
  try { return localStorage.getItem(NAME) || ""; } catch { return ""; }
}

export function setName(name) {
  try { localStorage.setItem(NAME, name); } catch { /* ignore */ }
}

export function getRecent() {
  try {
    const list = JSON.parse(localStorage.getItem(RECENT) || "[]");
    return Array.isArray(list) ? list.filter(x => x && typeof x.id === "string" && typeof x.name === "string") : [];
  } catch { return []; }
}

export function addRecent(id, name) {
  try {
    const list = getRecent().filter(x => x.id !== id);
    list.unshift({ id, name });
    localStorage.setItem(RECENT, JSON.stringify(list.slice(0, 8)));
  } catch { /* ignore */ }
}

export function removeRecent(id) {
  try { localStorage.setItem(RECENT, JSON.stringify(getRecent().filter(x => x.id !== id))); } catch { /* ignore */ }
}
