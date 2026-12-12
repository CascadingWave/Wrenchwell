using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster C (QA, red first; head a41a6eaa): work\fixitems_r2b.txt item 1 and the R2 delta low (slotNo validation). Item 2
/// (Developer ruling F758, keep the conservative gate) is the mobile Jest guard mobile/src/screens-tests/rf-c-status-expired.test.tsx; item 3
/// has no test (carried, Tier 2). Each item has a red-first test, a sibling-path test and a cross-org test (another organization's id answers
/// the same 404 body as an unknown id). Synthetic data only. World: R12Prc.NowWorldAsync (IClock = database clock + 30 minutes, N1).
/// QA contract (each lives here once):
/// RC1 (r2b item 1, MEDIUM; Developer ruling F757, the option PINNED here is the TOLERANCE COMPARISON). permitCachedAt is the server's
///     syncedAt and occurredAt is device supplied, so a device clock behind the server makes occurredAt earlier than cachedAt. The start is
///     refused 422 <c>permit_cached_at_invalid</c> only when permitCachedAt is MORE than the TimingAsync FutureTolerance after occurredAt
///     (WorkOrderService.FutureTolerance = 2 minutes; cachedAt &lt;= occurredAt + 2 minutes is accepted). The bound against the DATABASE clock
///     is unchanged and strict (no tolerance): permitCachedAt after the database clock now stays 422. Only accept/refuse is asserted; whether
///     the skew is recorded in the sync report or audit is the Developer's choice and is not asserted.
///     Scenario of the entry: the device clock runs 10 minutes behind the server; the permit list syncs at server time S (cachedAt = S); the
///     technician starts 9 minutes later (real S + 9 minutes, device shows S - 1 minute, occurredAt = S - 1 minute): accepted. A start whose
///     occurredAt is 3 minutes before cachedAt (beyond the 2 minute tolerance) is still refused.
/// RC3 (R2 delta low). GET /signature-policy?subjectType=work_order_permit&amp;subjectId={permit}&amp;slotNo={n} with n not a slot of the
///     permit's version (0, negative, or beyond the last slot) is 422 <c>slot_no_invalid</c> (QA code) instead of a 200 with a null slot
///     meaning; a valid slot is unchanged (200, Part 11); no slotNo is unchanged (200). A permit of another organization answers the same 404
///     body as an unknown permit id whatever the slotNo (the 404 comes before the slot check: no existence leak through the 422).
/// </summary>
public sealed class RF_CTests(TestDatabase fx)
{
    private const string CachedAtInvalid = "permit_cached_at_invalid";
    private const string SlotNoInvalid = "slot_no_invalid";

    // ================================================================================= RC1 (r2b item 1): device clock skew within the tolerance

