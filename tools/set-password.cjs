// Sets a user's login password with bcrypt ($2b$, cost 10 — the same format the original app and the .NET API use).
//
// Usage (from dist/rewrite/tools, after `npm install`):
//   node set-password.cjs <email|--all> [--db <name>] [--live]
// The new password is read from the SET_PASSWORD environment variable, or asked for interactively, so it never
// appears in the shell history or process list.
//   --db <name>  database to change (default: poultry_erp, the test database)
//   --live       required when the database is the one in .env (poultry_erp_restore)
// Existing sessions of the changed users are removed, so they have to log in again with the new password.
// Prints only emails, never hashes or connection details.
const fs = require("fs");
const path = require("path");
const readline = require("readline");
const bcrypt = require("bcryptjs");
const { Client } = require("pg");

const args = process.argv.slice(2);
const target = args.find(a => !a.startsWith("--") && args[args.indexOf(a) - 1] !== "--db");
const dbArg = args.includes("--db") ? args[args.indexOf("--db") + 1] : "poultry_erp";
const live = args.includes("--live");
const all = args.includes("--all");
if (!target && !all) {
  console.error("Usage: node set-password.cjs <email|--all> [--db <name>] [--live]");
  process.exit(2);
}

function findEnv(dir) {
  for (let d = dir; ; d = path.dirname(d)) {
    const f = path.join(d, ".env");
    if (fs.existsSync(f)) return f;
    if (path.dirname(d) === d) return null;
  }
}

function askHidden(question) {
  return new Promise(resolve => {
    const rl = readline.createInterface({ input: process.stdin, output: process.stdout, terminal: true });
    rl._writeToOutput = s => { if (s.includes(question)) process.stdout.write(s); };
    rl.question(question, answer => { rl.close(); process.stdout.write("\n"); resolve(answer); });
  });
}

(async () => {
  const envFile = findEnv(path.resolve(__dirname, ".."));
  const raw = process.env.DATABASE_URL || (envFile && fs.readFileSync(envFile, "utf8").match(/^DATABASE_URL="?([^"\r\n]*)"?/m)?.[1]);
  if (!raw) throw new Error("DATABASE_URL not found (environment or .env)");
  const url = new URL(raw);
  const envDb = url.pathname.slice(1);
  url.pathname = "/" + dbArg;
  if (dbArg === envDb && !live) throw new Error(`${dbArg} is the live database from .env; add --live to change it`);

  let password = process.env.SET_PASSWORD;
  if (!password) {
    password = await askHidden("New password: ");
    if (password !== await askHidden("Repeat password: ")) throw new Error("passwords do not match");
  }
  if (password.length < 6) throw new Error("password must be at least 6 characters (login form rule)");

  const db = new Client({ connectionString: url.toString() });
  await db.connect();
  try {
    await db.query("begin");
    const users = all
      ? (await db.query('select id, email from "User" order by email')).rows
      : (await db.query('select id, email from "User" where lower(email) = lower($1)', [target])).rows;
    if (!users.length) throw new Error(`no user ${all ? "rows" : target} in ${dbArg}`);
    for (const u of users) {
      const hash = bcrypt.hashSync(password, 10);
      await db.query('update "User" set password = $2, "updatedAt" = (now() at time zone \'UTC\') where id = $1', [u.id, hash]);
      const sessions = await db.query('delete from "Session" where "userId" = $1', [u.id]);
      const { rows: [row] } = await db.query('select password from "User" where id = $1', [u.id]);
      if (!bcrypt.compareSync(password, row.password)) throw new Error(`verification failed for ${u.email}`);
      console.log(`${dbArg}: ${u.email} password updated (${sessions.rowCount} session(s) signed out)`);
    }
    await db.query("commit");
  } catch (e) {
    await db.query("rollback");
    throw e;
  } finally {
    await db.end();
  }
})().catch(e => { console.error("Error:", e.message); process.exit(1); });
