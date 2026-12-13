using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using PS = Wrenchwell.Modules.Calculations.Contracts.CalcParameterSetStates;

namespace Wrenchwell.Modules.Calculations;

/// <summary>
/// Site scope of the calculations area (PEN-06-AC6): a run belongs to a site; a run outside the caller's view sites answers 404 with
/// the body of an unknown id. Parameter sets are organization-wide (written under OnAllSites at the route). A system job has every site.
/// </summary>
public sealed class CalcAccess(IActorContext actor, IAccessEvaluator access)
{
    private EffectiveAccess? _access;

    public bool IsSystem => !ActorKinds.IsEvaluated(actor.ActorKind);

    public Guid ActorId => actor.ActorId;

    public ActorKind Kind => actor.ActorKind;

    private async Task<EffectiveAccess?> AccessAsync(CancellationToken ct)
    {
        if (IsSystem) return null;
        return _access ??= await access.ForUserAsync(actor.ActorId, null, ct);
    }

    /// <summary>The sites the actor views calculation runs at; null means every site.</summary>
    public async Task<IReadOnlySet<Guid>?> ViewSitesAsync(CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        if (a is null) return null;
        if (!a.Grants.TryGetValue($"{Areas.Calculations}.{Actions.View}", out var set)) return new HashSet<Guid>();
        return set.AllSites ? null : set.SiteIds;
    }

    public async Task<bool> HasForSiteAsync(string action, Guid siteId, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        return a is null || a.HasForSite(Areas.Calculations, action, siteId);
    }

    /// <summary>Run 14 R2 (F1327): the actor holds its OWN grant of <paramref name="key"/> (area.verb) at every site (an organization-wide act); a system actor does.</summary>
    public async Task<bool> HoldsEverywhereAsync(string key, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        return a is null || a.OwnSitesFor(key) is { AllSites: true };
    }

    public async Task EnsureVisibleAsync(Guid? siteId, string entity, CancellationToken ct)
    {
        if (siteId is not { } s)
        {
            var a = await AccessAsync(ct);
            if (a is not null && !(a.Grants.TryGetValue($"{Areas.Calculations}.{Actions.View}", out var set) && set.AllSites)) throw new NotFoundException(entity);
            return;
        }

        if (!await HasForSiteAsync(Actions.View, s, ct)) throw new NotFoundException(entity);
    }

    public async Task EnsureAsync(string action, Guid siteId, string entity, string message, CancellationToken ct)
    {
        await EnsureVisibleAsync(siteId, entity, ct);
        if (!await HasForSiteAsync(action, siteId, ct)) throw new ForbiddenException(message);
    }
}

/// <summary>Shared helpers: string values (D3), hashes, problem mapping.</summary>
internal static class CalcSupport
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>D3: every value must be a JSON string; a JSON number (or any other type) is refused with the field's message.</summary>
    public static Dictionary<string, string> Strings(IReadOnlyDictionary<string, JsonElement>? values, IReadOnlyList<CalcField> fields, string what)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (values is null) return result;
        var byName = fields.ToDictionary(f => f.Name, StringComparer.Ordinal);
        foreach (var (k, v) in values)
        {
            if (!byName.TryGetValue(k, out var field)) throw new ValidationException(k, $"{k} is not {what} of this calculation.");
            if (v.ValueKind != JsonValueKind.String)
            {
                throw new ValidationException(k, field is { Type: CalcValueTypes.Decimal, Scale: { } s } ? $"Send quantities as text with {s} decimals" : $"Send {k} as text.");
            }

            result[k] = v.GetString()!;
        }

        return result;
    }

    /// <summary>Checks every declared field is present and parses (decimal scale, date, integer, bool); refusal is 422 on the field.</summary>
    public static void Check(IReadOnlyDictionary<string, string> values, IReadOnlyList<CalcField> fields)
    {
        var args = new CalcArgs(values, fields);
        foreach (var f in fields)
        {
            if (!values.ContainsKey(f.Name))
            {
                if (f.Required) throw new ValidationException(f.Name, $"Enter {f.Name}.");
                continue;
            }

            try
            {
                _ = f.Type switch
                {
                    CalcValueTypes.Decimal => (object)args.Decimal(f.Name),
                    CalcValueTypes.Integer => args.Integer(f.Name),
                    CalcValueTypes.Date => args.Date(f.Name),
                    CalcValueTypes.Bool => args.Bool(f.Name),
                    _ => args.Text(f.Name),
                };
            }
            catch (CalcInputException ex)
            {
                throw new ValidationException(ex.Field, ex.Message);
            }
        }
    }

    public static string Canonical(IReadOnlyDictionary<string, object?> members) => CanonicalJson.Serialize(members);

    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static Dictionary<string, string> Read(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(json, Json) ?? new Dictionary<string, string>(StringComparer.Ordinal);

    public static string Write(IReadOnlyDictionary<string, string> values) =>
        JsonSerializer.Serialize(new SortedDictionary<string, string>(values.ToDictionary(x => x.Key, x => x.Value), StringComparer.Ordinal), Json);

    public static PostgresException? Pg(Exception? ex)
    {
        while (ex is not null)
        {
            if (ex is PostgresException pg) return pg;
            ex = ex.InnerException;
        }

        return null;
    }
}

/// <summary>
/// Parameter sets (PEN-06-AC4, PEN-08-AC4; D1, D2): a pack's or an organization's values for one calculation version, with a citation
/// and effective dates. Drafted (calculations.edit), approved by a different person (calculations.approve; IApprovalPolicy, fixed
/// separation of duties), withdrawn while a draft. Approving a later version closes the open-ended set in force before it (superseded,
/// effective_to = the new start); approved sets of one code never overlap (409 calc_parameter_overlap).
/// </summary>
public sealed class CalcParameterSetService(AppDbContext db, IAuditWriter audit, CalcAccess access, ICalculationRegistry registry, IApprovalPolicy approvals, IClock clock)
{
    private const string Entity = "Parameter set";
    private const string RoundingScaleParameter = "rounding_scale";
    private const string WindowDaysParameter = "window_days";

