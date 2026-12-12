using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R4P;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R4-FIX2 (QA, red first): the items R4-1 (create half) to R4-5 of r4fix2_items.md. Synthetic data only; fixed calendar dates; the
/// mutable-clock host (R4P S1) for the pack record items, the real-clock Run 3 work-order organizations (WoQa) for R4-2, as the R4 tests did.
/// QA readings (stated; the Developer honours them or raises them at Gate 4):
/// R4-1C. POST /pack-records by a creator whose role hides injured_party_name (custom role "Technician records", rule hide): the answer never
///        echoes the hidden field (no key, no value). The body may carry the field: either the create is refused as an unknown field (422, no
///        record) or it is made and the answer is masked; both are accepted. Without the field in the body the key is absent too (guard).
/// R4-2.  A requirement row (asset_class, warn) and a person U assigned with the warning acknowledged (a reason) puts U in the order's warned
///        list. The row is then set to block (reason given). Assigning U again (after U's row was released) and reassigning another row to U
///        answer 409 qualification_required, nothing assigned; GET /work-orders/{id}/assignment-check?userId=U previews the block: either 409
///        qualification_required, or 200 whose answer carries "blocked": true or names qualification_required (any of them is accepted).
///        Guard: a person never warned is refused 409 qualification_required already.
/// R4-3.  Pack child events (entity types pack_record_addendum and record_signature; the record id only in the payload) of a pack record
///        hidden from the viewer are not listed by GET /audit/events, a hidden child event by id answers the unknown-id 404, the previousId /
///        nextId of a visible event never name a hidden event, and the audit packet export (kind audit_packet) holds none of the hidden record's
///        events. Fixture: rule visible_only "Safety Lead" on test_pack_safety_incident; the outside Read-only/Auditor (all sites) is not named.
/// R4-4.  POST /external-accounts/{id}/extend moves only the account role's assignment: a second assignment of another role (set-up SQL, the
///        grant API refuses one) with an earlier effective_to keeps it.
/// R4-5.  The external-read record date is the site-local date of created_at in the zone of the site AT created_at (the detail rule): the list
///        uses the same per-record rule, so after the site moved from America/Chicago to Asia/Tokyo (history row 2027-01-15) list and detail agree.
/// </summary>
public sealed class R4Fix2Tests(TestDatabase fx)
{
    // ============================================================================ R4-1 (create half): the create answer is masked

    private sealed record Creator(R9Calc.Ctx X, R2Pack.Person Tech);

