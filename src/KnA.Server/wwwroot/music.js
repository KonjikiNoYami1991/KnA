// The audio converter (point 7 of docs/TODO.md): its settings dialog and the music jobs in the queue.
import { $, esc, state, t, api, post, toast, guard, fmtTime, messageHtml } from "./core.js";
import { choices } from "./form.js";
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
export async function loadMusicDestinations() { try { dests = await musicDestinations(); } catch { dests = []; } return dests; }

// ---------------------------------------------------------------- the form (side column in Pro, and the dialog)
const LUFS = [[-14, "−14 LUFS (Spotify, YouTube)"], [-16, "−16 LUFS (Apple Music)"], [-18, "−18 LUFS (ReplayGain)"], [-23, "−23 LUFS (EBU R128)"]];
const MP3_RATES = [320, 256, 224, 192, 160, 128];
export const MUSIC_TABS = [["m-preset", "Preset"], ["m-format", "Format"], ["m-sound", "Sound"], ["m-tags", "Tags"], ["m-folders", "Folders"]];
/** Fields whose choice changes which others are shown. */
const REDRAWS = ["format", "mp3Vbr", "normalize", "cover"];

/**
 * The music settings in `root` (the desktop's MusicForm): only the fields the format uses. `s` is changed in place.
 * opts.tab: one tab of the side column (short lists as buttons); without it everything, for the dialog.
 * opts.preset: the saved preset last chosen; opts.onChange(): a field changed; opts.onPick(d, settings): a destination
 * or preset was chosen; opts.onAdded(): music was queued.
 */
