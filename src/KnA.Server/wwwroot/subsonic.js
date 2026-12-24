// Settings → Subsonic libraries (users: their account dialog, "My Subsonic libraries"): accounts of Subsonic / OpenSubsonic servers (Navidrome, gonic, Airsonic-Advanced,
// Ampache, LMS…). Passwords and API keys stay on the KnA server: the browser sends one only when it is typed.
import { $, esc, t, api, post, toast, guard, fillSelect, state } from "./core.js";
import { openExplorer } from "./explorer.js";
import { loadRules } from "./subsonic-rules.js";

let accounts = [];
// The test makes the server contact the address: administrators only.
const canTest = () => !state.user || state.user.isAdmin;
let editing = null; // the account being edited (a new one has no hasSecret)
let hostKey = null;  // SFTP: the server's host key, pinned when the library is saved

/** The SFTP / SMB folder typed (null: a folder of this server). */
function remoteFromForm() {
  const kind = $("#sub-wb-kind").value;
  if (!kind) return null;
  return { kind, host: $("#sub-r-host").value.trim(), port: +$("#sub-r-port").value || 0, user: $("#sub-r-user").value.trim(),
    secret: $("#sub-r-secret").value, share: kind === "Smb" ? $("#sub-r-share").value.trim() : null, folder: $("#sub-r-folder").value.trim(),
    hostKey: kind === "Sftp" ? hostKey : null, key: usesKey() ? $("#sub-r-key").value : "-" };
}

const usesKey = () => $("#sub-wb-kind").value === "Sftp" && $("#sub-r-auth").value === "key";

function showRemote() {
  const kind = $("#sub-wb-kind").value;
  $("#sub-r-auth-field").hidden = kind !== "Sftp";
  $("#sub-r-key-field").hidden = !usesKey();
  $("#sub-r-key-note").textContent = editing?.hasRemoteKey ? t("Saved on the server: leave empty to keep it.") : t("Paste it or choose its file (OpenSSH, PEM or PuTTY). It stays on the KnA server.");
  $("#sub-r-secret-label").textContent = usesKey() ? t("Passphrase of the key (if it has one)") : t("Password");
  $("#sub-folder-row").hidden = !!kind;
  $("#sub-remote").hidden = !kind;
  $("#sub-r-share-field").hidden = kind !== "Smb";
  $("#sub-r-port-field").hidden = kind === "Smb";   // SMB is reached on port 445
  $("#sub-r-folder").placeholder = kind === "Smb" ? "Music/Library" : "/srv/music";
  $("#sub-r-secret-note").textContent = editing?.hasRemoteSecret ? t("Saved on the server: leave empty to keep it.") : "";
  $("#sub-r-forget").hidden = !(kind === "Sftp" && hostKey);
  $("#sub-r-hostkey").textContent = kind === "Sftp" && hostKey ? t("Host key pinned: {0}", hostKey) : kind === "Sftp" ? t("The host key is pinned at the first test.") : "";
}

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
  const r = editing.remote;
  fillSelect($("#sub-wb-kind"), [{ value: "", label: t("A folder of this server (or none)") }, { value: "Sftp", label: "SFTP" }, { value: "Smb", label: "SMB (Windows / Samba share)" }], r?.kind ?? "");
  $("#sub-r-host").value = r?.host ?? ""; $("#sub-r-port").value = r?.port || ""; $("#sub-r-user").value = r?.user ?? "";
  $("#sub-r-secret").value = ""; $("#sub-r-share").value = r?.share ?? ""; $("#sub-r-folder").value = r?.folder ?? "";
  hostKey = r?.hostKey ?? null;
  $("#sub-r-key").value = ""; $("#sub-r-key-file").value = "";
  fillSelect($("#sub-r-auth"), [{ value: "password", label: t("User and password") }, { value: "key", label: t("SSH key") }], editing.hasRemoteKey ? "key" : "password");
  showRemote();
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
    writeFolder: $("#sub-wb-kind").value ? null : $("#sub-folder").value.trim() || null, remote: remoteFromForm() };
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
  loadRules(accounts).catch(() => {});
}

export async function loadSubsonic() {
  accounts = (await api("GET", "api/subsonic")).accounts;
  $("#sub-edit").hidden = true;
  renderList();
  $("#sr-edit").hidden = true;
  await loadRules(accounts);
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
$("#sub-wb-kind").onchange = $("#sub-r-auth").onchange = showRemote;
$("#sub-r-key-file").onchange = async e => { if (e.target.files[0]) $("#sub-r-key").value = await e.target.files[0].text(); e.target.value = ""; };
$("#sub-r-forget").onclick = () => { hostKey = null; showRemote(); };
$("#sub-folder-test").onclick = guard(async () => {
  $("#sub-result").textContent = t("Connecting…");
  const r = await post("api/subsonic/writetest", fromForm());
  if (r.ok && r.hostKey && !hostKey) hostKey = r.hostKey;   // trust on first use; saved with the library
  showRemote();
  $("#sub-result").textContent = (r.ok ? "✓ " : "✕ ") + r.message;
});
