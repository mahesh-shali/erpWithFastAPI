namespace Erp.Api.Domain;

public static class PlanCode
{
    public const string Free = "Free";
    public const string Pro = "Pro";
    public const string ProMax = "ProMax";
    public static readonly string[] Paid = [Pro, ProMax];
}

/// <summary>Features that need a paid plan. Everything else in the ERP is part of Free.</summary>
public static class PlanFeature
{
    public const string EWayBill = "eway-bill";
    public const string EInvoice = "e-invoice";
    public const string Gstr1 = "gstr1";
    public const string TallyUpload = "tally-upload";
    public const string BankTransactions = "bank-transactions";
    public static readonly string[] All = [EWayBill, EInvoice, Gstr1, TallyUpload, BankTransactions];

    /// <summary>Features that exist today; any other is announced as "coming soon". Add a new one here when its screen ships.</summary>
    public static readonly string[] Available = [EWayBill, EInvoice, Gstr1, TallyUpload, BankTransactions];
}

/// <summary>Pro includes one of these pairs, chosen when paying; Pro Max includes every feature.</summary>
public static class PlanBundle
{
    public const string GstDocuments = "gst-documents";
    public const string GstFiling = "gst-filing";

    public static readonly IReadOnlyDictionary<string, string[]> Features = new Dictionary<string, string[]>
    {
        [GstDocuments] = [PlanFeature.EWayBill, PlanFeature.EInvoice],
        [GstFiling] = [PlanFeature.Gstr1, PlanFeature.TallyUpload],
    };

    /// <summary>What a paid plan unlocks.</summary>
    public static IReadOnlyList<string> Unlocks(string plan, string? bundle) =>
        plan == PlanCode.ProMax ? PlanFeature.All
        : plan == PlanCode.Pro && bundle is not null && Features.TryGetValue(bundle, out var f) ? f : [];

    /// <summary>A bundle can be bought once all of it is built: nobody pays for a "coming soon".</summary>
    public static bool IsAvailable(string bundle) => Features[bundle].All(PlanFeature.Available.Contains);
}

public static class PlanPaymentStatus
{
    /// <summary>Waiting for the payment gateway.</summary>
    public const string Created = "Created";
    public const string Paid = "Paid";
    /// <summary>The payment page expired or was cancelled, or could not be opened.</summary>
    public const string Expired = "Expired";
    public static readonly string[] All = [Created, Paid, Expired];
}

/// <summary>
/// One payment for a paid plan. The organization's plan is not stored anywhere else: it is the Paid rows whose period
/// covers the current moment (none = Free), so access ends by itself and can't drift from what was paid.
/// </summary>
public class PlanPayment : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Plan { get; set; } = default!;
    /// <summary>Pro only.</summary>
    public string? Bundle { get; set; }
    /// <summary>Price before GST, GST and the sum charged, frozen when the payment was started.</summary>
    public decimal Amount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal Total { get; set; }
    public int PeriodDays { get; set; }
    public string Status { get; set; } = PlanPaymentStatus.Created;
    public string Provider { get; set; } = default!;
    /// <summary>Razorpay Payment Link id (plink_…).</summary>
    public string? ProviderLinkId { get; set; }
    public string? PaymentUrl { get; set; }
    public string? ProviderPaymentId { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ExpiresAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public DateTime? PeriodStart { get; set; }
    public DateTime? PeriodEnd { get; set; }
}

/// <summary>The organization's own GST Suvidha Provider login. The token is encrypted and never returned by the API.</summary>
public class GspConnection : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string TokenEncrypted { get; set; } = default!;
    public Guid UpdatedByUserId { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public static class GstDocumentKind
{
    public const string EInvoice = "E-Invoice";
    public const string EWayBill = "E-Way Bill";
    public static readonly string[] All = [EInvoice, EWayBill];
}

public static class GstDocumentStatus
{
    /// <summary>Sent, answer not known (timeout…): the government may have registered it, so it counts as live until a retry settles it.</summary>
    public const string Pending = "Pending";
    public const string Generated = "Generated";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
    public static readonly string[] All = [Pending, Generated, Failed, Cancelled];
    public static readonly string[] Live = [Pending, Generated];
}

/// <summary>An e-invoice (IRN) or e-way bill of an issued sales invoice. At most one live row per invoice and kind.</summary>
public class GstDocument : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid SalesInvoiceId { get; set; }
    public string Kind { get; set; } = default!;
    public string Status { get; set; } = GstDocumentStatus.Pending;
    /// <summary>The IRN (64 characters) or the 12-digit e-way bill number.</summary>
    public string? Number { get; set; }
    public string? AckNo { get; set; }
    /// <summary>When the government registered it: the 24 hours for cancelling count from here.</summary>
    public DateTime? RegisteredAt { get; set; }
    public DateTime? ValidUntil { get; set; }
    /// <summary>E-invoice: the signed text that must be printed as a QR code.</summary>
    public string? SignedQr { get; set; }
    /// <summary>E-way bill: vehicle and transporter as sent, for the screen.</summary>
    public string? Transport { get; set; }
    public string? Error { get; set; }
    /// <summary>Made by the simulator or a sandbox: no legal value, and the print says so.</summary>
    public bool IsTest { get; set; }
    /// <summary>Last time it was sent; a pending row can be resent after a short wait.</summary>
    public DateTime RequestedAt { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CancelledAt { get; set; }
    public string? CancelReason { get; set; }
}
