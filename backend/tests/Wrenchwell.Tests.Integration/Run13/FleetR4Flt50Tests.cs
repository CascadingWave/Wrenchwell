using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run13.F4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R4, FLT-50 (red first): the vehicle file packet (new packet kind vehicle, PacketSectionRules.Kinds; rights as the Safety kinds:
/// records.export at the vehicle's site plus reports.export, 404 otherwise). One shared seed (vehicle T-114 at Depot North): 730 daily DVIRs
/// from 5 October Y-2 to 3 October Y (one posted through POST /fleet/dvir, the rest copied by set-up SQL), Luis's periodic qualification and
/// linked evidence record, a signed periodic report by Luis, a roadside report and an official order. The cover lists every section with
/// counts and the DVIR date range; the cover items latest_passing / flag / count; the tamper line is the LATEST admin-run check
/// (POST /audit/verify run by the administrator), never run by the packet; audit data privacy; operation id replay. Seam G9. The seeded
/// size is smaller than the entry's (no 5,000 audit rows, no 40 attachments: QA reading, the practitioner threshold stays an owed check);
/// the measured time is written to the test output.
/// </summary>
public sealed class FleetR4Flt50Tests(TestDatabase fx, ITestOutputHelper output)
{
    private sealed record Seed(Pi P, R2Pack.Person Gina, Guid T114, Guid Dvir, Guid Order, Guid Roadside, Guid Report, Guid Evidence);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Seed? _seed;

    private async Task<Seed> SeedAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_seed is not null) return _seed;
            var p = await R4WorldAsync(fx, "50seed");
            var gina = await GinaAsync(fx, p.W);
            var t114 = await F2.TruckAsync(fx, p.W, "T-114");
            await QualifyAsync(fx, p.W, p.Luis.Id);
            var report = await SignedReportAsync(fx, p, Date(3, 14), FourPass, asset: t114, title: "PIR-0314");

            var doc = await DocAsync(fx, p.W, t114);
            var evidence = await RecordAsync(p.Dana, PeriodicEvidence, p.North, "PIE-LUIS",
                EvidenceFields("employee", p.Luis.Id, null, null, "training_or_experience", doc, experienceKind: "carrier_or_provider_maintenance"));
            await MoveAsync(fx, p.W, At(3, 20, 9));
            var roadside = await RecordAsync(gina.Client, RoadsideType, p.North, "RSI-0320", RoadsideFields(t114, At(3, 20, 7), p.Luis.Id), t114);
            var order = (await OrderWithRepairsAsync(fx, p.W, gina.Client, t114, At(3, 20, 8), "OOS-0320", "Repair air line leak at gladhand")).Record;

            await MoveAsync(fx, p.W, At(10, 3, 7));
            var jamal = await DriverOfAsync(fx, p.W);
            var dvir = IdOf(await F2.NoDefectReportAsync(jamal, t114));
            var first = Date(10, 5, -2);
            await CopyDvirsAsync(fx, dvir, first, Date(10, 2).DayNumber - first.DayNumber + 1);
            _seed = new Seed(p, gina, t114, dvir, order, roadside, report, evidence);
            return _seed;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static Guid IdOf(JsonObject answer) => F2.IdOf(answer);

    [Fact] // FLT-50-AC1: on 4 October Gina requests the vehicle packet (readable and electronic, operation id d90e-11): the job completes, the ZIP holds the eleven sections, the cover lists each section with counts and the DVIR range 5 October Y-2 to 3 October Y; reporting.packet.created and the cover event are written; the build time is under 60 s and recorded
    public async Task FLT50_AC1_GivenSeededVehicle_WhenPacketRequested_ThenCompleteWithCoverInUnderAMinute()
    {
        var s = await SeedAsync();
        await MoveAsync(fx, s.P.W, At(10, 4, 9));
        var pk = Ready(await PacketAsync(s.P.X, s.Gina.Client, s.T114, op: "d90e-11-" + Hex(8)));
        output.WriteLine($"FLT-50-AC1 vehicle packet ({(Date(10, 2).DayNumber - Date(10, 5, -2).DayNumber + 2)} DVIRs) built in {pk.Elapsed.TotalMilliseconds:F0} ms");
        Assert.True(pk.Elapsed < TimeSpan.FromSeconds(60), $"the packet builds in under 60 s (measured {pk.Elapsed.TotalSeconds:F1} s)");
        var parts = pk.Zip!.Keys.Where(k => k.StartsWith("records/", StringComparison.Ordinal) && k.EndsWith(".json", StringComparison.Ordinal)).ToList();
        Assert.True(parts.Count >= 11, $"the eleven sections are in the ZIP: {string.Join(", ", parts)}");
        Assert.Contains(D(10, 5, yearOffset: -2), pk.Text, StringComparison.Ordinal);
        Assert.Contains(D(10, 3), pk.Text, StringComparison.Ordinal);
        foreach (var id in new[] { s.Order, s.Roadside, s.Report, s.Evidence }) Assert.Contains(id.ToString(), pk.All, StringComparison.OrdinalIgnoreCase);
        Assert.True(await R9Calc.AuditAsync(fx, s.P.Org, PacketCreated, pk.Id) >= 1, "reporting.packet.created");
        Assert.Contains("vehicle", await AuditTextAsync(fx, s.P.Org, PacketCreated, pk.Id), StringComparison.Ordinal);
        Assert.True(await AuditAboutAsync(fx, s.P.Org, CoverBuilt, pk.Id) >= 1 || await R9Calc.AuditAsync(fx, s.P.Org, CoverBuilt) >= 1, "the cover event");
        NoClaim(pk.Text, "the vehicle packet cover");
    }

    [Fact] // FLT-50-AC2: vehicle 207 (last periodic inspection 20 August Y-1 by Gulf Coast Truck Repair with no copy on file, bus flag with the last bus test 1 May and a 90-day interval, 3 late DVIRs in September): the cover shows periodic expired, outside copy missing, bus test expired (due 30 July), late entries 3, and the facts-only footer
    public async Task FLT50_AC2_GivenGaps_WhenPacketBuilt_ThenCoverListsMissingAndExpired()
    {
        var p = await R4WorldAsync(fx, "50a2");
        var gina = await GinaAsync(fx, p.W);
        var t207 = await BusAsync(fx, p.W, "T-207");
        var recorder = await R4P.PersonAsync(fx, p.X, "DanaW", [p.North], [.. InspectorVerbs, "reports.view"]);
        await MoveAsync(fx, p.W, At(2, 2, 10));
        var outside = await ReportAsync(recorder.Client, p.North, t207, OutsideFields(recorder.Id, Date(8, 20, -1), t207, entity: "Gulf Coast Truck Repair"), "PIR-GULF");
        await ComponentsAsync(recorder.Client, outside, FourPass);
        await SignOkAsync(fx, recorder, outside, 2, "record the outside report");
        await SignedBusTestAsync(fx, p, t207, At(5, 1, 10));
        await MoveAsync(fx, p.W, At(9, 10, 7));
        var jamal = await DriverOfAsync(fx, p.W);
        var dvir = IdOf(await F2.NoDefectReportAsync(jamal, t207));
        await CopyDvirsAsync(fx, dvir, Date(9, 11), 3, late: true);
        await MoveAsync(fx, p.W, At(10, 4, 9));
        var pk = Ready(await PacketAsync(p.X, gina.Client, t207));
        Assert.Equal("expired", Status(CoverItem(pk, "periodic")));
        Assert.Equal("missing", Status(CoverItem(pk, "outside")));
        var bus = CoverItem(pk, "bus");
        Assert.Equal("expired", Status(bus));
        Assert.Contains(D(7, 30), bus!.ToJsonString() + pk.Text, StringComparison.Ordinal);
        Assert.Contains("3", (CoverItem(pk, "late") ?? new JsonObject()).ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(Footer, pk.Text, StringComparison.Ordinal);
        NoClaim(pk.Text, "the cover");
    }

    [Fact] // FLT-50-AC3: the administrator ran the chain check on 1 October (intact); Gina (no audit.view on all sites) requests the packet with includeTamperCheck: the cover states the organization-wide check of 1 October, intact, tamper_result_included is written; an organization with no check on record states "no check on record"; the packet never seals or verifies
    public async Task FLT50_AC3_GivenAdminRunCheck_WhenPacketBuilt_ThenLatestResultQuotedNeverRun()
    {
        var s = await SeedAsync();
        await MoveAsync(fx, s.P.W, At(10, 1, 9));
        await R9Calc.OkAsync(await s.P.Dana.PostAsync(AuditVerify, new { }), "the administrator runs the chain check");
        var seals = (await R9Calc.OkAsync(await s.P.Dana.GetAsync(F13.V1 + "/audit/seals"), "seals")).ToJsonString().Length;
        await MoveAsync(fx, s.P.W, At(10, 4, 10));
        var pk = Ready(await PacketAsync(s.P.X, s.Gina.Client, s.T114));
        Assert.Contains(D(10, 1), pk.Text, StringComparison.Ordinal);
        Assert.Contains("intact", pk.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("organization-wide", pk.Text, StringComparison.OrdinalIgnoreCase);
        Assert.True(await AuditAboutAsync(fx, s.P.Org, TamperIncluded, pk.Id) >= 1 || await R9Calc.AuditAsync(fx, s.P.Org, TamperIncluded) >= 1, "reporting.packet.tamper_result_included");
        Assert.Equal(seals, (await R9Calc.OkAsync(await s.P.Dana.GetAsync(F13.V1 + "/audit/seals"), "seals after")).ToJsonString().Length);

        var other = await R4WorldAsync(fx, "50a3o", At(10, 2, 9));
        var gina2 = await GinaAsync(fx, other.W);
        var pk2 = Ready(await PacketAsync(other.X, gina2.Client, other.Trk101));
        Assert.Contains(NoCheckOnRecord, pk2.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FLT-50-AC4: a user with records.export at Depot South only and Bravo's administrator requesting the packet for vehicle 114, and Bravo's administrator downloading Gina's file, each get the unknown-record 404 body; no job and no audit row
    public async Task FLT50_AC4_GivenOtherSiteOrOrg_WhenPacketRequestedOrDownloaded_ThenSame404AndNoJob()
    {
        var s = await SeedAsync();
        await MoveAsync(fx, s.P.W, At(10, 4, 11));
        var south = await R4P.PersonAsync(fx, s.P.X, "SouthExp", [s.P.South], "assets.view", "records.export", "reports.export", "reports.view");
        var bravo = await F2.BravoFleetAsync(fx, s.P.W, "50a4");
        var jobs = await PacketJobsAsync(fx, s.P.Org, s.T114);
        var created = await R9Calc.AuditAsync(fx, s.P.Org, PacketCreated);
        foreach (var (c, who) in new[] { (south.Client, "Depot South exporter"), (bravo.AdminA, "Bravo") })
            await SameNotFoundAsync(() => RequestPacketAsync(c, Guid.CreateVersion7()), () => RequestPacketAsync(c, s.T114), who + " requests");
        Assert.Equal(jobs, await PacketJobsAsync(fx, s.P.Org, s.T114));
        Assert.Equal(created, await R9Calc.AuditAsync(fx, s.P.Org, PacketCreated));

        var mine = Ready(await PacketAsync(s.P.X, s.Gina.Client, s.T114));
        await SameNotFoundAsync(() => bravo.AdminA.GetAsync($"{R2Pack.Exports}/{Guid.CreateVersion7()}/file"), () => bravo.AdminA.GetAsync($"{R2Pack.Exports}/{mine.Id}/file"), "Bravo downloads");
    }

    [Fact] // FLT-50-AC4 negative controls: NC1 Gina requests the packet (2xx); NC2 Gina downloads her own file (200)
    public async Task FLT50_AC4_NC_GivenGina_WhenRequestAndDownload_ThenServed()
    {
        var s = await SeedAsync();
        await MoveAsync(fx, s.P.W, At(10, 4, 12));
        var res = await RequestPacketAsync(s.Gina.Client, s.T114);
        Assert.True(res.IsSuccessStatusCode, $"NC1: {(int)res.StatusCode}"); // NC1
        var pk = Ready(await PacketAsync(s.P.X, s.Gina.Client, s.T114));
        Assert.Equal(HttpStatusCode.OK, (await s.Gina.Client.GetAsync($"{R2Pack.Exports}/{pk.Id}/file")).StatusCode); // NC2
    }

    [Fact] // FLT-50-AC5: a DVIR field hidden from Gina's role is omitted from the packet (never blanked), the audit section has no sign-in or security events and no rows of another vehicle, and actors appear as display names only
    public async Task FLT50_AC5_GivenHiddenFieldAndOtherVehicle_WhenPacketBuilt_ThenPrivate()
    {
        var p = await R4WorldAsync(fx, "50a5");
        var role = await R4P.RoleAsync(p.X, GinaVerbs);
        var gina = await R2Pack.PersonAsync(fx, p.X, role, "GinaV", p.North);
        var t114 = await F2.TruckAsync(fx, p.W, "T-114");
        var t999 = await F2.TruckAsync(fx, p.W, "T-999", company: "AF-999");
        await MoveAsync(fx, p.W, At(9, 10, 7));
        var jamal = await DriverOfAsync(fx, p.W);
        var dvir = IdOf(await F2.NoDefectReportAsync(jamal, t114));
        await DvirAtAsync(fx, dvir, At(9, 9, 7), late: true);
        var other = IdOf(await F2.NoDefectReportAsync(jamal, t999));
        await R4P.RuleOkAsync(p.Dana, "field", F2.Rt, "late_reason", role, "hide");
        await MoveAsync(fx, p.W, At(10, 4, 9));
        var pk = Ready(await PacketAsync(p.X, gina.Client, t114));
        Assert.DoesNotContain("Keyed after the trip (QA)", pk.All, StringComparison.Ordinal);
        Assert.DoesNotContain("\"late_reason\": \"\"", pk.All, StringComparison.Ordinal);
        Assert.DoesNotContain(other.ToString(), pk.All, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(t999.ToString(), pk.All, StringComparison.OrdinalIgnoreCase);
        var audit = pk.Zip!.Where(z => z.Key.Contains("audit", StringComparison.Ordinal)).Select(z => Encoding.UTF8.GetString(z.Value)).ToList();
        Assert.NotEmpty(audit);
        foreach (var a in audit)
        {
            Assert.DoesNotContain("\"auth.", a, StringComparison.Ordinal);
            Assert.DoesNotContain("\"security.", a, StringComparison.Ordinal);
            Assert.DoesNotContain("sign_in", a, StringComparison.Ordinal);
            Assert.DoesNotContain("@" + p.X.O.Org.Code, a, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // FLT-50-AC6: the request retried with the same operation id returns the first job id and builds one packet; the call without the header answers 400 operation_id_required
    public async Task FLT50_AC6_GivenRetryAndNoHeader_WhenRequested_ThenReplayAnd400()
    {
        var s = await SeedAsync();
        await MoveAsync(fx, s.P.W, At(10, 4, 13));
        var op = "d90e-11r-" + Hex(8);
        var jobs = await PacketJobsAsync(fx, s.P.Org, s.T114);
        var first = R9Calc.Id(await R9Calc.OkAsync(await RequestPacketAsync(s.Gina.Client, s.T114, op), "first"));
        var retry = R9Calc.Id(await R9Calc.OkAsync(await RequestPacketAsync(s.Gina.Client, s.T114, op), "retry"));
        Assert.Equal(first, retry);
        Assert.Equal(jobs + 1, await PacketJobsAsync(fx, s.P.Org, s.T114));
        await RefusedAsync(await s.Gina.Client.PostAsync(R2Pack.Exports, PacketBody(s.T114)), 400, OperationIdRequired, "no operation id");
    }

    [Fact] // FLT-50 (spec 3): the request writes reporting.packet.created in the request transaction: with that audit refused no job row exists
    public async Task FLT50_GivenPacketAuditRefused_WhenRequested_ThenNoJob()
    {
        var p = await R4WorldAsync(fx, "50tx");
        var gina = await GinaAsync(fx, p.W);
        var res = await WithAuditRefusedAsync(fx, p.Org, PacketCreated, () => RequestPacketAsync(gina.Client, p.Trk101));
        Assert.False(res.IsSuccessStatusCode, $"the request fails with the audit refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await PacketJobsAsync(fx, p.Org, p.Trk101));
    }
}
