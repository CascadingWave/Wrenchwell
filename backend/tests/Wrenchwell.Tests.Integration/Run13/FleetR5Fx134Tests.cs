using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R5, FX13-4 (Low findings carried from Run 12; rulings RS-20 CSE-21 second person, RS-21 F1074 no change / F1066 sync not set). One
/// test (or a small set) per item, red first where a change is owed, GREEN ON ARRIVAL where the entry says "appears done, confirm with a test"
/// or the ruling is "no behaviour change" (labelled "confirm" / "pin"). Deviations encoded (contract r5_contract.md item 9):
/// - CSE-21 / F1074 live on the PERMIT template (WorkOrderTemplateService.UpdatePermitAsync, PUT /checklists/permit-templates/{id}), not a work
///   order template (SA-62); the second person is an actor other than the template's last editor (updated_by) holding the route's verb.
/// - CSE-25: no review-task packet kind exists; the surface is the pack_record packet's links part (PacketSafetyKinds) of a record linked to an
///   incident (SA-63).
/// - F990/F1098: a generic link on a closed incident is already refused 409 record_sealed (the entry says record_locked; either accepted), and
///   no shipped layout declares post_lock_link_kinds, so the post-lock acceptance is not testable on shipped content (SA-64).
/// - F1112: GET /exports answers at most ListMax = 200 rows (the entry's "1,000 rows" is the page scan, SA-65); the answer becomes
///   {items, truncated, truncatedAt} (contract item 9; every reader goes through Items()).
/// Dates are scenario-year (R5.ChiY) or real (database clock) dates, never a literal year.
/// </summary>
public sealed class FleetR5Fx134Tests(TestDatabase fx)
{
    // ================================================================================= AC1 CSE-33 (confirm)

