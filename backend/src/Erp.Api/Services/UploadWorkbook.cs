using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace Erp.Api.Services;

/// <summary>
/// One column of an uploaded master. <paramref name="Key"/> is the parameter of the master's Upsert…Request it fills.
/// <paramref name="Options"/>: the only values allowed; <paramref name="Lookup"/>: values of another master, offered in the sheet.
/// </summary>
internal sealed record UploadColumn(string Key, string Header, bool Required = false, string? Note = null, string? Example = null,
    string[]? Options = null, string? Lookup = null, string[]? Aliases = null, int Decimals = 2, bool Percent = false, int Width = 16)
{
    public static readonly string[] YesNo = ["Yes", "No"];

    /// <summary>"GST % *", "gst_%" and "GST" are the same header.</summary>
    public static string Normal(string header) => new(header.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    public bool Matches(string header) => Normal(header) is var h && (h == Normal(Header) || (Aliases ?? []).Any(a => Normal(a) == h));
}

/// <summary>A cell as it was typed, or why it can't be used.</summary>
internal readonly record struct UploadCell(object? Value, string? Error = null);
internal sealed record UploadRow(int Number, IReadOnlyDictionary<string, UploadCell> Cells);
internal sealed record UploadSheet(string Name, IReadOnlyList<UploadRow> Rows, IReadOnlyList<string> Ignored);

/// <summary>Reads and writes the files of Master › General › Excel Upload. An uploaded file is untrusted: its size is checked unpacked too.</summary>
internal static partial class UploadWorkbook
{
    public const int MaxFileBytes = 3 * 1024 * 1024, MaxRows = 5_000;
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const int MaxUnpackedBytes = 40 * 1024 * 1024, MaxParts = 500, HeaderSearchRows = 10;

    // A workbook takes many times its size in memory: read two at a time at most.
    private static readonly SemaphoreSlim Reading = new(2);

    [GeneratedRegex(@"^-?(\d+|\d{1,3}(,\d{2,3})+)(\.\d+)?$")]
    private static partial Regex NumberPattern();
    [GeneratedRegex(@"^\d(\.\d+)?E\+\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex ScientificPattern();

    // ---------------------------------------------------------------- Reading
    /// <param name="otherSheetNames">Sheets of the other masters: their columns are alike, so an Items file must not go in as Materials.</param>
    public static async Task<UploadSheet> ReadAsync(string base64, IReadOnlyList<UploadColumn> columns, string sheetName,
        IReadOnlyList<string> otherSheetNames, CancellationToken ct)
    {
        byte[] file;
        try { file = Convert.FromBase64String(base64); }
        catch (FormatException) { throw new DomainException("The file didn't arrive in one piece. Choose it again."); }
        if (file.Length > MaxFileBytes) throw new DomainException("The file is larger than 3 MB. Split it into several files.");
        if (file is [0xD0, 0xCF, ..])
            throw new DomainException("This workbook has a password or is in the old .xls format. Save it as an Excel Workbook (.xlsx) without a password.");
        await Reading.WaitAsync(ct);
        try
        {
            CheckUnpackedSize(file);
            XLWorkbook book;
            try { book = new XLWorkbook(new MemoryStream(file, writable: false)); }
            catch (Exception e) when (e is not OutOfMemoryException) { throw NotExcel(); }
            using (book) return Read(book, columns, sheetName, otherSheetNames);
        }
        finally { Reading.Release(); }
    }

    private static DomainException NotExcel() =>
        new("This isn't an Excel workbook (.xlsx) that can be read. Open it in Excel and save it as an Excel Workbook (.xlsx).");

    /// <summary>Counts what really comes out of the zip: the sizes it states about itself can be false.</summary>
    private static void CheckUnpackedSize(byte[] file)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(file, writable: false), ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxParts) throw new DomainException("The workbook has too many parts. Copy the rows to a new workbook.");
            var buffer = new byte[81920];
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                using var s = entry.Open();
                for (int n; (n = s.Read(buffer)) > 0;)
                    if ((total += n) > MaxUnpackedBytes)
                        throw new DomainException("The workbook is too large when unpacked. Copy only the filled rows to a new workbook.");
            }
        }
        catch (InvalidDataException) { throw NotExcel(); }
    }

    private static UploadSheet Read(XLWorkbook book, IReadOnlyList<UploadColumn> columns, string sheetName, IReadOnlyList<string> otherSheetNames)
    {
        var sheet = book.Worksheets.FirstOrDefault(w => string.Equals(w.Name, sheetName, StringComparison.OrdinalIgnoreCase))
            ?? book.Worksheets.FirstOrDefault(w => w.Visibility == XLWorksheetVisibility.Visible)
            ?? throw new DomainException("The workbook has no sheet.");
        if (otherSheetNames.Contains(sheet.Name, StringComparer.OrdinalIgnoreCase))
            throw new DomainException($"This is the sheet for {sheet.Name}. Choose {sheet.Name} as the master, or the file for {sheetName}.");
        var rows = sheet.RowsUsed(XLCellsUsedOptions.Contents).ToList();

        // The headers need not be in row 1: people put a title above them.
        var header = rows.Take(HeaderSearchRows).FirstOrDefault(r => r.CellsUsed().Any(c => columns[0].Matches(HeaderText(c))))
            ?? throw new DomainException($"Sheet {sheet.Name} has no column \"{columns[0].Header}\". Use the headers of the downloaded file.");
        var found = new Dictionary<int, UploadColumn>();
        var ignored = new List<string>();
        foreach (var cell in header.CellsUsed())
        {
            var text = HeaderText(cell);
            if (text.Length == 0) continue;
            if (columns.FirstOrDefault(c => c.Matches(text)) is not { } column) ignored.Add(Short(text));
            else if (found.ContainsValue(column)) throw new DomainException($"There are two columns for \"{column.Header}\". Delete one of them.");
            else found[cell.Address.ColumnNumber] = column;
        }

        var result = new List<UploadRow>();
        foreach (var row in rows.Where(r => r.RowNumber() > header.RowNumber()))
        {
            var cells = found.ToDictionary(f => f.Value.Key, f => Cell(row.Cell(f.Key), f.Value));
            if (cells.Values.All(c => c is { Value: null, Error: null })) continue;
            if (result.Count == MaxRows) throw new DomainException($"The sheet has more than {MaxRows:#,0} rows. Split it into several files.");
            result.Add(new UploadRow(row.RowNumber(), cells));
        }
        if (result.Count == 0) throw new DomainException($"Sheet {sheet.Name} has no rows below the headers.");
        return new UploadSheet(sheet.Name, result, ignored.Take(20).ToList());
    }

    private static string HeaderText(IXLCell cell) => Raw(cell) is { IsText: true } v ? v.GetText().Trim() : "";

    /// <summary>A formula counts with the result Excel stored: nothing is calculated here.</summary>
    private static XLCellValue Raw(IXLCell cell) => cell.HasFormula ? cell.CachedValue : cell.Value;

    /// <summary>The value as text, decimal, bool or DateOnly; blank text is null.</summary>
    private static UploadCell Cell(IXLCell cell, UploadColumn column)
    {
        var v = Raw(cell);
        if (v.IsBlank) return cell.HasFormula ? new(null, "The formula has no stored result. Open the file in Excel and save it.") : default;
        if (v.IsError) return new(null, "The cell shows an Excel error.");
        if (v.IsBoolean) return new(v.GetBoolean());
        if (v.IsDateTime) return new(DateOnly.FromDateTime(v.GetDateTime()));
        if (v.IsTimeSpan) return new(null, "Excel turned this into a time. Format the cell as text and type it again.");
        if (v.IsText)
        {
            var text = v.GetText().Trim();
            if (text.Length == 0) return default;
            return ScientificPattern().IsMatch(text)
                ? new(null, $"{text} was shortened by Excel. Format the cell as text and type the whole number.") : new(text);
        }
        var number = v.GetNumber();
        if (Math.Abs(number) >= 1e15) return new(null, "Excel keeps only 15 digits of a number. Format the cell as text and type it again.");
        var d = (decimal)number;
        var format = cell.Style.NumberFormat.Format;
        if (column.Percent && (format.Contains('%') || cell.Style.NumberFormat.NumberFormatId is 9 or 10)) d *= 100;   // 18% is stored as 0.18
        if (format.Length > 1 && format.All(c => c == '0') && d >= 0 && d == Math.Truncate(d))
            return new(new PaddedNumber(d, d.ToString(format, CultureInfo.InvariantCulture)));
        return new(d);
    }

    /// <summary>401 in a cell with the number format 0000 is read by people as 0401: a code column takes it like that.</summary>
    private sealed record PaddedNumber(decimal Number, string Shown);

    /// <summary>Turns a cell into what the request parameter takes. Throws <see cref="DomainException"/> with what is wrong.</summary>
    public static object? ToType(object? value, Type type, UploadColumn column)
    {
        if (value is null) return null;
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (value is PaddedNumber p) value = type == typeof(string) ? p.Shown : p.Number;
        if (type == typeof(string))
        {
            if (value is DateOnly) throw new DomainException("Excel turned this into a date. Format the cell as text and type it again.");
            var text = value switch { decimal d => Plain(d), bool b => b ? "Yes" : "No", _ => (string)value };
            if (column.Options is null) return text;
            return column.Options.FirstOrDefault(o => UploadColumn.Normal(o) == UploadColumn.Normal(text))
                ?? throw new DomainException($"{Short(text)} isn't one of {string.Join(", ", column.Options)}.");
        }
        if (type == typeof(bool))
            return value switch
            {
                bool b => b,
                1m => true,
                0m => false,
                string s when s.ToLowerInvariant() is "yes" or "y" or "true" or "active" or "1" => true,
                string s when s.ToLowerInvariant() is "no" or "n" or "false" or "inactive" or "0" => false,
                _ => throw new DomainException($"{Shown(value)} isn't Yes or No."),
            };
        if (type == typeof(DateOnly))
        {
            if (value is DateOnly date) return date;
            // Day first, as written in India.
            string[] formats = ["yyyy-MM-dd", "d/M/yyyy", "d-M-yyyy", "d.M.yyyy", "d MMM yyyy", "d-MMM-yyyy", "d MMMM yyyy"];
            return value is string s && DateOnly.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                ? parsed : throw new DomainException($"{Shown(value)} isn't a date. Type it like 31-12-2026.");
        }
        if (type == typeof(decimal) || type == typeof(int))
        {
            var number = value switch { decimal d => d, string s => Number(s), _ => null } ?? throw new DomainException($"{Shown(value)} isn't a number.");
            if (type == typeof(decimal)) return Math.Round(number, column.Decimals, MidpointRounding.AwayFromZero);
            number = Math.Round(number, 6);
            if (number != Math.Truncate(number)) throw new DomainException($"{Plain(number)} isn't a whole number.");
            return Math.Abs(number) <= int.MaxValue ? (int)number : throw new DomainException($"{Plain(number)} is too large.");
        }
        throw new InvalidOperationException($"Column {column.Header}: no conversion to {type.Name}.");
    }

    /// <summary>"₹ 1,23,456.50" and "18 %" are numbers; "1.234,50" isn't (it would come out a thousand times too small).</summary>
    private static decimal? Number(string s)
    {
        s = s.Replace("₹", "").Replace("Rs.", "", StringComparison.OrdinalIgnoreCase).TrimEnd('%').Trim();
        return NumberPattern().IsMatch(s) && decimal.TryParse(s.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    public static string Plain(decimal d) => d.ToString("0.##########", CultureInfo.InvariantCulture);
    public static string Shown(object? value) => value switch
    {
        null => "blank",
        decimal d => Plain(d),
        bool b => b ? "Yes" : "No",
        DateOnly d => d.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture),
        int n => n.ToString(CultureInfo.InvariantCulture),
        _ => Short(value.ToString()!),
    };
    private static string Short(string s) => s.Length > 60 ? s[..60] + "…" : s;

    // ---------------------------------------------------------------- Writing
    /// <param name="types">What each column takes: text columns are formatted as text so Excel leaves codes and phone numbers alone.</param>
    /// <param name="lists">The values offered for columns with a <c>Lookup</c>.</param>
    public static byte[] Write(string sheetName, IReadOnlyList<UploadColumn> columns, IReadOnlyDictionary<string, Type> types,
        IReadOnlyDictionary<string, IReadOnlyList<string>> lists, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet(sheetName);
        var help = book.AddWorksheet("How to fill");
        var choices = book.AddWorksheet("Lists");
        var listColumn = 0;

        for (var i = 0; i < columns.Count; i++)
        {
            var c = columns[i];
            var type = Nullable.GetUnderlyingType(types[c.Key]) ?? types[c.Key];
            var column = sheet.Column(i + 1);
            column.Width = c.Width;
            if (type == typeof(string)) column.Style.NumberFormat.Format = "@";
            else if (type == typeof(DateOnly)) column.Style.NumberFormat.Format = "dd-mm-yyyy";

            var head = sheet.Cell(1, i + 1);
            head.SetValue(c.Required ? c.Header + " *" : c.Header);
            head.Style.Font.Bold = true;
            head.Style.Font.FontColor = XLColor.White;
            head.Style.Fill.BackgroundColor = XLColor.FromHtml(c.Required ? "#1D4ED8" : "#475569");

            var options = type == typeof(bool) ? UploadColumn.YesNo : c.Options ?? (c.Lookup is { } l ? lists.GetValueOrDefault(l) : null);
            if (options is { Count: > 0 })
            {
                listColumn++;
                choices.Cell(1, listColumn).SetValue(c.Header);
                choices.Column(listColumn).Width = 24;
                for (var r = 0; r < options.Count; r++) choices.Cell(r + 2, listColumn).SetValue(Clean(options[r]));
                var check = sheet.Range(2, i + 1, MaxRows + 1, i + 1).CreateDataValidation();
                check.List(choices.Range(2, listColumn, options.Count + 1, listColumn), true);
                check.ShowErrorMessage = false;   // the upload says what is wrong, and some lists take new values
            }
        }
        sheet.SheetView.FreezeRows(1);

        for (var n = 0; n < rows.Count; n++)
            for (var i = 0; i < columns.Count; i++)
            {
                var cell = sheet.Cell(n + 2, i + 1);
                switch (rows[n].GetValueOrDefault(columns[i].Key))
                {
                    case null: break;
                    case string s: cell.SetValue(Clean(s)); break;   // as text: "=1+1" in a name stays text
                    case decimal d: cell.SetValue(d); break;
                    case int d: cell.SetValue(d); break;
                    case bool b: cell.SetValue(b ? "Yes" : "No"); break;
                    case DateOnly d: cell.SetValue(d.ToDateTime(TimeOnly.MinValue)); cell.Style.NumberFormat.Format = "dd-mm-yyyy"; break;
                    case var other: throw new InvalidOperationException($"Column {columns[i].Header}: can't write {other.GetType().Name}.");
                }
            }

        string[] heads = ["Column", "Needed", "What to fill in", "Example"];
        for (var i = 0; i < heads.Length; i++) help.Cell(1, i + 1).SetValue(heads[i]);
        help.Row(1).Style.Font.Bold = true;
        for (var i = 0; i < columns.Count; i++)
        {
            var c = columns[i];
            help.Cell(i + 2, 1).SetValue(c.Header);
            help.Cell(i + 2, 2).SetValue(c.Required ? "Yes" : "");
            help.Cell(i + 2, 3).SetValue(string.Join(" ", new[] { c.Options is null ? null : $"One of: {string.Join(", ", c.Options)}.", c.Note }.Where(x => x is not null)));
            help.Cell(i + 2, 4).SetValue(c.Example ?? "");
        }
        help.Cell(columns.Count + 3, 1).SetValue($"Fill in the sheet \"{sheetName}\", one record per row, then upload the file. "
            + $"At most {MaxRows:#,0} rows. A blank cell leaves an existing record as it is.");
        (help.Column(1).Width, help.Column(2).Width, help.Column(3).Width, help.Column(4).Width) = (22, 9, 90, 28);
        help.SheetView.FreezeRows(1);

        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>Control characters aren't allowed in the file's XML.</summary>
    private static string Clean(string s) => new(s.Where(ch => !char.IsControl(ch) || ch is '\n' or '\r' or '\t').ToArray());
}
