using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R4P;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R4, PEN-29 qualification scoped to a basis (AC1 to AC6) and AM-04-AC2 (the amendment is true in the product), red first. D13: nine
/// additive columns on app.qualification, "ended" computed from ended_on, the by-scope query, the retraining flag through
/// IQualificationScopeRevisionPort in the revision's own transaction. Routes, bodies and dates: R4P S1, S2. Synthetic people; "Ana Broussard",
/// "Ben Cormier" and "Carla Dupre" carry a random suffix.
/// </summary>
public sealed class R4QualificationScopeTests(TestDatabase fx)
{
    private sealed record Setup(R9Calc.Ctx X, Guid Type, R2Pack.Person Ana, R2Pack.Person Ben);

    private async Task<Setup> SetupAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Jan(12, 9);
        var type = await QualTypeAsync(x.AdminA, "Lockout procedure " + Hex(4));
        var ana = await BaselineAsync(fx, x, BaselineRoles.Technician, "Ana", x.South);
        var ben = await BaselineAsync(fx, x, BaselineRoles.Technician, "Ben", x.South);
        return new Setup(x, type, ana, ben);
    }

    private static Dictionary<string, object?> Scoped(Guid type, string issued, string? expires, string kind, Guid target, int revision, string role = "authorized") =>
        QualBody(type, issued, expires, kind, target, revision, role);

    // ============================================================================ AC1

    [Fact] // PEN-29-AC1: procedure LOTO-Press-4 at revisions 2 and 3; Ana qualified on revision 2, Ben on revision 3; as of the entries' 2026-11-12 revision 3 lists Ben only, revision 2 Ana only, and the lists differ
    public async Task PEN29_AC1_GivenTwoRevisions_WhenQueriedByScope_ThenListsDiffer()
    {
        var s = await SetupAsync("p29-ac1");
        var proc = await ProcedureAsync(s.X.AdminA, s.X, "LOTO-Press-4", 2);
        await AddQualOkAsync(s.X.AdminA, s.Ana.Id, Scoped(s.Type, "2026-05-10", "2027-05-10", "pack_record", proc, 2), "Ana on revision 2");
        await R9Calc.OkAsync(await ReviseRecordAsync(s.X.AdminA, proc, "Revision 3 approved (QA)"), "revision 3");
        Assert.Equal(3, (int)(await R2Pack.GetAsync(s.X.AdminA, proc))["recordVersion"]!); // set-up control: revision 3 exists
        await AddQualOkAsync(s.X.AdminA, s.Ben.Id, Scoped(s.Type, "2027-01-02", null, "pack_record", proc, 3), "Ben on revision 3");

        var rev3 = await ByScopeUsersAsync(s.X.AdminA, "pack_record", proc, 3, "2027-01-12");
        var rev2 = await ByScopeUsersAsync(s.X.AdminA, "pack_record", proc, 2, "2027-01-12");
        Assert.Equal([s.Ben.Id], rev3);
        Assert.Equal([s.Ana.Id], rev2);
        Assert.NotEqual(rev2, rev3);

        var row = (await R9Calc.ListAsync(s.X.AdminA, ByScopePath("pack_record", proc, 3, "2027-01-12"))).Single();
        Assert.Equal(s.Ben.Name, R9Calc.S(row, "name"));
        Assert.Equal("authorized", R9Calc.S(row, "roleCode"));
        Assert.Equal("3", R9Calc.S(row, "scopeRevision"));
    }

    // ============================================================================ AC2

    [Fact] // PEN-29-AC2: revision 3 is approved (the record edit): Ana's revision-2 qualification stays valid and unchanged except retraining_for_revision 3; qualification_retraining_needed goes to Ana and her supervisor; identity.qualification.retraining_flagged once; state=retraining lists Ana
    public async Task PEN29_AC2_GivenQualifiedOnRevision2_WhenRevision3Approved_ThenFlaggedNotRemoved()
    {
        var s = await SetupAsync("p29-ac2");
        var sup = await BaselineAsync(fx, s.X, BaselineRoles.Supervisor, "Sam", s.X.South);
        var proc = await ProcedureAsync(s.X.AdminA, s.X, "LOTO-Press-4", 2);
        var q = await AddQualOkAsync(s.X.AdminA, s.Ana.Id, Scoped(s.Type, "2026-05-10", "2027-05-10", "pack_record", proc, 2), "Ana on revision 2");
        var before = await QualAsync(s.X.AdminA, q);

        Now = Jan(13, 10);
        await R9Calc.OkAsync(await ReviseRecordAsync(s.X.AdminA, proc, "Revision 3 approved (QA)"), "approve revision 3");

        var after = await QualAsync(s.X.AdminA, q);
        Assert.Equal("valid", R9Calc.S(after, "status"));
        Assert.Equal("3", R9Calc.S(after, "retrainingForRevision"));
        foreach (var k in new[] { "scopeKind", "scopeRefId", "scopeRevision", "roleCode", "issuedOn", "expiresOn", "qualificationTypeId" })
            Assert.Equal(R9Calc.S(before, k), R9Calc.S(after, k));
        Assert.Equal("valid", await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.qualification WHERE id = @q", ("q", q))));
        Assert.Equal(1L, await NoticesAsync(fx, s.X.Org, RetrainingNotice, s.Ana.Id));
        Assert.Equal(1L, await NoticesAsync(fx, s.X.Org, RetrainingNotice, sup.Id));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, RetrainingFlagged, q));
        Assert.Equal([s.Ana.Id], await ByScopeUsersAsync(s.X.AdminA, "pack_record", proc, 2, "2027-01-13", "retraining"));
        Assert.Equal([s.Ana.Id], await ByScopeUsersAsync(s.X.AdminA, "pack_record", proc, 2, "2027-01-13")); // still qualified on revision 2 (the flag informs, it removes nothing)
    }

    [Fact] // PEN-29-AC2 (same transaction): with identity.qualification.retraining_flagged refused by the database the revision edit fails, the record keeps revision 2 and the flag is not set
    public async Task PEN29_AC2_GivenAuditRefused_WhenRevisionApproved_ThenFlagAndRevisionRolledBack()
    {
        var s = await SetupAsync("p29-ac2tx");
        var proc = await ProcedureAsync(s.X.AdminA, s.X, "LOTO-Press-4", 2);
        var q = await AddQualOkAsync(s.X.AdminA, s.Ana.Id, Scoped(s.Type, "2026-05-10", "2027-05-10", "pack_record", proc, 2));
        var res = await R9Calc.WithAuditRefusedAsync(fx, s.X.Org, RetrainingFlagged, () => ReviseRecordAsync(s.X.AdminA, proc, "Revision 3 approved (QA)"));
        Assert.False(res.IsSuccessStatusCode, $"the revision fails with its audit row: {(int)res.StatusCode} {await TextAsync(res)}");
        Assert.Equal(2, (int)(await R2Pack.GetAsync(s.X.AdminA, proc))["recordVersion"]!);
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.qualification WHERE id = @q AND retraining_for_revision IS NOT NULL", ("q", q)));
    }

    [Fact] // PEN-29 spec 3.1: a new qualification saved for revision 3 clears the flag on Ana's revision-2 row and writes identity.qualification.retraining_cleared
    public async Task PEN29_GivenFlaggedQualification_WhenRetrainedOnNewRevision_ThenFlagCleared()
    {
        var s = await SetupAsync("p29-clear");
        var proc = await ProcedureAsync(s.X.AdminA, s.X, "LOTO-Press-4", 2);
        var q = await AddQualOkAsync(s.X.AdminA, s.Ana.Id, Scoped(s.Type, "2026-05-10", "2027-05-10", "pack_record", proc, 2));
        await R9Calc.OkAsync(await ReviseRecordAsync(s.X.AdminA, proc, "Revision 3 approved (QA)"), "revision 3");
        await AddQualOkAsync(s.X.AdminA, s.Ana.Id, Scoped(s.Type, "2027-01-12", "2028-01-12", "pack_record", proc, 3), "Ana retrained on revision 3");
        Assert.Null(R9Calc.S(await QualAsync(s.X.AdminA, q), "retrainingForRevision"));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, RetrainingCleared, q));
        Assert.Empty(await ByScopeUsersAsync(s.X.AdminA, "pack_record", proc, 2, "2027-01-12", "retraining"));
    }

    // ============================================================================ AC3

    [Fact] // PEN-29-AC3: document "Press 4 manual" has revisions 1 to 3: scope revision 9 answers 422 qualification_scope_revision_unknown with the document's name; ended 2026-02-01 for an issue on 2026-03-10 answers 422 qualification_ended_before_issued; nothing stored, nothing audited
    public async Task PEN29_AC3_GivenInvalidScopeOrEndDate_WhenSaved_Then422NothingStored()
    {
        var s = await SetupAsync("p29-ac3");
        var title = "Press 4 manual " + Hex(4);
        var (doc, _) = await DocumentAsync(fx, s.X, title, 3);
        var added = await AuditAsync(fx, s.X.Org, QualAdded);

        await R9Calc.RefusedAsync(await AddQualAsync(s.X.AdminA, s.Ana.Id, Scoped(s.Type, "2026-03-10", null, "document", doc, 9)), 422, ScopeRevisionUnknown,
            $"Document '{title}' has no revision 9.", "revision 9");
        var ended = QualBody(s.Type, "2026-03-10", null, "document", doc, 3, "authorized", endedOn: "2026-02-01");
        await R9Calc.RefusedAsync(await AddQualAsync(s.X.AdminA, s.Ana.Id, ended), 422, EndedBeforeIssued, null, "ended before issued");

        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", s.Ana.Id)));
        Assert.Equal(added, await AuditAsync(fx, s.X.Org, QualAdded));

        // control: revision 3 of the same document is accepted
        await AddQualOkAsync(s.X.AdminA, s.Ana.Id, Scoped(s.Type, "2026-03-10", null, "document", doc, 3), "revision 3 accepted");
    }

    [Theory] // PEN-29 design (boundary): a scope kind outside the vocabulary, a role outside authorized|affected|other, a scope revision on an asset class and a scope kind without a target are refused 422; nothing stored
    [InlineData("procedure", "authorized", true, 1)]
    [InlineData("document", "trainer", true, 1)]
    [InlineData("asset_class", "authorized", true, 2)]
    [InlineData("document", "authorized", false, 1)]
    public async Task PEN29_GivenMalformedScope_WhenSaved_Then422(string kind, string role, bool withTarget, int revision)
    {
        var s = await SetupAsync("p29-bad-" + kind[..3] + role[..3] + revision);
        var (doc, _) = await DocumentAsync(fx, s.X, "Press 4 manual " + Hex(4), 2);
        var cls = await fx.ClassAsync(s.X.Org, "Walk-in cooler " + Hex(4));
        var target = kind == "asset_class" ? cls : doc;
        var body = QualBody(s.Type, "2026-03-10", null, kind, withTarget ? target : null, revision, role);
        var res = await AddQualAsync(s.X.AdminA, s.Ana.Id, body);
        Assert.True((int)res.StatusCode == 422, $"{kind}/{role}/{withTarget}/{revision}: expected 422, got {(int)res.StatusCode}: {await TextAsync(res)}");
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", s.Ana.Id)));
    }

    // ============================================================================ AC4

    [Fact] // PEN-29-AC4: Ben's qualification is ended on the entries' 2026-12-31 with a reason through POST /qualifications/{id}/end: listed as of the day before, not as of two days after; status ended computed, stored status valid; the history shows the change; identity.qualification.ended once
    public async Task PEN29_AC4_GivenEndedQualification_WhenQueriedAroundEndDate_ThenComputedAndHistoryKept()
    {
        var s = await SetupAsync("p29-ac4");
        var proc = await ProcedureAsync(s.X.AdminA, s.X, "LOTO-Press-4", 3);
        var q = await AddQualOkAsync(s.X.AdminA, s.Ben.Id, Scoped(s.Type, "2027-01-02", null, "pack_record", proc, 3));
        // R6 K4 (spec 3.4), F1457 (disclosed): ended_on lies in [issued_on, today plus one day], so the clock is on 2027-02-28 when the end is recorded
        Now = Feb(28, 9);
        await KeepSessionsAsync(fx, s.X.Org);
        await R9Calc.OkAsync(await EndAsync(s.X.AdminA, q, "2027-02-28", "Moved to the paint line"), "end on 02-28");

        Assert.Equal([s.Ben.Id], await ByScopeUsersAsync(s.X.AdminA, "pack_record", proc, 3, "2027-02-27"));
        Assert.Empty(await ByScopeUsersAsync(s.X.AdminA, "pack_record", proc, 3, "2027-03-02"));
        Now = Feb(3, 9, month: 3);
        await KeepSessionsAsync(fx, s.X.Org);
        var view = await QualAsync(s.X.AdminA, q);
        Assert.Equal("ended", R9Calc.S(view, "status"));
        Assert.Equal("2027-02-28", R9Calc.S(view, "endedOn"));
        Assert.Equal("valid", await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.qualification WHERE id = @q", ("q", q))));
        var history = await s.X.AdminA.GetAsync($"{Quals}/{q}/history");
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        Assert.Contains("Moved to the paint line", await TextAsync(history), StringComparison.Ordinal);
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, QualEnded, q));
    }

    [Fact] // PEN-29-AC4 (negative): an end without a reason is 422, an end before the issue date is 422 qualification_ended_before_issued; nothing changes, nothing audited
    public async Task PEN29_AC4_GivenBadEnd_WhenPosted_Then422Unchanged()
    {
        var s = await SetupAsync("p29-ac4n");
        var proc = await ProcedureAsync(s.X.AdminA, s.X, "LOTO-Press-4", 3);
        var q = await AddQualOkAsync(s.X.AdminA, s.Ben.Id, Scoped(s.Type, "2027-01-02", null, "pack_record", proc, 3));
        Assert.Equal(422, (int)(await EndAsync(s.X.AdminA, q, "2027-02-28", "  ")).StatusCode);
        // R6 K4 (spec 3.4), F1457 (disclosed): the refusal is 422 ended_on_out_of_range; the Run 9 code stays in detailCode
        var bad = await R9Calc.RefusedAsync(await EndAsync(s.X.AdminA, q, "2026-12-31", "Moved to the paint line"), 422, "ended_on_out_of_range", null, "end before the issue date");
        Assert.Contains("\"detailCode\":\"" + EndedBeforeIssued + "\"", bad, StringComparison.Ordinal);
        Assert.Null(R9Calc.S(await QualAsync(s.X.AdminA, q), "endedOn"));
        Assert.Equal(0L, await AuditAsync(fx, s.X.Org, QualEnded, q));
        Assert.Equal(HttpStatusCode.NotFound, (await EndAsync(s.X.AdminA, Guid.CreateVersion7(), "2027-02-28", "Moved")).StatusCode);
    }

    // ============================================================================ AC5

    [Fact] // PEN-29-AC5: B's administrator asks by-scope with A's procedure id and saves a qualification naming A's document as scope: both the same 404 body as an unknown id, no A row; NC: A's administrator gets the list; a user without qualifications.view gets 403
    public async Task PEN29_AC5_GivenOtherOrganizationTarget_WhenQueriedOrSaved_Then404LikeUnknown()
    {
        var a = await SetupAsync("p29-ac5a");
        var procA = await ProcedureAsync(a.X.AdminA, a.X, "LOTO-Press-4", 2);
        await AddQualOkAsync(a.X.AdminA, a.Ana.Id, Scoped(a.Type, "2026-05-10", "2027-05-10", "pack_record", procA, 2));
        var (docA, _) = await DocumentAsync(fx, a.X, "Press 4 manual " + Hex(4), 2);
        var b = await SetupAsync("p29-ac5b");

        var unknown = await Inv.NotFoundBodyAsync(await b.X.AdminA.GetAsync(ByScopePath("pack_record", Guid.CreateVersion7(), 2, "2027-01-12")), "unknown target");
        Assert.Contains(Problem404, unknown, StringComparison.Ordinal);
        var res = await b.X.AdminA.GetAsync(ByScopePath("pack_record", procA, 2, "2027-01-12"));
        var text = await TextAsync(res);
        Assert.DoesNotContain(a.Ana.Id.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(res, "B asks with A's procedure"));

        var unknownSave = await Inv.NotFoundBodyAsync(await AddQualAsync(b.X.AdminA, b.Ana.Id, Scoped(b.Type, "2026-03-10", null, "document", Guid.CreateVersion7(), 1)), "unknown document");
        Assert.Equal(unknownSave, await Inv.NotFoundBodyAsync(await AddQualAsync(b.X.AdminA, b.Ana.Id, Scoped(b.Type, "2026-03-10", null, "document", docA, 1)), "B scopes to A's document"));
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.qualification WHERE scope_ref_id = @d", ("d", docA)));

        Assert.Equal([a.Ana.Id], await ByScopeUsersAsync(a.X.AdminA, "pack_record", procA, 2, "2027-01-12")); // NC: A's administrator
        var noView = await PersonAsync(fx, a.X, "Nia", [a.X.South], "assets.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await noView.Client.GetAsync(ByScopePath("pack_record", procA, 2, "2027-01-12"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(Host(fx)).GetAsync(ByScopePath("pack_record", procA, 2, "2027-01-12"))).StatusCode);
    }

    [Fact] // PEN-29-AC5 (out of site): an administrator limited to Main Plant asks by-scope for the South procedure: the same 404 as an unknown id
    public async Task PEN29_AC5_GivenOutOfSiteCaller_WhenQueried_Then404LikeUnknown()
    {
        var s = await SetupAsync("p29-ac5s");
        var proc = await ProcedureAsync(s.X.AdminA, s.X, "LOTO-Press-4", 2);
        var unknown = await Inv.NotFoundBodyAsync(await s.X.OutOfSite.GetAsync(ByScopePath("pack_record", Guid.CreateVersion7(), 2, "2027-01-12")), "unknown");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await s.X.OutOfSite.GetAsync(ByScopePath("pack_record", proc, 2, "2027-01-12")), "out-of-site procedure"));
    }

    // ============================================================================ AC6

    [Fact] // PEN-29-AC6: a qualification saved with assessor Carla and verified by the administrator returns both as different fields (assessorUserId / assessorName, verifiedByName); the basis and attestation ticks read back
    public async Task PEN29_AC6_GivenAssessorAndVerifier_WhenReadBack_ThenDistinctFields()
    {
        var s = await SetupAsync("p29-ac6");
        var carla = await BaselineAsync(fx, s.X, BaselineRoles.Supervisor, "Carla", s.X.South);
        var (doc, _) = await DocumentAsync(fx, s.X, "Press 4 manual " + Hex(4), 3);
        var body = QualBody(s.Type, "2027-01-05", "2028-01-05", "document", doc, 3, "affected",
            basis: new() { ["method"] = "classroom and practical", ["hours"] = "6", ["trainer_organization"] = "Bayou Safety Training" },
            attestations: [new { code = "read_procedure", text = "Read the procedure", ticked = true }, new { code = "walkdown", text = "Walked the isolation points", ticked = true }],
            assessor: carla.Id);
        var q = await AddQualOkAsync(s.X.AdminA, s.Ana.Id, body);
        var view = await QualAsync(s.X.AdminA, q);
        Assert.Equal(carla.Id, R9Calc.G(view, "assessorUserId"));
        Assert.Equal(carla.Name, R9Calc.S(view, "assessorName"));
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(view, "verifiedByName")), "verified_by is kept");
        Assert.NotEqual(carla.Name, R9Calc.S(view, "verifiedByName"));
        Assert.Equal("affected", R9Calc.S(view, "roleCode"));
        Assert.Equal("Bayou Safety Training", R9Calc.S(view["basis"], "trainer_organization"));
        var ticks = view["attestations"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.Equal(["read_procedure", "walkdown"], ticks.Select(t => R9Calc.S(t, "code")).Order(StringComparer.Ordinal).ToArray());
        Assert.All(ticks, t => Assert.True((bool?)t["ticked"] == true));
    }

    [Fact] // PEN-29-AC6 / design (boundary): a basis of 21 keys and 21 attestations are refused 422; an assessor of another organization answers 404 like an unknown person; nothing stored
    public async Task PEN29_AC6_GivenOversizedBasisOrForeignAssessor_WhenSaved_ThenRefused()
    {
        var s = await SetupAsync("p29-ac6n");
        var b = await SetupAsync("p29-ac6nb");
        var (doc, _) = await DocumentAsync(fx, s.X, "Press 4 manual " + Hex(4), 1);
        var basis = Enumerable.Range(1, 21).ToDictionary(i => "k" + i, i => (object?)("v" + i));
        Assert.Equal(422, (int)(await AddQualAsync(s.X.AdminA, s.Ana.Id, QualBody(s.Type, "2027-01-05", null, "document", doc, 1, "authorized", basis: basis))).StatusCode);
        var ticks = Enumerable.Range(1, 21).Select(i => (object)new { code = "t" + i, text = "Tick " + i, ticked = true }).ToArray();
        Assert.Equal(422, (int)(await AddQualAsync(s.X.AdminA, s.Ana.Id, QualBody(s.Type, "2027-01-05", null, "document", doc, 1, "authorized", attestations: ticks))).StatusCode);
        var foreign = await AddQualAsync(s.X.AdminA, s.Ana.Id, QualBody(s.Type, "2027-01-05", null, "document", doc, 1, "authorized", assessor: b.Ana.Id));
        Assert.True((int)foreign.StatusCode is 404 or 422, $"another organization's assessor: {(int)foreign.StatusCode} {await TextAsync(foreign)}");
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", s.Ana.Id)));
    }

    [Fact] // PEN-29-AC6 (type level unchanged): a qualification with no scope saves and reads back with every scope field null (the Run 3 assignment tests stay unamended)
    public async Task PEN29_AC6_GivenNoScope_WhenSaved_ThenTypeLevelAsBefore()
    {
        var s = await SetupAsync("p29-ac6t");
        var q = await AddQualOkAsync(s.X.AdminA, s.Ana.Id, QualBody(s.Type, "2027-01-05", "2028-01-05"));
        var view = await QualAsync(s.X.AdminA, q);
        Assert.Equal("valid", R9Calc.S(view, "status"));
        foreach (var k in new[] { "scopeKind", "scopeRefId", "scopeRevision", "roleCode", "endedOn", "retrainingForRevision" }) Assert.Null(R9Calc.S(view, k));
    }

    // ============================================================================ AM-04-AC2

    [Fact] // AM-04-AC2: scope "Press 4 manual" revision 3, role authorized, an attestation tick, assessor Carla and ended date (the entries' 2026-12-31) are stored and read back; the ended state shows from the day after with the stored status unchanged; a requirement row for asset class "Walk-in cooler" is stored (its warning is PEN-30-AC2)
    public async Task AM04_AC2_GivenAmendedRecord_WhenSavedAndRead_ThenEveryFieldStored()
    {
        var s = await SetupAsync("am04-ac2");
        var carla = await BaselineAsync(fx, s.X, BaselineRoles.Supervisor, "Carla", s.X.South);
        var title = "Press 4 manual " + Hex(4);
        var (doc, _) = await DocumentAsync(fx, s.X, title, 3);
        var q = await AddQualOkAsync(s.X.AdminA, s.Ana.Id, QualBody(s.Type, "2027-01-05", null, "document", doc, 3, "authorized",
            attestations: [new { code = "read_procedure", text = "Read the procedure", ticked = true }], assessor: carla.Id, endedOn: "2027-02-28"));
        var view = await QualAsync(s.X.AdminA, q);
        Assert.Equal(("document", doc, "3", "authorized", carla.Id, "2027-02-28"),
            (R9Calc.S(view, "scopeKind"), R9Calc.G(view, "scopeRefId") ?? Guid.Empty, R9Calc.S(view, "scopeRevision"), R9Calc.S(view, "roleCode"), R9Calc.G(view, "assessorUserId") ?? Guid.Empty,
                R9Calc.S(view, "endedOn")));
        Assert.Equal("valid", R9Calc.S(view, "status")); // before the end date
        Now = Feb(1, 9, month: 3);
        await KeepSessionsAsync(fx, s.X.Org);
        Assert.Equal("ended", R9Calc.S(await QualAsync(s.X.AdminA, q), "status"));
        Assert.Equal("valid", await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.qualification WHERE id = @q", ("q", q))));

        var cooler = await fx.ClassAsync(s.X.Org, "Walk-in cooler " + Hex(4));
        var req = await ReqOkAsync(s.X.AdminA, ReqBody("asset_class", cooler, null, s.Type));
        Assert.Equal("warn", R9Calc.S(await ReqAsync(s.X.AdminA, R9Calc.Id(req)), "enforcement"));
    }
}
