using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Prm;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R6 QA helpers for SAF-68 (retention defaults, RS retention) and SAF-71 (no automation on regulated pack records, RS automation)
/// (QA26, red first; Functional Spec Safety R6 3, 5, 8; Addendum S23, S27, S34; forks F502, F522, F527, F542, F545, C-7, C-15, C-21). Seams
/// (each lives here once; the Developer honours them or raises them), on top of R12R6Support.cs K1 to K7:
/// K-RET1. Retention dates: a permit's cancelled_at is the DATABASE clock (R2 M6), so the stamp tests run in R12Prc.NowWorldAsync (IClock aligned
///     to the database clock, the fixture permit pack permits_r2.pack.json dated 2026-01-01: cse_entry 12 months, hot work 1 day, record types
///     "&lt;pack&gt;_permit_&lt;template&gt;" per F683) and the entries' fixed dates (CS-0031 cancelled 2027-03-10, acknowledgment 2027-04-01, HW-0102
///     2027-03-15) become "the cancel day" / "the approval day" (site-local) - the arithmetic is the entries' (12 months, 6 months, 1 day).
/// K-RET2. Floor acknowledgment (S23, F542, SAF-68 AC2/AC3): POST /records/retention/acknowledgments {recordTypeId, periodValue, periodUnit,
///     reason} (X-Client-Operation-Id) by a holder of retention.acknowledge_floor (role template grant, F537) answers 201 {id, status "pending",
///     acknowledgedBy, acknowledgedAt} and writes records.retentionfloor.acknowledged in the same transaction; a caller without the verb is 403
///     retention_acknowledge_forbidden "You need the right to acknowledge a retention floor." and nothing is written. A proposal below the floor
///     (POST /records/proposals) WITH a reason by a proposer who does not hold the verb, while no pending holder acknowledgment of the same
///     type and period exists, is 409 retention_acknowledgment_required "A person with the right to acknowledge a retention floor must approve
///     a shorter period." and writes no proposal, no acknowledgment row and no audit row. With a pending holder acknowledgment of the same type
///     and period the proposal is accepted and joined to it; administrator B's approval applies it (status applied, effective from the
///     approval day, later stamps only); the record type banner reads "Shorter than the source floor, acknowledged by {holder} on {date}".
/// K-RET3. Run 12 R6 (Developer ruling F912, QA set-up change disclosed): retention status of one record on the ONE route GET
///     /pack-records/{id}/retention (the record's visibility; unknown-id 404) answers {retainUntil (yyyy-MM-dd or null), status, text}; a type with no stated period (a "none stated" manifest line, no policy) answers retainUntil null and
///     text "No period stated by the source; kept until you set one"; an unknown id and another organization's id answer the SAME 404 body.
/// K-RET4. Legal holds take scopeKind record on a permit id and a pack record id (POST /records/holds, records.administer all sites); a held stamp
///     reads status held and the record cannot be deleted. Bravo naming an Alpha id gets the unknown-id 404 body.
/// K-RET5. Loader floors (F523, F542, C-7): a newer content version of the permit fixture raising cse_entry to 24 months lands as a new
///     pack_default policy version (new cancellations only); a version lowering it to 6 months is refused retention_floor_lowered (never
///     pack_floor_lowered) with a problem naming the template code cse_entry (S41 name for the confined-space permit) and nothing written.
/// K-RET6. Matrix records (SAF-68 M5, SAF-71 M1): one record per registered REGULATED Safety pack record type (rules.record_type pack_code
///     'safety%', table app.pack_record) created by a person: lockout_record through POST /lockout-records (a no-procedure reason),
///     procedure_exchange through POST /procedure-exchanges, energy_control_procedure through POST /procedures (its header), every other type
///     through POST /pack-records with the required fields of its newest shipped layout filled by kind (<see cref="R6Ret.FillRequired"/>).
/// K-RET7. Rules (SAF-71 AC1, AC5): no automation trigger reaches a pack record or a clock today, so the guard is proven at the evaluator seam
///     (AutomationEvaluator.FactsAsync("pack_record" | "review_task", id) then ActionRefusalAsync): every non-notify action, an unknown kind
///     (sign, mute_escalation) and a set_field on a clock field is refused (denied_regulated, or denied_safeguard = not an action kind or a
///     never-settable field); notify passes; app.automation_actions_valid refuses the unknown kinds. The signing itself by a rule actor is the
///     F502 person-only refusal (403 regulated_action_person_only, one records.regulatedaction.refused row, actor_kind rule).
/// K-RET8. SAF-71 actor kinds: AI (ai), rule (rule), service account (api) and import (a user with source import_batch) - the four of the
///     matrix; F502 code and event for every regulated write (never human_only, documents.revision.refused or permits.permit.refused); the
///     protected asset flag keeps its Run 9 refusal (403 protected_attribute_person_only, assets.packflag.refused per row).
/// </summary>
public static class R6Ret
{
    public const string Acknowledgments = R2Pack.Acknowledgments;
    // Run 12 R6 (Developer ruling F912): ONE retention status route, record scoped: GET /pack-records/{id}/retention
    public const string StatusPath = R2Pack.PackRecords;
    public const string AckRequired = "retention_acknowledgment_required";
    public const string AckRequiredText = "A person with the right to acknowledge a retention floor must approve a shorter period.";
    public const string AckForbidden = "retention_acknowledge_forbidden";
    public const string AckForbiddenText = "You need the right to acknowledge a retention floor.";
    public const string BelowFloor = "retention_below_floor";
    public const string FloorLowered = "retention_floor_lowered";
    public const string NoneStatedText = "No period stated by the source; kept until you set one";
    public const string ArchiveReason = "Site records are held in the corporate archive";

