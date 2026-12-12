using System.Net;
using System.Text;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster I item 1 (QA29, red first; head 0f57d467): work\fixitems_r6b.txt item 1 (MEDIUM Confirmed, SECURITY, RS incident
/// privacy, export). The Safety packet kinds pack_record and certification mask hidden fields on the record row and the addenda, but NOT in the
/// packet audit trail (records/audit_trail.json, .csv and the HTML section: the created and updated events carry the fields before and after),
/// not on entries (to_jsonb(e)) and not in the trail of related rows. QA contract (each lives here once; the Developer honours it or raises it):
/// I1a. A requester whose role hides field injured_party_name of test_pack_safety_incident (PEN-32 field rule) gets a pack_record packet of
///      SI-0101 in which NONE of the hidden values appears in ANY file of the ZIP (every records/*.json and *.csv, index.html, manifest.json,
///      cover.json): not the created value, not the before and after of the update, not the addendum's new value, not an entry's field (red).
/// I1b. Sibling path: the certification packet of the same record (its inspection_records part carries the linked SI-0102 whose own hidden value
///      is in its own trail) holds none of the hidden values either (red); the administrator (no hiding role) still gets them (guard: the
///      scan is not vacuous, the values ARE in the stored rows and events).
/// I1c. Cross-organization: Bravo's administrator asking for Alpha's SI-0101 packet gets the unknown-id 404 body, no job row (guard).
/// Set-up (DISCLOSED): the entry on SI-0101 is written by set-up SQL (superuser, triggers off for that session only: the fixture type has no
/// entry kinds), fields {"injured_party_name": "Rory Vance"} - an entry naming a field of the record, the shape the fix item names. Synthetic
/// names only. R4P world (South, America/Chicago), 2027-01-20.
/// </summary>
public sealed class RFI1PacketFieldMaskTests(TestDatabase fx)
{
    private const string Hidden = "injured_party_name";
    private static readonly string[] HiddenValues = ["Pat Lemaire", "Quinn Hidalgo", "Rory Vance", "Skye Moreno", "Tara Quill"];

    private sealed record S(R9Calc.Ctx X, R2Pack.Person Reader, Guid A, Guid B);

    /// <summary>
    /// SI-0101 (created "Pat Lemaire", updated to "Quinn Hidalgo", an entry naming "Rory Vance", closed, then an addendum to "Skye Moreno") and SI-0102
    /// ("Tara Quill") linked from SI-0101 (kind pack_record), all by administrator A; Rhea holds a role that can read and export pack records at
    /// South, with injured_party_name hidden from it.
    /// </summary>
    private async Task<S> SetupAsync(string key)
    {
        var x = await R4P.OrgAsync(fx, "rfi1" + key);
        Now = R4P.Jan(20, 9);
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "Packet reader " + Hex(4), ["pack_records.view", "records.export", "reports.export", "assets.view"]);
        var reader = await R2Pack.PersonAsync(fx, x, role, "Rhea", x.South);
        await R4P.RuleOkAsync(x.AdminA, "field", R4P.SafetyIncident, Hidden, role, "hide");

        var a = await R4P.IncidentAsync(x.AdminA, x, "SI-0101", "Pat Lemaire");
        var b = await R4P.IncidentAsync(x.AdminA, x, "SI-0102", "Tara Quill");
        var written = await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pack_record_entry (org_id, id, pack_record_id, entry_kind, seq, fields, status, actor_user_id, occurred_at, created_by, updated_by)
            VALUES (@o, @id, @r, 'qa_note', 1, jsonb_build_object('injured_party_name', 'Rory Vance', 'note', 'QA entry'), 'recorded', @u, now(), @u, @u)
            """, ("o", x.Org), ("id", Guid.CreateVersion7()), ("r", a), ("u", x.AdminAId));
        Assert.True(written == 1, "set-up: the entry on SI-0101");

        Now = R4P.Jan(20, 10);
        await R9Calc.OkAsync(await R2Pack.PatchAsync(x.AdminA, a, new() { [Hidden] = "Quinn Hidalgo" }, R2Pack.RowVersion(await R2Pack.GetAsync(x.AdminA, a))), "update SI-0101");
        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(x.AdminA, a, "pack_record", b), "SI-0101 links SI-0102");
        Now = R4P.Jan(20, 11);
        await R2Pack.StatusOkAsync(x.AdminA, a, "closed");
        Now = R4P.Jan(20, 12);
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(x.AdminA, a, Hidden, "Skye Moreno", "Name corrected after the interview (QA)"), "addendum on SI-0101");
        Now = R4P.Jan(20, 13);
        return new S(x, reader, a, b);
    }

    /// <summary>Every file of the ZIP (files/ binaries excepted) scanned for every hidden value; the offending (file, value) pairs.</summary>
    private static List<string> Leaks(Dictionary<string, byte[]> zip) =>
        [.. from e in zip
            where !e.Key.StartsWith("files/", StringComparison.Ordinal)
            let text = Encoding.UTF8.GetString(e.Value)
            from v in HiddenValues
            where text.Contains(v, StringComparison.Ordinal) || text.Contains(System.Net.WebUtility.HtmlEncode(v), StringComparison.Ordinal)
            select $"{e.Key}: {v}"];

    private static async Task<Dictionary<string, byte[]>> ReadyAsync(R9Calc.Ctx x, ApiClient c, string kind, Guid id, string what)
    {
        var (_, _, job, zip) = await R7.PacketAsync(x, c, kind, id);
        Assert.True(zip is not null, $"{what}: the packet is ready: {job.ToJsonString()}");
        return zip!;
    }

    // ================================================================================= I1a (red)

    [Fact] // I1a (red, SECURITY): Rhea's pack_record packet of SI-0101 holds none of the hidden injured_party_name values in any file (audit trail json/csv/html, entries, addenda, record, manifest)
    public async Task I1_GivenFieldHiddenFromRequester_WhenPackRecordPacket_ThenHiddenValuesNowhere()
    {
        var s = await SetupAsync("a");
        var zip = await ReadyAsync(s.X, s.Reader.Client, "pack_record", s.A, "Rhea's pack_record packet");
        Assert.True(zip.ContainsKey("records/audit_trail.json") && zip.ContainsKey("records/entries.json"), "the packet has the audit trail and the entries: " + string.Join(", ", zip.Keys));
        var leaks = Leaks(zip);
        Assert.True(leaks.Count == 0, "I1a: hidden field values in the packet: " + string.Join(" || ", leaks));
        Assert.Contains("SI-0101", R6Rpt.Text(zip, "index.html"), StringComparison.Ordinal); // the record itself is in the packet
    }

    // ================================================================================= I1b sibling (red + guard)

    [Fact] // I1b (red, SECURITY): Rhea's certification packet of SI-0101 (inspection_records carries the linked SI-0102 and its trail) holds none of the hidden values in any file
    public async Task I1_Sibling_GivenFieldHiddenFromRequester_WhenCertificationPacket_ThenHiddenValuesNowhere()
    {
        var s = await SetupAsync("b");
        var zip = await ReadyAsync(s.X, s.Reader.Client, "certification", s.A, "Rhea's certification packet");
        Assert.Contains(s.B.ToString(), R6Rpt.Part(zip, "inspection_records").ToJsonString(), StringComparison.Ordinal); // the related row is in the packet
        var leaks = Leaks(zip);
        Assert.True(leaks.Count == 0, "I1b: hidden field values in the certification packet: " + string.Join(" || ", leaks));
    }

    [Fact] // I1b (guard): administrator A (no hiding role) gets the same pack_record packet WITH the values (the trail and the entry carry them), so the scan above is not vacuous
    public async Task I1_Sibling_GivenNoHidingRole_WhenAdministratorPacket_ThenValuesPresent()
    {
        var s = await SetupAsync("g");
        var zip = await ReadyAsync(s.X, s.X.AdminA, "pack_record", s.A, "administrator A's pack_record packet");
        var all = string.Join("\n", zip.Where(e => !e.Key.StartsWith("files/", StringComparison.Ordinal)).Select(e => Encoding.UTF8.GetString(e.Value)));
        foreach (var v in new[] { "Quinn Hidalgo", "Rory Vance" }) Assert.Contains(v, all, StringComparison.Ordinal);
        Assert.Contains("Pat Lemaire", R6Rpt.Text(zip, "records/audit_trail.json"), StringComparison.Ordinal);
    }

    // ================================================================================= I1c cross-organization (guard)

    [Fact] // I1c cross-org: Bravo's administrator asks for Alpha's SI-0101 packet -> the unknown-id 404 body, no job row in either organization
    public async Task I1_CrossOrg_GivenBravo_WhenRequestsAlphaRecordPacket_Then404NoJob()
    {
        var s = await SetupAsync("x");
        var bravo = await R4P.OrgAsync(fx, "rfi1xb");
        Assert.Equal(await R6Rpt.UnknownRequestBodyAsync(bravo.AdminA, "pack_record"),
            await R12Rec.NotFoundAsync(await R6Rpt.RequestAsync(bravo.AdminA, "pack_record", s.A), "Bravo asks for Alpha's SI-0101"));
        Assert.Equal(0L, await R6Rpt.JobsForAsync(fx, s.X.Org, s.A));
        Assert.Equal(0L, await R6Rpt.JobsForAsync(fx, bravo.Org, s.A));
        Assert.Equal(HttpStatusCode.NotFound, (await R6Rpt.RequestAsync(bravo.AdminA, "certification", s.A)).StatusCode);
    }
}
