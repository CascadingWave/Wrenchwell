using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Organization = Wrenchwell.Data.Entities.Organization;
using Wrenchwell.Modules.Platform;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 round R1a, CO-R7-1 (SB-F1, F6, F159, F167, F3 ruling; Gate 3 rulings): SandboxService.ResetAsync hardening, red first. The service is
/// built per call from the test host's DI with its OWN PlatformDbContext (operator connection) carrying a test-only SaveChangesInterceptor
/// (<see cref="SaveHook"/>): a committed concurrent writer on the first save (AC1), a real two-request barrier (AC2, ordered by the Orchestrator
/// despite the role file's "no concurrency testing" line), a database error at the claim save (AC3), faults after the replacement completed
/// (AC4), and a failing recovery save (AC5). The F3 ruling (AC6) plants a registry-offboarded sandbox by SQL (setup only). Product code is not
/// touched by these tests. Synthetic data only; every test owns its sandboxes.
/// </summary>
public sealed class SandboxResetConcurrencyTests(TestDatabase fx)
{
    private const string Resetting = "sandbox_resetting";

    // ------------------------------------------------------------------------------------------------ seams

    /// <summary>A test-only SaveChangesInterceptor: <see cref="Saving"/> runs before each SaveChangesAsync, <see cref="Saved"/> after a successful one.</summary>
    private sealed class SaveHook : SaveChangesInterceptor
    {
        public Func<DbContext, Task>? Saving { get; set; }

