using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using Onb = Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 fix round 3, the Compliance/Security review of FR-R7-1 and FR-R7-2 (CSE-FR3-n), QA qa26. Pins the reworked behaviour:
/// - CSE-FR3-1..3 (ExportPlan snapshot export): the export event is written in a short default transaction and COMMITTED by StreamAsync
///   before the first row is read; the read adopts the count's snapshot in a REPEATABLE READ scope that holds no lock, so another unit of
///   work of the same organization that writes an audit event (audit.audit_chain_head FOR UPDATE) is never blocked by an open download.
///   Driven at the service seam (AssetExport.ExportAsync inside a tenant scope with a signed-in actor, as ExportSnapshotTests.AsUserAsync),
///   which gives a deterministic point between "the stream object is returned" and "the first row is read".
/// - CSE-FR3-4 (a) and (b), CSE-FR3-6, CSE-FR3-8 (the expired report export content sweep): the retention stamp must have passed; a legal
///   hold on the stored FILE keeps the content too; ClearContentAsync stamps only files of the named attached_to_type; the bytes leave the
///   store only in phase 2 (RemoveClearedContentAsync), after phase 1 committed.
/// Each test owns its organization; setup rows are planted by SQL as the superuser (setup only); synthetic data only.
/// </summary>
public sealed class FixR4CseTests(TestDatabase fx)
{
    private static string G6() => Guid.NewGuid().ToString("N")[..6];

    private static string Trim(string s) => s.Length > 400 ? s[..400] : s;

    // ================================================================================================ CSE-FR3-1..3 export seam

    /// <summary>Runs <paramref name="work"/> as <paramref name="user"/> inside <paramref name="org"/>'s tenant scope (committed when it ends in scope).</summary>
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

    /// <summary>An organization with three exportable assets tagged prefix-1..3: (org, admin user, tags).</summary>
    private async Task<(Guid Org, Guid Admin, List<string> Tags)> AssetsOrgAsync(string key)
    {
        var (o, _) = await Onb.OrgAsync(fx, key + "-" + G6());
        var org = o.Org.OrgId;
        await R3Fix.RulesAsync(fx, org, o.Admin2Id, o.Org.AdminId, "exports", ("max_rows", 50000));
        var cls = await fx.ClassAsync(org, "Pump cse " + Onb.Hex(4));
        var room = await fx.LocationAsync(org, o.Org.SiteId, "Room cse " + Onb.Hex(4));
        var hex = Onb.Hex(6).ToUpperInvariant();
        var tags = new List<string>();
        for (var i = 1; i <= 3; i++)
        {
            var tag = $"C{hex}-{i}";
            await fx.AssetAsync(org, cls, room, tag);
            tags.Add(tag);
        }

        return (org, o.Org.AdminId, tags);
    }

