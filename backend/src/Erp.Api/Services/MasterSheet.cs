using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

/// <summary>Codes of another master that rows refer to (unit, material, process).</summary>
internal sealed class CodeLookup(string what, string master, IEnumerable<(Guid Id, string Code, string Name, bool IsActive)> rows)
{
    private readonly List<(Guid Id, string Code, string Name, bool IsActive)> _rows = rows.OrderBy(r => r.Code, StringComparer.Ordinal).ToList();

    public IReadOnlyList<string> ActiveCodes => _rows.Where(r => r.IsActive).Select(r => r.Code).ToList();
    public string? CodeOf(Guid? id) => id is null ? null : _rows.Where(r => r.Id == id).Select(r => r.Code).FirstOrDefault();

    /// <summary>By code, else by name. An inactive one can stay where it is but can't be given to another record.</summary>
    public Guid Find(string text, Guid? current)
    {
        var hits = _rows.Where(r => Same(r.Code, text)).ToList();
        if (hits.Count == 0) hits = _rows.Where(r => Same(r.Name, text)).ToList();
        if (hits.Count == 0) throw new DomainException($"{what} {text} doesn't exist. Add it in {master} first.");
        if (hits.Count > 1) throw new DomainException($"{what} {text} could be {string.Join(" or ", hits.Select(h => h.Code))}: use the code.");
        if (!hits[0].IsActive && hits[0].Id != current) throw new DomainException($"{what} {hits[0].Code} is inactive.");
        return hits[0].Id;
    }
    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>What one row does, filled in while it is worked out.</summary>
internal sealed class RowResult(int number)
{
    public int Number { get; } = number;
    public List<UploadProblemDto> Problems { get; } = [];
    /// <summary>Columns with a usable value in this row.</summary>
    public HashSet<string> Filled { get; } = [];
    public bool Failed => Problems.Any(p => p.Severity == "Error");
    public bool FailedIn(UploadColumn c) => Problems.Any(p => p.Severity == "Error" && p.Column == c.Header);
    public void Error(string? column, string message) => Problems.Add(new("Error", Number, column, message));
    public void Warn(string? column, string message) => Problems.Add(new("Warning", Number, column, message));
    /// <summary>Add, Change, Same or Skip.</summary>
    public string Action { get; set; } = "Add";
    public string Key { get; set; } = "";
    public string? Name { get; set; }
    public IReadOnlyList<string> Changes { get; set; } = [];
}

/// <summary>One master that can be uploaded: its columns, and how a row becomes a record. Holds state: use a new one per upload.</summary>
internal abstract class MasterSheet(string key, string name, string pageKey, string route, UploadColumn[] columns)
{
    public string Key { get; } = key;
    public string Name { get; } = name;
    public string PageKey { get; } = pageKey;
    public string Route { get; } = route;
    /// <summary>The first one is what existing records are found by.</summary>
    public UploadColumn[] Columns { get; } = columns;

    public abstract IReadOnlyDictionary<string, Type> Types { get; }
    public abstract IReadOnlyDictionary<string, IReadOnlyList<string>> Lists { get; }
    /// <summary>Reads the records that are there and the masters they refer to. Tracked: rows are applied to them directly.</summary>
    public abstract Task LoadAsync(ErpDbContext db, CancellationToken ct);
    /// <summary>Applies one row to the tracked records. Nothing is saved here.</summary>
    public abstract RowResult Row(ErpDbContext db, UploadRow row, bool canAdd, bool canUpdate, bool updateExisting);
    public abstract IReadOnlyList<IReadOnlyDictionary<string, object?>> Export();
    /// <summary>After the records were saved, in the same transaction.</summary>
    public virtual Task SavedAsync(IStockPosting posting, Guid storeId, CancellationToken ct) => Task.CompletedTask;
    public virtual bool ChangesItems => false;

