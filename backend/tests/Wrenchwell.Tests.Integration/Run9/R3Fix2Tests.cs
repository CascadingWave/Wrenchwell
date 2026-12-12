using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R3-FIX2 (QA, red first): the review items R3d-1 to R3d-5 and the DECISION of r3fix2_r4fix_items.md (review of 9c2127d..8e4c3c5), on the
/// mutable-clock host (R9Clk) with the R3Sig and R2Pack fixtures (test_pack, January 2027 Chicago instants). Synthetic data only. QA readings
/// (stated; the Developer honours them or raises them at Gate 4):
/// R3d-1. Two certifiers (Eli and Fay, each with their own TOTP code and client) correct the same effective certification C1 at once
///        (Task.WhenAll). Exactly one answers 201, the other 409 (the row lock or the new partial UNIQUE index, 23505 -> 409), and one row names C1
///        in supersedes_certification_id. The race is looped five times (a fresh asset and C1 each round) to make the overlap likely. NOTE: the QA
///        role file keeps concurrency testing out of scope ("deterministic only"); this loop was asked for by the coordinator. It can pass by
///        chance before the fix, so the deterministic red is the structural test: a UNIQUE index on app.certification (org_id,
///        supersedes_certification_id) WHERE supersedes_certification_id IS NOT NULL exists in the database and is created in a migration
///        file numbered M098 or later.
/// R3d-2. GET /signature-policy?subjectType=work_order_step (the work-order branch) by a person without work_orders.sign: 403; the
///        security.access_denied row carries new_value.permission = "work_orders.sign" (Pipeline RecordDeniedAsync reads it from the exception);
///        the unauthorized-use alert (security.alert.unauthorized_use) fires on the third denial within the window (rule data: 3 in 15 minutes,
///        the PEN-23-AC4 shape) and not before.
/// R3d-3. A slot rule whose signer_role is the JSON number 5 (or whose signer_mode is a JSON object): the switch-on answers 422
///        slot_rule_invalid, never 500; no slot rule of the type is stored. (Registration may also refuse it, R3Sig Q1.)
/// R3d-4. A calc run's input_sources holds an attribute source of the asset with asOf "not-a-date" next to the valid one: a changed value dated
///        before the valid as-of date is the ordinary 422 (never 500). The bad source is planted with set-up SQL (triggers off). The
///        jsonb_typeof(input_sources) = 'object' half has no test: M092 ck_calc_run_input_sources already refuses a non-object value, so no such
///        row can exist (the guard is defensive only).
/// R3d-5. PackSwitchService.IsActiveAsync and ActiveAsync agree for the organization switch on and off, a site override on and off, the core
///        pack and an unknown pack code; IsActiveAsync delegates to ActiveAsync (source check: its body no longer queries PackSwitch itself).
///        The parity half is a guard (green before and after); the source check is the red.
/// DECISION (no product change asked): a denial whose security.access_denied audit row cannot be written fails closed: the answer is a 500 (or
///        the exception escapes the test server, which a real host answers 500), never the 403, and no denial or alert row is stored. This test
///        documents the ruling; it is expected to pass now.
/// </summary>
public sealed class R3Fix2Tests(TestDatabase fx)
{
    // ============================================================================ R3d-1 HIGH: certification correction race

