# Run 3 - Public intake, anonymous uploads and the status page

**Applies to:** build at `344590d` (Run 3, R6 close). **Requirements:** WRQ-02, WRQ-03, WRQ-04, WRQ-07, WRQ-09, WRQ-12,
MOB-03; Functional Spec Requests v1 sections 5 to 8. **Forks:** F21 to F32, F40, F43 to F46, F53
(`docs/requirements/run3-decision-register.md`). Paths are relative to the repository root.

Anyone holding a public request link (or its QR code) can report a problem without an account. This page says what
protects that surface in the code as built, and what is not built.

## 1. The link and how the organization is found

- A link is `{PublicBaseUrl}/r/{token}`. The token is 24 random bytes (`RequestTokens.LinkTokenBytes`,
  `backend/src/Wrenchwell.Modules.Work/RequestSupport.cs`). Only its SHA-256 is stored (`intake_link.token_hash`).
- The plain token is shown once: in the create or rotate answer, and in one QR fetch right after it. The QR copy is held
  in memory only and forgotten on restart; a later fetch answers 409 "Rotate the link to print a new code"
  (`IntakeLinkService.QrOnceAsync`). The create and rotate routes are marked `.ReturnsSecret()`.
- Anonymous calls never read a tenant table directly. The hash is resolved by the SECURITY DEFINER function
  `platform.resolve_intake_link` (M033), which returns only the organization id and link id of an enabled link, or of a
  retired link inside its grace period (F21). Only then is that organization's tenant scope opened
  (`PublicIntakeService.LinkAsync`). Row-level security stays on.
- An unknown, disabled, expired or retired token gets one neutral 404 (`intake_unavailable`), the same for every case.
- Before submit the page shows only the form, the emergency notice, the site name if the link says so, and the location
  labels inside the link's scope (`FormAsync`). No organization name, no asset list, no counts.
- An asset is found by typed code or scan only inside the link's scope; anything else is the same 404 "We could not find
  that code here" (`AssetAsync`, SF-19). For an in-scope asset with open reports the page shows one capped sentence,
  never the reports.

## 2. Bot and abuse controls (self-hosted; no outside service)

| Control | As built | Where |
|---|---|---|
| Form token | ASP.NET Core Data Protection payload over link id, issue time and a nonce; lifetime `intake.form_token_minutes` (30); bound to the link | `IntakeFormTokens.cs` |
| Single use and idempotency | SHA-256 of the form token is unique per organization; the same token again returns the first reference code and sends no second email (F22) | `PublicIntakeService.SubmitAsync` |
| Minimum fill time | `intake.min_fill_seconds` (4) | same |
| Honeypot | hidden `website` field must be empty | same |
| Generic refusal | every bot signal answers 422 `form_token_invalid` "Could not send. Reload the page and try again." and stores nothing | same |
| Per-address limit | `intake.per_ip_per_hour` (10) on every public route | `backend/src/Wrenchwell.Api/Infrastructure/RequestLimits.cs` (policy `public-intake`) |
| Per-link limit | `intake.per_link_per_hour` (60) on routes that carry a link token | same |
| Status lookup limit | `intake.status_lookups_per_hour_per_ip` (10) on `POST /public/requests/status` | same |
| Per-contact limit | `intake.per_contact_per_day` (5), counted from stored requests by email | `CheckContactLimitsAsync` |
| Safety bypass limits | `intake.safety_bypass_per_link_per_hour` (5), `intake.safety_bypass_per_contact_per_day` (2) | same |
| Duplicate guard | same contact, asset and text on the same link within `requests.duplicate_guard_minutes` (10) returns the first reference, no second email | `SubmitAsync` |
| Rate-limit answer | 429 with `Retry-After` and "Too many reports were sent from here. Try again in N seconds." Never says which limit | `RequestLimits.OnRejectedAsync` |
| CSRF | public POSTs keep the platform double-submit check (F23) | `Pipeline.cs` `CsrfMiddleware` |
| Framing | `frame-ancestors 'none'` in the packaged proxy's content security policy | `deploy/Caddyfile` |
| Per-link overrides | an administrator can set the link's own limits inside the spec ranges; values are cached for 1 minute (`IntakeLimitCache`) | `IntakeLinkService`, `RequestLimits.cs` |

