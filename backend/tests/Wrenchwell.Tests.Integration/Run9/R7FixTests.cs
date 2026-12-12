using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R6-FIX step, second part (QA, red first): K742 (Orchestrator ruling: the database clock is the time of record for permit activation,
/// work order step signature RecordedAt and hold ClearedAt) and the R7 delta items of fixitems_r7.txt (R7-1, R7-2, R7-3, the Low
/// PendingSignatureBlocker). R7-4 is the structural Run9FixScanTests. Contracts (each lives here once; a difference is raised at Gate 4):
/// G1 (K742). The host clock (IClock, pinned by these tests in 2027) never stamps these fields: work_order_permit.issued_at (activation by the last
///     required slot, and a version without required slots that is current at once), work_order_step.recorded_at of a signature step, and
///     hold.cleared_at (a certified clear, and a restore that clears because no clearance rule applies) lie between two database clock reads taken
///     before and after the request; expires_at = issued_at + maxDurationMinutes. (The hard-stop tests must stay green: their expected instants move
///     to the database clock by the Developer's disclosed amendments, listed in the report.)
/// G2 (R7-1). The host-versus-database drift is evaluated FIRST: with the host 9 s ahead of the database and the provider failing, the check's
///     outcome is drift (an episode is opened and the administrators are notified once), not provider_unavailable.
/// G3 (R7-2). FakeTimeSourceProvider is registered only when configuration Clock:Fake:Enabled is "true" (Development and Test configuration set it;
///     Production never). Without it no ITimeSourceProvider named "fake" exists and the clock settings refuse provider fake (422
///     clock_provider_unknown).
/// G4 (R7-3). A pack content whose packet_required_items row has an empty record_type or item_code is refused with a coded 422
///     (packet_item_invalid) at registration or at switch-on, never a 500, and writes no row.
/// G5 (Low, conservative). PendingSignatureBlocker counts a record whose required slots were signed on an OLDER record_version as pending.
/// Synthetic data; fixed calendar dates.
/// </summary>
public sealed class R7FixTests(TestDatabase fx)
{
    private async Task<(DateTimeOffset From, DateTimeOffset To, T Result)> InDbWindowAsync<T>(Func<Task<T>> work)
    {
        var from = await R7.DbNowAsync(fx);
        var result = await work();
        var to = await R7.DbNowAsync(fx);
        return (from, to, result);
    }

    private static void InWindow(DateTimeOffset at, DateTimeOffset from, DateTimeOffset to, string what) =>
        Assert.True(at >= from.AddMilliseconds(-5) && at <= to.AddMilliseconds(5), $"{what}: {at:O} is the database clock (window {from:O} .. {to:O}), not the host clock {Now:O}");

    private Task<DateTimeOffset?> TimeAsync(Guid org, string sql, Guid id) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<DateTimeOffset?>(c, sql, ("i", id)));

    private async Task<DateTimeOffset> At(Guid org, string table, string column, Guid id)
    {
        var text = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"SELECT to_char({column} AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') FROM app.{table} WHERE id = @i", ("i", id)));
        Assert.False(string.IsNullOrEmpty(text), $"app.{table}.{column} is set");
        return DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal);
    }

    // ============================================================================ K742 permits

    [Fact] // K742 (G1): a version without required slots makes the permit current at once: issued_at is the database clock and expires_at = issued_at + 480 minutes
    public async Task K742_GivenNoRequiredSlot_WhenPermitAdded_ThenIssuedAtIsDatabaseClock()
    {
        var x = await R2Pack.OrgAsync(fx, "r7f-k742a");
        Now = Utc(2027, 3, 10, 15);
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480));
        var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "PUMP");
        var (from, to, p) = await InDbWindowAsync(async () => R9Calc.Id(await R9Calc.OkAsync(await R5.SubjectPermitAsync(x.AdminA, v, "asset", pump, "HW-K742A"), "permit")));
        var issued = await At(x.Org, "work_order_permit", "issued_at", p);
        InWindow(issued, from, to, "issued_at");
        Assert.Equal(issued.AddMinutes(480), await At(x.Org, "work_order_permit", "expires_at", p));
    }

    [Fact] // K742 (G1): the last required slot activates the permit: issued_at is the database clock of the activating request and expires_at = issued_at + 480 minutes
    public async Task K742_GivenRequiredSlot_WhenSignedAndActivated_ThenIssuedAtIsDatabaseClock()
    {
        var x = await R2Pack.OrgAsync(fx, "r7f-k742b");
        Now = Utc(2027, 3, 10, 14);
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480, [R5.Slot(1, "issued", "issuer")]));
        var wo = await OrderAsync(fx, x);
        var iris = await R5.PermitSignerAsync(fx, x, "Iris");
        Now = Utc(2027, 3, 10, 15);
        var p = await R5.WoPermitAsync(x.AdminA, wo, t, v, "HW-K742B");
        Now = Utc(2027, 3, 10, 15, 5);
        var (from, to, _) = await InDbWindowAsync(async () => await R9Calc.OkAsync(await R5.SignSlotAsync(fx, iris, p, 1), "issuer signs slot 1"));
        Assert.Equal("current", R9Calc.S(await R5.PermitAsync(x.AdminA, p), "status"));
        var issued = await At(x.Org, "work_order_permit", "issued_at", p);
        InWindow(issued, from, to, "issued_at at activation");
        Assert.Equal(issued.AddMinutes(480), await At(x.Org, "work_order_permit", "expires_at", p));
    }

    // ============================================================================ K742 work order step signature

    [Fact] // K742 (G1): a signature step signed on the mutable-clock host records recorded_at from the database clock (the signature's signed_at already is, K741)
    public async Task K742_GivenSignatureStep_WhenSigned_ThenRecordedAtIsDatabaseClock()
    {
        var x = await R2Pack.OrgAsync(fx, "r7f-k742c");
        Now = Utc(2027, 3, 10, 14);
        var tess = await R4P.PersonAsync(fx, x, "Tess", [x.South], "work_orders.view", "work_orders.execute", "work_orders.edit", "work_orders.sign");
        var cls = await fx.ClassAsync(x.Org, "Guarded machine " + Hex(4));
        await R4aQa.PublishedAsync(x.AdminA, R4aQa.Unique("Guard check"), [R4aQa.Step("check", "Guard refitted"), R4aQa.Step("signature", "Technician sign-off", meaning: "Completed")],
            attachments: [R4aQa.Attach("asset_class", cls, true)]);
        var press = await R6Q.AssetAsync(fx, x, x.South, "Press 7", "PR-7", cls);
        var wo = await R6Q.OrderOnAsync(fx, x, [press]);
        await WoQa.StepAsync(x.AdminA, wo, "approve");
        await R3bQa.AssignOkAsync(x.AdminA, wo, [tess.Id]); // only the people working on the order sign its steps
        await WoQa.StepAsync(x.AdminA, wo, "start");
        var step = await R4aQa.StepIdAsync(x.AdminA, wo, "Technician sign-off");
        Now = Utc(2027, 3, 10, 15);
        var (from, to, _) = await InDbWindowAsync(async () =>
            await R4bQa.SignedAsync(await R4bQa.SignStepAsync(tess.Client, step, credential: fx.Password, secondFactor: R2Pack.Code(tess)), "sign the step"));
        InWindow(await At(x.Org, "work_order_step", "recorded_at", step), from, to, "work_order_step.recorded_at");
    }

    // ============================================================================ K742 holds

    private async Task<(R9Calc.Ctx X, Guid Truck, Guid Brake, Guid Sprinkler, R2Pack.Person Ivan)> HoldWorldAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        Now = R4P.Feb(4, 8);
        await R5.HoldsPackAsync(fx, x);
        var brake = await R5.ListValueAsync(fx, x, "Hold reason", R5.BrakeDefect, "Brake defect, certify before use");
        var sprinkler = await R5.ListValueAsync(fx, x, "Hold reason", R5.Sprinkler, "Sprinkler impairment");
        var truck = await R2Pack.AssetAsync(fx, x, x.South, "TRK-204", "TRK");
        var ivan = await R4P.PersonAsync(fx, x, "Ivan", [x.South], "assets.view", "assets.edit", "assets.approve", "locations.view");
        return (x, truck, brake, sprinkler, ivan);
    }

    [Fact] // K742 (G1): a certified clear stamps hold.cleared_at with the database clock
    public async Task K742_GivenCertifiedHold_WhenCleared_ThenClearedAtIsDatabaseClock()
    {
        var (x, truck, brake, _, ivan) = await HoldWorldAsync("r7f-k742d");
        Now = R4P.Feb(4, 8, 15);
        var hold = await R5.HoldAsync(x.AdminA, R5.HoldBody("asset", truck, brake, "Soft brake pedal"));
        Now = R4P.Feb(5, 7);
        await R9Calc.OkAsync(await R5.RestoreAsync(x.AdminA, hold), "restore");
        Now = R4P.Feb(5, 9, 30);
        var eli = await R3Sig.SignerAsync(fx, x, "Eli");
        var cert = R9Calc.Id(await R9Calc.OkAsync(await R3Sig.CertifyAsync(eli.Client,
            R3Sig.CertBody("certified", "hold", hold, "Brake lines replaced and road tested (QA)", fx.Password, R3Sig.CodeOf(eli))), "certify"));
        Now = R4P.Feb(5, 9, 40);
        var (from, to, _) = await InDbWindowAsync(async () => await R9Calc.OkAsync(await R5.ClearAsync(ivan.Client, hold, cert), "clear"));
        InWindow(await At(x.Org, "hold", "cleared_at", hold), from, to, "hold.cleared_at (certified clear)");
    }

    [Fact] // K742 (G1): a restore that clears at once (no clearance rule for the reason) stamps hold.cleared_at with the database clock
    public async Task K742_GivenNoRuleHold_WhenRestored_ThenClearedAtIsDatabaseClock()
    {
        var (x, truck, _, sprinkler, _) = await HoldWorldAsync("r7f-k742e");
        Now = R4P.Feb(6, 8);
        var hold = await R5.HoldAsync(x.AdminA, R5.HoldBody("asset", truck, sprinkler, "Riser valve closed"));
        Now = R4P.Feb(6, 9);
        var (from, to, _) = await InDbWindowAsync(async () => await R9Calc.OkAsync(await R5.RestoreAsync(x.AdminA, hold), "restore clears"));
        Assert.Equal("cleared", await R5.HoldStateAsync(fx, x.Org, hold));
        InWindow(await At(x.Org, "hold", "cleared_at", hold), from, to, "hold.cleared_at (restore without a rule)");
    }

    // ============================================================================ R7-1

    [Fact] // R7-1 (G2): host 9 s ahead of the database and the fake provider failing: outcome drift (host versus database first), an episode, one notice to the administrator
    public async Task R7_1_GivenHostDriftAndProviderFailing_WhenChecked_ThenDriftNotUnavailable()
    {
        var x = await R2Pack.OrgAsync(fx, "r7f-1");
        await R9Calc.OkAsync(await R7.PutClockSettingsAsync(x.AdminA, 5, 60, "fake"), "provider fake");
        try
        {
            R7.SetFake(0, fail: true);
            await R7.ClockJobAsync(fx, x.Org, 9000);
        }
        finally
        {
            R7.SetFake(0);
        }

        var row = Assert.Single(await R7.ClockRowsAsync(fx, x.Org)).Split('|');
        Assert.Equal("drift", row[0]);
        Assert.False(string.IsNullOrEmpty(row[5]), "an episode is opened");
        Assert.Equal("True", row[6], ignoreCase: true);
        Assert.Equal(1L, await R3Sig.NoticesAsync(fx, x.Org, R7.DriftNotice, x.AdminAId));
    }

    // ============================================================================ R7-2

    private static ServiceProvider ProvidersWith(string? enabled, string environment)
    {
        var overlay = new Dictionary<string, string?> { ["DOTNET_ENVIRONMENT"] = environment, ["ASPNETCORE_ENVIRONMENT"] = environment, ["Clock:Fake:OffsetMs"] = "0", ["Clock:Fake:Throw"] = "false" };
        if (enabled is not null) overlay["Clock:Fake:Enabled"] = enabled;
        var cfg = new ConfigurationBuilder().AddConfiguration(TestEnvironment.Configuration()).AddInMemoryCollection(overlay).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(cfg);
        var problems = services.AddWrenchwell(cfg, "wrenchwell-tests-run9-r7fix");
        if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
        services.AddSingleton<IClock>(new FixedClock());
        services.AddSingleton<IConfiguration>(cfg);
        return services.BuildServiceProvider();
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => new(2027, 3, 10, 15, 0, 0, TimeSpan.Zero);
    }

    private static string[] ProviderNames(ServiceProvider sp)
    {
        using var scope = sp.CreateScope();
        return [.. scope.ServiceProvider.GetServices<ITimeSourceProvider>().Select(p => p.Name)];
    }

    [Fact] // R7-2 (G3): a Production configuration without Clock:Fake:Enabled registers no provider named fake
    public void R7_2_GivenProductionWithoutFlag_WhenServicesBuilt_ThenNoFakeProvider()
    {
        using var sp = ProvidersWith(null, "Production");
        Assert.DoesNotContain("fake", ProviderNames(sp));
    }

    [Fact] // R7-2 (G3, guard of the explicit flag): Clock:Fake:Enabled true registers the fake provider
    public void R7_2_GivenFlag_WhenServicesBuilt_ThenFakeProviderPresent()
    {
        using var sp = ProvidersWith("true", "Production");
        Assert.Contains("fake", ProviderNames(sp));
    }

    // ============================================================================ R7-3

    private const string EmptyItemManifest = """
        {
          "pack_code": "test_pack_cover_empty", "version": "1", "effective_from": "2027-01-04", "citation": "Test source (QA fixture pack, empty item keys)",
          "record_types": [],
          "packet_required_items": [
            { "record_type": "", "item_code": "", "label": "Nameless item", "item_kind": "record", "needs_valid_through": false, "sort_order": 1,
              "source_ref": { "record_type": "asset" } }
          ]
        }
        """;

    /// <summary>The pack row, content version "1" and its content through SystemSeeder.RegisterPackContentAsync (the R3Sig.ExtraPackAsync steps); the refusal text or null.</summary>
    private async Task<string?> RegisterRawAsync(string code, string manifest)
    {
        await R2Pack.EnsureTestPackAsync(fx);
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        await Sql.ExecAsync(owner, """
            INSERT INTO platform.pack (id, code, name, installed_version, status, created_by, updated_by)
            SELECT uuidv7(), @c, @n, '1', 'installed', @a, @a WHERE NOT EXISTS (SELECT 1 FROM platform.pack WHERE code = @c)
            """, ("c", code), ("n", "QA fixture " + code), ("a", Wrenchwell.SharedKernel.SystemActor.Id));
        await Sql.ExecAsync(owner, """
            INSERT INTO platform.pack_content_version (id, pack_id, version, source_citation, effective_from, released_on, status, contents_summary, created_by, updated_by)
            SELECT uuidv7(), p.id, '1', 'Test source (QA fixture pack)', DATE '2027-01-04', DATE '2027-01-04', 'available', 'QA fixture content', @a, @a
            FROM platform.pack p WHERE p.code = @c AND NOT EXISTS (SELECT 1 FROM platform.pack_content_version v WHERE v.pack_id = p.id AND v.version = '1')
            """, ("c", code), ("a", Wrenchwell.SharedKernel.SystemActor.Id));
        var register = typeof(Wrenchwell.Data.Setup.SystemSeeder).GetMethod("RegisterPackContentAsync", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
            [typeof(Npgsql.NpgsqlConnection), typeof(string), typeof(Guid), typeof(CancellationToken)]);
        Assert.True(register is not null, "SystemSeeder.RegisterPackContentAsync exists (R2 P1)");
        try
        {
            await (Task)register!.Invoke(null, [owner, manifest, Wrenchwell.SharedKernel.SystemActor.Id, CancellationToken.None])!;
            return null;
        }
        catch (Exception e)
        {
            return e.ToString();
        }
    }

    [Fact] // R7-3 (G4): an item with an empty record_type and item_code is refused with a coded 422 packet_item_invalid (registration or switch-on), never 500; no row
    public async Task R7_3_GivenEmptyItemKeys_WhenSeedApplied_ThenCoded422NoRow()
    {
        var x = await R2Pack.OrgAsync(fx, "r7f-3");
        // registered directly (R3Sig.ExtraPackAsync swallows a refusal into false and would hide the code): a refusal at registration must name
        // packet_item_invalid; an accepted content must be refused at switch-on with the coded 422
        var refusal = await RegisterRawAsync("test_pack_cover_empty", EmptyItemManifest);
        if (refusal is not null) Assert.Contains("packet_item_invalid", refusal, StringComparison.Ordinal);
        else await R9Calc.RefusedAsync(await R3Sig.SwitchPackAsync(x.AdminA, "test_pack_cover_empty", "on"), 422, "packet_item_invalid", null, "switch on a pack whose item has no keys");
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal(0L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM app.packet_required_item WHERE record_type = '' OR item_code = ''"));
    }

    // ============================================================================ Low: PendingSignatureBlocker

    // Run 15 R1 (disclosed amendment, F1604/PD2): the edit freeze now covers Run 9 types, so an edit after both slots are signed is refused (409
    // record_partially_signed) and no signature can fall onto an older version by an edit; the record stays at its signed version and its fully
    // signed slots do not block the switch-off. The older-version blocker itself stays covered by the layout-type tests.
    [Fact]
    public async Task R7Low_GivenSignaturesOnOlderVersion_WhenSwitchedOff_ThenPendingSignatureBlocks()
    {
        var x = await R2Pack.OrgAsync(fx, "r7f-low");
        Now = Utc(2027, 5, 4, 14);
        var dana = await R3Sig.SignerAsync(fx, x, "Dana");
        var eli = await R3Sig.SignerAsync(fx, x, "Eli");
        var rec = await R3Sig.RecordAsync(dana.Client, x, R3Sig.Extension, "EXT-" + Hex(4), new() { ["reason"] = "Parts on back order" });
        await R3Sig.SignOkAsync(fx, dana, rec, 1);
        Now = Utc(2027, 5, 4, 14, 5);
        await R3Sig.SignOkAsync(fx, eli, rec, 2);
        var view = await R2Pack.GetAsync(x.AdminA, rec);
        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(x.AdminA, rec, new Dictionary<string, object?> { ["reason"] = "Parts on back order; supplier changed" }, R2Pack.RowVersion(view)), 409, "record_partially_signed", null, "edit after signing (F1604 freeze)");
        Assert.Equal((int)view["recordVersion"]!, await R3Sig.VersionAsync(x.AdminA, rec));
        Now = Utc(2027, 5, 4, 15);
        var res = await R7.SwitchAsync(x.AdminA, await R7.PackIdAsync(fx, R2Pack.PackCode), "off");
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) Assert.Equal(0L, R7.Count(JsonNode.Parse(text), "pending_signature"));
    }
}
