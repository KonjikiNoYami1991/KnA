// The audio converter (point 7 of docs/TODO.md): its settings dialog and the music jobs in the queue.
import { $, esc, state, t, api, post, toast, guard, fmtTime, fillSelect } from "./core.js";
import { openExplorer } from "./explorer.js";
import { openSubsonicBrowser, subsonicAccounts } from "./subsonic-browse.js";
import { openTagger } from "./tagger.js";

const LOSSY = ["Opus", "Aac", "Mp3", "Vorbis"];
const TEMPLATES = [
  "",
  "{albumartist}/{year} - {album}/{disc}{track} - {title}",
  "{albumartist}/{album}/{disc}{track} {title}",
  "{albumartist} - {album}/{disc}{track} - {title}",
  "{albumartist}/{album}/{disc}{track} - {title}",
  "{artist} - {title}",
];

/** The settings of new music jobs: the account's own, or the server's. */
export const musicDefaults = () => ({ format: "Flac", flacLevel: 8, kbps: 0, mp3Vbr: 0, vorbisQuality: 6, maxSampleRate: 0, maxBitDepth: 0,
  dsdRate: 88200, sacdArea: "Stereo", channels: 0, cover: "Auto", coverMaxSize: 0, replayGain: "Keep", normalize: "Off", targetLufs: -18, nameTemplate: null, outputFolder: null, verify: true, parallel: 0, overwrite: false, ...(state.settings?.music ?? {}) });

// ---------------------------------------------------------------- destinations (phone, car stereo, archive, streaming)
/** The audio converter's destinations (names translated by the server), then the account's saved presets and the shared ones. */
export const musicDestinations = async () => (await api("GET", "api/quick")).music ?? [];
const KEEP = ["outputFolder", "overwrite", "parallel"], KEEP_BUILT_IN = [...KEEP, "autoTag", "foobar2000Dsp"];
const keeps = d => d.own ? KEEP : KEEP_BUILT_IN;
/** A destination's settings, keeping where the files go and how (as MusicDestination.Apply). */
export const applyDestination = (d, s) => ({ ...d.settings, outputFolder: s.outputFolder ?? null, overwrite: !!s.overwrite, parallel: s.parallel ?? 0,
  ...(d.own ? {} : { autoTag: !!s.autoTag, foobar2000Dsp: s.foobar2000Dsp ?? null }) });
/** The destination or preset the settings are exactly, or null (a saved preset first, as MusicPresets.Match). */
export const matchDestination = (dests, s) => {
  const same = d => Object.keys(d.settings).every(k => keeps(d).includes(k) || (d.settings[k] ?? null) === (s[k] ?? null));
  return dests.find(d => d.own && same(d)) ?? dests.find(same) ?? null;
};

let dests = [];
/** The saved preset last chosen: its name is proposed when saving, also after a field changed. */
let preset = null;
function fillDestination(s) {
  const m = matchDestination(dests, s);
  if (m) preset = m.own ? m : null;
  $("#mu-preset-save").textContent = t("Save as preset") + "…";
  $("#mu-preset-delete").hidden = !preset || preset.shared;
  fillSelect($("#mu-dest"), [{ value: "", label: t("My own settings (below)") }, ...dests.map(d => ({ value: d.id, label: d.name }))], m?.id ?? "");
  $("#mu-dest-help").textContent = m?.description ?? "";
}

const selectedMusic = () => [...state.selected].map(id => state.jobs.get(id)).filter(j => j?.music);
let targets = [];

