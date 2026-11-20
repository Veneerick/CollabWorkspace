// Client side of the collaborative editor.
// Holds the textarea, a local model of the text, and syncs splice edits with the server.

const editors = new Map();

// Must match WorkspaceService.Hash in C#.
function hash(s) {
  let h = 5381;
  for (let i = 0; i < s.length; i++) h = (Math.imul(h, 33) + s.charCodeAt(i)) >>> 0;
  return h.toString(16) + ":" + s.length;
}

function updateGutter(st) {
  const lines = st.ta.value.split("\n").length;
  if (lines === st.lineCount) return;
  st.lineCount = lines;
  let out = "";
  for (let i = 1; i <= lines; i++) out += i + "\n";
  st.gutter.textContent = out;
}

function adjust(pos, op) {
  if (pos >= op.start + op.del) return pos + op.ins.length - op.del;
  if (pos > op.start) return op.start + op.ins.length;
  return pos;
}

function reportCursor(st) {
  clearTimeout(st.cursorTimer);
  st.cursorTimer = setTimeout(() => {
    const before = st.ta.value.substring(0, st.ta.selectionStart);
    const line = before.split("\n").length;
    const col = before.length - before.lastIndexOf("\n");
    if (line === st.lastLine && col === st.lastCol) return;
    st.lastLine = line; st.lastCol = col;
    st.ref.invokeMethodAsync("Cursor", line, col).catch(() => {});
  }, 250);
}

function setContent(st, text, version) {
  const ta = st.ta;
  const s0 = Math.min(ta.selectionStart, text.length);
  const s1 = Math.min(ta.selectionEnd, text.length);
  const top = ta.scrollTop, left = ta.scrollLeft;
  ta.value = text;
  ta.setSelectionRange(s0, s1);
  ta.scrollTop = top; ta.scrollLeft = left;
  st.model = text;
  st.version = version;
  updateGutter(st);
}

async function resync(st) {
  if (st.resyncing) return;
  st.resyncing = true;
  try {
    const snap = await st.ref.invokeMethodAsync("Snapshot", st.fileId);
    // Skip if the user typed while we were waiting; the next verify will retry.
    if (snap && st.inflight === 0 && st.ta.value === st.model) setContent(st, snap.content, snap.version);
  } catch { /* circuit gone */ }
  st.resyncing = false;
}

async function verify(st) {
  if (st.inflight !== 0 || st.ta.value !== st.model) return;
  try {
    const v = await st.ref.invokeMethodAsync("Verify", st.fileId);
    if (!v) return;
    if (st.inflight === 0 && v.version <= st.version && v.hash !== hash(st.model)) await resync(st);
  } catch { /* circuit gone */ }
}

function send(st, start, del, ins) {
  st.inflight++;
  st.ref.invokeMethodAsync("SendEdit", st.fileId, st.version, start, del, ins)
    .then(ack => {
      st.inflight--;
      if (!ack.ok) { resync(st); return; }
      if (ack.version > st.version) st.version = ack.version;
      if (st.inflight === 0) {
        if (ack.transformed) resync(st); else verify(st);
      }
    })
    .catch(() => { st.inflight--; });
}

function onInput(st) {
  const v = st.ta.value, m = st.model;
  if (v === m) return;
  const max = Math.min(v.length, m.length);
  let s = 0;
  while (s < max && v.charCodeAt(s) === m.charCodeAt(s)) s++;
  let e = 0;
  while (e < max - s && v.charCodeAt(v.length - 1 - e) === m.charCodeAt(m.length - 1 - e)) e++;
  const del = m.length - s - e;
  const ins = v.substring(s, v.length - e);
  st.model = v;
  updateGutter(st);
  send(st, s, del, ins);
}

function onKeyDown(st, ev) {
  const ta = st.ta;
  if (ev.key === "Tab" && !ev.shiftKey) {
    ev.preventDefault();
    ta.setRangeText("    ", ta.selectionStart, ta.selectionEnd, "end");
    ta.dispatchEvent(new Event("input"));
  } else if (ev.key === "Enter" && !ev.ctrlKey && !ev.metaKey && !ev.shiftKey) {
    ev.preventDefault();
    const pos = ta.selectionStart;
    const lineStart = ta.value.lastIndexOf("\n", pos - 1) + 1;
    const indent = /^[ \t]*/.exec(ta.value.substring(lineStart, pos))[0];
    const extra = ta.value[pos - 1] === "{" ? "    " : "";
    ta.setRangeText("\n" + indent + extra, pos, ta.selectionEnd, "end");
    ta.dispatchEvent(new Event("input"));
  }
}

export function mount(ta, gutter, ref, fileId, text, version) {
  for (const t of [...editors.keys()]) unmount(t);
  const st = {
    ta, gutter, ref, fileId, model: text, version,
    inflight: 0, resyncing: false, lineCount: 0,
    cursorTimer: 0, lastLine: 0, lastCol: 0,
  };
  ta.value = text;
  updateGutter(st);

  st.handlers = {
    input: () => onInput(st),
    keydown: ev => onKeyDown(st, ev),
    scroll: () => { gutter.scrollTop = ta.scrollTop; },
    cursor: () => reportCursor(st),
  };
  ta.addEventListener("input", st.handlers.input);
  ta.addEventListener("keydown", st.handlers.keydown);
  ta.addEventListener("scroll", st.handlers.scroll);
  ta.addEventListener("keyup", st.handlers.cursor);
  ta.addEventListener("click", st.handlers.cursor);
  editors.set(ta, st);
  verify(st);
}

export function unmount(ta) {
  const st = editors.get(ta);
  if (!st) return;
  ta.removeEventListener("input", st.handlers.input);
  ta.removeEventListener("keydown", st.handlers.keydown);
  ta.removeEventListener("scroll", st.handlers.scroll);
  ta.removeEventListener("keyup", st.handlers.cursor);
  ta.removeEventListener("click", st.handlers.cursor);
  clearTimeout(st.cursorTimer);
  editors.delete(ta);
}

// Called by the server when another participant's edit arrives.
export function applyRemote(ta, op) {
  const st = editors.get(ta);
  if (!st || op.version <= st.version) return;

  const s0 = adjust(ta.selectionStart, op);
  const s1 = adjust(ta.selectionEnd, op);
  const top = ta.scrollTop, left = ta.scrollLeft;

  st.model = st.model.slice(0, op.start) + op.ins + st.model.slice(op.start + op.del);
  st.version = op.version;
  ta.value = st.model;
  ta.setSelectionRange(s0, s1);
  ta.scrollTop = top; ta.scrollLeft = left;
  updateGutter(st);

  if (st.inflight === 0 && hash(st.model) !== op.hash) resync(st);
}

export function download(name, text) {
  const url = URL.createObjectURL(new Blob([text], { type: "text/plain" }));
  const a = document.createElement("a");
  a.href = url; a.download = name;
  document.body.appendChild(a); a.click(); a.remove();
  URL.revokeObjectURL(url);
}

export function getText(ta) { return ta.value; }

export function scrollToEnd(el) { if (el) el.scrollTop = el.scrollHeight; }

export function copy(text) { return navigator.clipboard.writeText(text).catch(() => {}); }
