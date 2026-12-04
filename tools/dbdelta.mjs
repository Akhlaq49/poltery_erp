// DB delta helper used by cmp.mjs: snapshot all tables, diff two snapshots, normalize volatile values.
import pg from "pg";
import fs from "fs";
const env = fs.readFileSync("D:/poultry/dist/.env", "utf8");
const url = env.match(/^DATABASE_URL="?([^"\n]*)"?/m)[1].replace("/poultry_erp_restore", "/poultry_erp").replace(/\?.*$/, "");
const pool = new pg.Pool({ connectionString: url, max: 4 });
pg.types.setTypeParser(1114, s => s); // timestamp as string
pg.types.setTypeParser(1700, s => s); // numeric as string
const SKIP = new Set(["Session", "_prisma_migrations"]);
let tables;
async function listTables() {
  if (tables) return tables;
  const r = await pool.query(`select table_name from information_schema.tables where table_schema='public' and table_type='BASE TABLE'`);
  tables = r.rows.map(x => x.table_name).filter(t => !SKIP.has(t));
  return tables;
}
// The rewrite runs on SQL Server (poultry_mssql); dbsnap (tools/dbsnap, port 5199) returns its tables in node-postgres format.
export async function snapshotMs() {
  const all = await (await fetch("http://127.0.0.1:5199/snapshot")).json();
  const snap = {};
  for (const t of Object.keys(all)) {
    if (SKIP.has(t)) continue;
    const m = new Map();
    for (const row of all[t]) m.set(row.id, row);
    snap[t] = m;
  }
  return snap;
}
export async function snapshot() {
  const snap = {};
  await Promise.all((await listTables()).map(async t => {
    const r = await pool.query(`select * from "${t}"`);
    const m = new Map();
    for (const row of r.rows) m.set(row.id, row);
    snap[t] = m;
  }));
  return snap;
}
export function delta(a, b) {
  const d = {};
  for (const t of Object.keys(b)) {
    const A = a[t], B = b[t];
    const ins = [], upd = [], del = [];
    for (const [id, row] of B) {
      const old = A.get(id);
      if (!old) ins.push(row);
      else {
        const cols = Object.keys(row).filter(c => JSON.stringify(row[c]) !== JSON.stringify(old[c]));
        if (cols.length) upd.push({ id, cols, row, old });
      }
    }
    for (const [id, row] of A) if (!B.has(id)) del.push(row);
    if (ins.length || upd.length || del.length) d[t] = { ins, upd, del };
  }
  return d;
}
const VOLATILE = new Set(["createdAt", "updatedAt", "approvedAt", "postedAt", "timestamp", "lastActivityAt", "entryDate", "lastLoginAt"]);
// Normalize a delta so two runs can be compared. idMaps persist per server across steps so rows created in
// earlier steps keep the same token; new rows are paired by their content (ids masked).
const idMaps = { O: new Map(), N: new Map() };
export function normalize(d, tag, step = 0) {
  const idMap = idMaps[tag];
  const tables = Object.keys(d).sort();
  const mask = v => JSON.stringify(v, (k, x) => (k === "id" || VOLATILE.has(k)) ? undefined : x).replace(/c[a-z0-9]{24}/g, m => idMap.get(m) || "<id>");
  for (const t of tables) {
    const sorted = [...d[t].ins].sort((a, b) => mask(a) < mask(b) ? -1 : mask(a) > mask(b) ? 1 : 0);
    sorted.forEach((r, i) => idMap.set(r.id, `<${t}#${step}.${i}>`));
  }
  const norm = v => {
    if (typeof v === "string") {
      if (idMap.has(v)) return idMap.get(v);
      return v.replace(/(\d{4})-\d{5}\b/g, "$1-#####").replaceAll(`-${tag}`, "-{{S}}").replaceAll(`${tag}{{S}}`, "{{S}}")
        .replace(/c[a-z0-9]{24}/g, m => idMap.get(m) || m)
        .replace(/"(createdAt|updatedAt|entryDate|timestamp|approvedAt|postedAt)":"[^"]*"/g, "\"$1\":\"T\"");
    }
    if (Array.isArray(v)) return v.map(norm);
    if (v && typeof v === "object") { const o = {}; for (const k of Object.keys(v).sort()) o[k] = VOLATILE.has(k) ? "T" : norm(v[k]); return o; }
    return v;
  };
  const strip = row => { const o = {}; for (const k of Object.keys(row).sort()) if (k !== "id" && !VOLATILE.has(k) && k !== "balance") o[k] = norm(row[k]); return o; };
  const out = {};
  for (const t of tables) {
    const { ins, upd, del } = d[t];
    const insN = ins.map(strip).map(x => JSON.stringify(x)).sort();
    const updN = upd.map(u => {
      const cols = u.cols.filter(c => !VOLATILE.has(c) && c !== "balance").sort();
      return cols.length ? JSON.stringify({ id: norm(u.id), set: Object.fromEntries(cols.map(c => [c, norm(u.row[c])])) }) : null;
    }).filter(Boolean).sort();
    const balanceUpdates = upd.filter(u => u.cols.includes("balance")).length;
    const delN = del.map(strip).map(x => JSON.stringify(x)).sort();
    out[t] = { ins: insN, upd: updN, del: delN, balanceUpdates };
  }
  return out;
}
export function compareDeltas(o, n) {
  const out = [];
  const ts = new Set([...Object.keys(o), ...Object.keys(n)]);
  for (const t of [...ts].sort()) {
    const a = o[t] || { ins: [], upd: [], del: [] }, b = n[t] || { ins: [], upd: [], del: [] };
    for (const kind of ["ins", "upd", "del"]) {
      const A = a[kind], B = b[kind];
      if (JSON.stringify(A) === JSON.stringify(B)) continue;
      const onlyA = A.filter(x => !B.includes(x)), onlyB = B.filter(x => !A.includes(x));
      out.push(`db ${t}.${kind}: orig ${A.length} rows, next ${B.length} rows`);
      onlyA.slice(0, 3).forEach(x => out.push(`   only orig: ${x.slice(0, 400)}`));
      onlyB.slice(0, 3).forEach(x => out.push(`   only next: ${x.slice(0, 400)}`));
    }
  }
  return out;
}
// Invariant: every GL balance equals the running sum per account+mode (date, createdAt order).
export async function glInvariant() {
  const r = await pool.query(`
    select count(*) as bad from (
      select e.balance, sum(case when a."accountType" in ('ASSET','EXPENSE') then e.debit-e.credit else e.credit-e.debit end)
        over (partition by e."accountId", e.mode order by e.date, e."createdAt", e.id) as run
      from "GeneralLedgerEntry" e join "ChartOfAccounts" a on a.id=e."accountId" where not e."isArchived") x
    where abs(x.balance - x.run) > 0.005`);
  return Number(r.rows[0].bad);
}
export async function close() { await pool.end(); }