    /// <summary>The four actor kinds of SAF71-M1 (K-RET8): (kind, source, audit actor_kind).</summary>
    public static readonly (ActorKind Kind, string Source, string DbKind)[] FourKinds =
    [
        (ActorKind.Ai, "ai", "ai"), (ActorKind.Rule, "rule", "rule"), (ActorKind.ServiceAccount, "api", "service_account"), (ActorKind.User, "import_batch", "user"),
    ];

    public static Guid ActorFor(ActorKind kind, Guid user) => kind == ActorKind.User ? user : Guid.CreateVersion7();

    public static Task<HttpResponseMessage> AcknowledgeAsync(ApiClient c, Guid typeId, int value, string unit, string? reason = ArchiveReason, string? op = null) =>
        R9Calc.OpPostAsync(c, Acknowledgments, new Dictionary<string, object?> { ["recordTypeId"] = typeId, ["periodValue"] = value, ["periodUnit"] = unit, ["reason"] = reason }, op);

    public static Task<HttpResponseMessage> StatusAsync(ApiClient c, Guid record) => c.GetAsync($"{StatusPath}/{record}/retention");

    public static Task<HttpResponseMessage> HoldAsync(ApiClient c, Guid record, string reason = "Litigation hold (QA)") =>
        R9Calc.OpPostAsync(c, R2Pack.Holds, new { scopeKind = "record", scopeRecordTypeId = (Guid?)null, scopeRecordId = record, reason });

    /// <summary>"retain_until|status" of every stamp of the record (organization context).</summary>
    public static Task<List<string>> StampsAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT to_char(retain_until, 'YYYY-MM-DD') || '|' || status FROM rules.retention_stamp WHERE record_id = @r ORDER BY created_at", ("r", record)));

    public static Task<long> AckRowsAsync(TestDatabase fx, Guid org, Guid type) =>
        fx.CountAsync(org, "SELECT count(*) FROM rules.retention_acknowledgment WHERE record_type_id = @t", ("t", type));

    public static Task<long> ProposalAuditsAsync(TestDatabase fx, Guid org) => R9Calc.AuditAsync(fx, org, "retention_policy.proposed");

    public static Task<long> OverridesAsync(TestDatabase fx, Guid org, Guid type) =>
        fx.CountAsync(org, "SELECT count(*) FROM rules.retention_policy WHERE org_id = @o AND record_type_id = @t AND scope = 'org_override'", ("o", org), ("t", type));

    /// <summary>The pack's permit record type whose code ends with the template code (F683: one type per pack permit template).</summary>
    public static Task<Guid> PermitTypeIdAsync(TestDatabase fx, string pack, string template) => R12Pack.OwnerAsync<Guid>(fx,
        "SELECT id FROM rules.record_type WHERE pack_code = @p AND table_name = 'app.work_order_permit' AND right(code, char_length(@t)) = @t", ("p", pack), ("t", template));

