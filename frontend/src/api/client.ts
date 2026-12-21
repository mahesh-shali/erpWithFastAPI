/**
 * Who is signed in, for drawing the screen only. The session itself is HttpOnly cookies (erp_session and friends) that
 * this code can't read: there is no token here to copy, and editing this entry gives no access.
 */
export const USER_KEY = 'erp.user';
/** Changes whenever any tab signs in or renews the session, so tabs don't renew it twice. */
const RENEWED_KEY = 'erp.renewed';
globalThis.localStorage?.removeItem('erp.token'); // left behind by versions that kept the token here

/** Required by the API on cookie-authenticated requests; other sites can't send it (CSRF). */
export const CLIENT_HEADERS = { 'X-ERP-Client': 'web' } as const;

export class ApiError extends Error {
  constructor(public status: number, message: string) {
    super(message);
  }
}

export interface UserDto {
  id: string;
  email: string;
  fullName: string;
  role: 'SuperAdmin' | 'Admin' | 'Manager' | 'User';
  organizationId: string;
}
/** No tokens here: the server sets them as HttpOnly cookies. */
export interface AuthResponse {
  expiresAt: string; user: UserDto; sessionId?: string; sessionExpiresAt?: string;
}
/** Login answer when the password was right but the account has two-factor sign-in: send the login again with a code. */
export interface TwoFactorChallenge { twoFactorRequired: true }
export const isTwoFactorChallenge = (r: unknown): r is TwoFactorChallenge =>
  typeof r === 'object' && r !== null && (r as TwoFactorChallenge).twoFactorRequired === true;
export interface DashboardStats {
  customers: number; products: number; orders: number; revenue: number; lowStockProducts: number;
}
/** Analytics ranges: 30/90 days (daily points) or 365 = last 12 calendar months (monthly points). */
export type AnalyticsRange = 30 | 90 | 365;
export interface AnalyticsTotals { revenue: number; orders: number; averageOrderValue: number; newCustomers: number }
export interface AnalyticsPoint { date: string; revenue: number; orders: number }
export interface AnalyticsStatus { status: string; orders: number; amount: number }
/** count = units sold (products, categories) or orders (customers, cities). */
export interface AnalyticsRanked { name: string; revenue: number; count: number }
export interface AnalyticsReport {
  days: AnalyticsRange; bucket: 'day' | 'month'; from: string; to: string;
  current: AnalyticsTotals; previous: AnalyticsTotals;
  trend: AnalyticsPoint[]; statuses: AnalyticsStatus[];
  topProducts: AnalyticsRanked[]; topCustomers: AnalyticsRanked[]; cities: AnalyticsRanked[]; categories: AnalyticsRanked[];
}
export interface ChatTurn { role: 'user' | 'assistant'; content: string }
export interface ChatResponse {
  answer: string; sql: string[]; columns: string[]; rows: unknown[][]; cached: boolean; latency_ms: number;
  /** Which LLM answered: "groq" (cloud) or "local" (a model on your own machine), and its model name. */
  provider?: string; model?: string;
}
export interface AiProvider { name: string; label: string; model: string }
export interface AiProviders { default: string | null; providers: AiProvider[] }

let onUnauthorized: (() => void) | null = null;
export const setUnauthorizedHandler = (fn: (() => void) | null) => { onUnauthorized = fn; };

export function storeSession(res: AuthResponse) {
  localStorage.setItem(USER_KEY, JSON.stringify(res.user));
  localStorage.setItem(RENEWED_KEY, `${Date.now()}-${Math.random()}`);
}

// ---------- Silent session refresh ----------
// The session cookie is short-lived. On a 401 we ask /api/auth/refresh for a new one (the HttpOnly refresh
// cookie is sent automatically) and retry the request once. Concurrent 401s share one refresh, also across
// tabs: the refresh cookie works once, so a second tab's refresh would be refused and sign both tabs out.
let refreshing: Promise<boolean> | null = null;

/** Take this before a request and pass it to refreshSession() if the answer is 401. */
export const sessionMark = () => localStorage.getItem(RENEWED_KEY);

const oneTabAtATime = <T,>(fn: () => Promise<T>): Promise<T> =>
  navigator.locks ? navigator.locks.request('erp-session-refresh', fn) as Promise<T> : fn(); // plain-http sites have no locks

export function refreshSession(mark: string | null): Promise<boolean> {
  refreshing ??= (async () => {
    try {
      return await oneTabAtATime(async () => {
        if (sessionMark() !== mark) return true; // renewed meanwhile, here or in another tab
        const res = await fetch('/api/auth/refresh', { method: 'POST', credentials: 'same-origin', headers: CLIENT_HEADERS });
        if (!res.ok) return false;
        storeSession(await res.json());
        return true;
      });
    } catch {
      return false;
    } finally {
      refreshing = null;
    }
  })();
  return refreshing;
}

const isAuthEndpoint = (path: string) => path.startsWith('/api/auth/');

export async function request<T>(path: string, init: RequestInit = {}, retried = false): Promise<T> {
  const mark = sessionMark();
  const signedIn = localStorage.getItem(USER_KEY) !== null;
  const headers = new Headers({ ...CLIENT_HEADERS, 'Content-Type': 'application/json' });
  new Headers(init.headers).forEach((v, k) => headers.set(k, v));

  const res = await fetch(path, { ...init, headers, credentials: 'same-origin' });
  if (res.status === 401 && !isAuthEndpoint(path)) {
    if (!retried && signedIn && await refreshSession(mark)) return request<T>(path, init, true);
    onUnauthorized?.();
  }
  if (!res.ok) {
    let msg = res.statusText || 'Request failed';
    try {
      const body = await res.json();
      msg = body.title ?? body.detail ?? msg;
    } catch { /* non-JSON error body */ }
    throw new ApiError(res.status, msg);
  }
  return res.status === 204 ? (undefined as T) : res.json();
}

// ---------- Master: pages & rights ----------
export type PageAction = 'read' | 'write' | 'update' | 'delete';

export interface PageRights {
  isVisible: boolean; isRestricted: boolean;
  canRead: boolean; canWrite: boolean; canUpdate: boolean; canDelete: boolean;
}
export const RIGHT_KEYS: { key: keyof PageRights; label: string }[] = [
  { key: 'isVisible', label: 'Visible' },
  { key: 'isRestricted', label: 'Restricted' },
  { key: 'canRead', label: 'Read' },
  { key: 'canWrite', label: 'Write' },
  { key: 'canUpdate', label: 'Update' },
  { key: 'canDelete', label: 'Delete' },
];

/** Position in the 3-level side menu (Module > Group > Page). module/group are null for top-level pages. */
export interface MenuPosition {
  moduleKey: string | null; module: string | null; moduleIcon: string | null; moduleSort: number;
  groupKey: string | null; group: string | null; groupSort: number; sortOrder: number;
}

export interface MyPagePermission extends PageRights {
  pageKey: string; name: string; route: string; menu: MenuPosition; isImplemented: boolean;
}
export interface MyPermissions { role: string; pages: MyPagePermission[] }

export interface PageDto {
  id: number; key: string; name: string; route: string; menu: MenuPosition; isActive: boolean; isImplemented: boolean;
}
export interface RoleDto { id: number; name: string; description: string | null; level: number }
export interface OrgUser {
  id: string; email: string; fullName: string; role: string; createdAt: string; lastLoginAt: string | null; canManage: boolean;
  twoFactorEnabled?: boolean;
}
export interface OrgSession {
  id: string; userId: string; fullName: string; email: string; role: string; createdAt: string; lastSeenAt: string; expiresAt: string;
  ipAddress: string | null; userAgent: string | null; current: boolean; canRevoke: boolean;
}
export interface UserRightsRow {
  pageId: number; pageKey: string; pageName: string; menu: MenuPosition;
  effective: PageRights; source: string; roleDefault: PageRights; isOverridden: boolean;
}
export interface UserRights { userId: string; fullName: string; email: string; role: string; canEdit: boolean; pages: UserRightsRow[] }
export interface RoleRightsRow {
  pageId: number; pageKey: string; pageName: string; menu: MenuPosition; rights: PageRights; isCustomized: boolean; systemDefault: PageRights;
}
export interface RoleRights { roleId: number; role: string; canEdit: boolean; pages: RoleRightsRow[] }
/** useDefault = drop the override and fall back to the role (or system) default. */
export interface SetRightsItem { pageId: number; useDefault: boolean; rights: PageRights | null }

// ---------- Business data ----------
export interface PagedResult<T> { items: T[]; page: number; pageSize: number; total: number }
export interface Customer {
  id: string; name: string; email: string | null; city: string | null; country: string | null;
  phone?: string | null; contactPerson?: string | null; taxId?: string | null; address?: string | null; state?: string | null;
  postalCode?: string | null; paymentTermsDays?: number;
}
export type UpsertCustomer = Omit<Customer, 'id'>;
/** Master › Vendors: a supplier, with the tax and bank details needed to pay it. */
export interface Vendor {
  id: string; name: string; contactPerson: string | null; email: string | null; phone: string | null;
  taxId: string | null; pan: string | null; address: string | null; city: string | null; state: string | null;
  postalCode: string | null; country: string | null; paymentTermsDays: number;
  bankName: string | null; bankAccountNo: string | null; bankIfsc: string | null; notes: string | null;
}
export type UpsertVendor = Omit<Vendor, 'id'>;
export const ITEM_TYPES = ['Finished Good', 'Semi-Finished', 'Raw Material', 'Consumable'] as const;
export type ItemType = typeof ITEM_TYPES[number];
/** An item (page key "products"). unitPrice is the sales price. */
export interface Product {
  id: string; sku: string; name: string; category: string | null; unitPrice: number; stockQuantity: number;
  uomId?: string | null; uom?: string | null;
  itemType?: ItemType; description?: string | null; hsnCode?: string | null; taxRate?: number; standardCost?: number;
  reorderLevel?: number; leadTimeDays?: number; drawingNo?: string | null; isActive?: boolean;
  /** Material grade (Master › Engineering › Materials): id and code. */
  materialId?: string | null; material?: string | null;
}
export interface UpsertProduct {
  sku: string; name: string; category: string | null; unitPrice: number; stockQuantity: number; uomId: string | null;
  itemType?: ItemType; description?: string | null; hsnCode?: string | null; taxRate?: number; standardCost?: number;
  reorderLevel?: number; leadTimeDays?: number; drawingNo?: string | null; isActive?: boolean; materialId?: string | null;
  /** Update only: the stock figure the form was opened with, so stock that moved since isn't overwritten. */
  loadedStockQuantity?: number;
}

