namespace Erp.Api.Contracts;

/// <summary>Something to correct (Error: no file until it is) or to know about (Warning) before a file is used.</summary>
/// <param name="Route">The screen where it is corrected, if there is one.</param>
public record ExportProblemDto(string Severity, string Message, string? Document = null, string? Route = null);

/// <summary>A file made by the API. The content travels as text in JSON, because the desktop app's bridge carries only JSON.</summary>
/// <param name="Base64">The content is the base64 of a binary file (Excel).</param>
public record ExportFileDto(string FileName, string ContentType, string Content, bool Base64 = false);

// ---------- GSTR-1 ----------
/// <param name="Key">b2b, b2cl, b2cs, exp, cdnr, cdnur, nil: the section's name in the file.</param>
/// <param name="Table">The table's number in the GSTR-1 form.</param>
public record Gstr1SectionDto(string Key, string Table, string Name, int Documents, decimal Taxable, decimal Igst, decimal Cgst, decimal Sgst);
public record Gstr1DocumentDto(string Section, string Kind, Guid Id, string Number, DateOnly Date, string Party, string? Gstin, string PlaceOfSupply,
    decimal Taxable, decimal Igst, decimal Cgst, decimal Sgst, decimal Value, string Route);
public record Gstr1HsnDto(bool Registered, string Hsn, string Unit, int Quantity, decimal TaxRate, decimal Taxable, decimal Igst, decimal Cgst, decimal Sgst);
/// <summary>An unbroken run of document numbers (table 13).</summary>
public record Gstr1SeriesDto(string Kind, string From, string To, int Total, int Cancelled);
/// <param name="Month">yyyy-MM.</param>
public record Gstr1Dto(string Month, string? Gstin, string Company, IReadOnlyList<Gstr1SectionDto> Sections, Gstr1SectionDto Total,
    IReadOnlyList<Gstr1DocumentDto> Documents, IReadOnlyList<Gstr1HsnDto> Hsn, IReadOnlyList<Gstr1SeriesDto> Series,
    IReadOnlyList<ExportProblemDto> Problems, bool CanDownload);

// ---------- Tally ----------
public record TallyVoucherTypeDto(string Type, int Count, decimal Total);
public record TallyLedgerDto(string Name, string Group);
public record TallyVoucherDto(string Type, Guid Id, string Number, DateOnly Date, string Party, decimal Total, string Route);
public record TallyPreviewDto(DateOnly From, DateOnly To, IReadOnlyList<TallyVoucherTypeDto> Types, IReadOnlyList<TallyLedgerDto> Ledgers,
    IReadOnlyList<TallyVoucherDto> Vouchers, IReadOnlyList<ExportProblemDto> Problems, bool CanDownload);
