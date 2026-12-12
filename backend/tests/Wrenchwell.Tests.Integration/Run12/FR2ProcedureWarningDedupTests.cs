using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Proc;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 final-head fix round, item FR-2 (QA, red first; head 1bf9ec85): work\fixitems_final.txt item 2 (LOW-MEDIUM narrow).
/// ProcedureQualificationCheck.ForWorkOrderAsync (Identity/ProcedureTraining.cs 318-321) de-duplicates a document warning on (code, document id)
/// only, so a second failing requirement on the same procedure (another qualification type, or another role) is dropped from the 409
/// qualification_warning body and from the audit rows of the override. QA contract (each lives here once; the Developer honours it or raises it):
/// FR2a. (red, another type) LOTO-PRESS-3 carries the provisioned authorized requirement AND a second authorized requirement of the type
///       "Press brake operator (QA)": assigning Tom (neither held) answers 409 with TWO not_authorized warnings for LOTO-PRESS-3, typeName the
///       shipped type and "Press brake operator (QA)"; with the reason the assignment is saved, the one qualification.warning_overridden row lists
///       both type names and the one identity.qualificationwarning.acknowledged row names both in requirements.
/// FR2b. (red, another role) the second requirement is the shipped type with role_code affected: Tom's 409 carries both warnings ("is not
///       recorded as authorized for LOTO-PRESS-3" and "is not recorded as affected for LOTO-PRESS-3"); the override row lists two warnings.
///       Note: a dedup key of (code, document, TypeName) alone does not pass FR2b (same type); the requirement id (or the role) must be in it.
/// FR2c. (guard, sibling) the provisioned requirement only: exactly ONE not_authorized warning for LOTO-PRESS-3; the override row lists one.
/// FR2d. (guard, cross-org) Bravo's administrator assigning Tom to Alpha's order (two requirements) gets the unknown-id answer and no
///       identity.qualificationwarning.shown row is written in Alpha.
/// Set-up (DISCLOSED): the second requirement is a copy of the procedure's provisioned document requirement (new UUIDv7 id; the type or the role
/// changed) inserted as the application role (R9Calc.RowCopyAsync / InsertCopySqlAsync, the R1ReviewFixTests RF5 pattern): there is no route
/// for a document-subject requirement. Not asserted: the identity.qualificationwarning.shown payload (its codes are a distinct list by design,
/// so a second not_authorized adds nothing there). Synthetic data only; fixed 2027 dates (Chicago).
/// </summary>
public sealed class FR2ProcedureWarningDedupTests(TestDatabase fx)
{
    private const string QaType = "Press brake operator (QA)";
    private const string Overridden = "qualification.warning_overridden";
    private const string Acknowledged = "identity.qualificationwarning.acknowledged";
    private const string Reason = "Authorization record in paper binder, entering Friday";
    private static readonly DateTimeOffset Feb15 = R5.Chi(2027, 2, 15, 9);

    private sealed record Warn(Lib L, Guid Doc, Guid Wo, R2Pack.Person Tom, R2Pack.Person Nina);

