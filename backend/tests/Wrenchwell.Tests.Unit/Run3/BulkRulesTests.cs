// Run 3 R7a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R7A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure; Developer rules at Gate 3).
//   public static class BulkRules
//   {
//       public const string NotAllowedCode = "bulk_not_allowed";
//       public const string TooManyCode = "bulk_too_many";
//       // spec 7.9: assign, reprioritize, and status changes limited to submit, plan, hold, release, cancel
//       public static readonly string[] Operations;   // ["assign", "reprioritize", "submit", "plan", "hold", "release", "cancel"]
//       // the request-level guard, before any order is read: an operation outside Operations (exact, lower case) -> NotAllowedCode; no ids
//       // -> any non-null code; more ids than maxSelection (rule workorders.bulk_max_selection, passed in, never a literal) -> TooManyCode;
//       // otherwise null. The operation is checked first (a refused operation is refused whatever the count).
//       public static string? Check(string? operation, int count, int maxSelection);
//       // the reason shown for an operation that is never bulk (scr-wom-bulk; F123: close, verify, sign and complete are never bulk)
//       public static string NotAllowedReason(string? operation);   // non-empty, names the operation when one was given
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R7a: the bulk request guard (WOM-37-AC3; spec 7.9, 10.2; F123). BulkTests (integration) proves the per-order evaluation, the
/// audit with bulk_operation_id and the clock rule.
/// </summary>
public sealed class BulkRulesTests
{
    private const int Max = 100; // the seeded rule value (system-seed.json workorders.list / bulk_max_selection); the code reads the rule

    [Fact] // spec 7.9: the bulk operations are exactly assign, reprioritize, submit, plan, hold, release and cancel
    public void WOM37_GivenOperations_WhenRead_ThenTheSpecList()
    {
        // Run 4 R1b CO-5 (disclosed edit): the bulk "change_due_date" operation joins the list
        Assert.Equal(new[] { "assign", "cancel", "change_due_date", "hold", "plan", "release", "reprioritize", "submit" }, BulkRules.Operations.Order(StringComparer.Ordinal).ToArray());
    }

    [Theory] // WOM-37-AC3 / spec 7.9 "never approve, start, complete, verify, close or reopen, and never sign": refused before any order is touched
    [InlineData("close")]
    [InlineData("verify")]
    [InlineData("sign")]
    [InlineData("complete")]
    [InlineData("approve")]
    [InlineData("start")]
    [InlineData("reopen")]
    [InlineData("Close")] // case matters: not a silent alias
    [InlineData("delete")]
    [InlineData("")]
    [InlineData(null)]
    public void WOM37_AC3_GivenNeverBulkOperation_WhenChecked_ThenNotAllowed(string? operation)
    {
        Assert.Equal(BulkRules.NotAllowedCode, BulkRules.Check(operation, 2, Max));
        Assert.False(string.IsNullOrWhiteSpace(BulkRules.NotAllowedReason(operation)));
    }

    [Fact] // the refusal names the operation (scr-wom-bulk shows why)
    public void WOM37_AC3_GivenClose_WhenReasonAsked_ThenItNamesTheOperation()
    {
        Assert.Contains("close", BulkRules.NotAllowedReason("close"), StringComparison.OrdinalIgnoreCase);
    }

    [Theory] // F123 cap from rule data: the cap itself is allowed, one more is too many; one order is a valid bulk
    [InlineData(1, null)]
    [InlineData(99, null)]
    [InlineData(100, null)]
    [InlineData(101, BulkRules.TooManyCode)]
    [InlineData(5000, BulkRules.TooManyCode)]
    public void WOM37_GivenCount_WhenChecked_ThenCapApplies(int count, string? code)
    {
        Assert.Equal(code, BulkRules.Check("assign", count, Max));
    }

    [Fact] // the cap is the rule value passed in, not a literal: a lower rule value lowers the cap
    public void WOM37_GivenLowerRuleValue_WhenChecked_ThenThatCapApplies()
    {
        Assert.Null(BulkRules.Check("reprioritize", 10, 10));
        Assert.Equal(BulkRules.TooManyCode, BulkRules.Check("reprioritize", 11, 10));
    }

    [Fact] // negative: no ids is refused (any code); a never-bulk operation is refused as not allowed even with too many ids
    public void WOM37_GivenNoIdsOrBoth_WhenChecked_ThenRefused()
    {
        Assert.NotNull(BulkRules.Check("assign", 0, Max));
        Assert.Equal(BulkRules.NotAllowedCode, BulkRules.Check("close", 500, Max));
    }

    [Theory] // every allowed operation passes the request guard
    [InlineData("assign")]
    [InlineData("reprioritize")]
    [InlineData("submit")]
    [InlineData("plan")]
    [InlineData("hold")]
    [InlineData("release")]
    [InlineData("cancel")]
    public void WOM37_GivenAllowedOperation_WhenChecked_ThenNull(string operation)
    {
        Assert.Null(BulkRules.Check(operation, 3, Max));
    }
}
