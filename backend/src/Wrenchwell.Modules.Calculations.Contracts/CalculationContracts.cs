using System.Globalization;
using System.Text.Json;

namespace Wrenchwell.Modules.Calculations.Contracts;

// Run 9 R1 (PEN-06 to PEN-09, AM-03; Addendum D2, D3, D30; Functional Spec Pack enablement R1 sections 2 to 5).
// A calculation is CORE code registered by name and version; a pack supplies parameter sets only (citation, effective dates, values).
// Every run is stored append-only with its inputs, parameter set and version; a correction is a new run that supersedes the old one.
// No float or double anywhere in this module (structural test); decimals travel as strings with a declared scale (D3).
// Rules, Automation and AI have no reference path to this module or its contracts (structural no-path test, RS-1).

public static class CalcValueTypes
{
    public const string Decimal = "decimal";
    public const string Integer = "integer";
    public const string Date = "date";
    public const string Text = "text";
    public const string Bool = "bool";
    public static readonly string[] All = [Decimal, Integer, Date, Text, Bool];
}

public static class CalcComparisons
{
    public const string Gt = "gt";
    public const string Ge = "ge";
    public const string Lt = "lt";
    public const string Le = "le";
    public static readonly string[] All = [Gt, Ge, Lt, Le];
}

public static class CalcSeriesScopes
{
    public const string None = "none";
    public const string Series = "series";
}

public static class CalcRoundingModes
{
    public const string HalfAwayFromZero = "half_away_from_zero";
    public const string HalfEven = "half_even";
    public static readonly string[] All = [HalfAwayFromZero, HalfEven];
}

/// <summary>One declared input, result or parameter: name, value type, unit and (for decimals) the scale the string must carry.</summary>
public sealed record CalcField(string Name, string Type, string? Unit = null, int? Scale = null, bool Required = true);

/// <summary>
/// A declared emitted event (PEN-07): when result <see cref="ResultName"/> compares <see cref="Comparison"/> to the parameter
/// <see cref="LimitParameter"/>, the run emits <c>calc.&lt;EventName&gt;</c> (audited <c>calculations.event.emitted</c>).
/// </summary>
public sealed record CalcEventSpec(string EventName, string ResultName, string Comparison, string LimitParameter);

/// <summary>What a calculation is: citation text (no compliance claim), its inputs, results, parameters, events and series scope (PEN-09).</summary>
public sealed record CalcDescriptor(
    string Title, string Citation, IReadOnlyList<CalcField> Inputs, IReadOnlyList<CalcField> Results, IReadOnlyList<CalcField> Parameters,
    IReadOnlyList<CalcEventSpec> Events, string SeriesScope = CalcSeriesScopes.None);

/// <summary>A prior run of the same series (PEN-09) that a series calculation uses; replay reads the stored ids, never a query.</summary>
public sealed record CalcPriorRun(Guid RunId, DateTimeOffset OccurredAt, IReadOnlyDictionary<string, string> Inputs, IReadOnlyDictionary<string, string> Results);

/// <summary>Refusal of a calculation input or parameter (422 with the field and a plain message).</summary>
public sealed class CalcInputException(string field, string message) : Exception(message)
{
    public string Field { get; } = field;
}

/// <summary>
/// Typed read access to string values validated against their declared fields (D3): a decimal must be a string with exactly the
/// declared scale ("120.500" at scale 3), a date is yyyy-MM-dd, a bool is "true" or "false".
/// </summary>
public sealed class CalcArgs
{
    private readonly IReadOnlyDictionary<string, string> _values;
    private readonly Dictionary<string, CalcField> _fields;

