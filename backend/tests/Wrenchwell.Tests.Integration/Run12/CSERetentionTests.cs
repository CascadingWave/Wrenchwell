using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 security fix loop, area retention (QA30 writer E, red first; head 3b26a0b9): Compliance/Security report
/// work\dev_scratch\gate4\cse_report.md CSE-16, CSE-18, CSE-26 and the acknowledge-floor scope half of CSE-33, under the Developer rulings
/// F1061 (CSE-18/33, RS retention) and F1027 (CSE-26). Every finding was re-read on disk at the head before its test was written. QA contract
/// (each case lives here once; the Developer honours it or raises it):
/// E16a. (red) A pack content version may not declare a retention period below its own floor: layouts_v1 (period 36 / floor 36 months) then a
///       version 3 of the fixture declaring period 1 day with floor 48 months. EITHER the load is refused (any code, no new pack_default policy
///       version) OR it loads and a record closed under it is stamped no earlier than the close day + 48 months (the stamper uses max(period,
///       floor)). Today it loads and the record is stamped close day + 1 day.
/// E16b. (red, sibling: the first registration path) version 1 itself declaring period 1 day with floor 36 months: refused, or stamped no
///       earlier than close day + 36 months. The validator half is pinned by the unit twin CSERetentionRulesTests.
/// E16c. (guard, cross-org) Bravo's administrator reading the retention status of the Alpha record gets the unknown-id 404 body.
/// E18a. (red, F1061 lapse) a holder acknowledgment not joined by a proposal within 30 days lapses: Hal (retention.acknowledge_floor on all
///       sites) acknowledges 6 months; 31 days later Alex's 6-month proposal with a reason is 409 retention_acknowledgment_required and writes no
///       proposal, and Hal's new acknowledgment answers 201 (today: the proposal joins the 31-day-old acknowledgment; the new one is 409).
/// E18b. (red, F1061 re-check at join) Hal acknowledges, Hal's role assignment is revoked, then Alex's proposal is 409
///       retention_acknowledgment_required and writes no proposal (today it joins).
/// E18c. (guard, sibling) within the 30 days (29 days later) Alex's proposal joins and Bea's approval applies it; a joined proposal withdrawn by
///       Alex withdraws the acknowledgment (the RFJ2 behaviour kept).
/// E33a. (red, F1061 scope) an organization-wide acknowledgment needs retention.acknowledge_floor on ALL sites: Sid (the verb at Plant 1 only)
///       acknowledging is 403 retention_acknowledge_forbidden and writes no row (today 201).
/// E33b. (red, sibling: the proposer's own acknowledgment in ProposeAsync) Pro (records.administer on all sites, the verb at Plant 1 only)
///       proposing 6 months with a reason, no pending holder acknowledgment, is 409 retention_acknowledgment_required, nothing written (today
///       accepted as the proposer's acknowledgment). Guard: Hal (all sites) acknowledging is 201.
/// E18x. (guard, cross-org) Bravo's administrator: no Alpha acknowledgment in its list, Alpha's acknowledgment by id is the unknown-id 404,
///       Bravo's own proposal of the type is refused and Alpha's acknowledgment stays pending.
/// E26a-f. (red, F1027) a record type hidden from the caller by a visibility rule answers like an unknown type or id on every retention route,
///       not only GET /records/record-types: ProposeAsync (Alex: the hidden incident type and a permit type hidden by a visible_only rule ->
///       the unknown-type answer, no proposal), AcknowledgeFloorAsync (Hal, hidden from both: the unknown-type answer, no row), PoliciesAsync
///       (Alex: the hidden permit type's policies absent, by type filter the random-type answer), ProposalsAsync (Alex: Holly's proposal of
///       the hidden type absent), Acknowledgments (Alex: Holly's acknowledgment absent from the list, by id the unknown-id answer) and
///       PlaceHoldAsync / RecordExistsAsync (Alex: a hold on the hidden INC-0007 and a record_type_range hold on the incident type -> the
///       unknown-id / unknown-type answers, no hold; the 404-vs-200 existence oracle closed).
/// E26g. (guard, sibling) people who pass the rules keep the routes: Holly sees her acknowledgment and proposal; Pia (Supervisor) holds INC-0007.
/// E26x. (guard, cross-org) Bravo's administrator: a hold on Alpha's INC-0007 and Holly's acknowledgment by id answer the unknown-id 404.
/// Worlds: R12Prc.NowWorldAsync (fixture permit pack, cse_entry floor 12 months; IClock on the database clock) for E18/E33, R12R6.WorldAsync
/// (every shipped Safety file on at Plant 1 and Plant 2) for E26, R12Pack fixtures (layouts_v1, floor_v3_higher) for E16. Synthetic data only.
/// </summary>
public sealed class CSERetentionTests(TestDatabase fx)
{
    private const string Reason = R6Ret.ArchiveReason;

