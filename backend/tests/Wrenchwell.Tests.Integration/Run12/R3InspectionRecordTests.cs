using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Insp;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R3 (QA, red first): SAF-28 the inspection record content and SAF-30 tagout-only procedures (Functional Spec Safety R3 2, 3.2; S5,
/// S13; F503: 422 required_fields_missing naming the codes, NOT certify_incomplete). Contract: R12InspSupport.cs I1, I3, I4. QA readings:
/// R1. SAF-30 field names follow R1 (C-17): the isolation point entry's lock_capability (lockable | tag_only). uses_tagout = any active
///     isolation point of the stamped revision's header with lock_capability tag_only; full_protection_prompt = any active point that is
///     lockable but recorded with method tag (the R3 isolation-point field method lock | tag the Developer adds to the header layout; Gate 4
///     open point, assumption A-9). The fields are derived at create and re-read at certify.
/// R2. A document reference the caller cannot see (another organization's document) is refused with the SAME body as a random id (the R1
///     field_ref_invalid 422 is accepted; never an oracle) and stores nothing.
/// Red today: no lockout_inspection type (every create 404/422), no revision stamp, no roster seeding, no site check on link targets.
/// </summary>
public sealed class R3InspectionRecordTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Feb10 = Chi(2027, 2, 10, 13, 30);

    [Fact] // SAF-28-AC1: Bao's complete record is open, layout 1, the revision in force stamped (document_revision link), recorded at the database clock, two asset links
    public async Task SAF28_AC1_GivenCompleteFields_WhenCreated_ThenOpenStampedAndLinked()
    {
        var w = await WorldAsync(fx, "r-ac1");
        var rec = await RecordAsync(w, Feb10);
        var view = await R2Pack.GetAsync(w.Bao.Client, rec);
        Assert.Equal("open", R9Calc.S(view, "status"));
        Assert.Equal("1", R9Calc.S(view, "layoutVersion"));
        Assert.Equal("demonstration", R2Pack.Field(view, "method"));
        Assert.Null(R2Pack.Field(view, "method_note"));
        var links = await LinkRowsAsync(fx, w.Org, rec);
        Assert.Contains($"document_revision|{w.Rev1}|", links);
        Assert.Equal(2, links.Count(l => l.StartsWith("asset|", StringComparison.Ordinal)));
        var created = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT created_at FROM app.pack_record WHERE id = @r", ("r", rec)));
        R12Rec.IsDbClock(new DateTimeOffset(DateTime.SpecifyKind(created, DateTimeKind.Utc)), await R12Rec.DbNowAsync(fx), Now, "recorded_at");
    }

    [Fact] // SAF-28-AC2 / F503: method removed (a draft is allowed): the certify is 422 required_fields_missing naming method; other + empty note names method_note; no signature
    public async Task SAF28_AC2_GivenMissingMethod_WhenCertified_ThenRequiredFieldsMissing()
    {
        var w = await WorldAsync(fx, "r-ac2");
        var rec = await RecordAsync(w, Feb10, f => f.Remove("method"));
        await R3Sig.SignOkAsync(fx, w.Alice, rec, 1, what: "Alice acknowledges");
        var body = await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, w.Bao, rec, 2), 422, R12Rec.RequiredMissing, null, "certify without a method");
        Assert.Contains("method", body, StringComparison.Ordinal);
        await R9Calc.OkAsync(await PatchFreshAsync(w.Bao.Client, rec, new() { ["method"] = "other" }), "method other, no note");
        body = await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, w.Bao, rec, 2), 422, R12Rec.RequiredMissing, null, "certify other without a note");
        Assert.Contains("method_note", body, StringComparison.Ordinal);
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, w.Org, rec, 2));
    }

    [Fact] // SAF-28-AC2: an occurred_at of 2027-02-11 on 2027-02-10 is 422 fields_invalid "Date of inspection cannot be in the future."; nothing stored
    public async Task SAF28_AC2_GivenFutureDate_WhenCreated_Then422FieldsInvalid()
    {
        var w = await WorldAsync(fx, "r-ac2f");
        Now = Chi(2027, 2, 10, 14);
        var res = await CreateAsync(w.Bao.Client, w, Fields(w, w.Bao.Id, Chi(2027, 2, 11, 9)));
        await R9Calc.RefusedAsync(res, 422, R12Pack.FieldsInvalid, FutureText, "inspection dated tomorrow");
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @c", ("c", Inspection)));
    }

    [Fact] // SAF-28-AC4: GET as Bravo's administrator and as an Alpha user outside Plant 1 is 404 (unknown-id body); linking Press 9 (Main Plant) is 404 with the unknown-target body and stores nothing; NC1 Press 5 links (201)
    public async Task SAF28_AC4_GivenOtherOrgSiteOrTarget_WhenReadOrLinked_Then404()
    {
        var w = await WorldAsync(fx, "r-ac4");
        Now = Feb10.AddMinutes(30);
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(w.Bao.Client, w, Fields(w, w.Bao.Id, Feb10)), "open"));
        var bravo = await R12Pack.OrgAsync(fx, "r-ac4-bravo", Now);
        foreach (var c in new[] { bravo.AdminA, w.X.OutOfSite })
            Assert.Equal(await R12Rec.UnknownRecordAsync(c), await R12Rec.NotFoundAsync(await c.GetAsync(RecordPath(rec)), "someone else's inspection"));
        var unknown = await R12Rec.NotFoundAsync(await R12Rec.LinkAsync(w.Bao.Client, rec, "asset", Guid.CreateVersion7()), "a random asset");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await R12Rec.LinkAsync(w.Bao.Client, rec, "asset", w.Press9), "Press 9 at Main Plant"));
        Assert.DoesNotContain(await LinkRowsAsync(fx, w.Org, rec), l => l.Contains(w.Press9.ToString(), StringComparison.Ordinal));
        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(w.Bao.Client, rec, "asset", w.Press5), "NC1 Press 5");
    }

    [Fact] // SAF-28-AC5: the create sent twice with one operation id: one record, one created row
    public async Task SAF28_AC5_GivenSameOperationId_WhenCreatedTwice_ThenOneRecord()
    {
        const string op = "0192f0aa-2800-7000-8000-000000000001";
        var w = await WorldAsync(fx, "r-ac5");
        Now = Feb10.AddMinutes(30);
        var a = R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(w.Bao.Client, w, Fields(w, w.Bao.Id, Feb10), op: op), "first"));
        var b = R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(w.Bao.Client, w, Fields(w, w.Bao.Id, Feb10), op: op), "replay"));
        Assert.Equal(a, b);
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, PackCreated, a));
    }

    [Fact] // SAF-28-AC5: when records.packrecord.created cannot be written no record exists
    public async Task SAF28_AC5_GivenAuditFailure_WhenCreated_ThenNoRecord()
    {
        var w = await WorldAsync(fx, "r-ac5f");
        Now = Feb10.AddMinutes(30);
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, PackCreated, () => CreateAsync(w.Bao.Client, w, Fields(w, w.Bao.Id, Feb10)));
        Assert.False(res.IsSuccessStatusCode);
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @c", ("c", Inspection)));
    }

    [Fact] // SAF-28-AC5: two saves on the same row version: the first wins, the second is 409 (current version), one updated row for that version
    public async Task SAF28_AC5_GivenConcurrentEdits_WhenSaved_ThenOneWins()
    {
        var w = await WorldAsync(fx, "r-ac5c");
        var rec = await RecordAsync(w, Feb10);
        var rv = R2Pack.RowVersion(await R2Pack.GetAsync(w.Bao.Client, rec));
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var both = await Task.WhenAll(PatchAsync(w.Bao.Client, rec, new() { ["method"] = "random_audit" }, rv), PatchAsync(w.Alice.Client, rec, new() { ["result"] = "not_satisfactory" }, rv));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(HttpStatusCode.Conflict, both.Single(r => !r.IsSuccessStatusCode).StatusCode);
        Assert.Single(await R12Rec.AuditSinceAsync(fx, w.Org, seq), r => r.StartsWith(R2Pack.PackRecordUpdated + "|", StringComparison.Ordinal));
    }

    [Fact] // S27 / F502: an AI actor creating the regulated inspection is refused 403 regulated_action_person_only with one records.regulatedaction.refused row
    public async Task SAF28_GivenAiActor_WhenCreates_ThenPersonOnly()
    {
        var w = await WorldAsync(fx, "r-ai");
        Now = Feb10.AddMinutes(30);
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var ex = await R12Rec.InvokeAsync(w.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "PackRecordService", "CreateAsync",
            R2Pack.RecordBody(Inspection, w.X.South, "INS-AI", Fields(w, w.Bao.Id, Feb10)));
        Assert.True(R12Rec.IsPersonOnly(ex), "AI create: " + R12Rec.Show(ex));
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, "ai", "AI opens an inspection");
    }

    // ============================================================================ SAF-30 tagout-only procedures

    /// <summary>ECP-040: approved with one isolation point tag_only (uses_tagout) and one lockable point with method tag (the prompt, R1); Jon and Kim affected.</summary>
    private static async Task<(World W, R2Pack.Person Jon, R2Pack.Person Kim)> TagoutAsync(TestDatabase fx, string key, bool prompt = true)
    {
        // the people of WorldAsync, then a second procedure ECP-040 with tag points
        var w = await WorldAsync(fx, key);
        Now = Chi(2027, 1, 6, 9);
        var p = await R12Proc.CreateOkAsync(w.L.Marcus.Client, w.X.South, "ECP-040");
        await R9Calc.OkAsync(await R12Proc.PatchHeaderAsync(w.L.Marcus.Client, p.Header, R12Proc.HeaderFields("ECP-040", w.L.Dana.Id)), "header");
        await R12Rec.CreatedAsync(await R12Proc.EnergySourceAsync(w.L.Marcus.Client, p.Header), "energy source");
        await R12Rec.CreatedAsync(await R12Proc.PointAsync(w.L.Marcus.Client, p.Header, "IP-1", "electrical", "Press 7 disconnect", "Disconnect", "tag_only"), "IP-1 tag only");
        await R12Rec.CreatedAsync(await R12Rec.EntryAsync(w.L.Marcus.Client, p.Header, R12Rec.EntryBody("isolation_point", new()
        {
            ["code"] = "IP-2", ["energy_type"] = "pneumatic", ["location_text"] = "Press 7 air valve", ["device"] = "Valve", ["lock_capability"] = "lockable",
            ["method"] = prompt ? "tag" : "lock",
        })), "IP-2 lockable, tagged");
        Now = Chi(2027, 1, 7, 9);
        await R9Calc.OkAsync(await R12Proc.ApproveAsync(fx, w.L.Dana.Client, p.Doc, 1), "Dana approves ECP-040");
        var jon = await R4P.PersonAsync(fx, w.X, "Jon", [w.X.South], SignerVerbs);
        var kim = await R4P.PersonAsync(fx, w.X, "Kim", [w.X.South], SignerVerbs);
        await R12Proc.ScopedAsync(fx, w.L, w.Alice.Id, p.Doc, 1, "authorized", "2027-01-07");
        await R12Proc.ScopedAsync(fx, w.L, jon.Id, p.Doc, 1, "affected", "2027-01-07");
        await R12Proc.ScopedAsync(fx, w.L, kim.Id, p.Doc, 1, "affected", "2027-01-07");
        return (w with { Doc = p.Doc }, jon, kim);
    }

    private static readonly string[] Topics = ["a", "b", "c", "d", "e", "f"];

    [Fact] // SAF-30-AC1: an ECP-040 record has uses_tagout and full_protection_prompt true and a roster of Alice, Jon and Kim; an ECP-014 record (all locks) has both false and only authorized people
    public async Task SAF30_AC1_GivenTagoutProcedure_WhenCreated_ThenFlagsAndAffectedRoster()
    {
        var (w, jon, kim) = await TagoutAsync(fx, "t-ac1");
        var rec = await RecordAsync(w, Chi(2027, 2, 17, 9));
        var view = await R2Pack.GetAsync(w.Bao.Client, rec);
        Assert.Equal("true", R2Pack.Field(view, "uses_tagout"));
        Assert.Equal("true", R2Pack.Field(view, "full_protection_prompt"));
        Assert.Equal(new[] { w.Alice.Id, jon.Id, kim.Id }.Select(g => g.ToString()).Order(StringComparer.Ordinal), await RosterAsync(fx, w.Org, rec));

        var plain = await WorldAsync(fx, "t-ac1b");
        var r14 = await RecordAsync(plain, Chi(2027, 2, 17, 9));
        var v14 = await R2Pack.GetAsync(plain.Bao.Client, r14);
        Assert.NotEqual("true", R2Pack.Field(v14, "uses_tagout"));
        Assert.NotEqual("true", R2Pack.Field(v14, "full_protection_prompt"));
        Assert.Equal(new[] { plain.Alice.Id, plain.Greg.Id, plain.Hana.Id }.Select(g => g.ToString()).Order(StringComparer.Ordinal), await RosterAsync(fx, plain.Org, r14));
    }

    [Fact] // SAF-30-AC2: topics answered, document empty: 422 required_fields_missing naming full_protection_doc; another organization's document is refused like a random id and not stored; DOC-0881 set, the certify succeeds
    public async Task SAF30_AC2_GivenPromptWithoutDocument_WhenCertified_ThenRefusedUntilReferenced()
    {
        var (w, _, _) = await TagoutAsync(fx, "t-ac2");
        var rec = await RecordAsync(w, Chi(2027, 2, 17, 9), f =>
        {
            foreach (var t in Topics) f["tag_topic_" + t] = "covered";
        });
        await R3Sig.SignOkAsync(fx, w.Alice, rec, 1, what: "Alice acknowledges");
        var body = await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, w.Bao, rec, 2), 422, R12Rec.RequiredMissing, null, "certify without the document");
        Assert.Contains("full_protection_doc", body, StringComparison.Ordinal);

        var bravo = await R12Pack.OrgAsync(fx, "t-ac2-bravo", Now);
        var foreign = await R5.DocumentAsync(fx, bravo, await R2Pack.AssetAsync(fx, bravo, bravo.Main, "Bravo press", "BP"), "Bravo protection note " + Hex(4));
        var random = await PatchFreshAsync(w.Bao.Client, rec, new() { ["full_protection_doc"] = Guid.CreateVersion7().ToString() });
        var other = await PatchFreshAsync(w.Bao.Client, rec, new() { ["full_protection_doc"] = foreign.ToString() });
        Assert.False(other.IsSuccessStatusCode);
        Assert.Equal((int)random.StatusCode, (int)other.StatusCode);
        Assert.Equal(Strip(await random.Content.ReadAsStringAsync(), Guid.Empty), Strip(await other.Content.ReadAsStringAsync(), foreign));
        Assert.Null(R2Pack.Field(await R2Pack.GetAsync(w.Bao.Client, rec), "full_protection_doc"));

        var doc881 = await R5.DocumentAsync(fx, w.X, w.Press4, "DOC-0881 full employee protection");
        await R9Calc.OkAsync(await PatchFreshAsync(w.Bao.Client, rec, new() { ["full_protection_doc"] = doc881.ToString() }), "Bao references DOC-0881");
        await R3Sig.SignOkAsync(fx, w.Bao, rec, 2, what: "Bao certifies with the document");
    }

    private static string Strip(string body, Guid id) =>
        System.Text.RegularExpressions.Regex.Replace(body, "\"traceId\":\"[^\"]*\"|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", string.Empty).Replace(id.ToString(), string.Empty, StringComparison.Ordinal);

    [Fact] // SAF-30-AC3: an ECP-014 record (no tagout) with every topic empty certifies
    public async Task SAF30_AC3_GivenNoTagout_WhenCertifiedWithoutTopics_ThenSigned()
    {
        var w = await WorldAsync(fx, "t-ac3");
        var rec = await CertifiedAsync(fx, w, Feb10);
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, w.Org, rec, 2));
    }

    [Fact] // SAF-30-AC4: PATCH full_protection_doc as Bravo's administrator and as an Alpha user outside Plant 1 is 404 (unknown-id body), unchanged; NC1 Bao (edit at Plant 1) 200
    public async Task SAF30_AC4_GivenOtherOrgOrSite_WhenPatched_Then404Unchanged()
    {
        var (w, _, _) = await TagoutAsync(fx, "t-ac4");
        var rec = await RecordAsync(w, Chi(2027, 2, 17, 9));
        var doc = await R5.DocumentAsync(fx, w.X, w.Press4, "DOC-0881 full employee protection");
        var bravo = await R12Pack.OrgAsync(fx, "t-ac4-bravo", Now);
        foreach (var c in new[] { bravo.AdminA, w.X.OutOfSite })
        {
            var res = await PatchAsync(c, rec, new() { ["full_protection_doc"] = doc.ToString() }, 1);
            var unknown = await R12Rec.NotFoundAsync(await PatchAsync(c, Guid.CreateVersion7(), new() { ["full_protection_doc"] = doc.ToString() }, 1), "random id");
            Assert.Equal(unknown, await R12Rec.NotFoundAsync(res, "someone else's record"));
        }

        Assert.Null(R2Pack.Field(await R2Pack.GetAsync(w.Bao.Client, rec), "full_protection_doc"));
        await R9Calc.OkAsync(await PatchFreshAsync(w.Bao.Client, rec, new() { ["full_protection_doc"] = doc.ToString() }), "NC1 Bao");
    }

    [Fact] // SAF-30-AC5: when the signature's audit cannot be written the certify fails and no signature exists
    public async Task SAF30_AC5_GivenAuditFailure_WhenCertified_ThenNoSignature()
    {
        var w = await WorldAsync(fx, "t-ac5");
        var rec = await RecordAsync(w, Feb10);
        await R3Sig.SignOkAsync(fx, w.Alice, rec, 1, what: "Alice acknowledges");
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, Certified, () => R3Sig.SignAsync(fx, w.Bao, rec, 2));
        Assert.False(res.IsSuccessStatusCode);
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, w.Org, rec, 2));
        Assert.Equal("open", (await R12Rec.LockRowAsync(fx, w.Org, rec)).Status);
    }
}
