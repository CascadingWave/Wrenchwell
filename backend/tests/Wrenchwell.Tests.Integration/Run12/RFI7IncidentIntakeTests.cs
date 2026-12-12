using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster I item 7 (QA29, red first; head 0f57d467): work\fixitems_r6b.txt item 7 (LOW Confirmed), the request-to-incident
/// conversion. QA contract (the link_exists half, PackWhenFollowUps.ProgramReviewLinkAsync, is a race only and is pinned by the structural twin
/// Run12RoundRFITests.I7c):
/// I7a. IncidentIntake cuts what_happened with what[..max] (2000 UTF-16 units). A request description of 1999 letters plus one emoji (2000
///      characters to PostgreSQL, 2001 UTF-16 units) converts (201): what_happened is the 1999 letters (the cut backs off the high surrogate, no
///      lone surrogate stored) and the shortening is recorded: an audit row of the conversion or of the incident create names "shortened"
///      (assumption A-I7a: the marker's name; the Developer may name the exact key) (red: today the lone surrogate reaches the jsonb write).
/// I7b. Sibling path: 1998 letters plus one emoji (exactly 2000 UTF-16 units) is NOT cut - the full text, no "shortened" anywhere (guard).
/// I7c. EnsurePersonAsync(null) writes the refusal row with a null site: a non-person actor converting the request is refused 403
///      regulated_action_person_only with exactly one records.regulatedaction.refused row whose site_id is the REQUEST's site (red); the person
///      gate still comes before the permission check (a rule actor holding no grant gets the person-only refusal, never the 403 rights one) (guard).
/// I7d. Cross-organization: Bravo's administrator converting Alpha's request gets the unknown-id 404 body (guard); a non-person actor of Bravo
///      naming Alpha's request writes no row in Alpha and leaves the request unchanged (guard).
/// Set-up (DISCLOSED): the long descriptions are written by set-up SQL (superuser, triggers off for that session only): the API caps a request
/// description at 2000 UTF-16 units, the database at 2000 characters, so only a stored row (import, older client) reaches the cut. Synthetic text.
/// </summary>
public sealed class RFI7IncidentIntakeTests(TestDatabase fx)
{
    private const string Emoji = "\U0001F600";

    private async Task<(R6Inv.ReqW R, Guid Req)> RequestAsync(string key, string? stored = null)
    {
        var r = await R6Inv.RequestWorldAsync(fx, key);
        Now = R12R6.Chi(2027, 5, 13, 9);
        var req = await R6Inv.RequestAsync(r);
        if (stored is not null)
        {
            var n = await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_request SET description = @d WHERE id = @id", ("d", stored), ("id", req));
            Assert.True(n == 1, "set-up: the stored description");
        }

        Now = R12R6.Chi(2027, 5, 13, 10);
        return (r, req);
    }

    private Task<long> ShortenedRowsAsync(Guid org, Guid req, Guid inc) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE entity_id IN (@q, @i) AND coalesce(new_value::text, '') ILIKE '%shortened%'", ("q", req), ("i", inc));

    private async Task<string?> WhatHappenedAsync(Guid org, Guid inc) =>
        await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(fields->>'what_happened', '') FROM app.pack_record WHERE id = @i", ("i", inc)));

    // ================================================================================= I7a (red)

    [Fact] // I7a (red): 1999 letters + an emoji: the conversion answers 201, what_happened is the 1999 letters (no lone surrogate) and the shortening is recorded in the audit
    public async Task I7_GivenDescriptionCutInsideSurrogatePair_WhenConverted_ThenCutBacksOffAndMarked()
    {
        var text = new string('a', 1999) + Emoji;
        var (r, req) = await RequestAsync("rfi7a", text);
        var res = await R6Inv.ConvertAsync(r.Dana.Client, req);
        var made = await R12Rec.CreatedAsync(res, "I7a: DanaR converts the long request");
        var inc = R6Inv.IncidentIdOf(made);
        var what = await WhatHappenedAsync(r.Org, inc);
        Assert.Equal(new string('a', 1999), what);
        Assert.True(await ShortenedRowsAsync(r.Org, req, inc) >= 1, "I7a: the conversion records that the text was shortened (an audit row naming 'shortened')");
        Assert.Equal(text, await fx.AsAppAsync(r.Org, c => Sql.ScalarAsync<string>(c, "SELECT description FROM app.work_request WHERE id = @q", ("q", req)))); // the request keeps the full text
    }

