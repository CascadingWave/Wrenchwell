using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R5, REF-56 (red first, PARTIAL; RR21, RR16; spec 3.7, 4, 5): the EPA data package (packet kind data_package: index.html,
/// package.json, package.csv in a ZIP, no PDF) and the epa_submission record. QA seams beyond the R14R5 header: (P1) the source record is R4's
/// refrigerant_extension_request (R14R4.RequestOkAsync) whose R5 layout version carries epa_package {by_rule_set {84_106 {fields[{order, label,
/// source_field, citation}], channel_default}, 82_157 {...}}} and an official slot (slot 1) signed by the assigned authorized official (REF-57);
/// the field count of AC1 is read from the shipped content, never typed. (P2) package.json is {fields:[{order, label, value}], channel,
/// ruleSet, ...}; a missing value reads "not recorded" in every file. (P3) the hidden link field of AC6 is the request's 'exceedance' field
/// hidden by a field visibility rule naming no role (the CSE-13 pattern); the exceedance id must not appear in any of the three files.
/// (P4) the submission fields are the spec 2.4 codes; submission_copy is an app.document id (R14R2.DocumentAsync); the recorder signs slot 1.
/// (P5) "submitted_on in the future" is 422 with occurrence_in_future (entry) or the on-disk occurrence_future_time (spec-accuracy finding).
/// </summary>
public sealed class RefrigerantR5Ref56Tests(TestDatabase fx)
{
    private sealed record Pk(Chain C, R2Pack.Person Marcus, R2Pack.Person Official, Guid Request);

    private static readonly string[] ExportVerbs =
        ["refrigerant.view", "refrigerant.create", "refrigerant.edit", "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "records.export", "reports.export",
         "reports.view", "assets.view", "documents.view", "documents.create"];

    /// <summary>The R4 chain, a components request by Dana (reasons carry a formula-looking text), signed by the official (P1) unless <paramref name="sign"/> is false.</summary>
    private async Task<Pk> PackWorldAsync(string key, bool sign = true, bool alsoPlant2 = false)
    {
        var c = await ChainWorldAsync(fx, "56" + key, alsoPlant2: alsoPlant2);
        var marcus = await WithVerbsAsync(fx, c.L.W, "MarcusE", [c.L.W.Plant1], ExportVerbs);
        var official = await OfficialAsync(fx, c.L);
        Now = T(Date(3, 10), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, Components, Date(5, 30));
        await R9Calc.OkAsync(await R2Pack.PatchAsync(c.L.Dana, req, new Dictionary<string, object?> { ["reasons"] = "=SUM(A1:A2) compressor valve plate on back order" },
            R2Pack.RowVersion(await R2Pack.GetAsync(c.L.Dana, req))), "the reasons with a formula-looking text");
        if (sign) await SignRecOkAsync(fx, official, req, 1, "the official signs the request");
        return new Pk(c, marcus, official, req);
    }

    private static JsonObject[] PackageFields(string ruleSet)
    {
        var layout = Items(HvacRoot(), "record_layouts").Where(x => (string?)x["record_type_code"] == RequestType && x["epa_package"] is JsonObject)
            .OrderByDescending(x => (int?)x["layout_version"] ?? 0).FirstOrDefault();
        Assert.True(layout is not null, "P1: the shipped refrigerant_extension_request layout has an epa_package version");
        var set = layout!["epa_package"]?["by_rule_set"]?[ruleSet] as JsonObject;
        Assert.True(set?["fields"] is JsonArray, $"P1: epa_package.by_rule_set.{ruleSet}.fields exists");
        return [.. ((JsonArray)set!["fields"]!).OfType<JsonObject>().OrderBy(f => (int?)f["order"] ?? 0)];
    }

    private static string Part(Dictionary<string, byte[]> zip, string name)
    {
        Assert.True(zip.ContainsKey(name), $"RR21: the ZIP holds {name}: {string.Join(", ", zip.Keys)}");
        return Encoding.UTF8.GetString(zip[name]);
    }

    private static async Task<Dictionary<string, byte[]>> ZipOkAsync(Guid org, ApiClient c, Guid record)
    {
        var (_, job, zip) = await PackageZipAsync(org, c, record);
        Assert.True(zip is not null, "the data package got ready: " + job.ToJsonString());
        return zip!;
    }

    private static Dictionary<string, object?> SubmissionFields(Guid source, DateOnly submittedOn, Guid? copy, string reference = "R-4471") => new()
    {
        ["notice_kind"] = "extension_request", ["source_record"] = source.ToString(), ["submitted_on"] = Ds(submittedOn), ["submitted_by"] = "Marcus Bell",
        ["channel"] = "platform", ["where_text"] = "EPA reporting platform", ["epa_reference"] = reference, ["submission_copy"] = copy?.ToString(),
    };

    [Fact] // REF-56-AC1: a signed extension request on the 84.106 set whose epa_package lists N fields (one empty): index.html lists them in order with the empty one "not recorded", package.json and package.csv carry the same rows, reporting.packet.created records kind data_package, the record id and the file hash
    public async Task REF56_AC1_GivenSignedRequest_WhenPackaged_ThenEveryFieldInOrder()
    {
        var p = await PackWorldAsync("a1");
        var fields = PackageFields("84_106");
        Now = T(Date(3, 11), 9);
        var zip = await ZipOkAsync(p.C.L.Org, p.Marcus.Client, p.Request);
        var html = Part(zip, "index.html");
        var labels = fields.Select(f => (string)f["label"]!).ToArray();
        var at = labels.Select(lb => html.IndexOf(lb, StringComparison.Ordinal)).ToArray();
        Assert.All(at, i => Assert.True(i >= 0, "every content label is in index.html"));
        Assert.Equal(at.OrderBy(i => i), at);
        Assert.Contains("not recorded", html, StringComparison.Ordinal);
        var json = JsonNode.Parse(Part(zip, "package.json"));
        Assert.Equal(fields.Length, (json?["fields"] as JsonArray)?.Count);
        var csv = Part(zip, "package.csv");
        Assert.All(labels, lb => Assert.Contains(lb, csv, StringComparison.Ordinal));
        var audit = await AuditTextAsync(fx, p.C.L.Org, PacketCreated);
        Assert.Contains(DataPackage, audit, StringComparison.Ordinal);
        Assert.Contains(p.Request.ToString(), audit, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("hash", audit, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // REF-56-AC2: the ZIP holds exactly index.html, package.json, package.csv (no PDF); a cell beginning with = is neutralized in the CSV; the footer reads "not a filing, not certified"
    public async Task REF56_AC2_GivenPackage_WhenOpened_ThenThreeFilesNoPdfNeutralized()
    {
        var p = await PackWorldAsync("a2");
        Now = T(Date(3, 11), 9);
        var zip = await ZipOkAsync(p.C.L.Org, p.Marcus.Client, p.Request);
        Assert.Equal(["index.html", "package.csv", "package.json"], zip.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(zip.Keys, k => k.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));
        var csv = Part(zip, "package.csv");
        Assert.Contains("SUM(A1:A2)", csv, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"(^|[,""\n])=SUM", RegexOptions.Multiline), csv);
        Assert.Contains("not a filing, not certified", Part(zip, "index.html"), StringComparison.Ordinal);
    }

    [Fact] // REF-56-AC3: Marcus records an epa_submission (submitted 14 Jun, platform, R-4471, copy attached) and signs as recorder: locked; an edit is 409 record_locked; an addendum "reference mistyped" keeps the original; an epa_response entry on 1 Jul appends; records.epasubmission.recorded once
    public async Task REF56_AC3_GivenSubmission_WhenSigned_ThenLockedAddendaAndResponses()
    {
        var p = await PackWorldAsync("a3");
        var copy = await DocumentAsync(fx, p.C.L.W, p.C.L.A, "EPA submission confirmation");
        Now = T(Date(6, 15), 9);
        var sub = await NewRecOkAsync(p.Marcus.Client, SubmissionType, p.C.L.W.Plant1, p.C.L.A, SubmissionFields(p.Request, Date(6, 14), copy), "the submission draft");
        await SignRecOkAsync(fx, p.Marcus, sub, 1, "Marcus signs as recorder");
        Assert.Equal(1L, await LockedAsync(fx, p.C.L.Org, sub));
        var rv = R2Pack.RowVersion(await R2Pack.GetAsync(p.Marcus.Client, sub));
        await IsCodeAsync(await R2Pack.PatchAsync(p.Marcus.Client, sub, new Dictionary<string, object?> { ["epa_reference"] = "R-4471A" }, rv), 409, R12Rec.RecordLocked, "edit after lock");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(p.Marcus.Client, sub, "epa_reference", "R-4471A", "reference mistyped"), "the addendum");
        Assert.Equal("R-4471", await FieldAsync(fx, p.C.L.Org, sub, "epa_reference"));
        var reply = await DocumentAsync(fx, p.C.L.W, p.C.L.A, "EPA reply letter");
        Now = T(Date(7, 1), 9);
        await R12Rec.CreatedAsync(await R12Rec.EntryAsync(p.Marcus.Client, sub, R12Rec.EntryBody("epa_response", new() { ["reason"] = "EPA acknowledged receipt", ["document_id"] = reply.ToString() }, T(Date(7, 1), 9))),
            "the epa_response entry");
        Assert.Single(await EntryRowsAsync(fx, p.C.L.Org, sub, "epa_response"));
        Assert.Equal(1L, await AuditAsync(fx, p.C.L.Org, SubmissionRecorded5));
    }

    [Fact] // REF-56-AC4: a draft without the copy is 422 required_field (submission_copy); a future submitted_on is 422 occurrence_in_future; submitted 4 days after the request clock due is accepted with within_request_clock false and no date moves
    public async Task REF56_AC4_GivenMissingCopyFutureAndLate_WhenSigned_ThenRefusedOrNoted()
    {
        var p = await PackWorldAsync("a4");
        var window = (await ClocksAsync(fx, p.C.L.Org)).First(k => k.Code == ExtensionRequest);
        var due = DateOnly.Parse(window.Due, System.Globalization.CultureInfo.InvariantCulture);
        Now = T(due.AddDays(5), 9);
        var noCopy = await NewRecOkAsync(p.Marcus.Client, SubmissionType, p.C.L.W.Plant1, p.C.L.A, SubmissionFields(p.Request, due.AddDays(4), null));
        var res = await SignRecAsync(fx, p.Marcus, noCopy);
        await IsCodeAsync(res, 422, RequiredField, "no submission copy");
        Assert.Contains("submission_copy", await BodyAsync(res), StringComparison.Ordinal);
        var copy = await DocumentAsync(fx, p.C.L.W, p.C.L.A, "EPA submission confirmation");
        var future = await NewRecOkAsync(p.Marcus.Client, SubmissionType, p.C.L.W.Plant1, p.C.L.A, SubmissionFields(p.Request, due.AddDays(9), copy));
        var fres = await SignRecAsync(fx, p.Marcus, future);
        var ftext = await BodyAsync(fres);
        Assert.True((int)fres.StatusCode == 422 && (ftext.Contains("occurrence_in_future", StringComparison.Ordinal) || ftext.Contains(FutureTime, StringComparison.Ordinal)),
            $"P5: a future submitted_on is 422 occurrence_in_future: {(int)fres.StatusCode} {ftext}");
        var dues = (await ClocksAsync(fx, p.C.L.Org)).Select(k => k.Id + k.Due).ToList();
        var late = await NewRecOkAsync(p.Marcus.Client, SubmissionType, p.C.L.W.Plant1, p.C.L.A, SubmissionFields(p.Request, due.AddDays(4), copy));
        await SignRecOkAsync(fx, p.Marcus, late, 1, "the late submission is accepted");
        Assert.Equal("false", await FieldAsync(fx, p.C.L.Org, late, "within_request_clock"));
        Assert.Equal(dues, (await ClocksAsync(fx, p.C.L.Org)).Select(k => k.Id + k.Due).ToList());
        Assert.Equal(0L, await LockedAsync(fx, p.C.L.Org, noCopy));
    }

    [Fact] // REF-56-AC5: an unsigned relief request carries the banner "not signed by the authorized official"; an 84.106 and an 82.157 request each use their own field list and default channel (platform versus email); a record without an epa_package layout is 422 no_epa_package_layout
    public async Task REF56_AC5_GivenDraftAndRuleSets_WhenPackaged_ThenBannerAndOwnContent()
    {
        var p = await PackWorldAsync("a5");
        var plan = await NewRecOkAsync(p.C.L.Dana, PlanType, p.C.L.W.Plant1, p.C.L.A, PlanFields(p.C.Record, p.C.L.A, p.Official.Id, required: Date(3, 12)), "the plan draft");
        var relief = await NewRecOkAsync(p.C.L.Dana, ReliefType, p.C.L.W.Plant1, p.C.L.A, new Dictionary<string, object?>
        {
            ["plan_record"] = plan.ToString(), ["appliance"] = p.C.L.A.ToString(), ["authorized_official"] = p.Official.Id.ToString(), ["signature_mode"] = "in_product",
        }, "the relief request draft");
        Now = T(Date(3, 13), 9);
        Assert.Contains("not signed by the authorized official", Part(await ZipOkAsync(p.C.L.Org, p.Marcus.Client, relief), "index.html"), StringComparison.Ordinal);

        var z84 = JsonNode.Parse(Part(await ZipOkAsync(p.C.L.Org, p.Marcus.Client, p.Request), "package.json"));
        Assert.Equal("platform", R9Calc.S(z84, "channel"));
        Assert.Equal(PackageFields("84_106").Length, (z84?["fields"] as JsonArray)?.Count);

        var l82 = await WorldR4Async(fx, "56a5b", ruleSet: "rule_82_157");
        var ex82Tx = await PostExceedingAsync(l82, Date(3, 1));
        _ = ex82Tx;
        var ex82 = await OneExAsync(fx, l82.Org, l82.A);
        var off82 = await OfficialAsync(fx, l82);
        var m82 = await WithVerbsAsync(fx, l82.W, "MarcusE", [l82.W.Plant1], ExportVerbs);
        Now = T(Date(3, 10), 9);
        var req82 = await RequestOkAsync(l82.Dana, ex82, Components, Date(5, 30));
        await SignRecOkAsync(fx, off82, req82, 1, "the official signs the 82 request");
        var z82 = JsonNode.Parse(Part(await ZipOkAsync(l82.Org, m82.Client, req82), "package.json"));
        Assert.Equal("email", R9Calc.S(z82, "channel"));
        Assert.Equal(PackageFields("82_157").Length, (z82?["fields"] as JsonArray)?.Count);

        var tanya = await TanyaAsync(fx, p.C.L);
        var insp = await InspectionDraftAsync(tanya.Client, p.C.L.W.Plant1, p.C.L.A, tanya.Id, Date(3, 12));
        await IsCodeAsync(await PackageAsync(p.Marcus.Client, insp), 422, NoEpaLayout, "a record type without epa_package");
    }

    [Fact] // REF-56-AC6: a user without records.export is 403; Bravo's administrator and a Plant 2-only exporter get the 404 of a missing id; the hidden link field is masked in all three files; NC1 Marcus requests (200), NC2 Marcus records a submission (201)
    public async Task REF56_AC6_GivenNoVerbOtherOrgAndHiddenField_WhenPackaged_ThenRefusedAndMasked()
    {
        var p = await PackWorldAsync("a6", alsoPlant2: true);
        var noExport = await WithVerbsAsync(fx, p.C.L.W, "NoExport", [p.C.L.W.Plant1], "refrigerant.view", "pack_records.view", "reports.export", "reports.view");
        Is(await PackageAsync(noExport.Client, p.Request), HttpStatusCode.Forbidden, "no records.export");
        var bravo = await BravoWorldAsync(fx, "56a6");
        var p2 = await WithVerbsAsync(fx, p.C.L.W, "Exporter2", [p.C.L.W.Plant2], ExportVerbs);
        foreach (var (who, c) in new[] { ("Bravo", bravo.Dana), ("Plant 2 only", p2.Client) })
            await SameNotFoundAsync(() => PackageAsync(c, Guid.CreateVersion7()), () => PackageAsync(c, p.Request), $"{who} packages Alpha's request");

        await R4P.RuleOkAsync(p.C.L.Dana, "field", RequestType, "exceedance", null, "hide");
        Now = T(Date(3, 11), 9);
        var zip = await ZipOkAsync(p.C.L.Org, p.Marcus.Client, p.Request); // NC1
        foreach (var name in new[] { "index.html", "package.json", "package.csv" })
            Assert.DoesNotContain(p.C.Record.ToString(), Part(zip, name), StringComparison.OrdinalIgnoreCase);

        var copy = await DocumentAsync(fx, p.C.L.W, p.C.L.A, "EPA submission confirmation");
        await R12Rec.CreatedAsync(await NewRecAsync(p.Marcus.Client, SubmissionType, p.C.L.W.Plant1, p.C.L.A, SubmissionFields(p.Request, Date(3, 11), copy)), "NC2: Marcus records a submission");
    }

    [Fact] // REF-56-AC7: five package requests with one client operation key return one packet (replays return the first); with reporting.packet.created refused the request leaves no packet
    public async Task REF56_AC7_GivenReplayAndFailingAudit_WhenRequested_ThenOnePacketOrNone()
    {
        var p = await PackWorldAsync("a7");
        Now = T(Date(3, 11), 9);
        var op = Guid.CreateVersion7().ToString();
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++) ids.Add(R9Calc.Id(await R9Calc.OkAsync(await PackageAsync(p.Marcus.Client, p.Request, op), $"request {i + 1}")));
        Assert.Single(ids.Distinct());
        Assert.Equal(1L, await AuditNamingAsync5(fx, p.C.L.Org, PacketCreated, p.Request));

        var q = await PackWorldAsync("a7f");
        Now = T(Date(3, 11), 9);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, q.C.L.Org, PacketCreated, () => PackageAsync(q.Marcus.Client, q.Request));
        Assert.False(failed.IsSuccessStatusCode, $"the request fails with its packet row refused: {(int)failed.StatusCode}");
        Assert.Empty(await R9Calc.ListAsync(q.Marcus.Client, R2Pack.Exports));
    }
}
