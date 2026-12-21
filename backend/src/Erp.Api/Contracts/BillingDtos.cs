using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// ---------- Plans & billing (Settings > Plan & billing) ----------
public record PlanFeatureDto(string Key, bool Available, bool Unlocked);
public record PlanBundleDto(string Key, IReadOnlyList<string> Features, bool Available);
/// <param name="Amount">Per period, before GST.</param>
public record PlanOfferDto(string Plan, decimal Amount, decimal TaxAmount, decimal Total);
public record ActivePlanDto(string Plan, string? Bundle, DateTime PeriodStart, DateTime PeriodEnd);
public record PlanPaymentDto(Guid Id, string Plan, string? Bundle, decimal Amount, decimal TaxAmount, decimal Total, string Status,
    string? PaymentUrl, string? ProviderPaymentId, DateTime CreatedAt, DateTime? PaidAt, DateTime? PeriodStart, DateTime? PeriodEnd);
/// <param name="Plan">The plan in force now (Free when nothing is paid).</param>
/// <param name="TestMode">Payments are simulated, or made with the gateway's test keys: no money moves.</param>
/// <param name="Provider">Razorpay, or Simulated.</param>
public record BillingDto(string Plan, DateTime? ValidUntil, int PeriodDays, decimal GstPercent, bool PaymentsReady, bool TestMode, string Provider,
    IReadOnlyList<PlanFeatureDto> Features, IReadOnlyList<PlanBundleDto> Bundles, IReadOnlyList<PlanOfferDto> Offers,
    IReadOnlyList<ActivePlanDto> Active, IReadOnlyList<PlanPaymentDto> Payments, GspStatusDto Gsp);
/// <param name="Configured">The server knows the provider's address (or simulates it).</param>
/// <param name="HasToken">This organization saved its own access token.</param>
public record GspStatusDto(bool Configured, bool TestMode, bool Simulated, bool HasToken, DateTime? UpdatedAt);
public record CheckoutRequest([Required, MaxLength(10)] string Plan, [MaxLength(20)] string? Bundle = null);
public record SaveGspTokenRequest([Required, MinLength(8), MaxLength(2000)] string Token);

// ---------- E-invoice and e-way bill of a sales invoice ----------
public record GstDocumentDto(Guid Id, string Kind, string Status, string? Number, string? AckNo, DateTime? RegisteredAt, DateTime? ValidUntil,
    string? SignedQr, string? Transport, string? Error, bool IsTest, DateTime? CancelledAt, string? CancelReason);
/// <param name="EInvoiceUnlocked">The organization's plan includes it.</param>
/// <param name="NeedsDeliveryPlace">The goods go somewhere else than the billing address: the e-way bill asks where.</param>
public record InvoiceGstDto(bool EInvoiceUnlocked, bool EWayBillUnlocked, bool Ready, bool TestMode, bool NeedsDeliveryPlace,
    GstDocumentDto? EInvoice, GstDocumentDto? EWayBill);
public record DeliveryPlaceRequest(
    [Required, MinLength(3), MaxLength(100)] string Address,
    [Required, MinLength(3), MaxLength(50)] string City,
    [Required, RegularExpression(@"^[1-9]\d{5}$", ErrorMessage = "PIN code has 6 digits.")] string PostalCode,
    [Required, MaxLength(100)] string State);
/// <param name="Mode">Road, Rail, Air or Ship.</param>
/// <param name="DistanceKm">0 = worked out from the PIN codes by the portal.</param>
public record GenerateEWayBillRequest(
    [Required, MaxLength(10)] string Mode,
    [Range(0, 4000)] int DistanceKm,
    [MaxLength(20)] string? VehicleNo = null,
    bool OverDimensional = false,
    [MaxLength(15)] string? TransporterId = null,
    [MaxLength(100)] string? TransporterName = null,
    [MaxLength(15)] string? TransportDocNo = null,
    DateOnly? TransportDocDate = null,
    DeliveryPlaceRequest? DeliverTo = null);
/// <param name="Reason">Duplicate, Data entry mistake, Order cancelled or Others.</param>
public record CancelGstDocumentRequest([Required, MaxLength(30)] string Reason, [Required, MinLength(3), MaxLength(60)] string Remarks);
