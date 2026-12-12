using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace Wrenchwell.Data.Entities
{
    // Run 12 R1d (M115, M116, M118; Addendum S6 to S9; forks F511, F515, F517 to F519): the columns of existing entities the procedure library,
    // the revision pins and the retraining tasks write. No regulatory number is a literal here.

    /// <summary>M115 (SAF-19, SAF-21): the minor edit mark and the retraining waiver of a revision (writable only while a draft, F518).</summary>
    public partial class DocumentRevision
    {
        public bool MinorEdit { get; set; }
        public string? RetrainingWaivedReason { get; set; }
        public Guid? RetrainingWaivedBy { get; set; }
        public DateTimeOffset? RetrainingWaivedAt { get; set; }
    }

    /// <summary>M115 (SAF-17): the link type (a manifest choice code, for example common or specific) and the location text, write-once.</summary>
    public partial class DocumentLink
    {
        public string? LinkType { get; set; }
        public string? LocationText { get; set; }
    }

    /// <summary>M118 (F519): the procedure document of a lockout/tagout item made at creation, pinned to a revision at acknowledgment.</summary>
    public partial class WorkOrderSafetyItem
    {
        public Guid? DocumentId { get; set; }
    }

    /// <summary>M116, M118 (F511, SAF-21): a per-person task, its due date and why it exists.</summary>
    public partial class ReviewTask
    {
        public Guid? AssigneeUserId { get; set; }
        public DateOnly? DueOn { get; set; }

        /// <summary>revision_approved, job_assignment_change, hazard_change or other (ck_review_task_trigger_kind).</summary>
        public string? TriggerKind { get; set; }

        public string? TriggerReason { get; set; }
    }

    /// <summary>Values of the R1d procedure library the services share.</summary>
    public static class Run12ProcedureValues
    {
        /// <summary>The origin of a lockout/tagout item made at creation for a procedure linked to the order's asset (M118).</summary>
        public const string OriginProcedureLink = "procedure_link";

        /// <summary>The review task template code of procedure retraining (one per organization, made at the first approval).</summary>
        public const string RetrainingTemplateCode = "safety.procedure_retraining";

        public const string TriggerRevisionApproved = "revision_approved";
        public const string TriggerJobAssignmentChange = "job_assignment_change";
        public const string TriggerHazardChange = "hazard_change";
        public const string TriggerOther = "other";

        public static readonly string[] ManualTriggers = [TriggerJobAssignmentChange, TriggerHazardChange, TriggerOther];

        /// <summary>The reminder_log item type of the supervisor notice of a newer approved revision (M118).</summary>
        public const string PinNoticeItemType = "procedure_pin";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>Mapping of the generated entity's Run 12 columns (DocumentRevision; the hand-written tables map every property by name).</summary>
    public static class HandWrittenModelRun12SafetyR1d
    {
        public static void Configure(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<DocumentRevision>(e =>
            {
                e.Property(x => x.MinorEdit).HasColumnName("minor_edit").HasColumnType("boolean");
                e.Property(x => x.RetrainingWaivedReason).HasColumnName("retraining_waived_reason").HasColumnType("text");
                e.Property(x => x.RetrainingWaivedBy).HasColumnName("retraining_waived_by").HasColumnType("uuid");
                e.Property(x => x.RetrainingWaivedAt).HasColumnName("retraining_waived_at").HasColumnType("timestamptz");
            });
        }
    }

    /// <summary>
    /// Run 12 R1d shared reads of the procedure library (S6 to S8; F517, F519): a procedure is a document with a document_kind_code naming a
    /// manifest document_kinds item; each revision has one header pack record, linked from the header by a pack_record_link of kind
    /// document_revision. Read only, inside the caller's tenant scope (RLS). Used by the document, work order, label and identity modules.
    /// </summary>
    public static class R12Procedures
    {
        /// <summary>A document kind of the loaded pack content (the latest content version naming it) and its pack.</summary>
        public sealed record KindInfo(string PackCode, JsonObject Item)
        {
            public string Code => (string?)Item["code"] ?? string.Empty;

            public bool Regulated => Item["regulated"] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : true;

            public bool ApprovalRequired => Item["approval_required"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

            public string? HeaderRecordType => (string?)Item["header_record_type"];

            public string? RevisionRecordType => (string?)Item["retention_record_type"];

            public string? SignatureMeaning => (string?)Item["signature_meaning"];

            public int? RetrainingDueDays => Item["retraining"]?["due_days"] is JsonValue v && v.TryGetValue<int>(out var d) ? d : null;

            public string? RetrainingTitle => (string?)Item["retraining"]?["task_title"];

            public int? ReviewIntervalMonths => Item["review_interval_months"] is JsonValue v && v.TryGetValue<int>(out var m) ? m : null;
        }

        /// <summary>One revision of a procedure with its header record (null for a revision made before the header existed).</summary>
        public sealed record RevisionRow(Guid Id, Guid DocumentId, int RevisionNo, string State, DateOnly? EffectiveDate, Guid? HeaderId, Guid? ApprovedBy, bool MinorEdit,
            string? RevisionNote, Guid CreatedBy);

        public static async Task<KindInfo?> KindAsync(AppDbContext db, string? code, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(code)) return null;
            var c = code.Trim();
            var rows = await db.Database.SqlQuery<string>($"""
                SELECT p.code || '|' || k::text AS "Value"
                FROM platform.pack_content_version v JOIN platform.pack p ON p.id = v.pack_id
                CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(v.content -> 'document_kinds') = 'array' THEN v.content -> 'document_kinds' ELSE '[]'::jsonb END) k
                WHERE k ->> 'code' = {c}
                ORDER BY v.effective_from DESC, v.created_at DESC LIMIT 1
                """).ToListAsync(ct);
            if (rows.Count == 0) return null;
            var bar = rows[0].IndexOf('|', StringComparison.Ordinal);
            return JsonNode.Parse(rows[0][(bar + 1)..]) is JsonObject o ? new KindInfo(rows[0][..bar], o) : null;
        }

        private const string HeaderRole = "header";

        /// <summary>The revisions of the documents, with the header of each (pack_record_link of kind document_revision, role header first), by document and number.</summary>
        public static async Task<List<RevisionRow>> RevisionsAsync(AppDbContext db, IReadOnlyCollection<Guid> documentIds, CancellationToken ct)
        {
            if (documentIds.Count == 0) return [];
            var ids = documentIds.Distinct().ToList();
            var kind = Run12SafetyValues.LinkDocumentRevision;
            var rows = await (from r in db.Set<DocumentRevision>().AsNoTracking()
                              where ids.Contains(r.DocumentId)
                              select new
                              {
                                  r.Id, r.DocumentId, r.RevisionNo, r.State, r.EffectiveDate, r.ApprovedBy, r.MinorEdit, r.RevisionNote, r.CreatedBy,
                                  // Run 12 RF D (found by the cluster D siblings): an inspection's stamped link has the same kind, so the header's own link
                                  // (role header) is taken first, then the oldest; never an arbitrary row (an unordered pick made identifiers flaky)
                                  Header = db.Set<PackRecordLink>().Where(l => l.LinkKind == kind && l.TargetId == r.Id && l.EndedAt == null)
                                      .OrderBy(l => l.Role == HeaderRole ? 0 : 1).ThenBy(l => l.CreatedAt).ThenBy(l => l.Id).Select(l => (Guid?)l.PackRecordId).FirstOrDefault(),
                              }).ToListAsync(ct);
            return [.. rows.OrderBy(r => r.DocumentId).ThenBy(r => r.RevisionNo)
                .Select(r => new RevisionRow(r.Id, r.DocumentId, r.RevisionNo, r.State, r.EffectiveDate, r.Header, r.ApprovedBy, r.MinorEdit, r.RevisionNote, r.CreatedBy))];
        }

        /// <summary>The identifier of each procedure: the identifier field of the header of its newest revision that has one.</summary>
        public static async Task<Dictionary<Guid, string>> IdentifiersAsync(AppDbContext db, IReadOnlyCollection<Guid> documentIds, CancellationToken ct)
        {
            var result = new Dictionary<Guid, string>();
            var revisions = await RevisionsAsync(db, documentIds, ct);
            var headers = revisions.Where(r => r.HeaderId != null).Select(r => r.HeaderId!.Value).Distinct().ToList();
            if (headers.Count == 0) return result;
            var fields = await db.Set<PackRecord>().AsNoTracking().Where(p => headers.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Fields, ct);
            foreach (var g in revisions.Where(r => r.HeaderId != null).GroupBy(r => r.DocumentId))
            {
                foreach (var r in g.OrderByDescending(x => x.RevisionNo))
                {
                    if (fields.TryGetValue(r.HeaderId!.Value, out var json) && JsonNode.Parse(json)?["identifier"] is JsonValue v && v.TryGetValue<string>(out var s)
                        && !string.IsNullOrWhiteSpace(s))
                    {
                        result[g.Key] = s.Trim();
                        break;
                    }
                }
            }

            return result;
        }

        /// <summary>The procedures (documents with a kind, not archived) linked to the assets by an open document link: (asset, document) pairs.</summary>
        public static async Task<List<(Guid AssetId, Guid DocumentId)>> OfAssetsAsync(AppDbContext db, IReadOnlyCollection<Guid> assetIds, CancellationToken ct)
        {
            if (assetIds.Count == 0) return [];
            var ids = assetIds.Distinct().ToList();
            var rows = await (from l in db.Set<DocumentLink>().AsNoTracking()
                              join d in db.Set<Document>().AsNoTracking() on l.DocumentId equals d.Id
                              where l.TargetKind == "asset" && ids.Contains(l.TargetId) && l.EndedAt == null && d.DocumentKindCode != null && d.Status != "archived"
                              orderby l.CreatedAt, l.Id
                              select new { l.TargetId, l.DocumentId }).ToListAsync(ct);
            return [.. rows.Select(r => (r.TargetId, r.DocumentId)).Distinct()];
        }

        /// <summary>The newest approved revision of each procedure (the revision in force), with its number and effective date.</summary>
        public static RevisionRow? InForce(IEnumerable<RevisionRow> revisions) =>
            // Gate 4 fix (CSE-5): approval supersedes every earlier revision, so only one revision was ever approved; a revision approved with a LATER
            // effective date now stays approved ABOVE the current one until DocumentEffectiveRevisionJob switches it (superseding those below), so the
            // revision in force is the LOWEST approved one (a pending revision is never in force, never pinned and never the newer banner early)
            revisions.Where(r => r.State == R5Values.RevisionApproved).OrderBy(r => r.RevisionNo).FirstOrDefault();
    }
}
