// The file manager of the server's folders, in the spirit of Windows Explorer / Dolphin / Explorer++: places, address
// bar with history, details or icons (video thumbnails), sorting, multiple selection with Ctrl/Shift and the keyboard,
// context menu, rename, new folder, copy / cut / paste and drag & drop (in the background, with progress), a trash
// with restore, search in the subfolders, properties with the media's streams. The same window picks files and folders
// for the queue and the editor (pick mode). Mirrors the desktop app's FileExplorerWindow.
import { $, $$, esc, state, t, api, post, toast, guard, fmtSize } from "./core.js";
import { queuePaths, openUpload, collectDropped } from "./files.js";

const TRASH = "trash:";
const sepOf = p => p.includes("\\") && !p.includes("/") ? "\\" : "/";
const join = (dir, name) => dir + (dir.endsWith(sepOf(dir)) ? "" : sepOf(dir)) + name;
const parentOf = p => { const s = p.replace(/[\\/]+$/, ""); const i = Math.max(s.lastIndexOf("/"), s.lastIndexOf("\\")); return i <= 0 ? (i === 0 ? "/" : null) : s.slice(0, i) || null; };
const nameOf = p => p.replace(/[\\/]+$/, "").split(/[\\/]/).pop() || p;
const store = (k, v) => { try { if (v === undefined) return JSON.parse(localStorage.getItem(k) ?? "null"); localStorage.setItem(k, JSON.stringify(v)); } catch { /* private mode */ } return null; };
const key = k => `kna-x-${k}-${state.user?.name ?? ""}`;
const ICON = { dir: "i-folder", root: "i-folder", disc: "i-disc", video: "i-film" };
const KIND = () => ({ dir: t("Folder"), root: t("Folder"), disc: t("Disc"), video: t("Video"), audio: t("Audio"), subtitle: t("Subtitles"), font: t("Font"), image: t("Image"), text: t("Text"), archive: t("Archive"), other: t("File") });
const fmtDate = d => d ? new Date(d).toLocaleString(undefined, { dateStyle: "short", timeStyle: "short" }) : "";

const X = {
  path: null, back: [], fwd: [], entries: [], roots: [], writableRoots: [], writable: false, free: null, total: null,
  sel: new Set(), anchor: null, focus: null, sort: store(key("sort")) ?? { key: "name", dir: 1 }, view: store(key("view")) ?? "details",
  hidden: false, filter: "", results: null, clip: null, pane: store(key("pane")) ?? true, opts: {}, resolve: null, ops: new Map(), uploadDir: null,
};

// ================================================================ opening
/**
 * Opens the file manager. opts.mode: "manage" (default) or "pick"; in pick mode opts.pick = "files" | "folder" |
 * "both", opts.filter = "video" | "external" | "all", opts.label = the pick button's text. Resolves with the picked
 * paths (pick mode) or null.
 */
export function openExplorer(opts = {}) {
  X.opts = { mode: "manage", pick: "both", filter: "all", ...opts };
  X.results = null; X.filter = ""; X.sel.clear();
  build();
  const dlg = $("#dlg-explorer");
  if (!dlg.open) dlg.showModal();
  return new Promise(resolve => {
    X.resolve = resolve;
    go(opts.path ?? store(key("last")) ?? null, false).catch(e => { toast(e.message, "err"); go(null, false); });
  });
}

function close(result = null) {
  const dlg = $("#dlg-explorer");
  if (dlg.open) dlg.close();
  const r = X.resolve; X.resolve = null;
  r?.(result);
}

// ================================================================ the window
function build() {
  const pick = X.opts.mode === "pick";
  $("#dlg-explorer").innerHTML = `
  <div class="x-win">
    <header class="x-head">
      <h2>${esc(X.opts.title ?? (pick ? t("Choose") : t("Files on the server")))}</h2>
      <div class="grow"></div>
      <button class="btn icon ghost" data-x="close" title="${esc(t("Close"))}"><svg><use href="#i-x"/></svg></button>
    </header>
    <div class="x-tools">
      <button class="btn icon ghost" data-x="back" title="${esc(t("Back"))} (Alt+←)"><svg><use href="#i-back"/></svg></button>
      <button class="btn icon ghost" data-x="fwd" title="${esc(t("Forward"))} (Alt+→)"><svg><use href="#i-fwd"/></svg></button>
      <button class="btn icon ghost" data-x="up" title="${esc(t("Up"))} (Alt+↑)"><svg><use href="#i-up"/></svg></button>
      <button class="btn icon ghost" data-x="refresh" title="${esc(t("Refresh"))} (F5)"><svg><use href="#i-redo"/></svg></button>
      <div class="x-address" id="x-address" title="${esc(t("Click to type a path"))} (Ctrl+L)"></div>
      <label class="x-search"><svg><use href="#i-search"/></svg><input id="x-search" type="search" placeholder="${esc(t("Filter · Enter = search in subfolders"))}"></label>
      <button class="btn icon ghost" data-x="view" title="${esc(t("Details / icons"))}"><svg><use href="#i-grid"/></svg></button>
      <button class="btn icon ghost" data-x="pane" title="${esc(t("Properties pane"))}"><svg><use href="#i-info"/></svg></button>
      <label class="check small" title="${esc(t("Hidden files"))}"><input type="checkbox" id="x-hidden" ${X.hidden ? "checked" : ""}><span>${esc(t("Hidden"))}</span></label>
    </div>
    <div class="x-body ${X.pane ? "with-pane" : ""}">
      <nav class="x-places" id="x-places"></nav>
      <section class="x-main" id="x-main" tabindex="0"></section>
      <aside class="x-pane" id="x-pane"></aside>
    </div>
    <div class="x-ops" id="x-ops"></div>
    <footer class="x-foot">
      <span class="muted small x-status" id="x-status"></span>
      <div class="grow"></div>
      ${pick ? `
        <button class="btn" data-x="cancel">${esc(t("Cancel"))}</button>
        ${X.opts.pick !== "files" ? `<button class="btn" data-x="pick-here">${esc(X.opts.folderLabel ?? t("This folder"))}</button>` : ""}
        <button class="btn primary" data-x="pick" disabled>${esc(X.opts.label ?? t("Choose"))}</button>`
      : `
        <button class="btn sm" data-x="newfolder" title="Ctrl+Shift+N"><svg><use href="#i-plus"/></svg><span>${esc(t("New folder"))}</span></button>
        <button class="btn sm" data-x="upload"><svg><use href="#i-upload"/></svg><span>${esc(t("Upload here"))}</span></button>
        <button class="btn sm" data-x="download"><svg><use href="#i-download"/></svg><span>${esc(t("Download"))}</span></button>
        <button class="btn sm primary" data-x="queue"><svg><use href="#i-plus"/></svg><span>${esc(t("Add to queue"))}</span></button>`}
    </footer>
  </div>
  <div class="x-menu" id="x-menu" hidden></div>`;
}

