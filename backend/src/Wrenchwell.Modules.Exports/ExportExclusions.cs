namespace Wrenchwell.Modules.Exports;

/// <summary>
/// Tables the complete organization export leaves out on purpose (PLT-41 completeness otherwise holds: every table with an
/// org_id column is exported). The list is named and short so that an exclusion is always a visible decision, never an
/// accident; the export completeness test expects exactly this list.
/// </summary>
public static class ExportExclusions
{
    /// <summary>
    /// Per-person interface settings, not tenant records (Orchestrator ruling 2026-11-01, change run UX1):
    /// app.person_preference (M025) holds each person's menu groups, favorites, recent items, view options and saved
    /// filters. Row-level security shows a row only to its own person, it carries no business data and no audit meaning,
    /// so it is neither a data file nor a schema entry in the export.
    /// </summary>
    public static readonly IReadOnlyList<string> PersonalTables = ["app.person_preference"];

    /// <summary>
    /// Run 8 (D36, MR8-08, finding G14; reviewed change, register entry K8-07): tables whose rows are device or push
    /// credentials. A tenant export must never carry them: app.mobile_refresh_token holds rotating session credentials
    /// (sha256, but still a credential record). Run 8 R4a (MR8-20, D36; REVIEWED change, register K8-07 follow-up):
    /// app.push_registration holds device push tokens (Data Protection ciphertext, still a credential) and
    /// app.push_provider_setting holds the provider credential. Each addition is a visible decision; the completeness
    /// test lists them exactly.
    /// </summary>
    /// Run 18 R1 (F1974; reviewed change): app.intake_link_qr_once holds the key-ring-sealed intake link token for its one QR take.
    public static readonly IReadOnlyList<string> SecretTables = ["app.mobile_refresh_token", "app.push_registration", "app.push_provider_setting", "app.intake_link_qr_once"];

    /// <summary>
    /// Run 8 (D36): single columns excluded from an otherwise exported table. app.mobile_device is tenant data (the
    /// registry) but its secret_hash authenticates the quarantine intake and must never leave in an export.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> SecretColumnsByTable =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["app.mobile_device"] = ["secret_hash"],
            // review fix R1a-3 (D36): the mobile access token hash on app.session is a live credential, never exported
            ["app.session"] = ["access_token_hash"],
        };

    /// <summary>Whether a table (schema.table) is left out of the complete export.</summary>
    public static bool Excludes(string table) =>
        PersonalTables.Contains(table, StringComparer.Ordinal) || SecretTables.Contains(table, StringComparer.Ordinal);

    /// <summary>The columns of an exported table that are left out (empty for most tables).</summary>
    public static string[] ExcludedColumns(string table) =>
        SecretColumnsByTable.TryGetValue(table, out var columns) ? columns : [];
}
