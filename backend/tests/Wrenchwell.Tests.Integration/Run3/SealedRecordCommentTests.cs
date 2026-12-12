using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;

using static Wrenchwell.Tests.Integration.Run3.R5bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R5b, comments on sealed (closed) work orders (WOM-64 AC1-AC3; Comments spec 5 C7, 8; contract F80). The freeze applies to
/// every closed order: a comment is a separate row with after_seal true that never touches the order row, its row_version, its
/// signatures or the audit chain; edit is refused after seal (409 comment_sealed_edit); hide stays available to comments.administer.
/// Closing an order arrives in R6: the order is closed here with a test setup statement (status closed, last_closed_at,
/// row_version + 1; R5bQa H11), BEFORE the before-snapshot is taken. AC4 (addendum vs comment labels) needs addenda (R6, WOM-30);
/// AC5 (phone, failing connection) is in the E2E and frontend unit specs. Helper assumptions: R5bQa H1-H12, R4bQa D1-D13.
/// </summary>
public sealed class SealedRecordCommentTests(TestDatabase fx)
{
    private const string SignStep = "Technician sign-off";

    /// <summary>An order with one signed signature step, then closed in the database (H11).</summary>
    private async Task<(WoQa.Ctx X, R4bQa.Person Tec, Guid Wo)> SealedAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        await R4bQa.SignatureRulesAsync(fx, x);
        var tec = await R4bQa.PersonAsync(fx, x, "TEC", "sealtec", false, x.O.Org.SiteId);
        var (template, _) = await R4bQa.TemplateAsync(x, "Sealed " + key, [R4aQa.Step("signature", SignStep, meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, template, tec.Id);
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start by the assignee");
        await R4bQa.SignedAsync(await R4bQa.SignStepAsync(tec.Client, await R4aQa.StepIdAsync(x.Admin, wo, SignStep)), "sign the step");
        await CloseInDbAsync(fx, x.Org, wo);
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, wo));
        return (x, tec, wo);
    }

    [Fact] // WOM-64-AC1 / AC2: a permitted user comments on a Closed order: 201, after_seal true (row and view), one comments.comment.posted with after_seal; the order row (incl. row_version), its signatures and the audit chain verification are unchanged
    public async Task WOM64_AC1_AC2_GivenClosedOrder_WhenCommentAdded_ThenAfterSealAndRecordUntouched()
    {
        var (x, tec, wo) = await SealedAsync("r5b-seal-ac1");
        var orderBefore = await OrderRowAsync(fx, x.Org, wo);
        var signaturesBefore = await SignaturesAsync(fx, x.Org, wo);
        Assert.False(string.IsNullOrEmpty(signaturesBefore), "the sealed order carries a signature");
        Assert.Equal("intact", await ChainAsync(fx, x.Org));

        var json = await CreatedAsync(await PostWoAsync(tec.Client, wo, "Noticed a small drip after close; not part of the record"), "comment after close");
        var id = WoQa.Id(json);

        Assert.True((bool?)json["afterSeal"] ?? false, "the view marks the comment after close");
        Assert.Equal("true", (await RowPartsAsync(fx, x.Org, id))[4]);
        Assert.Equal(orderBefore, await OrderRowAsync(fx, x.Org, wo));
        Assert.Equal(signaturesBefore, await SignaturesAsync(fx, x.Org, wo));
        Assert.Equal("intact", await ChainAsync(fx, x.Org));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Posted, id));
        Assert.Contains("after_seal", await AuditTextAsync(fx, x.Org, Posted, id), StringComparison.Ordinal);
        var shown = Find(await WoThreadOkAsync(x.Admin, wo), id)!;
        Assert.True((bool?)shown["afterSeal"] ?? false, "the thread marks it after close");
        Assert.NotNull(shown["postedAt"]);
    }

    [Fact] // WOM-64-AC3 / C2 guard: the author's edit of an after-seal comment is 409 comment_sealed_edit (inside the window); a user without comments.create and an Auditor cannot add (403); organization B gets 404; no row changes; the administrator can still hide it with a reason and the order row stays identical
    public async Task WOM64_AC3_GivenSealedOrder_WhenEditingOrAddingWithoutRight_ThenRefusedAndOrderUnchanged()
    {
        var (x, tec, wo) = await SealedAsync("r5b-seal-ac3");
        var b = await WoQa.SetupAsync(fx, "r5b-seal-ac3-b");
        var viewer = await R3bQa.RoleUserAsync(fx, x, "sealview", "work_orders.view", "comments.view", "comments.view_internal");
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "sealaud");
        var id = await PostWoOkAsync(tec.Client, wo, "After close: guard rattles");
        var orderBefore = await OrderRowAsync(fx, x.Org, wo);

        await WoQa.RefusedAsync(await EditAsync(fx, x.Org, tec.Client, id, "Rewritten after close"), HttpStatusCode.Conflict, SealedEdit, "edit after seal");
        await WoQa.RefusedAsync(await PostWoAsync(viewer.Client, wo, "No create right"), HttpStatusCode.Forbidden, null, "post without comments.create");
        await WoQa.RefusedAsync(await PostWoAsync(aud.Client, wo, "Auditor note"), HttpStatusCode.Forbidden, null, "auditor post");
        Assert.Equal(HttpStatusCode.NotFound, (await ThreadAsync(b.Admin, "work_order", wo)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostWoAsync(b.Admin, wo, "B note")).StatusCode);

        Assert.Equal("After close: guard rattles", (await RowPartsAsync(fx, x.Org, id))[0]);
        Assert.Equal(1L, await RowsOnAsync(fx, x.Org, wo));
        Assert.Equal(0L, await RevisionRowsAsync(fx, x.Org, id));

        await WoQa.OkAsync(await HideAsync(fx, x.Org, x.Admin, id, "Belongs in an addendum"), "administrator hides after seal");
        Assert.Equal("hidden", (await RowPartsAsync(fx, x.Org, id))[1]);
        Assert.Equal(orderBefore, await OrderRowAsync(fx, x.Org, wo));
        Assert.Equal("intact", await ChainAsync(fx, x.Org));
    }

    [Fact] // spec 8 item 1 / F80: an order closed without signatures (any closed order, regulated or not) still marks a new comment after_seal and leaves the order row version as it was
    public async Task WOM64_F80_GivenClosedUnsignedOrder_WhenCommented_ThenAfterSealAndRowVersionKept()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-seal-plain");
        var wo = await OrderAsync(fx, x, "Plain order closed without signatures");
        await CloseInDbAsync(fx, x.Org, wo);
        var rv = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.work_order WHERE id = @w", ("w", wo)));

        var id = await PostWoOkAsync(x.Admin, wo, "Comment on a closed order");

        Assert.Equal("true", (await RowPartsAsync(fx, x.Org, id))[4]);
        Assert.Equal(rv, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.work_order WHERE id = @w", ("w", wo))));
        var open = await OrderAsync(fx, x, "Open order");
        var openComment = await PostWoOkAsync(x.Admin, open, "Comment on an open order");
        Assert.Equal("false", (await RowPartsAsync(fx, x.Org, openComment))[4]); // control: not sealed, not after_seal
    }
}
