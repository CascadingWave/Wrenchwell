using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R4bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R4b, the safety panel (WOM-26; Checklists spec 8 "Safety panel"; D8; contract F61, F65). The panel is the order's
/// work_order_safety_item snapshot (R4a copy at creation) plus planner edits before start; the lockout/tagout reference is pinned to a
/// document revision (never "latest"); the technician's acknowledgement is append-only with a snapshot of what was acknowledged.
/// Routes and reads: <see cref="R4bQa"/> D6, D7, D13. Asset class default safety items: no class default list exists in the build
/// (contract F65 "if not, state it") - not tested.
/// </summary>
public sealed class SafetyPanelTests(TestDatabase fx)
{
    /// <summary>An order (Approved, assigned to a technician) whose template carries a hazard, PPE text and a lockout item pinned to revision 1 of a document on the asset.</summary>
    private async Task<(WoQa.Ctx X, R3bQa.U Tec, Guid Wo, JsonObject Doc, Guid Rev1)> PanelOrderAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "tom", x.O.Org.SiteId);
        var doc = await R5Records.AddDocumentAsync(x.Admin, x.PlainAsset, await R5Records.CategoryAsync(fx, x.Org), R4aQa.Unique("LOTO-PMP-02"));
        var rev1 = WoQa.Id(doc["revisions"]![0]!.AsObject());
        var (t, _) = await TemplateAsync(x, "Seal job " + key, [R4aQa.Step("check", "Seal seated")],
        [
            R4aQa.Safety("hazard", "Stored pressure, hot surface"),
            R4aQa.Safety("ppe", "Gloves, face shield, safety boots"),
            R4aQa.Safety("loto", "Lockout LOTO-PMP-02", revision: rev1),
        ]);
        var wo = await AssignedOrderAsync(fx, x, t, tec.Id);
        return (x, tec, wo, doc, rev1);
    }

    /// <summary>A second revision of the document (the creation answer's row version is still current).</summary>
    private static Task ReviseDocAsync(ApiClient admin, JsonObject doc) => R5Records.ReviseAsync(admin, WoQa.Id(doc), WoQa.Rv(doc), "rev 2", "Isolation points changed");

    private static JsonObject Loto(JsonObject view) => SafetyItems(view).Single(i => (string?)i["kind"] == "loto");

    // ============================================================================ AC1 pinned revision

    [Fact] // WOM-26-AC1: the lockout reference stays pinned to the revision the template chose even when a newer revision exists before the order is opened
    public async Task WOM26_AC1_GivenLotoPinnedToRevision1AndRevision2Exists_WhenTechnicianOpensOrder_ThenRevision1Shown()
    {
        var (x, tec, wo, doc, rev1) = await PanelOrderAsync("r4b-safe-pin");
        await ReviseDocAsync(x.Admin, doc);

        var view = await WoQa.ViewAsync(tec.Client, wo);
        var items = SafetyItems(view);
        Assert.Equal(3, items.Length);
        Assert.Contains(items, i => (string?)i["kind"] == "hazard" && (string?)i["text"] == "Stored pressure, hot surface");
        Assert.Equal(rev1.ToString(), (string?)Loto(view)["documentRevisionId"]);
        Assert.False((bool?)Safety(view)["acknowledged"] ?? false);
    }

    // ============================================================================ AC2 acknowledgement logged

    [Fact] // WOM-26-AC2: the technician's acknowledgement stores who, when and a snapshot with the pinned revision; workorders.safety.acknowledged once; the view shows it acknowledged by them
    public async Task WOM26_AC2_GivenTechnician_WhenAcknowledgingPanel_ThenWhoWhenRevisionStoredAndEvent()
    {
        var (x, tec, wo, _, rev1) = await PanelOrderAsync("r4b-safe-ack");

        await AckOkAsync(tec.Client, wo);

        Assert.Equal(1L, await AcksAsync(fx, x.Org, wo));
        var row = await AckRowAsync(fx, x.Org, wo);
        Assert.StartsWith(tec.Id + "|", row, StringComparison.Ordinal);
        Assert.Contains(rev1.ToString(), row, StringComparison.Ordinal); // the snapshot keeps the revision acknowledged
        Assert.Contains("Stored pressure, hot surface", row, StringComparison.Ordinal);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Acknowledged, wo));
        var safety = Safety(await WoQa.ViewAsync(x.Admin, wo));
        Assert.True((bool?)safety["acknowledged"]);
        Assert.Contains(tec.Name, safety["acknowledgedBy"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // WOM-26-AC5: a lost acknowledgement response retried with the same client operation id leaves exactly one acknowledgement
    public async Task WOM26_AC5_GivenSameOperationIdTwice_WhenAcknowledging_ThenExactlyOne()
    {
        var (x, tec, wo, _, _) = await PanelOrderAsync("r4b-safe-replay");
        var op = Guid.CreateVersion7().ToString();
        await AckOkAsync(tec.Client, wo, op);
        await AckOkAsync(tec.Client, wo, op);
        Assert.Equal(1L, await AcksAsync(fx, x.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Acknowledged, wo));
    }

    // ============================================================================ AC3 cannot be removed

    [Fact] // WOM-26-AC3 / spec 11 "removal of a safety acknowledgement is refused (addendum only)": no API changes or removes it, the database refuses an update or delete, organization B gets 404; the acknowledgement is unchanged
    public async Task WOM26_AC3_GivenStoredAcknowledgement_WhenPlannerEditsOrRemovesOrOrgBReads_ThenRefusedAndUnchanged()
    {
        var (x, tec, wo, _, _) = await PanelOrderAsync("r4b-safe-immutable");
        var b = await WoQa.SetupAsync(fx, "r4b-safe-immutable-b");
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "pam");
        await AckOkAsync(tec.Client, wo);
        var before = await AckRowAsync(fx, x.Org, wo);

        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Delete, HttpMethod.Patch })
        {
            var res = await pln.Client.SendAsync(method, $"{Base}/{wo}/safety-ack", method == HttpMethod.Delete ? null : new { occurredAt = DateTimeOffset.UtcNow });
            Assert.False(res.IsSuccessStatusCode, $"{method} safety-ack: expected a refusal, got {(int)res.StatusCode}");
            if (res.StatusCode == HttpStatusCode.Conflict) Assert.Contains("addendum", (await TextAsync(res)).ToLowerInvariant(), StringComparison.Ordinal);
        }

        await fx.AsAppAsync(x.Org, async c => await Sql.RaisesAsync(c, "UPDATE app.work_order_safety_ack SET snapshot = '{}'::jsonb WHERE work_order_id = @w", ("w", wo)));
        await fx.AsAppAsync(x.Org, async c => await Sql.RaisesAsync(c, "DELETE FROM app.work_order_safety_ack WHERE work_order_id = @w", ("w", wo)));

        await WoQa.RefusedAsync(await WoQa.GetAsync(b.Admin, wo), HttpStatusCode.NotFound, null, "organization B reads the order and its panel");
        await WoQa.RefusedAsync(await AckAsync(b.Admin, wo), HttpStatusCode.NotFound, null, "organization B acknowledges");
        Assert.Equal(before, await AckRowAsync(fx, x.Org, wo));
        Assert.Equal(1L, await AcksAsync(fx, x.Org, wo));
    }

    // ============================================================================ AC4 revision superseded mid-job

    [Fact] // WOM-26-AC4: a procedure revised while the job is In progress shows "a newer revision exists" and the record keeps the revision acknowledged
    public async Task WOM26_AC4_GivenProcedureRevisedWhileInProgress_WhenTechnicianReopens_ThenNewerRevisionFlagAndAcknowledgedRevisionKept()
    {
        var (x, tec, wo, doc, rev1) = await PanelOrderAsync("r4b-safe-newer");
        await AckOkAsync(tec.Client, wo);
        await WoQa.OkAsync(await StartAsync(tec.Client, wo), "start");

        await ReviseDocAsync(x.Admin, doc);

        var loto = Loto(await WoQa.ViewAsync(tec.Client, wo));
        Assert.Equal(rev1.ToString(), (string?)loto["documentRevisionId"]);
        Assert.True((bool?)loto["newerRevisionExists"], $"the newer revision is flagged: {loto.ToJsonString()}");
        Assert.Contains(rev1.ToString(), await AckRowAsync(fx, x.Org, wo), StringComparison.Ordinal);
    }

    // ============================================================================ planner edits before start (spec 8; F65)

    [Fact] // spec 8 / F65: the planner edits the panel before start (audited workorders.workorder.safety_panel_edited); a technician cannot edit it (403); after start the panel is refused (409)
    public async Task WOM26_GivenPlannerBeforeStart_WhenEditingPanel_ThenSavedAndAuditedAndRefusedAfterStart()
    {
        var (x, tec, wo, _, rev1) = await PanelOrderAsync("r4b-safe-edit");
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "pete");
        object[] items =
        [
            R4aQa.Safety("hazard", "Stored pressure, hot surface"), R4aQa.Safety("hazard", "Pinch point at coupling"),
            R4aQa.Safety("ppe", "Gloves, face shield, safety boots"), R4aQa.Safety("loto", "Lockout LOTO-PMP-02", revision: rev1),
        ];

        await WoQa.RefusedAsync(await PutSafetyItemsAsync(tec.Client, wo, items), HttpStatusCode.Forbidden, null, "technician edits the panel");
        await WoQa.OkAsync(await PutSafetyItemsAsync(pln.Client, wo, items), "planner edits the panel");
        Assert.Contains(SafetyItems(await WoQa.ViewAsync(tec.Client, wo)), i => (string?)i["text"] == "Pinch point at coupling");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, PanelEdited, wo));

        // a lockout item without a pinned revision is refused (pinned, never "latest")
        await WoQa.RefusedAsync(await PutSafetyItemsAsync(pln.Client, wo, [R4aQa.Safety("loto", "Lockout without a revision")]), (HttpStatusCode)422, null, "loto without a revision");

        await AckOkAsync(tec.Client, wo);
        await WoQa.OkAsync(await StartAsync(tec.Client, wo), "start");
        await WoQa.RefusedAsync(await PutSafetyItemsAsync(pln.Client, wo, items), HttpStatusCode.Conflict, null, "panel edit after start");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, PanelEdited, wo));
    }
}
