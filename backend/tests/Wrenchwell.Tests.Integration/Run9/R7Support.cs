using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data.Setup;
using Wrenchwell.Hosting;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 round R7 QA helpers (platform and export: PEN-48 to PEN-53, AM-09, AM-23, AM-25, plus the R6 create routes' operation ids; addendum D23 to
/// D30; grounding K6; R7 schema in migrations M110 to M119 only, M001 to M100 frozen), written red first: routes are JSON over HTTP, new tables SQL
/// text, new services and jobs found by name. Synthetic data only. Reuses R9Clk (ONE mutable clock, sessions kept to 2099), R9Calc (bodies, refusal
/// matching, forced audit failure, row copies), R2Pack (test_pack on 2027-01-04, pack records), R3Sig (extra fixture packs, slotted records), R4P
/// (people of custom roles), R5 (permits, holds, Chicago instants), R6Q (assets) and the Run 6 packet harness (R4Fix: unzip, hashes). The binding
/// contract the Developer builds to (each seam lives here once; a difference is raised at Gate 4, never silently changed):
/// T1. Time and world. R2Pack.OrgAsync organizations (test_pack on from 2027-01-04). The entries' "Depot North", "Plant 1" and "Truck 12" site is
///     x.South (America/Chicago); "Depot South", "Plant 2" and "Plant 3" are x.Main or a site created in the test, named at the call. The entries'
///     2027 instants run on <see cref="R9Clk.Now"/>. The DATABASE clock cannot be moved: PEN-51 offsets are set by putting the host clock (IClock) at
///     the database's clock_timestamp() plus the entry's offset (<see cref="DbNowAsync"/>), and PEN-53 as_of is asserted between two database reads.
/// T2. R6 operation ids (orchestrator, R6 STOP IDLE ruling): POST /assets/{id}/couplings, POST /checklists/limit-sets, POST /inventory/part-checks,
///     POST /records/{kind}/{id}/timed-plans, POST .../timed-plans/{planId}/entries and POST .../timed-plans/{planId}/entries/addendum carry
///     .RequiresOperationId() (400 operation_id_required without X-Client-Operation-Id, nothing stored) and answer a replay with the same key with
///     the FIRST body (the R2 to R5 create pattern, ReplayCreatedAsOk: 200 or 201 accepted, the same id) and one row.
/// T3. Cover sheet (PEN-48, D1, D23). The fixture pack test_pack_cover (<see cref="CoverManifest"/>, registered with R3Sig.ExtraPackAsync) carries
///     three pack record types (test_pack_cover_certificate, test_pack_cover_registration, test_pack_cover_brake: date fields issued_on or
///     performed_on, and valid_through) and the manifest key packet_required_items [{record_type, item_code, label, item_kind, source_ref,
///     needs_valid_through, sort_order}]; switch-on materializes them as app.packet_required_item rows of the organization (pack_id, content_version_id,
///     effective_from) and writes reporting.packet_item.registered once per row. An item_kind outside the CHECK list is refused at registration
///     (RegisterPackContentAsync throws) or at switch-on (422 packet_item_kind_unknown); either way no row. The item kind "record" (the one these
///     tests use) has source_ref {record_type, found_on_field, valid_through_field}: the newest pack record of that type whose asset is the packet's
///     asset; found_on and valid_through are those field values. Status (site-local as-of date of the packet's site): present (found, and
///     valid_through on or after the as-of date or needs_valid_through false), expired (found, valid_through before it), missing (none). The packet
///     is the RPT-17 record_packet (POST /exports {kind record_packet, entityType asset|work_order, entityId, formats, deliveredTo, cover} with
///     X-Client-Operation-Id, 202 {id}); the queue runs through OrganizationJobs.RunQueuedAsync on the mutable clock; the ZIP (GET /exports/{id}/file)
///     gains cover.json {as_of_utc, as_of_local_date, time_zone, pack_codes, counts {present, missing, expired}, items [{item_code, label, status,
///     found_on, valid_through, source_record_ref}], footer}, the FIRST h2 of index.html reads "Cover sheet", and manifest.json gains the same object
///     under "cover" (null with no list, the pack off at the site, or cover false). GET /packet-required-items?record_type= (reports.view) answers
///     {items:[{item_code|itemCode, label, item_kind|itemKind, needs_valid_through|needsValidThrough, pack_code|packCode}]}.
/// T4. Export protection (PEN-49, D24). POST /exports/{id}/protected-file {keyB64 | passphrase} answers 200 application/octet-stream, header
///     X-Manifest-Signature (lowercase hex). The .wwenc layout (the documented offline procedure, <see cref="Envelope"/>): header = "WWENC1" (6 ASCII
///     bytes), kdf id (1 byte: 0 raw key, 1 PBKDF2-SHA256), iterations (uint32 big endian: 0, or 600000), salt (16 random bytes), nonce prefix (8
///     random bytes), frame size (uint32 big endian, 1048576) = 39 bytes; then frames of (ciphertext of up to frame size bytes + 16-byte tag), every
///     frame but the last exactly frame size (an exact multiple ends with an empty final frame). Key material: the 32 raw bytes, or
///     PBKDF2-SHA256(passphrase UTF-8, salt, 600000, 32). Encryption key = HKDF-SHA256(material, 32, salt, info "wrenchwell-export-v1"); signing key
///     = HKDF-SHA256(material, 32, salt, info "wrenchwell-manifest-v1"). Frame i: AES-256-GCM, nonce = prefix + uint32 BE i, associated data =
///     SHA-256(header) + uint32 BE i + final flag byte (1 last, 0 otherwise). The plaintext is a ZIP holding the stored export ZIP (an entry ending
///     .zip) and manifest.sig (hex HMAC-SHA-256 with the signing key over the bytes of that ZIP's manifest.json). Refusals: 422
///     protection_key_invalid (key not 32 bytes), passphrase_too_short (under 16), protection_key_ambiguous (both), export_not_protectable (a queued
///     report export, POST /reports/exports), 409 export_not_ready, 404 like an unknown id. Each valid download writes one app.export_protection row
///     (export_ref_id = the export id) and one export.protection.applied row in one transaction; a refused one writes neither.
/// T5. Release evidence (PEN-50, D23; K6 A1: nothing writes installation_profile, so the trigger is the RUNNING build version). The Worker job
///     ReleaseRecordJobs (Hosting, static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken)) reads the build resource
///     release-record.json {version, released_on, build, change_list [{id, summary}], migration_list [ids]} on EVERY run; the configuration key
///     Release:RecordFile (a path; read from the IConfiguration in DI) replaces the embedded resource (the QA seam, <see cref="WriteReleaseAsync"/>).
///     When the organization has no app.release_record of that version it writes one (previous_version = the organization's newest earlier version,
///     source install when none, else upgrade; upgrade_outcome and upgrade_performed_at from the newest platform.upgrade_record whose to_version is
///     the version, read through IUpgradeLogReader) and runs the self-check with trigger install or upgrade; the unique key makes a second run or a
///     second Worker a no-op. The self-check stores app.install_check_result {checks [{code, outcome, detail}]}: audit_chain, migrations_applied
///     (every id of the record's migration_list is in platform.migration_ids()), rls_forced, key_ring_protected (pass, or warn when the key ring is
///     not encrypted: environment dependent), clock_health (the latest app.clock_check: ok = pass, drift = warn, none = warn),
///     pack_content_signature (not_available); roll-up: any fail is fail, else any warn is warn, else pass; a thrown error stores error.
///     Routes: GET /about/releases (.SignedIn()) {releases:[{version, releasedOn, build, changeList, migrationList, previousVersion, upgradeOutcome,
///     lastCheck {outcome, runAt}}]} newest first; GET /about/install-checks (configuration.view) {results:[{id, releaseRecordId, runAt, trigger,
///     outcome, checks}]}; GET /about/install-checks/{id} (configuration.view, QA route: the entries' "requests A's install check id"); POST
///     /about/install-check (configuration.administer) answers the new result, 429 within 1 minute of the organization's last manual run.
/// T6. Clock health (PEN-51, D23, DE4). ClockHealthJobs (Hosting) has static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken, bool
///     force) (force skips the interval gate; the R1 recompute-job pattern) and the plain 3-argument form. One run stores one app.clock_check:
///     db_clock_at = clock_timestamp(), host_clock_at = IClock.UtcNow, host_offset_ms = host minus database (round trip halved), tolerance_ms from
///     clock.tolerance_seconds; with clock.provider set, the provider's reading gives provider_offset_ms (provider minus host) and check_basis
///     database_and_provider. FakeTimeSourceProvider (name "fake") answers IClock.UtcNow + Clock:Fake:OffsetMs and throws while Clock:Fake:Throw
///     is true, both read from the IConfiguration in DI at every read; NullTimeSourceProvider is "none". Episodes per spec 3.1; one clock_drift
///     notice per administrator (users of the baseline Administrator role) per episode. Routes: GET /platform/clock-health (configuration.view)
///     {latest, openEpisode, checks[], settings {toleranceSeconds, checkIntervalMinutes, provider}}; GET /platform/clock-health/checks/{id} (QA
///     route); POST /platform/clock-health/check (configuration.administer; 429 within 1 minute); PUT /platform/clock-health/settings
///     {toleranceSeconds, checkIntervalMinutes, provider} (422 clock_tolerance_invalid 1..3600, clock_interval_invalid 15..1440,
///     clock_provider_unknown).
/// T7. Pack switch-off block (PEN-52, D23). "Under the pack" reuses the R2 to R5 columns (spec 2.2): app.permit_template.pack_id (M037, uuid to
///     platform.pack), rules.record_type.pack_code (M089), app.hold.pack_code (M099), and adds app.clock_template.pack_id (uuid FK to platform.pack,
///     the permit_template convention, K6 A3) in M110+. Tests stamp them as the superuser (templates with triggers off: permit_template.pack_id is an immutable key; pack seed content sets them at insert in production). Kinds:
///     open_permit (status current), open_regulated_clock (running or extended, template regulated), pending_signature (an open pack record of a
///     slotted type of the pack with a required slot unsigned), open_hold (state not cleared). POST /packs/{id}/switch state off answers 409
///     pack_switch_blocked {message, counts {open_permit, open_regulated_clock, pending_signature, open_hold}, items [{kind, recordType, recordId,
///     label, siteId, since}], truncated} (snake or camel keys read alike); the message "Cannot switch off {pack name}: 2 open permits, 1 open
///     regulated clock, 1 pending signature, 1 open hold. Close or reassign them first." (zero kinds omitted) plus "{n} more at sites you cannot see"
///     when items sit outside the caller's site grants (counted, never listed). config.pack_switch.blocked is committed before the 409; nothing of
///     app.pack_switch changes. GET /packs/{id}/switch-blockers?siteId= (configuration.view) answers the same body with 200. Pack-owned creation
///     (POST /permits on a template of the pack) reads the switch row FOR SHARE and answers 409 pack_not_active when the pack is off.
/// T8. Hold status (PEN-53, D26: the server contract only; the device half waits for Run 8). GET /hold-status?siteId=&amp;changedSince= (assets.view)
///     {asOf, stalenessLimitMinutes, subjects:[{subjectKind asset|location_node, subjectId, status held|none, holds:[{holdId, holdKind, since,
///     impairment}]}]}: every asset of the site (and location with a hold) without changedSince; with it, the subjects whose hold started, was
///     restored or was cleared after the instant (stored hold instants). GET /assets/{id}/hold-status and /locations/{id}/hold-status answer the
///     same object for one subject (subject fields at the top level or as subjects[0]). The limit is PUT /hold-status/settings
///     {stalenessLimitMinutes} (configuration.administer, QA route: the entries name "the existing rule value service" without a route) writing
///     offline.status_staleness_minutes with a rule-value change audit row (old and new value) in the same transaction; 422 staleness_limit_invalid
///     outside 5..1440.
/// T9. Events (three segments): <see cref="AllEvents"/>; the legacy two-segment pack_switch.changed stays (ConfigEvents.PackSwitchChanged).
/// T10. Sweep and isolation: every new R7 GET route answers an external caller of either kind (sign_only, external_read) with none of the R7 data
///     (R7SweepTests); another organization's or another site's id answers the unknown-id 404 (Run9R7IsolationTests).
/// </summary>
public static class R7
{
    public const string ApiV1 = "/api/v1";
    public const string Exports = ApiV1 + "/exports";
    public const string RequiredItems = ApiV1 + "/packet-required-items";
    public const string Releases = ApiV1 + "/about/releases";
    public const string InstallChecks = ApiV1 + "/about/install-checks";
    public const string InstallCheckRun = ApiV1 + "/about/install-check";
    public const string ClockHealth = ApiV1 + "/platform/clock-health";
    public const string ClockCheckRun = ClockHealth + "/check";
    public const string ClockSettings = ClockHealth + "/settings";
    public const string HoldStatus = ApiV1 + "/hold-status";
    public const string HoldStatusSettings = HoldStatus + "/settings";
    public const string Packs = ApiV1 + "/packs";
    public const string Problem404 = R2Pack.Problem404;

    // ------------------------------------------------------------------------------------------- events (T9)
    public const string CoverBuilt = "reporting.packet.cover_built";
    public const string ItemRegistered = "reporting.packet_item.registered";
    public const string ItemRetired = "reporting.packet_item.retired";
    public const string ProtectionApplied = "export.protection.applied";
    public const string ReleaseRecorded = "platform.release_record.recorded";
    public const string CheckCompleted = "platform.install_check.completed";
    public const string CheckFailed = "platform.install_check.failed";
    public const string DriftDetected = "platform.clock_check.drift_detected";
    public const string Recovered = "platform.clock_check.recovered";
    public const string SwitchBlocked = "config.pack_switch.blocked";
    public const string SwitchChanged = "pack_switch.changed";
    public const string PacketCreated = "reporting.packet.created";

    public static readonly string[] AllEvents =
        [CoverBuilt, ItemRegistered, ItemRetired, ProtectionApplied, ReleaseRecorded, CheckCompleted, CheckFailed, DriftDetected, Recovered, SwitchBlocked];

    // ------------------------------------------------------------------------------------------- codes and texts
    public const string KindUnknown = "packet_item_kind_unknown";
    public const string Footer = "This cover lists items found, not found and past their date in the records at the time shown. It is a list of facts. It is not a statement that any requirement is met.";
    public static readonly string[] ClaimWords = ["compliant", "passed", "approved", "certified as meeting"];
    public const string KeyInvalid = "protection_key_invalid";
    public const string PassphraseShort = "passphrase_too_short";
    public const string KeyAmbiguous = "protection_key_ambiguous";
    public const string NotProtectable = "export_not_protectable";
    public const string ToleranceInvalid = "clock_tolerance_invalid";
    public const string IntervalInvalid = "clock_interval_invalid";
    public const string ProviderUnknown = "clock_provider_unknown";
    public const string Blocked = "pack_switch_blocked";
    public const string PackNotActive = "pack_not_active";
    public const string StalenessInvalid = "staleness_limit_invalid";
    public const string DriftNotice = "clock_drift";

    // ------------------------------------------------------------------------------------------- generic

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) => R9Calc.AuditAsync(fx, org, action, entity);

    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | ' ORDER BY seq), '') FROM audit.audit_event WHERE action = @a",
            ("a", action)));

    public static Task<long> RowsAsync(TestDatabase fx, Guid org, string table, string where = "true", params (string Name, object? Value)[] p) =>
        fx.CountAsync(org, $"SELECT count(*) FROM app.{table} WHERE {where}", p);

    public static async Task<string> TextAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    public static async Task<string> NotFoundAsync(HttpResponseMessage res, string what) => await Inv.NotFoundBodyAsync(res, what);

    public static async Task SameAsUnknownAsync(ApiClient c, string path, string unknownPath, string what) =>
        Assert.Equal(await NotFoundAsync(await c.GetAsync(unknownPath), "unknown " + what), await NotFoundAsync(await c.GetAsync(path), what));

    /// <summary>The value of <paramref name="snake"/> (or its camelCase form) of a JSON object.</summary>
    public static JsonNode? P(JsonNode? o, string snake)
    {
        if (o is not JsonObject obj) return null;
        if (obj.TryGetPropertyValue(snake, out var v)) return v;
        var parts = snake.Split('_');
        var camel = parts[0] + string.Concat(parts.Skip(1).Select(s => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..]));
        return obj.TryGetPropertyValue(camel, out var w) ? w : null;
    }

    public static string? S(JsonNode? o, string snake) => P(o, snake) is JsonValue v && v.TryGetValue<string>(out var s) ? s : P(o, snake)?.ToJsonString();

    public static long N(JsonNode? o, string snake) => P(o, snake) is JsonValue v ? (v.TryGetValue<long>(out var l) ? l : v.TryGetValue<int>(out var i) ? i : long.Parse(v.ToString(), CultureInfo.InvariantCulture)) : 0;

    public static JsonObject[] Arr(JsonNode? o, string snake) => (P(o, snake) as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];

    public static JsonObject Parse(string text) => (JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text) as JsonObject) ?? [];

    /// <summary>The database clock now (clock_timestamp(), UTC): the instant every PEN-51 offset and PEN-53 as_of is measured against.</summary>
    public static async Task<DateTimeOffset> DbNowAsync(TestDatabase fx)
    {
        await using var c = await fx.OpenAsync(DbRole.Owner);
        return new DateTimeOffset(DateTime.SpecifyKind(await Sql.ScalarAsync<DateTime>(c, "SELECT clock_timestamp() AT TIME ZONE 'UTC'"), DateTimeKind.Utc));
    }

    public static async Task<Guid> PackIdAsync(TestDatabase fx, string code)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        return await Sql.ScalarAsync<Guid>(owner, "SELECT id FROM platform.pack WHERE code = @c", ("c", code));
    }

    /// <summary>A third site of the organization (America/Chicago).</summary>
    public static async Task<Guid> SiteAsync(TestDatabase fx, R9Calc.Ctx x, string name, string code)
    {
        var site = await fx.CreateSiteAsync(x.Org, name, code);
        await R1b.SetSiteZoneSqlAsync(fx, site, Chicago);
        return site;
    }

    // ------------------------------------------------------------------------------------------- Worker jobs with the QA configuration (T5, T6)

    private sealed class HostClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    private static readonly object Gate = new();
    private static ServiceProvider? _jobs;
    private static IConfigurationRoot? _config;

    public static string ReleaseFile => Path.Combine(TestEnvironment.QaScratch, "r7-release-record.json");

    /// <summary>The QA configuration overlay (Release:RecordFile, Clock:Fake:OffsetMs, Clock:Fake:Throw) over the suite's settings; values can be changed between runs.</summary>
    public static IConfigurationRoot Config
    {
        get
        {
            lock (Gate)
            {
                _config ??= new ConfigurationBuilder().AddConfiguration(TestEnvironment.Configuration()).AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Release:RecordFile"] = ReleaseFile, ["Clock:Fake:OffsetMs"] = "0", ["Clock:Fake:Throw"] = "false",
                    // Run 9 R6-FIX (disclosed amendment, register K745): R7-2 registers the fake provider only behind Clock:Fake:Enabled (G3)
                    ["Clock:Fake:Enabled"] = "true",
                }).Build();
                return _config;
            }
        }
    }

    /// <summary>The Worker services of R7 (the mutable clock of R9Clk, the QA configuration as IConfiguration).</summary>
    public static ServiceProvider JobServices
    {
        get
        {
            lock (Gate)
            {
                if (_jobs is not null) return _jobs;
                var cfg = Config;
                var services = new ServiceCollection();
                services.AddLogging();
                services.AddSingleton<IConfiguration>(cfg);
                var problems = services.AddWrenchwell(cfg, "wrenchwell-tests-run9-r7");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IClock>(new HostClock());
                services.AddSingleton<IConfiguration>(cfg);
                _jobs = services.BuildServiceProvider();
                return _jobs;
            }
        }
    }

    public static void SetFake(int offsetMs, bool fail = false)
    {
        Config["Clock:Fake:OffsetMs"] = offsetMs.ToString(CultureInfo.InvariantCulture);
        Config["Clock:Fake:Throw"] = fail ? "true" : "false";
    }

    /// <summary>Runs the Worker job <paramref name="name"/> for one organization (the clock is NOT moved), <paramref name="times"/> concurrent invocations; force when the job has the 4-argument form.</summary>
    public static async Task JobAsync(string name, Guid org, int times = 1, bool force = true)
    {
        var type = JobType(name);
        Assert.True(type is not null, $"the Worker job {name} does not exist yet (Run 9 R7: Wrenchwell.Hosting, one line in OrganizationJobs.RunCycleAsync)");
        var forced = type!.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken), typeof(bool)]);
        var plain = type.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]);
        Assert.True(forced is not null || plain is not null, $"{name} has a static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken[, bool force])");
        var scopes = JobServices.GetRequiredService<IServiceScopeFactory>();
        var m = force && forced is not null ? forced : plain ?? forced!;
        object[] args = m.GetParameters().Length == 4 ? [scopes, org, CancellationToken.None, force] : [scopes, org, CancellationToken.None];
        await Task.WhenAll(Enumerable.Range(0, times).Select(_ => Task.Run(() => (Task)m.Invoke(null, args)!)));
    }

    public static Task ReleaseJobAsync(Guid org, int times = 1) => JobAsync("ReleaseRecordJobs", org, times, force: false);

    /// <summary>One clock check (forced past the interval gate) with the host clock at the database clock plus <paramref name="hostAheadMs"/>.</summary>
    public static async Task ClockJobAsync(TestDatabase fx, Guid org, int hostAheadMs)
    {
        Now = (await DbNowAsync(fx)).AddMilliseconds(hostAheadMs);
        await JobAsync("ClockHealthJobs", org);
    }

    /// <summary>The queued background jobs of <paramref name="org"/> on the R7 services (mutable clock).</summary>
    public static async Task RunQueueAsync(Guid org)
    {
        await using var scope = JobServices.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrganizationJobs>().RunQueuedAsync(org, CancellationToken.None);
    }

    // ------------------------------------------------------------------------------------------- release record source (T5)

    private static readonly Lazy<string[]> MigrationIds = new(() =>
        [.. typeof(SystemSeeder).Assembly.GetTypes().SelectMany(t => t.GetCustomAttributes(false)).Where(a => a.GetType().Name.StartsWith("Migration", StringComparison.Ordinal))
            .Select(a => a.GetType().GetProperties().Select(p => p.GetValue(a) as string).FirstOrDefault(v => v is not null && v.Length > 8 && char.IsAsciiDigit(v[0])))
            .OfType<string>().Order(StringComparer.Ordinal)]);

    /// <summary>The first <paramref name="n"/> real migration ids ([Migration] attributes of Wrenchwell.Data), so migrations_applied can pass.</summary>
    public static string[] RealMigrationIds(int n)
    {
        var ids = MigrationIds.Value;
        Assert.True(ids.Length >= n, $"the [Migration] ids of Wrenchwell.Data are readable (found {ids.Length})");
        return ids.Take(n).ToArray();
    }

    /// <summary>Writes the QA release record file (the Release:RecordFile seam) for the next ReleaseRecordJobs run.</summary>
    public static async Task WriteReleaseAsync(string version, string releasedOn, int changes, string[] migrations, string? marker = null)
    {
        var body = new JsonObject
        {
            ["version"] = version, ["released_on"] = releasedOn, ["build"] = "qa-" + version,
            ["change_list"] = new JsonArray([.. Enumerable.Range(1, changes).Select(i => (JsonNode)new JsonObject { ["id"] = $"QA-{i}", ["summary"] = $"{marker ?? "QA change"} {i} of {version}" })]),
            ["migration_list"] = new JsonArray([.. migrations.Select(m => (JsonNode)JsonValue.Create(m)!)]),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(ReleaseFile)!);
        await File.WriteAllTextAsync(ReleaseFile, body.ToJsonString());
    }

    private static readonly SemaphoreSlim UpgradeGate = new(1, 1);

    /// <summary>The ops upgrade log row from <paramref name="from"/> to <paramref name="to"/> (installation wide, as ww_owner; once per pair), finished at <paramref name="finished"/>.</summary>
    public static async Task UpgradeRecordAsync(TestDatabase fx, string from, string to, DateTimeOffset finished, string outcome = "succeeded")
    {
        await UpgradeGate.WaitAsync();
        try
        {
            await using var owner = await fx.OpenAsync(DbRole.Operator); // M002: the ops tables force RLS with a ww_operator-only policy
            if (await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM platform.upgrade_record WHERE from_version = @f AND to_version = @t AND notes = 'QA R7 upgrade'", ("f", from), ("t", to)) > 0) return;
            var backup = Guid.CreateVersion7();
            await Sql.ExecAsync(owner, """
                INSERT INTO platform.backup_restore_record (org_id, id, kind, scope, started_at, finished_at, outcome, content_checksum, includes_files_and_audit, performed_by, created_by, updated_by)
                VALUES (NULL, @b, 'backup', 'installation', @s, @e, 'succeeded', NULL, true, 'QA operator', @a, @a)
                """, ("b", backup), ("s", finished.AddMinutes(-30).UtcDateTime), ("e", finished.AddMinutes(-20).UtcDateTime), ("a", SystemActor.Id));
            await Sql.ExecAsync(owner, """
                INSERT INTO platform.upgrade_record (id, from_version, to_version, started_at, finished_at, backup_record_id, outcome, performed_by, notes, created_by, updated_by)
                VALUES (uuidv7(), @f, @t, @s, @e, @b, @o, 'QA operator', 'QA R7 upgrade', @a, @a)
                """, ("f", from), ("t", to), ("s", finished.AddMinutes(-15).UtcDateTime), ("e", finished.UtcDateTime), ("b", backup), ("o", outcome), ("a", SystemActor.Id));
        }
        finally
        {
            UpgradeGate.Release();
        }
    }

    /// <summary>An organization with release record 1.0.0 (install) and then 1.1.0 (upgrade from 1.0.0 on 2027-01-18, succeeded), a clean clock check first.</summary>
    public static async Task<R9Calc.Ctx> UpgradedOrgAsync(TestDatabase fx, string key, string marker, int workers = 1)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        await ClockJobAsync(fx, x.Org, 0);
        await WriteReleaseAsync("1.0.0", "2027-01-04", 1, RealMigrationIds(3), marker);
        Now = Utc(2027, 1, 5, 6);
        await ReleaseJobAsync(x.Org);
        await UpgradeRecordAsync(fx, "1.0.0", "1.1.0", Utc(2027, 1, 18, 5, 30));
        await WriteReleaseAsync("1.1.0", "2027-01-18", 3, RealMigrationIds(5), marker);
        Now = Utc(2027, 1, 18, 6);
        await ReleaseJobAsync(x.Org, workers);
        return x;
    }

    public static async Task<JsonObject[]> ReleasesAsync(ApiClient c) => Arr(await R9Calc.OkAsync(await c.GetAsync(Releases), "GET /about/releases"), "releases");

    public static async Task<JsonObject[]> ChecksAsync(ApiClient c) => Arr(await R9Calc.OkAsync(await c.GetAsync(InstallChecks), "GET /about/install-checks"), "results");

    public static JsonObject? Check(JsonObject result, string code) => Arr(result, "checks").FirstOrDefault(k => S(k, "code") == code);

    // ------------------------------------------------------------------------------------------- clock health (T6)

    public static Task<HttpResponseMessage> PutClockSettingsAsync(ApiClient c, int tolerance, int interval, string provider) =>
        c.PutAsync(ClockSettings, new { toleranceSeconds = tolerance, checkIntervalMinutes = interval, provider });

    public static async Task<JsonObject> ClockViewAsync(ApiClient c) => await R9Calc.OkAsync(await c.GetAsync(ClockHealth), "GET /platform/clock-health");

    /// <summary>"outcome|check_basis|host_offset_ms|provider_offset_ms|tolerance_ms|episode_id|notified" rows of app.clock_check, oldest first.</summary>
    public static Task<List<string>> ClockRowsAsync(TestDatabase fx, Guid org) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT outcome || '|' || check_basis || '|' || coalesce(host_offset_ms::text, '') || '|' || coalesce(provider_offset_ms::text, '') || '|' || tolerance_ms::text
                   || '|' || coalesce(episode_id::text, '') || '|' || notified::text
            FROM app.clock_check ORDER BY checked_at, id
            """));

    // ------------------------------------------------------------------------------------------- cover sheet (T3)

    public const string CoverPack = "test_pack_cover";
    public const string CertType = "test_pack_cover_certificate";
    public const string RegType = "test_pack_cover_registration";
    public const string BrakeType = "test_pack_cover_brake";

    private static string RecordType(string code, string name, string dateField) => $$"""
        { "code": "{{code}}", "name": "{{name}}", "module": "records", "table": "app.pack_record", "event": "closed", "purge": false, "regulated": false,
          "pack_code": "test_pack_cover", "signature_level": "simple",
          "fields_schema": [ { "code": "{{dateField}}", "label": "Dated", "kind": "date", "required": true }, { "code": "valid_through", "label": "Valid through", "kind": "date", "required": false } ],
          "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ] }
        """;

    private static string Item(string recordType, string code, string label, string kind, string sourceType, string foundOn, bool needs, int sort) => $$"""
        { "record_type": "{{recordType}}", "item_code": "{{code}}", "label": "{{label}}", "item_kind": "{{kind}}", "needs_valid_through": {{(needs ? "true" : "false")}}, "sort_order": {{sort}},
          "source_ref": { "record_type": "{{sourceType}}", "found_on_field": "{{foundOn}}", "valid_through_field": "valid_through" } }
        """;

    private static string WorkOrderItems() =>
        string.Join(",\n", Enumerable.Range(1, 12).Select(i => Item("work_order", $"wo_item_{i:00}", $"Work order paper {i}", "record", BrakeType, "performed_on", true, i)));

    /// <summary>T3: the Fleet fixture pack (record types and the required-items lists of assets and work orders).</summary>
    public static readonly string CoverManifest = $$"""
        {
          "pack_code": "test_pack_cover", "version": "1", "effective_from": "2027-01-04", "citation": "Test source (QA fixture pack, cover sheet)",
          "record_types": [ {{RecordType(CertType, "Annual inspection certificate (QA)", "issued_on")}}, {{RecordType(RegType, "Registration document (QA)", "issued_on")}},
                            {{RecordType(BrakeType, "Brake inspection record (QA)", "performed_on")}} ],
          "packet_required_items": [
            {{Item("asset", "annual_inspection_certificate", "Annual inspection certificate", "record", CertType, "issued_on", true, 1)}},
            {{Item("asset", "registration_document", "Registration document", "record", RegType, "issued_on", true, 2)}},
            {{Item("asset", "brake_inspection", "Brake inspection record", "record", BrakeType, "performed_on", true, 3)}},
            {{WorkOrderItems()}}
          ]
        }
        """;

    /// <summary>A pack whose list names an unknown item kind (PEN-48-AC2): refused, no row.</summary>
    public static readonly string BadKindManifest = """
        {
          "pack_code": "test_pack_cover_bad", "version": "1", "effective_from": "2027-01-04", "citation": "Test source (QA fixture pack, bad cover)",
          "record_types": [],
          "packet_required_items": [
            { "record_type": "asset", "item_code": "photos", "label": "Photo roll", "item_kind": "photo_roll", "needs_valid_through": false, "sort_order": 1,
              "source_ref": { "record_type": "asset" } }
          ]
        }
        """;

    /// <summary>T3: the cover fixture pack registered and switched on for the organization (at <see cref="R9Clk.Now"/>).</summary>
    public static async Task CoverPackOnAsync(TestDatabase fx, R9Calc.Ctx x)
    {
        Assert.True(await R3Sig.ExtraPackAsync(fx, CoverPack, CoverManifest), "the cover fixture pack content is accepted (record types and packet_required_items, T3)");
        await R9Calc.OkAsync(await R3Sig.SwitchPackAsync(x.AdminA, CoverPack, "on"), "switch test_pack_cover on");
    }

    public static async Task<Guid> CoverRecordAsync(R9Calc.Ctx x, string type, Guid asset, string dateField, string date, string? validThrough, string title) =>
        R9Calc.Id(await R2Pack.CreateOkAsync(x.AdminA, R2Pack.RecordBody(type, x.South, title,
            new Dictionary<string, object?> { [dateField] = date, ["valid_through"] = validThrough }, asset: asset), "create " + title));

    public static Dictionary<string, object?> PacketBody(string entityType, Guid id, bool? cover = null) => new()
    {
        ["kind"] = "record_packet", ["entityType"] = entityType, ["entityId"] = id, ["formats"] = new[] { "readable", "electronic" }, ["deliveredTo"] = null, ["cover"] = cover,
    };

    public static Task<HttpResponseMessage> RequestPacketAsync(ApiClient c, string entityType, Guid id, bool? cover = null, string? op = null) =>
        R9Calc.OpPostAsync(c, Exports, PacketBody(entityType, id, cover), op);

    /// <summary>Requests a packet, runs the queue (bounded), and answers (id, elapsed, the job view, the ZIP entries or null when it did not get ready).</summary>
    public static async Task<(Guid Id, TimeSpan Elapsed, JsonObject Job, Dictionary<string, byte[]>? Zip)> PacketAsync(R9Calc.Ctx x, ApiClient c, string entityType, Guid id, bool? cover = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var packet = R9Calc.Id(await R9Calc.OkAsync(await RequestPacketAsync(c, entityType, id, cover), $"request a {entityType} packet"));
        JsonObject job = [];
        for (var i = 0; i < 6; i++)
        {
            await RunQueueAsync(x.Org);
            job = await R9Calc.OkAsync(await c.GetAsync($"{Exports}/{packet}"), "GET packet");
            if (Run6.R4Fix.IsReady(job) || Run6.R4Fix.IsFailed(job)) break;
        }

        watch.Stop();
        if (!Run6.R4Fix.IsReady(job)) return (packet, watch.Elapsed, job, null);
        var res = await c.GetAsync($"{Exports}/{packet}/file");
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"packet file: 200, got {(int)res.StatusCode}");
        return (packet, watch.Elapsed, job, await Run6.R4Fix.UnzipAsync(bytes));
    }

    public static JsonObject? Json(Dictionary<string, byte[]> zip, string name) =>
        zip.TryGetValue(name, out var b) ? JsonNode.Parse(Encoding.UTF8.GetString(b)) as JsonObject : null;

    public static JsonObject? CoverItem(JsonNode? cover, string code) => Arr(cover, "items").FirstOrDefault(i => S(i, "item_code") == code);

    /// <summary>The text of the first h2 of the packet's index.html.</summary>
    public static string FirstSection(Dictionary<string, byte[]> zip)
    {
        var html = Encoding.UTF8.GetString(zip["index.html"]);
        var m = System.Text.RegularExpressions.Regex.Match(html, @"(?is)<h2[^>]*>(.*?)</h2>");
        return m.Success ? m.Groups[1].Value : string.Empty;
    }

    // ------------------------------------------------------------------------------------------- export protection (T4)

    public static readonly byte[] Key0To31 = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];
    public const string Key0To31B64 = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    public static Task<HttpResponseMessage> ProtectAsync(ApiClient c, Guid export, string? keyB64 = null, string? passphrase = null) =>
        c.PostAsync($"{Exports}/{export}/protected-file", new Dictionary<string, object?> { ["keyB64"] = keyB64, ["passphrase"] = passphrase });

    /// <summary>A completed tenant complete export of the organization (queued, run on the R7 services); its id.</summary>
    public static async Task<Guid> TenantExportAsync(R9Calc.Ctx x)
    {
        var id = R9Calc.Id(await R9Calc.OkAsync(await x.AdminA.PostAsync(Exports, new { kind = "tenant_full", formats = new[] { "electronic" } }), "request a tenant export"));
        await RunQueueAsync(x.Org);
        var view = await R9Calc.OkAsync(await x.AdminA.GetAsync($"{Exports}/{id}"), "GET export");
        Assert.True(view["completedAt"] is not null, "the tenant export completed: " + view.ToJsonString());
        return id;
    }

    public static async Task<byte[]> StoredZipAsync(ApiClient c, Guid export)
    {
        var res = await c.GetAsync($"{Exports}/{export}/download");
        if (res.StatusCode != HttpStatusCode.OK) res = await c.GetAsync($"{Exports}/{export}/file");
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"the stored export ZIP: {(int)res.StatusCode}");
        return bytes;
    }

    public static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    /// <summary>The parsed .wwenc file (T4 layout).</summary>
    public sealed record Envelope(byte[] Header, byte Kdf, int Iterations, byte[] Salt, byte[] NoncePrefix, int FrameSize, List<byte[]> Frames)
    {
        public const int HeaderLength = 39;

        public static Envelope Parse(byte[] file)
        {
            Assert.True(file.Length >= HeaderLength + 16, $"a .wwenc file of at least {HeaderLength + 16} bytes (got {file.Length})");
            Assert.Equal("WWENC1", Encoding.ASCII.GetString(file, 0, 6));
            var header = file[..HeaderLength];
            var kdf = file[6];
            var iterations = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(7, 4));
            var salt = file[11..27];
            var prefix = file[27..35];
            var frameSize = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(35, 4));
            Assert.True(frameSize > 0, "a frame size");
            var frames = new List<byte[]>();
            for (var pos = HeaderLength; pos < file.Length;)
            {
                var n = Math.Min(frameSize + 16, file.Length - pos);
                frames.Add(file[pos..(pos + n)]);
                pos += n;
            }

            return new Envelope(header, kdf, iterations, salt, prefix, frameSize, frames);
        }

        public byte[] Bytes() => [.. Header, .. Frames.SelectMany(f => f)];

        public Envelope WithFrames(List<byte[]> frames) => this with { Frames = frames };
    }

    public static byte[] Material(Envelope e, byte[]? key, string? passphrase) =>
        passphrase is null ? key! : Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), e.Salt, e.Iterations, HashAlgorithmName.SHA256, 32);

    public static byte[] EncKey(Envelope e, byte[] material) => HKDF.DeriveKey(HashAlgorithmName.SHA256, material, 32, e.Salt, Encoding.ASCII.GetBytes("wrenchwell-export-v1"));

    public static byte[] MacKey(Envelope e, byte[] material) => HKDF.DeriveKey(HashAlgorithmName.SHA256, material, 32, e.Salt, Encoding.ASCII.GetBytes("wrenchwell-manifest-v1"));

    /// <summary>Decrypts frame by frame; stops at the first frame that fails authentication (its index), returning only the frames before it.</summary>
    public static (byte[] Plain, int? FailedAt) Decrypt(Envelope e, byte[] encKey)
    {
        var headerHash = SHA256.HashData(e.Header);
        using var aes = new AesGcm(encKey, 16);
        using var plain = new MemoryStream();
        for (var i = 0; i < e.Frames.Count; i++)
        {
            var frame = e.Frames[i];
            if (frame.Length < 16) return (plain.ToArray(), i);
            var nonce = new byte[12];
            e.NoncePrefix.CopyTo(nonce, 0);
            BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8), (uint)i);
            var aad = new byte[32 + 4 + 1];
            headerHash.CopyTo(aad, 0);
            BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(32), (uint)i);
            aad[36] = (byte)(i == e.Frames.Count - 1 ? 1 : 0);
            var cipher = frame[..^16];
            var tag = frame[^16..];
            var output = new byte[cipher.Length];
            try
            {
                aes.Decrypt(nonce, cipher, tag, output, aad);
            }
            catch (AuthenticationTagMismatchException)
            {
                return (plain.ToArray(), i);
            }

            plain.Write(output);
        }

        return (plain.ToArray(), null);
    }

    /// <summary>The inner (stored) ZIP and manifest.sig of a decrypted outer container.</summary>
    public static async Task<(byte[] Zip, string Sig)> OuterAsync(byte[] plain)
    {
        var outer = await Run6.R4Fix.UnzipAsync(plain);
        var zip = outer.FirstOrDefault(kv => kv.Key.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        Assert.True(zip.Value is not null, "the outer container holds the stored ZIP: " + string.Join(", ", outer.Keys));
        Assert.True(outer.ContainsKey("manifest.sig"), "the outer container holds manifest.sig: " + string.Join(", ", outer.Keys));
        return (zip.Value!, Encoding.ASCII.GetString(outer["manifest.sig"]).Trim());
    }

    public static async Task<byte[]> ManifestOfAsync(byte[] zip)
    {
        var entries = await Run6.R4Fix.UnzipAsync(zip);
        Assert.True(entries.ContainsKey("manifest.json"), "the stored ZIP has a root manifest.json");
        return entries["manifest.json"];
    }

    // ------------------------------------------------------------------------------------------- pack switch (T7)

    public static async Task<JsonObject> PackViewAsync(ApiClient admin, string code)
    {
        var list = await R9Calc.ListAsync(admin, ApiV1 + "/packs/switches");
        var p = list.SingleOrDefault(r => (string?)r["code"] == code);
        Assert.True(p is not null, $"{code} is listed by GET /packs/switches");
        return p!;
    }

    public static Task<HttpResponseMessage> SwitchAsync(ApiClient c, Guid packId, string state, Guid? site = null, string reason = "pilot ended") =>
        c.PostAsync($"{Packs}/{packId}/switch", new { scope = site is null ? "organization" : "site", siteId = site, state, reason });

    public static Task<HttpResponseMessage> PreviewAsync(ApiClient c, Guid packId, Guid? site = null) =>
        c.GetAsync($"{Packs}/{packId}/switch-blockers" + (site is { } s ? $"?siteId={s}&site_id={s}" : string.Empty));

    public static Task<List<string>> SwitchRowsAsync(TestDatabase fx, Guid org, Guid packId) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT id::text || '|' || coalesce(site_id::text, '') || '|' || state || '|' || coalesce(effective_to::text, '') FROM app.pack_switch WHERE pack_id = @p ORDER BY effective_from, id
            """, ("p", packId)));

    public static long Count(JsonNode? body, string kind) => N(P(body, "counts"), kind);

    /// <summary>A permit template of the pack (pack_id stamped as the superuser) with a published version without slots (a permit is current at once); (template, version).</summary>
    public static async Task<(Guid Template, Guid Version)> PackPermitTemplateAsync(TestDatabase fx, R9Calc.Ctx x, string packCode, string name = "Hot work (QA R7)")
    {
        var (template, _) = await R5.TemplateAsync(x.AdminA, name);
        var version = await R5.PublishedVersionAsync(x.AdminA, template, R5.VersionBody(480));
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("UPDATE app.permit_template SET pack_id = (SELECT id FROM platform.pack WHERE code = @c), row_version = row_version + 1 WHERE id = @t", ("c", packCode), ("t", template)));
        return (template, version);
    }

    public static async Task<Guid> OpenPermitAsync(ApiClient c, Guid version, Guid asset, string number) =>
        R9Calc.Id(await R9Calc.OkAsync(await R5.SubjectPermitAsync(c, version, "asset", asset, number), "open permit " + number));

    /// <summary>A running regulated clock of the pack on a new work order at <paramref name="site"/> (clock_template.pack_id stamped as the superuser, T7); (order, clock).</summary>
    public static async Task<(Guid Order, Guid Clock)> PackClockAsync(TestDatabase fx, R9Calc.Ctx x, string packCode, Guid site)
    {
        var template = R9Calc.Id(await TemplateAsync(x.AdminA, Version(30), regulated: true));
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("UPDATE app.clock_template SET pack_id = (SELECT id FROM platform.pack WHERE code = @c), row_version = row_version + 1 WHERE id = @t", ("c", packCode), ("t", template)));
        var wo = await OrderAsync(fx, x, site, "Refrigerant leak repair (QA R7)");
        var clock = R9Calc.Id(await StartOkAsync(x.AdminA, wo, template, Now.AddHours(-1)));
        return (wo, clock);
    }

    /// <summary>An open hold of the pack on <paramref name="asset"/> (hold.pack_code stamped as the superuser; reason without clearance rule, so a restore clears it).</summary>
    public static async Task<Guid> PackHoldAsync(TestDatabase fx, R9Calc.Ctx x, string packCode, Guid asset, string note = "Sprinkler riser closed (QA R7)")
    {
        var reason = await R5.ListValueAsync(fx, x, "Hold reason", R5.Sprinkler, "Sprinkler impairment");
        var hold = await R5.HoldAsync(x.AdminA, R5.HoldBody("asset", asset, reason, note));
        Assert.Equal(1, await fx.SuperExecAsync("UPDATE app.hold SET pack_code = @c, row_version = row_version + 1 WHERE id = @h", ("c", packCode), ("h", hold)));
        return hold;
    }

    /// <summary>A slotted test_pack record at South with slot 1 unsigned (a pending signature of test_pack).</summary>
    public static async Task<Guid> PendingSignatureAsync(TestDatabase fx, R9Calc.Ctx x, string title = "CA-R7 pending")
    {
        var signer = await R3Sig.SignerAsync(fx, x, "Pat");
        return await R3Sig.SlottedAsync(signer.Client, x, title);
    }

    /// <summary>Set-up only (never asserted): the record is closed (the slotted close path needs every slot signed).</summary>
    public static Task CloseRecordBySqlAsync(TestDatabase fx, Guid record) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET status = 'closed', closed_at = now(), closed_by = created_by, row_version = row_version + 1 WHERE id = @r", ("r", record));

    // ------------------------------------------------------------------------------------------- hold status (T8)

    public static JsonObject Subject(JsonObject body) => P(body, "status") is not null ? body : Arr(body, "subjects").FirstOrDefault() ?? [];

    public static JsonObject? SubjectOf(JsonObject list, Guid id) => Arr(list, "subjects").FirstOrDefault(s => S(s, "subject_id") == id.ToString());

    public static Task<HttpResponseMessage> PutStalenessAsync(ApiClient c, int minutes) => c.PutAsync(HoldStatusSettings, new { stalenessLimitMinutes = minutes });

    public static DateTimeOffset At(JsonNode? n) => DateTimeOffset.Parse(n!.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}
