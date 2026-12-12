using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Setup;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run4.R5Ins;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 Gate 4 fix loop (QA red first; tests only, grounded at 1ed17eb5). Database-backed checks for G4-3 (an entered existing certificate's
/// unattached file must be the caller's own upload), G4-5 (the people picker matches a literal "_" or "%") and H1 (every /api answer carries
/// Cache-Control no-store unless the endpoint set its own). The audit repartition checks (G4-2, G4-6) change the global audit structure and are
/// in <see cref="Run17Gate4TestsAuditRepartition"/> (same file, own collection). Synthetic data only.
/// </summary>
public sealed class Run17Gate4Tests(TestDatabase fx)
{
    private static string Hex(int n) => Convert.ToHexString(Guid.NewGuid().ToByteArray())[..n].ToLowerInvariant();

    // ============================================================================ G4-3

    /// <summary>A stored file_object row of the organization created by <paramref name="by"/>, attached to nothing (the S17-16 set-up pattern).</summary>
    private async Task<Guid> UnattachedFileAsync(Guid org, Guid by, string name)
    {
        var id = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.file_object (org_id, id, original_name, content_type, size_bytes, sha256, storage_key, scan_status, created_by, updated_by)
            VALUES (@o, @i, @n, 'image/jpeg', 2048, @h, @k, 'not_scanned', @b, @b)
            """, ("o", org), ("i", id), ("n", name), ("h", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(id.ToByteArray()))),
            ("k", $"{org}/r17g4/{id:N}"), ("b", by));
        return id;
    }

    private Task<long> InstancesAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.inspection_instance");

    // Expected red (1ed17eb5): FileProblemAsync with no work order accepts any file attached to nothing, whoever uploaded it: 201.
    [Fact] // G4-3: Bea (the second administrator) uploaded an unattached file; Dana enters an existing certificate naming Bea's file: 422 at certificateFileId; no instance created
    public async Task G4_3_GivenAnotherUsersUnattachedFile_WhenExistingCertificateEntered_Then422AndNothingCreated()
    {
        var c = await R3Pm.CtxAsync(fx, "r17g4-exist-other");
        var beas = await UnattachedFileAsync(c.Org, c.X.O.Admin2Id, "bea-certificate.jpg");
        var before = await InstancesAsync(c.Org);

        var res = await ExistingAsync(c.Admin, ExistingBody(await R3Pm.NewAssetAsync(c), null, fileId: beas));
        var body = await res.Content.ReadAsStringAsync();

        Assert.True(res.StatusCode == (HttpStatusCode)422, $"another user's unattached file: expected 422, got {(int)res.StatusCode}: {body}");
        var errors = (JsonNode.Parse(body) as JsonObject)?["errors"] as JsonObject;
        Assert.True(errors is not null && errors.ContainsKey("certificateFileId"), $"the refusal names certificateFileId: {body}");
        Assert.Equal(before, await InstancesAsync(c.Org));
    }

    [Fact] // G4-3 (control, green today and after): Dana enters an existing certificate naming her own unattached upload: created, the file stored on the instance
    public async Task G4_3_Control_GivenOwnUnattachedFile_WhenExistingCertificateEntered_ThenCreated()
    {
        var c = await R3Pm.CtxAsync(fx, "r17g4-exist-own");
        var own = await UnattachedFileAsync(c.Org, c.X.O.Org.AdminId, "dana-certificate.jpg");

        var view = await ExistingOkAsync(c.Admin, ExistingBody(await R3Pm.NewAssetAsync(c), null, fileId: own));

        Assert.Equal(own.ToString(), R3Pm.S(view, "certificateFileId"));
    }

    // ============================================================================ G4-5

    private async Task<HashSet<string>> PeopleIdsAsync(ApiClient admin, string q)
    {
        var res = await admin.GetAsync($"/api/v1/reports/people?q={Uri.EscapeDataString(q)}");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"people: {(int)res.StatusCode} {text}");
        var node = JsonNode.Parse(text);
        var rows = node is JsonArray a ? a : (node?["items"] as JsonArray) ?? [];
        return rows.Select(r => (string?)r?["id"]).Where(s => s is not null).Select(s => s!).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private Task<Guid> PersonAsync(Guid org, string orgCode, string name) =>
        fx.CreateUserAsync(org, name, $"g4p.{Guid.NewGuid():N}"[..20] + $"@{orgCode}.test", BaselineRoles.Technician);

    // Expected red (1ed17eb5): PeopleAsync escapes "_" as "\_" and calls the two-argument Like, rendered with ESCAPE '': the pattern then needs a
    // literal backslash, so the person whose name holds "_" is not found.
    [Fact] // G4-5: GET /reports/people?q= with a literal "_" finds the person whose name holds it, and not a person with another character in that place
    public async Task G4_5_GivenNameWithUnderscore_WhenPeopleSearched_ThenLiteralMatchOnly()
    {
        var c = await Run6.Rpt.CtxAsync(fx, "g4-people-us");
        var tag = Hex(6);
        var under = await PersonAsync(c.Org, c.I.Code, $"Qa_{tag} Underscore");
        var other = await PersonAsync(c.Org, c.I.Code, $"QaZ{tag} Plain");

        var ids = await PeopleIdsAsync(c.Admin, $"qa_{tag}");

        Assert.True(ids.Contains(under.ToString()), "the person whose name holds the literal \"_\" is found");
        Assert.False(ids.Contains(other.ToString()), "\"_\" is not a wildcard: a name with another character in its place is not matched");
    }

    // Expected red (1ed17eb5): as above for "%".
    [Fact] // G4-5: GET /reports/people?q= with a literal "%" finds the person whose name holds it, and not a person with other text in that place
    public async Task G4_5_GivenNameWithPercent_WhenPeopleSearched_ThenLiteralMatchOnly()
    {
        var c = await Run6.Rpt.CtxAsync(fx, "g4-people-pc");
        var tag = Hex(6);
        var pct = await PersonAsync(c.Org, c.I.Code, $"Qa%{tag} Percent");
        var other = await PersonAsync(c.Org, c.I.Code, $"QaLong{tag} Plain");

        var ids = await PeopleIdsAsync(c.Admin, $"qa%{tag}");

        Assert.True(ids.Contains(pct.ToString()), "the person whose name holds the literal \"%\" is found");
        Assert.False(ids.Contains(other.ToString()), "\"%\" is not a wildcard: a name with other text in its place is not matched");
    }

    // ============================================================================ H1

    private static string CacheControl(HttpResponseMessage res) =>
        res.Headers.TryGetValues("Cache-Control", out var v) ? string.Join(",", v) : string.Empty;

    /// <summary>Gate 4 round 2 (H1b): the X-Content-Type-Options value of an answer (response or content headers), empty when absent.</summary>
    private static string NoSniff(HttpResponseMessage res) =>
        res.Headers.TryGetValues("X-Content-Type-Options", out var v) || res.Content.Headers.TryGetValues("X-Content-Type-Options", out v) ? string.Join(",", v) : string.Empty;

    // Expected red (1ed17eb5): an ordinary JSON answer sets no Cache-Control.
    [Fact] // H1: an authenticated GET /api/v1/sites answers 200 with Cache-Control containing no-store
    public async Task H1_GivenAuthenticatedApiGet_WhenAnswered_ThenCacheControlNoStore()
    {
        var c = await Run6.Rpt.CtxAsync(fx, "g4-h1");

        var res = await c.Admin.GetAsync("/api/v1/sites");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("no-store", CacheControl(res), StringComparison.OrdinalIgnoreCase);
        // Gate 4 round 2 (H1b, added; expected red on aa95b7d5: an ordinary JSON answer sets no X-Content-Type-Options)
        Assert.True(string.Equals("nosniff", NoSniff(res), StringComparison.OrdinalIgnoreCase), $"H1b: X-Content-Type-Options nosniff (got \"{NoSniff(res)}\")");
    }

    // Expected red (1ed17eb5): the 401 carries no Cache-Control.
    [Fact] // H1: an unauthenticated GET /api/v1/sites answers 401 with Cache-Control containing no-store
    public async Task H1_GivenUnauthenticatedApiGet_When401_ThenCacheControlNoStore()
    {
        var anonymous = new ApiClient(fx.Api);

        var res = await anonymous.GetAsync("/api/v1/sites");

        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Contains("no-store", CacheControl(res), StringComparison.OrdinalIgnoreCase);
        // Gate 4 round 2 (H1b, added; expected red on aa95b7d5: the 401 carries no X-Content-Type-Options)
        Assert.True(string.Equals("nosniff", NoSniff(res), StringComparison.OrdinalIgnoreCase), $"H1b: X-Content-Type-Options nosniff on the 401 (got \"{NoSniff(res)}\")");
    }

    [Fact] // H1 (control, green today and after): a file download that sets its own "private, no-store" keeps exactly that value (private and no-store, not replaced)
    public async Task H1_Control_GivenDownloadWithOwnCacheControl_WhenAnswered_ThenPrivateNoStoreKept()
    {
        var c = await R3Pm.CtxAsync(fx, "r17g4-h1-dl");
        var type = Guid.Parse((string)(await R3.CreatedJsonAsync(await c.Admin.PostAsync("/api/v1/qualification-types",
            new { name = "Gas safe R17G4 " + Guid.NewGuid().ToString("N")[..6], issuerGuidance = "State licensing board", requiresExpiry = false, requiresEvidence = true })))["id"]!);
        var email = $"h1.{Guid.NewGuid():N}"[..20] + $"@{c.X.O.Org.Code}.test";
        var person = await fx.CreateUserAsync(c.Org, "Hal Headers", email, BaselineRoles.Technician, [c.Site]);
        var q = Guid.Parse((string)(await R3.CreatedJsonAsync(await c.Admin.PostAsync($"/api/v1/users/{person}/qualifications",
            new { qualificationTypeId = type, certificateNumber = "GS-R17G4", issuer = "State board", issuedOn = (DateOnly?)null, expiresOn = (DateOnly?)null, verified = false })))["id"]!);
        var rv = (int)(await R2.OkJsonAsync(await c.Admin.GetAsync($"/api/v1/qualifications/{q}")))["rowVersion"]!;
        await R2.OkJsonAsync(await c.Admin.PostAsync($"/api/v1/users/{person}/qualifications/{q}/evidence",
            R5Records.Form("gas-safe.pdf", "application/pdf", R5Records.Pdf("evidence R17G4"), new Dictionary<string, string?> { ["rowVersion"] = rv.ToString(System.Globalization.CultureInfo.InvariantCulture) })));

        var res = await c.Admin.GetAsync($"/api/v1/users/{person}/qualifications/{q}/evidence");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(res.Headers.CacheControl is { Private: true, NoStore: true }, $"the download keeps private, no-store (got {CacheControl(res)})");
        // Gate 4 round 2 (H1b, added): the download's own nosniff stays exactly one nosniff (set by the endpoint, not doubled by the middleware)
        Assert.True(string.Equals("nosniff", NoSniff(res), StringComparison.OrdinalIgnoreCase), $"H1b: the download keeps one nosniff (got \"{NoSniff(res)}\")");
    }
}

/// <summary>
/// Run 17 Gate 4 fix loop (QA red first; tests only, grounded at 1ed17eb5): AuditDefaultRepartition, G4-2 and G4-6.
/// G4-2(a): RunAsync gains an OPTIONAL parameter Func&lt;Guid, AuditRepartitionResult, CancellationToken, Task&gt;? recordMove, invoked once per
/// affected organization after the commit of an apply (the Tools command writes audit.default_repartitioned through it; the command side is a
/// structural test). Called through reflection so this file compiles today: red is the missing parameter, not a build error.
/// G4-2(b): the organizations with rows in the default are listed again INSIDE the locked transaction: an organization whose first default row
/// arrives after the pre-lock listing (planted from the first chain callback, i.e. after the listing and before the lock) has its chain verified.
/// G4-6 / OR-2 / OR-9 (Gate 4 round 2, orchestrator ruling): a DRY RUN is read-only: it takes no lock (it completes while another transaction
/// holds ROW EXCLUSIVE on audit.audit_event), runs no chain pre-verification (the chainIntact callback is not called: verification writes audit
/// rows) and still reports the months and counts. Per the ruling Run17RoundR2FixAuditRepartitionTests.FX17_20_..._WhenDryRun_... was rescoped to
/// apply (..._WhenApplied_...; disclosed existing-test edit, round 2).
/// Isolation: the park/restore of the default partition of Run17RoundR2AuditRepartitionTests (same collection, never parallel), own park name.
/// Months 2084-2086 are used by no other test's audit row.
/// </summary>
[Collection(Run17AuditRepartitionCollection.Name)]
public sealed class Run17Gate4TestsAuditRepartition(TestDatabase fx) : IAsyncLifetime
{
    private const string Park = "audit_event_default_r17g4park";

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private static string Hex(int n) => Convert.ToHexString(Guid.NewGuid().ToByteArray())[..n].ToLowerInvariant();

    private static DateTimeOffset Mid(int y, int m, int day = 15) => new(y, m, day, 12, 0, 0, TimeSpan.Zero);

    private static string Key(string month) => month.Replace('_', '-')[..7];

    // ------------------------------------------------------------------------------------------- isolation of the default partition (as Run17RoundR2AuditRepartitionTests)

    public async ValueTask InitializeAsync()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        Assert.True(await Sql.ScalarAsync<long>(super, "SELECT count(*) FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace WHERE s.nspname = 'audit' AND c.relname = @p", ("p", Park)) == 0,
            "a parked default from an earlier test is still there (a previous clean-up failed)");
        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, "SET LOCAL ROLE ww_owner");
        await Sql.ExecAsync(super, "ALTER TABLE audit.audit_event DETACH PARTITION audit.audit_event_default");
        await Sql.ExecAsync(super, $"ALTER TABLE audit.audit_event_default RENAME TO {Park}");
        await Sql.ExecAsync(super, "CREATE TABLE audit.audit_event_default PARTITION OF audit.audit_event DEFAULT");
        await Sql.ExecAsync(super, "SELECT audit.secure_partition('audit_event_default')");
        await tx.CommitAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
            var current = await DefaultPartitionAsync(super);
            if (current is not null)
            {
                await Sql.ExecAsync(super, $"ALTER TABLE audit.audit_event DETACH PARTITION audit.\"{current}\"");
                await Sql.ExecAsync(super, $"INSERT INTO audit.{Park} SELECT * FROM audit.\"{current}\"");
                await Sql.ExecAsync(super, $"DROP TABLE audit.\"{current}\"");
            }

            await Sql.ExecAsync(super, $"ALTER TABLE audit.{Park} RENAME TO audit_event_default");
            await Sql.ExecAsync(super, "ALTER TABLE audit.audit_event ATTACH PARTITION audit.audit_event_default DEFAULT");
            await tx.CommitAsync();
        }

        await using var check = await fx.OpenAsync(DbRole.Super);
        Assert.Equal("audit_event_default", await DefaultPartitionAsync(check));
    }

    private static async Task<string?> DefaultPartitionAsync(NpgsqlConnection conn)
    {
        var rows = await Sql.RowsAsync(conn, """
            SELECT c.relname FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid
            WHERE i.inhparent = 'audit.audit_event'::regclass AND pg_get_expr(c.relpartbound, c.oid) = 'DEFAULT'
            """);
        return rows.SingleOrDefault();
    }

    // ------------------------------------------------------------------------------------------- set-up

    private Task<Guid> OrgAsync(string key) => fx.CreateOrganizationAsync("r17g4" + key + Hex(6), "QA repartition G4 " + key);

    private async Task<(Guid Id, long Seq)> PlantAsync(Guid org, DateTimeOffset at)
    {
        var written = await fx.RunAsync(org, sp =>
            new AuditWriter(sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<IActorContext>(), new FixedClock(at))
                .WriteAsync(new AuditEntry("qa.repartition_probe", "qa_probe", Ids.New())));
        return (written.Id, written.Seq);
    }

    private async Task<bool> IntactAsync(Guid org) => (await fx.RunAsync(org, sp => sp.GetRequiredService<IAuditChain>().VerifyAsync())).Result == "intact";

    private async Task<string> WhereAsync(Guid id)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return (await Sql.RowsAsync(super, "SELECT tableoid::regclass::text FROM audit.audit_event WHERE id = @i", ("i", id))).Single();
    }

    /// <summary>RunAsync(db, apply, ct, chainIntact, recordMove) with the optional recordMove parameter; fails (red) when it does not exist.</summary>
    private static Task<AuditRepartitionResult> RunWithRecordMove(DatabaseOptions db, bool apply, Func<Guid, CancellationToken, Task<bool>>? chainIntact,
        Func<Guid, AuditRepartitionResult, CancellationToken, Task> recordMove)
    {
        var m = typeof(AuditDefaultRepartition).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(x => x.Name == nameof(AuditDefaultRepartition.RunAsync))
            .FirstOrDefault(x => x.GetParameters() is { Length: 5 } p && p[4].ParameterType == typeof(Func<Guid, AuditRepartitionResult, CancellationToken, Task>));
        Assert.True(m is not null,
            "AuditDefaultRepartition.RunAsync has a fifth parameter Func<Guid, AuditRepartitionResult, CancellationToken, Task>? recordMove (G4-2a)");
        Assert.True(m!.GetParameters()[4].IsOptional, "recordMove is optional, so existing callers compile");
        return (Task<AuditRepartitionResult>)m.Invoke(null, [db, apply, CancellationToken.None, chainIntact, recordMove])!;
    }

    // ------------------------------------------------------------------------------------------- G4-2 (a)

    // Expected red (1ed17eb5): RunAsync has no recordMove parameter.
    [Fact] // G4-2(a): an apply that moves the rows of two organizations calls recordMove once per affected organization, after the commit, with the applied result (months and rows)
    public async Task G4_2a_GivenTwoOrganizationsInDefault_WhenApplied_ThenRecordMoveCalledOncePerOrganization()
    {
        var a = await OrgAsync("ra");
        var b = await OrgAsync("rb");
        var rowA = await PlantAsync(a, Mid(2086, 1, 5));
        await PlantAsync(b, Mid(2086, 1, 20));
        var calls = new List<(Guid Org, AuditRepartitionResult Result, string RowWhere)>();

        var r = await RunWithRecordMove(fx.Db, true, (o, _) => IntactAsync(o), async (o, res, _) => calls.Add((o, res, await WhereAsync(rowA.Id))));

        Assert.True(r.Applied, $"the move is applied (refusal {r.RefusalCode})");
        Assert.Equal(new[] { a, b }.Order().ToArray(), calls.Select(x => x.Org).Order().ToArray());
        Assert.All(calls, x =>
        {
            Assert.True(x.Result.Applied);
            Assert.Equal(new[] { "2086-01" }, x.Result.Months.Select(Key).ToArray());
            Assert.Equal(2L, x.Result.DefaultRowsBefore);
            Assert.Equal("audit.audit_event_2086_01", x.RowWhere); // called after the commit: the row is already in its month
        });
    }

    // Expected red (1ed17eb5): RunAsync has no recordMove parameter.
    [Fact] // G4-2(a): a dry run never calls recordMove (nothing moved, nothing to record)
    public async Task G4_2a_GivenDryRun_WhenRecordMovePassed_ThenNotCalled()
    {
        var a = await OrgAsync("rd");
        await PlantAsync(a, Mid(2086, 2, 5));
        var calls = 0;

        var r = await RunWithRecordMove(fx.Db, false, (o, _) => IntactAsync(o), (_, _, _) => { calls++; return Task.CompletedTask; });

        Assert.False(r.Applied);
        Assert.Null(r.RefusalCode);
        Assert.Equal(0, calls);
    }

    // ------------------------------------------------------------------------------------------- G4-2 (b)

    // Expected red (1ed17eb5): the organizations are listed once, before the lock; the late organization's rows are moved but its chain is never
    // verified (the after-commit check walks the pre-lock list only).
    [Fact] // G4-2(b): an organization whose first default row arrives after the pre-lock listing (and before the lock) has its chain verified
    public async Task G4_2b_GivenOrganizationsFirstDefaultRowAfterPreLockListing_WhenApplied_ThenItsChainIsVerified()
    {
        var early = await OrgAsync("be");
        var late = await OrgAsync("bl");
        await PlantAsync(early, Mid(2085, 2, 5));
        var verified = new List<Guid>();
        Guid? lateRow = null;

        var r = await AuditDefaultRepartition.RunAsync(fx.Db, apply: true, default, async (o, _) =>
        {
            verified.Add(o);
            lateRow ??= (await PlantAsync(late, Mid(2085, 2, 20))).Id; // the first callback runs after the pre-lock listing and before the lock
            return await IntactAsync(o);
        });

        Assert.True(lateRow is not null, "premise: the late organization's row was planted from the chain callback");
        Assert.DoesNotContain(late, verified.Take(1)); // premise: the late organization was not in the pre-lock listing
        Assert.True(verified.Contains(late),
            $"the late organization's chain is verified (verified: {string.Join(", ", verified.Distinct())}; applied {r.Applied}, refusal {r.RefusalCode}, rows {r.DefaultRowsBefore})");
    }

    // ------------------------------------------------------------------------------------------- G4-6 / OR-2 / OR-9 (Gate 4 round 2: the dry run is read-only)

    // Expected red (aa95b7d5): the dry run takes LOCK TABLE audit.audit_event IN ACCESS EXCLUSIVE MODE first (R2F-1), which waits on the held
    // ROW EXCLUSIVE lock until the holder ends: not completed within 15 s. (Restored as first written in 69fbf5e7's round; OR-2 ruling.)
    [Fact] // G4-6 / OR-2: another connection holds ROW EXCLUSIVE on audit.audit_event; a dry run completes within 15 s without waiting and still reports the month and the count
    public async Task G4_6_GivenRowExclusiveLockHeld_WhenDryRun_ThenCompletesWithoutWaiting()
    {
        var org = await OrgAsync("dl");
        await PlantAsync(org, Mid(2084, 3, 10));

        await using var holder = await fx.OpenAsync(DbRole.Super);
        var holderTx = await holder.BeginTransactionAsync();
        Task<AuditRepartitionResult>? run = null;
        try
        {
            await Sql.ExecAsync(holder, "LOCK TABLE audit.audit_event IN ROW EXCLUSIVE MODE");
            run = Task.Run(() => AuditDefaultRepartition.RunAsync(fx.Db, apply: false));
            var completed = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(15))) == run;
            Assert.True(completed, "the dry run completes within 15 s while another transaction holds ROW EXCLUSIVE on audit.audit_event (it takes no lock)");
        }
        finally
        {
            await holderTx.RollbackAsync();
            await holderTx.DisposeAsync();
        }

        var r = await run!.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.False(r.Applied);
        Assert.Null(r.RefusalCode);
        Assert.Equal(new[] { "2084-03" }, r.Months.Select(Key).ToArray());
        Assert.Equal(1L, r.DefaultRowsBefore);
    }

    // Expected red (aa95b7d5): RunAsync verifies every organization with rows in the default BEFORE the dry run too (the verification writes an
    // audit row): the callback is called once.
    [Fact] // OR-9: a dry run given a chainIntact callback never calls it (chain verification writes audit rows; the dry run is read-only) and still reports the month and the count
    public async Task OR_9_GivenChainIntactCallback_WhenDryRun_ThenCallbackNeverCalledAndMonthsReported()
    {
        var org = await OrgAsync("dc");
        await PlantAsync(org, Mid(2084, 4, 10));
        var calls = new List<Guid>();

        var r = await AuditDefaultRepartition.RunAsync(fx.Db, apply: false, default, (o, _) =>
        {
            lock (calls) calls.Add(o);
            return Task.FromResult(true);
        });

        Assert.True(calls.Count == 0, $"the dry run calls no chain verification (called for: {string.Join(", ", calls)})");
        Assert.False(r.Applied);
        Assert.Null(r.RefusalCode);
        Assert.Equal(new[] { "2084-04" }, r.Months.Select(Key).ToArray());
        Assert.Equal(1L, r.DefaultRowsBefore);
    }
}

/// <summary>
/// Run 17 Gate 4 round 2 (QA red first; tests only, grounded at aa95b7d5): OR-1 (RS identity), BadgeService's per-address bucket. The bucket keyed
/// by organization and source address (BadgeAttemptLimiter.AddressKey, S17-10) blocks a whole NAT site after "lockout threshold" mis-scans spread
/// over several devices. RULING: the address bucket has its own threshold of 5 x the device threshold; the per-device key (organization, address,
/// device id) keeps the device threshold. Own API host (its own singleton limiter); client addresses from a test header (the S17-10 pattern).
/// </summary>
public sealed class Run17Gate4TestsBadge(TestDatabase fx)
{
    private const string ClientAddressHeader = "X-Test-Client-Address";

    private sealed class ClientAddressStartupFilter : Microsoft.AspNetCore.Hosting.IStartupFilter
    {
        public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) => app =>
        {
            Microsoft.AspNetCore.Builder.UseExtensions.Use(app, async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(ClientAddressHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    // Expected red (aa95b7d5): the address bucket blocks at the device threshold: the (threshold+1)-th mis-scan from the address, on a device
    // that has failed fewer times than the threshold, is 429 rate_limited.
    [Fact] // OR-1: one address, mis-scans spread over several devices (none reaching the device threshold): another device at that address is NOT limited before 5 x the device threshold; at 5 x it is limited; one device is still limited at its own threshold (control at another address: a second device there is not)
    public async Task OR_1_GivenMisScansSpreadOverDevicesAtOneAddress_WhenBelowFiveTimesDeviceThreshold_ThenOtherDeviceNotLimitedUntilFiveTimes()
    {
        _ = fx.Api;
        await using var host = fx.Api.WithWebHostBuilder(b => Microsoft.AspNetCore.TestHost.WebHostBuilderExtensions.ConfigureTestServices(b,
            s => s.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter, ClientAddressStartupFilter>()));
        var key = Guid.NewGuid().ToString("N")[..8];
        var org = await fx.SeedOrgAsync($"qa-r17g4bd-{key}", $"QA R17 G4 badge {key}");
        var threshold = (int)await fx.CountAsync(org.OrgId, "SELECT lockout_threshold::bigint FROM app.tenant_configuration");
        var addressThreshold = 5 * threshold;
        var nat = "203.0.113." + Random.Shared.Next(10, 250);
        var other = "198.51.100." + Random.Shared.Next(10, 250);

        async Task<(int Status, string? State)> CheckAsync(string address, string device)
        {
            var c = new ApiClient(host);
            c.Headers[ClientAddressHeader] = address;
            var res = await c.PostAsync("/api/v1/auth/badge/check", new { organization = org.Code, code = Wrenchwell.Modules.Identity.BadgeCodes.New(), deviceId = device });
            var text = await res.Content.ReadAsStringAsync();
            var body = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject;
            return ((int)res.StatusCode, (string?)body?["status"]);
        }

        // 5 x threshold - 1 mis-scans from the NAT address, spread so that no device reaches the device threshold
        var perDevice = Math.Max(1, threshold - 1);
        var spread = new List<int>();
        for (var i = 0; i < addressThreshold - 1; i++) spread.Add((await CheckAsync(nat, $"qa-nat-{key}-{i / perDevice}")).Status);
        Assert.True(spread.All(s => s == 401),
            $"below 5 x the device threshold ({addressThreshold}) no device at the address is limited (device threshold {threshold}): " + string.Join(",", spread));

        var fresh = await CheckAsync(nat, $"qa-nat-{key}-fresh");
        Assert.True(fresh.Status == 401, $"the {addressThreshold}th mis-scan, from a device that never failed, is still answered (not limited): {fresh.Status} {fresh.State}");

        var over = await CheckAsync(nat, $"qa-nat-{key}-over");
        Assert.True(over.Status == 429 && over.State == "rate_limited", $"at 5 x the device threshold the address is limited: {over.Status} {over.State}");

        // the per-device limit stays as it is: one device at another address is limited at its own threshold
        var one = new List<int>();
        for (var i = 0; i < threshold; i++) one.Add((await CheckAsync(other, $"qa-one-{key}")).Status);
        Assert.True(one.All(s => s == 401), "the device's mis-scans up to its threshold are answered: " + string.Join(",", one));
        var again = await CheckAsync(other, $"qa-one-{key}");
        Assert.True(again.Status == 429 && again.State == "rate_limited", $"the device is limited at the device threshold: {again.Status} {again.State}");
        var second = await CheckAsync(other, $"qa-two-{key}");
        Assert.True(second.Status == 401, $"another device at that address is not limited by the first device's failures: {second.Status} {second.State}");
    }
}

/// <summary>
/// Run 17 Gate 4 round 2 (QA tests only, grounded at aa95b7d5): OR-3 (RS audit), TeamService.AssignRoleWithWarningsAsync. team.role_granted's
/// warned_count must be computed from the FULL findings, before the privacy view (R2F-6) is chosen, so the audit value does not depend on the
/// actor; only the response is generic. World: R15c.WorldAsync (sites Main Plant and South, regulated_records on); Cy (training expired) and Dee
/// (no training) are members of two teams; the signing role is granted at South to team A by an editor WITHOUT qualifications.view at South and to
/// team B by an editor WITH it. NOTE: SigningGrantTrainingCheck answers at most one warning per person, so on aa95b7d5 the generic and the detailed
/// lists have the same length and this behavioural test is GREEN today (a regression guard); the red half is the structural test
/// Wrenchwell.Tests.Structural.Run17Gate4Tests.OR_3_... (warned_count does not read the privacy-gated list). Synthetic data only.
/// </summary>
public sealed class Run17Gate4TestsTeamGrant(TestDatabase fx)
{
    private static readonly string[] EditorPerms =
        ["teams.view", "teams.edit", "users.view", "users.administer", "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign"];

    /// <summary>A team editor (all sites, no qualifications.view) holding qualifications.view only at <paramref name="trainingSite"/>; their client.</summary>
    private async Task<ApiClient> EditorAsync(Run9.R9Calc.Ctx x, Guid trainingSite, string tag)
    {
        var role = await Run2.CustodyQa.CustomRoleAsync(x.AdminA, "R17G4 team ed " + tag + Run9.R9Calc.Hex(4), EditorPerms);
        var email = $"g4t.{Guid.NewGuid():N}"[..16] + $"@{x.O.Org.Code}.test";
        var user = await fx.CreateUserWithRoleAsync(x.Org, "Tess Editor " + Run9.R9Calc.Hex(4), email, role);
        var view = await Run2.CustodyQa.CustomRoleAsync(x.AdminA, "R17G4 qual view " + tag + Run9.R9Calc.Hex(4), "qualifications.view", "users.view");
        await Run9.R9Calc.OkAsync(await x.AdminA.PostAsync($"{Run16.R5Id.Users}/{user}/role-assignments",
            new { roleId = view, allSites = false, siteIds = new[] { trainingSite }, reason = "QA R17 G4: training view at one site" }), "qualifications.view at one site");
        return await Run9.R9Clk.SignInAsync(fx, x.O.Org.Code, email);
    }

    private async Task<long> WarnedCountAsync(Guid org, Guid team)
    {
        var payloads = await Run9.R9Calc.AuditPayloadsAsync(fx, org, Run16.R5Id.TeamRoleGranted, team);
        Assert.True(payloads.Count == 1, $"one team.role_granted row for the team: {payloads.Count}");
        var node = JsonNode.Parse(payloads[0])?["warned_count"];
        Assert.True(node is not null, $"team.role_granted carries warned_count: {payloads[0]}");
        return node!.GetValue<long>();
    }

    [Fact] // OR-3: an actor WITHOUT qualifications.view at South grants the signing role at South to a team whose two members have training warnings: the answer is generic (no code, no expiry) and team.role_granted's warned_count is the full count 2; the same grant by an actor WITH the right gives the same warned_count
    public async Task OR_3_GivenActorWithoutQualificationsView_WhenTeamRoleGranted_ThenGenericAnswerAndAuditWarnedCountIsFullCount()
    {
        var w = await Run15.R15c.WorldAsync(fx, "r17g4-or3");
        var type = await Run16.R5Id.TrainingTypeAsync(fx, w.X.Org);
        var cy = await Run16.R5Id.AttestedAsync(fx, w.X, "Cy");
        await Run16.R5Id.LapsedAsync(w.X, type, cy);
        var dee = await Run16.R5Id.AttestedAsync(fx, w.X, "Dee"); // no training at all: missing
        var signer = await Run9.R3Sig.RoleAsync(w.X);
        var teamA = await Run16.R5Id.TeamAsync(w.X.AdminA, w.X, "G4 blind");
        var teamB = await Run16.R5Id.TeamAsync(w.X.AdminA, w.X, "G4 sighted");
        foreach (var team in new[] { teamA, teamB })
        {
            await Run9.R9Calc.OkAsync(await Run16.R5Id.AddMemberAsync(w.X.AdminA, team, cy), "Cy joins (no roles yet)");
            await Run9.R9Calc.OkAsync(await Run16.R5Id.AddMemberAsync(w.X.AdminA, team, dee), "Dee joins (no roles yet)");
        }

        Run9.R9Clk.Now = Run9.R3Sig.Day16(9);
        var blind = await EditorAsync(w.X, w.X.Main, "b");
        var sighted = await EditorAsync(w.X, w.X.South, "s");

        var blindRes = await Run16.R5Id.GrantTeamRoleAsync(blind, teamA, signer, w.X.South);
        var blindRaw = await blindRes.Content.ReadAsStringAsync();
        Assert.True(blindRes.StatusCode == HttpStatusCode.OK, $"the editor without the right grants Signer at South: {(int)blindRes.StatusCode} {blindRaw}");
        Assert.DoesNotContain("ers_training", blindRaw, StringComparison.OrdinalIgnoreCase); // premise: the answer is the generic view
        Assert.DoesNotContain("2027-01-11", blindRaw, StringComparison.Ordinal);

        var sightedAnswer = await Run9.R9Calc.OkAsync(await Run16.R5Id.GrantTeamRoleAsync(sighted, teamB, signer, w.X.South), "the editor with the right grants Signer at South");
        Assert.NotNull(Run16.R5Id.WarningOf(sightedAnswer, cy)); // premise: the detailed view names Cy

        Assert.Equal(2L, await WarnedCountAsync(w.X.Org, teamA));
        Assert.Equal(2L, await WarnedCountAsync(w.X.Org, teamB));
    }
}

/// <summary>
/// Run 17 Gate 4 round 2 (QA red first; tests only, grounded at aa95b7d5): OR-8, OfflineDocumentMarkService.EnsureEditableAtSiteAsync. When the
/// document's asset has no site (R5Reads.SiteOfAssetAsync answers null: its location has no closure row to a root), the check falls back to the
/// all-sites documents.edit right instead of answering 404 for an existing document. Set-up (superuser, triggers off; the product never does
/// this): the asset is moved to a new location node with no closure rows. World: Rpt.Ctx (Run 6). Synthetic data only.
/// </summary>
public sealed class Run17Gate4TestsOfflineMark(TestDatabase fx)
{
    private static readonly string[] DocVerbs = ["documents.view", "documents.create", "documents.edit", "assets.view", "locations.view"];

    /// <summary>A new manual on the context's plain asset, which is then moved to a location node with no site; the document id.</summary>
    private async Task<Guid> NoSiteDocumentAsync(Run6.Rpt.Ctx c, string title)
    {
        var category = await fx.CategoryAsync(c.Org);
        var created = await R3.CreatedJsonAsync(await R5Records.PostDocumentAsync(c.Admin, c.X.PlainAsset, category, title + " " + Guid.NewGuid().ToString("N")[..6],
            "manual.pdf", "application/pdf", R5Records.Pdf(title)));
        var doc = Run5.Inv.Id(created);
        await fx.SuperExecWithoutTriggersAsync("""
            WITH a AS (SELECT org_id, location_id FROM app.asset WHERE id = @a),
            n AS (
              INSERT INTO app.location_node (org_id, id, name, node_type_id, parent_id, is_root, created_by, updated_by)
              SELECT l.org_id, uuidv7(), 'QA no-site node ' || @t, l.node_type_id, l.id, false, l.created_by, l.updated_by
              FROM app.location_node l JOIN a ON l.org_id = a.org_id AND l.id = a.location_id
              RETURNING org_id, id)
            UPDATE app.asset x SET location_id = n.id FROM n WHERE x.org_id = n.org_id AND x.id = @a
            """, ("a", c.X.PlainAsset), ("t", Guid.NewGuid().ToString("N")[..8]));
        Assert.Equal(0L, await fx.CountAsync(c.Org,
            "SELECT count(*) FROM app.location_closure lc JOIN app.asset a ON a.org_id = lc.org_id AND a.location_id = lc.descendant_id WHERE a.id = @a", ("a", c.X.PlainAsset)));
        return doc;
    }

    private Task<long> LiveMarksAsync(Guid org, Guid doc) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.offline_document_mark WHERE document_id = @d AND retired_at IS NULL", ("d", doc));

    private static Task<HttpResponseMessage> MarkAsync(ApiClient c, Guid doc) => c.PostAsync($"/api/v1/documents/{doc}/offline-mark", new { });

    // Expected red (aa95b7d5): a null site answers the unknown-id 404 whatever the caller holds.
    [Fact] // OR-8: the document's asset has no site; a user with documents.edit at ALL sites marks it: 200, one live mark (not a 404 for an existing document)
    public async Task OR_8_GivenAssetWithoutSite_WhenAllSitesEditorMarks_ThenMarked()
    {
        var c = await Run6.Rpt.CtxAsync(fx, "r17g4-or8a"); // own context: the set-up moves the context's plain asset off its site
        var all = await c.PermsAsync(fx, "r17g4or8all", [], DocVerbs);
        var doc = await NoSiteDocumentAsync(c, "No-site compressor manual R17G4");

        var res = await MarkAsync(all.Client, doc);

        Assert.True(res.StatusCode == HttpStatusCode.OK, $"documents.edit at all sites marks a document whose asset has no site: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await LiveMarksAsync(c.Org, doc));
    }

    [Fact] // OR-8 (green today and after): the document's asset has no site; a user with documents.edit only at Site A marks it: the refusal MarkAsync uses for no right at the site (S17-11: the unknown-id 404 body), no mark
    public async Task OR_8_GivenAssetWithoutSite_WhenOneSiteEditorMarks_ThenNoRightRefusalAndNothingWritten()
    {
        var c = await Run6.Rpt.CtxAsync(fx, "r17g4-or8b"); // own context: the set-up moves the context's plain asset off its site
        var one = await c.PermsAsync(fx, "r17g4or8one", [c.SiteA], DocVerbs);
        var doc = await NoSiteDocumentAsync(c, "No-site gearbox manual R17G4");

        var unknown = await Run5.Inv.NotFoundBodyAsync(await MarkAsync(one.Client, Guid.CreateVersion7()), "an unknown document");
        Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await MarkAsync(one.Client, doc), "the Site A editor marks the no-site manual"));
        Assert.Equal(0L, await LiveMarksAsync(c.Org, doc));
    }
}
