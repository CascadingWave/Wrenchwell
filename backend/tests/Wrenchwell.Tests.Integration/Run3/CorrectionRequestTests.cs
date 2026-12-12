using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6b, correction requests on a sealed order (WOM-30 AC5 data, Closeout spec 6.3 SL3/SL4, contract F107): an assignee or an
/// execute holder asks for a fix with a reason; correct holders are notified; a correct holder files it (an addendum linked to it) or
/// declines it with a reason. The R5a "Ask for a fix" on a time row is ONE entry point routed by status: open order = time_entry_correction
/// (R5a, unchanged), Closed order = work_order_correction_request. Shapes: <see cref="R6bQa"/> H1, H5, H6, H11, H12.
/// </summary>
public sealed class CorrectionRequestTests(TestDatabase fx)
{
    [Fact] // SL3 / F107: the assigned technician requests a correction on a Closed order (reason, requested value): 201 status requested with the original value read from the record; workorders.correction.requested; correct holders (planner, supervisor) notified, the technician not
    public async Task WOM30_GivenClosedOrder_WhenTechnicianRequestsCorrection_ThenRequestedAndCorrectHoldersNotified()
    {
        var c = await ClosedAsync(fx, "r6b-cr-req", hours: 2m);
        var x = c.X;
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "crpln");
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "crsup");
        var entry = R5aQa.Items(await R5aQa.TimeAsync(x.Admin, c.Wo)).Select(WoQa.Id).Single();

        var r = await R5bQa.CreatedAsync(await RequestCorrectionAsync(c.Tec.Client, c.Wo, "time_entry", entry, "I entered 2 h, it was 1.5 h", "1.5"), "request a correction");

        Assert.Equal("requested", (string?)r["status"]);
        Assert.Equal("1.5", (string?)r["requestedValue"]);
        Assert.Equal(2m, decimal.Parse((string)r["originalValue"]!, System.Globalization.CultureInfo.InvariantCulture)); // WOM-30-AC5: both values side by side
        Assert.Equal(1L, await CorrectionRequestRowsAsync(fx, x.Org, c.Wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CorrectionRequested, c.Wo));
        Assert.True(await NoticesAsync(fx, x.Org, pln.Id, NoticeCorrectionRequested, c.Wo) >= 1, "planner (correct) notified");
        Assert.True(await NoticesAsync(fx, x.Org, sup.Id, NoticeCorrectionRequested, c.Wo) >= 1, "supervisor (correct) notified");
        Assert.Equal(0L, await NoticesAsync(fx, x.Org, c.Tec.Id, NoticeCorrectionRequested, c.Wo));
        Assert.Contains(await CorrectionRequestsAsync(pln.Client, c.Wo), q => WoQa.Id(q) == WoQa.Id(r));
    }

    [Fact] // SL4 file: a correct holder files the request as an addendum: the request is filed and linked to the addendum, the addendum carries the request id; workorders.correction.filed; deciding again 409
    public async Task WOM30_GivenRequest_WhenFiled_ThenAddendumLinkedAndRequestFiled()
    {
        var c = await ClosedAsync(fx, "r6b-cr-file", hours: 2m);
        var x = c.X;
        var entry = R5aQa.Items(await R5aQa.TimeAsync(x.Admin, c.Wo)).Select(WoQa.Id).Single();
        var req = WoQa.Id(await R5bQa.CreatedAsync(await RequestCorrectionAsync(c.Tec.Client, c.Wo, "time_entry", entry, "Wrong hours", "1.5"), "request"));

        var filed = await R6aQa.OkOrCreatedAsync(await FileRequestAsync(x.Admin, c.Wo, req, Addendum(reason: "Technician's correction request: wrong hours", targetKind: "time_entry",
            targetId: entry, fieldName: "hours", newValue: "1.5", body: null)), "file the request");

        var row = await CorrectionRequestRowAsync(fx, x.Org, req);
        Assert.Equal("filed", (string?)row["status"]);
        Assert.NotNull((string?)row["addendum_id"]);
        var addendum = await AddendumRowAsync(fx, x.Org, Guid.Parse((string)row["addendum_id"]!));
        Assert.Equal(req.ToString(), (string?)addendum["correction_request_id"]);
        Assert.Equal(1L, await AddendumRowsAsync(fx, x.Org, c.Wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CorrectionFiled, c.Wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, AddendumAdded, c.Wo));
        Assert.NotNull(filed);
        Assert.Equal(HttpStatusCode.Conflict, (await DeclineRequestAsync(x.Admin, c.Wo, req, "Too late")).StatusCode);
    }

    [Fact] // SL4 decline: needs a reason (422 "reason"); declined with the reason, no addendum; workorders.correction.declined; a technician (no correct) cannot decide (403)
    public async Task WOM30_GivenRequest_WhenDeclined_ThenReasonStoredNoAddendumAndTechnicianRefused()
    {
        var c = await ClosedAsync(fx, "r6b-cr-decl");
        var x = c.X;
        var req = WoQa.Id(await R5bQa.CreatedAsync(await RequestCorrectionAsync(c.Tec.Client, c.Wo, "other", null, "Finding should be found, not nothing found"), "request"));

        await WoQa.RefusedAsync(await DeclineRequestAsync(c.Tec.Client, c.Wo, req, "I changed my mind"), HttpStatusCode.Forbidden, null, "technician declines");
        await WoQa.RefusedAsync(await FileRequestAsync(c.Tec.Client, c.Wo, req, Addendum()), HttpStatusCode.Forbidden, null, "technician files");
        await WoQa.FieldErrorAsync(await DeclineRequestAsync(x.Admin, c.Wo, req, "  "), "reason", "decline without reason");
        await WoQa.OkAsync(await DeclineRequestAsync(x.Admin, c.Wo, req, "The step results show a finding was recorded"), "decline");

        var row = await CorrectionRequestRowAsync(fx, x.Org, req);
        Assert.Equal("declined", (string?)row["status"]);
        Assert.Equal("The step results show a finding was recorded", (string?)row["decline_reason"]);
        Assert.Null((string?)row["addendum_id"]);
        Assert.Equal(0L, await AddendumRowsAsync(fx, x.Org, c.Wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CorrectionDeclined, c.Wo));
    }

    [Fact] // SL3 negative floor: blank reason 422 "reason"; an auditor (not assignee, no execute) 403; organization B 404; an open order 409; nothing stored
    public async Task WOM30_GivenInvalidRequests_WhenSent_ThenRefusedAndNothingStored()
    {
        var c = await ClosedAsync(fx, "r6b-cr-neg");
        var x = c.X;
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "craud");
        var b = await WoQa.SetupAsync(fx, "r6b-cr-neg-b");

        await WoQa.FieldErrorAsync(await RequestCorrectionAsync(c.Tec.Client, c.Wo, "other", null, " "), "reason", "blank reason");
        await WoQa.RefusedAsync(await RequestCorrectionAsync(aud.Client, c.Wo, "other", null, "Auditor"), HttpStatusCode.Forbidden, null, "auditor");
        await WoQa.RefusedAsync(await RequestCorrectionAsync(b.Admin, c.Wo, "other", null, "Org B"), HttpStatusCode.NotFound, null, "org B");
        Assert.Equal(0L, await CorrectionRequestRowsAsync(fx, x.Org, c.Wo));

        var tec = await R3bQa.UserAsync(fx, x, "TEC", "cropen", x.O.Org.SiteId);
        var open = await R5aQa.InProgressAsync(fx, x, tec);
        Assert.Equal(HttpStatusCode.Conflict, (await RequestCorrectionAsync(tec.Client, open, "other", null, "Not sealed yet")).StatusCode);
        Assert.Equal(0L, await CorrectionRequestRowsAsync(fx, x.Org, open));
    }

    [Fact] // F107 / H6 (shared-surface regression, R5a "Ask for a fix"): on a Closed order the time row's ask-fix creates ONE work_order_correction_request (target time_entry) and no time_entry_correction; a replay of the same operation id creates no second request (WOM-30-AC5 retry)
    public async Task WOM30_AC5_GivenClosedOrder_WhenAskForFixOnTimeRow_ThenCorrectionRequestNotTimeCorrection()
    {
        var c = await ClosedAsync(fx, "r6b-cr-askfix", hours: 2m);
        var x = c.X;
        var entry = R5aQa.Items(await R5aQa.TimeAsync(c.Tec.Client, c.Wo)).Select(WoQa.Id).Single();
        var op = Op();

        await R6aQa.OkOrCreatedAsync(await AskFixAsync(c.Tec.Client, c.Wo, entry, "I entered 2 h, it was 1.5 h", "1.5", op), "ask for a fix on Closed");
        await R6aQa.OkOrCreatedAsync(await AskFixAsync(c.Tec.Client, c.Wo, entry, "I entered 2 h, it was 1.5 h", "1.5", op), "retry");

        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_correction_request WHERE work_order_id = @w AND target_kind = 'time_entry' AND target_id = @e",
            ("w", c.Wo), ("e", entry)));
        Assert.Equal(0L, await R5aQa.CorrectionRowsAsync(fx, x.Org, entry));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CorrectionRequested, c.Wo));
    }

    [Fact] // F107 control (R5a unchanged): on an open order the same ask-fix stays a time_entry_correction and creates no work_order_correction_request
    public async Task WOM30_GivenOpenOrder_WhenAskForFix_ThenR5aTimeCorrectionUnchanged()
    {
        var x = await WoQa.SetupAsync(fx, "r6b-cr-open");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "cropen2", x.O.Org.SiteId);
        var wo = await R5aQa.InProgressAsync(fx, x, tec);
        var entry = await R5aQa.AddTimeOkAsync(tec.Client, wo, 2m);

        await WoQa.OkAsync(await R5aQa.AskFixAsync(tec.Client, wo, entry, "I entered 2 h, it was 1.5 h"), "ask for a fix (open)");

        Assert.Equal(1L, await R5aQa.CorrectionRowsAsync(fx, x.Org, entry));
        Assert.Equal(0L, await CorrectionRequestRowsAsync(fx, x.Org, wo));
    }
}
