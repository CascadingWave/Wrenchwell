using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R6;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R6, REF-62 (QA H27, red first): the type match warning by appliance pressure class. The shipped list is EMPTY (RR23), so the
/// positive scenarios load a QA copy (R1 Q2 pattern) carrying one test flag ref_pressure_low&lt;hex&gt; (family ref_pressure_class, the spec's
/// additive key; FINDING: flag_definitions already carry a key "family" holding the pack family, so the builders must either reuse it with the
/// new meaning or name another key; the copy writes family ref_pressure_class) and two requirement rows (subject asset_flag, any_of_group
/// ref_pressure_low.any, Types III and Universal, warn at assignment). H28 (disclosed test edit): the builders chose the new key "exclusive_group"
/// (flag_definitions "family" keeps the pack family, family_code), so the copy writes exclusive_group ref_pressure_class. Work orders on the appliance are plain corrective orders
/// (R12Proc.OrderOnAsync); asset flags merge with them (spec 5).
/// </summary>
public sealed class RefrigerantR6Ref62Tests(TestDatabase fx)
{
    private static JsonObject TypeObj(string code, string name) => new()
    {
        ["code"] = code, ["name"] = name, ["requires_evidence"] = false, ["requires_expiry"] = false, ["person_only"] = true,
    };

    private static JsonObject Row(string flag, string typeCode, string typeName) => new()
    {
        ["code"] = $"{flag}_{typeCode}", ["qualification_type"] = TypeObj(typeCode, typeName), ["subject_kind"] = "asset_flag", ["subject_ref"] = flag, ["mode"] = "warn",
        ["check_at"] = new JsonArray("assignment"), ["any_of_group"] = flag + ".any", ["citation"] = "QA test content; unverified", ["status"] = "unverified",
    };

    private sealed record Pw(W W, string Low, string Small, R2Pack.Person Hannah, R2Pack.Person Planner);

    /// <summary>A copy world with the low and small pressure classes (one family) and the low group (Types III, Universal).</summary>
    private async Task<Pw> PressureWorldAsync(string key, Action<JsonObject>? extra = null)
    {
        var low = "ref_pressure_low" + R9Calc.Hex(4);
        var small = "ref_pressure_small" + R9Calc.Hex(4);
        var (w, _) = await CopyWorldAsync(fx, "6" + key, T(Date(7, 9), 8), ContentVersionR6, change: root =>
        {
            var c = Content(root);
            Content(root)["flag_exclusive_groups"] = new JsonArray(new JsonObject { ["code"] = PressureFamily, ["label"] = "Pressure class (QA)", ["citation"] = "QA; unverified" }); // H28 disclosed: the copy keeps the declared group
            c["flag_definitions"] = new JsonArray(
                new JsonObject { ["code"] = low, ["label"] = "Low pressure (QA)", ["applies_to"] = "asset", ["protected"] = true, ["exclusive_group"] = PressureFamily, ["citation"] = "QA; unverified" },
                new JsonObject { ["code"] = small, ["label"] = "Small appliance (QA)", ["applies_to"] = "asset", ["protected"] = true, ["exclusive_group"] = PressureFamily, ["citation"] = "QA; unverified" });
            c["qualification_requirements"] = new JsonArray(Row(low, "refrigerant_type_iii", TypeIII), Row(low, "refrigerant_universal", Universal));
            extra?.Invoke(root);
        });
        return new Pw(w, low, small, await HannahAsync(fx, w), await PlannerAsync(fx, w));
    }

    /// <summary>The type named <paramref name="name"/> in the organization, created through the types route when the copy did not provision it.</summary>
    private async Task<Guid> TypeAsync(W w, string name)
    {
        var ids = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.qualification_type WHERE lower(btrim(name)) = lower(btrim(@n))", ("n", name)));
        return ids.Count == 1 ? Guid.Parse(ids[0]) : await R4P.QualTypeAsync(w.Dana, name);
    }

    private async Task<R2Pack.Person> HolderAsync(Pw p, string who, string type)
    {
        var person = await TechAsync(fx, p.W, who);
        var t = await TypeAsync(p.W, type);
        await R9Calc.OkAsync(await AddCertAsync(p.Hannah.Client, person.Id, CertBody(t, "N-" + R9Calc.Hex(5).ToUpperInvariant(), Date(1, 5, -2))), $"{who} holds {type}");
        return person;
    }

    private async Task<Guid> ChillerAsync(Pw p, string name, string? flag)
    {
        var (eq, _) = await EquipmentAsync(fx, p.W, name.Split(' ')[0]);
        var a = await ApplianceAsync(fx, p.W, name, eq);
        if (flag is not null) await R9Calc.OkAsync(await R4P.AssetFlagAsync(p.W.Dana, a, flag, "Nameplate read by the site engineer"), $"{name}: {flag}");
        return a;
    }

