using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-16 (Run 15 final review C9; ruling RS-R16-16; spec R4 4 and 6): the delegate signing refusal row of the permission filter
/// (Pipeline.PermissionFilter.DelegateSigningRefusalAsync) follows the signing area AND the route kind, through ONE mapping
/// SigningRefusalEvents.For(area, routeKind): work_orders on a work-order route = workorders.signature.refused; work_orders on a record-slot
/// route (the permit slot sign route POST /permits/{id}/slots/{n}/sign, PermitsDocumentsHoldsR5Endpoints.cs:68, which declares
/// SigningRouteKind.RecordSlot metadata) and pack_records = records.signature.refused; healthcare = healthcare.impairment.sign_refused; any other
/// sign verb (refrigerant, future) = records.signature.refused. Grounding correction SA-R16-13: no route requires healthcare.sign or
/// refrigerant.sign today (the impairment remote sign uses VerifyRemote), so AC3 (healthcare) is proven on the pure mapping in
/// Wrenchwell.Tests.Unit/Run16/Run16R4SigningRefusalEventsTests.cs and is not reachable through a route here. The refusal happens in the
/// permission filter BEFORE the handler, so the permit's own state never decides the row. The world is the Run 15 R2 delegation world (REC-19):
/// Marcus (the delegator, "Dina Frost" in the entry) holds work_orders.approve and work_orders.view; Dana ("Wes Hart") holds pack_records.view
/// only and is his active delegate for pack_records and work_orders at South. Red first: AC1 and the AC4 fault case fail today (the permit slot
/// row is workorders.signature.refused); AC2 and the AC4 isolation case are pins. Fixed dates (2027-01-18, R3Sig.Day16).
/// </summary>
public sealed class Run16RoundR4DelegateRefusalEventTests(TestDatabase fx)
{
    private sealed record W(R9Calc.Ctx X, R2Pack.Person Marcus, R2Pack.Person Dana, Guid Permit);

