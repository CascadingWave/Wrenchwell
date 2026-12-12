using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R6;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R6, REF-66 (QA H27, red first): the appliance compliance packet (Z8): kind appliance, the 15 sections plus audit_trail in the
/// spec 4.5 order, cover facts with "a list of facts, not a certification", rights (records.export, assets.view and refrigerant.export at the
/// site, F1340), absent-not-blank sections, masking of hidden fields in EVERY output file, stamps instead of the live qualification, retired
/// appliances, one 404 body for foreign, non-appliance and unknown ids, replay, concurrency, rollback and format agreement. PERFORMANCE: the
/// entry's 2,000-transaction seed is scaled to 40 posted transactions here (API seeding); the elapsed time is asserted against the provisional
/// 60 s budget and the full-volume check stays owed (K15).
/// </summary>
public sealed class RefrigerantR6Ref66Tests(TestDatabase fx)
{
    private const string NotCertification = "a list of facts, not a certification";

    private sealed record Kw(Chain C, R2Pack.Person Hannah)
    {
        public LW L => C.L;

        public Guid Org => C.L.Org;
    }

    private async Task<Kw> PacketWorldAsync(string key, int extra = 3)
    {
        var c = await ChainWorldAsync(fx, "6" + key);
        for (var i = 0; i < extra; i++) await AddOkAsync(c.L, Date(4, 1).AddDays(i), "0.5000");
        return new Kw(c, await ExporterAsync(fx, c.L.W, "HannahX"));
    }

    [Fact] // REF-66-AC1 (source acceptance): Hannah requests kind appliance: the 16 sections in the spec order, the cover with the tag, full charge, rule set and "a list of facts, not a certification", one reporting.packet.created naming the appliance, inside the provisional 60 s budget
    public async Task REF66_AC1_GivenSeededAppliance_WhenPacketRequested_ThenSectionsCoverAuditAndTime()
    {
        var k = await PacketWorldAsync("66a1", extra: 40);
        var p = await PacketZipAsync(k.Org, k.Hannah.Client, k.L.A);
        Assert.True(p.Zip is not null, "the appliance packet got ready: " + p.Job.ToJsonString());
        Assert.Equal(Sections, SectionsIn(p).ToArray());
        Assert.Contains(NotCertification, p.Readable, StringComparison.Ordinal);
        Assert.Contains("100", p.Readable, StringComparison.Ordinal); // the full charge on the cover
        Assert.Equal(1L, await R14R5.AuditNamingAsync5(fx, k.Org, PacketCreated, k.L.A));
        Assert.True(p.Elapsed < TimeSpan.FromSeconds(60), $"K15 provisional budget: {p.Elapsed.TotalSeconds:0.0} s");
        Assert.DoesNotMatch(new System.Text.RegularExpressions.Regex(@"\bcompliant\b|approved by (the )?EPA", System.Text.RegularExpressions.RegexOptions.IgnoreCase), p.All);
    }

    [Fact] // REF-66-AC2: rate_results carry each run with its parameter set code; revisions show the full-charge history rows with old values visible
    public async Task REF66_AC2_GivenRunsAndRevisions_WhenPacketRead_ThenInputsAndRevisions()
    {
        var k = await PacketWorldAsync("66a2");
        Now = T(Date(4, 20), 9);
        await SetAttrOkAsync(k.L.Dana, k.L.A, FullCharge, "120.000", Ds(Date(4, 20)), reason: "Nameplate re-read after the coil change");
        var p = await PacketZipAsync(k.Org, k.Hannah.Client, k.L.A);
        Assert.True(p.Zip is not null, p.Job.ToJsonString());
        Assert.Contains(SetCode("84_106", Comfort, "annualizing"), p.Electronic, StringComparison.Ordinal);
        Assert.Contains("120", p.Electronic, StringComparison.Ordinal);
        Assert.Contains("100", p.Electronic, StringComparison.Ordinal); // the old value stays visible (RR3)
    }

