using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Assets;

/// <summary>Statuses, downtime, retire and dispose, pack flags, downtime cost rate and restricted editing (AST-12, 15, 16, 26, 29). Round R4Assets.</summary>
public sealed class AssetLifecycleTests(TestDatabase fx)
{
    private static async Task<int> Rv(ApiClient c, Guid id) => await R4Assets.RowVersionAsync(c, id);

    [Fact] // AST-15 S1, S2, S3, S4: out of service needs a reason; back-dating needs a reason; downtime 08:00-14:30 is 6.5 h derived from the events
    public async Task AST15_S1_S4_GivenInService_WhenOutOfServiceAndBack_ThenReasonRequiredBackdateReasonedDowntimeDerived()
    {
        var o = await R2.OrgAsync(fx, "ast-status");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var id = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Coolant pump", "CP-1"));
        var before = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @id", ("id", id));

        var noReason = await admin.PostAsync($"/api/v1/assets/{id}/status", new { status = "out_of_service", rowVersion = await Rv(admin, id) });
        Assert.NotNull((await R4Assets.ProblemAsync(noReason, (HttpStatusCode)422))["errors"]!["reasonValueId"]);
        Assert.Equal(before, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @id", ("id", id)));
        Assert.Equal("in_service", (string)(await R4Assets.DetailAsync(admin, id))["status"]!);

        var breakdown = await fx.ListValueAsync(o.Org.OrgId, "Out-of-service reason", "breakdown");
        var start = DateTimeOffset.UtcNow.AddHours(-10);
        start = new DateTimeOffset(start.Year, start.Month, start.Day, start.Hour, 0, 0, TimeSpan.Zero);
        var end = start.AddHours(6.5);

        var noBackdate = await admin.PostAsync($"/api/v1/assets/{id}/status", new { status = "out_of_service", reasonValueId = breakdown, effectiveAt = start, rowVersion = await Rv(admin, id) });
        Assert.NotNull((await R4Assets.ProblemAsync(noBackdate, (HttpStatusCode)422))["errors"]!["backdateReason"]);

        var oos = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{id}/status",
            new { status = "out_of_service", reasonValueId = breakdown, effectiveAt = start, backdateReason = "Entered after the shift", rowVersion = await Rv(admin, id) }));
        Assert.Equal("out_of_service", (string)oos["status"]!);
        Assert.Equal("Breakdown", (string)oos["outOfServiceReason"]!);
        var back = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{id}/status",
            new { status = "in_service", reasonText = "Repaired", effectiveAt = end, backdateReason = "Entered after the shift", rowVersion = (int)oos["rowVersion"]! }));
        var downtime = back["downtime"]!.AsArray();
        Assert.Single(downtime);
        Assert.Equal(6.5m, (decimal)downtime[0]!["hours"]!);
        Assert.Equal(6.5m, (decimal)back["totalDowntimeHours"]!);

        // S4: history lists from, to, reason, who, effective and recorded time (recorded is the server time, not the back-dated one)
        var history = back["statusHistory"]!.AsArray();
        Assert.Equal(2, history.Count);
        var first = history[1]!;
        Assert.Equal("in_service", (string)first["fromStatus"]!);
        Assert.Equal("out_of_service", (string)first["toStatus"]!);
        Assert.Equal("Breakdown", (string)first["reason"]!);
        Assert.Equal("Ada Admin", (string)first["byName"]!);
        Assert.True((DateTimeOffset)first["recordedAt"]! > (DateTimeOffset)first["effectiveAt"]!.GetValue<DateTimeOffset>().AddHours(5));
        Assert.Equal(2L, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.status_changed' AND entity_id = @id AND new_value->>'backdate_reason' = 'Entered after the shift' AND new_value ? 'recorded_at' AND new_value ? 'effective_at'", ("id", id)));

        // the database itself refuses an out-of-service event without a reason (ck_asset_status_event_reason_needed)
        var pg = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, """
            INSERT INTO app.asset_status_event (org_id, id, asset_id, from_status, to_status, effective_at, location_id_at_time, created_by, updated_by)
            VALUES (@o, uuidv7(), @a, 'in_service', 'out_of_service', now(), @l, @u, @u)
            """, ("o", o.Org.OrgId), ("a", id), ("l", s.Room1), ("u", o.Org.AdminId)));
        Assert.Equal("23514", pg.SqlState);
    }

    [Fact] // AST-15 S5, S6: a second out-of-service while out is a reason change on the open interval; disposed is terminal; retired reactivates with a reason
    public async Task AST15_S5_S6_GivenOutOfService_WhenSetAgain_ThenReasonChange_AndDisposedIsTerminal()
    {
        var o = await R2.OrgAsync(fx, "ast-status");
        var s = await fx.StructureAsync(o, " b");
        var admin = await fx.AdminAsync(o);
        var id = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Press", "PR-1"));
        var breakdown = await fx.ListValueAsync(o.Org.OrgId, "Out-of-service reason", "breakdown");
        var parts = await fx.ListValueAsync(o.Org.OrgId, "Out-of-service reason", "awaiting_parts");
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{id}/status", new { status = "out_of_service", reasonValueId = breakdown, rowVersion = await Rv(admin, id) }));
        var again = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{id}/status", new { status = "out_of_service", reasonValueId = parts, rowVersion = await Rv(admin, id) }));
        var intervals = again["downtime"]!.AsArray();
        Assert.Single(intervals);
        Assert.Null(intervals[0]!["end"]);
        Assert.Equal("Awaiting parts", (string)intervals[0]!["reason"]!);
        Assert.Equal("Awaiting parts", (string)again["outOfServiceReason"]!);

        var retire = await fx.ListValueAsync(o.Org.OrgId, "Retirement reason", "scrapped");
        var today = await fx.TodayAsync(o.Org.OrgId);
        var disposed = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{id}/dispose",
            new { disposalDate = today, disposalMethod = "Scrap dealer", disposalValue = 120m, reasonValueId = retire, rowVersion = await Rv(admin, id) }));
        Assert.Equal("disposed", (string)disposed["status"]!);
        var react = await admin.PostAsync($"/api/v1/assets/{id}/reactivate", new { reason = "Mistake", rowVersion = (int)disposed["rowVersion"]! });
        Assert.Contains("terminal", (string)(await R4Assets.ProblemAsync(react, HttpStatusCode.Conflict))["detail"]!);
        var status = await admin.PostAsync($"/api/v1/assets/{id}/status", new { status = "in_service", rowVersion = (int)disposed["rowVersion"]! });
        await R4Assets.ProblemAsync(status, HttpStatusCode.Conflict);
        // the database refuses any event out of disposed (ck_asset_status_event_disposed_terminal)
        var pg = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, """
            INSERT INTO app.asset_status_event (org_id, id, asset_id, from_status, to_status, reason_text, effective_at, location_id_at_time, created_by, updated_by)
            VALUES (@o, uuidv7(), @a, 'disposed', 'in_service', 'x', now(), @l, @u, @u)
            """, ("o", o.Org.OrgId), ("a", id), ("l", s.Room1), ("u", o.Org.AdminId)));
        Assert.Equal("23514", pg.SqlState);
    }

    // AST-04 S4: the retired asset is absent from the browser list by default and listed as retired with Show retired
    [Fact] // AST-16 S1, S2, S4: retire records date, reason, user, audit and a retention stamp; no delete route and the database blocks delete; an active child blocks retire unless retired in the same action
    public async Task AST16_GivenParentWithActiveChild_WhenRetiring_ThenBlockedUnlessChildrenRetire_AndNeverDeleted()
    {
        var o = await R2.OrgAsync(fx, "ast-retire");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var parent = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Pump set", "PS-1"));
        var child = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, s.Room1, "Pump set motor", "PS-1-M", parent: parent));
        var reason = await fx.ListValueAsync(o.Org.OrgId, "Retirement reason", "end_of_life");
        await fx.ApproveRetentionAsync(o, "asset", 7, "year"); // an approved policy for record type "asset" (D32: without one nothing is stamped)

        var blocked = await admin.PostAsync($"/api/v1/assets/{parent}/retire", new { reasonValueId = reason, rowVersion = await Rv(admin, parent) });
        Assert.Contains("active child", (string)(await R4Assets.ProblemAsync(blocked, HttpStatusCode.Conflict))["detail"]!);
        Assert.Equal("in_service", (string)(await R4Assets.DetailAsync(admin, parent))["status"]!);
        // the database guard holds even past the service (deferred constraint trigger, checked at commit)
        var pg = await fx.AsAppAsync(o.Org.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "UPDATE app.asset SET status = 'retired', retired_at = now(), row_version = row_version + 1 WHERE id = @id", ("id", parent));
            return await Sql.RaisesAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
        });
        Assert.Equal("23514", pg.SqlState);

        var noReason = await admin.PostAsync($"/api/v1/assets/{parent}/retire", new { children = "retire", rowVersion = await Rv(admin, parent) });
        Assert.NotNull((await R4Assets.ProblemAsync(noReason, (HttpStatusCode)422))["errors"]!["reasonValueId"]);

        var retired = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{parent}/retire", new { reasonValueId = reason, children = "retire", rowVersion = await Rv(admin, parent) }));
        Assert.Equal("retired", (string)retired["status"]!);
        Assert.Equal("Ada Admin", (string)retired["retiredByName"]!);
        Assert.Equal("End of life", (string)retired["retirementReason"]!);
        Assert.NotNull(retired["retiredAt"]);
        Assert.Equal("retired", (string)(await R4Assets.DetailAsync(admin, child))["status"]!);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.retired' AND entity_id = @id", ("id", parent)));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM rules.retention_stamp st JOIN rules.record_type rt ON rt.id = st.record_type_id WHERE rt.code = 'asset' AND st.record_id = @id", ("id", parent)));

        // S2: no delete route for assets; the database refuses a delete (tg_reject_delete, WW002)
        var del = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/assets/{parent}", null);
        Assert.True(del.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound, $"DELETE answered {(int)del.StatusCode}");
        var delPg = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "DELETE FROM app.asset WHERE id = @id", ("id", parent)));
        Assert.True(delPg.SqlState is "WW002" or "42501", delPg.SqlState);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset WHERE id = @id", ("id", parent)));

        // retired assets stay readable; the browser hides them by default and lists them under Show retired (AST-04 S4)
        var hidden = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets?locationId={s.Room1}"));
        Assert.DoesNotContain(parent.ToString(), hidden["items"]!.AsArray().Select(i => (string)i!["id"]!));
        var shown = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets?locationId={s.Room1}&showRetired=true"));
        Assert.Equal("retired", (string)shown["items"]!.AsArray().Single(i => (string)i!["id"]! == parent.ToString())!["status"]!);
    }

    [Fact] // AST-16 S5: an administrator reactivates a retired asset with a reason: back in service, one audit event, the tag re-checked; no reason or no edit right is refused and changes nothing
    public async Task AST16_S5_GivenRetiredAsset_WhenAdministratorReactivatesWithReason_ThenInServiceAuditedAndTagRechecked()
    {
        var o = await R2.OrgAsync(fx, "ast-retire");
        var s = await fx.StructureAsync(o, " react");
        var admin = await fx.AdminAsync(o);
        var id = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Dust extractor", "DX-1"));
        var reason = await fx.ListValueAsync(o.Org.OrgId, "Retirement reason", "end_of_life");
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{id}/retire", new { reasonValueId = reason, rowVersion = await Rv(admin, id) }));
        const string reactivated = "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.reactivated' AND entity_id = @id";

        // negative: a blank reason is refused at the field; the asset stays retired and nothing is audited
        var noReason = await admin.PostAsync($"/api/v1/assets/{id}/reactivate", new { reason = "  ", newTag = (string?)null, rowVersion = await Rv(admin, id) });
        Assert.NotNull((await R4Assets.ProblemAsync(noReason, (HttpStatusCode)422))["errors"]!["reason"]);
        Assert.Equal("retired", (string)(await R4Assets.DetailAsync(admin, id))["status"]!);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, reactivated, ("id", id)));

        // negative: a technician (no assets edit right) is refused; the asset stays retired
        var tech = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PostAsync($"/api/v1/assets/{id}/reactivate", new { reason = "Back in use", newTag = (string?)null, rowVersion = await Rv(admin, id) }));
        Assert.Equal("retired", (string)(await R4Assets.DetailAsync(admin, id))["status"]!);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, reactivated, ("id", id)));

        // the tag is re-checked: another asset took DX-1 while this one was retired, so reactivation asks for a new tag
        await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room2, "Dust extractor two", "DX-1"));
        var taken = await admin.PostAsync($"/api/v1/assets/{id}/reactivate", new { reason = "Back in use", newTag = (string?)null, rowVersion = await Rv(admin, id) });
        Assert.NotNull((await R4Assets.ProblemAsync(taken, (HttpStatusCode)422))["errors"]!["newTag"]);
        Assert.Equal("retired", (string)(await R4Assets.DetailAsync(admin, id))["status"]!);

        var ok = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{id}/reactivate", new { reason = "Back in use", newTag = "DX-1-R", rowVersion = await Rv(admin, id) }));
        Assert.Equal("in_service", (string)ok["status"]!);
        Assert.Equal("DX-1-R", (string)ok["tag"]!);
        Assert.Null(ok["retiredAt"]);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, reactivated + " AND reason = 'Back in use' AND old_value->>'status' = 'retired' AND new_value->>'status' = 'in_service'", ("id", id)));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @id AND from_status = 'retired' AND to_status = 'in_service'", ("id", id)));

        // an asset already in service cannot be reactivated again (no second event)
        await R4Assets.ProblemAsync(await admin.PostAsync($"/api/v1/assets/{id}/reactivate", new { reason = "Again", newTag = (string?)null, rowVersion = (int)ok["rowVersion"]! }), HttpStatusCode.Conflict);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, reactivated, ("id", id)));
    }

    [Fact] // AST-12 S1-S4: pack flags offered only when the pack is on; set and clear audited; pack off hides but retains; unknown code refused with nothing stored
    public async Task AST12_GivenSafetyPack_WhenFlagsSetClearedAndPackSwitched_ThenOfferedAuditedHiddenAndRetained()
    {
        var o = await R2.OrgAsync(fx, "ast-packs");
        var s = await fx.StructureAsync(o);
        await fx.EnsurePackFlagAsync("safety", "qa_lockout_required", "Lockout required");
        var admin = await fx.AdminAsync(o);
        var id = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Conveyor", "CV-1"));
        Assert.DoesNotContain("qa_lockout_required", (await R4Assets.DetailAsync(admin, id))["availablePackFlags"]!.AsArray().Select(f => (string)f!["code"]!));
        var off = await admin.PostAsync($"/api/v1/assets/{id}/flags", new { code = "qa_lockout_required" });
        Assert.NotNull((await R4Assets.ProblemAsync(off, (HttpStatusCode)422))["errors"]!["code"]);

        await R4Assets.SwitchPackAsync(admin, "safety", "on");
        Assert.Contains("qa_lockout_required", (await R4Assets.DetailAsync(admin, id))["availablePackFlags"]!.AsArray().Select(f => (string)f!["code"]!));
        var set = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{id}/flags", new { code = "qa_lockout_required", note = "Isolation point at panel 4" }));
        Assert.Equal("Lockout required", (string)set["packFlags"]!.AsArray().Single()!["name"]!);
        var cleared = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{id}/flags/qa_lockout_required/clear", null));
        Assert.Empty(cleared["packFlags"]!.AsArray());
        Assert.Equal(2L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action IN ('asset.pack_flag_set','asset.pack_flag_cleared') AND entity_id = @id", ("id", id)));

        // S3: set again, switch the pack off: hidden on the asset, the value is kept, and it shows again when switched back on
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{id}/flags", new { code = "qa_lockout_required" }));
        await R4Assets.SwitchPackAsync(admin, "safety", "off");
        Assert.Empty((await R4Assets.DetailAsync(admin, id))["packFlags"]!.AsArray());
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_pack_flag WHERE asset_id = @id AND cleared_at IS NULL", ("id", id)));
        await R4Assets.SwitchPackAsync(admin, "safety", "on");
        Assert.Single((await R4Assets.DetailAsync(admin, id))["packFlags"]!.AsArray());

        // S4: an unknown code is refused with 422 and nothing is stored
        var before = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_pack_flag");
        var unknown = await admin.PostAsync($"/api/v1/assets/{id}/flags", new { code = "no_such_flag" });
        Assert.NotNull((await R4Assets.ProblemAsync(unknown, (HttpStatusCode)422))["errors"]!["code"]);
        Assert.Equal(before, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_pack_flag"));
    }

    [Fact] // AST-29 S1-S4: the class rate applies; the asset rate overrides; negative refused; a change is audited and earlier rows are kept, not rewritten
    public async Task AST29_GivenClassRate_WhenAssetRateSetAndChanged_ThenOverridesAuditedAndNotRetroactive()
    {
        var o = await R2.OrgAsync(fx, "ast-rate");
        var s = await fx.StructureAsync(o);
        await fx.ClassRateAsync(o.Org.OrgId, s.PumpClass, 500m);
        var admin = await fx.AdminAsync(o);
        var id = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Main pump", "MP-1"));
        var d = await R4Assets.DetailAsync(admin, id);
        Assert.Equal(500m, (decimal)d["downtimeRate"]!["effectiveRate"]!);
        Assert.Equal("class", (string)d["downtimeRate"]!["effectiveSource"]!);

        var neg = await admin.PostAsync($"/api/v1/assets/{id}/downtime-rate", new { ratePerHour = -5m });
        Assert.NotNull((await R4Assets.ProblemAsync(neg, (HttpStatusCode)422))["errors"]!["ratePerHour"]);

        var set = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{id}/downtime-rate", new { ratePerHour = 750m, note = "Line 1 bottleneck" }));
        Assert.Equal(750m, (decimal)set["downtimeRate"]!["effectiveRate"]!);
        Assert.Equal("asset", (string)set["downtimeRate"]!["effectiveSource"]!);
        Assert.Equal(500m, (decimal)set["downtimeRate"]!["classRate"]!);

        // an earlier rate (back-dated test setup) stays as it was when the rate changes today: no retroactive rewrite
        await fx.SuperExecAsync("UPDATE app.downtime_cost_rate SET effective_from = effective_from - 30, row_version = row_version + 1 WHERE asset_id = @id", ("id", id));
        var changed = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{id}/downtime-rate", new { ratePerHour = 800m }));
        var history = changed["downtimeRate"]!["history"]!.AsArray();
        Assert.Equal(2, history.Count);
        Assert.Equal(750m, (decimal)history[1]!["ratePerHour"]!);
        Assert.NotNull(history[1]!["effectiveTo"]);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.downtime_rate_set' AND entity_id = @id AND (old_value->>'rate_per_hour')::numeric = 750 AND (new_value->>'rate_per_hour')::numeric = 800", ("id", id)));
    }

    [Fact] // AST-26 S2, S3, S4 + AST-11 S4: a restricted asset is read only to roles not named (403, nothing changes, denial logged); a named role edits and is audited
    public async Task AST26_GivenRestrictedAsset_WhenPlannerAndNamedRoleEdit_ThenPlannerRefusedAndNamedRoleSucceeds()
    {
        var o = await R2.OrgAsync(fx, "ast-restrict");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var id = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Fire pump", "FIRE-1", safety: true));
        var adminRole = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Administrator);
        var restriction = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/asset-restrictions",
            new { appliesTo = "asset", targetId = id, roleIds = new[] { adminRole }, reason = "Life-safety system" }));
        Assert.True((bool)restriction["active"]!);

        var email = "planner@qa-ast-restrict.test";
        var plannerId = await fx.CreateUserAsync(o.Org.OrgId, "Pat Planner", email, BaselineRoles.Planner);
        var planner = await fx.SessionAsync(o.Org.Code, email);
        var view = await R4Assets.DetailAsync(planner, id); // S2: data stays visible
        Assert.False((bool)view["permissions"]!["canEdit"]!);
        Assert.Contains("Administrator", (string)view["permissions"]!["readOnlyReason"]!);

        var put = await planner.PutAsync($"/api/v1/assets/{id}", AssetRecordTests.Update(view, safety: false));
        Assert.Contains("restricted to named roles", (string)(await R4Assets.ProblemAsync(put, HttpStatusCode.Forbidden))["detail"]!);
        var status = await planner.PostAsync($"/api/v1/assets/{id}/status", new { status = "standby", rowVersion = (int)view["rowVersion"]! });
        await R4Assets.ProblemAsync(status, HttpStatusCode.Forbidden);
        Assert.True((bool)(await R4Assets.DetailAsync(admin, id))["safetyCritical"]!);
        Assert.True(await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied' AND actor_id = @u", ("u", plannerId)) >= 2);

        var adminView = await R4Assets.DetailAsync(admin, id);
        var edited = await R2.OkJsonAsync(await admin.PutAsync($"/api/v1/assets/{id}", AssetRecordTests.Update(adminView, name: "Fire pump north")));
        Assert.Equal("Fire pump north", (string)edited["name"]!);

        // restriction on a class covers its assets; deactivating restores editing; both audited
        var deact = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/asset-restrictions/{restriction["id"]}/deactivate", new { reason = "Review done", rowVersion = (int)restriction["rowVersion"]! }));
        Assert.False((bool)deact["active"]!);
        var classRestriction = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/asset-restrictions",
            new { appliesTo = "asset_class", targetId = s.PumpClass, roleIds = new[] { adminRole }, reason = "Pumps are controlled" }));
        Assert.False((bool)(await R4Assets.DetailAsync(planner, id))["permissions"]!["canEdit"]!);
        Assert.Equal(3L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE entity_type = 'asset_edit_restriction'"));
        // the planner cannot manage restrictions (assets.administer)
        await R4Assets.ProblemAsync(await planner.PostAsync($"/api/v1/asset-restrictions/{classRestriction["id"]}/deactivate", new { reason = "no", rowVersion = 1 }), HttpStatusCode.Forbidden);
    }
}
