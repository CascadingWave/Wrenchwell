using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using RV = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantValues;
using V2 = Wrenchwell.Data.Entities.Run14RefrigerantR2Values;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R2 (spec R2 4): the transaction-scoped advisory locks of the module: one appliance's series (posting, reversal, correction, refresh:
/// two simultaneous additions never miss each other as priors) and one cylinder (a count reads its expected balance under it).
/// </summary>
public static class RefrigerantAdvisoryLocks
{
    public static Task ApplianceAsync(AppDbContext db, Guid orgId, Guid applianceId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({$"refrigerant:appliance:{orgId}:{applianceId}"}, 0))", ct);

    public static Task CylinderAsync(AppDbContext db, Guid orgId, Guid cylinderId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({$"refrigerant:cylinder:{orgId}:{cylinderId}"}, 0))", ct);
}

/// <summary>Run 14 R2: small exact-decimal text helpers (scale 4 pounds; never a float).</summary>
public static class RefrigerantText
{
    public static string Lb(decimal d) => decimal.Round(d, 4, MidpointRounding.AwayFromZero).ToString("0.0000", CultureInfo.InvariantCulture);

    public static string? Lb(decimal? d) => d is { } x ? Lb(x) : null;

    public static JsonElement Js(string s) => JsonSerializer.SerializeToElement(s);
}