    [Fact] // REF-66-AC3: without records.export 403; without refrigerant.export 403 (F1340); a user with every right at Plant 2 only gets the unknown 404; a field hidden by a visibility rule appears in no output file
    public async Task REF66_AC3_GivenRightsSiteAndHiddenField_WhenRequested_ThenRefusedHiddenMasked()
    {
        var k = await PacketWorldAsync("66a3");
        var noExport = await ExporterAsync(fx, k.L.W, "NoExport", export: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await PacketAsync(noExport.Client, k.L.A)).StatusCode);
        var noRef = await WithVerbsAsync(fx, k.L.W, "NoRefExport", [], "assets.view", "refrigerant.view", "pack_records.view", "records.view", "records.export", "reports.export");
        Assert.Equal(HttpStatusCode.Forbidden, (await PacketAsync(noRef.Client, k.L.A)).StatusCode);
        var p7 = await ExporterAsync(fx, k.L.W, "Plant2Only", k.L.W.Plant2);
        await SameNotFoundAsync(() => PacketAsync(p7.Client, Guid.CreateVersion7()), () => PacketAsync(p7.Client, k.L.A), "an out-of-site appliance");

        var token = "QA-SECRET-" + R9Calc.Hex(6).ToUpperInvariant();
        var later = Now; // H28 (disclosed test edit): the exporters' role assignments start at the world's later clock; the request runs there again
        Now = T(Date(3, 20), 9);
        var tanya = await R14R5.TanyaAsync(fx, k.L);
        await R14R5.InspectionDraftAsync(tanya.Client, k.L.W.Plant1, k.L.A, tanya.Id, Date(3, 5), lateReason: token);
        await R4P.RuleOkAsync(k.L.Dana, "field", R14R5.InspectionRecType, "late_reason", null, "hide");
        Now = later;
        var p = await PacketZipAsync(k.Org, k.Hannah.Client, k.L.A);
        Assert.True(p.Zip is not null, p.Job.ToJsonString());
        Assert.Contains("inspections", SectionsIn(p));
        Assert.DoesNotContain(token, p.All, StringComparison.Ordinal);
    }

    [Fact] // REF-66-AC4: Dana's stamps on RA-114 records are listed as they were (T2-00417, as-at date, basis); after a renumbering to T2-00999 and a revocation, the live record is never in the packet
    public async Task REF66_AC4_GivenRenumberedAndRevoked_WhenPacketRead_ThenStampsNotLiveRecord()
    {
        var k = await PacketWorldAsync("66a4", extra: 0);
        var admin = await HannahAsync(fx, k.L.W, "HannahQ");
        var dana = await TechAsync(fx, k.L.W, "DanaW");
        var q = await CertOkAsync(fx, k.Org, admin.Client, dana.Id, TypeII, "T2-00417", Date(2, 3, -2));
        await R12Rec.CreatedAsync(await PostStampedAsync(dana.Client, StampedBody(k.L, T(Date(4, 12), 10), dana.Id)), "Dana's addition");
        Now = T(Date(4, 20), 9);
        var view = await R4P.QualAsync(admin.Client, q);
        var body = CertBody(await RefTypeAsync(fx, k.Org, TypeII), "T2-00999", Date(2, 3, -2));
        body["rowVersion"] = (int)view["rowVersion"]!;
        await R9Calc.OkAsync(await admin.Client.PutAsync(QualPath(q), body), "renumber");
        await R9Calc.OkAsync(await RevokeAsync(admin.Client, q), "revoke");
        var p = await PacketZipAsync(k.Org, k.Hannah.Client, k.L.A);
        Assert.True(p.Zip is not null, p.Job.ToJsonString());
        Assert.Contains("certification_stamps", SectionsIn(p));
        Assert.Contains("T2-00417", p.All, StringComparison.Ordinal);
        Assert.Contains(Ds(Date(4, 12)), p.All, StringComparison.Ordinal);
        Assert.DoesNotContain("T2-00999", p.All, StringComparison.Ordinal);
    }

    [Fact] // REF-66-AC5: the retired RA-114 (source-retire 2027-05-10) still gets a packet whose retention section shows 2030-05-10; Bravo on RA-114, anyone on a non-appliance asset PUMP-3 and on an unknown id get one 404 body; NC1 Hannah (200), NC2 Bravo on its own appliance (200)
    public async Task REF66_AC5_GivenRetiredForeignAndNonAppliance_WhenRequested_ThenPacketAndOne404()
    {
        var k = await PacketWorldAsync("66a5", extra: 0);
        Now = T(Date(5, 12), 9);
        await R9Calc.OkAsync(await SourceRetireAsync(k.L.Dana, k.L.A, Date(5, 10)), "source-retire");
        await PassAsync(k.L.Dana, T(Date(5, 12), 10));
        var p = await PacketZipAsync(k.Org, k.Hannah.Client, k.L.A);
        Assert.True(p.Zip is not null, p.Job.ToJsonString());
        Assert.Contains(Ds(Date(5, 10, 3)), p.All, StringComparison.Ordinal);
        var (pump, _) = await EquipmentAsync(fx, k.L.W, "PUMP-3");
        await SameNotFoundAsync(() => PacketAsync(k.Hannah.Client, Guid.CreateVersion7()), () => PacketAsync(k.Hannah.Client, pump), "a non-appliance asset");
        var bw = await BravoWorldAsync(fx, "66a5");
        var bx = await ExporterAsync(fx, bw, "BravoX");
        await SameNotFoundAsync(() => PacketAsync(bx.Client, Guid.CreateVersion7()), () => PacketAsync(bx.Client, k.L.A), "Bravo on RA-114");
        var (beq, _) = await EquipmentAsync(fx, bw, "BRA-1");
        var bra = await ApplianceAsync(fx, bw, "BRA-1 circuit", beq);
        await R9Calc.OkAsync(await PacketAsync(bx.Client, bra), "NC2: Bravo's own appliance");
    }

    [Fact] // REF-66-AC6: REQ-5 five times gives one packet and one audit row; two users at once get two packets and two rows; a failing audit writer leaves no packet and no row; every section in the electronic form is in the readable form too
    public async Task REF66_AC6_GivenReplayRaceAndFailingAudit_WhenRequested_ThenOneTwoNoneAndFormatsAgree()
    {
        var k = await PacketWorldAsync("66a6");
        var op = Guid.NewGuid().ToString();
        var ids = new HashSet<Guid>();
        for (var i = 0; i < 5; i++) ids.Add(R9Calc.Id(await R9Calc.OkAsync(await PacketAsync(k.Hannah.Client, k.L.A, op), "REQ-5")));
        Assert.Single(ids);
        Assert.Equal(1L, await R14R5.AuditNamingAsync5(fx, k.Org, PacketCreated, k.L.A));
        var other = await ExporterAsync(fx, k.L.W, "OttoX");
        var both = await Task.WhenAll(PacketAsync(k.Hannah.Client, k.L.A), PacketAsync(other.Client, k.L.A));
        Assert.All(both, r => Assert.True(r.IsSuccessStatusCode, $"concurrent request: {(int)r.StatusCode}"));
        Assert.Equal(3L, await R14R5.AuditNamingAsync5(fx, k.Org, PacketCreated, k.L.A));
        var res = await R9Calc.WithAuditRefusedAsync(fx, k.Org, PacketCreated, () => PacketAsync(k.Hannah.Client, k.L.A));
        Assert.False(res.IsSuccessStatusCode, $"the request fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(3L, await R14R5.AuditNamingAsync5(fx, k.Org, PacketCreated, k.L.A));
        var p = await PacketZipAsync(k.Org, k.Hannah.Client, k.L.A);
        Assert.True(p.Zip is not null, p.Job.ToJsonString());
        foreach (var s in SectionsIn(p)) Assert.Contains(s, p.Readable, StringComparison.Ordinal);
    }
}
