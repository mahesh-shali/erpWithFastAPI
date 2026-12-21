# CLAUDE.md

Guidance for Claude Code when working in this repository. [README.md](README.md) is the full reference
(environments, auth, rights, AI security, scaling, troubleshooting); [DEPLOYMENT.md](DEPLOYMENT.md) covers
Render + Aiven + Upstash. This file is the short version plus the rules that are easy to break.

## What this is

Multi-tenant ERP with an AI chatbot that answers business questions by generating SQL.

| Folder | Stack | Role |
|---|---|---|
| `backend/` | ASP.NET Core 8, EF Core 8 (Npgsql, snake_case), JWT, Redis | Auth/sessions, CRUD, dashboard, page rights. **Owns the DB schema** via EF migrations. |
| `ai-service/` | FastAPI, Groq (OpenAI-compatible tool calling), asyncpg, sqlglot | `/ai/chat`: question → `run_sql` tool loop → answer. Read-only DB role + RLS. |
| `frontend/` | React 18, Vite, TypeScript, React Router 6 (no UI lib) | SPA; Vite dev server proxies `/api` → :8080 and `/ai` → :8000 |
| `desktop/` | Electron 33, same React renderer (HashRouter), esbuild, electron-builder | Desktop client for the same API; own version/release cycle. See [desktop/README.md](desktop/README.md) |
| `infra/` | nginx, PgBouncer, k8s, Prometheus/Grafana | Edge routing (`/` SPA, `/api/*`, `/ai/*`), observability for local load tests |
| `load-tests/` | k6, Go (`conn-soak`) | Load profiles; results in `load-tests/results/` |
| `ml/` | PyTorch, PEFT (LoRA), Ollama, own `.venv` | Fine-tunes the chat's "Local model" on its own answer key (`erp_ml/gold.py`: correct SQL per question template, run on your DB by `synth`; no Groq needed, `--teacher` adds it): `python -m erp_ml.pipeline`; `erp_ml/scratch/` = "erp-tiny", a 17.3M-param decoder (RoPE + RMSNorm) trained from random weights: pretrained on public English (TinyStories + SODA, downloaded to `ml/data/corpus/`), then fine-tuned on the answer key, small talk and maths written as a `<calc>` expression that Python computes (`python -m erp_ml.scratch`, served OpenAI-compatible on :8001 by `erp_ml.scratch.serve`); `ml/deploy/` = Render model server for erp-sql (Ollama behind Caddy auth, paid plan); `ml/deploy-tiny/` = erp-tiny on the free plan (`render.yaml` service `erpwithfastapi-tiny`, weights from a private HF repo via `erp_ml.scratch.publish`). See [ml/README.md](ml/README.md); `data/`, `outputs/` are gitignored |

**Roadmap.** The product is being extended to the full manufacturing ERP described on 2026-12-09 (order-to-cash,
procure-to-pay, planning, shop floor, QC, maintenance, HR, accounts, reports). [ROADMAP.md](ROADMAP.md) lists the
phases, the deliberate differences from that description, and **"Where we left off"**: read it before starting
feature work, and update its status table and that section before ending a session.

`db/init/*.sql` is **legacy and unused** (nothing references it; it still has the old `users.role` text column).
The schema source of truth is `backend/src/Erp.Api/Data/Migrations/`.

## Commands

Shell is Windows; the `.sh` scripts need `bash ./script.sh` from PowerShell. `make` may not be installed —
the Makefile shows the raw commands.

```bash
# Run
./dev.sh                         # Postgres (compose, profile localdb) + Redis on :6380 in Docker; API :8080, AI :8000, Vite :5173 natively
./run-local.sh [production]      # API + AI natively using .env.<mode>; migrates first (--skip-migrate)
make up [ENV=production]         # full docker-compose stack via .env.development / .env.production
./local.sh up | load <profile> | scale <n> | psql | down   # all-local stack + Prometheus/Grafana/k6 (app on :8088)

# Tests
dotnet test backend/tests/Erp.Api.UnitTests
dotnet test backend/tests/Erp.Api.UnitTests --filter "FullyQualifiedName~TokenServiceTests"   # single class
dotnet test backend/tests/Erp.Api.IntegrationTests        # needs Docker (Testcontainers Postgres/Redis, schema built from migrations)
cd ai-service && pytest -m "not integration"               # unit; CI requires --cov=app --cov-fail-under=85
cd ai-service && pytest tests/test_sql_guard.py -k name    # single test
cd ai-service && TEST_AI_DATABASE_URL=postgresql://erp_ai_ro:ai_readonly_dev@localhost:5432/erp pytest -m integration
cd frontend && npm test                                    # vitest; `npx vitest run src/components/ChatPanel.test.tsx` for one file
cd frontend && npx playwright test                         # e2e, needs the stack running
cd desktop && npm test                                     # vitest: renderer screens + electron/main
cd desktop && npm run test:e2e                             # builds, then Playwright drives real Electron vs e2e/mock-server.ts
cd desktop && npm run dev | dev:prod                       # Vite + Electron against :8088 (local.sh, not dev.sh) or the Render prod URL

# All test cases in one HTML report (results + per-test re-run commands + manual checklist); see TESTING.md
node scripts/test-report.mjs --open            # --e2e with the app running, --only frontend,ai for a subset

# Lint / typecheck / build (what CI "static" runs)
ruff check ai-service            # line-length 110, py312
cd frontend && npm run typecheck
cd desktop && npm run typecheck  # renderer + electron tsconfigs
dotnet build backend/ErpPlatform.sln

# Migrations (needs: dotnet tool install -g dotnet-ef)
dotnet ef migrations add <Name> --project backend/src/Erp.Api --output-dir Data/Migrations
dotnet ef migrations script --project backend/src/Erp.Api --idempotent    # review SQL
dotnet run --project backend/src/Erp.Api -- --migrate [--seed]             # apply (+ demo data), then exit
```

