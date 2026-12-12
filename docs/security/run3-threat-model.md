# Run 3 - Threat model (STRIDE per surface), residual risks and RS list

**Applies to:** build at `344590d` (R6 close); R7a items are marked. Companion pages:
[run3-public-intake.md](run3-public-intake.md), [run3-comments-and-notifications.md](run3-comments-and-notifications.md),
[run3-closeout-and-sealed-records.md](run3-closeout-and-sealed-records.md), [run3-exports.md](run3-exports.md). The Run 1
and Run 2 summary is [threat-model.md](threat-model.md); its controls (row-level security, audit chain, retention guard,
CSRF, sessions) apply to every Run 3 table and route.

STRIDE: **S**poofing, **T**ampering, **R**epudiation, **I**nformation disclosure, **D**enial of service, **E**levation
of privilege. "Not built" means no code at `344590d`.

## 1. Public intake form and submit (`/api/v1/public/intake/{token}/...`)

| | Threat | Control as built | Evidence |
|---|---|---|---|
| S | Someone submits as another person (fake email) | Email must be confirmed by a single-use emailed link before triage sees the request (safety-flagged ones excepted, shown as unverified) | `PublicIntakeService.SubmitAsync`, `ConfirmAsync` |
| S | Bots submit at volume | Form token (Data Protection, 30 min, bound to link), single use, minimum fill time, honeypot, generic refusal. **No CAPTCHA, no proof-of-work** | `IntakeFormTokens.cs` |
| T | A link token is guessed or reused after rotation | 24 random bytes, SHA-256 stored; disabled, expired, retired links answer the neutral 404; grace only when an admin sets days and a reason (default 30, admin-set 1-90) | `IntakeLinkService.RotateAsync`, `platform.resolve_intake_link` (M033) |
| R | A requester denies sending | `requests.request.submitted` with actor kind contact, link id, hashed email prefix; confirmation recorded | `RequestEvents`; F46 |
| I | The form reveals the organization, assets or other reports | Only form, emergency notice, optional site name, in-scope location labels; asset lookup only inside the link scope; one capped "open reports exist" sentence | `FormAsync`, `AssetAsync` (SF-19) |
| I | Tenant resolution leaks across organizations | SECURITY DEFINER resolver returns org and link id only; tenant scope opened after; row-level security stays on | F21 |
| D | Flooding a link or the site | Per-address 10/h, per-link 60/h, per-contact 5/day, safety bypass caps, duplicate guard; 429 with Retry-After. Windows are in memory per API process | `RequestLimits.cs` |
| D | Mail flood to a victim's address | Per-contact limit counts by email; the confirmation email names no description | `CheckContactLimitsAsync`, `ContactMailSender` |
| E | A public route reaches staff data | Public routes are `.Public()` and listed exactly in the structural test; they never take a staff session | `EndpointMetadataTests.cs` |

## 2. Anonymous uploads

| | Threat | Control as built | Evidence |
|---|---|---|---|
| T | Malware delivered to staff | No scanner by default: photos refused (fail closed). With the test/dev holding scanner, files stay `pending_scan` and are never served. **A real scanner is not built** | `Scanning.cs`, `RequestService.AttachmentAsync` |
| T | A file posing as an image (polyglot, HEIC, script) | Magic-byte sniffing; JPEG/PNG re-written segment by segment; damaged structure refused | `ImageSanitizer.cs` |
| I | Location or device data in photos | EXIF, XMP, IPTC and PNG text chunks removed; original file name dropped | `ImageSanitizer.StripMetadata` |
| D | Huge uploads | 10 MB per photo with a hard read stop, 5 photos, 25 MB per form | `AttachAsync` |
| E | Upload attached to another form or request | Upload needs a valid form token of the same link; submit links only files of that form id | `SubmitAsync` |

## 3. Status page, confirm, reply, withdraw, resend

| | Threat | Control as built | Evidence |
|---|---|---|---|
| S | Someone reads or acts on another person's request | Code AND status token of the same request (SECURITY DEFINER resolver); token in the URL fragment | F32, `StatusAsync` |
| I | Existence oracle (is code X real?) | One identical 404 for every miss incl. spam and other organizations, floor delay 400 ms; resend always the same 202 | `MissDelayAsync`, `ResendAsync` |
| I | Staff details shown to the public | Only requester fields and requester-visible comments; author "You" or "Maintenance team" | `PublicViewAsync`, F45 |
| T | Withdrawal after work began | Withdraw refused after conversion or any closed state | `WithdrawAsync` |
| D | Lookup brute force | 10 lookups per hour per address; replies 5 per request per day; resends capped per request per day | `RequestLimits.cs`, rule set `requests.intake` |
| R | Contact actions unattributed | Reply, withdraw, resend audited with actor kind contact | F46 |

Note: the confirm route has no floor delay on a miss; its token is 32 random bytes and single use.

## 4. Intake link administration

