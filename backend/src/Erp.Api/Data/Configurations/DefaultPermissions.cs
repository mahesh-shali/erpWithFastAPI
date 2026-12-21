using Erp.Api.Domain;

namespace Erp.Api.Data.Configurations;

/// <summary>
/// Code-first seed for the 3-level side menu (Module > Group > Page) and the system-default
/// rights matrix per role. Change it here, then `make migration name=...` produces the SQL.
///
/// Rules: ids are permanent (rights rows reference page ids) - add new ids, never renumber.
/// SuperAdmin has no rows: it always has every right (enforced in effective_page_permissions()).
/// </summary>
public static class DefaultPermissions
{
    // ---------------- Level 1: modules ----------------
    // Module layout follows the V.SMART ERP module list. Keys are permanent; names and sort order may change.
    public static readonly MenuModule[] Modules =
    [
        new() { Id = 1,  Key = "master",         Name = "Master",                 Icon = "settings", SortOrder = 10 },
        new() { Id = 3,  Key = "sales",          Name = "Sales & Labour Work",    Icon = "cart",     SortOrder = 20 },
        new() { Id = 4,  Key = "purchase",       Name = "Purchase & Subcontract", Icon = "truck",    SortOrder = 30 },
        new() { Id = 10, Key = "planning",       Name = "Planning",               Icon = "calendar", SortOrder = 40 },
        new() { Id = 5,  Key = "production",     Name = "Production",             Icon = "factory",  SortOrder = 50 },
        new() { Id = 2,  Key = "inventory",      Name = "Inventory",              Icon = "box",      SortOrder = 60 },
        new() { Id = 6,  Key = "cash-flow",      Name = "Accounts",               Icon = "wallet",   SortOrder = 70 },
        new() { Id = 7,  Key = "inspection",     Name = "Inspection (QC)",        Icon = "check",    SortOrder = 80 },
        new() { Id = 11, Key = "maintenance",    Name = "Maintenance",            Icon = "wrench",   SortOrder = 90 },
        new() { Id = 8,  Key = "human-resource", Name = "HRMS",                   Icon = "people",   SortOrder = 100 },
        new() { Id = 9,  Key = "reports",        Name = "Reports",                Icon = "chart",    SortOrder = 110 },
    ];

    // ---------------- Level 2: groups (id = module * 100 + n) ----------------
    // Exception: 501 was created under Production and later moved to Planning; ids are permanent.
    public static readonly MenuGroup[] Groups =
    [
        G(101, 1, "master-users", "Users", 10),
        G(102, 1, "master-customers", "Customers", 20),
        G(103, 1, "master-vendors", "Vendors", 30),
        G(104, 1, "master-products", "Products", 40),
        G(106, 1, "master-inventory-setup", "Inventory", 45),
        G(107, 1, "master-general", "General", 47),
        G(108, 1, "master-engineering", "Engineering", 46),
        G(105, 1, "master-settings", "Settings", 50),
        G(201, 2, "inventory-stock-position", "Stock Position", 10),
        G(202, 2, "inventory-stock-addition", "Stock Movement", 20),
        G(301, 3, "sales-orders", "Orders", 10),
        G(302, 3, "sales-invoices", "Invoices", 20),
        G(303, 3, "sales-labour-work", "Labour Work", 30),
        G(304, 3, "sales-dispatch", "Dispatch", 40),
        G(401, 4, "purchase-orders", "Orders", 10),
        G(402, 4, "purchase-bills", "Bills", 20),
        G(403, 4, "purchase-subcontract", "Subcontract", 30),
        G(404, 4, "purchase-goods-receipt", "Goods Receipt", 40),
        G(501, 10, "production-planning", "Production Planning", 10),
        G(1002, 10, "planning-approvals", "Approvals", 5),
        G(1001, 10, "planning-material", "Material Planning", 20),
        G(502, 5, "production-work-orders", "Work Orders", 20),
        G(503, 5, "production-shop-floor", "Shop Floor", 30),
        G(504, 5, "production-engineering", "Engineering", 40),
        G(605, 6, "accounts-banking", "Banking", 5),
        G(601, 6, "cash-flow-receipts", "Receipts", 10),
        G(602, 6, "cash-flow-payments", "Payments", 20),
        G(603, 6, "accounts-vouchers", "Vouchers", 30),
        G(604, 6, "accounts-ledgers", "Ledgers", 40),
        G(606, 6, "accounts-statements", "Financial Statements", 50),
        G(701, 7, "inspection-incoming", "Incoming", 10),
        G(703, 7, "inspection-in-process", "In-Process", 15),
        G(702, 7, "inspection-quality", "Quality", 20),
        G(704, 7, "inspection-final", "Final", 30),
        G(1101, 11, "maintenance-machines", "Machines", 10),
        G(1102, 11, "maintenance-preventive", "Preventive", 20),
        G(1103, 11, "maintenance-breakdown", "Breakdown", 30),
        G(801, 8, "hr-employees", "Employees", 10),
        G(802, 8, "hr-attendance", "Attendance", 20),
        G(803, 8, "hr-payroll", "Payroll", 30),
        G(804, 8, "hr-leave", "Leave", 40),
        G(905, 9, "reports-analytics", "Analytics", 5),
        G(901, 9, "reports-sales", "Sales", 10),
        G(902, 9, "reports-inventory", "Inventory", 20),
        G(903, 9, "reports-production", "Production", 30),
        G(904, 9, "reports-purchase", "Purchase", 40),
        G(906, 9, "reports-gst", "GST & Tally", 50),
    ];

