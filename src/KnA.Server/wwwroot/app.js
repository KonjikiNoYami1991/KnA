// KnA web UI — no framework, no build step, no external requests.
import { $, $$, esc, state, t, api, post, toast, guard, fmtTime, fmtSize, label, profileOf, fillSelect, showText, capability, loadI18n, translatePage, lang, messageHtml } from "./core.js";
import { renderSettingsForm, cloneSettings, fitSettings, hasTab, choices } from "./form.js";
import { openEditor, editorJobChanged } from "./editor.js";
import { openFiles, pickFiles } from "./files.js";
import { openExplorer, setUploadDir } from "./explorer.js";
import { openAssistant, openAiSetup } from "./ai.js";
import { signIn, initUserUi, loadAccounts } from "./accounts.js";
import { renderOutbox } from "./outbox.js";
import { openCheck, renderCheck } from "./check.js";
import { loadSubsonic } from "./subsonic.js";
import { loadFoobar2000 } from "./foobar2000.js";
import { homeChanged, initHome, selfChanged, setView } from "./home.js";
import { loadArr } from "./arr.js";
import { openMusic, musicJobHtml, musicDefaults, currentMusic, applyDestination, matchDestination, loadMusicDestinations, renderMusicForm, saveMusicDefaults, MUSIC_TABS } from "./music.js";

// ---------------------------------------------------------------- theme
function applyTheme(theme) {
  const root = document.documentElement;
  if (theme === "Light") root.dataset.theme = "light";
  else if (theme === "Dark") root.dataset.theme = "dark";
  else if (theme === "GoldenDarkness") root.dataset.theme = "golden";
  else delete root.dataset.theme;
  const dark = theme === "Dark" || theme === "GoldenDarkness" || (theme !== "Light" && matchMedia("(prefers-color-scheme: dark)").matches);
  document.querySelector('meta[name="theme-color"]')?.setAttribute("content", theme === "GoldenDarkness" ? "#070509" : "#120b1c");
  $("#btn-theme use").setAttribute("href", dark ? "#i-sun" : "#i-moon");
  try { localStorage.setItem("kna-theme", theme); } catch { /* private mode */ }
}
$("#btn-theme").onclick = () => {
  const cur = document.documentElement.dataset.theme;
  const dark = cur === "dark" || cur === "golden" || (!cur && matchMedia("(prefers-color-scheme: dark)").matches);
  const next = dark ? "Light" : "Dark";
  applyTheme(next);
  state.settings.theme = next;
  api("PUT", "api/settings", { theme: next }).catch(() => {});
};

// ---------------------------------------------------------------- side panel: presets + quick form
function renderPresets() {
  const sel = $("#f-preset");
  const cur = state.form.presetName ?? "";
  // The profiles made for this server are cards; the other presets, as many as one likes, are a list (the desktop has the same).
  const cards = state.presets.filter(p => p.card), others = state.presets.filter(p => !p.card), box = $("#preset-cards");
  const focused = box.contains(document.activeElement) ? document.activeElement.dataset.name : null;
  box.innerHTML = cards.map(p => `<button type="button" class="preset-card" data-name="${esc(p.name)}" aria-pressed="${p.name === cur}" title="${esc(p.description ?? "")}">
    <span><b>${esc(p.card.title)}</b><small class="muted">${esc(p.card.time)}</small></span><small class="muted">${esc(p.card.line)}</small></button>`).join("");
  if (focused) $$("button", box).find(b => b.dataset.name === focused)?.focus();
  $("#preset-cards-box").hidden = !cards.length;
  $("#preset-note").textContent = cards.find(p => p.name === cur)?.card.note ?? "";
  $("#btn-measure").hidden = !state.user?.isAdmin || cards.every(p => p.card.timed);
  $("#preset-label").textContent = t(cards.length ? "Other presets" : "Preset");
  // Users: the built-in presets, the shared ones (the administrators') and their own. Administrators' own presets are
  // the shared ones.
  const ownData = state.user && !state.user.isAdmin;
  const group = (label, list) => list.length
    ? `<optgroup label="${esc(label)}">${list.map(p => `<option value="${esc(p.name)}">${esc(p.name)}</option>`).join("")}</optgroup>` : "";
  sel.innerHTML = `<option value="">${esc(t(cards.some(p => p.name === cur) ? "— choose —" : "— custom —"))}</option>` +
    group(t("Built-in"), others.filter(p => p.builtIn)) +
    group(ownData ? t("Shared presets") : t("My presets"), state.presets.filter(p => !p.builtIn && p.scope !== "own")) +
    group(t("My presets"), state.presets.filter(p => !p.builtIn && p.scope === "own"));
  sel.value = others.some(p => p.name === cur) ? cur : "";
  const preset = state.presets.find(p => p.name === cur);
  const deletable = preset && !preset.builtIn && (!ownData || preset.scope === "own");
  $("#btn-delete-preset").hidden = !preset || preset.builtIn;
  $("#btn-delete-preset").disabled = !deletable;
  $("#btn-delete-preset").title = preset && !preset.builtIn && !deletable ? t("A shared preset: only an administrator can delete it.") : "";
  $("#preset-desc").textContent = preset?.card ? "" : preset?.description ?? "";
}
function pickPreset(name) {
  const p = state.presets.find(x => x.name === name);
  if (p) { state.form = { ...cloneSettings(p.settings), presetName: p.name }; startFrom(p.settings, p.name); }
  else state.form.presetName = null;
  renderForm();
}
$("#f-preset").onchange = e => pickPreset(e.target.value);
$("#preset-cards").onclick = e => { const b = e.target.closest("[data-name]"); if (b) pickPreset(b.dataset.name); };
$("#btn-measure").onclick = () => openCheck();
$("#btn-save-preset").onclick = guard(async () => {
  const cur = state.presets.find(p => p.name === state.form.presetName);
  // A user saving over a shared preset makes their own copy (it takes the shared one's place for them).
  const name = prompt(cur?.scope === "shared" && state.user && !state.user.isAdmin ? t("Preset name (your own copy of the shared preset)") : t("Preset name"),
    state.form.presetName && !cur?.builtIn ? state.form.presetName : "");
  if (!name) return;
  const p = await post("api/presets", { name, description: null, settings: state.form });
  state.form.presetName = p.name;
  startFrom(p.settings, p.name);
  renderOverview();
  toast(t("Preset \"{0}\" saved", p.name), "ok");
});
$("#btn-delete-preset").onclick = guard(async () => {
  const name = state.form.presetName;
  if (!name || !confirm(t("Delete the preset \"{0}\"?", name))) return;
  await api("DELETE", "api/presets/" + encodeURIComponent(name));
  state.form.presetName = null;
  if (formStart?.preset === name) startFrom(state.settings.defaults);
  renderOverview();
});

$("#btn-files").onclick = () => openFiles();
$("#btn-upload").onclick = () => pickFiles();
$("#btn-ai").onclick = () => openAssistant(s => { state.form = { ...s, presetName: null }; renderForm(); });

