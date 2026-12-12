using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15g;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R7, FDA-40 (a person reclassifies a correction into a corrective action or back with an audited reason; both versions stay; an open
/// source becomes reclassified and sealed, a closed source is never reopened and takes a dated addendum; one reclassification per source;
/// verb food.reclassify; non-person callers refused with food.action.reclassify_refused, one row each; isolation). Red first. Contract: R15g G1,
/// G2, G5. PD28, RC16 (Ruling R7-2: closed source by addendum plus a new draft). Synthetic data only; fixed dates (2027).
/// </summary>
public sealed class Run15R7ReclassifyTests(TestDatabase fx)
{
    [Fact] // FDA-40-AC1: Lena reclassifies the open correction C-0007 to a corrective action: C-0007 is reclassified and sealed, one draft corrective action with found_at and what_happened copied and the decision fields empty, links both ways, food.action.reclassified with the reason, both readable
    public async Task FDA40_AC1_GivenOpenCorrection_WhenReclassified_ThenBothStayLinkedAndAudited()
    {
        var w = await E.WorldAsync(fx, "40a1");
        var p = await PeopleAsync(fx, w);
        var found = Now.AddHours(-3);
        // Run 15 R8 (disclosed amendment, F1707): found three hours ago is past the 60-minute margin; the correction carries a factual late_reason.
        var c7 = await CreateOkAsync(p.Tom.Client, Body(w, CorrectionType, "C-0007", WithLateReason(CorrectionFields(found, "Allergen label missing on two cases"), found)), "Tom's correction");
        await OpenAsync(p.Tom.Client, c7);
        await R9Calc.OkAsync(await ReclassifyAsync(p.Lena.Client, c7, E.C(w, CaType)), "Lena reclassifies C-0007");

        Assert.Equal("reclassified", await StatusOfAsync(fx, w.Org, c7));
        Assert.True((await R12Rec.LockRowAsync(fx, w.Org, c7)).Sealed, "the reclassified source is sealed");
        var target = Assert.Single(await BySourceRefAsync(fx, w.Org, "reclassify:" + c7));
        Assert.Equal("draft", await StatusOfAsync(fx, w.Org, target));
        var t = await R2Pack.GetAsync(p.Lena.Client, target);
        Assert.Equal("Allergen label missing on two cases", R2Pack.Field(t, "what_happened"));
        Assert.Equal(Iso(found), Iso(DateTimeOffset.Parse(R2Pack.Field(t, "found_at")!, System.Globalization.CultureInfo.InvariantCulture)));
        foreach (var f in new[] { "decided_by", "prevented_from_commerce", "evaluation_conclusion", "evaluated_by" }) Assert.Null(R2Pack.Field(t, f));
        Assert.Equal(1L, await LinksAsync(fx, w.Org, target, "pack_record", c7));
        Assert.Equal(1L, await LinksAsync(fx, w.Org, c7, "pack_record", target));
        var audit = await E.AuditTextAsync(fx, w.Org, Reclassified);
        Assert.Contains("Label error affected two lots, needs evaluation", audit, StringComparison.Ordinal);
        Assert.Contains(target.ToString(), audit, StringComparison.OrdinalIgnoreCase);
        await R9Calc.OkAsync(await p.Lena.Client.GetAsync($"{PackRecords}/{c7}"), "the source stays readable");
        await R9Calc.OkAsync(await p.Lena.Client.GetAsync($"{PackRecords}/{target}"), "the target is readable");
    }

    [Fact] // FDA-40-AC2 (negative): Tom without the verb is refused 403; Lena reclassifying the CLOSED C-0003 five times (two at once) adds ONE dated addendum and creates ONE corrective action (source_ref reclassify:<C-0003>); C-0003 stays closed; a reclassified record reclassified again is 409 record_sealed_regulated
    public async Task FDA40_AC2_GivenClosedCorrectionNoVerbAndReplay_WhenReclassified_ThenOneTargetOneAddendumNeverReopened()
    {
        var w = await E.WorldAsync(fx, "40a2");
        var p = await PeopleAsync(fx, w);
        var c3 = await ClosedCorrectionAsync(fx, w, p.Tom);
        await R9Calc.RefusedAsync(await ReclassifyAsync(p.Tom.Client, c3, E.C(w, CaType)), 403, null, null, "Tom has no food.reclassify");
        Assert.Empty(await BySourceRefAsync(fx, w.Org, "reclassify:" + c3));

        var op = Guid.NewGuid().ToString();
        var raced = await Task.WhenAll(ReclassifyAsync(p.Lena.Client, c3, E.C(w, CaType), key: "lena-c3", op: op),
            ReclassifyAsync(p.Lena.Client.Clone(Host(fx)), c3, E.C(w, CaType), key: "lena-c3", op: op));
        Assert.All(raced, r => Assert.True(E.Is2xx(r) || r.StatusCode == HttpStatusCode.Conflict, $"a raced reclassify answers 2xx or 409, never 500: {(int)r.StatusCode}"));
        for (var i = 0; i < 3; i++) Assert.True(E.Is2xx(await ReclassifyAsync(p.Lena.Client, c3, E.C(w, CaType), key: "lena-c3", op: op)), "a replay answers the stored result");
        Assert.Single(await BySourceRefAsync(fx, w.Org, "reclassify:" + c3));
        Assert.Equal(1L, await AddendaAsync(fx, w.Org, c3));
        Assert.Equal("closed", await StatusOfAsync(fx, w.Org, c3));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, Reclassified));

        var c8 = await CreateOkAsync(p.Tom.Client, Body(w, CorrectionType, "C-0008", CorrectionFields(Now.AddHours(-1))), "an open correction");
        await OpenAsync(p.Tom.Client, c8);
        await R9Calc.OkAsync(await ReclassifyAsync(p.Lena.Client, c8, E.C(w, CaType)), "first reclassify of C-0008");
        await R9Calc.RefusedAsync(await ReclassifyAsync(p.Lena.Client, c8, E.C(w, CaType), key: "second"), 409, Sealed, null, "reclassify a reclassified record");
        await R9Calc.RefusedAsync(await ReclassifyAsync(p.Lena.Client, c8, E.C(w, CorrectionType), key: "same-type"), 409, null, null, "a sealed record refuses any reclassify");
    }

    [Fact] // FDA-40 spec 4.9 step 1 (negative): a correction may only become a corrective action and back; another type (or the same type) is 422 reclassify_not_allowed and nothing is created
    public async Task FDA40_Rule_GivenWrongTarget_WhenReclassified_Then422NotAllowed()
    {
        var w = await E.WorldAsync(fx, "40r1");
        var p = await PeopleAsync(fx, w);
        var c = await CreateOkAsync(p.Tom.Client, Body(w, CorrectionType, "C-0009", CorrectionFields(Now.AddHours(-1))), "correction");
        await OpenAsync(p.Tom.Client, c);
        await R9Calc.RefusedAsync(await ReclassifyAsync(p.Lena.Client, c, E.C(w, CorrectionType)), 422, ReclassifyNotAllowed, null, "to the same type");
        await R9Calc.RefusedAsync(await ReclassifyAsync(p.Lena.Client, c, E.C(w, E.BrokenType)), 422, ReclassifyNotAllowed, null, "to the broken part type");
        await R9Calc.RefusedAsync(await ReclassifyAsync(p.Lena.Client, c, E.C(w, CaType), reason: "short"), 422, null, null, "a reason under 10 characters");
        Assert.Empty(await BySourceRefAsync(fx, w.Org, "reclassify:" + c));
        Assert.Equal("open", await StatusOfAsync(fx, w.Org, c));
    }

    [Theory] // FDA-40-AC3 (negative): AI, rule, import, sync, API key and job callers of reclassify are each refused with ONE food.action.reclassify_refused row carrying the actor kind; nothing changes
    [MemberData(nameof(NonPersonSources), MemberType = typeof(R15g))]
    public async Task FDA40_AC3_GivenNonPersonActor_WhenReclassifying_ThenRefusedOneRow(string key)
    {
        var (kind, source, dbKind) = NonPerson(key);
        var w = await E.WorldAsync(fx, "40n" + Math.Abs(key.GetHashCode(StringComparison.Ordinal) % 9973));
        var p = await PeopleAsync(fx, w);
        var c = await CreateOkAsync(p.Tom.Client, Body(w, CorrectionType, "C-0010", CorrectionFields(Now.AddHours(-1))), "correction");
        await OpenAsync(p.Tom.Client, c);
        var type = R3Sig.TypeNamed("PackRecordReclassifyService")
                   ?? AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith("Wrenchwell", StringComparison.Ordinal) == true)
                       .SelectMany(a => { try { return a.GetTypes(); } catch (System.Reflection.ReflectionTypeLoadException e) { return e.Types.OfType<Type>(); } })
                       .FirstOrDefault(t => t.IsClass && t.Name.Contains("Reclassify", StringComparison.Ordinal) && t.GetMethod("ReclassifyAsync") is not null);
        Assert.True(type is not null, "G5: the reclassify service exists (a class named *Reclassify* with ReclassifyAsync)");
        var ex = await R15d.ActAsync(w.Org, kind, ActorOf(kind, p.Lena.Id), source, type!.Name, "ReclassifyAsync",
            new { toRecordType = E.C(w, CaType), reason = "Machine says this is bigger", clientOperationKey = "m-1" }, [c]);
        Assert.True(ex is CodedException { Status: 403 }, $"{key}: refused 403: {R12Rec.Show(ex)}");
        var rows = await AuditRowsAsync(fx, w.Org, ReclassifyRefused);
        var row = Assert.Single(rows);
        Assert.StartsWith(dbKind + "|", row, StringComparison.Ordinal);
        Assert.Equal("open", await StatusOfAsync(fx, w.Org, c));
        Assert.Empty(await BySourceRefAsync(fx, w.Org, "reclassify:" + c));
    }

    [Fact] // FDA-40-AC3 (isolation): Nadia (Bravo administrator) reclassifying Alpha's record gets the unknown-id 404 body; an API key is refused 403 with one refusal row; nothing changes; control: Lena reclassifies, 200
    public async Task FDA40_AC3_GivenBravoAndApiKey_WhenReclassifying_ThenNotFoundAndRefused()
    {
        var w = await E.WorldAsync(fx, "40a3");
        var p = await PeopleAsync(fx, w);
        var c = await CreateOkAsync(p.Tom.Client, Body(w, CorrectionType, "C-0011", CorrectionFields(Now.AddHours(-1))), "correction");
        await OpenAsync(p.Tom.Client, c);
        var b = await E.BravoAsync(fx, "40a3");
        await E.SameNotFoundAsync(() => ReclassifyAsync(b.Priya, Guid.CreateVersion7(), E.C(b, CaType)), () => ReclassifyAsync(b.Priya, c, E.C(b, CaType)), "Nadia reclassifies Alpha's record");
        var key = await R4P.MachineKeyAsync(w.X, "pack_records.view", "pack_records.create");
        Assert.True(key is not null, "pack_records.create is a machine scope");
        using var http = R4P.Machine(fx, key!);
        var res = await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, $"{PackRecords}/{c}/reclassify",
            new { toRecordType = E.C(w, CaType), reason = "Feed reclassification attempt", clientOperationKey = "k-1" });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Single(await AuditRowsAsync(fx, w.Org, ReclassifyRefused));
        Assert.Equal("open", await StatusOfAsync(fx, w.Org, c));
        await R9Calc.OkAsync(await ReclassifyAsync(p.Lena.Client, c, E.C(w, CaType)), "control: Lena reclassifies");
    }
}
