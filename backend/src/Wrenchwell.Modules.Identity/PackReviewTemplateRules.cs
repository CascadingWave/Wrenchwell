using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 12 R4 (SAF-36-AC4; spec 2, 4; QA17 assumption 14): two data-driven rules of pack review task templates, read from the switched-on pack
/// content (never a template, record type or qualification code in code).
/// 1. record_type: a template that names a record type reacts only to that type's records (pack_record_created is any pack record created).
/// 2. on_complete_qualification {qualification_type, user_field, asset_field, scope_kind}: completing the task writes the training record of
///    the person the subject record names (user_field), of the type the pack's requirement names, scoped to the class of the asset the record
///    names (asset_field), issued and evaluated on the completion's site-local date, the completer as the assessor; in the completion's unit.
/// </summary>
public sealed class PackReviewTemplateRules(AppDbContext db, QualificationService qualifications) : IReviewEventSubjects, IReviewTaskCompletedHook
{
    private const string Key = "review_task_templates";
    private const int Unprocessable = 422;

    /// <summary>422: completing a review whose training record is class scoped when the subject record names no (existing) asset (fixitems_r4 3).</summary>
    public const string TrainingScopeMissing = "training_scope_missing";

    public async Task<IReadOnlyList<ReviewEventSubject>?> SubjectsAsync(ReviewEventTemplate template, ReviewEventRow row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(row);
        var item = await PackItems.ByCodeAsync(db, Key, template.Code, ct);
        if ((string?)item?["record_type"] is not { } recordType) return null; // not this rule's template
        var payload = row.Payload is null ? null : JsonNode.Parse(row.Payload) as JsonObject;
        return (string?)payload?["record_type"] == recordType ? null : [];
    }

    public async Task CompletedAsync(CompletedReviewTask task, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.SubjectId is not { } recordId) return;
        var item = await PackItems.ByCodeAsync(db, Key, task.TemplateCode, ct);
        if (item?["on_complete_qualification"] is not JsonObject rule) return;
        var record = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == recordId, ct);
        if (record is null || JsonNode.Parse(record.Fields) is not JsonObject fields) return;
        if (!Guid.TryParse((string?)fields[(string?)rule["user_field"] ?? string.Empty], out var person)) return;
        Guid? scopeRef = null;
        var scopeKind = (string?)rule["scope_kind"];
        if (scopeKind is not null && Guid.TryParse((string?)fields[(string?)rule["asset_field"] ?? string.Empty], out var assetId))
            scopeRef = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => (Guid?)a.AssetClassId).SingleOrDefaultAsync(ct);
        // Run 12 R6 cluster H (fixitems_r4b cluster-F 2): the qualification type is resolved first; with no type nothing is written, so the
        // scope check below never refuses a completion that would write no training record
        var typeName = (await PackItems.OfKeyAsync(db, "qualification_requirements", ct)).Select(x => x.Item["qualification_type"] as JsonObject)
            .FirstOrDefault(t => (string?)t?["code"] == (string?)rule["qualification_type"])?["name"]?.GetValue<string>()?.Trim().ToLowerInvariant();
        if (typeName is null) return;
        var typeId = await db.Set<QualificationType>().AsNoTracking().Where(t => t.NameNormalized == typeName).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        if (typeId is null) return;
        // review fix cluster E (fixitems_r4 3): a class-scoped training record is never written unscoped; with no asset on the record (or an
        // asset that is not there) the completion is refused and rolls back with the task (it stays open) - checked just before the write
        if (scopeKind is not null && scopeRef is null)
        {
            throw new CodedException(Unprocessable, TrainingScopeMissing,
                "The record names no asset of the class this training is for. Add the asset to the record, then complete the review.");
        }
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == task.SiteId).Select(s => s.TimeZone).SingleAsync(ct);
        var on = SiteDateMath.ToSiteLocalDate(task.CompletedAt, zone);
        await qualifications.AddAsync(person, new SaveQualification(typeId, null, null, on, null, true, null, scopeRef is null ? null : scopeKind, scopeRef,
            AssessorUserId: task.CompletedBy) { EvaluatedOn = on }, ct);
    }
}
