using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run8;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 Gate 4 fix loop (QA, red first): the signature findings S1, S2, S3 (K760), S4, S5 (guard), S6 and S7 of gate4_cse_findings.md (S8 =
/// K761 is G4FixSignedAtTriggerTests). G7 (S3, K760): permit cancelled_at and hold restored_at are the database clock of the request (the host
/// clock pinned months ahead), and a restore that clears stamps restored_at and cleared_at from one instant. S1 and S2 build on the Run 8 mobile world (Run8/R8Support.cs, the R3aSignatureTests set-up: real clock,
/// a bearer mobile session, the device-attested offline body); the others run on the R9Clk mutable-clock host. Contracts (each lives here once;
/// a difference is raised at Gate 4):
/// G1 (S1, K743(b)). A mobile session whose app.mobile_device.mode is workstation is a SHARED device for signing: GET /signature-policy answers
///     device "shared" and the signature row's device_class is shared; an offline (device-attested) signing from it answers 403
///     signature_offline_shared_device, stores nothing, and writes one workorders.signature.refused row (code, ids only).
/// G2 (S2, K743(b)). A body carrying deviceAttestation IS an offline capture: the first-online rule applies (the first signing of the session
///     offline answers 409 signature_first_online_required, nothing stored, app.session.first_signed_at stays null); an accepted attested signing
///     stores client_time (not null) and device_id (the attested device id as text); a device_pin_offline signing never stamps first_signed_at.
/// G3 (S4). Every refusal of a signing after the caller is known (permit slot sign, the unslotted pack record /sign) writes one
///     records.signature.refused row naming the subject with the problem code, in a unit of its own (the slot-signing pattern).
/// G4 (S5, latent guard). A sign-only account never signs through the unslotted POST /pack-records/{id}/sign (refused 403 or 404, no row).
/// G5 (S6). The organization's "Sign-only signer" role is system managed: PUT /roles/{id} that widens its permissions is refused (4xx) and the
///     permissions do not change; and a sign-only account never signs a permit slot even if its role were widened (403 or 404, no row).
/// G6 (S7). POST /permits/{id}/slots/{n}/sign takes rowVersion (the permit's row version the signer read): a stale one answers 409
///     (concurrent_update or record_version_changed) and nothing is stored; the stored record_signature.record_version is the permit's row
///     version signed (not a constant 1); POST /record-signatures/{id}/verify answers 200 for a permit signature (not the unknown-id 404).
/// </summary>
public sealed class G4FixSigningTests(TestDatabase fx)
{
    private const string StepLabel = "Technician sign-off";
    private const string SecondLabel = "Second sign-off";
    private const string Refused = "records.signature.refused";
    private const string WoRefused = "workorders.signature.refused";

    // ------------------------------------------------------------------------------------------- Run 8 mobile world (S1, S2)

    private sealed record MobileSigner(WoQa.Ctx X, R8.MobileUser U, R8.MobileSession S, Guid Wo, Guid Step, Guid Step2);

    private async Task<MobileSigner> MobileAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "tec", WoQa.Roles("TEC"));
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        var (t, _) = await R4bQa.TemplateAsync(x, "Mobile signoff " + key,
            [R4aQa.Step("check", "Guard refitted"), R4aQa.Step("signature", StepLabel, meaning: "Completed"), R4aQa.Step("signature", SecondLabel, meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, u.Id);
        await WoQa.OkAsync(await R4bQa.StartAsync(u.Web, wo), "start by the assignee");
        return new MobileSigner(x, u, s, wo, await R4aQa.StepIdAsync(x.Admin, wo, StepLabel), await R4aQa.StepIdAsync(x.Admin, wo, SecondLabel));
    }

    /// <summary>The Run 8 R3aSignatureTests body: a step signed on the device with the device PIN while offline (the attestation is the claim).</summary>
    private static object AttestedBody(Guid step, Guid deviceId) => new
    {
        subjectType = "work_order_step", subjectId = step, meaning = "Completed",
        occurredAt = DateTimeOffset.UtcNow.AddHours(-2), lateReason = "Signed offline; synced when back in coverage", id = Guid.CreateVersion7(),
        deviceAttestation = new { method = "device_pin", deviceId, verifiedAt = DateTimeOffset.UtcNow.AddHours(-2).ToString("O") },
    };

    private Task<HttpResponseMessage> BearerPostAsync(MobileSigner m, object body) =>
        R8.BearerAsync(fx, m.S.AccessToken, HttpMethod.Post, R4bQa.Signatures, body, operationId: Guid.CreateVersion7().ToString());

    private Task<string> FirstSignedAsync(MobileSigner m) =>
        fx.AsAppAsync(m.X.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(to_char(first_signed_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS'), ''), ','), '')
            FROM app.session WHERE mobile_device_id = @d AND kind = 'mobile' AND ended_at IS NULL
            """, ("d", m.S.DeviceId)));

    private async Task SetWorkstationAsync(MobileSigner m)
    {
        var mode = await m.X.Admin.PutAsync($"/api/v1/devices/{m.S.DeviceId}/mode", new { mode = "workstation" });
        Assert.True((int)mode.StatusCode < 300, $"the administrator sets workstation mode ({(int)mode.StatusCode})");
    }

    // ============================================================================ S1

    [Fact] // S1 (G1): a workstation-mode mobile device reads the signature policy as a SHARED device
    public async Task S1_GivenWorkstationDevice_WhenPolicyRead_ThenDeviceShared()
    {
        var m = await MobileAsync("g4-s1a");
        await SetWorkstationAsync(m);
        var res = await R8.BearerAsync(fx, m.S.AccessToken, HttpMethod.Get, $"{R4bQa.Policy}?subjectType=work_order_step&subjectId={m.Step}");
        var policy = await WoQa.OkAsync(res, "GET signature-policy on the workstation device");
        Assert.Equal("shared", (string?)policy["deviceClass"]);
    }

    [Fact] // S1 (G1): an offline device-PIN signing from a workstation device is refused 403 signature_offline_shared_device, nothing stored, the refusal audited once
    public async Task S1_GivenWorkstationDevice_WhenOfflineAttested_Then403OfflineSharedAudited()
    {
        var m = await MobileAsync("g4-s1b");
        await SetWorkstationAsync(m);
        var before = await R4bQa.AuditAsync(fx, m.X.Org, WoRefused, m.Wo);
        await WoQa.RefusedAsync(await BearerPostAsync(m, AttestedBody(m.Step, m.S.DeviceId)), HttpStatusCode.Forbidden, R3Sig.OfflineShared, "offline signing on a workstation device");
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, m.X.Org, m.Step));
        Assert.Equal(before + 1, await R4bQa.AuditAsync(fx, m.X.Org, WoRefused, m.Wo));
    }

    // ============================================================================ S2

    [Fact] // S2 (G2): a device-attested signing as the FIRST signing of the mobile session is refused 409 signature_first_online_required; no row; first_signed_at stays empty
    public async Task S2_GivenNewMobileSession_WhenAttestedFirst_Then409FirstOnline()
    {
        var m = await MobileAsync("g4-s2a");
        await WoQa.RefusedAsync(await BearerPostAsync(m, AttestedBody(m.Step, m.S.DeviceId)), HttpStatusCode.Conflict, R3Sig.FirstOnline, "offline first signing");
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, m.X.Org, m.Step));
        Assert.Equal(string.Empty, (await FirstSignedAsync(m)).Replace(",", string.Empty, StringComparison.Ordinal));
    }

    [Fact] // S2 (G2): after an online signing, an attested offline signing is stored with client_time and device_id (the attested device), auth method device_pin_offline
    public async Task S2_GivenOnlineFirst_WhenAttested_ThenClientTimeAndDeviceIdStored()
    {
        var m = await MobileAsync("g4-s2b");
        await R4bQa.SignedAsync(await BearerPostAsync(m, new { subjectType = "work_order_step", subjectId = m.Step2, meaning = "Completed", credential = fx.Password }), "online signing first");
        var sig = await R4bQa.SignedAsync(await BearerPostAsync(m, AttestedBody(m.Step, m.S.DeviceId)), "device-attested offline signature");
        var row = (await R4bQa.SignatureRowAsync(fx, m.X.Org, WoQa.Id(sig))).Split('|');
        Assert.Equal("device_pin_offline", row[2]);
        var stored = (await fx.AsAppAsync(m.X.Org, c => Sql.RowsAsync(c, "SELECT (client_time IS NOT NULL)::text || '|' || coalesce(device_id, '') FROM app.signature WHERE id = @s",
            ("s", WoQa.Id(sig))))).Single();
        Assert.Equal("true|" + m.S.DeviceId, stored, ignoreCase: true);
    }

    // ============================================================================ S4

    [Fact] // S4 (G3): a permit slot signed out of order is refused 409 permit_slot_order AND audited once as records.signature.refused naming the permit
    public async Task S4_GivenPermitSlotOutOfOrder_WhenSigned_ThenRefusalAudited()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-s4a");
        Now = Utc(2027, 3, 10, 15);
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480, [R5.Slot(1, "issued", "issuer"), R5.Slot(2, "accepted", "receiver")]));
        var wo = await OrderAsync(fx, x);
        var iris = await R5.PermitSignerAsync(fx, x, "Iris");
        var p = await R5.WoPermitAsync(x.AdminA, wo, t, v, "HW-S4A");
        await R9Calc.RefusedAsync(await R5.SignSlotAsync(fx, iris, p, 2), 409, R5.SlotOrder, null, "slot 2 before slot 1");
        Assert.Equal(1L, await R5.AuditNamingAsync(fx, x.Org, Refused, p));
        Assert.Contains(R5.SlotOrder, await R5.AuditTextAsync(fx, x.Org, Refused, p), StringComparison.Ordinal);
    }

    [Fact] // S4 (G3): the unslotted POST /pack-records/{id}/sign on a slotted type is refused 409 and audited once as records.signature.refused about the record
    public async Task S4_GivenSlottedType_WhenUnslottedSignUsed_ThenRefusalAudited()
    {
        var x = await R3Sig.OrgAsync(fx, "g4-s4b");
        Now = R3Sig.Day16(10);
        var pat = await R3Sig.SignerAsync(fx, x, "Pat");
        var rec = await R3Sig.SlottedAsync(pat.Client, x, "CA-G4S4");
        var code = R3Sig.CodeOf(pat);
        var res = await R9Calc.OpPostAsync(pat.Client, $"/api/v1/pack-records/{rec}/sign",
            new { meaning = "Reviewed", password = fx.Password, secondFactorCode = code, credential = fx.Password, secondFactor = code });
        await R9Calc.RefusedAsync(res, 409, null, null, "the record's sign action on a slotted type");
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, x.Org, Refused, rec));
    }

    // ============================================================================ S5 (latent guard)

    [Fact] // S5 (G4, guard): a sign-only account (Extension slot 2) cannot sign an unslotted record through /sign: 403 or 404, no signature row
    public async Task S5_GivenSignOnlyAccount_WhenUnslottedSign_ThenRefused()
    {
        var x = await R3Sig.OrgAsync(fx, "g4-s5");
        Now = R3Sig.Day16(10);
        var (_, outsider) = await R3Sig.SignOnlyPersonAsync(fx, x, "Omar", Now.AddDays(5));
        var rec = await R4P.IncidentAsync(x.AdminA, x, "Slip near dock 4 (QA)");
        var code = R3Sig.CodeOf(outsider);
        var res = await R9Calc.OpPostAsync(outsider.Client, $"/api/v1/pack-records/{rec}/sign",
            new { meaning = "Reviewed", password = fx.Password, secondFactorCode = code, credential = fx.Password, secondFactor = code });
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"sign-only on /sign: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", rec)));
    }

    // ============================================================================ S6

    private Task<Guid> SignOnlyRoleIdAsync(Guid org) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.role WHERE name_normalized = 'sign-only signer' AND status = 'active'"));

    private static async Task<HttpResponseMessage> WidenAsync(ApiClient admin, Guid role)
    {
        var view = await WoQa.OkAsync(await admin.GetAsync($"/api/v1/roles/{role}"), "GET the sign-only role");
        var perms = (view["permissions"] as JsonArray)?.Select(n => n is JsonObject o ? (string?)o["key"] : (string?)n).OfType<string>().ToList() ?? [];
        perms.AddRange(["work_orders.view", "work_orders.sign", "work_orders.execute", "work_orders.edit"]);
        return await admin.PutAsync($"/api/v1/roles/{role}", new
        {
            name = (string?)view["name"], description = (string?)view["description"], sessionTimeoutOverrideMinutes = (int?)null, permissions = perms.Distinct().ToArray(),
            rowVersion = (int?)view["rowVersion"],
        });
    }

    [Fact] // S6 (G5): the Sign-only signer role is system managed: a PUT widening it to work order signing is refused (4xx) and it still holds no work_orders permission
    public async Task S6_GivenSignOnlyRole_WhenWidened_ThenRefused()
    {
        var x = await R3Sig.OrgAsync(fx, "g4-s6a");
        Now = R3Sig.Day16(10);
        await R3Sig.SignOnlyPersonAsync(fx, x, "Omar", Now.AddDays(5));
        var role = await SignOnlyRoleIdAsync(x.Org);
        var res = await WidenAsync(x.AdminA, role);
        Assert.True((int)res.StatusCode is >= 400 and < 500, $"widening the sign-only role: expected a refusal, got {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        var after = (await WoQa.OkAsync(await x.AdminA.GetAsync($"/api/v1/roles/{role}"), "GET the sign-only role")).ToJsonString();
        Assert.DoesNotContain("work_orders.", after, StringComparison.Ordinal);
    }

    [Fact] // S6 (G5): a sign-only account never signs a permit slot, even after an attempt to widen its role: 403 or 404, no signature row, the permit stays pending
    public async Task S6_GivenSignOnlyAccount_WhenPermitSlotSigned_ThenRefused()
    {
        var x = await R3Sig.OrgAsync(fx, "g4-s6b");
        Now = R3Sig.Day16(10);
        var (_, outsider) = await R3Sig.SignOnlyPersonAsync(fx, x, "Omar", Now.AddDays(5));
        await WidenAsync(x.AdminA, await SignOnlyRoleIdAsync(x.Org)); // the answer is S6a's subject; here only the signing matters
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480, [R5.Slot(1, "issued", "issuer")]));
        var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "PUMP");
        var p = R9Calc.Id(await R9Calc.OkAsync(await R5.SubjectPermitAsync(x.AdminA, v, "asset", pump, "HW-S6B"), "pending permit"));
        var res = await R5.SignSlotAsync(fx, outsider, p, 1);
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"sign-only signs a permit slot: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await R5.PermitSignaturesAsync(fx, x.Org, p));
        Assert.Equal("pending", await R5.PermitColumnAsync(fx, x.Org, p, "status"));
    }

    // ============================================================================ S7

    private async Task<HttpResponseMessage> SignSlotAtAsync(R2Pack.Person p, Guid permit, int slot, int rowVersion)
    {
        var code = R3Sig.CodeOf(p);
        return await R9Calc.OpPostAsync(p.Client, $"{R5.Permits}/{permit}/slots/{slot}/sign",
            new { password = fx.Password, secondFactorCode = code, credential = fx.Password, secondFactor = code, rowVersion });
    }

    [Fact] // S7 (G6): a slot signed with a stale permit rowVersion (fields changed since read) is refused 409; signed at the current one, record_version is that row version (not 1)
    public async Task S7_GivenStaleRowVersion_WhenSlotSigned_Then409AndRecordVersionStored()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-s7a");
        Now = Utc(2027, 3, 10, 15);
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480, [R5.Slot(1, "issued", "issuer")]));
        var wo = await OrderAsync(fx, x);
        var iris = await R5.PermitSignerAsync(fx, x, "Iris");
        var p = await R5.WoPermitAsync(x.AdminA, wo, t, v, "HW-S7A");
        var seen = (int)(await R5.PermitAsync(x.AdminA, p))["rowVersion"]!;
        await R9Calc.OkAsync(await x.AdminA.PutAsync($"{R5.Permits}/{p}", new
        {
            fieldValues = new Dictionary<string, object?> { ["location_detail"] = "Mezzanine rail, grid C5 (moved)" }, rowVersion = seen,
        }), "the fields change after the signer read the permit");
        var res = await SignSlotAtAsync(iris, p, 1, seen);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Conflict && (body.Contains("concurrent_update", StringComparison.Ordinal) || body.Contains("record_version_changed", StringComparison.Ordinal)),
            $"a stale permit rowVersion: expected 409, got {(int)res.StatusCode} {body}");
        Assert.Equal(0L, await R5.PermitSignaturesAsync(fx, x.Org, p));

        var current = (int)(await R5.PermitAsync(x.AdminA, p))["rowVersion"]!;
        await R9Calc.OkAsync(await SignSlotAtAsync(iris, p, 1, current), "signed at the current row version");
        Assert.Equal(current, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<int>(c, "SELECT record_version FROM app.record_signature WHERE work_order_permit_id = @p", ("p", p))));
    }

    [Fact] // S7 (G6): POST /record-signatures/{id}/verify of a permit slot signature answers 200 with a result (not the unknown-id 404)
    public async Task S7_GivenPermitSignature_WhenVerified_Then200()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-s7b");
        Now = Utc(2027, 3, 10, 15);
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480, [R5.Slot(1, "issued", "issuer")]));
        var wo = await OrderAsync(fx, x);
        var iris = await R5.PermitSignerAsync(fx, x, "Iris");
        var p = await R5.WoPermitAsync(x.AdminA, wo, t, v, "HW-S7B");
        await R9Calc.OkAsync(await R5.SignSlotAsync(fx, iris, p, 1), "sign slot 1");
        var sig = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.record_signature WHERE work_order_permit_id = @p", ("p", p)));
        Assert.False(string.IsNullOrEmpty(await R3Sig.ResultAsync(await R3Sig.VerifyRecAsync(x.AdminA, sig), "verify a permit signature")), "the verify answer carries a result");
    }

    // ============================================================================ S3 (K760): times of record from the database clock

    private async Task<(DateTimeOffset From, DateTimeOffset To)> DbWindowAsync(Func<Task> work)
    {
        var from = await R7.DbNowAsync(fx);
        await work();
        return (from, await R7.DbNowAsync(fx));
    }

    private Task<string> InstantAsync(Guid org, string table, string column, Guid id) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"SELECT coalesce(to_char({column} AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"'), '') FROM app.{table} WHERE id = @i", ("i", id)));

    private static void InDbWindow(string text, DateTimeOffset from, DateTimeOffset to, string what)
    {
        Assert.False(string.IsNullOrEmpty(text), what + " is set");
        var at = DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal);
        Assert.True(at >= from.AddMilliseconds(-5) && at <= to.AddMilliseconds(5), $"{what}: {at:O} is the database clock (window {from:O} .. {to:O}), not the host clock {Now:O}");
    }

    [Fact] // S3 (K760): a permit cancelled with the host clock months ahead of the database clock stamps cancelled_at with the database clock (the minimum-wait comparison is G4FixHardStopTests.H4_GivenMinimumWaitByDbClock_WhenHostClockAhead_ThenCancelRefused)
    public async Task S3_GivenHostClockAhead_WhenPermitCancelled_ThenCancelledAtIsDatabaseClock()
    {
        var x = await R2Pack.OrgAsync(fx, "g4-s3a");
        Now = Utc(2027, 3, 10, 15);
        var (t, _) = await R5.TemplateAsync(x.AdminA, "Hot work");
        var v = await R5.PublishedVersionAsync(x.AdminA, t, R5.VersionBody(480));
        var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "PUMP");
        var p = R9Calc.Id(await R9Calc.OkAsync(await R5.SubjectPermitAsync(x.AdminA, v, "asset", pump, "HW-S3A"), "permit"));
        var (from, to) = await DbWindowAsync(async () => await R9Calc.OkAsync(await R5.CancelAsync(x.AdminA, p, "Scope changed"), "cancel"));
        InDbWindow(await InstantAsync(x.Org, "work_order_permit", "cancelled_at", p), from, to, "work_order_permit.cancelled_at");
    }

    // Run 9 Gate 4 K767: hold restored_at stays on the host clock with the hold timeline (age, downtime); listed for Gate 5
}