    // ---------------- Level 3: pages ----------------
    public static readonly Page[] Pages =
    [
        // top level (no module)
        P(1,  PageKeys.Dashboard,        "Dashboard",           "/",                          null, 10),
        P(5,  PageKeys.AiChat,           "AI Assistant",        "/assistant",                 null, 20),
        P(49, PageKeys.Messages,         "Messages",            "/messages",                  null, 25),
        // Rights-only entry (never in the menu: no V/R by default). W = may start chats with more senior roles.
        P(50, PageKeys.MessagesSenior,   "Message Senior Roles", "/messages/senior-roles",    null, 26),
        // Rights-only entry (never in the menu). U = may edit lower-role accounts in Settings > Users.
        P(51, PageKeys.SettingsUsers,    "Edit Users (Settings)", "/settings/users",          null, 27),
        // Master
        P(6,  PageKeys.MasterUsers,      "Users",               "/master/users",              101, 10),
        P(7,  PageKeys.MasterUserRights, "User Rights",         "/master/user-rights",        101, 20),
        P(8,  PageKeys.MasterRoleRights, "Role Rights",         "/master/role-rights",        101, 30),
        P(69, PageKeys.Sessions,         "Active Sessions",     "/master/sessions",           101, 40),
        P(2,  PageKeys.Customers,        "Customers",           "/master/customers",          102, 10),
        P(10, PageKeys.Vendors,          "Vendors",             "/master/vendors",            103, 10),
        // Items (key "products") moved from Master > Products to Master > Inventory; group 104 is kept, now empty.
        P(3,  PageKeys.Products,         "Items",               "/master/items",              106, 5),
        P(26, PageKeys.Uom,              "Units of Measure",    "/master/uom",                106, 10),
        P(27, PageKeys.Stores,           "Stores",              "/master/stores",             106, 20),
        P(65, PageKeys.Categories,       "Categories",          "/master/categories",         106, 30),
        P(66, PageKeys.HsnCodes,         "HSN / SAC Codes",     "/master/hsn-codes",          106, 40),
        P(67, PageKeys.Materials,        "Materials",           "/master/materials",          108, 10),
        P(68, PageKeys.Processes,        "Processes",           "/master/processes",          108, 20),
        P(9,  PageKeys.MasterPages,      "Pages",               "/master/pages",              105, 10),
        P(79, PageKeys.MasterUpload,     "Excel Upload",        "/master/excel-upload",       107, 5),
        P(62, PageKeys.Currencies,         "Currencies",           "/master/currencies",          107, 20),
        P(60, PageKeys.Checklists,       "Checklists",          "/master/checklists",         107, 10),
        P(70, PageKeys.Terms,            "Terms & Conditions",  "/master/terms",              107, 30),
        P(71, PageKeys.RejectionReasons, "Rejection Reasons",   "/master/rejection-reasons",  107, 40),
        // Sales & Labour Work
        P(58, PageKeys.Leads,              "Leads",                "/sales/leads",                301, 1),
        P(59, PageKeys.Enquiries,          "Customer Enquiries",   "/sales/enquiries",            301, 2),
        P(57, PageKeys.Quotations,         "Quotations",           "/sales/quotations",           301, 3),
        P(53, PageKeys.CustomerPos,        "Customer P.O.",        "/sales/customer-po",          301, 5),
        P(4,  PageKeys.Orders,             "Sales Orders",         "/sales/orders",               301, 10),
        P(61, PageKeys.ProformaInvoices,   "Proforma Invoices",    "/sales/proforma-invoices",    302, 5),
        P(13, PageKeys.SalesInvoices,      "Sales Invoices",       "/sales/invoices",             302, 10),
        P(63, PageKeys.CreditNotes,        "Credit Notes",         "/sales/credit-notes",         302, 20),
        P(28, PageKeys.LabourWorkOrders,   "Labour Work Orders",   "/sales/labour-work-orders",   303, 10),
        P(64, PageKeys.LabourChallans,     "Labour Delivery Challans", "/sales/labour-challans",  303, 15),
        P(29, PageKeys.LabourWorkInvoices, "Labour Work Invoices", "/sales/labour-work-invoices", 303, 20),
        P(30, PageKeys.DeliveryChallans,   "Delivery Challans",    "/sales/delivery-challans",    304, 10),
        // Purchase & Subcontract
        P(14, PageKeys.PurchaseOrders,      "Purchase Orders",      "/purchase/orders",               401, 10),
        P(15, PageKeys.PurchaseBills,       "Purchase Bills",       "/purchase/bills",                402, 10),
        P(56, PageKeys.DebitNotes,          "Debit Notes",          "/purchase/debit-notes",          402, 20),
        P(31, PageKeys.SubcontractOrders,   "Subcontract Orders",   "/purchase/subcontract-orders",   403, 10),
        P(32, PageKeys.SubcontractChallans, "Subcontract Challans", "/purchase/subcontract-challans", 403, 20),
        P(33, PageKeys.GoodsReceipts,       "Goods Receipt Notes",  "/purchase/grn",                  404, 10),
        P(55, PageKeys.StoreCreditNotes,    "Store Credit Notes",   "/purchase/store-credit-notes",   404, 20),
        // Planning
        P(16, PageKeys.ProductionPlan,   "Production Plan",       "/planning/production-plan", 501,  10, implemented: false),
        P(54, PageKeys.Authorisation,    "Authorisation",         "/planning/authorisation",   1002, 10),
        P(34, PageKeys.Mrp,              "Material Requirements", "/planning/mrp",             1001, 10, implemented: false),
        // Production
        P(17, PageKeys.WorkOrders,       "Work Orders",         "/production/work-orders",    502, 10),
        P(35, PageKeys.JobCards,         "Job Cards",           "/production/job-cards",      503, 10, implemented: false),
        P(36, PageKeys.BillOfMaterials,  "Bill of Materials",   "/production/bom",            504, 10),
        // Inventory
        P(11, PageKeys.StockPosition,    "Stock Position",      "/inventory/stock-position",  201, 10),
        P(52, PageKeys.StockDetails,     "Stock Details",       "/inventory/stock-details",   201, 20),
        P(12, PageKeys.StockAddition,    "Stock Entries",       "/inventory/stock-addition",  202, 10),
        // Accounts
        P(18, PageKeys.Receipts,         "Receipts",            "/cash-flow/receipts",        601, 10),
        P(19, PageKeys.Payments,         "Payments",            "/cash-flow/payments",        602, 10),
        P(74, PageKeys.BankAccounts,     "Bank Accounts",       "/accounts/bank-accounts",     605, 10),
        P(75, PageKeys.BankTransactions, "Bank Transactions",   "/accounts/bank-transactions", 605, 20),
        P(76, PageKeys.ExpenseBills,     "Expense Bills",       "/accounts/expense-bills",     602, 5),
        P(37, PageKeys.JournalVouchers,  "Journal Vouchers",    "/accounts/journal-vouchers", 603, 10),
        P(38, PageKeys.Ledger,           "General Ledger",      "/accounts/ledger",           604, 10),
        P(77, PageKeys.ProfitAndLoss,    "Profit & Loss",       "/accounts/profit-and-loss",  606, 10),
        P(78, PageKeys.BalanceSheet,     "Balance Sheet",       "/accounts/balance-sheet",    606, 20),
        // Inspection (QC)
        P(20, PageKeys.IncomingInspection,  "Incoming Inspection",   "/inspection/incoming",   701, 10),
        P(39, PageKeys.InProcessInspection, "In-Process Inspection", "/inspection/in-process", 703, 10, implemented: false),
        P(21, PageKeys.QualityChecks,       "Quality Checks",        "/inspection/quality",    702, 10, implemented: false),
        P(40, PageKeys.FinalInspection,     "Final Inspection",      "/inspection/final",      704, 10, implemented: false),
        // Maintenance
        P(41, PageKeys.Machines,              "Machine Register", "/maintenance/machines",   1101, 10),
        P(42, PageKeys.PreventiveMaintenance, "PM Schedule",      "/maintenance/preventive", 1102, 10, implemented: false),
        P(43, PageKeys.Breakdowns,            "Breakdown Log",    "/maintenance/breakdowns", 1103, 10, implemented: false),
        // HRMS
        P(22, PageKeys.Employees,        "Employees",           "/hr/employees",              801, 10, implemented: false),
        P(23, PageKeys.Attendance,       "Attendance",          "/hr/attendance",             802, 10, implemented: false),
        P(44, PageKeys.Payroll,          "Payroll",             "/hr/payroll",                803, 10, implemented: false),
        P(45, PageKeys.LeaveRequests,    "Leave Requests",      "/hr/leave",                  804, 10, implemented: false),
        // Reports (Analytics was top level until it moved here; the route stays /analytics)
        P(48, PageKeys.Analytics,        "Analytics",           "/analytics",                 905, 10),
        P(24, PageKeys.SalesReport,     "Sales Report",        "/reports/sales",             901, 10, implemented: false),
        P(25, PageKeys.StockReport,      "Stock Ledger",        "/reports/stock",             902, 10),
        P(46, PageKeys.ProductionReport, "Production Report",   "/reports/production",        903, 10, implemented: false),
        P(47, PageKeys.PurchaseReport,   "Purchase Report",     "/reports/purchase",          904, 10, implemented: false),
        P(72, PageKeys.Gstr1,            "GSTR-1",              "/reports/gstr1",             906, 10),
        P(73, PageKeys.TallyUpload,      "Tally Upload",        "/reports/tally",             906, 20),
    ];