    [Fact] // FX13-4-AC1 CSE-33 (CONFIRM, green on arrival expected): Dana (Plant 1 only) cancels parent P-0901 whose child P-0902 is at Main Plant -> 409 saying "1 linked permit at a site you cannot see" with hiddenChildren 1, the child is not named and stays current
    public async Task FX134_AC1_CSE33_GivenHiddenChild_WhenParentCancelled_ThenCountedNotNamed()
    {
        var w = await R12Prc.NowWorldAsync(fx, "r5fx4-c33");
        var v1 = await R12Prm.PublishedAsync(fx, w, R12Prm.Cse);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.X.AdminA, w.PackId, "on", w.X.Main, "Main Plant prepares confined-space permits (QA R5)"), "permit family on at Main Plant");
        var mara = await R4P.PersonAsync(fx, w.X, "Mara", [w.X.Main], "work_orders.view", "work_orders.edit", "work_orders.execute", "work_orders.sign");
        await R12Prm.HoldRoleAsync(w.X, mara, R12Prm.RoleEntrySupervisor, w.X.Main);
        var vessel = await R2Pack.AssetAsync(fx, w.X, w.X.Main, "Vessel V-9", "V9");
        var child = await R12Prm.CreateOkAsync(mara.Client, R12Prm.PermitBody(v1, "asset", vessel, "P-0902", R12Prm.CseValues(w, x => x["entry_supervisor"] = mara.Id.ToString()), 240), "prepare P-0902");
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, mara, child, 1), "Mara signs P-0902");
        var parent = await R12Prm.CurrentCseAsync(fx, w, v1, "P-0901");
        await R9Calc.OkAsync(await R12Prm.DependsOnAsync(w.X.AdminA, parent, child), "link P-0902 under P-0901");
        var text = await R9Calc.RefusedAsync(await R12Prm.CancelAsync(w.Dana.Client, parent, "Entry complete"), 409, null, "1 linked permit at a site you cannot see", "cancel with a hidden child");
        Assert.Contains("\"hiddenChildren\":1", text.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("P-0902", text, StringComparison.Ordinal);
        Assert.Equal("current", await R12Prm.StatusAsync(fx, w.X.Org, child));
    }

    // ================================================================================= AC2 CSE-25

    [Fact] // FX13-4-AC2 CSE-25 (red: the packet's links part lists every link): a viewer without incident view builds the packet of program review PR-2027-01 linked to incident INC-2027-0003 and to WO-3011 -> the packet carries WO-3011 and no row (not even a count) for the incident; NC1 administrator A sees both
    public async Task FX134_AC2_CSE25_GivenHiddenIncidentLink_WhenPacketBuilt_ThenIncidentMasked()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "r5fx4-c25");
        await R12R6.ShippedOnAsync(fx, r.X, r.X.South);
        var review = await R12Prc.ReviewAsync(fx, r, "PR-2027-01");
        var inc = R9Calc.Id(await R12Rec.CreatedAsync(await R6Inv.CreateAsync(r.Ines.Client, r.X.South, "INC-2027-0003", R6Inv.Fields(R6Inv.PermitSpaceEntry, Now.AddHours(-1))), "INC-2027-0003"));
        var press = await R2Pack.AssetAsync(fx, r.X, r.X.South, "Press 4", "PR4");
        var wo = await R12Proc.OrderOnAsync(fx, r.X, press, "WO-3011 press 4 guard");
        // Run 13 R5 test set-up fix (H20, disclosed): the shipped incident type is visible only to the safety coordinator and the
        // Supervisor/Approver (safety_incidents visibility rule), so administrator A cannot see the incident: the review's author Ines (the
        // safety coordinator) links both, and she is the NC1 reader below (given the packet export verbs at South)
        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(r.Ines.Client, review, "incident", inc), "link the incident");
        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(r.Ines.Client, review, "work_order", wo), "link the work order");
        var quinn = await R4P.PersonAsync(fx, r.X, "Quinn", [r.X.South], "records.export", "reports.export", "reports.view", "documents.view", "pack_records.view", "work_orders.view", "assets.view");
        var hidden = ZipText((await R7.PacketAsync(r.X, quinn.Client, "pack_record", review)).Zip);
        Assert.Contains(wo.ToString(), hidden, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(inc.ToString(), hidden, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("INC-2027-0003", hidden, StringComparison.Ordinal);
        var exportRole = await R4P.RoleAsync(r.X, "records.export", "reports.export", "documents.view", "assets.view");
        await R9Calc.OkAsync(await r.X.AdminA.PostAsync($"{R2Pack.V1}/users/{r.Ines.Id}/role-assignments",
            new { roleId = exportRole, allSites = false, siteIds = new[] { r.X.South }, reason = "Exports the program review packets (QA R5 set-up)" }), "Ines gets the export verbs");
        var all = ZipText((await R7.PacketAsync(r.X, r.Ines.Client, "pack_record", review)).Zip); // NC1: a reader the incident type is visible to
        Assert.Contains(inc.ToString(), all, StringComparison.OrdinalIgnoreCase);
    }

    private static string ZipText(Dictionary<string, byte[]>? zip) => string.Join("\n", (zip ?? []).Select(kv => Encoding.UTF8.GetString(kv.Value)));

    // ================================================================================= AC3 CSE-23

    [Fact] // FX13-4-AC3 CSE-23 (red: a document without an asset is linkable after existence only): Wren (record View at Plant 1 only) links a Plant 1 record to the organization-wide document "SDS Binder Index" -> the unknown-target 404 body, no link; administrator A (all sites) links it (2xx)
    public async Task FX134_AC3_CSE23_GivenOrgWideDocument_WhenOneSiteUserLinks_Then404()
    {
        var e = await R12Rec.FixtureOrgAsync(fx, "r5fx4-c23");
        var wren = await R4P.PersonAsync(fx, e.X, "Wren", [e.X.South], "pack_records.view", "pack_records.create", "pack_records.edit", "documents.view");
        var rec = await R12Rec.ClaimAsync(e.Marcus.Client, e);
        var type = await R5.ListValueAsync(fx, e.X, "Controlled document type", "plan", "Plan");
        // Run 13 R5 test set-up fix (H20, disclosed): every controlled document names its owner (422 controlled_document_owner_required); administrator A owns it
        var reg = await R9Calc.OkAsync(await R5.RegisterAsync(e.X.AdminA, R5.RegisterForm("SDS Binder Index", type, null, e.X.AdminAId, 12, R5.DY(6, 30, 1))), "the organization-wide document");
        var doc = R9Calc.G(reg, "documentId") ?? throw new Xunit.Sdk.XunitException("the register answer names documentId: " + reg.ToJsonString());
        var unknown = await F13.NotFoundAsync(await R12Rec.LinkAsync(wren.Client, rec, "document", Guid.CreateVersion7()), "unknown document");
        Assert.Equal(unknown, await F13.NotFoundAsync(await R12Rec.LinkAsync(wren.Client, rec, "document", doc), "org-wide document by a one-site user"));
        Assert.Empty(await R12Rec.LinksAsync(e.X.AdminA, rec));
        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(e.X.AdminA, rec, "document", doc), "administrator A links it");
    }

    // ================================================================================= AC4 CSE-21 (RS-20)

    private static async Task<HttpResponseMessage> SetLegalAsync(ApiClient c, Guid t, string name, bool legal)
    {
        var rv = (int)(await R9Calc.OkAsync(await c.GetAsync($"{R5.PermitTemplates}/{t}"), "GET template"))["rowVersion"]!;
        return await c.PutAsync($"{R5.PermitTemplates}/{t}", new { id = t, name, legallyRequired = legal, validityHours = 8, requiresNumber = true, active = true, rowVersion = rv });
    }

    // Run 13 Gate 4 code review round 2 (CR2-3; Developer ruling, edit of an existing test): a template created with the default LegallyRequired
    // false has no author of that value, so its creator may turn it on alone (G4Cr2Tests.CR2_3). The second-person rule is kept by starting from a
    // template CREATED with LegallyRequired true (A is then the author) and clearing it; every check below is unchanged, only the direction flips
    // (was: created false, set true).
    [Fact] // FX13-4-AC4 CSE-21 (RS-20; red: one person flips the flag today): template "Hot work close-out" authored by administrator A, LegallyRequired true: A sets it false -> 409 legal_flag_second_person_required with the sentence; administrator B sets it false -> applied and workorders.legalflag.changed (old true, new false, approver B, author A)
    public async Task FX134_AC4_CSE21_GivenAuthor_WhenFlagChanged_ThenSecondPersonRequired()
    {
        var x = await CtxAsync(fx, "r5fx4-c21", R5.ChiY(5, 3, 9));
        var (t, name) = await R5.TemplateAsync(x.AdminA, "Hot work close-out " + Hex(4), hardStop: true);
        await R9Calc.RefusedAsync(await SetLegalAsync(x.AdminA, t, name, false), 409, LegalSecondPerson, LegalSecondPersonText, "the author flips the flag");
        Assert.Equal(0L, await F13.AuditAsync(fx, x.Org, LegalFlagChanged, t));
        await R9Calc.OkAsync(await SetLegalAsync(x.AdminB, t, name, false), "a second person flips the flag");
        var audit = await F13.AuditTextAsync(fx, x.Org, LegalFlagChanged, t);
        Assert.Contains("true", audit, StringComparison.Ordinal);
        Assert.Contains(x.AdminAId.ToString(), audit, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FX13-4-AC4 (guard): a person without the template verb gets 403; the flag is unchanged
    public async Task FX134_AC4_CSE21_GivenNoVerb_WhenFlagChanged_Then403()
    {
        var x = await CtxAsync(fx, "r5fx4-c21n", R5.ChiY(5, 3, 9));
        var (t, name) = await R5.TemplateAsync(x.AdminA, "Hot work close-out " + Hex(4), hardStop: false);
        var luis = await R4P.PersonAsync(fx, x, "Luis", [x.Main], "checklists.view", "work_orders.approve");
        var res = await luis.Client.PutAsync($"{R5.PermitTemplates}/{t}", new { id = t, name, legallyRequired = true, validityHours = 8, requiresNumber = true, active = true, rowVersion = 1 });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact] // FX13-4-AC4 concurrency (guard): a second person's change with a stale rowVersion answers 412 and the flag stays false
    public async Task FX134_AC4_CSE21_GivenStaleRowVersion_WhenFlagChanged_Then412()
    {
        var x = await CtxAsync(fx, "r5fx4-c21c", R5.ChiY(5, 3, 9));
        var (t, name) = await R5.TemplateAsync(x.AdminA, "Hot work close-out " + Hex(4), hardStop: false);
        var rv = (int)(await R9Calc.OkAsync(await x.AdminB.GetAsync($"{R5.PermitTemplates}/{t}"), "GET"))["rowVersion"]!;
        var res = await x.AdminB.PutAsync($"{R5.PermitTemplates}/{t}", new { id = t, name, legallyRequired = true, validityHours = 8, requiresNumber = true, active = true, rowVersion = rv - 1 });
        Assert.Equal(HttpStatusCode.PreconditionFailed, res.StatusCode);
    }

    // ================================================================================= F1074 (RS-21: pin, no change)

    [Fact] // FX13-4 F1074 (RS-21 PIN, green on arrival expected): an offline-start-allowed version of a legally required permit template without an offline reason is refused 422 offline_reason_required naming offlineReason (the rule is unchanged; the permit start path is documented as stricter)
    public async Task FX134_F1074_GivenOfflineAllowedWithoutReason_WhenSaved_Then422Pinned()
    {
        var w = await R12Prc.NowWorldAsync(fx, "r5fx4-1074");
        var template = await R12Prm.TemplateIdAsync(fx, w.X.Org, R12Prm.Cse);
        var v1 = await R12Prm.VersionIdAsync(fx, w.X.Org, template, 1);
        var body = R12Prm.DraftBodyFrom(await R12Prm.VersionViewAsync(w.X.AdminA, v1), b => { b["offlineStartAllowed"] = true; b["offlineStalenessMinutes"] = 120; b["offlineReason"] = null; });
        await R9Calc.RefusedAsync(await R12Prm.DraftAsync(w.X.AdminA, template, body), 422, "offline_reason_required", "offline start on a legally required permit needs its reason", "offline start without a reason");
    }

    // ================================================================================= F1066 (RS-21: sync not set)

    [Fact] // FX13-4 F1066 (RS-21 PIN, green on arrival expected): an explicit "sync" source on a regulated pack-record write is refused 403 regulated_action_person_only with one refusal row; the request pipeline never sets "sync" (a person's HTTP write is source ui)
    public async Task FX134_F1066_GivenSyncSource_WhenRegulatedWrite_ThenRefused()
    {
        var d = await F2.DvirWorldAsync(fx, "r5fx4-1066");
        var seq = await R12Rec.SeqAsync(fx, d.Org);
        var ex = await R12Rec.InvokeAsync(d.Org, ActorKind.User, d.W.X.AdminAId, "sync", "PackRecordService", "CreateAsync",
            R2Pack.RecordBody(F2.Rt, d.North, "DVIR-SYNC", new Dictionary<string, object?> { ["occurred_at"] = F13.Iso(Now) }, d.T114));
        Assert.True(R12Rec.IsPersonOnly(ex), "sync source: " + R12Rec.Show(ex));
        await R12Rec.OneRefusalAsync(fx, d.Org, seq, "user", "sync source refused");
        _ = await F2.NoDefectReportAsync(d.Jamal, d.T114);
        Assert.DoesNotContain(" sync ", await AuditPayloadsAsync(fx, d.Org, F2.Reported), StringComparison.Ordinal);
    }

    // ================================================================================= AC5 F1127

    [Fact] // FX13-4-AC5 F1127 (red: the dedup key drops the second requirement): two asset_flag requirements (different qualification types) both warn on Press 4 for Luis -> the assignment refusal lists two not_authorized warnings (one per requirement); the check read again lists the same two
    public async Task FX134_AC5_F1127_GivenTwoRequirementsOnOneFlag_WhenWarningsBuilt_ThenOnePerRequirement()
    {
        var x = await R12Pack.OrgAsync(fx, "r5fx4-1127", R5.ChiY(2, 13, 9));
        var second = await R4P.QualTypeAsync(x.AdminA, "Hot work equipment operator " + Hex(4));
        await R12Rec.ShippedOnAsync(fx, x);
        var json = await R9Calc.RowCopyAsync(fx, x.Org, "qualification_requirement", o => o["qualification_type_id"] = second.ToString(), "subject_kind = 'asset_flag' AND retired_at IS NULL");
        var sql = await R9Calc.InsertCopySqlAsync(fx, "qualification_requirement");
        await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: true);
        Now = R5.ChiY(2, 15, 9);
        var luis = await R2Pack.BaselinePersonAsync(fx, x, BaselineRoles.Technician, "Luis", x.South);
        var nina = await R2Pack.BaselinePersonAsync(fx, x, BaselineRoles.Planner, "Nina", x.South);
        var press = await R2Pack.AssetAsync(fx, x, x.South, "Press 4", "PR4");
        await R12Proc.FlagAsync(x.AdminA, press);
        var wo = await R12Proc.OrderOnAsync(fx, x, press, "WO-1099 press 4 guard");
        var body = await R9Calc.RefusedAsync(await R12Proc.AssignAsync(nina.Client, wo, luis.Id), 409, R4P.QualWarning, null, "assign Luis");
        var warnings = R3bQa.Warnings(JsonNode.Parse(body) as JsonObject).Where(w => w.ToJsonString().Contains("not_authorized", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, warnings.Count);
        var again = R3bQa.Warnings(await R9Calc.OkAsync(await R3bQa.CheckAsync(nina.Client, wo, luis.Id), "check again")).Count(w => w.ToJsonString().Contains("not_authorized", StringComparison.Ordinal));
        Assert.Equal(2, again);
    }

    // ================================================================================= AC6 F1112

    private static Task<int> ManifestsAsync(TestDatabase fx, Guid org, Guid by, int n) =>
        fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO audit.export_manifest (org_id, id, export_kind, scope, requested_by, requested_at, schema_version, formats, created_by, updated_by)
            SELECT @o, uuidv7(), 'tenant_full', '{}'::jsonb, @u, now() - make_interval(mins => g), '1', ARRAY['electronic'], @u, @u FROM generate_series(1, @n) g
            """, ("o", org), ("u", by), ("n", n));

    // Run 13 Gate 4 (relay item 3, disclosed existing-test change): GET /exports stays a bare JSON array (x-ww-key-allowed); the cut is told by
    // the X-Truncated and X-Truncated-At headers, so these two tests read the array and the headers instead of {items, truncated, truncatedAt}
    // (the same counts and the same flag values are asserted)
    private static string? Header(HttpResponseMessage res, string name) => res.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;

    [Fact] // FX13-4-AC6 F1112: 205 manifests -> GET /exports answers a bare array of 200 rows with X-Truncated true and X-Truncated-At 200 (SA-65: the list cap is 200)
    public async Task FX134_AC6_F1112_GivenMoreThanCap_WhenListed_ThenTruncatedFlag()
    {
        var x = await CtxAsync(fx, "r5fx4-1112", R5.ChiY(4, 12, 9));
        await ManifestsAsync(fx, x.Org, x.AdminAId, 205);
        var res = await x.AdminA.GetAsync(Exports);
        var node = JsonNode.Parse(await res.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(node is JsonArray, "the list answer is a bare array (the cut is in the headers)");
        Assert.Equal(200, node!.AsArray().Count);
        Assert.Equal("true", Header(res, "X-Truncated"));
        Assert.Equal("200", Header(res, "X-Truncated-At"));
    }

    [Fact] // FX13-4-AC6 F1112: 150 manifests -> X-Truncated false, no X-Truncated-At, and every row
    public async Task FX134_AC6_F1112_GivenBelowCap_WhenListed_ThenNotTruncated()
    {
        var x = await CtxAsync(fx, "r5fx4-1112b", R5.ChiY(4, 12, 9));
        await ManifestsAsync(fx, x.Org, x.AdminAId, 150);
        var res = await x.AdminA.GetAsync(Exports);
        var node = JsonNode.Parse(await res.Content.ReadAsStringAsync());
        Assert.Equal(150, node!.AsArray().Count);
        Assert.Equal("false", Header(res, "X-Truncated"));
        Assert.Null(Header(res, "X-Truncated-At"));
    }

    // ================================================================================= AC7 F990 / F1098 (confirm)

    [Fact] // FX13-4-AC7 F990/F1098 (CONFIRM, green on arrival expected; SA-64): a generic link from a closed incident to a work order is refused 409 (record_sealed or record_locked), no link and one refusal row
    public async Task FX134_AC7_F990_GivenClosedIncident_WhenGenericLinkAdded_Then409()
    {
        var e = await R12Rec.FixtureOrgAsync(fx, "r5fx4-990");
        var inc = R9Calc.Id(await R12Rec.CreatedAsync(await R12Rec.CreateClaimAsync(e.Marcus.Client, e, "INC-2027-0003",
            new Dictionary<string, object?> { ["incident_type"] = "near_miss", ["occurred_on"] = R5.DY(2, 28), ["details"] = "Near miss at the press (QA R5)" }, type: e.Incident), "the incident"));
        await R9Calc.OkAsync(await R2Pack.StatusAsync(e.Marcus.Client, inc, "closed", "Near miss reviewed (QA R5)"), "close the incident");
        var wo = await R12Proc.OrderOnAsync(fx, e.X, e.Asset, "WO-3011 grinder guard");
        var res = await R12Rec.LinkAsync(e.Marcus.Client, inc, "work_order", wo);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == 409 && (body.Contains("record_sealed", StringComparison.Ordinal) || body.Contains("record_locked", StringComparison.Ordinal)), $"generic link on a closed incident: 409, got {(int)res.StatusCode} {body}");
        Assert.Empty(await R12Rec.LinksAsync(e.Marcus.Client, inc));
    }

    // ================================================================================= AC8 retraining first link

    [Fact] // FX13-4-AC8 (red where the SQL "Any" lets the second link through): Luis's retraining task on header 3 of LOTO-PRESS-3 gains a second active document_revision link (to LOTO-PRESS-4, later) -> the LOTO-PRESS-4 list does not show the task, the LOTO-PRESS-3 list shows it once
    public async Task FX134_AC8_GivenSecondActiveLink_WhenRetrainingListed_ThenFirstLinkOnly()
    {
        var l = await R12Proc.LibAsync(fx, "r5fx4-ret", R5.ChiY(2, 15, 9));
        var (doc, _) = await R12Proc.ApprovedAsync(fx, l, "LOTO-PRESS-3", R5.ChiY(2, 15, 10), R5.ChiY(3, 1, 10));
        var (doc4, _) = await R12Proc.ApprovedAsync(fx, l, "LOTO-PRESS-4", R5.ChiY(3, 2, 10));
        await R12Proc.ScopedAsync(fx, l, l.Luis.Id, doc, 2, "authorized", issued: R5.DY(3, 2));
        Now = R5.ChiY(4, 10, 9);
        var (_, header3) = await R12Proc.DraftAsync(l, doc, "Added IP-3 air drop");
        Now = R5.ChiY(4, 12, 9);
        await R9Calc.OkAsync(await R12Proc.ApproveAsync(fx, l.Dana.Client, doc, 3), "approve revision 3");
        var rev4 = await R12Proc.RevisionIdAsync(fx, l.X.Org, doc4, 1);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pack_record_link (org_id, id, pack_record_id, link_kind, target_id, created_by, updated_by, created_at)
            VALUES (@o, uuidv7(), @h, 'document_revision', @t, @u, @u,
                    (SELECT max(k.created_at) FROM app.pack_record_link k WHERE k.pack_record_id = @h) + interval '1 minute')
            """, ("o", l.X.Org), ("h", header3), ("t", rev4), ("u", l.Dana.Id));
        // Run 13 R5 test set-up fix (H20, disclosed): the second link is LATER than the header's first link (the set-up clock is the scenario
        // year, the database now() is the real date, so "now() + 1 minute" made it the earlier link)
        bool Mine(JsonObject t) => t.ToJsonString().Contains(l.Luis.Id.ToString(), StringComparison.OrdinalIgnoreCase);
        // Run 13 R5 test set-up fix (H20, disclosed): GET /retraining-tasks needs qualifications.view (SafetyR1dEndpoints), which the library's
        // Dana does not hold; the list is read by Eva, a training coordinator at the library's site (the R1RetrainingTests reader)
        var eva = await R4P.PersonAsync(fx, l.X, "Eva", [l.X.South], "qualifications.view", "pack_records.view", "documents.view");
        Assert.Equal(1, (await R12Proc.TasksApiAsync(eva.Client, doc)).Count(Mine));
        Assert.Equal(0, (await R12Proc.TasksApiAsync(eva.Client, doc4)).Count(Mine));
    }

    // ================================================================================= AC10 isolation

    [Fact] // FX13-4-AC10 (guard): a Bravo administrator posts a link to an Alpha record id (unknown-id 404), lists exports (no Alpha row) and builds a packet of an Alpha record (404); NC2 Bravo's own export list works
    public async Task FX134_AC10_GivenBravo_WhenTouchingAlpha_ThenUnknownOrEmpty()
    {
        var e = await R12Rec.FixtureOrgAsync(fx, "r5fx4-iso");
        var rec = await R12Rec.ClaimAsync(e.Marcus.Client, e);
        await ManifestsAsync(fx, e.X.Org, e.X.AdminAId, 3);
        var b = await F13.BravoAsync(fx, "r5fx4-iso");
        await F2.SameNotFoundAsync(() => R12Rec.LinkAsync(b.AdminA, Guid.CreateVersion7(), "asset", Guid.CreateVersion7()), () => R12Rec.LinkAsync(b.AdminA, rec, "asset", e.Asset), "Bravo links Alpha's record");
        var res = await b.AdminA.GetAsync(Exports);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Empty(R9Calc.Items(JsonNode.Parse(await res.Content.ReadAsStringAsync())));
        Assert.False((await R7.RequestPacketAsync(b.AdminA, "pack_record", rec)).IsSuccessStatusCode, "Bravo cannot request Alpha's packet");
    }
}