    /// <remarks>Run 14 R2 (spec R2 section 1 item 10): the additive filters <paramref name="status"/> and <paramref name="packCode"/>.</remarks>
    public async Task<IReadOnlyList<CalcParameterSetView>> ListAsync(string? code, string? calculation, CancellationToken ct = default, string? status = null, string? packCode = null)
    {
        var q = db.Set<CalcParameterSet>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(code)) q = q.Where(s => s.Code == code);
        if (!string.IsNullOrWhiteSpace(calculation)) q = q.Where(s => s.CalculationName == calculation);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.Status == status.Trim());
        if (!string.IsNullOrWhiteSpace(packCode)) q = q.Where(s => s.PackCode == packCode.Trim());
        var rows = await q.OrderBy(s => s.Code).ThenBy(s => s.SetVersion).Take(500).ToListAsync(ct);
        return rows.Select(View).ToList();
    }

    public async Task<CalcParameterSetView> GetAsync(Guid id, CancellationToken ct = default) => View(await RowAsync(id, track: false, ct));

    private readonly Dictionary<string, string?> _owners = new(StringComparer.Ordinal);

    /// <summary>
    /// Run 14 R7 review S1 (ruling F1474, RS): the pack that owns a calculation code: the pack code of any existing set of that code, else the pack
    /// whose content in force for the organization declares the code in calculation_parameter_sets; null for an organization's own code.
    /// </summary>
    internal async Task<string?> OwningPackAsync(string code, CancellationToken ct)
    {
        if (_owners.TryGetValue(code, out var known)) return known;
        var owner = await db.Set<CalcParameterSet>().AsNoTracking().Where(s => s.Code == code && s.PackCode != null).OrderBy(s => s.SetVersion).Select(s => s.PackCode)
            .FirstOrDefaultAsync(ct);
        if (owner is null)
        {
            foreach (var pack in await db.Set<Pack>().AsNoTracking().OrderBy(p => p.Code).Select(p => p.Code).ToListAsync(ct))
            {
                if (!CalcPackContent.Items(await PackSettingReads.ContentAsync(db, pack, null, ct)).Any(i => i.Code == code)) continue;
                owner = pack;
                break;
            }
        }

        _owners[code] = owner;
        return owner;
    }

    private static CodedException PackOwned(string code, string owner) =>
        new(403, CalculationCodes.PackOwnedCode, $"The parameter set {code} belongs to the pack {owner}: only that pack's sets of this code are drafted, approved and used.");

    public async Task<CalcParameterSetView> DraftAsync(CalcParameterSetInput req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var errors = new Dictionary<string, string[]>();
        var code = req.Code?.Trim();
        if (string.IsNullOrEmpty(code) || code.Length > 120 || !System.Text.RegularExpressions.Regex.IsMatch(code, @"^[a-z][a-z0-9_]*(\.[a-z0-9_]+)*$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(100)))
            errors["code"] = ["Enter a code of lower-case letters, digits, underscores and dots (at most 120 characters)."];
        var citation = req.Citation?.Trim();
        if (string.IsNullOrEmpty(citation)) errors["citation"] = ["Enter the source citation of these values."];
        else if (citation.Length > 500) errors["citation"] = ["Keep the citation to 500 characters."];
        if (req.EffectiveFrom is null) errors["effectiveFrom"] = ["Enter the date the values take effect."];
        if (req.EffectiveFrom is { } f && req.EffectiveTo is { } t && t <= f) errors["effectiveTo"] = ["The end date must be after the start date."];
        var calc = string.IsNullOrWhiteSpace(req.Calculation) ? null : registry.Find(req.Calculation.Trim(), req.CalculationVersion);
        if (calc is null) errors["calculation"] = ["Unknown calculation"];
        if (errors.Count > 0) throw new ValidationException(errors);

        var values = CalcSupport.Strings(req.Parameters, calc!.Descriptor.Parameters, "a parameter");
        CalcSupport.Check(values, calc.Descriptor.Parameters);
        if (values.TryGetValue("rounding_mode", out var mode) && !CalcRoundingModes.All.Contains(mode))
            throw new ValidationException("rounding_mode", "Choose the rounding mode half_away_from_zero or half_even.");
        // R1-FIX F5: the ranges the calculations need (the rounding helper refuses a scale outside 0 to 12 only at run time; a window under a day selects nothing)
        var parsed = new CalcArgs(values, calc.Descriptor.Parameters);
        if (values.ContainsKey(RoundingScaleParameter) && parsed.Integer(RoundingScaleParameter) is < 0 or > 12)
            throw new ValidationException(RoundingScaleParameter, "The rounding scale is 0 to 12 decimals.");
        if (values.ContainsKey(WindowDaysParameter) && parsed.Integer(WindowDaysParameter) < 1)
            throw new ValidationException(WindowDaysParameter, "The window is at least 1 day.");

        // Run 14 R7 review S1 (F1474, RS, refuse only): a pack-owned code is drafted only as that pack's set (nothing stored; the 403 is audited as a denial)
        var draftPack = string.IsNullOrWhiteSpace(req.PackCode) ? null : req.PackCode.Trim();
        var owningPack = await OwningPackAsync(code!, ct);
        if (owningPack is { } owner && draftPack != owner) throw PackOwned(code!, owner);
        // Run 13b R4 (FX13b-1): a pack code on a code no pack owns is refused (it would later read as the owner and lock the real pack out)
        // final-head review D3 (strict, RS): a pack code is accepted only for a code that pack's content lists (OwningPackAsync). A made-up pack,
        // or a real pack on a code it does not declare, is refused, so a set never reads as owned by a pack that does not declare it (the test
        // fixtures draft organization-own sets, FX13b-1-AC3/AC4)
        if (draftPack is not null && owningPack is null)
            throw new ValidationException("packCode", "Leave the pack empty for your own set, or use the pack that declares the code.");

        // R1-FIX F4: one code names one calculation version (a run picks its set by code, calculation and version)
        if (await db.Set<CalcParameterSet>().AnyAsync(s => s.Code == code && (s.CalculationName != calc.Name || s.CalculationVersion != calc.Version), ct))
            throw new ValidationException("code", "This code is already used by a parameter set of another calculation or version; choose another code.");

        var next = 1 + (await db.Set<CalcParameterSet>().Where(s => s.Code == code).MaxAsync(s => (int?)s.SetVersion, ct) ?? 0);
        var prior = await db.Set<CalcParameterSet>().AsNoTracking().Where(s => s.Code == code).OrderByDescending(s => s.SetVersion).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        var row = new CalcParameterSet
        {
            Id = Ids.New(), Code = code!, CalculationName = calc.Name, CalculationVersion = calc.Version, SetVersion = next, Parameters = CalcSupport.Write(values),
            Citation = citation!, EffectiveFrom = req.EffectiveFrom!.Value, EffectiveTo = req.EffectiveTo, Status = PS.Draft, PackCode = string.IsNullOrWhiteSpace(req.PackCode) ? null : req.PackCode.Trim(),
            SupersedesId = prior,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (CalcSupport.Pg(ex) is { SqlState: "23505" })
        {
            throw new CodedException(409, CalculationCodes.InvalidTransition, "Another version of this parameter set was saved at the same moment; save again.");
        }

        await audit.WriteAsync(new AuditEntry(CalculationEvents.ParameterSetDrafted, CalculationEntityTypes.ParameterSet, row.Id, null,
            new { code = row.Code, calculation = row.CalculationName, calculation_version = row.CalculationVersion, set_version = row.SetVersion, parameters = values,
                citation = row.Citation, effective_from = row.EffectiveFrom, effective_to = row.EffectiveTo, pack_code = row.PackCode }), ct);
        return View(row);
    }

    public async Task<CalcParameterSetView> ApproveAsync(Guid id, CancellationToken ct = default)
    {
        var row = await RowAsync(id, track: true, ct);
        approvals.EnsureSeparateApprover(row.CreatedBy, access.ActorId, "You drafted this set; another administrator must approve it");
        if (row.Status != PS.Draft) throw new CodedException(409, CalculationCodes.InvalidTransition, "Only a draft parameter set can be approved.");
        // Run 14 R2 (F1327, RC15; RS calculation integrity): a pack's set also needs the content-declared approver verb for the whole organization
        // Run 14 R7 review S1 (F1474, RS): the owning pack of the CODE decides, whatever the drafted row's pack code says (a row of a pack-owned
        // code drafted outside its pack is refused; the owning pack's approver verb is always required)
        var owning = await OwningPackAsync(row.Code, ct);
        if (owning is not null && row.PackCode != owning) throw PackOwned(row.Code, owning);
        var approverVerb = (owning ?? row.PackCode) is { } pack ? CalcPackContent.ApproverVerb(await PackSettingReads.ContentAsync(db, pack, null, ct), row.Code) : null;
        if (approverVerb is not null && !await access.HoldsEverywhereAsync(approverVerb, ct))
            throw new ForbiddenException($"Approving a parameter set of this pack also needs the right {approverVerb} for the whole organization.");
        // the open-ended set in force before this one ends where this one starts (superseded)
        var before = await db.Set<CalcParameterSet>()
            .Where(s => s.Code == row.Code && s.Id != row.Id && s.Status == PS.Approved && s.EffectiveTo == null && s.EffectiveFrom < row.EffectiveFrom)
            .OrderByDescending(s => s.EffectiveFrom).ToListAsync(ct);
        try
        {
            foreach (var b in before)
            {
                b.Status = PS.Superseded;
                b.EffectiveTo = row.EffectiveFrom;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(CalculationEvents.ParameterSetSuperseded, CalculationEntityTypes.ParameterSet, b.Id, new { status = PS.Approved, effective_to = (DateOnly?)null },
                    new { status = PS.Superseded, effective_to = b.EffectiveTo, superseded_by = row.Id, code = b.Code }), ct);
            }

            row.Status = PS.Approved;
            row.ApprovedBy = access.ActorId;
            row.ApprovedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (CalcSupport.Pg(ex) is { SqlState: "WW001", ConstraintName: Run9Values.ParameterSetOverlap })
        {
            throw new CodedException(409, CalculationCodes.ParameterOverlap, "These dates overlap an approved set of the same code.");
        }

        await audit.WriteAsync(new AuditEntry(CalculationEvents.ParameterSetApproved, CalculationEntityTypes.ParameterSet, row.Id, new { status = PS.Draft },
            new
            {
                status = PS.Approved, code = row.Code, set_version = row.SetVersion, effective_from = row.EffectiveFrom, effective_to = row.EffectiveTo, drafted_by = row.CreatedBy,
                approved_by = access.ActorId, pack_code = row.PackCode, approver_verb = approverVerb,
            }), ct);
        return View(row);
    }

    public async Task<CalcParameterSetView> WithdrawAsync(Guid id, CancellationToken ct = default)
    {
        var row = await RowAsync(id, track: true, ct);
        if (row.Status != PS.Draft) throw new CodedException(409, CalculationCodes.InvalidTransition, "Only a draft parameter set can be withdrawn.");
        row.Status = PS.Withdrawn;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CalculationEvents.ParameterSetWithdrawn, CalculationEntityTypes.ParameterSet, row.Id, new { status = PS.Draft },
            new { status = PS.Withdrawn, code = row.Code, set_version = row.SetVersion }), ct);
        return View(row);
    }

    /// <summary>The approved (or superseded) set of <paramref name="code"/> in force on <paramref name="asOf"/> for the calculation version.</summary>
    /// <remarks>Run 14 R7 review S1 (F1474): for a pack-owned code only that pack's sets can be in force (a non-pack row of the code is never used).</remarks>
    internal async Task<CalcParameterSet?> InForceAsync(string code, string calculation, int version, DateOnly asOf, CancellationToken ct)
    {
        var owner = await OwningPackAsync(code, ct);
        return await db.Set<CalcParameterSet>().AsNoTracking()
            .Where(s => s.Code == code && s.CalculationName == calculation && s.CalculationVersion == version && (s.Status == PS.Approved || s.Status == PS.Superseded)
                        && s.EffectiveFrom <= asOf && (s.EffectiveTo == null || asOf < s.EffectiveTo) && (owner == null || s.PackCode == owner))
            .OrderByDescending(s => s.EffectiveFrom).FirstOrDefaultAsync(ct);
    }

    private async Task<CalcParameterSet> RowAsync(Guid id, bool track, CancellationToken ct)
    {
        var q = track ? db.Set<CalcParameterSet>() : db.Set<CalcParameterSet>().AsNoTracking();
        return await q.SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException(Entity);
    }

    internal static CalcParameterSetView View(CalcParameterSet s) => new(s.Id, s.Code, s.CalculationName, s.CalculationVersion, s.SetVersion, CalcSupport.Read(s.Parameters), s.Citation,
        s.EffectiveFrom, s.EffectiveTo, s.Status, s.PackCode, s.SupersedesId, s.CreatedBy, s.ApprovedBy, s.ApprovedAt, s.RowVersion);
}

