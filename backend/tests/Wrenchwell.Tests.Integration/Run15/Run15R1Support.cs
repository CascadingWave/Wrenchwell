using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 round R1 QA helpers (Pack D signature foundation, REC-01 to REC-14), written red first: routes are JSON over HTTP, new columns and the
/// new table SQL text, nothing names a C# type the round adds (the project compiles before the round exists). Synthetic data only. Reuses R2Pack
/// and R3Sig (the test_pack fixture: test_pack_slotted_action slots 1 authored, 2 reviewed, 3 approved; test_pack_vehicle_hold slot 1 optional),
/// R12Rec (a fresh layout pack per organization: two required slots, lock_on_signing, entry kinds point (not post_lock) and follow_up (post_lock))
/// and R9Clk (ONE mutable clock; the entries' dates run on 2027-01-18, R3Sig.Day16). The entries' "rr_test" fixture is read as those fixtures
/// (spec 11 names a fixture pack record type; any pack-owned type exercises the same code path). QA seams (the Developer honours them or raises
/// them at Gate 4):
/// Q1. Views (spec 4.4, 4.11): a slot signature (POST answer and GET /pack-records/{id}/signatures items) carries meaningLabel (the stored
///     snapshot); GET /pack-records/{id}/print answers signatures[{slotNo, signerName, meaningLabel, meaning, signedAt, level, recordVersion,
///     versionCurrent}] in slot order.
/// Q2. Bulk verify (spec 4.9): POST /api/v1/audit/verify-signatures (audit.view, X-Client-Operation-Id) answers {checked, verified, mismatchCount,
///     counts{&lt;result&gt;: n}, firstMismatch{store, kind, signatureId, recordId, signerUserId, signedAt, result} or null, mismatches[], finishedAt};
///     camelCase alternatives checkedCount/verifiedCount are accepted. A mismatch at a site the caller cannot see carries no ids and the text
///     "at sites you cannot see".
/// Q3. Settings (spec 4.1): GET /api/v1/regulated-records/settings answers the notice (code, version, statements, turnsOn), the pinned content
///     version (version, citation, effectiveFrom) and the switch (state, reason); read here by text so the nesting is the Developer's.
/// Q4. Policy (spec 4.6): GET /pack-records/{id}/signature-policy?slotNo= gains signerName, recordVersion, recordTitle, contentSummary, statement,
///     meanings[{code, label}].
/// Q5. Switch blockers (spec 4.2): GET /packs/{id}/switch-blockers gains offStatements (array of statements, each with its text).
/// </summary>
public static class R15
{
    private const string V1 = R2Pack.V1;
    public const string VerifyAll = V1 + "/audit/verify-signatures";
    public const string Settings = V1 + "/regulated-records/settings";
    public const string RrPack = "regulated_records";
    public const string RrNotice = "regulated_records.scope";
    public const string Problem404 = R2Pack.Problem404;

    public const string VerifiedAll = "records.signature.verifiedall";
    public const string RegulatedRefused = "records.regulatedaction.refused";
    public const string Printed = "records.packrecord.printed";
    public const string PartiallySigned = "record_partially_signed";
    public const string MeaningRetired = "signature_meaning_retired";

    // ------------------------------------------------------------------------------------------- rows

    public static Task<JsonObject> RowAsync(TestDatabase fx, Guid org, string table, Guid id) =>
        fx.AsAppAsync(org, async c => (JsonNode.Parse(await Sql.ScalarAsync<string>(c, $"SELECT to_jsonb(t)::text FROM app.{table} t WHERE id = @i", ("i", id))) as JsonObject)!);

    public static string StoredText(JsonObject row)
    {
        var content = row["signed_content"];
        Assert.True(content is not null, "the signature row stores its content");
        return content is JsonValue v && v.TryGetValue<string>(out var s) ? s : content!.ToJsonString();
    }

