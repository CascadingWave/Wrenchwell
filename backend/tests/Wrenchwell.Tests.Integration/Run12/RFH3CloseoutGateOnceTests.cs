using System.Diagnostics;
using System.Net;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Eq;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster H, R4 delta item 3 (QA25; COST ONLY - a counter that pins the behaviour, plus the existing behaviour guards):
/// work\fixitems_r4b.txt "R4 delta review" item 3 (LOW). CloseoutService.EnsureEpisodeReturnGatesAsync (CloseoutOutOfService.cs) asks the
/// return-to-service gate to DECIDE each asset more than once (WorkOrderReturnPassesAsync, then EnsureWorkOrderReturnAsync for the refusal or
/// for the gate_passed row, each running ReturnToServiceGate.DecideWorkOrderReturnAsync). QA contract (each lives here once; the Developer
/// honours it or raises it):
/// H3a. The gate decides once per asset and answers with that decision. Counter: the decision reads the asset's pack flags
///      (BlockingTypesAsync, one SELECT on app.asset_pack_flag per decision; nothing else in the method reads that table), so the number of SQL
///      commands naming app.asset_pack_flag that the unit's AppDbContext sends during one call of EnsureEpisodeReturnGatesAsync is the number of
///      decisions: exactly 1 for one out-of-service asset, whether the gate passes (gate_passed in the caller's unit) or refuses (409
///      return_confirmation_incomplete and one assets.returntoservice.refused row in its own unit). Today 2. The method is reached by reflection
///      (private; if the fix renames it, the Developer points this test at the successor - a disclosed set-up change, the counter unchanged).
///      The passing call runs in a unit that is then rolled back (nothing kept).
/// H3b. Behaviour guards (green today, must stay green): R4cFixTests D5_* (verify and close refused with a failed confirmation or an
///      undesignated person: 409, one refusal row, nothing returned; everything passed: returned, gate_passed once; the truck without gate data
///      returned as before; Bravo verifying Alpha's order: 404, no gate row). Not duplicated here; re-run with this cluster.
/// H3c. Cross-organization: run as Bravo, Alpha's order is not found (row-level security) and the gate is never asked (0 decisions).
/// The doer set "read once after the first asset lock" (optional part of the item) is not tested. Synthetic data only; R12Eq world; fixed dates.
/// Register (Run 13b Gate 4, orchestrator-approved test fix, disclosed): Run 13b R3 (HCF-50) added a SEPARATE read of app.asset_pack_flag on the
/// gate path: CloseoutService.EnsureEpisodeReturnGatesAsync calls ReturnToServiceGate.DecideOverdueAsync (CloseoutOutOfService.cs:158), whose
/// ReturnSpecAsync (EquipmentR12.cs ~319) reads ClassConfigFallback.BlockAsync (ClassConfigFallback.cs ~25) for a class with no pack_config:
/// one SELECT joining asset_pack_flag and pack_flag_definition. The crane class (safety_equipment.pack.json, overhead_crane) ships no
/// pack_config, so that read runs once per asset. The decision counter now counts only the decision's own command (BlockingTypesAsync: names
/// app.asset_pack_flag and NOT the table platform.pack_flag_definition), still exactly 1; the fallback read is counted apart (exactly 1, one asset), so a gate that
/// decided twice would still show 2 decisions and a fallback read is never mistaken for a decision.
/// </summary>
public sealed class RFH3CloseoutGateOnceTests(TestDatabase fx)
{
    // the table names (FlagTable, DefinitionTable) live in RFH3CommandClassifier (Run 15 K, FX15-13)
    private static readonly string[] Confirmations = ["Guards reinstalled", "Safety devices reactivated", "Maintenance equipment removed"];

    private sealed record Rts(Eq E, Guid Asset, Guid Wo, R2Pack.Person Repairer, R2Pack.Person Verifier);

    private sealed class Rollback : Exception
    {
        public Rollback()
            : base("QA: roll the unit back")
        {
        }
    }

