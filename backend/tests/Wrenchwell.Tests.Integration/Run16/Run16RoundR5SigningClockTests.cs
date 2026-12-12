using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-39 (ruling RS-R5-4; spec R5 4.9; REC-02, DE4): slot signing (RecordSigning.cs:592) and addendum signing (:1818) take ONE
/// database-clock instant per signature (DbClock.NowAsync) and pass it to SignatureSnapshots.PackVersionAsync AND store it as SignedAt, so the
/// content version stored on the signature is the one in force at the same instant as signed_at, never the host IClock's. Per SA-R16-29 the
/// clock matters only for a site with NO pinned content version (PackContentPins: a pin wins), so the organization's switch row of the fixture
/// pack is unpinned by set-up SQL (content_version_id NULL; the RF_F / HealthcareG4 set-up pattern); a pinned control and a Bravo organization
/// pinned to version 1 prove the pin still wins. The DB clock is the real one (clock_timestamp()), so the content dates are written relative to
/// the database's site-local date (South, America/Chicago) and the HOST clock (R9Clk.Now) is pinned a day before or after it from the world's
/// creation on (sessions and TOTP steps stay consistent). Fixture: the Run 15 R4 addenda pack (R15d.AddendaFixture: __PACK___addsig, part11,
/// lock on signing at slot 1, addendum_signature required) under a fresh code per test (the shared test_pack is never given a new version),
/// version 1 effective 30 days before the DB date, version 2 effective on the DB date (AC1) or the day after it (AC2); world as R15c.WorldAsync
/// (Dana and Rosalie, regulated_records on, both attested, aging 365). Red first: AC1 and AC2 (today the host clock decides the version); AC3,
/// AC4 and the pinned control are pins.
/// </summary>
public sealed class Run16RoundR5SigningClockTests(TestDatabase fx)
{
    private sealed record Sw(R9Calc.Ctx X, R2Pack.Person Dana, R2Pack.Person Rosalie, R15d.Addenda Pack, Guid V1, Guid? V2, DateOnly DbSiteToday);

    private static readonly TimeZoneInfo Chicago = ChicagoZone();

