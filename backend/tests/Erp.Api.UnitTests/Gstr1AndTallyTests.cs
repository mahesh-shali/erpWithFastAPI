using System.Xml.Linq;
using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Services;
using FluentAssertions;

namespace Erp.Api.UnitTests;

/// <summary>The rules of GSTR-1 and the Tally file that the demo data doesn't reach.</summary>
public class Gstr1AndTallyTests
{
    private static readonly DateOnly Month = new(2026, 11, 1);
    private static readonly CompanyDto Company = new("Maker", "Plot 1", "Maharashtra", null, null, "27AAACD0000A1ZV", "Pune", "411019");

    private static OutwardDocument Doc(string number = "SI-00001", string? gstin = null, string? state = "Maharashtra", string kind = OutwardKind.Invoice,
        decimal taxable = 1000, decimal rate = 18, string? hsn = "848180", bool large = false)
    {
        var inter = SalesInvoiceService.IsInterState("Maharashtra", state, null);
        var t = GstPayloads.Split(taxable * rate / 100, inter);
        return new(kind, Guid.NewGuid(), number, Month, Guid.NewGuid(), "Buyer", gstin, state, false, null, inter, large, taxable * (1 + rate / 100),
            taxable * (1 + rate / 100), [new("Valve", hsn, "NOS", 1, rate, taxable, t.Igst, t.Cgst, t.Sgst)]);
    }

    private static Gstr1Dto Report(IReadOnlyList<OutwardDocument> docs, CompanyDto? company = null, params IssuedNumber[] numbers) =>
        Gstr1Return.Build(company ?? Company, Month, docs, numbers.Length > 0 ? numbers : docs.Select(d => new IssuedNumber(d.Kind, d.Number, false)).ToList()).Report;

    [Theory]
    [InlineData("27AAPFU0939F1ZV", true)]
    [InlineData("27AAPFU0939F1ZW", false)]
    [InlineData("27AAPFU0993F1ZV", false)]
    public void A_gstin_is_checked_against_its_last_character(string gstin, bool valid) => GstPayloads.HasValidCheckDigit(gstin).Should().Be(valid);

    [Fact]
    public void The_large_b2c_limit_came_down_in_august_2024()
    {
        OutwardSupplies.LargeB2CLimit(new(2024, 7, 31)).Should().Be(250_000);
        OutwardSupplies.LargeB2CLimit(new(2024, 8, 1)).Should().Be(100_000);
    }

    [Fact]
    public void Errors_stop_the_file_and_warnings_do_not()
    {
        Report([Doc(hsn: null)]).CanDownload.Should().BeFalse();
        Report([Doc(gstin: "27ABC")]).CanDownload.Should().BeFalse();
        Report([Doc(gstin: Company.TaxId)]).CanDownload.Should().BeFalse();
        Report([Doc(state: "Paris")]).CanDownload.Should().BeFalse();
        Report([Doc(rate: 17)]).CanDownload.Should().BeFalse();
        Report([Doc()], Company with { TaxId = null }).CanDownload.Should().BeFalse();
        Report([Doc()], Company with { State = null }).CanDownload.Should().BeFalse();
        Report([Doc()], Company with { State = "Goa" }).CanDownload.Should().BeFalse();
        var r = Report([Doc(state: null, rate: 0)]);
        r.CanDownload.Should().BeTrue();
        r.Problems.Should().HaveCount(2).And.OnlyContain(p => p.Severity == "Warning");
    }

    [Fact]
    public void A_month_with_only_cancelled_documents_still_reports_their_numbers_and_an_empty_one_has_no_file()
    {
        Report([], null, new IssuedNumber(OutwardKind.Invoice, "SI-00007", true)).CanDownload.Should().BeTrue();
        Gstr1Return.Build(Company, Month, [], []).Report.CanDownload.Should().BeFalse();
    }

    [Fact]
    public void Document_numbers_are_grouped_into_unbroken_runs()
    {
        var r = Report([], null, new(OutwardKind.Invoice, "SI-00009", false), new(OutwardKind.Invoice, "SI-00010", true), new(OutwardKind.Invoice, "SI-00012", false),
            new(OutwardKind.LabourInvoice, "LI/009/2026-27", false), new(OutwardKind.LabourInvoice, "LI/010/2026-27", false), new(OutwardKind.CreditNote, "CN/001/2026-27", false));
        r.Series.Should().Equal(new("Sales Invoice", "SI-00009", "SI-00010", 2, 1), new("Sales Invoice", "SI-00012", "SI-00012", 1, 0),
            new("Labour Invoice", "LI/009/2026-27", "LI/010/2026-27", 2, 0), new("Credit Note", "CN/001/2026-27", "CN/001/2026-27", 1, 0));
    }

