using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 9 round R3 (signatures, identity, sign-off: PEN-19 to PEN-28, AM-05, AM-13, AM-22) structural checks, red first (QA). Every scanner has
/// a planted control proving it can fail. The rulings K519 to K526 and D33 to D39 govern the R3 spec (SAF-R9-27). QA decisions (each lives here once):
/// T1. Events (spec 7): the 29 names are string constants of some class in a Wrenchwell *.Contracts assembly (the Developer picks the class, as
///     the R2 PackRecordEvents precedent), each backticked in docs/audit/event-catalog.md.
/// T2. Migrations: R3 adds migrations from M095 (D29 reserves M084 to M099); each is registered in Migrations.cs and the lock file, additive
///     (no DROP TABLE or COLUMN, no RENAME). The table checks read the concatenated SQL of every migration from M095 on.
/// T3. Tables (K519, K526): the nine new tenant tables are signature_content, signature_slot_rule, record_slot_assignment,
///     user_identity_attestation, external_account (the spec's sign_only_account), certification, status_clearance_rule,
///     record_type_step_up_setting and procedure_authorization; record types (purge false) for user_identity_attestation, external_account
///     and certification; exemption rows for the five reference/join tables; signature_content either follows signature or is exempt.
/// T4. Routes (R3 integration helpers R3Sig Q2 to Q8; K525 area pack_records; D38 verify and as-signed audit.view).
/// T5. The M044 seal (K519): no migration from M095 re-creates, drops or disables tg_signature_frozen or its function, and none UPDATEs
///     app.signature (the backfill is the constant default; record_version stays NULL on legacy rows).
/// T6. Human-only guard (PEN-24): every source file that inserts into app.signature, app.record_signature or app.certification (EF Add of the
///     entity or SQL INSERT) calls HumanSigner.Ensure; the Automation and Imports modules (the AI paths live there) name none of the signing
///     services or seams.
/// T7. AM doc scans read the repo module rows, the entries and docs/requirements/run9-amendment-log.md (the R1/R2 log; the entries name a
///     "changelog" file), with planted-old-text controls built from the CURRENT repo rows.
/// T8. K524: the amended PLT-12 AC4 tests (integration R6dSecurityTests and frontend config.spec.ts) carry the disclosed-amendment comment.
/// </summary>
public sealed class Run9RoundR3Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string SqlDir => Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static string StripSql(string sql) => Regex.Replace(sql.Replace("\r\n", "\n", StringComparison.Ordinal), @"--[^\n]*", string.Empty);

    private static readonly string[] Excluded = ["bin", "obj"];

    private static IEnumerable<string> SourceFiles(string root, params string[] patterns) =>
        patterns.SelectMany(p => Directory.EnumerateFiles(root, p, SearchOption.AllDirectories))
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    private static JsonDocument Seed() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));

    private static string Catalog => File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));

    // ============================================================================ T1: events

    public static TheoryData<string> R3Events() =>
    [
        "records.signature.signed", "records.signature.attempt_failed", "records.signature.refused", "records.signature.verified",
        "workorders.signature.verified", "workorders.signature.refused", "records.separation.overridden", "records.slotrule.registered",
        "records.slotassignment.assigned", "records.slotassignment.withdrawn", "records.slot.completed", "records.stepupsetting.drafted",
        "records.stepupsetting.approved", "records.stepupsetting.withdrawn", "records.procedureauthorization.recorded", "records.procedureauthorization.ended",
        "identity.attestation.recorded", "identity.attestation.revoked", "identity.signonlyaccount.created", "identity.signonlyaccount.extended",
        "identity.signonlyaccount.expired", "identity.signonlyaccount.deactivated", "identity.securitycontact.changed", "security.alert.unauthorized_use",
        "records.certification.recorded", "records.clearancerule.registered", "records.clearance.refused", "records.clearance.overridden",
        "identity.passwordpolicy.defaulted",
    ];

    private static readonly Lazy<HashSet<string>> ContractConsts = new(() =>
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.GetFiles(AppContext.BaseDirectory, "Wrenchwell.*.Contracts.dll"))
        {
            Assembly asm;
            try
            {
                asm = Assembly.Load(new AssemblyName(Path.GetFileNameWithoutExtension(f)));
            }
            catch (FileNotFoundException)
            {
                continue;
            }

            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = [.. e.Types.OfType<Type>()];
            }

            foreach (var t in types)
            {
                foreach (var fld in t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(x => x.IsLiteral && x.FieldType == typeof(string)))
                {
                    set.Add((string)fld.GetRawConstantValue()!);
                }
            }
        }

        return set;
    });

    public static List<string> EventFindings(string name, ISet<string> consts, string catalog)
    {
        var f = new List<string>();
        if (!Regex.IsMatch(name, @"^[a-z]+\.[a-z]+(_[a-z]+)*\.[a-z]+(_[a-z]+)*$")) f.Add($"{name} is not module.entity.transition");
        if (!consts.Contains(name)) f.Add($"{name} is not a constant of a Contracts class");
        if (!catalog.Contains($"`{name}`", StringComparison.Ordinal)) f.Add($"{name} is not backticked in docs/audit/event-catalog.md");
        return f;
    }

    [Theory] // spec 7 / RS audit: each of the 29 R3 events is a constant of a Contracts class and backticked in the event catalog (red until R3)
    [MemberData(nameof(R3Events))]
    public void R3_Events_GivenNewEvent_WhenScanned_ThenConstantAndCatalogued(string name)
    {
        var f = EventFindings(name, ContractConsts.Value, Catalog);
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // T1 control: a planted unknown name is reported twice; an existing catalogued constant (workorders.signature.signed) passes; the contracts are really scanned
    public void R3_Events_Control_GivenPlantedNames_WhenScanned_ThenReported()
    {
        Assert.True(ContractConsts.Value.Count > 200, "the Contracts constants are read");
        var f = EventFindings("records.qa.no_such_event", ContractConsts.Value, Catalog);
        Assert.Contains("records.qa.no_such_event is not a constant of a Contracts class", f);
        Assert.Contains("records.qa.no_such_event is not backticked in docs/audit/event-catalog.md", f);
        Assert.Empty(EventFindings("workorders.signature.signed", ContractConsts.Value, Catalog));
        Assert.Contains("Bad.Name is not module.entity.transition", EventFindings("Bad.Name", ContractConsts.Value, string.Empty));
    }

    // ============================================================================ T2: migrations

    private static Dictionary<string, string> LockEntries()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        return doc.RootElement.GetProperty("migrations").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString(), StringComparer.Ordinal);
    }

    private static List<string> R3Files() =>
        [.. Directory.GetFiles(SqlDir, "M*.sql").Where(f => int.TryParse(Path.GetFileName(f)[1..4], out var n) && n >= 95 && n <= 99).Order(StringComparer.Ordinal)];

    private static string R3Sql()
    {
        var files = R3Files();
        Assert.True(files.Count > 0, "Migrations/Sql has R3 migrations from M095 on");
        return string.Join("\n", files.Select(f => StripSql(File.ReadAllText(f))));
    }

    [Fact] // T2: every migration from M095 is registered in Migrations.cs and the lock file and is additive (no DROP TABLE or COLUMN, no RENAME) (red until R3)
    public void R3_GivenMigrationsFromM095_WhenRead_ThenRegisteredLockedAndAdditive()
    {
        var files = R3Files();
        Assert.True(files.Count > 0, "R3 migrations from M095 exist");
        var migrations = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs"));
        var locks = LockEntries();
        foreach (var file in files)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var n = int.Parse(name[1..4], System.Globalization.CultureInfo.InvariantCulture);
            Assert.Matches($@"\[Migration\(""\d{{8}}0000{n:00}_{Regex.Escape(name)}""\)\]", migrations);
            Assert.True(locks.ContainsKey("Wrenchwell.Data.Migrations.Sql." + Path.GetFileName(file)), $"migrations.lock.json has {name}");
            Assert.DoesNotMatch(@"(?i)\bDROP\s+(TABLE|COLUMN)\b|\bRENAME\s+(COLUMN|TO)\b", StripSql(File.ReadAllText(file)));
        }
    }

    // ============================================================================ T3: tables

    public static List<string> TableFindings(string sql, string table)
    {
        var f = new List<string>();
        var q = $@"app\.{table}";
        var m = Regex.Match(sql, $@"(?is)CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?{q}\s*\(.*?\);");
        if (!m.Success) return [$"no CREATE TABLE app.{table}"];
        var create = m.Value;
        if (!Regex.IsMatch(create, @"(?i)org_id\s+uuid\s+NOT\s+NULL")) f.Add("org_id uuid NOT NULL");
        if (!Regex.IsMatch(create, @"(?i)uuid_extract_version\(\s*id\s*\)\s*=\s*7")) f.Add("UUIDv7 CHECK");
        if (!Regex.IsMatch(sql, $@"(?is)(CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?{q}\s*\(.*?PRIMARY\s+KEY\s*\(\s*org_id\s*,\s*id\s*\))|(ALTER\s+TABLE\s+{q}\s+ADD\s+CONSTRAINT\s+\w+\s+PRIMARY\s+KEY\s*\(\s*org_id\s*,\s*id\s*\))")) f.Add("PRIMARY KEY (org_id, id)");
        if (!Regex.IsMatch(sql, $@"(?i)ALTER\s+TABLE\s+{q}\s+FORCE\s+ROW\s+LEVEL\s+SECURITY")) f.Add("FORCE RLS");
        if (!Regex.IsMatch(sql, $@"(?is)CREATE\s+POLICY\s+ww_tenant_isolation\s+ON\s+{q}\b")) f.Add("policy ww_tenant_isolation");
        if (!Regex.IsMatch(sql, $@"(?i)REVOKE\s+ALL\s+ON\s+(TABLE\s+)?{q}\s+FROM\s+PUBLIC")) f.Add("REVOKE ALL FROM PUBLIC");
        if (Regex.IsMatch(sql, $@"(?is)GRANT\s[^;]*\bDELETE\b[^;]*\b{q}\b")) f.Add("a DELETE grant");
        return f;
    }

    public static TheoryData<string> NewTables() =>
    [
        "signature_content", "signature_slot_rule", "record_slot_assignment", "user_identity_attestation", "external_account", "certification",
        "status_clearance_rule", "record_type_step_up_setting", "procedure_authorization",
    ];

    [Theory] // spec 2.1 / conventions (K519, K526): each of the nine new tables follows the org-owned table conventions (red until R3)
    [MemberData(nameof(NewTables))]
    public void R3_GivenNewTable_WhenRead_ThenForceRlsKeyUuid7NoDelete(string table)
    {
        var f = TableFindings(R3Sql(), table);
        Assert.True(f.Count == 0, $"app.{table}: " + string.Join("; ", f));
    }

    [Fact] // T3 control: the matcher reports a planted table without RLS and with a DELETE grant; an absent table is reported as such
    public void R3_Control_GivenPlantedTable_WhenMatched_ThenFindings()
    {
        const string planted = "CREATE TABLE app.certification (org_id uuid NOT NULL, id uuid NOT NULL, PRIMARY KEY (org_id, id));\nGRANT SELECT, INSERT, DELETE ON app.certification TO ww_app;";
        var f = TableFindings(planted, "certification");
        Assert.Contains("FORCE RLS", f);
        Assert.Contains("a DELETE grant", f);
        Assert.Contains("UUIDv7 CHECK", f);
        Assert.Equal(["no CREATE TABLE app.external_account"], TableFindings(planted, "external_account"));
    }

    [Fact] // K526: no table named sign_only_account is created (the spec name is replaced by app.external_account with a kind column holding sign_only)
    public void R3_K526_GivenR3Sql_WhenRead_ThenExternalAccountWithKindNotSignOnlyAccount()
    {
        var sql = R3Sql();
        Assert.DoesNotMatch(@"(?i)CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?app\.sign_only_account\b", sql);
        var create = Regex.Match(sql, @"(?is)CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?app\.external_account\s*\(.*?\);").Value;
        Assert.Matches(@"(?i)\bkind\b", create);
        Assert.Contains("sign_only", sql, StringComparison.Ordinal);
        Assert.Matches(@"(?i)expires_at\s+timestamptz\s+NOT\s+NULL", create);
    }

    [Theory] // spec 7 / RS retention (K526): record types (purge false) or exemption rows for the new tables (red until R3)
    [InlineData("app.user_identity_attestation", "record")]
    [InlineData("app.external_account", "record")]
    [InlineData("app.certification", "record")]
    [InlineData("app.signature_slot_rule", "exempt")]
    [InlineData("app.record_slot_assignment", "exempt")]
    [InlineData("app.status_clearance_rule", "exempt")]
    [InlineData("app.record_type_step_up_setting", "exempt")]
    [InlineData("app.procedure_authorization", "exempt")]
    [InlineData("app.signature_content", "either")]
    public void R3_GivenNewTable_WhenRegistrationRead_ThenRecordTypeOrExemption(string table, string kind)
    {
        using var seed = Seed();
        var hit = seed.RootElement.GetProperty("record_types").EnumerateArray().Where(t => t.TryGetProperty("table", out var tb) && tb.GetString() == table).ToList();
        var exemption = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "table-registration.md")).Contains($"| `{table}` |", StringComparison.Ordinal);
        switch (kind)
        {
            case "record":
                Assert.True(hit.Count == 1, $"system-seed.json has one record type for {table} (found {hit.Count})");
                Assert.False(hit[0].GetProperty("purge").GetBoolean(), $"{table}: purge false");
                Assert.False(exemption, $"{table}: not also an exemption");
                break;
            case "exempt":
                Assert.Empty(hit);
                Assert.True(exemption, $"docs/audit/table-registration.md has an exemption row for {table}");
                break;
            default:
                Assert.True(hit.Count == 1 ^ exemption, $"{table}: exactly one of a record type or an exemption row (record types {hit.Count}, exemption {exemption})");
                if (hit.Count == 1) Assert.False(hit[0].GetProperty("purge").GetBoolean(), $"{table}: purge false");
                break;
        }
    }

    // ============================================================================ T4: routes

    private static readonly Lazy<bool> TestDb = new(() =>
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name") ?? throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env first.");
        if (!run.EndsWith("_test", StringComparison.Ordinal)) Environment.SetEnvironmentVariable("WW_Db__Name", run.Trim() + "_test");
        return true;
    });

    private static async Task<List<RouteEndpoint>> EndpointsAsync()
    {
        _ = TestDb.Value;
        await using var factory = new WebApplicationFactory<Program>();
        return [.. factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()];
    }

    private static string Norm(string route) => Regex.Replace(route.TrimEnd('/'), @"\{[^}]+\}", "{}");

    private static IEnumerable<string> Methods(Endpoint e) => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [];

    private const string PR = "pack_records";

    public static TheoryData<string, string, string, string> NewRoutes() => new()
    {
        { "POST", "/api/v1/signatures/{}/verify", "audit", "view" },
        { "GET", "/api/v1/signatures/{}/as-signed", "audit", "view" },
        { "POST", "/api/v1/record-signatures/{}/verify", "audit", "view" },
        { "GET", "/api/v1/record-signatures/{}/as-signed", "audit", "view" },
        { "POST", "/api/v1/pack-records/{}/signatures", PR, "sign" },
        { "GET", "/api/v1/pack-records/{}/signatures", PR, "view" },
        { "GET", "/api/v1/pack-records/{}/signature-slots", PR, "view" },
        { "GET", "/api/v1/pack-records/{}/signatures/pending", PR, "view" },
        { "POST", "/api/v1/pack-records/{}/slot-assignments", PR, "edit" },
        { "POST", "/api/v1/pack-records/{}/slot-assignments/{}/withdraw", PR, "edit" },
        { "GET", "/api/v1/signing/slot-rules", PR, "view" },
        { "GET", "/api/v1/signing/step-up-settings", PR, "view" },
        { "POST", "/api/v1/signing/step-up-settings", PR, "administer" },
        { "POST", "/api/v1/signing/step-up-settings/{}/approve", PR, "administer" },
        { "POST", "/api/v1/signing/step-up-settings/{}/withdraw", PR, "administer" },
        { "POST", "/api/v1/users/{}/identity-attestations", "users", "administer" },
        { "POST", "/api/v1/users/{}/identity-attestations/{}/revoke", "users", "administer" },
        { "GET", "/api/v1/users/{}/identity-attestations", "users", "view" },
        { "GET", "/api/v1/settings/security-contact", "configuration", "view" },
        { "PUT", "/api/v1/settings/security-contact", "configuration", "administer" },
        { "POST", "/api/v1/sign-only-accounts", "users", "administer" },
        { "GET", "/api/v1/sign-only-accounts", "users", "view" },
        { "GET", "/api/v1/sign-only-accounts/{}", "users", "view" },
        { "POST", "/api/v1/sign-only-accounts/{}/extend", "users", "administer" },
        { "POST", "/api/v1/sign-only-accounts/{}/deactivate", "users", "administer" },
        { "POST", "/api/v1/certifications", PR, "sign" },
        { "GET", "/api/v1/certifications", PR, "view" },
        { "GET", "/api/v1/certifications/{}", PR, "view" },
        { "GET", "/api/v1/certifications/for-subject", PR, "view" },
        { "GET", "/api/v1/status-clearance-rules", PR, "view" },
        { "POST", "/api/v1/procedure-authorizations", PR, "administer" },
        { "POST", "/api/v1/procedure-authorizations/{}/end", PR, "administer" },
        { "GET", "/api/v1/procedure-authorizations", PR, "view" },
    };

    [Theory] // spec 5 (33 routes; K525 pack_records, D38 audit.view): each new R3 route exists once and carries .Requires(area, verb) (red until R3)
    [MemberData(nameof(NewRoutes))]
    public async Task R3_GivenNewRoute_WhenEnumerated_ThenRequiresAreaAndVerb(string method, string route, string area, string verb)
    {
        var hit = (await EndpointsAsync()).Where(e => Norm(e.RoutePattern.RawText ?? string.Empty) == Norm(route) && Methods(e).Contains(method, StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.True(hit.Count == 1, $"{method} {route}: exactly one endpoint, found {hit.Count}");
        var p = hit[0].Metadata.GetMetadata<RequirePermissionAttribute>();
        Assert.True(p is not null, $"{method} {route}: carries .Requires(area, verb)");
        Assert.Equal(area, p!.Area);
        Assert.Equal(verb, p.Action);
    }

    [Theory] // spec 5: the signing writes require X-Client-Operation-Id (replay returns the stored result)
    [InlineData("/api/v1/pack-records/{}/signatures")]
    [InlineData("/api/v1/certifications")]
    public async Task R3_GivenSigningRoute_WhenEnumerated_ThenRequiresOperationId(string route)
    {
        var hit = (await EndpointsAsync()).SingleOrDefault(e => Norm(e.RoutePattern.RawText ?? string.Empty) == Norm(route) && Methods(e).Contains("POST"));
        Assert.True(hit is not null, $"POST {route} exists");
        Assert.True(hit!.Metadata.Any(m => m.GetType().Name == "RequiresOperationIdAttribute"), $"POST {route} carries .RequiresOperationId()");
    }

    [Fact] // PEN-25 / D10 (no anonymous links): no route under /api/v1/pack-records, /api/v1/certifications, /api/v1/sign-only-accounts or /api/v1/signing is public; every one names a permission
    public async Task PEN25_GivenSigningRoutes_WhenEnumerated_ThenNonePublic()
    {
        var endpoints = await EndpointsAsync();
        Assert.True(endpoints.Count > 100, "the API endpoints are enumerated");
        var scoped = endpoints.Where(e => new[] { "/api/v1/pack-records", "/api/v1/certifications", "/api/v1/sign-only-accounts", "/api/v1/signing" }
            .Any(p => (e.RoutePattern.RawText ?? string.Empty).StartsWith(p, StringComparison.Ordinal))).ToList();
        Assert.True(scoped.Count >= 20, $"the signing routes exist ({scoped.Count})");
        var open = scoped.Where(e => e.Metadata.GetMetadata<RequirePermissionAttribute>() is null).Select(e => e.RoutePattern.RawText).ToList();
        Assert.True(open.Count == 0, "routes without a permission: " + string.Join(", ", open));
    }

    // ============================================================================ T5: the M044 seal

    public static List<string> SealFindings(string r3Sql)
    {
        var f = new List<string>();
        if (Regex.IsMatch(r3Sql, @"(?i)\btg_signature_frozen\b")) f.Add("names tg_signature_frozen (re-create, drop or disable)");
        if (Regex.IsMatch(r3Sql, @"(?i)ALTER\s+TABLE\s+app\.signature\s+(DISABLE|ENABLE)\s+TRIGGER")) f.Add("toggles a trigger of app.signature");
        if (Regex.IsMatch(r3Sql, @"(?i)\bUPDATE\s+app\.signature\b")) f.Add("updates app.signature (no backfill: K519)");
        return f;
    }

    [Fact] // K519 / D34: the M044 seal is not edited: M044 still defines the freeze; no migration from M095 names, re-creates, drops or disables it, toggles app.signature triggers or UPDATEs app.signature; the new columns are added with constant defaults
    public void K519_GivenR3Migrations_WhenScanned_ThenSealUntouchedAndConstantDefaults()
    {
        var m044 = Directory.GetFiles(SqlDir, "M044_*.sql").Single();
        Assert.Contains("tg_signature_frozen", File.ReadAllText(m044), StringComparison.Ordinal); // detector control: the seal is where the scan expects it
        var sql = R3Sql();
        var f = SealFindings(sql);
        Assert.True(f.Count == 0, "R3 migrations: " + string.Join("; ", f));
        Assert.Matches(@"(?is)ALTER\s+TABLE\s+app\.signature\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?hash_alg\s+text[^;]*DEFAULT\s+'sha256-jcs'", sql);
        Assert.Matches(@"(?is)ALTER\s+TABLE\s+app\.signature\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?signer_actor_kind\s+text[^;]*DEFAULT\s+'person'", sql);
        Assert.Matches(@"(?is)ALTER\s+TABLE\s+app\.signature\s+ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?record_version\s+integer(?![^;]*NOT\s+NULL)", sql);
    }

    [Fact] // T5 control: planted SQL that re-creates the freeze function, disables a trigger or backfills app.signature is reported; a constant-default ADD COLUMN is not
    public void K519_Control_GivenPlantedSealEdits_WhenScanned_ThenReported()
    {
        Assert.Contains("names tg_signature_frozen (re-create, drop or disable)", SealFindings("CREATE OR REPLACE FUNCTION app.tg_signature_frozen() RETURNS trigger AS $$ BEGIN RETURN NEW; END $$;"));
        Assert.Contains("toggles a trigger of app.signature", SealFindings("ALTER TABLE app.signature DISABLE TRIGGER ALL;"));
        Assert.Contains("updates app.signature (no backfill: K519)", SealFindings("UPDATE app.signature SET hash_alg = 'sha256-jcs';"));
        Assert.Empty(SealFindings("ALTER TABLE app.signature ADD COLUMN hash_alg text DEFAULT 'sha256-jcs';"));
    }

    // ============================================================================ T6: human-only guard and no machine path

    private static readonly Regex Inserts = new(@"(?i)INSERT\s+INTO\s+app\.(signature|record_signature|certification)\b|Set<(Signature|RecordSignature|Certification)>\(\)\s*\.\s*Add|\.(Signatures|RecordSignatures|Certifications)\s*\.\s*Add\(|\bnew\s+(Signature|RecordSignature|Certification)\s*(\{|\(|\r?\n)", RegexOptions.Compiled);

    public static List<string> GuardFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.Where(f => Inserts.IsMatch(StripComments(f.Text)) && !StripComments(f.Text).Contains("HumanSigner.Ensure", StringComparison.Ordinal)).Select(f => f.File)];

    [Fact] // PEN-24 design: every C# file that inserts a signature, record signature or certification calls HumanSigner.Ensure (red until R3: no file calls it)
    public void PEN24_GivenSourceTree_WhenScanningSignatureWriters_ThenEachCallsHumanSignerEnsure()
    {
        var files = SourceFiles(Src, "*.cs").Where(f => !f.Contains(Path.Combine("Wrenchwell.Data", "Migrations"), StringComparison.Ordinal)
                                                          && !f.Contains("Generated", StringComparison.Ordinal)).Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))).ToList();
        var writers = files.Where(f => Inserts.IsMatch(StripComments(f.Item2))).ToList();
        Assert.True(writers.Count >= 2, $"detector control: the signature writers are found ({writers.Count})");
        var missing = GuardFindings(files);
        Assert.True(missing.Count == 0, "signature writers without HumanSigner.Ensure: " + string.Join(", ", missing));
    }

    [Fact] // T6 control: a planted writer without the guard is reported; with the guard it is not; a comment mentioning the guard does not count
    public void PEN24_Control_GivenPlantedWriters_WhenScanned_ThenReported()
    {
        Assert.Equal(["a.cs"], GuardFindings([("a.cs", "db.Set<RecordSignature>().Add(row);")]));
        Assert.Empty(GuardFindings([("b.cs", "HumanSigner.Ensure(actor); db.Set<RecordSignature>().Add(row);")]));
        Assert.Equal(["c.cs"], GuardFindings([("c.cs", "// HumanSigner.Ensure\nawait Exec(\"INSERT INTO app.certification (id) VALUES (1)\");")]));
        Assert.Equal(["d.cs"], GuardFindings([("d.cs", "var signature = new Signature\n{ Id = id };")]));
        Assert.Empty(GuardFindings([("e.cs", "return new SignatureView(s.Id); var c = new SignatureContent { };")]));
    }

    private static readonly string[] SigningNames = ["RecordSignatureService", "CertificationService", "SignatureService", "ISigningCeremony", "HumanSigner", "SigningCore", "IStatusClearance"];

    public static List<string> MachinePathFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.SelectMany(f => SigningNames.Where(n => Regex.IsMatch(StripComments(f.Text), $@"\b{n}\b")).Select(n => $"{f.File} names {n}"))];

    [Fact] // PEN-24-AC3 / D9 / D30: the Automation and Imports modules (and their Contracts; the AI paths live there) name none of the signing services or seams
    public void PEN24_AC3_GivenMachineModules_WhenScanned_ThenNoSigningReference()
    {
        var dirs = Directory.GetDirectories(Src).Where(d => Regex.IsMatch(Path.GetFileName(d), @"^Wrenchwell\.Modules\.(Automation|Imports)(\.Contracts)?$")).ToList();
        Assert.True(dirs.Count >= 2, "detector control: the Automation and Imports modules are scanned");
        var files = dirs.SelectMany(d => SourceFiles(d, "*.cs")).Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))).ToList();
        Assert.True(files.Count > 0);
        var f = MachinePathFindings(files);
        Assert.True(f.Count == 0, string.Join("; ", f));
    }

    [Fact] // T6 control: a planted Automation file using ISigningCeremony is reported; a comment is not
    public void PEN24_AC3_Control_GivenPlantedReference_WhenScanned_ThenReported()
    {
        Assert.Equal(["x.cs names ISigningCeremony"], MachinePathFindings([("x.cs", "private readonly ISigningCeremony c;")]));
        Assert.Empty(MachinePathFindings([("y.cs", "// never call ISigningCeremony here")]));
    }

    // ============================================================================ T7: AM doc scans

    private static string N(string s) => s.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string Doc(params string[] parts)
    {
        var p = Path.Combine([RepoRoot, .. parts]);
        Assert.True(File.Exists(p), $"{string.Join('/', parts)} exists");
        return File.ReadAllText(p);
    }

    private static string Module(string file) => Doc("docs", "requirements", "modules", file);

    private static string Entry(string id) => Doc("docs", "requirements", "entries", id + ".md");

    private static string AmLog => Doc("docs", "requirements", "run9-amendment-log.md");

    private static List<string> Rows(string text, string id) => [.. N(text).Split('\n').Where(l => l.TrimStart().StartsWith($"| {id} |", StringComparison.Ordinal))];

    private static string Row(string moduleText, string id)
    {
        var rows = Rows(moduleText, id);
        return rows.Count == 1 ? rows[0] : $"<{rows.Count} rows of {id}>";
    }

    private static string LogRows(string log, string am) => string.Join("\n", Rows(log, am));

    private static string Section(string entry, string heading)
    {
        var t = N(entry);
        var i = t.IndexOf(heading, StringComparison.Ordinal);
        return i < 0 ? string.Empty : t[i..];
    }

    public sealed record DocUnit(string Name, string Text, string[] Must, string[] MustNot);

    public static List<string> DocFindings(IEnumerable<DocUnit> units)
    {
        var f = new List<string>();
        foreach (var u in units)
        {
            f.AddRange(u.Must.Where(m => !u.Text.Contains(m, StringComparison.Ordinal)).Select(m => $"{u.Name} lacks \"{m}\""));
            f.AddRange(u.MustNot.Where(m => u.Text.Contains(m, StringComparison.Ordinal)).Select(m => $"{u.Name} still has \"{m}\""));
        }

        return f;
    }

    // ---- AM-05 (PLT-13)
    private const string Plt13Original = "**Local accounts with multi-factor authentication** (authenticator app or passkey); password policy with uniqueness and aging; failed-login lockout with alert";
    private const string Am05After = "Password aging is available to every tenant; on by default only when the Regulated records pack is on";

    public static List<DocUnit> Am05Units(string h, string plt13, string log) =>
    [
        new("PLT-13 row", Row(h, "PLT-13"), [Plt13Original, Am05After, "security contact", "PEN-23"], []),
        new("PLT-13.md Run 9 amendment", Section(plt13, "Run 9 amendment"), ["Run 9 amendment", "PEN-23", "PLT-12 AC4", "AM-05"], []),
        new("PLT-13.md", plt13, [Plt13Original], []),
        new("log AM-05 row", LogRows(log, "AM-05"), ["PLT-13", "PEN-23", "before:", "after:"], []),
    ];

    [Fact] // AM-05-AC3: the PLT-13 row carries the After wording and keeps the original; the entry has a "Run 9 amendment" section naming PEN-23 and the PLT-12 AC4 correction; the log has the AM-05 row with before and after (red until written)
    public void AM05_AC3_GivenPlt13_WhenScanned_ThenAmendedWording()
    {
        var f = DocFindings(Am05Units(Module("cmms-business-requirements-H-platform.md"), Entry("PLT-13"), AmLog));
        Assert.True(f.Count == 0, "AM-05 wording: " + string.Join("; ", f));
    }

    // ---- AM-13 (WOM-25, WOM-51)
    private const string Wom25Original = "Signatures are captured at the work order or a checklist step, stored with signer identity and time.";
    private const string Wom51Original = "**Signature levels** (D12): simple (logged-in user; name, time and meaning recorded)";
    private const string Am13After = "Signature level is set per record type (PEN-14)";
    private const string Am13Strict = "By default Part 11 style signing asks for password and second factor at every signing";
    private static readonly string[] Am13Ids = ["PEN-14", "PEN-19", "PEN-21", "PEN-24", "PEN-25"];

    public static List<DocUnit> Am13Units(string core, string wom25, string wom51, string log) =>
    [
        new("WOM-25 row", Row(core, "WOM-25"), [Wom25Original, Am13After, Am13Strict], []),
        new("WOM-51 row", Row(core, "WOM-51"), [Wom51Original, Am13After, Am13Strict], []),
        new("WOM-25.md Run 9 amendment", Section(wom25, "Run 9 amendment"), ["Run 9 amendment", .. Am13Ids], []),
        new("WOM-51.md Run 9 amendment", Section(wom51, "Run 9 amendment"), ["Run 9 amendment", .. Am13Ids], []),
        new("log AM-13 rows", LogRows(log, "AM-13"), ["WOM-25", "WOM-51", "before:", "after:"], []),
    ];

    [Fact] // AM-13-AC1: WOM-25 and WOM-51 rows carry the After wording and the default-strict sentence and keep the original; both entries have a "Run 9 amendment" section naming PEN-14, 19, 21, 24, 25; the log has the AM-13 row(s) for both (red until written)
    public void AM13_AC1_GivenWom25AndWom51_WhenScanned_ThenAmendedWordingAndStrictDefault()
    {
        var f = DocFindings(Am13Units(Module("cmms-business-requirements.md"), Entry("WOM-25"), Entry("WOM-51"), AmLog));
        Assert.True(f.Count == 0, "AM-13 wording: " + string.Join("; ", f));
    }

    // ---- AM-22 (MOB-18)
    private const string Mob18Original = "**Signatures work offline** and store signer, time and meaning (WOM-51); later signings in a session use a PIN or phone unlock where Part 11 style signing is on";
    private const string Am22After = "The first signing in a session must be made online";

    public static List<DocUnit> Am22Units(string e, string log) =>
    [
        new("MOB-18 row", Row(e, "MOB-18"), [Mob18Original, Am22After, "server receipt time is the time of record", "PEN-22"], []),
        new("log AM-22 row", LogRows(log, "AM-22"), ["MOB-18", "before:", "after:", "Run 8"], []),
    ];

    [Fact] // AM-22-AC1: the MOB-18 row carries the After wording and keeps the original; the log has the AM-22 row with the before text and a note that the device component and queue are Run 8's (red until written)
    public void AM22_AC1_GivenMob18_WhenScanned_ThenAmendedWordingAndDeferralNote()
    {
        var f = DocFindings(Am22Units(Module("cmms-business-requirements-E-mobile-and-offline.md"), AmLog));
        Assert.True(f.Count == 0, "AM-22 wording: " + string.Join("; ", f));
    }

    [Fact] // T7 controls: the planted OLD texts (the current repo rows, entries without the amendment, a log without the R3 rows) fail every R3 AM scan; planted amended texts pass
    public void AM_R3_Control_GivenPlantedOldTexts_WhenScanned_ThenFail()
    {
        const string oldLog = "| AM-11 | WOM-49, PLT-23 | before: x | after: y | z | R2 |";
        var oldH = $"| PLT-13 | {Plt13Original} | Must (1a) | x | none |";
        var oldCore = $"| WOM-25 | {Wom25Original} | Should | x | none |\n| WOM-51 | {Wom51Original} and Part 11 style. | Must | x | none |";
        var oldE = $"| MOB-18 | {Mob18Original} | Must | x | none |";
        Assert.Contains($"PLT-13 row lacks \"{Am05After}\"", DocFindings(Am05Units(oldH, "## Requirement\n" + Plt13Original, oldLog)));
        Assert.Contains("log AM-05 row lacks \"PLT-13\"", DocFindings(Am05Units(oldH, string.Empty, oldLog)));
        Assert.Contains($"WOM-51 row lacks \"{Am13Strict}\"", DocFindings(Am13Units(oldCore, Wom25Original, Wom51Original, oldLog)));
        Assert.Contains("WOM-25.md Run 9 amendment lacks \"PEN-21\"", DocFindings(Am13Units(oldCore, Wom25Original, Wom51Original, oldLog)));
        Assert.Contains($"MOB-18 row lacks \"{Am22After}\"", DocFindings(Am22Units(oldE, oldLog)));

        var newE = $"| MOB-18 | {Mob18Original}. {Am22After}; later signings made offline use the device component (PIN or phone unlock) on a personal device only; the server receipt time is the time of record (PEN-22). | Must | x | none |";
        var newLog = "| AM-22 | MOB-18 | before: \"...\" | after: \"...\" (device component and queue: Run 8, PEN-22 Deferred) | x | R3 |";
        Assert.Empty(DocFindings(Am22Units(newE, newLog)));
    }

    // ============================================================================ T8: K524 disclosure

    [Fact] // K524 (D39, O9): the PLT-12 AC4 tests are amended with the disclosure comment, not loosened silently: integration R6dSecurityTests and frontend config.spec.ts carry it
    public void K524_GivenAmendedPlt12Tests_WhenRead_ThenDisclosed()
    {
        const string note = "Run 9 R3 (disclosed amendment, register K524): AM-05 makes password aging default-on with the Regulated records pack";
        Assert.Contains(note, File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", "Identity", "R6dSecurityTests.cs")), StringComparison.Ordinal);
        Assert.Contains(note, File.ReadAllText(Path.Combine(RepoRoot, "frontend", "src", "app", "features", "config", "config.spec.ts")), StringComparison.Ordinal);
    }
}
