# Roadmap: full manufacturing ERP

Target: the functional description dated 2026-12-09 (manufacturing ERP for small and medium industries: order-to-cash,
procure-to-pay, planning, shop floor, inventory, QC, maintenance, HR, accounts, reports). This file maps that description
onto this codebase, in build order, and records **where we left off**. Update the status column and the "Where we left
off" section at the end of every work session.

Status: ✅ done · 🟡 partly done · ⬜ not started · ⏸ deliberately deferred (see notes)

## Decisions (differences from the description, on purpose)

- **Sessions survive a refresh.** The description notes that the reference system logs users out on refresh or a typed
  URL. We keep our refresh-token cookie; deep links and refresh keep working.
- **Numbering.** New documents (from Purchase Orders on) are numbered per financial year (April to March), formatted
  `PREFIX/NNN/YYYY-YY`, e.g. `PO/001/2026-27`, through `IStockPosting.NextFyNumberAsync`. Existing documents (CPO-, WO-,
  SI-, SE-) keep their numbering until they are reworked.
- **Approval.** Documents that need approval carry `approval_status` Pending → Authorized (or Rejected), separate from
  the document status. Who may approve = the **Update** right on the rights-only page `authorisation`, plus the
  rights on the document's own page. Planning › Authorisation is the common approval screen. This replaces the
  description's separate "Authority Manage Master": approval rights are ordinary page rights here.
- **Stock rule.** As in the description, stock goes up only through Store Credit Notes (and production), down
  only through issue notes, DCs and invoices, always via `IStockPosting.PostAsync`.
- **Menu labels** are plain English (no raw developer names); no "Maintanence" typos.
- **Raj Fish vertical (§7.11)** is client-specific: ⏸ deferred until asked for.
- **Public landing page, QR-code login, network speed/ping in the top bar**: ⏸ deferred (low value for an internal app).

## Phases

### Phase 0: already in place before this roadmap
| Area | Status | Notes |
|---|---|---|
| Users, roles, page rights (User / Role Rights masters) | ✅ | `DefaultPermissions.cs`, SuperAdmin > Admin > Manager > User |
| Customers, Vendors, Items, UOM, Stores | ✅ | Vendors added 2026-12-09 |
| Customer P.O. → Work Order → Sales Invoice (+ print templates) | ✅ | make-to-order flow, README § Sales flow |
| Stock Entries, Stock Position / Details / Ledger | ✅ | |
| Dashboard, Analytics, AI Assistant, Messages (E2E encrypted), 2FA | ✅ | |

### Phase 1: procure-to-pay core
| Item | Status | Notes |
|---|---|---|
| Financial-year numbering helper | ✅ | `NextFyNumberAsync`, series key `PO2627` in `document_series` |
| Approval workflow (Pending / Authorized / Rejected) + Planning › Authorisation screen | ✅ | page `authorisation` (id 54); POs first, other types plug into `ApprovalService` |
| Purchase Order (vendor, lines, GST, freight, terms; type Purchase / Subcontract) | ✅ | page `purchase-orders` (id 14) |
| Goods Received Note against a PO (received qty, no stock yet) + PO short close | ✅ | page `goods-receipts` (id 33), `GoodsReceiptService` |
| GRN Inspection (accepted / rejected qty) | ✅ | page `incoming-inspection` (id 20), recorded on the GRN lines; `/api/incoming-inspections` |
| Store Credit Note (accepted qty into stores = stock in) | ✅ | page `store-credit-notes` (id 55), `StoreCreditNoteService`, `VoucherType.StoreCreditNote` |
| Purchase Bill / vendor Tax Invoice against GRN | ✅ | page `purchase-bills` (id 15), `PurchaseBillService`; against accepted GRN qty |
| Debit Note (rejection return, rate difference on a bill) | ✅ | page `debit-notes` (id 56), `DebitNoteService` |
| Subcontract Challan (material out to the vendor of a Subcontract PO) | ✅ | page `subcontract-challans` (id 32), `SubcontractChallanService`, `VoucherType.SubcontractChallan` |
| Subcontract Orders (Subcontract POs: material sent, received back) | ✅ | page `subcontract-orders` (id 31), read-only view, `SubcontractOrderService` |

### Phase 2: sales cycle depth
| Item | Status | Notes |
|---|---|---|
| Approval on Customer P.O. (Sales PO) | ✅ | `ApprovalService` type `customer-po`; authorizing = confirming (migration `AddCustomerPoApproval`) |
| Quotation (+ approval) → Customer P.O. | ✅ | page `quotations` (id 57), `QuotationService`, approval type `quotation`; `customer_pos.quotation_id` |
| Leads, Customer Enquiry, Feasibility Study | ✅ | pages `leads` (58), `enquiries` (59), `checklists` (60, Master › General); `LeadService`, `EnquiryService`; `sales_quotations.enquiry_id` |
| Contract Review, Risk Analysis | ✅ | on a confirmed Customer P.O. (`customer_pos.contract_review`, `risk_level`), answers in `checklist_answers` |
| Proforma Invoice | ✅ | page `proforma-invoices` (61), `ProformaInvoiceService`, `PI/001/2026-27`, from a confirmed Customer P.O.; built-in print |
| Delivery Challan → Tax Invoice (invoice against DC) | ✅ | page `delivery-challans` (id 30), `DeliveryChallanService`; `customer_po_lines.dispatched_qty`, `sales_invoices.delivery_challan_id` |
| Export Invoice (currency, rate) | ✅ | `sales_invoices.invoice_type` Export + currency/exchange rate/LUT or IGST/shipping; Currency master page `currencies` (62) |
| Credit Note | ✅ | page `credit-notes` (63), `CreditNoteService`, `CN/001/2026-27`: Sales Return (stock back in) / Rate Difference on issued invoices; built-in print |
| Labour work: GRN cum DC → Store Credit Note → DC → Labour Invoice | ✅ | pages `labour-work-orders` (28), `labour-challans` (64), `labour-work-invoices` (29); `LabourWorkService.cs`; no stock ledger (no labour SCN) |

