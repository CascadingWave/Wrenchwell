using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 9 R6 derived valid-through dates (PEN-42, D6, D19, D30; contract R6Support T3; forks K705 to K708). The valid-through date of an asset's
/// record is DERIVED, never typed: there is no write route, the row is frozen (tg_derived_validity_frozen, WW003) and a correction is a new row
/// that supersedes the current one (superseded_by_id). Three fixed derivations, all exact date arithmetic (no floating point):
/// "end_of_month_plus_months" (the last day of the month that is <c>months</c> after the performed month), "performed_plus_days" (the
/// performed date plus <c>days</c>) and "inspection_hard_max" (the inspection instance's own valid_through_local_date, written at the seal; the
/// earlier of the certificate expiry and the hard maximum, unchanged). A pack record type derives only when the organization's rule set
/// assets.validity.&lt;record type&gt; is in force (pack content as data: derivation, months or days, requires_all_passed, lead_days); a record
/// with requires_all_passed and a choice field offering "pass" that does not hold "pass" derives nothing (the earlier row stays current).
/// Derivation runs in the closing (or addendum) transaction and is audited assets.validity.derived / .superseded.
/// </summary>
public sealed class ValidityDeriver(AppDbContext db, IAuditWriter audit, IActorContext actor, IAccessEvaluator access, RuleLookup rules, IClock clock,
    ILogger<ValidityDeriver> log, IRecordVisibility visibility) : IPackRecordLifecycle
{
    public const string RuleSetPrefix = "assets.validity.";
    public const string DerivationKey = "derivation";
    public const string MonthsKey = "months";
    public const string DaysKey = "days";
    public const string RequiresAllPassedKey = "requires_all_passed";
    public const string LeadDaysKey = "lead_days";
    public const string PerformedField = "performed_on";
    public const string PassChoice = "pass";
    public const string InspectionRecordType = "inspection";
    private const string Entity = "Asset";

    /// <summary>A guard of the date arithmetic (a hundred years of months or days), not a regulatory value: a larger rule value derives nothing.</summary>
    private const int MaxAmount = 36600;

    /// <summary>The fixed derivation codes (D30: no other derivation exists; a rule naming another code derives nothing).</summary>
    // Run 13 R3 (FL16, FLT-39, M218): "earliest_component_plus_months" derives the valid-through date of a component set (the earliest passing
    // component date of the latest set plus the months), only when every component of the set passes (the layout's component_set data).
    public static readonly string[] Derivations = ["inspection_hard_max", "end_of_month_plus_months", "performed_plus_days", Run13FleetR3Values.DerivationEarliestComponent];

    // ------------------------------------------------------------------------------------------------ pack records (IPackRecordLifecycle)

    public Task ClosedAsync(Guid packRecordId, CancellationToken ct = default) => FromPackRecordAsync(packRecordId, ct);

    public Task FieldAmendedAsync(Guid packRecordId, string fieldCode, CancellationToken ct = default) => FromPackRecordAsync(packRecordId, ct);

    /// <summary>PEN-42-AC1, AC2, AC4: derive from a closed pack record with its effective fields (stored values overlaid by field addenda).</summary>
    [RuleGoverned] // derivation, months or days and requires_all_passed from assets.validity.<record type>
    public async Task FromPackRecordAsync(Guid packRecordId, CancellationToken ct = default)
    {
        var row = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == packRecordId, ct);
        if (row is not { AssetId: not null, ClosedAt: not null }) return;
        // Run 13 R5 FLT-58 (contract 4): the derivation follows the record's effective vehicle (a vehicle addendum moves it)
        if (await PackRecordVehicles.EffectiveAsync(db, row.Id, row.AssetId, ct) is not { } assetId) return;
        var type = await db.Set<RecordType>().AsNoTracking().Where(t => t.Id == row.RecordTypeId).Select(t => new { t.Code, t.FieldsSchema }).SingleOrDefaultAsync(ct);
        if (type is null) return;
        var setName = RuleSetPrefix + type.Code;
        var today = await R5Reads.LocalDateAsync(db, row.SiteId, clock.UtcNow, ct); // Run 9 R6-FIX (R6-6, F6): the site-local date, not the UTC date
        var derivation = (await rules.TryGetAsync(setName, DerivationKey, today, ct))?.Text;
        if (derivation is null || !Derivations.Contains(derivation, StringComparer.Ordinal) || derivation == Derivations[0]) return;
        if (derivation == Run13FleetR3Values.DerivationEarliestComponent)
        {
            await FromComponentSetAsync(row, setName, today, ct);
            return;
        }

        var fields = await EffectiveFieldsAsync(row, ct);
        if (!fields.TryGetValue(PerformedField, out var performedText) || !DateOnly.TryParseExact(performedText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var performed))
            return;
        var all = (await rules.TryGetAsync(setName, RequiresAllPassedKey, today, ct))?.Bool ?? false;
        if (all && !AllPassed(type.FieldsSchema, fields)) return; // PEN-42-AC2: a failed component derives nothing; the earlier date stays

        var amount = derivation == Derivations[1] ? (await rules.TryGetAsync(setName, MonthsKey, today, ct))?.Number : (await rules.TryGetAsync(setName, DaysKey, today, ct))?.Number;
        if (amount is not { } n || n < 0 || n != decimal.Truncate(n) || n > MaxAmount) return;
        var validThrough = Derive(derivation, performed, (int)n);
        var inputs = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["rule_set"] = setName, [derivation == Derivations[1] ? MonthsKey : DaysKey] = (int)n, [RequiresAllPassedKey] = all,
        });
        await WriteAsync(assetId, row.SiteId, type.Code, type.Code, R6Values.SourcePackRecord, row.Id, derivation, performed, validThrough, inputs, ct);
        await LeaveOtherVehiclesAsync(row.Id, assetId, type.Code, ct);
    }

    /// <summary>
    /// Run 13 R3 (FL16, FLT-39 AC2, AC3, AC5): the set of the record's original (signed records, serialized on the original): when every
    /// component's latest result passes, valid through = the earliest passing date + months, one current row per set (the original's id names it,
    /// a later all-pass set supersedes it); a set with a failed component derives nothing (the asset shows not passed).
    /// </summary>
    [RuleGoverned] // months from assets.validity.<record type>
    private async Task FromComponentSetAsync(PackRecord row, string setName, DateOnly today, CancellationToken ct)
    {
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        if (PackComponentSets.ConfigOf(type, row.LayoutVersion) is not { } cfg || row.AssetId is null) return;
        var root = await PackComponentSets.RootOfAsync(db, row.Id, cfg, ct);
        // Run 13 R5 FLT-58 (contract 4): the set's vehicle is the effective vehicle of its original (a vehicle addendum on the original moves it)
        var rootAsset = root == row.Id ? row.AssetId : await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == root).Select(r => r.AssetId).SingleOrDefaultAsync(ct);
        var assetId = await PackRecordVehicles.EffectiveAsync(db, root, rootAsset, ct) ?? row.AssetId.Value;
        var set = await PackComponentSets.SetAsync(db, root, cfg, ct, include: row.Id);
        if (!set.AllPass || set.EarliestPassDate is not { } performed) return;
        var amount = (await rules.TryGetAsync(setName, MonthsKey, today, ct))?.Number;
        if (amount is not { } n || n < 0 || n != decimal.Truncate(n) || n > MaxAmount) return;
        var validThrough = Derive(Run13FleetR3Values.DerivationEarliestComponent, performed, (int)n);
        var inputs = JsonSerializer.Serialize(new Dictionary<string, object?> { ["rule_set"] = setName, [MonthsKey] = (int)n, ["set_record_ids"] = set.RecordIds });
        await WriteAsync(assetId, row.SiteId, type.Code, type.Code, R6Values.SourcePackRecord, root, Run13FleetR3Values.DerivationEarliestComponent, performed, validThrough, inputs, ct);
        await LeaveOtherVehiclesAsync(root, assetId, type.Code, ct);
    }

    /// <summary>
    /// Run 13 R5 FLT-58 (contract 4): once a record's vehicle is corrected, the current row it derived on the vehicle it was first filed against
    /// is superseded (by the corrected vehicle's row when there is one): the wrong vehicle no longer shows the record's valid-through. Audited.
    /// </summary>
    private async Task LeaveOtherVehiclesAsync(Guid recordId, Guid effectiveAsset, string recordType, CancellationToken ct)
    {
        var stale = await db.Set<DerivedValidity>().Where(v => v.RecordId == recordId && v.SourceKind == R6Values.SourcePackRecord && v.AssetId != effectiveAsset
                                                                && v.State == R6Values.ValidityCurrent).ToListAsync(ct);
        if (stale.Count == 0) return;
        var replacement = await db.Set<DerivedValidity>().AsNoTracking().Where(v => v.RecordId == recordId && v.AssetId == effectiveAsset && v.State == R6Values.ValidityCurrent)
            .Select(v => (Guid?)v.Id).FirstOrDefaultAsync(ct);
        var now = clock.UtcNow;
        foreach (var v in stale)
        {
            v.State = R6Values.ValiditySuperseded;
            v.SupersededAt = now;
            v.SupersededById = replacement;
        }

        await db.SaveChangesAsync(ct);
        foreach (var v in stale)
        {
            await audit.WriteAsync(new AuditEntry(AssetR6Events.ValiditySuperseded, AssetR6EntityTypes.DerivedValidity, v.Id,
                new { state = R6Values.ValidityCurrent, valid_through = v.ValidThrough, record_id = v.RecordId, asset_id = v.AssetId },
                new { state = R6Values.ValiditySuperseded, superseded_by_id = replacement, record_id = recordId, asset_id = effectiveAsset, record_type = recordType, reason = "vehicle_corrected" },
                SiteId: v.SiteId), ct);
        }
    }

    /// <summary>The exact date of a derivation (D30): no floating point, calendar month ends (a leap February has 29 days).</summary>
    public static DateOnly Derive(string derivation, DateOnly performed, int amount) => derivation switch
    {
        Run13FleetR3Values.DerivationEarliestComponent => SiteDateMath.AddMonths(performed, amount),
        "end_of_month_plus_months" => EndOfMonth(performed.AddMonths(amount)),
        "performed_plus_days" => performed.AddDays(amount),
        _ => throw new ArgumentOutOfRangeException(nameof(derivation), derivation, "Not a derivation with an amount."),
    };

    private static DateOnly EndOfMonth(DateOnly d) => new(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month));

    /// <summary>PEN-42 (requires_all_passed): every choice field offering "pass" holds "pass".</summary>
    private static bool AllPassed(string? schema, IReadOnlyDictionary<string, string> fields)
    {
        if (string.IsNullOrWhiteSpace(schema)) return true;
        using var doc = JsonDocument.Parse(schema);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return true;
        foreach (var f in doc.RootElement.EnumerateArray())
        {
            if (!f.TryGetProperty("code", out var code) || code.GetString() is not { } c) continue;
            if (!f.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array) continue;
            var offersPass = choices.EnumerateArray().Any(x => (x.ValueKind == JsonValueKind.String ? x.GetString() : x.TryGetProperty("value", out var v) ? v.GetString() : null) == PassChoice);
            if (offersPass && (!fields.TryGetValue(c, out var value) || value != PassChoice)) return false;
        }

        return true;
    }

    private async Task<Dictionary<string, string>> EffectiveFieldsAsync(PackRecord row, CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var doc = JsonDocument.Parse(row.Fields))
        {
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String) result[p.Name] = p.Value.GetString()!;
            }
        }

        var addenda = await db.Set<PackRecordAddendum>().AsNoTracking().Where(a => a.PackRecordId == row.Id && a.FieldCode != null).OrderBy(a => a.Seq).ToListAsync(ct);
        foreach (var a in addenda)
        {
            if (a.NewValue is null)
            {
                result.Remove(a.FieldCode!);
                continue;
            }

            using var v = JsonDocument.Parse(a.NewValue);
            if (v.RootElement.ValueKind == JsonValueKind.String) result[a.FieldCode!] = v.RootElement.GetString()!;
        }

        return result;
    }

    // ------------------------------------------------------------------------------------------------ inspections (PEN-42-AC6)

    /// <summary>
    /// PEN-42-AC6: a sealed inspection instance on an asset gives a derived row "inspection_hard_max" with the instance's own valid-through date
    /// (the seal's derivation is unchanged); one series per inspection schedule.
    /// </summary>
    public async Task FromInspectionAsync(InspectionInstance x, CancellationToken ct = default)
    {
        if (x.AssetId is not { } assetId || x.ValidThroughLocalDate is not { } validThrough || x.PerformedLocalDate is not { } performed || validThrough < performed) return;
        var series = x.PmScheduleId is { } pm ? pm.ToString("D") : InspectionRecordType;
        var inputs = JsonSerializer.Serialize(new Dictionary<string, object?> { ["pm_schedule_id"] = x.PmScheduleId, ["certificate_expiry"] = x.CertificateExpiryLocalDate });
        await WriteAsync(assetId, x.SiteId, InspectionRecordType, series, R6Values.SourceInspection, x.Id, Derivations[0], performed, validThrough, inputs, ct);
    }

    // ------------------------------------------------------------------------------------------------ write (supersede, never edit)

    private async Task WriteAsync(Guid assetId, Guid siteId, string recordType, string series, string sourceKind, Guid recordId, string derivation, DateOnly performed,
        DateOnly validThrough, string inputs, CancellationToken ct)
    {
        var me = actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"derived_validity:" + assetId.ToString("D") + ":" + recordType + ":" + series}, 0))", ct);
        var current = await db.Set<DerivedValidity>().SingleOrDefaultAsync(v => v.AssetId == assetId && v.RecordType == recordType && v.SeriesKey == series
                                                                               && v.State == R6Values.ValidityCurrent, ct);
        if (current is not null && current.RecordId == recordId && current.ValidThrough == validThrough && current.DerivationCode == derivation) return; // nothing new
        var now = clock.UtcNow;
        // Run 9 R6-FIX (R6-2, F2): a different record performed EARLIER than the current row's performance never replaces it (the same record may
        // amend itself, an addendum of its performed date); the skip is audited on the current row
        if (current is not null && current.RecordId != recordId && performed < current.PerformedOn)
        {
            await audit.WriteAsync(new AuditEntry(AssetR6Events.ValiditySkipped, AssetR6EntityTypes.DerivedValidity, current.Id, null, new
            {
                asset_id = assetId, record_type = recordType, source_kind = sourceKind, record_id = recordId, performed_on = performed, valid_through = validThrough,
                current_record_id = current.RecordId, current_performed_on = current.PerformedOn, current_valid_through = current.ValidThrough,
            }, SiteId: siteId), ct);
            log.LogInformation("Derivation for asset {AssetId} ({RecordType}) skipped: performed before the current row's performance", assetId, recordType);
            return;
        }

        var row = new DerivedValidity
        {
            Id = Ids.New(), AssetId = assetId, SiteId = siteId, RecordType = recordType, SeriesKey = series, SourceKind = sourceKind, RecordId = recordId,
            DerivationCode = derivation, PerformedOn = performed, ValidThrough = validThrough, RuleInputs = inputs, State = R6Values.ValidityCurrent, DerivedAt = now,
            CreatedBy = me, UpdatedBy = me,
        };
        if (current is not null)
        {
            current.State = R6Values.ValiditySuperseded;
            current.SupersededAt = now;
            await db.SaveChangesAsync(ct); // the old row leaves "current" first (ux_derived_validity_current)
        }

        db.Add(row);
        await db.SaveChangesAsync(ct);
        if (current is not null)
        {
            current.SupersededById = row.Id;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(AssetR6Events.ValiditySuperseded, AssetR6EntityTypes.DerivedValidity, current.Id,
                new { state = R6Values.ValidityCurrent, valid_through = current.ValidThrough, record_id = current.RecordId },
                new { state = R6Values.ValiditySuperseded, superseded_by_id = row.Id, record_id = recordId, asset_id = assetId, record_type = recordType, valid_through = validThrough },
                SiteId: siteId), ct);
        }

        await audit.WriteAsync(new AuditEntry(AssetR6Events.ValidityDerived, AssetR6EntityTypes.DerivedValidity, row.Id, null, new
        {
            asset_id = assetId, record_type = recordType, source_kind = sourceKind, record_id = recordId, derivation_code = derivation, performed_on = performed,
            valid_through = validThrough, supersedes_id = current?.Id,
        }, SiteId: siteId), ct);
        log.LogInformation("Derived valid-through {ValidThrough} for asset {AssetId} ({RecordType}, {Derivation})", validThrough, assetId, recordType, derivation);
    }

    // ------------------------------------------------------------------------------------------------ read (GET /assets/{id}/validity)

    /// <summary>The current rows of an asset the caller may see (assets.view at its site); an external account or a hidden asset is the unknown-id 404.</summary>
    public async Task<IReadOnlyList<ValidityView>> ForAssetAsync(Guid assetId, CancellationToken ct = default)
    {
        var site = await R5Reads.SiteOfAssetAsync(db, assetId, ct) ?? throw new NotFoundException(Entity);
        if (ActorKinds.IsEvaluated(actor.ActorKind))
        {
            if (await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct)) throw new NotFoundException(Entity);
            if (!(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.Assets, Actions.View, site)) throw new NotFoundException(Entity);
        }

        // Run 9 Gate 4 V4 (PEN-32): a validity derived from a record type hidden from the caller is left out (system jobs are not evaluated)
        var hiddenTypes = (await visibility.HiddenTypesAsync(ct)).ToList();
        var rows = await db.Set<DerivedValidity>().AsNoTracking().Where(v => v.AssetId == assetId && v.State == R6Values.ValidityCurrent && !hiddenTypes.Contains(v.RecordType))
            .OrderBy(v => v.ValidThrough).ThenBy(v => v.Id).ToListAsync(ct);
        if (rows.Count == 0) return [];
        var today = await R5Reads.LocalDateAsync(db, site, clock.UtcNow, ct);
        var codes = rows.Select(r => r.RecordType).Distinct().ToList();
        var names = await db.Set<RecordType>().AsNoTracking().Where(t => codes.Contains(t.Code)).ToDictionaryAsync(t => t.Code, t => t.Name, ct);
        var pmIds = rows.Where(r => r.SourceKind == R6Values.SourceInspection && Guid.TryParse(r.SeriesKey, out _)).Select(r => Guid.Parse(r.SeriesKey)).Distinct().ToList();
        var pms = await db.Set<PmSchedule>().AsNoTracking().Where(p => pmIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id.ToString("D"), p => p.Name, ct);
        var details = await DetailsAsync(rows, ct);
        return [.. rows.Select(r => new ValidityView(r.Id, r.RecordType,
            r.SourceKind == R6Values.SourceInspection ? pms.GetValueOrDefault(r.SeriesKey) ?? "Inspection" : names.GetValueOrDefault(r.RecordType, r.RecordType),
            r.ValidThrough, r.ValidThrough.DayNumber - today.DayNumber, r.RecordId, r.SourceKind, r.DerivationCode, r.PerformedOn, details.GetValueOrDefault(r.Id)))];
    }

    /// <summary>Run 13 R3 (FLT-41 AC1): the value of the layout's validity_label_field (the program name) of each pack-record row's source record.</summary>
    private async Task<Dictionary<Guid, string>> DetailsAsync(IReadOnlyList<DerivedValidity> rows, CancellationToken ct)
    {
        var result = new Dictionary<Guid, string>();
        foreach (var r in rows.Where(r => r.SourceKind == R6Values.SourcePackRecord))
        {
            var rec = await db.Set<PackRecord>().AsNoTracking().Where(p => p.Id == r.RecordId).Select(p => new { p.RecordTypeId, p.LayoutVersion, p.Fields }).SingleOrDefaultAsync(ct);
            if (rec?.LayoutVersion is not { } v) continue;
            var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == rec.RecordTypeId, ct);
            if (type.Layouts is not { } l || System.Text.Json.Nodes.JsonNode.Parse(l) is not System.Text.Json.Nodes.JsonArray a) continue;
            var layout = a.OfType<System.Text.Json.Nodes.JsonObject>().FirstOrDefault(x => (int?)x["layout_version"] == v);
            if ((string?)layout?["validity_label_field"] is not { } field) continue;
            using var doc = JsonDocument.Parse(rec.Fields);
            if (doc.RootElement.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String) result[r.Id] = value.GetString()!;
        }

        return result;
    }

    /// <summary>
    /// Run 13 R3 (FL16, FLT-39 AC1, AC3; seam P8): per record type with a component set (layout data), the latest signed original on the asset
    /// whose set (with its signed follow-ups) still has a failed component: state not_passed with the failing component labels. The same
    /// visibility as <see cref="ForAssetAsync"/> (assets.view at the asset's site; the unknown-id 404 otherwise; hidden types left out).
    /// </summary>
    public async Task<IReadOnlyList<NotPassedView>> NotPassedAsync(Guid assetId, CancellationToken ct = default)
    {
        var site = await R5Reads.SiteOfAssetAsync(db, assetId, ct) ?? throw new NotFoundException(Entity);
        if (ActorKinds.IsEvaluated(actor.ActorKind) && !(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.Assets, Actions.View, site)) throw new NotFoundException(Entity);
        var hidden = await visibility.HiddenTypesAsync(ct);
        var records = await db.Set<PackRecord>().AsNoTracking().Where(r => r.AssetId == assetId && r.LockedAt != null)
            .Select(r => new { r.Id, r.RecordTypeId, r.LayoutVersion, r.LockedAt }).ToListAsync(ct);
        var result = new List<NotPassedView>();
        foreach (var group in records.GroupBy(r => r.RecordTypeId))
        {
            var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == group.Key, ct);
            if (hidden.Contains(type.Code)) continue;
            PackComponentSet? latest = null;
            Guid latestRoot = Guid.Empty;
            foreach (var r in group.OrderByDescending(r => r.LockedAt))
            {
                if (PackComponentSets.ConfigOf(type, r.LayoutVersion) is not { } cfg) break;
                var root = await PackComponentSets.RootOfAsync(db, r.Id, cfg, ct);
                if (root == latestRoot) continue;
                var set = await PackComponentSets.SetAsync(db, root, cfg, ct, serialize: false);
                if (latest is null || (set.RootDate ?? DateOnly.MinValue) > (latest.RootDate ?? DateOnly.MinValue))
                {
                    latest = set;
                    latestRoot = root;
                }
            }

            if (latest is { AllPass: false, Latest.Count: > 0 })
                result.Add(new NotPassedView(type.Code, type.Name, R13NotPassed, latest.RootId, latest.RootDate, latest.Failing));
        }

        return result;
    }

    /// <summary>The state of a record type whose latest component set has a failed component (seam P8).</summary>
    public const string R13NotPassed = "not_passed";
}

