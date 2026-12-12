using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

/// <summary>
/// Run 9 R6 part flag checks (PEN-46, AM-18-AC3, RS-19, D29; contract R6Support T7; forks K713, K715). A check is pack content as data: a part
/// attribute (food_grade only), the value it must hold, the flag code the target carries (an asset flag, or a storeroom's location flag), the
/// events (issue, receipt) and the message. Administration needs inventory.administer (every route); created, updated and retired are audited.
/// The hook (<see cref="IPartAttributeCheck"/>) warns, never stops: it only ever asks for a reason. It is evaluated only where the check's pack
/// is on at the movement's site, on the current flags (a flag cleared earlier warns nothing) and on the active checks (a retired check warns
/// nothing). A part whose attribute is not recorded (null) warns with the fixed "not recorded" text. An external account reads no checks.
/// </summary>
public sealed class PartCheckService(AppDbContext db, IAuditWriter audit, InventoryAccess access, IActorContext actor, IClock clock, IPackSwitches packs,
    Wrenchwell.Modules.Notifications.Contracts.IAudienceNotifier audience) : IPartAttributeCheck // Run 15 R5 (FDA-10): the warning notice
{
    private const int MessageMax = 500;

    public static readonly string[] Attributes = [R6Values.AttributeFoodGrade];

    // ------------------------------------------------------------------------------------------------ administration

    public async Task<IReadOnlyList<PartCheckView>> ListAsync(CancellationToken ct = default)
    {
        await EnsureNotExternalAsync(ct);
        var rows = await db.Set<PartFlagCheck>().AsNoTracking().OrderByDescending(c => c.Active).ThenBy(c => c.PackCode).ThenBy(c => c.Id).Take(500).ToListAsync(ct);
        return [.. rows.Select(View)];
    }

    public async Task<PartCheckView> GetAsync(Guid id, CancellationToken ct = default)
    {
        await EnsureNotExternalAsync(ct);
        return View(await db.Set<PartFlagCheck>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw NotFound());
    }

    public async Task<PartCheckView> CreateAsync(SavePartCheck req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsureNotExternalAsync(ct);
        var (pack, attribute, required, flag, applies, events, message) = await ValidateAsync(req, ct);
        var row = new PartFlagCheck
        {
            Id = Ids.New(), PackCode = pack, PartAttribute = attribute, RequiredValue = required, TargetFlagCode = flag, AppliesTo = applies, OnEvents = events, Message = message,
            Active = true,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PartCheckEvents.Created, PartCheckEntityTypes.Check, row.Id, null, Payload(row)), ct);
        return View(row);
    }

    public async Task<PartCheckView> UpdateAsync(Guid id, SavePartCheck req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsureNotExternalAsync(ct);
        var row = await db.Set<PartFlagCheck>().SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw NotFound();
        if (!row.Active) throw new ConflictException("This check is retired. Create a new one.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != row.RowVersion) throw new ConcurrencyException(View(row));
        var (pack, attribute, required, flag, applies, events, message) = await ValidateAsync(req, ct);
        if (attribute != row.PartAttribute) throw new ValidationException("partAttribute", "The attribute of a check does not change. Retire it and create a new one.");
        var old = Payload(row);
        row.PackCode = pack;
        row.RequiredValue = required;
        row.TargetFlagCode = flag;
        row.AppliesTo = applies;
        row.OnEvents = events;
        row.Message = message;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PartCheckEvents.Updated, PartCheckEntityTypes.Check, row.Id, old, Payload(row)), ct);
        return View(row);
    }

    public async Task<PartCheckView> RetireAsync(Guid id, RetirePartCheck req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsureNotExternalAsync(ct);
        var row = await db.Set<PartFlagCheck>().SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw NotFound();
        if (!row.Active) throw new ConflictException("This check is already retired.");
        var reason = string.IsNullOrWhiteSpace(req.Reason) ? throw new ValidationException("reason", "Give a reason.") : req.Reason.Trim();
        if (reason.Length > PartCheckCodes.ReasonMax) throw new ValidationException("reason", $"Keep the reason to {PartCheckCodes.ReasonMax} characters.");
        row.Active = false;
        row.RetiredAt = clock.UtcNow;
        row.RetiredBy = access.IsPerson ? access.ActorId : SystemActor.Id;
        row.RetireReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PartCheckEvents.Retired, PartCheckEntityTypes.Check, row.Id, new { active = true },
            new { active = false, pack_code = row.PackCode, target_flag_code = row.TargetFlagCode, reason }, reason), ct);
        return View(row);
    }

    private async Task<(string Pack, string Attribute, bool Required, string Flag, string AppliesTo, string[] Events, string Message)> ValidateAsync(SavePartCheck req, CancellationToken ct)
    {
        var attribute = req.PartAttribute?.Trim();
        if (attribute is null || !Attributes.Contains(attribute, StringComparer.Ordinal))
            throw new CodedException(422, PartCheckCodes.AttributeUnknown, "Choose a part attribute a check can test: " + string.Join(", ", Attributes) + ".");
        var errors = new Dictionary<string, string[]>();
        var pack = req.PackCode?.Trim();
        if (string.IsNullOrEmpty(pack) || !await db.Set<Pack>().AsNoTracking().AnyAsync(p => p.Code == pack, ct)) errors["packCode"] = ["Choose a registered pack."];
        var flag = req.TargetFlagCode?.Trim();
        if (string.IsNullOrEmpty(flag) || !await db.Set<PackFlagDefinition>().AsNoTracking().AnyAsync(f => f.Code == flag, ct)) errors["targetFlagCode"] = ["Choose a flag of a registered pack."];
        var applies = req.AppliesTo?.Trim();
        if (applies is not (R6Values.AppliesAsset or R6Values.AppliesStoreroom)) errors["appliesTo"] = ["Choose asset or storeroom."];
        var events = (req.OnEvents ?? []).Select(e => e.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (events.Length == 0 || events.Any(e => e is not (R6Values.EventIssue or R6Values.EventReceipt))) errors["onEvents"] = ["Choose issue, receipt or both."];
        var message = req.Message?.Trim();
        if (string.IsNullOrEmpty(message) || message.Length > MessageMax) errors["message"] = [$"Enter the warning text (1 to {MessageMax} characters)."];
        if (req.RequiredValue is null) errors["requiredValue"] = ["Choose the value the attribute must hold."];
        if (errors.Count > 0) throw new ValidationException(errors);
        return (pack!, attribute, req.RequiredValue!.Value, flag!, applies!, events, message!);
    }

    private static object Payload(PartFlagCheck r) => new
    {
        pack_code = r.PackCode, part_attribute = r.PartAttribute, required_value = r.RequiredValue, target_flag_code = r.TargetFlagCode, applies_to = r.AppliesTo,
        on_events = r.OnEvents, message = r.Message,
    };

    private static PartCheckView View(PartFlagCheck r) =>
        new(r.Id, r.PackCode, r.PartAttribute, r.RequiredValue, r.TargetFlagCode, r.AppliesTo, r.OnEvents, r.Message, r.Active, r.RetiredAt, r.RetireReason, r.RowVersion);

    private static CodedException NotFound() => new(404, PartCheckCodes.NotFound, "The record was not found.");

    private async Task EnsureNotExternalAsync(CancellationToken ct)
    {
        if (access.IsPerson && await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == access.ActorId, ct)) throw NotFound();
    }

    // ------------------------------------------------------------------------------------------------ the hook (IPartAttributeCheck)

    public async Task<IReadOnlyList<PartCheckWarningFact>> EvaluateAsync(PartCheckContext context, IReadOnlyList<PartCheckItem> items, string? warningReason, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0) return [];
        var checks = (await db.Set<PartFlagCheck>().AsNoTracking().Where(c => c.Active && c.RetiredAt == null).ToListAsync(ct))
            .Where(c => c.OnEvents.Contains(context.Event, StringComparer.Ordinal)).ToList();
        if (checks.Count == 0) return [];
        var on = await packs.ActiveAsync([.. checks.Select(c => c.PackCode).Distinct()], context.SiteId, ct);
        checks = [.. checks.Where(c => on.Contains(c.PackCode))];
        if (checks.Count == 0) return [];

        var partIds = items.Select(i => i.PartId).Distinct().ToList();
        var parts = await db.Set<Part>().AsNoTracking().Where(p => partIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.FoodGrade, ct);
        var assetIds = items.Where(i => i.TargetKind == R6Values.AppliesAsset).Select(i => i.TargetId).Distinct().ToList();
        var roomIds = items.Where(i => i.TargetKind == R6Values.AppliesStoreroom).Select(i => i.TargetId).Distinct().ToList();
        var codes = checks.Select(c => c.TargetFlagCode).Distinct().ToList();
        var assetFlags = new List<(Guid Target, string Code, string Pack)>();
        if (assetIds.Count > 0)
        {
            assetFlags.AddRange((await (from f in db.Set<AssetPackFlag>().AsNoTracking()
                                        join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                                        join pk in db.Set<Pack>().AsNoTracking() on d.PackId equals pk.Id
                                        where assetIds.Contains(f.AssetId) && f.ClearedAt == null && codes.Contains(d.Code)
                                        select new { f.AssetId, d.Code, Pack = pk.Code }).ToListAsync(ct)).Select(x => (x.AssetId, x.Code, x.Pack)));
        }

        var roomFlags = new List<(Guid Target, string Code, string Pack)>();
        if (roomIds.Count > 0)
        {
            roomFlags.AddRange((await (from f in db.Set<LocationPackFlag>().AsNoTracking()
                                       join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                                       join pk in db.Set<Pack>().AsNoTracking() on d.PackId equals pk.Id
                                       where f.StockLocationId != null && roomIds.Contains(f.StockLocationId.Value) && f.ClearedAt == null && codes.Contains(d.Code)
                                       select new { Room = f.StockLocationId!.Value, d.Code, Pack = pk.Code }).ToListAsync(ct)).Select(x => (x.Room, x.Code, x.Pack)));
        }
        var warnings = new List<PartCheckWarningFact>();
        foreach (var item in items.Distinct())
        {
            foreach (var c in checks.Where(c => c.AppliesTo == item.TargetKind))
            {
                var flagged = item.TargetKind == R6Values.AppliesAsset
                    ? assetFlags.Any(f => f.Target == item.TargetId && f.Code == c.TargetFlagCode && f.Pack == c.PackCode)
                    : roomFlags.Any(f => f.Target == item.TargetId && f.Code == c.TargetFlagCode && f.Pack == c.PackCode);
                if (!flagged || !parts.TryGetValue(item.PartId, out var value)) continue;
                if (value == c.RequiredValue) continue;
                // Run 15 R5 (FDA-10, RC5): the not-recorded wording is chosen by the target kind (an asset is not a storeroom)
                var unknown = item.TargetKind == R6Values.AppliesAsset ? PartCheckCodes.FoodGradeUnknownAssetText : PartCheckCodes.FoodGradeUnknownText;
                warnings.Add(new PartCheckWarningFact(c.Id, item.PartId, item.TargetKind, item.TargetId, value is null ? unknown : c.Message));
            }
        }

        if (warnings.Count == 0) return [];
        var reason = warningReason?.Trim();
        if (reason is null || reason.Length < PartCheckCodes.ReasonMin)
        {
            throw new CodedException(422, PartCheckCodes.WarningReasonRequired, string.Join(" ", warnings.Select(w => w.Message).Distinct()) + " " + PartCheckCodes.ReasonText,
                new Dictionary<string, object?>
                {
                    ["warnings"] = warnings.Select(w => new { checkId = w.CheckId, message = w.Message, partId = w.PartId, targetKind = w.TargetKind, targetId = w.TargetId }).ToArray(),
                });
        }

        if (reason.Length > PartCheckCodes.ReasonMax) throw new ValidationException("warningReason", $"Keep the reason to {PartCheckCodes.ReasonMax} characters.");
        return warnings;
    }

    public async Task RecordAsync(PartCheckContext context, IReadOnlyList<PartCheckWarningFact> warnings, string? warningReason, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (warnings is null || warnings.Count == 0) return;
        var reason = warningReason!.Trim();
        var me = access.IsPerson ? access.ActorId : SystemActor.Id;
        var key = actor.ClientOperationKey ?? Ids.New().ToString("D");
        var now = clock.UtcNow;
        var rows = warnings.Select(w => new PartCheckWarning
        {
            Id = Ids.New(), CheckId = w.CheckId, PartId = w.PartId, Event = context.Event, TargetKind = w.TargetKind, TargetId = w.TargetId, SiteId = context.SiteId,
            WorkOrderId = context.WorkOrderId, MovementKind = context.MovementKind, Message = w.Message, Reason = reason, AcknowledgedBy = me, AcknowledgedAt = now,
            ClientOperationId = key,
        }).ToList();
        // Run 9 R6-FIX (R6-8, F8): the insert tolerates its unique key (org, client operation, check, part, target): a row already stored for that key
        // is kept and nothing more is written or audited (never a 500 on a retry)
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var inserted = new List<PartCheckWarning>();
        foreach (var r in rows)
        {
            var hit = await db.Database.SqlQuery<Guid>($"""
                INSERT INTO app.part_check_warning (org_id, id, check_id, part_id, event, target_kind, target_id, site_id, work_order_id, movement_kind, message, reason,
                                                    acknowledged_by, acknowledged_at, client_operation_id, created_at, created_by, updated_at, updated_by)
                VALUES ({org}, {r.Id}, {r.CheckId}, {r.PartId}, {r.Event}, {r.TargetKind}, {r.TargetId}, {r.SiteId}, {r.WorkOrderId}, {r.MovementKind}, {r.Message}, {r.Reason},
                        {r.AcknowledgedBy}, {r.AcknowledgedAt}, {r.ClientOperationId}, {now}, {me}, {now}, {me})
                ON CONFLICT ON CONSTRAINT ux_part_check_warning_operation DO NOTHING
                RETURNING id AS "Value"
                """).ToListAsync(ct);
            if (hit.Count > 0) inserted.Add(r);
        }

        foreach (var r in inserted)
        {
            await audit.WriteAsync(new AuditEntry(PartCheckEvents.Warned, PartCheckEntityTypes.Warning, r.Id, null, new
            {
                check_id = r.CheckId, part_id = r.PartId, @event = r.Event, movement_kind = r.MovementKind, target_kind = r.TargetKind, target_id = r.TargetId,
                asset_id = r.TargetKind == R6Values.AppliesAsset ? r.TargetId : (Guid?)null, storeroom_id = r.TargetKind == R6Values.AppliesStoreroom ? r.TargetId : (Guid?)null,
                work_order_id = r.WorkOrderId, message = r.Message, reason,
            }, reason, SiteId: r.SiteId), ct);
        }

        await NoticeAsync(inserted, ct);
    }

    /// <summary>
    /// Run 15 R5 (FDA-10-AC1, AC3; spec Pack D R5 4.6): each newly stored warning of a check that names a notice type raises that notice to the
    /// type's audience at the movement's site (fallback: the site's Administrators), dedupe key the warning id, in the same unit of work, with one
    /// inventory.partcheck.noticed row. The movement already went ahead (a warning never blocks). A replayed movement stores no new warning and
    /// raises nothing. The notice states the fact only.
    /// </summary>
    private async Task NoticeAsync(IReadOnlyList<PartCheckWarning> inserted, CancellationToken ct)
    {
        if (inserted.Count == 0) return;
        var checkIds = inserted.Select(r => r.CheckId).Distinct().ToList();
        var types = await db.Set<PartFlagCheck>().AsNoTracking().Where(c => checkIds.Contains(c.Id) && c.NoticeTypeCode != null)
            .ToDictionaryAsync(c => c.Id, c => c.NoticeTypeCode!, ct);
        foreach (var r in inserted)
        {
            if (!types.TryGetValue(r.CheckId, out var type)) continue;
            var part = await db.Set<Part>().AsNoTracking().Where(p => p.Id == r.PartId).Select(p => new { p.PartNumber, p.Description }).SingleOrDefaultAsync(ct);
            var data = new Dictionary<string, string>
            {
                ["part"] = part is null ? string.Empty : $"{part.PartNumber} {part.Description}", ["message"] = r.Message, ["reason"] = r.Reason,
                ["link"] = r.WorkOrderId is { } wo ? $"/work-orders/{wo}" : string.Empty,
            };
            var sent = await audience.SendAsync(type, r.SiteId, data, PartCheckEntityTypes.Warning, r.Id, $"partcheck:{r.Id:N}", null, ct);
            if (sent.Count == 0) continue;
            await audit.WriteAsync(new AuditEntry(PartCheckEvents.Noticed, PartCheckEntityTypes.Warning, r.Id, null, new
            {
                check_id = r.CheckId, part_id = r.PartId, work_order_id = r.WorkOrderId, target_kind = r.TargetKind, target_id = r.TargetId, notice_type = type,
                audience_count = sent.Count, fallback = sent.Fallback,
            }, null, SiteId: r.SiteId), ct);
        }
    }
}

