namespace Erp.Api.Domain;

/// <summary>Marker for tenant-owned entities (global query filter applies).</summary>
public interface ITenantOwned
{
    Guid OrganizationId { get; set; }
}

public class Organization
{
    public Guid Id { get; set; }
    public string Name { get; set; } = default!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // ---- Company details printed on invoices (Settings > Company) ----
    public string? Address { get; set; }
    public string? State { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    /// <summary>GSTIN / VAT number.</summary>
    public string? TaxId { get; set; }
    /// <summary>City and PIN code: the e-invoice and e-way bill want them apart from the address.</summary>
    public string? City { get; set; }
    public string? PostalCode { get; set; }
}

public class User
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Email { get; set; } = default!;
    public string PasswordHash { get; set; } = default!;
    public string FullName { get; set; } = default!;
    public int RoleId { get; set; } = Roles.UserId;
    public Role? Role { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }
    /// <summary>
    /// Platform owner: may manage print formats of every organization (Settings › Print templates). Granted only by the
    /// one-off command <c>--platform-admin &lt;email&gt;</c>, never through the API, and checked against this row on every
    /// request (not a JWT claim), so revoking it takes effect at once.
    /// </summary>
    public bool IsPlatformAdmin { get; set; }

    // ---- Two-factor sign-in (authenticator app, TOTP RFC 6238) ----
    /// <summary>On = sign-in needs a 6-digit authenticator code (or a recovery code) after the password.</summary>
    public bool TwoFactorEnabled { get; set; }
    /// <summary>Base32 TOTP secret. Set by setup (still off until a code confirms it), cleared when 2FA is turned off.</summary>
    public string? TwoFactorSecret { get; set; }
    /// <summary>Time step of the last accepted code: the same code can't be used twice (replay).</summary>
    public long? TwoFactorLastStep { get; set; }
    /// <summary>SHA-256 hashes of the unused one-time recovery codes.</summary>
    public List<string> TwoFactorRecoveryCodes { get; set; } = [];
}

/// <summary>
/// A role, stored in the <c>roles</c> table. The rows are seeded by migration (HasData), and
/// the names are what goes into the JWT "role" claim and [Authorize(Roles = ...)].
/// </summary>
public class Role
{
    public int Id { get; set; }
    public string Name { get; set; } = default!;
    public string? Description { get; set; }
    /// <summary>Hierarchy rank: you can only manage users/roles with a lower level than your own.</summary>
    public int Level { get; set; }
}

/// <summary>Well-known seeded roles (hierarchy SuperAdmin > Admin > Manager > User). Ids are referenced by seed data.</summary>
public static class Roles
{
    public const string SuperAdmin = "SuperAdmin";
    public const string Admin = "Admin";
    public const string Manager = "Manager";
    public const string User = "User";
    public const int SuperAdminId = 3;
    public const int AdminId = 1;
    public const int UserId = 2;
    public const int ManagerId = 4;

    public const int SuperAdminLevel = 100;
    public const int AdminLevel = 50;
    public const int ManagerLevel = 30;
    public const int UserLevel = 10;

    public static int LevelOf(string role) => role switch
    {
        SuperAdmin => SuperAdminLevel,
        Admin => AdminLevel,
        Manager => ManagerLevel,
        User => UserLevel,
        _ => 0,
    };
}

/// <summary>A screen of the application (Pages master). Seeded from code; rights are granted per page.</summary>
/// <summary>Level 1 of the side menu, e.g. Master, Inventory, Sales.</summary>
public class MenuModule
{
    public int Id { get; set; }
    public string Key { get; set; } = default!;
    public string Name { get; set; } = default!;
    /// <summary>Icon name the frontend maps to an SVG (e.g. "settings", "box").</summary>
    public string Icon { get; set; } = default!;
    public int SortOrder { get; set; }
}

/// <summary>Level 2 of the side menu, e.g. Master > Users, Inventory > Stock Position.</summary>
public class MenuGroup
{
    public int Id { get; set; }
    public int ModuleId { get; set; }
    public MenuModule? Module { get; set; }
    public string Key { get; set; } = default!;
    public string Name { get; set; } = default!;
    public int SortOrder { get; set; }
}