    [Fact]
    public void An_invoice_with_taxed_and_nil_rated_items_is_in_both_tables()
    {
        var d = Doc();
        var r = Report([d with { Lines = [.. d.Lines, d.Lines[0] with { TaxRate = 0, Taxable = 50, Cgst = 0, Sgst = 0 }] }]);
        r.Sections.Select(s => (s.Key, s.Taxable)).Should().Equal(("b2cs", 1000m), ("nil", 50m));
        r.Total.Documents.Should().Be(1);
    }

    [Fact]
    public void Tally_parties_with_the_same_name_get_ledgers_of_their_own()
    {
        var (a, b, v, s) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var names = TallyXml.PartyNames([(a, "Acme"), (b, "ACME "), (s, "Sales")], [(v, "acme")]);
        names.Should().Equal(new Dictionary<Guid, string> { [a] = "Acme", [b] = "ACME (2)", [s] = "Sales (2)", [v] = "acme (Vendor)" });
    }

    [Fact]
    public void Tally_bank_and_expense_ledgers_never_share_a_name_with_another()
    {
        var names = new TallyNames();
        TallyXml.PartyNames([(Guid.NewGuid(), "HDFC")], [(Guid.NewGuid(), "Rent")], names);
        names.Give("hdfc", "Bank").Should().Be("hdfc (Bank)");
        names.GiveCash(" cash ").Should().Be("Cash", "it is the ledger every Tally company has");
        names.GiveCash("Petty cash").Should().Be("Petty cash");
        names.Give("Rent", "Expense").Should().Be("Rent (Expense)");
        names.Give("Interest", "Income").Should().Be("Interest");
        names.Give("Interest", "Expense").Should().Be("Interest (Expense)");
        names.Give("Cash", "Expense").Should().Be("Cash (Expense)");
        TallyNames.Key(" Factory  rent ").Should().Be(TallyNames.Key("FACTORY RENT"));
    }

    [Theory]
    [InlineData(true, "Capital  introduced", "Capital Account")]
    [InlineData(true, "Loan received", "Loans (Liability)")]
    [InlineData(true, "Scrap sales", "Indirect Incomes")]
    [InlineData(false, "Loan repayment", "Loans (Liability)")]
    [InlineData(false, "Rent", "Indirect Expenses")]
    public void The_owners_money_and_loans_are_no_income_or_expense(bool income, string head, string group) =>
        AccountingBooks.HeadGroup(income, head).Should().Be(group);

    [Theory]
    [InlineData("Receipt", -1)]
    [InlineData("Payment", 1)]
    public void A_tally_receipt_or_payment_splits_into_bills_deduction_and_advance(string kind, int bank)
    {
        var t = new BankTransaction { Number = "X/1", Kind = kind, Date = Month, Amount = 100, Allocations = [new() { Amount = 60, Deduction = 5 }] };
        var v = TallyVoucher.Money(kind, t, "Party", "Bank", bank, _ => "B1", "TDS", "/", "n");
        v.Entries.Select(e => (e.Ledger, e.Amount)).Should().Equal(("Party", -bank * 105m), ("Bank", bank * 100m), ("TDS", bank * 5m));
        v.Entries[0].Bills.Should().Equal(new TallyBill("B1", "Agst Ref", -bank * 65m), new TallyBill("X/1", "Advance", -bank * 40m));
        v.Total.Should().Be(100);
        TallyVoucher.Money(kind, new BankTransaction { Number = "X/2", Amount = 10 }, "Rent", "Bank", bank, null, "TDS", "/", "n")
            .Entries.Should().HaveCount(2).And.OnlyContain(e => e.Bills == null);
    }

    [Fact]
    public void A_tally_voucher_puts_the_rounding_in_its_own_ledger_and_escapes_names()
    {
        var v = TallyVoucher.Balanced("Sales", Guid.NewGuid(), "SI-1", Month, "A & B <Ltd>\u0001", null, null, "/", -118m, ("Sales", 99.60m), ("Output IGST", 17.93m), ("Output CGST", 0));
        v.Entries.Should().HaveCount(4);
        v.Entries.Single(e => e.Ledger == "Rounded Off").Amount.Should().Be(0.47m);
        var x = XDocument.Parse(TallyXml.VouchersFile([v]));
        x.Descendants("PARTYLEDGERNAME").Single().Value.Should().Be("A & B <Ltd>");
    }
}
