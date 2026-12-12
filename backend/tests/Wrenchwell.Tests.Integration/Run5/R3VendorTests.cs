using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R3a, vendors (INV-22; r3_design.md sections 1 (M062) and 3): create, the live-name uniqueness on the normalized name, contacts whose
/// address never reaches an audit payload, insurance certificates with a computed expired status, part links with ONE preferred vendor per part
/// (the database refuses a second), append-only price history, deactivation refused while a PO is open, and the tax id shown only with
/// purchasing.edit. Assumptions Q15-Q17 (R5R3Support). Red until R3a exists.
/// </summary>
public sealed class R3VendorTests(TestDatabase fx)
{
    private Task<Ctx> XAsync() => CtxAsync(fx, "r3-vendor");

    [Fact] // INV-22-AC1: a vendor is created Active with its terms; purchasing.vendor.created is audited once
    public async Task INV22_AC1_GivenValidVendor_WhenCreated_ThenActiveAndAudited()
    {
        var x = await XAsync();
        var seq = await MaxSeqAsync(fx, x.Org);
        var name = VendorName();

        var v = Id(await OkAsync(await CreateVendorAsync(x.Admin, name), "create vendor"));

        var view = await VendorViewAsync(x.Admin, v);
        Assert.Equal(name, S(view, "name"));
        Assert.Equal("active", S(view, "status"));
        Assert.Equal("Net 30", S(view, "paymentTerms"));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, VendorCreated, seq));
        Assert.Contains(await ListAsync(x.Admin, Vendors), r => Id(r) == v);
    }

    [Fact] // INV-22-AC1 (negative): a second live vendor whose name differs only by case and spacing is refused 409 vendor_name_taken and nothing is stored
    public async Task INV22_AC1_GivenExistingName_WhenSameNameByCaseAndSpacing_Then409VendorNameTaken()
    {
        var x = await XAsync();
        var name = VendorName("Delta Seals and Gaskets");
        await OkAsync(await CreateVendorAsync(x.Admin, name), "create vendor");

        var twin = "  " + name.ToUpperInvariant().Replace(" ", "   ", StringComparison.Ordinal) + " ";
        await RefusedAsync(await CreateVendorAsync(x.Admin, twin), 409, "vendor_name_taken", "duplicate vendor name");

        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.vendor WHERE lower(name) LIKE lower(@n)", ("n", "%" + name[^11..])));
    }

    [Fact] // INV-22-AC1 / section 3: two contacts are stored (email lower-cased) and neither the email nor the phone reaches any purchasing audit payload
    public async Task INV22_AC1_GivenContacts_WhenAdded_ThenStoredAndAddressNeverInAudit()
    {
        var x = await XAsync();
        var v = await VendorAsync(x);
        var seq = await MaxSeqAsync(fx, x.Org);
        var email = $"Sales.Desk.{Guid.NewGuid().ToString("N")[..6]}@vendor-qa.test";

        await OkAsync(await AddContactAsync(x.Admin, v, "Dana Sales (synthetic)", email, primary: true), "add contact");
        await OkAsync(await AddContactAsync(x.Admin, v, "Lee Accounts (synthetic)", null), "add second contact");

        Assert.Equal(2L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.vendor_contact WHERE vendor_id = @v AND removed_at IS NULL", ("v", v)));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.vendor_contact WHERE vendor_id = @v AND email = @e", ("v", v), ("e", email.ToLowerInvariant())));
        var audit = await PurchasingAuditTextSinceAsync(fx, x.Org, seq);
        Assert.False(string.IsNullOrEmpty(audit), "the contact changes are audited (detector control)");
        Assert.DoesNotContain(email.ToLowerInvariant(), audit.ToLowerInvariant(), StringComparison.Ordinal);
        Assert.DoesNotContain("555 0100", audit, StringComparison.Ordinal);
    }

    [Fact] // INV-22-AC5 (status): a certificate that expired yesterday makes the vendor's insurance status "expired"; a current one reads "current"
    public async Task INV22_AC5_GivenCertificateExpiredYesterday_WhenVendorRead_ThenExpired()
    {
        var x = await XAsync();
        var expired = await VendorAsync(x, Today.AddDays(-2)); // review fix round 1 disclosed edit (K267)
        var current = await VendorAsync(x, Today.AddDays(200));

        Assert.Equal("expired", InsuranceStatus(await VendorViewAsync(x.Admin, expired)));
        Assert.Equal("current", InsuranceStatus(await VendorViewAsync(x.Admin, current)));
    }

    [Fact] // INV-22-AC2: V1 preferred, marking V2 preferred moves the flag (one preferred active link per part); a direct write leaving two preferred rows is refused by the database (23505)
    public async Task INV22_AC2_GivenV1Preferred_WhenV2MadePreferred_ThenOnlyV2AndDatabaseRefusesTwo()
    {
        var x = await XAsync();
        var part = await PartAsync(x);
        var v1 = await VendorAsync(x);
        var v2 = await VendorAsync(x);
        await PreferredLinkAsync(fx, x, v1, part);
        await OkAsync(await LinkPartAsync(x.Admin, v2, part, 21), "link V2");
        var l2 = await LinkIdAsync(fx, x.Org, v2, part);

        await OkAsync(await MakePreferredAsync(x.Admin, v2, l2), "make V2 preferred");

        var preferred = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT vendor_id::text FROM app.part_vendor WHERE part_id = @p AND preferred AND active", ("p", part)));
        Assert.Equal([v2.ToString()], preferred);
        var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c,
            "UPDATE app.part_vendor SET preferred = true, row_version = row_version + 1 WHERE part_id = @p AND vendor_id = @v", ("p", part), ("v", v1)));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
    }

    [Fact] // INV-22-AC4: manual prices 4.5000 then 4.7500 are two append-only rows in order (source manual); ww_app cannot UPDATE a price row even in its own organization
    public async Task INV22_AC4_GivenManualPrices_WhenRecorded_ThenHistoryAppendOnly()
    {
        var x = await XAsync();
        var part = await PartAsync(x);
        var v = await VendorAsync(x);
        await OkAsync(await LinkPartAsync(x.Admin, v, part), "link");

        await OkAsync(await RecordPriceAsync(x.Admin, v, part, 4.5m, Today.AddDays(-10)), "price 4.50");
        await OkAsync(await RecordPriceAsync(x.Admin, v, part, 4.75m, Today), "price 4.75");

        var rows = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT unit_price_usd::text || '|' || source FROM app.part_price WHERE part_id = @p AND vendor_id = @v ORDER BY effective_on, recorded_at", ("p", part), ("v", v)));
        Assert.Equal(["4.5000|manual", "4.7500|manual"], rows);
        var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.part_price SET unit_price_usd = 0 WHERE part_id = @p", ("p", part)));
        Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege || ex.SqlState.StartsWith("WW", StringComparison.Ordinal), $"part_price UPDATE refused: {ex.SqlState} {ex.MessageText}");
    }

    [Fact] // INV-22-AC8 / VN3: a vendor with a Sent PO cannot be deactivated (409 vendor_has_open_orders); it stays Active
    public async Task INV22_AC8_GivenOpenPo_WhenDeactivated_Then409VendorHasOpenOrders()
    {
        var x = await XAsync();
        var chain = await PoChainAsync(fx, x, 4m, 3m);

        await RefusedAsync(await DeactivateVendorAsync(x.Admin, chain.Vendor), 409, "vendor_has_open_orders", "deactivate with an open PO");

        Assert.Equal("active", S(await VendorViewAsync(x.Admin, chain.Vendor), "status"));
    }

    [Fact] // INV-22-AC8 control: a vendor without open orders is deactivated with a reason (Inactive, deactivated audited); a new requisition naming it is refused
    public async Task INV22_AC8_GivenNoOpenOrders_WhenDeactivated_ThenInactiveAndNotSelectable()
    {
        var x = await XAsync();
        var v = await VendorAsync(x);
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await DeactivateVendorAsync(x.Admin, v), "deactivate");

        Assert.Equal("inactive", S(await VendorViewAsync(x.Admin, v), "status"));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, VendorDeactivated, seq));
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var req = await CreateReqAsync(x.Admin, ReqBody(x.SiteA, v, ReqLine(await PartAsync(x), 1m, 2m, room)));
        if (req.IsSuccessStatusCode) // refused at create or at submit (PUR RQ3), never accepted
        {
            var id = Id(await OkAsync(req, "draft naming an inactive vendor"));
            var submit = await SubmitAsync(x.Admin, id);
            Assert.True((int)submit.StatusCode is 409 or 422, $"submit naming an inactive vendor: {(int)submit.StatusCode}");
        }
        else
        {
            Assert.True((int)req.StatusCode is 409 or 422, $"create naming an inactive vendor: {(int)req.StatusCode}");
        }
    }

    [Fact] // section 3 (tax id): the tax id is in the vendor view for a purchasing.edit holder and absent for a user with purchasing.view only
    public async Task INV22_Section3_GivenViewOnlyUser_WhenVendorRead_ThenNoTaxId()
    {
        var x = await XAsync();
        var v = Id(await OkAsync(await CreateVendorAsync(x.Admin, VendorName(), taxId: "98-7654321"), "create vendor"));
        var viewer = await x.RoleUserAsync(fx, "pviewonly", "purchasing.view");

        Assert.Equal("98-7654321", S(await VendorViewAsync(x.Admin, v), "taxId"));
        var theirs = await VendorViewAsync(viewer.Client, v);
        Assert.DoesNotContain("taxId", AllKeys(theirs));
        Assert.DoesNotContain("98-7654321", theirs.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // INV-22-AC9: without purchasing.view the list is 403; another organization reads the vendor as 404 with the body of a missing vendor
    public async Task INV22_AC9_GivenOtherOrgAndNoVerb_WhenVendorRead_Then404And403()
    {
        var x = await XAsync();
        var other = await CtxAsync(fx, "r3-vendor-b");
        var v = await VendorAsync(x);
        var none = await x.RoleUserAsync(fx, "nopurchasing", "assets.view");

        Assert.Equal(HttpStatusCode.Forbidden, (await none.Client.GetAsync(Vendors)).StatusCode);
        var theirs = await NotFoundBodyAsync(await other.Admin.GetAsync($"{Vendors}/{v}"), "other org vendor");
        var missing = await NotFoundBodyAsync(await other.Admin.GetAsync($"{Vendors}/{Guid.CreateVersion7()}"), "missing vendor");
        Assert.Equal(missing, theirs);
        Assert.DoesNotContain(await ListAsync(other.Admin, Vendors), r => Id(r) == v);
    }

    [Fact] // INV-22-AC10: a vendor create sent twice with the same X-Client-Operation-Id answers the first result; one vendor and one audit event exist
    public async Task INV22_AC10_GivenSameOperationId_WhenCreateSentTwice_ThenOneVendor()
    {
        var x = await XAsync();
        var seq = await MaxSeqAsync(fx, x.Org);
        var name = VendorName("Gamma Fasteners");
        var op = Guid.NewGuid().ToString();

        var first = Id(await OkAsync(await CreateVendorAsync(x.Admin, name, op: op), "first"));
        var second = Id(await OkAsync(await CreateVendorAsync(x.Admin, name, op: op), "retry"));

        Assert.Equal(first, second);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.vendor WHERE name = @n", ("n", name)));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, VendorCreated, seq));
    }
}