// The side column shows one group of settings at a time: presets and the form's parts (Pro), or the destinations (quick mode).
const sideTab = { pro: "preset", quick: "dest", music: "m-preset" };
const sideMode = () => !isPro() ? "quick" : musicColumn ? "music" : "pro";
const quickForm = { tab: "video", onChange: () => { state.form.presetName = null; renderPresets(); renderSideTabs(); renderOverview(); } };
// What the form is compared with (the gold dots): the preset picked last, or the person's defaults when none was picked since.
let formStart = null;
const startFrom = (settings, preset = null) => { formStart = { settings: cloneSettings(settings), preset }; };
// Pro: the column holds the video's settings or the music's (the same switch as the desktop's).
let musicColumn = false, musicStart = null;
const musicForm = {
  tab: null, preset: null,
  onChange: () => renderOverview(),
  onPick: d => { musicStart = { settings: applyDestination(d, musicDefaults()), preset: d.name }; renderOverview(); },
  onDeleted: d => { if (musicStart.preset === d.name) musicStart = { settings: musicDefaults(), preset: null }; renderOverview(); },
};
function startMusic() { state.musicForm = musicDefaults(); musicStart = { settings: musicDefaults(), preset: null }; musicForm.tab = null; }
async function setMusicColumn(on) {
  musicColumn = on;
  if (!state.musicForm) startMusic();
  if (on) await loadMusicDestinations();
  musicForm.tab = null;
  renderSideTabs();
  renderControls();
  renderOverview();
}
$("#side-kind").onclick = guard(async e => { const b = e.target.closest("[data-kind]"); if (b) await setMusicColumn(b.dataset.kind === "music"); });
document.addEventListener("kna:music-defaults", () => { startMusic(); renderSideTabs(); renderOverview(); });
/** Only albums selected, or only videos: the column shows the settings that are for them. */
function followSelection() {
  const picked = [...state.selected].map(id => state.jobs.get(id)).filter(Boolean);
  if (isPro() && picked.length && picked.every(j => !!j.music !== musicColumn)) setMusicColumn(!musicColumn).catch(e => toast(e.message, "err"));
}
/** The selected jobs the column's settings are for: in Pro, only the videos or only the albums. */
const settingsTargets = () => [...state.selected].filter(id => state.jobs.has(id) && (!isPro() || !!state.jobs.get(id).music === musicColumn));
let sideChanged = {}, overviewTimer = 0, overviewTurn = 0;
/** Under every tab: what KnA will do, and what was changed; the tabs it was changed in get their dot. */
function showSummary(sentence, changed) {
  sideChanged = changed.tabs;
  $("#quick-summary").innerHTML = esc(sentence) + (changed.note ? `<div class="changed-note"><i class="changed-dot"></i><span class="muted">${esc(changed.note)}</span></div>` : "");
  markTabs();
}
function markTabs() {
  $$("#side-tabs [data-tab]").forEach(b => {
    const what = sideChanged[b.dataset.tab];
    $(".changed-dot", b).hidden = !what;
    b.title = what ? t("Changed: {0}", what.join(", ")) : "";
  });
}
let adviceKey = "", adviceTimer = 0;
/** What the albums lose, said before Start: those waiting, or the selected ones with the column's settings (not applied yet). */
function renderAdvice() {
  const albums = [...state.jobs.values()].filter(j => j.music), ids = settingsTargets().filter(id => state.jobs.get(id).music);
  const body = albums.length ? { ids, settings: ids.length ? currentMusic() : null } : null;
  // Asked again only when something it depends on changed: progress events come many times a second.
  const key = body ? JSON.stringify([body, albums.map(j => [j.id, j.status === "Ready", j.status === "Running", j.issues, j.music.label, j.music.tracks.filter(x => x.origin).length])]) : "";
  if (key === adviceKey) return;
  adviceKey = key;
  clearTimeout(adviceTimer);
  adviceTimer = setTimeout(async () => {
    let advice = null;
    if (body) try { advice = (await post("api/music/advice", body)).advice; } catch { if (key === adviceKey) adviceKey = ""; }
    if (body && key !== adviceKey) return;
    for (const box of $$(".music-advice")) {
      box.hidden = !advice;
      box.innerHTML = advice ? `<b>${esc(advice.title)}</b>` + advice.lines.map(l => `<div title="${esc(l.detail)}">⚠ ${esc(l.text)}</div>`).join("") : "";
    }
  }, 80);
}
function renderOverview() {
  renderAdvice();
  if (!isPro() || !formStart) return;
  clearTimeout(overviewTimer);
  overviewTimer = setTimeout(async () => {
    const turn = ++overviewTurn, music = musicColumn, start = cloneSettings(formStart.settings);
    fitSettings(start);
    try {
      const r = music ? await post("api/music/overview", { settings: state.musicForm, start: musicStart.settings, preset: musicStart.preset })
        : await post("api/settings/overview", { settings: state.form, start, preset: formStart.preset });
      if (music) r.changed.tabs = Object.fromEntries(Object.entries(r.changed.tabs).map(([k, v]) => ["m-" + k, v]));
      // An older answer, or another column chosen meanwhile, says nothing about what is shown now.
      if (turn === overviewTurn && isPro() && music === musicColumn) showSummary(r.summary, r.changed);
    } catch { /* the connection's own notice says it */ }
  }, 60);
}
function renderSideTabs() {
  const mode = sideMode();
  $$("#side-kind button").forEach(b => b.setAttribute("aria-pressed", String((b.dataset.kind === "music") === musicColumn)));
  const tabs = mode === "music" ? MUSIC_TABS : mode === "quick" ? [["dest", "Where is it going?"], ["limit", "Limits"], ["music", "Music"]]
    : [["preset", "Preset"], ["video", "Video"], ["quality", "Quality"], ["tracks", "Audio and subs"], ["other", "Other"]].filter(([id]) => hasTab(state.form, id));
  const on = tabs.some(([id]) => id === sideTab[mode]) ? sideTab[mode] : tabs[0][0];
  const nav = $("#side-tabs");
  const focused = nav.contains(document.activeElement);
  nav.innerHTML = tabs.map(([id, text]) => `<button type="button" role="tab" data-tab="${id}" aria-selected="${id === on}" tabindex="${id === on ? 0 : -1}" class="${id === on ? "on" : ""}">${esc(t(text))}<i class="changed-dot" hidden></i></button>`).join("");
  markTabs();
  if (focused) $(".on", nav).focus();
  const pane = mode === "music" ? "music-form" : mode === "quick" || on === "preset" ? on : "form";
  $$("#side-body > [data-side]").forEach(x => { x.hidden = x.dataset.side !== pane; });
  if (mode === "music" && musicForm.tab !== on) { musicForm.tab = on; renderMusicForm($("#music-form"), state.musicForm, musicForm); }
  if (pane === "form" && quickForm.tab !== on) { quickForm.tab = on; renderSettingsForm($("#quick-form"), state.form, quickForm); }
}
function pickSideTab(id) {
  sideTab[sideMode()] = id;
  renderSideTabs();
  $("#side-body").scrollTop = 0;
}
$("#side-tabs").onclick = e => { const b = e.target.closest("[data-tab]"); if (b) pickSideTab(b.dataset.tab); };
$("#side-tabs").onkeydown = e => {
  const step = { ArrowRight: 1, ArrowLeft: -1 }[e.key], all = $$("#side-tabs [data-tab]");
  if (!step) return;
  e.preventDefault();
  pickSideTab(all[(all.findIndex(b => b.classList.contains("on")) + step + all.length) % all.length].dataset.tab);
  $("#side-tabs .on").focus();
};

function renderForm() {
  renderSettingsForm($("#quick-form"), state.form, quickForm);
  renderSideTabs();
  renderPresets();
  renderControls();
  renderOverview();
}
$("#btn-save-defaults").onclick = guard(async () => {
  if (musicColumn) { await saveMusicDefaults(currentMusic()); startMusic(); renderSideTabs(); renderOverview(); return; }
  const r = await api("PUT", "api/settings", { defaults: state.form });
  state.settings = r.settings; toast(t("Saved as default"), "ok");
  startFrom(state.settings.defaults);
  renderOverview();
});
$("#btn-apply-sel").onclick = guard(async () => {
  // In quick mode one choice holds both: each job takes the settings of its own kind.
  const ids = settingsTargets(), albums = ids.filter(id => state.jobs.get(id).music), videos = ids.filter(id => !state.jobs.get(id).music);
  if (videos.length) await post("api/jobs/settings", { ids: videos, settings: state.form });
  if (albums.length) await post("api/music/settings", { ids: albums, settings: currentMusic() });
  toast(videos.length ? t("Updated {0} file(s)", ids.length) : t("Applied to {0} album(s)", albums.length), "ok");
});

