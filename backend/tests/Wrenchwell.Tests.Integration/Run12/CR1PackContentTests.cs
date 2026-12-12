using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Pack;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 self-close review round 1 (QA31, red first; head 280d968f): code_review_r1_280d968f.json findings 2 and 5 under the Developer
/// dispositions CR1-2 (F1063 extension) and CR1-5. Each finding re-read on disk at the head: CR1-2 PackLegalStops.cs:38-81 iterates the NEXT
/// version's items and skips a code absent from it ("!before.TryGetValue(code, ...) continue" - an item of the previous version missing from the
/// next is never visited); CR1-5 PackRecordService.cs:548-554 (IsProcedureHeaderTypeAsync scans every platform.pack_content_version row, any pack,
/// any version, no pin), called from ChangeStatusAsync (:240, to a closing status) and SignVisibleAsync (:409). QA contract (each lives here once;
/// the Developer honours it or raises it):
/// P2a. (red) A later content version of the permit fixture (permits_r2) that omits the legally required hot_work_covered is refused, the
///      refusal naming hot_work_covered (code free); no second content version stored.
/// P2b. (red) A later version that renames hot_work_covered to hot_work_covered_v2 (same settings; a valid file) is refused naming hot_work_covered.
/// P2c. (red) A later version of r3_clock_ok that omits the regulated clock &lt;pack&gt;.proc_inspection is refused naming it.
/// P2d. (red) A later version that renames the regulated clock (&lt;pack&gt;.proc_inspection_v2, hard maximum 24) is refused naming the old code.
/// P2e. (guard, sibling) A later version that omits hot_work_internal (legally_required false) loads (2 content versions): only legally required
///      or regulated items are kept.
/// Cross-organization for P2: n/a (platform content: the loader writes the catalog, which has no organization).
/// H5a. (red) record_ext v1 (effective 2027-01-01) adds a procedure document kind whose header_record_type is the fixture's &lt;pack&gt;_incident;
///      v2 (effective 2027-02-01) has no document kind; the organization switches on at 2027-03-01, pinning v2 (premise). Closing an incident
///      record (status move to its closing status) answers 200 - today 409 procedure_route_required from the superseded, unpinned v1.
/// H5b. (red, sibling: the sign action) signing that incident record (POST /pack-records/{id}/sign, meaning decided) is not refused
///      procedure_route_required (any other answer is not pinned here) - today 409 procedure_route_required.
/// H5c. (guard, sibling) a pack whose pinned (only) version names &lt;pack&gt;_incident as a header keeps 409 procedure_route_required on close and
///      on sign (the CSE-9 rule is kept for the version in force).
/// H5d. (guard, cross-org) Bravo's administrator closing Alpha's incident record gets the unknown-id 404 body; the record stays open.
/// CR1-5 cost half: pinned in Wrenchwell.Tests.Structural/Run12RoundCR1Tests.cs (a source check: the lookup is bounded by the pin).
/// Synthetic data only; fresh pack codes per test (R12Pack L2); fixed instants on R9Clk.Now.
/// </summary>
public sealed class CR1PackContentTests(TestDatabase fx)
{
    private const string NotPinned = "procedure_route_required";

    private static Func<string, string> Mutate(Action<JsonObject> change) => text =>
    {
        var root = (JsonNode.Parse(text) as JsonObject)!;
        change(root);
        return root.ToJsonString();
    };

    private static JsonObject Content(JsonObject root) => (JsonObject)root["content"]!;

    private static void Version(JsonObject root, string version, string effectiveFrom)
    {
        var c = Content(root);
        c["version"] = version;
        c["effectiveFrom"] = effectiveFrom;
        c["releasedOn"] = effectiveFrom;
        c["summary"] = $"QA31 CR1 fixture version {version}";
    }

    private static JsonObject Item(JsonObject root, string list, string code) =>
        Content(root)[list]!.AsArray().OfType<JsonObject>().Single(t => (string?)t["code"] == code);

    private static void Drop(JsonObject root, string list, string code) => Content(root)[list]!.AsArray().Remove(Item(root, list, code));

