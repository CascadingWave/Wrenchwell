using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 Gate 4 self-close review, round 1 (red first): the findings R1-1 to R1-8 of code_review_dev_82b21fd.json (findings 9 and 10 need no
/// change). The host clock is pinned in 2027 by the R9Clk host, months ahead of the database clock. Contracts (each lives here once):
/// R1-1. A step signature's occurred_at is never after its signed_at: not back-dated, it is the signing's database instant (signature and step
///       alike); a given occurred_at after the database instant is clamped to it; a back-dated one stays as given.
/// R1-2. POST /permits/{id}/slots/{n}/sign requires rowVersion: missing answers 422 naming rowVersion, a stale one 409 record_version_changed;
///       nothing is signed either way.
/// R1-3. The pack record item finder fails closed: a query whose requester is empty finds nothing.
/// R1-4. PackRecordSubjectGate answers a set with one batch visibility check (no per-id detail call); hidden and unknown ids are absent alike.
/// R1-5. The signer-role permission rule lives once (WorkAccess.MayHoldSignerRoleAsync), used by the step and the permit slot signing.
/// R1-6. A WorkOrderService instance never reuses a database-clock instant read for an earlier operation.
/// R1-7. PackSwitchService.BlockersForAsync reads no external-account state of its own.
/// R1-8. The pack record sign route's refusal audit excludes a null code (as the permit and certification sites).
/// </summary>
public sealed class G4ReviewFixTests(TestDatabase fx)
{
    private async Task<(DateTimeOffset From, DateTimeOffset To, T Result)> InDbWindowAsync<T>(Func<Task<T>> work)
    {
        var from = await R7.DbNowAsync(fx);
        var result = await work();
        var to = await R7.DbNowAsync(fx);
        return (from, to, result);
    }

    private static void InWindow(DateTimeOffset at, DateTimeOffset from, DateTimeOffset to, string what) =>
        Assert.True(at >= from.AddMilliseconds(-5) && at <= to.AddMilliseconds(5), $"{what}: {at:O} is the database clock (window {from:O} .. {to:O}), not the host clock {Now:O}");

    private async Task<DateTimeOffset> At(Guid org, string table, string column, Guid id)
    {
        var text = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"SELECT to_char({column} AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') FROM app.{table} WHERE id = @i", ("i", id)));
        Assert.False(string.IsNullOrEmpty(text), $"app.{table}.{column} is set");
        return DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal);
    }

    private static string Src(params string[] parts) => R3Sig.RepoFile(["backend", "src", .. parts]);

    /// <summary>The text of the member starting at <paramref name="signature"/> up to the next member declared at the same indentation.</summary>
    private static string Member(string src, string signature)
    {
        var start = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{signature} exists");
        var next = src.IndexOf("\n    private ", start + signature.Length, StringComparison.Ordinal);
        var nextPublic = src.IndexOf("\n    public ", start + signature.Length, StringComparison.Ordinal);
        var nextInternal = src.IndexOf("\n    internal ", start + signature.Length, StringComparison.Ordinal);
        var end = new[] { next, nextPublic, nextInternal, src.Length }.Where(i => i > 0).Min();
        return src[start..end];
    }

    // ============================================================================ R1-1 step signature occurred_at

    private sealed record StepWorld(R9Calc.Ctx X, R2Pack.Person Tess, Guid Wo, Guid Step);

    /// <summary>The R7FixTests K742 world: a signature step on a started order, the host clock pinned in 2027.</summary>
    private async Task<StepWorld> StepAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        Now = Utc(2027, 3, 10, 14);
        var tess = await R4P.PersonAsync(fx, x, "Tess", [x.South], "work_orders.view", "work_orders.execute", "work_orders.edit", "work_orders.sign");
        var cls = await fx.ClassAsync(x.Org, "Guarded machine " + Hex(4));
        await R4aQa.PublishedAsync(x.AdminA, R4aQa.Unique("Guard check"), [R4aQa.Step("check", "Guard refitted"), R4aQa.Step("signature", "Technician sign-off", meaning: "Completed")],
            attachments: [R4aQa.Attach("asset_class", cls, true)]);
        var press = await R6Q.AssetAsync(fx, x, x.South, "Press 7", "PR-7", cls);
        var wo = await R6Q.OrderOnAsync(fx, x, [press]);
        await WoQa.StepAsync(x.AdminA, wo, "approve");
        await R3bQa.AssignOkAsync(x.AdminA, wo, [tess.Id]);
        await WoQa.StepAsync(x.AdminA, wo, "start");
        var step = await R4aQa.StepIdAsync(x.AdminA, wo, "Technician sign-off");
        Now = Utc(2027, 3, 10, 15);
        return new StepWorld(x, tess, wo, step);
    }

    private Task<HttpResponseMessage> SignAtAsync(StepWorld s, DateTimeOffset? occurredAt, string? lateReason = null) =>
        R4bQa.SignAsync(s.Tess.Client, new
        {
            subjectType = "work_order_step", subjectId = s.Step, meaning = "Completed", credential = fx.Password, secondFactor = R2Pack.Code(s.Tess), occurredAt, lateReason,
        });

    [Fact] // R1-1: not back-dated, the signature's occurred_at and the step's occurred_at are the signing's database instant (signed_at), never the host clock
    public async Task R1_1_GivenHostClockAhead_WhenStepSignedWithoutOccurredAt_ThenOccurredAtIsSignedAt()
    {
        var s = await StepAsync("g4r-r11a");
        var (from, to, sig) = await InDbWindowAsync(async () => WoQa.Id(await R4bQa.SignedAsync(await SignAtAsync(s, null), "sign the step")));
        var signedAt = await At(s.X.Org, "signature", "signed_at", sig);
        InWindow(signedAt, from, to, "signature.signed_at");
        Assert.Equal(signedAt, await At(s.X.Org, "signature", "occurred_at", sig));
        Assert.Equal(signedAt, await At(s.X.Org, "work_order_step", "occurred_at", s.Step));
    }

    [Fact] // R1-1: an occurred_at after the database instant (the host clock's "two minutes ago", host ahead) is clamped to signed_at: never after it
    public async Task R1_1_GivenOccurredAtAfterDatabaseClock_WhenStepSigned_ThenNotAfterSignedAt()
    {
        var s = await StepAsync("g4r-r11b");
        var sig = WoQa.Id(await R4bQa.SignedAsync(await SignAtAsync(s, Now.AddMinutes(-2)), "sign the step"));
        var signedAt = await At(s.X.Org, "signature", "signed_at", sig);
        Assert.True(await At(s.X.Org, "signature", "occurred_at", sig) <= signedAt, "signature.occurred_at is not after signed_at");
        Assert.Equal(signedAt, await At(s.X.Org, "signature", "occurred_at", sig));
        Assert.Equal(signedAt, await At(s.X.Org, "work_order_step", "occurred_at", s.Step));
    }

    [Fact] // R1-1 (control): a back-dated occurred_at (before the database clock, with the late reason) stays as given, before signed_at
    public async Task R1_1_GivenBackdatedOccurredAt_WhenStepSigned_ThenKeptAsGiven()
    {
        var s = await StepAsync("g4r-r11c");
        var given = (await R7.DbNowAsync(fx)).AddDays(-1);
        given = new DateTimeOffset(given.UtcTicks - (given.UtcTicks % 10), TimeSpan.Zero); // microsecond precision, as stored
        var sig = WoQa.Id(await R4bQa.SignedAsync(await SignAtAsync(s, given, "Signed on paper at the press; entered from the office"), "sign the step back-dated"));
        Assert.Equal(given, await At(s.X.Org, "signature", "occurred_at", sig));
        Assert.Equal(given, await At(s.X.Org, "work_order_step", "occurred_at", s.Step));
        Assert.True(given < await At(s.X.Org, "signature", "signed_at", sig), "a back-dated occurred_at is before signed_at");
    }

    // ============================================================================ R1-2 permit slot rowVersion required

    private async Task<(R9Calc.Ctx X, R2Pack.Person Iris, Guid Permit)> SlotPermitAsync(string key)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        Now = Utc(2027, 3, 10, 15);
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480, [R5.Slot(1, "issued", "issuer")]));
        var wo = await OrderAsync(fx, x);
        var iris = await R5.PermitSignerAsync(fx, x, "Iris");
        return (x, iris, await R5.WoPermitAsync(x.AdminA, wo, t, v, "HW-" + key.ToUpperInvariant()));
    }

    private Task<HttpResponseMessage> SignSlotRawAsync(R2Pack.Person p, Guid permit, object body) =>
        R9Calc.OpPostAsync(p.Client, $"{R5.Permits}/{permit}/slots/1/sign", body);

    [Fact] // R1-2: a slot signing without rowVersion answers 422 naming rowVersion; no signature row, the permit stays pending
    public async Task R1_2_GivenNoRowVersion_WhenSlotSigned_Then422()
    {
        var (x, iris, p) = await SlotPermitAsync("g4r-r12a");
        var code = R3Sig.CodeOf(iris);
        var res = await SignSlotRawAsync(iris, p, new { password = fx.Password, secondFactorCode = code });
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity && body.Contains("rowVersion", StringComparison.Ordinal),
            $"a slot signing without rowVersion: expected 422 naming rowVersion, got {(int)res.StatusCode} {body}");
        Assert.Equal(0L, await R5.PermitSignaturesAsync(fx, x.Org, p));
        Assert.Equal("pending", await R5.PermitColumnAsync(fx, x.Org, p, "status"));
    }

    [Fact] // R1-2: a stale rowVersion answers 409 record_version_changed; the current one signs (control)
    public async Task R1_2_GivenStaleRowVersion_WhenSlotSigned_Then409RecordVersionChanged()
    {
        var (x, iris, p) = await SlotPermitAsync("g4r-r12b");
        var code = R3Sig.CodeOf(iris);
        var current = (int)(await R5.PermitAsync(x.AdminA, p))["rowVersion"]!;
        var res = await SignSlotRawAsync(iris, p, new { password = fx.Password, secondFactorCode = code, rowVersion = current - 1 });
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Conflict && body.Contains("record_version_changed", StringComparison.Ordinal),
            $"a stale rowVersion: expected 409 record_version_changed, got {(int)res.StatusCode} {body}");
        Assert.Equal(0L, await R5.PermitSignaturesAsync(fx, x.Org, p));
        await R9Calc.OkAsync(await SignSlotRawAsync(iris, p, new { password = fx.Password, secondFactorCode = R3Sig.CodeOf(iris), rowVersion = current }), "signed at the current row version");
    }

    // ============================================================================ R1-3 the finder fails closed

    [Fact] // R1-3: the pack record finder asked without a requester (empty) finds nothing; asked for the administrator it finds the certificate (control)
    public async Task R1_3_GivenEmptyRequester_WhenFinderAsked_ThenNothingFound()
    {
        var x = await R2Pack.OrgAsync(fx, "g4r-r13");
        Now = R5.Chi(2027, 3, 10, 9);
        await R7.CoverPackOnAsync(fx, x);
        var truck = await R6Q.AssetAsync(fx, x, x.South, "Truck 12", "TRK");
        await R7.CoverRecordAsync(x, R7.CertType, truck.Id, "issued_on", "2026-09-10", "2027-09-10", "Annual inspection 2026 (QA)");
        var source = new JsonObject { ["record_type"] = R7.CertType, ["found_on_field"] = "issued_on", ["valid_through_field"] = "valid_through" }.ToJsonString();

        Task<PacketItemFinding?> FindAsync(Guid requester) => JobServices.GetRequiredService<IUnitOfWork>().RunAsync(x.Org, async sp =>
        {
            var finder = sp.GetServices<IPacketItemFinder>().Single(f => f.ItemKind == "record");
            return await finder.FindAsync(new PacketItemQuery("asset", truck.Id, "annual_inspection_certificate", source, requester));
        });

        Assert.NotNull(await FindAsync(x.AdminAId));
        Assert.Null(await FindAsync(Guid.Empty));
    }

    // ============================================================================ R1-4 the subject gate

    [Fact] // R1-4 (source): PackRecordSubjectGate.VisibleAsync makes one batch call to PackRecordService (no per-id detail call in a loop)
    public void R1_4_GivenSubjectGate_WhenRead_ThenOneBatchCall()
    {
        var gate = Member(Src("Wrenchwell.Modules.Retention", "PackRecordSupport.cs"), "public async Task<IReadOnlySet<Guid>> VisibleAsync(IReadOnlyCollection<Guid> packRecordIds");
        Assert.DoesNotContain("foreach", gate, StringComparison.Ordinal);
        Assert.DoesNotContain("records.VisibleAsync(id", gate, StringComparison.Ordinal);
        Assert.Contains("VisibleIdsAsync(", gate, StringComparison.Ordinal);
    }

    [Fact] // R1-4 (guard): the gate answers a mixed set: the visible record only; a hidden type's record and an unknown id are absent alike, nothing thrown
    public async Task R1_4_GivenMixedIds_WhenGateAsked_ThenOnlyVisible()
    {
        var x = await R2Pack.OrgAsync(fx, "g4r-r14");
        Now = R3Sig.Day16(8);
        var leadRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Safety Lead " + Hex(4), ["pack_records.view", "pack_records.create", "pack_records.edit"]);
        var lead = await R2Pack.PersonAsync(fx, x, leadRole, "Lena", x.South);
        await R4P.RuleOkAsync(x.AdminA, "record_type", R4P.SafetyIncident, null, leadRole, "visible_only");
        var incident = await R4P.IncidentAsync(lead.Client, x, "SI-R14-" + Hex(4));
        var ca = R9Calc.Id(await R2Pack.CorrectiveActionAsync(lead.Client, x, "CA-R14"));
        var cal = await R4P.PersonAsync(fx, x, "Cal", [x.South], "pack_records.view");
        var unknown = Guid.CreateVersion7();

        var visible = await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(x.Org, async sp =>
        {
            var who = sp.GetRequiredService<ActorContext>();
            who.ActorKind = ActorKind.User;
            who.ActorId = cal.Id;
            who.ActorName = "Cal";
            return await sp.GetRequiredService<IPackRecordSubjectGate>().VisibleAsync([incident, ca, unknown, ca]);
        });

        Assert.Equal(new[] { ca }, visible.ToArray());
    }

    // ============================================================================ R1-5 one signer-role rule

    [Fact] // R1-5 (source): the role-to-permission mapping lives once on WorkAccess; SignatureService and PermitService keep no copy and call it
    public void R1_5_GivenSignerRoleRule_WhenRead_ThenOneSharedHelper()
    {
        var signature = Src("Wrenchwell.Modules.Work", "SignatureService.cs");
        var permit = Src("Wrenchwell.Modules.Work", "PermitService.cs");
        Assert.Contains("MayHoldSignerRoleAsync(", Src("Wrenchwell.Modules.Work", "WorkAccess.cs"), StringComparison.Ordinal);
        foreach (var (name, text) in new[] { ("SignatureService", signature), ("PermitService", permit) })
        {
            Assert.DoesNotContain("Task<bool> MayHoldRoleAsync", text, StringComparison.Ordinal);
            Assert.DoesNotContain("SignatureValues.RoleVerifier =>", text, StringComparison.Ordinal);
            Assert.True(text.Contains("access.MayHoldSignerRoleAsync(", StringComparison.Ordinal), $"{name} calls WorkAccess.MayHoldSignerRoleAsync");
        }
    }

    // ============================================================================ R1-6 no reused permit instant

    [Fact] // R1-6: in ONE WorkOrderService scope, a view read first and a permit added 1.5 s later: issued_at is read fresh (not the view's earlier instant)
    public async Task R1_6_GivenOneScope_WhenViewThenPermitAdded_ThenIssuedAtIsFresh()
    {
        var x = await R2Pack.OrgAsync(fx, "g4r-r16");
        Now = Utc(2027, 3, 10, 15);
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480));
        var first = await OrderAsync(fx, x);
        var second = await OrderAsync(fx, x, title: "Hot work on the second rail");

        var (before, issued) = await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(x.Org, async sp =>
        {
            var who = sp.GetRequiredService<ActorContext>();
            who.ActorKind = ActorKind.User;
            who.ActorId = x.AdminAId;
            who.ActorName = "Ada Admin";
            who.ClientOperationKey = Guid.NewGuid().ToString();
            var orders = sp.GetRequiredService<WorkOrderService>();
            await orders.GetAsync(first); // reads the panel at the database clock
            await Task.Delay(1500);
            var at = await R7.DbNowAsync(fx);
            var added = await orders.AddPermitAsync(second, new AddPermitRequest(null, t, "HW-R16", null, null, v,
                new JsonObject { ["location_detail"] = "Mezzanine rail, grid C4" }));
            return (at, added.IssuedAt);
        });

        Assert.True(issued is { } i && i >= before.AddMilliseconds(-5), $"issued_at {issued:O} is read for this operation (database clock at the call {before:O}), not reused from the earlier view");
    }

    // ============================================================================ R1-7 no dead external branch

    [Fact] // R1-7 (source): BlockersForAsync reads no external-account state itself (the preview refuses externals first; the switch passes what it knows)
    public void R1_7_GivenBlockersFor_WhenRead_ThenNoExternalQuery()
    {
        var body = Member(Src("Wrenchwell.Modules.Config", "PackSwitchService.cs"), "private async Task<PackSwitchBlockersView> BlockersForAsync(");
        Assert.DoesNotContain("ExternalAsync(", body, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden - hiddenBySite", body, StringComparison.Ordinal);
    }

    // ============================================================================ R1-8 null code not audited

    [Fact] // R1-8 (source): the pack record sign route audits a refusal only for a non-null code other than a wrong factor or the throttle
    public void R1_8_GivenRecordSignRefusal_WhenRead_ThenNullCodeExcluded()
    {
        var sign = Member(Src("Wrenchwell.Modules.Retention", "PackRecordService.cs"), "public async Task<PackSignatureView> SignAsync(");
        // Disclosed amendment (Run 16 OR22, F1881): the filter moved into the one shared predicate of both signing sites; the same three exclusions
        // (null code, wrong factor, throttle) are pinned there, and the sign route must call it
        Assert.Contains("catch (CodedException ex) when (SigningRefusalAudit.IsAuditedRefusal(ex.Code))", sign, StringComparison.Ordinal);
        Assert.Contains("code is not (null or SignatureCodes.CredentialInvalid or SignatureCodes.Throttled", Src("Wrenchwell.Modules.Retention", "SigningRefusalAudit.cs"), StringComparison.Ordinal);
    }

    // ============================================================================ round 2 (code_review_dev_069f860.json)
    // R2-1. CostFields matches money keys by their words: pagination counts and words that merely end in rate/total survive; money keys go.
    // R2-3. GET /signature-policy of a step answers only a person holding work_orders.sign at the order's site (403 otherwise, as the signing).
    // R2-4. A permit slot refusal that writes its own audit row (role not held, qualification required) writes no second refusal row.
    // R2-6. A step signature whose given occurred_at is clamped to the database instant is not a late entry and keeps no late reason.
    // R2-8. The pack record signing reads no host-clock instant it does not use.

    [Fact] // R2-1: the body for a caller without cost access keeps totalCount, totalPages and words ending in rate/total; every money key is still removed
    public void R2_1_GivenNonMoneyKeys_WhenCostFieldsOmitted_ThenOnlyMoneyKeysRemoved()
    {
        var body = Wrenchwell.Api.Infrastructure.CostFields.Omit(new
        {
            totalCount = 3, totalPages = 1, totalItems = 3, generate = true, separate = "yes", corporate = "Acme", migrate = 1, subtotalled = false, name = "Truck 14",
            purchaseCost = 4200m, replacementValue = 5100m, disposalValue = 10m, downtimeRate = new { assetRate = 90m }, totalDowntimeHours = 4.5m, rate = 1m, total = 2m,
            amountDue = 3m, lineAmount = 4m, canSetRate = true, costCenter = "CC-1",
            lines = new[] { new { label = "Seal", unitCost = 12m, totalCount = 2 } },
        }) as JsonObject;
        Assert.NotNull(body);
        string[] kept = ["totalCount", "totalPages", "totalItems", "generate", "separate", "corporate", "migrate", "subtotalled", "name", "lines"];
        string[] gone = ["purchaseCost", "replacementValue", "disposalValue", "downtimeRate", "totalDowntimeHours", "rate", "total", "amountDue", "lineAmount", "canSetRate", "costCenter"];
        foreach (var k in kept) Assert.True(body!.ContainsKey(k), $"{k} is not a money key and stays: {body.ToJsonString()}");
        foreach (var k in gone) Assert.False(body!.ContainsKey(k), $"{k} is a money key and is removed: {body.ToJsonString()}");
        var line = (JsonObject)((JsonArray)body!["lines"]!)[0]!;
        Assert.True(line.ContainsKey("totalCount") && line.ContainsKey("label") && !line.ContainsKey("unitCost"), $"nested: {line.ToJsonString()}");
        // the word rule only narrows the earlier pattern: what the QA money-key scan still finds is exactly the intended survivors
        string[] survivors = ["$.totalCount", "$.totalPages", "$.totalItems", "$.corporate", "$.migrate", "$.generate", "$.separate", "$.lines[0].totalCount"];
        Assert.Equal(survivors.Order(StringComparer.Ordinal), R4bQa.MoneyKeys(body).Order(StringComparer.Ordinal));
    }

    [Fact] // R2-3: a person who sees the South order (view at South) but signs only at Raceland asks the step's policy: 403; the South signer reads it (control)
    public async Task R2_3_GivenSignRightAtAnotherSite_WhenStepPolicyAsked_Then403()
    {
        var s = await StepAsync("g4r-r23");
        var raceland = await R4P.SiteAsync(fx, s.X, "Raceland", "RL");
        var sid = await R4P.PersonAsync(fx, s.X, "Sid", [raceland], "work_orders.view", "work_orders.sign");
        var southView = await R4P.RoleAsync(s.X, "work_orders.view");
        await R9Calc.OkAsync(await s.X.AdminA.PostAsync($"{R5.ApiV1}/users/{sid.Id}/role-assignments",
            new { roleId = southView, allSites = false, siteIds = new[] { s.X.South }, reason = "South reader (QA R2-3)" }), "assign the South view role");
        var url = $"{R5.ApiV1}/signature-policy?subjectType=work_order_step&subjectId={s.Step}";
        Assert.True((await sid.Client.GetAsync($"{R5.ApiV1}/work-orders/{s.Wo}")).IsSuccessStatusCode, "set-up: Sid sees the South order");
        await R9Calc.RefusedAsync(await sid.Client.GetAsync(url), 403, null, null, "the policy of a South step for a person who signs only at Raceland");
        await R9Calc.OkAsync(await s.Tess.Client.GetAsync(url), "the South signer reads the policy (control)");
    }

    private Task<long> PermitRefusalRowsAsync(Guid org, Guid permit) => fx.CountAsync(org, """
        SELECT count(*) FROM audit.audit_event WHERE entity_id = @p
           AND action IN ('workorders.signature.attempt_failed', 'records.signature.refused', 'identity.qualification.signing_blocked')
        """, ("p", permit));

    [Fact] // R2-4: an approver slot signed without the approve right: 403 signature_role_not_held and exactly one refusal row for the permit
    public async Task R2_4_GivenRoleNotHeld_WhenSlotSigned_ThenOneRefusalRow()
    {
        var x = await R2Pack.OrgAsync(fx, "g4r-r24a");
        Now = Utc(2027, 3, 10, 15);
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480, [R5.Slot(1, "approved", "approver")]));
        var wo = await OrderAsync(fx, x);
        var iris = await R5.PermitSignerAsync(fx, x, "Iris");
        var p = await R5.WoPermitAsync(x.AdminA, wo, t, v, "HW-R24A");
        await R9Calc.RefusedAsync(await R5.SignSlotAsync(fx, iris, p, 1), 403, "signature_role_not_held", null, "approver slot without the approve right");
        Assert.Equal(1L, await PermitRefusalRowsAsync(x.Org, p));
    }

    [Fact] // R2-4: a block qualification at signing: 409 qualification_required and exactly one refusal row for the permit (signing_blocked)
    public async Task R2_4_GivenQualificationRequired_WhenSlotSigned_ThenOneRefusalRow()
    {
        var x = await R2Pack.OrgAsync(fx, "g4r-r24b");
        Now = Utc(2027, 3, 10, 15);
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480, [R5.Slot(1, "issued", "issuer")]));
        var qual = await R4P.QualTypeAsync(x.AdminA, "Hot work issuer " + Hex(4));
        await R4P.ReqOkAsync(x.AdminA, R4P.ReqBody("permit_template", t, null, qual, enforcement: "block", checkAt: ["signing"], reason: "Site rule: issuers are trained (QA)"));
        var wo = await OrderAsync(fx, x);
        var iris = await R5.PermitSignerAsync(fx, x, "Iris");
        var p = await R5.WoPermitAsync(x.AdminA, wo, t, v, "HW-R24B");
        await R9Calc.RefusedAsync(await R5.SignSlotAsync(fx, iris, p, 1), 409, R4P.QualRequired, null, "unqualified permit signer");
        Assert.Equal(1L, await PermitRefusalRowsAsync(x.Org, p));
    }

    [Fact] // R2-6: an occurred_at the host calls six hours ago (late, with a reason) but after the database instant is clamped: the step is not late, no late reason
    public async Task R2_6_GivenClampedOccurredAt_WhenStepSigned_ThenNotLate()
    {
        var s = await StepAsync("g4r-r26");
        var sig = WoQa.Id(await R4bQa.SignedAsync(await SignAtAsync(s, Now.AddHours(-6), "Signed on paper at the press; entered from the office"), "sign the step"));
        var signedAt = await At(s.X.Org, "signature", "signed_at", sig);
        Assert.Equal(signedAt, await At(s.X.Org, "work_order_step", "occurred_at", s.Step));
        var late = await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT late_entry::text || '|' || coalesce(late_reason, '<null>') FROM app.work_order_step WHERE id = @i", ("i", s.Step)));
        Assert.Equal("false|<null>", late);
    }

    [Fact] // R2-8 (source): the pack record signing reads no host-clock instant (signed_at is the database clock)
    public void R2_8_GivenPackRecordSigning_WhenRead_ThenNoHostClock()
    {
        var sign = Member(Src("Wrenchwell.Modules.Retention", "PackRecordService.cs"), "private async Task<PackSignatureView> SignVisibleAsync(");
        Assert.DoesNotContain("clock.UtcNow", sign, StringComparison.Ordinal);
        Assert.Contains("DbClock.NowAsync(db, ct)", sign, StringComparison.Ordinal);
    }
}
