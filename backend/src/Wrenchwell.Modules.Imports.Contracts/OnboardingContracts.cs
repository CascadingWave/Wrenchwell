namespace Wrenchwell.Modules.Imports.Contracts;

// Run 6 round R4a (builder C4; PLT-54, Addendum D20 as revised by A10, C-11; digest R4.8): the onboarding sequence over the existing
// import wizard. ONE app.onboarding_progress row per organization; seven steps; people are invited, never imported; the header mapping
// happens in the browser only (A10, PARTIAL).

/// <summary>Audit actions of the onboarding sequence (A2 names win over the spec's reporting.onboarding.*).</summary>
public static class OnboardingEvents
{
    /// <summary>Start, skip and reopen of a step.</summary>
    public const string Updated = "imports.onboarding.updated";

    /// <summary>The sequence is complete (every step committed or skipped).</summary>
    public const string Done = "imports.onboarding.done";
}

/// <summary>The stable problem codes of the onboarding routes.</summary>
public static class OnboardingErrors
{
    public const string SequenceExists = "onboarding_sequence_exists";
    public const string KindNotSupported = "onboarding_kind_not_supported";
    public const string StepsOpen = "onboarding_steps_open";
    public const string StepNotSkippable = "onboarding_step_not_skippable";
    public const string StepState = "onboarding_step_state";
    public const string NotInProgress = "onboarding_not_in_progress";
}

/// <summary>The step kinds: the five import template kinds, the people step (a link to invitations) and the review step.</summary>
public static class OnboardingStepKinds
{
    public const string Locations = "locations";
    public const string AssetClasses = "asset_classes";
    public const string Assets = "assets";
    public const string People = "people";
    public const string Parts = "parts";
    public const string Vendors = "vendors";
    public const string Review = "review";
}

public sealed record OnboardingStartBody(IReadOnlyList<string>? Kinds);

public sealed record OnboardingSkipBody(string? Reason, int? RowVersion);

public sealed record OnboardingNeeds(string Permission);

/// <summary>
/// One step. Import steps carry their template kind and the latest committed batch; the people step only links to the invitation
/// screen (no template, no batch); the review step finishes the sequence. State: blocked | ready | committed | skipped (and done for
/// the review step once the sequence is done).
/// </summary>
public sealed record OnboardingStepView(
    string Id, string Kind, int Position, string State, Guid? BatchId, int? RowsTotal, int? RowsOk, int? RowsError, string? SkippedReason, OnboardingNeeds? Needs,
    IReadOnlyList<string> BlockedBy, string? Link, int RowVersion);

public sealed record OnboardingSequenceView(Guid Id, string State, int CurrentStep, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt, int RowVersion);

public sealed record OnboardingView(OnboardingSequenceView? Sequence, IReadOnlyList<OnboardingStepView> Steps, int? RowVersion, DateTimeOffset AsOf);
