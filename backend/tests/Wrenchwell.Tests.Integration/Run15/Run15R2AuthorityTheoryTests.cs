using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R2 REC-28 (authority checks on every operation; tests only, RC3: the generated theory lives here because it needs the running host),
/// QA. The theory reads the host's EndpointDataSource, keeps every /api/v1 route carrying RequirePermissionAttribute (routes with an alternate
/// permission or the any-of marker are listed apart: a caller holding every other permission holds the alternate), and calls each route as Theo,
/// a person whose role holds EVERY catalog permission except the route's (the harness ends that one role_permission row for the duration of the
/// key's routes, superuser, then restores it), with unknown-id placeholders, an empty JSON body and an operation id. Judge: 403 with exactly one
/// new security.access_denied row whose payload permission is the key, and no other new audit row except the unauthorized-use alert = covered;
/// 400/415/422 (binding fails before authorization) = excluded and listed, at most 5 percent of the routes; anything else = a failure (the
/// route reached its handler without the permission). The judge itself has a planted control (a 200 where a 403 is expected fails). Expected
/// green (tests-only row); a red is a finding for Gate 4 with the route named.
/// </summary>
public sealed class Run15R2AuthorityTheoryTests(TestDatabase fx)
{
    private static readonly Regex Param = new(@"\{(\*{1,2})?([A-Za-z0-9_]+)(\?)?(:[^}]*)?\}", RegexOptions.Compiled);

    public enum Verdict
    {
        Covered,
        Excluded,
        Failed,
    }

    /// <summary>The theory's judge (planted control in REC28_AC2): status and the new rows after the call.</summary>
    public static Verdict Judge(int status, int deniedRowsNamingKey, int otherRows) =>
        status == 403 && deniedRowsNamingKey == 1 && otherRows == 0 ? Verdict.Covered
        : status is 400 or 415 or 422 && deniedRowsNamingKey == 0 && otherRows == 0 ? Verdict.Excluded
        : Verdict.Failed;

    public static string Fill(string raw) => Param.Replace(raw, m =>
    {
        var c = m.Groups[4].Value;
        return c.Contains("guid", StringComparison.Ordinal) ? Guid.CreateVersion7().ToString()
            : c.Contains("int", StringComparison.Ordinal) || c.Contains("long", StringComparison.Ordinal) ? "1"
            : "qa1";
    });

