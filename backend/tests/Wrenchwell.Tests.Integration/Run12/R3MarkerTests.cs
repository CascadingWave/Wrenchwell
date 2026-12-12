using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Insp;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R3 (QA, red first): SAF-26 rarely used procedures (Functional Spec Safety R3 3.1, 3.3; Addendum S11 (maximum kept), S27; F509).
/// The marker is a pack record of type procedure_inspection_marker (fields procedure, marker_kind rarely_used, reason, approver, effective_on;
/// statuses proposed, active, ended); the named approver signs slot 1 (separation: never the creator) and the marker becomes active
/// (records.inspectionmarker.activated). A use (work_order_pinned: the pin at safety panel acknowledgment, assets.documentpin.moved) of a
/// procedure with an active marker opens ONE task of safety.proc_inspection_use due the existing maximum, triggered_by_event / triggered_by_ref
/// stamped (the work order), records.inspectionclock.use_triggered. Dates moved one year (I1): ECP-031 approved 2027-03-31, maximum 2028-03-31,
/// marker 2027-06-10/11, pins 2027-11-03. Red today: no marker type, no use codes, no use template.
/// </summary>
public sealed class R3MarkerTests(TestDatabase fx)
{
    private const string Reason = "Seasonal line, run twice a year at most";

    private sealed record M(World W, R2Pack.Person Dana, Guid Marker);

    private static Dictionary<string, object?> MarkerFields(World w, Guid approver) => new()
    {
        ["procedure"] = w.Doc.ToString(), ["marker_kind"] = "rarely_used", ["reason"] = Reason, ["approver"] = approver.ToString(), ["effective_on"] = "2027-06-11",
    };

    /// <summary>ECP-031 approved 2027-03-31; Dana (an administrator of records with the approve verb) proposes the marker on 2027-06-10 naming <paramref name="approverIsDana"/> ? herself : Priti.</summary>
    private static async Task<M> ProposedAsync(TestDatabase fx, string key, bool approverIsDana = false, string? op = null)
    {
        var w = await WorldAsync(fx, key, Chi(2027, 3, 31, 9), "ECP-031", authorizedRoster: false);
        var dana = await R4P.PersonAsync(fx, w.X, "DanaO", [w.X.South], CoordinatorVerbs);
        Now = Chi(2027, 6, 10, 9);
        var made = await R12Rec.CreatedAsync(await CreateAsync(dana.Client, w, MarkerFields(w, approverIsDana ? dana.Id : w.Priti.Id), "MRK-ECP-031", op, Marker), "Dana proposes the marker");
        return new M(w, dana, R9Calc.Id(made));
    }

    private static async Task<M> ActiveAsync(TestDatabase fx, string key)
    {
        var m = await ProposedAsync(fx, key);
        Now = Chi(2027, 6, 11, 9);
        await R3Sig.SignOkAsync(fx, m.W.Priti, m.Marker, 1, what: "Priti approves the marker");
        return m;
    }

    /// <summary>A work order on Press 4 (linked to the procedure) acknowledged by Luis at <paramref name="at"/>: the pin (work_order_pinned).</summary>
    private static async Task<Guid> PinnedOrderAsync(TestDatabase fx, World w, DateTimeOffset at, string title)
    {
        Now = at.AddHours(-1);
        var wo = await R12Proc.OrderOnAsync(fx, w.X, w.Press4, title);
        await R9Calc.OkAsync(await R12Proc.MoveAsync(w.X.AdminA, wo, "approve"), "approve " + title);
        Now = at;
        await R9Calc.OkAsync(await R12Proc.AckAsync(w.L.Luis.Client, wo), "acknowledge the safety panel of " + title);
        return wo;
    }

    [Fact] // SAF-26-AC1: Priti (named, holds approve) signs on 2027-06-11: the marker is active, records.inspectionmarker.activated; the 12-month clock is unchanged
    public async Task SAF26_AC1_GivenProposedMarker_WhenApproverSigns_ThenActive()
    {
        var m = await ActiveAsync(fx, "m-ac1");
        Assert.Equal("active", R9Calc.S(await R2Pack.GetAsync(m.W.Priti.Client, m.Marker), "status"));
        Assert.Equal(1L, await AuditNamingAsync(fx, m.W.Org, MarkerActivated, m.Marker));
        Assert.Equal("2028-03-31", (await OneTaskAsync(fx, m.W.Org, m.W.Headers))[2]);
    }

