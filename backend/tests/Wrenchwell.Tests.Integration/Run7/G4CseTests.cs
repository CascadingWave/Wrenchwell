using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using Onb = Wrenchwell.Tests.Integration.Run7.R3Onb;
using PmCsv = Wrenchwell.Tests.Integration.Run4.R4Pm.Csv;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 Gate 4 Compliance/Security fix loop (QA qa20, red first). Each test owns its organization; rows are planted by SQL as the superuser
/// (setup only); synthetic data only. The Developer's chosen behaviour asserted:
/// - 01: the imports.users daily_max holds under concurrency: two DIFFERENT users batches of one organization, each fitting alone but not
///   together, committed at the same time: exactly one commits, the other is 422 import_too_large and none of its invitations exist. A race
///   test (barrier, several rounds, a fresh organization per round so the 24-hour count starts at zero): deterministic in its assertion, the
///   red is probabilistic today (the bound is read without a lock: both see 0 made).
/// - 02: a report export never writes more rows than the row_count of its reporting.export.created event (and, queued, the request's
///   row_count). Seam (deterministic): the host's IAuditWriter is decorated (ConfigureTestServices); right after the export's
///   reporting.export.created is written, i.e. after the COUNT and before the row stream, two stock balances that were 0 (outside the
///   dataset's on_hand &lt;&gt; 0) are set to 9 from a separate superuser connection (committed). Today the stream reads them: 5 data rows
///   under a row_count of 3. Covered for the saved and the catalog report (RW-PT-01), streamed (under queue_rows) and queued (the job is run
///   from the decorated host's services).
/// - 03: an ACTIVE or SUSPENDED non-regulated PM edited to regulated=true (hard maximum, citation, interval date) by PUT answers 409
///   pm_proposal_required (the answer of a protected change of a regulated PM) and the stored PM stays non-regulated; the proposal path
///   makes it regulated only when a different person approves. Sibling: a Draft is made regulated directly. The PM CSV import the same: a
///   row setting regulated true on an Active PM previews as a proposal (0 updates) and the commit leaves the PM non-regulated.
/// - 05: a queued report export whose requester is DEACTIVATED (POST /users/{id}/deactivate) before the job runs ends failed with
///   failure_code access_changed and no file; sibling: the same kind of requester, active, gets ready.
/// - 07: the assets CSV export by a Site A exporter: a Site A child whose parent is at Site B exports a BLANK parent_external_key; sibling:
///   a parent at Site A exports its key.
/// - 08: users import rows with a control character (CR, LF, TAB or another C0) in full_name, email or employee_number, and emails that
///   are not valid by System.Net.Mail.MailAddress ("a@b@c", "@x.com", "a@"), are row errors on that field (dry run); a normal row is not.
/// </summary>
public sealed class G4CseTests(TestDatabase fx)
{
    private static string G6() => Guid.NewGuid().ToString("N")[..6];

    // ================================================================================================ 01 users import daily bound under concurrency

    private static string UserRow(string key, string name, string email, string emp = "") => $"{key},{name},{email},{emp},,,,";

