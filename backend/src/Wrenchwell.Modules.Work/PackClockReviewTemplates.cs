using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 12 R3 (SAF-25, SAF-26, SAF-31; spec R3 section 2; Addendum S1, S11; fork F739): the clock_templates and review_task_templates manifest
/// handlers, declared in R1 without handlers. The items are content data of the pack version (the handlers check their shapes; nothing is
/// written at load time, the catalog has no organization); an organization's clock templates and review templates are written when the pack is
/// switched on (<see cref="PackClockReviewTemplateProvisioner"/>). A regulated clock template must carry its hard maximum, a citation and an
/// effective date (SAF-25-AC3: refused clock_template_invalid, nothing registered). No regulatory number is a literal here: the length, the
/// maximum, the leads and the extension count are the item's data.
/// Run 14 R3 (RR12, RC5, F1332, F1335; Functional Spec Refrigerant R3 2.3): a clock_templates item may also carry kind (duration, capped,
/// fixed_date), cap_days or cap_months, cap_anchor, length_anchor, fixed_month, fixed_day, fixed_year_offset, start_event_code (an allow-listed
/// code or calc.&lt;event&gt;), start_event_filter (dotted-path equality; an array value means any of), repeat_event_policy (first, each_event),
/// next_template_code (a code of the same list), the pause rule (pause_allowed, pause_event_code and pause_event_filter, resume_event_code and
/// resume_event_filter, pause_extends_cap), variant_length (a regulated item only) and start_refused_notice (the notification type told when a
/// start cannot be made). Every other key is refused with the file and the path (every problem at once).
/// </summary>
public static partial class PackClockReviewItems
{
    public const string ClockTemplateInvalid = "clock_template_invalid";
    public const string ReviewTemplateInvalid = "review_task_template_invalid";
    public const string RegulatedNeedsMaximum = "A regulated clock needs a hard maximum, a citation and an effective date.";

    /// <summary>Content's repeat policy "first" (the default) is the engine's earliest_wins.</summary>
    public const string PolicyFirst = "first";

    [GeneratedRegex(@"^[a-z][a-z0-9_]*(\.[a-z0-9_]+)*$")]
    internal static partial Regex DottedCode();

