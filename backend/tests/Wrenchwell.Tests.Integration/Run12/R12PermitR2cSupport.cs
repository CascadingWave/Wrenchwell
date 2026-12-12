using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Api.Endpoints;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R2c QA helpers (SAF-49 program review list, SAF-52 offline server half, SAF-53 permit board, ruling F683 permit retention), written red
/// first. Synthetic data only. Builds on R12Prm (the R2b world, fixture permits_r2.pack.json, unchanged), R12Rec (role templates, shipped packs,
/// links, lock row), R12Proc (work orders), R5 (permit signing, jobs) and R9Clk (ONE mutable API clock). QA seams assumed (each lives here
/// once; the Developer honours them or raises them at Gate 4):
/// N1. Clocks: the permit instants and the expiry, reminder and review sweeps run on the DATABASE clock (K749). The board, offline and review
///     worlds therefore set R9Clk.Now to the database clock plus 30 minutes (<see cref="NowWorldAsync"/>; role assignments take effect from
///     their real creation time, so IClock may not lag it), never the 2027 dates; a permit's issue and end, and a device's cache and occurred
///     times, are set relative to the database clock (R12Prm.DbTimesAsync). A "next day" of a daily sweep is made by moving
///     R9Clk.Now one day on AND moving that permit's reminder_log claim rows (local_day, due_local_date) one day back (set-up SQL, triggers off),
///     so the test holds whichever clock the claim's day is taken from.
/// N2. Board: GET /permits?siteId&amp;status&amp;templateId&amp;subjectKind&amp;cursor answers {items: PermitBoardRow[], nextCursor} (Work.Contracts
///     PermitBoardRow, camelCase). A siteId outside the caller's sites (another organization's site included) answers 404 with the same body
///     as an unknown permit id (spec R2 section 5; the entry SAF-53-AC4 "empty list" is superseded by the kickoff and the spec - QA assumption).
///     Without siteId the board lists the caller's sites only.
/// N3. Alerts: every notice about a permit carries app.notification.subject_record_id = the permit id; recipients are counted per person
///     about the permit (type not pinned for the lead reminder, which may stay work_order_permit_expiring or move to permit_expiry). Recipient
///     set = the enterer, the slot 1 signer and the site's Supervisor baseline role holders (WorkOrderNotices.SupervisorsAsync).
/// N4. Review list: GET /permits/review-list?siteId&amp;templateId&amp;from&amp;to&amp;needsReview answers {items: PermitReviewListRow[]} (reports.view,
///     site scoped, the same 404 rule as N2). from/to bound the permit's issue day (site-local).
/// N5. Program review records (shipped safety_permits, record type permit_program_review, F544): the fields are read from the type's current
///     layout (any shape the Developer ships); the coordinator links permits with POST /pack-records/{id}/links {linkKind "permit", targetId}
///     and signs with meaning program_reviewed through the record's sign action POST /pack-records/{id}/sign (simple level; the record type has no slots): the
///     record is then closed and locked; with no open permit link the signature is 422 review_needs_permits and nothing is signed. A permit
///     cancelled with problems_noted is linked (kind permit) by the cancel to the OPEN permit_program_review record of the permit's site,
///     created when the site has none (QA reading of F544 "is added to the site's permit_program_review record").
/// N6. Review reminder: PermitProgramReviewJobs (Wrenchwell.Hosting, static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken))
///     claims app.reminder_log rows of item_type permit_program_review (one per permit) for a permit whose link (F544; else issued_at) is
///     program_review_months old by the site's date, not linked by a CLOSED review; ONE notice permit_program_review_due per site per day to the
///     site's Safety Coordinator role-template holders, and one workorders.permit.review_reminder_sent per notice.
/// N7. Offline start: POST /work-orders/{id}/transitions carries permitCachedAt (the device's cache time) and offlineReason (Work.Contracts
///     TransitionRequest, additive). A start with permitCachedAt writes workorders.permit.started_on_cache (entity = the permit) for each open
///     permit of the order's safety closure (own, asset/location subject, linked), and a supervisor notice permit_offline_start; when a permit
///     was cancelled or expired after permitCachedAt, or occurredAt - permitCachedAt exceeds the version's offline_staleness_minutes,
///     workorders.permit.offline_start_flagged and the notice permit_offline_start_invalid to the site supervisors. The start itself is applied
///     at its occurred time; nothing is discarded. All in the start's transaction: an audit failure leaves no start, no flag, no notice.
/// N8. Feed: MobileFeedAssembler.WorkOrderDetailsAsync as the caller; detail.permits[] (Mobile.Contracts WorkOrderSyncDetail.Permits) and
///     detail.permit carry id, status, templateCode, hardStop, offlineAllowed, offlineStalenessMinutes, syncedAt, subjectKind.
/// N9. GET /permits/status items add offlineAllowed and stalenessMinutes (the version's limit, else the organization rule).
/// N10. F683: the loader registers one rules.record_type per pack permit template (pack_code = the pack, table app.work_order_permit, trigger
///     cancelled, regulated, purge false; its code contains the template code) with a pack_default policy (org_id null) of the template version
///     period; a cancel stamps that record type with that policy; the system never writes an org_override row.
/// </summary>
public static class R12Prc
{
    public const string ReviewList = R12Prm.Permits + "/review-list";
    public const string StatusPath = R12Prm.Permits + "/status";
    public const string WorkOrders = R12Prm.V1 + "/work-orders";
    public const string ShippedPermits = "safety_permits";
    public const string ReviewType = "permit_program_review";
    public const string ReviewMeaning = "program_reviewed";
    public const string ReviewNeedsPermits = "review_needs_permits";
    public const string SafetyCoordinator = "safety_coordinator";
    public const string ItemProgramReview = "permit_program_review";
    public const string Basement = "Plant basement has no signal, supervisor on site";
    public const string LateReason = "Recorded offline on the device (QA)";

