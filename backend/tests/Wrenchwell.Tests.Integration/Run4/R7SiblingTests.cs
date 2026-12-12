using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R7 sibling (QA): the orchestrator instruction that overrides spec 7.2 RN4 - EVERY run row the engine writes, a skipped
/// conditions_false row included, writes its automation.run.* audit event (automation.run.skipped) with actor kind rule and the run id as
/// provenance (request_id = the run id, client_operation_key "automation_run:&lt;id&gt;"). Control: a matching order executes and writes
/// automation.run.executed. Helpers and assumptions: <see cref="R7"/> Q1-Q11 (every R7 name is qualified: a bare Rules clashes).
/// </summary>
public sealed class R7SiblingTests(TestDatabase fx)
{
    private Task<long> RunAuditWithProvenanceAsync(Guid org, string action, Guid run) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event
            WHERE action = @a AND entity_id = @r AND actor_kind = 'rule' AND request_id = @r AND client_operation_key = @k
            """, ("a", action), ("r", run), ("k", "automation_run:" + run.ToString("D")));

    private async Task<Guid[]> RunIdsForEventAsync(Guid org, Guid rule, Guid wo)
    {
        var created = await R7.AuditRowIdAsync(fx, org, WorkOrderEvents.Created, wo);
        return [.. (await R7.RunRowsAsync(fx, org, rule)).Where(r => R7.EventRef(r) == created.ToString()).Select(R7.Id)];
    }

    [Fact] // R7 orchestrator instruction (overrides spec 7.2 RN4) / K140 / Q5: a conditions_false run row writes automation.run.skipped (actor kind rule, run id as provenance); control: a matching order executes and writes automation.run.executed
    public async Task R7_GivenConditionsFalse_WhenJobRuns_ThenSkippedRowAndSkippedAuditWritten()
    {
        var c = await R7.CtxAsync(fx, "condfalse");
        await R7.UserAsync(fx, c, "SUP", "r7sibsup", c.Site);
        var supRole = await R7.SupervisorRoleAsync(fx, c);
        var body = new Dictionary<string, object?>(R7.OnCreated(c, [R7.NotifyRole(supRole)])) { ["conditions"] = new[] { R7.Cond("priority", "eq", "emergency") } };
        var rule = R1b.Id(await R7.EnabledAsync(c, body));

        var routine = await R7.DraftAsync(c, priority: c.X.PrioRoutine); // the condition is false for this order
        Assert.NotEqual("emergency", await R7.PriorityCodeAsync(fx, c.Org, routine));
        var emergency = await R7.DraftAsync(c, priority: c.X.PrioEmergency); // control: the condition holds
        await R7.CyclesAsync(c.Org, 2);

        // conditions false: exactly one run for (rule, event), skipped conditions_false, with exactly one skipped audit row (actor kind rule)
        var skippedId = Assert.Single(await RunIdsForEventAsync(c.Org, rule, routine));
        var skipped = Assert.Single(await R7.RunsOfAsync(fx, c.Org, rule, subject: routine));
        Assert.Equal(skippedId, R7.Id(skipped));
        Assert.Equal(R7.Skipped, R7.Outcome(skipped));
        Assert.Equal("conditions_false", R7.Reason(skipped));
        Assert.Empty(await R7.ActionRowsAsync(fx, c.Org, skippedId));
        Assert.Equal(1L, await R7.AuditAsync(fx, c.Org, R7.RunSkipped, skippedId));
        Assert.Equal(1L, await R7.AuditByKindAsync(fx, c.Org, R7.RunSkipped, skippedId, "rule"));
        Assert.Equal(1L, await RunAuditWithProvenanceAsync(c.Org, R7.RunSkipped, skippedId));
        Assert.Equal(0L, await R7.AuditAsync(fx, c.Org, R7.RunExecuted, skippedId));

        // control: the matching order executes and writes automation.run.executed (actor kind rule, run id as provenance), never skipped
        var executedId = Assert.Single(await RunIdsForEventAsync(c.Org, rule, emergency));
        var executed = Assert.Single(await R7.RunsOfAsync(fx, c.Org, rule, subject: emergency));
        Assert.Equal(R7.Executed, R7.Outcome(executed));
        Assert.Equal(executedId, R7.Id(executed));
        Assert.Equal(1L, await R7.AuditByKindAsync(fx, c.Org, R7.RunExecuted, executedId, "rule"));
        Assert.Equal(1L, await RunAuditWithProvenanceAsync(c.Org, R7.RunExecuted, executedId));
        Assert.Equal(0L, await R7.AuditAsync(fx, c.Org, R7.RunSkipped, executedId));

        // a later cycle adds nothing: still one run per (rule, event) and one skipped audit row
        await R7.CyclesAsync(c.Org, 2);
        Assert.Single(await RunIdsForEventAsync(c.Org, rule, routine));
        Assert.Equal(1L, await R7.AuditAsync(fx, c.Org, R7.RunSkipped, skippedId));
    }
}