    // V = visible, R = read, W = write (create), U = update, D = delete. Missing page = no rights.
    private static readonly Dictionary<string, string> AdminRights = new()
    {
        [PageKeys.Dashboard] = "VR",
        [PageKeys.Analytics] = "VR",
        [PageKeys.AiChat] = "VR",
        [PageKeys.Messages] = "VRW",
        [PageKeys.MessagesSenior] = "W",
        [PageKeys.SettingsUsers] = "U", // Manager inherits it: managers edit Users' accounts
        [PageKeys.MasterUsers] = "VRWUD",
        [PageKeys.MasterUserRights] = "VRU",
        [PageKeys.Sessions] = "VRD",
        [PageKeys.MasterPages] = "VR",
        [PageKeys.Customers] = "VRWUD",
        [PageKeys.Vendors] = "VRWUD",
        [PageKeys.Products] = "VRWUD",
        [PageKeys.StockPosition] = "VR",
        [PageKeys.StockDetails] = "VR",
        [PageKeys.StockAddition] = "VRWUD",
        [PageKeys.CustomerPos] = "VRWUD",
        [PageKeys.Quotations] = "VRWUD",
        [PageKeys.Leads] = "VRWUD",
        [PageKeys.Enquiries] = "VRWUD",
        [PageKeys.Checklists] = "VRWUD",
        [PageKeys.Currencies] = "VRWUD",
        [PageKeys.Categories] = "VRWUD",
        [PageKeys.HsnCodes] = "VRWUD",
        [PageKeys.Materials] = "VRWUD",
        [PageKeys.Processes] = "VRWUD",
        [PageKeys.Terms] = "VRWUD",
        [PageKeys.RejectionReasons] = "VRWUD",
        [PageKeys.Orders] = "VRWUD",
        [PageKeys.SalesInvoices] = "VRWUD",
        [PageKeys.PurchaseOrders] = "VRWUD",
        [PageKeys.Authorisation] = "VRU", // U = may authorize / reject
        [PageKeys.PurchaseBills] = "VRWUD",
        [PageKeys.ProductionPlan] = "VRWUD",
        [PageKeys.WorkOrders] = "VRWUD",
        [PageKeys.Receipts] = "VRWUD",
        [PageKeys.Payments] = "VRWUD",
        [PageKeys.BankAccounts] = "VRWUD",
        [PageKeys.BankTransactions] = "VRWUD",
        [PageKeys.ExpenseBills] = "VRWUD",
        [PageKeys.IncomingInspection] = "VRWUD",
        [PageKeys.QualityChecks] = "VRWUD",
        [PageKeys.Employees] = "VRWUD",
        [PageKeys.Attendance] = "VRWUD",
        [PageKeys.SalesReport] = "VR",
        [PageKeys.StockReport] = "VR",
        [PageKeys.Uom] = "VRWUD",
        [PageKeys.Stores] = "VRWUD",
        [PageKeys.LabourWorkOrders] = "VRWUD",
        [PageKeys.LabourWorkInvoices] = "VRWUD",
        [PageKeys.LabourChallans] = "VRWUD",
        [PageKeys.DeliveryChallans] = "VRWUD",
        [PageKeys.ProformaInvoices] = "VRWUD",
        [PageKeys.CreditNotes] = "VRWUD",
        [PageKeys.SubcontractOrders] = "VRWUD",
        [PageKeys.SubcontractChallans] = "VRWUD",
        [PageKeys.GoodsReceipts] = "VRWUD",
        [PageKeys.StoreCreditNotes] = "VRWUD",
        [PageKeys.DebitNotes] = "VRWUD",
        [PageKeys.Mrp] = "VRWUD",
        [PageKeys.JobCards] = "VRWUD",
        [PageKeys.BillOfMaterials] = "VRWUD",
        [PageKeys.JournalVouchers] = "VRWUD",
        [PageKeys.Ledger] = "VR",
        [PageKeys.ProfitAndLoss] = "VR",
        [PageKeys.BalanceSheet] = "VR",
        [PageKeys.MasterUpload] = "VRW", // what it may add or change also depends on the rights on the master's own page
        [PageKeys.InProcessInspection] = "VRWUD",
        [PageKeys.FinalInspection] = "VRWUD",
        [PageKeys.Machines] = "VRWUD",
        [PageKeys.PreventiveMaintenance] = "VRWUD",
        [PageKeys.Breakdowns] = "VRWUD",
        [PageKeys.Payroll] = "VRWUD",
        [PageKeys.LeaveRequests] = "VRWUD",
        [PageKeys.ProductionReport] = "VR",
        [PageKeys.PurchaseReport] = "VR",
        [PageKeys.Gstr1] = "VR",
        [PageKeys.TallyUpload] = "VR",
    };