    // notification types (manifest, S26)
    public const string Expiry = "permit_expiry";
    public const string ProgramReviewDue = "permit_program_review_due";
    public const string OfflineStart = "permit_offline_start";
    public const string OfflineStartInvalid = "permit_offline_start_invalid";

    // events (spec R2 section 7)
    public const string PastEndAlertSent = "workorders.permit.past_end_alert_sent";
    public const string StartedOnCache = "workorders.permit.started_on_cache";
    public const string OfflineStartFlagged = "workorders.permit.offline_start_flagged";
    public const string ReviewReminderSent = "workorders.permit.review_reminder_sent";
    public const string ReminderSent = "workorders.permit.reminder_sent";
    public const string PackSignatureSigned = "records.packsignature.signed";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    // ------------------------------------------------------------------------------------------- worlds (N1)

    /// <summary>N1: IClock is the database clock plus this margin (role assignments take effect from their real creation time, AccessEvaluator).</summary>
    public const int ClockMarginMinutes = 30;

    /// <summary>R9Clk.Now := the database clock + <see cref="ClockMarginMinutes"/>; the database instant read.</summary>
    public static async Task<DateTimeOffset> AlignAsync(TestDatabase fx)
    {
        var db = await R12Prm.DbNowAsync(fx);
        Now = await WorldStartAsync(fx, db);
        return db;
    }

    /// <summary>
    /// Run 12 Gate 4 (Developer ruling F1073, root cause of the F964 flake): the start instant of a database-clock world: the database clock plus
    /// <see cref="ClockMarginMinutes"/>, kept inside the database clock's own UTC audit day. A world built in the last half hour of a UTC day would
    /// otherwise write its API rows on the next audit day while its fixture rows (the system clock) are still written on the earlier one, the
    /// seal-day interleave of F964. Near midnight the start is the last second of the day (still ahead of every fixture row of the build); in the
    /// last <see cref="MidnightGuardMinutes"/> minutes the build first waits for the database clock to pass midnight (at most that long).
    /// </summary>
    public static async Task<DateTimeOffset> WorldStartAsync(TestDatabase fx, DateTimeOffset? db = null)
    {
        var at = db ?? await R12Prm.DbNowAsync(fx);
        var (start, wait) = WorldStart(at);
        if (wait <= TimeSpan.Zero) return start;
        await Task.Delay(wait);
        return WorldStart(await R12Prm.DbNowAsync(fx)).Start;
    }