/// <summary>
/// Level 3 of the side menu: a screen (Pages master). Rights are granted per page.
/// GroupId null = top-level link outside the modules (Dashboard, AI Assistant).
/// </summary>
public class Page
{
    public int Id { get; set; }
    /// <summary>Stable key used in code, permission checks and the SQL permission functions.</summary>
    public string Key { get; set; } = default!;
    public string Name { get; set; } = default!;
    public string Route { get; set; } = default!;
    public int? GroupId { get; set; }
    public MenuGroup? Group { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>False = in the menu and rights matrix already, but the screen is "coming soon".</summary>
    public bool IsImplemented { get; set; } = true;
}

/// <summary>Keys of the seeded pages. Must match PageConfiguration seed data.</summary>
public static class PageKeys
{
    public const string Dashboard = "dashboard";
    public const string Analytics = "analytics";
    public const string Customers = "customers";
    public const string Products = "products";
    public const string Orders = "orders";
    public const string AiChat = "ai-chat";
    /// <summary>End-to-end encrypted messaging inside the organization (+ General channel and owner announcements).</summary>
    public const string Messages = "messages";
    /// <summary>
    /// Not a screen: Write on it lets a user start conversations with people in more senior roles.
    /// Granted per role / user in Role Rights and User Rights.
    /// </summary>
    public const string MessagesSenior = "messages-senior";
    /// <summary>
    /// Not a menu page: Update on it lets a user edit the accounts of people in lower roles from Settings > Users
    /// (name, email, role, password, 2FA reset). The role hierarchy still applies.
    /// </summary>
    public const string SettingsUsers = "settings-users";
    public const string MasterUsers = "master-users";
    public const string MasterUserRights = "master-user-rights";
    public const string MasterRoleRights = "master-role-rights";
    public const string MasterPages = "master-pages";
    /// <summary>Everyone's active sessions; Delete = may end them (role hierarchy still applies).</summary>
    public const string Sessions = "sessions";
    public const string Vendors = "vendors";
    public const string StockPosition = "stock-position";
    public const string StockAddition = "stock-addition";
    public const string SalesInvoices = "sales-invoices";
    public const string CreditNotes = "credit-notes";
    public const string PurchaseOrders = "purchase-orders";
    /// <summary>Planning › Authorisation: the common approval screen. Update = may authorize or reject documents.</summary>
    public const string Authorisation = "authorisation";
    public const string PurchaseBills = "purchase-bills";
    public const string ProductionPlan = "production-plan";
    public const string WorkOrders = "work-orders";
    public const string Receipts = "receipts";
    public const string Payments = "payments";
    public const string IncomingInspection = "incoming-inspection";
    public const string QualityChecks = "quality-checks";
    public const string Employees = "employees";
    public const string Attendance = "attendance";
    public const string SalesReport = "sales-report";
    public const string StockReport = "stock-report";
    /// <summary>Inventory › Stock Position › Stock Details: on hand, committed to P.O.s, available, per item.</summary>
    public const string StockDetails = "stock-details";
    /// <summary>Sales › Orders › Customer P.O.: the purchase order a customer raises on us (drives production and invoicing).</summary>
    public const string CustomerPos = "customer-pos";
    public const string Quotations = "quotations";
    /// <summary>Sales › Orders › Leads: prospects before they are customers.</summary>
    public const string Leads = "leads";
    /// <summary>Sales › Orders › Customer Enquiries (+ feasibility study).</summary>
    public const string Enquiries = "enquiries";
    /// <summary>Master › General › Checklists: feasibility, contract review and risk analysis questions.</summary>
    public const string Checklists = "checklists";
    /// <summary>Master › General › Currencies (+ daily rates) for export invoices.</summary>
    public const string Currencies = "currencies";
    // Master
    public const string Uom = "uom";
    /// <summary>Master › Inventory › Categories: the names items' category is picked from.</summary>
    public const string Categories = "categories";
    /// <summary>Master › Inventory › HSN / SAC codes with GST rates.</summary>
    public const string HsnCodes = "hsn-codes";
    /// <summary>Master › Engineering › Materials: material grades items are made of.</summary>
    public const string Materials = "materials";
    /// <summary>Master › Engineering › Processes: operations with hourly rates (BOM routings).</summary>
    public const string Processes = "processes";
    /// <summary>Master › General › Rejection Reasons, offered on Incoming Inspection.</summary>
    public const string RejectionReasons = "rejection-reasons";
    public const string Gstr1 = "gstr1";
    public const string TallyUpload = "tally-upload";
    /// <summary>Master › General › Terms &amp; Conditions: standard payment / delivery terms.</summary>
    public const string Terms = "terms";
    public const string Stores = "stores";
    // Sales & Labour Work
    public const string LabourWorkOrders = "labour-work-orders";
    public const string LabourWorkInvoices = "labour-work-invoices";
    public const string LabourChallans = "labour-challans";
    public const string DeliveryChallans = "delivery-challans";
    /// <summary>Sales › Invoices › Proforma Invoices (from a confirmed Customer P.O.).</summary>
    public const string ProformaInvoices = "proforma-invoices";
    // Purchase & Subcontract
    public const string SubcontractOrders = "subcontract-orders";
    public const string SubcontractChallans = "subcontract-challans";
    public const string GoodsReceipts = "goods-receipts";
    public const string StoreCreditNotes = "store-credit-notes";
    public const string DebitNotes = "debit-notes";
    // Planning
    public const string Mrp = "mrp";
    // Production
    public const string JobCards = "job-cards";
    public const string BillOfMaterials = "bill-of-materials";
    // Accounts
    public const string JournalVouchers = "journal-vouchers";
    public const string Ledger = "ledger";
    public const string ProfitAndLoss = "profit-and-loss";
    public const string BalanceSheet = "balance-sheet";
    public const string MasterUpload = "master-upload";
    /// <summary>Accounts › Banking: our bank accounts and cash boxes.</summary>
    public const string BankAccounts = "bank-accounts";
    /// <summary>Accounts › Banking: an account's statement, transfers and reconciliation.</summary>
    public const string BankTransactions = "bank-transactions";
    /// <summary>Accounts › Payments: vendors' bills for services and expenses.</summary>
    public const string ExpenseBills = "expense-bills";
    // Inspection (QC)
    public const string InProcessInspection = "in-process-inspection";
    public const string FinalInspection = "final-inspection";
    // Maintenance
    public const string Machines = "machines";
    public const string PreventiveMaintenance = "preventive-maintenance";
    public const string Breakdowns = "breakdowns";
    // HRMS
    public const string Payroll = "payroll";
    public const string LeaveRequests = "leave-requests";
    // Reports
    public const string ProductionReport = "production-report";
    public const string PurchaseReport = "purchase-report";
}

public enum PageAction { Read, Write, Update, Delete }

/// <summary>The six rights on a page. IsRestricted is a hard block that overrides all the others.</summary>
public interface IPageRights
{
    bool IsVisible { get; set; }
    bool IsRestricted { get; set; }
    bool CanRead { get; set; }
    bool CanWrite { get; set; }
    bool CanUpdate { get; set; }
    bool CanDelete { get; set; }
}

/// <summary>
/// Default rights of a role on a page. OrganizationId NULL = system default (seeded from code);
/// a row with an OrganizationId is that organization's customised default for the role.
/// </summary>
public class RolePagePermission : IPageRights
{
    public int Id { get; set; }
    public Guid? OrganizationId { get; set; }
    public int RoleId { get; set; }
    public int PageId { get; set; }
    public bool IsVisible { get; set; }
    public bool IsRestricted { get; set; }
    public bool CanRead { get; set; }
    public bool CanWrite { get; set; }
    public bool CanUpdate { get; set; }
    public bool CanDelete { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}

/// <summary>Per-user override of a page's rights. When present it replaces the role default for that page.</summary>
public class UserPagePermission : IPageRights
{
    public Guid UserId { get; set; }
    public int PageId { get; set; }
    public Guid OrganizationId { get; set; }
    public bool IsVisible { get; set; }
    public bool IsRestricted { get; set; }
    public bool CanRead { get; set; }
    public bool CanWrite { get; set; }
    public bool CanUpdate { get; set; }
    public bool CanDelete { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Guid? UpdatedByUserId { get; set; }
}

/// <summary>Effective rights of a user on a page, as computed by the SQL function effective_page_permissions().</summary>
public class EffectivePagePermission
{
    public int PageId { get; set; }
    public string PageKey { get; set; } = default!;
    public bool IsVisible { get; set; }
    public bool IsRestricted { get; set; }
    public bool CanRead { get; set; }
    public bool CanWrite { get; set; }
    public bool CanUpdate { get; set; }
    public bool CanDelete { get; set; }
    /// <summary>superadmin | user | organization | system | none</summary>
    public string Source { get; set; } = default!;

