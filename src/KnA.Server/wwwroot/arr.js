// Settings → Radarr, Sonarr, Lidarr (point 8.2): the apps, their rules, the webhook, a dry run on the library.
// Same features as the desktop's ArrPanel; a rule's conditions come from ArrForm, one description for both.
import { $, esc, t, api, post, guard, toast } from "./core.js";

let view = { instances: [], kinds: {} };
const PORTS = { Radarr: 7878, Sonarr: 8989, Lidarr: 8686 };
const newId = n => Array.from(crypto.getRandomValues(new Uint8Array(n)), b => b.toString(16).padStart(2, "0")).join("");
const when = s => s ? new Date(s).toLocaleString() : "";
const gb = n => n >= 1e9 ? (n / 1e9).toFixed(1) + " GB" : (n / 1e6).toFixed(0) + " MB";
const of = id => view.instances.find(x => x.instance.id === id);
const options = (list, value) => list.map(o => `<option value="${esc(o.value)}" ${String(value).toLowerCase() === o.value.toLowerCase() ? "selected" : ""}>${esc(o.label)}</option>`).join("");
const button = (action, label, cls = "ghost") => `<button class="btn ${cls} sm" type="button" data-aa="${action}">${esc(label)}</button>`;

export async function loadArr() { show(await api("GET", "api/arr")); }

function show(v) {
  view = v;
  $("#arr-list").innerHTML = v.instances.map(card).join("") || `<p class="muted small">${esc(t("No app yet."))}</p>`;
}

/** What a rule asks, in one line. */
function summary(r, kind) {
  const k = view.kinds[kind];
  const asked = k.fields.map(f => {
    const v = r[f.key];
    if (v == null || v === 0 || v === false || v === "Any" || (Array.isArray(v) && !v.length)) return null;
    return f.label + ": " + (Array.isArray(v) ? v.join(", ") : f.options?.find(o => o.value.toLowerCase() === String(v).toLowerCase())?.label ?? v);
  }).filter(Boolean).join(" · ") || t("everything");
  return asked + " → " + (r.action === "Leave" ? t("left as it is") : (k.targets.find(o => o.value === (r.target ?? ""))?.label ?? "?")
    + (r.files === "Replace" ? "" : " · " + k.files.find(o => o.value === r.files).label));
}

function card({ instance: i, display, state, pending, hasKey }) {
  const said = !hasKey ? t("No API key.") : state?.lastMessage ? `${state.lastFailed ? "✕ " : ""}${state.lastMessage} · ${when(state.lastCheck)}`
    : i.rules.some(r => r.enabled) ? t("Not looked at yet.") : t("No rule is on: nothing is converted.");
  return `<div class="card arr" data-arr="${esc(i.id)}">
    <div class="row"><b>${esc(display)}</b><span class="chip">${esc(i.kind)}</span><span class="chip ${i.enabled ? "ok" : ""}">${esc(i.enabled ? t("on") : t("off"))}</span><span class="grow"></span>
      ${button("test", t("Test"))}${button("check", t("Check now"))}${button("edit", t("Edit"))}${button("delete", t("Remove"))}</div>
    <p class="note">${esc(said)}</p>
    ${pending.map(p => `<div class="row small" data-pending="${esc(p.id)}"><span>${esc(p.title)}: ${esc(
      p.stage === "Held" ? t("converted with a warning, the original is still there: {0}", p.message ?? "") : p.stage === "Telling" ? t("in place, {0} is being told", display) : t("being converted"))}</span>
      ${p.stage === "Held" ? button("held-replace", t("Replace anyway")) + button("held-drop", t("Keep the original")) : ""}</div>`).join("")}
    <h4>${esc(t("Rules"))}</h4>
    <p class="muted small">${esc(t("The first one that is on and matches decides; when none does, nothing happens."))}</p>
    ${i.rules.map((r, n) => `<div class="row arr-rule" data-rule="${n}">
      <label class="check"><input type="checkbox" data-aa="toggle" ${r.enabled ? "checked" : ""}><span><b>${esc(r.name || t("Untitled rule"))}</b><br><small class="muted">${esc(summary(r, i.kind))}</small></span></label>
      <span class="grow"></span>${button("up", "↑")}${button("down", "↓")}${button("rule", t("Edit"))}${button("drop", t("Remove"))}</div>`).join("")}
    <div class="row">${button("propose", t("Propose rules"), "")}${button("newrule", t("Add rule…"))}${button("dryrun", t("Try on the library"))}${button("apply", t("Convert the library…"))}
      ${button("hook", t("Webhook…"))}${button("log", t("Log"))}</div>
    <div class="small" data-out></div>
  </div>`;
}

const save = async instance => show(await api("PUT", "api/arr", { instance }));
const saveRules = (i, rules) => save({ ...i, rules });

