using System.Text.Json;
using System.Text.Json.Nodes;
using Fido2NetLib;
using Fido2NetLib.Objects;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round C, C-02: proves the test helper <see cref="SoftAuthenticator"/> itself against Fido2NetLib 4.3.2 directly (no
/// product code, no database), so a red PasskeyTests result means the product, not the helper. Registration with
/// attestation "none" and UV, then an assertion with a higher counter are accepted; a bad signature and a wrong origin are
/// refused by the library (negative controls of the helper's knobs).
/// </summary>
public sealed class SoftAuthenticatorSelfTests
{
    private const string Origin = "https://localhost";

    private static readonly Fido2 Lib = new(new Fido2Configuration { RPID = "localhost", RPName = "Wrenchwell QA", Origins = new HashSet<string> { Origin } });

    private static CredentialCreateOptions CreationOptions() => Lib.RequestNewCredential(new RequestNewCredentialParams
    {
        User = new Fido2User { Id = [1, 2, 3, 4], Name = "qa@example.test", DisplayName = "QA" },
        ExcludeCredentials = [],
        AuthenticatorSelection = new AuthenticatorSelection { UserVerification = UserVerificationRequirement.Required, ResidentKey = ResidentKeyRequirement.Discouraged },
        AttestationPreference = AttestationConveyancePreference.None,
        PubKeyCredParams = [PubKeyCredParam.ES256],
    });

    private static JsonObject AsJson<T>(T value) => JsonNode.Parse(JsonSerializer.Serialize(value))!.AsObject();

    private static async Task<RegisteredPublicKeyCredential> RegisterAsync(SoftAuthenticator a, CredentialCreateOptions options, string origin = Origin)
    {
        var raw = JsonSerializer.Deserialize<AuthenticatorAttestationRawResponse>(a.Register(AsJson(options), origin).ToJsonString())!;
        return await Lib.MakeNewCredentialAsync(new MakeNewCredentialParams
        {
            AttestationResponse = raw, OriginalOptions = options, IsCredentialIdUniqueToUserCallback = (_, _) => Task.FromResult(true),
        });
    }

    private static Task<VerifyAssertionResult> AssertAsync(JsonObject assertion, AssertionOptions options, RegisteredPublicKeyCredential cred, uint stored) =>
        Lib.MakeAssertionAsync(new MakeAssertionParams
        {
            AssertionResponse = JsonSerializer.Deserialize<AuthenticatorAssertionRawResponse>(assertion.ToJsonString())!,
            OriginalOptions = options, StoredPublicKey = cred.PublicKey, StoredSignatureCounter = stored,
            IsUserHandleOwnerOfCredentialIdCallback = (_, _) => Task.FromResult(true),
        });

    private static AssertionOptions RequestOptions(RegisteredPublicKeyCredential cred) => Lib.GetAssertionOptions(new GetAssertionOptionsParams
    {
        AllowedCredentials = [new PublicKeyCredentialDescriptor(cred.Id)], UserVerification = UserVerificationRequirement.Required,
    });

    [Fact]
    public async Task C02_Helper_GivenSoftAuthenticator_WhenRegisteredAndAssertedThroughFido2_ThenAccepted()
    {
        using var a = new SoftAuthenticator { Counter = 0 };
        var cred = await RegisterAsync(a, CreationOptions());
        Assert.Equal(a.CredentialId, cred.Id);
        Assert.Equal(0u, cred.SignCount);

        var options = RequestOptions(cred);
        a.Counter = 4;
        var result = await AssertAsync(a.GetAssertion(AsJson(options), Origin, "localhost"), options, cred, 0);
        Assert.Equal(4u, result.SignCount);
    }

    [Fact]
    public async Task C02_Helper_GivenBadSignatureOrWrongOrigin_WhenCheckedByFido2_ThenRefused()
    {
        using var a = new SoftAuthenticator();
        await Assert.ThrowsAnyAsync<Exception>(() => RegisterAsync(a, CreationOptions(), "https://evil.example"));
        var cred = await RegisterAsync(a, CreationOptions());
        var options = RequestOptions(cred);
        a.Counter = 2;
        await Assert.ThrowsAnyAsync<Exception>(() => AssertAsync(SoftAuthenticator.WithBadSignature(a.GetAssertion(AsJson(options), Origin, "localhost")), options, cred, 0));
        using var noUv = new SoftAuthenticator { UserVerified = false };
        await Assert.ThrowsAnyAsync<Exception>(() => RegisterAsync(noUv, CreationOptions()));
    }
}
