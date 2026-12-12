using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R6 (QA26, red first): the pure rules of R6 pushed down to the unit layer (Functional Spec Safety R6 section 9 "Unit: field kind list
/// validation; must_be_true; follow-up rule evaluator (idempotent); packet section assembly per kind; tile registry Not set up resolution;
/// generic KPIs"; SAF-07, 62, 11, 66, 68, 69, 70; Addendum S23, S24, S25, S33; forks F503, F531, F541, F542, F544). The contract skeleton is
/// Wrenchwell.Modules.Retention.Contracts/PackR6Rules.cs (every rule throws until built). QA readings (each lives here once):
/// U1. List values (SAF-11 AC2): codes are exact (case-sensitive); null or empty is not this rule's problem (required is separate); whitespace
///     is a value and is refused; a deactivated code stays valid only on the record that already holds it.
/// U2. Length cap: characters of the string (2000 accepted, 2001 refused with "what_happened allows up to 2000 characters").
/// U3. must_be_true (SAF-62 AC2): only the exact value "true" (case-insensitive, trimmed) passes; the missing list keeps layout order.
/// U4. Follow-ups (SAF-66 AC3, F544): one target per linked target of the required kind; idempotent by key rule:record[:target].
/// U5. Packets (SAF-69, F531): eight kinds; incidents absent (not empty) without the view; every kind ends with audit_trail.
/// U6. Tiles (SAF-70 AC2/AC3): "Not set up" never "0"; a tile without the verb is hidden; the incident tile replaces the stopgap only for
///     viewers of the type.
/// U7. Retention (SAF-68 AC2/AC3): CS-0031 cancelled 2027-03-10 under a 12-month floor -> 2028-03-10; the 6-month acknowledgment approved
///     2027-04-01 applies to anchors on or after that date only.
/// </summary>
public sealed class R6RulesTests
{
    private static readonly ListValue[] TypeList =
    [
        new("injury_or_illness", true), new("near_miss", true), new("unexpected_energization", true), new("chemical_release", true), new("other", false),
    ];

    // ------------------------------------------------------------------------------------------- U1 list field

    [Theory] // SAF-11 AC2 / U1: active codes are accepted; null or empty is left to the required rule
    [InlineData("near_miss")]
    [InlineData("chemical_release")]
    [InlineData(null)]
    [InlineData("")]
    public void SAF11_AC2_GivenActiveOrEmpty_WhenValidated_ThenNoProblem(string? value) =>
        Assert.Null(PackFieldRules.ListValueProblem("incident_type", value, TypeList, heldValue: null));

    [Theory] // SAF-11 AC2 / U1: a deactivated value on a new record, an unknown code, another case or whitespace is refused with the entry text
    [InlineData("other")]
    [InlineData("fire")]
    [InlineData("Near_Miss")]
    [InlineData("   ")]
    public void SAF11_AC2_GivenInactiveUnknownOrWhitespace_WhenValidated_ThenActiveValuesText(string value) =>
        Assert.Equal("incident_type must be one of the active values", PackFieldRules.ListValueProblem("incident_type", value, TypeList, heldValue: null));

    [Fact] // SAF-11 AC2: the older record that holds the deactivated "other" still validates (and still shows it)
    public void SAF11_AC2_GivenRecordHoldsDeactivatedValue_WhenRevalidated_ThenStillValid() =>
        Assert.Null(PackFieldRules.ListValueProblem("incident_type", "other", TypeList, heldValue: "other"));

    [Fact] // U1: holding one deactivated value does not make a different deactivated or unknown value valid
    public void SAF11_AC2_GivenHeldValue_WhenChangedToOtherInactive_ThenRefused() =>
        Assert.Equal("incident_type must be one of the active values",
            PackFieldRules.ListValueProblem("incident_type", "other", [.. TypeList, new ListValue("legacy", false)], heldValue: "legacy"));

    [Fact] // U1: an empty list accepts nothing
    public void SAF11_AC2_GivenEmptyList_WhenValidated_ThenRefused() =>
        Assert.NotNull(PackFieldRules.ListValueProblem("severity", "serious", [], heldValue: null));

    // ------------------------------------------------------------------------------------------- U2 length cap

    [Theory] // SAF-11 AC2 / U2: 2000 characters accepted, 2001 refused with the entry text; null, empty and whitespace are within the cap
    [InlineData(2000, null)]
    [InlineData(1, null)]
    [InlineData(0, null)]
    [InlineData(2001, "what_happened allows up to 2000 characters")]
    [InlineData(4000, "what_happened allows up to 2000 characters")]
    public void SAF11_AC2_GivenLength_WhenCapped_ThenProblemAtMaxPlusOne(int length, string? expected) =>
        Assert.Equal(expected, PackFieldRules.MaxLengthProblem("what_happened", new string('x', length), 2000));

    [Fact] // U2: null and whitespace-only values are not a length problem
    public void SAF11_AC2_GivenNullOrWhitespace_WhenCapped_ThenNoProblem()
    {
        Assert.Null(PackFieldRules.MaxLengthProblem("what_happened", null, 2000));
        Assert.Null(PackFieldRules.MaxLengthProblem("what_happened", "   ", 2000));
    }

    [Fact] // U2: the message names the field and its own cap (immediate_action 1000)
    public void SAF11_AC2_GivenOtherField_WhenCapped_ThenItsOwnCap() =>
        Assert.Equal("immediate_action allows up to 1000 characters", PackFieldRules.MaxLengthProblem("immediate_action", new string('y', 1001), 1000));

    // ------------------------------------------------------------------------------------------- U3 must_be_true

    [Theory] // SAF-62 AC2 / U3: understanding_demonstrated false, missing, empty or whitespace blocks the final signature
    [InlineData("false")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("yes")]
    [InlineData(null)]
    public void SAF62_AC2_GivenNotTrue_WhenSigning_ThenListed(string? value)
    {
        var fields = new Dictionary<string, string?> { ["employee"] = "u", ["understanding_demonstrated"] = value };
        Assert.Equal(["understanding_demonstrated"], PackFieldRules.MustBeTrueMissing(fields, ["understanding_demonstrated"]));
    }

    [Theory] // SAF-62 AC1 / U3: "true" (any case, trimmed) passes
    [InlineData("true")]
    [InlineData("True")]
    [InlineData(" true ")]
    public void SAF62_AC1_GivenTrue_WhenSigning_ThenNothingMissing(string value) =>
        Assert.Empty(PackFieldRules.MustBeTrueMissing(new Dictionary<string, string?> { ["understanding_demonstrated"] = value }, ["understanding_demonstrated"]));

    [Fact] // U3: an absent key is missing; the order is the layout order, not the dictionary order
    public void SAF62_AC2_GivenTwoMustBeTrue_WhenBothMissing_ThenLayoutOrder() =>
        Assert.Equal(["b_first", "a_second"], PackFieldRules.MustBeTrueMissing(new Dictionary<string, string?> { ["a_second"] = "false" }, ["b_first", "a_second"]));

    // ------------------------------------------------------------------------------------------- U4 follow-ups

    private static readonly Guid Inc8 = Guid.Parse("0192f0aa-0066-7000-8000-000000000008");
    private static readonly Guid Inc9 = Guid.Parse("0192f0aa-0066-7000-8000-000000000009");
    private static readonly Guid Cs31 = Guid.Parse("0192f0aa-0066-7000-8000-0000000000c1");
    private static readonly Guid Cs32 = Guid.Parse("0192f0aa-0066-7000-8000-0000000000c2");

    private static readonly FollowUpRule[] Rules =
    [
        new("permit_review_on_unauthorized_entry", "incident_type", ["unauthorized_permit_space_entry"], "permit", null, PackR6Values.TargetProgramReview, "permit_program_review"),
        new("truck_refresher_on_truck_incident", "incident_type", ["near_miss", "property_damage", "injury_or_illness"], null, "powered_industrial_truck",
            PackR6Values.TargetReviewTask, "truck_operator_refresher"),
    ];

    private static FollowUpFacts Facts(Guid rec, string type, string? cls, params (string, Guid)[] links) =>
        new(rec, new Dictionary<string, string?> { ["incident_type"] = type }, links, cls);

    [Fact] // SAF-66 AC3: INC-0008 unauthorized entry linked to CS-0031 -> CS-0031 added to the program review list once
    public void SAF66_AC3_GivenUnauthorizedEntryWithPermit_WhenEvaluated_ThenOneProgramReviewTarget()
    {
        var t = Assert.Single(PackFollowUpRules.Evaluate(Rules, Facts(Inc8, "unauthorized_permit_space_entry", null, ("permit", Cs31)), new HashSet<string>()));
        Assert.Equal(("permit_review_on_unauthorized_entry", PackR6Values.TargetProgramReview, "permit_program_review", (Guid?)Cs31),
            (t.RuleCode, t.TargetKind, t.TargetCode, t.AboutTargetId));
        Assert.Equal(PackFollowUpRules.Key("permit_review_on_unauthorized_entry", Inc8, Cs31), t.Key);
    }

    [Fact] // SAF-66 AC3 / U4: two linked permits -> one target each
    public void SAF66_AC3_GivenTwoPermits_WhenEvaluated_ThenOneTargetPerPermit() =>
        Assert.Equal([Cs31, Cs32], PackFollowUpRules.Evaluate(Rules, Facts(Inc8, "unauthorized_permit_space_entry", null, ("permit", Cs31), ("permit", Cs32)), new HashSet<string>())
            .Select(t => t.AboutTargetId!.Value).Order());

    [Fact] // SAF-66 AC3: the type without the required permit link creates nothing (the rule waits for the link add)
    public void SAF66_AC3_GivenUnauthorizedEntryWithoutPermit_WhenEvaluated_ThenNothing() =>
        Assert.Empty(PackFollowUpRules.Evaluate(Rules, Facts(Inc8, "unauthorized_permit_space_entry", null, ("work_order", Cs31)), new HashSet<string>()));

    [Fact] // SAF-66 AC3: INC-0009 near miss on Forklift 12 (truck class) -> one truck_operator_refresher review task about the incident
    public void SAF66_AC3_GivenNearMissOnTruck_WhenEvaluated_ThenOneRefresherTask()
    {
        var t = Assert.Single(PackFollowUpRules.Evaluate(Rules, Facts(Inc9, "near_miss", "powered_industrial_truck"), new HashSet<string>()));
        Assert.Equal((PackR6Values.TargetReviewTask, "truck_operator_refresher", (Guid?)null), (t.TargetKind, t.TargetCode, t.AboutTargetId));
        Assert.Equal(PackFollowUpRules.Key("truck_refresher_on_truck_incident", Inc9, null), t.Key);
    }

    [Theory] // SAF-66 AC3: INC-0007 unexpected energization on Press 4 -> neither follow-up; a near miss on a crane -> none
    [InlineData("unexpected_energization", "overhead_crane")]
    [InlineData("near_miss", "overhead_crane")]
    [InlineData("near_miss", null)]
    [InlineData("unsafe_condition", "powered_industrial_truck")]
    public void SAF66_AC3_GivenNotMatching_WhenEvaluated_ThenNothing(string type, string? cls) =>
        Assert.Empty(PackFollowUpRules.Evaluate(Rules, Facts(Inc9, type, cls), new HashSet<string>()));

    [Fact] // SAF-66 AC3 / U4: a rerun with the created keys creates nothing (idempotent)
    public void SAF66_AC3_GivenExistingKey_WhenReevaluated_ThenNothing()
    {
        var facts = Facts(Inc8, "unauthorized_permit_space_entry", null, ("permit", Cs31));
        var first = PackFollowUpRules.Evaluate(Rules, facts, new HashSet<string>());
        Assert.Empty(PackFollowUpRules.Evaluate(Rules, facts, first.Select(t => t.Key).ToHashSet()));
    }

    [Fact] // U4: the key format rule:record[:target] (GUID "D" form)
    public void SAF66_AC3_GivenKeyParts_WhenBuilt_ThenFormat()
    {
        Assert.Equal($"r:{Inc8:D}", PackFollowUpRules.Key("r", Inc8, null));
        Assert.Equal($"r:{Inc8:D}:{Cs31:D}", PackFollowUpRules.Key("r", Inc8, Cs31));
    }

    // ------------------------------------------------------------------------------------------- U5 packets

    [Theory] // SAF-69 AC3 / F531: the eight supported kinds (three existing unchanged, five R6)
    [InlineData("work_order")]
    [InlineData("asset")]
    [InlineData("pm_schedule")]
    [InlineData("procedure")]
    [InlineData("pack_record")]
    [InlineData("permit")]
    [InlineData("certification")]
    [InlineData("asset_safety")]
    public void SAF69_AC3_GivenKind_WhenChecked_ThenSupported(string kind) => Assert.True(PacketSectionRules.Supported(kind));

    [Theory] // SAF-69 AC3: calibration_run, an unknown kind, null and whitespace are unsupported
    [InlineData("calibration_run")]
    [InlineData("Procedure")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(null)]
    public void SAF69_AC3_GivenOtherKind_WhenChecked_ThenUnsupported(string? kind) => Assert.False(PacketSectionRules.Supported(kind));

    [Fact] // SAF-69 AC3: the unsupported text lists the eight kinds
    public void SAF69_AC3_GivenUnsupported_WhenText_ThenListsEightKinds()
    {
        var text = PacketSectionRules.UnsupportedText();
        Assert.All(PacketSectionRules.Kinds, k => Assert.Contains(k, text, StringComparison.Ordinal));
        Assert.Equal(14, PacketSectionRules.Kinds.Length); // Run 15 R8 (disclosed amendment, F1706): the instrument kind (PD29); Run 15 R3 (disclosed amendment, F1651): the inspection_set kind; Run 13b R4 (HCF-40, disclosed amendment, the appliance and data_package precedent): the site_file kind; Run 13 Gate 4 (F1297): the vehicle packet kind; Run 14 R5 (disclosed amendment, REF-56): the data_package kind; Run 14 R6 (H29, disclosed amendment, REF-66): the appliance kind; every kind is still listed by the text
    }

    [Fact] // SAF-69 AC1: a procedure packet gathers revisions, inspections, certificates, training, pinning work orders, lockout records, incidents and the audit trail
    public void SAF69_AC1_GivenProcedureAndIncidentView_WhenAssembled_ThenAllSections() =>
        Assert.Equal(["revisions", "inspections", "certificates", "training", "pinning_work_orders", "lockout_records", "incidents", "audit_trail"],
            PacketSectionRules.Sections("procedure", canViewIncidents: true));

    [Fact] // SAF-69 AC2 / U5: without the incident view the incident section is absent (not blank), the rest complete and in order
    public void SAF69_AC2_GivenNoIncidentView_WhenAssembled_ThenIncidentSectionAbsent() =>
        Assert.Equal(["revisions", "inspections", "certificates", "training", "pinning_work_orders", "lockout_records", "audit_trail"],
            PacketSectionRules.Sections("procedure", canViewIncidents: false));

    [Theory] // SAF-69 AC3 / U5: every R6 kind ends with the audit trail and never carries incidents without the view
    [InlineData("pack_record")]
    [InlineData("permit")]
    [InlineData("certification")]
    [InlineData("asset_safety")]
    public void SAF69_AC3_GivenR6Kind_WhenAssembled_ThenAuditTrailLastAndNoHiddenIncidents(string kind)
    {
        var s = PacketSectionRules.Sections(kind, canViewIncidents: false);
        Assert.Equal("audit_trail", s[^1]);
        Assert.DoesNotContain("incidents", s);
    }

    [Fact] // SAF-69 AC3: an unsupported kind is an argument error, never an empty packet
    public void SAF69_AC3_GivenUnsupportedKind_WhenAssembled_ThenThrows() =>
        Assert.Throws<ArgumentException>(() => PacketSectionRules.Sections("calibration_run", true));

    // ------------------------------------------------------------------------------------------- U6 tiles

    private static readonly HashSet<string> CoordinatorVerbs = ["pack_records.view", "work_orders.view", "assets.view", "reports.view"];

    [Fact] // SAF-70 AC2: a tile whose source is not registered shows "Not set up", never 0
    public void SAF70_AC2_GivenNoSource_WhenResolved_ThenNotSetUp()
    {
        var r = PackTileRules.Resolve(new("crane_certifications_overdue", "Crane certifications overdue", "pack_records.view", null), packOn: true, sourceRegistered: false, value: null, CoordinatorVerbs);
        Assert.Equal((TileState.NotSetUp, "Not set up"), (r.State, r.Text));
    }

    [Fact] // SAF-70 AC2: a pack that is off, or a registered source with no value, also shows "Not set up"
    public void SAF70_AC2_GivenPackOffOrNoValue_WhenResolved_ThenNotSetUp()
    {
        var t = new TileDefinition("open_lockouts", "Open lockouts", "pack_records.view", null);
        Assert.Equal(TileState.NotSetUp, PackTileRules.Resolve(t, packOn: false, sourceRegistered: true, value: 2, CoordinatorVerbs).State);
        Assert.Equal(TileState.NotSetUp, PackTileRules.Resolve(t, packOn: true, sourceRegistered: true, value: null, CoordinatorVerbs).State);
    }

    [Theory] // SAF-70 AC1/AC5: a registered source shows its number; zero is "0", not "Not set up"
    [InlineData(0L, "0")]
    [InlineData(3L, "3")]
    [InlineData(1200L, "1200")]
    public void SAF70_AC1_GivenValue_WhenResolved_ThenNumber(long value, string text)
    {
        var r = PackTileRules.Resolve(new("procedures_inspection_due", "Procedures overdue", "pack_records.view", null), true, true, value, CoordinatorVerbs);
        Assert.Equal((TileState.Value, text), (r.State, r.Text));
    }

    [Fact] // SAF-70 AC2: a tile for which the user lacks the verb is hidden (not shown at all)
    public void SAF70_AC2_GivenVerbLacking_WhenResolved_ThenHidden() =>
        Assert.Equal(TileState.Hidden, PackTileRules.Resolve(new("certs_training_expiring", "Expiring", "qualifications.view", null), true, true, 5, CoordinatorVerbs).State);

    private static readonly TileDefinition[] LeaderPage =
    [
        new(PackTileRules.Stopgap, "Safety concerns open", "work_orders.view", null),
        new("incidents_open", "Open incidents", "pack_records.view", PackTileRules.Stopgap),
    ];

    [Fact] // SAF-70 AC3 / SAF-11 AC3: Dana (incident viewer) sees "Open incidents" replacing the stopgap
    public void SAF70_AC3_GivenIncidentViewer_WhenVisible_ThenIncidentTileReplacesStopgap() =>
        Assert.Equal(["incidents_open"], PackTileRules.Visible(LeaderPage, CoordinatorVerbs, canViewIncidents: true));

    [Fact] // SAF-70 AC3 / SAF-11 AC3: Ray (no incident view) keeps the stopgap and sees no incident tile
    public void SAF70_AC3_GivenNoIncidentView_WhenVisible_ThenStopgapOnly() =>
        Assert.Equal([PackTileRules.Stopgap], PackTileRules.Visible(LeaderPage, CoordinatorVerbs, canViewIncidents: false));

    [Fact] // SAF-70 AC2: a page keeps its order and drops the tiles without the verb
    public void SAF70_AC2_GivenPage_WhenVisible_ThenOrderKeptVerbLackingDropped() =>
        Assert.Equal(["a", "c"], PackTileRules.Visible([new("a", "A", "pack_records.view", null), new("b", "B", "permits.administer", null), new("c", "C", null, null)],
            CoordinatorVerbs, canViewIncidents: true));

    // ------------------------------------------------------------------------------------------- generic KPIs

    [Fact] // SAF-70 design pack.count_by_status: incidents open and investigating counted, closed not
    public void SAF70_KPI_GivenStatuses_WhenCounted_ThenWantedOnly() =>
        Assert.Equal(2L, PackKpiRules.CountByStatus(["open", "investigating", "closed", "closed"], new HashSet<string> { "open", "investigating" }));

    [Fact] // pack.count_by_status: nothing wanted or nothing there is zero
    public void SAF70_KPI_GivenEmpty_WhenCounted_ThenZero()
    {
        Assert.Equal(0L, PackKpiRules.CountByStatus([], new HashSet<string> { "open" }));
        Assert.Equal(0L, PackKpiRules.CountByStatus(["open"], new HashSet<string>()));
    }

    [Fact] // SAF-70 AC1 tile 6 / U: valid-through as of 2027-06-30: before today overdue; today and up to +30 inclusive due soon; +31 neither; null skipped
    public void SAF70_KPI_GivenDates_WhenDueCounted_ThenBoundaries()
    {
        var today = new DateOnly(2027, 6, 30);
        DateOnly?[] dates = [new(2027, 6, 29), new(2027, 6, 30), new(2027, 7, 30), new(2027, 7, 31), null, new(2026, 12, 31)];
        Assert.Equal((2L, 2L), PackKpiRules.DueCounts(dates, today, 30));
    }

    [Fact] // DueCounts: month and year rollover (window across 2027-12-31 to 2028-01-01) and a zero window
    public void SAF70_KPI_GivenRollover_WhenDueCounted_ThenAcrossYear()
    {
        Assert.Equal((0L, 2L), PackKpiRules.DueCounts([new DateOnly(2027, 12, 31), new DateOnly(2028, 1, 1)], new DateOnly(2027, 12, 31), 1));
        Assert.Equal((0L, 1L), PackKpiRules.DueCounts([new DateOnly(2027, 12, 31), new DateOnly(2028, 1, 1)], new DateOnly(2027, 12, 31), 0));
    }

    [Fact] // SAF-70 AC2 tile 5: assets.count_by_class_status: Charlie has trucks but no crane class -> the truck number only
    public void SAF70_AC2_GivenNoCraneClass_WhenCountedByClass_ThenTruckOnly()
    {
        var counts = PackKpiRules.CountByClassStatus(
            [("powered_industrial_truck", "out_of_service"), ("powered_industrial_truck", "active"), ("powered_industrial_truck", "out_of_service")],
            ["powered_industrial_truck", "overhead_crane"], "out_of_service");
        Assert.Equal(new Dictionary<string, long> { ["powered_industrial_truck"] = 2 }, counts);
    }

    [Fact] // assets.count_by_class_status: a class with assets but none in the status counts 0 (it exists); classes outside the list are ignored
    public void SAF70_KPI_GivenClassWithoutStatus_WhenCounted_ThenZeroForPresentClass()
    {
        var counts = PackKpiRules.CountByClassStatus([("overhead_crane", "active"), ("pump", "out_of_service")], ["powered_industrial_truck", "overhead_crane"], "out_of_service");
        Assert.Equal(new Dictionary<string, long> { ["overhead_crane"] = 0 }, counts);
    }

    // ------------------------------------------------------------------------------------------- U7 retention

    private const string Reason = "Customer contract requires six months (QA)";

    [Fact] // SAF-68 AC2: 6 months under a 12-month floor without a reason -> below floor
    public void SAF68_AC2_GivenShorterWithoutReason_WhenDecided_ThenBelowFloor() =>
        Assert.Equal(FloorDecision.BelowFloor, RetentionFloorRules.Decide(6, 12, null, false));

    [Theory] // SAF-68 AC2 / design 3: a reason must be 10 to 1000 characters after trimming (empty, whitespace, 9 and 1001 are no reason)
    [InlineData("")]
    [InlineData("          ")]
    [InlineData("123456789")]
    public void SAF68_AC2_GivenInvalidReason_WhenDecided_ThenBelowFloor(string reason) =>
        Assert.Equal(FloorDecision.BelowFloor, RetentionFloorRules.Decide(6, 12, reason, true));

    [Fact] // design 3: 1001 characters is not a valid reason; 1000 and 10 are
    public void SAF68_AC2_GivenReasonLengths_WhenDecided_ThenBoundaries()
    {
        Assert.Equal(FloorDecision.BelowFloor, RetentionFloorRules.Decide(6, 12, new string('r', 1001), true));
        Assert.Equal(FloorDecision.Accepted, RetentionFloorRules.Decide(6, 12, new string('r', 1000), true));
        Assert.Equal(FloorDecision.Accepted, RetentionFloorRules.Decide(6, 12, "  " + new string('r', 10) + "  ", true));
    }

    [Fact] // SAF-68 AC2: with a reason but no acknowledgment by a verb holder -> 409 retention_acknowledgment_required
    public void SAF68_AC2_GivenReasonNoAcknowledgment_WhenDecided_ThenAcknowledgmentRequired() =>
        Assert.Equal(FloorDecision.AcknowledgmentRequired, RetentionFloorRules.Decide(6, 12, Reason, false));

    [Fact] // SAF-68 AC3: reason plus a holder's acknowledgment is accepted
    public void SAF68_AC3_GivenReasonAndAcknowledgment_WhenDecided_ThenAccepted() =>
        Assert.Equal(FloorDecision.Accepted, RetentionFloorRules.Decide(6, 12, Reason, true));

    [Theory] // at or above the floor needs nothing; zero floor accepts anything
    [InlineData(12, 12)]
    [InlineData(24, 12)]
    [InlineData(1, 0)]
    public void SAF68_AC2_GivenAtOrAboveFloor_WhenDecided_ThenAccepted(int proposed, int floor) =>
        Assert.Equal(FloorDecision.Accepted, RetentionFloorRules.Decide(proposed, floor, null, false));

    [Fact] // SAF-68 AC2: CS-0031 cancelled 2027-03-10, 12-month floor -> 2028-03-10
    public void SAF68_AC2_GivenCs0031_WhenStamped_ThenTwelveMonths() =>
        Assert.Equal(new DateOnly(2028, 3, 10), RetentionFloorRules.RetainUntil(new DateOnly(2027, 3, 10), 12, null, null));

    [Fact] // SAF-68 AC3: the acknowledgment approved 2027-04-01 applies forward only: CS-0031 keeps 2028-03-10; a cancellation on 2027-04-01 gets 6 months
    public void SAF68_AC3_GivenAcknowledgment_WhenStamped_ThenForwardOnly()
    {
        var ack = new DateOnly(2027, 4, 1);
        Assert.Equal(new DateOnly(2028, 3, 10), RetentionFloorRules.RetainUntil(new DateOnly(2027, 3, 10), 12, ack, 6));
        Assert.Equal(new DateOnly(2028, 3, 31), RetentionFloorRules.RetainUntil(new DateOnly(2027, 3, 31), 12, ack, 6));
        Assert.Equal(new DateOnly(2027, 10, 1), RetentionFloorRules.RetainUntil(ack, 12, ack, 6));
    }

    [Fact] // calendar months clamp at month end (leap year): 2027-08-31 + 6 months = 2028-02-29; 2027-02-28 + 12 = 2028-02-28
    public void SAF68_AC3_GivenMonthEnd_WhenStamped_ThenClamped()
    {
        Assert.Equal(new DateOnly(2028, 2, 29), RetentionFloorRules.RetainUntil(new DateOnly(2027, 8, 31), 12, new DateOnly(2027, 4, 1), 6));
        Assert.Equal(new DateOnly(2028, 2, 28), RetentionFloorRules.RetainUntil(new DateOnly(2027, 2, 28), 12, null, null));
    }

    [Theory] // SAF-68 AC5 / F542: v2 raising 12 -> 24 is accepted; v3 lowering 24 -> 6 is refused (retention_floor_lowered); a first floor is not lowering
    [InlineData(12, 24, false)]
    [InlineData(24, 24, false)]
    [InlineData(24, 6, true)]
    [InlineData(null, 12, false)]
    public void SAF68_AC5_GivenVersions_WhenCompared_ThenLoweredOnlyWhenSmaller(int? previous, int? next, bool lowered) =>
        Assert.Equal(lowered, RetentionFloorRules.Lowered(previous, next));

    [Fact] // F542: the floor-lowered code is the R1 name in both SAF-14 and SAF-68 (never pack_floor_lowered)
    public void SAF68_AC5_GivenCode_WhenRead_ThenR1Name() => Assert.Equal("retention_floor_lowered", PackR6Codes.RetentionFloorLowered);
}
