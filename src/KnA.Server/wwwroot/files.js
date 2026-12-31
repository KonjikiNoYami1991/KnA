// File manager (browse / download / upload on the server), resumable uploads and smart drag & drop.
import { $, $$, esc, state, t, api, post, toast, guard, fmtSize, fillSelect } from "./core.js";
import { openExplorer } from "./explorer.js";
import { musicDefaults } from "./music.js";

const SUB = [".ass", ".ssa", ".srt", ".vtt", ".sup", ".sub", ".idx", ".smi", ".ttml", ".mks"];
const AUDIO = [".mka", ".aac", ".ac3", ".eac3", ".ec3", ".dts", ".dtshd", ".thd", ".mlp", ".flac", ".opus", ".ogg", ".mp3", ".wav", ".w64", ".m4a", ".wv", ".mp2", ".aiff", ".aif"];
const MUSIC = () => state.options?.musicExtensions ?? [];
const SACD_TOC = 510 * 2048;   // the Master TOC of a SACD (Scarlet Book)
const FONT = [".ttf", ".otf", ".ttc", ".otc", ".woff", ".woff2"];
const ext = n => (n.match(/\.[^.\\/]+$/)?.[0] ?? "").toLowerCase();
const stem = n => n.replace(/^.*[\\/]/, "").replace(/\.[^.]+$/, "");
const isVideo = n => state.options.extensions.includes(ext(n));
const isExternal = n => SUB.includes(ext(n)) || AUDIO.includes(ext(n)) || FONT.includes(ext(n));
/** "Ep01.ita.ass" belongs to "Ep01.mkv" (same rule as the server). */
export const belongsTo = (external, video) => {
  const v = stem(video).toLowerCase(), e = stem(external).toLowerCase();
  return v.length > 0 && e.startsWith(v) && (e.length === v.length || ". _-[(".includes(e[v.length]));
};
const kindIcon = k => ({ dir: "i-folder", root: "i-folder", disc: "i-disc", video: "i-film" }[k] ?? "i-file");
const sepOf = p => p.includes("\\") ? "\\" : "/";
const join = (dir, name) => dir + (dir.endsWith(sepOf(dir)) ? "" : sepOf(dir)) + name;

// ================================================================ file manager (explorer.js)
export const openFiles = path => openExplorer({ path });

/** Server paths → smart drop (classify, confirm when needed, apply). */
export async function queuePaths(paths, targetJob = null) {
  const plan = await post("api/drop/classify", { paths, targetJob });
  if (plan.needsConfirmation) {
    const lines = plan.items.map(i => `• ${i.path.split(/[\\/]/).pop()} — ${describe(i)}`).slice(0, 25).join("\n");
    if (!confirm(t("KnA will do this:") + "\n\n" + lines + (plan.items.length > 25 ? "\n…" : "") + "\n\n" + t("Continue?"))) return;
  }
  if (!plan.hasWork) { toast(plan.items.map(describe).join(" · ") || t("Nothing to do."), "err"); return; }
  const r = await post("api/drop/apply", { paths, targetJob, settings: state.form, music: musicDefaults() });
  summary(r);
  document.dispatchEvent(new Event("kna:queued"));
}
function describe(i) {
  return ({
    Video: t("queued"), Disc: t("disc: every title is queued"), Folder: t("folder: {0} video(s), {1} disc(s)", i.videos, i.discs),
    External: t("attached to its video"), Preset: t("preset imported"), Music: t("music: {0} track(s)", i.tracks),
  })[i.kind] ?? i.reason ?? i.kind;
}
function summary(r) {
  const parts = [];
  if (r.added) parts.push(t("Added {0} file(s)", r.added));
  if (r.attached) parts.push(t("{0} attached", r.attached));
  if (r.presets) parts.push(t("{0} preset(s) imported", r.presets));
  if (r.albums) parts.push(t("{0} album(s) queued", r.albums));
  toast(parts.join(" · ") || t("Nothing to do."), parts.length ? "ok" : "err");
  for (const m of r.messages ?? []) toast(m, "err");
}

// ================================================================ uploads
const up = { items: [], folder: null, running: false, abort: null, attachTo: null, onDone: null };

export function pickFiles(folder = null, attachTo = null) {
  const input = $("#upload-input");
  input.value = "";
  input.onchange = () => openUpload([...input.files].map(f => ({ file: f, rel: f.name })), folder, attachTo);
  input.click();
}

