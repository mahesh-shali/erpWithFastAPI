# ERP Platform — ASP.NET Core + FastAPI + React + PostgreSQL + Groq LLM

A multi-tenant ERP with an AI chatbot that answers business questions in plain English
("What is my revenue by city?") by querying PostgreSQL through an LLM on Groq
(default model `openai/gpt-oss-120b`, OpenAI-compatible tool calling).

The database is **code-first**: every table, column, index, constraint, RLS policy and role is
defined in C# (EF Core entities + migrations). No hand-written schema SQL to run.

```
             ┌──────────── nginx / k8s Ingress (rate limit, gzip, LB) ────────────┐
 Browser ──▶ │  /           → React SPA (static, CDN-cacheable)                     │
             │  /api/*      → ASP.NET Core 8 Web API  (auth, CRUD, dashboard)      │
             │  /ai/*       → FastAPI AI service      (legacy REST /ai/chat)       │
             └─────────────────────────────────────────────────────────────────────┘
   ASP.NET Core ── gRPC :50051 (internal, /api/ai/chat) ──▶ FastAPI AI service
   ASP.NET Core ──▶ PostgreSQL (Aiven / local) ◀── FastAPI (read-only role + RLS)
        └──────────── Redis (cache, rate limits, answer cache) ───────────┘
                                                      FastAPI ──▶ Groq API  
```

| Folder | Tech | Responsibility |
|---|---|---|
| `backend/` | ASP.NET Core 8, EF Core 8, Npgsql, JWT, Redis | Auth (issues JWT), customers/products/orders, dashboard, **owns the DB schema (migrations)** |
| `ai-service/` | FastAPI, Groq SDK, asyncpg, sqlglot | LLM tool-calling agent: question → SQL → rows → answer |
| `frontend/` | React 18, Vite, TypeScript, React Router | Login, role-based routes, dashboard, chat UI |
| `infra/` | nginx, PgBouncer, Kubernetes | Edge routing, connection pooling, HPA autoscaling |
| `load-tests/` | k6 | Smoke / load / stress / spike profiles |

---

> **Deploying to the cloud for free?** See [DEPLOYMENT.md](DEPLOYMENT.md): Render (frontend, API and AI)
> + Aiven + Upstash + Groq, with GitHub Actions for migrations and deploys.

## Prerequisites

