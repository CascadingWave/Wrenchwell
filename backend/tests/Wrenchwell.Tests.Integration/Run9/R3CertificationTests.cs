using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R3, PEN-28 certification and status clearance (AC1 to AC7), red first. Routes and bodies: R3Sig Q7. The certification is an
/// append-only app.certification row signed in the same transaction through the record signing core (one app.record_signature row with
/// subject_kind certification). Clearance rules are test_pack data on test_pack_vehicle_hold "released" (R3Sig Q1): generic (no override),
/// template yard_move (override allowed), template road (no override). The clearance reads the effective certification of the hold's asset
/// (latest by certified_at). The timeline route is GET /timeline/assets/{id} (K537). Override verb: QA reads "records.approve" as an
/// administrator-held pack_records verb (the clerk role without it is refused 403).
/// </summary>
public sealed class R3CertificationTests(TestDatabase fx)
{
    private const string Noise = "Reported noise was a loose mud flap, reattached";

    private async Task<(R9Calc.Ctx X, R2Pack.Person Eli, Guid Truck)> SetupAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(8);
        var eli = await SignerAsync(fx, x, "Eli");
        var truck = await R2Pack.AssetAsync(fx, x, x.South, "Truck 14", "TRK");
        return (x, eli, truck);
    }

    private async Task<Guid> CertifyOkAsync(R2Pack.Person p, string outcome, Guid asset, string? reason, Guid? supersedes = null) =>
        R9Calc.Id(await R9Calc.OkAsync(await CertifyAsync(p.Client, CertBody(outcome, "asset", asset, reason, fx.Password, CodeOf(p), supersedes)), $"certify {outcome}"));

    private Task<Guid> HoldAsync(R9Calc.Ctx x, ApiClient c, Guid truck, string template = "standard") =>
        RecordAsync(c, x, Hold, "HOLD-" + Hex(4), new() { ["template"] = template, ["defect"] = "Noise from rear axle" }, truck);

    private async Task<string?> RecordStatusAsync(ApiClient c, Guid record) => R9Calc.S(await R2Pack.GetAsync(c, record), "status");

    // ============================================================================ AC1

    [Fact] // PEN-28-AC1: Eli certifies Truck 14 repair_unnecessary with the reason at 14:10: one certification row and one record_signature (subject_kind certification) with version, hash and stored content; the asset timeline shows the certification
    public async Task PEN28_AC1_GivenAsset_WhenCertified_ThenCertificationSignedAndOnTimeline()
    {
        var (x, eli, truck) = await SetupAsync("p28-ac1");
        Now = Day16(14, 10);
        var signFrom = await R7.DbNowAsync(fx);
        var cert = await CertifyOkAsync(eli, "repair_unnecessary", truck, Noise);
        var signTo = await R7.DbNowAsync(fx);
        // Run 9 R7 (disclosed amendment, register K741, authorized by the Orchestrator): the signing time is the database clock (DE4); certified_at
        // (was 2027-01-18T20:10) lies between two database reads around the request; the other columns stay exact
        Assert.Equal($"repair_unnecessary|asset|{truck}|{Noise}|{eli.Id}", (await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, """
            SELECT outcome, subject_type, subject_id::text, reason, certifier_user_id::text
            FROM app.certification WHERE id = @c
            """, ("c", cert)))).Single());
        var certifiedAt = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT certified_at AT TIME ZONE 'UTC' FROM app.certification WHERE id = @c", ("c", cert)));
        Assert.InRange(new DateTimeOffset(DateTime.SpecifyKind(certifiedAt, DateTimeKind.Utc)), signFrom.AddMilliseconds(-5), signTo.AddMilliseconds(5));
        Assert.Equal("1|sha256-jcs|true", (await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, """
            SELECT count(*) OVER ()::text, hash_alg, (signed_content IS NOT NULL AND record_version IS NOT NULL)::text
            FROM app.record_signature WHERE subject_kind = 'certification' AND certification_id = @c
            """, ("c", cert)))).Single());
        var view = await R9Calc.OkAsync(await eli.Client.GetAsync($"{Certs}/{cert}"), "GET certification");
        Assert.Equal(RepairCertLabel, R9Calc.S(view, "certificationTypeLabel"));
        var timeline = await (await x.AdminA.GetAsync($"{R3Sig.V1}/timeline/assets/{truck}")).Content.ReadAsStringAsync();
        Assert.Contains(cert.ToString(), timeline, StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ AC2

    [Fact] // PEN-28-AC2: a hold of Truck 14 moved to released before any certification is 409 status_clearance_required with the entry's text and stays held; after the certification it succeeds; after a later not_certified a new hold is refused again
    public async Task PEN28_AC2_GivenClearanceRule_WhenReleasingBeforeAndAfterCertification_ThenRefusedThenAllowedThenRefused()
    {
        var (x, eli, truck) = await SetupAsync("p28-ac2");
        var hold = await HoldAsync(x, eli.Client, truck);
        Assert.Equal("held", await RecordStatusAsync(eli.Client, hold));
        Now = Day16(13);
        await R9Calc.RefusedAsync(await StatusAsync(eli.Client, hold, "released"), 409, ClearanceRequired, "Repair certification is required before this status.", "release without a certification");
        Assert.Equal("held", await RecordStatusAsync(eli.Client, hold));
        Now = Day16(14, 10);
        await CertifyOkAsync(eli, "repair_unnecessary", truck, Noise);
        await R9Calc.OkAsync(await StatusAsync(eli.Client, hold, "released"), "release after the certification");
        Assert.Equal("released", await RecordStatusAsync(eli.Client, hold));

        Now = Day16(15);
        await CertifyOkAsync(eli, "not_certified", truck, "Axle noise came back on the road test (QA)");
        var hold2 = await HoldAsync(x, eli.Client, truck);
        await R9Calc.RefusedAsync(await StatusAsync(eli.Client, hold2, "released"), 409, ClearanceRequired, null, "the latest outcome is not_certified");
    }

    // ============================================================================ AC3

    [Fact] // PEN-28-AC3: an administrator (records.approve) clears a yard_move hold with an override reason (records.clearance.overridden, one notice); the same on a road hold is 403 status_clearance_override_not_allowed; a clerk without the approve verb is 403
    public async Task PEN28_AC3_GivenOverridePerTemplate_WhenClearingWithReason_ThenYardMoveOnly()
    {
        var (x, eli, truck) = await SetupAsync("p28-ac3");
        var yard = await HoldAsync(x, eli.Client, truck, "yard_move");
        var road = await HoldAsync(x, eli.Client, truck, "road");
        Now = Day16(13);
        const string reason = "Tow to shop, no road use";
        Assert.Equal(HttpStatusCode.Forbidden, (await StatusAsync(eli.Client, yard, "released", reason)).StatusCode);
        Assert.Equal("held", await RecordStatusAsync(eli.Client, yard));
        await R9Calc.OkAsync(await StatusAsync(x.AdminA, yard, "released", reason), "override on yard_move");
        Assert.Equal("released", await RecordStatusAsync(eli.Client, yard));
        Assert.Contains(reason, await AuditTextAboutAsync(fx, x.Org, ClearanceOverridden, yard), StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = 'status.clearance_override' AND n.recipient_user_id = @u
            """, ("u", x.AdminAId)));
        await R9Calc.RefusedAsync(await StatusAsync(x.AdminA, road, "released", reason), 403, ClearanceOverrideNotAllowed, null, "override on road");
        Assert.Equal("held", await RecordStatusAsync(eli.Client, road));
    }

    // ============================================================================ AC4

    [Fact] // PEN-28-AC4: an owner-context UPDATE of the outcome is refused WW001; a correcting row with supersedes_certification_id exists and is the effective one; the first row and its signature are unchanged
    public async Task PEN28_AC4_GivenCertification_WhenOwnerUpdatesAndCorrectionRecorded_ThenWW001AndLatestEffective()
    {
        var (x, eli, truck) = await SetupAsync("p28-ac4");
        Now = Day16(14, 10);
        var first = await CertifyOkAsync(eli, "repair_unnecessary", truck, Noise);
        // ww_app holds no UPDATE on app.certification (42501 before any trigger), and the owner role sees no row under FORCE RLS: the probe
        // runs as the superuser (RLS bypassed, triggers still fire; the R3ReportExportRequest isolation pattern) inside a rolled-back
        // transaction, so the WW001 freeze trigger is what refuses
        await using (var super = await fx.OpenAsync(DbRole.Super))
        await using (var tx = await super.BeginTransactionAsync())
        {
            var ex = await R9Calc.TryAsync(super, "UPDATE app.certification SET outcome = 'certified' WHERE id = @c", ("c", first));
            Assert.True(ex?.SqlState == "WW001", $"certification rows are frozen: {ex?.SqlState} {ex?.MessageText}");
            await tx.RollbackAsync();
        }

        Now = Day16(15);
        var fix = await CertifyOkAsync(eli, "certified", truck, "Mud flap bracket replaced as well (QA)", first);
        var effective = await R9Calc.OkAsync(await eli.Client.GetAsync($"{Certs}/for-subject?subjectType=asset&subjectId={truck}"), "effective certification");
        var items = R9Calc.Items(effective);
        var eff = items.Length > 0 ? items.Single(i => (R9Calc.S(i, "certificationTypeCode") ?? RepairCert) == RepairCert) : effective;
        Assert.Equal(fix, R9Calc.G(eff, "id") ?? R9Calc.G(eff, "certificationId"));
        Assert.Equal("repair_unnecessary", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT outcome FROM app.certification WHERE id = @c", ("c", first))));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_signature WHERE certification_id = @c", ("c", first)));
    }

    // ============================================================================ AC5

    [Fact] // PEN-28-AC5: certification at Part 11: Eli with the password only is refused signature_factor_required; with password and code it succeeds; a direct insert with signer_actor_kind 'ai' fails 23514
    public async Task PEN28_AC5_GivenPart11Certification_WhenPasswordOnlyThenBoth_ThenRefusedThenSigned()
    {
        var (x, eli, truck) = await SetupAsync("p28-ac5");
        Now = Day16(7);
        await Part11Async(x, "certification");
        Now = Day16(14);
        await FactorRefusedAsync(await CertifyAsync(eli.Client, CertBody("certified", "asset", truck, "Brakes relined (QA)", fx.Password, null)), "password only");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.certification"));
        var cert = await CertifyOkAsync(eli, "certified", truck, "Brakes relined (QA)");
        Assert.Equal("part11|credential_and_second_factor", (await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT level, auth_method FROM app.record_signature WHERE certification_id = @c", ("c", cert)))).Single());

        var sql = await R9Calc.InsertCopySqlAsync(fx, "certification");
        var json = await R9Calc.RowCopyAsync(fx, x.Org, "certification", o => o["signer_actor_kind"] = "ai");
        var ex = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.CheckViolation, $"certification ai: expected 23514, got {ex?.SqlState} {ex?.MessageText}");
    }

    // ============================================================================ AC6

    [Fact] // PEN-28-AC6: B reads A's certification and clearance rule list (no A row), certifies A's asset id (404, nothing stored), and B's own hold is not cleared by A's certification; NC: A's user reads A's certification
    public async Task PEN28_AC6_GivenOtherOrganization_WhenReadingCertifyingClearing_Then404AndOwnDataOnly()
    {
        var (a, aEli, aTruck) = await SetupAsync("p28-ac6a");
        Now = Day16(14, 10);
        var cert = await CertifyOkAsync(aEli, "certified", aTruck, "Repaired (QA)");
        var (b, bEli, bTruck) = await SetupAsync("p28-ac6b");
        var unknown = await UnknownBodyAsync(bEli.Client, $"{Certs}/{Guid.CreateVersion7()}");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await bEli.Client.GetAsync($"{Certs}/{cert}"), "B reads A's certification"));
        Assert.DoesNotContain(await R9Calc.ListAsync(bEli.Client, Certs), r => R9Calc.G(r, "id") == cert);
        var aRules = (await fx.AsAppAsync(a.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.status_clearance_rule"))).ToHashSet();
        Assert.DoesNotContain(await R9Calc.ListAsync(bEli.Client, ClearanceRules), r => aRules.Contains(R9Calc.S(r, "id") ?? string.Empty));
        Now = Day16(15);
        Assert.Equal(HttpStatusCode.NotFound, (await CertifyAsync(bEli.Client, CertBody("certified", "asset", aTruck, "Stranger (QA)", fx.Password, CodeOf(bEli)))).StatusCode);
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.certification"));
        var bHold = await HoldAsync(b, bEli.Client, bTruck);
        await R9Calc.RefusedAsync(await StatusAsync(bEli.Client, bHold, "released"), 409, ClearanceRequired, null, "B's hold is not cleared by A's certification");
        Assert.Equal(HttpStatusCode.OK, (await aEli.Client.GetAsync($"{Certs}/{cert}")).StatusCode); // NC1
    }

    // ============================================================================ AC7

    [Fact] // PEN-28-AC7: records.certification.recorded and records.signature.signed are written with the certification; records.clearance.refused carries the rule id and the certification type id; with records.certification.recorded refused neither the certification nor its signature is stored
    public async Task PEN28_AC7_GivenCertificationAndRefusal_WhenAuditRead_ThenSameTransaction()
    {
        var (x, eli, truck) = await SetupAsync("p28-ac7");
        var hold = await HoldAsync(x, eli.Client, truck);
        Now = Day16(13);
        await R9Calc.RefusedAsync(await StatusAsync(eli.Client, hold, "released"), 409, ClearanceRequired, null, "refused");
        var refused = await AuditTextAboutAsync(fx, x.Org, ClearanceRefused, hold);
        var rule = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT s.id FROM app.status_clearance_rule s JOIN rules.record_type t ON t.id = s.record_type_id WHERE t.code = @t AND s.template_code IS NULL
            """, ("t", Hold)));
        Assert.Contains(rule.ToString(), refused, StringComparison.OrdinalIgnoreCase);

        Now = Day16(14);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, CertRecorded, () => CertifyAsync(eli.Client, CertBody("certified", "asset", truck, "Repaired (QA)", fx.Password, CodeOf(eli))));
        Assert.False(res.IsSuccessStatusCode, $"certification with the audit refused must fail: {(int)res.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.certification"));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_signature WHERE subject_kind = 'certification'"));

        Now = Day16(14, 10);
        var cert = await CertifyOkAsync(eli, "certified", truck, "Repaired (QA)");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, CertRecorded, cert));
        var sig = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.record_signature WHERE certification_id = @c", ("c", cert)));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, Signed, sig));
    }
}
