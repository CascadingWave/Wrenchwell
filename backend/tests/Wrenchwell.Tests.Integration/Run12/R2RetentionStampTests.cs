using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R2c (QA, red first): Developer ruling F683 (RS retention, Tier 1) replacing the rejected F674. A pack permit template has its own
/// retention record type registered by the loader (table app.work_order_permit, event cancelled, regulated, purge false, pack_default policy of the
/// template version's period); a permit's cancel stamps that record type with that policy; the system never creates an org_override row, so the
/// organization's generic policies for work_order_permit and subject_permit (rows and GET /records/policies) are untouched and an administrator's
/// later override is never overwritten. Contract: R12PermitR2cSupport.cs N10 (and R12PermitSupport.cs M1 to M7). Synthetic data only.
/// Red today: R2b (F674, rejected) stamps work_order_permit/subject_permit through an org_override row it creates per period.
/// </summary>
public sealed class R2RetentionStampTests(TestDatabase fx)
{
    private static readonly string[] Generic = ["work_order_permit", "subject_permit"];

    private static string[] F(List<string> stamp)
    {
        Assert.True(stamp.Count == 1, $"exactly one retention stamp: {string.Join(" || ", stamp)}");
        return stamp[0].Split('|');
    }

    /// <summary>The stamp names the template's own record type of the pack, its pack_default policy (org null) and the version period.</summary>
    private static void TemplateStamp(string[] f, string pack, string templateCode, string value, string unit, string retainUntil)
    {
        var what = string.Join("|", f);
        Assert.True(f[0].Contains(templateCode, StringComparison.Ordinal), $"the stamp's record type is the one registered for {templateCode} (N10): {what}");
        Assert.True(f[0] is not "work_order_permit" and not "subject_permit", $"not the generic record type (F683): {what}");
        Assert.Equal(pack, f[1]);
        Assert.Equal("app.work_order_permit", f[2]);
        Assert.Equal("cancelled", f[3]);
        Assert.True(f[4] == "true", $"regulated: {what}");
        Assert.True(f[5] == "false", $"purge false: {what}");
        Assert.True(f[6] == "pack_default", $"the policy is the record type's pack_default, never an org_override (F683): {what}");
        Assert.True(f[7].Length == 0, $"the policy has no organization: {what}");
        Assert.Equal(value, f[8]);
        Assert.Equal(unit, f[9]);
        Assert.True(f[10] == "true", $"the policy belongs to the stamp's record type: {what}");
        Assert.Equal(retainUntil, f[11]);
    }

    // ============================================================================ registration at load

    [Fact] // F683: switching the fixture pack on registers one record type per pack permit template (app.work_order_permit, cancelled, regulated, purge false) with a pack_default policy of the version period (cse_entry 12 months, hot work 1 day); nothing is stamped and no org_override exists before any cancel
    public async Task F683_GivenPackLoaded_ThenOneRecordTypePerTemplateWithPackDefaultPeriod()
    {
        var w = await WorldAsync(fx, "rs-reg");
        var types = await R12Prc.PackPermitTypesAsync(fx, w.Pack);
        Assert.True(types.Count == 3, $"one record type per pack permit template (cse_entry, hot_work_covered, hot_work_internal): {string.Join(" || ", types)}");
        foreach (var code in new[] { Cse, HotCovered, HotInternal })
        {
            var row = types.SingleOrDefault(t => t.Split('|')[0].EndsWith(code, StringComparison.Ordinal));
            Assert.True(row is not null, $"a record type whose code names {code}: {string.Join(" || ", types)}");
            Assert.Equal(["app.work_order_permit", "cancelled", "true", "false"], row!.Split('|')[1..]);
        }

        var defaults = await R12Pack.OwnerRowsAsync(fx, """
            SELECT t.code, p.period_value::text, p.period_unit, p.version::text FROM rules.retention_policy p JOIN rules.record_type t ON t.id = p.record_type_id
            WHERE t.pack_code = @k AND t.table_name = 'app.work_order_permit' AND p.org_id IS NULL AND p.scope = 'pack_default' ORDER BY t.code
            """, ("k", w.Pack));
        Assert.True(defaults.Count == 3, $"one pack_default policy per template record type: {string.Join(" || ", defaults)}");
        Assert.Contains(defaults, d => d.Split('|')[0].EndsWith(Cse, StringComparison.Ordinal) && d.EndsWith("|12|month|1", StringComparison.Ordinal));
        Assert.Contains(defaults, d => d.Split('|')[0].EndsWith(HotCovered, StringComparison.Ordinal) && d.EndsWith("|1|day|1", StringComparison.Ordinal));
        Assert.Contains(defaults, d => d.Split('|')[0].EndsWith(HotInternal, StringComparison.Ordinal) && d.EndsWith("|1|day|1", StringComparison.Ordinal));
        Assert.Equal(0L, await R12Prc.OrgOverridesAsync(fx, w.X.Org));
    }

