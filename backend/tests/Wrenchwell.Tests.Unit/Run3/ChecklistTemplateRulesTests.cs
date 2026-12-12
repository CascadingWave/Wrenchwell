// Run 3 R4a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R4A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3):
//   public static class ChecklistVersionStates { const string Draft = "draft", Published = "published", Superseded = "superseded", Abandoned = "abandoned"; }
//   public static class ChecklistStepTypes { const string Check = "check", Number = "number", Text = "text", Photo = "photo", Signature = "signature",
//       PickList = "pick_list"; static IReadOnlyList<string> All { get; } }
//   public static class ChecklistBlockModes { const string Hard = "hard", WarnReason = "warn_reason"; }
//   public sealed record ChoiceDefinition(string Value, string Label, bool Fails);
//   public sealed record StepDefinition(int Sequence, string StepType, string Label, bool Required, bool BeforeStart, string? BlockMode, Guid? UnitValueId,
//       decimal? MinValue, decimal? MaxValue, int? MaxLength, int? MinCount, string? Meaning, IReadOnlyList<ChoiceDefinition>? Choices);
//   public sealed record SafetyItemDefinition(string Kind, string Text, Guid? DocumentRevisionId, Guid? PermitTemplateId);
//   public sealed record PublishProblem(int? Sequence, string? StepLabel, string Message);
//   public static class ChecklistTemplateRules
//   {
//       // TV3: everything that blocks publishing, one entry per problem, naming the step (empty = publishable)
//       public static IReadOnlyList<PublishProblem> PublishProblems(IReadOnlyList<StepDefinition> steps, IReadOnlyList<SafetyItemDefinition> safety);
//       // TV2: only a draft's content may change
//       public static bool Editable(string versionState);
//       // TV1: null when a new draft may be opened from this version; "draft_open" when the template already has an open draft;
//       //   "version_not_published" when the source is not the published version
//       public static string? DraftRefusal(string fromState, bool openDraftExists);
//       // TV3 / TV4: null when allowed; "version_not_draft" otherwise
//       public static string? PublishRefusal(string versionState);
//       public static string? AbandonRefusal(string versionState);
//       // TV3: the state a version takes when another version of the template is published (published -> superseded; others unchanged)
//       public static string StateWhenAnotherPublished(string versionState);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R4a: checklist template version rules as pure functions (Checklists spec 4.1, 4.2 TV1-TV5; contract F59). The database
/// freeze of a published version (WW001) and the one-open-draft index are proved by the Database Engineer's isolation tests;
/// the HTTP side by ChecklistTemplateTests. This file proves the decisions.
/// </summary>
public sealed class ChecklistTemplateRulesTests
{
    private static readonly Guid Bar = Guid.CreateVersion7();

    private static StepDefinition S(string type, string label, int seq = 1, bool required = true, bool beforeStart = false, string? blockMode = null, Guid? unit = null,
        decimal? min = null, decimal? max = null, int? maxLength = null, int? minCount = null, string? meaning = null, ChoiceDefinition[]? choices = null) =>
        new(seq, type, label, required, beforeStart, blockMode, unit, min, max, maxLength, minCount, meaning, choices);

    private static readonly ChoiceDefinition[] TwoChoices = [new("good", "Good", false), new("failed", "Failed", true)];

    [Fact] // TV3: a complete, valid version has no problems
    public void WOM13_TV3_GivenValidSteps_WhenChecked_ThenNoProblems()
    {
        var steps = new[]
        {
            S("check", "Isolation confirmed", 1, beforeStart: true, blockMode: "hard"), S("number", "Discharge pressure", 2, unit: Bar, min: 0m, max: 10m),
            S("text", "Notes", 3, required: false, maxLength: 200), S("photo", "Nameplate", 4, minCount: 1), S("signature", "Technician signature", 5, meaning: "Completed"),
            S("pick_list", "Seal condition", 6, choices: TwoChoices),
        };
        Assert.Empty(ChecklistTemplateRules.PublishProblems(steps, [new SafetyItemDefinition("loto", "Lock out the feed", Guid.CreateVersion7(), null)]));
    }

    [Fact] // TV3: at least one step
    public void WOM13_TV3_GivenNoSteps_WhenChecked_ThenOneProblem() =>
        Assert.Single(ChecklistTemplateRules.PublishProblems([], []));

    [Theory] // TV3 per guard: number without unit; pick list with fewer than two choices; signature without meaning; before-start without block mode; each names the step
    [InlineData("number-no-unit")]
    [InlineData("picklist-none")]
    [InlineData("picklist-one")]
    [InlineData("signature-no-meaning")]
    [InlineData("before-start-no-block")]
    public void WOM13_TV3_GivenInvalidStep_WhenChecked_ThenProblemNamesTheStep(string variant)
    {
        var bad = variant switch
        {
            "number-no-unit" => S("number", "Shaft runout", 2, min: 0m, max: 1m),
            "picklist-none" => S("pick_list", "Seal condition", 2, choices: []),
            "picklist-one" => S("pick_list", "Seal condition", 2, choices: [new("good", "Good", false)]),
            "signature-no-meaning" => S("signature", "Technician signature", 2),
            _ => S("check", "Isolation confirmed", 2, beforeStart: true),
        };
        var problems = ChecklistTemplateRules.PublishProblems([S("check", "Fine step", 1), bad], []);
        var p = Assert.Single(problems);
        Assert.Equal(2, p.Sequence);
        Assert.Equal(bad.Label, p.StepLabel);
        Assert.False(string.IsNullOrWhiteSpace(p.Message));
    }

