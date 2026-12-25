// "Does KnA suit this server?": the hardware check with its answer in plain words (the desktop's HardwareCheckWindow).
import { $, esc, t, api, post, guard } from "./core.js";

const mark = { Ok: "✓", Warning: "!", Failed: "✕", Skipped: "–" };

export function renderCheck(s) {
  $("#chk-start").hidden = s.running;
  $("#chk-start").textContent = s.verdict ? t("Test again") : t("Start the test");
  $("#chk-stop").hidden = !s.running;
  $("#chk-full").disabled = s.running;
  $("#chk-report").hidden = s.running || !s.hasReport;
  $("#chk-step").textContent = s.running ? `⏳ ${s.step ?? ""}` : s.message ?? "";
  $("#chk-answer").innerHTML = !s.verdict ? "" : `<h3>${esc(s.verdict.title)}</h3>` + s.verdict.points.map(p =>
    `<div class="chk-point ${esc(p.state.toLowerCase())}"><i>${mark[p.state] ?? ""}</i><div><b>${esc(p.title)}</b><p>${esc(p.text)}</p></div></div>`).join("");
  $("#chk-details").hidden = !s.results.length;
  $("#chk-lines").innerHTML = s.results.map(r => `<div>${mark[r.state] ?? ""} ${esc(r.area)}: ${esc(r.name)}${r.detail ? " — " + esc(r.detail) : ""}</div>`).join("");
}

export const openCheck = guard(async () => {
  renderCheck(await api("GET", "api/check"));
  if (!$("#dlg-check").open) $("#dlg-check").showModal();
});

$("#chk-start").onclick = guard(async () => renderCheck(await post("api/check/start", { full: $("#chk-full").checked })));
$("#chk-stop").onclick = guard(async () => { await post("api/check/stop"); });
