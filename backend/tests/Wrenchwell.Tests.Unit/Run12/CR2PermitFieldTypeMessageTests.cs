using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 Gate 4 self-close review round 2 (QA32, red first; head 832b2ab0): code_review_r2_832b2ab0.json finding 6 under the Developer
/// disposition CR2-6 (nit). Re-read on disk at the head: PermitRules.FieldTypes accepts text, number, date, choice, datetime and person
/// (PermitRules.cs:37), but the field-type error still reads "Choose text, number, date or choice." (:66). QA contract (each lives here once):
/// T6a. (red) A draft version whose field has the type "time" is refused 422 at fieldsSchema[0].type with a message naming all six kinds (text,
///      number, date, choice, datetime, person).
/// T6b. (red, sibling: boundary inputs) the same message for an empty type, a whitespace-only type and a missing type (null).
/// T6c. (guard, sibling) a datetime field and a person field are accepted (no type error; the version body is applied).
/// T6d. (guard, sibling) a choice field without choices keeps its own error (fieldsSchema[0].choices, "A choice field lists its choices.").
/// Cross-organization: n/a (pure rule; no data). Synthetic values only.
/// </summary>
public sealed class CR2PermitFieldTypeMessageTests
{
    private static readonly string[] Kinds = ["text", "number", "date", "choice", "datetime", "person"];

    private static SavePermitTemplateVersion Body(params PermitFieldDef[] fields) =>
        new(fields, [new PermitSlotDef(1, "Authorized", null, true)], 60, null, null, false, [], null);

    private static ValidationException Refused(params PermitFieldDef[] fields) =>
        Assert.Throws<ValidationException>(() => PermitRules.Apply(new PermitTemplateVersion(), Body(fields)));

    private static void NamesAllKinds(string? type)
    {
        var ex = Refused(new PermitFieldDef("start_time", "Start time", type, true));
        Assert.True(ex.Errors.TryGetValue("fieldsSchema[0].type", out var messages), $"type {type ?? "(null)"}: the error is on fieldsSchema[0].type: {string.Join("; ", ex.Errors.Keys)}");
        var text = string.Join(" ", messages!);
        foreach (var kind in Kinds) Assert.True(text.Contains(kind, StringComparison.Ordinal), $"type {type ?? "(null)"}: the message names {kind} (CR2-6): {text}");
    }

    [Fact] // T6a (red): an unknown kind "time" -> the message names all six kinds (today four)
    public void CR2_6_GivenUnknownFieldType_WhenApplied_ThenMessageNamesAllSixKinds() => NamesAllKinds("time");

    [Theory] // T6b (red, boundary): empty, whitespace-only and missing types -> the same six-kind message
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void CR2_6_GivenBlankFieldType_WhenApplied_ThenMessageNamesAllSixKinds(string? type) => NamesAllKinds(type);

    [Fact] // T6c (guard, sibling): datetime and person fields are accepted
    public void CR2_6_Sibling_GivenDatetimeAndPersonFields_WhenApplied_ThenAccepted()
    {
        var v = new PermitTemplateVersion();
        PermitRules.Apply(v, Body(new PermitFieldDef("ended_at", "Ended at", PermitR12Rules.KindDatetime, false), new PermitFieldDef("watcher", "Fire watch", PermitR12Rules.KindPerson, true)));
        Assert.Equal(60, v.MaxDurationMinutes);
        Assert.Contains("\"ended_at\"", v.FieldsSchema, StringComparison.Ordinal);
        Assert.Contains("\"watcher\"", v.FieldsSchema, StringComparison.Ordinal);
    }

    [Fact] // T6d (guard, sibling): a choice field without choices keeps its own error
    public void CR2_6_Sibling_GivenChoiceWithoutChoices_WhenApplied_ThenChoicesError()
    {
        var ex = Refused(new PermitFieldDef("basis", "Basis", "choice", true));
        Assert.Equal(["A choice field lists its choices."], ex.Errors["fieldsSchema[0].choices"]);
        Assert.False(ex.Errors.ContainsKey("fieldsSchema[0].type"));
    }
}