// ---------- Procure-to-pay: Purchase Order (approval) -> GRN -> Store Credit Note -> Purchase Bill ----------
export type ApprovalState = 'Pending' | 'Authorized' | 'Rejected';
export type PurchaseOrderStatus = 'Pending' | 'Completed' | 'Short Closed' | 'Cancelled';
export const PO_TYPES = ['Purchase', 'Subcontract'] as const;
export type PurchaseOrderType = typeof PO_TYPES[number];
export interface PurchaseOrderLine {
  id: string; lineNo: number; productId: string; sku: string; productName: string; uom: string | null; hsnCode: string | null;
  quantity: number; rate: number; discountPercent: number; taxRate: number; amount: number; taxAmount: number; dueDate: string | null;
  receivedQty: number; pending: number;
}
export interface PurchaseOrder {
  id: string; number: string; poType: PurchaseOrderType; vendorId: string; vendorName: string; vendorState: string | null;
  vendorTaxId: string | null; poDate: string; deliveryDate: string | null; vendorQuoteRef: string | null; paymentTerms: string | null;
  deliveryTerms: string | null; remarks: string | null; status: PurchaseOrderStatus; approvalStatus: ApprovalState;
  approvedBy: string | null; approvedAt: string | null; approvalRemarks: string | null;
  grossTotal: number; discountTotal: number; subTotal: number; freight: number; packingForwarding: number; insurance: number;
  taxableTotal: number; chargesTax: number; taxTotal: number; otherCharges: number; roundOff: number; grandTotal: number;
  isInterState: boolean; amountInWords: string; createdBy: string | null; createdAt: string; closedAt: string | null;
  lines: PurchaseOrderLine[];
  /** GRNs against the order; amount = quantity received, detail = vendor's DC / invoice no. */
  receipts: DocumentLink[];
}
export interface PurchaseOrderSummary {
  id: string; number: string; poType: PurchaseOrderType; vendorName: string; poDate: string; deliveryDate: string | null;
  status: PurchaseOrderStatus; approvalStatus: ApprovalState; lineCount: number; grandTotal: number; orderedQty: number;
  receivedQty: number; createdAt: string;
}
export interface UpsertPurchaseOrder {
  vendorId: string; poType: PurchaseOrderType; poDate: string | null; deliveryDate: string | null; vendorQuoteRef: string | null;
  paymentTerms: string | null; deliveryTerms: string | null; remarks: string | null;
  freight: number; packingForwarding: number; insurance: number; otherCharges: number;
  lines: { productId: string; quantity: number; rate: number; discountPercent: number; taxRate: number | null; dueDate: string | null }[];
}
/** A document waiting in Planning › Authorisation. route = where to open it. */
export interface PendingApproval {
  type: string; typeName: string; id: string; number: string; date: string; party: string; amount: number;
  createdBy: string | null; createdAt: string; route: string;
}
export interface ApprovalType { type: string; name: string; pending: number }
export interface ApprovalResult { type: string; id: string; number: string; approvalStatus: ApprovalState }
/** Goods Received Note: material in against an authorized PO (no stock until the Store Credit Note). */
export interface GoodsReceiptLine {
  id: string; lineNo: number; purchaseOrderLineId: string; productId: string; sku: string; productName: string; uom: string | null;
  orderedQty: number; receivedOnPo: number; pendingOnPo: number; quantity: number; remarks: string | null;
  /** Incoming inspection's result; creditedQty = accepted quantity already taken into stores. */
  acceptedQty: number; rejectedQty: number; rejectionReason: string | null; creditedQty: number;
  /** Accepted quantity already on submitted purchase bills. */
  billedQty: number;
  /** Rejected quantity already returned on submitted Rejection debit notes. */
  returnedQty: number;
}
export type InspectionState = 'Pending' | 'Inspected';
export interface GoodsReceipt {
  id: string; number: string; status: DocStatus; purchaseOrderId: string; poNumber: string; poType: PurchaseOrderType; vendorId: string;
  vendorName: string; grnDate: string; vendorDocNo: string | null; vendorDocDate: string | null; vehicleNo: string | null;
  remarks: string | null; totalQty: number; createdBy: string | null; createdAt: string; submittedAt: string | null;
  cancelledAt: string | null; inspectionStatus: InspectionState; inspectedBy: string | null; inspectedAt: string | null;
  inspectionRemarks: string | null; lines: GoodsReceiptLine[];
  /** Store Credit Notes raised against it (detail = store). */
  creditNotes: DocumentLink[];
  /** Purchase bills that include it (detail = vendor invoice no.). */
  bills: DocumentLink[];
  /** Rejection debit notes returning its rejected material (detail = reason). */
  debitNotes: DocumentLink[];
}
export interface GoodsReceiptSummary {
  id: string; number: string; status: DocStatus; grnDate: string; poNumber: string; vendorName: string; vendorDocNo: string | null;
  lineCount: number; totalQty: number; createdAt: string; inspectionStatus: InspectionState; acceptedQty: number; rejectedQty: number;
}
export interface RecordInspection {
  remarks: string | null;
  lines: { goodsReceiptLineId: string; acceptedQty: number; rejectedQty: number; rejectionReason: string | null }[];
}
/** Store Credit Note: accepted material of an inspected GRN into a store, at the PO rate after discount. */
export interface StoreCreditNoteLine {
  id: string; lineNo: number; goodsReceiptLineId: string; productId: string; sku: string; productName: string; uom: string | null;
  acceptedQty: number; creditedQty: number; pendingQty: number; quantity: number; rate: number; amount: number;
}
export interface StoreCreditNote {
  id: string; number: string; status: DocStatus; goodsReceiptId: string; grnNumber: string; poNumber: string; vendorId: string;
  vendorName: string; storeId: string; storeName: string; scnDate: string; remarks: string | null; totalQty: number; totalValue: number;
  createdBy: string | null; createdAt: string; submittedAt: string | null; cancelledAt: string | null; lines: StoreCreditNoteLine[];
}
export interface StoreCreditNoteSummary {
  id: string; number: string; status: DocStatus; scnDate: string; grnNumber: string; vendorName: string; storeName: string;
  totalQty: number; totalValue: number; createdAt: string;
}
export interface UpsertStoreCreditNote {
  goodsReceiptId: string; storeId: string; scnDate: string | null; remarks: string | null;
  lines: { goodsReceiptLineId: string; quantity: number }[];
}
/** Purchase Bill: the vendor's tax invoice against accepted GRN quantities; totals as on the PO (`poTotals`). */
export interface PurchaseBillLine {
  id: string; lineNo: number; goodsReceiptLineId: string; goodsReceiptId: string; grnNumber: string; poNumber: string; productId: string;
  sku: string; productName: string; uom: string | null; hsnCode: string | null; acceptedQty: number; billedQty: number; pendingQty: number;
  quantity: number; poRate: number; rate: number; discountPercent: number; taxRate: number; amount: number; taxAmount: number;
  /** Taxable amount already debited back on Rate Difference debit notes. */
  debitedAmount: number;
}
export interface PurchaseBill {
  id: string; number: string; status: DocStatus; vendorId: string; vendorName: string; vendorState: string | null; vendorTaxId: string | null;
  billDate: string; vendorInvoiceNo: string; vendorInvoiceDate: string; dueDate: string | null; remarks: string | null;
  grossTotal: number; discountTotal: number; subTotal: number; freight: number; packingForwarding: number; insurance: number;
  taxableTotal: number; chargesTax: number; taxTotal: number; otherCharges: number; roundOff: number; grandTotal: number;
  isInterState: boolean; amountInWords: string; createdBy: string | null; createdAt: string; submittedAt: string | null;
  cancelledAt: string | null; lines: PurchaseBillLine[];
  /** Rate Difference debit notes on this bill (detail = reason). */
  debitNotes: DocumentLink[];
}
export interface PurchaseBillSummary {
  id: string; number: string; status: DocStatus; billDate: string; vendorName: string; vendorInvoiceNo: string; vendorInvoiceDate: string;
  dueDate: string | null; lineCount: number; grandTotal: number; createdAt: string;
}
export interface UpsertPurchaseBill {
  vendorId: string; billDate: string | null; vendorInvoiceNo: string; vendorInvoiceDate: string; dueDate: string | null; remarks: string | null;
  freight: number; packingForwarding: number; insurance: number; otherCharges: number;
  lines: { goodsReceiptLineId: string; quantity: number; rate: number; discountPercent: number; taxRate: number }[];
}
export interface BillableLine {
  goodsReceiptLineId: string; goodsReceiptId: string; grnNumber: string; grnDate: string; poNumber: string; productId: string; sku: string;
  productName: string; uom: string | null; hsnCode: string | null; acceptedQty: number; billedQty: number; pendingQty: number;
  rate: number; discountPercent: number; taxRate: number;
}
/** Debit Note: rejected material returned (lines = GRN lines) or a rate difference on a bill (lines = bill lines). */
export type DebitNoteKind = 'Rejection' | 'Rate Difference';
export interface DebitNoteLine {
  id: string; lineNo: number; sourceLineId: string; sourceDocumentId: string; sourceNumber: string; productId: string; sku: string;
  productName: string; uom: string | null; quantity: number; rate: number; discountPercent: number; taxRate: number; amount: number;
  taxAmount: number;
}
export interface DebitNote {
  id: string; number: string; kind: DebitNoteKind; status: DocStatus; vendorId: string; vendorName: string; vendorState: string | null;
  vendorTaxId: string | null; noteDate: string; reason: string; remarks: string | null; subTotal: number; taxTotal: number; roundOff: number;
  grandTotal: number; isInterState: boolean; amountInWords: string; createdBy: string | null; createdAt: string; submittedAt: string | null;
  cancelledAt: string | null; lines: DebitNoteLine[];
}
export interface DebitNoteSummary {
  id: string; number: string; kind: DebitNoteKind; status: DocStatus; noteDate: string; vendorName: string; reason: string;
  lineCount: number; grandTotal: number; createdAt: string;
}
export interface UpsertDebitNote {
  vendorId: string; kind: DebitNoteKind; noteDate: string | null; reason: string; remarks: string | null;
  lines: { sourceLineId: string; quantity: number; rate: number }[];
}
/** available = rejected − returned (Rejection) or the billed quantity (Rate Difference); amountLeft = bill amount not yet debited. */
export interface DebitableLine {
  sourceLineId: string; sourceDocumentId: string; sourceNumber: string; sourceDate: string; detail: string | null; productId: string;
  sku: string; productName: string; uom: string | null; available: number; rate: number; discountPercent: number; taxRate: number;
  amountLeft: number;
}
export interface CreditableReceipt { id: string; number: string; grnDate: string; poNumber: string; vendorName: string; pendingQty: number }
export interface CreditableLine {
  goodsReceiptLineId: string; lineNo: number; productId: string; sku: string; productName: string; uom: string | null;
  acceptedQty: number; creditedQty: number; pendingQty: number; rate: number;
}
export interface UpsertGoodsReceipt {
  purchaseOrderId: string; grnDate: string | null; vendorDocNo: string | null; vendorDocDate: string | null; vehicleNo: string | null;
  remarks: string | null; lines: { purchaseOrderLineId: string; quantity: number; remarks: string | null }[];
}

// ---------- Sales flow: Customer P.O. -> Work Order -> Sales Invoice ----------
export interface Company { name: string; address: string | null; state: string | null; phone: string | null; email: string | null; taxId: string | null;
  city?: string | null; postalCode?: string | null }

// ---------- Accounts: bank accounts, receipts, payments, expense bills ----------
/** Also the URL and the page key. */
export type MoneyKind = 'receipts' | 'payments';
export type SettlementKind = 'sales-invoice' | 'labour-invoice' | 'purchase-bill' | 'expense-bill';
export interface BankAccountLookup { id: string; name: string; accountType: 'Bank' | 'Cash'; openingDate: string; isActive: boolean }
export interface BankAccount extends BankAccountLookup {
  bankName: string | null; accountNo: string | null; ifsc: string | null; openingBalance: number; balance: number; clearedBalance: number;
}
export type UpsertBankAccount = Omit<BankAccount, 'id' | 'balance' | 'clearedBalance'>;
/** canRecord: the plan includes bank transactions. */
export interface BankAccounts { canRecord: boolean; accounts: BankAccount[] }
export interface Allocation { kind: SettlementKind; documentId: string; amount: number; deduction: number }
export interface RecordMoney {
  accountId: string; date: string | null; partyId: string | null; head: string | null; partyName: string | null; mode: string; reference: string | null;
  amount: number; remarks: string | null; allocations: Allocation[];
}
export interface MoneySummary {
  id: string; number: string; kind: 'Receipt' | 'Payment'; date: string; account: string; party: string | null; head: string | null; mode: string;
  reference: string | null; amount: number; unallocated: number; status: string;
}
export interface Money extends MoneySummary {
  accountId: string; partyId: string | null; remarks: string | null; clearedOn: string | null; amountInWords: string; createdBy: string | null;
  createdAt: string; cancelledAt: string | null; allocations: (Allocation & { number: string; date: string; total: number })[];
}
export interface OpenItem {
  kind: SettlementKind; documentId: string; number: string; reference: string | null; date: string; dueDate: string | null; partyId: string; party: string;
  total: number; noted: number; settled: number; outstanding: number;
}
export interface Settlement {
  total: number; noted: number; settled: number; outstanding: number; entries: { id: string; number: string; date: string; amount: number; deduction: number }[];
}
export interface StatementRow {
  id: string; number: string; kind: 'Receipt' | 'Payment' | 'Transfer'; date: string; details: string; mode: string; reference: string | null;
  moneyIn: number; moneyOut: number; balance: number; clearedOn: string | null;
}
export interface BankStatement {
  accountId: string; account: string; from: string; to: string; opening: number; moneyIn: number; moneyOut: number; closing: number;
  bookBalance: number; bankBalance: number; notCleared: number; rows: StatementRow[];
}
export interface Transfer {
  fromAccountId: string; toAccountId: string; date: string | null; mode: string; amount: number; reference: string | null; remarks: string | null;
}
export interface ExpenseBillLine { description: string; sacCode: string | null; amount: number; taxRate: number }
export interface CreateExpenseBill {
  vendorId: string; head: string; billDate: string | null; vendorBillNo: string; vendorBillDate: string; dueDate: string | null; remarks: string | null;
  lines: ExpenseBillLine[];
}
export interface ExpenseBillSummary {
  id: string; number: string; billDate: string; vendorName: string; head: string; vendorBillNo: string; dueDate: string; grandTotal: number;
  outstanding: number; status: string;
}
export interface ExpenseBill extends Omit<ExpenseBillSummary, 'outstanding'> {
  vendorId: string; vendorTaxId: string | null; vendorBillDate: string; remarks: string | null; subTotal: number; taxTotal: number; roundOff: number;
  isInterState: boolean; amountInWords: string; createdBy: string | null; createdAt: string; cancelledAt: string | null;
  lines: (ExpenseBillLine & { lineNo: number; taxAmount: number })[];
}

// ---------- General ledger: balances are debit positive ----------
export interface TrialBalanceRow { key: string; name: string; group: string; opening: number; debit: number; credit: number; closing: number }
export interface TrialBalance {
  from: string; to: string; rows: TrialBalanceRow[]; openingDebit: number; openingCredit: number; debit: number; credit: number; closingDebit: number; closingCredit: number;
}
export interface LedgerStatement extends TrialBalanceRow {
  from: string; to: string;
  rows: { id: string; date: string; type: string; number: string; route: string; against: string; reference: string | null; debit: number; credit: number; balance: number }[];
}

// ---------- Profit and loss, balance sheet ----------
/** key: the ledger behind the figure, 'profit-this-year', or null (e.g. stock). */
export interface StatementGroup { name: string; amount: number; lines: { key: string | null; name: string; amount: number }[] }
export interface ProfitAndLoss {
  from: string; to: string; income: StatementGroup[]; costs: StatementGroup[]; grossProfit: number; otherIncome: StatementGroup[]; expenses: StatementGroup[];
  netProfit: number; notes: string[];
}
export interface BalanceSheet { date: string; liabilities: StatementGroup[]; assets: StatementGroup[]; totalLiabilities: number; totalAssets: number; notes: string[] }

// ---------- Journal vouchers ----------
/** ownId: made by the organization itself, so it can be changed. */
export interface JournalLedger { key: string; name: string; group: string; ownId: string | null }
export interface JournalLedgers { ledgers: JournalLedger[]; groups: string[] }
export interface JournalVoucherSummary { id: string; number: string; date: string; narration: string; total: number; status: string }
export interface JournalVoucher extends JournalVoucherSummary {
  amountInWords: string; createdBy: string | null; createdAt: string; cancelledAt: string | null;
  lines: { lineNo: number; ledger: string; name: string; group: string; debit: number; credit: number }[];
}
export interface CreateJournalVoucher { date: string | null; narration: string; lines: { ledger: string; debit: number; credit: number }[] }

// ---------- Excel upload of masters ----------
export interface UploadColumn { header: string; required: boolean; note: string | null; options: string[] }
export interface UploadKind {
  key: string; name: string; route: string; match: string; canRead: boolean; canAdd: boolean; canUpdate: boolean; columns: UploadColumn[];
}
export interface UploadRequest { fileName: string; content: string; updateExisting: boolean; import: boolean }
export interface UploadProblem { severity: 'Error' | 'Warning'; row: number; column: string | null; message: string }
export interface UploadRow { row: number; action: 'Add' | 'Change'; key: string; name: string | null; changes: string[] }
export interface UploadResult {
  kind: string; sheet: string; imported: boolean; rows: number; added: number; changed: number; same: number; skipped: number;
  errors: number; warnings: number; problems: UploadProblem[]; preview: UploadRow[]; ignoredColumns: string[];
}

