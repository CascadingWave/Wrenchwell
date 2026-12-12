using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 Gate 4 self-close code review, round 2 (CR2-1 to CR2-6), red first: one test per finding except CR2-2 (reviewed reason: with no
/// ambient transaction the flag observers are unreachable, because every caller runs inside the request's tenant scope, which is a transaction,
/// and a query outside a tenant scope fails closed before the observers run; the rethrow is defensive and stated in the code). CR2-1 a failed
/// flag observer's edit of an already-tracked entity is undone in the change tracker too. CR2-3 the caller may retire their own offline mark of
/// a document that became restricted. CR2-4 a reject whose request expires while it waits for the row lock records expired (and audits it).
/// CR2-5 a malformed content text carries no signing statement. CR2-6 the calibration profile reads non-string values as null. Synthetic data only.
/// </summary>
public sealed class Run15G4CodeReviewR2Tests(TestDatabase fx)
{
    // ============================================================================ CR2-1 (AssetService.TellFlagObserversAsync, change tracker)

    private const string ObserverName = "Observer edit (CR2-1)";
    private static readonly ConcurrentDictionary<Guid, byte> Editing = new();
    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _editHost;

    /// <summary>A pack observer that renames the already-tracked asset, saves, then throws, for the assets the test names; inert for every other asset.</summary>
    private sealed class EditingObserver(AppDbContext db) : IAssetFlagObserver
    {
        public async Task OnFlagChangedAsync(Guid assetId, Guid siteId, string flagCode, bool set, Guid flagAssignmentId, CancellationToken ct = default)
        {
            if (!Editing.ContainsKey(assetId)) return;
            var tracked = db.ChangeTracker.Entries<Asset>().Single(e => e.Entity.Id == assetId).Entity;
            tracked.Name = ObserverName;
            await db.SaveChangesAsync(ct);
            throw new InvalidOperationException("observer failure after its save (CR2-1)");
        }
    }

    private static WebApplicationFactory<Program> EditHost(TestDatabase fx)
    {
        lock (HostGate)
        {
            var parent = Host(fx);
            return _editHost ??= parent.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
                s.AddScoped<IAssetFlagObserver>(sp => new EditingObserver(sp.GetRequiredService<AppDbContext>()))));
        }
    }

    [Fact] // CR2-1: an observer edits the tracked asset, saves, throws: the set answers 200 with the asset's own name, the flag stands with its audit row, no asset.updated row, and a follow-up read shows the name unchanged
    public async Task CR2_1_GivenObserverEditsTrackedAssetThenThrows_WhenFlagSet_ThenTrackerAndDatabaseShowFlagChangeOnly()
    {
        var w = await R15e.WorldAsync(fx, "cr2-1");
        var fp = await R15e.AssetAsync(fx, w, "Filler pump", "FP-81");
        Editing[fp.Id] = 0;
        try
        {
            var client = w.Priya.Clone(EditHost(fx));
            var set = await R15e.SetFlagAsync(client, fp.Id, R15e.FlagContact);
            var setText = await set.Content.ReadAsStringAsync();
            Assert.True(set.StatusCode == HttpStatusCode.OK, $"the flag set succeeds although an observer failed: {(int)set.StatusCode} {setText}");
            Assert.Equal("Filler pump", R9Calc.S(JsonNode.Parse(setText), "name"));
            Assert.DoesNotContain(ObserverName, setText, StringComparison.Ordinal);
            Assert.Equal(1L, await R15e.LiveAsync(fx, w, fp.Id, R15e.FlagContact));
            Assert.Equal(1L, await R15e.AuditAsync(fx, w.Org, R15e.FlagSet, fp.Id));
            Assert.Equal(0L, await R15e.AuditAsync(fx, w.Org, "asset.updated", fp.Id));

            var read = await (await w.Priya.GetAsync($"{R15e.AssetsApi}/{fp.Id}")).Content.ReadAsStringAsync();
            Assert.Equal("Filler pump", R9Calc.S(JsonNode.Parse(read), "name"));
            Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset WHERE id = @i AND name = @n", ("i", fp.Id), ("n", ObserverName)));
        }
        finally
        {
            Editing.TryRemove(fp.Id, out _);
        }
    }

    // ============================================================================ CR2-3 (OfflineDocumentMarkService.UnmarkAsync)

    private static readonly string[] DocVerbs = ["documents.view", "documents.create", "documents.edit", "assets.view", "locations.view"];

    private static Task<long> LiveMarksAsync(TestDatabase fx, Guid org, Guid doc) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.offline_document_mark WHERE document_id = @d AND retired_at IS NULL", ("d", doc));

    [Fact] // CR2-3: Rosalind (documents.edit, no protected role) marks a validation package and the administrator marks another while regulated_records is off; once on, Rosalind retires her own mark (200, retired by her); marking it again and retiring the administrator's mark are the unknown-id 404 (that mark stays live)
    public async Task CR2_3_GivenOwnMarkOfNowRestrictedDocument_WhenRetired_ThenRetiredAndOthersStill404()
    {
        var w = await R15c.WorldAsync(fx, "r15-cr2-3", rrOn: false);
        var rosa = await R4P.PersonAsync(fx, w.X, "Rosalind", [w.X.South], DocVerbs);
        var type = await R5.ListValueAsync(fx, w.X, "Controlled document type", "validation_package", "Validation package");
        async Task<Guid> RegisterAsync(string title) =>
            R9Calc.G(await R9Calc.OkAsync(await R5.RegisterAsync(w.X.AdminA, R5.RegisterForm(title, type, null, w.X.AdminAId, 12, "2028-01-31")), $"register {title}"), "documentId")!.Value;
        var own = await RegisterAsync("Validation package CR2-3 own " + Guid.NewGuid().ToString("N")[..6]);
        var theirs = await RegisterAsync("Validation package CR2-3 admin " + Guid.NewGuid().ToString("N")[..6]);
        await R9Calc.OkAsync(await rosa.Client.PostAsync($"/api/v1/documents/{own}/offline-mark", new { }), "Rosalind marks (pack off)");
        await R9Calc.OkAsync(await w.X.AdminA.PostAsync($"/api/v1/documents/{theirs}/offline-mark", new { }), "the administrator marks (pack off)");

        await R15.RrOnAsync(fx, w.X);
        Assert.Equal(HttpStatusCode.NotFound, (await rosa.Client.PostAsync($"/api/v1/documents/{own}/offline-mark", new { })).StatusCode); // control: restricted for her now
        Assert.Equal(HttpStatusCode.NotFound, (await rosa.Client.PostAsync($"/api/v1/documents/{theirs}/offline-mark/retire", new { })).StatusCode);
        Assert.Equal(1L, await LiveMarksAsync(fx, w.X.Org, theirs));

        var retire = await rosa.Client.PostAsync($"/api/v1/documents/{own}/offline-mark/retire", new { });
        Assert.True(retire.StatusCode == HttpStatusCode.OK, $"her own mark retires: {(int)retire.StatusCode} {await retire.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await LiveMarksAsync(fx, w.X.Org, own));
        Assert.Equal(1L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.offline_document_mark WHERE document_id = @d AND retired_by = @u", ("d", own), ("u", rosa.Id)));
    }

    // ============================================================================ CR2-4 (Run15R2Identity.RejectAsync, expiry after the lock)

    [Fact] // CR2-4: the request expires while the reject waits for the row lock (held by the test): 409 request_expired, the row reads expired (no decider), one expired audit row, no rejected row
    public async Task CR2_4_GivenRequestExpiresWhileRejectWaitsForLock_WhenRejected_ThenExpiredAndAudited()
    {
        var w = await R15b.Part11Async(fx, "r15-cr2-4");
        Now = R3Sig.Day16(9);
        var id = R9Calc.Id(await R15b.RequestOkAsync(w.X.AdminA, w.Marcus.Id, R15b.SecondFactorReset));
        await R15b.RejectReqAsync(w.X.AdminB, Guid.CreateVersion7()); // warm the reject path, so the first check below runs well inside the expiry window

        await using var holder = await fx.OpenAsync(DbRole.Super);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.credential_reset_request SET expires_at = clock_timestamp() + interval '6 seconds' WHERE id = @i", ("i", id));
        await Sql.ExecAsync(holder, "BEGIN");
        await Sql.ExecAsync(holder, "SELECT 1 FROM app.credential_reset_request WHERE id = @i FOR UPDATE", ("i", id));
        var reject = R15b.RejectReqAsync(w.X.AdminB, id);
        try
        {
            await using var probe = await fx.OpenAsync(DbRole.Super);
            var waiting = false;
            for (var i = 0; i < 100 && !waiting && !reject.IsCompleted; i++)
            {
                waiting = await Sql.ScalarAsync<long>(probe, """
                    SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND query ILIKE '%credential_reset_request%FOR UPDATE%'
                    """) > 0;
                if (!waiting) await Task.Delay(50);
            }

            Assert.True(waiting, "the reject waits for the row lock");
            Assert.True(await Sql.ScalarAsync<bool>(probe, "SELECT expires_at > clock_timestamp() FROM app.credential_reset_request WHERE id = @i", ("i", id)),
                "the reject passed its first expiry check before the request expired (the post-lock check is the one exercised)");
            for (var i = 0; i < 200 && await Sql.ScalarAsync<bool>(probe, "SELECT expires_at > clock_timestamp() FROM app.credential_reset_request WHERE id = @i", ("i", id)); i++)
                await Task.Delay(50);
        }
        finally
        {
            await Sql.ExecAsync(holder, "ROLLBACK");
        }

        await R9Calc.RefusedAsync(await reject, 409, R15b.Expired, null, "reject after the request expired under the lock");
        var row = await R15b.ReqRowAsync(fx, w.X.Org, id);
        Assert.Equal("expired", R9Calc.S(row, "status"));
        Assert.Equal(1L, await R15b.ReqAuditAsync(fx, w.X.Org, CredentialRequestEvents.Expired, id));
        Assert.Equal(0L, await R15b.ReqAuditAsync(fx, w.X.Org, R15b.ReqRejected, id));
    }

    // ============================================================================ CR2-5 (SignatureSnapshots, malformed content)

    [Fact] // CR2-5 (pure): a malformed or empty content text carries no signing statement (null, never a JsonException); a well-formed one still answers its array (control)
    public void CR2_5_GivenMalformedContent_WhenSigningStatementsRead_ThenNull()
    {
        Assert.Null(SignatureSnapshots.SigningStatementsOf("{\"signing_statements\": [ {\"code\": \"default\""));
        Assert.Null(SignatureSnapshots.SigningStatementsOf(""));
        var ok = SignatureSnapshots.SigningStatementsOf("""{"signing_statements":[{"code":"default","text_status":"placeholder"}]}""");
        Assert.Equal(System.Text.Json.JsonValueKind.Array, ok?.ValueKind);
        Assert.Equal(1, ok!.Value.GetArrayLength());
    }

    // ============================================================================ CR2-6 (CalibrationProfileReads.Profile, safe string reads)

    [Fact] // CR2-6 (pure): a profile whose code is a number, parameter set an object, environment setting an array, notice type an object and a kind a number reads nulls (never throws); string values still read (control)
    public void CR2_6_GivenNonStringProfileValues_WhenRead_ThenNullsNotThrow()
    {
        var bad = new CalibrationProfileReads.Profile(Guid.NewGuid(), "qa", "1.0.0", JsonNode.Parse("""
            {"code":5,"tolerance_parameter_set":{},"environment_required_setting":[1],"kinds":["gauge",3],"out_of_tolerance":{"notice_type":{},"set_out_of_service":true},"required_fields":{"gauge":["as_found",7]}}
            """)!.AsObject());
        Assert.Equal(string.Empty, bad.Code);
        Assert.Null(bad.ParameterSetCode);
        Assert.Null(bad.EnvironmentSetting);
        Assert.Null(bad.NoticeType);
        Assert.True(bad.SetOutOfService);
        Assert.Equal(["gauge"], bad.Kinds);
        Assert.Equal(["as_found"], bad.RequiredFields("gauge"));

        var good = new CalibrationProfileReads.Profile(Guid.NewGuid(), "qa", "1.0.0", JsonNode.Parse("""
            {"code":"cal","tolerance_parameter_set":"tol","environment_required_setting":"env","out_of_tolerance":{"notice_type":"oot"}}
            """)!.AsObject());
        Assert.Equal("cal", good.Code);
        Assert.Equal("tol", good.ParameterSetCode);
        Assert.Equal("env", good.EnvironmentSetting);
        Assert.Equal("oot", good.NoticeType);
    }
}