// ---- the app itself

function editInstance(i) {
  const known = !!i;
  i ??= { id: newId(6), kind: "Radarr", name: "", url: "", enabled: true, paths: [], rules: [] };
  const box = $("#arr-edit");
  box.innerHTML = `<div class="grid2">
    <label class="field"><span>${esc(t("App"))}</span><select id="arr-kind" ${known ? "disabled" : ""}>${Object.keys(PORTS).map(k => `<option ${k === i.kind ? "selected" : ""}>${k}</option>`).join("")}</select></label>
    <label class="field"><span>${esc(t("Name"))}</span><input id="arr-name" value="${esc(i.name)}"></label>
    <label class="field"><span>${esc(t("Address"))}</span><input id="arr-url" class="mono" value="${esc(i.url)}"></label>
    <label class="field"><span>${esc(t("API key"))}</span><input id="arr-key" type="password" autocomplete="off" placeholder="${esc(known ? t("unchanged") : "")}">
      <small class="muted">${esc(t("In the app: Settings → General → Security. It stays on this server."))}</small></label></div>
    <label class="field"><span>${esc(t("Folders"))}</span><textarea id="arr-paths" class="mono" rows="2">${esc(i.paths.map(p => `${p.remote} = ${p.local}`).join("\n"))}</textarea>
      <small class="muted">${esc(t("Usually empty: KnA finds by itself where the app's folders are. Otherwise one per line: folder in the app = the same folder in KnA."))}</small></label>
    <label class="check"><input type="checkbox" id="arr-on" ${i.enabled ? "checked" : ""}><span>${esc(t("Follow this app"))}</span></label>
    <p class="note" id="arr-said"></p>
    <div class="row"><button class="btn primary sm" type="button" id="arr-ok">${esc(t("Save and test"))}</button><button class="btn ghost sm" type="button" id="arr-no">${esc(t("Cancel"))}</button></div>`;
  box.hidden = false;
  const hint = () => { $("#arr-url").placeholder = `http://192.168.1.10:${PORTS[$("#arr-kind").value]}`; };
  hint(); $("#arr-kind").onchange = hint;
  $("#arr-no").onclick = () => { box.hidden = true; };
  $("#arr-ok").onclick = guard(async () => {
    const paths = $("#arr-paths").value.split("\n").map(l => l.split("=").map(x => x.trim())).filter(l => l.length === 2 && l[0] && l[1]).map(([remote, local]) => ({ remote, local }));
    try {
      await save({ ...i, kind: $("#arr-kind").value, name: $("#arr-name").value.trim(), url: $("#arr-url").value.trim(), apiKey: $("#arr-key").value.trim() || null, enabled: $("#arr-on").checked, paths });
    } catch (e) { $("#arr-said").textContent = "✕ " + e.message; return; }
    box.hidden = true;
    await test(i.id);
    if (!known) await propose(i.id);
  });
  box.scrollIntoView({ block: "nearest" });
}

const out = id => $(`[data-arr="${CSS.escape(id)}"] [data-out]`);

async function test(id) {
  out(id).textContent = t("Connecting…");
  try {
    const r = await post(`api/arr/${id}/test`, {});
    await loadArr();
    out(id).innerHTML = `✓ ${esc(of(id).instance.kind)} ${esc(r.version)} · ` + (r.looked === 0 ? esc(t("its library has no files yet"))
      : r.seen === r.looked ? esc(t("KnA sees its files")) : `<span class="warn">${esc(t("KnA does not see {0}: share its folder with KnA, or write it under Folders.", r.missing))}</span>`);
  } catch (e) { out(id).textContent = "✕ " + e.message; }
}

async function propose(id) {
  const { instance: i } = of(id);
  const box = out(id), before = box.innerHTML;
  box.insertAdjacentHTML("beforeend", `<p>${esc(t("Reading the library…"))}</p>`);
  let list;
  try { list = await post(`api/arr/${id}/propose`, {}); }
  catch (e) { box.textContent = "✕ " + e.message; return; }
  list = list.filter(p => !i.rules.some(r => r.name === p.rule.name));
  box.innerHTML = before + (list.length ? `<h4>${esc(t("Proposed rules"))}</h4>` + list.map((p, n) =>
    `<div><label class="check"><input type="checkbox" data-prop="${n}" checked><span><b>${esc(p.rule.name)}</b> <span class="muted">${esc(p.about)}</span><br><small class="muted">${esc(summary(p.rule, i.kind))}</small></span></label></div>`).join("")
    + `<div class="row"><button class="btn primary sm" type="button" data-use="on">${esc(t("Add and turn on"))}</button><button class="btn ghost sm" type="button" data-use="off">${esc(t("Add, turned off"))}</button></div>`
    : `<p>${esc(t("The proposed rules are there already."))}</p>`);
  box.querySelectorAll("[data-use]").forEach(b => b.onclick = guard(async () => {
    const chosen = [...box.querySelectorAll("[data-prop]:checked")].map(c => ({ ...list[c.dataset.prop].rule, enabled: b.dataset.use === "on" }));
    await saveRules(i, [...i.rules, ...chosen]);
    toast(t("Saved"), "ok");
  }));
}

