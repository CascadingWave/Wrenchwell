using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wrenchwell.Data.Entities
{
    /// <summary>
    /// app.comment_revision (M040, Run 3 R5b fork F76; Functional Spec Comments v1 sections 3.2 item 7, C2 and 7):
    /// append-only (no UPDATE grant, tg_reject_update). One row per edit of a comment: <see cref="PriorBody"/> is the text
    /// before the edit, <see cref="Version"/> the edit it belongs to (1 = the first edit; equals the comment's edit_count
    /// after the edit; unique per comment). A comment's body changes only when its revision is written in the same
    /// transaction (tg_comment_revision_kept, checked at commit, WW001). Follows its comment for retention; never deleted
    /// on its own (tg_comment_child_delete, WW002).
    /// </summary>
    public partial class CommentRevision : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid CommentId { get; set; }
        public int Version { get; set; }

        /// <summary>The text before the edit, 1 to 4000 characters.</summary>
        public string PriorBody { get; set; } = default!;

        public Guid EditedBy { get; set; }
        public DateTimeOffset EditedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.comment_mention (M040, F77; spec 3.2 item 7, sections 6, C2 and C6): one row per person a comment notifies
    /// through a mention. <see cref="Kind"/> user (the person named directly; <see cref="SourceRoleId"/> null) or role (the
    /// role named; <see cref="UserId"/> one of its members resolved at post time, the snapshot). One row per comment and
    /// person (ux_comment_mention_user). <see cref="AddedInEdit"/> 0 = at post; <see cref="RemovedAt"/> and
    /// <see cref="RemovedInEdit"/> (together) mark a mention taken out by an edit, the row stays.
    /// <see cref="NotifiedAt"/> never changes once set (WW001). Identity columns are immutable (WW003).
    /// </summary>
    public partial class CommentMention : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid CommentId { get; set; }

        /// <summary>user or role (<see cref="CommentThreadValues"/>).</summary>
        public string Kind { get; set; } = CommentThreadValues.MentionUser;

        /// <summary>The person notified (for a role mention: the member resolved at post time).</summary>
        public Guid UserId { get; set; }

        /// <summary>The role named, for a role mention.</summary>
        public Guid? SourceRoleId { get; set; }

        public DateTimeOffset ResolvedAt { get; set; }
        public int AddedInEdit { get; set; }
        public DateTimeOffset? RemovedAt { get; set; }
        public int? RemovedInEdit { get; set; }
        public DateTimeOffset? NotifiedAt { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
    }

    /// <summary>
    /// app.comment_attachment (M040, F81; WOM-57): a stored file (app.file_object, through the file service) attached to
    /// a comment, with an optional <see cref="Label"/> (1 to 200 characters). One link per comment and file. An anonymous
    /// contact's reply takes no attachment (D5; tg_comment_attachment_author, WW001). Not sealed with a closed order
    /// (comments are allowed after the seal). Follows its comment for retention; never deleted on its own (WW002).
    /// </summary>
    public partial class CommentAttachment : ITenantOwned, IVersioned, IAuditColumns
    {
        public Guid OrgId { get; set; }
        public Guid Id { get; set; }
        public Guid CommentId { get; set; }
        public Guid FileId { get; set; }
        public string? Label { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public int RowVersion { get; set; } = 1;
        public DateTimeOffset? ClientTime { get; set; }
        public string? DeviceId { get; set; }
    }

    /// <summary>The CHECK values of the M040 tables and the record type codes they are registered under.</summary>
    public static class CommentThreadValues
    {
        public const string MentionUser = "user";
        public const string MentionRole = "role";

        /// <summary>Retention record types (system-seed.json record_types), each following comment on comment_id.</summary>
        public const string RecordTypeRevision = "comment_revision";
        public const string RecordTypeMention = "comment_mention";
        public const string RecordTypeAttachment = "comment_attachment";

        /// <summary>The rule set holding comments.edit_window_minutes, digest_window_minutes, mention_rate_per_hour, body_max_chars.</summary>
        public const string RuleSet = "comments.thread";
    }
}

namespace Wrenchwell.Data
{
    using Wrenchwell.Data.Entities;

    /// <summary>
    /// Mapping of the M040 tables (hand-written, never in the generated files). Every property maps to the snake_case
    /// column of the same name; the key is (org_id, id); row_version is the concurrency token; created_at and updated_at
    /// take the database default.
    /// </summary>
    public static class HandWrittenModelComments
    {
        private static string Snake(string name) =>
            string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

        private static void Table<T>(ModelBuilder modelBuilder, string table, Action<EntityTypeBuilder<T>>? extra = null)
            where T : class, ITenantOwned, IVersioned, IAuditColumns
        {
            modelBuilder.Entity<T>(e =>
            {
                e.ToTable(table, "app");
                e.HasKey("OrgId", "Id");
                foreach (var p in typeof(T).GetProperties()) e.Property(p.Name).HasColumnName(Snake(p.Name));
                e.Property(x => x.CreatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()");
                e.Property(x => x.UpdatedAt).HasColumnType("timestamptz").HasDefaultValueSql("now()").ValueGeneratedOnAddOrUpdate();
                e.Property(x => x.RowVersion).IsConcurrencyToken();
                extra?.Invoke(e);
            });
        }

        private static void Fk<T, TP>(EntityTypeBuilder<T> e, params string[] columns)
            where T : class
            where TP : class, ITenantOwned =>
            e.HasOne<TP>().WithMany().HasForeignKey(["OrgId", .. columns]).HasPrincipalKey("OrgId", "Id").OnDelete(DeleteBehavior.NoAction);

        public static void Configure(ModelBuilder modelBuilder)
        {
            // the keys to app.comment are ON DELETE CASCADE in the database (a purge of the comment); EF never deletes them,
            // so they are mapped NoAction like every other key
            Table<CommentRevision>(modelBuilder, "comment_revision", e =>
            {
                e.HasIndex(x => new { x.OrgId, x.CommentId, x.Version }).IsUnique().HasDatabaseName("uq_comment_revision_version");
                Fk<CommentRevision, Comment>(e, nameof(CommentRevision.CommentId));
                Fk<CommentRevision, AppUser>(e, nameof(CommentRevision.EditedBy));
            });
            Table<CommentMention>(modelBuilder, "comment_mention", e =>
            {
                e.Property(x => x.ResolvedAt).HasDefaultValueSql("now()");
                e.HasIndex(x => new { x.OrgId, x.CommentId, x.UserId }).IsUnique().HasDatabaseName("ux_comment_mention_user");
                Fk<CommentMention, Comment>(e, nameof(CommentMention.CommentId));
                Fk<CommentMention, AppUser>(e, nameof(CommentMention.UserId));
                Fk<CommentMention, Role>(e, nameof(CommentMention.SourceRoleId));
            });
            Table<CommentAttachment>(modelBuilder, "comment_attachment", e =>
            {
                e.HasIndex(x => new { x.OrgId, x.CommentId, x.FileId }).IsUnique().HasDatabaseName("uq_comment_attachment_file");
                Fk<CommentAttachment, Comment>(e, nameof(CommentAttachment.CommentId));
                Fk<CommentAttachment, FileObject>(e, nameof(CommentAttachment.FileId));
            });
        }
    }
}
