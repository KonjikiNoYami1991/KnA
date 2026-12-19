// Fix the tags (Autotagger, point 7): an album folder looked up on MusicBrainz, the releases that fit side by side with
// the files' tags, the chosen one written (with the user's changes) and undoable. Same features as the desktop's TaggerWindow.
import { $, esc, t, api, post, toast, guard, state } from "./core.js";
import { openExplorer } from "./explorer.js";

let found = null, chosen = null;
const pct = s => Math.round(s * 100) + "%";
const len = s => s ? `${Math.floor(s / 60)}:${String(Math.round(s % 60)).padStart(2, "0")}` : "";

export async function openTagger(folder) {
  found = chosen = null;
  $("#tg-folder").value = folder ?? "";
  $("#tg-cands").innerHTML = "";
  $("#tg-review").hidden = true;
  $("#tg-status").textContent = "";
  $("#tg-note").textContent = "";
  $("#tg-write").disabled = true;
  $("#dlg-tagger").showModal();
  await Promise.all([loadUndo(), loadAcoustId()]);
  if (!folder) await pick();
}

async function pick() {
  const picked = await openExplorer({ mode: "pick", pick: "folder", title: t("Fix the tags"), label: t("Choose this folder") });
  if (!picked?.[0]) return;
  $("#tg-folder").value = picked[0];
  await lookup();
}

async function lookup() {
  const folder = $("#tg-folder").value;
  if (!folder) return;
  $("#tg-status").textContent = t("Looking up on MusicBrainz (one request a second)…");
  $("#tg-cands").innerHTML = "";
  $("#tg-review").hidden = true;
  $("#tg-write").disabled = true;
  try { found = await post("api/tagger/lookup", { folder }); }
  catch (e) { $("#tg-status").textContent = "✕ " + e.message; return; }
  const q = [found.album, found.artist].filter(Boolean).join(" · ");
  $("#tg-status").textContent = t("{0} files · searched for {1}", found.files.length, q) + (found.problems.length ? " · ⚠ " + found.problems.join("; ") : "")
    + (found.writable ? "" : " · " + t("KnA cannot write into this folder."));
  $("#tg-cands").innerHTML = found.candidates.map((c, i) => `
    <label class="acc-row" data-i="${i}">
      <input type="radio" name="tg-cand" value="${i}">
      <b>${esc(c.title)}</b> <span>${esc(c.artist)}</span>
      <span class="chip ${c.certain ? "ok" : ""}">${esc(pct(c.score))}${c.certain ? " ✓" : ""}</span>
      <span class="chip">${esc([c.date, c.country, c.formats, t("{0} tracks", c.tracks)].filter(Boolean).join(" · "))}</span>
      ${c.hasFront ? `<span class="chip">🖼 ${esc(t("cover"))}</span>` : ""}
      <a class="small" href="https://musicbrainz.org/release/${encodeURIComponent(c.id)}" target="_blank" rel="noopener">MusicBrainz ↗</a>
      ${c.label || c.catalogNumber || c.disambiguation ? `<span class="note">${esc([c.label, c.catalogNumber, c.disambiguation].filter(Boolean).join(" · "))}</span>` : ""}
      ${c.notes.length ? `<span class="note">⚠ ${esc(c.notes.join(" · "))}</span>` : ""}
    </label>`).join("") || `<p class="muted small">${esc(t("MusicBrainz has nothing that fits."))}</p>`;
  if (found.candidates.length) { $("#tg-cands input").checked = true; choose(0); }
}

function choose(i) {
  chosen = found.candidates[i];
  $("#tg-album").value = chosen.title;
  $("#tg-albumartist").value = chosen.artist;
  $("#tg-date").value = chosen.date ?? "";
  $("#tg-cover-field").hidden = !chosen.hasFront;
  $("#tg-rows").innerHTML = chosen.pairs.map(p => `
    <tr data-path="${esc(p.path)}">
      <td class="mono small">${esc(p.name)}</td>
      <td>${esc(p.current ?? "")} <span class="muted">${esc(len(p.seconds))}</span></td>
      <td>${p.title == null ? `<span class="muted">${esc(t("no track for this file"))}</span>` : `<input value="${esc(p.title)}">`}</td>
      <td class="small ${p.difference > 5 ? "far" : "muted"}">${p.number ? esc((chosen.tracks > 0 && p.disc > 1 ? p.disc + "-" : "") + p.number) : ""}${p.difference != null ? ` · ±${p.difference.toFixed(1)} s` : ""}</td>
    </tr>`).join("");
  $("#tg-review").hidden = false;
  $("#tg-write").disabled = !found.writable;
  $("#tg-note").textContent = chosen.certain ? t("A sure match.") : t("Not sure: check the tracks before writing.");
}

