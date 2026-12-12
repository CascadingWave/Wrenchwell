using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R1, REF-09 (red first, NET-NEW): the pack-own append-only table app.refrigerant_transaction (M226; RC10 stamp columns, F1317) and
/// POST /refrigerant/transactions: every problem in one 422, exact pounds and ounces (no rounding, no float), occurred-at versus the DB-clock
/// recorded-at, site-local service date, late and future (Q4: the API clock), append-only for every role (WW001, F1315), person only,
/// permissions, replay x5, concurrent posts, isolation and the failing audit writer (R9Calc.WithAuditRefusedAsync, the C6 precedent).
/// </summary>
public sealed class RefrigerantR1Ref09Tests(TestDatabase fx)
{
    private async Task<(W W, Guid A, R2Pack.Person Tomas)> ApplianceWorldAsync(string key, DateTimeOffset at, string charge = "100")
    {
        var w = await WorldAsync(fx, key, at);
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        await SetAttrOkAsync(w.Dana, a, FullCharge, charge, Dy(1, 1));
        return (w, a, await TomasAsync(fx, w));
    }

    private static string Lb(string s) => decimal.Parse(s, CultureInfo.InvariantCulture).ToString("0.0000", CultureInfo.InvariantCulture);

    [Fact] // REF-09-AC1: no applianceId and no newAppliance, no quantity, no refrigerantType and an inactive performedByUserId: one 422 naming applianceId, quantity, refrigerantType and performedByUserId, no row; all five valid: 201 with the saved record
    public async Task REF09_AC1_GivenMissingFields_WhenPosted_ThenOne422ListingAllThenSaved()
    {
        var (w, a, tomas) = await ApplianceWorldAsync("09a1", At(3, 1, 9));
        var gone = await fx.CreateUserAsync(w.Org, "Gary Gone", $"gone.{Hex(6)}@{w.X.O.Org.Code}.test", Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Technician);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.app_user SET status = 'deactivated', deactivated_at = now() WHERE id = @u", ("u", gone)); // QA fix after run 1: ck_app_user_deactivation_complete

        var errors = await F13.ErrorsAsync(await PostAsync(tomas.Client, TxBody(null, null, performer: gone)), "a post missing four fields");
        foreach (var f in new[] { "applianceId", "quantity", "refrigerantType", "performedByUserId" })
            Assert.True(errors.ContainsKey(f), $"the 422 names {f}: {string.Join(", ", errors.Keys)}");
        Assert.Equal(0L, await TxCountAsync(fx, w.Org));

        var saved = await PostAsync(tomas.Client, TxBody(a, TypeChoice("404A"), pounds: "2", occurredAt: At(3, 1, 8), performer: tomas.Id));
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        Assert.Equal(a, R9Calc.G(Tx(await R9Calc.OkAsync(saved, "the valid post")), "applianceId"));
        Assert.Equal(1L, await TxCountAsync(fx, w.Org, a));
    }

    [Fact] // REF-09-AC2: 12 lb 8 oz stores 12.5000 with 12 and 8 kept; 1 oz stores 0.0625; 0.5 oz is 422 quantity_not_exact with nothing written; 16 oz is 422; quantityPounds 0.0001 stores 0.0001
    public async Task REF09_AC2_GivenPoundsAndOunces_WhenPosted_ThenExactPounds()
    {
        var (w, a, tomas) = await ApplianceWorldAsync("09a2", At(3, 1, 16));
        var t = At(3, 1, 15);
        var type = TypeChoice("404A");
        await PostedAsync(tomas.Client, TxBody(a, type, pounds: "12", ounces: "8", occurredAt: t), "12 lb 8 oz");
        await PostedAsync(tomas.Client, TxBody(a, type, ounces: "1", occurredAt: t), "1 oz");
        await R9Calc.RefusedAsync(await PostAsync(tomas.Client, TxBody(a, type, ounces: "0.5", occurredAt: t)), 422, QuantityNotExact, null, "0.5 oz");
        await R9Calc.RefusedAsync(await PostAsync(tomas.Client, TxBody(a, type, ounces: "16", occurredAt: t)), 422, null, null, "16 oz");
        await PostedAsync(tomas.Client, TxBody(a, type, quantityPounds: "0.0001", occurredAt: t), "0.0001 lb");

        var rows = await TxRowsAsync(fx, w.Org, a);
        Assert.Equal(3, rows.Count);
        var q = rows.Select(r => r.Split('|')).ToList();
        Assert.Contains(q, r => Lb(r[0]) == "12.5000" && r[1] != string.Empty && Lb(r[1]) == "12.0000" && Lb(r[2]) == "8.0000");
        Assert.Contains(q, r => Lb(r[0]) == "0.0625");
        Assert.Contains(q, r => Lb(r[0]) == "0.0001");
        Assert.All(q, r => Assert.Equal("100.0000", Lb(r[5])));
    }

