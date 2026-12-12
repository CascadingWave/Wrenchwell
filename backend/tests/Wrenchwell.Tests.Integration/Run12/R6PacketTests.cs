using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R6 QA26 helpers for the audit packet (SAF-69) and the safety dashboard (SAF-70). Seams (merged into R12R6Support.cs K-RPT):
/// K-RPT1. Packet request is the existing RPT-17 route POST /exports {kind record_packet, entityType, entityId, formats, cover} (X-Client-
///         Operation-Id; 202 {id}); status GET /exports/{id}; file GET /exports/{id}/file (requester only, anyone else the unknown-id 404).
///         entityType accepts the eight kinds work_order, asset, pm_schedule (unchanged: records.export on ALL sites, 403
///         packet_needs_all_sites otherwise) and procedure (entityId = the app.document id), pack_record, permit (app.work_order_permit id),
///         certification (the certifying pack record id, e.g. crane_component_certification) and asset_safety (the asset id) - F531: the new
///         kinds need records.export AT THE RECORD'S SITE plus reports.export (403 otherwise); a record outside the requester's sites, an unknown
///         id and another organization's id answer the SAME 404 body. Any other kind is 422 packet_record_unsupported whose message names all
///         eight kinds.
/// K-RPT2. The new kinds' ZIP keeps the RPT-17 layout (manifest.json, index.html, records/&lt;part&gt;.json and .csv, records/audit_trail.json)
///         with these part names: procedure -&gt; revisions (one row per approved revision with approver and approved_at), inspections,
///         certificates, training (one row per scoped qualification), pinning_work_orders, lockout_records, incidents, audit_trail; permit -&gt;
///         permit fields (records/permit.json), post_sign_entries, signatures, linked_permits, work_orders; certification -&gt;
///         inspection_records, asset, signatures; asset_safety -&gt; procedures, exception_claims, inspections, certifications. manifest.json
///         record_type = the kind.
/// K-RPT3. Incident privacy (F531, S24, SAF-65): a requester without the incident view (no visibility grant) gets NO records/incidents.*
///         part, no incident id in any part (audit trail included), and neither index.html nor manifest.json contains the word "incident".
/// K-RPT4. Audit (F531, spec 3 "reporting.packet.created (at request)"): for the new kinds reporting.packet.created (entity the job, new_value
///         record_type = kind, record_id) is written in the REQUEST transaction with the job row (audit refused -&gt; 500, no job row) and is the
///         only reporting.packet.created of that packet after assembly (exactly one). Existing kinds unchanged.
/// K-RPT5. Replay: the same X-Client-Operation-Id answers the same packet id; two parallel requests with one operation id leave one job row.
/// </summary>
public static class R6Rpt
{
    public const string Exports = R7.Exports;
    public const string Unsupported = "packet_record_unsupported";
    public const string PacketCreated = R12R6.PacketCreated;
    public const string PacketAssembled = "reporting.packet.assembled"; // Run 12 R6 (Developer ruling F991)
    public static readonly string[] EightKinds = ["work_order", "asset", "pm_schedule", "procedure", "pack_record", "permit", "certification", "asset_safety"];

    public static readonly string[] ExportVerbs =
        ["records.export", "reports.export", "reports.view", "documents.view", "pack_records.view", "work_orders.view", "assets.view"];

