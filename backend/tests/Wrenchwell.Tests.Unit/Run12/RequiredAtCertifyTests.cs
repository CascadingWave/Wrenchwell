using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R1c (QA, red first): required-at-certify (S5e, F503; SAF-18 AC3). The fields a layout marks required_at "certify" must have a value
/// before the final signature; the refusal is 422 required_fields_missing naming the codes. A "false" answer is an answer: the system records
/// the answers of an exception claim and never evaluates them (S10). Pure rule, no database.
/// </summary>
public sealed class RequiredAtCertifyTests
{
    private static readonly PackLayoutFieldRule[] ExceptionLayout =
    [
        new("summary", "text", "create"),
        new("c1", "bool", "certify"), new("c2", "bool", "certify"), new("c3", "bool", "certify"), new("c4", "bool", "certify"),
        new("c5", "bool", "certify"), new("c6", "bool", "certify"), new("c7", "bool", "certify"), new("c8", "bool", "certify"),
        new("decider", "user_ref", "certify"), new("reviewer", "user_ref", "certify"), new("decided_on", "date", "certify"),
        new("basis_note", "text", null),
    ];

    private static Dictionary<string, string?> Complete()
    {
        var v = new Dictionary<string, string?>(StringComparer.Ordinal) { ["summary"] = "Hand grinder, one cord and plug", ["decided_on"] = "2027-03-01" };
        for (var i = 1; i <= 8; i++) v["c" + i] = "true";
        v["decider"] = "0195f5a0-0000-7000-8000-000000000001";
        v["reviewer"] = "0195f5a0-0000-7000-8000-000000000002";
        return v;
    }

    [Fact] // SAF-18-AC1: every certify field answered: nothing missing
    public void SAF18_AC1_GivenCompleteClaim_WhenChecked_ThenNothingMissing() =>
        Assert.Empty(PackCertifyRules.Missing(ExceptionLayout, Complete()));

    [Fact] // SAF-18-AC3: c7 left empty names c7, and the message is the entry's text
    public void SAF18_AC3_GivenC7Empty_WhenChecked_ThenC7AndEntryMessage()
    {
        var v = Complete();
        v.Remove("c7");
        var missing = PackCertifyRules.Missing(ExceptionLayout, v);
        Assert.Equal(["c7"], missing);
        Assert.Equal("Complete these answers before the final signature: c7.", PackCertifyRules.Message(missing));
    }

    [Fact] // S10: a "no" answer (false) is stored as entered and counts as answered; the rule never evaluates the answer
    public void S10_GivenFalseAnswers_WhenChecked_ThenNotMissing()
    {
        var v = Complete();
        v["c3"] = "false";
        v["c8"] = "false";
        Assert.Empty(PackCertifyRules.Missing(ExceptionLayout, v));
    }

    [Theory] // boundary (checklist floor): null, empty and whitespace-only are all missing
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Boundary_GivenBlankValue_WhenChecked_ThenMissing(string? blank)
    {
        var v = Complete();
        v["reviewer"] = blank;
        Assert.Equal(["reviewer"], PackCertifyRules.Missing(ExceptionLayout, v));
    }

    [Fact] // several missing fields are named together in layout order (not alphabetical, not input order), and the message lists them all
    public void F503_GivenSeveralMissing_WhenChecked_ThenAllInLayoutOrder()
    {
        var v = Complete();
        v.Remove("decided_on");
        v.Remove("c2");
        v["decider"] = " ";
        var missing = PackCertifyRules.Missing(ExceptionLayout, v);
        Assert.Equal(["c2", "decider", "decided_on"], missing);
        Assert.Equal("Complete these answers before the final signature: c2, decider, decided_on.", PackCertifyRules.Message(missing));
    }

    [Fact] // only required_at certify fields are checked: an empty optional field and an empty create-time field (already enforced at create) are not named
    public void S5e_GivenOptionalAndCreateFieldsEmpty_WhenChecked_ThenNotNamed()
    {
        var v = Complete();
        v.Remove("basis_note");
        v["summary"] = null;
        Assert.Empty(PackCertifyRules.Missing(ExceptionLayout, v));
    }

    [Fact] // a layout without certify fields never refuses
    public void S5e_GivenNoCertifyFields_WhenChecked_ThenNothingMissing() =>
        Assert.Empty(PackCertifyRules.Missing([new("summary", "text", "create"), new("note", "text", null)], new Dictionary<string, string?>()));
}