    /// <summary>America/Chicago; on Windows with invariant globalization (no ICU) the IANA id does not resolve, so its Windows id (F1868).</summary>
    private static TimeZoneInfo ChicagoZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Central Standard Time");
        }
    }

    private static DateOnly SiteDate(DateTimeOffset t) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, Chicago).DateTime);

    /// <summary>Set-up only (F1868): every role grant and role permission of the organization starts no later than two days before the host instant.</summary>
    private Task BackdateGrantsAsync(Guid org, DateTimeOffset host) =>
        fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.role_assignment SET effective_from = least(effective_from, @t) WHERE org_id = @o;
            UPDATE app.role_permission SET effective_from = least(effective_from, @t) WHERE org_id = @o;
            """, ("t", host.AddDays(-2)), ("o", org));

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Text(string pack, string version, DateOnly effectiveFrom)
    {
        var root = (JsonNode.Parse(R12Pack.Fill(R15d.AddendaFixture, pack)) as JsonObject)!;
        root["content"]!["version"] = version;
        root["content"]!["effectiveFrom"] = Iso(effectiveFrom);
        root["content"]!["releasedOn"] = Iso(effectiveFrom);
        return root.ToJsonString();
    }

    private static async Task LoadAsync(string pack, string version, DateOnly effectiveFrom)
    {
        var dir = R12Pack.NewFolder("r16r5-clock");
        await File.WriteAllBytesAsync(Path.Combine(dir, pack + ".pack.json"), new UTF8Encoding(false).GetBytes(Text(pack, version, effectiveFrom)));
        var report = await R12Pack.Loader().LoadFolderAsync(dir);
        Assert.All(report.Files, f => Assert.True(f.Outcome == PackFileOutcome.Loaded, $"content version {version} of {pack} loads: " + R12Pack.Show(f)));
    }

    /// <summary>
    /// A fresh organization created with the host clock at the database instant + <paramref name="hostOffsetDays"/>; the fixture pack version 1
    /// (effective 30 days before the DB site date) switched on for the organization, then version 2 (when <paramref name="v2Offset"/> is given,
    /// effective on the DB site date + that many days); the switch unpinned unless <paramref name="keepPin"/>.
    /// </summary>
    private async Task<Sw> WorldAsync(string key, int hostOffsetDays, int? v2Offset, bool keepPin = false)
    {
        var dbNow = await R12Rec.DbNowAsync(fx);
        var today = SiteDate(dbNow);
        var host = dbNow.AddDays(hostOffsetDays);
        // F1868: the fixture creates people on the real clock, so their role grants start at the real instant; a host clock at or behind the
        // database instant would see none. The world's grants are back-dated two days before the host instant (set-up only), then the pack is
        // switched on as the R2 world does.
        var x = await R2Pack.OrgAsync(fx, key, packOn: false, at: host);
        await BackdateGrantsAsync(x.Org, host);
        var dana = await SignerAsync(fx, x, "Dana");
        var rosalie = await SignerAsync(fx, x, "Rosalie");
        await BackdateGrantsAsync(x.Org, host);
        await R2Pack.SwitchAsync(x.AdminA);
        await R15c.SetAgingAsync(fx, x.Org, 365);
        await R15.RrOnAsync(fx, x);
        var attestedOn = Iso(SiteDate(host).AddDays(-1));
        await R15b.AttestAsync(x.AdminB, dana.Id, attestedOn);
        await R15b.AttestAsync(x.AdminB, rosalie.Id, attestedOn);

        var pack = "qa16r5c" + Guid.NewGuid().ToString("N")[..8];
        await LoadAsync(pack, "1", today.AddDays(-30));
        var packId = await R12Pack.PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, packId, "on", null, "QA signing clock programme starts"), "fixture pack on (organization)");
        Guid? v2 = null;
        if (v2Offset is { } off)
        {
            await LoadAsync(pack, "2", today.AddDays(off));
            v2 = await R12Pack.ContentVersionIdAsync(fx, pack, "2");
        }

        if (!keepPin)
        {
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_switch SET content_version_id = NULL WHERE org_id = @o AND pack_id = @p AND effective_to IS NULL",
                ("o", x.Org), ("p", packId)); // set-up only (SA-R16-29: the clock decides only for an unpinned site)
        }

        return new Sw(x, dana, rosalie, new R15d.Addenda(pack, packId), await R12Pack.ContentVersionIdAsync(fx, pack, "1"), v2, today);
    }

    /// <summary>"content_version_id|signed_at (UTC, round trip)" of the record's own slot 1 signature.</summary>
    private Task<string> SlotSigAsync(Guid org, Guid rec) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(content_version_id::text, '') || '|' || to_char(signed_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US') FROM app.record_signature
            WHERE pack_record_id = @r AND subject_kind = 'pack_record' AND slot_no = 1
            """, ("r", rec)));

    /// <summary>"content_version_id" of every signature of an addendum of the record.</summary>
    private Task<List<string>> AddendumVersionsAsync(Guid org, Guid rec) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(s.content_version_id::text, '') FROM app.record_signature s WHERE s.subject_kind = 'pack_record_addendum'
            AND (to_jsonb(s)->>'pack_record_addendum_id')::uuid IN (SELECT a.id FROM app.pack_record_addendum a WHERE a.pack_record_id = @r)
            """, ("r", rec)));

    private static DateTimeOffset SignedAt(string row) =>
        new(DateTime.SpecifyKind(DateTime.ParseExact(row.Split('|')[1], "yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture), DateTimeKind.Utc));

    private async Task SignAddendumAsync(Sw w, Guid rec) =>
        await R9Calc.OkAsync(await R15d.AddendumAsync(w.Dana.Client, rec, R15d.AddendumBody("Re-read of gauge 7 after the visit (QA)", fx.Password, CodeOf(w.Dana))), "signed addendum");

    [Fact] // FX16-39-AC1 (red first: version 1 today): host clock a day BEFORE the database clock, version 2 effective on the DB date, site unpinned: the slot signature and then the addendum signature store version 2; signed_at is the database clock, not the host clock
    public async Task FX16_39_AC1_GivenHostClockBehind_WhenSlotAndAddendumSigned_ThenVersionAtDbInstant()
    {
        var w = await WorldAsync("r16-r5-sc1", hostOffsetDays: -1, v2Offset: 0);
        var dbBefore = await R12Rec.DbNowAsync(fx);
        var rec = await R15d.LockedAsync(fx, w.X, w.Rosalie, w.Dana, w.Pack.Signed, "CAL");

        var slot = await SlotSigAsync(w.X.Org, rec);
        Assert.Equal(w.V2.ToString(), slot.Split('|')[0]);
        R12Rec.IsDbClock(SignedAt(slot), dbBefore, Now, "the slot signature's signed_at");

        await SignAddendumAsync(w, rec);
        Assert.Equal([w.V2.ToString()!], await AddendumVersionsAsync(w.X.Org, rec));
    }

    [Fact] // FX16-39-AC2 (red first: version 2 today): host clock a day AFTER the database clock, version 2 effective tomorrow (DB site date + 1): neither the slot signature nor the addendum signature uses version 2; both store version 1
    public async Task FX16_39_AC2_GivenHostClockAhead_WhenSlotAndAddendumSigned_ThenTomorrowsVersionNotUsed()
    {
        var w = await WorldAsync("r16-r5-sc2", hostOffsetDays: 1, v2Offset: 1);
        var rec = await R15d.LockedAsync(fx, w.X, w.Rosalie, w.Dana, w.Pack.Signed, "CAL");
        var slot = await SlotSigAsync(w.X.Org, rec);
        Assert.Equal(w.V1.ToString(), slot.Split('|')[0]);
        Assert.NotEqual(w.V2.ToString(), slot.Split('|')[0]);

        await SignAddendumAsync(w, rec);
        Assert.Equal([w.V1.ToString()], await AddendumVersionsAsync(w.X.Org, rec));
    }

    [Fact] // FX16-39-AC3 (pin): after the slot and addendum signatures of the AC1 world the bulk verify finds zero mismatches (the stored version and instant agree with the content)
    public async Task FX16_39_AC3_GivenBothSignatures_WhenBulkVerify_ThenZeroMismatches()
    {
        var w = await WorldAsync("r16-r5-sc3", hostOffsetDays: -1, v2Offset: 0);
        var rec = await R15d.LockedAsync(fx, w.X, w.Rosalie, w.Dana, w.Pack.Signed, "CAL");
        await SignAddendumAsync(w, rec);
        var run = await R9Calc.OkAsync(await R15.VerifyAllAsync(w.X.AdminA), "verify every signature");
        Assert.Equal(0, R15.Num(run, "mismatchCount"));
    }

    [Fact] // FX16-39-AC3 (replay, pin): the slot signing sent twice with one operation id and one body answers the first signature; one signature row
    public async Task FX16_39_AC3_GivenReplayedSlotSigning_WhenSentTwice_ThenOneSignatureRow()
    {
        var w = await WorldAsync("r16-r5-sc3r", hostOffsetDays: -1, v2Offset: 0);
        var rec = R9Calc.Id(await R2Pack.CreateOkAsync(w.Rosalie.Client, R2Pack.RecordBody(w.Pack.Signed, w.X.South, "CAL-R", new() { ["note"] = "Gauge 7 checked against the reference (QA)" }), "create CAL-R"));
        var body = SigBody(1, await VersionAsync(w.Dana.Client, rec), fx.Password, CodeOf(w.Dana));
        var op = Guid.NewGuid().ToString();
        var first = await PostSigAsync(w.Dana.Client, rec, body, op);
        var firstText = await first.Content.ReadAsStringAsync();
        Assert.True(first.IsSuccessStatusCode, $"the first signing: {(int)first.StatusCode} {firstText}");
        var second = await PostSigAsync(w.Dana.Client, rec, body, op);
        var secondText = await second.Content.ReadAsStringAsync();
        Assert.True(second.IsSuccessStatusCode, $"the replay answers the first signature: {(int)second.StatusCode} {secondText}");
        Assert.Equal(R9Calc.S(JsonNode.Parse(firstText), "id"), R9Calc.S(JsonNode.Parse(secondText), "id"));
        Assert.Equal(1L, await R15.RecSigCountAsync(fx, w.X.Org, rec));
        Assert.Equal(w.V2.ToString(), (await SlotSigAsync(w.X.Org, rec)).Split('|')[0]);
    }

    [Fact] // FX16-39 (pin, SA-R16-29): a PINNED organization (switch-on pinned version 1, kept) with the host a day behind and version 2 effective on the DB date: the slot signature stores the pin (version 1), the clock never moves a pinned site
    public async Task FX16_39_Pin_GivenPinnedSite_WhenSlotSigned_ThenPinnedVersion()
    {
        var w = await WorldAsync("r16-r5-scp", hostOffsetDays: -1, v2Offset: 0, keepPin: true);
        var rec = await R15d.LockedAsync(fx, w.X, w.Rosalie, w.Dana, w.Pack.Signed, "CAL");
        Assert.Equal(w.V1.ToString(), (await SlotSigAsync(w.X.Org, rec)).Split('|')[0]);
    }

    [Fact] // FX16-39-AC4 (isolation): Bravo switches the same pack on (its own pin: version 1, version 2 not yet in force at its switch) and signs the same record type: Bravo's signature stores Bravo's pinned version 1, never the version 2 Alpha's unpinned site resolves; Alpha's signature stores version 2
    public async Task FX16_39_AC4_GivenBravoPinnedToItsVersion_WhenEachSigns_ThenOwnVersion()
    {
        var a = await WorldAsync("r16-r5-sc4a", hostOffsetDays: -1, v2Offset: 0);
        var bHost = Now; // F1868: Bravo is built as the world is (grants back-dated before the host instant, then the switch-on)
        var b = await R2Pack.OrgAsync(fx, "r16-r5-sc4b", packOn: false, at: bHost);
        await BackdateGrantsAsync(b.Org, bHost);
        await R2Pack.SwitchAsync(b.AdminA);
        var bDana = await SignerAsync(fx, b, "Dana");
        var bRosalie = await SignerAsync(fx, b, "Rosalie");
        await BackdateGrantsAsync(b.Org, bHost);
        await R15c.SetAgingAsync(fx, b.Org, 365);
        await R15.RrOnAsync(fx, b);
        var attestedOn = Iso(SiteDate(Now).AddDays(-1));
        await R15b.AttestAsync(b.AdminB, bDana.Id, attestedOn);
        await R15b.AttestAsync(b.AdminB, bRosalie.Id, attestedOn);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(b.AdminA, a.Pack.PackId, "on", null, "QA signing clock programme starts (Bravo)"), "the same pack on for Bravo");
        var bPin = await fx.AsAppAsync(b.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(content_version_id::text, '') FROM app.pack_switch WHERE pack_id = @p AND effective_to IS NULL", ("p", a.Pack.PackId)));
        Assert.Equal(a.V1.ToString(), bPin); // set-up control: Bravo's switch pinned version 1 (version 2 not yet in force on Bravo's host date)

        var aRec = await R15d.LockedAsync(fx, a.X, a.Rosalie, a.Dana, a.Pack.Signed, "CAL");
        var bRec = await R15d.LockedAsync(fx, b, bRosalie, bDana, a.Pack.Signed, "CAL");
        Assert.Equal(a.V1.ToString(), (await SlotSigAsync(b.Org, bRec)).Split('|')[0]);
        Assert.Equal(a.V2.ToString(), (await SlotSigAsync(a.X.Org, aRec)).Split('|')[0]);
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", aRec)));
    }
}