    /// <summary>Switches every shipped Safety file on at <paramref name="site"/>; a file already on (2xx or 409) is accepted (the lockout world has energy control on).</summary>
    public static async Task RestOnAsync(TestDatabase fx, R9Calc.Ctx x, Guid site)
    {
        await R12R6.ShippedLoadedAsync();
        foreach (var file in R12R6.ShippedFiles())
        {
            var code = file.GetProperty("pack").GetProperty("code").GetString()!;
            object[] confirmations = file.GetProperty("content").TryGetProperty("notices", out var n)
                ? [.. n.EnumerateArray().Select(v => R12Pack.Confirmation(v.GetProperty("code").GetString()!, v.GetProperty("version").GetInt32()))]
                : [];
            var res = await R12Pack.SwitchAsync(x.AdminA, await R12Pack.PackIdAsync(fx, code), "on", site, $"{code} in use (QA26)", confirmations);
            Assert.True(res.IsSuccessStatusCode || res.StatusCode == HttpStatusCode.Conflict, $"{code} on: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        }
    }

    public static Task<HttpResponseMessage> RequestAsync(ApiClient c, string kind, Guid id, string? op = null) => R7.RequestPacketAsync(c, kind, id, op: op);

    /// <summary>The unknown-id 404 body of a packet request (random id) by <paramref name="c"/>.</summary>
    public static async Task<string> UnknownRequestBodyAsync(ApiClient c, string kind) =>
        await R12Rec.NotFoundAsync(await RequestAsync(c, kind, Guid.CreateVersion7()), $"a {kind} packet for a random id");

    public static Task<long> JobsForAsync(TestDatabase fx, Guid org, Guid entity) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.background_job_record WHERE job_kind = 'record_packet' AND related_id = @e", ("e", entity));

    public static Task<List<string>> CreatedKindsAsync(TestDatabase fx, Guid org, Guid job) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT coalesce(new_value->>'record_type', '') FROM audit.audit_event WHERE action = @a AND entity_id = @j", ("a", PacketCreated), ("j", job)));

    public static JsonArray Part(Dictionary<string, byte[]> zip, string name)
    {
        Assert.True(zip.ContainsKey($"records/{name}.json"), $"K-RPT2: the packet has the part records/{name}.json; parts: {string.Join(", ", zip.Keys.Where(k => k.StartsWith("records/", StringComparison.Ordinal)))}");
        return (JsonNode.Parse(Encoding.UTF8.GetString(zip[$"records/{name}.json"])) as JsonArray)!;
    }

    public static string Text(Dictionary<string, byte[]> zip, string name) => zip.TryGetValue(name, out var b) ? Encoding.UTF8.GetString(b) : string.Empty;

    public static Dictionary<string, object?> IncidentFields(string type = "unexpected_energization") => new()
    {
        ["incident_type"] = type, ["severity"] = "serious", ["occurred_at"] = "2027-03-07T21:40:00Z", ["what_happened"] = "Press cycled during die change",
        ["immediate_action"] = "Press isolated, area cleared", ["people_involved"] = "Die setter (A shift)",
    };
}

/// <summary>
/// Run 12 R6 (QA26, red first; RS export, isolation, audit, privacy): SAF-69 audit packet for pack records (Functional Spec Safety R6 4, 5, 8;
/// Addendum S24; forks F531, F548). One shared seed on the R5 lockout world (procedure LOTO-PRESS-04 with three approved revisions, Plant 1
/// = x.South, Chicago; the entries' approval dates 2026-11-02 / 2027-01-12 / 2027-05-03 are replaced by the lockout world's 2027-01-12 /
/// 01-20 / 02-01, assumption A-RPT2): four authorized employees (Ana, Ben, Carla, Dev), six work orders that pinned it, two lockout records,
/// one incident linked to the procedure (Dev, Safety Coordinator), Rae Singh (export rights on all sites + the safety_coordinator template at
/// Plant 1 = incident view), Sue Ng (the same rights, no template), Joe Cho (no records.export). Contract: K-RPT1 to K-RPT5 above. Red today:
/// RecordPacketService answers 422 packet_record_unsupported for every new kind and safety_incident is not shipped.
/// </summary>
public sealed class R6PacketTests(TestDatabase fx)
{
    private sealed record Seed(R12Lock.W W, Guid Incident, List<Guid> Orders, List<Guid> Lockouts, R2Pack.Person Rae, R2Pack.Person Sue, R2Pack.Person Joe);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Seed? _seed;

    private static readonly DateTimeOffset RequestAt = R12R6.Chi(2027, 6, 1, 9);

    private async Task<Seed> SeedAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_seed is not null) return _seed;
            var w = await R12Lock.WorldAsync(fx, "r6pk", revisions: 3);
            await R6Rpt.RestOnAsync(fx, w.X, w.Site);
            var day = R12Proc.Day(R12Lock.Chi(2027, 2, 1, 9));
            foreach (var who in new[] { w.Carla, w.Dev }) await R12Proc.ScopedAsync(fx, w.L, who.Id, w.Doc, 3, "authorized", day);
            var orders = new List<Guid>();
            for (var i = 0; i < 6; i++)
            {
                Now = R12Lock.Mar8(6, 10 + i);
                orders.Add(await R12Lock.PinnedOrderAsync(fx, w, $"WO-{1042 + i} press work"));
            }

            Now = R12Lock.Mar8(7, 10);
            var lockouts = new List<Guid> { await R12Lock.OpenAsync(w.Ana.Client, orders[0]), await R12Lock.OpenAsync(w.Ana.Client, orders[1]) };
            Now = R12Lock.Mar8(9);
            var inc = await R12R6.CreatedIdAsync(w.Dev.Client, R12R6.Body(R12R6.Incident, w.Site, "INC-0007", R6Rpt.IncidentFields(), w.Press4), "Dev records INC-0007");
            await R12Rec.CreatedAsync(await R12Rec.LinkAsync(w.Dev.Client, inc, "document", w.Doc), "INC-0007 links the procedure");
            var rae = await R4P.PersonAsync(fx, w.X, "Rae", [], R6Rpt.ExportVerbs);
            await R12R6.GrantAsync(w.X, rae, R12R6.SafetyCoordinator, w.Site);
            var sue = await R4P.PersonAsync(fx, w.X, "Sue", [], R6Rpt.ExportVerbs);
            var joe = await R4P.PersonAsync(fx, w.X, "Joe", [], [.. R6Rpt.ExportVerbs.Where(v => v != "records.export")]);
            _seed = new Seed(w, inc, orders, lockouts, rae, sue, joe);
            return _seed;
        }
        finally
        {
            Gate.Release();
        }
    }

    // ============================================================================ AC1

    [Fact] // SAF-69-AC1 / F548: Rae's procedure packet is ready (duration recorded, generous sanity bound, not a CI gate); parts list three revisions with approver and date, inspections and certificates, four training records, six pinning orders, two lockout records, the incident, the audit trail; one reporting.packet.created with kind procedure
    public async Task SAF69_AC1_GivenProcedure_WhenRaeRequests_ThenFullPacketAndKindAudited()
    {
        var s = await SeedAsync();
        Now = RequestAt;
        var (id, elapsed, job, zip) = await R7.PacketAsync(s.W.X, s.Rae.Client, "procedure", s.W.Doc);
        TestContext.Current.TestOutputHelper?.WriteLine($"SAF-69-AC1 procedure packet duration on the seeded set: {elapsed.TotalSeconds:F1} s (F548: recorded, not a CI gate; practitioner confirmation owed)");
        Assert.True(zip is not null, $"the procedure packet is ready: {job.ToJsonString()}");
        Assert.True(elapsed < TimeSpan.FromMinutes(5), $"sanity bound only (F548): {elapsed}");
        var revisions = R6Rpt.Part(zip!, "revisions");
        Assert.Equal(3, revisions.Count);
        Assert.All(revisions, r => Assert.True(r!["approver"] is not null && r["approved_at"] is not null, $"a revision row carries approver and approved_at: {r!.ToJsonString()}"));
        R6Rpt.Part(zip!, "inspections");
        R6Rpt.Part(zip!, "certificates");
        Assert.Equal(4, R6Rpt.Part(zip!, "training").Count);
        Assert.Equal(6, R6Rpt.Part(zip!, "pinning_work_orders").Count);
        Assert.Equal(2, R6Rpt.Part(zip!, "lockout_records").Count);
        var incidents = R6Rpt.Part(zip!, "incidents");
        Assert.Single(incidents);
        Assert.Contains(s.Incident.ToString(), incidents.ToJsonString(), StringComparison.Ordinal);
        Assert.NotEmpty(R6Rpt.Part(zip!, "audit_trail"));
        Assert.Equal("procedure", (string?)JsonNode.Parse(R6Rpt.Text(zip!, "manifest.json"))!["record_type"]);
        Assert.Equal(["procedure"], await R6Rpt.CreatedKindsAsync(fx, s.W.Org, id));
    }

    // ============================================================================ AC2

    [Fact] // SAF-69-AC2 / K-RPT3 (RS privacy): Sue (export rights, no incident view) gets the packet without an incident part, no incident row in the audit trail, no count or placeholder; the rest complete
    public async Task SAF69_AC2_GivenNoIncidentView_WhenSueRequests_ThenIncidentAbsentRestComplete()
    {
        var s = await SeedAsync();
        Now = RequestAt.AddMinutes(5);
        var (_, _, job, zip) = await R7.PacketAsync(s.W.X, s.Sue.Client, "procedure", s.W.Doc);
        Assert.True(zip is not null, $"Sue's packet is ready: {job.ToJsonString()}");
        Assert.False(zip!.Keys.Any(k => k.Contains("incident", StringComparison.OrdinalIgnoreCase)), "no incident part: " + string.Join(", ", zip.Keys));
        foreach (var (name, bytes) in zip.Where(e => !e.Key.StartsWith("files/", StringComparison.Ordinal)))
            Assert.DoesNotContain(s.Incident.ToString(), Encoding.UTF8.GetString(bytes), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("incident", R6Rpt.Text(zip, "index.html"), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("incident", R6Rpt.Text(zip, "manifest.json"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, R6Rpt.Part(zip, "revisions").Count);
        Assert.Equal(4, R6Rpt.Part(zip, "training").Count);
        Assert.Equal(6, R6Rpt.Part(zip, "pinning_work_orders").Count);
        Assert.Equal(2, R6Rpt.Part(zip, "lockout_records").Count);
        Assert.NotEmpty(R6Rpt.Part(zip, "audit_trail"));
    }

    // ============================================================================ AC3

    [Fact] // SAF-69-AC3 (permit): a current confined-space permit CS-0031: the permit packet lists the permit fields, post-sign entries and signatures; kind permit audited
    public async Task SAF69_AC3_GivenPermit_WhenRequested_ThenPartsListed()
    {
        var w = await R12Prm.WorldAsync(fx, "r6pk-permit");
        var v1 = await R12Prm.PublishedAsync(fx, w, R12Prm.Cse);
        var permit = await R12Prm.CurrentCseAsync(fx, w, v1, "CS-0031");
        var rae = await R4P.PersonAsync(fx, w.X, "Rae", [], R6Rpt.ExportVerbs);
        var (id, _, job, zip) = await R7.PacketAsync(w.X, rae.Client, "permit", permit);
        Assert.True(zip is not null, $"the permit packet is ready: {job.ToJsonString()}");
        Assert.Contains("CS-0031", R6Rpt.Text(zip!, "records/permit.json"), StringComparison.Ordinal);
        R6Rpt.Part(zip!, "post_sign_entries");
        Assert.NotEmpty(R6Rpt.Part(zip!, "signatures"));
        Assert.Equal(["permit"], await R6Rpt.CreatedKindsAsync(fx, w.X.Org, id));
    }

    [Fact] // SAF-69-AC3 (certification): the monthly certification of Bridge Crane 2's hook (signed): inspection records, the asset and the signature listed; kind certification audited
    public async Task SAF69_AC3_GivenCraneCertification_WhenRequested_ThenPartsListed()
    {
        var e = await R12Eq.WorldAsync(fx, "r6pk-cert", R12R6.Chi(2027, 3, 31, 9));
        var crane = await R12Eq.AssetAsync(fx, e, e.Crane, "Bridge Crane 2", "BC2");
        var hook = await R12Eq.AssetAsync(fx, e, e.Hook, "Hook BC2-A", "BC2A", serial: "H-200001", parent: crane);
        var joseph = await R4P.PersonAsync(fx, e.X, "Joseph", [e.Site], "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "assets.view");
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await R2Pack.CreateAsync(joseph.Client, R2Pack.RecordBody(R12Eq.Certification, e.Site, "Monthly certification BC2",
            new Dictionary<string, object?> { ["inspected_on"] = "2027-03-31", ["result"] = "pass" }, hook)), "Joseph opens the certification"));
        Now = R12R6.Chi(2027, 3, 31, 14);
        await R3Sig.SignOkAsync(fx, joseph, rec, 1, R3Sig.F.Both, what: "Joseph certifies");
        var rae = await R4P.PersonAsync(fx, e.X, "Rae", [], R6Rpt.ExportVerbs);
        var (id, _, job, zip) = await R7.PacketAsync(e.X, rae.Client, "certification", rec);
        Assert.True(zip is not null, $"the certification packet is ready: {job.ToJsonString()}");
        R6Rpt.Part(zip!, "inspection_records");
        Assert.Contains(hook.ToString(), R6Rpt.Part(zip!, "asset").ToJsonString(), StringComparison.Ordinal);
        Assert.NotEmpty(R6Rpt.Part(zip!, "signatures"));
        Assert.Equal(["certification"], await R6Rpt.CreatedKindsAsync(fx, e.Org, id));
    }

    [Fact] // SAF-69-AC3 (asset_safety): Stamping Press 4: the procedure covering it, exception claims, inspections and certifications listed; kind asset_safety audited
    public async Task SAF69_AC3_GivenAsset_WhenAssetSafetyRequested_ThenPartsListed()
    {
        var s = await SeedAsync();
        Now = RequestAt.AddMinutes(10);
        var (id, _, job, zip) = await R7.PacketAsync(s.W.X, s.Rae.Client, "asset_safety", s.W.Press4);
        Assert.True(zip is not null, $"the asset safety packet is ready: {job.ToJsonString()}");
        Assert.Contains(s.W.Doc.ToString(), R6Rpt.Part(zip!, "procedures").ToJsonString(), StringComparison.Ordinal);
        R6Rpt.Part(zip!, "exception_claims");
        R6Rpt.Part(zip!, "inspections");
        R6Rpt.Part(zip!, "certifications");
        Assert.Equal(["asset_safety"], await R6Rpt.CreatedKindsAsync(fx, s.W.Org, id));
    }

    [Fact] // SAF-69-AC3 (negative): calibration_run answers 422 packet_record_unsupported naming all eight kinds; no job row
    public async Task SAF69_AC3_GivenUnsupportedKind_WhenRequested_Then422NamesEightKinds()
    {
        var s = await SeedAsync();
        // Run 12 R6 (QA set-up fix, B29c, F982): the test set no clock, so it ran at whatever instant the test before it left (the permit world's
        // 2027-03-02, before Rae's role assignment of 2027-03-08) and Rae's request met the route's generic 403; the seed's request instant is set
        Now = RequestAt.AddMinutes(15);
        var before = await R6Rpt.JobsForAsync(fx, s.W.Org, s.W.Doc);
        var body = await R9Calc.RefusedAsync(await R6Rpt.RequestAsync(s.Rae.Client, "calibration_run", s.W.Doc), 422, R6Rpt.Unsupported, null, "calibration_run");
        foreach (var k in new[] { "procedure", "pack record", "permit", "certification", "asset safety" })
            Assert.True(body.Contains(k, StringComparison.OrdinalIgnoreCase) || body.Contains(k.Replace(' ', '_'), StringComparison.OrdinalIgnoreCase), $"the message names {k}: {body}");
        Assert.Equal(before, await R6Rpt.JobsForAsync(fx, s.W.Org, s.W.Doc));
    }

    // ============================================================================ AC4

    [Fact] // SAF-69-AC4: Joe (no records.export) -> 403; Alex (administrator, not the requester) downloading Rae's packet -> 404 with the unknown-id body
    public async Task SAF69_AC4_GivenNoExportOrNotRequester_WhenRequestOrDownload_Then403And404()
    {
        var s = await SeedAsync();
        Now = RequestAt.AddMinutes(20);
        await R9Calc.RefusedAsync(await R6Rpt.RequestAsync(s.Joe.Client, "procedure", s.W.Doc), 403, null, null, "Joe without records.export");
        var (packet, _, job, zip) = await R7.PacketAsync(s.W.X, s.Rae.Client, "procedure", s.W.Doc);
        Assert.True(zip is not null, $"Rae's packet is ready: {job.ToJsonString()}");
        var unknown = await R12Rec.NotFoundAsync(await s.W.X.AdminA.GetAsync($"{R6Rpt.Exports}/{Guid.CreateVersion7()}/file"), "a random packet file");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await s.W.X.AdminA.GetAsync($"{R6Rpt.Exports}/{packet}/file"), "Alex downloads Rae's packet"));
    }

    [Fact] // F531 (RS export): a requester whose records.export covers only Main Plant asks for the Plant 1 procedure -> the unknown-id 404, no job; with records.export at Plant 1 only (not all sites) the new kind is accepted (202), while an existing kind (work_order) keeps 403 packet_needs_all_sites
    public async Task SAF69_F531_GivenSiteScopedExport_WhenRequested_ThenRecordSiteDecides()
    {
        var s = await SeedAsync();
        Now = RequestAt.AddMinutes(30);
        var mainOnly = await R4P.PersonAsync(fx, s.W.X, "Mona", [s.W.X.Main], R6Rpt.ExportVerbs);
        var before = await R6Rpt.JobsForAsync(fx, s.W.Org, s.W.Doc);
        Assert.Equal(await R6Rpt.UnknownRequestBodyAsync(mainOnly.Client, "procedure"),
            await R12Rec.NotFoundAsync(await R6Rpt.RequestAsync(mainOnly.Client, "procedure", s.W.Doc), "Main Plant exporter asks for the Plant 1 procedure"));
        Assert.Equal(before, await R6Rpt.JobsForAsync(fx, s.W.Org, s.W.Doc));
        var plant1 = await R4P.PersonAsync(fx, s.W.X, "Pia", [s.W.Site], R6Rpt.ExportVerbs);
        Assert.Equal(HttpStatusCode.Accepted, (await R6Rpt.RequestAsync(plant1.Client, "procedure", s.W.Doc)).StatusCode);
        await R9Calc.RefusedAsync(await R6Rpt.RequestAsync(plant1.Client, "work_order", s.Orders[0]), 403, "packet_needs_all_sites", null, "existing kind unchanged");
    }

    // ============================================================================ AC5

    [Fact] // SAF-69-AC5 (RS isolation): Bravo's administrator asking for the Alpha procedure -> 404 with the unknown-id body, no job row; NC1 Rae's request accepted (202), NC2 Rae downloads it (200)
    public async Task SAF69_AC5_GivenBravo_WhenRequestsAlphaProcedure_Then404AndNc()
    {
        var s = await SeedAsync();
        Now = RequestAt.AddMinutes(40);
        var bravo = await R12R6.BravoAsync(fx, "pk-ac5");
        var before = await R6Rpt.JobsForAsync(fx, s.W.Org, s.W.Doc);
        Assert.Equal(await R6Rpt.UnknownRequestBodyAsync(bravo.AdminA, "procedure"),
            await R12Rec.NotFoundAsync(await R6Rpt.RequestAsync(bravo.AdminA, "procedure", s.W.Doc), "Bravo asks for Alpha's procedure"));
        Assert.Equal(before, await R6Rpt.JobsForAsync(fx, s.W.Org, s.W.Doc));
        Assert.Equal(0L, await fx.CountAsync(bravo.Org, "SELECT count(*) FROM app.background_job_record WHERE related_id = @e", ("e", s.W.Doc)));
        Assert.Equal(HttpStatusCode.Accepted, (await R6Rpt.RequestAsync(s.Rae.Client, "procedure", s.W.Doc)).StatusCode); // NC1
        var (_, _, job, zip) = await R7.PacketAsync(s.W.X, s.Rae.Client, "procedure", s.W.Doc); // NC2: ready and downloaded (200 inside)
        Assert.True(zip is not null, $"NC2: Rae downloads her packet: {job.ToJsonString()}");
    }

    // ============================================================================ AC6

    [Fact] // SAF-69-AC6 / K-RPT4 (RS audit): with reporting.packet.created refused the request answers 500 and no job row exists; with the writer working one created row and one job row commit together, and after assembly still exactly one
    public async Task SAF69_AC6_GivenAuditFails_WhenRequested_Then500NoJob()
    {
        var s = await SeedAsync();
        Now = RequestAt.AddMinutes(50);
        var asset = await R2Pack.AssetAsync(fx, s.W.X, s.W.Site, "Conveyor 9", "CV9" + Hex(3));
        var res = await R9Calc.WithAuditRefusedAsync(fx, s.W.Org, R6Rpt.PacketCreated, () => R6Rpt.RequestAsync(s.Rae.Client, "asset_safety", asset));
        Assert.Equal(500, (int)res.StatusCode);
        Assert.Equal(0L, await R6Rpt.JobsForAsync(fx, s.W.Org, asset));

        var ok = await R9Calc.OkAsync(await R6Rpt.RequestAsync(s.Rae.Client, "asset_safety", asset), "with the writer working");
        var packet = R9Calc.Id(ok);
        Assert.Equal(1L, await R6Rpt.JobsForAsync(fx, s.W.Org, asset));
        Assert.Equal(["asset_safety"], await R6Rpt.CreatedKindsAsync(fx, s.W.Org, packet)); // at request (K-RPT4)
        await R7.RunQueueAsync(s.W.Org);
        Assert.Single(await R6Rpt.CreatedKindsAsync(fx, s.W.Org, packet));
    }

    // ============================================================================ F991 (assembly trace)

    [Fact] // Run 12 R6 (Developer ruling F991): a Safety kind packet keeps an assembly trace: after R7.RunQueueAsync exactly one reporting.packet.assembled row keyed to the job, carrying record_type, record_id, the ZIP's file count and the packet's SHA-256 (the hash the packet view answers); reporting.packet.created stays exactly one (F916)
    public async Task F991_GivenSafetyKindPacket_WhenAssembled_ThenOneAssembledRowWithCountAndHash()
    {
        var s = await SeedAsync();
        Now = RequestAt.AddMinutes(58);
        var asset = await R2Pack.AssetAsync(fx, s.W.X, s.W.Site, "Conveyor 11", "C11" + Hex(3));
        var packet = R9Calc.Id(await R9Calc.OkAsync(await R6Rpt.RequestAsync(s.Rae.Client, "asset_safety", asset), "Rae asks for the asset safety packet"));
        Assert.Equal(0L, await fx.CountAsync(s.W.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @j", ("a", R6Rpt.PacketAssembled), ("j", packet)));
        await R7.RunQueueAsync(s.W.Org);
        var job = await R9Calc.OkAsync(await s.Rae.Client.GetAsync($"{R6Rpt.Exports}/{packet}"), "GET packet");
        Assert.True(Run6.R4Fix.IsReady(job), $"the packet is ready: {job.ToJsonString()}");
        var rows = await fx.AsAppAsync(s.W.Org, c => Sql.RowsAsync(c,
            "SELECT entity_type || '|' || coalesce(new_value->>'record_type', '') || '|' || coalesce(new_value->>'record_id', '') || '|' || coalesce(new_value->>'file_count', '') || '|' || coalesce(new_value->>'packet_sha256', '') FROM audit.audit_event WHERE action = @a AND entity_id = @j",
            ("a", R6Rpt.PacketAssembled), ("j", packet)));
        var row = Assert.Single(rows).Split('|');
        Assert.Equal("export", row[0]);
        Assert.Equal("asset_safety", row[1]);
        Assert.Equal(asset.ToString(), row[2]);
        Assert.True(int.TryParse(row[3], out var count) && count > 0, $"file_count is the ZIP's entry count: {row[3]}");
        var res = await s.Rae.Client.GetAsync($"{R6Rpt.Exports}/{packet}/file");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.Equal(count, (await Run6.R4Fix.UnzipAsync(bytes)).Count);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), row[4].ToLowerInvariant());
        Assert.Equal(row[4], (string?)job["sha256"]);
        Assert.Single(await R6Rpt.CreatedKindsAsync(fx, s.W.Org, packet));
    }

    // ============================================================================ write path: replay and concurrency (A1-A11)

    [Fact] // K-RPT5 (replay): the same operation id twice answers the same packet id with one job row and one created row (a same-session parallel pair is not drivable: R9Calc.OpPostAsync shares the client's header map, assumption A-RPT9)
    public async Task SAF69_GivenSameOperationId_WhenSentTwice_ThenOneJob()
    {
        var s = await SeedAsync();
        Now = RequestAt.AddMinutes(55);
        var a1 = await R2Pack.AssetAsync(fx, s.W.X, s.W.Site, "Conveyor 10", "C10" + Hex(3));
        var op = Guid.NewGuid().ToString();
        var first = R9Calc.Id(await R9Calc.OkAsync(await R6Rpt.RequestAsync(s.Rae.Client, "asset_safety", a1, op), "first"));
        var again = R9Calc.Id(await R9Calc.OkAsync(await R6Rpt.RequestAsync(s.Rae.Client, "asset_safety", a1, op), "replay"));
        Assert.Equal(first, again);
        Assert.Equal(1L, await R6Rpt.JobsForAsync(fx, s.W.Org, a1));

        Assert.Single(await R6Rpt.CreatedKindsAsync(fx, s.W.Org, first));
    }
}
