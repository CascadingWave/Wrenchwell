using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6a, verification and close (WOM-28 AC1-AC5, WOM-41 AC2; Closeout spec 6.1 V1-V5, 6.2 mode table; contract F92, F93,
/// F94, F95, F102): a separate verifier with a signature closes and seals; a low-risk out-of-service repair self-certifies and
/// closes without a second person; mode none stays Completed until a close holder closes; remote verification only when no other
/// eligible verifier exists; return to the technician. Routes and shapes: <see cref="R6aQa"/> H1-H7, H15-H18.
/// </summary>
public sealed class VerificationTests(TestDatabase fx)
{
    [Fact] // WOM-28-AC1 / WOM-41-AC2 / F102: a safety-flagged order completed by technician A awaits verification; A has no verify action and the call answers 403; supervisor B verifies with a signature; the order is Closed; verified (both names), closed and sealed are audited; the verifier's signature sits on the closeout round
    public async Task WOM28_AC1_GivenSafetyOrderCompletedByA_WhenBVerifies_ThenClosedSignedAndAudited()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-ver-safety");
        var a = await SignerAsync(fx, x, "TEC", "tessa", x.O.Org.SiteId);
        var b = await SignerAsync(fx, x, "SUP", "sam", x.O.Org.SiteId);
        var wo = await SafetyCompletedAsync(fx, x, a);

        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
        var round = await CloseoutRowAsync(fx, x.Org, wo);
        Assert.Equal("separate_verifier", (string?)round["verification_mode"]);
        Assert.Equal("awaiting_verification", (string?)round["state"]);
        Assert.Equal(1L, await CloseoutSignaturesAsync(fx, x.Org, wo, "completer"));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CloseoutRecorded, wo));

        var mine = await CloseoutOkAsync(a.Client, wo);
        Assert.False((bool?)mine["mayVerify"] ?? false, "the completer has no verify action");
        Assert.DoesNotContain("verify", WoQa.Allowed(await WoQa.ViewAsync(a.Client, wo)));
        await WoQa.RefusedAsync(await VerifyAsync(a.Client, wo), HttpStatusCode.Forbidden, null, "completer verifies");
        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));

        Assert.True((bool?)(await CloseoutOkAsync(b.Client, wo))["mayVerify"] ?? false, "a different supervisor may verify");
        var closed = await VerifyOkAsync(b.Client, wo);

        Assert.Equal("closed", (string?)closed["status"]);
        Assert.Equal("closed", await WoQa.DbStatusAsync(fx, x.Org, wo));
        var done = await CloseoutRowAsync(fx, x.Org, wo);
        Assert.Equal("verified", (string?)done["state"]);
        Assert.Equal(b.Id.ToString(), (string?)done["verifier_user_id"]);
        Assert.NotNull((string?)done["verified_at"]);
        Assert.Equal(1L, await CloseoutSignaturesAsync(fx, x.Org, wo, "verifier", "signed"));
        Assert.Equal(2L, await CloseoutSignaturesAsync(fx, x.Org, wo, state: "signed")); // sign-off count safety-critical: 2
        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoVerified, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CloseoutVerified, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoClosed, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoSealed, wo));
        var row = await OrderRowAsync(fx, x.Org, wo);
        Assert.NotNull((string?)row["first_closed_at"]);
        var sealedEx = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.work_order SET title = 'Changed after close', row_version = row_version + 1 WHERE id = @w", ("w", wo)));
        Assert.Equal("WW001", sealedEx.SqlState); // locked at the database
    }

    [Fact] // WOM-28-AC2 / closeout spec 6.2 row 2 / F93: a low-risk asset taken out of service by the technician: completion asks for a self-certification reason (422 without), then with the reason and one signature the order closes without a second person; state certified; the asset is back in service on the certification
    public async Task WOM28_AC2_GivenLowRiskOutOfServiceRepair_WhenSelfCertified_ThenReasonRequiredOneSignatureAndClosed()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-ver-selfcert");
        var tec = await SignerAsync(fx, x, "TEC", "self", x.O.Org.SiteId);
        var asset = await LowRiskAssetAsync(fx, x);
        var wo = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [asset]);
        await OutOfServiceOkAsync(fx, x, tec.Client, wo, asset);

        var before = await CloseoutOkAsync(tec.Client, wo);
        Assert.Equal("self_certify", (string?)before["verificationMode"]);
        await WoQa.FieldErrorAsync(await CompleteAsync(tec.Client, wo, Closeout("nothing_found", whatWasDone: null)), "selfCertReason", "self-certify without a reason");
        Assert.Equal("in_progress", await WoQa.DbStatusAsync(fx, x.Org, wo));

        await CompleteOkAsync(tec.Client, wo, Closeout("found", selfCertReason: "Low-risk fan; belt replaced and run-tested for ten minutes"));

        Assert.Equal("closed", await WoQa.DbStatusAsync(fx, x.Org, wo));
        var round = await CloseoutRowAsync(fx, x.Org, wo);
        Assert.Equal("self_certify", (string?)round["verification_mode"]);
        Assert.Equal("certified", (string?)round["state"]);
        Assert.Contains("belt replaced", (string?)round["self_cert_reason"] ?? string.Empty, StringComparison.Ordinal);
        Assert.Null((string?)round["verifier_user_id"]);
        Assert.Equal(1L, await CloseoutSignaturesAsync(fx, x.Org, wo)); // sign-off count low-risk: 1
        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoClosed, wo));
        Assert.Equal(tec.Id, await AuditActorAsync(fx, x.Org, WoClosed, wo)); // the system closes on the certified record, the technician audited as actor
        Assert.Equal("in_service", await AssetStatusAsync(x, asset));
    }

    [Fact] // closeout spec 6.2 row 5 / V5 / F93: a plain routine order needs no verification: it stays Completed (state recorded); the technician cannot close it (403); a planner (work_orders.close) closes it; closed and sealed are audited
    public async Task WOM28_GivenModeNone_WhenCompleted_ThenStaysCompletedUntilCloseHolderCloses()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-ver-none");
        var tec = await SignerAsync(fx, x, "TEC", "none", x.O.Org.SiteId);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "pat");
        var wo = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [await LowRiskAssetAsync(fx, x)]);

        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found", whatWasDone: null));
        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
        var round = await CloseoutRowAsync(fx, x.Org, wo);
        Assert.Equal("none", (string?)round["verification_mode"]);
        Assert.Equal("recorded", (string?)round["state"]);

        await WoQa.RefusedAsync(await CloseAsync(tec.Client, wo, x.Admin), HttpStatusCode.Forbidden, null, "technician closes");
        Assert.Equal("closed", (string?)(await WoQa.OkAsync(await CloseAsync(pln.Client, wo), "planner closes"))["status"]);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoClosed, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoSealed, wo));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, WoVerified, wo));
    }

    [Fact] // V5 guard: closing an order that awaits verification is refused 409 wo_verification_required; it stays Completed
    public async Task WOM28_GivenAwaitingVerification_WhenClosedDirectly_Then409VerificationRequired()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-ver-closeguard");
        var tec = await SignerAsync(fx, x, "TEC", "cg", x.O.Org.SiteId);
        var wo = await SafetyCompletedAsync(fx, x, tec);

        await WoQa.RefusedAsync(await CloseAsync(x.Admin, wo), HttpStatusCode.Conflict, VerificationRequiredCode, "close while awaiting verification");
        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
    }

    [Fact] // closeout spec 6.2 row 4: a type with verification_required sends a plain low-risk order to a separate verifier
    public async Task WOM28_GivenTypeRequiresVerification_WhenCompleted_ThenSeparateVerifier()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-ver-typereq");
        var tec = await SignerAsync(fx, x, "TEC", "tr", x.O.Org.SiteId);
        await WoQa.SetTypeAsync(x.Admin, x.TypeProject, verificationRequired: true);
        var wo = await InProgressAsync(fx, x, tec, x.TypeProject, [await LowRiskAssetAsync(fx, x)]);

        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found", whatWasDone: null));

        var round = await CloseoutRowAsync(fx, x.Org, wo);
        Assert.Equal("separate_verifier", (string?)round["verification_mode"]);
        Assert.Equal("awaiting_verification", (string?)round["state"]);
        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
    }

    [Fact] // WOM-28-AC3 / F95 / V3: one-person shift: the creator (administrator) and the second administrator (time on the order) are not eligible, so the on-call supervisor verifies remotely with method and time; the round shows remote_verified; verified_remote, verified and closed are audited; the completer still cannot verify
    public async Task WOM28_AC3_GivenNoOtherEligibleVerifier_WhenOnCallVerifiesRemotely_ThenRemoteVerifiedWithMethodAndTime()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-ver-remote");
        var tec = await SignerAsync(fx, x, "TEC", "nite", x.O.Org.SiteId);
        var onCall = await SignerAsync(fx, x, "SUP", "oncall");
        var wo = await SafetyInProgressAsync(fx, x, tec);
        var admin2 = await fx.Admin2Async(x.O);
        await R5aQa.AddTimeOkAsync(admin2, wo, 0.5m); // the second administrator helped: in the doer set
        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found"));

        var view = await CloseoutOkAsync(onCall.Client, wo);
        var considered = view["verifiers"]?.ToJsonString() ?? string.Empty;
        Assert.Contains(x.O.Admin2Id.ToString(), considered, StringComparison.Ordinal); // who was considered and why not
        await WoQa.RefusedAsync(await VerifyAsync(tec.Client, wo), HttpStatusCode.Forbidden, null, "completer verifies");

        await WoQa.OkAsync(await VerifyRemoteAsync(onCall.Client, wo, "phone"), "remote verification");

        Assert.Equal("closed", await WoQa.DbStatusAsync(fx, x.Org, wo));
        var round = await CloseoutRowAsync(fx, x.Org, wo);
        Assert.Equal("remote_verified", (string?)round["state"]);
        Assert.Equal(onCall.Id.ToString(), (string?)round["verifier_user_id"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)(round["remote_method_id"] ?? round["remote_method"])));
        Assert.NotNull((string?)round["remote_at"]);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CloseoutVerifiedRemote, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoVerified, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoClosed, wo));
    }

    [Fact] // V3 guard / F95: remote verification is refused while another eligible verifier exists at the order's site; nothing changes
    public async Task WOM28_AC3_GivenAnotherEligibleVerifier_WhenVerifiedRemotely_ThenRefused()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-ver-remote-no");
        var tec = await SignerAsync(fx, x, "TEC", "day", x.O.Org.SiteId);
        var onCall = await SignerAsync(fx, x, "SUP", "oncall");
        await SignerAsync(fx, x, "SUP", "onsite", x.O.Org.SiteId); // eligible on site
        var wo = await SafetyCompletedAsync(fx, x, tec);

        await WoQa.RefusedAsync(await VerifyRemoteAsync(onCall.Client, wo), HttpStatusCode.Conflict, null, "remote while an eligible verifier exists");
        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
        Assert.Equal(0L, await CloseoutSignaturesAsync(fx, x.Org, wo, "verifier"));
    }

    [Fact] // F95: the "Remote verification method" list is seeded (phone, video, message, in person); a remote verification without a method is a 422 and nothing changes
    public async Task WOM28_AC3_GivenRemoteMethodList_WhenMissingMethod_ThenRefusedAndListSeeded()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-ver-methods");
        foreach (var code in new[] { "phone", "video", "message", "in_person" })
        {
            Assert.NotEqual(Guid.Empty, await R4Assets.ListValueAsync(fx, x.Org, RemoteMethodList, code));
        }

        var tec = await SignerAsync(fx, x, "TEC", "mth", x.O.Org.SiteId);
        var onCall = await SignerAsync(fx, x, "SUP", "oncall");
        var admin2 = await fx.Admin2Async(x.O);
        var wo = await SafetyInProgressAsync(fx, x, tec);
        await R5aQa.AddTimeOkAsync(admin2, wo, 0.25m);
        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found"));

        var res = await VerifyRemoteAsync(onCall.Client, wo, method: null);
        Assert.Equal((HttpStatusCode)422, res.StatusCode);
        await WoQa.FieldErrorAsync(await VerifyRemoteAsync(onCall.Client, wo, reason: " "), "reason", "remote without a reason");
        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
    }

    [Fact] // WOM-28-AC4: a view-only user (403), a delegate of a supervisor lacking the qualification the order type requires (403 wo_verifier_qualification naming it) and organization B (404) cannot verify; nothing changes status
    public async Task WOM28_AC4_GivenViewOnlyUnqualifiedDelegateAndOrgB_WhenVerifying_ThenRefusedAndNothingChanges()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-ver-neg");
        var qualName = R4aQa.Unique("Boiler licence");
        var qual = await R3bQa.QualTypeAsync(x.Admin, qualName);
        await R3bQa.SetTypeAsync(x.Admin, x.TypeRoutinePm, requiredQualifications: [qual]);
        var tec = await SignerAsync(fx, x, "TEC", "neg", x.O.Org.SiteId);
        await R3bQa.AddQualAsync(x.Admin, tec.Id, qual, DateOnly.FromDateTime(DateTime.UtcNow.AddYears(1)));
        var wo = await SafetyCompletedAsync(fx, x, tec);
        var viewer = await R3bQa.RoleUserAsync(fx, x, "vonly", "work_orders.view");
        var sup = await SignerAsync(fx, x, "SUP", "deleg");
        var unqualified = await SignerAsync(fx, x, "SUP", "noqual");
        var today = await fx.TodayAsync(x.Org);
        await R3bQa.DelegateAsync(sup.Client, unqualified.Id, today, today.AddDays(3));
        var b = await WoQa.SetupAsync(fx, "r6a-ver-neg-b");
        var events = await fx.StatusEventsAsync(x.Org, wo);

        await WoQa.RefusedAsync(await VerifyAsync(viewer.Client, wo), HttpStatusCode.Forbidden, null, "view-only verifies");
        var refused = await WoQa.RefusedAsync(await VerifyAsync(unqualified.Client, wo), HttpStatusCode.Forbidden, QualificationCode, "unqualified delegate verifies");
        Assert.Contains(qualName, refused!.ToJsonString(), StringComparison.Ordinal);
        await WoQa.RefusedAsync(await VerifyAsync(b.Admin, wo, rvFrom: x.Admin), HttpStatusCode.NotFound, null, "org B verifies");

        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));
        Assert.Equal(events, await fx.StatusEventsAsync(x.Org, wo));
        Assert.Equal(0L, await CloseoutSignaturesAsync(fx, x.Org, wo, "verifier"));
    }

    [Fact] // WOM-28-AC5 (server side): a retried verify with the same client operation id answers the first result: exactly one verifier signature and one closed status event
    public async Task WOM28_AC5_GivenVerifyRetriedWithSameOperationId_WhenSentTwice_ThenOneSignatureOneClose()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-ver-retry");
        var tec = await SignerAsync(fx, x, "TEC", "rty", x.O.Org.SiteId);
        var sup = await SignerAsync(fx, x, "SUP", "rty");
        var wo = await SafetyCompletedAsync(fx, x, tec);
        var rv = await R3bQa.RvAsync(sup.Client, wo);
        var op = Op();
        var body = new { signature = Sig("Verified"), rowVersion = rv };

        var first = await WithOp(sup.Client, op, () => sup.Client.PostAsync($"{Base}/{wo}/verify", body));
        var second = await WithOp(sup.Client, op, () => sup.Client.PostAsync($"{Base}/{wo}/verify", body));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(1L, await CloseoutSignaturesAsync(fx, x.Org, wo, "verifier"));
        Assert.Equal(1L, await fx.StatusEventsAsync(x.Org, wo, "close"));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoClosed, wo));
    }

    [Fact] // V4 / F102: the verifier returns the order with a reason: back In progress, the round returned with the reason, the completer's signature superseded (kept), the completer notified; a blank reason is refused; completing again opens round 2
    public async Task WOM28_GivenAwaitingVerification_WhenReturned_ThenInProgressSignaturesSupersededAndRoundTwo()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-ver-return");
        var tec = await SignerAsync(fx, x, "TEC", "ret", x.O.Org.SiteId);
        var sup = await SignerAsync(fx, x, "SUP", "ret");
        var wo = await SafetyCompletedAsync(fx, x, tec);

        await WoQa.FieldErrorAsync(await ReturnAsync(sup.Client, wo, "  "), "reason", "return without a reason");
        Assert.Equal("completed", await WoQa.DbStatusAsync(fx, x.Org, wo));

        Assert.Equal("in_progress", (string?)(await WoQa.OkAsync(await ReturnAsync(sup.Client, wo), "return to technician"))["status"]);
        var round = await CloseoutRowAsync(fx, x.Org, wo);
        Assert.Equal("returned", (string?)round["state"]);
        Assert.Contains("Leak test", (string?)round["return_reason"] ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(1L, await CloseoutSignaturesAsync(fx, x.Org, wo, "completer", "superseded"));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CloseoutReturned, wo));
        Assert.Equal(1L, await R3bQa.NoticesAsync(fx, x.Org, NoticeReturned, tec.Id, wo));

        await CompleteOkAsync(tec.Client, wo, Closeout("found"));
        Assert.Equal(2L, await CloseoutRowsAsync(fx, x.Org, wo));
        Assert.Equal(2, (int?)(await CloseoutRowAsync(fx, x.Org, wo))["round_no"]);
        Assert.Equal(1L, await CloseoutSignaturesAsync(fx, x.Org, wo, "completer", "signed"));
        var view = await CloseoutOkAsync(sup.Client, wo);
        Assert.True(view["rounds"] is JsonArray { Count: 2 }, $"both rounds listed: {view.ToJsonString()}");
    }
}
