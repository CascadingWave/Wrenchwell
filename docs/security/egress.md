# Wrenchwell - Outbound connections (egress)

**Requirement:** PLT-04 (no calls to CascadingWave or to any third party the licensee has not configured), with PLT-28
(mail through the licensee's own server) and PLT-42 (no licence check, no phone-home). **Round:** Run 1, R3.

## What the product connects to

In installed mode the product opens outbound connections to exactly three kinds of destination, all of them set up by
the licensee:

| Destination | Who configures it | Used by | Protocol |
|---|---|---|---|
| The licensee's PostgreSQL database | Installer settings (`WW_Db__Host`, `WW_Db__Port`) | API, Worker, Tools | PostgreSQL wire protocol (TLS when the licensee enables it) |
| The organization's own mail server (SMTP) | An organization administrator, on organization settings (`/api/v1/settings/mail`) | Outbox delivery in the Worker, the test send on organization settings | SMTP with STARTTLS, implicit TLS or none, as configured; MailKit |
| The organization's configured sign-in provider (OIDC token endpoint and JWKS address) | An organization administrator (sign-in providers) | Sign-in through the provider (OpenID Connect only; SAML makes no server call, see below) | HTTPS |

**Run 18 (E1b): file and backup storage, only when selected.** With `Storage:Provider` (`WW_Storage__Provider`) set to
`AzureBlob` the API, Worker and tools also connect to the licensee's own Azure Blob endpoint (HTTPS; with managed identity also the
platform's managed identity endpoint); with `S3` to the licensee's S3 or S3-compatible endpoint (HTTPS, or the configured custom
endpoint). With `Local` (the default) nothing is added. The SDK assemblies (Azure.Storage.Blobs, Azure.Identity, AWSSDK.S3) contain
endpoint strings of their own clouds; they are reached only through the configured provider (reviewed allow-list entries in
`scripts/ops/egress-allowlist.txt`). Credential endpoints used then: on AWS Fargate the task role's credential endpoint 169.254.170.2
(the ECS container credentials address the SDK reads from AWS_CONTAINER_CREDENTIALS_RELATIVE_URI), on EC2 the instance metadata service
169.254.169.254, on Azure the managed identity endpoint of the platform (Container Apps sets IDENTITY_ENDPOINT).

Nothing else. In particular there is:

- **no telemetry, analytics or error-reporting service** (no Application Insights, Sentry, OpenTelemetry exporter);
- **no update check and no licence check or activation call** (licence terms are contractual, PLT-42);
- **no CascadingWave mail or SMS relay** (an organization's mail settings cannot point at a CascadingWave host);
- **no CDN fonts, scripts, icons or maps**; the web app is served entirely from the installation (fonts and icons are
  system fonts, text and HTML entities);
- **no remote images in email**: notification email is plain text only;
- **no diagnostic upload**: the diagnostic bundle (About screen) is produced on an administrator's request and downloaded
  by them; it is never transmitted.

## Run 2: SAML, passkeys, custody (checked 2026-11-02)

- **SAML 2.0 (C-01) makes no outbound call.** The identity provider's metadata or certificates are pasted by the
  administrator and parsed locally; nothing is fetched by URL. The AuthnRequest and the response travel through the
  user's browser. The SAML code (`backend/src/Wrenchwell.Modules.Identity/Saml.cs`, ITfoxtec.Identity.Saml2) contains no
  HTTP client use (structural test `C01_GivenSamlSources_WhenRead_ThenNoHttpClientUse` in
  `backend/tests/Wrenchwell.Tests.Structural/Run2RoundDTests.cs`). The destination table above is unchanged: SAML adds
  no destination.
- **Passkeys (C-02) make no outbound call.** Fido2NetLib can use the FIDO metadata service; Wrenchwell configures none,
  so no metadata download happens.
- **Custody (Round E) adds no destination**: its notifications go through the existing outbox and the organization's
  own mail server.
- **New reviewed entries in `scripts/ops/egress-allowlist.txt`** (strings inside third-party assemblies, never
  requested): `mds3.fido.tools` (the optional FIDO metadata service address in Fido2NetLib, not configured);
  `nsec.rocks` (a documentation link in an NSec error message); OASIS WS-* and SAML namespace identifiers
  (`docs.oasis-open.org/wss|ws-rx|ws-sx|ws-tx`, `www.oasis-open.org/committees/security`); ITfoxtec claim type
  identifiers (`schemas.itfoxtec.com/ws/2014/02/identity/claims/`); WCF placeholders in System.ServiceModel.Primitives
  (`tempuri.org`, `http://Dummy`, the WS-I Basic Security Profile identifier). Each line carries its reason in the
  file. The file header still says "Reviewed 2026-10-31 (R6a)"; the Run 2 lines were added in Rounds C and D.

## Grey areas (documented, not hidden)

- **Certificate revocation (OCSP/CRL).** A TLS client may try to fetch a revocation list or an OCSP answer from the
  certificate authority named in a server certificate. That would be a call to a party the licensee did not configure,
  and it hangs in a network with no egress. The mail client therefore runs with revocation checking off
  (`CheckCertificateRevocation = false`); the certificate chain and host name are still validated, and an invalid
  certificate fails the send with a stated reason and no plain-text fallback (PLT-28 AC4). A licensee that wants
  revocation checking can provide a local OCSP responder through its own TLS infrastructure.
- **Name resolution.** The configured database, mail and sign-in hosts are resolved through the operating system's
  resolver. The product itself resolves no other name.
- **Hosted mode.** When CascadingWave hosts the product, CascadingWave monitors its own servers; that monitoring is
  operator-side and never ships in the installed product.

## How it is verified

| Check | Where | What it proves |
|---|---|---|
| No-egress host test | `backend/tests/Wrenchwell.Tests.Integration/Operations/NoEgressTests.cs` | The API host boots in process with every outbound HTTP handler replaced by one that fails; sign-in (with MFA enrolment), invitation, export, notification dispatch with SMTP not configured, the Worker's notification cycle and About make no HTTP request, open no socket off the loopback interface and resolve no name outside the allow-list (an in-process stand-in for the packet capture and DNS sinkhole). A test email to the configured SMTP host contacts only that host. A control proves the trap catches an outbound call. |
| Build-output scan | `backend/tests/Wrenchwell.Tests.Structural/NoEgressAndNoLicenceTests.cs` | `backend/src` and the production web build (`frontend/dist`, after `npx ng build`) contain no absolute `http(s)://` address except loopback and documented, never-fetched namespace or documentation strings (`www.w3.org` XML/SVG namespaces, `json-schema.org`, Angular's error-reference links and its `http://fake` URL-parsing base). A control proves a CDN font, script or telemetry address is flagged. The scan is skipped, with the reason recorded, only when no web build exists yet. |
| Licence and phone-home scan | same file | No licence-key validation, expiry or activation code and no outbound HTTP client, telemetry SDK or beacon exists in backend or frontend source; a control proves the scanner flags them. |
| Per-tenant mail isolation | `backend/tests/Wrenchwell.Tests.Integration/Notifications/MailDeliveryTests.cs` | Two organizations with different mail servers each use their own; the secret is encrypted at rest, never returned, exported or audited. |

**Still owed (ops-script, PLT-04 AC2/AC6):** the container-level run on an egress-deny network with a logging DNS
sinkhole and a packet capture across first run, sign-in, import and notification send. The in-process checks above are
the automated floor until that harness exists.

## Packaged-stack proof (decision D74) - pending R6 integration evidence

The build rules do not allow a new compose stack to be started from a build worktree, so the packaged product is
checked this way:

- The container images are built and the compose files validated (`docker compose config`), without starting them.
- The **runtime no-egress proof** runs the packaged binaries (the same publish output the images copy) on the host
  while an end-to-end test group runs, with the outbound connections of each process sampled, so they can be compared
  with the destinations listed at the top of this file.
- A static scan covers the image filesystem and the publish output, as the build-output scan above does for source.
- The **container DNS sinkhole and packet capture** are documented for the licensee to run in their own environment
  in the runbooks under `docs/runbooks/`.

Status (R6a, 2026-10-31): the **static artifact scan** exists and passed on the development build output and the
production web build: `scripts/ops/egress-scan.sh` (or `.ps1`; logic in `scripts/ops/egress-scan.mjs`) reads every
file of the given folders, including the strings inside assemblies, and flags any absolute address that is not on the
structural test's allow-list or on the reviewed list `scripts/ops/egress-allowlist.txt` (each entry with its reason:
claim-type identifiers, the licence register embedded for the About screen, and documentation, namespace and
signature strings inside third-party libraries). It also lints the packaging: images only from the release tarball
(`pull_policy: never`), an internal backend network, no DNS servers, and a Caddyfile with the admin API off, internal
certificates only (`local_certs`, no ACME) and OCSP stapling off. Result and control: [walk-records.md](../runbooks/walk-records.md)
(E4). The images are published without debug symbols because the symbol files carry source-link addresses of the
source repository. **Still pending (integrator):** the scan on the real publish output and the exported image
filesystems, and the runtime proof with sampled outbound connections.

## Related files in this pack

- [overview.md](overview.md): components, data flows and ports.
- [encryption-and-secrets.md](encryption-and-secrets.md): TLS on each of the connections above and how the mail and
  sign-in secrets are stored.
- [authentication-and-mfa.md](authentication-and-mfa.md): the single sign-on flow and the calls it makes.
- [vulnerability-management.md](vulnerability-management.md): dependency scanning, which covers egress introduced
  through a dependency.
- [threat-model.md](threat-model.md): egress via a dependency in the threat summary.

## Identity provider addresses (R6f finding 11, decision D84)

Rule: an organization in hosted mode cannot point its OpenID Connect provider at a loopback, private (RFC 1918,
RFC 4193, carrier-grade NAT), link-local, multicast, reserved or unspecified address; an organization in installed mode
may (an internal provider is legitimate). The installation setting `Identity:AllowPrivateIdentityProviders` (true or
false) overrides the mode default. Literal addresses and localhost are refused when the provider is saved; every outbound
call resolves the host and is refused before it is sent when any address is private (`PrivateNetworkPolicy`,
`PrivateNetworkGuardHandler` in `Federation.cs`; test `R6f_F11_*`).

Corrections of R6g (decision D87):

- **Redirects (item 1).** The OIDC client never follows a redirect: identity provider endpoints must not redirect, so a
  3xx answer is a refused request. Before R6g a public host could answer 302 to an internal address and the redirect was
  followed below the guard.
- **Connect-time check (item 1).** The client's connection handler (`PrivateNetworkPolicy.CreatePrimaryHandler`) resolves
  the host when it connects, refuses when any address is private, and connects only to the addresses it checked. This
  closes the DNS rebinding window the R6f note recorded as residual. The per-request check stays, so a request sent over
  a pooled connection is still checked (tests `R6g_1_*` in `R6gSecurityFixUnitTests`).
- **Address forms (item 9).** IPv6 addresses that embed an IPv4 address are judged by that address: IPv4-mapped,
  IPv4-compatible (`::a.b.c.d`), NAT64 (`64:ff9b::/96`) and 6to4 (`2002::/16`). Also private: `0.0.0.0/8`,
  `100.64.0.0/10`, `192.0.0.0/24`, `198.18.0.0/15` and `240.0.0.0/4` (tests `R6g_9_*`).

Correction of R6h CR3 (decision D88):

- **No proxy for identity provider calls.** The OIDC client's connection handler does not use a proxy
  (`UseProxy = false` in `PrivateNetworkPolicy.CreatePrimaryHandler`): through a proxy the connect-time check would see
  the proxy's address instead of the provider's. `HTTPS_PROXY`, `HTTP_PROXY` and any configured proxy are ignored for
  these calls, so **OpenID Connect sign-in needs direct outbound HTTPS from the API container to the identity
  provider** (the discovery, token and keys endpoints). Where outbound traffic may only leave through a proxy, allow the
  identity provider's addresses directly in the firewall, or use local sign-in. Test `R6h_CR3_*` in
  `R6gSecurityFixUnitTests.R6h.cs`.

## Run 8: push notifications and the native app (checked 2026-11-12)

- **The server sends no push today.** Push goes through one seam, `IPushProvider` (`Wrenchwell.Modules.Notifications.Contracts`),
  and the only implementation shipped is `FakePushProvider`, which records messages in memory and opens no connection. No
  `HttpClient` is registered for push; the no-egress structural tests (`NoEgressAndNoLicenceTests`, `Run8RoundR4aTests`)
  prove it. A live provider (Expo relay, FCM/APNs direct, or the CascadingWave-held relay) is licensee configuration of a
  DISABLED seam: it is not code that runs now (Run 8 Addendum, PH-7).
- **Push is off until the organization turns it on**, and turning it on needs a SECOND administrator to approve the
  proposal (`app.push_provider_setting`, constraint `ck_push_provider_setting_second_person`). The provider credential is
  stored encrypted (Data Protection) and is never returned by the API (it shows only as "Set").
- **Documented exception - CascadingWave-held relay (hosted customers only).** A hosted customer may choose provider
  `cw_relay`, which sends push through a relay CascadingWave holds. This is an outbound path the installed edition never
  has, so it is a **recorded exception**: it cannot be enabled until an Administrator acknowledges it, and the
  acknowledgement is stored with who and when (`hosted_exception_acknowledged_by`, `hosted_exception_acknowledged_at`) and
  audited (`mobile.push.settings_changed`). An installed (licensee) deployment never needs it.
- **What a push carries (D17, R8-45).** Only a generic line ("You have a new notification"), the opaque notification id and
  a type code - plus the work order NUMBER if the licensee allows it, and only for work-order notices. Never a
  description, asset, site, person, customer or safety text, and no badge count. The app fetches the detail over the
  authenticated API after the phone is unlocked and never navigates from push data (R8-48).
- **The phone's own outbound calls.** The app talks only to the server address it was built for, over HTTPS in a release
  build ("This build needs an https server address" otherwise, R8-49). To get a push token it asks the phone's operating
  system (`getDevicePushTokenAsync`, no third-party host) unless the licensee chose the Expo relay, in which case the
  Expo push service is contacted by design. See [../install/mobile-reachability.md](../install/mobile-reachability.md).

## Publication check (2026-12-12)

The scan was run on the Linux CI runner for the public repository and reported 7 strings, all reviewed and added to `scripts/ops/egress-allowlist.txt`: the `uqr` package source in the embedded licence register (the QR library listed in `docs/licence-register.md`, bundled, no network call), the author copyright link in `3rdpartylicenses.txt` (licence text, not served), and three string constants inside the Microsoft.OpenApi library assembly. None of them is requested by the installed product.
