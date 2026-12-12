using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R2a, the catalogue context (r2_design.md section 7): alternates (INV-02: add, self, pair exists, approve by another person, remove),
/// suitability (INV-03: set, clear, the refusal it drives), attachments (INV-04: an SDS upload supersedes the current one; content served with
/// inventory.view, 403 without it, 404 for another organization). Assumption Q12 (R5R2Support). The pair rule is the contract's (one live row per
/// UNORDERED pair, so B-for-A after A-for-B is alternate_pair_exists - the contract governs over INV-02-AC7's two one-way rows). Red until R2a.
/// </summary>
public sealed class R2CatalogueTests(TestDatabase fx)
{
    private Task<Wo> WAsync() => WoAsync(fx, "catalogue");

    private static JsonObject[] Alternates(JsonObject partView) => Items(partView["alternates"]);

    // ============================================================================ alternates (INV-02)

    [Fact] // INV-02-AC1 / section 7: A adds B as a one-way alternate (alternate.added, no quantity or cost in the payload); the adder's own approval is 403 "Another person must approve"; the second administrator approves (alternate.approved); the part view lists B approved with the approver's name
    public async Task INV02_AC1_GivenTwoParts_WhenAlternateAddedAndApprovedByOther_ThenListedApproved()
    {
        var w = await WAsync();
        var a = await PartAsync(w.I);
        var b = await PartAsync(w.I);
        var seq = await MaxSeqAsync(fx, w.Org);

        await OkAsync(await AddAlternateAsync(w.Admin, a, b), "add alternate");
        var alt = await AlternateIdAsync(fx, w.Org, a, b);
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, AlternateAdded, seq));
        Assert.DoesNotMatch("(?i)cost|quantity", await AuditTextSinceAsync(fx, w.Org, AlternateAdded, seq));
        var listed = Assert.Single(Alternates(await PartContextAsync(w.Admin, a)), r => S(r, "partId") == b.ToString());
        Assert.False((bool?)listed["approved"] ?? true);

        await StatusAsync(await ApproveAlternateAsync(w.Admin, a, alt), HttpStatusCode.Forbidden, "the adder approves");
        await OkAsync(await ApproveAlternateAsync(w.I.Admin2, a, alt), "another person approves");

        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, AlternateApproved, seq));
        var approved = Assert.Single(Alternates(await PartContextAsync(w.Admin, a)), r => S(r, "partId") == b.ToString());
        Assert.True((bool?)approved["approved"]);
        Assert.False(string.IsNullOrWhiteSpace(S(approved, "approvedByName")));
        Assert.Equal("one_way", S(approved, "direction"));
    }

    [Fact] // INV-02-AC7 / section 7: a part as its own alternate is 422 alternate_self; the same pair again, and the reverse pair, are 422 alternate_pair_exists; one live row remains
    public async Task INV02_AC7_GivenExistingPair_WhenSelfOrDuplicateAdded_Then422()
    {
        var w = await WAsync();
        var a = await PartAsync(w.I);
        var b = await PartAsync(w.I);
        await OkAsync(await AddAlternateAsync(w.Admin, a, b), "add alternate");

        await RefusedAsync(await AddAlternateAsync(w.Admin, a, a), 422, "alternate_self", "own alternate");
        await RefusedAsync(await AddAlternateAsync(w.Admin, a, b), 422, "alternate_pair_exists", "same pair");
        await RefusedAsync(await AddAlternateAsync(w.Admin, b, a, "both"), 422, "alternate_pair_exists", "reverse pair");

        Assert.Equal(1L, await fx.CountAsync(w.Org, """
            SELECT count(*) FROM app.part_alternate WHERE removed_at IS NULL AND (part_id IN (@a, @b) OR alternate_part_id IN (@a, @b))
            """, ("a", a), ("b", b)));
    }

    [Fact] // INV-02-AC9: removing an approved pair takes it off the part view (alternate.removed audited); the row is kept with removed_at (no delete); the pair can be added again afterwards
    public async Task INV02_AC9_GivenApprovedPair_WhenRemoved_ThenUnlistedRowKept()
    {
        var w = await WAsync();
        var a = await PartAsync(w.I);
        var b = await PartAsync(w.I);
        var alt = await ApprovedAlternateAsync(fx, w.I, a, b);
        var seq = await MaxSeqAsync(fx, w.Org);

        await OkAsync(await RemoveAlternateAsync(w.Admin, a, alt), "remove");

        Assert.DoesNotContain(Alternates(await PartContextAsync(w.Admin, a)), r => S(r, "partId") == b.ToString());
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, AlternateRemoved, seq));
        Assert.Equal("true", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT (removed_at IS NOT NULL AND removed_by IS NOT NULL)::text FROM app.part_alternate WHERE id = @i", ("i", alt))));
        await OkAsync(await AddAlternateAsync(w.Admin, a, b), "add again after removal");
    }

    [Fact] // INV-02-AC10: the auditor cannot add (403); organization B adding to A's part, or approving A's pair, answers 404 with the body of a missing record
    public async Task INV02_AC10_GivenAuditorOrOtherOrg_WhenAltering_ThenRefused()
    {
        var w = await WAsync();
        var a = await PartAsync(w.I);
        var b = await PartAsync(w.I);
        await OkAsync(await AddAlternateAsync(w.Admin, a, b), "add");
        var alt = await AlternateIdAsync(fx, w.Org, a, b);
        var aud = await R3bQa.UserAsync(fx, w.X, "AUD", "r5cat");

        await StatusAsync(await AddAlternateAsync(aud.Client, b, a), HttpStatusCode.Forbidden, "auditor add");

        var y = await WoAsync(fx, "catalogue-other");
        var yPart = await PartAsync(y.I);
        var missing = Guid.CreateVersion7();
        Assert.Equal(await NotFoundBodyAsync(await AddAlternateAsync(y.Admin, missing, yPart), "missing part"), await NotFoundBodyAsync(await AddAlternateAsync(y.Admin, a, yPart), "A's part"));
        Assert.Equal(await NotFoundBodyAsync(await ApproveAlternateAsync(y.Admin, missing, missing), "missing pair"), await NotFoundBodyAsync(await ApproveAlternateAsync(y.Admin, a, alt), "A's pair"));
        Assert.Equal("false", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT approved::text FROM app.part_alternate WHERE id = @i", ("i", alt))));
    }

    // ============================================================================ suitability (INV-03)

    [Fact] // INV-03-AC1 / INV-03-AC8: suitable for motors and not suitable for pumps are saved (suitability.set twice); a pump order line is refused; clearing both rows (suitability.cleared, rows kept with removed_at) makes the part unrestricted and the pump line adds
    public async Task INV03_AC1_GivenSuitabilityRows_WhenSetAndCleared_ThenRefusalFollows()
    {
        var w = await WAsync();
        var (part, room, _) = await StockedAsync(fx, w.I, w.I.SiteA, 3m);
        var seq = await MaxSeqAsync(fx, w.Org);

        await OkAsync(await SetSuitabilityAsync(w.Admin, part, w.X.S.MotorClass, true), "motors suitable");
        await OkAsync(await SetSuitabilityAsync(w.Admin, part, w.X.S.PumpClass, false), "pumps not suitable");
        Assert.Equal(2L, await AuditSinceAsync(fx, w.Org, SuitabilitySet, seq));
        Assert.Equal(2L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.part_class_suitability WHERE part_id = @p AND removed_at IS NULL", ("p", part)));

        var wo = await OrderAsync(fx, w);
        await RefusedAsync(await AddLineAsync(w.Admin, wo, LineBody(part, 1m, room)), 422, "part_not_suitable_for_class", "pump line while restricted");

        foreach (var cls in new[] { w.X.S.MotorClass, w.X.S.PumpClass })
            await OkAsync(await ClearSuitabilityAsync(w.Admin, part, await SuitabilityIdAsync(fx, w.Org, part, cls)), "clear");

        Assert.Equal(2L, await AuditSinceAsync(fx, w.Org, SuitabilityCleared, seq));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.part_class_suitability WHERE part_id = @p AND removed_at IS NULL", ("p", part)));
        Assert.Equal(2L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.part_class_suitability WHERE part_id = @p", ("p", part))); // kept, not deleted
        await OkAsync(await AddLineAsync(w.Admin, wo, LineBody(part, 1m, room)), "pump line after clear");
    }

    [Fact] // INV-03-AC9: the auditor setting a row is 403; organization B setting a row on A's part answers 404 with the body of a missing record; nothing stored
    public async Task INV03_AC9_GivenAuditorOrOtherOrg_WhenSettingSuitability_ThenRefused()
    {
        var w = await WAsync();
        var part = await PartAsync(w.I);
        var aud = await R3bQa.UserAsync(fx, w.X, "AUD", "r5suit");

        await StatusAsync(await SetSuitabilityAsync(aud.Client, part, w.X.S.PumpClass, true), HttpStatusCode.Forbidden, "auditor");
        var y = await WoAsync(fx, "catalogue-other");
        Assert.Equal(await NotFoundBodyAsync(await SetSuitabilityAsync(y.Admin, Guid.CreateVersion7(), y.X.S.PumpClass, true), "missing part"),
            await NotFoundBodyAsync(await SetSuitabilityAsync(y.Admin, part, y.X.S.PumpClass, true), "A's part"));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.part_class_suitability WHERE part_id = @p", ("p", part)));
    }

    // ============================================================================ attachments (INV-04)

    [Fact] // INV-04-AC1 / INV-04-AC4: two SDS uploads: the first is superseded (superseded_at set, still listed as a row), the second is current and named by the part view's currentSds; attachment.added audited twice
    public async Task INV04_AC4_GivenCurrentSds_WhenNewerUploaded_ThenOldSupersededNewCurrent()
    {
        var w = await WAsync();
        var part = Id(await PartOkAsync(w.Admin, PartBody(w.I.Each, hazardous: true)));
        var seq = await MaxSeqAsync(fx, w.Org);

        var first = await SdsAsync(w.Admin, part, "sheet v1");
        var second = await SdsAsync(w.Admin, part, "sheet v2");

        Assert.Equal(2L, await AuditSinceAsync(fx, w.Org, AttachmentAdded, seq));
        Assert.Equal("true|false", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT (SELECT (superseded_at IS NOT NULL)::text FROM app.part_attachment WHERE id = @a) || '|' || (SELECT (superseded_at IS NOT NULL)::text FROM app.part_attachment WHERE id = @b)
            """, ("a", first), ("b", second))));
        var view = await PartContextAsync(w.Admin, part);
        Assert.True((bool?)view["hazardous"]);
        Assert.Equal(second.ToString(), S(view, "currentSdsId"));
    }

    [Fact] // INV-04-AC8 / section 7: a technician (inventory.view) downloads the current sheet (200, the uploaded bytes); a user without inventory.view gets 403; organization B gets 404 with the body of a missing attachment; unauthenticated 401
    public async Task INV04_AC8_GivenSds_WhenContentRequested_ThenServedWithViewOnly()
    {
        var w = await WAsync();
        var part = Id(await PartOkAsync(w.Admin, PartBody(w.I.Each, hazardous: true)));
        var att = await SdsAsync(w.Admin, part, "served sheet");
        var tec = await w.I.TechnicianAsync(fx);
        var noView = await w.I.RoleUserAsync(fx, "r2nosds", "assets.view");

        var ok = await AttachmentContentAsync(tec.Client, part, att);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(Pdf("served sheet"), await ok.Content.ReadAsByteArrayAsync());

        await StatusAsync(await AttachmentContentAsync(noView.Client, part, att), HttpStatusCode.Forbidden, "no inventory.view");
        var y = await WoAsync(fx, "catalogue-other");
        Assert.Equal(await NotFoundBodyAsync(await AttachmentContentAsync(y.Admin, Guid.CreateVersion7(), Guid.CreateVersion7()), "missing"),
            await NotFoundBodyAsync(await AttachmentContentAsync(y.Admin, part, att), "A's attachment"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await AttachmentContentAsync(new ApiClient(fx.Api), part, att)).StatusCode);
    }

    [Fact] // INV-04-AC6: an executable named sds.pdf is refused (4xx, content check) and no attachment row is created
    public async Task INV04_AC6_GivenExecutableAsPdf_WhenUploaded_ThenRefusedNoRow()
    {
        var w = await WAsync();
        var part = await PartAsync(w.I);
        var exe = new byte[64];
        exe[0] = (byte)'M';
        exe[1] = (byte)'Z';

        var res = await UploadAsync(w.Admin, part, "sds", exe);

        Assert.True((int)res.StatusCode is >= 400 and < 500, $"executable refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.part_attachment WHERE part_id = @p", ("p", part)));
    }
}
