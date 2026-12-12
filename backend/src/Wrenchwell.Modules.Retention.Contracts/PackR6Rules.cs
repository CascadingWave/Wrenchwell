namespace Wrenchwell.Modules.Retention.Contracts;

// Run 12 R6 (PPE, SDS, incidents, retention, audit packet, dashboard, no automation: SAF-07, 62, 64, 11, 65 to 71; Functional Spec Safety R6
// sections 2 to 5, 9; Addendum S20 to S27, S34, S41, S42; forks F501 to F503, F527, F531, F538, F541 to F545). CONTRACT SKELETON written red
// first by the QA Engineer (QA26): the names and pure-rule shapes the unit tests (Wrenchwell.Tests.Unit/Run12/R6RulesTests.cs) and the
// structural tests (Run12RoundR6Tests) assume. The constants are the agreed names; every rule member throws until the Developer implements it
// (it may move a rule to the module that owns it and keep a forwarder here). This assembly references only SharedKernel and Packs.Contracts;
// nothing here touches the database. Event constants of other modules (inventory.sds.*, requests.request.converted_to_incident,
// reporting.dashboardtile.registered, reporting.reportdefinition.registered) belong to those modules' Contracts projects (Run12RoundR6Tests Z9).

/// <summary>The codes of the shipped R6 structure (record types, statuses, field kind, layout attributes, follow-up targets).</summary>
public static class PackR6Values
{
    // Run 12 R6 (Developer ruling F908): the incident config lists carry a code (app.config_list.code, unique per organization when set)
    public const string IncidentTypeListCode = "safety_incident_type";
    public const string IncidentSeverityListCode = "safety_incident_severity";

    public const string PpeAssessment = "ppe_hazard_assessment";
    public const string PpeTraining = "ppe_training";
    public const string Incident = "safety_incident";

    // statuses (layout data, F501: the final signature of a PPE type moves it to the locked status; the layout labels it)
    public const string Draft = "draft";
    public const string Certified = "certified";
    public const string Recorded = "recorded";
    public const string Open = "open";
    public const string Investigating = "investigating";
    public const string Closed = "closed";

    /// <summary>S33 / spec 2: the field kind whose value is a code of an active config list value (a deactivated value stays valid where held).</summary>
    public const string ListKind = "list";

    // layout attributes (data in fields_schema, no column)
    public const string DetailOnly = "detail_only";
    public const string MustBeTrue = "must_be_true";
    public const string TitleDefault = "title_default";
    public const string FollowUps = "follow_ups";

    // follow-up targets (F544: a program review is a pack_record_link on the site's permit_program_review record, no program_review_entry table)
    public const string TargetReviewTask = "review_task";
    public const string TargetProgramReview = "program_review_link";

    /// <summary>Run 12 R6 part B (D9): the role of the program review link a follow-up writes; the review list reads it as listed because of an incident.</summary>
    public const string IncidentLinkRole = "incident";

    /// <summary>SAF-11: the starter incident types (config list data, "starter, review by your safety person").</summary>
    public static readonly string[] IncidentTypes =
        ["injury_or_illness", "near_miss", "property_damage", "unsafe_condition", "unexpected_energization", "unauthorized_permit_space_entry", "other"];

    public static readonly string[] Severities = ["minor", "moderate", "serious"];

    /// <summary>SAF-11 / SAF-65: the free-text fields of the incident (detail_only; hidden from lists, notifications and general exports).</summary>
    public static readonly string[] IncidentFreeText = ["what_happened", "immediate_action", "people_involved", "findings"];

    /// <summary>SAF-11 AC6: field code fragments that never appear in the incident layout.</summary>
    public static readonly string[] ForbiddenFieldFragments = ["medical", "diagnosis", "injury_detail"];
}

