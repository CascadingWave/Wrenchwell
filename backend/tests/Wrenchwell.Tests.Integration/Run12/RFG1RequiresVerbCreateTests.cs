using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster G item 1 (QA25, red first; head 9ffcec86): work\fixitems_r5.txt item 1 (MEDIUM Confirmed, RS roles / regulated
/// record) under ruling F881. The procedure header's field removal_exception_defined is marked requires_verb approve in the layout (S16); today
/// the verb is checked only on an edit (CheckLayoutValuesAsync runs with before = null at create), so a holder of pack_records.create WITHOUT
/// approve can create an energy_control_procedure record with the flag already true. QA contract (each lives here once; the Developer honours it
/// or raises it):
/// G1a. POST /pack-records (the public create route) treats "before" as empty: any requires_verb field sent non-empty needs that verb at the
///      record's site. Marcus (pack_records.create and edit, no approve) creating an energy_control_procedure record with
///      removal_exception_defined "true" is refused 403 <c>forbidden</c> (the existing EnsureAsync refusal, "You cannot do this to pack records at
///      this site."), nothing is created (no record, no records.packrecord.created) and exactly one refusal audit row is written (the API
///      pipeline's security.access_denied). A replay with the same X-Client-Operation-Id is refused the same way and creates nothing.
/// G1b. The same create WITHOUT the field (absent) by Marcus is 201 (the flag is the only protected value); the create WITH the field by
///      Pia (pack_records view, create, edit and approve at Plant 1; administrator A does not hold approve) is 201 and keeps the value.
/// G1c. The internal procedure copy (ProcedureHeaders.CopyAsync -> PackRecordService.CreateAsync, a new revision's header copies the approved
///      one) still works for an editor without approve: Marcus drafts revision 2 of a procedure whose approved header carries the flag (set by
///      Pia, a holder of pack_records.approve at Plant 1) and the new header carries removal_exception_defined "true". The copy path's bypass is an internal flag no route can
///      set: extra top-level keys in the public create body (internalCopy, copy, isCopy, fromCopy, bypassRequiresVerb, skipRequiresVerb,
///      internal) change nothing - Marcus is still refused 403 (structural twin: Run12RoundR6GTests pins CreatePackRecord's six properties).
/// G1d. Cross-organization: Bravo's administrator creating the flagged record at Alpha's site gets the same answer as an
///      unknown site id and nothing is created in Alpha.
/// Synthetic data only; R12Proc library world (Plant 1 = x.South, America/Chicago); fixed dates through R9Clk.
/// </summary>
public sealed class RFG1RequiresVerbCreateTests(TestDatabase fx)
{
    private const string HeaderType = R12Proc.Kind; // energy_control_procedure
    private const string Flag = "removal_exception_defined";
    private const string Forbidden = "forbidden";
    private const string ForbiddenText = "You cannot do this to pack records at this site.";
    private const string AccessDenied = "security.access_denied";
    private const string PackCreated = "records.packrecord.created";

    private static Dictionary<string, object?> Body(Guid site, string identifier, bool withFlag, Action<Dictionary<string, object?>>? extra = null)
    {
        var fields = new Dictionary<string, object?> { ["identifier"] = identifier, ["intended_use"] = "Press service (QA synthetic)" };
        if (withFlag) fields[Flag] = "true";
        var body = R2Pack.RecordBody(HeaderType, site, identifier + " header (QA)", fields);
        extra?.Invoke(body);
        return body;
    }

    private static readonly string[] ApproverVerbs = ["pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.approve"];

    /// <summary>Pia: pack_records view, create, edit and approve at Plant 1 (a holder of the protected attribute's verb).</summary>
    private Task<R2Pack.Person> PiaAsync(R12Proc.Lib l) => R4P.PersonAsync(fx, l.X, "Pia", [l.X.South], ApproverVerbs);

    private Task<long> HeadersAsync(Guid org) => fx.CountAsync(org,
        "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @c", ("c", HeaderType));

    private Task<List<string>> SinceAsync(Guid org, long seq) => R12Rec.AuditSinceAsync(fx, org, seq);

    private static async Task<string> ShapeAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        text = Regex.Replace(text, "\"traceId\"\\s*:\\s*\"[^\"]*\",?", string.Empty);
        return $"{(int)res.StatusCode} {text}";
    }

    /// <summary>G1a: refused 403 forbidden; nothing created; exactly one security.access_denied row and no records.packrecord.created after <paramref name="seq"/>.</summary>
    private async Task RefusedNothingCreatedAsync(R9Calc.Ctx x, HttpResponseMessage res, long headersBefore, long seq, string what)
    {
        await R9Calc.RefusedAsync(res, 403, Forbidden, ForbiddenText, what);
        Assert.Equal(headersBefore, await HeadersAsync(x.Org));
        var rows = await SinceAsync(x.Org, seq);
        Assert.True(rows.Count(r => r.StartsWith(AccessDenied + "|", StringComparison.Ordinal)) == 1, $"{what}: exactly one {AccessDenied} row: {string.Join(" || ", rows)}");
        Assert.DoesNotContain(rows, r => r.StartsWith(PackCreated + "|", StringComparison.Ordinal));
    }

    // ================================================================================= G1a (red)

    [Fact] // G1a (red): Marcus (create, no approve) creates a procedure header with removal_exception_defined true -> 403 forbidden, nothing created, one refusal row (today 201)
    public async Task G1_GivenCreatorWithoutApprove_WhenHeaderCreatedWithFlag_Then403NothingCreated()
    {
        var l = await R12Proc.LibAsync(fx, "rfg1a");
        var before = await HeadersAsync(l.X.Org);
        var seq = await R12Rec.SeqAsync(fx, l.X.Org);
        await RefusedNothingCreatedAsync(l.X, await R2Pack.CreateAsync(l.Marcus.Client, Body(l.X.South, "QA-G1A", withFlag: true)), before, seq, "a flagged header by a non-approver");
    }

    [Fact] // G1a replay (red): the refused create sent twice with one X-Client-Operation-Id -> both 403, nothing created, one refusal row per attempt (today 201 then the replay)
    public async Task G1_GivenRefusedCreate_WhenReplayedWithSameOperation_ThenStillRefused()
    {
        var l = await R12Proc.LibAsync(fx, "rfg1r");
        var op = Guid.NewGuid().ToString();
        var before = await HeadersAsync(l.X.Org);
        var seq = await R12Rec.SeqAsync(fx, l.X.Org);
        await RefusedNothingCreatedAsync(l.X, await R2Pack.CreateAsync(l.Marcus.Client, Body(l.X.South, "QA-G1R", withFlag: true), op), before, seq, "first attempt");
        var seq2 = await R12Rec.SeqAsync(fx, l.X.Org);
        await RefusedNothingCreatedAsync(l.X, await R2Pack.CreateAsync(l.Marcus.Client, Body(l.X.South, "QA-G1R", withFlag: true), op), before, seq2, "the replay");
    }

    [Fact] // G1c (red): extra top-level keys naming an internal copy or bypass in the public create body change nothing: Marcus is still 403, nothing created (today 201)
    public async Task G1_GivenBypassKeysInRouteBody_WhenNonApproverCreates_ThenStillRefused()
    {
        var l = await R12Proc.LibAsync(fx, "rfg1k");
        var before = await HeadersAsync(l.X.Org);
        var seq = await R12Rec.SeqAsync(fx, l.X.Org);
        var body = Body(l.X.South, "QA-G1K", withFlag: true, b =>
        {
            foreach (var k in new[] { "internalCopy", "copy", "isCopy", "fromCopy", "bypassRequiresVerb", "skipRequiresVerb", "internal" }) b[k] = true;
        });
        await RefusedNothingCreatedAsync(l.X, await R2Pack.CreateAsync(l.Marcus.Client, body), before, seq, "a flagged header with bypass keys in the body");
    }

    // ================================================================================= G1b siblings (guards)

    [Fact] // G1b sibling (guard): Marcus creates the same header without the flag -> 201 (the flag is the only protected value)
    public async Task G1_Sibling_GivenCreatorWithoutApprove_WhenHeaderCreatedWithoutFlag_Then201()
    {
        var l = await R12Proc.LibAsync(fx, "rfg1s");
        var made = await R12Rec.CreatedAsync(await R2Pack.CreateAsync(l.Marcus.Client, Body(l.X.South, "QA-G1S", withFlag: false)), "an unflagged header by a non-approver");
        Assert.NotEqual("true", R9Calc.S(made["fields"], Flag));
    }

    [Fact] // G1b sibling (guard): Pia (holds pack_records.approve at Plant 1) creates the flagged header -> 201 and the value kept
    public async Task G1_Sibling_GivenApprover_WhenHeaderCreatedWithFlag_Then201AndKept()
    {
        var l = await R12Proc.LibAsync(fx, "rfg1o");
        var pia = await PiaAsync(l);
        var made = await R12Rec.CreatedAsync(await R2Pack.CreateAsync(pia.Client, Body(l.X.South, "QA-G1O", withFlag: true)), "a flagged header by an approver");
        Assert.Equal("true", R9Calc.S((await R2Pack.GetAsync(pia.Client, R9Calc.Id(made)))["fields"], Flag));
    }

    [Fact] // G1c sibling (guard): LOTO-G1C approved with the flag on its header (set by administrator A); Marcus (no approve) drafts revision 2 -> 201 and the copied header carries removal_exception_defined true
    public async Task G1_Sibling_GivenFlaggedApprovedHeader_WhenEditorDraftsNextRevision_ThenCopyKeepsFlag()
    {
        var l = await R12Proc.LibAsync(fx, "rfg1c");
        var pia = await PiaAsync(l);
        Now = R12Proc.Apr1.AddDays(-1);
        var p = await R12Proc.CreateOkAsync(l.Marcus.Client, l.X.South, "LOTO-G1C");
        await R12Proc.CompleteAsync(l, p, "LOTO-G1C");
        await R9Calc.OkAsync(await R12Proc.PatchHeaderAsync(pia.Client, p.Header, new() { [Flag] = "true" }), "Pia records the removal exception on the header");
        Now = R12Proc.Apr1;
        await R9Calc.OkAsync(await R12Proc.ApproveAsync(fx, l.Dana.Client, p.Doc, 1), "Dana approves revision 1");
        Now = R12Proc.Apr10;
        var (no, header2) = await R12Proc.DraftAsync(l, p.Doc);
        Assert.Equal(2, no);
        Assert.Equal("true", R9Calc.S((await R2Pack.GetAsync(l.Marcus.Client, header2))["fields"], Flag));
    }

    // ================================================================================= G1d cross-organization (guard)

    [Fact] // G1d cross-org (guard): Bravo's administrator creating the flagged header at Alpha's Plant 1 -> the same answer as an unknown site id; nothing created in Alpha
    public async Task G1_CrossOrg_GivenAlphaSite_WhenBravoCreatesFlaggedHeader_ThenUnknownSiteAnswer()
    {
        var l = await R12Proc.LibAsync(fx, "rfg1x");
        var bravo = await R12Pack.OrgAsync(fx, "rfg1x-b", Now);
        await R12Rec.ShippedOnAsync(fx, bravo);
        var before = await HeadersAsync(l.X.Org);
        var unknown = await ShapeAsync(await R2Pack.CreateAsync(bravo.AdminA, Body(Guid.CreateVersion7(), "QA-G1X", withFlag: true)));
        var alpha = await ShapeAsync(await R2Pack.CreateAsync(bravo.AdminA, Body(l.X.South, "QA-G1X", withFlag: true)));
        Assert.Equal(unknown, alpha);
        Assert.False(alpha.StartsWith('2'), "never created: " + alpha);
        Assert.Equal(before, await HeadersAsync(l.X.Org));
    }
}
