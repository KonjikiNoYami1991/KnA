// The overview: what is being encoded, what needs a look, the latest results, the disks and the machine; and the
// switch between the pages (side bar, at the bottom on a phone).
import { $, $$, esc, state, t, api, post, guard, fmtTime, fmtSize, label, showText, causesOf } from "./core.js";

let view = "home", overview = null, machine = null, self = null, drawn = false, started = false, picture = "";
const HOUR = 3600, DAY = 24 * HOUR;

export function setView(name) {
  view = name === "queue" ? "queue" : "home";
  $("#view-home").hidden = view !== "home";
  $("#view-queue").hidden = view !== "queue";
  $$("#side-nav [data-view]").forEach(b => {
    b.classList.toggle("on", b.dataset.view === view);
    b.toggleAttribute("aria-current", b.dataset.view === view);
  });
  // The address keeps the page: reload and "back" work.
  if ((location.hash === "#queue") !== (view === "queue")) location.hash = view === "queue" ? "queue" : "";
  window.scrollTo(0, 0);
  if (view === "home") { homeChanged(); refresh(); }
}

export function initHome() {
  $$("#side-nav [data-view]").forEach(b => { b.onclick = () => setView(b.dataset.view); });
  addEventListener("hashchange", () => { if ((location.hash === "#queue") !== (view === "queue")) setView(location.hash.slice(1)); });
  // Something was added: on to the queue, with its settings and Start.
  document.addEventListener("kna:queued", () => setView("queue"));
  document.addEventListener("visibilitychange", refresh);
  setInterval(readOverview, 60_000);
  setInterval(readMachine, 4_000);
  $("#view-home").addEventListener("click", guard(async e => {
    const b = e.target.closest("[data-go]"); if (!b) return;
    const id = b.dataset.id, go = b.dataset.go;
    if (go === "queue") setView("queue");
    else if (go === "self-hide") { self = await post("api/self/hide", { key: id }); homeChanged(); }
    else if (go === "self-show") { self = await post("api/self/show"); homeChanged(); }
    else if (go === "self-check") { b.disabled = true; try { self = await post("api/self/check"); } finally { b.disabled = false; } homeChanged(); }
    else if (go === "retry") await post("api/jobs/reset", { ids: [id] });
    else if (go === "log") showText(t("Log") + " — " + (state.jobs.get(id)?.fileName ?? ""), await api("GET", `api/jobs/${id}/log`) || t("(empty — the log fills while the file is processed)"));
    else $("#btn-" + go).click();
  }));
  $("#now-img").onload = e => { e.target.hidden = false; };
  $("#now-img").onerror = e => { e.target.hidden = true; };
  setView(location.hash.slice(1));
}

// Only while somebody looks: the disks may be a sleeping NAS.
const watched = () => view === "home" && !document.hidden && !!state.settings;
function refresh() { readOverview(); readMachine(); selfChanged(); }
/** What KnA noticed by itself (administrators): read again when the server says that it changed. */
export async function selfChanged() {
  if (!watched() || !state.user?.isAdmin) return;
  try { self = await api("GET", "api/self"); homeChanged(); } catch { /* the next one */ }
}
async function readOverview() {
  if (!watched()) return;
  try { overview = await api("GET", "api/overview"); homeChanged(); } catch { /* the next one */ }
}
async function readMachine() {
  if (!watched() || !state.user?.isAdmin) return;
  try { machine = await api("GET", "api/machine"); homeChanged(); } catch { /* the next one */ }
}

/** The queue changed: redrawn once per frame, however many events came. */
let finished = "";
export function homeChanged() {
  if (!started && state.settings) { started = true; refresh(); }
  const count = [...state.jobs.values()].filter(j => j.status === "Ready").length;
  $("#nav-count").textContent = count;
  $("#nav-count").hidden = !count;
  // Something ended (or left the queue): results and disks are read again.
  const now = [...state.jobs.values()].filter(j => j.status === "Done" || j.status === "Warning").map(j => j.id).join();
  if (now !== finished) { finished = now; readOverview(); }
  if (view !== "home" || drawn || !state.settings) return;
  drawn = true;
  requestAnimationFrame(() => { drawn = false; draw(); });
}

