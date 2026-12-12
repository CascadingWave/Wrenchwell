using System.Formats.Cbor;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fido2NetLib;
using Fido2NetLib.Objects;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// C-02 (D3, Identity addendum 3.2): the WebAuthn relying party. RP id is the host of Notifications:PublicBaseUrl (from
/// WW_PUBLIC_HOSTNAME) and the origin is its scheme, host and non-default port, unless Fido2:ServerDomain or
/// Fido2:Origins (comma list) are set. A host rename changes the RP id and invalidates every passkey (documented).
/// </summary>
public sealed record PasskeyOptions(string ServerDomain, IReadOnlyList<string> Origins)
{
    public static PasskeyOptions From(IConfiguration cfg)
    {
        Uri.TryCreate(cfg["Notifications:PublicBaseUrl"] ?? string.Empty, UriKind.Absolute, out var baseUrl);
        var domain = cfg["Fido2:ServerDomain"] is { Length: > 0 } d ? d.Trim().ToLowerInvariant() : baseUrl?.Host.ToLowerInvariant() ?? "localhost";
        var origins = (cfg["Fido2:Origins"] is { Length: > 0 } o ? o.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : baseUrl is null ? [] : [baseUrl.ToString()])
            .Select(Origin).Where(x => x is not null).Select(x => x!).Distinct(StringComparer.Ordinal).ToList();
        return new PasskeyOptions(domain, origins);
    }

    private static string? Origin(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var u) ? (u.IsDefaultPort ? $"{u.Scheme}://{u.Host}" : $"{u.Scheme}://{u.Host}:{u.Port}").ToLowerInvariant() : null;
}

/// <summary>A creation or request ceremony: the WebAuthn options (JSON) and the token that must come back with the answer.</summary>
public sealed record PasskeyCeremony(JsonElement Options, string ChallengeToken) { public override string ToString() => "PasskeyCeremony { [redacted] }"; /* Run 16 R3 (FX16-7): a credential member is never printed */ }

/// <summary>The result of adding a passkey: recovery codes only when it is the person's first second factor.</summary>
public sealed record PasskeyAdded(Guid FactorId, IReadOnlyList<string>? RecoveryCodes, SessionIssued? Session);