/** items: [{ file: File, rel: "sub/folder/name.ext" }] */
/** onDone: called when the uploads end (the file manager refreshes its folder). */
export async function openUpload(items, folder = null, attachTo = null, onDone = null) {
  if (!items.length) return;
  if (items.length > 500 && !confirm(t("{0} files: upload them all?", items.length))) return;
  const info = await api("GET", "api/info");
  up.folder = folder ?? info.uploadDir;
  up.attachTo = attachTo;
  up.onDone = onDone;
  const queued = [...state.jobs.values()];
  // A SACD image (an .iso whose sector 510 starts with "SACDMTOC") is music, not a video disc.
  const sacd = new Set();
  for (const i of items.filter(i => ext(i.rel) === ".iso" && i.file.size > SACD_TOC + 8))
    try { if (await i.file.slice(SACD_TOC, SACD_TOC + 8).text() === "SACDMTOC") sacd.add(i.rel); } catch { /* unreadable: treated as a disc */ }
  const videos = items.filter(i => isVideo(i.rel) && !sacd.has(i.rel));
  up.items = items.map(i => {
    const n = i.rel;
    const it = { ...i, name: n.split("/").pop(), size: i.file.size, sent: 0, state: "wait", note: "" };
    if (n.toLowerCase().endsWith(".json")) { it.kind = "preset"; it.note = t("preset: imported, not uploaded"); }
    else if (sacd.has(n) && !attachTo) { it.kind = "music"; it.note = t("SACD: converted with the music settings"); }
    else if (isVideo(n)) { it.kind = "video"; it.note = ext(n) === ".iso" ? t("disc image") : ""; }
    else if (isExternal(n)) {
      it.kind = "external";
      const v = attachTo ? null : videos.filter(x => belongsTo(n, x.rel)).sort((a, b) => stem(b.rel).length - stem(a.rel).length)[0];
      const j = attachTo ? state.jobs.get(attachTo) : v ? null : queued.filter(q => belongsTo(n, q.fileName)).sort((a, b) => stem(b.fileName).length - stem(a.fileName).length)[0];
      it.video = v; it.job = j?.id ?? null;
      // Music that belongs to no video goes to the audio converter.
      if (!v && !j && !attachTo && MUSIC().includes(ext(n))) { it.kind = "music"; it.note = t("music: converted with the music settings"); }
      else it.note = v ? t("joins {0}", v.rel.split("/").pop()) : j ? t("joins the queued {0}", j.fileName) : t("no matching video: only uploaded");
    }
    else if (MUSIC().includes(ext(n)) && !attachTo) { it.kind = "music"; it.note = t("music: converted with the music settings"); }
    else { it.kind = "other"; it.note = t("not a media file: only uploaded"); }
    return it;
  });
  if (maxBytes(info) && up.items.some(i => i.size > info.maxUploadBytes))
    toast(t("Some files are larger than this server accepts ({0}).", fmtSize(info.maxUploadBytes)), "err");
  // Videos first, so the subtitles/audio that belong to them find their job.
  const order = { video: 0, external: 1, music: 2, other: 3, preset: 4 };
  up.items.sort((a, b) => order[a.kind] - order[b.kind]);
  $("#up-folder").value = up.folder;
  fillSelect($("#up-preset"), [{ value: "", label: t("Current settings (side panel)") }, ...state.presets.map(p => ({ value: p.name, label: "★ " + p.name }))], state.form.presetName ?? "");
  $("#up-title").textContent = attachTo ? t("Upload and attach to {0}", state.jobs.get(attachTo)?.fileName ?? "") : t("Upload");
  renderUpload();
  $("#dlg-upload").showModal();
}
const maxBytes = info => info.maxUploadBytes ?? 0;

function renderUpload() {
  const total = up.items.reduce((a, i) => a + i.size, 0), sent = up.items.reduce((a, i) => a + i.sent, 0);
  $("#up-list").innerHTML = up.items.map((i, n) => `
    <div class="up-item ${i.state}" data-n="${n}">
      <svg><use href="#${i.kind === "video" ? "i-film" : "i-file"}"/></svg>
      <div class="min0"><div class="ellipsis" title="${esc(i.rel)}">${esc(i.rel)}</div>
        <div class="muted small">${esc(i.note)}${i.error ? " — " + esc(i.error) : ""}</div>
        ${i.kind !== "preset" ? `<div class="bar"><i style="width:${i.size ? (100 * i.sent / i.size).toFixed(1) : 100}%"></i></div>` : ""}</div>
      <span class="small">${fmtSize(i.size)}</span>
      <span class="badge ${i.state === "done" ? "done" : i.state === "error" ? "error" : i.state === "run" ? "running" : "ready"}">${esc({ wait: t("Waiting"), run: t("Uploading"), done: t("Done"), error: t("Error") }[i.state])}</span>
    </div>`).join("");
  $("#up-total").textContent = `${fmtSize(sent)} / ${fmtSize(total)}`;
  $("#up-start").disabled = up.running || up.items.every(i => i.state === "done");
  $("#up-note").textContent = t("Uploads resume where they stopped: drop the same file again after a disconnection.");
}