// ================================================================ navigation
async function go(path, remember = true) {
  if (path === TRASH) return openTrash(remember);
  const mode = X.opts.mode === "pick" && X.opts.filter !== "all" ? X.opts.filter : "all";
  const r = await api("GET", "api/browse?" + new URLSearchParams({ ...(path ? { path } : {}), mode, hidden: X.hidden }));
  if (remember && X.path !== r.path) { X.back.push(X.path); X.fwd = []; }
  X.path = r.path; X.entries = r.entries; X.roots = r.roots; X.writableRoots = r.writableRoots ?? r.roots; X.writable = r.writable;
  X.free = r.freeBytes ?? null; X.total = r.totalBytes ?? null;
  X.sel.clear(); X.anchor = X.focus = null; X.results = null; X.filter = "";
  const s = $("#x-search"); if (s) s.value = "";
  if (r.path) {
    store(key("last"), r.path);
    const recent = (store(key("recent")) ?? []).filter(p => p !== r.path);
    store(key("recent"), [r.path, ...recent].slice(0, 8));
  }
  render();
}

async function openTrash(remember = true) {
  const items = await api("GET", "api/files/trash");
  if (remember && X.path !== TRASH) { X.back.push(X.path); X.fwd = []; }
  X.path = TRASH; X.writable = false; X.results = null; X.sel.clear(); X.anchor = X.focus = null;
  X.entries = items.map(i => ({ ...i, path: "trash:" + i.id, kind: i.isDirectory ? "dir" : kindOf(i.name), modified: i.deleted, trash: true }));
  render();
}

function kindOf(name) {
  const e = (name.match(/\.[^.]+$/)?.[0] ?? "").toLowerCase();
  if (state.options?.extensions?.includes(e)) return "video";
  if ([".srt", ".ass", ".ssa", ".sup", ".vtt", ".sub", ".idx", ".mks"].includes(e)) return "subtitle";
  if ([".flac", ".mka", ".aac", ".ac3", ".eac3", ".dts", ".opus", ".mp3", ".wav", ".m4a", ".thd"].includes(e)) return "audio";
  if ([".ttf", ".otf", ".ttc", ".otc", ".woff", ".woff2"].includes(e)) return "font";
  return "other";
}

// ================================================================ rendering
function shown() {
  let list = X.results ?? X.entries;
  if (X.filter && !X.results) { const f = X.filter.toLowerCase(); list = list.filter(e => e.name.toLowerCase().includes(f)); }
  const { key: k, dir } = X.sort;
  const val = e => k === "size" ? (e.isDirectory ? -1 : e.size) : k === "modified" ? (e.modified ? Date.parse(e.modified) : 0) : k === "type" ? (KIND()[e.kind] ?? "") : k === "folder" ? (parentOf(e.path) ?? "") : e.name.toLowerCase();
  return [...list].sort((a, b) => (b.isDirectory - a.isDirectory) || (val(a) < val(b) ? -dir : val(a) > val(b) ? dir : a.name.localeCompare(b.name)));
}

function render() {
  renderAddress(); renderPlaces(); renderList(); renderStatus(); renderPane();
  if (!$("#dlg-explorer").contains(document.activeElement) || document.activeElement === document.body) $("#x-main")?.focus({ preventScroll: true });
  const tools = $(".x-tools");
  if (!tools) return;
  $("[data-x=back]", tools).disabled = !X.back.length;
  $("[data-x=fwd]", tools).disabled = !X.fwd.length;
  $("[data-x=up]", tools).disabled = !X.path;
  const manage = X.opts.mode !== "pick";
  if (manage) {
    const foot = $(".x-foot");
    $("[data-x=newfolder]", foot).disabled = !X.writable;
    $("[data-x=upload]", foot).disabled = !X.writable;
  }
  updateButtons();
}

function rootOf(p) {
  const sep = sepOf(p);
  return X.roots.filter(r => p === r || p.startsWith(r.endsWith(sep) ? r : r + sep)).sort((a, b) => b.length - a.length)[0] ?? null;
}

