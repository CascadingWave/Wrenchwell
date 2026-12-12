using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Meters;

namespace Wrenchwell.Tests.Integration.Meters;

/// <summary>
/// Organization isolation for every table the meters module writes (AST-22 S7, PLT-34 AC5, PLT-09): through the API,
/// organization A cannot read or change B's meters and readings by id (404 with a body identical to a never-existing
/// id, nothing written in B, lists and the timeline of A never include them), and at the database floor RLS refuses a
/// cross-organization read, update and insert on app.meter, app.meter_epoch and app.meter_reading, with a negative
/// control.
/// </summary>
public sealed class MeterIsolationTests(TestDatabase fx)
{
    public static readonly TheoryData<string> Tables = new() { "meter", "meter_epoch", "meter_reading" };

    private sealed record BData(R5Meters.Ctx A, R5Meters.Ctx B, Guid Meter, Guid Reading, Guid Flagged);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static BData? _data;

    private async Task<BData> DataAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_data is not null) return _data;
            var a = await fx.NewAssetAsync("mtr-iso-a");
            var b = await fx.NewAssetAsync("mtr-iso-b");
            var meter = await CreateMeterAsync(b.Admin, b.Asset, Meter("Run hours", b.Hours));
            var reading = await ReadAsync(b.Admin, meter, 100m, DateTimeOffset.UtcNow.AddHours(-2));
            var flagged = await ReadAsync(b.Admin, meter, 50m, DateTimeOffset.UtcNow.AddHours(-1));
            _data = new BData(a, b, meter, Guid.Parse((string)reading["readingId"]!), Guid.Parse((string)flagged["readingId"]!));
            return _data;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<string> BodyWithoutTrace(HttpResponseMessage res)
    {
        var json = (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!;
        json.Remove("traceId");
        return json.ToJsonString();
    }

    [Fact] // AST-22 S7 / PLT-34 AC5: every read and write of B's meter, readings and asset from A is a 404 identical to a never-existing id; nothing written in B
    public async Task AST22_S7_GivenOrgBMeter_WhenOrgAReadsOrWritesByIdThroughApi_Then404IdenticalAndNothingWritten()
    {
        var d = await DataAsync();
        var adminA = d.A.Admin;
        var b = d.B.Org.Org.OrgId;
        var before = await SummaryAsync(d.B.Admin, d.Meter);
        var readingsBefore = await fx.CountAsync(b, "SELECT count(*) FROM app.meter_reading");
        var epochsBefore = await fx.CountAsync(b, "SELECT count(*) FROM app.meter_epoch");
        var now = DateTimeOffset.UtcNow;

        var requests = new List<(HttpMethod Method, string Path, object? Body)>
        {
            (HttpMethod.Get, "/api/v1/meters/{meter}", null),
            (HttpMethod.Get, "/api/v1/meters/{meter}/readings", null),
            (HttpMethod.Get, "/api/v1/meters/{meter}/daily", null),
            (HttpMethod.Put, "/api/v1/meters/{meter}", new { name = "Hijack", unitValueId = d.A.Hours, source = "manual", rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/meters/{meter}/retire", new { reason = "x", rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/meters/{meter}/replace", new { initialValue = 0m, reason = "x", rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/meters/{meter}/readings", new { value = 1m, observedAt = now, sourceRef = "hijack" }),
            (HttpMethod.Post, "/api/v1/meter-readings/{reading}/correct", new { value = 1m, note = "x" }),
            (HttpMethod.Post, "/api/v1/meter-readings/{flagged}/resolve", new { reason = "correction", correctedValue = 1m }),
            (HttpMethod.Get, "/api/v1/assets/{asset}/meters", null),
            (HttpMethod.Post, "/api/v1/assets/{asset}/meters", new { name = "Hijack", kind = "gauge", unitValueId = d.A.Hours, source = "manual" }),
        };

        foreach (var (method, path, body) in requests)
        {
            string Fill(Guid meter, Guid reading, Guid flagged, Guid asset) => path.Replace("{meter}", meter.ToString()).Replace("{reading}", reading.ToString())
                .Replace("{flagged}", flagged.ToString()).Replace("{asset}", asset.ToString());
            var cross = await adminA.SendAsync(method, Fill(d.Meter, d.Reading, d.Flagged, d.B.Asset), body);
            var never = await adminA.SendAsync(method, Fill(Ids.New(), Ids.New(), Ids.New(), Ids.New()), body);
            Assert.True(cross.StatusCode == HttpStatusCode.NotFound, $"{method} {path}: expected 404 across organizations, got {(int)cross.StatusCode}: {await cross.Content.ReadAsStringAsync()}");
            Assert.Equal(HttpStatusCode.NotFound, never.StatusCode);
            Assert.Equal(await BodyWithoutTrace(never), await BodyWithoutTrace(cross));
        }

        // the batch route answers B's meter like a meter that never existed
        var batch = await R2.OkJsonAsync(await adminA.PostAsync("/api/v1/meter-readings", new
        {
            readings = new object[] { new { meterId = d.Meter, value = 1m, observedAt = now, sourceRef = "x1" }, new { meterId = Ids.New(), value = 1m, observedAt = now, sourceRef = "x1" } },
        }));
        var r = batch["results"]!.AsArray();
        Assert.Equal("not_found", (string)r[0]!["code"]!);
        Assert.Equal((string)r[1]!["message"]!, (string)r[0]!["message"]!);

        // nothing changed in B
        var after = await SummaryAsync(d.B.Admin, d.Meter);
        Assert.Equal((int)before["rowVersion"]!, (int)after["rowVersion"]!);
        Assert.Equal("active", (string)after["status"]!);
        Assert.Equal(readingsBefore, await fx.CountAsync(b, "SELECT count(*) FROM app.meter_reading"));
        Assert.Equal(epochsBefore, await fx.CountAsync(b, "SELECT count(*) FROM app.meter_epoch"));
        Assert.Equal(1, await fx.CountAsync(b, "SELECT count(*) FROM app.meter WHERE asset_id = @a", ("a", d.B.Asset)));

        // A's own lists and timeline never include B's meter; control: B sees it
        Assert.Empty((await R2.OkJsonAsync(await adminA.GetAsync($"/api/v1/assets/{d.A.Asset}/meters")))["meters"]!.AsArray());
        Assert.Single((await R2.OkJsonAsync(await d.B.Admin.GetAsync($"/api/v1/assets/{d.B.Asset}/meters")))["meters"]!.AsArray());
        var timelineA = await R2.OkJsonAsync(await adminA.GetAsync($"/api/v1/timeline/assets/{d.A.Asset}?eventType=meter_reading"));
        Assert.Empty(timelineA["items"]!.AsArray());
        Assert.NotEmpty((await R2.OkJsonAsync(await d.B.Admin.GetAsync($"/api/v1/timeline/assets/{d.B.Asset}?eventType=meter_reading")))["items"]!.AsArray());
    }

    [Theory] // at the database floor, for every meter table: context A reads and updates none of B's rows and cannot insert a row for B; control: context B sees its rows
    [MemberData(nameof(Tables))]
    public async Task AST22_S7_GivenMeterTable_WhenContextAReadsUpdatesOrInsertsBRows_ThenRlsRefuses(string table)
    {
        var d = await DataAsync();
        var a = d.A.Org.Org.OrgId;
        var b = d.B.Org.Org.OrgId;
        string json;
        string cols;
        await using (var su = await fx.OpenAsync(DbRole.Super))
        {
            json = await Sql.ScalarAsync<string>(su, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE org_id = @b LIMIT 1", ("b", b));
            cols = await Sql.ScalarAsync<string>(su, """
                SELECT string_agg(quote_ident(column_name), ', ' ORDER BY ordinal_position) FROM information_schema.columns
                WHERE table_schema = 'app' AND table_name = @t AND is_generated = 'NEVER'
                """, ("t", table));
        }

        Assert.False(string.IsNullOrEmpty(json), $"setup: organization B has no row in app.{table}");
        var control = await fx.AsAppAsync(b, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b)));
        Assert.True(control > 0, $"negative control: context B must see its own app.{table} rows");
        Assert.Equal(0, await fx.AsAppAsync(a, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b))));
        if (table == "meter_reading")
        {
            // readings are immutable: ww_app holds no UPDATE at all, for any organization
            var denied = await fx.AsAppAsync(a, c => Sql.RaisesAsync(c, $"UPDATE app.{table} SET row_version = row_version + 1 WHERE org_id = @b", ("b", b)));
            Assert.Equal("42501", denied.SqlState);
        }
        else
        {
            Assert.Equal(0, await fx.AsAppAsync(a, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET row_version = row_version + 1 WHERE org_id = @b", ("b", b))));
        }

        var ex = await fx.AsAppAsync(a, c => Sql.RaisesAsync(c,
            $"INSERT INTO app.{table} ({cols}) SELECT {cols} FROM jsonb_populate_record(NULL::app.{table}, jsonb_set(@j::jsonb, '{{id}}', to_jsonb(uuidv7())))", ("j", json)));
        Assert.Equal("42501", ex.SqlState);
    }
}