    /// <summary>Owner-context harness (superuser, triggers off): the stored content of a record signature replaced by <paramref name="text"/>, its hash re-computed (sha256-jcs).</summary>
    public static async Task SetStoredAsync(TestDatabase fx, Guid sig, string text, byte[]? hash = null)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var type = await Sql.ScalarAsync<string>(owner, "SELECT format_type(atttypid, atttypmod) FROM pg_attribute WHERE attrelid = 'app.record_signature'::regclass AND attname = 'signed_content'");
        await fx.SuperExecWithoutTriggersAsync($"UPDATE app.record_signature SET signed_content = @t::{type}, record_hash = @h WHERE id = @s", ("t", text), ("h", hash ?? R3Sig.JcsHash(text)), ("s", sig));
    }

    /// <summary>The stored content with <paramref name="change"/> applied, written back with an honest hash (a forged but self-consistent row).</summary>
    public static async Task RewriteStoredAsync(TestDatabase fx, Guid org, Guid sig, Action<JsonObject> change)
    {
        var o = (JsonNode.Parse(StoredText(await RowAsync(fx, org, "record_signature", sig))) as JsonObject)!;
        change(o);
        await SetStoredAsync(fx, sig, o.ToJsonString());
    }

    public static Task<long> RecSigCountAsync(TestDatabase fx, Guid org, Guid record) => fx.CountAsync(org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", record));

    public static Task<long> AuditCountAsync(TestDatabase fx, Guid org, string action) => fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", action));

    // ------------------------------------------------------------------------------------------- the Signature meaning list

    /// <summary>(value id, row_version, label, list id) of the "Signature meaning" value <paramref name="code"/>.</summary>
    public static async Task<(Guid Id, int RowVersion, string Label, Guid List)> MeaningAsync(TestDatabase fx, Guid org, string code)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT v.id::text, v.row_version::text, v.label, l.id::text FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
            WHERE l.name = 'Signature meaning' AND v.code = @c
            """, ("c", code)));
        Assert.True(rows.Count == 1, $"the Signature meaning value {code} exists: {rows.Count}");
        var p = rows[0].Split('|');
        return (Guid.Parse(p[0]), int.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), p[2], Guid.Parse(p[3]));
    }

    public static async Task RelabelAsync(TestDatabase fx, R9Calc.Ctx x, string code, string label)
    {
        var v = await MeaningAsync(fx, x.Org, code);
        var sort = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<int>(c, "SELECT sort_order FROM app.config_list_value WHERE id = @i", ("i", v.Id)));
        await R9Calc.OkAsync(await x.AdminA.PutAsync($"{V1}/config/values/{v.Id}",
            new Dictionary<string, object?> { ["code"] = null, ["label"] = label, ["sortOrder"] = sort, ["rowVersion"] = v.RowVersion, ["note"] = "Wording agreed with quality (QA)" }), $"relabel {code} {label}");
    }

    public static async Task DeactivateAsync(TestDatabase fx, R9Calc.Ctx x, string code)
    {
        var v = await MeaningAsync(fx, x.Org, code);
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"{V1}/config/values/{v.Id}/deactivate", new { note = "Meaning retired by quality (QA)" }), $"deactivate {code}");
    }

    // ------------------------------------------------------------------------------------------- bulk verify (Q2)

    public static Task<HttpResponseMessage> VerifyAllAsync(ApiClient c, string? op = null) => R9Calc.OpPostAsync(c, VerifyAll, new { }, op);

    public static int? Num(JsonNode? o, params string[] keys) => keys.Select(k => o?[k] is JsonValue v && v.TryGetValue<int>(out var n) ? (int?)n : null).FirstOrDefault(n => n is not null);

    public static int CountOf(JsonObject run, string result) => Num(run["counts"], result) ?? Num(run["counts"]?["byResult"], result) ?? 0;

    public static Task<long> RunRowsAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.signature_verification_run");

    // ------------------------------------------------------------------------------------------- regulated_records content (Q3)

    public static string ShippedRrFolder => Path.Combine(Path.GetDirectoryName(R12Pack.ShippedFolder)!, RrPack);

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>The shipped regulated_records content loaded (loaded or unchanged); the pack id.</summary>
    public static async Task<Guid> RrLoadedAsync(TestDatabase fx)
    {
        Assert.True(Directory.Exists(ShippedRrFolder), $"the regulated records content folder ships: {ShippedRrFolder} (spec 3.3)");
        await Gate.WaitAsync();
        try
        {
            var report = await R12Pack.Loader().LoadFolderAsync(ShippedRrFolder);
            Assert.All(report.Files, f => Assert.True(f.Outcome is PackFileOutcome.Loaded or PackFileOutcome.Unchanged, "the regulated records content loads: " + R12Pack.Show(f)));
        }
        finally
        {
            Gate.Release();
        }

        return await R12Pack.PackIdAsync(fx, RrPack);
    }

    public static Task<HttpResponseMessage> RrSwitchAsync(ApiClient admin, Guid packId, string state, Guid? site = null, string reason = "Start validation pilot", params object[] confirmations) =>
        R12Pack.SwitchAsync(admin, packId, state, site, reason, confirmations);

    /// <summary>regulated_records on for the organization (notice v1 confirmed) at <see cref="R9Clk.Now"/>.</summary>
    public static async Task<Guid> RrOnAsync(TestDatabase fx, R9Calc.Ctx x, string reason = "Start validation pilot")
    {
        var id = await RrLoadedAsync(fx);
        await R9Calc.OkAsync(await RrSwitchAsync(x.AdminA, id, "on", null, reason, R12Pack.Confirmation(RrNotice, 1)), "regulated_records on (notice v1 confirmed)");
        return id;
    }

    // ------------------------------------------------------------------------------------------- misc

    public static Task<HttpResponseMessage> PrintAsync(ApiClient c, Guid record) => c.GetAsync($"{R2Pack.PackRecords}/{record}/print");

    public static JsonObject[] Arr(JsonNode? n, string key) => n?[key] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    public static async Task<string> NotFoundAsync(HttpResponseMessage res, string what)
    {
        var body = await Inv.NotFoundBodyAsync(res, what);
        Assert.Contains(Problem404, body, StringComparison.Ordinal);
        return body;
    }

    /// <summary>The nightly records job of the organization run once now (forced) on the mutable-clock job services; (status, failure_detail).</summary>
    public static async Task<(string Status, string Detail)> NightlyAsync(TestDatabase fx, Guid org)
    {
        var sp = R9Clk.JobServices;
        var jobs = sp.GetService<OrganizationJobs>() ?? ActivatorUtilities.CreateInstance<OrganizationJobs>(sp);
        var id = await jobs.RunNightlyIfDueAsync(org, force: true, CancellationToken.None);
        Assert.True(id is not null, "the forced nightly job ran");
        var row = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT status, coalesce(failure_detail, '') FROM app.background_job_record WHERE id = @i", ("i", id!.Value)));
        var p = row.Single().Split('|', 2);
        return (p[0], p[1]);
    }

    public static bool Is2xx(HttpResponseMessage r) => (int)r.StatusCode is >= 200 and < 300;

    public static HttpStatusCode Status(HttpResponseMessage r) => r.StatusCode;
}
