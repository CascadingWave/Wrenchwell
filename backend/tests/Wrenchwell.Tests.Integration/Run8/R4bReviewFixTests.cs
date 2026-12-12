using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R4b review fix K8-66 S4 (server), QA Engineer, RED FIRST against 80bec08. verify_80bec08 S4: the quarantine intake
/// records EVERY held item as the device's registering user (MobileQuarantineService.cs: user_id = device.RegisteredByUserId)
/// and ACCEPT replays it as item.UserId - so a workstation user B's held readings are attributed to and replayed as the
/// registering user A (Tier-1 class: a regulated record attributed to the wrong person).
/// Ruling (K8-66 S4): the envelope carries the op's author (`userId`, the partition's user id). The intake records that
/// author ONLY if that user has held a session on THIS device (app.session.mobile_device_id match); otherwise it records the
/// device owner and marks the author UNVERIFIED. Accept replays as the recorded author.
/// SCHEMA NOTE (no migration written here - Database Engineer / Developer): app.sync_quarantine_item (M201) has no column
/// for "author unverified"; these tests read a boolean <c>author_verified</c> (true when the envelope's author was proven by a
/// session on the device). The name is a QA pin - change it HERE only.
/// The second user on the device is an Operator signed in by BADGE on the same install (the only multi-user path on one
/// device; a second password user on the same install is refused, K8-51).
/// </summary>
public sealed class R4bReviewFixTests(TestDatabase fx)
{
    private const string Pin = "2580";

    private sealed record Device(ApprovalOrg O, R8.MobileUser Owner, R8.MobileSession S, Guid OperatorId);

