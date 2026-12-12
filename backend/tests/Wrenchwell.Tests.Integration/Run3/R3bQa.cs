using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R3b helpers (work order assignment and queue, qualification warnings, approvals, work order notices: WOM-09,
/// WOM-11, WOM-33a, WOM-34; F6; R3a carry-ins). Contract: Runs/Run3/work/dev_scratch/briefs/R3b_contract.md (F47-F52, "R3a
/// carry-ins") and FunctionalSpec_Wrenchwell_WorkOrders_v1 sections 6.1-6.3, 7.3, 7.7, 8, 10.3.
/// Everything new is reached through HTTP, SQL text or reflection, so this project compiles before the round exists (red).
/// Plain static methods (no extension methods) so no name collides with the R1/R2/R3a helpers of this namespace.
///
/// Assumptions encoded (QA; the contract fixes tables, states, codes and events but not routes or JSON names - the Developer
/// rules at Gate 3 if they differ; each assumption lives here once):
/// B1. Assign (AS1): POST /work-orders/{id}/assignments {userIds: Guid[], teamId: Guid?, acknowledgeWarnings: bool, reason: string?}.
///     200 answers {assignments: [...], refused: [{userId|teamId, code, message}], warnings: [...]}; each person/team is evaluated
///     separately (one not assignable is listed in "refused", the rest are assigned). With unacknowledged qualification warnings
///     nothing is assigned: 409 code "qualification_warning" carrying "warnings" (the IQualificationCheck QualificationWarning
///     shape: userId, typeName, status expired|expiring|missing, expiresOn, message). acknowledgeWarnings true without a reason: 422
///     with a field error on "reason". Neither people nor team: 422.
/// B2. Pick (AS2): POST /work-orders/{id}/pick {rowVersion, acknowledgeWarnings?, reason?} answers 200 (the order view). The second
///     of two picks: 409 "wo_already_taken" whose text names the winner ("Already taken by <name>").
/// B3. Release (AS3): POST /work-orders/{id}/assignments/{assignmentId}/release {reason}; reassign (AS4):
///     POST /work-orders/{id}/assignments/{assignmentId}/reassign {userId | teamId, acknowledgeWarnings, reason}. 200.
/// B4. Assignment check (WOM-11-AC2): GET /work-orders/{id}/assignment-check?userId= answers {warnings: [...]} (or a bare array).
/// B5. Unassigned queue: GET /work-orders?unassigned=true answers the list page {items: [{id, ...}]}.
/// B6. State is read from app.work_order_assignment (F47 columns) and app.work_order_approval (F49 columns); audit events of the
///     round are counted on the order id OR on the assignment/approval row id (the entity the builder chooses).
/// B7. The work order type setting gains "requiredQualificationTypeIds" (GET /settings/types and the PUT body; F48).
/// B8. Approval (F49): submit and the approve/decline transitions keep the R1a route (POST /transitions); the approval record routes
///     POST /work-orders/{id}/approval/approve {rowVersion}, /approval/decline {reasonId, reasonText, rowVersion} (any open round:
///     pending, re-approval round 2, exempt_pending) and /approval/exempt {rowVersion} (WO18/AP4 from Draft); the queue
///     GET /work-orders/approvals?tab=pending|reapproval|after_fact|lapsed answers {items: [{workOrderId or id, ...}]} or an array.
///     Separation refusal: 403 "approve_own_order".
/// B9. Rule data (F49): an organization's own approved version of rule set "workorders.approval" with the keys
///     workorders.approval.threshold_default_usd and workorders.approval.after_fact_approval_hours (the platform set is seeded with
///     no value: none until set).
/// B10. Jobs (spec 10.3) are Worker types in Wrenchwell.Hosting or Wrenchwell.Modules.Work with an instance
///     RunForOrganizationAsync(Guid, CancellationToken) or a static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken):
///     WorkOrderOverdueJobs, ApprovalLapseJobs, AssigneeDeactivatedJobs (the last is optional: the R2a deactivation listener may
///     flag at once; it is run when it exists).
/// B11. Start (WO9) of an unassigned order by an administrator behaves like a supervisor (the starter becomes the assignee), so the
///     R1 helpers that start orders as the administrator keep working.
/// B12. The work order view gains "assignees": the active rows as [{assignmentId, kind person|team, userId?, teamId?, name, inactive,
///     warningCodes}] (the detail's assignee panel, F51; the E2E reads it as the out-of-band check).
/// </summary>
public static class R3bQa
{
    public const string Base = WoQa.Base;
    public const string RuleSet = "workorders.approval";
    public const string ThresholdKey = "workorders.approval.threshold_default_usd";
    public const string AfterFactKey = "workorders.approval.after_fact_approval_hours";

    // ------------------------------------------------------------------------------------------- users

    public sealed record U(Guid Id, ApiClient Client, string Name, string Email);

    /// <summary>A user of a baseline role (WoQa role code ADM/PLN/SUP/TEC/...) limited to <paramref name="sites"/> (none = all sites).</summary>
    public static async Task<U> UserAsync(TestDatabase fx, WoQa.Ctx x, string role, string who, params Guid[] sites)
    {
        var email = $"{who}.{Guid.NewGuid():N}"[..24].ToLowerInvariant() + $"@{x.O.Org.Code}.test";
        var name = $"{who} {Guid.NewGuid().ToString("N")[..4]}";
        var id = await fx.CreateUserAsync(x.Org, name, email, WoQa.Roles(role), sites.Length == 0 ? null : sites);
        return new U(id, await fx.SessionAsync(x.O.Org.Code, email), name, email);
    }

    /// <summary>A user with a custom role holding exactly <paramref name="permissions"/> (all sites).</summary>
    public static async Task<U> RoleUserAsync(TestDatabase fx, WoQa.Ctx x, string who, params string[] permissions)
    {
        var role = await Rb.CreatedAsync(await x.Admin.PostAsync("/api/v1/roles",
            new { name = $"QA {who} {Guid.NewGuid():N}"[..28], description = "R3b QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }), "create role");
        var email = $"{who}.{Guid.NewGuid():N}"[..24].ToLowerInvariant() + $"@{x.O.Org.Code}.test";
        var name = $"{who} {Guid.NewGuid().ToString("N")[..4]}";
        var id = await fx.CreateUserWithRoleAsync(x.Org, name, email, WoQa.Id(role));
        return new U(id, await fx.SessionAsync(x.O.Org.Code, email), name, email);
    }

    public static async Task DeactivateAsync(ApiClient admin, Guid user, string reason = "Left the company")
    {
        var u = await WoQa.OkAsync(await admin.GetAsync($"/api/v1/users/{user}"), "GET user");
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.PostAsync($"/api/v1/users/{user}/deactivate", new { reason, rowVersion = (int)u["rowVersion"]! }));
    }

    // ------------------------------------------------------------------------------------------- assignment (B1-B5)

    public static object AssignBody(Guid[]? users = null, Guid? team = null, bool ack = false, string? reason = null) =>
        new { userIds = users ?? [], teamId = team, acknowledgeWarnings = ack, reason };

    public static Task<HttpResponseMessage> AssignAsync(ApiClient c, Guid wo, Guid[]? users = null, Guid? team = null, bool ack = false, string? reason = null) =>
        c.PostAsync($"{Base}/{wo}/assignments", AssignBody(users, team, ack, reason));

    public static async Task<JsonObject> AssignOkAsync(ApiClient c, Guid wo, Guid[]? users = null, Guid? team = null, bool ack = false, string? reason = null) =>
        await WoQa.OkAsync(await AssignAsync(c, wo, users, team, ack, reason), "assign");

    public static JsonObject[] Warnings(JsonObject? o) =>
        o?["warnings"] is JsonArray a ? [.. a.Select(n => n!.AsObject())] : [];

    public static JsonObject[] Refused(JsonObject o) => o["refused"] is JsonArray a ? [.. a.Select(n => n!.AsObject())] : [];

    /// <summary>The order's row version as <paramref name="c"/> reads it (0 when the caller cannot read it).</summary>
    public static async Task<int> RvAsync(ApiClient c, Guid wo)
    {
        var res = await WoQa.GetAsync(c, wo);
        return res.StatusCode == HttpStatusCode.OK ? WoQa.Rv((JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!) : 0;
    }

    public static async Task<HttpResponseMessage> PickAsync(ApiClient c, Guid wo, int? rowVersion = null, bool ack = false, string? reason = null) =>
        await c.PostAsync($"{Base}/{wo}/pick", new { rowVersion = rowVersion ?? await RvAsync(c, wo), acknowledgeWarnings = ack, reason });

    public static Task<HttpResponseMessage> ReleaseAsync(ApiClient c, Guid wo, Guid assignment, string? reason = "Back to the pool") =>
        c.PostAsync($"{Base}/{wo}/assignments/{assignment}/release", new { reason });

    public static Task<HttpResponseMessage> ReassignAsync(ApiClient c, Guid wo, Guid assignment, Guid? user = null, Guid? team = null, bool ack = false, string? reason = null) =>
        c.PostAsync($"{Base}/{wo}/assignments/{assignment}/reassign", new { userId = user, teamId = team, acknowledgeWarnings = ack, reason });

    public static Task<HttpResponseMessage> CheckAsync(ApiClient c, Guid wo, Guid user) => c.GetAsync($"{Base}/{wo}/assignment-check?userId={user}");

    public static async Task<Guid[]> UnassignedAsync(ApiClient c, string extra = "")
    {
        var page = await WoQa.OkAsync(await c.GetAsync($"{Base}?unassigned=true&pageSize=200{extra}"), "GET unassigned queue");
        return [.. page["items"]!.AsArray().Select(n => WoQa.Id(n!.AsObject()))];
    }

    // ------------------------------------------------------------------------------------------- assignment rows (B6)

    public static Task<long> ActiveRowsAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_assignment WHERE work_order_id = @w AND state = 'active'", ("w", wo));

    public static Task<long> RowsAsync(TestDatabase fx, Guid org, Guid wo, string? state = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_assignment WHERE work_order_id = @w AND (@s::text IS NULL OR state = @s)", ("w", wo), ("s", state));

    /// <summary>The newest assignment row of a person (or team) on an order; Guid.Empty when none.</summary>
    public static Task<Guid> RowIdAsync(TestDatabase fx, Guid org, Guid wo, Guid? user = null, Guid? team = null) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT coalesce((SELECT id FROM app.work_order_assignment WHERE work_order_id = @w
                AND (@u::uuid IS NULL OR assignee_user_id = @u) AND (@t::uuid IS NULL OR assignee_team_id = @t)
                ORDER BY assigned_at DESC, id DESC LIMIT 1), '00000000-0000-0000-0000-000000000000'::uuid)
            """, ("w", wo), ("u", user), ("t", team)));

    /// <summary>"state|inactive(true/false)|warning count" of an assignment row.</summary>
    public static Task<string> RowAsync(TestDatabase fx, Guid org, Guid row) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT state || '|' || (assignee_inactive_at IS NOT NULL)::text || '|' || coalesce(cardinality(warning_codes), 0)::text
            FROM app.work_order_assignment WHERE id = @r
            """, ("r", row)));

    /// <summary>Audit events of an action on the order or on any of its assignment rows.</summary>
    public static Task<long> AssignAuditAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a
            AND (entity_id = @w OR entity_id IN (SELECT id FROM app.work_order_assignment WHERE work_order_id = @w))
            """, ("a", action), ("w", wo));

    /// <summary>All text (old, new, reason) of the audit events of an action on the order or its assignment rows.</summary>
    public static Task<string> AssignAuditTextAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | '), '')
            FROM audit.audit_event WHERE action = @a
            AND (entity_id = @w OR entity_id IN (SELECT id FROM app.work_order_assignment WHERE work_order_id = @w))
            """, ("a", action), ("w", wo)));

    /// <summary>qualification.warning_overridden rows for a person whose subject is the order (the PLT-18 AC3 shape).</summary>
    public static Task<long> OverridesAsync(TestDatabase fx, Guid org, Guid user, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'qualification.warning_overridden' AND entity_id = @u AND new_value->>'subject_id' = @s",
            ("u", user), ("s", wo.ToString()));

    // ------------------------------------------------------------------------------------------- qualifications and type settings (B7)

    public static async Task<Guid> QualTypeAsync(ApiClient admin, string name) =>
        Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/qualification-types",
            new { name, issuerGuidance = "State licensing board", requiresExpiry = true, requiresEvidence = false })))["id"]!);

    public static async Task<Guid> AddQualAsync(ApiClient admin, Guid user, Guid type, DateOnly? expires) =>
        Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync($"/api/v1/users/{user}/qualifications",
            new { qualificationTypeId = type, certificateNumber = "QA-" + Guid.NewGuid().ToString("N")[..6], issuer = "State board", issuedOn = (DateOnly?)null, expiresOn = expires, verified = true })))["id"]!);

    /// <summary>PUT a seeded type's setting with the required qualifications (and optionally approval_required); the rest copied from GET.</summary>
    public static async Task<JsonObject> SetTypeAsync(ApiClient admin, Guid valueId, Guid[]? requiredQualifications = null, bool? approvalRequired = null)
    {
        var t = (await WoQa.TypesAsync(admin)).Single(v => Guid.Parse((string)v["valueId"]!) == valueId);
        var current = t["requiredQualificationTypeIds"] is JsonArray a ? a.Select(n => Guid.Parse((string)n!)).ToArray() : [];
        var body = new
        {
            label = (string?)t["label"],
            closeoutLevel = (string?)t["closeoutLevel"],
            verificationRequired = (bool)t["verificationRequired"]!,
            approvalRequired = approvalRequired ?? (bool)t["approvalRequired"]!,
            plannedDefault = (bool)t["plannedDefault"]!,
            regulated = (bool)t["regulated"]!,
            active = (bool)t["active"]!,
            requiredQualificationTypeIds = requiredQualifications ?? current,
            rowVersion = (int)t["rowVersion"]!,
        };
        return await WoQa.OkAsync(await admin.PutAsync($"{Base}/settings/types/{valueId}", body), "PUT type");
    }

    // ------------------------------------------------------------------------------------------- approval rule data (B9)

    /// <summary>The organization's own approved version of rule set workorders.approval with the given values (in force since yesterday).</summary>
    public static async Task ApprovalRulesAsync(TestDatabase fx, ApprovalOrg o, decimal? thresholdUsd, decimal? afterFactHours)
    {
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, uuidv7(), @n, 1, 'QA organization approval rule', current_date - 1, 'approved', @a, now(), @c, @c)
            """, ("o", o.Org.OrgId), ("n", RuleSet), ("a", o.Admin2Id), ("c", o.Org.AdminId));
        foreach (var (key, value, unit) in new[] { (ThresholdKey, thresholdUsd, "USD"), (AfterFactKey, afterFactHours, "hours") })
        {
            if (value is null) continue;
            await fx.SuperExecAsync("""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
                SELECT @o, uuidv7(), s.id, @k, 'number', @v, @u, 'QA organization approval rule', current_date - 1, @c, @c
                FROM rules.rule_set s WHERE s.org_id = @o AND s.name = @n
                """, ("o", o.Org.OrgId), ("k", key), ("v", value.Value), ("u", unit), ("c", o.Org.AdminId), ("n", RuleSet));
        }
    }

    // ------------------------------------------------------------------------------------------- approvals (B8)

    public static Task<HttpResponseMessage> TransitionAsync(ApiClient c, Guid wo, string transition, int rv, Guid? reasonId = null, string? reasonText = null) =>
        WoQa.MoveAsync(c, wo, WoQa.Transition(transition, rv, reasonId, reasonText));

    public static async Task<HttpResponseMessage> ApproveAsync(ApiClient c, Guid wo, ApiClient? rvFrom = null) =>
        await c.PostAsync($"{Base}/{wo}/approval/approve", new { rowVersion = await RvAsync(rvFrom ?? c, wo) });

    public static async Task<HttpResponseMessage> DeclineAsync(ApiClient c, Guid wo, Guid? reasonId, string? reasonText, ApiClient? rvFrom = null) =>
        await c.PostAsync($"{Base}/{wo}/approval/decline", new { reasonId, reasonText, rowVersion = await RvAsync(rvFrom ?? c, wo) });

    public static async Task<HttpResponseMessage> ExemptAsync(ApiClient c, Guid wo) =>
        await c.PostAsync($"{Base}/{wo}/approval/exempt", new { rowVersion = await RvAsync(c, wo) });

    public static async Task<Guid[]> ApprovalQueueAsync(ApiClient c, string tab)
    {
        var res = await c.GetAsync($"{Base}/approvals?tab={tab}");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET approvals {tab}: expected 200, got {(int)res.StatusCode}: {text}");
        var node = JsonNode.Parse(text);
        var items = node is JsonArray arr ? arr : node!["items"]!.AsArray();
        return [.. items.Select(n => n!.AsObject()).Select(o => Guid.Parse((string?)o["workOrderId"] ?? (string)o["id"]!))];
    }

    /// <summary>The newest approval round of an order as "state|round|threshold|estimate|decided_by|due_by set"; "" when none.</summary>
    public static Task<string> ApprovalAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce((SELECT state || '|' || round::text || '|' || coalesce(trim_scale(threshold_snapshot)::text, '') || '|' || coalesce(trim_scale(estimate_snapshot)::text, '')
                || '|' || coalesce(decided_by::text, '') || '|' || (due_by IS NOT NULL)::text
                FROM app.work_order_approval WHERE work_order_id = @w ORDER BY round DESC, requested_at DESC LIMIT 1), '')
            """, ("w", wo)));

    public static Task<long> ApprovalRowsAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_approval WHERE work_order_id = @w", ("w", wo));

    /// <summary>Hours between requested_at (or now) and due_by of the newest exempt round (fractional).</summary>
    public static Task<double> DueInHoursAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<double>(c, """
            SELECT extract(epoch FROM (due_by - now())) / 3600.0 FROM app.work_order_approval WHERE work_order_id = @w AND due_by IS NOT NULL ORDER BY round DESC LIMIT 1
            """, ("w", wo)));

    public static Task<long> ApprovalAuditAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a
            AND (entity_id = @w OR entity_id IN (SELECT id FROM app.work_order_approval WHERE work_order_id = @w))
            """, ("a", action), ("w", wo));

    /// <summary>The actor role snapshot of the newest audit event of an action on the order or its approval rows.</summary>
    public static Task<string> ApprovalActorAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce((SELECT actor_name || '|' || coalesce(actor_role_snapshot, '') FROM audit.audit_event WHERE action = @a
            AND (entity_id = @w OR entity_id IN (SELECT id FROM app.work_order_approval WHERE work_order_id = @w)) ORDER BY seq DESC LIMIT 1), '')
            """, ("a", action), ("w", wo)));

    // ------------------------------------------------------------------------------------------- delegations (F6)

    public static async Task<Guid> DelegateAsync(ApiClient by, Guid delegateId, DateOnly starts, DateOnly ends) =>
        Guid.Parse((string)(await R3.CreatedJsonAsync(await by.PostAsync("/api/v1/delegations", new
        {
            delegatorId = (Guid?)null, delegateId, startsOn = starts, endsOn = ends, areas = new[] { "work_orders" }, allSites = true, siteIds = Array.Empty<Guid>(), reason = "Annual leave",
        })))["id"]!);

    // ------------------------------------------------------------------------------------------- notices

    /// <summary>In-app notifications of a type to a user about one record.</summary>
    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, string type, Guid user, Guid subject) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND n.recipient_user_id = @u AND n.subject_record_id = @s
            """, ("t", type), ("u", user), ("s", subject));

    /// <summary>Notifications of any work order type (code starting work_order) to a user about one order.</summary>
    public static Task<long> AnyWoNoticesAsync(TestDatabase fx, Guid org, Guid user, Guid subject) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code LIKE 'work_order%' AND n.recipient_user_id = @u AND n.subject_record_id = @s
            """, ("u", user), ("s", subject));

    /// <summary>Delivery log rows of the newest notification of a type to a user about a record, as "channel|outcome" lines.</summary>
    public static async Task<List<string>> DeliveriesAsync(TestDatabase fx, Guid org, string type, Guid user, Guid subject) =>
        await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT d.channel, d.outcome FROM app.delivery_log_entry d WHERE d.notification_id = (
                SELECT n.id FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
                WHERE t.code = @t AND n.recipient_user_id = @u AND n.subject_record_id = @s ORDER BY n.created_at DESC LIMIT 1)
            ORDER BY d.channel, d.outcome
            """, ("t", type), ("u", user), ("s", subject)));

    // ------------------------------------------------------------------------------------------- jobs with a shifted clock (B10)

    public static readonly R1bQa.ShiftClock Clock = new();

    private static readonly object JobGate = new();
    private static ServiceProvider? _jobServices;

    private static ServiceProvider JobServices
    {
        get
        {
            lock (JobGate)
            {
                if (_jobServices is not null) return _jobServices;
                var services = new ServiceCollection();
                services.AddLogging();
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-r3b-jobs");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IClock>(Clock);
                _jobServices = services.BuildServiceProvider();
                return _jobServices;
            }
        }
    }

    public static Type? FindType(string name)
    {
        foreach (var asm in new[] { "Wrenchwell.Hosting", "Wrenchwell.Modules.Work" })
        {
            try
            {
                var t = Assembly.Load(asm).GetTypes().FirstOrDefault(x => x.Name == name);
                if (t is not null) return t;
            }
            catch (FileNotFoundException)
            {
            }
            catch (ReflectionTypeLoadException)
            {
            }
        }

        return null;
    }

    /// <summary>One run of the named per-organization job with the clock <paramref name="shift"/> ahead of real time.</summary>
    public static async Task RunJobAsync(string name, Guid org, TimeSpan shift)
    {
        var type = FindType(name);
        Assert.True(type is not null, $"{name} (spec 10.3) does not exist yet");
        Clock.Shift = shift;
        try
        {
            var instance = type!.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(CancellationToken)]);
            if (instance is not null)
            {
                await using var scope = JobServices.CreateAsyncScope();
                var job = scope.ServiceProvider.GetService(type) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
                await (Task)instance.Invoke(job, [org, CancellationToken.None])!;
                return;
            }

            var stat = type.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]);
            Assert.True(stat is not null, $"{name} has neither RunForOrganizationAsync(Guid, CancellationToken) nor RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken)");
            await (Task)stat!.Invoke(null, [JobServices.GetRequiredService<IServiceScopeFactory>(), org, CancellationToken.None])!;
        }
        finally
        {
            Clock.Shift = TimeSpan.Zero;
        }
    }

    public static async Task RunJobIfPresentAsync(string name, Guid org, TimeSpan shift)
    {
        if (FindType(name) is not null) await RunJobAsync(name, org, shift);
    }

    public const string OverdueJob = "WorkOrderOverdueJobs";
    public const string LapseJob = "ApprovalLapseJobs";
    public const string DeactivatedJob = "AssigneeDeactivatedJobs";
}