    [GeneratedRegex(@"^[a-z][a-z0-9_]{1,59}$")]
    internal static partial Regex RoleTemplateCode();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]{0,59}(\.[A-Za-z0-9_]{1,60}){0,5}$")]
    internal static partial Regex FilterPath();

    // Run 13 R4 (FLT-49 AC5, F1225): hours and working_days join days and months; hours is allowed on a regulated template (its hard maximum,
    // citation and effective date are still required)
    internal static readonly string[] Units = [ClockUnits.Days, ClockUnits.Months, ClockUnits.Hours, ClockUnits.WorkingDays];

    /// <summary>Run 14 R3: the content kinds of a clock item (working days is the unit working_days of a duration).</summary>
    internal static readonly string[] Kinds = [ClockKinds.Duration, ClockKinds.Capped, ClockKinds.FixedDate];

    internal static readonly string[] Policies = [PolicyFirst, ClockRepeatPolicies.EachEvent];

    /// <summary>Run 14 R3 (spec 2.3): every key a clock_templates item may carry (the shipped keys of Runs 12 and 13 and the R3 keys).</summary>
    internal static readonly string[] ClockKeys =
    [
        "code", "name", "regulated", "unit", "value", "hard_max_months", "hard_max_action", "extension_max_count", "schedule", "start_day_counts", "end_inclusive", "roll",
        "counting_status", "citation", "effective_from", "warn_lead_days", "auto_suspend", "starter", "starter_label",
        "kind", "cap_days", "cap_months", "cap_anchor", "length_anchor", "fixed_month", "fixed_day", "fixed_year_offset", "start_event_code", "start_event_filter",
        "repeat_event_policy", "next_template_code", "pause_allowed", "pause_event_code", "pause_event_filter", "resume_event_code", "resume_event_filter", "pause_extends_cap",
        "variant_length", "start_refused_notice",
        "start_rules", // F1330: one start rule per calculation [{start_event_code, start_event_filter}], merged into one filter (a differing value becomes any of)
        "start_by", "optional", "advisory", // RC5, RC7, F1331: who starts the clock (hook: a later round's port), optional and advisory flags (shown, never computed)
        "variants", "start_event_label", // Run 14 R4 (REF-40, REF-39): [{code, value, cap_days?}] (the version's variant length and cap) and the start event's display label
        "overdue_notice", // Run 14 R5 (F1423, REF-52-AC5; H25): the notice type the overdue notifier sends for this clock
        // Run 13b R2 (HR6, HR9, HCF-20, HCF-21; M257): an hour clock's warning leads and escalation steps (whole hours; an escalation step may be 0,
        // the first instant past the due), the strict "more than" breach, and the pack setting keys its leads and recipients are read from
        "warn_lead_hours", "escalation_hours", "breach_strict", "warn_lead_setting", "recipient_setting", "escalation_recipient_setting",
    ];

    internal static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    internal static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    internal static bool Has(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null;

    internal static int[] Ints(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32())] : [];

    internal static string[] Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : [];

    internal static DateOnly? Date(JsonElement e, string name) =>
        Str(e, name) is { } s && DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>A filter object's raw JSON text (null when absent).</summary>
    internal static string? Filter(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v.GetRawText() : null;

    /// <summary>
    /// F1330: the start event code and filter of an item: its start_rules merged into one filter (a key whose values differ between the rules
    /// becomes a list, any of; a key not in every rule is dropped), else start_event_code and start_event_filter.
    /// </summary>
    internal static (string? Code, string? Filter) StartOf(JsonElement item)
    {
        if (!item.TryGetProperty("start_rules", out var rules) || rules.ValueKind != JsonValueKind.Array || rules.GetArrayLength() == 0)
        {
            var code = Str(item, "start_event_code");
            return (code, code is null ? null : Filter(item, "start_event_filter"));
        }

        var list = rules.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object).ToList();
        var first = Str(list[0], "start_event_code");
        var filters = list.Select(r => r.TryGetProperty("start_event_filter", out var f) && f.ValueKind == JsonValueKind.Object ? JsonNode.Parse(f.GetRawText()) as JsonObject : null).ToList();
        if (filters.Any(f => f is null || f.Count == 0)) return (first, null); // a rule without a filter takes every event of the code
        var merged = new JsonObject();
        foreach (var (key, _) in filters[0]!)
        {
            if (!filters.All(f => f!.ContainsKey(key))) continue;
            var values = new List<JsonNode>();
            foreach (var f in filters)
            {
                var v = f![key]!;
                IEnumerable<JsonNode> each = v is JsonArray a ? a.Select(x => x!) : new[] { v };
                foreach (var one in each)
                    if (!values.Any(x => JsonNode.DeepEquals(x, one))) values.Add(one.DeepClone());
            }

            merged[key] = values.Count == 1 ? values[0] : new JsonArray([.. values]);
        }

        return (first, merged.ToJsonString());
    }

    /// <summary>
    /// Run 14 review fix R3-5: whether the start rules merge into one filter that matches exactly their union (StartOf): every rule has a filter
    /// with the same keys and the values differ in at most one key (a rule without a filter takes every event, which the merge keeps exact too).
    /// Rules differing in two keys would merge into their cross product and start on a mixed event no rule names, so such content is refused.
    /// </summary>
    internal static bool MergesExactly(JsonElement rules)
    {
        var filters = rules.EnumerateArray().Select(r => r.ValueKind == JsonValueKind.Object && r.TryGetProperty("start_event_filter", out var f) && f.ValueKind == JsonValueKind.Object
            ? JsonNode.Parse(f.GetRawText()) as JsonObject : null).ToList();
        if (filters.Any(f => f is null || f.Count == 0)) return true;
        var keys = filters[0]!.Select(p => p.Key).Order(StringComparer.Ordinal).ToList();
        if (filters.Any(f => !f!.Select(p => p.Key).Order(StringComparer.Ordinal).SequenceEqual(keys, StringComparer.Ordinal))) return false;
        return keys.Count(k => filters.Any(f => !JsonNode.DeepEquals(f![k], filters[0]![k]))) <= 1;
    }

    /// <summary>The kind of an item: its kind, else working_days for the unit working_days, else duration.</summary>
    internal static string KindOf(JsonElement item)
    {
        var kind = Str(item, "kind");
        if (kind is null || kind == ClockKinds.Duration) return Str(item, "unit") == ClockUnits.WorkingDays ? ClockKinds.WorkingDays : ClockKinds.Duration;
        return kind;
    }

    /// <summary>The engine's repeat policy of an item (content "first" or absent: earliest_wins).</summary>
    internal static string PolicyOf(JsonElement item) => Str(item, "repeat_event_policy") == ClockRepeatPolicies.EachEvent ? ClockRepeatPolicies.EachEvent : ClockRepeatPolicies.EarliestWins;

    /// <summary>Whether a code may start a clock: an allow-listed code or a calculation event calc.&lt;event&gt; (the registry checks the name at switch-on).</summary>
    public static bool IsStartCode(string? code) => code is not null && (ClockEventCodes.AuditEventOf.ContainsKey(code) || ClockEventCodes.IsCalc(code));

    /// <summary>The problems of a clock_templates list (every problem at once; the code is named in the message so the refusal says it).</summary>
    public static IEnumerable<PackProblem> CheckClocks(string fileName, string path, JsonElement value)
    {
        var problems = new List<PackProblem>();
        if (value.ValueKind != JsonValueKind.Array)
        {
            problems.Add(new PackProblem(fileName, path, "must be a list of clock templates"));
            return problems;
        }

        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in value.EnumerateArray())
            if (item.ValueKind == JsonValueKind.Object && Str(item, "code") is { } c) codes.Add(c);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                problems.Add(new PackProblem(fileName, at, "must be an object"));
                continue;
            }

            foreach (var p in item.EnumerateObject())
                if (!ClockKeys.Contains(p.Name)) problems.Add(new PackProblem(fileName, at + "." + p.Name, $"{p.Name} is not a clock template key"));

            var code = Str(item, "code");
            if (code is null || code.Length > 120 || !DottedCode().IsMatch(code)) problems.Add(new PackProblem(fileName, at + ".code", "must be a lower-case code (dots allowed)"));
            else if (!seen.Add(code)) problems.Add(new PackProblem(fileName, at + ".code", $"{code} is given twice"));
            if (Str(item, "name") is not { Length: >= 3 and <= 200 }) problems.Add(new PackProblem(fileName, at + ".name", "is required (3 to 200 characters)"));
            var kind = Str(item, "kind");
            if (kind is not null && !Kinds.Contains(kind)) problems.Add(new PackProblem(fileName, at + ".kind", "must be one of " + string.Join(", ", Kinds)));
            var fixedDate = kind == ClockKinds.FixedDate;
            if (Str(item, "unit") is not { } unit ? !fixedDate : !Units.Contains(unit)) problems.Add(new PackProblem(fileName, at + ".unit", "must be one of " + string.Join(", ", Units)));
            if (fixedDate)
            {
                // spec 2.3: a fixed date has month and day and no length (the version still stores a positive length, the schema's)
                if (Has(item, "value")) problems.Add(new PackProblem(fileName, at + ".value", $"{code}: a fixed_date clock has no value (it ends on fixed_month and fixed_day)"));
                if (Int(item, "fixed_month") is not (>= 1 and <= 12)) problems.Add(new PackProblem(fileName, at + ".fixed_month", "must be a month 1 to 12"));
                else if (Int(item, "fixed_day") is not { } d || d < 1 || d > (Int(item, "fixed_month") == 2 ? 29 : DateTime.DaysInMonth(2001, Int(item, "fixed_month")!.Value)))
                    problems.Add(new PackProblem(fileName, at + ".fixed_day", "must be a day of the month"));
                if (Int(item, "fixed_year_offset") is < 0) problems.Add(new PackProblem(fileName, at + ".fixed_year_offset", "cannot be negative"));
            }
            else if (Int(item, "value") is not > 0) problems.Add(new PackProblem(fileName, at + ".value", "must be a whole number greater than 0"));

            if (!fixedDate && (Has(item, "fixed_month") || Has(item, "fixed_day")))
                problems.Add(new PackProblem(fileName, at + ".fixed_month", "fixed_month and fixed_day belong to a fixed_date clock"));
            var capDays = Int(item, "cap_days");
            var capMonths = Int(item, "cap_months");
            if (kind == ClockKinds.Capped && (capDays is > 0 ? 1 : 0) + (capMonths is > 0 ? 1 : 0) != 1)
                problems.Add(new PackProblem(fileName, at + ".cap_days", $"{code}: a capped clock needs exactly one cap greater than 0, cap_days or cap_months"));
            if (kind != ClockKinds.Capped && (Has(item, "cap_days") || Has(item, "cap_months")))
                problems.Add(new PackProblem(fileName, at + ".cap_days", "a cap belongs to a capped clock"));
            foreach (var anchorKey in new[] { "cap_anchor", "length_anchor" })
                if (Has(item, anchorKey) && (Str(item, anchorKey) is not { } anchor || !ClockCapAnchors.All.Contains(anchor)))
                    problems.Add(new PackProblem(fileName, $"{at}.{anchorKey}", "must be one of " + string.Join(", ", ClockCapAnchors.All)));
            if (Ints(item, "warn_lead_days").Any(d => d <= 0)) problems.Add(new PackProblem(fileName, at + ".warn_lead_days", "must be whole days greater than 0"));
            // Run 13b R2 (HR6, M257): hour leads > 0, escalation steps >= 0, strict only on an hour clock, setting keys lower-case dotted codes
            if (Ints(item, "warn_lead_hours").Any(h => h <= 0)) problems.Add(new PackProblem(fileName, at + ".warn_lead_hours", "must be whole hours greater than 0"));
            if (Ints(item, "escalation_hours").Any(h => h < 0)) problems.Add(new PackProblem(fileName, at + ".escalation_hours", "must be whole hours of 0 or more"));
            if ((Has(item, "warn_lead_hours") || Has(item, "escalation_hours") || Bool(item, "breach_strict")) && Str(item, "unit") != ClockUnits.Hours)
                problems.Add(new PackProblem(fileName, at + ".unit", "warn_lead_hours, escalation_hours and breach_strict belong to an hours clock"));
            foreach (var settingKey in new[] { "warn_lead_setting", "recipient_setting", "escalation_recipient_setting" })
                if (Has(item, settingKey) && (Str(item, settingKey) is not { Length: >= 1 and <= 120 } sk || !System.Text.RegularExpressions.Regex.IsMatch(sk, "^[a-z][a-z0-9_.]{0,119}$")))
                    problems.Add(new PackProblem(fileName, $"{at}.{settingKey}", "must name a pack setting key (a lower-case dotted code)"));
            if (Int(item, "extension_max_count") is < 0) problems.Add(new PackProblem(fileName, at + ".extension_max_count", "cannot be negative"));
            if (Has(item, "roll") && (Str(item, "roll") is not { } roll || !ClockRolls.All.Contains(roll)))
                problems.Add(new PackProblem(fileName, at + ".roll", "must be one of " + string.Join(", ", ClockRolls.All)));
            var regulated = Bool(item, "regulated");
            if (regulated && (Int(item, "hard_max_months") is not > 0 || string.IsNullOrWhiteSpace(Str(item, "citation")) || Date(item, "effective_from") is null))
                problems.Add(new PackProblem(fileName, at + ".hard_max_months", $"{ClockTemplateInvalid}: {RegulatedNeedsMaximum}"));
            CheckVariants(fileName, at, item, code, regulated, problems);
            if (Has(item, "start_event_label") && Str(item, "start_event_label") is not { Length: >= 3 and <= 200 })
                problems.Add(new PackProblem(fileName, at + ".start_event_label", "must be a label of 3 to 200 characters"));
            if (Has(item, "variant_length"))
            {
                if (Int(item, "variant_length") is not > 0) problems.Add(new PackProblem(fileName, at + ".variant_length", "must be a whole number greater than 0"));
                else if (!regulated) problems.Add(new PackProblem(fileName, at + ".variant_length", $"{code}: a shutdown variant belongs to a regulated clock"));
            }

            // the start rules (F1330): each an allow-listed code with its filter; they share one code (the engine keeps one start per template)
            if (item.TryGetProperty("start_rules", out var rules) && rules.ValueKind != JsonValueKind.Null)
            {
                if (rules.ValueKind != JsonValueKind.Array || rules.GetArrayLength() == 0)
                    problems.Add(new PackProblem(fileName, at + ".start_rules", "must be a non-empty list of {start_event_code, start_event_filter}"));
                else
                {
                    var r = 0;
                    foreach (var rule in rules.EnumerateArray())
                    {
                        var rat = $"{at}.start_rules[{r++}]";
                        if (rule.ValueKind != JsonValueKind.Object)
                        {
                            problems.Add(new PackProblem(fileName, rat, "must be an object {start_event_code, start_event_filter}"));
                            continue;
                        }

                        foreach (var p in rule.EnumerateObject())
                            if (p.Name is not ("start_event_code" or "start_event_filter")) problems.Add(new PackProblem(fileName, $"{rat}.{p.Name}", $"{p.Name} is not a start rule key"));
                        var rc = Str(rule, "start_event_code");
                        if (!IsStartCode(rc)) problems.Add(new PackProblem(fileName, rat + ".start_event_code", $"{ClockTemplateInvalid}: {rc ?? "(none)"} is not a registered event code"));
                        CheckFilter(fileName, rat, rule, "start_event_filter", rc is not null, problems);
                    }

                    if (rules.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Object ? Str(x, "start_event_code") : null).Distinct().Count() > 1)
                        problems.Add(new PackProblem(fileName, at + ".start_rules", "the start rules of one clock template name one start event code"));
                    else if (!MergesExactly(rules))
                        problems.Add(new PackProblem(fileName, at + ".start_rules",
                            "the start rules of one clock template must name the same filter keys and differ in at most one of them (they merge into one filter)"));
                }
            }

            if (Has(item, "start_by") && (Str(item, "start_by") is not { } by || !RoleTemplateCode().IsMatch(by)))
                problems.Add(new PackProblem(fileName, at + ".start_by", "must be a lower-case word (for example hook)"));
            foreach (var flag in new[] { "optional", "advisory" })
                if (item.TryGetProperty(flag, out var fv) && fv.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null))
                    problems.Add(new PackProblem(fileName, $"{at}.{flag}", "must be true or false"));

            // the start event, its filter and the repeat policy
            var start = Str(item, "start_event_code");
            if (Has(item, "start_event_code") && !IsStartCode(start))
                problems.Add(new PackProblem(fileName, at + ".start_event_code", $"{ClockTemplateInvalid}: {start ?? "(not text)"} is not a registered event code"));
            CheckFilter(fileName, at, item, "start_event_filter", start is not null, problems);
            if (Has(item, "repeat_event_policy") && (Str(item, "repeat_event_policy") is not { } policy || !Policies.Contains(policy)))
                problems.Add(new PackProblem(fileName, at + ".repeat_event_policy", "must be one of " + string.Join(", ", Policies)));
            if (Has(item, "next_template_code") && (Str(item, "next_template_code") is not { } next || !codes.Contains(next) || next == code))
                problems.Add(new PackProblem(fileName, at + ".next_template_code", $"{ClockTemplateInvalid}: next_template_code names no other clock template of this file"));

            // the pause rule (F1335): codes of the allow-list, a filter only with its code, never a pause code on a clock that does not pause
            var pauseCodes = false;
            foreach (var (key, filterKey) in new[] { ("pause_event_code", "pause_event_filter"), ("resume_event_code", "resume_event_filter") })
            {
                var c = Str(item, key);
                if (Has(item, key))
                {
                    pauseCodes = true;
                    if (c is null || c.Length > 120 || ClockEventCodes.PauseActionOf(c) is null)
                        problems.Add(new PackProblem(fileName, $"{at}.{key}", $"{ClockTemplateInvalid}: {c ?? "(not text)"} is not a registered event code"));
                }

                CheckFilter(fileName, at, item, filterKey, c is not null, problems);
            }

            if (pauseCodes && item.TryGetProperty("pause_allowed", out var pa) && pa.ValueKind == JsonValueKind.False)
                problems.Add(new PackProblem(fileName, at + ".pause_allowed", "pause and resume events need a clock that allows a pause"));
            if (Has(item, "start_refused_notice") && (Str(item, "start_refused_notice") is not { } notice || !RoleTemplateCode().IsMatch(notice)))
                problems.Add(new PackProblem(fileName, at + ".start_refused_notice", "must name a notification type code"));
        }

        return problems;
    }

    /// <summary>
    /// Run 14 R4 (REF-40, REF-46; spec 2.1): variants is a list of one {code, value, cap_days?}: the code a known variant (M237), value the
    /// variant length (greater than 0), cap_days the variant's cap (greater than 0, a capped clock only); a regulated item only.
    /// </summary>
    private static void CheckVariants(string fileName, string at, JsonElement item, string? code, bool regulated, List<PackProblem> problems)
    {
        if (!item.TryGetProperty("variants", out var vs) || vs.ValueKind == JsonValueKind.Null) return;
        if (vs.ValueKind != JsonValueKind.Array || vs.GetArrayLength() != 1 || vs[0].ValueKind != JsonValueKind.Object)
        {
            problems.Add(new PackProblem(fileName, at + ".variants", "must be a list of one {code, value, cap_days?}"));
            return;
        }

        var v = vs[0];
        foreach (var p in v.EnumerateObject())
            if (p.Name is not ("code" or "value" or "cap_days")) problems.Add(new PackProblem(fileName, $"{at}.variants[0].{p.Name}", $"{p.Name} is not a variant key"));
        if (Str(v, "code") is not { } vc || !Run14RefrigerantR4Values.Variants.Contains(vc)) problems.Add(new PackProblem(fileName, at + ".variants[0].code", "must name a known clock variant"));
        if (Int(v, "value") is not > 0) problems.Add(new PackProblem(fileName, at + ".variants[0].value", "must be a whole number greater than 0"));
        if (Has(v, "cap_days") && (Int(v, "cap_days") is not > 0 || KindOf(item) != ClockKinds.Capped))
            problems.Add(new PackProblem(fileName, at + ".variants[0].cap_days", "must be a whole number greater than 0 on a capped clock"));
        if (!regulated) problems.Add(new PackProblem(fileName, at + ".variants", $"{code}: a variant belongs to a regulated clock"));
    }

    /// <summary>Run 14 R4: the variant length and cap of an item (variants[0] wins over the R3 variant_length).</summary>
    internal static (int? Length, int? CapDays) VariantOf(JsonElement item)
    {
        if (item.TryGetProperty("variants", out var vs) && vs.ValueKind == JsonValueKind.Array && vs.GetArrayLength() > 0 && vs[0].ValueKind == JsonValueKind.Object)
            return (Int(vs[0], "value"), Int(vs[0], "cap_days"));
        return (Int(item, "variant_length"), null);
    }

    /// <summary>F1330: a filter is an object of dotted-path keys whose values are text, numbers, true/false or a non-empty list of them (any of).</summary>
    private static void CheckFilter(string fileName, string at, JsonElement item, string key, bool hasCode, List<PackProblem> problems)
    {
        if (!item.TryGetProperty(key, out var f) || f.ValueKind == JsonValueKind.Null) return;
        if (f.ValueKind != JsonValueKind.Object)
        {
            problems.Add(new PackProblem(fileName, $"{at}.{key}", "must be an object of dotted-path keys and the values they must equal"));
            return;
        }

        if (!hasCode) problems.Add(new PackProblem(fileName, $"{at}.{key}", "a filter needs its event code"));
        foreach (var p in f.EnumerateObject())
        {
            if (!FilterPath().IsMatch(p.Name)) problems.Add(new PackProblem(fileName, $"{at}.{key}.{p.Name}", "must be a dotted payload path"));
            var ok = p.Value.ValueKind switch
            {
                JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => true,
                JsonValueKind.Array => p.Value.GetArrayLength() > 0
                                       && p.Value.EnumerateArray().All(x => x.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False),
                _ => false,
            };
            if (!ok) problems.Add(new PackProblem(fileName, $"{at}.{key}.{p.Name}", "must be a text, number or true/false value, or a list of them (any of)"));
        }
    }

    /// <summary>The problems of a review_task_templates list.</summary>
    public static IEnumerable<PackProblem> CheckReviews(string fileName, string path, JsonElement value)
    {
        var problems = new List<PackProblem>();
        if (value.ValueKind != JsonValueKind.Array)
        {
            problems.Add(new PackProblem(fileName, path, "must be a list of review task templates"));
            return problems;
        }

        var codes = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                problems.Add(new PackProblem(fileName, at, "must be an object"));
                continue;
            }

            var code = Str(item, "code");
            if (code is null || code.Length > 120 || !DottedCode().IsMatch(code)) problems.Add(new PackProblem(fileName, at + ".code", "must be a lower-case code (dots allowed)"));
            else if (!codes.Add(code)) problems.Add(new PackProblem(fileName, at + ".code", $"{code} is given twice"));
            if (Str(item, "name") is not { Length: >= 3 and <= 200 }) problems.Add(new PackProblem(fileName, at + ".name", "is required (3 to 200 characters)"));
            if (Str(item, "clock_template_code") is not { } clock || clock.Length is < 3 or > 120 || !DottedCode().IsMatch(clock))
                problems.Add(new PackProblem(fileName, at + ".clock_template_code", "must name a clock template code"));
            var kinds = Strings(item, "subject_kinds");
            if (kinds.Length == 0 || kinds.Any(k => !ReviewSubjectKinds.All.Contains(k)))
                problems.Add(new PackProblem(fileName, at + ".subject_kinds", "must list subject kinds from: " + string.Join(", ", ReviewSubjectKinds.All)));
            if (Str(item, "create_on_event_code") is { } ev && !ClockEventCodes.AuditEventOf.ContainsKey(ev))
                problems.Add(new PackProblem(fileName, at + ".create_on_event_code", $"{ReviewTemplateInvalid}: {ev} is not a registered event code"));
            if (Str(item, "assignee_role_template") is not { } role || !RoleTemplateCode().IsMatch(role))
                problems.Add(new PackProblem(fileName, at + ".assignee_role_template", "must name the role template whose holders do the review"));
            // Run 15 R7 (FDA-36, O5, M281): complete_by_record is true or false (a task of the template completes by its signed review record)
            if (item.TryGetProperty("complete_by_record", out var cbr) && cbr.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null))
                problems.Add(new PackProblem(fileName, at + ".complete_by_record", "must be true or false"));
            // Run 15 F1713 (FDA-57, PD29): blocks_switch_off is true or false (an open task of the template blocks the pack's switch-off)
            if (item.TryGetProperty(OpenReviewTaskPackBlocker.BlocksSwitchOffKey, out var bso) && bso.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null))
                problems.Add(new PackProblem(fileName, at + "." + OpenReviewTaskPackBlocker.BlocksSwitchOffKey, "must be true or false"));
        }

        return problems;
    }

    /// <summary>Run 14 R3 (spec 2.3): the version row a clock item describes (the caller sets the template, number, reason and effective date).</summary>
    internal static ClockTemplateVersion VersionOf(JsonElement item, DateOnly from, Guid publishedBy, DateTimeOffset publishedAt, string reason)
    {
        var kind = KindOf(item);
        var pauseCode = Str(item, "pause_event_code");
        var resumeCode = Str(item, "resume_event_code");
        return new ClockTemplateVersion
        {
            // Run 13 R4 (FLT-49, F1225): a working_days item is a working-days clock; the counting keys start_day_counts, end_inclusive and roll are
            // pack data (defaults: the start day not counted, the end day included, no roll). Run 14 R3: a fixed_date version stores the length 1
            // (the schema's positive length; the computation reads the month and day)
            Id = Ids.New(), Kind = kind, Unit = Str(item, "unit") ?? ClockUnits.Days, Length = kind == ClockKinds.FixedDate ? 1 : Int(item, "value")!.Value,
            CapDays = Int(item, "cap_days"), CapMonths = Int(item, "cap_months"), CapAnchor = Str(item, "cap_anchor") ?? ClockCapAnchors.Start,
            LengthAnchor = Str(item, "length_anchor"), FixedMonth = (short?)Int(item, "fixed_month"), FixedDay = (short?)Int(item, "fixed_day"),
            FixedYearOffset = (short)(Int(item, "fixed_year_offset") ?? 0), StartDayCounts = Bool(item, "start_day_counts"),
            EndInclusive = !item.TryGetProperty("end_inclusive", out var ei) || ei.ValueKind != JsonValueKind.False,
            Roll = Str(item, "roll") is { } roll && ClockRolls.All.Contains(roll) ? roll : ClockRolls.None,
            Citation = Str(item, "citation"), EffectiveFrom = from,
            WarnLeadDays = [.. Ints(item, "warn_lead_days").Distinct().OrderByDescending(x => x)],
            ExtensionMaxCount = Int(item, "extension_max_count") ?? 0, PublishedBy = publishedBy, PublishedAt = publishedAt, Reason = reason,
            PauseAllowed = Bool(item, "pause_allowed") || pauseCode is not null || resumeCode is not null, PauseReasonRequired = true,
            PauseEventCode = pauseCode, ResumeEventCode = resumeCode, PauseEventFilter = pauseCode is null ? null : Filter(item, "pause_event_filter"),
            ResumeEventFilter = resumeCode is null ? null : Filter(item, "resume_event_filter"), PauseExtendsCap = Bool(item, "pause_extends_cap"),
            VariantLength = VariantOf(item).Length, VariantCapDays = VariantOf(item).CapDays, // Run 14 R4 (M238)
            // Run 13b R2 (M257): the hour leads and steps, the strict breach and the setting keys (absent = the behaviour of every earlier clock)
            WarnLeadHours = [.. Ints(item, "warn_lead_hours").Distinct().OrderByDescending(x => x)], EscalationHours = [.. Ints(item, "escalation_hours").Distinct().OrderBy(x => x)],
            BreachStrict = Bool(item, "breach_strict"), WarnLeadSetting = Str(item, "warn_lead_setting"), RecipientSetting = Str(item, "recipient_setting"),
            EscalationRecipientSetting = Str(item, "escalation_recipient_setting"),
        };
    }

    /// <summary>Run 14 R3: whether two versions describe the same rule (the fields content sets; the effective date included).</summary>
    internal static bool SameRule(ClockTemplateVersion a, ClockTemplateVersion b, bool ignoreFrom = false) =>
        a.Kind == b.Kind && a.Unit == b.Unit && a.Length == b.Length && a.CapDays == b.CapDays && a.CapMonths == b.CapMonths && a.CapAnchor == b.CapAnchor
        && a.LengthAnchor == b.LengthAnchor && a.FixedMonth == b.FixedMonth && a.FixedDay == b.FixedDay && a.FixedYearOffset == b.FixedYearOffset
        && a.StartDayCounts == b.StartDayCounts && a.EndInclusive == b.EndInclusive && a.Roll == b.Roll && a.Citation == b.Citation && (ignoreFrom || a.EffectiveFrom == b.EffectiveFrom)
        && a.WarnLeadDays.SequenceEqual(b.WarnLeadDays) && a.ExtensionMaxCount == b.ExtensionMaxCount && a.PauseAllowed == b.PauseAllowed
        && a.PauseEventCode == b.PauseEventCode && a.ResumeEventCode == b.ResumeEventCode && SameJson(a.PauseEventFilter, b.PauseEventFilter)
        && SameJson(a.ResumeEventFilter, b.ResumeEventFilter) && a.PauseExtendsCap == b.PauseExtendsCap && a.VariantLength == b.VariantLength
        && a.VariantCapDays == b.VariantCapDays // Run 14 R4: a changed variant cap is a new version
        && a.WarnLeadHours.SequenceEqual(b.WarnLeadHours) && a.EscalationHours.SequenceEqual(b.EscalationHours) && a.BreachStrict == b.BreachStrict // Run 13b R2 (M257)
        && a.WarnLeadSetting == b.WarnLeadSetting && a.RecipientSetting == b.RecipientSetting && a.EscalationRecipientSetting == b.EscalationRecipientSetting;

    private static bool SameJson(string? a, string? b) =>
        a is null || b is null ? a is null && b is null : JsonNode.DeepEquals(JsonNode.Parse(a), JsonNode.Parse(b));

    /// <summary>sha256 hex of an item's JSON text (the content hash a published version names).</summary>
    internal static string Hash(JsonElement item) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(item.GetRawText())));
}