// ---------------------------------------------------------------- quick mode / Pro switch
// Quick mode: where the file goes (and optionally a maximum size), Start. The server says what it will do (its GPU,
// a codec the destination plays, the size); the full editor, parameter pages and filters wait behind "Pro".
let quickCatalog = null, quickSaveTimer = 0, quickSizeTimer = 0;
const isPro = () => state.settings?.pro !== false;
function applyPro() {
  const pro = isPro();
  document.body.classList.toggle("quick", !pro);
  $("#btn-pro").setAttribute("aria-pressed", String(pro));
  if (state.form) renderSideTabs();
}
$("#btn-pro").onclick = guard(async () => {
  const pro = !isPro();
  state.settings.pro = pro;
  applyPro();
  if (pro) { state.form = cloneSettings(state.settings.defaults); startFrom(state.form); startMusic(); renderForm(); }
  else await renderQuick();
  await api("PUT", "api/settings", { pro });
});
const quickChoice = () => ({ destination: "whatsapp", limit: null, maxSizeMb: null, split: true, ...(state.settings.quick ?? {}) });
function setQuick(change) {
  state.settings.quick = { ...quickChoice(), ...change };
  renderQuick().catch(e => toast(e.message, "err"));
  clearTimeout(quickSaveTimer);
  quickSaveTimer = setTimeout(() => api("PUT", "api/settings", { quick: state.settings.quick }).catch(() => {}), 600);
}
async function renderQuick() {
  quickCatalog ??= await api("GET", "api/quick");
  const choice = quickChoice();
  const d = quickCatalog.destinations.find(x => x.id === choice.destination) ?? quickCatalog.destinations[0];
  // Grouped by category (Messages, Social networks, Video and streaming, Home and archive).
  const byId = new Map(quickCatalog.destinations.map(x => [x.id, x]));
  $("#quick-dests").innerHTML = quickCatalog.groups.map(g => `<div class="dest-group">
      <span class="dest-cat">${esc(g.name)}</span>
      <div class="dest-grid">${g.destinations.map(id => byId.get(id)).filter(Boolean).map(x =>
        `<button type="button" data-id="${esc(x.id)}" class="${x.id === d.id ? "on" : ""}" title="${esc(x.description)}">${esc(x.name)}</button>`).join("")}</div>
    </div>`).join("");
  $$("#quick-dests button").forEach(b => { b.onclick = () => setQuick({ destination: b.dataset.id, limit: null }); });
  $("#quick-desc").textContent = d.description;
  $("#quick-limit-row").hidden = d.limits.length < 2;
  const limit = d.limits.some(l => l.id === choice.limit) ? choice.limit : d.limits[0]?.id ?? "", limits = $("#quick-limit-row");
  const limitFocused = limits.contains(document.activeElement);
  limits.innerHTML = choices("limit", "Account or way of sending", d.limits.map(l => ({ value: l.id, label: l.label })), limit) + "</div>";
  if (limitFocused) $("[aria-pressed=true]", limits)?.focus();
  limits.onclick = e => { const b = e.target.closest("[data-v]"); if (b && b.dataset.v !== limit) setQuick({ limit: b.dataset.v }); };
  const size = $("#quick-size");
  if (document.activeElement !== size) size.value = choice.maxSizeMb ?? "";
  size.oninput = () => {
    clearTimeout(quickSizeTimer);
    quickSizeTimer = setTimeout(() => setQuick({ maxSizeMb: Number(size.value) > 0 ? Number(size.value) : null }), 450);
  };
  // Only a size limit can be too small for a long file.
  $("#quick-split-row").hidden = !(d.limits.some(l => l.mb <= 4000 || l.seconds)) && !(choice.maxSizeMb > 0);
  $("#quick-split").checked = choice.split !== false;
  $("#quick-split").onchange = e => setQuick({ split: e.target.checked });
  $("#quick-split-row").title = t("Otherwise KnA lowers the resolution down to 480p, then only warns.");
  const plan = await post("api/quick/plan", { ...choice, destination: d.id });
  state.form = { ...plan.settings, presetName: null };
  // Music dropped in quick mode: where it is going too, or the user's own music settings.
  const music = musicDefaults(), md = quickCatalog.music ?? [], mm = matchDestination(md, music);
  fillSelect($("#quick-music"), [{ value: "", label: t("My own settings") }, ...md.map(x => ({ value: x.id, label: x.name }))], mm?.id ?? "");
  $("#quick-music-help").textContent = mm?.description ?? t("The settings of the Music window.");
  $("#quick-music").onchange = guard(async e => {
    const x = md.find(m => m.id === e.target.value);
    if (!x) return;
    const next = applyDestination(x, musicDefaults());
    const r = await api("PUT", "api/settings", { music: next });
    state.settings = r?.settings ?? { ...state.settings, music: next };
    $("#quick-music-help").textContent = x.description;
    renderAdvice();
    await renderQuick();
  });
  if (!isPro()) showSummary(plan.summary, plan.changed);
  $("#quick-source").textContent = plan.limitSource ?? "";
  renderControls();
}

// ---------------------------------------------------------------- wizard
// The questions come from the server (KnA.Core PresetWizard.Steps, same as the desktop wizard): only the ones that
// apply to the earlier answers, then a summary of what the preset will do.
const wiz = { step: 0, given: {}, view: null };
async function renderWizard() {
  const r = await post("api/presets/wizard/steps", wiz.given);
  wiz.view = r;
  const steps = r.steps;
  wiz.step = Math.max(0, Math.min(wiz.step, steps.length - 1));
  const s = steps[wiz.step], cur = r.answers[s.key] ?? s.default ?? "";
  $("#wiz-step").textContent = `${wiz.step + 1} / ${steps.length}`;
  $("#wiz-back").disabled = wiz.step === 0;
  $("#wiz-next").textContent = wiz.step === steps.length - 1 ? t("Create preset") : t("Next");
  const head = `<div class="wiz-progress"><span style="width:${((wiz.step + 1) / steps.length * 100).toFixed(1)}%"></span></div>
    <h3 style="margin-top:0">${esc(s.title)}</h3>${s.help && s.kind !== "Summary" ? `<p class="muted small">${esc(s.help)}</p>` : ""}`;
  let html = "";
  if (s.kind === "Choice") html = `<div class="choices">${s.choices.map(c => `<button type="button" class="choice ${cur === c.value ? "on" : ""}" data-v="${esc(c.value)}" ${c.enabled ? "" : "disabled"}><b>${esc(c.label)}</b><span>${esc(c.hint ?? "")}</span></button>`).join("")}</div>`;
  else if (s.kind === "Number") html = `<div class="row"><input id="wiz-input" type="number" min="${s.min}" max="${s.max}" step="${s.max - s.min > 1000 ? 100 : 0.5}" value="${esc(cur)}" style="max-width:220px">${s.unit ? `<span class="muted">${esc(s.unit)}</span>` : ""}</div>`;
  else if (s.kind === "Text") html = `<input id="wiz-input" value="${esc(cur)}" placeholder="ita, jpn">`;
  else html = `<p class="muted small">${esc(s.help ?? "")}</p><div class="section"><ul class="wiz-summary">${r.summary.map(l => `<li>${esc(l)}</li>`).join("")}</ul></div>
    <label class="field"><span>${esc(t("Name"))}</span><input id="wiz-name" value="${esc(wiz.given.name ?? "")}" placeholder="${esc(t("e.g. Anime 1080p AV1"))}"></label>
    <label class="field"><span>${esc(t("Description"))}</span><input id="wiz-desc" value="${esc(wiz.given.description ?? "")}" placeholder="${esc(t("Optional"))}"></label>
    <p class="muted small">${esc(t("Everything can be changed later in the editor (pencil) of each file, or by applying the preset and saving it again."))}</p>`;
  $("#wiz-body").innerHTML = head + html;
  $("#wiz-body").onclick = guard(async e => {
    const b = e.target.closest(".choice"); if (!b || b.disabled) return;
    wiz.given[s.key] = b.dataset.v; await renderWizard();
  });
  $("#wiz-body").ondblclick = e => { if (e.target.closest(".choice")) $("#wiz-next").click(); };
  wiz.current = s; wiz.count = steps.length;
}
$("#btn-wizard").onclick = guard(async () => { wiz.step = 0; wiz.given = {}; await renderWizard(); $("#dlg-wizard").showModal(); });
$("#wiz-back").onclick = guard(async () => { wiz.step--; await renderWizard(); });
$("#wiz-next").onclick = guard(async () => {
  const s = wiz.current;
  if (s.kind === "Number" || s.kind === "Text") wiz.given[s.key] = $("#wiz-input").value.trim();
  else if (s.kind === "Choice" && wiz.given[s.key] == null) wiz.given[s.key] = wiz.view.answers[s.key];   // the default shown is the answer
  if (s.kind === "Summary") { wiz.given.name = $("#wiz-name").value.trim(); wiz.given.description = $("#wiz-desc").value.trim(); }
  if (wiz.step < wiz.count - 1) { wiz.step++; await renderWizard(); return; }
  if (!wiz.given.name) throw new Error(t("The preset needs a name."));
  const settings = await post("api/presets/wizard", wiz.view.answers);
  const p = await post("api/presets", { name: wiz.given.name, description: wiz.given.description || null, settings });
  state.form = { ...cloneSettings(p.settings), presetName: p.name };
  startFrom(p.settings, p.name);
  $("#dlg-wizard").close();
  renderForm();
  toast(t("Preset \"{0}\" saved", p.name), "ok");
});