function fill(s) {
  fillSelect($("#mu-format"), state.options.musicFormats.map(f => ({ value: f.value, label: f.label })), s.format);
  fillSelect($("#mu-mp3"), [
    ...[0, 1, 2, 3, 4, 5].map(v => ({ value: "v" + v, label: v === 0 ? t("VBR V0 (best)") : "VBR V" + v })),
    { value: "cbr", label: t("Constant bitrate (CBR)") },
  ], s.mp3Vbr == null ? "cbr" : "v" + s.mp3Vbr);
  fillSelect($("#mu-rate"), [
    { value: "0", label: t("As the source") }, { value: "192000", label: "192 kHz" }, { value: "96000", label: "96 kHz" },
    { value: "48000", label: "48 kHz" }, { value: "44100", label: t("44.1 kHz (CD)") },
  ], String(s.maxSampleRate ?? 0));
  fillSelect($("#mu-bits"), [{ value: "0", label: t("As the source") }, { value: "24", label: "24-bit" }, { value: "16", label: t("16-bit (CD)") }], String(s.maxBitDepth ?? 0));
  fillSelect($("#mu-ch"), [{ value: "0", label: t("As the source") }, { value: "2", label: t("Stereo") }, { value: "1", label: t("Mono") }], String(s.channels ?? 0));
  fillSelect($("#mu-sacd"), [{ value: "Stereo", label: t("Stereo area") }, { value: "Multichannel", label: t("Multichannel area (5.1)") }], s.sacdArea ?? "Stereo");
  fillSelect($("#mu-dsd"), [{ value: "88200", label: t("88.2 kHz (recommended)") }, { value: "176400", label: t("176.4 kHz (the whole band up to 50 kHz)") }],
    String(s.dsdRate || 88200));
  fillSelect($("#mu-cover"), [
    { value: "Auto", label: t("Embedded, or the folder's picture") }, { value: "Embedded", label: t("Only the embedded one") }, { value: "None", label: t("None") },
  ], s.cover ?? "Auto");
  fillSelect($("#mu-coversize"), [{ value: "0", label: t("As it is") }, { value: "1000", label: "1000 px" }, { value: "500", label: t("500 px (car stereos)") }],
    String(s.coverMaxSize ?? 0));
  fillSelect($("#mu-gain"), [
    { value: "Keep", label: t("Keep the source's tags") }, { value: "Compute", label: t("Compute ReplayGain (track and album)") }, { value: "Remove", label: t("Remove them") },
  ], s.replayGain ?? "Keep");
  fillSelect($("#mu-norm"), [
    { value: "Off", label: t("No: the audio stays as it is") }, { value: "Track", label: t("Every track to the same loudness") },
    { value: "Album", label: t("Every album to the same loudness (keeps the differences between its tracks)") },
  ], s.normalize ?? "Off");
  fillSelect($("#mu-lufs"), [
    { value: "-14", label: t("−14 LUFS (Spotify, YouTube)") }, { value: "-16", label: t("−16 LUFS (Apple Music)") },
    { value: "-18", label: t("−18 LUFS (ReplayGain)") }, { value: "-23", label: t("−23 LUFS (EBU R128)") },
  ], String(s.targetLufs ?? -18));
  fillSelect($("#mu-template-pick"), TEMPLATES.map(v => ({ value: v, label: v || t("Keep the source's folders and names") })), TEMPLATES.includes(s.nameTemplate ?? "") ? s.nameTemplate ?? "" : "");
  $("#mu-flac").value = s.flacLevel ?? 8;
  $("#mu-kbps").value = s.kbps || "";
  $("#mu-vorbis").value = s.vorbisQuality ?? 6;
  $("#mu-template").value = s.nameTemplate ?? "";
  $("#mu-out").value = s.outputFolder ?? "";
  $("#mu-verify").checked = s.verify !== false;
  $("#mu-autotag").checked = !!s.autoTag;
  $("#mu-fb2k-dsp").value = s.foobar2000Dsp ?? "";
  loadFoobarDsp(s);
  $("#mu-overwrite").checked = !!s.overwrite;
  fillDestination(s);
  showFields();
}