    [Fact] // G4 CSE 01: imports.users daily_max 3, two different 2-row users batches committed together (barrier), in each of 4 rounds (fresh organization): exactly one commits, the other is 422 import_too_large and has no invitation (RED today when the race is hit: the bound is read unlocked, both commit, 4 invitations)
    public async Task G4_CSE_01_GivenTwoUsersBatchesOverDailyMaxTogether_WhenCommittedConcurrently_ThenOneCommitsOtherRefused()
    {
        const int rounds = 4;
        var outcomes = new List<string>();
        for (var round = 1; round <= rounds; round++)
        {
            var (o, admin) = await Onb.OrgAsync(fx, $"r7g4-01-{round}-" + G6());
            var org = o.Org.OrgId;
            await Onb.MailOnAsync(admin);
            await R3Fix.RulesAsync(fx, org, o.Admin2Id, o.Org.AdminId, "imports.users", ("max_rows", 200), ("daily_max", 3));
            var tag = Onb.Hex(8);
            var emailsA = new[] { $"ca1.{tag}@people.r3.test", $"ca2.{tag}@people.r3.test" };
            var emailsB = new[] { $"cb1.{tag}@people.r3.test", $"cb2.{tag}@people.r3.test" };
            var a = R5Imports.Id(await R3.CreatedJsonAsync(await R5Imports.UploadAsync(admin, "users",
                Onb.Csv(Onb.UsersHeader, UserRow("CA1-" + tag, "Cora One", emailsA[0]), UserRow("CA2-" + tag, "Cora Two", emailsA[1])), "people-a.csv")));
            var b = R5Imports.Id(await R3.CreatedJsonAsync(await R5Imports.UploadAsync(admin, "users",
                Onb.Csv(Onb.UsersHeader, UserRow("CB1-" + tag, "Cole One", emailsB[0]), UserRow("CB2-" + tag, "Cole Two", emailsB[1])), "people-b.csv")));
            var rvA = (int)(await R5Imports.DetailAsync(admin, a))["rowVersion"]!;
            var rvB = (int)(await R5Imports.DetailAsync(admin, b))["rowVersion"]!;

            var ca = admin.Clone(fx.Api);
            var cb = admin.Clone(fx.Api);
            using var barrier = new Barrier(2);
            Task<HttpResponseMessage> Go(ApiClient x, Guid batch, int rv) => Task.Run(async () =>
            {
                barrier.SignalAndWait(TimeSpan.FromSeconds(30));
                return await R5Imports.RunAsync(x, batch, "commit", rowVersion: rv);
            });

            var res = await Task.WhenAll(Go(ca, a, rvA), Go(cb, b, rvB));
            var texts = await Task.WhenAll(res.Select(r => r.Content.ReadAsStringAsync()));
            bool Committed(int i) => res[i].IsSuccessStatusCode && (string?)(JsonNode.Parse(texts[i]) as JsonObject)?["status"] == "committed";
            bool Refused(int i) => (int)res[i].StatusCode == 422 && R3Fix.HasCode(texts[i], "import_too_large");
            var invA = await fx.CountAsync(org, "SELECT count(*) FROM app.invitation WHERE email = ANY(@e)", ("e", emailsA));
            var invB = await fx.CountAsync(org, "SELECT count(*) FROM app.invitation WHERE email = ANY(@e)", ("e", emailsB));
            var ok = (Committed(0) && Refused(1) && invA == 2 && invB == 0) || (Committed(1) && Refused(0) && invB == 2 && invA == 0);
            outcomes.Add($"round {round}: {(ok ? "ok" : "WRONG")} (A {(int)res[0].StatusCode} committed={Committed(0)} invitations {invA}; B {(int)res[1].StatusCode} committed={Committed(1)} invitations {invB}; A: {Trim(texts[0])}; B: {Trim(texts[1])})");
        }

        var wrong = outcomes.Where(x => x.Contains("WRONG", StringComparison.Ordinal)).ToList();
        Assert.True(wrong.Count == 0, $"each round: one batch commits, the other is 422 import_too_large with no invitation; wrong: {string.Join(" | ", wrong)}");
    }

    private static string Trim(string s) => s.Length > 300 ? s[..300] : s;

    // ================================================================================================ 02 export rows never exceed the counted total

    /// <summary>Decorates the audit writer: after the first reporting.export.created of an armed hook, runs <see cref="ExportHook.OnExport"/> once.</summary>
    private sealed class ExportHook
    {
        private int _fired;

        public Func<Task>? OnExport { get; set; }

        public bool Fired => Volatile.Read(ref _fired) == 1;

