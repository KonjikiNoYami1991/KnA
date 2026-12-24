// foobar2000 (point 7, slice 7.F1): the user's own install on the server's machine. KnA never ships foobar2000
// (foobar2000.org/license); it finds it, says plainly when it is missing, and lists what its components add.
// Same features as the desktop's Settings → foobar2000.
import { $, esc, t, api, post, guard, toast } from "./core.js";

export async function loadFoobar2000() {
  show(await api("GET", "api/foobar2000"));
}

/** The presets of foobar2000's converter, importable as music presets (slice 7.F5). */
async function showPresets(found) {
  const box = $("#fb-presets"), list = found ? await api("GET", "api/foobar2000/presets") : [];
  if (!list.length) {
    box.innerHTML = found ? `<p class="muted">${esc(t("No converter presets found: foobar2000 2.26 and newer keep them in files, from the first use of its Converter."))}</p>` : "";
    return;
  }
  box.innerHTML = `<h4>${esc(t("Presets of foobar2000's converter"))}</h4>` + list.map((p, i) =>
    `<label class="check"><input type="checkbox" data-fb-preset="${i}" ${p.problem ? "disabled" : "checked"}><span><b>${esc(p.name)}</b> ${esc(p.problem ?? p.label)}${
      p.notes.map(n => `<br><small class="muted">${esc(n)}</small>`).join("")}</span></label>`).join("")
    + `<div class="row"><button class="btn sm" type="button" id="fb-import">${esc(t("Import as music presets"))}</button></div>`;
  $("#fb-import").onclick = guard(async () => {
    const names = [...box.querySelectorAll("[data-fb-preset]:checked")].map(c => list[c.dataset.fbPreset].name);
    const { added } = await post("api/foobar2000/presets", { names });
    toast(t("{0} presets imported: they are in the Music window, with the destinations.", added), "ok");
  });
}

const sourceName = s => ({
  settings: t("the folder in Settings"), registry: t("the Windows registry"), "default folder": t("the default folder"),
  wine: t("Wine's default prefix (not assumed to work)"), applications: t("the Applications folder"), environment: "KNA_FOOBAR2000",
})[s] ?? s;

function show(s) {
  $("#fb-path").value = s.path ?? "";
  $("#fb-tags").checked = !!s.tags;
  const f = s.found;
  guard(() => showPresets(!!f))();
  if (!f) {
    $("#fb-result").innerHTML = `<p class="warn">${esc(s.path
      ? t("No foobar2000 in that folder (foobar2000.exe, or foobar2000.app on macOS, was not found).")
      : t("foobar2000 was not found in the usual places. Install it from foobar2000.org, or enter the folder of a portable copy."))}</p>`;
    return;
  }
  const rows = [
    [t("Folder"), f.folder],
    [t("Version"), f.version ?? t("unknown")],
    [t("Architecture"), f.architecture + (f.portable ? " · " + t("portable") : "")],
    [t("Profile"), f.profile ?? t("not known on this system")],
    [t("Found in"), sourceName(f.source)],
    ["foo_kna", s.companion ? t("answering (version {0})", s.companion) : s.companionInstalled ? t("installed, starts with foobar2000") : t("not installed yet")],
    [t("Formats its components add"), f.extraFormats.length ? f.extraFormats.join(", ") : t("none beyond FFmpeg's")],
    [t("Your components"), f.userComponents.length ? f.userComponents.join(", ") : t("none")],
    [t("Bundled components"), f.bundled.length ? f.bundled.join(", ") : t("none")],
  ];
  $("#fb-result").innerHTML = `<p class="ok">✓ ${esc(t("foobar2000 found"))}</p><table class="kv">${rows.map(([k, v]) =>
    `<tr><th>${esc(k)}</th><td class="mono">${esc(v)}</td></tr>`).join("")}</table>`
    + (s.companionInstalled && !s.companionOutdated ? "" : s.companionPackage
      ? `<div class="row"><button class="btn sm" type="button" id="fb-install">${esc(s.companionOutdated ? t("Update foo_kna") : t("Install foo_kna"))}</button><small class="muted">${esc(t("foobar2000 must be closed."))}</small></div>`
        + `<p class="muted small">${esc(t("\u201cSend to KnA\u201d in foobar2000's menu opens KnA's desktop app: to have it, install foo_kna from the desktop app instead."))}</p>`
      : `<p class="muted small">${esc(t("foo_kna comes with KnA's Windows and macOS packages; this copy of KnA does not have it."))}</p>`);
  const b = $("#fb-install");
  if (b) b.onclick = guard(async () => { show(await post("api/foobar2000/install")); toast(t("foo_kna installed: it starts with foobar2000."), "ok"); });
}

$("#fb-check").onclick = guard(async () => show(await api("PUT", "api/foobar2000", { path: $("#fb-path").value, tags: $("#fb-tags").checked })));
$("#fb-tags").onchange = guard(async () => { await api("PUT", "api/foobar2000", { path: $("#fb-path").value, tags: $("#fb-tags").checked }); });