    private const string ApproverNotPermitted = "marker_approver_not_permitted";

    private static Task<long> MarkersAsync(TestDatabase fx, Guid org) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @c", ("c", Marker));

    [Fact] // SAF-26 create guard (QA code marker_approver_not_permitted, 422): a named approver without pack_records.approve at the record's site (Bao: none; Olga: approve at Main Plant only) is refused and nothing is persisted; control: Priti (approve at Plant 1) is accepted
    public async Task SAF26_Guard_GivenApproverWithoutApproveAtSite_WhenMarkerCreated_Then422NothingPersisted()
    {
        var w = await WorldAsync(fx, "m-guard", Chi(2027, 3, 31, 9), "ECP-031", authorizedRoster: false);
        var dana = await R4P.PersonAsync(fx, w.X, "DanaO", [w.X.South], CoordinatorVerbs);
        var olga = await R4P.PersonAsync(fx, w.X, "Olga", [w.X.Main], CoordinatorVerbs);
        Now = Chi(2027, 6, 10, 9);
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        foreach (var (who, id) in new[] { ("Bao (no approve verb)", w.Bao.Id), ("Olga (approve at Main Plant only)", olga.Id) })
        {
            var res = await CreateAsync(dana.Client, w, MarkerFields(w, id), "MRK-ECP-031", type: Marker);
            await R9Calc.RefusedAsync(res, 422, ApproverNotPermitted, null, "marker naming " + who);
        }

        Assert.Equal(0L, await MarkersAsync(fx, w.Org));
        Assert.DoesNotContain(await R12Rec.AuditSinceAsync(fx, w.Org, seq), r => r.StartsWith(PackCreated + "|", StringComparison.Ordinal));
        await R12Rec.CreatedAsync(await CreateAsync(dana.Client, w, MarkerFields(w, w.Priti.Id), "MRK-ECP-031", type: Marker), "control: Priti approves at Plant 1");
        Assert.Equal(1L, await MarkersAsync(fx, w.Org));
    }

    [Fact] // SAF-26 create guard, cross-org: an approver of another organization is refused exactly like a random user id (no oracle) and nothing is persisted; Bravo's administrator creating a marker on Alpha's procedure is refused like a random procedure id
    public async Task SAF26_Guard_GivenOtherOrganization_WhenMarkerCreated_ThenSameAsUnknownNothingPersisted()
    {
        var w = await WorldAsync(fx, "m-guardx", Chi(2027, 3, 31, 9), "ECP-031", authorizedRoster: false);
        var dana = await R4P.PersonAsync(fx, w.X, "DanaO", [w.X.South], CoordinatorVerbs);
        var bravo = await R12Pack.OrgAsync(fx, "m-guardx-bravo", Now);
        await R12Rec.ShippedOnAsync(fx, bravo);
        var bravoApprover = await R4P.PersonAsync(fx, bravo, "Bruno", [bravo.South], CoordinatorVerbs);
        Now = Chi(2027, 6, 10, 9);

        var random = await CreateAsync(dana.Client, w, MarkerFields(w, Guid.CreateVersion7()), "MRK-ECP-031", type: Marker);
        var foreign = await CreateAsync(dana.Client, w, MarkerFields(w, bravoApprover.Id), "MRK-ECP-031", type: Marker);
        Assert.False(foreign.IsSuccessStatusCode, "another organization's approver is refused");
        Assert.Equal((int)random.StatusCode, (int)foreign.StatusCode);
        Assert.True((int)foreign.StatusCode is 404 or 422, $"refused 404/422: {(int)foreign.StatusCode}");
        Assert.Equal(Scrub(await random.Content.ReadAsStringAsync()), Scrub(await foreign.Content.ReadAsStringAsync()));

        var bravoBody = new Dictionary<string, object?>
        {
            ["procedure"] = w.Doc.ToString(), ["marker_kind"] = "rarely_used", ["reason"] = "Probe from another organization", ["approver"] = bravoApprover.Id.ToString(),
            ["effective_on"] = "2027-06-11",
        };
        var probe = await R2Pack.CreateAsync(bravo.AdminA, R2Pack.RecordBody(Marker, bravo.South, "MRK-PROBE", bravoBody));
        bravoBody["procedure"] = Guid.CreateVersion7().ToString();
        var unknown = await R2Pack.CreateAsync(bravo.AdminA, R2Pack.RecordBody(Marker, bravo.South, "MRK-PROBE", bravoBody));
        Assert.False(probe.IsSuccessStatusCode, "Bravo cannot mark Alpha's procedure");
        Assert.Equal((int)unknown.StatusCode, (int)probe.StatusCode);
        Assert.Equal(Scrub(await unknown.Content.ReadAsStringAsync()), Scrub(await probe.Content.ReadAsStringAsync()));
        Assert.Equal(0L, await MarkersAsync(fx, w.Org));
        Assert.Equal(0L, await MarkersAsync(fx, bravo.Org));
    }

