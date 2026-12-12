using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run14;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15e;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R5, FDA-01 (switch and scope notice, PD32), FDA-02 (content is data), FDA-03 (content change approval: old and new values, PD25 additions
/// applied, changed items kept, RC4/D3) and the loader half of FDA-04 (Part 117 tripwire outside citation, F1613), red first. Contract: R15e E1, E2,
/// plus E10: the food notice of GET /packs/notices?siteId= carries the pinned content version (contentVersion or version text), its effectiveFrom
/// and the citation; the adopt preview item of a key gains changedDetail [{code, oldValue, newValue, oldCitation, newCitation, oldEffectiveFrom,
/// newEffectiveFrom}] (spec 3.4) and the preview and the adopt answer name the kept keys in a list "kept" (checklist_templates and
/// flag_definitions: additions applied, a changed existing item kept as it is). Synthetic data only; fixed dates in 2027.
/// </summary>
public sealed class Run15R5ContentTests(TestDatabase fx)
{
    private static readonly string[] ClaimWords = ["audit ready", "audit-ready", "compliant", "complies", "meets part 117", "meets part 11", "certified", "fda approved"];

    private static void NoClaim(string text, string what)
    {
        foreach (var word in ClaimWords)
            Assert.False(System.Text.RegularExpressions.Regex.IsMatch(text, $@"\b{System.Text.RegularExpressions.Regex.Escape(word)}\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
                $"{what}: no \"{word}\" (PD24, F1615) in: {text}");
    }

    private static Dictionary<string, object?> SwitchBody(Guid? site, string state, string reason, object[] confirmations) => new()
    {
        ["scope"] = site is null ? "organization" : "site", ["siteId"] = site, ["state"] = state, ["reason"] = reason, ["noticeConfirmations"] = confirmations,
    };

    // ============================================================================ FDA-01

    [Fact] // FDA-01-AC1: Priya switches Food on for Plant 1 with a reason and confirms the notice: the notice shows content version 1.0.0, its effective date and citation, four statements all counsel_to_confirm plus the not_read group; one config.packnotice.confirmed; the pack is active at Plant 1; no claim word
    public async Task FDA01_AC1_GivenPackOff_WhenSwitchedOnAndNoticeConfirmed_ThenNoticeShowsVersionDateCitation()
    {
        var w = await WorldAsync(fx, "01a1", packOn: false);
        var root = Root();
        // Run 15 R5 (Developer F1676): switch-on carries the notice confirmation, recorded ONCE on the pack_switch.changed row (new_value
        // notice_confirmations, PackNotices.ConfirmedAsync); a later confirm of the same version is idempotent (200, no config.packnotice.confirmed row)
        var before = await AuditAsync(fx, w.Org, R12Pack.NoticeConfirmed);
        await SwitchOnAsync(w, w.Plant1, root, "Plant 1 food lines in scope");
        var notice = Item(root, "notices", NoticeCode);
        var version = (int?)notice["version"] ?? 1;
        var switchRow = Assert.Single(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, w.PackId));
        Assert.Contains("notice_confirmations", switchRow, StringComparison.Ordinal);
        Assert.Contains("\"" + NoticeCode + "\"", switchRow, StringComparison.Ordinal);
        await R9Calc.OkAsync(await R12Pack.ConfirmAsync(w.Priya, w.PackId, NoticeCode, version, w.Plant1), "Priya confirms the food notice (idempotent)");
        Assert.Equal(before, await AuditAsync(fx, w.Org, R12Pack.NoticeConfirmed));
        Assert.Single(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, w.PackId));

        var shown = await R12Pack.NoticeAsync(w.Priya, w.Plant1, NoticeCode);
        var text = shown.ToJsonString();
        Assert.Contains(ContentVersion, text, StringComparison.Ordinal);
        Assert.Contains((string)Content(root)["effectiveFrom"]!, text, StringComparison.Ordinal);
        var citation = (string?)notice["citation"] ?? (string?)Content(root)["citation"];
        Assert.False(string.IsNullOrWhiteSpace(citation), "the notice item carries a citation (strictCitations)");
        Assert.Contains(citation!, text, StringComparison.Ordinal);
        var statements = (shown["statements"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        Assert.True(statements.Count(s => (R9Calc.S(s, "group") ?? "statement") == "statement") >= 4, "the four statements (records_not_certifies, applicability_is_for_counsel, sources_and_versions_cited, part_117_and_part_11_for_counsel): " + text);
        Assert.Contains(statements, s => R9Calc.S(s, "group") == "not_read");
        Assert.All(statements, s => Assert.True((bool?)s["counselToConfirm"] == true || (bool?)s["counsel_to_confirm"] == true, "counsel to confirm: " + s.ToJsonString()));
        NoClaim(text, "the food notice");
        Assert.Contains("\"" + Pack + "\"", await R12Pack.ActiveTextAsync(w.Priya, w.Plant1), StringComparison.Ordinal);
    }

    [Fact] // FDA-01-AC2: with a flag on FP-12 and one food_broken_part record, the pack switched off with no blocker: Food is not active at Plant 1, the create answers 404 and stores nothing, the existing record reads and prints 200 and its retention stamp is unchanged
    public async Task FDA01_AC2_GivenRecords_WhenPackSwitchedOff_ThenCreate404AndRecordsStillRead()
    {
        var w = await WorldAsync(fx, "01a2");
        var fp12 = await AssetAsync(fx, w, "Filler pump", "FP-12");
        await FlagOkAsync(w.Priya, fp12.Id, FlagContact);
        var record = R9Calc.Id(await R9Calc.OkAsync(await BrokenAsync(w.Dana, BrokenBody(w.Plant1, fp12.Id, key: "dana-0301-a")), "record a broken part"));
        // Run 15 R8 (disclosed amendment, F1709): R8 sets blocks_switch_off on regulated types whose first status is not closing, so an open
        // food_broken_part blocks the switch-off (409 pack_switch_blocked). Dana closes it the way a person does before Food is switched off.
        await R2Pack.StatusOkAsync(w.Dana, record, "closed");
        var stamp = await R2Pack.StampAsync(fx, w.Org, record);

        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Priya, w.PackId, "off", w.Plant1, "Plant 1 leaves the food programme"), "Food off at Plant 1");
        Assert.DoesNotContain("\"" + Pack + "\"", await R12Pack.ActiveTextAsync(w.Priya, w.Plant1), StringComparison.Ordinal);
        var before = await BrokenRecordsAsync(fx, w);
        await R15.NotFoundAsync(await BrokenAsync(w.Dana, BrokenBody(w.Plant1, fp12.Id, key: "dana-0301-b")), "a broken-part create with the pack off");
        Assert.Equal(before, await BrokenRecordsAsync(fx, w));
        await R2Pack.GetAsync(w.Dana, record);
        Assert.True(Is2xx(await R15.PrintAsync(w.Dana, record)), "the retained record prints (export) with the pack off (HR16)");
        Assert.Equal(stamp, await R2Pack.StampAsync(fx, w.Org, record));
    }

    [Fact] // FDA-01-AC3 (concurrency): the switch-on sent three times with one operation id, two at the same instant: one open switch row and one pack_switch.changed row
    public async Task FDA01_AC3_GivenOneOperationId_WhenSwitchReplayedAndRaced_ThenOneRowAndOneAudit()
    {
        var w = await WorldAsync(fx, "01a3", packOn: false);
        var path = $"{R12Pack.PacksApi}/{w.PackId}/switch";
        var body = SwitchBody(w.Plant1, "on", "Plant 1 food lines in scope", Confirmations(Root()));
        const string op = "0b6a4f7e-0031-4f00-9a00-000000000031";
        var raced = await Task.WhenAll(R9Calc.OpPostAsync(w.Priya, path, body, op), R9Calc.OpPostAsync(w.Priya.Clone(Host(fx)), path, body, op));
        Assert.Contains(raced, Is2xx);
        Assert.All(raced, r => Assert.True(Is2xx(r) || r.StatusCode == HttpStatusCode.Conflict, $"a raced replay answers the result or 409, never 500: {(int)r.StatusCode}"));
        Assert.True(Is2xx(await R9Calc.OpPostAsync(w.Priya, path, body, op)), "the third send answers the same result");
        Assert.Single(await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1));
        Assert.Single(await R12Pack.AuditRowsAsync(fx, w.Org, R12Pack.SwitchChanged, w.PackId));
    }

    [Fact] // FDA-01-AC4 (isolation): Nadia (Bravo) reading the notice or switching Alpha's Plant 1 gets the unknown-id 404 body, Ravi (Plant 2 only) is refused, nothing changes; control: Priya reads 200 and a Bravo switch only touches Bravo
    public async Task FDA01_AC4_GivenOtherOrgAndOtherSite_WhenReadingOrSwitching_ThenRefusedAndNothingChanges()
    {
        var w = await WorldAsync(fx, "01a4");
        var b = await BravoAsync(fx, "01a4");
        var root = Root();
        var rows = await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1);
        await SameNotFoundAsync(() => R12Pack.NoticesAsync(b.Priya, Guid.CreateVersion7()), () => R12Pack.NoticesAsync(b.Priya, w.Plant1), "Nadia reads the notice of Alpha's Plant 1");
        await SameNotFoundAsync(() => R12Pack.SwitchAsync(b.Priya, w.PackId, "off", Guid.CreateVersion7(), "Bravo tries", Confirmations(root)),
            () => R12Pack.SwitchAsync(b.Priya, w.PackId, "off", w.Plant1, "Bravo tries", Confirmations(root)), "Nadia switches Alpha's Plant 1");
        var ravi = await R12Pack.SwitchAsync(w.Ravi, w.PackId, "off", w.Plant1, "Plant 2 lead tries Plant 1", Confirmations(root));
        Assert.True(ravi.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"Ravi (Plant 2 only) switching Plant 1 is refused: {(int)ravi.StatusCode}");
        Assert.Equal(rows, await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1));

        await R12Pack.NoticeAsync(w.Priya, w.Plant1, NoticeCode);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(b.Priya, b.PackId, "off", b.Plant1, "Bravo plant leaves the food programme"), "control: a Bravo switch");
        Assert.Equal(rows, await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1));
        Assert.Contains("\"" + Pack + "\"", await R12Pack.ActiveTextAsync(w.Priya, w.Plant1), StringComparison.Ordinal);
    }

    [Fact] // PD32 (FDA-01): each pack is switchable per organization and per site on its own: Food on for the organization and off at Plant 2, regulated_records on at Plant 2 only: Plant 1 runs Food only, Plant 2 regulated_records only
    public async Task FDA01_PD32_GivenTwoPacks_WhenSwitchedPerOrganizationAndSite_ThenIndependent()
    {
        var w = await WorldAsync(fx, "01pd32", packOn: false);
        await SwitchOnAsync(w, null, Root(), "Every plant runs food lines");
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Priya, w.PackId, "off", w.Plant2, "Plant 2 packs dry goods only"), "Food off at Plant 2");
        var rr = await R15.RrLoadedAsync(fx);
        await R9Calc.OkAsync(await R15.RrSwitchAsync(w.Priya, rr, "on", w.Plant2, "Plant 2 validation pilot", R12Pack.Confirmation(R15.RrNotice, 1)), "regulated_records on at Plant 2");

        var p1 = await R12Pack.ActiveTextAsync(w.Priya, w.Plant1);
        var p2 = await R12Pack.ActiveTextAsync(w.Priya, w.Plant2);
        Assert.Contains("\"" + Pack + "\"", p1, StringComparison.Ordinal);
        Assert.DoesNotContain("\"" + R15.RrPack + "\"", p1, StringComparison.Ordinal);
        Assert.DoesNotContain("\"" + Pack + "\"", p2, StringComparison.Ordinal);
        Assert.Contains("\"" + R15.RrPack + "\"", p2, StringComparison.Ordinal);
    }

    // ============================================================================ FDA-02

    [Fact] // FDA-02-AC1: the shipped file loads as one version row with version, effectiveFrom, contentStatus unverified and a reason, strictCitations true; GET /packs/content lists it unverified; a planted flag without a citation fails the load at its path
    public async Task FDA02_AC1_GivenShippedFile_WhenLoaded_ThenVersionedUnverifiedAndCitationRequired()
    {
        var w = await WorldAsync(fx, "02a1", packOn: false);
        Assert.Equal(1L, await R12Pack.OwnerAsync<long>(fx,
            "SELECT count(*) FROM platform.pack_content_version v JOIN platform.pack p ON p.id = v.pack_id WHERE p.code = @c AND v.version = @v", ("c", Pack), ("v", ContentVersion)));
        var content = Content(Root());
        Assert.Equal("unverified", (string?)content["contentStatus"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)content["unverifiedReason"]), "an unverified reason");
        Assert.False(string.IsNullOrWhiteSpace((string?)content["effectiveFrom"]), "an effective date");
        Assert.True((bool?)content["strictCitations"] == true, "strictCitations");
        Assert.Equal(StarterLabel, (string?)content["starterLabel"]);
        var row = await F13.ContentRowAsync(w.Priya, Pack, ContentVersion);
        Assert.True(row is not null, "GET /packs/content lists food " + ContentVersion);
        Assert.Equal("unverified", R9Calc.S(row, "contentStatus"));

        var refused = await LoadCopyAsync(NewCode(), "1.0.0", r => Items(r, "flag_definitions")[0].Remove("citation"));
        R12Pack.Refused(refused, null, "flag_definitions[0]");
        Assert.Contains(refused.Problems, p => p.Path.Contains("flag_definitions[0]", StringComparison.Ordinal) && p.Message.Contains("citation", StringComparison.OrdinalIgnoreCase));
    }

    public static TheoryData<string> Planted117() => new() { "see 117.40(f) before release", "Prompt per 117.35 sanitation" };

    [Theory] // FDA-02-AC2 / FDA-04-AC3 (F1613): a label naming a Part 117 section outside citation is refused at the label's path; the same text inside citation loads
    [MemberData(nameof(Planted117))]
    public async Task FDA04_AC3_GivenPart117OutsideCitation_WhenLoaded_ThenRefusedAtPath(string text)
    {
        var refused = await LoadCopyAsync(NewCode(), "1.0.0", r => Items(r, "flag_definitions")[0]["label"] = text);
        R12Pack.Refused(refused, null, "flag_definitions[0].label");
        Assert.Contains(refused.Problems, p => p.Path.EndsWith("flag_definitions[0].label", StringComparison.Ordinal) && p.Message.Contains("117", StringComparison.Ordinal));

        var ok = await LoadCopyAsync(NewCode(), "1.0.0", r => Items(r, "flag_definitions")[0]["citation"] = "21 CFR 117.40(f); counsel to confirm");
        Assert.True(ok.Outcome == PackFileOutcome.Loaded, "inside citation the section loads: " + R12Pack.Show(ok));
    }

    [Fact] // FDA-04-AC3: a price "$117.50" and a dotted version "1.117.2" in a label do not trip the Part 117 pattern (the copy loads)
    public async Task FDA04_AC3_GivenPriceAndDottedVersion_WhenLoaded_ThenNotTripped()
    {
        var ok = await LoadCopyAsync(NewCode(), "1.0.0", r => Items(r, "flag_definitions")[0]["label"] = "Spare kit $117.50, firmware 1.117.2");
        Assert.True(ok.Outcome == PackFileOutcome.Loaded, "a price and a dotted version are not a section: " + R12Pack.Show(ok));
    }

    [Fact] // FDA-02-AC3: the same version 1.0.0 with a changed citation is refused in place; 1.0.1 creates a second version row; 1.0.0 stays readable and the switch stays pinned to 1.0.0 until a person adopts
    public async Task FDA02_AC3_GivenPublishedVersion_WhenChangedInPlaceOrBumped_ThenRefusedOrNewRowAndPinKept()
    {
        var w = await CopyWorldAsync(fx, "02a3");
        var v1 = await R12Pack.ContentVersionIdAsync(fx, w.Code, "1.0.0");
        var refused = await LoadCopyAsync(w.Code, "1.0.0", r => Content(r)["citation"] = "21 CFR 117 as retrieved later; counsel to confirm");
        R12Pack.Refused(refused, R12Pack.ChangedInPlace);
        Assert.Equal(1L, await R12Pack.ContentVersionsAsync(fx, w.Code));
        // Run 15 R5 (Developer F1676): the bumped file's effectiveFrom moves to 2027-06-01, so the notice restates its effective_from (as Later() does);
        // the loader refuses an item taking effect before its file
        var bumped = await LoadCopyAsync(w.Code, "1.0.1", r =>
        {
            Content(r)["citation"] = "21 CFR 117 as retrieved later; counsel to confirm";
            Items(r, "notices").First()["effective_from"] = Day(6, 1);
        }, effectiveFrom: Day(6, 1));
        Assert.True(bumped.Outcome == PackFileOutcome.Loaded, R12Pack.Show(bumped));
        Assert.Equal(2L, await R12Pack.ContentVersionsAsync(fx, w.Code));
        Assert.Equal(v1, await R12Pack.ContentVersionIdAsync(fx, w.Code, "1.0.0"));
        var open = Assert.Single(await R12Pack.OpenRowsAsync(fx, w.Org, w.PackId, w.Plant1));
        Assert.EndsWith("|" + v1, open, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FDA-02-AC4 (isolation): Nadia (Bravo) previewing an adopt for Alpha's Plant 1 gets the unknown-id 404 body; control: Priya previews 200
    public async Task FDA02_AC4_GivenOtherOrg_WhenAdoptPreview_Then404SameBody()
    {
        var w = await CopyWorldAsync(fx, "02a4");
        // Run 15 R5 (Developer F1676): the notice restates its effective_from with the file's later effectiveFrom (as Later() does)
        var o = await LoadCopyAsync(w.Code, "1.0.1", r =>
        {
            Content(r)["summary"] = "QA later version";
            Items(r, "notices").First()["effective_from"] = Day(6, 1);
        }, Day(6, 1));
        Assert.True(o.Outcome == PackFileOutcome.Loaded, R12Pack.Show(o));
        var v2 = await R12Pack.ContentVersionIdAsync(fx, w.Code, "1.0.1");
        Now = At(6, 2, 9);
        var b = await BravoAsync(fx, "02a4");
        await SameNotFoundAsync(() => R14.PreviewAsync(b.Priya, w.PackId, Guid.CreateVersion7(), v2), () => R14.PreviewAsync(b.Priya, w.PackId, w.Plant1, v2), "Nadia previews Alpha's Plant 1");
        await R9Calc.OkAsync(await R14.PreviewAsync(w.Priya, w.PackId, w.Plant1, v2), "control: Priya previews");
    }

    // ============================================================================ FDA-03

    private const string NewTemplate = "food.new_prompt_list";
    private const string ChangedCitation = "21 CFR 117 as retrieved 2027-05-20; counsel to confirm";
    private const string ChangedLabel = "Food-contact surface (product zone)";

    /// <summary>1.0.1 of a copy: the notice citation changed (notice version 2), the label of the contact flag changed, a step label of the hygiene review changed and a new template added.</summary>
    private static Action<JsonObject> Later(string code) => r =>
    {
        var notice = Items(r, "notices").First();
        notice["citation"] = ChangedCitation;
        notice["version"] = 2;
        notice["effective_from"] = Day(6, 1);
        // Run 15 R5 (Developer F1676): the copy renames both food prefixes (food.food_contact_surface -> code.code_contact_surface), so look up the
        // renamed code the same way R15e.C does
        var contact = System.Text.RegularExpressions.Regex.Replace(FlagContact, @"\bfood([._])(?=[a-z])", code + "$1");
        var flag = Items(r, "flag_definitions").First(f => (string?)f["code"] == contact);
        flag["label"] = ChangedLabel;
        var hygiene = Items(r, "checklist_templates").First(t => (string?)t["code"] == code + ".hygiene_design_review");
        ((hygiene["steps"] as JsonArray)![0] as JsonObject)!["label"] = "Can the equipment be cleaned, inspected and maintained?";
        var added = (hygiene.DeepClone() as JsonObject)!;
        added["code"] = code + ".new_prompt_list";
        added["name"] = "New prompt list (QA)";
        (Content(r)["checklist_templates"] as JsonArray)!.Add(added);
    };

    private async Task<(Guid V2, JsonObject Preview)> LaterAsync(W w)
    {
        var o = await LoadCopyAsync(w.Code, "1.0.1", Later(w.Code), Day(6, 1));
        Assert.True(o.Outcome == PackFileOutcome.Loaded, "the 1.0.1 copy loads: " + R12Pack.Show(o));
        var v2 = await R12Pack.ContentVersionIdAsync(fx, w.Code, "1.0.1");
        Now = At(6, 2, 9);
        return (v2, await R9Calc.OkAsync(await R14.PreviewAsync(w.Priya, w.PackId, w.Plant1, v2), "adopt preview"));
    }

    private static IEnumerable<JsonObject> Details(JsonNode? n)
    {
        if (n is JsonObject o)
        {
            foreach (var p in o)
            {
                if (p.Key == "changedDetail" && p.Value is JsonArray mine)
                {
                    foreach (var d in mine.OfType<JsonObject>()) yield return d;
                }
                else
                {
                    foreach (var d in Details(p.Value)) yield return d;
                }
            }
        }
        else if (n is JsonArray a)
        {
            foreach (var e in a)
                foreach (var d in Details(e)) yield return d;
        }
    }

    [Fact] // FDA-03-AC1: the preview lists per changed item the old and new value, the old and new citation and the old and new effective date; the hash covers them; flag_definitions and checklist_templates changes are listed as kept, never as applied
    public async Task FDA03_AC1_GivenLaterVersion_WhenPreviewed_ThenOldAndNewValuesCitationAndDate()
    {
        var w = await CopyWorldAsync(fx, "03a1");
        var (_, preview) = await LaterAsync(w);
        var details = Details(preview).ToList();
        var notice = details.FirstOrDefault(d => R9Calc.S(d, "code") == C(w, NoticeCode));
        Assert.True(notice is not null, "the changed notice carries a changedDetail (spec 3.4): " + preview.ToJsonString());
        Assert.Equal(ChangedCitation, R9Calc.S(notice, "newCitation"));
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(notice, "oldCitation")), "the old citation");
        Assert.Equal(Day(6, 1), R9Calc.S(notice, "newEffectiveFrom"));
        var flag = details.FirstOrDefault(d => R9Calc.S(d, "code") == C(w, FlagContact));
        Assert.True(flag is not null, "the changed flag carries a changedDetail");
        Assert.Contains(ChangedLabel, R9Calc.S(flag, "newValue") ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(ChangedLabel, R9Calc.S(flag, "oldValue") ?? string.Empty, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(preview, "previewHash")), "a preview hash");
        var kept = preview["kept"]?.ToJsonString() ?? string.Empty;
        Assert.Contains("flag_definitions", kept, StringComparison.Ordinal);
        Assert.Contains("checklist_templates", kept, StringComparison.Ordinal);
    }

    [Fact] // FDA-03-AC2: adopt with no previewHash 422, with a stale hash 409 preview_stale, with the right hash and a reason 200 and one config.pack_content.adopted naming who, from, to and the keys
    public async Task FDA03_AC2_GivenPreview_WhenAdoptedWithoutStaleAndRightHash_Then422Then409ThenAudited()
    {
        var w = await CopyWorldAsync(fx, "03a2");
        var (v2, preview) = await LaterAsync(w);
        var hash = R9Calc.S(preview, "previewHash");
        object[] confirm = [R12Pack.Confirmation(C(w, NoticeCode), 2)];
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await R14.AdoptAsync(w.Priya, w.PackId, R14.AdoptBody(w.Plant1, v2, null, confirmations: confirm))).StatusCode);
        await R9Calc.RefusedAsync(await R14.AdoptAsync(w.Priya, w.PackId, R14.AdoptBody(w.Plant1, v2, new string('0', 64), confirmations: confirm)), 409, PreviewStale, null, "a stale hash");
        Assert.Equal(0L, await AuditAsync(fx, w.Org, Adopted));
        await R9Calc.OkAsync(await R14.AdoptAsync(w.Priya, w.PackId, R14.AdoptBody(w.Plant1, v2, hash, "Adopt the June food content", confirm)), "adopt 1.0.1");
        Assert.Equal(1L, await AuditAsync(fx, w.Org, Adopted));
        var row = await AuditTextAsync(fx, w.Org, Adopted);
        Assert.Contains(w.PriyaId.ToString(), row, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1.0.1", row, StringComparison.Ordinal);
        Assert.Contains("flag_definitions", row, StringComparison.Ordinal);
    }

    [Theory] // FDA-03-AC2 (negative): every non-person actor adopting is refused 403 with one config.pack_content.adopt_refused row and nothing adopted
    [MemberData(nameof(R4PackFlagTests.NonPersonKinds), MemberType = typeof(R4PackFlagTests))]
    public async Task FDA03_AC2_GivenNonPersonActor_WhenAdopting_ThenRefusedWithOneRow(ActorKind kind)
    {
        var w = await CopyWorldAsync(fx, "03n" + (int)kind);
        var (v2, preview) = await LaterAsync(w);
        var before = await AuditAsync(fx, w.Org, AdoptRefused);
        var ex = await R3Sig.InvokeAsActorAsync(w.Org, kind, Guid.CreateVersion7(), "qa_" + kind.ToString().ToLowerInvariant(), "PackContentAdoptService", "AdoptAsync", w.PackId,
            R14.AdoptBody(w.Plant1, v2, R9Calc.S(preview, "previewHash"), "machine adopt", [R12Pack.Confirmation(C(w, NoticeCode), 2)]));
        Assert.True(ex is CodedException { Status: 403 }, $"{kind}: refused 403: {ex?.GetType().Name} {ex?.Message}");
        Assert.Equal(before + 1, await AuditAsync(fx, w.Org, AdoptRefused));
        Assert.Equal(0L, await AuditAsync(fx, w.Org, Adopted));
    }

    [Fact] // FDA-03-AC3 (RC4, D3): Alpha's own edited hygiene review is unchanged and reported kept; the added template exists once; Nadia's preview is the 404 body; a replay answers with no second row and a new operation id 409 already_on_version
    public async Task FDA03_AC3_GivenEditedTemplate_WhenAdopted_ThenKeptAddedOnceIsolatedAndReplaySafe()
    {
        var w = await CopyWorldAsync(fx, "03a3");
        var hygiene = await TemplateIdAsync(fx, w, HygieneTemplate);
        var published = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT current_version_id FROM app.checklist_template WHERE id = @t", ("t", hygiene)));
        var mine = await Run3.R4aQa.RepublishAsync(w.Priya, hygiene, published, [Run3.R4aQa.Step("check", "Our own seam inspection prompt (QA)")]);
        var (v2, preview) = await LaterAsync(w);
        var b = await BravoAsync(fx, "03a3");
        await SameNotFoundAsync(() => R14.PreviewAsync(b.Priya, w.PackId, Guid.CreateVersion7(), v2), () => R14.PreviewAsync(b.Priya, w.PackId, w.Plant1, v2), "Nadia previews Alpha's scope");

        var op = Guid.NewGuid().ToString();
        var body = R14.AdoptBody(w.Plant1, v2, R9Calc.S(preview, "previewHash"), "Adopt the June food content", [R12Pack.Confirmation(C(w, NoticeCode), 2)]);
        var answer = await R9Calc.OkAsync(await R14.AdoptAsync(w.Priya, w.PackId, body, op), "adopt 1.0.1");
        Assert.Contains("checklist_templates", answer["kept"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(mine, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT current_version_id FROM app.checklist_template WHERE id = @t", ("t", hygiene))));
        Assert.Equal(1L, await TemplatesAsync(fx, w, NewTemplate));
        await R9Calc.OkAsync(await R14.AdoptAsync(w.Priya, w.PackId, body, op), "a replay with the same operation id");
        await R9Calc.RefusedAsync(await R14.AdoptAsync(w.Priya, w.PackId, body), 409, AlreadyOnVersion, null, "a second adopt");
        Assert.Equal(1L, await AuditAsync(fx, w.Org, Adopted));
        Assert.Equal(1L, await TemplatesAsync(fx, w, NewTemplate));
    }
}