### Phase 3: masters for the rest
| Item | Status | Notes |
|---|---|---|
| Category, HSN/SAC, Material, Process, BOM, Factors, Grouping, Item Price Update | 🟡 | Done: Categories (65), HSN / SAC (66), Materials (67), Processes (68), BOM (page `bill-of-materials`, id 36) + Fill from BOM on work orders. Open: Factors, Grouping, Item Price Update (meaning to confirm with the user) |
| Machine, Terms & Conditions, States, Rejection reasons, Master Excel upload | ✅ | Machine Register (41), Terms & Conditions (70), Rejection Reasons (71); States = fixed GST list; Excel Upload (79): items, customers, vendors, HSN / SAC, materials, processes, machines |
| Account masters: Expense / Income heads, Bank, Currency + daily rate, Project Type, Cost Centre | 🟡 | Currency + daily rate (session 8) and Bank (Accounts › Bank Accounts, session 16) done; heads are typed text with suggestions |
| Company details (exists as Settings › Company) | ✅ | |

### Phase 4: planning and production
| Item | Status | Notes |
|---|---|---|
| Job Card / Job Order from a Customer P.O. | ⬜ | page `job-cards` (id 35); relation to existing Work Orders to decide |
| Route Card release / Route Card | ⬜ | |
| Material and Assembly Requirement Analysis (MRP from BOM vs stock) | ⬜ | page `mrp` (id 34) |
| Material Issue Note → return GRN → SCN; Daily Production Log | ⬜ | |
| Estimation, BOM costing | ⬜ | |

### Phase 5: inventory depth
| Item | Status | Notes |
|---|---|---|
| Stock Issue Request, Stock Transfer Note, Inter-store transfer, Consumable issue, Tool crib issue/return | ⬜ | |
| Stock Position with WIP, ROL/MOL, non-moving filter, source screen, Export | ⬜ | |

### Phase 6: QC, maintenance, HR, accounts
| Item | Status | Notes |
|---|---|---|
| Inspection master, Defects master, Final Inspection (printable) | ⬜ | pages 21, 39, 40 |
| Machine register, PM schedule, Breakdown, Gauge calibration | 🟡 | Machine register (41) done in Phase 3; pages 42, 43 open |
| Employees, Leave (approval), Attendance (Excel import), Salary, Staff loan | ⬜ | pages 22, 23, 44, 45 |
| Paid plans (Free / Pro / Pro Max, Razorpay); e-invoice and e-way bill | ✅ | `BillingService`, `GstDocumentService` |
| GSTR-1 (JSON for the portal), Tally upload (ledgers and vouchers XML) | ✅ | pages 72, 73; `Gstr1Service`, `TallyService`; not yet tried on the real portal / Tally |
| Payments, Receipts, Advance adjustment, Service bills, Bank transactions | ✅ | pages 18, 19, 74 (accounts), 75 (statement), 76 (expense bills); `BankingService`, `ExpenseBillService` |
| Journal Vouchers, own ledgers | ✅ | page 37; `JournalService`; no ledger settles an invoice from here |
| Profit & Loss, Balance Sheet | ✅ | pages 77, 78; `FinancialStatementService`, `StockValues` |
| General Ledger (trial balance, ledger statements) | ✅ | page 38; `GeneralLedgerService` over `AccountingBooks`, shared with the Tally file |

### Phase 7: dashboard, reports, tools
| Item | Status | Notes |
|---|---|---|
| Dashboard tabs (Sales, Purchase, Subcontract, Job card, Inventory, Finance), period filter, CSV export | 🟡 | Overview + Analytics exist |
| Reports: track, pending, GST (GSTR-1, ITC-04, HSN summary), TDS, vendor rating | ⬜ | |
| List-screen extras on every document: column chooser, page size 10/20/50, export with date range | ⬜ | |
| Global instant search, Document Control (QMS), Excel import templates for documents (masters: done, page 79) | ⬜ | |

## Where we left off