$("#up-pick").onclick = guard(async () => {
  // The file manager chooses the destination.
  const picked = await openExplorer({ mode: "pick", pick: "folder", path: up.folder, title: t("Destination folder"), label: t("Upload here"), needWritable: true });
  if (picked?.[0]) { up.folder = picked[0]; $("#up-folder").value = up.folder; }
});
$("#up-close").onclick = $("#up-cancel").onclick = () => {
  up.abort?.abort();
  $("#dlg-upload").close();
};
$("#up-start").onclick = guard(async () => {
  up.running = true; renderUpload();
  const preset = $("#up-preset").value, enqueue = $("#up-enqueue").checked;
  const sources = new Map(); // video rel → path on the server
  const music = [];          // music uploaded: queued as albums at the end
  try {
    for (const it of up.items.filter(i => i.state !== "done")) {
      try {
        it.state = "run"; it.error = null; renderUpload();
        if (it.kind === "preset") {
          const p = JSON.parse(await it.file.text());
          const body = p.settings ? { name: p.name ?? stem(it.name), description: p.description ?? null, settings: p.settings } : { name: stem(it.name), description: null, settings: p };
          await post("api/presets", body);
          it.state = "done"; continue;
        }
        const folder = it.rel.includes("/") ? join(up.folder, it.rel.split("/").slice(0, -1).join(sepOf(up.folder))) : up.folder;
        if (folder !== up.folder) await post("api/files/mkdir", { path: folder });
        // No room on the server for the video and its result: the server reads it from this browser while it encodes.
        if (it.kind === "video" && enqueue && !up.attachTo && folder === up.folder && await chooseStream(it)) {
          const st = await streamOne(it, preset);
          sources.set(it.rel, st.path);
          it.state = "done"; it.sent = it.size;
          renderUpload();
          continue;
        }
        const path = await uploadOne(it, folder);
        const r = await post(`api/uploads/${it.id}/complete`, {
          enqueue: enqueue && it.kind === "video", preset: preset || null, settings: preset ? null : state.form,
          attachTo: it.kind === "external" && (up.attachTo || it.job) ? (up.attachTo || it.job) : null,
          attachToSource: it.kind === "external" && it.video ? sources.get(it.video.rel) ?? null : null,
        });
        if (it.kind === "video") sources.set(it.rel, r.path);
        if (it.kind === "music" && enqueue && r.path) music.push(r.path);
        it.state = "done";
        it.note = r.attached ? t("attached") : r.added ? t("queued") : it.note;
      } catch (e) {
        if (e.name === "AbortError") throw e;
        it.state = "error"; it.error = e.message;
      }
      renderUpload();
    }
    if (music.length) {
      const m = await post("api/music", { paths: music, settings: musicDefaults() });
      if (m.added) toast(t("{0} album(s) queued, {1} tracks", m.added, m.tracks), "ok");
    }
    if (enqueue && up.items.some(i => i.state === "done")) document.dispatchEvent(new Event("kna:queued"));
    const ok = up.items.filter(i => i.state === "done").length, bad = up.items.filter(i => i.state === "error").length;
    toast(t("{0} uploaded", ok) + (bad ? " · " + t("{0} failed", bad) : ""), bad ? "err" : "ok");
    if (!bad) setTimeout(() => $("#dlg-upload").open && !up.running && $("#dlg-upload").close(), 1200);
  } finally { up.running = false; renderUpload(); up.onDone?.(); }
});

