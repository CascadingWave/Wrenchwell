using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R2a, CO-R7-13 (Run 6 Info batch, rulings register rows CO-R7-13/CSE-R6-48, /CSE-R6-31, /CSE-R6-30 and the Gate 3 notes), red first:
/// CSE-R6-27 an approved KPI version's effective_to cannot move without superseding it (WW001 ck_kpi_version_final; behaviour, not the migration
///   number). CSE-R6-28 a caller who cannot see a requisition's amount cannot approve (403 amount_unavailable, no totalUsd and no total in the
///   body or the message). CSE-R6-30 extension and correction audit rows carry the entity types work_order_clock_extension /
///   work_order_clock_correction (forward only). CSE-R6-31 canRequestPacket needs reports.view as well. CSE-R6-48 the asset packet strips the key
///   rate_per_hour without work_orders.view_costs at the asset's site. CSE-R6-49 GET /reports/packets labels asset (tag, else short code) and PM
///   (number) packets, null for a record the caller can no longer view. CSE-R6-50 the PM export stops at max + 1 (422 rowCount = max + 1).
///   CSE-R6-51 a non-site location id as an export siteId answers 404.
/// QA assumptions (each lives here once):
/// R2aQ1 (AC2 seam, untestable as written without production code): PurchasingAccess is a sealed concrete class with non-virtual methods and the
///   approve check (purchasing.approve) itself grants price visibility, so no substitution of today's services can narrow prices. The test looks
///   up, by reflection, an interface named IRequisitionPriceVisibility (any Wrenchwell assembly) with one method
///   Task&lt;bool&gt; SeesRequisitionPricesAsync(Guid requesterId, Guid siteId, CancellationToken ct) that RequisitionService consults, and replaces
///   it in a test host with a proxy answering false. Until the Developer adds that seam the test fails "seam missing".
/// R2aQ2 (AC8, AC9 counters): the per-PM live-target query runs only for a site-limited exporter and is not observable over HTTP; the proof is the
///   422 body (rowCount max + 1 = 6, main 12). The planning print readiness counter is not observable (same output); covered by the Run 6 planning
///   truncate test as the net.
/// Synthetic data only; every test owns its context key.
/// </summary>
public sealed class R2aInfoBatchTests(TestDatabase fx)
{
    private const string Api = "/api/v1";
    private const string Packets = Rpt.Base + "/packets";
    private const string ExtensionType = "work_order_clock_extension";
    private const string CorrectionType = "work_order_clock_correction";
    private const string ClockType = "work_order_clock";

    private static string Hex() => Guid.NewGuid().ToString("N")[..6];

    private static Dictionary<string, object?> D(params (string K, object? V)[] kv) => kv.ToDictionary(p => p.K, p => p.V);

    // ================================================================================================ CSE-R6-27 (AC1)