    /// <summary>A person of the world holding the safety_coordinator template (pack_records verbs and retention.acknowledge_floor) at Plant 1.</summary>
    public static async Task<R2Pack.Person> CoordinatorAsync(TestDatabase fx, R9Calc.Ctx x, string who = "Dana")
    {
        await R12Rec.ShippedOnAsync(fx, x); // the shipped energy control file carries the safety_coordinator template (the fixture permit world does not)
        var p = await R2Pack.BaselinePersonAsync(fx, x, BaselineRoles.Technician, who, x.South);
        await R12R6.GrantAsync(x, p, R12R6.SafetyCoordinator, x.South);
        // Run 12 Gate 4 (disclosed amendment, F1070): a retention acknowledgment is organization-level, so the holder rule (F1061) needs
        // retention.acknowledge_floor on ALL sites; the Safety Coordinator template grants it at Plant 1 only, so the holder also gets the verb on
        // all sites (set-up only; every assertion of the callers is kept)
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"{R2Pack.V1}/users/{p.Id}/role-assignments",
            new { roleId = await R4P.RoleAsync(x, "retention.acknowledge_floor"), allSites = true, siteIds = (Guid[]?)null, reason = "Acknowledges retention floors for the organization (QA set-up, F1070)" }),
            $"{who} acknowledges retention floors on all sites");
        return p;
    }

    // ------------------------------------------------------------------------------------------- matrix records (K-RET6)

    /// <summary>The registered regulated Safety pack record types (code), ordered.</summary>
    public static Task<List<string>> RegulatedSafetyTypesAsync(TestDatabase fx) =>
        R12Pack.OwnerRowsAsync(fx, """
            SELECT code FROM rules.record_type WHERE pack_code LIKE 'safety%' AND table_name = 'app.pack_record' AND regulated ORDER BY code
            """);

    /// <summary>The newest shipped layout of <paramref name="type"/> (null when none).</summary>
    public static JsonElement? Layout(string type) =>
        R12R6.Shipped("record_layouts").Where(l => l.GetProperty("record_type_code").GetString() == type)
            .OrderByDescending(l => l.TryGetProperty("layout_version", out var v) ? v.GetInt32() : 0).Cast<JsonElement?>().FirstOrDefault();

    /// <summary>The required fields (required true or required_at create) of the newest shipped layout, filled by kind.</summary>
    public static Dictionary<string, object?> FillRequired(string type, Guid person, Guid asset, Guid? documentRef = null)
    {
        var f = new Dictionary<string, object?>();
        if (Layout(type) is not { } layout || !layout.TryGetProperty("fields", out var fields)) return f;
        foreach (var field in fields.EnumerateArray())
        {
            var required = field.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.True;
            if (!required) continue;
            var code = field.GetProperty("code").GetString()!;
            var kind = field.GetProperty("kind").GetString();
            var max = field.TryGetProperty("max_length", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetInt32() : 80;
            f[code] = kind switch
            {
                "bool" => "true",
                "date" => "2027-03-10",
                "datetime" => "2027-03-10T15:00:00Z",
                "user_ref" => person.ToString(),
                "asset_ref" => asset.ToString(),
                // Run 12 R6 (Developer ruling F965): a document_ref names a procedure of the organization when the caller gives one
                "document_ref" when documentRef is { } docRef => docRef.ToString(),
                "choice" => field.GetProperty("choices").EnumerateArray().First().GetString(),
                "list" => FirstListValue(field),
                "number" => "1",
                _ => ("QA26 " + type)[..Math.Min(max, ("QA26 " + type).Length)],
            };
        }

        return f;
    }

    private static string? FirstListValue(JsonElement field)
    {
        var list = field.TryGetProperty("list", out var l) ? l.GetString() : field.TryGetProperty("list_code", out var lc) ? lc.GetString() : null;
        var item = list is null ? null : R12R6.ShippedItem("config_lists", list);
        return item is { } i && i.TryGetProperty("values", out var v) ? v.EnumerateArray().Select(x => x.TryGetProperty("code", out var c) ? c.GetString() : x.GetString()).FirstOrDefault() : null;
    }

    /// <summary>
    /// K-RET6: one record of <paramref name="type"/> at Plant 1 made by a person (<paramref name="maker"/>, or administrator A for the procedure
    /// header); null with the refusal text when the set-up cannot make it (the matrix fails naming the type).
    /// </summary>
    public static async Task<(Guid? Id, string Why)> MakeAsync(TestDatabase fx, R12R6.World w, string type, R2Pack.Person maker, Guid asset)
    {
        HttpResponseMessage res;
        switch (type)
        {
            case R12Lock.Type:
            {
                var wo = await R12Proc.OrderOnAsync(fx, w.X, asset, "M5 lockout order (QA26)");
                await R9Calc.OkAsync(await R12Proc.MoveAsync(w.Alex, wo, "approve"), "approve the order");
                res = await R12Lock.CreateAsync(maker.Client, R12Lock.CreateBody(wo, noProcedureReason: "No procedure written for this one-off job (QA26)"));
                break;
            }

            case R12Lock.ExchangeType:
            {
                var wo = await R12Proc.OrderOnAsync(fx, w.X, asset, "M5 contractor order (QA26)");
                await R9Calc.OkAsync(await R12Proc.MoveAsync(w.Alex, wo, "approve"), "approve the order");
                res = await R12Lock.CreateExchangeAsync(maker.Client, R12Lock.ExchangeBody(wo));
                break;
            }

            case "lockout_inspection":
            {
                // Run 12 R6 (Developer ruling F965): an inspection names an approved energy control procedure in force on its date (document_ref,
                // the procedure document the R3 inspection tests send), a date that is not after the site's today, and an eligible inspector
                // (qualified, outside the procedure's user set: authorized on another procedure, as the R3 world's Bao). As R12Proc.LibAsync
                // (REG-R12-04) the people are made two days before, the procedure is drafted the day before and approved at the test's own instant,
                // so the test's day never moves on (an earlier audit day after a later one is never sealed while the day stays open, F964)
                var keep = Now;
                Now = keep.AddDays(-R12Proc.SetUpLeadDays);
                var author = await R4P.PersonAsync(fx, w.X, "Marcus", [w.Plant1], R12Proc.AuthorVerbs);
                var approver = await R4P.PersonAsync(fx, w.X, "Pat", [w.Plant1], R12Proc.ApproverVerbs);
                var inspector = await R4P.PersonAsync(fx, w.X, "Bao", [w.Plant1], R12Insp.InspectorVerbs);
                var lib = new R12Proc.Lib(w.X, author, approver, maker, asset);
                var (doc, _) = await R12Proc.ApprovedAsync(fx, lib, "QA26-I" + Hex(4).ToUpperInvariant(), keep);
                var other = await R12Proc.CreateOkAsync(author.Client, w.Plant1, "QA26-J" + Hex(4).ToUpperInvariant(), "the other procedure the inspector is authorized on");
                await R12Proc.ScopedAsync(fx, lib, inspector.Id, other.Doc, 1, "authorized", R12Proc.Day(Now));
                Now = Now.AddHours(1);
                var fields = FillRequired(type, inspector.Id, asset, doc);
                fields["occurred_at"] = R12Insp.Iso(Now.AddMinutes(-30));
                res = await R12R6.CreateAsync(maker.Client, R12R6.Body(type, w.Plant1, "M-" + type, fields, asset));
                break;
            }

            case "energy_control_procedure":
            {
                res = await R12Proc.CreateAsync(w.Alex, R12Proc.ProcBody(w.Plant1, "QA26-" + Hex(4).ToUpperInvariant()));
                if (!res.IsSuccessStatusCode) return (null, $"{(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
                var made = await R12Rec.CreatedAsync(res, "procedure");
                return (R9Calc.G(made, "headerRecordId") ?? await R12Proc.HeaderAsync(w.Alex, R9Calc.Id(made), 1), string.Empty);
            }

            default:
                res = await R12R6.CreateAsync(maker.Client, R12R6.Body(type, w.Plant1, "M-" + type, FillRequired(type, maker.Id, asset), asset));
                break;
        }

        return res.IsSuccessStatusCode ? (R9Calc.Id(await R12Rec.CreatedAsync(res, type)), string.Empty) : (null, $"{(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    public static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>
/// Run 12 R6 (QA26, red first): SAF-68 retention defaults for pack record types (matrices M1 to M5; RS retention). Contract: R12R6Support.cs
/// K1 to K7 and R6Ret K-RET1 to K-RET6 above. Red today: no R6 record types or retention lines, no holder-only acknowledgment (the proposer's own
/// reason is accepted, PEN-15), no retention status route, holds do not reach permits.
/// </summary>
public sealed class R6RetentionTests(TestDatabase fx)
{
    // ============================================================================ AC1 (M1)

    [Fact] // SAF-68-AC1 M1: every registered Safety record type (pack_code safety%) in Alpha after switch-on has a manifest retention line (a citation and a period or keep, or the text "none stated..."); every manifest record type is registered; a type without one fails by name
    public async Task SAF68_AC1_GivenSafetyCatalog_WhenListed_ThenEveryTypeHasRetentionLine()
    {
        var w = await R12R6.WorldAsync(fx, "68ac1");
        var manifest = R12R6.Shipped("record_types").ToDictionary(t => t.GetProperty("code").GetString()!, t => t);
        foreach (var expected in new[] { R12R6.PpeAssessment, R12R6.PpeTraining, R12R6.Incident })
            Assert.True(manifest.ContainsKey(expected), $"M1: the shipped Safety manifest carries the R6 record type {expected}");

        var missing = new List<string>();
        foreach (var (code, t) in manifest)
        {
            if (!t.TryGetProperty("retention", out var r)) { missing.Add(code + " (no retention key)"); continue; }
            var ok = r.ValueKind == JsonValueKind.String
                ? r.GetString()!.StartsWith("none stated", StringComparison.Ordinal)
                : r.ValueKind == JsonValueKind.Object && r.TryGetProperty("citation", out var c) && !string.IsNullOrWhiteSpace(c.GetString())
                  && (r.TryGetProperty("period_value", out _) || r.TryGetProperty("keep", out _));
            if (!ok) missing.Add(code + " " + r.GetRawText());
        }

        Assert.True(missing.Count == 0, "M1: types without a retention line: " + string.Join(" || ", missing));
        foreach (var r6 in new[] { R12R6.PpeAssessment, R12R6.PpeTraining, R12R6.Incident })
        {
            var r = manifest[r6].GetProperty("retention");
            Assert.True(r.ValueKind == JsonValueKind.String ? r.GetString()!.StartsWith("none stated", StringComparison.Ordinal) : r.TryGetProperty("keep", out var k) && k.GetBoolean(),
                $"spec 2: {r6} keeps by default (none stated, no policy row): {r.GetRawText()}");
        }

        var registered = await R12Pack.OwnerRowsAsync(fx, "SELECT code FROM rules.record_type WHERE pack_code LIKE 'safety%' AND table_name = 'app.pack_record' ORDER BY code");
        var notRegistered = manifest.Keys.Where(k => manifest[k].TryGetProperty("table", out var tb) && tb.GetString() == "app.pack_record" && !registered.Contains(k)).ToList();
        var notInManifest = registered.Where(k => !manifest.ContainsKey(k)).ToList();
        Assert.True(notRegistered.Count == 0 && notInManifest.Count == 0,
            $"M1: counts equal ({registered.Count} registered pack record types): not registered [{string.Join(", ", notRegistered)}], registered without a manifest line [{string.Join(", ", notInManifest)}]");
        Assert.NotEqual(Guid.Empty, w.Org);
    }

    // ============================================================================ AC2

    [Fact] // SAF-68-AC2: CS-0031 cancelled -> retain_until = cancel day + 12 months; Alex proposing 6 months without a reason 422 retention_below_floor; with the reason "Site records are held in the corporate archive" but no holder acknowledgment 409 retention_acknowledgment_required (text); nothing changes (no proposal, acknowledgment row, override or audit row)
    public async Task SAF68_AC2_GivenCancelledCse_WhenShorterProposedWithoutHolder_Then422Then409NothingChanges()
    {
        var w = await R12Prc.NowWorldAsync(fx, "68ac2");
        var cse = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, cse, "CS-0031");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p, "Entry complete"), "CS-0031 cancelled");
        var cancelled = Ts(await RowAsync(fx, w.X.Org, p), "cancelled_at")!.Value;
        Assert.Equal([$"{R12Prc.Months(cancelled, 12)}|active"], (await R6Ret.StampsAsync(fx, w.X.Org, p)).Select(s => s.Split('|')[0] + "|active").ToList());

        var type = await R6Ret.PermitTypeIdAsync(fx, w.Pack, Cse);
        await R9Calc.RefusedAsync(await R2Pack.ProposeAsync(w.X.AdminA, R2Pack.ProposalBody(type, 6, "month")), 422, R6Ret.BelowFloor, null, "6 months without a reason");
        var proposals = await R6Ret.ProposalAuditsAsync(fx, w.X.Org);
        var seq = await R12R6.SeqAsync(fx, w.X.Org);
        await R9Calc.RefusedAsync(await R2Pack.ProposeAsync(w.X.AdminA, R2Pack.ProposalBody(type, 6, "month", ackReason: R6Ret.ArchiveReason)), 409, R6Ret.AckRequired, R6Ret.AckRequiredText,
            "Alex (no retention.acknowledge_floor) with a reason");
        Assert.Equal(0L, await R6Ret.AckRowsAsync(fx, w.X.Org, type));
        Assert.Equal(proposals, await R6Ret.ProposalAuditsAsync(fx, w.X.Org));
        Assert.Equal(0L, await R6Ret.OverridesAsync(fx, w.X.Org, type));
        Assert.Empty(await R12R6.AuditSinceAsync(fx, w.X.Org, seq));
        Assert.Equal(R12Prc.Months(cancelled, 12), (await R6Ret.StampsAsync(fx, w.X.Org, p))[0].Split('|')[0]);
    }

    // ============================================================================ AC3

    [Fact] // SAF-68-AC3: Dana (retention.acknowledge_floor through the Safety Coordinator template) acknowledges 6 months; Alex proposes, Bea approves: permits cancelled from the approval day get 6 months, CS-0031 keeps its 12-month stamp (never lowered), the banner names Dana and the day, one records.retentionfloor.acknowledged; a user without the verb 403 retention_acknowledge_forbidden (text), nothing written
    public async Task SAF68_AC3_GivenHolderAcknowledgment_WhenApproved_ThenForwardOnlyAndBanner()
    {
        var w = await R12Prc.NowWorldAsync(fx, "68ac3");
        var dana = await R6Ret.CoordinatorAsync(fx, w.X, "DanaOrtiz");
        var cse = await PublishedAsync(fx, w, Cse);
        var cs31 = await CurrentCseAsync(fx, w, cse, "CS-0031");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, cs31, "Entry complete"), "CS-0031 cancelled");
        var before = (await R6Ret.StampsAsync(fx, w.X.Org, cs31)).Single().Split('|')[0];
        var type = await R6Ret.PermitTypeIdAsync(fx, w.Pack, Cse);

        await R9Calc.RefusedAsync(await R6Ret.AcknowledgeAsync(w.Pat.Client, type, 6, "month"), 403, R6Ret.AckForbidden, R6Ret.AckForbiddenText, "Pat (no verb) acknowledges");
        Assert.Equal(0L, await R6Ret.AckRowsAsync(fx, w.X.Org, type));

        var ack = await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(dana.Client, type, 6, "month"), "Dana acknowledges the shorter period");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.X.Org, R12R6.FloorAcknowledged, R9Calc.Id(ack)));
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.ProposeAsync(w.X.AdminA, R2Pack.ProposalBody(type, 6, "month", ackReason: R6Ret.ArchiveReason)), "Alex proposes 6 months"));
        await R9Calc.OkAsync(await R2Pack.ApproveProposalAsync(w.X.AdminB, proposal), "Bea approves");
        var approvalDay = R12Prm.SiteDay(Now);

        Assert.Equal(before, (await R6Ret.StampsAsync(fx, w.X.Org, cs31)).Single().Split('|')[0]);
        var later = await CurrentCseAsync(fx, w, cse, "CS-0040");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, later, "Entry complete"), "CS-0040 cancelled after the approval");
        var laterCancel = Ts(await RowAsync(fx, w.X.Org, later), "cancelled_at")!.Value;
        Assert.Equal(R12Prc.Months(laterCancel, 6), (await R6Ret.StampsAsync(fx, w.X.Org, later)).Single().Split('|')[0]);

        // Run 12 R6 (QA set-up fix, B28): GET /records/record-types answers a JSON array, which R9Calc.OkAsync reads as an empty object; the body text is read
        var typesRes = await w.X.AdminA.GetAsync(R2Pack.RecordTypes);
        var types = await typesRes.Content.ReadAsStringAsync();
        Assert.True(typesRes.IsSuccessStatusCode, $"GET record types: {(int)typesRes.StatusCode} {types}");
        Assert.Contains($"Shorter than the source floor, acknowledged by {dana.Name} on {R6Ret.Day(approvalDay)}", types, StringComparison.Ordinal);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.X.Org, R12R6.FloorAcknowledged));
        Assert.Equal(1L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM rules.retention_acknowledgment WHERE record_type_id = @t AND status = 'applied' AND acknowledged_by = @d",
            ("t", type), ("d", dana.Id)));
    }

    // ============================================================================ AC4 (M2)

    [Fact] // SAF-68-AC4 M2: HW-0102 (hot work under a covered process) is unstamped while open, stamped cancel day + 1 day at cancel (S34 anchor cancelled, C-15); a legal hold on it holds the stamp and the record cannot be deleted
    public async Task SAF68_AC4_GivenCoveredHotWork_WhenOpenThenCancelledAndHeld_ThenOneDayStampAndHeld()
    {
        var w = await R12Prc.NowWorldAsync(fx, "68ac4");
        var covered = await PublishedAsync(fx, w, HotCovered);
        var pump = await R2Pack.AssetAsync(fx, w.X, w.X.South, "Reactor feed pump P-101", "P101");
        await R9Calc.OkAsync(await R4P.AssetFlagAsync(w.X.AdminA, pump, w.Flag, "Covered process (QA26)"), "flag P-101 covered");
        var hw = await CurrentHotAsync(fx, w, covered, pump, "HW-0102");
        Assert.Empty(await R6Ret.StampsAsync(fx, w.X.Org, hw));
        await DbTimesAsync(fx, w.X.Org, hw, -60, 360); // Run 12 Gate 4 (disclosed amendment, F1075): work_ended_at lies between the issue and now (F1058), so issued_at moves back first
        await R12Rec.CreatedAsync(await WorkEndedAsync(w.Ivan.Client, hw, (await R12Rec.DbNowAsync(fx)).AddMinutes(-31)), "work ended 31 minutes ago (the S17d anchor)");
        await R9Calc.OkAsync(await CancelAsync(w.Ivan.Client, hw, "Hot work complete"), "HW-0102 cancelled (the entry's close, C-15)");
        var cancelled = Ts(await RowAsync(fx, w.X.Org, hw), "cancelled_at")!.Value;
        Assert.Equal(R12Prc.Days(cancelled, 1), (await R6Ret.StampsAsync(fx, w.X.Org, hw)).Single().Split('|')[0]);

        await R9Calc.OkAsync(await R6Ret.HoldAsync(w.X.AdminA, hw), "legal hold on HW-0102 (K-RET4)");
        Assert.Equal("held", (await R6Ret.StampsAsync(fx, w.X.Org, hw)).Single().Split('|')[1]);
        var ex = await fx.AsAppAsync(w.X.Org, c => R9Calc.TryAsync(c, "DELETE FROM app.work_order_permit WHERE id = @p", ("p", hw)));
        Assert.True(ex is not null, "the purge (delete) of the held permit is refused");
        Assert.Equal(1L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.work_order_permit WHERE id = @p", ("p", hw)));
    }

    [Fact] // SAF-68-AC4 M2: a PPE hazard-assessment certification signed on 2027-02-01 has no stamp and its retention status on GET /pack-records/{id}/retention (F912) reads "No period stated by the source; kept until you set one" (K-RET3)
    public async Task SAF68_AC4_GivenSignedPpeCertification_WhenStatusRead_ThenNoneStatedNoStamp()
    {
        var w = await R12R6.WorldAsync(fx, "68ac4p");
        var asset = await R2Pack.AssetAsync(fx, w.X, w.Plant1, "Paint booth", "PB1");
        Now = R12R6.Chi(2027, 2, 1, 9);
        // Run 12 R6 (QA set-up fix, B28): assessed_on is required at certify, not at create (SAF-07 AC2 creates a draft without it), so FillRequired
        // leaves it out; the certification needs it, so the set-up gives it (no assertion changes)
        var fields = R6Ret.FillRequired(R12R6.PpeAssessment, w.Dana.Id, asset);
        fields["assessed_on"] = "2027-01-25";
        var rec = await R12R6.CreatedIdAsync(w.Dana.Client, R12R6.Body(R12R6.PpeAssessment, w.Plant1, "PPE-0001", fields, asset), "PPE certification");
        await R3Sig.SignOkAsync(fx, w.Dana, rec, 1, what: "Dana certifies");
        Assert.Empty(await R6Ret.StampsAsync(fx, w.Org, rec));
        var status = await R9Calc.OkAsync(await R6Ret.StatusAsync(w.Alex, rec), "retention status");
        Assert.Null(R9Calc.S(status, "retainUntil"));
        Assert.Contains(R6Ret.NoneStatedText, status.ToJsonString(), StringComparison.Ordinal);
    }

    // ============================================================================ AC5

    [Fact] // SAF-68-AC5 (K-RET5, C-7): content v2 raising cse_entry to 24 months lands (new cancellations 24 months, CS-0031 keeps its 12-month stamp); v3 lowering to 6 months is refused retention_floor_lowered naming cse_entry; nothing written
    public async Task SAF68_AC5_GivenV2RaisesV3Lowers_WhenLoaded_ThenV2ForNewOnlyV3Refused()
    {
        var w = await R12Prc.NowWorldAsync(fx, "68ac5");
        var cse = await PublishedAsync(fx, w, Cse);
        var cs31 = await CurrentCseAsync(fx, w, cse, "CS-0031");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, cs31, "Entry complete"), "CS-0031 cancelled under v1");
        var before = (await R6Ret.StampsAsync(fx, w.X.Org, cs31)).Single().Split('|')[0];

        static Func<string, string> Version(string v, int months) => t => t.Replace("\"2027-01-01\"", "\"2026-01-01\"", StringComparison.Ordinal)
            .Replace("\"version\": \"1\"", $"\"version\": \"{v}\"", StringComparison.Ordinal)
            .Replace("\"retention_months\": 12", $"\"retention_months\": {months}", StringComparison.Ordinal);

        var v2 = await R12Pack.LoadAsync(Fixture, w.Pack, change: Version("2", 24));
        Assert.True(v2.Outcome == PackFileOutcome.Loaded, "v2 (24 months) is accepted: " + R12Pack.Show(v2));
        var later = await CurrentCseAsync(fx, w, cse, "CS-0041");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, later, "Entry complete"), "CS-0041 cancelled under v2");
        Assert.Equal(R12Prc.Months(Ts(await RowAsync(fx, w.X.Org, later), "cancelled_at")!.Value, 24), (await R6Ret.StampsAsync(fx, w.X.Org, later)).Single().Split('|')[0]);
        Assert.Equal(before, (await R6Ret.StampsAsync(fx, w.X.Org, cs31)).Single().Split('|')[0]);

        var type = await R6Ret.PermitTypeIdAsync(fx, w.Pack, Cse);
        var policies = await R12Pack.OwnerAsync<long>(fx, "SELECT count(*) FROM rules.retention_policy WHERE record_type_id = @t", ("t", type));
        var v3 = await R12Pack.LoadAsync(Fixture, w.Pack, change: Version("3", 6));
        R12Pack.Refused(v3, R6Ret.FloorLowered);
        Assert.True(R12Pack.Show(v3).Contains(Cse, StringComparison.Ordinal), "the refusal names the confined-space permit template cse_entry: " + R12Pack.Show(v3));
        Assert.DoesNotContain("pack_floor_lowered", R12Pack.Show(v3), StringComparison.Ordinal);
        Assert.Equal(policies, await R12Pack.OwnerAsync<long>(fx, "SELECT count(*) FROM rules.retention_policy WHERE record_type_id = @t", ("t", type)));
    }

    // ============================================================================ AC6 (M3)

    [Fact] // SAF-68-AC6 M3 (RS): Bravo's administrator sees no Alpha acknowledgment row, and the retention status and a hold of an Alpha record id answer the unknown-id 404 body; NC1 Alex reads Alpha's acknowledgments (200, the row); NC2 Alex holds an Alpha record (2xx)
    public async Task SAF68_AC6_GivenAlphaRetention_WhenBravoReadsAndHolds_Then404AndNc()
    {
        var w = await R12Prc.NowWorldAsync(fx, "68ac6");
        var dana = await R6Ret.CoordinatorAsync(fx, w.X, "DanaOrtiz");
        var cse = await PublishedAsync(fx, w, Cse);
        var p = await CurrentCseAsync(fx, w, cse, "CS-0031");
        await R9Calc.OkAsync(await CancelAsync(w.Dana.Client, p, "Entry complete"), "CS-0031 cancelled");
        var type = await R6Ret.PermitTypeIdAsync(fx, w.Pack, Cse);
        var ack = R9Calc.Id(await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(dana.Client, type, 6, "month"), "Dana acknowledges"));
        var bravo = await R12R6.BravoAsync(fx, "68ac6");

        var bravoList = await R9Calc.OkAsync(await bravo.AdminA.GetAsync(R6Ret.Acknowledgments), "Bravo lists acknowledgments");
        Assert.DoesNotContain(ack.ToString(), bravoList.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        // Run 12 R6 (Developer ruling F912): the status route is record scoped (/pack-records/{id}/retention); a permit id answers the unknown-id body there for everyone (Bravo included)
        Assert.Equal(await R12Rec.NotFoundAsync(await R6Ret.StatusAsync(bravo.AdminA, Guid.CreateVersion7()), "status of a random id"),
            await R12Rec.NotFoundAsync(await R6Ret.StatusAsync(bravo.AdminA, p), "Bravo reads the status of CS-0031"));
        Assert.Equal(await R12Rec.NotFoundAsync(await R6Ret.HoldAsync(bravo.AdminA, Guid.CreateVersion7()), "hold on a random id"),
            await R12Rec.NotFoundAsync(await R6Ret.HoldAsync(bravo.AdminA, p), "Bravo holds CS-0031"));
        Assert.Equal(0L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM rules.legal_hold WHERE scope_record_id = @p", ("p", p)));

        var alphaList = await R9Calc.OkAsync(await w.X.AdminA.GetAsync(R6Ret.Acknowledgments), "NC1: Alex lists acknowledgments");
        Assert.Contains(ack.ToString(), alphaList.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        await R9Calc.OkAsync(await R6Ret.HoldAsync(w.X.AdminA, p), "NC2: Alex holds CS-0031");
    }

    // ============================================================================ AC7 (M4)

    [Fact] // SAF-68-AC7 M4 (ATX): with records.retentionfloor.acknowledged refused Dana's acknowledgment fails (5xx), no acknowledgment row, no override; with the writer working the row and the audit row commit together (replay of the operation id: one row)
    public async Task SAF68_AC7_GivenAuditFails_WhenAcknowledged_ThenNothingAppliedElseRowAndAuditTogether()
    {
        var w = await R12Prc.NowWorldAsync(fx, "68ac7");
        var dana = await R6Ret.CoordinatorAsync(fx, w.X, "DanaOrtiz");
        var type = await R6Ret.PermitTypeIdAsync(fx, w.Pack, Cse);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, w.X.Org, R12R6.FloorAcknowledged, () => R6Ret.AcknowledgeAsync(dana.Client, type, 6, "month"));
        Assert.True((int)failed.StatusCode >= 500, $"the acknowledgment fails with its audit row: {(int)failed.StatusCode} {await failed.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await R6Ret.AckRowsAsync(fx, w.X.Org, type));
        Assert.Equal(0L, await R6Ret.OverridesAsync(fx, w.X.Org, type));

        var op = Guid.NewGuid().ToString();
        var first = await R6Ret.AcknowledgeAsync(dana.Client, type, 6, "month", op: op);
        var again = await R6Ret.AcknowledgeAsync(dana.Client, type, 6, "month", op: op);
        Assert.Equal(201, (int)first.StatusCode);
        Assert.Equal(R9Calc.Id(await R9Calc.OkAsync(first, "first")), R9Calc.Id(await R9Calc.OkAsync(again, "replay")));
        Assert.Equal(1L, await R6Ret.AckRowsAsync(fx, w.X.Org, type));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.X.Org, R12R6.FloorAcknowledged));
    }

    [Fact] // SAF-68 concurrency (A1): Dana and a second holder acknowledging the same shorter period in the same second: one pending acknowledgment row, the other answer 409; one audit row
    public async Task SAF68_GivenTwoHolders_WhenSameSecond_ThenOneAcknowledgment()
    {
        var w = await R12Prc.NowWorldAsync(fx, "68cc");
        var dana = await R6Ret.CoordinatorAsync(fx, w.X, "DanaOrtiz");
        var lee = await R6Ret.CoordinatorAsync(fx, w.X, "LeePark");
        var type = await R6Ret.PermitTypeIdAsync(fx, w.Pack, Cse);
        var both = await Task.WhenAll(R6Ret.AcknowledgeAsync(dana.Client, type, 6, "month"), R6Ret.AcknowledgeAsync(lee.Client, type, 6, "month"));
        Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1L, await R6Ret.AckRowsAsync(fx, w.X.Org, type));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.X.Org, R12R6.FloorAcknowledged));
    }

    // ============================================================================ AC8 (M5)

    [Fact] // SAF-68-AC8 M5: one record of each registered regulated Safety pack record type: a legal hold is accepted, the single-record export contains the record, and the audit packet (kind pack_record, SAF-69) is accepted; a type failing any step is named
    public async Task SAF68_AC8_GivenEveryRegulatedSafetyType_WhenHeldExportedPacketed_ThenEachFollows()
    {
        var w = await R12R6.WorldAsync(fx, "68ac8");
        // Run 12 R6 (QA set-up fix, B29, F538): under F538 Alex (Administrator, no template) gets the unknown-id 404 on an incident, so the test's
        // actor holds the safety_coordinator template at Plant 1, instantiated by the other administrator (administrator B), before the incident steps
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(w.X.AdminB, R12R6.SafetyCoordinator, w.X.AdminAId, w.Plant1, "safety_coordinator at the site (QA26, F538)"),
            "Alex gets safety_coordinator");
        var asset = await R2Pack.AssetAsync(fx, w.X, w.Plant1, "Press 4", "PR4");
        var types = await R6Ret.RegulatedSafetyTypesAsync(fx);
        foreach (var r6 in new[] { R12R6.PpeAssessment, R12R6.PpeTraining, R12R6.Incident })
            Assert.True(types.Contains(r6), $"M5: {r6} is a registered regulated Safety type: [{string.Join(", ", types)}]");

        var failures = new List<string>();
        foreach (var type in types)
        {
            var (id, why) = await R6Ret.MakeAsync(fx, w, type, w.Dana, asset);
            if (id is not { } rec) { failures.Add($"{type}: set-up create {why}"); continue; }
            var hold = await R6Ret.HoldAsync(w.Alex, rec, $"M5 hold of {type} (QA26)");
            if (!hold.IsSuccessStatusCode) failures.Add($"{type}: hold {(int)hold.StatusCode} {await hold.Content.ReadAsStringAsync()}");
            var export = await w.Alex.PostAsync(R2Pack.Exports, new { kind = "single_record", entityType = "pack_record", entityId = rec, formats = new[] { "electronic" } });
            if (!export.IsSuccessStatusCode) { failures.Add($"{type}: export {(int)export.StatusCode} {await export.Content.ReadAsStringAsync()}"); }
            else
            {
                var files = await R2.DownloadExportAsync(w.Alex, R9Calc.Id(await R9Calc.OkAsync(export, "export")));
                var text = string.Join("\n", files.Values.Select(b => Encoding.UTF8.GetString(b)));
                if (!text.Contains(rec.ToString(), StringComparison.OrdinalIgnoreCase)) failures.Add($"{type}: the export does not contain the record");
            }

            var packet = await R9Calc.OpPostAsync(w.Alex, R2Pack.Exports, new { kind = "record_packet", entityType = "pack_record", entityId = rec, formats = new[] { "electronic" } });
            if (packet.StatusCode != HttpStatusCode.Accepted) failures.Add($"{type}: packet {(int)packet.StatusCode} {await packet.Content.ReadAsStringAsync()}");
        }

        Assert.True(failures.Count == 0, $"M5 over {types.Count} types: " + string.Join(" || ", failures));
    }
}
