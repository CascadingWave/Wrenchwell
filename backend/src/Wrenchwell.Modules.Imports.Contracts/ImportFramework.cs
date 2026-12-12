using System.Globalization;

namespace Wrenchwell.Modules.Imports.Contracts;

// Round R5a additions to the import contract (additive: no existing member changed). The framework (module
// Wrenchwell.Modules.Imports) implements IImportKeyMap and honours IImportParentLink; templates may use ImportCells.

/// <summary>
/// Where an external key points (AST-08 idempotency). Keys applied earlier in the running batch (dry run or commit)
/// come first, then the newest committed batch that is not undone (app.import_row_result of committed batches). A
/// template whose records carry their own external_key column (assets, locations) may look there instead.
/// </summary>
public interface IImportKeyMap
{
    Task<Guid?> FindAsync(string targetKind, string externalKey, CancellationToken ct = default);
}

/// <summary>
/// Optional: a template whose rows can point at a parent row of the same file (locations, assets, asset hierarchy).
/// The framework then flags rows that form a parent cycle inside the file as errors ("cycle in file") and applies
/// parents before their children, whatever the order of the file. Row numbers stay those of the file.
/// </summary>
public interface IImportParentLink
{
    /// <summary>The column holding the parent's external key (blank = no parent in this file).</summary>
    string ParentKeyColumn { get; }
}

/// <summary>Statuses of app.import_batch.status.</summary>
public static class ImportBatchStatuses
{
    public const string Uploaded = "uploaded";
    public const string Validated = "validated";
    public const string DryRunDone = "dry_run_done";
    public const string Committed = "committed";
    public const string Rejected = "rejected";
    public const string Undone = "undone";

    /// <summary>An unfinished import (a draft) its owner or an administrator discarded, or the draft lifetime ended (M025, UX1).</summary>
    public const string Discarded = "discarded";

    public static readonly string[] All = [Uploaded, Validated, DryRunDone, Committed, Rejected, Undone, Discarded];

    /// <summary>An uncommitted batch (a draft, UI Standard v2 rule 10.4): staged and checked, or dry run done; nothing imported yet.</summary>
    public static bool IsUncommitted(string status) => status is Validated or DryRunDone;

    /// <summary>The import wizard step a draft resumes at (of <see cref="DraftSteps"/>): Choose mode after staging, Commit after the dry run.</summary>
    public static int? DraftStep(string status) => status switch
    {
        Validated => 3,
        DryRunDone => 5,
        _ => null,
    };

    /// <summary>Steps of the import wizard (template, file, mode, dry run, commit).</summary>
    public const int DraftSteps = 5;
}

/// <summary>app.import_batch.mode.</summary>
public static class ImportModes
{
    public const string CreateOnly = "create_only";
    public const string Update = "update";
}

/// <summary>Row outcomes the framework itself sets (in addition to <see cref="ImportOutcomes"/>).</summary>
public static class ImportRowStates
{
    /// <summary>Staged, not applied (or not imported because the batch was rejected).</summary>
    public const string Pending = "pending";

    /// <summary>A bad row left out by skip-bad-rows mode at commit.</summary>
    public const string Skipped = "skipped";
}

/// <summary>Cell parsing shared by templates, so every template reads yes/no, dates and amounts the same way.</summary>
public static class ImportCells
{
    /// <summary>yes/no, true/false, y/n, 1/0 (case ignored); blank is <paramref name="blank"/>; anything else is null with ok=false.</summary>
    public static bool TryBool(string? value, bool blank, out bool result)
    {
        result = blank;
        if (string.IsNullOrWhiteSpace(value)) return true;
        switch (value.Trim().ToLowerInvariant())
        {
            case "yes" or "y" or "true" or "1":
                result = true;
                return true;
            case "no" or "n" or "false" or "0":
                result = false;
                return true;
            default:
                return false;
        }
    }

    /// <summary>ISO date YYYY-MM-DD only (no locale guessing); blank is null and ok.</summary>
    public static bool TryDate(string? value, out DateOnly? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (!DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
        result = d;
        return true;
    }

    /// <summary>A plain decimal with a dot separator (no currency sign, no thousands separator); blank is null and ok.</summary>
    public static bool TryDecimal(string? value, out decimal? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (!decimal.TryParse(value.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d)) return false;
        result = d;
        return true;
    }

    /// <summary>The trimmed value or null when blank.</summary>
    public static string? Text(IReadOnlyDictionary<string, string?> values, string column) =>
        values.TryGetValue(column, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
}