    /// <summary>The R4cFixTests D-5 set-up: a crane at Plant 1 out of service on its order, the three confirmations recorded (the named ones failed), completed; both people designated.</summary>
    private async Task<Rts> CompletedAsync(string key, params string[] failed)
    {
        var e = await WorldAsync(fx, "rfh3" + key, Chi(2027, 5, 4, 8));
        var asset = await AssetAsync(fx, e, e.Crane, "Crane CR-31", "CR31", safety: true);
        var repairer = await BaselineAsync(fx, e, BaselineRoles.Technician, "Rene");
        var verifier = await BaselineAsync(fx, e, BaselineRoles.Supervisor, "Vera");
        var designated = await QualTypeAsync(fx, e.Org, DesignatedPerson);
        await HoldsAsync(e.X.AdminA, repairer.Id, designated, "2026-12-01", "2028-12-01");
        await HoldsAsync(e.X.AdminA, verifier.Id, designated, "2026-12-01", "2028-12-01");
        var wo = await OrderAsync(fx, e, asset, "Hoist brake repair CR-31");
        var assign = await R12Proc.AssignAsync(e.X.AdminA, wo, repairer.Id);
        if (assign.StatusCode == HttpStatusCode.Conflict) assign = await R12Proc.AssignAsync(e.X.AdminA, wo, repairer.Id, ack: true, reason: "Repair by the crane crew");
        await R9Calc.OkAsync(assign, "set-up: assign the repairer");
        await R6Q.StartAsync(e.X.AdminA, wo);
        Now = Chi(2027, 5, 4, 9);
        await R6aQa.OkOrCreatedAsync(await R6aQa.OutOfServiceAsync(repairer.Client, wo, asset, await R5aQa.ReasonAsync(fx, e.Org)), "set-up: out of service on the order");
        foreach (var label in Confirmations)
        {
            await R9Calc.OkAsync(await R6Q.RecordStepAsync(repairer.Client, wo, await StepAsync(fx, e.Org, wo, label), failed.Contains(label) ? "failed" : "passed"), $"set-up: {label}");
        }

        Now = Chi(2027, 5, 6, 8);
        await R6aQa.OkOrCreatedAsync(await R6aQa.CompleteViaCloseoutAsync(repairer.Client, wo, "found"), "set-up: the repairer completes the order");
        Now = Chi(2027, 5, 6, 9);
        return new Rts(e, asset, wo, repairer, verifier);
    }

    private static readonly MethodInfo Gates = typeof(CloseoutService).GetMethod("EnsureEpisodeReturnGatesAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                                               ?? throw new InvalidOperationException("H3a: CloseoutService.EnsureEpisodeReturnGatesAsync (or its successor) is the method under test");

    /// <summary>One call of the gate method for <paramref name="wo"/> in <paramref name="org"/> as <paramref name="actor"/>: the decisions counted and the exception it threw (the unit then rolled back).</summary>
    private static async Task<(int Decisions, Exception? Thrown)> GatesOnceAsync(Guid org, Guid actor, Guid wo)
    {
        var (decisions, _, thrown) = await GatesCountedAsync(org, actor, wo);
        return (decisions, thrown);
    }

    /// <summary>
    /// The decisions (commands naming asset_pack_flag but not pack_flag_definition: BlockingTypesAsync) and the HCF-50 fallback reads (commands
    /// naming both tables: ClassConfigFallback.BlockAsync) of one call of the gate method.
    /// </summary>
    private static async Task<(int Decisions, int FallbackReads, Exception? Thrown)> GatesCountedAsync(Guid org, Guid actor, Guid wo)
    {
        var decisions = -1;
        var fallbacks = -1;
        Exception? thrown = null;
        var ex = await R12Rfgh.AsAsync(org, ActorKind.User, actor, "ui", async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var svc = R12Rfgh.Service<CloseoutService>(sp);
            (decisions, fallbacks) = await CountSplitAsync(db, async () =>
            {
                var order = await db.Set<WorkOrder>().SingleOrDefaultAsync(w => w.Id == wo);
                if (order is null) return;
                try
                {
                    // Run 13 Gate 4 code review round 1 (CR1-3, test edit): the gate method gained the warn-mode reason parameter; null is the old behaviour (no reason)
                    await (Task)Gates.Invoke(svc, [order, null, CancellationToken.None])!;
                }
                catch (Exception e)
                {
                    thrown = e is TargetInvocationException t ? t.InnerException : e;
                }
            });
            throw new Rollback();
        });
        Assert.True(ex is Rollback, $"the unit ran to its rollback: {R12Rec.Show(ex)}");
        return (decisions, fallbacks, thrown);
    }

