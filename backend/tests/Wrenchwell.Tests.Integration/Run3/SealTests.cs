using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6a, the seal at close (Closeout spec 6.3 SL1, 9.2; contract F91, F102): a Closed order and its children reject changes at the
/// database (WW001) for the header and each child (closeout round, time entry, asset line, signature insert); work_order.sealed_regulated
/// is snapshotted at close from the closeout level or the type's regulated setting and the M041 freeze trigger reads the snapshot, so a
/// later type change never rewrites a closed order; workorders.workorder.sealed is audited once. Shapes: <see cref="R6aQa"/> H4, H7, H16.
/// </summary>
public sealed class SealTests(TestDatabase fx)
{
    private async Task<(WoQa.Ctx X, R3bQa.U Tec, Guid Wo)> ClosedAsync(string key, Guid? type = null)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await SignerAsync(fx, x, "TEC", "seal", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec, type ?? x.TypeRoutinePm, [await LowRiskAssetAsync(fx, x)]);
        await R5aQa.AddTimeOkAsync(tec.Client, wo, 1m);
        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found", whatWasDone: null));
        if (await WoQa.DbStatusAsync(fx, x.Org, wo) != "closed") await WoQa.OkAsync(await CloseAsync(x.Admin, wo), "close");
        Assert.Equal("closed", await WoQa.DbStatusAsync(fx, x.Org, wo));
        return (x, tec, wo);
    }

    [Fact] // spec 9.2(1) / SL1: after Closed the header and every child row refuse change at the database (WW001); the closeout round itself is sealed; a new signature on the round is refused
    public async Task WOM30_GivenClosedOrder_WhenHeaderOrChildrenChangedInDatabase_ThenWW001()
    {
        var (x, _, wo) = await ClosedAsync("r6a-seal-db");
        string[] statements =
        [
            "UPDATE app.work_order SET title = 'Edited after close', row_version = row_version + 1 WHERE id = @w",
            "UPDATE app.work_order_closeout SET what_was_done = 'Edited after close', row_version = row_version + 1 WHERE work_order_id = @w",
            "UPDATE app.time_entry SET note = 'Edited after close', row_version = row_version + 1 WHERE work_order_id = @w",
            "UPDATE app.work_order_asset SET notes = 'Edited after close', row_version = row_version + 1 WHERE work_order_id = @w",
            """
            INSERT INTO app.signature (org_id, id, work_order_id, subject_type, subject_id, signer_user_id, signer_name, signer_role, meaning_id, meaning_label, level, auth_method,
                device_class, signed_at, occurred_at, record_hash, state, created_by, updated_by)
            SELECT c.org_id, uuidv7(), c.work_order_id, 'work_order_closeout', c.id, c.completed_by, 'Late signer', 'verifier', uuidv7(), 'Verified', 'simple', 'session',
                'personal', now(), now(), decode(repeat('00', 32), 'hex'), 'signed', c.completed_by, c.completed_by
            FROM app.work_order_closeout c WHERE c.work_order_id = @w
            """,
        ];
        foreach (var sql in statements)
        {
            var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, sql, ("w", wo)));
            Assert.True(ex.SqlState == "WW001", $"{sql.Split('\n')[0]}: expected WW001, got {ex.SqlState} {ex.MessageText}");
        }

        var del = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "DELETE FROM app.work_order_closeout WHERE work_order_id = @w", ("w", wo)));
        Assert.False(string.IsNullOrEmpty(del.SqlState)); // no delete (reject-delete trigger or grant)
    }

    [Fact] // SL1 / F102: the seal is audited once (workorders.workorder.sealed) and the API refuses edits of the closed order (PATCH 409 wo_sealed; a second closeout 409)
    public async Task WOM30_GivenClosedOrder_WhenEditedThroughApi_ThenRefusedAndSealedAuditedOnce()
    {
        var (x, tec, wo) = await ClosedAsync("r6a-seal-api");

        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoSealed, wo));
        await WoQa.RefusedAsync(await WoQa.PatchAsync(x.Admin, wo, new { title = "Edited after close", rowVersion = await R3bQa.RvAsync(x.Admin, wo) }), HttpStatusCode.Conflict, SealedCode, "PATCH a closed order");
        var again = await CompleteAsync(tec.Client, wo, Closeout("nothing_found", whatWasDone: null));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(1L, await CloseoutRowsAsync(fx, x.Org, wo));
    }

    [Fact] // F91: sealed_regulated is written at close: true for a type marked regulated, false for a plain one
    public async Task WOM30_GivenRegulatedAndPlainTypes_WhenClosed_ThenSealedRegulatedSnapshot()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-seal-snap");
        await SetRegulatedAsync(x, x.TypeProject, true);
        var (_, _, plain) = await ClosedAsync("r6a-seal-snap");
        var (_, _, regulated) = await ClosedAsync("r6a-seal-snap", x.TypeProject);

        Assert.False((bool?)(await OrderRowAsync(fx, x.Org, plain))["sealed_regulated"] ?? true);
        Assert.True((bool?)(await OrderRowAsync(fx, x.Org, regulated))["sealed_regulated"] ?? false);
    }

    [Fact] // F91 / spec 6.2 "settings never rewrite closed orders": after the type is switched to regulated, the order closed as plain still admits the reopen-shaped update (rolled back) and an order closed as regulated still refuses it; the freeze trigger reads the snapshot, not the live type
    public async Task WOM30_GivenTypeFlagChangedAfterClose_WhenReopenShapedUpdate_ThenSnapshotGoverns()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-seal-live");
        var (_, _, plain) = await ClosedAsync("r6a-seal-live", x.TypeProject);
        await SetRegulatedAsync(x, x.TypeProject, true);
        var (_, _, regulated) = await ClosedAsync("r6a-seal-live", x.TypeProject);
        await SetRegulatedAsync(x, x.TypeProject, false);
        const string Reopen = "UPDATE app.work_order SET status = 'in_progress', reopen_count = reopen_count + 1, row_version = row_version + 1 WHERE id = @w";

        Assert.Equal(1, await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, Reopen, ("w", plain)))); // rolled back: AsAppAsync without commit
        var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, Reopen, ("w", regulated)));
        Assert.Equal("WW001", ex.SqlState);
        Assert.Equal("closed", await WoQa.DbStatusAsync(fx, x.Org, plain));
    }

    private static async Task SetRegulatedAsync(WoQa.Ctx x, Guid type, bool regulated)
    {
        var t = (await WoQa.TypesAsync(x.Admin)).Single(v => Guid.Parse((string)v["valueId"]!) == type);
        var body = new
        {
            label = (string?)t["label"],
            closeoutLevel = (string?)t["closeoutLevel"],
            verificationRequired = (bool)t["verificationRequired"]!,
            approvalRequired = (bool)t["approvalRequired"]!,
            plannedDefault = (bool)t["plannedDefault"]!,
            regulated,
            active = (bool)t["active"]!,
            rowVersion = (int)t["rowVersion"]!,
        };
        await WoQa.OkAsync(await x.Admin.PutAsync($"{WoQa.Base}/settings/types/{type}", body), "PUT type regulated");
    }
}
