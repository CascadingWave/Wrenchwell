using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Insp;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster F (QA21, red first; head 4f510c1e): work\fixitems_r3b.txt items 1 to 4 (the R3 cluster-D delta review, optional
/// Lows folded into R5). Each item has a red-first test, a sibling-path test and a cross-organization test. Synthetic data only; the R12Insp
/// world (ECP-014 approved 2027-01-05 at Plant 1 = x.South) and synthetic packs with unique codes (R12Pack loader). QA contract (each lives
/// here once; the Developer honours it or raises it):
/// RF1 (item 1, LOW-MEDIUM). The declared report codes (IDeclaredReports, read by the compliance catalog GET /reports/compliance) of a switch
///     with NO pinned content version (a legacy switch: set-up SQL clears pack_switch.content_version_id) fall back to the pack's latest content
///     version IN FORCE: effective_from on or before the site-local today of the switch's site (as PackSwitchService.ContentInForceAsync), never
///     a future-dated one. A synthetic pack: version 1 (effective 2027-01-01) declares its own register code only; version 2 (effective
///     2027-09-01) also declares cmp_permit_register. At Plant 1 (Chicago) cmp_permit_register stays "not set up" (available false) on
///     2027-03-01 and on 2027-08-31 22:00 local (already 2027-09-01 in UTC); it becomes available on 2027-09-01 local.
/// RF2 (item 2, LOW). A procedure_inspection_marker must be at its procedure's site (as ruling F759 for the inspection): creating one at Main
///     Plant for ECP-014 (registered at Plant 1) is 422 <c>marker_site_mismatch</c> (QA code; option chosen: refuse at create, not a
///     site-aware ActiveMarkerAsync) and nothing is created (no record, no records.packrecord.created). A marker at Plant 1 is 201. Another
///     organization naming Alpha's procedure gets the same answer as an unknown procedure id and nothing is created.
/// RF3 (item 3, LOW). GET /pack-records/{id} eligibleInspectorsApplicable is true for the lockout_inspection type REGARDLESS of the slot or
///     requirement heuristics (set-up SQL ends the type's slot rules and retires its record-type requirement: still true) and false for every
///     other type, even one the heuristics would match (set-up SQL gives the marker type a record-type qualification requirement: still false).
/// RF4 (item 4, LOW). An inspection created for a procedure with no header (legacy data: set-up SQL ends the header links of ECP-014's
///     revisions) checks the site against the procedure document's register site (controlled_document.site_id; option chosen: FALL BACK, not
///     reject): at Main Plant 422 <c>inspection_site_mismatch</c> and nothing created; at Plant 1 201. Another organization naming Alpha's
///     headerless procedure gets the same answer as an unknown procedure id.
/// </summary>
public sealed class RF_FTests(TestDatabase fx)
{
    private const string MarkerSiteMismatch = "marker_site_mismatch";
    private const string InspectionSiteMismatch = "inspection_site_mismatch";
    private const string PermitRegister = "cmp_permit_register";
    private static readonly DateTimeOffset Feb10 = Chi(2027, 2, 10, 13, 30);

    /// <summary>Status and body (traceId removed) of a refusal, to compare another organization's answer with an unknown id's.</summary>
    private static async Task<string> ShapeAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        text = Regex.Replace(text, "\"traceId\"\\s*:\\s*\"[^\"]*\",?", string.Empty);
        return $"{(int)res.StatusCode} {text}";
    }

    private Task<long> RecordsOfTypeAsync(Guid org, string type) => fx.CountAsync(org,
        "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @c", ("c", type));

    // ================================================================================= RF1 (item 1): the fallback content version is the one in force

    /// <summary>The fixture text of version <paramref name="version"/> (r3_report_unregistered made valid: source permits).</summary>
    private static Func<string, string> Version(int version, string effectiveFrom, bool withPermitRegister) => text =>
    {
        var t = text.Replace("\"qa_no_such_dataset\"", "\"permits\"", StringComparison.Ordinal)
            .Replace("\"version\": \"1\"", $"\"version\": \"{version}\"", StringComparison.Ordinal)
            .Replace("\"effectiveFrom\": \"2027-01-01\"", $"\"effectiveFrom\": \"{effectiveFrom}\"", StringComparison.Ordinal)
            .Replace("\"releasedOn\": \"2027-01-01\"", $"\"releasedOn\": \"{effectiveFrom}\"", StringComparison.Ordinal);
        if (withPermitRegister)
        {
            t = t.Replace("\"report_definitions\": [", "\"report_definitions\": [\n      { \"code\": \"" + PermitRegister
                                                      + "\", \"name\": \"Permit register (QA)\", \"source\": \"permits\", \"family\": \"safety_confined_space\", \"citation\": \"none stated\" },",
                StringComparison.Ordinal);
        }

        return t;
    };

    private sealed record Declared(R9Calc.Ctx X, string Pack, Guid PackId);

    /// <summary>
    /// A fresh organization on 2027-03-01 09:00 Chicago; a synthetic pack with version 1 (2027-01-01) and version 2 (2027-09-01, adds
    /// cmp_permit_register) loaded, switched on at Plant 1 (pinned to version 1); when <paramref name="unpin"/> the pin is cleared (legacy switch).
    /// </summary>
    private async Task<Declared> DeclaredAsync(string key, bool unpin)
    {
        var x = await R12Pack.OrgAsync(fx, "rff1" + key, Chi(2027, 3, 1, 9));
        var pack = R12Pack.NewCode();
        foreach (var (v, from, permit) in new[] { (1, "2027-01-01", false), (2, "2027-09-01", true) })
        {
            var o = await R12Pack.LoadAsync("r3_report_unregistered.pack.json", pack, change: Version(v, from, permit));
            Assert.True(o.Outcome == PackFileOutcome.Loaded, $"set-up: version {v} of {pack} loads: {R12Pack.Show(o)}");
        }

        var id = await R12Pack.PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, id, "on", x.South, "QA: the declared reports of Plant 1"), "set-up: the pack on at Plant 1");
        var v1 = await R12Pack.ContentVersionIdAsync(fx, pack, "1");
        var pinned = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT coalesce(content_version_id::text, '') FROM app.pack_switch WHERE pack_id = @p AND effective_to IS NULL", ("p", id)));
        Assert.Equal([v1.ToString()], pinned);
        if (unpin)
        {
            Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_switch SET content_version_id = NULL WHERE org_id = @o AND pack_id = @p AND effective_to IS NULL",
                ("o", x.Org), ("p", id)));
        }

        return new Declared(x, pack, id);
    }

    private static async Task<string?> AvailableAsync(ApiClient c, string code)
    {
        var list = await R9Calc.ListAsync(c, $"{R2Pack.V1}/reports/compliance");
        var entry = list.FirstOrDefault(i => R9Calc.S(i, "code") == code);
        Assert.True(entry is not null, $"{code} is in the compliance catalog");
        return R9Calc.S(entry, "available");
    }

    [Fact] // item 1 (red): a legacy switch (no pinned version) of a pack whose version 2 is effective 2027-09-01: cmp_permit_register is not set up on 2027-03-01 nor on 2027-08-31 22:00 Chicago (already 2027-09-01 UTC); today the fallback takes version 2 and the report shows available
    public async Task RF1_GivenUnpinnedSwitchAndFutureVersion_WhenCatalogRead_ThenFutureVersionNotDeclared()
    {
        var d = await DeclaredAsync("a", unpin: true);
        Assert.Equal("false", await AvailableAsync(d.X.AdminA, PermitRegister));
        Now = Chi(2027, 8, 31, 22);
        Assert.Equal("false", await AvailableAsync(d.X.AdminA, PermitRegister));
    }

    [Fact] // item 1 sibling (guard): the same legacy switch on 2027-09-01 09:00 Chicago (version 2 in force) -> cmp_permit_register available
    public async Task RF1_Sibling_GivenUnpinnedSwitch_WhenVersionInForce_ThenDeclared()
    {
        var d = await DeclaredAsync("s", unpin: true);
        Now = Chi(2027, 9, 1, 9);
        Assert.Equal("true", await AvailableAsync(d.X.AdminA, PermitRegister));
    }

    [Fact] // item 1 cross-org: Bravo (no pack on) on 2027-09-01 while Alpha's legacy switch declares cmp_permit_register -> Bravo's catalog shows it not set up
    public async Task RF1_CrossOrg_GivenOtherOrganization_WhenCatalogRead_ThenNotDeclared()
    {
        var d = await DeclaredAsync("x", unpin: true);
        var bravo = await R12Pack.OrgAsync(fx, "rff1x-b", Now);
        Now = Chi(2027, 9, 1, 9);
        Assert.Equal("true", await AvailableAsync(d.X.AdminA, PermitRegister));
        Assert.Equal("false", await AvailableAsync(bravo.AdminA, PermitRegister));
    }

    // ================================================================================= RF2 (item 2): a marker at its procedure's site

    private static Dictionary<string, object?> MarkerFields(World w, Guid doc, Guid approver) => new()
    {
        ["procedure"] = doc.ToString(), ["marker_kind"] = "rarely_used", ["reason"] = "Seasonal line, run twice a year at most", ["approver"] = approver.ToString(),
        ["effective_on"] = "2027-06-11",
    };

    /// <summary>The world with the energy control pack on at Main Plant too; Pam (coordinator verbs at both sites) approves markers.</summary>
    private async Task<(World W, R2Pack.Person Pam)> TwoSitesAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        await R12Rec.ShippedOnAsync(fx, w.X, w.X.Main);
        var pam = await R4P.PersonAsync(fx, w.X, "Pam", [w.X.South, w.X.Main], CoordinatorVerbs);
        Now = Chi(2027, 6, 10, 9);
        return (w, pam);
    }

    [Fact] // item 2 (red): administrator A creates a marker for ECP-014 (Plant 1) at Main Plant -> 422 marker_site_mismatch, no marker, no records.packrecord.created (today 201)
    public async Task RF2_GivenProcedureOfAnotherSite_WhenMarkerCreated_Then422NothingCreated()
    {
        var (w, pam) = await TwoSitesAsync("rff2a");
        var before = await RecordsOfTypeAsync(w.Org, Marker);
        var created = await AuditCountAsync(fx, w.Org, PackCreated);
        await R9Calc.RefusedAsync(await R2Pack.CreateAsync(w.X.AdminA, R2Pack.RecordBody(Marker, w.X.Main, "MRK-MAIN-ECP-014", MarkerFields(w, w.Doc, pam.Id))), 422, MarkerSiteMismatch,
            null, "an ECP-014 marker at Main Plant");
        Assert.Equal(before, await RecordsOfTypeAsync(w.Org, Marker));
        Assert.Equal(created, await AuditCountAsync(fx, w.Org, PackCreated));
    }

    [Fact] // item 2 sibling (guard): the same marker at Plant 1 (the procedure's site) -> 201, proposed
    public async Task RF2_Sibling_GivenProcedureOfTheSameSite_WhenMarkerCreated_Then201()
    {
        var (w, pam) = await TwoSitesAsync("rff2s");
        var made = await R12Rec.CreatedAsync(await R2Pack.CreateAsync(w.X.AdminA, R2Pack.RecordBody(Marker, w.X.South, "MRK-ECP-014", MarkerFields(w, w.Doc, pam.Id))), "the marker at Plant 1");
        Assert.Equal("proposed", R9Calc.S(made, "status"));
    }

    [Fact] // item 2 cross-org: Bravo (pack on at its Plant 1) creating a marker naming Alpha's ECP-014 -> the same answer as an unknown procedure id; nothing created in either organization
    public async Task RF2_CrossOrg_GivenAlphaProcedure_WhenBravoCreatesMarker_ThenUnknownProcedureAnswer()
    {
        var (w, _) = await TwoSitesAsync("rff2x");
        var bravo = await R12Pack.OrgAsync(fx, "rff2x-b", Now);
        await R12Rec.ShippedOnAsync(fx, bravo);
        var body = (Guid doc) => R2Pack.RecordBody(Marker, bravo.South, "MRK-B-0001", MarkerFields(w, doc, bravo.AdminAId));
        var unknown = await ShapeAsync(await R2Pack.CreateAsync(bravo.AdminA, body(Guid.CreateVersion7())));
        var alpha = await ShapeAsync(await R2Pack.CreateAsync(bravo.AdminA, body(w.Doc)));
        Assert.Equal(unknown, alpha);
        Assert.False(alpha.StartsWith('2'), "never created: " + alpha);
        Assert.Equal(0L, await RecordsOfTypeAsync(bravo.Org, Marker));
        Assert.Equal(0L, await RecordsOfTypeAsync(w.Org, Marker));
    }

    // ================================================================================= RF3 (item 3): eligibleInspectorsApplicable by type

    private static bool? Applicable(JsonObject rec) => rec["eligibleInspectorsApplicable"] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    [Fact] // item 3 (red): the organization's lockout_inspection slot rules ended and its record-type requirement retired (set-up SQL): the inspection detail still carries eligibleInspectorsApplicable true (today false: the heuristic)
    public async Task RF3_GivenInspectionWithoutHeuristicData_WhenDetailRead_ThenApplicable()
    {
        var w = await WorldAsync(fx, "rff3a");
        var rec = await RecordAsync(w, Feb10);
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.signature_slot_rule SET effective_to = effective_from
            WHERE org_id = @o AND effective_to IS NULL AND record_type_id = (SELECT id FROM rules.record_type WHERE code = @t)
            """, ("o", w.Org), ("t", Inspection));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.qualification_requirement SET retired_at = now(), retired_by = created_by WHERE org_id = @o AND subject_kind = 'record_type' AND retired_at IS NULL",
            ("o", w.Org));
        var view = await R2Pack.GetAsync(w.Bao.Client, rec);
        Assert.True(Applicable(view) == true, "an inspection: eligibleInspectorsApplicable true without the heuristic data: " + view.ToJsonString());
    }

    [Fact] // item 3 (red): the marker type given a record-type qualification requirement (set-up SQL copy of the inspection's, subject code procedure_inspection_marker): the marker detail still carries eligibleInspectorsApplicable false (today true: the heuristic)
    public async Task RF3_GivenOtherTypeMatchingTheHeuristic_WhenDetailRead_ThenNotApplicable()
    {
        var w = await WorldAsync(fx, "rff3b");
        var dana = await R4P.PersonAsync(fx, w.X, "DanaO", [w.X.South], CoordinatorVerbs);
        Now = Chi(2027, 6, 10, 9);
        var marker = R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(dana.Client, w, MarkerFields(w, w.Doc, w.Priti.Id), "MRK-ECP-014", type: Marker), "the marker"));
        var copied = await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.qualification_requirement
            SELECT (jsonb_populate_record(NULL::app.qualification_requirement,
                    to_jsonb(r) || jsonb_build_object('id', @id::uuid, 'subject_code', @m, 'subject_ref', @m, 'code', coalesce(to_jsonb(r) ->> 'code', 'qa') || '_qa_marker'))).*
            FROM app.qualification_requirement r WHERE r.org_id = @o AND r.subject_kind = 'record_type' AND r.retired_at IS NULL
            LIMIT 1
            """, ("id", Guid.CreateVersion7()), ("m", Marker), ("o", w.Org));
        Assert.True(copied == 1, "set-up: a record-type requirement naming the marker type");
        var view = await R2Pack.GetAsync(w.Priti.Client, marker);
        Assert.True(Applicable(view) == false, "a marker: eligibleInspectorsApplicable false even when a requirement names its type: " + view.ToJsonString());
    }

    [Fact] // item 3 sibling (guard): with the shipped data untouched, the inspection is true and the marker false
    public async Task RF3_Sibling_GivenShippedData_WhenDetailsRead_ThenInspectionTrueMarkerFalse()
    {
        var w = await WorldAsync(fx, "rff3s");
        var rec = await RecordAsync(w, Feb10);
        Assert.True(Applicable(await R2Pack.GetAsync(w.Bao.Client, rec)) == true, "the inspection: true");
        var dana = await R4P.PersonAsync(fx, w.X, "DanaO", [w.X.South], CoordinatorVerbs);
        Now = Chi(2027, 6, 10, 9);
        var marker = R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(dana.Client, w, MarkerFields(w, w.Doc, w.Priti.Id), "MRK-ECP-014", type: Marker), "the marker"));
        Assert.True(Applicable(await R2Pack.GetAsync(w.Priti.Client, marker)) == false, "the marker: false");
    }

    [Fact] // item 3 cross-org: Bravo reading Alpha's inspection detail gets the unknown-id 404 body without the flag
    public async Task RF3_CrossOrg_GivenAlphaInspection_WhenBravoReads_ThenUnknownId404()
    {
        var w = await WorldAsync(fx, "rff3x");
        var rec = await RecordAsync(w, Feb10);
        var bravo = await R12Pack.OrgAsync(fx, "rff3x-b", Now);
        var body = await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync(RecordPath(rec)), "Bravo reads Alpha's inspection");
        Assert.Equal(await R12Rec.UnknownRecordAsync(bravo.AdminA), body);
        Assert.DoesNotContain("eligibleInspectorsApplicable", body, StringComparison.Ordinal);
    }

    // ================================================================================= RF4 (item 4): no header -> the document's site

    /// <summary>The world with ECP-014's header links ended (legacy data, set-up SQL); Mo (inspector at Main Plant, authorized on ECP-099) for the performer.</summary>
    private async Task<(World W, R2Pack.Person Mo)> HeaderlessAsync(string key, bool mainPack = true)
    {
        var w = await WorldAsync(fx, key);
        if (mainPack) await R12Rec.ShippedOnAsync(fx, w.X, w.X.Main);
        var mo = await R4P.PersonAsync(fx, w.X, "Mo", [w.X.South, w.X.Main], InspectorVerbs);
        await R12Proc.ScopedAsync(fx, w.L, mo.Id, w.OtherDoc, 1, "authorized", "2027-01-05");
        var ended = await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.pack_record_link SET ended_at = created_at, ended_by = created_by, ended_reason = 'QA legacy set-up: header link ended'
            WHERE org_id = @o AND link_kind = 'document_revision' AND ended_at IS NULL
              AND target_id IN (SELECT id FROM app.document_revision WHERE org_id = @o AND document_id = @d)
            """, ("o", w.Org), ("d", w.Doc));
        Assert.True(ended >= 1, "set-up: ECP-014's header links ended");
        Now = Feb10.AddMinutes(30);
        return (w, mo);
    }

    [Fact] // item 4 (red): ECP-014 without a header (legacy); administrator A creates its inspection at Main Plant -> 422 inspection_site_mismatch (the document's register site is Plant 1), nothing created (today 201: the check is skipped)
    public async Task RF4_GivenHeaderlessProcedureOfAnotherSite_WhenInspectionCreated_Then422NothingCreated()
    {
        var (w, mo) = await HeaderlessAsync("rff4a");
        var before = await RecordsOfTypeAsync(w.Org, Inspection);
        var created = await AuditCountAsync(fx, w.Org, PackCreated);
        await R9Calc.RefusedAsync(await R2Pack.CreateAsync(w.X.AdminA, R2Pack.RecordBody(Inspection, w.X.Main, "INS-MAIN-0003", Fields(w, mo.Id, Feb10))), 422, InspectionSiteMismatch,
            null, "a headerless ECP-014 inspected at Main Plant");
        Assert.Equal(before, await RecordsOfTypeAsync(w.Org, Inspection));
        Assert.Equal(created, await AuditCountAsync(fx, w.Org, PackCreated));
    }

    [Fact] // item 4 sibling (guard): the headerless ECP-014 inspected at Plant 1 (its document's site) -> 201
    public async Task RF4_Sibling_GivenHeaderlessProcedureOfTheSameSite_WhenInspectionCreated_Then201()
    {
        var (w, mo) = await HeaderlessAsync("rff4s", mainPack: false);
        await R12Rec.CreatedAsync(await R2Pack.CreateAsync(w.X.AdminA, R2Pack.RecordBody(Inspection, w.X.South, "INS-0004", Fields(w, mo.Id, Feb10))),
            "the headerless ECP-014 inspected at Plant 1");
    }

    [Fact] // item 4 cross-org: Bravo naming Alpha's headerless ECP-014 -> the same answer as an unknown procedure id; nothing created in Bravo
    public async Task RF4_CrossOrg_GivenAlphaHeaderlessProcedure_WhenBravoCreatesInspection_ThenUnknownProcedureAnswer()
    {
        var (w, _) = await HeaderlessAsync("rff4x", mainPack: false);
        var bravo = await R12Pack.OrgAsync(fx, "rff4x-b", Now);
        await R12Rec.ShippedOnAsync(fx, bravo);
        var body = (Guid doc) => R2Pack.RecordBody(Inspection, bravo.South, "INS-B-0002", Fields(w, bravo.AdminAId, Feb10, doc: doc));
        var unknown = await ShapeAsync(await R2Pack.CreateAsync(bravo.AdminA, body(Guid.CreateVersion7())));
        var alpha = await ShapeAsync(await R2Pack.CreateAsync(bravo.AdminA, body(w.Doc)));
        Assert.Equal(unknown, alpha);
        Assert.False(alpha.StartsWith('2'), "never created: " + alpha);
        Assert.Equal(0L, await RecordsOfTypeAsync(bravo.Org, Inspection));
    }
}
