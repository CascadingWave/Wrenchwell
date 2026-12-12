# Run 7 security findings: fixed and carried (state after fix round 3, 2026-11-12)

Sources: the Gate 4 Compliance/Security review (CSE-R7-G4-n), the two self-close code reviews (CR1-n, CR2-n), the fix round 3 Compliance/Security review (CSE-FR3-n), the Orchestrator's delta reviews (OR-n) and the carried CO-R7 items.
Each fixed item names the requirement entry that holds its red-first test. Nothing below that says "fixed" is still carried anywhere else.

## Fixed

| finding | what was wrong | fixed by |
|---|---|---|
| CSE-R7-G4-01 | Two users imports committed at once could pass the daily bound | f7ddc4a (organization lock; commit only since CR1-1) |
| CSE-R7-G4-02 | A report export file could hold more rows than its audit event | f7ddc4a (read limited to the count); FR-R7-2 (one snapshot) |
| CSE-R7-G4-03 | An active PM could be made regulated without a second approver | f7ddc4a |
| CSE-R7-G4-04 | Expired queued export files were kept | FR-R7-1 (content sweep, legal holds respected) |
| CSE-R7-G4-05 | A queued export ran for a deactivated requester | f7ddc4a |
| CSE-R7-G4-06 | GET export routes could queue an export from another site | FR-R7-7 (queue only through POST with an operation id) |
| CSE-R7-G4-07 | The asset export named a parent outside the caller's sites | f7ddc4a |
| CSE-R7-G4-08 | The users import accepted control characters and malformed addresses | f7ddc4a |
| CSE-R7-G4-09 | The anonymous upload was buffered before the token check | FR-R7-8 (413 above the platform bound before the token) |
| CSE-R7-G4-10 | Registration reasons claimed cleanup jobs; deletes not named in domain rule 3 | docs fix; FR-R7-3 (rule 3 names them) |
| CSE-R7-G4-12 | Two rules for own versus delegated grants | FR-R7-4 (EffectiveAccess.SitesFor everywhere) |
| CSE-R7-G4-14 | Form token hash change at deploy | release notes, upgrade note 2 |
| CR1-1, 2, 4, 5, 6, 8, 9, 10 | Self-close review round 1 | f82526b |
| CR2-1, 2, 3, 4, 5, 7 | Self-close review round 2 | eb5fe06 (CR2-1 superseded by FR-R7-7) |
| FND-R7-0 | Runtime 10.0.15 needed for CVE-2026-118747 | vulnerability-management.md; FR-R7-5 (startup and Background jobs page warning) |
| FND-R7-15 | The phone menu never opened | d66f072 |
| CSE-FR3-1 | The first snapshot design held the organization audit chain lock for the whole download | FR-R7-2 rework: the event commits before the first byte; the read adopts the count's exported snapshot |
| CSE-FR3-2 | An export event write at REPEATABLE READ could meet a serialization failure (412) | FR-R7-2 rework: the event is written in a short default transaction |
| CSE-FR3-3 | A failed or cancelled read could lose the export event | FR-R7-2 rework: the event is committed before the read |
| CSE-FR3-4 | The content sweep ignored the export's retention stamp and a hold on the file itself | FR-R7-1: stamp passed and no hold on the export or the file |
| CSE-FR3-6 | Bytes removed before the stamp committed | FR-R7-1: stamp and audit committed first, bytes removed in a second unit of work |
| CSE-FR3-8 | The clear could reach a file of another kind | FR-R7-1: attached_to_type guard |
| CSE-FR3-9 | Held rows could fill every batch | FR-R7-1: keyset paging past held rows (five pages per sweep) |
| CSE-FR3-5 | A delegated records.approve or checklists.approve could satisfy an all-sites check (hold release, purge approval, retention proposal approve, checklist publish) | ruling RS: all-sites checks use own grants only (EffectiveAccess.OwnSitesFor) |
| OR-1 (Orchestrator review of a783ab9, High) | The export snapshot holder connection leaked on every refusal path | 48f63a6: released when the request ends (tenant scope middleware) and when BeginSnapshotAsync fails |
| OR-2 | A slow export could outlast the snapshot holder after its event committed | 48f63a6: 10-minute holder, probe before the event commits, 503 export_snapshot_expired |
| OR-3 | The anonymous upload bound ignored an organization's own photo size; every unreadable body was 413 | 48f63a6: the link's own bound (cap 50 MB); 400 upload_malformed |
| OR-4 | Content removal retried the newest 200 forever; held rows starved the sweep (N+1) | 48f63a6: M083 content_removed_at, oldest first; holds filtered in SQL, one UPDATE per batch |
| OR-5 | A delegated all-sites grant gave an all-sites listing scope | 48f63a6: SitesFor ignores a delegation's all-sites flag; OwnSitesFor for all-sites checks |
| OR-A (Orchestrator review of 48f63a6) | Purchasing all-sites checks and notices counted delegated grants | PurchasingAccess.HasAllSitesAsync, PurchasingNotices.AllSiteHoldersAsync use OwnSitesFor |
| OR-B | A fractional or missing photo rule truncated to 0 or answered 500 before the body; the form could advertise above the ceiling | rounded up, platform default when missing, 50 MB everywhere |
| OR-C | One poison delete could roll back a removal batch; one removal pass per sweep | every failure but cancellation logged and skipped, one set-based stamp, up to 20 passes |
| OR-D | held_skipped counted held rows that were not yet due | one shared due predicate and legal-hold fragment |
| CSE-FR3-10 | Rule 3 wording (pattern rows, purge engine, unaudited idempotency row) | domain-rules.md rule 3 corrected |