// ================================================================ streaming mode (the file stays in this browser)
// Same rule as the desktop app (TransferPlanner): the whole file when it and its result fit, streaming otherwise.
const GB = 1 << 30;
const margin = b => GB + b / 20;
function expectedResult(size) {
  const e = state.form?.encoder;
  return e?.rateControl === "TargetSize" && e?.targetSizeMB > 0 ? e.targetSizeMB * (1 << 20) : size;
}
async function chooseStream(it) {
  const mode = $("#up-transfer").value;
  if (mode === "upload") return false;
  const space = await api("GET", "api/space").catch(() => null);
  if (!space?.streaming) return false;
  // The same file dropped again after the page was closed: the server is still waiting for it.
  const waiting = (await api("GET", "api/streams").catch(() => [])).find(s => s.name === it.name && s.size === it.size && s.job && !["Done", "Warning", "Error"].includes(s.status));
  if (waiting) { it.resume = waiting; return true; }
  if (mode === "stream") return true;
  const result = expectedResult(it.size);
  if (space.free < 0 || space.free >= it.size + result + margin(it.size + result)) return false;
  if (space.free >= result + margin(result)) {
    it.note = t("The server has room only for the result ({0} free): it reads the file from this page while it encodes — keep the page open until it is done.", fmtSize(space.free));
    return true;
  }
  throw new Error(t("the server has no room even for the result ({0} free, about {1} needed): free space on the server, or send it with the desktop app, which takes the video back while the server encodes it (a browser can't make the file)",
    fmtSize(space.free), fmtSize(result + margin(result))));
}

/** Streams served by this page: id → { file, block, name }. */
const serving = new Map();
async function streamOne(it, preset) {
  let st = it.resume;
  if (!st) {
    // The speed test also finds the largest piece a reverse proxy lets through.
    let block = 4 << 20, speed = 0;
    for (;;) {
      const t0 = performance.now();
      const res = await fetch("api/speedtest", { method: "PUT", body: it.file.slice(0, Math.min(block, it.size)), headers: { "Content-Type": "application/octet-stream" } });
      if (res.status === 413 && block > 256 << 10) { block = Math.max(256 << 10, block >> 2); continue; }
      speed = Math.min(block, it.size) / Math.max(0.001, (performance.now() - t0) / 1000);
      break;
    }
    st = await post("api/streams", { name: it.name, size: it.size, settings: preset ? null : state.form, preset: preset || null, block, forClient: false });
    const minutes = Math.max(1, Math.ceil(it.size / speed / 60));
    toast(t("{0} is streamed from this page ({1}/s, about {2} min to read it): keep the page open until it is encoded.", it.name, fmtSize(speed), minutes), "ok");
  } else toast(t("{0}: the server goes on reading it from this page.", it.name), "ok");
  it.note = t("streamed from this page: keep it open until it is encoded");
  serve(st.id, it.file, st.block, st.job);
  return st;
}

function serve(id, file, block, job) {
  if (serving.has(id)) return;
  serving.set(id, { file, block, job });
  renderStreaming();
  const worker = async () => {
    let failures = 0;
    while (serving.has(id)) {
      try {
        const res = await fetch(`api/streams/${id}/wants?max=2`);
        if (res.status === 410 || res.status === 404) break;
        if (!res.ok) throw new Error(res.statusText);
        const { blocks } = await res.json();
        for (const i of blocks) {
          const r = await fetch(`api/streams/${id}/blocks/${i}`, { method: "PUT", body: file.slice(i * block, Math.min(file.size, (i + 1) * block)), headers: { "Content-Type": "application/octet-stream" } });
          if (r.status === 410 || r.status === 404) { serving.delete(id); break; }
        }
        failures = 0;
      } catch {
        await new Promise(r => setTimeout(r, 1000 * Math.min(30, 2 * ++failures)));
      }
    }
    if (serving.delete(id)) renderStreaming();
  };
  for (let n = 0; n < 3; n++) worker();
}

/** Streams whose encode still needs this page (a finished job only keeps its result). */
const needed = () => [...serving.values()].filter(s => !["Done", "Warning", "Error"].includes(state.jobs.get(s.job)?.status)).length;
setInterval(() => serving.size && renderStreaming(), 3000);

function renderStreaming() {
  let el = $("#streaming-banner");
  if (!el) {
    el = document.createElement("div");
    el.id = "streaming-banner";
    el.className = "streaming-banner";
    document.body.append(el);
  }
  const n = needed();
  el.hidden = n === 0;
  el.textContent = "⇅ " + t("{0} file(s) streamed from this page to the server: keep it open until they are encoded.", n);
}
// Closing the page while the server reads from it: the encodes wait (drop the same file again to go on).
window.addEventListener("beforeunload", e => { if (needed() > 0) { e.preventDefault(); e.returnValue = ""; } });

// A reverse proxy may refuse 16 MB pieces (nginx accepts 1 MB unless configured): the pieces get smaller by themselves.
let chunkLimit = Infinity;