    public CalcArgs(IReadOnlyDictionary<string, string> values, IEnumerable<CalcField> fields)
    {
        _values = values ?? throw new ArgumentNullException(nameof(values));
        _fields = (fields ?? throw new ArgumentNullException(nameof(fields))).ToDictionary(f => f.Name, StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<string, string> Values => _values;

    public bool Has(string name) => _values.ContainsKey(name);

    public string Raw(string name) => _values.TryGetValue(name, out var v) ? v : throw new CalcInputException(name, $"Enter {name}.");

    public decimal Decimal(string name)
    {
        var raw = Raw(name);
        var scale = _fields.TryGetValue(name, out var f) ? f.Scale : null;
        return CalcMath.ParseDecimal(name, raw, scale);
    }

    public int Integer(string name)
    {
        var raw = Raw(name);
        if (!int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i)) throw new CalcInputException(name, $"{name} must be a whole number written as text.");
        return i;
    }

    public DateOnly Date(string name)
    {
        var raw = Raw(name);
        if (!DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) throw new CalcInputException(name, $"{name} must be a date written as yyyy-MM-dd.");
        return d;
    }

    public string Text(string name) => Raw(name);

    public bool Bool(string name) => Raw(name) switch
    {
        "true" => true,
        "false" => false,
        _ => throw new CalcInputException(name, $"{name} must be true or false."),
    };
}

/// <summary>Exact decimal helpers (D3, PEN-08): parse a scaled string, round by a named mode, format at a scale. Never binary floating point.</summary>
public static class CalcMath
{
    public static decimal ParseDecimal(string name, string raw, int? scale)
    {
        if (raw is null || !decimal.TryParse(raw, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d))
        {
            throw new CalcInputException(name, scale is { } s0 ? $"Send quantities as text with {s0} decimals" : $"{name} must be a number written as text.");
        }

        if (scale is { } s && Decimals(raw) != s) throw new CalcInputException(name, $"Send quantities as text with {s} decimals");
        return d;
    }

    public static int Decimals(string raw)
    {
        var dot = raw.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? 0 : raw.Length - dot - 1;
    }

    public static decimal Round(decimal value, int scale, string mode) => mode switch
    {
        CalcRoundingModes.HalfEven => Math.Round(value, scale, MidpointRounding.ToEven),
        CalcRoundingModes.HalfAwayFromZero => Math.Round(value, scale, MidpointRounding.AwayFromZero),
        _ => throw new CalcInputException("rounding", "Choose the rounding mode half_away_from_zero or half_even."),
    };

    public static string Format(decimal value, int scale) => Math.Round(value, scale, MidpointRounding.AwayFromZero).ToString("F" + scale.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    public static bool Compare(decimal value, string comparison, decimal limit) => comparison switch
    {
        CalcComparisons.Gt => value > limit,
        CalcComparisons.Ge => value >= limit,
        CalcComparisons.Lt => value < limit,
        CalcComparisons.Le => value <= limit,
        _ => false,
    };
}

/// <summary>
/// A registered, versioned calculation (PEN-06, D2). Implementations live ONLY in Wrenchwell.Modules.Calculations; a pack never
/// supplies one. <see cref="Calculate"/> is pure: the same inputs, parameters and priors always give the same results.
/// </summary>
public interface ICalculation
{
    string Name { get; }

    int Version { get; }

    CalcDescriptor Descriptor { get; }

    IReadOnlyDictionary<string, string> Calculate(CalcArgs inputs, CalcArgs parameters, IReadOnlyList<CalcPriorRun> priors);
}

/// <summary>Resolves (name, version); a duplicate registration stops startup with a message naming it (PEN-06-AC9).</summary>
public interface ICalculationRegistry
{
    IReadOnlyList<ICalculation> All { get; }