    [Fact] // R3FIX2 R3d-1: two concurrent corrections of the same effective certification (Task.WhenAll, five rounds): exactly one 201 and one 409, and exactly one successor row each round
    public async Task R3FIX2_R3d1_GivenTwoConcurrentCorrections_WhenRaced_ThenOne201One409AndOneSuccessor()
    {
        var x = await OrgAsync(fx, "rf2-d1");
        Now = Day16(8);
        var eli = await SignerAsync(fx, x, "Eli");
        var fay = await SignerAsync(fx, x, "Fay");
        var failures = new List<string>();
        for (var round = 0; round < 5; round++)
        {
            Now = Day16(9 + round);
            var truck = await R2Pack.AssetAsync(fx, x, x.South, "Truck " + (20 + round), "TRK");
            var c1 = R9Calc.Id(await R9Calc.OkAsync(await CertifyAsync(eli.Client, CertBody("not_certified", "asset", truck, "Axle noise on the road test (QA)", fx.Password, CodeOf(eli))),
                $"round {round}: C1"));
            Now = Now.AddMinutes(5);
            var eliBody = CertBody("certified", "asset", truck, "Bearing replaced, noise gone (QA)", fx.Password, CodeOf(eli), c1);
            var fayBody = CertBody("repair_unnecessary", "asset", truck, "Noise was a loose heat shield (QA)", fx.Password, CodeOf(fay), c1);
            var answers = await Task.WhenAll(CertifyAsync(eli.Client, eliBody), CertifyAsync(fay.Client, fayBody));
            var statuses = answers.Select(a => (int)a.StatusCode).Order().ToArray();
            var successors = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.certification WHERE supersedes_certification_id = @c", ("c", c1));
            if (!statuses.SequenceEqual([201, 409]) || successors != 1)
            {
                var bodies = string.Join(" || ", await Task.WhenAll(answers.Select(a => a.Content.ReadAsStringAsync())));
                failures.Add($"round {round}: statuses [{string.Join(", ", statuses)}], successor rows {successors}: {bodies}");
            }
        }

        Assert.True(failures.Count == 0, "concurrent corrections of one certification:\n" + string.Join('\n', failures));
    }

    [Fact] // R3FIX2 R3d-1 (structural): a partial UNIQUE index on app.certification (org_id, supersedes_certification_id) WHERE supersedes_certification_id IS NOT NULL exists, created by a migration numbered M098 or later
    public async Task R3FIX2_R3d1_GivenSchema_WhenInspected_ThenPartialUniqueIndexOnSupersedes()
    {
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            var defs = await Sql.RowsAsync(owner, "SELECT indexdef FROM pg_indexes WHERE schemaname = 'app' AND tablename = 'certification'");
            Assert.True(defs.Any(d => Regex.IsMatch(d, @"(?is)^CREATE\s+UNIQUE\s+INDEX\b.*\(\s*org_id\s*,\s*supersedes_certification_id\s*\).*WHERE\s*\(?\s*supersedes_certification_id\s+IS\s+NOT\s+NULL")),
                "a UNIQUE index (org_id, supersedes_certification_id) WHERE supersedes_certification_id IS NOT NULL on app.certification; found:\n" + string.Join('\n', defs));
        }

