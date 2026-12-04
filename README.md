# Poultry ERP — React + .NET rewrite

A rewrite of the compiled Next.js application in `D:\poultry\dist` (Next.js 16 + Prisma 7, obfuscated build).
The goal is the same behaviour as the original: the same HTTP API (routes, status codes, JSON shapes, error messages),
the same database effects on the same schema, and the same UI. The original runs on PostgreSQL; the rewrite runs on
SQL Server 2012 or later, with the schema converted table by table (see *Database* below).

The original build is the reference and is never modified.

## Layout

```
backend/                     ASP.NET Core (.NET 10) API, raw Microsoft.Data.SqlClient (no ORM)
  Program.cs                 startup, JSON conventions, route mapping, backup scheduler start
  Domain/                    business modes, permissions/access rules, text sanitising, JS-number and date helpers
  Http/                      request helpers (session/role/permission guards), JS-style body parsing,
                             Prisma-compatible JSON (Decimal → string, ISO dates) and error mapping
  Infrastructure/Database/   Db (query/insert/update helpers with Prisma semantics), SqlServerDialect (query translation),
                             SqlServerBackup (backup/restore), table metadata, relation loading, schema.sqlserver.sql
  Infrastructure/Erp/        services: auth/JWT sessions, settings, GL + numbering, cash/bank, inventory + COGS,
                             archive/restore cascades, opening balances, expenses, payments, balances, transfers,
                             party adjustments, reports, backups (built-in dump + Google Drive) and the daily scheduler
  Controllers/               one route module per area (Auth, MasterData, Purchase, Sale, Expense, Payments, Ledger,
                             Transfers, PartyAdjustment, Admin, Reports, Archive, Backup) and Pages (/api/__pages)
frontend/                    Vite + React 19 + TypeScript + Tailwind CSS 4 UI (shadcn/ui components)
  src/app/                   App.tsx (routes, layouts, page-data loader), globals.css (theme), fonts.css,
                             and one folder per page, e.g. (backend)/sales/client.tsx, (auth)/login/client.tsx
  src/components/            header, sidebar, dashboard, dialogs, print header/styles, forms/ (sale, purchase,
                             expense, payment, transfers, opening balances, …) and ui/ (shadcn: button, dialog, …)
  src/contexts/              business-mode and company-settings providers
  src/hooks/                 use-url-filters (list filters and paging kept in the query string)
  src/lib/                   navigation (router), business modes, permissions, exports (Excel/PDF), formatting
  src/assets/fonts/          Inter (self-hosted)
deploy/web.config            IIS (Plesk) configuration for the published site
tools/                       verification scripts used to compare the rewrite with the original
  pg2mssql/                  copies a PostgreSQL database (schema and data) to SQL Server
  dbsnap/                    test helper: SQL Server table snapshots for cmp.mjs
  decompile/                 how the frontend source was recovered from the original build (see below)
```

### How the UI matches the original

The UI is ordinary React source with the original app's file structure (`app/(backend)/sales/client.tsx`,
`components/forms/sale-form.tsx`, `components/ui/button.tsx`, …) and the original's libraries as npm packages
(Radix UI, lucide-react, react-hook-form + zod, date-fns, sonner, cmdk, vaul, react-day-picker, jsPDF, SheetJS,
zustand, next-themes). Next.js-only parts are replaced:

- Server components (page data) → `GET /api/__pages?path=…` in the API. It returns the same props the original
  server components passed to the client components. Dates are sent as `{"$D": iso}` and revived to `Date`.
- Middleware (`proxy.ts`: login redirect, `?mode=` normalisation, permission checks) → the `guard` step of `/api/__pages`.
- `next/navigation` → `src/lib/navigation.ts` (`useRouter`, `usePathname`, `useSearchParams` with the same API;
  `router.refresh()` reloads the page data).
- `next/link`, `next/image`, `next/font` → `components/link.tsx`, `components/image.tsx`, `app/fonts.css`.
- `nextjs-toploader` → `components/top-loader.tsx` (same behaviour and styles, on nprogress).
- styled-jsx print styles → a plain `<style>` element in `components/print-styles.tsx`.

### How the source was recovered

The original client build was obfuscated and minified. `tools/decompile/` contains the pipeline that turned it into
the source in `frontend/src`:

1. `convert.cjs` – one decoded module → ES module with JSX, real imports and real export names. Library modules are
   mapped to their npm packages (`map.json`, `icons.json`). Minified export keys were matched to real names with
   webpack's deterministic export-name hash (`mangle.cjs`).
2. `rename.cjs` + `renames/**.json` – scope-aware renaming of the minified local variables.
3. `prop-types.cjs`, `polish.cjs`, `add-types.cjs` – prop types, `const`, cleanup of minifier leftovers.

Code that the obfuscator had damaged (the business-mode configuration, the notification store, Excel/PDF export
sections, payment-method matching) was rewritten by hand from the original chunks. The decoded input modules are not
part of this repository; the pipeline is kept as a record of how the source was produced.

## Database

The services keep the PostgreSQL-style SQL of the original queries. `SqlServerDialect` translates each statement once
(cached):

- casts are dropped
- `ILIKE` → `LIKE … ESCAPE '\'`
- `TRUE`/`FALSE` → 1/0, and bare boolean predicates get `= 1`
- `SELECT EXISTS` → `CASE WHEN EXISTS`
- `LIMIT`/`OFFSET` → `TOP` or `OFFSET … FETCH`
- ORDER BY on nullable columns keeps PostgreSQL's NULL placement

`Db` expands `= ANY(@list)` into `IN (…)` and uses `OUTPUT INSERTED.*` for `RETURNING *`. It stores String[] and Json
columns as JSON text, and rejects values that are not in the Prisma enum.

