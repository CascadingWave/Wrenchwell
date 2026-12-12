using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R2b custom fields on work orders (WOM-40 AC1-AC4; AC5 is the E2E @phone case; contract F38; WorkOrders spec 7.6).
/// Definitions REUSE CustomFieldService (POST/PUT /config/custom-fields with appliesTo work_order; configuration.edit);
/// NET-NEW app.custom_field_type_requirement through GET/PUT /work-orders/settings/custom-field-requirements (requiredAt
/// create|start|closeout, default closeout; audit workorders.customfield.requirement_updated); values on POST/PATCH
/// /work-orders (customValues): 422 custom_field_required on create, 409 custom_field_required_at_start {missing} on start;
/// GET /work-orders/lookups?typeId= gains customFields; a field-count limit from rule workorders.custom_fields_max (default 25).
/// Assumptions: see <see cref="Rb"/> (customValues keyed by definition id; requirement PUT shape; pick-list retirement by
/// removing the choice through the existing definition edit; the limit refusal is 409 or 422 and says "limit").
/// Closeout enforcement needs the closeout round; here only the default (closeout) is checked not to block create or start.
/// </summary>
public sealed class WorkOrderCustomFieldTests(TestDatabase fx)
{
    private static async Task<Ctx> OrgAsync(TestDatabase db, string key)
    {
        var x = await SetupAsync(db, key);
        await SetTypeAsync(x.Admin, x.TypeInspection, approvalRequired: false);
        await SetTypeAsync(x.Admin, x.TypeCorrective, approvalRequired: false);
        return x;
    }

    private static Dictionary<string, object?> Values(params (Guid Definition, object? Value)[] values) =>
        values.ToDictionary(v => v.Definition.ToString(), v => v.Value);

    // ============================================================================ AC1 required by type

