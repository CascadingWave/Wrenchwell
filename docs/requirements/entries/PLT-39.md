---
id: PLT-39
title: "Time zones and business calendars per site"
module: PLT
priority: Should
phase: 1a-S
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A22"]
owner-overlap: "Owner. PLT-11 site structure."
screens: ["scr-plt-site-list", "scr-plt-site-add", "scr-plt-site-detail"]
components: []
---

# PLT-39 - Time zones and business calendars per site

## Requirement

Verbatim from the Module H table (priority column: Should (1a); source: CMP 1/4 (Fiix); open question: none):

> Time zones and business calendars per site

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil Raman: 'What time are you using?' stored once in UTC, displayed in the owning site's zone, and the zone is named [V spec fn-plt-time-zone-display; arch_decisions_brief A22].
- Walter Fontaine: server time is the record of truth; site zone is display only [V Consult_Walter_Fontaine s6].

## Acceptance

### PLT-39-AC1: Display in site zone

- **Given** an instant stored in UTC and a site in a zone offset from UTC
- **When** any screen shows it
- **Then** it is shown in the site's time zone with the zone named

### PLT-39-AC2: Daylight-saving boundary (edge)

- **Given** a time on the day the zone changes
- **When** it is displayed
- **Then** the displayed time is correct on both sides of the change

### PLT-39-AC3: Calendar exception superseded

- **Given** an exception already used to compute a date
- **When** an admin changes it
- **Then** the earlier entry is kept as superseded and a new entry is added

### PLT-39-AC4: Two sites, two zones

- **Given** a user with sites in two zones
- **When** they view an event of each
- **Then** each is shown in its own site's zone

### PLT-39-AC5: Working pattern validation (negative)

- **Given** a pattern with end before start
- **When** it is saved
- **Then** refused

## Out of scope here

Scheduling that uses the calendar (S3).

## Open questions

- Holiday calendar sources (manual only assumed).

## Test notes

backend: time conversion tests. e2e: site detail. api: calendar exception.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence SitesTests.PLT39_AC1_AC2_AC4_GivenTwoSitesInTwoZones_WhenConverting_ThenEachInItsOwnZoneAcrossDst; sites.spec.ts: 'two sites in two zones each show their own zone (PLT-39 AC1, AC2)'
- AC2: evidence SitesTests.PLT39_AC1_AC2_AC4_GivenTwoSitesInTwoZones_WhenConverting_ThenEachInItsOwnZoneAcrossDst; sites.spec.ts: 'two sites in two zones each show their own zone (PLT-39 AC1, AC2)'
- AC3: evidence SitesTests.PLT39_AC3_AC5_GivenCalendar_WhenExceptionChangedAndBadPattern_ThenSupersededAndRefused
- AC4: evidence SitesTests.PLT39_AC1_AC2_AC4_GivenTwoSitesInTwoZones_WhenConverting_ThenEachInItsOwnZoneAcrossDst
- AC5: evidence SitesTests.PLT39_AC3_AC5_GivenCalendar_WhenExceptionChangedAndBadPattern_ThenSupersededAndRefused; sites.spec.ts: 'refuses a working pattern whose end is before its start and sends nothing (PLT-39 AC5)'; sites.spec.ts: 'the working pattern needs an end after its start (PLT-39 AC5) and summarises grouped days'
