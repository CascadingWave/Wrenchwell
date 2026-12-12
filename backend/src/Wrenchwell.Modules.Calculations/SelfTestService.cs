using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;
using R3 = Wrenchwell.Data.Entities.Run14RefrigerantR3Values;

namespace Wrenchwell.Modules.Calculations;

/// <summary>POST /calculations/self-test: the client operation id (the X-Client-Operation-Id header when it is a UUID; the middleware replays it).</summary>
public sealed record SelfTestRequest(Guid? OperationId = null);

public sealed record SelfTestCaseView(string Calculation, int Version, string CaseId, bool Passed, string? Problem);

public sealed record SelfTestRunView(
    Guid Id, string Outcome, string? Reason, int CasesTotal, int CasesPassed, int CasesFailed, string VectorSetVersion, string VectorSetHash, string? ExpectedVectorSetHash,
    string VectorStatus, string ResultHash, string EngineVersion, DateTimeOffset? RanAt, Guid RunBy, Guid? PackContentVersionId, IReadOnlyList<SelfTestCaseView> Cases);

/// <summary>
/// Run 14 R3 (REF-26, RR10, F1328; spec R3 3.4, 4, 5): the customer's self-test. Runs every vector of content.calculation_test_vectors of each
/// pack content version in force for the organization through <see cref="CalculationSelfTest"/> (pure; no calculation run is stored), compares
/// the stored vector set's canonical hash with the hash the file stated and the loader checked (content.vectorSetSha256; a difference is a
/// failed run with reason vector_set_changed and both hashes), and writes one append-only app.calc_selftest_run row and its
/// calculations.selftest.completed audit row in the request's transaction (ran_at is the database clock). A person only: any other actor is
/// refused 403 calculation_actor_not_allowed with calculations.selftest.refused in its own unit. Pack-neutral: every pack shipping vectors.
/// </summary>
public sealed class SelfTestService(
    AppDbContext db, IAuditWriter audit, IActorContext actor, ICalculationRegistry registry, IServiceScopeFactory scopes, ILogger<SelfTestService> log)
{
    private const string Entity = "Self-test run";
    private const string NoVectors = "no_vectors";
    private const int VersionMax = 40;
    private static IReadOnlySet<string> RefusalSources => Wrenchwell.Modules.Audit.Contracts.AuditSources.Allowed; // R1+R2 review fix (item 7)

    public async Task<SelfTestRunView> RunAsync(SelfTestRequest? request, CancellationToken ct = default)
    {
        await EnsurePersonAsync(ct);
        var sets = await VectorSetsAsync(ct);
        var cases = new List<SelfTestCaseResult>();
        string? reason = null;
        var hashes = new List<string>();
        var expected = new List<string>();
        foreach (var s in sets)
        {
            cases.AddRange(CalculationSelfTest.Run(registry.All, s.Vectors, s.ClockTemplates));
            hashes.Add(s.Hash);
            expected.Add(s.Stated ?? "(none stated)");
            if (s.Stated != s.Hash) reason = R3.FailureVectorSetChanged;
        }

        if (sets.Count == 0 || cases.Count == 0) reason ??= NoVectors;
        var failed = cases.Count(c => !c.Passed);
        var outcome = failed == 0 && reason is null ? R3.SelftestPassed : R3.SelftestFailed;
        var results = Results(cases);
        var row = new CalcSelftestRun
        {
            Id = Ids.New(), RunBy = actor.ActorId, EngineVersion = EngineVersion(), VectorSetVersion = Clip(sets.Count == 0 ? "none" : string.Join('+', sets.Select(s => s.Version))),
            VectorSetHash = Combined(hashes), VectorStatus = sets.Any(s => s.Draft) || sets.Count == 0 ? R3.VectorDraft : R3.VectorReviewed, CasesTotal = cases.Count,
            CasesPassed = cases.Count - failed, CasesFailed = failed, Outcome = outcome, FailureReason = reason, ResultHash = CalcSupport.Sha256(CanonicalJson.Serialize(results)),
            Results = results.GetRawText(), OperationId = request?.OperationId, PackContentVersionId = sets.Count == 1 ? sets[0].VersionId : null,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await db.Entry(row).ReloadAsync(ct); // ran_at is set by the database clock
        var expectedHash = Combined(expected);
        await audit.WriteAsync(new AuditEntry(CalculationEvents.SelftestCompleted, R3.SelftestEntityType, row.Id, null,
            new
            {
                outcome, reason, cases_total = row.CasesTotal, cases_passed = row.CasesPassed, cases_failed = row.CasesFailed, vector_set_version = row.VectorSetVersion,
                vector_set_hash = row.VectorSetHash, expected_vector_set_hash = sets.Count == 1 ? sets[0].Stated : expectedHash, vector_status = row.VectorStatus,
                result_hash = row.ResultHash, engine_version = row.EngineVersion, pack_content_version_id = row.PackContentVersionId,
                failed_cases = cases.Where(c => !c.Passed).Select(c => c.CaseId).ToArray(),
            }), ct);
        log.LogInformation("Calculation self-test {RunId}: {Outcome}, {Passed} of {Total} cases passed", row.Id, outcome, row.CasesPassed, row.CasesTotal);
        return View(row, sets.Count == 1 ? sets[0].Stated : expectedHash);
    }

    public async Task<IReadOnlyList<SelfTestRunView>> ListAsync(CancellationToken ct = default)
    {
        var rows = await db.Set<CalcSelftestRun>().AsNoTracking().OrderByDescending(r => r.RanAt).ThenByDescending(r => r.Id).Take(200).ToListAsync(ct);
        return [.. rows.Select(r => View(r, null))];
    }

    public async Task<SelfTestRunView> GetAsync(Guid id, CancellationToken ct = default) =>
        View(await db.Set<CalcSelftestRun>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity), null);

    // ------------------------------------------------------------------------------------------------ the vector sets in force

    private sealed record VectorSet(Guid VersionId, string Version, JsonArray Vectors, JsonArray? ClockTemplates, string Hash, string? Stated, bool Draft);

    /// <summary>
    /// The content versions in force of each switched-on pack whose content ships calculation_test_vectors. Run 14 review fix R3-7: the pin is
    /// resolved per open (pack, site) switch row (a site pinned by its own switch-on or adopt, the organization row for the organization), and each
    /// distinct pinned version's set runs once.
    /// </summary>
    private async Task<List<VectorSet>> VectorSetsAsync(CancellationToken ct)
    {
        var switches = await db.Set<PackSwitch>().AsNoTracking().Where(s => s.State == "on" && s.EffectiveTo == null).Select(s => new { s.PackId, s.SiteId }).Distinct().ToListAsync(ct);
        var packIds = switches.Select(s => s.PackId).Distinct().ToList();
        var codes = await db.Set<Pack>().AsNoTracking().Where(p => packIds.Contains(p.Id)).OrderBy(p => p.Code).Select(p => new { p.Id, p.Code }).ToListAsync(ct);
        var pinned = new List<(string Code, Guid Id, string Version, string? Content)>();
        foreach (var p in codes)
        {
            foreach (var site in switches.Where(s => s.PackId == p.Id).Select(s => s.SiteId).Distinct())
            {
                var v = await PackContentPins.SwitchedOn(db, p.Id, site).Select(x => new { x.Id, x.Version, x.Content }).FirstOrDefaultAsync(ct);
                if (v is not null && !pinned.Any(x => x.Id == v.Id)) pinned.Add((p.Code, v.Id, v.Version, v.Content));
            }
        }

        var sets = new List<VectorSet>();
        foreach (var version in pinned.OrderBy(x => x.Code, StringComparer.Ordinal).ThenBy(x => x.Version, StringComparer.Ordinal))
        {
            if (version.Content is null) continue;
            using var doc = JsonDocument.Parse(version.Content);
            if (!doc.RootElement.TryGetProperty(PackVectorSets.Key, out var vectors) || vectors.ValueKind != JsonValueKind.Array) continue;
            var stated = doc.RootElement.TryGetProperty(PackVectorSets.HashKey, out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() : null;
            var array = (JsonNode.Parse(vectors.GetRawText()) as JsonArray)!;
            var clocks = doc.RootElement.TryGetProperty("clock_templates", out var c) && c.ValueKind == JsonValueKind.Array ? JsonNode.Parse(c.GetRawText()) as JsonArray : null;
            var draft = array.OfType<JsonObject>().Any(x => (string?)x["status"] != R3.VectorReviewed);
            sets.Add(new VectorSet(version.Id, version.Code + "@" + version.Version, array, clocks, PackVectorSets.Hash(vectors), stated, draft));
        }

        return sets;
    }

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>The per-case results: strings only (the actual result as one nested object of strings), within the column's size cap.</summary>
    private static JsonElement Results(IReadOnlyList<SelfTestCaseResult> cases)
    {
        string Text(bool withActual) => JsonSerializer.Serialize(cases.Select(c =>
        {
            var o = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["calculation"] = c.Calculation, ["version"] = c.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), ["case_id"] = c.CaseId,
                ["passed"] = c.Passed ? "true" : "false",
            };
            if (c.Problem is not null) o["problem"] = c.Problem;
            if (withActual || !c.Passed) o["actual"] = c.Actual;
            return o;
        }));
        var text = Text(true);
        if (System.Text.Encoding.UTF8.GetByteCount(text) > R3.SelftestResultsMaxBytes) text = Text(false);
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static string Combined(IReadOnlyList<string> hashes) => hashes.Count == 1 ? hashes[0] : CalcSupport.Sha256(string.Join(',', hashes));

    private static string Clip(string s) => s.Length <= VersionMax ? s : s[..VersionMax];

    private string EngineVersion() =>
        "calculations:" + CalcSupport.Sha256(string.Join(',', registry.All.Select(c => c.Name + "@" + c.Version.ToString(System.Globalization.CultureInfo.InvariantCulture))))[..16];

    private static SelfTestRunView View(CalcSelftestRun r, string? expected)
    {
        var cases = new List<SelfTestCaseView>();
        using (var doc = JsonDocument.Parse(r.Results))
        {
            foreach (var c in doc.RootElement.EnumerateArray())
            {
                string? S(string k) => c.TryGetProperty(k, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
                cases.Add(new SelfTestCaseView(S("calculation") ?? string.Empty, int.TryParse(S("version"), out var v) ? v : 0, S("case_id") ?? string.Empty, S("passed") == "true", S("problem")));
            }
        }

        return new SelfTestRunView(r.Id, r.Outcome, r.FailureReason, r.CasesTotal, r.CasesPassed, r.CasesFailed, r.VectorSetVersion, r.VectorSetHash, expected, r.VectorStatus,
            r.ResultHash, r.EngineVersion, r.RanAt, r.RunBy, r.PackContentVersionId, cases);
    }

    /// <summary>A person only (K507): any other actor is refused 403 with calculations.selftest.refused written in its own unit (F1378 source mapping).</summary>
    private async Task EnsurePersonAsync(CancellationToken ct)
    {
        if (actor.ActorKind == ActorKind.User) return;
        if (actor.OrgId is { } org)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var refused = scope.ServiceProvider.GetRequiredService<ActorContext>();
                refused.OrgId = org;
                refused.ActorId = actor.ActorId;
                refused.ActorKind = actor.ActorKind;
                refused.ActorName = actor.ActorName;
                refused.RequestId = actor.RequestId;
                refused.Source = RefusalSources.Contains(actor.Source) ? actor.Source : "job";
                var other = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await other.BeginTenantScopeAsync(org, ct);
                await scope.ServiceProvider.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(CalculationEvents.SelftestRefused, R3.SelftestEntityType, Guid.Empty, null,
                    new { actor_kind = ActorKinds.ToDb(actor.ActorKind), reason = CalculationCodes.ActorNotAllowed, source = actor.Source }), ct);
                await other.CommitTenantScopeAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "The self-test refusal could not be audited for organization {OrgId}", org);
            }
        }

        throw new CodedException(403, CalculationCodes.ActorNotAllowed, "Only a person can run the calculation self-test.");
    }
}