    [Fact] // CO-R7-13-AC1: as ww_app, effective_to = effective_from - 1 on the approved v1 (status unchanged) raises WW001 ck_kpi_version_final; the row is unchanged; approving a replacement v2 still supersedes v1 and bounds it; the superseded v1's effective_to cannot move afterwards
    public async Task CO_R7_13_AC1_GivenApprovedVersion_WhenEffectiveToClosedWithoutReplacement_ThenRefusedWw001()
    {
        var c = await Rpt.CtxAsync(fx, "r7r2a-kpi-guard");
        var v1 = await Rpt.VersionIdAsync(fx, c.Org, Rpt.Overdue, 1);
        const string read = "SELECT status || '|' || coalesce(effective_to::text, 'null') FROM app.kpi_definition_version WHERE id = @id";
        Assert.Equal("approved|null", await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, read, ("id", v1))));

        var ex = await fx.AsAppAsync(c.Org, cn => Sql.RaisesAsync(cn,
            "UPDATE app.kpi_definition_version SET effective_to = effective_from - 1, row_version = row_version + 1 WHERE id = @id", ("id", v1)));
        Assert.True(ex.SqlState == "WW001", $"expected WW001, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal("ck_kpi_version_final", ex.ConstraintName);
        Assert.Equal("approved|null", await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, read, ("id", v1))));

        // sibling: the replace path (approved > superseded with effective_to in the same update) still works
        var eff = (await Rpt.TodayAsync(fx, c.Org)).AddDays(10);
        await Rpt.DraftAndApproveAsync(c, Rpt.Overdue, "grace_days", 2, eff);
        Assert.Equal($"superseded|{Rpt.Day(eff.AddDays(-1))}", await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, read, ("id", v1))));
        var again = await fx.AsAppAsync(c.Org, cn => Sql.RaisesAsync(cn,
            "UPDATE app.kpi_definition_version SET effective_to = effective_to + 1, row_version = row_version + 1 WHERE id = @id", ("id", v1)));
        Assert.StartsWith("WW", again.SqlState, StringComparison.Ordinal);
    }

    // ================================================================================================ CSE-R6-28 (AC2, AC3)

    private async Task<(Inv.Ctx X, Guid Req)> SubmittedReqAsync(string key)
    {
        var x = await Inv.CtxAsync(fx, key);
        var (room, _) = await Inv.StoreroomAsync(fx, x, x.SiteA);
        var req = await Inv.ReqAsync(x.Admin, Inv.ReqBody(x.SiteA, await Inv.VendorAsync(x), Inv.ReqLine(await Inv.PartAsync(x), 24m, 100m, room)));
        await Inv.OkAsync(await Inv.SubmitAsync(x.Admin, req), "submit 2400.00 USD");
        return (x, req);
    }

    private static Task<HttpResponseMessage> ApproveWithAsync(ApiClient c, Guid req, params (string, object?)[] fields) =>
        Inv.ReqActionAsync(c, req, "approve", D([("splitAcknowledged", true), .. fields]));

    /// <summary>R2aQ1: the price-visibility seam the Developer adds, found by name; null when it does not exist yet.</summary>
    private static Type? PriceSeam()
    {
        _ = typeof(Wrenchwell.Modules.Purchasing.PurchasingAccess);
        return AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.GetName().Name?.StartsWith("Wrenchwell", StringComparison.Ordinal) == true)
            .SelectMany(a =>
            {
                try
                {
                    return a.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    return e.Types.OfType<Type>().ToArray();
                }
            })
            .FirstOrDefault(t => t.IsInterface && t.Name == "IRequisitionPriceVisibility" && t.GetMethod("SeesRequisitionPricesAsync") is not null);
    }

    [Fact] // CO-R7-13-AC2: an approver whose price visibility is narrowed to false (test seam) approving with a stale amount and with the right amount gets 403 amount_unavailable both times, with no totalUsd and no total figure in the body; the requisition stays submitted and nothing is audited
    public async Task CO_R7_13_AC2_GivenApproverWhoCannotSeePrices_WhenApproving_Then403AmountUnavailableAndNoTotal()
    {
        var seam = PriceSeam();
        Assert.True(seam is not null,
            "R2aQ1 seam missing: an interface IRequisitionPriceVisibility { Task<bool> SeesRequisitionPricesAsync(Guid requesterId, Guid siteId, CancellationToken ct) } registered in DI and consulted by the approve path");

        var (x, req) = await SubmittedReqAsync("r7r2a-req-hidden");
        var email = $"r7noprice.{Hex()}@{x.Code}.test";
        await fx.CreateUserAsync(x.Org, "Pat Noprice " + Hex(), email, BaselineRoles.Administrator);
        await using var host = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll(seam!);
            s.AddScoped(seam!, _ => DispatchProxy.Create(seam!, typeof(DenyPricesProxy)));
        }));
        var approver = await ApiClient.SignInWithEnrolmentAsync(host, x.Code, email, fx.Password);
        var rv = (int?)(await Inv.ReqViewAsync(x.Admin2, req))["rowVersion"];
        var seq = await Inv.MaxSeqAsync(fx, x.Org);

        foreach (var (amount, what) in new[] { (2000.00m, "stale amount"), (2400.00m, "right amount") })
        {
            var body = await R3Fix.RefusedCodeAsync(await ApproveWithAsync(approver, req, ("rowVersion", rv), ("amountUsd", amount)), 403, "amount_unavailable", what);
            Assert.DoesNotContain("totalUsd", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("2400", body, StringComparison.Ordinal);
        }

        Assert.Equal("submitted", await Inv.ReqStateAsync(fx, x.Org, req));
        Assert.Equal(0L, await Inv.AuditSinceAsync(fx, x.Org, "purchasing.requisition.approved", seq));
    }

    [Fact] // CO-R7-13-AC3: a normal approver (purchasing.approve, prices visible): a stale amount is 409 stale_amount with totalUsd, no amount is the validation refusal naming amountUsd (422 on main, the entry's "400" is the same ValidationException), the right amount approves
    public async Task CO_R7_13_AC3_GivenNormalApprover_WhenStaleMissingAndRightAmount_ThenUnchanged()
    {
        var (x, req) = await SubmittedReqAsync("r7r2a-req-normal");
        var rv = (int?)(await Inv.ReqViewAsync(x.Admin2, req))["rowVersion"];

        var stale = await R3Fix.RefusedCodeAsync(await ApproveWithAsync(x.Admin2, req, ("rowVersion", rv), ("amountUsd", 2000.00m)), 409, "stale_amount", "stale amount");
        Assert.Contains("totalUsd", stale, StringComparison.Ordinal);
        var missing = await R4Fix.BodyAsync(await ApproveWithAsync(x.Admin2, req, ("rowVersion", rv)), 422, "no amount");
        Assert.Contains("amountUsd", missing, StringComparison.Ordinal);
        await Inv.OkAsync(await ApproveWithAsync(x.Admin2, req, ("rowVersion", rv), ("amountUsd", 2400.00m)), "right amount");
        Assert.Equal("approved", await Inv.ReqStateAsync(fx, x.Org, req));
    }

    // ================================================================================================ CSE-R6-30 (AC4)

    private Task<long> AuditByTypeAsync(Guid org, string type, Guid id) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_type = @t AND entity_id = @id",
            ("a", R1b.ClockRetargeted), ("t", type), ("id", id));

    private static async Task<Guid> RequestedExtensionAsync(ApiClient c, Guid wo, Guid clock, DateOnly newDue)
    {
        await R6aQa.OkOrCreatedAsync(await R1b.ExtendAsync(c, wo, clock, newDue, "Parts on back order (synthetic R2a)"), "extension request");
        return R1b.Id(R1b.Items(R1b.DeadlineOf(await R1b.ClocksAsync(c, wo), clock), "extensions").Single(e => (string?)e["status"] == "requested"));
    }

    [Fact] // CO-R7-13-AC4: extensions approved, withdrawn by the requester, withdrawn by the order's cancel and by the order's close, and a clock correction: each workorders.clock.retargeted row is filed under work_order_clock_extension / work_order_clock_correction with the row id, none under work_order_clock for those ids
    public async Task CO_R7_13_AC4_GivenExtensionsAndCorrection_WhenAuditQueriedByEntityType_ThenOwnTypes()
    {
        var x = await WoQa.SetupAsync(fx, "r7r2a-clk-types");
        var today = R1b.LocalToday(R1b.Chicago);
        var tid = R1b.Id(await R1b.TemplateAsync(x.Admin, R1b.ClockVersion(30, extensionMaxCount: 3, extensionCapDays: 120, effectiveFrom: today)));
        await R1b.BackdateTemplateAsync(fx, tid, today.AddDays(-60));
        var admin2 = await fx.Admin2Async(x.O);

        // order A: approved (e1), withdrawn by its requester (e2), then a correction
        var woA = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        await R1b.BackdateOrderAsync(fx, woA, 20);
        var viewA = await R1b.StartClockOkAsync(x.Admin, woA, tid, DateTimeOffset.UtcNow.AddDays(-5));
        var clockA = R1b.Id(viewA);
        var startA = R1b.ParseDay(viewA["startLocalDate"]);
        var e1 = await RequestedExtensionAsync(x.Admin, woA, clockA, startA.AddDays(60));
        await R1b.OkAsync(await R1b.DecideAsync(admin2, woA, clockA, e1, approve: true), "approve e1");
        var e2 = await RequestedExtensionAsync(x.Admin, woA, clockA, startA.AddDays(90));
        await R1b.OkAsync(await R1b.WithdrawAsync(x.Admin, woA, clockA, e2), "requester withdraws e2");

        // order D: a clock correction (the PMS21_AC4 setup)
        var woD = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        await R1b.BackdateOrderAsync(fx, woD, 20);
        var clockD = R1b.Id(await R1b.StartClockOkAsync(x.Admin, woD, tid, DateTimeOffset.UtcNow.AddDays(-5)));
        await R1b.OkAsync(await R1b.CorrectAsync(x.Admin, woD, clockD, DateTimeOffset.UtcNow.AddDays(-8), "Leak was reported on the earlier shift (R2a)"), "correct start");
        var correction = await fx.AsAppAsync(x.Org, cn => Sql.ScalarAsync<Guid>(cn, "SELECT id FROM app.work_order_clock_correction WHERE clock_id = @c", ("c", clockD)));

        // order B: e3 withdrawn by the order's cancel
        var woB = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        var viewB = await R1b.StartClockOkAsync(x.Admin, woB, tid, DateTimeOffset.UtcNow);
        var e3 = await RequestedExtensionAsync(x.Admin, woB, R1b.Id(viewB), R1b.ParseDay(viewB["startLocalDate"]).AddDays(60));
        await WoQa.StepAsync(x.Admin, woB, "cancel", reasonId: await R4Assets.ListValueAsync(fx, x.Org, WoQa.ListCancel, "duplicate"));

        // order C: e4 withdrawn by the order's close
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "r2aclk", x.O.Org.SiteId);
        var asset = await R6aQa.LowRiskAssetAsync(fx, x, "Low-risk fan r2aclk");
        var woC = await R6aQa.InProgressAsync(fx, x, tec, x.TypeRoutinePm, [asset]);
        var viewC = await R1b.StartClockOkAsync(x.Admin, woC, tid, DateTimeOffset.UtcNow);
        var e4 = await RequestedExtensionAsync(x.Admin, woC, R1b.Id(viewC), R1b.ParseDay(viewC["startLocalDate"]).AddDays(60));
        await R6aQa.CompleteOkAsync(tec.Client, woC, await R6aQa.CloseoutBodyForAsync(tec.Client, woC));
        if (await fx.DbStatusAsync(x.Org, woC) != "closed") await WoQa.OkAsync(await R6aQa.CloseAsync(x.Admin, woC), "close");
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, woC));
        foreach (var (e, status) in new[] { (e3, "withdrawn"), (e4, "withdrawn") })
            Assert.Equal(status, await fx.AsAppAsync(x.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT status FROM app.work_order_clock_extension WHERE id = @id", ("id", e))));

        var wrong = new List<string>();
        foreach (var (e, what, atLeast) in new[] { (e1, "e1 requested + approved", 2L), (e2, "e2 requested + withdrawn", 2L), (e3, "e3 withdrawn by cancel", 2L), (e4, "e4 withdrawn by close", 2L) })
        {
            var own = await AuditByTypeAsync(x.Org, ExtensionType, e);
            var clockTyped = await AuditByTypeAsync(x.Org, ClockType, e);
            if (own < atLeast || clockTyped != 0) wrong.Add($"{what}: {own} under {ExtensionType} (want >= {atLeast}), {clockTyped} under {ClockType} (want 0)");
        }

        var corrOwn = await AuditByTypeAsync(x.Org, CorrectionType, correction);
        var corrClock = await AuditByTypeAsync(x.Org, ClockType, correction);
        if (corrOwn != 1 || corrClock != 0) wrong.Add($"correction: {corrOwn} under {CorrectionType} (want 1), {corrClock} under {ClockType} (want 0)");
        Assert.True(wrong.Count == 0, "CSE-R6-30 entity types: " + string.Join("; ", wrong));
    }

    // ================================================================================================ CSE-R6-31 (AC5)

    private async Task<Guid> PlantPmAsync(Rpt.Ctx c, string number, string name)
    {
        var schedule = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_schedule (org_id, id, number, name, state, work_order_type_id, priority_id, lead_time_days, early_completion_rule, created_by, updated_by)
            VALUES (@o, @id, @num, @name, 'active', @type, @prio, 7, 'from_previous_due', @a, @a)
            """, ("o", c.Org), ("id", schedule), ("num", number), ("name", name), ("type", c.X.TypeRoutinePm), ("prio", c.X.PrioRoutine), ("a", c.AdminId));
        return schedule;
    }

    private static readonly string[] PacketBase = ["records.export", "reports.export", "assets.view", "work_orders.view", "scheduling.view"];

    private static Dictionary<string, object?> PacketBody(string type, Guid id) => new()
    {
        ["kind"] = "record_packet", ["entityType"] = type, ["entityId"] = id, ["formats"] = new[] { "readable", "electronic" },
    };

    [Fact] // CO-R7-13-AC5: records.export (all sites) + reports.export WITHOUT reports.view: canRequestPacket false on the asset, PM schedule and work order views; the same plus reports.view: true on all three; the first user's direct request still queues (the service is unchanged)
    public async Task CO_R7_13_AC5_GivenNoReportsView_WhenRecordsOpened_ThenCanRequestPacketFalse()
    {
        var c = await Rpt.CtxAsync(fx, "r7r2a-pk-button");
        var wo = await Rpt.OrderAtAsync(fx, c, siteB: false);
        var pm = await PlantPmAsync(c, "PM-" + Hex(), "Monthly pump service (QA R2a)");
        var noView = await c.PermsAsync(fx, "r2apknov", [], PacketBase);
        var withView = await c.PermsAsync(fx, "r2apkview", [], [.. PacketBase, "reports.view"]);
        string[] paths = [$"{Api}/assets/{c.X.PlainAsset}", $"{Api}/scheduling/pm/{pm}", $"{Api}/work-orders/{wo}"];

        var wrong = new List<string>();
        foreach (var path in paths)
        {
            var first = await R4Fix.Ok2xxAsync(await noView.Client.GetAsync(path), "GET " + path + " (no reports.view)");
            if (Rpt.B(first, "canRequestPacket") != false) wrong.Add($"{path}: no reports.view gets canRequestPacket {Rpt.B(first, "canRequestPacket")?.ToString() ?? "null"}");
            var second = await R4Fix.Ok2xxAsync(await withView.Client.GetAsync(path), "GET " + path + " (reports.view)");
            if (Rpt.B(second, "canRequestPacket") != true) wrong.Add($"{path}: with reports.view gets canRequestPacket {Rpt.B(second, "canRequestPacket")?.ToString() ?? "null"}");
        }

        Assert.True(wrong.Count == 0, "CSE-R6-31: " + string.Join("; ", wrong));
        await R4Fix.Ok2xxAsync(await Rpt.WriteAsync(noView.Client, R4Fix.Exports, PacketBody("asset", c.X.PlainAsset)), "the direct request still queues");
    }

    // ================================================================================================ CSE-R6-48 (AC6)

    private async Task<Dictionary<string, byte[]>> PacketZipAsync(Guid org, ApiClient client, string type, Guid id)
    {
        var packet = Inv.Id(await R4Fix.Ok2xxAsync(await Rpt.WriteAsync(client, R4Fix.Exports, PacketBody(type, id)), $"request {type} packet"));
        JsonObject? job = null;
        for (var i = 0; i < 5 && (job is null || !R4Fix.IsReady(job)); i++)
        {
            await R4Fix.RunQueuedAsync(fx, org);
            job = await R4Fix.Ok2xxAsync(await client.GetAsync($"{R4Fix.Exports}/{packet}"), "GET packet");
            Assert.False(R4Fix.IsFailed(job), $"the {type} packet did not fail: " + job.ToJsonString());
        }

        Assert.True(job is not null && R4Fix.IsReady(job), $"the {type} packet is ready: " + job?.ToJsonString());
        return await R4Fix.UnzipAsync(await R4Fix.DownloadPacketAsync(client, packet));
    }

    [Fact] // CO-R7-13-AC6 (ruling RS): asset.downtime_rate_set carries rate_per_hour: the packet of a requester with work_orders.view_costs shows it in the audit trail; a requester without it gets no rate_per_hour key anywhere and the index says costs are not included; the asset detail still returns the rate to that viewer (packet only)
    public async Task CO_R7_13_AC6_GivenDowntimeRate_WhenPacketWithoutViewCosts_ThenRatePerHourAbsent()
    {
        var c = await Rpt.CtxAsync(fx, "r7r2a-pk-rate");
        var asset = c.X.PlainAsset;
        await Inv.OkAsync(await c.Admin.PostAsync($"{Api}/assets/{asset}/downtime-rate", new { ratePerHour = 90m, note = "Line stop cost (QA R2a)" }), "set rate 90");
        await Inv.OkAsync(await c.Admin.PostAsync($"{Api}/assets/{asset}/downtime-rate", new { ratePerHour = 120.50m, note = "Revised line stop cost (QA R2a)" }), "set rate 120.50");
        var plain = await c.PermsAsync(fx, "r2apkrate", [], "records.export", "reports.export", "reports.view", "assets.view");

        var withCosts = await PacketZipAsync(c.Org, c.Admin, "asset", asset);
        Assert.Contains("rate_per_hour", Encoding.UTF8.GetString(withCosts["records/audit_trail.json"]), StringComparison.Ordinal);

        var without = await PacketZipAsync(c.Org, plain.Client, "asset", asset);
        var leaks = without.Where(e => Encoding.UTF8.GetString(e.Value).Contains("rate_per_hour", StringComparison.Ordinal)).Select(e => e.Key).ToList();
        Assert.True(leaks.Count == 0, "no rate_per_hour key without work_orders.view_costs: " + string.Join(", ", leaks));
        Assert.Contains("Cost figures are not included", Encoding.UTF8.GetString(without["index.html"]), StringComparison.Ordinal);

        // Run 9 R5 (disclosed amendment, register K703, for a ruling): PEN-31-AC8 / K673 omit the rate from the asset detail for a caller without work order access; the packet assertions are unchanged
        var res = await plain.Client.GetAsync($"{Api}/assets/{asset}");
        var body = await res.Content.ReadAsStringAsync();
        var detail = await R4Fix.Ok2xxAsync(res, "GET asset (no work order access)");
        Assert.False(detail.ContainsKey("downtimeRate"), "no downtimeRate key for a caller without work order access: " + body);
        Assert.DoesNotContain("120.5", body, StringComparison.Ordinal);
    }

    // ================================================================================================ CSE-R6-49 (AC7)

    [Fact] // CO-R7-13-AC7: the caller's own packets list recordNumber = the work order number, the asset tag (else short code), the PM number, and null (no error) for a packet whose asset the caller can no longer view
    public async Task CO_R7_13_AC7_GivenOwnPackets_WhenListed_ThenLabelsByRecordTypeAndNullWhenUnseen()
    {
        var c = await Rpt.CtxAsync(fx, "r7r2a-pk-labels");
        var u = await c.MixedAsync(fx, "r2apklbl", ["records.export", "reports.export", "reports.view", "work_orders.view", "scheduling.view"], ["assets.view"]);
        var wo = await Rpt.OrderAtAsync(fx, c, siteB: false);
        var pmNumber = "PM-0007";
        var pm = await PlantPmAsync(c, pmNumber, "Quarterly chiller check (QA R2a)");
        var hidden = c.X.Site2Asset;
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync($"{Api}/assets/{hidden}")).StatusCode); // precondition: not viewable

        var woPacket = Inv.Id(await R4Fix.Ok2xxAsync(await Rpt.WriteAsync(u.Client, R4Fix.Exports, PacketBody("work_order", wo)), "WO packet"));
        var assetPacket = Inv.Id(await R4Fix.Ok2xxAsync(await Rpt.WriteAsync(u.Client, R4Fix.Exports, PacketBody("asset", c.X.PlainAsset)), "asset packet"));
        var pmPacket = Inv.Id(await R4Fix.Ok2xxAsync(await Rpt.WriteAsync(u.Client, R4Fix.Exports, PacketBody("pm_schedule", pm)), "PM packet"));
        var unseenPacket = Guid.CreateVersion7(); // setup: a packet requested while the asset was still in view
        await fx.SuperExecAsync("""
            INSERT INTO app.background_job_record (org_id, id, job_kind, status, queued_at, related_type, related_id, created_by, updated_by)
            VALUES (@o, @id, 'record_packet', 'cancelled', now(), 'asset', @r, @u, @u)
            """, ("o", c.Org), ("id", unseenPacket), ("r", hidden), ("u", u.Id));

        var woNumber = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT number FROM app.work_order WHERE id = @id", ("id", wo)));
        var assetLabel = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT coalesce(nullif(tag, ''), short_code) FROM app.asset WHERE id = @id", ("id", c.X.PlainAsset)));

        var res = await u.Client.GetAsync(Packets);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var items = R4Fix.ItemsOf(await R4Fix.JsonOfAsync(res));
        string? Label(Guid id) => Rpt.S(items.Single(p => Rpt.S(p, "id") == id.ToString()), "recordNumber");
        Assert.Equal(woNumber, Label(woPacket));
        Assert.Equal(assetLabel, Label(assetPacket));
        Assert.Equal(pmNumber, Label(pmPacket));
        Assert.Null(Label(unseenPacket));
    }

    // ================================================================================================ CSE-R6-50 (AC8)

    private async Task<string> PlantLivePmsAsync(Rpt.Ctx c, int n)
    {
        var tag = "R2A" + Hex().ToUpperInvariant();
        for (var i = 0; i < n; i++)
        {
            var pm = await PlantPmAsync(c, $"PM-{tag}-{i:00}", $"Lube route {tag} {i:00} (QA R2a)");
            await fx.SuperExecWithoutTriggersAsync("""
                INSERT INTO app.pm_trigger (org_id, id, pm_schedule_id, kind, sequence, params, created_by, updated_by)
                VALUES (@o, uuidv7(), @p, 'calendar', 0, '{"interval_n":1,"interval_unit":"months","mode":"fixed","anchor_date":"2026-11-05"}'::jsonb, @a, @a)
                """, ("o", c.Org), ("p", pm), ("a", c.AdminId));
            await fx.SuperExecWithoutTriggersAsync("""
                INSERT INTO app.pm_target (org_id, id, pm_schedule_id, target_type, asset_id, site_id, created_by, updated_by)
                VALUES (@o, uuidv7(), @p, 'asset', @asset, @site, @a, @a)
                """, ("o", c.Org), ("p", pm), ("asset", c.X.PlainAsset), ("site", c.SiteA), ("a", c.AdminId));
        }

        return tag;
    }

    [Fact] // CO-R7-13-AC8: exports.max_rows 5 and 12 live PMs for a Site A exporter: 422 export_too_large with maxRows 5 and rowCount 6 (the loop stops at max + 1), no export event; with 4 live PMs the export succeeds and the event reports 4 rows
    public async Task CO_R7_13_AC8_GivenTwelvePmsAndCapFive_WhenExported_ThenStopsAtMaxPlusOne()
    {
        var c = await Rpt.CtxAsync(fx, "r7r2a-pm-cap");
        var tag = await PlantLivePmsAsync(c, 12);
        await R3Fix.RulesAsync(fx, c, "exports", ("max_rows", 5));
        var exporter = await c.PermsAsync(fx, "r2apmexp", [c.SiteA], "scheduling.view", "scheduling.export");
        var seq = await Rpt.SeqAsync(fx, c.Org);

        await R3Fix.TooLargeAsync(await exporter.Client.GetAsync($"{Api}/scheduling/pm/export?q={tag}&state=all"), 6, 5, "PM export over the cap");
        Assert.Equal(0L, await Rpt.AuditSinceAsync(fx, c.Org, "scheduling.export.created", seq));

        var small = await Rpt.CtxAsync(fx, "r7r2a-pm-cap4");
        var tag4 = await PlantLivePmsAsync(small, 4);
        await R3Fix.RulesAsync(fx, small, "exports", ("max_rows", 5));
        var exporter4 = await small.PermsAsync(fx, "r2apmexp4", [small.SiteA], "scheduling.view", "scheduling.export");
        var seq4 = await Rpt.SeqAsync(fx, small.Org);
        var sheet = await R3Fix.StreamedCsvAsync(exporter4.Client, $"{Api}/scheduling/pm/export?q={tag4}&state=all");
        Assert.Equal(4, sheet.DataRows);
        Assert.Matches("\"row_count\"\\s*:\\s*4", await Rpt.AuditTextAsync(fx, small.Org, "scheduling.export.created", seq4));
    }

    // ================================================================================================ CSE-R6-51 (AC10)

    [Fact] // CO-R7-13-AC10: the work order, request and run log exports with siteId = a room inside Site A answer 404 with no export event (like an unknown id and another organization's site); the real site exports as before
    public async Task CO_R7_13_AC10_GivenNonSiteLocationId_WhenExported_Then404()
    {
        var c = await Rpt.CtxAsync(fx, "r7r2a-site-root");
        var other = await Rpt.CtxAsync(fx, "r7r2a-site-root-b");
        var room = c.X.S.Room1;
        string[] routes = [$"{Api}/work-orders/export.csv", $"{Api}/requests/export.csv", $"{Api}/automation/runs/export.csv"];
        var seq = await Rpt.SeqAsync(fx, c.Org);

        var wrong = new List<string>();
        foreach (var route in routes)
        {
            foreach (var (site, what) in new[] { (room, "a room of Site A"), (other.SiteA, "another organization's site"), (Guid.CreateVersion7(), "an unknown id") })
            {
                var res = await c.Admin.GetAsync($"{route}?siteId={site}");
                if (res.StatusCode != HttpStatusCode.NotFound) wrong.Add($"{route} with {what}: {(int)res.StatusCode}");
            }
        }

        Assert.True(wrong.Count == 0, "CSE-R6-51: " + string.Join("; ", wrong));
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action LIKE '%export%'", ("s", seq)));
        foreach (var route in routes) await R3Fix.StreamedCsvAsync(c.Admin, $"{route}?siteId={c.SiteA}");
    }

    // ================================================================================================ AC11 isolation

    [Fact] // CO-R7-13-AC11: organization B does not see A's packet in its list, cannot read A's extension audit rows (under any entity type) and gets 404 for A's site id on the work order export; A reads its own extension row under the new type
    public async Task CO_R7_13_AC11_GivenTwoOrganizations_WhenBReadsA_ThenNothing()
    {
        var a = await Rpt.CtxAsync(fx, "r7r2a-iso-a");
        var b = await Rpt.CtxAsync(fx, "r7r2a-iso-b");
        var wo = await Rpt.OrderAtAsync(fx, a, siteB: false);
        var packet = Inv.Id(await R4Fix.Ok2xxAsync(await Rpt.WriteAsync(a.Admin, R4Fix.Exports, PacketBody("work_order", wo)), "A's packet"));
        var tid = R1b.Id(await R1b.TemplateAsync(a.Admin, R1b.ClockVersion(30, extensionMaxCount: 2, extensionCapDays: 120, effectiveFrom: R1b.LocalToday(R1b.Chicago))));
        var view = await R1b.StartClockOkAsync(a.Admin, wo, tid, DateTimeOffset.UtcNow);
        var ext = await RequestedExtensionAsync(a.Admin, wo, R1b.Id(view), R1b.ParseDay(view["startLocalDate"]).AddDays(60));

        var bList = await b.Admin.GetAsync(Packets);
        Assert.Equal(HttpStatusCode.OK, bList.StatusCode);
        Assert.DoesNotContain(R4Fix.ItemsOf(await R4Fix.JsonOfAsync(bList)), p => Rpt.S(p, "id") == packet.ToString());
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @id", ("id", ext)));
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Api}/work-orders/export.csv?siteId={a.SiteA}")).StatusCode);
        Assert.Equal(1L, await AuditByTypeAsync(a.Org, ExtensionType, ext)); // red on main (typed work_order_clock); the negative control of B's zero
    }
}

/// <summary>R2aQ1: a proxy of the Developer's price-visibility seam that answers "cannot see prices".</summary>
public class DenyPricesProxy : DispatchProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        targetMethod?.ReturnType == typeof(Task<bool>) ? Task.FromResult(false)
        : targetMethod?.ReturnType == typeof(ValueTask<bool>) ? new ValueTask<bool>(false)
        : targetMethod?.ReturnType == typeof(bool) ? false
        : throw new NotSupportedException("R2aQ1 seam: unexpected member " + targetMethod?.Name);
}