/// <summary>Run 12 R3: manifest key clock_templates, items {code, name, regulated, unit, value, hard_max_months, hard_max_action, extension_max_count, warn_lead_days, schedule, citation, effective_from} and the Run 14 R3 keys.</summary>
public sealed class ClockTemplatesPackHandler : IPackContentHandler
{
    public string Key => "clock_templates";

    public int Order => 92;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => PackClockReviewItems.CheckClocks(fileName, path, value);

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Run 12 R3: manifest key review_task_templates, items {code, name, clock_template_code, subject_kinds, create_on_event_code?, renews_on_complete?, assignee_role_template}.</summary>
public sealed class ReviewTaskTemplatesPackHandler : IPackContentHandler
{
    public string Key => "review_task_templates";

    public int Order => 94;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => PackClockReviewItems.CheckReviews(fileName, path, value);

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Run 12 R3 (SAF-25, S11): at switch-on, each clock_templates item of the pack's latest content whose code the organization does not have
/// becomes an app.clock_template (pack_id, regulated) with version 1 (duration in the item's unit and value, the start day not counted, the warn
/// leads and the extension count of the item, its citation and effective date), audited workorders.clocktemplate.created; then each
/// review_task_templates item whose code the organization does not have becomes an app.review_task_template (pack_code, the role template
/// assignee, the clock template, the subject kinds, the creating event and renews_on_complete), audited reviews.template.created. Idempotent:
/// switching off and on again adds nothing. Run 12 review fix J5 (fixitems_r6a 5): a review template code the organization already holds for
/// ANOTHER owner (an organization-created template, pack_code null, or another pack's) fails the switch-on loudly (409
/// pack_review_template_code_taken naming the code; the switch is rolled back), so the pack's follow-ups never run silently on someone else's
/// template.
/// Run 14 R3 (RR12, F1354; spec 2.3, 4): the item's kind, cap, fixed date, start event and filter, repeat policy, pause rule and filters and
/// variant length are provisioned; the successor (next_template_code) is resolved in a second pass. For a code the pack already owns whose
/// content describes another rule, the switch-on and the content adopt (<see cref="OnContentAdoptedAsync"/>) publish a NEW version effective from
/// the item's date (the open version closes the day before; a version is never updated, a running clock keeps its version and due), audited
/// clocks.template.versioned naming the content hash; content describing the rule in force adds nothing (idempotent). A template of another owner
/// is never changed.
/// </summary>
public sealed class PackClockReviewTemplateProvisioner(AppDbContext db, IAuditWriter audit, IClock clock) : IPackSwitchObserver
{
    /// <summary>Run 12 review fix J5: the code of a switch-on refused because a pack review template code is taken by another template.</summary>
    public const string ReviewTemplateCodeTaken = "pack_review_template_code_taken";

    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await PackContentPins.SwitchedOn(db, packId, siteId) // Run 12 Gate 4 (CSE-17): the version pinned at the switch-on
            .Select(v => v.Content).FirstOrDefaultAsync(ct);
        if (content is null) return;
        await ApplyAsync(packId, packCode, content, ct);
    }

