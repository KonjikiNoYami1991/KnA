// "Does KnA suit this server?": the hardware check with its answer in plain words (the desktop's HardwareCheckWindow).
// Before the test, what it looks at; while it runs, the same tiles filled in; then the answer, the causes and every test.
import { $, esc, t, api, post, guard } from "./core.js";

const mark = { Ok: "✓", Warning: "!", Failed: "✕", Skipped: "–" };
const icon = { Programs: "gear", Hardware: "chip", Convert: "film", Speed: "clock", Hdr: "sun", Filters: "wand", Sources: "phone", Flows: "play", Health: "pulse" };
const open = new Set();   // areas the person opened: the list is built again at every result
let last = null, since = 0;

const time = s => {
  s = Math.floor(s);
  const mm = Math.floor(s / 60) % 60, ss = String(s % 60).padStart(2, "0");
  return s >= 3600 ? `${Math.floor(s / 3600)}:${String(mm).padStart(2, "0")}:${ss}` : `${mm}:${ss}`;
};
const badge = state => state ? `<i class="chk-badge ${esc(state.toLowerCase())}">${mark[state] ?? ""}</i>` : "";
const symbol = topic => `<span class="chk-icon"><svg><use href="#i-${icon[topic] ?? "check"}"/></svg></span>`;
const bad = state => state === "Failed" || state === "Warning";
const card = (topic, title, text, state, muted) =>
  `<div class="chk-card ${bad(state) ? esc(state.toLowerCase()) : ""}">${symbol(topic)}<div><b>${esc(title)}</b><p class="${muted ? "muted" : ""}">${esc(text)}</p></div>${badge(state)}</div>`;

function hero(s) {
  const n = k => s.groups.reduce((sum, g) => sum + g[k], 0);
  const chip = (count, state, text) => count ? `<span class="chk-chip ${state}">${mark[state[0].toUpperCase() + state.slice(1)]} ${esc(t(text, count))}</span>` : "";
  const state = { Yes: "Ok", Partly: "Warning", No: "Failed" }[s.verdict.answer];
  return `<div class="chk-hero ${state.toLowerCase()}">${badge(state)}<div><h3>${esc(s.verdict.title)}</h3><p>${chip(n("passed"), "ok", "{0} passed")}${chip(n("warnings"), "warning", "{0} to look at")}${chip(n("failed"), "failed", "{0} did not work")}${chip(n("skipped"), "skipped", "{0} skipped")}${s.elapsed > 0 ? `<span class="muted small">${esc(t("in {0}", time(s.elapsed)))}</span>` : ""}</p></div></div>`;
}

// The cards and the processor side by side: what works with one and not with the other.
const canMark = { Yes: "✓", No: "✕", Failed: "!", NotTried: "?" };
const comparison = c => !c ? "" : `<div class="chk-card">${symbol("Hardware")}<div><b>${esc(t("Component by component"))}</b>
  <div class="chk-scroll"><table class="chk-parts"><thead><tr><td></td>${c.components.map(x => `<th scope="col">${esc(x.name)}${x.encoder ? `<small>${esc(x.encoder)}</small>` : ""}</th>`).join("")}</tr></thead><tbody>${
    c.rows.map(r => `<tr><th scope="row">${esc(r.title)}</th>${r.cells.map(x => `<td class="${esc(x.can.toLowerCase())}"><i>${canMark[x.can] ?? ""}</i> ${esc(x.text)}</td>`).join("")}</tr>`).join("")}</tbody></table></div>${
    c.notes.length ? `<ul>${c.notes.map(n => `<li>${esc(n)}</li>`).join("")}</ul>` : ""}
  <p class="muted small">${esc(t("no: it is not made for it. Test failed: it should do it, and something went wrong. Not tried: this test did not get to it."))}</p></div></div>`;

// How fast each encoder is: one bar each, longer = faster, with a film's times beside it.
function speeds(v) {
  const max = Math.max(...v.speeds.map(x => x.fps));
  return `<div class="chk-card">${symbol("Speed")}<div><b>${esc(t("How long a film takes"))}</b>
    <table class="chk-speeds"><thead><tr><td></td><th>${esc(t("Speed in Full HD"))}</th><th>Full HD</th><th>4K</th></tr></thead><tbody>${v.speeds.map(x =>
      `<tr><th>${esc(x.name)}</th><td><div><span class="bar" style="width:${Math.max(1, 80 * x.fps / max)}%"></span><small>${Math.round(x.fps)} fps</small></div></td><td><b>${esc(x.fullHd)}</b></td><td><b>${esc(x.uhd)}</b></td></tr>`).join("")}</tbody></table>
    <p class="muted small">${esc(t("Times of a two-hour film."))} ${v.speeds.some(x => x.uhd.startsWith("≈")) ? esc(t("≈: 4K worked out from Full HD, not measured: it would have kept this device busy for minutes.")) + " " : ""}${esc(t("An estimate from a short test video; a real film can take more or less."))}</p></div></div>`;
}

