---
id: REF-57
title: "Authorized company official: the role, and signing enforced on the signing path"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R5"
status: Resolved
source: "F5 file row REF-57 (S84 84.106(f), (h)(3), (m)(4)(xii); WOM-25; WOM-51; PLT-16; PLT-17); grounding G4 (REF-57)"
tag: PARTIAL
decisions: ["RR20", "RR27", "RR2", "Run 12 S22, S35"]
owner-overlap: "REF-46 extension request (R4, signed by the official), REF-53, 54, 55 (same round), REF-56 (packet line 'uploaded copy'), REF-73 permissions and role templates (R7), PLT-17 delegation (not used for pack signing)"
screens: ["Role templates (admin/access/role-templates)", "'Who may sign' panel on plan, request and statement screens", "Sign-only accounts (existing)"]
components: ["role template authorized_company_official", "restrict_signing_to_templates (signing-path check)", "slot_signers and user_ref_requires_verb", "GET /pack-record-types/{code}/eligible-signers", "POST /sign-only-accounts (existing)"]
---

# REF-57 - Authorized company official: the role, and signing enforced on the signing path

## Requirement

**Authorized company official.** The pack ships a role "authorized company official" for signing extension requests, plans, relief requests and chronic leaker statements. The customer names the people. The signature is made in the product at the customer's chosen level, or a signed copy is attached to the record. A person cannot hold the role only by delegation without the matching assignment (PLT-17).

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.106(f), (h)(3), (m)(4)(xii); WOM-25; WOM-51; PLT-16; PLT-17 [V]

Open question (F5 file): an executive without an account: attach a signed copy (Q18); signing for a document that is not a work order (CG10)

## Grounding

Tag: PARTIAL (CG10 is stale; the role check at signing is the real gap). RR20: signing as the authorized company official enforces the template's slot signers ON THE SIGNING PATH (additive: `restrict_to_templates` is today enforced at create, entries and links only), so a planner with `pack_records.sign` cannot sign as the official; sign-only external accounts and attached signed copies are supported as built.

- Signing of non-work-order subjects is built: `record_signature` has one subject column (S35: pack_record, certification, document_revision); `RecordSignatureService.SignAsync` (`RecordSigning.cs:186-258`) signs pack record slots at level simple or Part 11 (`PackSignatureLevels`, `RecordSigningCore.VerifyAsync :96-121`), canonical signed content hashed (`PackRecordSupport.SignedContent`).
- Sign-only external accounts (`app.external_account` kind `sign_only`, expiry, scoped to ONE record type and slot, `M095:234-256`, `RecordSigning.cs:276-286`), `POST /sign-only-accounts` (`SigningR3Endpoints.cs:116-121`), password and code at every signing (`RecordSigningCore.VerifyAsync:100-102`).
- PIN re-authentication on slots that allow it (`PackPinSigning.cs`, FL8, `allow_pin`).
- Role templates per person per site with dates (`RoleTemplates.cs:120-175`); `HoldsTemplateAsync` reads assignments only, not delegations (`PackRecordSupport.cs:82-94`), so "no role by delegation alone" holds.
- Layout controls: `slot_signers` (`RecordSigning.cs:318-320`), `user_ref_requires_verb` (`PackRecordService.cs:829-836`), `restrict_to_templates` (`PackRecordR12Support.cs:113`).

F5- findings (G4):
- F5-REF-57-1: CG10 is STALE; what is missing is "only a holder of the official role signs".
- F5-REF-57-2 (gap, Tier 1 candidate): `restrict_to_templates` is enforced at create (`PackRecordService.cs:157`), entries and links (`PackRecordLinksEntries.cs:300,389`), `LockoutRecordService.cs:784`, but NOT at the signing path: `SignLockedAsync` (`RecordSigning.cs:259-330`) calls no `EnsureTemplateAsync`. A planner holding `pack_records.sign` could sign an extension request. Fix: one `EnsureTemplateAsync(layout, row.SiteId)` call in the signing path behind an opt-in layout key, plus a structural test over every regulated layout.
- F5-REF-57-3: the verb: `pack_records.approve` (template-only, S22) is the conservative choice (no migration, no CHECK widening, `AccessContracts.cs:158,218`); the template grants `pack_records.view`, `.sign`, `.approve`. This spec fixes it so; R7 plans a template named `refrigerant_authorized_official` and a verb `refrigerant.sign`: the template code here stays `authorized_company_official` and R7 maps its names to these grants (reconciliation), the enforcement does not change.
- F5-REF-57-4: "signed copy attached" is weaker (the product cannot verify the scan): kept only as a `document_ref` on a record that the official ALSO signs in product as the attesting signature, and the packet line reads "uploaded copy" (Priya Nair). Never a substitute for the signature slot. This deviates from the F5 acceptance wording ("a signature or an attached signed copy") and is a ruling for Owner recorded in RR20.

## Design

