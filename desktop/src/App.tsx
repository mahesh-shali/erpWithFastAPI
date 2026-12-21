import { Navigate, Route, Routes } from 'react-router-dom';
import { PermissionsProvider, RequirePage } from './auth/PermissionsContext';
import { PrivateRoute } from './auth/PrivateRoute';
import { Layout } from './components/Layout';
import { AnalyticsPage } from './pages/AnalyticsPage';
import { DevicesPage } from './pages/account/DevicesPage';
import { ComingSoonRoute } from './pages/ComingSoonPage';
import { StoresPage, UomsPage } from './pages/inventory/MasterPages';
import { StockEntriesPage, StockEntryPage } from './pages/inventory/StockEntryPages';
import { StockLedgerPage, StockPositionPage } from './pages/inventory/StockReportPages';
import { BankAccountsPage, BankTransactionsPage } from './pages/accounts/BankPages';
import { ExpenseBillPage, ExpenseBillsPage } from './pages/accounts/ExpenseBillPages';
import { JournalVoucherPage, JournalVouchersPage } from './pages/accounts/JournalPages';
import { LedgerPage } from './pages/accounts/LedgerPage';
import { ExcelUploadPage } from './pages/master/ExcelUploadPage';
import { BalanceSheetPage, ProfitAndLossPage } from './pages/accounts/StatementPages';
import { PaymentPage, PaymentsPage, ReceiptPage, ReceiptsPage } from './pages/accounts/MoneyPages';
import { Gstr1Page, TallyUploadPage } from './pages/reports/GstReturnPages';
import { StockDetailsPage, StockItemDetailsPage } from './pages/inventory/StockDetailsPages';
import { WorkOrderPage, WorkOrdersPage } from './pages/production/WorkOrderPages';
import { BomPage, BomsPage } from './pages/production/BomPages';
import { PurchaseOrderPage, PurchaseOrdersPage } from './pages/purchase/PurchaseOrderPages';
import { GoodsReceiptPage, GoodsReceiptsPage } from './pages/purchase/GoodsReceiptPages';
import { StoreCreditNotePage, StoreCreditNotesPage } from './pages/purchase/StoreCreditNotePages';
import { PurchaseBillPage, PurchaseBillsPage } from './pages/purchase/PurchaseBillPages';
import { DebitNotePage, DebitNotesPage } from './pages/purchase/DebitNotePages';
import { SubcontractChallanPage, SubcontractChallansPage, SubcontractOrderPage, SubcontractOrdersPage } from './pages/purchase/SubcontractPages';
import { IncomingInspectionPage, IncomingInspectionsPage } from './pages/inspection/IncomingInspectionPages';
import { AuthorisationPage } from './pages/planning/AuthorisationPage';
import { CustomerPoPage, CustomerPosPage } from './pages/sales/CustomerPoPages';
import { QuotationPage, QuotationsPage } from './pages/sales/QuotationPages';
import { DeliveryChallanPage, DeliveryChallansPage } from './pages/sales/DeliveryChallanPages';
import { InvoicePrintPage, SalesInvoicePage, SalesInvoicesPage } from './pages/sales/InvoicePages';
import { DashboardPage } from './pages/DashboardPage';
import { DocumentPrintPage } from './pages/DocumentPrintPage';
import { AssistantPage, CustomersPage, OrdersPage, ProductsPage, VendorsPage } from './pages/DataPages';
import { LoginPage } from './pages/LoginPage';
import { MessagesPage } from './pages/MessagesPage';
import { RoleRightsPage } from './pages/master/RoleRightsPage';
import { UserRightsPage } from './pages/master/UserRightsPage';
import { SessionsPage } from './pages/master/SessionsPage';
import { UsersPage } from './pages/master/UsersPage';
import { ChecklistsPage } from './pages/master/ChecklistsPage';
import { CurrenciesPage } from './pages/master/CurrenciesPage';
import { CategoriesPage, HsnCodesPage } from './pages/master/ItemMasterPages';
import { MaterialsPage, ProcessesPage } from './pages/master/EngineeringPages';
import { RejectionReasonsPage, TermsPage } from './pages/master/GeneralMasterPages';
import { MachinesPage } from './pages/maintenance/MachinesPage';
import { EnquiriesPage, EnquiryPage } from './pages/sales/EnquiryPages';
import { LeadPage, LeadsPage } from './pages/sales/LeadPages';
import { CreditNotePage, CreditNotePrintPage, CreditNotesPage } from './pages/sales/CreditNotePages';
import {
  LabourChallanPage, LabourChallansPage, LabourInvoicePage, LabourInvoicePrintPage, LabourInvoicesPage, LabourWorkOrderPage, LabourWorkOrdersPage,
} from './pages/sales/LabourPages';
import { ProformaInvoicePage, ProformaInvoicesPage, ProformaPrintPage } from './pages/sales/ProformaPages';
import { SettingsPage } from './pages/settings/SettingsPage';

