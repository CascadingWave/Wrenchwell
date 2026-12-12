using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Config;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run8;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 Gate 4 self-close code review, round 1 (CR1-1 to CR1-6), red first: one test per finding. CR1-1 a flag observer that raises a real
/// database error (division by zero, SQLSTATE 22012) never blocks or half-writes the flag change (the FX15-6 savepoint pattern; the throwing
/// observer is added to a host derived from the R9 clock host, only for the asset ids the test names). CR1-2 a restricted register document
/// type (REC-46) is never offered on the mobile offline-mark path. CR1-3 the adopt preview's changed detail reads non-string item fields as
/// null instead of throwing. CR1-4 a clear of a flag that is not set answers 409 unchanged before the note is judged. CR1-5 a reject of an
/// expired credential request records expired. CR1-6 a bulk clear reports each item cleared. Synthetic data only.
/// </summary>
public sealed class Run15G4CodeReviewR1Tests(TestDatabase fx)
{
    // ============================================================================ CR1-1 (AssetService.TellFlagObserversAsync)

    private static readonly ConcurrentDictionary<Guid, byte> Faulted = new();
    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _faultHost;

    /// <summary>A pack observer that hits a database error (SELECT 1/0, 22012) for the faulted assets; inert for every other asset.</summary>
    private sealed class FaultingObserver(AppDbContext db) : IAssetFlagObserver
    {
        public async Task OnFlagChangedAsync(Guid assetId, Guid siteId, string flagCode, bool set, Guid flagAssignmentId, CancellationToken ct = default)
        {
            if (!Faulted.ContainsKey(assetId)) return;
            await db.Database.ExecuteSqlRawAsync("SELECT 1/0", ct);
        }
    }