/// <summary>
/// C-02 (D3, Identity addendum section 3): passkeys as a SECOND factor only, never passwordless. Enrolment needs a
/// signed-in session (or the forced-enrolment ticket); sign-in needs the password-step ticket. Challenges are Data
/// Protection tokens bound to the person, the purpose, the sign-in ticket and five minutes of IClock time (no table).
/// User verification is required; attestation none. A signature counter that does not go up (stored above zero) marks
/// a suspected clone: the factor is switched off and audited. Failures count toward the account lockout like wrong
/// codes. Events: identity.passkey.registered|used|removed|clone_suspected.
/// </summary>
public sealed class PasskeyService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, IConfiguration cfg,
    IDataProtectionProvider protection, SignInService signIn, MfaService mfa)
{
    public const string Kind = "passkey";
    private const string RegisterPurpose = "register";
    private const string AssertPurpose = "assert";
    private static readonly TimeSpan ChallengeLife = TimeSpan.FromMinutes(5);
    private static readonly HashSet<string> KnownTransports = new(StringComparer.Ordinal) { "usb", "nfc", "ble", "internal", "hybrid", "smart-card" };

    private IDataProtector Tokens => protection.CreateProtector("ww.passkey.challenge.v1");

    private Fido2 Lib()
    {
        var o = PasskeyOptions.From(cfg);
        return new Fido2(new Fido2Configuration { RPID = o.ServerDomain, RPName = "Wrenchwell", Origins = new HashSet<string>(o.Origins, StringComparer.Ordinal) });
    }

    // ------------------------------------------------------------------------------------------------ enrolment

    /// <summary>Creation options for the signed-in person (ticket null) or the forced-enrolment ticket.</summary>
    public async Task<PasskeyCeremony> RegisterOptionsAsync(string? ticket, CancellationToken ct = default)
    {
        var opened = await mfa.EnterAsync(ticket, ct);
        try
        {
            var user = await mfa.CurrentUserAsync(ct);
            var existing = await OwnCredentialIdsAsync(user.Id, ct);
            var options = Lib().RequestNewCredential(new RequestNewCredentialParams
            {
                User = new Fido2User { Id = UserHandle(user), Name = user.Email, DisplayName = user.FullName },
                ExcludeCredentials = existing.Select(id => new PublicKeyCredentialDescriptor(id)).ToList(),
                AuthenticatorSelection = new AuthenticatorSelection { UserVerification = UserVerificationRequirement.Required, ResidentKey = ResidentKeyRequirement.Discouraged },
                AttestationPreference = AttestationConveyancePreference.None,
                PubKeyCredParams = [PubKeyCredParam.ES256, PubKeyCredParam.RS256, PubKeyCredParam.Ed25519],
            });
            var json = JsonSerializer.Serialize(options);
            if (opened) await db.CommitTenantScopeAsync(ct);
            return new PasskeyCeremony(JsonDocument.Parse(json).RootElement.Clone(), Token(RegisterPurpose, user, ticket, json));
        }
        catch
        {
            if (opened && db.InTenantScope) await db.RollbackTenantScopeAsync(ct);
            throw;
        }
    }

    /// <summary>Verifies the attestation and stores the passkey; issues recovery codes when it is the first second factor.</summary>
    public async Task<PasskeyAdded> RegisterConfirmAsync(string? ticket, string? challengeToken, JsonElement attestation, string? label, IPAddress? source, CancellationToken ct = default)
    {
        var opened = await mfa.EnterAsync(ticket, ct);
        try
        {
            var user = await mfa.CurrentUserAsync(ct);
            var optionsJson = ReadToken(challengeToken, RegisterPurpose, user, ticket)
                ?? throw new CodedException(400, "passkey_challenge_invalid", "The passkey request expired or does not belong to you. Start again.");
            var options = JsonSerializer.Deserialize<CredentialCreateOptions>(optionsJson)!;
            AuthenticatorAttestationRawResponse raw;
            try
            {
                raw = attestation.Deserialize<AuthenticatorAttestationRawResponse>() ?? throw new JsonException();
            }
            catch (JsonException)
            {
                throw RegistrationFailed();
            }

            if (AttestationFlags(raw) is { } flags && (flags & 0x04) == 0)
            {
                throw new CodedException(400, "passkey_uv_required", "This passkey cannot confirm it is you (no PIN or biometric). Use another passkey or the authenticator app.");
            }

            RegisteredPublicKeyCredential cred;
            try
            {
                cred = await Lib().MakeNewCredentialAsync(new MakeNewCredentialParams
                {
                    AttestationResponse = raw, OriginalOptions = options,
                    IsCredentialIdUniqueToUserCallback = async (args, c) => !await db.Set<Passkey>().AnyAsync(p => p.CredentialId == args.CredentialId, c),
                }, ct);
            }
            catch (Fido2VerificationException)
            {
                throw RegistrationFailed();
            }

            var first = !await db.Set<MfaFactor>().AnyAsync(f => f.UserId == user.Id && f.Active && f.VerifiedAt != null, ct);
            var now = clock.UtcNow;
            var name = (string.IsNullOrWhiteSpace(label) ? "Passkey" : label.Trim());
            if (name.Length > 60) throw new ValidationException("label", "Use at most 60 characters for the passkey name.");
            var transports = (cred.Transports ?? []).Select(t => TransportName(t)).Where(t => t is not null && KnownTransports.Contains(t)).Select(t => t!).Distinct().Take(8).ToArray();
            var factor = new MfaFactor { OrgId = user.OrgId, Id = Ids.New(), UserId = user.Id, Kind = Kind, Label = name, EnrolledAt = now, VerifiedAt = now, Active = true };
            var passkey = new Passkey
            {
                OrgId = user.OrgId, Id = Ids.New(), MfaFactorId = factor.Id, CredentialId = cred.Id, PublicKey = cred.PublicKey, SignCount = cred.SignCount,
                AuthenticatorDescription = name, RegisteredAt = now, Transports = transports, Aaguid = cred.AaGuid == Guid.Empty ? null : cred.AaGuid,
                BackupEligible = cred.IsBackupEligible, BackedUp = cred.IsBackedUp, UvInitialized = true,
            };
            db.Add(factor);
            db.Add(passkey);
            IReadOnlyList<string>? codes = first ? await mfa.IssueRecoveryCodesAsync(user, ct) : null;
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
            {
                // the credential is registered already (here or in another organization): the same neutral answer
                db.Entry(factor).State = EntityState.Detached;
                db.Entry(passkey).State = EntityState.Detached;
                throw RegistrationFailed();
            }

            await audit.WriteAsync(new AuditEntry("identity.passkey.registered", "mfa_factor", factor.Id, null,
                new { label = name, aaguid = passkey.Aaguid, transports, backed_up = passkey.BackedUp }), ct);
            SessionIssued? session = ticket is not null ? await signIn.IssueSessionAsync(user, "staff", source, ct) : null;
            if (opened) await db.CommitTenantScopeAsync(ct);
            return new PasskeyAdded(factor.Id, codes, session);
        }
        catch
        {
            if (opened && db.InTenantScope) await db.RollbackTenantScopeAsync(ct);
            throw;
        }
    }

    // ------------------------------------------------------------------------------------------------ sign-in

    /// <summary>Request options after the password step: only this person's passkeys; 409 when they have none.</summary>
    public async Task<PasskeyCeremony> AssertOptionsAsync(string? ticket, CancellationToken ct = default)
    {
        var (orgId, userId) = signIn.ReadTicket(ticket, "mfa") ?? throw new UnauthenticatedException("The sign-in step expired. Start again.");
        await db.BeginTenantScopeAsync(orgId, ct);
        try
        {
            actor.OrgId = orgId;
            var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == userId && u.Status == "active", ct) ?? throw new UnauthenticatedException();
            var ids = await OwnCredentialIdsAsync(user.Id, ct);
            if (ids.Count == 0) throw new CodedException(409, "passkey_not_available", "No passkey is set up for this account. Use your authenticator code or a recovery code.");
            var options = Lib().GetAssertionOptions(new GetAssertionOptionsParams
            {
                AllowedCredentials = ids.Select(id => new PublicKeyCredentialDescriptor(id)).ToList(), UserVerification = UserVerificationRequirement.Required,
            });
            var json = JsonSerializer.Serialize(options);
            await db.CommitTenantScopeAsync(ct);
            return new PasskeyCeremony(JsonDocument.Parse(json).RootElement.Clone(), Token(AssertPurpose, user, ticket, json));
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(ct);
            throw;
        }
    }

    /// <summary>
    /// The second step by passkey. Lockout and failure counting are those of the authenticator code; a correct passkey
    /// during a lockout is refused. Returns signed_in with a session, failed, locked or clone_suspected.
    /// </summary>
    public async Task<SignInResult> VerifyAsync(string? ticket, string? challengeToken, JsonElement assertion, IPAddress? source, CancellationToken ct = default)
    {
        var (orgId, userId) = signIn.ReadTicket(ticket, "mfa") ?? throw new UnauthenticatedException("The sign-in step expired. Start again.");
        await db.BeginTenantScopeAsync(orgId, ct);
        try
        {
            actor.OrgId = orgId;
            actor.SourceAddress = source;
            actor.Source = "ui";
            var user = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == userId && u.Status == "active", ct) ?? throw new UnauthenticatedException();
            signIn.SetActorFor(user);
            var credential = await db.Set<Credential>().SingleAsync(c => c.UserId == user.Id, ct);
            if (credential.LockedUntil is { } locked && locked > clock.UtcNow)
            {
                await db.CommitTenantScopeAsync(ct);
                return new SignInResult("locked", LockedUntil: locked);
            }

            var outcome = await CheckAssertionAsync(user, ticket, challengeToken, assertion, ct);
            SignInResult result;
            if (outcome.Factor is { } used)
            {
                credential.FailedAttempts = 0;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry("identity.passkey.used", "mfa_factor", used.Id, null, new { label = used.Label }), ct);
                result = new SignInResult("signed_in", Session: await signIn.IssueSessionAsync(user, "staff", source, ct, sharedDevice: signIn.TicketShared(ticket)));
            }
            else
            {
                await audit.WriteAsync(new AuditEntry(SecurityActions.MfaFailed, "app_user", user.Id, null, new { method = "passkey" }), ct);
                result = await signIn.RegisterFailureFor(user, credential, "wrong_passkey", ct);
                if (outcome.CloneSuspected) result = new SignInResult("clone_suspected"); // RF1-01: also when the failure reached the lockout threshold
            }

            await db.CommitTenantScopeAsync(ct);
            return result;
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(ct);
            throw;
        }
    }

    private sealed record AssertionOutcome(MfaFactor? Factor, bool CloneSuspected);

    private async Task<AssertionOutcome> CheckAssertionAsync(AppUser user, string? ticket, string? challengeToken, JsonElement assertion, CancellationToken ct)
    {
        var (optionsJson, issuedMs) = ReadTokenIssued(challengeToken, AssertPurpose, user, ticket);
        if (optionsJson is null) return new AssertionOutcome(null, false);
        AuthenticatorAssertionRawResponse raw;
        try
        {
            raw = assertion.Deserialize<AuthenticatorAssertionRawResponse>() ?? throw new JsonException();
        }
        catch (JsonException)
        {
            return new AssertionOutcome(null, false);
        }

        var rows = await (from f in db.Set<MfaFactor>()
                          join p in db.Set<Passkey>() on f.Id equals p.MfaFactorId
                          where f.UserId == user.Id && f.Active && f.VerifiedAt != null && f.Kind == Kind
                          select new { Factor = f, Passkey = p }).ToListAsync(ct);
        var match = rows.FirstOrDefault(r => r.Passkey.CredentialId.AsSpan().SequenceEqual(raw.RawId));
        if (match is null) return new AssertionOutcome(null, false);
        // CR-05: a challenge is single-use: one issued before this passkey's last successful use is refused (covers
        // authenticators whose counter stays 0, where the counter rule below cannot see a replay)
        if (match.Passkey.LastUsedAt is { } lastUsed && issuedMs <= lastUsed.ToUnixTimeMilliseconds()) return new AssertionOutcome(null, false);
        var stored = (uint)Math.Max(0, match.Passkey.SignCount);
        VerifyAssertionResult verified;
        try
        {
            // the signature, origin, RP id hash, challenge and user verification are checked here; the counter rule is ours
            verified = await Lib().MakeAssertionAsync(new MakeAssertionParams
            {
                AssertionResponse = raw, OriginalOptions = JsonSerializer.Deserialize<AssertionOptions>(optionsJson)!,
                StoredPublicKey = match.Passkey.PublicKey, StoredSignatureCounter = 0,
                IsUserHandleOwnerOfCredentialIdCallback = (_, _) => Task.FromResult(true),
            }, ct);
        }
        catch (Fido2VerificationException)
        {
            return new AssertionOutcome(null, false);
        }

        if (stored > 0 && verified.SignCount <= stored)
        {
            // a signed assertion whose counter did not go up: a cloned authenticator is suspected, the factor is switched off
            match.Factor.Active = false;
            // CR-01: when no other verified second factor remains, the account would fall back to password-only sign-in or
            // to a forced setup open to whoever holds the password: the credential is locked until an administrator acts
            var othersLeft = await db.Set<MfaFactor>().AnyAsync(f => f.UserId == user.Id && f.Active && f.VerifiedAt != null && f.Id != match.Factor.Id, ct);
            if (!othersLeft)
            {
                var credential = await db.Set<Credential>().SingleAsync(c => c.UserId == user.Id, ct);
                credential.LockedUntil = clock.UtcNow.AddYears(100);
            }

            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("identity.passkey.clone_suspected", "mfa_factor", match.Factor.Id, null,
                new { stored_counter = stored, presented_counter = verified.SignCount, account_locked = !othersLeft }), ct);
            return new AssertionOutcome(null, true);
        }

        match.Passkey.SignCount = verified.SignCount;
        match.Passkey.LastUsedAt = clock.UtcNow;
        match.Factor.LastUsedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        return new AssertionOutcome(match.Factor, false);
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private async Task<List<byte[]>> OwnCredentialIdsAsync(Guid userId, CancellationToken ct) =>
        await (from f in db.Set<MfaFactor>()
               join p in db.Set<Passkey>() on f.Id equals p.MfaFactorId
               where f.UserId == userId && f.Active && f.VerifiedAt != null && f.Kind == Kind
               select p.CredentialId).ToListAsync(ct);

    /// <summary>The WebAuthn user handle: derived from the organization and person ids, never stored.</summary>
    private static byte[] UserHandle(AppUser user) => SHA256.HashData(Encoding.UTF8.GetBytes($"wrenchwell-passkey-user:{user.OrgId:N}:{user.Id:N}"));

    private string Token(string purpose, AppUser user, string? ticket, string optionsJson)
    {
        var payload = JsonSerializer.Serialize(new TokenPayload(purpose, user.OrgId, user.Id, TicketHash(ticket), clock.UtcNow.Add(ChallengeLife).ToUnixTimeSeconds(), optionsJson,
            clock.UtcNow.ToUnixTimeMilliseconds()));
        return Tokens.Protect(payload);
    }

    /// <summary>The options JSON of a valid token for this person, purpose and ticket, or null (tampered, expired, someone else's).</summary>
    private string? ReadToken(string? token, string purpose, AppUser user, string? ticket) => ReadTokenIssued(token, purpose, user, ticket).Options;

    /// <summary>As <see cref="ReadToken"/>, with the instant the token was issued (Unix ms; 0 for a token of an older format).</summary>
    private (string? Options, long Issued) ReadTokenIssued(string? token, string purpose, AppUser user, string? ticket)
    {
        if (string.IsNullOrWhiteSpace(token)) return (null, 0);
        try
        {
            var p = JsonSerializer.Deserialize<TokenPayload>(Tokens.Unprotect(token));
            if (p is null || p.P != purpose || p.O != user.OrgId || p.U != user.Id || p.T != TicketHash(ticket)) return (null, 0);
            return clock.UtcNow.ToUnixTimeSeconds() > p.E ? (null, 0) : (p.Opt, p.I);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return (null, 0);
        }
    }

    private static string TicketHash(string? ticket) => ticket is null ? string.Empty : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket)));

    private sealed record TokenPayload(string P, Guid O, Guid U, string T, long E, string Opt, long I = 0);

    private static CodedException RegistrationFailed() => new(400, "passkey_registration_failed", "The passkey could not be added. Try again or use another passkey.");

    /// <summary>The flags byte of the attestation's authenticator data (offset 32), or null when it cannot be read.</summary>
    private static byte? AttestationFlags(AuthenticatorAttestationRawResponse raw)
    {
        try
        {
            var reader = new CborReader(raw.Response.AttestationObject, CborConformanceMode.Lax);
            var n = reader.ReadStartMap();
            for (var i = 0; n is null || i < n; i++)
            {
                if (reader.PeekState() == CborReaderState.EndMap) break;
                var key = reader.ReadTextString();
                if (key == "authData")
                {
                    var authData = reader.ReadByteString();
                    return authData.Length > 32 ? authData[32] : null;
                }

                reader.SkipValue();
            }
        }
        catch (Exception ex) when (ex is CborContentException or InvalidOperationException)
        {
            return null;
        }

        return null;
    }

    private static string? TransportName(AuthenticatorTransport t) => JsonSerializer.Serialize(t).Trim('"');
}
