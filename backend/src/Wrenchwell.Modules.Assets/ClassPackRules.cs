using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 13 R1 (FL2, FL3, FL4; FLT-12, 13, 56): the rules a pack puts on an asset class (app.asset_class.pack_config), applied on every save path
/// (create, edit, class change, import row, attribute batch). Required fields with conditions and year bounds; protected fields that only a
/// person changes, with a reason, audited (refusals in their own transaction); the class action verb for identification and ownership edits;
/// the effective-dated attribute values written in the same unit of work as the asset. Nothing here names a pack: it reads the class data.
/// </summary>
public sealed class ClassPackRules(AppDbContext db, AssetAccess access, IActorContext actor, IRefusalAudit refusals, IAuditWriter audit, IClock clock)
{
    public const int ReasonMin = 10;
    public const int ReasonMax = 500;
    private const string SubjectAsset = AttributeValueService.SubjectAsset;

    /// <summary>The fields of an asset a class rule reads (built-in fields by snake_case name, attributes as attribute:&lt;code&gt;).</summary>
    public sealed record Values(string? Manufacturer, string? Model, string? SerialNumber, IReadOnlyDictionary<string, string?> Attributes)
    {
        public string? Get(string field) => field switch
        {
            "manufacturer" => Manufacturer,
            "model" => Model,
            "serial_number" => SerialNumber,
            _ when field.StartsWith("attribute:", StringComparison.Ordinal) => Attributes.GetValueOrDefault(field["attribute:".Length..]),
            _ => null,
        };
    }

    public static ClassPackConfig? Config(ClassFacts? c) => ClassPackConfig.Parse(c?.PackConfig);

    /// <summary>The errors key of a field: its error_key, else the built-in camelCase name, else the attribute code in camelCase.</summary>
    public static string ErrorKey(ClassRequiredField r) => r.ErrorKey ?? ErrorKey(r.Field);

    public static string ErrorKey(string field) => field switch
    {
        "manufacturer" => "manufacturer",
        "model" => "model",
        "serial_number" => "serialNumber",
        _ when field.StartsWith("attribute:", StringComparison.Ordinal) => Camel(field["attribute:".Length..]),
        _ => Camel(field),
    };

