// Client side of the collaborative editor, built on Monaco (served from /lib/monaco).
// Monaco's model is the local copy of the text. Edits are sent to the server as splices
// (start, delete, insert) against the last version we know; remote edits are applied as splices.

const editors = new Map();

const LANGS = {
  py: "python", js: "javascript", mjs: "javascript", ts: "typescript", cs: "csharp",
  java: "java", c: "c", h: "c", cpp: "cpp", hpp: "cpp", cc: "cpp", go: "go", rs: "rust",
  rb: "ruby", php: "php", sh: "shell", md: "markdown", json: "json", html: "html",
  css: "css", sql: "sql", xml: "xml", yml: "yaml", yaml: "yaml", razor: "razor",
};

function languageFor(fileName) {
  const i = fileName.lastIndexOf(".");
  return (i >= 0 && LANGS[fileName.slice(i + 1).toLowerCase()]) || "plaintext";
}

// Must match WorkspaceService.Hash in C#.
function hash(s) {
  let h = 5381;
  for (let i = 0; i < s.length; i++) h = (Math.imul(h, 33) + s.charCodeAt(i)) >>> 0;
  return h.toString(16) + ":" + s.length;
}

// ---------- Monaco loading ----------
let monacoPromise;
function loadMonaco() {
  if (monacoPromise) return monacoPromise;
  monacoPromise = new Promise((resolve, reject) => {
    const s = document.createElement("script");
    s.src = "lib/monaco/vs/loader.js";
    s.onerror = () => reject(new Error("Could not load Monaco. Run `npm install` and rebuild."));
    s.onload = () => {
      // Absolute URL: Monaco's language workers can't resolve a relative path.
      const vs = new URL("lib/monaco/vs", document.baseURI).href;
      window.require.config({ paths: { vs } });
      window.require(["vs/editor/editor.main"], () => {
        monaco.editor.defineTheme("collab", {
          base: "vs-dark",
          inherit: true,
          rules: [],
          colors: {
            "editor.background": "#0a0a0a",
            "editorGutter.background": "#171717",
            "editorLineNumber.foreground": "#525252",
            "editorLineNumber.activeForeground": "#a3a3a3",
            "editor.lineHighlightBackground": "#171717",
            "editor.lineHighlightBorder": "#00000000",
            "editorWidget.background": "#171717",
            "editorSuggestWidget.background": "#171717",
          },
        });
        resolve(window.monaco);
      }, reject);
    };
    document.head.appendChild(s);
  });
  return monacoPromise;
}

// ---------- sync ----------
function currentText(st) { return st.model.getValue(); }

function setContent(st, text, version) {
  const view = st.editor.saveViewState();
  st.applying = true;
  st.model.setValue(text);
  st.applying = false;
  if (view) st.editor.restoreViewState(view);
  st.version = version;
}

async function resync(st) {
  if (st.resyncing || st.disposed) return;
  st.resyncing = true;
  try {
    const snap = await st.ref.invokeMethodAsync("Snapshot", st.fileId);
    // Skip if the user typed while we waited; the next verify will retry.
    if (snap && !st.disposed && st.inflight === 0) setContent(st, snap.content, snap.version);
  } catch { /* circuit gone */ }
  st.resyncing = false;
}

async function verify(st) {
  if (st.inflight !== 0 || st.disposed) return;
  try {
    const v = await st.ref.invokeMethodAsync("Verify", st.fileId);
    if (!v || st.disposed) return;
    if (st.inflight === 0 && v.version <= st.version && v.hash !== hash(currentText(st))) await resync(st);
  } catch { /* circuit gone */ }
}

function send(st, start, del, ins) {
  st.inflight++;
  st.ref.invokeMethodAsync("SendEdit", st.fileId, st.version, start, del, ins)
    .then(ack => {
      st.inflight--;
      if (st.disposed) return;
      if (!ack.ok) { resync(st); return; }
      if (ack.version > st.version) st.version = ack.version;
      if (st.inflight === 0) {
        if (ack.transformed) resync(st); else verify(st);
      }
    })
    .catch(() => { st.inflight--; });
}

