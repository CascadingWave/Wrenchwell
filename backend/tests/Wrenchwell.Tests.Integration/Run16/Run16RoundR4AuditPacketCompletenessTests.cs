using System.Collections.Concurrent;
using System.Data.Common;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R4P;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-12 (Run 15 final review C5; ruling RS-R16-12; spec R4 section 4): the audit packet's completeness block. Three counts of
/// distinct entity ids, all in SQL (base = events of the range with no visibility filter; afterHidden = base without the requester's hidden
/// record types; final = the trail query after the governed-outside-view rule); none is materialised as an id list. Grounding correction
/// SA-R16-18: DropHiddenLinkTargetsAsync removes rows AFTER the SQL trail, so records_excluded = base - shown.Count (the distinct entities of the
/// trail actually shown) and the SQL counts only choose the reason labels: record_type_hidden only when base - afterHidden &gt; 0,
/// record_unreadable only when afterHidden - final &gt; 0, trail_rows_masked as today. Counts only, never a name.
/// World: R4P (test_pack on, x.South = Plant 1, x.Main = Main Plant), the set-up on 2027-01-20 (R4P.Jan), the range day 2027-03-10 (records at
/// 15:00 UTC, nothing else of the organization on 2027-03-09..11), the packet requested on 2027-03-13 (its own export rows fall outside the
/// range). The expected counts are read from the database (base = distinct entity ids of the window) and from the packet's own audit-trail.json
/// (shown), so the test pins the arithmetic, not the incidental rows of the world.
/// Red first: AC2 (the site-outside-view exclusion is labelled record_type_hidden today) and AC3 (the full-range id list is read into memory:
/// a command interceptor sees a top-level SELECT DISTINCT entity_id FROM audit.audit_event). AC1 and AC4 are pins.
/// </summary>
public sealed class Run16RoundR4AuditPacketCompletenessTests(TestDatabase fx)
{
    private const string RecordTypeHidden = "record_type_hidden";
    private const string RecordUnreadable = "record_unreadable";

    private static readonly DateTimeOffset RecordsAt = Utc(2027, 3, 10, 15);
    private static readonly DateTimeOffset ExportAt = Utc(2027, 3, 13, 15);
    private const string RangeDay = "2027-03-10";

    private sealed record World(R9Calc.Ctx X, Guid LeadRole, R2Pack.Person Lead);

    /// <summary>The organization on 2027-01-20: a role "Safety Lead" (pack_records view/create/edit) with a person at Plant 1, and the visible_only rule on the incident type for it.</summary>
    private async Task<World> WorldAsync(string key)
    {
        Now = Jan(20, 9);
        var x = await OrgAsync(fx, key);
        Now = Jan(20, 9);
        var leadRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Safety Lead", ["pack_records.view", "pack_records.create", "pack_records.edit"]);
        var lead = await R2Pack.PersonAsync(fx, x, leadRole, "Lena", x.South);
        await RuleOkAsync(x.AdminA, "record_type", SafetyIncident, null, leadRole, "visible_only");
        return new World(x, leadRole, lead);
    }

    /// <summary>On 2027-03-10: <paramref name="visible"/> corrective actions by the administrator and <paramref name="incidents"/> incidents by the Safety Lead (all at Plant 1).</summary>
    private static async Task<(List<Guid> Visible, List<Guid> Incidents)> RecordsAsync(World w, int visible, int incidents)
    {
        Now = RecordsAt;
        var v = new List<Guid>();
        for (var i = 1; i <= visible; i++) v.Add(R9Calc.Id(await R2Pack.CorrectiveActionAsync(w.X.AdminA, w.X, $"CA-{i:0000}")));
        var inc = new List<Guid>();
        for (var i = 1; i <= incidents; i++) inc.Add(await IncidentAsync(w.Lead.Client, w.X, $"SI-{i:0000}"));
        return (v, inc);
    }

