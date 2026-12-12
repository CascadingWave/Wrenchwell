using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R2, PEN-14 signature level per record type, effective-dated (AC1 to AC6), red first, through GET|POST
/// /records/record-types/{code}/signature-levels and POST .../{id}/approve (K514: approval with records.approve; an Administrator holds every
/// records verb) and through pack record signing (R2Pack P3). Mutable clock (R9Clk K1); Plant 1 = x.South (America/Chicago). Synthetic data.
/// QA readings (stated):
/// L1. Save body {level, effectiveFrom (yyyy-MM-dd), reason}; the answer carries the row id. A raise is in force at once (approved by the
///     saver); a lowering is stored proposed (approvedAt null) until another administrator approves it.
/// L2. Level row view: id, level, effectiveFrom, approvedBy, approvedAt, proposedBy. The list answers an array or {items}.
/// L3. The level used by a signature is resolved on the signing instant's site-local date (PEN-14 design "onDate"); the resolver is checked
///     through signatures: at simple a password alone signs; at part11 the password alone is refused 403 signature_credentials_required.
/// L4. AC4's work-order half (the org rule signature.part11_enabled decides work-order signatures, before and after) is existing behaviour
///     covered by Run 3 SignatureTests (regression at Gate 4); here only the pack half (a past signature keeps its level) is asserted.
/// </summary>
public sealed class R2SignatureLevelTests(TestDatabase fx)
{
    private const string Part11Text = "A Part 11 style signature needs your password and an authenticator code.";

    private static async Task<Guid> SaveOkAsync(ApiClient c, string type, string level, string from) =>
        R9Calc.Id(await R9Calc.OkAsync(await R2Pack.SaveLevelAsync(c, type, level, from), $"save level {level} from {from}"));

    private static Task<JsonObject[]> LevelsAsync(ApiClient c, string type) => R9Calc.ListAsync(c, R2Pack.LevelsPath(type));

    private static async Task<Guid> RecordAsync(ApiClient c, R9Calc.Ctx x, string title) => R9Calc.Id(await R2Pack.CorrectiveActionAsync(c, x, title));

    private Task<List<string>> SignatureRowsAsync(Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT level, auth_method FROM app.record_signature WHERE pack_record_id = @r", ("r", record)));

    private async Task<(R9Calc.Ctx X, R2Pack.Person Clerk)> SetupAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        var clerk = await R2Pack.ClerkAsync(fx, x, "signer", [x.South]);
        return (x, clerk);
    }

    // ============================================================================ AC1: the level changes on its effective date