        public Func<DbContext, Task>? Saved { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Saving is { } s) await s(eventData.Context!);
            return result;
        }

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (Saved is { } s) await s(eventData.Context!);
            return result;
        }
    }

    /// <summary>The real ITenantSideEffects with one call made to fail (InvalidOperationException "QA fault injected at {call}") before it runs.</summary>
    private sealed class FaultySideEffects(ITenantSideEffects inner, string? failAt, Action? onFault = null) : ITenantSideEffects
    {
        private void Gate(string call)
        {
            if (call != failAt) return;
            onFault?.Invoke();
            throw new InvalidOperationException($"QA fault injected at {call}");
        }

        public async Task<TenantProvisionOutcome> ProvisionAsync(Guid orgId, string organizationName, string firstAdminEmail, string firstAdminName, TemplateContent template, OperatorActor by,
            CancellationToken ct = default)
        {
            Gate(nameof(ProvisionAsync));
            return await inner.ProvisionAsync(orgId, organizationName, firstAdminEmail, firstAdminName, template, by, ct);
        }

        public async Task RecordLifecycleAsync(Guid orgId, string action, string? reason, bool endSessions, OperatorActor by, CancellationToken ct = default)
        {
            Gate(nameof(RecordLifecycleAsync));
            await inner.RecordLifecycleAsync(orgId, action, reason, endSessions, by, ct);
        }

        public Task RefreshUsageAsync(Guid orgId, CancellationToken ct = default) => inner.RefreshUsageAsync(orgId, ct);

        public Task<TenantExportStatus> RequestExportAsync(Guid orgId, OperatorActor by, CancellationToken ct = default) => inner.RequestExportAsync(orgId, by, ct);

        public Task<TenantExportStatus?> ExportStatusAsync(Guid orgId, Guid manifestId, CancellationToken ct = default) => inner.ExportStatusAsync(orgId, manifestId, ct);

        public Task<TenantExportStatus> RecordExportDeliveryAsync(Guid orgId, Guid manifestId, string deliveredTo, OperatorActor by, CancellationToken ct = default) =>
            inner.RecordExportDeliveryAsync(orgId, manifestId, deliveredTo, by, ct);

        public Task<IReadOnlyList<TenantPurgeOutcome>> PurgeAsync(Guid orgId, OperatorActor by, CancellationToken ct = default) => inner.PurgeAsync(orgId, by, ct);

        public async Task<SandboxSeedOutcome> SeedSandboxAsync(Guid orgId, string action, string? reason, Guid? replacesOrgId, OperatorActor by, CancellationToken ct = default)
        {
            Gate(nameof(SeedSandboxAsync));
            return await inner.SeedSandboxAsync(orgId, action, reason, replacesOrgId, by, ct);
        }
    }

    /// <summary>
    /// ResetAsync on a SandboxService whose PlatformDbContext carries <paramref name="hook"/>; returns (result, exception) - exactly one is set.
    /// <paramref name="effects"/> wraps the real side effects (null = the real ones).
    /// </summary>
    private async Task<(SandboxResult? Result, Exception? Error)> ResetWithAsync(OperatorSession op, Guid id, string code, SaveHook hook,
        Func<ITenantSideEffects, ITenantSideEffects>? effects = null, CancellationToken ct = default)
    {
        await using var scope = fx.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var ctx = sp.GetRequiredService<OperatorContext>();
        var now = DateTimeOffset.UtcNow;
        ctx.Set(new OperatorPrincipal(op.OperatorId, Guid.NewGuid(), "Olga Operator", op.Email, OperatorRoles.ConsoleAdministrator, now.AddHours(1), now.AddHours(8)));
        var options = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql(fx.Db.OperatorConnectionString("wrenchwell-tests-r7-sandbox"))
            .AddInterceptors(hook)
            .Options;
        await using var db = new PlatformDbContext(options);
        var real = sp.GetRequiredService<ITenantSideEffects>();
        var svc = new SandboxService(db, sp.GetRequiredService<IClock>(), ctx, effects is null ? real : effects(real), sp.GetRequiredService<TemplateService>());
        try
        {
            return (await svc.ResetAsync(id, new ResetSandboxRequest("Reset for the next demo (QA R7 CO-R7-1)", code), ct), null);
        }
        catch (Exception e)
        {
            return (null, e);
        }
    }

    /// <summary>A fresh sandbox created through the operator API (the Run 6 G4 helper); returns (operator, id, code).</summary>
    private async Task<(OperatorSession Op, Guid Id, string Code)> NewSandboxAsync(string prefix)
    {
        var op = await fx.AdminAsync();
        var template = Inv.Id(await R4Fix.Ok2xxAsync(await op.Client.PostAsync("/api/v1/operator/templates", new
        {
            name = $"QA sandbox template {R2Fix.Hex(6)}", kind = "sandbox",
            defaultConfig = """{"licensee_display_name": "QA Licensee", "diagnostics_opt_in": false}""", defaultPackSwitches = """{"core": "on"}""",
            defaultRoles = """["Administrator", "Technician"]""", firstAdminInvitation = """{"subject": "Welcome", "message": "Your sandbox is ready."}""",
        }), "create template"));
        var code = $"{prefix}-{Guid.NewGuid().ToString("N")[..6]}";
        var id = Inv.Id(await R4Fix.Ok2xxAsync(await Inv.OpPostAsync(op.Client, R4Fix.Sandboxes, new Dictionary<string, object?>
        {
            ["name"] = "QA sandbox " + code, ["code"] = code, ["templateId"] = template, ["parentOrgId"] = null, ["defaultTimeZone"] = "America/Chicago", ["firstAdminEmail"] = $"admin@{code}.test",
        }), "create sandbox"));
        if (R4Fix.FindType("SandboxSeedJob", "SandboxSeedJobs", "SandboxJobs") is not null) await R4Fix.RunJobAsync(fx, id, "SandboxSeedJob", "SandboxSeedJobs", "SandboxJobs");
        return (op, id, code);
    }

    private static Task<HttpResponseMessage> HttpResetAsync(OperatorSession op, Guid id, string code, string reason = "Reset for the next demo (QA R7 CO-R7-1)") =>
        Inv.OpPostAsync(op.Client, $"{R4Fix.Sandboxes}/{id}/reset", new Dictionary<string, object?> { ["reason"] = reason, ["confirmCode"] = code });

    private Task<string> StateAsync(Guid id) => R4Fix.SuperScalarAsync(fx, "SELECT status || '|' || coalesce(sandbox_seed_state, 'null') FROM platform.organization WHERE id = @o", ("o", id));

    private Task<string> RowVersionAsync(Guid id) => R4Fix.SuperScalarAsync(fx, "SELECT row_version::text FROM platform.organization WHERE id = @o", ("o", id));

    private Task<string> OperatorLogCountAsync(Guid id) => R4Fix.SuperScalarAsync(fx, "SELECT count(*)::text FROM platform.operator_action_log WHERE target_org_id = @o", ("o", id));

    private Task<string> LifecycleCountAsync(Guid id) => R4Fix.SuperScalarAsync(fx, "SELECT count(*)::text FROM platform.tenant_lifecycle_event WHERE org_id = @o", ("o", id));

    private Task<string> ReplacementCountAsync(string code) =>
        R4Fix.SuperScalarAsync(fx, "SELECT count(*)::text FROM platform.organization WHERE code LIKE @c", ("c", code + "-r%"));

    private Task<string> ReadyReplacementsAsync(string code) =>
        R4Fix.SuperScalarAsync(fx, "SELECT count(*)::text FROM platform.organization WHERE code LIKE @c AND status = 'active' AND sandbox_seed_state = 'ready'", ("c", code + "-r%"));

    /// <summary>The single replacement of <paramref name="code"/> (codes code-r*): (id, status|seed state).</summary>
    private async Task<(Guid Id, string State)> OnlyReplacementAsync(string code)
    {
        var row = await R4Fix.SuperScalarAsync(fx, """
            SELECT coalesce(string_agg(id::text || '|' || status || '|' || coalesce(sandbox_seed_state, 'null'), ';'), '') FROM platform.organization WHERE code LIKE @c
            """, ("c", code + "-r%"));
        var rows = row.Split(';', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(rows.Length == 1, $"exactly one replacement of {code} exists: [{row}]");
        var p = rows[0].Split('|');
        return (Guid.Parse(p[0]), p[1] + "|" + p[2]);
    }

    private static bool IsResetting(Exception? e) => e is CodedException { Status: 409, Code: Resetting };

    private static string Describe(Exception? e) => e is null ? "none" : $"{e.GetType().Name} {(e as CodedException)?.Status} {(e as CodedException)?.Code}: {e.Message}";

    // ================================================================================================ AC1 (SB-F1)

    [Fact] // CO-R7-1-AC1 (SB-F1, red on main: the row reads reset_failed): a loser whose context loaded the active sandbox at row version v, while a winner commits the claim (resetting, v+1) before the loser's first save, answers 409 sandbox_resetting and leaves the winner's row exactly as written; no reset_failed, no operator log row and no replacement by the loser
    public async Task CO_R7_1_AC1_GivenStaleRowVersionLoser_WhenReset_Then409AndWinnerRowUntouched()
    {
        var (op, id, code) = await NewSandboxAsync("qa-r7c1a");
        Assert.Equal("active|ready", await StateAsync(id));
        var logsBefore = await OperatorLogCountAsync(id);
        var eventsBefore = await LifecycleCountAsync(id);
        var v = int.Parse(await RowVersionAsync(id), System.Globalization.CultureInfo.InvariantCulture);
        var fired = false;
        var hook = new SaveHook();
        hook.Saving = async _ =>
        {
            if (fired) return;
            fired = true;
            // the winner: a real, committed claim on another connection between the loser's load and its first save
            await using var winner = await fx.OpenAsync(DbRole.Super);
            Assert.Equal(1, await Sql.ExecAsync(winner, "UPDATE platform.organization SET sandbox_seed_state = 'resetting', row_version = row_version + 1 WHERE id = @o", ("o", id)));
        };

        var (result, error) = await ResetWithAsync(op, id, code, hook);

        Assert.True(fired, "precondition: the loser reached its first save");
        Assert.Null(result);
        Assert.Equal("active|resetting", await StateAsync(id)); // main aa4bbb2: "active|reset_failed" (the loser's recovery rewrote the winner's row)
        Assert.True(IsResetting(error), "the loser answers 409 sandbox_resetting: " + Describe(error));
        Assert.Equal((v + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), await RowVersionAsync(id)); // exactly what the winner wrote
        Assert.Equal(logsBefore, await OperatorLogCountAsync(id));
        Assert.Equal(eventsBefore, await LifecycleCountAsync(id));
        Assert.Equal("0", await ReplacementCountAsync(code));
    }

    // ================================================================================================ AC2 (real concurrency)

    /// <summary>A rendezvous of two participants: each waits at its first save until the other has also loaded and reached its first save (or left).</summary>
    private sealed class Rendezvous
    {
        private int _arrived;
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ArriveAsync()
        {
            Leave();
            return _all.Task.WaitAsync(TimeSpan.FromSeconds(60));
        }

        public void Leave()
        {
            if (Interlocked.Increment(ref _arrived) >= 2) _all.TrySetResult();
        }
    }

    private async Task<(SandboxResult? Result, Exception? Error)> RacerAsync(OperatorSession op, Guid id, string code, Rendezvous gate)
    {
        var arrived = false;
        var hook = new SaveHook();
        hook.Saving = async _ =>
        {
            if (arrived) return;
            arrived = true;
            await gate.ArriveAsync();
        };
        try
        {
            await Task.Yield();
            return await ResetWithAsync(op, id, code, hook);
        }
        finally
        {
            if (!arrived) gate.Leave();
        }
    }

    [Fact] // CO-R7-1-AC2 (real concurrency, Orchestrator-ordered): two operators' resets of one active sandbox, each with its own DI scope and PlatformDbContext, both loaded before either saves (barrier), repeated for 10 sandboxes: exactly one succeeds (code -r1), the other answers 409 sandbox_resetting; the old record ends offboarded|ready with sandbox_last_reset_at set; exactly one active ready replacement; nothing left resetting or reset_failed
    public async Task CO_R7_1_AC2_GivenTwoConcurrentResets_WhenRacedTenTimes_ThenExactlyOneWinsEachTime()
    {
        for (var round = 0; round < 10; round++)
        {
            var (op, id, code) = await NewSandboxAsync($"qa-r7c2{round}");
            var gate = new Rendezvous();

            var outcomes = await Task.WhenAll(Task.Run(() => RacerAsync(op, id, code, gate)), Task.Run(() => RacerAsync(op, id, code, gate)));

            var what = $"round {round} ({code}): [{Describe(outcomes[0].Error)}] [{Describe(outcomes[1].Error)}]";
            var winners = outcomes.Where(o => o.Result is not null).ToList();
            Assert.True(winners.Count == 1, "exactly one request succeeds: " + what);
            Assert.Equal(code + "-r1", winners[0].Result!.Code);
            Assert.True(IsResetting(outcomes.Single(o => o.Result is null).Error), "the other answers 409 sandbox_resetting: " + what);
            Assert.Equal("offboarded|ready", await StateAsync(id));
            Assert.Equal("true", await R4Fix.SuperScalarAsync(fx, "SELECT (sandbox_last_reset_at IS NOT NULL)::text FROM platform.organization WHERE id = @o", ("o", id)));
            Assert.Equal("1", await ReadyReplacementsAsync(code));
            Assert.Equal("1", await R4Fix.SuperScalarAsync(fx, "SELECT count(*)::text FROM platform.organization WHERE code LIKE @c AND status = 'active'", ("c", code + "-r%")));
            Assert.Equal("0", await R4Fix.SuperScalarAsync(fx, """
                SELECT count(*)::text FROM platform.organization WHERE (id = @o OR code LIKE @c) AND sandbox_seed_state IN ('resetting', 'reset_failed')
                """, ("o", id), ("c", code + "-r%")));
        }
    }

    // ================================================================================================ AC3 (F6)

    [Fact] // CO-R7-1-AC3 (F6, red on main: the untouched sandbox reads reset_failed): the claim save fails with a database error: the original error propagates, the row is unchanged (active, ready, same row version), no tenant.offboarding_started log row and no lifecycle event
    public async Task CO_R7_1_AC3_GivenClaimSaveFails_WhenReset_ThenOriginalErrorAndSandboxUntouched()
    {
        var (op, id, code) = await NewSandboxAsync("qa-r7c3");
        var v = await RowVersionAsync(id);
        var fault = new DbUpdateException("QA fault injected at the claim save (CO-R7-1 AC3)");
        var fired = false;
        var hook = new SaveHook();
        hook.Saving = _ =>
        {
            if (fired) return Task.CompletedTask;
            fired = true;
            throw fault;
        };

        var (result, error) = await ResetWithAsync(op, id, code, hook);

        Assert.Null(result);
        Assert.Equal("active|ready", await StateAsync(id)); // main aa4bbb2: "active|reset_failed"
        Assert.Equal(v, await RowVersionAsync(id));
        Assert.True(ReferenceEquals(error, fault) || error?.Message == fault.Message, "the original error propagates (not masked): " + Describe(error));
        Assert.Equal("0", await R4Fix.SuperScalarAsync(fx, """
            SELECT count(*)::text FROM platform.operator_action_log WHERE target_org_id = @o AND action = 'tenant.offboarding_started'
            """, ("o", id)));
        Assert.Equal("0", await R4Fix.SuperScalarAsync(fx, """
            SELECT count(*)::text FROM platform.tenant_lifecycle_event WHERE org_id = @o AND event_kind IN ('offboard_started', 'sandbox_reset')
            """, ("o", id)));
    }

    // ================================================================================================ AC4 (F159)

    private async Task AssertReadyReplacementRetiredAsync(OperatorSession op, Guid id, string code, Exception? error, string what)
    {
        Assert.True(error is not null, $"{what}: precondition: the reset ends with the injected fault");
        Assert.Equal("offboarded|reset_failed", await StateAsync(id));
        var (replacement, state) = await OnlyReplacementAsync(code);
        Assert.True(state == "offboarded|reset_failed", $"{what}: the completed (active, ready) replacement is retired, got {state}"); // main aa4bbb2: active|ready
        Assert.Equal("1", await R4Fix.SuperScalarAsync(fx, """
            SELECT count(*)::text FROM platform.operator_action_log
            WHERE target_org_id = @r AND action = 'tenant.offboarded' AND (detail::jsonb ->> 'replacement_failed')::boolean AND detail::jsonb ->> 'replaces' = @o
            """, ("r", replacement), ("o", id.ToString())));
        Assert.Equal("0", await ReadyReplacementsAsync(code));

        var later = await HttpResetAsync(op, id, code);
        Assert.True(later.IsSuccessStatusCode, $"{what}: a later reset with the real side effects succeeds, got {(int)later.StatusCode}: {await later.Content.ReadAsStringAsync()}");
        Assert.Equal("1", await ReadyReplacementsAsync(code));
    }

    [Fact] // CO-R7-1-AC4 (F159, case 1, red on main: the ready replacement stays active): CompleteAsync succeeded and the old record's final save fails: both the old record and the completed replacement end offboarded|reset_failed, the replacement with a tenant.offboarded row (replacement_failed, replaces = old id); no ready replacement remains; a later reset builds exactly one
    public async Task CO_R7_1_AC4_GivenFinalSaveFailsAfterReplacementReady_WhenReset_ThenReplacementRetiredAndRetryBuildsOne()
    {
        var (op, id, code) = await NewSandboxAsync("qa-r7c4a");
        var fired = false;
        var hook = new SaveHook();
        hook.Saving = c =>
        {
            if (fired) return Task.CompletedTask;
            if (c.ChangeTracker.Entries<Organization>().Any(e => e.State == EntityState.Modified && e.Entity.Id == id && e.Entity.SandboxSeedState == "ready"))
            {
                fired = true;
                throw new DbUpdateException("QA fault injected at the final save of the old record (CO-R7-1 AC4)");
            }

            return Task.CompletedTask;
        };

        var (_, error) = await ResetWithAsync(op, id, code, hook);

        Assert.True(fired, "precondition: the old record's final save was reached: " + Describe(error));
        await AssertReadyReplacementRetiredAsync(op, id, code, error, "final save fault");
    }

    [Fact] // CO-R7-1-AC4 (F159, case 2, after-success fault, red on main): the caller's token is cancelled right after the replacement was saved active and ready: same end state as case 1
    public async Task CO_R7_1_AC4_GivenCancellationAfterReplacementReady_WhenReset_ThenReplacementRetiredAndRetryBuildsOne()
    {
        var (op, id, code) = await NewSandboxAsync("qa-r7c4b");
        using var cts = new CancellationTokenSource();
        var hook = new SaveHook();
        hook.Saved = c =>
        {
            if (!cts.IsCancellationRequested
                && c.ChangeTracker.Entries<Organization>().Any(e => e.Entity.Id != id && e.Entity.Status == "active" && e.Entity.SandboxSeedState == "ready"))
            {
                cts.Cancel();
            }

            return Task.CompletedTask;
        };

        var (_, error) = await ResetWithAsync(op, id, code, hook, ct: cts.Token);

        Assert.True(cts.IsCancellationRequested, "precondition: the replacement was saved active and ready, then the token was cancelled: " + Describe(error));
        Assert.True(error is OperationCanceledException, "the cancellation propagates: " + Describe(error));
        await AssertReadyReplacementRetiredAsync(op, id, code, error, "cancellation after success");
    }

    // ================================================================================================ AC5 (F167)

    [Fact] // CO-R7-1-AC5 (F167, red on main: the recovery's exception replaces the original): RecordLifecycleAsync faults and the recovery save faults too: the caller sees the ORIGINAL InvalidOperationException "QA fault injected at RecordLifecycleAsync"
    public async Task CO_R7_1_AC5_GivenRecoverySaveFails_WhenReset_ThenOriginalExceptionSurvives()
    {
        var (op, id, code) = await NewSandboxAsync("qa-r7c5");
        var faulted = false;
        var hook = new SaveHook();
        hook.Saving = _ => faulted ? throw new DbUpdateException("QA fault injected at the recovery save (CO-R7-1 AC5)") : Task.CompletedTask;

        var (result, error) = await ResetWithAsync(op, id, code, hook,
            real => new FaultySideEffects(real, nameof(ITenantSideEffects.RecordLifecycleAsync), () => faulted = true));

        Assert.Null(result);
        Assert.True(faulted, "precondition: the RecordLifecycleAsync fault fired: " + Describe(error));
        Assert.True(error is InvalidOperationException && error.Message == "QA fault injected at RecordLifecycleAsync",
            "the original exception survives a failing recovery: " + Describe(error));
    }

    // ================================================================================================ AC6 (F3 ruling)

    [Fact] // CO-R7-1-AC6 (F3 ruling, red on main: the registry-offboarded sandbox is finished by reset): a reset_failed sandbox offboarded through the registry (offboard_started, no sandbox_reset) answers 409 sandbox_resetting and builds nothing; a genuine failed-reset original (offboard_started AND sandbox_reset) still retries and completes
    public async Task CO_R7_1_AC6_GivenRegistryOffboardedSandbox_WhenReset_Then409_AndGenuineFailedOriginalStillRetries()
    {
        var (op, registry, registryCode) = await NewSandboxAsync("qa-r7c6r");
        await PlantOffboardedAsync(registry, op.OperatorId, sandboxReset: false);
        var (_, genuine, genuineCode) = await NewSandboxAsync("qa-r7c6g");
        await PlantOffboardedAsync(genuine, op.OperatorId, sandboxReset: true);
        var orgs = await R4Fix.SuperScalarAsync(fx, "SELECT count(*)::text FROM platform.organization");

        var refused = await HttpResetAsync(op, registry, registryCode);
        await R4Fix.RefusedAnyAsync(refused, 409, "reset of a registry-offboarded sandbox (no sandbox_reset event)", Resetting);
        Assert.Equal(orgs, await R4Fix.SuperScalarAsync(fx, "SELECT count(*)::text FROM platform.organization"));
        Assert.Equal("offboarded|reset_failed", await StateAsync(registry));

        var retried = await HttpResetAsync(op, genuine, genuineCode);
        Assert.True(retried.IsSuccessStatusCode, $"a genuine failed reset is still retried, got {(int)retried.StatusCode}: {await retried.Content.ReadAsStringAsync()}");
        Assert.Equal("1", await ReadyReplacementsAsync(genuineCode));
    }

    /// <summary>
    /// Setup only (superuser, triggers off): offboarded + reset_failed with an offboard_started event; with <paramref name="sandboxReset"/> also the
    /// sandbox_reset event a genuine failed reset writes (CO-R7-1 F3). Without it, the record is one an operator offboarded through the registry.
    /// </summary>
    private async Task PlantOffboardedAsync(Guid id, Guid operatorId, bool sandboxReset)
    {
        await fx.SuperExecWithoutTriggersAsync("UPDATE platform.organization SET status = 'offboarded', sandbox_seed_state = 'reset_failed', row_version = row_version + 1 WHERE id = @o", ("o", id));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO platform.tenant_lifecycle_event (org_id, id, event_kind, operator_id, reason, created_by, updated_by)
            VALUES (@o, uuidv7(), 'offboard_started', @op, 'Offboarded (QA R7 CO-R7-1, planted)', @op, @op)
            """, ("o", id), ("op", operatorId));
        if (sandboxReset)
        {
            await fx.SuperExecWithoutTriggersAsync("""
                INSERT INTO platform.tenant_lifecycle_event (org_id, id, event_kind, operator_id, reason, created_by, updated_by)
                VALUES (@o, uuidv7(), 'sandbox_reset', @op, 'Reset for the next demo (QA R7 CO-R7-1, planted)', @op, @op)
                """, ("o", id), ("op", operatorId));
        }
    }
}
