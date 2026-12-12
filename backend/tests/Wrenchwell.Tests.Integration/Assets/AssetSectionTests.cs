using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Assets;

/// <summary>Parts list (AST-20), cost of ownership (AST-23), class fields (AST-09 S2) and a retired asset's records (AST-16 S3). Round R5c.</summary>
public sealed class AssetSectionTests(TestDatabase fx)
{
    // ---------------------------------------------------------------- AST-20 parts list

    [Fact] // AST-20 S1, S2: a free-text line with a quantity is saved and listed; the part link is empty ("none yet"), never a broken reference; one audit event
    public async Task AST20_S1_S2_GivenAsset_WhenFreeTextLineAdded_ThenListedWithNoPartLink()
    {
        var o = await R2.OrgAsync(fx, "bom");
        var s = await fx.StructureAsync(o, " bom1");
        var admin = await fx.AdminAsync(o);
        var asset = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Feed pump", "BOM-1"));
        var line = await R3.CreatedJsonAsync(await admin.PostAsync($"/api/v1/assets/{asset}/bom", new { partDescription = "Mechanical seal 40 mm", quantity = 1.5m, note = "Spare" }));
        Assert.Null(line["partId"]);
        var view = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets/{asset}/bom"));
        var item = view["items"]!.AsArray().Single()!;
        Assert.Equal("Mechanical seal 40 mm", (string)item["partDescription"]!);
        Assert.Equal(1.5m, (decimal)item["quantity"]!);
        Assert.Null(item["partId"]);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.bom_line_added' AND entity_id = @id", ("id", R4.Id(line))));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_bom_line WHERE asset_id = @a AND part_id IS NOT NULL", ("a", asset)));
    }

