// Settings → Subsonic libraries (users: their account dialog, "My Subsonic libraries"): accounts of Subsonic / OpenSubsonic servers (Navidrome, gonic, Airsonic-Advanced,
// Ampache, LMS…). Passwords and API keys stay on the KnA server: the browser sends one only when it is typed.
import { $, esc, t, api, post, toast, guard, fillSelect, state } from "./core.js";
import { openExplorer } from "./explorer.js";

let accounts = [];
// The test makes the server contact the address: administrators only.
const canTest = () => !state.user || state.user.isAdmin;
let editing = null; // the account being edited (a new one has no hasSecret)

function renderList() {
  $("#sub-list").innerHTML = accounts.map(a => `
    <div class="acc-row" data-id="${esc(a.id)}">
      <b>${esc(a.name || a.url)}</b>
      <span class="chip">${esc(a.auth === "ApiKey" ? t("API key") : a.user)}</span>
      ${a.hasSecret ? "" : `<span class="chip warn">${esc(t("no password saved"))}</span>`}
      <span class="grow"></span>
      ${canTest() ? `<button class="btn ghost sm" type="button" data-sa="test">${esc(t("Test"))}</button>` : ""}
      <button class="btn ghost sm" type="button" data-sa="edit">${esc(t("Edit"))}</button>
      <button class="btn ghost icon sm" type="button" data-sa="delete" title="${esc(t("Remove"))}"><svg><use href="#i-trash"/></svg></button>
      ${a.name ? `<span class="note">${esc(a.url)}</span>` : ""}
      <span class="note" data-result></span>
    </div>`).join("") || `<p class="muted small">${esc(t("No library yet."))}</p>`;
}

// crypto.randomUUID needs a secure context: plain HTTP on the local network has none.
const newId = () => Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2, "0")).join("");

function showAuth() {
  const key = $("#sub-auth").value === "ApiKey";
  $("#sub-user-field").hidden = key;
  $("#sub-secret-label").textContent = key ? t("API key") : t("Password");
  $("#sub-secret-note").textContent = editing?.hasSecret ? t("Saved on the server: leave empty to keep it.") : "";
}

function edit(a) {
  editing = a ?? { id: newId(), name: "", url: "", user: "", auth: "Password", writeFolder: null };
  $("#sub-name").value = editing.name;
  $("#sub-folder").value = editing.writeFolder ?? "";
  $("#sub-url").value = editing.url;
  $("#sub-user").value = editing.user;
  $("#sub-secret").value = "";
  fillSelect($("#sub-auth"), [{ value: "Password", label: t("User and password") }, { value: "ApiKey", label: t("API key (OpenSubsonic)") }], editing.auth);
  $("#sub-test").hidden = !canTest();
  $("#sub-result").textContent = canTest() ? "" : t("Only an administrator can test the connection from the server.");
  $("#sub-edit").hidden = false;
  showAuth();
}

/** The account as typed in the form (the secret only when typed). */
function fromForm() {
  const auth = $("#sub-auth").value;
  return { id: editing.id, name: $("#sub-name").value.trim(), url: $("#sub-url").value.trim(),
    user: auth === "ApiKey" ? "" : $("#sub-user").value.trim(), auth, secret: $("#sub-secret").value,
    writeFolder: $("#sub-folder").value.trim() || null };
}

/** The test result said plainly: what the server is, how KnA signed in, what it supports. */
function describe(r) {
  const ext = r.extensions?.length ? `<br>${esc(t("Extensions"))}: ${r.extensions.map(e => esc(`${e.name} v${e.versions.join(",")}`)).join(", ")}` : "";
  const auth = r.authUsed ? `<br>${esc(t("Signed in with"))}: ${esc({ token: t("token + salt (the password is never sent)"), hex: t("hex-encoded password"), apikey: t("API key") }[r.authUsed] ?? r.authUsed)}` : "";
  const notes = r.notes.map(n => `<br>⚠ ${esc(n)}`).join("");
  return `${r.ok ? "✓" : "✕"} ${esc(r.message)}${auth}${notes}${ext}`;
}

async function save(list) {
  const r = await api("PUT", "api/subsonic", { accounts: list });
  accounts = r.accounts;
  renderList();
}

export async function loadSubsonic() {
  accounts = (await api("GET", "api/subsonic")).accounts;
  $("#sub-edit").hidden = true;
  renderList();
  // administrators: which servers users' own libraries may be read from (accounts switched off: nobody else)
  const admin = !!state.user?.isAdmin;
  $("#sub-allowed-field").hidden = !admin;
  if (admin) $("#sub-allowed").value = ((await api("GET", "api/subsonic/allowed")).hosts ?? []).join("\n");
}

$("#sub-allowed").addEventListener("change", guard(async () => {
  const hosts = $("#sub-allowed").value.split("\n").map(h => h.trim()).filter(Boolean);
  $("#sub-allowed").value = (await api("PUT", "api/subsonic/allowed", { hosts })).hosts.join("\n");
  toast(t("Saved"), "ok");
}));

$("#sub-add").onclick = () => edit(null);
// In the account dialog (a form) Enter would close it: it saves the library instead.
$("#sub-edit").addEventListener("keydown", e => { if (e.key === "Enter" && e.target.tagName === "INPUT") { e.preventDefault(); $("#sub-save").click(); } });
$("#sub-auth").onchange = showAuth;
$("#sub-cancel").onclick = () => { $("#sub-edit").hidden = true; };
$("#sub-test").onclick = guard(async () => {
  $("#sub-result").textContent = t("Connecting…");
  $("#sub-result").innerHTML = describe(await post("api/subsonic/test", fromForm()));
});
$("#sub-save").onclick = guard(async () => {
  const a = fromForm();
  if (!a.url) { toast(t("Enter the address of the Subsonic server."), "err"); return; }
  const others = accounts.filter(x => x.id !== a.id);
  const i = accounts.findIndex(x => x.id === a.id);
  const list = [...others];
  list.splice(i < 0 ? list.length : i, 0, a);
  await save(list);
  $("#sub-edit").hidden = true;
  toast(t("Saved"), "ok");
});
$("#sub-list").onclick = guard(async e => {
  const action = e.target.closest("[data-sa]")?.dataset.sa; if (!action) return;
  const row = e.target.closest("[data-id]");
  const a = accounts.find(x => x.id === row.dataset.id);
  if (action === "edit") edit(a);
  if (action === "delete" && confirm(t("Remove the library {0} from KnA? Nothing changes on the server.", a.name || a.url)))
    await save(accounts.filter(x => x.id !== a.id));
  if (action === "test") {
    const out = row.querySelector("[data-result]");
    out.textContent = t("Connecting…");
    out.innerHTML = describe(await post("api/subsonic/test", a));
  }
});

$("#sub-folder-pick").onclick = guard(async () => {
  const picked = await openExplorer({ mode: "pick", pick: "folder", title: t("Music folder, to write results back"), label: t("Choose this folder"), needWritable: true });
  if (picked?.[0]) $("#sub-folder").value = picked[0];
});
$("#sub-folder-test").onclick = guard(async () => {
  const r = await post("api/subsonic/writetest", { folder: $("#sub-folder").value.trim() });
  $("#sub-result").textContent = (r.ok ? "✓ " : "✕ ") + r.message;
});
