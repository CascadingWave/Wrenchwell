using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R4a helpers (checklist templates and versions, steps copied onto work orders, step recording, failed-step
/// follow-up, inspection records, work order templates: WOM-13, WOM-14, WOM-48, WOM-01 template path). Contract:
/// Runs/Run3/work/dev_scratch/briefs/R4a_contract.md (F54-F60, API, events) and FunctionalSpec_Wrenchwell_Checklists_v1
/// sections 4, 5, 6, 7, 9, 12. Everything new is reached through HTTP or SQL text, so this project compiles before the round
/// exists (red). Plain static methods (no extension methods) so no name collides with the R1-R3 helpers of this namespace.
///
/// Assumptions encoded (QA; the contract fixes routes, tables, codes and events but not every JSON name - the Developer rules
/// at Gate 3 if they differ; each assumption lives here once):
/// C1. Template create: POST /checklists/templates {id?, name, kind checklist|inspection, description, producesInspectionRecord?,
///     attachments: [{targetKind work_order_type|asset_class|asset, targetId, autoAttach}]} answers 201 with the template view;
///     version 1 is a draft. GET /checklists/templates/{id} answers {id, name, kind, status, currentVersionId, rowVersion,
///     versions: [{id, versionNo, state}]}. GET /checklists/templates answers {items: [...]} (or a bare array).
/// C2. Version: GET /checklists/templates/{id}/versions/{versionId} answers {id, versionNo, state, rowVersion, steps, safetyItems};
///     PUT the same route {changeNote, steps, safetyItems, rowVersion} while draft. A step definition carries the spec 4.1 fields
///     in camelCase: stepType, label, helpText, required, beforeStart, blockMode, repeatPerAsset, unitValueId (Meter unit list),
///     minValue, maxValue, meterId, maxLength, minCount, allowBeforeAfter, meaning, signerRole, choices [{value, label, fails}],
///     onFail none|follow_up|notify|follow_up_and_notify, notifyRoleIds, notifyUserIds, offerOutOfService, sequence.
///     A safety item: {kind hazard|ppe|permit|loto, text, ppeValueId, permitTemplateId, documentRevisionId, required}.
/// C3. Lifecycle: POST .../versions/{versionId}/draft (TV1, 201 the new draft {id, ...}), .../publish {rowVersion} (TV3, 200),
///     .../abandon {reason, rowVersion} (TV4, 200); POST /checklists/templates/{id}/withdraw {reason, rowVersion} (TV5, 200).
///     A publish refused by validation answers 422 whose body names the offending step; a second open draft and any change to a
///     published or abandoned version answer 409; a stale row version 412.
/// C4. Work order create accepts checklistTemplateIds[] and workOrderTemplateId. GET /work-orders/lookups?typeId=&assetIds=..
///     gains workOrderTemplates [{id, name, ...}] and checklistCandidates [{templateId (or id), name, autoAttach}].
/// C5. Steps: GET /work-orders/{id}/steps answers {progress: {done, total}, groups: [{workOrderAssetId, assetId, steps: [...]}]};
///     a step view carries id, sequence, stepType, label, required, result, valueText, valueNumber, unit, outOfTolerance,
///     choiceValue, note, skipReason, followUpWorkOrderId, sourceVersionId, sourceStepId, rowVersion.
/// C6. Record (ST1/ST2/ST3/ST5): PUT /work-orders/{id}/steps/{stepId} {result passed|failed|done|skipped|not_applicable, value
///     (the typed text of a number or text step), choiceValue, photoIds, note, skipReason, occurredAt, lateReason, rowVersion}
///     with X-Client-Operation-Id; 200 answers the step view. Field errors are 422 (the existing "errors" shape). A signature
///     step answers 409 signature_required; after Completed 409 step_locked.
/// C7. Photos: POST /work-orders/{id}/steps/{stepId}/photos (multipart "file") answers 201 {id}; HEIC/WebP is refused (415 or
///     422) with the D6 message.
/// C8. Nothing found (ST4): POST /work-orders/{id}/steps/nothing-found {workOrderAssetId (null = every line)} answers 200; a
///     scope with a required number/photo/signature step still empty answers 409 naming the missing steps.
/// C9. Follow-up (ST6, F57): POST /work-orders/{id}/steps/{stepId}/follow-up {otherStepIds, createNew} with
///     X-Client-Operation-Id answers 201 (or 200 on a replay or the second call for the same step) with the child order view
///     ({id} or {workOrderId}). An open follow-up for the same asset and source step definition from another order answers 409
///     follow_up_exists carrying existingWorkOrderId unless createNew is true.
/// C10. Completion (WO12) with a required step lacking a result answers 409 whose body names the step (inspection templates:
///     inspection_incomplete, per F58). The inspection record's occurred_at is the complete transition's occurredAt (or now).
/// C11. Inspection records: GET /work-orders/{id}/inspection-records answers an array (or {items}); GET
///     /work-orders/{id}/inspection-records/{recordId} answers {id, occurredAt, recordedAt, inspectorName, equipmentIdentifier,
///     description, result pass|fail|flagged, state recorded|superseded, supersededBy, readings: [{label, valueText, valueNumber,
///     unit, toleranceMin, toleranceMax, inTolerance}]}.
/// C12. Work order templates: POST /checklists/work-order-templates {name, title, description, typeId, priorityId, assetClassId,
///     estimatedHours, checklistTemplateId, requiredQualificationTypeIds, plannedWork} 201 {id}; GET /{id}; PUT /{id};
///     POST /{id}/retire {reason, rowVersion}. Permit templates: POST /checklists/permit-templates {name, legallyRequired,
///     validityHours, requiresNumber, active} 201 {id}.
/// C13. Audit events of the round are counted on the record's own id OR on the owning order/template id (the builder chooses the
///     entity). Notifications: work_order_follow_up_created (F57) and checklist_step_failed (spec 7.5) to the named people.
/// C14. The return (WO13) is not built in R4a; a second completion after the order is put back In progress (simulated in SQL as
///     the return's status change) supersedes the first record (IN2).
/// </summary>
public static class R4aQa
{
    public const string Base = WoQa.Base;
    public const string Templates = "/api/v1/checklists/templates";
    public const string PermitTemplates = "/api/v1/checklists/permit-templates";
    public const string WoTemplates = "/api/v1/checklists/work-order-templates";
    public const string OpHeader = "X-Client-Operation-Id";
    public const string PhotoMessage = "Photos must be JPEG or PNG. Set the phone camera to Most Compatible.";

    public static string Unique(string name) => $"{name} {Guid.NewGuid().ToString("N")[..6]}";

    // ------------------------------------------------------------------------------------------- definitions (C1, C2)

    public static Dictionary<string, object?> Step(string type, string label, bool required = true, Guid? unit = null, decimal? min = null, decimal? max = null,
        Guid? meter = null, int? maxLength = null, int? minCount = null, object[]? choices = null, string? meaning = null, string onFail = "none",
        Guid[]? notifyRoles = null, Guid[]? notifyUsers = null, bool repeatPerAsset = false, bool beforeStart = false, string? blockMode = null,
        string? helpText = null, bool offerOutOfService = false) => new()
    {
        ["id"] = null,
        ["sequence"] = null,
        ["stepType"] = type,
        ["label"] = label,
        ["helpText"] = helpText,
        ["required"] = required,
        ["beforeStart"] = beforeStart,
        ["blockMode"] = blockMode,
        ["repeatPerAsset"] = repeatPerAsset,
        ["unitValueId"] = unit,
        ["minValue"] = min,
        ["maxValue"] = max,
        ["meterId"] = meter,
        ["maxLength"] = maxLength,
        ["minCount"] = minCount,
        ["allowBeforeAfter"] = false,
        ["meaning"] = meaning,
        ["signerRole"] = null,
        ["choices"] = choices,
        ["onFail"] = onFail,
        ["notifyRoleIds"] = notifyRoles ?? [],
        ["notifyUserIds"] = notifyUsers ?? [],
        ["offerOutOfService"] = offerOutOfService,
    };

    public static object Choice(string value, string label, bool fails = false) => new { value, label, fails };

    public static object Safety(string kind, string text, Guid? revision = null, Guid? permitTemplate = null, Guid? ppe = null, bool required = true) =>
        new { kind, text, ppeValueId = ppe, permitTemplateId = permitTemplate, documentRevisionId = revision, required };

    public static object Attach(string targetKind, Guid targetId, bool autoAttach) => new { targetKind, targetId, autoAttach };

    public static object NewTemplate(string name, string kind = "checklist", bool? producesInspectionRecord = null, object[]? attachments = null, string? description = null) =>
        new { id = (Guid?)null, name, kind, description = description ?? "QA template", producesInspectionRecord, attachments = attachments ?? [] };

    // ------------------------------------------------------------------------------------------- template calls (C1-C3)

    public static Task<HttpResponseMessage> CreateTemplateAsync(ApiClient c, object body) => c.PostAsync(Templates, body);

    public static async Task<JsonObject> TemplateAsync(ApiClient c, Guid template) => await WoQa.OkAsync(await c.GetAsync($"{Templates}/{template}"), "GET template");

    public static JsonObject[] Versions(JsonObject template) => template["versions"] is JsonArray a ? [.. a.Select(n => n!.AsObject())] : [];

    public static Guid DraftId(JsonObject template) => WoQa.Id(Versions(template).Single(v => (string?)v["state"] == "draft"));

    public static async Task<JsonObject> VersionAsync(ApiClient c, Guid template, Guid version) =>
        await WoQa.OkAsync(await c.GetAsync($"{Templates}/{template}/versions/{version}"), "GET version");

    public static async Task<int> VersionRvAsync(ApiClient c, Guid template, Guid version) => WoQa.Rv(await VersionAsync(c, template, version));

    public static async Task<HttpResponseMessage> PutVersionAsync(ApiClient c, Guid template, Guid version, IEnumerable<Dictionary<string, object?>> steps,
        object[]? safety = null, int? rowVersion = null, string changeNote = "QA edit", ApiClient? rvFrom = null)
    {
        var list = steps.ToList();
        for (var i = 0; i < list.Count; i++) list[i]["sequence"] ??= i + 1;
        var rv = rowVersion ?? await VersionRvAsync(rvFrom ?? c, template, version);
        return await c.PutAsync($"{Templates}/{template}/versions/{version}", new { changeNote, steps = list, safetyItems = safety ?? [], rowVersion = rv });
    }

    public static async Task<HttpResponseMessage> PublishAsync(ApiClient c, Guid template, Guid version, ApiClient? rvFrom = null) =>
        await c.PostAsync($"{Templates}/{template}/versions/{version}/publish", new { rowVersion = await VersionRvAsync(rvFrom ?? c, template, version) });

    public static Task<HttpResponseMessage> NewDraftAsync(ApiClient c, Guid template, Guid fromVersion) =>
        c.PostAsync($"{Templates}/{template}/versions/{fromVersion}/draft", new { changeNote = "QA new version" });

    public static async Task<HttpResponseMessage> AbandonAsync(ApiClient c, Guid template, Guid version, string? reason = "Not needed") =>
        await c.PostAsync($"{Templates}/{template}/versions/{version}/abandon", new { reason, rowVersion = await VersionRvAsync(c, template, version) });

    public static async Task<HttpResponseMessage> WithdrawAsync(ApiClient c, Guid template, string? reason = "Replaced by a new procedure", ApiClient? rvFrom = null) =>
        await c.PostAsync($"{Templates}/{template}/withdraw", new { reason, rowVersion = WoQa.Rv(await TemplateAsync(rvFrom ?? c, template)) });

    /// <summary>A draft template with its steps saved (version 1, draft); returns template and version ids.</summary>
    public static async Task<(Guid Template, Guid Version)> DraftAsync(ApiClient c, string name, IEnumerable<Dictionary<string, object?>> steps, string kind = "checklist",
        bool? producesInspectionRecord = null, object[]? attachments = null, object[]? safety = null)
    {
        var created = await R3.CreatedJsonAsync(await CreateTemplateAsync(c, NewTemplate(name, kind, producesInspectionRecord, attachments)));
        var id = WoQa.Id(created);
        var version = DraftId(await TemplateAsync(c, id));
        await WoQa.OkAsync(await PutVersionAsync(c, id, version, steps, safety), "PUT version steps");
        return (id, version);
    }

    /// <summary>A published template (version 1) made by <paramref name="c"/> (needs checklists.create and checklists.approve).</summary>
    public static async Task<(Guid Template, Guid Version)> PublishedAsync(ApiClient c, string name, IEnumerable<Dictionary<string, object?>> steps, string kind = "checklist",
        bool? producesInspectionRecord = null, object[]? attachments = null, object[]? safety = null)
    {
        var (t, v) = await DraftAsync(c, name, steps, kind, producesInspectionRecord, attachments, safety);
        await WoQa.OkAsync(await PublishAsync(c, t, v), "publish");
        return (t, v);
    }

    /// <summary>A new published version made from the current one with the given steps; returns the new version id.</summary>
    public static async Task<Guid> RepublishAsync(ApiClient c, Guid template, Guid from, IEnumerable<Dictionary<string, object?>> steps)
    {
        var draft = WoQa.Id(await R3.CreatedJsonAsync(await NewDraftAsync(c, template, from)));
        await WoQa.OkAsync(await PutVersionAsync(c, template, draft, steps), "PUT new version steps");
        await WoQa.OkAsync(await PublishAsync(c, template, draft), "publish new version");
        return draft;
    }

    // ------------------------------------------------------------------------------------------- orders with checklists (C4, C5)

    public static Dictionary<string, object?> With(Dictionary<string, object?> body, params Guid[] templates)
    {
        body["checklistTemplateIds"] = templates;
        return body;
    }

    public static async Task<JsonObject> LookupsAsync(ApiClient c, Guid? typeId = null, params Guid[] assets)
    {
        var q = new List<string>();
        if (typeId is { } t) q.Add($"typeId={t}");
        q.AddRange(assets.Select(a => $"assetIds={a}"));
        return await WoQa.OkAsync(await c.GetAsync($"{Base}/lookups" + (q.Count > 0 ? "?" + string.Join("&", q) : string.Empty)), "GET lookups");
    }

    public static Guid[] Candidates(JsonObject lookups) =>
        lookups["checklistCandidates"] is JsonArray a ? [.. a.Select(n => Guid.Parse((string?)n!["templateId"] ?? (string)n["id"]!))] : [];

    public static Guid[] WoTemplateIds(JsonObject lookups) =>
        lookups["workOrderTemplates"] is JsonArray a ? [.. a.Select(n => WoQa.Id(n!.AsObject()))] : [];

    public static async Task<JsonObject> StepsViewAsync(ApiClient c, Guid wo) => await WoQa.OkAsync(await c.GetAsync($"{Base}/{wo}/steps"), "GET steps");

    /// <summary>Every step of a steps view, in group then sequence order.</summary>
    public static JsonObject[] Flatten(JsonObject view)
    {
        if (view["groups"] is JsonArray groups)
        {
            return [.. groups.SelectMany(g => g!["steps"] is JsonArray s ? s.Select(n => n!.AsObject()) : [])];
        }

        return view["steps"] is JsonArray steps ? [.. steps.Select(n => n!.AsObject())] : [];
    }

    public static async Task<JsonObject[]> StepsAsync(ApiClient c, Guid wo) => Flatten(await StepsViewAsync(c, wo));

    public static async Task<JsonObject> StepAsync(ApiClient c, Guid wo, string label, Guid? line = null)
    {
        var all = await StepsAsync(c, wo);
        var hits = all.Where(s => (string?)s["label"] == label && (line is null || (string?)s["workOrderAssetId"] == line.ToString())).ToList();
        Assert.True(hits.Count == 1, $"one step '{label}' (line {line}) expected, found {hits.Count}: {string.Join(", ", all.Select(s => (string?)s["label"]))}");
        return hits[0];
    }

    public static async Task<Guid> StepIdAsync(ApiClient c, Guid wo, string label, Guid? line = null) => WoQa.Id(await StepAsync(c, wo, label, line));

    // ------------------------------------------------------------------------------------------- step recording (C6-C8)

    public static async Task<HttpResponseMessage> WithOpAsync(ApiClient c, string? op, Func<Task<HttpResponseMessage>> call)
    {
        if (op is null) return await call();
        using (ApiClient.FlowScope(ApiClient.Op(op, OpHeader))) // FX13b-7: never the shared Headers
        {
            return await call();
        }
    }

    public static async Task<int> StepRvAsync(ApiClient c, Guid wo, Guid step)
    {
        var res = await c.GetAsync($"{Base}/{wo}/steps");
        if (res.StatusCode != HttpStatusCode.OK) return 1;
        var hit = Flatten((JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!).FirstOrDefault(s => WoQa.Id(s) == step);
        return hit is null ? 1 : WoQa.Rv(hit);
    }

    public static async Task<HttpResponseMessage> RecordAsync(ApiClient c, Guid wo, Guid step, string result, string? value = null, string? choice = null, string? note = null,
        Guid[]? photos = null, string? skipReason = null, DateTimeOffset? occurredAt = null, string? lateReason = null, int? rowVersion = null, string? op = null,
        ApiClient? rvFrom = null)
    {
        var rv = rowVersion ?? await StepRvAsync(rvFrom ?? c, wo, step);
        var body = new { result, value, choiceValue = choice, photoIds = photos ?? [], note, skipReason, occurredAt, lateReason, rowVersion = rv };
        return await WithOpAsync(c, op ?? Guid.CreateVersion7().ToString(), () => c.PutAsync($"{Base}/{wo}/steps/{step}", body));
    }

    public static async Task<JsonObject> RecordOkAsync(ApiClient c, Guid wo, Guid step, string result, string? value = null, string? choice = null, string? note = null,
        Guid[]? photos = null, string? skipReason = null) =>
        await WoQa.OkAsync(await RecordAsync(c, wo, step, result, value, choice, note, photos, skipReason), $"record {result}");

    public static Task<HttpResponseMessage> UploadPhotoAsync(ApiClient c, Guid wo, Guid step, byte[] bytes, string fileName, string contentType)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        return c.SendAsync(HttpMethod.Post, $"{Base}/{wo}/steps/{step}/photos", form);
    }

    public static async Task<Guid> PhotoAsync(ApiClient c, Guid wo, Guid step) =>
        WoQa.Id(await R3.CreatedJsonAsync(await UploadPhotoAsync(c, wo, step, Images.Jpeg(withExif: true), "nameplate.jpg", "image/jpeg")));

    public static Task<HttpResponseMessage> NothingFoundAsync(ApiClient c, Guid wo, Guid? line = null) =>
        WithOpAsync(c, Guid.CreateVersion7().ToString(), () => c.PostAsync($"{Base}/{wo}/steps/nothing-found", new { workOrderAssetId = line }));

    // ------------------------------------------------------------------------------------------- follow-up (C9)

    public static Task<HttpResponseMessage> FollowUpAsync(ApiClient c, Guid wo, Guid step, Guid[]? others = null, bool createNew = false, string? op = null) =>
        WithOpAsync(c, op ?? Guid.CreateVersion7().ToString(), () => c.PostAsync($"{Base}/{wo}/steps/{step}/follow-up", new { otherStepIds = others ?? [], createNew }));

    public static async Task<Guid> FollowUpOkAsync(ApiClient c, Guid wo, Guid step, Guid[]? others = null, bool createNew = false, string? op = null)
    {
        var res = await FollowUpAsync(c, wo, step, others, createNew, op);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"follow-up: expected 201/200, got {(int)res.StatusCode}: {text}");
        return ChildId((JsonNode.Parse(text) as JsonObject)!);
    }

    public static Guid ChildId(JsonObject o) => Guid.Parse((string?)o["workOrderId"] ?? (string?)o["workOrder"]?["id"] ?? (string)o["id"]!);

    // ------------------------------------------------------------------------------------------- completion and inspection records (C10, C11)

    // R6a F103 (disclosed edit): completion goes through POST /closeout (the transition answers 409 use_closeout); same parameters
    public static Task<HttpResponseMessage> CompleteAsync(ApiClient c, Guid wo, DateTimeOffset? occurredAt = null, string? lateReason = null, string? op = null) =>
        R6aQa.CompleteViaCloseoutAsync(c, wo, occurredAt: occurredAt, lateReason: lateReason, op: op);

    public static async Task<JsonObject[]> InspectionRecordsAsync(ApiClient c, Guid wo)
    {
        var res = await c.GetAsync($"{Base}/{wo}/inspection-records");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET inspection records: expected 200, got {(int)res.StatusCode}: {text}");
        var node = JsonNode.Parse(text);
        var items = node is JsonArray arr ? arr : node!["items"]!.AsArray();
        return [.. items.Select(n => n!.AsObject())];
    }

    public static Task<HttpResponseMessage> InspectionRecordAsync(ApiClient c, Guid wo, Guid record) => c.GetAsync($"{Base}/{wo}/inspection-records/{record}");

    public static async Task<JsonObject> InspectionRecordOkAsync(ApiClient c, Guid wo, Guid record) =>
        await WoQa.OkAsync(await InspectionRecordAsync(c, wo, record), "GET inspection record");

    /// <summary>C14: the return's status change (WO13 is R6) done in SQL as ww_app: Completed -> In progress with its status event.</summary>
    public static async Task SimulateReturnAsync(TestDatabase fx, WoQa.Ctx x, Guid wo)
    {
        await fx.AsAppAsync(x.Org, async c =>
        {
            await Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'in_progress', row_version = row_version + 1 WHERE id = @w AND status = 'completed'", ("w", wo));
            return await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_status_event (org_id, id, work_order_id, from_status, to_status, transition, occurred_at, actor_user_id, reason_text, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, 'completed', 'in_progress', 'return', now(), @a, 'QA simulated return (WO13 is R6)', @a, @a)
                """, ("o", x.Org), ("w", wo), ("a", x.O.Org.AdminId));
        }, commit: true);
    }

    // ------------------------------------------------------------------------------------------- work order and permit templates (C12)

    public static object NewWoTemplate(WoQa.Ctx x, string name, Guid? checklist = null, Guid? type = null, Guid? priority = null, string title = "Monthly pump check",
        decimal? estimatedHours = 1.5m, Guid? assetClass = null, Guid[]? qualifications = null, bool? plannedWork = true) => new
    {
        id = (Guid?)null, name, title, description = "From the QA work order template", typeId = type ?? x.TypeRoutinePm, priorityId = priority ?? x.PrioRoutine,
        assetClassId = assetClass, estimatedHours, checklistTemplateId = checklist, requiredQualificationTypeIds = qualifications ?? [], plannedWork,
    };

    public static async Task<Guid> WoTemplateAsync(ApiClient c, object body) => WoQa.Id(await R3.CreatedJsonAsync(await c.PostAsync(WoTemplates, body)));

    public static object NewPermitTemplate(string name, bool legallyRequired = true, int? validityHours = 8, bool requiresNumber = true) =>
        new { id = (Guid?)null, name, legallyRequired, validityHours, requiresNumber, active = true };

    // ------------------------------------------------------------------------------------------- units, documents

    /// <summary>The "bar" value of the organization's Meter unit list (added once through the config list API).</summary>
    public static async Task<Guid> BarAsync(TestDatabase fx, WoQa.Ctx x)
    {
        var have = await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id
            WHERE l.name_normalized = 'meter unit' AND v.code = 'bar'
            """);
        if (have == 0)
        {
            var lists = await R2.OkArrayAsync(await x.Admin.GetAsync("/api/v1/config/lists"));
            var list = lists.Select(l => l!.AsObject()).Single(l => (string?)l["name"] == "Meter unit");
            var res = await x.Admin.PostAsync($"/api/v1/config/lists/{(string)list["id"]!}/values", new { code = "bar", label = "bar", sortOrder = (int?)null, note = "QA pressure unit" });
            Assert.True(res.IsSuccessStatusCode || res.StatusCode == HttpStatusCode.Conflict, $"add unit bar: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        }

        return await R4Assets.ListValueAsync(fx, x.Org, "Meter unit", "bar");
    }

    /// <summary>A document with one revision on an asset; returns the revision id (app.document_revision).</summary>
    public static async Task<Guid> RevisionAsync(TestDatabase fx, ApiClient admin, Guid org, Guid asset, string title = "Lockout procedure")
    {
        var doc = await R5Records.AddDocumentAsync(admin, asset, await R5Records.CategoryAsync(fx, org), title + " " + Guid.NewGuid().ToString("N")[..4]);
        return WoQa.Id(doc["revisions"]![0]!.AsObject());
    }

    /// <summary>A fresh asset class and one asset of it in Room 1 (so attachment rules never leak into other tests).</summary>
    public static async Task<(Guid Class, Guid Asset, string Tag)> ClassAssetAsync(TestDatabase fx, WoQa.Ctx x, string name)
    {
        var cls = await R4Assets.ClassAsync(fx, x.Org, Unique(name));
        var tag = WoQa.Tag("C");
        var asset = await R4Assets.CreateAssetAsync(x.Admin, R4Assets.NewAsset(cls, x.S.Room1, Unique(name + " unit"), tag,
            ack: Ack));
        return (cls, asset, tag);
    }

    public static async Task<(Guid Asset, string Tag)> AssetAsync(WoQa.Ctx x, string name)
    {
        var tag = WoQa.Tag("A");
        var asset = await R4Assets.CreateAssetAsync(x.Admin, R4Assets.NewAsset(x.S.PumpClass, x.S.Room1, Unique(name), tag,
            ack: Ack));
        return (asset, tag);
    }

    private static readonly string[] Ack =
    [
        Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.SimilarName, Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.DuplicateSerial,
        Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.NamingConvention, Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.ParentInOtherLocation,
    ];

    public static Guid[] Lines(JsonObject view) => [.. view["assets"]!.AsArray().Select(a => Guid.Parse((string)a!["lineId"]!))];

    // ------------------------------------------------------------------------------------------- database reads (as ww_app in the org's scope)

    /// <summary>"result|value_text|value_number|unit|out_of_tolerance|source_version_id|label|follow_up_work_order_id|skip_reason|completed_by set" of a step row.</summary>
    public static Task<string> StepRowAsync(TestDatabase fx, Guid org, Guid step) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT result || '|' || coalesce(value_text, '') || '|' || coalesce(value_number::text, '') || '|' || coalesce(unit, '') || '|' || out_of_tolerance::text
                || '|' || coalesce(source_version_id::text, '') || '|' || label || '|' || coalesce(follow_up_work_order_id::text, '') || '|' || coalesce(skip_reason, '')
                || '|' || (completed_by IS NOT NULL)::text
            FROM app.work_order_step WHERE id = @s
            """, ("s", step)));

    public static Task<long> StepRowsAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_step WHERE work_order_id = @w", ("w", wo));

    /// <summary>Audit events of an action on the order or on any of its step rows.</summary>
    public static Task<long> StepAuditAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a
            AND (entity_id = @w OR entity_id IN (SELECT id FROM app.work_order_step WHERE work_order_id = @w))
            """, ("a", action), ("w", wo));

    public static Task<string> StepAuditTextAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | '), '')
            FROM audit.audit_event WHERE action = @a
            AND (entity_id = @w OR entity_id IN (SELECT id FROM app.work_order_step WHERE work_order_id = @w))
            """, ("a", action), ("w", wo)));

    /// <summary>Audit events of an action on the template or any of its versions.</summary>
    public static Task<long> TemplateAuditAsync(TestDatabase fx, Guid org, string action, Guid template) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a
            AND (entity_id = @t OR entity_id IN (SELECT id FROM app.checklist_template_version WHERE template_id = @t))
            """, ("a", action), ("t", template));

    /// <summary>Audit events of an action on the order or any of its inspection records.</summary>
    public static Task<long> InspectionAuditAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a
            AND (entity_id = @w OR entity_id IN (SELECT id FROM app.inspection_record WHERE work_order_id = @w))
            """, ("a", action), ("w", wo));

    public static Task<long> RecordsInDbAsync(TestDatabase fx, Guid org, Guid wo, string? state = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.inspection_record WHERE work_order_id = @w AND (@s::text IS NULL OR state = @s)", ("w", wo), ("s", state));

    public static Task<string> VersionStateAsync(TestDatabase fx, Guid org, Guid version) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.checklist_template_version WHERE id = @v", ("v", version)));

    public static Task<long> OrdersBySourceAsync(TestDatabase fx, Guid org, string source) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order WHERE source = @s", ("s", source));

    /// <summary>In-app notifications of a type to a user about the order or any of its steps.</summary>
    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, string type, Guid user, params Guid[] subjects) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND n.recipient_user_id = @u AND n.subject_record_id = ANY(@s)
            """, ("t", type), ("u", user), ("s", subjects));

    public static Task<long> AllNoticesAsync(TestDatabase fx, Guid org, string type, params Guid[] subjects) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND n.subject_record_id = ANY(@s)
            """, ("t", type), ("s", subjects));

    public static async Task<string> BodyAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();
}