        public async Task AfterAsync(AuditEntry entry)
        {
            if (entry.Action != R3Fix.ExportCreatedRpt || OnExport is null) return;
            if (Interlocked.Exchange(ref _fired, 1) == 1) return;
            await OnExport();
        }
    }

    private sealed class HookedAuditWriter(IAuditWriter inner, ExportHook hook) : IAuditWriter
    {
        public async Task<AuditRef> WriteAsync(AuditEntry entry, CancellationToken ct = default)
        {
            var r = await inner.WriteAsync(entry, ct);
            await hook.AfterAsync(entry);
            return r;
        }
    }

    private WebApplicationFactory<Program> HookHost(ExportHook hook)
    {
        _ = fx.Api;
        return fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddScoped<IAuditWriter>(sp => new HookedAuditWriter(ActivatorUtilities.CreateInstance<AuditWriter>(sp), hook))));
    }

    public static TheoryData<string, bool> ExportShapes => new() { { "saved", false }, { "catalog", false }, { "saved", true }, { "catalog", true } };

    [Theory] // G4 CSE 02: three stock rows counted; between the count and the row stream two zero balances become 9 (decorated audit writer, after reporting.export.created): the file has at most the counted rows, equal to the event's row_count (and the request's row_count when queued) (RED today: 5 data rows under row_count 3)
    [MemberData(nameof(ExportShapes))]
    public async Task G4_CSE_02_GivenRowsAppearAfterTheCount_WhenExported_ThenFileRowsEqualCountedTotal(string kind, bool queued)
    {
        var c = await Rpt.CtxAsync(fx, $"r7g4-02-{kind}-{(queued ? "q" : "s")}-" + G6());
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        var late = new List<Guid>();
        for (var i = 0; i < 2; i++) late.Add((await Inv.StockedAsync(fx, c.I, c.SiteA, 4m)).Part);
        // setup: two balances outside the dataset (on_hand 0) before the count
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.stock_balance SET on_hand = 0 WHERE org_id = @o AND part_id = ANY(@p)", ("o", c.Org), ("p", late.ToArray()));
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock R7 g4 " + Onb.Hex(6), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", 50), ("queue_rows", queued ? 2 : 1000), ("export_retention_days", 30));

        var hook = new ExportHook();
        await using var host = HookHost(hook);
        var admin = c.Admin.Clone(host);
        var seq = await Onb.SeqAsync(fx, c.Org);
        Task Flip() => fx.SuperExecWithoutTriggersAsync("UPDATE app.stock_balance SET on_hand = 9 WHERE org_id = @o AND part_id = ANY(@p)", ("o", c.Org), ("p", late.ToArray()));

        string[] lines;
        long? requestRows = null;
        if (!queued)
        {
            hook.OnExport = Flip;
            var path = kind == "saved" ? $"{R3Fix.Saved}/{report}/export" : R3Fix.ExportPath("RW-PT-01");
            var res = await admin.GetAsync(path);
            var text = new UTF8Encoding(false).GetString(await res.Content.ReadAsByteArrayAsync()).TrimStart('﻿');
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"streamed {kind} export: 200, got {(int)res.StatusCode}: {text}");
            lines = Onb.Lines(text);
        }
        else
        {
            var body = kind == "saved" ? (object)new { savedReportId = report } : new { reportCode = "RW-PT-01" };
            var q = await Onb.OpPostAsync(admin, Onb.ReportExports, body);
            var qText = await q.Content.ReadAsStringAsync();
            Assert.True(q.StatusCode == HttpStatusCode.Accepted, $"queue the {kind} export: 202, got {(int)q.StatusCode}: {qText}");
            var id = Guid.Parse((string)(JsonNode.Parse(qText) as JsonObject)!["id"]!);
            hook.OnExport = Flip;
            await using (var scope = host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<Wrenchwell.Hosting.OrganizationJobs>().RunQueuedAsync(c.Org, CancellationToken.None);
            }

            var row = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn,
                "SELECT coalesce(status, '') || '|' || coalesce(failure_code, '-') || '|' || coalesce(row_count::text, '-') FROM app.report_export_request WHERE id = @i", ("i", id)));
            Assert.True(row.StartsWith("ready|", StringComparison.Ordinal), $"the queued {kind} export ends ready: {row}");
            requestRows = long.Parse(row.Split('|')[2], System.Globalization.CultureInfo.InvariantCulture);
            var file = await admin.GetAsync($"{Onb.ReportExports}/{id}/file");
            var fText = new UTF8Encoding(false).GetString(await file.Content.ReadAsByteArrayAsync()).TrimStart('﻿');
            Assert.True(file.StatusCode == HttpStatusCode.OK, $"download: {(int)file.StatusCode} {fText}");
            lines = Onb.Lines(fText);
        }

        Assert.True(hook.Fired, "setup: the hook ran after reporting.export.created (between the count and the stream)");
        Assert.Equal(5L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.stock_balance WHERE on_hand <> 0")); // setup: the two rows are in the dataset now
        var created = Assert.Single(await Onb.PayloadsSinceAsync(fx, c.Org, R3Fix.ExportCreatedRpt, seq));
        var counted = (long)R3Fix.FindNumber(JsonNode.Parse(created), "row_count")!.Value;
        Assert.Equal(3L, counted);
        var dataRows = lines.Length - 1;
        Assert.True(dataRows <= counted && dataRows == counted,
            $"{kind} export ({(queued ? "queued" : "streamed")}): the file holds {dataRows} data rows; reporting.export.created states row_count {counted}: never more rows than counted. File:\n{string.Join("\n", lines)}");
        if (requestRows is { } rr) Assert.Equal(counted, rr);
    }

    // ================================================================================================ 03 a non-regulated active PM made regulated

    private static void MakeRegulated(Dictionary<string, object?> i) => R2Pm.Regulated(i);

    [Fact] // G4 CSE 03: an ACTIVE non-regulated PM: a PUT setting regulated true with a hard maximum, citation and interval date answers 409 pm_proposal_required; the PM stays non-regulated and no edited event; the proposal path makes it regulated only when a different person approves (RED today: the PUT applies it directly)
    public async Task G4_CSE_03_GivenActiveNonRegulated_WhenEditedToRegulated_Then409ProposalRequiredAndUnchanged()
    {
        var c = await R2Pm.SetupAsync(fx, "r7g4-03a-" + G6());
        var id = R1b.Id(await R2Pm.ActiveAsync(c));
        var before = await R2Pm.ViewAsync(c.Admin, id);

        await R1b.CodeAsync(await R2Pm.EditAsync(c.Admin, id, MakeRegulated), HttpStatusCode.Conflict, SchedulingCodes.ProposalRequired, "active non-regulated PM made regulated by PUT");

        var after = await R2Pm.ViewAsync(c.Admin, id);
        Assert.False((bool?)after["regulated"] ?? false, "the stored PM stays non-regulated: " + after.ToJsonString());
        Assert.True(after["hardMaxValue"] is null, "no hard maximum stored: " + after["hardMaxValue"]?.ToJsonString());
        Assert.Equal(R2Pm.Rv(before), R2Pm.Rv(after));
        Assert.Equal(0L, await R2Pm.AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, id));

        var p = await R2Pm.ProposeOkAsync(c.Admin, id, MakeRegulated, "Authority bulletin QA-G4 makes this PM regulated (synthetic)");
        await R1b.CodeAsync(await R2Pm.DecideAsync(c.Admin, R1b.Id(p), true), HttpStatusCode.Forbidden, SchedulingCodes.SeparationOfDuties, "proposer approves own proposal");
        Assert.False((bool?)(await R2Pm.ViewAsync(c.Admin, id))["regulated"] ?? false, "still non-regulated while the proposal waits");
        await R1b.OkAsync(await R2Pm.DecideAsync(await R2Pm.Admin2Async(fx, c), R1b.Id(p), true), "second administrator approves");
        Assert.True((bool?)(await R2Pm.ViewAsync(c.Admin, id))["regulated"] ?? false, "regulated after the second person approves");
    }

    [Fact] // G4 CSE 03: a SUSPENDED non-regulated PM made regulated by PUT is 409 pm_proposal_required and stays non-regulated (RED today)
    public async Task G4_CSE_03_GivenSuspendedNonRegulated_WhenEditedToRegulated_Then409ProposalRequired()
    {
        var c = await R2Pm.SetupAsync(fx, "r7g4-03s-" + G6());
        var id = R1b.Id(await R2Pm.ActiveAsync(c));
        await R1b.OkAsync(await R2Pm.SuspendAsync(c.Admin, id), "suspend");

        await R1b.CodeAsync(await R2Pm.EditAsync(c.Admin, id, MakeRegulated), HttpStatusCode.Conflict, SchedulingCodes.ProposalRequired, "suspended non-regulated PM made regulated by PUT");

        Assert.False((bool?)(await R2Pm.ViewAsync(c.Admin, id))["regulated"] ?? false, "the stored PM stays non-regulated");
    }

    [Fact] // G4 CSE 03 sibling: a DRAFT non-regulated PM is made regulated directly by PUT (200, regulated true, no proposal)
    public async Task G4_CSE_03_GivenDraftNonRegulated_WhenEditedToRegulated_ThenSavedDirectly()
    {
        var c = await R2Pm.SetupAsync(fx, "r7g4-03d-" + G6());
        var id = R1b.Id(await R2Pm.CreateOkAsync(c.Admin, R2Pm.Input(c)));

        await R1b.OkAsync(await R2Pm.EditAsync(c.Admin, id, MakeRegulated), "draft made regulated");

        Assert.True((bool?)(await R2Pm.ViewAsync(c.Admin, id))["regulated"] ?? false, "the draft is regulated");
        Assert.Equal(0L, await R2Pm.ProposalRowsAsync(fx, c.Org, id));
    }

    [Fact] // G4 CSE 03 import: a PM CSV row setting regulated true (hard maximum, citation, interval date) on an ACTIVE non-regulated PM previews as a PROPOSAL op (0 updates); the commit leaves the PM non-regulated with one proposed change (RED today: an update, applied directly)
    public async Task G4_CSE_03_GivenCsvMakingActivePmRegulated_WhenPreviewedAndCommitted_ThenProposalAndPmUnchanged()
    {
        var c = await R2Pm.SetupAsync(fx, "r7g4-03i-" + G6());
        var name = "QAG4R" + Guid.NewGuid().ToString("N")[..8] + " plain";
        var id = R1b.Id(await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: name)));
        var rows = PmCsv.Parse(await R4Pm.ExportOkAsync(c.Admin, q: name));
        var header = rows[0];
        var row = (string[])Assert.Single(rows.Skip(1).Where(r => r.Length > 1).ToArray()).Clone();
        row[PmCsv.Col(header, "regulated")] = "true";
        row[PmCsv.Col(header, R4Pm.ColHardMax)] = "12";
        row[PmCsv.Col(header, "hard_max_unit")] = "months";
        row[PmCsv.Col(header, "source_citation")] = "QA synthetic rule 4.2.1 (not a real authority)";
        row[PmCsv.Col(header, "interval_effective_date")] = R1b.Day(R2Pm.Today);

        var preview = await R4Pm.PreviewOkAsync(c.Admin, PmCsv.Write([header, row]));
        Assert.Empty(R4Pm.Errors(preview));
        Assert.True(R4Pm.N(preview, "proposals") == 1 && R4Pm.N(preview, "updates") == 0, "the regulated change of an active PM is a proposal op: " + preview.ToJsonString());

        await R4Pm.CommitOkAsync(c.Admin, R4Pm.BatchId(preview));

        Assert.False((bool?)(await R2Pm.ViewAsync(c.Admin, id))["regulated"] ?? false, "the stored PM stays non-regulated after the import");
        Assert.Equal(1L, await R2Pm.ProposalRowsAsync(fx, c.Org, id, PmProposalStates.Proposed));
    }

    // ================================================================================================ 05 queued export of a deactivated requester

    private async Task<(Rpt.Ctx C, Inv.U User, Guid Request)> QueuedByUserAsync(string key)
    {
        var c = await Rpt.CtxAsync(fx, key + "-" + G6());
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", 50), ("queue_rows", 2), ("export_retention_days", 30));
        var user = await c.PermsAsync(fx, key, [], "reports.view", "reports.create", "reports.export", "inventory.view", "inventory.export");
        var mine = await R3Fix.SaveOkAsync(user.Client, "Stock mine g4 " + Onb.Hex(6), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
        var res = await Onb.OpPostAsync(user.Client, Onb.ReportExports, new { savedReportId = mine });
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Accepted, $"queued export request: 202, got {(int)res.StatusCode}: {text}");
        return (c, user, Guid.Parse((string)(JsonNode.Parse(text) as JsonObject)!["id"]!));
    }

    private Task<string> RequestRowAsync(Guid org, Guid id) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn, "SELECT coalesce(status, '') || '|' || coalesce(failure_code, '-') || '|' || coalesce(file_id::text, '-') FROM app.report_export_request WHERE id = @i", ("i", id)));

    [Fact] // G4 CSE 05: the requester of a queued export is deactivated before the job runs: the request ends failed with failure_code access_changed and no file (RED today: the role assignment still grants the right, the job ends ready)
    public async Task G4_CSE_05_GivenRequesterDeactivatedBeforeRun_WhenJobRuns_ThenFailedAccessChanged()
    {
        var (c, user, id) = await QueuedByUserAsync("r7g4-05");
        var rv = (int)(await Onb.OkAsync(await c.Admin.GetAsync($"/api/v1/users/{user.Id}"), "GET the requester"))["rowVersion"]!;
        await Onb.OkAsync(await c.Admin.PostAsync($"/api/v1/users/{user.Id}/deactivate", new { reason = "Left the company (QA G4, synthetic)", rowVersion = rv }), "deactivate the requester");

        await R4Fix.RunQueuedAsync(fx, c.Org);

        Assert.Equal("failed|access_changed|-", await RequestRowAsync(c.Org, id));
    }

    [Fact] // G4 CSE 05 sibling: the same kind of requester, still active, gets a ready export with a file
    public async Task G4_CSE_05_GivenActiveRequester_WhenJobRuns_ThenReady()
    {
        var (c, _, id) = await QueuedByUserAsync("r7g4-05a");

        await R4Fix.RunQueuedAsync(fx, c.Org);

        var row = await RequestRowAsync(c.Org, id);
        Assert.True(row.StartsWith("ready|-|", StringComparison.Ordinal) && !row.EndsWith("|-", StringComparison.Ordinal), "ready with a file: " + row);
    }

    // ================================================================================================ 07 assets export: parent at an out-of-scope site

    private async Task<(string[] Header, string[] ChildRow, string ParentKey)> ChildRowAsync(string key, bool parentInScope)
    {
        var (o, admin) = await Onb.OrgAsync(fx, key + "-" + G6());
        var org = o.Org.OrgId;
        var s = await fx.StructureAsync(o, " " + Onb.Hex(4).ToUpperInvariant());
        var parent = await fx.AssetAsync(org, s.PumpClass, parentInScope ? s.Room1 : s.Site2Room, $"G4P-{Onb.Hex(4)}");
        var child = await fx.AssetAsync(org, s.PumpClass, s.Room1, $"G4C-{Onb.Hex(4)}");
        var parentKey = "G4PK-" + Onb.Hex(6).ToUpperInvariant();
        var childKey = "G4CK-" + Onb.Hex(6).ToUpperInvariant();
        // setup: external keys and the parent link (superuser, triggers off)
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET external_key = @k WHERE org_id = @o AND id = @i", ("k", parentKey), ("o", org), ("i", parent));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET external_key = @k, parent_asset_id = @p WHERE org_id = @o AND id = @i", ("k", childKey), ("p", parent), ("o", org), ("i", child));
        await R3Fix.RulesAsync(fx, org, o.Admin2Id, o.Org.AdminId, "exports", ("max_rows", 50000));
        var exporter = await Onb.PersonAsync(fx, o, admin, "g4ex", [o.Org.SiteId], "assets.view", "assets.export");

        var sheet = await R3Fix.StreamedCsvAsync(exporter.Client, Onb.ApiV1 + "/assets/export.csv");
        var lines = Onb.Lines(sheet.Text);
        var header = Onb.Cells(lines[0]);
        var keyCol = Array.IndexOf(header, "external_key");
        Assert.True(keyCol >= 0 && Array.IndexOf(header, "parent_external_key") >= 0, "header has external_key and parent_external_key: " + lines[0]);
        var childRow = lines.Skip(1).Select(Onb.Cells).SingleOrDefault(r => r.Length > keyCol && r[keyCol] == childKey);
        Assert.True(childRow is not null, $"the Site A child is exported:\n{sheet.Text}");
        return (header, childRow!, parentKey);
    }

    [Fact] // G4 CSE 07: a Site A exporter; the Site A child's parent is at Site B (out of the exporter's sites): the child's parent_external_key is BLANK (RED today: the Site B parent's key is written)
    public async Task G4_CSE_07_GivenParentAtOutOfScopeSite_WhenAssetsExported_ThenParentKeyBlank()
    {
        var (header, row, parentKey) = await ChildRowAsync("r7g4-07", parentInScope: false);
        var cell = row[Array.IndexOf(header, "parent_external_key")];
        Assert.True(string.IsNullOrEmpty(cell), $"the parent at an out-of-scope site is not named: parent_external_key '{cell}' (the parent's key is {parentKey})");
    }

    [Fact] // G4 CSE 07 sibling: the parent at Site A (in scope): the child's parent_external_key is the parent's key
    public async Task G4_CSE_07_GivenParentInScope_WhenAssetsExported_ThenParentKeyWritten()
    {
        var (header, row, parentKey) = await ChildRowAsync("r7g4-07s", parentInScope: true);
        Assert.Equal(parentKey, row[Array.IndexOf(header, "parent_external_key")]);
    }

    // ================================================================================================ 08 users import: control characters and email syntax

    private static string Q(string v) => "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    [Fact] // G4 CSE 08: a users file (dry run) whose rows hold CR, LF, TAB or another C0 character in full_name, email or employee_number, or an email MailAddress refuses (a@b@c, @x.com, a@): each such row is an error on its field; the normal row is not an error (RED today: control characters pass, and any value with an @ is accepted)
    public async Task G4_CSE_08_GivenControlCharactersOrBadEmails_WhenDryRun_ThenRowErrorsOnTheField()
    {
        var (o, admin) = await Onb.OrgAsync(fx, "r7g4-08-" + G6());
        var tag = Onb.Hex(8);
        string Mail(string who) => $"{who}.{tag}@people.r3.test";
        var bad = new (string Key, string Field, string Line)[]
        {
            ("N-LF-" + tag, "full_name", UserRow("N-LF-" + tag, Q("Ana\nLopez"), Mail("nlf"))),
            ("N-CR-" + tag, "full_name", UserRow("N-CR-" + tag, Q("Ana\rLopez"), Mail("ncr"))),
            ("N-TAB-" + tag, "full_name", UserRow("N-TAB-" + tag, Q("Ana\tLopez"), Mail("ntab"))),
            ("N-C0-" + tag, "full_name", UserRow("N-C0-" + tag, Q("Ana\u0001Lopez"), Mail("nc0"))),
            ("E-TAB-" + tag, "email", UserRow("E-TAB-" + tag, "Eve Tab", Q($"e\ttab.{tag}@people.r3.test"))),
            ("E-LF-" + tag, "email", UserRow("E-LF-" + tag, "Eve Lf", Q($"e\nlf.{tag}@people.r3.test"))),
            ("P-LF-" + tag, "employee_number", UserRow("P-LF-" + tag, "Pat Lf", Mail("plf"), Q("E-10\n01"))),
            ("P-C0-" + tag, "employee_number", UserRow("P-C0-" + tag, "Pat Bell", Mail("pc0"), Q("E-10\u000701"))),
            ("E-AT2-" + tag, "email", UserRow("E-AT2-" + tag, "Ada Twice", "a@b@c")),
            ("E-NOLOCAL-" + tag, "email", UserRow("E-NOLOCAL-" + tag, "Noel Local", "@x.com")),
            ("E-NODOMAIN-" + tag, "email", UserRow("E-NODOMAIN-" + tag, "Nora Domain", "a@")),
        };
        var goodKey = "OK-" + tag;
        var lines = bad.Select(b => b.Line).Append(UserRow(goodKey, "Olive Normal", Mail("ok"), "E-2001")).ToArray();
        var batch = R5Imports.Id(await R3.CreatedJsonAsync(await R5Imports.UploadAsync(admin, "users", Onb.Csv(Onb.UsersHeader, lines), "people.csv")));

        await R5Imports.DryRunAsync(admin, batch);
        var rows = await R5Imports.RowsAsync(admin, batch);

        var wrong = new List<string>();
        foreach (var (key, field, _) in bad)
        {
            var r = rows.SingleOrDefault(x => Onb.S(x, "externalKey") == key);
            if (r is null)
            {
                wrong.Add($"{key}: row missing");
                continue;
            }

            var onField = (r["messages"] as JsonArray ?? []).OfType<JsonObject>().Any(m => (string?)m["column"] == field && !((bool?)m["isWarning"] ?? false));
            if (Onb.S(r, "outcome") != "error" || !onField) wrong.Add($"{key}: expected an error on {field}, got {r.ToJsonString()}");
        }

        Assert.True(wrong.Count == 0, "each row with a control character or an invalid email is a row error on its field:\n" + string.Join("\n", wrong));
        var good = rows.SingleOrDefault(x => Onb.S(x, "externalKey") == goodKey);
        Assert.True(good is not null && Onb.S(good, "outcome") != "error", "the normal row is accepted: " + good?.ToJsonString());
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.invitation WHERE email LIKE @e", ("e", $"%{tag}%")));
    }

    [Fact] // G4 CSE 08 sibling: a users file of normal rows only (dry run) has no error row
    public async Task G4_CSE_08_GivenNormalRows_WhenDryRun_ThenNoErrors()
    {
        var (_, admin) = await Onb.OrgAsync(fx, "r7g4-08s-" + G6());
        var tag = Onb.Hex(8);
        var batch = R5Imports.Id(await R3.CreatedJsonAsync(await R5Imports.UploadAsync(admin, "users", Onb.Csv(Onb.UsersHeader,
            UserRow("S1-" + tag, "Sam Plain", $"sam.{tag}@people.r3.test", "E-3001"),
            UserRow("S2-" + tag, Q("O'Neil, Rae"), $"rae.o-neil+ops.{tag}@people.r3.test")), "people.csv")));

        await R5Imports.DryRunAsync(admin, batch);
        var rows = await R5Imports.RowsAsync(admin, batch);

        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.True(Onb.S(r, "outcome") != "error", "a normal row is accepted: " + r.ToJsonString()));
    }
}
