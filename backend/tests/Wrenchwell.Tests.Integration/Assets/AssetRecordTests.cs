using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Assets;

/// <summary>Asset identity, equipment tree, warnings, catch-all and quick create, commercial values (AST-02, 05, 06, 07, 11, 18; PLT-09 AC6). Round R4Assets.</summary>
public sealed class AssetRecordTests(TestDatabase fx)
{
    private static string[] Codes(JsonObject warnings) => warnings["warnings"]!.AsArray().Select(w => (string)w!["code"]!).ToArray();

    [Fact] // AST-02 S1, S2: an asset with a location and no parent is a top-level asset listed under its location; no location is refused at the field
    public async Task AST02_S1_S2_GivenAdministrator_WhenSavingWithAndWithoutLocation_ThenTopLevelCreatedAndMissingLocationRefused()
    {
        var o = await R2.OrgAsync(fx, "ast-tree");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var id = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Feed pump 1", "P-201"));
        var detail = await R4Assets.DetailAsync(admin, id);
        Assert.Null(detail["parent"]);
        Assert.StartsWith("AST-", (string)detail["shortCode"]!);
        var list = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets?locationId={s.Room1}&includeBelow=false"));
        Assert.Contains(list["items"]!.AsArray(), i => (string)i!["id"]! == id.ToString());
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.created' AND entity_id = @id", ("id", id)));

        var before = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset");
        var noLoc = await admin.PostAsync("/api/v1/assets", new
        {
            name = "No place", classId = s.PumpClass, locationId = (Guid?)null, tag = "P-202", safetyCritical = false, catchAll = false, quickCreate = false,
        });
        var problem = await R4Assets.ProblemAsync(noLoc, (HttpStatusCode)422);
        Assert.Equal("Location is required.", (string)problem["errors"]!["locationId"]![0]!);
        Assert.Equal(before, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset"));
    }

    [Fact] // AST-02 S3: a parent in another location warns; after acknowledging the save succeeds and the warning is recorded
    public async Task AST02_S3_GivenParentInRoom1_WhenComponentSavedInRoom2_ThenWarnedAcknowledgedAndRecorded()
    {
        var o = await R2.OrgAsync(fx, "ast-tree");
        var s = await fx.StructureAsync(o, " b");
        var admin = await fx.AdminAsync(o);
        var pump = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Skid pump", "P-301"));
        var body = R4Assets.NewAsset(s.MotorClass, s.Room2, "Skid motor", "M-301", parent: pump);
        var check = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/assets/check", body));
        Assert.Contains("parent_other_location", Codes(check));
        var refused = await R4Assets.ProblemAsync(await admin.PostAsync("/api/v1/assets", body), (HttpStatusCode)422);
        Assert.NotNull(refused["errors"]!["acknowledgedWarnings"]);

        var id = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, s.Room2, "Skid motor", "M-301", parent: pump, ack: ["parent_other_location"]));
        Assert.Equal(pump.ToString(), (string)(await R4Assets.DetailAsync(admin, id))["parent"]!["id"]!);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.created' AND entity_id = @id AND new_value::text LIKE '%parent_other_location%'", ("id", id)));
        Assert.Equal(2L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_closure WHERE descendant_id = @id", ("id", id)));
    }