    /// <summary>A custom role with records.export assigned to <paramref name="p"/> on every site (the audit packet is organization-wide).</summary>
    private static async Task ExportEverywhereAsync(R9Calc.Ctx x, R2Pack.Person p)
    {
        var role = await R4P.RoleAsync(x, "records.export");
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"{V1}/users/{p.Id}/role-assignments",
            new { roleId = role, allSites = true, siteIds = (Guid[]?)null, reason = "R16 R4 QA set-up role (synthetic)" }), $"{p.Name} gets records.export on all sites");
    }

    /// <summary>The distinct entity ids of the organization's audit events of 2027-03-09..11 (the range day and its neighbours hold only the test's rows).</summary>
    private Task<long> BaseAsync(Guid org) =>
        fx.CountAsync(org, "SELECT count(DISTINCT entity_id) FROM audit.audit_event WHERE occurred_at >= '2027-03-09T00:00:00Z' AND occurred_at < '2027-03-12T00:00:00Z'");

    private sealed record Packet(JsonObject Manifest, HashSet<Guid> Shown, string Text);

    private static async Task<Packet> PacketAsync(ApiClient c, string what)
    {
        Now = ExportAt;
        var made = await R9Calc.OkAsync(await R9Calc.OpPostAsync(c, $"{V1}/exports",
            new { kind = "audit_packet", from = RangeDay, to = RangeDay, formats = new[] { "electronic" } }), what);
        var zip = await R2.DownloadExportAsync(c, R9Calc.Id(made));
        Assert.True(zip.ContainsKey("audit-trail.json"), "audit-trail.json is in the packet: " + string.Join(", ", zip.Keys));
        var trail = JsonNode.Parse(Encoding.UTF8.GetString(zip["audit-trail.json"])) as JsonArray ?? [];
        var shown = trail.OfType<JsonObject>().Select(r => R9Calc.S(r, "entity_id")).Where(s => s is not null).Select(s => Guid.Parse(s!)).ToHashSet();
        return new Packet(R15c.Manifest(zip), shown, R15c.Text(zip));
    }

    private static string[] Reasons(JsonObject manifest)
    {
        var a = Assert.IsType<JsonArray>(manifest["excluded_reasons"]);
        return [.. a.Select(n => (string?)n).OfType<string>()];
    }

    private static string Partial(JsonObject manifest) => R9Calc.S(manifest, "partial") ?? "(none)";

    // ============================================================================ AC1 (pin)

    [Fact] // FX16-12-AC1 (pin): Tara (Read-only/Auditor, all sites, outside the incident rule) exports the packet over a day with 5 corrective actions and 2 incidents hidden from her: records_included = the distinct entities shown, records_excluded = base - shown (>= 2), excluded_reasons [record_type_hidden] only, partial true; no incident id in the packet
    public async Task FX16_12_AC1_GivenHiddenRecordType_WhenAuditPacketExported_ThenCountedAndLabelledHidden()
    {
        var w = await WorldAsync("r16r4-c5-1");
        var tara = await BaselineAsync(fx, w.X, BaselineRoles.Auditor, "Tara");
        var (_, incidents) = await RecordsAsync(w, 5, 2);
        var baseCount = await BaseAsync(w.X.Org);

        var p = await PacketAsync(tara.Client, "Tara's audit packet");
        foreach (var i in incidents) Assert.DoesNotContain(i.ToString(), p.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal((long)p.Shown.Count, R15c.ManifestCount(p.Manifest, "records_included"));
        Assert.Equal(baseCount - p.Shown.Count, R15c.ManifestCount(p.Manifest, "records_excluded"));
        Assert.True(R15c.ManifestCount(p.Manifest, "records_excluded") >= 2, $"the two hidden incidents are counted: {p.Manifest.ToJsonString()}");
        var reasons = Reasons(p.Manifest);
        Assert.Contains(RecordTypeHidden, reasons);
        Assert.DoesNotContain(RecordUnreadable, reasons);
        Assert.Equal("true", Partial(p.Manifest));
    }

    // ============================================================================ AC2 (red first)

    [Fact] // FX16-12-AC2 (red first: labelled record_type_hidden today): Tara holds the Safety Lead role at Main Plant only (passes the incident rule, pack_records.view at Main Plant) and records.export on all sites; the incident at Plant 1 is left out by the site-view rule: records_excluded = base - shown (>= 1), excluded_reasons contains record_unreadable and NOT record_type_hidden (no hidden type removed a row)
    public async Task FX16_12_AC2_GivenGovernedRecordOutsideViewSites_WhenExported_ThenLabelledUnreadableNotHidden()
    {
        var w = await WorldAsync("r16r4-c5-2");
        var tara = await R2Pack.PersonAsync(fx, w.X, w.LeadRole, "Tara", w.X.Main);
        await ExportEverywhereAsync(w.X, tara);
        var (visible, incidents) = await RecordsAsync(w, 2, 1);
        var baseCount = await BaseAsync(w.X.Org);

        var p = await PacketAsync(tara.Client, "Tara's audit packet");
        Assert.DoesNotContain(incidents[0].ToString(), p.Text, StringComparison.OrdinalIgnoreCase); // premise: the governed record is left out (CSE-11)
        Assert.Contains(visible[0], p.Shown); // premise: the visible type is kept
        Assert.Equal(baseCount - p.Shown.Count, R15c.ManifestCount(p.Manifest, "records_excluded"));
        Assert.True(R15c.ManifestCount(p.Manifest, "records_excluded") >= 1, $"the incident outside Tara's view sites is counted: {p.Manifest.ToJsonString()}");
        var reasons = Reasons(p.Manifest);
        Assert.True(reasons.Contains(RecordUnreadable), $"the site-view exclusion is labelled record_unreadable: [{string.Join(", ", reasons)}]");
        Assert.False(reasons.Contains(RecordTypeHidden), $"no record type is hidden from Tara, so record_type_hidden is not stated: [{string.Join(", ", reasons)}]");
        Assert.Equal("true", Partial(p.Manifest));
    }

    // ============================================================================ AC3 (red first): nothing excluded, and no id list read into memory

    private static readonly ConcurrentQueue<string> Commands = new();
    private static volatile bool _capturing;
    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _captureHost;

    /// <summary>Records the text of every command while <see cref="_capturing"/> is set (the classes of this collection run one at a time).</summary>
    private sealed class CommandCapture : DbCommandInterceptor
    {
        private static void Take(DbCommand command)
        {
            if (_capturing) Commands.Enqueue(command.CommandText);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Take(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Take(command);
            return ValueTask.FromResult(result);
        }
    }

    private static WebApplicationFactory<Program> CaptureHost(TestDatabase fx)
    {
        lock (HostGate)
        {
            var parent = Host(fx);
            return _captureHost ??= parent.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
                s.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(new CommandCapture()), ServiceLifetime.Singleton)));
        }
    }

    /// <summary>A top-level statement that returns the distinct entity ids of audit events as rows (the materialised full-range list); a count over it returns one scalar and does not match.</summary>
    private static readonly Regex IdListRead = new(@"^\s*SELECT\s+DISTINCT\s+""?\w+""?\.""?entity_id""?\s+FROM\s+""?audit""?\.""?audit_event""?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string WithoutLeadingComments(string sql) => Regex.Replace(sql, @"^(\s*--[^\n]*\n)+", string.Empty);

    [Fact] // FX16-12-AC3 (red first on the query: today the in-range entity ids are read into memory): the administrator (all sites, no rule) exports a day with 3 corrective actions: records_excluded 0, partial false, no reason; and no command of the export returns the distinct entity ids of the range as rows (the three counts are scalars)
    public async Task FX16_12_AC3_GivenAllVisible_WhenExported_ThenNoReasonAndNoIdListRead()
    {
        Now = Jan(20, 9);
        var x = await OrgAsync(fx, "r16r4-c5-3");
        Now = RecordsAt;
        for (var i = 1; i <= 3; i++) await R2Pack.CorrectiveActionAsync(x.AdminA, x, $"CA-{i:0000}");
        var baseCount = await BaseAsync(x.Org);

        var client = x.AdminA.Clone(CaptureHost(fx));
        while (Commands.TryDequeue(out _)) { }
        Packet p;
        _capturing = true;
        try
        {
            p = await PacketAsync(client, "the administrator's audit packet (capture host)");
        }
        finally
        {
            _capturing = false;
        }

        Assert.Equal(baseCount, R15c.ManifestCount(p.Manifest, "records_included"));
        Assert.Equal(0L, R15c.ManifestCount(p.Manifest, "records_excluded"));
        Assert.Equal("false", Partial(p.Manifest));
        Assert.Empty(Reasons(p.Manifest));
        var captured = Commands.ToArray();
        Assert.True(captured.Any(c => c.Contains("audit_event", StringComparison.Ordinal)), "premise: the interceptor saw the export's audit_event reads");
        var listReads = captured.Select(WithoutLeadingComments).Where(c => IdListRead.IsMatch(c)).ToList();
        Assert.True(listReads.Count == 0,
            "the completeness counts are SQL scalars; a command returned the range's distinct entity ids as rows:\n" + string.Join("\n---\n", listReads));
    }

    // ============================================================================ AC4 (isolation, with the AC1 control)

    [Fact] // FX16-12-AC4 (isolation): Bravo's records on the same day; Alpha's Auditor exports: no Bravo id in the packet, Alpha's counts are Alpha's own (excluded = Alpha base - shown, Bravo's rows never counted), the label as AC1
    public async Task FX16_12_AC4_GivenBravoRowsInRange_WhenAlphaExports_ThenBravoNeverCounted()
    {
        var w = await WorldAsync("r16r4-c5-4");
        var tara = await BaselineAsync(fx, w.X, BaselineRoles.Auditor, "Tara");
        Now = Jan(20, 9);
        var bravo = await OrgAsync(fx, "r16r4-c5-4b");
        Now = RecordsAt;
        var bravoIds = new List<Guid>();
        for (var i = 1; i <= 4; i++) bravoIds.Add(R9Calc.Id(await R2Pack.CorrectiveActionAsync(bravo.AdminA, bravo, $"CA-{i:0000}")));
        await RecordsAsync(w, 5, 2);
        var alphaBase = await BaseAsync(w.X.Org);
        Assert.True(await BaseAsync(bravo.Org) >= 4, "premise: Bravo has audit rows in the same range");

        var p = await PacketAsync(tara.Client, "Tara's audit packet");
        foreach (var b in bravoIds) Assert.DoesNotContain(b.ToString(), p.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(alphaBase - p.Shown.Count, R15c.ManifestCount(p.Manifest, "records_excluded"));
        Assert.Equal((long)p.Shown.Count, R15c.ManifestCount(p.Manifest, "records_included"));
        Assert.Contains(RecordTypeHidden, Reasons(p.Manifest)); // control: Alpha's own exclusion as AC1
    }
}