function showFields() {
  const f = $("#mu-format").value;
  $("#mu-format-help").textContent = state.options.musicFormats.find(x => x.value === f)?.description ?? "";
  $("#mu-q-flac").hidden = f !== "Flac";
  $("#mu-q-mp3").hidden = f !== "Mp3";
  $("#mu-q-vorbis").hidden = f !== "Vorbis";
  const cbr = f === "Mp3" && $("#mu-mp3").value === "cbr";
  $("#mu-q-kbps").hidden = !(f === "Opus" || f === "Aac" || cbr);
  $("#mu-kbps").placeholder = f === "Opus" ? "160" : f === "Aac" ? "256" : "320";
  $("#mu-kbps-help").textContent = t("Empty = KnA's default ({0} kbps); more channels get more.", $("#mu-kbps").placeholder);
  const lossless = !LOSSY.includes(f) && f !== "Copy";
  $("#mu-bits").disabled = !lossless;
  for (const id of ["#mu-rate", "#mu-ch", "#mu-dsd"]) $(id).disabled = f === "Copy";
  $("#mu-verify").closest("label").hidden = !lossless;
  $("#mu-q-lufs").hidden = $("#mu-norm").value === "Off" || f === "Copy";
}

function read() {
  const f = $("#mu-format").value, mp3 = $("#mu-mp3").value;
  return {
    format: f, flacLevel: +$("#mu-flac").value || 0, kbps: +$("#mu-kbps").value || 0,
    mp3Vbr: mp3 === "cbr" ? null : +mp3.slice(1), vorbisQuality: +$("#mu-vorbis").value || 6,
    maxSampleRate: +$("#mu-rate").value, maxBitDepth: +$("#mu-bits").value, channels: +$("#mu-ch").value, cover: $("#mu-cover").value,
    dsdRate: +$("#mu-dsd").value, sacdArea: $("#mu-sacd").value,
    coverMaxSize: +$("#mu-coversize").value,
    replayGain: $("#mu-gain").value, normalize: $("#mu-norm").value, targetLufs: +$("#mu-lufs").value,
    nameTemplate: $("#mu-template").value.trim() || null, outputFolder: $("#mu-out").value.trim() || null,
    verify: $("#mu-verify").checked, parallel: 0, overwrite: $("#mu-overwrite").checked, autoTag: $("#mu-autotag").checked,
    foobar2000Dsp: $("#mu-fb2k-dsp").value.trim() || null,
  };
}

/** Opens the music panel: the settings of the selected music jobs, or those of new ones. */
export async function openMusic(ids = null) {
  try { dests = await musicDestinations(); } catch { dests = []; }
  preset = null;
  const sel = ids ? ids.map(id => state.jobs.get(id)).filter(j => j?.music) : selectedMusic();
  targets = sel.map(j => j.id);
  fill(sel[0]?.music.settings ?? musicDefaults());
  $("#mu-apply").disabled = sel.length === 0;
  $("#mu-apply").textContent = sel.length ? t("Apply to {0} selected", sel.length) : t("Apply to selected");
  $("#mu-target").textContent = sel.length ? t("{0} album(s) selected", sel.length) : t("for new music");
  $("#mu-subsonic").hidden = true;
  $("#dlg-music").showModal();
  // the user's Subsonic libraries: albums and playlists converted with these settings
  $("#mu-subsonic").hidden = !(await subsonicAccounts()).length;
}

