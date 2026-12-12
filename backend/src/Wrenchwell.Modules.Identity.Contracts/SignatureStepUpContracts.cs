namespace Wrenchwell.Modules.Identity.Contracts;

/// <summary>The sign-in session a signature is given on (Run 3 R4b F62): its kind (staff, shared_device badge) and the shared-device flag.</summary>
/// <remarks>Run 9 R3-FIX A: <c>FirstSignedAt</c> is any first signing (the offline gate); <c>FirstTwoFactorSignedAt</c> the first signing given with the
/// credential and the second factor (the relaxed step-up gate).</remarks>
public sealed record SigningSession(Guid Id, Guid UserId, string Kind, bool SharedDeviceDeclared, DateTimeOffset? FirstSignedAt = null,
    DateTimeOffset? FirstTwoFactorSignedAt = null);

/// <summary>
/// Run 15 R1+R2 review fix (item 2; REC-30): the optional device check of a Part 11 signing, shared by the record paths (Retention) and the
/// work-order paths (Work). Checked only while the regulated records pack is on at <paramref name="siteId"/>; off by default (no effect); a
/// refusal is 403 signature_device_not_allowed naming its reason, never a failed attempt. A caller without a readable session passes null.
/// </summary>
public interface ISigningDeviceCheck
{
    Task EnsureAsync(Guid siteId, SigningSession? session, CancellationToken ct);
}

/// <summary>
/// Run 15 G4 (CSE-2; REC-33, SA16, REC-20, REC-31, F1603): the common pre-check of every signing entry that may verify a signer without the
/// ceremony's own factors (the ceremony itself and the badge PIN path): an open signing lock of the person refuses 403
/// signature_disabled_pending_reset (any level, not pack-gated); a credential block (must_change, or a password aged during the session while
/// the regulated records pack is on at the site) refuses 403 signature_credential_reset_pending. Read only; never a failed attempt; the caller
/// writes the required refusal row.
/// </summary>
public interface ISigningPreCheck
{
    Task EnsureMaySignAsync(Guid userId, Guid? siteId, CancellationToken ct = default);
}

/// <summary>
/// The signing step-up (Run 3 R4b, contract F63; Functional Spec Checklists v1 section 10, ruling D9): checks a fresh password,
/// the person's own PIN (the badge PIN; never a role PIN) or an authenticator code for one signature, REUSING the sign-in
/// verifiers. It never changes the password sign-in failure counter or lockout (throttling is the signing service's); a wrong PIN
/// counts against no badge (none is presented when signing, F164; the signing service pauses the PIN method per person, F167).
/// Nothing it is given is stored, logged or audited.
/// </summary>
public interface ISignatureStepUp
{
    Task<SigningSession?> SessionAsync(Guid sessionId, CancellationToken ct = default);

    Task<bool> VerifyPasswordAsync(Guid userId, string value, CancellationToken ct = default);

    /// <summary>The person's own active badge PIN; false for a person without one.</summary>
    Task<bool> VerifyPinAsync(Guid userId, string value, CancellationToken ct = default);

    Task<bool> HasPinAsync(Guid userId, CancellationToken ct = default);

    /// <summary>A current authenticator code of the person (a code works once: the replay guard of sign-in applies).</summary>
    Task<bool> VerifySecondFactorAsync(Guid userId, string code, CancellationToken ct = default);

    /// <summary>
    /// Run 9 R3 (PEN-21, PEN-22): stamps the session's first signing time once (a later call does not change a stamp already set).
    /// Run 9 R3-FIX A: <paramref name="authMethod"/> credential_and_second_factor also stamps the first two-component signing time once.
    /// True when this call set either stamp (so a first two-component signing after a one-component one is true as well), false otherwise.
    /// </summary>
    Task<bool> MarkFirstSignedAsync(Guid sessionId, DateTimeOffset at, string authMethod, CancellationToken ct = default);

    /// <summary>Run 9 R3 (K522): whether the person has a password here (an SSO-only person has none and cannot give a Part 11 password).</summary>
    Task<bool> HasPasswordAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Run 15 R2 (REC-15, PD9): whether the person has an active, verified authenticator app (the only Part 11 second component).</summary>
    Task<bool> HasAuthenticatorAppAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(true);

    /// <summary>Run 15 R2 (REC-20, F1603): whether the person's password must be changed before anything else (a recalled credential).</summary>
    Task<bool> MustChangeAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(false);

    /// <summary>
    /// Run 15 R3 (REC-31, spec Pack D R3 4.1): null when the person may sign, else must_change (every tenant, F1603) or expired (the password aged
    /// during a live session; only while the regulated records pack is on at <paramref name="siteId"/>, and never in the periodic review mode).
    /// </summary>
    async Task<string?> CredentialBlockAsync(Guid userId, Guid? siteId, CancellationToken ct = default) =>
        await MustChangeAsync(userId, ct) ? CredentialState.MustChange : null;

    /// <summary>Run 15 R2 (REC-30): the registry device of a mobile session (null for a browser session) and whether it is active.</summary>
    Task<(Guid? DeviceId, bool Active)> SessionDeviceAsync(Guid sessionId, CancellationToken ct = default) => Task.FromResult<(Guid?, bool)>((null, false));
}