        var dir = Path.Combine(FindBackend(), "src", "Wrenchwell.Data", "Migrations", "Sql");
        var hits = Directory.GetFiles(dir, "M*.sql")
            .Select(f => (Name: Path.GetFileName(f), Number: Regex.Match(Path.GetFileName(f), @"^M(\d+)_") is { Success: true } m ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0, Text: File.ReadAllText(f)))
            .Where(f => f.Number >= 98 && Regex.IsMatch(f.Text,
                @"(?is)CREATE\s+UNIQUE\s+INDEX[^;]*ON\s+app\.certification\s*\(\s*org_id\s*,\s*supersedes_certification_id\s*\)[^;]*WHERE\s*\(?\s*supersedes_certification_id\s+IS\s+NOT\s+NULL"))
            .Select(f => f.Name).ToList();
        Assert.True(hits.Count >= 1, "a migration M098 or later creates the partial UNIQUE index on app.certification (org_id, supersedes_certification_id)");
    }

    // ============================================================================ R3d-2: GET /signature-policy denial carries the permission and raises the alert

    [Fact] // R3FIX2 R3d-2: a person without work_orders.sign reads the work-order branch of GET /signature-policy three times within 15 minutes: 403 each time, every denial row carries permission work_orders.sign, the unauthorized-use alert is written on the third denial (none after two)
    public async Task R3FIX2_R3d2_GivenNoWorkOrderSign_WhenPolicyReadThreeTimes_Then403DenialWithPermissionAndAlert()
    {
        var x = await OrgAsync(fx, "rf2-d2");
        Now = Day16(10);
        var sam = await SignerAsync(fx, x, "Sam"); // pack_records verbs only
        Task<long> DenialsAsync() => fx.CountAsync(x.Org, """
            SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied' AND actor_id = @u
            AND new_value ->> 'permission' = 'work_orders.sign' AND new_value ->> 'path' LIKE '%signature-policy%'
            """, ("u", sam.Id));
        Task<long> AlertsAsync() => fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @u", ("a", UnauthorizedUse), ("u", sam.Id));

        for (var i = 0; i < 3; i++)
        {
            Now = Now.AddMinutes(2);
            var res = await sam.Client.GetAsync($"{Policy}?subjectType=work_order_step&subjectId={Guid.CreateVersion7()}");
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"denial {i + 1}: expected 403, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
            Assert.Equal(i + 1L, await DenialsAsync());
            if (i == 1) Assert.Equal(0L, await AlertsAsync()); // not before the configured count (3)
        }

        Assert.Equal(1L, await AlertsAsync());
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @u AND new_value ->> 'permission' = 'work_orders.sign'",
            ("a", UnauthorizedUse), ("u", sam.Id)));
    }

    // ============================================================================ R3d-3: signer_role / signer_mode of the wrong JSON kind

    private static string BadSlotManifest(string pack, string ruleExtra) => $$"""
        {
          "pack_code": "{{pack}}", "version": "1", "effective_from": "2027-01-04", "citation": "Test source (QA fixture pack, slot rule of the wrong JSON kind)",
          "record_types": [
            { "code": "{{pack}}_note", "name": "{{pack}} note (test pack)", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "{{pack}}", "signature_level": "simple",
              "fields_schema": [ { "code": "note", "label": "Note", "kind": "text", "required": true, "max_length": 200 } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ] }
          ],
          "signature_slot_rules": [
            { "record_type": "{{pack}}_note", "slot_no": 1, "label": "Approver", "meaning": "approved", "required": true, "excluded_sets": [], {{ruleExtra}} }
          ]
        }
        """;

    [Theory] // R3FIX2 R3d-3: signer_role 5 (a number) or signer_mode {} (an object): the switch-on answers 422 slot_rule_invalid (never 500) and stores no slot rule
    [InlineData("test_pack_rf2_role5", "\"signer_role\": 5, \"signer_mode\": \"single\"")]
    [InlineData("test_pack_rf2_modeobj", "\"signer_role\": \"approver\", \"signer_mode\": { \"kind\": \"single\" }")]
    public async Task R3FIX2_R3d3_GivenSlotRuleValueOfWrongJsonKind_WhenSwitchedOn_Then422SlotRuleInvalid(string pack, string ruleExtra)
    {
        var x = await OrgAsync(fx, "rf2-d3-" + pack[^5..]);
        var registered = await ExtraPackAsync(fx, pack, BadSlotManifest(pack, ruleExtra));
        if (registered) await R9Calc.RefusedAsync(await SwitchPackAsync(x.AdminA, pack, "on"), 422, SlotRuleInvalid, null, $"switch on {pack}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.signature_slot_rule s JOIN rules.record_type t ON t.id = s.record_type_id WHERE t.code = @c
            """, ("c", pack + "_note")));
    }

    // ============================================================================ R3d-4: the Y4 check survives a bad asOf

    private static readonly DateTimeOffset RunDay = Utc(2027, 4, 10, 16);

    /// <summary>The R3FIX_Y4 set-up: full_charge from 2027-01-01, one run reading it as of 2027-04-10; then the clock is on 2027-08-20.</summary>
    private async Task<(R9Calc.Ctx X, Guid Asset)> RunReadingAttributeAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        var asset = await R2Pack.AssetAsync(fx, x, x.South, "Rooftop unit 3", "RTU-3");
        Now = Utc(2027, 1, 5);
        await R9Calc.OkAsync(await R2Pack.PostAttributeAsync(x.AdminA, asset, R2Pack.FullCharge, "25.00", "2027-01-01", "changed"), "full_charge from 01-01");
        Now = RunDay;
        await R9Calc.LeakSetAsync(x);
        var body = R9Calc.RunBody(R9Calc.Ratio, new Dictionary<string, object?>
        {
            ["quantity_added"] = "3.100", ["charge"] = "25.000", ["period_start"] = "2026-04-10", ["period_end"] = "2027-04-10",
        }, Utc(2027, 4, 10), x.South, R9Calc.LeakCode);
        body["inputSources"] = new Dictionary<string, object?>
        {
            ["charge"] = new Dictionary<string, object?> { ["kind"] = "attribute", ["subjectKind"] = "asset", ["subjectId"] = asset, ["attributeCode"] = R2Pack.FullCharge, ["asOf"] = "2027-04-10" },
        };
        await R9Calc.RunOkAsync(x.AdminA, body, "a run reading full_charge as of 04-10");
        Now = Utc(2027, 8, 20, 16);
        return (x, asset);
    }

    [Fact] // R3FIX2 R3d-4: a run's input_sources also holds an attribute source of the asset with asOf "not-a-date": a changed value effective 03-01 (before the valid as-of 04-10) is the ordinary 422, never 500
    public async Task R3FIX2_R3d4_GivenSourceWithBadAsOf_WhenChangedValueInThePast_Then422Not500()
    {
        var (x, asset) = await RunReadingAttributeAsync("rf2-d4a");
        var changed = await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.calc_run SET input_sources = input_sources || jsonb_build_object('bad', jsonb_build_object('kind', 'attribute', 'subjectKind', 'asset',
              'subjectId', @s::text, 'attributeCode', @c::text, 'asOf', 'not-a-date'))
            WHERE org_id = @o AND input_sources IS NOT NULL
            """, ("s", asset), ("c", R2Pack.FullCharge), ("o", x.Org));
        Assert.True(changed >= 1, "set-up: the run's input_sources gained the bad source");
        await R9Calc.RefusedAsync(await R2Pack.PostAttributeAsync(x.AdminA, asset, R2Pack.FullCharge, "27.00", "2027-03-01", "changed"), 422, null, null,
            "a changed value before the valid as-of date, with a bad asOf beside it");
    }

    // ============================================================================ R3d-5 (Info): IsActiveAsync delegates to ActiveAsync

    [Fact] // R3FIX2 R3d-5 (parity guard): IsActiveAsync(code, site) equals ActiveAsync([code], site) and ActiveAsync(all codes, site) for org on with a South override off, org off with a South override on, core and an unknown code, at no site, South and Main
    public async Task R3FIX2_R3d5_GivenOrgAndSiteSwitches_WhenAskedOneOrMany_ThenIsActiveAndActiveAgree()
    {
        var on = await R2Pack.OrgAsync(fx, "rf2-d5on");
        await R2Pack.SwitchAsync(on.AdminA, "off", on.South, "South pauses the pack (QA)");
        var off = await R2Pack.OrgAsync(fx, "rf2-d5off", packOn: false);
        await R2Pack.SwitchAsync(off.AdminA, "on", off.South, "South pilots the pack (QA)");
        const string Unknown = "qa_no_such_pack";
        string[] codes = [R2Pack.PackCode, "core", Unknown];

        var cases = new List<(R9Calc.Ctx X, string Org, Guid? Site, string SiteName, string Code, bool Expected)>();
        foreach (var (x, name, orgOn) in new[] { (on, "org on", true), (off, "org off", false) })
        {
            foreach (var (site, siteName) in new (Guid?, string)[] { (null, "no site"), (x.South, "South (override)"), (x.Main, "Main (inherits)") })
            {
                var packExpected = site == x.South ? !orgOn : orgOn;
                cases.Add((x, name, site, siteName, R2Pack.PackCode, packExpected));
                cases.Add((x, name, site, siteName, "core", true));
                cases.Add((x, name, site, siteName, Unknown, false));
            }
        }

        var wrong = new List<string>();
        foreach (var c in cases)
        {
            var (one, many, all) = await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(c.X.Org, async sp =>
            {
                var packs = sp.GetRequiredService<IPackSwitches>();
                var single = await packs.IsActiveAsync(c.Code, c.Site);
                var batch = (await packs.ActiveAsync([c.Code], c.Site)).Contains(c.Code);
                var every = (await packs.ActiveAsync(codes, c.Site)).Contains(c.Code);
                return (single, batch, every);
            });
            if (one != c.Expected || many != c.Expected || all != c.Expected)
                wrong.Add($"{c.Org}, {c.SiteName}, {c.Code}: expected {c.Expected}; IsActiveAsync {one}, ActiveAsync([one]) {many}, ActiveAsync(all) {all}");
        }

        Assert.True(wrong.Count == 0, "IsActiveAsync and ActiveAsync disagree or are wrong:\n" + string.Join('\n', wrong));
    }

    [Fact] // R3FIX2 R3d-5 (source): PackSwitchService.IsActiveAsync delegates to ActiveAsync: its body calls ActiveAsync and no longer queries the PackSwitch set itself
    public void R3FIX2_R3d5_GivenPackSwitchService_WhenRead_ThenIsActiveDelegatesToActive()
    {
        var src = RepoFile("backend", "src", "Wrenchwell.Modules.Config", "PackSwitchService.cs");
        var start = src.IndexOf("IsActiveAsync(string packCode", StringComparison.Ordinal);
        Assert.True(start >= 0, "PackSwitchService.IsActiveAsync(string packCode, ...) exists");
        var bodyStart = src.IndexOfAny(['{', '='], start);
        var next = src.IndexOf("\n    public ", bodyStart, StringComparison.Ordinal);
        var nextDoc = src.IndexOf("\n    /// ", bodyStart, StringComparison.Ordinal);
        var end = new[] { next, nextDoc, src.Length }.Where(i => i > 0).Min();
        var body = src[bodyStart..end];
        Assert.True(Regex.IsMatch(body, @"\bActiveAsync\s*\("), "IsActiveAsync calls ActiveAsync:\n" + body);
        Assert.DoesNotContain("Set<PackSwitch>", body, StringComparison.Ordinal);
    }

    // ============================================================================ DECISION: a failing denial audit unit fails closed

    [Fact] // R3FIX2 DECISION (documents the ruling, expected green): with security.access_denied rows refused in the database, a work_orders.sign denial is answered 500 (or the exception escapes the test server), never 403, and no denial or alert row is stored
    public async Task R3FIX2_DECISION_GivenDenialAuditFails_WhenRefused_ThenFailClosed500()
    {
        var x = await OrgAsync(fx, "rf2-dec");
        Now = Day16(10);
        var sam = await SignerAsync(fx, x, "Sam");
        var outcome = await R9Calc.WithAuditRefusedAsync(fx, x.Org, "security.access_denied", async () =>
        {
            HttpResponseMessage? res = null;
            var thrown = await Record.ExceptionAsync(async () =>
                res = await R9Calc.OpPostAsync(sam.Client, "/api/v1/signatures", new { subjectType = "work_order_step", subjectId = Guid.CreateVersion7(), meaning = "Completed" }));
            return thrown is not null ? "exception" : ((int)res!.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
        });

        Assert.True(outcome is "500" or "exception", $"a denial whose audit row cannot be written fails closed (500), got {outcome}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied' AND actor_id = @u", ("u", sam.Id)));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @u", ("a", UnauthorizedUse), ("u", sam.Id)));
    }

    private static string FindBackend()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Wrenchwell.sln"))) return dir.FullName;
        throw new InvalidOperationException("backend/Wrenchwell.sln not found above the test output");
    }
}