/// <summary>
/// Run 15 R5 (FDA-10, spec Pack D R5 3.7): the part_checks manifest key. Item shapes are checked by the manifest validator (cross references
/// inside the file); the items are content data of the pack version, provisioned into the organization at switch-on and adopt by
/// <see cref="PackPartCheckProvisioner"/>.
/// </summary>
public sealed class PartChecksPackHandler : Wrenchwell.Packs.Contracts.IPackContentHandler
{
    public string Key => "part_checks";

    public int Order => 115;

    public IEnumerable<Wrenchwell.Packs.Contracts.PackProblem> Validate(string fileName, string path, System.Text.Json.JsonElement value) => [];

    public Task ApplyAsync(Wrenchwell.Packs.Contracts.PackApplyContext context, System.Text.Json.JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Run 15 R5 (FDA-10, spec Pack D R5 3.7): at switch-on (and at an adopt, additions only) each part_checks item of the pinned content becomes ONE
/// app.part_flag_check of the switching organization, found by (pack_code, pack_item_code) whether active or retired: a check the licensee
/// retired is never recreated and an existing check is never edited. Audited inventory.partcheck.provisioned once per created check. A race of
/// two switch-ons stores one row (ux_part_flag_check_pack_item; the advisory lock orders them). Generic: no pack or check code is named here.
/// </summary>
public sealed class PackPartCheckProvisioner(AppDbContext db, IAuditWriter audit) : IPackSwitchObserver
{
    public Task OnContentAdoptedAsync(Guid packId, string packCode, Guid? siteId, Guid fromVersionId, Guid toVersionId, DateTimeOffset at, CancellationToken ct = default) =>
        OnSwitchedOnAsync(packId, packCode, siteId, at, ct);

    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await PackContentPins.SwitchedOn(db, packId, siteId).Select(v => v.Content).FirstOrDefaultAsync(ct);
        if (content is null || System.Text.Json.Nodes.JsonNode.Parse(content) is not System.Text.Json.Nodes.JsonObject manifest
            || manifest["part_checks"] is not System.Text.Json.Nodes.JsonArray items) return;
        foreach (var item in items.OfType<System.Text.Json.Nodes.JsonObject>())
        {
            if ((string?)item["code"] is not { Length: > 0 } code || (string?)item["part_attribute"] is not { } attribute || (string?)item["target_flag"] is not { } flag) continue;
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended('wrenchwell.partcheck:' || {packCode} || ':' || {code}, 0))", ct);
            if (await db.Set<PartFlagCheck>().AsNoTracking().AnyAsync(c => c.PackCode == packCode && c.PackItemCode == code, ct)) continue;
            var events = (item["on_events"] as System.Text.Json.Nodes.JsonArray ?? []).Select(e => (string?)e).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            var row = new PartFlagCheck
            {
                Id = Ids.New(), PackCode = packCode, PartAttribute = attribute, RequiredValue = (bool?)item["required_value"] ?? true, TargetFlagCode = flag,
                AppliesTo = (string?)item["applies_to"] ?? R6Values.AppliesAsset, OnEvents = events, Message = ((string?)item["message"] ?? string.Empty).Trim(), Active = true,
                PackItemCode = code, NoticeTypeCode = (string?)item["notice_type"],
            };
            db.Add(row);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(PartCheckEvents.Provisioned, PartCheckEntityTypes.Check, row.Id, null, new
            {
                pack_code = packCode, pack_item_code = code, part_attribute = attribute, required_value = row.RequiredValue, target_flag_code = flag, applies_to = row.AppliesTo,
                on_events = events, notice_type_code = row.NoticeTypeCode, site_id = siteId,
            }), ct);
        }
    }
}
