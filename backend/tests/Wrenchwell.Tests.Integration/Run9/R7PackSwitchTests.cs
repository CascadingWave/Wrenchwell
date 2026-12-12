using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R7 PEN-52 (pack switch-off blocked by open permits, open regulated clocks, pending signatures and open holds; D23 RS, SAF-52a to d) and
/// AM-09-AC1 (the amendment is true in the product), red first. Contract: R7Support.cs T1, T7. The "Safety fixture pack" is test_pack (on from
/// 2027-01-04; its catalog name "Test pack (QA fixture)" is the message's pack name); "Plant 1" is x.South, "Plant 2" x.Main; AC4's administrator
/// limited to "Plant 1" is x.OutOfSite (Main only) with the hidden "Plant 3" holds at x.South. Items are put "under the pack" as the superuser
/// (set-up: pack seed content stamps them in production). AM-09-AC2 (the documents) is in the structural Run9RoundR7Tests. Synthetic data only.
/// </summary>
public sealed class R7PackSwitchTests(TestDatabase fx)
{
    private const string Pack = R2Pack.PackCode;
    private const string PackName = "Test pack (QA fixture)";

    private sealed record W(R9Calc.Ctx X, Guid PackId, Guid[] Permits, (Guid Order, Guid Clock) Clock, Guid Pending, Guid Hold, R6Q.AssetRef Asset);