    private static WebApplicationFactory<Program> FaultHost(TestDatabase fx)
    {
        lock (HostGate)
        {
            var parent = Host(fx);
            return _faultHost ??= parent.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
                s.AddScoped<IAssetFlagObserver>(sp => new FaultingObserver(sp.GetRequiredService<AppDbContext>()))));
        }
    }

    [Fact] // CR1-1: an observer raising a Postgres error on a set and on a clear: both answer 200, the flag change stands (read from a new connection) and its audit row exists
    public async Task CR1_1_GivenObserverRaisesDatabaseError_WhenFlagSetAndCleared_ThenChangeCommitsWithAudit()
    {
        var w = await R15e.WorldAsync(fx, "cr1-1");
        var fp = await R15e.AssetAsync(fx, w, "Filler pump", "FP-71");
        Faulted[fp.Id] = 0;
        try
        {
            var client = w.Priya.Clone(FaultHost(fx));
            var set = await R15e.SetFlagAsync(client, fp.Id, R15e.FlagContact);
            var setText = await set.Content.ReadAsStringAsync();
            Assert.DoesNotContain("25P02", setText, StringComparison.Ordinal);
            Assert.True(set.StatusCode == HttpStatusCode.OK, $"the flag set succeeds although an observer failed: {(int)set.StatusCode} {setText}");
            Assert.Equal(1L, await R15e.LiveAsync(fx, w, fp.Id, R15e.FlagContact));
            Assert.Equal(1L, await R15e.AuditAsync(fx, w.Org, R15e.FlagSet, fp.Id));

            var clear = await R15e.ClearFlagAsync(client, fp.Id, R15e.FlagContact);
            var clearText = await clear.Content.ReadAsStringAsync();
            Assert.True(clear.StatusCode == HttpStatusCode.OK, $"the flag clear succeeds although an observer failed: {(int)clear.StatusCode} {clearText}");
            Assert.Equal(0L, await R15e.LiveAsync(fx, w, fp.Id, R15e.FlagContact));
            Assert.Equal(1L, await R15e.AuditAsync(fx, w.Org, R15e.FlagCleared, fp.Id));
        }
        finally
        {
            Faulted.TryRemove(fp.Id, out _);
        }
    }

    // ============================================================================ CR1-2 (mobile offline marks, REC-46)

    private static async Task<Guid> TypeValueAsync(TestDatabase fx, WoQa.Ctx x, string code, string label)
    {
        var have = await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id WHERE l.name_normalized = @n AND v.code = @c
            """, ("n", "controlled document type"), ("c", code));
        if (have == 0)
        {
            var lists = R9Calc.Items(JsonNode.Parse(await (await x.Admin.GetAsync(R5.ApiV1 + "/config/lists")).Content.ReadAsStringAsync()));
            var list = lists.Single(l => string.Equals((string?)l["name"], "Controlled document type", StringComparison.OrdinalIgnoreCase));
            await R9Calc.OkAsync(await x.Admin.PostAsync($"{R5.ApiV1}/config/lists/{(string)list["id"]!}/values", new { code, label, sortOrder = (int?)null, note = "QA value (CR1-2)" }), $"add {code}");
        }

        return await fx.ListValueAsync(x.Org, "Controlled document type", code);
    }

    private static async Task<Guid> MarkedRegisterDocumentAsync(TestDatabase fx, WoQa.Ctx x, string code, string label, string title)
    {
        var type = await TypeValueAsync(fx, x, code, label);
        var registered = await R9Calc.OkAsync(await R5.RegisterAsync(x.Admin, R5.RegisterForm(title, type, null, x.O.Admin2Id, 12, "2028-01-31")), $"register {title}");
        var doc = R9Calc.G(registered, "documentId")!.Value;
        await R9Calc.OkAsync(await x.Admin.PostAsync($"/api/v1/documents/{doc}/offline-mark", new { }), $"offline-mark {title}");
        return doc;
    }

    [Fact] // CR1-2: regulated_records on; a technician (work_orders.view, no protected role) never sees the offline-marked validation package in the offline-marked list or the manifest; the user guide (control) is offered
    public async Task CR1_2_GivenRestrictedRegisterDocumentMarked_WhenTechnicianSyncs_ThenNeverOffered()
    {
        var x = await WoQa.SetupAsync(fx, "r15-cr1-2");
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "cr12tec", WoQa.Roles("TEC"));
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        var rr = await R15.RrLoadedAsync(fx);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.Admin, rr, "on", null, "Validation pilot (CR1-2)", R12Pack.Confirmation(R15.RrNotice, 1)), "regulated_records on");
        var package = await MarkedRegisterDocumentAsync(fx, x, "validation_package", "Validation package", "Validation package CR1-2 " + Guid.NewGuid().ToString("N")[..6]);
        var guide = await MarkedRegisterDocumentAsync(fx, x, "user_guide", "User guide", "User guide CR1-2 " + Guid.NewGuid().ToString("N")[..6]);

        var listed = await (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/documents/offline-marked")).Content.ReadAsStringAsync();
        Assert.Contains(guide.ToString(), listed, StringComparison.OrdinalIgnoreCase); // control: the detector sees an unrestricted mark
        Assert.DoesNotContain(package.ToString(), listed, StringComparison.OrdinalIgnoreCase);
        var manifest = await (await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/manifest")).Content.ReadAsStringAsync();
        Assert.Contains(guide.ToString(), manifest, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(package.ToString(), manifest, StringComparison.OrdinalIgnoreCase);
        // the administrator (a protected role) still sees both marks
        var admin = await (await x.Admin.GetAsync("/api/v1/documents/offline-marked")).Content.ReadAsStringAsync();
        Assert.Contains(package.ToString(), admin, StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ CR1-3 (PackContentAdoptService.ChangedDetail)

    [Fact] // CR1-3 (pure): an item whose citation is an object, effective_from a number and another item's code a number: the changed detail answers (non-strings read as null), never throws
    public void CR1_3_GivenNonStringItemFields_WhenChangedDetail_ThenNullsNotThrow()
    {
        var a = JsonNode.Parse("""
            {"effectiveFrom":"2027-01-01","notices":[{"code":"n1","text":"old","citation":{"title":"21 CFR 117"},"effective_from":20270101},{"code":7,"text":"x"}]}
            """)!.AsObject();
        var b = JsonNode.Parse("""
            {"effectiveFrom":"2027-02-01","notices":[{"code":"n1","text":"new","citation":{"title":"21 CFR 117.35"},"effective_from":20270201},{"code":7,"text":"y"}]}
            """)!.AsObject();
        var list = PackContentAdoptService.ChangedDetail(a, b, "notices");
        var one = Assert.Single(list);
        Assert.Equal("n1", one.Code);
        Assert.Null(one.OldCitation);
        Assert.Null(one.NewCitation);
        Assert.Equal("2027-01-01", one.OldEffectiveFrom); // a non-string item date falls back to the file's
        Assert.Equal("2027-02-01", one.NewEffectiveFrom);
    }

    // ============================================================================ CR1-4 (ClearPackFlagAsync order) and CR1-6 (bulk clear outcome)

    [Fact] // CR1-4: a clear of a reason_required flag that is not set, with no note: 409 unchanged (not 422 flag_reason_required); a bulk clear with a 600-character reason over assets without the flag reports unchanged
    public async Task CR1_4_GivenFlagNotSet_WhenClearedWithoutValidNote_ThenUnchanged()
    {
        var w = await R15e.WorldAsync(fx, "cr1-4");
        var fp = await R15e.AssetAsync(fx, w, "Hopper", "FP-74");
        var body = await R9Calc.RefusedAsync(await R15e.ClearFlagAsync(w.Priya, fp.Id, R15e.FlagArea, null), 409, null, null, "a clear of a flag that is not set, no note");
        Assert.Contains("unchanged", body, StringComparison.Ordinal);
        Assert.DoesNotContain(R15e.FlagReasonRequired, body, StringComparison.Ordinal);

        var bulk = new Dictionary<string, object?> { ["flagCode"] = R15e.FlagArea, ["set"] = false, ["reason"] = new string('r', 600), ["assetIds"] = new[] { fp.Id } };
        var answer = await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, $"{R15e.AssetsApi}/pack-flags/bulk", bulk), "bulk clear over an unflagged asset");
        Assert.Equal("unchanged", R9Calc.S(R9Calc.Items(answer["items"]).Single(), "outcome"));
        Assert.Equal(0L, await R15e.AuditAsync(fx, w.Org, R15e.FlagCleared, fp.Id));
    }

    [Fact] // CR1-6: a bulk clear of a set flag reports the item cleared (not set); counts.set still counts the change ("{set} changed")
    public async Task CR1_6_GivenFlagSet_WhenBulkCleared_ThenOutcomeCleared()
    {
        var w = await R15e.WorldAsync(fx, "cr1-6");
        var fp = await R15e.AssetAsync(fx, w, "Filler pump", "FP-76");
        await R15e.FlagOkAsync(w.Priya, fp.Id, R15e.FlagContact);
        var bulk = new Dictionary<string, object?> { ["flagCode"] = R15e.FlagContact, ["set"] = false, ["reason"] = "Line moved off the product path", ["assetIds"] = new[] { fp.Id } };
        var answer = await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, $"{R15e.AssetsApi}/pack-flags/bulk", bulk), "bulk clear");
        Assert.Equal("cleared", R9Calc.S(R9Calc.Items(answer["items"]).Single(), "outcome"));
        Assert.Equal("1", R9Calc.S(answer["counts"], "set"));
        Assert.Equal(0L, await R15e.LiveAsync(fx, w, fp.Id, R15e.FlagContact));
    }

    // ============================================================================ CR1-5 (credential request reject after expiry)

    [Fact] // CR1-5: a pending request past its expiry, rejected by the second administrator: 409 request_expired, the row reads expired (no decider), no rejected audit row
    public async Task CR1_5_GivenExpiredRequest_WhenRejected_ThenExpiredNotRejected()
    {
        var w = await R15b.Part11Async(fx, "r15-cr1-5");
        Now = R3Sig.Day16(9);
        var id = R9Calc.Id(await R15b.RequestOkAsync(w.X.AdminA, w.Marcus.Id, R15b.SecondFactorReset));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.credential_reset_request SET requested_at = '2026-01-01T00:00:00Z', expires_at = '2026-01-04T00:00:00Z' WHERE id = @i", ("i", id));
        await R9Calc.RefusedAsync(await R15b.RejectReqAsync(w.X.AdminB, id), 409, R15b.Expired, null, "reject after expiry");
        var row = await R15b.ReqRowAsync(fx, w.X.Org, id);
        Assert.Equal("expired", R9Calc.S(row, "status"));
        Assert.Equal(0L, await R15b.ReqAuditAsync(fx, w.X.Org, R15b.ReqRejected, id));
    }
}