/// <summary>Run 12 R6 (F912; K-PPE4, K-RET3): the retention status of one pack record (GET /pack-records/{id}/retention).</summary>
public sealed record PackRetentionStatusView(Guid RecordId, string RecordTypeCode, DateOnly? RetainUntil, string Status, string Text,
    IReadOnlyList<RetentionSlotView>? Slots = null) // Run 13 R3 (FLT-21, FLT-22): the clock slots of the record
{
    /// <summary>Run 15 R8 (FDA-49-AC1; additive): the source citation of the policy that set the date (with its "unverified" label as the content states it).</summary>
    public string? Citation { get; init; }
}

/// <summary>Run 12 R6 (F912): the texts and statuses of the retention status read.</summary>
public static class PackRetentionTexts
{
    public const string NoneStated = "No period stated by the source; kept until you set one";
    public const string NotStamped = "Not stamped yet: the period starts at the record's retention event";
    public const string KeptNever = "Kept: the retention anchor cannot be evaluated";

    /// <summary>Run 13 R3 (FLT-21-AC1, FLT-22-AC3): a record with slot policies whose anchor date is not recorded yet.</summary>
    public const string NoEndDate = "No end date: an anchor date of this record is not recorded yet";
    /// <summary>
    /// Run 15 Gate 4 (D22, FDA-49-AC1): every applicable slot has its end date and the daily pass has not recorded it yet. The panel shows
    /// "Kept until {date}." before this text, so the date is not repeated here.
    /// </summary>
    public const string Computed = "Computed from the record's anchor dates; the nightly retention pass records it";
    public const string ComputedStatus = "computed";
    public const string KeepStatus = "keep";
    public const string PendingStatus = "pending";
}

/// <summary>The audit events R6 adds that the Retention module owns (spec 7, three segments).</summary>
public static class PackR6Events
{
    public const string PackRecordViewed = "records.packrecord.viewed";
    public const string PackFollowUpCreated = "records.packfollowup.created";
}

/// <summary>The refusal codes and texts of R6 (the entries' acceptance texts; F502, F503, F542).</summary>
public static class PackR6Codes
{
    public const string FieldsInvalid = "fields_invalid";
    public const string RequiredFieldsMissing = "required_fields_missing";
    // Run 12 R6 (Developer ruling F909): closing an incident without its approval answers the R5 close_requires code (no status_clearance_required)
    public const string CloseRequirementsOpen = "close_requirements_open";

    // Run 12 R6 (Developer ruling F921): a work order conversion of a converted_to_incident request keeps the existing code
    public const string RequestAlreadyConverted = "request_already_converted";
    public const string WorkOrderAlreadyConverted = "already_converted";
    public const string RetrainingRecordRequired = "retraining_record_required";
    public const string RetentionBelowFloor = "retention_below_floor";
    public const string RetentionAcknowledgmentRequired = "retention_acknowledgment_required";
    public const string RetentionAcknowledgeForbidden = "retention_acknowledge_forbidden";
    public const string RetentionFloorLowered = "retention_floor_lowered";
    public const string PacketRecordUnsupported = "packet_record_unsupported";

    /// <summary>"incident_type must be one of the active values".</summary>
    public static string ListValueInactiveText(string fieldCode) => $"{fieldCode} must be one of the active values";

    /// <summary>"what_happened allows up to 2000 characters".</summary>
    public static string MaxLengthText(string fieldCode, int max) => $"{fieldCode} allows up to {max} characters";
}

/// <summary>One value of a config list (code, active flag).</summary>
public sealed record ListValue(string Code, bool Active);

