using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Calculations;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;
using G = Wrenchwell.Tests.Integration.Run15.R15g;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 Gate 4, the orchestrator's R3-R7 code review (review at 08cb9c39; OR37-1 to OR37-8), red first: one test per fix. OR37-1 a failure
/// observer that saves and throws inside its savepoint undoes only its own work: the caller's unsaved edit and row are kept and saved
/// (WorkFailureObservers; InspectionService shares the same snapshot). OR37-2 a send-out while the instrument is already out of service
/// reports the existing at-vendor episode (its vendor and expected date), and refuses 409 when the open episode is not at a vendor.
/// OR37-3 expectedBack before today at the site or more than two years ahead is 422 on expectedBack. OR37-4 is the frontend spec
/// (frontend/src/app/core/client-clock.spec.ts). OR37-5 is a reviewed reason (no code). OR37-6 by-source filters the visible sites in the query
/// before its 200 cap and hides the record types hidden from the caller's roles. OR37-7 (pure) a decimal overflow in tolerance_compare is a
/// CalcInputException naming the field. OR37-8 a throttle that cleared while the attempt waited for the person's lock lets the attempt sign,
/// with no refusal row. Synthetic data only.
/// </summary>
public sealed class Run15G4OrchReviewR37Tests(TestDatabase fx)
{
    // ============================================================================ OR37-1 (WorkFailureObservers, change tracker)

    private const string CallerName = "Filler pump (caller edit OR37-1)";
    private const string ObserverName = "Observer edit (OR37-1)";

    /// <summary>An observer that renames the tracked asset, adds its own notification, saves (flushing the caller's pending work too), then throws.</summary>
    private sealed class SavingThrowingObserver(AppDbContext db, Guid assetId, Notification own) : IWorkOrderFailureObserver
    {
        public async Task FailureAsync(WorkOrderFailureEvent e, CancellationToken ct = default)
        {
            db.ChangeTracker.Entries<Asset>().Single(x => x.Entity.Id == assetId).Entity.Name = ObserverName;
            db.Add(own);
            await db.SaveChangesAsync(ct);
            throw new InvalidOperationException("observer failure after its save (OR37-1)");
        }
    }

    private static Notification Note(Guid org, Guid user, Guid type, string subject) => new()
    {
        OrgId = org, Id = Guid.CreateVersion7(), RecipientUserId = user, NotificationTypeId = type, Subject = subject, Body = subject,
        CreatedAt = DateTimeOffset.UtcNow, CreatedBy = user, UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = user,
    };