function renderAddress() {
  const box = $("#x-address");
  if (!box || box.querySelector("input")) return;
  if (X.path === TRASH) { box.innerHTML = `<button data-p="${TRASH}"><svg><use href="#i-trash"/></svg>${esc(t("Trash"))}</button>`; return; }
  const parts = [`<button data-p="">${esc(t("Server"))}</button>`];
  if (X.path) {
    const root = rootOf(X.path) ?? "";
    parts.push(`<button data-p="${esc(root)}" title="${esc(root)}">${esc(nameOf(root))}</button>`);
    let acc = root;
    for (const part of X.path.slice(root.length).split(/[\\/]/).filter(Boolean)) {
      acc = join(acc, part);
      parts.push(`<button data-p="${esc(acc)}">${esc(part)}</button>`);
    }
  }
  box.innerHTML = parts.join(`<span class="sep">›</span>`) + (X.path && X.path !== TRASH && !X.writable ? `<span class="chip">${esc(t("read-only"))}</span>` : "");
  box.scrollLeft = box.scrollWidth;   // the current folder stays visible in a deep path
}

function renderPlaces() {
  const favs = store(key("fav")) ?? [], recent = (store(key("recent")) ?? []).filter(p => !favs.includes(p)).slice(0, 5);
  const item = (p, label, icon, extra = "") => `<button class="x-place ${X.path === p ? "on" : ""}" data-p="${esc(p)}" title="${esc(p)}" data-drop="${p === TRASH ? "trash" : "folder"}">
    <svg><use href="#${icon}"/></svg><span class="ellipsis">${esc(label)}</span>${extra}</button>`;
  $("#x-places").innerHTML = `
    <div class="x-group">${esc(t("Server folders"))}</div>
    ${X.roots.map(r => item(r, nameOf(r), "i-folder", X.writableRoots.includes(r) ? "" : `<small class="muted">${esc(t("read-only"))}</small>`)).join("")}
    ${X.uploadDir && !X.roots.includes(X.uploadDir) ? item(X.uploadDir, t("Uploads"), "i-upload") : ""}
    <div class="x-group">${esc(t("Favorites"))}</div>
    ${favs.length ? favs.map(p => item(p, nameOf(p), "i-star")).join("") : `<p class="muted small x-hint">${esc(t("Right-click a folder → Add to favorites"))}</p>`}
    ${recent.length ? `<div class="x-group">${esc(t("Recent"))}</div>${recent.map(p => item(p, nameOf(p), "i-folder")).join("")}` : ""}
    ${X.opts.mode !== "pick" ? `<div class="x-group"></div>${item(TRASH, t("Trash"), "i-trash")}` : ""}`;
}

function rowIcon(e) {
  if (X.view === "icons" && !e.isDirectory && !e.trash && ["video", "image", "disc"].includes(e.kind))
    return `<img loading="lazy" alt="" src="api/files/thumb?${new URLSearchParams({ path: e.path, w: 256 })}" onerror="this.replaceWith(Object.assign(document.createElementNS('http://www.w3.org/2000/svg','svg'),{innerHTML:'<use href=&quot;#${ICON[e.kind] ?? "i-file"}&quot;/>'}))">`;
  return `<svg><use href="#${ICON[e.kind] ?? "i-file"}"/></svg>`;
}

function renderList() {
  const main = $("#x-main");
  if (!main) return;
  const list = shown(), kinds = KIND(), inTrash = X.path === TRASH, searching = !!X.results;
  const pickable = e => X.opts.mode !== "pick" || (e.isDirectory ? X.opts.pick !== "files" || X.opts.filter === "video" : X.opts.pick !== "folder");
  const head = (k, label) => `<button class="x-col c-${k} ${X.sort.key === k ? "on" : ""}" data-sort="${k}">${esc(label)}${X.sort.key === k ? (X.sort.dir > 0 ? " ▲" : " ▼") : ""}</button>`;
  const empty = `<p class="muted x-empty">${esc(searching ? t("Nothing found.") : inTrash ? t("The trash is empty.") : !X.path ? "" : t("Empty folder."))}</p>`;
  if (X.view === "icons") {
    main.className = "x-main icons";
    main.innerHTML = list.map(e => `
      <div class="x-tile ${X.sel.has(e.path) ? "sel" : ""} ${X.focus === e.path ? "focus" : ""} ${pickable(e) ? "" : "dim"}" data-p="${esc(e.path)}" data-dir="${e.isDirectory}" draggable="${!!X.path && !inTrash}">
        <div class="x-thumb">${rowIcon(e)}</div><span class="x-name">${esc(e.name)}</span>
        <small class="muted">${e.isDirectory ? "" : fmtSize(e.size)}</small></div>`).join("") || empty;
    return;
  }
  main.className = "x-main details";
  main.innerHTML = `<div class="x-head-row">${head("name", t("Name"))}${searching ? head("folder", t("Folder")) : ""}${head("size", t("Size"))}${head("type", t("Type"))}${head("modified", inTrash ? t("Deleted") : t("Modified"))}</div>`
    + (list.map(e => `
      <div class="x-row ${X.sel.has(e.path) ? "sel" : ""} ${X.focus === e.path ? "focus" : ""} ${pickable(e) ? "" : "dim"}" data-p="${esc(e.path)}" data-dir="${e.isDirectory}" draggable="${!!X.path && !inTrash}">
        <span class="c-name">${rowIcon(e)}<span class="x-name">${esc(e.name)}</span>${e.kind === "disc" ? `<span class="chip">${esc(t("disc"))}</span>` : ""}</span>
        ${searching ? `<span class="c-folder muted ellipsis" title="${esc(parentOf(e.path) ?? "")}">${esc(parentOf(e.path) ?? "")}</span>` : ""}
        <span class="c-size">${e.isDirectory ? "" : fmtSize(e.size)}</span>
        <span class="c-type muted">${esc(inTrash ? t("from {0}", parentOf(e.original) ?? "") : kinds[e.kind] ?? kinds.other)}</span>
        <span class="c-modified muted">${esc(fmtDate(e.modified))}</span>
      </div>`).join("") || empty);
}

