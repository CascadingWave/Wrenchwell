namespace Wrenchwell.Data.Entities
{
    /// <summary>M122 (S36, SAF-29): the roster may acknowledge this slot after the record is locked by its final signature; never an edit.</summary>
    public partial class SignatureSlotRule
    {
        public bool AllowAfterLock { get; set; }
    }

    /// <summary>M122: completing a task of this template (a certified inspection) starts its successor.</summary>
    public partial class ReviewTaskTemplate
    {
        public bool RenewsOnComplete { get; set; }

        /// <summary>M123 (S22): the role template whose holders at the task's site do the review (exactly one of this and AssigneeRoleId).</summary>
        public string? AssigneeRoleTemplate { get; set; }
    }

    /// <summary>M122 (SAF-26): the use that created the task (event code and the record of the use); write-once from insert.</summary>
    public partial class ReviewTask
    {
        public string? TriggeredByEvent { get; set; }

        public Guid? TriggeredByRef { get; set; }

        /// <summary>M123 (S22): the template's role template copied at insert (write-once); exactly one of the three assignees is set.</summary>
        public string? AssigneeRoleTemplate { get; set; }
    }
}
