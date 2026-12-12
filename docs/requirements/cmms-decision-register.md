# Wrenchwell: Decision Register

**Purpose:** one place that logs every decision, its status and where its reasoning lives. Kept current by Claude after each module.
**Rule (Podium 2):** the Orchestrator is the only decider. SME personas are AI lenses that recommend; they never decide.
**Statuses:** **Approved** (the Orchestrator ruled). **Working default** (SME-recommended; used for drafting; not yet ruled; may be overridden). **Open** (no answer yet).
**Bulk approval:** the Orchestrator can say "approve all working defaults" (or list numbers) and Claude changes the status and date here.

**2026-10-30:** the Orchestrator said "Approve all on D decisions." Claude read this as approving every working default in this register (all of which have IDs starting with D). **If only the Module D decisions (DD1 to DD7) were meant, say so and the others return to Working default.**

## Product decisions

| ID | Decision | Status | Date |
|---|---|---|---|
| P1 | Name: Wrenchwell (working name; trademark and domain check owed) | Approved | 2026-10-30 |
| P2 | Licensed product (tier per project) | Approved | 2026-10-30 |
| P3 | WCAG N/A; English only; USD only | Approved | 2026-10-30 |
| P4 | Build fresh on the same stack at current versions; no ASIM reuse; mobile built fresh | Approved | 2026-10-30 |
| P5 | Target industries: all, via an industry-neutral core plus optional packs | Approved | 2026-10-30 |
| P6 | AI feature set defined last, after the core requirements | Approved | 2026-10-30 |
| P7 | GitHub org `CascadingWave`, repo `Wrenchwell` (private) | Done | 2026-10-30 |
| P8 | **Delivery order: web app first, then mobile.** The web app must work on a phone browser for technicians in the meantime; the data model and sync design are offline-ready from day one so native mobile can follow without rework | Approved | 2026-10-30 |
| P9 | **iOS and Android are both in scope** for the native app. The Orchestrator owns the Apple Developer subscription. See DE8 | Approved | 2026-10-30 |
| P10 | **CascadingWave owns the Wrenchwell product and all of its materials, in full** (Orchestrator statement, 2026-10-30) | Approved | 2026-10-30 |
| P11 | **Human SME and customer conversations wait until there is something to show them (a demo). Until then the AI SME personas are used.** The beachhead choice (DS2) waits for that feedback; the personas' industry ranking stays a hypothesis | Approved | 2026-10-30 |

## Requirements decisions

