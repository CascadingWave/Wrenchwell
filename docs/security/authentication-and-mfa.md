# Authentication and multi-factor sign-in

Authentication is real in every environment; nothing is mocked (`docs/podium/stack-rules.md` section 1). Code lives in
`backend/src/Wrenchwell.Modules.Identity/` and `backend/src/Wrenchwell.Api/`.

## Passwords

- **Hashing.** Passwords are hashed with the `PasswordHasher` from Microsoft.Extensions.Identity.Core (PBKDF2), behind
  Wrenchwell's own stores on its own tables (decision D07; `SignInService.cs`). When the hasher reports that a stored
  hash uses older parameters, it is re-hashed on the next successful sign-in.
- **No account enumeration by timing or message.** An unknown or inactive email still runs a hash verification
  against a dummy hash, and the answer is the same generic failure as a wrong password (`SignInService.cs`; test
  `PLT13_GivenWrongPasswordOrUnknownEmail_WhenSigningIn_ThenSameGeneric401` in
  `backend/tests/Wrenchwell.Tests.Integration/Api/IdentityApiTests.cs`).
- **Policy.** Minimum length and history depth come from the organization's configuration, and a bundled list of
  common passwords is refused (`PasswordPolicy` in `UserAndRoleServices.cs`, `common-passwords.txt`). The product
  ships no password-length number in code: values are configuration and rule data.
- **Lockout.** After the organization's threshold of failed attempts the account is locked for the configured minutes,
  doubling with repeated lockouts (capped), the lock is audited and administrators are notified (`SignInService.cs`
  `RegisterFailureAsync`; test `PLT13_GivenThresholdWrongPasswords_WhenSigningIn_ThenLocked423WithLockedUntil`).
  Failed second-factor codes count toward the same lock.

## Multi-factor sign-in (TOTP)

- **Algorithm.** Time-based one-time passwords per RFC 6238 (HMAC-SHA1, 30-second step, 6 digits, 20-byte random
  secret), implemented in Wrenchwell's own code on System.Security.Cryptography and tested with the RFC vectors
  (decision D08; `Crypto.cs`, `backend/tests/Wrenchwell.Tests.Unit/TotpTests.cs`). Comparison is fixed-time.
- **No replay.** A code is accepted once per time step; the accepted step is stored and an earlier or equal step is
  refused (`SignInService.cs` `VerifyTotpAsync`). The tolerance window is rule data (`mfa.totp_window_steps`).
- **Secret storage.** The TOTP secret is stored encrypted with ASP.NET Core Data Protection (`MfaAndSessions.cs`).
- **Recovery codes.** A set of single-use recovery codes is issued at enrolment (count from rule data); use is audited.
- **When MFA is required.** A user with an active factor is always asked for it. A user without one is sent to
  enrolment when the security rule `mfa.required_for_staff` is on (`SignInService.cs`). Because this is rule data, the
  licensee or Orchestrator should confirm its approved value for each installation.
- **Operators of the platform console** have their own MFA in the operator realm
  (`backend/src/Wrenchwell.Modules.Platform/OperatorAuthService.cs`; tests in
  `backend/tests/Wrenchwell.Tests.Integration/Operator/OperatorRealmTests.cs`).

## Passkeys as a second factor (Run 2 C-02, decision D3)

- A passkey (WebAuthn, through Fido2NetLib 4.3.2) is a SECOND factor equal to the authenticator app, never a way in
  without the password: every passkey route needs the password-step ticket, the first-time-setup ticket or a signed-in
  session (`PasskeyService`, `backend/src/Wrenchwell.Modules.Identity/Passkeys.cs`). Adding one from My account needs
  the signed-in session only, like adding an authenticator app (ruling Q1).
- The second step lists the person's methods (`totp`, `passkey`, `recovery`) only after the password was accepted; a
  wrong password gives the same answer whether or not the account has a passkey.
- User verification (PIN or biometric) is required, attestation is "none", the resident key is discouraged. Challenges
  are Data Protection tokens bound to the person, the purpose, the sign-in ticket and 5 minutes (no table).