// ---------- GSTR-1 and Tally upload ----------
/** base64: the content is a binary file (Excel) as base64, otherwise text. */
export interface ExportFile { fileName: string; contentType: string; content: string; base64?: boolean }
export interface ExportProblem { severity: 'Error' | 'Warning'; message: string; document: string | null; route: string | null }
interface GstAmounts { taxable: number; igst: number; cgst: number; sgst: number }
export interface Gstr1Section extends GstAmounts { key: string; table: string; name: string; documents: number }
export interface Gstr1Document extends GstAmounts {
  section: string; kind: string; id: string; number: string; date: string; party: string; gstin: string | null; placeOfSupply: string; value: number; route: string;
}
export interface Gstr1 {
  month: string; gstin: string | null; company: string; sections: Gstr1Section[]; total: Gstr1Section; documents: Gstr1Document[];
  hsn: (GstAmounts & { registered: boolean; hsn: string; unit: string; quantity: number; taxRate: number })[];
  series: { kind: string; from: string; to: string; total: number; cancelled: number }[];
  problems: ExportProblem[]; canDownload: boolean;
}
export interface TallyPreview {
  from: string; to: string; types: { type: string; count: number; total: number }[]; ledgers: { name: string; group: string }[];
  vouchers: { type: string; id: string; number: string; date: string; party: string; total: number; route: string }[];
  problems: ExportProblem[]; canDownload: boolean;
}

// ---------- Plans & billing; e-invoice and e-way bill ----------
export type PlanCode = 'Free' | 'Pro' | 'ProMax';
export type PlanBundleKey = 'gst-documents' | 'gst-filing';
export interface PlanPayment {
  id: string; plan: PlanCode; bundle: PlanBundleKey | null; amount: number; taxAmount: number; total: number; status: 'Created' | 'Paid' | 'Expired';
  paymentUrl: string | null; providerPaymentId: string | null; createdAt: string; paidAt: string | null; periodStart: string | null; periodEnd: string | null;
}
export interface Billing {
  plan: PlanCode; validUntil: string | null; periodDays: number; gstPercent: number; paymentsReady: boolean; testMode: boolean; provider: string;
  features: { key: string; available: boolean; unlocked: boolean }[];
  bundles: { key: PlanBundleKey; features: string[]; available: boolean }[];
  offers: { plan: PlanCode; amount: number; taxAmount: number; total: number }[];
  active: { plan: PlanCode; bundle: PlanBundleKey | null; periodStart: string; periodEnd: string }[];
  payments: PlanPayment[];
  gsp: { configured: boolean; testMode: boolean; simulated: boolean; hasToken: boolean; updatedAt: string | null };
}
export interface GstDocument {
  id: string; kind: 'E-Invoice' | 'E-Way Bill'; status: 'Pending' | 'Generated' | 'Failed' | 'Cancelled'; number: string | null; ackNo: string | null;
  registeredAt: string | null; validUntil: string | null; signedQr: string | null; transport: string | null; error: string | null; isTest: boolean;
  cancelledAt: string | null; cancelReason: string | null;
}
export interface InvoiceGst {
  eInvoiceUnlocked: boolean; eWayBillUnlocked: boolean; ready: boolean; testMode: boolean; needsDeliveryPlace: boolean;
  eInvoice: GstDocument | null; eWayBill: GstDocument | null;
}
export interface EWayBillRequest {
  mode: 'Road' | 'Rail' | 'Air' | 'Ship'; distanceKm: number; vehicleNo: string | null; overDimensional: boolean; transporterId: string | null;
  transporterName: string | null; transportDocNo: string | null; transportDocDate: string | null;
  deliverTo: { address: string; city: string; postalCode: string; state: string } | null;
}
export type PoStatus = 'Draft' | 'Confirmed' | 'Completed' | 'Cancelled';
/** A related document (a P.O.'s work orders and invoices, open P.O.s in pickers). */
/** Subcontract: Subcontract P.O.s seen from the material side, and challans sending material out to the vendor. */
export interface SubcontractChallanLine {
  id: string; lineNo: number; purchaseOrderLineId: string; forSku: string; forName: string; productId: string; sku: string;
  productName: string; uom: string | null; quantity: number; inStore: number; rate: number; amount: number; remarks: string | null;
}
export interface SubcontractChallan {
  id: string; number: string; status: DocStatus; purchaseOrderId: string; poNumber: string; vendorId: string; vendorName: string;
  storeId: string; storeName: string; challanDate: string; vehicleNo: string | null; remarks: string | null; totalQty: number;
  totalValue: number; createdBy: string | null; createdAt: string; submittedAt: string | null; cancelledAt: string | null;
  lines: SubcontractChallanLine[];
}
export interface SubcontractChallanSummary {
  id: string; number: string; status: DocStatus; challanDate: string; poNumber: string; vendorName: string; storeName: string;
  totalQty: number; totalValue: number; createdAt: string;
}
export interface UpsertSubcontractChallan {
  purchaseOrderId: string; storeId: string; challanDate: string | null; vehicleNo: string | null; remarks: string | null;
  lines: { purchaseOrderLineId: string; productId: string; quantity: number; remarks: string | null }[];
}
export interface SubcontractOrderSummary {
  id: string; number: string; vendorName: string; poDate: string; deliveryDate: string | null; status: string; approvalStatus: string;
  orderedQty: number; receivedQty: number; materialValue: number; challanCount: number; canSendMaterial: boolean; createdAt: string;
}
export interface SubcontractMaterial { productId: string; sku: string; productName: string; uom: string | null; sentQty: number; value: number }
export interface SubcontractOrderLine {
  purchaseOrderLineId: string; lineNo: number; productId: string; sku: string; productName: string; uom: string | null; quantity: number;
  rate: number; receivedQty: number; pending: number; materialValue: number; materialRate: number; materials: SubcontractMaterial[];
}
export interface SubcontractOrder {
  id: string; number: string; vendorId: string; vendorName: string; poDate: string; deliveryDate: string | null; status: string;
  approvalStatus: string; grandTotal: number; materialValue: number; canSendMaterial: boolean; lines: SubcontractOrderLine[];
  challans: DocumentLink[]; receipts: DocumentLink[];
}
export interface DocumentLink { id: string; number: string; status: string; date: string; amount: number; detail: string | null }
export interface CustomerPoLine {
  id: string; lineNo: number; productId: string; sku: string; productName: string; uom: string | null; hsnCode: string | null;
  quantity: number; rate: number; taxRate: number; amount: number; taxAmount: number;
  producedQty: number; invoicedQty: number; toProduce: number; toInvoice: number; inStock: number;
  /** Left the store on delivery challans or direct invoices; toDispatch = quantity − dispatchedQty. */
  dispatchedQty: number; toDispatch: number;
  /** A work order, delivery challan, invoice or proforma points at it: on an amendment it keeps its item and can't be removed. */
  hasDocuments?: boolean;
}
/** A Customer P.O. as it stood: kept on each amendment for the version it replaced. */
export interface CustomerPoVersion {
  customerPoNo: string; poDate: string; deliveryDate: string | null; remarks: string | null;
  subTotal: number; taxTotal: number; grandTotal: number;
  lines: { lineNo: number; productId: string; sku: string; productName: string; quantity: number; rate: number; taxRate: number;
    amount: number; taxAmount: number }[];
}
/** An amendment of a confirmed P.O.: authorized again in Planning › Authorisation; before = the version it replaced. */
export interface CustomerPoAmendment {
  id: string; amendmentNo: number; reason: string; status: ApprovalState; createdBy: string | null; createdAt: string;
  decidedBy: string | null; decidedAt: string | null; decisionRemarks: string | null; before: CustomerPoVersion; after: CustomerPoVersion;
}
export interface CustomerPo {
  id: string; number: string; customerId: string; customerName: string; customerPoNo: string; poDate: string;
  deliveryDate: string | null; status: PoStatus; remarks: string | null; subTotal: number; taxTotal: number; grandTotal: number;
  /** Pending until authorized in Planning › Authorisation, which confirms the P.O.; Rejected stays a draft. */
  approvalStatus: ApprovalState; approvedBy: string | null; approvedAt: string | null; approvalRemarks: string | null;
  createdAt: string; confirmedAt: string | null; completedAt: string | null; cancelledAt: string | null;
  lines: CustomerPoLine[]; workOrders: DocumentLink[]; invoices: DocumentLink[];
  quotationId?: string | null; quotationNumber?: string | null; deliveryChallans?: DocumentLink[] | null;
  /** On a confirmed P.O.: contract review (Accepted / Accepted with Deviations / Not Accepted), then risk analysis (Low / Medium / High). */
  contractReview?: ChecklistResult | null; riskAnalysis?: ChecklistResult | null; proformaInvoices?: DocumentLink[] | null;
  /**
   * 0 = as first authorized. A confirmed P.O. with approvalStatus Pending (or Rejected) has amendment n waiting: nothing can be
   * raised or submitted from it until that is authorized.
   */
  amendmentNo?: number; amendments?: CustomerPoAmendment[] | null;
}
export interface CustomerPoSummary {
  id: string; number: string; customerName: string; customerPoNo: string; poDate: string; deliveryDate: string | null;
  status: PoStatus; approvalStatus: ApprovalState; lineCount: number; grandTotal: number; orderedQty: number; producedQty: number;
  invoicedQty: number; createdAt: string; contractReview?: ContractReviewResult | null; riskLevel?: RiskLevel | null;
  amendmentNo?: number;
}
export type ContractReviewResult = 'Accepted' | 'Accepted with Deviations' | 'Not Accepted';
export type RiskLevel = 'Low' | 'Medium' | 'High';
/** A checklist recorded on a document: its result, remarks, who and when, and the answers. */
export interface ChecklistResult { result: string; remarks: string | null; by: string | null; at: string | null; answers: ChecklistAnswer[] }
export interface UpsertCustomerPo {
  customerId: string; customerPoNo: string; poDate: string | null; deliveryDate: string | null; remarks: string | null;
  /** lineId: on an amendment, the existing line this is (omit for a new line). */
  lines: { productId: string; quantity: number; rate: number; taxRate: number | null; lineId?: string | null }[];
  /** Made from this authorized quotation (it becomes Won). */
  quotationId?: string | null;
  /** Required when changing a confirmed P.O. (an amendment). */
  amendmentReason?: string | null;
}
/** Sales quotation: approved in Planning › Authorisation; Open → Won (a Customer P.O. made from it) or Lost. */
export type QuotationStatus = 'Open' | 'Won' | 'Lost';
export interface QuotationLine {
  id: string; lineNo: number; productId: string; sku: string; productName: string; uom: string | null; hsnCode: string | null;
  quantity: number; rate: number; taxRate: number; amount: number; taxAmount: number;
}
export interface Quotation {
  id: string; number: string; customerId: string; customerName: string; quoteDate: string; validUntil: string | null;
  enquiryRef: string | null; paymentTerms: string | null; deliveryTerms: string | null; remarks: string | null; status: QuotationStatus;
  lostReason: string | null; approvalStatus: ApprovalState; approvedBy: string | null; approvedAt: string | null; approvalRemarks: string | null;
  subTotal: number; taxTotal: number; grandTotal: number; isExpired: boolean; createdBy: string | null; createdAt: string;
  closedAt: string | null; lines: QuotationLine[]; customerPos: DocumentLink[];
  /** The customer enquiry it answers (made from a feasible enquiry, which then shows Quoted). */
  enquiryId?: string | null; enquiryNumber?: string | null;
}
export interface QuotationSummary {
  id: string; number: string; customerName: string; quoteDate: string; validUntil: string | null; enquiryRef: string | null;
  status: QuotationStatus; approvalStatus: ApprovalState; isExpired: boolean; lineCount: number; grandTotal: number; createdAt: string;
}
export interface UpsertQuotation {
  customerId: string; quoteDate: string | null; validUntil: string | null; enquiryRef: string | null; paymentTerms: string | null;
  deliveryTerms: string | null; remarks: string | null; lines: { productId: string; quantity: number; rate: number; taxRate: number | null }[];
  enquiryId?: string | null;
}
/** Before the quotation: Lead → Customer Enquiry (+ feasibility study); checklists (Master › General). */
export type LeadStatus = 'New' | 'Contacted' | 'Qualified' | 'Converted' | 'Lost';
export interface Lead {
  id: string; number: string; companyName: string; contactName: string | null; phone: string | null; email: string | null;
  city: string | null; state: string | null; source: string | null; requirement: string | null; nextFollowUp: string | null;
  status: LeadStatus; lostReason: string | null; customerId: string | null; customerName: string | null; createdBy: string | null;
  createdAt: string; closedAt: string | null; enquiries: DocumentLink[];
}
export interface LeadSummary {
  id: string; number: string; companyName: string; contactName: string | null; phone: string | null; source: string | null;
  nextFollowUp: string | null; followUpDue: boolean; status: LeadStatus; createdAt: string;
}
export interface UpsertLead {
  companyName: string; contactName: string | null; phone: string | null; email: string | null; city: string | null; state: string | null;
  source: string | null; requirement: string | null; nextFollowUp: string | null; status: string | null;
}
export type EnquiryStatus = 'Open' | 'Quoted' | 'Regretted';
export type Feasibility = 'Pending' | 'Feasible' | 'Not Feasible';
export type ChecklistKind = 'Feasibility' | 'Contract Review' | 'Risk Analysis';
export type ChecklistAnswerValue = 'Yes' | 'No' | 'N/A';
export interface ChecklistAnswer { lineNo: number; questionId: string | null; question: string; answer: ChecklistAnswerValue; remarks: string | null }
export interface ChecklistQuestion { id: string; kind: ChecklistKind; question: string; sortOrder: number; isActive: boolean }
export interface EnquiryLine {
  id: string; lineNo: number; productId: string | null; sku: string | null; productName: string | null; uom: string | null;
  description: string | null; quantity: number; targetRate: number | null;
}
export interface Enquiry {
  id: string; number: string; customerId: string; customerName: string; leadId: string | null; leadNumber: string | null;
  enquiryDate: string; customerRef: string | null; requiredBy: string | null; remarks: string | null; status: EnquiryStatus;
  regretReason: string | null; feasibility: Feasibility; feasibilityRemarks: string | null; feasibilityBy: string | null;
  feasibilityAt: string | null; createdBy: string | null; createdAt: string; closedAt: string | null; lines: EnquiryLine[];
  feasibilityAnswers: ChecklistAnswer[]; quotations: DocumentLink[];
}
export interface EnquirySummary {
  id: string; number: string; customerName: string; enquiryDate: string; customerRef: string | null; requiredBy: string | null;
  status: EnquiryStatus; feasibility: Feasibility; lineCount: number; createdAt: string;
}
export interface UpsertEnquiry {
  customerId: string; leadId: string | null; enquiryDate: string | null; customerRef: string | null; requiredBy: string | null;
  remarks: string | null; lines: { productId: string | null; description: string | null; quantity: number; targetRate: number | null }[];
}
export interface ChecklistAnswerInput { questionId: string | null; question: string; answer: ChecklistAnswerValue; remarks: string | null }