    // ============================================================================ the cancel stamp

    [Fact] // F683 (Tier 1): cse_entry (12 months) and hot_work_internal (1 day) cancelled: no org_override row exists, the policy rows and GET /records/policies of work_order_permit and subject_permit are unchanged, each stamp names its template's record type and pack_default policy with the version period from the cancel's site day
    public async Task F683_GivenPackTemplatePermits_WhenCancelled_ThenStampedByTemplateTypeNoOrgOverride()
    {
        var w = await WorldAsync(fx, "rs-1");
        var cse = await PublishedAsync(fx, w, Cse);
        var hot = await PublishedAsync(fx, w, HotInternal);
        var wop = await R12Prc.RecordTypeIdAsync(fx, "work_order_permit");
        var sp = await R12Prc.RecordTypeIdAsync(fx, "subject_permit");
        var rowsBefore = await R12Prc.PolicyRowsAsync(fx, w.X.Org, Generic);
        var wopView = await R12Prc.PolicyViewAsync(w.X.AdminA, wop);
        var spView = await R12Prc.PolicyViewAsync(w.X.AdminA, sp);

        var p8 = await CurrentCseAsync(fx, w, cse, "P-0008");
        var p9 = await CurrentHotAsync(fx, w, hot, w.Tank, "P-0009", basis: null);
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p8, "Work complete"), "Dana cancels P-0008");
        await R9Calc.OkAsync(await CancelAsync(w.Ivan.Client, p9, "Hot work complete"), "Ivan cancels P-0009");

        Assert.Equal(0L, await R12Prc.OrgOverridesAsync(fx, w.X.Org));
        Assert.Equal(rowsBefore, await R12Prc.PolicyRowsAsync(fx, w.X.Org, Generic));
        Assert.Equal(wopView, await R12Prc.PolicyViewAsync(w.X.AdminA, wop));
        Assert.Equal(spView, await R12Prc.PolicyViewAsync(w.X.AdminA, sp));

        var c8 = Ts(await RowAsync(fx, w.X.Org, p8), "cancelled_at")!.Value;
        var c9 = Ts(await RowAsync(fx, w.X.Org, p9), "cancelled_at")!.Value;
        var s8 = F(await R12Prc.StampDetailAsync(fx, w.X.Org, p8));
        var s9 = F(await R12Prc.StampDetailAsync(fx, w.X.Org, p9));
        TemplateStamp(s8, w.Pack, Cse, "12", "month", R12Prc.Months(c8, 12));
        TemplateStamp(s9, w.Pack, HotInternal, "1", "day", R12Prc.Days(c9, 1));
        Assert.NotEqual(s8[0], s9[0]);
    }

    [Fact] // F683 / F525: a work-order permit and a subject permit of the same template are stamped by the same template record type and policy (one core); no org_override
    public async Task F683_GivenWorkOrderAndSubjectPermits_WhenCancelled_ThenSameTemplateType()
    {
        var w = await WorldAsync(fx, "rs-wo");
        var cse = await PublishedAsync(fx, w, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var pw = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(w.Luis.Client, wo, cse, "P-0010", CseValues(w), 240), "work-order permit P-0010"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, pw, 1), "Dana signs P-0010");
        var ps = await CurrentCseAsync(fx, w, cse, "P-0011");
        await R9Calc.OkAsync(await WoCancelAsync(fx, w.X.Org, w.Dana.Client, wo, pw, "Work complete"), "Dana cancels P-0010 on the work-order path");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, ps, "Work complete"), "Dana cancels P-0011");

        var cw = Ts(await RowAsync(fx, w.X.Org, pw), "cancelled_at")!.Value;
        var cs = Ts(await RowAsync(fx, w.X.Org, ps), "cancelled_at")!.Value;
        var sw = F(await R12Prc.StampDetailAsync(fx, w.X.Org, pw));
        var ss = F(await R12Prc.StampDetailAsync(fx, w.X.Org, ps));
        TemplateStamp(sw, w.Pack, Cse, "12", "month", R12Prc.Months(cw, 12));
        TemplateStamp(ss, w.Pack, Cse, "12", "month", R12Prc.Months(cs, 12));
        Assert.Equal(sw[0], ss[0]);
        Assert.Equal(0L, await R12Prc.OrgOverridesAsync(fx, w.X.Org));
    }

    [Fact] // F683 (Tier 1): an organization override set by the administrators (proposed by A, approved by B) on subject_permit - work_order_permit follows work_order, so the proposal route offers no override for it (QA assumption 6) - stays the organization's override in force after later cancels: same rows, same views, still exactly one org_override and none on work_order_permit; the later stamps name the template record type
    public async Task F683_GivenAdminOverride_WhenPermitsCancelledLater_ThenOverrideNotOverwritten()
    {
        var w = await WorldAsync(fx, "rs-ov");
        var cse = await PublishedAsync(fx, w, Cse);
        var wop = await R12Prc.RecordTypeIdAsync(fx, "work_order_permit");
        var sp = await R12Prc.RecordTypeIdAsync(fx, "subject_permit");
        var overrideId = await R12Prc.AdminOverrideAsync(fx, w.X, "subject_permit", 7, "year");
        var rows = await R12Prc.PolicyRowsAsync(fx, w.X.Org, Generic);
        Assert.Contains(rows, r => r.StartsWith(overrideId + "|subject_permit|org_override|", StringComparison.Ordinal));
        var spView = await R12Prc.PolicyViewAsync(w.X.AdminA, sp);
        var wopView = await R12Prc.PolicyViewAsync(w.X.AdminA, wop);

        var wo = await OrderAsync(fx, w, w.Tank);
        var pw = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(w.Luis.Client, wo, cse, "P-0012", CseValues(w), 240), "work-order permit P-0012"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, pw, 1), "Dana signs P-0012");
        var ps = await CurrentCseAsync(fx, w, cse, "P-0013");
        await R9Calc.OkAsync(await WoCancelAsync(fx, w.X.Org, w.Dana.Client, wo, pw, "Work complete"), "cancel P-0012");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, ps, "Work complete"), "cancel P-0013");

        Assert.Equal(1L, await R12Prc.OrgOverridesAsync(fx, w.X.Org));
        Assert.Equal(rows, await R12Prc.PolicyRowsAsync(fx, w.X.Org, Generic));
        Assert.Equal(spView, await R12Prc.PolicyViewAsync(w.X.AdminA, sp));
        Assert.Equal(wopView, await R12Prc.PolicyViewAsync(w.X.AdminA, wop));
        var latest = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT id FROM rules.retention_policy WHERE org_id = @o AND record_type_id = @t AND scope = 'org_override' ORDER BY version DESC LIMIT 1
            """, ("o", w.X.Org), ("t", sp)));
        Assert.Equal(overrideId, latest);
        Assert.Equal(0L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM rules.retention_policy WHERE org_id = @o AND record_type_id = @t", ("o", w.X.Org), ("t", wop)));
        TemplateStamp(F(await R12Prc.StampDetailAsync(fx, w.X.Org, ps)), w.Pack, Cse, "12", "month",
            R12Prc.Months(Ts(await RowAsync(fx, w.X.Org, ps), "cancelled_at")!.Value, 12));
        TemplateStamp(F(await R12Prc.StampDetailAsync(fx, w.X.Org, pw)), w.Pack, Cse, "12", "month",
            R12Prc.Months(Ts(await RowAsync(fx, w.X.Org, pw), "cancelled_at")!.Value, 12));
    }

    // ============================================================================ refusals, cross-org, atomicity, concurrency

    [Fact] // F683 refusal + audit: Pat (no cancel role) is 403 permit_cancel_not_authorized and a cancel whose audit row cannot be written fails: no stamp, no org_override, the permit stays current
    public async Task F683_GivenRefusedOrFailedCancel_ThenNoStampNoOrgOverride()
    {
        var w = await WorldAsync(fx, "rs-ref");
        var cse = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, cse, "P-0014");
        await R9Calc.RefusedAsync(await CancelAsync(w.Pat.Client, p, "Done"), 403, CancelNotAuthorized, null, "Pat cancels");
        var res = await WithAuditRefusedForAsync(fx, w.X.Org, Cancelled, p, () => CancelAsync(w.Dana.Client, p, "Work complete"));
        Assert.False(res.IsSuccessStatusCode, $"the cancel fails when its audit row cannot be written: {(int)res.StatusCode}");
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
        Assert.Empty(await R12Prc.StampDetailAsync(fx, w.X.Org, p));
        Assert.Equal(0L, await R12Prc.OrgOverridesAsync(fx, w.X.Org));
    }

    [Fact] // F683 cross-org: Alpha's cancels leave Bravo's permit, stamps, policy rows and policy view untouched; Alpha cancelling Bravo's permit id is 404 and changes nothing
    public async Task F683_GivenTwoOrganizations_WhenAlphaCancels_ThenBravoUntouched()
    {
        var b = await WorldAsync(fx, "rs-b");
        var bv = await PublishedAsync(fx, b, Cse);
        var bp = await CurrentCseAsync(fx, b, bv, "P-B01");
        var bRow = (await RowAsync(fx, b.X.Org, bp)).ToJsonString();
        var bRows = await R12Prc.PolicyRowsAsync(fx, b.X.Org, Generic);
        var bView = await R12Prc.PolicyViewAsync(b.X.AdminA, await R12Prc.RecordTypeIdAsync(fx, "subject_permit"));

        var a = await WorldAsync(fx, "rs-a");
        var av = await PublishedAsync(fx, a, Cse);
        var ap = await CurrentCseAsync(fx, a, av, "P-0015");
        await R9Calc.OkAsync(await CancelAsync(a.Dana.Client, ap, "Work complete"), "Alpha cancels P-0015");
        Assert.Equal(HttpStatusCode.NotFound, (await CancelAsync(a.Dana.Client, bp, "Not mine")).StatusCode);

        Assert.Equal(bRow, (await RowAsync(fx, b.X.Org, bp)).ToJsonString());
        Assert.Empty(await R12Prc.StampDetailAsync(fx, b.X.Org, bp));
        Assert.Equal(0L, await R12Prc.OrgOverridesAsync(fx, b.X.Org));
        Assert.Equal(bRows, await R12Prc.PolicyRowsAsync(fx, b.X.Org, Generic));
        Assert.Equal(bView, await R12Prc.PolicyViewAsync(b.X.AdminA, await R12Prc.RecordTypeIdAsync(fx, "subject_permit")));
        Assert.Equal(0L, await R12Prc.OrgOverridesAsync(fx, a.X.Org));
    }

    [Fact] // F683 replay + concurrency: the same cancel operation id twice stamps once; two permits of one template cancelled at the same moment are stamped with the one pack_default policy of their record type and no org_override appears (the R2b period row race is gone)
    public async Task F683_GivenReplayAndConcurrentCancels_ThenOneStampEachNoOrgOverride()
    {
        var w = await WorldAsync(fx, "rs-cc");
        var cse = await PublishedAsync(fx, w, Cse);
        var p1 = await CurrentCseAsync(fx, w, cse, "P-0016");
        var op = Guid.NewGuid().ToString();
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p1, "Work complete", op: op), "cancel P-0016");
        var replay = await CancelAsync(w.Dana.Client, p1, "Work complete", op: op);
        Assert.True(replay.IsSuccessStatusCode || replay.StatusCode == HttpStatusCode.Conflict, $"a replay answers the first result or 409, never a second cancel: {(int)replay.StatusCode}");
        Assert.Single(await R12Prc.StampDetailAsync(fx, w.X.Org, p1));

        var p2 = await CurrentCseAsync(fx, w, cse, "P-0017");
        var p3 = await CurrentCseAsync(fx, w, cse, "P-0018");
        var both = await Task.WhenAll(CancelAsync(w.Dana.Client, p2, "Work complete"), CancelAsync(w.Mei.Client, p3, "Work complete"));
        Assert.All(both, r => Assert.True(r.IsSuccessStatusCode, $"each concurrent cancel succeeds: {(int)r.StatusCode}"));
        var s2 = F(await R12Prc.StampDetailAsync(fx, w.X.Org, p2));
        var s3 = F(await R12Prc.StampDetailAsync(fx, w.X.Org, p3));
        Assert.Equal(s2[0], s3[0]);
        Assert.Equal(s2[6..11], s3[6..11]);
        Assert.Equal("pack_default", s2[6]);
        var typePolicies = await fx.CountAsync(w.X.Org, """
            SELECT count(*) FROM rules.retention_policy p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @c
            """, ("c", s2[0]));
        Assert.Equal(1L, typePolicies);
        Assert.Equal(0L, await R12Prc.OrgOverridesAsync(fx, w.X.Org));
    }
}
