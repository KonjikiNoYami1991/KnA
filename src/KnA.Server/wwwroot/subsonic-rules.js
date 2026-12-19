// Settings → Subsonic libraries → Automatic rules (users: in their account dialog): new albums of a library that match
// a rule are converted by themselves. Same features as the desktop's SubsonicRulesPanel.
import { $, esc, t, api, post, toast, guard, fillSelect } from "./core.js";
import { musicDestinations } from "./music.js";

let rules = [], states = {}, libraries = [], editing = null;
const BITS = [[0, () => t("Any")], [16, () => "16-bit"], [24, () => "24-bit"]];
const RATES = [[0, () => t("Any")], [48000, () => "48 kHz"], [88200, () => "88.2 kHz"], [96000, () => "96 kHz"], [176400, () => "176.4 kHz"], [192000, () => "192 kHz"]];
const newId = () => Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2, "0")).join("");
const library = id => libraries.find(a => a.id === id);
const when = s => s ? new Date(s).toLocaleString() : "";

function render() {
  $("#sr-list").innerHTML = rules.map(r => {
    const st = states[r.id];
    const lib = library(r.accountId);
    const outcome = st?.lastMessage ? `${st.lastFailed ? "✕ " : ""}${st.lastMessage} · ${when(st.lastRun)}` : t("Not run yet.");
    return `<div class="acc-row" data-id="${esc(r.id)}">
      <b>${esc(r.name || lib?.name || lib?.url || "?")}</b>
      <span class="chip">${esc(lib?.name || lib?.url || "?")}</span>
      <span class="chip ${r.enabled ? "ok" : ""}">${esc(r.enabled ? t("on") : t("off"))}</span>
      <span class="grow"></span>
      <button class="btn ghost sm" type="button" data-ra="run">${esc(t("Run now"))}</button>
      <button class="btn ghost sm" type="button" data-ra="log">${esc(t("Log"))}</button>
      <button class="btn ghost sm" type="button" data-ra="edit">${esc(t("Edit"))}</button>
      <button class="btn ghost icon sm" type="button" data-ra="delete" title="${esc(t("Remove"))}"><svg><use href="#i-trash"/></svg></button>
      <span class="note">${esc(outcome)}</span>
      <pre class="note mono small" data-log hidden>${esc((st?.log ?? []).join("\n"))}</pre>
    </div>`;
  }).join("") || `<p class="muted small">${esc(t("No rule yet."))}</p>`;
}

function show(view) { rules = view.rules ?? []; states = view.states ?? {}; render(); }

/** Loads the rules (called with the libraries list each time it is shown or changed). */
export async function loadRules(accounts) {
  libraries = accounts;
  $("#sr-add").disabled = accounts.length === 0;
  show(await api("GET", "api/subsonic/rules"));
}

function fillDelivery() {
  const a = library($("#sr-account").value);
  const items = [{ value: "Download", label: t("Results: into the output folder") }];
  if (a?.writeFolder || a?.remote?.host) items.push({ value: "WriteBack", label: t("Results: next to the originals in the library") }, { value: "Both", label: t("Results: both") });
  const keep = items.some(i => i.value === editing?.delivery) ? editing.delivery : "Download";
  fillSelect($("#sr-delivery"), items, keep);
}

async function fillPlaylists() {
  const id = $("#sr-account").value, keep = editing?.playlistId ?? "";
  const base = [{ value: "", label: t("Any album") }];
  fillSelect($("#sr-playlist"), keep ? [...base, { value: keep, label: t("The playlist chosen before") }] : base, keep);
  try {
    const r = await api("GET", `api/subsonic/${encodeURIComponent(id)}/browse?view=playlists`);
    if ($("#sr-account").value !== id) return;
    fillSelect($("#sr-playlist"), [...base, ...r.playlists.map(p => ({ value: p.id, label: `${p.name} (${p.songCount})` }))],
      r.playlists.some(p => p.id === keep) ? keep : "");
  } catch { /* the library offline: the choice made before stays */ }
}

