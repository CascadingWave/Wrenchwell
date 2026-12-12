using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1b QA helpers (pack loader and manifest, signed import, notices and switch confirmation, rule families; SAF-12 to SAF-15; Addendum S1
/// to S4, S33; forks F523, F546, F552), written red first. Synthetic data only; dates are the entries' fixed 2027 dates on the Run 9 mutable clock
/// (R9Clk.Now, one host and the job services). QA seams assumed (each lives here once; the Developer honours them or raises them):
/// L1. The loader is the service <see cref="IPackContentLoader"/> (Wrenchwell.Packs.Contracts) registered by AddWrenchwell, resolved from the
///     job services (the Tools commands load-packs and import-pack build the same AddWrenchwell provider; RulesAsDataTests drove the old static
///     PackLoader the same way). LoadFolderAsync loads every *.pack.json of a folder (one outcome per file); ImportSignedAsync verifies then loads one
///     file. A test fixture key (F546) and a failing handler (SAF-14 AC8) are added through a second provider (<see cref="QaServices"/>): an
///     IPackManifestKeyDeclaration "qa_fixture_unhandled" and an IPackContentHandler "qa_fixture_failing" that throws inside ApplyAsync.
/// L2. Fixture files (Run12/Fixtures, copied to the output) carry __PACK__ and __RT__, filled per test with a fresh pack code "qa12" + 8 hex and
///     the record type code "&lt;pack&gt;_exception", so the shared catalog (platform.pack, rules.record_type) never collides between tests. Folder
///     loads write the filled file under dev_scratch\qa\packs\r12\&lt;case&gt;-&lt;hex&gt; as "&lt;pack&gt;.pack.json".
/// L3. Loader events are platform job records (spec 7 "job record"; the record type registration precedent SystemSeeder.RecordTypes.cs): one
///     platform.platform_job_record row per event with job_kind = the event name (platform.packcontent.loaded, platform.packcontent.refused,
///     platform.packimport.imported, platform.packimport.refused, records.recordtype.layout_added, records.retentionpolicy.pack_version_added) and
///     related_ref naming the pack code (or the record type code, which starts with the pack code). A refusal row is written in its own
///     transaction and carries the refusal code in related_ref or failure_detail.
/// L4. content_sha256 is the lower-hex SHA-256 of the exact file bytes (M114 comment, F523); the same version with another hash is refused
///     pack_content_changed_in_place; the same bytes again are a no-op (outcome "unchanged", no row, no event).
/// L5. "In force" (layouts, notices, the switch pin) is computed from effective_from against the site-local date of IClock (R9Clk.Now), never the
///     real date: the fixtures are effective in 2027.
/// L6. Notices: POST /packs/{id}/switch takes noticeConfirmations [{code, version}]; GET /packs/notices?siteId= answers the notices in force for the
///     packs on at the site (a JSON array or {items}; each with code, version, effectiveFrom, citation, textStatus, body, statements[{code, text,
///     counselToConfirm}]); POST /packs/{packId}/notices/confirm {code, version, siteId}; GET /packs/active?siteId= answers the codes on at the site.
/// L7. Signed import: the key pair is generated here (ECDSA P-256, built-in .NET), the exact file bytes are signed (SHA-256, IEEE P1363); the
///     signature file is "&lt;file&gt;.sig" = {alg, key_id, signature}. The request carries the configured keys and the deployment mode the Tools
///     command resolved (Packs:SignedImport:Keys; installed or hosted).
/// </summary>
public static class R12Pack
{
    public const string PacksApi = "/api/v1/packs";
    public const string Problem404 = R2Pack.Problem404;

    public const string NoticeCode = "energy_control_applicability";
    public const string FixtureKey = "qa_fixture_unhandled";
    public const string FailingKey = "qa_fixture_failing";

    // events (spec 7; F542) and codes (spec 2.3, SAF-12, SAF-14)
    public const string ContentLoaded = "platform.packcontent.loaded";
    public const string ContentRefused = "platform.packcontent.refused";
    public const string ImportImported = "platform.packimport.imported";
    public const string ImportRefused = "platform.packimport.refused";
    public const string LayoutAdded = "records.recordtype.layout_added";
    public const string PolicyVersionAdded = "records.retentionpolicy.pack_version_added";
    public const string NoticeConfirmed = "config.packnotice.confirmed";
    public const string SwitchChanged = "pack_switch.changed";
    public const string SwitchBlocked = "config.pack_switch.blocked";
    public const string ChangedInPlace = "pack_content_changed_in_place";
    public const string FloorLowered = "retention_floor_lowered";
    public const string ConfirmationRequired = "notice_confirmation_required";
    public const string VersionStale = "notice_version_stale";
    public const string FieldsInvalid = "fields_invalid";

    public static readonly string[] Exclusions = ["excl_construction_agriculture", "excl_maritime", "excl_electric_utility", "excl_subpart_s_electrical", "excl_oil_gas_drilling"];

    public static readonly string[] Families =
    [
        "safety_energy_control", "safety_confined_space", "safety_hot_work", "safety_powered_trucks", "safety_overhead_cranes", "safety_ppe", "safety_hazcom",
        "safety_process_safety", "safety_electrical_tagging", "safety_construction_tagging",
    ];

    // ------------------------------------------------------------------------------------------- fixtures (L2)

    public static string NewCode() => "qa12" + Hex(8);

    public static string Rt(string pack) => pack + "_exception";

    public static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Run12", "Fixtures", name));

    public static string Fill(string text, string pack) => text.Replace("__RT__", Rt(pack), StringComparison.Ordinal).Replace("__PACK__", pack, StringComparison.Ordinal);

    public static string NewFolder(string name)
    {
        var dir = Path.Combine(TestEnvironment.QaScratch, "packs", "r12", name + "-" + Hex(6));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Writes the filled fixture as &lt;folder&gt;/&lt;pack&gt;.pack.json (optionally changed) and returns its path.</summary>
    public static async Task<string> WriteAsync(string folder, string fixture, string pack, Func<string, string>? change = null)
    {
        var text = Fill(Fixture(fixture), pack);
        if (change is not null) text = change(text);
        var path = Path.Combine(folder, pack + ".pack.json");
        await File.WriteAllBytesAsync(path, new UTF8Encoding(false).GetBytes(text));
        return path;
    }

    // ------------------------------------------------------------------------------------------- the loader (L1)

    public static IPackContentLoader Loader(IServiceProvider? services = null)
    {
        var loader = (services ?? JobServices).GetService<IPackContentLoader>();
        Assert.True(loader is not null, "IPackContentLoader is registered by AddWrenchwell (QA seam L1; F523: one production loader path)");
        return loader!;
    }

    /// <summary>Loads one filled fixture through a fresh folder; returns the single outcome.</summary>
    public static async Task<PackFileOutcome> LoadAsync(string fixture, string pack, IServiceProvider? services = null, Func<string, string>? change = null)
    {
        var dir = NewFolder(Path.GetFileNameWithoutExtension(fixture).Replace(".pack", string.Empty, StringComparison.Ordinal));
        await WriteAsync(dir, fixture, pack, change);
        var report = await Loader(services).LoadFolderAsync(dir);
        Assert.True(report.Files.Count == 1, $"one outcome per file: {string.Join(", ", report.Files.Select(f => f.File + " " + f.Outcome))}");
        return report.Files[0];
    }

    public static async Task<PackFileOutcome> LoadedAsync(string fixture, string pack, IServiceProvider? services = null)
    {
        var o = await LoadAsync(fixture, pack, services);
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"{fixture} for {pack} loads: {Show(o)}");
        return o;
    }

    public static string Show(PackFileOutcome o) => $"{o.Outcome} {o.Code} [{string.Join(" | ", o.Problems.Select(p => $"{p.Path}: {p.Message}"))}]";

    public static void Refused(PackFileOutcome o, string? code, params string[] texts)
    {
        Assert.True(o.Outcome == PackFileOutcome.Refused, $"expected a refusal: {Show(o)}");
        if (code is not null) Assert.True(o.Code == code, $"expected code {code}: {Show(o)}");
        var all = (o.Code ?? string.Empty) + " " + string.Join(" | ", o.Problems.Select(p => $"{p.Path} {p.Message}"));
        foreach (var t in texts) Assert.True(all.Contains(t, StringComparison.Ordinal), $"expected \"{t}\": {all}");
    }

    private sealed class NowClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class FixtureKeyDeclaration : IPackManifestKeyDeclaration
    {
        public string Key => FixtureKey;
    }

    /// <summary>SAF-14 AC8: a handler that fails after the content version row is inserted (runs inside the loader's transaction).</summary>
    private sealed class FailingHandler : IPackContentHandler
    {
        public string Key => FailingKey;

        public int Order => int.MaxValue;

        public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => [];

        public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) =>
            throw new InvalidOperationException("QA forced registration failure after the content row insert (SAF-14 AC8)");
    }

    private static readonly object Gate = new();
    private static ServiceProvider? _qa;

    /// <summary>L1: AddWrenchwell plus the F546 fixture key declaration and the failing handler, on the mutable clock.</summary>
    public static ServiceProvider QaServices
    {
        get
        {
            lock (Gate)
            {
                if (_qa is not null) return _qa;
                var services = new ServiceCollection();
                services.AddLogging();
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-run12-packs");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IClock>(new NowClock());
                services.AddSingleton<IPackManifestKeyDeclaration>(new FixtureKeyDeclaration());
                services.AddSingleton<IPackContentHandler>(new FailingHandler());
                _qa = services.BuildServiceProvider();
                return _qa;
            }
        }
    }

    // ------------------------------------------------------------------------------------------- catalog reads (owner)

    public static async Task<T> OwnerAsync<T>(TestDatabase fx, string sql, params (string Name, object? Value)[] p)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        return await Sql.ScalarAsync<T>(owner, sql, p);
    }

    public static async Task<List<string>> OwnerRowsAsync(TestDatabase fx, string sql, params (string Name, object? Value)[] p)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        return await Sql.RowsAsync(owner, sql, p);
    }

    /// <summary>L3: platform job rows of <paramref name="kind"/> naming <paramref name="code"/>.</summary>
    public static Task<long> JobsAsync(TestDatabase fx, string kind, string code) =>
        OwnerAsync<long>(fx, "SELECT count(*) FROM platform.platform_job_record WHERE job_kind = @k AND related_ref LIKE '%' || @c || '%'", ("k", kind), ("c", code));

    /// <summary>L3: the text of the refusal rows of <paramref name="kind"/> naming <paramref name="code"/> (related_ref and failure_detail).</summary>
    public static Task<string> JobTextAsync(TestDatabase fx, string kind, string code) =>
        OwnerAsync<string>(fx, """
            SELECT coalesce(string_agg(related_ref || ' ' || coalesce(failure_detail, ''), ' | ' ORDER BY created_at), '') FROM platform.platform_job_record
            WHERE job_kind = @k AND related_ref LIKE '%' || @c || '%'
            """, ("k", kind), ("c", code));

    public static Task<long> ContentVersionsAsync(TestDatabase fx, string pack) =>
        OwnerAsync<long>(fx, "SELECT count(*) FROM platform.pack_content_version v JOIN platform.pack p ON p.id = v.pack_id WHERE p.code = @c", ("c", pack));

    public static Task<long> PackRowsAsync(TestDatabase fx, string pack) => OwnerAsync<long>(fx, "SELECT count(*) FROM platform.pack WHERE code = @c", ("c", pack));

    public static Task<long> RecordTypesAsync(TestDatabase fx, string pack) =>
        OwnerAsync<long>(fx, "SELECT count(*) FROM rules.record_type WHERE code LIKE @c || '%'", ("c", pack));

    public static Task<Guid> ContentVersionIdAsync(TestDatabase fx, string pack, string version) =>
        OwnerAsync<Guid>(fx, "SELECT v.id FROM platform.pack_content_version v JOIN platform.pack p ON p.id = v.pack_id WHERE p.code = @c AND v.version = @v", ("c", pack), ("v", version));

    public static Task<string?> ShaAsync(TestDatabase fx, string pack, string version) =>
        OwnerAsync<string?>(fx, "SELECT v.content_sha256 FROM platform.pack_content_version v JOIN platform.pack p ON p.id = v.pack_id WHERE p.code = @c AND v.version = @v", ("c", pack), ("v", version));

    public static Task<Guid> PackIdAsync(TestDatabase fx, string pack) => OwnerAsync<Guid>(fx, "SELECT id FROM platform.pack WHERE code = @c", ("c", pack));

    public static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    // ------------------------------------------------------------------------------------------- switch and notices (L6)

    public static object Confirmation(string code, int version) => new Dictionary<string, object?> { ["code"] = code, ["version"] = version };

    public static Task<HttpResponseMessage> SwitchAsync(ApiClient c, Guid packId, string state, Guid? site, string reason, params object[] confirmations) =>
        c.PostAsync($"{PacksApi}/{packId}/switch", new Dictionary<string, object?>
        {
            ["scope"] = site is null ? "organization" : "site", ["siteId"] = site, ["state"] = state, ["reason"] = reason,
            ["noticeConfirmations"] = confirmations.Length == 0 ? null : confirmations,
        });

    public static Task<HttpResponseMessage> NoticesAsync(ApiClient c, Guid site) => c.GetAsync($"{PacksApi}/notices?siteId={site}");

    public static Task<HttpResponseMessage> ConfirmAsync(ApiClient c, Guid packId, string code, int version, Guid? site) =>
        c.PostAsync($"{PacksApi}/{packId}/notices/confirm", new Dictionary<string, object?> { ["code"] = code, ["version"] = version, ["siteId"] = site });

    public static Task<HttpResponseMessage> ActiveAsync(ApiClient c, Guid site) => c.GetAsync($"{PacksApi}/active?siteId={site}");

    /// <summary>The notice of <paramref name="code"/> answered for <paramref name="site"/> (L6), or a failed assertion naming the body.</summary>
    public static async Task<JsonObject> NoticeAsync(ApiClient c, Guid site, string code = NoticeCode)
    {
        var res = await NoticesAsync(c, site);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET /packs/notices?siteId={site}: expected 200, got {(int)res.StatusCode}: {text}");
        var n = R9Calc.Items(JsonNode.Parse(text)).FirstOrDefault(x => R7.S(x, "code") == code);
        Assert.True(n is not null, $"notice {code} is answered: {text}");
        return n!;
    }

    public static async Task<string> ActiveTextAsync(ApiClient c, Guid site)
    {
        var res = await ActiveAsync(c, site);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET /packs/active?siteId={site}: expected 200, got {(int)res.StatusCode}: {text}");
        return text;
    }

    /// <summary>The open switch row of the pack at the site (or the organization row when <paramref name="site"/> is null), as id|state|content_version_id.</summary>
    public static Task<List<string>> OpenRowsAsync(TestDatabase fx, Guid org, Guid packId, Guid? site) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text || '|' || state || '|' || coalesce(content_version_id::text, '') FROM app.pack_switch
            WHERE pack_id = @p AND effective_to IS NULL AND site_id IS NOT DISTINCT FROM @s::uuid ORDER BY effective_from
            """, ("p", packId), ("s", (object?)site ?? DBNull.Value)));

    /// <summary>The audit rows of <paramref name="action"/> about the pack (entity_id = pack id), as site_id|actor_id|new_value|reason.</summary>
    public static Task<List<string>> AuditRowsAsync(TestDatabase fx, Guid org, string action, Guid packId) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(site_id::text, '') || '|' || actor_id::text || '|' || coalesce(new_value::text, '') || '|' || coalesce(reason, '') FROM audit.audit_event
            WHERE action = @a AND entity_id = @e ORDER BY seq
            """, ("a", action), ("e", packId)));

    public static Task<List<string>> AuditByActionAsync(TestDatabase fx, Guid org, string action) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(site_id::text, '') || '|' || actor_id::text || '|' || coalesce(new_value::text, '') || '|' || coalesce(reason, '') FROM audit.audit_event
            WHERE action = @a ORDER BY seq
            """, ("a", action)));

    // ------------------------------------------------------------------------------------------- signed import (L7)

    public const string KeyId = "licensee-2027";

    public static (ECDsa Key, PackImportKey Public) NewKey(string id = KeyId)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key, new PackImportKey(id, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())));
    }

    /// <summary>Signs the exact bytes of <paramref name="file"/> and writes &lt;file&gt;.sig; returns its path.</summary>
    public static async Task<string> SignAsync(ECDsa key, string file, string keyId = KeyId)
    {
        var sig = Convert.ToBase64String(key.SignData(await File.ReadAllBytesAsync(file), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var path = file + ".sig";
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new Dictionary<string, string> { ["alg"] = "ECDSA-P256-SHA256", ["key_id"] = keyId, ["signature"] = sig }));
        return path;
    }

    // ------------------------------------------------------------------------------------------- organizations and records

    /// <summary>The R9Clk organization at <paramref name="at"/>; "Plant 1" = x.South, "Plant 2" = x.Main (both America/Chicago), Dana Whitfield = AdminA.</summary>
    public static Task<R9Calc.Ctx> OrgAsync(TestDatabase fx, string key, DateTimeOffset at) => CtxAsync(fx, "r12-" + key, at);

    public static Dictionary<string, object?> ExceptionBody(string pack, Guid site, string title, Dictionary<string, object?>? fields = null) =>
        R2Pack.RecordBody(Rt(pack), site, title, fields ?? new Dictionary<string, object?> { ["summary"] = "Single source of energy, no stored energy (QA)" });

    /// <summary>A shipped Safety pack file of the repo (backend/src/Wrenchwell.Packs.Content/safety, F552).</summary>
    public static string ShippedFolder
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Wrenchwell.sln"))) return Path.Combine(dir.FullName, "src", "Wrenchwell.Packs.Content", "safety");
            }

            throw new InvalidOperationException("Could not find backend/Wrenchwell.sln above the test output directory.");
        }
    }
}