    [Fact] // PEN-14-AC1: part11 saved 2027-03-20 effective 2027-04-01: a signature at 2027-03-31 23:30 Chicago is simple, one at 2027-04-01 00:30 Chicago is part11 with credential_and_second_factor; records.signaturelevel.set holds old simple and new part11
    public async Task PEN14_AC1_GivenRaiseEffectiveApril1_WhenSignedEitherSideOfMidnight_ThenSimpleThenPart11()
    {
        var (x, clerk) = await SetupAsync("sl-ac1");
        Now = Utc(2027, 3, 15);
        var ca1 = await RecordAsync(clerk.Client, x, "CA-0001");
        var ca2 = await RecordAsync(clerk.Client, x, "CA-0002");
        Now = Utc(2027, 3, 20);
        var row = await SaveOkAsync(x.AdminA, R2Pack.CorrectiveAction, "part11", "2027-04-01");

        Now = new DateTimeOffset(2027, 4, 1, 4, 30, 0, TimeSpan.Zero); // 2027-03-31 23:30 CDT
        await R9Calc.OkAsync(await R2Pack.SignAsync(clerk.Client, ca1, "approved", fx.Password), "sign CA-0001 on 03-31 local");
        Now = new DateTimeOffset(2027, 4, 1, 5, 30, 0, TimeSpan.Zero); // 2027-04-01 00:30 CDT
        await R9Calc.OkAsync(await R2Pack.SignAsync(clerk.Client, ca2, "approved", fx.Password, R2Pack.Code(clerk)), "sign CA-0002 on 04-01 local");

        Assert.Equal("simple", (await SignatureRowsAsync(x.Org, ca1)).Single().Split('|')[0]);
        Assert.Equal(["part11|credential_and_second_factor"], await SignatureRowsAsync(x.Org, ca2));
        Assert.Equal("simple", (string?)Assert.Single(R1b.Items(await R2Pack.GetAsync(clerk.Client, ca1), "signatures"))["level"]);
        Assert.Equal("part11", (string?)Assert.Single(R1b.Items(await R2Pack.GetAsync(clerk.Client, ca2), "signatures"))["level"]);

        var text = await R2Pack.AuditTextAsync(fx, x.Org, R2Pack.LevelSet, row);
        Assert.Contains("simple", text, StringComparison.Ordinal);
        Assert.Contains("part11", text, StringComparison.Ordinal);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, R2Pack.LevelSet));
        var listed = (await LevelsAsync(x.AdminA, R2Pack.CorrectiveAction)).Single(r => R9Calc.G(r, "id") == row);
        Assert.Equal("part11", (string?)listed["level"]);
        Assert.Equal("2027-04-01", R9Calc.S(listed, "effectiveFrom"));
        Assert.NotNull(listed["approvedAt"]);
    }

    // ============================================================================ AC2: Part 11 refuses a weak ceremony

    [Fact] // PEN-14-AC2: at part11 (from 2027-04-01) a signature with the password only is 403 signature_credentials_required with the entry's text; no record_signature row, no signed audit row
    public async Task PEN14_AC2_GivenPart11Level_WhenPasswordOnly_Then403AndNothingStored()
    {
        var (x, clerk) = await SetupAsync("sl-ac2");
        Now = Utc(2027, 3, 20);
        var ca3 = await RecordAsync(clerk.Client, x, "CA-0003");
        await SaveOkAsync(x.AdminA, R2Pack.CorrectiveAction, "part11", "2027-04-01");
        Now = Utc(2027, 4, 2);

        await R9Calc.RefusedAsync(await R2Pack.SignAsync(clerk.Client, ca3, "approved", fx.Password), 403, "signature_credentials_required", Part11Text, "password only at part11");
        Assert.Equal(0L, await R2Rec.SignaturesAsync(fx, x.Org, ca3));
        Assert.Equal(0L, await R2Rec.AuditOfAsync(fx, x.Org, R2Pack.PackSignatureSigned, ca3));
        Now = Utc(2027, 4, 2, 16);
        await R9Calc.OkAsync(await R2Pack.SignAsync(clerk.Client, ca3, "approved", fx.Password, R2Pack.Code(clerk)), "control: password and code");
    }

    // ============================================================================ AC3: lowering needs a second administrator

    [Fact] // PEN-14-AC3: A proposes simple from 2027-05-15 on 05-10; A's own approval is 403 with the entry's text; B approves on 05-12; on 05-14 the level is still part11 (password alone refused), from 05-15 simple (password alone signs); proposed and approved audited by A and B
    public async Task PEN14_AC3_GivenLowering_WhenProposerThenOtherApproves_ThenInForceFromItsDateOnly()
    {
        var (x, clerk) = await SetupAsync("sl-ac3");
        Now = Utc(2027, 3, 20);
        var r14 = await RecordAsync(clerk.Client, x, "CA-0514");
        var r15 = await RecordAsync(clerk.Client, x, "CA-0515");
        await SaveOkAsync(x.AdminA, R2Pack.CorrectiveAction, "part11", "2027-04-01");

        Now = Utc(2027, 5, 10);
        var lower = await SaveOkAsync(x.AdminA, R2Pack.CorrectiveAction, "simple", "2027-05-15");
        var proposed = (await LevelsAsync(x.AdminA, R2Pack.CorrectiveAction)).Single(r => R9Calc.G(r, "id") == lower);
        Assert.True(proposed["approvedAt"] is null, "a lowering is stored proposed (not in force): " + proposed.ToJsonString());
        await R9Calc.RefusedAsync(await R2Pack.ApproveLevelAsync(x.AdminA, R2Pack.CorrectiveAction, lower), 403, null, "You proposed this change; another administrator must approve it.", "proposer approves");

        Now = Utc(2027, 5, 12);
        await R9Calc.OkAsync(await R2Pack.ApproveLevelAsync(x.AdminB, R2Pack.CorrectiveAction, lower), "B approves");

        Now = Utc(2027, 5, 14);
        await R9Calc.RefusedAsync(await R2Pack.SignAsync(clerk.Client, r14, "approved", fx.Password), 403, "signature_credentials_required", Part11Text, "05-14 still part11");
        Now = Utc(2027, 5, 15);
        await R9Calc.OkAsync(await R2Pack.SignAsync(clerk.Client, r15, "approved", fx.Password), "05-15 simple: password alone");
        Assert.Equal("simple", (await SignatureRowsAsync(x.Org, r15)).Single().Split('|')[0]);

        Assert.Contains(x.AdminAId.ToString(), await R2Pack.AuditTextAsync(fx, x.Org, R2Pack.LevelProposed, lower), StringComparison.OrdinalIgnoreCase);
        var approved = await R2Pack.AuditTextAsync(fx, x.Org, R2Pack.LevelApproved, lower);
        Assert.Contains(x.O.Admin2Id.ToString(), approved, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(x.AdminAId.ToString(), approved, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // PEN-14-AC3: a lowering approved after its effective date (proposed 05-10 for 05-15, approved 05-16) is 422 effective_date_passed with the entry's text; the row stays proposed
    public async Task PEN14_AC3_GivenLateApproval_WhenApprovedAfterEffectiveDate_Then422EffectiveDatePassed()
    {
        var (x, _) = await SetupAsync("sl-ac3late");
        Now = Utc(2027, 3, 20);
        await SaveOkAsync(x.AdminA, R2Pack.VehicleService, "part11", "2027-04-01");
        Now = Utc(2027, 5, 10);
        var lower = await SaveOkAsync(x.AdminA, R2Pack.VehicleService, "simple", "2027-05-15");
        Now = Utc(2027, 5, 16);
        await R9Calc.RefusedAsync(await R2Pack.ApproveLevelAsync(x.AdminB, R2Pack.VehicleService, lower), 422, "effective_date_passed",
            "The effective date has passed. Propose the change again.", "late approval");
        Assert.True((await LevelsAsync(x.AdminA, R2Pack.VehicleService)).Single(r => R9Calc.G(r, "id") == lower)["approvedAt"] is null);
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, x.Org, R2Pack.LevelApproved, lower));
    }

    [Fact] // PEN-14 rule (no backdating): a level saved with an effective date before today is refused 422 and nothing is stored
    public async Task PEN14_GivenPastEffectiveDate_WhenSaved_Then422()
    {
        var (x, _) = await SetupAsync("sl-back");
        Now = Utc(2027, 3, 20);
        await R9Calc.RefusedAsync(await R2Pack.SaveLevelAsync(x.AdminA, R2Pack.CorrectiveAction, "part11", "2027-03-01"), 422, null, null, "backdated level");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_type_signature_level WHERE effective_from = DATE '2027-03-01'"));
    }

    // ============================================================================ AC4: past signatures keep their level

    [Fact] // PEN-14-AC4 (pack half, L4): a signature made at simple on 2027-03-31 still says simple after the type is raised (row and view)
    public async Task PEN14_AC4_GivenSignatureAtSimple_WhenLevelRaisedLater_ThenSignatureStaysSimple()
    {
        var (x, clerk) = await SetupAsync("sl-ac4");
        Now = Utc(2027, 3, 15);
        var ca = await RecordAsync(clerk.Client, x, "CA-0331");
        Now = Utc(2027, 3, 31);
        await R9Calc.OkAsync(await R2Pack.SignAsync(clerk.Client, ca, "approved", fx.Password), "sign at simple");
        await SaveOkAsync(x.AdminA, R2Pack.CorrectiveAction, "part11", "2027-04-01");
        Now = Utc(2027, 4, 5);
        Assert.Equal("simple", (await SignatureRowsAsync(x.Org, ca)).Single().Split('|')[0]);
        Assert.Equal("simple", (string?)Assert.Single(R1b.Items(await R2Pack.GetAsync(clerk.Client, ca), "signatures"))["level"]);
    }

    // ============================================================================ AC5: tenant isolation

    [Fact] // PEN-14-AC5: Bravo (test_pack on) lists the type's levels without Alpha's rows and approving Alpha's row id answers 404 with the unknown-id body; NC1: Bravo reads its own row (200)
    public async Task PEN14_AC5_GivenOtherOrganization_WhenListingOrApprovingAlphaRow_ThenNoneAnd404()
    {
        var (a, _) = await SetupAsync("sl-ac5a");
        var bravo = await R2Pack.OrgAsync(fx, "sl-ac5b");
        Now = Utc(2027, 3, 20);
        var raise = await SaveOkAsync(a.AdminA, R2Pack.CorrectiveAction, "part11", "2027-04-01");
        Now = Utc(2027, 5, 10);
        var lower = await SaveOkAsync(a.AdminA, R2Pack.CorrectiveAction, "simple", "2027-05-15");
        var own = await SaveOkAsync(bravo.AdminA, R2Pack.CorrectiveAction, "part11", "2027-06-01");

        var list = await LevelsAsync(bravo.AdminA, R2Pack.CorrectiveAction);
        Assert.DoesNotContain(list, r => R9Calc.G(r, "id") == raise || R9Calc.G(r, "id") == lower);
        Assert.Contains(list, r => R9Calc.G(r, "id") == own); // NC1: Bravo's own row is listed
        var unknown = await Inv.NotFoundBodyAsync(await R2Pack.ApproveLevelAsync(bravo.AdminB, R2Pack.CorrectiveAction, Guid.CreateVersion7()), "approve an unknown id");
        Assert.Contains(R2Pack.Problem404, unknown, StringComparison.Ordinal);
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await R2Pack.ApproveLevelAsync(bravo.AdminB, R2Pack.CorrectiveAction, lower), "Bravo approves Alpha's row"));
        Assert.True((await LevelsAsync(a.AdminA, R2Pack.CorrectiveAction)).Single(r => R9Calc.G(r, "id") == lower)["approvedAt"] is null, "Alpha's proposal is untouched");
    }

    [Fact] // PEN-14-AC5 (pack off): an organization without test_pack reads the type's levels: 404 with the body of an unknown type code
    public async Task PEN14_AC5_GivenPackOff_WhenListingLevels_Then404UnknownTypeBody()
    {
        var off = await R2Pack.OrgAsync(fx, "sl-ac5off", packOn: false);
        var unknown = await Inv.NotFoundBodyAsync(await off.AdminA.GetAsync(R2Pack.LevelsPath("test_pack_no_such_type")), "unknown type");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await off.AdminA.GetAsync(R2Pack.LevelsPath(R2Pack.CorrectiveAction)), "pack off"));
    }

    // ============================================================================ AC6: double save, audit in the same transaction

    [Fact] // PEN-14-AC6: two administrators save part11 for 2027-06-01 at the same moment: one succeeds, the other is 409 signature_level_exists; one set audit row and one level row for that date
    public async Task PEN14_AC6_GivenTwoAdministrators_WhenSavingSameDateConcurrently_ThenOne409()
    {
        var (x, _) = await SetupAsync("sl-ac6");
        Now = Utc(2027, 3, 20);
        var results = await Task.WhenAll(
            R2Pack.SaveLevelAsync(x.AdminA, R2Pack.CorrectiveAction, "part11", "2027-06-01"),
            R2Pack.SaveLevelAsync(x.AdminB, R2Pack.CorrectiveAction, "part11", "2027-06-01"));
        Assert.Equal(1, results.Count(r => r.IsSuccessStatusCode));
        var loser = results.Single(r => !r.IsSuccessStatusCode);
        await R9Calc.RefusedAsync(loser, 409, "signature_level_exists", null, "second save");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_type_signature_level WHERE effective_from = DATE '2027-06-01'"));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, R2Pack.LevelSet));
    }

    [Fact] // PEN-14-AC6: with records.signaturelevel.set refused by the audit store, the save fails and no level row for that date is stored
    public async Task PEN14_AC6_GivenAuditWriteFails_WhenSaved_ThenNoLevelRow()
    {
        var (x, _) = await SetupAsync("sl-ac6f");
        Now = Utc(2027, 3, 20);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, R2Pack.LevelSet, () => R2Pack.SaveLevelAsync(x.AdminA, R2Pack.CorrectiveAction, "part11", "2027-06-01"));
        Assert.False(res.IsSuccessStatusCode, $"save with the audit refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_type_signature_level WHERE effective_from = DATE '2027-06-01'"));
    }

    // ============================================================================ resolver by effective date (pure logic through the API)

    public static TheoryData<int, int, int, string> ResolverCases() => new()
    {
        { 2027, 3, 31, "simple" },  // before the raise: the pack default (switch-on row, simple)
        { 2027, 4, 1, "part11" },   // the raise is in force from its date
        { 2027, 5, 14, "part11" },  // the approved lowering is not yet in force
        { 2027, 5, 15, "simple" },  // the approved lowering is in force from its date
    };

    [Theory] // PEN-14 design (resolver): latest approved row with effective_from on or before the signing date; rows: switch-on simple, part11 from 04-01, approved simple from 05-15
    [MemberData(nameof(ResolverCases))]
    public async Task PEN14_Resolver_GivenEffectiveDatedRows_WhenSignedOnDate_ThenLevelInForce(int y, int m, int d, string expected)
    {
        var (x, clerk) = await SetupAsync($"sl-res-{m}{d}");
        Now = Utc(2027, 3, 20);
        var rec = await RecordAsync(clerk.Client, x, $"CA-R{m}{d}");
        await SaveOkAsync(x.AdminA, R2Pack.CorrectiveAction, "part11", "2027-04-01");
        Now = Utc(2027, 3, 21);
        var lower = await SaveOkAsync(x.AdminA, R2Pack.CorrectiveAction, "simple", "2027-05-15");
        await R9Calc.OkAsync(await R2Pack.ApproveLevelAsync(x.AdminB, R2Pack.CorrectiveAction, lower), "B approves the lowering");

        Now = Utc(y, m, d);
        var res = await R2Pack.SignAsync(clerk.Client, rec, "approved", fx.Password, R2Pack.Code(clerk));
        await R9Calc.OkAsync(res, $"sign on {y}-{m}-{d}");
        Assert.Equal(expected, (await SignatureRowsAsync(x.Org, rec)).Single().Split('|')[0]);
    }
}
