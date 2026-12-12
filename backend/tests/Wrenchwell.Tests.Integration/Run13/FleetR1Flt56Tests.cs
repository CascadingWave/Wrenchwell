using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R1, FLT-56 (red first, a foundation item): protected attributes change only through the approval path, never by import, bulk edit,
/// rule or AI (contract 3, 4, 5; Q10). A non-person changing a protected field or attribute is 403 protected_attribute_person_only (the entry
/// says regulated_action_person_only; contract 4 wins for fields and attributes) with one assets.protectedfield.refused row in its own
/// transaction (actor kind, field, source); a person's change needs a reason of 10 to 500 characters and writes assets.protectedfield.changed.
/// FLT-56-AC4 (pack settings need two people) is MOVED to R2 (contract 8, F1217) and is not written here; AC5's "drafts a change to Alpha's
/// rule set" half moves with it. The rule and AI actors are driven through AssetService.UpdateAsync in a unit of work (R12Rec.InvokeAsync).
/// </summary>
public sealed class FleetR1Flt56Tests(TestDatabase fx)
{
    [Fact] // FLT-56-AC1: on 10 February an API key with assets.edit and fleet.edit setting safetyCritical true and changing T-101's class to Trailer: both 403 person-only, the asset unchanged, two assets.protectedfield.refused rows with the key's actor kind, the field and the source
    public async Task FLT56_AC1_GivenApiKey_WhenSafetyCriticalAndClassChanged_Then403TwoRefusals()
    {
        var w = await WorldAsync(fx, "56a1", At(2, 10, 9));
        var t101 = await VehicleAsync(fx, w, "T-101");
        var trailer = await fx.ClassAsync(w.Org, "Trailer " + Hex(4));
        var key = await KeyClientAsync(fx, w, "assets.view", "assets.edit", "fleet.edit");

        var safety = await KeySendAsync(key, HttpMethod.Put, $"{F13.Assets}/{t101}", await UpdateBodyAsync(w.Dana, t101, b => b["safetyCritical"] = true));
        await R9Calc.RefusedAsync(safety, 403, AttributePersonOnly, null, "the key sets safety critical");
        var cls = await KeySendAsync(key, HttpMethod.Put, $"{F13.Assets}/{t101}", await UpdateBodyAsync(w.Dana, t101, b =>
        {
            b["classId"] = trailer;
            b["reason"] = "Reclassified by the integration";
        }));
        await R9Calc.RefusedAsync(cls, 403, AttributePersonOnly, null, "the key changes the class");

        Assert.Equal("false", await AssetColumnAsync(fx, w.Org, t101, "safety_critical"));
        Assert.Equal(w.VehicleClass.ToString(), await AssetColumnAsync(fx, w.Org, t101, "asset_class_id"));
        Assert.Equal(2L, await RefusalsAsync(fx, w.Org, t101, KeyKinds));
        var text = await AuditTextAsync(fx, w.Org, ProtectedRefused, t101);
        Assert.Contains("safety_critical", text, StringComparison.Ordinal);
        Assert.Contains("asset_class_id", text, StringComparison.Ordinal);
    }

