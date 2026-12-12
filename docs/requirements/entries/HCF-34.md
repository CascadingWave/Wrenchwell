---
id: HCF-34
title: "Fire control plan register as a controlled document kind"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "R4/H"
round: "R4"
status: Resolved
source: "F6 file row HCF-34 (WOM-52, AST-19, PMS-22); grounding G4 (HCF-34); Run 13b Addendum HR22"
tag: REUSE
decisions: ["HR22", "HR1", "HR28", "HR29", "D12"]
owner-overlap: "HCF-35 (plan checklist, same header), HCF-36 (deferred, same register), HCF-40 (packet section plan), HCF-42 (regulated, new revision as correction), R1 notice HCF-06"
screens: ["Documents register: Fire control plan kind", "Document detail and revision list", "Pack landing page"]
components: ["ControlledDocumentService (Assets/ControlledDocuments.cs:23)", "DocumentService.ApproveAsync (Assets/Documents.cs:306)", "DocumentKindsPackHandler (Assets/PackContentHandlers.cs:92)", "controlled_document_review_due job (Hosting/OrganizationJobs.cs:55)"]
---

# HCF-34 - Fire control plan register as a controlled document kind

## Requirement

**Fire control plan register.** The licensee stores its written fire control plan as a controlled document: revision number, author, approver, effective date, reason for change, review date (reminder through the single reminder service), earlier revisions readable and not editable, and which sites the plan covers. The plan text is the customer's; the product does not write it and AI does not draft it.

Priority (F6): Must (Pack-1). Source (F6): REG [V] 482.41(b)(5); WOM-52, AST-19, PMS-22; SME:WF.

## Grounding

Tag: REUSE. F6 gap HG3 is stale. The Run 9 R5 register exists: `Assets/ControlledDocuments.cs:23` (service), `RegisterAsync :30` (type from config list, site or organization-wide, REQUIRED owner, review interval 1 to 120 months, first review date), `ReviewAsync :94`, `ChangeOwnerAsync :140`; entity `Data/HandWritten/Run9R5.cs:132-153` (one SiteId or none, `:138`); routes `Api/Endpoints/PermitsDocumentsHoldsR5Endpoints.cs:137-157`. Review reminders: lead days rule `documents.review_reminder_days` (30 and 7), notice `controlled_document_review_due`, job `Hosting/OrganizationJobs.cs:55`. Revisions carry RevisionNo, RevisionNote, EffectiveDate, SupersededAt, ApprovedBy; a second person approves (never the uploader) and supersedes earlier revisions in one transaction (`Assets/Documents.cs:306`). Document kinds come from any pack (`Assets/PackContentHandlers.cs:92`, item shape `safety_energy_control.pack.json:35-43`). Gap: the row holds one site or none, so "sites covered" is a header field.

## Design

- DATA: document kind `hcf_fire_control_plan` in `document_kinds`: `controlled`, `approval_required`, `regulated` (person-only), `signature_level: simple`, `form: attached`; header layout fields `author`, `approver`, `effective_date`, `reason_for_change` (required from revision 2), `sites_covered` (site list), review date mirrored from the register.
- CODE: none (a label seam at most). No migration.
- Revision 4 becomes current from its effective date; until then revision 3 stays current (reads compute current-on-date). Revision 3 stays readable with its dates. A correction of an approved revision is a new revision (frozen revisions).
- Tenant: foreign or out-of-site document id gives 404 with the unknown-id body. Concurrency: simultaneous approval of one revision, one wins, the other 409.
- Not built: plan text, templates, AI drafting.

## Acceptance

### HCF-34-AC1: Revision 4 supersedes revision 3 from its effective date
- **Given** the fire control plan for Main Hospital (Mercy Valley Medical Center, synthetic) has revision 3 approved with effective date 2026-02-01 and a review date 2027-02-01, and Dana Whitfield uploads revision 4 with effective date 2026-12-15 and reason "Added north annex"
- **When** Hannah Pruitt (a different person) approves revision 4 on 2026-11-27
- **Then** revision 4 is approved and `sites_covered` lists Main Hospital and North Annex; revision 3 stays readable with its dates and is current until 2026-12-15, after which revision 4 is current and revision 3 shows `superseded`

### HCF-34-AC2: Uploader cannot approve and a non-person cannot
- **Given** revision 4 uploaded by Dana Whitfield
- **When** Dana tries to approve it, and then a rule, an API key and an import row each try to approve
- **Then** each answer is refused (422 self-approval, and `regulated_action_person_only` for the three non-person sources) with one audit row per refusal and revision 4 still `pending_approval`

### HCF-34-AC3: Review reminder reaches the named owner once
- **Given** the plan has a review date 2027-02-01 and the reminder lead days are 30 and 7
- **When** the reminder job runs on 2027-01-02, 2027-01-02 again (replay), and 2027-01-25
- **Then** one `controlled_document_review_due` notice on 2027-01-02, none on the replay, one on 2027-01-25

### HCF-34-AC4: Foreign and unseen plan ids are 404 (cross-org, negative control)
- **Given** Bravo's administrator, and Omar Haddad whose scope is North Annex only, and an unknown uuid
- **When** each asks for Alpha's Main Hospital plan
- **Then** all three answer 404 with one identical body; control NC1: Hannah Pruitt (Main Hospital) 200; control NC2: Bravo's administrator reads Bravo's own plan 200

### HCF-34-AC5: Simultaneous approval and replay
- **Given** revision 4 pending and two approvers
- **When** both approve in the same instant, and one repeats its request with the same operation id
- **Then** exactly one approval and one audit row; the second approver gets 409; the replay returns the first answer

### HCF-34-AC6: No standards text and no patient data in the kind
- **Given** the shipped `healthcare/*.pack.json`
- **When** the structure tests run
- **Then** no clause number or NFPA reference outside `citation`, no frequency, and no patient-data key in the kind and header layout

## Deviations and open points

None beyond the spec section 13.

## Build notes (Run 13b R4)

Resolved in round R4 (commit 3c10cb10 red-first tests and the R4 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR4*Tests.cs, HealthcareFx13bTests.cs, Tests.Structural/Run13bRoundR4Tests.cs and Run13bFx13bTests.cs (FX13b-7, 8 and 9 are test-stability items edited in the named tests; FX13b-10 regenerated the data dictionary). Forks F1560 to F1565 in the run status file.
