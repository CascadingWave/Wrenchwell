using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 15 R4 (REC-48, PD19, RS-1; spec Pack D R4 4.2): the pure decision rules of the written e-signature policy. Only the exact revision in
/// force counts: an earlier revision (and a later, upcoming one acknowledged early) never satisfies it. No policy in force means no gate.
/// </summary>
public static class PolicyAckRules
{
    public const string Required = "policy_ack_required";
    public const string StateCurrent = "current";
    public const string StateMissing = "missing";
    public const string StateNoPolicy = "no_policy";

    /// <summary>The signature level the gate applies to (Part 11 style).</summary>
    public const string Part11 = "part11";

    /// <summary>The gate of one policy document: null = pass, <see cref="Required"/> = refuse.</summary>
    public static string? Decide(bool packOn, string level, bool block, int? revisionInForce, IReadOnlyCollection<int> acknowledgedRevisions)
    {
        ArgumentNullException.ThrowIfNull(acknowledgedRevisions);
        if (!packOn || level != Part11 || !block || revisionInForce is not { } inForce) return null;
        return acknowledgedRevisions.Contains(inForce) ? null : Required;
    }

    /// <summary>The state of one person for one policy document (the signers report): current, missing or no_policy.</summary>
    public static string State(int? revisionInForce, IReadOnlyCollection<int> acknowledgedRevisions)
    {
        ArgumentNullException.ThrowIfNull(acknowledgedRevisions);
        if (revisionInForce is not { } inForce) return StateNoPolicy;
        return acknowledgedRevisions.Contains(inForce) ? StateCurrent : StateMissing;
    }

    /// <summary>
    /// The revision in force on <paramref name="day"/> (the DocumentCurrent rule of Assets, repeated here so the pack's readers share one copy):
    /// the newest approved or superseded revision whose effective date is null or on or before the day; a document none of whose revisions
    /// carries an effective date keeps its stored current revision.
    /// </summary>
    public static int? RevisionInForce(IEnumerable<(int RevisionNo, string State, DateOnly? EffectiveDate)> revisions, DateOnly day, int? stored)
    {
        var list = revisions.ToList();
        if (!list.Any(r => r.EffectiveDate is not null)) return stored;
        return list.Where(r => Approved(r.State) && (r.EffectiveDate is null || r.EffectiveDate <= day)).Select(r => (int?)r.RevisionNo).Max();
    }

    /// <summary>The approved revisions not yet effective on <paramref name="day"/> (listed "upcoming", never required).</summary>
    public static IReadOnlyList<int> Upcoming(IEnumerable<(int RevisionNo, string State, DateOnly? EffectiveDate)> revisions, DateOnly day, int? inForce) =>
        [.. revisions.Where(r => Approved(r.State) && r.EffectiveDate is { } e && e > day && (inForce is null || r.RevisionNo > inForce)).Select(r => r.RevisionNo).Order()];

    private static bool Approved(string state) => state is R5Values.RevisionApproved or R5Values.RevisionSuperseded;
}

/// <summary>
/// Run 15 R4 (REC-48, F1614): the policy documents of the organization: active controlled-document register rows whose "Controlled document type"
/// list value code is in the protected setting regulated_records.policy_ack_document_kinds (default esign_policy; never document_kind_code), on a
/// document that is not archived. Read inside the caller's tenant scope (RLS); a retired or archived policy stops being required.
/// </summary>
public static class PolicyDocumentsQuery
{
    public const string PackCode = "regulated_records";
    public const string KindsKey = "regulated_records.policy_ack_document_kinds";
    public const string BlockKey = "regulated_records.policy_ack_block";
    public const string DefaultKind = "esign_policy";

    public sealed record PolicyRevision(Guid Id, int RevisionNo, string State, DateOnly? EffectiveDate, Guid FileObjectId);

    public sealed record PolicyDocument(Guid DocumentId, string Title, string TypeCode, Guid? SiteId, int? CurrentRevisionNo, IReadOnlyList<PolicyRevision> Revisions)
    {
        public int? InForce(DateOnly day) => PolicyAckRules.RevisionInForce(Revisions.Select(r => (r.RevisionNo, r.State, r.EffectiveDate)), day, CurrentRevisionNo);

