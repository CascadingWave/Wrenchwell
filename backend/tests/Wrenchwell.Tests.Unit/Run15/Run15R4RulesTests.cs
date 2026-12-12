using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Tests.Unit.Run15;

/// <summary>
/// Run 15 R4 (QA, red first; spec 4.1 to 4.6, 11 unit list; REC-47, REC-48, REC-49, REC-52): the pure decision functions, found by name through
/// reflection (the round's types do not exist yet, so this project compiles today), and the golden vector of the shipped v1 builder. QA seams (the
/// Developer honours them or raises them at Gate 4):
/// V1. ExternalSignerRule.Refuses(bool isSignOnly, string level, bool packOn, bool allowPart11): bool; ExternalSignerRule.Code =
///     "external_signer_part11_refused" (PD14: a sign-only account on a part11 slot with the pack on and the protected setting off).
/// V2. PolicyAckRules.Decide(bool packOn, string level, bool block, int? revisionInForce, IReadOnlyCollection&lt;int&gt; acknowledgedRevisions): string?
///     null = pass, "policy_ack_required" = refuse (one policy document; the service loops). revisionInForce null = no policy in force (pass).
///     PolicyAckRules.State(int? revisionInForce, IReadOnlyCollection&lt;int&gt; acknowledgedRevisions): "current" | "missing" | "no_policy" (the
///     signers report). PD19: only the exact revision in force counts; an earlier (or a later, upcoming) revision never does.
/// V3. PackOutsideSignatureLabel.For(string? layoutLabel): the layout string when it has text, else PackOutsideSignatureLabel.Default (spec 3.5).
/// V4. SigningStatementResolver.ResolveWithCustomer(JsonElement? signingStatements, DateOnly onDate, string? customerText, int customerVersion):
///     SigningStatementView? - the customer's text in force wins (code "customer", the approved setting's version); with no text, R1's Resolve;
///     SigningStatementResolver.CustomerCode = "customer", SettingKey = "regulated_records.signing_statement_text" (RC13).
/// V5. SigningGrantTrainingCheck.WarningCode(string? status, DateOnly? endedOn, DateOnly? expiresOn, DateOnly today): string? - null when the
///     qualification holds today (QualificationHolding.Holds), else ers_training_missing (no row), ers_training_revoked, ers_training_suspended,
///     ers_training_expired (an expiry before today).
/// Fixed dates only; synthetic content.
/// </summary>
public sealed class Run15R4RulesTests
{
    private static readonly string[] Assemblies =
        ["Wrenchwell.Modules.Retention", "Wrenchwell.Modules.Retention.Contracts", "Wrenchwell.Modules.Identity", "Wrenchwell.Modules.Identity.Contracts", "Wrenchwell.Modules.Work",
         "Wrenchwell.Modules.Work.Contracts", "Wrenchwell.SharedKernel", "Wrenchwell.Data", "Wrenchwell.Hosting"];

    private static Type Find(string name)
    {
        foreach (var a in Assemblies)
        {
            try
            {
                var t = Assembly.Load(a).GetTypes().FirstOrDefault(x => x.Name == name);
                if (t is not null) return t;
            }
            catch (FileNotFoundException)
            {
            }
        }

        Assert.Fail($"the type {name} exists (R4 seam)");
        return null!;
    }

    private static MethodInfo Method(Type t, string method, int parameters)
    {
        var m = t.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(x => x.Name == method && x.GetParameters().Length == parameters);
        Assert.True(m is not null, $"{t.Name}.{method} with {parameters} parameters is public static (R4 seam)");
        return m!;
    }

    private static object? Call(string type, string method, params object?[] args) => Method(Find(type), method, args.Length).Invoke(null, args);