CI (`.github/workflows/ci.yml`) gates phases: static → unit → integration → Playwright e2e → k6 smoke (main only),
plus a separate `desktop` job (typecheck, vitest, build, Electron e2e); `unit-ml` runs `ml/tests` on CPU (`ml/requirements-ci.txt`: CPU PyTorch, no CUDA) and builds the `ml/deploy-tiny` image, and `static` also runs `ruff check ml`.
`deploy.yml` runs migrations against prod, then triggers Render deploy hooks. **If the `RENDER_DEPLOY_HOOK` /
`RENDER_DEPLOY_HOOK_AI` secrets are missing it only warns and still goes green** (DB migrated, API/AI not redeployed),
and it never redeploys the static site (`erpwithfastapi`, which relies on Render's own `checksPass` auto-deploy). After a
deploy, check that a new endpoint answers 401 rather than 404 in production before calling it live. `desktop-release.yml` publishes the
Windows installer to GitHub Releases on a `v<version>` tag that must equal `desktop/package.json` `version`
(installed apps auto-update from the repo's *latest* release, so nothing else should publish a "latest" release).

## Architecture essentials

**Tenancy (two different mechanisms).**
- API: the app DB user owns the tables and **bypasses RLS**. Isolation is the EF global query filter on every
  `ITenantOwned` entity (`Data/ErpDbContext.cs`) plus `organization_id` stamping in `SaveChangesAsync`.
  Tenant comes from the JWT `org_id` claim (`Infrastructure/TenantContext.cs`). Never set `OrganizationId`
  from request input; use `IgnoreQueryFilters()` only deliberately.
- AI service: connects as a per-environment login that is a member of the `NOLOGIN` role `erp_ai_ro`
  (SELECT on a few tables + `org_users` view only), runs each query in a read-only transaction with
  `app.org_id` set, and Postgres RLS filters rows.

**Auth.** HS256 JWT shared by API and AI service (`JWT_SECRET` ≥ 32 bytes). Access token 15 min with a `sid`
claim; every request also checks the `user_sessions` row is active (Redis-cached ~30 s) — API via
`JwtBearerEvents.OnTokenValidated` in `Program.cs`, AI via the SQL function `session_is_active()`. Refresh token
is an HttpOnly cookie (`erp_refresh`, path `/api/auth`) with rotation + reuse detection (`Services/SessionService.cs`).
Optional TOTP two-factor (`Services/TwoFactor.cs`: setup → enable with first code → recovery codes; a code is
accepted once via `TwoFactorLastStep`) with a separate "remember this device" cookie (trusted devices).
**Token binding** (`Infrastructure/TokenBinding.cs`, `ai-service/app/auth.py`; change both): sign-in and refresh also set the
HttpOnly cookie `erp_bind` (path `/`) and sign its SHA-256 into the token (`bnd`); API and AI refuse (401) a token without its own
cookie, so a copied token doesn't work in another browser. The API forwards the value to the AI service as `x-token-binding`.
Anything that calls the API with a token (scripts, k6, test clients without cookies) must send that cookie too. Only desktop
versions below 1.7.0 get unbound tokens (by user agent): they can't send it.
**Web session** (`Infrastructure/WebSession.cs`): the web app holds no token. For browsers (header `X-ERP-Client: web`, or the
browser's own `Sec-Fetch-Site`) sign-in/refresh put the JWT in the HttpOnly cookie `erp_session` and leave `accessToken` out of the
body; desktop, k6 and scripts still get it in the body and send `Authorization`. With the cookie, non-GET requests need
`X-ERP-Client: web` (CSRF), so use `request()` / `CLIENT_HEADERS` from `api/client.ts`, never a bare `fetch`. Never put a token
back into `localStorage`; `erp.user` is display data only. Renewal is single-flight across tabs (`refreshSession(mark)`).
**Active Sessions** (page `sessions`, `/master/sessions`, `SessionAdminService`, `api/sessions`): administrators list and end
anyone's sessions (one, a user everywhere, everyone); Admin by default, Delete right, roles below their own (SuperAdmin: all).
`user_sessions` has **no tenant query filter**: always filter on `OrganizationId`. End sessions only through `ISessionService` (it
also overwrites the Redis "active" flag; a bare UPDATE works up to 30 s late).
`/api/auth/sessions` and `/api/auth/logout-others` back the per-device sign-out screens.

**Messages.** End-to-end encrypted chat between org members (`ChatController`, `Services/ChatService.cs`).
Encryption is client-side only (`src/chat/crypto.ts`, identical in frontend and desktop); the server stores
ciphertext and public keys. Live updates are SSE on `GET /api/chat/stream`, fanned out across API replicas through
the Redis channel `erp:chat:events` (`Services/ChatEventBus.cs`, in-process without Redis). Events are content-free
notices; clients re-fetch through normal authorized endpoints.

**Rights.** Three-level menu `menu_modules > menu_groups > pages`, all defined in code in
`Data/Configurations/DefaultPermissions.cs` and seeded with `HasData`. Six rights per page
(`isVisible, canRead, canWrite, canUpdate, canDelete, isRestricted`). Resolution order: user override →
org role default → system role default; SuperAdmin has everything; `isRestricted` hard-blocks.
The single source of truth is the SQL function `effective_page_permissions(user)`, used by both API and AI.
API endpoints are protected with `[RequirePage(PageKeys.X, PageAction.Y)]` (`Services/PermissionService.cs`).
Role hierarchy by `level` (SuperAdmin 100 > Admin 50 > Manager 30 > User 10): users only manage roles strictly below them
and cannot grant rights they lack.

**Internal gRPC.** Clients call `POST /api/ai/chat` on the API, which checks the `ai-chat` right and forwards to
the AI service over gRPC (`backend/src/Erp.Api/Protos/ai_assistant.proto`, `Services/AiAssistantGateway.cs` →
`ai-service/app/grpc_server.py`, port `GRPC_PORT` 50051) with the caller's own JWT as metadata, so the AI service
re-checks everything. The REST `/ai/chat` and gRPC share `chat_flow.answer()`. After editing the .proto run
`cd ai-service && python scripts/gen_proto.py` (committed stubs in `app/grpc_gen/`; a test fails when stale).
`AiService:Transport=http` swaps in `HttpAiAssistantGateway` (REST `POST {AiService:BaseUrl}/ai/chat`, same error
mapping). Production on Render uses it: the AI service is on the free plan, which can't receive private-network traffic.

**AI chat flow** (`ai-service/app/`): `auth.py` (JWT + session) → Redis rate limit and answer cache
(`cache.py`, keyed by org + provider/model + question + user's readable pages) → `llm.py` picks the LLM the user chose
(`groq` = Groq, `local` = any OpenAI-compatible server such as Ollama via `LOCAL_LLM_BASE_URL`; only configured ones
are offered, `GET /api/ai/providers`; `LLM_PROVIDER` is the default) → `agent.py` tool loop with schema prompt from
`schema.py` → every SQL passes `sql_guard.py` (sqlglot AST: single SELECT, allow-listed tables and
functions (`ALLOWED_FUNCTIONS`: never add one that runs SQL text or reads settings), forced LIMIT) → `db.py` executes under RLS → audited via `log_chat()`. Tables the AI may touch
for a user depend on page rights (`PAGE_TABLES` in `sql_guard.py`).

**Sales flow** (make-to-order; README § Sales flow). Master › Inventory › **Items** (page key still `products`,
route `/master/items`; `/master/products` redirects) carries the item details (type, HSN, GST %, standard cost, reorder
level, drawing no., `IsActive`). **Customer P.O.** (`CustomerPoService`, `CPO-`): Draft → Confirmed → Completed / Cancelled; a draft has
`approval_status` Pending and is confirmed only by **authorizing** it (`ApprovalService` type `customer-po`, the same Lock that
work orders and invoices take; rejected = stays a draft until saved again; there is no confirm endpoint). A **confirmed**
P.O. can be **amended** (`PUT` with `amendmentReason`, lines carry `lineId`; `CustomerPoService.AmendAsync`): the first change after
an authorization starts amendment n + 1 (`customer_pos.amendment_no`, row in `customer_po_amendments` with the replaced version as
JSON), approval goes back to Pending while the status stays Confirmed, and `CustomerPoRules.EnsureReleased` refuses raising or
submitting any work order, challan, invoice or proforma until the approval handler authorizes it (call it in any new document
raised from a P.O.); lines with documents keep their item and quantity ≥ produced / dispatched / invoiced, new lines get numbers
after the highest one, the customer can't change. A **confirmed**
P.O. gets a **contract review** (`PUT /api/customer-pos/{id}/contract-review`: Accepted / Accepted with Deviations / Not
Accepted) and then a **risk analysis** (`/risk-analysis`: Low / Medium / High), both under the P.O. lock, answers in
`checklist_answers` (Not Accepted clears the risk analysis); they are records only and block nothing.
**Before the quotation** (`Services/CrmService.cs`, `Domain/Crm.cs`): **Lead** (page `leads`, `LD/`) → Converted (creates or
links a customer) / Lost; **Customer Enquiry** (page `enquiries`, `EN/`; lines = master item or description) with a
**feasibility study**; a quotation made with `EnquiryId` needs it Open + Feasible and marks it Quoted (lock order enquiry, then
quotation; deleting the quotation re-opens it); editing a studied enquiry's customer/lines resets feasibility. Checklist
questions live in `checklist_questions` (page `checklists`, Master › General; kinds Feasibility, Contract Review, Risk
Analysis) and answers in `checklist_answers` (kind + document id, question text copied) via `Checklists.Validate` /
`ReplaceAsync` and the `ChecklistEditor` component; reuse them for any new checklist on a document. The AI can't query these tables yet.
**Quotation** (`QuotationService`, page `quotations`, `QT/001/2026-27`): Open (approval type `quotation`, editable until
authorized) → Won when a Customer P.O. is created with its `QuotationId` (locked quotation then P.O.; deleting that draft P.O.
re-opens it) or Lost (reason).
**Work Order** (`WorkOrderService`, `WO-`, page `work-orders`) produces a P.O. line or stock: submit issues materials and
receives the item at (materials + other cost) / qty via `StockMovement.RateFromConsumed`. **Sales Invoice**
(`SalesInvoiceService`, `SI-`): submit issues stock and raises `customer_po_lines.invoiced_qty` **and** `dispatched_qty`
(a direct invoice bills only quantity − dispatched); the P.O. completes when all lines are invoiced. **Proforma Invoice** (`ProformaInvoiceService`, page `proforma-invoices`, `PI/001/2026-27`): from a confirmed P.O., P.O. rate/GST,
advance %; Draft → Submitted ("Issued") → Cancelled; no stock, no P.O. quantities, only its own row locked; a live one blocks P.O.
cancel; built-in print `/sales/proforma-invoices/:id/print`. **Export invoice** = a sales invoice with `invoice_type` Export
(same numbers, stock and P.O. rules): `currency_code` from the **Currency master** (page `currencies`, `CurrencyService`,
`currency_rates` ₹ per date, never INR), `exchange_rate` frozen on the invoice (typed or the latest rate on or before the
date, `GET /api/currencies/rate`), `export_tax_mode` LUT (GST 0) or IGST (always inter-state); each line keeps `foreign_rate`
and its rupee `rate` = round(foreign × exchange, 2), so every amount stays in rupees. Print templates don't see export fields yet.
**Credit Note** (`CreditNoteService`, page `credit-notes`, `CN/001/2026-27`) mirrors the Debit Note on issued invoice lines:
*Sales Return* posts the goods back in (`VoucherType.CreditNote`, invoice line cost rate, raises `returned_qty`), *Rate
Difference* moves no stock; both raise `sales_invoice_lines.credited_amount` ≤ `amount`. Lock order note, then invoices in id
order; a live note blocks invoice cancel; P.O. quantities don't change. **Labour work** (job work on customer material,
`Services/LabourWorkService.cs`, `Domain/Labour.cs`, screens `pages/sales/LabourPages.tsx`): **Labour Work Order** (page
`labour-work-orders`, `LW/001/2026-27`, the "GRN cum DC": customer's challan no., store, lines = item + process + labour rate +
GST + SAC) Draft → Submitted ("Received") → Completed / Cancelled; **Labour Delivery Challan** (page `labour-challans`,
`LDC/001/2026-27`) returns material and raises `labour_work_order_lines.returned_qty`; **Labour Invoice** (page
`labour-work-invoices`, `LI/001/2026-27`) bills one submitted challan, raising `labour_challan_lines.invoiced_qty`. **None of
it touches the stock ledger** (the material is the customer's; zero-value receipts would drag down our moving-average rate),
which replaces the description's labour Store Credit Note. Lock order invoice, then challan, then order. **Delivery Challan**
(`DeliveryChallanService`, page `delivery-challans`, `DC/001/2026-27`) dispatches first: submit posts the stock out
(`VoucherType.DeliveryChallan`) and raises `dispatched_qty`, lock order challan, then P.O.; an invoice made from it
(`DeliveryChallanId` + line `DeliveryChallanLineId`) moves no stock, takes the challan's cost rate and raises
`delivery_challan_lines.invoiced_qty` under the P.O. lock only (never lock the challan from an invoice). Print layout at `/sales/invoices/:id/print` (outside `Layout`, `@media print` in `styles.css`),
company details from Settings › Company (`organizations` columns, `api/company`). **Stock Details** (`StockDetailsService`):
on hand − committed (confirmed P.O.s not yet dispatched) = available. Domain in `Domain/Sales.cs`, mapping in
`Data/Configurations/SalesConfigurations.cs`, helpers (`Tx.InTransactionAsync`, `Tx.LockAsync`, `Money`,
`AmountInWords`) in `Services/SalesSupport.cs`. The AI may query the six sales tables (migration
`ExposeSalesFlowToAi`: RLS + grant; `PAGE_TABLES` keys `customer-pos`, `work-orders`, `sales-invoices`); migration
`ExposePurchaseEngineeringLabourToAi` adds vendors (column grant: never bank details or PAN), purchase orders, GRNs, materials,
processes, BOMs and the labour tables, and `ExposePurchaseBillsAndDebitNotesToAi` purchase bills and debit notes, `ExposeCreditNotesAndStoreCreditNotesToAi` credit
notes, store credit notes and stores, `ExposeDeliveryChallansAndProformasToAi` delivery challans and proforma invoices
(not subcontract challans, quotations or CRM). Screens in
`frontend/src/pages/sales/`, `pages/production/`, `pages/inventory/StockDetailsPages.tsx`. Customers and Items
(`pages/DataPages.tsx`) are server-paged with search (`usePagedList`): never go back to a fixed "first 25" list, since a
new record past the first page looks as if saving failed.

**Paid plans** (README § Plans and payments; `Domain/Billing.cs`, `Services/BillingService.cs`, `PaymentGateway.cs`): Free / Pro (one
`PlanBundle`) / Pro Max, 30-day payments through Razorpay Payment Links. The plan **is** the paid `plan_payments` rows covering now; never store it
elsewhere, and only `SettleAsync` (which asks the provider) may mark one paid. Test mode (`rzp_test_` keys in `.env`, read by `dev.sh`; or simulated; in Production only with `RAZORPAY_ALLOW_TEST_KEYS=true`, for a demo site) adds `EndTestPlansAsync` (back to Free), which must stay refused when `!gateway.IsTest`; the e2e plan tests need `SIMULATE_PAYMENTS=1 ./dev.sh`. Gate a feature with `IBillingService.EnsureAsync(PlanFeature.X)` (402);
a new feature goes in `PlanFeature.Available` when its screen ships (a bundle is on sale once all of it is there). **E-invoice / e-way
bill** (`GstDocumentService`, `GstPayloads`, `GspClient` = ClearTax, table `gst_documents`): the row is committed as Pending under the invoice lock
*before* the provider is called, never inside the transaction; no answer = stays Pending (live), a refusal = Failed. A live document blocks invoice
cancel. The token is per organization (a shared one would let an organization file under another's GSTIN). Without keys both providers are simulated
in Development / Testing only. The AI can't query these tables.
**GSTR-1 / Tally Upload** (pages `gstr1`, `tally-upload`, `/reports/gstr1`, `/reports/tally`, `pages/reports/GstReturnPages.tsx`): read-only, nothing stored.
Both read `OutwardSupplies.LoadAsync`, so they can't disagree: add a new outward document (e.g. service invoice) there and to the number list in
`Gstr1Service`. A credit note follows its invoice's GSTIN, state, HSN and tax kind. Tally amounts: credit positive, debit negative, entries add up to 0
(`TallyVoucher.Balanced`, `.Money` for receipts, payments and transfers). Ledger names come from `TallyNames` in a fixed order over **all** parties, accounts and
heads, so they are the same in every file: add new kinds at the end. A bill's name must be the same in its `New Ref` and every `Agst Ref` (`BillNamesAsync`). Files travel as text inside JSON (`ExportFileDto`, `components/download.ts`) because the desktop bridge carries only JSON.

**General Ledger** (page `ledger`, `/accounts/ledger`, `GeneralLedgerService`, `LedgerPage.tsx`): read-only, nothing stored, no plan needed. `AccountingBooks.LoadAsync`
turns every issued document into balanced entries for **both** the ledger and the Tally file: a new document that moves money or debt is added there, once. It
must agree with `Settlements` (so *Rejection* debit notes are left out); `GeneralLedgerTests` compares the two. API balances are debit positive, the books' entries
credit positive (Tally's sign). **Journal Vouchers** (page `journal-vouchers`, `JournalService`, `Domain/Journal.cs`, `JournalPages.tsx`): no drafts, cancel only, never on
a bank account or cash box, settle nothing. `ledger_accounts` are the organization's own ledgers; a typed head of the same name maps to one (`AccountingBooks.ChartAsync`,
which every reader of ledgers uses). Groups: `LedgerGroups`. Ledgers are addressed by `TallyLedger.Key` (`customer:{id}`, `bank:{id}`, `ledger:{id}`, `expense:RENT`, …), never by name.

**Profit & Loss / Balance Sheet** (pages `profit-and-loss`, `balance-sheet`, `FinancialStatementService`, `StatementPages.tsx`): `GeneralLedgerService.LoadAsync` + `StockValues`
(stock at cost on any day). Both statements use the same two sources, so the sides are equal by construction: an equal total proves nothing, check figures
(`FinancialStatementTests`). A new document that moves stock without a sale or purchase in the books (like a delivery challan) needs its place in `StockValues`, or it shows as profit or loss.

**Bank transactions** (README § Accounts; `Domain/Banking.cs`, `BankingService`, `ExpenseBillService`, `Settlements`, screens `pages/accounts/`; pages
`bank-accounts`, `bank-transactions`, `receipts`, `payments`, `expense-bills`): books only, no money is moved. One table `bank_transactions` (Receipt `RCT`,
Payment `PMT`, Transfer `TRF`), no drafts: `Submitted` on save → Cancelled. `bank_allocations` set money (+ `deduction`, e.g. TDS) against a sales / labour
invoice or purchase / expense bill; the rest is an advance. Balances and what a document owes are **always computed** (`db.Rows(kind)`), never stored. Lock order:
transaction, then documents (kind, id); a document's cancel calls `EnsureNotSettledAsync` under its own lock (do so for any new document that can be
settled: add it to `SettlementKind`, `BankAllocation`, `Rows`). A credit / debit note submit calls `EnsureNoteFitsAsync` under the
invoice / bill locks: it refuses taking off more than a document with receipts or payments still owes (the user moves that much of the
receipt to an advance first), so what's owed never goes below zero (do the same for any new note that lowers a settled document). Recording has `[RequireFeature(PlanFeature.BankTransactions)]`; reading, ticking off and
cancelling don't, so a lapsed plan can't block an invoice. The AI can't query these tables (account numbers).

**Procure-to-pay and approvals** (ROADMAP.md Phase 1). **Purchase Order** (`PurchaseOrderService`, `Domain/Purchase.cs`,
page `purchase-orders`, screens `pages/purchase/`) is numbered per Indian financial year, `PO/001/2026-27`, via
`IStockPosting.NextFyNumberAsync` (series key `PO2627` in `document_series`; use it for every new document type). Two
states: `approval_status` Pending → Authorized | Rejected (saving a rejected order makes it Pending again) and `status`
Pending → Completed | Short Closed | Cancelled. Editable/deletable only until Authorized; cancel only when authorized and
nothing received. Freight, P&F and insurance are taxed at the highest line GST rate; other charges untaxed; grand total
rounded to the rupee (`PurchaseOrderService.Totals` = `poTotals` in `PurchaseOrderPages.tsx`; change both). **Approving**
is not a right on the document's page: it is Update on the rights-only page `authorisation` (Planning › Authorisation,
`ApprovalService` + `ApprovalsController`, `/api/approvals/{type}/{id}/approve|reject`; Admin VRU, Manager VR, User none).
A new approvable type adds a `Handler` in `ApprovalService.Handlers` and its table to `Tx.LockableTables`. Vendors with
purchase orders can't be deleted. Approval and edits lock the PO row (`db.LockAsync`), like Customer P.O.
**Goods Received Note** (`GoodsReceiptService`, page `goods-receipts`, `GRN/001/2026-27`): Draft → Submitted → Cancelled
against an authorized, still Pending PO. Submit/cancel lock the GRN, then the PO (same order as work orders), and change
`purchase_order_lines.received_qty`; the PO turns Completed when all is in and back to Pending on cancel (Short Closed
stays). **No stock moves on a GRN**: stock goes in with the Store Credit Note after inspection (ROADMAP.md). PO
**short close** = authorized + partly received; PO cancel and short close are refused while a draft GRN exists.
**GRN Inspection** (page `incoming-inspection`, `/api/incoming-inspections`) is recorded on a submitted GRN's lines
(`accepted_qty` + `rejected_qty` = quantity, reason for rejections; `goods_receipts.inspection_status`), under the GRN
lock. **Store Credit Note** (`StoreCreditNoteService`, page `store-credit-notes`, `SCN/001/2026-27`) is where purchased
stock goes in: accepted − `credited_qty` of an inspected GRN into a store at the PO line's amount / quantity,
`VoucherType.StoreCreditNote`; cancel reverses its ledger rows. Lock order SCN, then GRN. A GRN with a live (draft or
submitted) SCN can't be cancelled or re-inspected.
**Purchase Bill** (`PurchaseBillService`, page `purchase-bills`, `PB/001/2026-27`): one vendor invoice against accepted
quantities of that vendor's inspected GRNs (`goods_receipt_lines.billed_qty` ≤ `accepted_qty`, raised on submit under the
bill lock, then each GRN's lock in id order); a vendor invoice number is booked once. Totals reuse
`PurchaseOrderService.Totals` / `poTotals`. A live bill also blocks GRN cancel and re-inspection.
**Debit Note** (`DebitNoteService`, page `debit-notes`, `DN/001/2026-27`), two kinds: *Rejection* returns rejected GRN
quantity (`returned_qty` ≤ `rejected_qty`, PO rate, no stock moves) and *Rate Difference* debits part of a submitted bill
(`purchase_bill_lines.debited_amount` ≤ `amount`). Lock order note, then GRNs / bills in id order. A live note blocks
its GRN's cancel / re-inspection or its bill's cancel.
**Subcontract** (`Services/SubcontractService.cs`): a **Subcontract Challan** (page `subcontract-challans`, `SC/001/2026-27`)
sends material out of a store (`VoucherType.SubcontractChallan`, valuation rate) against an authorized, pending P.O. of type
Subcontract, each line for one P.O. line; lock order challan, then P.O. Processed goods come back on the ordinary GRN →
inspection → SCN, and the **SCN rate of a subcontract line = P.O. rate + material sent for that line / ordered qty**
(`SubcontractMaterial.RatesAsync`, recomputed on SCN submit), so a challan can't be cancelled once its P.O. line has
received goods. **Subcontract Orders** (page `subcontract-orders`) is a read-only view of Subcontract P.O.s. A live
challan blocks P.O. cancel; a draft one blocks short close.

**Print templates** (Settings › Print templates, **SuperAdmin only**: `[Authorize(Roles = SuperAdmin)]` on
`PrintTemplatesController` and `canEditPrintTemplates` in `SettingsPage.tsx`; Admins keep Settings › Company). Formats
belong to **Organization › Module › Group › Page**: `print_templates.page_key` is one of `PrintablePages.All`
(`customer-pos`, `sales-invoices`, `work-orders`); `GET /api/print-templates/setup` gives the tree. A page has any number
of formats, at most one default (none = built-in layout); the print screens (`InvoicePrintPage`, `pages/DocumentPrintPage.tsx`)
have a `PrintFormatPicker` (`?format=built-in|<id>`), resolved by `IPrintTemplateService.ChooseAsync`. Invoices keep a
built-in React layout; Customer P.O. / Work Order always come back rendered (`DocumentPrintService`, built-in = the
page's `PrintTemplateStarter`). The API renders and sanitizes (`PrintTemplateRenderer` → `RenderedTemplateDto { Html, Css }`);
the client shows it with `components/TemplateView.tsx` (shadow root + constructed stylesheet). The editor
(`pages/settings/PrintTemplatesTab.tsx`) sits next to a live A4 preview that re-renders via
`POST /api/print-templates/preview` `PREVIEW_DELAY_MS` after typing stops and keeps the last good preview on errors.
Rows are immutable versions (`family_id`, `version`); an issued invoice freezes `sales_invoices.print_template_id`,
drafts use the current default. Templates are per organization (tenant filter). The one cross-organization path is the
**platform admin** (`users.is_platform_admin`, set only by `--platform-admin <email>` / `--revoke-platform-admin`, read
from the DB per request): `?organizationId=` on the print-template endpoints makes `PrintTemplateScope` build a separate
`ErpDbContext` with that organization as tenant. Keep it confined to print templates; previews of another organization
use sample data only.

**Frontend.** `src/api/client.ts` handles 401 → single shared `/api/auth/refresh` → retry. `PermissionsContext`
loads `GET /api/me/permissions` to build the menu and guard routes (UI-only; the API is the real check).
Routes in `src/App.tsx` mirror each page's `route`; unbuilt pages fall through to `ComingSoonRoute`.

**Desktop.** The renderer is sandboxed with CSP `connect-src 'none'` and never sees a token: it calls
`window.erp.api.request(...)` (preload contextBridge, channel types in `electron/shared/contract.ts`), and the main
process (`electron/main/api-client.ts`) owns the session — access token in memory, refresh token in OS-encrypted
`safeStorage`, sent as a `Cookie` header; only relative `/api/…` and `/ai/…` paths are allowed. The SSE chat stream
also runs in main (`chat-stream.ts`). Modes `ERP_ENV=local|production` (URLs in `electron/main/environment.ts`) use
separate profiles. Don't relax the hardening in `security.ts`/`ipc.ts` or the Electron fuses in `package.json`.

## Rules when changing things

- **Schema changes are code-first only.** Edit `Domain/Entities.cs` + `Data/Configurations/EntityConfigurations.cs`
  (+ `DbSet` in `ErpDbContext`), generate a migration, **read the generated Up/Down**, commit model and migration
  together. If EF warns "may result in the loss of data", hand-edit to copy data first (see `AddRolesAndUserSessions`).
  RLS policies, grants, roles, views and SQL functions go in `migrationBuilder.Sql(...)`.
- **New tenant table the AI should query** needs all of: `ITenantOwned`, RLS policy + `GRANT SELECT ... TO erp_ai_ro`
  in the migration, a description in `ai-service/app/schema.py`, and an entry in `ALLOWED_TABLES`/`PAGE_TABLES`
  in `sql_guard.py`. Never grant the AI role access to `users`, `user_sessions` or `chat_audit_log`.
- **Adding a page:** `PageKeys` constant → `P(...)` row with a **new, never-reused id** and default rights in
  `Matrix` (`DefaultPermissions.cs`) → migration. When the screen exists set `implemented: true`, add the
  `<Route>` in `App.tsx`, and protect the API with `[RequirePage]`.
- **Production guard rails** in `Program.cs` and `ai-service/app/config.py` refuse to start with placeholder
  secrets, demo seed, or `Database:MigrateOnStartup`. Don't weaken them; migrations run as a one-off job (`--migrate`).
- Connection pools are deliberately small (shared Aiven plan, ~17 usable connections) and configured for
  transaction pooling (`Max Auto Prepare=0`, no server-side prepared statements). Keep it that way.
- Real `.env*` files hold secrets and are gitignored; only `*.example` templates are committed. Update the
  templates (and README's configuration table) when adding a variable. Never read secrets into commits or output.
- New screen or endpoint: add a screen test (use `renderScreen`/`mockApi`/`perm` from `frontend/src/test/utils.tsx`),
  API integration tests, a route case in `App.test.tsx`, an e2e journey in `e2e/screens.spec.ts`, and a manual
  check in `scripts/manual-checks.json` (see TESTING.md).
- **Keep `desktop/src` in sync with `frontend/src`.** The desktop renderer is a copy of the web app; when a screen
  changes on the web, copy it to desktop. Only `api/client.ts`, `auth/AuthContext.tsx`, `auth/PrivateRoute.tsx`,
  `main.tsx`, `pages/LoginPage.tsx` and `chat/events.ts` differ on purpose (plus desktop-only `pages/account/DevicesPage.tsx`).
  Desktop uses HashRouter. `styles.css` = the web file + the desktop-only block at the end ("Desktop app"); `App.tsx` =
  the web routes + `account/devices`; `api/client.ts` keeps its bridge header and session calls, the data types and
  calls below "Business data" are the web ones. Electron refuses pop-ups, so never use `target="_blank"` for in-app links.
  A server URL saved by an older desktop version in `%APPDATA%\ERP Platform (Local)\settings.json` overrides the
  mode's default and there is no UI to change it: if "local" desktop shows production data or 404s on new screens,
  check that file first (`ERP_SERVER_URL` overrides both, as the Electron e2e tests do).
- Running `dotnet test` rebuilds `Erp.Api` and stops a `dotnet watch` started by `dev.sh`; restart the API afterwards.
- **P.O. quantities only change under the P.O. row lock.** Work orders and invoices call `db.LockAsync<CustomerPo>("customer_pos", …)`
  inside their transaction *before* posting stock (always P.O. first, then balances), then adjust `produced_qty` /
  `invoiced_qty`. Keep that order in any new document that consumes a P.O. (e.g. delivery challans), and recompute the
  P.O. status (Completed ⇄ Confirmed) in the same transaction.
- **Editing or deleting a draft takes its row lock** (`db.LockAsync` inside `Tx.InTransactionAsync`), like submitting it: without
  it a draft changed during a submit shows other quantities than the stock it moved (`StockIntegrityTests`).
- **"Today" is `clock.BusinessDate()`** (India, UTC+5:30; `SalesSupport.cs`), never the UTC date: until 05:30 IST that is still
  yesterday. Web: `today()` in `pages/inventory/format.ts`. Tests: `TimeProvider.System.BusinessDate()`.
- Item saves send `loadedStockQuantity` (the stock the form was opened with): stock is only adjusted when the user changed the
  figure, and a correction made from an out-of-date figure gets a 409. Cancelling an order (`OrderService`) reverses its ledger rows.
- **Replacing document lines on edit:** don't set `Id = Guid.NewGuid()` on new line entities added to a tracked
  parent's collection; EF then treats them as existing rows and the UPDATE fails. Let the DB default generate it.
- Invoice money maths lives in `Money.Line` / `Money.RoundToRupee` (API) and `lineMaths` (`InvoicePages.tsx`); change both
  together. Customer billing fields are snapshotted onto the invoice on save and on submit; never re-read them for print.
- **Categories and HSN / SAC codes** (`ItemMasterService`, pages `categories` / `hsn-codes`, tables `item_categories` /
  `hsn_codes`) are masters of the **text** items keep in `products.category` / `products.hsn_code` (the AI, Analytics and
  `ml/erp_ml/gold.py` read those columns, so don't replace them with foreign keys). Item saves go through
  `ItemMasters.CategoryAsync` / `HsnAsync` (adds unknown names / codes, refuses inactive ones); renames in the masters are
  written through to the items and must call `ProductService.InvalidateCacheAsync` (item lists are cached in Redis).
- **Engineering** (Master › Engineering): **Materials** (page `materials`, grades; `products.material_id` FK) and **Processes**
  (page `processes`, In-house / Subcontract, hourly rate) in `EngineeringMasterService`; **BOM** (`BomService`, page
  `bill-of-materials`, `/production/bom`, `Domain/Bom.cs`): revisions Draft → Active → Obsolete, at most one Active per item
  (partial unique index `ux_boms_active_product`) and one draft (checked in code); activating locks the BOM row, obsoletes the
  previous active one and re-checks for cycles through active BOMs. Quantities are decimals; `GET /api/boms/requirements`
  rounds them up for work orders (integer quantities, "Fill from BOM"). Cost maths `BomService.LineAmount` /
  `OperationCost` = `bomLineAmount` / `bomOperationCost` (`BomPages.tsx`); change both. An item with BOMs or on BOM lines
  can't be deleted. The AI can query materials, processes and BOMs (`ExposePurchaseEngineeringLabourToAi`).
- **Machines, terms, rejection reasons** (`GeneralMasterService`): Machine Register (page `machines`, `/maintenance/machines`), Master ›
  General › Terms & Conditions (`terms`, kinds Payment / Delivery) and Rejection Reasons (`rejection-reasons`). Terms and reasons are
  only suggestions (`components/MasterSuggestions.tsx`, `<datalist>`): documents copy the text. The AI can't query them.
- **Excel Upload** (page `master-upload`, `/master/excel-upload`, `MasterUploadService`): each master is a `MasterSheet<Entity, UpsertRequest>` in
  `MasterSheets.cs`. A row becomes the Upsert…Request of the master's own screen and goes through the same static `Apply` and validation attributes, so a
  field added to a master needs the same name on entity and request, plus a column there. Check and import run the same code; one error = nothing saved;
  blank cells change nothing; customers and vendors are found by name. Rights: `master-upload` **and** Write / Update on the master's page. Opening stock
  only for new items, through `IStockPosting.PostNewItemsAsync`. The 5 MB body limit is set in five places (controller, both nginx files, k8s ingress,
  desktop `api-client.ts`). Uploaded workbooks are untrusted: keep the unpacked-size check and never calculate formulas.
- **States** are a fixed GST list (`Domain/IndianStates.cs` = `components/IndianStates.tsx`; change both), not a master: save every
  address state through `IndianStates.Normalize(state, country)` and compare only with `SalesInvoiceService.IsInterState(company, state, partyCountry)` (the country keeps a foreign "GA" from becoming Goa), because the
  state decides CGST + SGST or IGST ("MH" = "Maharashtra"). An issued document decides that from **its own frozen copy**, never the
  party's live record: `BillingState` + `BillingCountry` on sales, labour and proforma invoices (a credit note uses its invoices'),
  `VendorState` + `VendorCountry` on purchase bills, debit notes and expense bills, copied on save and again on submit
  (migration `FreezePartyCountryOnDocuments`). Otherwise editing a customer would change filed GSTR-1s, Tally files and the ledger.
- `products.is_active` has no EF default on purpose (EF skips an explicit `false` on insert when a bool has a default);
  inactive items are filtered out of `/api/stock/items`, not out of `/api/products`.
- **Print templates are untrusted input.** Keep the whole pipeline in `PrintTemplateRenderer`: data model values are
  HTML-escaped before rendering (only `*_html` fields add `<br>`), Scriban has no template loader and runs with loop/
  recursion/output/time limits, output goes through HtmlSanitizer (no scripts, handlers, frames, forms, links or
  external URLs; images only `data:image/png|jpeg|gif|webp`), CSS loses `@import` and remote `url()`. Never render a
  template with `dangerouslySetInnerHTML`, an iframe, or `<style>`: use `TemplateView`. Don't relax either CSP for it
  (web `style-src 'self'`, desktop `default-src 'none'`); constructed stylesheets work under both, which is why
  `style=""` attributes are converted to generated classes. A new variable goes in the page's model (`InvoiceModel`,
  `CustomerPoModel`, `WorkOrderModel`), its starter (`PrintTemplateStarter`) and `PAGES[page].variables` in
  `PrintTemplatesTab.tsx`. A new printable page needs all of: `PrintablePages.All` + a migration for the
  `ck_print_templates_page_key` check, a model + sample + starter, a `/print` endpoint, a case in
  `DocumentPrintService.PreviewModelAsync`, `PAGES` in the tab, and a print route. Never edit a template row in place:
  `UpdateAsync` adds version n+1 and archives the old one so frozen invoices reprint identically.
- **Stock changes only through `IStockPosting.PostAsync`** (inside a transaction, after `EnsureDefaultStoreAsync`). Never
  update `products.stock_quantity` or `stock_balances` directly: the invariant is stock_quantity = sum of balances, and
  every movement needs a ledger row. New stock documents (GRN, delivery challan…) follow the Stock Entry pattern:
  Draft → Submitted (post) → Cancelled (reverse the voucher's ledger rows), numbers from `NextNumberAsync(prefix)`.
  Work orders (`VoucherType.WorkOrder`) and sales invoices (`VoucherType.SalesInvoice`) follow it too.
- Vite's watcher can miss files written by scripts on Windows; if the dev app shows old code, `touch` the files.
- `ai-service/.env` is used only by `dev.sh`; `run-local.sh` sets `AI_SERVICE_ENV_FILE=none` so the root env file wins.

## Demo data

`--seed` (dev only) creates *Demo Corp* and *Other Tenant Ltd* (used by tests to prove isolation). The seed has no
customer P.O.s, work orders or invoices; `e2e/sales.spec.ts` creates its own and cancels them.
Logins: `admin@demo.com` / `Admin@123` (SuperAdmin), `manager@demo.com` / `Manager@123` (Admin),
`lead@demo.com` / `Lead@12345` (Manager), `staff@demo.com` / `Staff@1234` (User).
`Data/GstDemoData.cs` seeds a third organization, also into an existing database: `gst@demo.com` / `Gst@12345` (SuperAdmin, Pro Max), with
documents for every GSTR-1 table and for Tally. `Gstr1AndTallyTests` and `e2e/gst-returns.spec.ts` check its exact figures: change them together.
`Data/BankDemoData.cs` adds bank transactions to the same organization in a step of its own (`BankingTests` checks the balances).
