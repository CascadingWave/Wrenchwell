using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 review fix cluster L item 4 (QA29, red first; head 0f57d467): work\fixitems_r5b.txt item 4 (LOW). PackCloseRequirements names an open
/// item with the layout's Message by replacing {label} and then {code} in sequence, so a label that itself contains the text "{code}" is
/// expanded a second time. QA contract (each lives here once; the Developer honours it or raises it):
/// L4a. (red) One-pass substitution: Message "{label} ({code})" with the code label "Check {code} twice" for code shutdown names the item
///      "Check {code} twice (shutdown)" - the label's own "{code}" text stays as written. The same for codes_present, all_in_status and
///      latest_in_status (one red per kind, the same Named path).
/// L4b. (guard) A code whose text contains "{label}" is not expanded either (one pass; already true because code is replaced last).
/// L4c. (guard) Two codes sharing one label give two items with distinct codes (the code stays visible in CloseItem.Code, the 409's codes
///      array); the words may be the same (R5-D4: no code in the words).
/// L4d. (guard, documented contract) slots_signed items carry the synthetic code "slot:n" - the codes array of the close refusal is NOT only
///      entry codes; a consumer must not assume every code names an entry. The words never carry the "slot:" code.
/// Cross-organization: not applicable (pure rules; no organization data).
/// </summary>
public sealed class RFL4CloseItemNamingTests
{
    private static CloseFacts Facts(IReadOnlyList<CloseEntry> entries, Dictionary<string, string> stepLabels, IReadOnlyCollection<int>? signed = null,
        IReadOnlyDictionary<int, string>? slotLabels = null) =>
        new(entries, signed ?? [], slotLabels, new Dictionary<string, IReadOnlyDictionary<string, string>> { ["step"] = stepLabels });

    // ================================================================================= L4a (red)

    [Fact] // L4a (red): codes_present with Message "{label} ({code})" and the label "Check {code} twice" -> "Check {code} twice (shutdown)" (today "Check shutdown twice (shutdown)")
    public void L4_GivenLabelContainingCodeToken_WhenCodesPresentItemNamed_ThenLabelNotExpandedTwice()
    {
        var req = new CloseRequirement("codes_present", "step", ["done"], Codes: ["shutdown"], Message: "{label} ({code})");
        var item = Assert.Single(PackCloseRequirements.Open([req], Facts([], new() { ["shutdown"] = "Check {code} twice" })));
        Assert.Equal("shutdown", item.Code);
        Assert.Equal("Check {code} twice (shutdown)", item.Text);
    }

    [Fact] // L4a (red): all_in_status, the same label and message -> one pass
    public void L4_GivenLabelContainingCodeToken_WhenAllInStatusItemNamed_ThenLabelNotExpandedTwice()
    {
        var req = new CloseRequirement("all_in_status", "step", ["done"], Message: "{label} ({code})");
        var item = Assert.Single(PackCloseRequirements.Open([req], Facts([new("step", "isolation", "open", 1)], new() { ["isolation"] = "Isolate {code} first" })));
        Assert.Equal("isolation", item.Code);
        Assert.Equal("Isolate {code} first (isolation)", item.Text);
    }

    [Fact] // L4a (red): latest_in_status, the same label and message -> one pass
    public void L4_GivenLabelContainingCodeToken_WhenLatestInStatusItemNamed_ThenLabelNotExpandedTwice()
    {
        var req = new CloseRequirement("latest_in_status", "step", ["done"], Message: "Open: {label} [{code}]");
        var item = Assert.Single(PackCloseRequirements.Open([req], Facts([new("step", "verification_continues", "open", 1)], new() { ["verification_continues"] = "Keep {code} going" })));
        Assert.Equal("Open: Keep {code} going [verification_continues]", item.Text);
    }

    // ================================================================================= L4b (guard)

    [Fact] // L4b (guard): a code containing "{label}" with no layout label is named once: "{label}" in the code is not expanded
    public void L4_Sibling_GivenCodeContainingLabelToken_WhenNamed_ThenNotExpanded()
    {
        var req = new CloseRequirement("codes_present", "step", ["done"], Codes: ["x{label}y"], Message: "Item {code}");
        var item = Assert.Single(PackCloseRequirements.Open([req], Facts([], new())));
        Assert.Equal("Item x{label}y", item.Text);
    }

    [Fact] // L4b (guard): ordinary labels and no message are unchanged - the label is the words, the code is the code
    public void L4_Sibling_GivenOrdinaryLabel_WhenNamed_ThenLabelAndCodeAsBefore()
    {
        var withMsg = new CloseRequirement("codes_present", "step", ["done"], Codes: ["shutdown"], Message: "{label} is not done ({code}).");
        var noMsg = new CloseRequirement("codes_present", "step", ["done"], Codes: ["isolation"]);
        var items = PackCloseRequirements.Open([withMsg, noMsg], Facts([], new() { ["shutdown"] = "Shut down the machine", ["isolation"] = "Isolate the energy" }));
        Assert.Equal([new CloseItem("shutdown", "Shut down the machine is not done (shutdown)."), new CloseItem("isolation", "Isolate the energy")], items);
    }

    // ================================================================================= L4c (guard)

    [Fact] // L4c (guard): two codes sharing the label "Same step" give two items whose codes differ (the code stays visible), never one item
    public void L4_Sibling_GivenTwoCodesSharingALabel_WhenNamed_ThenTwoItemsWithDistinctCodes()
    {
        var req = new CloseRequirement("codes_present", "step", ["done"], Codes: ["area_inspected", "employees_positioned"]);
        var items = PackCloseRequirements.Open([req], Facts([], new() { ["area_inspected"] = "Same step", ["employees_positioned"] = "Same step" }));
        Assert.Equal(2, items.Count);
        Assert.Equal(["area_inspected", "employees_positioned"], items.Select(i => i.Code).ToArray());
        Assert.All(items, i => Assert.Equal("Same step", i.Text));
    }

    // ================================================================================= L4d (guard, contract)

    [Fact] // L4d (guard, contract): a slots_signed item's code is "slot:n", not an entry code; its words never carry "slot:" - consumers must not treat every code as an entry code
    public void L4_Contract_GivenUnsignedSlot_WhenNamed_ThenCodeIsSyntheticSlotCode()
    {
        var slots = new CloseRequirement("slots_signed", Slots: [1, 2]);
        var step = new CloseRequirement("codes_present", "step", ["done"], Codes: ["shutdown"]);
        var items = PackCloseRequirements.Open([step, slots], Facts([], new() { ["shutdown"] = "Shut down" }, signed: [1], slotLabels: new Dictionary<int, string> { [2] = "Supervisor" }));
        Assert.Equal(["shutdown", "slot:2"], items.Select(i => i.Code).ToArray());
        Assert.Equal("Slot 2 (Supervisor) is not signed.", items[1].Text);
        Assert.DoesNotContain("slot:", items[1].Text, StringComparison.Ordinal);
    }

    [Fact] // L4d (guard): a slots_signed message whose label contains "{slot}" is replaced once ({slot} first, so the label's text stays)
    public void L4_Contract_GivenSlotLabelContainingSlotToken_WhenNamed_ThenOnePass()
    {
        var slots = new CloseRequirement("slots_signed", Slots: [3], Message: "Sign {label} (slot {slot})");
        var item = Assert.Single(PackCloseRequirements.Open([slots], Facts([], new(), slotLabels: new Dictionary<int, string> { [3] = "Lead {slot}" })));
        Assert.Equal("slot:3", item.Code);
        Assert.Equal("Sign Lead {slot} (slot 3)", item.Text);
    }
}
