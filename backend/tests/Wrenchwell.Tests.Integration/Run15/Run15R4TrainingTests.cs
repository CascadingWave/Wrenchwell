using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15d;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R4 REC-47 (training record for the e-record system: a warning at the grant of a signing permission, the built warn-or-block at signing;
/// D6, RD5, PD19, RS-2), QA red first. Contract D4 of R15d. World: R15c E1 (2027-01-18). The person is attested BEFORE the grant (the R2
/// grant-time attestation guard, REC-25, is not what these tests exercise). Synthetic data.
/// </summary>
public sealed class Run15R4TrainingTests(TestDatabase fx)
{
    private static JsonObject[] Warnings(JsonObject answer) => R15.Arr(answer, "warnings");

    private async Task<Guid> TrainingTypeAsync(Guid org)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.qualification_type WHERE lower(name) = lower(@n)", ("n", TrainingType)));
        Assert.True(rows.Count == 1, $"the qualification type \"{TrainingType}\" is provisioned at switch-on from the shipped qualification_requirements (spec 4.1): {rows.Count}");
        return Guid.Parse(rows[0]);
    }

    [Fact] // REC-47-AC1 (red first): Imani (no training) is granted a role holding pack_records.sign at South: the assignment is stored, the answer carries one warning ers_training_missing naming the type, warning_at_grant is audited with her id and the role; the signers report lists her with training_gap true
    public async Task REC47_AC1_GivenNoTraining_WhenSigningRoleGranted_ThenWarningAuditedAndReported()
    {
        var w = await R15c.WorldAsync(fx, "r15-47a1");
        await TrainingTypeAsync(w.X.Org);
        var imani = await R15b.PlainUserAsync(fx, w.X, "Imani");
        await R15b.AttestAsync(w.X.AdminB, imani);
        var role = await RoleAsync(w.X);
        var answer = await R9Calc.OkAsync(await R15b.AssignRawAsync(w.X.AdminA, imani, role, w.X.South), "grant the signing role");
        Assert.Equal(1L, await R15b.AssignmentsAsync(fx, w.X.Org, imani, role));
        var warning = Assert.Single(Warnings(answer));
        Assert.Equal(TrainingMissing, R9Calc.S(warning, "code"));
        Assert.Equal(TrainingType, R9Calc.S(warning, "typeName"));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.X.Org, WarningAtGrant, imani));

        var row = RowOf(await RowsAsync(w.X.AdminA, RepSigners), "user_id", imani);
        Assert.True(row is not null && Flag(row, "training_gap") == true && R15c.Str(row, "training_state") == "missing", "the signers report lists Imani with training_gap true: " + row?.ToJsonString());
    }

    [Fact] // REC-47-AC3 (red first): an expired training warns ers_training_expired with the date; the same role granted again (a second site) warns again and writes a second row; a valid training gives no warning; a role without a sign verb gives no warning
    public async Task REC47_AC3_GivenExpiredValidAndNonSigningRole_WhenGranted_ThenWarnOnlyWhenNeeded()
    {
        var w = await R15c.WorldAsync(fx, "r15-47a3");
        var type = await TrainingTypeAsync(w.X.Org);
        var role = await RoleAsync(w.X);
        var lapsed = await R15b.PlainUserAsync(fx, w.X, "Lapsed");
        await R15b.AttestAsync(w.X.AdminB, lapsed);
        await R4P.AddQualOkAsync(w.X.AdminA, lapsed, R4P.QualBody(type, "2026-01-11", "2027-01-11", basis: new() { ["content_version"] = "ERS-2026.1" }), "an expired training");
        var first = await R9Calc.OkAsync(await R15b.AssignRawAsync(w.X.AdminA, lapsed, role, w.X.South), "grant at South");
        var warning = Assert.Single(Warnings(first));
        Assert.Equal(TrainingExpired, R9Calc.S(warning, "code"));
        Assert.Equal("2027-01-11", R9Calc.S(warning, "expiresOn"));
        var second = await R4P.SiteAsync(fx, w.X, "Second Line", "SL");
        Assert.Single(Warnings(await R9Calc.OkAsync(await R15b.AssignRawAsync(w.X.AdminA, lapsed, role, second), "grant again at the second site")));
        Assert.Equal(2L, await R9Calc.AuditAsync(fx, w.X.Org, WarningAtGrant, lapsed));

        var trained = await R15b.PlainUserAsync(fx, w.X, "Trained");
        await R15b.AttestAsync(w.X.AdminB, trained);
        await R4P.AddQualOkAsync(w.X.AdminA, trained, R4P.QualBody(type, "2027-01-11", null, basis: new() { ["content_version"] = "ERS-2027.1" }), "a valid training");
        Assert.Empty(Warnings(await R9Calc.OkAsync(await R15b.AssignRawAsync(w.X.AdminA, trained, role, w.X.South), "grant to a trained person")));
        var viewer = await R15b.PlainUserAsync(fx, w.X, "Viewer");
        Assert.Empty(Warnings(await R9Calc.OkAsync(await R15b.AssignRawAsync(w.X.AdminA, viewer, await RoleAsync(w.X, "view"), w.X.South), "a role without a sign verb")));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, w.X.Org, WarningAtGrant, trained) + await R9Calc.AuditAsync(fx, w.X.Org, WarningAtGrant, viewer));
    }

    [Fact] // REC-47-AC2 (red first: the shipped type): Dana's training expired; a warn row on the Part 11 record type asks a reason (409 qualification_warning), the reason signs with one override row; set to block, the next signing is refused 409 qualification_required and signing_blocked is written
    public async Task REC47_AC2_GivenExpiredTraining_WhenSigning_ThenWarnThenCustomerBlock()
    {
        var w = await R15c.WorldAsync(fx, "r15-47a2");
        var type = await TrainingTypeAsync(w.X.Org);
        await R4P.AddQualOkAsync(w.X.AdminA, w.Dana.Id, R4P.QualBody(type, "2026-01-11", "2027-01-11"), "Dana's expired training");
        var req = R9Calc.Id(await R4P.ReqOkAsync(w.X.AdminA, R4P.ReqBody("record_type", null, Slotted, type, checkAt: ["signing"])));
        var rec = await Part11RecordAsync(w.X, w.Dana.Client, "CA-47");
        Dictionary<string, object?> Body(int v, string? reason) { var b = SigBody(1, v, fx.Password, CodeOf(w.Dana)); b["qualificationAckReason"] = reason; return b; }

        await R9Calc.RefusedAsync(await PostSigAsync(w.Dana.Client, rec, Body(await VersionAsync(w.Dana.Client, rec), null)), 409, R4P.QualWarning, TrainingType, "no reason");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec));
        await R9Calc.OkAsync(await PostSigAsync(w.Dana.Client, rec, Body(await VersionAsync(w.Dana.Client, rec), "Refresher booked for next week (QA)")), "with a reason");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, w.X.Org, R4P.SigningOverridden));

        await R9Calc.OkAsync(await R4P.EnforceAsync(w.X.AdminA, req, "block", "Quality requires current training (QA)"), "the customer sets block");
        var next = await SlottedAsync(w.Dana.Client, w.X, "CA-47B-" + Hex(4));
        await R9Calc.RefusedAsync(await PostSigAsync(w.Dana.Client, next, Body(await VersionAsync(w.Dana.Client, next), "Refresher booked for next week (QA)")), 409, R4P.QualRequired, null, "block");
        Assert.True(await R9Calc.AuditAsync(fx, w.X.Org, R4P.SigningBlocked) >= 1, "signing_blocked is written in its own unit");
    }

    [Fact] // REC-47-AC3 isolation (red first): Nadia (Bravo administrator) sees no Alpha row in Bravo's signers report and gets the unknown 404 for Dana's id
    public async Task REC47_AC3_GivenForeignAdministrator_WhenReading_ThenNoAlphaRowAnd404()
    {
        var w = await R15c.WorldAsync(fx, "r15-47iso");
        var b = await R15c.WorldAsync(fx, "r15-47isob");
        var bravo = await RowsAsync(b.X.AdminA, RepSigners);
        Assert.Contains(bravo, r => R15c.Str(r, "user_id") == b.X.AdminAId.ToString() || R15c.Str(r, "user_id") == b.Dana.Id.ToString()); // detector: Bravo's own signers are listed
        Assert.Null(RowOf(bravo, "user_id", w.Dana.Id));
        Assert.Equal(await R15.NotFoundAsync(await b.X.AdminA.GetAsync($"{R15d.V1}/users/{Guid.CreateVersion7()}"), "random"),
            await R15.NotFoundAsync(await b.X.AdminA.GetAsync($"{R15d.V1}/users/{w.Dana.Id}"), "Nadia reads Dana"));
    }
}
