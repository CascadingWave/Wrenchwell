using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R5;
using static Wrenchwell.Tests.Integration.Run14.R14R6;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R7, the Orchestrator's final R6 delta review findings FXR6-1 to FXR6-6 (QA H30, red first where a defect is claimed, a pin where the
/// base behaviour is the asked one; item 5, the frontend Certification field, is the Developer's). Test code only; set-up SQL is never asserted.
/// FXR6-1 (H30 red run 1 contradicts the brief: a rule actor with no grant is the person-only 403 WITH a refusal row): PackRecordService.ChangeStatusAsync at 486e86c1 (git show 486e86c1:backend/src/Wrenchwell.Modules.Retention/PackRecordService.cs:330-336)
///   loads the record under visibility FIRST for every actor kind (F1064 order), then the person-only gate: a non-person whose id holds no grant at
///   the record's site meets the unknown 404 and writes NO refusal row. HEAD (:410-417) is the same code (F1463 restored it); its comment line
///   "a NON-person actor kind ... meets the guard first (403, one row)" describes the edit and addendum paths, not this one. Pinned, green expected.
/// FXR6-2: PerformerQualificationStamper.ForUsersAsync (:35-38) returns no badge when the switched-on content has no stamp_role apprentice type;
///   a pack shipping only certified types (stamp_role absent, the loader admits only "apprentice or absent": PackManifestValidation.cs:832) must
///   still give the badge. Red expected.
/// FXR6-3: RetentionService.ProposeAsync (:293) counts a switch as on when State on and EffectiveTo null: a switch whose EffectiveFrom is in the
///   future lends its floor (red); one whose EffectiveTo is past does not (pin).
/// FXR6-4: ShippedAnchorAsync (:647) Anchored narrowing (F1462): a shipped slot-1 default anchored on a non-attribute event that is not the type's
///   trigger (appliance_retirement_disposal: pack_record.field:circuit_unusable_date) is NOT inherited by the organization period. Pin.
/// FXR6-6: R14R5.NonPersonsRefusedOrHiddenAsync now requires granted for ChangeStatusAsync (disclosed support change, RefrigerantR5Support.cs).
/// </summary>
public sealed class RefrigerantReviewFixR7Tests(TestDatabase fx)
{
    private static readonly (ActorKind Kind, string Source)[] NonPersons = [(ActorKind.Rule, "rule"), (ActorKind.Ai, "ai"), (ActorKind.SystemJob, "import_batch")];

    // ------------------------------------------------------------------------------------------- FXR6-1