    [Fact] // OR37-1: the caller edits the asset and adds a row (unsaved), a step failure's observer saves and throws: after the caller's save the caller's edit and row are stored; the observer's row and edit are not
    public async Task OR37_1_GivenObserverSavesThenThrows_WhenStepFailureTold_ThenCallerUnsavedWorkKept()
    {
        var w = await E.WorldAsync(fx, "or37-1");
        var fp = await E.AssetAsync(fx, w, "Filler pump", "FP-91");
        var callerSubject = "Caller notice (OR37-1) " + Guid.NewGuid().ToString("N")[..8];
        var observerSubject = "Observer notice (OR37-1) " + Guid.NewGuid().ToString("N")[..8];

        await using (var scope = fx.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<ActorContext>().SetUser(w.Org, w.PriyaId, "Priya (QA)", null);
            var db = sp.GetRequiredService<AppDbContext>();
            await db.BeginTenantScopeAsync(w.Org);
            try
            {
                var type = await db.Set<NotificationType>().AsNoTracking().OrderBy(t => t.Code).Select(t => t.Id).FirstAsync();
                var asset = await db.Set<Asset>().SingleAsync(a => a.Id == fp.Id);
                asset.Name = CallerName; // the caller's unsaved edit
                db.Add(Note(w.Org, w.PriyaId, type, callerSubject)); // the caller's unsaved row
                var observers = new WorkFailureObservers(db, [new SavingThrowingObserver(db, fp.Id, Note(w.Org, w.PriyaId, type, observerSubject))], [],
                    NullLogger<WorkFailureObservers>.Instance);
                await observers.FailureAsync(new WorkOrderFailureEvent(fp.Id, w.Plant1, WorkOrderFailureSources.Step, Guid.CreateVersion7(), "Seal check (OR37-1)"), default);
                var entry = db.Entry(asset);
                Assert.True(entry.State == EntityState.Modified && asset.Name == CallerName,
                    $"the caller's edit is pending again after the observer failed: {entry.State} {asset.Name}; tracked: "
                    + string.Join(", ", db.ChangeTracker.Entries().Select(x => $"{x.Metadata.ClrType.Name}:{x.State}")));
                await db.SaveChangesAsync();
                await db.CommitTenantScopeAsync();
            }
            finally
            {
                if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            }
        }

        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset WHERE id = @i AND name = @n", ("i", fp.Id), ("n", CallerName)));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.notification WHERE subject = @s", ("s", callerSubject)));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.notification WHERE subject = @s", ("s", observerSubject)));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset WHERE name = @n", ("n", ObserverName)));
    }

    // ============================================================================ OR37-2 / OR37-3 (CalibrationService.SendOutAsync)

    private static Task<HttpResponseMessage> SendOutAsync(ApiClient c, Guid asset, string vendor, string? expectedBack) =>
        R9Calc.OpPostAsync(c, $"{G.Calibration}/instruments/{asset}/send-out",
            new Dictionary<string, object?> { ["vendor"] = vendor, ["expectedBack"] = expectedBack, ["note"] = null });

    [Fact] // OR37-2: a second send-out naming another vendor answers the open at-vendor episode as it is (vendor and expected date of the first, started false, its status event); an instrument out of service for another reason is 409 instrument_not_at_vendor with no sent_out row and no new episode
    public async Task OR37_2_GivenAlreadyOutOfService_WhenSentOut_ThenExistingEpisodeReportedOrRefused()
    {
        var w = await E.WorldAsync(fx, "or37-2");
        var ph = await F6.InstrumentAsync(fx, w, "PH-92", name: "pH meter");
        var first = await R9Calc.OkAsync(await SendOutAsync(w.Priya, ph.Id, "Summit Metrology", "2027-03-20"), "send PH-92 out");
        var again = await R9Calc.OkAsync(await SendOutAsync(w.Priya, ph.Id, "ACME Calibration", "2027-04-30"), "send PH-92 out again, naming ACME");
        Assert.Equal("Summit Metrology", R9Calc.S(again, "vendor"));
        Assert.Equal("2027-03-20", R9Calc.S(again, "expectedBack"));
        Assert.Equal("at_vendor", R9Calc.S(again, "reasonKey"));
        Assert.Equal("false", R9Calc.S(again, "started"));
        Assert.Equal(R9Calc.S(first, "statusEventId"), R9Calc.S(again, "statusEventId"));
        Assert.Single(await F6.OosEventsAsync(fx, w.Org, ph.Id));

        var th = await F6.InstrumentAsync(fx, w, "TH-92");
        await R9Calc.OkAsync(await F6.StatusRouteAsync(w.Dana, th.Id, "out_of_service", "Dropped on the floor"), "out of service for a breakdown");
        await R9Calc.RefusedAsync(await SendOutAsync(w.Priya, th.Id, "ACME Calibration", null), 409, "instrument_not_at_vendor", null, "send the broken TH-92 out");
        Assert.Equal(0L, await G.AuditNamingAsync(fx, w.Org, G.SentOut, th.Id));
        var breakdown = Assert.Single(await F6.OosEventsAsync(fx, w.Org, th.Id)); // source|reason_key|reason_text: still the breakdown, no at_vendor key
        Assert.Equal(string.Empty, breakdown.Split('|')[1]);
    }

    [Fact] // OR37-3: expectedBack the day before today at the site, or a day past two years ahead, is 422 on expectedBack and nothing changes; two years ahead to the day is accepted (control)
    public async Task OR37_3_GivenExpectedBackOutOfRange_WhenSentOut_Then422OnExpectedBack()
    {
        var w = await E.WorldAsync(fx, "or37-3"); // 2027-03-02 09:00 at Plant 1
        var ph = await F6.InstrumentAsync(fx, w, "PH-93", name: "pH meter");
        await R9Calc.RefusedAsync(await SendOutAsync(w.Priya, ph.Id, "Summit Metrology", "2027-03-01"), 422, null, "expectedBack", "expected back yesterday");
        await R9Calc.RefusedAsync(await SendOutAsync(w.Priya, ph.Id, "Summit Metrology", "2029-03-03"), 422, null, "expectedBack", "expected back past two years");
        Assert.Equal("in_service", await F6.AssetStatusAsync(fx, w.Org, ph.Id));
        Assert.Equal(0L, await G.AuditNamingAsync(fx, w.Org, G.SentOut, ph.Id));
        await R9Calc.OkAsync(await SendOutAsync(w.Priya, ph.Id, "Summit Metrology", "2029-03-02"), "control: two years ahead to the day");
    }

    // ============================================================================ OR37-6 (PackRecordDraftFromService.BySourceAsync)

    private async Task LinkedRecordsAsync(E.W w, Guid site, Guid target, string titlePrefix, int count, string createdAt)
    {
        var type = await fx.RecordTypeIdAsync(w.Org, G.CaType);
        await fx.SuperExecWithoutTriggersAsync($"""
            INSERT INTO app.pack_record (org_id, id, record_type_id, site_id, title, status, created_at, created_by, updated_at, updated_by)
            SELECT @o, uuidv7(), @t, @s, @p || g, 'draft', {createdAt} + g * interval '1 second', @u, now(), @u FROM generate_series(1, @n) g
            """, ("o", w.Org), ("t", type), ("s", site), ("p", titlePrefix), ("u", w.PriyaId), ("n", count));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pack_record_link (org_id, id, pack_record_id, link_kind, target_id, role, created_by, updated_by)
            SELECT r.org_id, uuidv7(), r.id, 'pack_record', @target, 'trigger', @u, @u FROM app.pack_record r WHERE r.org_id = @o AND r.title LIKE @p || '%'
            """, ("o", w.Org), ("target", target), ("p", titlePrefix), ("u", w.PriyaId));
    }

    [Fact] // OR37-6 (sites): 200 older linked records at Plant 2 and one newer at Plant 1: Rosa (pack_records.view at Plant 1 only) lists her one record (the cap no longer spends itself on sites she cannot see); Priya (all sites) lists 200 (the cap stands)
    public async Task OR37_6_GivenManyLinksAtHiddenSite_WhenListedBySource_ThenVisibleSiteRecordListed()
    {
        var w = await E.WorldAsync(fx, "or37-6s");
        var target = Guid.CreateVersion7();
        var key = Guid.NewGuid().ToString("N")[..6];
        await LinkedRecordsAsync(w, w.Plant2, target, $"OR37-6 other site {key} ", 200, "now() - interval '2 days'");
        await LinkedRecordsAsync(w, w.Plant1, target, $"OR37-6 own site {key} ", 1, "now()");
        var rosa = await R4P.PersonAsync(fx, w.X, "Rosa", [w.Plant1], "pack_records.view");
        var mine = await G.BySourceOkAsync(rosa.Client, "pack_record", target);
        Assert.Equal($"OR37-6 own site {key} 1", R9Calc.S(Assert.Single(mine), "title"));
        Assert.Equal(200, (await G.BySourceOkAsync(w.Priya, "pack_record", target)).Length);
    }

    [Fact] // OR37-6 (hidden types): a linked corrective action at Plant 1 is listed to Rosa until a visible_only rule names another role for its type; then her list is empty, while Cora (that role, Plant 1) still lists it
    public async Task OR37_6_GivenRecordTypeHiddenFromRole_WhenListedBySource_ThenNotListed()
    {
        var w = await E.WorldAsync(fx, "or37-6h");
        var target = Guid.CreateVersion7();
        await LinkedRecordsAsync(w, w.Plant1, target, $"OR37-6 hidden {Guid.NewGuid().ToString("N")[..6]} ", 1, "now()");
        var rosa = await R4P.PersonAsync(fx, w.X, "Rosa", [w.Plant1], "pack_records.view");
        Assert.Single(await G.BySourceOkAsync(rosa.Client, "pack_record", target)); // control: listed before the rule
        var role = await Run2.CustodyQa.CustomRoleAsync(w.Priya, "Food records reviewer OR37 " + Guid.NewGuid().ToString("N")[..4], "pack_records.view");
        var cora = await R2Pack.PersonAsync(fx, w.X, role, "Cora", w.Plant1);
        await R4P.RuleOkAsync(w.Priya, "record_type", G.CaType, null, role, "visible_only");
        Assert.Empty(await G.BySourceOkAsync(rosa.Client, "pack_record", target));
        Assert.Single(await G.BySourceOkAsync(cora.Client, "pack_record", target));
    }

    // ============================================================================ OR37-7 (ToleranceCompareV1, decimal overflow; pure)

    [Fact] // OR37-7 (pure): a span of 7e27 at 100 percent, a reading of 7e27 at 100 percent of reading, and a difference past the decimal range are each a CalcInputException naming the field (never an OverflowException)
    public void OR37_7_GivenHugeInputs_WhenCompared_ThenCalcInputExceptionNamingField()
    {
        var calc = new ToleranceCompareV1();
        Dictionary<string, string> Run(string mode, string reading, string reference, string tolerance, string? span = null)
        {
            var inputs = new Dictionary<string, string> { ["tolerance_mode"] = mode, ["reading"] = reading, ["reference"] = reference, ["tolerance_value"] = tolerance };
            if (span is not null) inputs["span"] = span;
            return new Dictionary<string, string>(calc.Calculate(new CalcArgs(inputs, calc.Descriptor.Inputs),
                new CalcArgs(new Dictionary<string, string> { ["compare_rounding"] = "exact", ["rounding_scale"] = "6" }, calc.Descriptor.Parameters), []));
        }

        const string Huge = "7000000000000000000000000000.000000";
        Assert.Equal("span", Assert.Throws<CalcInputException>(() => Run("percent_of_span", "1.000000", "1.000000", "100.000000", Huge)).Field);
        Assert.Equal("reading", Assert.Throws<CalcInputException>(() => Run("percent_of_reading", Huge, "1.000000", "100.000000")).Field);
        Assert.Equal("reading", Assert.Throws<CalcInputException>(() => Run("absolute", "70000000000000000000000000000.000000", "-70000000000000000000000000000.000000", "1.000000")).Field);
        Assert.Equal("true", Run("absolute", "100.300000", "100.000000", "0.500000")["within_tolerance"]); // control
    }

    // ============================================================================ OR37-8 (SignatureService.ThrottledAsync, recheck under the lock)

    [Fact] // OR37-8: Rosalie is throttled (3 wrong passwords, throttle 3); her right signing waits for her advisory lock (held by the test) while her failures age out of the window; under the lock the throttle is clear: she signs (200), no throttled refusal row is written
    public async Task OR37_8_GivenThrottleClearedWhileWaitingForLock_WhenSigned_ThenSignsWithoutRefusalRow()
    {
        var w = await R15c.WorldAsync(fx, "r15-or37-8");
        await R15c.DisableCountAsync(fx, w.X, 10, throttleCount: 3);
        var rec = await R15c.HoldAsync(w.Rosalie.Client, w.X, "Cooler 4 sanitation check");
        Now = R3Sig.Day16(9);
        for (var i = 0; i < 3; i++)
        {
            var res = await R15c.WrongAsync(fx, w.Rosalie, rec);
            Assert.True((int)res.StatusCode is 401 or 403 or 422, $"wrong password {i + 1}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        }

        await R9Calc.RefusedAsync(await R15c.WrongAsync(fx, w.Rosalie, rec), 429, R15c.Throttled, null, "control: the fourth attempt is throttled");
        var throttledRows = await R15b.RowsWithAsync(fx, w.X.Org, R3Sig.Refused, R15c.Throttled);
        var lockKey = "ww.signature." + w.Rosalie.Id;

        await using var holder = await fx.OpenAsync(DbRole.Super);
        await Sql.ExecAsync(holder, "BEGIN");
        await Sql.ExecAsync(holder, "SELECT pg_advisory_xact_lock(hashtextextended(@k, 0))", ("k", lockKey));
        var sign = R3Sig.SignAsync(fx, w.Rosalie, rec, 1, R3Sig.F.Both);
        try
        {
            await using var probe = await fx.OpenAsync(DbRole.Super);
            var waiting = false;
            for (var i = 0; i < 200 && !waiting && !sign.IsCompleted; i++)
            {
                waiting = await Sql.ScalarAsync<long>(probe, """
                    SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted
                      AND classid::bigint = ((hashtextextended(@k, 0) >> 32) & 4294967295) AND objid::bigint = (hashtextextended(@k, 0) & 4294967295)
                    """, ("k", lockKey)) > 0;
                if (!waiting) await Task.Delay(50);
            }

            Assert.True(waiting, $"the signing waits for Rosalie's advisory lock (completed early: {sign.IsCompleted})");
            // her failures leave the throttle window while she waits (owner, triggers off: test set-up of time passing, never an app path)
            await fx.SuperExecWithoutTriggersAsync("""
                UPDATE audit.audit_event SET occurred_at = occurred_at - interval '1 day'
                WHERE org_id = @o AND actor_id = @u AND action LIKE '%.attempt_failed'
                """, ("o", w.X.Org), ("u", w.Rosalie.Id));
        }
        finally
        {
            await Sql.ExecAsync(holder, "COMMIT");
        }

        await R9Calc.OkAsync(await sign, "Rosalie signs once the throttle cleared under her lock");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, w.X.Org, rec));
        Assert.Equal(throttledRows, await R15b.RowsWithAsync(fx, w.X.Org, R3Sig.Refused, R15c.Throttled));
    }
}
