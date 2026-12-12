using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R4P;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R4-FIX3 (QA, red first): the items of r4fix3_items.md. Synthetic data only; fixed calendar dates; the mutable-clock host (R4P S1,
/// January 2027) for the pack record items, the real-clock R2Pm planning context for R9-F17. QA readings (stated; the Developer honours them
/// or raises them at Gate 4):
/// F17.  POST /scheduling/work-orders/{id}/schedule with an assignee who lacks a qualification a BLOCK requirement row requires (asset_class row
///       on the order's asset) answers 409 qualification_required like the assignment path; the order stays approved and unscheduled, no
///       assignment row is written. Guard: a person holding the qualification is scheduled.
/// V1.   POST /exports {kind single_record, entityType pack_record}: a record of a type hidden from the exporter (visible_only rule naming only
///       "Safety Lead"; the exporter's role holds records.export on all sites) answers the unknown-id 404 body (trace id removed) and writes no
///       audit.export_manifest row. A field hidden from the exporter's role: neither the field code injured_party_name nor its values (the
///       record's and the field-change addendum's) appear in record.json, related.json (addenda, record_signature signed_content) or
///       audit-trail.json; no value appears in any file of the export. Control: the visible field severity is in record.json.
/// V2.   GET /record-signatures/{id}/as-signed answered to a role the field is hidden from (rule added after the signing) carries neither the
///       key nor the value; app.record_signature.signed_content is unchanged; POST /record-signatures/{id}/verify answers result "verified".
/// SW.   The masking-seam sweep: every GET endpoint (endpoint metadata) whose route contains /pack-records, /record-signatures, /certifications
///       or /audit, plus GET /reviews/tasks (one test of its own). Ids: the incident (pack record routes), its signature (record signature
///       routes), its certification (certification routes), an audit event of it; other route values a random id; query values by the
///       handler's parameter names (no field/value filter: its refusal names the field the caller sent). "Field hidden" (the field rule; the
///       type is visible to the role) must never see a hidden value, nor the key outside the type schema route /pack-records/types.
///       "Type hidden" (not named by the visible_only rows) must never see the incident's id, title, values, signature id, addendum id or
///       certification id, and gets for every {id} route of the incident, its signature, its certification and its audit event the same status
///       and body (trace id removed) as for a random id. The signatures list view carries no signedContent (guard).
/// M098. The M098 migration text (and any later migration naming supersedes_certification_id, in order) run as the superuser in a rolled-back
///       transaction after ux_certification_supersedes is dropped and two certifications superseding the same predecessor are inserted:
///       the run fails with a message (message text, detail or hint) naming both duplicate successor ids. On clean data it succeeds and the
///       unique index exists.
/// </summary>
public sealed class R4Fix3Tests(TestDatabase fx)
{
    private const string Field = "injured_party_name";

    // ============================================================================ R9-F17: scheduling an assignee under a block requirement

    private sealed record Sched(R2Pm.Ctx C, Guid Wo, Guid Type, DateTimeOffset Start);

    private async Task<Sched> BlockOrderAsync(string key)
    {
        var c = await R6a.CtxAsync(fx, key + "-" + Hex(4));
        var type = await R3bQa.QualTypeAsync(c.Admin, "Refrigerant handling, Type II " + Hex(4));
        var cooler = await fx.ClassAsync(c.Org, "Walk-in cooler " + Hex(4));
        var asset = await R4Assets.CreateAssetAsync(c.Admin, R4Assets.NewAsset(cooler, c.X.S.Room1, "Walk-in cooler 2", WoQa.Tag("WIC")));
        await ReqOkAsync(c.Admin, ReqBody("asset_class", cooler, null, type, enforcement: "block", reason: "Pack rule 4.2"));
        var wo = (await WoQa.OrderInAsync(fx, c.X, "approved", WoQa.NewWo(c.X, title: "Cooler not holding temperature", assets: [asset], estimatedHours: 2m))).Id;
        var tue = R6a.NextWeekday(R6a.Today().AddDays(7), DayOfWeek.Tuesday);
        return new Sched(c, wo, type, R6a.At(tue, 9));
    }

    [Fact] // R9-F17: Uma lacks the qualification a block row requires; the planner's schedule command with her as assignee answers 409 qualification_required; the order stays approved and unscheduled, no assignment row
    public async Task F17_GivenBlockRequirement_WhenSchedulingUnqualifiedAssignee_Then409RequiredNothingScheduled()
    {
        var s = await BlockOrderAsync("r4f3-f17");
        var uma = await R6a.UserAsync(fx, s.C, "TEC", "uma", s.C.Site);
        var res = await R6a.ScheduleAtAsync(s.C.Admin, s.Wo, s.Start, assignee: uma.Id, duration: 2m);
        await WoQa.RefusedAsync(res, HttpStatusCode.Conflict, QualRequired, "schedule an assignee without the block-required qualification");
        Assert.Equal("approved|unscheduled", await fx.AsAppAsync(s.C.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT status || '|' || CASE WHEN scheduled_start IS NULL THEN 'unscheduled' ELSE 'scheduled' END FROM app.work_order WHERE id = @w", ("w", s.Wo))));
        Assert.Equal(0L, await R3bQa.RowsAsync(fx, s.C.Org, s.Wo));
    }

    [Fact] // R9-F17 guard: Vic holds the qualification (expires 2030-01-01): the same schedule command with him as assignee succeeds and his assignment row is active
    public async Task F17_Guard_GivenBlockRequirement_WhenSchedulingQualifiedAssignee_ThenScheduled()
    {
        var s = await BlockOrderAsync("r4f3-f17g");
        var vic = await R6a.UserAsync(fx, s.C, "TEC", "vic", s.C.Site);
        await R3bQa.AddQualAsync(s.C.Admin, vic.Id, s.Type, new DateOnly(2030, 1, 1));
        await R6a.ScheduleOkAsync(s.C.Admin, s.Wo, s.Start, assignee: vic.Id, duration: 2m);
        Assert.Equal(1L, await R3bQa.ActiveRowsAsync(fx, s.C.Org, s.Wo));
    }

    // ============================================================================ V1: the single-record export of a pack record

    private Task<long> ManifestsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM audit.export_manifest");

    private static Task<HttpResponseMessage> ExportAsync(ApiClient c, Guid record) =>
        R9Calc.OpPostAsync(c, R2Pack.Exports, new { kind = "single_record", entityType = "pack_record", entityId = record, formats = new[] { "electronic" } });

    private static async Task<string> NoTraceAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(text) || JsonNode.Parse(text) is not JsonObject o) return $"{(int)res.StatusCode}|{text}";
        o.Remove("traceId");
        return $"{(int)res.StatusCode}|{o.ToJsonString()}";
    }

    [Fact] // V1: the incident's type is visible only to "Safety Lead" (signed and with an addendum); Rex (records.export on all sites, not named) exports it: the unknown-id 404 body and no export manifest row
    public async Task V1_GivenHiddenType_WhenSingleRecordExported_Then404AsUnknownAndNoManifest()
    {
        var x = await OrgAsync(fx, "r4f3-v1-type");
        Now = Jan(20, 9);
        var leadRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Safety Lead", ["pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign"]);
        var lead = await R2Pack.PersonAsync(fx, x, leadRole, "Lena", x.South);
        var rex = await PersonAsync(fx, x, "Rex", [], "records.export", "records.view", "pack_records.view");
        await RuleOkAsync(x.AdminA, "record_type", SafetyIncident, null, leadRole, "visible_only");
        var incident = await IncidentAsync(lead.Client, x, "SI-0007", "Pat Lemaire-" + Hex(4));
        await R9Calc.OkAsync(await R2Pack.SignAsync(lead.Client, incident, "reviewed", fx.Password), "the Safety Lead signs SI-0007");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(lead.Client, incident, null, null, "Witness statement received (QA)"), "the Safety Lead's addendum");

        var before = await ManifestsAsync(x.Org);
        var random = await NoTraceAsync(await ExportAsync(rex.Client, Guid.CreateVersion7()));
        Assert.StartsWith("404|", random, StringComparison.Ordinal); // control: an unknown id
        Assert.Equal(random, await NoTraceAsync(await ExportAsync(rex.Client, incident)));
        Assert.Equal(before, await ManifestsAsync(x.Org));
    }

    [Fact] // V1: injured_party_name is hidden from Rex's role; the administrator records SI-0008 (value, signature, field-change addendum on the hidden field); Rex's export holds neither the field code nor a value in record.json, related.json or audit-trail.json, and no value in any file; severity is exported
    public async Task V1_GivenHiddenField_WhenSingleRecordExported_ThenNoFieldCodeOrValueInAnyFile()
    {
        var x = await OrgAsync(fx, "r4f3-v1-field");
        Now = Jan(20, 9);
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "Records exporter", ["records.export", "records.view", "pack_records.view"]);
        var rex = await R2Pack.PersonAsync(fx, x, role, "Rex");
        await RuleOkAsync(x.AdminA, "field", SafetyIncident, Field, role, "hide");
        var value = "Pat Lemaire-" + Hex(6).ToUpperInvariant();
        var corrected = "Pat Lemaire-Hart-" + Hex(6).ToUpperInvariant();
        var incident = await IncidentAsync(x.AdminA, x, "SI-0008", value, "serious");
        await R9Calc.OkAsync(await R2Pack.SignAsync(x.AdminA, incident, "reviewed", fx.Password), "the administrator signs SI-0008");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(x.AdminA, incident, Field, corrected, "Spelling of the name corrected (QA)"), "the field-change addendum");

        var made = await R9Calc.OkAsync(await ExportAsync(rex.Client, incident), "Rex exports SI-0008");
        var files = await R2.DownloadExportAsync(rex.Client, R9Calc.Id(made));
        Assert.Contains("serious", Encoding.UTF8.GetString(files["record.json"]), StringComparison.Ordinal); // control
        var violations = new List<string>();
        foreach (var (name, bytes) in files)
        {
            var text = Encoding.UTF8.GetString(bytes);
            foreach (var v in new[] { value, corrected, "Pat Lemaire" })
                if (text.Contains(v, StringComparison.Ordinal)) violations.Add($"{name} holds the hidden value \"{v}\"");
            if (name is "record.json" or "related.json" or "audit-trail.json" && text.Contains(Field, StringComparison.Ordinal)) violations.Add($"{name} names the hidden field {Field}");
        }

        Assert.True(files.ContainsKey("related.json"), "control: the export carries the addendum and the signature (related.json)");
        Assert.True(violations.Count == 0, "the export shows the field hidden from the exporter:\n" + string.Join('\n', violations));
    }

    // ============================================================================ V2: the as-signed read is masked, the stored content is not

    [Fact] // V2: SI-0009 signed by the administrator; then injured_party_name is hidden from role "Records auditor"; Avery (that role) reads as-signed: no key, no value; the stored signed content is unchanged; verify answers verified
    public async Task V2_GivenFieldHiddenAfterSigning_WhenAsSignedRead_ThenMaskedStoredUnchangedVerified()
    {
        var x = await OrgAsync(fx, "r4f3-v2");
        Now = Jan(20, 9);
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "Records auditor", ["pack_records.view", "audit.view"]);
        var avery = await R2Pack.PersonAsync(fx, x, role, "Avery");
        var value = "Pat Lemaire-" + Hex(6).ToUpperInvariant();
        var incident = await IncidentAsync(x.AdminA, x, "SI-0009", value);
        await R9Calc.OkAsync(await R2Pack.SignAsync(x.AdminA, incident, "reviewed", fx.Password), "the administrator signs SI-0009");
        var signature = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.record_signature WHERE pack_record_id = @r", ("r", incident)));
        Task<string> StoredAsync() => fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT signed_content::text || '|' || encode(record_hash, 'hex') FROM app.record_signature WHERE id = @s", ("s", signature)));
        var stored = await StoredAsync();
        Assert.Contains(value, stored, StringComparison.Ordinal); // control: the content was signed with the value
        Assert.Contains(value, await TextAsync(await avery.Client.GetAsync($"{V1}/record-signatures/{signature}/as-signed")), StringComparison.Ordinal); // control: before the rule

        await RuleOkAsync(x.AdminA, "field", SafetyIncident, Field, role, "hide");
        var res = await avery.Client.GetAsync($"{V1}/record-signatures/{signature}/as-signed");
        var text = await TextAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"as-signed: {(int)res.StatusCode} {text}");
        Assert.DoesNotContain(Field, text, StringComparison.Ordinal);
        Assert.DoesNotContain(value, text, StringComparison.Ordinal);
        Assert.Contains("minor", text, StringComparison.Ordinal); // the visible field stays

        Assert.Equal(stored, await StoredAsync());
        var verified = await R9Calc.OkAsync(await R9Calc.OpPostAsync(avery.Client, $"{V1}/record-signatures/{signature}/verify", new { }), "verify as Avery");
        Assert.Equal("verified", R9Calc.S(verified, "result"));
        Assert.DoesNotContain(value, verified.ToJsonString(), StringComparison.Ordinal);
    }

    // ============================================================================ SW: the masking-seam route sweep

    private sealed record Seam(R9Calc.Ctx X, R2Pack.Person FieldHidden, R2Pack.Person TypeHidden, Guid TypeHiddenRole, Guid Incident, string Title, string Value, string Corrected,
        Guid Signature, Guid Addendum, Guid Certification, Guid CreatedEvent, Guid AddendumEvent);

    /// <summary>
    /// SI-0010 by the Safety Lead (value, signature, field-change addendum on the hidden field, a certification of it). visible_only rows name
    /// "Safety Lead" and "Field hidden"; a hide rule hides injured_party_name from "Field hidden"; "Type hidden" is named by neither.
    /// </summary>
    private async Task<Seam> SeamAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Jan(20, 9);
        string[] reader = ["pack_records.view", "pack_records.sign", "audit.view", "records.view", "reviews.view"];
        var leadRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Safety Lead", ["pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign"]);
        var fieldRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Field hidden", reader);
        var typeRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Type hidden", reader);
        var lead = await R2Pack.PersonAsync(fx, x, leadRole, "Lena", x.South);
        var fieldHidden = await R2Pack.PersonAsync(fx, x, fieldRole, "Fay");
        var typeHidden = await R2Pack.PersonAsync(fx, x, typeRole, "Tom");
        await RuleOkAsync(x.AdminA, "record_type", SafetyIncident, null, leadRole, "visible_only");
        await RuleOkAsync(x.AdminA, "record_type", SafetyIncident, null, fieldRole, "visible_only");
        await RuleOkAsync(x.AdminA, "field", SafetyIncident, Field, fieldRole, "hide");

        var title = "SI-" + Hex(6).ToUpperInvariant();
        var value = "Pat Lemaire-" + Hex(6).ToUpperInvariant();
        var corrected = "Pat Lemaire-Hart-" + Hex(6).ToUpperInvariant();
        var incident = await IncidentAsync(lead.Client, x, title, value);
        await R9Calc.OkAsync(await R2Pack.SignAsync(lead.Client, incident, "reviewed", fx.Password), "the Safety Lead signs");
        var addendum = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.AddendumAsync(lead.Client, incident, Field, corrected, "Spelling of the name corrected (QA)"), "the field-change addendum"));
        var cert = R9Calc.Id(await R9Calc.OkAsync(await R3Sig.CertifyAsync(lead.Client, R3Sig.CertBody("certified", "pack_record", incident, "Investigation reviewed (QA)", fx.Password,
            R3Sig.CodeOf(lead))), "the Safety Lead certifies the incident"));
        var signature = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.record_signature WHERE pack_record_id = @r", ("r", incident)));
        var created = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM audit.audit_event WHERE action = 'records.packrecord.created' AND entity_id = @r", ("r", incident)));
        var addendumEvent = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM audit.audit_event WHERE action = 'records.packaddendum.added' AND entity_id = @a", ("a", addendum)));
        return new Seam(x, fieldHidden, typeHidden, typeRole, incident, title, value, corrected, signature, addendum, cert, created, addendumEvent);
    }

    private static readonly string[] SeamFragments = ["/pack-records", "/record-signatures", "/certifications", "/audit"];

    private List<(string Template, List<string> Parameters)> SeamRoutes()
    {
        var result = Host(fx).Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Contains("GET"))
            .Select(e => (Template: e.RoutePattern.RawText ?? string.Empty, Parameters: e.Metadata.GetMetadata<MethodInfo>()?.GetParameters().Select(p => p.Name ?? string.Empty).ToList() ?? []))
            .Where(e => SeamFragments.Any(f => e.Template.Contains(f, StringComparison.Ordinal))).ToList();
        foreach (var named in new[] { "/pack-records/{id", "/record-signatures/{id", "/certifications/for-subject", "/audit/events" })
            Assert.Contains(result, r => r.Template.Contains(named, StringComparison.Ordinal)); // the sweep reaches the routes the item names
        return result;
    }

    /// <summary>The route with its {values}: the incident, its signature, its certification or the audit event under their routes; else a random id.</summary>
    private static string Fill(string template, Seam s, Guid auditEvent, bool random)
    {
        return Regex.Replace(template, @"\{(\w+)(:[^}]*)?\}", m =>
        {
            var before = template[..m.Index];
            if (random || m.Groups[1].Value != "id") return Guid.CreateVersion7().ToString();
            if (before.EndsWith("/record-signatures/", StringComparison.Ordinal)) return s.Signature.ToString();
            if (before.EndsWith("/certifications/", StringComparison.Ordinal)) return s.Certification.ToString();
            if (before.EndsWith("/audit/events/", StringComparison.Ordinal)) return auditEvent.ToString();
            if (before.EndsWith("/pack-records/", StringComparison.Ordinal)) return s.Incident.ToString();
            return Guid.CreateVersion7().ToString();
        });
    }

    private static List<string> Urls(string path, string template, List<string> parameters, Dictionary<string, string> query)
    {
        var urls = new List<string> { path };
        var q = parameters.Where(query.ContainsKey).Select(p => $"{p}={Uri.EscapeDataString(query[p])}").ToList();
        if (q.Count > 0) urls.Add(path + "?" + string.Join('&', q));
        if (template.TrimEnd('/').EndsWith("/audit/events", StringComparison.Ordinal))
        {
            urls.Add(path + "?pageSize=200");
            urls.Add($"{path}?entityId={query["subjectId"]}&pageSize=200");
            urls.Add(path + "?entityType=pack_record_addendum&pageSize=200");
            urls.Add(path + "?entityType=record_signature&pageSize=200");
        }

        return urls;
    }

    private static Dictionary<string, string> SeamQuery(Seam s) => new(StringComparer.Ordinal)
    {
        ["type"] = SafetyIncident, ["subjectType"] = "pack_record", ["subjectId"] = s.Incident.ToString(), ["recordId"] = s.Incident.ToString(), ["entityId"] = s.Incident.ToString(),
        ["slotNo"] = "1", ["pageSize"] = "200", ["recordType"] = SafetyIncident, ["q"] = s.Title, ["search"] = s.Title,
    };

    [Fact] // SW: "Field hidden" (the type visible to it, the field hidden) reads every GET route of pack records, record signatures, certifications and audit: never a hidden value; never the key outside /pack-records/types
    public async Task SW_GivenFieldHiddenRole_WhenSweepingReadRoutes_ThenNoHiddenValueOrKey()
    {
        var s = await SeamAsync("r4f3-sw-field");
        var query = SeamQuery(s);
        var violations = new List<string>();
        Assert.Equal(HttpStatusCode.OK, (await s.FieldHidden.Client.GetAsync($"{R2Pack.PackRecords}/{s.Incident}")).StatusCode); // control: the type is visible to the role
        foreach (var (template, parameters) in SeamRoutes())
        {
            var path = Fill(template, s, s.AddendumEvent, random: false);
            foreach (var url in Urls(path, template, parameters, query))
            {
                var res = await s.FieldHidden.Client.GetAsync(url);
                var body = await res.Content.ReadAsStringAsync();
                foreach (var v in new[] { s.Value, s.Corrected, "Pat Lemaire" })
                    if (body.Contains(v, StringComparison.Ordinal)) violations.Add($"GET {url} ({(int)res.StatusCode}) shows the hidden value \"{v}\"");
                if (!template.TrimEnd('/').EndsWith("/pack-records/types", StringComparison.Ordinal) && body.Contains(Field, StringComparison.Ordinal))
                    violations.Add($"GET {url} ({(int)res.StatusCode}) names the hidden field {Field}");
            }
        }

        Assert.True(violations.Count == 0, "the field hidden from the role is seen:\n" + string.Join('\n', violations.Distinct()));
    }

    [Fact] // SW: "Type hidden" (not named by the visible_only rows) reads every GET route: never the incident's id, title, values, signature, addendum or certification id; every {id} route of the incident, its signature, its certification and its audit event answers as for a random id
    public async Task SW_GivenTypeHiddenRole_WhenSweepingReadRoutes_ThenNothingSeenAndSame404()
    {
        var s = await SeamAsync("r4f3-sw-type");
        var query = SeamQuery(s);
        var markers = new Dictionary<string, string>
        {
            ["record id"] = s.Incident.ToString(), ["record title"] = s.Title, ["value"] = s.Value, ["corrected value"] = s.Corrected, ["signature id"] = s.Signature.ToString(),
            ["addendum id"] = s.Addendum.ToString(), ["certification id"] = s.Certification.ToString(),
        };
        var violations = new List<string>();
        // the audit routes are swept FIRST: the sweep's own refused probes of the other routes write security.access_denied rows that keep the
        // probed path (Pipeline.RecordDeniedAsync, by design R6b; a random id leaves an identical row, so no oracle) and would name the ids
        foreach (var (template, parameters) in SeamRoutes().OrderBy(r => r.Template.Contains("/audit", StringComparison.Ordinal) ? 0 : 1))
        {
            var path = Fill(template, s, s.CreatedEvent, random: false);
            foreach (var url in Urls(path, template, parameters, query))
            {
                var res = await s.TypeHidden.Client.GetAsync(url);
                var body = await res.Content.ReadAsStringAsync();
                foreach (var (what, marker) in markers)
                    if (body.Contains(marker, StringComparison.OrdinalIgnoreCase)) violations.Add($"GET {url} ({(int)res.StatusCode}) shows the {what}");
            }

            if (!new[] { s.Incident, s.Signature, s.Certification, s.CreatedEvent }.Any(g => path.Contains(g.ToString(), StringComparison.OrdinalIgnoreCase))) continue;
            var hidden = await NoTraceAsync(await s.TypeHidden.Client.GetAsync(path));
            var random = await NoTraceAsync(await s.TypeHidden.Client.GetAsync(Fill(template, s, s.CreatedEvent, random: true)));
            if (hidden != random) violations.Add($"GET {template} answers the hidden subject {hidden} but a random id {random}");
        }

        Assert.True(violations.Count == 0, "the record of the type hidden from the role is seen:\n" + string.Join('\n', violations.Distinct()));
    }

    [Fact] // SW guard: the signatures list of the record (GET /pack-records/{id}/signatures) carries no signedContent, for a reader the field is hidden from and for the Safety Lead's administrator view
    public async Task SW_Guard_GivenSignedRecord_WhenSignaturesListed_ThenNoSignedContent()
    {
        var s = await SeamAsync("r4f3-sw-list");
        foreach (var c in new[] { s.FieldHidden.Client })
        {
            var text = await TextAsync(await c.GetAsync($"{R2Pack.PackRecords}/{s.Incident}/signatures"));
            Assert.Contains(s.Signature.ToString(), text, StringComparison.OrdinalIgnoreCase); // control: the signature is listed
            Assert.DoesNotContain("signedContent", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("signed_content", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // SW (review task subject): a review task on the hidden incident (template assignee role "Type hidden"): the role's task list and the task by id never name the incident (its id or title)
    public async Task SW_GivenReviewTaskOnHiddenRecord_WhenTypeHiddenReadsTasks_ThenIncidentNotNamed()
    {
        var s = await SeamAsync("r4f3-sw-review");
        var clockCode = Code();
        await TemplateAsync(s.X.AdminA, Version(3), code: clockCode);
        var template = R9Calc.Id(await R9Calc.OkAsync(await s.X.AdminA.PostAsync(ReviewTemplates, new Dictionary<string, object?>
        {
            ["code"] = Code(), ["name"] = "Incident review " + Hex(4), ["assigneeRoleId"] = s.TypeHiddenRole, ["clockTemplateCode"] = clockCode, ["subjectKinds"] = new[] { "pack_record" },
            ["batchAllowed"] = false, ["signatureRequired"] = false, ["justificationMinLength"] = 10, ["createOnEventCode"] = null,
        }), "review template on pack records"));
        // Run 9 R5-FIX (disclosed amendment, register K700): L4 refuses a review task on a record the creator cannot see, and the administrator is not
        // named by the type's visible_only rows; the task is created by a reviewer of a role the rows name (pack_records.view, reviews.create). The
        // assertions (the "Type hidden" role's reads never name the incident) are unchanged
        var reviewerRole = await CustodyQa.CustomRoleAsync(s.X.AdminA, "Incident reviewer", ["pack_records.view", "reviews.view", "reviews.create"]);
        await RuleOkAsync(s.X.AdminA, "record_type", SafetyIncident, null, reviewerRole, "visible_only");
        var reviewer = await R2Pack.PersonAsync(fx, s.X, reviewerRole, "Rhea", s.X.South);
        var task = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(reviewer.Client, ReviewTasks, new Dictionary<string, object?>
        {
            ["templateId"] = template, ["siteId"] = s.X.South, ["subjectKind"] = "pack_record", ["subjectId"] = s.Incident, ["batchRef"] = null, ["batchItems"] = null,
        }), "review task on the incident"));
        foreach (var url in new[] { $"{ReviewTasks}?state=open", $"{ReviewTasks}/{task}" })
        {
            var res = await s.TypeHidden.Client.GetAsync(url);
            var text = await TextAsync(res);
            Assert.DoesNotContain(s.Incident.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(s.Title, text, StringComparison.Ordinal);
        }
    }

    // ============================================================================ M098: the unique index with a pre-check of duplicate successors

    private static string FindBackend()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Wrenchwell.sln"))) return dir.FullName;
        throw new InvalidOperationException("backend/Wrenchwell.sln not found above the test output");
    }

    /// <summary>M098 and every later migration naming supersedes_certification_id, in number order (the text the fix ships).</summary>
    private static List<(string Name, string Text)> SuccessorMigrations()
    {
        var dir = Path.Combine(FindBackend(), "src", "Wrenchwell.Data", "Migrations", "Sql");
        var list = Directory.GetFiles(dir, "M*.sql")
            .Select(f => (Name: Path.GetFileName(f), Number: Regex.Match(Path.GetFileName(f), @"^M(\d+)_") is { Success: true } m ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0,
                Text: File.ReadAllText(f)))
            .Where(f => f.Number >= 98 && f.Text.Contains("supersedes_certification_id", StringComparison.Ordinal)).OrderBy(f => f.Number).Select(f => (f.Name, f.Text)).ToList();
        Assert.True(list.Count >= 1 && list[0].Name.StartsWith("M098_", StringComparison.Ordinal), "M098 names supersedes_certification_id");
        return list;
    }

    /// <summary>A certification of a truck (the predecessor), recorded through the API.</summary>
    private async Task<(R9Calc.Ctx X, Guid Cert)> CertificationAsync(string key)
    {
        var x = await R3Sig.OrgAsync(fx, key);
        Now = R3Sig.Day16(8);
        var dana = await R3Sig.SignerAsync(fx, x, "Dana");
        var truck = await R2Pack.AssetAsync(fx, x, x.South, "Truck 14", "TRK");
        Now = R3Sig.Day16(9);
        var cert = R9Calc.Id(await R9Calc.OkAsync(await R3Sig.CertifyAsync(dana.Client, R3Sig.CertBody("certified", "asset", truck, "Repair checked on the road test (QA)", fx.Password,
            R3Sig.CodeOf(dana))), "certify the truck"));
        return (x, cert);
    }

    private static async Task PrepareAsync(NpgsqlConnection su)
    {
        await Sql.ExecAsync(su, "ALTER TABLE app.certification DISABLE TRIGGER USER");
        await Sql.ExecAsync(su, "DROP INDEX IF EXISTS app.ux_certification_supersedes");
    }

    private static async Task<Exception?> RunMigrationsAsync(NpgsqlConnection su)
    {
        try
        {
            foreach (var (_, text) in SuccessorMigrations()) await Sql.ExecAsync(su, text);
            return null;
        }
        catch (PostgresException ex)
        {
            return ex;
        }
    }

    [Fact] // M098: two certifications superseding the same predecessor (set-up SQL in a rolled-back superuser transaction, the unique index dropped first): the migration fails with a message naming both duplicate successors
    public async Task M098_GivenDuplicateSuccessors_WhenMigrationRuns_ThenFailsNamingThem()
    {
        var (x, cert) = await CertificationAsync("r4f3-m098-dup");
        var s1 = Guid.CreateVersion7();
        var s2 = Guid.CreateVersion7();
        await using var su = await fx.OpenAsync(DbRole.Super);
        await using var tx = await su.BeginTransactionAsync();
        await PrepareAsync(su);
        await Sql.ExecAsync(su, "CREATE TEMP TABLE qa_m098 ON COMMIT DROP AS SELECT * FROM app.certification WHERE id = @c", ("c", cert));
        foreach (var id in new[] { s1, s2 })
        {
            await Sql.ExecAsync(su, "UPDATE qa_m098 SET id = @i, supersedes_certification_id = @c", ("i", id), ("c", cert));
            await Sql.ExecAsync(su, "INSERT INTO app.certification SELECT * FROM qa_m098");
        }

        Assert.Equal(2L, await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM app.certification WHERE supersedes_certification_id = @c", ("c", cert))); // set-up control
        var ex = await RunMigrationsAsync(su) as PostgresException;
        Assert.True(ex is not null, "the migration runs on duplicate successors without an error");
        var message = $"{ex!.MessageText} {ex.Detail} {ex.Hint}";
        Assert.True(message.Contains(s1.ToString(), StringComparison.OrdinalIgnoreCase) && message.Contains(s2.ToString(), StringComparison.OrdinalIgnoreCase),
            $"the error names both duplicate successors {s1} and {s2}: {message}");
        await tx.RollbackAsync();
    }

    [Fact] // M098 guard: on clean data (index dropped in a rolled-back superuser transaction) the migration text succeeds and ux_certification_supersedes exists again
    public async Task M098_Guard_GivenCleanData_WhenMigrationRuns_ThenIndexCreated()
    {
        await CertificationAsync("r4f3-m098-clean");
        await using var su = await fx.OpenAsync(DbRole.Super);
        await using var tx = await su.BeginTransactionAsync();
        await PrepareAsync(su);
        var ex = await RunMigrationsAsync(su);
        Assert.True(ex is null, $"the migration on clean data: {ex?.Message}");
        Assert.Equal(1L, await Sql.ScalarAsync<long>(su, "SELECT count(*) FROM pg_indexes WHERE schemaname = 'app' AND indexname = 'ux_certification_supersedes'"));
        await tx.RollbackAsync();
    }
}