/** Changes the page only when the text differs: selections, focus and hovers survive the events. */
function put(sel, html) {
  const el = $(sel);
  if (el.knaHtml !== html) { el.knaHtml = html; el.innerHTML = html; }
}
const button = (go, text, icon, cls = "", id = "") =>
  `<button class="btn ${cls}" data-go="${go}" ${id ? `data-id="${esc(id)}"` : ""} title="${esc(text)}">${icon ? `<svg><use href="#i-${icon}"/></svg>` : ""}<span>${esc(text)}</span></button>`;
const meter = (percent, low = false) =>
  `<div class="bar ${low ? "low" : ""}"><i style="width:${Math.max(0, Math.min(100, percent)).toFixed(1)}%"></i></div>`;

function draw() {
  const jobs = state.order.map(id => state.jobs.get(id)).filter(Boolean);
  const cur = jobs.find(j => j.status === "Running" || j.status === "Paused");
  const ready = jobs.filter(j => j.status === "Ready");
  drawNow(cur, ready);
  drawTiles(jobs, cur, ready);
  drawAttention(jobs);
  drawRecent();
  drawDisks();
  drawMachine();
}

function drawNow(cur, ready) {
  $("#home-now").classList.toggle("active", !!cur);
  $("#now-icon").setAttribute("href", cur?.music ? "#i-music" : "#i-film");
  // A frame of the film near the point reached, a new one every tenth; not for sources that live on another computer.
  let src = "";
  if (cur && !cur.music && !cur.stream && cur.durationSeconds > 0) {
    const step = Math.min(9, Math.floor(cur.percent / 10));
    src = `api/jobs/${cur.id}/preview/thumb?t=${(cur.durationSeconds * (step + .5) / 10).toFixed(1)}&w=480`;
  }
  if (src !== picture) {
    picture = src;
    if (src) $("#now-img").src = src; else { $("#now-img").hidden = true; $("#now-img").removeAttribute("src"); }
  }
  if (cur) {
    const paused = cur.status === "Paused";
    const facts = [
      cur.encoding && cur.remainingSeconds != null ? [t("Time left"), fmtTime(cur.remainingSeconds)] : null,
      [t("elapsed"), fmtTime(cur.elapsedSeconds)],
      cur.fps ? ["fps", cur.fps.toFixed(0)] : null,
      cur.speed ? [t("Speed"), cur.speed.toFixed(2) + "×"] : null,
      cur.estimatedSize ? [t("size"), "~" + fmtSize(cur.estimatedSize)] : null,
    ].filter(Boolean);
    put("#now-body", `
      <span class="badge ${paused ? "paused" : "running"}">${paused ? "❚❚ " + esc(t("Paused")) : "▶ " + esc(cur.encoding ? t("Encoding") : cur.stage || t("Running"))}</span>
      <h1 title="${esc(cur.sourcePath)}">${esc(cur.fileName)}</h1>
      <div class="now-progress"><strong>${cur.indeterminate ? "…" : Math.round(cur.percent) + "%"}</strong>
        <div class="bar ${cur.indeterminate ? "indet" : ""}"><i style="width:${cur.indeterminate ? 30 : cur.percent}%"></i></div></div>
      <dl class="facts">${facts.map(([k, v]) => `<div><dt>${esc(k)}</dt><dd>${esc(v)}</dd></div>`).join("")}</dl>`);
  } else if (state.queue?.otherAccount) {
    put("#now-body", `<h1>${esc(t("Another account's file is being encoded"))}</h1><p class="muted">${esc(t("Yours start when it is their turn."))}</p>`);
  } else if (ready.length) {
    put("#now-body", `<h1>${esc(t("{0} file(s) ready", ready.length))}</h1><p class="muted">${esc(t("Press Start and KnA does the rest."))}</p>
      <div class="now-actions">${button("start", t("Start"), "play", "primary")}${button("queue", t("Queue"), "list")}</div>`);
  } else {
    put("#now-body", `<h1>${esc(t("What are we converting today?"))}</h1>
      <p class="muted">${esc(t("Pick files on the server, send them from this device or bring in an album."))}</p>
      <div class="now-actions">${button("add", t("Add files"), "plus", "primary")}${button("upload", t("Upload"), "upload")}${button("music", t("Music"), "music")}</div>`);
  }
}

const troubled = j => j.status === "Error" || j.status === "Warning" || (j.status === "Ready" && !!j.probeError);

