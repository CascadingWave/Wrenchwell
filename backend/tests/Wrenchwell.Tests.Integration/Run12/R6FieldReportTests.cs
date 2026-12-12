using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R6 (QA26, red first): SAF-67 report from the field - a safety concern request converted to an incident by a person, the request kept
/// (Functional Spec Safety R6 sections 2, 3, 5; Addendum S21, S27, S42; forks F502, F530; DR-9 / RS-14 anonymous reports not allowed).
/// Contract: R6Inv K-INV6 (R6InvestigationTests.cs) and R12R6Support.cs K1 to K7. Dates: Plant 1 America/Chicago, 2027-06-02. Red today: no
/// convert-to-incident route, no converted_to_incident status or converted_pack_record_id column, no safety_incident type. AC3 (public form)
/// is a guard of the built Run 3 intake (green before the build, must stay green).
/// </summary>
public sealed class R6FieldReportTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Submitted = R12R6.Chi(2027, 6, 2, 8, 30);
    private static readonly DateTimeOffset Converting = R12R6.Chi(2027, 6, 2, 14, 10);

    private static async Task<(R6Inv.ReqW R, Guid Req)> Req0412Async(TestDatabase fx, string key)
    {
        var r = await R6Inv.RequestWorldAsync(fx, key);
        Now = Submitted;
        return (r, await R6Inv.RequestAsync(r));
    }

    // ============================================================================ AC1

    [Fact] // SAF-67-AC1: Dana converts REQ-0412 (safety concern, Conveyor 3, Plant 1) at 14:10 CT with incidentType unsafe_condition: a safety_incident at Plant 1 on Conveyor 3 with occurred_at = the submission time; REQ-0412 converted_to_incident with its text, history and attachments kept and converted_pack_record_id = the incident; audits requests.request.converted_to_incident and records.packrecord.created
    public async Task SAF67_AC1_GivenSafetyRequest_WhenConverted_ThenIncidentAndRequestKept()
    {
        var (r, req) = await Req0412Async(fx, "67ac1");
        var before = await R6Inv.RequestRowAsync(fx, r.Org, req);
        var history = await R6Inv.HistoryAsync(fx, r.Org, req);
        var attachments = await fx.CountAsync(r.Org, "SELECT count(*) FROM app.request_attachment WHERE request_id = @r", ("r", req));
        var submittedAt = await R6Inv.SubmittedAtAsync(fx, r.Org, req);

        Now = Converting;
        var res = await R6Inv.ConvertAsync(r.Dana.Client, req, new() { ["incidentType"] = R6Inv.UnsafeCondition });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var answer = await R9Calc.OkAsync(res, "Dana converts REQ-0412");
        Assert.Equal(req, R9Calc.G(answer, "requestId"));
        var inc = R6Inv.IncidentIdOf(answer);

        var view = await R6Inv.ReadAsync(r.Dana.Client, inc);
        Assert.Equal(R12R6.Incident, (string?)view["recordTypeCode"]);
        Assert.Equal(r.Plant1, R9Calc.G(view, "siteId"));
        Assert.Equal(r.Conveyor3, R9Calc.G(view, "assetId"));
        Assert.Equal(R6Inv.UnsafeCondition, R2Pack.Field(view, "incident_type"));
        var occurred = DateTimeOffset.Parse(R2Pack.Field(view, "occurred_at")!, CultureInfo.InvariantCulture);
        Assert.True(Math.Abs((occurred - submittedAt).TotalSeconds) < 60, $"occurred_at defaults to the submission time {submittedAt:O}, got {occurred:O}");

        var after = (await R6Inv.RequestRowAsync(fx, r.Org, req)).Split('|');
        var was = before.Split('|');
        Assert.Equal(R6Inv.ConvertedToIncidentStatus, after[0]);
        Assert.Equal(inc.ToString(), after[1]);
        Assert.Equal(was[2], after[2]);
        Assert.Equal(was[3], after[3]);
        Assert.Equal("true", after[4]);
        Assert.Equal(history + 1, await R6Inv.HistoryAsync(fx, r.Org, req));
        Assert.Equal(1L, await R6Inv.HistoryAsync(fx, r.Org, req, R6Inv.ConvertedToIncidentStatus));
        Assert.Equal(attachments, await fx.CountAsync(r.Org, "SELECT count(*) FROM app.request_attachment WHERE request_id = @r", ("r", req)));
        await R9Calc.OkAsync(await r.Dana.Client.GetAsync($"{R12R6.V1}/requests/{req}"), "the request stays readable");

        Assert.Equal(1L, await R12R6.AuditCountAsync(fx, r.Org, R12R6.ConvertedToIncident, req));
        Assert.Equal(1L, await R12R6.AuditCountAsync(fx, r.Org, R12R6.PackCreated, inc));
    }

    // ============================================================================ AC2

    [Fact] // SAF-67-AC2: an unflagged request 422 request_not_safety_concern; REQ-0412 already converted 409 request_already_converted (its work order conversion keeps already_converted, F921); no incident row and no audit row for either
    public async Task SAF67_AC2_GivenUnflaggedOrConverted_WhenConverted_ThenRefusedNothingWritten()
    {
        var (r, req) = await Req0412Async(fx, "67ac2");
        var plain = await R6Inv.RequestAsync(r, "Dripping tap at the wash station", safety: false);
        Now = Converting;
        var inc = R6Inv.IncidentIdOf(await R9Calc.OkAsync(await R6Inv.ConvertAsync(r.Dana.Client, req), "the first conversion of REQ-0412"));
        var incidents = await R6Inv.IncidentsAsync(fx, r.Org);

        var seq = await R12R6.SeqAsync(fx, r.Org);
        await R9Calc.RefusedAsync(await R6Inv.ConvertAsync(r.Dana.Client, plain), 422, R6Inv.NotSafety, R6Inv.NotSafetyText, "an unflagged request");
        await R9Calc.RefusedAsync(await R6Inv.ConvertAsync(r.Dana.Client, req), 409, R6Inv.AlreadyConverted, R6Inv.AlreadyConvertedText, "REQ-0412 again");
        // Run 12 R6 (Developer ruling F921): the work order conversion of the converted_to_incident REQ-0412 keeps the existing already_converted
        var wo = await R9Calc.RefusedAsync(await R6Inv.ConvertToOrderAsync(fx, r, r.Dana.Client, req), 409, R6Inv.WoAlreadyConverted, null, "REQ-0412 to a work order");
        Assert.DoesNotContain(R6Inv.AlreadyConverted, wo, StringComparison.Ordinal);
        Assert.Equal(incidents, await R6Inv.IncidentsAsync(fx, r.Org));
        Assert.Empty(await R12R6.AuditSinceAsync(fx, r.Org, seq));
        var plainRow = (await R6Inv.RequestRowAsync(fx, r.Org, plain)).Split('|');
        Assert.NotEqual(R6Inv.ConvertedToIncidentStatus, plainRow[0]);
        Assert.Equal(string.Empty, plainRow[1]);
        Assert.Equal(inc.ToString(), (await R6Inv.RequestRowAsync(fx, r.Org, req)).Split('|')[1]);
    }

    // ============================================================================ AC3 (guard)

    [Fact] // SAF-67-AC3 / S21 / DR-9 (guard): the public form refuses an empty name ("Enter your name.") and an email-less phone-only submission (the email text); no request is created; a valid safety concern submission answers the reference only and the requester status is the neutral "Received"
    public async Task SAF67_AC3_GivenPublicForm_WhenNoNameOrNoEmail_ThenRefusedAndNeutralConfirmation()
    {
        var x = await Tq.SetupAsync(fx, "r12-67ac3");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var before = await fx.RequestCountAsync(x.Org);

        var c = RqQa.PublicClient(fx);
        var f = await RqQa.FormAsync(c, link.Token);
        var noName = await RqQa.SubmitAsync(c, link.Token, f, RqQa.Submission(f, x.S.Room1, description: "Guard missing on conveyor 3", safety: true, name: ""));
        Assert.Equal(422, (int)noName.StatusCode);
        Assert.Contains("Enter your name.", await noName.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var c2 = RqQa.PublicClient(fx);
        var f2 = await RqQa.FormAsync(c2, link.Token);
        var body = RqQa.Submission(f2, x.S.Room1, description: "Guard missing on conveyor 3", safety: true, phone: "555-0142");
        body["contactEmail"] = "";
        var noEmail = await RqQa.SubmitAsync(c2, link.Token, f2, body);
        Assert.Equal(422, (int)noEmail.StatusCode);
        Assert.Contains("Enter an email address. A phone number alone is not accepted; we send the confirmation link by email.", await noEmail.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));

        var c3 = RqQa.PublicClient(fx);
        var f3 = await RqQa.FormAsync(c3, link.Token);
        var ok = await RqQa.SubmitAsync(c3, link.Token, f3, RqQa.Submission(f3, x.S.Room1, description: "Guard missing on conveyor 3", safety: true));
        var code = await RqQa.SubmittedAsync(ok);
        var answer = JsonNode.Parse(await ok.Content.ReadAsStringAsync()) as JsonObject;
        Assert.Equal(["referenceCode"], answer!.Select(p => p.Key).ToArray());
        var id = await fx.RequestIdAsync(x.Org, code);
        var label = RequestStatusLabelOf(await fx.RequestStatusAsync(x.Org, id));
        Assert.Equal("Received", label);
    }

    private static string RequestStatusLabelOf(string status) => Wrenchwell.Modules.Work.Contracts.RequestStatusLabels.Requester(status);

    // ============================================================================ AC4

    [Fact] // SAF-67-AC4: Bruno converting REQ-0412 and reading its incident gets the unknown-id 404 body on both; Tom (the requester, no incident view) gets 404 on the incident and 200 on the request; NC1 Dana reads the incident, NC2 Dana converts another flagged request
    public async Task SAF67_AC4_GivenOtherOrgOrNoView_WhenConvertOrRead_Then404AndNc()
    {
        var (r, req) = await Req0412Async(fx, "67ac4");
        var other = await R6Inv.RequestAsync(r, "Loose handrail at the mezzanine stairs");
        Now = Converting;
        var inc = R6Inv.IncidentIdOf(await R9Calc.OkAsync(await R6Inv.ConvertAsync(r.Dana.Client, req), "Dana converts REQ-0412"));
        var bravo = await R12R6.BravoAsync(fx, "67ac4");
        // Run 12 R6 (QA set-up fix, B29b, F969): the baseline Technician holds no pack_records grant on disk (K525), so Tom's GET /pack-records/{id}
        // answered the route's 403 for a random id too and the no-oracle comparison never ran (as Sam in SAF-65, B29a); Tom, the technician who
        // reads the request but not the incident, also gets pack_records.view at Plant 1 (a custom role assigned by Alex): no template, no role
        // the incident rule names
        var viewRole = await R4P.RoleAsync(r.I.X, "pack_records.view");
        await R9Calc.OkAsync(await r.I.W.Alex.PostAsync($"{R12R6.V1}/users/{r.Tom.Id}/role-assignments",
            new { roleId = viewRole, allSites = false, siteIds = new[] { r.Plant1 }, reason = "Reads pack records at Plant 1 (QA set-up, F969)" }), "Tom gets pack_records.view at Plant 1");
        var incidents = await R6Inv.IncidentsAsync(fx, r.Org);

        Assert.Equal(await R12Rec.NotFoundAsync(await R6Inv.ConvertAsync(bravo.AdminA, Guid.CreateVersion7()), "Bruno converts a random id"),
            await R12Rec.NotFoundAsync(await R6Inv.ConvertAsync(bravo.AdminA, other), "Bruno converts Alpha's request"));
        await R12R6.SameAsUnknownAsync(bravo.AdminA, await R12R6.GetAsync(bravo.AdminA, inc), "Bruno reads the incident");
        Assert.Equal(incidents, await R6Inv.IncidentsAsync(fx, r.Org));
        var otherRow = (await R6Inv.RequestRowAsync(fx, r.Org, other)).Split('|');
        Assert.NotEqual(R6Inv.ConvertedToIncidentStatus, otherRow[0]);
        Assert.Equal(string.Empty, otherRow[1]);

        await R12R6.SameAsUnknownAsync(r.Tom.Client, await R12R6.GetAsync(r.Tom.Client, inc), "Tom reads the incident");
        await R9Calc.OkAsync(await r.Tom.Client.GetAsync($"{R12R6.V1}/requests/{req}"), "Tom reads his request");

        await R9Calc.OkAsync(await R12R6.GetAsync(r.Dana.Client, inc), "NC1: Dana reads the incident");
        var nc2 = await R6Inv.ConvertAsync(r.Dana.Client, other);
        Assert.True(nc2.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"NC2: Dana converts another flagged request: {(int)nc2.StatusCode} {await nc2.Content.ReadAsStringAsync()}");
    }

    // ============================================================================ AC5

    [Fact] // SAF-67-AC5: X-Client-Operation-Id 0192f0aa-0067-7000-8000-000000000067 twice: one incident, one converted audit row, the replay 200 with the same ids; with requests.request.converted_to_incident refused the request is unchanged and no incident exists
    public async Task SAF67_AC5_GivenReplayOrAuditFailure_WhenConverted_ThenOneOrNone()
    {
        var (r, req) = await Req0412Async(fx, "67ac5");
        var failing = await R6Inv.RequestAsync(r, "Exposed wiring at panel 7");
        Now = Converting;
        var before = await R6Inv.RequestRowAsync(fx, r.Org, failing);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, r.Org, R12R6.ConvertedToIncident, () => R6Inv.ConvertAsync(r.Dana.Client, failing));
        Assert.False(failed.IsSuccessStatusCode, "the conversion fails with its audit row");
        Assert.Equal(before, await R6Inv.RequestRowAsync(fx, r.Org, failing));
        Assert.Equal(0L, await R6Inv.IncidentsAsync(fx, r.Org));

        const string op = "0192f0aa-0067-7000-8000-000000000067";
        var first = await R6Inv.ConvertAsync(r.Dana.Client, req, op: op);
        var again = await R6Inv.ConvertAsync(r.Dana.Client, req, op: op);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var a = await R9Calc.OkAsync(first, "first");
        var b = await R9Calc.OkAsync(again, "replay");
        Assert.Equal(R6Inv.IncidentIdOf(a), R6Inv.IncidentIdOf(b));
        Assert.Equal(R9Calc.G(a, "requestId"), R9Calc.G(b, "requestId"));
        Assert.Equal(1L, await R6Inv.IncidentsAsync(fx, r.Org));
        Assert.Equal(1L, await R12R6.AuditCountAsync(fx, r.Org, R12R6.ConvertedToIncident, req));
    }

    // ============================================================================ AC6

    [Fact] // SAF-67-AC6: Dana converts REQ-0420 to an incident while Rita converts it to a work order in the same second: one succeeds, the other 409 (incident route request_already_converted, work order route already_converted, F921); the request ends in exactly one converted state
    public async Task SAF67_AC6_GivenTwoReviewers_WhenIncidentAndOrderAtOnce_ThenOneWins()
    {
        var r = await R6Inv.RequestWorldAsync(fx, "67ac6");
        Now = Submitted;
        var req = await R6Inv.RequestAsync(r, "Guard missing on conveyor 3 (REQ-0420)");
        Now = Converting;
        var both = await Task.WhenAll(R6Inv.ConvertAsync(r.Dana.Client, req), R6Inv.ConvertToOrderAsync(fx, r, r.Rita.Client, req));
        Assert.Equal(1, both.Count(x => x.IsSuccessStatusCode));
        var loser = both.Single(x => !x.IsSuccessStatusCode);
        // Run 12 R6 (Developer ruling F921): the incident route's loser answers request_already_converted; the work order route's loser keeps the existing already_converted
        if (loser == both[0])
        {
            await R9Calc.RefusedAsync(loser, 409, R6Inv.AlreadyConverted, null, "the incident conversion loses");
        }
        else
        {
            var text = await R9Calc.RefusedAsync(loser, 409, R6Inv.WoAlreadyConverted, null, "the work order conversion loses");
            Assert.DoesNotContain(R6Inv.AlreadyConverted, text, StringComparison.Ordinal);
        }
        var row = (await R6Inv.RequestRowAsync(fx, r.Org, req)).Split('|');
        var orders = await fx.CountAsync(r.Org, "SELECT count(*) FROM app.work_request WHERE id = @r AND converted_work_order_id IS NOT NULL", ("r", req));
        if (row[0] == R6Inv.ConvertedToIncidentStatus)
        {
            Assert.Equal(1L, await R6Inv.IncidentsAsync(fx, r.Org));
            Assert.Equal(0L, orders);
        }
        else
        {
            Assert.Equal("converted", row[0]);
            Assert.Equal(0L, await R6Inv.IncidentsAsync(fx, r.Org));
            Assert.Equal(string.Empty, row[1]);
            Assert.Equal(1L, orders);
        }
    }

    // ============================================================================ person only (S27, F502, S42)

    [Theory] // S27 / F502 / S42: a non-person actor converting a safety concern request is refused 403 regulated_action_person_only with exactly one records.regulatedaction.refused row; no incident, the request unchanged
    [MemberData(nameof(R6InvestigationTests.NonPersons), MemberType = typeof(R6InvestigationTests))]
    public async Task S27_GivenNonPerson_WhenConverting_ThenPersonOnly(ActorKind kind, string source, string dbKind)
    {
        var (r, req) = await Req0412Async(fx, "67np" + dbKind[..2] + source[..2]);
        Now = Converting;
        var before = await R6Inv.RequestRowAsync(fx, r.Org, req);
        var actor = kind == ActorKind.User ? r.Dana.Id : Guid.CreateVersion7();
        var seq = await R12R6.SeqAsync(fx, r.Org);
        var ex = await R12Rec.InvokeAsync(r.Org, kind, actor, source, "RequestConversion", "ConvertToIncidentAsync", new { incidentType = R6Inv.UnsafeCondition }, [req]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"{source} converts a request: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, r.Org, seq, dbKind, source + " converts a request to an incident");
        Assert.Equal(0L, await R6Inv.IncidentsAsync(fx, r.Org));
        Assert.Equal(before, await R6Inv.RequestRowAsync(fx, r.Org, req));
    }
}