    private static async Task LoadedOkAsync(string fixture, string pack, Func<string, string>? change = null)
    {
        var o = await LoadAsync(fixture, pack, change: change);
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"{fixture} for {pack} loads (set-up premise): {Show(o)}");
    }

    private async Task RemovalRefusedAsync(PackFileOutcome o, string pack, string code, string what)
    {
        var all = (o.Code ?? string.Empty) + " " + string.Join(" | ", o.Problems.Select(p => $"{p.Path} {p.Message}"));
        Assert.True(o.Outcome == PackFileOutcome.Refused, $"{what}: the loader refuses a version that drops or renames a legal-stop item (CR1-2), got {Show(o)}");
        Assert.True(all.Contains(code, StringComparison.Ordinal), $"{what}: the refusal names the missing code {code}: {all}");
        Assert.Equal(1L, await ContentVersionsAsync(fx, pack));
    }

    // ================================================================================= CR1-2 (F1063: a legal-stop item may not be dropped or renamed)

    private static Func<string, string> V2(Action<JsonObject> change) => Mutate(r =>
    {
        Version(r, "2", "2027-02-01");
        change(r);
    });

    [Fact] // P2a (red): v2 omits the legally required hot_work_covered -> refused naming hot_work_covered (today loads)
    public async Task CR1_2_GivenLegallyRequiredPermitDropped_WhenLoaded_ThenRefusedNamingCode()
    {
        var pack = NewCode();
        await LoadedOkAsync(R12Prm.Fixture, pack);
        var o = await LoadAsync(R12Prm.Fixture, pack, change: V2(r => Drop(r, "permit_templates", "hot_work_covered")));
        await RemovalRefusedAsync(o, pack, "hot_work_covered", "P2a");
    }

    [Fact] // P2b (red): v2 renames hot_work_covered to hot_work_covered_v2 -> refused naming hot_work_covered (today loads)
    public async Task CR1_2_GivenLegallyRequiredPermitRenamed_WhenLoaded_ThenRefusedNamingOldCode()
    {
        var pack = NewCode();
        await LoadedOkAsync(R12Prm.Fixture, pack);
        var o = await LoadAsync(R12Prm.Fixture, pack, change: V2(r =>
        {
            Item(r, "permit_templates", "hot_work_covered")["code"] = "hot_work_covered_v2"; // the same settings under a new code (a valid file)
        }));
        await RemovalRefusedAsync(o, pack, "hot_work_covered", "P2b");
    }

    [Fact] // P2c (red): v2 of r3_clock_ok omits the regulated clock -> refused naming it (today loads)
    public async Task CR1_2_GivenRegulatedClockDropped_WhenLoaded_ThenRefusedNamingCode()
    {
        var pack = NewCode();
        await LoadedOkAsync("r3_clock_ok.pack.json", pack);
        var clock = pack + ".proc_inspection";
        var o = await LoadAsync("r3_clock_ok.pack.json", pack, change: V2(r => Drop(r, "clock_templates", clock)));
        await RemovalRefusedAsync(o, pack, clock, "P2c");
    }

    [Fact] // P2d (red): v2 renames the regulated clock and raises its maximum -> refused naming the old code (today loads)
    public async Task CR1_2_GivenRegulatedClockRenamed_WhenLoaded_ThenRefusedNamingOldCode()
    {
        var pack = NewCode();
        await LoadedOkAsync("r3_clock_ok.pack.json", pack);
        var clock = pack + ".proc_inspection";
        var o = await LoadAsync("r3_clock_ok.pack.json", pack, change: V2(r =>
        {
            var c = Item(r, "clock_templates", clock);
            c["code"] = clock + "_v2";
            c["hard_max_months"] = 24;
        }));
        await RemovalRefusedAsync(o, pack, clock, "P2d");
    }

    [Fact] // P2e (guard, sibling): v2 omitting hot_work_internal (not legally required) loads
    public async Task CR1_2_Sibling_GivenNotLegallyRequiredPermitDropped_WhenLoaded_ThenLoaded()
    {
        var pack = NewCode();
        await LoadedOkAsync(R12Prm.Fixture, pack);
        Assert.False((bool?)Item((JsonNode.Parse(Fill(Fixture(R12Prm.Fixture), pack)) as JsonObject)!, "permit_templates", "hot_work_internal")["legally_required"] ?? false); // premise
        var o = await LoadAsync(R12Prm.Fixture, pack, change: V2(r => Drop(r, "permit_templates", "hot_work_internal")));
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"P2e: dropping a permit template that is not legally required is allowed: {Show(o)}");
        Assert.Equal(2L, await ContentVersionsAsync(fx, pack));
    }

    // ================================================================================= CR1-5 (the header type is read from the pinned version only)

    /// <summary>record_ext plus a procedure document kind naming &lt;pack&gt;_incident as its header type (and its revision record type).</summary>
    private static void HeaderKind(JsonObject root, string pack)
    {
        Content(root)["document_kinds"] = new JsonArray(new JsonObject
        {
            ["code"] = pack + "_procedure", ["label"] = "QA31 controlled procedure", ["controlled"] = true, ["approval_required"] = true, ["regulated"] = true,
            ["signature_meaning"] = "decided", ["retention_record_type"] = pack + "_revision", ["header_record_type"] = pack + "_incident",
            ["retraining"] = new JsonObject { ["task_title"] = "Retraining (QA31)", ["due_days"] = 30 }, ["citation"] = "none stated",
        });
    }

    private static void RevisionType(JsonObject root, string pack) =>
        Content(root)["record_types"]!.AsArray().Add(new JsonObject
        {
            ["code"] = pack + "_revision", ["name"] = $"QA31 procedure revision ({pack})", ["module"] = "assets", ["table"] = "app.document_revision", ["event"] = "superseded",
            ["purge"] = false, ["regulated"] = false,
            ["retention"] = new JsonObject
            {
                ["period_value"] = 24, ["period_unit"] = "month", ["basis"] = "regulation", ["citation"] = "none stated", ["floor_value"] = 24, ["floor_unit"] = "month",
                ["effective_from"] = "2027-01-01", ["anchor_kind"] = "own_event",
            },
        });

    private sealed record W(R12Rec.Ext E, Guid Incident);

    /// <summary>
    /// The R12Rec E1 organization on a pack of one or two record_ext versions: v1 (2027-01-01) names &lt;pack&gt;_incident as a procedure header;
    /// with <paramref name="superseded"/> a v2 (2027-02-01) without the document kind is loaded too and pinned at the switch-on (premise).
    /// An incident record INC-QA31 at Plant 1 by Marcus.
    /// </summary>
    private async Task<W> WorldAsync(string key, bool superseded)
    {
        var x = await OrgAsync(fx, "rc-" + key, R12Rec.Mar1);
        var pack = NewCode();
        await LoadedOkAsync(R12Rec.Fixture, pack, Mutate(r =>
        {
            Version(r, "1", "2027-01-01");
            HeaderKind(r, pack);
            RevisionType(r, pack);
        }));
        if (superseded)
        {
            await LoadedOkAsync(R12Rec.Fixture, pack, Mutate(r =>
            {
                Version(r, "2", "2027-02-01");
                RevisionType(r, pack);
            }));
        }

        var packId = await PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await SwitchAsync(x.AdminA, packId, "on", null, "QA31 header type programme starts"), "fixture pack on (organization)");
        var pinned = await ContentVersionIdAsync(fx, pack, superseded ? "2" : "1");
        Assert.EndsWith("|on|" + pinned, Assert.Single(await OpenRowsAsync(fx, x.Org, packId, null)), StringComparison.Ordinal); // premise: the pin
        var marcus = await R3Sig.SignerAsync(fx, x, "Marcus");
        var dana = await R3Sig.SignerAsync(fx, x, "Dana");
        var luis = await R3Sig.SignerAsync(fx, x, "Luis");
        var asset = await R2Pack.AssetAsync(fx, x, x.South, "Hand grinder 12", "HG");
        var e = new R12Rec.Ext(x, pack, packId, marcus, dana, luis, asset);
        var inc = R9Calc.Id(await R9Calc.OkAsync(await R12Rec.CreateClaimAsync(marcus.Client, e, "INC-QA31",
            new() { ["incident_type"] = "near_miss", ["occurred_on"] = "2027-02-28", ["details"] = "Near miss at the grinder (QA31 synthetic)" }, type: e.Incident), "create INC-QA31"));
        return new W(e, inc);
    }

    private static async Task NotProcedureRouteAsync(HttpResponseMessage res, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.False(body.Contains($"\"{NotPinned}\"", StringComparison.Ordinal),
            $"{what}: a type named a header only by a superseded, unpinned version is not refused {NotPinned}: {(int)res.StatusCode} {body}");
    }

    private static async Task ProcedureRouteAsync(HttpResponseMessage res, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Conflict && body.Contains($"\"{NotPinned}\"", StringComparison.Ordinal),
            $"{what}: expected 409 {NotPinned}, got {(int)res.StatusCode}: {body}");
    }

    [Fact] // H5a (red): v1 named the incident type a header, v2 (pinned) does not -> closing the incident answers 200 (today 409 procedure_route_required)
    public async Task CR1_5_GivenHeaderOnlyInSupersededVersion_WhenRecordClosed_ThenNotProcedureRoute()
    {
        var w = await WorldAsync("cr15a", superseded: true);
        var res = await R2Pack.StatusAsync(w.E.Marcus.Client, w.Incident, "closed", "Near miss reviewed (QA31)");
        await NotProcedureRouteAsync(res, "H5a: close INC-QA31");
        await R9Calc.OkAsync(res, "H5a: close INC-QA31");
        Assert.Equal("closed", (await R12Rec.LockRowAsync(fx, w.E.X.Org, w.Incident)).Status);
    }

    [Fact] // H5b (red, sibling: the sign action): signing the incident is not refused procedure_route_required (today 409)
    public async Task CR1_5_GivenHeaderOnlyInSupersededVersion_WhenRecordSigned_ThenNotProcedureRoute()
    {
        var w = await WorldAsync("cr15b", superseded: true);
        await NotProcedureRouteAsync(await R2Pack.SignAsync(w.E.Marcus.Client, w.Incident, "decided", fx.Password), "H5b: sign INC-QA31");
    }

    [Fact] // H5c (guard, sibling): the pinned version names the incident type a header -> close and sign stay 409 procedure_route_required
    public async Task CR1_5_Sibling_GivenHeaderInPinnedVersion_WhenClosedOrSigned_ThenProcedureRoute()
    {
        var w = await WorldAsync("cr15c", superseded: false);
        await ProcedureRouteAsync(await R2Pack.StatusAsync(w.E.Marcus.Client, w.Incident, "closed", "Near miss reviewed (QA31)"), "H5c: close");
        await ProcedureRouteAsync(await R2Pack.SignAsync(w.E.Marcus.Client, w.Incident, "decided", fx.Password), "H5c: sign");
        Assert.Equal("open", (await R12Rec.LockRowAsync(fx, w.E.X.Org, w.Incident)).Status);
    }

    [Fact] // H5d (guard, cross-org): Bravo closing Alpha's incident gets the unknown-id 404 body; the record stays open
    public async Task CR1_5_CrossOrg_GivenBravo_WhenClosesAlphaRecord_Then404Unchanged()
    {
        var w = await WorldAsync("cr15x", superseded: true);
        var b = await OrgAsync(fx, "rc-cr15x-b", R12Rec.Mar1);
        var unknown = await R12Rec.NotFoundAsync(await R2Pack.StatusAsync(b.AdminA, Guid.CreateVersion7(), "closed", "From another organization"), "Bravo closes a random id");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await R2Pack.StatusAsync(b.AdminA, w.Incident, "closed", "From another organization"), "Bravo closes Alpha's incident"));
        Assert.Equal("open", (await R12Rec.LockRowAsync(fx, w.E.X.Org, w.Incident)).Status);
    }
}