/// <summary>SAF-11 AC2: the list field kind and the text length cap.</summary>
public static class PackFieldRules
{
    /// <summary>
    /// The problem text of a list field value, or null when it is acceptable. Null or empty: null (required is checked separately). An active
    /// code: null. A deactivated code the record already holds (<paramref name="heldValue"/>): null. Anything else (inactive new value,
    /// unknown code, other case, whitespace) answers <see cref="PackR6Codes.ListValueInactiveText"/>.
    /// </summary>
    public static string? ListValueProblem(string fieldCode, string? value, IReadOnlyList<ListValue> values, string? heldValue)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (string.IsNullOrEmpty(value)) return null;
        if (values.Any(v => v.Active && string.Equals(v.Code, value, StringComparison.Ordinal))) return null;
        // a deactivated code stays valid on the record that already holds it (and only that code)
        if (heldValue is not null && string.Equals(heldValue, value, StringComparison.Ordinal) && values.Any(v => string.Equals(v.Code, value, StringComparison.Ordinal)))
            return null;
        return PackR6Codes.ListValueInactiveText(fieldCode);
    }

    /// <summary>The problem text when <paramref name="value"/> is longer than <paramref name="max"/> characters (null within the cap or null).</summary>
    public static string? MaxLengthProblem(string fieldCode, string? value, int max) =>
        value is not null && value.Length > max ? PackR6Codes.MaxLengthText(fieldCode, max) : null;

    /// <summary>SAF-62 AC2: the must_be_true fields (layout order) whose value is not "true" at the final signature (missing, empty, false).</summary>
    public static IReadOnlyList<string> MustBeTrueMissing(IReadOnlyDictionary<string, string?> fields, IReadOnlyList<string> mustBeTrueFields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(mustBeTrueFields);
        return [.. mustBeTrueFields.Where(code => !(fields.TryGetValue(code, out var v) && string.Equals(v?.Trim(), "true", StringComparison.OrdinalIgnoreCase)))];
    }
}

/// <summary>One follow_ups item of a layout: when field in values (optionally a linked target kind, optionally the linked asset's class) -> a target.</summary>
public sealed record FollowUpRule(string Code, string WhenField, IReadOnlyList<string> In, string? RequiresLinkKind, string? AssetClassCode, string TargetKind, string TargetCode);

/// <summary>The facts of a record at evaluation: its fields, its open links (kind, target id) and the class code of its asset.</summary>
public sealed record FollowUpFacts(Guid RecordId, IReadOnlyDictionary<string, string?> Fields, IReadOnlyList<(string Kind, Guid TargetId)> Links, string? AssetClassCode);

/// <summary>One follow-up to create (the rule, the target, the linked target it is about, and the idempotency key).</summary>
public sealed record FollowUpTarget(string RuleCode, string TargetKind, string TargetCode, Guid? AboutTargetId, string Key);

/// <summary>SAF-66 AC3 / SAF-07 AC3: the generic follow-up evaluator (no pack branch; idempotent by key).</summary>
public static class PackFollowUpRules
{
    /// <summary>"{ruleCode}:{recordId:D}" or "{ruleCode}:{recordId:D}:{aboutTargetId:D}" when the rule is about a linked target.</summary>
    public static string Key(string ruleCode, Guid recordId, Guid? aboutTargetId) =>
        aboutTargetId is { } about ? $"{ruleCode}:{recordId:D}:{about:D}" : $"{ruleCode}:{recordId:D}";

    /// <summary>
    /// The follow-ups due for <paramref name="facts"/>: every rule whose field value is in its list, whose required link kind is present (one
    /// target per linked target of that kind) and whose asset class matches (when named); minus those whose key is in
    /// <paramref name="existingKeys"/> (a second evaluation creates nothing).
    /// </summary>
    public static IReadOnlyList<FollowUpTarget> Evaluate(IReadOnlyList<FollowUpRule> rules, FollowUpFacts facts, IReadOnlySet<string> existingKeys)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(existingKeys);
        var result = new List<FollowUpTarget>();
        foreach (var rule in rules)
        {
            if (!facts.Fields.TryGetValue(rule.WhenField, out var value) || value is null || !rule.In.Contains(value, StringComparer.Ordinal)) continue;
            if (rule.AssetClassCode is { } cls && !string.Equals(cls, facts.AssetClassCode, StringComparison.Ordinal)) continue;
            IEnumerable<Guid?> abouts = rule.RequiresLinkKind is { } kind
                ? facts.Links.Where(l => string.Equals(l.Kind, kind, StringComparison.Ordinal)).Select(l => (Guid?)l.TargetId).Distinct()
                : [null];
            foreach (var about in abouts)
            {
                var key = Key(rule.Code, facts.RecordId, about);
                if (existingKeys.Contains(key) || result.Any(r => r.Key == key)) continue;
                result.Add(new FollowUpTarget(rule.Code, rule.TargetKind, rule.TargetCode, about, key));
            }
        }

