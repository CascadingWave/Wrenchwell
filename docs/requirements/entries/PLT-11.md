---
id: PLT-11
title: "Organization, sites and site scoping"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DH4", "A11", "A22"]
owner-overlap: "Owner. PLT-16 supplies site-scoped permissions; PLT-39 time zones and calendars."
screens: ["scr-plt-site-list", "scr-plt-site-add", "scr-plt-site-detail", "scr-ast-location-list"]
components: []
---

# PLT-11 - Organization, sites and site scoping

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: CMP 4/4 (multi-site); SME:MD, PN; open question: none):

> **Organization, then sites**; permissions, settings, calendars and time zones scoped by site; cross-site views for permitted roles

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix: calendars and working patterns drive scheduling compliance later; a calendar exception already used must be superseded, not overwritten [V spec scr-plt-site-detail; SME].
- Priya Nair: site scope is enforced in the authorization layer, not just hidden in the UI [SME].

## Acceptance

### PLT-11-AC1: Site list respects scope

- **Given** a user with a role at site 1 only, in an organization with three sites
- **When** the site list opens
- **Then** only site 1 is shown; with an empty scope the list says no sites are assigned (empty state, not an error)

### PLT-11-AC2: Add site

- **Given** an administrator
- **When** a site is saved with a name, address and time zone
- **Then** the site exists, its root location node exists, and an audit event is written; saving without a time zone is refused with a field error; a duplicate name within the organization is refused while the same name in another organization is allowed

### PLT-11-AC3: No cross-site access (negative)

- **Given** a user with a role at site 1
- **When** they request an asset, location or settings of site 2 by id via the API
- **Then** the response is 404 and a permission-denied event is audited

### PLT-11-AC4: Cross-site view only for permitted roles

- **Given** a user whose permission spans sites 1 and 2
- **When** they open the site switcher and a cross-site view
- **Then** both sites are offered; a single-site user sees no cross-site option

### PLT-11-AC5: Closed site (edge)

- **Given** a site is closed
- **When** a user tries to place a new asset under it
- **Then** the placement is refused; existing records stay readable; there is no delete action for sites

### PLT-11-AC6: Site from another organization

- **Given** an id of a site of organization B
- **When** A's admin opens it
- **Then** 404

## Out of scope here

Per-site calendars beyond what PLT-39 provides; site-level pack overrides are covered by PLT-12.

## Open questions

- Maximum depth and count of sites per organization is not specified.

## Test notes

api: scope and 404 tests. e2e: site switcher and add site. backend: scope policy unit tests.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence LocationTreeTests.PLT11_GivenSiteScopedPlanner_WhenBrowsingSearchingAndWriting_ThenOnlyOwnSiteSubtree; SitesTests.PLT11_AC1_GivenSiteScopedUser_WhenListing_ThenOnlyScopeSitesAndEmptyScopeIsEmpty; sites.spec.ts: 'shows the no-site-scope state to a user who cannot add (PLT-11 AC1)'
- AC2: evidence SitesTests.PLT11_AC2_GivenAdministrator_WhenAddingSites_ThenRootNodeAuditAndValidation
- AC3: evidence LocationTreeTests.PLT11_GivenSiteScopedPlanner_WhenBrowsingSearchingAndWriting_ThenOnlyOwnSiteSubtree; SitesTests.PLT11_AC3_AC6_GivenOutOfScopeOrOtherOrganizationSite_WhenRequested_Then404AndDenialAudited
- AC4: evidence R6dClosureTests.PLT11_AC4_GivenSingleSiteUser_WhenFilteringToAnotherSite_ThenNothingAndOnlyOwnSiteOffered
- AC5: evidence AssetRecordTests.PLT11_AC5_GivenClosedLocationOrRetiredClass_WhenCreating_ThenRefusedAtTheField
- AC6: evidence SitesTests.PLT11_AC3_AC6_GivenOutOfScopeOrOtherOrganizationSite_WhenRequested_Then404AndDenialAudited