export interface WorkOrderMaterial { productId: string; sku: string; productName: string; uom: string | null; quantity: number; rate: number; amount: number; inStock: number }
export interface WorkOrder {
  id: string; number: string; status: DocStatus; postingDate: string;
  customerPoId: string | null; customerPoNumber: string | null; customerName: string | null; customerPoLineId: string | null;
  productId: string; sku: string; productName: string; uom: string | null; quantity: number;
  storeId: string; store: string; materialStoreId: string; materialStore: string;
  otherCost: number; materialCost: number; unitCost: number; totalCost: number; remarks: string | null;
  createdAt: string; submittedAt: string | null; cancelledAt: string | null; materials: WorkOrderMaterial[];
}
export interface WorkOrderSummary {
  id: string; number: string; status: DocStatus; postingDate: string; customerPoNumber: string | null; customerName: string | null;
  sku: string; productName: string; quantity: number; store: string; totalCost: number; createdAt: string;
}
export interface UpsertWorkOrder {
  customerPoLineId: string | null; productId: string | null; quantity: number; storeId: string; materialStoreId: string | null;
  postingDate: string | null; otherCost: number; remarks: string | null; materials: { productId: string; quantity: number }[];
}
export interface SalesInvoiceLine {
  lineNo: number; productId: string; sku: string; productName: string; uom: string | null; hsnCode: string | null;
  customerPoLineId: string | null; quantity: number; rate: number; discountPercent: number; amount: number; taxRate: number;
  taxAmount: number; total: number; costRate: number; inStock: number; deliveryChallanLineId?: string | null;
  /** Export invoices: the rate in the invoice's currency (rate = this × the exchange rate). */
  foreignRate?: number | null;
  id?: string; returnedQty?: number; creditedAmount?: number;
}
export interface TaxSummaryRow { taxRate: number; taxable: number; tax: number }
export interface SalesInvoice {
  id: string; number: string; status: DocStatus; invoiceDate: string; dueDate: string;
  customerId: string; customerName: string; customerPoId: string | null; customerPoNumber: string | null; customerPoRef: string | null;
  storeId: string; store: string; billingName: string; billingAddress: string | null; billingTaxId: string | null; billingState: string | null;
  shippingAddress: string | null; remarks: string | null;
  subTotal: number; discountTotal: number; taxTotal: number; roundOff: number; grandTotal: number; costOfGoods: number;
  interState: boolean; amountInWords: string; taxSummary: TaxSummaryRow[];
  createdAt: string; submittedAt: string | null; cancelledAt: string | null; lines: SalesInvoiceLine[];
  /** Made from this delivery challan: no stock moves on issue (the challan moved it). */
  deliveryChallanId?: string | null; deliveryChallanNumber?: string | null;
  invoiceType?: InvoiceType; export?: ExportDetails | null;
  /** Credit notes raised on it (detail = kind · reason). */
  creditNotes?: DocumentLink[];
}
export type InvoiceType = 'Domestic' | 'Export';
export type ExportTaxMode = 'LUT' | 'IGST';
/** An export invoice's currency and shipping details; foreign* are in that currency, every other amount in rupees. */
export interface ExportDetails {
  currencyCode: string; exchangeRate: number; taxMode: ExportTaxMode; portOfLoading: string | null; portOfDischarge: string | null;
  destinationCountry: string | null; shippingBillNo: string | null; shippingBillDate: string | null; foreignTaxable: number; foreignTotal: number;
}
export interface SalesInvoiceSummary {
  id: string; number: string; status: DocStatus; invoiceDate: string; dueDate: string; customerName: string;
  customerPoNumber: string | null; lineCount: number; grandTotal: number; createdAt: string;
  invoiceType?: InvoiceType; currencyCode?: string | null;
}
/** Master › General › Currencies: rupees per unit by date. */
export interface Currency { id: string; code: string; name: string; symbol: string | null; isActive: boolean; latestRate: number | null; latestRateDate: string | null }
export interface CurrencyRate { id: string; rateDate: string; rate: number }
/** Credit Note: goods back from the customer (Sales Return, stock in) or a rate difference, on issued invoice lines. */
export type CreditNoteKind = 'Sales Return' | 'Rate Difference';
export interface CreditNoteLine {
  id: string; lineNo: number; salesInvoiceLineId: string; salesInvoiceId: string; invoiceNumber: string; productId: string; sku: string;
  productName: string; uom: string | null; hsnCode: string | null; quantity: number; rate: number; discountPercent: number; taxRate: number;
  amount: number; taxAmount: number;
}
export interface CreditNote {
  id: string; number: string; kind: CreditNoteKind; status: DocStatus; customerId: string; customerName: string; customerState: string | null;
  customerTaxId: string | null; noteDate: string; storeId: string | null; store: string | null; reason: string; remarks: string | null;
  subTotal: number; taxTotal: number; roundOff: number; grandTotal: number; isInterState: boolean; amountInWords: string;
  createdBy: string | null; createdAt: string; submittedAt: string | null; cancelledAt: string | null; lines: CreditNoteLine[];
}
export interface CreditNoteSummary {
  id: string; number: string; kind: CreditNoteKind; status: DocStatus; noteDate: string; customerName: string; reason: string;
  lineCount: number; grandTotal: number; createdAt: string;
}
export interface UpsertCreditNote {
  customerId: string; kind: CreditNoteKind; noteDate: string | null; storeId: string | null; reason: string; remarks: string | null;
  lines: { salesInvoiceLineId: string; quantity: number; rate: number }[];
}
/** returnable = invoiced − returned; creditable = taxable amount not yet credited. */
export interface CreditNoteSourceLine {
  salesInvoiceLineId: string; salesInvoiceId: string; invoiceNumber: string; invoiceDate: string; productId: string; sku: string;
  productName: string; uom: string | null; quantity: number; returnable: number; rate: number; discountPercent: number; taxRate: number;
  creditable: number;
}
/** Labour work (job work on customer material): order (GRN cum DC) → labour delivery challan → labour invoice. No stock moves. */
export type LabourStatus = 'Draft' | 'Submitted' | 'Completed' | 'Cancelled';
export interface LabourWorkOrderLine {
  id: string; lineNo: number; productId: string; sku: string; productName: string; uom: string | null; process: string; quantity: number;
  rate: number; taxRate: number; sacCode: string | null; returnedQty: number; pending: number;
}
export interface LabourWorkOrder {
  id: string; number: string; status: LabourStatus; customerId: string; customerName: string; receivedDate: string; customerDcNo: string;
  customerDcDate: string | null; customerPoRef: string | null; storeId: string; store: string; remarks: string | null; createdBy: string | null;
  createdAt: string; submittedAt: string | null; completedAt: string | null; cancelledAt: string | null; lines: LabourWorkOrderLine[];
  challans: DocumentLink[]; invoices: DocumentLink[];
}
export interface LabourWorkOrderSummary {
  id: string; number: string; status: LabourStatus; receivedDate: string; customerName: string; customerDcNo: string; received: number;
  returned: number; createdAt: string;
}
export interface UpsertLabourWorkOrder {
  customerId: string; receivedDate: string | null; customerDcNo: string; customerDcDate: string | null; customerPoRef: string | null;
  storeId: string | null; remarks: string | null;
  lines: { productId: string; process: string; quantity: number; rate: number; taxRate: number; sacCode: string | null }[];
}
export interface LabourChallanLine {
  id: string; lineNo: number; labourWorkOrderLineId: string; productId: string; sku: string; productName: string; uom: string | null;
  process: string; quantity: number; invoicedQty: number; pending: number; rate: number; taxRate: number; sacCode: string | null;
}
export interface LabourChallan {
  id: string; number: string; status: DocStatus; labourWorkOrderId: string; labourWorkOrderNumber: string; customerDcNo: string;
  customerId: string; customerName: string; challanDate: string; vehicleNo: string | null; remarks: string | null; createdBy: string | null;
  createdAt: string; submittedAt: string | null; cancelledAt: string | null; lines: LabourChallanLine[]; invoices: DocumentLink[];
}
export interface LabourChallanSummary {
  id: string; number: string; status: DocStatus; challanDate: string; customerName: string; customerId: string; labourWorkOrderNumber: string;
  quantity: number; toInvoice: number; createdAt: string;
}
export interface UpsertLabourChallan {
  labourWorkOrderId: string; challanDate: string | null; vehicleNo: string | null; remarks: string | null;
  lines: { labourWorkOrderLineId: string; quantity: number }[];
}
export interface LabourInvoiceLine {
  lineNo: number; labourChallanLineId: string; productId: string; sku: string; productName: string; uom: string | null; process: string;
  sacCode: string | null; quantity: number; rate: number; taxRate: number; amount: number; taxAmount: number; total: number;
}
export interface LabourInvoice {
  id: string; number: string; status: DocStatus; labourChallanId: string; labourChallanNumber: string; labourWorkOrderId: string;
  labourWorkOrderNumber: string; customerDcNo: string; customerId: string; customerName: string; invoiceDate: string; dueDate: string;
  billingName: string; billingAddress: string | null; billingTaxId: string | null; billingState: string | null; remarks: string | null;
  subTotal: number; taxTotal: number; roundOff: number; grandTotal: number; interState: boolean; amountInWords: string;
  taxSummary: TaxSummaryRow[]; company: Company; createdBy: string | null; createdAt: string; submittedAt: string | null;
  cancelledAt: string | null; lines: LabourInvoiceLine[];
}
export interface LabourInvoiceSummary {
  id: string; number: string; status: DocStatus; invoiceDate: string; customerName: string; labourChallanNumber: string; grandTotal: number;
  createdAt: string;
}
export interface UpsertLabourInvoice {
  labourChallanId: string; invoiceDate: string | null; dueDate: string | null; remarks: string | null;
  lines: { labourChallanLineId: string; quantity: number; rate: number; taxRate: number }[];
}
export interface UpsertSalesInvoice {
  customerId: string | null; customerPoId: string | null; invoiceDate: string | null; dueDate: string | null; storeId: string;
  shippingAddress: string | null; remarks: string | null;
  lines: {
    customerPoLineId: string | null; productId: string | null; quantity: number; rate: number; discountPercent: number; taxRate: number | null;
    deliveryChallanLineId?: string | null; foreignRate?: number | null;
  }[];
  deliveryChallanId?: string | null;
  /** Null or absent = a domestic invoice. exchangeRate null = the currency's rate on the invoice date. */
  export?: {
    currencyCode: string; exchangeRate: number | null; taxMode: ExportTaxMode; portOfLoading: string | null; portOfDischarge: string | null;
    destinationCountry: string | null; shippingBillNo: string | null; shippingBillDate: string | null;
  } | null;
}
/** Delivery challan: goods of a confirmed P.O. leave the store; the tax invoice is made from it later. */
export interface DeliveryChallanLine {
  id: string; lineNo: number; customerPoLineId: string; productId: string; sku: string; productName: string; uom: string | null;
  hsnCode: string | null; quantity: number; inStore: number; costRate: number; invoicedQty: number; toInvoice: number; rate: number;
  taxRate: number;
}
export interface DeliveryChallan {
  id: string; number: string; status: DocStatus; customerPoId: string; poNumber: string; customerPoRef: string; customerId: string;
  customerName: string; storeId: string; storeName: string; challanDate: string; vehicleNo: string | null; transporter: string | null;
  shippingAddress: string | null; remarks: string | null; totalQty: number; toInvoice: number; totalValue: number;
  createdBy: string | null; createdAt: string; submittedAt: string | null; cancelledAt: string | null;
  lines: DeliveryChallanLine[]; invoices: DocumentLink[];
}
/** Proforma invoice: from a confirmed Customer P.O.; status Draft → Submitted (shown as Issued) → Cancelled; no stock moves. */
export interface ProformaLine {
  lineNo: number; customerPoLineId: string; productId: string; sku: string; productName: string; uom: string | null; hsnCode: string | null;
  quantity: number; rate: number; taxRate: number; amount: number; taxAmount: number; total: number; toInvoice: number;
}
export interface ProformaInvoice {
  id: string; number: string; status: DocStatus; proformaDate: string; validUntil: string | null; isExpired: boolean;
  customerPoId: string; customerPoNumber: string; customerPoNo: string; customerId: string; customerName: string;
  billingName: string; billingAddress: string | null; billingTaxId: string | null; billingState: string | null;
  paymentTerms: string | null; remarks: string | null; subTotal: number; taxTotal: number; roundOff: number; grandTotal: number;
  advancePercent: number; advanceAmount: number; isInterState: boolean; amountInWords: string; taxSummary: TaxSummaryRow[];
  company: Company; createdBy: string | null; createdAt: string; submittedAt: string | null; cancelledAt: string | null; lines: ProformaLine[];
}
export interface ProformaInvoiceSummary {
  id: string; number: string; status: DocStatus; proformaDate: string; validUntil: string | null; isExpired: boolean;
  customerPoNumber: string; customerName: string; grandTotal: number; advanceAmount: number; createdAt: string;
}
export interface UpsertProformaInvoice {
  customerPoId: string; proformaDate: string | null; validUntil: string | null; advancePercent: number; paymentTerms: string | null;
  remarks: string | null; lines: { customerPoLineId: string; quantity: number }[];
}
export interface DeliveryChallanSummary {
  id: string; number: string; status: DocStatus; challanDate: string; poNumber: string; customerName: string; storeName: string;
  totalQty: number; toInvoice: number; totalValue: number; createdAt: string;
}
export interface UpsertDeliveryChallan {
  customerPoId: string; storeId: string; challanDate: string | null; vehicleNo: string | null; transporter: string | null;
  shippingAddress: string | null; remarks: string | null; lines: { customerPoLineId: string; quantity: number }[];
}
/**
 * template = the chosen print format, rendered and sanitized on the server (null = built-in layout).
 * formats = what the print screen's format picker offers.
 */
