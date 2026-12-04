// Compare API responses of the original app (4534) and the rewrite (5180).
// Usage: node cmp.mjs '<json array of {m, p, b?, ignore?: [keys], seq?: bool}>'   or   node cmp.mjs @file.json
import fs from "fs";
import path from "path";
import * as D from "./dbdelta.mjs";
const dir = path.dirname(new URL(import.meta.url).pathname).replace(/^\/([A-Za-z]:)/, "$1");
const servers = { orig: "http://127.0.0.1:4534", next: "http://127.0.0.1:5180" };
const creds = { email: process.env.CMP_EMAIL || "pakistanpoultrytraderslodhran@gmail.com", password: "Test@12345" };

function cookieFile(k) { return path.join(dir, `cookie-${k}-${creds.email}.txt`); }
async function login(k) {
  const f = cookieFile(k);
  if (fs.existsSync(f)) {
    const c = fs.readFileSync(f, "utf8");
    const r = await fetch(servers[k] + "/api/auth/me", { headers: { cookie: c } });
    if (r.status === 200) return c;
  }
  const r = await fetch(servers[k] + "/api/auth/login", { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(creds) });
  const set = r.headers.get("set-cookie") || "";
  const m = set.match(/auth-token=([^;]+)/);
  if (!m) throw new Error(k + " login failed: " + r.status + " " + (await r.text()));
  const c = "auth-token=" + m[1];
  fs.writeFileSync(f, c);
  return c;
}
async function call(k, cookie, req0) {
  const tag = k === "orig" ? "O" : "N";
  const req = JSON.parse(JSON.stringify(req0).replaceAll("{{S}}", tag).replace(/"\{\{ID:(\w+)\}\}"/g, (m, n) => JSON.stringify(ids[n]?.[k] ?? null)).replace(/\{\{ID:(\w+)\}\}/g, (m, n) => ids[n]?.[k] ?? ""));
  const opts = { method: req.m || "GET", headers: { cookie } };
  if (req.b !== undefined) { opts.body = typeof req.b === "string" ? req.b : JSON.stringify(req.b); opts.headers["content-type"] = "application/json"; }
  if (req.noauth) delete opts.headers.cookie;
  const r = await fetch(servers[k] + req.p, opts);
  const text = await r.text();
  let json; try { json = JSON.parse(text.replaceAll(`-${tag}"`, "-{{S}}\"").replaceAll(`${tag}{{S}}`, "{{S}}")); } catch { json = { __text: text.slice(0, 300) }; }
  if (req0.save) { ids[req0.save] = ids[req0.save] || {}; ids[req0.save][k] = req0.saveFrom ? req0.saveFrom.split(".").reduce((o, p) => o?.[p], json) : json?.id; }
  return { status: r.status, json, ct: r.headers.get("content-type") };
}
function diff(a, b, p, ignore, out) {
  if (out.length > 40) return;
  const key = p.split(".").pop().replace(/\[\d+\]$/, "");
  if (ignore.includes(key)) return;
  if (typeof a !== typeof b || Array.isArray(a) !== Array.isArray(b) || (a === null) !== (b === null)) { out.push(`${p}: ${JSON.stringify(a)?.slice(0, 120)} != ${JSON.stringify(b)?.slice(0, 120)}`); return; }
  if (Array.isArray(a)) {
    if (a.length !== b.length) out.push(`${p}: length ${a.length} != ${b.length}`);
    for (let i = 0; i < Math.min(a.length, b.length); i++) diff(a[i], b[i], `${p}[${i}]`, ignore, out);
    return;
  }
  if (a && typeof a === "object") {
    const keys = new Set([...Object.keys(a), ...Object.keys(b)]);
    for (const k of keys) {
      if (ignore.includes(k)) continue;
      if (!(k in a)) out.push(`${p}.${k}: missing in orig (next=${JSON.stringify(b[k])?.slice(0, 80)})`);
      else if (!(k in b)) out.push(`${p}.${k}: missing in next (orig=${JSON.stringify(a[k])?.slice(0, 80)})`);
      else diff(a[k], b[k], `${p}.${k}`, ignore, out);
    }
    return;
  }
  if (a !== b) out.push(`${p}: ${JSON.stringify(a)} != ${JSON.stringify(b)}`);
}
const ids = {};
let arg = process.argv[2];
const reqs = JSON.parse(arg.startsWith("@") ? fs.readFileSync(arg.slice(1), "utf8") : arg);
const co = await login("orig"), cn = await login("next");
let pass = 0, fail = 0, step = 0;
for (const req of reqs) {
  step++;
  let o, n, dbOut = [];
  if (req.db) {
    const s0 = await D.snapshot(); o = await call("orig", co, req); const s1 = await D.snapshot();
    const t1 = await D.snapshotMs(); n = await call("next", cn, req); const s2 = await D.snapshotMs();
    dbOut = D.compareDeltas(D.normalize(D.delta(s0, s1), "O", step), D.normalize(D.delta(t1, s2), "N", step));
    if (process.env.CMP_DB) console.log(JSON.stringify(D.delta(s1, s2), null, 1).slice(0, 4000));
  } else [o, n] = (req.seq || (req.m && req.m !== "GET")) ? [await call("orig", co, req), await call("next", cn, req)] : await Promise.all([call("orig", co, req), call("next", cn, req)]);
  const out = [];
  if (o.status !== n.status) out.push(`status ${o.status} != ${n.status}`);
  diff(o.json, n.json, "$", req.ignore || [], out);
  out.push(...dbOut);
  const label = `${req.m || "GET"} ${req.p}`;
  if (out.length) { fail++; console.log(`âœ— ${label}\n   ` + out.join("\n   ")); if (process.env.CMP_SHOW) console.log("   orig:", JSON.stringify(o.json).slice(0, 600), "\n   next:", JSON.stringify(n.json).slice(0, 600)); }
  else { pass++; console.log(`ok   ${label} (${o.status})`); }
}
console.log(`${pass} passed, ${fail} failed`);
if (process.env.CMP_GL) console.log("GL balance invariant violations:", await D.glInvariant());
await D.close();