| ID | Decision | Status | Date | Detail |
|---|---|---|---|---|
| D1 | Four closeout levels: routine, breakdown, safety-critical, regulated inspection | Approved | 2026-10-30 | `cmms-decisions-D1-D12-after-regulations.md` |
| D2 | Verification required for safety-critical work and anything taken out of service; optional elsewhere | Approved | 2026-10-30 | same |
| D3 | Link or QR reports need name and contact | Approved | 2026-10-30 | same |
| D4 | Missing required permit blocks start, never blocks closing finished work | Approved | 2026-10-30 | same |
| D5 | No auto-assignment in version one | Approved | 2026-10-30 | same |
| D6 | Qualification record on each person; warning at assignment, no block | Approved | 2026-10-30 | same |
| D7 | Common safety blocks in core; lockout/tagout content in an optional pack | Approved | 2026-10-30 | same |
| D8 | No SMS in version one | Approved | 2026-10-30 | same |
| D9 | Core plus packs: Safety, Food, Regulated records, Fleet, HVAC and refrigerant, Healthcare | Approved | 2026-10-30 | same |
| D10 | Retention per record type; legal hold; default after expiry is keep (D10a) | Approved | 2026-10-30 | same |
| D11 | Generic regulatory inspection tracker in core | Approved | 2026-10-30 | same |
| D12 | Two signature levels: simple, and Part 11 style | Approved | 2026-10-30 | same |
| D2a | Who certifies return to service: safety-critical assets need a different qualified person or an approver role; low-risk assets allow the technician who did the repair, with a recorded reason | Approved | 2026-10-30 | Below |
| D4a | Legally required permits are a hard stop with no override; internal permits warn and require a reason, with supervisor notice and later review | Approved | 2026-10-30 | Below |
| DB1 | Fixed or floating PM schedule per PM; fixed by default; regulated PMs always carry a hard maximum interval | Approved | 2026-10-30 | Module B |
| DB2 | PM work orders created 14 days ahead by default, set per PM | Approved | 2026-10-30 | Module B |
| DB3 | Overdue PMs stay visible; consolidation optional; never for regulated PMs | Approved | 2026-10-30 | Module B |
| DB4 | Phase 1 scheduling: board with drag-drop plus menu action, basic capacity warning | Approved | 2026-10-30 | Module B |
| DB5 | No live sensor triggers in Phase 1; imported readings and thresholds only | Approved | 2026-10-30 | Module B |
| DB6 | Outage planning in Phase 2 | Approved | 2026-10-30 | Module B |
| DC1 | Two linked trees: location (required) and equipment (parent optional) | Approved | 2026-10-30 | Module C |
| DC2 | Criticality: configurable scale, default A, B, C with written consequences; separate safety-critical flag | Approved | 2026-10-30 | Module C |
| DC3 | Permanent system ID plus editable tag; naming convention per class; duplicate warning | Approved | 2026-10-30 | Module C |
| DC4 | Class templates in Phase 1; ship an empty class library | Approved | 2026-10-30 | Module C |
| DC5 | Values only (cost, replacement value, install date); no accounting; depreciation later | Approved | 2026-10-30 | Module C |
| DC6 | Map view is a Could; store coordinates from day one | Approved | 2026-10-30 | Module C |
| DD1 | Negative stock blocked by default; permitted override with a reason, reported | Approved | 2026-10-30 | Module D |
| DD2 | Average cost by default; FIFO as a setting | Approved | 2026-10-30 | Module D |
| DD3 | Purchasing: requisition, approval, PO, receipt, light vendor invoices; three-way match and payment via ERP later | Approved | 2026-10-30 | Module D |
| DD4 | Cycle counts in Phase 1, on mobile | Approved | 2026-10-30 | Module D |
| DD5 | Tool crib is a Could; instrument calibration dates in the core | Approved | 2026-10-30 | Module D |
| DD6 | Part suitability flag by asset class; substitution needs an approved alternate or recorded approval | Approved | 2026-10-30 | Module D |
| DD7 | Direct purchase of non-stock parts allowed | Approved | 2026-10-30 | Module D |
| DE1 | Native technician app; web for office roles; web link or QR for requesters. **Sequenced by P8: web first** | Approved | 2026-10-30 | Module E |
| DE2 | Offline scope: assigned work for an admin-set horizon plus related data; storage limit shown | Approved | 2026-10-30 | Module E |
| DE3 | Conflicts by field ownership; real conflicts shown to the planner | Approved | 2026-10-30 | Module E |
| DE4 | Store device and server time; server time is of record for regulated records | Approved | 2026-10-30 | Module E |
| DE5 | Biometric or PIN, encrypted storage, remote wipe via device management, offline sign-in window set by admin | Approved | 2026-10-30 | Module E |
| DE6 | Workstation mode for shared devices (Should) | Approved | 2026-10-30 | Module E |
| DE7 | How iOS is built and distributed: **resolved by P9** (iOS and Android both in scope; Apple Developer subscription exists) | Approved | 2026-10-30 | Module E |
| DE8a | Apple Developer subscription: owned by the Orchestrator | Approved (fact stated by the Orchestrator) | 2026-10-30 | Module E |
| DE8b | Seller identity for the stores (individual or organization account) | **Deferred until the solution is built** | 2026-10-30 | Module E |
| DE8c | Distribution model: one CascadingWave app for all customers, or each licensee publishes its own build | **Deferred until the solution is built** | 2026-10-30 | Module E |
| DH1 | Delivery model: **installed and operated by the licensee by default; CascadingWave hosts on request (optional)**; both modes from one codebase | Approved (Orchestrator ruling) | 2026-10-30 | Module H |
| DH2 | **Multi-tenant platform**; isolation tests with a negative control | Approved (Orchestrator ruling) | 2026-10-30 | Module H |
| DH3 | Local accounts with MFA first; SSO (OIDC then SAML) as a Should in 1a | Approved | 2026-10-30 | Module H |
| DH4 | Baseline plus custom roles from the start; permission per action and per site | Approved | 2026-10-30 | Module H |
| DH5 | REST API, webhooks and CSV in 1a; ERP connectors and email-to-request later | Approved | 2026-10-30 | Module H |
| DH6 | No licence enforcement in version one; show licensee name and version | Approved | 2026-10-30 | Module H |
| DH7 | Email through the licensee's own mail server or provider; push provider chosen at architecture | Approved | 2026-10-30 | Module H |
| DH8 | No telemetry by default; opt-in diagnostics only | Approved | 2026-10-30 | Module H |
| DH9 | Licensee logo and name on documents; white-label as a Could | Approved | 2026-10-30 | Module H |
| DH10 | Design multi-tenant operations in from the start (operator console, tenant provisioning, per-tenant backup, support access with grant and log); operate the hosted service after the product is built | Approved | 2026-10-30 | Module H (H8) |
| DG1 | Phase 1a reporting: curated standard reports plus a basic report builder (fields, filters, grouping, charts, save, share, schedule); advanced and natural-language reporting later | Approved | 2026-10-30 | Module G |
| DG2 | Every KPI shows its formula and rules; targets are set by the customer; the product ships no "world-class" benchmark claims | Approved | 2026-10-30 | Module G |
| DG3 | Read-only reporting views and the API in 1a; BI connectors later | Approved | 2026-10-30 | Module G |
| DG4 | One-click audit packet (record, history, audit trail, certificates) for core records in 1a; pack records follow with the packs | Approved | 2026-10-30 | Module G |
| DG5 | Role-based default dashboards, editable; unlimited custom dashboards (no tiers) | Approved | 2026-10-30 | Module G |
| DG6 | Data-quality dashboard in 1a | Approved | 2026-10-30 | Module G |
| DG7 | Operational lists live; heavy analytics may be cached with an "as of" time shown | Approved | 2026-10-30 | Module G |
| DR1 | Web first without offline: the first release scans through the phone browser camera; offline arrives with the native app; decide at architecture whether an installable web app with limited offline is worth it | Approved | 2026-10-30 | Panel review 01 |
| DR2 | Operator and driver role: limited role, sign-in by QR scan plus PIN, no seat limits (PLT-53) | Approved | 2026-10-30 | Panel review 01 |
| DR3 | The leadership page shows safety-flagged work orders until the Safety pack's incident log exists | Approved | 2026-10-30 | Panel review 01 |
| DR4 | One owner per overlapping concept; apply the owner table when assigning phases at kickoff | Approved | 2026-10-30 | Panel review 01 |
| DS1 | Segment go-to-market and packs by industry; **one codebase**; industry editions so customers can be targeted in their own industry (Orchestrator: "agree, as long as we can target customers in their industry") | Approved | 2026-10-30 | Competitive review |
| DS2 | One primary and one secondary beachhead chosen after customer discovery; until then the first release stays industry-neutral with the horizontal compliance blocks | Approved | 2026-10-30 | Competitive review |
| DS3 | Add the competitive-gap requirements: comments and mentions (WOM-54), workflow automation (WOM-55), duplicate suggestions (WRQ-15), onboarding package (PLT-54) as Should; projects (WOM-56) and asset check-in/out (AST-30) as Could. **Added to the requirement files 2026-10-30** | Approved | 2026-10-30 | Competitive review |
| DS4 | Define the AI feature set (Module I) before the kickoff brief; ship it after the core | Approved | 2026-10-30 | Competitive review |
| DS5 | Lead with the commercial model: licensed, no seats, no tiers, installed or hosted; test buyer value in discovery | Approved | 2026-10-30 | Competitive review |
| DI1 | AI is optional and off by default; the licensee configures a hosted endpoint with its own key, or a private or local model; no CascadingWave-run model service in version one | **Working default** | 2026-10-30 | Module I |
| DI2 | Human in the loop for everything in version one; AI never acts on regulated records | **Working default** | 2026-10-30 | Module I |
| DI3 | First AI release (AI-W1): import mapper, closeout assistant, notes or voice to draft, document question and answer, duplicate suggestions | **Working default** | 2026-10-30 | Module I |
| DI4 | Deterministic logic (math, clocks, KPIs, retention, permissions) is never delegated to a model | **Working default** | 2026-10-30 | Module I |
| DI5 | Each AI feature needs an SME-built test set, recorded accept and error rates, a practitioner review and a kill switch before release | **Working default** | 2026-10-30 | Module I |
| DI6 | AI may draft general checklists for approval; it never writes lockout/tagout procedures, permits or regulated inspection content | **Working default** | 2026-10-30 | Module I |

## Detail for D2a and D4a (approved)

- **D2a, who may certify return to service:** a setting by asset criticality. For **safety-critical** assets, a different qualified person from whoever did the repair, or an approver role. For **low-risk** assets, the technician who did the repair may certify, with a recorded reason. Every certification records name, time and meaning.
- **D4a, hard stop or warning:** each permit template has a flag. **Legally required** permits (for example confined-space entry) are a **hard stop with no override**. **Internal or recommended** permits are **warn and require a reason**, with the supervisor notified and the override reviewed afterward. The product never overrides a legal permit.

## DE8: Apple account, publisher and distribution
The Orchestrator owns the Apple Developer subscription (DE8a, approved). Two questions are **deferred until the solution is built** and are not needed for the web app, which ships first: (DE8b) **seller identity**: an individual Apple account shows an individual as the seller, and my understanding (not verified) is that an organization account needs a registered legal entity, which CascadingWave does not yet have; (DE8c) **distribution model**: one app published by CascadingWave for all customers, or each licensee publishing its own build under its own Apple and Google accounts. Both must be answered before the first store submission.

## Next steps
Decisions from the packs module (DF) are appended here as working defaults when it is drafted. Order now: Phase 1a scope and kickoff brief, then onboarding and build; F packs follow.
