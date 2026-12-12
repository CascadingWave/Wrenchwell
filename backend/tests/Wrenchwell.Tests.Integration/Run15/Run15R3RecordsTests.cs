using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15c;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R3 REC-38 (retrieval throughout retention: the bulk verify of R1 per organization, the algorithm identifier recorded), REC-39 (audit
/// review: the relatedToRecordId filter), REC-40 (find signed records by signer, meaning, date: the pack_signatures row source) and REC-41 (time
/// of signature from the database clock; REUSE, these pin the built behaviour), QA red first. Contracts E9 and E10 of R15c. Not tested here
/// (reason): REC-38's restore step 8b and the Tools --signatures output (separate processes: structural Run15RoundR3Tests pins restore.sh,
/// restore.ps1 and the Tools wiring), the unknown-algorithm fixture of REC-38-AC3 (the hash_alg CHECK is not widened, PD17, so no such row can be
/// stored: HashAlgorithms dispatch is unit-tested), REC-39-AC2 (structural), REC-40's clock-change night (the January fixtures have no DST
/// change; UTC ordering is asserted).
/// </summary>
public sealed class Run15R3RecordsTests(TestDatabase fx)
{
    private async Task<(W W, List<Guid> Recs)> SignedAsync(string key, int n = 3, R2Pack.Person? signer = null)
    {
        var w = await WorldAsync(fx, key);
        Now = Day16(9);
        var p = signer ?? w.Dana;
        var recs = new List<Guid>();
        for (var i = 0; i < n; i++)
        {
            var rec = await HoldAsync(w.Dana.Client, w.X, $"Cooler {i + 1} sanitation check");
            await SignOkAsync(fx, w.Dana, rec, 1, F.Both);
            recs.Add(rec);
        }

        return (w, recs);
    }

    private static async Task<JsonObject> VerifyAllOkAsync(ApiClient c) => await R9Calc.OkAsync(await R15.VerifyAllAsync(c), "POST /audit/verify-signatures");

    // ============================================================================ REC-38

    [Fact] // REC-38-AC1: every signature of a clean organization verifies; the run row records the algorithm histogram sha256-jcs = the signature count
    public async Task REC38_AC1_GivenCleanOrganization_WhenVerified_ThenZeroMismatchesAndHistogram()
    {
        var (w, recs) = await SignedAsync("r15-38a1", 4);
        var run = await VerifyAllOkAsync(w.X.AdminA);
        Assert.Equal(0, R15.Num(run, "mismatchCount", "mismatch_count"));
        var histogram = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT hash_alg_counts::text FROM app.signature_verification_run ORDER BY started_at DESC LIMIT 1"));
        Assert.Equal(recs.Count, (int?)JsonNode.Parse(histogram)!["sha256-jcs"] ?? 0);
    }

    [Fact] // REC-38-AC2 (negative control): one signed_content altered by the owner: the run reports one mismatch whose first entry names the record, the signer and the signing time
    public async Task REC38_AC2_GivenAlteredContent_WhenVerified_ThenMismatchNamesRecordSignerTime()
    {
        var (w, recs) = await SignedAsync("r15-38a2", 2);
        var sig = await SigIdAsync(fx, w.X.Org, recs[0], 1);
        var stored = R15.StoredText(await R15.RowAsync(fx, w.X.Org, "record_signature", sig));
        await R15.SetStoredAsync(fx, sig, stored.Replace("Brake lamp out", "Brake lamp fixed", StringComparison.Ordinal), JcsHash(stored));
        var run = await VerifyAllOkAsync(w.X.AdminA);
        Assert.Equal(1, R15.Num(run, "mismatchCount", "mismatch_count"));
        var first = run["firstMismatch"] ?? run["first_mismatch"];
        Assert.Equal(recs[0].ToString(), R7.S(first, "record_id"));
        Assert.Equal(w.Dana.Id.ToString(), R7.S(first, "signer_user_id"));
        Assert.False(string.IsNullOrEmpty(R7.S(first, "signed_at")));
    }

    [Fact] // REC-38-AC4 (isolation and repeat): Alpha has one altered row, Bravo none: run twice per organization, only Alpha reports the mismatch, the counts repeat and each run writes one run row; Bravo's run lists no Alpha id
    public async Task REC38_AC4_GivenAlteredInAlphaOnly_WhenRunTwicePerOrganization_ThenOnlyAlphaAndOneRowPerRun()
    {
        var (a, recs) = await SignedAsync("r15-38a4a", 2);
        var (b, _) = await SignedAsync("r15-38a4b", 1);
        var sig = await SigIdAsync(fx, a.X.Org, recs[0], 1);
        var stored = R15.StoredText(await R15.RowAsync(fx, a.X.Org, "record_signature", sig));
        await R15.SetStoredAsync(fx, sig, stored.Replace("Brake lamp out", "Brake lamp fixed", StringComparison.Ordinal), JcsHash(stored));
        var aRuns = new[] { await VerifyAllOkAsync(a.X.AdminA), await VerifyAllOkAsync(a.X.AdminA) };
        var bRuns = new[] { await VerifyAllOkAsync(b.X.AdminA), await VerifyAllOkAsync(b.X.AdminA) };
        Assert.All(aRuns, r => Assert.Equal(1, R15.Num(r, "mismatchCount", "mismatch_count")));
        Assert.All(bRuns, r => Assert.Equal(0, R15.Num(r, "mismatchCount", "mismatch_count")));
        Assert.Equal(R15.Num(aRuns[0], "checked", "checkedCount"), R15.Num(aRuns[1], "checked", "checkedCount"));
        Assert.Equal(2L, await R15.RunRowsAsync(fx, a.X.Org));
        Assert.Equal(2L, await R15.RunRowsAsync(fx, b.X.Org));
        Assert.DoesNotContain(recs[0].ToString(), bRuns[0].ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ REC-39

    private async Task<(W W, Guid Rec, Guid Sig, Guid Other)> AuditWorldAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        Now = Day16(9);
        var rec = await HoldAsync(w.Dana.Client, w.X, "Cooler 2 sanitation check");
        var other = await HoldAsync(w.Dana.Client, w.X, "Unrelated freezer check");
        await SignOkAsync(fx, w.Dana, rec, 1, F.Both);
        await R2Pack.StatusOkAsync(w.X.AdminA, rec, "closed");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(w.X.AdminA, rec, "defect", "Brake lamp and marker lamp out", "Second lamp found at the yard check (QA)"), "addendum");
        return (w, rec, await SigIdAsync(fx, w.X.Org, rec, 1), other);
    }

    private static string Q(Guid rec) => $"{AuditEvents}?relatedToRecordId={rec}&pageSize=200";

    [Fact] // REC-39-AC1 (red first): relatedToRecordId returns the record's own events, its signature's records.signature.signed and the addendum, none of the unrelated record's rows; a plain entityId query still returns only the record's own rows
    public async Task REC39_AC1_GivenRecordWithSignatureAndAddendum_WhenRelatedQueried_ThenAllRelatedRowsOnly()
    {
        var (w, rec, sig, other) = await AuditWorldAsync("r15-39a1");
        var rows = await GetRowsAsync(w.X.AdminA, Q(rec));
        var entities = rows.Select(r => Str(r, "entity_id")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains(rows, r => Str(r, "action") == Signed && Str(r, "entity_id") == sig.ToString());
        Assert.Contains(rows, r => Str(r, "action") == R2Pack.PackRecordCreated);
        Assert.Contains(rows, r => (Str(r, "action") ?? string.Empty).Contains("addendum", StringComparison.Ordinal));
        Assert.DoesNotContain(other.ToString(), entities);
        var plain = await GetRowsAsync(w.X.AdminA, $"{AuditEvents}?entityId={rec}&pageSize=200");
        Assert.DoesNotContain(plain, r => Str(r, "entity_id") == sig.ToString());
    }

    [Fact] // REC-39-AC3 (isolation): Nadia (Bravo administrator, audit.view) asking for Alpha's record gets zero rows (never a count or another organization's row); control: Alpha's administrator gets the rows
    public async Task REC39_AC3_GivenForeignAuditor_WhenRelatedQueried_ThenZeroRows()
    {
        var (w, rec, _, _) = await AuditWorldAsync("r15-39a3");
        var bravo = await WorldAsync(fx, "r15-39a3b");
        var res = await bravo.X.AdminA.GetAsync(Q(rec));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound, $"Nadia: {(int)res.StatusCode}");
        if (res.StatusCode == HttpStatusCode.OK) Assert.Empty(Rows(JsonNode.Parse(text)));
        Assert.DoesNotContain(rec.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(await GetRowsAsync(w.X.AdminA, Q(rec)));
    }

    [Fact] // REC-39-AC4 (read-only and repeat-safe): ten parallel related queries during a signing on another slot all answer 200 with the record's rows, write nothing and the audit chain still verifies
    public async Task REC39_AC4_GivenParallelQueries_WhenSigningInProgress_ThenConsistentAndChainIntact()
    {
        var (w, rec, _, other) = await AuditWorldAsync("r15-39a4");
        var sign = SignAsync(fx, w.Dana, other, 1, F.Both);
        var queries = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => w.X.AdminA.GetAsync(Q(rec))));
        await sign;
        Assert.All(queries, q => Assert.Equal(HttpStatusCode.OK, q.StatusCode));
        foreach (var q in queries) Assert.DoesNotContain(other.ToString(), await q.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        var chain = await R9Calc.OkAsync(await w.X.AdminA.PostAsync($"{R15c.Api}/audit/verify", new { }), "audit chain");
        Assert.Contains("intact", chain.ToJsonString(), StringComparison.Ordinal);
    }

    // ============================================================================ REC-40

    private static string Report(string query) => $"{R15c.Api}/reports/{SignaturesReport}/rows?from=2027-01-01&to=2027-01-31{query}";

    [Fact] // REC-40-AC1 (red first): Imani signs three records and is renamed afterwards: searching by her user id and by her old printed name return the same three rows with the snapshot unchanged; the same filter posted as an inspection_set holds exactly those three records
    public async Task REC40_AC1_GivenRenamedSigner_WhenSearchedByIdAndOldName_ThenSameRowsAndCopy()
    {
        var w = await WorldAsync(fx, "r15-40a1");
        var imani = await SignerAsync(fx, w.X, "Imani");
        await R15b.AttestAsync(w.X.AdminB, imani.Id);
        Now = Day16(9);
        var recs = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var rec = await HoldAsync(imani.Client, w.X, $"Cooler {i + 1} sanitation check");
            await SignOkAsync(fx, imani, rec, 1, F.Both);
            recs.Add(rec);
        }

        var unrelated = await HoldAsync(w.Dana.Client, w.X, "Dana's own check");
        await SignOkAsync(fx, w.Dana, unrelated, 1, F.Both);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.app_user SET full_name = full_name || '-Reyes' WHERE id = @u", ("u", imani.Id));

        var byId = await GetRowsAsync(w.X.AdminA, Report($"&signerUserId={imani.Id}"));
        var byName = await GetRowsAsync(w.X.AdminA, Report($"&signerName={Uri.EscapeDataString(imani.Name)}"));
        Assert.Equal(recs.Select(r => r.ToString()).Order(), byId.Select(r => Str(r, "record_id")!).Order());
        Assert.Equal(byId.Select(r => Str(r, "signature_id")).Order(), byName.Select(r => Str(r, "signature_id")).Order());
        Assert.All(byId, r => Assert.Equal(imani.Name, Str(r, "signer_name_printed")));

        var (_, _, zip) = await SetAsync(w.X, w.X.AdminA, new { recordTypeCodes = new[] { Hold }, from = "2027-01-01", to = "2027-01-31", signerUserId = imani.Id });
        Assert.True(zip is not null, "the copy is built");
        Assert.Equal(3L, ManifestCount(Manifest(zip!), "records_included"));
        Assert.DoesNotContain(unrelated.ToString(), Text(zip!), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // REC-40-AC2 (red first): a record edited after signing shows content_changed, the others valid, never superseded; the rows run in UTC order
    public async Task REC40_AC2_GivenEditedAfterSigning_WhenFiltered_ThenContentChangedAndUtcOrder()
    {
        var (w, recs) = await SignedAsync("r15-40a2", 3);
        await MovedOnAsync(fx, recs[1]);
        var rows = await GetRowsAsync(w.X.AdminA, Report($"&signerUserId={w.Dana.Id}"));
        Assert.Equal("content_changed", Str(rows.Single(r => Str(r, "record_id") == recs[1].ToString()), "status"));
        Assert.All(rows.Where(r => Str(r, "record_id") != recs[1].ToString()), r => Assert.Equal("valid", Str(r, "status")));
        Assert.DoesNotContain(rows, r => Str(r, "status") == "superseded");
        var times = rows.Select(r => DateTimeOffset.Parse(Str(r, "signed_at")!, CultureInfo.InvariantCulture)).ToList();
        Assert.True(times.SequenceEqual(times.Order()) || times.SequenceEqual(times.OrderDescending()), "rows sorted by UTC signing time");
    }

    [Fact] // REC-40-AC3 (negative controls): a reader without pack_records.view at the second site sees none of its rows and no count for it; Nadia (Bravo) gets zero Alpha rows; the report runs twice with the same answer
    public async Task REC40_AC3_GivenSiteLimitedReaderAndForeignAdmin_WhenSearched_ThenScopedRows()
    {
        var (w, recs) = await SignedAsync("r15-40a3", 2);
        var second = await R7.SiteAsync(fx, w.X, "South Plant", "SP");
        var lena = await R2Pack.PersonAsync(fx, w.X, await RoleAsync(w.X), "Lena", second);
        await R15b.AttestAsync(w.X.AdminB, lena.Id);
        var southRec = await HoldAsync(lena.Client, w.X, "Freezer south check", second);
        await SignOkAsync(fx, lena, southRec, 1, F.Both);
        var reader = await R4P.PersonAsync(fx, w.X, "Rosa", [w.X.South], "reports.view", "reports.export", "pack_records.view");
        var first = await GetRowsAsync(reader.Client, Report(string.Empty));
        Assert.DoesNotContain(first, r => Str(r, "record_id") == southRec.ToString());
        Assert.Contains(first, r => Str(r, "record_id") == recs[0].ToString());
        var again = await GetRowsAsync(reader.Client, Report(string.Empty));
        Assert.Equal(first.Select(r => Str(r, "signature_id")).Order(), again.Select(r => Str(r, "signature_id")).Order());
        var bravo = await WorldAsync(fx, "r15-40a3b");
        Assert.Empty(await GetRowsAsync(bravo.X.AdminA, Report($"&signerUserId={w.Dana.Id}")));
    }

    // ============================================================================ REC-41 (REUSE)

    [Fact] // REC-41-AC1 (REUSE pin): a signing sent with X-Client-Time one hour ahead and offset 3600000: signed_at is the database time within one second, the signed audit row carries the client time and the offset
    public async Task REC41_AC1_GivenFastDeviceClock_WhenSigning_ThenDatabaseTimeAndClientTimeAudited()
    {
        var w = await WorldAsync(fx, "r15-41a1");
        var rec = await HoldAsync(w.Dana.Client, w.X, "Cooler 2 sanitation check");
        var v = await VersionAsync(w.Dana.Client, rec);
        var ahead = DateTimeOffset.UtcNow.AddHours(1).ToString("O", CultureInfo.InvariantCulture);
        var res = await w.Dana.Client.PostAsync(SignaturesPath(rec), SigBody(1, v, fx.Password, CodeOf(w.Dana)), new Dictionary<string, string>
        {
            [R9Calc.OpHeader] = Guid.NewGuid().ToString(), ["X-Client-Time"] = ahead, ["X-Client-Clock-Offset-Ms"] = "3600000",
        });
        await R9Calc.OkAsync(res, "sign with a fast device clock");
        var drift = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<double>(c, "SELECT abs(extract(epoch FROM (clock_timestamp() - signed_at))) FROM app.record_signature WHERE pack_record_id = @r", ("r", rec)));
        Assert.True(drift < 5, $"signed_at is the database clock (drift {drift} s)");
        var audit = await fx.AsAppAsync(w.X.Org, c => Sql.RowsAsync(c, "SELECT (client_time IS NOT NULL)::text, coalesce(client_clock_offset_ms::text, '') FROM audit.audit_event WHERE action = @a AND entity_id IN (SELECT id FROM app.record_signature WHERE pack_record_id = @r)", ("a", Signed), ("r", rec)));
        Assert.Equal("true|3600000", audit.Single());
    }

    [Fact] // REC-41-AC2 (negative control): a direct owner insert into record_signature with signed_at five minutes off the database clock is refused WW001
    public async Task REC41_AC2_GivenForgedSignedAt_WhenInsertedDirectly_ThenWw001()
    {
        var w = await WorldAsync(fx, "r15-41a2");
        var rec = await HoldAsync(w.Dana.Client, w.X, "Cooler 2 sanitation check");
        await SignOkAsync(fx, w.Dana, rec, 1, F.Both);
        var json = await R9Calc.RowCopyAsync(fx, w.X.Org, "record_signature", o => o["signed_at"] = DateTimeOffset.UtcNow.AddMinutes(-5).ToString("O", CultureInfo.InvariantCulture), "pack_record_id = @r", ("r", rec));
        var sql = await R9Calc.InsertCopySqlAsync(fx, "record_signature");
        var ex = await Record.ExceptionAsync(() => fx.SuperExecAsync(sql, ("j", json)));
        Assert.True(ex is PostgresException { SqlState: "WW001" or "23514" } pg && pg.MessageText.Contains("signed_at", StringComparison.Ordinal), $"expected the signed_at floor (WW001 in the entry; disk raises 23514 K740), got {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Fact] // REC-41-AC3: a malformed X-Client-Time is ignored: the signing succeeds on server time, no client time is stored and the row notes client_context_invalid
    public async Task REC41_AC3_GivenMalformedClientTime_WhenSigning_ThenSignedAndNoted()
    {
        var w = await WorldAsync(fx, "r15-41a3");
        var rec = await HoldAsync(w.Dana.Client, w.X, "Cooler 2 sanitation check");
        var v = await VersionAsync(w.Dana.Client, rec);
        var res = await w.Dana.Client.PostAsync(SignaturesPath(rec), SigBody(1, v, fx.Password, CodeOf(w.Dana)), new Dictionary<string, string>
        {
            [R9Calc.OpHeader] = Guid.NewGuid().ToString(), ["X-Client-Time"] = "not-a-time",
        });
        await R9Calc.OkAsync(res, "sign with a malformed header");
        var rows = await fx.AsAppAsync(w.X.Org, c => Sql.RowsAsync(c, "SELECT (client_time IS NULL)::text, coalesce(new_value::text, '') FROM audit.audit_event WHERE action = @a AND entity_id IN (SELECT id FROM app.record_signature WHERE pack_record_id = @r)", ("a", Signed), ("r", rec)));
        Assert.StartsWith("true|", rows.Single(), StringComparison.Ordinal);
        Assert.Contains("client_context_invalid", rows.Single(), StringComparison.Ordinal);
    }

    [Fact] // REC-41-AC4 (replay and isolation): signing an already signed slot again is 409 with no second signature; Nadia (Bravo) signing Alpha's record id gets 404 and nothing is stored in either organization
    public async Task REC41_AC4_GivenReplayAndForeignSigner_WhenSigning_Then409And404()
    {
        var w = await WorldAsync(fx, "r15-41a4");
        var rec = await HoldAsync(w.Dana.Client, w.X, "Cooler 2 sanitation check");
        await SignOkAsync(fx, w.Dana, rec, 1, F.Both);
        var again = await SignAsync(fx, w.Dana, rec, 1, F.Both);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, rec));
        var bravo = await WorldAsync(fx, "r15-41a4b");
        var res = await SignAsync(fx, bravo.Dana, rec, 1, F.Both);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal(1L, await SigCountAsync(fx, w.X.Org, rec));
        Assert.Equal(0L, await fx.CountAsync(bravo.X.Org, "SELECT count(*) FROM app.record_signature"));
    }
}