function selectedEntries() { const all = X.results ?? X.entries; return all.filter(e => X.sel.has(e.path)); }

function renderStatus() {
  const box = $("#x-status");
  if (!box) return;
  const list = shown(), sel = selectedEntries();
  const size = sel.filter(e => !e.isDirectory).reduce((a, e) => a + (e.size || 0), 0);
  box.textContent = [
    X.results ? t("{0} found", list.length) : t("{0} items", list.length),
    sel.length ? t("{0} selected", sel.length) + (size ? ` (${fmtSize(size)})` : "") : "",
    X.free != null && X.path && X.path !== TRASH ? t("{0} free of {1}", fmtSize(X.free), fmtSize(X.total)) : "",
    X.clip ? (X.clip.move ? t("{0} cut, ready to paste", X.clip.paths.length) : t("{0} copied, ready to paste", X.clip.paths.length)) : "",
  ].filter(Boolean).join(" · ");
}

function updateButtons() {
  const sel = selectedEntries(), foot = $(".x-foot");
  if (!foot) return;
  if (X.opts.mode === "pick") {
    const ok = sel.length > 0 && sel.every(e => e.isDirectory ? X.opts.pick !== "files" || X.opts.filter === "video" : X.opts.pick !== "folder");
    $("[data-x=pick]", foot).disabled = !ok;
    const here = $("[data-x=pick-here]", foot);
    if (here) here.disabled = !X.path || X.path === TRASH || (X.opts.needWritable && !X.writable);
    return;
  }
  const inTrash = X.path === TRASH;
  $("[data-x=download]", foot).disabled = !sel.length || inTrash;
  $("[data-x=queue]", foot).disabled = !sel.length || inTrash;
}

// ================================================================ properties pane
let paneSeq = 0;
async function renderPane() {
  const pane = $("#x-pane");
  if (!pane || !X.pane) return;
  const sel = selectedEntries(), seq = ++paneSeq;
  if (sel.length !== 1 || X.path === TRASH) {
    const size = sel.filter(e => !e.isDirectory).reduce((a, e) => a + (e.size || 0), 0);
    pane.innerHTML = sel.length > 1 ? `<h3>${esc(t("{0} selected", sel.length))}</h3><p class="muted">${esc(fmtSize(size))}</p>`
      : X.path === TRASH ? `<p class="muted">${esc(t("Items stay in the trash for 30 days, then they are deleted."))}</p>`
      : `<p class="muted">${esc(X.path ? t("Select a file to see its properties.") : t("Choose a folder of the server."))}</p>`;
    return;
  }
  const e = sel[0];
  pane.innerHTML = `<div class="x-pane-thumb">${["video", "image"].includes(e.kind) ? `<img alt="" src="api/files/thumb?${new URLSearchParams({ path: e.path, w: 320 })}" onerror="this.remove()">` : `<svg><use href="#${ICON[e.kind] ?? "i-file"}"/></svg>`}</div>
    <h3 class="x-pane-name">${esc(e.name)}</h3><p class="muted small">${esc(t("Loading…"))}</p>`;
  try {
    const i = await api("GET", "api/files/info?" + new URLSearchParams({ path: e.path }));
    if (seq !== paneSeq) return;
    const rows = [
      [t("Type"), KIND()[i.item.kind] ?? ""], [t("Size"), i.item.isDirectory ? (i.folderSize != null ? fmtSize(i.folderSize) : t("big: not counted")) : fmtSize(i.item.size)],
      [t("Modified"), fmtDate(i.item.modified)], [t("Created"), fmtDate(i.created)], [t("Where"), parentOf(e.path) ?? ""],
    ];
    const m = i.media;
    pane.querySelector("p").outerHTML = `
      <dl class="x-props">${rows.map(([k, v]) => `<dt>${esc(k)}</dt><dd>${esc(v)}</dd>`).join("")}</dl>
      ${m ? `<h4>${esc(m.summary ?? "")}</h4><ul class="x-streams">${m.streams.map(s => `<li><b>${esc(s.kind)}</b> ${esc(s.codec)}${s.language ? " · " + esc(s.language) : ""}${s.details ? ` · <span class="muted">${esc(s.details)}</span>` : ""}${s.title ? ` · <i>${esc(s.title)}</i>` : ""}</li>`).join("")}</ul>` : ""}
      ${i.mediaError ? `<p class="muted small">${esc(i.mediaError)}</p>` : ""}
      <div class="row wrap x-pane-actions">
        ${["video", "disc"].includes(e.kind) || e.isDirectory ? `<button class="btn sm" data-x="queue">${esc(t("Add to queue"))}</button>` : ""}
        <button class="btn sm" data-x="copypath">${esc(t("Copy path"))}</button>
      </div>`;
  } catch (err) { if (seq === paneSeq) pane.querySelector("p").textContent = err.message; }
}

