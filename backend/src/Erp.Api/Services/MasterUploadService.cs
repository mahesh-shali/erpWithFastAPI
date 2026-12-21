using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Npgsql;

namespace Erp.Api.Services;

public interface IMasterUploadService
{
    Task<IReadOnlyList<UploadKindDto>> KindsAsync(CancellationToken ct);
    Task<ExportFileDto> FileAsync(string kind, bool withData, CancellationToken ct);
    Task<MasterUploadResultDto> UploadAsync(string kind, MasterUploadRequest req, CancellationToken ct);
}

/// <summary>
/// Master › General › Excel Upload: adds and changes masters from a workbook. Checking and importing run the same code on the same
/// rows; an import saves only when no row has an error, in one transaction, so a file is never half in. The file isn't kept.
/// </summary>
public sealed class MasterUploadService(ErpDbContext db, ITenantContext tenant, IPermissionService permissions, IStockPosting posting,
    IDistributedCache cache, TimeProvider clock) : IMasterUploadService
{
    /// <summary>A 3 MB file as base64, with room for the rest of the JSON. The nginx files and the desktop bridge allow the same.</summary>
    public const int MaxRequestBytes = 5 * 1024 * 1024;
    private const int MaxListed = 200;

    private Task<bool> May(MasterSheet sheet, PageAction action, CancellationToken ct) =>
        permissions.HasAsync(tenant.UserId, tenant.OrganizationId, sheet.PageKey, action, ct);

    private static MasterSheet Sheet(string kind) =>
        MasterSheet.All().FirstOrDefault(s => s.Key == kind) ?? throw new NotFoundException("There is no such upload.");
    /// <summary>A sheet name can't have a slash.</summary>
    private static string SheetName(MasterSheet sheet) => sheet.Name.Replace(" / ", " ");

    public async Task<IReadOnlyList<UploadKindDto>> KindsAsync(CancellationToken ct)
    {
        var kinds = new List<UploadKindDto>();
        foreach (var s in MasterSheet.All())
        {
            var (read, add, update) = (await May(s, PageAction.Read, ct), await May(s, PageAction.Write, ct), await May(s, PageAction.Update, ct));
            if (add || update)
                kinds.Add(new UploadKindDto(s.Key, s.Name, s.Route, s.Columns[0].Header, read, add, update, s.Columns.Select(c =>
                    new UploadColumnDto(c.Header, c.Required, c.Note, s.Types[c.Key] == typeof(bool) ? UploadColumn.YesNo : c.Options ?? [])).ToList()));
        }
        return kinds;
    }

    public async Task<ExportFileDto> FileAsync(string kind, bool withData, CancellationToken ct)
    {
        var sheet = Sheet(kind);
        var may = withData ? await May(sheet, PageAction.Read, ct) : await May(sheet, PageAction.Write, ct) || await May(sheet, PageAction.Update, ct);
        if (!may) throw new ForbiddenException($"You have no right to {sheet.Name}.");
        await sheet.LoadAsync(db, ct);
        var rows = withData ? sheet.Export() : [];
        if (rows.Count > UploadWorkbook.MaxRows)
            throw new DomainException($"There are {rows.Count:#,0} records, and a file holds at most {UploadWorkbook.MaxRows:#,0}.");
        var bytes = UploadWorkbook.Write(SheetName(sheet), sheet.Columns, sheet.Types, sheet.Lists, rows);
        var name = withData ? $"{sheet.Key}_{clock.BusinessDate():yyyy-MM-dd}.xlsx" : $"{sheet.Key}_template.xlsx";
        return new ExportFileDto(name, UploadWorkbook.ContentType, Convert.ToBase64String(bytes), Base64: true);
    }

    public async Task<MasterUploadResultDto> UploadAsync(string kind, MasterUploadRequest req, CancellationToken ct)
    {
        var definition = Sheet(kind);
        var (canAdd, canUpdate) = (await May(definition, PageAction.Write, ct), await May(definition, PageAction.Update, ct));
        if (!canAdd && !canUpdate) throw new ForbiddenException($"You may not add or change records in {definition.Name}.");
        if (req.UpdateExisting && !canUpdate) throw new ForbiddenException($"You may not change records in {definition.Name}.");
        var file = await UploadWorkbook.ReadAsync(req.Content, definition.Columns, SheetName(definition),
            MasterSheet.All().Where(s => s.Key != kind).Select(SheetName).ToList(), ct);
        var store = req.Import && definition.ChangesItems ? await posting.EnsureDefaultStoreAsync(ct) : default;

        MasterUploadResultDto result;
        try
        {
            result = await db.InTransactionAsync(async () =>
            {
                // One import of a master at a time: customers and vendors have no unique name in the database that would stop doubles.
                if (req.Import)
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_xact_lock(hashtextextended({$"upload:{kind}:{tenant.OrganizationId}"}, 0))", ct);
                var sheet = Sheet(kind);   // a retry starts with a new one
                await sheet.LoadAsync(db, ct);
                List<RowResult> rows;
                db.ChangeTracker.AutoDetectChangesEnabled = false;   // SaveChanges looks once, not every Add
                try { rows = file.Rows.Select(r => sheet.Row(db, r, canAdd, canUpdate, req.UpdateExisting)).ToList(); }
                finally { db.ChangeTracker.AutoDetectChangesEnabled = true; }

                var save = req.Import && rows.All(r => !r.Failed);
                if (save)
                {
                    await db.SaveChangesAsync(ct);
                    await sheet.SavedAsync(posting, store, ct);
                }
                return Result(sheet, file, rows, save);
            }, ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConflictException("Someone added one of these records at the same moment. Nothing was saved: check the file again.");
        }
        finally { db.ChangeTracker.Clear(); }   // a check leaves rows applied to records that must not be saved

        if (result.Imported && definition.ChangesItems) await ProductService.InvalidateCacheAsync(cache, tenant.OrganizationId, ct);
        return result;
    }

    private static MasterUploadResultDto Result(MasterSheet sheet, UploadSheet file, List<RowResult> rows, bool imported)
    {
        var problems = rows.SelectMany(r => r.Problems).ToList();
        int Count(string action) => rows.Count(r => !r.Failed && r.Action == action);
        return new MasterUploadResultDto(sheet.Key, file.Name, imported, rows.Count, Count("Add"), Count("Change"), Count("Same"), Count("Skip"),
            problems.Count(p => p.Severity == "Error"), problems.Count(p => p.Severity != "Error"),
            problems.OrderBy(p => p.Severity == "Error" ? 0 : 1).ThenBy(p => p.Row).Take(MaxListed).ToList(),
            rows.Where(r => !r.Failed && r.Action is "Add" or "Change").Take(MaxListed)
                .Select(r => new UploadRowDto(r.Number, r.Action, r.Key, r.Name, r.Changes)).ToList(),
            file.Ignored);
    }
}
