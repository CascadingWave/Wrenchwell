using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Setup;
using Wrenchwell.Hosting;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R3, FX16-3 (spec 4.3; RS-R16-3): the fixtures the Run 9 E2E specs read are created by the committed dev seed (seed-dev), idempotently,
/// in organization acme only. Written BEFORE the round exists (red first: the class DevSeedRun9Fixtures is absent). The test project does not
/// reference Wrenchwell.Tools, so the tool assembly is loaded from its build output (backend/src/Wrenchwell.Tools/bin/&lt;config&gt;/&lt;tfm&gt;,
/// the same configuration as this test project) and reached by reflection; the seed is run through the WHOLE seed-dev path
/// (Wrenchwell.Tools.DevSeed.RunAsync(IServiceProvider, string passwordFile, CancellationToken)), so the tests do not depend on the new class's
/// own signature, only on its name. Proven on a SCRATCH database (run name + "_r16seed_test", dropped at the end; never the run database or the
/// suite database), prepared exactly as db-reset.ps1 prepares a fresh one: bootstrap, migrate, audit partitions, system seed, the shipped pack
/// content (backend/src/Wrenchwell.Packs.Content, every family folder in ordinal order, as Tools migrate/load-packs does), then seed-dev with a
/// random password file under dev_scratch\qa (never printed). Synthetic data only.
/// Fixtures asserted (only what a Run 9 spec asserts or drives, re-read on disk 2026-12-04):
///   F1 asset "Press 4", in service (run9-r5.spec.ts:50-51, run9-r6.spec.ts:40-41, run9-r7.spec.ts:47-48);
///   F2 document "Press 4 manual" with revisions 1, 2 and 3 (run9-r4.spec.ts:14, 83-84);
///   F3 permit template "Hot work (dev seed R7)" whose newest version is published and requires field key location_detail labelled
///      "Work location" (run9-g4.spec.ts:83-97);
///   F4 test_pack switched on for acme with the record types the specs drive (run9-r2.spec.ts:13, 58; run9-r3.spec.ts:12-16; run9-r4.spec.ts:11-13);
///   F5 the Safety pack (code "safety") switched on for acme and a "Hot work" permit template stamped under it (permit_template.pack_id) with a
///      published version (run9-r7.spec.ts:14-15, 125-129);
///   F6 a pack switched on for acme whose packet_required_items name record type "asset" (open app.packet_required_item rows; run9-r7.spec.ts:12-13).
/// Not asserted here: which pack carries F6, the asset's location (the specs only read "Press 4" by name), the certification type and pack
/// flags (r3, r4 drive them through the UI; the E2E chain on a fresh database is the evidence, FX16-3-AC1).
/// </summary>
public sealed class Run16RoundR3DevSeedRun9Tests(TestDatabase fx, Run16RoundR3DevSeedScratch scratch) : IClassFixture<Run16RoundR3DevSeedScratch>
{
    private const string Press4 = "Press 4";
    private const string Manual = "Press 4 manual";
    private const string HotWork = "Hot work (dev seed R7)";
    private static readonly string[] TestPackTypes = ["test_pack_corrective_action", "test_pack_slotted_action", "test_pack_extension_request", "test_pack_safety_incident"];

    [Fact] // FX16-3-AC2 (red first: class absent): seed-dev run a second time creates nothing: one Press 4, one Press 4 manual with revisions 1-3, one Hot work (dev seed R7) with one published newest version requiring location_detail, one switch row per pack, zero new audit rows
    public async Task FX163_AC2_GivenSeededDatabase_WhenSeedDevRunsAgain_ThenEachRun9FixtureExistsOnceAndNoAuditRowIsWritten()
    {
        _ = fx.Db; // the assembly fixture resolved and validated the run/test names
        Run16RoundR3DevSeedScratch.RequireRun9FixturesClass();
        await scratch.EnsureSeededAsync();
        var acme = await scratch.OrgAsync("acme");

        await AssertRun9FixturesOnceAsync(acme, "after the first seed-dev");
        var switchesBefore = await SwitchRowsAsync(acme);
        var auditBefore = await AuditByActionAsync();

        await scratch.RunSeedDevAsync();

        await AssertRun9FixturesOnceAsync(acme, "after the second seed-dev");
        Assert.Equal(switchesBefore, await SwitchRowsAsync(acme)); // one switch row per pack, unchanged
        Assert.Equal(auditBefore, await AuditByActionAsync()); // zero new audit rows (listed per action, so a new row names its action)
    }