    [Fact] // WOM-40-AC1 (create point): a required date field for type inspection: create without it -> 422 custom_field_required naming the field, nothing stored; with it -> 201 and the date stored; another type is not affected; definition and requirement audited
    public async Task WOM40_AC1_GivenRequiredAtCreate_WhenCreatingWithoutAndWith_Then422Then201()
    {
        var x = await OrgAsync(fx, "r2b-cf-ac1");
        var (field, _) = await Rb.CreateWoFieldAsync(x.Admin, "Inspection date", "date");
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "custom_field.created", field));
        await Rb.SetRequirementsAsync(x.Admin, (field, x.TypeInspection, "create"));
        Assert.True(await Rb.AuditAnyAsync(fx, x.Org, "workorders.customfield.requirement_updated") >= 1);
        var before = await fx.OrdersAsync(x.Org);

        var refused = await RefusedAsync(await CreateAsync(x.Admin, NewWo(x, type: x.TypeInspection)), (HttpStatusCode)422, "custom_field_required", "required at create, missing");
        Assert.Contains(field.ToString(), refused!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(before, await fx.OrdersAsync(x.Org));

        var made = await CreateOkAsync(x.Admin, Rb.WoWithValues(x, x.TypeInspection, Values((field, "2026-11-15"))));
        Assert.Equal("2026-11-15", await Rb.StoredValueAsync(fx, x.Org, field, Id(made)));
        Assert.Contains("2026-11-15", (await ViewAsync(x.Admin, Id(made))).ToJsonString(), StringComparison.Ordinal);

        await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeCorrective)); // another type: not required
    }

    [Fact] // WOM-40-AC1 (start point): required at start for corrective: the order is created without it, start is refused 409 custom_field_required_at_start with the missing field listed; after PATCH with the value, start succeeds
    public async Task WOM40_AC1_GivenRequiredAtStart_WhenStartingWithoutThenWith_Then409ThenStarted()
    {
        var x = await OrgAsync(fx, "r2b-cf-start");
        var (field, _) = await Rb.CreateWoFieldAsync(x.Admin, "Meter reading", "number");
        await Rb.SetRequirementsAsync(x.Admin, (field, x.TypeCorrective, "start"));
        var id = Id(await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeCorrective)));
        var approved = await StepAsync(x.Admin, id, "approve");

        var refused = await RefusedAsync(await MoveAsync(x.Admin, id, Transition("start", Rv(approved))), HttpStatusCode.Conflict, "custom_field_required_at_start", "start without the field");
        Assert.Contains(field.ToString(), refused?["missing"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("approved", await fx.DbStatusAsync(x.Org, id));

        var patched = await OkAsync(await PatchAsync(x.Admin, id, new { rowVersion = Rv(await ViewAsync(x.Admin, id)), customValues = Values((field, 1234.5m)) }), "PATCH value");
        Assert.Equal(1234.5m, decimal.Parse(await Rb.StoredValueAsync(fx, x.Org, field, id), System.Globalization.CultureInfo.InvariantCulture));
        var started = await MoveOkAsync(x.Admin, id, Transition("start", Rv(patched)), "start with the field");
        Assert.Equal("in_progress", (string?)started["status"]);
    }

    [Fact] // spec 7.6: requiredAt defaults to closeout (the phone create path is not slowed): GET shows closeout; create and start are not blocked
    public async Task WOM40_AC1_GivenRequirementWithoutPoint_WhenSaved_ThenCloseoutAndCreateStartNotBlocked()
    {
        var x = await OrgAsync(fx, "r2b-cf-default");
        var (field, _) = await Rb.CreateWoFieldAsync(x.Admin, "Torque checked", "boolean");
        await Rb.SetRequirementsAsync(x.Admin, (field, x.TypeCorrective, null));
        var list = Rb.Items(await Rb.GetOkAsync(x.Admin, Rb.Requirements, "GET requirements"));
        var row = list.Single(r => (string?)r["definitionId"] == field.ToString());
        Assert.Equal("closeout", (string?)row["requiredAt"]);
        Assert.Equal(x.TypeCorrective.ToString(), (string?)row["typeId"]);

        var id = Id(await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeCorrective)));
        await StepAsync(x.Admin, id, "approve");
        Assert.Equal("in_progress", (string?)(await StepAsync(x.Admin, id, "start"))["status"]);
    }

    [Fact] // F38: lookups for a type list its custom fields with their required point (the add form shows them)
    public async Task WOM40_GivenTypeWithFields_WhenLookupsRead_ThenCustomFieldsForThatType()
    {
        var x = await OrgAsync(fx, "r2b-cf-lookups");
        var (field, label) = await Rb.CreateWoFieldAsync(x.Admin, "Permit number", "text");
        await Rb.SetRequirementsAsync(x.Admin, (field, x.TypeInspection, "create"));
        var lookups = await OkAsync(await x.Admin.GetAsync($"{Base}/lookups?typeId={x.TypeInspection}"), "lookups for inspection");
        var cf = Rb.Items(lookups["customFields"]).Single(f => (string?)(f["id"] ?? f["definitionId"]) == field.ToString());
        Assert.Equal(label, (string?)cf["label"]);
        Assert.Equal("create", (string?)cf["requiredAt"]);
    }

    [Fact] // checklist floor: wrong-typed values (number, date, boolean), an unknown definition id and a definition of another record type are refused 422; nothing stored
    public async Task WOM40_Validation_GivenBadValues_WhenCreating_Then422()
    {
        var x = await OrgAsync(fx, "r2b-cf-valid");
        var (number, _) = await Rb.CreateWoFieldAsync(x.Admin, "Count", "number");
        var (date, _) = await Rb.CreateWoFieldAsync(x.Admin, "Seen on", "date");
        var (flag, _) = await Rb.CreateWoFieldAsync(x.Admin, "Contractor", "boolean");
        var asset = Guid.Parse((string)(await R2.OkJsonAsync(await x.Admin.PostAsync(Rb.CustomFields,
            new { appliesTo = "asset", label = "Asset only " + Guid.NewGuid().ToString("N")[..4], dataKind = "text", required = false, note = "QA" })))["id"]!);
        var before = await fx.OrdersAsync(x.Org);
        foreach (var (what, values) in new (string, Dictionary<string, object?>)[]
        {
            ("number as text", Values((number, "twelve"))),
            ("impossible date", Values((date, "2026-13-40"))),
            ("boolean as text", Values((flag, "maybe"))),
            ("unknown definition", Values((Guid.CreateVersion7(), "x"))),
            ("asset field on a work order", Values((asset, "x"))),
        })
        {
            var res = await CreateAsync(x.Admin, Rb.WoWithValues(x, x.TypeCorrective, values));
            Assert.True((int)res.StatusCode == 422, $"{what}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        }

        Assert.Equal(before, await fx.OrdersAsync(x.Org));
    }

    [Fact] // checklist floor: requirements PUT unauthenticated 401; an unknown requiredAt, an unknown type or an asset field -> 422; nothing saved
    public async Task WOM40_Validation_GivenBadRequirement_WhenSaved_ThenRefused()
    {
        var x = await OrgAsync(fx, "r2b-cf-reqvalid");
        var (field, _) = await Rb.CreateWoFieldAsync(x.Admin, "Shift", "text");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Rb.PutRequirementsAsync(new ApiClient(fx.Api), (field, x.TypeCorrective, "create"))).StatusCode);
        foreach (var (what, item) in new[]
        {
            ("unknown point", (field, x.TypeCorrective, (string?)"sometime")),
            ("not a type", (field, x.PrioRoutine, (string?)"create")),
            ("unknown definition", (Guid.CreateVersion7(), x.TypeCorrective, (string?)"create")),
        })
        {
            var res = await Rb.PutRequirementsAsync(x.Admin, item);
            Assert.True((int)res.StatusCode is 422 or 404, $"{what}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        }

        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.custom_field_type_requirement"));
    }

    // ============================================================================ AC2 pick-list retirement

    [Fact] // WOM-40-AC2: a pick-list value used on an old order is retired: the old order still shows it, new orders cannot choose it (422), lookups no longer offer it
    public async Task WOM40_AC2_GivenUsedPickValue_WhenRetired_ThenOldOrderKeepsItAndNewCannotChoose()
    {
        var x = await OrgAsync(fx, "r2b-cf-ac2");
        var (field, label) = await Rb.CreateWoFieldAsync(x.Admin, "Cost centre", "choice", ["CC-100 Utilities", "CC-210 Maintenance", "CC-300 Production"]);
        await Rb.SetRequirementsAsync(x.Admin, (field, x.TypeCorrective, "closeout"));
        var old = Id(await CreateOkAsync(x.Admin, Rb.WoWithValues(x, x.TypeCorrective, Values((field, "CC-210 Maintenance")))));

        var def = Rb.Items(await Rb.GetOkAsync(x.Admin, Rb.CustomFields, "GET custom fields")).Single(f => (string?)f["id"] == field.ToString());
        var edit = await x.Admin.PutAsync($"{Rb.CustomFields}/{field}", new
        {
            appliesTo = "work_order", assetClassId = (Guid?)null, label, dataKind = "choice", choices = new[] { "CC-100 Utilities", "CC-300 Production" },
            required = false, helpText = (string?)null, sortOrder = (int?)def["sortOrder"], rowVersion = (int)def["rowVersion"]!, note = "CC-210 merged into CC-100",
        });
        Assert.True(edit.StatusCode == HttpStatusCode.OK, $"retire a choice: {(int)edit.StatusCode} {await edit.Content.ReadAsStringAsync()}");

        Assert.Equal("CC-210 Maintenance", await Rb.StoredValueAsync(fx, x.Org, field, old));
        Assert.Contains("CC-210 Maintenance", (await ViewAsync(x.Admin, old)).ToJsonString(), StringComparison.Ordinal);
        var before = await fx.OrdersAsync(x.Org);
        var res = await CreateAsync(x.Admin, Rb.WoWithValues(x, x.TypeCorrective, Values((field, "CC-210 Maintenance"))));
        Assert.True((int)res.StatusCode == 422, $"a retired choice on a new order: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(before, await fx.OrdersAsync(x.Org));
        var lookups = await OkAsync(await x.Admin.GetAsync($"{Base}/lookups?typeId={x.TypeCorrective}"), "lookups");
        Assert.DoesNotContain("CC-210 Maintenance", lookups["customFields"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("CC-300 Production", lookups["customFields"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
    }

    // ============================================================================ AC3 limit and permission

    [Fact] // WOM-40-AC3: at the field-count limit (rule workorders.custom_fields_max, default 25) another work order field is refused with the limit stated and nothing created; a field of another record type is not counted
    public async Task WOM40_AC3_GivenLimitReached_WhenAddingAnotherField_ThenRefusedWithLimitStated()
    {
        var x = await OrgAsync(fx, "r2b-cf-limit");
        const int seededDefault = 25; // test data: the contract's seeded default of workorders.custom_fields_max
        var existing = (int)await fx.CountAsync(x.Org, "SELECT count(*) FROM app.custom_field_definition WHERE applies_to = 'work_order'");
        for (var i = existing; i < seededDefault; i++) await Rb.CreateWoFieldAsync(x.Admin, $"Field {i}", "text");

        var res = await x.Admin.PostAsync(Rb.CustomFields, Rb.NewWoField("One too many", "text"));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode is 409 or 422, $"26th field: {(int)res.StatusCode} {text}");
        Assert.Contains("limit", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(seededDefault, (int)await fx.CountAsync(x.Org, "SELECT count(*) FROM app.custom_field_definition WHERE applies_to = 'work_order'"));

        // an asset field is still accepted (the limit is per record type)
        await R2.OkJsonAsync(await x.Admin.PostAsync(Rb.CustomFields, new { appliesTo = "asset", label = "Asset extra " + Guid.NewGuid().ToString("N")[..4], dataKind = "text", required = false, note = "QA" }));
    }

    [Fact] // WOM-40-AC3: a Planner (no work_orders.administer / configuration.edit) cannot define a work order field or change the requirements (403); nothing created
    public async Task WOM40_AC3_GivenPlanner_WhenDefiningFieldOrRequirement_Then403()
    {
        var x = await OrgAsync(fx, "r2b-cf-403");
        var planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "cfpln");
        var (field, _) = await Rb.CreateWoFieldAsync(x.Admin, "Admin made", "text");
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.custom_field_definition");
        Assert.Equal(HttpStatusCode.Forbidden, (await planner.Client.PostAsync(Rb.CustomFields, Rb.NewWoField("Planner made", "text"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Rb.PutRequirementsAsync(planner.Client, (field, x.TypeCorrective, "create"))).StatusCode);
        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.custom_field_definition"));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.custom_field_type_requirement"));
    }

    // ============================================================================ AC4 isolation

    [Fact] // WOM-40-AC4: organization B lists only B's definitions; A's definition and order ids answer 404 to B; B cannot require or fill A's field
    public async Task WOM40_AC4_GivenFieldsInA_WhenBListsAndUsesThem_ThenOnlyOwnAnd404()
    {
        var x = await OrgAsync(fx, "r2b-cf-iso");
        var b = await OrgAsync(fx, "r2b-cf-iso-b");
        var (field, label) = await Rb.CreateWoFieldAsync(x.Admin, "A secret field", "text");
        var order = Id(await CreateOkAsync(x.Admin, Rb.WoWithValues(x, x.TypeCorrective, Values((field, "A value")))));

        var bList = await Rb.TextAsync(await b.Admin.GetAsync(Rb.CustomFields));
        Assert.DoesNotContain(field.ToString(), bList, StringComparison.Ordinal);
        Assert.DoesNotContain(label, bList, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PutAsync($"{Rb.CustomFields}/{field}",
            new { appliesTo = "work_order", label = "Taken", dataKind = "text", required = false, rowVersion = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(b.Admin, order)).StatusCode);
        var req = await Rb.PutRequirementsAsync(b.Admin, (field, b.TypeCorrective, "create"));
        Assert.True((int)req.StatusCode is 404 or 422, $"B requires A's field: {(int)req.StatusCode}");
        var fill = await CreateAsync(b.Admin, Rb.WoWithValues(b, b.TypeCorrective, Values((field, "B value"))));
        Assert.True((int)fill.StatusCode is 404 or 422, $"B fills A's field: {(int)fill.StatusCode}");
        Assert.DoesNotContain("A value", (await Rb.TextAsync(await b.Admin.GetAsync(Base))), StringComparison.Ordinal);
    }
}
