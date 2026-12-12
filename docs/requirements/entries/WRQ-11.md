---
id: WRQ-11
title: "Request categories with their own forms"
module: "Work requests (WRQ)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R2 (tests 93964c5, 452e1b2; code def71ab, 0478726, 97340f5; R2 close commit after 97340f5); integration Run3 529/529 and E2E run3-r2a, run3-r2b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row WRQ-11; docs/requirements/modules/cmms-business-requirements.md line 37"
parent: "WRQ-11 (Module A). Tags CMP 3/4; RES 2."
decisions: ["Addendum D2", "BR DH4", "BR P3"]
owner-overlap: "WRQ-03 fields, WRQ-10 routing, WOM-40 custom fields (separate record type), config lists"
screens: ["scr-wrq-category-list", "scr-wrq-category-form", "scr-wrq-public-form"]
components: []
---

# WRQ-11 - Request categories with their own forms

## Requirement

Full source text: "Admins can define request categories with their own forms and required fields."

Screens: scr-wrq-category-list, scr-wrq-category-form (fields: type, required, visible to anonymous), and the dynamic fields on scr-wrq-public-form and scr-wrq-staff-add. Permission area: requests (administer).

REUSE: `app.config_list` kind `category` for the list; the custom field data-kind vocabulary (text, number, date, choice, bool) from `custom_field_definition` [V grounding_A section 11]. NET-NEW: `request_category` plus a versioned `request_form` (like checklist versions): a request stores the form version it was captured under. Custom field definitions on requests are a separate record type from WOM-40.

Decision (RS, disclosure): a field is visible to anonymous users only by explicit admin choice, default off, because it widens what the public form discloses. Decision: start with a seeded short list plus a mandatory Other; a retired category stays on old requests and cannot be picked for new ones; editing a form creates a new version, older requests keep their captured values under the old version. Audit: requests.category.created, requests.category.retired, requests.categoryform.versioned.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil Raman [SME]: free-text categories grow into 40-option lists nobody reads; seed a short list and a mandatory Other [V grounding_B2].
- Priya Nair [SME]: anonymous visibility of a field is an explicit choice, default off [V].
- Rosalie Thibodeaux [SME]: required fields on a phone form cost taps; keep category forms short [INF].
- The seed list contents are [U] pending a practitioner.

## Acceptance

### WRQ-11-AC1: Category form with a required field

- **Given** category "Leak" with required field "Is water on the floor?"
- **When** a requester picks Leak and submits without answering
- **Then** the field appears, submission is refused with an inline error, and answering lets it save

### WRQ-11-AC2: Retired category

- **Given** a retired category
- **When** old requests are opened and a new request is started
- **Then** old requests keep the category and new ones cannot choose it

### WRQ-11-AC3: Anonymous visibility defaults off (negative)

- **Given** a new category field
- **When** the public form renders without the admin enabling anonymous visibility
- **Then** the field is not shown or served to anonymous visitors, and a Requester without requests.administer cannot create the field (403)

### WRQ-11-AC4: Form version

- **Given** requests captured under form version 1 and an edited form version 2
- **When** an old request is opened
- **Then** it shows its values under version 1 and the change is audited

### WRQ-11-AC5: Phone and tenant isolation

- **Given** a 320 px phone and an organization B administrator
- **When** the requester fills a category form and B lists A's categories
- **Then** fields stack in one column with the right keyboard per type, and B gets 404 for A's ids

## Out of scope here

Work order custom fields (WOM-40); routing (WRQ-10).

## Open questions

- Seed category list: supplied with the Developer's seed; confirm with a practitioner.

## Test notes

backend: form versioning, field visibility flag. api: anonymous payload omits hidden fields, 403, 404. e2e: category form, @phone.