All numbers are rule data (`requests.intake` in `backend/src/Wrenchwell.Data/Seed/system-seed.json`, "orchestrator
default, to confirm"). The ranges are in Requests spec section 6.

**CAPTCHA: none.** There is no CAPTCHA and no proof-of-work challenge. The column `intake_link.proof_of_work` exists and
is copied at rotation, but nothing reads it. "Report abuse" links (spec 7.7) are **not built**.

**Limits are in memory.** The windows (`IntakeWindows`) live in one API process. A restart clears them, and two API
instances count separately. Per-address limits see the real client only when `Web:TrustedProxies` names the proxy
(`backend/src/Wrenchwell.Api/Program.cs`); otherwise every caller behind the proxy shares one address.

## 3. Confirm by email

- Submit stores the request as Awaiting confirmation and queues a confirmation email in the same transaction (F40). The
  Worker sends it (`ContactMailSender`) and issues the confirmation token at send time: 32 random bytes, SHA-256 stored,
  valid `intake.confirm_link_hours` (48).
- The link is `/r/confirm#t=<token>`. The token is in the URL fragment, so the browser never sends it to a server, proxy
  log or `Referer`. The page reads it, cleans the address bar and posts it (`frontend/src/app/features/requests/public.ts`).
- The token is resolved by `platform.resolve_request_confirm_token` (SECURITY DEFINER, F32). Unknown, expired or used
  tokens get the generic 404. A second use answers "already confirmed" and changes nothing.
- A link may hold unknown contacts: then a first-time contact lands in Held, not New (`HoldUnknownContacts`).
- Unconfirmed requests are withdrawn by the job after `intake.unconfirmed_expiry_days` (7), audited
  `requests.request.expired`.
- The emails carry the reference code, the contact's name and the link; never the description
  (`ContactMailSender.ComposeAsync`). The outbox row stores no address and no message text (M035 CHECK); the address is
  read from `request_contact` at send time.

## 4. Safety-flagged anonymous submissions

- "This is a safety concern" makes the request New at once (no wait for confirmation; R-13) and routes it at submit.
  Designated reviewers are told at once (`RequestNotices.SafetyFlaggedAsync`); the contact is still asked to confirm,
  and reviewers see the contact as unverified.
- Abuse of the flag is capped by the two safety bypass limits above.
- A safety-flagged request cannot be marked spam or discarded (409 `spam_not_allowed_safety`) and cannot be declined by
  one person: decline needs a different eligible second reviewer (T11 to T13; F43). Unacknowledged concerns escalate
  (`RequestSafetyEscalation`, `requests.safety_ack_minutes`).

## 5. Personal data in public forms

- Collected: name and email (required), phone (optional), description, location, optional asset, category answers marked
  visible to anonymous people, photos.
- Not stored: the network address. `work_request.source_ip_hash` exists in the schema but the code never writes it;
  public audit rows have no source address (`PublicIntakeService.BeginAsync` sets `SourceAddress = null`).
- Audit payloads carry only a prefix of a hash of the email (`contact_email_hash`), never the email.
- Only reviewers with triage rights see the contact email (F36). The status page never shows staff names.
- Logs name request and link ids, not people or emails (`log.LogInformation` calls in `PublicIntakeService`).
- **Drafts on the device (R-5, draft privacy).** The public form writes nothing personal to browser storage. Restore after
  a timeout needs a signed-in person; a stored draft of the form is dropped on send (`public.ts`, `core/drafts.ts`). The
  confirmation page receives its values through navigation state only. Signed-in drafts are tab-only sessionStorage,
  cleared at sign-out.
- Retention: `work_request` and its children are registered record types. A request marked spam is purged by the
  retention engine after `requests.spam_retention_days` (30) through the approved purge flow; other requests follow their
  policy (`docs/security/retention-and-legal-hold.md`).

## 6. Anonymous uploads

| Point | As built |
|---|---|
| Default deployment | **Photos are off.** The default scanner is `NoScannerConfigured` (`backend/src/Wrenchwell.Modules.Files/Scanning.cs`); the form hides the photo section ("Photos are not accepted on this form. Describe the problem in words.") and the upload route answers the neutral 404 (F26, fail closed). |
| Test and development | `Files:AnonymousScanner=hold` wires `HoldingScanner`: every file is accepted and held as `pending_scan`. Never a deploy default. |
| A real scanner | **Not built** (no scanner without spend). `IMalwareScanner` in `backend/src/Wrenchwell.Modules.Files.Contracts/MalwareScanning.cs` is the hook. Carried security finding. |
| Type check | JPEG and PNG only, by magic bytes, never by file name (`ImageSanitizer.Sniff`). HEIC and WebP are recognised and refused with guidance: "Photos must be JPEG or PNG. On a phone, choose the most compatible format or take a screenshot of the photo." |
| Metadata | EXIF, XMP, IPTC and other JPEG APP1 to APP15 segments removed (an APP2 ICC profile is kept); PNG `tEXt`, `zTXt`, `iTXt`, `eXIf` chunks removed (`ImageSanitizer.StripMetadata`). A damaged image is refused. No image library is used. |
| Size caps | `intake.max_photo_mb` (10) per photo, read with a hard stop one chunk past the cap; `intake.max_photos` (5) and `intake.max_request_mb` (25) per form. |
| Form binding | an upload needs a valid form token of the same link; the file is attached to that form id until the same form is sent. |
| What is stored | a `file_object` named `photo.jpg` or `photo.png` (the sender's file name is never kept), the cleaned bytes in the file store (`WW_Files__Root`), scan status `pending_scan` (or `clean` from a real scanner), and a `request_attachment` row with sniffed type, size and `exif_stripped`. |
| Staff access | a file that is not `clean` is never served: the download answers 404 and the detail shows "Photo held: not yet scanned" with no preview (`RequestService.AttachmentAsync`). |
| Infected | an `Infected` verdict refuses the photo ("This photo was not accepted."). |
| Comment replies | anonymous status-page replies cannot attach files (F81). |

Staff uploads (signed-in) use the existing file service rules (types and 25 MB limit from rule data); Run 3 photo inputs
for staff also accept JPEG and PNG only.

## 7. Status page lookup

- The emailed link is `/r/status?c=<code>#t=<token>`; the token (16 random bytes, SHA-256 stored) stays in the fragment
  and is posted by the page.
- A lookup needs the reference code **and** the token of the same request, resolved by
  `platform.resolve_request_status(code, token_hash)` (SECURITY DEFINER, F32).
- **No existence oracle.** A wrong code, wrong token, unknown code, another organization's code and a spam request all
  answer the same 404 "We could not find that report. Check the link in your email.", no sooner than 400 ms after the
  call started (`MissDelayMilliseconds`, `StatusAsync`). Reply and withdraw use the same miss path.
- **What is shown:** the reference code, the requester status label (with the work order's status once converted), the
  submitted and last-updated dates, the place label, the requester's own description, requester-visible posted
  comments with the author shown as "You" or "Maintenance team", the decline reason when declined, and the actions
  Reply and Withdraw when allowed (`PublicViewAsync`, F45). Never internal comments, staff names, priority, assets,
  costs, work order numbers or other requests.
- **Reply:** only while the request is open; `intake.status_reply_per_request_per_day` (5) answers 429 above it.
- **Withdraw:** only before conversion or any closed state (409).
- **Send the link again:** needs the code and the contact email (`platform.resolve_request_resend`, F53). The answer is
  always the same 202, after the same floor delay. When it matches, the old status token is revoked and a new one is
  emailed; `intake.notices_per_request_per_day` (5) caps it. Codes are unique per organization only, so a matching pair
  in two organizations gets one resend in each.
- Lookups are limited per address (section 2).

## 8. Spam handling

- Mark spam (T17) and discard held (T6) need `requests.spam` at the site and a reason; no notice goes to the submitter;
  audited `requests.request.spam_marked`. The request leaves the queue and its status page answers the generic miss.
- The spam policy stamps the request for purge after `requests.spam_retention_days`. Restore (T18) needs
  `requests.administer` and a reason; after a restore the stamp is pushed to "never eligible" (a request marked spam
  again later is never purged: fail safe, noted in R3).
- Purge happens only through the retention engine's dry run, second-person approval and execution; the audit row stays
  (`requests.request.purged`). See [the spam runbook](../runbooks/public-intake.md).
- There is no bulk spam action in the queue (spec 8.1 lists one; not built).

## 9. Not built or limited (summary)

CAPTCHA or proof-of-work; abuse-report links; a malware scanner (photos stay off by default); shared rate-limit storage
across API instances; bulk spam marking. See [run3-threat-model.md](run3-threat-model.md) for the residual risk list.