    ICalculation? Find(string name, int? version = null);
}

// ---------------------------------------------------------------------------------------------------- runs and parameter sets

public static class CalcParameterSetStates
{
    public const string Draft = "draft";
    public const string Approved = "approved";
    public const string Superseded = "superseded";
    public const string Withdrawn = "withdrawn";
}

public static class CalcRecomputeStates
{
    public const string Pending = "pending";
    public const string Done = "done";
    public const string Failed = "failed";
}

/// <summary>A run request (POST /calculations/runs). Decimal inputs are JSON strings with the declared scale; a JSON number is refused (D3).</summary>
public sealed record CalcRunRequest(
    string? Calculation, int? Version, IReadOnlyDictionary<string, JsonElement>? Inputs, DateTimeOffset? OccurredAt, Guid? SiteId, string? SubjectKind, Guid? SubjectId,
    string? SeriesKey, string? ParameterSetCode, IReadOnlyDictionary<string, JsonElement>? InputSources = null);

/// <summary>
/// A correction of a stored run. R-FIX2 CR-b: OccurredAt (and AsOfDate) move the new run to another event time; the parameter set in force on the
/// new as-of date is then selected again (422 calc_no_parameter_set when none). Absent: the old run's time, as-of date and set are kept.
/// </summary>
public sealed record CalcSupersedeRequest(IReadOnlyDictionary<string, JsonElement>? Inputs, string? Reason, DateTimeOffset? OccurredAt = null, DateOnly? AsOfDate = null);

public sealed record CalcRunView(
    Guid Id, string Calculation, int Version, Guid ParameterSetId, string ParameterSetCode, int ParameterSetVersion, IReadOnlyDictionary<string, string> Inputs,
    IReadOnlyDictionary<string, string> Results, IReadOnlyList<Guid> PriorRunIds, DateOnly AsOfDate, DateTimeOffset OccurredAt, DateTimeOffset RecordedAt, string ActorKind,
    Guid? SiteId, string? SubjectKind, Guid? SubjectId, string? SeriesKey, string InputHash, string ResultHash, int ChainDepth, Guid? SupersedesRunId,
    Guid? SupersededByRunId, string? CorrectionReason, IReadOnlyList<string> EmittedEvents);

public sealed record CalcReplayView(Guid RunId, bool Match, IReadOnlyDictionary<string, string> StoredResults, IReadOnlyDictionary<string, string> ReplayedResults, string StoredResultHash, string ReplayedResultHash);

public sealed record CalcParameterSetInput(
    string? Code, string? Calculation, int? CalculationVersion, IReadOnlyDictionary<string, JsonElement>? Parameters, string? Citation, DateOnly? EffectiveFrom,
    DateOnly? EffectiveTo, string? PackCode);

public sealed record CalcParameterSetView(
    Guid Id, string Code, string Calculation, int CalculationVersion, int SetVersion, IReadOnlyDictionary<string, string> Parameters, string Citation, DateOnly EffectiveFrom,
    DateOnly? EffectiveTo, string Status, string? PackCode, Guid? SupersedesId, Guid CreatedBy, Guid? ApprovedBy, DateTimeOffset? ApprovedAt, int RowVersion);

public sealed record CalcDescriptorView(string Name, int Version, string Title, string Citation, IReadOnlyList<CalcField> Inputs, IReadOnlyList<CalcField> Results,
    IReadOnlyList<CalcField> Parameters, IReadOnlyList<CalcEventSpec> Events, string SeriesScope);

/// <remarks>Run 14 R7 (M256, F1472, additive): TriggerRunId is null for a request of a source (SourceKind imported_history_row, SourceId the row).</remarks>
public sealed record CalcRecomputeRequestView(Guid Id, Guid? TriggerRunId, string SeriesKey, string State, int Attempts, DateTimeOffset CreatedAt, DateTimeOffset? DoneAt)
{
    public string? SourceKind { get; init; }

    public Guid? SourceId { get; init; }
}

/// <summary>
/// The only sanctioned way for another module (checklist calculated step, Work, Scheduling) to run a calculation (Contracts only;
/// Automation, Rules and AI are forbidden to reference this project, RS-1). Actor kinds ai, rule, service account, contact and operator
/// are refused 403 calculation_actor_not_allowed (K507).
/// </summary>
public interface ICalculationRunner
{
    Task<CalcRunView> RunAsync(CalcRunRequest request, CancellationToken ct = default);

