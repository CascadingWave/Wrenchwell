using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run3.R6aQa;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 review fix round 1 (QA qa9, red first; fix items from Runs/Run7/work/fixitems_r1a.txt). Each test owns its organization; rows are
/// planted by SQL as the superuser (setup only); synthetic data only. Seams assumed (Developer confirms or rules):
/// - item 1: the calibration export passes its RuleLookup to ExportPlan.StreamAsync, so the re-opened read transaction carries the
///   transaction-local statement_timeout of reporting.query timeout_seconds (observed with current_setting in that transaction).
/// - item 2: POST /work-orders/settings/closeout/{draftId}/approve runs the SaveAsync range check on the draft's values: 422 with the field
///   error of the SaveAsync names (reopenWindowDays 1-365, failureFieldsMax 1-6, lowRiskExcludedRankMax >= 1); the draft stays draft.
/// - item 3: approving a draft whose version is lower than the newest APPROVED organization version of workorders.closeout is 409; the draft
///   stays draft.
/// - item 4 (ruling RS): POST /rules/versions/{id}/approve refuses a draft of workorders.closeout with 409 (ConflictException, the
///   RulesService refusal style) or 422, the message naming the closeout settings route ("closeout"); the closeout route still approves a
///   generic-route draft. Run7/CloseoutSettingsApprovalTests CO_R7_3_AC5 is amended to expect the refusal (disclosed in that file).
/// - item 15: the per-link ceiling check and the insert serialise per link (two uploads started together never both pass); the loser is
///   429 intake_upload_limit.
/// - item 19 (ruling RS): the nine organization-wide records write routes answer 403 to records.administer / records.approve held at one
///   site only (AllSitesFilter) and keep working for an all-sites holder.
/// - item 22: a work_request purge whose definer function deletes fewer rows than the candidate count is 409 (ConflictException) telling the
///   person to run the preview again; nothing is purged (the transaction rolls back).
/// </summary>
public sealed class FixR1Tests(TestDatabase fx)
{
    private static string G6() => Guid.NewGuid().ToString("N")[..6];