export function renderMusicForm(root, s, opts = {}) {
  const on = x => !opts.tab || opts.tab === "m-" + x, column = !!opts.tab;
  const copy = s.format === "Copy", lossless = !LOSSY.includes(s.format) && !copy, info = state.options.musicFormats.find(f => f.value === s.format);
  const option = (i, v) => `<option value="${esc(i[0])}" ${String(i[0]) === String(v ?? "") ? "selected" : ""}>${esc(i[1])}</option>`;
  const hint = text => text ? `<small class="muted">${esc(text)}</small>` : "";
  const list = (k, name, items, v, help) => `<label class="field"><span>${esc(t(name))}</span><select data-k="${k}">${items.map(i => option(i, v)).join("")}</select>${hint(help)}</label>`;
  const pick = (k, name, items, v, help) => column ? choices(k, name, items.map(([value, label]) => ({ value, label })), v) + hint(help) + "</div>" : list(k, name, items, v, help);
  const num = (k, name, v, attrs, help) => `<label class="field"><span>${esc(t(name))}</span><input data-k="${k}" type="number" ${attrs} value="${esc(v)}">${hint(help)}</label>`;
  const check = (k, name, v) => `<label class="toggle"><input type="checkbox" data-k="${k}" ${v ? "checked" : ""}><span class="switch"></span><span>${esc(t(name))}</span></label>`;
  const row = (...x) => column ? x.join("") : `<div class="grid2">${x.join("")}</div>`;
  const src = [0, t("As the source")];
  let html = "";
  if (on("preset")) {
    const m = matchDestination(dests, s);
    if (m) opts.preset = m.own ? m : null;
    html += `<label class="field"><span>${esc(t("Where is it going?"))}</span><select data-dest>${[["", t(column ? "My own settings" : "My own settings (below)")], ...dests.map(d => [d.id, d.name])].map(i => option(i, m?.id)).join("")}</select>
        <small class="muted" data-dest-help>${esc(m?.description ?? "")}</small></label>
      <div class="preset-tools music-tools"><button class="btn sm" type="button" data-do="save">${esc(t("Save as preset"))}…</button>
        <button class="btn sm" type="button" data-do="delete" ${!opts.preset || opts.preset.shared ? "hidden" : ""}>${esc(t("Delete preset"))}</button></div>`;
    if (column) html += `<div class="field"><span>${esc(t("Add music"))}</span><div class="preset-tools">
        <button class="btn sm primary" type="button" data-do="add">${esc(t("Add music from server"))}</button><button class="btn sm" type="button" data-do="upload">${esc(t("Upload"))}</button>
        <button class="btn sm" type="button" data-do="subsonic" hidden>${esc(t("From a Subsonic library…"))}</button><button class="btn sm" type="button" data-do="tagger">${esc(t("Fix the tags…"))}</button></div>
        ${hint(t("Or upload albums from this device: each album becomes one job."))}</div>`;
  }
  if (on("format")) {
    const rates = state.options.musicRates[s.format] ?? [], usual = { Opus: 160, Aac: 256 }[s.format];
    let quality = "";
    if (s.format === "Flac") quality = num("flacLevel", "FLAC compression level", s.flacLevel ?? 8, 'min="0" max="12"', t("Higher = smaller files, slower; the sound is the same at every level."));
    else if (s.format === "Vorbis") quality = num("vorbisQuality", "Vorbis quality (0–10)", s.vorbisQuality ?? 6, 'min="0" max="10" step="0.5"');
    else if (usual) quality = num("kbps", "Bitrate (kbps, stereo)", s.kbps || "", `min="32" max="512" step="8" placeholder="${usual}"`, t("Empty = KnA's default ({0} kbps); more channels get more.", usual));
    else if (s.format === "Mp3") {
      quality = list("mp3Vbr", "MP3 quality", [...Array.from({ length: 10 }, (_, v) => [v, v ? "VBR V" + v : t("VBR V0 (best)")]), ["cbr", t("Constant bitrate (CBR)")]], s.mp3Vbr ?? "cbr",
        s.mp3Vbr == null ? "" : t("V0 is the best and the largest, V9 the smallest."));
      const k = Math.min(320, s.kbps || 320);
      if (s.mp3Vbr == null) quality += pick("kbps", "Bitrate (kbps, stereo)", (MP3_RATES.includes(k) ? MP3_RATES : [k, ...MP3_RATES]).map(v => [v, v]), k);
    }
    const rate = rates.length ? list("maxSampleRate", column ? "Sample rate up to" : "Highest sample rate", [src, ...rates.map(r => [r, r === 44100 ? t("44.1 kHz (CD)") : r / 1000 + " kHz"])], rates.includes(s.maxSampleRate) ? s.maxSampleRate : 0) : "";
    const bits = lossless ? list("maxBitDepth", column ? "Bit depth up to" : "Highest bit depth", [src, [24, "24-bit"], [16, t("16-bit (CD)")]], s.maxBitDepth ?? 0) : "";
    html += row(pick("format", "Format", state.options.musicFormats.map(f => [f.value, f.label]), s.format, info?.description), quality)
      + `<div class="grid2 ${rate && bits ? "pair" : ""}">${rate}${bits}</div>`
      + (copy ? "" : row(pick("channels", "Channels", [src, [2, t("Stereo")], [1, t("Mono")]], s.channels ?? 0)))
      + (lossless ? check("verify", "Check lossless outputs sample by sample", s.verify !== false) : "");
  }
  if (on("sound")) {
    html += copy ? "" : row(list("normalize", "Normalise the volume", [["Off", t("No: the audio stays as it is")], ["Track", t("Every track to the same loudness")],
      ["Album", t("Every album to the same loudness (keeps the differences between its tracks)")]], s.normalize ?? "Off"),
      (s.normalize ?? "Off") === "Off" ? "" : list("targetLufs", "Target loudness", LUFS.map(([v, l]) => [v, t(l)]), s.targetLufs ?? -18));
    html += row(list("replayGain", "Volume tags (ReplayGain)", [["Keep", t("Keep the source's tags")], ["Compute", t("Compute ReplayGain (track and album)")], ["Remove", t("Remove them")]], s.replayGain ?? "Keep"));
    html += row(pick("sacdArea", "SACD discs", [["Stereo", t("Stereo area")], ["Multichannel", t("Multichannel area (5.1)")]], s.sacdArea ?? "Stereo", t("Which area is converted; a disc without it gives the other one.")),
      copy ? "" : list("dsdRate", "DSD (SACD, DSF, DFF) as PCM", [[88200, t("88.2 kHz (recommended)")], [176400, t("176.4 kHz (the whole band up to 50 kHz)")]], s.dsdRate || 88200,
        t("24-bit, its level unchanged. With Copy DSD stays DSD (.dsf).")));
    html += `<label class="field" data-dsp ${s.foobar2000Dsp ? "" : "hidden"}><span>${esc(t("foobar2000 DSP on the way"))}</span>
      <input data-k="foobar2000Dsp" list="${root.id}-dsp" value="${esc(s.foobar2000Dsp ?? "")}" placeholder="${esc(t("None"))}"><datalist id="${root.id}-dsp"></datalist>
      ${hint(t("“playback” = the chain foobar2000 plays with; or the name of one of your DSP presets. Every track is then decoded by foobar2000."))}</label>`;
  }
  if (on("tags")) html += row(list("cover", "Cover art", [["Auto", t("Embedded, or the folder's picture")], ["Embedded", t("Only the embedded one")], ["None", t("None")]], s.cover ?? "Auto"),
      s.cover === "None" ? "" : pick("coverMaxSize", "Largest cover size", [[0, t("As it is")], [1000, "1000 px"], [500, t("500 px (car stereos)")]], s.coverMaxSize ?? 0))
    + (column ? `<p class="muted small">${esc(t("The source's tags are always carried over."))}</p>` : "") + check("autoTag", "Fix the tags from MusicBrainz when the match is sure", s.autoTag);
  if (on("folders")) {
    const template = `<input data-k="nameTemplate" class="mono" value="${esc(s.nameTemplate ?? "")}" placeholder="${esc(t("Keep the source's folders and names"))}">`;
    const models = `<select data-template class="${column ? "" : "sm"}">${TEMPLATES.map(v => option([v, v || t("Keep the source's folders and names")], s.nameTemplate)).join("")}</select>`;
    html += `<div class="field"><span>${esc(t("Names and folders"))}</span>${column ? models + template : `<div class="row">${template}${models}</div>`}
        ${hint(t("Placeholders: {albumartist} · {artist} · {album} · {year} · {disc} (e.g. “2-”, only for albums with several discs) · {track} · {title} · {genre}. Names are made safe for FAT32 / exFAT sticks."))}</div>
      <div class="field"><span>${esc(t("Output folder"))}</span><div class="row"><input data-k="outputFolder" class="mono" value="${esc(s.outputFolder ?? "")}" placeholder="${esc(t("Next to the album, as “Album [FLAC]”"))}">
        <button class="btn sm" type="button" data-do="folder">${esc(t("Change…"))}</button></div></div>` + check("overwrite", "Replace files that are already there", s.overwrite);
  }
  root.innerHTML = html;
  bindMusicForm(root, s, opts);
}