    [Theory] // AST-20 S3 (negative): a quantity of 0 or less is refused with a field error and nothing is saved; a blank description too
    [InlineData(0)]
    [InlineData(-1)]
    public async Task AST20_S3_GivenAddPartLine_WhenQuantityZeroOrLess_ThenRefusedWithFieldError(int quantity)
    {
        var o = await R2.OrgAsync(fx, "bom");
        var s = await fx.StructureAsync(o, $" bom3{quantity}");
        var admin = await fx.AdminAsync(o);
        var asset = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Feed pump", $"BOM-3{quantity}"));
        var problem = await R5Records.ProblemAsync(await admin.PostAsync($"/api/v1/assets/{asset}/bom", new { partDescription = " ", quantity = (decimal)quantity }), (HttpStatusCode)422);
        Assert.Equal("Quantity must be greater than 0.", R5Records.FirstError(problem, "quantity"));
        Assert.Equal("Part description is required.", R5Records.FirstError(problem, "partDescription"));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_bom_line WHERE asset_id = @a", ("a", asset)));
        var tech = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PostAsync($"/api/v1/assets/{asset}/bom", new { partDescription = "Seal", quantity = 1m }));
    }

    // ---------------------------------------------------------------- AST-23 cost of ownership

    private async Task<(ApprovalOrg O, ApiClient Admin, Guid Asset)> CostAssetAsync(string tag)
    {
        var o = await R2.OrgAsync(fx, "cost");
        var s = await fx.StructureAsync(o, " " + tag);
        var admin = await fx.AdminAsync(o);
        var asset = await R4Assets.CreateAssetAsync(admin, new
        {
            name = "Cooling pump", classId = s.PumpClass, locationId = s.Room1, tag, safetyCritical = false, catchAll = false, quickCreate = false,
            purchaseCost = 4200m, replacementValue = 5100m,
        });

        // data setup: an asset rate from 2025-01-01 and three out-of-service intervals (one before any rate, one counted, one still open)
        await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Add(new DowntimeCostRate { OrgId = o.Org.OrgId, Id = Ids.New(), AppliesTo = "asset", AssetId = asset, RatePerHour = 120m, EffectiveFrom = new DateOnly(2025, 1, 1) });
            (string From, string To, string At)[] events =
            [
                ("in_service", "out_of_service", "2024-12-31T12:00:00Z"), ("out_of_service", "in_service", "2024-12-31T14:00:00Z"),
                ("in_service", "out_of_service", "2025-06-02T08:00:00Z"), ("out_of_service", "in_service", "2025-06-02T11:30:00Z"),
                ("in_service", "out_of_service", "2025-07-01T15:00:00Z"),
            ];
            foreach (var (from, to, at) in events)
            {
                db.Add(new AssetStatusEvent
                {
                    OrgId = o.Org.OrgId, Id = Ids.New(), AssetId = asset, FromStatus = from, ToStatus = to, ReasonText = "QA interval",
                    EffectiveAt = DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture), LocationIdAtTime = s.Room1,
                });
            }

            await db.SaveChangesAsync();
            return 0;
        });
        return (o, admin, asset);
    }

    [Fact] // AST-23 S1, S3: purchase cost, replacement value and the customer's rate; downtime cost is computed exactly as its displayed definition; the total sums the included lines
    public async Task AST23_S1_S3_GivenAssetValuesAndDowntime_WhenCostTabOpened_ThenValuesShownAndTotalMatchesDefinition()
    {
        var (_, admin, asset) = await CostAssetAsync("COST-1");
        var cost = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets/{asset}/cost"));
        JsonNode Line(string code) => cost["lines"]!.AsArray().Single(l => (string)l!["code"]! == code)!;
        Assert.Equal("USD", (string)cost["currency"]!);
        Assert.Equal(4200m, (decimal)Line("purchase_cost")["amount"]!);
        Assert.Equal(5100m, (decimal)Line("replacement_value")["amount"]!);
        Assert.False((bool)Line("replacement_value")["inTotal"]!);

        // 2024-12-31: no rate in force (listed, not counted); 2025-06-02: 3.5 h x 120 = 420.00; 2025-07-01: still open (listed, not counted)
        var downtime = cost["downtime"]!.AsArray();
        Assert.Equal(3, downtime.Count);
        Assert.Single(downtime, d => d!["cost"] is null && (string)d["notCountedReason"]! == "No downtime cost rate was in force on the day it started.");
        Assert.Single(downtime, d => d!["cost"] is null && ((string)d["notCountedReason"]!).StartsWith("Still out of service", StringComparison.Ordinal));
        var counted = downtime.Single(d => d!["cost"] is not null)!;
        Assert.Equal(3.5m, (decimal)counted["hours"]!);
        Assert.Equal(120m, (decimal)counted["ratePerHour"]!);
        Assert.Equal("asset", (string)counted["rateSource"]!);
        Assert.Equal(420m, (decimal)Line("downtime_cost")["amount"]!);
        Assert.Equal(CostOfOwnershipCalculator.DowntimeDefinition, (string)Line("downtime_cost")["definition"]!);

        // the total is exactly the sum of the lines marked as included, as the displayed definition states
        var included = cost["lines"]!.AsArray().Where(l => (bool)l!["inTotal"]! && l["amount"] is not null).Sum(l => (decimal)l!["amount"]!);
        Assert.Equal(4620m, (decimal)cost["knownTotal"]!);
        Assert.Equal(included, (decimal)cost["knownTotal"]!);
        Assert.Equal(CostOfOwnershipCalculator.TotalDefinition, (string)cost["knownTotalDefinition"]!);
    }

    [Fact] // AST-23 S2 (edge): with no work orders the work-order cost lines are marked "provided with work orders", never 0, and are not in the total
    public async Task AST23_S2_GivenNoWorkOrders_WhenCostViewed_ThenWorkOrderLinesMarkedNotZero()
    {
        var (_, admin, asset) = await CostAssetAsync("COST-2");
        var cost = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets/{asset}/cost"));
        var wo = cost["lines"]!.AsArray().Where(l => ((string)l!["code"]!).StartsWith("work_order_", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, wo.Count);
        Assert.All(wo, l =>
        {
            Assert.Equal("provided_with_work_orders", (string)l!["state"]!);
            Assert.Null(l["amount"]);
            Assert.False((bool)l["inTotal"]!);
        });
    }

    [Fact] // AST-18 S4: the asset's commercial values and its cost view carry no depreciation or accounting field or calculation; the asset table has no such column
    public async Task AST18_S4_GivenAssetWithCommercialValues_WhenDetailAndCostRead_ThenNoDepreciationOrAccountingField()
    {
        var (o, admin, asset) = await CostAssetAsync("COST-5");
        var detail = await R4Assets.DetailAsync(admin, asset);
        var cost = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets/{asset}/cost"));

        // control: the commercial values are present, so an absent field is not an empty or failed response
        Assert.Equal(4200m, (decimal)detail["purchaseCost"]!);
        Assert.Equal(5100m, (decimal)detail["replacementValue"]!);
        Assert.Contains(cost["lines"]!.AsArray(), l => (string)l!["code"]! == "purchase_cost");

        string[] forbidden = ["depreciat", "bookvalue", "netbook", "salvage", "residual", "amortis", "amortiz", "ledger", "glaccount", "accounting", "writedown", "writeoff"];
        static string Flat(string s) => s.Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        var names = new List<string>();
        void Walk(JsonNode? n)
        {
            if (n is JsonObject obj)
            {
                foreach (var (key, value) in obj)
                {
                    names.Add(key);
                    Walk(value);
                }
            }
            else if (n is JsonArray arr)
            {
                foreach (var item in arr) Walk(item);
            }
        }

        Walk(detail);
        Walk(cost);
        Assert.Contains("purchaseCost", names); // control: the walk sees the property names
        Assert.DoesNotContain(names, n => forbidden.Any(f => Flat(n).Contains(f, StringComparison.OrdinalIgnoreCase)));
        // no cost line is a depreciation or accounting calculation
        Assert.DoesNotContain(cost["lines"]!.AsArray(), l => forbidden.Any(f => Flat((string)l!["code"]!).Contains(f, StringComparison.OrdinalIgnoreCase)));

        // and the asset table stores none (control: purchase_cost is seen through the same catalog query)
        const string columns = "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'asset' AND column_name ";
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, columns + "= 'purchase_cost'"));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, columns + "~ '(depreciat|book_value|salvage|residual|amorti|ledger|gl_account|accounting|write_down|write_off)'"));
    }

    [Fact] // AST-23 S4 (negative): a user without the asset's site is refused and no cost data is returned
    public async Task AST23_S4_GivenUserWithoutAssetsSite_WhenCostRequested_ThenRefusedAndNoData()
    {
        var (o, _, asset) = await CostAssetAsync("COST-4");
        var site2 = await fx.CreateSiteAsync(o.Org.OrgId, "Cost Depot", "CD4");
        await fx.PlannerAsync(o, "planner-cost@qa-cost.test", [site2]);
        var planner = await fx.SessionAsync(o.Org.Code, "planner-cost@qa-cost.test");
        var res = await planner.GetAsync($"/api/v1/assets/{asset}/cost");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.DoesNotContain("4200", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- AST-09 S2 class fields

    private sealed record ClassFieldsSetup(ApprovalOrg O, ApiClient Admin, R4Assets.Structure S, Guid Impeller, Guid Seal, Guid Commissioned, Guid Coolant);

    private async Task<ClassFieldsSetup> ClassFieldsAsync(string suffix)
    {
        var o = await R2.OrgAsync(fx, "cls-fields");
        var s = await fx.StructureAsync(o, " " + suffix);
        var org = o.Org.OrgId;
        var impeller = await fx.ClassFieldAsync(org, s.PumpClass, "Impeller size " + suffix, "number", "250");
        var seal = await fx.ClassFieldAsync(org, s.PumpClass, "Seal type " + suffix, "choice", "\"mechanical\"", choicesJson: "[\"mechanical\",\"packing\"]");
        var commissioned = await fx.ClassFieldAsync(org, s.PumpClass, "Commissioned " + suffix, "date", null, required: true);
        var coolant = await fx.ClassFieldAsync(org, s.PumpClass, "Coolant " + suffix, "text");
        return new ClassFieldsSetup(o, await fx.AdminAsync(o), s, impeller, seal, commissioned, coolant);
    }

    private static JsonObject AssetWithFields(R4Assets.Structure s, string tag, params (Guid Id, string? Value)[] fields)
    {
        var body = JsonSerializerNode(R4Assets.NewAsset(s.PumpClass, s.Room1, "Pump " + tag, tag));
        body["customFields"] = new JsonArray(fields.Select(f => (JsonNode)new JsonObject { ["definitionId"] = f.Id, ["value"] = f.Value }).ToArray());
        return body;
    }

    private static JsonObject JsonSerializerNode(object o) => (System.Text.Json.JsonSerializer.SerializeToNode(o, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)) as JsonObject)!;

    [Fact] // AST-09 S2: a class's default fields are offered pre-filled; on save the edited value is kept, an untouched default is applied, and values are stored on the asset
    public async Task AST09_S2_GivenClassWithDefaultFields_WhenAssetAdded_ThenDefaultsPrefilledEditableAndStored()
    {
        var c = await ClassFieldsAsync("a");
        var defs = await R2.OkArrayAsync(await c.Admin.GetAsync($"/api/v1/assets/class-fields?classId={c.S.PumpClass}"));
        JsonNode Def(Guid id) => defs.Single(d => (string)d!["definitionId"]! == id.ToString())!;
        Assert.Equal("250", (string)Def(c.Impeller)["defaultValue"]!);
        Assert.Equal("mechanical", (string)Def(c.Seal)["defaultValue"]!);
        Assert.Equal(["mechanical", "packing"], Def(c.Seal)["choices"]!.AsArray().Select(x => (string)x!).ToArray());
        Assert.True((bool)Def(c.Commissioned)["required"]!);

        var asset = await R4Assets.CreateAssetAsync(c.Admin, AssetWithFields(c.S, "CF-1", (c.Impeller, "300"), (c.Commissioned, "2026-01-15")));
        var fields = await R2.OkJsonAsync(await c.Admin.GetAsync($"/api/v1/assets/{asset}/custom-fields"));
        string? Value(Guid id) => (string?)fields["fields"]!.AsArray().Single(f => (string)f!["definitionId"]! == id.ToString())!["value"];
        Assert.Equal("300", Value(c.Impeller)); // edited, kept
        Assert.Equal("mechanical", Value(c.Seal)); // default applied once
        Assert.Equal("2026-01-15", Value(c.Commissioned));
        Assert.Null(Value(c.Coolant));
        Assert.Equal(3L, await fx.CountAsync(c.O.Org.OrgId, "SELECT count(*) FROM app.custom_field_value WHERE record_type = 'asset' AND record_id = @a", ("a", asset)));
        Assert.Equal(1L, await fx.CountAsync(c.O.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.created' AND entity_id = @a AND new_value::text LIKE '%custom_fields%300%'", ("a", asset)));
    }

    [Fact] // AST-09 S2 (negative): a required class field missing on a full create, or a value of the wrong kind, is refused at the field and nothing is created
    public async Task AST09_S2_GivenRequiredOrTypedClassFields_WhenMissingOrInvalidOnFullCreate_ThenRefusedAtField()
    {
        var c = await ClassFieldsAsync("b");
        var before = await fx.CountAsync(c.O.Org.OrgId, "SELECT count(*) FROM app.asset");
        var problem = await R5Records.ProblemAsync(await c.Admin.PostAsync("/api/v1/assets", AssetWithFields(c.S, "CF-2", (c.Impeller, "big"), (c.Seal, "rope"))), (HttpStatusCode)422);
        Assert.StartsWith("Commissioned b is required for class", R5Records.FirstError(problem, $"customFields.{c.Commissioned}"));
        Assert.Equal("Impeller size b: enter a number, for example 12.5.", R5Records.FirstError(problem, $"customFields.{c.Impeller}"));
        Assert.Equal("Seal type b: choose one of the listed values.", R5Records.FirstError(problem, $"customFields.{c.Seal}"));
        Assert.Equal(before, await fx.CountAsync(c.O.Org.OrgId, "SELECT count(*) FROM app.asset"));
    }

    [Fact] // AST-09 S2 with AST-07: a quick create does not enforce required class fields; the asset is flagged needs completion and defaults still apply
    public async Task AST09_S2_GivenQuickCreate_WhenRequiredClassFieldMissing_ThenCreatedNeedingCompletion()
    {
        var c = await ClassFieldsAsync("c");
        var tech = await fx.TechAsync(c.O);
        var quick = await R4Assets.CreateAssetAsync(tech, R4Assets.NewAsset(c.S.PumpClass, c.S.Room1, "Quick pump", "CF-3", quick: true));
        Assert.True((bool)(await R4Assets.DetailAsync(c.Admin, quick))["needsCompletion"]!);
        Assert.Equal(2L, await fx.CountAsync(c.O.Org.OrgId, "SELECT count(*) FROM app.custom_field_value WHERE record_id = @a", ("a", quick)));
    }

    [Fact] // AST-09 S2: class fields are shown and editable on asset detail; a change writes one audit event; a required field cannot be blanked
    public async Task AST09_S2_GivenAssetDetail_WhenClassFieldsEdited_ThenSavedAuditedAndRequiredEnforced()
    {
        var c = await ClassFieldsAsync("d");
        var asset = await R4Assets.CreateAssetAsync(c.Admin, AssetWithFields(c.S, "CF-4", (c.Commissioned, "2026-02-01")));
        var saved = await R2.OkJsonAsync(await c.Admin.PutAsync($"/api/v1/assets/{asset}/custom-fields", new
        {
            fields = new[] { new { definitionId = c.Coolant, value = "Glycol 30%" }, new { definitionId = c.Impeller, value = "275.5" } },
        }));
        Assert.Equal("Glycol 30%", (string)saved["fields"]!.AsArray().Single(f => (string)f!["definitionId"]! == c.Coolant.ToString())!["value"]!);
        Assert.Equal("275.5", (string)saved["fields"]!.AsArray().Single(f => (string)f!["definitionId"]! == c.Impeller.ToString())!["value"]!);
        Assert.Equal(1L, await fx.CountAsync(c.O.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.class_fields_changed' AND entity_id = @a", ("a", asset)));

        // saving the same values again changes nothing and writes nothing
        await R2.OkJsonAsync(await c.Admin.PutAsync($"/api/v1/assets/{asset}/custom-fields", new { fields = new[] { new { definitionId = c.Impeller, value = "275.500" } } }));
        Assert.Equal(1L, await fx.CountAsync(c.O.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.class_fields_changed' AND entity_id = @a", ("a", asset)));

        var problem = await R5Records.ProblemAsync(await c.Admin.PutAsync($"/api/v1/assets/{asset}/custom-fields",
            new { fields = new[] { new { definitionId = c.Commissioned, value = "" } } }), (HttpStatusCode)422);
        Assert.Equal("Commissioned d is required.", R5Records.FirstError(problem, $"customFields.{c.Commissioned}"));
        var tech = await fx.TechAsync(c.O);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PutAsync($"/api/v1/assets/{asset}/custom-fields", new { fields = new[] { new { definitionId = c.Coolant, value = "x" } } }));
    }

    // ---------------------------------------------------------------- AST-16 S3 retired asset records

    [Fact] // AST-16 S3: a retired asset's documents, revisions, warranties and history stay readable; the export includes its documents list; documents follow the asset's retention stamp
    public async Task AST16_S3_GivenRetiredAssetWithHistoryAndDocuments_WhenOpenedAndExported_ThenEverythingReadableAndExportable()
    {
        var o = await R2.OrgAsync(fx, "retired-records");
        var s = await fx.StructureAsync(o, " ret");
        var admin = await fx.AdminAsync(o);
        await fx.ApproveRetentionAsync(o, "document", 7, "year");
        var asset = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Old pump", "RET-1"));
        var doc = await R5Records.AddDocumentAsync(admin, asset, await fx.CategoryAsync(o.Org.OrgId), "Old pump manual", "old rev 1");
        var docId = R4.Id(doc);
        await R5Records.ReviseAsync(admin, docId, (int)doc["rowVersion"]!, "old rev 2");
        await R3.CreatedJsonAsync(await admin.PostAsync($"/api/v1/assets/{asset}/warranties", R5Records.NewWarranty("Old Co", new DateOnly(2024, 1, 1), new DateOnly(2026, 1, 1))));
        var reason = await fx.ListValueAsync(o.Org.OrgId, "Retirement reason", "replaced");
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/assets/{asset}/retire", new { reasonValueId = reason, rowVersion = await R4Assets.RowVersionAsync(admin, asset) }));

        Assert.Equal("retired", (string)(await R4Assets.DetailAsync(admin, asset))["status"]!);
        var docs = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets/{asset}/documents"));
        Assert.Equal(2, docs["items"]![0]!["revisions"]!.AsArray().Count);
        Assert.False((bool)docs["permissions"]!["canAdd"]!);
        Assert.Equal(R5Records.Pdf("old rev 1"), await (await admin.GetAsync($"/api/v1/documents/{docId}/revisions/1/file")).Content.ReadAsByteArrayAsync());
        Assert.Single((await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets/{asset}/warranties")))["items"]!.AsArray());
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await R5Records.PostDocumentAsync(admin, asset, await fx.CategoryAsync(o.Org.OrgId), "Late", "l.pdf", "application/pdf", R5Records.Pdf("late")));

        // documents follow the asset's retention: the asset's retirement stamps its documents (with an approved policy for documents)
        Assert.NotNull(await fx.RetainUntilAsync(o.Org.OrgId, docId));

        var export = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/exports", new { kind = "single_record", entityType = "asset", entityId = asset, formats = new[] { "electronic" } }));
        var files = await R2.DownloadExportAsync(admin, Guid.Parse((string)export["id"]!));
        var listed = (JsonNode.Parse(Encoding.UTF8.GetString(files["documents.json"])) as JsonArray)!;
        var revisions = listed.Single()!["revisions"]!.AsArray();
        Assert.Equal(2, revisions.Count);
        Assert.Contains(revisions, r => (string)r!["sha256"]! == Convert.ToHexStringLower(SHA256.HashData(R5Records.Pdf("old rev 2"))));
    }
}