| Tool | Version | Needed for |
|---|---|---|
| Docker + Docker Compose | Compose ≥ 2.20 | Running the full stack |
| .NET SDK | 8.0 | Backend, migrations |
| `dotnet-ef` | `dotnet tool install -g dotnet-ef` | Creating migrations |
| Python | 3.12+ | AI service dev/tests |
| Node.js | 22 | Frontend dev/tests |
| A Groq API key ([console.groq.com/keys](https://console.groq.com/keys)) | — | The chatbot |

`make` targets are shortcuts. On Windows without `make`, run the command shown next to each one.

---

## Environments

There are two environments. Each has its own env file (gitignored, holds secrets) and a committed template:

| | **Development / testing** | **Production** |
|---|---|---|
| Env file | `.env.development` | `.env.production` |
| Template | `.env.example` | `.env.production.example` |
| Compose files | `docker-compose.yml` | `docker-compose.yml` + `docker-compose.prod.yml` |
| Compose project | `erp-development` | `erp-production` |
| Database | Aiven `defaultdb` (or local Docker Postgres) | Aiven `erp_prod`, same server, separate database |
| AI DB login | `erp_ai_ro_dev` | `erp_ai_ro_prod` |
| `ASPNETCORE_ENVIRONMENT` / `APP_ENV` | `Development` / `development` | `Production` / `production` |
| Demo data (`admin@demo.com`) | seeded | **never** (the API refuses to start with it) |
| Swagger `/swagger`, `/ai/docs` | on | off |
| Logging | SQL commands logged | warnings + startup only |
| Login rate limit | 100/min | 10/min |
| Restart policy, log rotation, CPU/mem limits | – | yes (`docker-compose.prod.yml`) |
| Replicas / DB pool per pod | 1 api × 3, 1 ai × 2 | 2 api × 3, 2 ai × 2 |
| JWT secret, AI password | dev values | different values (dev tokens don't work in prod) |

**Production guard rails.** In production the API refuses to start if `JWT_SECRET` is the placeholder,
demo seeding is enabled, or `Database:MigrateOnStartup` is on. The AI service refuses to start if
`JWT_SECRET` is the placeholder, `GROQ_API_KEY` is empty, or it uses the dev AI password.

**Shared server, isolated databases.** Postgres roles are server-wide, so each environment gets its own
AI login role. The migrator also revokes `CONNECT` from `PUBLIC` on the environment's database, which
means `erp_ai_ro_dev` cannot even connect to `erp_prod`, and vice versa. Both environments share the
Aiven plan's 20-connection limit (3 reserved), which is why the pools are small. Give production its
own Aiven service when you outgrow this.

**Specific `appsettings` per environment.** `backend/src/Erp.Api/appsettings.Development.json` and
`appsettings.Production.json` layer on top of `appsettings.json`, selected by `ASPNETCORE_ENVIRONMENT`.

### Local environment: everything on this machine, with load testing

A third environment runs the **whole platform in local Docker containers** (Postgres, Redis, API ×2,
AI service, frontend, nginx) plus **Prometheus, Grafana and k6**. It needs no cloud services. It uses the
production images and Release builds (`ASPNETCORE_ENVIRONMENT=Staging`: no Swagger, production logging),
with demo data and raised rate limits so a load test measures the system, not the limiter.

```bash
./local.sh up                 # PowerShell: bash ./local.sh up   (creates .env.local on first run)
./local.sh load smoke         # then: load | stress | spike | soak | breakpoint
./local.sh scale 4            # 4 API replicas, re-run a profile and compare
./local.sh down               # stop, keep data      (./local.sh reset deletes the volumes)
```

| | URL |
|---|---|
| App (via nginx) | http://localhost:8088 (`admin@demo.com` / `Admin@123`) |
| Grafana | http://localhost:3000, dashboard **ERP — Load test & capacity** |
| Prometheus | http://localhost:9090 |
| Postgres | `localhost:5434`, db `erp`, user `erp_app` (`./local.sh psql`) |

Files: `.env.local.example`, `docker-compose.local.yml`, `infra/nginx/nginx.local.conf`,
`infra/observability/`, `load-tests/k6/erp-all-apis.js`. JSON summaries go to `load-tests/results/`.

**What the k6 test does.** `setup()` creates a pool of 50 users (`USERS=`), each with its own session,
plus 50 `LoadTest` products with very large stock. Then each virtual user works like a real ERP user
with think time (`THINK=` seconds): about 75% reads (dashboard, product, customer and order lists,
search, keyset paging, details), 17% writes (create order + pay, create/delete customer) and some admin
screens. A separate scenario runs login → me → refresh → logout at a fixed rate. `AI=1` adds `/ai/chat`.
Every request is tagged by endpoint, so Grafana shows p95/p99 and the error rate per API, next to
server-side metrics: API latency per controller action, CPU, GC, Postgres connections and TPS, Redis
hit ratio, and nginx connections.

| Profile | Shape | Use it to |
|---|---|---|
| `smoke` | 5 VUs, 1 min | check every API works under concurrency |
| `load` | ramp to 200 VUs, hold 5 min | normal-day latency |
| `stress` | 500 → 1000 → 1500 VUs | find where latency bends |
| `spike` | 50 → 1500 VUs in 20 s | autoscaling and pool behaviour under sudden load |
| `soak` | 300 VUs, 30 min | leaks, pool exhaustion, slow drift |
| `breakpoint` | open model, rising iterations/s until thresholds fail | **measure capacity** |

Override with `VUS=`, `DURATION=`, `USERS=`, `THINK=`, e.g. `VUS=400 DURATION=10m ./local.sh load load`.

**From a local number to one million users.** One machine can't generate or serve 1M concurrent users.
The local run measures **requests/s per API replica** at an acceptable p95 (the breakpoint profile; then
`./local.sh scale 4` to confirm it scales roughly linearly) and **which component saturates first**
(the Grafana rows). Turn that into a production size:

```
required RPS  = concurrent users ÷ seconds between a user's requests
                1,000,000 users ÷ 10 s think time ≈ 100,000 RPS (≈ 40,000 RPS at 25 s)
API pods      = required RPS ÷ (RPS per replica measured locally × 0.6 headroom)
DB            = writes go to the primary (size its TPS from the Postgres row), reads and the AI service
                go to read replicas; PgBouncer in front; Redis Cluster for cache + session checks
```

Then confirm with a distributed k6 run (k6-operator on Kubernetes or Grafana Cloud k6) against a
staging cluster built from `infra/k8s/platform.yaml`. That is the only test that proves the 1M figure.

## Quick start

### 1. Configure

```bash
cp .env.example .env.development                    # development / testing
cp .env.production.example .env.production          # production (fill in EVERY value)
```

For development, pick a database:

- **Local Postgres in Docker**: keep the template defaults (`COMPOSE_PROFILES=localdb`, `AI_DB_USER=erp_ai_ro`).
- **Managed Postgres (Aiven)**: set `COMPOSE_PROFILES=` (empty), the `POSTGRES_*` values from the
  Aiven console, `POSTGRES_SSLMODE=require`, and a per-environment `AI_DB_USER` (e.g. `erp_ai_ro_dev`).

For a new production database on the same Aiven server, create it once:

```bash
psql "host=<host> port=<port> dbname=defaultdb user=avnadmin sslmode=require" -c "CREATE DATABASE erp_prod;"
```

Generate secrets with `python -c "import secrets;print(secrets.token_urlsafe(48))"`.

### 2. Run

```bash
make up                       # development  = docker compose --env-file .env.development up -d --build
make up ENV=production        # production   = docker compose --env-file .env.production \
                              #                  -f docker-compose.yml -f docker-compose.prod.yml up -d --build
make migrate [ENV=production] # apply migrations only
make logs    [ENV=production]
make down    [ENV=production] # stops containers, keeps volumes
```

On Windows without `make`, run the `docker compose ...` command shown in the comments.

**Without containers** (API + AI service as local processes, same env files):

```bash
./run-local.sh                  # development: .env.development, dotnet watch + uvicorn --reload, Swagger on
./run-local.sh production       # production:  .env.production, Release publish, no reload, guard rails on
./run-local.sh <mode> --skip-migrate
# PowerShell: bash ./run-local.sh production
```

API on `http://localhost:8080`, AI service on `http://localhost:8000`. Migrations run first (like `migrator`).
The script sets `AI_SERVICE_ENV_FILE=none`, so `ai-service/.env` is ignored and the env file decides.

Startup order: `migrator` applies EF Core migrations (and seeds demo data when `SEED_DEMO_DATA=true`),
then exits. After it finishes, `api` and `ai-service` start.

In development, open **http://localhost** and log in with `admin@demo.com` / `Admin@123`.
In production there are no users yet. Register the first organization through the app
(`POST /api/auth/register`); its first user becomes the organization's Admin.

Try: *"What is my revenue by city?"*, *"Top 5 products by quantity sold"*, *"Which products are low on stock?"*

- Swagger (development only): `/swagger` on the API · AI service docs: `/ai/docs`
- Health: `/health/live`, `/health/ready` (checks Postgres + Redis)

---

## Database: code-first with EF Core

### Where the schema lives

| What | File |
|---|---|
| Entities (tables) | [backend/src/Erp.Api/Domain/Entities.cs](backend/src/Erp.Api/Domain/Entities.cs) |
| Mapping: keys, indexes, FKs, check constraints, defaults | [backend/src/Erp.Api/Data/Configurations/EntityConfigurations.cs](backend/src/Erp.Api/Data/Configurations/EntityConfigurations.cs) |
| DbContext + multi-tenant query filter | [backend/src/Erp.Api/Data/ErpDbContext.cs](backend/src/Erp.Api/Data/ErpDbContext.cs) |
| Migrations (generated + reviewed, committed to git) | [backend/src/Erp.Api/Data/Migrations/](backend/src/Erp.Api/Data/Migrations/) |
| Migration runner + demo seed | [backend/src/Erp.Api/Data/DatabaseInitializer.cs](backend/src/Erp.Api/Data/DatabaseInitializer.cs) |

Names are mapped to `snake_case` automatically (`OrderItem.UnitPrice` → `order_items.unit_price`).

Current migrations:

1. `InitialCreate`: generated from the model (organizations, users, customers, products, orders,
   order_items, chat_audit_log, plus all indexes and constraints).
2. `AddRowLevelSecurityAndAiRole`: hand-written `migrationBuilder.Sql(...)` for things EF can't model:
   RLS policies, the read-only `erp_ai_ro` role, and the `log_chat()` SECURITY DEFINER function.
3. `AddRolesAndUserSessions`: the `roles` table (rows seeded from code with `HasData`), `users.role_id`
   (replacing the old `users.role` text column), `users.last_login_at`, the `user_sessions` table,
   and the `session_is_active()` function for the AI service. The generated migration would have
   dropped `users.role` before copying it, so it was edited by hand. It now copies each user's role
   into `role_id` first (`UPDATE users ... FROM roles`), and `Down()` restores the text column.
   This is the pattern to follow whenever a migration says *"may result in the loss of data"*.
4. `AddOrgUsersViewForAi`: the `org_users` view, so the chatbot can answer questions about login
   users ("how many users?", "who are the admins?"). It has no password hashes, is filtered to the current
   organization, and is a `security_barrier` view. The AI still has no access to the `users` table.
5. `AddMasterPagesAndRights`: the `pages` master, the SuperAdmin role with role `level`s,
   `role_page_permissions` (system defaults seeded from code, NULLs-not-distinct unique key),
   `user_page_permissions`, and the SQL functions `effective_page_permissions()` and `ai_user_access()`.
   A hand-written data step makes each existing organization's earliest Admin its SuperAdmin.
6. `AddThreeLevelMenu`: the `menu_modules` and `menu_groups` tables, plus `pages.group_id` and
   `pages.is_implemented` (replacing the old `pages.module` text column). It moves existing pages into
   the tree with their ids unchanged, so granted rights are kept, and adds 16 new pages with default rights.
7. `AddVSmartModules`: more menu groups and pages (Coming soon) following the V.SMART ERP module list.
8. `AddAnalyticsPage`: the top-level **Analytics** page (id 48) with its default rights (Admin: read; User: none).
9. `AddInventory`: `uoms`, `stores`, `stock_entries` + `stock_entry_lines`, `stock_balances`, `stock_ledger_entries`,
   `document_series`, and `products.uom_id`. Marks Units of Measure, Stores, Stock Position, Stock Entries and Stock
   Ledger as implemented. No data is copied: each organization's Main Store and opening balances are created on first use.
10. `AddSalesFlow`: `customer_pos` + `customer_po_lines`, `work_orders` + `work_order_materials`, `sales_invoices` +
   `sales_invoice_lines`; item fields on `products` (type, HSN, GST %, standard cost, reorder level, lead time, drawing no.,
   `is_active`, backfilled true), billing fields on `customers` (GSTIN, address, state, PIN, phone, contact, payment terms)
   and company fields on `organizations`. Pages: **Customer P.O.** (53), **Stock Details** (52); Sales Invoices and Work
   Orders become implemented; Products is renamed **Items** and moves to Master › Inventory (`/master/items`).
11. `ExposeSalesFlowToAi`: row-level security + `GRANT SELECT … TO erp_ai_ro` on those six tables.
12. `AddPrintTemplates`: `print_templates` (versioned, one default per organization and document type) and
   `sales_invoices.print_template_id` (the version frozen when an invoice is issued; null = built-in layout).

### Changing the schema

1. **Edit the model.** Add or change an entity in `Domain/`, its mapping in `Data/Configurations/`,
   and a `DbSet<>` in `ErpDbContext` if it's a new table. If the table holds tenant data, implement
   `ITenantOwned`; the global query filter and `organization_id` stamping then apply automatically.
2. **Generate a migration.**
   ```bash
   make migration name=AddInvoices
   # = dotnet ef migrations add AddInvoices --project backend/src/Erp.Api --output-dir Data/Migrations
   ```
3. **Review it.** Read the generated `Up()`/`Down()` and preview the SQL:
   ```bash
   dotnet ef migrations script --project backend/src/Erp.Api --idempotent
   ```
   For a new tenant table the AI should query, add the RLS policy and `GRANT SELECT ... TO erp_ai_ro`
   with `migrationBuilder.Sql(...)`. Also describe the table in `ai-service/app/schema.py` and
   allow-list it in `ai-service/app/sql_guard.py`.
4. **Apply it.**
   ```bash
   make migrate                                  # development; add ENV=production for prod
   # or, without Docker:
   ASPNETCORE_ENVIRONMENT=Development    ConnectionStrings__Postgres="Host=...;Port=...;Database=...;Username=...;Password=...;SSL Mode=Require" \
   AI_DB_PASSWORD=... \
   dotnet run --project backend/src/Erp.Api -- --migrate --seed
   ```
5. Commit the entity changes **and** the migration files together.

Undo the last migration that has **not** been applied: `dotnet ef migrations remove --project backend/src/Erp.Api`.
Roll back an applied one: `dotnet ef database update <PreviousMigrationName> --project backend/src/Erp.Api`
(uses `ConnectionStrings__Postgres` from the environment).

### How migrations run

| Context | How |
|---|---|
| docker compose | `migrator` service (`dotnet Erp.Api.dll --migrate`, seeding per `SEED_DEMO_DATA`) runs before `api` / `ai-service` |
| Kubernetes / prod | Run the API image once as a Job with `--migrate` before rolling out pods. Don't migrate from every replica. |
| Local `dotnet run` / tests | Set `Database__MigrateOnStartup=true` (and `Database__SeedDemoData=true` for demo data) |

`--seed` is idempotent. It skips seeding if the demo org already exists. It creates two tenants:
*Demo Corp* (200 customers, 100 products, 1000 orders) and *Other Tenant Ltd* (1 customer, used by
tests to prove tenant isolation).

The migration creates `erp_ai_ro` as a `NOLOGIN` role that holds the AI's grants, so no password is
ever committed. The migrator then sets up `AI_DB_USER`:

- If it is `erp_ai_ro` (a server only this environment uses), it enables login on that role.
- Otherwise (e.g. `erp_ai_ro_dev`), it creates that login role as a member of `erp_ai_ro`, sets its
  password and limits, and restricts `CONNECT` on the database to that environment.

---

## Configuration reference

| Variable | Used by | Purpose |
|---|---|---|
| `APP_ENV` | compose, ai-service | `development` / `production`. Sets the compose project name and AI service behaviour. |
| `ASPNETCORE_ENVIRONMENT` | api, migrator | `Development` / `Production`. Selects `appsettings.<Env>.json` and the guard rails. |
| `SEED_DEMO_DATA` | migrator | `true` seeds demo tenants (dev only) |
| `CORS_ORIGINS` | api, ai-service | Comma-separated allowed browser origins |
| `HTTP_PORT` | nginx | Host port for the stack |
| `API_REPLICAS` / `AI_REPLICAS` | compose | Pod counts |
| `COMPOSE_PROFILES` | compose | `localdb` starts a local Postgres container; empty for managed Postgres |
| `POSTGRES_HOST` / `PORT` / `DB` / `USER` / `PASSWORD` | api, migrator, ai-service | Database server. The API user owns the schema. |
| `POSTGRES_SSLMODE` | api, migrator, ai-service | `require` for Aiven/cloud, `disable` for local |
| `API_DB_POOL_SIZE` | api | Npgsql max pool size per pod |
| `DB_POOL_MIN` / `DB_POOL_MAX` | ai-service | asyncpg pool size per pod |
| `AI_DB_USER` / `AI_DB_PASSWORD` | ai-service, migrator | This environment's read-only AI login. The migrator creates it and sets its password. |
| `JWT_SECRET` / `JWT_ISSUER` / `JWT_AUDIENCE` | api, ai-service | Shared HS256 JWT settings (secret ≥ 32 bytes) |
| `GROQ_API_KEY` / `GROQ_MODEL` | ai-service | Groq API key and model (default `openai/gpt-oss-120b`; must support tool calling). Empty key = Groq not offered |
| `LOCAL_LLM_BASE_URL` / `LOCAL_LLM_MODEL` | ai-service | Optional model on your own machine via an OpenAI-compatible server, e.g. Ollama `http://localhost:11434/v1` + `qwen2.5:7b`. Empty URL = not offered. See [Local LLM](#local-llm-groq-or-a-model-on-your-machine) |
| `LOCAL_LLM_API_KEY` / `LOCAL_LLM_MAX_TOKENS` / `LOCAL_LLM_MAX_CONCURRENCY` / `LOCAL_LLM_TIMEOUT_SECONDS` | ai-service | Local server key if it wants one (default `local`), completion cap (2048), parallel generations (2), per-call timeout (300 s) |
| `LLM_PROVIDER` | ai-service | Default model when the user doesn't pick one: `groq` (default) or `local`. Production refuses to start if the default isn't configured |
| `LLM_MAX_TOKENS` / `LLM_MAX_CONCURRENCY` | ai-service | Completion token cap incl. reasoning (default 4096); concurrent LLM calls per pod (default 64) |
| `REDIS_URL` | ai-service | Rate limits + answer cache |
| `GRPC_PORT` | ai-service | Internal gRPC port for the API (default `50051`, `0` = off). Private network only, never published |
| `AiService__Transport` | api | How the API reaches the AI service: `grpc` (default, private network) or `http` (REST `/ai/chat`, e.g. its public HTTPS URL when the private network can't reach it, as on Render's free plan) |
| `AiService__GrpcUrl` | api | AI service gRPC address (`Transport=grpc`): `http://host:50051`, or `dns:///host:50051` to round-robin across replicas |
| `AiService__BaseUrl` | api | AI service origin (`Transport=http`), e.g. `https://erpwithfastapi-ai.onrender.com`. Must be `https://` in Production |
| `AiService__TimeoutSeconds` | api | Deadline for one AI question (default 90; 300 in Development and in `run-local.sh` when a local model is set) |
| `AI_TIMEOUT_SECONDS` | `run-local.sh` | Sets `AiService__TimeoutSeconds` for the API it starts (default 90, or 300 when `LOCAL_LLM_BASE_URL` is set) |
| `Database__MigrateOnStartup` / `Database__SeedDemoData` | api | Migrate/seed when the API boots (dev/tests only) |
| `Jwt__AccessTokenMinutes` | api | Access-token lifetime (default 15) |
| `Auth__SessionDays` | api | Login session lifetime (default 14) |
| `Auth__ActiveCheckCacheSeconds` | api | How long a session-active check is cached (default 30) |
| `Auth__RetainEndedSessionsDays` | api | Keep ended sessions this long before cleanup (default 30) |
| `SESSION_CHECK_TTL_SECONDS` | ai-service | How long the AI caches a session-active check (default 30) |
| `SMTP_HOST` / `SMTP_PORT` | api | Mail server for new-device sign-in alerts (`smtp.gmail.com` / `587`). Empty host = alerts are only logged |
| `SMTP_USERNAME` / `SMTP_PASSWORD` | api | SMTP login. Gmail: the Gmail address + an App Password (needs 2-Step Verification) |
| `EMAIL_FROM` / `EMAIL_FROM_NAME` | api | Sender address (default `SMTP_USERNAME`) and display name (default `ERP Platform`) |
| `RAZORPAY_KEY_ID` / `RAZORPAY_KEY_SECRET` / `RAZORPAY_WEBHOOK_SECRET` | api | Razorpay account that collects plan payments. Empty = simulated in Development, off elsewhere. Production refuses test keys |
| `RAZORPAY_ALLOW_TEST_KEYS` | api | `true` lets Production start with `rzp_test_` keys, for a demo site without real customers: no money is collected and anyone can get a paid plan with Razorpay's test details. Default off |
| `APP_URL` | api | Web app address the payment page returns to (default: the first CORS origin) |
| `Billing__ProPrice` / `Billing__ProMaxPrice` / `Billing__GstPercent` / `Billing__PeriodDays` | api | Plan prices before GST (999 / 2499), GST (18) and length (30 days). Payments already started keep their price |
| `GSP_BASE_URL` / `GSP_SANDBOX` | api | ClearTax API address (https) for e-invoices and e-way bills; `GSP_SANDBOX=true` marks documents as test ones (default: when the address contains "sandbox" or "staging") |
| `LOGIN_ALERTS_ENABLED` | api | `false` turns new-device sign-in emails off (default `true`) |

---

## Authentication: login sessions and roles

### New-device sign-in alerts
After a successful password sign-in the API compares the device (app/browser family + OS from the User-Agent,
e.g. "Chrome on Windows" or "ERP Desktop app on Windows"; browser updates don't count) with the user's other
sessions still on record (ended sessions are kept `Auth__RetainEndedSessionsDays`, default 30). A device not
among them gets an email to the user's own address with the device, IP address and time
(`Services/LoginAlertService.cs`). No email on registration or an account's first sign-in. Emails are queued
and sent in the background (`Services/Email.cs`), so SMTP problems never slow down or break a login.

Local `dev.sh` reads the SMTP settings from .NET user secrets (no file in the repo):

```bash
cd backend/src/Erp.Api
dotnet user-secrets set Email:Host smtp.gmail.com
dotnet user-secrets set Email:Username you@gmail.com
dotnet user-secrets set Email:Password "<16-character app password>"
```

`run-local.sh` and docker compose read `SMTP_*` from `.env.<mode>`; on Render set `SMTP_USERNAME` and
`SMTP_PASSWORD` on the API service.

### Two-factor sign-in (authenticator app)
Every user can turn it on in **Settings › Two-factor sign-in** (web and desktop). The codes are TOTP (RFC 6238:
HMAC-SHA1, 6 digits, 30 s), so any authenticator app works (Google/Microsoft Authenticator, 1Password, Authy).
The code lives in `Services/TwoFactor.cs`.

1. `POST /api/account/two-factor/setup` stores a new secret in `users.two_factor_secret` and returns it with an
   `otpauth://` URI. The UI draws the QR code itself (npm `qrcode`), so the secret never goes to a QR service.
2. `POST /api/account/two-factor/enable` with a first code turns it on and returns **10 recovery codes**,
   shown once. Only their SHA-256 hashes are stored, and each one works once.
3. After that, `POST /api/auth/login` with the right password but no `code` answers `200 { "twoFactorRequired": true }`
   with no session and no cookie. The client sends the same login again with `code`, which can be an app code
   or a recovery code.

Rules: ±1 time step of clock drift is accepted. A code can't be used twice (`two_factor_last_step`). Wrong codes
count toward the same lockout as wrong passwords (`LoginThrottle`). Turning 2FA off needs the password and a code.
A superior can **Reset 2FA** for someone who lost their phone (Settings › Users), which also signs that person out.
The issuer name in the authenticator app is `Auth:TwoFactorIssuer` (default `ERP Platform`). The secret is stored
in plain text, as ASP.NET Identity stores its authenticator keys. The AI role can't read `users`.

**Remember this device for 30 days.** The code step has this checkbox. When it's ticked, login sends
`rememberDevice: true` with the code. The API stores the SHA-256 hash of a random token in `trusted_devices` and sets
it as the HttpOnly cookie `erp_2fa_trust` (`Path=/api/auth`, `SameSite=Strict`, expires with the row). The cookie is
kept on sign-out, and the next login from that browser skips the code for that user only. The password is always
checked. The desktop app keeps the token OS-encrypted in `trusted-device.bin`, next to `session.bin`. All of a user's
remembered devices are forgotten when 2FA is turned off or reset, when the password is changed or reset, or with
**Forget all remembered devices** in Settings › Two-factor sign-in (`DELETE /api/account/two-factor/trusted-devices`).
Length: `Auth:TwoFactorRememberDays` (default 30; 0 turns the feature off). Expired rows are removed by the session
cleanup job.

**Reopen where you left off.** Both apps remember each user's last page (path only, in `localStorage`, see
`components/lastPage.ts`). After a sign-in, or when the app loads on the start page with a session still active, the
user goes back there. With nothing remembered, the Dashboard opens. A direct link (a bookmark, or the page that sent
the user to the login) wins over the remembered page. Page rights are still checked when the page opens.

### Settings screen
`/settings` is open to every signed-in user (gear icon in the top bar). It has no page right of its own.

| Tab | Who | What |
|---|---|---|
| Profile | everyone | Own name, and own email (needs the current password) |
| Password | everyone | Change own password; your other devices are signed out |
| Two-factor sign-in | everyone | Set up, turn off, new recovery codes |
| Users | Update on `settings-users` | Edit people **below** you: name, email, role, new password, reset 2FA |
| Pages | Read on `master-pages` | The Pages master. Its menu group (Master › Settings) is no longer in the side menu; `/master/pages` redirects here |

The gear icon stays in the top bar at every screen width, including the mobile header next to the menu button.
Groups listed in `SETTINGS_GROUPS` (`components/menu.ts`) are left out of the side menu.

`settings-users` (page id 51) is a rights-only entry like `messages-senior`. It never appears in the menu.
By default Admin and Manager have Update on it; User doesn't, and SuperAdmin has everything. On top of that
right, `MasterService` enforces the hierarchy: **SuperAdmin edits everyone, Admin edits Managers and Users, Manager
edits Users**. Nobody edits their own account or a same-level account there. A new password or role signs the
user out everywhere. To take the Users tab away from a role or a person, remove Update on "Edit Users (Settings)"
in Role Rights or User Rights.

### Roles (stored in the database)

| Table | Contents |
|---|---|
| `roles` | `id`, `name` (unique), `description`. Seeded by migration: `1 = Admin`, `2 = User`, `3 = SuperAdmin`, `4 = Manager`. |
| `users.role_id` | FK → `roles.id` (one role per user) |

- Seed rows are defined in code (`RoleConfiguration.HasData`). To add a role, add a row there (plus a
  constant in `Domain/Roles` if code checks it) and run `make migration name=AddXRole`.
- The role name goes into the JWT `role` claim and is enforced with `[Authorize(Roles = Roles.Admin)]`.
- It is re-read from the database at every login and every token refresh.

### Sessions

Every sign-in creates a row in **`user_sessions`** (one per device):

| Column | |
|---|---|
| `refresh_token_hash` | SHA-256 of the refresh token. The token itself is never stored. |
| `previous_refresh_token_hash` | The token before the last rotation, used to detect stolen-token reuse |
| `created_at`, `last_seen_at`, `expires_at` | Absolute lifetime `Auth:SessionDays` (default 14 days) |
| `revoked_at`, `revoked_reason` | `logout`, `logout_others`, `revoked_by_user`, `role_changed`, `refresh_token_reuse` |
| `ip_address`, `user_agent` | Shown in the "your devices" list |

```
login ──▶ user_sessions row ──▶ Set-Cookie: erp_refresh=<random>  (HttpOnly, SameSite=Strict, Path=/api/auth, Secure on HTTPS)
      ├─▶ Set-Cookie: erp_bind=<secret>      (HttpOnly, SameSite=Strict, Path=/, Secure on HTTPS)
      ├─▶ access token (JWT, 15 min, contains "sid" and "bnd" = SHA-256 of erp_bind)
      │     web app:          Set-Cookie: erp_session=<JWT>  (HttpOnly, SameSite=Strict, Path=/, Secure on HTTPS)
      │     desktop, scripts: "accessToken" in the body, sent back as Authorization: Bearer
      └─▶ body: { user, sessionId, sessionExpiresAt }

every API call:  JWT signature + expiry  AND  erp_bind cookie matches "bnd"  AND  session "sid" still active (cached 30 s in Redis)
AI service:      same JWT check          AND  session_is_active(sid, user) (cached 30 s in Redis)
access token expires ──▶ client gets 401 ──▶ POST /api/auth/refresh (cookie) ──▶ new JWT + rotated cookie ──▶ retry
logout / revoke ──▶ revoked_at set ──▶ every token of that session is rejected immediately
```

Properties:

- **The refresh token can't be stolen by XSS.** It lives only in an HttpOnly cookie that is sent only
  to `/api/auth/*`. The access token is short-lived and dies when its session is revoked.
- **The web app holds no token.** Page scripts can't read the session cookie, and Local Storage only has the name and role to
  show (`erp.user`); editing it changes the picture, not the rights. Requests that change data also need the header
  `X-ERP-Client: web`, which another site can't send (CSRF, on top of `SameSite=Strict`).
- **A copied access token is useless elsewhere.** The token works only together with the `erp_bind` cookie of the browser
  that signed in. Pasting a SuperAdmin's session cookie into another user's browser, or a token into Postman or curl gives 401 (API and AI service),
  and the web app then falls back to that browser's own user. Refusals are logged as warnings (`Erp.Api.TokenBinding`).
  To call the API by hand, send both: `curl -H "Authorization: Bearer <token>" -H "Cookie: erp_bind=<value>"`.
  Desktop apps older than 1.7.0 can't send the cookie and still get unbound tokens, so update them.
  Limit: someone who copies *all cookies* from an unlocked computer still gets in; lock screens, and use *Sign out other
  devices* after such an incident.
- **Tabs renew together.** One tab renews the session and the others wait for it (Web Locks, HTTPS or localhost).
- **After an incident: Master › Active Sessions.** Lists everyone signed in (device, IP address, last active). *Sign out* ends one
  session, *Sign out everywhere* all of a user's, *Sign out everyone* all except yours; the last two also forget remembered 2FA
  devices. Every API request checks the session on the server, so the next click of that person fails (the AI service may take up
  to 30 s). Then set a new password (Settings › Users), otherwise whoever knows it can sign in again. Admins can end sessions of
  roles below theirs, a SuperAdmin everyone's. Ended sessions keep the reason `revoked_by_admin`; who did it is in the API log.
- **Rotation with reuse detection.** Every refresh issues a new refresh token. If a rotated-out token is
  replayed more than 30 s later, it is treated as stolen and the whole session is revoked. Concurrent
  refreshes are race-safe: a conditional `UPDATE ... WHERE refresh_token_hash = @old` means only one wins.
- **Role changes take effect immediately.** Changing a user's role signs that user out of every session.
- **Same cost for unknown emails.** Login takes the same time whether or not the email exists, so it
  doesn't reveal which emails are registered.
- **Cleanup.** A background job deletes sessions that ended more than `Auth:RetainEndedSessionsDays` ago.
- **Database access.** The AI role can't read `user_sessions`. It can only call `session_is_active()`,
  which answers yes or no for one session id.

### Endpoints

| Method & path | Auth | Purpose |
|---|---|---|
| `POST /api/auth/register` | – | New organization + its first user (Admin); starts a session |
| `POST /api/auth/login` | – | Starts a session (rate limited per IP). With 2FA on: `{ twoFactorRequired: true }` until `code` is sent |
| `GET /api/account` | token | Own profile + 2FA status (`recoveryCodesLeft`) |
| `PUT /api/account/profile` | token | Own name/email (`currentPassword` needed to change the email) |
| `POST /api/account/password` | token | Change own password; signs out your other sessions |
| `POST /api/account/two-factor/setup` · `/enable` · `/disable` · `/recovery-codes` | token | Two-factor sign-in |
| `GET /api/settings/users` · `GET /api/settings/users/roles` | `settings-users` U | Users you may edit, roles you may give |
| `PUT /api/settings/users/{id}` | `settings-users` U + lower role | Name, email, role, optional new password |
| `DELETE /api/settings/users/{id}/two-factor` | `settings-users` U + lower role | Turn off someone's 2FA (lost phone) |
| `POST /api/auth/refresh` | refresh cookie | New access token; rotates the cookie |
| `POST /api/auth/logout` | token or cookie | Revokes the current session, clears the cookie |
| `GET /api/auth/me` | token | Current user from the token |
| `GET /api/auth/sessions` | token | Your active sessions (`current: true` marks this one) |
| `DELETE /api/auth/sessions/{id}` | token | Sign out one of your devices |
| `GET /api/sessions?search=&page=` | `sessions` read | Everyone's active sessions in the organization |
| `DELETE /api/sessions/{id}` | `sessions` delete | End someone's session |
| `POST /api/sessions/revoke-user/{userId}` | `sessions` delete | End all sessions of a user |
| `POST /api/sessions/revoke-everyone` | `sessions` delete | End all sessions except yours (within the role hierarchy) |
| `POST /api/auth/logout-others` | token | Sign out everywhere except here |
| `GET /api/roles` | token | Roles from the database |
| `GET /api/users` | Admin | Users in your organization |
| `POST /api/users` | Admin | Add a user with a role |
| `PUT /api/users/{id}/role` | Admin | Change a user's role (signs them out everywhere; you can't demote yourself) |

Frontend (`frontend/src/api/client.ts`): on a 401 it calls `/api/auth/refresh` once, with one refresh
shared by concurrent requests, then retries. If the refresh fails, it returns to the login page.
"Sign out" calls `/api/auth/logout`.

> **Use HTTPS in production.** Browsers only send `Secure` cookies over HTTPS. The API sets `Secure`
> when the request arrives over HTTPS, as reported by `X-Forwarded-Proto` from nginx or your load balancer.

## Master module: roles, pages and rights

### Hierarchy (per organization)

| Role | Level | Can manage | Can assign roles |
|---|---|---|---|
| **SuperAdmin** | 100 | Admins, Managers and Users, role defaults of Admin, Manager and User | Admin, Manager, User |
| **Admin** | 50 | Managers and Users | Manager, User |
| **Manager** | 30 | Users (only if given write rights on the Users page; by default it is view-only) | User |
| **User** | 10 | nobody | – |

Manager default rights: what an Admin has, **without Delete** and without User Rights, Role Rights and the
Pages master; the Users list is read-only. Change them in Role Rights like any other role.

- The person who **registers an organization becomes its SuperAdmin**. The migration promoted each
  existing organization's earliest Admin.
- You can only create, edit, delete, or change the rights of users **below** your own level, never your own account.
- **No escalation:** an Admin can only grant rights they hold themselves. Example: an Admin without
  Role Rights access can't give it to a User.
- Changing someone's role signs them out everywhere. Rights changes apply immediately, with no re-login.

### Side menu: Module > Group > Page

The side menu has three levels, stored in `menu_modules` > `menu_groups` > `pages`. All three are
defined in code (`Data/Configurations/DefaultPermissions.cs`) and seeded by migration:

```
Dashboard, AI Assistant, Messages             (top level)
Master          Users > Users, User Rights, Role Rights · Customers > Customers · Vendors > Vendors
                Products > Products · (Settings > Pages: on the Settings screen, not in the side menu)
Inventory       Stock Position > Stock Position · Stock Addition > Stock Addition
Sales           Orders > Sales Orders · Invoices > Sales Invoices
Purchase        Orders > Purchase Orders · Bills > Purchase Bills
Production      Planning > Production Plan · Work Orders > Work Orders
Cash Flow       Receipts > Receipts · Payments > Payments
Inspection      Incoming > Incoming Inspection · Quality > Quality Checks
Human Resource  Employees > Employees · Attendance > Attendance
Reports         Analytics > Analytics · Sales > Sales Report · Inventory > Stock Report
```

Analytics (page 48) was top level until `MoveAnalyticsUnderReports` moved it to the Reports › Analytics group
(id 905). Its route stays `/analytics`. Rights-only entries (`messages-senior`, `settings-users`) never appear in the menu.

- The menu is built per user from their rights. Pages they can't see are hidden, and so are groups and
  modules left with no pages.
- Pages with `is_implemented = false` show a **Coming soon** screen. They are already in the rights
  matrix, so access can be granted before the screen exists.
- **Responsive:** on screens 900px wide or less, the sidebar becomes a slide-in drawer behind the ☰
  (hamburger) button. It closes on navigation, on a backdrop tap, or with Escape. Touch targets are ≥ 44px.

**To add a page:**
1. Add a `PageKeys` constant.
2. Add a `P(...)` row with a **new id** (never reuse or renumber ids) in the right group, and add its
   default rights in `Matrix`. Add a `G(...)`/module row first if the group or module is new.
3. Run `make migration name=AddXyzPage` and apply it. The page appears in the menu (as Coming soon)
   and in the rights grids.
4. When the screen is built, set `implemented: true` and add its `<Route>` in `frontend/src/App.tsx`.
   Protect its API with `[RequirePage(PageKeys.Xyz, PageAction.…)]`.

### Pages master and the six rights

Every screen is a row in **`pages`** (see the menu above); rights are granted per page.

| Right | Meaning |
|---|---|
| `isVisible` | Shows in the menu |
| `canRead` | Open the page / `GET` its API |
| `canWrite` | Create (`POST`) |
| `canUpdate` | Edit (`PUT`/`PATCH`) |
| `canDelete` | Delete (`DELETE`) |
| `isRestricted` | **Hard block**: page hidden and every API call returns 403, whatever the other rights say. Turn it off to restore them. |

### Where rights come from (first match wins)

1. **User override** (`user_page_permissions`): set in Master > User Rights.
2. **Organization role default** (`role_page_permissions` with `organization_id`): set in Master > Role Rights.
3. **System role default** (`role_page_permissions` with `organization_id IS NULL`): seeded from code.
4. Otherwise no rights. **SuperAdmin always has every right.**

One SQL function, `effective_page_permissions(user)`, implements these rules. Both the API and the
AI service use it, so they can't disagree.

### Enforcement

- **API:** `[RequirePage(PageKeys.Products, PageAction.Write)]` on each endpoint (dynamic policy + handler).
  Rights are cached per user and invalidated for the whole organization on any change.
- **AI chatbot:** needs `canRead` on *AI Assistant*. It can only query tables for pages the user can read
  (`customers` → Customers, `orders`/`order_items` → Orders, `products` → Products, `org_users` → Users).
  The answer cache is keyed by those rights, so users with different rights never share an answer.
- **UI:** the menu, route guards and buttons follow `GET /api/me/permissions`. This is convenience only;
  the API is the real check.

### Endpoints

| Method & path | Page right needed | |
|---|---|---|
| `GET /api/me/permissions` | – | Your effective rights (menu) |
| `GET /api/roles`, `GET /api/roles/assignable` | – | All roles / roles you may assign |
| `GET /api/users` · `POST` · `PUT /{id}/role` · `DELETE /{id}` | master-users read · write · update · delete | Plus hierarchy rules |
| `GET /api/master/pages` | master-pages read | Pages master |
| `GET`/`PUT /api/master/users/{id}/rights` | master-user-rights read / update | Body: `{ items: [{ pageId, useDefault, rights }] }` |
| `GET`/`PUT /api/master/roles/{roleId}/rights` | master-role-rights read / update | Org defaults for a role |
| `GET /api/analytics?days=30\|90\|365` | analytics read | Sales analytics: KPIs vs the previous period, revenue trend (daily; monthly for 365), orders by status, top products / customers / cities / categories. Excludes cancelled orders (except the status breakdown); cached 60 s per organization and range. Used by the Analytics page and by the Dashboard's "Sales analytics" section, which is only shown to users with read on Analytics. |

Default matrix (system): **Admin** has full rights on the business pages, Users (all), User Rights
(read/update), Pages (read) and Analytics (read), with no Role Rights. **User** has read on Dashboard, Products and
AI Assistant, read/write/update on Customers and Orders, and nothing in Master. Change it in
`DefaultPermissions.cs` plus a migration, or per organization in Master > Role Rights.

Demo logins (fresh database): `admin@demo.com` / `Admin@123` (SuperAdmin), `manager@demo.com` /
`Manager@123` (Admin), `lead@demo.com` / `Lead@12345` (Manager), `staff@demo.com` / `Staff@1234` (User).
For GSTR-1, Tally and bank transactions: `gst@demo.com` / `Gst@12345` (SuperAdmin of its own organization on Pro Max).

## Inventory module

Modelled on the usual ERP design (ERPNext's Warehouse, Stock Entry, Stock Ledger Entry and Bin; moving-average
valuation), written for this code base.

| Screen | Route | Page key | What it does |
|---|---|---|---|
| Units of Measure | `/master/uom` | `uom` | NOS, KG, BOX… set on products |
| Stores | `/master/stores` | `stores` | Warehouses. One is the default (**Main Store**, created automatically) |
| Categories | `/master/categories` | `categories` | The names items' category is picked from. Items keep the name (`products.category`): a new name typed on an item is added here, a rename is written to the items, an inactive one can't be given to more items, one with items can't be deleted |
| HSN / SAC Codes | `/master/hsn-codes` | `hsn-codes` | 4–8 digit codes (99… = SAC, services) with their GST %. Picking one on an item fills its GST %; a changed rate can be applied to the items with that code; a code typed on an item is added at the item's GST % |
| Stock Entries | `/inventory/stock-addition` | `stock-addition` | Receipt / Issue / Transfer documents: Draft → Submitted → Cancelled |
| Stock Position | `/inventory/stock-position` | `stock-position` | Quantity, valuation rate and value per item and store; low-stock filter |
| Stock Ledger | `/reports/stock` | `stock-report` | Every movement with the balance and value after it |

**How stock moves.** Nothing changes stock except the posting service
([StockPosting.cs](backend/src/Erp.Api/Services/StockPosting.cs)). It locks the affected `stock_balances` rows in a
fixed order (no deadlocks), refuses to take any store below zero, writes one immutable `stock_ledger_entries` row
per movement, and keeps `products.stock_quantity` equal to the sum over all stores. It is used by:

- **Stock entries**, on submit. Cancelling reverses the entry's ledger rows at the rates they were posted at, and is
  refused if that stock has since been used.
- **Sales orders**, which issue from the default store. An order fails if the default store is short, even when
  other stores hold stock.
- **Products**: opening stock on create, and a changed stock figure on edit (posted as a Product Adjustment).
- **First use per organization**, which creates the Main Store and posts every product's existing stock as Opening,
  valued at the unit price.

**Valuation (moving average).** Receipt: new rate = (value before + qty × rate) / (qty before + qty). Issue and transfer
go out at the current rate. A store that reaches zero quantity has zero value.

**Rights.** Read = list and view · Write = create a draft · Update = edit a draft and **Submit** · Delete = delete a
draft and **Cancel**. Defaults: Admin has everything; User can read Stock Position, Stock Ledger, Units and Stores.
Lookups that several screens need (`/api/stock/stores`, `/uoms`, `/items`) accept read on any of those pages
(`[RequireAnyPage]`).

| Method & path | Right |
|---|---|
| `GET/POST /api/uoms`, `PUT/DELETE /api/uoms/{id}` | uom read / write / update / delete |
| `GET/POST /api/stores`, `PUT/DELETE /api/stores/{id}` | stores read / write / update / delete |
| `GET /api/stock-entries?status&type&page`, `GET /{id}` | stock-addition read |
| `POST /api/stock-entries` · `PUT /{id}` · `POST /{id}/submit` | write · update · update |
| `DELETE /api/stock-entries/{id}` · `POST /{id}/cancel` | delete · delete |
| `GET /api/stock/position?storeId&search&lowOnly&page` | stock-position read |
| `GET /api/stock/ledger?productId&storeId&from&to&page` | stock-report read |

Next modules (planned, one at a time): Purchase (Vendors, Purchase Orders, Goods Receipt, Bills), Delivery Challans,
Accounts, and HR. Purchase documents will post stock through the same service.

### Excel upload of masters

**Master › General › Excel Upload** (`/master/excel-upload`, page `master-upload`; Admins and Managers) adds and changes many records at once. The
screens of the masters link to it ("Upload from Excel").

1. Choose the master (Items, Customers, Vendors, HSN / SAC Codes, Materials, Processes, Machines) and download the empty sheet, or one with the current
   data to change many records in Excel. Needed columns are blue and marked `*`; the second sheet explains every column, and columns with fixed values
   have a drop-down.
2. Choose the filled file. It is only **checked**: errors come with their row and column, and new and changed records are listed with what changes.
3. **Import** saves it. All rows or none: one error, and nothing is saved.

- A record is found by its SKU or code, customers and vendors by name (ignoring capitals). Records that are there already are left alone unless
  *Change records that are already there* is ticked; then filled cells replace what is there and **blank cells change nothing**.
- The rules are those of the master's own screen, and so are the rights: Write on that page to add, Update to change, Read to download the data.
- A category or HSN / SAC code an item uses and the masters don't have is added; units, materials and processes must exist. A new item without a GST %
  takes the rate of its code. *Opening stock* only counts for new items (default store, at the opening rate, else the standard cost, else the sales price).
- Warnings don't stop an import: a GSTIN with a wrong check character or from another state, or one that another customer has too.
- Own files work too: the headers may be in any order, common other names are understood ("Unit price", "GST No"), and unknown columns are listed and
  ignored. Limits: `.xlsx`, 3 MB, 5,000 rows, no password. What Excel does to long numbers, dates and leading zeros is reported, not guessed.

## Sales flow: Customer P.O. → Production → Invoice

Make-to-order: a customer sends a purchase order, we produce it, then invoice (and print) it.

| Screen | Route | Page key | What it does |
|---|---|---|---|
| Items | `/master/items` | `products` | Item master: type (Finished Good / Semi-Finished / Raw Material / Consumable), HSN, GST %, price, standard cost, reorder level, lead time, drawing no., active |
| Customers | `/master/customers` | `customers` | Billing details: GSTIN, address, state, PIN, contact, payment terms (days) |
| Checklists | `/master/checklists` | `checklists` | Master › General: questions of the feasibility study, contract review and risk analysis; "Add standard questions" seeds a starter set |
| Currencies | `/master/currencies` | `currencies` | Master › General: foreign currencies (3-letter code, not INR) and their ₹ rate per date ("Currency Today"); export invoices take the latest rate on or before their date |
| Terms & Conditions | `/master/terms` | `terms` | Master › General: standard payment terms (offered on quotations, proforma invoices, purchase orders) and delivery terms (quotations, purchase orders); documents copy the text |
| Rejection Reasons | `/master/rejection-reasons` | `rejection-reasons` | Master › General: offered on Incoming Inspection, which copies the text |
| Machine Register | `/maintenance/machines` | `machines` | Maintenance: machine no. (unique), process, make / model / serial no., capacity, location, installed on; a process with machines can't be deleted |
| Leads | `/sales/leads` | `leads` | Prospects (`LD/001/2026-27`) with follow-up dates: New → Contacted → Qualified → **Converted** (creates or links a customer) / Lost |
| Customer Enquiries | `/sales/enquiries` | `enquiries` | What a customer asks a price for (`EN/001/2026-27`; master items or described ones, target rate) + **feasibility study**; Open → Quoted / Regretted |
| Quotations | `/sales/quotations` | `quotations` | Prices offered (`QT/001/2026-27`), from a feasible enquiry or not; authorized in Planning › Authorisation, then Won (a Customer P.O. made from it) / Lost |
| Customer P.O. | `/sales/customer-po` | `customer-pos` | The customer's order: Draft (waits for approval) → **Confirmed** when authorized in Planning › Authorisation (then contract review and risk analysis checklists) → Completed (all invoiced) / Cancelled. A confirmed P.O. can be **amended** (reason required): it stays Confirmed but is on hold until Amendment n is authorized again; lines with documents keep their item and can't drop below what is done; each amendment keeps the version it replaced |
| Materials | `/master/materials` | `materials` | Master › Engineering: material grades (EN8, SS304…) with standard and density; an item names its grade (`products.material_id`); one with items can't be deleted |
| Processes | `/master/processes` | `processes` | Master › Engineering: operations (TURN, MILL, HT…), In-house or Subcontract, with an hourly rate that costs BOM routings; one on a BOM can't be deleted |
| Bills of Materials | `/production/bom` | `bill-of-materials` | A Finished / Semi-Finished item's components (decimal qty + scrap %) and routing (process, set-up min per batch, cycle min per unit) for a batch quantity, with an estimated cost (components at standard cost, processes at their rate). Revisions: Draft → **Active** (one per item; activating makes the previous one Obsolete) → Obsolete; *New revision* copies any revision into a draft. An item can't be inside its own tree (checked through active sub-assembly BOMs) |
| Work Orders | `/production/work-orders` | `work-orders` | Production for a P.O. line (or for stock): Draft → Submitted ("Completed") → Cancelled. **Fill from BOM** sets the materials from the item's active BOM: qty × (1 + scrap %) × WO qty / batch, rounded up |
| Delivery Challans | `/sales/delivery-challans` | `delivery-challans` | Goods of a confirmed P.O. leave the store (`DC/001/2026-27`): Draft → Submitted → Cancelled; **Create invoice** bills it |
| Proforma Invoices | `/sales/proforma-invoices` | `proforma-invoices` | Payment request for a confirmed P.O. (`PI/001/2026-27`): P.O. rates and GST, advance %, valid until; Draft → Issued → Cancelled, no stock; **Print** at `/sales/proforma-invoices/{id}/print` |
| Sales Invoices | `/sales/invoices` | `sales-invoices` | Tax invoice, usually from a P.O.: Draft → Submitted ("Issued") → Cancelled; **Print** at `/sales/invoices/{id}/print`. **New export invoice** (`?type=Export`): currency, exchange rate, LUT (no GST) or IGST, ports, country, shipping bill; lines priced in the currency, ₹ rate = foreign rate × exchange rate |
| Credit Notes | `/sales/credit-notes` | `credit-notes` | What we owe a customer back on issued invoices (`CN/001/2026-27`): **Sales Return** (goods back into a store at the invoice's cost rate) or **Rate Difference** (no stock); Draft → Submitted → Cancelled; a live note blocks the invoice's cancel; **Print** at `/sales/credit-notes/{id}/print` |
| Labour Work Orders | `/sales/labour-work-orders` | `labour-work-orders` | Job work: a customer's material received against their challan (`LW/001/2026-27`, the "GRN cum DC"), with the process and labour rate per line; Draft → Received → Completed (all returned) / Cancelled. **No stock moves**: the material stays the customer's |
| Labour Delivery Challans | `/sales/labour-challans` | `labour-challans` | The worked material going back (`LDC/001/2026-27`) against one labour work order; Draft → Submitted → Cancelled (not while a labour invoice bills it) |
| Labour Work Invoices | `/sales/labour-work-invoices` | `labour-work-invoices` | The labour charge for one submitted labour challan (`LI/001/2026-27`), order rate / GST / SAC; Draft → Issued → Cancelled; **Print** at `/sales/labour-work-invoices/{id}/print` |
| Stock Details | `/inventory/stock-details` | `stock-details` | Per item: on hand, committed to P.O.s, available, in production, reorder status; item page with stores, P.O.s and movements |
| Settings › Company | `/settings/company` | (SuperAdmin/Admin) | Company name, address, state, GSTIN printed on invoices |

**Documents and numbers.** `CPO-00001`, `WO-00001`, `SI-00001` per organization (`document_series`). Only drafts can be
edited or deleted. Each P.O. line keeps `produced_qty` and `invoiced_qty`; work orders and invoices row-lock the P.O.
(`FOR UPDATE`) before changing them, then lock stock balances, so concurrent documents can't over-produce or over-invoice.

**Stock.** All through `IStockPosting.PostAsync`, reversed on cancel like stock entries:
- *Work order submit*: each material goes out of the material store at the moving average, then the finished item comes
  into the output store at (materials consumed + labour/overhead) / quantity (`StockMovement.RateFromConsumed`, one
  locked batch). A P.O. line can't be produced beyond its ordered quantity. Cancel is refused once the goods are sold.
- *Invoice submit*: the items leave the chosen store at the moving average (cost of goods is recorded per line); P.O.
  lines can't be invoiced beyond what was ordered; the P.O. becomes Completed when every line is fully invoiced.
  Cancelling an invoice returns the stock and re-opens the P.O.
- *Delivery challan submit*: the goods leave the chosen store at the moving average and the P.O. lines' `dispatched_qty`
  goes up (lock order challan, then P.O.). An invoice made from the challan moves **no** stock: it bills the challan's
  lines (≤ dispatched − already invoiced on that challan) at the P.O. rate and takes the challan's cost. A direct P.O.
  invoice dispatches as it bills, so it can only take what no challan has dispatched. A challan can't be cancelled once
  invoiced; a P.O. can't be cancelled while a challan is live. Committed stock = ordered − dispatched.
- The old Sales Orders screen (`orders`) still issues stock directly on create; the P.O. flow does not touch it.

**Tax.** Line: taxable = qty × rate − discount %, GST = taxable × GST %; grand total rounded to the rupee (round-off
shown). Company state ≠ customer state (both set) → IGST, otherwise CGST + SGST (half each). Customer name, address,
state and GSTIN are copied onto the invoice when it is saved and again when it is issued, so a print never changes.
Amount in words uses Indian numbering (lakh, crore).

**Rights** follow the stock-entry convention (Read · Write = draft · Update = edit, Confirm/Submit · Delete = delete
draft, Cancel). Defaults: Admin everything (Manager without Delete); User: Customer P.O. `VRWU` and Stock Details `VR`,
no Work Orders or Sales Invoices; Delivery Challans `VRWU`. `GET /api/customer-pos/{id}` is also readable with `work-orders`,
`delivery-challans` or `sales-invoices` (they are raised from it); pickers `GET /api/sales/lookups/customers` and `/open-pos` accept any of the sales pages.

| Method & path | Right |
|---|---|
| `GET/POST /api/leads` (`?status&followUpDue&search`), `PUT/DELETE /{id}`, `POST /{id}/lost`, `POST /{id}/convert` | leads (convert to a new customer also needs customers write) |
| `GET/POST /api/enquiries` (`?status&feasibility&customerId&search`), `PUT/DELETE /{id}`, `PUT /{id}/feasibility`, `POST /{id}/regret` | enquiries (feasibility and regret = update; `GET /{id}` also quotations read) |
| `GET /api/checklists?kind&activeOnly` · `POST` · `PUT/DELETE /{id}` · `POST /standard` | checklists, enquiries or customer-pos read · checklists write · update/delete · write |
| `GET/POST /api/quotations`, `PUT/DELETE /{id}`, `POST /{id}/lost`; `POST /api/approvals/quotation/{id}/approve` · `/reject` | quotations (same pattern) · authorisation update |
| `GET /api/customer-pos?status&approval&customerId&search&page`, `GET /{id}` | customer-pos read (`GET /{id}` also authorisation read) |
| `POST /api/customer-pos` · `PUT /{id}` · `DELETE /{id}` · `POST /{id}/cancel` | write · update · delete · delete |
| `POST /api/approvals/customer-po/{id}/approve` · `/reject` (authorizing confirms the P.O., or releases a pending amendment) | authorisation update |
| `PUT /api/customer-pos/{id}` on a confirmed P.O. = amendment (`amendmentReason`, lines with `lineId`); `GET /{id}` returns `amendments` (before / after) | customer-pos update |
| `PUT /api/customer-pos/{id}/contract-review` · `PUT /{id}/risk-analysis` (confirmed P.O.: checklist answers + result) | customer-pos update |
| `GET/POST /api/materials`, `PUT/DELETE /{id}` · `GET/POST /api/processes`, `PUT/DELETE /{id}` | materials · processes (`GET` also products / bill-of-materials read) |
| `GET/POST /api/machines`, `PUT/DELETE /{id}` | machines |
| `GET/POST /api/terms` (`?kind&activeOnly`), `PUT/DELETE /{id}` · `GET/POST /api/rejection-reasons`, `PUT/DELETE /{id}` | terms (`GET` also quotations / proforma-invoices / purchase-orders read) · rejection-reasons (`GET` also incoming-inspection read) |
| `GET/POST /api/boms` (`?status&productId&search&page`), `GET/PUT/DELETE /{id}`, `POST /{id}/activate` · `/obsolete` · `/revise` | bill-of-materials (activate/obsolete = update, revise = write, delete = draft only) |
| `GET /api/boms/requirements?productId&quantity` (active BOM scaled to a work order) | bill-of-materials or work-orders read |
| `GET/POST /api/work-orders`, `PUT/DELETE /{id}`, `POST /{id}/submit`, `POST /{id}/cancel` | work-orders (same pattern) |
| `GET/POST /api/delivery-challans` (`?status&customerPoId&toInvoice&search`), `PUT/DELETE /{id}`, `POST /{id}/submit`, `POST /{id}/cancel` | delivery-challans (same pattern; `GET` also sales-invoices read) |
| `GET/POST /api/proforma-invoices` (`?status&customerPoId&search`), `PUT/DELETE /{id}`, `POST /{id}/submit` (issue), `POST /{id}/cancel` | proforma-invoices (same pattern) |
| `GET/POST /api/sales-invoices`, `PUT/DELETE /{id}`, `POST /{id}/submit`, `POST /{id}/cancel`, `GET /{id}/print` | sales-invoices (same pattern; print = read) |
| `GET /api/stock/details?search&itemType&attention&page`, `GET /api/stock/details/{productId}` | stock-details read |
| `GET /api/products/{id}`, `GET /api/products?search&itemType` · `PUT /api/customers/{id}` | products read · customers update |
| `GET /api/company` · `PUT /api/company` | any signed-in user · SuperAdmin/Admin |

**AI assistant.** Migration `ExposeSalesFlowToAi` adds row-level security and `SELECT` for `erp_ai_ro` on the six sales
tables; `ai-service/app/schema.py` describes them and `sql_guard.py` maps them to page rights (`customer-pos` →
`customer_pos`, `customer_po_lines`; `work-orders` → `work_orders`, `work_order_materials`; `sales-invoices` →
`sales_invoices`, `sales_invoice_lines`), so people only get answers about documents they can open. Migration
`ExposePurchaseEngineeringLabourToAi` does the same for `vendors` (a column grant: bank name, account no., IFSC and PAN stay
unreadable, so the AI must name columns), `purchase_orders` / `_lines`, `goods_receipts` / `_lines`, `materials`,
`processes`, `boms`, `bom_lines`, `bom_operations` and the six labour-work tables, and migration
`ExposePurchaseBillsAndDebitNotesToAi` for `purchase_bills` / `_lines` and `debit_notes` / `_lines`, and
`ExposeCreditNotesAndStoreCreditNotesToAi` for `credit_notes` / `_lines`, `store_credit_notes` / `_lines` and `stores`, and
`ExposeDeliveryChallansAndProformasToAi` for `delivery_challans` / `_lines` and `proforma_invoices` / `_lines`, each behind
its own page right. The
local erp-tiny model (`ml/`) has answer-key questions for them too (vendors, open / unapproved POs, purchases by year or
vendor, pending receipts, GRNs to inspect, rejections, BOM of / where used / routing, items without a BOM, processes,
materials, labour material with us, labour income, challans to invoice, purchase bills by year / vendor / due date, GRNs not
billed, debit notes, rejections returned, net purchases, credit notes, sales returns, net sales, store credit notes by
year / vendor / store, accepted goods not yet in stock, stores, delivery challans, dispatched but not invoiced, P.O.
quantities still to dispatch, proforma invoices, advance asked for).

The desktop app (1.6.0) has the same screens; invoices, Customer P.O.s and work orders print through the system print dialog.

### Print formats (custom print templates)

Print formats are organized like the menu: **Settings › Print templates** (SuperAdmin only; Admins keep Settings ›
Company) starts with four pickers, **Organization › Module › Submodule › Page**, e.g.
*Demo Corp › Sales & Labour Work › Orders › Customer P.O. › Print*. Pages that can print today are **Customer P.O.**,
**Sales Invoices** and **Work Orders**; every other page is listed but greyed out ("no print yet"). A page can have any
number of formats: one is its **default** (none = the built-in layout) and the document's print screen has a **Format**
dropdown to switch to any other format of that page (the choice goes into the URL as `?format=`).

A format is HTML and CSS with [Scriban](https://github.com/scriban/scriban) placeholders, starting from a copy of the
page's built-in layout (`{{ invoice.number }}`, `{{ po.customer_po_no }}`, `{{ work_order.item_name }}`,
`{{ for line in lines }}…{{ end }}`, `{{ value | fmt.money }}`; the tab lists every variable of the chosen page). A
**live preview** next to the editor re-renders a moment after you stop typing, with sample data or one of your recent
documents of that page, and a zoom control; if the template breaks, the last good preview stays and the error is shown.

- **Versions.** Saving creates version n+1 and archives the previous one. Issuing an invoice records the version in use,
  so a reprint never changes (its picker marks that version "issued with"); drafts print with the current default. A
  format that fails to render falls back to the built-in layout with a warning on screen.
- **Built-in layouts.** Invoices have a built-in React layout; Customer P.O. ("Order Acknowledgement") and Work Order
  (job sheet) print their starter template, rendered on the server.
- **Platform admin.** Organizations are isolated tenants, so normally the Organization picker shows only your own. A
  user with `users.is_platform_admin` gets a dropdown of every organization and can manage any organization's formats
  (the API takes `?organizationId=`; the service then runs on a DbContext whose tenant is that organization, so the
  usual tenant filter still applies). Previews of another organization use sample data with its company details; its
  real documents are never read. The flag is checked in the database on every call (not a JWT claim) and is only set
  from the command line: `dotnet run --project backend/src/Erp.Api -- --platform-admin <email>` (or
  `--revoke-platform-admin <email>`; after `--migrate` when both are given). The demo seed makes `admin@demo.com` one.
- **Safety.** Rendering happens on the server: values are HTML-escaped first, Scriban runs without file access and with
  loop, recursion, size and time limits, and the output is sanitized (no scripts, event handlers, frames, forms, links or
  outside URLs; logos as embedded `data:image/…` only). The browser shows it in a shadow root with a constructed
  stylesheet, which works under the strict CSP of both the web app and the desktop app without loosening either.

| Method & path | Who |
|---|---|
| `GET /api/print-templates/setup` → organizations + module › group › page tree with `printable` and format counts | SuperAdmin |
| `GET /api/print-templates?pageKey&includeArchived`, `GET /{id}`, `GET /starter?pageKey` | SuperAdmin |
| `POST /api/print-templates` · `PUT /{id}` (new version) · `POST /{id}/default` · `POST /use-built-in?pageKey` · `DELETE /{id}` (archive) | SuperAdmin |
| `POST /api/print-templates/preview` (`pageKey`, `body`, sample data or `documentId`) | SuperAdmin |
| every call above with `?organizationId=` of another organization | SuperAdmin + platform admin |
| `GET /api/sales-invoices/{id}/print?format=` → `template` (rendered) or `templateWarning`, `formats` | sales-invoices read |
| `GET /api/customer-pos/{id}/print?format=` · `GET /api/work-orders/{id}/print?format=` → rendered `template`, `formats` | that page's read |

`format` is `built-in` or a print template id; without it the document's usual format is used.

## Plans and payments: Free, Pro, Pro Max
**Settings › Plan & billing** (SuperAdmin and Admin). Prices are per 30 days before GST, paid each time; nothing renews by itself.

| Plan | Price | Unlocks |
|---|---|---|
| Free | ₹0 | The ERP without the features below |
| Pro | ₹999 | One option: **E-way bill and e-invoice**, or **GSTR-1 and Tally upload** |
| Pro Max | ₹2,499 | Everything: both options and **bank transactions** (bank accounts, receipts, expense bills, paying bills) |

- **Paying.** The API creates a Razorpay Payment Link and the page opens in a new tab; no Razorpay script runs inside the ERP, so the CSP
  is unchanged. A plan starts only when the API has asked Razorpay itself and the amount and reference match: on return to the app,
  on "I've paid: check now", or from the webhook.
- **Periods.** Renewing the same plan adds to its end; moving to Pro Max starts at once (no refund of the days left on Pro).
  The current plan is whatever `plan_payments` rows are paid and cover this moment; it isn't stored anywhere else.
- **Locked features** answer **402** (`IBillingService.EnsureAsync(PlanFeature.X)`).

**Set up Razorpay:** Dashboard › Account & Settings › API keys gives the key id and secret. Add a webhook to
`https://<your app>/api/billing/webhook` with the events `payment_link.paid`, `payment_link.expired` and `payment_link.cancelled`, and put its secret in
`RAZORPAY_WEBHOOK_SECRET`. Webhooks can't reach localhost; "check now" does the same.

**Test mode** (`rzp_test_…` keys: Razorpay's real page, no money). Put `RAZORPAY_KEY_ID` and `RAZORPAY_KEY_SECRET` in the env file you start with: `.env` for `dev.sh`,
`.env.development` for `run-local.sh`, `.env.local` for `local.sh`. These files are gitignored; production refuses test keys (unless `RAZORPAY_ALLOW_TEST_KEYS=true`, for a demo site) and `dev.sh` refuses live ones.
Settings › Plan & billing then shows a *Test mode* box: how to pay (mobile 9000090000, Netbanking, any bank, *Success*), what the plan opens, and
**Back to Free** (`POST /api/billing/test/end-plans`, refused with live keys) to compare the plans. Without keys, or with `SIMULATE_PAYMENTS=1 ./dev.sh`,
payments are simulated; `billing.spec.ts` and `banking.spec.ts` need that.

### E-invoice and e-way bill
Two buttons on an **issued** sales invoice. They go to the government portals through ClearTax (`Services/GspClient.cs`); every organization uses
its **own** ClearTax token, entered in Settings › Plan & billing and stored encrypted (key derived from `JWT_SECRET`: after changing that, enter it again).

- Needed first: Settings › Company (GSTIN, address, city, PIN, state), the customer's GSTIN, address, city, PIN and state, and an HSN code on every item.
- **E-invoice**: registered customers and exports. The IRN and its QR code are printed on the invoice, above any print template.
- **E-way bill**: linked to the e-invoice when there is one, else on its own. By road it needs a vehicle, or a transporter who adds it later.
- **Cancelling** works for 24 hours, e-way bill first, and also after the plan has ended. An invoice with a live document can't be cancelled.
  The portal never takes an invoice number twice: after cancelling an e-invoice, cancel the invoice and make a new one.
- **No answer from the portal** leaves the document *Pending*: it may have been registered. Try again after 90 seconds.
- Without `GSP_BASE_URL` in Development the numbers are simulated and marked as test documents, also on the print.

### GSTR-1 and Tally upload
**Reports › GST & Tally** (Admin and Manager by default). Both are worked out from the issued documents each time; nothing is stored or sent.

- **GSTR-1** (`Services/Gstr1Service.cs`): a month's sales invoices, labour invoices and credit notes as the return's tables 4A, 5, 6A, 7, 8, 9B, 12
  and 13, a list of what to correct, and the JSON file for the portal (Returns › GSTR-1 › Prepare offline › Upload). Errors (no HSN code, an invalid
  GSTIN, a state that isn't one) stop the file; warnings don't. Items at 0% are reported as nil rated.
- **Not in the file:** amendments of earlier months, advances, reverse charge, SEZ and deemed exports, e-commerce sales, exempt and non-GST supplies,
  cess, delivery challans in table 13. Enter those on the portal.
- **Tally upload** (`Services/TallyService.cs`): sales, labour invoices, credit notes, purchase and expense bills, debit notes, receipts, payments and
  transfers (Contra) as accounting vouchers (no stock), in two files for TallyPrime's Import: ledgers first, then vouchers. The ledger names are shown on
  the screen and must match Tally's. Debit notes for rejected goods are left out: the bill books only the accepted ones.
- **Money in the Tally file.** Receipts and payments settle the invoice or vendor bill by its number (*Agst Ref*); the rest is an *Advance* under the
  receipt's own number. Each bank account, cash box, expense and other income is a ledger of its own. Deductions go to one ledger for customers and one for
  vendors, because the ERP doesn't know TDS from bank charges. Not sent: opening balances, ticks of the bank statement, and an advance adjusted after its import.
- **Check before relying on them.** GSTN publishes no schema for the offline file: it follows what is known of GST Offline Tool 3.2.4
  (`Gstr1Return.ToolVersion`). The Tally file follows Tally's published samples. Neither has been accepted by the real portal or a real Tally yet.

**Dummy data.** The dev seed also creates *GST Demo Valves Pvt Ltd* (`gst@demo.com` / `Gst@12345`, on Pro Max; `Data/GstDemoData.cs`), also in a database
that already has Demo Corp. The month before seeding has a document for every GSTR-1 table and a purchase with a debit note; the month of seeding has an
invoice with mistakes. To get it again for newer months, start from an empty database.

## Accounts: bank transactions, receipts, payments
Menu **Accounts** (Admin and Manager by default; Managers don't cancel, and only see the bank accounts). Recording needs Pro Max. **It keeps the books;
it never moves money**: pay in your bank's own app and record it here.

| Screen | What it does |
|---|---|
| Banking › **Bank Accounts** | Bank accounts and cash boxes with an opening balance and date. Balances are worked out, never stored |
| Banking › **Bank Transactions** | An account's statement with running balance, transfers between accounts, and ticking off what the bank's own statement shows |
| Receipts › **Receipts** | Invoices to collect; money from a customer against sales and labour invoices, or other income |
| Payments › **Expense Bills** | Vendors' bills without a purchase order (rent, electricity, services) with GST: `EXP/001/2026-27` |
| Payments › **Payments** | Bills to pay; money to a vendor against purchase and expense bills, or a direct expense such as bank charges |
| Vouchers › **Journal Vouchers** | Entries no document makes: opening capital, depreciation, provisions, corrections (`JV/001/2026-27`), and your own ledgers for them |
| Ledgers › **General Ledger** | Trial balance by group, and each customer's, vendor's and account's entries with running balance; CSV for Excel |
| Financial Statements › **Profit & Loss**, **Balance Sheet** | Gross and net profit of a period, and what the business owns and owes on a day, with the value of the stock; every figure leads to its ledger; CSV for Excel |

- **What is open** = total − credit / debit notes − receipts / payments (`Services/Settlements.cs`). *Rejection* debit notes don't count: a purchase
  bill books only accepted goods, so the rejected ones were never owed. An issued invoice or booked bill shows this with a button to record the rest.
- **TDS / deduction** settles a document without money: tax withheld, charges the payer's bank kept, a small difference written off.
- **Advances.** What isn't set against a document is an advance; **Adjust** on the receipt or payment sets it against documents later, or corrects a mistake.
- **No drafts.** An entry counts when it is saved. A wrong amount is cancelled and entered again; the cancelled one keeps its number. An entry that
  is ticked off needs the tick taken off first, and an invoice or bill can't be cancelled while money is set against it.
- **After the plan ends** everything stays readable, can be ticked off and cancelled; nothing new can be recorded.
- **General Ledger** (`Services/GeneralLedgerService.cs`, `GET /api/ledger`, `/api/ledger/statement`; in every plan) is worked out from the issued documents
  each time, from the same entries as the Tally file (`Services/AccountingBooks.cs`). Dates lie in one financial year: income and expenses start each 1 April
  at nothing and earlier years are in *Profit & Loss A/c*. *Difference in opening balances* is the other side of the bank accounts' opening balances. Stock is
  not valued in it; the two statements below add it.
- **Profit & Loss and Balance Sheet** (`Services/FinancialStatementService.cs`, `GET /api/financial-statements/profit-and-loss`, `/balance-sheet`; in every plan)
  are the ledger's balances plus the value of the stock at cost (`Services/StockValues.cs`). Nothing is stored, so a back-dated document changes an earlier
  year's figures too. How stock counts:
  - goods on a delivery challan that isn't invoiced yet, and material at a subcontractor, are still the organization's stock;
  - goods in a store without the vendor's bill are a cost and a liability (*Goods received, not billed yet*) at the purchase order's rate;
  - opening stock, stock receipts and upward corrections were not bought here: they are the owner's capital (*Stock put in without a purchase*), never profit.
    Issues and downward corrections are a cost;
  - a cancelled document counts on no day, as in the ledger; Sales Orders take stock out without a sale, and the screen says so;
  - depreciation and income tax count once booked with a journal voucher; a work order's *other cost* is part of the stock's value, so book the wages as an expense too.
- **Journal Vouchers** (`Services/JournalService.cs`, `api/journal-vouchers`; in every plan): two or more ledgers, debits equal to credits, no drafts; a mistake is
  cancelled and booked again as a copy. Not on bank accounts and cash boxes (that money goes through Receipts, Payments or a transfer, or their statement would be
  wrong). On a customer or vendor it changes the ledger balance but settles no invoice or bill, so *Invoices to collect* / *Bills to pay* stay as they are.
- **Own ledgers** (Machinery, Depreciation, …) belong to one of Tally's groups. A receipt, payment or expense bill typed with the same name is booked on it too, which
  is how a bought machine becomes a fixed asset instead of an expense. Vouchers on *Difference in opening balances* are left out of the Tally file.
- **Heads that are no income or expense:** *Capital introduced* and *Drawings* go to Capital Account, *Loan received*, *Loan repaid* and *Loan repayment* to Loans.
- **Not included:** paying through the bank, importing the bank's statement file, TDS challans and certificates, payments in foreign currency (exports are
  settled in rupees; book the exchange difference as a deduction) and refunds to customers against an invoice.

**Dummy data** (`Data/BankDemoData.cs`, and `JournalDemoData.cs` for two journal vouchers): the GST demo organization (`gst@demo.com`) gets a bank account, a cash box, a full and a part payment, an advance, TDS,
two expense bills and a transfer. It is added once, also to an existing database, while that organization has no bank account.

## Messages: end-to-end encrypted chat

Page `messages` (`/messages`, top-level menu, default rights Admin/User `VRW`; SuperAdmin has every right).
Works the same in the web app and the desktop app: they share one identity per user.

**Who can talk to whom** (enforced in `Services/ChatService.cs`, not only in the UI):

| | Direct & group chats | Announcements |
|---|---|---|
| Members (every role below SuperAdmin: Admin, Manager, User) | with any member of **their own organization** | read only |
| SuperAdmin (organization owner) | none: can't list, open, join or post in them, and can't be added | posts; every org user receives |

Hidden conversations answer 404 (existence isn't revealed). Each organization has its own Announcements channel.

**Encryption** (`frontend/src/chat/crypto.ts`, WebCrypto, copied unchanged to `desktop/src/chat/`):
- Each user has an ECDH P-256 key pair. The private key is uploaded only encrypted with AES-256-GCM under a key
  derived from the user's passphrase (PBKDF2-SHA256, 600k iterations); after unlocking it is kept on the device
  as a non-extractable `CryptoKey` (IndexedDB) and deleted on sign-out.
- Every message has a fresh AES-256-GCM key, wrapped for each recipient key via ECDH → HKDF → AES-GCM. The server
  rejects a message (409) unless it is wrapped for **exactly** the members' current keys, so nobody is silently
  left out and no extra key can be slipped in. Associated data binds ciphertext to conversation and sender key.
- The server stores ciphertext, wrapped keys and public keys only. It still knows who talks to whom and when.
  Users can compare key fingerprints (**Verify keys**) to rule out a substituted public key.
- Forgotten passphrase = **Reset key**: a new key; messages sent to the old key become unreadable (by design).
  People who haven't set up secure messaging yet can't read messages sent before they did.

**Live updates**: `GET /api/chat/stream` (Server-Sent Events) sends notices only (`{type, conversationId, messageId}`),
never content; clients then fetch and decrypt. Events fan out across API replicas over Redis pub/sub
(`erp:chat:events`); without Redis, in-process. The stream closes when the access token expires (so a revoked
session stops receiving) and clients reconnect. The UI also re-syncs every 45 s in case a proxy buffers SSE.
In the desktop app the stream runs in the Electron main process and only validated notices reach the renderer.

| Method | Path | Right |
|---|---|---|
| GET | `/api/chat/keys/me` (204 = not set up) | Read |
| POST | `/api/chat/keys`, `/api/chat/keys/reset` · PUT `/api/chat/keys/me/backup` | Read |
| GET | `/api/chat/contacts`, `/api/chat/conversations`, `/api/chat/conversations/{id}/messages?before=&after=` | Read |
| POST | `/api/chat/conversations/{id}/read` | Read |
| POST | `/api/chat/conversations` · GET `/api/chat/conversations/{id}/recipients` · POST `/api/chat/conversations/{id}/messages` | Write |
| GET | `/api/chat/stream` | Read |

Tables `chat_user_keys`, `chat_conversations`, `chat_participants`, `chat_messages`, `chat_message_keys`
(migration `AddSecureChat`) have RLS enabled with no policies, so no role other than the API owner (in particular
not the AI service's `erp_ai_ro`) can read them.

## How the AI chatbot works

1. React posts `{question, history}` to `/ai/chat` with the user's JWT.
2. FastAPI validates the JWT (same HS256 secret as ASP.NET Core) → `org_id`, `user_id`, `sid`, and
   checks the login session is still active (`session_is_active()`, cached in Redis).
3. Per-user rate limit (Redis) → answer cache lookup (Redis, keyed by org + normalised question).
4. **LLM agent loop** (`ai-service/app/agent.py`): the model (on Groq) gets the annotated schema and one tool,
   `run_sql`. It writes SQL, sees results or errors, can retry and fix, then writes a plain-English answer.
5. Answer + SQL + result table go back to the UI. The call is audited in `chat_audit_log`.

The static system prompt (with the schema) is always the first message, so Groq's automatic prompt
caching can reuse it on models that support it. If the model emits a malformed tool call (Groq error
`tool_use_failed`), the agent retries that step. A Groq 429 becomes HTTP 503 "AI is busy".

To switch models, set `GROQ_MODEL` to any Groq model with tool-calling support
(e.g. `llama-3.3-70b-versatile`) and restart the AI service.

### Local LLM: Groq or a model on your machine

The assistant can answer with **Groq** (cloud) or a **local model** running on your own computer, and each
user picks one per question from the **Model** picker in the chat (remembered per device). Both go through
the same pipeline: same schema prompt, same `run_sql` tool, same SQL guard, read-only role and RLS. Only the
model differs, so the comparison shows what the model itself does with your data. Each answer is labelled
with the model that produced it and how long it took.

```
ChatPanel ─(provider: "groq" | "local")─▶ API /api/ai/chat ─gRPC/HTTP─▶ chat_flow.answer()
                                                                          └─ llm.py picks the agent
                                                         groq.AsyncGroq ◀─┤
                                   openai.AsyncOpenAI(base_url=LOCAL_…) ◀─┘─▶ Ollama / LM Studio / llama.cpp
```

Setup with [Ollama](https://ollama.com) (any OpenAI-compatible server works the same way):

1. Install Ollama and pull a model that supports **tool calling**: `ollama pull qwen2.5:7b`
   (8 GB RAM; `qwen2.5:14b` or `llama3.1:8b` are alternatives; `qwen2.5:3b` for weak machines, but it makes more SQL mistakes).
2. Give it enough context for the schema prompt. Ollama's default window can be too small and it silently
   cuts the prompt: start it with `OLLAMA_CONTEXT_LENGTH=16384 ollama serve` (Windows: set it as a user environment variable, then restart Ollama).
3. Add to `ai-service/.env` (for `dev.sh`) or `.env.development` (for `run-local.sh` / Docker):
   ```
   LOCAL_LLM_BASE_URL=http://localhost:11434/v1       # Docker: http://host.docker.internal:11434/v1
   LOCAL_LLM_MODEL=qwen2.5:7b
   LLM_PROVIDER=groq                                  # or local, to make it the default
   ```
4. Restart the AI service. Its log shows `LLM providers: groq=openai/gpt-oss-120b, local=qwen2.5:7b`,
   and the chat shows the Model picker. Groq stays optional: without `GROQ_API_KEY` only the local model is offered.

Things to expect from small local models, which the agent handles:
- Some write the tool call as JSON text instead of a real tool call; for the local provider the agent
  recognises `{"name": "run_sql", "arguments": {"sql": …}}` text and runs it (through the same guard).
- Reasoning models (`qwen3`, `deepseek-r1`) put their thinking in `<think>…</think>`; it is removed from the answer.
- A local model on a CPU can take a minute or more per question. The local client allows 300 s per LLM call
  and two generations at a time (`LOCAL_LLM_*`); the API's deadline is 300 s in Development.
- If the server isn't running, the chat returns 503 and the AI service logs `LLM provider local … unreachable`.

Answers are cached per provider and model, so switching models never returns the other model's cached answer.
`GET /api/ai/providers` (and the AI service's `GET /ai/providers`, gRPC `ListProviders`) lists what is configured.
Render can't reach a model on your PC, so production keeps using Groq unless you host a model somewhere it can reach.

### Security: why the AI can't damage or leak data

There are three independent layers, and any one of them stops a bad query:

1. **Database role `erp_ai_ro`**: `SELECT` on 4 business tables plus the `org_users` view only, read-only transactions by default,
   5 s `statement_timeout`, no access to `users`, password hashes or the audit log.
2. **Row-Level Security**: every query runs in a transaction with `app.org_id` set from the JWT.
   Postgres itself filters rows, so even `WHERE organization_id = '<other tenant>'` returns nothing.
3. **SQL guard** (`ai-service/app/sql_guard.py`, sqlglot AST): single `SELECT` only, allow-listed tables,
   allow-listed functions (`ALLOWED_FUNCTIONS`; anything else is refused, because some Postgres built-ins run SQL given as
   text and could change `app.org_id`), comments stripped, hard `LIMIT`.

Layers 1 and 2 are created by the `AddRowLevelSecurityAndAiRole` migration. Only the first 50 rows
go to the LLM. The UI gets up to 500.

The API's own DB user owns the tables, so it bypasses RLS. It isolates tenants with EF Core global
query filters instead, and stamps `organization_id` on every insert in `SaveChangesAsync`.

---

## Scaling

The design is **stateless and horizontally scalable**:

- **Stateless services**: JWT auth with no server sessions, so any pod can serve any request. The k8s HPA
  scales the API from 4 to 200 pods and the AI service from 2 to 100 pods (`infra/k8s/platform.yaml`).
- **Connection pooling**: keep total pool size below Postgres `max_connections`. At scale, put a pooler
  in front: Aiven's built-in PgBouncer pools, or `infra/pgbouncer` when self-hosting. Npgsql and asyncpg
  are already configured for transaction pooling (no server-side prepared statements).
- **Caching**: Redis cache-aside for product lists (tenant-versioned keys), dashboard stats (30 s),
  and AI answers (120 s).
- **Efficient queries**: composite `(organization_id, …)` indexes, keyset pagination for orders,
  `AsNoTracking`, and atomic `UPDATE … WHERE stock >= qty` (no oversell under concurrency).
- **Back-pressure**: nginx per-IP limits, an ASP.NET Core token bucket per user, a Redis per-user AI
  limit, and a per-pod cap on concurrent LLM calls.

For production at that scale you would also want read replicas (point the AI service at one), Redis
Cluster, a CDN for the SPA, raised Groq rate limits (or a paid tier), and OpenTelemetry for observability.

---

## Testing

**See [TESTING.md](TESTING.md)** for what is tested where, single-test commands, visual runners and the
per-screen manual checklist. `node scripts/test-report.mjs --open` shows every test case in one HTML page.

| Phase | What | Command |
|---|---|---|
| 1. Static | ruff, `tsc`, `dotnet build` | CI job `static` |
| 2. Unit | xUnit · pytest (mocked LLM) · Vitest | `make test` |
| 3. Integration | .NET + Testcontainers (real Postgres built **from the EF migrations**) · pytest vs real Postgres (RLS, read-only role, audit) | `make test-integration` |
| 4. E2E | Playwright against the docker-compose stack | `make e2e` |
| 5. Load | k6 across all APIs, smoke → breakpoint, live in Grafana (fully local stack) | `./local.sh load <profile>` |

Run the AI-service DB security tests against any migrated database (writes one row to `chat_audit_log`):

```bash
cd ai-service
TEST_AI_DATABASE_URL="postgresql://erp_ai_ro:<AI_DB_PASSWORD>@<host>:<port>/<db>?sslmode=require" pytest -m integration
```

CI pipeline: `.github/workflows/ci.yml` (each phase gates the next).

---

## Project layout

```
backend/
  src/Erp.Api/
    Domain/              entities (the code-first model)
    Data/
      Configurations/    EF Fluent API mapping (indexes, FKs, constraints)
      Migrations/        EF Core migrations (source of truth for the schema)
      DatabaseInitializer.cs   --migrate / --seed
    Controllers/ Services/ Infrastructure/ Contracts/
  tests/                 xUnit unit + Testcontainers integration tests
ai-service/              FastAPI + Groq LLM agent + pytest
docker-compose.yml       base stack (all environments)
docker-compose.prod.yml  production overrides (restart, log rotation, resource limits)
.env.example             development template  ->  .env.development   (gitignored)
.env.production.example  production template   ->  .env.production    (gitignored)
frontend/                React + Vite + Vitest + Playwright
infra/                   nginx, pgbouncer, k8s manifests
load-tests/k6/           api.js, chat.js
```

## Troubleshooting

| Symptom | Fix |
|---|---|
| `remaining connection slots are reserved` / `too many clients` | Lower `API_DB_POOL_SIZE` / `DB_POOL_MAX`, or use an Aiven connection pool |
| AI service: `password authentication failed for user "erp_ai_ro"` | `AI_DB_PASSWORD` was not set when the migrator ran. Set it and rerun `make migrate`. |
| `api` never starts in compose | `make logs` / `docker compose --env-file .env.<env> logs migrator`. The migration failed (check DB host and SSL mode). |
| Signed out every ~15 minutes in production | The refresh cookie isn't sent: serve the site over HTTPS (the cookie is `Secure` on HTTPS) and keep frontend and API on the same origin |
| `401 Session is no longer active` | The session was logged out, revoked (role change, "sign out other devices") or expired. Sign in again. |
| API exits with `... not allowed in Production` | A production guard rail tripped. Fix `.env.production` as the message says. |
| `502 Bad Gateway` right after `docker compose up --build` | nginx still points at the old containers: `docker compose --env-file .env.development restart nginx` |
| A user gets 403 on a page they should see | Check Master > User Rights for that user: look at `Source`, and remember a `Restricted` box blocks everything |
| `permission denied for database` from the AI service | `AI_DB_USER` belongs to a different environment's database. Use that environment's AI user. |
| SSL errors against Aiven | `POSTGRES_SSLMODE=require` |
| `JWT secret must be at least 32 bytes` | Use a longer `JWT_SECRET` |