        return result;
    }
}

/// <summary>SAF-69 / S24 / F531: the packet kinds and the sections per kind (incident sections absent, not blank, without the incident view).</summary>
public static class PacketSectionRules
{
    /// <summary>The eight supported kinds: the three existing then the five R6 kinds.</summary>
    public static readonly string[] Kinds = ["work_order", "asset", "pm_schedule", "procedure", "pack_record", "permit", "certification", "asset_safety", Vehicle, DataPackage, Appliance, "site_file", InspectionSet, "instrument"]; // Run 13b R4 (HCF-40): site_file; Run 15 R3 (REC-36): inspection_set; Run 15 R8 (FDA-52, PD29): instrument

    /// <summary>
    /// Run 15 R8 (FDA-52, PD29; spec Pack D R8 3.5): the instrument packet of a measuring instrument whose class declares an instrument_file
    /// (Safety-kind rights: records.export at the instrument's site and reports.export). The sections are read by the pack module that serves the
    /// class (IInstrumentPacketSections); the core writes the instrument, the retention and the audit trail.
    /// </summary>
    public const string Instrument = "instrument";

    /// <summary>Run 15 R8 (FDA-52, spec 3.5): the sections of the instrument packet in order; audit_trail last, appended by <see cref="Sections"/>.</summary>
    public static readonly string[] InstrumentSections =
        ["instrument", "calibrations", "points", "certificates", "readings_by_instrument", "impact_lists", "corrective_actions", "review_tasks", "retention"];

    /// <summary>Run 15 R8 (FDA-52): the class pack_config block that makes an asset of the class an instrument packet subject (sections, cover facts).</summary>
    public const string InstrumentFileKey = "instrument_file";

    /// <summary>
    /// Run 15 R3 (REC-36, REC-37; spec Pack D R3 4.5): the inspection copy of a SET of pack records (entityId null; the filter names the record
    /// types, the range and the signature filters). records.export as an own grant; each record needs records.export and pack_records.view at
    /// its site, the others are counted, never listed (InspectionSetPacket).
    /// </summary>
    public const string InspectionSet = "inspection_set";

    /// <summary>Run 14 R5 (RR21, spec 4): the data package of a pack record whose layout declares <see cref="PackageLayoutKey"/>: index.html, package.json and package.csv only.</summary>
    public const string DataPackage = "data_package";

    /// <summary>Run 14 R5: the layout key holding the package field lists by rule set (layout data; the package code reads it through this constant only).</summary>
    public const string PackageLayoutKey = "epa_package";

    /// <summary>Run 14 R5 (spec 5): the refusal of a data package of a record whose layout has no package key.</summary>
    public const string NoPackageLayoutCode = "no_epa_package_layout";

    /// <summary>Run 14 R6 (REF-66, spec 4.5, 8.1): the appliance file packet of an asset whose class declares an appliance_file (Safety-kind visibility).</summary>
    public const string Appliance = "appliance";

    /// <summary>Run 14 R6 (spec 8.1): the sections of the appliance packet in order (code; the record types and cover facts are class data); audit_trail last.</summary>
    public static readonly string[] ApplianceSections =
    [
        "appliance", "revisions", "transactions", "rate_results", "restatements", "clocks", "extensions_submissions", "leaks_tests", "inspections", "plans", "ald_records",
        "certification_stamps", "retirement_disposal", "retention", "holds_and_flags",
    ];

