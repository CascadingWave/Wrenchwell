using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 9 R2 generic pack records (PEN-13 amendment AC6 to AC12, AM-21; Functional Spec Pack enablement R2 sections 3.1, 4, 5; forks K511, K517,
/// K520, K525). A record of a registered pack type at a site: created in the type's first status, edited while not closed (row version),
/// moved through the type's statuses, closed (closed_at, sealed_regulated copied from the catalog through <see cref="IRecordSeal"/>, retention
/// stamped), signed at the level in force (<see cref="IRecordTypeSignatureLevel"/>, the one signing service's ceremony), corrected by dated
/// addenda once closed, and reopened only when the type is not regulated. Every transition writes its records.* event in the same unit of
/// work; a refused change writes nothing. Site scope and the pack switch decide visibility (404 with the unknown-id body otherwise).
/// </summary>
public sealed class PackRecordService(
    AppDbContext db, IAuditWriter audit, IClock clock, PackRecordAccess access, PackTypeCatalog catalog, IRecordSeal seal, IRecordTypeSignatureLevel levels,
    ISigningCeremony ceremony, IRetentionStamper stamper, ISiteSchedule siteSchedule, StatusClearance clearance, IRecordVisibility visibility,
    Wrenchwell.Modules.Identity.Contracts.IQualificationScopeRevisionPort scopeRevisions, IEnumerable<IPackRecordLifecycle> lifecycle, RecordsSideEffects side,
    RegulatedActorGate gate, IEnumerable<IPackRecordTypeRules> typeRules, IEnumerable<IEligibleInspectorsRead> inspectorReads, PackRecordPrivacy privacy,
    PackWhenFollowUps followUps, IServiceProvider services, Part11SignerChecks part11Checks) : IPackRecordAddenda
{
    public const string Entity = "Pack record";

    /// <summary>Run 14 R6: the regulated actor gate, shared with the entry service (its sealed refusal row).</summary>
    internal RegulatedActorGate Gate => gate;

    private const string ActionReopen = "reopen";

    /// <summary>Run 14 R6: the one certification stamper (Identity), resolved when a layout has a stamp field.</summary>
    private Wrenchwell.Modules.Identity.Contracts.ICertificationStamper Stamper =>
        (Wrenchwell.Modules.Identity.Contracts.ICertificationStamper?)services.GetService(typeof(Wrenchwell.Modules.Identity.Contracts.ICertificationStamper))
        ?? throw new InvalidOperationException("ICertificationStamper is not registered.");
    private const int ReasonMin = 3;
    private const int ReasonMax = 1000;
    private const int ListMax = 500;

    // ------------------------------------------------------------------------------------------------ types

    /// <summary>
    /// The pack record types on for the caller (the organization switch or one of the caller's view sites), with statuses, fields and level now.
    /// Run 9 Gate 4 V1: a type hidden from the caller is left out and its hidden fields are absent (PEN-32); an external read account lists only
    /// its record types (none once ended or expired); a sign-only account lists only the types of the records with a slot assigned to it.
    /// </summary>
    public async Task<IReadOnlyList<PackRecordTypeView>> TypesAsync(CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        var all = sites ?? (IReadOnlySet<Guid>)(await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct)).ToHashSet();
        var today = await OrgTodayAsync(ct);
        var hiddenTypes = await visibility.HiddenTypesAsync(ct);
        var scope = await ExternalTypeScopeAsync(ct);
        var result = new List<PackRecordTypeView>();
        foreach (var t in await catalog.OnAsync(all, ct))
        {
            if (hiddenTypes.Contains(t.Code) || (scope is not null && !scope.Contains(t.Id))) continue;
            var shape = PackRecordFields.Shape(t);
            var hiddenFields = await visibility.HiddenFieldsAsync(t.Code, ct);
            // Run 12 R1f (F629, LV1): the layout in force on the organization's business date (null for a type without layouts)
            var layout = await privacy.WithListValuesAsync(PackLayoutJson.WithoutRulesOf( // Run 12 R6 screens (F1006): a list field carries its values
                PackRecordFields.LayoutView(t, LayoutVersionResolver.InForce(PackRecordFields.LayoutVersions(t), today), hiddenFields), hiddenTypes), ct);
            result.Add(new PackRecordTypeView(t.Id, t.Code, t.Name, t.PackCode!, t.Regulated, await levels.LevelAsync(t.Id, today, ct), shape.Statuses,
                [.. shape.Fields.Where(f => !hiddenFields.Contains(f.Code))], layout));
        }

        return result;
    }

    /// <summary>
    /// Run 9 Gate 4 V1: the record type ids an external account may know of (external read: its record types while active; sign-only: the types
    /// of the records with a slot assigned to it while active); null for staff.
    /// </summary>
    internal async Task<IReadOnlySet<Guid>?> ExternalTypeScopeAsync(CancellationToken ct)
    {
        if (await access.ExternalReadAccountAsync(ct) is { } external)
        {
            if (external.Status != R3Values.AccountActive || external.ExpiresAt <= clock.UtcNow) return new HashSet<Guid>();
            var codes = external.RecordTypeCodes ?? [];
            return (await db.Set<RecordType>().AsNoTracking().Where(t => codes.Contains(t.Code)).Select(t => t.Id).ToListAsync(ct)).ToHashSet();
        }

        if (await access.SignOnlyAsync(ct))
        {
            if (!await access.SignOnlyActiveAsync(clock.UtcNow, ct)) return new HashSet<Guid>();
            var me = access.ActorId;
            return (await (from a in db.Set<RecordSlotAssignment>().AsNoTracking()
                           join r in db.Set<PackRecord>().AsNoTracking() on a.PackRecordId equals r.Id
                           where a.AssignedUserId == me && a.WithdrawnAt == null
                           select r.RecordTypeId).Distinct().ToListAsync(ct)).ToHashSet();
        }

        return null;
    }

    // ------------------------------------------------------------------------------------------------ create, edit, status

    private const string PrefillSerialNumber = "asset.serial_number";

    /// <summary>
    /// The create of a pack record. Run 12 R6 cluster G (F881): <paramref name="internalCopy"/> is true only for the internal procedure-copy
    /// create (<see cref="CreateCopyAsync"/>, from <see cref="ProcedureHeaders.CopyAsync"/>): a new revision's header copies the approved one's
    /// fields, protected attributes included, so the requires_verb check of a create is not run again. Internal to this assembly and not
    /// reachable from any route (the route body <see cref="CreatePackRecord"/> carries no copy member; the route calls the public overload).
    /// </summary>
    internal async Task<PackRecordView> CreateAsync(CreatePackRecord req, bool internalCopy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        await RegulatedActorCreateAsync(req, ct);
        var made = await CreateCoreAsync(req, internalCopy, internalCreate: false, ct);
        var view = await MaskAsync(await ViewAsync(made.Row, made.Type, ct), made.Type, ct); // Run 9 R4-FIX2 R4-1: masked as every read (PEN-32-AC3)
        if (made.StampWarnings is not null) view = view with { StampWarnings = made.StampWarnings }; // Run 14 R6 (spec 2.6, 6)
        return made.SnapshotGaps is null ? view : view with { SnapshotGaps = made.SnapshotGaps };
    }

    /// <summary>
    /// Run 13 R2 (FL8, contract 7; FLT-23, FLT-34): the internal create of a pack record by a person who holds no pack_records.create at the site
    /// (a driver acting through checklists.execute, a request reviewer converting a request). The caller has already decided its own permission at
    /// the site; everything else (the pack switched on at the site, the person-only gate, the layout in force, the fields, the occurrence, the
    /// snapshot, the meter readings and the audit) is the public create's. Its callers are FleetDriverService and, since Run 14 R4 (F1443, RS),
    /// KeyedPackRecords, whose callers (the refrigerant exceedance flows) decide the person's refrigerant verb at the site first (structural scan V4).
    /// </summary>
    /// <remarks>Run 13 R5 (FLT-60): <paramref name="prepare"/> sets server-decided columns of the new row before its insert (the offline verdict).</remarks>
    internal async Task<PackCreated> CreateInternalAsync(CreatePackRecord req, CancellationToken ct, Action<PackRecord>? prepare = null)
    {
        ArgumentNullException.ThrowIfNull(req);
        await RegulatedActorCreateAsync(req, ct);
        return await CreateCoreAsync(req, internalCopy: false, internalCreate: true, ct, prepare);
    }

    /// <summary>Run 12 R1c (S27, F502, F522, F588): a person only, decided on the type before anything else is looked up.</summary>
    private async Task RegulatedActorCreateAsync(CreatePackRecord req, CancellationToken ct)
    {
        if (await gate.RegulatedActorTypeAsync(req.RecordTypeCode, req.SiteId, ct) == RegulatedActorGate.Outcome.Run9SourceRefused) throw NotPerson();
        if (!access.IsPerson && await ServiceAccountMayCreateAsync(req, ct)) return;
        if (!access.IsPerson && await ImportMayCreateAsync(req, ct)) return;
        access.EnsurePerson();
    }

    /// <summary>
    /// Run 15 R8 (FDA-53, PD29; spec Pack D R8 3.4, 4.5): a PERSON committing an import (source import_batch) may create a record of a NOT regulated
    /// type whose layout in force opts in (create_by_import true): the outside and imported history types. A regulated type is never created by an
    /// import (the person-only refusal as built). Layout data; no type is named here.
    /// </summary>
    private async Task<bool> ImportMayCreateAsync(CreatePackRecord req, CancellationToken ct)
    {
        if (access.Kind != ActorKind.User || access.Source != ImportSource || req.SiteId is not { } siteId || string.IsNullOrWhiteSpace(req.RecordTypeCode)) return false;
        RecordType type;
        try
        {
            type = await catalog.ByCodeAsync(req.RecordTypeCode, siteId, ct);
        }
        catch (NotFoundException)
        {
            return false;
        }

        if (type.Regulated) return false;
        var layout = PackLayout.Of(type, await LayoutInForceAsync(type, siteId, ct));
        return layout?.Json["create_by_import"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    }

    /// <summary>Run 15 R8: the request source of an import run (ImportService sets it for the rows it applies).</summary>
    private const string ImportSource = "import_batch";

    /// <summary>
    /// Run 14 R5 (RR19, spec 2.4 ald_alert, 3.3): a service account (an API key, source api) may create a record of a NOT regulated type whose layout
    /// in force opts in (create_by_service_account true); its actor kind is audited on the created row. Every other non-person is refused as built.
    /// </summary>
    private async Task<bool> ServiceAccountMayCreateAsync(CreatePackRecord req, CancellationToken ct)
    {
        if (access.Kind != ActorKind.ServiceAccount || req.SiteId is not { } siteId || string.IsNullOrWhiteSpace(req.RecordTypeCode)) return false;
        RecordType type;
        try
        {
            type = await catalog.ByCodeAsync(req.RecordTypeCode, siteId, ct);
        }
        catch (NotFoundException)
        {
            return false;
        }

        if (type.Regulated) return false;
        var layout = PackLayout.Of(type, await LayoutInForceAsync(type, siteId, ct));
        return layout?.Json["create_by_service_account"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    }

    private async Task<PackCreated> CreateCoreAsync(CreatePackRecord req, bool internalCopy, bool internalCreate, CancellationToken ct, Action<PackRecord>? prepare = null)
    {
        if (req.SiteId is not { } siteId) throw new ValidationException("siteId", "Choose the site of the record.");
        // K517 / RS isolation: an unknown code, a pack switched off at the site and a site outside the caller's create sites answer alike
        var type = await catalog.ByCodeAsync(req.RecordTypeCode, siteId, ct);
        if (!await db.Set<Site>().AnyAsync(s => s.Id == siteId, ct) || (!internalCreate && !await access.HasAsync(Actions.Create, siteId, ct)))
            throw new NotFoundException(PackTypeCatalog.TypeEntity);
        // Run 13 Gate 4 (CS13-15, ruling F1293): a type a module creates through its own route (registered with its intake handler: the
        // driver routes, with their hold, occurrence and coupling rules and the driver bound to the actor) is never created by the generic
        // POST /pack-records: 422 on recordTypeCode naming the route. Decided on the registration, never on a type code. Code review round 2
        // (CR2-5): read from the PackRecordIntakeRoutes singleton (type code to route), so no handler and none of its dependencies is built here
        if (!internalCreate && !internalCopy
            && ((PackRecordIntakeRoutes?)services.GetService(typeof(PackRecordIntakeRoutes)) ?? throw new InvalidOperationException("PackRecordIntakeRoutes is not registered."))
                .RouteOf(type.Code) is { } ownRoute)
        {
            throw new CodedException(422, PackRecordCodes.FieldsInvalid, $"A {type.Name} is created through its own route ({ownRoute}), not the generic record create.",
                new Dictionary<string, object?> { ["field"] = "recordTypeCode", ["errors"] = new Dictionary<string, string[]> { ["recordTypeCode"] = [$"Create it through {ownRoute}."] } });
        }

        // Run 12 R1b (S5d, spec 2.3.5, SAF-14 AC1): the record is made under the layout in force on the site's local date and keeps it
        var layoutVersion = await LayoutInForceAsync(type, siteId, ct);
        var layout = PackLayout.Of(type, layoutVersion);
        // Run 12 R1c (S22, SAF-24 AC4): a type restricted to role templates is created only by a holder of one of them at the site
        if (!internalCreate) await EnsureTemplateAsync(layout, siteId, ct);
        var shape = PackRecordFields.Shape(type, layoutVersion);
        if (shape.Statuses.Count == 0) throw new CodedException(422, PackRecordCodes.StatusInvalid, "This record type has no statuses.");
        var title = req.Title?.Trim();
        // Run 12 R6 (SAF-07 design): a layout's title_default names a record created without a title (data, never a type in code)
        if (string.IsNullOrEmpty(title) && (string?)layout?.Json["title_default"] is { Length: > 0 } titleDefault) title = titleDefault.Trim();
        if (string.IsNullOrEmpty(title)) throw new ValidationException("title", "Give the record a title.");
        if (title.Length > 200) throw new ValidationException("title", "Keep the title to 200 characters.");
        // Run 13 Gate 4 (CS13-13; Tier 1 candidate): the vehicle a layout's sets_out_of_service names is the record's asset, the one value every
        // clearance gate reads: sent without assetId the record takes it from that field; a different asset is refused 422 (layout data, no code)
        if (FleetR4LayoutRules.OrderAssetField(layout) is { } orderField)
        {
            var named = req.Fields?.GetValueOrDefault(orderField) is { ValueKind: JsonValueKind.String } nv && Guid.TryParse(nv.GetString(), out var g) ? g : (Guid?)null;
            if (req.AssetId is null && named is { } fromField) req = req with { AssetId = fromField };
            else if (named is { } other && other != req.AssetId) throw new ValidationException(orderField, "The vehicle must be the record's asset.");
        }

        if (req.AssetId is { } assetId && await SiteOfAssetAsync(assetId, ct) != siteId) throw new ValidationException("assetId", "Choose an asset of this site.");
        if (req.LocationNodeId is { } loc && await SiteOfLocationAsync(loc, ct) != siteId) throw new ValidationException("locationNodeId", "Choose a location of this site.");
        // Run 9 R4-FIX2 R4-1 (R9-F15, PEN-32-AC3): the edit rule at create too: a field hidden from the creator is written like an unknown one (422)
        await RefuseHiddenAsync(type, req.Fields?.Keys ?? [], ct);
        PackRecordPrivacy.CheckDetailOnlyCaps(type, layoutVersion, req.Fields); // Run 12 R6 (SAF-11 AC2): the detail_only cap wording, before the generic merge
        var fields = PackRecordFields.Merge(shape, new Dictionary<string, string?>(), req.Fields);
        // Run 14 R5 (spec 2.4, 5): the layout-level verb at the site (the internal procedure copy keeps the approved create), then the record type's
        // hooks: system fields the module derives (before the list, occurrence and snapshot checks read them) and the write-once source_ref
        if (!internalCopy) await EnsureLayoutVerbAsync(layout, siteId, ct);
        string? sourceRef = null;
        var r5Hooks = R5Hooks(type.Code);
        if (r5Hooks.Count > 0)
        {
            var hookContext = new PackRecordHookContext(null, type.Code, siteId, req.AssetId, fields, layoutVersion ?? 0, access.ActorId, access.Kind, await ZoneAsync(siteId, ct),
                clock.UtcNow) { LocationNodeId = req.LocationNodeId }; // Run 13b R1 (HCF-12): the location a hook may key on
            foreach (var hook in r5Hooks) sourceRef = await hook.PrepareCreateAsync(hookContext, fields, ct) ?? sourceRef;
        }

        await privacy.CheckListValuesAsync(type, layoutVersion, fields, null, ct); // Run 12 R6 (S33, SAF-11 AC2): list fields take active values only
        // Run 13 R2 (FL9, F1215, FLT-26): the layout's occurrence: the occurred-at (the field, else now), the future tolerance, the late flag and reason
        var now = clock.UtcNow;
        var occurrence = await OccurrenceAsync(layout, type, siteId, fields, now, ct);
        // Run 12 R4 (SAF-59-AC1): a field the layout prefills from the record's asset (its serial number) takes that value when none is sent.
        // Run 13 R1 (FL4, FLT-16): generalised to the closed source list, each copied as of the record's occurred-at; gaps reported
        PackRecordSnapshots.Result? snapshot = null;
        var asOf = PackRecordSnapshots.AsOf(layout, fields, now);
        if (layout is not null && req.AssetId is { } prefillAsset)
            snapshot = await new PackRecordSnapshots(db).FillAsync(layout, prefillAsset, siteId, fields, asOf, ct);
        // Run 14 R6 (REF-60, REF-63; spec 2.6): the certification stamp, computed once here from the one stamper (a performer or supervisor unknown
        // to the organization is the unknown 404, before the reference check); never sent by the client; saved even with flags (D6)
        PackRecordStamps.RefuseSent(layout, req.Fields?.Keys);
        var stamp = await PackRecordStamps.StampAsync(Stamper, layout, type.Code, siteId,
            req.AssetId, fields, access.ActorId, now, ct);
        if (stamp is not null) PackRecordStamps.Write(layout!, stamp, fields);

        // Run 12 R1c (S5a): references of the organization; distinct people; R3b verbs of named people. Run 12 R6 cluster G (F881): a create
        // is checked against an empty "before", so a requires_verb field sent non-empty needs its verb; the internal copy keeps the approved values
        await CheckLayoutValuesAsync(shape, layout, fields, ct, siteId, internalCopy ? null : new Dictionary<string, string?>());
        foreach (var rules in typeRules) await rules.PrepareAsync(new PackRecordRuleContext(type, siteId, null, null), fields, ct); // Run 12 R3 (SAF-27, SAF-28, SAF-30)

        var row = new PackRecord
        {
            Id = Ids.New(), RecordTypeId = type.Id, SiteId = siteId, AssetId = req.AssetId, LocationNodeId = req.LocationNodeId, Title = title, Status = shape.FirstStatus,
            Fields = PackRecordFields.Write(fields), RecordVersion = 1, LayoutVersion = layoutVersion,
            OccurredAt = occurrence?.OccurredAt, LateEntry = occurrence?.Late ?? false, LateReason = occurrence?.LateReason, // Run 13 R2 (M215): written once
        };
        if (sourceRef is not null) row.SourceRef = sourceRef; // Run 14 R5: written at insert only (M236 tg_immutable_source_ref)
        prepare?.Invoke(row);
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (sourceRef is not null && e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            db.Entry(row).State = EntityState.Detached;
            throw new CodedException(409, PackRecordR5Codes.SourceRefExists, "A record for this source already exists.", new Dictionary<string, object?> { ["source_ref"] = sourceRef });
        }
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.Created, PackRecordEntityTypes.Record, row.Id, null,
            new
            {
                record_type = type.Code, site_id = siteId, asset_id = req.AssetId, location_node_id = req.LocationNodeId, title, status = row.Status, fields, record_version = 1,
                layout_version = layoutVersion, snapshot = snapshot?.Audit, occurred_at = row.OccurredAt, late_entry = row.LateEntry,
                stamp = PackRecordStamps.Audit(stamp), // Run 14 R6 (spec 4.2): performer_cert and supervisor_cert are in fields; the flags here
            },
            null, SiteId: siteId), ct);
        // Run 13 R1 (FL2, FLT-15 AC4): a field naming a class meter writes a reading (source_ref = the record id, time = the occurred-at), same transaction
        if (layout is not null && req.AssetId is { } meterAsset)
        {
            foreach (var (code, meterCode) in PackRecordSnapshots.MeterFields(layout))
            {
                if (fields.GetValueOrDefault(code) is not { Length: > 0 } raw) continue;
                if (!decimal.TryParse(raw, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var reading))
                    throw new ValidationException(code, "Enter the reading as a number.");
                await ((Wrenchwell.Modules.Assets.Contracts.IRecordMeterReadings)services.GetService(typeof(Wrenchwell.Modules.Assets.Contracts.IRecordMeterReadings))!)
                    .RecordAsync(meterAsset, meterCode, reading, asOf, row.Id, ct);
            }
        }
        foreach (var rules in typeRules) await rules.CreatedAsync(row, type, ct); // Run 12 R3 (SAF-28, SAF-29): the revision in force stamped, the roster seeded
        // Run 14 R5 (G1; spec 2.4 on_create): the module's created hook, then the layout's on_create effects, in this transaction
        if (r5Hooks.Count > 0)
        {
            var created = await HookContextAsync(row, type, ct);
            foreach (var hook in r5Hooks) await hook.CreatedAsync(created, ct);
        }

        if (layout?.Json[PackRecordEffects.OnCreate] is System.Text.Json.Nodes.JsonArray { Count: > 0 })
            await Effects.RunAsync(layout.Json, PackRecordEffects.OnCreate, await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == row.Id, ct), ct);
        await privacy.CreatedNoticeAsync(row, type, ct); // Run 12 R6 (SAF-11, SAF-65 AC2): the layout's created notice to the type's rule audience, no free text
        await followUps.EvaluateAsync(row.Id, ct); // Run 12 R6 (SAF-66 AC3, F544, D9): the layout's follow-ups at create
        return new PackCreated(row, type, layout, fields, now, snapshot?.Gaps, stamp is null ? null : PackRecordStamps.Warnings(stamp));
    }

    /// <summary>
    /// Run 13 R2 (FL9, F1215, FLT-26 AC1 to AC3, AC5): the occurrence of a record of a layout with an occurrence block, or null. The occurred-at is
    /// the field's value (else <paramref name="now"/>, written into the field); more than the future tolerance after now is refused 422 with the
    /// layout's code; entered more than the late margin after it (the site setting the layout names, else the layout's minutes) needs the reason
    /// field (422 with the layout's code); the late flag and the reason are then stamped. Validation refusals write no audit row.
    /// </summary>
    private async Task<PackOccurrenceResult?> OccurrenceAsync(PackLayout? layout, RecordType type, Guid siteId, Dictionary<string, string?> fields, DateTimeOffset now,
        CancellationToken ct)
    {
        if (layout?.Occurrence is not { } occ) return null;
        DateTimeOffset at;
        if (fields.GetValueOrDefault(occ.Field) is { Length: > 0 } raw)
        {
            if (!DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out at))
                throw new ValidationException(occ.Field, "Give the time the check was made.");
            at = at.ToUniversalTime();
        }
        else
        {
            at = now;
            fields[occ.Field] = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        }

        if (PackOccurrenceRule.IsFuture(at, now, occ.FutureToleranceMinutes))
            throw new CodedException(422, occ.FutureCode, "The time of the check is later than now. Give the time the check was made.",
                new Dictionary<string, object?> { ["field"] = occ.Field });
        int? margin = null;
        if (occ.MarginSetting is { } key && type.PackCode is { } pack) margin = (await PackSettingReads.NowAsync(db, pack, siteId, key, now, ct)).Int;
        margin ??= occ.LateMarginMinutes;
        if (margin is not { } minutes || !PackOccurrenceRule.IsLate(at, now, minutes)) return new PackOccurrenceResult(at, false, null);
        var reason = occ.ReasonField is { } rf ? Clean(fields.GetValueOrDefault(rf)) : null;
        if (reason is null)
            throw new CodedException(422, occ.LateReasonCode, "This report is entered late. Say why it is entered late.",
                new Dictionary<string, object?> { ["field"] = occ.ReasonField, ["lateMarginMinutes"] = minutes });
        if (reason.Length > Run13FleetR2Values.LateReasonMax) throw new ValidationException(occ.ReasonField!, $"Keep the reason to {Run13FleetR2Values.LateReasonMax} characters.");
        return new PackOccurrenceResult(at, true, reason);
    }

    private sealed record PackOccurrenceResult(DateTimeOffset OccurredAt, bool Late, string? LateReason);

    public Task<PackRecordView> CreateAsync(CreatePackRecord req, CancellationToken ct = default) => CreateAsync(req, internalCopy: false, ct);

    /// <summary>Run 12 R6 cluster G (F881): the internal procedure-copy create (see the internal <c>CreateAsync</c> overload).</summary>
    internal Task<PackRecordView> CreateCopyAsync(CreatePackRecord req, CancellationToken ct) => CreateAsync(req, internalCopy: true, ct);

    public async Task<PackRecordView> EditAsync(Guid id, EditPackRecord req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        // Run 12 R1c (S27, F522): a person only. Run 14 R6 (REF-65-AC3; F1430 = F1105): a non-person actor kind meets the guard first; a person
        // through a refused source (import, sync) meets visibility first (unseen = the unknown 404, no row)
        // Run 12 R1c (S27, F522): a person only, before anything else (the base order, F1463); Run 14 R6 (F1105 = F1430): a PERSON acting through a
        // refused source (import, sync) meets visibility first (the unknown 404 when they cannot see it); every non-person keeps the guard first
        var personViaRefusedSource = access.Kind == ActorKind.User && RegulatedActorGuard.IsRefusedSource(access.Source);
        if (!personViaRefusedSource) await RegulatedActorRecordAsync(id, RegulatedActorGate.ActionEdit, ct);
        var (row, type) = await VisibleAsync(id, track: true, ct);
        if (personViaRefusedSource) await RegulatedActorRecordAsync(id, RegulatedActorGate.ActionEdit, ct);
        access.EnsurePerson();
        await EnsureAsync(Actions.Edit, row.SiteId, ct);
        // Run 12 R1c (S5f, F501): a record locked by its final signature takes addenda only. Run 15 R4 (REC-50, RC8): the refused edit writes one
        // records.regulatedaction.refused row (action edit, code record_locked, the actor kind) in its own unit, one per attempt, for every locked record
        if (row.LockedAt is not null)
        {
            // Run 15 R7 (FDA-42-AC1, RC12; layout data sealed_edit_answer): a closed sealed regulated record of a layout that opts in answers its edit
            // with record_sealed_regulated and the addendum path (the established record_locked answer stays for every other layout)
            if (row.ClosedAt is not null && row.SealedRegulated && SealedEditAnswer(PackLayout.Of(type, row.LayoutVersion)))
            {
                await gate.SealedRefusalAsync(row, type.Code, RegulatedActorGate.ActionEdit, ct, PackRecordCodes.SealedRegulated);
                throw SealedRegulated(row.Id, PackRecordCodes.SealedText);
            }

            await gate.SealedRefusalAsync(row, type.Code, RegulatedActorGate.ActionEdit, ct, PackRecordR12Codes.RecordLocked);
            throw Locked();
        }

        if (row.ClosedAt is not null) throw new CodedException(409, PackRecordCodes.RecordSealed, PackRecordCodes.SealedText);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "Send the row version you edited.");
        if (rv != row.RowVersion) throw Changed(row.RowVersion); // Run 12 R1d (SAF-16-AC7): the 409 carries the current row version
        var shape = PackRecordFields.Shape(type, row.LayoutVersion); // Run 12 R1b: an edit is checked against the record's own layout (SAF-14 AC1)
        await RefuseHiddenAsync(type, req.Fields?.Keys ?? [], ct); // Run 9 R4 (PEN-32-AC3): a hidden field is written like an unknown one
        var before = PackRecordFields.Read(row.Fields);
        PackRecordPrivacy.CheckDetailOnlyCaps(type, row.LayoutVersion, req.Fields); // Run 12 R6 (SAF-11 AC2)
        var after = PackRecordFields.Merge(shape, before, req.Fields);
        // Run 12 Gate 4 (CSE-7, Developer ruling F1067): once a slot is signed the answers are frozen (except the layout's post-sign fields);
        // the row is locked so a slot signature at the same moment is decided before or after this edit, never beside it
        var changedFields = after.Where(f => before.GetValueOrDefault(f.Key) != f.Value).Select(f => f.Key)
            .Concat(before.Keys.Where(k => !after.ContainsKey(k))).ToList();
        // Run 14 R6 (spec 2.6): a stamp field changed by an edit is refused stamp_derived (derived, never entered)
        if (changedFields.FirstOrDefault(PackRecordStamps.StampKindFields(PackLayout.Of(type, row.LayoutVersion)).Contains) is { } stampField) throw PackRecordStamps.Derived(stampField);
        // Run 13 R1 (FL4, FL31; FLT-16 AC2): a snapshot or immutable field never changes after create; an addendum corrects it
        if (changedFields.FirstOrDefault(PackRecordSnapshots.ImmutableFields(PackLayout.Of(type, row.LayoutVersion)).Contains) is { } frozen)
            throw new CodedException(422, "snapshot_field_immutable", $"The field {frozen} is a snapshot taken when the record was made; correct it with an addendum.");
        if (changedFields.Count > 0)
        {
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {row.Id} FOR UPDATE", ct);
            var afterSign = PackLayout.Of(type, row.LayoutVersion)?.AfterSignFields ?? new HashSet<string>(StringComparer.Ordinal);
            if (changedFields.Any(f => !afterSign.Contains(f))) await EnsureNotPartiallySignedAsync(row, type, RegulatedActorGate.ActionEdit, ct);
        }

        await privacy.CheckListValuesAsync(type, row.LayoutVersion, after, before, ct); // Run 12 R6 (S33): a held deactivated value stays valid
        await CheckLayoutValuesAsync(shape, PackLayout.Of(type, row.LayoutVersion), after, ct, row.SiteId, before); // Run 12 R1c (S5a); R3b
        foreach (var rules in typeRules) await rules.PrepareAsync(new PackRecordRuleContext(type, row.SiteId, row, before), after, ct); // Run 12 R3 (SAF-27, SAF-28)
        // Run 15 R7 (FDA-36; spec 3.4): the record type's module checks the edit (a coded refusal; it may not write audit rows here)
        if (R5Hooks(type.Code) is { Count: > 0 } editHooks)
        {
            var editContext = await HookContextAsync(row, type, ct);
            foreach (var hook in editHooks) await hook.PrepareEditAsync(editContext, before, after, ct);
        }

        row.Fields = PackRecordFields.Write(after);
        row.RecordVersion++;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Run 12 R1d (SAF-16-AC7): two saves at one row version: the loser's 409 carries the version that won
            var current = await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == row.Id).Select(r => (int?)r.RowVersion).SingleOrDefaultAsync(ct);
            throw Changed(current);
        }

        await audit.WriteAsync(new AuditEntry(PackRecordEvents.Updated, PackRecordEntityTypes.Record, row.Id,
            new { fields = before, record_version = row.RecordVersion - 1 }, new { fields = after, record_version = row.RecordVersion }, null, SiteId: row.SiteId), ct);
        // Run 9 R4 (PEN-29-AC2, D13): an edit raises the procedure's revision; the qualifications of earlier revisions are flagged in this transaction
        await scopeRevisions.RevisionRaisedAsync(Wrenchwell.Modules.Identity.Contracts.QualificationScopes.PackRecord, row.Id, row.RecordVersion, row.Title, ct);
        await privacy.AssignedNoticeAsync(row, type, before, after, ct); // Run 12 R6 (SAF-66, S26): the layout's assignment notice, no free text
        return await MaskAsync(await ViewAsync(row, type, ct), type, ct);
    }

    public async Task<PackRecordView> ChangeStatusAsync(Guid id, ChangePackRecordStatus req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        // Run 12 Gate 4 (CSE-33, Developer ruling F1064, the F880 order): the record is loaded under visibility FIRST (a record the caller cannot
        // see answers the unknown-id 404 with no refusal row, as an unknown id), then the person-only gate (S27) with exactly one refusal row.
        // Run 14 R6 (F1463): the base order restored (visibility first here, as F1064 set it). The F1430 = F1105 "guard first" order applies to the
        // edit and addendum paths, not to this one.
        // Run 14 R7 (FXR6-1, ruling F1469: behaviour kept as at 486e86c1, comment corrected): a non-person actor kind (AI, rule, job, service account)
        // whose record passes the visibility read, its id holding a grant at the record's site or not, then meets the person-only gate: 403
        // regulated_action_person_only with exactly one refusal row and no change (pinned by FXR6_1).
        var (row, type) = await VisibleAsync(id, track: true, ct);
        await RegulatedActorRecordAsync(id, RegulatedActorGate.ActionStatus, ct);
        access.EnsurePerson();
        await EnsureAsync(Actions.Edit, row.SiteId, ct);
        // Run 12 R5 (SAF-39-AC3, B-31): a closed regulated record is sealed; a move out of its closing status is the regulated reopen refusal
        if (row.ClosedAt is not null && row.SealedRegulated)
        {
            await gate.SealedRefusalAsync(row, type.Code, RegulatedActorGate.ActionStatus, ct, PackRecordCodes.SealedRegulated); // Run 14 R6 (REF-65-AC1; F1454): one refusal row per attempt, own unit
            throw SealedRegulated(row.Id, PackRecordCodes.SealedRegulatedText); // Run 15 R7 (FDA-42-AC1): with the addendum path
        }
        if (row.ClosedAt is not null) throw new CodedException(409, PackRecordCodes.RecordSealed, PackRecordCodes.SealedText);
        var shape = PackRecordFields.Shape(type);
        var to = shape.Status(req.ToStatus?.Trim() ?? string.Empty)
                 ?? throw new CodedException(422, PackRecordCodes.StatusInvalid, $"Choose a status of this record type: {string.Join(", ", shape.Statuses.Select(s => s.Code))}.");
        if (to.Code == row.Status) throw new CodedException(422, PackRecordCodes.StatusInvalid, "The record already has this status.");
        // Run 12 Gate 4 (CSE-9, S6): a procedure header reaches its closing (approved) status only through its revision's approval
        if (to.Closing && await IsProcedureHeaderTypeAsync(type, row.SiteId, ct)) throw ProcedureRoute();
        var layout = PackLayout.Of(type, row.LayoutVersion);
        // Run 12 R1c (S5f, F501): the closing status locked is reached only by the final signature, never by a status move
        if (layout is { LockOnSigning: true } && to.Code == (layout.LockedStatus ?? Run12SafetyValues.LockedStatus))
        {
            // Run 15 R7 (FDA-39-AC1): the fields the locked status requires are named first (required_for_status, layout data), so the person
            // learns what closing needs; the status itself is still reached only by the final signature
            FleetR4LayoutRules.EnsureFieldsForStatus(layout.Json, PackRecordFields.Read(row.Fields), to.Code);
            throw new CodedException(422, PackRecordCodes.StatusInvalid, "A record is locked by its final signature, not by a status change.");
        }
        // Run 13b R2 (HCF-24, spec R2 5): a status the layout names in module_statuses is moved only by its module's route (layout data)
        if (layout?.Json["module_statuses"] is JsonArray moduleStatuses && moduleStatuses.Any(x => (string?)x == to.Code))
            throw new CodedException(422, PackRecordCodes.StatusInvalid, "This status is set by the record's own route, not by a status change.");
        // Run 12 R1c (S22, SAF-24 AC3): a status marked requires_verb needs that pack_records verb at the record's own site
        if (layout?.RequiresVerb(to.Code) is { } verb) await EnsureAsync(verb, row.SiteId, ct);
        var reason = Clean(req.Reason);
        if (reason is { Length: > ReasonMax }) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        // Run 12 R5 (S39): a closing status waits for the layout's close requirements (close_requires, data): the parent row is locked so an
        // entry written at the same moment is decided before or after the close, never beside it; 409 close_requirements_open lists each open item
        if (to.Closing && layout?.CloseRequires is { Count: > 0 } closeRequires)
        {
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {row.Id} FOR UPDATE", ct);
            var open = await PackCloseFacts.OpenItemsAsync(db, row, type, layout, closeRequires, ct);
            if (open.Count > 0)
            {
                // Run 12 R5b (R5-D4): items and detail in words (layout code labels and messages); the codes they concern apart in codes
                throw new CodedException(409, PackRecordR12Codes.CloseRequirementsOpen, "This record cannot close yet: " + string.Join(" ", open.Select(i => Sentence(i.Text))),
                    new Dictionary<string, object?> { ["items"] = open.Select(i => i.Text).ToList(), ["codes"] = open.Select(i => i.Code).ToList() });
            }
        }

        // Run 13b R4 (HCF-38, spec 4.3): the layout's close_preconditions (data) are evaluated before the closing status: a failed item is 422
        // close_precondition_failed naming it, with ONE records.packrecord.close_refused row in its own unit, and nothing written
        if (to.Closing && layout?.Json["close_preconditions"] is JsonArray closePre && closePre.Count > 0)
        {
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {row.Id} FOR UPDATE", ct);
            if (await ClosePreconditions.FailedAsync(db, row, closePre, ct) is { } failed)
            {
                await side.AuditAsync(new AuditEntry(ClosePreconditions.RefusedEvent, PackRecordEntityTypes.Record, row.Id, null,
                    new { pack_record_id = row.Id, record_type = type.Code, to_status = to.Code, precondition = failed.Kind, field = failed.Field }, null), ct);
                throw new CodedException(422, ClosePreconditions.FailedCode, failed.Text,
                    new Dictionary<string, object?> { ["precondition"] = failed.Kind, ["field"] = failed.Field });
            }
        }

        // Run 13 R3 (FLT-41 AC3; layout data required_at "close"): a closing status needs every field the layout requires at close (422 fields_invalid)
        if (to.Closing && layout is not null)
        {
            var values = PackRecordFields.Read(row.Fields);
            var empty = (layout.Json["fields"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(f => (string?)f["required_at"] == "close" && (string?)f["code"] is { } c && string.IsNullOrWhiteSpace(values.GetValueOrDefault(c)))
                .Select(f => (string)f["code"]!).ToList();
            if (empty.Count > 0)
                throw new CodedException(422, PackRecordCodes.FieldsInvalid, "Fill in before closing: " + string.Join(", ", empty) + ".",
                    new Dictionary<string, object?> { ["fields"] = empty });
        }

        // Run 13 R4 (FLT-49-AC2): a field required_for_status this status is answered first (422 required_fields_missing)
        if (layout is not null) FleetR4LayoutRules.EnsureFieldsForStatus(layout.Json, PackRecordFields.Read(row.Fields), to.Code);
        // Run 9 R3 (PEN-28): a status with a clearance rule needs an effective certification (or an allowed override with a reason)
        var cleared = await clearance.CheckAsync(row, type, to.Code, Clean(req.ClearanceOverrideReason), ct);
        var old = row.Status;
        var now = clock.UtcNow;
        row.Status = to.Code;
        row.RecordVersion++;
        if (to.Closing)
        {
            row.ClosedAt = now;
            row.ClosedBy = access.ActorId;
            row.SealedRegulated = await seal.AddendaOnlyAsync(type.Id, ct);
        }

        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.StatusChanged, PackRecordEntityTypes.Record, row.Id, new { status = old },
            new { status = row.Status, record_version = row.RecordVersion }, reason, SiteId: row.SiteId), ct);
        if (cleared is { } overridden) await clearance.OverriddenAsync(row, type, old, overridden, ct);
        if (to.Closing)
        {
            await audit.WriteAsync(new AuditEntry(PackRecordEvents.Closed, PackRecordEntityTypes.Record, row.Id, new { status = old },
                new { status = row.Status, closed_at = now, sealed_regulated = row.SealedRegulated, record_version = row.RecordVersion }, reason, SiteId: row.SiteId), ct);
            await stamper.StampAsync(type.Code, row.Id, now, ct); // the type's trigger event (closed); an anchored policy waits for the daily pass
            foreach (var hook in lifecycle) await hook.ClosedAsync(row.Id, ct); // Run 9 R6 (PEN-42, PEN-47): derived validity, timed entry plans
        }

        await followUps.EvaluateAsync(row.Id, ct); // Run 12 R6 (SAF-66 AC3, F544, D9): the layout's follow-ups at a status change (idempotent)
        await FleetR4LayoutRules.CompleteReviewTasksAsync(db, services, type, row, to.Code, false, now, ct); // Run 13 R4 (FLT-49-AC2): the tasks this status completes
        return await MaskAsync(await ViewAsync(row, type, ct), type, ct); // Run 9 R4-FIX R4F-1: masked as every read (PEN-32-AC3)
    }

    private static string Sentence(string item) => item.EndsWith('.') ? item : item + ".";

    /// <summary>The gate action of a corrective work order raised from a pack record (S27, F920).</summary>
    public const string ActionCorrectiveWorkOrder = "corrective_work_order";

    /// <summary>
    /// Run 12 R6 (SAF-66 AC1, AC4, AC5; Developer ruling F920; D8): POST /pack-records/{id}/corrective-work-orders. A person only, decided FIRST
    /// (S27: 403 regulated_action_person_only with exactly one records.regulatedaction.refused row; no work order, no link). Then the record's
    /// detail rule (hidden, out of site, other organization or unknown: the unknown-id 404), pack_records.edit at the record's site, and in ONE
    /// unit of work a corrective work order through the Work module's <see cref="ICorrectiveWorkOrders"/> (type Corrective, source follow_up,
    /// Draft, due on dueOn; created as the person, so work_orders.create at the location's site is checked there) and the record's link (kind
    /// work_order, records.packlink.added). A failure of either rolls both back. Nothing of the record (no free text) is copied to the order.
    /// The location is the asset's, else the one sent, else the record's location, else its site.
    /// </summary>
    public async Task<CorrectiveWorkOrderView> CreateCorrectiveWorkOrderAsync(Guid recordId, CreateCorrectiveWorkOrder? body, CancellationToken ct = default)
    {
        await RegulatedActorRecordAsync(recordId, ActionCorrectiveWorkOrder, ct); // S27 / F920: a person only, before anything else
        var (row, type) = await VisibleAsync(recordId, track: false, ct);
        access.EnsurePerson();
        await EnsureAsync(Actions.Edit, row.SiteId, ct);
        // Run 12 R6 (Developer ruling F980, RS regulated record): a closed (sealed) record takes addenda only. The row is locked so a close at the
        // same moment is decided before or after this request, never beside it; a closed record answers 409 record_sealed with exactly one
        // refusal row (own unit) and no work order and no link
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {row.Id} FOR UPDATE", ct);
        if (await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == row.Id).Select(r => r.ClosedAt).SingleAsync(ct) is not null)
        {
            await gate.SealedRefusalAsync(row, type.Code, ActionCorrectiveWorkOrder, ct);
            throw new CodedException(409, PackRecordCodes.RecordSealed, PackRecordCodes.SealedText);
        }

        body ??= new CreateCorrectiveWorkOrder(null, null, null, null, null);
        Guid location;
        if (body.AssetId is { } assetId)
        {
            location = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => (Guid?)a.LocationId).SingleOrDefaultAsync(ct)
                       ?? throw new ValidationException("assetId", "Choose an asset of this site.");
            if (await SiteOfAssetAsync(assetId, ct) != row.SiteId) throw new ValidationException("assetId", "Choose an asset of this site.");
        }
        else if (body.LocationId is { } sent)
        {
            if (await SiteOfLocationAsync(sent, ct) != row.SiteId) throw new ValidationException("locationId", "Choose a location of this site.");
            location = sent;
        }
        else
        {
            location = row.LocationNodeId ?? row.SiteId; // a site is the profile of its root location node (same id)
        }

        var orders = (ICorrectiveWorkOrders?)services.GetService(typeof(ICorrectiveWorkOrders)) ?? throw new InvalidOperationException("ICorrectiveWorkOrders is not registered.");
        var order = await orders.CreateCorrectiveAsync(new CorrectiveWorkOrderRequest(body.Title, body.Description, body.PriorityId, location,
            body.AssetId is { } a ? [a] : [], body.DueOn), ct);
        // Run 13 R4 (FLT-48-AC1, AC4): a repair entry's own work order: the link names the entry (role entry_<seq>)
        string? role = null;
        if (body.EntryId is { } entryId)
        {
            var seq = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.Id == entryId && e.PackRecordId == row.Id).Select(e => (int?)e.Seq).SingleOrDefaultAsync(ct)
                      ?? throw new ValidationException("entryId", "Choose an entry of this record.");
            role = FleetR4LayoutRules.EntryRole(seq);
        }

        var link = await PackRecordLinkService.InsertAsync(db, audit, row, type.Code, Run12SafetyValues.LinkWorkOrder, order.Id, null, role, ct);
        await followUps.EvaluateAsync(row.Id, ct); // D9: a link add
        return new CorrectiveWorkOrderView(order.Id, order.Number, link.Id);
    }

    /// <summary>A closed record of a type that is not regulated goes back to its first open status (pack_records.administer, a reason).</summary>
    public async Task<PackRecordView> ReopenAsync(Guid id, ReopenPackRecord req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (row, type) = await VisibleAsync(id, track: true, ct);
        access.EnsurePerson();
        await EnsureAsync(Actions.Administer, row.SiteId, ct);
        // Run 14 R5 (H25, REF-49-AC5; F1445): a record locked by its final signature takes addenda only (409 record_locked for a holder of the verb);
        // a regulated sealed record keeps its established answer (record_sealed_regulated, SAF-32 AC2, SAF-07 AC2, S5f), checked below as before
        if (row.LockedAt is not null && !(row.SealedRegulated || await seal.AddendaOnlyAsync(type.Id, ct))) throw Locked();
        if (row.ClosedAt is null) throw new CodedException(409, PackRecordCodes.StatusInvalid, "Only a closed record can be reopened.");
        if (row.SealedRegulated || await seal.AddendaOnlyAsync(type.Id, ct))
        {
            await gate.SealedRefusalAsync(row, type.Code, ActionReopen, ct, PackRecordCodes.SealedRegulated); // Run 14 R6 (REF-65-AC1; F1454): one refusal row per attempt, own unit
            throw SealedRegulated(row.Id, PackRecordCodes.SealedRegulatedText); // Run 15 R7 (FDA-42-AC2): with the addendum path
        }
        var reason = Clean(req.Reason);
        if (reason is null || reason.Length < ReasonMin) throw new ValidationException("reason", "Say why the record is reopened.");
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        var old = row.Status;
        row.Status = PackRecordFields.Shape(type).FirstOpenStatus;
        row.ClosedAt = null;
        row.ClosedBy = null;
        row.RecordVersion++;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.Reopened, PackRecordEntityTypes.Record, row.Id, new { status = old },
            new { status = row.Status, record_version = row.RecordVersion }, reason, SiteId: row.SiteId), ct);
        return await MaskAsync(await ViewAsync(row, type, ct), type, ct); // Run 9 R4-FIX R4F-1: masked as every read (PEN-32-AC3)
    }

    // ------------------------------------------------------------------------------------------------ sign

    public async Task<PackSignatureView> SignAsync(Guid id, SignPackRecord req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        // Run 12 R1c (S27, F522, F588): a regulated Run 12 type refuses every non-person by name; a Run 9 regulated type keeps signature_human_only
        if (await gate.RegulatedActorRecordAsync(id, RegulatedActorGate.ActionSign, ct) == RegulatedActorGate.Outcome.Run9SourceRefused)
            throw new CodedException(403, SignatureCodes.HumanOnly, HumanSigner.Message);
        HumanSigner.Ensure(access.Kind); // Run 9 R3 (PEN-24): the one human-only guard of every signature writer
        var (row, type) = await VisibleAsync(id, track: false, ct);
        access.EnsurePerson();
        await EnsureAsync(Actions.Sign, row.SiteId, ct);
        // Run 12 Gate 4 (CSE-8, Developer ruling F1068): the record row is locked and re-read, so a concurrent edit is decided before or after
        // this signature, never beside it; the signature hashes and the lock seals the version read here
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {row.Id} FOR UPDATE", ct);
        row = await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == row.Id, ct);
        // Run 15 R6 (F1693): the signing's writes start here; a refusal raised after its audit rows (the lock's PM completion: 422
        // pm_performed_date_in_future) rolls them back to this mark before the required refusal row is written
        var marked = await side.MarkSigningAsync(ct);
        try
        {
            var view = await SignVisibleAsync(row, type, req, ct);
            await side.ReleaseSigningAsync(marked, ct);
            return view;
        }
        catch (CodedException ex) when (SigningRefusalAudit.IsAuditedRefusal(ex.Code)) /* OR22: one list for both signing sites */ /* Run 16 R4 (FX16-20): a lost race or a locked record is no refusal (409 kept, no row) */ // review R1-8: as the permit and certification sites
        {
            // Run 9 Gate 4 S4: a refusal of this signing after the caller is known is audited (records.signature.refused, ids and the code only) in
            // a unit of its own, as the slot signing does (a wrong factor or the throttle is audited by the ceremony itself)
            await side.AuditRefusalAfterRollbackAsync(new AuditEntry(RecordSigningEvents.Refused, PackRecordEntityTypes.Record, row.Id, null, // Run 15 R1 (F1620): required
                new
                {
                    pack_record_id = row.Id, record_type = type.Code, slot_no = (int?)null, code = ex.Code, route = "sign",
                    templates = ex.Extensions is { } y && y.TryGetValue("templates", out var tc) ? tc : null, // Run 14 R5 (REF-53-AC2)
                }, null, SiteId: row.SiteId), ct);
            throw;
        }
    }

    private async Task<PackSignatureView> SignVisibleAsync(PackRecord row, RecordType type, SignPackRecord req, CancellationToken ct)
    {
        // Run 9 Gate 4 S5 (latent guard): an external account (sign-only or read) signs only its assigned slot, never through the record's sign action
        if (await access.ExternalAsync(ct)) throw new CodedException(403, SignatureCodes.NotExpected, "An external account signs only the record slots it is assigned.");
        // Run 14 R5 (REF-57-AC1, RR20): the layout's verb and signing template are checked on this route too, before it points to the slot route
        var r5Layout = PackLayout.Of(type, row.LayoutVersion);
        await EnsureLayoutVerbAsync(r5Layout, row.SiteId, ct);
        await EnsureSigningTemplateAsync(r5Layout, row.SiteId, false, ct);
        // Run 9 R3 (PEN-20): a type with signature slots signs through POST /pack-records/{id}/signatures (slot, order, separation of duties)
        if (await db.Set<SignatureSlotRule>().AsNoTracking().AnyAsync(r => r.RecordTypeId == type.Id && r.EffectiveTo == null, ct))
            throw new CodedException(409, SignatureCodes.NotExpected, "This record type is signed by slot. Sign the slot that is open for you.");
        // Run 12 Gate 4 (CSE-9, S6): a procedure header is signed only by its revision's approval (the approver-differs check and the revision signature)
        if (await IsProcedureHeaderTypeAsync(type, row.SiteId, ct)) throw ProcedureRoute();
        // Run 12 Gate 4 (CSE-8, F1068): a recordVersion sent is the version the signer read; a record changed since is refused (optional)
        if (req.RecordVersion is { } seen && seen != row.RecordVersion)
            throw new CodedException(409, RecordSigningCodes.RecordVersionChanged, RecordSigningCodes.VersionChangedText);
        var meaning = Clean(req.Meaning);
        if (meaning is null) throw new ValidationException("meaning", "Say what the signature means.");
        if (meaning.Length > 200) throw new ValidationException("meaning", "Keep the meaning to 200 characters.");
        // Run 15 R1 (REC-08, D4): the meaning is the code of an ACTIVE value of the Signature meaning list (case-insensitive; the code is stored),
        // never free text. A layout that names its own closed meaning list (signature_meanings, S18) keeps it (checked below with the links).
        var meaningLabel = meaning;
        if (PackLayout.Of(type, row.LayoutVersion)?.SignatureMeanings is not { Count: > 0 })
        {
            var listed = await SigningMeaningsAsync(db, ct);
            var hit = listed.FirstOrDefault(m => string.Equals(m.Code, meaning, StringComparison.OrdinalIgnoreCase))
                      ?? throw new CodedException(422, RecordSigningCodes.MeaningNotAllowed, RecordSigningCodes.MeaningListText,
                          new Dictionary<string, object?> { ["field"] = "meaning" });
            meaning = hit.Code;
            meaningLabel = hit.Label;
        }
        else
        {
            meaningLabel = await SignatureSnapshots.MeaningLabelAsync(db, meaning, ct) ?? meaning;
        }

        var password = Clean(req.Password) ?? Clean(req.Credential);
        var code = Clean(req.SecondFactorCode) ?? Clean(req.SecondFactor);
        var level = await LevelNowAsync(type.Id, row.SiteId, ct);
        // PEN-14-AC2 (D8 strict ceremony): Part 11 style needs the password AND the authenticator code at every signing
        if (level == PackSignatureLevels.Part11 && (password is null || code is null))
            throw new CodedException(403, PackRecordCodes.CredentialsRequired, PackRecordCodes.CredentialsRequiredText);
        // Run 15 R4 (REC-48, PD19): the written policy's revision in force must be acknowledged before a Part 11 style signature (before the ceremony)
        if (services.GetService(typeof(IPolicyAckGate)) is IPolicyAckGate policyAcks && await policyAcks.RefusalAsync(access.ActorId, row.SiteId, level, ct) is { } policyRefusal)
            throw policyRefusal;
        // Run 12 R1c (S5e, S5f, F501, F503): a record-level signature is the record's final one: the certify fields first, then the lock
        if (row.LockedAt is not null) throw Locked();
        var layout = PackLayout.Of(type, row.LayoutVersion);
        if (layout is not null) EnsureCertifyComplete(layout, row);
        if (layout is not null) await EnsureSigningLinksAsync(layout, row, meaning, ct);
        // R1+R2 review fix (item 1; REC-30, REC-25-AC4): the slot path's Part 11 device check and identity attestation backstop, before the ceremony
        await part11Checks.EnsureAsync(level, row.SiteId, ct);
        var checkedBy = await ceremony.VerifyAsync(new SigningCeremonyRequest(level, PackRecordEntityTypes.Record, row.Id, row.SiteId, password, null, code), ct);

        var content = await SigningContentAsync(row, type, ct); // Run 15 R1 (REC-09, PD4): the slot and record-level paths build content the same way
        // Run 9 G4 R2-8 (K740): the signing reads no host-clock instant; the database clock is the time of record, and the content version
        // snapshot (REC-02: never input) is the one in force at that same instant (Run 15 G4 regression fix, RG-B)
        var signedAt = await DbClock.NowAsync(db, ct);
        var contentVersion = await SignatureSnapshots.PackVersionAsync(db, type.PackCode, row.SiteId, signedAt, ct);
        var signature = new RecordSignature
        {
            MeaningLabel = SignatureSnapshots.Bound(meaningLabel), ContentVersionId = contentVersion,
            Id = Ids.New(), PackRecordId = row.Id, RecordVersion = row.RecordVersion, SignerUserId = checkedBy.SignerUserId, SignerNamePrinted = checkedBy.SignerName,
            Meaning = meaning, SignedAt = signedAt, Level = checkedBy.Level, AuthMethod = checkedBy.AuthMethod, RecordHash = SignaturePolicy.RecordHash(content),
            HashAlg = Run9RecordValues.HashAlg, SignedContent = content.GetRawText(), ActorKind = Run9RecordValues.HumanActor, SessionId = checkedBy.SessionId,
        };
        db.Add(signature);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.SignatureSigned, PackRecordEntityTypes.Signature, signature.Id, null,
            new
            {
                pack_record_id = row.Id, record_type = type.Code, record_version = row.RecordVersion, signer_user_id = signature.SignerUserId, signer_name = signature.SignerNamePrinted,
                meaning, meaning_label = signature.MeaningLabel, content_version = await RecordSigningCore.ContentVersionAuditAsync(db, contentVersion, ct),
                level = signature.Level, auth_method = signature.AuthMethod, device_class = checkedBy.DeviceClass, hash_alg = signature.HashAlg,
                record_hash = Convert.ToHexStringLower(signature.RecordHash),
            }, null, SiteId: row.SiteId), ct);
        if (layout is not null && PackLockRule.LocksAt(type.Regulated, layout.LockOnSigning, [], [])) await LockAsync(row, type, signature.Id, ct);
        return SignatureView(signature, row.RecordVersion);
    }

    // ------------------------------------------------------------------------------------------------ Run 12 R1c lock on signing, certify, layout checks

    /// <summary>
    /// Run 12 R2c (SAF-49 AC2, AC3; S18): the layout's signature meanings (when it names any) and the link kinds the record needs open before
    /// its final signature (422 with the layout's code, e.g. review_needs_permits; an ended link does not count). Nothing is signed on a refusal.
    /// </summary>
    private async Task EnsureSigningLinksAsync(PackLayout layout, PackRecord row, string meaning, CancellationToken ct)
    {
        if (layout.SignatureMeanings is { Count: > 0 } meanings && !meanings.Contains(meaning, StringComparer.Ordinal))
            throw new CodedException(422, PackRecordCodes.FieldsInvalid, $"Choose the meaning of this signature: {string.Join(", ", meanings)}.",
                new Dictionary<string, object?> { ["field"] = "meaning", ["meanings"] = meanings });
        foreach (var (kind, code, message) in layout.SigningRequiresLinks)
        {
            if (!await db.Set<PackRecordLink>().AsNoTracking().AnyAsync(l => l.PackRecordId == row.Id && l.LinkKind == kind && l.EndedAt == null, ct))
                throw new CodedException(422, code, message, new Dictionary<string, object?> { ["linkKind"] = kind });
        }
    }

    /// <summary>S5e / F503: the required_at certify fields of the record's layout must be answered before its final signature (422 required_fields_missing).</summary>
    internal static void EnsureCertifyComplete(PackLayout layout, PackRecord row)
    {
        // Run 12 R3 (SAF-28-AC2, SAF-30; B-11 required_when): a field required by its condition is required at certify too (layout order)
        var values = PackRecordFields.Read(row.Fields);
        var missing = PackConditionalCertifyRules.Missing(layout.CertifyFields, values).ToList();
        // Run 12 R6 (SAF-62 AC2, F503, F911): a must_be_true field answered other than "true" is missing at the final signature (layout order)
        missing.AddRange(PackFieldRules.MustBeTrueMissing(values, layout.MustBeTrueFields).Where(f => !missing.Contains(f)));
        if (missing.Count > 0)
            throw new CodedException(422, PackRecordR12Codes.RequiredFieldsMissing, PackCertifyRules.Message(missing), new Dictionary<string, object?> { ["fields"] = missing });
    }

    /// <summary>
    /// Run 12 R3 (SAF-31 design guard, F503): an entry kind whose required_when holds needs at least one entry before the final signature
    /// (deviations_found yes and no deviation recorded: 422 required_fields_missing naming the entry kind).
    /// </summary>
    internal async Task EnsureCertifyEntriesAsync(PackLayout layout, PackRecord row, CancellationToken ct)
    {
        var values = PackRecordFields.Read(row.Fields);
        var missing = new List<string>();
        foreach (var (kind, when) in layout.EntryRequirements)
        {
            if (!values.TryGetValue(when.FieldKey, out var control) || control is null || !when.In.Contains(control, StringComparer.Ordinal)) continue;
            if (!await db.Set<PackRecordEntry>().AsNoTracking().AnyAsync(e => e.PackRecordId == row.Id && e.EntryKind == kind, ct)) missing.Add(kind);
        }

        // Run 13 R3 (FLT-36 AC1; layout data min_at_certify): an entry kind needs at least that many entries before the final signature
        foreach (var k in (layout.Json["entry_kinds"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if ((string?)k["code"] is not { } kind || k["min_at_certify"] is not JsonValue mv || !mv.TryGetValue<int>(out var min) || min < 1 || missing.Contains(kind)) continue;
            if (await db.Set<PackRecordEntry>().AsNoTracking().CountAsync(e => e.PackRecordId == row.Id && e.EntryKind == kind, ct) < min) missing.Add(kind);
        }

        if (missing.Count > 0)
            throw new CodedException(422, PackRecordR12Codes.RequiredFieldsMissing, PackCertifyRules.Message(missing), new Dictionary<string, object?> { ["fields"] = missing });
    }

    /// <summary>
    /// Run 14 R5 (REF-53-AC4, REF-48-AC5, REF-49-AC1): every certify item of the final signature in ONE refusal: the required_at certify fields
    /// (conditional ones too), the must_be_true fields answered other than true, and the entry kinds a condition or min_at_certify requires. 422
    /// required_fields_missing with fields (all, layout order) and must_be_true (the unticked statements); nothing is signed.
    /// </summary>
    internal async Task EnsureCertifyAllAsync(PackLayout layout, PackRecord row, CancellationToken ct)
    {
        var values = PackRecordFields.Read(row.Fields);
        var missing = PackConditionalCertifyRules.Missing(layout.CertifyFields, values).ToList();
        var unticked = PackFieldRules.MustBeTrueMissing(values, layout.MustBeTrueFields).ToList();
        missing.AddRange(unticked.Where(f => !missing.Contains(f)));
        try
        {
            await EnsureCertifyEntriesAsync(layout, row, ct);
        }
        catch (CodedException ex) when (ex.Code == PackRecordR12Codes.RequiredFieldsMissing && ex.Extensions?.GetValueOrDefault("fields") is IEnumerable<string> kinds)
        {
            missing.AddRange(kinds.Where(k => !missing.Contains(k)));
        }

        if (missing.Count == 0) return;
        var ext = new Dictionary<string, object?> { ["fields"] = missing };
        if (unticked.Count > 0) ext["must_be_true"] = unticked;
        throw new CodedException(422, PackRecordR12Codes.RequiredFieldsMissing, PackCertifyRules.Message(missing), ext);
    }

    /// <summary>
    /// Run 14 R5 (G1, G2; spec 4): system fields written into the record by its final signature before the content is hashed (a hook's derived
    /// fields, the frozen evidence of a precondition); the record version stays the one the signer read (the fields are the signature's, not an edit).
    /// </summary>
    internal async Task<PackRecord> WriteSignatureFieldsAsync(PackRecord row, IReadOnlyDictionary<string, string?> writes, CancellationToken ct)
    {
        if (writes.Count == 0) return row;
        var fields = PackRecordFields.Read(row.Fields);
        foreach (var (k, v) in writes) fields[k] = v;
        var json = PackRecordFields.Write(fields);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE app.pack_record SET fields = {json}::jsonb, updated_by = {access.ActorId}, row_version = row_version + 1 WHERE id = {row.Id}", ct);
        return await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == row.Id, ct);
    }

    /// <summary>Run 14 R5: the R5 hooks of a record type (registered by the module owning it; none for every other type).</summary>
    internal IReadOnlyList<IPackRecordTypeHook> R5Hooks(string typeCode) =>
        [.. ((IEnumerable<IPackRecordTypeHook>?)services.GetService(typeof(IEnumerable<IPackRecordTypeHook>)) ?? []).Where(h => h.Handles(typeCode))];

    internal PackRecordEffects Effects => (PackRecordEffects)services.GetService(typeof(PackRecordEffects))!;

    internal SignPreconditions Preconditions => (SignPreconditions)services.GetService(typeof(SignPreconditions))!;

    internal async Task<PackRecordHookContext> HookContextAsync(PackRecord row, RecordType type, CancellationToken ct) =>
        new(row.Id, type.Code, row.SiteId, row.AssetId, PackRecordFields.Read(row.Fields), row.LayoutVersion ?? 0, access.ActorId, access.Kind, await ZoneAsync(row.SiteId, ct),
            clock.UtcNow) { LocationNodeId = row.LocationNodeId }; // the request clock: the site-local dates a hook derives (a plan date) follow every other "today" check

    /// <summary>
    /// Run 14 R5 (spec 2.4, 5): the layout-level requires_verb (area.verb) a record of the layout needs at its site to be created or signed
    /// (403, the signing refusal audited by the caller). Data, never a pack branch; null for every layout without the key.
    /// </summary>
    internal static string? LayoutVerb(PackLayout? layout) =>
        layout?.Json["requires_verb"] is JsonValue v && v.TryGetValue<string>(out var s) && s.Contains('.', StringComparison.Ordinal) ? s : null;

    internal async Task EnsureLayoutVerbAsync(PackLayout? layout, Guid siteId, CancellationToken ct)
    {
        if (LayoutVerb(layout) is { } verb && !await HasVerbAsync(verb, siteId, ct))
            throw new CodedException(403, "forbidden", $"You need {verb} at this site for this record.", new Dictionary<string, object?> { ["permission"] = verb });
    }

    /// <summary>
    /// Run 14 R5 (G4, RR20; spec 3.9): a layout with restrict_signing_to_templates is signed only by a person who holds one of the templates by
    /// ASSIGNMENT at the record's site now (delegation never counts), or by a sign-only account issued for the type and slot (checked by the slot
    /// signing). 403 template_required naming the templates.
    /// </summary>
    internal async Task EnsureSigningTemplateAsync(PackLayout? layout, Guid siteId, bool signOnlyAccount, CancellationToken ct)
    {
        if (layout?.Json["restrict_signing_to_templates"] is not JsonArray a || a.Count == 0 || signOnlyAccount) return;
        var templates = a.Select(x => (string?)x).OfType<string>().ToList();
        if (!await access.HoldsTemplateAsync(templates, siteId, clock.UtcNow, ct))
            throw new CodedException(403, PackRecordR5Codes.TemplateRequired, "Only a person assigned the role this signature needs at this site may sign it.",
                new Dictionary<string, object?> { ["templates"] = templates });
    }

    /// <summary>
    /// Run 15 R2 (REC-27, RC4): a slot listed in the layout's slot_templates is signed only by a person holding one of its templates by ASSIGNMENT
    /// at the record's site now (or a sign-only account issued for the type and slot); 403 template_required naming the slot's templates.
    /// </summary>
    internal async Task EnsureSlotTemplateAsync(PackLayout? layout, Guid siteId, int slotNo, bool signOnlyAccount, CancellationToken ct)
    {
        var templates = SlotTemplates.Of(layout, slotNo);
        if (templates.Count == 0 || signOnlyAccount) return;
        if (!await access.HoldsTemplateAsync(templates, siteId, clock.UtcNow, ct))
            throw new CodedException(403, PackRecordR5Codes.TemplateRequired, "Only a person assigned the role this signature slot needs at this site may sign it.",
                new Dictionary<string, object?> { ["templates"] = templates, ["slot_no"] = slotNo });
    }

    /// <summary>Run 15 R2 (REC-27, contract C5): whether the caller may sign the slot now (the sign verb at the record's site and the slot's templates).</summary>
    internal async Task<bool> CallerMaySignSlotAsync(PackLayout? layout, Guid siteId, int slotNo, bool signOnlyAccount, CancellationToken ct)
    {
        if (!await access.HasAsync(Actions.Sign, siteId, ct)) return false;
        if (!signOnlyAccount && layout?.Json["restrict_signing_to_templates"] is JsonArray { Count: > 0 } restricted
            && !await access.HoldsTemplateAsync([.. restricted.Select(x => (string?)x).OfType<string>()], siteId, clock.UtcNow, ct)) return false;
        var templates = SlotTemplates.Of(layout, slotNo);
        return templates.Count == 0 || signOnlyAccount || await access.HoldsTemplateAsync(templates, siteId, clock.UtcNow, ct);
    }

    /// <summary>
    /// Run 13 R3 (FLT-37 AC1; layout signer_name_fields): the signer's printed name written into the layout's field by the final signature, before
    /// its content is hashed; the record version is the one the signer read (the field is the signature's, not an edit).
    /// </summary>
    internal async Task<PackRecord> StampSignerNameAsync(PackRecord row, string field, string name, CancellationToken ct)
    {
        var fields = PackRecordFields.Read(row.Fields);
        fields[field] = name;
        var json = PackRecordFields.Write(fields);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE app.pack_record SET fields = {json}::jsonb, updated_by = {access.ActorId}, row_version = row_version + 1 WHERE id = {row.Id}", ct);
        return await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == row.Id, ct);
    }

    /// <summary>Run 13 R4 (FLT-49-AC3; layout record_review_tasks complete_on_sign): the record's review tasks the final signature completes.</summary>
    internal Task ReviewTasksSignedAsync(PackRecord row, RecordType type, CancellationToken ct) =>
        FleetR4LayoutRules.CompleteReviewTasksAsync(db, services, type, row, null, true, clock.UtcNow, ct);

    /// <summary>Run 12 R3 (SAF-26, SAF-29): the lifecycle hooks of a signed slot, in the signature's transaction.</summary>
    internal async Task SlotSignedAsync(Guid recordId, int slotNo, Guid signatureId, bool afterLock, CancellationToken ct)
    {
        foreach (var hook in lifecycle) await hook.SlotSignedAsync(recordId, slotNo, signatureId, afterLock, ct);
    }

    /// <summary>
    /// S5f / F501: the final signature locks the record in its own transaction: the closing status locked, locked_at the database clock,
    /// locked_by_signature_id, closed_at and sealed_regulated in one UPDATE; records.packrecord.locked and records.packrecord.closed, the retention
    /// stamp and the closing hooks follow, as a status close does. The record version stays the signed one.
    /// </summary>
    internal async Task LockAsync(PackRecord row, RecordType type, Guid signatureId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var lockedAt = await DbClock.NowAsync(db, ct);
        var sealedRegulated = await seal.AddendaOnlyAsync(type.Id, ct);
        var me = access.ActorId;
        var locked = PackLayout.Of(type, row.LayoutVersion)?.LockedStatus ?? Run12SafetyValues.LockedStatus; // Run 13 R2 (FLT-23): the layout's own locked status
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE app.pack_record SET status = {locked}, locked_at = {lockedAt}, locked_by_signature_id = {signatureId}, closed_at = {now}, closed_by = {me},
              sealed_regulated = {sealedRegulated}, updated_by = {me}, row_version = row_version + 1
            WHERE id = {row.Id} AND locked_at IS NULL AND record_version = {row.RecordVersion}
            """, ct);
        // Run 12 Gate 4 (CSE-8, F1068): the lock seals only the version the signature hashed (a changed record is refused, nothing locks)
        if (changed != 1)
        {
            if (await db.Set<PackRecord>().AsNoTracking().AnyAsync(r => r.Id == row.Id && r.LockedAt == null, ct))
                throw new CodedException(409, RecordSigningCodes.RecordVersionChanged, RecordSigningCodes.VersionChangedText);
            throw Locked();
        }

        await audit.WriteAsync(new AuditEntry(PackRecordR12Events.Locked, PackRecordEntityTypes.Record, row.Id, new { status = row.Status },
            new
            {
                pack_record_id = row.Id, record_type = type.Code, status = locked, locked_at = lockedAt, locked_by_signature_id = signatureId, closed_at = now,
                sealed_regulated = sealedRegulated, record_version = row.RecordVersion,
            }, null, SiteId: row.SiteId), ct);
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.Closed, PackRecordEntityTypes.Record, row.Id, new { status = row.Status },
            new { status = locked, closed_at = now, sealed_regulated = sealedRegulated, record_version = row.RecordVersion }, null, SiteId: row.SiteId), ct);
        await stamper.StampAsync(type.Code, row.Id, now, ct);
        foreach (var hook in lifecycle) await hook.ClosedAsync(row.Id, ct);
    }

    /// <summary>
    /// Run 13 R2 (FL11, FLT-34): an internally created record moved to a closing status of its layout without a signature (a reported-by report:
    /// status reported): the status, closed_at and sealed_regulated in the caller's transaction, records.packrecord.status_changed and
    /// records.packrecord.closed, the retention stamp and the closing hooks, as a status close does.
    /// </summary>
    internal async Task CloseInternalAsync(PackRecord row, RecordType type, string status, CancellationToken ct)
    {
        var tracked = await db.Set<PackRecord>().SingleAsync(r => r.Id == row.Id, ct);
        var old = tracked.Status;
        var now = clock.UtcNow;
        tracked.Status = status;
        tracked.RecordVersion++;
        tracked.ClosedAt = now;
        tracked.ClosedBy = access.ActorId;
        tracked.SealedRegulated = await seal.AddendaOnlyAsync(type.Id, ct);
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.StatusChanged, PackRecordEntityTypes.Record, row.Id, new { status = old },
            new { status, record_version = tracked.RecordVersion }, null, SiteId: row.SiteId), ct);
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.Closed, PackRecordEntityTypes.Record, row.Id, new { status = old },
            new { status, closed_at = now, sealed_regulated = tracked.SealedRegulated, record_version = tracked.RecordVersion }, null, SiteId: row.SiteId), ct);
        await stamper.StampAsync(type.Code, row.Id, now, ct);
        foreach (var hook in lifecycle) await hook.ClosedAsync(row.Id, ct);
    }

    internal static CodedException Locked() => new(409, PackRecordR12Codes.RecordLocked, PackRecordR12Codes.RecordLockedText);

    /// <summary>
    /// Run 15 R7 (FDA-42-AC1, AC2; spec 4.8): the 409 record_sealed_regulated of a closed sealed regulated record, its body offering the dated
    /// addendum path (addendumPath, an additive extension; the text is unchanged).
    /// </summary>
    internal static CodedException SealedRegulated(Guid recordId, string text) => new(409, PackRecordCodes.SealedRegulated, text,
        new Dictionary<string, object?> { ["addendumPath"] = $"/api/v1/pack-records/{recordId}/addenda" });

    /// <summary>Run 15 R7 (FDA-42-AC1): layout data sealed_edit_answer: the edit of the closed sealed record answers record_sealed_regulated.</summary>
    internal static bool SealedEditAnswer(PackLayout? layout) => layout?.Json["sealed_edit_answer"] is JsonValue v && v.TryGetValue<string>(out var a) && a == PackRecordCodes.SealedRegulated;

    private static CodedException ProcedureRoute() => new(409, PackRecordR12Codes.ProcedureRouteRequired, PackRecordR12Codes.ProcedureRouteRequiredText);

    private readonly Dictionary<(string Type, Guid Site), bool> headerTypes = []; // CR1-5: the header lookup cached per request (scoped service)

    /// <summary>
    /// Run 12 Gate 4 (CSE-9): the record type is the header record type of a procedure document kind (document_kinds header_record_type in the
    /// loaded pack content): its approval, signature and close belong to the revision routes. Run 12 Gate 4 self-close review (CR1-5): only the
    /// content in force is read - the version each open switch-on pins (app.pack_switch.content_version_id at the record's site or the
    /// organization; PackContentPins), and for the record type's own pack without a pin the PackContentPins rule (the latest by effective date);
    /// a superseded version no longer decides. The answer is cached for the request.
    /// </summary>
    internal async Task<bool> IsProcedureHeaderTypeAsync(RecordType type, Guid siteId, CancellationToken ct)
    {
        if (headerTypes.TryGetValue((type.Code, siteId), out var known)) return known;
        var pinned = await db.Set<PackSwitch>().AsNoTracking()
            .Where(s => s.State == "on" && s.EffectiveTo == null && s.ContentVersionId != null && (s.SiteId == null || s.SiteId == siteId))
            .Select(s => s.ContentVersionId!.Value).Distinct().ToListAsync(ct);
        if (type.PackCode is { } packCode
            && await db.Set<Pack>().AsNoTracking().Where(p => p.Code == packCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct) is { } packId
            && !await db.Set<PackContentVersion>().AsNoTracking().AnyAsync(v => v.PackId == packId && pinned.Contains(v.Id), ct)
            && await PackContentPins.SwitchedOn(db, packId, siteId).Select(v => (Guid?)v.Id).FirstOrDefaultAsync(ct) is { } latest)
            pinned.Add(latest);
        var ids = pinned.Distinct().ToArray();
        var hit = ids.Length > 0 && await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
              SELECT 1 FROM platform.pack_content_version v
              CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(v.content -> 'document_kinds') = 'array' THEN v.content -> 'document_kinds' ELSE '[]'::jsonb END) k
              WHERE v.id = ANY({ids}) AND k ->> 'header_record_type' = {type.Code}) AS "Value"
            """).SingleAsync(ct);
        headerTypes[(type.Code, siteId)] = hit;
        return hit;
    }

    /// <summary>
    /// Run 12 Gate 4 (CSE-7, Developer ruling F1067): a record with a signed slot takes no further answers or entries (409
    /// record_partially_signed with exactly one records.regulatedaction.refused row in its own unit), so a later slot never seals content an
    /// earlier signer did not see. A slot kept after the lock (allow_after_lock: an acknowledgment roster, S36) does not freeze the record.
    /// The caller holds the record row FOR UPDATE.
    /// </summary>
    internal async Task EnsureNotPartiallySignedAsync(PackRecord row, RecordType type, string action, CancellationToken ct)
    {
        // Run 15 R1 (REC-11, PD2 Option A, fork F1604): the freeze covers the Run 9 types (no layout) too, one code path: a signature at the
        // record's current version (a slot or the record-level signature) freezes the answers; a layout record keeps counting every slot signature
        // (CSE-7). Fork F1077's "edit leaves the signature on an older version" ends here (disclosed amendment RFIX2_R2_9).
        var signatures = await db.Set<RecordSignature>().AsNoTracking()
            .Where(s => s.PackRecordId == row.Id && (s.RecordVersion == row.RecordVersion || (row.LayoutVersion != null && s.SlotNo != null)))
            .Select(s => s.SlotNo).Distinct().ToListAsync(ct);
        if (signatures.Count == 0) return;
        var acknowledgments = await db.Set<SignatureSlotRule>().AsNoTracking().Where(r => r.RecordTypeId == type.Id && r.AllowAfterLock).Select(r => r.SlotNo).ToListAsync(ct);
        if (signatures.All(slot => slot is { } n && acknowledgments.Contains(n))) return;
        await gate.SealedRefusalAsync(row, type.Code, action, ct, PackRecordR12Codes.RecordPartiallySigned);
        throw new CodedException(409, PackRecordR12Codes.RecordPartiallySigned, PackRecordR12Codes.RecordPartiallySignedText);
    }

    private static CodedException NotPerson() => new(403, PackRecordCodes.ActorNotAllowed, "Only a person can change or sign a pack record.");

    /// <summary>The gate of an action on a record; a Run 9 regulated type answers its own code for a refused source (F588).</summary>
    internal async Task RegulatedActorRecordAsync(Guid id, string action, CancellationToken ct)
    {
        if (await gate.RegulatedActorRecordAsync(id, action, ct) == RegulatedActorGate.Outcome.Run9SourceRefused) throw NotPerson();
    }

    /// <summary>S22 / SAF-24 AC4: a layout with restrict_to_templates admits only a holder of one of its role templates at the site (403 template_required).</summary>
    internal async Task EnsureTemplateAsync(PackLayout? layout, Guid siteId, CancellationToken ct)
    {
        if (layout?.RestrictToTemplates is not { Count: > 0 } templates) return;
        if (!await access.HoldsTemplateAsync(templates, siteId, clock.UtcNow, ct))
            throw new CodedException(403, PackRecordR12Codes.TemplateRequired, PackRecordR12Codes.TemplateRequiredText);
    }

    /// <summary>
    /// S5a: a user_ref, document_ref or asset_ref value names a record of the caller's organization (row-level security makes another
    /// organization's id invisible, so a random id and a foreign id answer alike, 422 fields_invalid); the layout's distinct_fields hold different values.
    /// </summary>
    internal async Task CheckLayoutValuesAsync(PackTypeShape shape, PackLayout? layout, IReadOnlyDictionary<string, string?> values, CancellationToken ct,
        Guid? siteId = null, IReadOnlyDictionary<string, string?>? before = null)
    {
        foreach (var f in shape.Fields.Where(f => PackRecordFields.ReferenceKinds.Contains(f.Kind)))
        {
            if (values.GetValueOrDefault(f.Code) is not { } v || string.IsNullOrWhiteSpace(v) || !Guid.TryParse(v, out var id)) continue;
            var (exists, noun) = f.Kind switch
            {
                "user_ref" => (await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == id, ct), "person"),
                "document_ref" => (await db.Set<Document>().AsNoTracking().AnyAsync(d => d.Id == id, ct), "document"),
                _ => (await db.Set<Asset>().AsNoTracking().AnyAsync(a => a.Id == id, ct), "asset"),
            };
            // Run 12 R1d (F606): the R1c code fields_invalid stays; the problem also names the reference refusal field_ref_invalid and the field
            if (!exists)
                throw new CodedException(422, PackRecordCodes.FieldsInvalid, $"{f.Code} does not name a {noun} of this organization.",
                    new Dictionary<string, object?> { ["refusal"] = PackRecordR12Codes.FieldRefInvalid, ["field"] = f.Code });
        }

        // Run 12 R5 (S16, QA22 A12): a field the layout marks requires_verb (a protected attribute, e.g. the procedure header's documented
        // exception) is changed only by a holder of that pack_records verb at the record's site
        if (siteId is { } protectedSite && before is not null)
        {
            foreach (var (code, verb) in layout?.FieldVerbs ?? [])
            {
                if (!string.Equals(values.GetValueOrDefault(code) ?? string.Empty, before.GetValueOrDefault(code) ?? string.Empty, StringComparison.Ordinal))
                    await EnsureAsync(verb, protectedSite, ct);
            }
        }

        foreach (var (fields, code, message) in layout?.DistinctFields ?? [])
        {
            var set = fields.Select(c => values.GetValueOrDefault(c)?.Trim()).Where(v => !string.IsNullOrEmpty(v)).ToList();
            if (set.Distinct(StringComparer.OrdinalIgnoreCase).Count() < set.Count) throw new CodedException(422, code, message);
        }

        // Run 12 R3b (SAF-26, spec R3 3.3): a person named in a user_ref_requires_verb field holds that verb at the record's site; checked when
        // the value is set or changed (an unchanged value on an edit is not re-judged), after the reference is proven of this organization
        if (siteId is not { } site) return;
        foreach (var (field, verb, code, message) in layout?.UserRefRequiresVerb ?? [])
        {
            if (values.GetValueOrDefault(field)?.Trim() is not { Length: > 0 } v || !Guid.TryParse(v, out var userId)) continue;
            if (before is not null && string.Equals(before.GetValueOrDefault(field)?.Trim(), v, StringComparison.OrdinalIgnoreCase)) continue;
            if (!await access.UserHasAsync(userId, verb, site, ct)) throw new CodedException(422, code, message);
        }
    }

    /// <summary>
    /// S42 / F543: the warnings of the record's layout rules, built in code (code, the matching record's date, a fixed message; never its free
    /// text), only when the viewer sees the rule's record type (IRecordVisibility) at a site the viewer can view. Nothing is written.
    /// </summary>
    private async Task<IReadOnlyList<PackRecordWarningView>> WarningsAsync(PackRecord row, RecordType type, CancellationToken ct)
    {
        var layout = PackLayout.Of(type, row.LayoutVersion);
        if (layout is null) return [];
        var result = new List<PackRecordWarningView>();
        // Run 14 R5 (G3, REF-49-AC2): the self-scope rules (entries_all_in) read the record's own entries, never another record's text
        if (layout.WarningRules.Any(r => (string?)r["scope"] == PackWarningRules.ScopeSelf))
        {
            var today = (await SiteTodayAsync(row.SiteId, ct)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            result.AddRange(await PackWarningRules.SelfAsync(db, (Wrenchwell.Modules.Config.Contracts.IPackContentInForce)services.GetService(typeof(Wrenchwell.Modules.Config.Contracts.IPackContentInForce))!,
                layout.WarningRules, row, today, ct));
        }

        var hidden = await visibility.HiddenTypesAsync(ct);
        foreach (var rule in layout.WarningRules)
        {
            var code = (string?)rule["code"];
            var typeCode = (string?)rule["record_type"];
            if (code is null || typeCode is null || hidden.Contains(typeCode)) continue;
            if ((string?)rule["scope"] != "same_asset" || row.AssetId is not { } assetId) continue;
            var match = rule["match"] as System.Text.Json.Nodes.JsonObject;
            var pairs = match?.Select(p => (p.Key, Value: (string?)p.Value)).Where(p => p.Value is not null).ToList() ?? [];
            if (pairs.Count == 0) continue;
            var json = JsonSerializer.Serialize(pairs.ToDictionary(p => p.Key, p => p.Value));
            var sites = await access.SitesAsync(Actions.View, ct);
            var q = from p in db.Set<PackRecord>().AsNoTracking()
                    join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                    where t.Code == typeCode && p.AssetId == assetId && p.Id != row.Id && EF.Functions.JsonContains(p.Fields, json)
                    select p;
            if (sites is not null) q = q.Where(p => sites.Contains(p.SiteId));
            foreach (var hit in await q.OrderBy(p => p.CreatedAt).Take(ListMax).ToListAsync(ct))
            {
                // Run 12 R6 (F543, SAF-66 AC3): the date of the incident: occurred_on, else the site-local date of the instant occurred_at at the
                // incident's site, else the site-local date it was recorded
                var hitFields = PackRecordFields.Read(hit.Fields);
                var at = DateTimeOffset.TryParse(hitFields.GetValueOrDefault("occurred_at"), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var occurredAt) ? occurredAt : hit.CreatedAt;
                var on = hitFields.GetValueOrDefault("occurred_on") is { Length: 10 } d ? d
                    : SiteDateMath.ToSiteLocalDate(at, await siteSchedule.ZoneAtAsync(hit.SiteId, at, ct)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                var what = string.Join(" and ", pairs.Select(p => p.Value!.Replace('_', ' ')));
                var article = "aeiou".Contains(char.ToLowerInvariant(what[0])) ? "An" : "A";
                result.Add(new PackRecordWarningView(code, on, $"{article} {what} incident is recorded for this asset on {on}. Review this exception."));
            }
        }

        return result;
    }

    /// <summary>
    /// The level of a record type now at a site (R-FIX2 R2-6, conservative: levels are dated in the site's date and the organization's business
    /// date; the stricter of the two applies). Run 9 R3: shared with the slot signing and certification services.
    /// </summary>
    internal async Task<string> LevelNowAsync(Guid typeId, Guid siteId, CancellationToken ct)
    {
        var zone = await ZoneAsync(siteId, ct);
        var level = await levels.LevelAsync(typeId, SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone), ct);
        var orgLevel = await levels.LevelAsync(typeId, await OrgTodayAsync(ct), ct);
        return PackSignatureLevels.Rank(orgLevel) > PackSignatureLevels.Rank(level) ? orgLevel : level;
    }

    /// <summary>Run 9 R3: the site-local date now (step-up settings and procedure authorizations are dated in it).</summary>
    internal async Task<DateOnly> SiteTodayAsync(Guid siteId, CancellationToken ct) => SiteDateMath.ToSiteLocalDate(clock.UtcNow, await ZoneAsync(siteId, ct));

    /// <summary>The content as signed: the record's identity, version, status and stored fields (RFC 8785 canonical JSON is hashed).</summary>
    /// <remarks>Run 15 R1 (PD4): the v1 builder, unchanged byte for byte (its other callers, FleetDriverService and ProcedureHeaders, keep it).</remarks>
    internal static JsonElement SignedContent(PackRecord row, RecordType type) => JsonSerializer.SerializeToElement(V1Members(row, type));

    private static SortedDictionary<string, object?> V1Members(PackRecord row, RecordType type) => new(StringComparer.Ordinal)
    {
        ["fields"] = new SortedDictionary<string, string?>(PackRecordFields.Read(row.Fields), StringComparer.Ordinal), ["id"] = row.Id, ["record_type"] = type.Code,
        ["record_version"] = row.RecordVersion, ["site_id"] = row.SiteId, ["status"] = row.Status, ["title"] = row.Title,
    };

    /// <summary>
    /// Run 15 R1 (REC-09, PD4; spec Pack D R1 3.4): the v2 content of an entry-bearing layout record: the v1 keys plus content_schema "v2" and the
    /// entries whose kind is not post_lock (post_lock entries may be added after the lock by design), ordered by seq. Links are not content (RC4).
    /// </summary>
    internal static JsonElement SignedContentV2(PackRecord row, RecordType type, IReadOnlyList<PackRecordEntry> entries)
    {
        var members = V1Members(row, type);
        members[SignatureVerifier.SchemaKey] = SignatureVerifier.SchemaV2;
        members["entries"] = entries.Where(e => !e.PostLock).OrderBy(e => e.Seq).Select(e => new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["fields"] = new SortedDictionary<string, string?>(PackRecordFields.Read(e.Fields), StringComparer.Ordinal), ["kind"] = e.EntryKind, ["ref_entry_id"] = e.RefEntryId,
            ["seq"] = e.Seq, ["status"] = e.Status,
        }).ToList();
        return JsonSerializer.SerializeToElement(members);
    }

    /// <summary>Run 15 R1 (PD4): the record's layout declares at least one entry kind (its signatures sign v2 content).</summary>
    internal static bool SignsEntries(RecordType type, int? layoutVersion) =>
        PackLayout.Of(type, layoutVersion)?.Json["entry_kinds"] is JsonArray { Count: > 0 };

    /// <summary>Run 15 R1 (PD4): the entries a v2 signature covers (not post_lock), by seq.</summary>
    internal static async Task<List<PackRecordEntry>> SignedEntriesAsync(AppDbContext db, Guid recordId, CancellationToken ct) =>
        await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == recordId && !e.PostLock).OrderBy(e => e.Seq).ToListAsync(ct);

    /// <summary>Run 15 R1 (PD4): the content a new signature of the record signs: v2 for an entry-bearing layout, else v1.</summary>
    internal async Task<JsonElement> SigningContentAsync(PackRecord row, RecordType type, CancellationToken ct) =>
        SignsEntries(type, row.LayoutVersion) ? SignedContentV2(row, type, await SignedEntriesAsync(db, row.Id, ct)) : SignedContent(row, type);

    /// <summary>Run 15 R1 (REC-08, REC-09): the active values of the Signature meaning list (code, label), in list order.</summary>
    internal static async Task<List<SigningMeaningView>> SigningMeaningsAsync(AppDbContext db, CancellationToken ct) =>
        await (from v in db.Set<ConfigListValue>().AsNoTracking()
               join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
               where l.NameNormalized == SignatureSnapshots.SignatureMeaningList && v.Active
               orderby v.SortOrder, v.Label
               select new SigningMeaningView(v.Code, v.Label)).ToListAsync(ct);

    // ------------------------------------------------------------------------------------------------ addenda

    public async Task<PackAddendumView> AddAddendumAsync(Guid id, AddPackAddendum req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        // Run 12 R1c (S27, F522): a person only. Run 14 R6 (REF-65-AC3; F1430 = F1105): a non-person actor kind meets the guard first; a person
        // through a refused source meets visibility first
        // Run 12 R1c (S27, F522): a person only, before anything else (the base order, F1463); Run 14 R6 (F1105 = F1430): a person through a refused
        // source meets visibility first; every non-person keeps the guard first
        var personViaRefusedSource = access.Kind == ActorKind.User && RegulatedActorGuard.IsRefusedSource(access.Source);
        if (!personViaRefusedSource) await RegulatedActorRecordAsync(id, RegulatedActorGate.ActionAddendum, ct);
        var (row, type) = await VisibleAsync(id, track: false, ct);
        if (personViaRefusedSource) await RegulatedActorRecordAsync(id, RegulatedActorGate.ActionAddendum, ct);
        access.EnsurePerson();
        await EnsureAsync(Actions.Edit, row.SiteId, ct);
        // Run 13 R4 (FLT-48-AC7; layout addenda_while_open): a record that stays open for a long time (an order waiting for its repairs) takes
        // dated corrections by addendum while open too
        if (row.ClosedAt is null && await seal.AddendaOnlyAsync(type.Id, ct) && (bool?)PackLayout.Of(type, row.LayoutVersion)?.Json["addenda_while_open"] != true)
            throw new CodedException(409, PackRecordCodes.AddendumRequiresClosed, "This record is still open: edit it instead. Addenda are added once it is closed.");
        var reason = Clean(req.Reason);
        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax) throw new ValidationException("reason", $"Say why, in {ReasonMin} to {ReasonMax} characters.");
        var shape = PackRecordFields.Shape(type, row.LayoutVersion); // Run 12 R1b: the record's own layout
        string kind;
        string? fieldCode = null, oldValue = null, newValue = null;
        if (string.IsNullOrWhiteSpace(req.FieldCode))
        {
            kind = PackAddendumKinds.Note;
        }
        else
        {
            await RefuseHiddenAsync(type, [req.FieldCode.Trim()], ct); // Run 9 R4 (PEN-32-AC3)
            var field = shape.Fields.FirstOrDefault(f => f.Code == req.FieldCode.Trim()) ?? throw PackRecordFields.Invalid($"{req.FieldCode.Trim()} is not a field of this record type.");
            // Run 14 R6 (REF-60-AC4, spec 2.6): a stamp is derived: never corrected directly (a performer or supervisor correction restamps)
            if (field.Kind == PackRecordStamps.StampKind || PackRecordStamps.StampKindFields(PackLayout.Of(type, row.LayoutVersion)).Contains(field.Code))
                throw PackRecordStamps.Derived(field.Code);
            // Run 13 R5 FLT-58-AC4 (SA-56): a layout field marked no_addendum is never corrected by addendum (a defect report never becomes a
            // no-defect report); the existing "immutable" key keeps its meaning (frozen to edit, corrected by addendum)
            if (PackRecordAddendumRules.NoAddendumFields(PackLayout.Of(type, row.LayoutVersion)).Contains(field.Code))
                throw new CodedException(422, PackRecordAddendumRules.FieldLocked, $"{field.Code} cannot be changed by addendum on this record type.",
                    new Dictionary<string, object?> { ["field"] = field.Code });
            newValue = req.NewValue is { ValueKind: JsonValueKind.String } v ? v.GetString() : req.NewValue is null or { ValueKind: JsonValueKind.Null } ? null
                : throw PackRecordFields.Invalid($"Send {field.Code} as text.");
            // Run 13 R5 FLT-58-AC5 (contract 3): the corrected-to vehicle is a vehicle of this organization at a site where the corrector may edit and
            // sign pack records (the unknown-vehicle 404 otherwise, so another organization's id or a hidden site reveals nothing); the corrector also
            // signs at the record's site
            if (field.Code == PackRecordVehicle.Field && field.Kind == "asset_ref")
            {
                var vehicleSite = Guid.TryParse(newValue, out var vehicleId) ? await SiteOfAssetAsync(vehicleId, ct) : null;
                if (vehicleSite is not { } vs || !await access.HasAsync(Actions.Edit, vs, ct) || !await access.HasAsync(Actions.Sign, vs, ct))
                    throw new NotFoundException("Vehicle");
                await EnsureAsync(Actions.Sign, row.SiteId, ct);
            }

            if (req.NewValue is { ValueKind: JsonValueKind.String } sent)
                PackRecordPrivacy.CheckDetailOnlyCaps(type, row.LayoutVersion, new Dictionary<string, JsonElement> { [field.Code] = sent }); // Run 12 R6 (SAF-11 AC2)
            PackRecordFields.Check(field, newValue);
            kind = PackAddendumKinds.FieldChange;
            fieldCode = field.Code;
            var effectiveBefore = await EffectiveFieldsAsync(row, ct);
            oldValue = effectiveBefore.GetValueOrDefault(field.Code);
            if (PackRecordFields.ReferenceKinds.Contains(field.Kind))
            {
                // Run 13 Gate 4 (CS13-14; Tier 1 candidate: the signature attribution of a signed record): a field naming the signer of a slot already
                // signed is never corrected by addendum (the effective record would name a person who did not sign); any other reference is checked
                // exactly as at create (of this organization, the layout's verbs and distinct people), on the record with this change applied
                var layoutOfRow = PackLayout.Of(type, row.LayoutVersion);
                var signedSlots = await db.Set<RecordSignature>().AsNoTracking().Where(s => s.PackRecordId == row.Id && s.SlotNo != null).Select(s => s.SlotNo!.Value).Distinct().ToListAsync(ct);
                if (layoutOfRow is not null && signedSlots.Any(slot => layoutOfRow.SlotSigner(slot) == field.Code))
                    throw new CodedException(422, PackRecordAddendumRules.FieldLocked, $"{field.Code} names the signer of a signed slot and cannot be changed by addendum.",
                        new Dictionary<string, object?> { ["field"] = field.Code });
                var effectiveAfter = new Dictionary<string, string?>(effectiveBefore, StringComparer.Ordinal) { [field.Code] = newValue };
                await CheckLayoutValuesAsync(shape, layoutOfRow, effectiveAfter, ct, row.SiteId, effectiveBefore);
            }
            await privacy.CheckListValueAsync(type, row.LayoutVersion, field.Code, newValue, oldValue, ct); // Run 12 R6 (S33): list fields take active values
        }

        // Run 15 R4 (REC-50, RC11, RS-6): a type whose layout requires a signed addendum checks the ceremony BEFORE the addendum is written (422
        // addendum_signature_required without it; a refused ceremony stores nothing); the addendum and its signature then share this transaction
        PackAddendumSigning? signing = null;
        PackAddendumSigning.Prepared? prepared = null;
        if (PackAddendumSigning.RequiredMeaning(PackLayout.Of(type, row.LayoutVersion)) is { } addendumMeaning)
        {
            signing = (PackAddendumSigning)services.GetService(typeof(PackAddendumSigning))!;
            prepared = await signing.PrepareAsync(row, type, await LevelNowAsync(type.Id, row.SiteId, ct), await SiteTodayAsync(row.SiteId, ct), addendumMeaning, req, ct);
        }

        var addendum = await InsertAddendumAsync(row, kind, fieldCode, oldValue, newValue, reason, null, ct);
        Guid? addendumSignatureId = signing is not null && prepared is not null ? await signing.SignAsync(row, type, addendum, prepared, ct) : null;
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.AddendumAdded, PackRecordEntityTypes.Addendum, addendum.Id, null,
            new { pack_record_id = row.Id, record_type = type.Code, seq = addendum.Seq, kind, field_code = fieldCode, old_value = oldValue, new_value = newValue },
            reason, SiteId: row.SiteId), ct);
        // Run 14 R6 (REF-60-AC4, spec 2.6, 4.2): a performer or supervisor correction restamps as of the record's own day; the new stamp is an
        // addendum of the stamp field (the original stays in the record), audited records.performerstamp.restamped, in this transaction
        if (fieldCode is PackRecordStamps.PerformerField or PackRecordStamps.SupervisorField && PackLayout.Of(type, row.LayoutVersion) is { } stampLayout
            && PackRecordStamps.Fields(stampLayout).Count > 0)
            await RestampAsync(row, type, stampLayout, fieldCode, reason, ct);
        // Run 13 Gate 4 (CS13-11): the type rules see every field change, open or closed (an order corrected to another vehicle)
        if (fieldCode is not null) foreach (var rules in typeRules) await rules.FieldAmendedAsync(row, type, fieldCode, ct);
        // Run 14 R5 (G1 on_addendum; REF-58-AC5): a field correction of a locked record applies the layout's addendum effects in this transaction
        if (fieldCode is not null && row.LockedAt is not null && PackLayout.Of(type, row.LayoutVersion) is { } effectLayout
            && effectLayout.Json[PackRecordEffects.OnAddendum] is System.Text.Json.Nodes.JsonArray { Count: > 0 })
            await Effects.RunAddendumAsync(effectLayout.Json, row, fieldCode, oldValue, newValue, reason, ct);
        if (fieldCode is not null && row.ClosedAt is not null)
        {
            foreach (var hook in lifecycle) await hook.FieldAmendedAsync(row.Id, fieldCode, ct); // Run 9 R6 (PEN-42-AC4): a corrected performed date supersedes
        }

        return (await AddendaAsync([row.Id], ct))[row.Id].Single(a => a.Id == addendum.Id) with { SignatureId = addendumSignatureId };
    }

    /// <summary>
    /// Run 14 R6 (spec 2.6): the restamp of a performer or supervisor correction: the stamp of the effective record (the correction applied) as of
    /// the same day the original was taken (the record's own as-at fields; else its creation instant), one addendum per stamp field it changes.
    /// </summary>
    private async Task RestampAsync(PackRecord row, RecordType type, PackLayout layout, string corrected, string reason, CancellationToken ct)
    {
        var effective = await EffectiveFieldsAsync(row, ct);
        var original = PackRecordFields.Read(row.Fields);
        var stamp = await PackRecordStamps.StampAsync(Stamper, layout, type.Code, row.SiteId,
            row.AssetId, effective, row.CreatedBy, row.CreatedAt, ct);
        if (stamp is null) return;
        var written = new List<object>();
        foreach (var (code, suffix) in PackRecordStamps.Fields(layout))
        {
            // a performer correction restamps the performer's fields; a supervisor correction the supervisor's and the whole stamp (its flags)
            if (corrected == PackRecordStamps.PerformerField && suffix == PackRecordStamps.SupervisorSuffix) continue;
            var value = PackRecordStamps.ValueOf(stamp, suffix);
            var before = effective.GetValueOrDefault(code) ?? original.GetValueOrDefault(code);
            var a = await InsertAddendumAsync(row, PackAddendumKinds.FieldChange, code, before, value, reason, null, ct);
            written.Add(new { field_code = code, addendum_id = a.Id, seq = a.Seq });
        }

        await audit.WriteAsync(new AuditEntry(PackRecordR6Events.PerformerStampRestamped, PackRecordEntityTypes.Record, row.Id, null,
            new { pack_record_id = row.Id, record_type = type.Code, corrected_field = corrected, addenda = written, stamp = PackRecordStamps.Audit(stamp) }, reason, SiteId: row.SiteId), ct);
    }

    /// <summary>Run 14 R6 (REF-59-AC3, spec 6): each person's certification badge (state and the type names held today; never a number).</summary>
    private async Task<PackPeoplePage> WithCertificationAsync(PackPeoplePage page, Guid siteId, CancellationToken ct)
    {
        if (page.Items.Count == 0 || services.GetService(typeof(Wrenchwell.Modules.Identity.Contracts.IPersonCertificationReader)) is not Wrenchwell.Modules.Identity.Contracts.IPersonCertificationReader reader)
            return page;
        var badges = await reader.ForUsersAsync([.. page.Items.Select(p => p.Id)], siteId, ct);
        return page with { Items = [.. page.Items.Select(p => badges.TryGetValue(p.Id, out var b) ? p with { Certification = new PersonCertificationView(b.State, b.Types) } : p)] };
    }
    /// <summary>PEN-17 (the attribute recompute job, a system actor): a calc_recompute addendum naming the new run; once per new run.</summary>
    public async Task<bool> AddRecomputeAddendumAsync(Guid packRecordId, Guid oldRunId, Guid newRunId, string reason, CancellationToken ct = default)
    {
        var row = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == packRecordId, ct);
        if (row is null) return false;
        if (await db.Set<PackRecordAddendum>().AsNoTracking().AnyAsync(a => a.PackRecordId == packRecordId && a.CalcRunId == newRunId, ct)) return false;
        var text = reason.Length > ReasonMax ? reason[..ReasonMax] : reason;
        var addendum = await InsertAddendumAsync(row, PackAddendumKinds.CalcRecompute, null, JsonSerializer.Serialize(oldRunId.ToString()), JsonSerializer.Serialize(newRunId.ToString()),
            text, newRunId, ct, raw: true);
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.AddendumAdded, PackRecordEntityTypes.Addendum, addendum.Id, null,
            new { pack_record_id = row.Id, seq = addendum.Seq, kind = PackAddendumKinds.CalcRecompute, old_run_id = oldRunId, new_run_id = newRunId }, text, SiteId: row.SiteId), ct);
        return true;
    }

    /// <summary>
    /// Run 15 R7 (FDA-40; spec 4.9 step 3; Ruling R7-2): a CLOSING status the layout names in module_statuses, set by the owning module in a
    /// person's request: the record row is locked, the record closes and is sealed as a closing status change seals it (closed_at, closed_by,
    /// sealed_regulated from the catalog), records.packrecord.status_changed and records.packrecord.closed are audited with the reason, the
    /// retention stamp and the close hooks run, in the caller's unit of work. A closed record, an unknown status or one the layout does not name
    /// in module_statuses is refused.
    /// </summary>
    internal async Task SealInModuleStatusAsync(Guid recordId, string status, string reason, CancellationToken ct)
    {
        await RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionStatus, ct); // S27: a person only, refusal audited, before anything else
        access.EnsurePerson();
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {recordId} FOR UPDATE", ct);
        var row = await db.Set<PackRecord>().SingleOrDefaultAsync(r => r.Id == recordId, ct) ?? throw new NotFoundException(Entity);
        await db.Entry(row).ReloadAsync(ct);
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        if (row.ClosedAt is not null)
        {
            if (row.SealedRegulated) throw SealedRegulated(row.Id, PackRecordCodes.SealedRegulatedText);
            throw new CodedException(409, PackRecordCodes.RecordSealed, PackRecordCodes.SealedText);
        }

        var to = PackRecordFields.Shape(type).Status(status) ?? throw new CodedException(422, PackRecordCodes.StatusInvalid, $"The record type has no status {status}.");
        if (!to.Closing || PackLayout.Of(type, row.LayoutVersion)?.Json["module_statuses"] is not JsonArray named || !named.Any(x => (string?)x == to.Code))
            throw new CodedException(422, PackRecordCodes.StatusInvalid, "This status is not a closing status of the record's own route.");
        var old = row.Status;
        var now = clock.UtcNow;
        row.Status = to.Code;
        row.RecordVersion++;
        row.ClosedAt = now;
        row.ClosedBy = access.ActorId;
        row.SealedRegulated = await seal.AddendaOnlyAsync(type.Id, ct);
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.StatusChanged, PackRecordEntityTypes.Record, row.Id, new { status = old },
            new { status = row.Status, record_version = row.RecordVersion, record_type = type.Code }, reason, SiteId: row.SiteId), ct);
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.Closed, PackRecordEntityTypes.Record, row.Id, new { status = old },
            new { status = row.Status, closed_at = now, sealed_regulated = row.SealedRegulated, record_version = row.RecordVersion }, reason, SiteId: row.SiteId), ct);
        await stamper.StampAsync(type.Code, row.Id, now, ct);
        foreach (var hook in lifecycle) await hook.ClosedAsync(row.Id, ct);
    }

    /// <summary>
    /// Run 15 R7 (FDA-40; spec 4.9 step 3; Ruling R7-2): a dated NOTE addendum with its reason written by the owning module on a closed record in
    /// a person's request (the record is never reopened), audited records.packaddendum.added in the caller's unit of work.
    /// </summary>
    internal async Task<Guid> AddModuleNoteAddendumAsync(Guid recordId, string reason, CancellationToken ct)
    {
        await RegulatedActorRecordAsync(recordId, RegulatedActorGate.ActionAddendum, ct); // S27: a person only, refusal audited, before anything else
        access.EnsurePerson();
        var row = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct) ?? throw new NotFoundException(Entity);
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        var text = Clean(reason);
        if (text is null || text.Length < ReasonMin || text.Length > ReasonMax) throw new ValidationException("reason", $"Say why, in {ReasonMin} to {ReasonMax} characters.");
        var addendum = await InsertAddendumAsync(row, PackAddendumKinds.Note, null, null, null, text, null, ct);
        await audit.WriteAsync(new AuditEntry(PackRecordEvents.AddendumAdded, PackRecordEntityTypes.Addendum, addendum.Id, null,
            new { pack_record_id = row.Id, record_type = type.Code, seq = addendum.Seq, kind = PackAddendumKinds.Note, field_code = (string?)null, old_value = (string?)null, new_value = (string?)null },
            text, SiteId: row.SiteId), ct);
        return addendum.Id;
    }

    private async Task<PackRecordAddendum> InsertAddendumAsync(PackRecord row, string kind, string? fieldCode, string? oldValue, string? newValue, string reason, Guid? runId,
        CancellationToken ct, bool raw = false)
    {
        // Run 14 R6 (REF-65-AC6): two persons adding addenda to one record at once both store, with distinct sequence numbers: the record's row lock
        // orders them before the next number is read (the unique key stays the backstop)
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {row.Id} FOR UPDATE", ct);
        var seq = (await db.Set<PackRecordAddendum>().Where(a => a.PackRecordId == row.Id).MaxAsync(a => (int?)a.Seq, ct) ?? 0) + 1;
        var addendum = new PackRecordAddendum
        {
            Id = Ids.New(), PackRecordId = row.Id, Seq = seq, Kind = kind, FieldCode = fieldCode,
            OldValue = raw ? oldValue : oldValue is null ? null : JsonSerializer.Serialize(oldValue),
            NewValue = raw ? newValue : newValue is null ? null : JsonSerializer.Serialize(newValue), Reason = reason, CalcRunId = runId,
        };
        db.Add(addendum);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505", ConstraintName: Run9RecordValues.AddendumSeqUnique })
        {
            db.Entry(addendum).State = EntityState.Detached;
            throw new ConflictException("Another addendum was added at the same moment. Reload and try again.");
        }

        return addendum;
    }

    // ------------------------------------------------------------------------------------------------ reads

    public async Task<PackRecordView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var (row, type) = await VisibleAsync(id, track: false, ct, requirePackOn: false, ownerRead: true); // AM-09: readable while the pack is off; R6 F907 owner visible
        var view = await ViewAsync(row, type, ct);
        var ownerView = await OwnerViewAsync(type, ct);
        var masked = await MaskAsync(view with
        {
            Warnings = await WarningsAsync(row, type, ct), EligibleInspectorsApplicable = await EligibleInspectorsApplicableAsync(type, ct), // Run 12 R1c (S42): warnings on the detail
            OwnerView = ownerView, StatusLabel = StatusLabel(row, type),
            Signatures = ownerView ? [] : view.Signatures, // Run 12 R6b (F1016): an owner view carries no signature (its signature reads stay the 404)
        }, type, ct);
        await privacy.ViewedAsync(row, type, PackRecordPrivacy.ViaUi, ct); // Run 12 R6 (SAF-65 AC3, AC5): a non-owner read of an audit_reads type, last, in the read's unit of work
        return masked;
    }

    /// <summary>
    /// Run 12 R6b (R6-D3, F1017, RS identity): GET /pack-records/people?siteId=&amp;recordType= - the people a new or edited record's person
    /// fields offer at the site (<see cref="PackRecordPeople"/>: active, id and name only), to a staff caller holding pack_records.create or
    /// pack_records.edit at that site. A missing or unknown site, another organization's site, a site where the caller holds neither verb and
    /// an external account all answer the same unknown-site 404; then the type must be a pack record type on at the site and not hidden from
    /// the caller (else the unknown-type 404). A read: no audit row.
    /// </summary>
    public async Task<PackPeoplePage> SitePeopleAsync(Guid? siteId, string? recordType, CancellationToken ct = default)
    {
        if (siteId is not { } site || await access.ExternalAsync(ct) || !await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == site, ct)
            || !(await access.HasAsync(Actions.Create, site, ct) || await access.HasAsync(Actions.Edit, site, ct)))
            throw new NotFoundException("Site");
        var type = await catalog.ByCodeAsync(recordType, site, ct);
        if ((await visibility.HiddenTypesAsync(ct)).Contains(type.Code)) throw new NotFoundException(PackTypeCatalog.TypeEntity);
        return await WithCertificationAsync(await PackRecordPeople.AtSiteAsync(db, site, clock.UtcNow, ct), site, ct); // Run 14 R6 (REF-59-AC3): the badge
    }

    /// <summary>
    /// Run 12 R6b (R6-D3, F1017; the R5b F868 pattern): GET /pack-records/{id}/people - the people of the record's site for its person fields,
    /// to a caller the record's detail rule lets read it (the owner-visible exception is not honoured: an owner view is read-only, F1016);
    /// anyone else gets the unknown-id 404. A read: no audit row. Run 12 review fix L1 (rulings DR-11, F1040, RS identity): the caller also
    /// needs a write right on the record type at the record's site (pack_records.edit, create or sign); a view-only reader and an external
    /// account get the same unknown-id 404. L2/L3 (F1036): team-held roles count, the page says when the cap cut it, and the people already
    /// named on the record are always listed.
    /// </summary>
    public async Task<PackPeoplePage> RecordPeopleAsync(Guid id, CancellationToken ct = default)
    {
        var (row, type) = await PeopleRecordWithTypeAsync(id, ct);
        // Run 12 Gate 4 (CSE-33): a person named only in a field hidden from the caller is not listed
        return await WithCertificationAsync(await PackRecordPeople.AtSiteAsync(db, row.SiteId, clock.UtcNow, await PackRecordPeople.NamedOnAsync(db, row, await visibility.HiddenFieldsAsync(type.Code, ct), ct), ct), row.SiteId, ct);
    }

    /// <summary>
    /// Run 12 review fix L1 (DR-11, F1040): the record whose people a caller may read - the detail rule (<see cref="VisibleAsync"/>) and a write
    /// right on the record type at its site (pack_records.edit, create or sign), never an external account; else the unknown-id 404.
    /// </summary>
    internal async Task<(PackRecord Row, RecordType Type)> PeopleRecordWithTypeAsync(Guid id, CancellationToken ct)
    {
        var (row, type) = await VisibleAsync(id, track: false, ct, requirePackOn: false);
        if (await access.ExternalAsync(ct)) throw new NotFoundException(Entity);
        foreach (var verb in PeopleWriteRights)
        {
            if (await access.HasAsync(verb, row.SiteId, ct)) return (row, type);
        }

        throw new NotFoundException(Entity);
    }

    /// <summary>Run 12 review fix L1 (DR-11): the write rights on a pack record type that open its people reads.</summary>
    private static readonly string[] PeopleWriteRights = [Actions.Edit, Actions.Create, Actions.Sign];

    /// <summary>The stored fields overlaid with the field_change addenda in order (the effective record, PEN-13-AC6).</summary>
    public async Task<PackRecordView> EffectiveAsync(Guid id, CancellationToken ct = default)
    {
        var (row, type) = await VisibleAsync(id, track: false, ct, requirePackOn: false, ownerRead: true); // AM-09: readable while the pack is off; R6 F907 owner visible
        var view = await ViewAsync(row, type, ct);
        var ownerView = await OwnerViewAsync(type, ct);
        var masked = await MaskAsync(view with
        {
            Fields = await EffectiveFieldsAsync(row, ct), Warnings = await WarningsAsync(row, type, ct), EligibleInspectorsApplicable = await EligibleInspectorsApplicableAsync(type, ct),
            OwnerView = ownerView, StatusLabel = StatusLabel(row, type),
            Signatures = ownerView ? [] : view.Signatures, // Run 12 R6b (F1016): an owner view carries no signature (its signature reads stay the 404)
        }, type, ct);
        await privacy.ViewedAsync(row, type, PackRecordPrivacy.ViaUi, ct); // Run 12 R6 (SAF-65 AC3): the effective record is a detail read too
        return masked;
    }

    /// <summary>
    /// Run 12 review fix I5 (fixitems_r6b 5, ruling F1034, RS incident privacy): a sub-read that returns record content (entries, links,
    /// signatures, signature slots) writes the records.packrecord.viewed row exactly as the detail read does (via ui; one row per call, the creator
    /// and system jobs skipped, fail closed 500 audit_write_failed), last, in the read's unit of work.
    /// </summary>
    internal Task SubReadViewedAsync(PackRecord row, RecordType type, CancellationToken ct) => privacy.ViewedAsync(row, type, PackRecordPrivacy.ViaUi, ct);

    /// <summary>Run 12 Gate 4 (CSE-13, CSE-25): the caller's hidden record types and the fields of a type hidden from the caller (the sub-reads mask by them).</summary>
    internal Task<IReadOnlySet<string>> HiddenTypesAsync(CancellationToken ct) => visibility.HiddenTypesAsync(ct);

    internal Task<IReadOnlySet<string>> HiddenFieldsAsync(string typeCode, CancellationToken ct) => visibility.HiddenFieldsAsync(typeCode, ct);

    /// <summary>
    /// Run 12 R6b (F1016, RS privacy): true when the caller reads the record through the owner-visible exception alone - the type is hidden from
    /// them, so the read only passed <see cref="VisibleAsync"/> as the creator. A reader the visibility rule names (also a creator) gets false.
    /// The owner view is read-only on the record's own fields; the slot, signature, entry, link and retention reads keep the unknown-id 404.
    /// </summary>
    private async Task<bool> OwnerViewAsync(RecordType type, CancellationToken ct) => (await visibility.HiddenTypesAsync(ct)).Contains(type.Code);

    /// <summary>Run 12 R6b (F1016): the label of the record's status in the type's status list (the code when the list does not name it).</summary>
    private static string StatusLabel(PackRecord row, RecordType type) => PackRecordFields.Shape(type).Status(row.Status)?.Label ?? row.Status;

    /// <summary>
    /// Run 12 RF D (Developer O-1): whether the eligible-inspectors read applies to records of the type. Review fix cluster F (fixitems_r3b 3):
    /// asked of the read itself (the record types GET /pack-records/{id}/eligible-inspectors serves, registered by it), not guessed from slot
    /// rules or requirements, so it is true exactly where that read answers. Carried on the single-record answers (GET /pack-records/{id} and
    /// the effective record). No record type code here.
    /// </summary>
    private Task<bool> EligibleInspectorsApplicableAsync(RecordType type, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(inspectorReads.Any(r => r.Serves(type)));
    }

    public Task<IReadOnlyList<PackRecordView>> ListAsync(string? typeCode, string? status, Guid? siteId, int page, int size, CancellationToken ct = default) =>
        ListAsync(typeCode, status, siteId, page, size, null, null, null, ct);

    /// <summary>
    /// Run 9 R4 (PEN-32-AC2, AC3; PEN-33-AC6): the list without the record types hidden from the caller and, for an external read account, only its
    /// sites, types and record dates; <paramref name="search"/> matches the title; <paramref name="field"/> = <paramref name="value"/> filters a
    /// field of the type (an unknown or hidden field answers 422 unknown_field alike). Every filter and the page are applied in the query.
    /// </summary>
    public async Task<IReadOnlyList<PackRecordView>> ListAsync(string? typeCode, string? status, Guid? siteId, int page, int size, string? search, string? field, string? value,
        CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        var hiddenTypes = await visibility.HiddenTypesAsync(ct);
        // Run 12 R6 (F907, SAF-65e): a hidden type whose rule is owner visible lists the caller's own records only (created_by), nobody else's
        var ownerTypes = await visibility.OwnerVisibleTypesAsync(ct);
        var types = (await catalog.AllAsync(ct)).Where(t => !hiddenTypes.Contains(t.Code) || ownerTypes.Contains(t.Code)).ToDictionary(t => t.Id);
        var typeIds = types.Keys.ToList();
        var ownerTypeIds = types.Values.Where(t => hiddenTypes.Contains(t.Code)).Select(t => t.Id).ToList();
        var me = access.ActorId;
        var q = db.Set<PackRecord>().AsNoTracking().Where(r => typeIds.Contains(r.RecordTypeId) && (!ownerTypeIds.Contains(r.RecordTypeId) || r.CreatedBy == me));
        if (await access.ExternalReadAccountAsync(ct) is { } external)
        {
            if (external.Status != R3Values.AccountActive || external.ExpiresAt <= clock.UtcNow) return [];
            var codes = external.RecordTypeCodes ?? [];
            var allowedTypes = types.Values.Where(t => codes.Contains(t.Code)).Select(t => t.Id).ToList();
            q = q.Where(r => allowedTypes.Contains(r.RecordTypeId)).Where(await RecordDatesAsync(external, ct));
        }

        if (Clean(field) is { } fieldCode)
        {
            var shapeType = string.IsNullOrWhiteSpace(typeCode) ? null : types.Values.FirstOrDefault(t => t.Code == typeCode.Trim());
            var hiddenFields = shapeType is null ? new HashSet<string>() : await visibility.HiddenFieldsAsync(shapeType.Code, ct);
            // Run 12 review fix I3 (fixitems_r6b 3): a detail_only field of any of the type's layouts is not a list filter (no exact-match oracle on
            // text the list never shows, read without its viewed row): refused like an unknown field
            if (shapeType is null || hiddenFields.Contains(fieldCode) || PackRecordFields.Shape(shapeType).Fields.All(f => f.Code != fieldCode)
                || PackRecordPrivacy.DetailOnlyFieldsOfAnyLayout(shapeType).Contains(fieldCode))
                throw new CodedException(422, VisibilityCodes.UnknownField, VisibilityCodes.UnknownFieldText(fieldCode));
            var match = JsonSerializer.Serialize(new Dictionary<string, string?> { [fieldCode] = value });
            q = q.Where(r => EF.Functions.JsonContains(r.Fields, match));
        }

        if (Clean(search) is { } text)
        {
            var pattern = "%" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            q = q.Where(r => EF.Functions.ILike(r.Title, pattern, "\\"));
        }

        if (sites is not null) q = q.Where(r => sites.Contains(r.SiteId));
        // Run 9 R3 (PEN-25-AC1, D10): a sign-only person sees only the records with a slot assigned to them
        if (await access.SignOnlyAsync(ct))
        {
            if (!await access.SignOnlyActiveAsync(clock.UtcNow, ct)) return [];
            var assigned = db.Set<RecordSlotAssignment>().AsNoTracking().Where(a => a.AssignedUserId == me && a.WithdrawnAt == null).Select(a => a.PackRecordId);
            q = q.Where(r => assigned.Contains(r.Id));
        }

        if (siteId is { } s) q = q.Where(r => r.SiteId == s);
        if (!string.IsNullOrWhiteSpace(typeCode))
        {
            var ids = types.Values.Where(t => t.Code == typeCode.Trim()).Select(t => t.Id).ToList();
            q = q.Where(r => ids.Contains(r.RecordTypeId));
        }

        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status.Trim());
        // Run 9 R7 (AM-09, PEN-52; supersedes R-FIX2 R2-8): a switch-off never hides retained records, so the list no longer filters by the pack
        // switches (visibility, site, sign-only and external-account rules above are unchanged)
        size = Math.Clamp(size, 1, ListMax); // Run 9 R3-FIX Y2: a page size of 0 or less is read as 1
        var pageRows = await q.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Skip((Math.Max(page, 1) - 1) * size).Take(size).ToListAsync(ct);
        var result = new List<PackRecordView>();
        // Run 12 R6 (SAF-65 K-PRV2): a list row never carries the layout's detail_only fields, for every viewer (the detail read does)
        foreach (var r in pageRows) result.Add(PackRecordPrivacy.ListRow(await MaskAsync(Bare(r, types[r.RecordTypeId]), types[r.RecordTypeId], ct), types[r.RecordTypeId], r.LayoutVersion));
        return result;
    }

    // ------------------------------------------------------------------------------------------------ Run 9 R4 visibility and external read scope

    /// <summary>PEN-32-AC3: the fields (and field addenda) hidden from the caller are absent from the view.</summary>
    private async Task<PackRecordView> MaskAsync(PackRecordView view, RecordType type, CancellationToken ct)
    {
        var hidden = await visibility.HiddenFieldsAsync(type.Code, ct);
        if (hidden.Count == 0) return view;
        var fields = view.Fields.Where(f => !hidden.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        return view with
        {
            Fields = fields, Addenda = [.. view.Addenda.Where(a => a.FieldCode is null || !hidden.Contains(a.FieldCode))],
            Layout = PackRecordFields.WithoutFields(view.Layout, hidden), // Run 12 R1f (LV4): hidden from layout.fields as from fields
        };
    }

    /// <summary>A hidden field answers exactly as an unknown field (fields_invalid, "is not a field of this record type").</summary>
    private async Task RefuseHiddenAsync(RecordType type, IEnumerable<string> codes, CancellationToken ct)
    {
        var hidden = await visibility.HiddenFieldsAsync(type.Code, ct);
        if (hidden.Count == 0) return;
        foreach (var k in codes)
        {
            if (hidden.Contains(k)) throw PackRecordFields.Invalid($"{k} is not a field of this record type.");
        }
    }

    /// <summary>PEN-33-AC6: an external read account reaches a record of its sites and types whose record date (the site-local date of created_at) is in range.</summary>
    private async Task<bool> ExternalReadAllowsAsync(PackRecord row, RecordType type, CancellationToken ct)
    {
        if (await access.ExternalReadAccountAsync(ct) is not { } a) return true;
        if (a.Status != R3Values.AccountActive || a.ExpiresAt <= clock.UtcNow) return false;
        if (!(a.SiteIds ?? []).Contains(row.SiteId) || !(a.RecordTypeCodes ?? []).Contains(type.Code)) return false;
        var day = SiteDateMath.ToSiteLocalDate(row.CreatedAt, await siteSchedule.ZoneAtAsync(row.SiteId, row.CreatedAt, ct));
        return day >= a.DateFrom && day <= a.DateTo;
    }

    /// <summary>
    /// r =&gt; (site 1 and created in its local date range) or (site 2 ...); false when the account names no site. Run 9 R4-FIX2 R4-5: the record
    /// date is the site-local date of created_at in the zone of the site AT created_at (the detail rule, ExternalReadAllowsAsync), so the range is
    /// cut into the site's zone-history segments (the zone in force is constant between two history starts) and each segment's window is the
    /// account's local date range in that segment's zone, clipped to the segment. Every filter and the page stay in the query.
    /// </summary>
    private async Task<System.Linq.Expressions.Expression<Func<PackRecord, bool>>> RecordDatesAsync(ExternalAccount a, CancellationToken ct)
    {
        var r = System.Linq.Expressions.Expression.Parameter(typeof(PackRecord), "r");
        System.Linq.Expressions.Expression body = System.Linq.Expressions.Expression.Constant(false);
        foreach (var site in a.SiteIds ?? [])
        {
            var starts = await db.Set<SiteTimeZoneHistory>().AsNoTracking().Where(h => h.SiteId == site).Select(h => h.EffectiveFrom).Distinct().OrderBy(x => x).ToListAsync(ct);
            var bounds = new List<DateTimeOffset?> { null };
            bounds.AddRange(starts.Select(x => (DateTimeOffset?)x));
            for (var i = 0; i < bounds.Count; i++)
            {
                var segStart = bounds[i];
                var segEnd = i + 1 < bounds.Count ? bounds[i + 1] : null;
                // before the first history row no row is in force: ZoneAtAsync answers the site's current zone (the same rule as the detail)
                var zone = SiteDateMath.ResolveZone(await siteSchedule.ZoneAtAsync(site, segStart ?? DateTimeOffset.MinValue, ct));
                var from = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(a.DateFrom!.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
                var to = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(a.DateTo!.Value.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
                var lo = segStart is { } ss && ss > from ? ss : from;
                var hi = segEnd is { } se && se < to ? se : to;
                if (lo >= hi) continue;
                var s = site;
                System.Linq.Expressions.Expression<Func<PackRecord, bool>> one = x => x.SiteId == s && x.CreatedAt >= lo && x.CreatedAt < hi;
                body = System.Linq.Expressions.Expression.OrElse(body, Microsoft.EntityFrameworkCore.Query.ReplacingExpressionVisitor.Replace(one.Parameters[0], r, one.Body));
            }
        }

        return System.Linq.Expressions.Expression.Lambda<Func<PackRecord, bool>>(body, r);
    }

    // ------------------------------------------------------------------------------------------------ support

    /// <summary>
    /// The record if it exists in the organization and is at one of the caller's view sites; for a change (<paramref name="requirePackOn"/>) its pack
    /// must also be on at its site; else the unknown-id 404. Run 9 R7 (AM-09, PEN-52): a switch-off never hides retained records, so the reads
    /// (detail, effective view, signatures, slots, pending signers) pass false and stay available while the pack is off.
    /// </summary>
    /// <remarks>
    /// Run 12 R6 (F907, SAF-65e): <paramref name="ownerRead"/> (the detail and effective reads only) lets the creator read their own record of
    /// a type hidden from them whose visible_only rule is owner visible; every change, link, signature and other read keeps the hidden-type 404.
    /// </remarks>
    /// <summary>
    /// pack_records.view at the record's site, or (Run 14 R4, REF-42-AC6; layout access block) the layout's view_verb at the site: a pack whose
    /// people act through their own area reads its records without a pack_records grant. Data, never a pack branch.
    /// </summary>
    internal async Task<bool> ViewAllowedAsync(PackRecord row, RecordType type, CancellationToken ct)
    {
        if (await access.HasAsync(Actions.View, row.SiteId, ct)) return true;
        return PackLayout.Of(type, row.LayoutVersion)?.AccessViewVerb is { } verb && await HasVerbAsync(verb, row.SiteId, ct);
    }

    /// <summary>Run 14 R4: an area.verb at the site (a system job holds every verb).</summary>
    internal async Task<bool> HasVerbAsync(string areaVerb, Guid siteId, CancellationToken ct)
    {
        var dot = areaVerb.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 && await access.HasInAreaAsync(areaVerb[..dot], areaVerb[(dot + 1)..], siteId, ct);
    }

    internal async Task<(PackRecord Row, RecordType Type)> VisibleAsync(Guid id, bool track, CancellationToken ct, bool requirePackOn = true, bool ownerRead = false)
    {
        var q = track ? db.Set<PackRecord>() : db.Set<PackRecord>().AsNoTracking();
        var row = await q.SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity);
        var type = await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == row.RecordTypeId, ct);
        if (type?.PackCode is null || (requirePackOn && !await catalog.PackOnAsync(type.PackCode, row.SiteId, ct)) || !await ViewAllowedAsync(row, type, ct))
            throw new NotFoundException(Entity);
        // Run 9 R4 (PEN-32-AC1, PEN-33-AC6): a record type hidden from the caller, and a record outside an external read account's scope, look absent
        if (((await visibility.HiddenTypesAsync(ct)).Contains(type.Code)
             && !(ownerRead && row.CreatedBy == access.ActorId && (await visibility.OwnerVisibleTypesAsync(ct)).Contains(type.Code)))
            || !await ExternalReadAllowsAsync(row, type, ct)) throw new NotFoundException(Entity);
        // Run 9 R3 (PEN-25-AC1, AC3; D10): a sign-only person reaches only a record with a slot assigned to them (else the unknown-id 404)
        if (await access.SignOnlyAsync(ct)
            && (!await access.SignOnlyActiveAsync(clock.UtcNow, ct)
                || !await db.Set<RecordSlotAssignment>().AsNoTracking().AnyAsync(a => a.PackRecordId == id && a.AssignedUserId == access.ActorId && a.WithdrawnAt == null, ct)))
            throw new NotFoundException(Entity);
        return (row, type);
    }

    /// <summary>
    /// Run 9 Gate 4 review R1-4: the ids of <paramref name="ids"/> the caller may read, by the detail rule of <see cref="VisibleAsync"/> with
    /// requirePackOn false (AM-09), set-based: the rows, their types, the hidden types and the sign-only assignments are read once for the set.
    /// A hidden, out-of-scope or unknown id is absent alike; nothing is thrown per id.
    /// </summary>
    internal async Task<IReadOnlySet<Guid>> VisibleIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        var result = new HashSet<Guid>();
        if (wanted.Count == 0) return result;
        var rows = await db.Set<PackRecord>().AsNoTracking().Where(r => wanted.Contains(r.Id)).ToListAsync(ct);
        if (rows.Count == 0) return result;
        var typeIds = rows.Select(r => r.RecordTypeId).Distinct().ToList();
        var types = await db.Set<RecordType>().AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var hiddenTypes = await visibility.HiddenTypesAsync(ct);
        HashSet<Guid>? assigned = null;
        if (await access.SignOnlyAsync(ct))
        {
            if (!await access.SignOnlyActiveAsync(clock.UtcNow, ct)) return result;
            var me = access.ActorId;
            var found = rows.Select(r => r.Id).ToList();
            assigned = (await db.Set<RecordSlotAssignment>().AsNoTracking().Where(a => found.Contains(a.PackRecordId) && a.AssignedUserId == me && a.WithdrawnAt == null)
                .Select(a => a.PackRecordId).ToListAsync(ct)).ToHashSet();
        }

        foreach (var row in rows)
        {
            if (!types.TryGetValue(row.RecordTypeId, out var type) || type.PackCode is null || hiddenTypes.Contains(type.Code)) continue;
            if (!await access.HasAsync(Actions.View, row.SiteId, ct) || !await ExternalReadAllowsAsync(row, type, ct)) continue; // both cached per request
            if (assigned is not null && !assigned.Contains(row.Id)) continue;
            result.Add(row.Id);
        }

        return result;
    }

    internal async Task EnsureAsync(string action, Guid siteId, CancellationToken ct)
    {
        if (!await access.HasAsync(action, siteId, ct)) throw new ForbiddenException("You cannot do this to pack records at this site.");
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Changed();
        }
    }

    private static ConflictException Changed(int? current = null) =>
        new("The record was changed by someone else. Reload and try again.", current is { } v ? new Dictionary<string, object?> { ["rowVersion"] = v } : null);

    private async Task<Dictionary<string, string?>> EffectiveFieldsAsync(PackRecord row, CancellationToken ct)
    {
        var fields = PackRecordFields.Read(row.Fields);
        var changes = await db.Set<PackRecordAddendum>().AsNoTracking().Where(a => a.PackRecordId == row.Id && a.Kind == PackAddendumKinds.FieldChange).OrderBy(a => a.Seq)
            .ToListAsync(ct);
        foreach (var a in changes) fields[a.FieldCode!] = a.NewValue is null ? null : JsonSerializer.Deserialize<string?>(a.NewValue);
        return fields;
    }

    private PackRecordView Bare(PackRecord r, RecordType t) => new(r.Id, t.Code, t.Name, r.SiteId, r.AssetId, r.LocationNodeId, r.Title, r.Status, PackRecordFields.Read(r.Fields),
        r.RecordVersion, r.RowVersion, r.ClosedAt, r.ClosedBy, r.SealedRegulated, t.Regulated, r.CreatedAt, r.UpdatedAt, [], [], r.LayoutVersion, r.LockedAt);

    private async Task<PackRecordView> ViewAsync(PackRecord r, RecordType t, CancellationToken ct)
    {
        var stored = await db.Set<PackRecord>().AsNoTracking().SingleAsync(x => x.Id == r.Id, ct);
        var signatures = await db.Set<RecordSignature>().AsNoTracking().Where(s => s.PackRecordId == r.Id).OrderBy(s => s.SignedAt).ThenBy(s => s.Id).ToListAsync(ct);
        var (fields, notes) = await FollowUpOverlayAsync(stored, t, ct);
        // Run 14 R5 (REF-57-AC4): a signature given through a sign-only external account reads as such
        var signerIds = signatures.Select(s => s.SignerUserId).Distinct().ToList();
        var external = signerIds.Count == 0 ? new HashSet<Guid>()
            : (await db.Set<ExternalAccount>().AsNoTracking().Where(a => signerIds.Contains(a.UserId) && a.Kind == R3Values.SignOnlyKind).Select(a => a.UserId).ToListAsync(ct)).ToHashSet();
        return Bare(stored, t) with
        {
            Addenda = (await AddendaAsync([r.Id], ct))[r.Id],
            Signatures = signatures.Select(s => SignatureView(s, stored.RecordVersion) with { SignerKind = external.Contains(s.SignerUserId) ? "external sign-only" : null }).ToList(),
            // Run 12 R1f (F629, LV2): the record's own layout version; warning rules naming a type hidden from the caller are left out (PEN-32-AC2)
            Layout = await privacy.WithListValuesAsync( // Run 12 R6 screens (F1006): a list field carries its values (a held deactivated code reads by its label)
                PackLayoutJson.WithoutRulesOf(PackRecordFields.LayoutView(t, stored.LayoutVersion, new HashSet<string>()), await visibility.HiddenTypesAsync(ct)), ct),
            Fields = fields ?? PackRecordFields.Read(stored.Fields), FollowUpNotes = notes,
            OutsideSignatures = await OutsideSignaturesAsync(stored, t, ct), // Run 15 R4 (REC-52, RC4)
        };
    }

    /// <summary>
    /// Run 15 R4 (REC-52, RC4; spec Pack D R4 4.6 item 3): the register documents linked to the record with role outside_signature_scan (link kind
    /// document, not ended), each with the label of the record's layout (outside_signature_label) or the default negation text. An attachment,
    /// never a signature: it is not in the signature list and never counted.
    /// </summary>
    internal async Task<IReadOnlyList<PackOutsideSignatureView>> OutsideSignaturesAsync(PackRecord row, RecordType type, CancellationToken ct)
    {
        var links = await (from l in db.Set<PackRecordLink>().AsNoTracking()
                           join d in db.Set<Document>().AsNoTracking() on l.TargetId equals d.Id into docs
                           from d in docs.DefaultIfEmpty()
                           where l.PackRecordId == row.Id && l.Role == PackOutsideSignatureLabel.Role && l.EndedAt == null && l.LinkKind == Run12SafetyValues.LinkDocument
                           orderby l.CreatedAt, l.Id
                           select new { l.Id, l.TargetId, Title = d == null ? null : d.Title, l.CreatedAt }).ToListAsync(ct);
        if (links.Count == 0) return [];
        var label = PackOutsideSignatureLabel.For((string?)PackLayout.Of(type, row.LayoutVersion)?.Json[PackOutsideSignatureLabel.LayoutKey]);
        return [.. links.Select(l => new PackOutsideSignatureView(l.Id, l.TargetId, l.Title, label, l.CreatedAt))];
    }

    /// <summary>
    /// Run 12 R6 (SAF-07 AC3): the interval follow-ups of the record's layout as the reads show them: the result field (reassess_by) carries the
    /// due date of the task the follow-up opened (derived at read: a locked record's stored fields never change); a locked record whose follow-up
    /// opened no task (the organization value is not set) carries the layout's not-set text. Nothing for a layout without interval follow-ups.
    /// </summary>
    private async Task<(Dictionary<string, string?>? Fields, IReadOnlyList<string>? Notes)> FollowUpOverlayAsync(PackRecord row, RecordType type, CancellationToken ct)
    {
        if (row.LayoutVersion is not { } version) return (null, null);
        var rules = PackIntervalFollowUp.Of(PackRecordFields.Layout(type, version));
        if (rules.Count == 0) return (null, null);
        var fields = PackRecordFields.Read(row.Fields);
        var notes = new List<string>();
        foreach (var f in rules)
        {
            var source = f.SourceRef(row.Id);
            var due = await db.Set<ReviewTask>().AsNoTracking().Where(x => x.SourceEventRef == source && x.SubjectId == row.Id).OrderBy(x => x.CreatedAt)
                .Select(x => x.DueOn).FirstOrDefaultAsync(ct);
            if (due is { } d)
            {
                if (f.ResultField is { } rf) fields[rf] = d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            }
            else if (row.LockedAt is not null && f.NotSetText is { } text)
            {
                notes.Add(text);
            }
        }

        return (fields, notes.Count == 0 ? null : notes);
    }

    /// <summary>
    /// Run 12 R6 (SAF-07 AC6, SAF-68 AC4; K-PPE4, K-RET3, F912): the retention status of one pack record (GET /pack-records/{id}/retention), under
    /// the record's own visibility (the unknown-id 404 otherwise, the same body for an unknown, a hidden and another organization's id): its
    /// stamp (retain-until and status) when stamped; otherwise, for a type without a period (no applicable policy: "none stated" or keep), the
    /// text "No period stated by the source; kept until you set one" and no date; otherwise "Not stamped yet" (the anchor event has not happened).
    /// </summary>
    public async Task<PackRetentionStatusView> RetentionAsync(Guid id, CancellationToken ct = default)
    {
        var (row, type) = await VisibleAsync(id, track: false, ct, requirePackOn: false);
        var stamp = await db.Set<RetentionStamp>().AsNoTracking().Where(s => s.RecordTypeId == type.Id && s.RecordId == row.Id).SingleOrDefaultAsync(ct);
        // Run 13 R3 (FLT-21, FLT-22): the clock slots of the record (slot policies); a missing anchor is "no end date"
        var slotted = await ((IRetentionSlots)services.GetService(typeof(IRetentionSlots))!).SlotsAsync(type.Code, row.Id, ct);
        IReadOnlyList<RetentionSlotView>? slots = slotted.SlotPoliciesApply ? slotted.Slots : null;
        if (stamp is not null)
            return new PackRetentionStatusView(row.Id, type.Code, stamp.RetainUntil == RetentionStamper.NeverEligible ? null : stamp.RetainUntil, stamp.Status,
                stamp.RetainUntil == RetentionStamper.NeverEligible ? PackRetentionTexts.KeptNever : $"Kept until {stamp.RetainUntil:yyyy-MM-dd}", slots)
            {
                // Run 15 R8 (FDA-49-AC1): the citation of the policy that set the date, shown beside it
                Citation = await db.Set<RetentionPolicy>().AsNoTracking().Where(p => p.Id == stamp.PolicyId).Select(p => p.SourceCitation).SingleOrDefaultAsync(ct),
            };
        // Run 15 Gate 4 (D22, FDA-49-AC1): every applicable slot has its end date but the daily pass has not stamped yet: the computed end (the pass's
        // rule) with the citation of the policy that sets it; "No end date" only while a slot really lacks its anchor. A read never writes a stamp.
        if (slotted.SlotPoliciesApply && slotted.ComputedRetainUntil is { } computed)
            return new PackRetentionStatusView(row.Id, type.Code, computed, PackRetentionTexts.ComputedStatus, PackRetentionTexts.Computed, slots)
            {
                Citation = slotted.ComputedPolicyId is { } pid
                    ? await db.Set<RetentionPolicy>().AsNoTracking().Where(p => p.Id == pid).Select(p => p.SourceCitation).SingleOrDefaultAsync(ct)
                    : null,
            };
        if (slotted.SlotPoliciesApply) return new PackRetentionStatusView(row.Id, type.Code, null, PackRetentionTexts.PendingStatus, PackRetentionTexts.NoEndDate, slots);
        var today = await SiteTodayAsync(row.SiteId, ct);
        var policy = await RetentionStamper.LongestApplicableAsync(db, type.Id, today, ct);
        return policy is null
            ? new PackRetentionStatusView(row.Id, type.Code, null, PackRetentionTexts.KeepStatus, PackRetentionTexts.NoneStated)
            : new PackRetentionStatusView(row.Id, type.Code, null, PackRetentionTexts.PendingStatus, PackRetentionTexts.NotStamped);
    }

    private async Task<Dictionary<Guid, List<PackAddendumView>>> AddendaAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var rows = await db.Set<PackRecordAddendum>().AsNoTracking().Where(a => ids.Contains(a.PackRecordId)).OrderBy(a => a.Seq).ToListAsync(ct);
        var users = rows.Select(a => a.CreatedBy).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => users.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return ids.ToDictionary(id => id, id => rows.Where(a => a.PackRecordId == id).Select(a => new PackAddendumView(a.Id, a.Seq, a.Kind, a.FieldCode, Text(a.OldValue), Text(a.NewValue),
            a.Reason, a.CalcRunId, a.CreatedBy, names.GetValueOrDefault(a.CreatedBy), a.CreatedAt)).ToList());
    }

    private static string? Text(string? json) => json is null ? null : JsonSerializer.Deserialize<string?>(json);

    /// <summary>R-FIX2 R2-9: signedVersionCurrent is true while the record is still at the version that was signed.</summary>
    private static PackSignatureView SignatureView(RecordSignature s, int currentVersion) =>
        new(s.Id, s.RecordVersion, s.Level, s.AuthMethod, s.HashAlg, s.Meaning, s.SignedAt, s.SignerUserId, s.SignerNamePrinted, s.RecordVersion == currentVersion)
        {
            MeaningLabel = s.MeaningLabel ?? s.Meaning, // Run 15 R1 (REC-05): the stored snapshot (the stored meaning text of a row signed before M264)
        };

    /// <summary>R-FIX2 R2-1: the site's zone in force now (a future-dated changed zone comes into force on its date, PEN-17).</summary>
    private async Task<string> ZoneAsync(Guid siteId, CancellationToken ct) => await siteSchedule.ZoneAtAsync(siteId, clock.UtcNow, ct);

    private Task<DateOnly> OrgTodayAsync(CancellationToken ct) => BusinessDate.DateOfAsync(db, clock.UtcNow, ct);

    /// <summary>Run 12 R1b (spec 2.3.5): the layout of the type in force on the site-local date of now; null when the type has none in force.</summary>
    internal async Task<int?> LayoutInForceAsync(RecordType type, Guid siteId, CancellationToken ct)
    {
        var versions = PackRecordFields.LayoutVersions(type);
        if (versions.Count == 0) return null;
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleAsync(ct);
        return LayoutVersionResolver.InForce(versions, SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone));
    }

    internal async Task<Guid?> SiteOfAssetAsync(Guid assetId, CancellationToken ct) =>
        await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => (Guid?)a.LocationId).SingleOrDefaultAsync(ct) is { } loc ? await SiteOfLocationAsync(loc, ct) : null;

    private async Task<Guid?> SiteOfLocationAsync(Guid locationId, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT r.id AS "Value" FROM app.location_closure c JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
            WHERE c.descendant_id = {locationId}
            """).Select(g => (Guid?)g).FirstOrDefaultAsync(ct);

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>The addendum kinds of app.pack_record_addendum (M089).</summary>
public static class PackAddendumKinds
{
    public const string FieldChange = "field_change";
    public const string Note = "note";
    public const string CalcRecompute = "calc_recompute";
}