// ---- a rule

function editRule(id, at) {
  const { instance: i } = of(id), k = view.kinds[i.kind];
  const r = i.rules[at] ?? { id: newId(16), name: "", enabled: false, action: "Convert", target: k.targets[0]?.value ?? null, files: "Replace", outputFolder: null, first: false };
  const field = f => {
    const v = r[f.key];
    const input = f.type === "choice" ? `<select data-f="${f.key}">${options(f.options, v ?? f.options[0].value)}</select>`
      : `<input data-f="${f.key}" ${f.type === "number" ? 'type="number" step="any"' : ""} value="${esc(Array.isArray(v) ? v.join(", ") : v || (f.key === "minFormatScore" && v === 0) ? (Array.isArray(v) ? v.join(", ") : v) : "")}" placeholder="${esc(f.hint ?? t("Any"))}">`;
    return `<label class="field"><span>${esc(f.label)}</span>${input}</label>`;
  };
  const box = $("#arr-edit");
  box.innerHTML = `<label class="field"><span>${esc(t("Name"))}</span><input id="ar-name" value="${esc(r.name)}"></label>
    <h4>${esc(t("When all of these hold"))}</h4><div class="grid2">${k.fields.map(field).join("")}</div>
    <h4>${esc(t("Then"))}</h4><div class="grid2">
    <label class="field"><span>${esc(t("What to do"))}</span><select id="ar-action">${options([{ value: "Convert", label: t("Convert") }, { value: "Leave", label: t("Leave it as it is") }], r.action)}</select></label>
    <label class="field" data-conv><span>${esc(t("With"))}</span><select id="ar-target">${options(k.targets, r.target ?? "")}</select></label>
    <label class="field" data-conv><span>${esc(t("The converted file"))}</span><select id="ar-files">${options(k.files, r.files)}</select></label>
    <label class="field" data-conv data-else><span>${esc(t("Output folder"))}</span><input id="ar-folder" class="mono" value="${esc(r.outputFolder ?? "")}"></label></div>
    <label class="check" data-conv><input type="checkbox" id="ar-first" ${r.first ? "checked" : ""}><span>${esc(t("Before the jobs already waiting"))}</span></label>
    <label class="check"><input type="checkbox" id="ar-on" ${r.enabled ? "checked" : ""}><span>${esc(t("Rule on"))}</span></label>
    <p class="note" id="ar-said"></p>
    <div class="row"><button class="btn primary sm" type="button" id="ar-ok">${esc(t("Save"))}</button><button class="btn ghost sm" type="button" id="ar-no">${esc(t("Cancel"))}</button></div>`;
  box.hidden = false;
  const fit = () => {
    box.querySelectorAll("[data-conv]").forEach(e => { e.hidden = $("#ar-action").value === "Leave"; });
    if ($("#ar-files").value !== "Elsewhere") box.querySelector("[data-else]").hidden = true;
  };
  $("#ar-action").onchange = $("#ar-files").onchange = fit; fit();
  $("#ar-no").onclick = () => { box.hidden = true; };
  $("#ar-ok").onclick = guard(async () => {
    const rule = { ...r, name: $("#ar-name").value.trim(), enabled: $("#ar-on").checked, action: $("#ar-action").value, target: $("#ar-target").value || null,
      files: $("#ar-files").value, outputFolder: $("#ar-folder").value.trim() || null, first: $("#ar-first").checked };
    for (const f of k.fields) {
      const v = box.querySelector(`[data-f="${f.key}"]`).value.trim();
      rule[f.key] = f.type === "list" ? v.split(",").map(x => x.trim()).filter(Boolean)
        : f.type === "number" ? (v === "" ? (f.key === "minFormatScore" ? null : 0) : +v)
        : v === "True" ? true : v === "False" ? false : /^\d+$/.test(v) ? +v : v;
    }
    const rules = [...i.rules];
    rules.splice(at >= 0 ? at : rules.length, at >= 0 ? 1 : 0, rule);
    try { await saveRules(i, rules); } catch (e) { $("#ar-said").textContent = "✕ " + e.message; return; }
    box.hidden = true;
  });
  box.scrollIntoView({ block: "nearest" });
}

// ---- actions