- Content: `role_templates` item `authorized_company_official` (per_site true, `site_pack_required` true, grants `pack_records.view`, `pack_records.sign`, `pack_records.approve`); `signature_meanings` `official_signature`; `signature_slot_rules` one per official record type (`signer_role approver`, `allow_pin false`, level from the type's `signature_level`, default simple, Part 11 reachable); layouts name `authorized_official` (user_ref, `user_ref_requires_verb pack_records.approve`), `slot_signers {official authorized_official}` and `restrict_signing_to_templates [authorized_company_official]`.
- Glue (generic, no pack id): `PackRecordService.SignLockedAsync` calls `EnsureSigningTemplateAsync(layout, row.SiteId)` when the layout names `restrict_signing_to_templates`; the check reads role ASSIGNMENTS at the record's site as of the signing date (delegations never count); a sign-only external account is accepted only when its scope is this record type and slot (which is what the account already means). Refusal: 403 `template_required`, audited `records.signature.refused` with the template codes, in its own short transaction. The check is opt-in, so Fleet and Safety layouts are unchanged.
- Who may sign: `GET /pack-record-types/{code}/eligible-signers?siteId` (`refrigerant.view`) returns the slot, the template codes and the people holding them with their start dates; the plan, request and statement screens show it before a user starts, with the text "a signature by someone else is not the company official's signature" (Walter Fontaine).
- Signing modes: `signature_mode in_product` (default) or `attached_copy` (the official, or the official's sign-only account, signs the slot as attesting the copy; `signed_copy` document required; the packet and screen say "uploaded copy"). No record locks on an attachment alone.
- Naming the people: the customer assigns the template per person and site through the existing role template instantiation (`roles.administer`, grant ceiling, reason); this row adds no instantiation route.
- Structural test: every regulated REF layout declares one of `slot_signers`, `restrict_signing_to_templates` or `signing_open` with a stated reason; the R5 official types must name both `slot_signers` and `restrict_signing_to_templates`.
- Audit: existing `records.packsignature.signed`, `records.signature.refused`, `access.roletemplate.instantiated`. No new event.
- Permissions: sign by template; read of signers `refrigerant.view`; `roles.administer` to assign.
- Retention: signatures follow the record. Migrations: none.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: if a planner can sign the extension request, the company has not signed it; the refusal must be at signing, not only at create [INF].
- Priya Nair [SME]: an uploaded scan has no identity check; the packet must say "uploaded copy" and the official still signs in product (or through the sign-only account) as the attestation [INF].
- Colette Landry [SME]: the official is often a facilities director at another address; the sign-only account with a code is how he signs without learning the app [INF].

## Acceptance

### REF-57-AC1: a planner cannot sign as the official (source acceptance, RR20)
- **Given** Alpha, a complete `retrofit_retirement_plan` draft at Cold Store 2, Dev Patel holding `pack_records.sign` through the planner role and no official template, and Rita Vasquez holding `authorized_company_official` at Cold Store 2
- **When** Dev signs the official slot, then Rita signs
- **Then** Dev gets 403 `template_required` with one `records.signature.refused` row and the plan stays draft; Rita's signature locks it; the same attempt through the generic sign route by Dev is refused identically (the check is on the signing path, not only at create)

### REF-57-AC2: delegation alone does not make an official
- **Given** Rita delegating her approvals to Dev for 2027-06-01 to 2027-06-30 through PLT-17, and Dev signing a request on 2027-06-10
- **When** Dev signs
- **Then** 403 `template_required` (assignments only), and after `roles.administer` assigns Dev the template at Cold Store 2 with a reason, Dev's signature on 2027-06-12 is accepted

### REF-57-AC3: the role is per site
- **Given** Rita assigned at Cold Store 2 only, and a request record at Depot North
- **When** Rita signs the Depot North request
- **Then** 403 `template_required` (and Rita cannot even open it if her site scope excludes Depot North, 404); a person holding the template at Depot North signs it

### REF-57-AC4: an executive without an account signs through a sign-only account
- **Given** an administrator creating a sign-only account for Gordon Ames scoped to type `schedule_extension_request`, slot `official`, expiring in 7 days
- **When** Gordon signs that request, then tries the plan type with the same account, then tries after expiry
- **Then** the first signature locks the request with the signer shown as "external, sign-only"; the second is refused (scope), the third is refused (expired); password and code are needed at each signing

### REF-57-AC5: attached copy never replaces the slot
- **Given** a plan with `signature_mode attached_copy` and the signed scan attached
- **When** a person without the template tries to lock it by status, and Rita signs the slot
- **Then** the status path is refused (a regulated record locks only through the slot), Rita's signature locks the plan, and the packet and screen show "uploaded copy" next to the signature; with no document attached the signature is 422 `required_field`

### REF-57-AC6: who may sign is shown before starting
- **Given** two holders of the template at Cold Store 2 and none at Depot North
- **When** a coordinator opens the plan screen at each site and calls `GET /pack-record-types/retrofit_retirement_plan/eligible-signers?siteId=...`
- **Then** Cold Store 2 lists both names with start dates, Depot North lists none with the text that no official is assigned, and Bravo's administrator gets 404

### REF-57-AC7: structural scan over every regulated layout
- **Given** the shipped pack file
- **When** the scan reads every regulated REF layout
- **Then** each declares `slot_signers`, `restrict_signing_to_templates` or `signing_open` with a reason, the four official types name both, and a planted layout without any of them fails the test (planted-file control)

### REF-57-AC8: AI and rules, replay
- **Given** an AI source, a rule action, and a locked plan
- **When** each tries to sign, and Rita's sign request is sent five times
- **Then** the AI and rule attempts are 403 `regulated_action_person_only` with `records.regulatedaction.refused`; replays of Rita's request are 409 `record_locked` with one `records.packsignature.signed`; NC1 (Rita reads the plan, 200), NC2 (Rita signs a valid draft, 200)

## Deferred

Delegated signing for an absent official (unsupported by design; a ruling for Owner); identity verification of an uploaded scan; a second approver for the official's own signature.