    /// <summary>The commands <paramref name="context"/> sends during <paramref name="work"/>: (naming asset_pack_flag only, naming both tables).</summary>
    private static async Task<(int FlagOnly, int Both)> CountSplitAsync(object context, Func<Task> work)
    {
        int flagOnly = 0, both = 0;
        // Run 15 K (FX15-13): the classification is RFH3CommandClassifier (unit-tested with quoted and unquoted identifiers)
        using var observer = new SplitObserver(context, text =>
        {
            switch (RFH3CommandClassifier.Classify(text))
            {
                case RFH3CommandClassifier.Kind.FallbackRead:
                    Interlocked.Increment(ref both);
                    break;
                case RFH3CommandClassifier.Kind.Decision:
                    Interlocked.Increment(ref flagOnly);
                    break;
            }
        });
        using (DiagnosticListener.AllListeners.Subscribe(observer)) await work();
        return (flagOnly, both);
    }

    private sealed class SplitObserver(object context, Action<string> seen) : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly List<IDisposable> _subs = [];

        public void Dispose()
        {
            lock (_subs)
            {
                foreach (var x in _subs) x.Dispose();
                _subs.Clear();
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(DiagnosticListener value)
        {
            if (value.Name != "Microsoft.EntityFrameworkCore") return;
            lock (_subs) _subs.Add(value.Subscribe(this));
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Key != "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting") return;
            if (value.Value is Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData d && ReferenceEquals(d.Context, context)) seen(d.Command.CommandText);
        }
    }

    [Fact] // H3a (red, counter): everything passed -> one call of the gate method decides the crane once (today twice: passes, then ensure); no exception
    public async Task H3_GivenPassingGate_WhenEpisodeGatesRun_ThenDecidedOnce()
    {
        var r = await CompletedAsync("ok");
        var (decisions, fallbacks, thrown) = await GatesCountedAsync(r.E.Org, r.Verifier.Id, r.Wo);
        Assert.True(thrown is null, $"the gate passes: {R12Rec.Show(thrown)}");
        Assert.Equal(1, decisions);
        Assert.Equal(1, fallbacks); // control: the HCF-50 fallback read is seen, and counted apart from the decision
    }

    [Fact] // H3a (red, counter): "Safety devices reactivated" failed -> one decision, the gate's 409 return_confirmation_incomplete and exactly one assets.returntoservice.refused row (today 2 decisions)
    public async Task H3_GivenRefusingGate_WhenEpisodeGatesRun_ThenDecidedOnceOneRefusal()
    {
        var r = await CompletedAsync("no", "Safety devices reactivated");
        var before = await AuditNamingAsync(fx, r.E.Org, RtsRefused, r.Asset);
        var (decisions, fallbacks, thrown) = await GatesCountedAsync(r.E.Org, r.Verifier.Id, r.Wo);
        Assert.True(thrown is CodedException { Status: 409 } c && c.Code == ConfirmationIncomplete, $"the gate refuses: {R12Rec.Show(thrown)}");
        Assert.Equal(1, decisions);
        Assert.Equal(1, fallbacks); // control: the HCF-50 fallback read is seen, and counted apart from the decision
        Assert.Equal(before + 1, await AuditNamingAsync(fx, r.E.Org, RtsRefused, r.Asset));
        Assert.Equal(0L, await AuditNamingAsync(fx, r.E.Org, RtsPassed, r.Asset));
    }

    [Fact] // H3c cross-org (guard): as Bravo's administrator, Alpha's order is not found and the gate is never asked (0 decisions)
    public async Task H3_CrossOrg_GivenOtherOrganization_WhenEpisodeGatesRun_ThenNoDecision()
    {
        var r = await CompletedAsync("x");
        var bravo = await R12Pack.OrgAsync(fx, "rfh3x-b", Now);
        var (decisions, thrown) = await GatesOnceAsync(bravo.Org, bravo.AdminAId, r.Wo);
        Assert.Null(thrown);
        Assert.Equal(0, decisions);
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, r.E.Org, r.Asset));
    }
}
