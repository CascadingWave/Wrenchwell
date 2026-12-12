using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R2Pack;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R-FIX2 (QA, red first): one test per R2 review fix item (R2-1 to R2-9) on the mutable-clock host (R9Clk K1, R2Pack P1 to P5).
/// Synthetic data. QA readings (stated):
/// Q1. R2-1 and R2-6 observe the zone and date the signing uses through the signature level: a part11 level in force from date D, a signing
///     with the password alone is refused 403 signature_credentials_required when the date used is D or later, accepted before D. R2-1 is
///     fix-agnostic only for the reader approach (ZoneAtAsync at now); a daily promotion step must be run by this test before the signing
///     (the Developer adds that call if that approach is chosen).
/// Q2. R2-2 "a service actor" is the non-person actor that reaches StockService.ReverseAsync: a Worker-style unit of work (system job actor,
///     client operation key set); the API cannot carry a machine actor to the reverse route (service accounts never hold inventory.adjust).
///     The reversal_verb column is CHECK-constrained to 'adjust' (M093), so the "missing verb" half is a person without inventory.adjust
///     through the API (already refused at the route gate: kept green as a control).
/// Q3. R2-6 zones: the organization's default_time_zone Australia/Sydney (AEST, UTC+10 after 2027-04-04) by set-up SQL and South
///     America/Chicago (CDT, UTC-5) on 2027-05-10: at 20:00Z the org business date is 05-11 and the site date 05-10. Both ids are in the
///     product's IANA to Windows map (America/Bogota and Australia/Brisbane are not: a C# zone read of either answers 500).
/// Q4. R2-8: 600 corrective actions at South (one through the API, 599 set-up SQL copies of it); GET /pack-records?page=3&amp;pageSize=200.
/// Q5. R2-9: the signature view of GET /pack-records/{id} carries signedVersionCurrent (true while the record version is the signed one).
/// </summary>
public sealed class RFix2RecordsTests(TestDatabase fx)
{
    private const string Part11Text = "A Part 11 style signature needs your password and an authenticator code.";

    private static Task<HttpResponseMessage> ChangeZoneAsync(ApiClient c, Guid site, string zone, string reason, string effectiveDate) => ZoneEditAsync(c, site, zone, reason, effectiveDate);

    private static async Task<HttpResponseMessage> ZoneEditAsync(ApiClient c, Guid site, string zone, string reason, string effectiveDate)
    {
        var view = await R9Calc.OkAsync(await c.GetAsync($"/api/v1/scheduling/sites/{site}/time-zone"), "GET site zone");
        return await c.PutAsync($"/api/v1/scheduling/sites/{site}/time-zone", new Dictionary<string, object?>
        {
            ["timeZone"] = zone, ["reason"] = reason, ["effectiveFrom"] = null, ["rowVersion"] = (int)view["rowVersion"]!, ["effectiveDate"] = effectiveDate, ["editKind"] = "changed",
        });
    }

    private static async Task<Guid> SaveLevelOkAsync(ApiClient c, string level, string from) =>
        R9Calc.Id(await R9Calc.OkAsync(await SaveLevelAsync(c, CorrectiveAction, level, from), $"save level {level} from {from}"));