- The relying party id is the host of the public address `Notifications:PublicBaseUrl` (in the compose set this is
  `WW_PUBLIC_URL`, whose host is `WW_PUBLIC_HOSTNAME`; override `Fido2:ServerDomain`, environment
  `WW_Fido2__ServerDomain`) and the origin is that address's scheme, host and port (override `Fido2:Origins`, a comma
  list, environment `WW_Fido2__Origins`; `Passkeys.cs` `PasskeyOptions`). Note: `deploy/compose.yaml` does not pass
  `WW_Fido2__*` to the containers, so in the compose set the overrides have no effect and the public address applies. **Renaming the host invalidates every passkey**: people
  then use their authenticator app or recovery codes, or an administrator resets their second factor, and add the
  passkey again (docs/install/README.md, docs/runbooks/upgrade.md).
- Recovery codes are issued when the passkey is the person's FIRST second factor (the forced setup, or a person with no
  other factor); a second passkey or a passkey next to an authenticator app issues none.
- The signature counter: when the stored counter is above zero and a validly signed answer does not raise it, a cloned
  authenticator is suspected; the answer is refused (`passkey_clone_suspected`), the passkey is switched off and the
  event is audited. Wrong passkey answers count toward the same lockout as wrong codes; a correct passkey during a
  lockout is refused.
- Removing the only second factor is refused; removing a passkey keeps its row as history. Audit events:
  `identity.passkey.registered`, `identity.passkey.used`, `identity.passkey.removed`, `identity.passkey.clone_suspected`.
- Credential ids are unique across the whole installation (M026); a duplicate gives the neutral
  `passkey_registration_failed`. No metadata service is configured, so Fido2NetLib makes no outbound call.
- Not walked: a real hardware security key and phone authenticators (the E2E uses the Chromium virtual authenticator).
  The packaged proxy's `Permissions-Policy` sets `usb=()`; WebAuthn does not use WebUSB, but a hardware-key walk is
  listed for Gate 5. Tests: `C02_*` in `backend/tests/Wrenchwell.Tests.Integration/Run2/PasskeyTests.cs`.

## Sessions

- **Server-side sessions.** The session cookie holds an organization id and a random token; only the SHA-256 of the
  token is stored (`Crypto.cs` `Tokens`, `MfaAndSessions.cs` `SessionService`). Each request re-validates the session:
  organization active, user active, idle and absolute expiry not passed. Idle and absolute lifetimes come from the
  organization's configuration.
- **Cookie.** Name `__Host-ww_session` when TLS is on (`Web:SecureCookies` = true), `ww_session` on the plain-HTTP
  development stack; HttpOnly, SameSite=Lax, Path `/` (decision D09; `backend/src/Wrenchwell.Api/Infrastructure/Pipeline.cs`
  `WebOptions`, `backend/src/Wrenchwell.Api/Endpoints/IdentityEndpoints.cs`). **The licensee must set
  `WW_Web__SecureCookies=true` in production**: it defaults to false, and without it cookies are not marked Secure.
- **Sign-out and revocation.** Users can see and revoke their own sessions; administrators can revoke a user's
  sessions; deactivation ends sessions at the next request.
- **Intermediate tickets** between the password step and the MFA step are protected with Data Protection and expire
  after 10 minutes (`SignInService.cs`).
- **Sliding idle expiry, at most once a minute, race-safe** (session slide fix, 2026-10-31). When a request arrives more
  than one minute after the session's last activity, last activity moves to now and the idle expiry moves by the same
  idle window, never past the absolute expiry. Staff (`MfaAndSessions.cs` `SessionService.SlideAsync`) and operator
  console (`OperatorAuthService.ValidateAsync`) sessions use the same rule. The session list (`GET /api/v1/account/sessions`)
  shows the last activity from the same row.

### Closure note: session slide race (fix 2026-10-31, branch `fix/20261031-session-slide-race`)

- **Defect.** Found by the recorded narrated walkthrough (5 of 31 steps failed): the first page load after more than a
  minute idle answered HTTP 412 and the app showed "This record was changed by someone else" (`/roles`,
  `/asset-classes`, `/assets`, `/labels/formats`, `/imports`, `/audit/events`, `/records/holds` and others, always among
  the first calls after a pause). The browser fires several API calls at once after an idle pause; each validated the same
  session and did a tracked save on the session row. The losers failed the row_version concurrency token
  (`DbUpdateConcurrencyException`, or SQLSTATE 40001 from `platform.tg_bump_row_version`), which the pipeline maps to 412.
  The fast suites never idle for a minute, so they never showed it.