    /// <summary>Run 14 R6: the class pack_config block of the appliance packet.</summary>
    public const string ApplianceFileKey = "appliance_file";

    /// <summary>
    /// Run 13b R4 (HCF-40, spec 2.6): the site file packet of one site over a date range (entityId = the site; records.export at that site,
    /// reports.export not needed). Its sections hold the pack records of the record types the pack content's site_file block names per section.
    /// </summary>
    public const string SiteFile = "site_file";

    /// <summary>Run 13b R4 (HCF-40): the content key of the site file block (section code to record type codes; data).</summary>
    public const string SiteFileKey = "site_file";

    /// <summary>Run 13b R4 (HCF-40): the subject of the site file cover's required items (packet_required_items record_type).</summary>
    public const string SiteSubject = "site";

    /// <summary>Run 13b R4 (HCF-40, spec 2.6): the sections of the site file packet in order (code; the record types are data); audit_trail last, appended by the engine.</summary>
    public static readonly string[] SiteFileSections =
    [
        "plan", "plan_checklists", "agency_inspections", "agency_findings", "impairments", "life_safety_tests", "door_rounds", "door_exceptions", "editions_and_waivers",
        "outside_party_reports", "retention", "holds_and_flags",
        "food_calibration", "food_sanitation", "food_corrective_actions", "food_lubricants", "food_reviews", // Run 15 R8 (FDA-52, PD29): appended (closed list, additive)
    ];

    /// <summary>Run 13 R4 (FLT-50, FL22): the vehicle file packet of an asset whose class declares a vehicle_file (Safety-kind rights).</summary>
    public const string Vehicle = "vehicle";

    /// <summary>Run 13 R4 (FLT-50): the sections of the vehicle file packet in order (the last is the audit trail, added by <see cref="Sections"/>).</summary>
    public static readonly string[] VehicleSections =
        ["vehicle", "periodic_inspections", "inspector_evidence", "dvirs", "holds", "work_orders", "out_of_service_orders", "roadside_inspections", "bus_tests", "files_in_retention"];

    /// <summary>The five kinds R6 adds (F531: records.export at the record's site; reporting.packet.created at request, F916).</summary>
    public static readonly string[] SafetyKinds = ["procedure", "pack_record", "permit", "certification", "asset_safety", Vehicle, DataPackage, Appliance, "site_file", InspectionSet, Instrument]; // Run 15 R8 (FDA-52): instrument // Run 15 R3 (REC-36): inspection_set // Run 13b R4 (HCF-40): site_file // Run 14 R6: appliance // Run 13 R4 (FL22): vehicle; Run 14 R5: data_package

    /// <summary>The section of a packet that only incident viewers receive (absent, not blank, for everyone else).</summary>
    public const string Incidents = "incidents";

    public const string AuditTrail = "audit_trail";

    public static bool Supported(string? kind) => kind is not null && Kinds.Contains(kind, StringComparer.Ordinal);

    /// <summary>True for the five R6 kinds.</summary>
    public static bool IsSafetyKind(string? kind) => kind is not null && SafetyKinds.Contains(kind, StringComparer.Ordinal);

    /// <summary>The 422 packet_record_unsupported text naming every supported kind.</summary>
    public static string UnsupportedText() => "A record packet covers only these kinds: " + string.Join(", ", Kinds) + ".";