// ================================================================ selection and activation
function select(path, ev = {}) {
  const list = shown().map(e => e.path);
  if (ev.shiftKey && X.anchor && list.includes(X.anchor)) {
    const a = list.indexOf(X.anchor), b = list.indexOf(path);
    if (!(ev.ctrlKey || ev.metaKey)) X.sel.clear();
    for (let i = Math.min(a, b); i <= Math.max(a, b); i++) X.sel.add(list[i]);
  } else if (ev.ctrlKey || ev.metaKey) {
    X.sel.has(path) ? X.sel.delete(path) : X.sel.add(path);
    X.anchor = path;
  } else {
    X.sel.clear(); X.sel.add(path); X.anchor = path;
  }
  X.focus = path;
  renderList(); renderStatus(); updateButtons(); renderPane();
}

async function activate(path) {
  const e = (X.results ?? X.entries).find(x => x.path === path);
  if (!e) return;
  if (e.trash) return;
  if (e.isDirectory && !(X.opts.mode === "pick" && X.opts.pick === "files" && e.kind === "disc")) return go(path);
  if (X.opts.mode === "pick") return finishPick([path]);
  if (["video", "disc"].includes(e.kind)) return queuePaths([path]);
}

function finishPick(paths) {
  if (X.opts.mode !== "pick" || !paths.length) return;
  close(paths);
}

// ================================================================ operations
const selPaths = () => selectedEntries().map(e => e.path);

async function newFolder() {
  if (!X.writable) return;
  const name = prompt(t("Folder name"), t("New folder"));
  if (!name) return;
  const r = await post("api/files/folder", { parent: X.path, name });
  await go(X.path, false);
  select(r.path);
}

function rename(path = X.focus ?? selPaths()[0]) {
  if (!path || !X.writable || X.results) return;
  const row = $(`#x-main [data-p="${CSS.escape(path)}"] .x-name`);
  if (!row) return;
  const old = nameOf(path);
  const input = Object.assign(document.createElement("input"), { value: old, className: "x-rename" });
  row.replaceWith(input);
  const dot = old.lastIndexOf(".");
  input.focus(); input.setSelectionRange(0, dot > 0 && !(X.entries.find(e => e.path === path)?.isDirectory) ? dot : old.length);
  let done = false;
  const finish = guard(async ok => {
    if (done) return; done = true;
    const name = input.value.trim();
    if (ok && name && name !== old) {
      const r = await post("api/files/rename", { path, name });
      await go(X.path, false);
      select(r.path);
    } else renderList();
  });
  input.onkeydown = e => { e.stopPropagation(); if (e.key === "Enter") finish(true); if (e.key === "Escape") finish(false); };
  input.onblur = () => finish(true);
}

async function trash(paths = selPaths()) {
  if (!paths.length) return;
  if (X.path === TRASH) return emptyTrash(paths.map(p => p.slice(TRASH.length)));
  if (!confirm(paths.length === 1 ? t("Move \"{0}\" to the trash?", nameOf(paths[0])) : t("Move {0} items to the trash?", paths.length))) return;
  const r = await post("api/files/trash", { paths });
  toast(t("{0} item(s) in the trash: you can put them back for 30 days.", r.trashed), "ok");
  await go(X.path, false);
}

async function restore(ids) {
  const r = await post("api/files/trash/restore", { ids });
  toast(t("{0} item(s) put back.", r.paths.length), "ok");
  await openTrash(false);
}

async function emptyTrash(ids = null) {
  if (!confirm(ids ? t("Delete {0} item(s) for good? This can't be undone.", ids.length) : t("Empty the trash? Everything in it is deleted for good."))) return;
  trackOp(await post("api/files/trash/empty", { ids }));
}

function copy(move) {
  const paths = selPaths();
  if (!paths.length || X.path === TRASH) return;
  X.clip = { paths, move };
  renderStatus();
  toast(move ? t("{0} cut: open a folder and paste (Ctrl+V)", paths.length) : t("{0} copied: open a folder and paste (Ctrl+V)", paths.length), "ok");
}

async function paste(dest = X.path) {
  if (!X.clip || !dest || dest === TRASH) return;
  trackOp(await post("api/files/transfer", { paths: X.clip.paths, destination: dest, move: X.clip.move }));
  if (X.clip.move) X.clip = null;
  renderStatus();
}

async function transfer(paths, dest, move) {
  if (!paths.length || !dest || paths.includes(dest)) return;
  trackOp(await post("api/files/transfer", { paths, destination: dest, move }));
}

function download(paths = selPaths()) {
  // One download per item (folders arrive as ZIP), spaced so the browser doesn't block them.
  paths.forEach((p, i) => setTimeout(() => {
    const a = document.createElement("a");
    a.href = "api/files/download?path=" + encodeURIComponent(p); a.download = ""; document.body.append(a); a.click(); a.remove();
  }, i * 400));
}

async function copyPath(p = selPaths()[0]) {
  if (!p) return;
  try { await navigator.clipboard.writeText(p); toast(t("Copied"), "ok"); }
  catch { prompt(t("Path"), p); }
}

function favorite(p) {
  const favs = store(key("fav")) ?? [];
  store(key("fav"), favs.includes(p) ? favs.filter(x => x !== p) : [...favs, p]);
  renderPlaces();
}

async function search(q) {
  if (!X.path || X.path === TRASH) return;
  $("#x-status").textContent = t("Searching…");
  X.results = await api("GET", "api/files/search?" + new URLSearchParams({ path: X.path, q, hidden: X.hidden }));
  X.sel.clear(); X.focus = null;
  renderList(); renderStatus(); updateButtons(); renderPane();
}

