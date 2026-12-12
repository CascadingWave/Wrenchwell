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
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 9 R2 effective-dated attributes of an asset (PEN-17 AC1 to AC6; Functional Spec Pack enablement R2 sections 2.4, 3.4; forks K516, K518).
/// The attribute definitions are tenant reference data a pack's switch-on materializes. Two edit kinds: changed (a new value from a date, no
/// recompute; one per subject, attribute and date) and correction (the value in force from a date was wrong: a reason of 10 or more characters,
/// it supersedes the chain head of that date once, and queues the attribute.recompute job that recomputes the calculation runs that used the
/// value). Protected attributes are set by a person only (D18, D30: never AI, an import or a service account). The asset's site decides
/// visibility (404 with the unknown-id body outside it); every write is audited in its unit of work. Values are strings with their declared
/// scale (D3).
/// </summary>
public sealed class AttributeValueService(AppDbContext db, AssetService assets, AssetAccess access, IActorContext actor, IAuditWriter audit, IClock clock, IPackSwitches packs,
    ClassPackRules classRules, IAssetStructureReader structure, Wrenchwell.Modules.Audit.Contracts.IRefusalAudit refusals) : IAttributeValues, IAttributeHistoryReader
{
    public const string SubjectAsset = "asset";
    private const int ReasonMin = 10;
    private const int ReasonMax = 1000;

    /// <summary>
    /// The Attributes tab list (PEN-17): one row per active attribute definition of the asset subject kind whose pack is effective for the
    /// asset's site (IPackSwitches: a site override wins over the organization switch; a definition without a pack is always listed), with the
    /// value in force on <paramref name="asOf"/> or null value and effectiveFrom while nothing is recorded. A pack switched off hides its
    /// definitions (the rows stay as reference data).
    /// </summary>
    public async Task<IReadOnlyList<AttributeListRow>> InForceAsync(Guid assetId, DateOnly? asOf, CancellationToken ct = default)
    {
        var (_, loc) = await assets.LoadAsync(assetId, ct);
        var on = asOf ?? await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var defs = await db.Set<AttributeDefinition>().AsNoTracking().Where(d => d.SubjectKind == SubjectAsset && d.Active).OrderBy(d => d.Code).ToListAsync(ct);
        // Run 9 R3-FIX X6: the packs of the definitions in one lookup
        var packOn = await packs.ActiveAsync([.. defs.Select(d => d.PackCode).OfType<string>().Distinct(StringComparer.Ordinal)], loc.SiteId, ct);

        var rows = await RowsAsync(SubjectAsset, assetId, null, ct);
        var heads = new List<(AttributeDefinition Def, AttributeValueHistory? Head)>();
        foreach (var d in defs)
        {
            if (d.PackCode is { } p && !packOn.Contains(p)) continue;
            heads.Add((d, Head(rows.Where(r => r.AttributeCode == d.Code).ToList(), on)));
        }

        var who = heads.Where(h => h.Head is not null).Select(h => h.Head!.RecordedBy).Distinct().ToList();
        var names = who.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Set<AppUser>().AsNoTracking().Where(u => who.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return [.. heads.Select(h => h.Head is { } r
            ? new AttributeListRow(r.Id, h.Def.Code, h.Def.Label, h.Def.ValueType, h.Def.Scale, h.Def.Protected, Text(r.Value), r.EffectiveFrom, r.EditKind, r.Reason,
                r.SupersedesId, r.RecomputeStatus, r.RecordedBy, names.GetValueOrDefault(r.RecordedBy), r.RecordedAt)
            : new AttributeListRow(null, h.Def.Code, h.Def.Label, h.Def.ValueType, h.Def.Scale, h.Def.Protected, null, null, null, null, null, null, null, null, null))];
    }

    public async Task<IReadOnlyList<AttributeValueView>> HistoryAsync(Guid assetId, string code, CancellationToken ct = default)
    {
        var (_, loc) = await assets.LoadAsync(assetId, ct);
        var d = await DefinitionAsync(code, loc.SiteId, ct);
        return [.. (await RowsAsync(SubjectAsset, assetId, d.Code, ct)).OrderBy(r => r.EffectiveFrom).ThenBy(r => r.RecordedAt).Select(r => View(r, d))];
    }

    public async Task<string?> ValueAtAsync(string subjectKind, Guid subjectId, string attributeCode, DateOnly asOf, CancellationToken ct = default) =>
        Head(await RowsAsync(subjectKind, subjectId, attributeCode, ct), asOf) is { } head ? Text(head.Value) : null;

    /// <summary>Run 14 R1 (F1308): the values in force on a date with their history rows (IAttributeHistoryReader); a code with no value is absent.</summary>
    public async Task<IReadOnlyDictionary<string, AttributeInForce>> InForceAsync(string subjectKind, Guid subjectId, IReadOnlyCollection<string> codes, DateOnly asOf,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var rows = await db.Set<AttributeValueHistory>().AsNoTracking()
            .Where(r => r.SubjectKind == subjectKind && r.SubjectId == subjectId && codes.Contains(r.AttributeCode)).ToListAsync(ct);
        var result = new Dictionary<string, AttributeInForce>(StringComparer.Ordinal);
        foreach (var g in rows.GroupBy(r => r.AttributeCode))
            if (Head([.. g], asOf) is { } h) result[g.Key] = new AttributeInForce(h.Id, h.AttributeCode, Text(h.Value), h.EffectiveFrom, h.EditKind);
        return result;
    }

    public async Task<AttributeValueView> SetAsync(Guid assetId, string code, SetAttributeValue req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (asset, loc) = await assets.LoadAsync(assetId, ct);
        var d = await DefinitionAsync(code, loc.SiteId, ct);
        // D18, D30: a protected attribute is set by a person only (checked before the verb, so a machine client always learns why)
        if (d.Protected && actor.ActorKind != ActorKind.User)
        {
            // Run 14 R1 (REF-08, RR2): the refusal is audited once in its own unit (key, AI, rule, sync and system actors alike); the code is unchanged
            await refusals.WriteAsync(new AuditEntry(AssetPackClassEvents.ProtectedFieldRefused, "asset", asset.Id, null,
                new { field = "attribute:" + d.Code, route = "POST /assets/{id}/attributes/{code}", actor_kind = actor.ActorKind.ToString(), source = actor.Source, code = AttributeCodes.ProtectedActor },
                SiteId: loc.SiteId), ct);
            throw new CodedException(403, AttributeCodes.ProtectedActor, AttributeCodes.ProtectedActorText);
        }

        await access.EnsureAsync(Areas.Assets, Actions.Edit, loc.SiteId, "You do not have permission to change assets at this site.", ct);
        ClassPackConfig? positiveCfg = null;
        // Run 13 R1 (FL3, FLT-13): the class rules of a pack class: person-only protected fields (refusal audited) and the class action verb
        if (ClassPackRules.Config(await structure.ClassAsync(asset.AssetClassId, ct)) is { } cfg)
        {
            if (cfg.Protects("attribute:" + d.Code)) await classRules.EnsurePersonAsync(asset.Id, ["attribute:" + d.Code], "POST /assets/{id}/attributes/{code}", ct, cfg);
            await classRules.EnsureProtectedVerbAsync(cfg, ["attribute:" + d.Code], loc.SiteId, ct); // Run 14 R1 (F1303)
            positiveCfg = cfg;
            if (cfg.IdentificationFields.Contains("attribute:" + d.Code) || cfg.OwnershipFields.Contains("attribute:" + d.Code))
                await classRules.EnsureVerbAsync(cfg.EditIdentificationVerb, loc.SiteId, ct);
        }

        var kind = req.EditKind?.Trim();
        if (kind is null || !AttributeEditKinds.All.Contains(kind)) throw new ValidationException("editKind", "Choose changed (a new value from a date) or correction (the value was wrong).");
        if (req.EffectiveFrom is not { } from) throw new ValidationException("effectiveFrom", "Give the date the value applies from.");
        var value = Check(d, req.Value);
        ClassPackRules.CheckPositive(positiveCfg, d, value); // Run 14 R1 (F1303, RR3)
        var reason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();
        if (reason is { Length: > ReasonMax }) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        var now = clock.UtcNow;
        var row = new AttributeValueHistory
        {
            Id = Ids.New(), SubjectKind = SubjectAsset, SubjectId = asset.Id, AttributeCode = d.Code, Value = JsonSerializer.Serialize(value), EffectiveFrom = from, EditKind = kind,
            Reason = reason, RecordedBy = actor.ActorId, RecordedAt = now, ActorKind = ActorKindOf(actor.ActorKind),
        };
        AttributeValueHistory? target = null;
        if (kind == AttributeEditKinds.Changed) await RefuseBackdatedChangeAsync(asset.Id, loc.SiteId, d.Code, from, now, ct);

        if (kind == AttributeEditKinds.Correction)
        {
            if (reason is null || reason.Length < ReasonMin) throw new CodedException(422, AttributeCodes.ReasonRequired, AttributeCodes.ReasonRequiredText);
            target = ChainHead(await RowsAsync(SubjectAsset, asset.Id, d.Code, ct), from)
                     ?? throw new ValidationException("effectiveFrom", "No value of this attribute starts on this date; record a changed value instead.");
            // K623: the person corrects the row they saw; if someone corrected it meanwhile, the head moved: refuse instead of chaining silently
            if (req.SupersedesId is { } seen && seen != target.Id)
                throw new CodedException(409, AttributeCodes.AlreadyCorrected, "This value was corrected by someone else just now. Reload and correct the latest value.");
            row.SupersedesId = target.Id;
            row.RecomputeStatus = AttributeRecomputeStates.Queued;
        }

        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" } pg)
        {
            db.Entry(row).State = EntityState.Detached;
            throw pg.ConstraintName == Run9RecordValues.AttributeSupersedesUnique
                ? new CodedException(409, AttributeCodes.AlreadyCorrected, "This value was corrected by someone else just now. Reload and correct the latest value.")
                : new CodedException(409, AttributeCodes.EffectiveDateTaken, $"{d.Code} already has a value from {from:yyyy-MM-dd}. Correct that value instead.");
        }

        // Run 14 R1 (REF-08-AC3): a person's change of a value the class protects is audited as a protected field change too (old, new, reason)
        if (positiveCfg?.Protects("attribute:" + d.Code) == true)
        {
            var before = target is not null ? Text(target.Value) : Head([.. (await RowsAsync(SubjectAsset, asset.Id, d.Code, ct)).Where(r => r.Id != row.Id)], from) is { } h ? Text(h.Value) : null;
            await classRules.ChangedAsync(asset.Id, loc.SiteId, "attribute:" + d.Code, before, value, reason ?? string.Empty, ct);
        }

        if (target is null)
        {
            await audit.WriteAsync(new AuditEntry(AttributeEvents.Changed, AttributeEntityTypes.Value, row.Id, null,
                new { subject_kind = SubjectAsset, subject_id = asset.Id, attribute_code = d.Code, value, effective_from = from, edit_kind = kind }, reason, SiteId: loc.SiteId), ct);
        }
        else
        {
            await audit.WriteAsync(new AuditEntry(AttributeEvents.Corrected, AttributeEntityTypes.Value, row.Id,
                new { value = Text(target.Value), history_id = target.Id },
                new { subject_kind = SubjectAsset, subject_id = asset.Id, attribute_code = d.Code, value, effective_from = from, edit_kind = kind, supersedes_id = target.Id },
                reason, SiteId: loc.SiteId), ct);
            // K518: the recompute is a queued background job (one per correction), run by the Worker's queued job loop
            db.Add(new BackgroundJobRecord
            {
                Id = Ids.New(), JobKind = Run9RecordValues.AttributeRecomputeJobKind, Status = "queued", QueuedAt = now, RelatedType = Run9RecordValues.RelatedAttribute, RelatedId = row.Id,
            });
            await db.SaveChangesAsync(ct);
        }

        return View(row, d);
    }

    /// <summary>R-FIX2 R2-5: the site-local date of <paramref name="now"/> in the site's zone in force then (its zone history, else its zone).</summary>
    private async Task<DateOnly> SiteTodayAsync(Guid siteId, DateTimeOffset now, CancellationToken ct)
    {
        var zone = await db.Set<SiteTimeZoneHistory>().AsNoTracking().Where(h => h.SiteId == siteId && h.EffectiveFrom <= now).OrderByDescending(h => h.EffectiveFrom)
                       .ThenByDescending(h => h.EditKind == ZoneCorrection).ThenByDescending(h => h.CreatedAt).ThenByDescending(h => h.Id).Select(h => h.TzId).FirstOrDefaultAsync(ct)
                   ?? await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleAsync(ct);
        var utc = now.ToUniversalTime();
        return await db.Database.SqlQuery<DateOnly>($"SELECT ({utc} AT TIME ZONE {zone})::date AS \"Value\"").SingleAsync(ct);
    }

    private const string ZoneCorrection = "correction"; // site_time_zone_history.edit_kind (M092)

    // ------------------------------------------------------------------------------------------------ pure rules

    /// <summary>
    /// The value in force on <paramref name="asOf"/>: the latest changed row on or before the date, then the head of its correction chain (a
    /// correction supersedes the row in force at its date; correcting a correction supersedes the correction). Null before the first row.
    /// </summary>
    public static AttributeValueHistory? Head(IReadOnlyList<AttributeValueHistory> rows, DateOnly asOf)
    {
        var changed = rows.Where(r => r.EditKind == AttributeEditKinds.Changed && r.EffectiveFrom <= asOf).OrderByDescending(r => r.EffectiveFrom).FirstOrDefault();
        return changed is null ? null : Follow(rows, changed);
    }

    /// <summary>The head of the correction chain of the changed row starting exactly on <paramref name="from"/> (the row a correction supersedes).</summary>
    public static AttributeValueHistory? ChainHead(IReadOnlyList<AttributeValueHistory> rows, DateOnly from)
    {
        var changed = rows.FirstOrDefault(r => r.EditKind == AttributeEditKinds.Changed && r.EffectiveFrom == from);
        return changed is null ? null : Follow(rows, changed);
    }

    private static AttributeValueHistory Follow(IReadOnlyList<AttributeValueHistory> rows, AttributeValueHistory start)
    {
        var head = start;
        for (var guard = 0; guard < rows.Count; guard++)
        {
            var next = rows.FirstOrDefault(r => r.SupersedesId == head.Id);
            if (next is null) break;
            head = next;
        }

        return head;
    }

    /// <summary>The value checked against its definition (422 value_invalid): decimal scale, integer, date, bool, choice; never empty.</summary>
    public static string Check(AttributeDefinition d, string? raw)
    {
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value)) throw new CodedException(422, AttributeCodes.ValueInvalid, $"Give a value for {d.Code}.");
        switch (d.ValueType)
        {
            case "decimal":
                if (!decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _))
                    throw new CodedException(422, AttributeCodes.ValueInvalid, $"{d.Code} is not a number.");
                var dot = value.IndexOf('.', StringComparison.Ordinal);
                if (d.Scale is { } scale && (dot < 0 ? 0 : value.Length - dot - 1) > scale)
                    throw new CodedException(422, AttributeCodes.ValueInvalid, $"{d.Code} allows {scale} decimal places");
                break;
            case "integer":
                if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)) throw new CodedException(422, AttributeCodes.ValueInvalid, $"{d.Code} is not a whole number.");
                break;
            case "date":
                if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    throw new CodedException(422, AttributeCodes.ValueInvalid, $"{d.Code} is not a date (yyyy-MM-dd).");
                break;
            case "bool":
                if (value is not ("true" or "false")) throw new CodedException(422, AttributeCodes.ValueInvalid, $"{d.Code} is true or false.");
                break;
            case "choice":
                var choices = d.Choices is { } c && JsonNode.Parse(c) is JsonArray a ? a.Select(x => x?.GetValue<string>()).ToList() : [];
                if (!choices.Contains(value)) throw new CodedException(422, AttributeCodes.ValueInvalid, $"{d.Code} is not one of the choices.");
                break;
            default:
                if (value.Length > 1000) throw new CodedException(422, AttributeCodes.ValueInvalid, $"{d.Code} allows at most 1000 characters.");
                break;
        }

        return value;
    }

    // ------------------------------------------------------------------------------------------------ support

    /// <summary>The active definition; Run 9 R3-FIX X4: a definition whose pack is off at the asset's site answers as an unknown code (as the list hides it).</summary>
    /// <summary>
    /// R-FIX2 R2-5 (conservative): a changed value dated before the site-local today would rewrite values already in force or already used by a
    /// calculation run without a reason or a recompute: refused on effectiveFrom, pointing to the correction edit kind (a first-value backfill
    /// stays allowed). Run 13 R5 FX13-3 A2: the one rule of the single route and the attribute batch.
    /// </summary>
    private async Task RefuseBackdatedChangeAsync(Guid assetId, Guid siteId, string code, DateOnly from, DateTimeOffset now, CancellationToken ct)
    {
        if (from >= await SiteTodayAsync(siteId, now, ct)) return;
        // R-FIX2 R2-5 (conservative): a changed value dated before the site-local today would rewrite values already in force or already used by
        // a calculation run without a reason or a recompute: refused, pointing to the correction edit kind (a first-value backfill stays allowed)
        var later = await db.Set<AttributeValueHistory>().AsNoTracking()
            .AnyAsync(h => h.SubjectKind == SubjectAsset && h.SubjectId == assetId && h.AttributeCode == code && h.EffectiveFrom >= from, ct);
        var subjectText = assetId.ToString("D");
        var codeText = "\"" + code + "\"";
        // Run 9 R3-FIX Y4: only a run that read this attribute as of a date on or after the new effective date blocks it (the sources as jsonb)
        // Run 9 R3-FIX2 R3d-4: a stored source whose asOf is not a yyyy-mm-dd date (or sources that are not an object) is skipped, never a
        // cast error (500): the cast sits behind a CASE (the planner may order WHERE terms freely), and only an object is expanded
        var used = !later && await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM app.calc_run r
            CROSS JOIN LATERAL jsonb_each(CASE WHEN jsonb_typeof(r.input_sources) = 'object' THEN r.input_sources ELSE jsonb_build_object() END) e
            WHERE r.input_sources IS NOT NULL AND position({subjectText} in r.input_sources::text) > 0 AND position({codeText} in r.input_sources::text) > 0
            AND e.value ->> 'kind' = 'attribute' AND e.value ->> 'subjectId' = {subjectText} AND e.value ->> 'attributeCode' = {code}
            AND CASE WHEN (e.value ->> 'asOf') ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]$' AND pg_input_is_valid(e.value ->> 'asOf', 'date')
                     THEN (e.value ->> 'asOf')::date ELSE NULL END >= {from}) AS "Value"
            """).SingleAsync(ct);
        if (later || used)
        {
            throw new ValidationException("effectiveFrom",
                "A changed value dated in the past would rewrite values already recorded or used. Use the correction edit kind, with a reason, to fix a past value.");
        }
    }

    /// <summary>
    /// Run 13 R5 FX13-3 A1, A2 (Developer rulings): the checks the attribute batch (VehicleAttributeBatch) shares with the single route: each
    /// definition is active (and its pack on at the site); a protected definition is written by a person only (403 attribute_protected_actor,
    /// whatever the class); a changed value dated in the past with a later row (or a calculation that used it) is refused on effectiveFrom.
    /// </summary>
    public async Task EnsureBatchAsync(Guid assetId, Guid siteId, IReadOnlyCollection<string> codes, string kind, DateOnly from, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var defs = new List<AttributeDefinition>();
        foreach (var code in codes) defs.Add(await DefinitionAsync(code, siteId, ct));
        if (defs.Any(d => d.Protected) && actor.ActorKind != ActorKind.User) throw new CodedException(403, AttributeCodes.ProtectedActor, AttributeCodes.ProtectedActorText);
        if (kind != AttributeEditKinds.Changed) return;
        var now = clock.UtcNow;
        foreach (var d in defs) await RefuseBackdatedChangeAsync(assetId, siteId, d.Code, from, now, ct);
    }

    private async Task<AttributeDefinition> DefinitionAsync(string code, Guid siteId, CancellationToken ct)
    {
        var d = await db.Set<AttributeDefinition>().AsNoTracking().SingleOrDefaultAsync(d => d.SubjectKind == SubjectAsset && d.Code == code && d.Active, ct)
                ?? throw new NotFoundException("Attribute");
        if (d.PackCode is { } pack && !await packs.IsActiveAsync(pack, siteId, ct)) throw new NotFoundException("Attribute");
        return d;
    }

    private async Task<List<AttributeValueHistory>> RowsAsync(string subjectKind, Guid subjectId, string? code, CancellationToken ct)
    {
        var q = db.Set<AttributeValueHistory>().AsNoTracking().Where(r => r.SubjectKind == subjectKind && r.SubjectId == subjectId);
        if (code is not null) q = q.Where(r => r.AttributeCode == code);
        return await q.ToListAsync(ct);
    }

    private static AttributeValueView View(AttributeValueHistory r, AttributeDefinition d) =>
        new(r.Id, r.AttributeCode, d.Label, Text(r.Value), r.EffectiveFrom, r.EditKind, r.Reason, r.SupersedesId, r.RecomputeStatus, r.RecordedBy, r.RecordedAt, d.ValueType);

    private static string? Text(string json) => JsonSerializer.Deserialize<string?>(json);

    private static string ActorKindOf(ActorKind kind) => kind switch
    {
        ActorKind.User => "human",
        ActorKind.Rule => "rule",
        ActorKind.ServiceAccount => "sync",
        _ => "system",
    };
}

/// <summary>The recompute states of app.attribute_value_history (M092).</summary>
public static class AttributeRecomputeStates
{
    public const string Queued = "queued";
    public const string Done = "done";
    public const string Failed = "failed";
}

/// <summary>The entity types attribute values are audited under.</summary>
public static class AttributeEntityTypes
{
    public const string Value = "attribute_value_history";
}