## Carried (with the reason and the suggested fix)

| finding | severity | reason | suggested fix |
|---|---|---|---|
| CSE-R7-G4-11 | Info | The computed isolation suite passes a table with no other-organization row without testing it | Report those cases; add update/delete on dual-scope rows with a null org_id |
| CSE-R7-G4-13 | Info | Module export counts run without the server statement timeout (client bound 30 s) | Apply the reporting.query timeout to the count |
| CR1-3 | Low | A queued export is held whole in memory | Stream into the file store (IFileStore takes byte[] today) |
| CR1-7 | Low | Per-row parent scope probe in the asset export | A join on precomputed in-scope locations |
| CR2-6 | Low | Other public-address helpers (SAML, configuration, contact mail) accept a blank or relative value | One shared validated accessor |
| CR2-8 | Low | The timeout restore of a commit-false stream runs only when the rows are read | Restore in the caller's unit of work as well |
| CR2-9 | Low | First-steps counts over the audit table | AnyAsync instead of a count |
| CSE-20 (CO-R7-14) | Low | Unsubmitted public-intake photos are not purged | A trigger event and a guard choosing the record type |
| CSE-26b (CO-R7-15) | Low | No dedicated resolver role | A resolver role and removal of the owner SELECT policies |
| A14 (CO-R7-16) | Low | Out-of-range PM rule values are refused at read time, not at save | Refuse at save |
| FR-R7-2 residual | Low | The queued job and the scheduled delivery keep their own unit of work and limit their read to the count without the shared snapshot; one extra unpooled connection per interactive export | The snapshot holder for the queued job as well |
| OR-LOW | Low | The dead mayQueue parameter and GET queue branch remain (they always refuse); an over-queue report export counts twice | Remove in Release 1.1 |
| CSE-FR3-7 | Low | The tenant export manifest does not list the cleared report export files as withheld (their rows are exported, their bytes are gone) | Mark content_cleared files in the manifest |
| CSE-FR3-11, 12 | Info | Notes on the sweep log text and an unreachable queue branch in ReportBuilder.ExportAsync (scheduled delivery only) | None needed |