- **Fix.** The session is read untracked and every write during validation is one conditional UPDATE that never throws:
  the slide matches only while last activity is still more than a minute old, so exactly one of the parallel requests
  moves it and the others match no row and read the winner's idle expiry. Ending an expired, deactivated or role-widened
  badge session matches only while `ended_at` is null, so every parallel caller gets 401 and the session is ended once.
  The rules themselves (once a minute, idle window, absolute cap, ended reasons) are unchanged.
- **Same pattern elsewhere (sweep).** API key `last_used_at` was stamped by a tracked save on every keyed request, so
  parallel requests with one key answered 412 even without an idle gap; it is now one conditional UPDATE that only moves
  forward (`ServiceAccounts.cs` `ApiKeyValidator`). Checked and not affected: every `GET` handler (none writes; notification
  unread count, notification preferences, branding, tenant limits status, scan resolve, pack content and the audit and
  records lists are reads only), the keep-alive endpoints (staff and operator: they return the claim set by validation,
  which is where the slide happens), the access-denied audit event a refused GET writes (serialized by the
  `audit_chain_head` row lock, no failure), and the tenant usage counter (an atomic upsert). There is no user "last seen"
  column (the user list derives last sign-in from sessions) and no server-side grid-preference storage in S1. Not changed (POST actions, listed only): revoking another person's session or ending all of a user's
  sessions loads those rows tracked, so a slide committing between that read and the save can still answer 412 to the
  administrator's action; retrying succeeds.
- **Tests.** `backend/tests/Wrenchwell.Tests.Integration/Identity/SessionSlideRaceTests.cs`: 10 parallel staff GETs after
  a two-minute idle (three rounds; all 200, exactly one slide, idle window kept, session list shows the new last
  activity, no second slide inside the minute); 10 parallel GETs on an idle-expired session (all 401, ended once as
  `timed_out`); 8 parallel operator console GETs after an idle (three rounds, then sign-out still works); 8 parallel GETs
  with one API key (three rounds, last used stamped). All 4 red on the trunk code (`ee6643c`), green after the fix.

## Cross-site request forgery (CSRF)

Double-submit cookie plus Origin check (decision D20; `Pipeline.cs` `CsrfMiddleware`):

- A random 32-byte `XSRF-TOKEN` cookie (readable by the web app, SameSite=Strict) is issued.
- Every unsafe request (anything but GET, HEAD, OPTIONS) under `/api` must echo it in the `X-XSRF-TOKEN` header,
  compared in fixed time; a present `Origin` header must match the request host. Otherwise the request is refused with
  403 before it reaches any handler.
- Test: `CSRF_GivenUnsafeApiRequestWithoutXsrfHeader_WhenPosting_Then403` in `IdentityApiTests.cs`.
- A request without an `Origin` header is not refused on that ground alone (the token check still applies).
- One exemption (Run 2 C-01, decision D2): a form-encoded POST to the SAML Assertion Consumer Service
  `/api/v1/auth/sso/saml/acs` skips the header and Origin checks, because the identity provider's auto-submitted form is
  cross-site by design. A JSON POST to the same path keeps them. Test: `SamlSignInTests.C01_AC4_*` enumerates every public
  POST route and expects 403 everywhere but the ACS.

## Single sign-on (OpenID Connect, PLT-14)

- Configured per organization by its administrator (`Federation.cs`): issuer, authorization endpoint, token endpoint,
  JWKS address, client id and client secret. Addresses must be absolute `https`. No discovery document is fetched.
- Authorization code flow with PKCE and a nonce; state is protected and time-limited with Data Protection and bound to
  the browser with a short-lived HttpOnly cookie (`ConfigEndpoints.cs`).
- The server calls only the configured token endpoint and JWKS address; the identity token is validated for issuer,
  audience, signature and lifetime, and the nonce must match.
- The client secret is stored encrypted with Data Protection, never returned and redacted in the audit trail.

## Single sign-on (SAML 2.0, Run 2 C-01, decisions D1 and D2)

- Service-provider initiated, one identity provider per organization, on the same Single sign-on page as OIDC. The
  administrator pastes the IdP metadata (or the signing certificates in PEM); it is parsed with DTDs prohibited and no
  resolver, and **nothing is fetched** (no egress). Library: ITfoxtec.Identity.Saml2 (BSD-3-Clause), used only in
  `backend/src/Wrenchwell.Modules.Identity/Saml.cs`, which makes no HTTP call (structural test `Run2RoundDTests`).