export interface InvoicePrint {
  company: Company; invoice: SalesInvoice; template?: RenderedTemplate | null; templateWarning?: string | null; formats?: PrintFormat[] | null;
  eInvoice?: GstDocument | null; eWayBill?: GstDocument | null;
}
/** A Customer P.O. or Work Order print: always rendered on the server (the built-in layout too). */
export interface DocumentPrint {
  pageKey: PrintPageKey; documentId: string; number: string; title: string; template: RenderedTemplate; formats: PrintFormat[];
  templateWarning?: string | null;
}
/** A choice in a print screen's format picker; id null = the built-in layout. */
export interface PrintFormat { id: string | null; name: string; version: number; isDefault: boolean; isIssuedWith: boolean }

// ---------- Print templates (Settings › Print templates) ----------
/** Pages that have print formats (Organization › Module › Group › Page). */
export type PrintPageKey = 'customer-pos' | 'sales-invoices' | 'work-orders';
/** html goes into a shadow root, css into a constructed stylesheet (both already sanitized by the API). */
export interface RenderedTemplate { templateId: string | null; name: string; version: number; html: string; css: string }
export interface PrintTemplateSummary {
  id: string; familyId: string; pageKey: PrintPageKey; name: string; version: number; isDefault: boolean;
  isArchived: boolean; createdAt: string;
}
export interface PrintTemplate extends PrintTemplateSummary { body: string }
export interface PrintSetup {
  isPlatformAdmin: boolean; currentOrganizationId: string; organizations: { id: string; name: string }[];
  modules: { key: string; name: string; groups: { key: string; name: string; pages: PrintSetupPage[] }[] }[];
}
export interface PrintSetupPage { key: string; name: string; printable: boolean; formatCount: number }
export type StockStatus = 'OK' | 'Reorder' | 'Short';
export interface StockDetailsRow {
  productId: string; sku: string; name: string; itemType: string; category: string | null; uom: string | null;
  onHand: number; stockValue: number; committed: number; inProduction: number; available: number; reorderLevel: number; status: StockStatus;
}
export interface StoreBalance { storeId: string; store: string; quantity: number; valuationRate: number; stockValue: number }
export interface ItemCommitment {
  customerPoId: string; number: string; customerName: string; deliveryDate: string | null;
  ordered: number; produced: number; invoiced: number; pending: number;
}
export interface StockItemDetails {
  item: Product; summary: StockDetailsRow; stores: StoreBalance[]; commitments: ItemCommitment[];
  openWorkOrders: DocumentLink[]; recentMovements: StockLedgerRow[];
}

// ---------- Inventory ----------
export interface Uom { id: string; code: string; name: string; isActive: boolean }
/** Master › Inventory › Categories: items keep the name; itemCount = items in it. */
export interface ItemCategory { id: string; name: string; description: string | null; isActive: boolean; itemCount: number }
export type HsnKind = 'HSN' | 'SAC';
/** Master › Inventory › HSN / SAC codes with their GST %. */
export interface HsnCode { id: string; code: string; kind: HsnKind; description: string | null; taxRate: number; isActive: boolean; itemCount: number }
/** kind null = from the code (99… = SAC). applyToItems (update): items with the code get its GST %. */
/** Master › Engineering › Materials: grade, standard, density (g/cm³); itemCount = items made of it. */
export interface Material { id: string; code: string; name: string; specification: string | null; density: number | null; isActive: boolean; itemCount: number }
export const PROCESS_KINDS = ['In-house', 'Subcontract'] as const;
export type ProcessKind = typeof PROCESS_KINDS[number];
/** Master › Engineering › Processes: hourly rate in ₹; bomCount = bills of materials whose routing uses it. */
export interface Process { id: string; code: string; name: string; kind: ProcessKind; hourlyRate: number; description: string | null; isActive: boolean; bomCount: number }
/** Maintenance › Machine Register; process = code of the process it does. */
export interface Machine {
  id: string; code: string; name: string; processId: string | null; process: string | null; make: string | null; model: string | null;
  serialNo: string | null; location: string | null; capacity: string | null; installedOn: string | null; remarks: string | null; isActive: boolean;
}
/** Master › General › Rejection Reasons (suggested on Incoming Inspection). */
export interface RejectionReason { id: string; name: string; isActive: boolean }
export const TERM_KINDS = ['Payment', 'Delivery'] as const;
export type TermKind = typeof TERM_KINDS[number];
/** Master › General › Terms & Conditions (suggested on quotations, proforma invoices and purchase orders). */
export interface StandardTerm { id: string; kind: TermKind; text: string; isActive: boolean }
// ---------- Bill of Materials (Production › Engineering) ----------
export type BomStatus = 'Draft' | 'Active' | 'Obsolete';
export interface BomCost { materialCost: number; processCost: number; total: number; perUnit: number }
export interface BomSummary {
  id: string; productId: string; sku: string; productName: string; itemType: string; revision: number; status: BomStatus;
  outputQuantity: number; components: number; operations: number; costPerUnit: number; createdAt: string;
}
/** amount = quantity × (1 + scrap %) × standard cost; subAssemblyBomId = the component's own active BOM. */
export interface BomLine {
  lineNo: number; productId: string; sku: string; name: string; uom: string | null; itemType: string; quantity: number; scrapPercent: number;
  remarks: string | null; standardCost: number; amount: number; subAssemblyBomId: string | null;
}
export interface BomOperation {
  sequence: number; processId: string; processCode: string; processName: string; kind: string; hourlyRate: number;
  setupMinutes: number; cycleMinutes: number; remarks: string | null; cost: number;
}
export interface Bom {
  id: string; productId: string; sku: string; productName: string; uom: string | null; itemType: string; revision: number; status: BomStatus;
  outputQuantity: number; remarks: string | null; createdBy: string | null; createdAt: string; activatedAt: string | null; obsoletedAt: string | null;
  lines: BomLine[]; operations: BomOperation[]; cost: BomCost; revisions: { id: string; revision: number; status: BomStatus }[];
}
export interface UpsertBom {
  productId: string; outputQuantity: number | null; remarks: string | null;
  lines: { productId: string; quantity: number; scrapPercent: number; remarks: string | null }[];
  operations: { sequence: number; processId: string; setupMinutes: number; cycleMinutes: number; remarks: string | null }[];
}
/** What a work order for `quantity` takes from the item's active BOM (quantity = exact rounded up). */
export interface BomRequirement {
  bomId: string; revision: number; quantity: number; lines: { productId: string; sku: string; name: string; exact: number; quantity: number }[];
}
export interface UpsertHsnCode { code: string; kind: HsnKind | null; description: string | null; taxRate: number; isActive: boolean; applyToItems?: boolean }
export interface Store { id: string; code: string; name: string; location: string | null; isDefault: boolean; isActive: boolean }
export interface ItemLookup {
  id: string; sku: string; name: string; uom: string | null; stockQuantity: number; unitPrice: number;
  itemType?: string; taxRate?: number; hsnCode?: string | null; standardCost?: number;
}
export type StockEntryType = 'Receipt' | 'Issue' | 'Transfer';
export type DocStatus = 'Draft' | 'Submitted' | 'Cancelled';
export interface StockEntryLine { productId: string; sku: string; productName: string; uom: string | null; quantity: number; rate: number; amount: number }
export interface StockEntry {
  id: string; number: string; type: StockEntryType; status: DocStatus; postingDate: string;
  sourceStoreId: string | null; sourceStore: string | null; targetStoreId: string | null; targetStore: string | null;
  remarks: string | null; totalValue: number; createdAt: string; submittedAt: string | null; cancelledAt: string | null;
  lines: StockEntryLine[];
}
export interface StockEntrySummary {
  id: string; number: string; type: StockEntryType; status: DocStatus; postingDate: string;
  sourceStore: string | null; targetStore: string | null; lineCount: number; totalValue: number; createdAt: string;
}
export interface UpsertStockEntry {
  type: StockEntryType; postingDate: string | null; sourceStoreId: string | null; targetStoreId: string | null;
  remarks: string | null; lines: { productId: string; quantity: number; rate: number | null }[];
}
export interface StockPositionRow {
  productId: string; sku: string; name: string; category: string | null; uom: string | null;
  storeId: string; store: string; quantity: number; valuationRate: number; stockValue: number;
}
export interface StockPosition extends PagedResult<StockPositionRow> { totalQuantity: number; totalValue: number }
export interface StockLedgerRow {
  id: number; postingDate: string; postedAt: string; productId: string; sku: string; productName: string;
  storeId: string; store: string; voucherType: string; voucherId: string | null; voucherNo: string; isReversal: boolean;
  qtyChange: number; qtyAfter: number; rate: number; valuationRate: number; valueChange: number; valueAfter: number;
}

/** Builds a query string from the non-empty values. */
export const qs = (params: Record<string, string | number | boolean | null | undefined>) => {
  const p = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) if (v !== null && v !== undefined && v !== '' && v !== false) p.set(k, String(v));
  const s = p.toString();
  return s ? `?${s}` : '';
};
export interface Order { id: string; customerId: string; status: string; totalAmount: number; orderedAt: string; items: unknown[] }

const json = (body: unknown) => JSON.stringify(body);

/** "Master › Users" for menu pages, "General" for top-level pages. */
export const sectionOf = (m: MenuPosition) => (m.module ? `${m.module} › ${m.group}` : 'General');