    private static object? Const(string type, string name) =>
        Find(type).GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) ?? Find(type).GetProperty(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null);

    private static readonly DateOnly Today = new(2027, 1, 18);

    // ============================================================================ V1 ExternalSignerRule (REC-52, PD14)

    [Theory] // REC-52 (spec 4.6, 11): refused only for a sign-only account, part11, pack on and the setting off; a simple slot, the pack off, the setting on or a person never
    [InlineData(true, "part11", true, false, true)]
    [InlineData(true, "simple", true, false, false)]
    [InlineData(true, "part11", false, false, false)]
    [InlineData(true, "part11", true, true, false)]
    [InlineData(false, "part11", true, false, false)]
    [InlineData(false, "simple", false, true, false)]
    public void REC52_V1_GivenAccountLevelPackSetting_WhenRuleApplied_ThenRefusedOnlyForSignOnlyPart11(bool signOnly, string level, bool packOn, bool allow, bool refused) =>
        Assert.Equal(refused, (bool)Call("ExternalSignerRule", "Refuses", signOnly, level, packOn, allow)!);

    [Fact] // REC-52: the refusal code is the one the routes answer
    public void REC52_V1_GivenRule_WhenCodeRead_ThenExternalSignerPart11Refused() =>
        Assert.Equal("external_signer_part11_refused", Const("ExternalSignerRule", "Code"));

    // ============================================================================ V2 PolicyAckRules (REC-48, PD19)

    public static TheoryData<bool, string, bool, int?, int[], string?> GateTable => new()
    {
        { true, "part11", true, 2, [2], null },                    // the revision in force acknowledged: pass
        { true, "part11", true, 2, [1], "policy_ack_required" },   // PD19: an earlier revision never satisfies the newer one
        { true, "part11", true, 2, [3], "policy_ack_required" },   // an upcoming revision acknowledged early does not count for the one in force
        { true, "part11", true, 2, [], "policy_ack_required" },    // nothing acknowledged
        { true, "part11", true, null, [], null },                  // no policy in force: no block (RS-1)
        { true, "simple", true, 2, [], null },                     // simple level: never gated
        { true, "part11", false, 2, [], null },                    // block off (protected setting): pass, the report shows the gap
        { false, "part11", true, 2, [], null },                    // pack off at the site: pass
    };

    [Theory] // REC-48 (spec 4.2 item 4, 11 gate decision table): setting, policy present, revision in force, acknowledgment present
    [MemberData(nameof(GateTable))]
    public void REC48_V2_GivenGateInputs_WhenDecided_ThenRequiredOnlyWithoutExactRevision(bool packOn, string level, bool block, int? inForce, int[] acked, string? expected) =>
        Assert.Equal(expected, (string?)Call("PolicyAckRules", "Decide", packOn, level, block, inForce, (IReadOnlyCollection<int>)acked));

    [Theory] // REC-48 / REC-57 (spec 4.8 signers report): current, missing or no_policy
    [InlineData(2, new[] { 1, 2 }, "current")]
    [InlineData(2, new[] { 1 }, "missing")]
    [InlineData(1, new[] { 3 }, "missing")]
    [InlineData(null, new[] { 1 }, "no_policy")]
    public void REC48_V2_GivenAcknowledgments_WhenStateRead_ThenCurrentMissingOrNoPolicy(int? inForce, int[] acked, string expected) =>
        Assert.Equal(expected, (string?)Call("PolicyAckRules", "State", inForce, (IReadOnlyCollection<int>)acked));

    // ============================================================================ V3 PackOutsideSignatureLabel (REC-52, spec 3.5)

    [Fact] // REC-52 (spec 3.5, 11 outside label fallback): the default is the negation text; a layout string with text wins; blank falls back
    public void REC52_V3_GivenLayoutLabelOrNone_WhenLabelled_ThenLayoutElseDefault()
    {
        const string def = "Attached scan of a signature made outside this system. Not an electronic signature under this pack.";
        Assert.Equal(def, Const("PackOutsideSignatureLabel", "Default"));
        Assert.Equal(def, Call("PackOutsideSignatureLabel", "For", (string?)null));
        Assert.Equal(def, Call("PackOutsideSignatureLabel", "For", "   "));
        Assert.Equal("Contractor's paper sign-off (scan)", Call("PackOutsideSignatureLabel", "For", "Contractor's paper sign-off (scan)"));
    }

    // ============================================================================ V4 SigningStatementResolver with the customer setting (REC-48, RC13)

    private static JsonElement Items(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private const string Shipped = """[{"code":"default","version":1,"effective_from":"2026-11-29","citation":"21 CFR 11.50","text_status":"placeholder"}]""";

    private const string Supplied = """[{"code":"default","version":4,"effective_from":"2027-01-04","citation":"21 CFR 11.50","text_status":"supplied","body":"Supplied content statement (QA synthetic)."}]""";

    private static SigningStatementView? WithCustomer(string items, string? text, int version) =>
        (SigningStatementView?)Method(typeof(SigningStatementResolver), "ResolveWithCustomer", 4).Invoke(null, [Items(items), Today, text, version]);

    [Fact] // REC-48 item 8 (spec 11 resolver order): the customer's setting first, then a supplied content item, then none; the shipped placeholder never shows
    public void REC48_V4_GivenCustomerSettingAndContent_WhenResolved_ThenCustomerThenSuppliedThenNone()
    {
        Assert.Equal(new SigningStatementView("customer", 3, "Our own statement (QA synthetic)."), WithCustomer(Supplied, "Our own statement (QA synthetic).", 3));
        Assert.Equal(new SigningStatementView("default", 4, "Supplied content statement (QA synthetic)."), WithCustomer(Supplied, null, 0));
        Assert.Equal(new SigningStatementView("default", 4, "Supplied content statement (QA synthetic)."), WithCustomer(Supplied, "  ", 2));
        Assert.Null(WithCustomer(Shipped, null, 0));
        Assert.Equal(new SigningStatementView("customer", 1, "Our own statement (QA synthetic)."), WithCustomer(Shipped, "Our own statement (QA synthetic).", 1));
    }

    [Fact] // RC13: the code and the setting key are constants of the one owner
    public void REC48_V4_GivenResolver_WhenConstantsRead_ThenCustomerCodeAndKey()
    {
        Assert.Equal("customer", typeof(SigningStatementResolver).GetField("CustomerCode", BindingFlags.Public | BindingFlags.Static)?.GetValue(null));
        Assert.Equal("regulated_records.signing_statement_text", typeof(SigningStatementResolver).GetField("SettingKey", BindingFlags.Public | BindingFlags.Static)?.GetValue(null));
    }

    // ============================================================================ V5 SigningGrantTrainingCheck (REC-47)

    [Theory] // REC-47 (spec 4.1 item 3): the warning code of a person's training state today (2027-01-18)
    [InlineData(null, null, null, "ers_training_missing")]
    [InlineData("valid", null, null, null)]
    [InlineData("valid", null, "2027-01-18", null)]
    [InlineData("valid", null, "2027-01-17", "ers_training_expired")]
    [InlineData("expired", null, "2026-12-31", "ers_training_expired")]
    [InlineData("suspended", null, null, "ers_training_suspended")]
    [InlineData("revoked", null, null, "ers_training_revoked")]
    public void REC47_V5_GivenTrainingState_WhenChecked_ThenWarningCode(string? status, string? endedOn, string? expiresOn, string? expected) =>
        Assert.Equal(expected, (string?)Call("SigningGrantTrainingCheck", "WarningCode", status, endedOn is null ? null : DateOnly.Parse(endedOn, System.Globalization.CultureInfo.InvariantCulture),
            expiresOn is null ? null : DateOnly.Parse(expiresOn, System.Globalization.CultureInfo.InvariantCulture), Today));

    // ============================================================================ golden vector (REC-49-AC3, spec 4.3 item 4)

    private static readonly Guid Rec = Guid.Parse("01938a4e-0000-7000-8000-000000000001");
    private static readonly Guid Site = Guid.Parse("01938a4e-0000-7000-8000-0000000000aa");

    private const string Golden = """{"fields":{"root_cause":"worn seal"},"id":"01938a4e-0000-7000-8000-000000000001","record_type":"rr_test_inspection","record_version":1,"site_id":"01938a4e-0000-7000-8000-0000000000aa","status":"open","title":"RR-1"}""";

    private const string GoldenSha = "1BFA97B4C04F2666530C6837598C5A2AB3D6AC22DF62E4BFE78D945E9C3595F2";

    [Fact] // REC-49-AC3 (pin, green before and after R4): the shipped v1 builder of a pack record signature gives the same canonical text and hash as before the round (no ai_provenance key, PD21); the classifier verifies it
    public void REC49_AC3_GivenShippedBuilder_WhenGoldenRecordBuilt_ThenSameCanonicalTextHashAndVerified()
    {
        var row = new PackRecord { Id = Rec, SiteId = Site, Title = "RR-1", Status = "open", Fields = """{"root_cause":"worn seal"}""", RecordVersion = 1 };
        var type = new RecordType { Code = "rr_test_inspection" };
        var builder = typeof(Wrenchwell.Modules.Retention.PackRecordService).GetMethod("SignedContent", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static, [typeof(PackRecord), typeof(RecordType)]);
        Assert.True(builder is not null, "PackRecordService.SignedContent(PackRecord, RecordType) is the v1 builder (R1 PD4)");
        var content = (JsonElement)builder!.Invoke(null, [row, type])!;
        var canonical = CanonicalJson.Serialize(content);
        Assert.Equal(Golden, canonical);
        Assert.DoesNotContain("ai_provenance", canonical, StringComparison.Ordinal);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        Assert.Equal(GoldenSha, Convert.ToHexString(hash));
        var input = new SignatureVerifyInput(canonical, hash, Rec, "id", _ => (JsonElement?)content, null, e => SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalJson.Serialize(e))));
        Assert.Equal(VerifyResults.Verified, SignatureVerifier.Classify(input));
    }
}