/**
 * Flat URLs used by V.SMART ERP (and old bookmarks) redirect to their place in this app's menu,
 * so users coming from that system can keep typing the paths they know.
 */
const LEGACY_ALIASES: [string, string][] = [
  ['dashboard', '/'],
  ['user', '/master/users'],
  ['userrights', '/master/user-rights'],
  ['customer', '/master/customers'],
  ['vendor', '/master/vendors'],
  ['uom', '/master/uom'],
  ['stores', '/master/stores'],
  ['production/plan', '/planning/production-plan'],
  // Products became Items (Master › Inventory › Items)
  ['master/products', '/master/items'],
];

/**
 * Routes match the `route` of each page in the Pages master; RequirePage checks canRead (the API re-checks).
 * Pages without a screen yet fall through to ComingSoonRoute.
 */
export default function App() {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      {/* Print layouts: no menu or top bar, so the page prints as a clean A4 document. */}
      <Route path="/sales/invoices/:id/print" element={
        <PrivateRoute><PermissionsProvider><RequirePage page="sales-invoices"><InvoicePrintPage /></RequirePage></PermissionsProvider></PrivateRoute>
      } />
      <Route path="/sales/labour-work-invoices/:id/print" element={
        <PrivateRoute><PermissionsProvider><RequirePage page="labour-work-invoices"><LabourInvoicePrintPage /></RequirePage></PermissionsProvider></PrivateRoute>
      } />
      <Route path="/sales/credit-notes/:id/print" element={
        <PrivateRoute><PermissionsProvider><RequirePage page="credit-notes"><CreditNotePrintPage /></RequirePage></PermissionsProvider></PrivateRoute>
      } />
      <Route path="/sales/proforma-invoices/:id/print" element={
        <PrivateRoute><PermissionsProvider><RequirePage page="proforma-invoices"><ProformaPrintPage /></RequirePage></PermissionsProvider></PrivateRoute>
      } />
      <Route path="/sales/customer-po/:id/print" element={
        <PrivateRoute><PermissionsProvider><RequirePage page="customer-pos"><DocumentPrintPage kind="customer-pos" /></RequirePage></PermissionsProvider></PrivateRoute>
      } />
      <Route path="/production/work-orders/:id/print" element={
        <PrivateRoute><PermissionsProvider><RequirePage page="work-orders"><DocumentPrintPage kind="work-orders" /></RequirePage></PermissionsProvider></PrivateRoute>
      } />
      <Route element={<PrivateRoute><PermissionsProvider><Layout /></PermissionsProvider></PrivateRoute>}>
        <Route index element={<RequirePage page="dashboard"><DashboardPage /></RequirePage>} />
        <Route path="analytics" element={<RequirePage page="analytics"><AnalyticsPage /></RequirePage>} />
        <Route path="assistant" element={<RequirePage page="ai-chat"><AssistantPage /></RequirePage>} />
        <Route path="messages" element={<RequirePage page="messages"><MessagesPage /></RequirePage>} />
        {/* Own account settings: every signed-in user. The Users tab checks "settings-users" itself. */}
        <Route path="settings/:tab?" element={<SettingsPage />} />
        <Route path="account/devices" element={<DevicesPage />} />
        <Route path="master/users" element={<RequirePage page="master-users"><UsersPage /></RequirePage>} />
        <Route path="master/user-rights" element={<RequirePage page="master-user-rights"><UserRightsPage /></RequirePage>} />
        <Route path="master/sessions" element={<RequirePage page="sessions"><SessionsPage /></RequirePage>} />
        <Route path="master/role-rights" element={<RequirePage page="master-role-rights"><RoleRightsPage /></RequirePage>} />
        <Route path="master/customers" element={<RequirePage page="customers"><CustomersPage /></RequirePage>} />
        <Route path="master/vendors" element={<RequirePage page="vendors"><VendorsPage /></RequirePage>} />
        <Route path="master/items" element={<RequirePage page="products"><ProductsPage /></RequirePage>} />
        {/* The Pages master moved into Settings; old links and bookmarks land on its tab. */}
        <Route path="master/pages" element={<Navigate to="/settings/pages" replace />} />
        <Route path="sales/orders" element={<RequirePage page="orders"><OrdersPage /></RequirePage>} />
        {/* Sales flow: Customer P.O. -> Work Order -> Sales Invoice */}
        <Route path="sales/leads" element={<RequirePage page="leads"><LeadsPage /></RequirePage>} />
        <Route path="sales/leads/:id" element={<RequirePage page="leads"><LeadPage /></RequirePage>} />
        <Route path="sales/enquiries" element={<RequirePage page="enquiries"><EnquiriesPage /></RequirePage>} />
        <Route path="sales/enquiries/:id" element={<RequirePage page="enquiries"><EnquiryPage /></RequirePage>} />
        <Route path="sales/quotations" element={<RequirePage page="quotations"><QuotationsPage /></RequirePage>} />
        <Route path="sales/quotations/:id" element={<RequirePage page="quotations"><QuotationPage /></RequirePage>} />
        <Route path="sales/customer-po" element={<RequirePage page="customer-pos"><CustomerPosPage /></RequirePage>} />
        <Route path="sales/customer-po/:id" element={<RequirePage page="customer-pos"><CustomerPoPage /></RequirePage>} />
        <Route path="sales/proforma-invoices" element={<RequirePage page="proforma-invoices"><ProformaInvoicesPage /></RequirePage>} />
        <Route path="sales/credit-notes" element={<RequirePage page="credit-notes"><CreditNotesPage /></RequirePage>} />
        <Route path="sales/labour-work-orders" element={<RequirePage page="labour-work-orders"><LabourWorkOrdersPage /></RequirePage>} />
        <Route path="sales/labour-work-orders/:id" element={<RequirePage page="labour-work-orders"><LabourWorkOrderPage /></RequirePage>} />
        <Route path="sales/labour-challans" element={<RequirePage page="labour-challans"><LabourChallansPage /></RequirePage>} />
        <Route path="sales/labour-challans/:id" element={<RequirePage page="labour-challans"><LabourChallanPage /></RequirePage>} />
        <Route path="sales/labour-work-invoices" element={<RequirePage page="labour-work-invoices"><LabourInvoicesPage /></RequirePage>} />
        <Route path="sales/labour-work-invoices/:id" element={<RequirePage page="labour-work-invoices"><LabourInvoicePage /></RequirePage>} />
        <Route path="sales/credit-notes/:id" element={<RequirePage page="credit-notes"><CreditNotePage /></RequirePage>} />
        <Route path="sales/proforma-invoices/:id" element={<RequirePage page="proforma-invoices"><ProformaInvoicePage /></RequirePage>} />
        <Route path="sales/delivery-challans" element={<RequirePage page="delivery-challans"><DeliveryChallansPage /></RequirePage>} />
        <Route path="sales/delivery-challans/:id" element={<RequirePage page="delivery-challans"><DeliveryChallanPage /></RequirePage>} />
        {/* Procure-to-pay: Purchase Order -> GRN -> (Store Credit Note -> Purchase Bill: ROADMAP.md) */}
        <Route path="purchase/orders" element={<RequirePage page="purchase-orders"><PurchaseOrdersPage /></RequirePage>} />
        <Route path="purchase/orders/:id" element={<RequirePage page="purchase-orders"><PurchaseOrderPage /></RequirePage>} />
        <Route path="purchase/grn" element={<RequirePage page="goods-receipts"><GoodsReceiptsPage /></RequirePage>} />
        <Route path="purchase/grn/:id" element={<RequirePage page="goods-receipts"><GoodsReceiptPage /></RequirePage>} />
        <Route path="purchase/store-credit-notes" element={<RequirePage page="store-credit-notes"><StoreCreditNotesPage /></RequirePage>} />
        <Route path="purchase/store-credit-notes/:id" element={<RequirePage page="store-credit-notes"><StoreCreditNotePage /></RequirePage>} />
        <Route path="purchase/bills" element={<RequirePage page="purchase-bills"><PurchaseBillsPage /></RequirePage>} />
        <Route path="purchase/bills/:id" element={<RequirePage page="purchase-bills"><PurchaseBillPage /></RequirePage>} />
        <Route path="purchase/debit-notes" element={<RequirePage page="debit-notes"><DebitNotesPage /></RequirePage>} />
        <Route path="purchase/debit-notes/:id" element={<RequirePage page="debit-notes"><DebitNotePage /></RequirePage>} />
        <Route path="purchase/subcontract-orders" element={<RequirePage page="subcontract-orders"><SubcontractOrdersPage /></RequirePage>} />
        <Route path="purchase/subcontract-orders/:id" element={<RequirePage page="subcontract-orders"><SubcontractOrderPage /></RequirePage>} />
        <Route path="purchase/subcontract-challans" element={<RequirePage page="subcontract-challans"><SubcontractChallansPage /></RequirePage>} />
        <Route path="purchase/subcontract-challans/:id" element={<RequirePage page="subcontract-challans"><SubcontractChallanPage /></RequirePage>} />
        <Route path="inspection/incoming" element={<RequirePage page="incoming-inspection"><IncomingInspectionsPage /></RequirePage>} />
        <Route path="inspection/incoming/:id" element={<RequirePage page="incoming-inspection"><IncomingInspectionPage /></RequirePage>} />
        <Route path="planning/authorisation" element={<RequirePage page="authorisation"><AuthorisationPage /></RequirePage>} />
        <Route path="production/work-orders" element={<RequirePage page="work-orders"><WorkOrdersPage /></RequirePage>} />
        <Route path="production/work-orders/:id" element={<RequirePage page="work-orders"><WorkOrderPage /></RequirePage>} />
        <Route path="production/bom" element={<RequirePage page="bill-of-materials"><BomsPage /></RequirePage>} />
        <Route path="production/bom/:id" element={<RequirePage page="bill-of-materials"><BomPage /></RequirePage>} />
        <Route path="sales/invoices" element={<RequirePage page="sales-invoices"><SalesInvoicesPage /></RequirePage>} />
        <Route path="sales/invoices/:id" element={<RequirePage page="sales-invoices"><SalesInvoicePage /></RequirePage>} />
        {/* Inventory */}
        <Route path="master/uom" element={<RequirePage page="uom"><UomsPage /></RequirePage>} />
        <Route path="master/categories" element={<RequirePage page="categories"><CategoriesPage /></RequirePage>} />
        <Route path="master/hsn-codes" element={<RequirePage page="hsn-codes"><HsnCodesPage /></RequirePage>} />
        <Route path="master/materials" element={<RequirePage page="materials"><MaterialsPage /></RequirePage>} />
        <Route path="master/processes" element={<RequirePage page="processes"><ProcessesPage /></RequirePage>} />
        <Route path="master/stores" element={<RequirePage page="stores"><StoresPage /></RequirePage>} />
        <Route path="master/checklists" element={<RequirePage page="checklists"><ChecklistsPage /></RequirePage>} />
        <Route path="master/terms" element={<RequirePage page="terms"><TermsPage /></RequirePage>} />
        <Route path="master/rejection-reasons" element={<RequirePage page="rejection-reasons"><RejectionReasonsPage /></RequirePage>} />
        <Route path="maintenance/machines" element={<RequirePage page="machines"><MachinesPage /></RequirePage>} />
        <Route path="master/excel-upload" element={<RequirePage page="master-upload"><ExcelUploadPage /></RequirePage>} />
        <Route path="master/currencies" element={<RequirePage page="currencies"><CurrenciesPage /></RequirePage>} />
        <Route path="inventory/stock-addition" element={<RequirePage page="stock-addition"><StockEntriesPage /></RequirePage>} />
        <Route path="inventory/stock-addition/:id" element={<RequirePage page="stock-addition"><StockEntryPage /></RequirePage>} />
        <Route path="inventory/stock-position" element={<RequirePage page="stock-position"><StockPositionPage /></RequirePage>} />
        <Route path="inventory/stock-details" element={<RequirePage page="stock-details"><StockDetailsPage /></RequirePage>} />
        <Route path="inventory/stock-details/:productId" element={<RequirePage page="stock-details"><StockItemDetailsPage /></RequirePage>} />
        <Route path="reports/stock" element={<RequirePage page="stock-report"><StockLedgerPage /></RequirePage>} />
        {/* Accounts */}
        <Route path="accounts/bank-accounts" element={<RequirePage page="bank-accounts"><BankAccountsPage /></RequirePage>} />
        <Route path="accounts/bank-transactions" element={<RequirePage page="bank-transactions"><BankTransactionsPage /></RequirePage>} />
        <Route path="cash-flow/receipts" element={<RequirePage page="receipts"><ReceiptsPage /></RequirePage>} />
        <Route path="cash-flow/receipts/:id" element={<RequirePage page="receipts"><ReceiptPage /></RequirePage>} />
        <Route path="cash-flow/payments" element={<RequirePage page="payments"><PaymentsPage /></RequirePage>} />
        <Route path="cash-flow/payments/:id" element={<RequirePage page="payments"><PaymentPage /></RequirePage>} />
        <Route path="accounts/journal-vouchers" element={<RequirePage page="journal-vouchers"><JournalVouchersPage /></RequirePage>} />
        <Route path="accounts/journal-vouchers/:id" element={<RequirePage page="journal-vouchers"><JournalVoucherPage /></RequirePage>} />
        <Route path="accounts/ledger" element={<RequirePage page="ledger"><LedgerPage /></RequirePage>} />
        <Route path="accounts/profit-and-loss" element={<RequirePage page="profit-and-loss"><ProfitAndLossPage /></RequirePage>} />
        <Route path="accounts/balance-sheet" element={<RequirePage page="balance-sheet"><BalanceSheetPage /></RequirePage>} />
        <Route path="accounts/expense-bills" element={<RequirePage page="expense-bills"><ExpenseBillsPage /></RequirePage>} />
        <Route path="accounts/expense-bills/:id" element={<RequirePage page="expense-bills"><ExpenseBillPage /></RequirePage>} />
        <Route path="reports/gstr1" element={<RequirePage page="gstr1"><Gstr1Page /></RequirePage>} />
        <Route path="reports/tally" element={<RequirePage page="tally-upload"><TallyUploadPage /></RequirePage>} />
        {LEGACY_ALIASES.map(([from, to]) => (
          <Route key={from} path={from} element={<Navigate to={to} replace />} />
        ))}
        <Route path="*" element={<ComingSoonRoute />} />
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}