    Task<CalcRunView> GetAsync(Guid runId, CancellationToken ct = default);

    /// <summary>R1-FIX CR6: a correction of a stored run (a new run superseding it, same root); used by a calculated step whose source was revised.</summary>
    Task<CalcRunView> SupersedeAsync(Guid runId, CalcSupersedeRequest request, CancellationToken ct = default);

    /// <summary>
    /// Run 9 R2 (PEN-17, the attribute.recompute job; a system actor): a new run superseding <paramref name="runId"/> with some inputs replaced (each
    /// value formatted to the input's declared scale); the old run is never edited. Null when the run is already superseded, a value does not fit
    /// its input, or nothing changes.
    /// </summary>
    /// <remarks>Run 14 R4 (REF-36-AC6): <paramref name="parameterSetCode"/>, when given, takes the approved set of that code in force on the run's as-of date (an input such as the rule set decides the set).</remarks>
    Task<CalcRunView?> RecomputeWithInputsAsync(Guid runId, IReadOnlyDictionary<string, string> inputs, string reason, CancellationToken ct = default, string? parameterSetCode = null);
}

/// <summary>Run 9 R2 (PEN-17): the structured source of a run input taken from an attribute (calc_run.input_sources).</summary>
public static class CalcInputSources
{
    public const string KindAttribute = "attribute";
}

public static class CalculationEvents
{
    public const string ParameterSetDrafted = "calculations.parameterset.drafted";
    public const string ParameterSetApproved = "calculations.parameterset.approved";
    public const string ParameterSetWithdrawn = "calculations.parameterset.withdrawn";
    public const string ParameterSetSuperseded = "calculations.parameterset.superseded";
    public const string RunCompleted = "calculations.run.completed";
    public const string RunSuperseded = "calculations.run.superseded";
    public const string RunReplayed = "calculations.run.replayed";
    public const string RunRefused = "calculations.run.refused";
    public const string EventEmitted = "calculations.event.emitted";
    public const string RecomputeRequested = "calculations.recompute.requested";
    public const string RecomputeCompleted = "calculations.recompute.completed";

    /// <summary>
    /// R1-FIX F2: a recompute request reached calculations.engine recompute_max_attempts and is failed. Kept out of <see cref="All"/> (the
    /// R1 structural test pins All to the 11 R1 names); catalogued in docs/audit/event-catalog.md.
    /// </summary>
    public const string RecomputeFailed = "calculations.recompute.failed";

    /// <summary>
    /// Run 15 K (FX15-25): a person put a failed recompute request back to pending (attempts 0, last error cleared); same unit as the change.
    /// Outside <see cref="All"/> (pinned to 11); catalogued.
    /// </summary>
    public const string RecomputeRequeued = "calculations.recompute.requeued";

    /// <summary>Run 15 K (FX15-25): a requeue by an actor that is not a person was refused 403 (own unit, required). Outside <see cref="All"/>; catalogued.</summary>
    public const string RecomputeActionRefused = "calculations.recompute.action_refused";

    /// <summary>
    /// Run 14 R2 (RR7, spec R2 2.7): a pack's calculation_parameter_sets item was not materialized at a switch-on or adopt (it does not conform to
    /// its calculation's descriptor, or its code is taken); the switch-on goes on. Kept out of <see cref="All"/> (pinned to 11); catalogued.
    /// </summary>
    public const string ParameterSetSkipped = "calculations.parameterset.skipped";

    /// <summary>Run 14 R3 (REF-26, spec R3 3.4): a self-test run was stored (vector set hash and version, outcome, counts, result hash). Outside <see cref="All"/>.</summary>
    public const string SelftestCompleted = "calculations.selftest.completed";