| PostgreSQL (Prisma) | SQL Server |
| --- | --- |
| text in keys or indexes / other text | nvarchar(450) / nvarchar(max) |
| enum | nvarchar(64), validated by the API |
| timestamp(3) | datetime2(3), UTC |
| numeric(p,s), boolean | decimal(p,s), bit |
| jsonb, text[] | nvarchar(max) holding JSON |

`tools/pg2mssql` creates the schema (`backend/Infrastructure/Database/schema.sqlserver.sql`) and copies the data:

```bash
cd tools/pg2mssql
PG_CONNECTION='Host=…;Database=…;Username=…;Password=…' MSSQL_CONNECTION='Server=…;Database=…;…' dotnet run -- --replace
```

SQL Server does not allow more than one cascade path to a table, so six foreign keys are created without their
`ON DELETE SET NULL` action. The app never hard-deletes those parent rows.

`READ_COMMITTED_SNAPSHOT ON` is recommended but not required. Without it, number generation (which reads through a
second connection while a transaction is open) skips locked rows (`READPAST`) instead of waiting.

Backups are gzip-compressed JSON-lines files (`.dump`) that the API writes and restores itself; no external tools are
needed. Backups made by the original app (pg_dump format) cannot be restored into the SQL Server version.

## Run

The API reads `ConnectionStrings__Poultry` or `SQLSERVER_CONNECTION` (a SQL Server connection string) from the
environment or from the nearest `.env` in the current folder or a parent folder (template: `backend/.env.example`). Like the original, it also uses
`JWT_SECRET`, `SMTP_*`, `GOOGLE_DRIVE_*`, `DRIVE_TOKEN_ENCRYPTION_KEY` and `NEXT_PUBLIC_APP_URL`. Never commit `.env`.
For diagnostics, `POULTRY_TRACE_EXCEPTIONS=1` writes every exception to stderr.

```powershell
# API (port 5180)
Set-Location D:\poultry\dist\rewrite\backend
dotnet run --urls http://localhost:5180

# UI, development (port 5173, proxies /api to 5180)
Set-Location D:\poultry\dist\rewrite\frontend
npm install
npm run dev

# UI, production build + preview (port 4173)
npm run build
npm run preview
```

## Deploy (IIS / Plesk)

```bash
cd backend
dotnet publish Poultry.Api.csproj -c Release -r win-x64 --self-contained true -o <site>
```

Then copy `frontend/dist` into `<site>/wwwroot`, `deploy/web.config` into `<site>`, and add a `<site>/.env` with the
settings above. Upload the folder to the site root. The API serves the UI from `wwwroot`; any other path that is not
under `/api` returns `index.html`.

## Verification

Everything was checked side by side against the original build. The original ran on port 4534 and the rewrite on
5180/4173. Both first used the test database `poultry_erp`. After the conversion, the rewrite used `poultry_mssql`,
a SQL Server copy of `poultry_erp`, and `tools/dbsnap` supplied its table snapshots to `cmp.mjs`.

| Area | How | Result |
| --- | --- | --- |
| API responses + DB effects | `tools/cmp.mjs` (same request to both, compares JSON and per-table DB deltas) | auth, master data, purchases, sales, expenses, payments, ledger, transfers, party adjustments, opening balances, banks, settings, users/permissions, reports, search, archive/restore, backup/drive: match |
| Page data | `tools/cmp-pages.mjs` (original RSC props vs `/api/__pages`) | 17/17 pages identical |
| Screens | `tools/ui.mjs` + `tools/imgdiff.mjs` (screenshots, pixel diff) | 17 pages: 0.00% diff except relative "last login" time text |
| Interaction | `tools/flow.mjs`, `tools/flow2.mjs` | sidebar navigation, create customer (toast, list refresh, search URL), sale/purchase/expense/vendor/payment/user dialogs in all modes, mode switch, logout, login redirect: identical, no console errors |

Running the tools (Git Bash, from `tools/`, after `npm install`). They expect the original on 4534 and the rewrite on
5180/4173 against a test database, and log in with a test account:

```bash
bash restart-orig.sh; bash restart-api.sh
MSYS_NO_PATHCONV=1 node ui.mjs shots /dashboard /customers /ledger && node imgdiff.mjs shots
node cmp.mjs @suites/txn.json
```

To set a login password (bcrypt `$2b$`, cost 10, same as the original), run
`node set-password.cjs <email|--all> [--db <name>]`. The password is read from `SET_PASSWORD` or a hidden prompt.
The default database is the test database `poultry_erp`. The live database from `.env` needs `--live`.

Each app allows 5 logins per IP per 15 minutes. Restart the servers between repeated UI runs.

## Known differences from the original

- **Original bug not reproduced:** creating a B2C sale in the original can time out. Prisma's 60 s interactive
  transaction limit is hit because GL balances are updated row by row. The rewrite completes the same posting.
- When a request has an invalid enum value (for example, customer type `BAD`), the original returns Prisma's long
  validation message. The rewrite returns a shorter one with the same status code.
- `POST /api/users` returns the created user including the password hash, as the original does. Consider removing it.
- SQL Server sorts some punctuation differently from PostgreSQL on Windows (for example `TEST_CAT_N` comes before
  `TEST_CAT-N`). Queries without ORDER BY (Prisma `findMany` without `orderBy`) return rows in key order, not
  PostgreSQL's storage order.
- Text comparisons and `LIKE` follow the database collation, which is case-insensitive by default. In PostgreSQL,
  `=` and `LIKE` are case-sensitive.
- The PWA service worker (`public/sw.js`) is a simple offline fallback, not the original Workbox build.
- Images are served as they are; the original resized them through Next's image optimizer.