    /// <summary>
    /// The section codes of a packet of <paramref name="kind"/> in order. procedure: revisions, inspections, certificates, training,
    /// pinning_work_orders, lockout_records, incidents, audit_trail; every kind ends with audit_trail; incidents only when
    /// <paramref name="canViewIncidents"/>. An unsupported kind throws ArgumentException.
    /// </summary>
    public static IReadOnlyList<string> Sections(string kind, bool canViewIncidents)
    {
        string[] parts = kind switch
        {
            "procedure" => ["revisions", "inspections", "certificates", "training", "pinning_work_orders", "lockout_records", Incidents],
            "pack_record" => ["record", "entries", "addenda", "signatures", "links"],
            "permit" => ["permit", "post_sign_entries", "signatures", "linked_permits", "work_orders"],
            "certification" => ["certification", "inspection_records", "asset", "signatures"],
            "asset_safety" => ["asset", "procedures", "exception_claims", "inspections", "certifications", Incidents],
            Vehicle => VehicleSections,
            Appliance => ApplianceSections,
            SiteFile => SiteFileSections,
            Instrument => InstrumentSections, // Run 15 R8 (FDA-52)
            DataPackage => ["package"],
            InspectionSet => ["records", "signatures", "verify"], // Run 15 R3 (REC-36): records/*.json, signatures.csv, verify.json
            "work_order" or "asset" or "pm_schedule" => [],
            _ => throw new ArgumentException($"{kind} is not a supported packet kind", nameof(kind)),
        };
        return [.. parts.Where(p => canViewIncidents || p != Incidents), AuditTrail];
    }
}

/// <summary>A registered dashboard tile (manifest dashboard_tiles; S25).</summary>
public sealed record TileDefinition(string Code, string Label, string? RequiredVerb, string? Replaces);

public enum TileState
{
    Value,
    NotSetUp,
    Hidden,
}

/// <summary>The resolved tile: its state and the text shown (the number, or "Not set up"; empty when hidden).</summary>
public sealed record TileResolution(string Code, TileState State, string Text);

/// <summary>SAF-70 AC2/AC3 / F541: tile resolution. "Not set up" never looks like zero; a tile the user has no verb for is not shown.</summary>
public static class PackTileRules
{
    public const string NotSetUpText = "Not set up";

    /// <summary>The leaders' stopgap tile code the incident tile replaces for viewers of the type.</summary>
    public const string Stopgap = "safety_flagged_open";

    /// <summary>
    /// Hidden when <paramref name="tile"/> names a required verb the user lacks; NotSetUp when the pack is off, the source is not registered or
    /// <paramref name="value"/> is null; otherwise Value with the number (invariant culture; zero is "0").
    /// </summary>
    public static TileResolution Resolve(TileDefinition tile, bool packOn, bool sourceRegistered, long? value, IReadOnlySet<string> verbs)
    {
        ArgumentNullException.ThrowIfNull(tile);
        ArgumentNullException.ThrowIfNull(verbs);
        if (!MayView(tile, verbs)) return new TileResolution(tile.Code, TileState.Hidden, string.Empty);
        if (!packOn || !sourceRegistered || value is null) return new TileResolution(tile.Code, TileState.NotSetUp, NotSetUpText);
        return new TileResolution(tile.Code, TileState.Value, value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>A tile without a required verb is open to every viewer of the page; otherwise the user must hold the verb.</summary>
    public static bool MayView(TileDefinition tile, IReadOnlySet<string> verbs) =>
        tile.RequiredVerb is not { Length: > 0 } verb || verbs.Contains(verb);

    /// <summary>
    /// The codes shown in order: tiles the user may see; a tile that replaces another removes it only for a user who can view the replacing
    /// tile's record type (<paramref name="canViewIncidents"/>); a user who cannot keeps the replaced tile and never sees the replacing one.
    /// </summary>
    public static IReadOnlyList<string> Visible(IReadOnlyList<TileDefinition> page, IReadOnlySet<string> verbs, bool canViewIncidents)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(verbs);
        var shown = page.Where(t => MayView(t, verbs) && (t.Replaces is null || canViewIncidents)).ToList();
        var replaced = shown.Where(t => t.Replaces is not null).Select(t => t.Replaces!).ToHashSet(StringComparer.Ordinal);
        return [.. shown.Where(t => !replaced.Contains(t.Code)).Select(t => t.Code)];
    }
}

/// <summary>SAF-70 design: the pure parts of the four generic KPIs (the database parts honour site scope and IRecordVisibility).</summary>
public static class PackKpiRules
{
    /// <summary>pack.count_by_status: the number of statuses in <paramref name="wanted"/>.</summary>
    public static long CountByStatus(IEnumerable<string> statuses, IReadOnlySet<string> wanted)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        ArgumentNullException.ThrowIfNull(wanted);
        return statuses.LongCount(wanted.Contains);
    }