    private static string Scrub(string body) =>
        System.Text.RegularExpressions.Regex.Replace(body, "\"traceId\":\"[^\"]*\"|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", string.Empty);

    [Fact] // SAF-26-AC2 / S11: WO-5521's pin on 2027-11-03 opens ONE use task due the maximum 2028-03-31, triggered by that order; WO-5530's pin the same day adds nothing
    public async Task SAF26_AC2_GivenActiveMarker_WhenTwoPinsSameDay_ThenOneUseTaskAtTheMaximum()
    {
        var m = await ActiveAsync(fx, "m-ac2");
        await R9Calc.OkAsync(await R12Proc.LinkAssetAsync(m.W.L.Marcus.Client, m.W.Doc, m.W.Press4), "ECP-031 covers Press 4");
        var wo1 = await PinnedOrderAsync(fx, m.W, Chi(2027, 11, 3, 8), "WO-5521 platen seal");
        await StarterAsync(m.W.Org, Now);
        var wo2 = await PinnedOrderAsync(fx, m.W, Chi(2027, 11, 3, 13), "WO-5530 guard bolts");
        await StarterAsync(m.W.Org, Now);

        var use = await OneTaskAsync(fx, m.W.Org, m.W.Headers, UseTemplate);
        Assert.Equal("2028-03-31", use[2]);
        Assert.Equal("work_order_pinned", use[3]);
        Assert.Equal(wo1.ToString(), use[4]);
        Assert.NotEqual(wo2.ToString(), use[4]);
        Assert.Equal(1L, await AuditCountAsync(fx, m.W.Org, ClockUseTriggered));
        Assert.Single(await TasksAsync(fx, m.W.Org, m.W.Headers, UseTemplate));
    }

    [Fact] // SAF-26-AC2 / S11: with no use and no inspection the marked procedure still turns overdue the day after the maximum (2028-04-01)
    public async Task SAF26_AC2_GivenMarkerNoUse_WhenMaximumPasses_ThenOverdue()
    {
        var m = await ActiveAsync(fx, "m-ac2o");
        var task = Guid.Parse((await OneTaskAsync(fx, m.W.Org, m.W.Headers))[0]);
        await DailyBreachAsync(m.W.Org, Chi(2028, 4, 1, 1));
        Assert.Equal("true", R9Calc.S(await TaskViewAsync(m.W.Priti.Client, task), "late"));
    }

    [Fact] // SAF-26 control: without an active marker a pin opens no use task (the annual clock alone)
    public async Task SAF26_GivenNoMarker_WhenPinned_ThenNoUseTask()
    {
        var w = await WorldAsync(fx, "m-none", Chi(2027, 3, 31, 9), "ECP-031", authorizedRoster: false);
        await R9Calc.OkAsync(await R12Proc.LinkAssetAsync(w.L.Marcus.Client, w.Doc, w.Press4), "ECP-031 covers Press 4");
        await PinnedOrderAsync(fx, w, Chi(2027, 11, 3, 8), "WO-5521 platen seal");
        await StarterAsync(w.Org, Now);
        Assert.Empty(await TasksAsync(fx, w.Org, w.Headers, UseTemplate));
    }

