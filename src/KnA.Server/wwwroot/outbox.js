// The outbox: results of the desktop apps in client mode waiting on the server until their app takes them home.
// Administrators set how long and how much it keeps (Settings → Outbox); everybody sees their own (account dialog).
import { $, esc, state, t, api, toast, guard, fmtSize } from "./core.js";

const when = d => d ? new Date(d).toLocaleString() : "";

/** The policy in one sentence. */
export function outboxPolicy(o) {
  return (o.days > 0 ? t("Results wait on the server up to {0} days for their desktop app", o.days) : t("Results wait on the server until their desktop app takes them"))
    + (o.quotaGb > 0 ? t(", up to {0} GB per account (the oldest go first)", o.quotaGb) : "") + ".";
}

/** Renders the outbox into <paramref name="box"/>; <paramref name="all"/>: with the owners (administrators). */
export async function renderOutbox(box, all = false) {
  const o = await api("GET", "api/outbox");
  const items = o.items.map(i => `
    <div class="acc-row" data-id="${esc(i.id)}">
      <b>${esc(i.name)}</b>
      ${all && i.ownerName ? `<span class="chip owner">👤 ${esc(i.ownerName)}</span>` : ""}
      <span class="chip">${i.uploaded ? esc(fmtSize(i.bytes)) : esc(t("in a shared folder"))}</span>
      ${i.until ? `<span class="chip">${esc(t("kept until {0}", when(i.until)))}</span>` : ""}
      <span class="grow"></span>
      <button class="btn ghost icon sm" type="button" data-oa="delete" title="${esc(t("Delete: its desktop app will not get it"))}"><svg><use href="#i-trash"/></svg></button>
      <span class="note">${esc(t("Finished {0}", when(i.finished)))}${i.output ? " · " + esc(i.output) : ""}</span>
    </div>`).join("");
  const expired = o.expired.map(e => `<li>${esc(e.name)} — ${esc(t(e.reason, e.limit))} (${esc(when(e.at))})</li>`).join("");
  box.innerHTML = `
    <p class="muted small">${esc(outboxPolicy(o))} ${esc(t("Waiting now: {0} ({1}).", o.items.length, fmtSize(o.usedBytes)))}</p>
    <div class="acc-list">${items || `<p class="muted small">${esc(t("No results waiting for a desktop app."))}</p>`}</div>
    ${expired ? `<p class="muted small">${esc(t("Deleted before their desktop app came (it is told at its next connection):"))}</p><ul class="muted small">${expired}</ul>` : ""}`;
  box.onclick = guard(async e => {
    if (e.target.closest("[data-oa]")?.dataset.oa !== "delete") return;
    const id = e.target.closest("[data-id]").dataset.id;
    if (!confirm(t("Delete this result? Its desktop app will not get it."))) return;
    await api("DELETE", `api/outbox/${id}`);
    toast(t("Deleted"), "ok");
    await renderOutbox(box, all);
  });
  return o;
}