// ---------------------------------------------------------------- background operations (progress over SSE)
const doneOps = new Set();
/** An operation the server started (its end may already have come over SSE: then it is not shown again). */
function trackOp(op) { if (!doneOps.has(op.id) && !op.finished) X.ops.set(op.id, op); renderOps(); }
function renderOps() {
  const box = $("#x-ops");
  if (!box) return;
  box.innerHTML = [...X.ops.values()].map(o => `
    <div class="x-op ${o.error ? "err" : ""}"><span class="ellipsis">${esc(o.title)}${o.current ? " · " + esc(o.current) : ""}${o.error ? " — " + esc(o.error) : ""}</span>
      <div class="bar"><i style="width:${o.percent}%"></i></div><small>${o.totalBytes ? `${fmtSize(o.doneBytes)} / ${fmtSize(o.totalBytes)}` : `${o.doneItems}/${o.totalItems}`}</small>
      ${o.finished ? `<button class="btn icon ghost sm" data-op-dismiss="${o.id}"><svg><use href="#i-x"/></svg></button>` : `<button class="btn sm ghost" data-op-cancel="${o.id}">${esc(t("Stop"))}</button>`}</div>`).join("");
}
document.addEventListener("kna:fileop", e => {
  const o = e.detail;
  X.ops.set(o.id, o);
  if (o.finished && !o.error) {
    doneOps.add(o.id);
    X.ops.delete(o.id);
    toast(t("Done: {0}", o.title) + (o.renamed?.length ? " — " + t("same names kept with a number: {0}", o.renamed.join(", ")) : ""), "ok");
    if ($("#dlg-explorer").open) (X.path === TRASH ? openTrash(false) : go(X.path, false)).catch(() => {});
  }
  renderOps();
});

// ---------------------------------------------------------------- context menu
function menu(ev, path) {
  ev.preventDefault();
  if (path && !X.sel.has(path)) select(path);
  const sel = selectedEntries(), one = sel.length === 1 ? sel[0] : null, inTrash = X.path === TRASH, pick = X.opts.mode === "pick";
  const items = [];
  const add = (label, act, keyHint = "", disabled = false) => items.push(`<button data-m="${act}" ${disabled ? "disabled" : ""}><span>${esc(label)}</span><small>${esc(keyHint)}</small></button>`);
  const line = () => items.push("<hr>");
  if (inTrash) {
    if (sel.length) { add(t("Put back"), "restore"); add(t("Delete for good"), "purge", "Del"); }
    add(t("Empty the trash"), "empty");
  } else if (sel.length) {
    if (one?.isDirectory) add(t("Open"), "open", "Enter");
    if (pick) add(X.opts.label ?? t("Choose"), "pick");
    else if (sel.some(e => ["video", "disc"].includes(e.kind) || e.isDirectory)) add(t("Add to queue"), "queue");
    if (!pick) add(t("Download"), "download");
    line();
    add(t("Cut"), "cut", "Ctrl+X", !X.writable || !!X.results); add(t("Copy"), "copy", "Ctrl+C");
    if (one?.isDirectory) add(t("Paste into this folder"), "paste-into", "", !X.clip);
    line();
    add(t("Rename"), "rename", "F2", !X.writable || !one || !!X.results);
    add(t("Move to the trash"), "trash", "Del", !X.writable);
    line();
    if (one?.isDirectory) add((store(key("fav")) ?? []).includes(one.path) ? t("Remove from favorites") : t("Add to favorites"), "fav");
    add(t("Copy path"), "copypath"); add(t("Properties"), "props");
  } else if (X.path) {
    add(t("New folder"), "newfolder", "Ctrl+Shift+N", !X.writable);
    add(t("Paste"), "paste", "Ctrl+V", !X.clip || !X.writable);
    if (!pick) add(t("Upload here"), "upload", "", !X.writable);
    line();
    add((store(key("fav")) ?? []).includes(X.path) ? t("Remove from favorites") : t("Add to favorites"), "fav-here");
    add(t("Refresh"), "refresh", "F5");
  }
  const m = $("#x-menu");
  m.innerHTML = items.join("").replace(/^<hr>|<hr>(?=<hr>)|<hr>$/g, "");
  m.hidden = false;
  const r = m.getBoundingClientRect();
  m.style.left = Math.min(ev.clientX, innerWidth - r.width - 8) + "px";
  m.style.top = Math.min(ev.clientY, innerHeight - r.height - 8) + "px";
}

const menuAction = guard(async act => {
  $("#x-menu").hidden = true;
  const sel = selPaths();
  switch (act) {
    case "open": return activate(sel[0]);
    case "pick": return finishPick(sel);
    case "queue": return queuePaths(sel);
    case "download": return download(sel);
    case "cut": return copy(true);
    case "copy": return copy(false);
    case "paste": return paste();
    case "paste-into": return paste(sel[0]);
    case "rename": return rename(sel[0]);
    case "trash": return trash(sel);
    case "fav": return favorite(sel[0]);
    case "fav-here": return favorite(X.path);
    case "copypath": return copyPath(sel[0]);
    case "props": X.pane = true; store(key("pane"), true); $(".x-body").classList.add("with-pane"); return renderPane();
    case "newfolder": return newFolder();
    case "upload": return pickUpload();
    case "refresh": return go(X.path, false);
    case "restore": return restore(sel.map(p => p.slice(TRASH.length)));
    case "purge": return emptyTrash(sel.map(p => p.slice(TRASH.length)));
    case "empty": return emptyTrash(null);
  }
});