/// <summary>
/// Stored runs (PEN-06, PEN-07, PEN-09; D2, D3; K507). A run takes the parameter set in force on its as-of date (the site-local date of
/// occurred_at), validates string inputs against the declared fields, stores inputs, prior run ids, results, version and hashes
/// append-only, and audits calculations.run.completed (and calculations.event.emitted per crossed declared event) in the same
/// transaction. A series run whose occurred time is earlier than the latest current run of its series queues a recompute request.
/// Only people (and the recompute job) run calculations: AI, rules, service accounts, contacts and the operator console are refused
/// 403 calculation_actor_not_allowed, and the refusal is audited (calculations.run.refused) in its own transaction.
/// </summary>
public sealed class CalcRunService(
    AppDbContext db, IAuditWriter audit, CalcAccess access, ICalculationRegistry registry, CalcParameterSetService sets, IActorContext actor, IClock clock, RuleLookup rules,
    IServiceScopeFactory scopes, ILogger<CalcRunService> log, ISiteSchedule siteSchedule, IPackRecordSubjectGate packRecords,
    IEnumerable<ICalcRecomputeSource>? recomputeSources = null) : ICalculationRunner
{
    private const string Entity = "Calculation run";
    private const string SkewKey = "clock.skew_tolerance_seconds";
    public const string EngineRules = "calculations.engine";

    public Task<CalcRunView> RunAsync(CalcRunRequest request, CancellationToken ct = default) => RunAsync(request, chainDepth: 0, ct);

    /// <summary>A run from another module (calculated step, event chain): <paramref name="chainDepth"/> is the depth of the event that led here.</summary>
    public async Task<CalcRunView> RunAsync(CalcRunRequest request, int chainDepth, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureActorAsync(request.Calculation, ct);
        var calc = (string.IsNullOrWhiteSpace(request.Calculation) ? null : registry.Find(request.Calculation.Trim(), request.Version))
                   ?? throw new ValidationException("calculation", "Unknown calculation");
        if (request.SiteId is not { } siteId) throw new ValidationException("siteId", "Choose the site the run belongs to.");
        await access.EnsureAsync(Actions.Create, siteId, "Site", "You cannot store calculation runs at this site.", ct);
        if (request.OccurredAt is not { } occurred) throw new ValidationException("occurredAt", "Enter when the event happened.");
        if (occurred > clock.UtcNow.AddSeconds(await rules.IntAsync(RuleSets.Security, SkewKey, ct))) throw new ValidationException("occurredAt", "The event time is in the future");
        if (string.IsNullOrWhiteSpace(request.ParameterSetCode)) throw new ValidationException("parameterSetCode", "Choose the parameter set.");
        var inputs = CalcSupport.Strings(request.Inputs, calc.Descriptor.Inputs, "an input");
        CalcSupport.Check(inputs, calc.Descriptor.Inputs);
        if ((request.SubjectKind is null) != (request.SubjectId is null)) throw new ValidationException("subjectId", "Give the subject kind and id together.");
        var seriesKey = string.IsNullOrWhiteSpace(request.SeriesKey) ? null : request.SeriesKey.Trim();
        if (calc.Descriptor.SeriesScope == CalcSeriesScopes.Series && seriesKey is null) throw new ValidationException("seriesKey", "This calculation keeps a running series; give its series key.");

        if (request.SubjectKind is { } subjectKind && request.SubjectId is { } subjectId) await EnsureSubjectAtSiteAsync(subjectKind.Trim(), subjectId, siteId, ct);
        var zone = await ZoneAsync(siteId, ct);
        var asOf = SiteDateMath.ToSiteLocalDate(occurred, zone);
        var set = await sets.InForceAsync(request.ParameterSetCode.Trim(), calc.Name, calc.Version, asOf, ct)
                  ?? throw new CodedException(422, CalculationCodes.NoParameterSet, $"No approved parameter set {request.ParameterSetCode.Trim()} is in force on {asOf:yyyy-MM-dd}.");
        var sources = await InputSourcesAsync(request.InputSources, calc.Descriptor.Inputs, siteId, ct);
        var row = await StoreAsync(calc, set, inputs, occurred, asOf, siteId, request.SubjectKind, request.SubjectId, seriesKey, chainDepth, null, null, null, ct, sources);

        // PEN-09: a run earlier than the latest current run of its series asks the recompute job to redo the later runs
        if (seriesKey is not null && await LaterRunsExistAsync(calc.Name, seriesKey, row, ct)) await QueueRecomputeAsync(row, ct);
        return await ViewAsync(row, ct);
    }

    private const string SubjectWorkOrder = "work_order";
    private const string SubjectAsset = "asset";
    private const string SubjectPackRecord = "pack_record";

    /// <summary>
    /// Run 9 R2 (PEN-17, K500+ fork): the inputs a run took from an attribute, stored with the run so a correction of the attribute finds the runs
    /// that used it. Each entry names an input of the calculation, kind attribute, the subject (an asset of the organization), the attribute
    /// code and the as-of date (422 otherwise). Stored as canonical JSON text; null when none. Run 9 R3-FIX X1: the asset is at the run's site
    /// (as the subject of a run, EnsureSubjectAtSiteAsync), so the attribute recompute never copies another site's value into the run.
    /// </summary>
    private async Task<string?> InputSourcesAsync(IReadOnlyDictionary<string, JsonElement>? sources, IReadOnlyList<CalcField> fields, Guid siteId, CancellationToken ct)
    {
        if (sources is null || sources.Count == 0) return null;
        var result = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (input, v) in sources)
        {
            if (!fields.Any(f => f.Name == input)) throw new ValidationException("inputSources", $"{input} is not an input of this calculation.");
            if (v.ValueKind != JsonValueKind.Object) throw new ValidationException("inputSources", $"Describe the source of {input} as an object.");
            string? Str(string key) => v.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            if (Str("kind") != CalcInputSources.KindAttribute) throw new ValidationException("inputSources", $"The source of {input} must be of kind attribute.");
            if (Str("subjectKind") != SubjectAsset || !Guid.TryParse(Str("subjectId"), out var subject) || !await AssetAtSiteAsync(subject, siteId, ct))
                throw new ValidationException("inputSources", $"The source of {input} names an asset of the run's site.");
            var code = Str("attributeCode");
            if (string.IsNullOrWhiteSpace(code) || code.Length > 60) throw new ValidationException("inputSources", $"The source of {input} names the attribute code.");
            if (!DateOnly.TryParseExact(Str("asOf"), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var asOf))
                throw new ValidationException("inputSources", $"The source of {input} gives its as-of date (yyyy-MM-dd).");
            result[input] = new SortedDictionary<string, object?>(StringComparer.Ordinal)
            {
                ["asOf"] = asOf.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), ["attributeCode"] = code.Trim(), ["kind"] = CalcInputSources.KindAttribute,
                ["subjectId"] = subject.ToString("D"), ["subjectKind"] = SubjectAsset,
            };
        }

        return JsonSerializer.Serialize(result);
    }

    /// <summary>Run 9 R2 (PEN-17): the attribute recompute (system job): a new run with the replaced inputs, formatted to their declared scale.</summary>
    public async Task<CalcRunView?> RecomputeWithInputsAsync(Guid runId, IReadOnlyDictionary<string, string> inputs, string reason, CancellationToken ct = default,
        string? parameterSetCode = null)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var old = await db.Set<CalcRun>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, ct);
        if (old is null || await db.Set<CalcRun>().AsNoTracking().AnyAsync(r => r.SupersedesRunId == old.Id, ct)) return null;
        var calc = registry.Find(old.CalculationName, old.CalculationVersion);
        if (calc is null) return null;
        var values = CalcSupport.Read(old.Inputs);
        var changed = false;
        foreach (var (name, raw) in inputs)
        {
            var field = calc.Descriptor.Inputs.FirstOrDefault(f => f.Name == name);
            if (field is null || !values.ContainsKey(name)) return null;
            var value = raw;
            if (field.Type == CalcValueTypes.Decimal && field.Scale is { } scale)
            {
                if (!decimal.TryParse(raw, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d) || decimal.Round(d, scale) != d) return null;
                value = d.ToString("F" + scale.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
            }

            if (values[name] == value) continue;
            values[name] = value;
            changed = true;
        }

        if (!changed) return null;
        CalcSupport.Check(values, calc.Descriptor.Inputs);
        var set = await db.Set<CalcParameterSet>().AsNoTracking().SingleAsync(s => s.Id == old.ParameterSetId, ct);
        // Run 14 R4 (REF-36-AC6): an input that decides the parameter set (the rule set) takes the approved set of the named code in force on the as-of date
        if (parameterSetCode is not null && parameterSetCode != set.Code)
        {
            if (await sets.InForceAsync(parameterSetCode, calc.Name, calc.Version, old.AsOfDate, ct) is not { } chosen) return null;
            set = chosen;
        }

        var text = reason.Length > 1000 ? reason[..1000] : reason;
        var row = await StoreAsync(calc, set, values, old.OccurredAt, old.AsOfDate, old.SiteId, old.SubjectKind, old.SubjectId, old.SeriesKey, old.ChainDepth, old, text, null, ct,
            old.InputSources);
        if (row.SeriesKey is { } seriesKey && await LaterRunsExistAsync(calc.Name, seriesKey, row, ct)) await QueueRecomputeAsync(row, ct);
        return await ViewAsync(row, ct);
    }

    /// <summary>Run 9 R3-FIX X1: the asset exists and its location is under the site (a site is the root node of its location tree).</summary>
    private Task<bool> AssetAtSiteAsync(Guid assetId, Guid siteId, CancellationToken ct) =>
        (from a in db.Set<Asset>().AsNoTracking()
         join c in db.Set<LocationClosure>().AsNoTracking() on a.LocationId equals c.DescendantId
         where a.Id == assetId && c.AncestorId == siteId
         select a.Id).AnyAsync(ct);

    /// <summary>
    /// R1-FIX S1: a run names a subject of its own site: a work order (or an asset, by its location) of another site, or an unknown id, answers 404
    /// with the body of an unknown id. Other subject kinds carry no site of their own and are not checked here.
    /// </summary>
    private async Task EnsureSubjectAtSiteAsync(string kind, Guid id, Guid siteId, CancellationToken ct)
    {
        var found = kind switch
        {
            SubjectWorkOrder => await db.Set<WorkOrder>().AsNoTracking().AnyAsync(w => w.Id == id && w.SiteId == siteId, ct),
            SubjectAsset => await (from a in db.Set<Asset>().AsNoTracking()
                                   join c in db.Set<LocationClosure>().AsNoTracking() on a.LocationId equals c.DescendantId
                                   where a.Id == id && c.AncestorId == siteId // a site is the root node of its location tree
                                   select a.Id).AnyAsync(ct),
            // Run 9 R2 (PEN-13 records as subjects); Run 9 Gate 4 V13: and the caller sees it by the detail rule (a hidden type, an external
            // account's scope), so a hidden record answers exactly as an unknown one
            SubjectPackRecord => await db.Set<PackRecord>().AsNoTracking().AnyAsync(r => r.Id == id && r.SiteId == siteId, ct)
                                 && (await packRecords.VisibleAsync([id], ct)).Contains(id),
            _ => true,
        };
        if (!found) throw new NotFoundException(kind == SubjectAsset ? "Asset" : kind == SubjectPackRecord ? "Pack record" : "Work order");
    }

    public async Task<CalcRunView> GetAsync(Guid runId, CancellationToken ct = default) => await ViewAsync(await VisibleAsync(runId, ct), ct);

    public async Task<IReadOnlyList<CalcRunView>> ListAsync(string? seriesKey, string? calculation, CancellationToken ct = default)
    {
        var sites = await access.ViewSitesAsync(ct);
        var q = db.Set<CalcRun>().AsNoTracking();
        if (sites is not null) q = q.Where(r => r.SiteId != null && sites.Contains(r.SiteId.Value));
        if (!string.IsNullOrWhiteSpace(seriesKey)) q = q.Where(r => r.SeriesKey == seriesKey);
        if (!string.IsNullOrWhiteSpace(calculation)) q = q.Where(r => r.CalculationName == calculation);
        var rows = await q.OrderBy(r => r.OccurredAt).ThenBy(r => r.CreatedAt).ThenBy(r => r.Id).Take(500).ToListAsync(ct);
        // Run 9 Gate 4 V13: a run whose pack record subject the caller cannot see is left out (as the detail answers it the unknown-id 404)
        var subjects = rows.Where(r => r.SubjectKind == SubjectPackRecord && r.SubjectId is not null).Select(r => r.SubjectId!.Value).Distinct().ToList();
        if (subjects.Count > 0)
        {
            var visible = await packRecords.VisibleAsync(subjects, ct);
            rows = [.. rows.Where(r => r.SubjectKind != SubjectPackRecord || r.SubjectId is not { } s || visible.Contains(s))];
        }

        return await ViewsAsync(rows, ct); // R1-FIX LOW-b: three statements for any page (runs, their sets, their superseding runs)
    }

    /// <summary>PEN-06-AC2: a correction is a new run that supersedes the old one (once; 409 calc_run_already_superseded); the old run is never edited.</summary>
    public async Task<CalcRunView> SupersedeAsync(Guid runId, CalcSupersedeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureActorAsync(null, ct);
        var old = await VisibleAsync(runId, ct);
        await access.EnsureAsync(Actions.Create, old.SiteId!.Value, Entity, "You cannot correct calculation runs at this site.", ct);
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < 3) throw new ValidationException("reason", "Say why the run is corrected (at least 3 characters).");
        if (reason.Length > 1000) throw new ValidationException("reason", "Keep the reason to 1000 characters.");
        if (await db.Set<CalcRun>().AnyAsync(r => r.SupersedesRunId == old.Id, ct)) throw Superseded();
        var calc = registry.Find(old.CalculationName, old.CalculationVersion) ?? throw new ValidationException("calculation", "Unknown calculation");
        var inputs = CalcSupport.Read(old.Inputs);
        foreach (var (k, v) in CalcSupport.Strings(request.Inputs, calc.Descriptor.Inputs, "an input")) inputs[k] = v;
        CalcSupport.Check(inputs, calc.Descriptor.Inputs);
        var set = await db.Set<CalcParameterSet>().AsNoTracking().SingleAsync(s => s.Id == old.ParameterSetId, ct);
        var occurred = old.OccurredAt;
        var asOf = old.AsOfDate;
        if (request.OccurredAt is not null || request.AsOfDate is not null)
        {
            // R-FIX2 CR-b: the correction moves to the source's new event time: its as-of date and the parameter set in force on it are taken again
            occurred = request.OccurredAt ?? old.OccurredAt;
            if (occurred > clock.UtcNow.AddSeconds(await rules.IntAsync(RuleSets.Security, SkewKey, ct))) throw new ValidationException("occurredAt", "The event time is in the future");
            // Run 9 R3-FIX Y3: the as-of date in the zone in force at the event (a later zone change never moves it)
            asOf = SiteDateMath.ToSiteLocalDate(occurred, await siteSchedule.ZoneAtAsync(old.SiteId!.Value, occurred, ct));
            // Run 13 R5 FX13-3 C1 (High; Developer ruling): the as-of date is the event's site date, never the client's. A different asOfDate is
            // refused, so a correction is never compared with a parameter set that was not in force at the event (limit_exceeded follows the set)
            if (request.AsOfDate is { } sent && sent != asOf)
                throw new ValidationException("asOfDate", $"The as-of date is the event's site date ({asOf:yyyy-MM-dd}); change the event time instead.");
            set = await sets.InForceAsync(set.Code, calc.Name, calc.Version, asOf, ct)
                  ?? throw new CodedException(422, CalculationCodes.NoParameterSet, $"No approved parameter set {set.Code} is in force on {asOf:yyyy-MM-dd}.");
        }

        // R1-FIX F1: the priors are rebuilt from the current series (never the stale stored ids), and a correction with later runs in its series
        // queues the recompute that replaces them over the corrected value
        var row = await StoreAsync(calc, set, inputs, occurred, asOf, old.SiteId, old.SubjectKind, old.SubjectId, old.SeriesKey, old.ChainDepth, old, reason,
            null, ct);
        if (row.SeriesKey is { } seriesKey && await LaterRunsExistAsync(calc.Name, seriesKey, row, ct)) await QueueRecomputeAsync(row, ct);
        return await ViewAsync(row, ct);
    }

    /// <summary>PEN-06-AC1: recomputes a stored run from its stored inputs, parameter set, version and prior runs; stores nothing.</summary>
    public async Task<CalcReplayView> ReplayAsync(Guid runId, CancellationToken ct = default)
    {
        var run = await VisibleAsync(runId, ct);
        var calc = registry.Find(run.CalculationName, run.CalculationVersion) ?? throw new ValidationException("calculation", "Unknown calculation");
        var set = await db.Set<CalcParameterSet>().AsNoTracking().SingleAsync(s => s.Id == run.ParameterSetId, ct);
        var priors = await PriorsAsync(run.PriorRunIds, ct);
        var results = Compute(calc, CalcSupport.Read(run.Inputs), set, priors);
        var hash = CalcSupport.Sha256(Canonical(results));
        var match = string.Equals(hash, run.ResultHash, StringComparison.Ordinal);
        await audit.WriteAsync(new AuditEntry(CalculationEvents.RunReplayed, CalculationEntityTypes.Run, run.Id, null,
            new { calculation = run.CalculationName, version = run.CalculationVersion, match, result_hash = run.ResultHash, replayed_hash = hash }, null, SiteId: run.SiteId), ct);
        return new CalcReplayView(run.Id, match, CalcSupport.Read(run.Results), results, run.ResultHash, hash);
    }

    // ------------------------------------------------------------------------------------------------ recompute (PEN-09)

    /// <summary>
    /// PEN-09: one pending request: every later current run of the series is superseded, in occurred-at order (ties by recorded time, then
    /// id), by a run recomputed over its new priors (actor system job; reason "Recomputed after late entry ..."). A retry finds an existing
    /// supersession by its unique key and continues. Marks the request done and audits calculations.recompute.completed in the same unit.
    /// </summary>
    public async Task<bool> RecomputeAsync(Guid requestId, CancellationToken ct)
    {
        // Run 14 R7 review C1: the series advisory lock FIRST, before the request row is changed (the order of QueueRecomputeAsync: advisory
        // lock, then row), so a poster and the worker never wait on each other in the opposite order
        // Run 13b R4 (FX13b-5): the state is read with the series key, and a request that is no longer pending returns before the lock
        var head = await db.Set<CalcRecomputeRequest>().AsNoTracking().Where(r => r.Id == requestId).Select(r => new { r.SeriesKey, r.State }).SingleOrDefaultAsync(ct);
        if (head is null || head.State != CalcRecomputeStates.Pending) return false;
        var seriesKey = head.SeriesKey;
        // Run 14 R7 review finding 1 (RS calculation integrity): the series lock QueueRecomputeAsync takes, held to the end of this unit, BEFORE the
        // later runs are read: a late run being posted is committed (and seen below) before the read, or is posted after this request is done
        // (and queues its own request); a late run can never fall between the read and the Done
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"calc.recompute:" + db.ScopeOrgId?.ToString("N") + ":" + seriesKey}, 0))", ct);
        var request = await db.Set<CalcRecomputeRequest>().SingleOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null || request.State != CalcRecomputeStates.Pending) return false;
        request.Attempts++;
        try
        {
            await db.SaveChangesAsync(ct); // row_version: a second worker conflicts here and stops
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }

        CalcRun trigger;
        if (request.TriggerRunId is { } triggerId) trigger = await db.Set<CalcRun>().AsNoTracking().SingleAsync(r => r.Id == triggerId, ct);
        else
        {
            // Run 14 R7 (REF-69; F1472, M256): a request of a source (an accepted imported history row): the job stores the source's run first
            // (actor system job, the person's accept being the recorded decision), then recomputes the later runs of the series after it
            var stored = await StoreSourceRunAsync(request, ct);
            if (stored is null)
            {
                request.State = CalcRecomputeStates.Done;
                request.DoneAt = clock.UtcNow;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(CalculationEvents.RecomputeCompleted, CalculationEntityTypes.RecomputeRequest, request.Id, new { state = CalcRecomputeStates.Pending },
                    new { state = CalcRecomputeStates.Done, source_kind = request.SourceKind, source_id = request.SourceId, series_key = request.SeriesKey, superseded = Array.Empty<Guid>(),
                        new_runs = Array.Empty<Guid>() }), ct);
                return true;
            }

            trigger = stored;
        }

        var calc = registry.Find(trigger.CalculationName, trigger.CalculationVersion) ?? throw new InvalidOperationException("calculation no longer registered");
        // R1-FIX F6: the series is per site (the trigger's site); F3: occurred-at order, ties by the root run id (UUIDv7, the original order)
        var later = (await CurrentSeriesAsync(trigger.CalculationName, request.SeriesKey, trigger.SiteId, trigger.OccurredAt, null, ct)).Where(r => After(r, trigger)).ToList();
        var replaced = new List<Guid>();
        var superseded = new List<Guid>();
        foreach (var old in later)
        {
            if (await db.Set<CalcRun>().AsNoTracking().AnyAsync(r => r.SupersedesRunId == old.Id, ct)) continue; // a retry: already superseded
            var set = await db.Set<CalcParameterSet>().AsNoTracking().SingleAsync(s => s.Id == old.ParameterSetId, ct);
            var row = await StoreAsync(calc, set, CalcSupport.Read(old.Inputs), old.OccurredAt, old.AsOfDate, old.SiteId, old.SubjectKind, old.SubjectId, old.SeriesKey,
                old.ChainDepth, old, $"Recomputed after late entry {trigger.Id}", null, ct);
            replaced.Add(old.Id);
            superseded.Add(row.Id);
        }

        request.State = CalcRecomputeStates.Done;
        request.DoneAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CalculationEvents.RecomputeCompleted, CalculationEntityTypes.RecomputeRequest, request.Id, new { state = CalcRecomputeStates.Pending },
            new { state = CalcRecomputeStates.Done, trigger_run_id = trigger.Id, series_key = request.SeriesKey, superseded = replaced, new_runs = superseded }, // R1-FIX LOW-a
            null, SiteId: trigger.SiteId), ct);
        return true;
    }

    /// <summary>Run 14 R7 (F1472): the run a request's source asks for, stored by the job under the set in force on its site-local date; null when the source has nothing to store.</summary>
    private async Task<CalcRun?> StoreSourceRunAsync(CalcRecomputeRequest request, CancellationToken ct)
    {
        var source = recomputeSources?.FirstOrDefault(s => s.SourceKind == request.SourceKind) ?? throw new InvalidOperationException("recompute source not registered");
        // review finding 2: a run already stored for the source triggers the later runs (never a silent Done); a source that cannot be computed
        // throws from RunOfAsync (the worker records the attempt and its error; failed and audited at the attempt cap)
        if (await source.StoredRunIdAsync(request.SourceId!.Value, ct) is { } existing) return await db.Set<CalcRun>().AsNoTracking().SingleAsync(r => r.Id == existing, ct);
        var spec = await source.RunOfAsync(request.SourceId!.Value, ct);
        if (spec is null) return null;
        var calc = registry.Find(spec.Calculation, spec.Version) ?? throw new InvalidOperationException("calculation no longer registered");
        var inputs = new Dictionary<string, string>(spec.Inputs, StringComparer.Ordinal);
        CalcSupport.Check(inputs, calc.Descriptor.Inputs);
        var asOf = SiteDateMath.ToSiteLocalDate(spec.OccurredAt, await ZoneAsync(spec.SiteId, ct));
        var set = await sets.InForceAsync(spec.ParameterSetCode, calc.Name, calc.Version, asOf, ct)
                  ?? throw new CodedException(422, CalculationCodes.NoParameterSet, $"No approved parameter set {spec.ParameterSetCode} is in force on {asOf:yyyy-MM-dd}.");
        var row = await StoreAsync(calc, set, inputs, spec.OccurredAt, asOf, spec.SiteId, spec.SubjectKind, spec.SubjectId, spec.SeriesKey, 0, null, null, null, ct);
        await source.StoredAsync(request.SourceId!.Value, row.Id, CalcSupport.Read(row.Results), ct);
        return row;
    }

    private const string MaxAttemptsKey = "recompute_max_attempts";

    /// <summary>Run 14 R7 review H2: the attempts of a recompute request when calculations.engine has no recompute_max_attempts (operational retry bound).</summary>
    public const int DefaultMaxAttempts = 5;
    private const int LastErrorMax = 500; // ck on calc_recompute_request.last_error (M084)

    /// <summary>
    /// R1-FIX F2: after a failed attempt (rolled back to its savepoint) the request keeps the attempt and a short last error (exception type and
    /// message, no input values); at calculations.engine recompute_max_attempts (rule data) it is failed and calculations.recompute.failed is
    /// audited, so the job stops retrying it. No cap value in rule data: DefaultMaxAttempts applies (Run 14 R7 review H2; before, the request stayed pending).
    /// </summary>
    internal async Task RecordFailedAttemptAsync(Guid requestId, Exception error, CancellationToken ct)
    {
        var request = await db.Set<CalcRecomputeRequest>().SingleOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null || request.State != CalcRecomputeStates.Pending) return;
        // R-FIX2 CR-c (RS audit): only authored text is stored; any other exception (a database error names key values) keeps its type name only
        var text = error is DomainException ? $"{error.GetType().Name}: {error.Message}" : error.GetType().Name;
        request.Attempts++;
        request.LastError = text.Length > LastErrorMax ? text[..LastErrorMax] : text;
        // Run 14 R7 review H2: without the rule key the job stops after DefaultMaxAttempts (a technical retry bound, not a rule number), failed and audited
        var cap = (await rules.TryGetAsync(EngineRules, MaxAttemptsKey, null, ct))?.Number ?? DefaultMaxAttempts;
        var capped = cap is { } max && request.Attempts >= max;
        if (capped) request.State = CalcRecomputeStates.Failed;
        await db.SaveChangesAsync(ct);
        if (!capped) return;
        var site = await db.Set<CalcRun>().AsNoTracking().Where(r => r.Id == request.TriggerRunId).Select(r => r.SiteId).SingleOrDefaultAsync(ct);
        await audit.WriteAsync(new AuditEntry(CalculationEvents.RecomputeFailed, CalculationEntityTypes.RecomputeRequest, request.Id, new { state = CalcRecomputeStates.Pending },
            new { state = CalcRecomputeStates.Failed, trigger_run_id = request.TriggerRunId, series_key = request.SeriesKey, attempts = request.Attempts, max_attempts = cap, last_error = request.LastError },
            null, SiteId: site), ct);
        log.LogWarning("Calculation recompute request {RequestId} failed after {Attempts} attempts", request.Id, request.Attempts);
    }

    public async Task<IReadOnlyList<Guid>> PendingRecomputeAsync(CancellationToken ct) =>
        await db.Set<CalcRecomputeRequest>().AsNoTracking().Where(r => r.State == CalcRecomputeStates.Pending).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => r.Id).Take(200).ToListAsync(ct);

    public async Task<IReadOnlyList<CalcRecomputeRequestView>> RecomputeRequestsAsync(string? state, CancellationToken ct = default)
    {
        var sites = await access.ViewSitesAsync(ct);
        // Run 14 R7 (M256, F1472): a request of a source has no trigger run; its site is the source's (the same site scope)
        var q = from r in db.Set<CalcRecomputeRequest>().AsNoTracking()
                join t in db.Set<CalcRun>().AsNoTracking() on r.TriggerRunId equals (Guid?)t.Id into tj
                from t in tj.DefaultIfEmpty()
                select new { r, SiteId = t == null ? null : t.SiteId };
        if (!string.IsNullOrWhiteSpace(state)) q = q.Where(x => x.r.State == state);
        var rows = await q.OrderBy(x => x.r.CreatedAt).Take(500).ToListAsync(ct);
        var list = new List<CalcRecomputeRequestView>();
        foreach (var x in rows)
        {
            var site = x.SiteId;
            if (x.r.TriggerRunId is null && x.r.SourceId is { } sid)
                site = recomputeSources?.FirstOrDefault(s => s.SourceKind == x.r.SourceKind) is { } src ? await src.SiteOfAsync(sid, ct) : null;
            if (x.r.TriggerRunId is null && site is null) continue; // a source not visible to the caller
            if (sites is not null && (site is null || !sites.Contains(site.Value))) continue;
            list.Add(new CalcRecomputeRequestView(x.r.Id, x.r.TriggerRunId, x.r.SeriesKey, x.r.State, x.r.Attempts, x.r.CreatedAt, x.r.DoneAt)
            {
                SourceKind = x.r.SourceKind, SourceId = x.r.SourceId,
            });
        }

        return list;
    }

    // ------------------------------------------------------------------------------------------------ store

    private async Task<CalcRun> StoreAsync(
        ICalculation calc, CalcParameterSet set, Dictionary<string, string> inputs, DateTimeOffset occurred, DateOnly asOf, Guid? siteId, string? subjectKind, Guid? subjectId,
        string? seriesKey, int chainDepth, CalcRun? supersedes, string? reason, IReadOnlyList<Guid>? fixedPriors, CancellationToken ct, string? inputSources = null)
    {
        // series priors: the current runs of the series inside window_days before this run (replay reads the stored ids)
        List<CalcRun> priorRows = [];
        if (calc.Descriptor.SeriesScope == CalcSeriesScopes.Series && seriesKey is not null)
        {
            var parameters = new CalcArgs(CalcSupport.Read(set.Parameters), calc.Descriptor.Parameters);
            var window = parameters.Has("window_days") ? parameters.Integer("window_days") : (int?)null;
            // R1-FIX F3: the probe takes the replaced run's place in the order (its root); a new run comes after every run of the same time
            var probe = new CalcRun { Id = supersedes?.Id ?? Guid.AllBitsSet, OccurredAt = occurred, RootRunId = supersedes?.RootRunId ?? Guid.AllBitsSet };
            priorRows = (await CurrentSeriesAsync(calc.Name, seriesKey, siteId, window is null ? null : occurred.AddDays(-window.Value), occurred, ct))
                .Where(r => r.Id != supersedes?.Id && After(probe, r) && (window is null || r.OccurredAt > occurred.AddDays(-window.Value))).ToList();
        }

        var priorIds = fixedPriors?.ToList() ?? priorRows.Select(r => r.Id).ToList();
        var priors = fixedPriors is null ? priorRows.Select(Prior).ToList() : await PriorsAsync(fixedPriors, ct);
        var results = Compute(calc, inputs, set, priors);
        var events = Crossed(calc, results, CalcSupport.Read(set.Parameters));
        var row = new CalcRun
        {
            Id = Ids.New(), SiteId = siteId, CalculationName = calc.Name, CalculationVersion = calc.Version, ParameterSetId = set.Id, Inputs = CalcSupport.Write(inputs),
            Results = CalcSupport.Write(results), PriorRunIds = [.. priorIds], EmittedEvents = [.. events.Select(e => CalcEventCodes.Code(e.EventName))], AsOfDate = asOf,
            OccurredAt = occurred, ActorKind = ActorKinds.ToDb(access.Kind), SubjectKind = subjectKind, SubjectId = subjectId, SeriesKey = seriesKey,
            ChainDepth = (short)chainDepth, SupersedesRunId = supersedes?.Id, CorrectionReason = reason, InputSources = inputSources ?? supersedes?.InputSources,
        };
        row.RootRunId = supersedes?.RootRunId ?? row.Id;
        row.InputHash = CalcSupport.Sha256(Canonical(new Dictionary<string, string>(inputs)
        {
            ["~calculation"] = calc.Name, ["~version"] = calc.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), ["~parameter_set"] = set.Id.ToString("D"),
            ["~priors"] = string.Join(',', priorIds),
        }));
        row.ResultHash = CalcSupport.Sha256(Canonical(results));
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (CalcSupport.Pg(ex) is { SqlState: "23505", ConstraintName: Run9Values.RunSupersedesUnique })
        {
            db.Entry(row).State = EntityState.Detached;
            throw Superseded();
        }

        await audit.WriteAsync(new AuditEntry(supersedes is null ? CalculationEvents.RunCompleted : CalculationEvents.RunSuperseded, CalculationEntityTypes.Run, row.Id,
            supersedes is null ? null : new { run_id = supersedes.Id, result_hash = supersedes.ResultHash },
            new
            {
                calculation = calc.Name, version = calc.Version, parameter_set_id = set.Id, parameter_set_code = set.Code, parameter_set_version = set.SetVersion, results, result_hash = row.ResultHash,
                input_hash = row.InputHash, occurred_at = occurred, as_of_date = asOf, series_key = seriesKey, supersedes_run_id = supersedes?.Id, root_run_id = row.RootRunId,
                chain_depth = chainDepth, actor_kind = row.ActorKind,
            }, reason, SiteId: siteId), ct);
        foreach (var e in events)
        {
            await audit.WriteAsync(new AuditEntry(CalculationEvents.EventEmitted, CalculationEntityTypes.Run, row.Id, null,
                new
                {
                    // Run 14 R2 (F1330, RC3): calculation_name, rule_set and the parameter set code let a clock template filter on the calculation and rule set
                    event_name = e.EventName, event_code = CalcEventCodes.Code(e.EventName), run_id = row.Id, root_run_id = row.RootRunId, calculation = calc.Name, version = calc.Version,
                    calculation_name = calc.Name, rule_set = CalcSupport.Read(set.Parameters).GetValueOrDefault("rule_set"), parameter_set_code = set.Code,
                    result = results[e.ResultName], limit = CalcSupport.Read(set.Parameters).GetValueOrDefault(e.LimitParameter), occurred_at = occurred, chain_depth = chainDepth,
                    subject_kind = subjectKind, subject_id = subjectId,
                }, null, SiteId: siteId), ct);
        }

        return row;
    }

    private static IReadOnlyDictionary<string, string> Compute(ICalculation calc, IReadOnlyDictionary<string, string> inputs, CalcParameterSet set, IReadOnlyList<CalcPriorRun> priors)
    {
        try
        {
            return calc.Calculate(new CalcArgs(inputs, calc.Descriptor.Inputs), new CalcArgs(CalcSupport.Read(set.Parameters), calc.Descriptor.Parameters), priors);
        }
        catch (CalcInputException ex)
        {
            throw new ValidationException(ex.Field, ex.Message);
        }
    }

    private static List<CalcEventSpec> Crossed(ICalculation calc, IReadOnlyDictionary<string, string> results, IReadOnlyDictionary<string, string> parameters)
    {
        var crossed = new List<CalcEventSpec>();
        foreach (var e in calc.Descriptor.Events)
        {
            if (!results.TryGetValue(e.ResultName, out var r) || !parameters.TryGetValue(e.LimitParameter, out var l)) continue;
            if (CalcMath.Compare(CalcMath.ParseDecimal(e.ResultName, r, null), e.Comparison, CalcMath.ParseDecimal(e.LimitParameter, l, null))) crossed.Add(e);
        }

        return crossed;
    }

    /// <summary>
    /// The current (not superseded) runs of a series at one site (R1-FIX F6: the site is part of the series identity), in occurred-at order with
    /// ties by the root run id (R1-FIX F3: a UUIDv7, so a replacement keeps the original run's place), then id. LOW-c: only the occurred-at range
    /// [<paramref name="from"/>, <paramref name="to"/>] is read; a superseding run always keeps the occurred time of the run it replaces, so the
    /// superseded runs of the range are seen inside the range.
    /// </summary>
    private async Task<List<CalcRun>> CurrentSeriesAsync(string calculation, string seriesKey, Guid? siteId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var q = db.Set<CalcRun>().AsNoTracking().Where(r => r.CalculationName == calculation && r.SeriesKey == seriesKey && r.SiteId == siteId);
        if (from is { } f) q = q.Where(r => r.OccurredAt >= f);
        if (to is { } t) q = q.Where(r => r.OccurredAt <= t);
        var all = await q.ToListAsync(ct);
        var superseded = all.Where(r => r.SupersedesRunId != null).Select(r => r.SupersedesRunId!.Value).ToHashSet();
        return all.Where(r => !superseded.Contains(r.Id)).OrderBy(r => r.OccurredAt).ThenBy(r => r.RootRunId).ThenBy(r => r.Id).ToList();
    }

    /// <summary>True when <paramref name="a"/> comes after <paramref name="b"/> in occurred-at order (R1-FIX F3: ties by the root run id, then id).</summary>
    private static bool After(CalcRun a, CalcRun b) =>
        a.OccurredAt != b.OccurredAt ? a.OccurredAt > b.OccurredAt : a.RootRunId != b.RootRunId ? a.RootRunId.CompareTo(b.RootRunId) > 0 : a.Id.CompareTo(b.Id) > 0;

    private async Task<bool> LaterRunsExistAsync(string calculation, string seriesKey, CalcRun run, CancellationToken ct) =>
        (await CurrentSeriesAsync(calculation, seriesKey, run.SiteId, run.OccurredAt, null, ct)).Any(r => r.Id != run.Id && After(r, run));

    private async Task QueueRecomputeAsync(CalcRun run, CancellationToken ct)
    {
        // Run 14 R7 (REF-72-AC5): at most one pending request per series. Concurrent late runs of one series are serialized by an advisory lock
        // of the organization and series; a pending request whose trigger comes at or before this run (same calculation and site) already
        // recomputes every run after it, this one included, so nothing is queued. A pending request whose trigger comes after this run is
        // covered by the new, earlier request: it is marked done (coalesced, audited), never deleted. No result is edited in place.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"calc.recompute:" + db.ScopeOrgId?.ToString("N") + ":" + run.SeriesKey}, 0))", ct);
        var pending = await (from q in db.Set<CalcRecomputeRequest>().AsNoTracking() // read only: the mark below is one conditional UPDATE
                             join t in db.Set<CalcRun>().AsNoTracking() on q.TriggerRunId equals (Guid?)t.Id
                             where q.SeriesKey == run.SeriesKey && q.CalculationName == run.CalculationName && q.State == CalcRecomputeStates.Pending && t.SiteId == run.SiteId
                             select new { Request = q, Trigger = t }).ToListAsync(ct);
        if (pending.Any(p => p.Trigger.Id == run.Id || !After(p.Trigger, run))) return;
        var request = new CalcRecomputeRequest { Id = Ids.New(), TriggerRunId = run.Id, CalculationName = run.CalculationName, SeriesKey = run.SeriesKey!, State = CalcRecomputeStates.Pending };
        db.Add(request);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CalculationEvents.RecomputeRequested, CalculationEntityTypes.RecomputeRequest, request.Id, null,
            new { trigger_run_id = run.Id, series_key = run.SeriesKey, calculation = run.CalculationName, occurred_at = run.OccurredAt }, null, SiteId: run.SiteId), ct);
        foreach (var p in pending)
        {
            // H32 loop fix (REF72_AC5): an explicit conditional update (row_version bumped, tg_bump_row_version); the projection was read with
            // AsNoTracking (the whole query), so the earlier entity change was never saved while its audit row was written (10 of 20 runs kept two pending)
            var doneAt = clock.UtcNow;
            var marked = await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE app.calc_recompute_request SET state = {CalcRecomputeStates.Done}, done_at = {doneAt}, updated_at = now(), row_version = row_version + 1 WHERE id = {p.Request.Id} AND state = {CalcRecomputeStates.Pending}", ct);
            if (marked == 0) continue;
            await audit.WriteAsync(new AuditEntry(CalculationEvents.RecomputeCompleted, CalculationEntityTypes.RecomputeRequest, p.Request.Id, new { state = CalcRecomputeStates.Pending },
                new { state = CalcRecomputeStates.Done, trigger_run_id = p.Trigger.Id, series_key = p.Request.SeriesKey, coalesced_into = request.Id, superseded = Array.Empty<Guid>(), new_runs = Array.Empty<Guid>() },
                null, SiteId: run.SiteId), ct);
        }
    }

    private async Task<IReadOnlyList<CalcPriorRun>> PriorsAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var list = ids.ToList();
        var rows = await db.Set<CalcRun>().AsNoTracking().Where(r => list.Contains(r.Id)).ToListAsync(ct);
        return rows.OrderBy(r => list.IndexOf(r.Id)).Select(Prior).ToList();
    }

    private static CalcPriorRun Prior(CalcRun r) => new(r.Id, r.OccurredAt, CalcSupport.Read(r.Inputs), CalcSupport.Read(r.Results));

    private static string Canonical(IReadOnlyDictionary<string, string> values) =>
        CalcSupport.Canonical(values.ToDictionary(x => x.Key, x => (object?)x.Value));

    /// <summary>K507: only people (and the recompute job, which calls the internal path) run calculations; a refusal is audited in its own unit.</summary>
    private async Task EnsureActorAsync(string? calculation, CancellationToken ct)
    {
        if (actor.ActorKind == ActorKind.User) return; // the recompute job never comes here (it stores through RecomputeAsync)
        await RecordRefusalAsync(calculation, ct);
        throw new CodedException(403, CalculationCodes.ActorNotAllowed, "Only a person can run a calculation.");
    }

    private static IReadOnlySet<string> RefusalSources => Wrenchwell.Modules.Audit.Contracts.AuditSources.Allowed; // R1+R2 review fix (item 7)

    private async Task RecordRefusalAsync(string? calculation, CancellationToken ct)
    {
        if (actor.OrgId is not { } org) return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var refused = scope.ServiceProvider.GetRequiredService<ActorContext>();
            refused.OrgId = org;
            refused.ActorId = actor.ActorId;
            refused.ActorKind = actor.ActorKind;
            refused.ActorName = actor.ActorName;
            refused.RequestId = actor.RequestId;
            // Run 14 R2 (F1378; pre-existing audit gap found by REF-18-AC6): the audit source column takes a closed list, so an ai, rule or sync
            // source is stored as job (the RefusalAudit rule) and the request source travels in the payload; before, the insert failed and the
            // refusal was silently not audited
            refused.Source = RefusalSources.Contains(actor.Source) ? actor.Source : "job";
            var other = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await other.BeginTenantScopeAsync(org, ct);
            await scope.ServiceProvider.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(CalculationEvents.RunRefused, CalculationEntityTypes.Run, Guid.Empty, null,
                new { calculation, actor_kind = ActorKinds.ToDb(actor.ActorKind), reason = CalculationCodes.ActorNotAllowed, source = actor.Source }), ct);
            await other.CommitTenantScopeAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "The calculation refusal could not be audited for organization {OrgId}", org);
        }
    }

    private async Task<CalcRun> VisibleAsync(Guid id, CancellationToken ct)
    {
        var run = await db.Set<CalcRun>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity);
        await access.EnsureVisibleAsync(run.SiteId, Entity, ct);
        // Run 9 Gate 4 V13: a run naming a pack record the caller cannot see answers like an unknown run
        if (run.SubjectKind == SubjectPackRecord && run.SubjectId is { } s && !(await packRecords.VisibleAsync([s], ct)).Contains(s)) throw new NotFoundException(Entity);
        return run;
    }

    /// <summary>R-FIX2 R2-1: the site's zone in force now (a future-dated changed zone comes into force on its date, PEN-17).</summary>
    private async Task<string> ZoneAsync(Guid siteId, CancellationToken ct) => await siteSchedule.ZoneAtAsync(siteId, clock.UtcNow, ct);

    /// <summary>R1-FIX LOW-b: the views of a page of runs in two more statements (their parameter sets, their superseding runs).</summary>
    private async Task<IReadOnlyList<CalcRunView>> ViewsAsync(IReadOnlyList<CalcRun> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var setIds = rows.Select(r => r.ParameterSetId).Distinct().ToList();
        var runIds = rows.Select(r => r.Id).ToList();
        var sets = await db.Set<CalcParameterSet>().AsNoTracking().Where(s => setIds.Contains(s.Id)).Select(s => new { s.Id, s.Code, s.SetVersion }).ToDictionaryAsync(s => s.Id, ct);
        var by = (await db.Set<CalcRun>().AsNoTracking().Where(x => x.SupersedesRunId != null && runIds.Contains(x.SupersedesRunId.Value))
            .Select(x => new { x.Id, Old = x.SupersedesRunId!.Value }).ToListAsync(ct)).ToDictionary(x => x.Old, x => (Guid?)x.Id);
        return rows.Select(r => View(r, sets[r.ParameterSetId].Code, sets[r.ParameterSetId].SetVersion, by.GetValueOrDefault(r.Id))).ToList();
    }

    private static CalcRunView View(CalcRun r, string setCode, int setVersion, Guid? by) =>
        new(r.Id, r.CalculationName, r.CalculationVersion, r.ParameterSetId, setCode, setVersion, CalcSupport.Read(r.Inputs), CalcSupport.Read(r.Results),
            r.PriorRunIds, r.AsOfDate, r.OccurredAt, r.CreatedAt, r.ActorKind, r.SiteId, r.SubjectKind, r.SubjectId, r.SeriesKey, r.InputHash, r.ResultHash, r.ChainDepth,
            r.SupersedesRunId, by, r.CorrectionReason, r.EmittedEvents);

    private async Task<CalcRunView> ViewAsync(CalcRun r, CancellationToken ct)
    {
        var set = await db.Set<CalcParameterSet>().AsNoTracking().Where(s => s.Id == r.ParameterSetId).Select(s => new { s.Code, s.SetVersion }).SingleAsync(ct);
        var by = await db.Set<CalcRun>().AsNoTracking().Where(x => x.SupersedesRunId == r.Id).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        return new CalcRunView(r.Id, r.CalculationName, r.CalculationVersion, r.ParameterSetId, set.Code, set.SetVersion, CalcSupport.Read(r.Inputs), CalcSupport.Read(r.Results),
            r.PriorRunIds, r.AsOfDate, r.OccurredAt, r.CreatedAt, r.ActorKind, r.SiteId, r.SubjectKind, r.SubjectId, r.SeriesKey, r.InputHash, r.ResultHash, r.ChainDepth,
            r.SupersedesRunId, by, r.CorrectionReason, r.EmittedEvents);
    }

    private static CodedException Superseded() => new(409, CalculationCodes.AlreadySuperseded, "This run was already corrected; correct the newest run instead.");
}