async function loadUndo() {
  let list = [];
  try { list = await api("GET", "api/tagger/undo"); } catch { list = []; }
  renderUndo(list);
}

function renderUndo(list) {
  $("#tg-undo-box").hidden = !list.length;
  $("#tg-undo").innerHTML = list.map(e => `
    <div class="acc-row" data-id="${esc(e.id)}"><b>${esc(e.label)}</b><span class="chip">${esc(t("{0} files", e.files))}</span>
      <span class="muted small">${esc(new Date(e.when).toLocaleString())}</span><span class="grow"></span>
      <button class="btn ghost sm" type="button" data-undo>${esc(t("Undo"))}</button></div>`).join("");
}

$("#tg-pick").onclick = guard(pick);
$("#tg-lookup").onclick = guard(lookup);
$("#tg-cands").onchange = e => { if (e.target.name === "tg-cand") choose(+e.target.value); };
$("#tg-write").onclick = guard(async () => {
  if (!chosen) return;
  const titles = {};
  for (const row of $("#tg-rows").querySelectorAll("tr[data-path]")) { const i = row.querySelector("input"); if (i) titles[row.dataset.path] = i.value; }
  const edits = { album: $("#tg-album").value, albumArtist: $("#tg-albumartist").value, date: $("#tg-date").value, titles, cover: $("#tg-cover").checked };
  $("#tg-write").disabled = true;
  try {
    const r = await post("api/tagger/write", { folder: $("#tg-folder").value, releaseId: chosen.id, edits });
    toast(t("Tags written to {0} files", r.written) + (r.problems.length ? " · ⚠ " + r.problems.join("; ") : ""), r.problems.length ? "err" : "ok");
    await loadUndo();
  } finally { $("#tg-write").disabled = false; }
});
$("#tg-undo").onclick = guard(async e => {
  const row = e.target.closest("[data-id]");
  if (!row || !e.target.closest("[data-undo]")) return;
  const r = await post(`api/tagger/undo/${encodeURIComponent(row.dataset.id)}`, {});
  renderUndo(r.list);
  toast(r.problems.length ? "⚠ " + r.problems.join("; ") : t("Tags put back"), r.problems.length ? "err" : "ok");
});

// ---------------------------------------------------------------- AcoustID: application key (admins) and the person's link
let polling = null;
async function loadAcoustId() {
  let a;
  try { a = await api("GET", "api/tagger/acoustid"); } catch { return; }
  const admin = !state.user || state.user.isAdmin;
  $("#tg-aid-key-row").hidden = !admin;
  $("#tg-aid-key-hint").hidden = a.appKey;
  $("#tg-aid-key-hint").textContent = admin
    ? t("Free application key: register KnA at acoustid.org/new-application (any name and version) and paste the key here. It stays on this machine.")
    : t("Fingerprints need an AcoustID application key: ask an administrator to add it.");
  $("#tg-aid-status").textContent = [
    a.appKey ? t("Application key: set") : t("Application key: missing"),
    a.linked ? t("Your account: linked") : t("Your account: not linked"),
    a.fingerprinter === "fpcalc" ? "fpcalc ✓" : a.fingerprinter === "ffmpeg" ? t("Fingerprints with FFmpeg (when it has Chromaprint)") : t("No fingerprinter found"),
  ].join(" · ");
  $("#tg-aid-link").hidden = a.linked || !a.appKey;
  $("#tg-aid-unlink").hidden = !a.linked;
}
$("#tg-aid-key-save").onclick = guard(async () => {
  await api("PUT", "api/tagger/acoustid", { clientKey: $("#tg-aid-key").value });
  $("#tg-aid-key").value = "";
  toast(t("Saved"), "ok");
  await loadAcoustId();
});
$("#tg-aid-unlink").onclick = guard(async () => { await api("DELETE", "api/tagger/acoustid/link"); await loadAcoustId(); });
$("#tg-aid-link").onclick = guard(async () => {
  const l = await post("api/tagger/acoustid/link", {});
  $("#tg-aid-code").innerHTML = `${esc(t("Open the link and approve the code:"))} <a href="${esc(l.url)}" target="_blank" rel="noopener">${esc(l.url)}</a> · <b class="mono">${esc(l.code)}</b>`;
  clearInterval(polling);
  const until = l.expires ? Date.parse(l.expires) : Date.now() + 15 * 60000;
  polling = setInterval(async () => {
    if (Date.now() > until || !$("#dlg-tagger").open) { clearInterval(polling); return; }
    let r; try { r = await api("GET", "api/tagger/acoustid/link"); } catch { return; }
    if (r.state === "pending") return;
    clearInterval(polling);
    $("#tg-aid-code").textContent = r.state === "approved" ? "✓ " + t("AcoustID account linked.") : "✕ " + t("The link was not approved ({0}).", r.state);
    await loadAcoustId();
  }, 4000);
});
