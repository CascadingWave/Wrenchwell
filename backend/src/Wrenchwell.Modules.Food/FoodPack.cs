using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Food;

/// <summary>
/// Run 15 R5 (Pack D Food F2, FDA-01 to FDA-11; spec Pack D R5): the names of the Food pack's content this module implements seams for. They are
/// the pack's data (food/food.pack.json); this module is the one place outside the content that names them (the core modules never do, W6).
/// </summary>
public static class FoodPack
{
    public const string Code = "food";

    public const string FlagContact = "food.food_contact_surface";
    public const string FlagArea = "food.food_area_no_contact";
    public const string FlagNotFood = "food.not_food_area";

    /// <summary>The three exclusive food-contact values (PD22; a fourth is a later content version only).</summary>
    public static readonly string[] ClassFlags = [FlagContact, FlagArea, FlagNotFood];

    /// <summary>The flags a broken-part record and the removed-parts accounting apply to (a food-contact surface or a food area).</summary>
    public static readonly string[] FoodFlags = [FlagContact, FlagArea];

    /// <summary>Run 15 R6 (FDA-21): the food-safety relevance work order field (a pack custom field, found by its pack item code).</summary>
    public const string RelevanceField = "food.safety_relevance";

    public const string FlagChangedNotice = "food_flag_changed_open_work";
    public const string BrokenPartNotice = "food_broken_part";

    public const string BrokenPartType = "food_broken_part";

    /// <summary>Run 15 R8 (FDA-54, FDA-55; F1611): the Food sanitation work order type (pack work_order_types; a value of the work order type list).</summary>
    public const string SanitationType = "food_sanitation";

    /// <summary>Run 15 R8 (FDA-52): the Food monitoring instrument class (pack asset_classes item code): its instrument_file packet is served here.</summary>
    public const string InstrumentClass = "food.monitoring_instrument";

    /// <summary>R7's record type: the corrective action draft is offered (confirm-only) and available only once it is installed (PD28; F1699: the RC4 name).</summary>
    public const string CorrectiveActionType = "fda_corrective_action";

    /// <summary>Run 15 R7 (FDA-40, PD28): the correction record type (regulated; a person may reclassify it into a corrective action and back).</summary>
    public const string CorrectionType = "fda_correction";

    /// <summary>Run 15 R7 (FDA-36, PD27): the records review record; its signature completes the review task it names.</summary>
    public const string ReviewType = "fda_record_review";

    /// <summary>Run 15 R7 (FDA-39, FDA-40, FDA-41): the two action types a failure, an out-of-tolerance calibration or a finding OFFERS (confirm only).</summary>
    public static readonly string[] ActionTypes = [CorrectiveActionType, CorrectionType];

    /// <summary>Run 15 R7 (FDA-35): the person-only flag of equipment that supports a preventive control.</summary>
    public const string ControlFlag = "food.supports_preventive_control";

    public const string InstrumentNotice = "food_instrument_overdue_used";
    public const string FailureNotice = "food_control_equipment_failure";

    /// <summary>Run 15 R7 (R7-6): the fixed failure notice text (never that a control failed or that food is affected).</summary>
    public const string FailureText = "A failure was recorded on equipment that supports a control. Review it against your own plan.";

    /// <summary>Run 15 R7 (FDA-40): the closing module status of a reclassified open record (layout module_statuses).</summary>
    public const string ReclassifiedStatus = "reclassified";

    public const string CorrectiveActionOffer = "corrective_action_draft";

    /// <summary>The work order states an open order is in for the flag notice (spec O2): neither a draft nor finished, cancelled or declined.</summary>
    public static readonly string[] OpenStates = ["pending_approval", "approved", "planned", "scheduled", "in_progress", "on_hold"];

    /// <summary>The site of an asset (the site root above its location), read under RLS, or null.</summary>
    public static Task<Guid?> SiteOfAsync(AppDbContext db, Guid locationId, CancellationToken ct) =>
        (from c in db.Set<LocationClosure>().AsNoTracking()
         join s in db.Set<Site>().AsNoTracking() on c.AncestorId equals s.Id
         where c.DescendantId == locationId
         select (Guid?)s.Id).FirstOrDefaultAsync(ct);

    /// <summary>The live flag codes of the asset among <paramref name="codes"/>.</summary>
    public static Task<List<string>> LiveFlagsAsync(AppDbContext db, Guid assetId, IReadOnlyCollection<string> codes, CancellationToken ct) =>
        (from f in db.Set<AssetPackFlag>().AsNoTracking()
         join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
         where f.AssetId == assetId && f.ClearedAt == null && codes.Contains(d.Code)
         select d.Code).ToListAsync(ct);

    /// <summary>Whether the caller is an external account (a contractor login): the Food reads list nothing for one.</summary>
    public static Task<bool> IsExternalAsync(AppDbContext db, IActorContext actor, CancellationToken ct) =>
        actor.ActorKind == ActorKind.User ? db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct) : Task.FromResult(false);
}