function pickUpload() {
  const input = $("#upload-input");
  input.value = "";
  input.onchange = () => openUpload([...input.files].map(f => ({ file: f, rel: f.name })), X.path, null, () => go(X.path, false));
  input.click();
}

// ================================================================ events
const dlg = $("#dlg-explorer");
dlg.addEventListener("cancel", e => { e.preventDefault(); if (!$("#x-menu").hidden) $("#x-menu").hidden = true; else close(null); });
dlg.addEventListener("click", guard(async e => {
  if (!e.target.closest("#x-menu")) $("#x-menu").hidden = true;
  const m = e.target.closest("[data-m]"); if (m) return menuAction(m.dataset.m);
  const opCancel = e.target.closest("[data-op-cancel]"); if (opCancel) return post(`api/files/ops/${opCancel.dataset.opCancel}/cancel`);
  const opDismiss = e.target.closest("[data-op-dismiss]"); if (opDismiss) { X.ops.delete(opDismiss.dataset.opDismiss); return renderOps(); }
  const b = e.target.closest("[data-x]");
  if (b) {
    switch (b.dataset.x) {
      case "close": case "cancel": return close(null);
      case "back": if (X.back.length) { X.fwd.push(X.path); return go(X.back.pop(), false); } return;
      case "fwd": if (X.fwd.length) { X.back.push(X.path); return go(X.fwd.pop(), false); } return;
      case "up": return X.path === TRASH ? go(null) : go(parentOf(X.path) && rootOf(parentOf(X.path)) ? parentOf(X.path) : (X.roots.includes(X.path) ? null : rootOf(X.path)));
      case "refresh": return X.path === TRASH ? openTrash(false) : go(X.path, false);
      case "view": X.view = X.view === "icons" ? "details" : "icons"; store(key("view"), X.view); return renderList();
      case "pane": X.pane = !X.pane; store(key("pane"), X.pane); $(".x-body").classList.toggle("with-pane", X.pane); return renderPane();
      case "newfolder": return newFolder();
      case "upload": return pickUpload();
      case "download": return download();
      case "queue": return queuePaths(selPaths().length ? selPaths() : [selectedEntries()[0]?.path].filter(Boolean));
      case "copypath": return copyPath();
      case "pick": return finishPick(selPaths());
      case "pick-here": return finishPick([X.path]);
    }
    return;
  }
  const place = e.target.closest(".x-place"); if (place) return go(place.dataset.p || null);
  const crumb = e.target.closest("#x-address button"); if (crumb) return go(crumb.dataset.p || null);
  if (e.target.closest("#x-address")) return editAddress();
  const sort = e.target.closest("[data-sort]");
  if (sort) { const k = sort.dataset.sort; X.sort = { key: k, dir: X.sort.key === k ? -X.sort.dir : 1 }; store(key("sort"), X.sort); return renderList(); }
  const row = e.target.closest("[data-p]");
  // The second click of a double-click opens (counted on "click": more reliable than "dblclick").
  if (row && e.target.closest("#x-main")) return e.detail === 2 && !e.shiftKey && !e.ctrlKey && !e.metaKey ? activate(row.dataset.p) : select(row.dataset.p, e);
  if (e.target.closest("#x-main") && !e.ctrlKey && !e.metaKey) { X.sel.clear(); X.focus = null; renderList(); renderStatus(); updateButtons(); renderPane(); }
}));
dlg.addEventListener("contextmenu", e => {
  if (!e.target.closest("#x-main")) return;
  const row = e.target.closest("[data-p]");
  if (!row) { X.sel.clear(); renderList(); }
  menu(e, row?.dataset.p ?? null);
});
dlg.addEventListener("input", e => {
  if (e.target.id === "x-search") { X.filter = e.target.value; if (!X.filter) X.results = null; renderList(); renderStatus(); }
});
dlg.addEventListener("change", guard(async e => {
  if (e.target.id === "x-hidden") { X.hidden = e.target.checked; await go(X.path, false); }
}));

function editAddress() {
  const box = $("#x-address");
  if (box.querySelector("input")) return;
  const input = Object.assign(document.createElement("input"), { value: X.path && X.path !== TRASH ? X.path : "", className: "mono", spellcheck: false });
  box.innerHTML = ""; box.append(input); input.focus(); input.select();
  const done = guard(async go_ => {
    const v = input.value.trim();
    box.innerHTML = "";
    if (go_ && v) await go(v); else renderAddress();
    $("#x-main")?.focus();
  });
  input.onkeydown = e => { e.stopPropagation(); if (e.key === "Enter") done(true); if (e.key === "Escape") done(false); };
  input.onblur = () => { if (box.contains(input)) done(false); };
}

