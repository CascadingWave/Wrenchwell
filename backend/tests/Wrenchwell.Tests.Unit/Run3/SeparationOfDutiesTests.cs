// Run 3 R6a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R6A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   public sealed record DoerFacts(Guid? CompletedBy, Guid CreatedBy, IReadOnlyCollection<Guid> TimeEntryUsers, IReadOnlyCollection<Guid> StepResultUsers,
//       IReadOnlyCollection<Guid> Assignees, Guid? StartedBy);
//   public sealed record LiveDelegation(Guid DelegatorId, Guid DelegateId);
//   public sealed record SeparationVerdict(bool Allowed, string? Code, string? Reason, string? ExceptionKind);
//   public static class SeparationOfDuties
//   {
//       public const string Code = "wo_separation_of_duties";
//       public const string QualificationCode = "wo_verifier_qualification";
//       public const string CreatorMayVerify = "creator_may_verify";
//       // spec 6.2 (a): completer, time entry users, step result users, assignees, the assignee who started it (the creator is NOT in it)
//       public static IReadOnlySet<Guid> DoerSet(DoerFacts facts);
//       // F92: refuses (Code, Reason in words) a doer, the creator unless verifierMayBeCreator (then Allowed with ExceptionKind CreatorMayVerify),
//       // the delegate of a doer (a live delegation whose delegator is a doer) and a doer acting for someone else; then refuses
//       // (QualificationCode, Reason naming the missing qualification) a verifier lacking a required qualification. Reason never names
//       // other people.
//       public static SeparationVerdict Check(Guid verifier, DoerFacts facts, bool verifierMayBeCreator, IReadOnlyCollection<LiveDelegation> delegations,
//           IReadOnlyDictionary<Guid, string> requiredQualifications, IReadOnlyCollection<Guid> verifierQualifications);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R6a: separation of duties at verify as pure functions (Closeout spec 6.2; WOM-29, WOM-28 AC3/AC4; contract F92). The setting
/// closeout.verifier_may_be_creator is passed in. SeparationOfDutiesTests (integration) proves the HTTP side and the delegation lookup.
/// </summary>
public sealed class SeparationOfDutiesTests
{
    private static readonly Guid Completer = Guid.CreateVersion7();
    private static readonly Guid Creator = Guid.CreateVersion7();
    private static readonly Guid Helper = Guid.CreateVersion7();
    private static readonly Guid Stepper = Guid.CreateVersion7();
    private static readonly Guid CoAssignee = Guid.CreateVersion7();
    private static readonly Guid Starter = Guid.CreateVersion7();
    private static readonly Guid Independent = Guid.CreateVersion7();
    private static readonly Guid Delegate = Guid.CreateVersion7();
    private static readonly Guid Licence = Guid.CreateVersion7();

    private static readonly DoerFacts Facts = new(Completer, Creator, [Helper], [Stepper], [Completer, CoAssignee, Starter], Starter);

    private static readonly Dictionary<Guid, string> NoQualifications = [];

    private static SeparationVerdict Check(Guid who, bool creatorMay = false, LiveDelegation[]? delegations = null, Dictionary<Guid, string>? required = null, Guid[]? held = null) =>
        SeparationOfDuties.Check(who, Facts, creatorMay, delegations ?? [], required ?? NoQualifications, held ?? []);

    [Fact] // spec 6.2 (a): the doer set is the completer, time and step users, every assignee and the starter; the creator is not in it
    public void WOM29_GivenFacts_WhenDoerSetBuilt_ThenEveryDoerAndNotTheCreator()
    {
        var set = SeparationOfDuties.DoerSet(Facts);
        Assert.Equal(new HashSet<Guid> { Completer, Helper, Stepper, CoAssignee, Starter }, set.ToHashSet());
        Assert.DoesNotContain(Creator, set);
    }

    [Theory] // WOM-29 AC1/AC3: each doer is refused with the code and a reason in words
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void WOM29_GivenADoer_WhenChecked_ThenRefusedWithReason(int which)
    {
        var who = new[] { Completer, Helper, Stepper, CoAssignee, Starter }[which];
        var v = Check(who);
        Assert.False(v.Allowed);
        Assert.Equal(SeparationOfDuties.Code, v.Code);
        Assert.False(string.IsNullOrWhiteSpace(v.Reason));
    }