    public static MasterSheet[] All() =>
        [new ItemSheet(), new CustomerSheet(), new VendorSheet(), new HsnSheet(), new MaterialSheet(), new ProcessSheet(), new MachineSheet()];
}

/// <summary>
/// The rules are those of the master's own screen: a row becomes its <typeparamref name="TReq"/> (checked with the same validation
/// attributes) and goes through the same Apply. Columns, request parameters and entity properties go by the same names.
/// </summary>
internal abstract class MasterSheet<T, TReq>(string key, string name, string pageKey, string route, params UploadColumn[] columns)
    : MasterSheet(key, name, pageKey, route, columns) where T : class where TReq : class
{
    private static readonly ConstructorInfo Ctor = typeof(TReq).GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
    private static readonly ParameterInfo[] Parameters = Ctor.GetParameters();
    private static readonly Dictionary<string, PropertyInfo> Properties = Parameters.Select(p => typeof(T).GetProperty(p.Name!))
        .OfType<PropertyInfo>().ToDictionary(p => p.Name);

    private readonly Dictionary<string, List<T>> _existing = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Type> _types = columns.ToDictionary(c => c.Key,
        c => c.Lookup is not null ? typeof(string) : Parameters.FirstOrDefault(p => p.Name == c.Key)?.ParameterType ?? typeof(decimal?));

    /// <summary>Other masters by <see cref="UploadColumn.Lookup"/>, where the record keeps an id.</summary>
    protected Dictionary<string, CodeLookup> Lookups { get; } = [];
    /// <summary>Values offered in the sheet by <see cref="UploadColumn.Lookup"/>, where the record keeps the text.</summary>
    protected Dictionary<string, IReadOnlyList<string>> Suggestions { get; } = [];

    public override IReadOnlyDictionary<string, Type> Types => _types;
    public override IReadOnlyDictionary<string, IReadOnlyList<string>> Lists =>
        Lookups.Select(l => KeyValuePair.Create(l.Key, l.Value.ActiveCodes)).Concat(Suggestions).ToDictionary(l => l.Key, l => l.Value);

    protected abstract T New();
    protected abstract void Apply(T e, TReq req);
    protected virtual Task LookupsAsync(ErpDbContext db, CancellationToken ct) => Task.CompletedTask;
    /// <summary>What a new record gets for columns left blank, where that isn't the request's own default.</summary>
    protected virtual void Defaults(Dictionary<string, object?> values) { }
    /// <summary>Checks and changes beyond the request's attributes. <paramref name="old"/> is null for a new record.</summary>
    protected virtual void Check(ErpDbContext db, RowResult row, Dictionary<string, object?> values, T? old) { }
    /// <summary>The row was applied without an error.</summary>
    protected virtual void Applied(RowResult row, Dictionary<string, object?> values, T e, bool isNew) { }
    /// <summary>False for a column that is filled in but never read back (opening stock).</summary>
    protected virtual bool Shows(string key) => true;

    protected string Header(string key) => Columns.First(c => c.Key == key).Header;
    protected IEnumerable<T> Existing => _existing.Values.SelectMany(v => v);
    protected static string? Text(Dictionary<string, object?> values, string key) => values[key] as string;
    protected static UploadColumn Active => new("IsActive", "Active", Note: "Blank = Yes for a new record.", Example: "Yes", Width: 9);

    public override async Task LoadAsync(ErpDbContext db, CancellationToken ct)
    {
        await LookupsAsync(db, ct);
        foreach (var e in await db.Set<T>().ToListAsync(ct))
        {
            if (!_existing.TryGetValue(KeyOf(e), out var list)) _existing[KeyOf(e)] = list = [];
            list.Add(e);
        }
    }

    private string KeyOf(T e) => ((string)Properties[Columns[0].Key].GetValue(e)!).Trim();

    private T? Find(string key)
    {
        if (_existing.GetValueOrDefault(key) is not { } hits) return null;
        if (hits.Count == 1) return hits[0];
        // Older data may hold "abc" and "ABC": the exact one is meant.
        var exact = hits.Where(e => KeyOf(e) == key).ToList();
        return exact.Count == 1 ? exact[0]
            : throw new DomainException($"{hits.Count} records are called {key}, so it isn't clear which one is meant. Change them on their own screen.");
    }

    public override RowResult Row(ErpDbContext db, UploadRow row, bool canAdd, bool canUpdate, bool updateExisting)
    {
        var r = new RowResult(row.Number);
        var first = Columns[0];
        if (Value(r, row, first) is not string keyText)
        {
            if (!r.Failed) r.Error(first.Header, $"{first.Header} is missing.");
            return r;
        }
        r.Key = keyText;
        if (!_seen.TryAdd(keyText, row.Number))
        {
            r.Error(first.Header, $"{keyText} is in row {_seen[keyText]} as well.");
            return r;
        }
        T? old;
        try { old = Find(keyText); }
        catch (DomainException e)
        {
            if (updateExisting) r.Error(first.Header, e.Message);
            else r.Action = "Skip";
            return r;
        }
        if (old is not null && !updateExisting) { r.Action = "Skip"; return r; }
        if (old is null && !canAdd) { r.Error(null, $"{keyText} is new, and you may not add records to {Name}."); return r; }
        if (old is not null && !canUpdate) { r.Error(null, $"You may not change records in {Name}."); return r; }

        // What the request would carry if nothing changed; filled cells go over it.
        var values = Parameters.ToDictionary(p => p.Name!, p =>
            old is not null && Properties.TryGetValue(p.Name!, out var prop) ? prop.GetValue(old)
            : p.HasDefaultValue ? p.DefaultValue
            : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null);
        if (old is null)
        {
            Defaults(values);
            values[first.Key] = keyText;
        }
        foreach (var column in Columns.Skip(1))
        {
            var value = Value(r, row, column);
            if (value is null)
            {
                if (old is null && column.Required && !r.FailedIn(column)) r.Error(column.Header, $"{column.Header} is missing.");
                continue;
            }
            if (column.Lookup is { } l && Lookups.TryGetValue(l, out var lookup))
                try { value = lookup.Find((string)value, values[column.Key] as Guid?); }
                catch (DomainException e) { r.Error(column.Header, e.Message); continue; }
            values[column.Key] = value;
            r.Filled.Add(column.Key);
        }
        Validate(r, values);
        if (!r.Failed) Check(db, r, values, old);
        if (r.Failed) return r;

        var before = old is null ? null : Read(old);
        var entity = old ?? New();
        try { Apply(entity, (TReq)Ctor.Invoke(Parameters.Select(p => values[p.Name!]).ToArray())); }
        catch (DomainException e) { r.Error(null, e.Message); return r; }
        if (old is null) db.Add(entity);
        var after = Read(entity);
        r.Name = after.GetValueOrDefault("Name") is string n && n != keyText ? n : null;
        if (before is not null)
        {
            r.Changes = Columns.Where(c => before.ContainsKey(c.Key) && !Equals(before[c.Key], after[c.Key]))
                .Select(c => $"{c.Header}: {UploadWorkbook.Shown(before[c.Key])} → {UploadWorkbook.Shown(after[c.Key])}").ToList();
            r.Action = r.Changes.Count > 0 ? "Change" : "Same";
        }
        Applied(r, values, entity, old is null);
        return r;
    }

    private object? Value(RowResult r, UploadRow row, UploadColumn column)
    {
        if (!row.Cells.TryGetValue(column.Key, out var cell)) return null;
        if (cell.Error is { } error) { r.Error(column.Header, error); return null; }
        try { return UploadWorkbook.ToType(cell.Value, _types[column.Key], column); }
        catch (DomainException e) { r.Error(column.Header, e.Message); return null; }
    }

    /// <summary>The attributes sit on the record's constructor parameters, where MVC reads them and <c>Validator</c> doesn't.</summary>
    private void Validate(RowResult r, Dictionary<string, object?> values)
    {
        foreach (var column in Columns)
        {
            if (column.Lookup is { } l && Lookups.ContainsKey(l) || r.FailedIn(column) || Parameters.FirstOrDefault(p => p.Name == column.Key) is not { } p) continue;
            if (p.GetCustomAttributes<ValidationAttribute>().FirstOrDefault(a => !a.IsValid(values[column.Key])) is { } failed)
                r.Error(column.Header, failed switch
                {
                    RequiredAttribute => $"{column.Header} is missing.",
                    MaxLengthAttribute m => $"{column.Header} can have at most {m.Length} characters.",
                    RangeAttribute g => $"{column.Header} must be between {g.Minimum} and {g.Maximum}.",
                    EmailAddressAttribute => "This isn't an e-mail address.",
                    _ => failed.FormatErrorMessage(column.Header),
                });
        }
    }

    /// <summary>A record as the cells of its row: codes instead of ids.</summary>
    private Dictionary<string, object?> Read(T e) => Columns.Where(c => Properties.ContainsKey(c.Key) && Shows(c.Key)).ToDictionary(c => c.Key, c =>
    {
        var v = Properties[c.Key].GetValue(e);
        return c.Lookup is { } l && Lookups.TryGetValue(l, out var lookup) ? lookup.CodeOf(v as Guid?) : v;
    });

    public override IReadOnlyList<IReadOnlyDictionary<string, object?>> Export() =>
        Existing.OrderBy(KeyOf, StringComparer.OrdinalIgnoreCase).Select(Read).ToList();
}