    /// <summary>Run 14 R3 (RR12, F1354): the adopted (newer) content's clock and review templates: new codes added, changed rules as new versions.</summary>
    public async Task OnContentAdoptedAsync(Guid packId, string packCode, Guid? siteId, Guid fromVersionId, Guid toVersionId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.Id == toVersionId && v.PackId == packId).Select(v => v.Content).FirstOrDefaultAsync(ct);
        if (content is null) return;
        await ApplyAsync(packId, packCode, content, ct);
    }

    private async Task ApplyAsync(Guid packId, string packCode, string content, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(content);
        var root = doc.RootElement;
        if (root.TryGetProperty("clock_templates", out var clocks) && clocks.ValueKind == JsonValueKind.Array && !PackClockReviewItems.CheckClocks("content", "clock_templates", clocks).Any())
        {
            foreach (var item in clocks.EnumerateArray()) await ClockAsync(packId, packCode, item, ct);
            foreach (var item in clocks.EnumerateArray()) await SuccessorAsync(packId, item, ct); // second pass: the successor exists now
        }

        if (root.TryGetProperty("review_task_templates", out var reviews) && reviews.ValueKind == JsonValueKind.Array
            && !PackClockReviewItems.CheckReviews("content", "review_task_templates", reviews).Any())
        {
            foreach (var item in reviews.EnumerateArray()) await ReviewAsync(packCode, item, ct);
        }
    }