function drawTiles(jobs, cur, ready) {
  // The rest of the queue at the speed of the file being encoded: said only when every length is known.
  const videos = ready.filter(j => !j.probeError);
  let left = null;
  if (cur?.encoding && cur.remainingSeconds != null && videos.every(j => !j.music && j.durationSeconds > 0) && (cur.speed > 0 || !videos.length))
    left = cur.remainingSeconds + videos.reduce((a, j) => a + j.durationSeconds / cur.speed, 0);
  const bad = jobs.filter(troubled).length;
  const tile = (icon, value, name, cls = "") =>
    `<button class="tile ${cls}" data-go="queue"><svg><use href="#i-${icon}"/></svg><span><strong>${esc(value)}</strong><small>${esc(name)}</small></span></button>`;
  put("#home-tiles", tile("list", ready.length, t("Waiting in the queue"))
    + tile("clock", left == null ? "–" : videos.length ? t("about {0}", fmtTime(left)) : fmtTime(left), t("To the end of the queue"))
    + tile("check", jobs.filter(j => j.status === "Done" || j.status === "Warning").length, t("Finished"), "good")
    + tile("info", bad, t("With a problem"), bad ? "bad" : ""));
}

function drawAttention(jobs) {
  // KnA's own check says more (why, what to do): what it already tells is not repeated.
  const notices = self?.notices ?? [], told = key => notices.some(n => n.key === key);
  const rows = notices.map(n => `<div class="home-row note ${{ Failed: "err", Warning: "warn" }[n.state] ?? "good"}"><svg><use href="#i-${{ Room: "save", Drives: "save", Folders: "folder", Card: "chip" }[n.area] ?? "gear"}"/></svg>
      <div><b>${esc(n.title)}</b>${n.detail ? `<small>${esc(n.detail)}</small>` : ""}${n.advice ? `<p>${esc(n.advice)}</p>` : ""}</div>
      <span class="home-act">${button("self-hide", t("Do not tell me again"), "x", "ghost sm", n.key)}</span></div>`);
  rows.push(...(overview?.disks ?? []).filter(d => d.low && !d.folders.some(f => told("Room:" + f))).map(d =>
    `<div class="home-row err"><svg><use href="#i-save"/></svg><div><b>${esc(t("Almost full: {0} ({1} free)", d.folders[0], fmtSize(d.free)))}</b></div></div>`));
  if (state.tools && !state.tools.ffmpeg && !told("Programs:ffmpeg")) rows.unshift(`<div class="home-row err"><svg><use href="#i-info"/></svg><div><b>${esc(t("FFmpeg not found."))}</b></div></div>`);
  const bad = jobs.filter(troubled);
  for (const j of bad.slice(0, 4)) {
    const failed = j.status === "Error";
    rows.push(`<div class="home-row ${j.status === "Warning" ? "warn" : "err"}"><svg><use href="#i-info"/></svg>
      <div><b title="${esc(j.sourcePath)}">${esc(j.fileName)}</b>${j.explanation
        ? causesOf(j).map(c => `<small>${esc(c.title)}</small><p>${esc(j.explanation.causes.length ? c.advice : j.explanation.detail)}</p>`).join("")
        : `<small title="${esc(j.message ?? j.probeError ?? "")}">${esc(j.message ?? j.probeError ?? "")}</small>`}</div>
      <span class="home-act">${failed ? button("retry", t("Retry"), "redo", "ghost sm", j.id) : ""}${button("log", t("Log"), "log", "ghost sm", j.id)}</span></div>`);
  }
  if (bad.length > 4) rows.push(button("queue", t("{0} more in the queue", bad.length - 4), "", "ghost sm"));
  $("#home-attn-card").hidden = !rows.length;
  put("#home-attn", rows.join(""));
}

