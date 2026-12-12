# Wrenchwell: Business Requirements (Draft v0.1) - Module I: AI Features

**Date:** 2026-10-30. **Decisions in force:** P6 (AI defined after the core requirements, shipped after the core), DS4 (define now, ship after), DH1 to DH10 (installed or hosted, multi-tenant, no calls to third parties the licensee has not configured). **Companion to** Modules A to H.
**Method:** Claude played the personas (`Personas\`) and, after the first pass, the **new persona Imani Broussard** (applied AI and data governance; created after this module as planned; file `Personas\Wrenchwell_SME_Persona_Imani_Broussard.md`). **AI lenses; all positions are [SME] opinion.**
**Evidence limits:** competitor AI features are **vendor claims, depth and accuracy unverified [U]** (`cmms-competitor-landscape.md`). No research on how well AI works in maintenance software was collected, and no AI governance law or framework was collected. Both are follow-ups, not citations from memory.

## Part 1. Session 09 notes

**What competitors state [V, depth unverified]:** UpKeep (Nova): drafts work orders from notes or voice, creates work orders from sensor data, suggests PM schedules, surfaces patterns. Fiix (Foresight, Asset Risk Predictor): work order and asset insights, a parts demand forecaster, failure prediction from sensors plus work order history with automatic work orders, prescriptive suggestions from work order history and uploaded manuals, a technician copilot; a conversational assistant is an add-on [T]. MaintainX: AI procedure generation, anomaly detection on work order inputs, smart time estimates, a technician assistant, a natural-language report builder (Enterprise). Limble: an AI PM builder, anomaly detection, scheduling suggestions, smart time estimates, AI duplicate-request prevention, and MCP access that lets outside AI tools connect.

**Positions:**
| Persona | Wants | Warns |
|---|---|---|
| Rosalie (field) | Voice or notes to a drafted work order; a drafted closeout she can correct in seconds; answers from the asset's manuals on the phone | Anything that adds taps; AI that needs signal in a dead zone |
| Anil (reliability) | Suggested failure mode and cause at closeout, with the top three choices shown and a person choosing | Silent auto-coding; a confident wrong code poisons reliability data |
| Marcus (planning) | Scheduling and backlog suggestions; time estimates from history | Auto-assignment (D5 defers it) |
| Gwendolyn (storeroom) | Demand forecast and reorder suggestions | A forecast treated as truth; she reviews before any order |
| Walter (safety, records) | AI help with search and drafting | AI must **never** sign, certify, approve, close or edit a regulated record; no AI-written lockout or energy-control procedure; AI involvement shown in the record |
| Colette (HVAC) | Help finding the right appliance or record | Leak rates, clocks and due dates are **arithmetic in code**, never a model |
| Terrence (fleet) | Classify driver-written defect text | A defect classed as minor that was not |
| Priya (platform) | AI that is optional, off by default, with a customer-configured endpoint or a private model; usage limits; logs | Data leaving the plant network; prompt injection through documents and notes; cost |
| Raymond (operations) | Plain-language summaries of the monthly numbers | A number he cannot trace to its records |
| **Imani (AI governance), after creation** | Evaluation before each feature ships; an accept and error rate per feature; a kill switch; provenance on every AI output | "Looks right" is not evidence; any feature without a test set does not ship |

## Part 2. Requirements (AIF)

**Phase tags:** AI-W1 first AI release after the core; AI-W2 second; AI-W3 later. Nothing here is in the first web release (P6).

### I1. Governance and safety rules (apply to every AI feature)
| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| AIF-01 | AI is **optional and off by default**; switches per tenant and per feature | Must | SME:PN, WF, Imani; DEC P6 | none |
| AIF-02 | The licensee **configures the model**: a hosted model with its own key, or a private or local model; the product sends nothing to any model that the licensee has not configured (consistent with PLT-04) | Must | SME:PN; PLT-04; DEC DH1 | DI1 |
| AIF-03 | **Human in the loop:** AI proposes; a person accepts, edits or rejects. AI never creates, assigns, schedules, closes, signs, certifies, approves or edits a record on its own in version one | Must | SME:WF, Imani; DEC DI2 | DI2 |
| AIF-04 | **Provenance:** every AI-suggested field or text is marked as AI-suggested, with model, version, prompt identifier, time, and the person who accepted or changed it; stored in the audit trail | Must | SME:WF, Imani; REG 21 CFR 11.10(e) (audit trail principle) | none |
| AIF-05 | **Deterministic logic stays code:** arithmetic, due dates, deadline clocks, leak rates, KPIs, retention and permissions are never computed by a model | Must | SME:CL, AR, WF | DI4 |
| AIF-06 | **Data boundaries:** only fields the tenant allows go to a model; personal data is excluded by default; any retrieval index is isolated per tenant; CascadingWave does not train on customer data | Must | SME:PN, Imani; PLT-09, PLT-10 | none |
| AIF-07 | **Untrusted content:** documents, notes and request text are treated as data, never as instructions; the assistant cannot take actions from their content; an allow-list limits what any AI action can read | Must | SME:PN, Imani | none |
| AIF-08 | **Safety content limits:** AI may draft general checklists for human approval; **AI does not write lockout/tagout energy-control procedures, permits or regulated inspection content** | Must | REG 1910.147 energy control procedures (paragraph to confirm in the LOTO mapping); SME:WF; DEC DI6 | DI6 |
| AIF-09 | **Evaluation before release:** each feature ships only with a test set built from SME and practitioner cases, with accept and error rates recorded and a documented kill switch | Must | SME:Imani; DEC DI5 | DI5 |
| AIF-10 | **Cost and limits:** per-tenant usage limits and metering (PLT-52); graceful behavior offline and when the model is unavailable | Must | SME:PN | none |

### I2. First AI release (AI-W1): assistive and low risk
| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| AIF-11 | **Import mapper:** suggest column mapping, normalize names and units, and flag likely duplicates during CSV import (supports the onboarding package, PLT-54) | Should (AI-W1) | SME:PN, AR; competitive review CR-06 | none |
| AIF-12 | **Closeout assistant:** draft the closing note from the work done and suggest failure mode and cause (top three, person chooses) | Should (AI-W1) | CMP 1/4 (UpKeep drafting); SME:RT, AR | none |
| AIF-13 | **Notes or voice to work order draft:** turn spoken or typed notes into a work order draft for a person to review | Should (AI-W1) | CMP 2/4 (UpKeep Nova, MaintainX); SME:RT | none |
| AIF-14 | **Document question and answer:** a technician asks a question and gets an answer with links to the passage in the asset's manuals and safety data sheets; no answer without a source | Should (AI-W1) | CMP 2/4 (Fiix, MaintainX assistants); SME:RT | none |
| AIF-15 | **Duplicate request suggestion** using similarity beyond the rule-based version (WRQ-15) | Could (AI-W1) | CMP 1/4 (Limble); SME:MD | none |

### I3. Later AI releases
| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| AIF-16 | **PM suggestions:** propose interval or task changes from PM findings and failure history, for a person to approve; never for regulated PMs with a hard maximum interval | Should (AI-W2) | CMP 3/4; SME:AR, MD, WF | none |
| AIF-17 | **Parts demand forecast** and reorder suggestions with the data behind them shown | Should (AI-W2) | CMP 1/4 (Fiix); SME:GH | none |
| AIF-18 | **Anomaly flags** on work order inputs and readings | Could (AI-W2) | CMP 2/4 (MaintainX, Limble) | none |
| AIF-19 | **Natural-language report builder** that produces a normal saved report whose formula is visible (RPT-26) | Could (AI-W2) | CMP 1/4 (MaintainX); SME:RG | none |
| AIF-20 | **Smart time estimates** from history, as suggestions | Could (AI-W2) | CMP 2/4 (MaintainX, Limble) | none |
| AIF-21 | **Scheduling and backlog suggestions** for a planner (no auto-assignment; D5) | Could (AI-W2) | CMP 1/4 (Limble); SME:MD | D5 |
| AIF-22 | **Procedure drafting** for general checklists, drafts only and subject to AIF-08 | Could (AI-W2) | CMP 1/4 (MaintainX); SME:RT, WF | none |
| AIF-23 | **Plain-language summaries** of the monthly executive numbers, each sentence traceable to its records | Could (AI-W2) | SME:RG | none |
| AIF-24 | **Compliance readiness check:** rules-first list of missing or expiring records against the licensee's configured requirements, with AI used only to explain it; **no compliance sign-off** | Could (AI-W3) | SME:WF, Imani | none |
| AIF-25 | **Failure prediction from sensors** combined with work order history | Could (AI-W3) | CMP 2/4 (Fiix, UpKeep); DEC DB5 | needs live sensors |
| AIF-26 | **Open access for outside AI tools** (a protocol endpoint such as the one Limble states), read-only and permissioned | Could (AI-W3) | CMP 1/4 (Limble MCP); SME:PN | none |

## Decisions (working defaults, not yet ruled)
| # | Decision | Recommended |
|---|---|---|
| DI1 | Model hosting | Optional, off by default; the licensee configures a hosted endpoint with its own key, or a private or local model; no CascadingWave-run model service in version one |
| DI2 | Autonomy | Human in the loop for everything in version one; AI never acts on regulated records |
| DI3 | Order | AI-W1 first: import mapper, closeout assistant, notes or voice to draft, document question and answer, duplicate suggestions |
| DI4 | Math | Deterministic logic is never delegated to a model |
| DI5 | Release gate | Each feature needs an SME-built test set and recorded accept and error rates; a practitioner review follows; a kill switch exists |
| DI6 | Safety content | AI may draft general checklists for approval; it never writes lockout/tagout procedures, permits or regulated inspection content |

## Counts
26 requirements (AIF-01 to 26). New SME created: Imani Broussard (applied AI and data governance).