    /// <summary>Pages only administrators get by default: rights administration, the Pages master and everyone's sessions.</summary>
    private static readonly HashSet<string> AdminOnlyPages = [PageKeys.MasterUserRights, PageKeys.MasterRoleRights, PageKeys.MasterPages, PageKeys.Sessions];

    /// <summary>
    /// Manager defaults: everything an Admin works with, without deleting and without rights administration.
    /// Users master is view-only (managers see their colleagues but don't create or change accounts), and so is
    /// Authorisation (managers see what waits for approval; approving is for Admins) and the bank accounts themselves.
    /// </summary>
    private static readonly HashSet<string> ManagerViewOnlyPages = [PageKeys.MasterUsers, PageKeys.Authorisation, PageKeys.BankAccounts];

    private static readonly Dictionary<string, string> ManagerRights = AdminRights
        .Where(r => !AdminOnlyPages.Contains(r.Key))
        .ToDictionary(r => r.Key, r => ManagerViewOnlyPages.Contains(r.Key) ? "VR" : r.Value.Replace("D", ""));

    private static readonly Dictionary<int, Dictionary<string, string>> Matrix = new()
    {
        [Roles.AdminId] = AdminRights,
        [Roles.ManagerId] = ManagerRights,
        [Roles.UserId] = new()
        {
            [PageKeys.Dashboard] = "VR",
            [PageKeys.AiChat] = "VR",
            [PageKeys.Messages] = "VRW",
            [PageKeys.Customers] = "VRWU",
            [PageKeys.Products] = "VR",
            [PageKeys.StockPosition] = "VR",
            [PageKeys.StockDetails] = "VR",
            [PageKeys.CustomerPos] = "VRWU",
            [PageKeys.Quotations] = "VRWU",
            [PageKeys.Leads] = "VRWU",
            [PageKeys.Enquiries] = "VRWU",
            [PageKeys.Checklists] = "VR",
            [PageKeys.Currencies] = "VR",
            [PageKeys.Categories] = "VR",
            [PageKeys.HsnCodes] = "VR",
            [PageKeys.Materials] = "VR",
            [PageKeys.Processes] = "VR",
            [PageKeys.Terms] = "VR",
            [PageKeys.RejectionReasons] = "VR",
            [PageKeys.BillOfMaterials] = "VR",
            [PageKeys.Orders] = "VRWU",
            [PageKeys.Attendance] = "VR",
            [PageKeys.SalesReport] = "VR",
            [PageKeys.StockReport] = "VR",
            [PageKeys.Uom] = "VR",
            [PageKeys.Stores] = "VR",
            [PageKeys.DeliveryChallans] = "VRWU",
            [PageKeys.LabourWorkOrders] = "VRWU",
            [PageKeys.LabourChallans] = "VRWU",
            [PageKeys.ProformaInvoices] = "VRWU",
            [PageKeys.CreditNotes] = "VR",
            [PageKeys.JobCards] = "VRWU",
            [PageKeys.Breakdowns] = "VRW",
            [PageKeys.LeaveRequests] = "VRW",
            [PageKeys.ProductionReport] = "VR",
        },
    };

    /// <summary>System defaults (OrganizationId = null). Ids: roleId * 100 + pageId (stable for migrations).</summary>
    public static readonly RolePagePermission[] SystemRoleDefaults =
        Matrix.SelectMany(role => Pages.Select(page =>
        {
            var f = role.Value.GetValueOrDefault(page.Key, "");
            return new RolePagePermission
            {
                Id = role.Key * 100 + page.Id, OrganizationId = null, RoleId = role.Key, PageId = page.Id,
                IsVisible = f.Contains('V'), IsRestricted = false, CanRead = f.Contains('R'),
                CanWrite = f.Contains('W'), CanUpdate = f.Contains('U'), CanDelete = f.Contains('D'),
            };
        })).ToArray();

    private static MenuGroup G(int id, int module, string key, string name, int sort) =>
        new() { Id = id, ModuleId = module, Key = key, Name = name, SortOrder = sort };

    private static Page P(int id, string key, string name, string route, int? group, int sort, bool implemented = true) =>
        new() { Id = id, Key = key, Name = name, Route = route, GroupId = group, SortOrder = sort, IsImplemented = implemented };
}