    /// <summary>
    /// pack.valid_through_due and pack.review_due: (overdue, dueSoon) as of the site-local <paramref name="today"/>: overdue = date before
    /// today; due soon = today to today + <paramref name="windowDays"/> inclusive; null dates are not counted.
    /// </summary>
    public static (long Overdue, long DueSoon) DueCounts(IEnumerable<DateOnly?> dates, DateOnly today, int windowDays)
    {
        ArgumentNullException.ThrowIfNull(dates);
        ArgumentOutOfRangeException.ThrowIfNegative(windowDays);
        var last = today.AddDays(windowDays);
        long overdue = 0, soon = 0;
        foreach (var d in dates)
        {
            if (d is not { } day) continue;
            if (day < today) overdue++;
            else if (day <= last) soon++;
        }

        return (overdue, soon);
    }

    /// <summary>assets.count_by_class_status: per class of <paramref name="classes"/> that has at least one asset, the count in <paramref name="status"/>.</summary>
    public static IReadOnlyDictionary<string, long> CountByClassStatus(IEnumerable<(string ClassCode, string Status)> assets, IReadOnlyList<string> classes, string status)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(classes);
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (cls, st) in assets)
        {
            if (!classes.Contains(cls, StringComparer.Ordinal)) continue;
            result.TryGetValue(cls, out var n);
            result[cls] = n + (string.Equals(st, status, StringComparison.Ordinal) ? 1 : 0);
        }

        return result;
    }
}

public enum FloorDecision
{
    Accepted,
    BelowFloor,
    AcknowledgmentRequired,
}

/// <summary>SAF-68 / S23 / F542: the retention floor, the acknowledged shorter setting (forward only) and the monotonic floor.</summary>
public static class RetentionFloorRules
{
    public const int ReasonMin = 10;
    public const int ReasonMax = 1000;

    /// <summary>
    /// A proposal at or above the floor is Accepted; below it without a valid reason (10 to 1000 characters after trimming) BelowFloor (422
    /// retention_below_floor); with a valid reason but no acknowledgment by a holder of retention.acknowledge_floor AcknowledgmentRequired (409);
    /// with both Accepted.
    /// </summary>
    public static FloorDecision Decide(int proposedMonths, int floorMonths, string? reason, bool acknowledgedByHolder)
    {
        if (proposedMonths >= floorMonths) return FloorDecision.Accepted;
        var r = reason?.Trim();
        if (r is null || r.Length is < ReasonMin or > ReasonMax) return FloorDecision.BelowFloor;
        return acknowledgedByHolder ? FloorDecision.Accepted : FloorDecision.AcknowledgmentRequired;
    }

    /// <summary>
    /// The retain-until date of a record anchored on the site-local <paramref name="anchor"/>: the acknowledged months apply only to anchors on
    /// or after the acknowledgment's approval date; earlier anchors keep the floor months (calendar months, end of month clamped).
    /// </summary>
    public static DateOnly RetainUntil(DateOnly anchor, int floorMonths, DateOnly? acknowledgedOn, int? acknowledgedMonths) =>
        acknowledgedOn is { } on && acknowledgedMonths is { } months && anchor >= on ? anchor.AddMonths(months) : anchor.AddMonths(floorMonths);

    /// <summary>A newer content version lowers the floor (refused retention_floor_lowered): both set and the new one smaller.</summary>
    public static bool Lowered(int? previousFloorMonths, int? newFloorMonths) =>
        previousFloorMonths is { } before && newFloorMonths is { } after && after < before;
}
