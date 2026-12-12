# Regulated electronic records pack (`regulated_records`)

Pack content version 1.0.5 (`backend/src/Wrenchwell.Packs.Content/regulated_records/regulated_records.pack.json`; 1.0.4 was release 0.2.0, build run15; 1.0.5, Run 16 R5 FX16-32, adds the report definitions' `definition_version` "1" and `formula_text` and changes nothing else). Rows REC-01 to REC-58 of the F3 file, built in Run 15 rounds R1 to R4.

Written by the Developer from the behaviour as built (decision register `docs/requirements/run15-decision-register.md`, architecture addendum `docs/architecture/Wrenchwell_Run15_Architecture_Addendum_v1.md`, `docs/api/CHANGELOG.md` Run 15 sections). This document holds no regulation text. A section number appears only on a line that starts with "Citation:". AI personas are lenses, not experts; nothing here is a legal or quality sign-off, and every check a person still owes is listed in part 8.

## 1. What the pack does and does not do

The pack records, calculates and reminds. It never certifies compliance, and nothing in the product states that a record, a signature or a program meets a requirement.

What it does:

- Shows the printed name, date and time and meaning on every signature, and keeps the content version and a label snapshot with each signature (REC-05 to REC-07).
- Lets the customer set a Part 11 style signature level per record type, including the core kinds work order, work order step and inspection record (REC-03, PD5). The content ships level suggestions as advice; the pack never applies them.
- Binds each signature to one record version with a hash and an algorithm identifier, freezes edits after signing, and takes changes as dated addenda (REC-10, REC-11, REC-50).
- Verifies every stored signature nightly, on demand, at install self-check and at restore; a mismatch fails the self-check (REC-12, REC-38, REC-44, PD17).
- Runs the signing ceremony checks: two components, owner-only use, people only, separation of duties, identity attestation, signing permission per meaning, slot sequence, optional device check (REC-15 to REC-30).
- Manages signer credentials: two-person recall and reset, signing lock after repeated failures, authenticator checks, access reviews (REC-31 to REC-35).
- Produces inspection copies, packets with a manifest and a verify-copy action, signature search and pack reports (REC-36, REC-37, REC-40, REC-57).
- Ships a tool that builds a validation support package from release evidence (REC-43).

What it does not do:

- It does not decide whether a rule applies to a record or to an organization. The customer's counsel decides applicability; the scope notice says so and the pack records the decision.
- It does not validate the system. Validation is the customer's duty; the validation support package is not a validation (PD18). Installation and operational qualification are run by the customer (HC5).
- It does not decide whether the customer's use is a closed or an open system. The customer records that classification (REC-53).
- It ships no signing statement text. The statement is a placeholder until the customer approves its own text (PD6).
- It ships no regulation text, no retention period for these records and no frequency.

Citation: 21 CFR Part 11 (pack citation); 21 CFR 11.1 (scope notice)

## 2. Switching on and off

- The pack is switched on and off per organization and per site through the existing pack switch (PD32). Content is pinned at switch-on.
- Switch-on needs the scope notice confirmed (422 `notice_confirmation_required` otherwise). The validation statement and the system definitions notice are shown and are not a switch-on gate (F1655).
- What the switch gates (PD1): the new screens, the notice, the pack settings, the per-type step-up relax mode, the identity attestation requirement, the signing-disable count, the policy acknowledgment block, the device check and the pack reports, plus the new refusals that depend on them. The Run 9 signing services keep working for every tenant; reads and existing signature levels never stop.
- Two behaviours apply to every tenant, pack on or off (disclosed): a recalled credential (`must_change`) is enforced at sign-in and at signing (F1603), and every signing refusal writes its audit row (F1620; an unwritable row answers 500).
- Switch-off blockers: a record with a Part 11 style signature level that is half signed blocks switch-off (REC-04); the 409 lists each item.
- After switch-off: the stricter signing behaviours stop for new signings only. Old signatures stay readable and verifiable; verify and view-as-signed are served after the pack is off (REC-14). The pack settings read answers 404 only when the pack is off at the organization and at every site (F1633).

## 3. Roles and permissions

Areas and verbs used by the pack:

| Area and verb | Used for |
|---|---|
| `pack_records.view` | read pack records and their signatures; the awaiting-signature report |
| `pack_records.create` | create pack records and drafts |
| `pack_records.sign` | sign a pack record slot; holding it makes a person a signer for the access review and credential checks (F1658) |
| `pack_records.administer` | draft and approve the regulated records pack settings |
| `work_orders.sign` | sign work order steps and closeouts; also counts as a signing permission (F1658) |
| `audit.view` | view a record as signed, verify all signatures, the reports other than awaiting-signature (PD7) |
| `users.administer` | credential requests, signing locks, credential checks |
| `configuration.view` | read the pack settings screen (F1627) |
| `records.export`, `reports.export` | inspection copies, packets and report exports |

Baseline roles and templates:

- Administrator and Read-only/Auditor keep their baseline grants. The access review record type is visible only to these two roles. The restricted system document types are readable only by the roles in the protected setting (default Administrator and Read-only/Auditor).
- Role templates shipped: `e_record_reviewer` and `e_record_approver` (per site; `pack_records.view` and `pack_records.sign`). Slot authority per meaning is the layout key `slot_templates` (REC-27).
- A role granting `pack_records.sign` to a person without an identity attestation is refused while the pack is on (422 `identity_attestation_required`, REC-25, PD13). Invitations are exempt at grant time; the signing-time check still refuses (F1640).

Who cannot act (PD10, REC-19, REC-21):

- No rule, import, sync, API key, service account, system job or AI signs. A person acting through one of those sources is refused 403 `signature_human_only`; a non-person caller is refused 403 `regulated_action_person_only`. Each refusal writes one audit row.
- Delegation never covers signing (403 `signature_delegate_not_allowed`). No administrator, support user or break-glass account signs for another person; a body naming another signer is refused 422.
- A badge or shared-device session cannot give a Part 11 style signature (REC-18).
- A sign-only external account is refused on a Part 11 style slot unless the protected setting allows it (PD14, REC-52).
- AI never signs and no AI provenance enters signed content (PD21, REC-49).

## 4. Record types, signing and addenda

Levels:

- `simple`: a signature by a signed-in person with their password.
- `part11` (shown as "Part 11 style"): the full ceremony. The first signing in a session needs all components; the relaxed mode for later signings is a per-type setting a second administrator approves (PD8). The second component is an authenticator app only; passkey-only and SSO-only people get a named refusal (403 `signature_second_factor_unavailable`, PD9). Biometric signing is not offered.
- The level in force at signing time applies, and each signature stores the level it was made under.

Slots and meanings:

- Meanings are data: review, approval, responsibility, authorship and review of imported record. A slot names its meaning; free text is not taken. A retired meaning is refused at slot signing (422 `signature_meaning_retired`); system meanings cannot be retired (F1618).
- Separation of duties (PD11): the earlier signer is always excluded, the record creator where an author slot exists, and `allow_override` is false.
- One signature per person, slot and record version. The signing screen shows what is signed and the statement in force.
- Before Part 11 style signing a person must have acknowledged the revision in force of each policy document (409 `policy_ack_required`, setting default on, PD19, REC-48). An acknowledgment of an earlier revision does not count. The policy acknowledgment also applies at permit slot signing (F1670).
- Training: a missing e-record training warns at grant and at signing and does not block (REC-47).
- Signing lock: after the configured number of failed attempts (rule data, 0 = off) every signature of the person is refused until a two-person reset; break-glass never clears it; an emergency-type notice names user, record and time (PD12, REC-33). Throttled attempts count and write a refusal row (F1652).

Record type shipped: `access_review` (regulated, simple level, slot 1 "Reviewed by", meaning review, signer needs an identity attestation, visible to Administrator and Read-only/Auditor only). A person starts the review record; the job only sends the due notice.

Addenda and changes after signing:

- An edit after a signature at the current version is refused (409 `record_partially_signed`). A locked record is not edited (409 `record_locked`) and the refusal is audited. A closed regulated record takes dated addenda only; there is no reopen and no automated close (REC-50).
- An addendum can carry its own signature (content schema `addendum_v1`); it verifies in the single and bulk verify.
- Imported and legacy records stay unsigned. A person reviews them by a new signature with the meaning "review of imported record" (REC-51).
- Outside signatures (paper or contractor scans) attach as labelled register document links and are never a signature (REC-52).

No approval queue exists. A protected change by a non-person, a signature by a refused source or an edit of a locked record is refused with an audit row; nothing waits for approval.

Citation: 21 CFR 11.50 (signing statement placeholder); 21 CFR 11.10 (level suggestions); 21 CFR 11.10(j) (policy acknowledgment); 21 CFR 11.10(i) (training requirement, warn only); 21 CFR 11.100 (external signers setting)

## 5. Settings

Every value change is a draft with a reason and an effective date, approved by a second person holding the setting's verb (the drafter cannot approve: 409 `approver_must_differ`). Source label: SME = a working default of the AI SME panel, still to be set by the customer or a practitioner; INF = a product default with no source figure; counsel = counsel decides.

| Key | Default or none | Protected | Who approves | Source label |
|---|---|---|---|---|
| `regulated_records.signing_device_check` | off (off, ranges, registered_devices) | yes | second person with `pack_records.administer` | INF |
| `regulated_records.signing_ranges` | none (empty list, at most 50) | yes | second person with `pack_records.administer` | INF |
| `regulated_records.restricted_document_types` | admin_guide, security_pack, data_dictionary, validation_package | yes | second person with `pack_records.administer` | INF |
| `regulated_records.restricted_document_roles` | Administrator, Read-only/Auditor | yes | second person with `pack_records.administer` | INF |
| `regulated_records.credential_review_periodic` | false | yes | second person with `pack_records.administer` | counsel |
| `regulated_records.credential_check_interval_days` | 0 (off) | yes | second person with `pack_records.administer` | INF |
| `regulated_records.credential_check_grace_days` | 14 | yes | second person with `pack_records.administer` | INF |
| `regulated_records.access_review_interval_days` | 0 (off) | yes | second person with `pack_records.administer` | INF |
| `regulated_records.policy_ack_block` | true | yes | second person with `pack_records.administer` | counsel |
| `regulated_records.policy_ack_document_kinds` | esign_policy | yes | second person with `pack_records.administer` | counsel |
| `regulated_records.signing_statement_text` | none (placeholder in force) | yes | second person with `pack_records.administer` | counsel |
| `regulated_records.allow_external_signers_part11` | false | yes | second person with `pack_records.administer` | counsel |
| `regulated_records.esystem_classification` | not_decided (not_decided, closed, open) | yes | second person with `pack_records.administer` | counsel |
| `regulated_records.esystem_classification_note` | none | yes | second person with `pack_records.administer` | counsel |
| Step-up mode per record type | strict | yes | second administrator | counsel |
| Password aging (organization value; the pack supplies a default only when unset) | 90 days, labelled unverified | org setting | administrator, as built | SME |
| `signature.failure_disable_count` (rule data) | unset (the existing throttle only) | rule data | rule data approval as built | INF |

Citation: 21 CFR 11.10(j) (policy_ack_block, policy_ack_document_kinds); 21 CFR 11.50 (signing_statement_text); 21 CFR 11.100 (allow_external_signers_part11); 21 CFR 11.3(b)(4) and 21 CFR 11.3(b)(9) (esystem_classification and its note)

## 6. Retention, export and packets

Readable and electronic forms (PD16): printable HTML, CSV and JSON. There is no PDF.

- Single-record export: the record with its signatures (`signatures.csv`), a verify result (`verify.json`) and a manifest (schema version 1.1 with counts, a partial flag and excluded reasons). A record the caller cannot read is the unknown-id 404.
- Inspection set packet (`inspection_set`): records filtered by type, date range, signer, meaning, status and site. A set marked partial names counts and reason codes only.
- Verify-copy: `POST /packets/{id}/verify` recomputes the file hashes against the manifest (410 `packet_expired` after expiry).
- Signature search by stored printed-name snapshot and by user id; status filter valid or content_changed (REC-40).
- Every export writes its own audit event before bytes are served. Every register document download of a controlled document writes `assets.documentrevision.downloaded` first (PD20).
- Retention: the access review record is kept until the organization sets a period (no shipped period). Signatures stay with their record for the record's retention. Audit rows are never purged and carry no retention stamp (PD17). Retrieval and signature verify work throughout retention and at restore (`restore.sh`, `restore.ps1`, F1623).
- Availability: this pack ships no source time limit for producing records. The 24-hour source figure belongs to the Food pack (see `docs/packs/food.md` part 6); the product target there is the packet budget, not the source figure.

## 7. Reports

Eight reports. From content 1.0.5 (Run 16 R5, FX16-32) each definition carries `definition_version` "1" and a `formula_text` (counts and facts only, no verdict word and no regulation text), shown on the list item, the run answer and as the first CSV line "Formula: ...". A site pinned to 1.0.4 keeps 1.0.4 (no formula). The formula below is the row source as built.

| Code | Name | Formula as built |
|---|---|---|
| `regulated_records.signatures_by_signer` | Signed records by signer, meaning and date | One row per signature of a pack record at the caller's sites; status valid when the signed version equals the current version, else content_changed; filters signer (snapshot or current name), meaning, type, level, status, date |
| `regulated_records.awaiting_signature` | Records awaiting a signature | Active slot assignments with no signature of that person and slot, at the run's sites |
| `regulated_records.signers` | Signers: identity check, training and policy acknowledgment | One row per person holding a sign verb now and per sign-only external account: attestation, training state, acknowledgment of the revision in force, authenticator, last sign-in, last credential event |
| `regulated_records.failed_signings` | Refused and failed signing attempts | Refused and failed signing attempts, qualification blocks and signing locks set |
| `regulated_records.credential_events` | Credential events of signers | Credential and access events of people: password, authenticator, lockout, deactivation, recalls, checks |
| `regulated_records.access_reviews` | Access reviews | Access review records at the run's sites with their slot 1 signature |
| `regulated_records.verification_runs` | Signature verification runs | Bulk verification runs of the organization, newest first |
| `regulated_records.inspection_copies` | Inspection copies and exports | Export requests, packets built and inspection copies built or refused |

Dashboard tiles: signers without current e-record training, signers who have not acknowledged the policy in force, signature verification mismatches. Each tile is a count of a flag in the report it names; it is not a score and not a verdict.

## 8. Known limits, deferred items and open questions

Known limits as built:

- Biometric signing, offline Part 11 style signing and a signed export manifest are not built (deferred below).
- The work-order readable form of signatures is deferred (F1622, Tier 2 follow-on).
- The security-contact copy of the recall notice for signer targets is not sent; only the person is told (R3 note).
- The About screen does not show the release risk field (R3 note).
- The grant-time training warning is not shown on team grants and invitations; the signers report lists them (R4 note).

Deferred rows (PD30; not built, no behaviour depends on them):

| Row | Title | Reason |
|---|---|---|
| REC-23 | Biometric signatures are not supported | Could; biometric signing is not offered (PD9) |
| REC-42 | Clock health alert against a named time source | Could; the Run 9 server clock health check is unchanged |
| REC-55 | Signed export manifest (digital signature, licensee key) | Could |
| REC-56 | Offline Part 11 style signing | offline needs native screens |

Rows held for R9 on the Orchestrator's GO (otherwise deferred with a reason at Gate 5): REC-54 (protected exports required by the customer, one setting) and REC-58 (controlled documents with author, reviewer and approver signatures, as data).

### F3 open questions (recorded, never asked)

Short forms; the F3 file and the entry files hold the full text. The default is what the product does meanwhile, written by the Developer from the behaviour as built; it is not a ruling and not a source statement.

| Id | Question | For | Default meanwhile |
|---|---|---|---|
| F3-Q1 | Which maintenance and calibration records fall under Part 11 | counsel, quality head | The customer sets the level per record type; the content suggestions are advice only |
| F3-Q2 | Whether GxP customers want maintenance records in a CMMS or only a feed | Orchestrator, quality head | Records are held in the product and exported as HTML, CSV and JSON |
| F3-Q3 | Whether password plus authenticator app or passkey meets two components, and how SSO users sign | counsel, identity engineer | Authenticator app only at signing; passkey-only and SSO-only people get a named refusal |
| F3-Q4 | What a continuous period of controlled access is | counsel, quality head | Strict: all components at every signing unless a second administrator approves the relaxed mode for a type |
| F3-Q5 | Whether a phone-unlocked passkey is a biometric signature | counsel | Biometric signing is not offered |
| F3-Q6 | Closed or open system for a licensee server and a hosted tenant, and which signature standard | counsel | The customer records the classification (default not_decided); the product makes no determination |
| F3-Q7 | Periodic credential review versus password aging | counsel | Password aging stays; periodic review is a recorded mode, off by default |
| F3-Q8 | Where the signature certification is filed | counsel | A register document type holds the customer's letter; filing is the customer's |
| F3-Q9 | What a validation package must hold and who runs installation and operational qualification | quality head, validation lead | The tool builds a validation support package; it is not a validation; the customer qualifies |
| F3-Q10 | Server receipt time as the offline signing time | counsel | Offline Part 11 style signing is not built; the server clock is the time of record |
| F3-Q11 | One signature per record or per step | technician, quality head | Both exist as built; the customer's layout decides |
| F3-Q12 | Meanings and identity-check methods real teams use | quality head | Starter lists of five meanings and two identity methods, the customer's to edit |
| F3-Q13 | Which types need a training block and which retention periods apply | quality head, counsel | Training warns and does not block; no retention period is shipped |
| F3-Q14 | Who the system security unit is and who gets the alert | IT lead, quality head | The signing lock raises an emergency-type notice; who it should reach is open |
| F3-Q15 | Whether signing is limited to registered devices | IT lead | Device check built and off by default |
| F3-Q16 | Contractor signers or paper attachments | maintenance manager | Sign-only accounts are refused on Part 11 style slots by default; scans attach as labelled links |
| F3-Q17 | Which part of the signing ceremony ships in 1a | Orchestrator | The Run 9 ceremony with the Run 15 additions ships; scope is the Orchestrator's |

### Owed human checks (not done by AI personas; not a compliance sign-off)

| Id | Check | Owner | Default meanwhile |
|---|---|---|---|
| HC1 | Counsel reviews the notices, the banned-words list and the Part 117 tripwire patterns (PD24) | counsel | Notices ship as placeholders marked counsel to confirm |
| HC2 | A person verifies the 2-year retention figure and the 7-working-day figure and their citations against the primary source (ecfr.gov) before the release gate and sets `effective_from` | quality person | Both figures ship as data labelled unverified |
| HC3 | A metrologist reviews the tolerance modes, the rounding rule and the self-test vectors (F2-Q13) | metrologist | Exact comparison; displayed rounding labelled unverified; vectors draft |
| HC4 | A practitioner sets the floor tap target and times a real routine closeout | practitioner | Working default 3, data |
| HC5 | The customer validates (installation and operational qualification, F3-Q9) | customer | The validation support package is shipped and is not a validation |
| HC6 | Counsel answers F3-Q3 to F3-Q7 before any Part 11 style claim | counsel | The conservative defaults of part 8 stay in force |
| HC7 | A planner decides the sanitation completion counting | planner | The report lists cancelled and consolidated orders in their own state |
| HC8 | The Orchestrator listens to the narrated demo and decides on sharing | Orchestrator | The demo is not shared |
| HC9 | A QA lead reads the first printed record, packet cover and report for wording | QA lead | Wording scans in the structural suite only |
| HC10 | A real-device run of the floor list in a wet environment (not testable by script) | technician | Browser run only |
| HC11 | The Orchestrator confirms the late margin default and the report age bands (SME items) | Orchestrator | 60 minutes; bands 7, 30, 90 days |
| HC12 | A person confirms which records count as general adequacy (F2-Q11) | counsel, QA | Slot 2 anchors on calibration records of the Food instrument class only |
