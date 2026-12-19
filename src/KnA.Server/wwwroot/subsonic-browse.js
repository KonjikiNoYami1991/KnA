// Subsonic library browser (point 7): artists → albums → songs, playlists, starred items and search, read by the KnA
// server from the user's own libraries. What is ticked is converted with the music panel's settings: the server
// downloads the originals (never a transcode) and queues one job per album or playlist (a playlist gets an .m3u8).
import { $, esc, t, api, post, toast, guard, fillSelect, fmtTime } from "./core.js";

let accounts = [];
let settings = null;
let onDone = null;
let stack = [];               // views opened, for "Back": { view, id, title }
const picked = new Map();     // "kind:id" → { kind, id }

const acc = () => $("#sb-account").value;

/** The user's libraries. */
export async function subsonicAccounts() {
  try { accounts = (await api("GET", "api/subsonic")).accounts ?? []; } catch { accounts = []; }
  return accounts;
}

const row = (kind, id, name, sub, open = false) => {
  const key = `${kind}:${id}`;
  const box = kind === "artist" ? "" : `<input type="checkbox" data-pick="${esc(key)}" ${picked.has(key) ? "checked" : ""}>`;
  const title = open ? `<a href="#" data-open="${esc(kind)}" data-id="${esc(id)}" data-title="${esc(name)}">${esc(name)}</a>` : esc(name);
  return `<div class="sb-row">${box}<span class="grow">${title}</span><span class="muted small">${esc(sub ?? "")}</span></div>`;
};
const artistRow = a => row("artist", a.id, a.name, a.albumCount ? t("{0} albums", a.albumCount) : "", true);
const albumRow = a => row("album", a.id, a.name, [a.artist, a.year, a.songCount ? t("{0} tracks", a.songCount) : ""].filter(Boolean).join(" · "), true);
const playlistRow = p => row("playlist", p.id, p.name, [p.owner, t("{0} tracks", p.songCount)].filter(Boolean).join(" · "), true);
const songRow = s => row("song", s.id, (s.track ? String(s.track).padStart(2, "0") + " " : "") + s.title,
  [s.artist, s.summary, s.durationSeconds ? fmtTime(s.durationSeconds) : ""].filter(Boolean).join(" · "));
const section = (title, items, fn) => items?.length ? `<h3>${esc(title)}</h3>` + items.map(fn).join("") : "";

async function show(view, id = null, title = "", push = true) {
  if (push) stack.push({ view, id, title });
  $("#sb-back").hidden = stack.length <= 1;
  $("#sb-title").textContent = title;
  $("#sb-search-row").hidden = stack[0]?.view !== "search";
  for (const b of $("#sb-tabs").querySelectorAll("button")) b.classList.toggle("on", b.dataset.view === stack[0]?.view);
  const list = $("#sb-list");
  if (view === "search" && id == null) { list.innerHTML = ""; $("#sb-q").focus(); return; }
  list.innerHTML = `<p class="muted small">${esc(t("Loading…"))}</p>`;
  const q = new URLSearchParams({ view });
  if (view === "search") q.set("q", id); else if (id) q.set("id", id);
  let r;
  try { r = await api("GET", `api/subsonic/${encodeURIComponent(acc())}/browse?${q}`); }
  catch (e) { list.innerHTML = `<p class="note">✕ ${esc(e.message)}</p>`; return; }
  const html =
    view === "artists" ? r.artists.map(artistRow).join("") :
    view === "artist" ? r.albums.map(albumRow).join("") :
    view === "playlists" ? r.playlists.map(playlistRow).join("") :
    view === "album" || view === "playlist" ? r.songs.map(songRow).join("") :
    section(t("Artists"), r.artists, artistRow) + section(t("Albums"), r.albums, albumRow) + section(t("Songs"), r.songs, songRow);
  list.innerHTML = html || `<p class="muted small">${esc(t("Nothing here."))}</p>`;
}

function tab(view) {
  stack = [];
  return show(view, null, "");
}

function count() {
  const n = picked.size;
  $("#sb-picked").textContent = n ? t("{0} selected", n) : t("Tick albums, playlists or songs to convert.");
  $("#sb-convert").disabled = n === 0;
}

/** Opens the browser; what is ticked is converted with <settings> (the music panel's), then <done> runs. */
export async function openSubsonicBrowser(musicSettings, done) {
  settings = musicSettings;
  onDone = done;
  await subsonicAccounts();
  if (!accounts.length) { toast(t("No Subsonic library yet: add one in Settings → Subsonic libraries (or in your account, My Subsonic libraries)."), "err"); return; }
  fillSelect($("#sb-account"), accounts.map(a => ({ value: a.id, label: a.name || a.url })), $("#sb-account").value || accounts[0].id);
  picked.clear();
  count();
  fillDelivery();
  $("#sb-settings").textContent = t("Converted as set in the music panel.");
  $("#dlg-subsonic").showModal();
  await tab("artists");
}

$("#sb-tabs").onclick = guard(async e => { const v = e.target.closest("[data-view]")?.dataset.view; if (v) await tab(v); });
// where the results go: written back only for a library whose folder KnA can reach
function fillDelivery() {
  const a = accounts.find(x => x.id === acc());
  const items = [{ value: "Download", label: t("Results: into the output folder") }];
  if (a?.writeFolder || a?.remote?.host) items.push({ value: "WriteBack", label: t("Results: next to the originals in the library") }, { value: "Both", label: t("Results: both") });
  fillSelect($("#sb-delivery"), items, "Download");
  $("#sb-delivery").hidden = items.length === 1;
}
$("#sb-account").onchange = guard(async () => { picked.clear(); count(); fillDelivery(); await tab(stack[0]?.view ?? "artists"); });
$("#sb-back").onclick = guard(async () => {
  stack.pop();
  const top = stack[stack.length - 1];
  if (top) await show(top.view, top.id, top.title, false);
});
const search = guard(async () => { const q = $("#sb-q").value.trim(); stack = [{ view: "search", id: null, title: "" }]; await show("search", q, q ? `“${q}”` : ""); });
$("#sb-go").onclick = search;
$("#sb-q").addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); search(); } });
$("#sb-list").addEventListener("click", guard(async e => {
  const link = e.target.closest("[data-open]");
  if (!link) return;
  e.preventDefault();
  await show(link.dataset.open, link.dataset.id, link.dataset.title);
}));
$("#sb-list").addEventListener("change", e => {
  const key = e.target.dataset?.pick;
  if (!key) return;
  const [kind, ...rest] = key.split(":");
  if (e.target.checked) picked.set(key, { kind, id: rest.join(":") }); else picked.delete(key);
  count();
});
$("#sb-convert").onclick = guard(async () => {
  const byKind = {};
  for (const p of picked.values()) (byKind[p.kind] ??= []).push(p.id);
  let jobs = 0, tracks = 0;
  $("#sb-convert").disabled = true;
  try {
    for (const [kind, ids] of Object.entries(byKind)) {
      const r = await post(`api/subsonic/${encodeURIComponent(acc())}/convert`, { kind, ids, settings, delivery: $("#sb-delivery").value || "Download" });
      jobs += r.added; tracks += r.tracks;
    }
  } finally { count(); }
  toast(jobs ? t("{0} album(s) queued, {1} tracks", jobs, tracks) : t("No music files found"), jobs ? "ok" : "err");
  if (jobs) { $("#dlg-subsonic").close(); onDone?.(); }
});
