using Wrenchwell.Tests.Integration.Run12;

namespace Wrenchwell.Tests.Unit.Run15;

/// <summary>
/// Run 15 K (FX15-13, red first): the RFH3 decision counter classifies a command the same whether or not EF quotes its identifiers. Texts are
/// the shapes seen in the RFH3 command log (decision: BlockingTypesAsync; fallback read: ClassConfigFallback.BlockAsync), written once plain
/// and once quoted; the column asset_pack_flag.pack_flag_definition_id never makes a decision a fallback read; an unrelated command is neither.
/// </summary>
public sealed class Run15KRfh3ClassifierTests
{
    private const string DecisionPlain = "SELECT a.pack_flag_definition_id FROM app.asset_pack_flag AS a WHERE a.asset_id = @p0 AND a.cleared_at IS NULL";
    private const string DecisionQuoted = "SELECT a.\"pack_flag_definition_id\" FROM \"app\".\"asset_pack_flag\" AS a WHERE a.\"asset_id\" = @p0 AND a.\"cleared_at\" IS NULL";

    private const string FallbackPlain =
        "SELECT p.code, a.pack_flag_definition_id FROM app.asset_pack_flag AS a INNER JOIN platform.pack_flag_definition AS p ON a.pack_flag_definition_id = p.id WHERE a.asset_id = @p0";

    private const string FallbackQuoted =
        "SELECT p.\"code\", a.\"pack_flag_definition_id\" FROM \"app\".\"asset_pack_flag\" AS a INNER JOIN \"platform\".\"pack_flag_definition\" AS p ON a.\"pack_flag_definition_id\" = p.\"id\" WHERE a.\"asset_id\" = @p0";

    private const string Unrelated = "SELECT w.id, w.status FROM app.work_order AS w WHERE w.id = @p0";

    [Theory] // AC1: quoted and unquoted decision texts both count as one decision
    [InlineData(DecisionPlain)]
    [InlineData(DecisionQuoted)]
    public void FX15_13_AC1_GivenDecisionText_WhenClassified_ThenDecision(string text) =>
        Assert.Equal(RFH3CommandClassifier.Kind.Decision, RFH3CommandClassifier.Classify(text));

    [Theory] // AC2: the fallback read (naming the column asset_pack_flag.pack_flag_definition_id and the definition table) is the fallback read, quoted or not
    [InlineData(FallbackPlain)]
    [InlineData(FallbackQuoted)]
    public void FX15_13_AC2_GivenFallbackReadText_WhenClassified_ThenFallbackNotDecision(string text) =>
        Assert.Equal(RFH3CommandClassifier.Kind.FallbackRead, RFH3CommandClassifier.Classify(text));

    [Fact] // control: an unrelated command is neither; a null text is neither
    public void FX15_13_Control_GivenUnrelatedText_WhenClassified_ThenOther()
    {
        Assert.Equal(RFH3CommandClassifier.Kind.Other, RFH3CommandClassifier.Classify(Unrelated));
        Assert.Equal(RFH3CommandClassifier.Kind.Other, RFH3CommandClassifier.Classify(null));
    }

    [Fact] // a count over the four texts: exactly two decisions and two fallback reads (the counter the RFH3 test keeps)
    public void FX15_13_GivenFourTexts_WhenCounted_ThenTwoDecisionsTwoFallbacks()
    {
        var kinds = new[] { DecisionPlain, DecisionQuoted, FallbackPlain, FallbackQuoted, Unrelated }.Select(RFH3CommandClassifier.Classify).ToList();
        Assert.Equal(2, kinds.Count(k => k == RFH3CommandClassifier.Kind.Decision));
        Assert.Equal(2, kinds.Count(k => k == RFH3CommandClassifier.Kind.FallbackRead));
    }
}
