using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R2Pack;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R2 (QA, red first): PEN-15 source floor with a recorded acknowledgment (AC1 to AC4, AC6, AC7; AC5 isolation lives in
/// Run9RetentionIsolationTests). The floor is the pack_default policy of test_pack_corrective_action (1 year, floor 1 year, citation
/// "Test source 4.2(b)", R2Pack P1). Mutable-clock host (R9Clk K1, R2Pack P2): the proposal date, acknowledged_at and the stamp dates read
/// IClock. Synthetic data. QA readings (stated):
/// F1. The acknowledgment travels on the existing propose route as acknowledgment {reason}; the acknowledgment row is written with the
///     proposal (who = the proposer, acknowledged_at = the proposal instant) and gets effective_from at approval.
/// F2. The acknowledgments report row carries recordTypeCode, floorValue, floorUnit, setValue, setUnit, reason, acknowledgedBy,
///     acknowledgedByName, acknowledgedAt, effectiveFrom; the report filters by recordType and from/to on effective_from.
/// F3. The SCR-AUD-005 banner text "Shorter than the source floor, acknowledged by (name) on (yyyy-MM-dd)" is carried by the record type
///     row of GET /records/record-types (any member; the date is the acknowledgment date).
/// F4. A pack record is closed open -> in_review -> closed; its retention stamp is written at close (trigger event closed).
/// </summary>
public sealed class R2RetentionFloorTests(TestDatabase fx)
{
    private const string FloorText = "This is shorter than the 1 year the source requires. Record why before saving a shorter period.";
    private const string AckReason = "Records are also kept in the customer's archive system";

    private async Task<(R9Calc.Ctx X, Guid Type)> CtxAsync(string key)
    {
        var x = await OrgAsync(fx, "r2f-" + key);
        return (x, await TypeIdAsync(fx, x.Org, CorrectiveAction));
    }

    private Task<long> AcksAsync(Guid org, Guid type) => fx.CountAsync(org, "SELECT count(*) FROM rules.retention_acknowledgment WHERE record_type_id = @t", ("t", type));

    private Task<long> OverridesAsync(Guid org, Guid type) =>
        fx.CountAsync(org, "SELECT count(*) FROM rules.retention_policy WHERE record_type_id = @t AND scope = 'org_override' AND org_id = @o", ("t", type), ("o", org));

    private static async Task<JsonObject[]> PendingProposalsAsync(ApiClient c, Guid type) =>
        [.. (await R9Calc.ListAsync(c, Proposals)).Where(p => R9Calc.G(p, "recordTypeId") == type && (string?)p["status"] == "pending")];

    /// <summary>A corrective action created at <paramref name="created"/> and closed at <paramref name="closed"/> by administrator A; returns its id.</summary>
    private static async Task<Guid> ClosedRecordAsync(R9Calc.Ctx x, string title, DateTimeOffset created, DateTimeOffset closed)
    {
        R9Clk.Now = created;
        var id = R9Calc.Id(await CorrectiveActionAsync(x.AdminA, x, title));
        R9Clk.Now = closed;
        await StatusOkAsync(x.AdminA, id, "in_review");
        await StatusOkAsync(x.AdminA, id, "closed");
        return id;
    }

    /// <summary>A pending 6-month override with the AC1 acknowledgment proposed by A at 2027-02-01; returns the proposal id.</summary>
    private static async Task<Guid> AcknowledgedProposalAsync(R9Calc.Ctx x, Guid type)
    {
        R9Clk.Now = R9Clk.Utc(2027, 2, 1);
        return R9Calc.Id(await R9Calc.OkAsync(await ProposeAsync(x.AdminA, ProposalBody(type, 6, "month", AckReason)), "propose 6 months with an acknowledgment"));
    }

    /// <summary>A second browser tab of the person: a new session (password, then the authenticator code of R9Clk.Now).</summary>
    private static async Task<ApiClient> SecondTabAsync(TestDatabase fx, R9Calc.Ctx x, Person p)
    {
        var c = new ApiClient(R9Clk.Host(fx));
        var body = await R9Calc.OkAsync(await c.PostAsync("/api/v1/auth/sign-in", new { organization = x.O.Org.Code, email = p.Email, password = fx.Password }), "second tab sign-in");
        Assert.Equal("mfa_required", (string?)body["status"]);
        await R9Calc.OkAsync(await c.PostAsync("/api/v1/auth/mfa/verify", new { ticket = (string)body["ticket"]!, code = Code(p), recoveryCode = (string?)null }), "second tab verify");
        await R9Clk.KeepSessionsAsync(fx, x.Org);
        return c;
    }

    // ============================================================================ AC1

    [Fact] // PEN-15-AC1: 6 months without an acknowledgment is 422 retention_below_floor with the entry text and nothing stored; with the reason the proposal and one acknowledgment row (A, the reason, 2027-02-01) are stored and the proposal stays pending until another administrator approves it
    public async Task PEN15_AC1_GivenFloorOneYear_WhenShorterProposed_ThenRefusedUntilAcknowledged()
    {
        var (x, type) = await CtxAsync("ac1");
        R9Clk.Now = R9Clk.Utc(2027, 2, 1);
        var pendingBefore = (await PendingProposalsAsync(x.AdminA, type)).Length;

        await R9Calc.RefusedAsync(await ProposeAsync(x.AdminA, ProposalBody(type, 6, "month")), 422, "retention_below_floor", FloorText, "6 months without an acknowledgment");
        Assert.Equal(pendingBefore, (await PendingProposalsAsync(x.AdminA, type)).Length);
        Assert.Equal(0L, await AcksAsync(x.Org, type));

        var proposal = await AcknowledgedProposalAsync(x, type);
        var pending = await PendingProposalsAsync(x.AdminA, type);
        Assert.Contains(pending, p => R9Calc.Id(p) == proposal);
        // Run 12 Gate 4 (disclosed amendment, F1115): acknowledged_at is stamped on the database clock (CR2-3, 02632bb2; the DB-clock rule for
        // regulated timestamps), not the test IClock (2027-02-01): the row's instant is asserted to be the database now (within 120 s) and its
        // Chicago date is reported when it is not; who, why, floor and set values are unchanged.
        var row = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, """
            SELECT acknowledged_by::text, reason,
                   CASE WHEN abs(extract(epoch FROM acknowledged_at - clock_timestamp())) < 120 THEN 'db_clock'
                        ELSE to_char(acknowledged_at AT TIME ZONE 'America/Chicago', 'YYYY-MM-DD') END,
                   floor_value::text, floor_unit, set_value::text, set_unit
            FROM rules.retention_acknowledgment WHERE record_type_id = @t
            """, ("t", type)));
        Assert.Equal([$"{x.AdminAId}|{AckReason}|db_clock|1|year|6|month"], row);
        Assert.Equal(0L, await OverridesAsync(x.Org, type)); // still pending: no org_override policy yet

        R9Clk.Now = R9Clk.Utc(2027, 2, 2);
        var self = await ApproveProposalAsync(x.AdminA, proposal);
        Assert.False(self.IsSuccessStatusCode, $"the proposer cannot approve: {(int)self.StatusCode}");
        Assert.Equal(0L, await OverridesAsync(x.Org, type));
    }

    [Theory] // PEN-15 boundary: an acknowledgment reason under 10 or over 1000 characters, or whitespace only, is refused (422) and nothing is stored
    [InlineData("too short")]
    [InlineData("          ")]
    [InlineData(null)]
    public async Task PEN15_AC1_GivenBadAcknowledgmentReason_WhenProposed_Then422AndNothingStored(string? reason)
    {
        var (x, type) = await CtxAsync("ac1-bad-" + (reason?.Length ?? 0));
        R9Clk.Now = R9Clk.Utc(2027, 2, 1);
        var body = ProposalBody(type, 6, "month", "placeholder reason long enough");
        body["acknowledgment"] = new Dictionary<string, object?> { ["reason"] = reason };
        var res = await ProposeAsync(x.AdminA, body);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        var tooLong = ProposalBody(type, 6, "month", new string('r', 1001));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ProposeAsync(x.AdminA, tooLong)).StatusCode);
        Assert.Equal(0L, await AcksAsync(x.Org, type));
        Assert.Empty(await PendingProposalsAsync(x.AdminA, type));
    }

    // ============================================================================ AC2

    [Fact] // PEN-15-AC2: R1 closed 2027-01-05 keeps 2028-01-05; the override approved by B on 2027-03-01 stamps R2 (closed 2027-03-10) to 2027-09-10; a direct ww_app update of R1 to 2027-07-05 fails WW002 "retain_until cannot be shortened"
    public async Task PEN15_AC2_GivenApprovedShorterOverride_WhenLaterRecordCloses_ThenOnlyLaterStampsShorter()
    {
        var (x, type) = await CtxAsync("ac2");
        var r1 = await ClosedRecordAsync(x, "CA-R1", R9Clk.Utc(2027, 1, 5, 14), R9Clk.Utc(2027, 1, 5));
        Assert.Equal("2028-01-05", (await StampAsync(fx, x.Org, r1)).Until);

        var proposal = await AcknowledgedProposalAsync(x, type);
        R9Clk.Now = R9Clk.Utc(2027, 3, 1);
        await R9Calc.OkAsync(await ApproveProposalAsync(x.AdminB, proposal), "B approves the acknowledged override");

        var r2 = await ClosedRecordAsync(x, "CA-R2", R9Clk.Utc(2027, 3, 9), R9Clk.Utc(2027, 3, 10));
        await PassAsync(x.AdminA, R9Clk.Utc(2027, 3, 11));
        Assert.Equal("2027-09-10", (await StampAsync(fx, x.Org, r2)).Until);
        Assert.Equal("2028-01-05", (await StampAsync(fx, x.Org, r1)).Until);

        var ex = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, "UPDATE rules.retention_stamp SET retain_until = DATE '2027-07-05' WHERE record_id = @r", ("r", r1)));
        Assert.True(ex is not null && ex.MessageText.Contains("retain_until cannot be shortened", StringComparison.Ordinal), $"WW002 expected, got {ex?.SqlState} {ex?.MessageText}");
        Assert.Equal("WW002", ex!.SqlState);
        Assert.Equal("2028-01-05", (await StampAsync(fx, x.Org, r1)).Until);
    }

    // ============================================================================ AC3

    [Fact] // PEN-15-AC3: 18 months is accepted without an acknowledgment (no acknowledgment row); once approved the stamper uses the longest policy: a record closed 2027-04-01 is kept to 2028-10-01
    public async Task PEN15_AC3_GivenLongerOverride_WhenProposed_ThenNoAcknowledgmentAndLongestWins()
    {
        var (x, type) = await CtxAsync("ac3");
        R9Clk.Now = R9Clk.Utc(2027, 2, 1);
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await ProposeAsync(x.AdminA, ProposalBody(type, 18, "month")), "18 months"));
        Assert.Equal(0L, await AcksAsync(x.Org, type));
        R9Clk.Now = R9Clk.Utc(2027, 3, 1);
        await R9Calc.OkAsync(await ApproveProposalAsync(x.AdminB, proposal), "approve 18 months");

        var r = await ClosedRecordAsync(x, "CA-18", R9Clk.Utc(2027, 3, 30), R9Clk.Utc(2027, 4, 1));
        Assert.Equal("2028-10-01", (await StampAsync(fx, x.Org, r)).Until);
        Assert.Equal(0L, await AcksAsync(x.Org, type));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, FloorAcknowledged));
    }

    // ============================================================================ AC4

    [Fact] // PEN-15-AC4: after B's approval on 2027-03-01 the record type row shows "Shorter than the source floor, acknowledged by Ada Admin on 2027-02-01"; the report for March lists one row (floor 1 year, set 6 months, the reason); records.retentionfloor.acknowledged exists once, written with the proposal
    public async Task PEN15_AC4_GivenApprovedAcknowledgment_WhenScreenAndReportRead_ThenBannerRowAndAudit()
    {
        var (x, type) = await CtxAsync("ac4");
        var proposal = await AcknowledgedProposalAsync(x, type);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, FloorAcknowledged));
        R9Clk.Now = R9Clk.Utc(2027, 3, 1);
        await R9Calc.OkAsync(await ApproveProposalAsync(x.AdminB, proposal), "approve");

        var types = await R9Calc.ListAsync(x.AdminA, RecordTypes);
        var row = types.SingleOrDefault(t => (string?)t["code"] == CorrectiveAction);
        Assert.True(row is not null, "the pack type is listed on SCR-AUD-005 for an organization with the pack on");
        // Run 12 Gate 4 (disclosed amendment, F1115): the banner date is the acknowledgment's date, and acknowledged_at is on the database clock
        // (CR2-3, 02632bb2), so the expected date is the Chicago date of the stored acknowledged_at, which must be the database now (within 120 s
        // of the read; the approval above runs seconds after the proposal).
        var ackDate = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT CASE WHEN abs(extract(epoch FROM a.acknowledged_at - clock_timestamp())) < 120 THEN to_char(a.acknowledged_at AT TIME ZONE o.default_time_zone, 'YYYY-MM-DD')
                        ELSE 'not on the database clock: ' || a.acknowledged_at::text END
            FROM rules.retention_acknowledgment a JOIN platform.organization o ON o.id = @o WHERE a.record_type_id = @t
            """, ("t", type), ("o", x.Org)));
        Assert.Contains($"Shorter than the source floor, acknowledged by Ada Admin on {ackDate}", row!.ToJsonString(), StringComparison.Ordinal);

        var report = await R9Calc.ListAsync(x.AdminA, $"{Acknowledgments}?recordType={CorrectiveAction}&from=2027-03-01&to=2027-03-31");
        var ack = Assert.Single(report);
        Assert.Equal(AckReason, (string?)ack["reason"]);
        Assert.Equal("1", R9Calc.S(ack, "floorValue"));
        Assert.Equal("year", (string?)ack["floorUnit"]);
        Assert.Equal("6", R9Calc.S(ack, "setValue"));
        Assert.Equal("month", (string?)ack["setUnit"]);
        Assert.Equal("Ada Admin", (string?)ack["acknowledgedByName"]);
        Assert.Empty(await R9Calc.ListAsync(x.AdminA, $"{Acknowledgments}?recordType={CorrectiveAction}&from=2027-04-01&to=2027-04-30")); // the date filter is real
    }

    [Fact] // PEN-15-AC4 (same transaction): with records.retentionfloor.acknowledged refused by the database, the acknowledged proposal fails and neither the proposal nor the acknowledgment is stored
    public async Task PEN15_AC4_GivenAuditWriterFails_WhenAcknowledgedProposal_ThenNothingStored()
    {
        var (x, type) = await CtxAsync("ac4-atomic");
        R9Clk.Now = R9Clk.Utc(2027, 2, 1);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, FloorAcknowledged, () => ProposeAsync(x.AdminA, ProposalBody(type, 6, "month", AckReason)));
        Assert.False(res.IsSuccessStatusCode, $"the proposal fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await AcksAsync(x.Org, type));
        Assert.Empty(await PendingProposalsAsync(x.AdminA, type));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, "retention_policy.proposed"));
    }

    // ============================================================================ AC6

    [Fact] // PEN-15-AC6: rules.audit_covered_until for a record stamped to 2030-01-31 returns 2030-01-31 or later (null never for a stamped record); a purge policy for audit_event is refused "cannot be purged"; the audit rows of the record stay
    public async Task PEN15_AC6_GivenStampedRecord_WhenAuditCoverageRead_ThenAtLeastTheStampAndAuditPurgeRefused()
    {
        var x = await OrgAsync(fx, "r2f-ac6");
        R9Clk.Now = R9Clk.Utc(2027, 1, 30);
        var id = R9Calc.Id(await CreateOkAsync(x.AdminA, RecordBody(LeakRepair, x.South, "LR-AC6", new Dictionary<string, object?> { ["leak_point"] = "Service valve" })));
        R9Clk.Now = R9Clk.Utc(2027, 1, 31);
        await StatusOkAsync(x.AdminA, id, "closed");
        Assert.Equal("2030-01-31", (await StampAsync(fx, x.Org, id)).Until);

        var covered = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string?>(c, "SELECT to_char(rules.audit_covered_until(@o, @e), 'YYYY-MM-DD')", ("o", x.Org), ("e", id)));
        Assert.True(covered is not null && string.CompareOrdinal(covered, "2030-01-31") >= 0, $"audit_covered_until {covered}");
        var unstamped = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string?>(c, "SELECT rules.audit_covered_until(@o, @e)::text", ("o", x.Org), ("e", Guid.CreateVersion7())));
        Assert.Null(unstamped); // null reads as keep

        var auditType = await TypeIdAsync(fx, x.Org, "audit_event");
        await R9Calc.RefusedAsync(await x.AdminA.PostAsync(V1 + "/records/purge-policies", new { recordTypeId = auditType }), 422, null, "cannot be purged", "purge policy for audit_event");
        Assert.True(await AuditAsync(fx, x.Org, PackRecordClosed, id) >= 1);
    }

    // ============================================================================ AC7

    [Fact] // PEN-15-AC7: the AC1 proposal submitted twice at the same moment (two tabs, own operation ids): one succeeds, the other is 409; one pending proposal and one acknowledgment row; the proposer still cannot approve
    public async Task PEN15_AC7_GivenDoubleSubmit_WhenBothArrive_ThenOneProposalOneAcknowledgment409()
    {
        var (x, type) = await CtxAsync("ac7");
        var ada = await BaselinePersonAsync(fx, x, BaselineRoles.Administrator, "tabs", []);
        R9Clk.Now = R9Clk.Utc(2027, 2, 1);
        var tab2 = await SecondTabAsync(fx, x, ada);
        var results = await Task.WhenAll(
            ProposeAsync(ada.Client, ProposalBody(type, 6, "month", AckReason)),
            ProposeAsync(tab2, ProposalBody(type, 6, "month", AckReason)));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1L, await AcksAsync(x.Org, type));
        var pending = Assert.Single(await PendingProposalsAsync(x.AdminA, type));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, FloorAcknowledged));

        R9Clk.Now = R9Clk.Utc(2027, 2, 2);
        Assert.False((await ApproveProposalAsync(ada.Client, R9Calc.Id(pending))).IsSuccessStatusCode);
        Assert.Equal(0L, await OverridesAsync(x.Org, type));
    }
}
