using System.Text.Json;

namespace Wrenchwell.Modules.Retention.Contracts;

/// <summary>Run 15 R1 (REC-09, PD6): a signing statement shown before the credential prompt (only a supplied text, never a placeholder).</summary>
public sealed record SigningStatementView(string Code, int Version, string Text);

/// <summary>
/// Run 15 R1 (REC-09, PD6): the one owner of the signing statement (R4 extends it with the customer's own statement setting, REC-48).
/// <see cref="Resolve"/> is pure over the pinned content's <c>signing_statements</c> array: it returns the newest item in force on the given date
/// only when its text_status is "supplied" and it has a body; a placeholder item returns null.
/// </summary>
public static class SigningStatementResolver
{
    public const string Key = "signing_statements";

    public const string DefaultCode = "default";
    public const string Supplied = "supplied";
    public const string Placeholder = "placeholder";

    public static SigningStatementView? Resolve(JsonElement? signingStatements, DateOnly onDate, string code = DefaultCode)
    {
        if (signingStatements is not { ValueKind: JsonValueKind.Array } items) return null;
        // the newest item of the code in force on the date (latest effective_from, then the highest version); a placeholder in force hides any older text
        JsonElement? best = null;
        (DateOnly From, int Version) bestKey = default;
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Str(item, "code") != code) continue;
            if (!DateOnly.TryParseExact(Str(item, "effective_from"), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var from)
                || from > onDate) continue;
            var version = item.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
            if (best is null || (from, version).CompareTo(bestKey) > 0)
            {
                best = item;
                bestKey = (from, version);
            }
        }

        if (best is not { } chosen || Str(chosen, "text_status") != Supplied || Str(chosen, "body") is not { } body || string.IsNullOrWhiteSpace(body)) return null;
        return new SigningStatementView(code, bestKey.Version, body);
    }

    /// <summary>Run 15 R4 (REC-48 item 8, RC13): the code of the customer's own statement (the protected setting).</summary>
    public const string CustomerCode = "customer";

    /// <summary>Run 15 R4 (RC13): the protected regulated_records pack setting that holds the customer's own statement text (default empty, never shipped).</summary>
    public const string SettingKey = "regulated_records.signing_statement_text";

    /// <summary>
    /// Run 15 R4 (REC-48 item 8, RC13): the customer's statement in force (drafted with a reason and approved by a second administrator) wins,
    /// code customer with the approved setting's version; with no text, R1's <see cref="Resolve"/> of the content item (a placeholder shows nothing).
    /// </summary>
    public static SigningStatementView? ResolveWithCustomer(JsonElement? signingStatements, DateOnly onDate, string? customerText, int customerVersion) =>
        string.IsNullOrWhiteSpace(customerText) ? Resolve(signingStatements, onDate) : new SigningStatementView(CustomerCode, customerVersion, customerText.Trim());

    private static string? Str(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