**2026-12-21 (session 17)**: **Review fixes before committing** (migration `FreezePartyCountryOnDocuments`; no new screens). Four project agents
(`.claude/agents/`: code-reviewer, test-runner, e2e-checker, project-guardian) checked the branch; fixed what they found:
- **Tax split frozen on issued documents**: sales, labour and proforma invoices keep `billing_country`; purchase bills, debit notes and expense bills keep
  `vendor_state` + `vendor_country` (copied on save and on submit, backfilled from today's parties). Editing a customer or vendor no longer changes
  filed GSTR-1s, Tally files or the ledger. Purchase orders still read the vendor's live details (not in the books).
- **What's owed never goes below zero**: a credit / debit note on a document with receipts / payments may take off only what it still owes
  (`Settlements.EnsureNoteFitsAsync`); the user moves the rest of the receipt to an advance first. Decision to confirm with the user: refusing, rather than
  turning the excess into an advance automatically.
- Simulated payments show no payment page link (the desktop app opens only https links); the inspection screen no longer loses typed figures to a late load;
  preview samples use the India date; `AI_TIMEOUT_SECONDS` documented; `*.log` ignored; line-ending churn undone; Units of measure got its e2e journey.
- **Open**: EF Core packages on two versions (8.0.10 / 8.0.11, MSB3277 warnings, as on main); `reader.py` and `.vscode/launch.json` untracked, keep or drop is
  the user's call; `frontend/tsconfig.tsbuildinfo` is tracked build output. Nothing committed yet.

**2026-12-17 (session 16)**: **Paid plans, E-Invoice and E-Way Bill buttons** (migration `AddPlansAndGstDocuments`; Settings › Plan & billing), decided
with the user: Razorpay, live API through a GSP (ClearTax), 30-day plans at ₹999 / ₹2,499 (placeholder prices), these two buttons first.
- Paid for Pro and Pro Max on Razorpay's real test page (test keys, Netbanking) on 2026-12-17; the webhook and live keys are untried, and so is the **ClearTax sandbox**. Do that before selling.
- **Test mode** box in Settings › Plan & billing with *Back to Free*; keys come from `.env` (README § Plans and payments).
- Not done: a GST invoice for the plan fee itself, refunds, automatic renewal, reminders before a plan ends, IRN fields as print template variables
  (they are printed above every layout instead), port and country codes on export e-invoices, updating the vehicle or extending an e-way bill.
- **GSTR-1 and Tally upload** done too (migration `AddGstr1AndTallyPages`, README § GSTR-1 and Tally upload), so both Pro options and the second half of
  Pro Max are on sale. Dummy data: `gst@demo.com`. **Not yet tried on the GST portal / Offline Tool or in a real Tally**: do that before selling.
  Not done: amendments of filed months, locking a filed month, own ledger names for Tally, delivery challans in table 13.
- **Bank transactions** done (migration `AddBanking`, README § Accounts), so all of Pro Max is on sale. Dummy data on `gst@demo.com`. Decisions: it records
  money and never moves it; no drafts; recording needs the plan, reading and cancelling don't; *Rejection* debit notes don't reduce a bill.
  Not done: bank statement import, TDS reports, exchange differences as their own entry, customer refunds.
- **Receipts, payments, transfers and expense bills in the Tally file** done (no migration; README § GSTR-1 and Tally upload).
- **General Ledger** done (migration `ImplementGeneralLedger`: only switches the page on). Also corrected in the Tally file: debit notes for rejected goods
  are left out, and capital and loans are no longer income. It reads all documents up to the end date on every request; if that gets slow for a large
  organization, store yearly closing balances. Not done: print layout.
- **Journal Vouchers** done (migration `AddJournalVouchers`), with the organization's own ledgers. Not done: closing a year against changes, recurring vouchers, print.
- **Profit & Loss and Balance Sheet** done (migration `AddFinancialStatements`, README § Accounts). Decisions: periodic method; stock put in without a purchase is
  capital, not profit; unbilled receipts are accrued; undelivered challans and subcontract material stay in stock. Known limits: no comparison with the year before,
  no Schedule III layout, print or cash flow statement; material left at a subcontractor when a P.O. is short closed is written off on every date, as the closing day isn't stored.
- **Master Excel upload** (migration `AddMasterUpload`, page `master-upload`, id 79, `/master/excel-upload`, `MasterUploadService`, `MasterSheet(s).cs`,
  `UploadWorkbook.cs` with ClosedXML, `ExcelUploadPage.tsx`): seven masters, checked first, all rows or none. Not covered: units, stores, categories
  (made by the items), terms, rejection reasons, BOMs and the quantities of existing stock.
- **Next:** the other account masters; closing a year against changes.

**2026-12-16 (session 15)**: **Machine Register, Terms & Conditions, Rejection Reasons, States** (migration
`AddMachinesTermsRejectionReasons`; Factors / Grouping / Item Price Update skipped, they still wait for the user, see session 10).
- **Machine Register** sits on the existing page 41 (Maintenance), so Phase 6's register is done too; breakdowns, PM and job cards
  should point at `machines`.
- **Decision: States is a fixed list, not a master** (`Domain/IndianStates.cs`). The state was free text and an "MH" customer of a
  "Maharashtra" company was charged IGST. Short forms, GST codes and old names are saved as the official name; existing rows are
  matched when compared, so reprints of such documents now show CGST + SGST (totals unchanged).
- Terms are payment / delivery lines of 200 characters, the fields documents already have. Not done: long general conditions (no
  purchase order or quotation print exists to show them), AI access, a GSTIN / state mismatch warning.
- **Next:** Master Excel upload, then the account masters (expense / income heads, bank, project type, cost centre).

**2026-12-16 (session 14)**: **Active Sessions** (Master › Users › Active Sessions, page 69, migration `AddActiveSessionsPage`): end one
session, all of a user's, or everyone's; open chat streams of an ended session close too. **Next** is unchanged (session 10).

**2026-12-16 (session 13)**: **Web app on session cookies**: no token in `localStorage` any more (README § Sessions, CLAUDE.md › Web
session). Two tabs renewing at the same moment no longer sign each other out. No migration, no new setting. **Deploy the API before
(or with) the static site**: the new web app can't sign in against the old API. Tabs open during the deploy need one reload.
**Next** is unchanged (session 10).

**2026-12-16 (session 12)**: **Token binding**: a token copied out of one browser (e.g. a SuperAdmin's, pasted into a Manager's)
used to open that user's portal; now API and AI service answer 401 (README § Authentication, CLAUDE.md › Auth). No migration, no new
setting. Desktop is now 1.7.0 in `package.json`, **not released yet**: older desktop apps keep working with unbound tokens until
they update; once nobody uses them, drop `TokenBinding.CanBind`. **Not covered:** someone who copies the *cookies* as well from an
unlocked computer. **Next** is unchanged (session 10).

**2026-12-16 (session 11)**: **Bug review**, no new features and no migration. Fixed, each with a test: cancelling an order never
gave its stock back; saving an item from an old (or cached) list undid stock moved since; work orders, sales invoices and stock
entries could be edited or deleted while being submitted; "today" was the UTC date (before 05:30 IST today's date was refused);
line amounts used the unrounded rate; a reversal could log more value than the store held; deleting an item on a labour work
order gave a 500. **Not done:** stock lost to orders cancelled *before* this fix isn't corrected automatically. **Next** is
unchanged (session 10).

**2026-12-10 (session 10)**: **Phase 3, first five masters** done and tested (backend unit 163, integration 209, web vitest
390, desktop 480, Playwright `screens.spec.ts` + `sales.spec.ts` 36/36; manual checks, README, CLAUDE.md).
- **Categories** and **HSN / SAC codes** (Master › Inventory, pages 65 / 66, migration `AddCategoriesAndHsnCodes` with a
  backfill from existing items). **Decision:** items keep the text columns `products.category` / `hsn_code` (AI, Analytics
  and `ml/erp_ml/gold.py` read them); the masters auto-add unknown names / codes typed on an item, refuse inactive ones, and
  write renames through to the items. An HSN code carries a GST %; picking it fills the item's GST, and a rate change can be
  applied to its items.
- **Materials** (grades, density) and **Processes** (In-house / Subcontract, hourly rate): new group Master › Engineering
  (108), pages 67 / 68, migration `AddMaterialsAndProcesses`; items get `material_id`.
- **BOM** (page 36 now implemented, migration `AddBillsOfMaterials`): components (decimal qty + scrap %) and routing
  (process, set-up per batch, cycle per unit) for a batch quantity, estimated cost at standard cost / process rate;
  revisions Draft → Active (one per item) → Obsolete, New revision copies; no item inside its own tree (checked through
  active sub-assembly BOMs). Work orders get **Fill from BOM** (`GET /api/boms/requirements`, rounded up because work-order
  quantities are integers). Items with BOMs can't be deleted.
- Fixed on the way: the Subcontract e2e picked the first item in the list, which could be a zero-stock `E2E-` item left by
  another journey; it now picks a seeded `SKU-` item. `InventoryPages.test.tsx` expects the new `materialId` field.
- Not done: multi-level BOM explosion on work orders (only the item's own active BOM), BOM
  print, work-order routing / operations (Phase 4 shop floor), standard-cost roll-up from BOMs.
- **Customer P.O. editing** (asked by the user): draft edits fixed (a switched item took the old item's rate and GST; an item could
  be picked twice; rate / GST rounded before the amount; edits now take the P.O. lock). **Amendments of confirmed P.O.s**
  (migration `AddCustomerPoAmendments`), decided with the user: re-authorized in Planning › Authorisation (P.O. on hold meanwhile:
  nothing raised or submitted from it), every replaced version kept, lines with documents keep item and quantity ≥ done, new rate
  for future invoices only. Not done: the print of the P.O. doesn't show the amendment number; no "withdraw amendment" (the
  author amends it back); the contract review isn't reset by an amendment.
- **AI access to purchasing, engineering and labour** (asked by the user, migration `ExposePurchaseEngineeringLabourToAi`):
  vendors (no bank details / PAN, column grant), purchase orders, GRNs, materials, processes, BOMs, labour orders / challans /
  invoices for the chat (Groq and the local model); erp-tiny retrained with 26 new question templates (`ml/erp_ml/gold.py`),
  and earlier today with customer cities ("how many places are there?"). Then purchase bills and debit notes (migration
  `ExposePurchaseBillsAndDebitNotesToAi`, 13 more templates), then credit notes, store credit notes and stores (migration
  `ExposeCreditNotesAndStoreCreditNotesToAi`, 13 more), then delivery challans and proforma invoices (migration
  `ExposeDeliveryChallansAndProformasToAi`, 11 more). Still not exposed: subcontract challans, quotations, CRM. The retrained model was published on 2026-12-11 (gate 99.9% execution accuracy) to the private HF repo, commit
  `70ae99675af153e30cf83a81198816b76e7eebe5` (`660d7a2…` is the first upload of 2026-11-29, `041d225…` the one of
  2026-12-04). Same day, erp-tiny moved to rotary position embeddings + RMSNorm (17.3M parameters; pretraining at batch 16 ×
  accumulation 2 to fit 6 GB) and was retrained: exact SQL 99.7%, execution 99.9%, maths 109/109 (was 99), off-topic 40/40,
  with history 591/594; published as HF commit `cc237bf0b679496bed3587ca2769701be36e502b`. **Render must build the new
  code before that `MODEL_URL` is set** (the old `Config` refuses the new checkpoint); `70ae996…` is the rollback.
- **Next:** Factors, Grouping, Item Price Update, once the user says what Factors and Grouping mean (and whether Item
  Price Update = bulk update of price / standard cost).

**2026-12-10 (session 9)**: **Labour work** done and tested (migration `AddLabourWork`; API integration `LabourWorkTests`, web +
desktop screen tests `LabourPages.test.tsx`, App route cases, Playwright e2e in `sales.spec.ts`, manual checks). **Phase 2 is
complete.** Built in session 8's last hour; this session verified it (full test suites) and wrote the docs.
- **Labour Work Order** (`LW/001/2026-27`, Sales & Labour Work › Labour Work, page 28): the description's "GRN cum DC". A
  customer's material received against their delivery challan (no., date, their P.O. ref.), kept in a store; lines = item
  (from Items, so it can be named and printed), process, quantity, labour rate, GST, SAC. Draft → **Received** (Submitted) →
  **Completed** (everything returned) / Cancelled (only with no live challan).
- **Decision: no stock ledger and no labour Store Credit Note.** The material is the customer's; posting it (at zero value)
  would pull down the moving-average rate of our own stock of the same item. What is held = received − returned per line,
  shown on the order. Say if customer material should appear in Stock Position (it would need its own store type or a
  separate "customer stock" view, Phase 5).
- **Labour Delivery Challan** (`LDC/001/2026-27`, page 64, new id): order › **Return material**; lines ≤ still with us; submit
  raises `returned_qty` (order lock) and completes the order; cancel re-opens it, refused while a live labour invoice bills it.
- **Labour Invoice** (`LI/001/2026-27`, page 29): challan › **Labour invoice**; lines ≤ challan qty − invoiced, at the order
  line's rate / GST (editable on the draft), process and SAC copied; billing details snapshotted on save and submit;
  submit raises `labour_challan_lines.invoiced_qty` under the challan lock. Built-in A4 print "Tax Invoice (Job Work)" at
  `/sales/labour-work-invoices/:id/print` (not in Print templates).
- Lock order: invoice → challan → order. Rights: Admin VRWUD on all three; Manager VRWU; User VRWU on orders and challans,
  nothing on labour invoices.
- Not done: AI access to the three tables (no RLS / grant / `PAGE_TABLES`), challan print, scrap / rejection of customer
  material, one invoice across several challans, recording receipts (Accounts, Phase 6).
- **Next:** Phase 3 (masters: Category, HSN/SAC, Material, Process, BOM, …) unless the user picks otherwise.

**2026-12-09 (session 8)**: rest of Phase 2, in table order. **Leads → Customer Enquiry → Feasibility Study** done and
tested (migration `AddLeadsEnquiriesChecklists`; API integration `CrmTests`, web + desktop screen tests
`CrmPages.test.tsx`, Playwright e2e in `sales.spec.ts`, manual checks).
- **Checklists** (Master › General › Checklists, page 60, new group `master-general` id 107): one question master for the
  three checklists of the description: Feasibility (enquiry), Contract Review and Risk Analysis (Customer P.O., next).
  "Add standard questions" seeds a starter set per kind (`Checklists.Standard`) once. Documents store their answers in
  `checklist_answers` (kind + document id) with a **copy of the question text**, so editing or deleting a question never
  changes what was recorded. Answers are Yes / No / N/A; a No needs a remark (API `Checklists.Validate` and the
  `ChecklistEditor` component, reused for contract review / risk analysis).
- **Lead** (`LD/001/2026-27`, Sales › Orders › Leads, page 58): company, contact, source, requirement, next follow-up
  (the list flags and filters due ones), stage New → Contacted → Qualified, then **Converted** (creates a customer from the
  lead, refused if one with that name exists, or links an existing one; creating needs Write on Customers) or **Lost**
  (reason). Converted leads can't be edited or deleted.
- **Customer Enquiry** (`EN/001/2026-27`, page 59): customer (optionally from a converted lead of that customer), their
  RFQ no., required by, lines = an item from the master **or a description** (items not in the master yet), quantity,
  target rate. **Feasibility study** on the enquiry: answers + Feasible / Not Feasible (+ remarks, required for Not
  Feasible). Changing the customer or lines of a studied enquiry sets it back to Pending. Status Open → **Quoted** (a
  quotation made with `?enquiryId=`; only when Feasible; `UpsertQuotationRequest.EnquiryId`, checked under the enquiry
  lock; deleting the quotation re-opens it) or **Regretted** (reason). The quotation starts with the enquiry's customer
  (locked), its master items at the target rate (else the item price) and its RFQ no.; described lines are listed for
  the user to add to Items first. Lock order enquiry, then quotation.
- Rights: Admin VRWUD on all three; Manager the same minus Delete; User leads / enquiries VRWU, checklists VR.
- Not done: AI access to the new tables (no RLS / grant / `PAGE_TABLES` yet), lead activity log / reminders, enquiry
  print, item creation straight from a described enquiry line.
- **Contract Review and Risk Analysis** done and tested (migration `AddContractReviewRiskAnalysis`; `CrmTests`, screen tests
  in `CrmPages.test.tsx`, e2e, manual check). On a **confirmed** Customer P.O. (after approval, the description's order),
  with Update on `customer-pos`: contract review = checklist + Accepted / Accepted with Deviations / Not Accepted
  (the last two need remarks), then risk analysis = checklist + Low / Medium / High (High needs remarks), only after an
  accepting review; reviewing again as Not Accepted clears the risk analysis. Both can be re-recorded while the P.O. is
  confirmed and are read-only after. The P.O. list has a Review column; the AI schema text knows the two columns (the
  table was already granted). **Decision:** they are records and don't block work orders, challans or invoices; say if a
  Not Accepted review (or a missing one) should stop production.
- **Proforma Invoice** done and tested (migration `AddProformaInvoices`, page 61, Sales › Invoices › Proforma Invoices;
  `ProformaInvoiceTests`, `ProformaPages.test.tsx`, e2e, manual check). `PI/001/2026-27` from a **confirmed** Customer P.O.
  (P.O. › **Proforma invoice**, or pick an open P.O.): lines = P.O. lines at the P.O. rate and GST, quantity ≤ ordered −
  invoiced; advance % (amount rounded to the rupee), valid until (issued + past = Expired), payment terms. Draft →
  Submitted (shown **Issued**; billing details copied again) → Cancelled. It moves no stock and changes no P.O. quantity,
  so only its own row is locked; a P.O. can't be cancelled while a draft or issued proforma exists. Built-in A4 print at
  `/sales/proforma-invoices/:id/print` (not in Print templates yet: add it to `PrintablePages` when asked). Rights: Admin
  VRWUD, Manager / User VRWU. Not done: recording the advance received (Accounts › Receipts, Phase 6), AI access.
- **Currency master + Export Invoice** done and tested (migration `AddCurrenciesAndExportInvoices`, page 62 Master ›
  General › **Currencies**; `ExportInvoiceTests`, `CurrenciesPage.test.tsx`, `SalesPages.test.tsx` export cases, e2e,
  manual check). The description's "Currency" and "Currency Today" are one screen: `currencies` (3-letter code, never
  INR, unique per organization) + `currency_rates` (₹ per unit per date, one per day, saving the same day replaces, no
  future dates). An export invoice is an ordinary sales invoice with `invoice_type` = Export (not a new document type:
  same `SI-` numbers, stock, P.O./challan quantities and cancel), `currency_code`, `exchange_rate` (typed, else the
  latest master rate on or before the invoice date; frozen on the invoice), `export_tax_mode` **LUT** (GST 0) or **IGST**
  (line GST as IGST; exports are always inter-state), ports, country, shipping bill. Lines carry `foreign_rate`; the
  rupee rate = round(foreign rate × exchange rate, 2), so the books stay in rupees and the foreign total = grand total /
  exchange rate. Screens: Sales Invoices › **New export invoice** (`?type=Export`), Type filter and Export tag in the
  list; the built-in print is titled Export Invoice with the currency, a foreign-rate column, Total in USD and the
  LUT/IGST declaration. A currency used on an invoice can't be deleted or have its code changed. Rights: Admin VRWUD,
  Manager VRWU, User VR. Not done: export fields in Print templates' `InvoiceModel`, realised forex gain/loss (Accounts).
- **Credit Note** done and tested (migration `AddCreditNotes`, page 63, Sales › Invoices › Credit Notes; `CreditNoteTests`,
  `CreditNotePages.test.tsx`, e2e, manual check). The sales mirror of the Debit Note, `CN/001/2026-27`, on **issued** invoice
  lines of one customer (Sales Invoice › **Credit note**, or pick lines). *Sales Return*: quantity ≤ invoiced − returned, rate
  ≤ the invoice's (starts there), the line's discount and GST; submit posts the goods into the chosen store
  (`VoucherType.CreditNote`) at the invoice line's cost rate, so the stock value round-trips; cancel takes them out again
  (refused if they were used since). *Rate Difference*: difference per unit, the line's GST, no stock. Both raise
  `sales_invoice_lines.credited_amount` (≤ the line's taxable amount); returns also `returned_qty`. Lock order note, then the
  invoices in id order; a draft or submitted note blocks the invoice's cancel. **Decision:** a return doesn't change the
  Customer P.O.'s invoiced / dispatched quantities (the order was delivered and billed; send replacements on a new invoice);
  say if returns should re-open the P.O. Built-in A4 print at `/sales/credit-notes/:id/print` (not in Print templates).
  Rights: Admin VRWUD, Manager VRWU, User VR. The invoice now lists its credit notes; invoice line DTOs carry `id`,
  `returnedQty`, `creditedAmount`. Not done: AI access to `credit_notes`, the customer ledger (Accounts, Phase 6).
- **Next:** Labour work (GRN cum DC → Store Credit Note → DC → Labour Invoice). Done in session 9.

**2026-12-09 (session 7)**: Phase 2 started (user's order: Customer P.O. approval → quotation → delivery challan → invoice).
- **Customer P.O. approval** done and tested (migration `AddCustomerPoApproval`: existing non-draft P.O.s set Authorized).
  Saving a draft makes it Pending; Planning › Authorisation (or Authorize / Reject on the P.O. for whoever has Update on
  `authorisation`) decides. Authorizing sets `status` Confirmed + `confirmed_at`; rejecting keeps it a draft with the
  reason, and saving it again sends it back. `POST /api/customer-pos/{id}/confirm` is gone. Customer P.O. list has an
  Approval column + filter; the AI schema text knows `approval_status`. Managers (Authorisation VR) can no longer
  confirm customer P.O.s; Admins can.
- **Sales Quotation** done and tested (migration `AddSalesQuotations`, page 57, Sales › Orders › Quotations):
  `QT/001/2026-27`, customer, valid until (open + past = "Expired", computed), enquiry ref., payment / delivery terms,
  lines with GST (no discount, like Customer P.O.). Approval type `quotation`; editable / deletable until authorized.
  Status Open → **Won** (a Customer P.O. made from it with `?quotationId=`: `UpsertCustomerPoRequest.QuotationId`, checked
  and marked Won under the quotation lock; deleting that draft P.O. re-opens it) or **Lost** (reason). Lock order
  quotation, then P.O. Users have VRWU (like Customer P.O.). Not done: print layout, revisions (edit while not
  authorized instead), cancelling a won P.O. leaves the quotation Won.
- **Delivery Challan → Tax Invoice** done and tested (migration `AddDeliveryChallans`, page 30, Sales › Dispatch ›
  Delivery Challans; API integration `DeliveryChallanTests`, web + desktop screen tests, Playwright e2e, manual checks).
  **The user's Phase 2 order is complete.**
  - `DC/001/2026-27` against a confirmed Customer P.O. (P.O. › **Dispatch**, or pick an open P.O.): one row per P.O. line,
    vehicle no., transporter, ship-to. Submit takes the goods out of the chosen store at the valuation rate
    (`VoucherType.DeliveryChallan`, line `cost_rate`) and raises the new `customer_po_lines.dispatched_qty`; cancel
    reverses both. Lock order challan, then P.O.
  - **Invoice from a challan** (DC › **Create invoice** = `/sales/invoices/new?dcId=`, or "From delivery challan" on a new
    invoice): `UpsertSalesInvoiceRequest.DeliveryChallanId` + line `DeliveryChallanLineId`; the challan's P.O., customer and
    store are used, lines ≤ challan qty − `delivery_challan_lines.invoiced_qty`, **no stock moves**, cost = the challan's
    cost rate. Its quantities change under the P.O. lock only (the challan row is never locked from an invoice, so the
    only lock order stays challan → P.O.); submit re-reads the challan's status under that lock.
  - A **direct P.O. invoice** still moves stock, but now dispatches as it invoices: it can bill only quantity − dispatched,
    and raises `dispatched_qty` with `invoiced_qty` (check `dispatched_qty >= invoiced_qty`; the migration copies
    invoiced into dispatched for existing rows). Stock Details' **Committed** = quantity − dispatched.
  - Challan cancel is refused once invoiced (cancel the invoices) or while a draft invoice is made from it; P.O. cancel is
    refused while a live challan exists. User role: VRWU (raise and submit, no cancel).
  - Not done: challan print layout (add `delivery-challans` to `PrintablePages` when asked), returnable / non-returnable
    challans without a P.O., e-way bill, AI access to the two new tables (no RLS / grant yet).
  - The App "Coming soon" test now uses `/sales/labour-work-orders`.

**2026-12-09 (session 6)**: Subcontract Orders and Subcontract Challans done and tested (migration
`AddSubcontractChallans`; API integration `SubcontractTests`, web + desktop screen tests, Playwright e2e, manual checks).
**Phase 1 (procure-to-pay) is complete.**
- Flow as in the description §7.3: Subcontract P.O. → **Subcontract Challan** (material out) → GRN (processed goods back)
  → inspection → Store Credit Note → Purchase Bill.
- `SC/001/2026-27`, Purchase › Subcontract › Subcontract Challans (`/purchase/subcontract-challans`): against an authorized,
  still pending P.O. of type Subcontract; each line = a material, a quantity and the P.O. line (processed item) it is for.
  Submit takes the material out of the chosen store at its valuation rate (`VoucherType.SubcontractChallan`); cancel
  reverses the ledger rows. Lock order challan, then P.O.
- **Valuation:** the Store Credit Note rate of a subcontract P.O. line = P.O. rate after discount + material sent for that
  line (submitted challans) / ordered quantity (`SubcontractMaterial.RatesAsync`; SCN rates are now recomputed on submit).
  So a challan can't be cancelled once goods were received back against its P.O. line (cancel the GRN first).
- Subcontract Orders (`/purchase/subcontract-orders`) is a read-only view of Subcontract P.O.s: material sent per
  processed item, material / unit, challans and GRNs; "New subcontract order" opens the P.O. form with `?type=Subcontract`.
  The P.O. screen gets "Send material" and "Material at vendor" on subcontract orders.
- P.O. cancel is refused while a draft or submitted challan exists; short close (and cancel) while a draft one exists.
- Not done (on purpose, ask if wanted): material returned unprocessed by the vendor (use a stock entry receipt for now),
  vendor-held stock as its own store / ITC-04 report (Phase 5 reports), challan print layout.
- The App "Coming soon" test now uses `/sales/delivery-challans`.
- E2E runs against Vite with `E2E_BASE_URL=http://localhost:5173` when only `dev.sh` is up (default base URL is nginx on :80).

**2026-12-09 (session 5)**: Debit Note done and tested (migration `AddDebitNotes`; API integration `DebitNoteTests`,
web + desktop screen tests, Playwright e2e, manual checks). Phase 1 (procure-to-pay) is complete apart from subcontract.
- `DN/001/2026-27`, Purchase › Bills › Debit Notes (`/purchase/debit-notes`), two kinds on one page:
  **Rejection** (lines = GRN lines, quantity ≤ `rejected_qty` − `returned_qty`, PO rate / discount / GST, no stock moves)
  and **Rate Difference** (lines = submitted bill lines, rate = difference per unit ≤ billed rate, no discount, the bill
  line's GST; taxable amount ≤ `purchase_bill_lines.amount` − `debited_amount`). One note can span several GRNs / bills
  of one vendor; the kind can't change on edit. Totals via `PurchaseOrderService.Totals` (no charges).
- Draft → Submitted (`returned_qty` / `debited_amount` up, under the note lock then each GRN / bill lock in id order)
  → Cancelled. A live Rejection note blocks GRN cancel and re-inspection; a live Rate Difference note blocks bill cancel.
- Entry points: GRN › **Return rejected**, bill › **Debit note**; both list their notes.
- Not done: a quantity-shortage kind (vendor billed more than accepted is already impossible), debit note print layout,
  and settling notes against vendor payments (Accounts).

**2026-12-09 (session 4)**: Purchase Bill done and tested (migration `AddPurchaseBills`; API integration
`PurchaseBillTests`, web + desktop screen tests, Playwright e2e, manual checks).
- `PB/001/2026-27`, Purchase › Bills › Purchase Bills (`/purchase/bills`). One bill = one vendor invoice; it can cover
  several GRNs and POs of that vendor. Lines are **accepted** quantities of inspected, submitted GRNs
  (`goods_receipt_lines.billed_qty` ≤ `accepted_qty`), independent of Store Credit Notes. Rate / discount / GST start
  from the PO line and follow the vendor's invoice (the PO rate is shown when it differs).
- Draft → Submitted (billed_qty up, under the bill lock then each GRN's lock in id order) → Cancelled (back down).
- Totals: `PurchaseOrderService.Totals` now takes plain (amount, tax, rate) lines and is shared by POs and bills; the web
  bill form reuses `poTotals`.
- A vendor invoice number is booked once per vendor (case-insensitive, cancelled bills don't count): 409 otherwise.
- Due date = vendor invoice date + the vendor's payment terms when left blank.
- A live (draft or submitted) bill blocks GRN cancel and re-inspection, like an SCN.
- The App "Coming soon" test now uses `/purchase/subcontract-orders`.

**2026-12-09 (session 3)**: **2026-12-09 (session 3)**: GRN Inspection and Store Credit Note done and tested (migration
`AddInspectionAndStoreCreditNotes`; API integration `StoreCreditNoteTests`, web + desktop screen tests, Playwright e2e,
manual checks).
- **Inspection** is not a separate document: it is recorded on a *submitted* GRN (`goods_receipts.inspection_status`
  Pending → Inspected, `goods_receipt_lines.accepted_qty / rejected_qty / rejection_reason`), under the GRN row lock.
  Accepted + rejected must equal the received quantity; a rejection needs a reason. It can be redone until a Store
  Credit Note is raised. Screens: Inspection › Incoming Inspection (`/inspection/incoming`, list + `/:id`).
- **Store Credit Note** (`SCN/001/2026-27`, Purchase › Goods Receipt › Store Credit Notes): against an inspected GRN,
  quantities ≤ accepted − `credited_qty`, into a chosen active store, rate = PO line amount / quantity (after discount,
  before tax). Draft → Submitted (stock in via `IStockPosting.PostAsync`, `credited_qty` up) → Cancelled (ledger rows
  reversed, `credited_qty` down; fails if the stock was already used). Several SCNs per GRN are allowed (e.g. different
  stores). Lock order: SCN, then GRN.
- A GRN with a draft or submitted SCN can't be cancelled or re-inspected (`EnsureNoCreditNotesAsync`).
- **Rejected quantity** stays counted as received on the PO (no reorder, no return yet): handle it with the Debit Note
  / return to vendor.
- The product list (`/api/products`) is cached in Redis for up to 5 minutes and stock postings don't invalidate it
  (already true for work orders and invoices): stock on hand there can lag; Stock Position / ledger are live.
- Product delete now also refuses items used on purchase orders (was an FK error).

Earlier the same day: Vendors, FY numbering, approvals, Purchase Order, Goods Received Note + PO short close.
Nothing committed yet.

Known flaky e2e (not from this work): `print-templates.spec.ts` "own invoice layout" sometimes reads the editor before the
starter loads (value `<style>`); passes on rerun.

**Next:** Phase 2 (order-to-cash depth): approval on Customer P.O. (plug into `ApprovalService`), then quotation, delivery
challan → invoice. Confirm the order with the user first.