function reportCursor(st, pos) {
  clearTimeout(st.cursorTimer);
  st.cursorTimer = setTimeout(() => {
    if (st.disposed || (pos.lineNumber === st.lastLine && pos.column === st.lastCol)) return;
    st.lastLine = pos.lineNumber; st.lastCol = pos.column;
    st.ref.invokeMethodAsync("Cursor", pos.lineNumber, pos.column).catch(() => {});
  }, 250);
}

// ---------- public API ----------
export async function mount(host, ref, fileId, text, version, fileName) {
  for (const h of [...editors.keys()]) unmount(h);

  const monaco = await loadMonaco();
  if (!host.isConnected) return; // page changed while Monaco was loading

  const model = monaco.editor.createModel(text, languageFor(fileName));
  model.setEOL(monaco.editor.EndOfLineSequence.LF);

  const editor = monaco.editor.create(host, {
    model,
    theme: "collab",
    automaticLayout: true,
    minimap: { enabled: false },
    fontSize: 13,
    lineHeight: 20,
    fontFamily: "ui-monospace, SFMono-Regular, Menlo, Consolas, monospace",
    scrollBeyondLastLine: false,
    tabSize: 4,
    insertSpaces: true,
    detectIndentation: false,
    roundedSelection: false,
    padding: { top: 8, bottom: 8 },
    overviewRulerLanes: 0,
    hideCursorInOverviewRuler: true,
    renderLineHighlight: "line",
    scrollbar: { verticalScrollbarSize: 10, horizontalScrollbarSize: 10 },
  });

  editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.Enter, () => {
    ref.invokeMethodAsync("RunRequested").catch(() => {});
  });

  const st = {
    host, ref, fileId, editor, model, monaco, version,
    inflight: 0, applying: false, resyncing: false, disposed: false,
    cursorTimer: 0, lastLine: 0, lastCol: 0, subs: [],
  };

  st.subs.push(model.onDidChangeContent(e => {
    if (st.applying) return;
    // Apply from the end of the document backwards so every offset stays valid.
    const changes = [...e.changes].sort((a, b) => b.rangeOffset - a.rangeOffset);
    for (const c of changes) send(st, c.rangeOffset, c.rangeLength, c.text);
  }));
  st.subs.push(editor.onDidChangeCursorPosition(e => reportCursor(st, e.position)));

  editors.set(host, st);

  // Catch up on anything that happened while Monaco was loading.
  try {
    const snap = await ref.invokeMethodAsync("Snapshot", fileId);
    if (snap && !st.disposed && st.inflight === 0 && snap.version !== st.version) {
      setContent(st, snap.content, snap.version);
    }
  } catch { /* circuit gone */ }
}

export function unmount(host) {
  const st = editors.get(host);
  if (!st) return;
  st.disposed = true;
  clearTimeout(st.cursorTimer);
  st.subs.forEach(d => d.dispose());
  st.editor.dispose();
  st.model.dispose();
  editors.delete(host);
}

// Called when another participant's edit arrives.
export function applyRemote(host, op) {
  const st = editors.get(host);
  if (!st || op.version <= st.version) return;

  const a = st.model.getPositionAt(op.start);
  const b = st.model.getPositionAt(op.start + op.del);
  st.applying = true;
  st.model.applyEdits([{
    range: new st.monaco.Range(a.lineNumber, a.column, b.lineNumber, b.column),
    text: op.ins,
  }]);
  st.applying = false;
  st.version = op.version;

  if (st.inflight === 0 && hash(currentText(st)) !== op.hash) resync(st);
}

export function setLanguage(host, fileName) {
  const st = editors.get(host);
  if (st) st.monaco.editor.setModelLanguage(st.model, languageFor(fileName));
}

export function getText(host) {
  const st = editors.get(host);
  return st ? currentText(st) : "";
}

export function download(name, text) {
  const url = URL.createObjectURL(new Blob([text], { type: "text/plain" }));
  const a = document.createElement("a");
  a.href = url; a.download = name;
  document.body.appendChild(a); a.click(); a.remove();
  URL.revokeObjectURL(url);
}

export function copy(text) { return navigator.clipboard.writeText(text).catch(() => {}); }

export function scrollToEnd(el) { if (el) el.scrollTop = el.scrollHeight; }