    [Fact] // REF-09-AC3: GET /refrigerant/transactions/{id} shows the snapshot (tag, name, location path, equipment), the service date, time and zone, parts [{compressor, replace}], the performer, amount and type, the full charge 100 with its history row, the work order, and the later-round fields as "not recorded yet"; every value is a string, no number
    public async Task REF09_AC3_GivenStoredRow_WhenRead_ThenEveryFieldAsString()
    {
        var (w, a, tomas) = await ApplianceWorldAsync("09a3", At(3, 1, 16));
        var wo = await OrderAsync(fx, w.X, w.Plant1, "Leak check on RTU-4");
        var parts = new object[] { new Dictionary<string, object?> { ["part"] = "compressor", ["service"] = "replace" } };
        var id = TxId(await PostedAsync(tomas.Client, TxBody(a, TypeChoice("404A"), pounds: "12", ounces: "8", occurredAt: At(3, 1, 15), performer: tomas.Id, workOrder: wo, parts: parts),
            "the AC2 addition with parts and a work order"));

        var view = await R9Calc.OkAsync(await TxGetAsync(tomas.Client, id), "GET the transaction");
        var text = view.ToJsonString();
        foreach (var t in new[] { "RTU-4 circuit A", "compressor", "replace", "America/Chicago", Dy(3, 1), wo.ToString(), tomas.Id.ToString(), "12.5", "not recorded yet" })
            Assert.Contains(t, text, StringComparison.Ordinal);
        var history = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT full_charge_history_id FROM app.refrigerant_transaction WHERE id = @t", ("t", id)));
        Assert.NotEqual(Guid.Empty, history);
        Assert.Contains(history.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("100", text, StringComparison.Ordinal);
        var numbers = new List<string>();
        void Walk(JsonNode? n, string path)
        {
            switch (n)
            {
                case JsonObject o:
                    foreach (var p in o) Walk(p.Value, path + "." + p.Key);
                    break;
                case JsonArray arr:
                    for (var i = 0; i < arr.Count; i++) Walk(arr[i], $"{path}[{i}]");
                    break;
                case JsonValue v when v.GetValueKind() == System.Text.Json.JsonValueKind.Number:
                    numbers.Add(path);
                    break;
            }
        }

        Walk(view, "$");
        Assert.True(numbers.Count == 0, "every value is a string (no JSON number): " + string.Join(", ", numbers));
    }

    [Fact] // REF-09-AC4: occurredAt 03:30Z on 1 March (a client recordedAt sent) stores service_date 28 February (site-local) and the DB-clock recorded_at; 20 days ago without a reason is 422 late_reason_required; with the reason late_entry true and late_entry plus posted; 2 hours ahead is 422 future_time
    public async Task REF09_AC4_GivenSiteZone_WhenOccurredAtLateAndFuture_ThenSiteDateDbClockAndRules()
    {
        var (w, a, tomas) = await ApplianceWorldAsync("09a4", At(2, 28, 22));
        var type = TypeChoice("404A");
        var occurred = new DateTimeOffset(R5.Y, 3, 1, 3, 30, 0, TimeSpan.Zero);
        var body = TxBody(a, type, pounds: "2", occurredAt: occurred);
        var fake = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        body["recordedAt"] = Iso(fake);
        var id = TxId(await PostedAsync(tomas.Client, body, "03:30Z on 1 March"));
        Assert.Equal(Dy(2, 28), await TxColumnAsync(fx, w.Org, id, "service_date"));
        var recorded = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT recorded_at FROM app.refrigerant_transaction WHERE id = @t", ("t", id)));
        R12Rec.IsDbClock(new DateTimeOffset(DateTime.SpecifyKind(recorded, DateTimeKind.Utc)), await R12Rec.DbNowAsync(fx), fake, "recorded_at");

        Now = At(3, 25, 9);
        await R9Calc.RefusedAsync(await PostAsync(tomas.Client, TxBody(a, type, pounds: "2", occurredAt: Now.AddDays(-20))), 422, LateReasonRequired, null, "20 days ago without a reason");
        var late = TxId(await PostedAsync(tomas.Client, TxBody(a, type, pounds: "2", occurredAt: Now.AddDays(-20), lateReason: "Paper log entered after the visit"), "with the reason"));
        Assert.Equal("true", await TxColumnAsync(fx, w.Org, late, "late_entry"));
        Assert.Equal("Paper log entered after the visit", await TxColumnAsync(fx, w.Org, late, "late_reason"));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, LateEntry, late));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, Posted, late));
        await R9Calc.RefusedAsync(await PostAsync(tomas.Client, TxBody(a, type, pounds: "2", occurredAt: Now.AddHours(2))), 422, FutureTime, null, "2 hours in the future");
        Assert.Equal(2L, await TxCountAsync(fx, w.Org, a));
    }

    [Fact] // REF-09-AC5: UPDATE and DELETE as ww_app and as the owner are WW001, TRUNCATE is refused; an API key and a rule are 403 regulated_action_person_only with records.regulatedaction.refused in its own unit; Omar is 403; Tomas's source "import" is ignored (own)
    public async Task REF09_AC5_GivenStoredRows_WhenChangedOrPostedByNonPersons_ThenRefused()
    {
        var (w, a, tomas) = await ApplianceWorldAsync("09a5", At(3, 1, 16));
        var type = TypeChoice("404A");
        var body = TxBody(a, type, pounds: "2", occurredAt: At(3, 1, 15));
        body["source"] = "import";
        var id = TxId(await PostedAsync(tomas.Client, body, "Tomas's post naming source import"));
        Assert.Equal("own", await TxColumnAsync(fx, w.Org, id, "source"));

        foreach (var sql in new[] { "UPDATE app.refrigerant_transaction SET quantity_lb = 99 WHERE id = @t", "DELETE FROM app.refrigerant_transaction WHERE id = @t" })
        {
            var app = await fx.AsAppAsync(w.Org, c => R9Calc.TryAsync(c, sql, ("t", id)));
            Assert.True(app?.SqlState == "WW001" || app?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"ww_app: {sql}: {app?.SqlState} {app?.MessageText}");
            // QA fix after run 1: FORCE RLS gives the owner no policy (ww_tenant_isolation is TO ww_app), so its statement reaches no row; the
            // superuser bypasses RLS and meets the frozen trigger (spec 2.2 "owner too" means every role that can reach a row)
            await using var owner = await fx.OpenAsync(DbRole.Owner);
            await using var tx = await owner.BeginTransactionAsync();
            var ex = await R9Calc.TryAsync(owner, sql, ("t", id));
            Assert.True(ex is null || ex.SqlState == "WW001", $"owner: {sql}: {ex?.SqlState} {ex?.MessageText}");
            await tx.RollbackAsync();
            await using var super = await fx.OpenAsync(DbRole.Super);
            await using var stx = await super.BeginTransactionAsync();
            var sx = await R9Calc.TryAsync(super, sql, ("t", id));
            Assert.True(sx?.SqlState == "WW001", $"superuser: {sql}: {sx?.SqlState} {sx?.MessageText}");
            await stx.RollbackAsync();
        }

        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            await using var tx = await owner.BeginTransactionAsync();
            Assert.NotNull(await R9Calc.TryAsync(owner, "TRUNCATE app.refrigerant_transaction"));
            await tx.RollbackAsync();
        }

        Assert.Equal(1L, await TxCountAsync(fx, w.Org, a));

        var key = await KeyClientAsync(fx, w, "refrigerant.view", "refrigerant.create", "assets.view");
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        await R9Calc.RefusedAsync(await KeySendAsync(key, HttpMethod.Post, Transactions, TxBody(a, type, pounds: "2", occurredAt: At(3, 1, 15))), 403, PersonOnly, null, "the API key posts");
        Assert.Contains(await R12Rec.AuditSinceAsync(fx, w.Org, seq), r => r.StartsWith(RegulatedRefused + "|", StringComparison.Ordinal));
        var rule = await R12Rec.InvokeAsync(w.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "RefrigerantTransactionService", "PostAsync", TxBody(a, type, pounds: "2", occurredAt: At(3, 1, 15)));
        Assert.True(Is403(rule, PersonOnly), "a rule post is refused person-only: " + R12Rec.Show(rule));
        var omar = await OmarAsync(fx, w);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(omar.Client, TxBody(a, type, pounds: "2", occurredAt: At(3, 1, 15)))).StatusCode);
        Assert.Equal(1L, await TxCountAsync(fx, w.Org, a));
    }

    [Fact] // REF-09-AC6: one operation id five times: one row, five answers with the first body; two technicians at once with different ids: both stored, in occurred-at order; Bravo's post and reads of the Alpha ids are the unknown-id 404; with the posted audit refused no row is left
    public async Task REF09_AC6_GivenReplayRaceBravoAndFailingAudit_WhenPosted_ThenOneTwo404AndRollback()
    {
        var (w, a, tomas) = await ApplianceWorldAsync("09a6", At(3, 1, 16));
        var type = TypeChoice("404A");
        var op = Guid.NewGuid().ToString();
        var body = TxBody(a, type, pounds: "3", occurredAt: At(3, 1, 15, 10)); // QA fix after run 1: within the 60-minute late margin of the 16:00 clock
        var first = await PostedAsync(tomas.Client, body, "the first post", op);
        for (var i = 0; i < 4; i++)
        {
            var again = await PostAsync(tomas.Client, body, op);
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            Assert.Equal(TxId(first), TxId(await R9Calc.OkAsync(again, "a replay")));
        }

        Assert.Equal(1L, await TxCountAsync(fx, w.Org, a));
        var other = await TomasAsync(fx, w, "Tess");
        var both = await Task.WhenAll(PostAsync(tomas.Client, TxBody(a, type, pounds: "1", occurredAt: At(3, 1, 15, 30))), PostAsync(other.Client, TxBody(a, type, pounds: "4", occurredAt: At(3, 1, 15, 20))));
        Assert.All(both, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        var rows = await TxRowsAsync(fx, w.Org, a);
        Assert.Equal(["3.0000", "4.0000", "1.0000"], rows.Select(r => Lb(r.Split('|')[0])).ToArray());

        var bravo = await BravoAsync(fx, "09a6");
        await SameNotFoundAsync(() => PostAsync(bravo.AdminA, TxBody(Guid.CreateVersion7(), type, pounds: "2")), () => PostAsync(bravo.AdminA, TxBody(a, type, pounds: "2")), "Bravo posts");
        await SameNotFoundAsync(() => SummaryAsync(bravo.AdminA, Guid.CreateVersion7()), () => SummaryAsync(bravo.AdminA, a), "Bravo reads the appliance");
        await SameNotFoundAsync(() => TxGetAsync(bravo.AdminA, Guid.CreateVersion7()), () => TxGetAsync(bravo.AdminA, TxId(first)), "Bravo reads the transaction");

        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, Posted, () => PostAsync(tomas.Client, TxBody(a, type, pounds: "5", occurredAt: At(3, 1, 15, 40))));
        Assert.False(res.IsSuccessStatusCode, $"the post fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(3L, await TxCountAsync(fx, w.Org, a));
    }

    [Fact] // REF-09-AC6 NC1/NC2: Tomas reads his own transaction (200); a Bravo technician posts to a Bravo appliance (201)
    public async Task NC2_REF09_AC6_GivenOwnOrg_WhenReadingAndPosting_ThenServed()
    {
        var (w, a, tomas) = await ApplianceWorldAsync("09a6n", At(3, 1, 16));
        var id = TxId(await PostedAsync(tomas.Client, TxBody(a, TypeChoice("404A"), pounds: "2", occurredAt: At(3, 1, 15)), "Tomas posts"));
        await R9Calc.OkAsync(await TxGetAsync(tomas.Client, id), "NC1");
        var b = await BravoWorldAsync(fx, "09a6n");
        var (brtu, _) = await EquipmentAsync(fx, b, "RTU-1");
        var ba = await ApplianceAsync(fx, b, "RTU-1 circuit A", brtu);
        var btech = await TomasAsync(fx, b, "Bert");
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(btech.Client, TxBody(ba, TypeChoice("404A"), pounds: "2", occurredAt: At(3, 1, 15)))).StatusCode); // NC2
    }
}