/// <summary>
/// Run 14 R2 (REF-12, REF-13, REF-18 to REF-21; spec R2 2.6, 2.7, 3.1, 4): the leak-rate runner, the first post observer, in the poster's unit.
/// For an addition: the method in force at the site on the service date (not_chosen gives no run, audited refrigerant.rate.not_run), the
/// parameter-set code from the rule set and category in force on that date (an undetermined or unmatched pair uses the undetermined code: the
/// calculation answers unknown), the seasonal check when the requested code is seasonal_variance (a failed or unavailable check downgrades the
/// effective code to leak_service, audited), then the leak-rate run through the calculation runner (series appliance:&lt;id&gt;, inputs as exact
/// decimal text, full charge "unknown" when not known and then no input source). A seasonal removal runs the seasonal check (state recorded).
/// The degradations of spec 3.1 (no method, no approved set, no calculations.create) save the entry with no run; any other failure rolls the
/// post back. No rule, import, sync or AI path runs it: the post is person-only.
/// </summary>
public sealed class LeakRateObserver(AppDbContext db, RefrigerantAccess access, ICalculationRunner runner, IAuditWriter audit,
    Wrenchwell.Modules.Config.Contracts.IPackSettingLock settingLock, ICalculationRegistry registry) : IRefrigerantTransactionObserver
{
    public const string MethodSetting = "refrigerant.leak_rate_method";
    public const string MethodNotChosen = "not_chosen";
    public const string MethodAnnualizing = "annualizing";
    public const string MethodRolling = "rolling_average";
    public const string CalcAnnualized = "leak_rate_annualized";
    public const string CalcRolling = "leak_rate_rolling";
    public const string CalcSeasonal = "seasonal_variance_check";
    public const string SetPrefix = "refrigerant.";
    public const string SeasonalSet = "refrigerant.seasonal";

    public Task<object?> OnPostedAsync(RefrigerantTransactionView row, CancellationToken ct = default) => RunAsync(row, false, ct);

    /// <summary>
    /// Run 14 review fix R2-1: the refresh's run of a pending addition. A seasonal_variance addition whose seasonal check already has a current
    /// run is NOT re-checked (its recorded state decides the effective reason, and a downgrade was audited when that check ran); a missing check
    /// runs once with the confirmation the person gave at the post (row.SeasonConfirmed, read by the refresher from the posted audit row).
    /// </summary>
    public Task<object?> OnRefreshAsync(RefrigerantTransactionView row, CancellationToken ct = default) => RunAsync(row, true, ct);

    private async Task<object?> RunAsync(RefrigerantTransactionView row, bool refresh, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.ReversesId is not null) return null;
        var reason = row.ReasonCode == RefrigerantTransactionView.NotRecordedYet ? null : row.ReasonCode;
        if (row.Direction == RV.DirectionRecover && reason == RefrigerantReasons.SeasonalRemoval)
        {
            await SeasonalAsync(row, "removal", null, ct);
            return null;
        }

        if (row.Direction != RV.DirectionAdd) return null;
        var day = row.ServiceDate ?? throw new InvalidOperationException("A stored transaction has its service date.");
        await settingLock.EnterSharedAsync(row.SiteId, ct); // REF-21-AC4: a method approval and a first run at the same moment are serialized
        var method = (await PackSettingReads.ResolveAsync(db, access.Pack.PackCode, row.SiteId, MethodSetting, day, ct)).Text ?? MethodNotChosen;
        if (method is not (MethodAnnualizing or MethodRolling)) return await NotRunAsync(row, RefrigerantR2Codes.NotRunMethod, ct);
        if (!await access.HasAsync(Areas.Calculations, Actions.Create, row.SiteId, ct)) return await NotRunAsync(row, RefrigerantR2Codes.NotRunActor, ct);

        // the effective reason: a seasonal request whose check does not pass is treated as leak service (audited)
        var effective = reason ?? RefrigerantReasons.LeakService;
        if (reason == RefrigerantReasons.SeasonalVariance)
        {
            var recorded = refresh ? await RecordedSeasonalAsync(row.Id, ct) : null;
            var (passed, why) = recorded ?? await SeasonalAsync(row, "addition", ConfirmedAsync(row), ct);
            if (!passed) effective = RefrigerantReasons.LeakService;
            if (!passed && recorded is null)
            {
                await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.TransactionSeasonDowngraded, RefrigerantEntityTypes.Transaction, row.Id, null,
                    new { transaction_id = row.Id, requested = reason, effective, check_reason = why }, null, SiteId: row.SiteId), ct);
            }
        }

        var calc = method == MethodAnnualizing ? CalcAnnualized : CalcRolling;
        var inputs = Inputs(row, effective, reason);
        var code = SetCode(row, method);
        var sources = await SourcesAsync(row, ct);
        CalcRunView run;
        try
        {
            run = await runner.RunAsync(new CalcRunRequest(calc, 1, inputs, row.OccurredAt, row.SiteId, "asset", row.ApplianceId, SeriesKey(row.ApplianceId), code, sources), ct);
        }
        catch (CodedException e) when (e.Code == "calc_no_parameter_set")
        {
            var derived = await NotRunAsync(row, RefrigerantR2Codes.NotRunParameters, ct);
            await ShadowAsync(row, method, inputs, sources, ct);
            return derived;
        }

        var state = run.Results.GetValueOrDefault("state") ?? "unknown";
        if (state == "not_required" && run.Results.GetValueOrDefault("state_reason") == "exempt_reason")
            await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.TransactionExempted, RefrigerantEntityTypes.Transaction, row.Id, null,
                new { transaction_id = row.Id, reason_code = effective, run_id = run.Id }, row.ReasonText, SiteId: row.SiteId), ct);
        await ShadowAsync(row, method, inputs, sources, ct);
        return new PostedCalculation(state, run.Results.GetValueOrDefault("state_reason"), run.Results.GetValueOrDefault("rate_percent"), run.Id, calc);
    }

    /// <summary>
    /// Run 14 R3 (REF-25; RR9, F1329): the shadow result, the OTHER method's shadow calculation (no events: it never starts a clock, a review task,
    /// a candidate or a notice), run in the poster's unit with the same inputs under its own parameter set
    /// (refrigerant.&lt;rule&gt;.&lt;category&gt;.&lt;other method&gt;_shadow). A draft set means "not available" (no run, no audit). Never run twice for a
    /// transaction (a catch-up of an addition that has a shadow run keeps it).
    /// </summary>
    private async Task ShadowAsync(RefrigerantTransactionView row, string method, Dictionary<string, JsonElement> inputs, Dictionary<string, JsonElement>? sources, CancellationToken ct)
    {
        var shadow = LeakRateCalculations.ShadowOfMethod(method);
        var tx = row.Id.ToString("D");
        var exists = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM app.calc_run r WHERE r.inputs ->> 'transaction_id' = {tx} AND r.calculation_name = {shadow} LIMIT 1
            """).AnyAsync(ct);
        if (exists) return;
        var otherMethod = method == MethodAnnualizing ? MethodRolling : MethodAnnualizing;
        // the shadow takes the inputs its own descriptor declares (a key only the official method reads, such as service_event_ref, is left out)
        var declared = registry.Find(shadow, 1)?.Descriptor.Inputs.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        if (declared is null) return;
        var own = inputs.Where(p => declared.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var ownSources = sources?.Where(p => declared.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        try
        {
            await runner.RunAsync(new CalcRunRequest(shadow, 1, own, row.OccurredAt, row.SiteId, "asset", row.ApplianceId, SeriesKey(row.ApplianceId),
                SetCode(row, otherMethod) + LeakRateCalculations.ShadowSuffix, ownSources is { Count: > 0 } ? ownSources : null), ct);
        }
        catch (CodedException e) when (e.Code == "calc_no_parameter_set")
        {
            // not available: content not approved (the read says so)
        }
        catch (Exception e) when (e is ValidationException or CalcInputException or CodedException { Status: 422 })
        {
            // RR9: the shadow is a comparison only; a shadow that cannot evaluate the entry never refuses the post (refused before anything is stored)
        }
    }

    public static string SeriesKey(Guid applianceId) => "appliance:" + applianceId.ToString("D");

    /// <summary>F1320, F1319: the parameter-set code of a posting (rule set and category in force on the service date, the method suffix).</summary>
    public static string SetCode(RefrigerantTransactionView row, string method)
    {
        var suffix = method == MethodRolling ? "rolling" : MethodAnnualizing;
        var rs = row.ApplianceSnapshot.GetValueOrDefault(ApplianceReads.AttrRuleSet);
        var category = row.ApplianceSnapshot.GetValueOrDefault(ApplianceReads.AttrCategory);
        var set = rs is { } r ? ApplianceReads.SetCode(r) : null;
        return set is not null && category is { Length: > 0 } c && c != "unknown" ? $"{SetPrefix}{set}.{c}.{suffix}" : $"{SetPrefix}undetermined.{suffix}";
    }

    /// <summary>The leak-rate inputs of a transaction (exact decimal text; full charge "unknown" when not known; voided false).</summary>
    public static Dictionary<string, JsonElement> Inputs(RefrigerantTransactionView row, string effective, string? requested)
    {
        var d = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["added_pounds"] = RefrigerantText.Js(RefrigerantText.Lb(decimal.Parse(row.QuantityPounds, CultureInfo.InvariantCulture))),
            ["addition_date"] = RefrigerantText.Js(row.ServiceDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ["full_charge_pounds"] = RefrigerantText.Js(row.FullChargePounds is { } fc ? RefrigerantText.Lb(decimal.Parse(fc, CultureInfo.InvariantCulture)) : "unknown"),
            ["rule_set"] = RefrigerantText.Js(row.ApplianceSnapshot.GetValueOrDefault(ApplianceReads.AttrRuleSet) is { } rs && rs != "unknown" ? rs : ApplianceReads.RuleSetUndetermined),
            ["category"] = RefrigerantText.Js(row.ApplianceSnapshot.GetValueOrDefault(ApplianceReads.AttrCategory) is { } cat && cat.Length > 0 ? cat : "unknown"),
            ["reason_code"] = RefrigerantText.Js(effective),
            ["voided"] = RefrigerantText.Js("false"),
            ["transaction_id"] = RefrigerantText.Js(row.Id.ToString("D")),
        };
        if (requested is not null && requested != effective) d["reason_code_requested"] = RefrigerantText.Js(requested);
        if (row.ServiceEventRef is { } se) d["service_event_ref"] = RefrigerantText.Js(se);
        return d;
    }

    /// <summary>The attribute sources of the run (only those with a value as of the service date, spec 4: an unknown charge has no source).</summary>
    private async Task<Dictionary<string, JsonElement>?> SourcesAsync(RefrigerantTransactionView row, CancellationToken ct)
    {
        await Task.CompletedTask;
        var asOf = row.ServiceDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        void Add(string input, string attr)
        {
            if (row.ApplianceSnapshot.GetValueOrDefault(attr) is not { } v || v == "unknown") return;
            map[input] = JsonSerializer.SerializeToElement(new { kind = CalcInputSources.KindAttribute, subjectKind = "asset", subjectId = row.ApplianceId.ToString("D"), attributeCode = attr, asOf });
        }

        if (row.FullChargePounds is not null) Add("full_charge_pounds", ApplianceReads.AttrFullCharge);
        Add("rule_set", ApplianceReads.AttrRuleSet);
        Add("category", ApplianceReads.AttrCategory);
        return map.Count == 0 ? null : map;
    }

    private static bool? ConfirmedAsync(RefrigerantTransactionView row) => row.SeasonConfirmed;

    /// <summary>R2-1: the outcome of the transaction's current seasonal check (passed and its reason), or null when none has run.</summary>
    private async Task<(bool Passed, string Why)?> RecordedSeasonalAsync(Guid transactionId, CancellationToken ct)
    {
        var current = await RefrigerantReversalService.CurrentRunsAsync(db, transactionId, ct, [CalcSeasonal]);
        if (current.Count == 0) return null;
        var run = await runner.GetAsync(current[^1], ct);
        var state = run.Results.GetValueOrDefault("state");
        return (state == "pass", run.Results.GetValueOrDefault("state_reason") ?? state ?? "check_failed");
    }

    /// <summary>The seasonal check (spec 2.6): true when it passed; a check that cannot run (no approved set, no permission) is not a pass.</summary>
    private async Task<(bool Passed, string Why)> SeasonalAsync(RefrigerantTransactionView row, string movement, bool? confirmed, CancellationToken ct)
    {
        if (!await access.HasAsync(Areas.Calculations, Actions.Create, row.SiteId, ct)) return (false, "check_unavailable");
        var inputs = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["movement"] = RefrigerantText.Js(movement),
            ["pounds"] = RefrigerantText.Js(RefrigerantText.Lb(decimal.Parse(row.QuantityPounds, CultureInfo.InvariantCulture))),
            ["movement_date"] = RefrigerantText.Js(row.ServiceDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ["voided"] = RefrigerantText.Js("false"),
            ["transaction_id"] = RefrigerantText.Js(row.Id.ToString("D")),
        };
        if (confirmed is { } c) inputs["confirmed_season_change"] = RefrigerantText.Js(c ? "true" : "false");
        try
        {
            var run = await runner.RunAsync(new CalcRunRequest(CalcSeasonal, 1, inputs, row.OccurredAt, row.SiteId, "asset", row.ApplianceId, SeriesKey(row.ApplianceId), SeasonalSet), ct);
            var state = run.Results.GetValueOrDefault("state");
            return (state == "pass", run.Results.GetValueOrDefault("state_reason") ?? state ?? "check_failed");
        }
        catch (CodedException e) when (e.Code == "calc_no_parameter_set")
        {
            return (false, "check_unavailable");
        }
    }

    private async Task<object?> NotRunAsync(RefrigerantTransactionView row, string why, CancellationToken ct)
    {
        await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.RateNotRun, RefrigerantEntityTypes.Transaction, row.Id, null,
            new { transaction_id = row.Id, appliance_id = row.ApplianceId, reason = why }, null, SiteId: row.SiteId), ct);
        // Run 14 R3 (spec 3.1, T2; F1324): the post answer of an addition is never null: the derived state with R2's reason (no run, no rate)
        return new DerivedCalculation("unknown", why, null, null, null);
    }
}

/// <summary>
/// Run 14 R2 (REF-14, REF-18; spec R2 3.2, 4): reversal and correction. Append-only: a reversal is a new row naming the original (the DB repeats
/// the appliance, direction, type, quantity and cylinder and allows one reversal per row); the original's current runs are superseded with
/// voided true and the reason (never edited); a correction is the reversal plus a new entry through the one posting path, in one unit (a
/// failing new entry rolls everything back). Own row: refrigerant.create; another person's row: refrigerant.edit. Person-only.
/// </summary>
public sealed class RefrigerantReversalService(AppDbContext db, RefrigerantAccess access, RefrigerantTransactionService posts, ICalculationRunner runner, IAuditWriter audit,
    IActorContext actor, RefrigerantStamps stamps)
{
    public async Task<ReversedTransaction> ReverseAsync(Guid id, ReverseTransaction req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (original, reversal) = await ReverseCoreAsync(id, req.Reason, ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.TransactionReversed, RefrigerantEntityTypes.Transaction, original.Id, null,
            new { original_id = original.Id, reversal_id = reversal.Id, actor = actor.ActorId }, reversal.ReasonText, SiteId: original.SiteId), ct);
        return new ReversedTransaction(await ViewAsync(original, ct), await ViewAsync(reversal, ct), null);
    }

    public async Task<ReversedTransaction> CorrectAsync(Guid id, CorrectTransaction req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (req.New is not { } n) throw new ValidationException("new", "Give the corrected entry.");
        var (original, reversal) = await ReverseCoreAsync(id, req.Reason, ct, correction: true);
        // REF-14-AC7: the correction's reversal is audited as a reversal too (then the corrected or recoded row below)
        await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.TransactionReversed, RefrigerantEntityTypes.Transaction, original.Id, null,
            new { original_id = original.Id, reversal_id = reversal.Id, actor = actor.ActorId, correction = true }, reversal.ReasonText, SiteId: original.SiteId), ct);
        var qty = n.QuantityPounds ?? n.Quantity;
        var body = new PostRefrigerantTransaction(null, n.ApplianceAssetId ?? original.ApplianceAssetId, null, original.Direction, n.OccurredAt ?? original.OccurredAt, null, null, null,
            qty ?? original.QuantityLb, n.RefrigerantType ?? original.RefrigerantType, null, original.PerformerUserId, original.WorkOrderId, n.LateReason, null,
            n.ReasonCode ?? original.ReasonCode, n.ReasonText ?? original.ReasonText, null, n.ServiceEventRef ?? original.ServiceEventRef, original.Source,
            original.ContractorCompany, original.Source == RV.SourceContractor ? original.PerformerName : null, n.CylinderId ?? original.CylinderId);
        var posted = await posts.PostCorrectionAsync(body, original.Id, ct);
        var changed = new List<string>();
        if (body.ApplianceId != original.ApplianceAssetId) changed.Add("appliance");
        if (body.OccurredAt != original.OccurredAt) changed.Add("occurred_at");
        if (body.QuantityPounds != original.QuantityLb) changed.Add("quantity");
        if (body.RefrigerantType != original.RefrigerantType) changed.Add("refrigerant_type");
        if (body.ReasonCode != original.ReasonCode) changed.Add("reason_code");
        if (body.ReasonText != original.ReasonText) changed.Add("reason_text");
        if (body.ServiceEventRef != original.ServiceEventRef) changed.Add("service_event_ref");
        if (body.CylinderId != original.CylinderId) changed.Add("cylinder");
        var recode = changed.Count > 0 && changed.All(c => c is "reason_code" or "reason_text");
        await audit.WriteAsync(new AuditEntry(recode ? RefrigerantR2Events.TransactionRecoded : RefrigerantR2Events.TransactionCorrected, RefrigerantEntityTypes.Transaction,
            original.Id, recode ? new { reason_code = original.ReasonCode, reason_text = original.ReasonText } : null,
            new { original_id = original.Id, reversal_id = reversal.Id, new_id = posted.Transaction.Id, changed, reason_code = body.ReasonCode, reason_text = body.ReasonText },
            reversal.ReasonText, SiteId: original.SiteId), ct);
        return new ReversedTransaction(await ViewAsync(original, ct), await ViewAsync(reversal, ct), posted.Transaction);
    }

    private async Task<(RefrigerantTransaction Original, RefrigerantTransaction Reversal)> ReverseCoreAsync(Guid id, string? reason, CancellationToken ct, bool correction = false)
    {
        await access.EnsurePersonAsync("POST /refrigerant/transactions/{id}/reverse", RefrigerantEntityTypes.Transaction, id, ct);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var original = await db.Set<RefrigerantTransaction>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException(RefrigerantTransactionService.EntityName);
        if (!await access.HasAsync(Actions.View, original.SiteId, ct)) throw new NotFoundException(RefrigerantTransactionService.EntityName);
        // Run 14 R7 (REF-73-AC3, ruling F1465: additive, RS roles): a correction is also allowed by refrigerant.correct at the row's site (any row);
        // the as-built rule (own row create, another person's row edit) is kept, so no existing holder loses the correction (disclosed)
        if (!(correction && await access.HasAsync(Actions.Correct, original.SiteId, ct)))
            await access.EnsureVerbAsync(original.CreatedBy == actor.ActorId ? Actions.Create : Actions.Edit, original.SiteId, ct);
        var text = reason?.Trim();
        if (text is not { Length: >= 10 and <= 500 }) throw new ValidationException("reason", "Say why in 10 to 500 characters.");
        if (original.ReversesId is not null) throw new CodedException(409, RefrigerantR2Codes.ReversalOfReversal, "A reversal cannot be reversed.");
        await RefrigerantAdvisoryLocks.ApplianceAsync(db, orgId, original.ApplianceAssetId, ct);
        if (await db.Set<RefrigerantTransaction>().AsNoTracking().AnyAsync(t => t.ReversesId == id, ct))
            throw new CodedException(409, RefrigerantR2Codes.AlreadyReversed, "This entry was already reversed.");
        var now = await DbClock.NowAsync(db, ct);
        // Run 14 R6 (spec 2.6): the reversal is the person's own act and carries its own stamp (as at its own instant)
        var st = await stamps.StampAsync(actor.ActorId, null, null, now, original.SiteId, RefrigerantStamps.KindTransaction, original.ApplianceAssetId, ct);
        var reversal = new RefrigerantTransaction
        {
            OrgId = orgId, Id = Ids.New(), SiteId = original.SiteId, ApplianceAssetId = original.ApplianceAssetId, Direction = original.Direction, OccurredAt = now,
            OccurredTimeKnown = true, SiteTimeZone = original.SiteTimeZone, RefrigerantType = original.RefrigerantType, QuantityLb = original.QuantityLb,
            FullChargeLb = original.FullChargeLb, FullChargeHistoryId = original.FullChargeHistoryId, ApplianceSnapshot = original.ApplianceSnapshot, PartsServiced = "[]",
            PerformerUserId = actor.ActorId, PerformerCert = st.PerformerCert, StampFlags = [.. st.Flags], WorkOrderId = original.WorkOrderId,
            ReversesId = original.Id, Source = original.Source == RV.SourceImport ? RV.SourceOwn : original.Source, ActorKind = RV.ActorHuman, ReasonText = text,
            CylinderId = original.CylinderId, ContractorCompany = original.ContractorCompany, PerformerName = original.Source == RV.SourceContractor ? original.PerformerName : null,
            CreatedAt = now, CreatedBy = actor.ActorId, UpdatedAt = now, UpdatedBy = actor.ActorId,
        };
        if (reversal.Source == RV.SourceContractor) reversal.PerformerUserId = null;
        db.Add(reversal);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" })
        {
            db.Entry(reversal).State = EntityState.Detached;
            throw new CodedException(409, RefrigerantR2Codes.AlreadyReversed, "This entry was already reversed.");
        }

        await db.Entry(reversal).ReloadAsync(ct);
        // the original's current runs (any calculation of the transaction) are superseded with voided true: never edited
        foreach (var runId in await CurrentRunsAsync(db, original.Id, ct))
        {
            var current = await runner.GetAsync(runId, ct);
            var inputs = current.Inputs.ToDictionary(k => k.Key, k => RefrigerantText.Js(k.Value), StringComparer.Ordinal);
            inputs["voided"] = RefrigerantText.Js("true");
            await runner.SupersedeAsync(runId, new CalcSupersedeRequest(inputs, text), ct);
        }

        return (original, reversal);
    }

    /// <summary>
    /// The current runs (no successor) whose input transaction_id names the row; with <paramref name="calculations"/>, only the runs of those
    /// calculation names (Run 14 review fix R2-1: the refresh asks for LeakRateCalculations.Official, so a seasonal-check or shadow run alone never
    /// makes an addition look calculated). A reversal still supersedes every current run (no filter).
    /// </summary>
    public static async Task<List<Guid>> CurrentRunsAsync(AppDbContext db, Guid transactionId, CancellationToken ct, IReadOnlyCollection<string>? calculations = null)
    {
        var tx = transactionId.ToString("D");
        var all = calculations is null;
        var names = calculations?.ToArray() ?? [];
        return await db.Database.SqlQuery<Guid>($"""
            SELECT r.id AS "Value" FROM app.calc_run r
            WHERE r.inputs ->> 'transaction_id' = {tx} AND ({all} OR r.calculation_name = ANY({names}))
              AND NOT EXISTS (SELECT 1 FROM app.calc_run s WHERE s.org_id = r.org_id AND s.supersedes_run_id = r.id)
            ORDER BY r.occurred_at, r.id
            """).ToListAsync(ct);
    }

    private async Task<RefrigerantTransactionView> ViewAsync(RefrigerantTransaction r, CancellationToken ct) =>
        RefrigerantTransactionService.View(r, await access.PackActiveAsync(r.SiteId, ct));
}

/// <summary>Run 14 R2 (REF-18, F1346): GET /refrigerant/transactions/{id}/calculation: the head of the run chain of the transaction (404 when none).</summary>
public sealed class TransactionCalculationReads(AppDbContext db, RefrigerantAccess access)
{
    public async Task<TransactionCalculationView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var tx = await db.Set<RefrigerantTransaction>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Calculation");
        if (!await access.HasAsync(Actions.View, tx.SiteId, ct)) throw new NotFoundException("Calculation");
        var key = id.ToString("D");
        var runs = await db.Database.SqlQuery<RunRow>($"""
            SELECT r.id AS "Id", r.calculation_name AS "Calculation", r.inputs::text AS "Inputs", r.results::text AS "Results", r.supersedes_run_id AS "SupersedesRunId",
                   r.actor_kind AS "ActorKind", r.correction_reason AS "Reason", r.created_at AS "RecordedAt", s.code AS "SetCode", s.set_version AS "SetVersion"
            FROM app.calc_run r JOIN app.calc_parameter_set s ON s.org_id = r.org_id AND s.id = r.parameter_set_id
            WHERE r.inputs ->> 'transaction_id' = {key} AND r.calculation_name <> 'seasonal_variance_check'
            ORDER BY r.created_at, r.id
            """).ToListAsync(ct);
        if (runs.Count == 0) throw new NotFoundException("Calculation");
        var successors = runs.Where(r => r.SupersedesRunId is not null).ToDictionary(r => r.SupersedesRunId!.Value, r => r.Id);
        var head = runs.Last(r => !successors.ContainsKey(r.Id));
        static Dictionary<string, string> Map(string json) =>
            (JsonNode.Parse(json) as JsonObject ?? []).ToDictionary(p => p.Key, p => p.Value?.GetValue<string>() ?? string.Empty, StringComparer.Ordinal);
        var results = Map(head.Results);
        return new TransactionCalculationView(head.Calculation, results.GetValueOrDefault("state") ?? "unknown", results.GetValueOrDefault("state_reason"), results, Map(head.Inputs),
            head.SetCode, head.SetVersion, head.Id,
            [.. runs.Select(r => new CalculationChainItem(r.Id, successors.TryGetValue(r.Id, out var nx) ? nx : null, r.ActorKind, r.Reason, r.RecordedAt))]);
    }

    private sealed class RunRow
    {
        public Guid Id { get; set; }
        public string Calculation { get; set; } = "";
        public string Inputs { get; set; } = "{}";
        public string Results { get; set; } = "{}";
        public Guid? SupersedesRunId { get; set; }
        public string ActorKind { get; set; } = "";
        public string? Reason { get; set; }
        public DateTimeOffset RecordedAt { get; set; }
        public string SetCode { get; set; } = "";
        public int SetVersion { get; set; }
    }
}

/// <summary>
/// Run 14 R2 (REF-11; spec R2 2.3, 3.3): contractor documentation as addendum rows of a contractor transaction (the row stays immutable): the
/// six fields, the document of the organization, a corrected documentation supersedes the head (one successor). The state is derived.
/// </summary>
public sealed class ContractorDocumentationService(AppDbContext db, RefrigerantAccess access, IAuditWriter audit, IActorContext actor)
{
    public const string KindDocumentation = "contractor_documentation";

    public async Task<DocumentationView> RecordAsync(Guid transactionId, RecordDocumentation req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync("POST /refrigerant/transactions/{id}/documentation", RefrigerantEntityTypes.Transaction, transactionId, ct);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var tx = await db.Set<RefrigerantTransaction>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == transactionId, ct) ?? throw new NotFoundException(RefrigerantTransactionService.EntityName);
        if (!await access.HasAsync(Actions.View, tx.SiteId, ct)) throw new NotFoundException(RefrigerantTransactionService.EntityName);
        await access.EnsureVerbAsync(Actions.Create, tx.SiteId, ct);
        if (tx.Source != RV.SourceContractor || tx.ReversesId is not null)
            throw new CodedException(422, RefrigerantR2Codes.NotAContractorRow, "Documentation is recorded only on a contractor service entry.");
        var errors = new Dictionary<string, string[]>();
        string? Req(string field, string? v, int max, int min = 1)
        {
            var t = v?.Trim();
            if (string.IsNullOrEmpty(t) || t.Length < min || t.Length > max) errors[field] = [$"Give {field} ({min} to {max} characters)."];
            return t;
        }

        var company = Req("contractorCompany", req.ContractorCompany, 200);
        // Run 14 review fix R2-2: the technician name takes 3 to 200 characters (the M228 rule), a field error rather than the CHECK's 409
        var name = Req("contractorTechnicianName", req.ContractorTechnicianName ?? req.PerformerName, 200, 3); // the spec's field name; performerName also accepted
        var certType = Req("certificationType", req.CertificationType, 60);
        var certNo = Req("certificationNumber", req.CertificationNumber, 60);
        if (req.ReceivedOn is null) errors["receivedOn"] = ["Give the date the documentation was received."];
        if (req.DocumentId is not { } doc) errors["documentId"] = ["Attach the documentation copy."];
        else if (!await db.Set<Document>().AsNoTracking().AnyAsync(d => d.Id == doc, ct)) throw new NotFoundException("Document"); // another organization's id: the unknown 404
        if (errors.Count > 0) throw new ValidationException(errors);
        await RefrigerantAdvisoryLocks.ApplianceAsync(db, orgId, tx.ApplianceAssetId, ct);
        var existing = await db.Set<RefrigerantTransactionAddendum>().AsNoTracking().Where(a => a.TransactionId == transactionId && a.Kind == KindDocumentation).ToListAsync(ct);
        if (req.SupersedesId is { } sup)
        {
            if (!existing.Any(a => a.Id == sup)) throw new NotFoundException("Documentation");
            if (existing.Any(a => a.SupersedesId == sup)) throw new CodedException(409, RefrigerantR2Codes.SuccessorExists, "This documentation was already corrected.");
        }

        var now = await DbClock.NowAsync(db, ct);
        var row = new RefrigerantTransactionAddendum
        {
            OrgId = orgId, Id = Ids.New(), SiteId = tx.SiteId, TransactionId = tx.Id, Kind = KindDocumentation, ContractorCompany = company, PerformerName = name,
            CertificationType = certType, CertificationNumber = certNo, DocumentId = req.DocumentId, ReceivedOn = req.ReceivedOn, SupersedesId = req.SupersedesId,
            OccurredAt = now, ActorKind = RV.ActorHuman, OperationKey = actor.ClientOperationKey, CreatedAt = now, CreatedBy = actor.ActorId, UpdatedAt = now, UpdatedBy = actor.ActorId,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" })
        {
            db.Entry(row).State = EntityState.Detached;
            throw new CodedException(409, RefrigerantR2Codes.SuccessorExists, "This documentation was already recorded or corrected.");
        }

        await db.Entry(row).ReloadAsync(ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.TransactionDocumented, RefrigerantEntityTypes.Transaction, tx.Id, null,
            new { transaction_id = tx.Id, addendum_id = row.Id, supersedes_id = row.SupersedesId, document_id = row.DocumentId, received_on = row.ReceivedOn }, null, SiteId: tx.SiteId), ct);
        return View(row, true);
    }

    public static DocumentationView View(RefrigerantTransactionAddendum a, bool head) =>
        new(a.Id, a.TransactionId, a.ContractorCompany ?? string.Empty, a.PerformerName ?? string.Empty, a.CertificationType ?? string.Empty, a.CertificationNumber ?? string.Empty,
            a.DocumentId, a.ReceivedOn, a.SupersedesId, a.RecordedAt, a.CreatedBy, head);

    /// <summary>The derived documentation state of a contractor row: complete when a head addendum carries the six fields, else pending.</summary>
    public static async Task<string?> StateAsync(AppDbContext db, RefrigerantTransaction tx, CancellationToken ct)
    {
        if (tx.Source != RV.SourceContractor) return null;
        return State(tx, await db.Set<RefrigerantTransactionAddendum>().AsNoTracking().Where(a => a.TransactionId == tx.Id && a.Kind == KindDocumentation).ToListAsync(ct));
    }

    /// <summary>The derived state from the documentation addenda of the row already read (R2-5: the batched list read).</summary>
    public static string? State(RefrigerantTransaction tx, IReadOnlyList<RefrigerantTransactionAddendum> rows)
    {
        if (tx.Source != RV.SourceContractor) return null;
        var head = rows.FirstOrDefault(r => !rows.Any(s => s.SupersedesId == r.Id));
        return head is not null && head.DocumentId is not null && head.ReceivedOn is not null ? "documentation_complete" : "documentation_pending";
    }
}

/// <summary>
/// Run 14 R2 (REF-15; spec R2 4): the pure balance of a cylinder: expected on-hand = received + recovered in - added out - disposed out (reversal
/// rows cancel their original in every sum); a count's variance compares exactly: abs(variance) &gt; tolerance is flagged (strict). Exact decimals.
/// </summary>
public static class CylinderBalance
{
    public sealed record Movement(string Kind, decimal Pounds, bool Reversed);

    public static (decimal Received, decimal RecoveredIn, decimal AddedOut, decimal DisposedOut, decimal Expected) Of(IEnumerable<Movement> moves)
    {
        decimal received = 0m, recovered = 0m, added = 0m, disposed = 0m;
        foreach (var m in moves.Where(m => !m.Reversed))
        {
            switch (m.Kind)
            {
                case "receive": received += m.Pounds; break;
                case "recover_in": recovered += m.Pounds; break;
                case "add_out": added += m.Pounds; break;
                case "disposition": disposed += m.Pounds; break;
            }
        }

        return (received, recovered, added, disposed, received + recovered - added - disposed);
    }

    public static (decimal Variance, bool Flag) Variance(decimal expected, decimal counted, decimal tolerance) =>
        (counted - expected, Math.Abs(counted - expected) > tolerance);

    /// <summary>The tolerance in pounds of a whole-ounce setting (exact at scale 4: one ounce is 0.0625 lb).</summary>
    public static decimal ToleranceLb(int ounces) => ounces * RefrigerantQuantity.PoundsPerOunce;
}

/// <summary>
/// Run 14 R2 (REF-15, REF-16; spec R2 2.4, 2.5, 3.4): the cylinder register and its append-only events. A retired cylinder takes no event or
/// transaction (409). A count snapshots the expected balance under the cylinder lock and flags a variance beyond the tolerance (whole ounces).
/// A sale to a recipient not recorded as a reclaimer needs the notice acknowledged. Person-only; refrigerant.create (events, register),
/// refrigerant.edit (update, retire, reverse an event); the home site's grant decides visibility (404 outside).
/// </summary>
public sealed class CylinderService(AppDbContext db, RefrigerantAccess access, IAuditWriter audit, IActorContext actor, IClock clock, RefrigerantStamps stamps)
{
    public const string Entity = "Cylinder";
    public const string ToleranceSetting = "refrigerant.cylinder_tolerance_oz";
    public static readonly string[] Conditions = ["virgin_purchased", "recovered", "reclaimed"];
    public static readonly string[] ContainerClasses = ["disposable", "refillable"];
    public static readonly string[] EventKinds = ["receive", "weigh_out", "weigh_in", "count", "disposition", "variance_note"];
    public static readonly string[] Dispositions = ["held", "returned_to_supplier", "sent_to_reclaimer", "destroyed", "sold", "other"];

    public async Task<CylinderView> RegisterAsync(RegisterCylinder req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync("POST /refrigerant/cylinders", V2.CylinderEntityType, Guid.Empty, ct);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (req.SiteId is not { } site || !await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == site, ct) || !await access.HasAsync(Actions.View, site, ct)) throw new NotFoundException("Site");
        await access.EnsureVerbAsync(Actions.Create, site, ct);
        var errors = new Dictionary<string, string[]>();
        var code = req.CylinderCode?.Trim();
        if (code is not { Length: >= 1 and <= 60 }) errors["cylinderCode"] = ["Give the cylinder ID or lot number (1 to 60 characters)."];
        var type = req.RefrigerantType?.Trim();
        if (type is not { Length: >= 1 and <= 60 }) errors["refrigerantType"] = ["Give the refrigerant type."];
        if (req.Condition is not { } cond || !Conditions.Contains(cond)) errors["condition"] = ["Choose virgin_purchased, recovered or reclaimed."];
        if (req.ContainerClass is not { } cc || !ContainerClasses.Contains(cc)) errors["containerClass"] = ["Choose disposable or refillable."];
        if (req.SizeLb is not { } size || size <= 0m || RefrigerantQuantity.DecimalPlaces(size) > RefrigerantQuantity.Scale) errors["sizeLb"] = ["Give the size in pounds, greater than zero, to four places."];
        if (req.TareLb is { } tare && (tare < 0m || RefrigerantQuantity.DecimalPlaces(tare) > RefrigerantQuantity.Scale)) errors["tareLb"] = ["Give the tare in pounds, zero or more, to four places."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (await db.Set<RefrigerantCylinder>().AsNoTracking().AnyAsync(c => c.CylinderCode.ToLower() == code!.ToLower(), ct))
            throw new CodedException(409, RefrigerantR2Codes.CylinderCodeExists, $"Cylinder {code} is already registered.");
        var now = await DbClock.NowAsync(db, ct);
        var row = new RefrigerantCylinder
        {
            OrgId = orgId, Id = Ids.New(), SiteId = site, CylinderCode = code!, RefrigerantType = type!, Condition = req.Condition!, ContainerClass = req.ContainerClass!, SizeLb = req.SizeLb!.Value,
            TareLb = req.TareLb, BinId = req.BinId, Status = V2.CylinderActive, Notes = req.Notes?.Trim(), CreatedAt = now, CreatedBy = actor.ActorId, UpdatedAt = now, UpdatedBy = actor.ActorId,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" })
        {
            db.Entry(row).State = EntityState.Detached;
            throw new CodedException(409, RefrigerantR2Codes.CylinderCodeExists, $"Cylinder {code} is already registered.");
        }

        await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.CylinderRegistered, V2.CylinderEntityType, row.Id, null,
            new { cylinder_code = row.CylinderCode, refrigerant_type = row.RefrigerantType, row.Condition, container_class = row.ContainerClass, size_lb = row.SizeLb, tare_lb = row.TareLb }, null,
            SiteId: site), ct);
        return await ViewAsync(row.Id, ct);
    }

    public async Task<IReadOnlyList<CylinderView>> ListAsync(Guid? siteId, string? status, string? q, CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        var query = db.Set<RefrigerantCylinder>().AsNoTracking();
        if (sites is not null) query = query.Where(c => sites.Contains(c.SiteId));
        if (siteId is { } s) query = query.Where(c => c.SiteId == s);
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(c => c.Status == status);
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(c => c.CylinderCode.ToLower().Contains(q.Trim().ToLower()));
        var cylinders = await query.OrderBy(c => c.CylinderCode).Take(500).ToListAsync(ct);
        // Run 14 review fix R2-5: the balances of the page from two batched reads (events and transactions of every listed cylinder), no query per row
        var ids = cylinders.Select(c => c.Id).ToList();
        var events = (await db.Set<RefrigerantCylinderEvent>().AsNoTracking().Where(e => ids.Contains(e.CylinderId)).ToListAsync(ct)).ToLookup(e => e.CylinderId);
        var txs = (await db.Set<RefrigerantTransaction>().AsNoTracking().Where(t => t.CylinderId != null && ids.Contains(t.CylinderId.Value)).ToListAsync(ct)).ToLookup(t => t.CylinderId!.Value);
        return [.. cylinders.Select(c => View(c, Balance([.. events[c.Id]], [.. txs[c.Id]]), []))];
    }

    public async Task<CylinderView> GetAsync(Guid id, CancellationToken ct = default)
    {
        await VisibleAsync(id, ct);
        return await ViewAsync(id, ct);
    }

    public async Task<CylinderView> UpdateAsync(Guid id, UpdateCylinder req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync("PATCH /refrigerant/cylinders/{id}", V2.CylinderEntityType, id, ct);
        var c = await VisibleAsync(id, ct, tracked: true);
        await access.EnsureVerbAsync(Actions.Edit, c.SiteId, ct);
        if (c.Status == V2.CylinderRetired) throw new CodedException(409, RefrigerantR2Codes.CylinderRetired, "This cylinder is retired.");
        if (req.RowVersion != c.RowVersion) throw new ConcurrencyException();
        var errors = new Dictionary<string, string[]>();
        if (req.CylinderCode is not null && req.CylinderCode.Trim() != c.CylinderCode) errors["cylinderCode"] = ["The cylinder code cannot change."];
        if (req.RefrigerantType is not null && req.RefrigerantType.Trim() != c.RefrigerantType) errors["refrigerantType"] = ["The refrigerant type of a cylinder cannot change."];
        if (req.ContainerClass is not null && req.ContainerClass.Trim() != c.ContainerClass) errors["containerClass"] = ["The container class cannot change."];
        if (req.Condition is { } cond && !Conditions.Contains(cond)) errors["condition"] = ["Choose virgin_purchased, recovered or reclaimed."];
        if (req.SizeLb is { } size && (size <= 0m || RefrigerantQuantity.DecimalPlaces(size) > RefrigerantQuantity.Scale)) errors["sizeLb"] = ["Give the size in pounds, greater than zero."];
        if (req.TareLb is { } tare && (tare < 0m || RefrigerantQuantity.DecimalPlaces(tare) > RefrigerantQuantity.Scale)) errors["tareLb"] = ["Give the tare in pounds, zero or more."];
        if (errors.Count > 0) throw new ValidationException(errors);
        var old = new { c.Condition, size_lb = c.SizeLb, tare_lb = c.TareLb, bin_id = c.BinId, c.Notes };
        if (req.Condition is not null) c.Condition = req.Condition;
        if (req.SizeLb is { } sz) c.SizeLb = sz;
        if (req.TareLb is not null) c.TareLb = req.TareLb;
        if (req.BinId is not null) c.BinId = req.BinId;
        if (req.Notes is not null) c.Notes = req.Notes.Trim();
        c.UpdatedAt = await DbClock.NowAsync(db, ct);
        c.UpdatedBy = actor.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.CylinderUpdated, V2.CylinderEntityType, c.Id, old,
            new { c.Condition, size_lb = c.SizeLb, tare_lb = c.TareLb, bin_id = c.BinId, c.Notes }, null, SiteId: c.SiteId), ct);
        return await ViewAsync(c.Id, ct);
    }

    public async Task<CylinderView> RetireAsync(Guid id, RetireCylinder req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync("POST /refrigerant/cylinders/{id}/retire", V2.CylinderEntityType, id, ct);
        var c = await VisibleAsync(id, ct, tracked: true);
        await access.EnsureVerbAsync(Actions.Edit, c.SiteId, ct);
        if (c.Status == V2.CylinderRetired) throw new CodedException(409, RefrigerantR2Codes.CylinderRetired, "This cylinder is already retired.");
        var reason = req.Reason?.Trim();
        if (reason is not { Length: >= 10 and <= 500 }) throw new ValidationException("reason", "Say why in 10 to 500 characters.");
        var now = await DbClock.NowAsync(db, ct);
        c.Status = V2.CylinderRetired;
        c.RetiredAt = now;
        c.RetiredBy = actor.ActorId;
        c.RetiredReason = reason;
        c.UpdatedAt = now;
        c.UpdatedBy = actor.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.CylinderRetired, V2.CylinderEntityType, c.Id, new { status = V2.CylinderActive }, new { status = c.Status, retired_at = now },
            reason, SiteId: c.SiteId), ct);
        return await ViewAsync(c.Id, ct);
    }

    public async Task<CylinderEventView> RecordEventAsync(Guid id, RecordCylinderEvent req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync("POST /refrigerant/cylinders/{id}/events", V2.CylinderEventEntityType, id, ct);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var c = await VisibleAsync(id, ct);
        await access.EnsureVerbAsync(Actions.Create, c.SiteId, ct);
        if (c.Status == V2.CylinderRetired) throw new CodedException(409, RefrigerantR2Codes.CylinderRetired, "This cylinder is retired.");
        var kind = req.EventKind?.Trim();
        var errors = new Dictionary<string, string[]>();
        if (kind is null || !EventKinds.Contains(kind)) throw new ValidationException("eventKind", "Choose receive, weigh_out, weigh_in, count, disposition or variance_note.");
        void Pos(string field, decimal? v, bool required, bool zeroOk = false)
        {
            if (v is null) { if (required) errors[field] = [$"Give {field}."]; return; }
            if ((zeroOk ? v < 0m : v <= 0m) || RefrigerantQuantity.DecimalPlaces(v.Value) > RefrigerantQuantity.Scale) errors[field] = [$"Give {field} in pounds to four places."];
        }

        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == c.SiteId).Select(s => s.TimeZone).SingleAsync(ct);
        var now = clock.UtcNow;
        var occurred = req.OccurredAt ?? now;
        var margin = (await PackSettingReads.NowAsync(db, access.Pack.PackCode, c.SiteId, RefrigerantTransactionService.LateMarginSetting, now, ct)).Int;
        var late = margin is { } m && occurred < now.AddMinutes(-m);
        var lateReason = late ? req.LateReason?.Trim() : null;
        if (late && lateReason is not { Length: >= 3 and <= 500 }) errors["lateReason"] = ["This entry is late; say why in 3 to 500 characters."];
        if (occurred > now.AddMinutes((await PackSettingReads.NowAsync(db, access.Pack.PackCode, c.SiteId, RefrigerantTransactionService.FutureToleranceSetting, now, ct)).Int ?? 0))
            errors["occurredAt"] = ["The event time is in the future."];
        var st = await stamps.StampAsync(actor.ActorId, null, null, occurred, c.SiteId, RefrigerantStamps.KindCylinderEvent, null, ct); // Run 14 R6 (spec 2.6)
        var row = new RefrigerantCylinderEvent
        {
            OrgId = orgId, Id = Ids.New(), SiteId = c.SiteId, CylinderId = c.Id, EventKind = kind, OccurredAt = occurred, SiteTimeZone = zone, LateEntry = late, LateReason = lateReason,
            PerformerUserId = actor.ActorId, PerformerCert = st.PerformerCert, StampFlags = [.. st.Flags], ActorKind = RV.ActorHuman,
            OperationKey = actor.ClientOperationKey, Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(), CreatedBy = actor.ActorId, UpdatedBy = actor.ActorId,
        };
        await RefrigerantAdvisoryLocks.CylinderAsync(db, orgId, c.Id, ct);
        switch (kind)
        {
            case "receive":
                Pos("quantityLb", req.QuantityLb, true);
                row.QuantityLb = req.QuantityLb;
                row.SupplierName = req.SupplierName?.Trim();
                row.InvoiceRef = req.InvoiceRef?.Trim();
                row.StockTransactionId = req.StockTransactionId;
                break;
            case "weigh_out" or "weigh_in":
                Pos("grossLb", req.GrossLb, false, true);
                Pos("tareLb", req.TareLb, false, true);
                Pos("netLb", req.NetLb, false, true);
                row.GrossLb = req.GrossLb;
                row.TareLb = req.TareLb;
                row.NetLb = req.NetLb ?? (req.GrossLb is { } g && req.TareLb is { } t ? g - t : null);
                row.CustodyUserId = req.CustodyUserId;
                break;
            case "count":
                {
                    var counted = req.CountedNetLb ?? req.NetLb ?? (req.GrossLb is { } g2 && (req.TareLb ?? c.TareLb) is { } t2 ? g2 - t2 : null);
                    if (counted is null) errors["countedNetLb"] = ["Give the counted net weight, or the gross and tare weights."];
                    else Pos("countedNetLb", counted, true, true);
                    if (errors.Count > 0) break;
                    var expected = (await BalanceAsync(c.Id, ct)).Expected;
                    var tol = CylinderBalance.ToleranceLb((await PackSettingReads.NowAsync(db, access.Pack.PackCode, c.SiteId, ToleranceSetting, now, ct)).Int ?? 0);
                    var (variance, flag) = CylinderBalance.Variance(expected, counted!.Value, tol);
                    row.GrossLb = req.GrossLb;
                    row.TareLb = req.TareLb;
                    row.NetLb = counted;
                    row.CountedNetLb = counted;
                    row.ExpectedNetLb = expected;
                    row.VarianceLb = variance;
                    row.ToleranceLb = tol;
                    row.VarianceFlag = flag;
                    break;
                }

            case "disposition":
                {
                    var code = req.DispositionCode?.Trim();
                    if (code is null || !Dispositions.Contains(code)) { errors["dispositionCode"] = ["Choose the disposition."]; break; }
                    row.DispositionCode = code;
                    if (code != "held")
                    {
                        Pos("quantityLb", req.QuantityLb, true);
                        if (req.DisposedOn is null) errors["disposedOn"] = ["Give the date it left."];
                    }

                    row.QuantityLb = req.QuantityLb;
                    row.DisposedOn = req.DisposedOn;
                    row.RecipientName = req.RecipientName?.Trim();
                    row.RecipientIsReclaimer = req.RecipientIsReclaimer;
                    row.RecoveryTransactionId = req.RecoveryTransactionId;
                    if (code is "returned_to_supplier" or "sent_to_reclaimer" or "sold" && string.IsNullOrEmpty(row.RecipientName)) errors["recipientName"] = ["Name the recipient."];
                    if (code == "sold" && req.RecipientIsReclaimer is null) errors["recipientIsReclaimer"] = ["Say whether the buyer is recorded as a reclaimer."];
                    if (code == "sold" && req.RecipientIsReclaimer == false && req.NoticeAcknowledged != true)
                        errors["noticeAcknowledged"] = ["Read and acknowledge the disposition notice first."];
                    row.NoticeAcknowledged = req.NoticeAcknowledged == true;
                    if (code == "other" && row.Note is not { Length: >= 3 }) errors["note"] = ["Describe the disposition."];
                    if (req.RecoveryTransactionId is { } rt && !await db.Set<RefrigerantTransaction>().AsNoTracking()
                            .AnyAsync(t => t.Id == rt && (t.Direction == RV.DirectionRecover || t.Direction == RV.DirectionDisposalRemoval), ct))
                        errors["recoveryTransactionId"] = ["Choose a recovery of this organization."];
                    break;
                }

            case "variance_note":
                if (req.VarianceOfId is not { } vo || !await db.Set<RefrigerantCylinderEvent>().AsNoTracking().AnyAsync(e => e.Id == vo && e.CylinderId == c.Id && e.EventKind == "count", ct))
                    errors["varianceOfId"] = ["Choose the count this note explains."];
                if (row.Note is not { Length: >= 3 and <= 1000 }) errors["note"] = ["Explain the variance (3 to 1000 characters)."];
                row.VarianceOfId = req.VarianceOfId;
                break;
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        var at = await DbClock.NowAsync(db, ct);
        row.CreatedAt = at;
        row.UpdatedAt = at;
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await db.Entry(row).ReloadAsync(ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.CylinderEventRecorded, V2.CylinderEventEntityType, row.Id, null,
            new
            {
                cylinder_id = c.Id, event_kind = kind, quantity_lb = row.QuantityLb, net_lb = row.NetLb, disposition_code = row.DispositionCode, recipient_is_reclaimer = row.RecipientIsReclaimer,
                notice_code = row.NoticeAcknowledged ? "refrigerant_disposition_notice" : null, notice_acknowledged = row.NoticeAcknowledged, late_entry = row.LateEntry,
            }, null, SiteId: c.SiteId), ct);
        if (row.VarianceFlag == true)
            await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.CylinderVarianceFound, V2.CylinderEventEntityType, row.Id, null,
                new { cylinder_id = c.Id, expected = row.ExpectedNetLb, counted = row.CountedNetLb, variance = row.VarianceLb, tolerance = row.ToleranceLb, who = actor.ActorId, when = row.RecordedAt },
                null, SiteId: c.SiteId), ct);
        return EventView(row, false);
    }

    public async Task<CylinderEventView> ReverseEventAsync(Guid id, Guid eventId, ReverseTransaction req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await access.EnsurePersonAsync("POST /refrigerant/cylinders/{id}/events/{eventId}/reverse", V2.CylinderEventEntityType, eventId, ct);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var c = await VisibleAsync(id, ct);
        await access.EnsureVerbAsync(Actions.Edit, c.SiteId, ct);
        var e = await db.Set<RefrigerantCylinderEvent>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == eventId && x.CylinderId == c.Id, ct) ?? throw new NotFoundException("Cylinder event");
        var reason = req.Reason?.Trim();
        if (reason is not { Length: >= 10 and <= 500 }) throw new ValidationException("reason", "Say why in 10 to 500 characters.");
        if (e.ReversesId is not null) throw new CodedException(409, RefrigerantR2Codes.ReversalOfReversal, "A reversal cannot be reversed.");
        await RefrigerantAdvisoryLocks.CylinderAsync(db, orgId, c.Id, ct);
        if (await db.Set<RefrigerantCylinderEvent>().AsNoTracking().AnyAsync(x => x.ReversesId == eventId, ct))
            throw new CodedException(409, RefrigerantR2Codes.AlreadyReversed, "This event was already reversed.");
        var at = await DbClock.NowAsync(db, ct);
        var st = await stamps.StampAsync(actor.ActorId, null, null, at, c.SiteId, RefrigerantStamps.KindCylinderEvent, null, ct); // Run 14 R6 (spec 2.6)
        var row = new RefrigerantCylinderEvent
        {
            OrgId = orgId, Id = Ids.New(), SiteId = c.SiteId, CylinderId = c.Id, EventKind = e.EventKind, ReversesId = e.Id, OccurredAt = at, SiteTimeZone = e.SiteTimeZone,
            QuantityLb = e.QuantityLb, GrossLb = e.GrossLb, TareLb = e.TareLb, NetLb = e.NetLb, ExpectedNetLb = e.ExpectedNetLb, CountedNetLb = e.CountedNetLb, VarianceLb = e.VarianceLb,
            ToleranceLb = e.ToleranceLb, VarianceFlag = e.VarianceFlag, VarianceOfId = e.VarianceOfId, DispositionCode = e.DispositionCode, RecipientName = e.RecipientName,
            RecipientIsReclaimer = e.RecipientIsReclaimer, DisposedOn = e.DisposedOn, NoticeAcknowledged = e.NoticeAcknowledged, RecoveryTransactionId = e.RecoveryTransactionId,
            CustodyUserId = e.CustodyUserId, SupplierName = e.SupplierName, InvoiceRef = e.InvoiceRef, StockTransactionId = e.StockTransactionId, Note = reason,
            PerformerUserId = actor.ActorId, PerformerCert = st.PerformerCert, StampFlags = [.. st.Flags], ActorKind = RV.ActorHuman,
            OperationKey = actor.ClientOperationKey, CreatedAt = at, CreatedBy = actor.ActorId, UpdatedAt = at, UpdatedBy = actor.ActorId,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            db.Entry(row).State = EntityState.Detached;
            throw new CodedException(409, RefrigerantR2Codes.AlreadyReversed, "This event was already reversed.");
        }

        await db.Entry(row).ReloadAsync(ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.CylinderEventReversed, V2.CylinderEventEntityType, e.Id, null,
            new { cylinder_id = c.Id, event_id = e.Id, reversal_id = row.Id, event_kind = e.EventKind }, reason, SiteId: c.SiteId), ct);
        return EventView(row, false);
    }

    public async Task<IReadOnlyList<CylinderVarianceRow>> VariancesAsync(Guid? siteId, CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        if (siteId is { } want && sites is not null && !sites.Contains(want)) throw new NotFoundException("Site");
        var q = from e in db.Set<RefrigerantCylinderEvent>().AsNoTracking()
                join c in db.Set<RefrigerantCylinder>().AsNoTracking() on e.CylinderId equals c.Id
                where e.EventKind == "count" && e.VarianceFlag == true && e.ReversesId == null
                      && !db.Set<RefrigerantCylinderEvent>().Any(r => r.ReversesId == e.Id)
                      && !db.Set<RefrigerantCylinderEvent>().Any(n => n.VarianceOfId == e.Id && n.EventKind == "variance_note" && n.ReversesId == null)
                select new { e, c.CylinderCode };
        if (sites is not null) q = q.Where(x => sites.Contains(x.e.SiteId));
        if (siteId is { } s) q = q.Where(x => x.e.SiteId == s);
        return [.. (await q.OrderBy(x => x.e.OccurredAt).Take(500).ToListAsync(ct)).Select(x => new CylinderVarianceRow(x.e.CylinderId, x.CylinderCode, x.e.Id, x.e.OccurredAt,
            RefrigerantText.Lb(x.e.ExpectedNetLb ?? 0m), RefrigerantText.Lb(x.e.CountedNetLb ?? 0m), RefrigerantText.Lb(x.e.VarianceLb ?? 0m), RefrigerantText.Lb(x.e.ToleranceLb ?? 0m)))];
    }

    // ------------------------------------------------------------------------------------------- support

    private async Task<RefrigerantCylinder> VisibleAsync(Guid id, CancellationToken ct, bool tracked = false)
    {
        var q = tracked ? db.Set<RefrigerantCylinder>() : db.Set<RefrigerantCylinder>().AsNoTracking();
        var c = await q.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (!await access.HasAsync(Actions.View, c.SiteId, ct)) throw new NotFoundException(Entity);
        return c;
    }

    public async Task<(decimal Received, decimal RecoveredIn, decimal AddedOut, decimal DisposedOut, decimal Expected)> BalanceAsync(Guid cylinderId, CancellationToken ct)
    {
        var events = await db.Set<RefrigerantCylinderEvent>().AsNoTracking().Where(e => e.CylinderId == cylinderId).ToListAsync(ct);
        var tx = await db.Set<RefrigerantTransaction>().AsNoTracking().Where(t => t.CylinderId == cylinderId).ToListAsync(ct);
        return Balance(events, tx);
    }

    /// <summary>The balance of one cylinder from its events and transactions already read (pure; R2-5).</summary>
    private static (decimal Received, decimal RecoveredIn, decimal AddedOut, decimal DisposedOut, decimal Expected) Balance(IReadOnlyList<RefrigerantCylinderEvent> events,
        IReadOnlyList<RefrigerantTransaction> tx)
    {
        var reversedEvents = events.Where(e => e.ReversesId is not null).Select(e => e.ReversesId!.Value).ToHashSet();
        var reversedTx = tx.Where(t => t.ReversesId is not null).Select(t => t.ReversesId!.Value).ToHashSet();
        var moves = new List<CylinderBalance.Movement>();
        foreach (var e in events.Where(e => e.ReversesId is null))
        {
            if (e.EventKind == "receive" && e.QuantityLb is { } q) moves.Add(new("receive", q, reversedEvents.Contains(e.Id)));
            if (e.EventKind == "disposition" && e.DispositionCode != "held" && e.QuantityLb is { } d) moves.Add(new("disposition", d, reversedEvents.Contains(e.Id)));
        }

        foreach (var t in tx.Where(t => t.ReversesId is null))
        {
            var kind = t.Direction == RV.DirectionAdd ? "add_out" : "recover_in";
            moves.Add(new(kind, t.QuantityLb, reversedTx.Contains(t.Id)));
        }

        return CylinderBalance.Of(moves);
    }

    private async Task<CylinderView> ViewAsync(Guid id, CancellationToken ct, bool events = true)
    {
        var c = await db.Set<RefrigerantCylinder>().AsNoTracking().SingleAsync(x => x.Id == id, ct);
        var b = await BalanceAsync(id, ct);
        var list = new List<CylinderEventView>();
        if (events)
        {
            var rows = await db.Set<RefrigerantCylinderEvent>().AsNoTracking().Where(e => e.CylinderId == id).OrderBy(e => e.OccurredAt).ThenBy(e => e.Id).ToListAsync(ct);
            var reversed = rows.Where(r => r.ReversesId is not null).Select(r => r.ReversesId!.Value).ToHashSet();
            list.AddRange(rows.Select(r => EventView(r, reversed.Contains(r.Id))));
        }

        return View(c, b, list);
    }

    private static CylinderView View(RefrigerantCylinder c, (decimal Received, decimal RecoveredIn, decimal AddedOut, decimal DisposedOut, decimal Expected) b,
        List<CylinderEventView> list) =>
        new CylinderView(c.Id, c.SiteId, c.CylinderCode, c.RefrigerantType, c.Condition, c.ContainerClass, RefrigerantText.Lb(c.SizeLb), RefrigerantText.Lb(c.TareLb), c.BinId, c.Status,
            c.RetiredAt, c.RetiredReason, c.Notes, c.RowVersion,
            new CylinderBalanceView(RefrigerantText.Lb(b.Received), RefrigerantText.Lb(b.RecoveredIn), RefrigerantText.Lb(b.AddedOut), RefrigerantText.Lb(b.DisposedOut), RefrigerantText.Lb(b.Expected),
                b.Expected < 0m), list);

    private static CylinderEventView EventView(RefrigerantCylinderEvent e, bool reversed) =>
        new(e.Id, e.EventKind, e.ReversesId, e.OccurredAt, e.ServiceDate, e.RecordedAt, e.LateEntry, RefrigerantText.Lb(e.QuantityLb), RefrigerantText.Lb(e.GrossLb), RefrigerantText.Lb(e.TareLb),
            RefrigerantText.Lb(e.NetLb), RefrigerantText.Lb(e.ExpectedNetLb), RefrigerantText.Lb(e.CountedNetLb), RefrigerantText.Lb(e.VarianceLb), RefrigerantText.Lb(e.ToleranceLb), e.VarianceFlag,
            e.VarianceOfId, e.DispositionCode, e.RecipientName, e.RecipientIsReclaimer, e.DisposedOn, e.NoticeAcknowledged, e.RecoveryTransactionId, e.Note, e.CreatedBy, reversed);
}

/// <summary>
/// Run 14 R2 (REF-18, REF-19, RC11; spec R2 3.6): the person-run refresh of an appliance's series: each addition with no current run gets one
/// (in occurred-at order), and a current run whose full charge was unknown is superseded once a value of ref_full_charge exists as of its
/// date. The R3 attribute-change consumer calls it too. Nothing to do answers an empty list.
/// </summary>
public sealed class RefrigerantCalculationRefresher(AppDbContext db, RefrigerantAccess access, ApplianceReads appliances, LeakRateObserver observer, ICalculationRunner runner,
    IAuditWriter audit, ExceedanceCandidates candidates)
{
    public async Task<IReadOnlyList<Guid>> RefreshAsync(Guid applianceId, CancellationToken ct = default)
    {
        await access.EnsurePersonAsync("POST /refrigerant/appliances/{id}/calculations/refresh", RefrigerantEntityTypes.Asset, applianceId, ct);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var a = await appliances.VisibleAsync(applianceId, ct);
        await access.EnsureVerbAsync(Actions.Create, a.SiteId, ct);
        if (!await access.HasAsync(Areas.Calculations, Actions.Create, a.SiteId, ct)) throw new ForbiddenException("You need calculations.create at this site.");
        await RefrigerantAdvisoryLocks.ApplianceAsync(db, orgId, a.Id, ct);
        var rows = await db.Set<RefrigerantTransaction>().AsNoTracking().Where(t => t.ApplianceAssetId == a.Id && t.Direction == RV.DirectionAdd && t.ReversesId == null)
            .OrderBy(t => t.OccurredAt).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(ct);
        var reversed = (await db.Set<RefrigerantTransaction>().AsNoTracking().Where(t => t.ReversesId != null && t.ApplianceAssetId == a.Id).Select(t => t.ReversesId!.Value).ToListAsync(ct)).ToHashSet();
        var stored = new List<Guid>();
        foreach (var t in rows.Where(r => !reversed.Contains(r.Id)))
        {
            var current = await RefrigerantReversalService.CurrentRunsAsync(db, t.Id, ct);
            // Run 14 R3: a pending addition is one with no OFFICIAL run (a shadow or seasonal-check run alone does not count; REF-23-AC3). Review fix
            // R2-1: counted on the official leak-rate names only, and the seasonal check is not re-run (OnRefreshAsync)
            if ((await RefrigerantReversalService.CurrentRunsAsync(db, t.Id, ct, LeakRateCalculations.Official)).Count == 0)
            {
                var view = RefrigerantTransactionService.View(t, true);
                if (t.ReasonCode == RefrigerantReasons.SeasonalVariance) view = view with { SeasonConfirmed = await PostedConfirmationAsync(t.Id, ct) };
                if (await observer.OnRefreshAsync(view, ct) is PostedCalculation pc)
                {
                    stored.Add(pc.RunId);
                    await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.RateRefreshed, RefrigerantEntityTypes.Transaction, t.Id, null, new { transaction_id = t.Id, new_run_id = pc.RunId }, null,
                        SiteId: t.SiteId), ct);
                    // Run 14 R3 (H5): an exceedance produced by the catch-up (no person posted it at the time) is a candidate only
                    if (pc.State == LeakRateStates.Exceeds)
                        await candidates.RaiseAsync(a.Id, t.SiteId, pc.RunId, pc.RunId, t.ServiceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            ExceedanceCandidates.ReasonCatchUp, ct);
                }

                continue;
            }

            foreach (var runId in current)
            {
                var run = await runner.GetAsync(runId, ct);
                // Run 14 R4 (REF-36-AC6; RC6, H5): a run made while the rule set was undetermined is caught up once a person has chosen the rule set
                // for its date: a new run supersedes it (same root) under the chosen set's approved parameters; an exceeding one is a candidate only
                if (LeakRateCalculations.IsOfficial(run.Calculation) && run.Inputs.GetValueOrDefault("rule_set") == ApplianceReads.RuleSetUndetermined && t.ServiceDate is { } decidedDay)
                {
                    var vals = await appliances.ValuesAsync(a.Id, decidedDay, ct);
                    var chosen = ApplianceReads.RuleSetOf(vals);
                    var category = ApplianceReads.Text(vals, ApplianceReads.AttrCategory);
                    if (ApplianceReads.SetCode(chosen) is { } setPart && category is { Length: > 0 } cat && cat != "unknown")
                    {
                        var suffix = run.Calculation == LeakRateObserver.CalcRolling ? "rolling" : LeakRateObserver.MethodAnnualizing;
                        var decided = await runner.RecomputeWithInputsAsync(runId, new Dictionary<string, string> { ["rule_set"] = chosen }, "rule set chosen by a person", ct,
                            $"{LeakRateObserver.SetPrefix}{setPart}.{cat}.{suffix}");
                        if (decided is not null)
                        {
                            stored.Add(decided.Id);
                            await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.RateRefreshed, RefrigerantEntityTypes.Transaction, t.Id, null,
                                new { transaction_id = t.Id, old_run_id = runId, new_run_id = decided.Id, rule_set = chosen }, null, SiteId: t.SiteId), ct);
                            if (decided.Results.GetValueOrDefault("state") == LeakRateStates.Exceeds)
                            {
                                var root = await db.Set<CalcRun>().AsNoTracking().Where(r => r.Id == decided.Id).Select(r => r.RootRunId).SingleAsync(ct);
                                await candidates.RaiseAsync(a.Id, t.SiteId, decided.Id, root, t.ServiceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                                    ExceedanceCandidates.ReasonCatchUp, ct);
                            }

                            continue;
                        }
                    }
                }

                if (run.Inputs.GetValueOrDefault("full_charge_pounds") != "unknown" || t.ServiceDate is not { } day) continue;
                var charge = ApplianceReads.Decimal(await appliances.ValuesAsync(a.Id, day, ct), ApplianceReads.AttrFullCharge);
                if (charge is not { } c || c <= 0m) continue;
                var next = await runner.RecomputeWithInputsAsync(runId, new Dictionary<string, string> { ["full_charge_pounds"] = RefrigerantText.Lb(c) }, "full charge recorded", ct);
                if (next is null) continue;
                stored.Add(next.Id);
                await audit.WriteAsync(new AuditEntry(RefrigerantR2Events.RateRefreshed, RefrigerantEntityTypes.Transaction, t.Id, null,
                    new { transaction_id = t.Id, old_run_id = runId, new_run_id = next.Id }, null, SiteId: t.SiteId), ct);
            }
        }

        return stored;
    }

    /// <summary>R2-1: the seasonal confirmation the person gave at the post, as recorded on its transaction-posted audit row (null when none).</summary>
    private async Task<bool?> PostedConfirmationAsync(Guid transactionId, CancellationToken ct)
    {
        var text = await db.Database.SqlQuery<string>($"""
            SELECT a.new_value ->> 'confirmed_season_change' AS "Value" FROM audit.audit_event a
            WHERE a.action = {RefrigerantEvents.TransactionPosted} AND a.entity_id = {transactionId}
            ORDER BY a.seq LIMIT 1
            """).FirstOrDefaultAsync(ct);
        return text switch { "true" => true, "false" => false, _ => null };
    }
}
