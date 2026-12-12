using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>Shared R2 pack-record set-up of the records classes (R2PackRecordTests, R2SignatureLevelTests, Run9RecordsIsolationTests).</summary>
public static class R2Rec
{
    public sealed record Life(R9Calc.Ctx X, R2Pack.Person Clerk, Guid Record);

    /// <summary>The audit rows of <paramref name="action"/> about the record, one of its addenda or one of its signatures.</summary>
    public static Task<long> AuditOfAsync(TestDatabase fx, Guid org, string action, Guid record) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a
            AND (entity_id = @r OR entity_id IN (SELECT id FROM app.pack_record_addendum WHERE pack_record_id = @r)
                 OR entity_id IN (SELECT id FROM app.record_signature WHERE pack_record_id = @r))
            """, ("a", action), ("r", record));

    public static Task<long> SignaturesAsync(TestDatabase fx, Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", record));

    /// <summary>
    /// PEN-13-AC6 walk: org with test_pack on from 2027-01-04, a clerk (pack_records view/create/edit/sign at South = Plant 1). CA-0001 created
    /// 2027-03-01 {cause "Seal worn", due "2027-03-15"}, moved to in_review 2027-03-02, signed "approved" (password) 2027-03-05, closed
    /// 2027-03-10 (15:00Z = 09:00 Chicago), and (when <paramref name="addendum"/>) an addendum on 2027-03-12 changing due to "2027-04-15".
    /// </summary>
    public static async Task<Life> LifeAsync(TestDatabase fx, string key, bool close = true, bool addendum = true)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        var clerk = await R2Pack.ClerkAsync(fx, x, "clerk", [x.South]);
        Now = Utc(2027, 3, 1);
        var id = R9Calc.Id(await R2Pack.CorrectiveActionAsync(clerk.Client, x));
        if (!close) return new Life(x, clerk, id);
        Now = Utc(2027, 3, 2);
        await R2Pack.StatusOkAsync(clerk.Client, id, "in_review");
        Now = Utc(2027, 3, 5);
        await R9Calc.OkAsync(await R2Pack.SignAsync(clerk.Client, id, "approved", fx.Password), "sign CA-0001");
        Now = Utc(2027, 3, 10);
        await R2Pack.StatusOkAsync(clerk.Client, id, "closed");
        if (addendum)
        {
            Now = Utc(2027, 3, 12);
            await R9Calc.OkAsync(await R2Pack.AddendumAsync(clerk.Client, id, "due", "2027-04-15", "Due date corrected after supplier reply"), "addendum");
        }

        return new Life(x, clerk, id);
    }

    public static async Task<string> BodyAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();
}

/// <summary>
/// Run 9 R2, PEN-13 Run 9 amendment (AC6 to AC12; AC1 to AC5 stay as built in Run 3): generic pack records of the fixture type
/// test_pack_corrective_action (regulated, statuses open, in_review, closed (closing), level simple) through /pack-records, red first. Mutable
/// clock (R9Clk K1), seams of R2Pack (P1 to P4). Synthetic data. QA readings (stated):
/// R1. "record_version 2" at signing: create gives record version 1 and the move to in_review gives 2 (the entry's number); the signature
///     stores the record's version at signing.
/// R2. closed_at is the instant of the move to closed (2027-03-10T15:00Z, the site date 2027-03-10 in America/Chicago).
/// R3. The single-record export of a pack record is POST /exports {kind single_record, entityType "pack_record", entityId}; its files hold the
///     record, its addenda and its signatures (ids and the addendum reason are found in the file text).
/// R4. AI refusal: a service account (machine client, X-Api-Key) holding pack_records view and edit scopes (sign is a person verb) is refused 403 on status
///     and sign; the table CHECK (actor_kind = 'human') refuses an 'ai' row inserted as ww_app (23514).
/// </summary>
public sealed class R2PackRecordTests(TestDatabase fx)
{
    // ============================================================================ AC6: the full life of a record

    [Fact] // PEN-13-AC6: create, in_review, sign "approved", close 2027-03-10, addendum due 2027-04-15: closed, closed_at 2027-03-10, sealed_regulated, one signature at version 2 with a 32-byte sha256-jcs hash, stored due unchanged, effective due corrected, and the audit trail
    public async Task PEN13_AC6_GivenTestPackType_WhenFullLife_ThenClosedSealedSignedAndAmended()
    {
        var l = await R2Rec.LifeAsync(fx, "pr-ac6");
        var rec = await R2Pack.GetAsync(l.Clerk.Client, l.Record);

        Assert.Equal("closed", (string?)rec["status"]);
        Assert.Equal("CA-0001", (string?)rec["title"]);
        Assert.Equal(Utc(2027, 3, 10), Instant(rec["closedAt"]));
        Assert.True((bool?)rec["sealedRegulated"] == true, rec.ToJsonString());
        Assert.Equal("Seal worn", R2Pack.Field(rec, "cause"));
        Assert.Equal("2027-03-15", R2Pack.Field(rec, "due"));
        var sig = Assert.Single(R1b.Items(rec, "signatures"));
        Assert.Equal(2, (int)sig["recordVersion"]!);
        Assert.Equal("simple", (string?)sig["level"]);
        Assert.Equal("approved", (string?)sig["meaning"]);
        Assert.Equal("Due date corrected after supplier reply", (string?)Assert.Single(R1b.Items(rec, "addenda"))["reason"]);

        var row = await fx.AsAppAsync(l.X.Org, c => Sql.RowsAsync(c,
            "SELECT record_version::text, octet_length(record_hash)::text, hash_alg, level, actor_kind FROM app.record_signature WHERE pack_record_id = @r", ("r", l.Record)));
        Assert.Equal(["2|32|sha256-jcs|simple|human"], row);
        var stored = await fx.AsAppAsync(l.X.Org, c => Sql.RowsAsync(c,
            "SELECT status, fields->>'due', sealed_regulated::text, (closed_at = @at)::text FROM app.pack_record WHERE id = @r", ("r", l.Record), ("at", Utc(2027, 3, 10))));
        Assert.Equal(["closed|2027-03-15|true|true"], stored); // Run 9 R2 (QA test fix): PostgreSQL boolean::text is "true"

        var effective = await R2Pack.EffectiveAsync(l.Clerk.Client, l.Record);
        Assert.Equal("2027-04-15", R2Pack.Field(effective, "due"));
        Assert.Equal("Seal worn", R2Pack.Field(effective, "cause"));

        Assert.Equal(1L, await R2Rec.AuditOfAsync(fx, l.X.Org, R2Pack.PackRecordCreated, l.Record));
        Assert.Equal(2L, await R2Rec.AuditOfAsync(fx, l.X.Org, R2Pack.PackRecordStatusChanged, l.Record));
        Assert.Equal(1L, await R2Rec.AuditOfAsync(fx, l.X.Org, R2Pack.PackSignatureSigned, l.Record));
        Assert.Equal(1L, await R2Rec.AuditOfAsync(fx, l.X.Org, R2Pack.PackRecordClosed, l.Record));
        Assert.Equal(1L, await R2Rec.AuditOfAsync(fx, l.X.Org, R2Pack.PackAddendumAdded, l.Record));
    }

    [Fact] // PEN-13 rule (spec 3.1): the type list of an organization with test_pack on carries the corrective action type with its statuses, fields, regulated flag and level now
    public async Task PEN13_GivenPackOn_WhenListingTypes_ThenFixtureTypeWithStatusesAndFields()
    {
        var x = await R2Pack.OrgAsync(fx, "pr-types");
        var types = await R9Calc.ListAsync(x.AdminA, R2Pack.PackTypes);
        var t = types.SingleOrDefault(r => (string?)r["code"] == R2Pack.CorrectiveAction);
        Assert.True(t is not null, "the corrective action type is listed");
        Assert.True((bool?)t!["regulated"] == true);
        Assert.Equal(["open", "in_review", "closed"], R1b.Items(t, "statuses").Select(s => (string?)s["code"]).ToArray());
        Assert.Equal(["cause", "due", "cost"], R1b.Items(t, "fields").Select(s => (string?)s["code"]).ToArray());
    }

    // ============================================================================ AC7: closed regulated record refuses edits

    [Fact] // PEN-13-AC7: PATCH on the closed record is 409 record_sealed with the entry's text; reopen is 409 record_sealed_regulated; nothing changes and no audit row is written for either refusal
    public async Task PEN13_AC7_GivenClosedRegulatedRecord_WhenEditOrReopen_Then409AndNothingChanged()
    {
        var l = await R2Rec.LifeAsync(fx, "pr-ac7");
        var before = await R2Pack.GetAsync(l.Clerk.Client, l.Record);
        Now = Utc(2027, 3, 15);

        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(l.Clerk.Client, l.Record, new Dictionary<string, object?> { ["cause"] = "Gasket worn" }, R2Pack.RowVersion(before)),
            409, "record_sealed", "This record is closed. Add an addendum with a reason instead of editing it.", "edit a closed record");
        await R9Calc.RefusedAsync(await R2Pack.ReopenAsync(l.X.AdminA, l.Record), 409, "record_sealed_regulated", "A regulated record cannot be reopened.", "reopen a regulated record");

        var after = await R2Pack.GetAsync(l.Clerk.Client, l.Record);
        Assert.Equal("Seal worn", R2Pack.Field(after, "cause"));
        Assert.Equal("closed", (string?)after["status"]);
        Assert.Equal(R2Pack.RowVersion(before), R2Pack.RowVersion(after));
        Assert.Equal(0L, await R2Rec.AuditOfAsync(fx, l.X.Org, R2Pack.PackRecordUpdated, l.Record));
        Assert.Equal(0L, await R2Rec.AuditOfAsync(fx, l.X.Org, R2Pack.PackRecordReopened, l.Record));
    }

    [Fact] // PEN-13-AC7: an addendum on an open (not yet closed) regulated record is 409 addendum_requires_closed; no addendum row, no audit row
    public async Task PEN13_AC7_GivenOpenRegulatedRecord_WhenAddendum_Then409AddendumRequiresClosed()
    {
        var l = await R2Rec.LifeAsync(fx, "pr-ac7b", close: false);
        await R9Calc.RefusedAsync(await R2Pack.AddendumAsync(l.Clerk.Client, l.Record, "due", "2027-04-15", "Due date corrected after supplier reply"),
            409, "addendum_requires_closed", null, "addendum on an open regulated record");
        Assert.Equal(0L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r", ("r", l.Record)));
        Assert.Equal(0L, await R2Rec.AuditOfAsync(fx, l.X.Org, R2Pack.PackAddendumAdded, l.Record));
    }

    [Fact] // PEN-13 rule (spec 3.1): an addendum reason must be 3 to 1000 characters (422); a valid one is stored with seq 1 and the old and new value
    public async Task PEN13_GivenClosedRecord_WhenAddendumReasonBlank_Then422()
    {
        var l = await R2Rec.LifeAsync(fx, "pr-addreason", addendum: false);
        Now = Utc(2027, 3, 12);
        await R9Calc.RefusedAsync(await R2Pack.AddendumAsync(l.Clerk.Client, l.Record, "due", "2027-04-15", "  "), 422, null, null, "blank reason");
        await R9Calc.RefusedAsync(await R2Pack.AddendumAsync(l.Clerk.Client, l.Record, "due", "2027-04-15", new string('r', 1001)), 422, null, null, "reason 1001");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(l.Clerk.Client, l.Record, "due", "2027-04-15", "Supplier date"), "valid addendum");
        var rows = await fx.AsAppAsync(l.X.Org, c => Sql.RowsAsync(c, "SELECT seq::text, kind, field_code, old_value #>> '{}', new_value #>> '{}' FROM app.pack_record_addendum WHERE pack_record_id = @r", ("r", l.Record)));
        Assert.Equal(["1|field_change|due|2027-03-15|2027-04-15"], rows);
    }

    // ============================================================================ AC8: pack off, other organization, out of site

    [Fact] // PEN-13-AC8: an administrator of an organization without test_pack reads CA-0001 and creates a corrective action: both 404 with the unknown bodies, and lists hold no Alpha row
    public async Task PEN13_AC8_GivenOrganizationWithoutPack_WhenReadOrCreate_Then404UnknownBodies()
    {
        var l = await R2Rec.LifeAsync(fx, "pr-ac8a", addendum: false);
        var bravo = await R2Pack.OrgAsync(fx, "pr-ac8-bravo", packOn: false);
        var c = bravo.AdminA;

        Assert.Equal(await R2Pack.UnknownRecordBodyAsync(c), await Inv.NotFoundBodyAsync(await c.GetAsync($"{R2Pack.PackRecords}/{l.Record}"), "Bravo reads Alpha's record"));
        Assert.Equal(await R2Pack.UnknownTypeCreateBodyAsync(c, bravo.South),
            await Inv.NotFoundBodyAsync(await R2Pack.CreateAsync(c, R2Pack.RecordBody(R2Pack.CorrectiveAction, bravo.South, "CA-B", R2Pack.CaFields())), "Bravo creates with the pack off"));
        Assert.DoesNotContain(await R9Calc.ListAsync(c, R2Pack.PackRecords), r => R9Calc.G(r, "id") == l.Record);
        Assert.DoesNotContain(await R9Calc.ListAsync(c, R2Pack.PackTypes), t => (string?)t["code"] == R2Pack.CorrectiveAction);
        Assert.Equal(0L, await fx.CountAsync(bravo.Org, "SELECT count(*) FROM app.pack_record"));
    }

    [Fact] // PEN-13-AC8: an Alpha administrator whose sites exclude Plant 1 (South) reads CA-0001 and creates at South: 404 with the unknown bodies; the record is not in their list
    public async Task PEN13_AC8_GivenOutOfSiteUser_WhenReadOrCreate_Then404UnknownBodies()
    {
        var l = await R2Rec.LifeAsync(fx, "pr-ac8b", addendum: false);
        var c = l.X.OutOfSite;
        Assert.Equal(await R2Pack.UnknownRecordBodyAsync(c), await Inv.NotFoundBodyAsync(await c.GetAsync($"{R2Pack.PackRecords}/{l.Record}"), "out-of-site read"));
        Assert.Equal(await R2Pack.UnknownTypeCreateBodyAsync(c, l.X.South),
            await Inv.NotFoundBodyAsync(await R2Pack.CreateAsync(c, R2Pack.RecordBody(R2Pack.CorrectiveAction, l.X.South, "CA-OOS", R2Pack.CaFields())), "out-of-site create at South"));
        Assert.DoesNotContain(await R9Calc.ListAsync(c, R2Pack.PackRecords), r => R9Calc.G(r, "id") == l.Record);
        Assert.Equal(0L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM app.pack_record WHERE title = 'CA-OOS'"));
    }

    [Fact] // NC1/NC2 (PEN-13-AC8): Alpha's Plant 1 clerk reads the record (200) and creates a record of the type (201): the 404s above come from the guard, not a broken route
    public async Task NC1_NC2_PEN13_AC8_GivenOwnSiteClerk_WhenReadAndCreate_Then200And201()
    {
        var l = await R2Rec.LifeAsync(fx, "pr-ac8c", addendum: false);
        Assert.Equal(l.Record, R9Calc.Id(await R2Pack.GetAsync(l.Clerk.Client, l.Record)));
        Assert.Contains(await R9Calc.ListAsync(l.Clerk.Client, R2Pack.PackRecords), r => R9Calc.G(r, "id") == l.Record);
        Now = Utc(2027, 3, 20);
        var res = await R2Pack.CreateAsync(l.Clerk.Client, R2Pack.RecordBody(R2Pack.CorrectiveAction, l.X.South, "CA-0002", R2Pack.CaFields("Valve stuck")));
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"create: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    // ============================================================================ AC9: idempotent create, audit in the same transaction

    [Fact] // PEN-13-AC9: the same X-Client-Operation-Id sent twice gives one record (the second answer is 200 with the same id) and one created audit row
    public async Task PEN13_AC9_GivenSameOperationId_WhenCreatedTwice_ThenOneRecordAndOneAuditRow()
    {
        var x = await R2Pack.OrgAsync(fx, "pr-ac9");
        var clerk = await R2Pack.ClerkAsync(fx, x, "clerk", [x.South]);
        Now = Utc(2027, 3, 1);
        const string op = "0192f0aa-1111-7000-8000-000000000001";
        var body = R2Pack.RecordBody(R2Pack.CorrectiveAction, x.South, "CA-IDEM", R2Pack.CaFields());
        var first = await R9Calc.OkAsync(await R2Pack.CreateAsync(clerk.Client, body, op), "first create");
        var again = await R2Pack.CreateAsync(clerk.Client, body, op);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(R9Calc.Id(first), R9Calc.Id(await R9Calc.OkAsync(again, "replayed create")));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.pack_record WHERE title = 'CA-IDEM'"));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, R2Pack.PackRecordCreated));
    }

    [Fact] // PEN-13-AC9: with the created audit row refused, the create fails and no app.pack_record row exists (the audit failure rolls the change back)
    public async Task PEN13_AC9_GivenAuditWriteFails_WhenCreated_ThenNoRecordStored()
    {
        var x = await R2Pack.OrgAsync(fx, "pr-ac9f");
        var clerk = await R2Pack.ClerkAsync(fx, x, "clerk", [x.South]);
        Now = Utc(2027, 3, 1);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, R2Pack.PackRecordCreated,
            () => R2Pack.CreateAsync(clerk.Client, R2Pack.RecordBody(R2Pack.CorrectiveAction, x.South, "CA-FAIL", R2Pack.CaFields())));
        Assert.False(res.IsSuccessStatusCode, $"create with the audit refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.pack_record WHERE title = 'CA-FAIL'"));
    }

    // ============================================================================ AC10: hold and export with no type-specific code

    [Fact] // PEN-13-AC10: a legal hold by record id is accepted and the stamp reads held; the single-record export holds the record, its addendum and its signature; a purge policy for the type is refused (not purgeable)
    public async Task PEN13_AC10_GivenClosedRecord_WhenHeldAndExported_ThenHeldExportedAndNotPurgeable()
    {
        // Run 9 R2 (QA test fix): the AC6 walk is run here by administrator A instead of a fixture-created clerk. The fixture creates a user
        // through the real-clock services (its audit rows carry today's real date) AFTER the mutable-clock sign-ins and pack switch (2027-01-04),
        // so the organization's audit chain went real day, 2027-01-04, real day, 2027-01-04, ... in seq order; the export's chain verify seals
        // the closed days (AuditChainService.SealAsync groups consecutive rows by day) and wrote two seals for one day (uq_audit_chain_seal_day,
        // 409). Every set-up write of this organization is now in time order; the AC (hold, export, not purgeable) is unchanged.
        var x = await R2Pack.OrgAsync(fx, "pr-ac10");
        Now = Utc(2027, 3, 1);
        var record = R9Calc.Id(await R2Pack.CorrectiveActionAsync(x.AdminA, x));
        Now = Utc(2027, 3, 2);
        await R2Pack.StatusOkAsync(x.AdminA, record, "in_review");
        Now = Utc(2027, 3, 5);
        await R9Calc.OkAsync(await R2Pack.SignAsync(x.AdminA, record, "approved", fx.Password), "sign CA-0001");
        Now = Utc(2027, 3, 10);
        await R2Pack.StatusOkAsync(x.AdminA, record, "closed");
        Now = Utc(2027, 3, 12);
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(x.AdminA, record, "due", "2027-04-15", "Due date corrected after supplier reply"), "addendum");
        var l = new R2Rec.Life(x, null!, record);
        Now = Utc(2027, 3, 20);
        await R9Calc.OkAsync(await l.X.AdminA.PostAsync(R2Pack.Holds, new { scopeKind = "record", scopeRecordTypeId = (Guid?)null, scopeRecordId = l.Record, reason = "Supplier dispute (QA)" }), "place hold");
        Assert.Equal("held", (await R2Pack.StampAsync(fx, l.X.Org, l.Record)).Status);

        var export = await R9Calc.OkAsync(await l.X.AdminA.PostAsync(R2Pack.Exports, new { kind = "single_record", entityType = "pack_record", entityId = l.Record, formats = new[] { "electronic" } }), "export");
        var files = await R2.DownloadExportAsync(l.X.AdminA, R9Calc.Id(export));
        var text = string.Join("\n", files.Values.Select(b => Encoding.UTF8.GetString(b)));
        var signature = await fx.AsAppAsync(l.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.record_signature WHERE pack_record_id = @r", ("r", l.Record)));
        Assert.Contains(l.Record.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(signature.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Due date corrected after supplier reply", text, StringComparison.Ordinal);

        var typeId = await R2Pack.TypeIdAsync(fx, l.X.Org, R2Pack.CorrectiveAction);
        await R9Calc.RefusedAsync(await l.X.AdminA.PostAsync(V1 + "/records/purge-policies", new { recordTypeId = typeId }), 422, null, "cannot be purged", "purge policy for the pack type");
        var ex = await fx.AsAppAsync(l.X.Org, c => R9Calc.TryAsync(c, "DELETE FROM app.pack_record WHERE id = @r", ("r", l.Record)));
        Assert.True(ex is not null, "a delete of the pack record is refused");
        Assert.Equal(1L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM app.pack_record WHERE id = @r", ("r", l.Record)));
    }

    // ============================================================================ AC11: concurrent edit

    [Fact] // PEN-13-AC11: two users save different fields of an open record at the same row version: one succeeds, the other is 409; exactly one more updated audit row
    public async Task PEN13_AC11_GivenTwoEditorsSameVersion_WhenBothSave_ThenOneWinsOne409()
    {
        var l = await R2Rec.LifeAsync(fx, "pr-ac11", close: false);
        Now = Utc(2027, 3, 2);
        var v = R2Pack.RowVersion(await R2Pack.GetAsync(l.Clerk.Client, l.Record));
        await R9Calc.OkAsync(await R2Pack.PatchAsync(l.Clerk.Client, l.Record, R2Pack.CaFields("Seal worn badly"), v), "edit 1");
        v = R2Pack.RowVersion(await R2Pack.GetAsync(l.Clerk.Client, l.Record));
        await R9Calc.OkAsync(await R2Pack.PatchAsync(l.Clerk.Client, l.Record, R2Pack.CaFields("Seal worn through"), v), "edit 2");
        var current = await R2Pack.GetAsync(l.Clerk.Client, l.Record);
        v = R2Pack.RowVersion(current);
        var updatedBefore = await R2Rec.AuditOfAsync(fx, l.X.Org, R2Pack.PackRecordUpdated, l.Record);

        var results = await Task.WhenAll(
            R2Pack.PatchAsync(l.Clerk.Client, l.Record, R2Pack.CaFields("Seal worn through", "2027-03-20"), v),
            R2Pack.PatchAsync(l.X.AdminA, l.Record, R2Pack.CaFields("Shaft scored", "2027-03-15"), v));

        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(updatedBefore + 1, await R2Rec.AuditOfAsync(fx, l.X.Org, R2Pack.PackRecordUpdated, l.Record));
        Assert.Equal(v + 1, R2Pack.RowVersion(await R2Pack.GetAsync(l.Clerk.Client, l.Record)));
    }

    // ============================================================================ AC12: field validation and AI refusal

    [Fact] // PEN-13-AC12: cost "12.345" on a scale-2 decimal field is 422 fields_invalid "cost allows 2 decimal places"; nothing stored
    public async Task PEN13_AC12_GivenDecimalScale2_WhenThreeDecimals_Then422FieldsInvalid()
    {
        var x = await R2Pack.OrgAsync(fx, "pr-ac12");
        var clerk = await R2Pack.ClerkAsync(fx, x, "clerk", [x.South]);
        Now = Utc(2027, 3, 1);
        await R9Calc.RefusedAsync(await R2Pack.CreateAsync(clerk.Client, R2Pack.RecordBody(R2Pack.CorrectiveAction, x.South, "CA-COST", R2Pack.CaFields(cost: "12.345"))),
            422, "fields_invalid", "cost allows 2 decimal places", "cost 12.345");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.pack_record WHERE title = 'CA-COST'"));
        await R9Calc.OkAsync(await R2Pack.CreateAsync(clerk.Client, R2Pack.RecordBody(R2Pack.CorrectiveAction, x.South, "CA-COST2", R2Pack.CaFields(cost: "12.34"))), "control: cost 12.34");
    }

    [Fact] // PEN-13-AC12: a service account (machine key with pack_records view, edit) changing the status or signing is refused 403; no signature row and no status change
    public async Task PEN13_AC12_GivenServiceAccount_WhenStatusOrSign_Then403()
    {
        var l = await R2Rec.LifeAsync(fx, "pr-ac12sa", close: false);
        Now = Utc(2027, 3, 2);
        // Run 9 R2 (QA test fix): the identity rule refuses a service account the sign verb (a person verb), so the key holds pack_records.view
        // and pack_records.edit. Status: the key holds the verb the route needs (edit), so the 403 is the person rule (PackRecordService
        // EnsurePerson, code pack_record_actor_not_allowed asserted). Sign: the route gate needs pack_records.sign, which no service account
        // can ever hold, so the machine is refused at the gate (plain 403; the service's person rule is the second line).
        string[] scopes = ["pack_records.view", "pack_records.edit"];
        var account = await R6.ServiceAccountAsync(l.X.AdminA, l.X.AdminAId, "QA records gateway " + Hex(4), scopes);
        var key = await R6.KeyAsync(l.X.AdminA, account, DateOnly.FromDateTime(Now.UtcDateTime).AddDays(30), scopes);
        using var http = Host(fx).CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-Api-Key", (string)key["key"]!);

        async Task<HttpResponseMessage> PostAsync(string path, object body)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
            req.Headers.Add(R9Calc.OpHeader, Guid.NewGuid().ToString());
            return await http.SendAsync(req);
        }

        await R9Calc.RefusedAsync(await PostAsync($"{R2Pack.PackRecords}/{l.Record}/status", new { toStatus = "in_review", reason = (string?)null }), 403,
            "pack_record_actor_not_allowed", null, "machine changes the status");
        await R9Calc.RefusedAsync(await PostAsync($"{R2Pack.PackRecords}/{l.Record}/sign", R2Pack.SignBody("approved", null, null)), 403,
            null, null, "machine signs");
        Assert.Equal(0L, await R2Rec.SignaturesAsync(fx, l.X.Org, l.Record));
        Assert.Equal("open", (string?)(await R2Pack.GetAsync(l.Clerk.Client, l.Record))["status"]);
    }

    [Fact] // PEN-13-AC12 / D9 backstop: a record_signature row with actor_kind other than human is refused by the table (CHECK 23514 or the K520 insert trigger), as ww_app in the owner's context
    public async Task PEN13_AC12_GivenAiActorKind_WhenSignatureInsertedDirectly_ThenRefused()
    {
        var l = await R2Rec.LifeAsync(fx, "pr-ac12db", addendum: false);
        var sql = await R2Pack.InsertCopySqlAsync(fx, "app", "record_signature");
        var json = await R2Pack.RowCopyAsync(fx, l.X.Org, "app", "record_signature", o => o["actor_kind"] = "ai");
        var ex = await fx.AsAppAsync(l.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex is not null && (ex.SqlState == PostgresErrorCodes.CheckViolation || ex.SqlState.StartsWith("WW", StringComparison.Ordinal) || ex.SqlState == "P0001"),
            $"an ai signature row is refused: {ex?.SqlState} {ex?.MessageText}");
        var control = await R2Pack.RowCopyAsync(fx, l.X.Org, "app", "record_signature", o => o["actor_kind"] = "human");
        var ok = await fx.AsAppAsync(l.X.Org, c => R9Calc.TryAsync(c, sql, ("j", control)));
        Assert.True(ok?.SqlState != PostgresErrorCodes.CheckViolation, $"control: a human row passes the CHECK: {ok?.MessageText}");
    }
}