/// <summary>
/// Run 9 R6 DerivedValidityJobs sweep (PEN-42-AC3, D6, T3): every current derived row of a pack record type whose rule set names lead_days is
/// claimed in app.reminder_log (item_type derived_validity, item_id the row, threshold d&lt;lead&gt; or expired, due_local_date the valid-through
/// date, site_id the asset's site), once per threshold and recipient (uq_reminder_log_dedupe: repeated runs and two workers send once). The
/// recipients are the active holders of the Supervisor/Approver baseline role who may view assets at the site. One notice per sweep for the
/// smallest lead due (larger leads due at the same time are claimed silently, suppressed); audited assets.validity.reminded. Inspection-derived
/// rows are reminded by the inspection tracker's own reminders (K708), not here.
/// </summary>
/// <remarks>Run 9 Gate 4 V4 (PEN-32): a recipient the row's record type is hidden from is skipped (never claimed, never notified).</remarks>
public sealed class ValidityReminders(AppDbContext db, IAuditWriter audit, IClock clock, RuleLookup rules, IAccessEvaluator access, INotifier notifier,
    ILogger<ValidityReminders> log, IRecordVisibility visibility)
{
    public const string ItemType = "derived_validity";
    public const string ExpiredThreshold = "expired";

    [RuleGoverned] // lead days from assets.validity.<record type> (lead_days)
    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var now = clock.UtcNow;
        var rows = await db.Set<DerivedValidity>().AsNoTracking().Where(v => v.State == R6Values.ValidityCurrent && v.SourceKind == R6Values.SourcePackRecord).ToListAsync(ct);
        if (rows.Count == 0) return 0;
        var todays = await R5Reads.LocalDatesAsync(db, [.. rows.Select(r => r.SiteId)], now, ct);
        var leadsByType = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var supervisors = new Dictionary<Guid, IReadOnlyList<Guid>>();
        var hiddenFor = new Dictionary<Guid, IReadOnlySet<string>>();
        // Run 9 R6-FIX (R6-9): the asset names and record type labels of the notices are read once for the sweep (no per-row queries)
        var assetIds = rows.Select(r => r.AssetId).Distinct().ToList();
        var assets = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).Select(a => new { a.Id, Text = a.Tag + " " + a.Name }).ToDictionaryAsync(a => a.Id, a => a.Text, ct);
        var typeCodes = rows.Select(r => r.RecordType).Distinct().ToList();
        var labels = await db.Set<RecordType>().AsNoTracking().Where(t => typeCodes.Contains(t.Code)).Select(t => new { t.Code, t.Name }).ToListAsync(ct);
        var labelOf = labels.GroupBy(t => t.Code, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);
        var sent = 0;
        foreach (var r in rows)
        {
            if (!todays.TryGetValue(r.SiteId, out var today)) continue;
            if (!leadsByType.TryGetValue(r.RecordType, out var leads))
            {
                leads = await LeadsAsync(ValidityDeriver.RuleSetPrefix + r.RecordType, DateOnly.FromDateTime(now.UtcDateTime), ct);
                leadsByType[r.RecordType] = leads;
            }

            var due = new List<string>();
            if (today > r.ValidThrough) due.Add(ExpiredThreshold);
            due.AddRange(leads.Where(l => today <= r.ValidThrough && today >= r.ValidThrough.AddDays(-l)).OrderBy(l => l).Select(l => "d" + l.ToString(CultureInfo.InvariantCulture)));
            if (due.Count == 0) continue;
            if (!supervisors.TryGetValue(r.SiteId, out var to))
            {
                to = await SupervisorsAsync(r.SiteId, now, ct);
                supervisors[r.SiteId] = to;
            }

            var visibleTo = new List<Guid>();
            foreach (var user in to)
            {
                if (!hiddenFor.TryGetValue(user, out var hiddenTypes))
                {
                    hiddenTypes = await visibility.HiddenTypesForAsync(user, ct);
                    hiddenFor[user] = hiddenTypes;
                }

                if (!hiddenTypes.Contains(r.RecordType)) visibleTo.Add(user);
            }

            to = visibleTo;
            if (to.Count == 0) continue;
            var notified = false;
            foreach (var threshold in due)
            {
                var claimed = new List<Guid>();
                foreach (var user in to)
                {
                    var id = Ids.New();
                    var me = SystemActor.Id;
                    var hit = await db.Database.SqlQuery<Guid>($"""
                        INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
                        VALUES ({org}, {id}, {ItemType}, {r.Id}, {threshold}, {r.ValidThrough}, {user}, {r.SiteId}, {today}, 'immediate', {now}, {me}, {me})
                        ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
                        RETURNING id AS "Value"
                        """).ToListAsync(ct);
                    if (hit.Count > 0) claimed.Add(hit[0]);
                }

                if (claimed.Count == 0) continue;
                var logs = await db.Set<ReminderLog>().Where(x => claimed.Contains(x.Id)).ToListAsync(ct);
                if (notified)
                {
                    foreach (var l in logs) l.State = "suppressed";
                    await db.SaveChangesAsync(ct);
                    continue;
                }

                var day = r.ValidThrough.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var asset = assets.GetValueOrDefault(r.AssetId) ?? string.Empty;
                var label = labelOf.GetValueOrDefault(r.RecordType) ?? r.RecordType;
                var result = await notifier.NotifyAsync(new NotifyRequest(AssetR6NoticeTypes.ValidityDue, [.. logs.Select(l => l.RecipientUserId)],
                    new Dictionary<string, string> { ["asset"] = asset, ["record"] = label, ["date"] = day, ["threshold"] = threshold }, AssetR6EntityTypes.DerivedValidity, r.Id,
                    $"{AssetR6NoticeTypes.ValidityDue}:{r.Id:N}:{threshold}"), ct);
                foreach (var l in logs)
                {
                    var notice = result.Recipients.FirstOrDefault(x => x.UserId == l.RecipientUserId);
                    l.State = notice is null ? "suppressed" : "sent";
                    l.SentAt = notice is null ? null : now;
                    l.NotificationId = notice?.NotificationId;
                }

                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(AssetR6Events.ValidityReminded, AssetR6EntityTypes.DerivedValidity, r.Id, null, new
                {
                    asset_id = r.AssetId, record_type = r.RecordType, record_id = r.RecordId, valid_through = r.ValidThrough, threshold, recipients = logs.Select(l => l.RecipientUserId).ToArray(),
                }, SiteId: r.SiteId), ct);
                notified = true;
                sent++;
            }
        }

        if (sent > 0) log.LogInformation("Derived validity reminders: {Count} sent", sent);
        return sent;
    }

    private async Task<List<int>> LeadsAsync(string setName, DateOnly asOf, CancellationToken ct)
    {
        var rule = await rules.TryGetAsync(setName, ValidityDeriver.LeadDaysKey, asOf, ct);
        if (rule?.Json is not { } json) return [];
        try
        {
            return [.. (JsonSerializer.Deserialize<int[]>(json) ?? []).Where(l => l >= 0).Distinct()];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Active holders of the Supervisor/Approver baseline role who may view assets at the site.</summary>
    private async Task<IReadOnlyList<Guid>> SupervisorsAsync(Guid siteId, DateTimeOffset now, CancellationToken ct)
    {
        var candidates = await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                                join r in db.Set<Role>().AsNoTracking() on ra.RoleId equals r.Id
                                join u in db.Set<AppUser>().AsNoTracking() on ra.UserId equals u.Id
                                where r.Baseline && r.Name == BaselineRoles.Supervisor && r.Status == "active" && u.Status == "active" && u.Id != SystemActor.Id
                                      && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                                select u.Id).Distinct().ToListAsync(ct);
        var result = new List<Guid>();
        foreach (var user in candidates)
        {
            if ((await access.ForUserAsync(user, null, ct)).HasForSite(Areas.Assets, Actions.View, siteId)) result.Add(user);
        }

        return result;
    }
}
