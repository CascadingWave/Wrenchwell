using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R5aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R5a, the parts placeholder and other costs (WOM-21 AC1/AC3/AC4/AC5, WOM-22 AC1-AC5, WOM-16 AC2; WorkOrders spec 4.2, 7.5;
/// D15; contract F70). No stock logic: no availability number, no reservation; cost never shows 0 when unit cost is missing; one-off
/// parts are flagged for review and earlier descriptions are offered for reuse. Routes: <see cref="R5aQa"/> E9, E10.
/// Not covered here: WOM-21-AC2 (cancel calls the release seam) - the R5a contract creates the IWorkOrderParts seam interface only
/// (Run 5); WOM-22-AC1's event name workorders.partline.flagged_for_review is not in the contract's event list (contract governs:
/// the review flag is asserted on the row and in the workorders.partline.added audit text) - Gate 3 ruling.
/// </summary>
public sealed class PartPlaceholderTests(TestDatabase fx)
{
    private static readonly System.Text.RegularExpressions.Regex StockKey = new("(?i)\"(stock|onHand|available|availableQuantity|reserved|inStock|quantityOnHand)\"\\s*:\\s*[0-9]");

    [Fact] // WOM-21-AC1 / WOM-16-AC2 / D15: a technician adds a line (description, quantity); it saves with who and when; the list states stock is not tracked; no stock or availability number anywhere; added audited
    public async Task WOM21_AC1_GivenTechnician_WhenAddingPartLine_ThenSavedWithStockNoticeAndNoStockFigure()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-part-add");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "prt", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);

        var made = await CreatedOrOkAsync(await AddPartAsync(tec.Client, wo, PartBody("Mechanical seal 35 mm", 1m)), "add part");
        Assert.Equal("Mechanical seal 35 mm", (string?)made["description"]);
        Assert.Equal(1m, (decimal)made["quantity"]!);
        Assert.Equal("planned", (string?)made["state"]);
        Assert.False((bool)made["reviewFlag"]!);

        var list = await OkNodeAsync(await PartsAsync(tec.Client, wo), "GET part lines");
        var text = list!.ToJsonString();
        Assert.Single(Items(list));
        Assert.Contains(StockNotice, text, StringComparison.Ordinal);
        Assert.DoesNotMatch(StockKey, text);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, PartAdded, wo));
        var who = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT created_by::text FROM app.work_order_part_line WHERE work_order_id = @w", ("w", wo)));
        Assert.Equal(tec.Id.ToString(), who);
    }

    [Fact] // WOM-21-AC3 / F70: with a quantity and no unit cost the cost is not available - null in the API and the row, never 0; with a cost entered the line keeps it
    public async Task WOM21_AC3_GivenNoUnitCost_WhenRead_ThenCostNullNeverZero()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-part-cost");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "pco", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        await CreatedOrOkAsync(await AddPartAsync(tec.Client, wo, PartBody("V-belt B-80", 3m)), "no cost");
        await CreatedOrOkAsync(await AddPartAsync(x.Admin, wo, PartBody("Bearing 6205", 2m, unitCostUsd: 12.5m)), "with cost");

        var lines = Items(await OkNodeAsync(await PartsAsync(x.Admin, wo), "GET part lines"));
        var belt = lines.Single(l => (string?)l["description"] == "V-belt B-80");
        Assert.True(belt["unitCostUsd"] is null, "missing unit cost is null, never 0");
        Assert.DoesNotMatch("\"[a-zA-Z]*[cC]ost[a-zA-Z]*\"\\s*:\\s*0(\\.0+)?[,}]", belt.ToJsonString());
        Assert.Equal(12.5m, (decimal)lines.Single(l => (string?)l["description"] == "Bearing 6205")["unitCostUsd"]!);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_part_line WHERE work_order_id = @w AND unit_cost_usd IS NULL", ("w", wo)));
    }

    [Fact] // WOM-21-AC4 / WOM-22-AC4: the auditor is refused (403); org B gets 404 on the list and on a line; unauthenticated 401; free text over the cap 422; missing description 422; zero or negative quantity 422; nothing created
    public async Task WOM21_AC4_GivenNoPermissionOrBadInput_WhenAddingPart_ThenRefusedNothingCreated()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-part-neg");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "png", x.O.Org.SiteId);
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "aud");
        var wo = await InProgressAsync(fx, x, tec);
        var line = WoQa.Id(await CreatedOrOkAsync(await AddPartAsync(tec.Client, wo, PartBody("Gasket set", 1m)), "seed line"));

        await WoQa.RefusedAsync(await AddPartAsync(aud.Client, wo, PartBody("Auditor part")), HttpStatusCode.Forbidden, null, "auditor");
        var other = await WoQa.SetupAsync(fx, "r5a-part-neg-b");
        await WoQa.RefusedAsync(await PartsAsync(other.Admin, wo), HttpStatusCode.NotFound, null, "org B list");
        await WoQa.RefusedAsync(await PutPartAsync(other.Admin, wo, line, "used", 1m, 1), HttpStatusCode.NotFound, null, "org B line");
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync($"{Base}/{wo}/part-lines")).StatusCode);

        await WoQa.FieldErrorAsync(await AddPartAsync(tec.Client, wo, PartBody(new string('x', 5000), nonCatalogue: true)), "description", "over the cap");
        await WoQa.FieldErrorAsync(await AddPartAsync(tec.Client, wo, PartBody(null)), "description", "no description");
        await WoQa.FieldErrorAsync(await AddPartAsync(tec.Client, wo, PartBody("   ")), "description", "whitespace description");
        await WoQa.FieldErrorAsync(await AddPartAsync(tec.Client, wo, PartBody("Zero part", 0m)), "quantity", "zero quantity");
        await WoQa.FieldErrorAsync(await AddPartAsync(tec.Client, wo, PartBody("Negative part", -1m)), "quantity", "negative quantity");
        Assert.Equal(1L, await PartRowsAsync(fx, x.Org, wo));
    }

    [Fact] // WOM-21-AC5 / WOM-22-AC5: a retried save with the same client operation id stores exactly one line
    public async Task WOM21_AC5_GivenRetryWithSameOperationId_WhenAddingPart_ThenOneLine()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-part-retry");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "prr", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        var op = Op();
        var a = await CreatedOrOkAsync(await AddPartAsync(tec.Client, wo, PartBody("Hose clamp 25 mm", 4m, nonCatalogue: true), op), "add");
        var b = await CreatedOrOkAsync(await AddPartAsync(tec.Client, wo, PartBody("Hose clamp 25 mm", 4m, nonCatalogue: true), op), "retry");
        Assert.Equal(WoQa.Id(a), WoQa.Id(b));
        Assert.Equal(1L, await PartRowsAsync(fx, x.Org, wo));
    }

    [Fact] // WOM-22-AC1 / F70: a one-off (not in any catalogue) line is flagged needs review; the added audit carries the flag with actor and time
    public async Task WOM22_AC1_GivenOneOffPart_WhenAdded_ThenReviewFlagAndAudited()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-part-oneoff");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "one", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);

        var made = await CreatedOrOkAsync(await AddPartAsync(tec.Client, wo, PartBody("Hydraulic hose 3/8 x 24", 1m, nonCatalogue: true)), "one-off");
        Assert.True((bool)made["nonCatalogue"]!);
        Assert.True((bool)made["reviewFlag"]!);
        Assert.Equal("true|true", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT non_catalogue::text || '|' || review_flag::text FROM app.work_order_part_line WHERE id = @l", ("l", WoQa.Id(made)))));
        Assert.Matches("(?i)review", await AuditTextAsync(fx, x.Org, PartAdded, wo));
        var actor = await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @u AND entity_id = @l",
            ("a", PartAdded), ("u", tec.Id), ("l", WoQa.Id(made)));
        Assert.True(actor + await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_id = @u AND entity_id = @w",
            ("a", PartAdded), ("u", tec.Id), ("w", wo)) == 1, "one added event with the technician as actor");
    }

    [Fact] // WOM-22-AC2 (SME edge): an earlier one-off "Hydraulic hose 3/8 x 24" is offered for "hydraulic hose 3/8 x 24 " (case and trailing space); choosing it stores the same description
    public async Task WOM22_AC2_GivenEarlierOneOff_WhenTypingVariant_ThenOfferedForReuse()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-part-reuse");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "reu", x.O.Org.SiteId);
        var earlier = await InProgressAsync(fx, x, tec, title: "Earlier hose job");
        await CreatedOrOkAsync(await AddPartAsync(tec.Client, earlier, PartBody("Hydraulic hose 3/8 x 24", 1m, nonCatalogue: true)), "earlier one-off");
        var wo = await InProgressAsync(fx, x, tec, title: "Second hose job");

        var offered = await SuggestAsync(tec.Client, wo, "hydraulic hose 3/8 x 24 ");
        Assert.Contains("Hydraulic hose 3/8 x 24", offered);
        Assert.Single(offered, s => string.Equals(s.Trim(), "Hydraulic hose 3/8 x 24", StringComparison.OrdinalIgnoreCase)); // one spelling, not variants

        await CreatedOrOkAsync(await AddPartAsync(tec.Client, wo, PartBody(offered.First(s => s == "Hydraulic hose 3/8 x 24"), 2m, nonCatalogue: true)), "reuse");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(DISTINCT description) FROM app.work_order_part_line WHERE lower(trim(description)) = 'hydraulic hose 3/8 x 24'"));

        var other = await WoQa.SetupAsync(fx, "r5a-part-reuse-b"); // another organization never sees the suggestion
        var (otherWo, _) = await WoQa.OrderInAsync(fx, other, "approved");
        Assert.DoesNotContain("Hydraulic hose 3/8 x 24", await SuggestAsync(other.Admin, otherWo, "hydraulic hose"));
    }

    [Fact] // WOM-22-AC3: an unreviewed one-off on a safety-flagged order saves with the visible warning; the audit carries the flag; no hard stop
    public async Task WOM22_AC3_GivenSafetyFlaggedAsset_WhenOneOffAdded_ThenWarningNoHardStop()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-part-safety");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "psf", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec, [x.SafetyAsset]);

        var made = await CreatedOrOkAsync(await AddPartAsync(tec.Client, wo, PartBody("Relief valve spring", 1m, nonCatalogue: true)), "one-off on safety asset");
        Assert.Contains(SafetyPartWarning, made.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(SafetyPartWarning, (await OkNodeAsync(await PartsAsync(tec.Client, wo), "GET part lines"))!.ToJsonString(), StringComparison.Ordinal);
        Assert.Matches("(?i)safety", await AuditTextAsync(fx, x.Org, PartAdded, wo));
    }

    [Fact] // F70: PUT moves a line planned -> used with a quantity (updated audited); a stale row version is 412
    public async Task WOM21_GivenPartLine_WhenMarkedUsed_ThenUpdatedAndStaleRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-part-used");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "pus", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        var made = await CreatedOrOkAsync(await AddPartAsync(tec.Client, wo, PartBody("O-ring kit", 2m)), "add");
        var rv = WoQa.Rv(made);

        var used = await WoQa.OkAsync(await PutPartAsync(tec.Client, wo, WoQa.Id(made), "used", 1m, rv), "mark used");
        Assert.Equal("used", (string?)used["state"]);
        Assert.Equal(1m, (decimal)used["quantity"]!);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, PartUpdated, wo));
        Assert.Equal((HttpStatusCode)412, (await PutPartAsync(tec.Client, wo, WoQa.Id(made), "planned", 2m, rv)).StatusCode);
        await WoQa.FieldErrorAsync(await PutPartAsync(tec.Client, wo, WoQa.Id(made), "reserved", 1m, WoQa.Rv(used)), "state", "no reservation state");
    }

    [Fact] // F70 other costs: an entry with a category from the seeded list saves (othercost.added audited) and lists back; auditor 403; negative amount 422; org B 404
    public async Task WOM21_GivenOtherCost_WhenAdded_ThenListedAndGuarded()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-other-cost");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "oco", x.O.Org.SiteId);
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "aud");
        var wo = await InProgressAsync(fx, x, tec);
        var category = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id
            WHERE l.name_normalized = lower(@n) ORDER BY v.code LIMIT 1
            """, ("n", OtherCostCategory)));

        await CreatedOrOkAsync(await AddOtherCostAsync(x.Admin, wo, "Crane hire, half day", category, 450m), "other cost");
        var list = Items(await OkNodeAsync(await x.Admin.GetAsync($"{Base}/{wo}/other-costs"), "GET other costs"));
        Assert.Equal(450m, (decimal)Assert.Single(list)["amountUsd"]!);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, OtherCostAdded, wo));

        await WoQa.RefusedAsync(await AddOtherCostAsync(aud.Client, wo, "Auditor cost", category, 10m), HttpStatusCode.Forbidden, null, "auditor");
        await WoQa.FieldErrorAsync(await AddOtherCostAsync(x.Admin, wo, "Refund", category, -5m), "amountUsd", "negative amount");
        await WoQa.FieldErrorAsync(await AddOtherCostAsync(x.Admin, wo, null, category, 5m), "description", "no description");
        var other = await WoQa.SetupAsync(fx, "r5a-other-cost-b");
        await WoQa.RefusedAsync(await other.Admin.GetAsync($"{Base}/{wo}/other-costs"), HttpStatusCode.NotFound, null, "org B");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_other_cost WHERE work_order_id = @w", ("w", wo)));
    }

    [Fact] // WOM-16-AC3 / spec 8: the technician's part line responses carry no cost field (view_costs omission)
    public async Task WOM21_GivenTechnician_WhenReadingParts_ThenNoCostField()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-part-omit");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "pom", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec);
        await CreatedOrOkAsync(await AddPartAsync(x.Admin, wo, PartBody("Bearing 6205", 2m, unitCostUsd: 12.5m)), "with cost");
        var text = (await OkNodeAsync(await PartsAsync(tec.Client, wo), "GET part lines as technician"))!.ToJsonString();
        Assert.DoesNotMatch("(?i)\"[a-z]*cost[a-z]*\"\\s*:", text);
        Assert.DoesNotContain("12.5", text, StringComparison.Ordinal);
    }
}