// ---------------------------------------------------------------- hardware
function renderHardware() {
  const caps = state.settings.capabilities, el = $("#hw-table");
  if (!caps) { el.innerHTML = ""; $("#hw-info").textContent = t("Not detected yet."); return; }
  const enc = caps.encoders;
  const backends = state.options.backends.map(x => x.value).filter(b => b === "Software" || enc.some(e => e.backend === b && e.compiled));
  const codecs = state.options.codecs.map(x => x.value).filter(c => ["H264", "HEVC", "AV1"].includes(c) || enc.some(e => e.codec === c && e.compiled));
  const short = b => label(state.options.backends, b).replace(/\s*\(.*\)/, "").replace(/^(Apple|NVIDIA|Intel|AMD) /, "");
  el.style.gridTemplateColumns = `minmax(64px,auto) repeat(${backends.length}, 1fr)`;
  let html = `<div></div>` + backends.map(b => `<div class="h">${esc(short(b))}</div>`).join("");
  for (const c of codecs) {
    html += `<div class="b">${esc(label(state.options.codecs, c).split(" (")[0].split(" /")[0])}</div>`;
    for (const b of backends) {
      const list = enc.filter(x => x.codec === c && x.backend === b);
      const e = list.find(x => x.works8Bit || x.works10Bit) ?? list[0];
      if (!e) { html += `<div class="hw-cell na">—</div>`; continue; }
      const pro = ["ProRes", "DNxHR", "CineForm", "FFV1", "UtVideo", "FFVHuff", "JPEG2000", "Uncompressed"].includes(c);
      const txt = (e.works10Bit || e.rigaya10) && !pro ? "10-bit" : e.works8Bit ? (pro ? "✓" : "8-bit") : "✕";
      const tip = list.map(x => `${x.encoder}${x.ffmpeg ? " (" + x.ffmpeg + ")" : ""}: ${x.works8Bit || x.works10Bit ? "OK" : x.error ?? "no"}${x.rigaya10 ? ` · 10-bit: ${t("only with {0}", state.options.rigayaEncoders?.[`${c}|${b}`]?.name ?? "rigaya")}` : ""}`).join("\n");
      html += `<div class="hw-cell ${e.works8Bit || e.works10Bit ? "ok" : ""}" title="${esc(tip)}">${txt}</div>`;
    }
  }
  el.innerHTML = html;
  const main = caps.builds?.find(b => !b.isCustom);
  const extra = (caps.builds ?? []).filter(b => b.isCustom).length;
  $("#hw-info").textContent = `${caps.version.replace("ffmpeg version ", "FFmpeg ").split(" Copyright")[0]}${extra ? " + " + t("{0} custom build(s)", extra) : ""} · libass ${caps.hasLibass ? "✓" : "✕"} · zscale ${caps.hasZscale ? "✓" : "✕"} · libplacebo ${caps.hasLibplacebo ? "✓" : "✕"} · Blu-ray ${main?.hasBluray ? "✓" : "✕"} · DVD ${main?.hasDvdVideo ? "✓" : "✕"} · AAC ${aacName(caps)}${state.tools?.rigaya?.length ? " · rigaya: " + state.tools.rigaya.map(b => ({ Nvenc: "NVEncC", Qsv: "QSVEncC", Amf: "VCEEncC" })[b] ?? b).join(", ") : ""}`;
}
function aacName(caps) {
  if (state.tools?.qaac) return "qaac";
  if (caps.builds?.some(b => b.encoders.includes("libfdk_aac"))) return "libfdk_aac";
  if (caps.builds?.some(b => b.encoders.includes("aac_at"))) return "AudioToolbox";
  return state.tools?.fdkaac ? "fdkaac" : "FFmpeg";
}
$("#btn-detect").onclick = guard(async () => {
  const b = $("#btn-detect"); b.disabled = true; b.textContent = t("Testing…");
  try {
    state.settings.capabilities = await post("api/hardware/detect");
    renderHardware(); renderForm();
    toast(t("Hardware detection finished"), "ok");
  } finally { b.disabled = false; b.textContent = t("Detect again"); }
});

$("#btn-machine").onclick = () => $("#dlg-machine").showModal();
$("#btn-check").onclick = $("#btn-check-empty").onclick = $("#s-check").onclick = openCheck;

// ---------------------------------------------------------------- queue rendering
const statusClass = s => s.toLowerCase();
const statusText = s => ({ Ready: t("Ready"), Running: "▶ " + t("Running"), Paused: "❚❚ " + t("Paused"), Done: "✓ " + t("Done"), Warning: "✓ " + t("Done, with warnings"), Error: "✕ " + t("Error"), Stopped: "■ " + t("Stopped") }[s] ?? s);

function jobHtml(j) {
  if (j.music) return musicJobHtml(j, statusText, statusClass);
  const s = j.settings, p = profileOf(s.profile);
  const chips = [`<span class="chip">${esc(p.label)}</span>`];
  if (s.presetName) chips.unshift(`<span class="chip hw">★ ${esc(s.presetName)}</span>`);
  // Administrators see every account's jobs: whose each one is.
  if (state.user?.isAdmin && !state.user.authDisabled && j.owner !== state.user.id)
    chips.unshift(`<span class="chip owner" title="${esc(t("Queued by"))}">👤 ${esc(j.ownerName ?? (j.owner ? t("deleted account") : t("server")))}</span>`);
  if (p.codecs.length > 1) chips.push(`<span class="chip">${esc(label(state.options.codecs, s.codec).split(" /")[0])}</span>`);
  if (p.encodesVideo && s.backend !== "Software" && p.allowsHardware) chips.push(`<span class="chip hw">${esc(label(state.options.backends, s.backend))}</span>`);
  if (j.label.includes("10bit")) chips.push(`<span class="chip bit">10-bit</span>`);
  if (p.usesResolution) chips.push(`<span class="chip">${esc(label(state.options.resolutions, s.resolution))}</span>`);
  if (p.usesQuality) chips.push(`<span class="chip">${esc(label(state.options.qualities, s.quality))}</span>`);
  if (p.usesSubtitleMode && !j.edit.tracks) chips.push(`<span class="chip">${esc(label(state.options.subtitleModes, s.subtitles))}</span>`);
  if (s.chunks?.enabled && p.encodesVideo) chips.push(`<span class="chip hw">${esc(t("Chunked ×{0}", s.chunks.workers))}</span>`);
  if (j.isEdited) chips.push(`<span class="chip bit">✎ ${esc(t("edited"))}</span>`);
  // A desktop app's result waiting here until that app takes it home.
  if (j.stream && j.status !== "Done" && j.status !== "Warning")
    chips.push(`<span class="chip hw" title="${esc(t("The server has no room for this file: it reads it from the computer that sent it while it encodes, keeping only the result"))}">⇅ ${esc(j.stream.waiting
      ? t("waiting for the computer that streams it") : j.stream.bytesPerSecond > 0 ? t("streamed, {0}/s", fmtSize(j.stream.bytesPerSecond)) : t("streamed"))}</span>`);
  // No room even for the result: the video leaves in pieces, the desktop app makes the file.
  if (j.returnPieces)
    chips.push(`<span class="chip hw" title="${esc(t("The server has no room even for the result: the encoded video goes back to the desktop app while it is written, and the app makes the file"))}">⇩ ${esc(t("goes back in pieces"))}</span>`);
  if (j.forClient && (j.status === "Done" || j.status === "Warning"))
    chips.push(`<span class="chip hw" title="${esc(t("Its desktop app takes it home at its next connection"))}">⇩ ${esc(j.outboxUntil
      ? t("for the desktop app, until {0}", new Date(j.outboxUntil).toLocaleDateString()) : t("for the desktop app"))}</span>`);
  if (j.edit.trimStart != null || j.edit.trimEnd != null) chips.push(`<span class="chip">✂ ${fmtTime(j.edit.trimStart ?? 0)}–${j.edit.trimEnd != null ? fmtTime(j.edit.trimEnd) : t("end")}</span>`);

  const running = j.status === "Running" || j.status === "Paused";
  const showBar = running || j.percent > 0;
  // Every step of the job has its bar: the encode with its figures, the other steps with their name and percentage
  // (or a moving bar when it cannot be measured).
  const stats = running && !j.encoding ? `
      <div class="stats"><span>${esc(j.stage ?? "")}</span>${j.stagePercent != null ? `<span><b>${Math.round(j.stagePercent)}%</b></span>` : ""}
        <span>${esc(t("elapsed"))} <b>${fmtTime(j.elapsedSeconds)}</b></span></div>` : running ? `
      <div class="stats">
        <span>${esc(j.stage ?? "")}</span>
        <span><b>${fmtTime(j.positionSeconds)}</b> / ${fmtTime(j.durationSeconds)}</span>
        <span><b>${j.fps ? j.fps.toFixed(0) : "–"}</b> fps</span>
        <span><b>${j.speed ? j.speed.toFixed(2) + "×" : "–"}</b></span>
        <span>ETA <b>${fmtTime(j.remainingSeconds)}</b></span>
        <span>${esc(t("size"))} <b>${fmtSize(j.size)}</b>${j.estimatedSize ? " → ~" + fmtSize(j.estimatedSize) : ""}</span>
        <span>${esc(t("elapsed"))} <b>${fmtTime(j.elapsedSeconds)}</b></span>
      </div>` : (j.elapsedSeconds && !running ? `<div class="stats"><span>${esc(t("took"))} <b>${fmtTime(j.elapsedSeconds)}</b></span>${j.outputPath ? `<span title="${esc(j.outputPath)}">→ ${esc(j.outputPath.split(/[\\/]/).pop())}</span>` : ""}</div>` : "");

  const msgKind = j.status === "Error" || j.status === "Stopped" ? "err" : j.status === "Warning" || j.status === "Ready" ? "warn" : "";
  return `
    <input type="checkbox" class="sel" ${state.selected.has(j.id) ? "checked" : ""} aria-label="${esc(t("Select"))}">
    <div>
      <div class="title" title="${esc(j.sourcePath)}">${esc(j.fileName)}</div>
      <div class="folder" title="${esc(j.folder)}">&lrm;${esc(j.folder)}</div>
    </div>
    <div class="right">
      <span class="badge ${statusClass(j.status)}">${esc(statusText(j.status))}</span>
      <div class="actions">
        <button class="btn ghost icon sm" data-a="trim" title="${esc(t("Trim: keep only a part, cut openings and endings"))}" ${running ? "disabled" : ""}><svg><use href="#i-cut"/></svg></button>
        <button class="btn ghost icon sm" data-a="edit" title="${esc(t("Edit tracks, trim, filters, preview"))}" ${running ? "disabled" : ""}><svg><use href="#i-edit"/></svg></button>
        <button class="btn ghost icon sm" data-a="up" title="${esc(t("Move up"))}" ${running ? "disabled" : ""}><svg><use href="#i-up"/></svg></button>
        <button class="btn ghost icon sm" data-a="down" title="${esc(t("Move down"))}" ${running ? "disabled" : ""}><svg><use href="#i-down"/></svg></button>
        ${(j.status === "Done" || j.status === "Warning") && j.outputPath && !j.returnPieces ? `<a class="btn ghost icon sm" href="api/jobs/${j.id}/download" download title="${esc(t("Download the result"))}"><svg><use href="#i-download"/></svg></a>` : ""}
        <button class="btn ghost icon sm" data-a="cmd" title="${esc(t("FFmpeg command"))}"><svg><use href="#i-term"/></svg></button>
        <button class="btn ghost icon sm" data-a="log" title="${esc(t("Log"))}"><svg><use href="#i-log"/></svg></button>
        <button class="btn ghost icon sm" data-a="reset" title="${esc(t("Process again"))}" ${running || j.status === "Ready" ? "disabled" : ""}><svg><use href="#i-redo"/></svg></button>
        <button class="btn ghost icon sm" data-a="remove" title="${esc(t("Remove"))}" ${running ? "disabled" : ""}><svg><use href="#i-trash"/></svg></button>
      </div>
    </div>
    <div class="meta">${chips.join("")}</div>
    ${j.mediaSummary ? `<div class="media">${esc(j.mediaSummary)}${j.hdrSummary && j.hdrSummary !== "SDR" ? " · " + esc(j.hdrSummary) : ""}</div>` : j.probeError ? `<div class="media err">${esc(j.probeError)}</div>` : `<div class="media">${esc(t("Analysing…"))}</div>`}
    ${showBar ? `<div class="progress"><div class="bar ${j.indeterminate ? "indet" : ""}"><i style="width:${j.indeterminate ? 30 : j.percent}%"></i></div>${stats}</div>` : stats ? `<div class="progress">${stats}</div>` : ""}
    ${messageHtml(j, msgKind)}`;
}