export const api = {
  /**
   * `code` = authenticator or recovery code, for accounts with two-factor sign-in. `rememberDevice` = skip the code on
   * this browser for 30 days (the server keeps that in an HttpOnly cookie, sent automatically on the next login).
   */
  login: (email: string, password: string, code?: string, rememberDevice = false) =>
    request<AuthResponse | TwoFactorChallenge>('/api/auth/login',
      { method: 'POST', body: json({ email, password, code, rememberDevice }) }),
  /** Ends the session on the server (revokes it and clears the refresh cookie). */
  logout: () => request<void>('/api/auth/logout', { method: 'POST' }),
  stats: () => request<DashboardStats>('/api/dashboard/stats'),
  analytics: (days: AnalyticsRange) => request<AnalyticsReport>(`/api/analytics?days=${days}`),
  /** `provider` = one of aiProviders().providers[].name; omitted = the server's default model. */
  chat: (question: string, history: ChatTurn[], provider?: string) =>
    request<ChatResponse>('/api/ai/chat', { method: 'POST', body: json({ question, history, provider }) }),
  aiProviders: () => request<AiProviders>('/api/ai/providers'),

  myPermissions: () => request<MyPermissions>('/api/me/permissions'),

  customers: (page = 1, search = '') =>
    request<PagedResult<Customer>>(`/api/customers?page=${page}&pageSize=25${qs({ search }).replace('?', '&')}`),
  deleteCustomer: (id: string) => request<void>(`/api/customers/${id}`, { method: 'DELETE' }),
  saveCustomer: (c: UpsertCustomer, id?: string) =>
    request<Customer>(id ? `/api/customers/${id}` : '/api/customers', { method: id ? 'PUT' : 'POST', body: json(c) }),
  vendors: (page = 1, search = '') =>
    request<PagedResult<Vendor>>(`/api/vendors?page=${page}&pageSize=25${qs({ search }).replace('?', '&')}`),
  deleteVendor: (id: string) => request<void>(`/api/vendors/${id}`, { method: 'DELETE' }),
  saveVendor: (v: UpsertVendor, id?: string) =>
    request<Vendor>(id ? `/api/vendors/${id}` : '/api/vendors', { method: id ? 'PUT' : 'POST', body: json(v) }),
  products:(page = 1, f: { search?: string; itemType?: string } = {}) =>
    request<PagedResult<Product>>(`/api/products?page=${page}&pageSize=25${qs(f).replace('?', '&')}`),
  deleteProduct: (id: string) => request<void>(`/api/products/${id}`, { method: 'DELETE' }),
  createProduct: (p: UpsertProduct) => request<Product>('/api/products', { method: 'POST', body: json(p) }),
  updateProduct: (id: string, p: UpsertProduct) => request<Product>(`/api/products/${id}`, { method: 'PUT', body: json(p) }),

  // Inventory masters (full lists for their own screens; lookups for everyone who can open an inventory screen)
  uoms: (all = true) => request<Uom[]>(`/api/uoms${qs({ all })}`),
  saveUom: (u: Omit<Uom, 'id'>, id?: string) =>
    request<Uom>(id ? `/api/uoms/${id}` : '/api/uoms', { method: id ? 'PUT' : 'POST', body: json(u) }),
  deleteUom: (id: string) => request<void>(`/api/uoms/${id}`, { method: 'DELETE' }),
  itemCategories: (activeOnly = false) => request<ItemCategory[]>(`/api/item-categories${qs({ activeOnly: activeOnly ? 'true' : undefined })}`),
  saveItemCategory: (c: { name: string; description: string | null; isActive: boolean }, id?: string) =>
    request<ItemCategory>(id ? `/api/item-categories/${id}` : '/api/item-categories', { method: id ? 'PUT' : 'POST', body: json(c) }),
  deleteItemCategory: (id: string) => request<void>(`/api/item-categories/${id}`, { method: 'DELETE' }),
  hsnCodes: (activeOnly = false, search = '') =>
    request<HsnCode[]>(`/api/hsn-codes${qs({ activeOnly: activeOnly ? 'true' : undefined, search: search || undefined })}`),
  saveHsnCode: (h: UpsertHsnCode, id?: string) =>
    request<HsnCode>(id ? `/api/hsn-codes/${id}` : '/api/hsn-codes', { method: id ? 'PUT' : 'POST', body: json(h) }),
  deleteHsnCode: (id: string) => request<void>(`/api/hsn-codes/${id}`, { method: 'DELETE' }),
  materials: (activeOnly = false) => request<Material[]>(`/api/materials${qs({ activeOnly: activeOnly ? 'true' : undefined })}`),
  saveMaterial: (m: Omit<Material, 'id' | 'itemCount'>, id?: string) =>
    request<Material>(id ? `/api/materials/${id}` : '/api/materials', { method: id ? 'PUT' : 'POST', body: json(m) }),
  deleteMaterial: (id: string) => request<void>(`/api/materials/${id}`, { method: 'DELETE' }),
  processes: (activeOnly = false) => request<Process[]>(`/api/processes${qs({ activeOnly: activeOnly ? 'true' : undefined })}`),
  saveProcess: (p: Omit<Process, 'id' | 'bomCount'>, id?: string) =>
    request<Process>(id ? `/api/processes/${id}` : '/api/processes', { method: id ? 'PUT' : 'POST', body: json(p) }),
  deleteProcess: (id: string) => request<void>(`/api/processes/${id}`, { method: 'DELETE' }),
  machines: (activeOnly = false) => request<Machine[]>(`/api/machines${qs({ activeOnly: activeOnly ? 'true' : undefined })}`),
  saveMachine: (m: Omit<Machine, 'id' | 'process'>, id?: string) =>
    request<Machine>(id ? `/api/machines/${id}` : '/api/machines', { method: id ? 'PUT' : 'POST', body: json(m) }),
  deleteMachine: (id: string) => request<void>(`/api/machines/${id}`, { method: 'DELETE' }),
  rejectionReasons: (activeOnly = false) => request<RejectionReason[]>(`/api/rejection-reasons${qs({ activeOnly: activeOnly ? 'true' : undefined })}`),
  saveRejectionReason: (r: Omit<RejectionReason, 'id'>, id?: string) =>
    request<RejectionReason>(id ? `/api/rejection-reasons/${id}` : '/api/rejection-reasons', { method: id ? 'PUT' : 'POST', body: json(r) }),
  deleteRejectionReason: (id: string) => request<void>(`/api/rejection-reasons/${id}`, { method: 'DELETE' }),
  terms: (kind?: TermKind, activeOnly = false) => request<StandardTerm[]>(`/api/terms${qs({ kind, activeOnly: activeOnly ? 'true' : undefined })}`),
  saveTerm: (t: Omit<StandardTerm, 'id'>, id?: string) =>
    request<StandardTerm>(id ? `/api/terms/${id}` : '/api/terms', { method: id ? 'PUT' : 'POST', body: json(t) }),
  deleteTerm: (id: string) => request<void>(`/api/terms/${id}`, { method: 'DELETE' }),
  boms: (page: number, f: { status?: string; productId?: string; search?: string } = {}) =>
    request<PagedResult<BomSummary>>(`/api/boms?page=${page}&pageSize=25${qs(f).replace('?', '&')}`),
  bom: (id: string) => request<Bom>(`/api/boms/${id}`),
  createBom: (b: UpsertBom) => request<Bom>('/api/boms', { method: 'POST', body: json(b) }),
  updateBom: (id: string, b: UpsertBom) => request<Bom>(`/api/boms/${id}`, { method: 'PUT', body: json(b) }),
  deleteBom: (id: string) => request<void>(`/api/boms/${id}`, { method: 'DELETE' }),
  activateBom: (id: string) => request<Bom>(`/api/boms/${id}/activate`, { method: 'POST' }),
  obsoleteBom: (id: string) => request<Bom>(`/api/boms/${id}/obsolete`, { method: 'POST' }),
  reviseBom: (id: string) => request<Bom>(`/api/boms/${id}/revise`, { method: 'POST' }),
  bomRequirements: (productId: string, quantity: number) =>
    request<BomRequirement>(`/api/boms/requirements${qs({ productId, quantity })}`),
  stores: (all = true) => request<Store[]>(`/api/stores${qs({ all })}`),
  saveStore: (s: Omit<Store, 'id'>, id?: string) =>
    request<Store>(id ? `/api/stores/${id}` : '/api/stores', { method: id ? 'PUT' : 'POST', body: json(s) }),
  deleteStore: (id: string) => request<void>(`/api/stores/${id}`, { method: 'DELETE' }),
  lookupStores: () => request<Store[]>('/api/stock/stores'),
  lookupUoms: () => request<Uom[]>('/api/stock/uoms'),
  lookupItems: (search = '') => request<ItemLookup[]>(`/api/stock/items${qs({ search })}`),

  // Stock entries: Draft -> Submitted -> Cancelled
  stockEntries: (f: { status?: string; type?: string; page?: number } = {}) =>
    request<PagedResult<StockEntrySummary>>(`/api/stock-entries${qs({ ...f, pageSize: 25 })}`),
  stockEntry: (id: string) => request<StockEntry>(`/api/stock-entries/${id}`),
  createStockEntry: (e: UpsertStockEntry) => request<StockEntry>('/api/stock-entries', { method: 'POST', body: json(e) }),
  updateStockEntry: (id: string, e: UpsertStockEntry) =>
    request<StockEntry>(`/api/stock-entries/${id}`, { method: 'PUT', body: json(e) }),
  deleteStockEntry: (id: string) => request<void>(`/api/stock-entries/${id}`, { method: 'DELETE' }),
  submitStockEntry: (id: string) => request<StockEntry>(`/api/stock-entries/${id}/submit`, { method: 'POST' }),
  cancelStockEntry: (id: string) => request<StockEntry>(`/api/stock-entries/${id}/cancel`, { method: 'POST' }),

  stockPosition: (f: { storeId?: string; search?: string; lowOnly?: boolean; page?: number } = {}) =>
    request<StockPosition>(`/api/stock/position${qs({ ...f, pageSize: 50 })}`),
  stockLedger: (f: { productId?: string; storeId?: string; from?: string; to?: string; page?: number } = {}) =>
    request<PagedResult<StockLedgerRow>>(`/api/stock/ledger${qs({ ...f, pageSize: 50 })}`),
  orders: () => request<Order[]>('/api/orders?limit=25'),

  // Sales flow
  company: () => request<Company>('/api/company'),
  saveCompany: (c: Company) => request<Company>('/api/company', { method: 'PUT', body: json(c) }),
  billing: () => request<Billing>('/api/billing'),
  checkout: (plan: PlanCode, bundle: PlanBundleKey | null) => request<PlanPayment>('/api/billing/checkout', { method: 'POST', body: json({ plan, bundle }) }),
  endTestPlans: () => request<Billing>('/api/billing/test/end-plans', { method: 'POST' }),
  syncPayment: (id: string) => request<PlanPayment>(`/api/billing/payments/${id}/sync`, { method: 'POST' }),
  saveGspToken: (token: string) => request<void>('/api/billing/gsp-token', { method: 'PUT', body: json({ token }) }),
  deleteGspToken: () => request<void>('/api/billing/gsp-token', { method: 'DELETE' }),
  invoiceGst: (id: string) => request<InvoiceGst>(`/api/sales-invoices/${id}/gst`),
  generateEInvoice: (id: string) => request<InvoiceGst>(`/api/sales-invoices/${id}/e-invoice`, { method: 'POST' }),
  cancelEInvoice: (id: string, reason: string, remarks: string) =>
    request<InvoiceGst>(`/api/sales-invoices/${id}/e-invoice/cancel`, { method: 'POST', body: json({ reason, remarks }) }),
  generateEWayBill: (id: string, r: EWayBillRequest) => request<InvoiceGst>(`/api/sales-invoices/${id}/eway-bill`, { method: 'POST', body: json(r) }),
  cancelEWayBill: (id: string, reason: string, remarks: string) =>
    request<InvoiceGst>(`/api/sales-invoices/${id}/eway-bill/cancel`, { method: 'POST', body: json({ reason, remarks }) }),
  bankAccounts: () => request<BankAccounts>('/api/bank-accounts'),
  bankAccountLookup: () => request<{ canRecord: boolean; accounts: BankAccountLookup[] }>('/api/bank-accounts/lookup'),
  saveBankAccount: (a: UpsertBankAccount, id?: string) =>
    request<BankAccount>(id ? `/api/bank-accounts/${id}` : '/api/bank-accounts', { method: id ? 'PUT' : 'POST', body: json(a) }),
  deleteBankAccount: (id: string) => request<void>(`/api/bank-accounts/${id}`, { method: 'DELETE' }),
  moneyList: (kind: MoneyKind, f: { status?: string; advances?: boolean; search?: string; page?: number }) =>
    request<PagedResult<MoneySummary>>(`/api/${kind}${qs(f)}`),
  money: (kind: MoneyKind, id: string) => request<Money>(`/api/${kind}/${id}`),
  openItems: (kind: MoneyKind, partyId = '') => request<OpenItem[]>(`/api/${kind}/open${qs({ partyId })}`),
  settlement: (kind: MoneyKind, document: SettlementKind, id: string) => request<Settlement>(`/api/${kind}/settlement/${document}/${id}`),
  recordMoney: (kind: MoneyKind, m: RecordMoney) => request<Money>(`/api/${kind}`, { method: 'POST', body: json(m) }),
  allocateMoney: (kind: MoneyKind, id: string, allocations: Allocation[]) =>
    request<Money>(`/api/${kind}/${id}/allocations`, { method: 'PUT', body: json({ allocations }) }),
  cancelMoney: (kind: MoneyKind, id: string) => request<Money>(`/api/${kind}/${id}/cancel`, { method: 'POST' }),
  bankStatement: (accountId: string, from: string, to: string) => request<BankStatement>(`/api/bank-transactions${qs({ accountId, from, to })}`),
  transferMoney: (t: Transfer) => request<{ id: string }>('/api/bank-transactions/transfers', { method: 'POST', body: json(t) }),
  cancelTransfer: (id: string) => request<void>(`/api/bank-transactions/transfers/${id}/cancel`, { method: 'POST' }),
  clearTransaction: (id: string, accountId: string, clearedOn: string | null) =>
    request<void>(`/api/bank-transactions/${id}/cleared`, { method: 'PUT', body: json({ accountId, clearedOn }) }),
  expenseBills: (f: { status?: string; search?: string; page?: number }) => request<PagedResult<ExpenseBillSummary>>(`/api/expense-bills${qs(f)}`),
  expenseBill: (id: string) => request<ExpenseBill>(`/api/expense-bills/${id}`),
  createExpenseBill: (b: CreateExpenseBill) => request<ExpenseBill>('/api/expense-bills', { method: 'POST', body: json(b) }),
  cancelExpenseBill: (id: string) => request<ExpenseBill>(`/api/expense-bills/${id}/cancel`, { method: 'POST' }),
  uploadKinds: () => request<UploadKind[]>('/api/master-upload'),
  uploadTemplate: (kind: string, data: boolean) => request<ExportFile>(`/api/master-upload/${kind}/file${qs({ data })}`),
  uploadMaster: (kind: string, r: UploadRequest) => request<UploadResult>(`/api/master-upload/${kind}`, { method: 'POST', body: json(r) }),
  gstr1: (month: string) => request<Gstr1>(`/api/gstr1${qs({ month })}`),
  gstr1File: (month: string) => request<ExportFile>(`/api/gstr1/file${qs({ month })}`),
  journalVouchers: (f: { status?: string; search?: string; page?: number }) => request<PagedResult<JournalVoucherSummary>>(`/api/journal-vouchers${qs(f)}`),
  journalVoucher: (id: string) => request<JournalVoucher>(`/api/journal-vouchers/${id}`),
  createJournalVoucher: (v: CreateJournalVoucher) => request<JournalVoucher>('/api/journal-vouchers', { method: 'POST', body: json(v) }),
  cancelJournalVoucher: (id: string) => request<JournalVoucher>(`/api/journal-vouchers/${id}/cancel`, { method: 'POST' }),
  journalLedgers: () => request<JournalLedgers>('/api/journal-vouchers/ledgers'),
  saveJournalLedger: (l: { name: string; group: string }, id?: string) =>
    request<JournalLedger>(`/api/journal-vouchers/ledgers${id ? `/${id}` : ''}`, { method: id ? 'PUT' : 'POST', body: json(l) }),
  deleteJournalLedger: (id: string) => request<void>(`/api/journal-vouchers/ledgers/${id}`, { method: 'DELETE' }),
  trialBalance: (from: string, to: string) => request<TrialBalance>(`/api/ledger${qs({ from, to })}`),
  ledgerStatement: (key: string, from: string, to: string) => request<LedgerStatement>(`/api/ledger/statement${qs({ key, from, to })}`),
  profitAndLoss: (from: string, to: string) => request<ProfitAndLoss>(`/api/financial-statements/profit-and-loss${qs({ from, to })}`),
  balanceSheet: (date: string) => request<BalanceSheet>(`/api/financial-statements/balance-sheet${qs({ date })}`),
  tally: (from: string, to: string) => request<TallyPreview>(`/api/tally${qs({ from, to })}`),
  tallyFile: (kind: 'masters' | 'vouchers', from: string, to: string) => request<ExportFile>(`/api/tally/file${qs({ kind, from, to })}`),
  lookupCustomers: () => request<Customer[]>('/api/sales/lookups/customers'),
  lookupOpenPos: (customerId = '') => request<DocumentLink[]>(`/api/sales/lookups/open-pos${qs({ customerId })}`),

  customerPos: (f: { status?: string; approval?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<CustomerPoSummary>>(`/api/customer-pos${qs({ ...f, pageSize: 25 })}`),
  customerPo: (id: string) => request<CustomerPo>(`/api/customer-pos/${id}`),
  customerPoPrint: (id: string, format: string | null = null) => request<DocumentPrint>(`/api/customer-pos/${id}/print${qs({ format })}`),
  createCustomerPo: (p: UpsertCustomerPo) => request<CustomerPo>('/api/customer-pos', { method: 'POST', body: json(p) }),
  updateCustomerPo: (id: string, p: UpsertCustomerPo) => request<CustomerPo>(`/api/customer-pos/${id}`, { method: 'PUT', body: json(p) }),
  deleteCustomerPo: (id: string) => request<void>(`/api/customer-pos/${id}`, { method: 'DELETE' }),
  cancelCustomerPo: (id: string) => request<CustomerPo>(`/api/customer-pos/${id}/cancel`, { method: 'POST' }),
  recordContractReview: (id: string, result: ContractReviewResult, remarks: string | null, answers: ChecklistAnswerInput[]) =>
    request<CustomerPo>(`/api/customer-pos/${id}/contract-review`, { method: 'PUT', body: json({ result, remarks, answers }) }),
  recordRiskAnalysis: (id: string, result: RiskLevel, remarks: string | null, answers: ChecklistAnswerInput[]) =>
    request<CustomerPo>(`/api/customer-pos/${id}/risk-analysis`, { method: 'PUT', body: json({ result, remarks, answers }) }),
  leads: (f: { status?: string; followUpDue?: boolean; search?: string; page?: number } = {}) =>
    request<PagedResult<LeadSummary>>(`/api/leads${qs({ ...f, followUpDue: f.followUpDue ? 'true' : undefined, pageSize: 25 })}`),
  lead: (id: string) => request<Lead>(`/api/leads/${id}`),
  createLead: (l: UpsertLead) => request<Lead>('/api/leads', { method: 'POST', body: json(l) }),
  updateLead: (id: string, l: UpsertLead) => request<Lead>(`/api/leads/${id}`, { method: 'PUT', body: json(l) }),
  deleteLead: (id: string) => request<void>(`/api/leads/${id}`, { method: 'DELETE' }),
  markLeadLost: (id: string, reason: string) => request<Lead>(`/api/leads/${id}/lost`, { method: 'POST', body: json({ reason }) }),
  /** customerId null = create a customer from the lead. */
  convertLead: (id: string, customerId: string | null) =>
    request<Lead>(`/api/leads/${id}/convert`, { method: 'POST', body: json({ customerId }) }),
  enquiries: (f: { status?: string; feasibility?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<EnquirySummary>>(`/api/enquiries${qs({ ...f, pageSize: 25 })}`),
  enquiry: (id: string) => request<Enquiry>(`/api/enquiries/${id}`),
  createEnquiry: (e: UpsertEnquiry) => request<Enquiry>('/api/enquiries', { method: 'POST', body: json(e) }),
  updateEnquiry: (id: string, e: UpsertEnquiry) => request<Enquiry>(`/api/enquiries/${id}`, { method: 'PUT', body: json(e) }),
  deleteEnquiry: (id: string) => request<void>(`/api/enquiries/${id}`, { method: 'DELETE' }),
  recordFeasibility: (id: string, result: Feasibility, remarks: string | null, answers: ChecklistAnswerInput[]) =>
    request<Enquiry>(`/api/enquiries/${id}/feasibility`, { method: 'PUT', body: json({ result, remarks, answers }) }),
  regretEnquiry: (id: string, reason: string) => request<Enquiry>(`/api/enquiries/${id}/regret`, { method: 'POST', body: json({ reason }) }),
  checklists: (kind: ChecklistKind | '' = '', activeOnly = false) =>
    request<ChecklistQuestion[]>(`/api/checklists${qs({ kind, activeOnly: activeOnly ? 'true' : undefined })}`),
  createChecklistQuestion: (q: { kind: ChecklistKind; question: string; sortOrder: number; isActive: boolean }) =>
    request<ChecklistQuestion>('/api/checklists', { method: 'POST', body: json(q) }),
  updateChecklistQuestion: (id: string, q: { kind: ChecklistKind; question: string; sortOrder: number; isActive: boolean }) =>
    request<ChecklistQuestion>(`/api/checklists/${id}`, { method: 'PUT', body: json(q) }),
  deleteChecklistQuestion: (id: string) => request<void>(`/api/checklists/${id}`, { method: 'DELETE' }),
  addStandardChecklist: (kind: ChecklistKind) =>
    request<ChecklistQuestion[]>('/api/checklists/standard', { method: 'POST', body: json({ kind }) }),
  quotations: (f: { status?: string; approval?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<QuotationSummary>>(`/api/quotations${qs({ ...f, pageSize: 25 })}`),
  quotation: (id: string) => request<Quotation>(`/api/quotations/${id}`),
  createQuotation: (q: UpsertQuotation) => request<Quotation>('/api/quotations', { method: 'POST', body: json(q) }),
  updateQuotation: (id: string, q: UpsertQuotation) => request<Quotation>(`/api/quotations/${id}`, { method: 'PUT', body: json(q) }),
  deleteQuotation: (id: string) => request<void>(`/api/quotations/${id}`, { method: 'DELETE' }),
  markQuotationLost: (id: string, reason: string) =>
    request<Quotation>(`/api/quotations/${id}/lost`, { method: 'POST', body: json({ reason }) }),
  lookupVendors: () => request<Vendor[]>('/api/purchase/lookups/vendors'),
  purchaseOrders: (f: { status?: string; approval?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<PurchaseOrderSummary>>(`/api/purchase-orders${qs({ ...f, pageSize: 25 })}`),
  purchaseOrder: (id: string) => request<PurchaseOrder>(`/api/purchase-orders/${id}`),
  createPurchaseOrder: (p: UpsertPurchaseOrder) => request<PurchaseOrder>('/api/purchase-orders', { method: 'POST', body: json(p) }),
  updatePurchaseOrder: (id: string, p: UpsertPurchaseOrder) =>
    request<PurchaseOrder>(`/api/purchase-orders/${id}`, { method: 'PUT', body: json(p) }),
  deletePurchaseOrder: (id: string) => request<void>(`/api/purchase-orders/${id}`, { method: 'DELETE' }),
  cancelPurchaseOrder: (id: string) => request<PurchaseOrder>(`/api/purchase-orders/${id}/cancel`, { method: 'POST' }),
  shortClosePurchaseOrder: (id: string) => request<PurchaseOrder>(`/api/purchase-orders/${id}/short-close`, { method: 'POST' }),
  goodsReceipts: (f: { status?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<GoodsReceiptSummary>>(`/api/goods-receipts${qs({ ...f, pageSize: 25 })}`),
  goodsReceipt: (id: string) => request<GoodsReceipt>(`/api/goods-receipts/${id}`),
  openPurchaseOrders: () => request<DocumentLink[]>('/api/goods-receipts/open-orders'),
  createGoodsReceipt: (g: UpsertGoodsReceipt) => request<GoodsReceipt>('/api/goods-receipts', { method: 'POST', body: json(g) }),
  updateGoodsReceipt: (id: string, g: UpsertGoodsReceipt) =>
    request<GoodsReceipt>(`/api/goods-receipts/${id}`, { method: 'PUT', body: json(g) }),
  deleteGoodsReceipt: (id: string) => request<void>(`/api/goods-receipts/${id}`, { method: 'DELETE' }),
  submitGoodsReceipt: (id: string) => request<GoodsReceipt>(`/api/goods-receipts/${id}/submit`, { method: 'POST' }),
  cancelGoodsReceipt: (id: string) => request<GoodsReceipt>(`/api/goods-receipts/${id}/cancel`, { method: 'POST' }),
  incomingInspections: (f: { status?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<GoodsReceiptSummary>>(`/api/incoming-inspections${qs({ ...f, pageSize: 25 })}`),
  incomingInspection: (id: string) => request<GoodsReceipt>(`/api/incoming-inspections/${id}`),
  recordInspection: (id: string, r: RecordInspection) =>
    request<GoodsReceipt>(`/api/incoming-inspections/${id}`, { method: 'PUT', body: json(r) }),
  storeCreditNotes: (f: { status?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<StoreCreditNoteSummary>>(`/api/store-credit-notes${qs({ ...f, pageSize: 25 })}`),
  storeCreditNote: (id: string) => request<StoreCreditNote>(`/api/store-credit-notes/${id}`),
  creditableReceipts: () => request<CreditableReceipt[]>('/api/store-credit-notes/open-receipts'),
  creditableLines: (goodsReceiptId: string) => request<CreditableLine[]>(`/api/store-credit-notes/receipt-lines/${goodsReceiptId}`),
  createStoreCreditNote: (s: UpsertStoreCreditNote) => request<StoreCreditNote>('/api/store-credit-notes', { method: 'POST', body: json(s) }),
  updateStoreCreditNote: (id: string, s: UpsertStoreCreditNote) =>
    request<StoreCreditNote>(`/api/store-credit-notes/${id}`, { method: 'PUT', body: json(s) }),
  deleteStoreCreditNote: (id: string) => request<void>(`/api/store-credit-notes/${id}`, { method: 'DELETE' }),
  submitStoreCreditNote: (id: string) => request<StoreCreditNote>(`/api/store-credit-notes/${id}/submit`, { method: 'POST' }),
  cancelStoreCreditNote: (id: string) => request<StoreCreditNote>(`/api/store-credit-notes/${id}/cancel`, { method: 'POST' }),
  purchaseBills: (f: { status?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<PurchaseBillSummary>>(`/api/purchase-bills${qs({ ...f, pageSize: 25 })}`),
  purchaseBill: (id: string) => request<PurchaseBill>(`/api/purchase-bills/${id}`),
  billableLines: (vendorId: string) => request<BillableLine[]>(`/api/purchase-bills/billable${qs({ vendorId })}`),
  createPurchaseBill: (b: UpsertPurchaseBill) => request<PurchaseBill>('/api/purchase-bills', { method: 'POST', body: json(b) }),
  updatePurchaseBill: (id: string, b: UpsertPurchaseBill) => request<PurchaseBill>(`/api/purchase-bills/${id}`, { method: 'PUT', body: json(b) }),
  deletePurchaseBill: (id: string) => request<void>(`/api/purchase-bills/${id}`, { method: 'DELETE' }),
  submitPurchaseBill: (id: string) => request<PurchaseBill>(`/api/purchase-bills/${id}/submit`, { method: 'POST' }),
  cancelPurchaseBill: (id: string) => request<PurchaseBill>(`/api/purchase-bills/${id}/cancel`, { method: 'POST' }),
  debitNotes: (f: { status?: string; kind?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<DebitNoteSummary>>(`/api/debit-notes${qs({ ...f, pageSize: 25 })}`),
  debitNote: (id: string) => request<DebitNote>(`/api/debit-notes/${id}`),
  debitableLines: (vendorId: string, kind: DebitNoteKind) => request<DebitableLine[]>(`/api/debit-notes/debitable${qs({ vendorId, kind })}`),
  createDebitNote: (d: UpsertDebitNote) => request<DebitNote>('/api/debit-notes', { method: 'POST', body: json(d) }),
  updateDebitNote: (id: string, d: UpsertDebitNote) => request<DebitNote>(`/api/debit-notes/${id}`, { method: 'PUT', body: json(d) }),
  deleteDebitNote: (id: string) => request<void>(`/api/debit-notes/${id}`, { method: 'DELETE' }),
  submitDebitNote: (id: string) => request<DebitNote>(`/api/debit-notes/${id}/submit`, { method: 'POST' }),
  cancelDebitNote: (id: string) => request<DebitNote>(`/api/debit-notes/${id}/cancel`, { method: 'POST' }),
  subcontractOrders: (f: { open?: boolean; search?: string; page?: number } = {}) =>
    request<PagedResult<SubcontractOrderSummary>>(`/api/subcontract-orders${qs({ ...f, open: f.open ? 'true' : undefined, pageSize: f.open ? 100 : 25 })}`),
  subcontractOrder: (id: string) => request<SubcontractOrder>(`/api/subcontract-orders/${id}`),
  subcontractChallans: (f: { status?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<SubcontractChallanSummary>>(`/api/subcontract-challans${qs({ ...f, pageSize: 25 })}`),
  subcontractChallan: (id: string) => request<SubcontractChallan>(`/api/subcontract-challans/${id}`),
  createSubcontractChallan: (c: UpsertSubcontractChallan) =>
    request<SubcontractChallan>('/api/subcontract-challans', { method: 'POST', body: json(c) }),
  updateSubcontractChallan: (id: string, c: UpsertSubcontractChallan) =>
    request<SubcontractChallan>(`/api/subcontract-challans/${id}`, { method: 'PUT', body: json(c) }),
  deleteSubcontractChallan: (id: string) => request<void>(`/api/subcontract-challans/${id}`, { method: 'DELETE' }),
  submitSubcontractChallan: (id: string) => request<SubcontractChallan>(`/api/subcontract-challans/${id}/submit`, { method: 'POST' }),
  cancelSubcontractChallan: (id: string) => request<SubcontractChallan>(`/api/subcontract-challans/${id}/cancel`, { method: 'POST' }),
  approvalTypes: () => request<ApprovalType[]>('/api/approvals/types'),
  pendingApprovals: (type = '') => request<PendingApproval[]>(`/api/approvals/pending${qs({ type })}`),
  approve: (type: string, id: string) => request<ApprovalResult>(`/api/approvals/${type}/${id}/approve`, { method: 'POST' }),
  reject: (type: string, id: string, reason: string) =>
    request<ApprovalResult>(`/api/approvals/${type}/${id}/reject`, { method: 'POST', body: json({ reason }) }),

  workOrders: (f: { status?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<WorkOrderSummary>>(`/api/work-orders${qs({ ...f, pageSize: 25 })}`),
  workOrder: (id: string) => request<WorkOrder>(`/api/work-orders/${id}`),
  workOrderPrint: (id: string, format: string | null = null) => request<DocumentPrint>(`/api/work-orders/${id}/print${qs({ format })}`),
  createWorkOrder: (w: UpsertWorkOrder) => request<WorkOrder>('/api/work-orders', { method: 'POST', body: json(w) }),
  updateWorkOrder: (id: string, w: UpsertWorkOrder) => request<WorkOrder>(`/api/work-orders/${id}`, { method: 'PUT', body: json(w) }),
  deleteWorkOrder: (id: string) => request<void>(`/api/work-orders/${id}`, { method: 'DELETE' }),
  submitWorkOrder: (id: string) => request<WorkOrder>(`/api/work-orders/${id}/submit`, { method: 'POST' }),
  cancelWorkOrder: (id: string) => request<WorkOrder>(`/api/work-orders/${id}/cancel`, { method: 'POST' }),

  deliveryChallans: (f: { status?: string; toInvoice?: boolean; search?: string; page?: number } = {}) =>
    request<PagedResult<DeliveryChallanSummary>>(
      `/api/delivery-challans${qs({ ...f, toInvoice: f.toInvoice ? 'true' : undefined, pageSize: f.toInvoice ? 100 : 25 })}`),
  deliveryChallan: (id: string) => request<DeliveryChallan>(`/api/delivery-challans/${id}`),
  createDeliveryChallan: (c: UpsertDeliveryChallan) => request<DeliveryChallan>('/api/delivery-challans', { method: 'POST', body: json(c) }),
  updateDeliveryChallan: (id: string, c: UpsertDeliveryChallan) =>
    request<DeliveryChallan>(`/api/delivery-challans/${id}`, { method: 'PUT', body: json(c) }),
  deleteDeliveryChallan: (id: string) => request<void>(`/api/delivery-challans/${id}`, { method: 'DELETE' }),
  submitDeliveryChallan: (id: string) => request<DeliveryChallan>(`/api/delivery-challans/${id}/submit`, { method: 'POST' }),
  cancelDeliveryChallan: (id: string) => request<DeliveryChallan>(`/api/delivery-challans/${id}/cancel`, { method: 'POST' }),
  proformaInvoices: (f: { status?: string; customerPoId?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<ProformaInvoiceSummary>>(`/api/proforma-invoices${qs({ ...f, pageSize: 25 })}`),
  proformaInvoice: (id: string) => request<ProformaInvoice>(`/api/proforma-invoices/${id}`),
  createProformaInvoice: (p: UpsertProformaInvoice) => request<ProformaInvoice>('/api/proforma-invoices', { method: 'POST', body: json(p) }),
  updateProformaInvoice: (id: string, p: UpsertProformaInvoice) =>
    request<ProformaInvoice>(`/api/proforma-invoices/${id}`, { method: 'PUT', body: json(p) }),
  deleteProformaInvoice: (id: string) => request<void>(`/api/proforma-invoices/${id}`, { method: 'DELETE' }),
  issueProformaInvoice: (id: string) => request<ProformaInvoice>(`/api/proforma-invoices/${id}/submit`, { method: 'POST' }),
  cancelProformaInvoice: (id: string) => request<ProformaInvoice>(`/api/proforma-invoices/${id}/cancel`, { method: 'POST' }),

  currencies: (activeOnly = false) => request<Currency[]>(`/api/currencies${qs({ activeOnly: activeOnly ? 'true' : undefined })}`),
  createCurrency: (c: { code: string; name: string; symbol: string | null; isActive: boolean }) =>
    request<Currency>('/api/currencies', { method: 'POST', body: json(c) }),
  updateCurrency: (id: string, c: { code: string; name: string; symbol: string | null; isActive: boolean }) =>
    request<Currency>(`/api/currencies/${id}`, { method: 'PUT', body: json(c) }),
  deleteCurrency: (id: string) => request<void>(`/api/currencies/${id}`, { method: 'DELETE' }),
  currencyRates: (id: string) => request<CurrencyRate[]>(`/api/currencies/${id}/rates`),
  setCurrencyRate: (id: string, rateDate: string | null, rate: number) =>
    request<CurrencyRate>(`/api/currencies/${id}/rates`, { method: 'POST', body: json({ rateDate, rate }) }),
  deleteCurrencyRate: (id: string, rateId: string) => request<void>(`/api/currencies/${id}/rates/${rateId}`, { method: 'DELETE' }),
  labourWorkOrders: (f: { status?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<LabourWorkOrderSummary>>(`/api/labour-work-orders${qs({ ...f, pageSize: 25 })}`),
  labourWorkOrder: (id: string) => request<LabourWorkOrder>(`/api/labour-work-orders/${id}`),
  createLabourWorkOrder: (o: UpsertLabourWorkOrder) => request<LabourWorkOrder>('/api/labour-work-orders', { method: 'POST', body: json(o) }),
  updateLabourWorkOrder: (id: string, o: UpsertLabourWorkOrder) =>
    request<LabourWorkOrder>(`/api/labour-work-orders/${id}`, { method: 'PUT', body: json(o) }),
  deleteLabourWorkOrder: (id: string) => request<void>(`/api/labour-work-orders/${id}`, { method: 'DELETE' }),
  submitLabourWorkOrder: (id: string) => request<LabourWorkOrder>(`/api/labour-work-orders/${id}/submit`, { method: 'POST' }),
  cancelLabourWorkOrder: (id: string) => request<LabourWorkOrder>(`/api/labour-work-orders/${id}/cancel`, { method: 'POST' }),
  labourChallans: (f: { status?: string; search?: string; page?: number; toInvoice?: boolean } = {}) =>
    request<PagedResult<LabourChallanSummary>>(`/api/labour-challans${qs({ ...f, toInvoice: f.toInvoice ? 'true' : undefined, pageSize: 25 })}`),
  labourChallan: (id: string) => request<LabourChallan>(`/api/labour-challans/${id}`),
  createLabourChallan: (c: UpsertLabourChallan) => request<LabourChallan>('/api/labour-challans', { method: 'POST', body: json(c) }),
  updateLabourChallan: (id: string, c: UpsertLabourChallan) => request<LabourChallan>(`/api/labour-challans/${id}`, { method: 'PUT', body: json(c) }),
  deleteLabourChallan: (id: string) => request<void>(`/api/labour-challans/${id}`, { method: 'DELETE' }),
  submitLabourChallan: (id: string) => request<LabourChallan>(`/api/labour-challans/${id}/submit`, { method: 'POST' }),
  cancelLabourChallan: (id: string) => request<LabourChallan>(`/api/labour-challans/${id}/cancel`, { method: 'POST' }),
  labourInvoices: (f: { status?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<LabourInvoiceSummary>>(`/api/labour-invoices${qs({ ...f, pageSize: 25 })}`),
  labourInvoice: (id: string) => request<LabourInvoice>(`/api/labour-invoices/${id}`),
  createLabourInvoice: (i: UpsertLabourInvoice) => request<LabourInvoice>('/api/labour-invoices', { method: 'POST', body: json(i) }),
  updateLabourInvoice: (id: string, i: UpsertLabourInvoice) => request<LabourInvoice>(`/api/labour-invoices/${id}`, { method: 'PUT', body: json(i) }),
  deleteLabourInvoice: (id: string) => request<void>(`/api/labour-invoices/${id}`, { method: 'DELETE' }),
  submitLabourInvoice: (id: string) => request<LabourInvoice>(`/api/labour-invoices/${id}/submit`, { method: 'POST' }),
  cancelLabourInvoice: (id: string) => request<LabourInvoice>(`/api/labour-invoices/${id}/cancel`, { method: 'POST' }),
  creditNotes: (f: { status?: string; kind?: string; search?: string; page?: number } = {}) =>
    request<PagedResult<CreditNoteSummary>>(`/api/credit-notes${qs({ ...f, pageSize: 25 })}`),
  creditNote: (id: string) => request<CreditNote>(`/api/credit-notes/${id}`),
  creditNoteSources: (customerId: string, salesInvoiceId?: string | null) =>
    request<CreditNoteSourceLine[]>(`/api/credit-notes/creditable${qs({ customerId, salesInvoiceId: salesInvoiceId ?? undefined })}`),
  createCreditNote: (d: UpsertCreditNote) => request<CreditNote>('/api/credit-notes', { method: 'POST', body: json(d) }),
  updateCreditNote: (id: string, d: UpsertCreditNote) => request<CreditNote>(`/api/credit-notes/${id}`, { method: 'PUT', body: json(d) }),
  deleteCreditNote: (id: string) => request<void>(`/api/credit-notes/${id}`, { method: 'DELETE' }),
  submitCreditNote: (id: string) => request<CreditNote>(`/api/credit-notes/${id}/submit`, { method: 'POST' }),
  cancelCreditNote: (id: string) => request<CreditNote>(`/api/credit-notes/${id}/cancel`, { method: 'POST' }),
  /** The rate an invoice of that date uses: the latest on or before it. */
  currencyRateOn: (code: string, date: string) =>
    request<{ code: string; date: string; rate: number | null; rateDate: string | null }>(`/api/currencies/rate${qs({ code, date })}`),
  salesInvoices: (f: { status?: string; search?: string; page?: number; type?: string } = {}) =>
    request<PagedResult<SalesInvoiceSummary>>(`/api/sales-invoices${qs({ ...f, pageSize: 25 })}`),
  salesInvoice: (id: string) => request<SalesInvoice>(`/api/sales-invoices/${id}`),
  /** format: null = the usual one, 'built-in', or a print template id. */
  invoicePrint: (id: string, format: string | null = null) => request<InvoicePrint>(`/api/sales-invoices/${id}/print${qs({ format })}`),
  createSalesInvoice: (i: UpsertSalesInvoice) => request<SalesInvoice>('/api/sales-invoices', { method: 'POST', body: json(i) }),
  updateSalesInvoice: (id: string, i: UpsertSalesInvoice) =>
    request<SalesInvoice>(`/api/sales-invoices/${id}`, { method: 'PUT', body: json(i) }),
  deleteSalesInvoice: (id: string) => request<void>(`/api/sales-invoices/${id}`, { method: 'DELETE' }),
  submitSalesInvoice: (id: string) => request<SalesInvoice>(`/api/sales-invoices/${id}/submit`, { method: 'POST' }),
  cancelSalesInvoice: (id: string) => request<SalesInvoice>(`/api/sales-invoices/${id}/cancel`, { method: 'POST' }),

  // organizationId: null = the signed-in organization; another one only for a platform admin.
  printSetup: (organizationId: string | null = null) => request<PrintSetup>(`/api/print-templates/setup${qs({ organizationId })}`),
  printTemplates: (pageKey: PrintPageKey, organizationId: string | null = null) =>
    request<PrintTemplateSummary[]>(`/api/print-templates${qs({ pageKey, organizationId })}`),
  printTemplate: (id: string, organizationId: string | null = null) =>
    request<PrintTemplate>(`/api/print-templates/${id}${qs({ organizationId })}`),
  printTemplateStarter: (pageKey: PrintPageKey) =>
    request<{ pageKey: PrintPageKey; body: string }>(`/api/print-templates/starter${qs({ pageKey })}`),
  createPrintTemplate: (t: { pageKey: PrintPageKey; name: string; body: string; makeDefault: boolean }, organizationId: string | null = null) =>
    request<PrintTemplate>(`/api/print-templates${qs({ organizationId })}`, { method: 'POST', body: json(t) }),
  /** Saves a new version (the result has a new id). */
  updatePrintTemplate: (id: string, t: { name: string; body: string }, organizationId: string | null = null) =>
    request<PrintTemplate>(`/api/print-templates/${id}${qs({ organizationId })}`, { method: 'PUT', body: json(t) }),
  setDefaultPrintTemplate: (id: string, organizationId: string | null = null) =>
    request<PrintTemplate>(`/api/print-templates/${id}/default${qs({ organizationId })}`, { method: 'POST' }),
  useBuiltInPrint: (pageKey: PrintPageKey, organizationId: string | null = null) =>
    request<void>(`/api/print-templates/use-built-in${qs({ pageKey, organizationId })}`, { method: 'POST' }),
  archivePrintTemplate: (id: string, organizationId: string | null = null) =>
    request<void>(`/api/print-templates/${id}${qs({ organizationId })}`, { method: 'DELETE' }),
  /** documentId: one of the signed-in organization's documents of the page; null = sample data. */
  previewPrintTemplate: (p: { pageKey: PrintPageKey; body: string; documentId: string | null }, organizationId: string | null = null) =>
    request<RenderedTemplate>(`/api/print-templates/preview${qs({ organizationId })}`, { method: 'POST', body: json(p) }),

  stockDetails: (f: { search?: string; itemType?: string; attention?: boolean; page?: number } = {}) =>
    request<PagedResult<StockDetailsRow>>(`/api/stock/details${qs({ ...f, pageSize: 50 })}`),
  stockItemDetails: (productId: string) => request<StockItemDetails>(`/api/stock/details/${productId}`),

  pages: () => request<PageDto[]>('/api/master/pages'),
  roles: () => request<RoleDto[]>('/api/roles'),
  assignableRoles: () => request<RoleDto[]>('/api/roles/assignable'),
  users: () => request<OrgUser[]>('/api/users'),
  /** Master › Active Sessions: everyone signed in to the organization. */
  orgSessions: (search = '', page = 1) =>
    request<PagedResult<OrgSession>>(`/api/sessions?page=${page}&pageSize=25${search ? `&search=${encodeURIComponent(search)}` : ''}`),
  revokeOrgSession: (id: string) => request<void>(`/api/sessions/${id}`, { method: 'DELETE' }),
  revokeUserSessions: (userId: string) => request<{ revoked: number }>(`/api/sessions/revoke-user/${userId}`, { method: 'POST' }),
  revokeEveryone: () => request<{ revoked: number }>('/api/sessions/revoke-everyone', { method: 'POST' }),
  createUser: (u: { email: string; fullName: string; password: string; role: string }) =>
    request<OrgUser>('/api/users', { method: 'POST', body: json(u) }),
  changeRole: (id: string, role: string) =>
    request<OrgUser>(`/api/users/${id}/role`, { method: 'PUT', body: json({ role }) }),
  deleteUser: (id: string) => request<void>(`/api/users/${id}`, { method: 'DELETE' }),
  userRights: (id: string) => request<UserRights>(`/api/master/users/${id}/rights`),
  setUserRights: (id: string, items: SetRightsItem[]) =>
    request<UserRights>(`/api/master/users/${id}/rights`, { method: 'PUT', body: json({ items }) }),
  roleRights: (roleId: number) => request<RoleRights>(`/api/master/roles/${roleId}/rights`),
  setRoleRights: (roleId: number, items: SetRightsItem[]) =>
    request<RoleRights>(`/api/master/roles/${roleId}/rights`, { method: 'PUT', body: json({ items }) }),
};