| | Threat | Control as built | Evidence |
|---|---|---|---|
| E | A site manager widens public intake | Every link route needs `requests.administer` on all sites (`.OnAllSites()`) | `RequestEndpoints.cs` |
| S | A link goes live with nobody watching it | Enable needs designated and fallback reviewers (different people, active, eligible), an emergency notice, a passed mail test and an active site queue; a deactivated reviewer disables the link automatically | `IntakeLinkService.EnableAsync`, `OnUserDeactivatedAsync` |
| I | The plain token leaks from storage | Only the hash stored; the QR copy is in memory once | `QrOnceAsync` |
| R | Untraced link changes | All link changes audited `requests.intakelink.*` | catalog |

## 5. Triage, spam and conversion

| | Threat | Control as built | Evidence |
|---|---|---|---|
| E | A reviewer acts outside their sites | Request visible only in site scope (404 otherwise); permission checked at the request's site per transition | `RequestTriageService.ActAsync` |
| T | A safety concern is silenced | Cannot be spammed; decline needs a different eligible second reviewer (proposer, requester and linked-order assignees excluded); escalation if unacknowledged | `RequestTransitionGuards`, F43 |
| T | Spam purge destroys a real report | Restore until purge; purge only by the retention engine with dry run and second-person approval; audit row kept | F44 |
| T | Two reviewers convert at once | Row version (412) and client operation id; one work order | F41 |
| I | Auditor sees more requests than intended | Auditor sees all requests in scope via `audit.view` (spec 13 text vs matrix). RS (disclosure) | F35 |

## 6. Comments and mentions

| | Threat | Control as built | Evidence |
|---|---|---|---|
| I | Internal text reaches a requester | Internal by default; one-way visibility change; requester queries filter on the server; internal text never in email or previews | F78, F79 |
| I | Mentions probe users of other sites or organizations | Candidates by view right; post-time re-check; one generic 422 for any invalid mention | `CommentMentions.cs`, F77 |
| T | Edit history rewritten | Author-only edit in a window; prior text kept as a revision in the same transaction (DB-enforced); no delete route; hide keeps the row | M040, `CommentService` |
| T | Comments alter a sealed order | After-seal comments are separate rows; no edit after seal | F80 |
| D | Comment or mention spam | Mention notices rate limited and digested. **Per-author and per-tenant post rate limits not built** | F88 |
| R | Moderation untraced | Hide and unhide need a reason and are audited | catalog |

## 7. Work order execution and signatures

| | Threat | Control as built | Evidence |
|---|---|---|---|
| S | A signature by someone else at a shared device | Shared sessions (badge or declared) need a fresh password or PIN per signature; Part-11-style (password and second factor) off by default; failures throttled, never locking; administrators told at the threshold | F62, F63 |
| T | A signature changed after the fact | Signature content frozen in the DB; only signed to superseded by the system; a record hash flags later changes | `tg_signature_frozen` (M038) |
| T | Legally required permit bypassed | Hard stop with no override; internal permit and warn steps need a reason and notify the supervisor; a permit never blocks closing finished work | F65 |
| R | A start against the gate is denied later | `start_blocked`, `gate_overridden` and failed signature attempts audited in their own unit of work | `WorkOrderSafetyPanel`, `SignatureService` |
| E | A technician edits another's work | Step and time rules by holder; revising another's result needs assign | F86 |

## 8. Closeout, verification and the sealed record

| | Threat | Control as built | Evidence |
|---|---|---|---|
| E | The doer verifies their own work | Doer set, creator rule, delegation rule, qualification rule; DB check verifier <> completer | `SeparationRules`, M041 |
| E | Completion skips the level's checks | Only `POST /closeout` completes (F103) | `WorkOrderService` |
| T | A closed record is edited or back-dated | Freeze triggers on the order and its children; addenda only; frozen cost snapshot | M041, M042 |
| T | A regulated record is reopened | `sealed_regulated` snapshot refuses reopen (409) | F91, `CloseoutReopen` |
| R | Corrections without trace | Addenda and correction requests append-only, with reason, old value and author | M042 |
| T | Asset put back in service without sign-off | Status path blocked (409 `signoff_required`) while an episode is open; return needs a signature | F101 |
| E | Separation loosened silently | `verifier_may_be_creator` audited with old and new values; **one administrator can switch it on** (no second approver). RS | F114 |
| I | Probe another order's status in the same organization | `use_closeout` answers only for In progress orders; low risk, same organization only | F104 |

## 9. Legal hold and retention