/// <summary>
/// The recompute job body (PEN-09; Worker, every cycle, per organization, as the system job): each pending request in its own savepoint,
/// so a failure (or a forced audit failure) of one request leaves it pending and the job carries on. Idempotent: done requests are skipped
/// and a retry finds existing supersessions by their unique key.
/// </summary>
public sealed class CalcRecomputeWorker(AppDbContext db, CalcRunService runs, ILogger<CalcRecomputeWorker> log)
{
    private const string Savepoint = "calc_recompute";

    public async Task<(int Done, int Failed)> RunAsync(CancellationToken ct)
    {
        int done = 0, failed = 0;
        foreach (var id in await runs.PendingRecomputeAsync(ct))
        {
            var tx = db.Database.CurrentTransaction;
            if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
            try
            {
                if (await runs.RecomputeAsync(id, ct)) done++;
                if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
                log.LogWarning(ex, "Calculation recompute failed for request {RequestId}", id);
                db.ChangeTracker.Clear();
                await RecordFailureAsync(id, ex, ct);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }

        if (done > 0 || failed > 0) log.LogInformation("Calculation recompute: {Done} done, {Failed} failed", done, failed);
        return (done, failed);
    }

    /// <summary>R1-FIX F2: the second small write after a rolled-back attempt (its own savepoint): the attempt is counted and the request failed at the cap.</summary>
    private async Task RecordFailureAsync(Guid id, Exception error, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
        try
        {
            await runs.RecordFailedAttemptAsync(id, error, ct);
            if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
            log.LogWarning(ex, "The failed attempt of calculation recompute request {RequestId} could not be recorded; it is retried next cycle", id);
        }
    }
}
