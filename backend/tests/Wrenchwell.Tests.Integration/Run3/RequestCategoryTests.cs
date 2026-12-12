using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.RqQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R2b request categories with versioned forms (WRQ-11 AC1-AC5 server halves; contract F33 and API "Categories"; spec 4.1,
/// 14, 15 scr-wrq-category-list/-form). Routes: GET/POST /admin/requests/categories, GET/PUT /{id}, POST /{id}/retire|activate
/// (requests.administer to change, requests.view to read); GET /requests/lookups and GET /public/intake/{token}/form gain
/// categories; submit bodies gain categoryId + customValues (422 category_field_required / category_retired); GET /requests/{id}
/// gains category {id, name, version, fields, values}. Events requests.category.created|updated|versioned|retired|activated.
/// Assumptions: see <see cref="Rb"/>. The public-form category list is read from the form answer's "categories" array; each
/// category there carries "fields" holding only visibleToAnonymous fields.
/// </summary>
public sealed class RequestCategoryTests(TestDatabase fx)
{
    // ============================================================================ seeds (F33)

    [Fact] // F33 / spec 14: a new organization has the six seeded categories, active, with "Other" marked system_code other; seeding is idempotent (each once)
    public async Task WRQ11_GivenNewOrganization_WhenCategoriesListed_ThenSixSeedsOnceWithOtherLocked()
    {
        var x = await SetupAsync(fx, "r2b-cat-seed");
        var list = await Rb.CategoryListAsync(x.Admin);
        foreach (var name in Rb.SeededCategories)
        {
            Assert.True(list.Count(c => (string?)c["name"] == name) == 1, $"seeded once: {name} in {string.Join(", ", list.Select(c => (string?)c["name"]))}");
        }

        var other = list.Single(c => (string?)c["name"] == "Other");
        Assert.Equal("other", (string?)other["systemCode"]);
        Assert.True((bool?)other["active"] ?? false);
        Assert.Equal(6L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_category WHERE name = ANY(@n)", ("n", Rb.SeededCategories)));
    }

    // ============================================================================ AC1 required field

    [Fact] // WRQ-11-AC1: category "Leak" with required "Is water on the floor?": submit without it -> 422 category_field_required naming the field, nothing stored; answered -> 201 with version 1 and the value captured
    public async Task WRQ11_AC1_GivenRequiredField_WhenSubmittedWithoutThenWith_Then422Then201WithCapturedValue()
    {
        var x = await SetupAsync(fx, "r2b-cat-ac1");
        var cat = await Rb.CreateCategoryAsync(x.Admin, Rb.NewCategory("Leak " + Guid.NewGuid().ToString("N")[..4], null,
            Rb.Field("water_on_floor", "Is water on the floor?", "yesno", required: true, visibleToAnonymous: true)));
        var catId = WoQa.Id(cat);
        Assert.Equal(1, Rb.VersionOf(cat));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "requests.category.created", catId));
        var before = await fx.RequestCountAsync(x.Org);

        var missing = await x.Admin.PostAsync(Requests, Rb.WithCategory(StaffRequest(x), catId, new Dictionary<string, object?>()));
        var problem = await WoQa.RefusedAsync(missing, (HttpStatusCode)422, "category_field_required", "required field missing");
        Assert.Contains("water_on_floor", problem!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));

        var view = await StaffCreateOkAsync(x.Admin, Rb.WithCategory(StaffRequest(x), catId, new Dictionary<string, object?> { ["water_on_floor"] = true }));
        var id = WoQa.Id(view);
        Assert.Equal(catId.ToString(), await Rb.ColumnAsync(fx, x.Org, id, "category_id"));
        Assert.Equal("1", await Rb.ColumnAsync(fx, x.Org, id, "category_form_version"));
        Assert.Equal("true", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT custom_values->>'water_on_floor' FROM app.work_request WHERE id = @i", ("i", id))));
    }

    [Theory] // checklist floor (F33): a value of the wrong type or outside the options is refused 422 and nothing stored
    [InlineData("count", "number", "\"twelve\"")]
    [InlineData("seen", "date", "\"31/12/2026\"")]
    [InlineData("floor", "pick", "\"Basement\"")]
    public async Task WRQ11_GivenWrongTypedValue_WhenSubmitted_Then422AndNothingStored(string key, string type, string json)
    {
        var x = await SetupAsync(fx, "r2b-cat-types");
        var cat = WoQa.Id(await Rb.CreateCategoryAsync(x.Admin, Rb.NewCategory(null, null, Rb.Field(key, key, type, options: type == "pick" ? new[] { "Ground", "First" } : null))));
        var before = await fx.RequestCountAsync(x.Org);
        var res = await x.Admin.PostAsync(Requests, Rb.WithCategory(StaffRequest(x), cat, new Dictionary<string, object?> { [key] = JsonNode.Parse(json) }));
        Assert.True((int)res.StatusCode == 422, $"{type} {json}: {(int)res.StatusCode} {await Rb.TextAsync(res)}");
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
    }

    [Fact] // negative (F33): an unknown category id and another organization's category id are refused (404 or 422) and nothing stored
    public async Task WRQ11_GivenUnknownOrForeignCategory_WhenSubmitted_ThenRefused()
    {
        var x = await SetupAsync(fx, "r2b-cat-foreign");
        var b = await SetupAsync(fx, "r2b-cat-foreign-b");
        var bCat = await Rb.CategoryIdAsync(b.Admin, "Electrical");
        var before = await fx.RequestCountAsync(x.Org);
        foreach (var cat in new[] { bCat, Guid.CreateVersion7() })
        {
            var res = await x.Admin.PostAsync(Requests, Rb.WithCategory(StaffRequest(x), cat, null));
            Assert.True((int)res.StatusCode is 404 or 422, $"category {cat}: {(int)res.StatusCode} {await Rb.TextAsync(res)}");
        }

        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
    }

    // ============================================================================ AC2 retired

    [Fact] // WRQ-11-AC2: retire -> old request keeps the category (detail shows it), a new request with it is 422 category_retired, lookups and the public form no longer offer it; retired audited; activate brings it back (audited)
    public async Task WRQ11_AC2_GivenRetiredCategory_WhenOldOpenedAndNewStarted_ThenKeptOnOldAndRefusedForNew()
    {
        var x = await SetupAsync(fx, "r2b-cat-ac2");
        var name = "Grounds " + Guid.NewGuid().ToString("N")[..4];
        var cat = WoQa.Id(await Rb.CreateCategoryAsync(x.Admin, Rb.NewCategory(name, null, Rb.Field("area", "Which area?", visibleToAnonymous: true))));
        var old = WoQa.Id(await StaffCreateOkAsync(x.Admin, Rb.WithCategory(StaffRequest(x), cat, new Dictionary<string, object?> { ["area"] = "North lawn" })));

        var retired = await Rb.CategoryActionAsync(x.Admin, cat, "retire");
        Assert.True(retired.StatusCode == HttpStatusCode.OK, $"retire: {(int)retired.StatusCode} {await Rb.TextAsync(retired)}");
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "requests.category.retired", cat));
        Assert.False((bool?)(await Rb.CategoryAsync(x.Admin, cat))["active"] ?? true);

        var detail = await WoQa.OkAsync(await x.Admin.GetAsync($"{Requests}/{old}"), "old request");
        Assert.Equal(name, (string?)detail["category"]?["name"]);
        Assert.Contains("North lawn", detail["category"]?["values"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);

        var before = await fx.RequestCountAsync(x.Org);
        await WoQa.RefusedAsync(await x.Admin.PostAsync(Requests, Rb.WithCategory(StaffRequest(x), cat, new Dictionary<string, object?> { ["area"] = "x" })), (HttpStatusCode)422, "category_retired", "retired category");
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));
        var lookups = await WoQa.OkAsync(await x.Admin.GetAsync(Rb.RequestLookups), "lookups");
        Assert.DoesNotContain(cat.ToString(), lookups["categories"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.NotNull(lookups["categories"]);

        var activated = await Rb.CategoryActionAsync(x.Admin, cat, "activate");
        Assert.True(activated.StatusCode == HttpStatusCode.OK, $"activate: {(int)activated.StatusCode} {await Rb.TextAsync(activated)}");
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "requests.category.activated", cat));
        var again = await WoQa.OkAsync(await x.Admin.GetAsync(Rb.RequestLookups), "lookups after activate");
        Assert.Contains(cat.ToString(), again["categories"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // spec 14 / F33: "Other" cannot be retired: 409 category_system, still active, nothing audited
    public async Task WRQ11_GivenOther_WhenRetired_Then409CategorySystem()
    {
        var x = await SetupAsync(fx, "r2b-cat-other");
        var other = await Rb.CategoryIdAsync(x.Admin, "Other");
        await WoQa.RefusedAsync(await Rb.CategoryActionAsync(x.Admin, other, "retire"), HttpStatusCode.Conflict, "category_system", "retire Other");
        Assert.True((bool?)(await Rb.CategoryAsync(x.Admin, other))["active"] ?? false);
        Assert.Equal(0L, await fx.AuditAsync(x.Org, "requests.category.retired", other));
        // retiring through the edit (active=false) is refused the same way
        var viaPut = await Rb.UpdateCategoryAsync(x.Admin, other, b => b["active"] = false);
        Assert.True(viaPut.StatusCode == HttpStatusCode.Conflict, $"PUT active=false on Other: {(int)viaPut.StatusCode} {await Rb.TextAsync(viaPut)}");
        Assert.True((bool?)(await Rb.CategoryAsync(x.Admin, other))["active"] ?? false);
    }

    // ============================================================================ AC3 anonymous visibility, 403

    [Fact] // WRQ-11-AC3: a new field is not visible to anonymous by default: the public form serves the category without it (and only the explicitly visible field)
    public async Task WRQ11_AC3_GivenFieldWithoutAnonymousVisibility_WhenPublicFormLoaded_ThenFieldNotServed()
    {
        var x = await SetupAsync(fx, "r2b-cat-ac3");
        await using var sink = new SmtpSink();
        var team = await Rb.TeamAsync(x.Admin, "Default queue", x.Site);
        var name = "Leak " + Guid.NewGuid().ToString("N")[..4];
        var body = Rb.NewCategory(name, null, Rb.Field("public_q", "Is water on the floor?", "yesno", visibleToAnonymous: true));
        // a field with no visibleToAnonymous at all: the default must be off
        body["fields"] = new object[]
        {
            Rb.Field("public_q", "Is water on the floor?", "yesno", visibleToAnonymous: true),
            new Dictionary<string, object?> { ["key"] = "panel_ref", ["label"] = "Internal panel reference", ["type"] = "text", ["required"] = false, ["options"] = Array.Empty<string>() },
        };
        var cat = await Rb.CreateCategoryAsync(x.Admin, body);
        var panel = Rb.FieldsOf(cat).Single(f => (string?)f["key"] == "panel_ref");
        Assert.False((bool?)panel["visibleToAnonymous"] ?? false);

        var link = await Rb.EnabledLinkWithQueueAsync(x, sink, team);
        var form = await FormAsync(PublicClient(fx), link.Token);
        var text = form.Json.ToJsonString();
        var served = Rb.Items(form.Json["categories"]).SingleOrDefault(c => (string?)c["name"] == name);
        Assert.NotNull(served);
        Assert.Contains("public_q", served!.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("panel_ref", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Internal panel reference", text, StringComparison.Ordinal);
        NoTenantData(text, x, "public form with categories");
    }

    [Fact] // WRQ-11-AC3 (server): an anonymous submission carrying a value for a staff-only field is refused 422 and nothing stored
    public async Task WRQ11_AC3_GivenAnonymousValueForStaffOnlyField_WhenSubmitted_Then422()
    {
        var x = await SetupAsync(fx, "r2b-cat-ac3s");
        await using var sink = new SmtpSink();
        var team = await Rb.TeamAsync(x.Admin, "Default queue", x.Site);
        var cat = WoQa.Id(await Rb.CreateCategoryAsync(x.Admin, Rb.NewCategory(null, null,
            Rb.Field("public_q", "Is water on the floor?", "yesno", visibleToAnonymous: true), Rb.Field("panel_ref", "Panel", "text", required: true))));
        var link = await Rb.EnabledLinkWithQueueAsync(x, sink, team);
        var before = await fx.RequestCountAsync(x.Org);

        var c = PublicClient(fx);
        var f = await FormAsync(c, link.Token);
        var smuggled = Rb.WithCategory(Submission(f, x.S.Room1), cat, new Dictionary<string, object?> { ["public_q"] = true, ["panel_ref"] = "B-12" });
        var res = await SubmitAsync(c, link.Token, f, smuggled);
        Assert.True((int)res.StatusCode == 422, $"staff-only value from anonymous: {(int)res.StatusCode} {await Rb.TextAsync(res)}");
        Assert.Equal(before, await fx.RequestCountAsync(x.Org));

        // control: the same visitor without the staff-only value (the required staff-only field is not required anonymously) -> 201
        var f2 = await FormAsync(c, link.Token);
        var ok = Rb.WithCategory(Submission(f2, x.S.Room1), cat, new Dictionary<string, object?> { ["public_q"] = false });
        await SubmittedAsync(await SubmitAsync(c, link.Token, f2, ok));
    }

    [Theory] // WRQ-11-AC3 / spec 13: only requests.administer changes categories (Requester, Operator, Technician, Planner -> 403 on create; nothing stored); Planner reads (scr-wrq-category-list PLN V)
    [InlineData("REQ")]
    [InlineData("OPR")]
    [InlineData("TEC")]
    [InlineData("PLN")]
    public async Task WRQ11_AC3_GivenRoleWithoutAdminister_WhenCreatingCategory_Then403(string role)
    {
        var x = await SetupAsync(fx, "r2b-cat-403");
        var u = await fx.WoUserAsync(x.O, WoQa.Roles(role), "cat" + role.ToLowerInvariant());
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_category");
        var res = await u.Client.PostAsync(Rb.Categories, Rb.NewCategory(null, null, Rb.Field("q", "Question")));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_category"));
        var other = await Rb.CategoryIdAsync(x.Admin, "Electrical");
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.PutAsync($"{Rb.Categories}/{other}", new { name = "Hijacked", rowVersion = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.PostAsync($"{Rb.Categories}/{other}/retire", new { rowVersion = 1 })).StatusCode);
        if (role == "PLN") Assert.Equal(HttpStatusCode.OK, (await u.Client.GetAsync(Rb.Categories)).StatusCode);
    }

    [Fact] // checklist floor: unauthenticated -> 401; create without a name, with a 101-character name, with a duplicate name, or a field of an unknown type -> 422; nothing stored
    public async Task WRQ11_Validation_GivenBadCategory_WhenCreated_ThenRefused()
    {
        var x = await SetupAsync(fx, "r2b-cat-valid");
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_category");
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).PostAsync(Rb.Categories, Rb.NewCategory())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync(Rb.Categories)).StatusCode);
        foreach (var (what, body) in new (string, Dictionary<string, object?>)[]
        {
            ("no name", Rb.NewCategory(name: "   ")),
            ("101 chars", Rb.NewCategory(name: new string('n', 101))),
            ("duplicate of a seed", Rb.NewCategory(name: "Electrical")),
            ("unknown field type", Rb.NewCategory(null, null, Rb.Field("q", "Question", "colour"))),
            ("pick without options", Rb.NewCategory(null, null, Rb.Field("q", "Question", "pick"))),
            ("duplicate field key", Rb.NewCategory(null, null, Rb.Field("q", "One"), Rb.Field("q", "Two"))),
        })
        {
            var res = await x.Admin.PostAsync(Rb.Categories, body);
            Assert.True((int)res.StatusCode == 422, $"{what}: {(int)res.StatusCode} {await Rb.TextAsync(res)}");
        }

        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_category"));
    }

    // ============================================================================ AC4 versioning

    [Fact] // WRQ-11-AC4 / F33: editing the fields creates version 2 (version 1 untouched), requests captured under 1 keep version 1 and their values; requests.category.versioned audited; a name-only edit makes no new version (requests.category.updated)
    public async Task WRQ11_AC4_GivenRequestsUnderVersion1_WhenFormEdited_ThenVersion2AndOldRequestKeepsVersion1()
    {
        var x = await SetupAsync(fx, "r2b-cat-ac4");
        var cat = WoQa.Id(await Rb.CreateCategoryAsync(x.Admin, Rb.NewCategory(null, null, Rb.Field("water_on_floor", "Is water on the floor?", "yesno", required: true))));
        var old = WoQa.Id(await StaffCreateOkAsync(x.Admin, Rb.WithCategory(StaffRequest(x), cat, new Dictionary<string, object?> { ["water_on_floor"] = true })));

        var edit = await Rb.UpdateCategoryAsync(x.Admin, cat, b => b["fields"] = new object[]
        {
            Rb.Field("water_on_floor", "Is water on the floor?", "yesno", required: true),
            Rb.Field("ceiling", "Is the ceiling wet?", "yesno", required: true),
        });
        Assert.True(edit.StatusCode == HttpStatusCode.OK, $"edit fields: {(int)edit.StatusCode} {await Rb.TextAsync(edit)}");
        var v2 = await Rb.CategoryAsync(x.Admin, cat);
        Assert.Equal(2, Rb.VersionOf(v2));
        Assert.Equal(2, Rb.FieldsOf(v2).Length);
        Assert.True((v2["versions"] ?? v2["history"]) is JsonArray { Count: >= 2 }, "GET category carries the version history: " + v2.ToJsonString());
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "requests.category.versioned", cat));
        Assert.Equal(2L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_category_version WHERE category_id = @c", ("c", cat)));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_category_version WHERE category_id = @c AND version = 1 AND jsonb_array_length(fields) = 1", ("c", cat)));

        var detail = await WoQa.OkAsync(await x.Admin.GetAsync($"{Requests}/{old}"), "old request");
        var category = detail["category"]!.AsObject();
        Assert.Equal(1, (int)category["version"]!);
        Assert.Single(category["fields"]!.AsArray());
        Assert.Equal("true", (string?)category["values"]?["water_on_floor"]?.ToJsonString());
        Assert.Equal("1", await Rb.ColumnAsync(fx, x.Org, old, "category_form_version"));

        // a new request is validated against version 2 (the new required field)
        await WoQa.RefusedAsync(await x.Admin.PostAsync(Requests, Rb.WithCategory(StaffRequest(x), cat, new Dictionary<string, object?> { ["water_on_floor"] = true })),
            (HttpStatusCode)422, "category_field_required", "version 2 required field");
        var fresh = WoQa.Id(await StaffCreateOkAsync(x.Admin, Rb.WithCategory(StaffRequest(x), cat, new Dictionary<string, object?> { ["water_on_floor"] = true, ["ceiling"] = false })));
        Assert.Equal("2", await Rb.ColumnAsync(fx, x.Org, fresh, "category_form_version"));

        // name only: no new version
        var rename = await Rb.UpdateCategoryAsync(x.Admin, cat, b => b["name"] = "Leak renamed " + Guid.NewGuid().ToString("N")[..4]);
        Assert.True(rename.StatusCode == HttpStatusCode.OK, $"rename: {(int)rename.StatusCode} {await Rb.TextAsync(rename)}");
        Assert.Equal(2, Rb.VersionOf(await Rb.CategoryAsync(x.Admin, cat)));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "requests.category.updated", cat));
    }

    [Fact] // F33 (database): a stored form version is never updated (tg_reject_update on request_category_version), as the application role
    public async Task WRQ11_AC4_GivenStoredVersion_WhenUpdatedInDatabase_ThenRejected()
    {
        var x = await SetupAsync(fx, "r2b-cat-freeze");
        var cat = WoQa.Id(await Rb.CreateCategoryAsync(x.Admin, Rb.NewCategory(null, null, Rb.Field("q", "Question"))));
        var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.request_category_version SET fields = '[]'::jsonb WHERE category_id = @c", ("c", cat)));
        Assert.NotNull(ex);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_category_version WHERE category_id = @c AND jsonb_array_length(fields) = 1", ("c", cat)));
    }

    [Fact] // spec 2 / 412: a stale rowVersion on PUT is refused 412 and nothing changes
    public async Task WRQ11_GivenStaleRowVersion_WhenEdited_Then412()
    {
        var x = await SetupAsync(fx, "r2b-cat-412");
        var cat = WoQa.Id(await Rb.CreateCategoryAsync(x.Admin, Rb.NewCategory(null, null, Rb.Field("q", "Question"))));
        var name = (string?)(await Rb.CategoryAsync(x.Admin, cat))["name"];
        var res = await Rb.UpdateCategoryAsync(x.Admin, cat, b => { b["name"] = "Stale edit"; b["rowVersion"] = (int)b["rowVersion"]! + 5; });
        Assert.Equal(HttpStatusCode.PreconditionFailed, res.StatusCode);
        Assert.Equal(name, (string?)(await Rb.CategoryAsync(x.Admin, cat))["name"]);
    }

    // ============================================================================ AC5 isolation

    [Fact] // WRQ-11-AC5: an organization B administrator does not list A's categories and gets 404 for A's ids (GET, PUT, retire), identical to an unknown id; nothing changes in A
    public async Task WRQ11_AC5_GivenOrganizationB_WhenReadingOrChangingACategories_Then404()
    {
        var x = await SetupAsync(fx, "r2b-cat-iso");
        var b = await SetupAsync(fx, "r2b-cat-iso-b");
        var name = "A only " + Guid.NewGuid().ToString("N")[..4];
        var cat = WoQa.Id(await Rb.CreateCategoryAsync(x.Admin, Rb.NewCategory(name, null, Rb.Field("q", "Question"))));

        Assert.DoesNotContain(await Rb.CategoryListAsync(b.Admin), c => WoQa.Id(c) == cat || (string?)c["name"] == name);
        var get = await b.Admin.GetAsync($"{Rb.Categories}/{cat}");
        var unknown = await b.Admin.GetAsync($"{Rb.Categories}/{Guid.CreateVersion7()}");
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(await NeutralBodyAsync(unknown), await NeutralBodyAsync(get));
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PutAsync($"{Rb.Categories}/{cat}", new { name = "Taken over", active = true, fields = Array.Empty<object>(), rowVersion = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.PostAsync($"{Rb.Categories}/{cat}/retire", new { rowVersion = 1 })).StatusCode);
        Assert.Equal(name, (string?)(await Rb.CategoryAsync(x.Admin, cat))["name"]);
        Assert.True((bool?)(await Rb.CategoryAsync(x.Admin, cat))["active"] ?? false);
        // B's lookups do not offer A's category either
        Assert.DoesNotContain(cat.ToString(), (await WoQa.OkAsync(await b.Admin.GetAsync(Rb.RequestLookups), "B lookups")).ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // spec 8.2 / F36: staff lookups offer active categories with their current fields (Requester with requests.create)
    public async Task WRQ11_GivenRequester_WhenLookupsRead_ThenActiveCategoriesWithFields()
    {
        var x = await SetupAsync(fx, "r2b-cat-lookups");
        var name = "Lookup cat " + Guid.NewGuid().ToString("N")[..4];
        await Rb.CreateCategoryAsync(x.Admin, Rb.NewCategory(name, null, Rb.Field("q1", "First question", "number", required: true)));
        var req = await fx.WoUserAsync(x.O, BaselineRoles.Requester, "lkreq", x.Site);
        var lookups = await WoQa.OkAsync(await req.Client.GetAsync(Rb.RequestLookups), "requester lookups");
        var cats = Rb.Items(lookups["categories"]);
        foreach (var seed in Rb.SeededCategories) Assert.Contains(cats, c => (string?)c["name"] == seed);
        var mine = cats.Single(c => (string?)c["name"] == name);
        var field = mine["fields"]!.AsArray().Single()!.AsObject();
        Assert.Equal("q1", (string?)field["key"]);
        Assert.Equal("number", (string?)field["type"]);
        Assert.True((bool)field["required"]!);
    }
}