document.addEventListener("keydown", guard(async e => {
  // Shortcuts while the file manager is the window on top (not under the upload dialog or a prompt).
  if (!dlg.open || document.querySelector("dialog[open]:not(#dlg-explorer)")) return;
  const typing = e.target.matches("input, textarea");
  if (e.target.id === "x-search") {
    if (e.key === "Enter" && e.target.value.trim()) { e.preventDefault(); return search(e.target.value); }
    if (e.key === "Escape" && (X.results || X.filter)) { e.preventDefault(); e.stopPropagation(); e.target.value = ""; X.filter = ""; X.results = null; return renderList(); }
    if (e.key === "ArrowDown") { e.preventDefault(); $("#x-main").focus(); }
    return;
  }
  const ctrl = e.ctrlKey || e.metaKey;
  if (ctrl && e.key.toLowerCase() === "l") { e.preventDefault(); return editAddress(); }
  if (ctrl && e.key.toLowerCase() === "f") { e.preventDefault(); return $("#x-search").focus(); }
  if (e.key === "F5") { e.preventDefault(); return X.path === TRASH ? openTrash(false) : go(X.path, false); }
  if (e.altKey && e.key === "ArrowLeft") { e.preventDefault(); return $("[data-x=back]").click(); }
  if (e.altKey && e.key === "ArrowRight") { e.preventDefault(); return $("[data-x=fwd]").click(); }
  if (e.altKey && e.key === "ArrowUp") { e.preventDefault(); return $("[data-x=up]").click(); }
  if (typing) return;
  const list = shown().map(x => x.path);
  if (ctrl && e.key.toLowerCase() === "a") { e.preventDefault(); list.forEach(p => X.sel.add(p)); renderList(); renderStatus(); updateButtons(); return renderPane(); }
  if (ctrl && e.key.toLowerCase() === "c") { e.preventDefault(); return copy(false); }
  if (ctrl && e.key.toLowerCase() === "x") { e.preventDefault(); if (X.writable) copy(true); return; }
  if (ctrl && e.key.toLowerCase() === "v") { e.preventDefault(); return paste(); }
  if (ctrl && e.shiftKey && e.key.toLowerCase() === "n") { e.preventDefault(); return newFolder(); }
  if (e.key === "F2") { e.preventDefault(); return rename(); }
  if (e.key === "Delete") { e.preventDefault(); return trash(); }
  if (e.key === "Backspace") { e.preventDefault(); return $("[data-x=up]").click(); }
  if (e.key === "Enter" && X.focus) { e.preventDefault(); return activate(X.focus); }
  const cols = X.view === "icons" ? Math.max(1, Math.floor(($("#x-main").clientWidth - 8) / 148)) : 1;
  const step = { ArrowDown: cols, ArrowUp: -cols, ArrowRight: X.view === "icons" ? 1 : 0, ArrowLeft: X.view === "icons" ? -1 : 0, Home: -1e9, End: 1e9, PageDown: 10 * cols, PageUp: -10 * cols }[e.key];
  if (step && list.length) {
    e.preventDefault();
    const at = Math.max(0, list.indexOf(X.focus ?? list[0]));
    const to = list[Math.min(list.length - 1, Math.max(0, X.focus ? at + step : 0))];
    select(to, e.shiftKey ? { shiftKey: true } : {});
    $(`#x-main [data-p="${CSS.escape(to)}"]`)?.scrollIntoView({ block: "nearest" });
  }
}));

// ---------------------------------------------------------------- drag & drop: move / copy between folders, upload from this computer
let dragged = null;
dlg.addEventListener("dragstart", e => {
  const row = e.target.closest("#x-main [data-p]"); if (!row) return;
  if (!X.sel.has(row.dataset.p)) select(row.dataset.p);
  dragged = selPaths();
  e.dataTransfer.setData("application/x-kna-paths", JSON.stringify(dragged));
  e.dataTransfer.effectAllowed = "copyMove";
});
dlg.addEventListener("dragend", () => { dragged = null; $$(".x-drop", dlg).forEach(x => x.classList.remove("x-drop")); });
const dropTarget = e => {
  const t_ = e.target.closest?.(".x-place[data-drop=folder], #x-main [data-dir=true]");
  if (t_) return t_.dataset.p;
  return e.target.closest?.("#x-main") && X.path && X.path !== TRASH ? X.path : null;
};
dlg.addEventListener("dragover", e => {
  const types = [...e.dataTransfer.types];
  if (!types.includes("Files") && !types.includes("application/x-kna-paths")) return;
  const target = dropTarget(e) ?? (e.target.closest?.(".x-place[data-drop=trash]") && dragged ? TRASH : null);
  if (!target) return;
  e.preventDefault(); e.stopPropagation();
  e.dataTransfer.dropEffect = types.includes("Files") ? "copy" : (e.ctrlKey || e.altKey ? "copy" : "move");
  $$(".x-drop", dlg).forEach(x => x.classList.remove("x-drop"));
  e.target.closest(".x-place, #x-main [data-p], #x-main")?.classList.add("x-drop");
});
dlg.addEventListener("drop", guard(async e => {
  const types = [...e.dataTransfer.types];
  if (!types.includes("Files") && !types.includes("application/x-kna-paths")) return;
  e.preventDefault(); e.stopPropagation();
  $$(".x-drop", dlg).forEach(x => x.classList.remove("x-drop"));
  if (e.target.closest?.(".x-place[data-drop=trash]") && dragged) return trash(dragged);
  const dest = dropTarget(e);
  if (!dest) return;
  if (types.includes("Files")) {
    // Files of this computer: uploaded into that folder.
    const items = await collectDropped(e.dataTransfer);
    return openUpload(items, dest, null, () => go(X.path, false));
  }
  const paths = JSON.parse(e.dataTransfer.getData("application/x-kna-paths") || "[]");
  if (dest === X.path && paths.every(p => parentOf(p) === X.path)) return;
  await transfer(paths, dest, !(e.ctrlKey || e.altKey));
}));

export function setUploadDir(dir) { X.uploadDir = dir; }
