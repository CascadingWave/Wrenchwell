using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 14 R5 (G2; spec 4 SignPreconditions, 3.1, 3.2; RR18, RR19): the layout's sign_preconditions, evaluated at the FINAL signature inside the
/// signing transaction (after the asset row lock, before the lock of the record). A failing item throws a coded 422; the signing service audits
/// the refusal (records.signature.refused) in its own unit and nothing is written. Kinds (layout data; no pack, record type or field code here):
/// <list type="bullet">
/// <item>linked_entry_held: the record named by link_field holds the entry named by entry_field, of entry_kind with status, on the same asset.</item>
/// <item>calc_clear_window: the window of the start record (start_record_field: its date_field and band_field) from the rule table (content,
/// rule_table: values[0].value or rows[0] keyed by band {periods, period_months}) is complete on the signing date (site-local, database clock)
/// and holds no exceeding and no unknown result of the calculations named (the stored, current, non-shadow runs of the asset's series; never
/// recomputed). The frozen evidence (window, periods, run ids, result counts and states, hash) is written into evidence_field (default
/// evidence) before the signature hashes the record.</item>
/// <item>entry_requires_current: each entry of entry_kind whose category is category names an asset (asset_field) coupled to the record's asset
/// on the record's date (date_field, as-of read) whose PMs completed by requires_record_types were each within their hard maximum on that date
/// (read from the completion history, never today).</item>
/// </list>
/// </summary>
public sealed class SignPreconditions(AppDbContext db, IPackContentInForce content, IClock clock)
{
    public const string LinkedEntryHeld = "linked_entry_held";
    public const string CalcClearWindow = "calc_clear_window";
    public const string EntryRequiresCurrent = "entry_requires_current";

    private static readonly string[] Exceeding = ReleaseWindowMath.ExceedingStates;

    /// <summary>What the preconditions of the last evaluation found (the covering devices and their currency dates), for the signed payload.</summary>
    internal List<object> Details { get; } = [];

    /// <summary>The fields to write into the record before the signature (the frozen evidence), after every item passed; throws to refuse.</summary>
    internal async Task<IReadOnlyDictionary<string, string?>> EnsureAsync(JsonObject layout, PackRecord row, IReadOnlyDictionary<string, string?> fields, CancellationToken ct)
    {
        Details.Clear(); // R5-8: one evaluation's details only (a scoped service may evaluate twice in one request)
        var writes = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (layout["sign_preconditions"] is not JsonArray items) return writes;
        foreach (var item in items.OfType<JsonObject>())
        {
            switch ((string?)item["kind"])
            {
                case LinkedEntryHeld:
                    await LinkedEntryHeldAsync(item, row, fields, ct);
                    break;
                case CalcClearWindow:
                    var (field, evidence) = await CalcClearWindowAsync(item, row, fields, ct);
                    writes[field] = evidence;
                    break;
                case EntryRequiresCurrent:
                    await EntryRequiresCurrentAsync(item, row, fields, ct);
                    break;
                default:
                    // an unknown kind refuses (fail closed on a regulated record): the content names a precondition this build does not know
                    throw new CodedException(422, PackRecordCodes.FieldsInvalid, $"The record's layout names a signing check this version does not know ({(string?)item["kind"]}).");
            }
        }

        return writes;
    }

    // ------------------------------------------------------------------------------------------------ linked_entry_held