    private async Task<(World W, Guid Wo, Guid Permit, R2Pack.Person Sup)> OfflineAsync(string key)
    {
        var w = await R12Prc.NowWorldAsync(fx, key);
        var sup = await R12Prc.SiteSupervisorAsync(fx, w.X);
        var v1 = await PublishedAsync(fx, w, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var p = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(w.Luis.Client, wo, v1, "P-0060", CseValues(w), 240), "work-order permit P-0060"));
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, p, 1), "Dana signs P-0060");
        await DbTimesAsync(fx, w.X.Org, p, -180, 60);
        await R12Prc.ReadyAsync(w, wo, w.Pat);
        return (w, wo, p, sup);
    }

    private async Task NotStartedAsync(World w, Guid wo, Guid permit, Guid sup, string what)
    {
        Assert.True(await R12Prc.StartsAsync(fx, w.X.Org, wo) == 0, $"{what}: no start event");
        Assert.NotEqual("in_progress", await R12Prc.OrderStatusAsync(fx, w.X.Org, wo));
        Assert.True(await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, permit) == 0, $"{what}: no started_on_cache");
        Assert.True(await R12Prc.NoticesAboutAsync(fx, w.X.Org, permit, sup) == 0, $"{what}: no supervisor notice");
    }

    [Fact] // r2b item 1 (red): device 10 minutes behind; the list synced at S (database clock - 20 minutes), the start 9 minutes later reads S - 1 minute on the device: accepted (today 422 permit_cached_at_invalid, the queue item stuck); one start, one started_on_cache, the supervisor notice
    public async Task RC1_GivenDeviceTenMinutesBehind_WhenStartSyncsWithinTolerance_ThenApplied()
    {
        var (w, wo, p, sup) = await OfflineAsync("rf-c1a");
        var synced = (await DbNowAsync(fx)).AddMinutes(-20); // S: the server's syncedAt of the cached permit list
        var occurredOnDevice = synced.AddMinutes(9).AddMinutes(-10); // real S + 9 minutes on a device 10 minutes behind = S - 1 minute
        await R9Calc.OkAsync(await R12Prc.StartOnCacheAsync(w.Pat.Client, wo, occurredOnDevice, synced),
            "a queued offline start from a device 10 minutes behind (cachedAt 1 minute after occurredAt, within the 2 minute FutureTolerance)");
        Assert.Equal(1L, await R12Prc.StartsAsync(fx, w.X.Org, wo));
        Assert.Equal("in_progress", await R12Prc.OrderStatusAsync(fx, w.X.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, p));
        Assert.Equal(1L, await R12Prc.NoticesAboutAsync(fx, w.X.Org, p, sup.Id));
    }

    [Fact] // r2b item 1 (red, boundary): cachedAt exactly the tolerance (2 minutes) after occurredAt is accepted (TimingAsync refuses only beyond now + tolerance)
    public async Task RC1_GivenCachedAtExactlyToleranceAfterOccurredAt_WhenStartSyncs_ThenApplied()
    {
        var (w, wo, p, _) = await OfflineAsync("rf-c1b");
        var synced = (await DbNowAsync(fx)).AddMinutes(-20);
        await R9Calc.OkAsync(await R12Prc.StartOnCacheAsync(w.Pat.Client, wo, synced.AddMinutes(-2), synced), "cachedAt exactly 2 minutes after occurredAt");
        Assert.Equal(1L, await R12Prc.StartsAsync(fx, w.X.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, w.X.Org, R12Prc.StartedOnCache, p));
    }

    [Fact] // r2b item 1 sibling (guard): a skew beyond the tolerance (cachedAt 3 minutes after occurredAt) is still 422 permit_cached_at_invalid and nothing is written
    public async Task RC1_Sibling_GivenSkewBeyondTolerance_WhenStartSyncs_Then422AndNothingWritten()
    {
        var (w, wo, p, sup) = await OfflineAsync("rf-c1s");
        var synced = (await DbNowAsync(fx)).AddMinutes(-20);
        await R9Calc.RefusedAsync(await R12Prc.StartOnCacheAsync(w.Pat.Client, wo, synced.AddMinutes(-3), synced), 422, CachedAtInvalid, null,
            "cachedAt 3 minutes after occurredAt (beyond the 2 minute tolerance)");
        await NotStartedAsync(w, wo, p, sup.Id, "skew beyond the tolerance");
    }

    [Fact] // r2b item 1 sibling (guard, the database bound stays strict): occurredAt = database clock + 5 minutes, cachedAt = database clock + 1 minute (within the occurredAt tolerance, but after the database clock): 422 permit_cached_at_invalid, nothing written
    public async Task RC1_Sibling_GivenCachedAtAfterTheDatabaseClockWithinTolerance_WhenStartSyncs_Then422()
    {
        var (w, wo, p, sup) = await OfflineAsync("rf-c1d");
        var db = await DbNowAsync(fx);
        await R9Calc.RefusedAsync(await R12Prc.StartOnCacheAsync(w.Pat.Client, wo, db.AddMinutes(5), db.AddMinutes(1)), 422, CachedAtInvalid, null,
            "permitCachedAt after the database clock now (no tolerance on that bound)");
        await NotStartedAsync(w, wo, p, sup.Id, "cache after the database clock");
    }

    [Fact] // r2b item 1 cross-org: Bravo's administrator posting the skewed (otherwise acceptable) start to Alpha's order gets the same 404 body as a random order id; nothing is written
    public async Task RC1_CrossOrg_GivenAlphaOrder_WhenBravoPostsSkewedStart_ThenUnknownId404()
    {
        var (w, wo, p, sup) = await OfflineAsync("rf-c1-iso");
        var bravo = await BravoAsync(fx, "rf-c1-b");
        var synced = (await DbNowAsync(fx)).AddMinutes(-20);
        var body = R12Prc.StartBody(5, synced.AddMinutes(-1), synced);
        var unknown = await R5.NotFoundAsync(await R12Prc.PostStartAsync(bravo.AdminA, Guid.CreateVersion7(), body), "random order");
        Assert.Equal(unknown, await R5.NotFoundAsync(await R12Prc.PostStartAsync(bravo.AdminA, wo, body), "Bravo starts Alpha's order"));
        await NotStartedAsync(w, wo, p, sup.Id, "Bravo");
    }

    // ================================================================================= RC3 (R2 delta low): slotNo is a slot of the version

    private const string Policy = V1 + "/signature-policy";

    private static string PermitPolicy(Guid permit, int? slot) =>
        $"{Policy}?subjectType=work_order_permit&subjectId={permit}" + (slot is { } n ? $"&slotNo={n}" : string.Empty);

    private async Task<(World W, Guid Permit, int Slots)> PolicyWorldAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        var cse = await PublishedAsync(fx, w, Cse);
        var p = await CseAsync(w, cse, "P-0201");
        var slots = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<int>(c, "SELECT jsonb_array_length(signer_slots) FROM app.permit_template_version WHERE id = @v", ("v", cse)));
        Assert.True(slots >= 1, $"the cse_entry version has signer slots ({slots})");
        return (w, p, slots);
    }

    [Theory] // R2 delta (red): slotNo 0, -1 and the last slot + 1 are not slots of the permit's version: 422 slot_no_invalid (today 200 with a null slot meaning)
    [InlineData("zero")]
    [InlineData("negative")]
    [InlineData("beyond")]
    public async Task RC3_GivenSlotNoNotOfTheVersion_WhenPolicyAsked_Then422SlotNoInvalid(string which)
    {
        var (w, p, slots) = await PolicyWorldAsync("rf-c3-" + which);
        var n = which switch { "zero" => 0, "negative" => -1, _ => slots + 1 };
        await R9Calc.RefusedAsync(await w.Dana.Client.GetAsync(PermitPolicy(p, n)), 422, SlotNoInvalid, null, $"slotNo {n} of a version with {slots} slot(s)");
    }

    [Fact] // R2 delta sibling: slot 1 and the last slot answer 200 Part 11 with the slot meaning; no slotNo answers 200 (unchanged)
    public async Task RC3_Sibling_GivenValidSlotOrNoSlot_WhenPolicyAsked_Then200Unchanged()
    {
        var (w, p, slots) = await PolicyWorldAsync("rf-c3s");
        foreach (var n in new[] { 1, slots }.Distinct())
        {
            var body = await R9Calc.OkAsync(await w.Dana.Client.GetAsync(PermitPolicy(p, n)), $"policy of slot {n}");
            Assert.Equal("part11", (string?)body["level"]);
            Assert.False(string.IsNullOrEmpty((string?)body["subjectMeaning"]), $"slot {n} names its meaning: {body.ToJsonString()}");
        }

        var none = await R9Calc.OkAsync(await w.Dana.Client.GetAsync(PermitPolicy(p, null)), "policy without slotNo");
        Assert.Equal("part11", (string?)none["level"]);
    }

    [Fact] // R2 delta cross-org: Bravo's administrator asking slotNo 0 (and slot 1) of Alpha's permit gets the same 404 body as an unknown permit id (never the 422)
    public async Task RC3_CrossOrg_GivenAlphaPermit_WhenBravoAsksInvalidSlot_ThenUnknownId404()
    {
        var (_, p, _) = await PolicyWorldAsync("rf-c3-iso");
        var b = await BravoAsync(fx, "rf-c3-b");
        var unknown = await R5.NotFoundAsync(await b.AdminA.GetAsync(PermitPolicy(Guid.CreateVersion7(), 0)), "unknown permit, slotNo 0");
        Assert.Equal(unknown, await R5.NotFoundAsync(await b.AdminA.GetAsync(PermitPolicy(p, 0)), "Bravo asks slotNo 0 of Alpha's permit"));
        Assert.Equal(unknown, await R5.NotFoundAsync(await b.AdminA.GetAsync(PermitPolicy(p, 1)), "Bravo asks slot 1 of Alpha's permit"));
    }
}