    public bool Allows(PageAction action) => !IsRestricted && action switch
    {
        PageAction.Read => CanRead,
        PageAction.Write => CanWrite,
        PageAction.Update => CanUpdate,
        PageAction.Delete => CanDelete,
        _ => false,
    };
}

/// <summary>
/// A login session (one per sign-in, per device). The browser holds a random refresh token in an
/// HttpOnly cookie; only its SHA-256 hash is stored here. Short-lived access tokens carry the session
/// id ("sid" claim) and are rejected as soon as the session is revoked or expires.
/// </summary>
public class UserSession
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid OrganizationId { get; set; }
    public string RefreshTokenHash { get; set; } = default!;
    /// <summary>Hash of the token before the last rotation; seeing it again means the token was stolen.</summary>
    public string? PreviousRefreshTokenHash { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Last login or refresh (updated at most once per access-token lifetime, not per request).</summary>
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? RevokedReason { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public User? User { get; set; }

    public bool IsActive(DateTime now) => RevokedAt is null && ExpiresAt > now;
}

/// <summary>
/// A browser or desktop app where the user ticked "Remember this device" on the two-factor step: sign-ins from it
/// skip the code until <see cref="ExpiresAt"/>. The device holds the token in an HttpOnly cookie; only its hash is stored.
/// All rows of a user are deleted when 2FA is turned off or reset and when the password changes.
/// </summary>
public class TrustedDevice
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = default!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public User? User { get; set; }
}

public class Customer : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = default!;
    public string? Email { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? Phone { get; set; }
    public string? ContactPerson { get; set; }
    /// <summary>GSTIN / VAT number, printed on invoices.</summary>
    public string? TaxId { get; set; }
    /// <summary>Billing address (street lines); City / State / PostalCode / Country are separate.</summary>
    public string? Address { get; set; }
    public string? State { get; set; }
    public string? PostalCode { get; set; }
    /// <summary>Invoice due date = invoice date + this many days.</summary>
    public int PaymentTermsDays { get; set; }
}

/// <summary>Master › Vendors: a supplier the organization buys from, with the details needed to pay it.</summary>
public class Vendor : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = default!;
    public string? ContactPerson { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    /// <summary>GSTIN / VAT number.</summary>
    public string? TaxId { get; set; }
    /// <summary>PAN (Indian permanent account number), used for TDS.</summary>
    public string? Pan { get; set; }
    /// <summary>Street lines; City / State / PostalCode / Country are separate.</summary>
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? PostalCode { get; set; }
    public string? Country { get; set; }
    /// <summary>Days the organization has to pay this vendor's bills.</summary>
    public int PaymentTermsDays { get; set; }
    public string? BankName { get; set; }
    public string? BankAccountNo { get; set; }
    public string? BankIfsc { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Product : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Sku { get; set; } = default!;
    public string Name { get; set; } = default!;
    public string? Category { get; set; }
    public decimal UnitPrice { get; set; }
    /// <summary>Total over all stores; kept equal to the sum of stock_balances by the posting service.</summary>
    public int StockQuantity { get; set; }
    public Guid? UomId { get; set; }
    public Uom? Uom { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // ---- Item master details (Master > Inventory > Items) ----
    public string ItemType { get; set; } = Domain.ItemType.FinishedGood;
    public string? Description { get; set; }
    /// <summary>HSN / SAC code, printed on invoices.</summary>
    public string? HsnCode { get; set; }
    /// <summary>GST % charged on sale, the default on P.O. and invoice lines.</summary>
    public decimal TaxRate { get; set; }
    /// <summary>Standard purchase / production cost per unit (reference; stock is valued by the ledger).</summary>
    public decimal StandardCost { get; set; }
    /// <summary>Stock Details flags the item when available stock falls below this.</summary>
    public int ReorderLevel { get; set; }
    public int LeadTimeDays { get; set; }
    public string? DrawingNo { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Material grade the item is made of (Master › Engineering › Materials), if any.</summary>
    public Guid? MaterialId { get; set; }
    public Material? Material { get; set; }
}

public static class ItemType
{
    public const string FinishedGood = "Finished Good";
    public const string SemiFinished = "Semi-Finished";
    public const string RawMaterial = "Raw Material";
    public const string Consumable = "Consumable";
    public static readonly string[] All = [FinishedGood, SemiFinished, RawMaterial, Consumable];
}

public static class OrderStatus
{
    public const string Pending = "Pending";
    public const string Paid = "Paid";
    public const string Shipped = "Shipped";
    public const string Cancelled = "Cancelled";
    public static readonly string[] All = [Pending, Paid, Shipped, Cancelled];
}

public class Order : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid CustomerId { get; set; }
    public string Status { get; set; } = OrderStatus.Pending;
    public decimal TotalAmount { get; set; }
    public DateTime OrderedAt { get; set; } = DateTime.UtcNow;
    public Customer? Customer { get; set; }
    public List<OrderItem> Items { get; set; } = [];
}

public class OrderItem : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ProductId { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

/// <summary>
/// One row per AI chatbot question. Written only by the AI service through the
/// SECURITY DEFINER function <c>log_chat()</c> (see the AddRowLevelSecurityAndAiRole migration).
/// Not tenant-filtered by EF: it is an operator/audit table, not business data.
/// </summary>
public class ChatAuditLog
{
    public long Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid UserId { get; set; }
    public string Question { get; set; } = default!;
    public string? GeneratedSql { get; set; }
    public int? RowCount { get; set; }
    public int? LatencyMs { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