$("#arr-add").onclick = () => editInstance(null);
$("#arr-edit").addEventListener("keydown", e => { if (e.key === "Enter" && e.target.tagName === "INPUT") e.preventDefault(); });
$("#arr-list").onclick = guard(async e => {
  const b = e.target.closest("[data-aa]"); if (!b) return;
  const id = b.closest("[data-arr]").dataset.arr, x = of(id), i = x.instance, action = b.dataset.aa;
  const at = +(b.closest("[data-rule]")?.dataset.rule ?? -1);
  const rules = [...i.rules];
  const move = d => { const [r] = rules.splice(at, 1); rules.splice(Math.max(0, at + d), 0, r); return saveRules(i, rules); };
  if (action === "edit") editInstance(i);
  else if (action === "test") await test(id);
  else if (action === "check") { out(id).textContent = t("Connecting…"); show(await post(`api/arr/${id}/check`, {})); }
  else if (action === "delete") { if (confirm(t("Remove {0} from KnA? Files already converted stay.", x.display))) show(await api("DELETE", `api/arr/${id}`)); }
  else if (action === "toggle") { rules[at] = { ...rules[at], enabled: b.checked }; try { await saveRules(i, rules); } catch (err) { show(view); throw err; } }
  else if (action === "up") await move(-1);
  else if (action === "down") await move(1);
  else if (action === "drop") { rules.splice(at, 1); await saveRules(i, rules); }
  else if (action === "rule") editRule(id, at);
  else if (action === "newrule") editRule(id, -1);
  else if (action === "propose") { out(id).innerHTML = ""; await propose(id); }
  else if (action === "log") out(id).innerHTML = `<pre class="note mono small">${esc((x.state?.log ?? []).join("\n") || t("Nothing yet."))}</pre>`;
  else if (action === "dryrun") {
    out(id).textContent = t("Reading the library…");
    try {
      const r = await post(`api/arr/${id}/dryrun`, {});
      out(id).innerHTML = `<p>${esc(t("In the library: {0}. What each rule here would do if it were on (nothing is changed now):", r.total))}</p>`
        + r.rules.map(g => `<p>• <b>${esc(g.rule)}</b>: ${g.count} (${gb(g.size)})</p>`).join("")
        + `<details><summary>${esc(t("Details"))}</summary>${r.items.map(l => `<div>${l.convert ? "→" : "·"} ${esc(l.title)} <span class="muted">${gb(l.size)} · ${esc((l.rule ? l.rule + ": " : "") + l.why)}</span></div>`).join("")}</details>`;
    } catch (err) { out(id).textContent = "✕ " + err.message; }
  }
  else if (action === "apply") {
    out(id).innerHTML = `<div class="row"><span>${esc(t("Convert files already in the library, by the rules that are on, the largest first. At most:"))}</span>
      <input type="number" min="1" max="500" value="25" style="width:6em"><button class="btn sm" type="button">${esc(t("Start"))}</button></div>`;
    out(id).querySelector("button").onclick = guard(async () => {
      const max = +out(id).querySelector("input").value || 25;
      out(id).textContent = t("Reading the library…");
      try { const r = await post(`api/arr/${id}/apply`, { max }); await loadArr(); out(id).textContent = t("{0} queued", r.queued); }
      catch (err) { out(id).textContent = "✕ " + err.message; }
    });
  }
  else if (action === "hook") {
    const base = location.origin + location.pathname.replace(/\/[^/]*$/, "");
    out(id).innerHTML = `<p class="muted">${esc(t("With the webhook KnA reacts at once; without it, it looks every 10 minutes."))}</p>
      <label class="field"><span>${esc(t("KnA's address, as {0} reaches it", i.kind))}</span><div class="row"><input class="mono grow" id="arr-base" value="${esc(base)}"><button class="btn sm" type="button" data-do="connect">${esc(t("Add it to {0}", i.kind))}</button></div></label>
      <label class="field"><span>${esc(t("Or paste this in {0}: Settings → Connect → Webhook (method POST)", i.kind))}</span><div class="row"><input class="mono grow" readonly id="arr-hook"><button class="btn ghost sm" type="button" data-do="copy">${esc(t("Copy"))}</button></div></label>`;
    const fill = () => { $("#arr-hook").value = $("#arr-base").value.replace(/\/+$/, "") + x.hook; };
    fill(); $("#arr-base").oninput = fill;
    out(id).querySelector('[data-do="copy"]').onclick = async () => { $("#arr-hook").select(); try { await navigator.clipboard.writeText($("#arr-hook").value); toast(t("Copied"), "ok"); } catch { /* selected: Ctrl+C */ } };
    out(id).querySelector('[data-do="connect"]').onclick = guard(async () => { await post(`api/arr/${id}/connect`, { address: $("#arr-base").value }); toast(t("{0} now calls KnA at every import.", i.kind), "ok"); });
  }
  else if (action.startsWith("held-")) show(await post(`api/arr/held/${b.closest("[data-pending]").dataset.pending}`, { replace: action === "held-replace" }));
});
