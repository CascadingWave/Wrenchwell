using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using RV = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantValues;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R1 (REF-09, REF-10; RR5, RR6, RR28; spec R1 2.2, 3.4, 4.5): the ONE writer of app.refrigerant_transaction (quick add, accepted imports
/// and the R2 correction flow call it and never insert themselves). Person-only; refrigerant.create at the appliance's site; the pack on at the
/// site (409 pack_not_active); exact pounds (never rounded); the occurred-at checked against the DB clock (late reason, future tolerance); the
/// appliance snapshot and full charge as of the site-local service date (a blank charge is unknown and never blocks recording); a minimal
/// appliance created inline in the same unit of work (REF-10). Every problem is listed in one 422; nothing is written then. A replay of the
/// same operation id returns the first row (200); the same id with another body is 409 operation_key_reused.
/// </summary>
public sealed class RefrigerantTransactionService(AppDbContext db, RefrigerantAccess access, ApplianceReads appliances, IAuditWriter audit, IActorContext actor,
    IPackActivityGuard packGuard, IAssetQuickCreate assetCreate, RefrigerantStamps stamps, IEnumerable<IRefrigerantTransactionPreInsert> preInserts,
    IEnumerable<IRefrigerantTransactionObserver> observers, IClock clock, Wrenchwell.Modules.Retention.Contracts.IRetentionStamper retention,
    RefrigerantPostOutcome? outcome = null)
{
    public const string EntityName = "Refrigerant transaction";
    public const string Route = "POST /refrigerant/transactions";

    // pack settings (content data, protected; spec R1 5.2)
    public const string LateMarginSetting = "refrigerant.late_margin_minutes";
    public const string FutureToleranceSetting = "refrigerant.future_tolerance_minutes";

    // pack lists of the parts serviced (content data)
    public const string PartsList = "refrigerant_serviced_parts";
    public const string ServiceTypesList = "refrigerant_service_types";

    public Task<PostedRefrigerantTransaction> PostAsync(PostRefrigerantTransaction body, CancellationToken ct = default) => PostCoreAsync(body, null, ct);

    /// <summary>Run 14 R2 (REF-14): the corrected entry of a correction names the row it corrects (the correction flow is the only caller).</summary>
    public Task<PostedRefrigerantTransaction> PostCorrectionAsync(PostRefrigerantTransaction body, Guid correctsId, CancellationToken ct = default) => PostCoreAsync(body, correctsId, ct);

    private async Task<PostedRefrigerantTransaction> PostCoreAsync(PostRefrigerantTransaction body, Guid? correctsId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(body);
        await access.EnsurePersonAsync(Route, RefrigerantEntityTypes.Transaction, body.Id ?? body.ApplianceId ?? Guid.Empty, ct);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var opKey = actor.ClientOperationKey is { Length: >= 8 and <= 100 } k ? k : null;

        // replay: the same operation id (or client id) returns the first row; another body under it is a conflict
        var prior = opKey is null ? null : await db.Set<RefrigerantTransaction>().AsNoTracking().SingleOrDefaultAsync(t => t.OperationKey == opKey, ct);
        if (prior is null && body.Id is { } cid) prior = await db.Set<RefrigerantTransaction>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == cid, ct);
        if (prior is not null) return await ReplayAsync(prior, body, ct);

        var errors = new Dictionary<string, string[]>();
        if (body.Id is { } clientId && !Ids.IsVersion7(clientId)) errors["id"] = ["Use a version 7 UUID for a client-generated id."];

        // ---- quantity (exact, never rounded)
        var q = RefrigerantQuantity.Convert(body.QuantityPounds, body.EnteredPounds, body.EnteredOunces);
        if (!q.Ok)
        {
            errors[body.QuantityPounds is not null ? "quantityPounds" : body.EnteredPounds is not null || body.EnteredOunces is not null ? "enteredOunces" : "quantity"] = [q.Problem switch
            {
                RefrigerantCodes.QuantityNotExact => "The pounds must be exact to four places: 0.5 oz is 0.03125 lb; enter whole ounces or pounds to four places.",
                RefrigerantCodes.OuncesOutOfRange => "Ounces run from 0 to 15.9999; enter 16 or more as pounds.",
                RefrigerantCodes.QuantityAmbiguous => "Give the quantity once: pounds, or pounds and ounces.",
                _ => "Give a quantity greater than zero.",
            }];
            errors["quantity.code"] = [q.Problem!];
        }

        // ---- direction and type
        var direction = body.Direction?.Trim();
        if (direction is null || !RV.Directions.Contains(direction)) errors["direction"] = ["Choose add, recover or disposal_removal."];
        var type = body.RefrigerantType?.Trim();
        if (string.IsNullOrEmpty(type) || type.Length > 60) errors["refrigerantType"] = ["Give the refrigerant type (1 to 60 characters)."];

        // ---- the person performing (default the poster): an unknown or inactive user is a listed problem (REF-09-AC1)
        // Run 14 R6 (REF-60-AC5, REF-63-AC5): a performer or supervisor unknown to the organization (another organization's id reads the same) is the
        // unknown 404 with nothing saved; a known but inactive person stays a listed problem (REF-09-AC1)
        var performerId = body.PerformedByUserId ?? actor.ActorId;
        if (body.PerformedByUserId is { } pid)
        {
            await stamps.EnsurePersonAsync(pid, ct);
            if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == pid && u.Status == "active", ct)) errors["performedByUserId"] = ["Choose an active person of the organization."];
        }

        if (body.SupervisorUserId is { } sup)
        {
            await stamps.EnsurePersonAsync(sup, ct);
            if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == sup && u.Status == "active", ct)) errors["supervisorUserId"] = ["Choose an active person of the organization."];
        }

        // ---- the appliance: an existing one XOR a minimal one created inline (REF-10)
        ApplianceReads.ApplianceFacts? appliance = null;
        Guid siteId = Guid.Empty;
        string zone = string.Empty;
        if ((body.ApplianceId is null) == (body.NewAppliance is null))
        {
            errors["applianceId"] = ["Choose an existing appliance or name a new one (one of the two)."];
            throw new ValidationException(errors);
        }

        if (body.ApplianceId is { } aid)
        {
            appliance = await appliances.FindAsync(aid, ct) ?? throw new NotFoundException(ApplianceReads.EntityName);
            // the site grant first (the unknown-id 404); a pack that is off at the site is the guard's 409 pack_not_active below
            if (!await access.HasAsync(Actions.View, appliance.SiteId, ct)) throw new NotFoundException(ApplianceReads.EntityName);
            if (!AssetStatuses.IsLive(appliance.Status)) errors["applianceId"] = ["This appliance is retired or disposed; record on a live appliance."];
            siteId = appliance.SiteId;
            zone = appliance.SiteTimeZone;
        }
        else
        {
            var n = body.NewAppliance!;
            if (string.IsNullOrWhiteSpace(n.Name)) errors["newAppliance.name"] = ["Name the new appliance."];
            if (n.LocationId is not { } loc)
            {
                errors["newAppliance.locationId"] = ["Choose the location of the new appliance."];
                throw new ValidationException(errors);
            }

            // a location of another organization or outside the caller's sites is refused alike (the Add asset wording, no oracle)
            var locSite = await R5Reads.SiteOfLocationAsync(db, loc, ct);
            if (locSite is not { } ls || !await access.HasAsync(Actions.Create, ls, ct))
            {
                errors["newAppliance.locationId"] = ["Choose a location in your sites."];
                throw new ValidationException(errors);
            }

            siteId = ls;
            zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleAsync(ct);
        }

        // Run 14 R7 (REF-73-AC3, F1465, additive): the corrected entry of a correction is also posted by a refrigerant.correct holder at the site
        if (!(correctsId is not null && await access.HasAsync(Actions.Correct, siteId, ct))) await access.EnsureVerbAsync(Actions.Create, siteId, ct);
        await packGuard.EnsureActiveAsync(await access.PackIdAsync(ct), siteId, ct); // 409 pack_not_active (FOR SHARE on the switch rows)

        // ---- occurred-at against now (F1364: the application clock, as PackRecordService; recorded_at is the DB clock, set by the trigger)
        var dbNow = await DbClock.NowAsync(db, ct);
        var appNow = clock.UtcNow;
        if (body.OccurredAt is not null && body.OccurredOn is not null) errors["occurredAt"] = ["Give the time or the date of the service, not both."];
        var timeKnown = body.OccurredOn is null;
        var occurredAt = body.OccurredAt ?? (body.OccurredOn is { } on ? SiteDateMath.ResolveLocalTime(on, RV.DateOnlyTime, zone) : appNow);
        var margin = await SettingIntAsync(LateMarginSetting, siteId, appNow, ct);
        var tolerance = await SettingIntAsync(FutureToleranceSetting, siteId, appNow, ct);
        var late = false;
        string? lateReason = null;
        if (tolerance is { } tol && occurredAt > appNow.AddMinutes(tol))
        {
            errors["occurredAt"] = ["The service time is in the future."];
            errors["occurredAt.code"] = [RefrigerantCodes.OccurrenceFuture];
        }
        else if (margin is { } m && occurredAt < appNow.AddMinutes(-m))
        {
            late = true;
            lateReason = body.LateReason?.Trim();
            if (lateReason is null || lateReason.Length is < RV.LateReasonMin or > RV.LateReasonMax)
            {
                errors["lateReason"] = [$"This entry is late; say why in {RV.LateReasonMin} to {RV.LateReasonMax} characters."];
                errors["lateReason.code"] = [RefrigerantCodes.LateReasonRequired];
            }
        }

        var serviceDate = SiteDateMath.ToSiteLocalDate(occurredAt, zone);

        // ---- parts serviced (codes of the two pack lists)
        var parts = (body.Parts ?? []).Select(p => new PartServiced(p.Part?.Trim(), p.Service?.Trim())).ToList();
        if (parts.Count > RV.PartsMax) errors["parts"] = [$"List at most {RV.PartsMax} parts."];
        else if (parts.Count > 0)
        {
            var partCodes = await ListCodesAsync(PartsList, ct);
            var serviceCodes = await ListCodesAsync(ServiceTypesList, ct);
            for (var i = 0; i < parts.Count; i++)
            {
                if (parts[i].Part is not { } p || !partCodes.Contains(p)) errors[$"parts[{i}].part"] = ["Choose a part from the list."];
                if (parts[i].Service is not { } s || !serviceCodes.Contains(s)) errors[$"parts[{i}].service"] = ["Choose a service type from the list."];
            }
        }

        // ---- the work order: of the appliance's site (Run 14 review fix R1-5: another site's or organization's order is the unknown-id 404)
        if (body.WorkOrderId is { } wid && !await db.Set<WorkOrder>().AsNoTracking().AnyAsync(w => w.Id == wid && w.SiteId == siteId, ct)) throw new NotFoundException("Work order");

        // ---- Run 14 R2 (REF-11, REF-12, REF-15; spec R2 2.2, 3.1): reason code and text, contractor service, service event, cylinder
        var reasonCode = string.IsNullOrWhiteSpace(body.ReasonCode) ? null : body.ReasonCode.Trim();
        var reasonText = string.IsNullOrWhiteSpace(body.ReasonText) ? null : body.ReasonText.Trim();
        if (direction == RV.DirectionAdd)
        {
            if (reasonCode is null || !RefrigerantReasons.Additions.Contains(reasonCode)) errors["reasonCode"] = ["Choose the reason for the addition."];
            else if (reasonCode != RefrigerantReasons.LeakService && reasonText is not { Length: >= 3 and <= 500 })
                errors["reasonText"] = ["Say why in 3 to 500 characters (needed for any reason but leak service)."];
        }
        else if (direction == RV.DirectionRecover)
        {
            if (reasonCode is not null && !RefrigerantReasons.Removals.Contains(reasonCode)) errors["reasonCode"] = ["Choose a removal reason from the list."];
        }
        else if (direction == RV.DirectionDisposalRemoval && reasonCode is not null) errors["reasonCode"] = ["A disposal removal takes no reason code."];
        if (reasonText is { Length: > 500 }) errors["reasonText"] = ["Keep the reason to 500 characters."];
        // a person's post is own or contractor service; any other stated source is not a person's to set (import is the accepted-history path, R7)
        var source = string.Equals(body.Source?.Trim(), RV.SourceContractor, StringComparison.Ordinal) ? RV.SourceContractor : RV.SourceOwn;
        var contractorCompany = string.IsNullOrWhiteSpace(body.ContractorCompany) ? null : body.ContractorCompany.Trim();
        var performerName = string.IsNullOrWhiteSpace(body.PerformedByName) ? null : body.PerformedByName.Trim();
        if (source == RV.SourceContractor)
        {
            if (contractorCompany is not { Length: >= 1 and <= 200 }) errors["contractorCompany"] = ["Name the contractor company (1 to 200 characters)."];
            if (performerName is not { Length: >= 3 and <= 200 }) errors["performedByName"] = ["Name the contractor technician (3 to 200 characters)."];
        }

        var serviceEventRef = string.IsNullOrWhiteSpace(body.ServiceEventRef) ? null : body.ServiceEventRef.Trim();
        if (serviceEventRef is { Length: > 80 }) errors["serviceEventRef"] = ["Keep the service event reference to 80 characters."];
        if (body.CylinderId is { } cyl)
        {
            var c = await db.Set<RefrigerantCylinder>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == cyl, ct);
            if (c is null || c.SiteId != siteId) throw new NotFoundException("Cylinder");
            if (c.Status == Run14RefrigerantR2Values.CylinderRetired) throw new CodedException(409, RefrigerantR2Codes.CylinderRetired, "This cylinder is retired.");
            if (type is not null && !string.Equals(c.RefrigerantType, type, StringComparison.Ordinal))
            {
                errors["cylinderId"] = [$"The cylinder holds {c.RefrigerantType}, not {type}."];
                errors["cylinderId.code"] = [RefrigerantR2Codes.CylinderTypeMismatch];
            }
        }

        var id = body.Id ?? Ids.New();
        var draft = new RefrigerantTransactionDraft
        {
            Id = id, SiteId = siteId, ApplianceId = appliance?.Id ?? Guid.Empty, Direction = direction ?? string.Empty, OccurredAt = occurredAt, ServiceDate = serviceDate,
            QuantityPounds = q.Pounds, RefrigerantType = type ?? string.Empty, Request = body,
        };
        foreach (var seam in preInserts) await seam.PrepareAsync(draft, errors, ct);
        if (errors.Count > 0) throw new ValidationException(errors);

        // ---- the inline appliance (same unit of work; nothing protected, no required field: REF-10)
        var created = false;
        if (appliance is null)
        {
            var n = body.NewAppliance!;
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({$"wrenchwell.refrigerant.inline:{orgId}:{n.LocationId}:{n.Name?.Trim().ToLowerInvariant()}"}, 0))", ct);
            var classId = await db.Set<AssetClass>().AsNoTracking().Where(c => c.PackItemCode == access.Pack.ApplianceClassItemCode && c.Status == "active").Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct)
                          ?? throw new CodedException(409, "appliance_class_missing", "The appliance class is not set up; switch the pack on again.");
            // REF-10-AC3: a protected value sent inline goes through the class rules (person-only, edit_protected: a technician is refused 403)
            var asset = await assetCreate.CreateAsync(new CreateAsset(null, n.Name, classId, n.LocationId, n.ParentAssetId, n.Tag, null, null, null, null, null, false, null, null,
                null, null, null, false, true, n.AcknowledgedWarnings ?? body.AcknowledgedWarnings, null, null, null,
                n.Attributes?.Select(a => new AssetAttributeInput(a.Code, a.Value)).ToList()), ct);
            appliance = await appliances.FindAsync(asset.Id, ct) ?? throw new NotFoundException(ApplianceReads.EntityName);
            created = true;
        }

        await RefrigerantAdvisoryLocks.ApplianceAsync(db, orgId, appliance.Id, ct); // R2 (spec 4): the series is read and written under it
        // Run 14 review fix R2-4: the cylinder's balance is written under its own lock, always taken after the appliance lock (fixed order)
        if (body.CylinderId is { } lockedCylinder) await RefrigerantAdvisoryLocks.CylinderAsync(db, orgId, lockedCylinder, ct);

        // ---- the appliance snapshot and the full charge as of the service date (Run 14 review fix R1-1: read after an inline appliance exists,
        // so the values sent with newAppliance are the ones recorded)
        var warnings = new List<RefrigerantWarning>();
        var values = await appliances.ValuesAsync(appliance.Id, serviceDate, ct);
        var fullCharge = ApplianceReads.Decimal(values, ApplianceReads.AttrFullCharge);
        if (fullCharge is null || fullCharge <= 0m)
        {
            fullCharge = null;
            warnings.Add(new RefrigerantWarning(RefrigerantCodes.WarningFullChargeUnknown, "The full charge on the service date is unknown; the entry is recorded and the rate cannot be calculated."));
        }

        var applianceType = ApplianceReads.Text(values, ApplianceReads.AttrType);
        if (applianceType is not null && type is not null && !string.Equals(applianceType, type, StringComparison.Ordinal))
            warnings.Add(new RefrigerantWarning(RefrigerantCodes.WarningTypeDiffers, $"The refrigerant type differs from the appliance's type in force ({applianceType})."));

        // Run 14 R6 (spec 2.6): THE stamp, as at the occurred-at instant of the work at the site (history based), once, in this transaction
        var stamp = await stamps.StampAsync(source == RV.SourceContractor ? null : performerId, source == RV.SourceContractor ? performerName : null, body.SupervisorUserId, occurredAt,
            siteId, RefrigerantStamps.KindTransaction, appliance.Id, ct);
        var snapshot = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["tag"] = appliance.Tag, ["name"] = appliance.Name, ["parent_tag"] = appliance.ParentTag ?? "unknown",
        };
        foreach (var c in ApplianceReads.AllAttributes) snapshot[c] = ApplianceReads.Text(values, c) ?? "unknown";
        values.TryGetValue(ApplianceReads.AttrFullCharge, out var fcRow);

        var row = new RefrigerantTransaction
        {
            OrgId = orgId, Id = id, SiteId = siteId, ApplianceAssetId = appliance.Id, Direction = direction!, OccurredAt = occurredAt, OccurredTimeKnown = timeKnown,
            SiteTimeZone = zone, LateEntry = late, LateReason = lateReason, RefrigerantType = type!, QuantityLb = q.Pounds,
            EnteredPounds = body.QuantityPounds is null ? body.EnteredPounds : null, EnteredOunces = body.QuantityPounds is null ? body.EnteredOunces : null,
            FullChargeLb = fullCharge, FullChargeHistoryId = fullCharge is null ? null : fcRow?.HistoryId, ApplianceSnapshot = JsonSerializer.Serialize(snapshot),
            PartsServiced = JsonSerializer.Serialize(parts.Select(p => new { part = p.Part, service = p.Service })),
            PerformerUserId = stamp.PerformerUserId, PerformerName = stamp.PerformerName, PerformerCert = stamp.PerformerCert, SupervisorUserId = stamp.SupervisorUserId,
            SupervisorCert = stamp.SupervisorCert, StampFlags = [.. stamp.Flags], WorkOrderId = body.WorkOrderId, Source = source, ActorKind = RV.ActorHuman,
            ReasonCode = reasonCode, ReasonText = reasonText, ServiceEventRef = serviceEventRef, CylinderId = body.CylinderId, ContractorCompany = contractorCompany,
            CorrectsId = correctsId,
            OperationKey = opKey, CreatedAt = dbNow, CreatedBy = actor.ActorId, UpdatedAt = dbNow, UpdatedBy = actor.ActorId,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" } pg && pg.ConstraintName is { } cn
                                           && (cn.Contains("operation", StringComparison.Ordinal) || cn.Contains("pkey", StringComparison.Ordinal)))
        {
            // a concurrent post with the same operation id won: answer its row (the caller's unit rolls back this insert)
            db.Entry(row).State = EntityState.Detached;
            var winner = await db.Set<RefrigerantTransaction>().AsNoTracking().SingleOrDefaultAsync(t => t.OperationKey == opKey || t.Id == id, ct);
            if (winner is null) throw new ConcurrencyException();
            // EF rolled back to its savepoint, so the unit is usable: an identical entry answers the winner (200); an inline appliance made in this
            // unit would be a duplicate, so that case is a conflict and the whole unit rolls back
            if (created) throw new CodedException(409, "concurrent_post", "The same entry was recorded just now; reload to see it.");
            return await ReplayAsync(winner, body, ct);
        }

        // the DB stamped recorded_at and service_date: read them back
        await db.Entry(row).ReloadAsync(ct);
        var view = View(row, true) with { SeasonConfirmed = body.ConfirmedSeasonChange };
        await audit.WriteAsync(new AuditEntry(RefrigerantEvents.TransactionPosted, RefrigerantEntityTypes.Transaction, row.Id, null,
            new
            {
                transaction_id = row.Id, appliance = row.ApplianceAssetId, appliance_id = row.ApplianceAssetId, row.Direction, direction_code = row.Direction,
                quantity_lb = row.QuantityLb, refrigerant_type = row.RefrigerantType, occurred_at = row.OccurredAt, service_date = row.ServiceDate,
                recorded_at = row.RecordedAt, operation_key = row.OperationKey, late_entry = row.LateEntry, appliance_created = created,
                reason_code = row.ReasonCode, service_event_ref = row.ServiceEventRef, cylinder_id = row.CylinderId, source = row.Source, corrects_id = row.CorrectsId,
                // Run 14 review fix R2-1: the person's seasonal confirmation of record (a later refresh runs a missing seasonal check with it)
                confirmed_season_change = body.ConfirmedSeasonChange,
                // Run 14 R6 (spec 4.2): the stamp of the row (performer and supervisor stamps, flags)
                performer_user_id = row.PerformerUserId, supervisor_user_id = row.SupervisorUserId, performer_cert = row.PerformerCert, supervisor_cert = row.SupervisorCert,
                stamp_flags = row.StampFlags,
            }, null, SiteId: siteId), ct);
        // Run 14 R6 (REF-64-AC2, AC3; spec 3.2, Q-R6-8): slot 1 of the transaction counts from the occurred-at date of the work, not the typing date
        await retention.StampAsync(RefrigerantStamps.KindTransaction, row.Id, row.OccurredAt, ct);
        if (late)
            await audit.WriteAsync(new AuditEntry(RefrigerantEvents.TransactionLateEntry, RefrigerantEntityTypes.Transaction, row.Id, null,
                new { transaction_id = row.Id, margin_minutes = margin, occurred_at = row.OccurredAt, recorded_at = row.RecordedAt }, lateReason, SiteId: siteId), ct);
        if (created)
            await audit.WriteAsync(new AuditEntry(RefrigerantEvents.ApplianceInlineCreated, RefrigerantEntityTypes.Asset, appliance.Id, null,
                new { appliance_id = appliance.Id, transaction_id = row.Id, name = appliance.Name, tag = appliance.Tag, parent_asset_id = appliance.ParentAssetId, incomplete = true },
                null, SiteId: siteId), ct);

        object? calculation = null;
        foreach (var o in observers) calculation = await o.OnPostedAsync(view, ct) ?? calculation;
        return new PostedRefrigerantTransaction(view, created, warnings, calculation, false) { StampWarnings = stamp.Warnings, ExceedanceId = outcome?.ExceedanceFor(view.Id) };
    }

    private async Task<PostedRefrigerantTransaction> ReplayAsync(RefrigerantTransaction prior, PostRefrigerantTransaction body, CancellationToken ct)
    {
        var q = RefrigerantQuantity.Convert(body.QuantityPounds, body.EnteredPounds, body.EnteredOunces);
        var same = (body.ApplianceId is null || body.ApplianceId == prior.ApplianceAssetId) && string.Equals(body.Direction?.Trim(), prior.Direction, StringComparison.Ordinal)
                   && q.Ok && q.Pounds == prior.QuantityLb && string.Equals(body.RefrigerantType?.Trim(), prior.RefrigerantType, StringComparison.Ordinal)
                   && string.Equals(string.IsNullOrWhiteSpace(body.ReasonCode) ? null : body.ReasonCode.Trim(), prior.ReasonCode, StringComparison.Ordinal);
        if (!same) throw new CodedException(409, RefrigerantCodes.OperationKeyReused, "This operation id was already used for a different entry.");
        await access.EnsureVisibleAsync(prior.SiteId, EntityName, ct);
        return new PostedRefrigerantTransaction(View(prior, true), false, [], null, true);
    }

    // ------------------------------------------------------------------------------------------- reads

    /// <summary>
    /// The transactions the caller may read (refrigerant.view sites). Stored transactions stay readable when the pack is switched off (spec 4.4:
    /// retained records stay readable); packActive says whether the pack is on at the row's site.
    /// </summary>
    public async Task<IReadOnlyList<RefrigerantTransactionView>> ListAsync(Guid? applianceId, Guid? siteId, DateOnly? from, DateOnly? to, bool? lateOnly, int? take,
        CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        var q = db.Set<RefrigerantTransaction>().AsNoTracking();
        if (sites is not null) q = q.Where(t => sites.Contains(t.SiteId));
        if (applianceId is { } a) q = q.Where(t => t.ApplianceAssetId == a);
        if (siteId is { } s) q = q.Where(t => t.SiteId == s);
        if (from is { } f) q = q.Where(t => t.ServiceDate >= f);
        if (to is { } tt) q = q.Where(t => t.ServiceDate <= tt);
        if (lateOnly == true) q = q.Where(t => t.LateEntry);
        var rows = await q.OrderBy(t => t.OccurredAt).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id).Take(Math.Clamp(take ?? 200, 1, 500)).ToListAsync(ct);
        var active = new Dictionary<Guid, bool>();
        foreach (var sid in rows.Select(r => r.SiteId).Distinct()) active[sid] = await access.PackActiveAsync(sid, ct);
        var rates = await RatesAsync([.. rows.Select(r => r.Id)], ct);
        var extra = await ExtrasAsync(rows, ct);
        return [.. rows.Select(r => Enrich(View(r, active[r.SiteId]), r, rates, extra))];
    }

    /// <summary>Run 14 R2: the rate of the current leak-rate run of each transaction ("not recorded yet" when none; the state when no rate was computed).</summary>
    private async Task<Dictionary<string, string>> RatesAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var keys = ids.Select(i => i.ToString("D")).ToArray();
        var rows = await db.Database.SqlQuery<RateRow>($"""
            SELECT r.inputs ->> 'transaction_id' AS "Tx", coalesce(r.results ->> 'rate_percent', r.results ->> 'state') AS "Rate"
            FROM app.calc_run r
            WHERE r.inputs ->> 'transaction_id' = ANY({keys}) AND r.calculation_name IN ('leak_rate_annualized', 'leak_rate_rolling')
              AND NOT EXISTS (SELECT 1 FROM app.calc_run s WHERE s.org_id = r.org_id AND s.supersedes_run_id = r.id)
            """).ToListAsync(ct);
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in rows) if (r.Tx is not null && r.Rate is not null) d[r.Tx] = r.Rate;
        return d;
    }

    private sealed class RateRow
    {
        public string? Tx { get; set; }
        public string? Rate { get; set; }
    }

    /// <summary>Run 14 review fix R2-5: the documentation state and lineage of a page of rows, read in three batched queries (no query per row).</summary>
    private sealed record Extras(Dictionary<Guid, string?> Documentation, Dictionary<Guid, Guid> ReversedBy, Dictionary<Guid, Guid> CorrectedBy);

    private async Task<Extras> ExtrasAsync(IReadOnlyList<RefrigerantTransaction> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var contractor = rows.Where(r => r.Source == RV.SourceContractor).Select(r => r.Id).ToList();
        List<RefrigerantTransactionAddendum> addenda = contractor.Count == 0 ? [] : await db.Set<RefrigerantTransactionAddendum>().AsNoTracking()
            .Where(a => contractor.Contains(a.TransactionId) && a.Kind == ContractorDocumentationService.KindDocumentation).ToListAsync(ct);
        var docs = new Dictionary<Guid, string?>();
        foreach (var r in rows) docs[r.Id] = ContractorDocumentationService.State(r, addenda.Where(a => a.TransactionId == r.Id).ToList());
        var reversed = new Dictionary<Guid, Guid>();
        foreach (var x in await db.Set<RefrigerantTransaction>().AsNoTracking().Where(t => t.ReversesId != null && ids.Contains(t.ReversesId.Value))
                     .OrderBy(t => t.Id).Select(t => new { t.Id, Of = t.ReversesId!.Value }).ToListAsync(ct))
            reversed.TryAdd(x.Of, x.Id);
        var corrected = new Dictionary<Guid, Guid>();
        foreach (var x in await db.Set<RefrigerantTransaction>().AsNoTracking().Where(t => t.CorrectsId != null && ids.Contains(t.CorrectsId.Value))
                     .OrderBy(t => t.Id).Select(t => new { t.Id, Of = t.CorrectsId!.Value }).ToListAsync(ct))
            corrected.TryAdd(x.Of, x.Id);
        return new Extras(docs, reversed, corrected);
    }

    private static RefrigerantTransactionView Enrich(RefrigerantTransactionView v, RefrigerantTransaction r, Dictionary<string, string> rates, Extras extra) =>
        v with
        {
            LeakRate = rates.GetValueOrDefault(r.Id.ToString("D")) ?? RefrigerantTransactionView.NotRecordedYet,
            DocumentationState = extra.Documentation.GetValueOrDefault(r.Id),
            ReversedById = extra.ReversedBy.TryGetValue(r.Id, out var rev) ? rev : null,
            CorrectedById = extra.CorrectedBy.TryGetValue(r.Id, out var cor) ? cor : null,
        };

    public async Task<RefrigerantTransactionView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var r = await db.Set<RefrigerantTransaction>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException(EntityName);
        if (!await access.HasAsync(Actions.View, r.SiteId, ct)) throw new NotFoundException(EntityName);
        return Enrich(View(r, await access.PackActiveAsync(r.SiteId, ct)), r, await RatesAsync([r.Id], ct), await ExtrasAsync([r], ct));
    }

    public static RefrigerantTransactionView View(RefrigerantTransaction r, bool packActive)
    {
        var snapshot = JsonSerializer.Deserialize<Dictionary<string, string>>(r.ApplianceSnapshot) ?? [];
        var parts = (JsonSerializer.Deserialize<List<Dictionary<string, string?>>>(r.PartsServiced) ?? [])
            .Select(p => new PartServiced(p.GetValueOrDefault("part"), p.GetValueOrDefault("service"))).ToList();
        static string? X(decimal? d) => d?.ToString(System.Globalization.CultureInfo.InvariantCulture); // exact decimals travel as text (never a float)
        return new RefrigerantTransactionView(r.Id, r.SiteId, r.ApplianceAssetId, r.Direction, r.OccurredAt, r.OccurredTimeKnown, r.ServiceDate, r.SiteTimeZone, r.RecordedAt,
            r.LateEntry, r.LateReason, r.RefrigerantType, X(r.QuantityLb)!, X(r.EnteredPounds), X(r.EnteredOunces), X(r.FullChargeLb), r.FullChargeLb is null ? ApplianceValue.Unknown : ApplianceValue.Set,
            r.FullChargeHistoryId, snapshot, parts, r.PerformerUserId, r.PerformerName, r.PerformerCert, r.SupervisorUserId, r.SupervisorCert, r.StampFlags, r.WorkOrderId,
            r.ReversesId, r.CorrectsId, r.Source, r.OperationKey, r.CreatedBy, r.CreatedAt, packActive)
        {
            ReasonCode = r.ReasonCode ?? RefrigerantTransactionView.NotRecordedYet, Cylinder = r.CylinderId?.ToString("D") ?? RefrigerantTransactionView.NotRecordedYet,
            ReasonText = r.ReasonText, ServiceEventRef = r.ServiceEventRef, CylinderId = r.CylinderId, ContractorCompany = r.ContractorCompany,
        };
    }

    private async Task<int?> SettingIntAsync(string key, Guid siteId, DateTimeOffset now, CancellationToken ct) =>
        (await PackSettingReads.NowAsync(db, access.Pack.PackCode, siteId, key, now, ct)).Int;

    private async Task<HashSet<string>> ListCodesAsync(string listCode, CancellationToken ct) =>
        [.. await (from v in db.Set<ConfigListValue>().AsNoTracking()
                   join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                   where l.Code == listCode && v.Active
                   select v.Code).ToListAsync(ct)];
}