    /// <summary>Run 14 R3 (REF-26): a self-test by an actor that is not a person was refused 403 (own unit). Outside <see cref="All"/>.</summary>
    public const string SelftestRefused = "calculations.selftest.refused";

    public static readonly string[] All =
    [
        ParameterSetDrafted, ParameterSetApproved, ParameterSetWithdrawn, ParameterSetSuperseded, RunCompleted, RunSuperseded, RunReplayed, RunRefused, EventEmitted,
        RecomputeRequested, RecomputeCompleted,
    ];
}

public static class CalculationCodes
{
    public const string ActorNotAllowed = "calculation_actor_not_allowed";
    public const string AlreadySuperseded = "calc_run_already_superseded";
    public const string ParameterOverlap = "calc_parameter_overlap";
    public const string NoParameterSet = "calc_no_parameter_set";
    public const string InvalidTransition = "calc_invalid_transition";
    public const string UnknownCalculation = "calc_unknown";

    /// <summary>Run 15 K (FX15-25): a requeue of a recompute request that is not failed (409).</summary>
    public const string NotFailed = "not_failed";

    /// <summary>Run 14 R7 review S1 (F1474, RS): a parameter set of a pack-owned code drafted or approved outside its owning pack.</summary>
    public const string PackOwnedCode = "calc_parameter_set_pack_owned";
}

public static class CalculationEntityTypes
{
    public const string ParameterSet = "calc_parameter_set";
    public const string Run = "calc_run";
    public const string RecomputeRequest = "calc_recompute_request";
}

/// <summary>Event code prefix of calculation events consumed by the clock starter and the PM sweep (PEN-07, AM-03).</summary>
public static class CalcEventCodes
{
    public const string Prefix = "calc.";

    public static string Code(string eventName) => Prefix + eventName;

    /// <summary>The clock start reference of a calculation event: one reference per root run and event, so a recompute never starts a second clock (PEN-09-AC2).</summary>
    public static string StartRef(Guid rootRunId, string eventName) => "calc:" + rootRunId.ToString("D") + ":" + eventName;
}

/// <summary>
/// Run 14 R7 (REF-69; ruling F1472, additive): the source of a recompute request that has no trigger run (calc_recompute_request.source_kind,
/// M256). The recompute job (system job, CalcRecomputeWorker) asks the source for the run to store (the accepted imported addition), stores it
/// under the parameter set code in force on its site-local date, hands the stored run back, then recomputes every later run of the series in
/// occurred-at order. No person runs the calculation: the person's accept is the recorded decision only. Null from <see cref="RunOfAsync"/>
/// means nothing to store (the request completes).
/// </summary>
public interface ICalcRecomputeSource
{
    string SourceKind { get; }

    /// <summary>The run to store; null ONLY when the source has nothing to store (gone or not accepted); a source that cannot be computed yet throws (the request keeps its attempts and error, visible).</summary>
    Task<CalcRecomputeSourceRun?> RunOfAsync(Guid sourceId, CancellationToken ct = default);

    /// <summary>Run 14 R7 review finding 2: the run already stored for the source (a retry), which then triggers the recompute of the later runs; null when none.</summary>
    Task<Guid?> StoredRunIdAsync(Guid sourceId, CancellationToken ct = default);

    Task StoredAsync(Guid sourceId, Guid runId, IReadOnlyDictionary<string, string> results, CancellationToken ct = default);

    /// <summary>The site of the source (the list of requests is scoped by site like a trigger run's); null when the source is not visible.</summary>
    Task<Guid?> SiteOfAsync(Guid sourceId, CancellationToken ct = default);
}

/// <summary>The run a recompute source asks the job to store (inputs as canonical text, one site, one series).</summary>
public sealed record CalcRecomputeSourceRun(string Calculation, int Version, IReadOnlyDictionary<string, string> Inputs, DateTimeOffset OccurredAt, Guid SiteId, string SubjectKind,
    Guid SubjectId, string SeriesKey, string ParameterSetCode);
