using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Labels;

/// <summary>
/// Organization isolation for every table round R5b writes (label_format, label_print_record, badge_token): through the
/// API organization A cannot read or change B's rows by id (404 identical to a never-existing id, nothing written in B),
/// and at the database floor RLS refuses a cross-organization read, update and insert, with a negative control.
/// </summary>
public sealed class LabelIsolationTests(TestDatabase fx)
{
    public static readonly TheoryData<string> Tables = new() { "label_format", "label_print_record", "badge_token" };

    private sealed record BData(ApprovalOrg A, ApprovalOrg B, Guid Asset, Guid Format, Guid Operator, Guid Location);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static BData? _data;

    private async Task<BData> DataAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_data is not null) return _data;
            var a = await R2.OrgAsync(fx, "lbl-iso-a");
            var b = await R2.OrgAsync(fx, "lbl-iso-b");
            await fx.StructureAsync(a);
            var s = await fx.StructureAsync(b);
            var adminB = await fx.AdminAsync(b);
            var asset = await R4Assets.CreateAssetAsync(adminB, R4Assets.NewAsset(s.PumpClass, s.Room1, "Isolated labelled pump", "LBL-ISO-1"));
            var format = await R5Labels.FormatIdAsync(adminB, "sheet", "qr");
            await R2.OkJsonAsync(await R5Labels.PrintAsync(adminB, [asset], format));
            var op = await fx.OperatorAsync(b.Org.OrgId, "Iso Operator", "iso.operator@lbl-iso-b.test");
            await R5Labels.IssueBadgeAsync(adminB, op);
            _data = new BData(a, b, asset, format, op, s.Room1);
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

    [Fact] // PLT-09 AC1 for labels and badges: every read and write of B's ids from A is a 404 identical to a never-existing id; B is unchanged
    public async Task PLT09_AC1_GivenOrgBLabelsAndBadge_WhenOrgAUsesTheirIds_Then404IdenticalAndNothingWritten()
    {
        var d = await DataAsync();
        var adminA = await fx.AdminAsync(d.A);
        var adminB = await fx.AdminAsync(d.B);
        var formatA = await R5Labels.FormatIdAsync(adminA, "sheet", "qr");
        var printsB = await fx.CountAsync(d.B.Org.OrgId, "SELECT count(*) FROM app.label_print_record");
        var badgeB = await R2.OkJsonAsync(await adminB.GetAsync($"/api/v1/users/{d.Operator}/badge"));

        var requests = new List<(HttpMethod Method, string Path, Func<Guid, Guid, object?> Body)>
        {
            (HttpMethod.Get, "/api/v1/labels/assets/{asset}", (_, _) => null),
            (HttpMethod.Get, "/api/v1/labels/records?assetIds={asset}", (_, _) => null),
            (HttpMethod.Get, "/api/v1/labels/candidates?locationId={location}", (_, _) => null),
            (HttpMethod.Post, "/api/v1/labels/preview", (asset, _) => new { selection = new { assetIds = new[] { asset } }, formatId = formatA }),
            (HttpMethod.Post, "/api/v1/labels/print", (asset, _) => new { selection = new { assetIds = new[] { asset } }, formatId = formatA, copies = 1, reprintReason = "x" }),
            (HttpMethod.Post, "/api/v1/labels/preview", (_, format) => new { selection = new { assetIds = Array.Empty<Guid>() }, formatId = format }),
            (HttpMethod.Get, "/api/v1/labels/alignment/{format}", (_, _) => null),
            (HttpMethod.Get, "/api/v1/users/{user}/badge", (_, _) => null),
            (HttpMethod.Post, "/api/v1/users/{user}/badge", (_, _) => new { pin = "2580", reason = "hijack" }),
            (HttpMethod.Post, "/api/v1/users/{user}/badge/revoke", (_, _) => new { reason = "hijack" }),
            (HttpMethod.Post, "/api/v1/users/{user}/badge/pin", (_, _) => new { pin = "2580", reason = "hijack" }),
        };

        foreach (var (method, path, body) in requests)
        {
            string Fill(Guid asset, Guid format, Guid user, Guid location) => path.Replace("{asset}", asset.ToString()).Replace("{format}", format.ToString()).Replace("{user}", user.ToString())
                .Replace("{location}", location.ToString());
            var cross = await adminA.SendAsync(method, Fill(d.Asset, d.Format, d.Operator, d.Location), body(d.Asset, d.Format));
            var never = await adminA.SendAsync(method, Fill(Ids.New(), Ids.New(), Ids.New(), Ids.New()), body(Ids.New(), Ids.New()));
            if (cross.StatusCode == (HttpStatusCode)422 && never.StatusCode == (HttpStatusCode)422)
            {
                // the empty-selection preview with B's format is refused for the selection before the format is looked at, identically
                Assert.Equal(await BodyWithoutTrace(never), await BodyWithoutTrace(cross));
                continue;
            }

            Assert.True(cross.StatusCode == HttpStatusCode.NotFound, $"{method} {path}: expected 404 across organizations, got {(int)cross.StatusCode}: {await cross.Content.ReadAsStringAsync()}");
            Assert.Equal(HttpStatusCode.NotFound, never.StatusCode);
            Assert.Equal(await BodyWithoutTrace(never), await BodyWithoutTrace(cross));
        }

        // a format of B with a selection of A's own asset is also not found
        var sa = await fx.StructureAsync(d.A, " iso");
        var ownAsset = await R4Assets.CreateAssetAsync(adminA, R4Assets.NewAsset(sa.PumpClass, sa.Room1, "A pump", "A-ISO-1"));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await R5Labels.PrintAsync(adminA, [ownAsset], d.Format));

        // nothing was written in B
        Assert.Equal(printsB, await fx.CountAsync(d.B.Org.OrgId, "SELECT count(*) FROM app.label_print_record"));
        var badgeAfter = await R2.OkJsonAsync(await adminB.GetAsync($"/api/v1/users/{d.Operator}/badge"));
        Assert.Equal(badgeB.ToJsonString(), badgeAfter.ToJsonString());
        // A's format list never includes B's formats (negative control: B sees its own)
        Assert.DoesNotContain(await R2.OkArrayAsync(await adminA.GetAsync("/api/v1/labels/formats")), f => (string)f!["id"]! == d.Format.ToString());
        Assert.Contains(await R2.OkArrayAsync(await adminB.GetAsync("/api/v1/labels/formats")), f => (string)f!["id"]! == d.Format.ToString());
    }

    [Theory] // PLT-09 AC1/AC2 at the database floor: context A reads and updates none of B's rows and cannot insert a row for B; control: context B sees its rows
    [MemberData(nameof(Tables))]
    public async Task PLT09_GivenLabelOrBadgeTable_WhenContextAReadsUpdatesOrInsertsBRows_ThenRlsRefuses(string table)
    {
        var d = await DataAsync();
        var a = d.A.Org.OrgId;
        var b = d.B.Org.OrgId;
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
        if (table == "label_print_record")
        {
            // append-only (tg_reject_update) and invisible: no row of B is reached
            Assert.Equal(0, await fx.AsAppAsync(a, c => Sql.ExecAsync(c, $"DELETE FROM app.{table} WHERE org_id = @b", ("b", b))));
        }
        else
        {
            Assert.Equal(0, await fx.AsAppAsync(a, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET row_version = row_version + 1 WHERE org_id = @b", ("b", b))));
        }

        // a new id (and for badge_token a new hash, so the global unique hash is not what refuses) inserted for B from A's context
        var patched = table == "badge_token"
            ? "jsonb_set(jsonb_set(@j::jsonb, '{id}', to_jsonb(uuidv7())), '{token_hash}', to_jsonb('\\x' || encode(sha256(gen_random_uuid()::text::bytea), 'hex')))"
            : table == "label_format"
                ? "jsonb_set(jsonb_set(@j::jsonb, '{id}', to_jsonb(uuidv7())), '{name}', to_jsonb(gen_random_uuid()::text))"
                : "jsonb_set(@j::jsonb, '{id}', to_jsonb(uuidv7()))";
        var ex = await fx.AsAppAsync(a, c => Sql.RaisesAsync(c,
            $"INSERT INTO app.{table} ({cols}) SELECT {cols} FROM jsonb_populate_record(NULL::app.{table}, {patched})", ("j", json)));
        Assert.Equal("42501", ex.SqlState);
    }
}