    [Fact] // TV3: every problem is listed, not only the first (the editor shows "Fix 2 things before publishing")
    public void WOM13_TV3_GivenTwoInvalidSteps_WhenChecked_ThenBothListed()
    {
        var problems = ChecklistTemplateRules.PublishProblems([S("number", "No unit", 1), S("pick_list", "One choice", 2, choices: [new("a", "A", false)])], []);
        Assert.Equal([1, 2], problems.Select(p => p.Sequence ?? 0).Order().ToArray());
    }

    [Fact] // TV3: a lockout/tagout item pins a document revision (no "latest"); other safety kinds need none
    public void WOM13_TV3_GivenLotoWithoutRevision_WhenChecked_ThenProblem()
    {
        Assert.Single(ChecklistTemplateRules.PublishProblems([S("check", "Energy isolated")], [new SafetyItemDefinition("loto", "Lock out", null, null)]));
        Assert.Empty(ChecklistTemplateRules.PublishProblems([S("check", "Energy isolated")],
            [new SafetyItemDefinition("hazard", "Hot surfaces", null, null), new SafetyItemDefinition("ppe", "Gloves", null, null)]));
    }

    [Fact] // spec 4.1 tolerance: a range whose minimum exceeds its maximum cannot be published; equal bounds may be
    public void WOM13_TV3_GivenInvertedRange_WhenChecked_ThenProblem()
    {
        Assert.Single(ChecklistTemplateRules.PublishProblems([S("number", "Gap", unit: Bar, min: 5m, max: 1m)], []));
        Assert.Empty(ChecklistTemplateRules.PublishProblems([S("number", "Gap", unit: Bar, min: 2m, max: 2m)], []));
    }

    [Theory] // spec 4.1 counts and lengths: photo min_count below 1 and a text max_length below 1 are problems
    [InlineData("photo", 0)]
    [InlineData("photo", -1)]
    [InlineData("text", 0)]
    public void WOM13_TV3_GivenZeroOrNegativeCount_WhenChecked_ThenProblem(string type, int n)
    {
        var step = type == "photo" ? S("photo", "Photo", minCount: n) : S("text", "Text", maxLength: n);
        Assert.Single(ChecklistTemplateRules.PublishProblems([step], []));
    }

    [Theory] // TV2: only a draft changes
    [InlineData("draft", true)]
    [InlineData("published", false)]
    [InlineData("superseded", false)]
    [InlineData("abandoned", false)]
    public void WOM13_TV2_GivenState_WhenEditabilityAsked_ThenDraftOnly(string state, bool editable) =>
        Assert.Equal(editable, ChecklistTemplateRules.Editable(state));

    [Theory] // TV1: a new draft comes from the published version, one open draft per template
    [InlineData("published", false, null)]
    [InlineData("published", true, "draft_open")]
    [InlineData("superseded", false, "version_not_published")]
    [InlineData("draft", false, "version_not_published")]
    [InlineData("abandoned", false, "version_not_published")]
    public void WOM13_TV1_GivenSourceState_WhenDraftAsked_ThenRefusalOrNull(string from, bool openDraft, string? code) =>
        Assert.Equal(code, ChecklistTemplateRules.DraftRefusal(from, openDraft));

    [Theory] // TV3 / TV4: publish and abandon only from draft
    [InlineData("draft", null)]
    [InlineData("published", "version_not_draft")]
    [InlineData("superseded", "version_not_draft")]
    [InlineData("abandoned", "version_not_draft")]
    public void WOM13_TV3_TV4_GivenState_WhenPublishOrAbandonAsked_ThenDraftOnly(string state, string? code)
    {
        Assert.Equal(code, ChecklistTemplateRules.PublishRefusal(state));
        Assert.Equal(code, ChecklistTemplateRules.AbandonRefusal(state));
    }

    [Theory] // TV3: publishing a version supersedes the previous published one; other versions keep their state
    [InlineData("published", "superseded")]
    [InlineData("superseded", "superseded")]
    [InlineData("abandoned", "abandoned")]
    [InlineData("draft", "draft")]
    public void WOM13_TV3_GivenOtherVersion_WhenAnotherPublished_ThenOnlyThePublishedOneSuperseded(string state, string after) =>
        Assert.Equal(after, ChecklistTemplateRules.StateWhenAnotherPublished(state));

    [Fact] // spec 4.1 vocabulary: the six step types, exactly
    public void WOM13_GivenStepTypes_WhenListed_ThenSixTypes() =>
        Assert.Equal(new[] { "check", "number", "photo", "pick_list", "signature", "text" }, ChecklistStepTypes.All.Order(StringComparer.Ordinal).ToArray());
}
