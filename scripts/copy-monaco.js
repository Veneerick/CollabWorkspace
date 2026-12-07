// Copies Monaco's browser build into wwwroot so the app serves it itself (no CDN).
const fs = require("fs");
const src = "node_modules/monaco-editor/min/vs";
const dst = "wwwroot/lib/monaco/vs";
if (!fs.existsSync(src)) { console.error("Run npm install first."); process.exit(1); }
fs.rmSync(dst, { recursive: true, force: true });
fs.cpSync(src, dst, { recursive: true });
console.log("Monaco copied to " + dst);