function renderJob(j) {
  let el = document.getElementById("job-" + j.id);
  if (!el) {
    el = document.createElement("article");
    el.id = "job-" + j.id;
    el.dataset.id = j.id;
    $("#jobs").append(el);
  }
  el.className = `job ${statusClass(j.status)} ${state.selected.has(j.id) ? "selected" : ""}`;
  el.innerHTML = jobHtml(j);
}

function renderQueue() {
  const container = $("#jobs");
  const ids = state.order.filter(id => state.jobs.has(id));
  for (const id of ids) {
    const el = document.getElementById("job-" + id) ?? (renderJob(state.jobs.get(id)), document.getElementById("job-" + id));
    container.append(el);
  }
  $$(".job", container).forEach(el => { if (!state.jobs.has(el.dataset.id)) el.remove(); });
  $("#empty").hidden = ids.length > 0;
  $("#queue-count").textContent = ids.length;
  for (const id of [...state.selected]) if (!state.jobs.has(id)) state.selected.delete(id);
  renderControls();
}

function renderControls() {
  const q = state.queue ?? {};
  const pill = $("#queue-pill");
  pill.classList.toggle("running", q.running && !q.paused);
  pill.classList.toggle("paused", !!q.paused);
  const cur = q.currentJob && state.jobs.get(q.currentJob);
  // A user's view: the server may be busy with another account's file while theirs wait their turn.
  const user = state.user && !state.user.isAdmin;
  const active = q.running && (!user || q.currentJob || q.ready > 0);
  $("#queue-text").textContent = q.otherAccount && !q.paused
    ? (q.ready ? t("Busy with another account's file · {0} of yours waiting", q.ready) : t("Busy with another account's file"))
    : q.paused ? t("Paused") : q.running && (!user || q.currentJob)
    ? `${t("Encoding")} ${q.done + 1}/${q.total}${cur ? " · " + Math.round(cur.percent) + "%" : ""}`
    : q.total ? t("{0} ready · {1} done", q.ready, q.done) + (q.failed ? " · " + t("{0} failed", q.failed) : "") : t("Idle");
  document.title = q.running && cur ? `${Math.round(cur.percent)}% · KnA` : "KnA · Konjiki no Autoencoder";

  const start = $("#btn-start");
  start.className = "btn " + (active ? "danger" : "primary");
  start.innerHTML = active ? `<svg><use href="#i-stop"/></svg><span>${esc(t("Stop"))}</span>` : `<svg><use href="#i-play"/></svg><span>${esc(t("Start"))}</span>`;
  start.dataset.stop = active ? "1" : "";
  start.title = user ? (active ? t("Stops your files; the other accounts' go on") : "") : "";
  start.disabled = !active && !q.ready && !(user && q.failed);
  const pause = $("#btn-pause");
  pause.disabled = !q.running || !!q.otherAccount;
  pause.title = q.otherAccount ? t("The file being encoded belongs to another account: only an administrator can pause it.") : "";
  pause.innerHTML = q.paused ? `<svg><use href="#i-play"/></svg><span>${esc(t("Resume"))}</span>` : `<svg><use href="#i-pause"/></svg><span>${esc(t("Pause"))}</span>`;
  $("#select-all").checked = state.jobs.size > 0 && state.selected.size === state.jobs.size;
  const count = settingsTargets().length, others = state.selected.size - count, music = isPro() && musicColumn;
  $("#settings-target").textContent = (count ? t(music ? "{0} album(s) selected" : "{0} selected", count) : t(music ? "for new music" : "for new files"))
    + (others ? " · " + t(music ? "the selected videos ({0}) stay as they are" : "the selected albums ({0}) stay as they are", others) : "");
  $("#btn-apply-sel").disabled = count === 0;
  renderAdvice();
  homeChanged();
  $("#btn-apply-sel").textContent = count ? t("Apply to {0} selected", count) : t("Apply to selected");
}

$("#jobs").addEventListener("click", guard(async e => {
  const card = e.target.closest(".job"); if (!card) return;
  const id = card.dataset.id;
  if (e.target.classList.contains("sel")) {
    e.target.checked ? state.selected.add(id) : state.selected.delete(id);
    card.classList.toggle("selected", e.target.checked);
    followSelection();
    renderControls();
    return;
  }
  const a = e.target.closest("button")?.dataset.a;
  if (!a) return;
  if (a === "music") return openMusic([id]);
  if (a === "copyaudio") return post("api/music/settings", { ids: [id], settings: { ...state.jobs.get(id).music.settings, format: "Copy" } });
  if (a === "edit") return openEditor(id);
  if (a === "trim") return openEditor(id, "trim-only");
  if (a === "remove") await post("api/jobs/remove", { ids: [id] });
  if (a === "reset") await post("api/jobs/reset", { ids: [id] });
  if (a === "up" || a === "down") await post(`api/jobs/${id}/move`, { delta: a === "up" ? -1 : 1 });
  if (a === "log") showText(t("Log") + " — " + state.jobs.get(id).fileName, await api("GET", `api/jobs/${id}/log`) || t("(empty — the log fills while the file is processed)"));
  if (a === "cmd") showText(t("FFmpeg command"), await api("GET", `api/jobs/${id}/command`));
}));
$("#jobs").addEventListener("dblclick", e => {
  const card = e.target.closest(".job");
  // Quick mode keeps the full editor behind "Pro".
  if (card && !e.target.closest("button,input,summary,details")) {
    if (state.jobs.get(card.dataset.id)?.music) openMusic([card.dataset.id]);
    else if (isPro()) openEditor(card.dataset.id);
  }
});