    private Task<long> SignaturesAsync(Guid org, Guid record) => fx.CountAsync(org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", record));

    // ============================================================================ R2-1 (Medium, RS zone): a future-dated zone comes into force

    [Fact] // RFIX2 R2-1: South (Chicago) gets Asia/Tokyo from 2027-03-11 (recorded 03-10); part11 from 2027-03-12; on 2027-03-11 16:00Z (Chicago 03-11, Tokyo 03-12) a password-only signing is refused: the new zone is in force
    public async Task RFIX2_R2_1_GivenZoneChangedForTomorrow_WhenClockAdvancesOneDay_ThenNewZoneInForce()
    {
        var x = await OrgAsync(fx, "rf2-r21");
        var clerk = await ClerkAsync(fx, x, "signer", [x.South]);
        Now = R9Clk.Utc(2027, 3, 10, 16);
        var record = R9Calc.Id(await CorrectiveActionAsync(clerk.Client, x, "CA-2101"));
        await R9Calc.OkAsync(await ChangeZoneAsync(x.AdminA, x.South, "Asia/Tokyo", "Site record moved to the Tokyo office calendar (QA)", "2027-03-11"), "Tokyo from 2027-03-11");
        await SaveLevelOkAsync(x.AdminA, "part11", "2027-03-12");

        Now = R9Clk.Utc(2027, 3, 11, 16); // Chicago 2027-03-11 10:00, Tokyo 2027-03-12 01:00

        var res = await SignAsync(clerk.Client, record, "approved", fx.Password);
        await R9Calc.RefusedAsync(res, 403, "signature_credentials_required", Part11Text, "signing on Tokyo's 2027-03-12 (part11) with the password alone");
        Assert.Equal(0L, await SignaturesAsync(x.Org, record));
    }

    private static DateTimeOffset Now
    {
        get => R9Clk.Now;
        set => R9Clk.Now = value;
    }

    // ============================================================================ R2-2 (Medium, RS reversal): a person reverses a pack-typed posting

    [Fact] // RFIX2 R2-2: a typed add-to-appliance posting reversed by a non-person actor (system job unit of work): 403 person only, no ledger row; a person without inventory.adjust: 403 (route gate, control), no ledger row
    public async Task RFIX2_R2_2_GivenTypedPosting_WhenReversedByNonPersonOrWithoutVerb_Then403AndNoLedgerRow()
    {
        var s = await R2TransactionTypeTests.StockAsync(fx, "rf2-r22");
        Now = R9Clk.Utc(2027, 3, 15, 16);
        var tx = Inv.TxId(await R9Calc.OkAsync(await R2TransactionTypeTests.IssueAsync(s.Keeper, R2TransactionTypeTests.MoveBody(s, -4.2500m, AddToAppliance, s.Appliance)), "add to appliance"));
        var rows = await Inv.LedgerRowsAsync(fx, s.X.Org, s.Part);
        Now = R9Clk.Utc(2027, 3, 16, 16);

        Exception? refused = null;
        try
        {
            await R9Clk.JobServices.GetRequiredService<IUnitOfWork>().RunAsync(s.X.Org, async sp =>
            {
                sp.GetRequiredService<ActorContext>().ClientOperationKey = Guid.NewGuid().ToString();
                return await sp.GetRequiredService<StockService>().ReverseAsync(tx, new ReverseRequest(null, "Machine reversal of a pack posting (QA)"), CancellationToken.None);
            });
        }
        catch (Exception ex)
        {
            refused = ex;
        }

        Assert.True(refused is DomainException { Status: 403 }, $"a non-person reversal of a pack-typed posting is refused 403: {refused?.GetType().Name} {refused?.Message}");
        Assert.Equal(rows, await Inv.LedgerRowsAsync(fx, s.X.Org, s.Part));

        var role = await CustodyQa.CustomRoleAsync(s.X.AdminA, "Stock viewer", "inventory.view", "inventory.issue");
        var viewer = await R9Clk.RoleUserAsync(fx, s.X, role, "viewer", s.X.South);
        var res = await Inv.ReverseAsync(viewer.Client, tx, null, "Posted to the wrong appliance");
        await R9Calc.RefusedAsync(res, 403, null, null, "a person without the type's reversal verb (adjust)");
        Assert.Equal(rows, await Inv.LedgerRowsAsync(fx, s.X.Org, s.Part));
    }

    // ============================================================================ R2-3 (Medium, RS anchors): a relation pairs only with an asset event

    [Fact] // RFIX2 R2-3: a linked_record_event policy pairing pack_record.signed with the relation pack_record.asset is refused 422; control: asset.disposed with pack_record.asset is accepted
    public async Task RFIX2_R2_3_GivenRelationWithNonAssetEvent_WhenProposed_Then422()
    {
        var x = await OrgAsync(fx, "rf2-r23");
        var type = await TypeIdAsync(fx, x.Org, VehicleService);
        Now = R9Clk.Utc(2027, 2, 1);

        var res = await ProposeAsync(x.AdminA, ProposalBody(type, 10, "year", anchorKind: "linked_record_event", anchorEvent: "pack_record.signed", relation: "pack_record.asset"));
        await R9Calc.RefusedAsync(res, 422, null, null, "pack_record.signed through the relation pack_record.asset");

        await R9Calc.OkAsync(await ProposeAsync(x.AdminA, ProposalBody(type, 10, "year", anchorKind: "linked_record_event", anchorEvent: "asset.disposed", relation: "pack_record.asset")),
            "control: asset.disposed through pack_record.asset");
    }

    // ============================================================================ R2-4 (Medium): an anchored kind needs a pack type

    [Fact] // RFIX2 R2-4: an anchored (linked_record_event) policy proposed for the work_order record type (no pack code) is refused 422; control: the same anchor on the pack type test_pack_vehicle_service is accepted
    public async Task RFIX2_R2_4_GivenTypeWithoutPackCode_WhenAnchoredKindProposed_Then422()
    {
        var x = await OrgAsync(fx, "rf2-r24");
        var workOrder = await TypeIdAsync(fx, x.Org, "work_order");
        Now = R9Clk.Utc(2027, 2, 1);

        var res = await ProposeAsync(x.AdminA, ProposalBody(workOrder, 30, "year", anchorKind: "linked_record_event", anchorEvent: "asset.disposed", relation: "work_order.asset"));
        await R9Calc.RefusedAsync(res, 422, null, null, "an anchored kind on work_order (no pack code)");

        await R9Calc.OkAsync(await ProposeAsync(x.AdminA, ProposalBody(await TypeIdAsync(fx, x.Org, VehicleService), 10, "year", anchorKind: "linked_record_event",
            anchorEvent: "asset.disposed", relation: "pack_record.asset")), "control: the same anchor on a pack type");
    }

    // ============================================================================ R2-5 (Medium): a past changed value does not rewrite history

    [Fact] // RFIX2 R2-5: full_charge 25.00 from 2027-01-01; on 2027-03-01 a changed value 27.00 effective 2026-12-01 (before today, an existing row after it) is refused 422 pointing to the correction edit kind; nothing stored; control: a first-value backfill of refrigerant_type from 2026-06-01 is accepted
    public async Task RFIX2_R2_5_GivenLaterRowExists_WhenChangedValueBackdated_Then422PointingToCorrection()
    {
        var x = await OrgAsync(fx, "rf2-r25");
        var asset = await AssetAsync(fx, x, x.South, "Rooftop unit 3", "RTU-3");
        Now = R9Clk.Utc(2027, 1, 5);
        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, asset, FullCharge, "25.00", "2027-01-01", "changed"), "full_charge 25.00 from 2027-01-01");
        Now = R9Clk.Utc(2027, 3, 1, 16);
        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, asset, RefrigerantType, "R-410A", "2026-06-01", "changed"), "control: first value of refrigerant_type, backfilled");

        var res = await PostAttributeAsync(x.AdminA, asset, FullCharge, "27.00", "2026-12-01", "changed");
        var body = await R9Calc.RefusedAsync(res, 422, null, null, "a changed value dated before the existing 2027-01-01 row");
        Assert.Contains("correction", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.attribute_value_history WHERE subject_id = @s AND attribute_code = @c", ("s", asset), ("c", FullCharge)));
        Assert.Equal("25.00", await ValueAtAsync(x.AdminA, asset, FullCharge, "2027-02-01"));
    }

    // ============================================================================ R2-6 (Medium, conservative): the stricter level of the two dates

    [Fact] // RFIX2 R2-6: org Australia/Sydney (UTC+10 in May), South America/Chicago (UTC-5 in May); part11 saved effective 2027-05-11 (the org business date at 2027-05-10 20:00Z); a signing at that instant (site date 05-10) with the password alone is refused 403
    public async Task RFIX2_R2_6_GivenOrgAheadOfSite_WhenSignedInTheWindow_ThenPart11CredentialsRequired()
    {
        var x = await OrgAsync(fx, "rf2-r26");
        await fx.SuperExecWithoutTriggersAsync("UPDATE platform.organization SET default_time_zone = 'Australia/Sydney' WHERE id = @o", ("o", x.Org));
        var clerk = await ClerkAsync(fx, x, "signer", [x.South]);
        Now = R9Clk.Utc(2027, 5, 10, 16);
        var record = R9Calc.Id(await CorrectiveActionAsync(clerk.Client, x, "CA-2601"));

        Now = R9Clk.Utc(2027, 5, 10, 20); // Sydney 2027-05-11 06:00 AEST, Chicago 2027-05-10 15:00 CDT
        await SaveLevelOkAsync(x.AdminA, "part11", "2027-05-11");

        var res = await SignAsync(clerk.Client, record, "approved", fx.Password);
        await R9Calc.RefusedAsync(res, 403, "signature_credentials_required", Part11Text, "signing in the window (org 05-11 part11, site 05-10) with the password alone");
        Assert.Equal(0L, await SignaturesAsync(x.Org, record));
    }

    // ============================================================================ R2-7 (Low): the banner follows the policy in force

    [Fact] // RFIX2 R2-7: a 6-month override with an acknowledgment (proposed 02-01, approved 03-01: banner shown), then a 3-year override (proposed 03-02, approved 03-03): the banner is null
    public async Task RFIX2_R2_7_GivenAcknowledgedOverrideReplaced_WhenTypesRead_ThenBannerNull()
    {
        var x = await OrgAsync(fx, "rf2-r27");
        var type = await TypeIdAsync(fx, x.Org, CorrectiveAction);
        Now = R9Clk.Utc(2027, 2, 1);
        var shortOne = R9Calc.Id(await R9Calc.OkAsync(await ProposeAsync(x.AdminA, ProposalBody(type, 6, "month", "Records are also kept in the customer's archive system")), "6 months, acknowledged"));
        Now = R9Clk.Utc(2027, 3, 1);
        await R9Calc.OkAsync(await ApproveProposalAsync(x.AdminB, shortOne), "approve 6 months");
        async Task<string?> BannerAsync() => (string?)(await R9Calc.ListAsync(x.AdminA, RecordTypes)).Single(t => (string?)t["code"] == CorrectiveAction)["floorBanner"];
        Assert.StartsWith("Shorter than the source floor", await BannerAsync() ?? string.Empty, StringComparison.Ordinal); // control

        Now = R9Clk.Utc(2027, 3, 2);
        var longOne = R9Calc.Id(await R9Calc.OkAsync(await ProposeAsync(x.AdminA, ProposalBody(type, 3, "year")), "3 years"));
        Now = R9Clk.Utc(2027, 3, 3);
        await R9Calc.OkAsync(await ApproveProposalAsync(x.AdminB, longOne), "approve 3 years");
        Now = R9Clk.Utc(2027, 3, 4);

        var banner = await BannerAsync();
        Assert.True(banner is null, $"the acknowledged override is no longer the policy in force, so no banner: {banner}");
    }

    // ============================================================================ R2-8 (Low): paging in SQL

    [Fact] // RFIX2 R2-8 (performance): 600 corrective actions at South; GET /pack-records?type=...&page=3&pageSize=200 answers 200 rows, none of them on page 2
    public async Task RFIX2_R2_8_GivenSixHundredRecords_WhenPageThreeOfTwoHundred_ThenTwoHundredRows()
    {
        var x = await OrgAsync(fx, "rf2-r28");
        Now = R9Clk.Utc(2027, 2, 1);
        var first = R9Calc.Id(await CorrectiveActionAsync(x.AdminA, x, "CA-0000"));
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            var cols = await Sql.RowsAsync(owner, """
                SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'pack_record' AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
                """);
            var names = cols.Select(c => c.Trim('"')).ToList();
            var select = string.Join(", ", names.Select(n => n switch { "id" => "uuidv7()", "title" => "'CA-' || lpad(g::text, 4, '0')", _ => "p." + n }));
            await fx.SuperExecWithoutTriggersAsync(
                $"INSERT INTO app.pack_record ({string.Join(", ", names)}) SELECT {select} FROM app.pack_record p, generate_series(1, 599) g WHERE p.id = @r", ("r", first));
        }

        Assert.Equal(600L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.pack_record")); // control
        var path = $"{PackRecords}?type={CorrectiveAction}&pageSize=200";
        var page2 = await R9Calc.ListAsync(x.AdminA, path + "&page=2");
        var page3 = await R9Calc.ListAsync(x.AdminA, path + "&page=3");
        Assert.Equal(200, page2.Length);
        Assert.True(page3.Length == 200, $"page 3 of 200 over 600 records holds 200 rows: {page3.Length}");
        Assert.Empty(page3.Select(R9Calc.Id).Intersect(page2.Select(R9Calc.Id)));
    }

    // ============================================================================ R2-9 (Low): the signature says whether the signed version is current

    // Run 15 R1 (disclosed amendment, F1604/PD2; register entry by the Developer): the meaning becomes a list code ("approved"; free text is
    // refused by the REC-08 D4 fix) and PD2 Option A freezes a Run 9 type once signed at its current version (slot OR record-level, F1604), so
    // the edit is now refused 409 record_partially_signed with one records.regulatedaction.refused row and the signature stays current. Was: the
    // edit succeeded and signedVersionCurrent became false.
    [Fact] // RFIX2 R2-9 (amended Run 15 R1): a signature of record version 1 reads signedVersionCurrent true; an edit of the signed open record is refused 409 record_partially_signed and the signature stays current
    public async Task RFIX2_R2_9_GivenSignedRecord_WhenEdited_ThenRefusedAndSignedVersionCurrentStaysTrue()
    {
        var x = await OrgAsync(fx, "rf2-r29");
        var clerk = await ClerkAsync(fx, x, "signer", [x.South]);
        Now = R9Clk.Utc(2027, 3, 10, 16);
        var record = R9Calc.Id(await CorrectiveActionAsync(clerk.Client, x, "CA-2901"));
        await R9Calc.OkAsync(await SignAsync(clerk.Client, record, "approved", fx.Password), "sign version 1");
        var signed = Assert.Single(R1b.Items(await GetAsync(clerk.Client, record), "signatures"));
        Assert.True((bool?)signed["signedVersionCurrent"] == true, $"the signature of the current version says so: {signed.ToJsonString()}");

        var view = await GetAsync(clerk.Client, record);
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'records.regulatedaction.refused'");
        await R9Calc.RefusedAsync(await PatchAsync(clerk.Client, record, new Dictionary<string, object?> { ["cause"] = "Seal worn and cracked" }, RowVersion(view)),
            409, "record_partially_signed", null, "edit of the signed open record (Run 15 PD2 freeze)");
        Assert.Equal(before + 1, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'records.regulatedaction.refused'"));

        var after = Assert.Single(R1b.Items(await GetAsync(clerk.Client, record), "signatures"));
        Assert.Equal(1, (int)after["recordVersion"]!);
        Assert.True((bool?)after["signedVersionCurrent"] == true, $"the record did not change after signing: {after.ToJsonString()}");
        Assert.Equal("Seal worn", Field(await GetAsync(clerk.Client, record), "cause"));
    }
}
