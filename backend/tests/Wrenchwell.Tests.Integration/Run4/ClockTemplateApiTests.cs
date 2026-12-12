using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R1a, PEN-01 clock templates over HTTP (AC9 template level, AC10, AC12, AC13, AC14 template level; PMS-21-AC5/AC7 template
/// level; Clocks spec 6.1 CT1, CT2, CT4 and "not permitted"; spec 9.1). Routes (Developer's R1a contract, all under /api/v1; writes
/// need clocks.administer on all sites, reads clocks.view):
///   GET  /clocks/templates?includeRetired=false     -> { items: ClockTemplateSummary[] }
///   GET  /clocks/templates/{id}                     -> ClockTemplateView
///   POST /clocks/templates                          -> 201 ClockTemplateView, audit clocks.template.created
///   POST /clocks/templates/{id}/versions            -> 200, audit clocks.template.versioned (old and new version in the payload)
///   PUT  /clocks/templates/{id}/versions/{version}  -> always 409 clk_invalid_transition
///   POST /clocks/templates/{id}/retire              -> 200, audit clocks.template.retired
///   POST /clocks/templates/try                      -> TryClockResult, nothing stored (AC12)
/// Bodies are the contract records (backend/src/Wrenchwell.Modules.Work.Contracts/ClockContracts.cs) in camelCase JSON.
/// Validation answers 422 (SharedKernel ValidationException) with "errors" by field; 400 is accepted for a malformed body.
/// Rule data: clocks.engine max_length default 3660 (seeded); no case here overrides it.
/// QA assumptions (stated): table names app.clock_template and app.clock_template_version (Clocks spec 4.1, M030 recipe); audit
/// rows of a template carry the template id or one of its version ids as entity_id. Red until the routes exist.
/// </summary>
public sealed class ClockTemplateApiTests(TestDatabase fx)
{
    private const string Base = "/api/v1/clocks/templates";
    private const string TryNotice = "Not saved. This does not create a clock.";

    // ------------------------------------------------------------------------------------------- helpers

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly ParseDay(JsonNode? n) => DateOnly.ParseExact((string)n!, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string NewCode() => ("qa_" + Guid.NewGuid().ToString("N"))[..20];

    private static Dictionary<string, object?> Version(int length = 30, string kind = "duration", string unit = "days", int? capDays = null, string? capAnchor = "start",
        int? fixedMonth = null, int? fixedDay = null, int? fixedYearOffset = 0, bool? startDayCounts = false, bool? endInclusive = true, string? roll = "none",
        string? citation = null, DateOnly? effectiveFrom = null) => new()
    {
        ["kind"] = kind, ["unit"] = unit, ["length"] = length, ["capDays"] = capDays, ["capAnchor"] = capAnchor, ["fixedMonth"] = fixedMonth, ["fixedDay"] = fixedDay,
        ["fixedYearOffset"] = fixedYearOffset, ["startDayCounts"] = startDayCounts, ["endInclusive"] = endInclusive, ["roll"] = roll, ["citation"] = citation,
        ["effectiveFrom"] = effectiveFrom is { } e ? Day(e) : null, ["warnLeadDays"] = new[] { 14, 7, 3, 1 }, ["escalationRoleId"] = null,
        ["extensionMaxCount"] = 0, ["extensionCapDays"] = null,
    };

    private static Dictionary<string, object?> Create(string code, Dictionary<string, object?> version, bool regulated = false, string? name = null) => new()
    {
        ["id"] = R3.NewId(), ["code"] = code, ["name"] = name ?? "Leak repair " + code[^4..], ["regulated"] = regulated, ["startEventCode"] = null,
        ["nextTemplateId"] = null, ["version"] = version, ["reason"] = "QA template",
    };

    private sealed record Org(ApprovalOrg O, ApiClient Admin, DateOnly Today)
    {
        public Guid Id => O.Org.OrgId;
    }

    private async Task<Org> OrgAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key);
        return new Org(o, await fx.AdminAsync(o), await fx.TodayAsync(o.Org.OrgId));
    }

    private async Task<ApiClient> UserAsync(ApprovalOrg o, string role, string who)
    {
        var email = $"{who}.{Guid.NewGuid():N}"[..24] + $"@{o.Org.Code}.test";
        await fx.CreateUserAsync(o.Org.OrgId, $"{who} {Guid.NewGuid().ToString("N")[..4]}", email, role);
        return await fx.SessionAsync(o.Org.Code, email);
    }

    private static async Task<JsonObject> CreatedAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"expected 201, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    private static async Task<JsonObject> CreateOkAsync(ApiClient admin, Dictionary<string, object?> body) => await CreatedAsync(await admin.PostAsync(Base, body));

    private static Guid IdOf(JsonNode? n) => Guid.Parse((string)n!["id"]!);

    private static async Task AssertCodeAsync(HttpResponseMessage res, HttpStatusCode status, string code)
    {
        var body = await R3.ProblemAsync(status, res);
        Assert.Equal(code, (string?)body["code"]);
    }

    private static string Norm(string key) => key.Replace("_", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal)
        .Replace("[", string.Empty, StringComparison.Ordinal).Replace("]", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    private static async Task AssertFieldErrorAsync(HttpResponseMessage res, string label, params string[] fields)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest, $"{label}: expected 422, got {(int)res.StatusCode}: {text}");
        var errors = (JsonNode.Parse(text) as JsonObject)?["errors"] as JsonObject;
        Assert.True(errors is not null, $"{label}: errors by field expected: {text}");
        var keys = errors!.Select(kv => Norm(kv.Key)).ToList();
        Assert.True(fields.Any(f => keys.Any(k => k.EndsWith(Norm(f), StringComparison.Ordinal))), $"{label}: expected a field error on {string.Join(" or ", fields)}: {text}");
    }

    private Task<long> AuditAsync(Guid org, string action, params Guid[] entityIds) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = ANY(@ids)", ("a", action), ("ids", entityIds));

    private Task<long> ClockAuditAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action LIKE 'clocks.%'");

    private Task<long> TemplateRowsAsync(Guid org) => fx.CountAsync(org, "SELECT (SELECT count(*) FROM app.clock_template) + (SELECT count(*) FROM app.clock_template_version)");

    private static Guid[] EntityIds(JsonObject view) =>
        [IdOf(view), .. view["versions"]!.AsArray().Select(v => IdOf(v))];

    private static JsonObject VersionNo(JsonObject view, int version) =>
        view["versions"]!.AsArray().Select(v => v!.AsObject()).Single(v => (int)v["version"]! == version);

    // ============================================================================ CT1 create + read (PEN-01 D20, spec 6.1)

    [Fact] // CT1: an administrator creates a template (version 1): 201 with the view, clocks.template.created audited once; it reads back and is listed
    public async Task PEN01_CT1_GivenAdministrator_WhenCreatingTemplate_Then201ViewAuditedAndListed()
    {
        var x = await OrgAsync("r4-clk-crud");
        var code = NewCode();
        var view = await CreateOkAsync(x.Admin, Create(code, Version(30, effectiveFrom: x.Today)));
        var id = IdOf(view);

        Assert.Equal(code, (string?)view["code"]);
        Assert.Equal("active", (string?)view["state"]);
        Assert.Equal(1, (int)view["current"]!["version"]!);
        Assert.Equal(30, (int)view["current"]!["length"]!);
        Assert.Equal("duration", (string?)view["current"]!["kind"]);
        Assert.Equal(x.Today, ParseDay(view["current"]!["effectiveFrom"]));
        Assert.Null(view["current"]!["effectiveTo"]);
        Assert.Single(view["versions"]!.AsArray());
        Assert.Equal(1L, await AuditAsync(x.Id, "clocks.template.created", EntityIds(view)));

        var read = await R2.OkJsonAsync(await x.Admin.GetAsync($"{Base}/{id}"));
        Assert.Equal(code, (string?)read["code"]);
        Assert.Equal(1, (int)read["current"]!["version"]!);

        var list = await R2.OkJsonAsync(await x.Admin.GetAsync($"{Base}?includeRetired=false"));
        var row = list["items"]!.AsArray().Single(i => (string?)i!["code"] == code)!;
        Assert.Equal(id, IdOf(row));
        Assert.Equal(1, (int)row["currentVersion"]!);
        Assert.Equal(30, (int)row["length"]!);
        Assert.Equal("days", (string?)row["unit"]);
    }

    // ============================================================================ CT2 publish a version (PEN-01-AC9 template level, PMS-21-AC5)

    [Fact] // PEN-01-AC9 / CT2: publishing version 2 (45 days) keeps version 1 immutable, closes it the day before v2 starts, audits versioned with both versions; Get returns both with their ranges
    public async Task PEN01_AC9_GivenActiveTemplate_WhenVersion2Published_ThenBothVersionsWithRangesAndVersionedAudited()
    {
        var x = await OrgAsync("r4-clk-ver");
        var created = await CreateOkAsync(x.Admin, Create(NewCode(), Version(30, effectiveFrom: x.Today)));
        var id = IdOf(created);
        var v2From = x.Today.AddDays(14);

        var published = await R2.OkJsonAsync(await x.Admin.PostAsync($"{Base}/{id}/versions", new Dictionary<string, object?>
        {
            ["version"] = Version(45, effectiveFrom: v2From), ["reason"] = "Customer procedure revision B", ["rowVersion"] = (int)created["rowVersion"]!,
        }));
        Assert.Equal(2, (int)published["current"]!["version"]!);

        var view = await R2.OkJsonAsync(await x.Admin.GetAsync($"{Base}/{id}"));
        Assert.Equal(2, view["versions"]!.AsArray().Count);
        var v1 = VersionNo(view, 1);
        var v2 = VersionNo(view, 2);
        Assert.Equal(30, (int)v1["length"]!); // immutable
        Assert.Equal(45, (int)v2["length"]!);
        Assert.Equal(x.Today, ParseDay(v1["effectiveFrom"]));
        Assert.Equal(v2From.AddDays(-1), ParseDay(v1["effectiveTo"]));
        Assert.Equal(v2From, ParseDay(v2["effectiveFrom"]));
        Assert.Null(v2["effectiveTo"]);
        Assert.Equal("active", (string?)view["state"]);

        Assert.Equal(1L, await AuditAsync(x.Id, "clocks.template.versioned", EntityIds(view)));
        var payload = await fx.AsAppAsync(x.Id, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') FROM audit.audit_event WHERE action = 'clocks.template.versioned' AND entity_id = ANY(@ids)
            """, ("ids", EntityIds(view))));
        Assert.Matches(new Regex("\"[A-Za-z_]*[Vv]ersion[A-Za-z_]*\": 1\\b"), payload);
        Assert.Matches(new Regex("\"[A-Za-z_]*[Vv]ersion[A-Za-z_]*\": 2\\b"), payload);
    }

    [Fact] // spec 6.1 "not permitted" / PEN-01-AC9: a published version cannot be edited: PUT always answers 409 clk_invalid_transition, nothing changes, no audit
    public async Task PEN01_AC9_GivenPublishedVersion_WhenPut_Then409InvalidTransitionAndUnchanged()
    {
        var x = await OrgAsync("r4-clk-put");
        var created = await CreateOkAsync(x.Admin, Create(NewCode(), Version(30, effectiveFrom: x.Today)));
        var id = IdOf(created);
        var auditBefore = await ClockAuditAsync(x.Id);

        var res = await x.Admin.PutAsync($"{Base}/{id}/versions/1", new Dictionary<string, object?>
        {
            ["version"] = Version(60, effectiveFrom: x.Today), ["reason"] = "Try to edit in place", ["rowVersion"] = (int)created["rowVersion"]!,
        });
        await AssertCodeAsync(res, HttpStatusCode.Conflict, "clk_invalid_transition");

        var view = await R2.OkJsonAsync(await x.Admin.GetAsync($"{Base}/{id}"));
        Assert.Equal(30, (int)VersionNo(view, 1)["length"]!);
        Assert.Single(view["versions"]!.AsArray());
        Assert.Equal(auditBefore, await ClockAuditAsync(x.Id));
    }

    // ============================================================================ CT4 retire (PEN-01-AC14 template level)

    [Fact] // CT4 / PEN-01-AC14: retire answers 200 and audits retired; a retired template cannot be versioned, retired again or edited (409 clk_invalid_transition); the default list hides it, includeRetired shows it
    public async Task PEN01_AC14_GivenActiveTemplate_WhenRetired_ThenAuditedAndCannotBeReactivatedOrVersioned()
    {
        var x = await OrgAsync("r4-clk-retire");
        var code = NewCode();
        var created = await CreateOkAsync(x.Admin, Create(code, Version(30, effectiveFrom: x.Today)));
        var id = IdOf(created);

        var retired = await R2.OkJsonAsync(await x.Admin.PostAsync($"{Base}/{id}/retire", new Dictionary<string, object?>
        {
            ["reason"] = "Replaced by a new procedure", ["rowVersion"] = (int)created["rowVersion"]!,
        }));
        Assert.Equal("retired", (string?)retired["state"]);
        Assert.Equal(1L, await AuditAsync(x.Id, "clocks.template.retired", EntityIds(retired)));
        var auditAfterRetire = await ClockAuditAsync(x.Id);

        var rv = (int)retired["rowVersion"]!;
        await AssertCodeAsync(await x.Admin.PostAsync($"{Base}/{id}/versions", new Dictionary<string, object?>
        {
            ["version"] = Version(45, effectiveFrom: x.Today.AddDays(1)), ["reason"] = "Bring it back", ["rowVersion"] = rv,
        }), HttpStatusCode.Conflict, "clk_invalid_transition");
        await AssertCodeAsync(await x.Admin.PostAsync($"{Base}/{id}/retire", new Dictionary<string, object?> { ["reason"] = "Again", ["rowVersion"] = rv }),
            HttpStatusCode.Conflict, "clk_invalid_transition");
        await AssertCodeAsync(await x.Admin.PutAsync($"{Base}/{id}/versions/1", new Dictionary<string, object?>
        {
            ["version"] = Version(45), ["reason"] = "Edit", ["rowVersion"] = rv,
        }), HttpStatusCode.Conflict, "clk_invalid_transition");

        var after = await R2.OkJsonAsync(await x.Admin.GetAsync($"{Base}/{id}"));
        Assert.Equal("retired", (string?)after["state"]);
        Assert.Single(after["versions"]!.AsArray());
        Assert.Equal(auditAfterRetire, await ClockAuditAsync(x.Id));

        var hidden = await R2.OkJsonAsync(await x.Admin.GetAsync($"{Base}?includeRetired=false"));
        Assert.DoesNotContain(hidden["items"]!.AsArray(), i => (string?)i!["code"] == code);
        var all = await R2.OkJsonAsync(await x.Admin.GetAsync($"{Base}?includeRetired=true"));
        Assert.Equal("retired", (string?)all["items"]!.AsArray().Single(i => (string?)i!["code"] == code)!["state"]);
    }

    // ============================================================================ AC12 Try it

    [Fact] // PEN-01-AC12: Try it runs ComputeDue on the server with the site's zone and calendar, returns the due date, the explanation and the notice, and stores nothing (no template row, no audit)
    public async Task PEN01_AC12_GivenUnsavedTemplate_WhenTryIt_ThenDueAndExplanationAndNothingStored()
    {
        var x = await OrgAsync("r4-clk-try");
        var rowsBefore = await TemplateRowsAsync(x.Id);
        var auditBefore = await ClockAuditAsync(x.Id);
        var allAuditBefore = await fx.CountAsync(x.Id, "SELECT count(*) FROM audit.audit_event");

        var result = await R2.OkJsonAsync(await x.Admin.PostAsync($"{Base}/try", new Dictionary<string, object?>
        {
            ["version"] = Version(30), ["siteId"] = x.O.Org.SiteId, ["startLocalDate"] = "2027-03-01", ["secondInputLocalDate"] = null,
        }));

        Assert.Equal(new DateOnly(2027, 3, 31), ParseDay(result["due"])); // PEN-01-AC2 D1
        Assert.Equal(TryNotice, (string?)result["notice"]);
        Assert.Equal("America/Chicago", (string?)result["siteTimeZone"]);
        Assert.Null(result["cap"]);
        Assert.False((bool)result["capWon"]!);
        var lines = result["explanation"]!.AsArray().Select(l => (string?)l).ToList();
        Assert.NotEmpty(lines);
        // the fixture site has no business calendar: Monday to Friday is assumed and said (PK9, E11)
        Assert.True((bool)result["calendarAssumed"]!);
        Assert.Contains(lines, l => l!.Contains("No site calendar; Monday to Friday assumed", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(rowsBefore, await TemplateRowsAsync(x.Id));
        Assert.Equal(auditBefore, await ClockAuditAsync(x.Id));
        Assert.Equal(allAuditBefore, await fx.CountAsync(x.Id, "SELECT count(*) FROM audit.audit_event"));
    }

    [Fact] // PEN-01-AC12 + AC7: Try it with a capped second-input rule uses the second date for the base (F27) and reports the cap; a missing second date is refused naming it, nothing stored
    public async Task PEN01_AC12_GivenCappedSecondInputRule_WhenTryIt_ThenCapReportedAndMissingSecondDateRefused()
    {
        var x = await OrgAsync("r4-clk-try2");
        var rowsBefore = await TemplateRowsAsync(x.Id);
        var capped = Version(30, kind: "capped", capDays: 180, capAnchor: "second_input");

        var c2 = await R2.OkJsonAsync(await x.Admin.PostAsync($"{Base}/try", new Dictionary<string, object?>
        {
            ["version"] = capped, ["siteId"] = x.O.Org.SiteId, ["startLocalDate"] = "2027-01-04", ["secondInputLocalDate"] = "2027-06-20",
        }));
        Assert.Equal(new DateOnly(2027, 7, 3), ParseDay(c2["due"])); // PEN-01-AC7 C2: the cap wins
        Assert.Equal(new DateOnly(2027, 7, 3), ParseDay(c2["cap"]));
        Assert.True((bool)c2["capWon"]!);

        var missing = await x.Admin.PostAsync($"{Base}/try", new Dictionary<string, object?>
        {
            ["version"] = capped, ["siteId"] = x.O.Org.SiteId, ["startLocalDate"] = "2027-01-04", ["secondInputLocalDate"] = null,
        });
        await AssertFieldErrorAsync(missing, "second-input anchor without a second date", "secondInputLocalDate");
        Assert.Equal(rowsBefore, await TemplateRowsAsync(x.Id));
    }

    // ============================================================================ AC10 refusals

    [Fact] // spec 6.1: a duplicate code in the organization answers 409 clk_code_taken; one template keeps the code; one created audit
    public async Task PEN01_GivenExistingCode_WhenCreatingAgain_Then409CodeTaken()
    {
        var x = await OrgAsync("r4-clk-dup");
        var code = NewCode();
        var first = await CreateOkAsync(x.Admin, Create(code, Version(30, effectiveFrom: x.Today)));
        var auditBefore = await ClockAuditAsync(x.Id);

        await AssertCodeAsync(await x.Admin.PostAsync(Base, Create(code, Version(45, effectiveFrom: x.Today))), HttpStatusCode.Conflict, "clk_code_taken");

        Assert.Equal(1L, await fx.CountAsync(x.Id, "SELECT count(*) FROM app.clock_template WHERE code = @c", ("c", code)));
        Assert.Equal(auditBefore, await ClockAuditAsync(x.Id));
        Assert.Equal(1L, await AuditAsync(x.Id, "clocks.template.created", EntityIds(first)));
    }

    public static TheoryData<string, string, string[]> InvalidRules => new()
    {
        // case, body shape key (see Body), accepted field names
        { "length 0", "length0", ["length"] },
        { "negative length", "lengthNegative", ["length"] },
        { "length above the rule-data maximum 3660", "lengthAboveMax", ["length"] },
        { "unknown unit", "unitUnknown", ["unit"] },
        { "unknown kind", "kindUnknown", ["kind"] },
        { "unknown roll", "rollUnknown", ["roll"] },
        { "fixed month 13", "month13", ["fixedMonth"] },
        { "fixed 31 February", "feb31", ["fixedDay", "fixedMonth"] },
        { "capped without cap_days", "cappedNoCap", ["capDays"] },
        { "regulated without a citation", "regulatedNoCitation", ["citation"] },
    };

    private static Dictionary<string, object?> Body(string shape, string code) => shape switch
    {
        "length0" => Create(code, Version(0)),
        "lengthNegative" => Create(code, Version(-5)),
        "lengthAboveMax" => Create(code, Version(3661)),
        "unitUnknown" => Create(code, Version(30, unit: "weeks")),
        "kindUnknown" => Create(code, Version(30, kind: "hours")),
        "rollUnknown" => Create(code, Version(30, roll: "sideways")),
        "month13" => Create(code, Version(1, kind: "fixed_date", fixedMonth: 13, fixedDay: 1)),
        "feb31" => Create(code, Version(1, kind: "fixed_date", fixedMonth: 2, fixedDay: 31)),
        "cappedNoCap" => Create(code, Version(30, kind: "capped", capDays: null)),
        "regulatedNoCitation" => Create(code, Version(30, citation: null), regulated: true),
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    [Theory] // PEN-01-AC10 / E10: each invalid template is refused with an inline message naming the field; nothing stored; no audit
    [MemberData(nameof(InvalidRules))]
    public async Task PEN01_AC10_GivenInvalidTemplate_WhenCreating_ThenFieldErrorNothingStoredNoAudit(string label, string shape, string[] fields)
    {
        var x = await OrgAsync("r4-clk-invalid");
        var code = NewCode();
        var auditBefore = await ClockAuditAsync(x.Id);

        await AssertFieldErrorAsync(await x.Admin.PostAsync(Base, Body(shape, code)), label, fields);

        Assert.Equal(0L, await fx.CountAsync(x.Id, "SELECT count(*) FROM app.clock_template WHERE code = @c", ("c", code)));
        Assert.Equal(auditBefore, await ClockAuditAsync(x.Id));
    }

    [Fact] // PEN-01-AC10 boundary control: length exactly at the rule-data maximum (3660) is accepted
    public async Task PEN01_AC10_GivenLengthAtMaximum_WhenCreating_ThenAccepted()
    {
        var x = await OrgAsync("r4-clk-invalid");
        var view = await CreateOkAsync(x.Admin, Create(NewCode(), Version(3660, effectiveFrom: x.Today)));
        Assert.Equal(3660, (int)view["current"]!["length"]!);
    }

    [Fact] // checklist floor: a malformed body (no version) is refused, nothing stored, no audit
    public async Task PEN01_GivenCreateWithoutVersion_WhenPosted_ThenRefusedNothingStored()
    {
        var x = await OrgAsync("r4-clk-invalid");
        var code = NewCode();
        var auditBefore = await ClockAuditAsync(x.Id);
        var body = Create(code, Version(30));
        body.Remove("version");

        var res = await x.Admin.PostAsync(Base, body);
        Assert.True(res.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest, $"expected 400/422, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await fx.CountAsync(x.Id, "SELECT count(*) FROM app.clock_template WHERE code = @c", ("c", code)));
        Assert.Equal(auditBefore, await ClockAuditAsync(x.Id));
    }

    // ============================================================================ AC13 permission and tenant isolation (PMS-21-AC7)

    [Fact] // PEN-01-AC13 / PMS-21-AC7: a Planner (clocks.view only) reads but posting a template or a version answers 403 and writes nothing
    public async Task PEN01_AC13_GivenPlannerWithClocksViewOnly_WhenPosting_Then403AndNoAudit()
    {
        var x = await OrgAsync("r4-clk-perm");
        var template = await CreateOkAsync(x.Admin, Create(NewCode(), Version(30, effectiveFrom: x.Today)));
        var id = IdOf(template);
        var planner = await UserAsync(x.O, BaselineRoles.Planner, "planner");
        var auditBefore = await ClockAuditAsync(x.Id);
        var rowsBefore = await TemplateRowsAsync(x.Id);

        await R2.OkJsonAsync(await planner.GetAsync($"{Base}?includeRetired=false")); // clocks.view reads
        await R2.OkJsonAsync(await planner.GetAsync($"{Base}/{id}"));

        var code = NewCode();
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await planner.PostAsync(Base, Create(code, Version(30))));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await planner.PostAsync($"{Base}/{id}/versions", new Dictionary<string, object?>
        {
            ["version"] = Version(45, effectiveFrom: x.Today.AddDays(7)), ["reason"] = "Planner tries", ["rowVersion"] = (int)template["rowVersion"]!,
        }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await planner.PostAsync($"{Base}/{id}/retire", new Dictionary<string, object?>
        {
            ["reason"] = "Planner tries", ["rowVersion"] = (int)template["rowVersion"]!,
        }));

        Assert.Equal(auditBefore, await ClockAuditAsync(x.Id));
        Assert.Equal(rowsBefore, await TemplateRowsAsync(x.Id));
    }

    [Fact] // PEN-01-AC13: a user without the clocks area (Requester) gets 403 on the list and the read
    public async Task PEN01_AC13_GivenRequesterWithoutClocksArea_WhenOpeningList_Then403()
    {
        var x = await OrgAsync("r4-clk-perm");
        var template = await CreateOkAsync(x.Admin, Create(NewCode(), Version(30, effectiveFrom: x.Today)));
        var requester = await UserAsync(x.O, BaselineRoles.Requester, "requester");

        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await requester.GetAsync($"{Base}?includeRetired=false"));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await requester.GetAsync($"{Base}/{IdOf(template)}"));
    }

    [Fact] // PEN-01-AC13 / PMS-21-AC7: an administrator of organization B gets 404 for organization A's template (read, version, retire, edit) and nothing is written in either organization; control: A's administrator reads it
    public async Task PEN01_AC13_GivenOtherOrganization_WhenAccessingTemplate_Then404AndNothingWritten()
    {
        var a = await OrgAsync("r4-clk-iso-a");
        var b = await OrgAsync("r4-clk-iso-b");
        var template = await CreateOkAsync(a.Admin, Create(NewCode(), Version(30, effectiveFrom: a.Today)));
        var id = IdOf(template);
        var aAudit = await ClockAuditAsync(a.Id);
        var bAudit = await ClockAuditAsync(b.Id);

        await R2.OkJsonAsync(await a.Admin.GetAsync($"{Base}/{id}")); // negative control: the id is real
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await b.Admin.GetAsync($"{Base}/{id}"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await b.Admin.PostAsync($"{Base}/{id}/versions", new Dictionary<string, object?>
        {
            ["version"] = Version(45, effectiveFrom: b.Today.AddDays(7)), ["reason"] = "Cross-org", ["rowVersion"] = (int)template["rowVersion"]!,
        }));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await b.Admin.PostAsync($"{Base}/{id}/retire", new Dictionary<string, object?>
        {
            ["reason"] = "Cross-org", ["rowVersion"] = (int)template["rowVersion"]!,
        }));
        var put = await b.Admin.PutAsync($"{Base}/{id}/versions/1", new Dictionary<string, object?> { ["version"] = Version(45), ["reason"] = "Cross-org", ["rowVersion"] = 1 });
        Assert.True(put.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict, $"cross-org PUT: expected 404 (or the blanket 409), got {(int)put.StatusCode}");

        var bList = await R2.OkJsonAsync(await b.Admin.GetAsync($"{Base}?includeRetired=true"));
        Assert.DoesNotContain(bList["items"]!.AsArray(), i => (string?)i!["id"] == id.ToString());
        Assert.Equal(aAudit, await ClockAuditAsync(a.Id));
        Assert.Equal(bAudit, await ClockAuditAsync(b.Id));
        Assert.Equal("active", (string?)(await R2.OkJsonAsync(await a.Admin.GetAsync($"{Base}/{id}")))["state"]);
    }

    [Fact] // checklist floor: every clock template route refuses an unauthenticated call with 401
    public async Task PEN01_GivenNoSession_WhenCallingClockTemplateRoutes_Then401()
    {
        var x = await OrgAsync("r4-clk-perm");
        var id = IdOf(await CreateOkAsync(x.Admin, Create(NewCode(), Version(30, effectiveFrom: x.Today))));
        var anon = new ApiClient(fx.Api);

        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync($"{Base}?includeRetired=false"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync($"{Base}/{id}"));
        // the GETs gave the anonymous client its XSRF cookie, so the POSTs below pass the CSRF check and reach authentication
        Assert.True(anon.HasCookie("XSRF-TOKEN"), "control: the anonymous client holds the XSRF cookie");
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync(Base, Create(NewCode(), Version(30))));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync($"{Base}/{id}/versions", new Dictionary<string, object?> { ["version"] = Version(45), ["reason"] = "x", ["rowVersion"] = 1 }));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync($"{Base}/{id}/retire", new Dictionary<string, object?> { ["reason"] = "x", ["rowVersion"] = 1 }));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync($"{Base}/try", new Dictionary<string, object?>
        {
            ["version"] = Version(30), ["siteId"] = x.O.Org.SiteId, ["startLocalDate"] = "2027-03-01", ["secondInputLocalDate"] = null,
        }));
    }
}