    [Fact] // SAF-26-AC3: Dana names herself and signs: refused signature_separation_of_duties with the entry text, records.signature.refused, still proposed
    public async Task SAF26_AC3_GivenCreatorAsApprover_WhenSigns_ThenSeparationRefused()
    {
        var m = await ProposedAsync(fx, "m-ac3", approverIsDana: true);
        Now = Chi(2027, 6, 11, 9);
        var res = await R3Sig.SignAsync(fx, m.Dana, m.Marker, 1);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode is 403 or 409, $"refused: {(int)res.StatusCode} {body}");
        Assert.Contains(SoD, body, StringComparison.Ordinal);
        Assert.Contains("The approver must be a different person from the person who marks the procedure.", body, StringComparison.Ordinal);
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, m.W.Org, SignatureRefused, m.Marker));
        Assert.Equal("proposed", R9Calc.S(await R2Pack.GetAsync(m.Dana.Client, m.Marker), "status"));
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, m.W.Org, m.Marker));
    }

    [Theory] // SAF-26-AC3 / S27: a rule or AI actor signing the marker is refused 403 with an audit row carrying its actor kind; nothing signed
    [InlineData(ActorKind.Rule, "rule", "rule")]
    [InlineData(ActorKind.Ai, "ai", "ai")]
    public async Task SAF26_AC3_GivenNonPerson_WhenSigns_Then403AndAudited(ActorKind kind, string source, string dbKind)
    {
        var m = await ProposedAsync(fx, "m-np-" + source);
        var seq = await R12Rec.SeqAsync(fx, m.W.Org);
        var ex = await R12Rec.InvokeAsync(m.W.Org, kind, Guid.CreateVersion7(), source, "RecordSignatureService", "SignAsync",
            new { slotNo = 1, recordVersion = 1, password = fx.Password }, [m.Marker]);
        Assert.True(ex is CodedException { Status: 403 }, "403: " + R12Rec.Show(ex));
        var rows = await R12Rec.AuditSinceAsync(fx, m.W.Org, seq);
        Assert.True(rows.Count == 1 && rows[0].Split('|')[1] == dbKind && rows[0].Contains(".refused|", StringComparison.Ordinal), "one refusal row with the actor kind: " + string.Join(" || ", rows));
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, m.W.Org, m.Marker));
    }

    [Fact] // SAF-26-AC4: GET the active marker as Bravo's administrator and as an Alpha user outside Plant 1: 404 with the unknown-id body; NC1 Priti reads it
    public async Task SAF26_AC4_GivenOtherOrgOrSite_WhenMarkerRead_Then404SameBody()
    {
        var m = await ActiveAsync(fx, "m-ac4");
        var bravo = await R12Pack.OrgAsync(fx, "m-ac4-bravo", Now);
        foreach (var c in new[] { bravo.AdminA, m.W.X.OutOfSite })
            Assert.Equal(await R12Rec.UnknownRecordAsync(c), await R12Rec.NotFoundAsync(await c.GetAsync(RecordPath(m.Marker)), "someone else's marker"));
        await R2Pack.GetAsync(m.W.Priti.Client, m.Marker);
    }

    [Fact] // SAF-26-AC5: the create sent twice with one operation id makes one marker and one created row
    public async Task SAF26_AC5_GivenSameOperationId_WhenCreatedTwice_ThenOneMarker()
    {
        const string op = "0192f0aa-2600-7000-8000-000000000001";
        var m = await ProposedAsync(fx, "m-ac5", op: op);
        var again = await R12Rec.CreatedAsync(await CreateAsync(m.Dana.Client, m.W, MarkerFields(m.W, m.W.Priti.Id), "MRK-ECP-031", op, Marker), "replay");
        Assert.Equal(m.Marker, R9Calc.Id(again));
        Assert.Equal(1L, await fx.CountAsync(m.W.Org, "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @c",
            ("c", Marker)));
        Assert.Equal(1L, await AuditNamingAsync(fx, m.W.Org, PackCreated, m.Marker));
    }

    [Fact] // SAF-26-AC5: when records.inspectionmarker.activated cannot be written the approval fails: still proposed, no signature
    public async Task SAF26_AC5_GivenAuditFailure_WhenApproved_ThenStaysProposed()
    {
        var m = await ProposedAsync(fx, "m-ac5f");
        Now = Chi(2027, 6, 11, 9);
        var res = await R9Calc.WithAuditRefusedAsync(fx, m.W.Org, MarkerActivated, () => R3Sig.SignAsync(fx, m.W.Priti, m.Marker, 1));
        Assert.False(res.IsSuccessStatusCode, "the approval fails with its audit");
        Assert.Equal("proposed", R9Calc.S(await R2Pack.GetAsync(m.W.Priti.Client, m.Marker), "status"));
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, m.W.Org, m.Marker));
        Assert.Equal(0L, await AuditCountAsync(fx, m.W.Org, MarkerActivated));
    }
}