    [Fact] // REF-62-AC1 (integration half; the file half is structural): with the shipped content (no class list) a Type I holder assigned to RA-114 work gets no type warning at all
    public async Task REF62_AC1_GivenShippedEmptyList_WhenAssigned_ThenNoTypeWarning()
    {
        var c = await ChainWorldAsync(fx, "662a1");
        var wo = await LeakOrderAsync(c.L.Dana, c.Record);
        var hannah = await HannahAsync(fx, c.L.W);
        var planner = await PlannerAsync(fx, c.L.W);
        var lena = await TechAsync(fx, c.L.W, "Lena");
        await CertOkAsync(fx, c.L.Org, hannah.Client, lena.Id, TypeI, "T1-00301", Date(1, 5, -2));
        var codes = CheckCodes(await R9Calc.OkAsync(await CheckAsync(planner.Client, wo, lena.Id), "the check"));
        Assert.False(codes.Any(x => x.StartsWith("qualification", StringComparison.Ordinal)), $"no type warning with the class list empty: {string.Join(",", codes)}");
        // H28 (disclosed test edit): the shipped pack's flags only (the QA copies of AC2 to AC5 in the same database carry their own ref_pressure_ flags)
        Assert.Equal(0L, await fx.CountAsync(c.L.Org, "SELECT count(*) FROM platform.pack_flag_definition d JOIN platform.pack p ON p.id = d.pack_id WHERE d.code LIKE 'ref_pressure_%' AND p.code = 'hvac_refrigerant'"));
    }

    [Fact] // REF-62-AC2 (source acceptance): RA-300 flagged low pressure; Lena (Type I) and Dana (Type II) get a type warning naming "Type III, Universal", Priya (Universal) none; each still assignable with a reason
    public async Task REF62_AC2_GivenLowPressureChiller_WhenAssigned_ThenTypeWarningForTypeIAndII()
    {
        var p = await PressureWorldAsync("62a2");
        var ra300 = await ChillerAsync(p, "RA-300 chiller", p.Low);
        var wo = await R12Proc.OrderOnAsync(fx, p.W.X, ra300, "Leak inspection RA-300");
        foreach (var (who, type, warned) in new[] { ("Lena", TypeI, true), ("DanaW", TypeII, true), ("Priya", Universal, false) })
        {
            var h = await HolderAsync(p, who, type);
            var check = await R9Calc.OkAsync(await CheckAsync(p.Planner.Client, wo, h.Id), $"check {who}");
            var codes = CheckCodes(check).Where(x => x.StartsWith("qualification", StringComparison.Ordinal)).ToArray();
            if (warned)
            {
                Assert.True(codes.Length > 0, $"{who} ({type}) on a low-pressure chiller is warned: {check.ToJsonString()}");
                Assert.Contains("Type III", check.ToJsonString(), StringComparison.Ordinal);
                Assert.Contains("Universal", check.ToJsonString(), StringComparison.Ordinal);
                await R9Calc.OkAsync(await AssignAsync(p.Planner.Client, wo, h.Id, "Only technician on site"), $"{who} is still assignable");
            }
            else
            {
                Assert.True(codes.Length == 0, $"{who} (Universal) satisfies the group: {string.Join(",", codes)}");
            }
        }
    }

    [Fact] // REF-62-AC3 (reachable half; the type_mismatch half is OWED): in the shipped world (flag_exclusive_groups ref_pressure_class with no classes) a Type I holder's transaction on RA-114 carries no type_mismatch (the check is off with the list empty) and Marcus (no certification) gets no_certification, never type_mismatch
    // OWED (QA H27, Developer relay): the positive half (Lena, Type I, on a low-pressure RA-300 gets type_mismatch; a Type III holder none) needs a
    // pressure class in the SHIPPED pack's content: transactions post only under the shipped pack (a QA copy answers 409 pack_not_active), and a copy
    // cannot be switched on beside the shipped pack (409 pack-attribute-code-taken on ref_rule_set). No class may ship (RR23), so it waits on the first
    // content version that adds one (Q19), adopted through the R1 content-adopt action.
    public async Task REF62_AC3_GivenEmptyClassList_WhenTransactionsPosted_ThenNoMismatchAndNoCertification()
    {
        var l = await LeakWorldAsync(fx, "662a3");
        var hannah = await HannahAsync(fx, l.W);
        var lena = await TechAsync(fx, l.W, "Lena");
        await CertOkAsync(fx, l.Org, hannah.Client, lena.Id, TypeI, "T1-00301", Date(1, 5, -2));
        var marcus = await TechAsync(fx, l.W, "MarcusO");
        foreach (var (who, present, hour) in new[] { (lena, (string?)null, 10), (marcus, NoCert, 11) })
        {
            var ans = await R12Rec.CreatedAsync(await PostStampedAsync(who.Client, StampedBody(l, T(Date(7, 9), hour), who.Id)), $"{who.Name} posts on RA-114");
            var (_, _, flags) = await TxStampAsync(fx, l.Org, TxId(ans));
            Assert.DoesNotContain(TypeMismatch, flags, StringComparison.Ordinal);
            if (present is not null)
            {
                Assert.Contains(present, flags, StringComparison.Ordinal);
                Assert.Contains(present, StampWarnings(ans));
            }
        }
    }