    [Fact] // FX16-3-AC3 (red first: class absent): birch (the second dev organization) gains no asset, document, permit template or pack switch, and holds none of the Run 9 fixtures; a birch read of "Press 4" (ww_app, RLS) finds 0 rows while acme finds 1 (control)
    public async Task FX163_AC3_GivenSecondDevOrganization_WhenRun9FixturesAreSeeded_ThenBirchIsUntouchedAndAcmeHoldsThem()
    {
        _ = fx.Db;
        Run16RoundR3DevSeedScratch.RequireRun9FixturesClass();
        await scratch.EnsureSeededAsync();
        var acme = await scratch.OrgAsync("acme");
        var birch = await scratch.OrgAsync("birch");

        var before = await BirchCountsAsync(birch);
        await scratch.RunSeedDevAsync();
        Assert.Equal(before, await BirchCountsAsync(birch)); // assets, documents, permit templates, pack switches: equal before and after

        await using (var su = await scratch.OpenSuperAsync())
        {
            Assert.Equal(0L, await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM app.asset WHERE org_id = @o AND name = @n", ("o", birch), ("n", Press4)));
            Assert.Equal(0L, await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM app.document WHERE org_id = @o AND title = @n", ("o", birch), ("n", Manual)));
            Assert.Equal(0L, await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM app.permit_template WHERE org_id = @o AND name LIKE 'Hot work%'", ("o", birch)));
            Assert.Equal(0L, await Sql.ScalarAsync<long>(su, """
                SELECT count(*) FROM app.pack_switch s JOIN platform.pack p ON p.id = s.pack_id WHERE s.org_id = @o AND p.code IN ('test_pack', 'safety')
                """, ("o", birch)));
            Assert.Equal(0L, await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM app.packet_required_item WHERE org_id = @o", ("o", birch)));
        }

        // a birch read through the application role (RLS, app.org_id = birch) finds no Press 4; control: the same read as acme finds it
        Assert.Equal(0L, await scratch.AsAppAsync(birch, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.asset WHERE name ILIKE '%Press 4%'")));
        Assert.Equal(1L, await scratch.AsAppAsync(acme, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.asset WHERE name = 'Press 4'")));
        await AssertRun9FixturesOnceAsync(acme, "negative control: acme holds the fixtures");
    }

    // ------------------------------------------------------------------------------------------- assertions

    private async Task AssertRun9FixturesOnceAsync(Guid acme, string when)
    {
        await using var su = await scratch.OpenSuperAsync();

        // F1 asset Press 4, in service
        Assert.Equal([$"{Press4}|in_service"], await Sql.RowsAsync(su, "SELECT name, status FROM app.asset WHERE org_id = @o AND name = @n AND retired_at IS NULL",
            ("o", acme), ("n", Press4)));

        // F2 document Press 4 manual, revisions 1 to 3
        var docs = await Sql.RowsAsync(su, "SELECT id::text FROM app.document WHERE org_id = @o AND title = @n", ("o", acme), ("n", Manual));
        var doc = Assert.Single(docs);
        Assert.Equal(["1", "2", "3"], await Sql.RowsAsync(su, "SELECT revision_no FROM app.document_revision WHERE org_id = @o AND document_id = @d ORDER BY revision_no",
            ("o", acme), ("d", Guid.Parse(doc))));

        // F3 Hot work (dev seed R7): one template, one published version, the newest version published and requiring location_detail "Work location"
        var templates = await Sql.RowsAsync(su, "SELECT id::text FROM app.permit_template WHERE org_id = @o AND name = @n", ("o", acme), ("n", HotWork));
        var template = Guid.Parse(Assert.Single(templates));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM app.permit_template_version WHERE org_id = @o AND permit_template_id = @t AND state = 'published'",
            ("o", acme), ("t", template)));
        Assert.Equal(["published|True"], await Sql.RowsAsync(su, """
            SELECT v.state, jsonb_path_exists(v.fields_schema, '$.** ? (@.key == "location_detail" && @.required == true && @.label == "Work location")')
            FROM app.permit_template_version v WHERE v.org_id = @o AND v.permit_template_id = @t ORDER BY v.version_no DESC LIMIT 1
            """, ("o", acme), ("t", template)));

        // F4 test_pack on for acme (one switch row) and the record types the specs drive registered
        Assert.Equal(["on|1"], await PackSwitchAsync(su, acme, "test_pack"));
        foreach (var type in TestPackTypes)
        {
            Assert.True(await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM rules.record_type WHERE code = @c", ("c", type)) >= 1, $"{when}: record type {type} registered");
        }

        // F5 the Safety pack on for acme (one switch row) and a Hot work template stamped under it with a published version
        Assert.Equal(["on|1"], await PackSwitchAsync(su, acme, "safety"));
        Assert.True(await Sql.ScalarAsync<long>(su, """
            SELECT count(*) FROM app.permit_template t JOIN platform.pack p ON p.id = t.pack_id
            WHERE t.org_id = @o AND p.code = 'safety' AND t.name LIKE 'Hot work%' AND t.retired_at IS NULL
              AND EXISTS (SELECT 1 FROM app.permit_template_version v WHERE v.org_id = t.org_id AND v.permit_template_id = t.id AND v.state = 'published')
            """, ("o", acme)) >= 1, $"{when}: a published Hot work permit template stamped under the pack safety");

        // F6 a pack switched on for acme whose packet_required_items name record type asset (open rows), with one switch row
        var packetPacks = await Sql.RowsAsync(su, """
            SELECT DISTINCT p.code FROM app.packet_required_item i JOIN platform.pack p ON p.id = i.pack_id
            WHERE i.org_id = @o AND i.record_type = 'asset' AND i.effective_to IS NULL ORDER BY p.code
            """, ("o", acme));
        Assert.True(packetPacks.Count >= 1, $"{when}: a pack switched on for acme lists a packet required item for record type asset");
        foreach (var code in packetPacks) Assert.Equal(["on|1"], await PackSwitchAsync(su, acme, code));
    }

    /// <summary>The newest switch row's state and the number of switch rows of the pack in the organization ("on|1" = switched on once).</summary>
    private static Task<List<string>> PackSwitchAsync(NpgsqlConnection su, Guid org, string packCode) =>
        Sql.RowsAsync(su, """
            SELECT (SELECT s2.state FROM app.pack_switch s2 WHERE s2.org_id = @o AND s2.pack_id = p.id ORDER BY s2.effective_from DESC, s2.id DESC LIMIT 1),
                   (SELECT count(*) FROM app.pack_switch s3 WHERE s3.org_id = @o AND s3.pack_id = p.id)
            FROM platform.pack p WHERE p.code = @c
            """, ("o", org), ("c", packCode));

    private async Task<List<string>> SwitchRowsAsync(Guid org)
    {
        await using var su = await scratch.OpenSuperAsync();
        return await Sql.RowsAsync(su, "SELECT p.code, count(*) FROM app.pack_switch s JOIN platform.pack p ON p.id = s.pack_id WHERE s.org_id = @o GROUP BY p.code ORDER BY p.code",
            ("o", org));
    }

    private async Task<List<string>> AuditByActionAsync()
    {
        await using var su = await scratch.OpenSuperAsync();
        return await Sql.RowsAsync(su, "SELECT action, count(*) FROM audit.audit_event GROUP BY action ORDER BY action");
    }

    private async Task<List<string>> BirchCountsAsync(Guid birch)
    {
        await using var su = await scratch.OpenSuperAsync();
        return await Sql.RowsAsync(su, """
            SELECT (SELECT count(*) FROM app.asset WHERE org_id = @o), (SELECT count(*) FROM app.document WHERE org_id = @o),
                   (SELECT count(*) FROM app.document_revision WHERE org_id = @o), (SELECT count(*) FROM app.permit_template WHERE org_id = @o),
                   (SELECT count(*) FROM app.permit_template_version WHERE org_id = @o), (SELECT count(*) FROM app.pack_switch WHERE org_id = @o)
            """, ("o", birch));
    }
}

/// <summary>
/// The scratch database of <see cref="Run16RoundR3DevSeedRun9Tests"/> (created on first use, dropped at the end) and the reflection seam to
/// Wrenchwell.Tools (loaded from its build output; the test project has no reference to the tool).
/// </summary>
public sealed class Run16RoundR3DevSeedScratch : IAsyncLifetime
{
    public const string Run9FixturesClass = "DevSeedRun9Fixtures";

    private static readonly Lazy<Assembly> Tools = new(LoadTools, LazyThreadSafetyMode.ExecutionAndPublication);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _created;
    private bool _seeded;
    private DatabaseOptions? _db;
    private IConfiguration? _config;
    private string? _passwordFile;

    private DatabaseOptions Db => _db ?? throw new InvalidOperationException("The scratch database was not created.");

    /// <summary>Fails the test when Wrenchwell.Tools has no type named DevSeedRun9Fixtures (FX16-3 red first).</summary>
    public static void RequireRun9FixturesClass()
    {
        if (ToolsTypes().All(t => t.Name != Run9FixturesClass))
            Assert.Fail($"{Run9FixturesClass} absent: Wrenchwell.Tools has no type named {Run9FixturesClass} (FX16-3: the Run 9 fixture step of seed-dev)");
    }

    /// <summary>Creates the scratch database (fresh, as db-reset.ps1 does) and runs seed-dev once.</summary>
    public async Task EnsureSeededAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (!_created) await CreateAsync();
            if (_seeded) return;
            await RunSeedDevCoreAsync();
            _seeded = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>One more seed-dev run (Wrenchwell.Tools.DevSeed.RunAsync, the whole command path) against the scratch database.</summary>
    public async Task RunSeedDevAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await RunSeedDevCoreAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Guid> OrgAsync(string code)
    {
        await using var su = await OpenSuperAsync();
        var rows = await Sql.RowsAsync(su, "SELECT id::text FROM platform.organization WHERE code = @c", ("c", code));
        return Guid.Parse(Assert.Single(rows));
    }

    public async Task<NpgsqlConnection> OpenSuperAsync()
    {
        var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(Db.SuperConnectionString(Db.RequireName(), "wrenchwell-tests-r16seed")) { Pooling = false }.ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    /// <summary>Runs work as ww_app on the scratch database in one rolled-back transaction with app.org_id set (RLS applies).</summary>
    public async Task<T> AsAppAsync<T>(Guid org, Func<NpgsqlConnection, Task<T>> work)
    {
        await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(Db.AppConnectionString("wrenchwell-tests-r16seed-app")) { Pooling = false }.ConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await Sql.ExecAsync(conn, "SELECT set_config('app.org_id', @o, true)", ("o", org.ToString()));
        var result = await work(conn);
        await tx.RollbackAsync();
        return result;
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_created && _db is not null)
        {
            NpgsqlConnection.ClearAllPools();
            await DropAsync(_db);
        }

        _gate.Dispose();
    }

    private async Task CreateAsync()
    {
        _ = TestEnvironment.Configuration(); // resolves and validates the run/test names and redirects the scratch folders
        var db = TestEnvironment.Configuration().GetSection(DatabaseOptions.Section).Get<DatabaseOptions>()!;
        var name = TestEnvironment.RunDatabaseName + "_r16seed" + TestEnvironment.TestSuffix;
        TestEnvironment.AssertDisposableTestDatabase(TestEnvironment.RunDatabaseName, name);
        db.Name = name;
        _db = db;
        _config = new ConfigurationBuilder().AddEnvironmentVariables("WW_")
            .AddInMemoryCollection(new Dictionary<string, string?> { [$"{DatabaseOptions.Section}:Name"] = name }).Build();

        // the dev users' password file and the seed's secrets folder (labels, badge, service account) under dev_scratch\qa; never printed
        var folder = Path.Combine(TestEnvironment.QaScratch, "r16-devseed");
        Directory.CreateDirectory(folder);
        _passwordFile = Path.Combine(folder, "dev-users.pw");
        await File.WriteAllTextAsync(_passwordFile, "Qa" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)) + "x!");

        await DropAsync(db);
        _created = true;
        await DatabaseSetup.BootstrapAsync(db, createDatabase: true);
        await DatabaseSetup.MigrateAsync(db);
        await DatabaseSetup.EnsureAuditPartitionsAsync(db, 3);
        await SystemSeeder.SeedAsync(db);
        await using var loaderServices = PackContentRegistration.PackLoaderServices(db);
        var loader = loaderServices.GetRequiredService<IPackContentLoader>();
        foreach (var family in Directory.GetDirectories(ShippedContentRoot()).Order(StringComparer.Ordinal))
        {
            var report = await loader.LoadFolderAsync(family);
            var refused = report.Files.Where(f => f.Outcome == PackFileOutcome.Refused).Select(f => $"{f.File} {f.Code}").ToList();
            Assert.True(refused.Count == 0, "shipped pack content refused on the scratch database: " + string.Join(", ", refused));
        }
    }

    private async Task RunSeedDevCoreAsync()
    {
        var devSeed = ToolsTypes().SingleOrDefault(t => t.FullName == "Wrenchwell.Tools.DevSeed")
            ?? throw new InvalidOperationException("Wrenchwell.Tools.DevSeed not found in the tool assembly.");
        var run = devSeed.GetMethod("RunAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceProvider), typeof(string), typeof(CancellationToken)])
            ?? throw new InvalidOperationException("Wrenchwell.Tools.DevSeed.RunAsync(IServiceProvider, string, CancellationToken) not found.");
        var services = new ServiceCollection();
        services.AddLogging();
        var problems = services.AddWrenchwell(_config!, "wrenchwell-tests-r16seed");
        if (problems.Count > 0) throw new InvalidOperationException("Missing settings for the scratch seed: " + string.Join(", ", problems));
        await using var sp = services.BuildServiceProvider();
        await (Task)run.Invoke(null, [sp, _passwordFile!, CancellationToken.None])!;
    }

    private static IReadOnlyList<Type> ToolsTypes()
    {
        try
        {
            return Tools.Value.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>().ToList();
        }
    }

    /// <summary>Wrenchwell.Tools.dll of the same configuration and target framework as this test project (built with the solution).</summary>
    private static Assembly LoadTools()
    {
        var loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Wrenchwell.Tools");
        if (loaded is not null) return loaded;
        var bin = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var path = Path.Combine(BackendRoot(), "src", "Wrenchwell.Tools", "bin", bin.Parent!.Name, bin.Name, "Wrenchwell.Tools.dll");
        if (!File.Exists(path)) throw new InvalidOperationException($"Wrenchwell.Tools.dll is not built at {path} (build backend\\Wrenchwell.sln first).");
        return Assembly.LoadFrom(path);
    }

    private static string BackendRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Wrenchwell.sln"))) return dir.FullName;
        }

        throw new InvalidOperationException("Could not find backend/Wrenchwell.sln above the test output directory.");
    }

    private static string ShippedContentRoot() => Path.Combine(BackendRoot(), "src", "Wrenchwell.Packs.Content");

    private static async Task DropAsync(DatabaseOptions db)
    {
        var name = db.RequireName();
        TestEnvironment.AssertDisposableTestDatabase(TestEnvironment.RunDatabaseName, name);
        await using var conn = new NpgsqlConnection(db.SuperConnectionString("postgres", "wrenchwell-tests-r16seed") + ";Pooling=false");
        await conn.OpenAsync();
        // name validated above (lower-case identifier characters, run name prefix, _test suffix)
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
