// Compares the props the original server components passed to their client components (from the RSC flight
// payload) with the rewrite's /api/__pages/<page> props.
// Usage: node cmp-pages.mjs "/sales?mode=B2C" "/ledger?customerId=..." ...
import fs from "fs";
import path from "path";
const dir = path.dirname(new URL(import.meta.url).pathname).replace(/^\/([A-Za-z]:)/, "$1");
const cookie = k => fs.readFileSync(fs.readdirSync(dir).filter(f => f.startsWith(`cookie-${k}-`)).map(f => path.join(dir, f))[0], "utf8");
const pageModules = {
  "/sales": 72150, "/purchases": 78256, "/expenses": 98628, "/customers": 74922, "/vendors": 7202, "/vehicles": 89406, "/employees": 12982,
  "/ledger": 36746, "/cash-bank-ledger": 79382, "/trial-balance": 3712, "/profit": 24666, "/settings": 85697, "/dashboard": 98681,
  "/activity-logs": 83328
};

function parseFlight(text) {
  const rows = {};
  for (const line of text.split("\n")) {
    const m = line.match(/^([0-9a-f]+):(.*)$/);
    if (!m) continue;
    const body = m[2];
    if (body.startsWith("I[")) rows[m[1]] = { import: JSON.parse(body.slice(1)) };
    else if (body.startsWith("[") || body.startsWith("{") || body.startsWith("\"")) {
      try { rows[m[1]] = { json: JSON.parse(body) }; } catch { }
    }
  }
  return rows;
}
function decode(v, rows) {
  if (typeof v === "string") {
    if (v === "$undefined") return undefined;
    if (v.startsWith("$D")) return { $D: v.slice(2) };
    if (v.startsWith("$n")) return Number(v.slice(2));
    if (v.startsWith("$$")) return v.slice(1);
    const ref = v.match(/^\$([0-9a-f]+)$/);
    if (ref && rows[ref[1]]?.json !== undefined) return decode(rows[ref[1]].json, rows);
    return v;
  }
  if (Array.isArray(v)) return v.map(x => decode(x, rows));
  if (v && typeof v === "object") { const o = {}; for (const [k, x] of Object.entries(v)) { const d = decode(x, rows); if (d !== undefined) o[k] = d; } return o; }
  return v;
}
function findProps(rows, moduleId) {
  const refIds = Object.entries(rows).filter(([, r]) => r.import && Number(r.import[0]) === moduleId).map(([id]) => id);
  let found = null;
  const walk = v => {
    if (found) return;
    if (Array.isArray(v)) {
      if (v[0] === "$" && typeof v[1] === "string" && refIds.includes(v[1].replace(/^\$L/, ""))) { found = v[3]; return; }
      v.forEach(walk);
    } else if (v && typeof v === "object") Object.values(v).forEach(walk);
  };
  for (const r of Object.values(rows)) if (r.json !== undefined) walk(r.json);
  return found;
}
function diff(a, b, p, out, ignore) {
  if (out.length > 30) return;
  const key = p.split(".").pop();
  if (ignore.includes(key)) return;
  if (typeof a !== typeof b || Array.isArray(a) !== Array.isArray(b) || (a === null) !== (b === null)) { out.push(`${p}: ${JSON.stringify(a)?.slice(0, 120)} != ${JSON.stringify(b)?.slice(0, 120)}`); return; }
  if (Array.isArray(a)) { if (a.length !== b.length) out.push(`${p}: length ${a.length} != ${b.length}`); for (let i = 0; i < Math.min(a.length, b.length); i++) diff(a[i], b[i], `${p}[${i}]`, out, ignore); return; }
  if (a && typeof a === "object") {
    for (const k of new Set([...Object.keys(a), ...Object.keys(b)])) {
      if (ignore.includes(k)) continue;
      if (!(k in a)) out.push(`${p}.${k}: missing in orig (next=${JSON.stringify(b[k])?.slice(0, 80)})`);
      else if (!(k in b)) out.push(`${p}.${k}: missing in next (orig=${JSON.stringify(a[k])?.slice(0, 80)})`);
      else diff(a[k], b[k], `${p}.${k}`, out, ignore);
    }
    return;
  }
  if (a !== b && !(typeof a === "number" && Math.abs(a - b) < 1e-6)) out.push(`${p}: ${JSON.stringify(a)} != ${JSON.stringify(b)}`);
}
const ignore = (process.env.IGNORE || "lastLoginAt").split(",");
let pass = 0, fail = 0;
for (const url of process.argv.slice(2)) {
  const [pathname, query = ""] = url.split("?");
  const flight = await (await fetch(`http://127.0.0.1:4534${url}`, { headers: { cookie: cookie("orig"), RSC: "1" } })).text();
  const rows = parseFlight(flight);
  const orig = decode(findProps(rows, pageModules[pathname]), rows);
  const res = await (await fetch(`http://127.0.0.1:5180/api/__pages${pathname}${query ? "?" + query : ""}`, { headers: { cookie: cookie("next") } })).json();
  const next = JSON.parse(JSON.stringify(res.props ?? res));
  const out = [];
  if (!orig) out.push("could not find props in the original flight payload");
  else diff(orig, next, "$", out, ignore);
  if (out.length) { fail++; console.log(`FAIL ${url}\n   ` + out.join("\n   ")); }
  else { pass++; console.log(`ok   ${url}`); }
}
console.log(`${pass} passed, ${fail} failed`);
