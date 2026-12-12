using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6b, addenda on a sealed order (WOM-30 AC1-AC5, WOM-23 AC3, PEN-13 AC2, WOM-64 AC4 data; Closeout spec 6.3 SL2, 9.2 rules 1-4;
/// contract F105, F106, F110, F112). A Closed order refuses edits (409 wo_sealed offering an addendum) and takes dated addenda with a reason;
/// the old value is read from the record by the server; the frozen cost never changes; a photo after close is an addendum attachment
/// (the R5a files route still answers use_addendum); comments after close stay comments. Shapes: <see cref="R6bQa"/> H1-H4, H11, H12.
/// </summary>
public sealed class AddendumTests(TestDatabase fx)
{
    [Fact] // WOM-30-AC1 / F105 / H4: PATCH of a Closed order is 409 wo_sealed offering an addendum; the addendum (field, new value, reason) is stored dated with the old value READ FROM THE RECORD (a client oldValue is ignored), seq 1, and workorders.addendum.added is written once
    public async Task WOM30_AC1_GivenClosedOrder_WhenEditRefused_ThenAddendumStoredWithOldAndNew()
    {
        var c = await ClosedAsync(fx, "r6b-add-ac1");
        var x = c.X;
        var title = (string)(await WoQa.ViewAsync(x.Admin, c.Wo))["title"]!;
        var before = await R5bQa.OrderRowAsync(fx, x.Org, c.Wo);

        var refusal = await RefusedWithAsync(await WoQa.PatchAsync(x.Admin, c.Wo, new { title = "Edited after close", rowVersion = await R3bQa.RvAsync(x.Admin, c.Wo) }),
            HttpStatusCode.Conflict, SealedCode, "PATCH a closed order");
        Assert.Contains("addendum", JsonNode.Parse(refusal)?["offer"]?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        var a = await AddAddendumOkAsync(x.Admin, c.Wo, Addendum(reason: "Title named the wrong pump", targetKind: "field", targetId: c.Wo, fieldName: "title",
            newValue: "Replace seal on transfer pump 3", body: null, oldValue: "forged old value"));

        Assert.Equal(1, (int?)a["seq"]);
        Assert.Equal(title, (string?)a["oldValue"]);
        Assert.Equal("Replace seal on transfer pump 3", (string?)a["newValue"]);
        Assert.Equal("Title named the wrong pump", (string?)a["reason"]);
        Assert.NotNull(a["occurredAt"]);
        Assert.NotNull(a["recordedAt"]);
        var row = await AddendumRowAsync(fx, x.Org, WoQa.Id(a));
        Assert.Equal(title, (string?)row["old_value"]);
        Assert.Equal(before, await R5bQa.OrderRowAsync(fx, x.Org, c.Wo)); // the order row is never edited by an addendum
        Assert.Equal(1L, await AuditAsync(fx, x.Org, AddendumAdded, c.Wo));
    }

    [Fact] // SL2 / F105: seq is per order (1, 2, ...); GET lists them in seq order with who and why
    public async Task WOM30_GivenTwoAddenda_WhenListed_ThenSeqPerOrderAndInOrder()
    {
        var c = await ClosedAsync(fx, "r6b-add-seq");
        var other = await ClosedAsync(fx, "r6b-add-seq");
        await AddAddendumOkAsync(c.X.Admin, c.Wo, Addendum(reason: "First correction"));
        await AddAddendumOkAsync(c.X.Admin, c.Wo, Addendum(reason: "Second correction"));
        var otherFirst = await AddAddendumOkAsync(c.X.Admin, other.Wo, Addendum(reason: "Other order"));

        var list = await AddendaAsync(c.X.Admin, c.Wo);
        Assert.Equal([1, 2], list.Select(a => (int)a["seq"]!).ToArray());
        Assert.Equal(["First correction", "Second correction"], list.Select(a => (string)a["reason"]!).ToArray());
        Assert.All(list, a => Assert.False(string.IsNullOrEmpty((string?)a["createdByName"] ?? (string?)a["createdBy"])));
        Assert.Equal(1, (int?)otherFirst["seq"]);
    }

    [Fact] // WOM-30 / F105 negative floor: blank or whitespace reason 422 "reason"; an unknown target kind 422 "targetKind"; a field addendum without a field 422 "fieldName"; an open order 409; nothing stored
    public async Task WOM30_GivenInvalidAddenda_WhenSaved_Then422Or409AndNothingStored()
    {
        var c = await ClosedAsync(fx, "r6b-add-neg");
        var x = c.X;
        await WoQa.FieldErrorAsync(await AddAddendumAsync(x.Admin, c.Wo, Addendum(reason: null)), "reason", "no reason");
        await WoQa.FieldErrorAsync(await AddAddendumAsync(x.Admin, c.Wo, Addendum(reason: "   ")), "reason", "whitespace reason");
        await WoQa.FieldErrorAsync(await AddAddendumAsync(x.Admin, c.Wo, Addendum(targetKind: "signature")), "targetKind", "unknown target kind");
        await WoQa.FieldErrorAsync(await AddAddendumAsync(x.Admin, c.Wo, Addendum(targetKind: "field", targetId: c.Wo, fieldName: null, newValue: "x")), "fieldName", "field without a name");
        Assert.Equal(0L, await AddendumRowsAsync(fx, x.Org, c.Wo));

        var tec = await R3bQa.UserAsync(fx, x, "TEC", "addopen", x.O.Org.SiteId);
        var open = await R5aQa.InProgressAsync(fx, x, tec);
        Assert.Equal(HttpStatusCode.Conflict, (await AddAddendumAsync(x.Admin, open, Addendum())).StatusCode);
        Assert.Equal(0L, await AddendumRowsAsync(fx, x.Org, open));
    }

    [Fact] // F105 permission (spec SL2/12 overrules the entry's "edit"): a technician and an auditor (no work_orders.correct) get 403; a planner and a supervisor (correct) may; organization B gets 404
    public async Task WOM30_GivenRoles_WhenAddingAddendum_ThenCorrectHoldersOnlyAndOrgB404()
    {
        var c = await ClosedAsync(fx, "r6b-add-perm");
        var x = c.X;
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "addaud");
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "addpln");
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "addsup");
        var b = await WoQa.SetupAsync(fx, "r6b-add-perm-b");

        await WoQa.RefusedAsync(await AddAddendumAsync(c.Tec.Client, c.Wo, Addendum()), HttpStatusCode.Forbidden, null, "technician addendum");
        await WoQa.RefusedAsync(await AddAddendumAsync(aud.Client, c.Wo, Addendum()), HttpStatusCode.Forbidden, null, "auditor addendum");
        await WoQa.RefusedAsync(await AddAddendumAsync(b.Admin, c.Wo, Addendum()), HttpStatusCode.NotFound, null, "org B addendum");
        Assert.Equal(0L, await AddendumRowsAsync(fx, x.Org, c.Wo));

        await AddAddendumOkAsync(pln.Client, c.Wo, Addendum(reason: "Planner correction"));
        await AddAddendumOkAsync(sup.Client, c.Wo, Addendum(reason: "Supervisor correction"));
        Assert.Equal(2L, await AddendumRowsAsync(fx, x.Org, c.Wo));
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Base}/{c.Wo}/addenda")).StatusCode);
    }

    [Fact] // WOM-30-AC5 data (retry): the same client operation id stores one addendum and answers the same id
    public async Task WOM30_AC5_GivenRetry_WhenSameOperationId_ThenOneAddendum()
    {
        var c = await ClosedAsync(fx, "r6b-add-idem");
        var op = Op();
        var first = await R6aQa.OkOrCreatedAsync(await AddAddendumAsync(c.X.Admin, c.Wo, Addendum(), op), "first");
        var again = await R6aQa.OkOrCreatedAsync(await AddAddendumAsync(c.X.Admin, c.Wo, Addendum(), op), "replay");
        Assert.Equal(WoQa.Id(first), WoQa.Id(again));
        Assert.Equal(1L, await AddendumRowsAsync(fx, c.X.Org, c.Wo));
        Assert.Equal(1L, await AuditAsync(fx, c.X.Org, AddendumAdded, c.Wo));
    }

    [Fact] // WOM-30 time entry target / spec 9.2 / INV-14: an addendum on a time entry reads the entry's hours as the old value; the entry row and the frozen cost are unchanged; the cost impact note is stored, never applied
    public async Task WOM30_GivenTimeEntryAddendum_WhenSaved_ThenOldValueFromEntryAndFrozenCostUnchanged()
    {
        var c = await ClosedAsync(fx, "r6b-add-time", hours: 2m, tecRate: 40m);
        var x = c.X;
        var entry = R5aQa.Items(await R5aQa.TimeAsync(x.Admin, c.Wo)).Select(WoQa.Id).Single();
        var entryBefore = await R5aQa.EntryValuesAsync(fx, x.Org, entry);
        var costBefore = await R6aQa.CostAsync(x.Admin, c.Wo);

        var a = await AddAddendumOkAsync(x.Admin, c.Wo, Addendum(reason: "Technician entered 2 h, it was 1.5 h", targetKind: "time_entry", targetId: entry, fieldName: "hours",
            newValue: "1.5", body: null, costImpactNote: "Labour about 20.00 USD lower; frozen cost unchanged"));

        Assert.Equal(2m, decimal.Parse((string)a["oldValue"]!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(entryBefore, await R5aQa.EntryValuesAsync(fx, x.Org, entry));
        var costAfter = await R6aQa.CostAsync(x.Admin, c.Wo);
        Assert.Equal(R6aQa.Num(costBefore, "totalCost", "totalUsd"), R6aQa.Num(costAfter, "totalCost", "totalUsd"));
        Assert.Equal(80.00m, R6aQa.Num(costAfter, "laborCost", "laborUsd"));
        Assert.Equal("Labour about 20.00 USD lower; frozen cost unchanged", (string?)(await AddendumRowAsync(fx, x.Org, WoQa.Id(a)))["cost_impact_note"]);
    }

    [Fact] // WOM-23-AC3 / F106 / H3: a photo for a Closed order through the R5a files route is still 409 use_addendum (shared-surface regression); through the addendum route it is stored with addendum_id, the earlier attachments unchanged, the order row not edited
    public async Task WOM23_AC3_GivenClosedOrder_WhenPhotoAdded_ThenAddendumAttachmentOnly()
    {
        var x = await WoQa.SetupAsync(fx, "r6b-add-photo");
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "photo", x.O.Org.SiteId);
        var wo = await R6aQa.InProgressAsync(fx, x, tec, x.TypeRoutinePm, [await R6aQa.LowRiskAssetAsync(fx, x)]);
        await R5aQa.CreatedOrOkAsync(await R5aQa.AttachAsync(tec.Client, wo, Images.Jpeg(withExif: false), "before.jpg", "image/jpeg", "before"), "photo before close");
        await R6aQa.CompleteOkAsync(tec.Client, wo, await R6aQa.CloseoutBodyForAsync(tec.Client, wo));
        if (await fx.DbStatusAsync(x.Org, wo) != "closed") await WoQa.OkAsync(await R6aQa.CloseAsync(x.Admin, wo), "close");
        var attachmentsBefore = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT string_agg(to_jsonb(a)::text, '|' ORDER BY id) FROM app.work_order_attachment a WHERE work_order_id = @w", ("w", wo)));
        var orderBefore = await R5bQa.OrderRowAsync(fx, x.Org, wo);

        await WoQa.RefusedAsync(await R5aQa.AttachAsync(x.Admin, wo, Images.Jpeg(withExif: false), "late.jpg", "image/jpeg"), HttpStatusCode.Conflict, UseAddendumCode, "R5a files route on Closed");

        var a = await AddAddendumOkAsync(x.Admin, wo, Addendum(reason: "Photo of the fitted seal was missing at closeout", targetKind: "attachment", body: "After photo added"));
        var att = await R6aQa.OkOrCreatedAsync(await AttachToAddendumAsync(x.Admin, wo, WoQa.Id(a), Images.Jpeg(withExif: false), "after.jpg", "image/jpeg"), "addendum photo");

        Assert.Equal(WoQa.Id(a).ToString(), (string?)att["addendumId"]);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_attachment WHERE work_order_id = @w AND addendum_id = @a", ("w", wo), ("a", WoQa.Id(a))));
        Assert.Equal(attachmentsBefore, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT string_agg(to_jsonb(a)::text, '|' ORDER BY id) FROM app.work_order_attachment a WHERE work_order_id = @w AND addendum_id IS NULL", ("w", wo))));
        Assert.Equal(orderBefore, await R5bQa.OrderRowAsync(fx, x.Org, wo));
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, wo));
    }

    [Fact] // PEN-13-AC2 (F110: met by the work_order record type, regulated, closing status Closed): on a Closed order of a type marked regulated, a field edit is refused and a dated addendum with a reason is stored; records.recordtype.registered exists for work_order (R1b) - the closing_statuses catalog column is not built (finding, Gate 5)
    public async Task PEN13_AC2_GivenRegulatedClosedOrder_WhenFieldEdited_ThenRefusedAndDatedAddendumStored()
    {
        var x = await WoQa.SetupAsync(fx, "r6b-add-pen13");
        await SetRegulatedAsync(x, x.TypeProject, true);
        var c = await ClosedAsync(fx, "r6b-add-pen13", type: x.TypeProject);
        Assert.True((bool?)(await R6aQa.OrderRowAsync(fx, x.Org, c.Wo))["sealed_regulated"] ?? false);

        await WoQa.RefusedAsync(await WoQa.PatchAsync(x.Admin, c.Wo, new { description = "Edited after close", rowVersion = await R3bQa.RvAsync(x.Admin, c.Wo) }),
            HttpStatusCode.Conflict, SealedCode, "edit a regulated closed order");
        var a = await AddAddendumOkAsync(x.Admin, c.Wo, Addendum(reason: "Inspection note clarified", targetKind: "field", targetId: c.Wo, fieldName: "description",
            newValue: "Seal leaking at drive end; inspected under permit HW-0098", body: null));

        Assert.NotNull(a["occurredAt"]);
        Assert.Equal("Inspection note clarified", (string?)a["reason"]);
        Assert.Equal(1L, await AddendumRowsAsync(fx, x.Org, c.Wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, AddendumAdded, c.Wo));
        // the AC's "records.recordtype.registered at registration" half is R1b's RetentionRegistryTests.PEN13_AC2_GivenSeededCatalog_WhenRegistrationLogRead_*
    }

    [Fact] // WOM-30-AC3: the order history marks the addendum as an addendum (source, user, time, old and new), never as a field edit; the order view's history/audit shows the event
    public async Task WOM30_AC3_GivenAddendum_WhenHistoryRead_ThenMarkedAsAddendumWithOldAndNew()
    {
        var c = await ClosedAsync(fx, "r6b-add-hist");
        var x = c.X;
        const string OrderEvents = "SELECT count(*) FROM audit.audit_event WHERE entity_id = @w AND action <> 'workorders.addendum.added'";
        var orderEventsBefore = await fx.CountAsync(x.Org, OrderEvents, ("w", c.Wo));
        await AddAddendumOkAsync(x.Admin, c.Wo, Addendum(reason: "Wrong pump in the title", targetKind: "field", targetId: c.Wo, fieldName: "title",
            newValue: "Replace seal on transfer pump 3", body: null));

        var text = await AuditTextAsync(fx, x.Org, AddendumAdded, c.Wo);
        Assert.Contains("Replace seal on transfer pump 3", text, StringComparison.Ordinal);
        Assert.Contains("Wrong pump in the title", text, StringComparison.Ordinal);
        Assert.Equal(orderEventsBefore, await fx.CountAsync(x.Org, OrderEvents, ("w", c.Wo))); // no field-edit event: the change is recorded only as an addendum
        var listed = Assert.Single(await AddendaAsync(x.Admin, c.Wo));
        Assert.False(string.IsNullOrEmpty((string?)listed["createdByName"] ?? (string?)listed["createdBy"]));
        Assert.NotNull(listed["recordedAt"]);
        Assert.Equal("title", (string?)listed["fieldName"]);
    }

    [Fact] // WOM-64-AC4 data / spec 9.2 rule 3 (R5b shared-surface regression): after an addendum, a comment on the sealed order is still a comment (after_seal true), the addendum list is unchanged and the comment never appears among the addenda
    public async Task WOM64_AC4_GivenAddendumAndComment_WhenBothRead_ThenSeparateRecords()
    {
        var c = await ClosedAsync(fx, "r6b-add-cmt");
        var x = c.X;
        await AddAddendumOkAsync(x.Admin, c.Wo, Addendum(reason: "Wrong part number recorded"));
        var addendaBefore = (await AddendaAsync(x.Admin, c.Wo)).Length;

        var comment = await R5bQa.PostWoOkAsync(x.Admin, c.Wo, "Noticed a small drip after close; not part of the record");

        Assert.Equal("true", (await R5bQa.RowPartsAsync(fx, x.Org, comment))[4]);
        var addenda = await AddendaAsync(x.Admin, c.Wo);
        Assert.Equal(addendaBefore, addenda.Length);
        Assert.DoesNotContain(addenda, a => (string?)a["id"] == comment.ToString());
        Assert.Equal(1L, await AddendumRowsAsync(fx, x.Org, c.Wo));
    }
}