/** What a field holds, as the settings keep it. */
function fieldValue(k, el) {
  if (el.type === "checkbox") return el.checked;
  const v = el.dataset.v ?? el.value;
  if (k === "mp3Vbr") return v === "cbr" ? null : +v;
  if (k === "flacLevel" || k === "vorbisQuality") return Math.min(k === "flacLevel" ? 12 : 10, Math.max(0, v === "" ? musicDefaults()[k] : +v));
  if (k === "kbps") return +v > 0 ? Math.min(512, Math.max(32, Math.round(+v))) : 0;
  if (["maxSampleRate", "maxBitDepth", "channels", "targetLufs", "dsdRate", "coverMaxSize"].includes(k)) return +v;
  return ["nameTemplate", "outputFolder", "foobar2000Dsp"].includes(k) ? v.trim() || null : v;
}

function bindMusicForm(root, s, opts) {
  const again = () => renderMusicForm(root, s, opts);
  const set = (k, v, redraw) => {
    if (s[k] === v) return;
    s[k] = v;
    // A new format starts from its own usual bitrate: 192 kbps are not the same thing for MP3 and Opus.
    if (k === "format") s.kbps = 0;
    if (redraw) {
      const at = document.activeElement?.closest?.("[data-k]")?.dataset.k;
      again();
      if (at) (root.querySelector(`[data-k="${at}"] [aria-pressed=true]`) ?? root.querySelector(`[data-k="${at}"]`))?.focus();
    } else showDestination();
    opts.onChange?.();
  };
  // After a change by hand: the destination the settings still are, or "my own settings".
  const showDestination = () => {
    const sel = $("[data-dest]", root); if (!sel) return;
    const m = matchDestination(dests, s);
    sel.value = m?.id ?? "";
    $("[data-dest-help]", root).textContent = m?.description ?? "";
  };
  root.onclick = guard(async e => {
    const b = e.target.closest("button"); if (!b) return;
    if (b.dataset.v != null) return set(b.parentElement.dataset.k, fieldValue(b.parentElement.dataset.k, b), true);
    const act = b.dataset.do;
    if (act === "save") {
      const name = prompt(t("Preset name"), opts.preset?.title ?? "")?.trim(); if (!name) return;
      const p = await post("api/music/presets", { name, settings: s });
      await loadMusicDestinations();
      const d = dests.find(x => x.id === p.id);
      if (d) choose(d); else again();
      toast(t("Preset \"{0}\" saved", p.name), "ok");
    } else if (act === "delete") {
      if (!opts.preset || !confirm(t("Delete the preset \"{0}\"?", opts.preset.title))) return;
      const gone = opts.preset;
      await api("DELETE", "api/music/presets/" + encodeURIComponent(gone.id));
      opts.preset = null;
      await loadMusicDestinations();
      again();
      opts.onDeleted?.(gone);
    } else if (act === "folder") {
      const picked = await openExplorer({ mode: "pick", pick: "folder", title: t("Output folder"), label: t("Choose this folder"), needWritable: true });
      if (picked?.[0]) { $("[data-k=outputFolder]", root).value = picked[0]; set("outputFolder", picked[0]); }
    } else if (act === "add") await addFromServer(s, opts.onAdded);
    else if (act === "upload") $("#btn-upload").click();
    else if (act === "subsonic") await openSubsonicBrowser({ ...s }, () => opts.onAdded?.());
    else if (act === "tagger") openTagger();
  });
  const choose = d => {
    Object.assign(s, applyDestination(d, s));
    opts.preset = d.own ? d : null;
    again();
    opts.onPick?.(d);
  };
  root.onchange = e => {
    if (e.target.matches("[data-dest]")) { const d = dests.find(x => x.id === e.target.value); if (d) choose(d); else showDestination(); return; }
    if (e.target.matches("[data-template]")) { $("[data-k=nameTemplate]", root).value = e.target.value; set("nameTemplate", e.target.value || null); return; }
    const k = e.target.dataset.k;
    if (k) set(k, fieldValue(k, e.target), REDRAWS.includes(k));
  };
  root.oninput = e => { const k = e.target.dataset.k; if (["nameTemplate", "outputFolder", "foobar2000Dsp"].includes(k)) set(k, fieldValue(k, e.target)); };
  const subsonic = $("[data-do=subsonic]", root);
  if (subsonic) subsonicAccounts().then(a => { subsonic.hidden = !a.length; }).catch(() => {});
  if ($("[data-dsp]", root)) loadFoobarDsp(root, s);
}

