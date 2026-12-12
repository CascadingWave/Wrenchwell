using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R2b (QA, red first): SAF-47 the confined-space template (draft with gaps saved, required checked at SIGNING naming every empty field,
/// locked fields, datetime and person kinds, post-sign entries append-only with the tester label, starter marker) on both permit paths (F525:
/// the permit routes and the work-order permit routes). Contract: R12PermitSupport.cs M1 to M7. Plant 1 = South; Dana Reyes the named entry
/// supervisor; Mei Okafor holds the role but is not named; Luis Ortiz prepares. Synthetic data only.
/// </summary>
public sealed class R2ConfinedSpaceTests(TestDatabase fx)
{
    private static async Task AssertNamesAllAsync(HttpResponseMessage res, string what, params (string Key, string Label)[] missing)
    {
        var body = await R9Calc.RefusedAsync(res, 422, FieldRequired, null, what);
        foreach (var (key, label) in missing)
        {
            Assert.True(body.Contains(key, StringComparison.Ordinal), $"{what}: the refusal names the field key {key}: {body}");
            Assert.True(body.Contains(label, StringComparison.Ordinal), $"{what}: the refusal names the label \"{label}\": {body}");
        }
    }

    // ============================================================================ AC1

    [Fact] // SAF-47-AC1 (source acceptance) / F503: P-0012 prepared on 2027-03-02 with entrants (and hazards, communication) empty saves as a draft (201 pending); Dana signs slot 1: 422 permit_field_required naming "Authorized entrants" (entrants) AND every other empty required field; no signature row; the permit stays pending
    public async Task SAF47_AC1_GivenEmptyRequiredFields_WhenSigning_Then422NamingEveryField()
    {
        var w = await WorldAsync(fx, "c-ac1");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CseAsync(w, v1, "P-0012", v =>
        {
            v["entrants"] = null;
            v["hazards"] = null;
            v["communication"] = null;
        });
        Assert.Equal("pending", await StatusAsync(fx, w.X.Org, p));

        var res = await R5.SignSlotAsync(fx, w.Dana, p, 1);
        await AssertNamesAllAsync(res, "Dana signs with gaps", ("entrants", "Authorized entrants"), ("hazards", "Hazards"), ("communication", "Communication procedures"));
        Assert.Equal(0L, await SignaturesAsync(fx, w.X.Org, p));
        Assert.Equal("pending", await StatusAsync(fx, w.X.Org, p));
    }

    [Fact] // SAF-47-AC1 / S17b: a draft PUT keeps saving with gaps (200, still pending); once every required field is filled Dana's signature activates the permit
    public async Task SAF47_AC1_GivenDraftCompletedByPut_WhenSigning_ThenCurrent()
    {
        var w = await WorldAsync(fx, "c-ac1b");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CseAsync(w, v1, "P-0013", v => v["entrants"] = null);
        var view = await GetAsync(w.Luis.Client, p);
        var gaps = CseValues(w, v =>
        {
            v["entrants"] = null;
            v["purpose"] = null;
        });
        await R9Calc.OkAsync(await PutAsync(w.Luis.Client, p, new Dictionary<string, object?> { ["fieldValues"] = gaps, ["rowVersion"] = (int)view["rowVersion"]! }), "a draft PUT with two gaps");
        view = await GetAsync(w.Luis.Client, p);
        await R9Calc.OkAsync(await PutAsync(w.Luis.Client, p, new Dictionary<string, object?> { ["fieldValues"] = CseValues(w), ["rowVersion"] = (int)view["rowVersion"]! }), "the PUT that fills them");
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, w.Dana, p, 1), "Dana signs the complete permit");
        Assert.Equal("current", await StatusAsync(fx, w.X.Org, p));
    }

    [Fact] // SAF-47-AC1 / F525: the work-order path saves the same draft with gaps (201 pending, today 422 at add) and the signature refuses it with the same 422 permit_field_required naming entrants
    public async Task SAF47_AC1_F525_GivenWorkOrderPath_WhenDraftThenSign_ThenSameRules()
    {
        var w = await WorldAsync(fx, "c-ac1w");
        var v1 = await PublishedAsync(fx, w, Cse);
        var wo = await OrderAsync(fx, w, w.Tank);
        var p = R9Calc.Id(await R9Calc.OkAsync(await WoAddAsync(w.Luis.Client, wo, v1, "P-0014", CseValues(w, v => v["entrants"] = null), 240), "the work-order path saves a draft with a gap"));
        Assert.Equal("pending", await StatusAsync(fx, w.X.Org, p));
        await AssertNamesAllAsync(await R5.SignSlotAsync(fx, w.Dana, p, 1), "Dana signs the work-order permit with a gap", ("entrants", "Authorized entrants"));
        Assert.Equal(0L, await SignaturesAsync(fx, w.X.Org, p));
    }

    // ============================================================================ AC2

    [Fact] // SAF-47-AC2: a draft v2 without rescue_services publishes 422 permit_locked_field_missing with the text; a draft that un-requires the locked hazards is refused the same way; a draft keeping every locked field and adding air_monitor_id publishes
    public async Task SAF47_AC2_GivenLockedFieldDropped_WhenPublished_Then422ElseAddingPublishes()
    {
        var w = await WorldAsync(fx, "c-ac2");
        var v1 = await PublishedAsync(fx, w, Cse);
        var template = await TemplateIdAsync(fx, w.X.Org, Cse);
        var view = await VersionViewAsync(w.X.AdminA, v1);

        var dropped = R9Calc.Id(await R9Calc.OkAsync(await DraftAsync(w.X.AdminA, template, DraftBodyFrom(view, b =>
        {
            var f = Fields(b);
            f.Remove(f.OfType<JsonObject>().Single(x => R9Calc.S(x, "key") == "rescue_services"));
        })), "draft v2 without rescue_services"));
        await R9Calc.RefusedAsync(await PublishAsync(w.X.AdminA, dropped, Day(Now)), 422, LockedFieldMissing, "Field rescue_services is required by the template and cannot be removed", "publish without a locked field");
        Assert.Equal("draft", R9Calc.S(await VersionViewAsync(w.X.AdminA, dropped), "state"));

        var unrequired = R9Calc.Id(await R9Calc.OkAsync(await DraftAsync(w.X.AdminA, template, DraftBodyFrom(view, b =>
            Fields(b).OfType<JsonObject>().Single(x => R9Calc.S(x, "key") == "hazards")["required"] = false)), "draft un-requiring hazards"));
        await R9Calc.RefusedAsync(await PublishAsync(w.X.AdminA, unrequired, Day(Now)), 422, LockedFieldMissing, "hazards", "publish un-requiring a locked field");

        var added = R9Calc.Id(await R9Calc.OkAsync(await DraftAsync(w.X.AdminA, template, DraftBodyFrom(view, b =>
            Fields(b).Add(new JsonObject { ["key"] = "air_monitor_id", ["label"] = "Air monitor id", ["type"] = "text", ["required"] = false }))), "draft adding air_monitor_id"));
        await R9Calc.OkAsync(await PublishAsync(w.X.AdminA, added, Day(Now)), "adding a field publishes");
    }

    // ============================================================================ AC3

    [Fact] // SAF-47-AC3: P-0012 signed 08:10; the attendant adds test_results with tester J.M.: permit_field_entry seq 1 with entered_by, entered_at (database clock) and the tester label; Luis changes hazards: 409 permit_signed_fields_frozen; a second result is seq 2 and seq 1 is unchanged
    public async Task SAF47_AC3_GivenSignedPermit_WhenEntriesAndEdit_ThenAppendOnlyAndFrozen()
    {
        var w = await WorldAsync(fx, "c-ac3");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0012");
        var attendant = w.Pat;

        var db = await DbNowAsync(fx);
        var first = await R12Rec.CreatedAsync(await EntryAsync(attendant.Client, p, EntryBody("test_results", "O2 20.9 percent, LEL 0, tester J.M.", "J.M.")), "first test result");
        Assert.Equal(1, (int?)first["entrySeq"]);
        R12Rec.IsDbClock(await EnteredAtAsync(fx, w.X.Org, p, "test_results", 1), db, Now, "entered_at");
        var seqOne = (await EntriesAsync(fx, w.X.Org, p)).Single();
        Assert.Equal($"test_results|1|O2 20.9 percent, LEL 0, tester J.M.|J.M.|{attendant.Id}|1", seqOne);
        Assert.Equal(1L, await AuditNamingAsync(fx, w.X.Org, FieldEntered, p));

        var view = await GetAsync(w.Luis.Client, p);
        await R9Calc.RefusedAsync(await PutAsync(w.Luis.Client, p, new Dictionary<string, object?>
        {
            ["fieldValues"] = CseValues(w, v => v["hazards"] = "Changed after signing"), ["rowVersion"] = (int)view["rowVersion"]!,
        }), 409, SignedFieldsFrozen, null, "Luis changes hazards after signing");

        var second = await R12Rec.CreatedAsync(await EntryAsync(attendant.Client, p, EntryBody("test_results", "O2 20.8 percent, LEL 0, tester J.M.", "J.M.")), "second test result");
        Assert.Equal(2, (int?)second["entrySeq"]);
        var rows = await EntriesAsync(fx, w.X.Org, p);
        Assert.Equal(seqOne, rows[0]);
        Assert.StartsWith("test_results|2|O2 20.8 percent", rows[1], StringComparison.Ordinal);
        var detail = await GetAsync(w.Luis.Client, p);
        Assert.Equal(2, (detail["entries"] as JsonArray)?.Count);
    }

    [Fact] // SAF-47 design / S17c: entries are for post_sign fields of a current permit only: hazards (not post_sign) 422 permit_field_invalid; an entry on a pending permit 409 permit_not_current; an unknown field 422; a tester label of 41 characters 422; nothing stored
    public async Task SAF47_AC3_GivenWrongEntries_WhenPosted_ThenRefusedNothingStored()
    {
        var w = await WorldAsync(fx, "c-ac3n");
        var v1 = await PublishedAsync(fx, w, Cse);
        var current = await CurrentCseAsync(fx, w, v1, "P-0015");
        var pending = await CseAsync(w, v1, "P-0016");

        await R9Calc.RefusedAsync(await EntryAsync(w.Pat.Client, current, EntryBody("hazards", "More hazards")), 422, FieldInvalid, null, "entry on a non post-sign field");
        await R9Calc.RefusedAsync(await EntryAsync(w.Pat.Client, current, EntryBody("no_such_field", "x")), 422, FieldInvalid, null, "entry on an unknown field");
        await R9Calc.RefusedAsync(await EntryAsync(w.Pat.Client, current, EntryBody("test_results", "O2 20.9", new string('J', 41))), 422, null, null, "tester label of 41 characters");
        await R9Calc.RefusedAsync(await EntryAsync(w.Pat.Client, pending, EntryBody("test_results", "O2 20.9", "J.M.")), 409, NotCurrent, null, "entry on a pending permit");
        Assert.Equal(0L, await EntryCountAsync(fx, w.X.Org, current));
        Assert.Equal(0L, await EntryCountAsync(fx, w.X.Org, pending));
    }

    [Fact] // SAF-47 / concurrency: two test results posted at the same time with different operation ids are seq 1 and seq 2 (no lost entry, no 500)
    public async Task SAF47_AC3_GivenConcurrentEntries_WhenPosted_ThenBothStoredInSequence()
    {
        var w = await WorldAsync(fx, "c-ac3c");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0017");
        var results = await Task.WhenAll(
            EntryAsync(w.Pat.Client, p, EntryBody("test_results", "O2 20.9, reading A", "J.M.")),
            EntryAsync(w.Sam.Client, p, EntryBody("test_results", "O2 20.9, reading B", "K.H.")));
        Assert.All(results, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(["1", "2"], (await EntriesAsync(fx, w.X.Org, p)).Select(r => r.Split('|')[1]).ToArray());
    }

    // ============================================================================ AC4

    [Fact] // SAF-47-AC4: entry_supervisor names Dana; Mei (holds the entry_supervisor role at Plant 1) signs slot 1: 403 permit_signer_not_named; no signature
    public async Task SAF47_AC4_GivenRoleHolderNotNamed_WhenSigning_Then403()
    {
        var w = await WorldAsync(fx, "c-ac4");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CseAsync(w, v1, "P-0012");
        await R9Calc.RefusedAsync(await R5.SignSlotAsync(fx, w.Mei, p, 1), 403, SignerNotNamed, null, "Mei signs a permit naming Dana");
        Assert.Equal(0L, await SignaturesAsync(fx, w.X.Org, p));
    }

    [Fact] // SAF-47 design / S17e: the person kind accepts only a user holding the field's role at the site: naming Pat (no entry_supervisor role) is 422 permit_person_role_missing at save (create and PUT), a value that is not a user id is 422; no permit is created
    public async Task SAF47_PersonKind_GivenUserWithoutRole_WhenSaved_Then422()
    {
        var w = await WorldAsync(fx, "c-person");
        var v1 = await PublishedAsync(fx, w, Cse);
        await R9Calc.RefusedAsync(await CreateAsync(w.Luis.Client, PermitBody(v1, "asset", w.Tank, "P-0018", CseValues(w, v => v["entry_supervisor"] = w.Pat.Id.ToString()), 240)),
            422, PersonRoleMissing, null, "naming Pat as entry supervisor");
        await R9Calc.RefusedAsync(await CreateAsync(w.Luis.Client, PermitBody(v1, "asset", w.Tank, "P-0018", CseValues(w, v => v["entry_supervisor"] = "Dana Reyes"), 240)),
            422, null, null, "a name instead of a user id");
        Assert.Equal(0L, await PermitsNumberedAsync(fx, w.X.Org, "P-0018"));

        var p = await CseAsync(w, v1, "P-0019");
        var view = await GetAsync(w.Luis.Client, p);
        await R9Calc.RefusedAsync(await PutAsync(w.Luis.Client, p, new Dictionary<string, object?>
        {
            ["fieldValues"] = CseValues(w, v => v["entry_supervisor"] = w.Pat.Id.ToString()), ["rowVersion"] = (int)view["rowVersion"]!,
        }), 422, PersonRoleMissing, null, "PUT naming Pat");
    }

    // ============================================================================ AC5

    [Fact] // SAF-47-AC5: a Bravo user and an Alpha user outside Plant 1 read P-0012 and add an entry: 404 with the unknown-id body, no entry; NC1 an Alpha user at Plant 1 reads it (200); NC2 adds an entry (201)
    public async Task SAF47_AC5_GivenOutsiders_WhenReadingAndAddingEntry_Then404AndNc()
    {
        var w = await WorldAsync(fx, "c-ac5");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0012");
        var b = await BravoAsync(fx, "c-ac5");
        var outsider = await R4P.PersonAsync(fx, w.X, "Olga", [w.X.Main], "work_orders.view", "work_orders.execute");
        foreach (var (c, who) in new[] { (b.AdminA, "Bravo"), (outsider.Client, "outsider") })
        {
            var unknown = await UnknownPermitBodyAsync(c);
            Assert.Equal(unknown, await R5.NotFoundAsync(await c.GetAsync($"{Permits}/{p}"), $"{who} reads P-0012"));
            Assert.Equal(unknown, await R5.NotFoundAsync(await EntryAsync(c, p, EntryBody("test_results", "O2 20.9", "X")), $"{who} adds an entry"));
        }

        Assert.Equal(0L, await EntryCountAsync(fx, w.X.Org, p));
        await GetAsync(w.Pat.Client, p); // NC1
        await R12Rec.CreatedAsync(await EntryAsync(w.Pat.Client, p, EntryBody("test_results", "O2 20.9 percent", "J.M.")), "NC2: an entry at Plant 1");
    }

    // ============================================================================ AC6

    [Fact] // SAF-47-AC6: X-Client-Operation-Id 0192f0aa-4700-7000-8000-000000000012 sent twice: one permit_field_entry and one workorders.permit.field_entered; the repeat answers 200 with the same entry
    public async Task SAF47_AC6_GivenSameOperationId_WhenSentTwice_ThenOneEntry()
    {
        var w = await WorldAsync(fx, "c-ac6");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0012");
        const string op = "0192f0aa-4700-7000-8000-000000000012";
        var first = await EntryAsync(w.Pat.Client, p, EntryBody("test_results", "O2 20.9 percent", "J.M."), op);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var again = await EntryAsync(w.Pat.Client, p, EntryBody("test_results", "O2 20.9 percent", "J.M."), op);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(R9Calc.Id(await R9Calc.OkAsync(first, "first")), R9Calc.Id(await R9Calc.OkAsync(again, "replay")));
        Assert.Equal(1L, await EntryCountAsync(fx, w.X.Org, p));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.X.Org, FieldEntered, p));
    }

    [Fact] // SAF-47-AC6: with workorders.permit.field_entered refused, the entry request fails and no permit_field_entry row exists
    public async Task SAF47_AC6_GivenAuditFails_WhenEntryAdded_ThenNoEntry()
    {
        var w = await WorldAsync(fx, "c-ac6a");
        var v1 = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, v1, "P-0012");
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.X.Org, FieldEntered, () => EntryAsync(w.Pat.Client, p, EntryBody("test_results", "O2 20.9 percent", "J.M.")));
        Assert.False(res.IsSuccessStatusCode, "the entry fails with its audit row");
        Assert.Equal(0L, await EntryCountAsync(fx, w.X.Org, p));
    }

    // ============================================================================ AC7

    [Fact] // SAF-47-AC7: cse_entry v1 as loaded is legally required: the published version is a hard stop and a permit on it answers hardStop true (the Run 9 start gate refuses without override, PEN-34-AC2)
    public async Task SAF47_AC7_GivenLoadedTemplate_WhenPublished_ThenHardStop()
    {
        var w = await WorldAsync(fx, "c-ac7");
        var v1 = await PublishedAsync(fx, w, Cse);
        Assert.Equal("true", R9Calc.S(await VersionViewAsync(w.X.AdminA, v1), "hardStop"));
        var p = await CseAsync(w, v1, "P-0012");
        Assert.Equal("true", R9Calc.S(await GetAsync(w.Luis.Client, p), "hardStop"));
    }
}