    /// <summary>
    /// The R1AuthorizationWarningTests world: LOTO-PRESS-3 revisions 1 to 3 approved, linked to Press 3 (flagged lockout required), Luis authorized
    /// on revision 3, Tom not recorded, Nina the planner, WO-1042 on Press 3; <paramref name="second"/> (when given) changes the copy of the
    /// provisioned document requirement inserted as the second requirement (it receives the id of the type "Press brake operator (QA)").
    /// </summary>
    private async Task<Warn> SetupAsync(string key, Action<JsonObject, Guid>? second)
    {
        var l = await LibAsync(fx, "fr2" + key, Feb15);
        var qa = await R4P.QualTypeAsync(l.X.AdminA, QaType);
        await FlagAsync(l.X.AdminA, l.Press3);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15, Mar1, Apr12);
        await R12Rec.CreatedAsync(await LinkAssetAsync(l.Marcus.Client, doc, l.Press3), "link LOTO-PRESS-3 to Press 3");
        await ScopedAsync(fx, l, l.Luis.Id, doc, 3, "authorized", "2027-04-12");
        if (second is not null)
        {
            var json = await R9Calc.RowCopyAsync(fx, l.X.Org, "qualification_requirement", o => second(o, qa), "subject_kind = 'document' AND subject_id = @d AND retired_at IS NULL", ("d", doc));
            var sql = await R9Calc.InsertCopySqlAsync(fx, "qualification_requirement");
            await fx.AsAppAsync(l.X.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: true);
            Assert.Equal(2L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM app.qualification_requirement WHERE subject_kind = 'document' AND subject_id = @d AND retired_at IS NULL",
                ("d", doc))); // set-up premise
        }

        var tom = await R2Pack.BaselinePersonAsync(fx, l.X, BaselineRoles.Technician, "Tom", l.X.South);
        var nina = await R2Pack.BaselinePersonAsync(fx, l.X, BaselineRoles.Planner, "Nina", l.X.South);
        Now = Apr13;
        var wo = await OrderOnAsync(fx, l.X, l.Press3, "WO-1042 replace platen seal");
        return new Warn(l, doc, wo, tom, nina);
    }

    private Task<Warn> OtherTypeAsync(string key) => SetupAsync(key, (o, qa) => o["qualification_type_id"] = qa.ToString());

    private Task<Warn> OtherRoleAsync(string key) => SetupAsync(key, (o, _) => o["role_code"] = "affected");

    /// <summary>Tom's not_authorized warnings for LOTO-PRESS-3 in the 409 body.</summary>
    private static List<JsonObject> TomsDocWarnings(Warn w, string body) =>
        [.. R3bQa.Warnings(JsonNode.Parse(body) as JsonObject).Where(x => R9Calc.G(x, "userId") == w.Tom.Id && R9Calc.S(x, "status") == NotAuthorized
                                                                          && (R9Calc.S(x, "message") ?? string.Empty).Contains("LOTO-PRESS-3", StringComparison.Ordinal))];

    private Task<List<string>> AuditRowsAsync(Warn w, string action) =>
        fx.AsAppAsync(w.L.X.Org, c => Sql.RowsAsync(c, "SELECT coalesce(new_value::text, '') FROM audit.audit_event WHERE action = @a ORDER BY seq", ("a", action)));

    private Task<long> ShownRowsAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", WarningShown));

    private static string Show(IEnumerable<JsonObject> ws) => string.Join(" || ", ws.Select(x => x.ToJsonString()));

    private static string Message(JsonObject x) => R9Calc.S(x, "message") ?? string.Empty;

    // ================================================================================= FR2a (red, another type)

    [Fact] // FR2a (red): two failing authorized requirements of different types on LOTO-PRESS-3 -> Tom's 409 carries two not_authorized warnings (the shipped type and "Press brake operator (QA)"); with the reason the override and acknowledgment rows name both (today the second is dropped: dedup on code and document)
    public async Task FR2_GivenTwoTypesOnProcedure_WhenAssigned_ThenBothWarningsInBodyAndAuditRows()
    {
        var w = await OtherTypeAsync("a");
        var shipped = TypeName();
        var body = await R9Calc.RefusedAsync(await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id), 409, QualWarning, null, "Tom on WO-1042 (two requirements)");
        var mine = TomsDocWarnings(w, body);
        Assert.True(mine.Count == 2, $"two not_authorized warnings for LOTO-PRESS-3 (one per failing requirement): {Show(mine)}");
        Assert.Equal(new[] { shipped, QaType }.Order(StringComparer.Ordinal), mine.Select(x => R9Calc.S(x, "typeName") ?? string.Empty).Order(StringComparer.Ordinal));

        await R9Calc.OkAsync(await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id, ack: true, reason: Reason), "Tom with the reason");
        var overridden = await AuditRowsAsync(w, Overridden);
        Assert.True(overridden.Count == 1, $"one {Overridden} row: {string.Join(" || ", overridden)}");
        Assert.Contains(shipped, overridden[0], StringComparison.Ordinal);
        Assert.Contains(QaType, overridden[0], StringComparison.Ordinal);
        var acknowledged = await AuditRowsAsync(w, Acknowledged);
        Assert.True(acknowledged.Count == 1, $"one {Acknowledged} row: {string.Join(" || ", acknowledged)}");
        var requirements = (JsonNode.Parse(acknowledged[0]) as JsonObject)?["requirements"]?.ToJsonString() ?? string.Empty;
        Assert.True(requirements.Contains(shipped, StringComparison.Ordinal) && requirements.Contains(QaType, StringComparison.Ordinal),
            $"the acknowledgment names both requirements: {acknowledged[0]}");
    }

    // ================================================================================= FR2b (red, another role)

    [Fact] // FR2b (red): the shipped type required as authorized AND as affected on LOTO-PRESS-3 -> Tom's 409 carries both warnings (authorized and affected); the override row lists two warnings (today one)
    public async Task FR2_GivenTwoRolesOnProcedure_WhenAssigned_ThenBothWarningsInBodyAndOverrideRow()
    {
        var w = await OtherRoleAsync("b");
        var body = await R9Calc.RefusedAsync(await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id), 409, QualWarning, null, "Tom on WO-1042 (two roles)");
        var mine = TomsDocWarnings(w, body);
        Assert.True(mine.Count == 2, $"two not_authorized warnings for LOTO-PRESS-3 (authorized and affected): {Show(mine)}");
        Assert.Contains(mine, x => Message(x).Contains("is not recorded as authorized for LOTO-PRESS-3", StringComparison.Ordinal));
        Assert.Contains(mine, x => Message(x).Contains("is not recorded as affected for LOTO-PRESS-3", StringComparison.Ordinal));

        await R9Calc.OkAsync(await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id, ack: true, reason: Reason), "Tom with the reason");
        var overridden = await AuditRowsAsync(w, Overridden);
        Assert.True(overridden.Count == 1, $"one {Overridden} row: {string.Join(" || ", overridden)}");
        var listed = (JsonNode.Parse(overridden[0]) as JsonObject)?["warnings"] as JsonArray;
        Assert.True(listed is { Count: 2 }, $"the override row lists both warnings: {overridden[0]}");
    }

    // ================================================================================= FR2c (guard, sibling)

    [Fact] // FR2c (guard, sibling): the provisioned requirement only -> exactly one not_authorized warning for LOTO-PRESS-3 (no duplicate); the override row lists one warning
    public async Task FR2_Sibling_GivenOneRequirement_WhenAssigned_ThenOneWarning()
    {
        var w = await SetupAsync("c", null);
        var body = await R9Calc.RefusedAsync(await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id), 409, QualWarning, "is not recorded as authorized for LOTO-PRESS-3", "Tom on WO-1042");
        var mine = TomsDocWarnings(w, body);
        Assert.True(mine.Count == 1, $"one not_authorized warning for LOTO-PRESS-3: {Show(mine)}");
        Assert.Equal(TypeName(), R9Calc.S(mine[0], "typeName"));
        await R9Calc.OkAsync(await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id, ack: true, reason: Reason), "Tom with the reason");
        var overridden = await AuditRowsAsync(w, Overridden);
        Assert.True(overridden.Count == 1 && (JsonNode.Parse(overridden[0]) as JsonObject)?["warnings"] is JsonArray { Count: 1 },
            $"one override row with one warning: {string.Join(" || ", overridden)}");
    }

    // ================================================================================= FR2d (guard, cross-org)

    [Fact] // FR2d (guard, cross-org): Bravo's administrator assigns Tom to Alpha's WO-1042 (two requirements) -> the unknown-id answer; no shown row in Alpha; NC: Nina's assignment still warns (409)
    public async Task FR2_CrossOrg_GivenAlphaOrder_WhenBravoAssigns_ThenUnknownIdNoRow()
    {
        var b = await R12Pack.OrgAsync(fx, "fr2-d-b", Apr12);
        var w = await OtherTypeAsync("d");
        var unknown = await R12Rec.NotFoundAsync(await AssignAsync(b.AdminA, Guid.CreateVersion7(), w.Tom.Id), "Bravo assigns a random order");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await AssignAsync(b.AdminA, w.Wo, w.Tom.Id), "Bravo assigns Alpha's order"));
        Assert.Equal(0L, await ShownRowsAsync(w.L.X.Org));
        Assert.Equal(HttpStatusCode.Conflict, (await AssignAsync(w.Nina.Client, w.Wo, w.Tom.Id)).StatusCode); // NC
    }
}