/** Sends one file in 16 MB chunks; resumes from the offset the server reports (409) and retries network errors. */
async function uploadOne(it, folder) {
  const c = await post("api/uploads", { name: it.name, size: it.size, folder });
  it.id = c.id; it.sent = c.offset;
  let chunk = Math.min(c.chunk || 16 << 20, chunkLimit);
  let failures = 0;
  while (it.sent < it.size) {
    up.abort = new AbortController();
    const end = Math.min(it.size, it.sent + chunk);
    try {
      const res = await fetch(`api/uploads/${it.id}?offset=${it.sent}`, { method: "PUT", body: it.file.slice(it.sent, end), signal: up.abort.signal, headers: { "Content-Type": "application/octet-stream" } });
      const j = await res.json().catch(() => ({}));
      if (res.status === 409) { it.sent = j.offset; continue; }
      if (res.status === 413 && chunk > 256 << 10) { chunk = chunkLimit = Math.max(256 << 10, chunk >> 2); continue; }
      if (res.status === 413) throw new Error(t("The reverse proxy in front of KnA refuses even small uploads (HTTP 413): raise its request size limit (nginx: client_max_body_size 32m)."));
      if (!res.ok) throw new Error(j.detail || j.title || res.statusText);
      it.sent = j.offset; failures = 0;
      renderUpload();
    } catch (e) {
      if (e.name === "AbortError") { await api("DELETE", `api/uploads/${it.id}`).catch(() => {}); throw e; }
      if (++failures > 5) throw e;
      await new Promise(r => setTimeout(r, 1000 * failures));
      const s = await api("GET", `api/uploads/${it.id}`).catch(() => null);
      if (s) it.sent = s.offset;
    }
  }
  return folder;
}

// ================================================================ drag & drop
let dragDepth = 0;
const hasFiles = e => [...(e.dataTransfer?.types ?? [])].some(x => x === "Files" || x === "application/x-kna-paths");
document.addEventListener("dragenter", e => {
  if (!hasFiles(e) || document.querySelector("dialog[open]")) return;   // the file manager handles its own drops
  dragDepth++;
  const internal = e.dataTransfer.types.includes("application/x-kna-paths");
  $("#drop-hint").textContent = internal ? t("Drop on the queue to add, or on a job to attach.") : t("Videos are queued, subtitles / audio / fonts join their video, presets are imported.");
  $("#drop-overlay").hidden = internal; // server paths: the queue itself is the target
});
document.addEventListener("dragleave", () => { if (--dragDepth <= 0) { dragDepth = 0; $("#drop-overlay").hidden = true; $$(".job.drop-target").forEach(x => x.classList.remove("drop-target")); } });
document.addEventListener("dragover", e => {
  if (!hasFiles(e)) return;
  e.preventDefault();
  e.dataTransfer.dropEffect = "copy";
  const job = e.target.closest?.(".job");
  $$(".job.drop-target").forEach(x => x !== job && x.classList.remove("drop-target"));
  job?.classList.add("drop-target");
});
document.addEventListener("drop", guard(async e => {
  if (!hasFiles(e)) return;
  e.preventDefault();
  dragDepth = 0;
  $("#drop-overlay").hidden = true;
  const job = e.target.closest?.(".job")?.dataset.id ?? null;
  $$(".job.drop-target").forEach(x => x.classList.remove("drop-target"));
  const internal = e.dataTransfer.getData("application/x-kna-paths");
  if (internal) return queuePaths(JSON.parse(internal), job);
  const items = await collectDropped(e.dataTransfer);
  if (job && items.some(i => isVideo(i.rel))) toast(t("Videos dropped on a job are uploaded and queued as new jobs."), "ok");
  await openUpload(items, null, job && items.every(i => !isVideo(i.rel)) ? job : null);
}));

/** Files and whole folders (Chrome, Edge, Firefox, Safari) with their relative paths. */
export async function collectDropped(dt) {
  const entries = [...dt.items ?? []].map(i => i.webkitGetAsEntry?.()).filter(Boolean);
  if (!entries.length) return [...dt.files].map(f => ({ file: f, rel: f.name }));
  const out = [];
  const walk = async (entry, prefix) => {
    if (entry.isFile) {
      const f = await new Promise((res, rej) => entry.file(res, rej));
      if (!f.name.startsWith(".")) out.push({ file: f, rel: prefix + f.name });
    } else if (entry.isDirectory) {
      const reader = entry.createReader();
      let batch;
      do {
        batch = await new Promise((res, rej) => reader.readEntries(res, rej));
        for (const child of batch) await walk(child, prefix + entry.name + "/");
      } while (batch.length);
    }
  };
  for (const en of entries) await walk(en, "");
  return out;
}
