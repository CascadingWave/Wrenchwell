# Wrenchwell architecture - reading order (version 3, Run 19)

**Verified against:** main `6507b61f` (code, 2026-12-10). Every v3 file opens with its own "Verified against" line; every number in it comes from a command recorded in [run19-verification.md](run19-verification.md). Documentation only: no product code, migration, test or dependency changed in Run 19.

## For Scott: read in this order (about one hour)

| # | File | Why read it | Time |
|---|---|---|---|
| 1 | [Wrenchwell_Product_Architecture_v3.html](Wrenchwell_Product_Architecture_v3.html) chapters 1, 7 and 13 | What the product is, the security and tenant model as built, and the rulings asked of you (RS19-n) | 20 min |
| 2 | [run19-drift-record.md](run19-drift-record.md) sections 2 and 3 | The product findings recorded, not fixed (RF19-n), and the full text of each ruling | 15 min |
| 3 | [Wrenchwell_Architecture_Diagram_v3.html](Wrenchwell_Architecture_Diagram_v3.html) | Five pictures: system, deployment (compose, Azure, AWS), tenancy and records, packs, mobile sync | 5 min |
| 4 | [Wrenchwell_Technical_Architecture_v3.html](Wrenchwell_Technical_Architecture_v3.html) chapters 2, 18 and 20 | Tiers, packaging and the two cloud kits (dry run only, live proof owed), scaling | 10 min |
| 5 | [Wrenchwell_Effort_Estimate_v3.html](Wrenchwell_Effort_Estimate_v3.html) | Recorded hours per run against the Gate 1 estimate (no invented figures) | 5 min |
| 6 | [Wrenchwell_Product_Architecture_v3.html](Wrenchwell_Product_Architecture_v3.html) chapter 11 | Traceability: requirement counts from the register, Closed against Open | 5 min |

Reference (read when needed): [Wrenchwell_Logical_Data_Model_v3.md](Wrenchwell_Logical_Data_Model_v3.md) (entities in business language, 24 domains), [Wrenchwell_PDM_v3.html](Wrenchwell_PDM_v3.html) (every table, column, policy, grant and migration, generated from the live schema by [tools/pdm-v3](tools/pdm-v3/)), the rest of the [Technical Architecture v3](Wrenchwell_Technical_Architecture_v3.html), [run19-verification.md](run19-verification.md) (commands behind every number).

## The version 3 set

| Artefact | v3 file | Replaces (kept as history) |
|---|---|---|
| Product Architecture | Wrenchwell_Product_Architecture_v3.html | _v1.html, _v2.html |
| Technical Architecture | Wrenchwell_Technical_Architecture_v3.html | _v1.html, _v2.html |
| Architecture Diagram | Wrenchwell_Architecture_Diagram_v3.html (source [tools/diagram-v3](tools/diagram-v3/)) | _v1.html, _v2.html |
| Logical Data Model | Wrenchwell_Logical_Data_Model_v3.md | _v1.md, _v2.md |
| Physical Data Model | Wrenchwell_PDM_v3.html | _v1.html (never edited: `tools/pdm-gen` reads it) |
| Effort Estimate | Wrenchwell_Effort_Estimate_v3.html | _v1.html |
| Drift record | run19-drift-record.md | as-built-corrections.md (closed) |

## History (kept; each older file has a Run 19 pointer line at the top; the Run 17 and Run 18 addenda were written in Run 19)

- Per-run addenda: [Run 2](Wrenchwell_Run2_Architecture_Addendum_v1.md), [3](Wrenchwell_Run3_Architecture_Addendum_v1.md), [4](Wrenchwell_Run4_Architecture_Addendum_v1.md), [5](Wrenchwell_Run5_Architecture_Addendum_v1.md), [6](Wrenchwell_Run6_Architecture_Addendum_v1.md), [7](Wrenchwell_Run7_Architecture_Addendum_v1.md), [8](Wrenchwell_Run8_Architecture_Addendum_v1.md), [9](Wrenchwell_Run9_Architecture_Addendum_v1.md), [12](Wrenchwell_Run12_Architecture_Addendum_v1.md), [13](Wrenchwell_Run13_Architecture_Addendum_v1.md), [13b](Wrenchwell_Run13b_Architecture_Addendum_v1.md), [14](Wrenchwell_Run14_Architecture_Addendum_v1.md), [15](Wrenchwell_Run15_Architecture_Addendum_v1.md), [16](Wrenchwell_Run16_Architecture_Addendum_v1.md), and written in Run 19: [17](Wrenchwell_Run17_Architecture_Addendum_v1.md) (1.0 acceptance), [18](Wrenchwell_Run18_Architecture_Addendum_v1.md) (cloud install kit). Runs 10 and 11 have no addendum and are outside the Run 19 scope. Their content is folded into the v3 set; read them only for the reasoning of a past decision.
- Gate 1 records: [arch_decisions_brief.md](arch_decisions_brief.md), [as-built-corrections.md](as-built-corrections.md) (closed), [SME_Consults](SME_Consults/) (Run 1 advice, re-read in Run 19).

## Owed, not decided in Run 19

The root LICENSE licensor name (CascadingWave; not invented), the pack/FIFO scope ruling, live proof of the Azure and AWS kits (managed PostgreSQL 18.6: documentation read on 2026-12-08, not verified by deployment), the dependency bump behind RF19-1, human checks HC1 to HC12, and the Resolved-to-Closed requirement close-out.
