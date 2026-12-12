using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 round R4 QA helpers (people, roles, access and pack flags: PEN-29, PEN-30, PEN-31 amendment, PEN-32, PEN-33, PEN-39, PEN-40, AM-04,
/// AM-10, AM-14; forks K526 to K531), written red first: routes are JSON over HTTP, new tables SQL text, new services and jobs found by name.
/// Synthetic data only. Reuses R9Clk (ONE mutable clock, sessions kept to 2099), R9Calc (bodies, refusal matching, forced audit failure),
/// R2Pack (the test_pack fixture seam, extended additively by P7) and R3Sig (people, records, signing). QA seams assumed (each lives here once;
/// the Developer honours them or raises them at Gate 4):
/// S1. Dates: test_pack is switched on 2027-01-04, so the entries' November 2026 runs in January 2027 and December 2026 in February 2027 (same
///     day numbers; Chicago is UTC-6 in both); later dates move by the same two months (2027-01-02 -> 2027-03-02). PEN-30-AC1/AC2 and K528 run
///     on the real-clock Run 3 work-order organizations (their dates are not pack dates).
/// S2. Qualifications (PEN-29, K530): POST /users/{id}/qualifications (qualifications.create) and PUT /qualifications/{id} (qualifications.edit)
///     take the existing body plus scopeKind (document|pack_record|asset_class), scopeRefId, scopeRevision, roleCode (authorized|affected|other),
///     basis (object), attestations ([{code, text, ticked}]), assessorUserId, endedOn; the view adds the same fields plus assessorName,
///     retrainingForRevision and the computed status "ended". POST /qualifications/{id}/end {endedOn, reason}. GET /qualifications/by-scope
///     ?scopeKind&amp;scopeRefId&amp;revision&amp;asOf&amp;state(qualified|retraining) answers an array or {items} of {qualificationId, userId, name, roleCode,
///     status, expiresOn, scopeRevision, retrainingForRevision}. A pack record's revision is its recordVersion; the pack record service calls
///     IQualificationScopeRevisionPort when an edit raises recordVersion. "Her supervisor" (PEN-29-AC2) = the users holding the baseline
///     Supervisor/Approver role at the person's site.
/// S3. Requirements (PEN-30, K527): POST /qualification-requirements {subjectKind (asset_class|work_order_template|checklist_template|
///     permit_template|record_type), subjectId | subjectCode, qualificationTypeId, scopeKind, scopeRefId, scopeRevision, roleCode, slotCode, checkAt
///     (default [assignment, signing]), enforcement (warn default)} answers {id, ..., enforcement, rowVersion}; GET /qualification-requirements
///     ?subjectKind&amp;subjectId&amp;subjectCode and GET /qualification-requirements/{id}; PUT /{id} {the fields, enforcement, reason, rowVersion}
///     (409 concurrent_update on a stale rowVersion); POST /{id}/retire {reason}. GET /work-orders/{id}/qualification-requirements answers the
///     merged set (array or {items}) naming each type. Signing bodies (POST /signatures, POST /pack-records/{id}/signatures) gain
///     qualificationAckReason; 409 qualification_warning lists the types and statuses (body text contains the type name).
/// S4. Visibility (PEN-32, D14): POST /visibility-rules {subjectKind (record_type|field), subjectCode, fieldCode, roleId, effect (visible_only|
///     hide)} answers {id, ..., rowVersion}; PUT /{id}; POST /{id}/retire. role_id is immutable (tg_immutable_keys), so "the rule is updated to
///     name Auditor" is a second live visible_only row naming the Auditor role. A field filter on the pack record list is GET /pack-records
///     ?type=&amp;field=&amp;value=; an unknown or hidden field answers 422 unknown_field (the same body once the field name is masked).
/// S5. External accounts (PEN-33, K526, D36): POST /external-accounts {name, email, roleId, siteIds, recordTypeCodes, dateFrom, dateTo,
///     expiresOn} answers 201 {id, userId, acceptPath, status, expiresOn} (kind external_read); the person accepts the invitation like a sign-only
///     person (R3Sig Q6). GET /external-accounts (array or {items}) and /{id} {id, userId, name, kind, siteIds, recordTypeCodes, dateFrom, dateTo,
///     expiresOn, status, extensionCount, rowVersion}; POST /{id}/extend {newExpiresOn, reason, rowVersion}. The job is the existing
///     ExternalAccountExpiryJobs. A pack record's "record date" (dateFrom..dateTo) is the site-local date of its created_at.
/// S6. Pack flags (PEN-39, PEN-40, D18): the flag definitions life_safety (applies_to asset), emergency_power and toxic_materials (applies_to
///     location) belong to test_pack and are inserted as the superuser (the R4AssetSupport.EnsurePackFlagAsync pattern; pack content as data);
///     platform.pack_flag_definition.applies_to is the R4 column. Location and storeroom routes: GET|PUT /locations/{id}/fields {fields:
///     [{definitionId, value}]} answering {fields: [{definitionId, label, value}]}; POST /locations/{id}/flags {code, note}; POST
///     /locations/{id}/flags/{code}/clear; the same under /stock-locations/{id}. The location service is LocationFields with SetPackFlagAsync
///     (Guid, SetPackFlag, CancellationToken), mirroring AssetService (found by name for the non-person actor table).
/// S7. Fail closed (PEN-30-AC7): the qualification lookup error is a database error raised when ww_app reads app.qualification for one
///     organization (a restrictive policy calling a raising function, dropped in finally); the gate must answer 409 qualification_unconfirmed
///     (for example by reading before the signing writes, or in a savepoint), never 500.
/// </summary>
public static class R4P
{
    private const string V1 = "/api/v1";
    public const string Quals = V1 + "/qualifications";
    public const string ByScope = Quals + "/by-scope";
    public const string QualTypes = V1 + "/qualification-types";
    public const string Requirements = V1 + "/qualification-requirements";
    public const string Visibility = V1 + "/visibility-rules";
    public const string External = V1 + "/external-accounts";
    public const string LocationsApi = V1 + "/locations";
    public const string StockLocationsApi = V1 + "/stock-locations";
    public const string Problem404 = R2Pack.Problem404;

    // spec 7: the 20 new R4 events (three segments)
    public const string QualEnded = "identity.qualification.ended";
    public const string RetrainingFlagged = "identity.qualification.retraining_flagged";
    public const string RetrainingCleared = "identity.qualification.retraining_cleared";
    public const string ReqCreated = "identity.qualificationrequirement.created";
    public const string ReqUpdated = "identity.qualificationrequirement.updated";
    public const string ReqRetired = "identity.qualificationrequirement.retired";
    public const string ReqEnforcement = "identity.qualificationrequirement.enforcement_changed";
    public const string SigningOverridden = "identity.qualification.signing_warning_overridden";
    public const string SigningBlocked = "identity.qualification.signing_blocked";
    public const string VisCreated = "access.visibilityrule.created";
    public const string VisUpdated = "access.visibilityrule.updated";
    public const string VisRetired = "access.visibilityrule.retired";
    public const string ExtCreated = "identity.externalaccount.created";
    public const string ExtExtended = "identity.externalaccount.extended";
    public const string ExtExpired = "identity.externalaccount.expired";
    public const string AssetFlagRefused = "assets.packflag.refused";
    public const string LocFieldsUpdated = "locations.location.fields_updated";
    public const string LocFlagSet = "locations.packflag.set";
    public const string LocFlagCleared = "locations.packflag.cleared";
    public const string LocFlagRefused = "locations.packflag.refused";

    // reused events
    public const string QualAdded = "qualification.added";
    public const string WarningOverridden = "qualification.warning_overridden";
    public const string Assigned = "workorders.assignment.assigned";
    public const string AssetFlagSet = "asset.pack_flag_set";
    public const string AssetFlagCleared = "asset.pack_flag_cleared";
    public const string UserDeactivated = "user.deactivated";
    public const string UserReactivated = "user.reactivated";

    // spec 5 codes and texts
    public const string ScopeRevisionUnknown = "qualification_scope_revision_unknown";
    public const string EndedBeforeIssued = "qualification_ended_before_issued";
    public const string QualWarning = "qualification_warning";
    public const string QualRequired = "qualification_required";
    public const string QualUnconfirmed = "qualification_unconfirmed";
    public const string ConcurrentUpdate = "concurrent_update";
    public const string NeedsRole = "visibility_rule_needs_role";
    public const string UnknownField = "unknown_field";
    public const string LifetimeExceeded = "external_account_lifetime_exceeded";
    public const string RoleNotReadOnly = "external_role_not_read_only";
    public const string ReasonRequired = "reason_required";
    public const string PersonOnly = "protected_attribute_person_only";
    public const string FlagNotForLocation = "flag_not_for_location";
    public const string RoleScopeOperator = "role_scope_operator";
    public const string PackOffText = "This flag's pack is not switched on for this site.";
    public const string PersonOnlyText = "Pack flags can only be set or cleared by a person.";
    public const string UnconfirmedText = "Cannot confirm the qualification, try again.";
    public const string RetrainingNotice = "qualification_retraining_needed";
    public const string ExpiringNotice = "qualification_expiring";

    // the fixture (P7 of R2Pack: the R4 record type; S6 flags)
    public const string SafetyIncident = "test_pack_safety_incident";
    public const string LifeSafety = "life_safety";
    public const string EmergencyPower = "emergency_power";
    public const string ToxicMaterials = "toxic_materials";

    // ------------------------------------------------------------------------------------------- time (S1)

    /// <summary>A Chicago winter wall-clock instant (UTC-6) of <paramref name="month"/> 2027 (default February = the entries' December 2026).</summary>
    public static DateTimeOffset Feb(int day, int hour, int minute = 0, int second = 0, int month = 2) =>
        new DateTimeOffset(2027, month, day, hour, minute, second, TimeSpan.FromHours(-6)).ToUniversalTime();

    /// <summary>The entries' November 2026 (January 2027).</summary>
    public static DateTimeOffset Jan(int day, int hour, int minute = 0, int second = 0) => Feb(day, hour, minute, second, 1);

    // ------------------------------------------------------------------------------------------- organizations, sites, people

    public static Task<R9Calc.Ctx> OrgAsync(TestDatabase fx, string key, bool packOn = true) => R2Pack.OrgAsync(fx, "r4-" + key, packOn);

    /// <summary>A further site in America/Chicago (zone history too, K621).</summary>
    public static async Task<Guid> SiteAsync(TestDatabase fx, R9Calc.Ctx x, string name, string code)
    {
        var site = await fx.CreateSiteAsync(x.Org, name, code);
        await R1b.SetSiteZoneSqlAsync(fx, site, Chicago);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.site_timezone_history SET tz_id = @z WHERE site_id = @s", ("z", Chicago), ("s", site));
        return site;
    }

    /// <summary>A custom role (any area.verb list; bare verbs mean pack_records), reused per organization and verb set.</summary>
    public static Task<Guid> RoleAsync(R9Calc.Ctx x, params string[] permissions) => R3Sig.RoleAsync(x, permissions);

    /// <summary>A person of a custom role at <paramref name="sites"/> (none = all), signed in on the mutable host, authenticator kept.</summary>
    public static async Task<R2Pack.Person> PersonAsync(TestDatabase fx, R9Calc.Ctx x, string who, Guid[] sites, params string[] permissions) =>
        await R2Pack.PersonAsync(fx, x, await RoleAsync(x, permissions), who, sites);

    public static Task<R2Pack.Person> BaselineAsync(TestDatabase fx, R9Calc.Ctx x, string baselineRole, string who, params Guid[] sites) =>
        R2Pack.BaselinePersonAsync(fx, x, baselineRole, who, sites);

    // ------------------------------------------------------------------------------------------- qualifications (S2)

    public static async Task<Guid> QualTypeAsync(ApiClient admin, string name) =>
        R9Calc.Id(await R9Calc.OkAsync(await admin.PostAsync(QualTypes, new { name, issuerGuidance = "Site training records", requiresExpiry = false, requiresEvidence = false }),
            $"qualification type {name}"));

    public static Dictionary<string, object?> QualBody(Guid type, string? issued, string? expires, string? scopeKind = null, Guid? scopeRefId = null, int? scopeRevision = null,
        string? roleCode = null, Dictionary<string, object?>? basis = null, object[]? attestations = null, Guid? assessor = null, string? endedOn = null, bool verified = true,
        int? rowVersion = null) => new()
    {
        ["qualificationTypeId"] = type, ["certificateNumber"] = "QA-" + Hex(6).ToUpperInvariant(), ["issuer"] = "Site training", ["issuedOn"] = issued, ["expiresOn"] = expires,
        ["verified"] = verified, ["rowVersion"] = rowVersion, ["scopeKind"] = scopeKind, ["scopeRefId"] = scopeRefId, ["scopeRevision"] = scopeRevision, ["roleCode"] = roleCode,
        ["basis"] = basis, ["attestations"] = attestations, ["assessorUserId"] = assessor, ["endedOn"] = endedOn,
    };

    public static Task<HttpResponseMessage> AddQualAsync(ApiClient c, Guid user, Dictionary<string, object?> body) => R9Calc.OpPostAsync(c, $"{V1}/users/{user}/qualifications", body);

    public static async Task<Guid> AddQualOkAsync(ApiClient c, Guid user, Dictionary<string, object?> body, string what = "add qualification") =>
        R9Calc.Id(await R9Calc.OkAsync(await AddQualAsync(c, user, body), what));

    public static async Task<JsonObject> QualAsync(ApiClient c, Guid id) => await R9Calc.OkAsync(await c.GetAsync($"{Quals}/{id}"), "GET qualification");

    public static Task<HttpResponseMessage> EndAsync(ApiClient c, Guid id, string endedOn, string? reason) => R9Calc.OpPostAsync(c, $"{Quals}/{id}/end", new { endedOn, reason });

    public static string ByScopePath(string kind, Guid refId, int? revision, string? asOf, string? state = null) =>
        $"{ByScope}?scopeKind={kind}&scopeRefId={refId}" + (revision is { } r ? $"&revision={r}" : string.Empty) + (asOf is null ? string.Empty : $"&asOf={asOf}")
        + (state is null ? string.Empty : $"&state={state}");

    /// <summary>The user ids listed by the by-scope query (sorted).</summary>
    public static async Task<Guid[]> ByScopeUsersAsync(ApiClient c, string kind, Guid refId, int? revision, string? asOf, string? state = null) =>
        [.. (await R9Calc.ListAsync(c, ByScopePath(kind, refId, revision, asOf, state))).Select(r => R9Calc.G(r, "userId") ?? Guid.Empty).Order()];

    /// <summary>A document "<paramref name="title"/>" on a new South asset with revisions 1 to <paramref name="revisions"/>; (document id, asset id).</summary>
    public static async Task<(Guid Document, Guid Asset)> DocumentAsync(TestDatabase fx, R9Calc.Ctx x, string title, int revisions)
    {
        var asset = await R2Pack.AssetAsync(fx, x, x.South, "Press 4", "PR4");
        var doc = await R5Records.AddDocumentAsync(x.AdminA, asset, await fx.CategoryAsync(x.Org), title, "rev 1");
        var id = Guid.Parse((string)doc["id"]!);
        for (var n = 2; n <= revisions; n++)
        {
            var rv = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.document WHERE id = @d", ("d", id)));
            await R5Records.ReviseAsync(x.AdminA, id, rv, $"rev {n}", $"Revision {n} (QA)");
        }

        Assert.Equal((long)revisions, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.document_revision WHERE document_id = @d", ("d", id))); // set-up control
        return (id, asset);
    }

    /// <summary>A test_pack corrective action "<paramref name="title"/>" at South whose recordVersion is <paramref name="version"/> (edits raise it).</summary>
    public static async Task<Guid> ProcedureAsync(ApiClient c, R9Calc.Ctx x, string title, int version)
    {
        var id = R9Calc.Id(await R2Pack.CorrectiveActionAsync(c, x, title));
        for (var v = 2; v <= version; v++) await ReviseRecordAsync(c, id, $"Procedure text revision {v} (QA)");
        return id;
    }

    /// <summary>One edit of a pack record (recordVersion + 1): the raw answer.</summary>
    public static async Task<HttpResponseMessage> ReviseRecordAsync(ApiClient c, Guid record, string cause)
    {
        var seen = await R2Pack.GetAsync(c, record);
        return await R2Pack.PatchAsync(c, record, new() { ["cause"] = cause }, R2Pack.RowVersion(seen));
    }

    // ------------------------------------------------------------------------------------------- requirements (S3)

    public static Dictionary<string, object?> ReqBody(string subjectKind, Guid? subjectId, string? subjectCode, Guid type, string? enforcement = null, string[]? checkAt = null,
        string? reason = null, int? rowVersion = null, string? slotCode = null) => new()
    {
        ["subjectKind"] = subjectKind, ["subjectId"] = subjectId, ["subjectCode"] = subjectCode, ["qualificationTypeId"] = type, ["scopeKind"] = null, ["scopeRefId"] = null,
        ["scopeRevision"] = null, ["roleCode"] = null, ["slotCode"] = slotCode, ["checkAt"] = checkAt ?? ["assignment", "signing"], ["enforcement"] = enforcement, ["reason"] = reason,
        ["rowVersion"] = rowVersion,
    };

    public static Task<HttpResponseMessage> CreateReqAsync(ApiClient c, Dictionary<string, object?> body) => R9Calc.OpPostAsync(c, Requirements, body);

    public static async Task<JsonObject> ReqOkAsync(ApiClient c, Dictionary<string, object?> body, string what = "create requirement") => await R9Calc.OkAsync(await CreateReqAsync(c, body), what);

    public static async Task<JsonObject> ReqAsync(ApiClient c, Guid id) => await R9Calc.OkAsync(await c.GetAsync($"{Requirements}/{id}"), "GET requirement");

    public static Task<HttpResponseMessage> PutReqAsync(ApiClient c, Guid id, Dictionary<string, object?> body) => c.PutAsync($"{Requirements}/{id}", body);

    /// <summary>PUT the requirement with a new enforcement and reason at the row version read first (or <paramref name="rowVersion"/>).</summary>
    public static async Task<HttpResponseMessage> EnforceAsync(ApiClient c, Guid id, string enforcement, string? reason, int? rowVersion = null)
    {
        var row = await ReqAsync(c, id);
        var body = new Dictionary<string, object?>();
        foreach (var (k, v) in row) body[k] = v?.DeepClone();
        body["enforcement"] = enforcement;
        body["reason"] = reason;
        body["rowVersion"] = rowVersion ?? (int)row["rowVersion"]!;
        return await PutReqAsync(c, id, body);
    }

    public static Task<HttpResponseMessage> RetireReqAsync(ApiClient c, Guid id) => R9Calc.OpPostAsync(c, $"{Requirements}/{id}/retire", new { reason = "Requirement no longer applies (QA)" });

    // ------------------------------------------------------------------------------------------- visibility (S4)

    public static Task<HttpResponseMessage> RuleAsync(ApiClient c, string subjectKind, string subjectCode, string? fieldCode, Guid? roleId, string effect) =>
        R9Calc.OpPostAsync(c, Visibility, new Dictionary<string, object?>
        {
            ["subjectKind"] = subjectKind, ["subjectCode"] = subjectCode, ["fieldCode"] = fieldCode, ["roleId"] = roleId, ["effect"] = effect,
        });

    public static async Task<Guid> RuleOkAsync(ApiClient c, string subjectKind, string subjectCode, string? fieldCode, Guid? roleId, string effect) =>
        R9Calc.Id(await R9Calc.OkAsync(await RuleAsync(c, subjectKind, subjectCode, fieldCode, roleId, effect), $"visibility rule {effect} {subjectCode}"));

    /// <summary>An incident of the R4 fixture type at South (fields injured_party_name and severity).</summary>
    public static Task<Guid> IncidentAsync(ApiClient c, R9Calc.Ctx x, string title, string injured = "Pat Lemaire", string severity = "minor") =>
        R3Sig.RecordAsync(c, x, SafetyIncident, title, new() { ["injured_party_name"] = injured, ["severity"] = severity });

    // ------------------------------------------------------------------------------------------- external accounts (S5)

    public static Dictionary<string, object?> ExternalBody(string name, string email, Guid roleId, Guid[] sites, string[] recordTypes, string dateFrom, string dateTo, string expiresOn) => new()
    {
        ["name"] = name, ["email"] = email, ["roleId"] = roleId, ["siteIds"] = sites, ["recordTypeCodes"] = recordTypes, ["dateFrom"] = dateFrom, ["dateTo"] = dateTo,
        ["expiresOn"] = expiresOn,
    };

    public static Task<HttpResponseMessage> CreateExternalAsync(ApiClient admin, Dictionary<string, object?> body) => R9Calc.OpPostAsync(admin, External, body);

    /// <summary>An external_read account created by administrator A, its invitation accepted and the authenticator enrolled; (account id, person).</summary>
    public static async Task<(Guid Account, R2Pack.Person P)> ExternalPersonAsync(TestDatabase fx, R9Calc.Ctx x, string who, Guid roleId, Guid[] sites, string[] recordTypes,
        string dateFrom, string dateTo, string expiresOn)
    {
        var email = $"{who.ToLowerInvariant()}.{Hex(8)}@outside.{x.O.Org.Code}.test";
        var name = $"{who} {Hex(4)}";
        var created = await R9Calc.OkAsync(await CreateExternalAsync(x.AdminA, ExternalBody(name, email, roleId, sites, recordTypes, dateFrom, dateTo, expiresOn)), "create external account");
        var account = R9Calc.Id(created);
        var user = R9Calc.G(created, "userId") ?? throw new InvalidOperationException("the external account answer carries userId (S5)");
        var path = R9Calc.S(created, "acceptPath") ?? throw new InvalidOperationException("the external account answer carries acceptPath (S5)");
        var anon = new ApiClient(Host(fx));
        await R9Calc.OkAsync(await anon.PostAsync("/api/v1/auth/invitations/accept", new { token = LinkTokens.Of(path), password = fx.Password, fullName = name }), "accept the external invitation");
        return (account, await R3Sig.EnrolAsync(fx, x, user, email, name));
    }

    public static async Task<JsonObject> ExternalAsync(ApiClient c, Guid id) => await R9Calc.OkAsync(await c.GetAsync($"{External}/{id}"), "GET external account");

    public static async Task<HttpResponseMessage> ExtendAsync(ApiClient admin, Guid id, string newExpiresOn, string? reason, int? rowVersion = null) =>
        await R9Calc.OpPostAsync(admin, $"{External}/{id}/extend", new { newExpiresOn, reason, rowVersion = rowVersion ?? (int)(await ExternalAsync(admin, id))["rowVersion"]! });

    /// <summary>"kind|status|extension count" of the account row (the R4 extension_count, or the R3 extended_count).</summary>
    public static async Task<string> AccountRowAsync(TestDatabase fx, Guid org, Guid account)
    {
        var json = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(a)::text FROM app.external_account a WHERE id = @a", ("a", account)));
        var o = JsonNode.Parse(json)!.AsObject();
        return $"{(string?)o["kind"] ?? (string?)o["account_kind"]}|{(string?)o["status"]}|{(o["extension_count"] ?? o["extended_count"])?.ToJsonString()}";
    }

    public static Task<string> UserStatusAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.app_user WHERE id = @u", ("u", user)));

    /// <summary>Backdates a pack record's created_at to <paramref name="day"/> 12:00 Chicago (its "record date", S5; set-up SQL).</summary>
    public static Task<int> RecordDateAsync(TestDatabase fx, Guid record, int year, int month, int day) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET created_at = @t WHERE id = @r",
            ("t", new DateTimeOffset(year, month, day, 12, 0, 0, TimeSpan.FromHours(-6)).ToUniversalTime()), ("r", record));

    /// <summary>A sign-in attempt (password) of the person on a new client: true when it reaches a code step or signs in.</summary>
    public static async Task<bool> CanSignInAsync(TestDatabase fx, R9Calc.Ctx x, R2Pack.Person p)
    {
        var c = new ApiClient(Host(fx));
        var res = await c.PostAsync("/api/v1/auth/sign-in", new { organization = x.O.Org.Code, email = p.Email, password = fx.Password });
        if (!res.IsSuccessStatusCode) return false;
        var status = (string?)(await ApiClient.JsonAsync(res))["status"];
        return status is "mfa_required" or "signed_in" or "mfa_enrolment_required";
    }

    // ------------------------------------------------------------------------------------------- pack flags and location fields (S6)

    private static readonly SemaphoreSlim FlagGate = new(1, 1);
    private static bool _flags;

    /// <summary>S6: the three test_pack flag definitions (superuser set-up; applies_to is the R4 column, so the location flags are red before R4).</summary>
    public static async Task EnsureFlagsAsync(TestDatabase fx)
    {
        await R2Pack.EnsureTestPackAsync(fx);
        await FlagGate.WaitAsync();
        try
        {
            if (_flags) return;
            foreach (var (code, name) in new[] { (LifeSafety, "Life-safety equipment"), (EmergencyPower, "Emergency power supplied"), (ToxicMaterials, "Toxic materials stored") })
                await fx.EnsurePackFlagAsync(R2Pack.PackCode, code, name);
            await fx.SuperExecAsync("UPDATE platform.pack_flag_definition SET applies_to = 'location', row_version = row_version + 1 WHERE code IN ('emergency_power', 'toxic_materials') AND applies_to <> 'location'");
            _flags = true;
        }
        finally
        {
            FlagGate.Release();
        }
    }

    public static Task<HttpResponseMessage> AssetFlagAsync(ApiClient c, Guid asset, string code, string? note = "Set by the safety lead (QA)") =>
        R9Calc.OpPostAsync(c, $"{V1}/assets/{asset}/flags", new { code, note });

    public static Task<HttpResponseMessage> AssetFlagClearAsync(ApiClient c, Guid asset, string code) => R9Calc.OpPostAsync(c, $"{V1}/assets/{asset}/flags/{code}/clear", new { });

    public static Task<HttpResponseMessage> FlagAsync(ApiClient c, string basePath, Guid id, string code, string? note = "Set by the safety lead (QA)") =>
        R9Calc.OpPostAsync(c, $"{basePath}/{id}/flags", new { code, note });

    public static Task<HttpResponseMessage> FlagClearAsync(ApiClient c, string basePath, Guid id, string code) => R9Calc.OpPostAsync(c, $"{basePath}/{id}/flags/{code}/clear", new { });

    public static Task<HttpResponseMessage> PutFieldsAsync(ApiClient c, string basePath, Guid id, params (Guid Definition, string? Value)[] values) =>
        c.PutAsync($"{basePath}/{id}/fields", new { fields = values.Select(v => new { definitionId = v.Definition, value = v.Value }).ToArray() });

    /// <summary>The value of a definition in a {fields: [...]} answer (or a location view carrying fields).</summary>
    public static string? FieldValue(JsonNode? view, Guid definition) =>
        (view?["fields"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(f => R9Calc.G(f, "definitionId") == definition) is { } f ? R9Calc.S(f, "value") : null;

    public static async Task<Guid> CustomFieldAsync(ApiClient admin, string appliesTo, string label, string dataKind, bool required = false, string[]? choices = null) =>
        R9Calc.Id(await R9Calc.OkAsync(await admin.PostAsync($"{V1}/config/custom-fields", new
        {
            appliesTo, assetClassId = (Guid?)null, label, dataKind, choices, required, helpText = (string?)null, sortOrder = (int?)null, rowVersion = (int?)null, note = "QA field",
        }), $"custom field {label}"));

    /// <summary>A storeroom at <paramref name="site"/> (inventory location kind storeroom) created by <paramref name="c"/>.</summary>
    public static async Task<Guid> StoreroomAsync(ApiClient c, Guid site, string name) =>
        R9Calc.Id(await R9Calc.OkAsync(await c.PostAsync($"{V1}/inventory/locations", new { kind = "storeroom", siteId = site, parentId = (Guid?)null, code = "ST" + Hex(4).ToUpperInvariant(), name, description = (string?)null }),
            $"storeroom {name}"));

    public static Task<long> LiveLocationFlagsAsync(TestDatabase fx, Guid org, string column, Guid target, string code) =>
        fx.CountAsync(org, $"""
            SELECT count(*) FROM app.location_pack_flag f JOIN platform.pack_flag_definition d ON d.id = f.pack_flag_definition_id
            WHERE f.{column} = @t AND d.code = @c AND f.cleared_at IS NULL
            """, ("t", target), ("c", code));

    public static Task<long> LiveAssetFlagsAsync(TestDatabase fx, Guid org, Guid asset, string code) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.asset_pack_flag f JOIN platform.pack_flag_definition d ON d.id = f.pack_flag_definition_id
            WHERE f.asset_id = @a AND d.code = @c AND f.cleared_at IS NULL
            """, ("a", asset), ("c", code));

    /// <summary>A machine key (service account) with <paramref name="scopes"/> on the mutable host; null when the scopes are not machine scopes.</summary>
    public static async Task<string?> MachineKeyAsync(R9Calc.Ctx x, params string[] scopes)
    {
        var made = await R9Calc.OpPostAsync(x.AdminA, "/api/v1/service-accounts", new { name = "Flag feed " + Hex(4), purpose = "QA machine client", ownerUserId = x.AdminAId, scopes });
        if (!made.IsSuccessStatusCode) return null;
        var account = R9Calc.Id(await R9Calc.OkAsync(made, "service account"));
        return (string?)(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"/api/v1/service-accounts/{account}/keys",
            new { label = "qa key", scopes, expiresOn = new DateOnly(2027, 6, 1) }), "key"))["key"];
    }

    public static HttpClient Machine(TestDatabase fx, string key)
    {
        var http = Host(fx).CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-Api-Key", key);
        http.DefaultRequestHeaders.Add(R9Calc.OpHeader, Guid.NewGuid().ToString());
        return http;
    }

    /// <summary>A service method run as a non-person actor (R3Sig Q9; the Assets and Locations modules loaded first); the exception or null.</summary>
    public static Task<Exception?> AsActorAsync(Guid org, ActorKind kind, string source, string typeName, string method, Guid id, object request)
    {
        foreach (var asm in new[] { "Wrenchwell.Modules.Assets", "Wrenchwell.Modules.Locations" })
        {
            try
            {
                Assembly.Load(asm);
            }
            catch (FileNotFoundException)
            {
            }
        }

        return R3Sig.InvokeAsActorAsync(org, kind, Guid.CreateVersion7(), source, typeName, method, id, request);
    }

    /// <summary>True when <paramref name="ex"/> is the 403 protected_attribute_person_only refusal.</summary>
    public static bool IsPersonOnly(Exception? ex) => ex is CodedException { Status: 403 } c && c.Code == PersonOnly;

    // ------------------------------------------------------------------------------------------- refusals and bodies

    /// <summary>A problem body without its trace id, with <paramref name="mask"/> replaced by a placeholder (to compare "hidden" and "unknown").</summary>
    public static async Task<string> MaskedBodyAsync(HttpResponseMessage res, int status, string mask, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == status, $"{what}: expected {status}, got {(int)res.StatusCode}: {text}");
        var o = (JsonNode.Parse(text) as JsonObject) ?? [];
        o.Remove("traceId");
        return Regex.Replace(o.ToJsonString(), Regex.Escape(mask), "{name}");
    }

    /// <summary>S7: <paramref name="work"/> runs while ww_app reading app.qualification in <paramref name="org"/> raises an error.</summary>
    public static async Task<T> WithQualificationLookupFailingAsync<T>(TestDatabase fx, Guid org, Func<Task<T>> work)
    {
        var fn = "qa_r4_qual_fail_" + Hex(8);
        await fx.SuperExecAsync($"""
            CREATE FUNCTION public.{fn}(o uuid) RETURNS boolean LANGUAGE plpgsql AS $$
            BEGIN
              IF o = '{org}'::uuid THEN RAISE EXCEPTION 'qa: qualification lookup unavailable'; END IF;
              RETURN true;
            END $$
            """);
        await fx.SuperExecAsync($"GRANT EXECUTE ON FUNCTION public.{fn}(uuid) TO ww_app");
        await fx.SuperExecAsync($"CREATE POLICY {fn} ON app.qualification AS RESTRICTIVE FOR SELECT TO ww_app USING (public.{fn}(org_id))");
        try
        {
            return await work();
        }
        finally
        {
            await fx.SuperExecAsync($"DROP POLICY IF EXISTS {fn} ON app.qualification");
            await fx.SuperExecAsync($"DROP FUNCTION IF EXISTS public.{fn}(uuid)");
        }
    }

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) => R9Calc.AuditAsync(fx, org, action, entity);

    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) => R2Pack.AuditTextAsync(fx, org, action, entity);

    /// <summary>Audit rows of <paramref name="action"/> whose entity or new value names <paramref name="id"/>.</summary>
    public static Task<long> AuditNamingAsync(TestDatabase fx, Guid org, string action, Guid id) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND (entity_id = @i OR new_value::text LIKE '%' || @t || '%')", ("a", action), ("i", id), ("t", id.ToString()));

    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, string type, Guid recipient) => R3Sig.NoticesAsync(fx, org, type, recipient);

    public static async Task<string> TextAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    public static bool IsRefused(HttpStatusCode s) => s is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized;
}