$("#mu-dest").onchange = () => {
  const d = dests.find(x => x.id === $("#mu-dest").value);
  if (d) fill(applyDestination(d, read()));
  else $("#mu-dest-help").textContent = "";
};
$("#mu-preset-save").onclick = guard(async () => {
  const name = prompt(t("Preset name"), preset?.title ?? "")?.trim();
  if (!name) return;
  const settings = read();
  const p = await post("api/music/presets", { name, settings });
  dests = await musicDestinations();
  preset = dests.find(d => d.id === p.id) ?? null;
  fillDestination(settings);
  toast(t("Preset \"{0}\" saved", p.name), "ok");
});
$("#mu-preset-delete").onclick = guard(async () => {
  if (!preset || !confirm(t("Delete the preset \"{0}\"?", preset.title))) return;
  await api("DELETE", "api/music/presets/" + encodeURIComponent(preset.id));
  preset = null;
  dests = await musicDestinations();
  fillDestination(read());
});
// Any change of a field: the destination shown is the one the settings still are (or "my own settings").
$("#dlg-music").addEventListener("change", e => { if (e.target.id !== "mu-dest" && e.target.id !== "mu-template-pick") fillDestination(read()); });
$("#mu-template").addEventListener("input", () => fillDestination(read()));
$("#mu-format").onchange = showFields;
$("#mu-mp3").onchange = showFields;
$("#mu-norm").onchange = showFields;
$("#mu-template-pick").onchange = () => { $("#mu-template").value = $("#mu-template-pick").value; };
$("#mu-out-pick").onclick = guard(async () => {
  const picked = await openExplorer({ mode: "pick", pick: "folder", title: t("Output folder"), label: t("Choose this folder"), needWritable: true });
  if (picked?.[0]) $("#mu-out").value = picked[0];
});
$("#mu-save").onclick = guard(async () => {
  const music = read();
  const r = await api("PUT", "api/settings", { music });
  state.settings = r?.settings ?? { ...state.settings, music };
  toast(t("Saved"), "ok");
});
$("#mu-apply").onclick = guard(async () => {
  const ids = targets;
  await post("api/music/settings", { ids, settings: read() });
  toast(t("Applied to {0} album(s)", ids.length), "ok");
  $("#dlg-music").close();
});
$("#mu-add").onclick = guard(async () => {
  const settings = read();
  const paths = await openExplorer({ mode: "pick", pick: "both", filter: "all", title: t("Add music from server"), label: t("Add selected"), folderLabel: t("Add this folder") });
  if (!paths?.length) return;
  const r = await post("api/music", { paths, settings });
  toast(r.added ? t("{0} album(s) queued, {1} tracks", r.added, r.tracks) : t("No music files found"), r.added ? "ok" : "err");
  if (r.added) { $("#dlg-music").close(); document.dispatchEvent(new Event("kna:queued")); }
});

$("#mu-tagger").onclick = guard(() => openTagger());
$("#mu-subsonic").onclick = guard(async () => {
  const s = read();
  await openSubsonicBrowser(s, () => $("#dlg-music").close());
});

// ---------------------------------------------------------------- the queue's music jobs
const trackStatus = s => ({ Waiting: "", Running: "▶", Done: "✓", Warning: "⚠", Skipped: "↷", Error: "✕" }[s] ?? "");