        public IReadOnlyList<int> Upcoming(DateOnly day) => PolicyAckRules.Upcoming(Revisions.Select(r => (r.RevisionNo, r.State, r.EffectiveDate)), day, InForce(day));
    }

    /// <summary>The policy document type codes in force at <paramref name="siteId"/> (null: the organization) on <paramref name="day"/>.</summary>
    public static async Task<IReadOnlyList<string>> KindsAsync(AppDbContext db, Guid? siteId, DateOnly day, CancellationToken ct)
    {
        var value = await PackSettingReads.ResolveAsync(db, PackCode, siteId, KindsKey, day, ct);
        var kinds = value.Value is JsonArray a ? a.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : null).OfType<string>().Where(s => s.Length > 0).ToList() : null;
        return kinds ?? [DefaultKind];
    }

    /// <summary>Whether a missing acknowledgment blocks a Part 11 style signing at the site (protected setting, default true).</summary>
    public static async Task<bool> BlockAsync(AppDbContext db, Guid? siteId, DateOnly day, CancellationToken ct)
    {
        var value = await PackSettingReads.ResolveAsync(db, PackCode, siteId, BlockKey, day, ct);
        return value.Value is not JsonValue v || !v.TryGetValue<bool>(out var b) || b;
    }

    /// <summary>
    /// The policy documents that apply at <paramref name="siteId"/> (a register row with no site applies everywhere; null = every policy),
    /// with their revisions. <paramref name="documentId"/> narrows to one document.
    /// </summary>
    public static async Task<List<PolicyDocument>> PoliciesAsync(AppDbContext db, Guid? siteId, DateOnly day, CancellationToken ct, Guid? documentId = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var kinds = (await KindsAsync(db, siteId, day, ct)).ToArray();
        if (kinds.Length == 0) return [];
        var rows = await (from c in db.Set<ControlledDocument>().AsNoTracking()
                          join d in db.Set<Document>().AsNoTracking() on c.DocumentId equals d.Id
                          join v in db.Set<ConfigListValue>().AsNoTracking() on c.DocumentTypeValueId equals v.Id
                          where c.Status == R5Values.RegisterActive && d.ArchivedAt == null && d.Status != "archived" && kinds.Contains(v.Code)
                                && (siteId == null || c.SiteId == null || c.SiteId == siteId) && (documentId == null || d.Id == documentId)
                          select new { d.Id, d.Title, v.Code, c.SiteId, d.CurrentRevisionNo }).ToListAsync(ct);
        if (rows.Count == 0) return [];
        var ids = rows.Select(r => r.Id).ToList();
        var revisions = (await db.Set<DocumentRevision>().AsNoTracking().Where(r => ids.Contains(r.DocumentId))
                .Select(r => new { r.DocumentId, r.Id, r.RevisionNo, r.State, r.EffectiveDate, r.FileObjectId }).ToListAsync(ct))
            .GroupBy(r => r.DocumentId).ToDictionary(g => g.Key, g => g.OrderBy(r => r.RevisionNo).Select(r => new PolicyRevision(r.Id, r.RevisionNo, r.State, r.EffectiveDate, r.FileObjectId)).ToList());
        return [.. rows.OrderBy(r => r.Title, StringComparer.Ordinal).ThenBy(r => r.Id)
            .Select(r => new PolicyDocument(r.Id, r.Title, r.Code, r.SiteId, r.CurrentRevisionNo, revisions.GetValueOrDefault(r.Id) ?? []))];
    }

    /// <summary>The revision numbers of each policy document <paramref name="userId"/> acknowledged.</summary>
    public static async Task<Dictionary<Guid, HashSet<int>>> AcknowledgedAsync(AppDbContext db, Guid userId, IReadOnlyCollection<Guid> documentIds, CancellationToken ct) =>
        (await db.Set<PolicyAcknowledgment>().AsNoTracking().Where(a => a.UserId == userId && documentIds.Contains(a.DocumentId))
            .Select(a => new { a.DocumentId, a.RevisionNo }).ToListAsync(ct))
        .GroupBy(a => a.DocumentId).ToDictionary(g => g.Key, g => g.Select(a => a.RevisionNo).ToHashSet());
}