    [Fact] // the reason says why in words: time entry, completion
    public void WOM29_GivenTimeEntryAndCompleter_WhenChecked_ThenReasonNamesTheCause()
    {
        Assert.Contains("time", Check(Helper).Reason!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("complete", Check(Completer).Reason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // spec 6.2 (b) / F92: the creator is refused unless the setting is on; then allowed with the exception recorded
    public void WOM29_GivenCreator_WhenChecked_ThenRefusedUnlessExceptionThenRecorded()
    {
        var off = Check(Creator);
        Assert.False(off.Allowed);
        Assert.Equal(SeparationOfDuties.Code, off.Code);
        var on = Check(Creator, creatorMay: true);
        Assert.True(on.Allowed);
        Assert.Equal(SeparationOfDuties.CreatorMayVerify, on.ExceptionKind);
        Assert.Equal("creator_may_verify", SeparationOfDuties.CreatorMayVerify);
    }

    [Fact] // the exception covers the creator only: a creator who is also a doer is still refused
    public void WOM29_GivenCreatorWhoIsAlsoADoer_WhenExceptionOn_ThenStillRefused()
    {
        var facts = Facts with { TimeEntryUsers = [Helper, Creator] };
        var v = SeparationOfDuties.Check(Creator, facts, true, [], NoQualifications, []);
        Assert.False(v.Allowed);
        Assert.Equal(SeparationOfDuties.Code, v.Code);
    }

    [Fact] // WOM-29 AC2 / F92: the delegate of a doer is refused even holding verify in their own right; a delegation from an outsider changes nothing
    public void WOM29_GivenDelegations_WhenChecked_ThenDelegateOfDoerRefused()
    {
        var ofDoer = Check(Delegate, delegations: [new LiveDelegation(Helper, Delegate)]);
        Assert.False(ofDoer.Allowed);
        Assert.Equal(SeparationOfDuties.Code, ofDoer.Code);
        Assert.Contains("delegat", ofDoer.Reason!, StringComparison.OrdinalIgnoreCase);

        Assert.True(Check(Delegate, delegations: [new LiveDelegation(Independent, Delegate)]).Allowed);
        Assert.True(Check(Independent).Allowed);
    }

    [Fact] // WOM-28 AC3: delegation cannot make the completer the verifier (the completer acting for an outsider is still the completer)
    public void WOM28_AC3_GivenCompleterActingForOutsider_WhenChecked_ThenRefused()
    {
        var v = Check(Completer, delegations: [new LiveDelegation(Independent, Completer)]);
        Assert.False(v.Allowed);
    }

    [Fact] // WOM-28 AC4 / WOM-29 AC2 / spec 6.2 (d): a missing required qualification is refused with its name; holding it passes
    public void WOM29_GivenRequiredQualification_WhenVerifierLacksIt_ThenRefusedNamingIt()
    {
        var required = new Dictionary<Guid, string> { [Licence] = "Boiler operator licence" };
        var v = Check(Independent, required: required);
        Assert.False(v.Allowed);
        Assert.Equal(SeparationOfDuties.QualificationCode, v.Code);
        Assert.Contains("Boiler operator licence", v.Reason!, StringComparison.Ordinal);
        Assert.True(Check(Independent, required: required, held: [Licence]).Allowed);
    }

    [Fact] // WOM-29 AC5 (Priya): no refusal reason reveals another person (no ids)
    public void WOM29_AC5_GivenRefusals_WhenReasonRead_ThenNoOtherPersonRevealed()
    {
        foreach (var v in new[] { Check(Completer), Check(Helper), Check(Creator), Check(Delegate, delegations: [new LiveDelegation(Helper, Delegate)]) })
        {
            foreach (var id in new[] { Completer, Creator, Helper, Stepper, CoAssignee, Starter, Independent }) Assert.DoesNotContain(id.ToString(), v.Reason!, StringComparison.Ordinal);
        }
    }

    [Fact] // the independent verifier passes with no exception recorded
    public void WOM29_GivenIndependent_WhenChecked_ThenAllowedWithoutException()
    {
        var v = Check(Independent);
        Assert.True(v.Allowed);
        Assert.Null(v.Code);
        Assert.Null(v.ExceptionKind);
    }
}
