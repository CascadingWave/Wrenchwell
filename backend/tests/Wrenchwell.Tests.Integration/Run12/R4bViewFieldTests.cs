using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Eq;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R4b (QA18, red first; B19 findings 1 and 2 in dev_status R4): the views the existing forms read and the absent-versus-null rule of
/// their edits. (1) SAF-05 PM inspection basis (Tier 1 candidate: a regulated basis must never be lost silently): GET /scheduling/pm/{id}
/// returns basisKind and basisNote; an edit through PUT /scheduling/pm/{id} (and a proposal through POST /scheduling/pm/{id}/proposals) whose
/// schedule carries NO basis keys keeps the stored basis; an explicit null on a flagged asset's PM is refused 422 basis_required (nothing
/// written), on an unflagged PM an explicit null clears it; the edited event and the version snapshot after the change carry the basis;
/// cross-org 404; one audit row per real change. (2) SAF-36: QualificationView returns evaluatedOn (GET /qualifications/{id} and the list of
/// GET /users/{id}/qualifications), QualificationTypeView returns maxValidityMonths and maxValidityCitation for the shipped capped type
/// (truck operator); PUT /qualifications/{id} without the evaluatedOn key keeps the stored date (never 422 evaluated_on_required); an
/// explicit null under the capped type stays 422 evaluated_on_required; cross-org 404. Synthetic data only; reuses R12EquipSupport.
/// </summary>
public sealed class R4bViewFieldTests(TestDatabase fx)
{
    private const string OpExp = "operating_experience";
    private const string Manufacturer = "manufacturer_recommendation";
    private const string GoodPractice = "recognized_good_practice";
    private const string Note = "Seal wear found at 8 months in 2026 audit";
    private const string EvaluatedOnRequired = "evaluated_on_required";
    private const string PmEdited = "scheduling.pmschedule.edited";
    private const string QualUpdated = "qualification.updated";

    // ============================================================================ (1) PM basis (SAF-05)

    private async Task<(Eq E, Guid Pump, Guid Template)> CriticalAsync(string key, bool flag = true)
    {
        var e = await WorldAsync(fx, "r4b" + key, Chi(2027, 2, 1, 9));
        var pump = await AssetAsync(fx, e, await fx.ClassAsync(e.Org, "Reactor feed pump " + Hex(4)), "Reactor feed pump PMP-301", "PMP301");
        if (flag) await R9Calc.OkAsync(await FlagAsync(e.X.AdminA, pump, CriticalFlag), "a person flags process critical");
        var (template, _) = await R4aQa.PublishedAsync(e.X.AdminA, R4aQa.Unique("Seal inspection"), [R4aQa.Step("check", "Seal dry")], kind: "inspection");
        Now = Chi(2027, 3, 10, 9);
        return (e, pump, template);
    }

    private async Task<Dictionary<string, object?>> InspectionPmAsync(Eq e, Guid pump, Guid template, string? basis, string? note)
    {
        var input = await PmInputAsync(fx, e, "Seal inspection", "inspection_periodic", template, [pump], D(2027, 4, 1), "months", 12);
        input["basisKind"] = basis;
        input["basisNote"] = note;
        return input;
    }

    private async Task<Guid> PmAsync(Eq e, Guid pump, Guid template, string basis, string? note) =>
        R9Calc.Id(await R9Calc.OkAsync(await CreatePmAsync(e.X.AdminA, await InspectionPmAsync(e, pump, template, basis, note)), $"PM with basis {basis}"));