    private static List<(string Key, string Method, string Raw)> PermissionRoutes(IServiceProvider services) =>
        [.. services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } r && r.StartsWith("/api/v1/", StringComparison.Ordinal) && !r.StartsWith("/api/v1/operator", StringComparison.Ordinal))
            .Where(e => e.Metadata.GetMetadata<RequirePermissionAttribute>() is not null && e.Metadata.GetMetadata<AlternatePermissionAttribute>() is null
                        && e.Metadata.GetMetadata<RequireAnyPermissionAttribute>() is null)
            .Select(e =>
            {
                var p = e.Metadata.GetMetadata<RequirePermissionAttribute>()!;
                return ($"{p.Area}.{p.Action}", e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.FirstOrDefault() ?? "GET", e.RoutePattern.RawText!);
            })];

    [Fact] // REC-28-AC1: every /api/v1 permission route answers 403 with one security.access_denied row naming the missing permission when the caller holds every permission but that one; nothing else written; exclusions within 5 percent
    public async Task REC28_AC1_GivenEveryPermissionRoute_WhenCallerLacksOnlyThatPermission_Then403AndOneDenialRow()
    {
        var x = await OrgAsync(fx, "r15-28a1");
        Now = Day16(8);
        var role = await Wrenchwell.Tests.Integration.Run2.CustodyQa.CustomRoleAsync(x.AdminA, "Theory holder", "assets.view");
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.role_permission (org_id, id, role_id, permission_id, effective_from, granted_by, created_by, updated_by)
            SELECT @o, uuidv7(), @r, p.id, '2020-01-01T00:00:00Z', @a, @a, @a FROM platform.permission p
            WHERE NOT EXISTS (SELECT 1 FROM app.role_permission rp WHERE rp.role_id = @r AND rp.permission_id = p.id AND rp.effective_to IS NULL)
            """, ("o", x.Org), ("r", role), ("a", x.AdminAId));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.role_permission SET effective_from = '2020-01-01T00:00:00Z' WHERE role_id = @r", ("r", role)); // the API row starts at the test clock
        var email = $"theo.{Hex(8)}@{x.O.Org.Code}.test";
        await fx.CreateUserWithRoleAsync(x.Org, "Theo Theory " + Hex(4), email, role);
        var theo = await R9Clk.SignInAsync(fx, x.O.Org.Code, email);
        await KeepSessionsAsync(fx, x.Org);
        // Run 15 R6 (disclosed amendment, F1692): R6 took the permission routes past 1200 (1205), and Theo calls every one of them inside one minute
        // on one session; the platform client limit (platform.request_limits, 1200 per 60 s) then answers the last routes 429 before authorization.
        // The theory is about authorization, not the rate limiter (PLT-49 has its own tests): Theo's organization gets its own approved version of
        // the rule set with room for every route (rule data, the R6dClosureTests PLT-49 pattern), and the cached limits are dropped
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, uuidv7(), 'platform.request_limits', 1, 'QA organization limit (REC-28 theory)', DATE '2020-01-01', 'approved', @a, now(), @c, @c)
            """, ("o", x.Org), ("a", x.O.Admin2Id), ("c", x.AdminAId));
        foreach (var (limitKey, value) in new[] { ("http.organization_requests_per_window", 100000), ("http.client_requests_per_window", 100000), ("http.window_seconds", 60), ("idempotency.key_retention_hours", 72) })
        {
            await fx.SuperExecAsync("""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
                SELECT @o, uuidv7(), s.id, @k, 'number', @v, 'requests', 'QA organization limit (REC-28 theory)', DATE '2020-01-01', @c, @c
                FROM rules.rule_set s WHERE s.org_id = @o AND s.name = 'platform.request_limits'
                """, ("o", x.Org), ("k", limitKey), ("v", (decimal)value), ("c", x.AdminAId));
        }

        Host(fx).Services.GetRequiredService<RequestLimitCache>().Forget(x.Org);

        var routes = PermissionRoutes(Host(fx).Services);
        Assert.True(routes.Count >= 200, $"detector control: the permission routes are found ({routes.Count})");
        var failures = new List<string>();
        var excluded = new List<string>();
        foreach (var group in routes.GroupBy(r => r.Key))
        {
            var parts = group.Key.Split('.');
            await fx.SuperExecWithoutTriggersAsync("""
                UPDATE app.role_permission SET effective_to = effective_from + interval '1 second' WHERE role_id = @r AND effective_to IS NULL
                AND permission_id = (SELECT id FROM platform.permission WHERE area = @ar AND action = @ac)
                """, ("r", role), ("ar", parts[0]), ("ac", parts[1]));
            try
            {
                foreach (var (key, method, raw) in group)
                {
                    var seq = await R12SeqAsync(x.Org);
                    var path = Fill(raw);
                    HttpResponseMessage res;
                    try
                    {
                        res = await theo.SendAsync(new HttpMethod(method), path, method == "GET" || method == "DELETE" ? null : new { },
                            requestHeaders: new Dictionary<string, string> { [R9Calc.OpHeader] = Guid.NewGuid().ToString() });
                    }
                    catch (Exception e)
                    {
                        failures.Add($"{method} {raw} [{key}]: threw {e.GetType().Name}");
                        continue;
                    }

                    var rows = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT action, coalesce(new_value->>'permission', '') FROM audit.audit_event WHERE seq > @s", ("s", seq)));
                    var denied = rows.Count(r => r == $"{AccessDenied}|{key}");
                    var other = rows.Count(r => !r.StartsWith(AccessDenied + "|", StringComparison.Ordinal) && !r.StartsWith("security.alert.", StringComparison.Ordinal));
                    switch (Judge((int)res.StatusCode, denied, other))
                    {
                        case Verdict.Excluded:
                            excluded.Add($"{method} {raw} [{key}] {(int)res.StatusCode}");
                            break;
                        case Verdict.Failed:
                            failures.Add($"{method} {raw} [{key}] {(int)res.StatusCode} denied={denied} other={other}");
                            break;
                    }
                }
            }
            finally
            {
                await fx.SuperExecWithoutTriggersAsync("""
                    UPDATE app.role_permission SET effective_to = NULL WHERE role_id = @r AND effective_to = effective_from + interval '1 second'
                    AND permission_id = (SELECT id FROM platform.permission WHERE area = @ar AND action = @ac)
                    """, ("r", role), ("ar", parts[0]), ("ac", parts[1]));
            }
        }

        Assert.True(failures.Count == 0, $"routes reached without their permission ({failures.Count}/{routes.Count}): " + string.Join(" || ", failures.Take(40)));
        Assert.True(excluded.Count * 20 <= routes.Count, $"exclusions over 5 percent ({excluded.Count}/{routes.Count}): " + string.Join(" || ", excluded.Take(40)));
    }

    private Task<long> R12SeqAsync(Guid org) => fx.CountAsync(org, "SELECT coalesce(max(seq), 0) FROM audit.audit_event");

    [Fact] // REC-28-AC2 (negative, planted control): the judge fails a 200 where a 403 is expected, a 403 without its denial row and a 403 that wrote another row; every route permission key exists in the permission catalog (a route with an unknown verb fails)
    public async Task REC28_AC2_GivenPlantedWeakenedHandler_WhenJudged_ThenFailedAndEveryKeyCatalogued()
    {
        Assert.Equal(Verdict.Failed, Judge(200, 0, 1));
        Assert.Equal(Verdict.Failed, Judge(403, 0, 0));
        Assert.Equal(Verdict.Failed, Judge(403, 1, 1));
        Assert.Equal(Verdict.Covered, Judge(403, 1, 0));
        Assert.Equal(Verdict.Excluded, Judge(400, 0, 0));
        var x = await OrgAsync(fx, "r15-28a2");
        var catalog = (await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT area || '.' || action FROM platform.permission"))).ToHashSet(StringComparer.Ordinal);
        var unknown = PermissionRoutes(Host(fx).Services).Select(r => r.Key).Distinct().Where(k => !catalog.Contains(k)).ToList();
        Assert.True(unknown.Count == 0, "route permissions missing from the catalog: " + string.Join(", ", unknown));
        Assert.True(catalog.Contains("pack_records.sign") && catalog.Contains("users.administer"), "detector control: the catalog is read");
    }

    [Fact] // REC-28-AC3: Marcus's signing role is revoked while his screen is open: his signing is refused (403 with a denial row, or 401 when the revoke ended his session; the check runs per request); with the denial audit forced to fail an unrelated denied call answers 500, never a clean 403
    public async Task REC28_AC3_GivenRoleRevokedMidScreen_WhenSigning_ThenRefusedAndDenialFailsClosed()
    {
        var x = await OrgAsync(fx, "r15-28a3");
        Now = Day16(8);
        var marcus = await SignerAsync(fx, x, "Marcus");
        var rec = await SlottedAsync(marcus.Client, x, "R-900");
        var assignment = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.role_assignment WHERE user_id = @u ORDER BY created_at DESC LIMIT 1", ("u", marcus.Id)));
        Assert.True((await x.AdminA.PostAsync($"/api/v1/users/role-assignments/{assignment}/revoke", new { reason = "Moved to the warehouse (QA)" })).IsSuccessStatusCode, "revoke");
        Now = Day16(9);
        var denied = await RowsAsync(fx, x.Org, AccessDenied);
        var res = await SignAsync(fx, marcus, rec, 1, version: 1);
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, $"the signing after the revoke: {(int)res.StatusCode}");
        if (res.StatusCode == HttpStatusCode.Forbidden) Assert.True(await RowsAsync(fx, x.Org, AccessDenied) > denied, "a denial row");
        Assert.Equal(0L, await SigCountAsync(fx, x.Org, rec));
        var failed = await R9Calc.WithAuditRefusedAsync(fx, x.Org, AccessDenied, () => x.SouthTech.GetAsync("/api/v1/users"));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
    }

    [Fact] // REC-28-AC4: Alpha's administrator calls the id-bearing routes in scope with Bravo's ids (pack record, its slots and signatures, user, attestations, step-up draft, credential request): every call the random-id 404 body, nothing written in Bravo; control: the same calls with Alpha ids answer 200
    public async Task REC28_AC4_GivenBravoIds_WhenAlphaCallsIdRoutes_ThenSame404AndControl()
    {
        var a = await Part11Async(fx, "r15-28a4");
        var b = await Part11Async(fx, "r15-28a4b");
        var recA = await SlottedAsync(a.Dana.Client, a.X, "A-1");
        var recB = await SlottedAsync(b.Dana.Client, b.X, "B-1");
        var stepB = R9Calc.Id(await R9Calc.OkAsync(await DraftStepUpAsync(b.X.AdminA, Slotted, await fx.RecordTypeIdAsync(b.X.Org, Slotted), "session_relaxed", "2027-01-19"), "Bravo draft"));
        var reqB = await InsertRequestAsync(fx, b.X.Org, b.Marcus.Id, b.X.AdminAId);
        var seqB = await fx.CountAsync(b.X.Org, "SELECT coalesce(max(seq), 0) FROM audit.audit_event");
        var random = Guid.CreateVersion7();
        var bodies = new List<string>
        {
            await R15.NotFoundAsync(await a.X.AdminA.GetAsync($"{PackRecords}/{recB}"), "record"),
            await R15.NotFoundAsync(await a.X.AdminA.GetAsync($"{PackRecords}/{recB}/signature-slots"), "slots"),
            await R15.NotFoundAsync(await a.X.AdminA.GetAsync($"{PackRecords}/{recB}/signatures"), "signatures"),
            await R15.NotFoundAsync(await a.X.AdminA.GetAsync($"/api/v1/users/{b.Dana.Id}"), "user"),
            await R15.NotFoundAsync(await a.X.AdminA.GetAsync($"/api/v1/users/{b.Dana.Id}/identity-attestations"), "attestations"),
            await R15.NotFoundAsync(await ApproveStepUpAsync(a.X.AdminB, stepB), "step-up approve"),
            await R15.NotFoundAsync(await a.X.AdminA.GetAsync($"{CredReq}/{reqB}"), "credential request"),
        };
        Assert.Equal(await R15.NotFoundAsync(await a.X.AdminA.GetAsync($"{PackRecords}/{random}"), "random"), bodies[0]);
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action NOT LIKE 'security.%'", ("s", seqB)));
        foreach (var path in new[] { $"{PackRecords}/{recA}", $"{PackRecords}/{recA}/signature-slots", $"/api/v1/users/{a.Dana.Id}", $"/api/v1/users/{a.Dana.Id}/identity-attestations" })
            Assert.Equal(HttpStatusCode.OK, (await a.X.AdminA.GetAsync(path)).StatusCode);
    }
}
