using System.Reflection;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R1c (QA, red first): the person-only guard of regulated actions (S27, F502, F522; SAF-23, SAF-18 AC8, SAF-24 AC2). F522 places ONE
/// class RegulatedActorGuard in Wrenchwell.SharedKernel (beside ProtectedAttributeGuard); the QA rule "skeletons in Contracts only" keeps it out of
/// the QA skeletons, so this class finds it by name (it compiles before the guard exists and is red until it does). Contract assumed (G1 to G4):
/// G1. public static class Wrenchwell.SharedKernel.RegulatedActorGuard with const string Code = "regulated_action_person_only", Message = "Only a
///     person can do this on a regulated safety record." and RefusedEvent = "records.regulatedaction.refused".
/// G2. public static bool IsAllowed(ActorKind kind, string? source): true only for ActorKind.User whose source is NOT one of import_batch, rule,
///     sync, ai or system (an import acts as the committing user with source import_batch, A-20, so the source decides as much as the kind).
/// G3. public static void Ensure(ActorKind kind, string? source): throws CodedException 403 Code Message when not allowed. Writing the one refusal
///     audit row (its own transaction) is the caller's audited wrapper, tested in the integration suite R1GuardTests.
/// G4. public static class Wrenchwell.SharedKernel.RegulatedSubjects with IReadOnlyCollection&lt;string&gt; All: the subject kinds of S27 and the
///     SAF-23 design (document_revision, pack_record, permit, lockout_record, incident, certification, retention_floor_acknowledgment).
/// </summary>
public sealed class RegulatedActorGuardTests
{
    private static Type Guard()
    {
        var t = typeof(ActorKind).Assembly.GetType("Wrenchwell.SharedKernel.RegulatedActorGuard");
        Assert.True(t is not null, "Wrenchwell.SharedKernel.RegulatedActorGuard exists (F522: one guard in SharedKernel)");
        return t!;
    }

    private static string Const(Type t, string name)
    {
        var f = t.GetField(name, BindingFlags.Public | BindingFlags.Static);
        Assert.True(f is not null && f.IsLiteral, $"{t.Name}.{name} is a public const");
        return (string)f!.GetRawConstantValue()!;
    }

    private static bool IsAllowed(ActorKind kind, string? source)
    {
        var m = Guard().GetMethod("IsAllowed", BindingFlags.Public | BindingFlags.Static, [typeof(ActorKind), typeof(string)]);
        Assert.True(m is not null, "RegulatedActorGuard.IsAllowed(ActorKind, string?) exists (G2)");
        return (bool)m!.Invoke(null, [kind, source])!;
    }

    private static Exception? Ensure(ActorKind kind, string? source)
    {
        var m = Guard().GetMethod("Ensure", BindingFlags.Public | BindingFlags.Static, [typeof(ActorKind), typeof(string)]);
        Assert.True(m is not null, "RegulatedActorGuard.Ensure(ActorKind, string?) exists (G3)");
        try
        {
            m!.Invoke(null, [kind, source]);
            return null;
        }
        catch (TargetInvocationException e)
        {
            return e.InnerException;
        }
    }

    public static TheoryData<ActorKind, string?> NonPersons() => new()
    {
        { ActorKind.Ai, "ai" },
        { ActorKind.Ai, "ui" },
        { ActorKind.Rule, "rule" },
        { ActorKind.ServiceAccount, "api" },
        { ActorKind.SystemJob, "job" },
        { ActorKind.SystemJob, "import_batch" },
        { ActorKind.SystemJob, "sync" },
        { ActorKind.Operator, "operator" },
        { ActorKind.Contact, "public" },
        // F522 / A-20: an import, a rule, a sync replay, an AI hook or a system path running under a person's id is still refused by its source
        { ActorKind.User, "import_batch" },
        { ActorKind.User, "rule" },
        { ActorKind.User, "sync" },
        { ActorKind.User, "ai" },
        { ActorKind.User, "system" },
    };

    [Fact] // G1 / F502: one refusal name, one message, one event
    public void F502_GivenGuard_WhenConstantsRead_ThenNamedRefusal()
    {
        var t = Guard();
        Assert.Equal("regulated_action_person_only", Const(t, "Code"));
        Assert.Equal("Only a person can do this on a regulated safety record.", Const(t, "Message"));
        Assert.Equal("records.regulatedaction.refused", Const(t, "RefusedEvent"));
    }

    [Theory] // SAF-23-AC1 / F522: a person acting through the web or the API is allowed
    [InlineData("ui")]
    [InlineData("api")]
    [InlineData(null)]
    public void SAF23_GivenPerson_WhenChecked_ThenAllowed(string? source)
    {
        Assert.True(IsAllowed(ActorKind.User, source), $"a person with source {source ?? "(none)"} is allowed");
        Assert.Null(Ensure(ActorKind.User, source));
    }

    [Theory] // SAF-23-AC1, AC2 / SAF-18-AC8 / F522: every non-person actor (AI service account, rule, import, sync, system, service account, operator, contact) is refused 403 regulated_action_person_only with the named text
    [MemberData(nameof(NonPersons))]
    public void SAF23_GivenNonPerson_WhenEnsured_Then403NamedRefusal(ActorKind kind, string? source)
    {
        Assert.False(IsAllowed(kind, source), $"{kind}/{source} is refused");
        var ex = Ensure(kind, source);
        Assert.True(ex is CodedException { Status: 403 } c && c.Code == "regulated_action_person_only" && c.Message == "Only a person can do this on a regulated safety record.",
            $"{kind}/{source}: expected 403 regulated_action_person_only, got {ex?.GetType().Name} {ex?.Message}");
    }

    [Fact] // safe direction (as ProtectedAttributeGuard): every ActorKind but User is refused whatever the source, so a kind added later is refused by default
    public void S27_GivenEveryActorKind_WhenSourceUi_ThenOnlyUserAllowed()
    {
        foreach (var kind in Enum.GetValues<ActorKind>())
            Assert.True(IsAllowed(kind, "ui") == (kind == ActorKind.User), $"{kind} with source ui");
    }

    [Fact] // G4 / S27: the registered subjects of the guard (one list; a structural test checks each registered service method calls the guard)
    public void S27_GivenRegulatedSubjects_WhenRead_ThenTheSevenSubjects()
    {
        var t = typeof(ActorKind).Assembly.GetType("Wrenchwell.SharedKernel.RegulatedSubjects");
        Assert.True(t is not null, "Wrenchwell.SharedKernel.RegulatedSubjects exists (G4)");
        var p = t!.GetProperty("All", BindingFlags.Public | BindingFlags.Static);
        var f = t.GetField("All", BindingFlags.Public | BindingFlags.Static);
        var value = p?.GetValue(null) ?? f?.GetValue(null);
        Assert.True(value is IEnumerable<string>, "RegulatedSubjects.All is a collection of strings");
        var all = ((IEnumerable<string>)value!).ToHashSet(StringComparer.Ordinal);
        foreach (var s in new[] { "document_revision", "pack_record", "permit", "lockout_record", "incident", "certification", "retention_floor_acknowledgment" })
            Assert.Contains(s, all);
    }
}
