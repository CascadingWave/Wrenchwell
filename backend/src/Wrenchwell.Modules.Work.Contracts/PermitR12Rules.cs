using System.Globalization;
using System.Text.Json.Nodes;

namespace Wrenchwell.Modules.Work.Contracts;

/// <summary>
/// Run 12 R2 pure permit rules (S17 b, c, d, e, h, j; SAF-01, SAF-47, SAF-48, SAF-50, SAF-51): deterministic, no database, no literal threshold
/// (every number comes from the template version or the caller). The services (PermitService, the work-order permit path, the template service)
/// call them; the unit tests Wrenchwell.Tests.Unit/Run12/PermitRulesR12Tests hold the cases.
/// </summary>
public static class PermitR12Rules
{
    public const string KindDatetime = "datetime";
    private const int OffsetLength = 6;   // Run 12 R2e (WOM25): length of a "+hh:mm" offset suffix
    public const string KindPerson = "person";

    private static readonly string[] DateTimeFormats = ["yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"];

    /// <summary>The trimmed text of a value (a JSON string, or any other JSON scalar as written); null when absent, empty or whitespace.</summary>
    public static string? Text(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue v && v.TryGetValue<string>(out var s)) return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        if (node is JsonArray a) return a.Count == 0 ? null : node.ToJsonString();
        var text = node.ToJsonString();
        return string.IsNullOrWhiteSpace(text) || text == "null" ? null : text.Trim();
    }

    /// <summary>
    /// A condition {field_key, equals | in[]} against the permit's values: equals compares the trimmed text, in[] holds when the value is one of
    /// the list; a missing or empty value never holds. A null condition holds (min_wait_condition absent means always, spec 2.2).
    /// </summary>
    public static bool ConditionHolds(JsonObject? condition, JsonObject? values)
    {
        if (condition is null) return true;
        var key = Text(condition["field_key"]);
        if (key is null) return false;
        var value = values is not null && values.TryGetPropertyValue(key, out var node) ? Text(node) : null;
        if (value is null) return false;
        if (condition["equals"] is { } eq) return string.Equals(Text(eq), value, StringComparison.Ordinal);
        if (condition["in"] is JsonArray list) return list.Any(x => string.Equals(Text(x), value, StringComparison.Ordinal));
        return false;
    }

    /// <summary>The field is required now: required true, or required_when holds against the values.</summary>
    public static bool IsRequiredNow(PermitFieldDef field, JsonObject? values)
    {
        ArgumentNullException.ThrowIfNull(field);
        return field.Required == true || (field.RequiredWhen is { } when && ConditionHolds(when, values));
    }

    private static bool IsEmpty(JsonObject? values, string? key) => key is null || values is null || !values.TryGetPropertyValue(key, out var node) || Text(node) is null;

    /// <summary>S17b: every required (or required_when) field that is NOT post_sign and is empty in the values, in schema order (never only the first).</summary>
    public static IReadOnlyList<PermitFieldDef> MissingAtSigning(IReadOnlyList<PermitFieldDef> fields, JsonObject? values) =>
        [.. (fields ?? []).Where(f => f.PostSign != true && IsRequiredNow(f, values) && IsEmpty(values, f.Key))];

    /// <summary>Spec 2.2: every required (or required_when) post_sign field with no entry (recorded before or given in the cancel body).</summary>
    public static IReadOnlyList<PermitFieldDef> MissingAtCancel(IReadOnlyList<PermitFieldDef> fields, JsonObject? values, IReadOnlyCollection<string> enteredKeys) =>
        [
            .. (fields ?? []).Where(f => f.PostSign == true && f.Key is not null && IsRequiredNow(f, values) && !(enteredKeys ?? []).Contains(f.Key)
                                         && IsEmpty(values, f.Key)),
        ];

    /// <summary>The refusal text naming every missing field by label ("Enter Authorized entrants before signing" for one; every label for many).</summary>
    public static string MissingMessage(IReadOnlyList<PermitFieldDef> missing)
    {
        var labels = (missing ?? []).Select(f => f.Label ?? f.Key ?? string.Empty).ToList();
        var list = labels.Count switch
        {
            0 => string.Empty,
            1 => labels[0],
            _ => string.Join(", ", labels.Take(labels.Count - 1)) + " and " + labels[^1],
        };
        return $"Enter {list} before signing.";
    }

    /// <summary>Kind datetime: ISO 8601 WITH an offset (or Z) only; the instant in UTC. A value without an offset, or not a date-time, is false.</summary>
    public static bool TryDateTime(string? text, out DateTimeOffset utc)
    {
        utc = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        // an offset is required: Z or +hh:mm / -hh:mm at the end (a value without one is never read as local or as UTC)
        var hasOffset = t.EndsWith('Z') || t.EndsWith('z') || (t.Length > OffsetLength && (t[^6] == '+' || t[^6] == '-') && t[^3] == ':');
        if (!hasOffset || !DateTimeOffset.TryParseExact(t, DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
        utc = parsed.ToUniversalTime();
        return true;
    }

    /// <summary>Kind person: a user id (a UUID); anything else is false. Whether the user holds the field's role_code is the service's check.</summary>
    public static bool TryPerson(string? text, out Guid userId)
    {
        userId = Guid.Empty;
        return !string.IsNullOrWhiteSpace(text) && Guid.TryParseExact(text.Trim(), "D", out userId) && userId != Guid.Empty;
    }

    /// <summary>
    /// S17d: the minimum wait at cancel. With an anchor field: the condition must hold (else None); no anchor value gives AnchorMissing; the
    /// earliest close is anchor + minutes; before it NotReached, from it Reached. Without an anchor field the Run 9 rule stays: the wait runs
    /// from issuedAt (no issue time gives None). No minimum wait gives None.
    /// </summary>
    public static PermitMinimumWait MinimumWait(JsonObject? condition, JsonObject? values, string? anchorField, DateTimeOffset? anchor, int? minWaitMinutes,
        DateTimeOffset? issuedAt, DateTimeOffset now)
    {
        if (minWaitMinutes is not { } wait) return new PermitMinimumWait(PermitMinimumWait.None, null);
        DateTimeOffset from;
        if (!string.IsNullOrWhiteSpace(anchorField))
        {
            if (!ConditionHolds(condition, values)) return new PermitMinimumWait(PermitMinimumWait.None, null);
            if (anchor is not { } a) return new PermitMinimumWait(PermitMinimumWait.AnchorMissing, null);
            from = a;
        }
        else
        {
            if (issuedAt is not { } issued) return new PermitMinimumWait(PermitMinimumWait.None, null);
            from = issued;
        }

        var earliest = from.AddMinutes(wait);
        return new PermitMinimumWait(now < earliest ? PermitMinimumWait.NotReached : PermitMinimumWait.Reached, earliest);
    }

    /// <summary>S17j: the template of the group whose WhenFlag equals the flag state, or null when none (or more than one) matches.</summary>
    public static Guid? SelectByFlag(IReadOnlyList<PermitSelectorFact> group, bool flagSet)
    {
        var hits = (group ?? []).Where(g => g.WhenFlag == flagSet).Select(g => g.TemplateId).Distinct().ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    /// <summary>S17h: a requested duration is 1 minute up to the version's maximum (inclusive).</summary>
    public static bool DurationWithin(int requestedMinutes, int maxMinutes) => requestedMinutes >= 1 && requestedMinutes <= maxMinutes;

    /// <summary>The end of a permit activated at <paramref name="issuedAt"/>: issued + the requested duration, else + the version maximum.</summary>
    public static DateTimeOffset ExpiresAt(DateTimeOffset issuedAt, int? requestedMinutes, int maxMinutes) => issuedAt.AddMinutes(requestedMinutes ?? maxMinutes);

    /// <summary>SAF-01: effective_from is not before the publish day (the site-local day of the publish); null means the publish day.</summary>
    public static bool EffectiveFromAllowed(DateOnly? effectiveFrom, DateOnly publishDay) => effectiveFrom is not { } from || from >= publishDay;

    /// <summary>
    /// SAF-01 AC2: the version in force on <paramref name="today"/>: the published version with the latest effective_from on or before today
    /// (a version without effective_from counts as in force since always; on a tie the higher version number); null when none is in force yet.
    /// </summary>
    public static Guid? InForce(IReadOnlyList<PermitVersionFact> published, DateOnly today) =>
        (published ?? []).Where(v => v.EffectiveFrom is null || v.EffectiveFrom <= today)
            .OrderByDescending(v => v.EffectiveFrom ?? DateOnly.MinValue).ThenByDescending(v => v.VersionNo)
            .Select(v => (Guid?)v.VersionId).FirstOrDefault();

    /// <summary>SAF-47 AC2: the keys of locked fields of the prior published version that the next version drops, retypes or no longer requires.</summary>
    public static IReadOnlyList<string> LockedKeysMissing(IReadOnlyList<PermitFieldDef> prior, IReadOnlyList<PermitFieldDef> next)
    {
        var result = new List<string>();
        foreach (var p in (prior ?? []).Where(f => f.Locked == true && f.Key is not null))
        {
            var n = (next ?? []).FirstOrDefault(f => f.Key == p.Key);
            if (n is null || !string.Equals(n.Type, p.Type, StringComparison.Ordinal) || (p.Required == true && n.Required != true)) result.Add(p.Key!);
        }

        return result;
    }

    /// <summary>SAF-51: adding parent depends_on child closes a cycle (the child already depends on the parent, directly or through others, or parent == child).</summary>
    public static bool CreatesCycle(IReadOnlyCollection<PermitDependency> open, Guid parent, Guid child)
    {
        if (parent == child) return true;
        var edges = (open ?? []).GroupBy(d => d.Parent).ToDictionary(g => g.Key, g => g.Select(d => d.Child).ToList());
        var seen = new HashSet<Guid> { child };
        var stack = new Stack<Guid>([child]);
        while (stack.Count > 0)
        {
            var at = stack.Pop();
            if (at == parent) return true;
            foreach (var next in edges.GetValueOrDefault(at) ?? [])
            {
                if (seen.Add(next)) stack.Push(next);
            }
        }

        return false;
    }
}