    private static string Camel(string snake)
    {
        var parts = snake.Split('_', StringSplitOptions.RemoveEmptyEntries);
        return string.Concat(parts.Select((p, i) => i == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..]));
    }

    /// <summary>Every missing or out-of-range required field of the resulting values (all at once, FLT-12 AC1 and AC4).</summary>
    public static void CheckRequired(ClassPackConfig cfg, string className, Values v, int siteLocalYear, Dictionary<string, string[]> errors)
    {
        foreach (var r in cfg.RequiredFields)
        {
            if (r.When is { } when && !Applies(when, v)) continue;
            var key = ErrorKey(r);
            var value = v.Get(r.Field)?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                errors[key] = [r.Message ?? $"{r.Label} is required for class {className}."];
                continue;
            }

            if (r.Min is not null || r.MaxOffsetYears is not null)
            {
                var max = r.MaxOffsetYears is { } off ? ClassPackConfigRules.MaxYear(siteLocalYear, off) : int.MaxValue;
                var min = r.Min ?? int.MinValue;
                if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) || n < min || n > max)
                    errors[key] = [r.MaxOffsetYears is null ? $"{r.Label} must be at least {min}." : $"{r.Label} must be between {min} and {max}."];
            }
        }
    }

    private static bool Applies(ClassFieldCondition when, Values v)
    {
        var actual = v.Get(when.Field)?.Trim();
        var expected = when.ValueJson is null ? null : JsonNode.Parse(when.ValueJson);
        static string? Str(JsonNode? n) => n is JsonValue jv ? (jv.TryGetValue<string>(out var s) ? s : jv.ToJsonString()) : n?.ToJsonString();
        return when.Op switch
        {
            "not_equals" => !string.Equals(actual, Str(expected), StringComparison.Ordinal),
            "in" => expected is JsonArray a && a.Any(x => string.Equals(actual, Str(x), StringComparison.Ordinal)),
            _ => string.Equals(actual, Str(expected), StringComparison.Ordinal),
        };
    }

    /// <summary>The attribute values in force for the asset on a date (code to value; the correction chain head of each).</summary>
    public async Task<Dictionary<string, string?>> InForceAsync(Guid assetId, DateOnly asOf, CancellationToken ct)
    {
        var rows = await db.Set<AttributeValueHistory>().AsNoTracking().Where(r => r.SubjectKind == SubjectAsset && r.SubjectId == assetId).ToListAsync(ct);
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var g in rows.GroupBy(r => r.AttributeCode))
            if (AttributeValueService.Head([.. g], asOf) is { } head) result[g.Key] = JsonSerializer.Deserialize<string?>(head.Value);
        return result;
    }

    /// <summary>The site-local date of now in the site's zone.</summary>
    public async Task<DateOnly> SiteTodayAsync(Guid siteId, CancellationToken ct)
    {
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleAsync(ct);
        var utc = clock.UtcNow.ToUniversalTime();
        return await db.Database.SqlQuery<DateOnly>($"SELECT ({utc} AT TIME ZONE {zone})::date AS \"Value\"").SingleAsync(ct);
    }

    /// <summary>
    /// FL3 (RS-1): a protected field changes only by a person. A non-person (API key, import, rule, sync, AI, system) is refused 403
    /// protected_attribute_person_only and the refusal is audited in its own transaction (actor kind, field, source).
    /// </summary>
    public async Task EnsurePersonAsync(Guid assetId, IReadOnlyCollection<string> fields, string route, CancellationToken ct, ClassPackConfig? cfg = null, bool import = false)
    {
        if (fields.Count == 0 || ProtectedAttributeGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        // one refusal row per refused attempt (FLT-56 AC1, FLT-13 AC4): the fields, the actor kind and the source (the route for a key)
        // the audit names a built-in field by its column (class: asset_class_id), an attribute by its code
        static string Column(string f) => f switch { "class" => "asset_class_id", _ when f.StartsWith("attribute:", StringComparison.Ordinal) => f["attribute:".Length..], _ => f };
        await refusals.WriteAsync(new AuditEntry(AssetPackClassEvents.ProtectedFieldRefused, AssetService.RecordType, assetId, null,
            new { field = Column(fields.First()), fields = fields.Select(Column).ToList(), actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source ?? route, route, code = ProtectedAttributeGuard.Code }, null), ct);
        var labels = await LabelsAsync(fields, ct);
        var noun = cfg?.RecordNoun ?? "asset of this class";
        var text = import || actor.Source == "import_batch"
            ? $"{labels} of a {noun} cannot change by import"
            : $"{labels} of a {noun} can only be changed by a person.";
        throw new CodedException(403, ProtectedAttributeGuard.Code, text);
    }

    /// <summary>"Class and ownership": the display names of protected fields joined for a message.</summary>
    private async Task<string> LabelsAsync(IReadOnlyCollection<string> fields, CancellationToken ct)
    {
        var codes = fields.Where(f => f.StartsWith("attribute:", StringComparison.Ordinal)).Select(f => f["attribute:".Length..]).ToList();
        var defs = await db.Set<AttributeDefinition>().AsNoTracking().Where(d => d.SubjectKind == SubjectAsset && codes.Contains(d.Code)).ToDictionaryAsync(d => d.Code, d => d.Label, ct);
        var names = fields.Select(f => f switch
        {
            "class" => "class",
            "safety_critical" => "safety critical",
            "disposal" => "disposal",
            _ when f.StartsWith("attribute:", StringComparison.Ordinal) => (defs.GetValueOrDefault(f["attribute:".Length..]) ?? f["attribute:".Length..]).ToLowerInvariant(),
            _ => f.Replace('_', ' '),
        }).Distinct().ToList();
        var joined = names.Count <= 1 ? names.FirstOrDefault() ?? "This field" : string.Join(", ", names[..^1]) + " and " + names[^1];
        return char.ToUpperInvariant(joined[0]) + joined[1..];
    }

    /// <summary>
    /// After a save of an asset of a pack class: assets.vehicle.identification_changed when an identification field changed (always on create)
    /// and assets.vehicle.ownership_changed when an ownership attribute changed (old and new, effective date, edit kind), same transaction.
    /// </summary>
    public async Task SavedAsync(Guid assetId, Guid siteId, ClassPackConfig cfg, Values before, Values after, IReadOnlyList<(string Code, string? Old, string New)> writes, DateOnly from,
        string editKind, CancellationToken ct, bool created = false)
    {
        var ident = new[] { "manufacturer", "model", "serial_number" }.Concat(cfg.IdentificationFields).Distinct().ToList();
        var changed = ident.Where(f => !string.Equals(before.Get(f)?.Trim(), after.Get(f)?.Trim(), StringComparison.Ordinal)).ToList();
        if (changed.Count > 0 && (cfg.IdentificationFields.Count > 0 || cfg.RequiredFields.Count > 0))
            await audit.WriteAsync(new AuditEntry(AssetPackClassEvents.IdentificationChanged, AssetService.RecordType, assetId,
                changed.ToDictionary(f => f, f => before.Get(f)), changed.ToDictionary(f => f, f => after.Get(f)), null, SiteId: siteId), ct);
        // the first ownership values of a new asset are its record, not a change (FLT-13 AC6: one row per ownership change)
        var owned = created ? [] : writes.Where(w => cfg.OwnershipFields.Contains("attribute:" + w.Code)).ToList();
        if (owned.Count > 0)
            await audit.WriteAsync(new AuditEntry(AssetPackClassEvents.OwnershipChanged, AssetService.RecordType, assetId,
                owned.ToDictionary(w => w.Code, w => w.Old), new { values = owned.ToDictionary(w => w.Code, w => w.New), effective_from = from, edit_kind = editKind, actor = actor.ActorId },
                null, SiteId: siteId), ct);
    }

    /// <summary>A non-person disposal (an action, not a field): 403 regulated_action_person_only, refusal audited in its own transaction.</summary>
    public async Task EnsurePersonForActionAsync(Guid assetId, string action, CancellationToken ct)
    {
        if (ProtectedAttributeGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        await refusals.WriteAsync(new AuditEntry(AssetPackClassEvents.ProtectedFieldRefused, AssetService.RecordType, assetId, null,
            new { field = action, actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, code = RegulatedActorGuard.Code }, null), ct);
        throw new CodedException(403, RegulatedActorGuard.Code, "Only a person can do this.");
    }

    /// <summary>A person's protected change needs a reason of 10 to 500 characters (422 otherwise; FLT-56 AC2).</summary>
    public static string RequireReason(string? reason)
    {
        var r = reason?.Trim();
        if (r is null || r.Length < ReasonMin) throw new CodedException(422, AssetPackClassCodes.ProtectedReasonRequired, $"Give a reason of at least {ReasonMin} characters for this change.") { };
        if (r.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        return r;
    }

    /// <summary>
    /// Run 14 R1 (F1303, RR3): a decimal attribute the class lists in positive_attributes must be greater than zero (422 value_invalid). A blank
    /// value is "unknown" and is never written; zero is refused so a charge of zero can never stand in for an unknown one.
    /// </summary>
    public static void CheckPositive(ClassPackConfig? cfg, AttributeDefinition d, string value)
    {
        if (cfg is null || d.ValueType != "decimal" || !cfg.MustBePositive(d.Code)) return;
        if (!decimal.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out var n) || n <= 0m)
            throw new CodedException(422, AttributeCodes.ValueInvalid, $"{d.Code} must be greater than zero; leave it blank when it is not known.");
    }

    /// <summary>
    /// Run 14 R1 (F1303, RR2, F1309): a person writing a value the class protects needs the class edit_protected verb at the site as well (when
    /// the class names one); checked after the person-only guard.
    /// </summary>
    public Task EnsureProtectedVerbAsync(ClassPackConfig cfg, IEnumerable<string> fields, Guid siteId, CancellationToken ct) =>
        cfg.EditProtectedVerb is { } verb && fields.Any(cfg.Protects) ? EnsureVerbAsync(verb, siteId, ct) : Task.CompletedTask;

    /// <summary>The class action verb (pack_config.action_verbs, area.verb) at the asset's site, else 403 naming the verb.</summary>
    public async Task EnsureVerbAsync(string? areaVerb, Guid siteId, CancellationToken ct)
    {
        if (areaVerb is null) return;
        var dot = areaVerb.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || !await access.HasForSiteAsync(areaVerb[..dot], areaVerb[(dot + 1)..], siteId, ct))
            throw new ForbiddenException($"You need {areaVerb} at this site for this change.");
    }

    /// <summary>
    /// The attribute values of a save, written as changed rows from <paramref name="from"/> in the caller's unit of work (one value per subject,
    /// attribute and date: a competing row answers 409). A value equal to the one in force is skipped. Returns (code, old, new) per write.
    /// </summary>
    public async Task<List<(string Code, string? Old, string New)>> WriteAsync(Guid orgId, Guid assetId, IReadOnlyList<AssetAttributeInput> items, DateOnly from, string editKind,
        string? reason, CancellationToken ct, ClassPackConfig? cfg = null)
    {
        var written = new List<(string, string?, string)>();
        if (items.Count == 0) return written;
        var codes = items.Select(i => i.Code?.Trim() ?? string.Empty).ToList();
        var defs = await db.Set<AttributeDefinition>().AsNoTracking().Where(d => d.SubjectKind == SubjectAsset && codes.Contains(d.Code) && d.Active).ToDictionaryAsync(d => d.Code, ct);
        var rows = await db.Set<AttributeValueHistory>().AsNoTracking().Where(r => r.SubjectKind == SubjectAsset && r.SubjectId == assetId && codes.Contains(r.AttributeCode)).ToListAsync(ct);
        var now = clock.UtcNow;
        var added = new List<AttributeValueHistory>();
        foreach (var item in items)
        {
            var code = item.Code?.Trim() ?? string.Empty;
            if (!defs.TryGetValue(code, out var d)) throw new ValidationException("attributes", $"No attribute {code} is defined for assets.");
            var at = item.EffectiveFrom ?? from;
            var old = AttributeValueService.Head([.. rows.Where(r => r.AttributeCode == code)], at) is { } h ? JsonSerializer.Deserialize<string?>(h.Value) : null;
            if (string.IsNullOrWhiteSpace(item.Value)) continue; // an empty value never deletes (FLT-12 AC3: unticking marked keeps the company number)
            var value = AttributeValueService.Check(d, item.Value);
            CheckPositive(cfg, d, value); // Run 14 R1 (F1303, RR3)
            if (string.Equals(old, value, StringComparison.Ordinal)) continue;
            var row = new AttributeValueHistory
            {
                OrgId = orgId, Id = Ids.New(), SubjectKind = SubjectAsset, SubjectId = assetId, AttributeCode = code, Value = JsonSerializer.Serialize(value), EffectiveFrom = at,
                EditKind = editKind, Reason = reason, RecordedBy = actor.ActorId, RecordedAt = now, ActorKind = actor.ActorKind == ActorKind.User ? "human" : "system",
            };
            if (editKind == AttributeEditKinds.Correction)
            {
                // a correction supersedes the value starting on that date; an attribute with no value from that date gets its first value
                // (a batch correcting ownership adds the owner name the wrong value lacked)
                if (AttributeValueService.ChainHead([.. rows.Where(r => r.AttributeCode == code)], at) is { } head)
                {
                    row.SupersedesId = head.Id;
                    row.RecomputeStatus = AttributeRecomputeStates.Queued;
                }
                // Run 13 Gate 4 (CS13-3; Tier 1 candidate: a back-dated vehicle record): only an attribute with no value at all takes its first value
                // this way (F1249); with any recorded value, a correction dated where no value starts is refused like the single route
                // (AttributeValues.cs: "No value of this attribute starts on this date"), never written as a back-dated "changed" row
                else if (rows.Any(r => r.AttributeCode == code))
                    throw new ValidationException("effectiveFrom", "No value of this attribute starts on this date; record a changed value instead.");
                else row.EditKind = AttributeEditKinds.Changed;
            }

            db.Add(row);
            added.Add(row);
            written.Add((code, old, value));
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" })
        {
            foreach (var r in added) db.Entry(r).State = EntityState.Detached;
            throw new CodedException(409, AttributeCodes.EffectiveDateTaken, "A value of this attribute already starts on this date.");
        }

        foreach (var r in added)
            await audit.WriteAsync(new AuditEntry(r.EditKind == AttributeEditKinds.Correction ? AttributeEvents.Corrected : AttributeEvents.Changed, AttributeEntityTypes.Value, r.Id, null,
                new { subject_kind = SubjectAsset, subject_id = assetId, attribute_code = r.AttributeCode, value = JsonSerializer.Deserialize<string?>(r.Value), effective_from = r.EffectiveFrom,
                      edit_kind = r.EditKind, supersedes_id = r.SupersedesId }, reason), ct);
        return written;
    }

    /// <summary>The audit of a protected field change by a person (old, new, reason, actor kind, source), same transaction.</summary>
    public Task ChangedAsync(Guid assetId, Guid siteId, string field, object? oldValue, object? newValue, string reason, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(AssetPackClassEvents.ProtectedFieldChanged, AssetService.RecordType, assetId, new { field, value = oldValue },
            new { field, value = newValue, actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source ?? "user" }, reason, SiteId: siteId, FieldName: field), ct);
}
