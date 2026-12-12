using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R6a helpers (closeout forward path: complete, verify, close, seal, cost snapshot, out of service: WOM-28, WOM-29,
/// WOM-20, WOM-47, MOB-24, WOM-18 AC1/3/4/5, WOM-03 AC2/3/5, WOM-41 AC2). Contract: Runs/Run3/work/dev_scratch/briefs/R6a_contract.md
/// (F90-F102, "API", "Tests") and FunctionalSpec_Wrenchwell_Closeout_v1 sections 2-13. Builds on WoQa, R3bQa, R4aQa, R4bQa, R5aQa.
/// Everything new is reached through HTTP or SQL text, so this project compiles before the round exists (red). Plain static methods.
///
/// Assumptions encoded (QA; the contract fixes routes, codes, events and tables but not every JSON name - the Developer rules at
/// Gate 3 if they differ; each assumption lives here once):
/// H1. Complete (WO12 + V1): POST /work-orders/{id}/closeout {finding nothing_found|found, whatWasDone, completionNote,
///     assetFailures: [{lineId, observedFailureId, causeId, mechanismId, failedComponentId, howDetectedId, remedyId,
///     observedFailureOtherText, causeOtherText, mechanismOtherText, failedComponentOtherText, howDetectedOtherText, remedyOtherText,
///     failureOccurredAt, failureTimeUnknown}], selfCertReason, signature, occurredAt, lateReason} with X-Client-Operation-Id answers
///     200 or 201 {closeout, order, missing}; a replay of the same operation id answers the same result and writes nothing twice.
///     Missing level data answers 409 or 422 with code wo_failure_required (failure fields only) or wo_closeout_missing, whose body
///     names each missing item (a "missing" array of {code or field, lineId?, message} or field "errors"); nothing is stored. A blank
///     finding is a 422 field error on "finding". "Other" text over 200 characters is a 422 field error whose key ends in "OtherText".
///     A self-certify completion without a reason is a 422 field error on "selfCertReason".
/// H2. The completer's signature rides in the closeout body: signature {meaning, credential, pin, secondFactor} (the R4b D1 factors;
///     a personal-device session at the simple level needs none). It is stored in app.signature with subject_type
///     work_order_closeout, subject_id = the closeout row id, signer_role completer (verifier for V2/V3). Meanings sent: "Completed",
///     "Verified".
/// H3. GET /work-orders/{id}/closeout answers {current: closeout view or null, rounds: [closeout views], level, failureRequired,
///     verificationMode (the predicted mode before completion, the stored one after), missing: [{code, field?, lineId?, message}],
///     threeTap (bool: the 3-tap path is offered), mayVerify (bool for the caller), verifyRefusal {code, reason} or null,
///     verifiers: [{userId, name, eligible, reason}] (who was considered; to verify/verify_remote holders)}. A closeout view carries
///     id, roundNo, level, finding, whatWasDone, verificationMode, verificationReason, state, completedBy, completedAt,
///     selfCertReason, exceptionKind, remoteMethod, remoteAt. Before completion "current" is null and no finding is pre-selected.
/// H4. Verify (V2): POST /work-orders/{id}/verify {signature, rowVersion} with X-Client-Operation-Id answers 200 with the order view
///     (status closed). Refusals: separation 403 wo_separation_of_duties with the reason in words ("reason" or "detail"); a missing
///     required qualification 403 wo_verifier_qualification naming the qualification type; no work_orders.verify 403; another
///     organization 404; an order not awaiting verification 409 (any code).
/// H5. Remote (V3): POST /work-orders/{id}/verify-remote {method (the code of a "Remote verification method" list value: phone,
///     video, message, in_person), at, reason, signature, rowVersion} answers 200 (order closed). Refused with 409 (any code) while
///     another eligible verifier exists at the order's site; the doer set answers 403 wo_separation_of_duties.
/// H6. Return (V4): POST /work-orders/{id}/return {reason, rowVersion} answers 200 (order in_progress); a blank reason is a 422 field
///     error on "reason". The completer gets notification type work_order_returned; the round's signatures are state superseded.
/// H7. Close (V5): POST /work-orders/{id}/close {rowVersion} answers 200 (order closed) for work_orders.close holders on a round in
///     state recorded or certified; awaiting verification answers 409 wo_verification_required; no close permission 403.
/// H8. Out of service (OS1): POST /work-orders/{id}/out-of-service {assetId, reasonId, occurredAt} with X-Client-Operation-Id answers
///     201 or 200; no reason 422 field "reasonId"; work_orders.execute on the order (else 403); org B 404. It writes one
///     app.asset_status_event row (to_status out_of_service, source out_of_service, work_order_id).
/// H9. Return to service (OS3, detail path): POST /work-orders/{id}/return-to-service {assetId, signature} answers 200; no signature
///     422 (any code); no work_orders.verify 403; a doer on a not-low-risk asset 403 or 409 wo_separation_of_duties. The in_service
///     event carries signoff_ref = the sign-off signature id (also at V2/V3 and at a low-risk self-certification).
/// H10. Gates (F101): an "open out_of_service episode" is the latest app.asset_status_event of the asset having source
///     out_of_service and to_status out_of_service. While open: POST /assets/{id}/status to in_service and the R5a order downtime
///     "up" (POST /work-orders/{id}/downtime down=false) answer 409 signoff_required whose body names the order number; the cancel
///     transition answers 409 wo_out_of_service_open.
/// H11. Cost (F96): GET /work-orders/{id}/cost answers {laborCost, partsCost (null), partsText "Not available", otherCost,
///     totalCost, currency "USD", entriesWithoutRate, incompleteCost, partsIncluded false, totalNote "Parts not included",
///     lines: [{timeEntryId, hours, rateSnapshotUsd, cost}], frozen (bool), frozenAt}; the numbers may be named *Usd. Without
///     work_orders.view_costs 403; another organization 404.
/// H12. Failure codes: GET /work-orders/failure-codes?assetClassId= answers {items} or an array of {id, kind, code, label,
///     assetClassId, active, system}; kinds observed_failure, cause, mechanism, failed_component, how_detected, remedy; the "other"
///     value of each kind has code "other". Admin: POST /admin/failure-codes {kind, code, label, assetClassId} 201 {id};
///     POST /admin/failure-codes/{id}/retire {reason} 200 (work_orders.administer).
/// H13. Level change (WOM-03 AC3): PATCH /work-orders/{id} {typeId, overrideReason, rowVersion}. Lowering the closeout level without
///     work_orders.override 403; without a reason 422 field "overrideReason" (or "reason"); with both 200 and closeout_level follows
///     the new type. Raising needs work_orders.edit only.
/// H14. Implicit start (F99): app.work_order_status_event gains implicit_start boolean; the started event written by the first
///     result or the closeout of an Approved/Planned/Scheduled order with nothing to acknowledge carries implicit_start true.
/// H15. Rule data (F90, F92, F97, F98): the organization's own approved version of rule set "workorders.closeout" with the keys
///     closeout.reopen_window_days (7), closeout.verifier_may_be_creator (false), closeout.low_risk_excluded_rank_max (1),
///     closeout.failure_fields_max (6). Tests set every key they rely on.
/// H16. Tables (contract): app.work_order_closeout (work_order_id, round_no, level, finding, what_was_done, verification_mode, state,
///     completed_by, self_cert_reason, completer_signature_id, verifier_user_id, verifier_signature_id, verified_at, remote_method_id
///     (the Database Engineer's M041 name; remote_method accepted), remote_at, return_reason, exception_kind, labor_cost, parts_cost, other_cost, total_cost, currency, incomplete_cost,
///     cost_frozen_at); app.work_order.sealed_regulated; app.work_order_asset failure columns observed_failure_id, cause_id,
///     mechanism_id, failed_component_id, how_detected_id, remedy_id and *_other_text; app.failure_code.
/// H17. Audit events are counted on the order id OR a closeout row of it OR a signature on such a row OR an asset status event of the
///     order OR an asset line of the order (the builder chooses the entity).
/// H18. Signers: a person signed in through the full enrolment flow on a personal device (R4bQa.PersonAsync) signs at the simple level
///     with no extra factor.
/// H19. F103 (Developer ruling): POST /transitions with "complete" answers 409 use_closeout; every earlier test's completion goes
///     through <see cref="CompleteViaCloseoutAsync"/> (disclosed test edits). The closeout answers 200 for those callers (WoQa.OkAsync).
///     The closeout view carries "signatureRequired" (absent = a signature is sent).
/// H20. Closeout settings (API gap 1): GET/PUT /work-orders/settings/closeout {reopenWindowDays, verifierMayBeCreator, failureFieldsMax,
///     lowRiskExcludedRankMax, rowVersion} (rowVersion of the organization's version, 0 while on the platform defaults). PUT needs
///     work_orders.administer (else 403); out of range (reopen 1-365, fields 1-6) is a 422 on that field. The save writes the
///     organization's rule data (rule set workorders.closeout, keys of H15) and an audit event whose new value names the setting
///     (action rules.* or workorders.*). The route has no id, so isolation is per organization (B sees and changes only its own).
/// H21. GET /work-orders/lookups carries remoteVerificationMethods [{valueId, code, label}].
/// H22. Each closeout round view (current and rounds[]) carries assetFailures [{lineId, &lt;kind&gt;Id, &lt;kind&gt;Label, &lt;kind&gt;OtherText for
///     observedFailure, cause, mechanism, failedComponent, howDetected, remedy; failureOccurredAt, failureTimeUnknown}] (empty for a
///     routine round) and completerSignature {signerName, meaning, signedAt} when one was recorded.
/// H23. GET /work-orders?view=awaiting_verification&amp;pageSize= answers the list page {items: [{id, ...}]} of Completed orders whose
///     current round is awaiting_verification, within the caller's sites.
/// H24. POST /work-orders/{id}/steps/nothing-found (R4aQa C8) on an Approved/Planned/Scheduled order the caller holds, with nothing to
///     acknowledge, performs WO9 first (started event, implicit_start true, from_status the old status) then stores the results; a
///     caller who does not hold it gets the existing refusal (403, 409 or 404) and nothing changes.
/// </summary>
public static class R6aQa
{
    public const string Base = WoQa.Base;
    public const string OpHeader = R4aQa.OpHeader;
    public const string FailureCodes = "/api/v1/work-orders/failure-codes";
    public const string AdminFailureCodes = "/api/v1/admin/failure-codes";

    public const string SeparationCode = "wo_separation_of_duties";
    public const string QualificationCode = "wo_verifier_qualification";
    public const string FailureRequiredCode = "wo_failure_required";
    public const string VerificationRequiredCode = "wo_verification_required";
    public const string CloseoutMissingCode = "wo_closeout_missing";
    public const string SignoffRequiredCode = "signoff_required";
    public const string OutOfServiceOpenCode = "wo_out_of_service_open";
    public const string UseCloseoutCode = "use_closeout";
    public const string SealedCode = "wo_sealed";

    public const string CloseoutRecorded = "workorders.closeout.recorded";
    public const string CloseoutVerified = "workorders.closeout.verified";
    public const string CloseoutVerifiedRemote = "workorders.closeout.verified_remote";
    public const string CloseoutReturned = "workorders.closeout.returned";
    public const string CloseoutSuperseded = "workorders.closeout.superseded";
    public const string CloseoutOutOfService = "workorders.closeout.out_of_service";
    public const string CloseoutReturnPending = "workorders.closeout.return_pending";
    public const string CloseoutReturnedToService = "workorders.closeout.returned_to_service";
    public const string WoCompleted = "workorders.workorder.completed";
    public const string WoClosed = "workorders.workorder.closed";
    public const string WoSealed = "workorders.workorder.sealed";
    public const string WoVerified = "workorders.workorder.verified";
    public const string WoVerificationRefused = "workorders.workorder.verification_refused";
    public const string WoFailureRecorded = "workorders.workorder.failure_recorded";
    public const string WoLevelOverridden = "workorders.workorder.level_overridden";
    public const string NoticeReturned = "work_order_returned";

    public const string RuleSet = "workorders.closeout";
    public const string KeyReopenWindow = "closeout.reopen_window_days";
    public const string KeyCreatorMayVerify = "closeout.verifier_may_be_creator";
    public const string KeyLowRiskRank = "closeout.low_risk_excluded_rank_max";
    public const string KeyFailureFieldsMax = "closeout.failure_fields_max";
    public const string RemoteMethodList = "Remote verification method";

    public const int OtherTextMax = 200;

    /// <summary>The required failure kinds (F97; mechanism optional).</summary>
    public static readonly string[] RequiredKinds = ["observed_failure", "cause", "failed_component", "how_detected", "remedy"];

    public static readonly string[] AllKinds = ["observed_failure", "cause", "mechanism", "failed_component", "how_detected", "remedy"];

    public static string Op() => Guid.CreateVersion7().ToString();

    // ------------------------------------------------------------------------------------------- people (H18)

    /// <summary>A person of a baseline role signed in on a personal device (R4b enrolment flow), as an <see cref="R3bQa.U"/>.</summary>
    public static async Task<R3bQa.U> SignerAsync(TestDatabase fx, WoQa.Ctx x, string role, string who, params Guid[] sites)
    {
        var p = await R4bQa.PersonAsync(fx, x, role, who, false, sites);
        return new R3bQa.U(p.Id, p.Client, p.Name, p.Email);
    }

    // ------------------------------------------------------------------------------------------- rule data (H15)

    /// <summary>The organization's own approved version of rule set workorders.closeout with every key (in force since yesterday).</summary>
    public static async Task CloseoutRulesAsync(TestDatabase fx, WoQa.Ctx x, bool creatorMayVerify = false, int lowRiskRankMax = 1, int reopenDays = 7, int failureFieldsMax = 6)
    {
        // Run 9 R3-FIX (disclosed amendment, register K619): setup dated from the org business date (time-of-day flake R9-F10)
        var yesterday = (await fx.TodayAsync(x.Org)).AddDays(-1);
        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, uuidv7(), @n, 1, 'QA organization closeout rule', @d, 'approved', @a, now(), @c, @c)
            """, ("o", x.Org), ("n", RuleSet), ("a", x.O.Admin2Id), ("c", x.O.Org.AdminId), ("d", yesterday));
        foreach (var (key, value, unit) in new (string, decimal, string)[]
                 {
                     (KeyReopenWindow, reopenDays, "days"), (KeyLowRiskRank, lowRiskRankMax, "rank"), (KeyFailureFieldsMax, failureFieldsMax, "fields"),
                 })
        {
            await fx.SuperExecAsync("""
                INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, unit, citation, effective_from, created_by, updated_by)
                SELECT @o, uuidv7(), s.id, @k, 'number', @v, @u, 'QA organization closeout rule', @d, @c, @c
                FROM rules.rule_set s WHERE s.org_id = @o AND s.name = @n
                """, ("o", x.Org), ("k", key), ("v", value), ("u", unit), ("c", x.O.Org.AdminId), ("n", RuleSet), ("d", yesterday));
        }

        await fx.SuperExecAsync("""
            INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_bool, citation, effective_from, created_by, updated_by)
            SELECT @o, uuidv7(), s.id, @k, 'bool', @v, 'QA organization closeout rule', @d, @c, @c
            FROM rules.rule_set s WHERE s.org_id = @o AND s.name = @n
            """, ("o", x.Org), ("k", KeyCreatorMayVerify), ("v", creatorMayVerify), ("c", x.O.Org.AdminId), ("n", RuleSet), ("d", yesterday));
    }

    // ------------------------------------------------------------------------------------------- assets by risk (F98)

    /// <summary>The id of the organization's default-scale criticality level of a rank (1 = highest consequence; provisioning seeds A/B/C).</summary>
    public static async Task<Guid> LevelOfRankAsync(TestDatabase fx, WoQa.Ctx x, short rank)
    {
        var found = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid?>(c, """
            SELECT l.id FROM app.criticality_level l JOIN app.criticality_scale s ON s.org_id = l.org_id AND s.id = l.scale_id
            WHERE s.is_default AND l.rank = @r LIMIT 1
            """, ("r", rank)));
        return found ?? await R4Assets.CriticalityAsync(fx, x.Org, rank == 1 ? "A" : rank == 2 ? "B" : "C", rank, "QA level");
    }

    /// <summary>A pump in Room 1 with the given safety flag and criticality level (warnings acknowledged).</summary>
    public static async Task<Guid> RiskAssetAsync(WoQa.Ctx x, string name, bool safety, Guid? criticality)
    {
        string[] ack =
        [
            Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.SimilarName, Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.DuplicateSerial,
            Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.NamingConvention, Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.ParentInOtherLocation,
        ];
        return await R4Assets.CreateAssetAsync(x.Admin, R4Assets.NewAsset(x.S.PumpClass, x.S.Room1, R4aQa.Unique(name), WoQa.Tag("R"), ack: ack, safety: safety, criticality: criticality));
    }

    /// <summary>A low-risk asset: no safety flag, criticality rank 3 (C).</summary>
    public static async Task<Guid> LowRiskAssetAsync(TestDatabase fx, WoQa.Ctx x, string name = "Low-risk fan") =>
        await RiskAssetAsync(x, name, false, await LevelOfRankAsync(fx, x, 3));

    /// <summary>A not-low-risk asset by criticality: no safety flag, criticality rank 1 (A).</summary>
    public static async Task<Guid> CriticalAssetAsync(TestDatabase fx, WoQa.Ctx x, string name = "Critical compressor") =>
        await RiskAssetAsync(x, name, false, await LevelOfRankAsync(fx, x, 1));

    // ------------------------------------------------------------------------------------------- orders

    /// <summary>An Approved order of a type on the assets, assigned to <paramref name="tec"/> (no start). plannedWork null = the type default.</summary>
    public static async Task<Guid> AssignedAsync(TestDatabase fx, WoQa.Ctx x, R3bQa.U tec, Guid type, Guid[] assets, bool? plannedWork = null, string title = "Replace seal on transfer pump 2",
        Guid? template = null)
    {
        var body = WoQa.NewWo(x, title: title, type: type, assets: assets, description: "Seal leaking at drive end");
        body["plannedWork"] = plannedWork;
        if (template is { } t) body = R4aQa.With(body, t);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved", body);
        await R3bQa.AssignOkAsync(x.Admin, wo, [tec.Id], ack: true, reason: "QA set-up");
        return wo;
    }

    /// <summary>As <see cref="AssignedAsync"/>, then started by the technician (In progress).</summary>
    public static async Task<Guid> InProgressAsync(TestDatabase fx, WoQa.Ctx x, R3bQa.U tec, Guid type, Guid[] assets, bool? plannedWork = null, string title = "Replace seal on transfer pump 2")
    {
        var wo = await AssignedAsync(fx, x, tec, type, assets, plannedWork, title);
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start as the technician");
        return wo;
    }

    /// <summary>A routine-level order (type routine PM) on the safety-critical asset, In progress: verification by a separate person applies (6.2 row 1).</summary>
    public static Task<Guid> SafetyInProgressAsync(TestDatabase fx, WoQa.Ctx x, R3bQa.U tec) => InProgressAsync(fx, x, tec, x.TypeRoutinePm, [x.SafetyAsset]);

    /// <summary>The safety-flagged order completed by <paramref name="tec"/> with the completer's signature (awaiting verification).</summary>
    public static async Task<Guid> SafetyCompletedAsync(TestDatabase fx, WoQa.Ctx x, R3bQa.U tec)
    {
        var wo = await SafetyInProgressAsync(fx, x, tec);
        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found"));
        return wo;
    }

    public static Task<HttpResponseMessage> WithOp(ApiClient c, string? op, Func<Task<HttpResponseMessage>> call) => R4aQa.WithOpAsync(c, op ?? Op(), call);

    public static async Task<JsonObject> OkOrCreatedAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"{what}: expected 200/201, got {(int)res.StatusCode}: {text}");
        return string.IsNullOrWhiteSpace(text) ? [] : (JsonNode.Parse(text) as JsonObject)!;
    }

    // ------------------------------------------------------------------------------------------- closeout (H1-H3)

    public static object Sig(string meaning = "Completed") =>
        new { meaning, credential = (string?)null, pin = (string?)null, secondFactor = (string?)null };

    public static Dictionary<string, object?> Closeout(string? finding = "found", string? whatWasDone = "Replaced the drive end seal; leak test passed at 6 bar", object[]? failures = null,
        string? selfCertReason = null, bool sign = true, string? completionNote = null, DateTimeOffset? occurredAt = null, string? lateReason = null) => new()
    {
        ["finding"] = finding,
        ["whatWasDone"] = whatWasDone,
        ["completionNote"] = completionNote,
        ["assetFailures"] = failures ?? [],
        ["selfCertReason"] = selfCertReason,
        ["signature"] = sign ? Sig() : null,
        ["occurredAt"] = occurredAt,
        ["lateReason"] = lateReason,
    };

    public static Task<HttpResponseMessage> CompleteAsync(ApiClient c, Guid wo, Dictionary<string, object?> body, string? op = null) =>
        WithOp(c, op, () => c.PostAsync($"{Base}/{wo}/closeout", body));

    public static async Task<JsonObject> CompleteOkAsync(ApiClient c, Guid wo, Dictionary<string, object?> body, string? op = null) =>
        await OkOrCreatedAsync(await CompleteAsync(c, wo, body, op), "complete (closeout)");

    /// <summary>
    /// F103 (the old POST /transitions complete answers 409 use_closeout): the closeout body every earlier round's completion now
    /// sends. The finding is the explicit <paramref name="finding"/> (default nothing_found; tests whose subject is the finding pass
    /// their own). When the caller's closeout view says failure data is required, each asset line gets the first active generic code
    /// of every required kind with failureTimeUnknown true; what was done is sent above the routine level; the completer's simple
    /// signature is sent unless the view says none is needed. Built once so a replay can send the identical body.
    /// </summary>
    public static async Task<Dictionary<string, object?>> CloseoutBodyForAsync(ApiClient c, Guid wo, string finding = "nothing_found", DateTimeOffset? occurredAt = null,
        string? lateReason = null)
    {
        var res = await CloseoutViewAsync(c, wo);
        var view = res.StatusCode == HttpStatusCode.OK ? JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject : null;
        var failures = new List<object>();
        if (view is not null && ((bool?)view["failureRequired"] ?? false))
        {
            var picks = await PicksAsync(c, null);
            var order = await WoQa.ViewAsync(c, wo);
            foreach (var line in R5aQa.Lines(order)) failures.Add(Failure(Guid.Parse((string)line["lineId"]!), picks));
        }

        var level = (string?)view?["level"];
        var body = Closeout(finding, whatWasDone: level is null or "routine" ? null : "Work done as planned", failures: [.. failures],
            sign: !((bool?)view?["signatureRequired"] == false), occurredAt: occurredAt, lateReason: lateReason);
        return body;
    }

    /// <summary>F103: completes through POST /closeout with <see cref="CloseoutBodyForAsync"/> (the one completion helper of the earlier rounds' tests).</summary>
    public static async Task<HttpResponseMessage> CompleteViaCloseoutAsync(ApiClient c, Guid wo, string finding = "nothing_found", DateTimeOffset? occurredAt = null, string? lateReason = null,
        string? op = null) =>
        await CompleteAsync(c, wo, await CloseoutBodyForAsync(c, wo, finding, occurredAt, lateReason), op);

    public static Task<HttpResponseMessage> CloseoutViewAsync(ApiClient c, Guid wo) => c.GetAsync($"{Base}/{wo}/closeout");

    public static async Task<JsonObject> CloseoutOkAsync(ApiClient c, Guid wo) => await WoQa.OkAsync(await CloseoutViewAsync(c, wo), "GET closeout");

    /// <summary>A refusal of a complete for missing data (H1): 409 or 422 with one of the codes, whose body names every item (case-insensitive words).</summary>
    public static async Task<string> RefusedMissingAsync(HttpResponseMessage res, string what, string[] codes, params string[] mustName)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.Conflict or (HttpStatusCode)422, $"{what}: expected 409/422, got {(int)res.StatusCode}: {text}");
        var json = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject;
        var code = (string?)json?["code"];
        Assert.True(code is not null && codes.Contains(code), $"{what}: expected a code in [{string.Join(", ", codes)}]: {text}");
        foreach (var word in mustName) Assert.True(text.Contains(word, StringComparison.OrdinalIgnoreCase), $"{what}: the refusal names '{word}': {text}");
        return text;
    }

    /// <summary>The "missing" list of a closeout view or refusal as one text (codes, fields and messages).</summary>
    public static string MissingText(JsonNode? node) => node?["missing"]?.ToJsonString() ?? string.Empty;

    /// <summary>The current closeout view of GET /closeout (H3; "current" or the root when the root is the view).</summary>
    public static JsonObject? Current(JsonObject view) => view["current"] as JsonObject ?? (view["roundNo"] is not null ? view : null);

    // ------------------------------------------------------------------------------------------- failure data (H12)

    public static async Task<JsonObject[]> FailureCodesAsync(ApiClient c, Guid? assetClass)
    {
        var res = await c.GetAsync(FailureCodes + (assetClass is { } a ? $"?assetClassId={a}" : string.Empty));
        return R5aQa.Items(await R5aQa.OkNodeAsync(res, "GET failure codes"));
    }

    public sealed record Picks(Dictionary<string, Guid> First, Dictionary<string, Guid> Other);

    /// <summary>For each kind, the first active non-"other" code and the "other" code offered for the class.</summary>
    public static async Task<Picks> PicksAsync(ApiClient c, Guid? assetClass)
    {
        var codes = (await FailureCodesAsync(c, assetClass)).Where(v => (bool?)v["active"] ?? true).ToList();
        var first = new Dictionary<string, Guid>();
        var other = new Dictionary<string, Guid>();
        foreach (var kind in AllKinds)
        {
            var ofKind = codes.Where(v => (string?)v["kind"] == kind).ToList();
            var o = ofKind.FirstOrDefault(v => (string?)v["code"] == "other");
            var f = ofKind.FirstOrDefault(v => (string?)v["code"] != "other");
            if (o is not null) other[kind] = WoQa.Id(o);
            if (f is not null) first[kind] = WoQa.Id(f);
        }

        return new Picks(first, other);
    }

    private static readonly Dictionary<string, string> Prop = new()
    {
        ["observed_failure"] = "observedFailure", ["cause"] = "cause", ["mechanism"] = "mechanism", ["failed_component"] = "failedComponent",
        ["how_detected"] = "howDetected", ["remedy"] = "remedy",
    };

    /// <summary>One asset line's failure data: the given kinds from <paramref name="p"/> (others null); "other" text per kind when given.</summary>
    public static Dictionary<string, object?> Failure(Guid line, Picks p, string[]? kinds = null, Dictionary<string, string>? otherText = null, DateTimeOffset? occurredAt = null,
        bool timeUnknown = true)
    {
        var d = new Dictionary<string, object?> { ["lineId"] = line, ["failureOccurredAt"] = occurredAt, ["failureTimeUnknown"] = occurredAt is null && timeUnknown };
        foreach (var kind in AllKinds)
        {
            Guid? id = null;
            if ((kinds ?? RequiredKinds).Contains(kind)) id = otherText?.ContainsKey(kind) == true ? p.Other[kind] : p.First[kind];
            d[Prop[kind] + "Id"] = id;
            d[Prop[kind] + "OtherText"] = otherText?.GetValueOrDefault(kind);
        }

        return d;
    }

    /// <summary>"observed|cause|mechanism|component|detected|remedy" ids set (true/false) and the other texts of a line row.</summary>
    public static Task<JsonObject> LineRowAsync(TestDatabase fx, Guid org, Guid line) => RowAsync(fx, org, "SELECT to_jsonb(a)::text FROM app.work_order_asset a WHERE id = @id", line);

    public static async Task<JsonObject> RowAsync(TestDatabase fx, Guid org, string sql, Guid id)
    {
        var text = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, sql, ("id", id)));
        return text is null ? [] : (JsonNode.Parse(text) as JsonObject)!;
    }

    // ------------------------------------------------------------------------------------------- verify, remote, return, close (H4-H7)

    public static async Task<HttpResponseMessage> VerifyAsync(ApiClient c, Guid wo, string meaning = "Verified", ApiClient? rvFrom = null, string? op = null)
    {
        var rv = await R3bQa.RvAsync(rvFrom ?? c, wo);
        return await WithOp(c, op, () => c.PostAsync($"{Base}/{wo}/verify", new { signature = Sig(meaning), rowVersion = rv }));
    }

    public static async Task<JsonObject> VerifyOkAsync(ApiClient c, Guid wo) => await WoQa.OkAsync(await VerifyAsync(c, wo), "verify and close");

    public static async Task<HttpResponseMessage> VerifyRemoteAsync(ApiClient c, Guid wo, string? method = "phone", string? reason = "One-person night shift; the on-call supervisor reviewed by phone",
        ApiClient? rvFrom = null, string? op = null)
    {
        var rv = await R3bQa.RvAsync(rvFrom ?? c, wo);
        return await WithOp(c, op, () => c.PostAsync($"{Base}/{wo}/verify-remote",
            new { method, at = DateTimeOffset.UtcNow.AddMinutes(-2), reason, signature = Sig("Verified"), rowVersion = rv }));
    }

    public static async Task<HttpResponseMessage> ReturnAsync(ApiClient c, Guid wo, string? reason = "Leak test not recorded; redo it", ApiClient? rvFrom = null) =>
        await c.PostAsync($"{Base}/{wo}/return", new { reason, rowVersion = await R3bQa.RvAsync(rvFrom ?? c, wo) });

    public static async Task<HttpResponseMessage> CloseAsync(ApiClient c, Guid wo, ApiClient? rvFrom = null) =>
        await c.PostAsync($"{Base}/{wo}/close", new { rowVersion = await R3bQa.RvAsync(rvFrom ?? c, wo) });

    // ------------------------------------------------------------------------------------------- out of service (H8-H10)

    public static Task<HttpResponseMessage> OutOfServiceAsync(ApiClient c, Guid wo, Guid asset, Guid? reasonId, string? op = null) =>
        WithOp(c, op, () => c.PostAsync($"{Base}/{wo}/out-of-service", new { assetId = asset, reasonId, occurredAt = (DateTimeOffset?)null }));

    public static async Task OutOfServiceOkAsync(TestDatabase fx, WoQa.Ctx x, ApiClient c, Guid wo, Guid asset) =>
        await OkOrCreatedAsync(await OutOfServiceAsync(c, wo, asset, await R5aQa.ReasonAsync(fx, x.Org)), "take out of service");

    public static Task<HttpResponseMessage> ReturnToServiceAsync(ApiClient c, Guid wo, Guid asset, bool sign = true) =>
        c.PostAsync($"{Base}/{wo}/return-to-service", new { assetId = asset, signature = sign ? Sig("Returned to service") : null });

    /// <summary>Asset status events of the order with source out_of_service.</summary>
    public static Task<long> OosEventsAsync(TestDatabase fx, Guid org, Guid wo, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @a AND work_order_id = @w AND source = 'out_of_service'", ("a", asset), ("w", wo));

    /// <summary>The asset's newest status event as JSON (to_status, source, work_order_id, signoff_ref ...).</summary>
    public static Task<JsonObject> LastAssetEventAsync(TestDatabase fx, Guid org, Guid asset) =>
        RowAsync(fx, org, "SELECT to_jsonb(e)::text FROM app.asset_status_event e WHERE asset_id = @id ORDER BY effective_at DESC, created_at DESC, id DESC LIMIT 1", asset);

    public static async Task<string> AssetStatusAsync(WoQa.Ctx x, Guid asset) => (string)(await R4Assets.DetailAsync(x.Admin, asset))["status"]!;

    // ------------------------------------------------------------------------------------------- cost (H11)

    public static Task<HttpResponseMessage> CostViewAsync(ApiClient c, Guid wo) => c.GetAsync($"{Base}/{wo}/cost");

    public static async Task<JsonObject> CostAsync(ApiClient c, Guid wo) => await WoQa.OkAsync(await CostViewAsync(c, wo), "GET cost");

    /// <summary>The first present number among the names (null when every one is absent or null).</summary>
    public static decimal? Num(JsonObject o, params string[] names)
    {
        foreach (var n in names)
        {
            if (o[n] is JsonValue v && v.TryGetValue<decimal>(out var d)) return d;
        }

        return null;
    }

    public static bool Present(JsonObject o, params string[] names) => names.Any(o.ContainsKey);

    /// <summary>A labor rate for a baseline role effective a year back (rate admin is R6b; set up in SQL as the R5a isolation tests do).</summary>
    public static async Task LaborRateAsync(TestDatabase fx, WoQa.Ctx x, string baselineRole, decimal ratePerHour)
    {
        var role = await fx.RoleIdAsync(x.Org, baselineRole);
        await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, """
            INSERT INTO app.labor_rate (org_id, id, role_id, rate_per_hour_usd, effective_from, created_by, updated_by)
            VALUES (@o, uuidv7(), @r, @v, current_date - 365, @a, @a)
            """, ("o", x.Org), ("r", role), ("v", ratePerHour), ("a", x.O.Org.AdminId)), commit: true);
    }

    // ------------------------------------------------------------------------------------------- database reads (H16, H17)

    /// <summary>The newest closeout round of the order as JSON (empty when none).</summary>
    public static Task<JsonObject> CloseoutRowAsync(TestDatabase fx, Guid org, Guid wo) =>
        RowAsync(fx, org, "SELECT to_jsonb(c)::text FROM app.work_order_closeout c WHERE work_order_id = @id ORDER BY round_no DESC LIMIT 1", wo);

    public static Task<long> CloseoutRowsAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_closeout WHERE work_order_id = @w", ("w", wo));

    public static Task<JsonObject> OrderRowAsync(TestDatabase fx, Guid org, Guid wo) => RowAsync(fx, org, "SELECT to_jsonb(w)::text FROM app.work_order w WHERE id = @id", wo);

    /// <summary>Signatures on the order's closeout rows (optionally of one signer role and state).</summary>
    public static Task<long> CloseoutSignaturesAsync(TestDatabase fx, Guid org, Guid wo, string? signerRole = null, string? state = null) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.signature WHERE subject_type = 'work_order_closeout'
            AND subject_id IN (SELECT id FROM app.work_order_closeout WHERE work_order_id = @w)
            AND (@r::text IS NULL OR signer_role = @r) AND (@s::text IS NULL OR state = @s)
            """, ("w", wo), ("r", signerRole), ("s", state));

    public static Task<Guid?> SignatureIdAsync(TestDatabase fx, Guid org, Guid wo, string signerRole) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid?>(c, """
            SELECT id FROM app.signature WHERE subject_type = 'work_order_closeout' AND signer_role = @r
            AND subject_id IN (SELECT id FROM app.work_order_closeout WHERE work_order_id = @w) ORDER BY signed_at DESC LIMIT 1
            """, ("w", wo), ("r", signerRole)));

    private const string OnOrder = """
        entity_id = @w
        OR entity_id IN (SELECT id FROM app.work_order_closeout WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.signature WHERE subject_type = 'work_order_closeout' AND subject_id IN (SELECT id FROM app.work_order_closeout WHERE work_order_id = @w))
        OR entity_id IN (SELECT id FROM app.asset_status_event WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.work_order_asset WHERE work_order_id = @w)
        """;

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.CountAsync(org, $"SELECT count(*) FROM audit.audit_event WHERE action = @a AND ({OnOrder})", ("a", action), ("w", wo));

    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"""
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') || ' ' || coalesce(actor_id::text, ''), ' | '), '')
            FROM audit.audit_event WHERE action = @a AND ({OnOrder})
            """, ("a", action), ("w", wo)));

    /// <summary>The actor of the newest audit event of an action on the order (H17).</summary>
    public static Task<Guid?> AuditActorAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid?>(c, $"SELECT actor_id FROM audit.audit_event WHERE action = @a AND ({OnOrder}) ORDER BY seq DESC LIMIT 1", ("a", action), ("w", wo)));

    public static async Task<string> BodyAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();
}