    [Fact] // FLT-56-AC2: Hannah setting safety critical true without a reason is 422; with "Carries passengers on the shuttle route" it saves and one assets.protectedfield.changed row carries old false, new true, her user and a person's actor kind, in the same transaction
    public async Task FLT56_AC2_GivenPerson_WhenSafetyCriticalWithAndWithoutReason_Then422ThenAudited()
    {
        var w = await WorldAsync(fx, "56a2", At(2, 10, 9));
        var hannah = await HannahAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101");
        await R9Calc.RefusedAsync(await EditAsync(w, hannah.Client, t101, b => b["safetyCritical"] = true), 422, null, null, "safety critical without a reason");
        Assert.Equal("false", await AssetColumnAsync(fx, w.Org, t101, "safety_critical"));
        await R9Calc.OkAsync(await EditAsync(w, hannah.Client, t101, b =>
        {
            b["safetyCritical"] = true;
            b["reason"] = "Carries passengers on the shuttle route";
        }), "safety critical with a reason");
        Assert.Equal("true", await AssetColumnAsync(fx, w.Org, t101, "safety_critical"));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, ProtectedChanged, t101));
        var text = await AuditTextAsync(fx, w.Org, ProtectedChanged, t101);
        foreach (var t in new[] { "false", "true", "Carries passengers on the shuttle route", hannah.Id.ToString() }) Assert.Contains(t, text, StringComparison.Ordinal);
        Assert.True(text.StartsWith("user ", StringComparison.Ordinal) || text.StartsWith("human ", StringComparison.Ordinal), "a person's actor kind: " + text);
    }

    [Fact] // FLT-56-AC3: an import by Hannah changing T-101's class and ownership imports no protected value and reports "Class and ownership of a fleet vehicle cannot change by import"; a rule set_field on safety_critical and an AI request are refused with source rule and ai; three refusal rows; an ordinary asset's non-protected column still imports (negative control)
    public async Task FLT56_AC3_GivenImportRuleAndAi_WhenProtectedFieldsChanged_ThenRefusedBySource()
    {
        var w = await WorldAsync(fx, "56a3", At(2, 10, 9));
        var t101 = await VehicleAsync(fx, w, "T-101");
        var pump = await fx.ClassAsync(w.Org, "Pump " + Hex(4));
        var yard = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT location_id FROM app.asset WHERE id = @a", ("a", t101)));
        var pump9 = await R4Assets.CreateAssetAsync(w.Dana, R4Assets.NewAsset(pump, yard, "Pump 9", "P-9-" + Hex(4).ToUpperInvariant()));
        var (vKey, pKey, lKey) = ("VEH-" + Hex(6).ToUpperInvariant(), "PMP-" + Hex(6).ToUpperInvariant(), "LOC-" + Hex(6).ToUpperInvariant());
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET external_key = @k WHERE id = @a", ("k", vKey), ("a", t101));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET external_key = @k WHERE id = @a", ("k", pKey), ("a", pump9));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.location_node SET external_key = @k WHERE id = @l", ("k", lKey), ("l", yard));
        var pumpName = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.asset_class WHERE id = @c", ("c", pump)));
        var v = await DetailAsync(w.Dana, t101);
        var p = await DetailAsync(w.Dana, pump9);
        var csv = R5Imports.AssetHeader + "," + Ownership + "\n"
            + $"{vKey},{R9Calc.S(v, "name")},{pumpName},{lKey},{R9Calc.S(v, "tag")},{R9Calc.S(v, "serialNumber")},{R9Calc.S(v, "manufacturer")},{R9Calc.S(v, "model")},,,,,,,,,no,leased\n"
            + $"{pKey},{R9Calc.S(p, "name")},{pumpName},{lKey},{R9Calc.S(p, "tag")},,,,Refurbished impeller,,,,,,,,no,\n";
        var batch = R5Imports.Id(await R5Imports.StageAsync(w.Dana, "assets", csv));
        await R5Imports.CommitAsync(w.Dana, batch, "update", skip: true);
        var rows = await R5Imports.RowsAsync(w.Dana, batch);
        // Developer F1240 (RS audit, conservative): the asset import has no attribute columns, so the ownership column is ignored (never applied) and
        // the class change is refused by the person-only guard with its own wording
        Assert.Contains(ImportClassText, rows.Single(r => r.ToJsonString().Contains(vKey, StringComparison.Ordinal)).ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(w.VehicleClass.ToString(), await AssetColumnAsync(fx, w.Org, t101, "asset_class_id"));
        Assert.Equal("carrier_owned", await AttrValueAsync(w.Dana, t101, Ownership));
        Assert.Equal("Refurbished impeller", await AssetColumnAsync(fx, w.Org, pump9, "description")); // negative control

        var rv = await R4Assets.RowVersionAsync(w.Dana, t101);
        var body = await UpdateBodyAsync(w.Dana, t101, b =>
        {
            b["safetyCritical"] = true;
            b["reason"] = "Rule: passenger route vehicles are safety critical";
        });
        var rule = await R12Rec.InvokeAsync(w.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "AssetService", "UpdateAsync", body, [t101]);
        var ai = await R12Rec.InvokeAsync(w.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "AssetService", "UpdateAsync", body, [t101]);
        foreach (var (ex, who) in new[] { (rule, "rule"), (ai, "ai") })
            Assert.True(ex is CodedException { Status: 403 } c && c.Code == AttributePersonOnly, $"{who}: refused person-only: {R12Rec.Show(ex)}");
        Assert.Equal("false", await AssetColumnAsync(fx, w.Org, t101, "safety_critical"));
        Assert.Equal(rv, await R4Assets.RowVersionAsync(w.Dana, t101));
        var text = await AuditTextAsync(fx, w.Org, ProtectedRefused, t101);
        Assert.Contains("rule", text, StringComparison.Ordinal);
        Assert.Contains("ai", text, StringComparison.Ordinal);
        Assert.Equal(3L, await AuditNamingAsync(fx, w.Org, ProtectedRefused, t101));
    }

    [Fact] // FLT-56-AC5: Bravo's administrator and an Alpha user with fleet.edit at Depot South only changing a protected field of T-101 get the unknown-asset 404 (same body); no audit row is written for Alpha's vehicle
    public async Task FLT56_AC5_GivenOtherOrgOrOutOfSite_WhenChangingProtectedField_Then404NoAudit()
    {
        var w = await WorldAsync(fx, "56a5", At(2, 10, 9));
        var t101 = await VehicleAsync(fx, w, "T-101");
        var bravo = await BravoAsync(fx, "56a5");
        var southEditor = await R4P.PersonAsync(fx, w.X, "Sam", [w.South], "assets.view", "assets.edit", "fleet.view", "fleet.edit");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (southEditor.Client, "Depot South editor") })
        {
            var body = await UpdateBodyAsync(w.Dana, t101, b =>
            {
                b["safetyCritical"] = true;
                b["reason"] = "Carries passengers on the shuttle route";
            });
            var unknown = await NotFoundAsync(await PutAsync(c, Guid.CreateVersion7(), body), "unknown asset");
            Assert.Equal(unknown, await NotFoundAsync(await PutAsync(c, t101, body), who + " changes T-101"));
        }

        Assert.Equal("false", await AssetColumnAsync(fx, w.Org, t101, "safety_critical"));
        Assert.Equal(0L, await AuditNamingAsync(fx, w.Org, ProtectedChanged, t101));
        Assert.Equal(0L, await AuditNamingAsync(fx, w.Org, ProtectedRefused, t101));
    }

    [Fact] // FLT-56-AC5 NC1/NC2: Hannah changes her vehicle's protected field with a reason (200) and the change is audited (the R2 rule set half moved with AC4)
    public async Task NC1_FLT56_AC5_GivenHannah_WhenChangingProtectedField_ThenServedAndAudited()
    {
        var w = await WorldAsync(fx, "56a5n", At(2, 10, 9));
        var hannah = await HannahAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101");
        await R9Calc.OkAsync(await EditAsync(w, hannah.Client, t101, b =>
        {
            b["safetyCritical"] = true;
            b["reason"] = "Carries passengers on the shuttle route";
        }), "NC1: Hannah changes her vehicle");
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, ProtectedChanged, t101)); // NC2: the write path writes for an in-site person
    }

    [Fact] // FLT-56-AC6: two persons changing T-101's class with the same rowVersion: the first wins, the second gets the existing 409; with assets.protectedfield.changed refused at the database the field change and its audit roll back together
    public async Task FLT56_AC6_GivenSameRowVersionAndFailingWriter_WhenClassChanged_ThenOne409AndRollback()
    {
        var w = await WorldAsync(fx, "56a6", At(2, 10, 9));
        var hannah = await HannahAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101");
        var pump = await fx.ClassAsync(w.Org, "Pump " + Hex(4));
        var trailer = await fx.ClassAsync(w.Org, "Trailer " + Hex(4));
        var a = await UpdateBodyAsync(w.Dana, t101, b =>
        {
            b["classId"] = pump;
            b["reason"] = "Unit converted to a stationary pump skid";
        });
        var b2 = await UpdateBodyAsync(w.Dana, t101, b =>
        {
            b["classId"] = trailer;
            b["reason"] = "Unit is a trailer, not a power unit";
        });
        var both = await Task.WhenAll(PutAsync(hannah.Client, t101, a), PutAsync(w.Dana, t101, b2));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        // QA fix after green run 1: the existing concurrency answer of PUT /assets/{id} is 412 (ConcurrencyException), not 409
        Assert.Equal(HttpStatusCode.PreconditionFailed, both.Single(r => !r.IsSuccessStatusCode).StatusCode);

        var t102 = await VehicleAsync(fx, w, "T-102");
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, ProtectedChanged, async () => await EditAsync(w, hannah.Client, t102, b =>
        {
            b["safetyCritical"] = true;
            b["reason"] = "Carries passengers on the shuttle route";
        }));
        Assert.False(res.IsSuccessStatusCode, $"the change fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal("false", await AssetColumnAsync(fx, w.Org, t102, "safety_critical"));
        Assert.Equal(0L, await AuditNamingAsync(fx, w.Org, ProtectedChanged, t102));
    }
}