// The three presets this test has just fitted to the computer.
const profiles = list => !list?.length ? "" : `<div class="chk-card chk-profiles">${symbol("Filters")}<div><b>${esc(t("Quality profiles for this computer"))}</b>${
  list.map(p => `<p>${esc(p.name)}<br><span class="muted">${esc(p.text)}</span></p>`).join("")}
  <p class="muted small">${esc(t("They are in the preset list, ready to use. Times and quality are estimates from short clips made by KnA: a real film can behave differently."))}</p></div></div>`;

const causes = list => !list.length ? "" : `<h4>${esc(t("What did not work, and why"))}</h4>` + list.map(c =>
  `<div class="chk-card ${esc(c.state.toLowerCase())}">${badge(c.state)}<div><b>${esc(c.title)}</b>${c.advice ? `<p>${esc(c.advice)}</p>` : ""}${
    c.tests.length > 1 || c.tests[0] !== c.title ? `<ul class="muted">${c.tests.map(x => `<li>${esc(x)}</li>`).join("")}</ul>` : ""}${
    c.detail ? `<code>${esc(c.detail)}</code>` : ""}</div>${c.tests.length > 1 ? `<span class="muted small">${esc(t("{0} tests", c.tests.length))}</span>` : ""}</div>`).join("");

function groups(s) {
  const only = $("#chk-bad").checked;
  return s.groups.filter(g => !only || g.failed + g.warnings).map(g => {
    const tried = g.passed + g.warnings + g.failed;
    return `<details data-area="${esc(g.area)}" ${open.has(g.area) ? "open" : ""}><summary>${badge(g.state)}<b>${esc(g.area)}</b><span class="muted small">${tried ? `${g.passed}/${tried}` : esc(t("{0} skipped", g.skipped))}${g.seconds >= 0.5 ? ` · ${time(g.seconds)}` : ""}</span></summary>${
      s.results.filter(r => r.area === g.area && (!only || bad(r.state))).map(r =>
        `<div class="chk-line"><i class="${esc(r.state.toLowerCase())}">${mark[r.state] ?? ""}</i><div>${esc(r.name)}${r.detail ? `<p class="muted">${esc(r.detail)}</p>` : ""}</div><span class="muted small">${r.seconds >= 0.05 ? `${r.seconds.toFixed(1)} s` : ""}</span></div>`).join("")}</details>`;
  }).join("") || `<p class="muted small">${esc(t("Everything went well."))}</p>`;
}

export function renderCheck(s) {
  last = s;
  since = Date.now() - s.elapsed * 1000;
  $("#chk-start").hidden = $("#chk-full").parentElement.hidden = s.running;
  $("#chk-start").textContent = s.verdict ? t("Test again") : t("Start the test");
  $("#chk-stop").hidden = $("#chk-progress").hidden = !s.running;
  $("#chk-report").hidden = s.running || !s.hasReport;
  $("#chk-message").textContent = s.message ?? "";
  if (s.running) {
    $("#chk-stage").textContent = s.stages ? t("Part {0} of {1}: {2}", s.stage, s.stages, s.stageName ?? "") : s.stageName ?? t("Starting…");
    $("#chk-time").textContent = time(s.elapsed);
    $("#chk-step").textContent = s.step ?? "";
    if (s.stages) $("#chk-bar").value = (s.stage - 0.5) / s.stages; else $("#chk-bar").removeAttribute("value");
  }
  const v = s.verdict;
  $("#chk-answer").innerHTML = (v
    ? hero(s) + comparison(s.comparison) + (v.speeds.length ? speeds(v) : "") + profiles(s.profiles) + `<div class="chk-grid">${v.points.filter(p => p.topic !== "Speed" || !v.speeds.length).map(p => card(p.topic, p.title, p.text, p.state)).join("")}</div>`
    : `<div class="chk-grid">${s.tiles.map(x => card(x.topic, x.title, x.tried ? t("{0} of {1} tests passed", x.passed, x.tried) : x.what, x.state, true)).join("")}</div>`) + causes(s.causes);
  $("#chk-details").hidden = !s.results.length;
  $("#chk-lines").innerHTML = groups(s);
}

setInterval(() => { if (last?.running && $("#dlg-check").open) $("#chk-time").textContent = time((Date.now() - since) / 1000); }, 1000);

export const openCheck = guard(async () => {
  renderCheck(await api("GET", "api/check"));
  if (!$("#dlg-check").open) $("#dlg-check").showModal();
});

$("#chk-start").onclick = guard(async () => { open.clear(); renderCheck(await post("api/check/start", { full: $("#chk-full").checked })); });
$("#chk-stop").onclick = guard(async () => { await post("api/check/stop"); });
$("#chk-bad").onchange = () => { if (last) $("#chk-lines").innerHTML = groups(last); };
$("#chk-lines").addEventListener("toggle", e => { const a = e.target.dataset.area; if (a) e.target.open ? open.add(a) : open.delete(a); }, true);