    /// <summary>F1073 (pure): the world start for the database instant <paramref name="db"/>, and how long to wait first (zero: build now).</summary>
    public static (DateTimeOffset Start, TimeSpan Wait) WorldStart(DateTimeOffset db)
    {
        var utc = db.ToUniversalTime();
        var nextMidnight = new DateTimeOffset(utc.Date.AddDays(1), TimeSpan.Zero);
        var start = utc.AddMinutes(ClockMarginMinutes);
        if (start < nextMidnight) return (start, TimeSpan.Zero);
        if (nextMidnight - utc <= TimeSpan.FromMinutes(MidnightGuardMinutes)) return (nextMidnight.AddMinutes(ClockMarginMinutes), nextMidnight - utc + TimeSpan.FromSeconds(2));
        return (nextMidnight.AddSeconds(-1), TimeSpan.Zero);
    }

    /// <summary>F1073: the minutes before a UTC midnight in which a world build waits for the next audit day instead of starting.</summary>
    public const int MidnightGuardMinutes = 3;

    /// <summary>
    /// The R2b world (R12Prm.WorldAsync, same people and roles) with IClock aligned to the database clock (N1). The fixture permits_r2.pack.json
    /// is loaded with its content dates moved from 2027-01-01 to 2026-01-01 (the file is unchanged; the copy is filled per test) so the content is
    /// in force on the run day. The shipped folder is loaded first so the manifest notification types (permit_expiry, permit_offline_start, ...)
    /// exist (S26, F533); nothing shipped is switched on.
    /// </summary>
    public static async Task<R12Prm.World> NowWorldAsync(TestDatabase fx, string key)
    {
        await R12Rec.ShippedLoadedAsync(fx);
        var db = await R12Prm.DbNowAsync(fx);
        var x = await R12Pack.OrgAsync(fx, "pc-" + key, await WorldStartAsync(fx, db)); // F1073: inside one audit day
        var pack = R12Pack.NewCode();
        var loaded = await R12Pack.LoadAsync(R12Prm.Fixture, pack, change: t => t.Replace("\"2027-01-01\"", "\"2026-01-01\"", StringComparison.Ordinal));
        Assert.True(loaded.Outcome == Wrenchwell.Packs.Contracts.PackFileOutcome.Loaded, $"{R12Prm.Fixture} (dated 2026-01-01) for {pack} loads: {R12Pack.Show(loaded)}");
        var packId = await R12Pack.PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, packId, "on", x.South, "Plant 1 prepares confined-space and hot work permits (QA)"), "permit family on at Plant 1");
        string[] signer = ["work_orders.view", "work_orders.execute", "work_orders.sign"];
        var luis = await R4P.PersonAsync(fx, x, "Luis", [x.South], "work_orders.view", "work_orders.edit", "work_orders.execute", "work_orders.sign");
        var dana = await R4P.PersonAsync(fx, x, "Dana", [x.South], signer);
        var mei = await R4P.PersonAsync(fx, x, "Mei", [x.South], [.. signer, "permits.administer"]);
        var pat = await R4P.PersonAsync(fx, x, "Pat", [x.South], "work_orders.view", "work_orders.execute");
        var ivan = await R4P.PersonAsync(fx, x, "Ivan", [x.South], signer);
        var sam = await R4P.PersonAsync(fx, x, "Sam", [x.South], "work_orders.view", "work_orders.execute");
        await R12Prm.HoldRoleAsync(x, dana, R12Prm.RoleEntrySupervisor, x.South);
        await R12Prm.HoldRoleAsync(x, mei, R12Prm.RoleEntrySupervisor, x.South);
        await R12Prm.HoldRoleAsync(x, ivan, R12Prm.RoleIssuer, x.South);
        await R12Prm.HoldRoleAsync(x, sam, R12Prm.RoleFireWatch, x.South);
        var tank = await R2Pack.AssetAsync(fx, x, x.South, "Tank T-4", "TK");
        return new R12Prm.World(x, pack, packId, luis, dana, mei, pat, ivan, sam, tank);
    }

    /// <summary>A Supervisor (baseline role) of South: the "site supervisor" of the alerts (Mei Okafor in the entries).</summary>
    public static Task<R2Pack.Person> SiteSupervisorAsync(TestDatabase fx, R9Calc.Ctx x, string who = "Okafor") =>
        R4P.BaselineAsync(fx, x, BaselineRoles.Supervisor, who, x.South);

    /// <summary>The shipped world of SAF-49 (N5): energy control (role templates) and safety_permits on at South; cse_entry v1 published.</summary>
    public sealed record Rw(R9Calc.Ctx X, R2Pack.Person Luis, R2Pack.Person Dana, R2Pack.Person Ines, Guid Tank, Guid Cse);

    public static async Task<Rw> ReviewWorldAsync(TestDatabase fx, string key)
    {
        var x = await R12Pack.OrgAsync(fx, "rv-" + key, await WorldStartAsync(fx)); // F1073: inside one audit day
        await R12Rec.ShippedOnAsync(fx, x);
        var permits = await R12Pack.PackIdAsync(fx, ShippedPermits);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, permits, "on", x.South, "Plant 1 runs confined-space permits (QA)"), "safety_permits on at Plant 1");
        var luis = await R4P.PersonAsync(fx, x, "Luis", [x.South], "work_orders.view", "work_orders.edit", "work_orders.execute", "work_orders.sign");
        var dana = await R4P.PersonAsync(fx, x, "Dana", [x.South], "work_orders.view", "work_orders.execute", "work_orders.sign");
        var ines = await R4P.PersonAsync(fx, x, "Ines", [x.South], "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "reports.view",
            "work_orders.view");
        await R12Prm.HoldRoleAsync(x, dana, R12Prm.RoleEntrySupervisor, x.South);
        await R12Prm.HoldRoleAsync(x, ines, SafetyCoordinator, x.South);
        var tank = await R2Pack.AssetAsync(fx, x, x.South, "Tank T-4", "TK");
        var template = await R12Prm.TemplateIdAsync(fx, x.Org, R12Prm.Cse);
        var v1 = await R12Prm.VersionIdAsync(fx, x.Org, template, 1);
        await R9Calc.OkAsync(await R12Prm.PublishAsync(x.AdminA, v1, R12Prm.Day(Now)), "publish the shipped cse_entry v1");
        return new Rw(x, luis, dana, ines, tank, v1);
    }

    /// <summary>Every required field of the shipped cse_entry filled, entry supervisor <paramref name="supervisor"/>.</summary>
    public static Dictionary<string, object?> CseValues(Guid supervisor) => new()
    {
        ["space"] = "Tank T-4 interior", ["purpose"] = "Inspect the agitator seal", ["entry_date"] = R12Prm.Day(Now), ["entrants"] = "R. Diaz, K. Holt",
        ["attendants"] = "J. Moreno", ["entry_supervisor"] = supervisor.ToString(), ["hazards"] = "Oxygen deficiency, residual product",
        ["isolation_measures"] = "Inlet and outlet blinded, agitator locked out", ["acceptable_conditions"] = "O2 19.5 to 23.5 percent, LEL below 10 percent",
        ["rescue_services"] = "Plant rescue team, radio channel 4", ["communication"] = "Voice and radio with the attendant", ["equipment"] = "Harness, tripod, 4-gas monitor",
        ["other_information"] = "none", ["additional_permits"] = "none",
    };

    /// <summary>A current shipped cse_entry permit on Tank T-4 (Luis prepares, Dana signs slot 1).</summary>
    public static async Task<Guid> CurrentAsync(TestDatabase fx, Rw r, string number)
    {
        var p = await R12Prm.CreateOkAsync(r.Luis.Client, R12Prm.PermitBody(r.Cse, "asset", r.Tank, number, CseValues(r.Dana.Id), 240), $"prepare {number}");
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, r.Dana, p, 1), $"Dana signs slot 1 of {number}");
        return p;
    }

    /// <summary>A shipped cse_entry permit cancelled by Dana, with a problems_noted entry when <paramref name="problem"/> is given.</summary>
    public static async Task<Guid> CancelledAsync(TestDatabase fx, Rw r, string number, string? problem)
    {
        var p = await CurrentAsync(fx, r, number);
        object[]? entries = problem is null ? null : [R12Prm.EntryBody("problems_noted", problem)];
        await R9Calc.OkAsync(await R12Prm.CancelAsync(r.Dana.Client, p, "Work complete", entries), $"Dana cancels {number}");
        return p;
    }

    // ------------------------------------------------------------------------------------------- program review records (N5)

    /// <summary>The fields of a complete review from the record type's CURRENT layout (any shape the Developer ships).</summary>
    public static async Task<Dictionary<string, object?>> ReviewFieldsAsync(TestDatabase fx, Guid reviewer, string changes = "Added a second gas meter check")
    {
        var rows = await R12Pack.OwnerRowsAsync(fx, """
            SELECT l::text FROM rules.record_type t CROSS JOIN LATERAL jsonb_array_elements(coalesce(t.layouts, '[]'::jsonb)) l
            WHERE t.code = @c AND (l->>'layout_version')::int = t.current_layout_version
            """, ("c", ReviewType));
        Assert.True(rows.Count == 1, $"the record type {ReviewType} has one layout in force (shipped safety_permits, F544): {rows.Count}");
        var layout = (JsonNode.Parse(rows[0]) as JsonObject)!;
        var today = R12Prm.Day(Now);
        var f = new Dictionary<string, object?>();
        foreach (var field in (layout["fields"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var code = (string)field["code"]!;
            object? v = ((string?)field["kind"]) switch
            {
                "date" => code.Contains("from", StringComparison.Ordinal) ? R12Prm.Day(Now.AddMonths(-11)) : today,
                "user_ref" => reviewer.ToString(),
                "bool" => "true",
                "number" or "integer" or "decimal" => "1",
                "text" or "textarea" or "long_text" => code.Contains("change", StringComparison.Ordinal) ? changes : "Annual permit program review (QA)",
                _ => null,
            };
            if (v is not null) f[code] = v;
        }

        return f;
    }

    public static Task<HttpResponseMessage> CreateReviewAsync(ApiClient c, Guid site, string title, Dictionary<string, object?> fields, string? op = null) =>
        R2Pack.CreateAsync(c, R2Pack.RecordBody(ReviewType, site, title, fields), op);

    public static async Task<Guid> ReviewAsync(TestDatabase fx, Rw r, string title = "PR-2027-01") =>
        R9Calc.Id(await R12Rec.CreatedAsync(await CreateReviewAsync(r.Ines.Client, r.X.South, title, await ReviewFieldsAsync(fx, r.Ines.Id)), $"Ines creates {title}"));

    public static Task<HttpResponseMessage> LinkPermitAsync(ApiClient c, Guid record, Guid permit, string? op = null) => R12Rec.LinkAsync(c, record, "permit", permit, op: op);

    /// <summary>N5: the record's sign action (simple level, no slots): POST /pack-records/{id}/sign {meaning program_reviewed, password} (Run 9 simple level).</summary>
    public static Task<HttpResponseMessage> SignReviewAsync(TestDatabase fx, R2Pack.Person p, Guid record, string? op = null) =>
        R9Calc.OpPostAsync(p.Client, $"{R12Rec.PackRecords}/{record}/sign", R2Pack.SignBody(ReviewMeaning, fx.Password, null), op);

    public static Task<long> RecordSignaturesAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", record));

    /// <summary>The open permit links (kind permit) to <paramref name="permit"/> as "record id|record type code|site|record status".</summary>
    public static Task<List<string>> ReviewLinksAsync(TestDatabase fx, Guid org, Guid permit) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT l.pack_record_id::text, t.code, r.site_id::text, r.status FROM app.pack_record_link l
            JOIN app.pack_record r ON r.id = l.pack_record_id JOIN rules.record_type t ON t.id = r.record_type_id
            WHERE l.link_kind = 'permit' AND l.target_id = @p AND l.ended_at IS NULL ORDER BY l.created_at
            """, ("p", permit)));

    public static Task<long> ReviewRecordsAsync(TestDatabase fx, Guid org, Guid site) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id WHERE t.code = @c AND r.site_id = @s
            """, ("c", ReviewType), ("s", site));

    public static Task<HttpResponseMessage> ReviewListAsync(ApiClient c, string? query = null) => c.GetAsync(ReviewList + (query is null ? string.Empty : "?" + query));

    public static async Task<JsonObject[]> ReviewRowsAsync(ApiClient c, string? query = null)
    {
        var body = await R9Calc.OkAsync(await ReviewListAsync(c, query), "GET /permits/review-list");
        Assert.True(body["items"] is JsonArray, $"the review list answers {{items}} (N4): {body.ToJsonString()}");
        return [.. body["items"]!.AsArray().OfType<JsonObject>()];
    }

    /// <summary>Set-up SQL (triggers off): the permit's times and its permit links move <paramref name="months"/> months back (N6 due dates).</summary>
    public static async Task AgeAsync(TestDatabase fx, Guid permit, int months)
    {
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.work_order_permit SET issued_at = issued_at - make_interval(months => @m), expires_at = expires_at - make_interval(months => @m),
                   cancelled_at = cancelled_at - make_interval(months => @m), expired_at = expired_at - make_interval(months => @m) WHERE id = @p
            """, ("m", months), ("p", permit));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record_link SET created_at = created_at - make_interval(months => @m) WHERE link_kind = 'permit' AND target_id = @p",
            ("m", months), ("p", permit));
    }

    public static Task ProgramReviewJobAsync(Guid org, DateTimeOffset at, int times = 1) => JobAsync("PermitProgramReviewJobs", org, at, times);

    public static Task<long> ReviewClaimsAsync(TestDatabase fx, Guid org, Guid? permit = null) =>
        permit is { } p
            ? fx.CountAsync(org, "SELECT count(*) FROM app.reminder_log WHERE item_type = @t AND item_id = @p", ("t", ItemProgramReview), ("p", p))
            : fx.CountAsync(org, "SELECT count(*) FROM app.reminder_log WHERE item_type = @t", ("t", ItemProgramReview));

    // ------------------------------------------------------------------------------------------- board (N2)

    public static Task<HttpResponseMessage> BoardAsync(ApiClient c, string? query = null) => c.GetAsync(R12Prm.Permits + (query is null ? string.Empty : "?" + query));

    public static async Task<JsonObject[]> BoardRowsAsync(ApiClient c, string? query = null)
    {
        var body = await R9Calc.OkAsync(await BoardAsync(c, query), "GET /permits (board)");
        Assert.True(body["items"] is JsonArray, $"the board answers {{items, nextCursor}} (N2): {body.ToJsonString()}");
        return [.. body["items"]!.AsArray().OfType<JsonObject>()];
    }

    public static JsonObject? RowOf(IEnumerable<JsonObject> rows, Guid id) => rows.FirstOrDefault(r => R9Calc.G(r, "id") == id || R9Calc.G(r, "permitId") == id);

    public static int IndexOf(JsonObject[] rows, Guid id) => Array.FindIndex(rows, r => R9Calc.G(r, "id") == id);

    // ------------------------------------------------------------------------------------------- alerts (N1, N3)

    /// <summary>The notices about <paramref name="subject"/> to <paramref name="recipient"/> (of <paramref name="type"/> when given).</summary>
    public static Task<long> NoticesAboutAsync(TestDatabase fx, Guid org, Guid subject, Guid recipient, string? type = null) =>
        type is null
            ? fx.CountAsync(org, "SELECT count(*) FROM app.notification WHERE subject_record_id = @s AND recipient_user_id = @u", ("s", subject), ("u", recipient))
            : fx.CountAsync(org, """
                SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
                WHERE t.code = @t AND n.subject_record_id = @s AND n.recipient_user_id = @u
                """, ("t", type), ("s", subject), ("u", recipient));

    public static Task<long> NoticesOfTypeAsync(TestDatabase fx, Guid org, string type, Guid recipient) => R3Sig.NoticesAsync(fx, org, type, recipient);

    /// <summary>N1: the permit's reminder_log claim rows move <paramref name="days"/> days back (set-up SQL, triggers off).</summary>
    public static Task ClaimsBackAsync(TestDatabase fx, Guid permit, int days = 1) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.reminder_log SET local_day = local_day - @d, due_local_date = due_local_date - @d WHERE item_id = @p", ("d", days), ("p", permit));

    /// <summary>The location node of an asset (a location permit's subject).</summary>
    public static Task<Guid> LocationOfAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT location_id FROM app.asset WHERE id = @a", ("a", asset)));

    // ------------------------------------------------------------------------------------------- offline (N7, N8, N9)

    /// <summary>A start transition body as the device queue sends it (occurredAt from the device, the standard offline late reason).</summary>
    public static Dictionary<string, object?> StartBody(int rowVersion, DateTimeOffset occurredAt, DateTimeOffset? cachedAt, string? offlineReason = null) => new()
    {
        ["transition"] = "start", ["rowVersion"] = rowVersion, ["reasonId"] = null, ["reasonText"] = null, ["occurredAt"] = occurredAt, ["lateReason"] = LateReason,
        ["scheduledStart"] = null, ["gateReason"] = null, ["permitCachedAt"] = cachedAt, ["offlineReason"] = offlineReason,
    };

    public static Task<HttpResponseMessage> PostStartAsync(ApiClient c, Guid wo, Dictionary<string, object?> body, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{WorkOrders}/{wo}/transitions", body, op);

    public static async Task<HttpResponseMessage> StartOnCacheAsync(ApiClient c, Guid wo, DateTimeOffset occurredAt, DateTimeOffset? cachedAt, string? offlineReason = null,
        string? op = null)
    {
        var rv = (int)(await R12Proc.ViewAsync(c, wo))["rowVersion"]!;
        return await PostStartAsync(c, wo, StartBody(rv, occurredAt, cachedAt, offlineReason), op);
    }

    /// <summary>The order assigned to <paramref name="techs"/>, approved by administrator A and its safety panel acknowledged by the first (ready to start).</summary>
    public static async Task ReadyAsync(R12Prm.World w, Guid wo, params R2Pack.Person[] techs)
    {
        foreach (var t in techs) await R9Calc.OkAsync(await R12Proc.AssignAsync(w.X.AdminA, wo, t.Id, ack: true, reason: "Assigned for the permit work (QA)"), $"assign {t.Name}");
        await R9Calc.OkAsync(await R12Proc.MoveAsync(w.X.AdminA, wo, "approve"), "approve the order");
        await R12Proc.AckAsync(techs[0].Client, wo); // the panel acknowledgement (an order whose panel needs none answers a refusal that does not matter here)
    }

    /// <summary>MobileFeedAssembler.WorkOrderDetailsAsync as <paramref name="user"/> (N8); the details keyed by order id, camelCase.</summary>
    public static async Task<JsonObject> FeedAsync(Guid org, Guid user, params Guid[] orders)
    {
        var json = await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorKind = ActorKind.User;
            actor.ActorId = user;
            actor.ActorName = "QA device";
            actor.Source = "api";
            var assembler = ActivatorUtilities.CreateInstance<MobileFeedAssembler>(sp);
            var details = await assembler.WorkOrderDetailsAsync(orders, CancellationToken.None);
            return JsonSerializer.Serialize(details.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value), Web);
        });
        return (JsonNode.Parse(json) as JsonObject)!;
    }

    /// <summary>The permits[] of an order's feed detail (N8).</summary>
    public static JsonObject[] FeedPermits(JsonObject feed, Guid wo)
    {
        var detail = feed[wo.ToString()] as JsonObject;
        Assert.True(detail is not null, $"the feed carries the order {wo}: {feed.ToJsonString()}");
        Assert.True(detail!["permits"] is JsonArray, $"the order detail carries permits[] (F534, N8): {detail.ToJsonString()}");
        return [.. detail["permits"]!.AsArray().OfType<JsonObject>()];
    }

    public static Task<string> OrderStatusAsync(TestDatabase fx, Guid org, Guid wo) => fx.DbStatusAsync(org, wo);

    public static Task<long> StartsAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_status_event WHERE work_order_id = @w AND transition = 'start'", ("w", wo));

    // ------------------------------------------------------------------------------------------- retention (N10)

    public static Task<Guid> RecordTypeIdAsync(TestDatabase fx, string code) => R12Pack.OwnerAsync<Guid>(fx, "SELECT id FROM rules.record_type WHERE code = @c", ("c", code));

    /// <summary>The pack's permit record types as "code|table|trigger|regulated|purge".</summary>
    public static Task<List<string>> PackPermitTypesAsync(TestDatabase fx, string pack) =>
        R12Pack.OwnerRowsAsync(fx, """
            SELECT code, table_name, trigger_event, regulated::text, purge_supported::text FROM rules.record_type
            WHERE pack_code = @p AND table_name = 'app.work_order_permit' ORDER BY code
            """, ("p", pack));

    /// <summary>
    /// The retention stamp of a permit with its record type and policy:
    /// "type code|type pack|table|trigger|regulated|purge|policy scope|policy org|period value|period unit|policy on the same type|retain_until".
    /// </summary>
    public static Task<List<string>> StampDetailAsync(TestDatabase fx, Guid org, Guid permit) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT t.code, coalesce(t.pack_code, ''), t.table_name, t.trigger_event, t.regulated::text, t.purge_supported::text, p.scope, coalesce(p.org_id::text, ''),
                   p.period_value::text, p.period_unit, (p.record_type_id = s.record_type_id)::text, s.retain_until::text
            FROM rules.retention_stamp s JOIN rules.record_type t ON t.id = s.record_type_id JOIN rules.retention_policy p ON p.id = s.policy_id
            WHERE s.record_id = @p ORDER BY t.code
            """, ("p", permit)));

    /// <summary>The organization's org_override policy rows (read in the organization's context: rules.retention_policy is row-level secured).</summary>
    public static Task<long> OrgOverridesAsync(TestDatabase fx, Guid org) =>
        fx.CountAsync(org, "SELECT count(*) FROM rules.retention_policy WHERE org_id = @o AND scope = 'org_override'", ("o", org));

    /// <summary>Every policy row the organization sees for the record types (org_id null or the organization), ordered (organization context).</summary>
    public static Task<List<string>> PolicyRowsAsync(TestDatabase fx, Guid org, params string[] typeCodes) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT p.id::text, t.code, p.scope, coalesce(p.org_id::text, ''), p.version::text, p.period_value::text, p.period_unit, p.effective_from::text,
                   coalesce(p.effective_to::text, ''), coalesce(p.approved_by::text, '')
            FROM rules.retention_policy p JOIN rules.record_type t ON t.id = p.record_type_id
            WHERE t.code = ANY(@c) AND (p.org_id IS NULL OR p.org_id = @o) ORDER BY t.code, p.scope, p.version, p.id
            """, ("c", typeCodes), ("o", org)));

    /// <summary>GET /records/policies?recordTypeId= as <paramref name="c"/> (the generic policy view), its body text.</summary>
    public static async Task<string> PolicyViewAsync(ApiClient c, Guid recordTypeId)
    {
        var res = await c.GetAsync($"{R12Prm.V1}/records/policies?recordTypeId={recordTypeId}");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET /records/policies: {(int)res.StatusCode} {text}");
        return text;
    }

    /// <summary>An organization retention override of <paramref name="typeCode"/> proposed by administrator A and approved by administrator B (D33).</summary>
    public static async Task<Guid> AdminOverrideAsync(TestDatabase fx, R9Calc.Ctx x, string typeCode, int value, string unit)
    {
        var typeId = await RecordTypeIdAsync(fx, typeCode);
        var proposed = await R9Calc.OkAsync(await x.AdminA.PostAsync($"{R12Prm.V1}/records/proposals", new
        {
            recordTypeId = typeId, periodValue = value, periodUnit = unit, basis = "company_policy", sourceCitation = "QA company records policy", effectiveFrom = (DateOnly?)null,
        }), "administrator A proposes an organization retention override");
        var approved = await R9Calc.OkAsync(await x.AdminB.PostAsync($"{R12Prm.V1}/records/proposals/{(string)proposed["id"]!}/approve", null), "administrator B approves it");
        return Guid.Parse((string)approved["policyId"]!);
    }

    public static string Months(DateTimeOffset cancelledAt, int months) => R12Prm.SiteDay(cancelledAt).AddMonths(months).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Days(DateTimeOffset cancelledAt, int days) => R12Prm.SiteDay(cancelledAt).AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static bool Ok(HttpResponseMessage r) => r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created;
}