- Signing certificates: one or two (rollover), RSA 2048+ or EC P-256+, unexpired; audited by SHA-256 fingerprint only.
  The SP entityID defaults to `{public base}/saml/<org code>`; the SP metadata is at
  `/api/v1/auth/sso/saml/metadata?org=<code>` (WantAssertionsSigned).
- Start: an AuthnRequest with a 128-bit request id and a RelayState protected with Data Protection (organization,
  provider, request id, return path, issue time; 10 minutes on the server clock). The round trip is bound to the browser
  that started it (CSE-R2-01): a random `ww_saml` cookie (HttpOnly, SameSite=None, always Secure, so SAML needs HTTPS; path of the ACS,
  10 minutes) whose SHA-256 is inside the RelayState; the ACS checks it first in constant time (refusal reason
  `saml_browser_mismatch`) and clears it in every outcome. The signed assertion must carry this request id in its
  SubjectConfirmationData InResponseTo (CSE-R2-06). The return path refuses control characters, raw or encoded (CSE-R2-05).
- ACS (`POST /api/v1/auth/sso/saml/acs`, form only, see CSRF above): at most 1 MB; a single assertion; status Success;
  InResponseTo equals the RelayState's request; issuer, audience, recipient and destination match; NotBefore and
  NotOnOrAfter within the configured skew (0 to 300 s, default 120); the Response or the Assertion signed by a stored
  certificate (never one carried in the message); the request id and the assertion id are recorded in
  `app.saml_assertion_seen` (FORCE RLS) so a second use is refused until the assertion's validity ends.
- Then the same linking as OIDC: an existing NameID link, or one active user by the asserted email when the provider
  allows it; never a new user. No Wrenchwell second factor follows (the IdP is trusted, as for OIDC); a pending
  first-time setup cookie (`ww_enrol`) is cleared. Audit: `security.sign_in`, `external_identity.signed_in` naming
  `saml2`, `external_identity.linked` on the first link.
- Every refusal answers 303 to `/sign-in?org=<code>&sso=refused` (or `/sign-in?sso=refused` when the organization cannot
  be known), the same for unsigned, foreign-signed, unlinked and deactivated; the reason is recorded only in
  `security.sign_in_failed` (`saml_signature_invalid`, `saml_issuer_mismatch`, `saml_audience_mismatch`,
  `saml_recipient_mismatch`, `saml_expired`, `saml_not_success`, `saml_replayed`, `saml_response_invalid`,
  `identity_not_linked`, `user_inactive`). The ACS is on the credentials rate limit.
- Not built: IdP-initiated sign-in, more than one IdP per organization, just-in-time provisioning, single logout,
  encrypted assertions, signed AuthnRequests, metadata by URL.

## Badge sign-in for the Operator and Driver role (PLT-53)

A pre-ruled exemption from MFA for one role only (decisions D61, D69; `BadgeService.cs`):

- A badge carries a random code with no identifier in it; only its SHA-256 is stored. The PIN is hashed with the same
  password hasher as passwords. Weak PINs (one repeated digit, straight runs) are refused; PIN length is rule data.
- Failed PINs lock the badge for `badge.lockout_minutes` (rule data) or until an administrator resets the PIN; a
  per-device failure limit also applies (held in memory per API process). Unknown, revoked, other-organization and
  ineligible badges all receive the same answer.
- Badges are only issued to users whose only role is Operator and Driver. If that person later holds any other role,
  their badge session is ended at the next request (`MfaAndSessions.cs` `SessionService`; test
  `PLT53_AC6_...` in `backend/tests/Wrenchwell.Tests.Integration/Identity/BadgeSignInTests.cs`).
- Revoking a badge ends its open sessions at once. Every issue, revoke, reset, sign-in and failure is audited; the
  badge code and PIN never are.
- **Password sign-in by an operator requires MFA** like any staff sign-in (decision D70, a fix in round R5b; test
  `PLT53_AC8_GivenOperatorWithPassword_WhenPasswordSignIn_ThenMfa...`).

## Values restored after an idle timeout (Run 2 C-04, decision D5)