    // ================================================================================= I7b sibling (guard)

    [Fact] // I7b (guard): 1998 letters + an emoji (2000 UTF-16 units, at the cap) is not cut: the full text, nothing marked shortened
    public async Task I7_Sibling_GivenDescriptionAtCap_WhenConverted_ThenFullTextNoMarker()
    {
        var text = new string('b', 1998) + Emoji;
        var (r, req) = await RequestAsync("rfi7b", text);
        var inc = R6Inv.IncidentIdOf(await R12Rec.CreatedAsync(await R6Inv.ConvertAsync(r.Dana.Client, req), "DanaR converts the request at the cap"));
        Assert.Equal(text, await WhatHappenedAsync(r.Org, inc));
        Assert.Equal(0L, await ShortenedRowsAsync(r.Org, req, inc));
    }

    // ================================================================================= I7c refusal row site (red + guard)

    [Fact] // I7c (red): a rule actor converting the request -> 403 person only with exactly one refusal row, whose site_id is the request's site (Plant 1); the request is unchanged
    public async Task I7_GivenNonPerson_WhenConverting_ThenOneRefusalRowAtRequestSite()
    {
        var (r, req) = await RequestAsync("rfi7c");
        var seq = await R12R6.SeqAsync(fx, r.Org);
        var ex = await R12Rec.InvokeAsync(r.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "RequestConversion", "ConvertToIncidentAsync", R6Inv.ConvertBody(), [req]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"I7c: the person gate first: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, r.Org, seq, "rule", "a rule converts the request");
        var sites = await fx.AsAppAsync(r.Org, c => Sql.RowsAsync(c, "SELECT coalesce(site_id::text, '') FROM audit.audit_event WHERE seq > @s AND action = @a",
            ("s", seq), ("a", R12Rec.RegulatedRefused)));
        Assert.Equal([r.Plant1.ToString()], sites);
        Assert.NotEqual(R6Inv.ConvertedToIncidentStatus, await fx.AsAppAsync(r.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_request WHERE id = @q", ("q", req))));
    }

    [Fact] // I7c (guard): an AI actor (no grant at all) gets the person-only 403, not the rights 403 (person gate ahead of permissions), exactly one refusal row
    public async Task I7_Sibling_GivenAiActorWithoutGrants_WhenConverting_ThenPersonOnlyFirst()
    {
        var (r, req) = await RequestAsync("rfi7g");
        var seq = await R12R6.SeqAsync(fx, r.Org);
        var ex = await R12Rec.InvokeAsync(r.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "RequestConversion", "ConvertToIncidentAsync", R6Inv.ConvertBody(), [req]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"the person gate ahead of the rights check: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, r.Org, seq, "ai", "an AI actor converts the request");
    }

    // ================================================================================= I7d cross-organization (guard)

    [Fact] // I7d cross-org: Bravo's administrator converting Alpha's request -> the unknown-id 404 body; a Bravo rule actor naming it writes no row in Alpha and the request is unchanged
    public async Task I7_CrossOrg_GivenBravo_WhenConvertingAlphaRequest_Then404AndNoAlphaRow()
    {
        var (r, req) = await RequestAsync("rfi7x");
        var bravo = await R12R6.BravoAsync(fx, "rfi7x");
        Assert.Equal(await R12Rec.NotFoundAsync(await R6Inv.ConvertAsync(bravo.AdminA, Guid.CreateVersion7()), "Bravo converts a random id"),
            await R12Rec.NotFoundAsync(await R6Inv.ConvertAsync(bravo.AdminA, req), "Bravo converts Alpha's request"));
        var seq = await R12R6.SeqAsync(fx, r.Org);
        await R12Rec.InvokeAsync(bravo.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "RequestConversion", "ConvertToIncidentAsync", R6Inv.ConvertBody(), [req]);
        Assert.Empty(await R12R6.AuditSinceAsync(fx, r.Org, seq));
        Assert.NotEqual(R6Inv.ConvertedToIncidentStatus, await fx.AsAppAsync(r.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_request WHERE id = @q", ("q", req))));
    }
}