$("#select-all").onchange = e => {
  state.selected = e.target.checked ? new Set(state.jobs.keys()) : new Set();
  $$(".job").forEach(el => { el.classList.toggle("selected", e.target.checked); $(".sel", el).checked = e.target.checked; });
  renderControls();
};
$("#btn-remove-sel").onclick = guard(() => post("api/jobs/remove", { ids: [...state.selected] }));
$("#btn-reset-sel").onclick = guard(() => post("api/jobs/reset", { ids: [...state.selected] }));
$("#btn-clear-done").onclick = guard(() => post("api/jobs/clear", { statuses: ["Done", "Warning"] }));
$("#btn-start").onclick = guard(async () => post($("#btn-start").dataset.stop ? "api/queue/stop" : "api/queue/start"));
$("#btn-pause").onclick = guard(async () => post(state.queue?.paused ? "api/queue/resume" : "api/queue/pause"));
$("#btn-copy").onclick = async () => {
  try { await navigator.clipboard.writeText($("#text-body").textContent); toast(t("Copied"), "ok"); }
  catch { toast(t("Clipboard not available over plain HTTP — select and copy manually."), "err"); }
};

// ---------------------------------------------------------------- adding files of the server: the file manager in pick mode
const addFromServer = guard(async () => {
  const paths = await openExplorer({ mode: "pick", pick: "both", filter: "video", title: t("Add from server"), label: t("Add selected"), folderLabel: t("Add this folder") });
  if (!paths?.length) return;
  const r = await post("api/jobs", { paths, settings: state.form, extensions: state.settings.folderExtensions });
  if (r.added) document.dispatchEvent(new Event("kna:queued"));
  toast(r.added ? t("Added {0} file(s)", r.added) : t("No supported video files found"), r.added ? "ok" : "err");
});
$("#btn-add").onclick = addFromServer;
// Pro: the music's settings are in the side column, like the video's (an album's own open from its card).
$("#btn-music").onclick = guard(async () => { if (!isPro()) return openMusic(); setView("queue"); await setMusicColumn(true); });
// A music job's track list stays open while its card is redrawn.
state.openTracks = new Set();
$("#jobs").addEventListener("toggle", e => {
  if (!e.target.classList?.contains("tracks")) return;
  const id = e.target.closest(".job")?.dataset.id;
  if (id) e.target.open ? state.openTracks.add(id) : state.openTracks.delete(id);
}, true);
$("#btn-add-empty").onclick = addFromServer;

// ---------------------------------------------------------------- settings dialog
$("#s-tabs").onclick = e => {
  const b = e.target.closest("button[data-tab]"); if (!b) return;
  $$("#s-tabs button").forEach(x => x.classList.toggle("on", x === b));
  $$("#dlg-settings [data-pane]").forEach(p => p.hidden = p.dataset.pane !== b.dataset.tab);
  if (b.dataset.tab === "updates") loadComponents();
  if (b.dataset.tab === "accounts") loadAccounts().catch(e => toast(e.message, "err"));
  if (b.dataset.tab === "outbox") renderOutbox($("#s-outbox-list"), true).catch(e => toast(e.message, "err"));
  if (b.dataset.tab === "subsonic") loadSubsonic().catch(e => toast(e.message, "err"));
  if (b.dataset.tab === "arr") loadArr().catch(e => toast(e.message, "err"));
  if (b.dataset.tab === "foobar2000") loadFoobar2000().catch(e => toast(e.message, "err"));
};
function renderToolsBox(info) {
  const tl = state.tools;
  $("#tools-box").innerHTML = tl.ffmpeg
    ? `<b>FFmpeg</b> ${esc(tl.ffmpeg)}<br><b>FFprobe</b> ${esc(tl.ffprobe)}<br><b>SCXviD</b> ${esc(tl.scxvid ?? t("not found (keyframes use FFmpeg scene detection)"))}<br><b>dovi_tool</b> ${esc(tl.doviTool ?? "–")}<br><b>hdr10plus_tool</b> ${esc(tl.hdr10PlusTool ?? "–")}<br><b>mkvmerge</b> ${esc(tl.mkvmerge ?? "–")}<br><b>sacd_extract</b> ${esc(tl.sacdExtract ?? "–")}`
    : `<b style="color:var(--err)">${esc(t("FFmpeg not found."))}</b> ${esc(tl.instructions)}`;
  if (info) $("#about-box").innerHTML = `<b>KnA ${esc(info.version)}</b> · ${esc(info.platform)}<br>${esc(t("Data folder"))}: ${esc(info.dataDirectory)}<br>${esc(t("Media roots"))}: ${esc(info.roots.join(", "))}`;
}
$("#btn-settings").onclick = guard(async () => {
  const s = state.settings;
  fillSelect($("#s-lang"), [{ value: "Auto", label: t("Automatic") }, { value: "it", label: "Italiano" }, { value: "en", label: "English" }], s.language ?? "Auto");
  fillSelect($("#s-theme"), [{ value: "System", label: t("Same as the system") }, { value: "Light", label: t("Light theme") }, { value: "Dark", label: t("Dark theme") }, { value: "GoldenDarkness", label: t("Golden Darkness (black, gold and crimson)") }], s.theme ?? "System");
  $("#s-autoupd").checked = s.checkUpdatesOnStart;
  $("#s-autoinstall").checked = s.autoInstallUpdates !== false;
  $("#s-restore").checked = s.restoreQueue;
  $("#s-output").value = s.outputDirectory ?? "";
  $("#s-template").value = s.outputNameTemplate ?? "{name} [{label}]";
  $("#s-work").value = s.workLocation ?? "NextToSource";
  fillSelect($("#s-priority"), [{ value: "Normal", label: t("Normal") }, { value: "BelowNormal", label: t("Below normal") }, { value: "Idle", label: t("Lowest (idle)") }], s.priority);
  fillSelect($("#s-post"), state.options.postActions, s.postAction);
  $("#s-post").disabled = !state.powerActionsAllowed;
  $("#s-post-note").textContent = state.powerActionsAllowed ? "" : t("Power actions are disabled on this server (KNA_ALLOW_POWER_ACTIONS).");
  $("#s-stall").value = s.stallTimeoutMinutes;
  $("#s-keeplogs").value = s.keepLogs;
  $("#s-outbox-days").value = s.outboxDays ?? 14;
  $("#s-outbox-quota").value = s.outboxQuotaGb ?? 0;
  $("#s-vaapi").value = s.vaapiDevice ?? "";
  fillSelect($("#s-hwdecode"), [{ value: "Auto", label: t("With GPU encoders (recommended)") }, { value: "Always", label: t("Always (also CPU encoders and previews)") }, { value: "Off", label: t("Off") }], s.hardwareDecoding ?? "Auto");
  $("#s-resumable").checked = s.resumableEncoding !== false;
  $("#s-vsencodes").checked = s.vapourSynthForEncodes !== false;
  $("#s-ffmpeg").value = s.ffmpegPath ?? "";
  $("#s-extra").value = s.extraArguments ?? "";
  $("#s-afterjob").value = s.afterJobCommand ?? "";
  $("#s-afterqueue").value = s.afterQueueCommand ?? "";
  $("#s-afterjob-note").textContent = t("Macros: {0}. Its output goes to the job's log; a failure never stops the queue.",
    "{source} {name} {folder} {output} {outputfolder} {status} {message} {duration} {size} {date} {time}");
  $("#s-temp").value = s.tempDirectory ?? "";
  const info = await api("GET", "api/info");
  state.advancedAllowed = info.advancedAllowed;
  $$("[data-pane=advanced] input").forEach(i => i.disabled = !info.advancedAllowed);
  $("#s-adv-note").textContent = info.advancedAllowed ? "" : t("Locked: set KNA_ALLOW_ADVANCED=true on the server to edit these from the browser.");
  $("#s-ext").innerHTML = state.options.extensions.map(x =>
    `<label><input type="checkbox" value="${x}" ${s.folderExtensions.includes(x) ? "checked" : ""}>${x}</label>`).join("");
  // Blu-ray / DVD
  fillSelect($("#s-disc-all"), [{ value: "true", label: t("Every episode-length title") }, { value: "false", label: t("Only the main (longest) title") }], String(s.discAllTitles));
  $("#s-disc-min").value = s.discMinMinutes;
  const main = s.capabilities?.builds?.find(b => !b.isCustom);
  $("#s-disc-note").textContent = main ? t("This FFmpeg: Blu-ray {0} (libbluray, also ISO) · DVD {1} (dvdvideo, also ISO). Without them KnA reads BDMV and VIDEO_TS folders itself.",
    main.hasBluray ? "✓" : "✕", main.hasDvdVideo ? "✓" : "✕") : "";
  // FFmpeg channel, custom builds, companion programs
  fillSelect($("#s-channel"), [{ value: "release", label: t("Newest release branch") }, { value: "master", label: "master (nightly)" }], s.ffmpegChannel ?? "release");
  $("#s-builds").value = (s.customFfmpegBuilds ?? []).join("\n");
  $("#s-toolpaths").innerHTML = ["ffprobe", "fdkaac", "dovi_tool", "hdr10plus_tool", "mkvmerge", "sacd_extract", "vspipe", "scxvid"].map(id =>
    `<label class="field"><span>${esc(id)}</span><input class="mono" data-tool="${id}" value="${esc(s.toolPaths?.[id] ?? "")}" placeholder="${esc(t("auto"))}" ${info.advancedAllowed ? "" : "disabled"}></label>`).join("");
  $("#s-builds").disabled = !info.advancedAllowed;
  // AI
  const ai = s.ai ?? {};
  fillSelect($("#s-ai-provider"), state.options.llmProviders.map(p => ({ value: p.value, label: p.label })), ai.provider ?? "ollama");
  const provNote = () => $("#s-ai-provider-note").textContent = state.options.llmProviders.find(p => p.value === $("#s-ai-provider").value)?.description ?? "";
  provNote(); $("#s-ai-provider").onchange = provNote;
  $("#s-ai-url").value = ai.baseUrl ?? "";
  $("#s-ai-model").value = ai.model ?? "";
  $("#s-ai-vision").value = ai.visionModel ?? "";
  $("#s-ai-key").value = "";
  $("#s-ai-key-note").textContent = ai.hasApiKey ? t("A key is stored. Leave empty to keep it, \"-\" to delete it.") : t("Only for servers that need one (Unsloth Studio, cloud).");
  $("#s-ai-timeout").value = ai.timeoutSeconds ?? 180;
  fillSelect($("#s-ai-device"), ["auto", "cuda", "rocm", "mps", "xpu", "cpu"].map(d => ({ value: d, label: d === "auto" ? t("Automatic") : d.toUpperCase() })), ai.device ?? "auto");
  $("#s-ai-tile").value = ai.tile ?? 0;
  $("#s-ai-fp16").checked = ai.fp16 ?? true;
  $("#s-ai-python").value = ai.python ?? "";
  $("#s-ai-python").disabled = !info.advancedAllowed;
  $("#s-ai-runtime").hidden = true;
  await loadWatch();
  renderToolsBox(info);
  $("#dlg-settings").showModal();
});