    /// <summary>The REC-19 delegation world plus a pending asset permit with one issuer slot at South (created at 2027-01-18 08:00).</summary>
    private async Task<W> WorldAsync(string key, bool delegate_ = true)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(8);
        var marcus = await SignerAsync(fx, x, "Marcus", "view", "create", "edit", "sign", "approve", "work_orders.approve", "work_orders.view");
        var dana = await SignerAsync(fx, x, "Dana", "view");
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work " + Hex(4));
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480, [R5.Slot(1, "issued", "issuer")]));
        var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-" + Hex(4), "PUMP");
        var permit = R9Calc.Id(await R9Calc.OkAsync(await R5.SubjectPermitAsync(x.AdminA, v, "asset", pump, "HW-" + Hex(4)), "a pending permit with a slot to sign"));
        if (delegate_) await DelegateAsync(marcus.Client, dana.Id, x.South, "pack_records", "work_orders");
        Now = Day16(9);
        return new W(x, marcus, dana, permit);
    }

    private Task<HttpResponseMessage> PermitSignAsync(R2Pack.Person p, Guid permit, int slot = 1) =>
        R9Calc.OpPostAsync(p.Client, $"{R5.Permits}/{permit}/slots/{slot}/sign",
            new { password = fx.Password, secondFactorCode = "000000", credential = fx.Password, secondFactor = "000000", rowVersion = 1 });

    private Task<HttpResponseMessage> WorkOrderSignAsync(R2Pack.Person p) =>
        R9Calc.OpPostAsync(p.Client, "/api/v1/signatures", new { subjectType = "work_order_step", subjectId = Guid.CreateVersion7(), meaning = "Completed", credential = fx.Password });

    /// <summary>Delegate refusal rows of <paramref name="action"/> carrying the signer's id and the delegate code.</summary>
    private async Task<long> DelegateRowsAsync(Guid org, string action, Guid signer) =>
        await fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value::text LIKE '%' || @c || '%' AND new_value::text LIKE '%' || @s || '%'
            """, ("a", action), ("c", DelegateNotAllowed), ("s", signer.ToString()));

    [Fact] // FX16-16-AC1 (red first: the row is workorders.signature.refused today): Dana (delegate for work_orders) calls the permit slot sign route: 403 signature_delegate_not_allowed, exactly one records.signature.refused row naming her, no workorders.signature.refused row, then the pipeline's security.access_denied row; the slot stays unsigned
    public async Task FX16_16_AC1_GivenDelegateOnPermitSlotRoute_WhenSigning_ThenRecordsEventOnly()
    {
        var w = await WorldAsync("r16-r4-dr1");
        var denied = await RowsAsync(fx, w.X.Org, AccessDenied);
        await R9Calc.RefusedAsync(await PermitSignAsync(w.Dana, w.Permit), 403, DelegateNotAllowed, null, "a delegate signs a permit slot");
        Assert.Equal(1L, await DelegateRowsAsync(w.X.Org, Refused, w.Dana.Id));
        Assert.Equal(0L, await DelegateRowsAsync(w.X.Org, WoRefused, w.Dana.Id));
        Assert.True(await RowsAsync(fx, w.X.Org, AccessDenied) > denied, "the pipeline's security.access_denied row as before");
        Assert.Equal(0L, await R5.PermitSignaturesAsync(fx, w.X.Org, w.Permit));
    }

    [Fact] // FX16-16-AC1 (payload unchanged): the records.signature.refused row of the permit slot carries the code, the permission work_orders.sign, the signer, actor kind and the route
    public async Task FX16_16_AC1_GivenDelegateOnPermitSlotRoute_WhenRefused_ThenPayloadUnchanged()
    {
        var w = await WorldAsync("r16-r4-dr1p");
        await R9Calc.RefusedAsync(await PermitSignAsync(w.Dana, w.Permit), 403, DelegateNotAllowed, null, "a delegate signs a permit slot");
        var rows = await fx.AsAppAsync(w.X.Org, c => Sql.RowsAsync(c, "SELECT new_value::text FROM audit.audit_event WHERE action = @a", ("a", Refused)));
        var row = Assert.Single(rows, r => r.Contains(w.Dana.Id.ToString(), StringComparison.Ordinal));
        Assert.Contains("work_orders.sign", row, StringComparison.Ordinal);
        Assert.Contains(DelegateNotAllowed, row, StringComparison.Ordinal);
        Assert.Contains("permits", row, StringComparison.Ordinal);
    }

    [Fact] // FX16-16-AC2 (control, pin): the same delegate on the work-order signature route (POST /signatures, work_orders.sign): 403 as before, one workorders.signature.refused row, no records.signature.refused row
    public async Task FX16_16_AC2_GivenDelegateOnWorkOrderRoute_WhenSigning_ThenWorkOrderEventKept()
    {
        var w = await WorldAsync("r16-r4-dr2");
        await R9Calc.RefusedAsync(await WorkOrderSignAsync(w.Dana), 403, DelegateNotAllowed, null, "a delegate signs a work order step");
        Assert.Equal(1L, await DelegateRowsAsync(w.X.Org, WoRefused, w.Dana.Id));
        Assert.Equal(0L, await DelegateRowsAsync(w.X.Org, Refused, w.Dana.Id));
    }

    [Fact] // FX16-16-AC2 (no delegation, pin): a person refused work_orders.sign who is NOT a delegate gets the plain 403 and no signing refusal row of either family on either route
    public async Task FX16_16_AC2_GivenNoDelegation_WhenRefused_ThenNoSigningRefusalRow()
    {
        var w = await WorldAsync("r16-r4-dr2n", delegate_: false);
        var permit = await PermitSignAsync(w.Dana, w.Permit);
        Assert.Equal(HttpStatusCode.Forbidden, permit.StatusCode);
        Assert.DoesNotContain(DelegateNotAllowed, await permit.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await WorkOrderSignAsync(w.Dana)).StatusCode);
        Assert.Equal(0L, await DelegateRowsAsync(w.X.Org, Refused, w.Dana.Id));
        Assert.Equal(0L, await DelegateRowsAsync(w.X.Org, WoRefused, w.Dana.Id));
    }

    [Fact] // FX16-16-AC4 (hard stop, F1620; red first: today the permit slot row is the work-order event, so blocking records.signature.refused changes nothing and the answer is a clean 403): with records.signature.refused unwritable in Alpha the delegate's permit slot call is a 500, not a 403; with the audit working it is the 403 with its row
    public async Task FX16_16_AC4_GivenRecordsRefusalUnwritable_WhenDelegateSignsPermitSlot_Then500()
    {
        var w = await WorldAsync("r16-r4-dr4f");
        var failed = await R9Calc.WithAuditRefusedAsync(fx, w.X.Org, Refused, () => PermitSignAsync(w.Dana, w.Permit));
        Assert.True(failed.StatusCode == HttpStatusCode.InternalServerError,
            $"an unwritable refusal row is a server error, never a clean refusal: {(int)failed.StatusCode} {await failed.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await R5.PermitSignaturesAsync(fx, w.X.Org, w.Permit));
        await R9Calc.RefusedAsync(await PermitSignAsync(w.Dana, w.Permit), 403, DelegateNotAllowed, null, "control: the audit working");
        Assert.Equal(1L, await DelegateRowsAsync(w.X.Org, Refused, w.Dana.Id));
    }

    [Fact] // FX16-16-AC4 (hard stop on the work-order route, pin): with workorders.signature.refused unwritable the delegate's work-order call is a 500
    public async Task FX16_16_AC4_GivenWorkOrderRefusalUnwritable_WhenDelegateSignsWorkOrder_Then500()
    {
        var w = await WorldAsync("r16-r4-dr4w");
        var failed = await R9Calc.WithAuditRefusedAsync(fx, w.X.Org, WoRefused, () => WorkOrderSignAsync(w.Dana));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
    }

    [Fact] // FX16-16-AC4 (isolation with a control, pin): Bravo's delegate (a Bravo delegation) posts to Alpha's permit id: 403 or 404, never signed, no signing refusal row in Alpha (Bravo's own row stays in Bravo); control: Alpha's delegate still gets the Alpha row
    public async Task FX16_16_AC4_GivenBravoDelegate_WhenSigningAlphaPermit_ThenNoAlphaRow()
    {
        var a = await WorldAsync("r16-r4-dr4a", delegate_: false);
        var b = await WorldAsync("r16-r4-dr4b");
        var alphaRefused = await RowsAsync(fx, a.X.Org, Refused);
        var alphaWoRefused = await RowsAsync(fx, a.X.Org, WoRefused);
        var res = await PermitSignAsync(b.Dana, a.Permit);
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"Bravo's delegate on Alpha's permit: {(int)res.StatusCode}");
        Assert.Equal(alphaRefused, await RowsAsync(fx, a.X.Org, Refused));
        Assert.Equal(alphaWoRefused, await RowsAsync(fx, a.X.Org, WoRefused));
        Assert.Equal(0L, await DelegateRowsAsync(a.X.Org, Refused, b.Dana.Id));
        Assert.Equal(0L, await R5.PermitSignaturesAsync(fx, a.X.Org, a.Permit));
    }
}