async function addFromServer(settings, added) {
  const paths = await openExplorer({ mode: "pick", pick: "both", filter: "all", title: t("Add music from server"), label: t("Add selected"), folderLabel: t("Add this folder") });
  if (!paths?.length) return;
  const r = await post("api/music", { paths, settings });
  toast(r.added ? t("{0} album(s) queued, {1} tracks", r.added, r.tracks) : t("No music files found"), r.added ? "ok" : "err");
  if (r.added) { added?.(); document.dispatchEvent(new Event("kna:queued")); }
}

// ---------------------------------------------------------------- the dialog: albums of the queue, and new music in quick mode
const selectedMusic = () => [...state.selected].map(id => state.jobs.get(id)).filter(j => j?.music);
let targets = [], edited = {};

/** Opens the music dialog: the settings of these (or the selected) music jobs, or those of new ones. */
export async function openMusic(ids = null) {
  await loadMusicDestinations();
  const sel = ids ? ids.map(id => state.jobs.get(id)).filter(j => j?.music) : selectedMusic();
  targets = sel.map(j => j.id);
  edited = { ...(sel[0]?.music.settings ?? currentMusic()) };
  renderMusicForm($("#mu-form"), edited);
  $("#mu-apply").disabled = sel.length === 0;
  $("#mu-apply").textContent = sel.length ? t("Apply to {0} selected", sel.length) : t("Apply to selected");
  $("#mu-target").textContent = sel.length ? t("{0} album(s) selected", sel.length) : t("for new music");
  $("#mu-subsonic").hidden = true;
  $("#dlg-music").showModal();
  // the user's Subsonic libraries: albums and playlists converted with these settings
  $("#mu-subsonic").hidden = !(await subsonicAccounts()).length;
}

