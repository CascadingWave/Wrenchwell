using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using E = Wrenchwell.Tests.Integration.Run15.R15e;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5 QA helpers for FX16-38 (malformed pack content), FX16-44 (procedure revision), FX16-45 (calibration job on the order view) and
/// FX16-46/47 (offers and by-source on the calibration view). Synthetic data only; fixed calendar dates (the R15e worlds at 2027-03-02, R9Clk).
/// Malformed content is persisted edge state: it is written by superuser SQL into the content row of a PRIVATE food-shaped copy pack
/// (R15e.CopyWorldAsync, a unique pack code per test), never into the shipped food pack other tests read (the RefrigerantR3Ref26 pattern).
/// The loader would refuse such content; the test proves the readers never throw on an installed copy that is malformed.
/// </summary>
public static class R5Cal
{
    public const string V1 = "/api/v1";
    public const string Offers = V1 + "/pack-records/offers";
    public const string BySource = V1 + "/pack-records/by-source";
    public const string DraftFrom = V1 + "/pack-records/draft-from";
    public const string Documents = V1 + "/documents";

    /// <summary>FX16-44: the one 422 code (hidden, absent, unapproved and foreign revisions alike).</summary>
    public const string RevisionInvalid = "procedure_revision_invalid";

    /// <summary>The content row of <paramref name="packId"/> (a private copy: one version).</summary>
    public static Task<Guid> ContentVersionIdAsync(TestDatabase fx, Guid org, Guid packId) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM platform.pack_content_version WHERE pack_id = @p ORDER BY created_at DESC LIMIT 1", ("p", packId)));

    /// <summary>
    /// Sets <paramref name="path"/> (below the item) of the item of <paramref name="arrayKey"/> whose code is <paramref name="itemCode"/> to the JSON
    /// <paramref name="json"/> in every content row of the private copy <paramref name="packId"/> (set-up: an altered installed copy).
    /// </summary>
    public static async Task SetItemAsync(TestDatabase fx, Guid packId, string arrayKey, string itemCode, string[] path, string json)
    {
        var n = await fx.SuperExecWithoutTriggersAsync("""
            UPDATE platform.pack_content_version v
            SET content = jsonb_set(v.content,
                ARRAY[@k, (SELECT (e.i - 1)::text FROM jsonb_array_elements(v.content -> @k) WITH ORDINALITY e(x, i) WHERE e.x ->> 'code' = @c LIMIT 1)] || @p::text[],
                @j::jsonb, true)
            WHERE v.pack_id = @pk AND v.content IS NOT NULL
              AND EXISTS (SELECT 1 FROM jsonb_array_elements(v.content -> @k) e(x) WHERE e.x ->> 'code' = @c)
            """, ("k", arrayKey), ("c", itemCode), ("p", path), ("j", json), ("pk", packId));
        Assert.True(n >= 1, $"set-up: the copy {packId} carries {arrayKey} item {itemCode} (rows changed {n})");
    }

    /// <summary>Puts <paramref name="json"/> as the FIRST element of <paramref name="arrayKey"/> in the private copy (a malformed sibling read first).</summary>
    public static async Task PrependAsync(TestDatabase fx, Guid packId, string arrayKey, string json)
    {
        var n = await fx.SuperExecWithoutTriggersAsync("""
            UPDATE platform.pack_content_version v SET content = jsonb_set(v.content, ARRAY[@k], jsonb_build_array(@j::jsonb) || (v.content -> @k), true)
            WHERE v.pack_id = @pk AND v.content IS NOT NULL AND jsonb_typeof(v.content -> @k) = 'array'
            """, ("k", arrayKey), ("j", json), ("pk", packId));
        Assert.True(n >= 1, $"set-up: the copy {packId} carries the array {arrayKey}");
    }

    /// <summary>The stored JSON at <paramref name="path"/> of the item (set-up control: the alteration is in place).</summary>
    public static async Task<string> ItemJsonAsync(TestDatabase fx, Guid org, Guid packId, string arrayKey, string itemCode) =>
        await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT (SELECT e.x FROM jsonb_array_elements(v.content -> @k) e(x) WHERE e.x ->> 'code' = @c LIMIT 1)::text
            FROM platform.pack_content_version v WHERE v.pack_id = @p ORDER BY v.created_at DESC LIMIT 1
            """, ("k", arrayKey), ("c", itemCode), ("p", packId)));

    /// <summary>The body text of a 500 (for the message of a failed "no exception" assertion).</summary>
    public static async Task<string> ShowAsync(HttpResponseMessage r) => $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}";

    public static JsonObject[] Arr(JsonNode? n, string key) => n?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    /// <summary>The work order view (GET /work-orders/{id}).</summary>
    public static Task<HttpResponseMessage> OrderAsync(ApiClient c, Guid wo) => c.GetAsync($"{V1}/work-orders/{wo}");

    public static Task<HttpResponseMessage> OffersAsync(ApiClient c, string kind, Guid id) => c.GetAsync($"{Offers}?kind={kind}&id={id}");

    public static Task<HttpResponseMessage> BySourceAsync(ApiClient c, string kind, Guid id) => c.GetAsync($"{BySource}?kind={kind}&id={id}");

    /// <summary>The offer list of an answer: the "offers" or "items" array, or the answer itself when it is an array.</summary>
    public static JsonObject[] OfferItems(JsonNode? n) =>
        n is JsonArray a ? [.. a.OfType<JsonObject>()] : Arr(n, "offers") is { Length: > 0 } o ? o : Arr(n, "items");

    /// <summary>The E world's code of a shipped item (C of R15e).</summary>
    public static string C(E.W w, string code) => E.C(w, code);
}