    private async Task LinkedEntryHeldAsync(JsonObject item, PackRecord row, IReadOnlyDictionary<string, string?> fields, CancellationToken ct)
    {
        var code = (string?)item["code"] ?? PackRecordR5Codes.LinkedEntryNotHeld;
        const string text = "The record this signature rests on does not hold the passed entry it names. Choose a passed entry of the linked record.";
        if (!Guid.TryParse(Field(fields, (string?)item["link_field"]), out var linked) || !Guid.TryParse(Field(fields, (string?)item["entry_field"]), out var entryId))
            throw new CodedException(422, code, text);
        var kind = (string?)item["entry_kind"];
        var status = (string?)item["status"];
        var entry = await db.Set<PackRecordEntry>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == entryId && e.PackRecordId == linked, ct);
        var linkedRow = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == linked, ct);
        if (entry is null || linkedRow is null || (kind is not null && entry.EntryKind != kind) || (status is not null && entry.Status != status)
            || (row.AssetId is { } a && linkedRow.AssetId is { } la && a != la))
            throw new CodedException(422, code, text, new Dictionary<string, object?> { ["entryId"] = entryId, ["recordId"] = linked });
    }

    // ------------------------------------------------------------------------------------------------ calc_clear_window

    private sealed record RunRow(Guid Id, string CalculationName, DateOnly OccurredOn, string? State, string ResultHash);

    private async Task<(string Field, string Evidence)> CalcClearWindowAsync(JsonObject item, PackRecord row, IReadOnlyDictionary<string, string?> fields, CancellationToken ct)
    {
        var evidenceField = (string?)item["evidence_field"] ?? "evidence";
        if (!Guid.TryParse(Field(fields, (string?)item["start_record_field"]), out var startId) || row.AssetId is not { } asset)
            throw new CodedException(422, ReleaseWindowMath.WindowNotMet, "Link the schedule start record this release ends.");
        var start = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == startId && r.AssetId == asset, ct)
                    ?? throw new CodedException(422, ReleaseWindowMath.WindowNotMet, "The schedule start record is not a record of this asset.");
        if (start.LockedAt is null) throw new CodedException(422, ReleaseWindowMath.WindowNotMet, "The schedule start record is not signed.");
        var startFields = PackRecordFields.Read(start.Fields);
        var startDate = DateOf(Field(startFields, (string?)item["date_field"]))
                        ?? throw new CodedException(422, ReleaseWindowMath.WindowNotMet, "The schedule start record has no start date.");
        var band = Field(startFields, (string?)item["band_field"]);
        var (periods, months) = await WindowRuleAsync((string?)item["rule_table"], band, ct);
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == row.SiteId).Select(s => s.TimeZone).SingleAsync(ct);
        var releaseOn = SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone); // the request clock (the one every site-local "today" check reads; the legal instants stay the database clock)
        var end = ReleaseWindowMath.End(startDate, periods, months);
        if (!ReleaseWindowMath.IsComplete(startDate, periods, months, releaseOn))
            throw new CodedException(422, ReleaseWindowMath.WindowNotMet, $"The release window ends on {end:yyyy-MM-dd}; a release can be signed from that date.",
                new Dictionary<string, object?> { ["windowStart"] = Ds(startDate), ["windowEnd"] = Ds(end) });

        var runs = await RunsAsync(item, asset, zone, ct);
        var inWindow = runs.Where(r => ReleaseWindowMath.InWindow(startDate, periods, months, r.OccurredOn)).ToList();
        // R5-1 (RS): the open chain of the window decides as the schedule read shows it (the start's own chain excluded), never a constant false
        var openInWindow = await OpenChainInWindowAsync(item, asset, startFields, startDate, end, ct);
        var code = ReleaseWindowMath.Decide(startDate, periods, months, releaseOn, [.. inWindow.Select(r => $"{Ds(r.OccurredOn)}|{r.State ?? "unknown"}")], openInWindow);
        if (code == ReleaseWindowMath.HasExceedance)
        {
            var ids = inWindow.Where(r => Exceeding.Contains(r.State)).Select(r => r.Id).ToList();
            throw new CodedException(422, code, $"A calculation result inside the window exceeds the rate: {string.Join(", ", ids)}.",
                new Dictionary<string, object?> { ["runIds"] = ids, ["windowEnd"] = Ds(end) });
        }

        if (code is not null)
        {
            var ids = inWindow.Where(r => ReleaseWindowMath.UnknownStates.Contains(r.State ?? "unknown")).Select(r => r.Id).ToList();
            throw new CodedException(422, code, "A calculation result inside the window is unknown or needs review; resolve it before the release.",
                new Dictionary<string, object?> { ["runIds"] = ids, ["windowEnd"] = Ds(end) });
        }

        var periodList = ReleaseWindowMath.Periods(startDate, periods, months).Select(p =>
        {
            var mine = inWindow.Where(r => r.OccurredOn >= p.From && r.OccurredOn < p.To).ToList();
            return new JsonObject
            {
                ["from"] = Ds(p.From), ["to"] = Ds(p.To), ["resultCount"] = mine.Count,
                ["states"] = new JsonArray([.. mine.Select(r => (JsonNode?)JsonValue.Create(r.State ?? "unknown")).Distinct()]),
                ["runIds"] = new JsonArray([.. mine.Select(r => (JsonNode?)JsonValue.Create(r.Id.ToString()))]),
                ["runHashes"] = new JsonArray([.. mine.Select(r => (JsonNode?)JsonValue.Create(r.ResultHash))]),
                ["note"] = mine.Count == 0 ? "no calculation in period" : null,
            };
        }).ToList();
        var body = new JsonObject
        {
            ["startRecordId"] = startId.ToString(), ["band"] = band, ["windowStart"] = Ds(startDate), ["windowEnd"] = Ds(end), ["releaseOn"] = Ds(releaseOn),
            ["periods"] = new JsonArray([.. periodList.Cast<JsonNode?>()]),
        };
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body.ToJsonString())));
        body["hash"] = hash;
        return (evidenceField, body.ToJsonString());
    }

    /// <summary>The window rule {periods, period_months} of the band from the content rule table (values[0].value, else rows[0]); fails closed.</summary>
    private async Task<(int Periods, int Months)> WindowRuleAsync(string? table, string? band, CancellationToken ct)
    {
        if (table is not null && band is not null)
        {
            foreach (var c in await content.ContentsAsync(ct))
            {
                if (JsonNode.Parse(c.Content) is not JsonObject root) continue;
                var sets = (root["ruleSets"] ?? root["content"]?["ruleSets"]) as JsonArray;
                var set = sets?.OfType<JsonObject>().FirstOrDefault(s => (string?)s["name"] == table || (string?)s["code"] == table);
                if (set is null) continue;
                var bands = (set["values"] as JsonArray)?.OfType<JsonObject>().Select(v => v["value"] as JsonObject).FirstOrDefault(v => v is not null)
                            ?? (set["rows"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault();
                if (bands?[band] is JsonObject b && b["periods"] is JsonValue pv && pv.TryGetValue<int>(out var p) && b["period_months"] is JsonValue mv && mv.TryGetValue<int>(out var m)
                    && p > 0 && m > 0)
                    return (p, m);
            }
        }

        // RS (R4-3 precedent): no window rule in content for the band means the release is never allowed (fail closed on a legal deadline)
        throw new CodedException(422, ReleaseWindowMath.WindowNotMet, "No release window is defined in the content for this schedule; the release cannot be signed.");
    }

    /// <summary>The current (not superseded), non-shadow runs of the asset's series of the named calculations, with the site-local date of each.</summary>
    private async Task<List<RunRow>> RunsAsync(JsonObject item, Guid asset, string zone, CancellationToken ct)
    {
        var names = (item["calculations"] as JsonArray ?? []).Select(x => (string?)x).OfType<string>().ToList();
        var keys = new[] { asset.ToString(), "appliance:" + asset, "asset:" + asset };
        var q = db.Set<CalcRun>().AsNoTracking().Where(r => r.SeriesKey != null && keys.Contains(r.SeriesKey) && !r.CalculationName.EndsWith("_shadow")
                                                           && !db.Set<CalcRun>().Any(s => s.SupersedesRunId == r.Id));
        if (names.Count > 0) q = q.Where(r => names.Contains(r.CalculationName));
        var rows = await q.Select(r => new { r.Id, r.CalculationName, r.OccurredAt, r.Results, r.ResultHash }).ToListAsync(ct);
        return [.. rows.Select(r => new RunRow(r.Id, r.CalculationName, SiteDateMath.ToSiteLocalDate(r.OccurredAt, zone), StateOf(r.Results), r.ResultHash))];
    }

    private static string? StateOf(string results)
    {
        try
        {
            return JsonNode.Parse(results) is JsonObject o && o["state"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------------------------------------ entry_requires_current

    private async Task EntryRequiresCurrentAsync(JsonObject item, PackRecord row, IReadOnlyDictionary<string, string?> fields, CancellationToken ct)
    {
        var code = (string?)item["code"] ?? PackRecordR5Codes.EntryNotCurrent;
        var kind = (string?)item["entry_kind"];
        var category = (string?)item["category"];
        var categoryField = (string?)item["category_field"] ?? "category";
        var assetField = (string?)item["asset_field"] ?? "asset";
        var types = (item["requires_record_types"] as JsonArray ?? []).Select(x => (string?)x).OfType<string>().ToList();
        if (kind is null || row.AssetId is not { } appliance) return;
        var entries = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id && e.EntryKind == kind).OrderBy(e => e.Seq).ToListAsync(ct);
        var relevant = entries.Select(e => PackRecordFields.Read(e.Fields)).Where(f => category is null || f.GetValueOrDefault(categoryField) == category).ToList();
        if (relevant.Count == 0) return;
        var on = DateOf(Field(fields, (string?)item["date_field"]))
                 ?? throw new CodedException(422, code, "The record has no date to judge the covering device on.");
        foreach (var f in relevant)
        {
            if (!Guid.TryParse(f.GetValueOrDefault(assetField), out var device))
                throw new CodedException(422, PackRecordR5Codes.EntryNotLinkedOnDate, "Name the covering device of each part marked covered.",
                    new Dictionary<string, object?> { ["field"] = assetField });
            // Run 14 R5 (F1442): a coupling ended on the day is still current that day. Run 16 R3 (F1812): couplings keep this INCLUSIVE reading by
            // their own comparison; the qualification rule (QualificationEndedRule) became exclusive and is not used for couplings
            var (lo, hi) = device.CompareTo(appliance) < 0 ? (device, appliance) : (appliance, device);
            var coupled = await db.Set<AssetCoupling>().AsNoTracking()
                .AnyAsync(c => c.AssetLoId == lo && c.AssetHiId == hi && c.StartedOn <= on && (c.EndedOn == null || c.EndedOn >= on), ct);
            if (!coupled)
                throw new CodedException(422, PackRecordR5Codes.EntryNotLinkedOnDate, $"The named device did not cover this asset on {on:yyyy-MM-dd}.",
                    new Dictionary<string, object?> { ["assetId"] = device, ["date"] = Ds(on) });
            var (lapses, current) = await LapsesAsync(device, types, on, ct);
            Details.Add(new { kind = EntryRequiresCurrent, asset_id = device, date = Ds(on), current });
            foreach (var lapse in lapses)
            {
                throw new CodedException(422, code, $"The covering device's {lapse.Name} was past its latest allowed date ({lapse.Deadline:yyyy-MM-dd}) on {on:yyyy-MM-dd}.",
                    new Dictionary<string, object?> { ["assetId"] = device, ["pm"] = lapse.Name, ["latestAllowed"] = lapse.Deadline is { } d ? Ds(d) : null, ["date"] = Ds(on) });
            }
        }
    }

    private sealed record Lapse(string Name, DateOnly? Deadline);

    /// <summary>Each PM completed by one of <paramref name="types"/> whose instance on the device was past its hard maximum on <paramref name="on"/> (or missing).</summary>
    private async Task<(List<Lapse> Lapses, List<object> Current)> LapsesAsync(Guid device, IReadOnlyList<string> types, DateOnly on, CancellationToken ct)
    {
        var lapses = new List<Lapse>();
        var current = new List<object>();
        if (types.Count == 0) return (lapses, current);
        var pms = await db.Set<PmSchedule>().AsNoTracking().Where(p => p.State == "active" && p.CompletionSources != null).ToListAsync(ct);
        foreach (var type in types)
        {
            var mine = pms.Where(p => p.CompletionSources!.Contains("\"" + type + "\"", StringComparison.Ordinal)).ToList();
            if (mine.Count == 0)
            {
                lapses.Add(new Lapse(type, null)); // fail closed: no PM tracks the required record (content and switch-on disagree)
                continue;
            }

            foreach (var p in mine)
            {
                var i = await db.Set<PmInstance>().AsNoTracking().SingleOrDefaultAsync(x => x.PmScheduleId == p.Id && x.AssetId == device, ct);
                if (i is null || i.ActivatedLocalDate > on || p.HardMaxValue is not { } max || p.HardMaxUnit is not { } unit)
                {
                    lapses.Add(new Lapse(p.Name, null));
                    continue;
                }

                var last = await db.Set<PmCycle>().AsNoTracking()
                    .Where(c => c.InstanceId == i.Id && c.Outcome == "completed" && c.CompletedLocalDate != null && c.CompletedLocalDate <= on)
                    .MaxAsync(c => c.CompletedLocalDate, ct);
                var deadline = Add(last ?? i.ActivatedLocalDate, max, unit);
                if (on > deadline) lapses.Add(new Lapse(p.Name, deadline));
                else current.Add(new { pm = p.Name, record_type = type, last_completed = last is { } lc ? Ds(lc) : null, latest_allowed = Ds(deadline) });
            }
        }

        return (lapses, current);
    }

    private static DateOnly Add(DateOnly from, int value, string unit) => unit switch
    {
        "days" => from.AddDays(value),
        "weeks" => from.AddDays(value * 7),
        "years" => SiteDateMath.AddYears(from, value),
        _ => SiteDateMath.AddMonths(from, value),
    };

    // ------------------------------------------------------------------------------------------------ support

    /// <summary>
    /// R5-1 (RS, layout data open_chain {record_type, state_field, state_value, date_field, exclude_field}): a record of the named type of the asset whose
    /// state field holds the open value and whose date lies in [start, end) is an open chain of the window; the record the start names in exclude_field
    /// is its own and does not count. A layout without open_chain refuses the signature (FXR5-1, F1446: fail closed).
    /// </summary>
    private async Task<bool> OpenChainInWindowAsync(JsonObject item, Guid asset, IReadOnlyDictionary<string, string?> startFields, DateOnly start, DateOnly end, CancellationToken ct)
    {
        // FXR5-1 (F1446, RS, fail closed on a legal deadline): a calc_clear_window item that names no open_chain cannot prove the window is free of an open
        // exceedance chain, so the signature is refused instead of deciding as if none were open
        if (item["open_chain"] is not JsonObject chain || (string?)chain["record_type"] is not { Length: > 0 } type)
            throw new CodedException(422, PackRecordCodes.FieldsInvalid,
                "The record's layout names a release window check without its open exceedance rule (open_chain), so the release cannot be signed.");
        var own = Field(startFields, (string?)chain["exclude_field"]);
        var rows = await (from r in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                          where t.Code == type && r.AssetId == asset
                          select new { r.Id, r.Fields }).ToListAsync(ct);
        foreach (var r in rows)
        {
            if (r.Id.ToString("D") == own) continue;
            var f = PackRecordFields.Read(r.Fields);
            if (Field(f, (string?)chain["state_field"]) != (string?)chain["state_value"]) continue;
            if (DateOf(Field(f, (string?)chain["date_field"])) is { } d && d >= start && d < end) return true;
        }

        return false;
    }

    private static string? Field(IReadOnlyDictionary<string, string?> fields, string? code) => code is null ? null : fields.GetValueOrDefault(code)?.Trim();

    /// <summary>A date field (yyyy-MM-dd, or the date part of a datetime written as a date).</summary>
    internal static DateOnly? DateOf(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        return s.Length >= 10 && DateOnly.TryParseExact(s[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var p) ? p : null;
    }

    private static string Ds(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