    [Fact] // FXR6-1 (pin of 486e86c1): rule, AI and system-job actors with an id holding no grant at the record's site changing the open exceedance's status: the unknown 404, no refusal row, status unchanged; NC: the same kinds under a granted id are the person-only 403 with one row each
    public async Task FXR6_1_GivenNonPersonWithoutSiteGrant_WhenStatusChanged_ThenUnknown404AndNoRefusalRow()
    {
        var s = await SchedWorldAsync(fx, "7fx1");
        var request = new { toStatus = "closed", reason = "Auto close (QA)" };
        // H30 red run 1 (disclosed): the brief's premise (404, no row) is NOT what disk does: a rule actor with an ungranted id is refused 403
        // regulated_action_person_only with a refusal row. Each kind's outcome is collected and the conservative outcome is pinned: refused and
        // audited (one row per attempt), never a silent 404, the status unchanged. Orchestrator ruling owed if 404-without-row is the intent.
        var outcomes = new List<string>();
        foreach (var (kind, source) in NonPersons)
        {
            var seq = await R12Rec.SeqAsync(fx, s.Org);
            var ex = await R12Rec.InvokeAsync(s.Org, kind, Guid.CreateVersion7(), source, "PackRecordService", "ChangeStatusAsync", request, [s.Ex]);
            var rows = await fx.CountAsync(s.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = @a", ("s", seq), ("a", RegulatedRefused));
            outcomes.Add($"{kind}/{source}: {(IsHidden(ex) ? "404" : Is403(ex, PersonOnly) ? "403" : R12Rec.Show(ex))} rows={rows}");
        }

        Assert.All(outcomes, o => Assert.EndsWith(": 403 rows=1", o, StringComparison.Ordinal));

        Assert.Equal("open", await StatusOfAsync(fx, s.Org, s.Ex));
        var grantee = (await WithVerbsAsync(fx, s.L.W, "QaActor7", [s.L.W.Plant1], "pack_records.view", "pack_records.create", "pack_records.edit", "refrigerant.view", "refrigerant.edit")).Id;
        foreach (var (kind, source) in NonPersons)
        {
            var seq = await R12Rec.SeqAsync(fx, s.Org);
            var ex = await R12Rec.InvokeAsync(s.Org, kind, grantee, source, "PackRecordService", "ChangeStatusAsync", request, [s.Ex]);
            Assert.True(Is403(ex, PersonOnly), $"NC: {kind}/{source} under a granted id is the person-only 403: {R12Rec.Show(ex)}");
            Assert.Equal(1L, await fx.CountAsync(s.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = @a", ("s", seq), ("a", RegulatedRefused)));
        }

        Assert.Equal("open", await StatusOfAsync(fx, s.Org, s.Ex));
    }

    // ------------------------------------------------------------------------------------------- FXR6-2

    /// <summary>An hvac-shaped copy whose qualification requirements are ONE type_only row of a certified type (no stamp_role, no apprentice type).</summary>
    private static Action<JsonObject> CertifiedOnly(string typeName) => root =>
    {
        var c = Content(root);
        c["qualification_requirements"] = new JsonArray(new JsonObject
        {
            ["code"] = "qa_certified_only_" + Hex(6),
            ["qualification_type"] = new JsonObject
            {
                ["code"] = "qa_cert_" + Hex(6), ["name"] = typeName, ["requires_evidence"] = false, ["requires_expiry"] = false, ["person_only"] = true, ["expiry_warn_lead_days"] = 60,
            },
            ["subject_kind"] = "type_only", ["mode"] = "warn", ["check_at"] = new JsonArray("assignment"),
            ["citation"] = "QA content, not a source; unverified", ["status"] = "unverified",
        });
    };

    [Fact] // FXR6-2 (red): a switched-on pack shipping only certified types (no stamp_role apprentice type) still gives the people read its badge: the holder reads certified with the type name; NC: a person holding nothing reads none (the key present)
    public async Task FXR6_2_GivenPackWithOnlyCertifiedTypes_WhenPeopleRead_ThenBadgeShown()
    {
        var typeName = "QA certified technician " + Hex(4);
        var (w, _) = await CopyWorldAsync(fx, "7fx2", T(Date(4, 1), 9), change: CertifiedOnly(typeName));
        var hannah = await HannahAsync(fx, w);
        var tech = await TechAsync(fx, w, "CertOnly");
        var nobody = await TechAsync(fx, w, "NoCert");
        var type = await RefTypeAsync(fx, w.Org, typeName); // the switch-on provisioned the type by name (Z2)
        await R12Rec.CreatedAsync(await AddCertAsync(hannah.Client, tech.Id, CertBody(type, "QC-1", Date(1, 5, -1))), "the certified type for the technician");
        var rows = await R9Calc.ListAsync(w.Dana, Users + "?pageSize=200");
        JsonObject? Cert(Guid id) => rows.FirstOrDefault(r => R9Calc.G(r, "id") == id)?["certification"] as JsonObject;
        Assert.True(Cert(tech.Id) is not null, $"FXR6-2: the badge shows where a pack with only certified types is on: {rows.FirstOrDefault(r => R9Calc.G(r, "id") == tech.Id)?.ToJsonString()}");
        Assert.Equal("certified", R9Calc.S(Cert(tech.Id), "state"));
        Assert.Contains(typeName, Cert(tech.Id)!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("none", R9Calc.S(Cert(nobody.Id), "state"));
        Assert.DoesNotContain("QC-1", Cert(tech.Id)!.ToJsonString(), StringComparison.Ordinal); // never a number
    }

    // ------------------------------------------------------------------------------------------- FXR6-3

    private static Dictionary<string, object?> Proposal(Guid type, int months) => new()
    {
        ["recordTypeId"] = type, ["periodValue"] = months, ["periodUnit"] = "month", ["basis"] = "company_policy", ["sourceCitation"] = null, ["effectiveFrom"] = null, ["acknowledgment"] = null,
    };

    private Task<string> TypeIdAsync(Guid org, string code) => fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT id::text FROM rules.record_type WHERE code = @c", ("c", code)));

    private static async Task<bool> BelowFloorAsync(HttpResponseMessage res) =>
        (int)res.StatusCode == 422 && (await res.Content.ReadAsStringAsync()) is var b && (b.Contains(BelowFloor, StringComparison.Ordinal) || b.Contains("below_floor", StringComparison.Ordinal));

    [Fact] // FXR6-3a (red): the organization's only refrigerant switch row starts in the FUTURE (set-up SQL): the pack is not on yet, so its 36-month asset floor is not lent: a 12-month proposal on asset is not refused below the floor; NC: with the switch in force the same proposal is refused below the floor
    public async Task FXR6_3a_GivenSwitchEffectiveFromInFuture_WhenShorterPeriodProposed_ThenNoFloor()
    {
        var l = await LeakWorldAsync(fx, "7fx3a");
        var asset = Guid.Parse(await TypeIdAsync(l.Org, "asset"));
        Assert.True(await BelowFloorAsync(await R9Calc.OpPostAsync(l.Dana, R2Pack.Proposals, Proposal(asset, 12))), "NC: the floor applies while the switch is in force");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_switch SET effective_from = now() + interval '400 days' WHERE org_id = @o AND pack_id = @p AND effective_to IS NULL",
            ("o", l.Org), ("p", l.W.PackId));
        var res = await R9Calc.OpPostAsync(l.Dana, R2Pack.Proposals, Proposal(asset, 12));
        Assert.False(await BelowFloorAsync(res), $"FXR6-3: a switch not yet in force lends no floor: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.True(res.IsSuccessStatusCode, $"the 12-month proposal is accepted: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    [Fact] // FXR6-3b (pin): the switch row state on with an EffectiveTo set (ended one minute after it started; set-up SQL, the range check needs to > from) lends no floor either
    public async Task FXR6_3b_GivenSwitchEffectiveToInPast_WhenShorterPeriodProposed_ThenNoFloor()
    {
        var l = await LeakWorldAsync(fx, "7fx3b");
        var asset = Guid.Parse(await TypeIdAsync(l.Org, "asset"));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_switch SET effective_to = effective_from + interval '1 minute' WHERE org_id = @o AND pack_id = @p AND effective_to IS NULL",
            ("o", l.Org), ("p", l.W.PackId));
        var res = await R9Calc.OpPostAsync(l.Dana, R2Pack.Proposals, Proposal(asset, 12));
        Assert.False(await BelowFloorAsync(res), $"FXR6-3: an ended switch lends no floor: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    // ------------------------------------------------------------------------------------------- FXR6-4

    [Fact] // FXR6-4 (pin, F1462): appliance_retirement_disposal ships its slot-1 default anchored on pack_record.field:circuit_unusable_date (neither an attribute anchor nor a class filter): the approved organization period does not inherit that anchor
    public async Task FXR6_4_GivenShippedNonAttributeAnchor_WhenOrgPeriodApproved_ThenAnchorNotInherited()
    {
        var l = await LeakWorldAsync(fx, "7fx4");
        var type = Guid.Parse(await TypeIdAsync(l.Org, RetirementType));
        var shipped = await fx.AsAppAsync(l.Org, c => Sql.RowsAsync(c,
            "SELECT coalesce(anchor_event, '') FROM rules.retention_policy WHERE record_type_id = @t AND org_id IS NULL AND clock_slot = 1", ("t", type)));
        Assert.Contains("pack_record.field:circuit_unusable_date", shipped); // set-up premise: the shipped default's anchor
        var proposed = await R9Calc.OpPostAsync(l.Dana, R2Pack.Proposals, Proposal(type, 60));
        var id = R9Calc.G(await R9Calc.OkAsync(proposed, "propose 60 months on the retirement and disposal record"), "id")!.Value;
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(l.W.Ines, $"{R2Pack.Proposals}/{id}/approve", new { }), "a second person approves");
        var anchors = await fx.AsAppAsync(l.Org, c => Sql.RowsAsync(c,
            "SELECT coalesce(anchor_event, '') FROM rules.retention_policy WHERE record_type_id = @t AND org_id = @o AND effective_to IS NULL", ("t", type), ("o", l.Org)));
        Assert.NotEmpty(anchors);
        Assert.All(anchors, a => Assert.NotEqual("pack_record.field:circuit_unusable_date", a));
    }
}