/** The settings of music added now: the side column's in Pro, the saved ones in quick mode. */
export const currentMusic = () => state.settings?.pro !== false && state.musicForm ? { ...state.musicForm } : musicDefaults();
export async function saveMusicDefaults(music) {
  const r = await api("PUT", "api/settings", { music });
  state.settings = r?.settings ?? { ...state.settings, music };
  toast(t("Saved as default"), "ok");
}

$("#mu-save").onclick = guard(async () => {
  await saveMusicDefaults({ ...edited });
  document.dispatchEvent(new Event("kna:music-defaults"));
});
$("#mu-apply").onclick = guard(async () => {
  const ids = targets;
  await post("api/music/settings", { ids, settings: edited });
  toast(t("Applied to {0} album(s)", ids.length), "ok");
  $("#dlg-music").close();
});
$("#mu-add").onclick = guard(() => addFromServer(edited, () => $("#dlg-music").close()));

$("#mu-tagger").onclick = guard(() => openTagger());
$("#mu-subsonic").onclick = guard(async () => {
  await openSubsonicBrowser({ ...edited }, () => $("#dlg-music").close());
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
    ${messageHtml(j, j.status === "Error" || j.status === "Stopped" ? "err" : j.status === "Warning" ? "warn" : "")}
    ${j.issues?.length ? `<div class="msg warn">${j.issues.map(i => "⚠ " + esc(i.message)).join("<br>")}${j.status === "Ready" && m.copyIsBetter
      ? `<br><button class="btn sm" data-a="copyaudio" title="${esc(t("The files keep their format and the quality they have; volume, sample rate and channels stay as they are too."))}">${esc(t("Copy without encoding again"))}</button>` : ""}</div>` : ""}
    <details class="tracks" ${state.openTracks?.has(j.id) ? "open" : ""}><summary>${esc(t("Tracks"))} (${m.finished}/${m.tracks.length})</summary><ol>${rows}</ol></details>`;
}

// foobar2000's DSP (slice 7.F3b): shown when foo_kna answers on the server's machine, or when a job already asks for it
async function loadFoobarDsp(root, s) {
  let d = null;
  try { d = await api("GET", "api/foobar2000/dsp"); } catch { /* older server or no foobar2000 */ }
  const field = $("[data-dsp]", root);
  if (!field) return;   // another tab was opened meanwhile
  field.hidden = !(d?.available || s.foobar2000Dsp);
  $("datalist", field).innerHTML = ["playback", ...(d?.presets ?? [])].map(p => `<option value="${esc(p)}">`).join("");
}
