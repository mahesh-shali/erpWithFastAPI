using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// ---------- Master › General › Excel Upload ----------
public record UploadColumnDto(string Header, bool Required, string? Note, IReadOnlyList<string> Options);
/// <param name="Route">The master's own screen.</param>
/// <param name="Match">The column existing records are found by.</param>
/// <param name="CanRead">May download the records in it.</param>
public record UploadKindDto(string Key, string Name, string Route, string Match, bool CanRead, bool CanAdd, bool CanUpdate, IReadOnlyList<UploadColumnDto> Columns);

/// <param name="Content">The .xlsx file as base64.</param>
/// <param name="UpdateExisting">Change records that are in the master already; otherwise their rows are left out.</param>
/// <param name="Import">False = only check the file. True = save it, if no row has an error.</param>
public record MasterUploadRequest([Required, MaxLength(260)] string FileName, [Required] string Content, bool UpdateExisting = false, bool Import = false);

/// <param name="Row">Row number in the sheet.</param>
public record UploadProblemDto(string Severity, int Row, string? Column, string Message);
/// <param name="Action">Add or Change.</param>
/// <param name="Changes">What a change replaces, e.g. "Sales price: 100 → 120".</param>
public record UploadRowDto(int Row, string Action, string Key, string? Name, IReadOnlyList<string> Changes);
/// <param name="Imported">The rows were saved.</param>
/// <param name="Problems">At most the first 200, errors first; the counts are complete.</param>
/// <param name="Preview">At most the first 200 rows that add or change something.</param>
/// <param name="IgnoredColumns">Headers in the sheet that aren't part of this master.</param>
public record MasterUploadResultDto(string Kind, string Sheet, bool Imported, int Rows, int Added, int Changed, int Same, int Skipped,
    int Errors, int Warnings, IReadOnlyList<UploadProblemDto> Problems, IReadOnlyList<UploadRowDto> Preview, IReadOnlyList<string> IgnoredColumns);