async function edit(r) {
  editing = r ?? { id: newId(), name: "", accountId: libraries[0]?.id ?? "", enabled: false, includeExisting: false, formats: [], minBitDepth: 0,
    minSampleRate: 0, genre: null, artist: null, playlistId: null, destinationId: null, delivery: "Download", intervalMinutes: 60 };
  $("#sr-name").value = editing.name;
  fillSelect($("#sr-account"), libraries.map(a => ({ value: a.id, label: a.name || a.url })), editing.accountId);
  $("#sr-formats").value = (editing.formats ?? []).join(", ");
  fillSelect($("#sr-bits"), BITS.map(([v, l]) => ({ value: v, label: l() })), editing.minBitDepth ?? 0);
  fillSelect($("#sr-rate"), RATES.map(([v, l]) => ({ value: v, label: l() })), editing.minSampleRate ?? 0);
  $("#sr-genre").value = editing.genre ?? "";
  $("#sr-artist").value = editing.artist ?? "";
  let dests = [];
  try { dests = await musicDestinations(); } catch { dests = []; }
  fillSelect($("#sr-dest"), [{ value: "", label: t("The music settings of the moment") }, ...dests.map(d => ({ value: d.id, label: d.name }))], editing.destinationId ?? "");
  fillDelivery();
  $("#sr-interval").value = Math.max(15, editing.intervalMinutes || 60);
  $("#sr-existing").checked = !!editing.includeExisting;
  $("#sr-autotag").checked = !!editing.autoTag;
  $("#sr-enabled").checked = !!editing.enabled;
  $("#sr-result").textContent = "";
  $("#sr-edit").hidden = false;
  fillPlaylists();
}

function fromForm() {
  const text = v => v.trim() || null;
  return { ...editing, name: $("#sr-name").value.trim(), accountId: $("#sr-account").value,
    formats: [...new Set($("#sr-formats").value.split(/[,;\s]+/).map(f => f.replace(/^\./, "").toLowerCase()).filter(Boolean))],
    minBitDepth: +$("#sr-bits").value, minSampleRate: +$("#sr-rate").value, genre: text($("#sr-genre").value), artist: text($("#sr-artist").value),
    playlistId: $("#sr-playlist").value || null, destinationId: $("#sr-dest").value || null, delivery: $("#sr-delivery").value || "Download",
    intervalMinutes: Math.max(15, +$("#sr-interval").value || 60), includeExisting: $("#sr-existing").checked, autoTag: $("#sr-autotag").checked, enabled: $("#sr-enabled").checked };
}

$("#sr-add").onclick = guard(() => edit(null));
$("#sr-cancel").onclick = () => { $("#sr-edit").hidden = true; };
$("#sr-account").onchange = () => { fillDelivery(); fillPlaylists(); };
// In the account dialog (a form) Enter would close it.
$("#sr-edit").addEventListener("keydown", e => { if (e.key === "Enter" && e.target.tagName === "INPUT") e.preventDefault(); });
$("#sr-try").onclick = guard(async () => {
  $("#sr-result").textContent = t("Connecting…");
  try {
    const r = await post("api/subsonic/rules/dryrun", fromForm());
    $("#sr-result").innerHTML = esc(r.message) + r.albums.map(a => `<br>• ${esc((a.artist ? a.artist + " - " : "") + a.name)} <span class="muted">(${esc(a.why)})</span>`).join("");
  } catch (e) { $("#sr-result").textContent = "✕ " + e.message; }
});
$("#sr-save").onclick = guard(async () => {
  const r = fromForm();
  const list = rules.filter(x => x.id !== r.id);
  const i = rules.findIndex(x => x.id === r.id);
  list.splice(i < 0 ? list.length : i, 0, r);
  try { show(await api("PUT", "api/subsonic/rules", { rules: list })); }
  catch (e) { $("#sr-result").textContent = "✕ " + e.message; return; }
  $("#sr-edit").hidden = true;
  toast(t("Saved"), "ok");
});
$("#sr-list").onclick = guard(async e => {
  const action = e.target.closest("[data-ra]")?.dataset.ra; if (!action) return;
  const row = e.target.closest("[data-id]");
  const r = rules.find(x => x.id === row.dataset.id);
  if (action === "edit") await edit(r);
  if (action === "log") { const log = row.querySelector("[data-log]"); log.hidden = !log.hidden; }
  if (action === "delete" && confirm(t("Remove the rule {0}? Files already converted stay.", r.name || library(r.accountId)?.name || "")))
    show(await api("PUT", "api/subsonic/rules", { rules: rules.filter(x => x.id !== r.id) }));
  if (action === "run") {
    row.querySelector(".note").textContent = t("Connecting…");
    const res = await post(`api/subsonic/rules/${encodeURIComponent(r.id)}/run`, {});
    show(res.view);
    toast(res.message, res.queued > 0 ? "ok" : "");
  }
});