    [Fact] // REF-62-AC4: RA-114 without a class: no type warning; a second class of the family on RA-300 is 409 flag_family_conflict and the first stays
    public async Task REF62_AC4_GivenNoClassAndSecondClass_WhenAssignedOrFlagged_ThenNoWarningAndFamilyConflict()
    {
        var p = await PressureWorldAsync("62a4");
        var ra114 = await ChillerAsync(p, "RA-114 rooftop", null);
        var ra300 = await ChillerAsync(p, "RA-300 chiller", p.Low);
        var lena = await HolderAsync(p, "Lena", TypeI);
        var wo = await R12Proc.OrderOnAsync(fx, p.W.X, ra114, "Leak inspection RA-114");
        Assert.DoesNotContain(CheckCodes(await R9Calc.OkAsync(await CheckAsync(p.Planner.Client, wo, lena.Id), "check RA-114")), x => x.StartsWith("qualification", StringComparison.Ordinal));
        await Code(await R4P.AssetFlagAsync(p.W.Dana, ra300, p.Small, "Second class (QA)"), 409, FamilyConflict, "a second class of the family");
        Assert.Equal(1L, await R4P.LiveAssetFlagsAsync(fx, p.W.Org, ra300, p.Low));
        Assert.Equal(0L, await R4P.LiveAssetFlagsAsync(fx, p.W.Org, ra300, p.Small));
    }

    [Fact] // REF-62-AC5: a content version with a class definition sentence in an item value is refused by the standards-text tripwire naming the path; a Bravo administrator flagging RA-300 gets the unknown 404; NC1 Alpha sets the flag (200, done in set-up), NC2 Bravo flags its own appliance
    public async Task REF62_AC5_GivenDefinitionTextAndBravo_WhenLoadedOrFlagged_ThenTripwireAnd404()
    {
        var bad = await CopyAsync(NewCode(), ContentVersionR6, change: root =>
        {
            Content(root)["flag_exclusive_groups"] = new JsonArray(new JsonObject { ["code"] = PressureFamily, ["label"] = "Pressure class (QA)", ["citation"] = "QA; unverified" }); // H28 disclosed: the copy keeps the declared group
            Content(root)["flag_definitions"] = new JsonArray(new JsonObject
            {
                ["code"] = "ref_pressure_low" + R9Calc.Hex(4), ["label"] = "Low pressure", ["applies_to"] = "asset", ["protected"] = true, ["exclusive_group"] = PressureFamily,
                ["description"] = "Low-pressure appliance means an appliance that uses a refrigerant with a liquid phase saturation pressure below 45 psia at 104 F, as in 82.152",
                ["citation"] = "S82 82.152 (unverified)",
            });
        });
        Assert.True(bad.Outcome != PackFileOutcome.Loaded, $"the tripwire refuses definition text: {R12Pack.Show(bad)}");
        Assert.Contains("flag_definitions", R12Pack.Show(bad), StringComparison.Ordinal);

        var p = await PressureWorldAsync("62a5");
        var ra300 = await ChillerAsync(p, "RA-300 chiller", p.Low); // NC1
        var bravo = await BravoAsync(fx, "62a5");
        await SameNotFoundAsync(() => R4P.AssetFlagAsync(bravo.AdminA, Guid.CreateVersion7(), p.Low), () => R4P.AssetFlagAsync(bravo.AdminA, ra300, p.Low), "Bravo flags RA-300");
        var bw = await BravoWorldAsync(fx, "62a5");
        var (beq, _) = await EquipmentAsync(fx, bw, "BRA-1");
        var bra = await ApplianceAsync(fx, bw, "BRA-1 circuit", beq);
        Assert.NotEqual(HttpStatusCode.NotFound, (await R4P.AssetFlagAsync(bw.Dana, bra, R14R5.FlagAnnual, "Annual inspections (QA)")).StatusCode); // NC2: Bravo reaches its own appliance
    }
}