    private async Task<string> BasisRowAsync(Guid org, Guid pm) =>
        Assert.Single(await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT coalesce(basis_kind, '<null>'), coalesce(basis_note, '<null>') FROM app.pm_schedule WHERE id = @p", ("p", pm))));

    private Task<long> EditedSinceAsync(Guid org, Guid pm, long seq) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = @a AND entity_id = @p", ("s", seq), ("a", PmEdited), ("p", pm));

    /// <summary>The PUT body of the web form: the view's definition with the basis keys REMOVED (absent, never null) and <paramref name="change"/> applied.</summary>
    private static Action<Dictionary<string, object?>> WithoutBasis(Action<Dictionary<string, object?>> change) => i =>
    {
        i.Remove("basisKind");
        i.Remove("basisNote");
        change(i);
    };

    [Fact] // (1a) GET of the PM returns the stored basis kind and note (the form prefills from it)
    public async Task R4b_PM_GivenStoredBasis_WhenRead_ThenViewCarriesBasisKindAndNote()
    {
        var (e, pump, template) = await CriticalAsync("pma");
        var pm = await PmAsync(e, pump, template, OpExp, Note);
        var view = await R2Pm.ViewAsync(e.X.AdminA, pm);
        Assert.True(view.ContainsKey("basisKind"), $"PmScheduleView carries basisKind: {view.ToJsonString()[..Math.Min(400, view.ToJsonString().Length)]}");
        Assert.Equal(OpExp, R9Calc.S(view, "basisKind"));
        Assert.Equal(Note, R9Calc.S(view, "basisNote"));

        var manufacturer = await PmAsync(e, pump, template, Manufacturer, null);
        var v2 = await R2Pm.ViewAsync(e.X.AdminA, manufacturer);
        Assert.Equal(Manufacturer, R9Calc.S(v2, "basisKind"));
        Assert.True(v2.ContainsKey("basisNote") && v2["basisNote"] is null, "basisNote is present and null for a kind other than operating experience");
    }

    [Fact] // (1b) flagged asset: a name edit with NO basis keys saves (no 422 basis_required), keeps the stored basis, one edited row carrying it
    public async Task R4b_PM_GivenFlaggedAsset_WhenNameEditedWithoutBasisKeys_ThenBasisKeptAndOneAuditRow()
    {
        var (e, pump, template) = await CriticalAsync("pmb");
        var pm = await PmAsync(e, pump, template, OpExp, Note);
        var seq = await R12Rec.SeqAsync(fx, e.Org);
        var name = "Seal inspection renamed " + Hex(4);
        var res = await R2Pm.EditAsync(e.X.AdminA, pm, WithoutBasis(i => i["name"] = name));
        await R9Calc.OkAsync(res, "a name edit without basis keys on the flagged pump's PM");
        Assert.Equal($"{OpExp}|{Note}", await BasisRowAsync(e.Org, pm));
        Assert.Equal(name, await fx.AsAppAsync(e.Org, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.pm_schedule WHERE id = @p", ("p", pm))));
        Assert.Equal(1L, await EditedSinceAsync(e.Org, pm, seq));
        var payload = Assert.Single(await R9Calc.AuditPayloadsAsync(fx, e.Org, PmEdited, pm));
        Assert.Contains(Note, payload, StringComparison.Ordinal); // the edited event's new value keeps the basis
        var view = await R2Pm.ViewAsync(e.X.AdminA, pm);
        Assert.Equal(OpExp, R9Calc.S(view, "basisKind"));
        Assert.Equal(Note, R9Calc.S(view, "basisNote"));
    }

    [Fact] // (1b) flagged asset: an explicit null basis is refused 422 basis_required (the asset is still flagged); nothing written, no edited row
    public async Task R4b_PM_GivenFlaggedAsset_WhenExplicitNullBasis_ThenRefusedAndStoredBasisKept()
    {
        var (e, pump, template) = await CriticalAsync("pmc");
        var pm = await PmAsync(e, pump, template, Manufacturer, null);
        var seq = await R12Rec.SeqAsync(fx, e.Org);
        await R9Calc.RefusedAsync(await R2Pm.EditAsync(e.X.AdminA, pm, i =>
        {
            i["name"] = "Seal inspection cleared " + Hex(4);
            i["basisKind"] = null;
            i["basisNote"] = null;
        }), 422, BasisRequired, null, "an explicit null basis on the flagged pump's PM");
        Assert.Equal($"{Manufacturer}|<null>", await BasisRowAsync(e.Org, pm));
        Assert.Equal(0L, await EditedSinceAsync(e.Org, pm, seq));
    }

    [Fact] // (1b) unflagged PM with an optional stored basis: an edit without basis keys keeps it; an explicit null clears it; one edited row per change
    public async Task R4b_PM_GivenUnflaggedPmWithBasis_WhenEditedWithoutKeysThenWithNull_ThenKeptThenCleared()
    {
        var (e, pump, template) = await CriticalAsync("pmd", flag: false);
        var pm = await PmAsync(e, pump, template, GoodPractice, null);
        Assert.Equal($"{GoodPractice}|<null>", await BasisRowAsync(e.Org, pm));
        var seq = await R12Rec.SeqAsync(fx, e.Org);
        await R9Calc.OkAsync(await R2Pm.EditAsync(e.X.AdminA, pm, WithoutBasis(i => i["description"] = "Seal inspection, east bay (QA)")), "a description edit without basis keys");
        Assert.Equal($"{GoodPractice}|<null>", await BasisRowAsync(e.Org, pm));
        Assert.Equal(1L, await EditedSinceAsync(e.Org, pm, seq));

        await R9Calc.OkAsync(await R2Pm.EditAsync(e.X.AdminA, pm, i =>
        {
            i["basisKind"] = null;
            i["basisNote"] = null;
        }), "an explicit null clears the optional basis");
        Assert.Equal("<null>|<null>", await BasisRowAsync(e.Org, pm));
        Assert.Equal(2L, await EditedSinceAsync(e.Org, pm, seq));
    }

    [Fact] // (1c) regulated active PM on the flagged pump: a proposal (interval 12 -> 6 months) with NO basis keys is accepted; after approval the new version snapshot and the PM keep the basis
    public async Task R4b_PM_GivenRegulatedFlaggedPm_WhenProposalWithoutBasisKeysApproved_ThenVersionSnapshotCarriesBasis()
    {
        var (e, pump, template) = await CriticalAsync("pme");
        var input = await InspectionPmAsync(e, pump, template, OpExp, Note);
        input["regulated"] = true;
        input["hardMaxValue"] = 12;
        input["hardMaxUnit"] = "months";
        input["sourceCitation"] = "QA synthetic rule 4.2.1 (not a real authority)";
        input["intervalEffectiveDate"] = Day(D(2027, 3, 1));
        var pm = R9Calc.Id(await R9Calc.OkAsync(await CreatePmAsync(e.X.AdminA, input), "the regulated PM"));
        await R9Calc.OkAsync(await R2Pm.ActivateAsync(e.X.AdminB, pm), "a different administrator activates the regulated PM");

        var proposal = await R9Calc.OkAsync(await R2Pm.ProposeAsync(e.X.AdminA, pm, WithoutBasis(i => R2Pm.CalendarOf(R2Pm.Triggers(i)[0])["intervalN"] = 6),
            "Seal wear trend: inspect every 6 months (QA)"), "a proposal without basis keys");
        await R9Calc.OkAsync(await R2Pm.DecideAsync(e.X.AdminB, R9Calc.Id(proposal), true), "a different person approves");

        Assert.Equal($"{OpExp}|{Note}", await BasisRowAsync(e.Org, pm));
        var latest = Assert.Single(await fx.AsAppAsync(e.Org, c => Sql.RowsAsync(c,
            "SELECT v.version::text, to_jsonb(v)::text FROM app.pm_schedule_version v WHERE v.pm_schedule_id = @p ORDER BY v.version DESC LIMIT 1", ("p", pm))));
        Assert.StartsWith("2|", latest, StringComparison.Ordinal);
        Assert.Contains(OpExp, latest, StringComparison.Ordinal);
        Assert.Contains(Note, latest, StringComparison.Ordinal);
        var view = await R2Pm.ViewAsync(e.X.AdminA, pm);
        Assert.Equal(OpExp, R9Calc.S(view, "basisKind"));
    }

    [Fact] // (1) cross-org: another organization's administrator reads and edits the PM -> 404 (never 403), the stored basis unchanged
    public async Task R4b_PM_GivenOtherOrganization_WhenReadOrEdited_ThenNotFoundAndBasisKept()
    {
        var (e, pump, template) = await CriticalAsync("pmf");
        var pm = await PmAsync(e, pump, template, OpExp, Note);
        var view = await R2Pm.ViewAsync(e.X.AdminA, pm);
        var bravo = await BravoAsync(fx, "pmf" + Hex(4));
        await NotFoundAsync(await bravo.GetAsync($"{Pm}/{pm}"), "Bravo reads Alpha's PM");
        var input = R2Pm.InputOf(view);
        input["basisKind"] = null;
        input["basisNote"] = null;
        await NotFoundAsync(await R2Pm.PutAsync(bravo, pm, input, R2Pm.Rv(view), "Bravo edit"), "Bravo edits Alpha's PM");
        Assert.Equal($"{OpExp}|{Note}", await BasisRowAsync(e.Org, pm));
    }

    // ============================================================================ (2) qualification evaluatedOn and the type cap (SAF-36)

    private async Task<(Eq E, Guid Type, R2Pack.Person Luc, Guid Q)> EvaluatedAsync(string key)
    {
        var e = await WorldAsync(fx, "r4b" + key, Chi(2027, 2, 10, 9));
        var type = await QualTypeAsync(fx, e.Org, TruckOperator);
        var luc = await R4P.PersonAsync(fx, e.X, "Luc", [e.Site], "assets.view");
        var q = await HoldsAsync(e.X.AdminA, luc.Id, type, "2027-01-20", null, evaluated: "2027-02-10");
        return (e, type, luc, q);
    }

    private async Task<string> QualRowAsync(Guid org, Guid q) =>
        Assert.Single(await fx.AsAppAsync(org, c => Sql.RowsAsync(c,
            "SELECT coalesce(evaluated_on::text, '<null>'), coalesce(expires_on::text, '<null>'), coalesce(issuer, '<null>') FROM app.qualification WHERE id = @q", ("q", q))));

    private static int? Int(JsonNode? o, string key) => o?[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    [Fact] // (2) QualificationView (detail and the person's list) returns evaluatedOn; QualificationTypeView returns the shipped cap and its citation
    public async Task R4b_Qual_GivenCappedEvaluation_WhenRead_ThenViewsCarryEvaluatedOnAndTypeCap()
    {
        var (e, type, luc, q) = await EvaluatedAsync("qa");
        var view = await R4P.QualAsync(e.X.AdminA, q);
        Assert.Equal("2027-02-10", R9Calc.S(view, "evaluatedOn"));
        var listed = Assert.Single(await R9Calc.ListAsync(e.X.AdminA, $"{V1Api}/users/{luc.Id}/qualifications"), x => R9Calc.Id(x) == q);
        Assert.Equal("2027-02-10", R9Calc.S(listed, "evaluatedOn"));

        var shipped = ShippedQualificationType(TruckOperator);
        var cap = shipped.GetProperty("max_validity_months").GetInt32();
        var citation = shipped.GetProperty("max_validity_citation").GetString();
        var t = Assert.Single(await R9Calc.ListAsync(e.X.AdminA, $"{V1Api}/qualification-types"), x => R9Calc.Id(x) == type);
        Assert.Equal(cap, Int(t, "maxValidityMonths"));
        Assert.Equal(citation, R9Calc.S(t, "maxValidityCitation"));
    }

    [Fact] // (2) PUT of the capped qualification WITHOUT the evaluatedOn key (an issuer edit) -> 200, the stored evaluation date kept, one updated row
    public async Task R4b_Qual_GivenCappedQualification_WhenEditedWithoutEvaluatedOnKey_ThenDateKept()
    {
        var (e, type, _, q) = await EvaluatedAsync("qb");
        Assert.Equal("2027-02-10|2030-02-10|Site training", await QualRowAsync(e.Org, q));
        var view = await R4P.QualAsync(e.X.AdminA, q);
        var body = R4P.QualBody(type, "2027-01-20", "2030-02-10", rowVersion: (int)view["rowVersion"]!);
        body["issuer"] = "Plant 1 training (re-issued)";
        body.Remove("evaluatedOn");
        var seq = await R12Rec.SeqAsync(fx, e.Org);
        await R9Calc.OkAsync(await e.X.AdminA.PutAsync($"{R4P.Quals}/{q}", body), "an issuer edit without the evaluatedOn key");
        Assert.Equal("2027-02-10|2030-02-10|Plant 1 training (re-issued)", await QualRowAsync(e.Org, q));
        Assert.Equal(1L, await fx.CountAsync(e.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = @a AND entity_id = @q", ("s", seq), ("a", QualUpdated), ("q", q)));
        Assert.Equal("2027-02-10", R9Calc.S(await R4P.QualAsync(e.X.AdminA, q), "evaluatedOn"));
    }

    [Fact] // (2) PUT with an explicit evaluatedOn null under the capped type -> 422 evaluated_on_required, nothing written, no updated row
    public async Task R4b_Qual_GivenCappedQualification_WhenExplicitNullEvaluatedOn_ThenRefusedNothingWritten()
    {
        var (e, type, _, q) = await EvaluatedAsync("qc");
        var view = await R4P.QualAsync(e.X.AdminA, q);
        var body = R4P.QualBody(type, "2027-01-20", "2030-02-10", rowVersion: (int)view["rowVersion"]!);
        body["issuer"] = "Plant 1 training (cleared)";
        body["evaluatedOn"] = null;
        var seq = await R12Rec.SeqAsync(fx, e.Org);
        await R9Calc.RefusedAsync(await e.X.AdminA.PutAsync($"{R4P.Quals}/{q}", body), 422, EvaluatedOnRequired, null, "an explicit null evaluation date");
        Assert.Equal("2027-02-10|2030-02-10|Site training", await QualRowAsync(e.Org, q));
        Assert.Equal(0L, await fx.CountAsync(e.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = @a AND entity_id = @q", ("s", seq), ("a", QualUpdated), ("q", q)));
    }

    [Fact] // (2) cross-org: another organization's administrator reads and edits the qualification -> 404, nothing changed
    public async Task R4b_Qual_GivenOtherOrganization_WhenReadOrEdited_ThenNotFound()
    {
        var (e, type, _, q) = await EvaluatedAsync("qd");
        var bravo = await BravoAsync(fx, "qd" + Hex(4));
        await NotFoundAsync(await bravo.GetAsync($"{R4P.Quals}/{q}"), "Bravo reads Alpha's qualification");
        var body = R4P.QualBody(type, "2027-01-20", "2030-02-10", rowVersion: 1);
        body["issuer"] = "Bravo issuer";
        await NotFoundAsync(await bravo.PutAsync($"{R4P.Quals}/{q}", body), "Bravo edits Alpha's qualification");
        Assert.Equal("2027-02-10|2030-02-10|Site training", await QualRowAsync(e.Org, q));
        Assert.True(IsHttp(await e.X.AdminA.GetAsync($"{R4P.Quals}/{q}"), HttpStatusCode.OK), "control: Alpha reads it");
    }
}