function drawRecent() {
  if (!overview) return;
  put("#home-recent", overview.recent.map(r => {
    const saved = r.comparable && r.sourceBytes ? Math.round((1 - r.outputBytes / r.sourceBytes) * 100) : null;
    const when = r.finished ? new Date(r.finished) : null;
    const today = when && when.toDateString() === new Date().toDateString();
    const facts = [when ? (today ? when.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" }) : when.toLocaleDateString()) : null,
      r.seconds ? t("took") + " " + fmtTime(r.seconds) : null,
      r.sourceBytes && r.outputBytes ? `${fmtSize(r.sourceBytes)} → ${fmtSize(r.outputBytes)}` : r.outputBytes ? fmtSize(r.outputBytes) : null].filter(Boolean);
    return `<div class="home-row ${r.status === "Warning" ? "warn" : "ok"}"><svg><use href="#i-${r.status === "Warning" ? "info" : "check"}"/></svg>
      <div><b title="${esc(r.name)}">${esc(r.name)}</b><small>${esc(facts.join(" · "))}</small></div>
      ${saved ? `<span class="chip ${saved > 0 ? "ok" : ""}">${saved > 0 ? "−" : "+"}${Math.abs(saved)}%</span>` : ""}
      ${r.downloadable ? `<a class="btn ghost icon sm" href="api/jobs/${r.id}/download" download title="${esc(t("Download the result"))}"><svg><use href="#i-download"/></svg></a>` : ""}</div>`;
  }).join("") || `<p class="muted small">${esc(t("Nothing finished yet: the results will appear here."))}</p>`);
}

function drawDisks() {
  if (!overview) return;
  put("#home-disks", overview.disks.map(d => {
    const used = (1 - d.free / d.total) * 100;
    return `<div class="home-meter"><div><b title="${esc(d.folders.join("\n"))}">${esc(d.folders.join(", "))}</b><span>${Math.round(used)}%</span></div>${meter(used, d.low)}
      <small>${esc(t("{0} free of {1}", fmtSize(d.free), fmtSize(d.total)))}${d.low ? ` · <b class="low">⚠ ${esc(t("Almost full"))}</b>` : ""}</small></div>`;
  }).join("") || `<p class="muted small">–</p>`);
}

function drawMachine() {
  $("#home-machine-card").hidden = !machine;
  if (!machine) return;
  const m = machine, rows = [];
  if (m.processor != null) rows.push(`<div class="home-meter"><div><b>${esc(t("Processor"))}</b><span>${Math.round(m.processor)}%</span></div>${meter(m.processor)}</div>`);
  if (m.memoryTotal) rows.push(`<div class="home-meter"><div><b>${esc(t("Memory"))}</b><span>${Math.round(m.memoryUsed / m.memoryTotal * 100)}%</span></div>${meter(m.memoryUsed / m.memoryTotal * 100)}
    <small>${esc(t("{0} of {1} in use", fmtSize(m.memoryUsed), fmtSize(m.memoryTotal)))}</small></div>`);
  const enc = state.settings.capabilities?.encoders?.filter(e => e.works8Bit || e.works10Bit) ?? [];
  const cards = [...new Set(enc.map(e => e.backend))].filter(b => b !== "Software").map(b => label(state.options.backends, b));
  const up = m.uptime >= DAY ? t("{0} d {1} h", Math.floor(m.uptime / DAY), Math.floor(m.uptime % DAY / HOUR)) : t("{0} h {1} min", Math.floor(m.uptime / HOUR), Math.floor(m.uptime % HOUR / 60));
  if (enc.length) rows.push(`<div class="home-fact"><span>${esc(t("Encodes with"))}</span><b>${esc(cards.join(", ") || t("the processor (no graphics card encoder works here)"))}</b></div>`);
  rows.push(`<div class="home-fact"><span>${esc(t("KnA running for"))}</span><b>${esc(up)}</b></div>`);
  if (self) {
    const when = self.checked && new Date(self.checked), bad = self.notices.filter(n => n.state !== "Ok").length;
    const said = self.running ? t("Checking…") : !when ? t("in a moment") : (bad ? t("{0} to look at", bad) : t("all well")) + " · "
      + (when.toDateString() === new Date().toDateString() ? when.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" }) : when.toLocaleDateString());
    rows.push(`<div class="home-fact"><span title="${esc(t("At the start and once a day KnA checks its programs, its folders, the disks and the graphics card. Nothing is sent."))}">${esc(t("KnA checked itself"))}</span><b>${esc(said)}</b></div>`);
    if (when) rows.push(...self.unread.map(u => `<small class="muted">${esc(u)}</small>`),
      `<div class="home-self">${button("self-check", t("Check now"), "pulse", "ghost sm")}${self.hidden ? button("self-show", t("Show the hidden ones ({0})", self.hidden), "eye", "ghost sm") : ""}</div>`);
  }
  put("#home-machine", rows.join(""));
}
