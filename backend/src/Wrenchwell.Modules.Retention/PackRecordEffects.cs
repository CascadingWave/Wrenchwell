using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 14 R5 (G1; spec 4 PackRecordEffects; RR12, RR18, RR22; F1352, F1398): the layout's record effects, run inside the transaction of the
/// record's create (on_create), final signature (on_lock) or field addendum (on_addendum). Each effect writes records.packeffect.applied in the
/// same transaction (a failing audit writer rolls the signature back). Kinds (layout data; no pack, record type, flag, attribute or template code
/// in this file): set_flag {flag | flag_by_field + map, date_field} (the flag and the PM instances of its pack_flag PMs, activated AT the date),
/// clear_flag {flag | flag_from_record} (the flag and those instances ended), set_attribute {attribute, from_field | field, edit_kind},
/// satisfy_clock {template | template_by_rule_set + rule_set_from, subject_link ('self' or a link field), reason} and start_clock {template |
/// template_by_rule_set + rule_set_from, start_at_field, second_input_field, start_key with {record_id}}. Its callers are the pack record
/// services only (a person's request; no job, rule, import or AI reaches it: structural scan).
/// </summary>
public sealed class PackRecordEffects(AppDbContext db, IAuditWriter audit, IPackFlagEffects flags, IPackFlagSchedules schedules, IPackAttributeEffects attributes,
    IReviewClockStarter starter, ISubjectClocks subjectClocks, ISubjectClockViews clockViews, IClock clock)
{
    public const string OnCreate = "on_create";
    public const string OnLock = "on_lock";
    public const string OnAddendum = "on_addendum";
    public const string Released = "released";
    private const string SubjectKind = "pack_record";

    /// <summary>The effects of <paramref name="key"/> of the layout for the record (fields as stored now, the record's site zone).</summary>
    internal async Task RunAsync(JsonObject layout, string key, PackRecord row, CancellationToken ct)
    {
        if (layout[key] is not JsonArray items || items.Count == 0) return;
        var fields = PackRecordFields.Read(row.Fields);
        var zone = await ZoneAsync(row.SiteId, ct);
        foreach (var item in items.OfType<JsonObject>())
        {
            if (key == OnAddendum) continue; // the addendum effects run through RunAddendumAsync with the changed field
            await ApplyAsync(item, row, fields, zone, null, ct);
        }
    }

    /// <summary>The on_addendum effects naming <paramref name="field"/>: the new value is applied with the edit kind of the item (a correction by default).</summary>
    internal async Task RunAddendumAsync(JsonObject layout, PackRecord row, string field, string? oldValue, string? newValue, string reason, CancellationToken ct)
    {
        if (layout[OnAddendum] is not JsonArray items) return;
        var zone = await ZoneAsync(row.SiteId, ct);
        foreach (var item in items.OfType<JsonObject>().Where(i => (string?)i["field"] == field))
        {
            var fields = PackRecordFields.Read(row.Fields);
            fields[field] = newValue;
            await ApplyAsync(item, row, fields, zone, new Amend(field, oldValue, newValue, reason), ct);
        }
    }

    private sealed record Amend(string Field, string? OldValue, string? NewValue, string Reason);

    private async Task ApplyAsync(JsonObject item, PackRecord row, IReadOnlyDictionary<string, string?> fields, string zone, Amend? amend, CancellationToken ct)
    {
        var kind = (string?)item["kind"];
        object? detail = kind switch
        {
            "set_flag" => await SetFlagAsync(item, row, fields, zone, ct),
            "clear_flag" => await ClearFlagAsync(item, row, fields, ct),
            "set_attribute" => await SetAttributeAsync(item, row, fields, zone, amend, ct),
            "satisfy_clock" => await SatisfyClockAsync(item, row, fields, ct),
            "start_clock" => await StartClockAsync(item, row, fields, zone, ct),
            // fail closed: an effect this build does not know never silently skips a regulated change
            _ => throw new CodedException(422, PackRecordR5Codes.EffectFailed, $"The record's layout names an effect this version does not know ({kind})."),
        };
        if (detail is null) return;
        await audit.WriteAsync(new AuditEntry(PackRecordR5Events.EffectApplied, PackRecordEntityTypes.Record, row.Id, null,
            new { kind, record_id = row.Id, asset_id = row.AssetId, detail }, amend?.Reason, SiteId: row.SiteId), ct);
    }

    // ------------------------------------------------------------------------------------------------ flags

    private async Task<object?> SetFlagAsync(JsonObject item, PackRecord row, IReadOnlyDictionary<string, string?> fields, string zone, CancellationToken ct)
    {
        if (row.AssetId is not { } asset) throw new CodedException(422, PackRecordR5Codes.EffectFailed, "The record names no asset to flag.");
        var flag = FlagOf(item, fields) ?? throw new CodedException(422, PackRecordR5Codes.EffectFailed, "The record does not say which schedule it starts.");
        var on = SignPreconditions.DateOf(Text(fields, (string?)item["date_field"])) ?? await TodayAsync(zone, ct);
        var set = await flags.SetAsync(asset, flag, row.Id, ct);
        var changes = await schedules.ActivateAsync(asset, flag, on, row.Id, ct);
        return new
        {
            target = flag, flag_set = set, activated_on = Ds(on),
            instances = changes.Select(c => new { instance_id = c.InstanceId, pm_schedule_id = c.PmScheduleId, change = c.Change, latest_allowed = c.HardMaxDue }),
        };
    }

    private async Task<object?> ClearFlagAsync(JsonObject item, PackRecord row, IReadOnlyDictionary<string, string?> fields, CancellationToken ct)
    {
        if (row.AssetId is not { } asset) throw new CodedException(422, PackRecordR5Codes.EffectFailed, "The record names no asset.");
        var flag = (string?)item["flag"];
        Guid? from = null;
        if (flag is null && Text(fields, (string?)item["flag_from_record"]) is { } linkedText && Guid.TryParse(linkedText, out var linked))
        {
            from = linked;
            var source = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == linked && r.AssetId == asset, ct);
            var type = source is null ? null : await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == source.RecordTypeId, ct);
            if (source is not null && type is not null && PackRecordFields.Layout(type, source.LayoutVersion ?? 0) is { } srcLayout && srcLayout[OnLock] is JsonArray srcEffects)
            {
                var srcFields = PackRecordFields.Read(source.Fields);
                flag = srcEffects.OfType<JsonObject>().Where(e => (string?)e["kind"] == "set_flag").Select(e => FlagOf(e, srcFields)).FirstOrDefault(f => f is not null);
            }
        }

        if (flag is null) throw new CodedException(422, PackRecordR5Codes.EffectFailed, "The record does not say which schedule it ends.");
        var cleared = await flags.ClearAsync(asset, flag, row.Id, ct);
        var ended = await schedules.EndAsync(asset, flag, (string?)item["reason"] ?? Released, row.Id, ct);
        return new { target = flag, flag_cleared = cleared, source_record_id = from, instances = ended.Select(c => new { instance_id = c.InstanceId, pm_schedule_id = c.PmScheduleId, change = c.Change }) };
    }

    private static string? FlagOf(JsonObject item, IReadOnlyDictionary<string, string?> fields)
    {
        if ((string?)item["flag"] is { Length: > 0 } direct) return direct;
        var by = Text(fields, (string?)item["flag_by_field"]);
        return by is not null && item["map"] is JsonObject map && (string?)map[by] is { Length: > 0 } mapped ? mapped : null;
    }

    // ------------------------------------------------------------------------------------------------ attributes

    private async Task<object?> SetAttributeAsync(JsonObject item, PackRecord row, IReadOnlyDictionary<string, string?> fields, string zone, Amend? amend, CancellationToken ct)
    {
        if (row.AssetId is not { } asset) throw new CodedException(422, PackRecordR5Codes.EffectFailed, "The record names no asset.");
        var attribute = (string?)item["attribute"] ?? throw new CodedException(422, PackRecordR5Codes.EffectFailed, "The effect names no attribute.");
        var editKind = (string?)item["edit_kind"] ?? (amend is null ? "changed" : "correction");
        var field = amend?.Field ?? (string?)item["from_field"] ?? (string?)item["field"];
        var value = Text(fields, field);
        if (value is null) return null; // nothing to write (the field is blank)
        // a changed value applies from its own date (a date value), a correction supersedes the value written from the record's original date
        var original = PackRecordFields.Read(row.Fields).GetValueOrDefault(field ?? string.Empty);
        var from = editKind == "correction"
            ? SignPreconditions.DateOf(original ?? amend?.OldValue) ?? await TodayAsync(zone, ct)
            : SignPreconditions.DateOf(value) ?? await TodayAsync(zone, ct);
        var reason = amend?.Reason is { Length: >= 10 } r ? r : $"Written by signed record {row.Id:D}" + (amend is null ? string.Empty : $": {amend.Reason}");
        await attributes.SetAsync(asset, attribute, value, from, editKind, reason, ct);
        return new { target = attribute, value, effective_from = Ds(from), edit_kind = editKind, from_field = field };
    }

    // ------------------------------------------------------------------------------------------------ clocks

    private async Task<object?> SatisfyClockAsync(JsonObject item, PackRecord row, IReadOnlyDictionary<string, string?> fields, CancellationToken ct)
    {
        var template = await TemplateOfAsync(item, row, fields, ct);
        var link = (string?)item["subject_link"] ?? "self";
        Guid subject;
        if (link == "self") subject = row.Id;
        else if (!Guid.TryParse(Text(fields, link), out subject)) return null; // no linked record: nothing to satisfy
        var reason = (string?)item["reason"] ?? "satisfied";
        var open = (await clockViews.ForSubjectsAsync([subject], ct))
            .Where(c => c.TemplateCode == template && DeadlineStatuses.Open.Contains(c.Status) || c.TemplateCode == template && c.Status == "paused").ToList();
        var done = new List<Guid>();
        foreach (var c in open)
            if (await subjectClocks.SatisfyAsync(c.ClockId, reason, $"{reason}: record {row.Id:D}", ct)) done.Add(c.ClockId);
        return new { target = template, subject_id = subject, reason, clock_ids = done };
    }

    private async Task<object?> StartClockAsync(JsonObject item, PackRecord row, IReadOnlyDictionary<string, string?> fields, string zone, CancellationToken ct)
    {
        var template = await TemplateOfAsync(item, row, fields, ct);
        var raw = Text(fields, (string?)item["start_at_field"]);
        DateTimeOffset startAt;
        DateOnly startLocal;
        if (raw is { Length: 10 } && SignPreconditions.DateOf(raw) is { } dateOnly)
        {
            startLocal = dateOnly;
            startAt = SiteDateMath.StartOfLocalDay(dateOnly, zone);
        }
        else if (raw is not null && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
        {
            startAt = at.ToUniversalTime();
            startLocal = SiteDateMath.ToSiteLocalDate(startAt, zone);
        }
        else
        {
            // fail closed (R4-3): a regulated clock never starts from "now" when its start field is blank
            throw new CodedException(422, PackRecordR5Codes.EffectFailed, "The record has no start date for its deadline clock.",
                new Dictionary<string, object?> { ["field"] = (string?)item["start_at_field"] });
        }

        var second = SignPreconditions.DateOf(Text(fields, (string?)item["second_input_field"]));
        var key = ((string?)item["start_key"] ?? "record:{record_id}").Replace("{record_id}", row.Id.ToString("D"), StringComparison.Ordinal);
        var clockId = await starter.StartAsync(new ReviewClockStart(template, SubjectKind, row.Id, row.SiteId, startAt, startLocal, zone, key, SecondInputLocalDate: second), ct)
                      ?? throw new CodedException(422, PackRecordR5Codes.EffectFailed, $"No active review template hosts the deadline clock {template}; the record cannot start it.");
        return new { target = template, start_key = key, start_local_date = Ds(startLocal), second_input = second is { } s ? Ds(s) : null, clock_id = clockId };
    }

    /// <summary>The template of the item: template, else template_by_rule_set keyed by the rule set (own field rule_set, or rule_set_from's linked record).</summary>
    private async Task<string> TemplateOfAsync(JsonObject item, PackRecord row, IReadOnlyDictionary<string, string?> fields, CancellationToken ct)
    {
        if ((string?)item["template"] is { Length: > 0 } t) return t;
        if (item["template_by_rule_set"] is JsonObject map)
        {
            var ruleSetField = (string?)item["rule_set_field"] ?? "rule_set";
            var ruleSet = Text(fields, ruleSetField);
            if ((string?)item["rule_set_from"] is { } linkField && Guid.TryParse(Text(fields, linkField), out var linked))
            {
                var other = await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == linked).Select(r => r.Fields).SingleOrDefaultAsync(ct);
                if (other is not null) ruleSet = PackRecordFields.Read(other).GetValueOrDefault(ruleSetField)?.Trim() ?? ruleSet;
            }

            if (ruleSet is not null && (string?)map[ruleSet] is { Length: > 0 } byRule) return byRule;
            throw new CodedException(422, PackRecordR5Codes.EffectFailed, "The record's rule set is not known, so its deadline clock cannot be chosen.",
                new Dictionary<string, object?> { ["ruleSet"] = ruleSet });
        }

        throw new CodedException(422, PackRecordR5Codes.EffectFailed, "The effect names no clock template.");
    }

    // ------------------------------------------------------------------------------------------------ support

    private async Task<string> ZoneAsync(Guid siteId, CancellationToken ct) => await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleAsync(ct);

    private Task<DateOnly> TodayAsync(string zone, CancellationToken ct) => Task.FromResult(SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone));

    private static string? Text(IReadOnlyDictionary<string, string?> fields, string? code) => code is null ? null : fields.GetValueOrDefault(code)?.Trim() is { Length: > 0 } v ? v : null;

    private static string Ds(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
