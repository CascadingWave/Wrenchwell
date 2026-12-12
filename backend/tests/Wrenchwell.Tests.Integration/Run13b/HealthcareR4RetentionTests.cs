using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R4, HCF-39 (retention: keep by default, a licensee period needs its own typed source for every basis, legal hold, no user delete;
/// spec 2.5; HR26; RC12; F1524, RS-12). Red first: the record types and the require_source rule are R4.
/// CONTRACT: HR4 L1 and L6. QA alignment (R4 review, disclosed): record types are platform-wide (rules.record_type has no org_id), so a
/// type id is never a foreign object; the isolation pinned is another organization's PROPOSAL (approve and withdraw are the unknown-id 404).
/// </summary>
public sealed class HealthcareR4RetentionTests(TestDatabase fx)
{
    private static Dictionary<string, object?> Proposal(Guid type, string basis, string? source)
    {
        var body = R2Pack.ProposalBody(type, 10, "year", basis: basis);
        body["sourceCitation"] = source;
        return body;
    }

    private Task<long> HcfPoliciesAsync(Guid org) =>
        fx.CountAsync(org, "SELECT count(*) FROM rules.retention_policy p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code LIKE 'hcf\\_%'");

    [Fact] // HCF-39-AC1: with the pack on, no retention policy exists for any hcf type (the default is keep); no shipped retention_policies item names an hcf type
    public async Task HCF39_AC1_GivenPackOn_ThenNoPolicyForHcfTypes()
    {
        var r = await R4WorldAsync(fx, "39a1");
        Assert.Equal(0L, await HcfPoliciesAsync(r.Org));
        Assert.DoesNotContain(Items(Root(), "retention_policies"), p => p.ToJsonString().Contains("hcf_", StringComparison.Ordinal));
        Assert.NotEqual(Guid.Empty, await R2Pack.TypeIdAsync(fx, r.Org, AgencyInspection)); // the R4 type exists (red until 1.0.3)
    }

    [Theory] // HCF-39-AC2 / RC12: for every basis, a period for hcf_agency_inspection with an empty source is 422 errors.sourceCitation "Type the source of this period."; nothing proposed
    [InlineData("company_policy")]
    [InlineData("contract")]
    [InlineData("regulation")]
    public async Task HCF39_AC2_GivenBlankSource_WhenProposed_Then422ForEveryBasis(string basis)
    {
        var r = await R4WorldAsync(fx, "39b" + basis[..3]);
        var type = await R2Pack.TypeIdAsync(fx, r.Org, AgencyInspection);
        var before = await fx.CountAsync(r.Org, "SELECT count(*) FROM audit.audit_event WHERE action LIKE 'retention.%'");
        foreach (var blank in new string?[] { null, "   " })
        {
            var body = await R9Calc.RefusedAsync(await R2Pack.ProposeAsync(r.Admin, Proposal(type, basis, blank)), 422, null, null, $"basis {basis} with source '{blank}'");
            Assert.True(NamesError(body, "sourceCitation") && body.Contains(SourceText, StringComparison.Ordinal), $"errors.sourceCitation with the text: {body}");
        }

        Assert.Equal(before, await fx.CountAsync(r.Org, "SELECT count(*) FROM audit.audit_event WHERE action LIKE 'retention.%'"));
    }

    [Fact] // HCF-39-AC2: "Facility records policy RP-4" typed: proposed by Dana, active only after Ines (a second administrator) approves; Dana approving her own is refused
    public async Task HCF39_AC2_GivenTypedSource_WhenProposedAndApproved_ThenActive()
    {
        var r = await R4WorldAsync(fx, "39a2");
        var type = await R2Pack.TypeIdAsync(fx, r.Org, AgencyInspection);
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.ProposeAsync(r.Admin, Proposal(type, "company_policy", "Facility records policy RP-4")), "propose with a typed source"));
        Assert.Equal(0L, await HcfPoliciesAsync(r.Org));
        Assert.False((await R2Pack.ApproveProposalAsync(r.Admin, proposal)).IsSuccessStatusCode, "the proposer cannot approve");
        await R9Calc.OkAsync(await R2Pack.ApproveProposalAsync(r.W.Ines, proposal), "Ines approves");
        Assert.Equal(1L, await HcfPoliciesAsync(r.Org));
    }

    [Fact] // HCF-39 control: a non-Healthcare type keeps the built rule (company_policy without a source is accepted); the new check is scoped to types flagged require_source
    public async Task HCF39_GivenOtherType_WhenBlankSourceCompanyPolicy_ThenAccepted()
    {
        var r = await R4WorldAsync(fx, "39ot");
        var other = await fx.AsAppAsync(r.Org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT t.id FROM rules.record_type t WHERE t.code NOT LIKE 'hcf\_%' AND (to_jsonb(t)->>'pack_code') IS NULL ORDER BY t.code LIMIT 1
            """));
        var res = await R2Pack.ProposeAsync(r.Admin, Proposal(other, "company_policy", null));
        Assert.True(res.IsSuccessStatusCode, $"a core type keeps the regulation-only source rule: {(int)res.StatusCode} {await TextAsync(res)}");
    }

    [Fact] // HCF-39-AC3: a legal hold on an agency record is placed by a person and audited with actor and reason; the record stays readable
    public async Task HCF39_AC3_GivenLegalHold_ThenRecordedAndKept()
    {
        var r = await R4WorldAsync(fx, "39a3");
        var id = await FiledAgencyAsync(fx, r, await CertificateAsync(fx, r.W));
        await R9Calc.OkAsync(await R6Ret.HoldAsync(r.Admin, id, "Claim pending (synthetic)"), "Dana places a hold");
        Assert.True(await fx.CountAsync(r.Org, "SELECT count(*) FROM audit.audit_event WHERE action LIKE '%hold%' AND new_value::text LIKE '%Claim pending%'") >= 1, "the hold and its reason are audited");
        await R9Calc.OkAsync(await r.Hannah.Client.GetAsync($"{PackRecords}/{id}"), "the held record stays readable");
    }

    [Fact] // HCF-39-AC4: DELETE on the record route answers 404 or 405 and the record remains; a direct DELETE as the application role is refused (no grant, or the delete guard)
    public async Task HCF39_AC4_GivenRecordInPeriod_WhenDeleted_ThenNoRouteNoGrant()
    {
        var r = await R4WorldAsync(fx, "39a4");
        var id = await FiledAgencyAsync(fx, r, await CertificateAsync(fx, r.W));
        var res = await r.Admin.DeleteAsync($"{PackRecords}/{id}", ApiClient.Op(Guid.NewGuid().ToString()));
        Assert.True(res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"no DELETE route: {(int)res.StatusCode}");
        var ex = await fx.AsAppAsync(r.Org, c => Sql.RaisesAsync(c, "DELETE FROM app.pack_record WHERE id = @r", ("r", id)));
        Assert.True(ex.SqlState is "42501" or "WW002", $"the app role cannot delete: {ex.SqlState} {ex.MessageText}");
        Assert.Equal(1L, await fx.CountAsync(r.Org, "SELECT count(*) FROM app.pack_record WHERE id = @r", ("r", id)));
    }

    [Fact] // HCF-39 spec 2.5 (access log retention): the application role holds no DELETE or UPDATE on the audit table
    public async Task HCF39_GivenAuditTable_ThenNoDeleteGrant()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.False(await Sql.ScalarAsync<bool>(owner, "SELECT has_table_privilege('ww_app', 'audit.audit_event', 'DELETE')"));
        Assert.False(await Sql.ScalarAsync<bool>(owner, "SELECT has_table_privilege('ww_app', 'audit.audit_event', 'UPDATE')"));
    }

    // QA alignment (R4 review, disclosed; test-side): rules.record_type is platform-wide (no org_id), so Alpha's type id IS Bravo's type id and
    // "proposing for Alpha's record type" is Bravo's own proposal, not a foreign object; the isolation tested is Alpha's PROPOSAL (approve and
    // withdraw by Bravo are the unknown-id 404, nothing changes in Alpha)
    [Fact] // HCF-39-AC5: Bravo approving or withdrawing Alpha's proposal is the unknown-id 404 and Alpha's proposal stays pending; NC1 Alpha proposes; NC2 Bravo proposes for the same (platform) type in its own organization
    public async Task HCF39_AC5_GivenBravo_WhenApprovingOrWithdrawingAlphaProposal_Then404()
    {
        var r = await R4WorldAsync(fx, "39a5");
        var b = await BravoR4Async(fx, "39a5");
        var alphaType = await R2Pack.TypeIdAsync(fx, r.Org, AgencyInspection);
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.ProposeAsync(r.Admin, Proposal(alphaType, "company_policy", "Facility records policy RP-4")), "NC1"));
        var seq = await R12Rec.SeqAsync(fx, r.Org);
        await SameNotFoundAsync(() => R2Pack.ApproveProposalAsync(b.W.Ines, Guid.CreateVersion7()), () => R2Pack.ApproveProposalAsync(b.W.Ines, proposal), "Bravo approves Alpha's proposal");
        Task<HttpResponseMessage> Withdraw(Guid id) => R9Calc.OpPostAsync(b.Admin, $"{Proposals}/{id}/withdraw", new { reason = "Withdrawn by Bravo (QA)" });
        await SameNotFoundAsync(() => Withdraw(Guid.CreateVersion7()), () => Withdraw(proposal), "Bravo withdraws Alpha's proposal");
        Assert.Equal(0L, await AlphaWritesAsync(fx, r.Org, seq));
        Assert.Equal(0L, await HcfPoliciesAsync(r.Org));
        await R9Calc.OkAsync(await R2Pack.ProposeAsync(b.Admin, Proposal(alphaType, "company_policy", "Bravo records policy")), "NC2");
    }

    [Fact] // HCF-39-AC6: the proposal sent twice with OP-31 is one proposal; two administrators approving at once: one wins, the other 409
    public async Task HCF39_AC6_GivenReplayAndTwoApprovers_ThenOneProposalOneApproval()
    {
        var r = await R4WorldAsync(fx, "39a6");
        var type = await R2Pack.TypeIdAsync(fx, r.Org, AgencyInspection);
        var op = Guid.NewGuid().ToString();
        var first = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.ProposeAsync(r.Admin, Proposal(type, "company_policy", "Facility records policy RP-4"), op), "propose"));
        var again = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.ProposeAsync(r.Admin, Proposal(type, "company_policy", "Facility records policy RP-4"), op), "replay"));
        Assert.Equal(first, again);
        var third = await R4P.BaselineAsync(fx, r.W.X, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Administrator, "AdminC");
        var answers = await Task.WhenAll(R2Pack.ApproveProposalAsync(r.W.Ines, first), R2Pack.ApproveProposalAsync(third.Client, first));
        Assert.Single(answers, a => a.IsSuccessStatusCode);
        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(1L, await HcfPoliciesAsync(r.Org));
    }
}
