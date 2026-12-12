using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1c QA helpers (pack record foundation services: links, entries, new field kinds, required at certify, lock on signing, the approve
/// verb, template restriction; the person-only guard; verbs and role templates; the exception claim; SAF-18, SAF-23, SAF-24; Addendum S5, S10,
/// S22, S27, S31, S42; forks F500 to F506, F522, F537, F543), written red first. Synthetic data only. Reuses R12Pack (loader, fixtures, switch),
/// R2Pack (records, persons, assets), R3Sig (slot signing, services driven directly), R5 (documents) and R9Clk (ONE mutable clock). QA seams
/// assumed (each lives here once; the Developer honours them or raises them):
/// E1. Fixture: record_ext.pack.json (a fresh family pack per organization, loaded through IPackContentLoader, switched on for the organization).
///     "&lt;pack&gt;_exception" is regulated with layout 1: fields summary (text, required), c1, c2 (bool, required_at certify), decider, reviewer
///     (user_ref, required_at certify), observed_at (datetime), manual (document_ref), equipment (asset_ref), withdrawn (bool); entry kinds point
///     (unique_field code, not post_lock; active -&gt; withdrawn) and follow_up (post_lock); statuses open, reviewed (requires_verb approve),
///     closed; lock_on_signing; slot_signers {1 decider, 2 reviewer}; two required signature_slot_rules (meanings decided, reviewed; slot 2
///     excludes the earlier signer); warning rule incident_on_asset on the fixture incident type. "&lt;pack&gt;_incident" stands in for the R6
///     safety_incident (SAF-18a): fields incident_type, occurred_on, details. "&lt;pack&gt;_restricted" and "&lt;pack&gt;_coordinated" carry
///     restrict_to_templates [authorized_employee] and [safety_coordinator] (the shipped role templates). The legacy keys signature_meanings and
///     signature_slot_rules ride the new file shape (F563) and are materialized at switch-on as today.
/// E2. Links: POST /pack-records/{id}/links {linkKind, targetId, targetRevisionNo?, role?} (X-Client-Operation-Id) answers 201 the link {id,
///     linkKind, targetId, targetRevisionNo, role, createdAt, createdBy, endedAt, endedBy, endedReason}; GET .../links answers {items} (open and
///     ended); POST .../links/{linkId}/end {reason} (3 to 500) answers 200 the ended link; a second end is 409. An open link of the same record,
///     kind and target is 409 link_exists. A target id that does not exist in the caller's organization answers 404 with the SAME body as a random
///     id (another organization's id is never an oracle). Audit records.packlink.added / records.packlink.ended (F500) naming the link id
///     (entity_id) and the record (pack_record_id in new_value).
/// E3. Entries: POST /pack-records/{id}/entries {entryKind, fields{} (values as JSON strings, as record fields), occurredAt?, refEntryId?}
///     (X-Client-Operation-Id) answers 201 the entry {id, entryKind, seq, fields, status, actorUserId, occurredAt, recordedAt, postLock}; GET
///     .../entries answers {items} by seq; PATCH .../entries/{entryId}/status {status, reason, occurredAt?} answers 200 the entry. A body that
///     carries fields on the status route is 422 entry_immutable. A second active entry of the same kind with the same unique_field value is 422
///     entry_duplicate. A transition the layout does not list is 422 status_invalid (the existing pack record code, QA naming). On a locked
///     parent an entry of a kind that is not post_lock is 409 record_locked (insert and status change); on a closed (not locked) parent 409
///     record_sealed. recorded_at is the database clock; a client recordedAt is ignored. Audit records.packentry.added /
///     records.packentry.status_changed (entry_kind in the payload; F504 as the kickoff names it).
/// E4. Lock on signing (F501): the slot signing route POST /pack-records/{id}/signatures (R3Sig Q2) locks the record at its last required slot
///     in the signature's transaction: status locked, locked_at (database clock), locked_by_signature_id (that signature), closed_at,
///     sealed_regulated; one records.packrecord.locked. The record view adds lockedAt (R1 spec 5). A slot whose layout names a slot_signers
///     field is signed only by the user in that field: anyone else 403 not_slot_signer. The final signature first checks the required_at certify
///     fields: 422 required_fields_missing "Complete these answers before the final signature: c7." with the codes (F503). After the lock a
///     PATCH is 409 record_locked "This record is signed and locked. Add an addendum with a reason instead of editing it." and writes no audit
///     row; an addendum (existing route, pack_records.edit) is accepted; reopen is 409 record_sealed_regulated. A second signature of a signed
///     slot keeps the existing 409 signature_already_signed (Run 9 code; the entries' slot_already_signed is the same refusal).
/// E5. The person-only guard (F502, F522): for a pack record type that has a Run 12 layout and is regulated, and for a document of a regulated
///     document kind (app.document.document_kind_code naming a document_kinds item with regulated true), every non-person attempt is refused
///     403 regulated_action_person_only "Only a person can do this on a regulated safety record." with exactly ONE audit row in its own unit:
///     records.regulatedaction.refused (actor_kind column = the actor's kind; new_value carries actor_kind, source, action, subject_kind and
///     reason human_only), and no other audit row for the attempt. Run 9 types without a layout keep their existing refusal
///     (pack_record_actor_not_allowed, signature_human_only), so the Run 9 suites are unchanged.
/// E6. Role templates (S22): GET /role-templates (roles.view) answers {items} of the templates of the packs on for the organization, each {code,
///     label, family, perSite, grants[{area, verb}], instances[{roleId, userId, siteId, reason, createdAt}]} (instances of the caller's
///     organization only); POST /role-templates/{code}/instances {userId, siteId, reason} (roles.administer, X-Client-Operation-Id) answers 201
///     {roleId, templateCode, userId, siteId}: an app.role row with template_code and the template's grants as role_permission rows, and one
///     role_assignment of the user limited to that one site (grant_reason = reason); audit access.roletemplate.instantiated naming template,
///     user, site and reason. An unknown template, user or site, or another organization's user, answers 404 with the unknown-id body.
/// E7. Time: R9Clk.Now drives the API (IClock) at the entries' fixed 2027 dates; regulated timestamps (recorded_at, locked_at, signed_at) are the
///     database clock (the real time of the test database), so they are compared with clock_timestamp() (120 seconds, the M111 tolerance),
///     never with R9Clk.Now or a client time.
/// </summary>
public static class R12Rec
{
    public const string PackRecords = R2Pack.PackRecords;
    public const string RoleTemplates = R2Pack.V1 + "/role-templates";
    public const string Fixture = "record_ext.pack.json";
    public const string ShippedPack = "safety_energy_control";
    public const string EnergyException = "energy_exception";

    // events (F500, F501, F502, F504; spec 7)
    public const string LinkAdded = "records.packlink.added";
    public const string LinkEnded = "records.packlink.ended";
    public const string EntryAdded = "records.packentry.added";
    public const string EntryStatusChanged = "records.packentry.status_changed";
    public const string Locked = "records.packrecord.locked";
    public const string RegulatedRefused = "records.regulatedaction.refused";
    public const string TemplateInstantiated = "access.roletemplate.instantiated";

    // codes (spec 5, F501, F503)
    public const string PersonOnly = "regulated_action_person_only";
    public const string PersonOnlyText = "Only a person can do this on a regulated safety record.";
    public const string RecordLocked = "record_locked";
    public const string RecordLockedText = "This record is signed and locked. Add an addendum with a reason instead of editing it.";
    public const string RequiredMissing = "required_fields_missing";
    public const string LinkExists = "link_exists";
    public const string EntryDuplicate = "entry_duplicate";
    public const string EntryImmutable = "entry_immutable";
    public const string TemplateRequired = "template_required";
    public const string NotSlotSigner = "not_slot_signer";
    public const string AlreadySigned = "signature_already_signed";

    /// <summary>"2027-03-01 09:00" Chicago (CST, UTC-6): the entries' claim date.</summary>
    public static readonly DateTimeOffset Mar1 = Utc(2027, 3, 1, 15);

    /// <summary>"2027-03-02 09:00" Chicago.</summary>
    public static readonly DateTimeOffset Mar2 = Utc(2027, 3, 2, 15);

    // ------------------------------------------------------------------------------------------- the fixture organization (E1)

    public sealed record Ext(R9Calc.Ctx X, string Pack, Guid PackId, R2Pack.Person Marcus, R2Pack.Person Dana, R2Pack.Person Luis, Guid Asset)
    {
        public string Rt => R12Pack.Rt(Pack);

        public string Incident => Pack + "_incident";

        public string Restricted => Pack + "_restricted";

        public string Coordinated => Pack + "_coordinated";
    }

    /// <summary>
    /// A fresh organization at <paramref name="at"/> (default 2027-03-01 09:00 Chicago) with the fixture pack loaded and switched on for the
    /// organization; Marcus, Dana and Luis hold pack_records view, create, edit and sign at South ("Plant 1"); asset "Hand grinder 12" at South.
    /// </summary>
    public static async Task<Ext> FixtureOrgAsync(TestDatabase fx, string key, DateTimeOffset? at = null)
    {
        var x = await R12Pack.OrgAsync(fx, "rc-" + key, at ?? Mar1);
        var pack = R12Pack.NewCode();
        await R12Pack.LoadedAsync(Fixture, pack);
        var packId = await R12Pack.PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, packId, "on", null, "QA pack record extensions programme starts"), "fixture pack on (organization)");
        var marcus = await R3Sig.SignerAsync(fx, x, "Marcus");
        var dana = await R3Sig.SignerAsync(fx, x, "Dana");
        var luis = await R3Sig.SignerAsync(fx, x, "Luis");
        var asset = await R2Pack.AssetAsync(fx, x, x.South, "Hand grinder 12", "HG");
        return new Ext(x, pack, packId, marcus, dana, luis, asset);
    }

    /// <summary>The fields of a complete exception claim of the fixture type (decider Marcus, reviewer Dana, both answers yes).</summary>
    public static Dictionary<string, object?> ClaimFields(Ext e, Action<Dictionary<string, object?>>? change = null)
    {
        var f = new Dictionary<string, object?>
        {
            ["summary"] = "Hand grinder: one cord and plug under the user's control (QA)", ["c1"] = "true", ["c2"] = "true",
            ["decider"] = e.Marcus.Id.ToString(), ["reviewer"] = e.Dana.Id.ToString(), ["equipment"] = e.Asset.ToString(),
        };
        change?.Invoke(f);
        return f;
    }

    public static Task<HttpResponseMessage> CreateClaimAsync(ApiClient c, Ext e, string title, Dictionary<string, object?>? fields = null, Guid? site = null, string? type = null) =>
        R2Pack.CreateAsync(c, R2Pack.RecordBody(type ?? e.Rt, site ?? e.X.South, title, fields ?? ClaimFields(e), e.Asset));

    public static async Task<Guid> ClaimAsync(ApiClient c, Ext e, string title = "EXC-0001", Dictionary<string, object?>? fields = null) =>
        R9Calc.Id(await R9Calc.OkAsync(await CreateClaimAsync(c, e, title, fields), $"create claim {title}"));

    /// <summary>Marcus signs slot 1 and Dana slot 2 of the claim (Now moved past each signer's last TOTP step by R3Sig).</summary>
    public static async Task<(JsonObject Slot1, JsonObject Slot2)> SignBothAsync(TestDatabase fx, Ext e, Guid record)
    {
        var s1 = await R3Sig.SignOkAsync(fx, e.Marcus, record, 1, what: "Marcus signs slot 1 (decided)");
        var s2 = await R3Sig.SignOkAsync(fx, e.Dana, record, 2, what: "Dana signs slot 2 (reviewed)");
        return (s1, s2);
    }

    // ------------------------------------------------------------------------------------------- the shipped Safety pack

    private static JsonElement ShippedRoot() =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(R12Pack.ShippedFolder, ShippedPack + ".pack.json"))).RootElement.Clone();

    /// <summary>The shipped folder loaded (idempotent: loaded or unchanged); the pack id of safety_energy_control.</summary>
    public static async Task<Guid> ShippedLoadedAsync(TestDatabase fx)
    {
        var report = await R12Pack.Loader().LoadFolderAsync(R12Pack.ShippedFolder);
        Assert.All(report.Files, f => Assert.True(f.Outcome is PackFileOutcome.Loaded or PackFileOutcome.Unchanged, "the shipped Safety content loads: " + R12Pack.Show(f)));
        return await R12Pack.PackIdAsync(fx, ShippedPack);
    }

    /// <summary>The shipped energy control pack switched on at <paramref name="sites"/> (default South) with every notice in force confirmed.</summary>
    public static async Task<Guid> ShippedOnAsync(TestDatabase fx, R9Calc.Ctx x, params Guid[] sites)
    {
        var packId = await ShippedLoadedAsync(fx);
        var root = ShippedRoot();
        object[] confirmations = root.GetProperty("content").TryGetProperty("notices", out var n)
            ? [.. n.EnumerateArray().Select(v => R12Pack.Confirmation(v.GetProperty("code").GetString()!, v.GetProperty("version").GetInt32()))]
            : [];
        foreach (var site in sites.Length == 0 ? [x.South] : sites)
            await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, packId, "on", site, "Plant 1 runs lockout on hand tools and presses", confirmations), "energy control on");
        return packId;
    }

    // ------------------------------------------------------------------------------------------- links (E2)

    public static string LinksPath(Guid record) => $"{PackRecords}/{record}/links";

    public static Task<HttpResponseMessage> LinkAsync(ApiClient c, Guid record, string kind, Guid target, int? revision = null, string? role = null, string? op = null) =>
        R9Calc.OpPostAsync(c, LinksPath(record), new Dictionary<string, object?> { ["linkKind"] = kind, ["targetId"] = target, ["targetRevisionNo"] = revision, ["role"] = role }, op);

    public static Task<HttpResponseMessage> EndLinkAsync(ApiClient c, Guid record, Guid link, string? reason) =>
        R9Calc.OpPostAsync(c, $"{LinksPath(record)}/{link}/end", new Dictionary<string, object?> { ["reason"] = reason });

    public static Task<JsonObject[]> LinksAsync(ApiClient c, Guid record) => R9Calc.ListAsync(c, LinksPath(record));

    // ------------------------------------------------------------------------------------------- entries (E3)

    public static string EntriesPath(Guid record) => $"{PackRecords}/{record}/entries";

    public static Dictionary<string, object?> EntryBody(string kind, Dictionary<string, object?> fields, DateTimeOffset? occurredAt = null, Guid? refEntry = null) => new()
    {
        ["entryKind"] = kind, ["fields"] = fields, ["occurredAt"] = occurredAt, ["refEntryId"] = refEntry,
    };

    public static Task<HttpResponseMessage> EntryAsync(ApiClient c, Guid record, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, EntriesPath(record), body, op);

    public static Task<HttpResponseMessage> PointAsync(ApiClient c, Guid record, string code, string energy = "electrical") =>
        EntryAsync(c, record, EntryBody("point", new() { ["code"] = code, ["energy_type"] = energy }, Now.AddMinutes(-30)));

    public static Task<HttpResponseMessage> EntryStatusAsync(ApiClient c, Guid record, Guid entry, object body) => c.SendAsync(HttpMethod.Patch, $"{EntriesPath(record)}/{entry}/status", body);

    public static Task<JsonObject[]> EntriesAsync(ApiClient c, Guid record) => R9Calc.ListAsync(c, EntriesPath(record));

    // ------------------------------------------------------------------------------------------- role templates (E6)

    public static Task<HttpResponseMessage> InstantiateAsync(ApiClient c, string template, Guid user, Guid site, string? reason = "Authorized on LOTO-PRESS-3 on 2027-03-15", string? op = null) =>
        R9Calc.OpPostAsync(c, $"{RoleTemplates}/{template}/instances", new Dictionary<string, object?> { ["userId"] = user, ["siteId"] = site, ["reason"] = reason }, op);

    public static Task<JsonObject[]> TemplatesAsync(ApiClient c) => R9Calc.ListAsync(c, RoleTemplates);

    // ------------------------------------------------------------------------------------------- database truth

    /// <summary>"status|locked_at set|locked_by_signature_id|closed_at set|sealed_regulated" of a pack record (owner context, ww_app).</summary>
    public static async Task<(string Status, DateTimeOffset? LockedAt, Guid? LockedBy, bool Closed, bool Sealed)> LockRowAsync(TestDatabase fx, Guid org, Guid record)
    {
        var row = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT status, coalesce(to_char(locked_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'), ''), coalesce(locked_by_signature_id::text, ''),
                   (closed_at IS NOT NULL)::text, sealed_regulated::text
            FROM app.pack_record WHERE id = @r
            """, ("r", record)));
        Assert.True(row.Count == 1, $"pack record {record} exists");
        var p = row[0].Split('|');
        return (p[0], p[1].Length == 0 ? null : DateTimeOffset.Parse(p[1], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal), p[2].Length == 0 ? null : Guid.Parse(p[2]),
            p[3] == "true", p[4] == "true");
    }

    /// <summary>The database clock now (clock_timestamp()).</summary>
    public static async Task<DateTimeOffset> DbNowAsync(TestDatabase fx)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var utc = await Sql.ScalarAsync<DateTime>(owner, "SELECT clock_timestamp()");
        return new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
    }

    /// <summary>E7: <paramref name="t"/> is within 120 seconds of the database clock instant <paramref name="db"/> and is not <paramref name="notThis"/> (a client or IClock time).</summary>
    public static void IsDbClock(DateTimeOffset? t, DateTimeOffset db, DateTimeOffset notThis, string what)
    {
        Assert.True(t is not null, $"{what} is set");
        Assert.True(Math.Abs((t!.Value - db).TotalSeconds) <= 120, $"{what} {t:o} is the database clock (now {db:o}), not the API clock or a client time");
        Assert.True(Math.Abs((t.Value - notThis).TotalMinutes) > 5, $"{what} {t:o} is not the client/API time {notThis:o}");
    }

    /// <summary>The highest audit sequence of the organization (the start mark of an attempt).</summary>
    public static Task<long> SeqAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT coalesce(max(seq), 0) FROM audit.audit_event");

    /// <summary>The audit rows after <paramref name="seq"/> as "action|actor_kind|source|entity_type|new_value".</summary>
    public static Task<List<string>> AuditSinceAsync(TestDatabase fx, Guid org, long seq) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT action, coalesce(actor_kind, ''), coalesce(source, ''), coalesce(entity_type, ''), coalesce(new_value::text, '') FROM audit.audit_event WHERE seq > @s ORDER BY seq
            """, ("s", seq)));

    /// <summary>E5: exactly one audit row was written after <paramref name="seq"/>, records.regulatedaction.refused with the actor kind (and the payload texts given).</summary>
    public static async Task OneRefusalAsync(TestDatabase fx, Guid org, long seq, string actorKind, string what, params string[] payload)
    {
        // F592 (Developer ruling on the QA test, reviewed reason): an API key request writes its own security.api_key_used row before the
        // route runs (ServiceAccounts.cs, committed in the key's unit); that row is the key's use, not the refused attempt, so it is set aside
        // here and only for service_account callers. Exactly one refusal row is still required.
        var all = await AuditSinceAsync(fx, org, seq);
        var rows = actorKind == "service_account" ? all.Where(r => !r.StartsWith("security.api_key_used|", StringComparison.Ordinal)).ToList() : all;
        Assert.True(rows.Count == 1, $"{what}: exactly one audit row for the refused attempt, got {rows.Count}: {string.Join(" || ", rows)}");
        var p = rows[0].Split('|', 5);
        Assert.True(p[0] == RegulatedRefused && p[1] == actorKind, $"{what}: {RegulatedRefused} with actor_kind {actorKind}: {rows[0]}");
        foreach (var t in payload.Append("human_only")) Assert.True(p[4].Contains(t, StringComparison.Ordinal), $"{what}: the refusal payload names {t}: {p[4]}");
    }

    public static bool IsPersonOnly(Exception? ex) => ex is CodedException { Status: 403 } c && c.Code == PersonOnly && c.Message == PersonOnlyText;

    public static string Show(Exception? ex) => ex is null ? "(no exception)" : $"{ex.GetType().Name} {(ex as CodedException)?.Code} {ex.Message}";

    // ------------------------------------------------------------------------------------------- services driven directly (R3Sig Q9, extended)

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Calls <paramref name="typeName"/>.<paramref name="method"/> (the overload with the most parameters) in a unit of work of
    /// <paramref name="org"/> as <paramref name="kind"/> (actor <paramref name="actorId"/>, source <paramref name="source"/>). Guid parameters
    /// take <paramref name="ids"/> in order, an int takes <paramref name="number"/>, a FileUpload a small PDF, a CancellationToken None, and
    /// the request parameter is built from <paramref name="request"/> (camelCase). Returns the exception thrown, or null. The unit of work rolls
    /// back on the exception (so a refusal row that survives was written in its own unit).
    /// </summary>
    public static async Task<Exception?> InvokeAsync(Guid org, ActorKind kind, Guid actorId, string source, string typeName, string method, object? request = null,
        Guid[]? ids = null, int? number = null)
    {
        foreach (var asm in new[] { "Wrenchwell.Modules.Retention", "Wrenchwell.Modules.Assets", "Wrenchwell.Modules.Access", "Wrenchwell.Modules.Identity" })
        {
            try
            {
                Assembly.Load(asm);
            }
            catch (FileNotFoundException)
            {
            }
        }

        var type = R3Sig.TypeNamed(typeName);
        Assert.True(type is not null, $"the service {typeName} exists");
        var m = type!.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(x => x.Name == method).OrderByDescending(x => x.GetParameters().Length).FirstOrDefault();
        Assert.True(m is not null, $"{typeName}.{method} exists");
        var json = JsonSerializer.Serialize(request ?? new { }, Web);
        var ex = await Record.ExceptionAsync(() => JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorKind = kind;
            actor.ActorId = actorId;
            actor.ActorName = "QA " + kind;
            actor.Source = source;
            var svc = sp.GetService(type) ?? ActivatorUtilities.CreateInstance(sp, type);
            var g = 0;
            var args = m!.GetParameters().Select(p => p.ParameterType == typeof(Guid) ? (ids is { } a && g < a.Length ? a[g++] : Guid.Empty)
                : p.ParameterType == typeof(int) ? number ?? 1
                : p.ParameterType == typeof(CancellationToken) ? CancellationToken.None
                : p.ParameterType == typeof(FileUpload) ? new FileUpload("rev.pdf", "application/pdf", new MemoryStream(R5Records.Pdf("QA revision " + Hex(6))))
                : JsonSerializer.Deserialize(json, p.ParameterType, Web)).ToArray();
            var task = (Task)m.Invoke(svc, args)!;
            await task;
            return 0;
        }));
        return ex is TargetInvocationException t ? t.InnerException : ex;
    }

    /// <summary>The non-person actors of F522 (kind, source); a user id stands behind the import and sync replays (A-20).</summary>
    public static IEnumerable<(ActorKind Kind, string Source, string DbKind)> NonPersons() =>
    [
        (ActorKind.Ai, "ai", "ai"), (ActorKind.Rule, "rule", "rule"), (ActorKind.ServiceAccount, "api", "service_account"), (ActorKind.SystemJob, "job", "system_job"),
        (ActorKind.SystemJob, "import_batch", "system_job"), (ActorKind.User, "import_batch", "user"), (ActorKind.User, "sync", "user"),
    ];

    /// <summary>The 404 body (traceId removed) of a GET of a random pack record id by <paramref name="c"/>.</summary>
    public static Task<string> UnknownRecordAsync(ApiClient c) => R2Pack.UnknownRecordBodyAsync(c);

    public static async Task<string> NotFoundAsync(HttpResponseMessage res, string what) => await Wrenchwell.Tests.Integration.Run5.Inv.NotFoundBodyAsync(res, what);

    public static async Task<JsonObject> CreatedAsync(HttpResponseMessage res, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"{what}: expected 201, got {(int)res.StatusCode}: {body}");
        return (JsonNode.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body) as JsonObject) ?? [];
    }
}