    private async Task ClockAsync(Guid packId, string packCode, JsonElement item, CancellationToken ct)
    {
        var code = PackClockReviewItems.Str(item, "code")!;
        var existing = await db.Set<ClockTemplate>().AsNoTracking().Where(t => t.Code == code).Select(t => new { t.Id, t.PackId }).FirstOrDefaultAsync(ct);
        if (existing is not null)
        {
            if (existing.PackId == packId)
            {
                await StartRuleIfChangedAsync(existing.Id, packCode, item, ct);
                await NewVersionIfChangedAsync(existing.Id, packCode, item, ct);
            }

            return; // another owner's template is never changed
        }

        var me = SystemActor.Id;
        var (start, startFilter) = PackClockReviewItems.StartOf(item); // F1330: the start rules merged into one filter
        var t = new ClockTemplate
        {
            Id = Ids.New(), Code = code, Name = PackClockReviewItems.Str(item, "name")!, State = ClockTemplateStates.Active, Regulated = PackClockReviewItems.Bool(item, "regulated"),
            CurrentVersion = 1, PackId = packId, StartEventCode = start, RepeatEventPolicy = PackClockReviewItems.PolicyOf(item), StartEventFilter = startFilter,
        };
        db.Add(t);
        await db.SaveChangesAsync(ct);
        var from = PackClockReviewItems.Date(item, "effective_from") ?? await BusinessDate.TodayAsync(db, ct);
        var v = PackClockReviewItems.VersionOf(item, from, me, clock.UtcNow, Reason(packCode, item, "clock template at switch-on"));
        v.TemplateId = t.Id;
        v.Version = 1;
        db.Add(v);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ClockEvents.TemplateCreated, ClockEntityTypes.Template, t.Id, null,
            new
            {
                code = t.Code, name = t.Name, regulated = t.Regulated, version = 1, version_id = v.Id, pack = packCode, pack_id = packId, kind = v.Kind, unit = v.Unit, length = v.Length,
                cap_days = v.CapDays, cap_months = v.CapMonths, cap_anchor = v.CapAnchor, length_anchor = v.LengthAnchor, fixed_month = v.FixedMonth, fixed_day = v.FixedDay,
                hard_max_months = PackClockReviewItems.Int(item, "hard_max_months"), extension_max_count = v.ExtensionMaxCount, warn_lead_days = v.WarnLeadDays,
                start_event_code = t.StartEventCode, repeat_event_policy = t.RepeatEventPolicy, pause_event_code = v.PauseEventCode, resume_event_code = v.ResumeEventCode,
                variant_length = v.VariantLength, variant_cap_days = v.VariantCapDays, citation = v.Citation, effective_from = from, content_hash = PackClockReviewItems.Hash(item),
            }, v.Reason), ct);
    }

    /// <summary>
    /// Run 14 R3 (RR12, F1354): the pack's own template whose content describes another rule gets a new version from the item's date (later than
    /// the version in force's start; else from today when that is later; else nothing changes). The template row is locked, so two adopts at
    /// once publish once.
    /// </summary>
    private async Task NewVersionIfChangedAsync(Guid templateId, string packCode, JsonElement item, CancellationToken ct)
    {
        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM app.clock_template WHERE id = {templateId} FOR UPDATE").ToListAsync(ct);
        var t = await db.Set<ClockTemplate>().SingleAsync(x => x.Id == templateId, ct);
        await db.Entry(t).ReloadAsync(ct);
        if (t.State != ClockTemplateStates.Active) return;
        var versions = await db.Set<ClockTemplateVersion>().Where(x => x.TemplateId == t.Id).ToListAsync(ct);
        var current = versions.SingleOrDefault(x => x.Version == t.CurrentVersion);
        if (current is null) return;
        // Run 14 review fix R3-3: "today" is the business date of the application clock (the adopt's own clock), not the host's wall clock
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var itemFrom = PackClockReviewItems.Date(item, "effective_from") ?? today;
        var candidate = PackClockReviewItems.VersionOf(item, itemFrom, SystemActor.Id, clock.UtcNow, string.Empty);
        // idempotent: this content's rule is a version already (an item without a date compares the rule only)
        var dated = PackClockReviewItems.Date(item, "effective_from") is not null;
        // Run 14 review fix R3-3: compared with the version in force only (content A, B, A publishes A again; an earlier equal version is history)
        if (PackClockReviewItems.SameRule(current, candidate, ignoreFrom: !dated)) return;
        var from = itemFrom;
        if (from <= current.EffectiveFrom)
        {
            if (today <= current.EffectiveFrom) return;
            from = today;
        }

        candidate.EffectiveFrom = from;
        candidate.Reason = Reason(packCode, item, "newer content: the clock template's rule changed");
        // CT2 write order (M046): close the open version, insert the new one, bump current_version
        current.EffectiveTo = from.AddDays(-1);
        await db.SaveChangesAsync(ct);
        candidate.TemplateId = t.Id;
        candidate.Version = t.CurrentVersion + 1;
        db.Add(candidate);
        await db.SaveChangesAsync(ct);
        var old = t.CurrentVersion;
        t.CurrentVersion = candidate.Version;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ClockEvents.TemplateVersioned, ClockEntityTypes.Template, t.Id,
            new { version = old, version_id = current.Id, effective_to = current.EffectiveTo, length = current.Length, end_inclusive = current.EndInclusive },
            new
            {
                version = candidate.Version, version_id = candidate.Id, effective_from = candidate.EffectiveFrom, kind = candidate.Kind, unit = candidate.Unit, length = candidate.Length,
                cap_days = candidate.CapDays, cap_months = candidate.CapMonths, start_day_counts = candidate.StartDayCounts, end_inclusive = candidate.EndInclusive,
                roll = candidate.Roll, citation = candidate.Citation, pack = packCode, content_hash = PackClockReviewItems.Hash(item), migration = false,
                running_clocks_kept = true,
            }, candidate.Reason), ct);
    }

    /// <summary>
    /// Run 14 review fix R3-4: the template-level start rule of the pack's own template (start_event_code, start_event_filter,
    /// repeat_event_policy) follows the adopted content, audited clocks.template.start_changed with the old and new values. Running clocks are
    /// kept; the new rule applies to start events from now on.
    /// </summary>
    private async Task StartRuleIfChangedAsync(Guid templateId, string packCode, JsonElement item, CancellationToken ct)
    {
        var t = await db.Set<ClockTemplate>().SingleAsync(x => x.Id == templateId, ct);
        if (t.State != ClockTemplateStates.Active) return;
        var (start, filter) = PackClockReviewItems.StartOf(item);
        var policy = PackClockReviewItems.PolicyOf(item);
        static bool SameFilter(string? a, string? b) =>
            a is null || b is null ? a is null && b is null : JsonNode.DeepEquals(JsonNode.Parse(a), JsonNode.Parse(b));
        if (string.Equals(t.StartEventCode, start, StringComparison.Ordinal) && SameFilter(t.StartEventFilter, filter)
            && string.Equals(t.RepeatEventPolicy, policy, StringComparison.Ordinal)) return;
        var old = new Dictionary<string, object?>
        {
            ["start_event_code"] = t.StartEventCode, ["start_event_filter"] = t.StartEventFilter is null ? null : JsonNode.Parse(t.StartEventFilter),
            ["repeat_event_policy"] = t.RepeatEventPolicy,
        };
        t.StartEventCode = start;
        t.StartEventFilter = filter;
        t.RepeatEventPolicy = policy;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ClockLifecycleEvents.StartRuleChanged, ClockEntityTypes.Template, t.Id, old,
            new Dictionary<string, object?>
            {
                ["start_event_code"] = start, ["start_event_filter"] = filter is null ? null : JsonNode.Parse(filter), ["repeat_event_policy"] = policy, ["pack"] = packCode,
                ["content_hash"] = PackClockReviewItems.Hash(item), ["running_clocks_kept"] = true,
            }, Reason(packCode, item, "newer content: the clock template's start rule changed")), ct);
    }

    /// <summary>Run 14 R3 (spec 2.3): the successor of a pack template, set once when the template names one and has none yet.</summary>
    private async Task SuccessorAsync(Guid packId, JsonElement item, CancellationToken ct)
    {
        if (PackClockReviewItems.Str(item, "next_template_code") is not { } next) return;
        var code = PackClockReviewItems.Str(item, "code")!;
        var t = await db.Set<ClockTemplate>().SingleOrDefaultAsync(x => x.Code == code && x.PackId == packId, ct);
        if (t is null || t.NextTemplateId is not null) return;
        var successor = await db.Set<ClockTemplate>().AsNoTracking().Where(x => x.Code == next).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        if (successor is null) return;
        t.NextTemplateId = successor;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The version's reason: the pack, what happened, the counting status of the item (content data, for example unverified) and the content hash.</summary>
    private static string Reason(string packCode, JsonElement item, string what)
    {
        var counting = PackClockReviewItems.Str(item, "counting_status") is { } s ? $"; counting {s}" : string.Empty;
        return $"Pack {packCode} {what}{counting}; content {PackClockReviewItems.Hash(item)[..16]}";
    }

    private async Task ReviewAsync(string packCode, JsonElement item, CancellationToken ct)
    {
        var code = PackClockReviewItems.Str(item, "code")!;
        var owners = await db.Set<ReviewTaskTemplate>().AsNoTracking().Where(t => t.Code == code).Select(t => t.PackCode).ToListAsync(ct);
        if (owners.Count > 0)
        {
            if (owners.All(o => o == packCode)) return; // the pack's own template: kept as it is
            throw new CodedException(409, ReviewTemplateCodeTaken,
                $"The review template code {code} of pack {packCode} is already used by another template of this organization. Rename that template, then switch the pack on.",
                new Dictionary<string, object?> { ["templateCode"] = code, ["packCode"] = packCode });
        }

        var t = new ReviewTaskTemplate
        {
            Id = Ids.New(), Code = code, Name = PackClockReviewItems.Str(item, "name")!, Version = 1, AssigneeRoleId = null,
            AssigneeRoleTemplate = PackClockReviewItems.Str(item, "assignee_role_template"), ClockTemplateCode = PackClockReviewItems.Str(item, "clock_template_code")!,
            SubjectKinds = PackClockReviewItems.Strings(item, "subject_kinds"), BatchAllowed = false, SignatureRequired = false,
            JustificationMinLength = PackClockReviewItems.Int(item, "justification_min_length") ?? 0, // Run 14 R1 (F1307): from content when given
            CreateOnEventCode = PackClockReviewItems.Str(item, "create_on_event_code"), PackCode = packCode, Status = ReviewTemplateStates.Active,
            RenewsOnComplete = PackClockReviewItems.Bool(item, "renews_on_complete"),
            CompleteByRecord = PackClockReviewItems.Bool(item, "complete_by_record"), // Run 15 R7 (FDA-36, O5, M281)
        };
        db.Add(t);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReviewEvents.TemplateCreated, ReviewEntityTypes.Template, t.Id, null,
            new
            {
                code = t.Code, name = t.Name, version = t.Version, assignee_role_template = t.AssigneeRoleTemplate, clock_template_code = t.ClockTemplateCode,
                subject_kinds = t.SubjectKinds, create_on_event_code = t.CreateOnEventCode, pack_code = t.PackCode, renews_on_complete = t.RenewsOnComplete,
                complete_by_record = t.CompleteByRecord,
            }), ct);
    }
}
