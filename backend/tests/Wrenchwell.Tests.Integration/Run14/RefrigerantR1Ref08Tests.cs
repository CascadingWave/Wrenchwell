using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R1, REF-08 (red first, REUSE of the protected-attribute guard, RR2: refusal, not a queue): import, AI, rule, API key and sync sources
/// are refused with one audited refusal each (own unit) and nothing written; a person with refrigerant.administer changes a protected value with
/// a reason; both marks matter (a planted copy missing protected_fields lets an import acting as a person through, the structural half is
/// Run14RoundR1Tests); pack rule values cannot be changed by a tenant path. Non-person sources run through AttributeValueService.SetAsync in a
/// unit of work with the actor set (Q7; no asset-import attribute column exists, F1240).
/// </summary>
public sealed class RefrigerantR1Ref08Tests(TestDatabase fx)
{
    private async Task<(W W, Guid A)> ChargedAsync(string key)
    {
        var w = await WorldAsync(fx, key, At(3, 1, 9));
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        await SetAttrOkAsync(w.Dana, a, FullCharge, "100", Dy(1, 1));
        return (w, a);
    }

    // QA fix after run 3: audit_event.source is a closed list (ui, api, import_batch, migration, job, public); RefusalAudit stores ai, rule and
    // sync as job, and the real source travels in the refusal payload (new_value.source), so either place is read
    private Task<long> RefusalsAsync(W w, Guid a, string actorKind, string source) =>
        fx.CountAsync(w.Org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_kind = @k
            AND (coalesce(source, '') = @s OR new_value ->> 'source' = @s)
            AND (entity_id = @e OR new_value::text LIKE '%' || @t || '%')
            """, ("a", ProtectedRefused), ("k", actorKind), ("s", source), ("e", a), ("t", a.ToString()));

    [Fact] // REF-08-AC1: an import row setting the charge to 120 is 403 protected_attribute_person_only "Full charge of a refrigerant appliance cannot change by import", one refusal row (field, actor kind, source import_batch) in its own unit; the charge is still 100 and no history row was added
    public async Task REF08_AC1_GivenImportRow_WhenChargeChanged_ThenRefusedAndLogged()
    {
        var (w, a) = await ChargedAsync("08a1");
        var ex = await AttrAsActorAsync(w.Org, ActorKind.User, w.X.O.Admin2Id, "import_batch", a, FullCharge, "120", Dy(3, 1));
        Assert.True(Is403(ex, AttrPersonOnly), "the import row is refused person-only: " + R12Rec.Show(ex));
        Assert.Matches(@"^Full charge( \(lb\))? of a refrigerant appliance cannot change by import", ex!.Message); // QA fix after run 1: the label carries its unit
        Assert.Equal(1L, await RefusalsAsync(w, a, "user", "import_batch"));
        Assert.Contains(FullCharge, await AuditTextAsync(fx, w.Org, ProtectedRefused, a), StringComparison.Ordinal);
        Assert.Single(await AttrRowsAsync(fx, w.Org, a, FullCharge));
        Assert.Equal(100m, decimal.Parse(await F13Value(w, a, Dy(3, 2)) ?? "-1", System.Globalization.CultureInfo.InvariantCulture)); // QA fix after run 2: compare as a decimal
    }

    private static Task<string?> F13Value(W w, Guid a, string on) => Wrenchwell.Tests.Integration.Run13.F13.AttrValueAsync(w.Dana, a, FullCharge, on);

    [Fact] // REF-08-AC2: an AI actor, a rule set_field, a service-account API key and a sync source aimed at ref_category or ref_rule_set: each 403, exactly one refusal row per attempt with its actor kind and source, nothing in the history, the value unchanged
    public async Task REF08_AC2_GivenAiRuleKeyAndSync_WhenProtectedWritten_ThenEachRefusedOnce()
    {
        var (w, a) = await ChargedAsync("08a2");
        await SetAttrOkAsync(w.Dana, a, Category, "commercial_refrigeration", Dy(1, 1));
        foreach (var (kind, source, db) in new[] { (ActorKind.Ai, "ai", "ai"), (ActorKind.Rule, "rule", "rule"), (ActorKind.User, "sync", "user") })
        {
            var ex = await AttrAsActorAsync(w.Org, kind, kind == ActorKind.User ? w.DanaId : Guid.CreateVersion7(), source, a, Category, "comfort_cooling", Dy(3, 1));
            Assert.True(Is403(ex, AttrPersonOnly, ProtectedActor), $"{source}: refused: {R12Rec.Show(ex)}");
            Assert.Equal(1L, await RefusalsAsync(w, a, db, source));
        }

        var key = await KeyClientAsync(fx, w, "assets.view", "assets.edit", "refrigerant.view", "refrigerant.edit"); // QA fix after run 1: a service account cannot hold administer
        var res = await KeySendAsync(key, HttpMethod.Post, AttrPath(a, RuleSet),
            new Dictionary<string, object?> { ["value"] = "rule_84_106", ["effectiveFrom"] = Dy(3, 1), ["editKind"] = "changed", ["reason"] = "Set by the integration" });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_kind = ANY(@k) AND (entity_id = @e OR new_value::text LIKE '%' || @t || '%')",
            ("a", ProtectedRefused), ("k", KeyKinds), ("e", a), ("t", a.ToString())));
        Assert.Single(await AttrRowsAsync(fx, w.Org, a, Category));
        Assert.Empty(await AttrRowsAsync(fx, w.Org, a, RuleSet));
    }

    [Fact] // REF-08-AC3: Dana changes ref_category with "Reclassified after the site survey": the row, records.attribute.changed and assets.protectedfield.changed with a person's actor kind, source ui, the reason, old and new; a Technician is 403 naming refrigerant.administer and writes nothing
    public async Task REF08_AC3_GivenPersonWithAdminister_WhenProtectedChanged_ThenStoredAndAudited()
    {
        var (w, a) = await ChargedAsync("08a3");
        await SetAttrOkAsync(w.Dana, a, Category, "commercial_refrigeration", Dy(1, 1));
        var tomas = await TomasAsync(fx, w);
        Assert.Equal(HttpStatusCode.Forbidden, (await SetAttrAsync(tomas.Client, a, Category, "comfort_cooling", Dy(3, 1), reason: "Reclassified after the site survey")).StatusCode); // F1309
        Assert.Single(await AttrRowsAsync(fx, w.Org, a, Category));

        await SetAttrOkAsync(w.Dana, a, Category, "comfort_cooling", Dy(3, 1), reason: "Reclassified after the site survey");
        Assert.Equal(2, (await AttrRowsAsync(fx, w.Org, a, Category)).Count);
        var text = await AuditTextAsync(fx, w.Org, ProtectedChanged, a);
        foreach (var t in new[] { "Reclassified after the site survey", "commercial_refrigeration", "comfort_cooling", w.DanaId.ToString() }) Assert.Contains(t, text, StringComparison.Ordinal);
        Assert.True(text.StartsWith("user ", StringComparison.Ordinal) || text.Contains("human", StringComparison.Ordinal), "a person's actor kind: " + text);
        Assert.Contains(" ui ", " " + text.Split(" | ").Last(), StringComparison.Ordinal);
    }

    [Fact] // REF-08-AC4 (integration half): on a planted copy where ref_full_charge is protected:true but missing from protected_fields, an import acting as a person passes the source check (why the second mark is mandatory)
    public async Task REF08_AC4_GivenPlantedCopyMissingSecondMark_WhenImportAsPerson_ThenPasses()
    {
        var (w, code) = await CopyWorldAsync(fx, "08a4", At(3, 1, 9), change: root =>
        {
            var pf = (ClassConfig(root)["protected_fields"] as JsonArray)!;
            var hit = pf.FirstOrDefault(n => (string?)n == "attribute:" + FullCharge);
            if (hit is not null) pf.Remove(hit);
        });
        Assert.StartsWith("qa14", code, StringComparison.Ordinal);
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        var ex = await AttrAsActorAsync(w.Org, ActorKind.User, w.DanaId, "import_batch", a, FullCharge, "120", Dy(3, 1));
        Assert.True(ex is null, "with one mark only the import acting as a person passes the source check: " + R12Rec.Show(ex));
        Assert.Single(await AttrRowsAsync(fx, w.Org, a, FullCharge));
    }

    [Fact] // REF-08-AC5: a tenant API key calling the rules routes naming refrigerant.rule.84_106.applicability gets 403 or 404; ww_app cannot UPDATE or INSERT the pack rule values; the advisory still reads 15
    public async Task REF08_AC5_GivenPackRuleSet_WhenTenantPathsWrite_ThenRefused()
    {
        var w = await WorldAsync(fx, "08a5", At(3, 1, 9));
        var key = await KeyClientAsync(fx, w, "assets.view"); // QA fix after run 2: a service account can hold no configuration scope
        var draft = await KeySendAsync(key, HttpMethod.Post, R14.V1 + "/rules/drafts", new Dictionary<string, object?>
        {
            ["name"] = Rule84, ["effectiveFrom"] = Dy(4, 1), ["citation"] = "QA tenant draft", ["values"] = new[] { new { key = "weight_threshold_lb", kind = "number", value = 1 } },
        });
        Assert.True(draft.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"a tenant draft of the pack rule set is refused: {(int)draft.StatusCode} {await TextAsync(draft)}");

        var setId = await R12Pack.OwnerAsync<Guid>(fx, "SELECT id FROM rules.rule_set WHERE org_id IS NULL AND name = @n ORDER BY version LIMIT 1", ("n", Rule84));
        Assert.NotNull(await fx.AsAppAsync(w.Org, c => R9Calc.TryAsync(c, "UPDATE rules.rule_value SET value_number = 1 WHERE rule_set_id = @s", ("s", setId))));
        Assert.NotNull(await fx.AsAppAsync(w.Org, c => R9Calc.TryAsync(c, """
            INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, citation, effective_from, created_by, updated_by)
            VALUES (NULL, uuidv7(), @s, 'qa_extra', 'number', 1, 'QA', DATE '2027-01-01', @u, @u)
            """, ("s", setId), ("u", w.DanaId))));

        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        await SetAttrOkAsync(w.Dana, a, FullCharge, "20", Dy(1, 1));
        Assert.Equal("15", R9Calc.S(CheckOf(Set(await AdvisoryOkAsync(w.Dana, a, Dy(3, 1)), "84_106"), "weight"), "threshold")?.Split('.')[0]);
    }

    [Fact] // REF-08-AC6: Bravo's protected write is the unknown-id 404; a refused import retried five times writes five refusal rows and never a value; two persons posting the same changed value from one date at once: one wins, the other 409 attribute_effective_date_taken
    public async Task REF08_AC6_GivenOtherOrgRetriesAndRace_WhenProtectedWritten_Then404RefusalsAndOneWins()
    {
        var (w, a) = await ChargedAsync("08a6");
        var bravo = await BravoAsync(fx, "08a6");
        await SameNotFoundAsync(() => SetAttrAsync(bravo.AdminA, Guid.CreateVersion7(), Category, "comfort_cooling", Dy(3, 1)),
            () => SetAttrAsync(bravo.AdminA, a, Category, "comfort_cooling", Dy(3, 1)), "Bravo writes a protected attribute");
        for (var i = 0; i < 5; i++) await AttrAsActorAsync(w.Org, ActorKind.User, w.DanaId, "import_batch", a, FullCharge, "120", Dy(3, 1));
        Assert.Equal(5L, await RefusalsAsync(w, a, "user", "import_batch"));
        Assert.Single(await AttrRowsAsync(fx, w.Org, a, FullCharge));

        var c1 = await CoordinatorAsync(fx, w, "CoordA");
        var both = await Task.WhenAll(SetAttrAsync(c1.Client, a, Category, "comfort_cooling", Dy(3, 1)), SetAttrAsync(w.Dana, a, Category, "comfort_cooling", Dy(3, 1)));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(both.Single(r => !r.IsSuccessStatusCode), 409, DateTaken, null, "the second write");
    }

    [Fact] // REF-08-AC6 NC1/NC2: Dana writes (200); a Bravo administrator writes a Bravo appliance (200)
    public async Task NC1_REF08_AC6_GivenOwnOrg_WhenProtectedWritten_ThenServed()
    {
        var (w, a) = await ChargedAsync("08a6n");
        await SetAttrOkAsync(w.Dana, a, Category, "comfort_cooling", Dy(3, 1)); // NC1
        var b = await BravoWorldAsync(fx, "08a6n");
        var (brtu, _) = await EquipmentAsync(fx, b, "RTU-1");
        await SetAttrOkAsync(b.Dana, await ApplianceAsync(fx, b, "RTU-1 circuit A", brtu), Category, "comfort_cooling", Dy(3, 1)); // NC2
    }
}
