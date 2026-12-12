using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Tests.Unit.Run15;

/// <summary>
/// Run 15 R1 (QA, red first; spec 4.7, 3.4, PD3, PD4; REC-09, REC-10): the one classifier SignatureVerifier.Classify (compile-only stub until
/// the round lands). The hash is the product's sha256-jcs (SHA-256 of the RFC 8785 text). QA reading of the input contract (stub doc): SubjectKey
/// is the PROPERTY NAME of the subject id inside the stored content ("id" for a pack record); LiveForSchema is called with the schema read from
/// the STORED text ("v1" when it has no content_schema key); a null LiveForSchema, or one answering null, means no live rebuild applies
/// (superseded_stored_only). Synthetic content only; no clock.
/// </summary>
public sealed class SignatureVerifierTests
{
    private static readonly Guid Rec = Guid.Parse("01938a4e-0000-7000-8000-000000000001");
    private static readonly Guid Other = Guid.Parse("01938a4e-0000-7000-8000-000000000002");

    private static byte[] Hash(JsonElement e) => SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalJson.Serialize(e)));

    private static JsonElement El(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static JsonObject V1(Guid id, string status = "open", string rootCause = "worn seal") => new()
    {
        ["fields"] = new JsonObject { ["root_cause"] = rootCause }, ["id"] = id.ToString(), ["record_type"] = "rr_test_inspection", ["record_version"] = 1,
        ["site_id"] = "01938a4e-0000-7000-8000-0000000000aa", ["status"] = status, ["title"] = "RR-1",
    };

    private static JsonObject V2(Guid id, string status = "open", string entryCode = "P-1")
    {
        var o = V1(id, status);
        o["content_schema"] = "v2";
        o["entries"] = new JsonArray(new JsonObject { ["seq"] = 1, ["kind"] = "point", ["status"] = "active", ["ref_entry_id"] = null, ["fields"] = new JsonObject { ["code"] = entryCode } });
        return o;
    }

    /// <summary>An input whose stored text is <paramref name="stored"/> hashed honestly (unless <paramref name="hashOf"/> names another text).</summary>
    private static SignatureVerifyInput Input(JsonObject? stored, JsonObject? live, Guid? subject = null, string? lockedStatus = null, string? hashOf = null, List<string>? calls = null,
        bool noLive = false)
    {
        var text = stored?.ToJsonString();
        var hash = Hash(El(hashOf ?? text ?? "{}"));
        Func<string, JsonElement?>? liveFn = noLive ? null : schema =>
        {
            calls?.Add(schema);
            return live is null ? null : El(live.ToJsonString());
        };
        return new SignatureVerifyInput(text, hash, subject ?? Rec, "id", liveFn, lockedStatus, Hash);
    }

    // ============================================================================ the order of the results (REC-10 design)

    [Fact] // REC-10 / K521: no stored content answers content_not_stored, never verified
    public void REC10_AC2_GivenNoStoredContent_WhenClassified_ThenContentNotStored() =>
        Assert.Equal(VerifyResults.ContentNotStored, SignatureVerifier.Classify(Input(null, V1(Rec))));

    [Fact] // REC-10-AC2: an untouched signature verifies (the verifier can say yes)
    public void REC10_AC2_GivenUntouched_WhenClassified_ThenVerified() =>
        Assert.Equal(VerifyResults.Verified, SignatureVerifier.Classify(Input(V1(Rec), V1(Rec))));

    [Fact] // REC-10-AC2: a live field changed at the signed version answers changed_after_signing
    public void REC10_AC2_GivenLiveFieldChanged_WhenClassified_ThenChangedAfterSigning() =>
        Assert.Equal(VerifyResults.ChangedAfterSigning, SignatureVerifier.Classify(Input(V1(Rec), V1(Rec, rootCause: "operator error"))));

    [Fact] // REC-10-AC2: stored text that no longer hashes to record_hash answers stored_content_altered (named differently from a live change)
    public void REC10_AC2_GivenStoredTextAltered_WhenClassified_ThenStoredContentAltered() =>
        Assert.Equal(VerifyResults.StoredContentAltered, SignatureVerifier.Classify(Input(V1(Rec, rootCause: "worn gasket"), V1(Rec), hashOf: V1(Rec).ToJsonString())));

    [Fact] // REC-10-AC1: a copied row whose stored content names another subject answers signature_subject_mismatch, checked BEFORE the live compare (the live rebuild differs too)
    public void REC10_AC1_GivenStoredSubjectDiffers_WhenClassified_ThenSubjectMismatchBeforeLiveCompare() =>
        Assert.Equal(VerifyResults.SignatureSubjectMismatch, SignatureVerifier.Classify(Input(V1(Rec), V1(Other, rootCause: "other"), subject: Other)));

    [Fact] // REC-10-AC3 / PD4: a stored content_schema this build does not know answers content_schema_unsupported, never verified, even when the live rebuild is byte-equal
    public void REC10_AC3_GivenUnknownSchema_WhenClassified_ThenContentSchemaUnsupported()
    {
        var v9 = V1(Rec);
        v9["content_schema"] = "v9";
        Assert.Equal(VerifyResults.ContentSchemaUnsupported, SignatureVerifier.Classify(Input(v9, v9)));
    }

    [Fact] // spec 4.7 order: no content beats an unknown schema; an unknown schema beats an altered hash; an altered hash beats a subject mismatch
    public void REC10_GivenSeveralFaults_WhenClassified_ThenFirstInOrderWins()
    {
        Assert.Equal(VerifyResults.ContentNotStored, SignatureVerifier.Classify(Input(null, null, subject: Other)));
        var v9 = V1(Rec);
        v9["content_schema"] = "v9";
        Assert.Equal(VerifyResults.ContentSchemaUnsupported, SignatureVerifier.Classify(Input(v9, V1(Rec), subject: Other, hashOf: "{}")));
        Assert.Equal(VerifyResults.StoredContentAltered, SignatureVerifier.Classify(Input(V1(Rec), V1(Rec), subject: Other, hashOf: "{}")));
    }

    [Fact] // REC-12 / spec 4.9: no live rebuild (a superseded work-order signature, checked stored-only) answers superseded_stored_only when the stored text hashes
    public void REC12_GivenNoLiveRebuild_WhenClassified_ThenSupersededStoredOnly()
    {
        Assert.Equal(VerifyResults.SupersededStoredOnly, SignatureVerifier.Classify(Input(V1(Rec), null, noLive: true)));
        Assert.Equal(VerifyResults.SupersededStoredOnly, SignatureVerifier.Classify(Input(V1(Rec), null)));
        Assert.Equal(VerifyResults.StoredContentAltered, SignatureVerifier.Classify(Input(V1(Rec), null, noLive: true, hashOf: "{}"))); // stored-only still checks the hash
    }

    // ============================================================================ the locked-status rule (PD3, REC-10-AC4)

    [Theory] // REC-10-AC4 (D2) rule table: locked at the signed version, the live status may be the stored status or the locked status; anything else is changed_after_signing; without a lock the status must match
    [InlineData("open", "locked", "locked", VerifyResults.Verified)]
    [InlineData("open", "open", "locked", VerifyResults.Verified)]
    [InlineData("open", "closed", "locked", VerifyResults.ChangedAfterSigning)]
    [InlineData("open", "locked", null, VerifyResults.ChangedAfterSigning)]
    [InlineData("reviewed", "locked", "locked", VerifyResults.Verified)]
    [InlineData("reviewed", "open", "locked", VerifyResults.ChangedAfterSigning)]
    public void REC10_AC4_GivenLockedStatusRule_WhenClassified_ThenTable(string storedStatus, string liveStatus, string? lockedStatus, string expected) =>
        Assert.Equal(expected, SignatureVerifier.Classify(Input(V1(Rec, storedStatus), V1(Rec, liveStatus), lockedStatus: lockedStatus)));

    [Fact] // REC-10-AC4: the locked status is accepted for the status only; a field changed on a locked record is still changed_after_signing
    public void REC10_AC4_GivenLockedRecordWithFieldChange_WhenClassified_ThenChangedAfterSigning() =>
        Assert.Equal(VerifyResults.ChangedAfterSigning, SignatureVerifier.Classify(Input(V1(Rec), V1(Rec, "locked", "operator error"), lockedStatus: "locked")));

    // ============================================================================ v1 and v2 (PD4, REC-09-AC2)

    [Fact] // PD4: the builder is picked from the STORED text: no content_schema key = v1, "v2" = v2
    public void REC09_AC2_GivenStoredSchema_WhenClassified_ThenLiveRebuiltWithThatSchema()
    {
        var calls = new List<string>();
        Assert.Equal(VerifyResults.Verified, SignatureVerifier.Classify(Input(V1(Rec), V1(Rec), calls: calls)));
        Assert.Equal(VerifyResults.Verified, SignatureVerifier.Classify(Input(V2(Rec), V2(Rec), calls: calls)));
        Assert.Equal(["v1", "v2"], calls);
    }

    [Fact] // REC-09-AC2: a v2 signature whose entry changed answers changed_after_signing; untouched it verifies
    public void REC09_AC2_GivenV2EntryChanged_WhenClassified_ThenChangedAfterSigning()
    {
        Assert.Equal(VerifyResults.ChangedAfterSigning, SignatureVerifier.Classify(Input(V2(Rec), V2(Rec, entryCode: "P-9"))));
        Assert.Equal(VerifyResults.Verified, SignatureVerifier.Classify(Input(V2(Rec), V2(Rec))));
    }

    [Fact] // PD4 proof (unit half): an old v1 signature of a record that has entries is never re-hashed: it verifies against the v1 rebuild, and its hash is the hash of the v1 object byte for byte
    public void PD4_GivenOldV1SignatureOfEntryBearingRecord_WhenClassified_ThenVerifiedAgainstV1()
    {
        var calls = new List<string>();
        var stored = V1(Rec);
        var input = Input(stored, V1(Rec), calls: calls);
        Assert.Equal(Convert.ToHexString(Hash(El(V1(Rec).ToJsonString()))), Convert.ToHexString(input.RecordHash)); // detector: the v1 object is byte-stable
        Assert.DoesNotContain(SignatureVerifier.SchemaKey, stored.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(VerifyResults.Verified, SignatureVerifier.Classify(input));
        Assert.Equal(["v1"], calls);
    }

    [Fact] // PD4: the constants the stored text is read by
    public void PD4_GivenConstants_WhenRead_ThenSchemaKeyAndV2() => Assert.Equal(("content_schema", "v2"), (SignatureVerifier.SchemaKey, SignatureVerifier.SchemaV2));
}