    [Fact] // AST-02 S4: B under A; setting A's parent to B is refused as a cycle and neither changes
    public async Task AST02_S4_GivenAParentOfB_WhenBSetAsParentOfA_ThenCycleRefusedAndNothingChanges()
    {
        var o = await R2.OrgAsync(fx, "ast-tree");
        var s = await fx.StructureAsync(o, " c");
        var admin = await fx.AdminAsync(o);
        var a = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "System A", "SYS-A"));
        var b = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, s.Room1, "Equipment B", "EQ-B", parent: a));
        var c = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.MotorClass, s.Room1, "Component C", "CMP-C", parent: b));
        var detailA = await R4Assets.DetailAsync(admin, a);
        var res = await admin.PutAsync($"/api/v1/assets/{a}", Update(detailA, parent: c));
        var p = await R4Assets.ProblemAsync(res, (HttpStatusCode)422);
        Assert.Contains("cycle", (string)p["errors"]!["parentAssetId"]![0]!);
        Assert.Null((await R4Assets.DetailAsync(admin, a))["parent"]);
        Assert.Equal(a.ToString(), (string)(await R4Assets.DetailAsync(admin, b))["parent"]!["id"]!);

        // re-parent under lock: C moves directly under A; closure follows in the same transaction
        var detailC = await R4Assets.DetailAsync(admin, c);
        await R2.OkJsonAsync(await admin.PutAsync($"/api/v1/assets/{c}", Update(detailC, parent: a)));
        Assert.Equal("1", (await fx.AsAppAsync(o.Org.OrgId, cn => Sql.RowsAsync(cn, "SELECT depth FROM app.asset_closure WHERE ancestor_id = @a AND descendant_id = @c", ("a", a), ("c", c))))[0]);
        Assert.Empty(await fx.AsAppAsync(o.Org.OrgId, cn => Sql.RowsAsync(cn, "SELECT 1 FROM app.asset_closure WHERE ancestor_id = @b AND descendant_id = @c", ("b", b), ("c", c))));
    }

    // AST-04 S2: searching the old tag returns the asset under its current tag
    [Fact] // AST-05 S1, S4 + short code immutable (DB trigger WW003): the tag changes, system id and short code never do; the old tag stays searchable
    public async Task AST05_S1_S4_GivenTagP101_WhenChangedToP102_ThenIdentityKeptHistoryAuditedAndOldTagFindsIt()
    {
        var o = await R2.OrgAsync(fx, "ast-ident");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var id = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Transfer pump", "P-101"));
        var before = await R4Assets.DetailAsync(admin, id);
        var after = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{id}/tag", new { tag = "P-102", reason = "Relabelled", rowVersion = (int)before["rowVersion"]! }));
        Assert.Equal((string)before["shortCode"]!, (string)after["shortCode"]!);
        Assert.Equal(id.ToString(), (string)after["id"]!);
        Assert.Equal("P-102", (string)after["tag"]!);
        Assert.Equal(["P-102", "P-101"], after["tagHistory"]!.AsArray().Select(h => (string)h!["tag"]!).ToArray());
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.tag_changed' AND entity_id = @id AND old_value->>'tag' = 'P-101' AND new_value->>'tag' = 'P-102'", ("id", id)));

        var found = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/assets?search=P-101"));
        var row = found["items"]!.AsArray().Single(i => (string)i!["id"]! == id.ToString())!;
        Assert.Equal("P-102", (string)row["tag"]!);
        Assert.Equal("P-101", (string?)row["matchedOldTag"]);

        // the short code is immutable in the database itself (tg_immutable, WW003)
        var ex = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "UPDATE app.asset SET short_code = 'AST-999999', row_version = row_version + 1 WHERE id = @id", ("id", id)));
        Assert.Equal("WW003", ex.SqlState);
        // and a tag change without a reason is refused
        var noReason = await admin.PostAsync($"/api/v1/assets/{id}/tag", new { tag = "P-103", reason = " ", rowVersion = (int)after["rowVersion"]! });
        Assert.NotNull((await R4Assets.ProblemAsync(noReason, (HttpStatusCode)422))["errors"]!["reason"]);
    }

    [Fact] // AST-05 S2, S3; PLT-09 AC6: 'p-101 ' duplicates a live P-101; another organization may use it; a retired holder frees it
    public async Task AST05_S2_S3_PLT09_AC6_GivenLiveTag_WhenDuplicateSaved_ThenRefused_OtherOrgAllowed_AndReusableAfterRetire()
    {
        var a = await R2.OrgAsync(fx, "ast-tag-a");
        var b = await R2.OrgAsync(fx, "ast-tag-b");
        var sa = await fx.StructureAsync(a);
        var sb = await fx.StructureAsync(b);
        var adminA = await fx.AdminAsync(a);
        var adminB = await fx.AdminAsync(b);
        var first = await R4Assets.CreateAssetAsync(adminA, R4Assets.NewAsset(sa.PumpClass, sa.Room1, "Pump one", "P-100"));

        var dup = await R4Assets.ProblemAsync(await adminA.PostAsync("/api/v1/assets", R4Assets.NewAsset(sa.PumpClass, sa.Room2, "Pump two", " p-100  ")), (HttpStatusCode)422);
        Assert.Contains("already used", (string)dup["errors"]!["tag"]![0]!);

        // PLT-09 AC6: composite uniqueness is per organization
        await R4Assets.CreateAssetAsync(adminB, R4Assets.NewAsset(sb.PumpClass, sb.Room1, "Pump in B", "P-100"));

        // the database refuses a live duplicate even past the service (uq_asset_tag_live)
        var second = await R4Assets.CreateAssetAsync(adminA, R4Assets.NewAsset(sa.PumpClass, sa.Room2, "Pump three", "P-300"));
        var pg = await fx.AsAppAsync(a.Org.OrgId, c => Sql.RaisesAsync(c,
            "UPDATE app.asset SET tag = 'p-100', row_version = row_version + 1 WHERE id = @id", ("id", second)));
        Assert.Equal("23505", pg.SqlState);

        var reason = await fx.ListValueAsync(a.Org.OrgId, "Retirement reason", "replaced");
        await R2.OkJsonAsync(await adminA.PostAsync($"/api/v1/assets/{first}/retire", new { reasonValueId = reason, rowVersion = await R4Assets.RowVersionAsync(adminA, first) }));
        var reuse = await R4Assets.CreateAssetAsync(adminA, R4Assets.NewAsset(sa.PumpClass, sa.Room2, "Pump two", "P-100"));
        Assert.Equal("P-100", (string)(await R4Assets.DetailAsync(adminA, reuse))["tag"]!);
        Assert.Equal(1L, await fx.CountAsync(a.Org.OrgId, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'tag_reuse' AND subject_id = @id", ("id", reuse)));

        // AST-16 S5: reactivating the old holder re-checks the tag and asks for a new one
        var re = await adminA.PostAsync($"/api/v1/assets/{first}/reactivate", new { reason = "Back in use", newTag = (string?)null, rowVersion = await R4Assets.RowVersionAsync(adminA, first) });
        Assert.Contains("now used", (string)(await R4Assets.ProblemAsync(re, (HttpStatusCode)422))["errors"]!["newTag"]![0]!);
        var ok = await R2.OkJsonAsync(await adminA.PostAsync($"/api/v1/assets/{first}/reactivate", new { reason = "Back in use", newTag = "P-100-B", rowVersion = await R4Assets.RowVersionAsync(adminA, first) }));
        Assert.Equal("in_service", (string)ok["status"]!);
        Assert.Equal("P-100-B", (string)ok["tag"]!);
    }

    [Fact] // AST-05 S5, AST-06 S2, S3, S1: duplicate serial and similar name warn and become data-quality items; same name elsewhere is quiet; naming convention warns
    public async Task AST05_S5_AST06_GivenDuplicates_WhenSaving_ThenWarnAcknowledgeAndRecordDataQuality()
    {
        var o = await R2.OrgAsync(fx, "ast-warn");
        var s = await fx.StructureAsync(o);
        var conventionClass = await fx.ClassAsync(o.Org.OrgId, "Compressor", "CMP-{nnn}");
        var admin = await fx.AdminAsync(o);
        await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Feed Pump 1", "FP-1", serial: "SN-9", manufacturer: "Acme"));

        var serialCheck = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/assets/check", R4Assets.NewAsset(s.PumpClass, s.Room2, "Other pump", "OP-1", serial: "sn-9 ")));
        Assert.Equal(["duplicate_serial"], Codes(serialCheck));
        var dupSerial = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room2, "Other pump", "OP-1", serial: "sn-9 ", ack: ["duplicate_serial"]));

        var nameCheck = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/assets/check", R4Assets.NewAsset(s.PumpClass, s.Room1, "feed pump 1", "FP-2")));
        Assert.Equal(["similar_name"], Codes(nameCheck));
        var similar = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "feed pump 1", "FP-2", ack: ["similar_name"]));

        // AST-06 S3: the same name in a different location raises nothing
        var elsewhere = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/assets/check", R4Assets.NewAsset(s.PumpClass, s.Room2, "Feed Pump 1", "FP-3")));
        Assert.Empty(Codes(elsewhere));

        // AST-06 S1: the class naming convention is checked on save (warning, not a block)
        var conv = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/assets/check", R4Assets.NewAsset(conventionClass, s.Room1, "Air compressor", "AC-1")));
        Assert.Equal(["naming_convention"], Codes(conv));
        Assert.Empty(Codes(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/assets/check", R4Assets.NewAsset(conventionClass, s.Room1, "CMP-042", "AC-2")))));

        var dq = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/data-quality?status=open"));
        var items = dq["items"]!.AsArray().Select(i => ((string)i!["kind"]!, (string)i["subjectId"]!)).ToList();
        Assert.Contains(("duplicate_serial", dupSerial.ToString()), items);
        Assert.Contains(("similar_name", similar.ToString()), items);
    }

    [Fact] // AST-07 S1, S2, S4: catch-all only by an administrator (403 and logged otherwise); a technician's create is a quick create flagged needs completion
    public async Task AST07_GivenRoles_WhenCreatingCatchAllAndQuickCreate_ThenAdminOnlyAndTechnicianFlagged()
    {
        var o = await R2.OrgAsync(fx, "ast-catchall");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var catchAll = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Misc equipment", "MISC-1", catchAll: true));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'catch_all_asset' AND subject_id = @id", ("id", catchAll)));
        Assert.True((bool)(await R4Assets.DetailAsync(admin, catchAll))["isCatchAll"]!);

        var plannerEmail = "planner@qa-ast-catchall.test";
        var plannerId = await fx.CreateUserAsync(o.Org.OrgId, "Pat Planner", plannerEmail, BaselineRoles.Planner);
        var planner = await fx.SessionAsync(o.Org.Code, plannerEmail);
        var before = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset");
        var denied = await R4Assets.ProblemAsync(await planner.PostAsync("/api/v1/assets", R4Assets.NewAsset(s.PumpClass, s.Room1, "Misc 2", "MISC-2", catchAll: true)), HttpStatusCode.Forbidden);
        Assert.Contains("administrator", (string)denied["detail"]!);
        Assert.Equal(before, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset"));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied' AND actor_id = @u", ("u", plannerId)));

        // AST-07 S4: the technician (assets.create without edit) creates; it is saved flagged needs completion, not as a catch-all
        var tech = await fx.TechAsync(o);
        var quick = await R4Assets.CreateAssetAsync(tech, new { name = "Leaking valve", classId = s.PumpClass, locationId = s.Room2, quickCreate = true, safetyCritical = false, catchAll = false });
        var q = await R4Assets.DetailAsync(admin, quick);
        Assert.True((bool)q["needsCompletion"]!);
        Assert.False((bool)q["isCatchAll"]!);
        Assert.Equal((string)q["shortCode"]!, (string)q["tag"]!); // the tag defaults to the permanent short code
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'missing_field' AND subject_id = @id AND status = 'open'", ("id", quick)));

        // completing the record clears the flag and resolves the missing-fields item
        var done = await R2.OkJsonAsync(await admin.PutAsync($"/api/v1/assets/{quick}", Update(q, markComplete: true, manufacturer: "Valveco")));
        Assert.False((bool)done["needsCompletion"]!);
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'missing_field' AND subject_id = @id AND status = 'open'", ("id", quick)));
    }

    [Fact] // AST-11 S1, S2, S3 + AST-18 S1, S2, S3: safety flag independent of criticality and audited; commercial values saved and audited; negative cost refused; purchase after install recorded
    public async Task AST11_AST18_GivenAsset_WhenFlagAndCommercialValuesChange_ThenIndependentAuditedAndValidated()
    {
        var o = await R2.OrgAsync(fx, "ast-flags");
        var s = await fx.StructureAsync(o);
        var critC = await fx.CriticalityAsync(o.Org.OrgId, "C", 3, "Little effect; run to failure acceptable.");
        var admin = await fx.AdminAsync(o);
        var id = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Hoist", "H-1", criticality: critC));
        var other = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Fan", "F-1"));
        var d = await R4Assets.DetailAsync(admin, id);
        var set = await R2.OkJsonAsync(await admin.PutAsync($"/api/v1/assets/{id}", Update(d, safety: true)));
        Assert.True((bool)set["safetyCritical"]!);
        Assert.Equal(critC.ToString(), (string)set["criticalityLevelId"]!);
        Assert.Equal("C", (string)set["criticalityLabel"]!);

        var filtered = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/assets?safetyCritical=true"));
        Assert.Equal([id.ToString()], filtered["items"]!.AsArray().Select(i => (string)i!["id"]!).ToArray());
        Assert.DoesNotContain(other.ToString(), filtered["items"]!.AsArray().Select(i => (string)i!["id"]!));

        var cleared = await R2.OkJsonAsync(await admin.PutAsync($"/api/v1/assets/{id}", Update(set, safety: false)));
        Assert.False((bool)cleared["safetyCritical"]!);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.updated' AND entity_id = @id AND old_value->>'safety_critical' = 'true' AND new_value->>'safety_critical' = 'false'", ("id", id)));

        // AST-18 S3: a negative cost is refused at the field
        var neg = await admin.PutAsync($"/api/v1/assets/{id}", Update(cleared, purchaseCost: -1m));
        Assert.Contains("negative", (string)(await R4Assets.ProblemAsync(neg, (HttpStatusCode)422))["errors"]!["purchaseCost"]![0]!);

        // AST-18 S1, S2: values saved and audited; a purchase date after the install date warns and is recorded when kept
        var withDates = Update(cleared, purchaseCost: 4200m, install: new DateOnly(2026, 3, 1), purchase: new DateOnly(2026, 4, 1), supplier: "Acme Pumps Supply");
        var warn = await R4Assets.ProblemAsync(await admin.PutAsync($"/api/v1/assets/{id}", withDates), (HttpStatusCode)422);
        Assert.NotNull(warn["errors"]!["purchaseDate"]);
        var saved = await R2.OkJsonAsync(await admin.PutAsync($"/api/v1/assets/{id}",
            Update(cleared, purchaseCost: 4200m, install: new DateOnly(2026, 3, 1), purchase: new DateOnly(2026, 4, 1), supplier: "Acme Pumps Supply", ack: ["purchase_after_install"])));
        Assert.Equal(4200m, (decimal)saved["purchaseCost"]!);
        Assert.Equal("Acme Pumps Supply", (string)saved["supplierName"]!);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'date_order' AND subject_id = @id", ("id", id)));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.updated' AND entity_id = @id AND new_value->>'purchase_cost' = '4200'", ("id", id)));
    }

    [Fact] // PDM Decision 1: a client-supplied UUIDv7 makes the create idempotent: same payload replays (one row, one audit), different payload is 409
    public async Task Idempotency_GivenClientId_WhenReplayed_ThenSameResult_AndDifferentPayloadConflicts()
    {
        var o = await R2.OrgAsync(fx, "ast-idem");
        var s = await fx.StructureAsync(o);
        var admin = await fx.AdminAsync(o);
        var clientId = Ids.New();
        var body = R4Assets.NewAsset(s.PumpClass, s.Room1, "Offline pump", "OFF-1", id: clientId);
        var first = await admin.PostAsync("/api/v1/assets", body);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var replay = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/assets", body));
        Assert.True((bool)replay["replayed"]!);
        Assert.Equal(clientId.ToString(), (string)replay["id"]!);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset WHERE id = @id", ("id", clientId)));
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.created' AND entity_id = @id", ("id", clientId)));

        await R4Assets.ProblemAsync(await admin.PostAsync("/api/v1/assets", R4Assets.NewAsset(s.PumpClass, s.Room1, "Different pump", "OFF-1", id: clientId)), HttpStatusCode.Conflict);
        var v4 = await admin.PostAsync("/api/v1/assets", R4Assets.NewAsset(s.PumpClass, s.Room1, "Bad id", "OFF-2", id: Guid.NewGuid()));
        Assert.NotNull((await R4Assets.ProblemAsync(v4, (HttpStatusCode)422))["errors"]!["id"]);
    }

    [Fact] // PLT-11 AC5 + catalog rule: a closed location takes no new asset; a retired class cannot be chosen
    public async Task PLT11_AC5_GivenClosedLocationOrRetiredClass_WhenCreating_ThenRefusedAtTheField()
    {
        var o = await R2.OrgAsync(fx, "ast-closed");
        var s = await fx.StructureAsync(o);
        var closed = await fx.LocationAsync(o.Org.OrgId, o.Org.SiteId, "Closed store", status: "closed");
        var below = await fx.LocationAsync(o.Org.OrgId, closed, "Shelf under closed store");
        var retiredClass = await fx.ClassAsync(o.Org.OrgId, "Old kind", status: "retired");
        var admin = await fx.AdminAsync(o);
        var r1 = await R4Assets.ProblemAsync(await admin.PostAsync("/api/v1/assets", R4Assets.NewAsset(s.PumpClass, below, "Boxed pump", "BX-1")), (HttpStatusCode)422);
        Assert.Contains("closed", (string)r1["errors"]!["locationId"]![0]!);
        var r2 = await R4Assets.ProblemAsync(await admin.PostAsync("/api/v1/assets", R4Assets.NewAsset(retiredClass, s.Room1, "Old pump", "OLD-1")), (HttpStatusCode)422);
        Assert.Contains("retired", (string)r2["errors"]!["classId"]![0]!);
    }

    internal static object Update(JsonObject d, Guid? parent = null, bool? safety = null, bool markComplete = false, decimal? purchaseCost = null, DateOnly? install = null,
        DateOnly? purchase = null, string? supplier = null, string[]? ack = null, string? manufacturer = null, string? name = null) => new
    {
        name = name ?? (string)d["name"]!,
        classId = Guid.Parse((string)d["classId"]!),
        parentAssetId = parent ?? (d["parent"] is JsonObject p ? Guid.Parse((string)p["id"]!) : (Guid?)null),
        description = (string?)d["description"],
        manufacturer = manufacturer ?? (string?)d["manufacturer"],
        model = (string?)d["model"],
        serialNumber = (string?)d["serialNumber"],
        criticalityLevelId = d["criticalityLevelId"] is null ? (Guid?)null : Guid.Parse((string)d["criticalityLevelId"]!),
        safetyCritical = safety ?? (bool)d["safetyCritical"]!,
        installDate = install ?? (d["installDate"] is null ? (DateOnly?)null : DateOnly.Parse((string)d["installDate"]!, System.Globalization.CultureInfo.InvariantCulture)),
        purchaseDate = purchase ?? (d["purchaseDate"] is null ? (DateOnly?)null : DateOnly.Parse((string)d["purchaseDate"]!, System.Globalization.CultureInfo.InvariantCulture)),
        purchaseCost = purchaseCost ?? (decimal?)d["purchaseCost"],
        replacementValue = (decimal?)d["replacementValue"],
        supplierName = supplier ?? (string?)d["supplierName"],
        markComplete,
        acknowledgedWarnings = ack,
        rowVersion = (int)d["rowVersion"]!,
    };
}