    private async Task<W> PlantOneAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        Now = Utc(2027, 5, 4, 15);
        var packId = await PackIdAsync(fx, Pack);
        var pump = await R6Q.AssetAsync(fx, x, x.South, "Pump P-7", "P-7");
        var truck = await R6Q.AssetAsync(fx, x, x.South, "Truck 12", "TRK-12");
        var (_, version) = await PackPermitTemplateAsync(fx, x, Pack);
        Guid[] permits = [await OpenPermitAsync(x.AdminA, version, pump.Id, "LOTO-101"), await OpenPermitAsync(x.AdminA, version, pump.Id, "LOTO-102")];
        var clock = await PackClockAsync(fx, x, Pack, x.South);
        var pending = await PendingSignatureAsync(fx, x);
        var hold = await PackHoldAsync(fx, x, Pack, truck.Id);
        return new W(x, packId, permits, clock, pending, hold, pump);
    }

    private static async Task<JsonObject> BlockedAsync(HttpResponseMessage res, string what)
    {
        var text = await R9Calc.RefusedAsync(res, 409, Blocked, null, what);
        return Parse(text);
    }

    [Fact] // PEN-52-AC1: 2 open permits, 1 running regulated clock, 1 pending signature and 1 open hold at Plant 1: switching the pack off for the organization on 2027-05-04 ("pilot ended") answers 409 pack_switch_blocked with counts 2, 1, 1, 1, the exact message, each item with kind, record id and site; app.pack_switch is unchanged
    public async Task PEN52_AC1_GivenOpenItems_WhenSwitchedOff_Then409WithCountsMessageAndItems()
    {
        var w = await PlantOneAsync("r7p-ac1");
        var rows = await SwitchRowsAsync(fx, w.X.Org, w.PackId);
        var body = await BlockedAsync(await SwitchAsync(w.X.AdminA, w.PackId, "off"), "switch-off with open items");
        Assert.Equal((2L, 1L, 1L, 1L), (Count(body, "open_permit"), Count(body, "open_regulated_clock"), Count(body, "pending_signature"), Count(body, "open_hold")));
        Assert.Equal($"Cannot switch off {PackName}: 2 open permits, 1 open regulated clock, 1 pending signature, 1 open hold. Close or reassign them first.", S(body, "message"));
        var items = Arr(body, "items");
        Assert.Equal(5, items.Length);
        foreach (var (kind, id) in new[] { ("open_permit", w.Permits[0]), ("open_permit", w.Permits[1]), ("open_regulated_clock", w.Clock.Clock), ("pending_signature", w.Pending), ("open_hold", w.Hold) })
        {
            var item = items.FirstOrDefault(i => S(i, "kind") == kind && S(i, "record_id") == id.ToString());
            Assert.True(item is not null, $"{kind} {id} is listed: {body.ToJsonString()}");
            Assert.Equal(w.X.South.ToString(), S(item, "site_id"));
        }

        Assert.False(P(body, "truncated")?.GetValue<bool>() ?? true);
        Assert.Equal(rows, await SwitchRowsAsync(fx, w.X.Org, w.PackId));
    }

    [Fact] // PEN-52-AC2: once the five items are closed (permits cancelled, clock closed, record closed, hold restored) the preview answers items [] and the same switch-off succeeds with pack_switch.changed and its reason; the records stay readable
    public async Task PEN52_AC2_GivenItemsClosed_WhenSwitchedOff_ThenSucceedsAndRecordsStay()
    {
        var w = await PlantOneAsync("r7p-ac2");
        foreach (var p in w.Permits) await R9Calc.OkAsync(await R5.CancelAsync(w.X.AdminA, p, "Work finished, lock removed (QA)"), "cancel permit");
        await R9Calc.OkAsync(await R1b.CloseClockAsync(w.X.AdminA, w.Clock.Order, w.Clock.Clock, "Leak repaired and verified (QA)"), "close the regulated clock");
        await CloseRecordBySqlAsync(fx, w.Pending);
        await R9Calc.OkAsync(await R5.RestoreAsync(w.X.AdminA, w.Hold), "restore the truck (no clearance rule: cleared)");

        var preview = await R9Calc.OkAsync(await PreviewAsync(w.X.AdminA, w.PackId), "preview");
        Assert.Empty(Arr(preview, "items"));
        var changed = await AuditAsync(fx, w.X.Org, SwitchChanged, w.PackId);
        await R9Calc.OkAsync(await SwitchAsync(w.X.AdminA, w.PackId, "off"), "switch-off with everything closed");
        Assert.Equal(changed + 1, await AuditAsync(fx, w.X.Org, SwitchChanged, w.PackId));
        Assert.Contains("pilot ended", await AuditTextAsync(fx, w.X.Org, SwitchChanged), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await w.X.AdminA.GetAsync($"{R5.Permits}/{w.Permits[0]}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.X.AdminA.GetAsync($"{R2Pack.PackRecords}/{w.Pending}")).StatusCode);
    }

    [Fact] // PEN-52-AC3: open items only at Plant 1, Plant 2 overridden on: the site switch-off of Plant 2 succeeds; the organization switch-off lists only the items whose effective state comes from the organization row (Plant 1), never an item at a site with its own override on; switching on is never blocked
    public async Task PEN52_AC3_GivenSiteAndOrganizationScope_WhenSwitchedOff_ThenOnlyInheritingSitesChecked()
    {
        var w = await PlantOneAsync("r7p-ac3");
        await R9Calc.OkAsync(await SwitchAsync(w.X.AdminA, w.PackId, "on", w.X.Main, "Plant 2 keeps the pack (QA)"), "Plant 2 override on");
        await R9Calc.OkAsync(await SwitchAsync(w.X.AdminA, w.PackId, "off", w.X.Main), "site switch-off of Plant 2 (no item there)");
        await R9Calc.OkAsync(await SwitchAsync(w.X.AdminA, w.PackId, "on", w.X.Main, "Plant 2 back on (QA)"), "switching on is never blocked");
        var forklift = await R6Q.AssetAsync(fx, w.X, w.X.Main, "Forklift F-2", "F-2");
        var plant2Hold = await PackHoldAsync(fx, w.X, Pack, forklift.Id, "Mast chain worn (QA R7)");

        var body = await BlockedAsync(await SwitchAsync(w.X.AdminA, w.PackId, "off"), "organization switch-off");
        Assert.Equal(1L, Count(body, "open_hold")); // the Plant 1 hold only
        Assert.DoesNotContain(plant2Hold.ToString(), body.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.All(Arr(body, "items"), i => Assert.Equal(w.X.South.ToString(), S(i, "site_id")));
        var sitePreview = await R9Calc.OkAsync(await PreviewAsync(w.X.AdminA, w.PackId, w.X.South), "preview for Plant 1");
        Assert.Equal(5, Arr(sitePreview, "items").Length);
    }

    [Fact] // PEN-52-AC4: Alpha's administrator with grants for one site only, 2 open holds at a site they cannot see: the refusal counts them, lists neither ids nor labels and says "2 more at sites you cannot see"; Bravo's permit never appears; Bravo's pack row id answers the unknown-id 404; negative control: Bravo's administrator sees the Bravo permit
    public async Task PEN52_AC4_GivenHiddenSiteAndOtherOrganization_WhenSwitchedOffOrPreviewed_ThenCountedNotListed()
    {
        var alpha = await R2Pack.OrgAsync(fx, "r7p-ac4a");
        var bravo = await R2Pack.OrgAsync(fx, "r7p-ac4b");
        Now = Utc(2027, 5, 4, 15);
        var packId = await PackIdAsync(fx, Pack);
        var t1 = await R6Q.AssetAsync(fx, alpha, alpha.South, "Truck 31", "TRK-31");
        var t2 = await R6Q.AssetAsync(fx, alpha, alpha.South, "Truck 32", "TRK-32");
        Guid[] holds = [await PackHoldAsync(fx, alpha, Pack, t1.Id, "Hidden hold one (QA R7)"), await PackHoldAsync(fx, alpha, Pack, t2.Id, "Hidden hold two (QA R7)")];
        var (_, bVersion) = await PackPermitTemplateAsync(fx, bravo, Pack);
        var bPump = await R6Q.AssetAsync(fx, bravo, bravo.South, "Pump P-9", "P-9");
        var bPermit = await OpenPermitAsync(bravo.AdminA, bVersion, bPump.Id, "LOTO-900");

        // Run 12 cluster H (disclosed amendment, F906): F883 refuses an organization-scope switch by a one-site administrator with 403 before any
        // blocker is counted, so the hidden-site count is no longer reachable for this caller; the no-leak assertions below are kept on the 403 body.
        var res = await SwitchAsync(alpha.OutOfSite, packId, "off");
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, res.StatusCode);
        var text = await res.Content.ReadAsStringAsync();
        foreach (var leak in new[] { holds[0].ToString(), holds[1].ToString(), "Hidden hold", "TRK-31", bPermit.ToString(), "LOTO-900" })
            Assert.DoesNotContain(leak, text, StringComparison.OrdinalIgnoreCase);

        var bRow = await fx.AsAppAsync(bravo.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.pack_switch WHERE effective_to IS NULL LIMIT 1"));
        await SameAsUnknownAsync(alpha.AdminA, $"{R7.Packs}/{bRow}/switch-blockers", $"{R7.Packs}/{Guid.CreateVersion7()}/switch-blockers", "Bravo's pack row");
        Assert.DoesNotContain(bPermit.ToString(), await TextAsync(await PreviewAsync(alpha.AdminA, packId)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(bPermit.ToString(), await TextAsync(await PreviewAsync(bravo.AdminA, packId)), StringComparison.OrdinalIgnoreCase); // negative control
    }

    [Fact] // PEN-52-AC5: the blocked attempt writes config.pack_switch.blocked (committed before the 409) with the counts and the reason and no pack_switch.changed; the successful retry writes pack_switch.changed in the same transaction as the new pack_switch row (refused audit: no new row)
    public async Task PEN52_AC5_GivenBlockedThenRetried_WhenAudited_ThenBlockedRowSurvivesAndChangeIsAtomic()
    {
        var w = await PlantOneAsync("r7p-ac5");
        var changed = await AuditAsync(fx, w.X.Org, SwitchChanged, w.PackId);
        await BlockedAsync(await SwitchAsync(w.X.AdminA, w.PackId, "off"), "blocked attempt");
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, SwitchBlocked));
        var blocked = await AuditTextAsync(fx, w.X.Org, SwitchBlocked);
        Assert.Contains("pilot ended", blocked, StringComparison.Ordinal);
        Assert.Contains("open_permit", blocked.Replace("openPermit", "open_permit", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(changed, await AuditAsync(fx, w.X.Org, SwitchChanged, w.PackId));

        foreach (var p in w.Permits) await R9Calc.OkAsync(await R5.CancelAsync(w.X.AdminA, p, "Work finished (QA)"), "cancel permit");
        await R9Calc.OkAsync(await R1b.CloseClockAsync(w.X.AdminA, w.Clock.Order, w.Clock.Clock, "Leak repaired (QA)"), "close clock");
        await CloseRecordBySqlAsync(fx, w.Pending);
        await R9Calc.OkAsync(await R5.RestoreAsync(w.X.AdminA, w.Hold), "restore");
        var rows = await SwitchRowsAsync(fx, w.X.Org, w.PackId);
        var refused = await R9Calc.WithAuditRefusedAsync(fx, w.X.Org, SwitchChanged, () => SwitchAsync(w.X.AdminA, w.PackId, "off"));
        Assert.False(refused.IsSuccessStatusCode, "the switch-off fails when its audit row cannot be written");
        Assert.Equal(rows, await SwitchRowsAsync(fx, w.X.Org, w.PackId));
        await R9Calc.OkAsync(await SwitchAsync(w.X.AdminA, w.PackId, "off"), "the retry");
        Assert.Equal(changed + 1, await AuditAsync(fx, w.X.Org, SwitchChanged, w.PackId));
    }

    [Fact] // PEN-52-AC6: a pack record signed on 2027-03-01: switching the pack off and on and toggling the record type's signing level leaves its signature row byte for byte the same
    public async Task PEN52_AC6_GivenSignedRecord_WhenSwitchedOffOnAndLevelToggled_ThenSignatureUnchanged()
    {
        var x = await R2Pack.OrgAsync(fx, "r7p-ac6");
        var packId = await PackIdAsync(fx, Pack);
        var clerk = await R2Pack.ClerkAsync(fx, x, "Sig", [x.South]);
        Now = Utc(2027, 3, 1, 16);
        var record = R9Calc.Id(await R2Pack.CorrectiveActionAsync(clerk.Client, x, "CA-R7-SIGNED"));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(clerk.Client, $"{R2Pack.PackRecords}/{record}/sign", R2Pack.SignBody("reviewed", fx.Password, null)), "sign");
        Task<List<string>> SnapshotAsync() => fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT to_jsonb(s)::text FROM app.record_signature s WHERE pack_record_id = @r ORDER BY id", ("r", record)));
        var before = await SnapshotAsync();
        Assert.Single(before);

        Now = Utc(2027, 5, 4, 15);
        await R9Calc.OkAsync(await SwitchAsync(x.AdminA, packId, "off"), "switch off");
        Now = Utc(2027, 5, 5, 15);
        await R9Calc.OkAsync(await SwitchAsync(x.AdminA, packId, "on", reason: "pilot resumed"), "switch on");
        var level = await R2Pack.SaveLevelAsync(x.AdminA, R2Pack.CorrectiveAction, "part11", "2027-05-06");
        if (level.IsSuccessStatusCode) await R2Pack.ApproveLevelAsync(x.AdminB, R2Pack.CorrectiveAction, R9Calc.Id(await R9Calc.OkAsync(level, "level draft"))); // set-up toggle
        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact] // PEN-52-AC7: a switch-off holding the pack row lock and a permit created under the pack at the same time: the permit creation waits for the lock (FOR SHARE) and is then refused 409 pack_not_active; never a pack that is off with a permit created after the check
    public async Task PEN52_AC7_GivenSwitchHoldingLock_WhenPermitCreated_ThenWaitsThenRefused()
    {
        var x = await R2Pack.OrgAsync(fx, "r7p-ac7");
        Now = Utc(2027, 5, 4, 15);
        var packId = await PackIdAsync(fx, Pack);
        var pump = await R6Q.AssetAsync(fx, x, x.South, "Pump P-11", "P-11");
        var (_, version) = await PackPermitTemplateAsync(fx, x, Pack);
        var permits = await RowsAsync(fx, x.Org, "work_order_permit");

        await using var conn = await fx.OpenAsync(DbRole.Super);
        await using var tx = await conn.BeginTransactionAsync();
        var row = await Sql.ScalarAsync<Guid>(conn, "SELECT id FROM app.pack_switch WHERE org_id = @o AND pack_id = @p AND site_id IS NULL AND effective_to IS NULL FOR UPDATE", ("o", x.Org), ("p", packId));
        var create = Task.Run(() => R5.SubjectPermitAsync(x.AdminA, version, "asset", pump.Id, "LOTO-777"));
        var waited = false;
        await using (var probe = await fx.OpenAsync(DbRole.Super))
        {
            for (var i = 0; i < 100 && !waited && !create.IsCompleted; i++)
            {
                waited = await Sql.ScalarAsync<long>(probe, """
                    SELECT count(*) FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid WHERE NOT l.granted AND a.datname = current_database() AND a.pid <> pg_backend_pid()
                    """) > 0;
                if (!waited) await Task.Delay(100);
            }
        }

        Assert.True(waited && !create.IsCompleted, "the permit creation waits on the pack switch row lock (FOR SHARE) while the switch-off holds it");
        await Sql.ExecAsync(conn, "UPDATE app.pack_switch SET effective_to = effective_from + interval '1 day', row_version = row_version + 1 WHERE id = @i", ("i", row));
        await Sql.ExecAsync(conn, """
            INSERT INTO app.pack_switch (org_id, id, pack_id, scope, site_id, state, change_reason, effective_from, created_by, updated_by)
            SELECT org_id, uuidv7(), pack_id, 'organization', NULL, 'off', 'QA R7 concurrent switch-off', effective_to, created_by, created_by FROM app.pack_switch WHERE id = @i
            """, ("i", row));
        await tx.CommitAsync();

        var res = await create;
        await R9Calc.RefusedAsync(res, 409, PackNotActive, null, "the permit after the switch-off");
        Assert.Equal(permits, await RowsAsync(fx, x.Org, "work_order_permit"));
    }

    [Fact] // AM-09-AC1: one pending required signature and one open hold under the pack: the switch-off answers 409 pack_switch_blocked listing 1 pending signature and 1 open hold (the PLT-12 text now says exactly that; the documents are scanned in Run9RoundR7Tests)
    public async Task AM09_AC1_GivenPendingSignatureAndHold_WhenSwitchedOff_Then409ListsBoth()
    {
        var x = await R2Pack.OrgAsync(fx, "r7p-am09");
        Now = Utc(2027, 5, 4, 15);
        var packId = await PackIdAsync(fx, Pack);
        var truck = await R6Q.AssetAsync(fx, x, x.South, "Truck 40", "TRK-40");
        await PendingSignatureAsync(fx, x);
        await PackHoldAsync(fx, x, Pack, truck.Id);
        var body = await BlockedAsync(await SwitchAsync(x.AdminA, packId, "off"), "switch-off");
        Assert.Equal((0L, 0L, 1L, 1L), (Count(body, "open_permit"), Count(body, "open_regulated_clock"), Count(body, "pending_signature"), Count(body, "open_hold")));
        Assert.Equal($"Cannot switch off {PackName}: 1 pending signature, 1 open hold. Close or reassign them first.", S(body, "message"));
    }
}