    private static async Task StatusIsAsync(HttpResponseMessage res, int status, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == status, $"{what}: expected {status}, got {(int)res.StatusCode}: {text}");
    }

    private static async Task Ok2xxAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode is >= 200 and < 300, $"{what}: expected 2xx, got {(int)res.StatusCode}: {text}");
    }

    // ================================================================================================ item 1 (CO-R7-2, behaviour)

    /// <summary>Runs <paramref name="work"/> as <paramref name="user"/> inside <paramref name="org"/>'s tenant scope (ExportSnapshotTests.AsUserAsync).</summary>
    private async Task<T> AsUserAsync<T>(Guid org, Guid user, Func<IServiceProvider, AppDbContext, Task<T>> work)
    {
        await using var scope = fx.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        sp.GetRequiredService<ActorContext>().SetUser(org, user, "QA exporter", null);
        var db = sp.GetRequiredService<AppDbContext>();
        await db.BeginTenantScopeAsync(org);
        try
        {
            var result = await work(sp, db);
            if (db.InTenantScope) await db.CommitTenantScopeAsync();
            return result;
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>Setup only: an approved organization version of <paramref name="set"/> with one number value (ExportSnapshotTests.OrgRuleAsync).</summary>
    private Task OrgRuleAsync(WoQa.Ctx x, string set, string key, decimal value) =>
        fx.SuperExecWithoutTriggersAsync("""
            WITH s AS (
              INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
              VALUES (@o, uuidv7(), @n, (SELECT coalesce(max(version), 0) + 1 FROM rules.rule_set WHERE org_id = @o AND name = @n), 'QA R7 fix1 rule (synthetic)',
                      current_date - 1, 'approved', @a2, now(), @a, @a)
              RETURNING id)
            INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, citation, effective_from, created_by, updated_by)
            SELECT @o, uuidv7(), s.id, @k, 'number', @v, 'QA R7 fix1 rule (synthetic)', current_date - 1, @a, @a FROM s
            """, ("o", x.Org), ("n", set), ("k", key), ("v", value), ("a", x.O.Org.AdminId), ("a2", x.O.Admin2Id));

    [Fact] // fix item 1 (CO-R7-2 MEDIUM, behaviour): with reporting.query timeout_seconds 1, the calibration export's streamed read runs under a 1 s statement timeout (RED today: the default, the caller passes no rules)
    public async Task FIX1_1_GivenTimeoutRule_WhenCalibrationExported_ThenStreamedReadUnderStatementTimeout()
    {
        var x = await WoQa.SetupAsync(fx, "r7-fix1-cal-" + G6());
        await OrgRuleAsync(x, ExportPlan.QueryRuleSet, ExportPlan.TimeoutSeconds, 1);
        string defaultTimeout;
        await using (var app = await fx.OpenAsync(DbRole.App))
        {
            defaultTimeout = await Sql.ScalarAsync<string>(app, "SELECT current_setting('statement_timeout')");
        }

        Assert.NotEqual("1s", defaultTimeout); // control: the default is not the rule's value

        var (during, rows) = await AsUserAsync(x.Org, x.O.Org.AdminId, async (sp, db) =>
        {
            var file = await sp.GetRequiredService<CalibrationService>().ExportCsvAsync(null, null, null, null, CancellationToken.None);
            var setting = await db.Database.SqlQueryRaw<string>("SELECT current_setting('statement_timeout') AS \"Value\"").SingleAsync();
            var n = 0;
            await foreach (var _ in file.Rows) n++;
            return (setting, n);
        });

        Assert.True(during == "1s", $"the streamed read of calibration.csv runs under the rule's 1 s statement timeout, but statement_timeout is '{during}' ({rows} rows)");
    }

    // ================================================================================================ items 2, 3, 4 (closeout settings)

    private const string Settings = "/api/v1/work-orders/settings/closeout";
    private const string Closeout = "workorders.closeout";

    private static string Approve(Guid draft) => $"{Settings}/{draft}/approve";

    private sealed record Two(WoQa.Ctx X, ApiClient A, ApiClient B);

    /// <summary>A fresh organization with its approved version 1 of workorders.closeout (reopen 7, fields 6, rank 1) and administrators A and B.</summary>
    private async Task<Two> TwoAdminsAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key + "-" + G6());
        await CloseoutRulesAsync(fx, x, creatorMayVerify: false);
        return new Two(x, x.Admin, await fx.SessionAsync(x.O.Org.Code, x.O.Admin2Email));
    }

    private static async Task<JsonObject> GetAsync(ApiClient c) => await WoQa.OkAsync(await c.GetAsync(Settings), "GET closeout settings");

    private Task<string> StatusAsync(Guid org, Guid set) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM rules.rule_set WHERE id = @s", ("s", set)));

    /// <summary>
    /// Setup only: the next organization version of workorders.closeout, drafted by administrator A (status draft) or approved by B, starting
    /// <paramref name="from"/>, with the given number values (a key it does not carry keeps the value in force).
    /// </summary>
    private async Task<Guid> PlantAsync(WoQa.Ctx x, bool approved, DateOnly from, params (string Key, decimal Value, string Unit)[] values)
    {
        var id = Guid.CreateVersion7();
        var sql = approved
            ? """
              INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
              VALUES (@o, @id, @n, (SELECT coalesce(max(version), 0) + 1 FROM rules.rule_set WHERE org_id = @o AND name = @n), 'QA R7 fix1 planted (synthetic)', @f,
                      'approved', @b, now(), @a, @a)
              """
            : """
              INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, created_by, updated_by)
              VALUES (@o, @id, @n, (SELECT coalesce(max(version), 0) + 1 FROM rules.rule_set WHERE org_id = @o AND name = @n), 'QA R7 fix1 planted (synthetic)', @f,
                      'draft', @a, @a)
              """;
        await fx.SuperExecWithoutTriggersAsync(sql, ("o", x.Org), ("id", id), ("n", Closeout), ("f", from), ("a", x.O.Org.AdminId), ("b", x.O.Admin2Id));
        foreach (var (key, value, unit) in values)
        {
            await fx.SuperExecWithoutTriggersAsync("""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
                VALUES (@o, uuidv7(), @s, @k, 'number', @v, @u, 'QA R7 fix1 planted (synthetic)', @f, @a, @a)
                """, ("o", x.Org), ("s", id), ("k", key), ("v", value), ("u", unit), ("f", from), ("a", x.O.Org.AdminId));
        }

        return id;
    }

    [Theory] // fix item 2 (LOW): a draft (planted by SQL, drafted by A) with an out-of-range value is refused at approval by B with 422 on that field; it stays draft and nothing changes (RED today: approved, the value in force)
    [InlineData(KeyReopenWindow, 400, "days", "reopenWindowDays")]
    [InlineData(KeyReopenWindow, 0, "days", "reopenWindowDays")]
    [InlineData(KeyFailureFieldsMax, 7, "fields", "failureFieldsMax")]
    [InlineData(KeyFailureFieldsMax, 0, "fields", "failureFieldsMax")]
    [InlineData(KeyLowRiskRank, 0, "rank", "lowRiskExcludedRankMax")]
    public async Task FIX1_2_GivenDraftWithOutOfRangeValue_WhenSecondAdministratorApproves_Then422AndDraftStaysOpen(string key, int value, string unit, string field)
    {
        var t = await TwoAdminsAsync("r7-fix1-i2");
        var x = t.X;
        var before = await GetAsync(t.A);
        var draft = await PlantAsync(x, approved: false, await fx.TodayAsync(x.Org), (key, value, unit));

        await WoQa.FieldErrorAsync(await t.B.PostAsync(Approve(draft), new { }), field, $"approving a draft with {key} = {value}");

        Assert.Equal("draft", await StatusAsync(x.Org, draft));
        var after = await GetAsync(t.A);
        foreach (var f in new[] { "reopenWindowDays", "failureFieldsMax", "lowRiskExcludedRankMax", "version" }) Assert.Equal((int)before[f]!, (int)after[f]!);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.closeout.settings_updated'"));
    }

    [Fact] // fix item 2 sibling: a planted draft with in-range values (reopen 30, fields 1, rank 2) is approved by B and takes effect
    public async Task FIX1_2_GivenDraftWithValidValues_WhenSecondAdministratorApproves_ThenApprovedAndInForce()
    {
        var t = await TwoAdminsAsync("r7-fix1-i2ok");
        var x = t.X;
        var draft = await PlantAsync(x, approved: false, await fx.TodayAsync(x.Org), (KeyReopenWindow, 30m, "days"), (KeyFailureFieldsMax, 1m, "fields"), (KeyLowRiskRank, 2m, "rank"));

        await Ok2xxAsync(await t.B.PostAsync(Approve(draft), new { }), "B approves the valid draft");

        Assert.Equal("approved", await StatusAsync(x.Org, draft));
        var view = await GetAsync(t.A);
        Assert.Equal(30, (int)view["reopenWindowDays"]!);
        Assert.Equal(1, (int)view["failureFieldsMax"]!);
        Assert.Equal(2, (int)view["lowRiskExcludedRankMax"]!);
    }

    [Fact] // fix item 3 (LOW): a draft (version 2) older than the newest approved version (3) is refused at approval with 409 and stays draft; the in-force version 3 is not superseded (RED today: version 2 approved, version 3 superseded: a roll-back)
    public async Task FIX1_3_GivenDraftOlderThanNewestApprovedVersion_WhenApproved_Then409AndNoRollBack()
    {
        var t = await TwoAdminsAsync("r7-fix1-i3");
        var x = t.X;
        var today = await fx.TodayAsync(x.Org);
        var old = await PlantAsync(x, approved: false, today, (KeyReopenWindow, 14m, "days"));
        var newer = await PlantAsync(x, approved: true, today, (KeyReopenWindow, 21m, "days"));
        Assert.Equal(21, (int)(await GetAsync(t.A))["reopenWindowDays"]!); // control: version 3 is in force

        await StatusIsAsync(await t.B.PostAsync(Approve(old), new { }), 409, "approving draft version 2 while version 3 is approved");

        Assert.Equal("draft", await StatusAsync(x.Org, old));
        Assert.Equal("approved", await StatusAsync(x.Org, newer));
        Assert.Equal(21, (int)(await GetAsync(t.A))["reopenWindowDays"]!);
    }

    [Fact] // fix item 3 sibling: the newest draft (version 3, above the approved version 2) is approved and takes effect
    public async Task FIX1_3_GivenNewestDraftAboveApprovedVersion_WhenApproved_ThenInForce()
    {
        var t = await TwoAdminsAsync("r7-fix1-i3ok");
        var x = t.X;
        var today = await fx.TodayAsync(x.Org);
        await PlantAsync(x, approved: true, today, (KeyReopenWindow, 21m, "days"));
        var draft = await PlantAsync(x, approved: false, today, (KeyReopenWindow, 28m, "days"));

        await Ok2xxAsync(await t.B.PostAsync(Approve(draft), new { }), "B approves the newest draft");

        Assert.Equal("approved", await StatusAsync(x.Org, draft));
        Assert.Equal(28, (int)(await GetAsync(t.A))["reopenWindowDays"]!);
    }

    [Fact] // fix item 4 (ruling RS): the generic route POST /rules/versions/{id}/approve refuses a draft of workorders.closeout (409 or 422) with a message pointing to the closeout settings route; the draft stays draft and nothing takes effect (RED today: 204, approved)
    public async Task FIX1_4_GivenCloseoutDraft_WhenApprovedThroughGenericRulesRoute_ThenRefusedAndDraftStaysOpen()
    {
        var t = await TwoAdminsAsync("r7-fix1-i4");
        var x = t.X;
        await WoQa.OkAsync(await t.A.PutAsync(Settings, new
        {
            reopenWindowDays = 25, verifierMayBeCreator = false, failureFieldsMax = 6, lowRiskExcludedRankMax = 1, effectiveFrom = await fx.TodayAsync(x.Org),
            rowVersion = (int?)(await GetAsync(t.A))["rowVersion"] ?? 0,
        }), "A drafts through the closeout route");
        var draft = Guid.Parse((await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string?>(c,
            "SELECT id::text FROM rules.rule_set WHERE name = 'workorders.closeout' AND status = 'draft' ORDER BY version DESC LIMIT 1")))!);

        var res = await t.B.PostAsync($"/api/v1/rules/versions/{draft}/approve", new { });
        var text = await res.Content.ReadAsStringAsync();

        Assert.True((int)res.StatusCode is 409 or 422, $"the generic route refuses a workorders.closeout draft (409 or 422), got {(int)res.StatusCode}: {text}");
        Assert.Contains("closeout", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("draft", await StatusAsync(x.Org, draft));
        Assert.Equal(7, (int)(await GetAsync(t.A))["reopenWindowDays"]!);
    }

    [Fact] // fix item 4 sibling (amended by the Developer in review fix round 2, item 28, disclosed): the generic drafts route refuses a workorders.closeout draft
    public async Task FIX1_4_GivenGenericRouteDraft_WhenDrafted_ThenRefusedSinceFixRound2()
    {
        var t = await TwoAdminsAsync("r7-fix1-i4ok");
        var x = t.X;
        var generic = await t.A.PostAsync("/api/v1/rules/drafts", new
        {
            name = Closeout, effectiveFrom = await fx.TodayAsync(x.Org), sourceCitation = "QA R7 fix1 generic closeout draft",
            values = new object[]
            {
                new { key = KeyReopenWindow, number = 20m, unit = "days" }, new { key = KeyFailureFieldsMax, number = 6m, unit = "fields" },
                new { key = KeyLowRiskRank, number = 1m, unit = "rank" }, new { key = KeyCreatorMayVerify, @bool = false },
            },
        });
        // Developer, review fix round 2 item 28 (disclosed edit): the generic drafts route now refuses workorders.closeout, so no
        // unvalidated draft can be made there; the settings stay as they were
        var text = await generic.Content.ReadAsStringAsync();
        Assert.True((int)generic.StatusCode == 422, $"the generic drafts route refuses workorders.closeout (422), got {(int)generic.StatusCode}: {text}");
        Assert.Contains("closeout", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(7, (int)(await GetAsync(t.A))["reopenWindowDays"]!);
    }

    // ================================================================================================ item 15 (CO-R7-14 per-link ceiling concurrency)

    private const string UploadLimitCode = "intake_upload_limit";
    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _hold;

    /// <summary>The Development host with the holding scanner and simulated client addresses (R2aPublicIntakeTests.HoldHost).</summary>
    private WebApplicationFactory<Program> HoldHost()
    {
        lock (HostGate)
        {
            _ = fx.Api;
            return _hold ??= fx.Api.WithWebHostBuilder(b =>
            {
                b.UseSetting("Files:AnonymousScanner", "hold");
                b.ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?> { ["Files:AnonymousScanner"] = "hold" }));
                b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, AddressFilter>());
            });
        }
    }

    private sealed class AddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(R6.RemoteIpHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    private static Task<HttpResponseMessage> UploadAsync(ApiClient c, string token, string formToken, byte[] bytes, string fileName)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
        content.Add(file, "file", fileName);
        content.Add(new StringContent(formToken), "formToken");
        return c.SendAsync(HttpMethod.Post, $"{RqQa.Public}/intake/{token}/attachments", content);
    }

    [Fact] // fix item 15 (LOW, CO-R7-14): photo ceiling 2 with 1 unsubmitted photo on the link; two uploads on two forms started together: exactly one 201 and one 429 intake_upload_limit, in each of 10 rounds (RED today: read-then-insert with no lock, both accepted)
    public async Task FIX1_15_GivenLinkOnePhotoBelowCeiling_WhenTwoUploadsStartTogether_ThenExactlyOneAccepted()
    {
        const int rounds = 10;
        var key = "r7-fix1-i15-" + G6();
        var r = await RqQa.SetupAsync(fx, key);
        var setId = Guid.CreateVersion7();
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, @id, 'requests.intake', 1, 'QA R7 fix1 intake upload ceiling (synthetic)', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", r.Org), ("id", setId), ("a", r.O.Admin2Id), ("c", r.O.Org.AdminId));
        foreach (var (k, v, u) in new[] { ("intake.max_unsubmitted_photos_per_link", 2m, "photos"), ("intake.max_unsubmitted_mb_per_link", 100m, "MB") })
        {
            await fx.SuperExecAsync("""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
                VALUES (@o, uuidv7(), @s, @k, 'number', @v, @u, 'QA R7 fix1 intake upload ceiling (synthetic)', current_date - 1, @c, @c)
                """, ("o", r.Org), ("s", setId), ("k", k), ("v", v), ("u", u), ("c", r.O.Org.AdminId));
        }

        var x = await Tq.SetupAsync(fx, key);
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var host = HoldHost();
        var photo = Images.Jpeg(withExif: false);
        var outcomes = new List<string>();

        for (var round = 1; round <= rounds; round++)
        {
            var c0 = RqQa.PublicClient(fx, host);
            var f0 = await RqQa.FormAsync(c0, link.Token);
            await StatusIsAsync(await UploadAsync(c0, link.Token, f0.FormToken, photo, "first.jpg"), 201, $"round {round}: the photo below the ceiling");
            var c1 = RqQa.PublicClient(fx, host);
            var c2 = RqQa.PublicClient(fx, host);
            var f1 = await RqQa.FormAsync(c1, link.Token);
            var f2 = await RqQa.FormAsync(c2, link.Token);

            using var barrier = new Barrier(2);
            Task<HttpResponseMessage> Go(ApiClient c, RqQa.Form f) => Task.Run(async () =>
            {
                barrier.SignalAndWait(TimeSpan.FromSeconds(30));
                return await UploadAsync(c, link.Token, f.FormToken, photo, "race.jpg");
            });

            var results = await Task.WhenAll(Go(c1, f1), Go(c2, f2));
            var codes = new List<string>();
            foreach (var res in results)
            {
                var text = await res.Content.ReadAsStringAsync();
                var code = res.StatusCode == HttpStatusCode.TooManyRequests ? (string?)(JsonNode.Parse(text) as JsonObject)?["code"] : null;
                codes.Add($"{(int)res.StatusCode}{(code is null ? string.Empty : " " + code)}");
            }

            outcomes.Add($"round {round}: {string.Join(" + ", codes.Order(StringComparer.Ordinal))}");

            // setup between rounds: every photo so far leaves the rolling token window, so the next round starts again at 0 of 2
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.file_object SET created_at = now() - interval '3 days' WHERE org_id = @o", ("o", x.Org));
        }

        var expected = $"201 + 429 {UploadLimitCode}";
        var wrong = outcomes.Where(o => !o.EndsWith(": " + expected, StringComparison.Ordinal)).ToList();
        Assert.True(wrong.Count == 0, $"each round must accept exactly one of the two simultaneous uploads ({expected}); wrong rounds: {string.Join("; ", wrong)}");
    }

    // ================================================================================================ item 19 (ruling RS, records write routes)

    private sealed record RecordsOrg(ApprovalOrg O, ApiClient Admin, ApiClient Admin2, ApiClient? Scoped);

    /// <summary>An organization with two sites, its all-sites administrators Ada and Bea, and (optionally) Sid: Administrator limited to the first site.</summary>
    private async Task<RecordsOrg> RecordsOrgAsync(string key, bool scoped)
    {
        var o = await R2.OrgAsync(fx, key + G6());
        await fx.CreateSiteAsync(o.Org.OrgId, "Second Depot", "SD2");
        ApiClient? sid = null;
        if (scoped)
        {
            var email = $"scoped.writer@{o.Org.Code}.test";
            await fx.CreateUserAsync(o.Org.OrgId, "Sid Scoped", email, BaselineRoles.Administrator, [o.Org.SiteId]);
            sid = await fx.SessionAsync(o.Org.Code, email);
        }

        return new RecordsOrg(o, await fx.AdminAsync(o), await fx.Admin2Async(o), sid);
    }

    private static object HoldBody(ApprovalOrg o) => new { scopeKind = "user", scopeRecordId = o.Org.TechId, reason = "QA R7 fix1 hold (synthetic)" };

    private async Task<int> HoldRowVersionAsync(ApiClient c, Guid hold) => (int)(await R2.OkJsonAsync(await c.GetAsync($"/api/v1/records/holds/{hold}")))["rowVersion"]!;

    private async Task<int> PolicyRowVersionAsync(ApiClient c, Guid policy) =>
        (int)(await R2.OkJsonAsync(await c.GetAsync($"/api/v1/records/purge-policies/{policy}")))["policy"]!["rowVersion"]!;

    [Fact] // fix item 19 (ruling RS): an Administrator limited to ONE site (records.administer and records.approve there) gets 403 on each of the nine organization-wide records write routes (RED today: they run org-wide)
    public async Task FIX1_19_GivenRecordsAdministerAtOneSite_WhenCallingOrgWideRecordsWriteRoutes_ThenForbiddenOnEach()
    {
        var x = await RecordsOrgAsync("r7f1rw", scoped: true);
        var s = x.Scoped!;
        var hold = Guid.Parse((string)(await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/holds", HoldBody(x.O))))["id"]!);
        var typeId = await fx.RecordTypeIdAsync(x.O.Org.OrgId, Wrenchwell.Modules.Retention.Contracts.RecordTypes.ExportManifest);
        var policy = Guid.Parse((string)(await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!);
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/records/purge-policies/{policy}/preview", null));
        var holdRv = await HoldRowVersionAsync(x.Admin, hold);
        var policyRv = await PolicyRowVersionAsync(x.Admin, policy);

        var calls = new (string Route, Func<Task<HttpResponseMessage>> Call)[]
        {
            ("POST /records/eligibility/run", () => s.PostAsync("/api/v1/records/eligibility/run", null)),
            ("POST /records/holds", () => s.PostAsync("/api/v1/records/holds", HoldBody(x.O))),
            ("POST /records/holds/{id}/release", () => s.PostAsync($"/api/v1/records/holds/{hold}/release", new { reason = "QA scoped release", rowVersion = holdRv })),
            ("POST /records/purge-policies", () => s.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })),
            ("POST /records/purge-policies/{id}/preview", () => s.PostAsync($"/api/v1/records/purge-policies/{policy}/preview", null)),
            ("POST /records/purge-policies/{id}/approve", () => s.PostAsync($"/api/v1/records/purge-policies/{policy}/approve", new { rowVersion = policyRv })),
            ("POST /records/purge-policies/{id}/execute", () => s.PostAsync($"/api/v1/records/purge-policies/{policy}/execute", null)),
            ("POST /records/purge-policies/{id}/status", () => s.PostAsync($"/api/v1/records/purge-policies/{policy}/status", new { status = "suspended", reason = "QA scoped suspend" })),
            ("POST /records/nightly/run", () => s.PostAsync("/api/v1/records/nightly/run", null)),
        };

        var answered = new List<string>();
        foreach (var (route, call) in calls) answered.Add($"{route} -> {(int)(await call()).StatusCode}");

        Assert.True(answered.All(a => a.EndsWith("-> 403", StringComparison.Ordinal)), "each write route refuses the one-site holder with 403: " + string.Join("; ", answered));
        Assert.Equal(1L, await fx.CountAsync(x.O.Org.OrgId, "SELECT count(*) FROM rules.legal_hold WHERE released_at IS NULL"));
        Assert.Equal("draft", await fx.AsAppAsync(x.O.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM rules.purge_policy WHERE id = @p", ("p", policy))));
    }

    [Fact] // fix item 19 sibling: the all-sites administrators still use every one of the nine routes (eligibility, nightly, hold place and release, purge-policy create, preview, approve, execute, status)
    public async Task FIX1_19_GivenAllSitesHolders_WhenCallingOrgWideRecordsWriteRoutes_ThenEachWorks()
    {
        var x = await RecordsOrgAsync("r7f1ra", scoped: false);
        await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/eligibility/run", null));
        await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/nightly/run", null));
        var hold = Guid.Parse((string)(await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/holds", HoldBody(x.O))))["id"]!);
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await x.Admin2.PostAsync($"/api/v1/records/holds/{hold}/release",
            new { reason = "QA all-sites release", rowVersion = await HoldRowVersionAsync(x.Admin2, hold) }));
        var typeId = await fx.RecordTypeIdAsync(x.O.Org.OrgId, Wrenchwell.Modules.Retention.Contracts.RecordTypes.ExportManifest);
        var policy = Guid.Parse((string)(await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!);
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/records/purge-policies/{policy}/preview", null));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await x.Admin2.PostAsync($"/api/v1/records/purge-policies/{policy}/approve",
            new { rowVersion = await PolicyRowVersionAsync(x.Admin2, policy) }));
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/records/purge-policies/{policy}/execute", null));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await x.Admin.PostAsync($"/api/v1/records/purge-policies/{policy}/status",
            new { status = "suspended", reason = "QA all-sites suspend" }));
    }

    // ================================================================================================ item 22 (RetentionService short delete count)

    private static readonly string[] RequestFamily =
        ["app.comment", "app.contact_mail_outbox", "app.request_attachment", "app.request_contact", "app.request_status_history", "app.work_request"];

    private static string KeyColumn(string table) => table switch
    {
        "app.work_request" => "id",
        "app.comment" => "subject_id",
        _ => "request_id",
    };

    [Fact] // fix item 22 (LOW): two expired spam requests previewed and approved for purge; one request row disappears before execute (its stamp stays a candidate), so the definer function deletes 1 of 2: 409 with a run-the-preview-again message, nothing purged (RED today: 500 InvalidOperationException)
    public async Task FIX1_22_GivenCandidateGoneBeforeExecute_WhenRequestPurgeExecuted_Then409RunPreviewAgainAndNothingPurged()
    {
        var t = await Tq.SetupAsync(fx, "r7-fix1-i22-" + G6());
        var keep = await Tq.StaffRequestAsync(t);
        var gone = await Tq.StaffRequestAsync(t);
        foreach (var id in new[] { keep, gone })
        {
            await Tq.ActOkAsync(t.Admin, id, "spam", new { reason = "Junk (QA fix1)" });
            await fx.BackdateStampAsync(t.Org, id, new DateOnly(2020, 1, 1));
        }

        await R2.OkJsonAsync(await t.Admin.PostAsync("/api/v1/records/eligibility/run", null));
        var typeId = await fx.AsAppAsync(t.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT record_type_id FROM rules.retention_stamp WHERE record_id = @r", ("r", keep)));
        var policy = (string)(await R2.OkJsonAsync(await t.Admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!;
        var preview = await R2.OkJsonAsync(await t.Admin.PostAsync($"/api/v1/records/purge-policies/{policy}/preview", null));
        Assert.Equal(2, (int)preview["wouldPurge"]!); // control: both requests are candidates
        var draft = await R2.OkJsonAsync(await t.Admin2.GetAsync($"/api/v1/records/purge-policies/{policy}"));
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await t.Admin2.PostAsync($"/api/v1/records/purge-policies/{policy}/approve", new { rowVersion = (int)draft["policy"]!["rowVersion"]! }));
        foreach (var table in RequestFamily) // setup: the request goes between the preview and the execute; its retention stamp stays eligible_kept
        {
            await fx.SuperExecWithoutTriggersAsync($"DELETE FROM {table} WHERE {KeyColumn(table)} = @r", ("r", gone));
        }

        var res = await t.Admin.PostAsync($"/api/v1/records/purge-policies/{policy}/execute", null);
        var text = await res.Content.ReadAsStringAsync();

        Assert.True(res.StatusCode == HttpStatusCode.Conflict, $"a short delete count is a 409 conflict, not a server error; got {(int)res.StatusCode}: {text}");
        // QA qa13 review fix round 2 item 28 (disclosed edit): the 409 no longer tells the admin to run the preview again (the ids are
        // recomputed in the same transaction); the wording is now asserted in FixR2Tests FIX2_28, this test keeps "nothing was purged"
        Assert.Contains("nothing was purged", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await fx.CountAsync(t.Org, "SELECT count(*) FROM app.work_request WHERE id = @r", ("r", keep)));
        Assert.Equal(0L, await fx.CountAsync(t.Org, "SELECT count(*) FROM rules.purge_record WHERE purge_policy_id = @p", ("p", Guid.Parse(policy))));
        Assert.Equal(0L, await fx.CountAsync(t.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'purge.executed'"));
    }
}