// ---------------------------------------------------------------- watch folders
let watch = { folders: [], status: [] };
async function loadWatch() { watch = await api("GET", "api/watch"); renderWatch(); }
function renderWatch() {
  const presets = [{ value: "", label: t("Default settings") }, ...state.presets.map(p => ({ value: p.name, label: "★ " + p.name }))];
  $("#w-list").innerHTML = watch.folders.map((f, i) => {
    const st = watch.status.find(x => x.id === f.id);
    return `<div class="w-item" data-i="${i}">
      <div class="row"><label class="toggle"><input type="checkbox" data-w="enabled" ${f.enabled ? "checked" : ""}><span class="switch"></span></label>
        <input class="mono grow" data-w="path" value="${esc(f.path)}" placeholder="/media/incoming">
        <button class="btn ghost icon sm" type="button" data-wa="scan" title="${esc(t("Scan now"))}"><svg><use href="#i-redo"/></svg></button>
        <button class="btn ghost icon sm" type="button" data-wa="remove" title="${esc(t("Remove"))}"><svg><use href="#i-trash"/></svg></button></div>
      <div class="grid2">
        <label class="field"><span>${esc(t("Preset"))}</span><select data-w="preset">${presets.map(p => `<option value="${esc(p.value)}" ${p.value === (f.preset ?? "") ? "selected" : ""}>${esc(p.label)}</option>`).join("")}</select></label>
        <label class="field"><span>${esc(t("Output folder"))}</span><input class="mono" data-w="outputFolder" value="${esc(f.outputFolder ?? "")}" placeholder="${esc(t("Same as the general setting"))}"></label>
        <label class="field"><span>${esc(t("After success"))}</span><select data-w="afterSuccess">${state.options.watchActions.map(a => `<option value="${a.value}" ${a.value === f.afterSuccess ? "selected" : ""}>${esc(a.label)}</option>`).join("")}</select></label>
        <div class="grid2"><label class="field"><span>${esc(t("Scan every (s)"))}</span><input type="number" min="5" data-w="intervalSeconds" value="${f.intervalSeconds}"></label>
          <label class="field"><span>${esc(t("Stable for (s)"))}</span><input type="number" min="0" data-w="settleSeconds" value="${f.settleSeconds}"></label></div>
      </div>
      <div class="row small">
        <label class="check"><input type="checkbox" data-w="recursive" ${f.recursive ? "checked" : ""}>${esc(t("Subfolders"))}</label>
        <label class="check"><input type="checkbox" data-w="autoStart" ${f.autoStart ? "checked" : ""}>${esc(t("Start the queue"))}</label>
        <label class="check"><input type="checkbox" data-w="importExisting" ${f.importExisting ? "checked" : ""}>${esc(t("Also the files already there"))}</label>
        <span class="muted grow" style="text-align:right">${st?.lastScan ? esc(t("last scan {0} · {1} queued · {2} waiting", new Date(st.lastScan).toLocaleTimeString(), st.queued, st.waiting)) : ""}${st?.error ? ` <b style="color:var(--err)">${esc(st.error)}</b>` : ""}</span>
      </div>
    </div>`;
  }).join("") || `<p class="muted small">${esc(t("No watch folders yet."))}</p>`;
}
$("#w-add").onclick = () => {
  watch.folders.push({ id: Math.random().toString(16).slice(2, 12), path: "", enabled: true, preset: state.form.presetName ?? null, outputFolder: null,
    recursive: true, autoStart: true, importExisting: false, afterSuccess: "Keep", intervalSeconds: 30, settleSeconds: 20 });
  renderWatch();
};
$("#w-list").onchange = e => {
  const item = e.target.closest(".w-item"); const k = e.target.dataset.w; if (!item || !k) return;
  const f = watch.folders[Number(item.dataset.i)];
  f[k] = e.target.type === "checkbox" ? e.target.checked : ["intervalSeconds", "settleSeconds"].includes(k) ? Number(e.target.value) : (e.target.value.trim() || (k === "path" ? "" : null));
};
$("#w-list").onclick = guard(async e => {
  const a = e.target.closest("[data-wa]")?.dataset.wa; if (!a) return;
  const i = Number(e.target.closest(".w-item").dataset.i);
  if (a === "remove") { watch.folders.splice(i, 1); renderWatch(); }
  if (a === "scan") { await saveWatch(); await post(`api/watch/${watch.folders[i].id}/scan`); toast(t("Scanning…"), "ok"); }
});
async function saveWatch() {
  watch = await api("PUT", "api/watch", watch.folders.filter(f => f.path));
  renderWatch();
}