/** The card of a music job (an album): its format, how many tracks are done, each track's bar. */
export function musicJobHtml(j, statusText, statusClass) {
  const m = j.music, running = j.status === "Running" || j.status === "Paused";
  const chips = [`<span class="chip hw">♪ ${esc(m.label)}</span>`, `<span class="chip">${esc(t("{0} tracks", m.tracks.length))}</span>`];
  if (state.user?.isAdmin && !state.user.authDisabled && j.owner !== state.user.id)
    chips.unshift(`<span class="chip owner" title="${esc(t("Queued by"))}">👤 ${esc(j.ownerName ?? (j.owner ? t("deleted account") : t("server")))}</span>`);
  if (m.settings.nameTemplate) chips.push(`<span class="chip">${esc(m.settings.nameTemplate)}</span>`);
  for (const c of m.cues ?? []) chips.push(`<span class="chip">CUE: ${esc(c)}</span>`);
  const total = m.tracks.reduce((a, x) => a + (x.duration || 0), 0);
  const first = m.tracks.find(x => x.summary)?.summary;
  const done = (j.status === "Done" || j.status === "Warning") && j.outputPath;
  const rows = m.tracks.map(x => `
      <li class="${statusClass(x.status)}"><span class="name ellipsis" title="${esc(x.output ?? x.name)}">${esc(trackStatus(x.status))} ${esc(x.name)}</span>
        <div class="bar"><i style="width:${x.status === "Done" || x.status === "Warning" || x.status === "Skipped" ? 100 : x.percent}%"></i></div>
        <span class="muted">${x.duration ? fmtTime(x.duration) : ""}</span>
        ${x.message ? `<span class="note ${x.status === "Error" ? "err" : ""}">${esc(x.message)}</span>` : ""}</li>`).join("");
  return `
    <input type="checkbox" class="sel" ${state.selected.has(j.id) ? "checked" : ""} aria-label="${esc(t("Select"))}">
    <div>
      <div class="title" title="${esc(j.sourcePath)}">♪ ${esc(j.fileName)}</div>
      <div class="folder" title="${esc(j.folder)}">&lrm;${esc(j.folder)}</div>
    </div>
    <div class="right">
      <span class="badge ${statusClass(j.status)}">${esc(statusText(j.status))}</span>
      <div class="actions">
        <button class="btn ghost icon sm" data-a="music" title="${esc(t("Music settings of this album"))}" ${running ? "disabled" : ""}><svg><use href="#i-music"/></svg></button>
        <button class="btn ghost icon sm" data-a="up" title="${esc(t("Move up"))}" ${running ? "disabled" : ""}><svg><use href="#i-up"/></svg></button>
        <button class="btn ghost icon sm" data-a="down" title="${esc(t("Move down"))}" ${running ? "disabled" : ""}><svg><use href="#i-down"/></svg></button>
        ${done ? `<a class="btn ghost icon sm" href="api/jobs/${j.id}/download" download title="${esc(t("Download the result"))}"><svg><use href="#i-download"/></svg></a>` : ""}
        <button class="btn ghost icon sm" data-a="log" title="${esc(t("Log"))}"><svg><use href="#i-log"/></svg></button>
        <button class="btn ghost icon sm" data-a="reset" title="${esc(t("Process again"))}" ${running || j.status === "Ready" ? "disabled" : ""}><svg><use href="#i-redo"/></svg></button>
        <button class="btn ghost icon sm" data-a="remove" title="${esc(t("Remove"))}" ${running ? "disabled" : ""}><svg><use href="#i-trash"/></svg></button>
      </div>
    </div>
    <div class="meta">${chips.join("")}</div>
    <div class="media">${esc([first, total ? fmtTime(total) : null].filter(Boolean).join(" · ") || t("Analysing…"))}</div>
    ${running || j.percent > 0 ? `<div class="progress"><div class="bar"><i style="width:${j.percent}%"></i></div>
      <div class="stats"><span>${esc(j.stage ?? t("{0} of {1} tracks", m.finished, m.tracks.length))}</span><span><b>${Math.round(j.percent)}%</b></span>
      ${j.elapsedSeconds ? `<span>${esc(t("elapsed"))} <b>${fmtTime(j.elapsedSeconds)}</b></span>` : ""}
      ${done ? `<span title="${esc(j.outputPath)}">→ ${esc(j.outputPath.split(/[\\/]/).pop())}</span>` : ""}</div></div>` : ""}
    ${j.message ? `<div class="msg ${j.status === "Error" || j.status === "Stopped" ? "err" : j.status === "Warning" ? "warn" : ""}">${esc(j.message)}</div>` : ""}
    ${j.issues?.length ? `<div class="msg warn">${j.issues.map(i => esc(i.message)).join("<br>")}</div>` : ""}
    <details class="tracks" ${state.openTracks?.has(j.id) ? "open" : ""}><summary>${esc(t("Tracks"))} (${m.finished}/${m.tracks.length})</summary><ol>${rows}</ol></details>`;
}

// foobar2000's DSP (slice 7.F3b): shown when foo_kna answers on the server's machine, or when a job already asks for it
async function loadFoobarDsp(s) {
  let d = null;
  try { d = await api("GET", "api/foobar2000/dsp"); } catch { /* older server or no foobar2000 */ }
  $("#mu-fb2k-field").hidden = !(d?.available || s.foobar2000Dsp);
  $("#mu-fb2k-presets").innerHTML = ["playback", ...(d?.presets ?? [])].map(p => `<option value="${esc(p)}">`).join("");
}