| | Threat | Control as built | Evidence |
|---|---|---|---|
| T | A record purged while held | Retention delete guard refuses held records; work orders are not purge-supported at all | `retention-and-legal-hold.md`, ruling R1b-1 |
| T | Hold placed on another organization's id | 404 unless the record exists in the caller's organization (fixed in R6b; before, a meaningless hold row could be created in the caller's own organization, no data crossed) | F119 |
| E | One person places and releases a hold | Release refused for the placer or their delegate | `RetentionService.ReleaseHoldAsync` |

## 10. Exports and QR deep links (R7a)

| | Threat | Planned control (R7a contract) |
|---|---|---|
| T | Formula injection in a CSV opened in a spreadsheet | Shared writer neutralises `= + - @`, tab, CR (F124) |
| I | Export wider than the list | Same filters and site scope; cost columns only with `view_costs`; new `requests.export` verb (RS) |
| R | Untraced bulk data leaving | `workorders.workorder.exported`, `requests.request.exported` with filter and row count |
| I | QR `/w/:code` reveals an order's existence | Signed-in only; resolved within the caller's organization and sites; the same not-found otherwise (F127) |

## 11. Residual risks (open at `344590d`)

| # | Risk | Note |
|---|---|---|
| RR-1 | No malware scanner | Anonymous photos stay off in the default deployment; turning them on needs a scanner wired to `IMalwareScanner` |
| RR-2 | No CAPTCHA or proof-of-work | Bot controls are token, timing, honeypot and limits only |
| RR-3 | Rate-limit windows in memory | Cleared by an API restart; not shared between API instances; per-address limits need `Web:TrustedProxies` |
| RR-4 | Link limit values cached 1 minute | A tightened limit takes up to a minute |
| RR-5 | No comment post rate limits | Per-author and per-tenant limits of Comments spec 5 C1 not built; held mentions never sent |
| RR-6 | Abuse-report links not built | Spec 7.7 |
| RR-7 | `verifier_may_be_creator` by one administrator | F114; second-approver alternative open for the Orchestrator |
| RR-8 | Supervisor grants in existing organizations | `requests.administer` and `comments.administer` reach new organizations only; existing ones need an administrator grant (conservative: fewer rights) |
| RR-9 | Retention back-stamp | Records whose event predates a policy's effective date are not stamped although the approve dialog said it back-stamps (R1b-2). Wording fixed in Run 7 (CO-R7-19): the dialog now states what the engine does (event on or after the effective date; only unstamped records dated by creation or user deactivation; existing stamps keep their date, never shortened); engine unchanged by ruling; each approval audits `records.retentionpolicy.backstamped` with the stamped and unstamped counts |
| RR-10 | Re-marked spam never purged | After a restore the stamp is "never eligible"; fail safe, data kept longer |
| RR-11 | Positive PIN signature not exercised end to end | Unit-tested only; live check owed |
| RR-12 | Status confirm miss has no floor delay | Low risk: 32-byte single-use token |
| RR-13 | Resend matches in two organizations | Same code and email in two organizations gets one resend in each; by design (codes unique per organization) |
| RR-14 | Print audit event not built | `workorders.workorder.printed` arrives in R7a |

## 12. RS items for the Gate 5 package (Run 3)

RS = ruled-sensitive (tenant isolation, roles, audit, retention, disclosure, safety). Source: the round records in the
Developer status file and the decision register.

| Round | Item | Area |
|---|---|---|
| R1 | Permission areas and baseline grants per spec 8; settings changes need administer on all sites; Operator refused administer and export; breach notices only to direct Supervisor/Approver role holders | roles |
| R1 | Work orders are not purge-supported (R1b-1); stamper keeps "policy in force on the event date" (R1b-2); back-stamp dialog wording fixed in Run 7 (CO-R7-19), engine unchanged by ruling | retention |
| R2 | F21/F32 SECURITY DEFINER resolvers for links and tokens | tenant isolation |
| R2 | F23 public CSRF kept | auth |
| R2 | F26 anonymous photos fail closed, no real scanner | security finding |
| R2 | F35 Auditor sees all requests in scope; intake admin reads need `requests.administer`; Supervisor `requests.administer` for new organizations only | disclosure, roles |
| R2/R3 | SF-20/F46 public audit rows with actor kind contact, source public, null actor id | audit |
| R3 | F43 safety second reviewer; F44 request tables under the retention purge guard; F45 status page disclosure; F49 creator cannot approve own order, separation on the real person; F53 resend resolver; `GET /users/{id}/qualifications` readable by the person | safety, retention, disclosure, roles, isolation |
| R3 | Shared-core touch: `IPurgeObserver` in the retention engine | retention |
| R4 | F54/F58 inspection records frozen and never purged; F61 to F63 signature levels; F62 shared session ends after the shared idle window; F65 permit hard stop; permits and safety acknowledgements regulated record types | audit, safety |
| R5 | F83 Supervisor `comments.administer` (new organizations only); F85 downtime authorized through the order; F88 no post rate limits; F89 "Visible to requester" disabled not absent; F84 multipart hashing in `ClientOperations` (shared core); `RetentionService` record-types listing (shared core) | roles, disclosure |
| R6 | F91 `sealed_regulated` snapshot; F92/F104 separation of duties and delegation; F98 low-risk by rank; F101 out-of-service gate on the asset status path (shared surface); F114 closeout settings by one administrator; F119 legal hold existence check (shared-core `RetentionService`; proposed Tier 2) | audit, roles, retention |
| R6 | Shared-core touches: `RetentionService` (listing, hold check), `SignatureService` (closeout signing, supersede), `AssetService` status gate | shared core |
| R7a | F124 `requests.export` verb in the four places; CSV export scope and neutralisation | export, roles |

The Orchestrator, not this document, assigns Tier 1 or Tier 2 to any finding (`docs/podium/domain-rules.md`).