// ---------------------------------------------------------------- AI settings helpers
$("#s-ai-setup").onclick = () => openAiSetup(() => $("#dlg-settings").close());
$("#s-ai-list").onclick = guard(async () => {
  await saveAiOnly();
  const models = await api("GET", "api/ai/models");
  $("#s-ai-models").innerHTML = models.map(m => `<option value="${esc(m)}">`).join("");
  toast(t("{0} model(s) found", models.length), models.length ? "ok" : "err");
});
$("#s-ai-check").onclick = guard(async () => {
  await saveAiOnly();
  const r = await api("GET", "api/ai/runtime");
  const box = $("#s-ai-runtime");
  box.hidden = false;
  box.textContent = r.python ? JSON.stringify({ python: r.python, script: r.script, ...(r.info ?? {}), error: r.error ?? undefined }, null, 2)
    : t("Python not found: install the AI upscaler in Updates & components.");
});
function aiBody() {
  return {
    provider: $("#s-ai-provider").value, baseUrl: $("#s-ai-url").value.trim() || null, model: $("#s-ai-model").value.trim() || null,
    visionModel: $("#s-ai-vision").value.trim() || null, apiKey: $("#s-ai-key").value, timeoutSeconds: Number($("#s-ai-timeout").value) || 180,
    device: $("#s-ai-device").value, tile: Number($("#s-ai-tile").value) || 0, fp16: $("#s-ai-fp16").checked, python: $("#s-ai-python").value.trim() || null,
  };
}
async function saveAiOnly() {
  const r = await api("PUT", "api/settings", { ai: aiBody() });
  state.settings = r.settings;
}
$("#btn-save-settings").onclick = guard(async () => {
  const body = {
    language: $("#s-lang").value, theme: $("#s-theme").value,
    checkUpdatesOnStart: $("#s-autoupd").checked, autoInstallUpdates: $("#s-autoinstall").checked, restoreQueue: $("#s-restore").checked,
    outputDirectory: $("#s-output").value.trim(), outputNameTemplate: $("#s-template").value.trim(), workLocation: $("#s-work").value,
    priority: $("#s-priority").value, postAction: $("#s-post").value,
    stallTimeoutMinutes: Number($("#s-stall").value) || 10, keepLogs: Number($("#s-keeplogs").value) || 300,
    outboxDays: Math.max(0, Number($("#s-outbox-days").value) || 0), outboxQuotaGb: Math.max(0, Number($("#s-outbox-quota").value) || 0),
    vaapiDevice: $("#s-vaapi").value.trim(),
    hardwareDecoding: $("#s-hwdecode").value, resumableEncoding: $("#s-resumable").checked, vapourSynthForEncodes: $("#s-vsencodes").checked,
    folderExtensions: $$("#s-ext input:checked").map(i => i.value),
    discAllTitles: $("#s-disc-all").value === "true", discMinMinutes: Number($("#s-disc-min").value) || 0,
    ffmpegChannel: $("#s-channel").value, ai: aiBody(),
  };
  if (state.advancedAllowed) Object.assign(body, {
    ffmpegPath: $("#s-ffmpeg").value.trim(), extraArguments: $("#s-extra").value, tempDirectory: $("#s-temp").value.trim(),
    afterJobCommand: $("#s-afterjob").value.trim(), afterQueueCommand: $("#s-afterqueue").value.trim(),
    customFfmpegBuilds: $("#s-builds").value.split("\n").map(x => x.trim()).filter(Boolean),
    toolPaths: Object.fromEntries($$("#s-toolpaths input").map(i => [i.dataset.tool, i.value.trim()]).filter(([, v]) => v)),
  });
  await saveWatch();
  const langChanged = body.language !== (state.settings.language ?? "Auto");
  const r = await api("PUT", "api/settings", body);
  state.settings = r.settings; state.tools = r.tools;
  applyTheme(state.settings.theme);
  $("#dlg-settings").close();
  toast(t("Settings saved"), "ok");
  if (langChanged) location.reload();
});

// ---------------------------------------------------------------- updates & components
async function checkUpdates(quiet = false) {
  const box = $("#upd-box");
  try {
    const u = await api("GET", "api/updates");
    box.classList.toggle("new", u.isNewer);
    box.innerHTML = `${esc(u.message)}${u.isNewer ? `<br><a href="${esc(u.url)}" target="_blank" rel="noopener">${esc(t("Release notes"))}</a><br><span class="muted small">${esc(u.howTo)}</span>` : ""}`;
    $("#update-badge").hidden = !u.isNewer;
    if (u.isNewer && quiet) toast(u.message, "ok");
  } catch (e) { if (!quiet) box.textContent = e.message; }
}
$("#btn-check-updates").onclick = guard(() => checkUpdates(false));

async function loadComponents() {
  const list = $("#comp-list");
  try {
    const comps = await api("GET", "api/components");
    list.innerHTML = comps.map(c => `
      <div class="comp" data-id="${esc(c.id)}">
        <b>${esc(c.name)}</b>
        <button class="btn sm ${c.updateAvailable ? "primary" : ""}" type="button" data-install="${esc(c.id)}" ${c.canInstall ? "" : "disabled"}>
          ${esc(c.installedVersion ? (c.updateAvailable ? t("Update") : t("Reinstall")) : t("Install"))}</button>
        <span>${esc(c.installedVersion ?? t("not installed"))}${c.latestVersion ? ` · ${esc(t("latest"))}: ${esc(c.latestVersion)}` : ""}</span>
        <span class="note">${esc(c.description)}${c.note ? " — " + esc(c.note) : ""}</span>
      </div>`).join("");
  } catch (e) { list.textContent = e.message; }
}
$("#comp-list").onclick = guard(async e => {
  const b = e.target.closest("[data-install]"); if (!b) return;
  b.disabled = true; b.textContent = t("Downloading…");
  try {
    await post(`api/components/${encodeURIComponent(b.dataset.install)}/install`);
    toast(t("{0} installed", b.dataset.install), "ok");
    state.tools = (await api("GET", "api/state")).tools;
    renderToolsBox();
  } finally { loadComponents(); }
});

// ---------------------------------------------------------------- live events
function connect() {
  const es = new EventSource("api/events");
  es.onmessage = ev => {
    const { type, payload } = JSON.parse(ev.data);
    if (type === "job") {
      state.jobs.set(payload.id, payload);
      if (!state.order.includes(payload.id)) { state.order.push(payload.id); renderQueue(); }
      renderJob(payload);
      editorJobChanged(payload);
      renderControls();
    } else if (type === "removed") {
      state.jobs.delete(payload.id); state.selected.delete(payload.id);
      state.order = state.order.filter(x => x !== payload.id);
      renderQueue();
    } else if (type === "queue") {
      state.queue = payload.queue; state.order = payload.order;
      renderQueue();
    } else if (type === "fileop") {
      document.dispatchEvent(new CustomEvent("kna:fileop", { detail: payload }));
    } else if (type === "presets") {
      state.presets = payload; renderPresets();
      // the music presets are among quick mode's destinations
      quickCatalog = null;
      if (state.settings?.pro === false) renderQuick().catch(() => {});
    } else if (type === "component") {
      const b = $(`[data-install="${CSS.escape(payload.id)}"]`);
      if (b && payload.percent != null) b.textContent = `${t("Downloading…")} ${payload.percent}%`;
    } else if (type === "watch") {
      const i = watch.status.findIndex(x => x.id === payload.id);
      if (i >= 0) watch.status[i] = payload; else watch.status.push(payload);
      if ($("#dlg-settings").open && !$("[data-pane=watch]").hidden) renderWatch();
    } else if (type === "toast") {
      toast(payload.text, "ok");
    } else if (type === "check") {
      renderCheck(payload);
    } else if (type === "self") {
      selfChanged();
    } else if (type === "detect") {
      $("#btn-detect").textContent = payload.line.trim().slice(0, 28);
    }
  };
  es.onopen = () => load(false).catch(() => {});
}

async function load(first = true) {
  const s = await api("GET", "api/state");
  if (first) api("GET", "api/info").then(i => setUploadDir(i.uploadDir)).catch(() => {});
  state.options = s.options; state.settings = s.settings; state.tools = s.tools; state.queue = s.queue;
  state.powerActionsAllowed = s.powerActionsAllowed; state.presets = s.presets;
  state.jobs = new Map(s.jobs.map(j => [j.id, j]));
  state.order = s.jobs.map(j => j.id);
  if (!state.form) { state.form = cloneSettings(s.settings.defaults); startFrom(state.form); }
  if (!state.musicForm) startMusic();
  $("#platform").textContent = `v${s.version} · ${s.platform}`;
  applyTheme(s.settings.theme ?? "System");
  $("#jobs").innerHTML = "";
  applyPro();
  renderForm(); renderHardware(); renderQueue();
  if (!isPro()) await renderQuick();
  if (first && !s.tools.ffmpeg) toast(t("FFmpeg not found — open Settings."), "err");
  if (first && s.settings.checkUpdatesOnStart && state.user?.isAdmin) checkUpdates(true);
}

try { applyTheme(localStorage.getItem("kna-theme") ?? "System"); } catch { /* ignore */ }
await loadI18n();
translatePage();
try { initUserUi(await signIn()); }
catch (e) { toast(t("Cannot reach the KnA server: {0}", e.message), "err"); }
initHome();
load().then(connect).catch(e => toast(t("Cannot reach the KnA server: {0}", e.message), "err"));