    private async Task<Creator> HiddenCreatorAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Jan(20, 9);
        var techRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Technician records",
            ["pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.administer"]);
        var tech = await R2Pack.PersonAsync(fx, x, techRole, "Theo", x.South);
        await RuleOkAsync(x.AdminA, "field", SafetyIncident, "injured_party_name", techRole, "hide");
        return new Creator(x, tech);
    }

    [Fact] // R4-1 create (R9-F15): the technician (injured_party_name hidden from its role) creates an incident sending the hidden field: either 422 (as an unknown field, nothing created) or the answer carries neither the key nor the value; severity is answered
    public async Task R4_1_GivenHiddenField_WhenCreatedWithItByHiddenRole_ThenAnswerNeverEchoesIt()
    {
        var c = await HiddenCreatorAsync("r4f2-create");
        var title = "SI-" + Hex(4).ToUpperInvariant();
        var res = await R2Pack.CreateAsync(c.Tech.Client,
            R2Pack.RecordBody(SafetyIncident, c.X.South, title, new() { ["injured_party_name"] = "Pat Lemaire", ["severity"] = "minor" }));
        var text = await TextAsync(res);
        if (!res.IsSuccessStatusCode)
        {
            Assert.True((int)res.StatusCode == 422, $"a refused create answers 422 (the hidden field written like an unknown one): {(int)res.StatusCode} {text}");
            Assert.Equal(0L, await fx.CountAsync(c.X.Org, "SELECT count(*) FROM app.pack_record WHERE title = @t", ("t", title)));
            return;
        }

        var view = (JsonNode.Parse(text) as JsonObject)!;
        Assert.True(view["fields"]?["injured_party_name"] is null && view["fields"] is JsonObject f && !f.ContainsKey("injured_party_name"),
            $"the create answer echoes the hidden field: {text}");
        Assert.DoesNotContain("Pat Lemaire", text, StringComparison.Ordinal);
        Assert.Equal("minor", R2Pack.Field(view, "severity"));
    }

    [Fact] // R4-1 create (guard): the technician creates an incident without the hidden field: the answer has no injured_party_name key; severity is answered
    public async Task R4_1_GivenHiddenField_WhenCreatedWithoutItByHiddenRole_ThenNoKeyInAnswer()
    {
        var c = await HiddenCreatorAsync("r4f2-create-g");
        var view = await R2Pack.CreateOkAsync(c.Tech.Client, R2Pack.RecordBody(SafetyIncident, c.X.South, "SI-" + Hex(4).ToUpperInvariant(), new() { ["severity"] = "minor" }));
        Assert.False(view["fields"] is JsonObject f && f.ContainsKey("injured_party_name"), $"the hidden field's key is answered: {view.ToJsonString()}");
        Assert.Equal("minor", R2Pack.Field(view, "severity"));
    }

    // ============================================================================ R4-2: a block row refuses a person already warned on the order

    private sealed record Block(WoQa.Ctx X, R3bQa.U Pln, Guid Wo, Guid Row, string TypeName, R3bQa.U Uma, R3bQa.U Vic);

    /// <summary>An asset-class row (warn) for "Refrigerant handling, Type II"; Uma and Vic lack it and are assigned with the warning acknowledged; the row is then set to block.</summary>
    private async Task<Block> WarnedThenBlockAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key + "-" + Hex(4));
        var name = "Refrigerant handling, Type II " + Hex(4);
        var type = await R3bQa.QualTypeAsync(x.Admin, name);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "pla");
        var cooler = await fx.ClassAsync(x.Org, "Walk-in cooler " + Hex(4));
        var asset = await R4Assets.CreateAssetAsync(x.Admin, R4Assets.NewAsset(cooler, x.S.Room1, "Walk-in cooler 2", WoQa.Tag("WIC")));
        var row = R9Calc.Id(await ReqOkAsync(x.Admin, ReqBody("asset_class", cooler, null, type)));
        var uma = await R3bQa.UserAsync(fx, x, "TEC", "uma", x.O.Org.SiteId);
        var vic = await R3bQa.UserAsync(fx, x, "TEC", "vic", x.O.Org.SiteId);
        var wo = (await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: "Cooler not holding temperature", assets: [asset]))).Id;

        await R3bQa.AssignOkAsync(pln.Client, wo, [uma.Id, vic.Id], ack: true, reason: "No certified tech on shift (QA)");
        Assert.Equal(2L, await R3bQa.ActiveRowsAsync(fx, x.Org, wo)); // set-up control: both assigned with the warning overridden
        await R9Calc.OkAsync(await EnforceAsync(x.Admin, row, "block", "Pack rule 4.2"), "set the row to block");
        Assert.Equal("block", R9Calc.S(await ReqAsync(x.Admin, row), "enforcement"));
        return new Block(x, pln, wo, row, name, uma, vic);
    }

    [Fact] // R4-2: Uma was warned (and overridden) on the order; the row is now block; her row released, assigning her again (with a reason) answers 409 qualification_required and nothing is assigned
    public async Task R4_2_GivenWarnedPersonAndBlockRow_WhenAssignedAgain_Then409Required()
    {
        var b = await WarnedThenBlockAsync("r4f2-blk-assign");
        var umaRow = await R3bQa.RowIdAsync(fx, b.X.Org, b.Wo, b.Uma.Id);
        Assert.True((await R3bQa.ReleaseAsync(b.Pln.Client, b.Wo, umaRow)).IsSuccessStatusCode, "release Uma's row");
        var before = await R3bQa.RowsAsync(fx, b.X.Org, b.Wo);
        await WoQa.RefusedAsync(await R3bQa.AssignAsync(b.Pln.Client, b.Wo, [b.Uma.Id], ack: true, reason: "Supervisor confirmed on the floor (QA)"),
            HttpStatusCode.Conflict, QualRequired, "assign the warned person under a block row");
        Assert.Equal(before, await R3bQa.RowsAsync(fx, b.X.Org, b.Wo));
        Assert.Equal(1L, await R3bQa.ActiveRowsAsync(fx, b.X.Org, b.Wo)); // only Vic's row
    }

    [Fact] // R4-2: the row is now block; Uma's row released, reassigning Vic's row to Uma (with a reason) answers 409 qualification_required; Vic's row stays active
    public async Task R4_2_GivenWarnedPersonAndBlockRow_WhenReassignedToHer_Then409Required()
    {
        var b = await WarnedThenBlockAsync("r4f2-blk-reassign");
        var umaRow = await R3bQa.RowIdAsync(fx, b.X.Org, b.Wo, b.Uma.Id);
        var vicRow = await R3bQa.RowIdAsync(fx, b.X.Org, b.Wo, b.Vic.Id);
        Assert.True((await R3bQa.ReleaseAsync(b.Pln.Client, b.Wo, umaRow)).IsSuccessStatusCode, "release Uma's row");
        await WoQa.RefusedAsync(await R3bQa.ReassignAsync(b.Pln.Client, b.Wo, vicRow, b.Uma.Id, ack: true, reason: "Swap for the night shift (QA)"),
            HttpStatusCode.Conflict, QualRequired, "reassign to the warned person under a block row");
        Assert.Equal("active", await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.work_order_assignment WHERE id = @a", ("a", vicRow))));
        Assert.Equal(1L, await R3bQa.ActiveRowsAsync(fx, b.X.Org, b.Wo));
    }

    [Fact] // R4-2: the assignment preview for Uma (warned before, the row now block) shows the block: 409 qualification_required, or 200 with blocked true or naming qualification_required
    public async Task R4_2_GivenWarnedPersonAndBlockRow_WhenPreviewed_ThenTheBlockIsShown()
    {
        var b = await WarnedThenBlockAsync("r4f2-blk-preview");
        var res = await R3bQa.CheckAsync(b.Pln.Client, b.Wo, b.Uma.Id);
        var text = await TextAsync(res);
        if (res.StatusCode == HttpStatusCode.Conflict)
        {
            Assert.Contains(QualRequired, text, StringComparison.Ordinal);
            return;
        }

        Assert.True(res.StatusCode == HttpStatusCode.OK, $"assignment-check: {(int)res.StatusCode} {text}");
        var o = JsonNode.Parse(text) as JsonObject;
        var blocked = o?["blocked"] is JsonValue v && v.TryGetValue<bool>(out var flag) && flag;
        Assert.True(blocked || text.Contains(QualRequired, StringComparison.Ordinal), $"the preview of a blocked person does not show the block: {text}");
    }

    [Fact] // R4-2 guard: a person never warned on the order (Walt) is refused 409 qualification_required under the block row (with a reason too)
    public async Task R4_2_Guard_GivenNeverWarnedPerson_WhenAssignedUnderBlock_Then409Required()
    {
        var b = await WarnedThenBlockAsync("r4f2-blk-guard");
        var walt = await R3bQa.UserAsync(fx, b.X, "TEC", "walt", b.X.O.Org.SiteId);
        await WoQa.RefusedAsync(await R3bQa.AssignAsync(b.Pln.Client, b.Wo, [walt.Id], ack: true, reason: "Supervisor confirmed (QA)"),
            HttpStatusCode.Conflict, QualRequired, "assign a never-warned person under a block row");
        Assert.Equal(2L, await R3bQa.ActiveRowsAsync(fx, b.X.Org, b.Wo));
    }

    // ============================================================================ R4-3: hidden pack child events in the audit viewer and packet

    private sealed record Trail(R9Calc.Ctx X, R2Pack.Person Auditor, Guid Incident, Guid Addendum, Guid AddendumEvent, Guid Visible, string Day);

    /// <summary>
    /// SI-0007 (visible only to "Safety Lead") with a note addendum by the Safety Lead; then the administrator records CA-0042 (a visible type).
    /// The Auditor (all sites) is outside the rule.
    /// </summary>
    private async Task<Trail> HiddenTrailAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Jan(20, 9);
        var leadRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Safety Lead", ["pack_records.view", "pack_records.create", "pack_records.edit"]);
        var lead = await R2Pack.PersonAsync(fx, x, leadRole, "Lena", x.South);
        var auditor = await BaselineAsync(fx, x, BaselineRoles.Auditor, "Avery");
        await RuleOkAsync(x.AdminA, "record_type", SafetyIncident, null, leadRole, "visible_only");
        var incident = await IncidentAsync(lead.Client, x, "SI-0007");
        var addendum = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.AddendumAsync(lead.Client, incident, null, null, "Witness statement received from the shift lead (QA)"),
            "the Safety Lead's addendum"));
        var visible = R9Calc.Id(await R2Pack.CorrectiveActionAsync(x.AdminA, x, "CA-0042"));
        var addendumEvent = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c,
            "SELECT id FROM audit.audit_event WHERE action = 'records.packaddendum.added' AND entity_id = @a", ("a", addendum)));
        var day = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT to_char(occurred_at AT TIME ZONE 'UTC', 'YYYY-MM-DD') FROM audit.audit_event WHERE id = @e", ("e", addendumEvent)));
        return new Trail(x, auditor, incident, addendum, addendumEvent, visible, day);
    }

    /// <summary>The ids of every audit event of the hidden incident and its children (entity or payload naming them).</summary>
    private Task<string> HiddenEventIdsAsync(Trail t) =>
        fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(id::text, ','), '') FROM audit.audit_event
            WHERE entity_id IN (@i, @a) OR coalesce(new_value::text, '') LIKE '%' || @it || '%' OR coalesce(old_value::text, '') LIKE '%' || @it || '%'
            """, ("i", t.Incident), ("a", t.Addendum), ("it", t.Incident.ToString())));

    [Fact] // R4-3: the Auditor lists the addendum events (by entity type and by action): none of the hidden incident's addendum; its addendum event by id answers the unknown-id 404; control: CA-0042's creation is listed
    public async Task R4_3_GivenHiddenRecordAddendum_WhenAuditorListsAndReads_ThenNotListedAnd404()
    {
        var t = await HiddenTrailAsync("r4f2-audit-list");
        foreach (var path in new[] { $"{V1}/audit/events?entityType=pack_record_addendum&pageSize=200", $"{V1}/audit/events?action=records.packaddendum.added&pageSize=200" })
        {
            var text = await TextAsync(await t.Auditor.Client.GetAsync(path));
            Assert.DoesNotContain(t.Addendum.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(t.AddendumEvent.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(t.Incident.ToString(), text, StringComparison.OrdinalIgnoreCase);
        }

        var random = await Inv.NotFoundBodyAsync(await t.Auditor.Client.GetAsync($"{V1}/audit/events/{Guid.CreateVersion7()}"), "random audit event id");
        Assert.Equal(random, await Inv.NotFoundBodyAsync(await t.Auditor.Client.GetAsync($"{V1}/audit/events/{t.AddendumEvent}"), "the hidden addendum event by id"));
        Assert.Contains(t.Visible.ToString(), await TextAsync(await t.Auditor.Client.GetAsync($"{V1}/audit/events?entityId={t.Visible}")), StringComparison.OrdinalIgnoreCase); // control
    }

    [Fact] // R4-3: the Auditor reads every audit event of the organization he is shown (paged): no previousId or nextId names an event of the hidden incident or its addendum; control: CA-0042's creation event is readable
    public async Task R4_3_GivenHiddenRecordAddendum_WhenAuditorReadsNeighbours_ThenNoHiddenNeighbourId()
    {
        var t = await HiddenTrailAsync("r4f2-audit-nbr");
        var hidden = (await HiddenEventIdsAsync(t)).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToHashSet();
        Assert.Contains(t.AddendumEvent, hidden); // set-up control
        var shown = new List<Guid>();
        for (var page = 1; page <= 20; page++)
        {
            var rows = await R9Calc.ListAsync(t.Auditor.Client, $"{V1}/audit/events?pageSize=200&page={page}");
            shown.AddRange(rows.Select(R9Calc.Id));
            if (rows.Length < 200) break;
        }

        var visibleEvent = await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<Guid>(c,
            "SELECT id FROM audit.audit_event WHERE action = 'records.packrecord.created' AND entity_id = @v", ("v", t.Visible)));
        Assert.Contains(visibleEvent, shown); // control: the next visible event after the addendum is shown
        foreach (var id in shown)
        {
            var detail = await R9Calc.OkAsync(await t.Auditor.Client.GetAsync($"{V1}/audit/events/{id}"), $"GET audit event {id}");
            foreach (var k in new[] { "previousId", "nextId" })
            {
                if (R9Calc.G(detail, k) is { } n)
                    Assert.False(hidden.Contains(n), $"event {id} ({R9Calc.S(detail, "action")}) names the hidden event {n} as its {k}");
            }
        }
    }

    [Fact] // R4-3: the Auditor's audit packet over the day of the addendum holds no event of the hidden incident (record or addendum); control: CA-0042's creation is in it
    public async Task R4_3_GivenHiddenRecordAddendum_WhenAuditorExportsAuditPacket_ThenNoHiddenEvent()
    {
        var t = await HiddenTrailAsync("r4f2-audit-pkt");
        var day = DateOnly.ParseExact(t.Day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var made = await R9Calc.OkAsync(await R9Calc.OpPostAsync(t.Auditor.Client, $"{V1}/exports",
            new { kind = "audit_packet", from = Day(day.AddDays(-1)), to = Day(day.AddDays(1)), formats = new[] { "electronic" } }), "the Auditor's audit packet");
        var zip = await R2.DownloadExportAsync(t.Auditor.Client, R9Calc.Id(made));
        var trail = Encoding.UTF8.GetString(zip["audit-trail.json"]);
        Assert.Contains(t.Visible.ToString(), trail, StringComparison.OrdinalIgnoreCase); // control
        Assert.DoesNotContain(t.Addendum.ToString(), trail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(t.Incident.ToString(), trail, StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ R4-4: an extension moves only the account role's assignment

    private Task<string> EndOfAssignmentAsync(Guid org, Guid assignment) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(to_char(effective_to AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI\"Z\"'), 'open') FROM app.role_assignment WHERE id = @a", ("a", assignment)));

    [Fact] // R4-4: Dana (account role, expires 2027-02-12) also holds "Assets viewer" ending 2027-02-08 06:00 UTC; on 2027-02-03 the account is extended to 2027-02-14: the account role's assignment ends 2027-02-15 06:00 UTC, the other stays 2027-02-08 06:00 UTC
    public async Task R4_4_GivenSecondRoleEndingEarlier_WhenExtended_ThenOnlyAccountRoleMoves()
    {
        var x = await OrgAsync(fx, "r4f2-extend");
        Now = Feb(1, 9);
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "External Auditor (view only)", "pack_records.view");
        var other = await CustodyQa.CustomRoleAsync(x.AdminA, "Assets viewer", "assets.view");
        var (account, dana) = await ExternalPersonAsync(fx, x, "Dana", role, [x.South], [R2Pack.CorrectiveAction], "2026-01-01", "2026-11-30", "2027-02-12");
        var accountRow = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c,
            "SELECT id FROM app.role_assignment WHERE user_id = @u AND role_id = @r AND revoked_by IS NULL", ("u", dana.Id), ("r", role)));
        var second = Guid.CreateVersion7();
        var earlier = new DateTimeOffset(2027, 2, 8, 6, 0, 0, TimeSpan.Zero);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.role_assignment (org_id, id, user_id, role_id, site_scope_id, effective_from, effective_to, granted_by, grant_reason, created_by, updated_by)
            SELECT org_id, @id, user_id, @role, site_scope_id, LEAST(effective_from, @to - interval '1 day'), @to, granted_by, 'Second role (QA set-up)', created_by, updated_by
            FROM app.role_assignment WHERE id = @src
            """, ("id", second), ("role", other), ("to", earlier), ("src", accountRow)); // set-up SQL: the grant API refuses a further role (PEN-33 design)
        Assert.Equal("2027-02-08T06:00Z", await EndOfAssignmentAsync(x.Org, second)); // set-up control
        Assert.Equal("2027-02-13T06:00Z", await EndOfAssignmentAsync(x.Org, accountRow));

        Now = Feb(3, 9);
        await R9Calc.OkAsync(await ExtendAsync(x.AdminA, account, "2027-02-14", "Surveyor visit moved (QA)"), "extend to 02-14");
        Assert.Equal("2027-02-15T06:00Z", await EndOfAssignmentAsync(x.Org, accountRow)); // guard: the account role moves
        Assert.Equal("2027-02-08T06:00Z", await EndOfAssignmentAsync(x.Org, second));
    }

    // ============================================================================ R4-5: list and detail agree on the record date after a zone change

    [Fact] // R4-5: South was America/Chicago until 2027-01-15 and Asia/Tokyo since; Dana (2026-01-01..2026-11-30) on 2027-02-01: records of 2026-11-30 20:00 Chicago (in), 2025-12-31 20:00 Chicago (out) and 2026-06-10 (in): the list holds exactly the records whose detail answers 200
    public async Task R4_5_GivenZoneChanged_WhenExternalListAndDetailRead_ThenTheyAgree()
    {
        var x = await OrgAsync(fx, "r4f2-zone");
        Now = Feb(1, 9);
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "External Auditor (view only)", "pack_records.view");

        async Task<Guid> RecordAtAsync(string title, DateTimeOffset createdAt)
        {
            var id = R9Calc.Id(await R2Pack.CreateOkAsync(x.AdminA, R2Pack.RecordBody(R2Pack.CorrectiveAction, x.South, title, R2Pack.CaFields()), $"record {title}"));
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET created_at = @t WHERE id = @r", ("t", createdAt.ToUniversalTime()), ("r", id));
            return id;
        }

        var lastDay = await RecordAtAsync("CA-1130", new DateTimeOffset(2026, 11, 30, 20, 0, 0, TimeSpan.FromHours(-6))); // 2026-12-01 in Tokyo
        var dayBefore = await RecordAtAsync("CA-1231", new DateTimeOffset(2025, 12, 31, 20, 0, 0, TimeSpan.FromHours(-6))); // 2026-01-01 in Tokyo
        var mid = await RecordAtAsync("CA-0610", new DateTimeOffset(2026, 6, 10, 17, 0, 0, TimeSpan.Zero));

        // set-up SQL: South's zone history: America/Chicago from 2020-01-01, Asia/Tokyo from 2027-01-15 (the site's current zone Tokyo)
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.site_timezone_history SET tz_id = 'America/Chicago', effective_from = '2020-01-01T00:00:00Z' WHERE site_id = @s", ("s", x.South));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.site_timezone_history (org_id, id, site_id, tz_id, previous_tz_id, effective_from, reason, changed_by, created_by, updated_by)
            SELECT @o, @id, @s, 'America/Chicago', NULL, '2020-01-01T00:00:00Z', 'Site opened (QA set-up)', NULL, @a, @a
            WHERE NOT EXISTS (SELECT 1 FROM app.site_timezone_history WHERE site_id = @s)
            """, ("o", x.Org), ("id", Guid.CreateVersion7()), ("s", x.South), ("a", x.AdminAId));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.site_timezone_history (org_id, id, site_id, tz_id, previous_tz_id, effective_from, reason, changed_by, created_by, updated_by)
            VALUES (@o, @id, @s, 'Asia/Tokyo', 'America/Chicago', '2027-01-15T00:00:00Z', 'Site moved (QA set-up)', @a, @a, @a)
            """, ("o", x.Org), ("id", Guid.CreateVersion7()), ("s", x.South), ("a", x.AdminAId));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.site SET time_zone = 'Asia/Tokyo' WHERE id = @s", ("s", x.South));

        var (_, dana) = await ExternalPersonAsync(fx, x, "Dana", role, [x.South], [R2Pack.CorrectiveAction], "2026-01-01", "2026-11-30", "2027-02-12");
        Now = Feb(1, 10);

        // the detail rule (zone at created_at): green guards of the reading
        Assert.Equal(HttpStatusCode.OK, (await dana.Client.GetAsync($"{R2Pack.PackRecords}/{lastDay}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await dana.Client.GetAsync($"{R2Pack.PackRecords}/{mid}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await dana.Client.GetAsync($"{R2Pack.PackRecords}/{dayBefore}")).StatusCode);

        var listed = (await R9Calc.ListAsync(dana.Client, R2Pack.PackRecords)).Select(R9Calc.Id).Order().ToArray();
        Assert.Equal(new[] { lastDay, mid }.Order().ToArray(), listed);
    }
}