When the idle timeout signs a person out, values typed in opted-in forms (Run 2: the qualification form only) are
written to the browser's sessionStorage for that tab, keyed by organization, person and page, and put back with a notice
("We restored what you typed before you were signed out.", Discard) when the same person signs in again within 30
minutes. They are read from the page at the moment of the timeout (no extra listener) and never sent to the server or
written to localStorage. Never stored: password, file, hidden and one-time-code fields, fields marked data-ww-secret and
anything inside data-ww-nodirty; sign-in, MFA, reset and invitation forms are not opted in. A manual sign-out deletes
every draft; another person signing in on the same tab never sees them and they are deleted; a draft older than 30
minutes or larger than 64 KB is not used. Code: `frontend/src/app/core/drafts.ts`, `shell/restore-form.ts`.
Saved list filters still stay in localStorage after sign-out (UX1 lead, listed for the next run).

## Request rate limits (R6d PLT-49, Run 2 C-14)

- Every `/api` request passes the global limiter (`backend/src/Wrenchwell.Api/Infrastructure/RequestLimits.cs`): one
  fixed window per organization and one per client (session or API key), values from rule data
  `platform.request_limits`; callers with no session yet are counted per client address (`Web:AnonymousRequestsPerWindow`,
  default 1200 per `Web:AnonymousWindowSeconds`, 60). Over a limit the answer is 429 with `Retry-After` in seconds and
  the problem type `urn:wrenchwell:problem:rate-limited`; the breach is logged for the operator with the route template.
- Credential routes have a stricter per-address policy `credentials` on top (Run 2 C-14, decision D6):
  `Web:AuthRequestsPerWindow` (default 20) per `Web:AuthWindowSeconds` (default 60). It covers POST sign-in, second-factor
  verify and enrolment, password reset (request, peek, complete), company sign-in start, every operator sign-in route
  and every invitation route; `GET /auth/sso/status` and ordinary reads are not covered. One rule selects the routes
  (`RequestLimits.IsCredentialRoute`). Its 429 says only "Too many attempts. Try again in N seconds." and never which
  limit was hit or whether an account exists. Test: `C14_AC2_*` in `backend/tests/Wrenchwell.Tests.Integration/Run2/CredentialRateLimitTests.cs`.
- The screens explain a 429 ("You are going too fast. Try again in N seconds.", a countdown, then a retry button);
  credential forms are never re-sent automatically.
- The address is the connection address, or the `X-Forwarded-For` value when the request comes from an address in
  `Web:TrustedProxies` (the packaged proxy). Everyone behind one shared address (NAT) shares its count; raise the
  setting for such a site. Per-account lockout and the per-badge limit are unchanged.
- In the packaged compose set the defaults apply: `deploy/env.example` lists `WW_Web__AuthRequestsPerWindow`,
  `WW_Web__AuthWindowSeconds`, `WW_Web__AnonymousRequestsPerWindow` and `WW_Web__AnonymousWindowSeconds`, but
  `deploy/compose.yaml` does not pass them to the api container (checked 2026-11-02; listed as a packaging fix), so a
  changed value in the env file has no effect until it does. A host-mode installation reads them from its environment.

## Invitation, password reset and operator setup links (Run 2 C-16, decision D8)

- New links carry the one-time token in the URL fragment: `/invitation#<org>.<token>`, `/password-reset#<org>.<token>`,
  `/operator/sign-in#setup=<token>`. A fragment is never sent to a server, so the token is not in proxy or server logs
  or in a `Referer`. The page reads it, keeps it in memory only, removes it from the address bar before any request,
  and sends it in a POST body: `POST /auth/invitations/peek|accept`, `POST /auth/password-reset/peek|complete`,
  `POST /operator/auth/setup`. Peek never uses the token up; accept and complete do. A refresh after the address was
  cleaned asks the person to open the link from the email again.
- Links issued before Run 2 (token in the path, or `?setup=`) keep working for one release: the old endpoints still
  answer and add `Deprecation: true`, and a warning names the route template, never the token. The release after
  Run 2 removes them. The first load of an old link still sends the token once in the request path (the packaged proxy
  keeps no access log and the API logs route templates only).

## Password reset cooldown (R6f finding 10, decision D84)

One reset email per account per cooldown (rule data `platform.identity_defaults` / `password_reset.cooldown_minutes`,
default 5). A request inside the cooldown sends nothing, keeps the earlier link valid, gets the same generic answer and is
audited as `security.password_reset_requested` with outcome `throttled` (`PasswordResetService.RequestAsync`; test
`R6f_F10_*`). The anonymous per-address limiter still runs after authentication: moving it before authentication would
also limit signed-in people behind one shared address (NAT), so it was not changed in R6f.