    private static string Cells(IReadOnlyList<object?> row) => string.Join("|", row.Select(c => Convert.ToString(c, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact] // CSE-FR3-1: while an assets export is open and only partly read (first row taken, enumerator kept open), another unit of work of the same organization that writes an audit event (IAuditWriter: audit.audit_chain_head FOR UPDATE) completes within 10 s instead of waiting for the download to end; the read then finishes with every row
    public async Task CSE_FR3_1_GivenAssetsExportPartlyRead_WhenAnotherUnitOfWorkWritesAuditEvent_ThenItCompletesWithoutWaiting()
    {
        var (org, admin, tags) = await AssetsOrgAsync("r7cse-1");
        var probeAction = "qa.cse_fr3_1.probe";

        var (completedInTime, rows, probeError) = await AsUserAsync(org, admin, async (sp, _) =>
        {
            var file = await sp.GetRequiredService<AssetExport>().ExportAsync(null, false);
            var read = new List<string>();
            var e = file.Rows.GetAsyncEnumerator();
            Task<AuditRef>? probe = null;
            var inTime = false;
            try
            {
                Assert.True(await e.MoveNextAsync(), "setup: the export has a first row");
                read.Add(Cells(e.Current));
                // the ordinary audited write of another unit of work in the same organization (its own scope and connection, committed)
                probe = fx.RunAsync(org, s => s.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(probeAction, "qa_probe", Guid.NewGuid(), null, new { note = "synthetic" })));
                inTime = await Task.WhenAny(probe, Task.Delay(TimeSpan.FromSeconds(10))) == probe;
                while (await e.MoveNextAsync()) read.Add(Cells(e.Current)); // finish the read
            }
            finally
            {
                await e.DisposeAsync();
            }

            Exception? error = null;
            try
            {
                await probe!.WaitAsync(TimeSpan.FromSeconds(30)); // released by the end of the read at the latest
            }
            catch (Exception x)
            {
                error = x;
            }

            return (inTime, read, error);
        });

        Assert.True(completedInTime, "the audit write of another unit of work completed within 10 s while the export stream was open (no audit chain lock held across the download)");
        Assert.True(probeError is null, "the probe audit write succeeded: " + probeError);
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", probeAction)));
        Assert.Equal(3, rows.Count);
        Assert.All(tags, t => Assert.Single(rows, r => r.Contains(t, StringComparison.Ordinal)));
    }

    [Fact] // CSE-FR3-2/3: the one assets.export.created event (rowCount 3) is committed BEFORE the first row is read: a separate connection sees it right after ExportAsync returned the stream, before any enumeration; the read then has the three rows
    public async Task CSE_FR3_2_GivenAssetsExportReturned_WhenNotYetEnumerated_ThenExportEventAlreadyCommitted()
    {
        var (org, admin, tags) = await AssetsOrgAsync("r7cse-2");
        var seq = await Onb.SeqAsync(fx, org);

        var (seenBeforeRead, payloads, rows) = await AsUserAsync(org, admin, async (sp, _) =>
        {
            var file = await sp.GetRequiredService<AssetExport>().ExportAsync(null, false);
            // a separate connection (fx.CountAsync: its own application-role connection), before the first row is read
            var seen = await Onb.AuditSinceAsync(fx, org, AssetExport.ExportCreated, seq);
            var p = await Onb.PayloadsSinceAsync(fx, org, AssetExport.ExportCreated, seq);
            var read = new List<string>();
            await foreach (var row in file.Rows) read.Add(Cells(row));
            return (seen, p, read);
        });

        Assert.True(seenBeforeRead == 1, $"one {AssetExport.ExportCreated} committed and visible to another connection before the first row is read; found {seenBeforeRead}");
        var created = Assert.Single(payloads);
        // Developer (disclosed): the stored payload key may be snake_case, read both as CrR2Tests does
        var createdNode = JsonNode.Parse(created);
        Assert.Equal((decimal?)3m, R3Fix.FindNumber(createdNode, "rowCount") ?? R3Fix.FindNumber(createdNode, "row_count"));
        Assert.Equal(3, rows.Count);
        Assert.All(tags, t => Assert.Single(rows, r => r.Contains(t, StringComparison.Ordinal)));
        Assert.Equal(1L, await Onb.AuditSinceAsync(fx, org, AssetExport.ExportCreated, seq));
    }

    // ================================================================================================ CSE-FR3-4, -6, -8 content sweep

    private const string ContentCleared = "reporting.export.content_cleared";

    private async Task<Rpt.Ctx> ExportOrgAsync(string key)
    {
        var c = await Rpt.CtxAsync(fx, key + "-" + G6());
        for (var i = 0; i < 3; i++) await Inv.StockedAsync(fx, c.I, c.SiteA, 2m + i);
        await R3Fix.RulesAsync(fx, c, "reporting.export", ("max_rows", 50), ("queue_rows", 2), ("export_retention_days", 30), ("content_clear_days", 0));
        return c;
    }

    /// <summary>A queued saved-report export run to ready: (request id, file id) (as FixR4Tests.ReadyExportAsync).</summary>
    private async Task<(Guid Id, Guid File)> ReadyExportAsync(Rpt.Ctx c)
    {
        var report = await R3Fix.SaveOkAsync(c.Admin, "Stock cse " + Onb.Hex(6), R3Fix.Spec("ds_stock", ["part", "site", "on_hand"]));
        var q = await Onb.OpPostAsync(c.Admin, Onb.ReportExports, new { savedReportId = report });
        var qText = await q.Content.ReadAsStringAsync();
        Assert.True(q.StatusCode == HttpStatusCode.Accepted, $"setup: queued export request: 202, got {(int)q.StatusCode}: {qText}");
        var id = Guid.Parse((string)(JsonNode.Parse(qText) as JsonObject)!["id"]!);
        await R4Fix.RunQueuedAsync(fx, c.Org);
        var row = await RequestRowAsync(c.Org, id);
        Assert.True(row.StartsWith("ready|", StringComparison.Ordinal), "setup: the export is ready: " + row);
        return (id, Guid.Parse(row.Split('|')[2]));
    }

    private Task<string> RequestRowAsync(Guid org, Guid id) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn,
            "SELECT coalesce(status, '') || '|' || coalesce(failure_code, '-') || '|' || coalesce(file_id::text, '-') FROM app.report_export_request WHERE id = @i", ("i", id)));

    /// <summary>
    /// Setup (superuser, triggers off): the export is past expires_at by a day, and its retention stamp's retain_until is
    /// <paramref name="retainDays"/> days from today (negative = passed). Asserts the stamp exists, so a "kept" result is never vacuous.
    /// </summary>
    private async Task AgeAsync(Guid org, Guid id, int retainDays)
    {
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.report_export_request SET expires_at = now() - interval '1 day', updated_at = now() - interval '31 days' WHERE org_id = @o AND id = @i",
            ("o", org), ("i", id));
        var stamps = await fx.SuperExecWithoutTriggersAsync(
            $"UPDATE rules.retention_stamp SET retain_until = current_date + ({(retainDays < 0 ? retainDays - 1 : retainDays)}) WHERE org_id = @o AND record_id = @i", // F1938
            ("o", org), ("i", id));
        Assert.True(stamps >= 1, $"setup: the export {id} has a retention stamp ({stamps} updated)");
    }

    private async Task<bool> StoredAsync(Guid org, Guid file)
    {
        var key = await fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn, "SELECT storage_key FROM app.file_object WHERE id = @f", ("f", file)));
        await using var scope = fx.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IFileStore>().ExistsAsync(key);
    }

    private Task<bool> ClearedAtSetAsync(Guid org, Guid file) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<bool>(cn, "SELECT content_cleared_at IS NOT NULL FROM app.file_object WHERE id = @f", ("f", file)));

    /// <summary>The Worker's two entries: expiry (ready to expired), then the content sweep (both phases).</summary>
    private async Task SweepAsync(Guid org)
    {
        await using var scope = fx.Services.CreateAsyncScope();
        var jobs = scope.ServiceProvider.GetRequiredService<Wrenchwell.Hosting.OrganizationJobs>();
        await jobs.ExpireReportExportsAsync(org, CancellationToken.None);
        await jobs.ClearExpiredReportExportContentAsync(org, CancellationToken.None);
    }

    [Fact] // CSE-FR3-4 (a): of two exports expired a day ago (content_clear_days 0), the one whose retention stamp retain_until is still 30 days ahead keeps its bytes and content_cleared_at null; the one whose stamp passed is cleared (the sweep ran)
    public async Task CSE_FR3_4a_GivenExpiredExportWithRetentionStampInFuture_WhenSwept_ThenNotCleared()
    {
        var c = await ExportOrgAsync("r7cse-4a");
        var (kept, keptFile) = await ReadyExportAsync(c);
        var (due, dueFile) = await ReadyExportAsync(c);
        await AgeAsync(c.Org, kept, retainDays: 30);
        await AgeAsync(c.Org, due, retainDays: -1);
        var seq = await Onb.SeqAsync(fx, c.Org);

        await SweepAsync(c.Org);

        Assert.True(await StoredAsync(c.Org, keptFile), "retain_until in the future: the bytes stay");
        Assert.False(await ClearedAtSetAsync(c.Org, keptFile), "retain_until in the future: content_cleared_at stays null");
        Assert.Equal($"expired|-|{keptFile}", await RequestRowAsync(c.Org, kept));
        Assert.False(await StoredAsync(c.Org, dueFile), "control: the export whose stamp passed is cleared (bytes gone)");
        Assert.True(await ClearedAtSetAsync(c.Org, dueFile), "control: content_cleared_at set");
        var payload = Assert.Single(await Onb.PayloadsSinceAsync(fx, c.Org, ContentCleared, seq));
        Assert.Equal((decimal?)1m, R3Fix.FindNumber(JsonNode.Parse(payload), "cleared_count"));
    }

    [Fact] // CSE-FR3-4 (b): of two expired exports past their stamps, the one whose stored FILE (record type file, the file_object id) is under an active legal hold keeps its bytes and content_cleared_at null; the other is cleared; the one event counts cleared_count 1 and held_skipped 1
    public async Task CSE_FR3_4b_GivenExpiredExportWhoseFileIsUnderLegalHold_WhenSwept_ThenHeldKeptAndOtherCleared()
    {
        var c = await ExportOrgAsync("r7cse-4b");
        var (held, heldFile) = await ReadyExportAsync(c);
        var (free, freeFile) = await ReadyExportAsync(c);
        var hold = await c.Admin.PostAsync("/api/v1/records/holds", new { scopeKind = "record", scopeRecordId = heldFile, reason = "QA cse hold on a stored export file (synthetic)" });
        Assert.True(hold.IsSuccessStatusCode, $"setup: legal hold on the export's stored file: {(int)hold.StatusCode} {Trim(await hold.Content.ReadAsStringAsync())}");
        await AgeAsync(c.Org, held, retainDays: -1);
        await AgeAsync(c.Org, free, retainDays: -1);
        var seq = await Onb.SeqAsync(fx, c.Org);

        await SweepAsync(c.Org);

        Assert.True(await StoredAsync(c.Org, heldFile), "the export whose file is under a legal hold keeps its bytes");
        Assert.False(await ClearedAtSetAsync(c.Org, heldFile), "the held file's content_cleared_at stays null");
        Assert.Equal($"expired|-|{heldFile}", await RequestRowAsync(c.Org, held));
        Assert.False(await StoredAsync(c.Org, freeFile), "the export without a hold is cleared (bytes gone)");
        Assert.True(await ClearedAtSetAsync(c.Org, freeFile), "the unheld file's content_cleared_at is set");
        var payload = JsonNode.Parse(Assert.Single(await Onb.PayloadsSinceAsync(fx, c.Org, ContentCleared, seq)));
        Assert.Equal((decimal?)1m, R3Fix.FindNumber(payload, "cleared_count"));
        Assert.Equal((decimal?)1m, R3Fix.FindNumber(payload, "held_skipped"));
    }

    [Fact] // CSE-FR3-8: IFileService.ClearContentAsync(file, "report_export_request") on a file attached to another type (location) answers false and leaves content_cleared_at null; the same call with the file's own type answers true (control)
    public async Task CSE_FR3_8_GivenFileOfAnotherAttachedType_WhenClearContentAsReportExport_ThenFalseAndNotStamped()
    {
        var (o, _) = await Onb.OrgAsync(fx, "r7cse-8-" + G6());
        var org = o.Org.OrgId;
        // setup: a stored file attached to a location (synthetic content), committed in its own unit of work
        var stored = await fx.RunAsync(org, sp => sp.GetRequiredService<IFileService>()
            .StoreAsync("qa-cse8.txt", "text/plain", Encoding.UTF8.GetBytes("QA synthetic file"), "location", o.Org.SiteId));

        var answered = await fx.RunAsync(org, sp => sp.GetRequiredService<IFileService>().ClearContentAsync(stored.Id, ReportExportValues.AttachedType));

        Assert.False(answered, "ClearContentAsync of a location file named as a report export answers false");
        Assert.False(await ClearedAtSetAsync(org, stored.Id), "the location file's content_cleared_at stays null");
        Assert.True(await StoredAsync(org, stored.Id), "the location file's bytes stay");
        Assert.True(await fx.RunAsync(org, sp => sp.GetRequiredService<IFileService>().ClearContentAsync(stored.Id, "location")),
            "control: the same call with the file's own attached type answers true");
    }

    [Fact] // CSE-FR3-6: phase 1 (ReportExportRequestService.ClearExpiredContentAsync, committed) stamps content_cleared_at and leaves the bytes in the store; phase 2 (IFileService.RemoveClearedContentAsync) removes them
    public async Task CSE_FR3_6_GivenExpiredExport_WhenPhaseOneThenPhaseTwo_ThenBytesGoOnlyInPhaseTwo()
    {
        var c = await ExportOrgAsync("r7cse-6");
        var (id, file) = await ReadyExportAsync(c);
        await AgeAsync(c.Org, id, retainDays: -1);
        await using (var scope = fx.Services.CreateAsyncScope())
        {
            // setup: ready to expired (the Worker's expiry entry)
            await scope.ServiceProvider.GetRequiredService<Wrenchwell.Hosting.OrganizationJobs>().ExpireReportExportsAsync(c.Org, CancellationToken.None);
        }

        Assert.Equal($"expired|-|{file}", await RequestRowAsync(c.Org, id));

        var cleared = await fx.RunAsync(c.Org, sp => sp.GetRequiredService<ReportExportRequestService>().ClearExpiredContentAsync(CancellationToken.None));

        Assert.Equal(1, cleared);
        Assert.True(await ClearedAtSetAsync(c.Org, file), "after phase 1 committed: content_cleared_at is set");
        Assert.True(await StoredAsync(c.Org, file), "after phase 1: the bytes are still in the store (removed only after the stamp committed)");

        var removed = await fx.RunAsync(c.Org, sp => sp.GetRequiredService<IFileService>().RemoveClearedContentAsync(ReportExportValues.AttachedType));

        Assert.True(removed >= 1, $"phase 2 removed the stamped bytes ({removed})");
        Assert.False(await StoredAsync(c.Org, file), "after phase 2: the bytes are gone from the store");
        Assert.True(await ClearedAtSetAsync(c.Org, file));
    }
}