    /// <summary>Technician T registers the device; Operator Olive then holds a badge session on the SAME install.</summary>
    private async Task<Device> SharedDeviceAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key);
        var owner = await R8.EnrolledUserAsync(fx, o.Org.OrgId, o.Org.Code, $"{key}-t");
        var s = await R8.MobileSignInAsync(fx, o.Org.Code, owner);
        Assert.False(string.IsNullOrEmpty(s.DeviceSecret), "the device holds its secret (R8-40)");
        var op = await fx.OperatorAsync(o.Org.OrgId, "Olive Operator " + key, $"op-{key}@{o.Org.Code}.test");
        var adminClient = await fx.AdminAsync(o);
        // Developer fixture fix (K8-66, disclosed): a second person may only sign in on a WORKSTATION device - on a personal phone
        // the server rightly refuses (install_conflict, K8-51/DR-7). An administrator sets the mode first, exactly as in the field.
        var mode = await adminClient.PutAsync($"/api/v1/devices/{s.DeviceId}/mode", new { mode = "workstation" });
        Assert.True(mode.IsSuccessStatusCode, $"set workstation mode: {(int)mode.StatusCode} {await mode.Content.ReadAsStringAsync()}");
        var code = await R5Labels.IssueBadgeAsync(adminClient, op, Pin);
        var badge = await R8Push.MobileBadgeAsync(R8.Raw(fx), o.Org.Code, code, Pin, s.InstallId);
        Assert.True(badge.StatusCode == HttpStatusCode.OK, $"the operator badges in on the shared install ({(int)badge.StatusCode}: {await badge.Content.ReadAsStringAsync()})");
        Assert.Equal(1L, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.session WHERE user_id = @u AND mobile_device_id = @d", ("u", op), ("d", s.DeviceId)))); // precondition
        return new Device(o, owner, s, op);
    }

    private static object Envelope(Guid opId, Guid? author, string kind, string path, object body) => new
    {
        opId, kind, method = "POST", path, body, userId = author,
        occurredAt = DateTimeOffset.UtcNow.AddHours(-1).ToString("O"), clientTime = DateTimeOffset.UtcNow.ToString("O"),
    };

    private Task<HttpResponseMessage> IntakeAsync(Device d, params object[] envelopes) =>
        R8.QuarantineIntakeAsync(fx, d.S.DeviceId, d.S.DeviceSecret, envelopes);

    private Task<List<string>> ItemAsync(Device d, Guid opId, string columns) =>
        fx.AsAppAsync(d.O.Org.OrgId, c => Sql.RowsAsync(c,
            $"SELECT {columns} FROM app.sync_quarantine_item WHERE client_operation_id = @op", ("op", opId.ToString())));

    [Fact] // K8-66 S4: the author U held a session on this device -> the item is recorded as U (verified) and accept replays as U
    public async Task K866S4_GivenEnvelopeAuthorWithSessionOnDevice_WhenHeldAndAccepted_ThenRecordedAndReplayedAsAuthor()
    {
        var d = await SharedDeviceAsync("r8-k866-s4a");
        var opId = Guid.CreateVersion7();
        var res = await IntakeAsync(d, Envelope(opId, d.OperatorId, "note", $"/api/v1/work-orders/{Guid.CreateVersion7()}/comments", new { body = "Operator held note" }));
        Assert.True(res.IsSuccessStatusCode, $"intake accepts the envelope ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");

        Assert.Equal(d.OperatorId.ToString(), (await ItemAsync(d, opId, "user_id::text")).Single()); // RED at 80bec08: the owner T
        Assert.Equal("true", (await ItemAsync(d, opId, "author_verified::text")).Single());

        var itemId = Guid.Parse((await ItemAsync(d, opId, "id::text")).Single());
        var admin = await fx.AdminAsync(d.O);
        var accept = await admin.PostAsync($"/api/v1/devices/quarantine/{itemId}/accept", new { reason = "Reviewed with the operator" });
        Assert.True((int)accept.StatusCode < 300, $"accept succeeds ({(int)accept.StatusCode}: {await accept.Content.ReadAsStringAsync()})");
        var audited = await fx.AsAppAsync(d.O.Org.OrgId, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(new_value::text, '') FROM audit.audit_event WHERE action = 'mobile.quarantine.accepted' AND entity_id = @i", ("i", itemId)));
        Assert.Contains(d.OperatorId.ToString(), audited, StringComparison.OrdinalIgnoreCase); // the replay is AS the author U
        Assert.DoesNotContain(d.Owner.Id.ToString(), audited, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // K8-66 S4: an author who NEVER held a session on this device -> recorded as the device owner and marked unverified
    public async Task K866S4_GivenEnvelopeAuthorWithoutSessionOnDevice_WhenHeld_ThenOwnerRecordedAuthorUnverified()
    {
        var d = await SharedDeviceAsync("r8-k866-s4b");
        var stranger = await R8.EnrolledUserAsync(fx, d.O.Org.OrgId, d.O.Org.Code, "r8-k866-s4b-x"); // same org, never on this device
        var opId = Guid.CreateVersion7();
        var res = await IntakeAsync(d, Envelope(opId, stranger.Id, "time_entry", $"/api/v1/work-orders/{Guid.CreateVersion7()}/time", new { id = opId, hours = 1.0m, note = "Forged author" }));
        Assert.True(res.IsSuccessStatusCode, $"intake accepts the envelope ({(int)res.StatusCode})");

        Assert.Equal(d.Owner.Id.ToString(), (await ItemAsync(d, opId, "user_id::text")).Single());
        Assert.Equal("false", (await ItemAsync(d, opId, "author_verified::text")).Single()); // RED at 80bec08: no such column
    }

    [Fact] // K8-66 S4: another ORGANIZATION's user id named as author is never recorded (owner, unverified)
    public async Task K866S4_GivenCrossOrgAuthor_WhenHeld_ThenOwnerRecordedAuthorUnverified()
    {
        var d = await SharedDeviceAsync("r8-k866-s4c");
        var other = await R2.OrgAsync(fx, "r8-k866-s4c-other");
        var foreign = await R8.EnrolledUserAsync(fx, other.Org.OrgId, other.Org.Code, "r8-k866-s4c-f");
        var opId = Guid.CreateVersion7();
        Assert.True((await IntakeAsync(d, Envelope(opId, foreign.Id, "note", $"/api/v1/work-orders/{Guid.CreateVersion7()}/comments", new { body = "x" }))).IsSuccessStatusCode);

        Assert.Equal(d.Owner.Id.ToString(), (await ItemAsync(d, opId, "user_id::text")).Single());
        Assert.Equal("false", (await ItemAsync(d, opId, "author_verified::text")).Single());
    }

    [Fact] // control: an envelope with NO author keeps today's attribution (the device owner); the owner's own author is verified
    public async Task K866S4_GivenNoAuthorOrOwnerAuthor_WhenHeld_ThenOwnerRecorded()
    {
        var d = await SharedDeviceAsync("r8-k866-s4d");
        var none = Guid.CreateVersion7();
        var own = Guid.CreateVersion7();
        Assert.True((await IntakeAsync(d,
            Envelope(none, null, "note", $"/api/v1/work-orders/{Guid.CreateVersion7()}/comments", new { body = "no author" }),
            Envelope(own, d.Owner.Id, "note", $"/api/v1/work-orders/{Guid.CreateVersion7()}/comments", new { body = "owner" }))).IsSuccessStatusCode);

        Assert.Equal(d.Owner.Id.ToString(), (await ItemAsync(d, none, "user_id::text")).Single());
        Assert.Equal(d.Owner.Id.ToString(), (await ItemAsync(d, own, "user_id::text")).Single());
        Assert.Equal("true", (await ItemAsync(d, own, "author_verified::text")).Single());
    }

    [Fact] // negative floor: the intake still refuses a wrong secret generically (401) with an author in the envelope
    public async Task K866S4_GivenAuthorButWrongSecret_WhenIntake_Then401()
    {
        var d = await SharedDeviceAsync("r8-k866-s4e");
        var res = await R8.QuarantineIntakeAsync(fx, d.S.DeviceId, "not-the-secret",
            Envelope(Guid.CreateVersion7(), d.OperatorId, "note", "/api/v1/work-orders/x/comments", new { body = "x" }));
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }
}