    private static async Task<(int Status, string Body)> AnswerAsync(HttpResponseMessage r) =>
        ((int)r.StatusCode, Regex.Replace(await r.Content.ReadAsStringAsync(), "\"traceId\"\\s*:\\s*\"[^\"]*\"", "\"traceId\":\"\""));

    private static async Task<string> TextAsync(HttpResponseMessage r, string what)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{what}: {(int)r.StatusCode} {text}");
        return text;
    }

    private Task<string> AckStatusAsync(Guid org, Guid ack) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM rules.retention_acknowledgment WHERE id = @a", ("a", ack)));

    private Task<long> HoldsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM rules.legal_hold");

    /// <summary>A person of a custom role (area.verb list) on all sites (<paramref name="sites"/> empty) or at the given sites.</summary>
    private async Task<R2Pack.Person> CustomAsync(R9Calc.Ctx x, string who, string[] verbs, params Guid[] sites) =>
        await R2Pack.PersonAsync(fx, x, await R4P.RoleAsync(x, verbs), who, sites);

    private static async Task AssignAsync(R9Calc.Ctx x, R2Pack.Person p, Guid role, bool allSites, params Guid[] sites) =>
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"{R2Pack.V1}/users/{p.Id}/role-assignments",
            new { roleId = role, allSites, siteIds = allSites ? null : sites, reason = "Retention duties (QA30 set-up)" }), $"{p.Name} gets a further role");

    private static readonly string[] HolderVerbs = ["records.view", "retention.acknowledge_floor"];

    // ================================================================================================ CSE-16

    private static Func<string, string> Period(string from, string to) => t =>
    {
        Assert.True(t.Contains(from, StringComparison.Ordinal), $"set-up: the fixture carries {from}");
        return t.Replace(from, to, StringComparison.Ordinal);
    };

    /// <summary>The fixture family on at Alpha (2027-02-01) with a clerk at Plant 1; the record EXC-0001 created and closed at <paramref name="closeAt"/>.</summary>
    private async Task<(R9Calc.Ctx X, Guid Record, DateOnly CloseDay)> ClosedRecordAsync(string pack, string key, DateTimeOffset closeAt)
    {
        var x = await R12Pack.OrgAsync(fx, key, Utc(2027, 2, 1, 15));
        var packId = await R12Pack.PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, packId, "on", null, "Plant 1 tracks energy control exceptions (QA30)"), "switch the fixture family on");
        var clerk = await R2Pack.ClerkAsync(fx, x, "Dana", [x.South]);
        Now = closeAt.AddHours(-1);
        var rec = R9Calc.Id(await R2Pack.CreateOkAsync(clerk.Client, R12Pack.ExceptionBody(pack, x.South, "EXC-0001"), "create EXC-0001"));
        Now = closeAt;
        await R2Pack.StatusOkAsync(x.AdminA, rec, "closed");
        return (x, rec, DateOnly.FromDateTime(closeAt.UtcDateTime));
    }

    private Task<List<string>> PackPoliciesAsync(string recordType) =>
        R12Pack.OwnerRowsAsync(fx, """
            SELECT p.version::text || '|' || p.period_value::text || '|' || p.period_unit || '|' || coalesce(p.source_floor_value::text, '') FROM rules.retention_policy p
            JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @c AND p.scope = 'pack_default' AND p.org_id IS NULL ORDER BY p.version
            """, ("c", recordType));

    /// <summary>Either the outcome is a refusal and no policy row declares a period below its floor, or the closed record's stamp is not earlier than the floor.</summary>
    private async Task RefusedOrStampedAtFloorAsync(PackFileOutcome o, string pack, List<string> policiesBefore, int floorMonths, string what, string key)
    {
        if (o.Outcome == PackFileOutcome.Refused)
        {
            Assert.Equal(policiesBefore, await PackPoliciesAsync(R12Pack.Rt(pack)));
            return;
        }

        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"{what}: loaded or refused: {R12Pack.Show(o)}");
        var (x, rec, closeDay) = await ClosedRecordAsync(pack, key, Utc(2027, 4, 10, 15));
        var stamps = await R6Ret.StampsAsync(fx, x.Org, rec);
        Assert.True(stamps.Count == 1, $"{what}: the closed record is stamped once: [{string.Join(", ", stamps)}]");
        var until = DateOnly.ParseExact(stamps[0].Split('|')[0], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        Assert.True(until >= closeDay.AddMonths(floorMonths),
            $"{what}: a period below the floor is refused or the stamp keeps the floor ({floorMonths} months from {closeDay:yyyy-MM-dd}); stamped {until:yyyy-MM-dd}; policies [{string.Join(", ", await PackPoliciesAsync(R12Pack.Rt(pack)))}]");
    }

    [Fact] // E16a (red): v1 36/36 months, then v3 declaring period 1 day with floor 48 months -> refused (no new policy version) or the record closed under it stamped >= close + 48 months (today: loads, stamped close + 1 day)
    public async Task CSE16_GivenVersionWithPeriodBelowItsFloor_WhenLoaded_ThenRefusedOrStampKeepsFloor()
    {
        var pack = R12Pack.NewCode();
        await R12Pack.LoadedAsync("layouts_v1.pack.json", pack);
        var before = await PackPoliciesAsync(R12Pack.Rt(pack));
        Assert.Equal(["1|36|month|36"], before);
        var v3 = await R12Pack.LoadAsync("floor_v3_higher.pack.json", pack, change: Period("\"period_value\": 48, \"period_unit\": \"month\"", "\"period_value\": 1, \"period_unit\": \"day\""));
        await RefusedOrStampedAtFloorAsync(v3, pack, before, 48, "v3 period 1 day under a 48-month floor", "cse16a");
    }

    [Fact] // E16b (red, sibling: first registration): v1 itself declaring period 1 day with floor 36 months -> refused (no policy) or the record closed under it stamped >= close + 36 months (today: loads, stamped close + 1 day)
    public async Task CSE16_Sibling_GivenFirstVersionWithPeriodBelowItsFloor_WhenRegistered_ThenRefusedOrStampKeepsFloor()
    {
        var pack = R12Pack.NewCode();
        var v1 = await R12Pack.LoadAsync("layouts_v1.pack.json", pack, change: Period("\"period_value\": 36, \"period_unit\": \"month\"", "\"period_value\": 1, \"period_unit\": \"day\""));
        await RefusedOrStampedAtFloorAsync(v1, pack, [], 36, "v1 period 1 day under a 36-month floor", "cse16b");
    }

    [Fact] // E16c cross-org (guard): a record of the fixture type closed in Alpha; Bravo's administrator reads its retention status -> the unknown-id 404 body
    public async Task CSE16_CrossOrg_GivenAlphaClosedRecord_WhenBravoReadsRetention_ThenUnknownId()
    {
        var pack = R12Pack.NewCode();
        await R12Pack.LoadedAsync("layouts_v1.pack.json", pack);
        var (_, rec, _) = await ClosedRecordAsync(pack, "cse16x", Utc(2027, 2, 10, 15));
        var bravo = await R12R6.BravoAsync(fx, "cse16x");
        Assert.Equal(await R12Rec.NotFoundAsync(await R6Ret.StatusAsync(bravo.AdminA, Guid.CreateVersion7()), "Bravo reads a random id's retention"),
            await R12Rec.NotFoundAsync(await R6Ret.StatusAsync(bravo.AdminA, rec), "Bravo reads Alpha's EXC-0001 retention"));
    }

    // ================================================================================================ CSE-18 / CSE-33 (F1061)

    private sealed record H(R12Prm.World W, Guid Type, R2Pack.Person Hal);

    private async Task<H> HolderWorldAsync(string key)
    {
        var w = await R12Prc.NowWorldAsync(fx, key);
        var type = await R6Ret.PermitTypeIdAsync(fx, w.Pack, R12Prm.Cse);
        var hal = await CustomAsync(w.X, "Hal", HolderVerbs); // retention.acknowledge_floor on all sites
        return new H(w, type, hal);
    }

    private static Task<HttpResponseMessage> AlexProposesAsync(H h) => R2Pack.ProposeAsync(h.W.X.AdminA, R2Pack.ProposalBody(h.Type, 6, "month", ackReason: Reason));

    [Fact] // E18a (red, F1061): Hal acknowledges 6 months; 31 days later Alex's proposal is 409 retention_acknowledgment_required (no proposal) and Hal's new acknowledgment is 201 (today: the proposal joins the lapsed acknowledgment)
    public async Task CSE18_GivenUnjoinedAcknowledgmentOlderThan30Days_WhenProposed_ThenLapsedAndNotJoined()
    {
        var h = await HolderWorldAsync("cse18a");
        var ack = R9Calc.Id(await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(h.Hal.Client, h.Type, 6, "month"), "Hal acknowledges 6 months"));
        // 31 days pass: the test clock moves and the acknowledgment's own instant is moved back alike (whichever clock the lapse reads)
        Now = Now.AddDays(31);
        await fx.SuperExecWithoutTriggersAsync("UPDATE rules.retention_acknowledgment SET acknowledged_at = acknowledged_at - interval '31 days' WHERE id = @a", ("a", ack));

        var proposals = await R6Ret.ProposalAuditsAsync(fx, h.W.X.Org);
        await R9Calc.RefusedAsync(await AlexProposesAsync(h), 409, R6Ret.AckRequired, R6Ret.AckRequiredText, "Alex proposes 31 days after Hal's acknowledgment");
        Assert.Equal(proposals, await R6Ret.ProposalAuditsAsync(fx, h.W.X.Org));
        Assert.NotEqual("applied", await AckStatusAsync(h.W.X.Org, ack));
        var again = await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(h.Hal.Client, h.Type, 6, "month"), "Hal acknowledges again after the lapse");
        Assert.Equal("pending", (string?)again["status"]);
        Assert.NotEqual("pending", await AckStatusAsync(h.W.X.Org, ack));
    }

    [Fact] // E18b (red, F1061): Hal acknowledges, Hal's role assignment is revoked, then Alex's proposal is 409 retention_acknowledgment_required and writes no proposal (today: joins the acknowledgment of a person who no longer holds the right)
    public async Task CSE18_GivenHolderRightEnded_WhenProposalJoins_ThenAcknowledgmentRequired()
    {
        var h = await HolderWorldAsync("cse18b");
        var ack = R9Calc.Id(await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(h.Hal.Client, h.Type, 6, "month"), "Hal acknowledges 6 months"));
        Now = Now.AddMinutes(10);
        var assignments = await fx.AsAppAsync(h.W.X.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.role_assignment WHERE user_id = @u AND revoked_by IS NULL", ("u", h.Hal.Id)));
        Assert.NotEmpty(assignments);
        foreach (var a in assignments)
        {
            var res = await h.W.X.AdminA.PostAsync($"{R2Pack.V1}/users/role-assignments/{a}/revoke", new { reason = "Hal moved to another department (QA30)" });
            Assert.True(res.IsSuccessStatusCode, $"revoke Hal's assignment {a}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        }

        Now = Now.AddMinutes(10);
        var proposals = await R6Ret.ProposalAuditsAsync(fx, h.W.X.Org);
        await R9Calc.RefusedAsync(await AlexProposesAsync(h), 409, R6Ret.AckRequired, R6Ret.AckRequiredText, "Alex proposes after Hal's right ended");
        Assert.Equal(proposals, await R6Ret.ProposalAuditsAsync(fx, h.W.X.Org));
        Assert.NotEqual("applied", await AckStatusAsync(h.W.X.Org, ack));
    }

    [Fact] // E18c sibling (guard): 29 days later Alex's proposal joins Hal's acknowledgment and Bea's approval applies it; a second world: a joined proposal withdrawn by Alex withdraws the acknowledgment (RFJ2 kept)
    public async Task CSE18_Sibling_GivenAcknowledgmentWithin30Days_WhenJoinedApprovedOrWithdrawn_ThenAppliedOrWithdrawn()
    {
        var h = await HolderWorldAsync("cse18c");
        var ack = R9Calc.Id(await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(h.Hal.Client, h.Type, 6, "month"), "Hal acknowledges 6 months"));
        Now = Now.AddDays(29);
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await AlexProposesAsync(h), "Alex proposes 29 days later (joins)"));
        await R9Calc.OkAsync(await R2Pack.ApproveProposalAsync(h.W.X.AdminB, proposal), "Bea approves");
        Assert.Equal("applied", await AckStatusAsync(h.W.X.Org, ack));

        var g = await HolderWorldAsync("cse18w");
        var ack2 = R9Calc.Id(await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(g.Hal.Client, g.Type, 6, "month"), "Hal acknowledges (second world)"));
        var p2 = R9Calc.Id(await R9Calc.OkAsync(await AlexProposesAsync(g), "Alex proposes (joins)"));
        var res = await R9Calc.OpPostAsync(g.W.X.AdminA, $"{R2Pack.Proposals}/{p2}/withdraw", new { reason = "Proposal withdrawn after review (QA30)" });
        Assert.True(res.IsSuccessStatusCode, $"Alex withdraws: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("withdrawn", await AckStatusAsync(g.W.X.Org, ack2));
    }

    [Fact] // E33a (red, F1061): Sid holds retention.acknowledge_floor at Plant 1 only; the organization-wide acknowledgment is 403 retention_acknowledge_forbidden and writes no row (today 201)
    public async Task CSE33_GivenAcknowledgeFloorAtOneSiteOnly_WhenAcknowledged_ThenForbidden()
    {
        var h = await HolderWorldAsync("cse33a");
        var sid = await CustomAsync(h.W.X, "Sid", HolderVerbs, h.W.X.South);
        var seq = await R12R6.SeqAsync(fx, h.W.X.Org);
        await R9Calc.RefusedAsync(await R6Ret.AcknowledgeAsync(sid.Client, h.Type, 6, "month"), 403, R6Ret.AckForbidden, R6Ret.AckForbiddenText, "Sid (the verb at Plant 1 only) acknowledges");
        Assert.Equal(0L, await R6Ret.AckRowsAsync(fx, h.W.X.Org, h.Type));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, h.W.X.Org, R12R6.FloorAcknowledged));
        Assert.True((await R12R6.AuditSinceAsync(fx, h.W.X.Org, seq)).All(a => !a.Contains(R12R6.FloorAcknowledged, StringComparison.Ordinal)), "no acknowledgment audit row");
    }

    [Fact] // E33b (red, sibling: the proposer's own acknowledgment): Pro (records.administer on all sites, the verb at Plant 1 only) proposes 6 months with a reason -> 409 retention_acknowledgment_required, nothing written (today accepted); guard: Hal (all sites) acknowledges -> 201
    public async Task CSE33_Sibling_GivenProposerWithVerbAtOneSite_WhenProposesShorter_ThenAcknowledgmentRequired()
    {
        var h = await HolderWorldAsync("cse33b");
        var pro = await CustomAsync(h.W.X, "Pro", ["records.view", "records.administer"]);
        await AssignAsync(h.W.X, pro, await R4P.RoleAsync(h.W.X, "retention.acknowledge_floor"), false, h.W.X.South);
        var proposals = await R6Ret.ProposalAuditsAsync(fx, h.W.X.Org);
        await R9Calc.RefusedAsync(await R2Pack.ProposeAsync(pro.Client, R2Pack.ProposalBody(h.Type, 6, "month", ackReason: Reason)), 409, R6Ret.AckRequired, R6Ret.AckRequiredText,
            "Pro (the verb at Plant 1 only) proposes 6 months with a reason");
        Assert.Equal(proposals, await R6Ret.ProposalAuditsAsync(fx, h.W.X.Org));
        Assert.Equal(0L, await R6Ret.AckRowsAsync(fx, h.W.X.Org, h.Type));

        var ok = await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(h.Hal.Client, h.Type, 6, "month"), "guard: Hal (the verb on all sites) acknowledges");
        Assert.Equal("pending", (string?)ok["status"]);
    }

    [Fact] // E18x cross-org (guard): Bravo's administrator: no Alpha acknowledgment listed, Alpha's acknowledgment by id is the unknown-id 404, Bravo's own proposal of the type is refused, Alpha's acknowledgment stays pending
    public async Task CSE18_CrossOrg_GivenBravo_WhenReadsAndProposes_ThenUnknownAndAlphaPending()
    {
        var h = await HolderWorldAsync("cse18x");
        var ack = R9Calc.Id(await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(h.Hal.Client, h.Type, 6, "month"), "Hal acknowledges"));
        var bravo = await R12R6.BravoAsync(fx, "cse18x");
        Assert.DoesNotContain(ack.ToString(), await TextAsync(await bravo.AdminA.GetAsync(R6Ret.Acknowledgments), "Bravo lists acknowledgments"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(await AnswerAsync(await bravo.AdminA.GetAsync($"{R6Ret.Acknowledgments}/{Guid.CreateVersion7()}")),
            await AnswerAsync(await bravo.AdminA.GetAsync($"{R6Ret.Acknowledgments}/{ack}")));
        var res = await R2Pack.ProposeAsync(bravo.AdminA, R2Pack.ProposalBody(h.Type, 6, "month", ackReason: Reason));
        Assert.False(res.IsSuccessStatusCode, $"Bravo's proposal of the Alpha-only pack type is refused: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("pending", await AckStatusAsync(h.W.X.Org, ack));
    }

    // ================================================================================================ CSE-26 (F1027)

    private sealed record V(R12R6.World W, Guid Incident, Guid Inc7, Guid Permit, string PermitCode, R2Pack.Person Holly, R2Pack.Person Hal);

    /// <summary>
    /// R12R6 world; INC-0007 by Dana at Plant 2; the shipped cse_entry permit type made visible only to Holly's custom role (records.view,
    /// records.administer, retention.acknowledge_floor, all sites) by a visible_only rule; Hal (records.view, retention.acknowledge_floor, all
    /// sites) passes neither the incident rule nor the permit rule; Alex (Administrator, no template) passes neither.
    /// </summary>
    private async Task<V> HiddenWorldAsync(string key)
    {
        var w = await R12R6.WorldAsync(fx, key);
        var incident = await R12Pack.OwnerAsync<Guid>(fx, "SELECT id FROM rules.record_type WHERE code = @c", ("c", R12R6.Incident));
        var permit = await R6Ret.PermitTypeIdAsync(fx, "safety_permits", R12Prm.Cse);
        var permitCode = await R12Pack.OwnerAsync<string>(fx, "SELECT code FROM rules.record_type WHERE id = @t", ("t", permit));
        var visRole = await R4P.RoleAsync(w.X, "records.view", "records.administer", "retention.acknowledge_floor");
        var holly = await R2Pack.PersonAsync(fx, w.X, visRole, "Holly");
        var hal = await CustomAsync(w.X, "Hal", HolderVerbs);
        await R4P.RuleOkAsync(w.Alex, "record_type", permitCode, null, visRole, "visible_only");
        Now = R6Inc.Created;
        var inc = await R6Inc.IncidentAsync(w.Dana.Client, w.Plant2);
        Now = R12R6.Nyc(2027, 5, 13, 11);
        return new V(w, incident, inc, permit, permitCode, holly, hal);
    }

    [Fact] // E26a (red): Alex proposes for the hidden incident type and for the permit type hidden by a visible_only rule -> each the unknown-type answer, no proposal (today 200 and 409)
    public async Task CSE26_GivenHiddenType_WhenAlexProposes_ThenUnknownTypeAnswer()
    {
        var v = await HiddenWorldAsync("cse26a");
        var unknown = await AnswerAsync(await R2Pack.ProposeAsync(v.W.Alex, R2Pack.ProposalBody(Guid.CreateVersion7(), 24, "month")));
        var proposals = await R6Ret.ProposalAuditsAsync(fx, v.W.Org);
        Assert.Equal(unknown, await AnswerAsync(await R2Pack.ProposeAsync(v.W.Alex, R2Pack.ProposalBody(v.Incident, 24, "month"))));
        Assert.Equal(unknown, await AnswerAsync(await R2Pack.ProposeAsync(v.W.Alex, R2Pack.ProposalBody(v.Permit, 6, "month", ackReason: Reason))));
        Assert.Equal(proposals, await R6Ret.ProposalAuditsAsync(fx, v.W.Org));
    }

    [Fact] // E26b (red): Hal (the verb on all sites, hidden from both types) acknowledges for the incident type and for the hidden permit type -> each the unknown-type answer, no row (today 422 "not shorter than a source floor" and 201)
    public async Task CSE26_GivenHiddenType_WhenHolderAcknowledges_ThenUnknownTypeAnswer()
    {
        var v = await HiddenWorldAsync("cse26b");
        var unknown = await AnswerAsync(await R6Ret.AcknowledgeAsync(v.Hal.Client, Guid.CreateVersion7(), 6, "month"));
        Assert.Equal(unknown, await AnswerAsync(await R6Ret.AcknowledgeAsync(v.Hal.Client, v.Incident, 6, "month")));
        Assert.Equal(unknown, await AnswerAsync(await R6Ret.AcknowledgeAsync(v.Hal.Client, v.Permit, 6, "month")));
        Assert.Equal(0L, await R6Ret.AckRowsAsync(fx, v.W.Org, v.Permit));
        Assert.Equal(0L, await R6Ret.AckRowsAsync(fx, v.W.Org, v.Incident));
    }

    [Fact] // E26c (red): Alex's GET /records/policies omits the hidden permit type, and filtered by its id answers as a random type id (today: its pack default policies)
    public async Task CSE26_GivenHiddenType_WhenAlexListsPolicies_ThenAbsent()
    {
        var v = await HiddenWorldAsync("cse26c");
        var mine = await TextAsync(await v.Holly.Client.GetAsync($"{R2Pack.V1}/records/policies?recordTypeId={v.Permit}"), "set-up premise: Holly lists the permit type's policies");
        Assert.Contains(v.PermitCode, mine, StringComparison.Ordinal);
        Assert.DoesNotContain(v.PermitCode, await TextAsync(await v.W.Alex.GetAsync($"{R2Pack.V1}/records/policies"), "Alex lists policies"), StringComparison.Ordinal);
        Assert.Equal(await AnswerAsync(await v.W.Alex.GetAsync($"{R2Pack.V1}/records/policies?recordTypeId={Guid.CreateVersion7()}")),
            await AnswerAsync(await v.W.Alex.GetAsync($"{R2Pack.V1}/records/policies?recordTypeId={v.Permit}")));
    }

    [Fact] // E26d (red): Holly acknowledges and proposes 6 months for the hidden permit type; Alex's GET /records/proposals does not list it (today listed with the type name)
    public async Task CSE26_GivenHiddenTypeProposal_WhenAlexListsProposals_ThenAbsent()
    {
        var v = await HiddenWorldAsync("cse26d");
        await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(v.Holly.Client, v.Permit, 6, "month"), "Holly acknowledges");
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.ProposeAsync(v.Holly.Client, R2Pack.ProposalBody(v.Permit, 6, "month", ackReason: Reason)), "Holly proposes"));
        Assert.Contains(proposal.ToString(), await TextAsync(await v.Holly.Client.GetAsync(R2Pack.Proposals), "guard: Holly lists proposals"), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(proposal.ToString(), await TextAsync(await v.W.Alex.GetAsync(R2Pack.Proposals), "Alex lists proposals"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // E26e (red): Holly's acknowledgment of the hidden permit type is absent from Alex's GET /records/retention/acknowledgments (also by type code) and by id answers the unknown-id body (today listed and 200)
    public async Task CSE26_GivenHiddenTypeAcknowledgment_WhenAlexReads_ThenAbsentAndUnknownId()
    {
        var v = await HiddenWorldAsync("cse26e");
        var ack = R9Calc.Id(await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(v.Holly.Client, v.Permit, 6, "month"), "Holly acknowledges"));
        Assert.Contains(ack.ToString(), await TextAsync(await v.Holly.Client.GetAsync(R6Ret.Acknowledgments), "guard: Holly lists acknowledgments"), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ack.ToString(), await TextAsync(await v.W.Alex.GetAsync(R6Ret.Acknowledgments), "Alex lists acknowledgments"), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ack.ToString(), await TextAsync(await v.W.Alex.GetAsync($"{R6Ret.Acknowledgments}?recordType={v.PermitCode}"), "Alex lists by type"),
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(await AnswerAsync(await v.W.Alex.GetAsync($"{R6Ret.Acknowledgments}/{Guid.CreateVersion7()}")),
            await AnswerAsync(await v.W.Alex.GetAsync($"{R6Ret.Acknowledgments}/{ack}")));
    }

    [Fact] // E26f (red): Alex places a record hold on the hidden INC-0007 and a record_type_range hold on the incident type -> the unknown-id and unknown-type answers, no hold (today 200: a 404-vs-200 existence oracle)
    public async Task CSE26_GivenHiddenIncident_WhenAlexPlacesHolds_ThenUnknownAnswersNoHold()
    {
        var v = await HiddenWorldAsync("cse26f");
        var holds = await HoldsAsync(v.W.Org);
        Assert.Equal(await AnswerAsync(await R6Ret.HoldAsync(v.W.Alex, Guid.CreateVersion7())), await AnswerAsync(await R6Ret.HoldAsync(v.W.Alex, v.Inc7)));
        static Task<HttpResponseMessage> RangeAsync(ApiClient c, Guid type) =>
            R9Calc.OpPostAsync(c, R2Pack.Holds, new { scopeKind = "record_type_range", scopeRecordTypeId = type, scopeRecordId = (Guid?)null, reason = "Litigation hold (QA30)" });
        Assert.Equal(await AnswerAsync(await RangeAsync(v.W.Alex, Guid.CreateVersion7())), await AnswerAsync(await RangeAsync(v.W.Alex, v.Incident)));
        Assert.Equal(holds, await HoldsAsync(v.W.Org));
    }

    [Fact] // E26g sibling (guard): Pia (Supervisor, passes the incident rule, records.administer on all sites) holds INC-0007 (2xx); Holly reads her acknowledgment by id (200)
    public async Task CSE26_Sibling_GivenPeoplePassingTheRules_WhenTheyUseTheRoutes_ThenAnswered()
    {
        var v = await HiddenWorldAsync("cse26g");
        var pia = await R2Pack.BaselinePersonAsync(fx, v.W.X, BaselineRoles.Supervisor, "Pia", v.W.Plant1, v.W.Plant2);
        await AssignAsync(v.W.X, pia, await R4P.RoleAsync(v.W.X, "records.view", "records.administer"), true);
        await R9Calc.OkAsync(await R6Ret.HoldAsync(pia.Client, v.Inc7), "Pia holds INC-0007");
        var ack = R9Calc.Id(await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(v.Holly.Client, v.Permit, 6, "month"), "Holly acknowledges"));
        await TextAsync(await v.Holly.Client.GetAsync($"{R6Ret.Acknowledgments}/{ack}"), "Holly reads her acknowledgment");
    }

    [Fact] // E26x cross-org (guard): Bravo's administrator: a hold on Alpha's INC-0007 and Holly's acknowledgment by id answer the unknown-id 404; no hold in Alpha
    public async Task CSE26_CrossOrg_GivenBravo_WhenHoldsAndReadsAlpha_ThenUnknownId()
    {
        var v = await HiddenWorldAsync("cse26x");
        var ack = R9Calc.Id(await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(v.Holly.Client, v.Permit, 6, "month"), "Holly acknowledges"));
        var bravo = await R12R6.BravoAsync(fx, "cse26x");
        var holds = await HoldsAsync(v.W.Org);
        Assert.Equal(await R12Rec.NotFoundAsync(await R6Ret.HoldAsync(bravo.AdminA, Guid.CreateVersion7()), "Bravo holds a random id"),
            await R12Rec.NotFoundAsync(await R6Ret.HoldAsync(bravo.AdminA, v.Inc7), "Bravo holds Alpha's INC-0007"));
        Assert.Equal(await AnswerAsync(await bravo.AdminA.GetAsync($"{R6Ret.Acknowledgments}/{Guid.CreateVersion7()}")),
            await AnswerAsync(await bravo.AdminA.GetAsync($"{R6Ret.Acknowledgments}/{ack}")));
        Assert.Equal(holds, await HoldsAsync(v.W.Org));
        Assert.Equal(HttpStatusCode.OK, (await v.Holly.Client.GetAsync($"{R6Ret.Acknowledgments}/{ack}")).StatusCode);
    }
}
