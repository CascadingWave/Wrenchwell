using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R1bQa;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R1b, MOB-08 client-generated ids and idempotent create on POST /work-orders (built in R1a; R1b proves AC1 to AC4;
/// R1b contract section 2; WorkOrders spec 2.5). The R1a core tests already cover the basic replay, conflict, v4 id and
/// two-organization cases; these tests close each acceptance criterion completely (bodies equal, one record, one audit row of
/// each kind including the clock start, unchanged original, format errors, per-tenant isolation, numbering without reuse).
/// Assumptions encoded: a malformed id string is refused by binding (400) or validation (422) - either way nothing is written;
/// provisional_alias stays null in 1a because the client id itself is the alias (contract 2); replaying the original payload
/// after the order was cancelled answers the original record (now cancelled) and consumes no number.
/// </summary>
public sealed class WorkOrderIdempotencyTests(TestDatabase fx)
{
    private static readonly string[] SameFields = ["id", "number", "title", "status", "typeId", "priorityId", "locationId", "siteId", "createdAt", "createdBy", "qrCode"];

    [Fact] // MOB-08-AC1: a create with client id X sent twice (lost response): exactly one record, one created audit row, one clock start; the second answer replays the first (200, Idempotent-Replayed: true, same body fields)
    public async Task MOB08_AC1_GivenClientId_WhenSentTwice_ThenOneRecordOneAuditAndReplay()
    {
        var x = await SetupAsync(fx, "r3b-idem-ac1");
        var clientId = Guid.CreateVersion7();
        var body = NewWo(x, id: clientId, title: "Lost response order", priority: x.PrioEmergency, estimatedHours: 2m);

        var first = await CreateOkAsync(x.Admin, body);
        var again = await CreateAsync(x.Admin, body);
        var third = await CreateAsync(x.Admin, body);

        var replay = await OkAsync(again, "replay");
        Assert.True(again.Headers.TryGetValues("Idempotent-Replayed", out var h) && h.Single().Equals("true", StringComparison.OrdinalIgnoreCase), "Idempotent-Replayed: true");
        await OkAsync(third, "second replay");
        foreach (var f in SameFields) Assert.Equal(first[f]?.ToJsonString(), replay[f]?.ToJsonString());
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", clientId)));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE title = 'Lost response order'"));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_asset WHERE work_order_id = @w", ("w", clientId)));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.created", clientId));
        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.started", clientId));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_clock WHERE work_order_id = @w", ("w", clientId)));
    }

    [Fact] // MOB-08-AC1: replay keeps the number - a third, different order gets the next number (the replay consumed none)
    public async Task MOB08_AC1_GivenReplay_WhenNextOrderCreated_ThenNoNumberWasConsumedByTheReplay()
    {
        var x = await SetupAsync(fx, "r3b-idem-num");
        var clientId = Guid.CreateVersion7();
        var body = NewWo(x, id: clientId, title: "Numbered once");
        var first = await CreateOkAsync(x.Admin, body);
        await OkAsync(await CreateAsync(x.Admin, body), "replay");

        var next = await CreateOkAsync(x.Admin, NewWo(x, title: "The next order"));
        var n = int.Parse(((string)first["number"]!)[3..], System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal($"WO-{n + 1:000000}", (string?)next["number"]);
    }

    [Theory] // MOB-08-AC2: same id with a different payload -> 422 client_id_conflict; the original is unchanged (fields, row version, one audit row)
    [InlineData("title", "A different title")]
    [InlineData("description", "Different description text")]
    [InlineData("estimatedHours", 9)]
    [InlineData("priority", "urgent")]
    public async Task MOB08_AC2_GivenSameIdDifferentPayload_WhenPosted_Then422AndOriginalUnchanged(string field, object value)
    {
        var x = await SetupAsync(fx, "r3b-idem-ac2");
        var clientId = Guid.CreateVersion7();
        var original = await CreateOkAsync(x.Admin, NewWo(x, id: clientId, title: "Original title", description: "Original description", estimatedHours: 1m));
        var changed = NewWo(x, id: clientId, title: "Original title", description: "Original description", estimatedHours: 1m);
        switch (field)
        {
            case "priority": changed["priorityId"] = x.PrioUrgent; break;
            case "estimatedHours": changed["estimatedHours"] = Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture); break;
            default: changed[field] = value; break;
        }

        await RefusedAsync(await CreateAsync(x.Admin, changed), (HttpStatusCode)422, "client_id_conflict", $"conflict on {field}");

        var now = await ViewAsync(x.Admin, clientId);
        Assert.Equal("Original title", (string?)now["title"]);
        Assert.Equal("Original description", (string?)now["description"]);
        Assert.Equal(1m, (decimal)now["estimatedHours"]!);
        Assert.Equal(x.PrioRoutine, Guid.Parse((string)now["priorityId"]!));
        Assert.Equal(Rv(original), Rv(now));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.created", clientId));
        Assert.Equal(0L, await fx.AuditAsync(x.Org, "workorders.workorder.field_changed", clientId));
    }

    [Theory] // MOB-08-AC2: a non-v7 id (v4, nil, v1-like) -> 422 invalid_id; nothing written
    [InlineData("4")]
    [InlineData("nil")]
    [InlineData("1")]
    public async Task MOB08_AC2_GivenNonV7Id_WhenPosted_Then422InvalidIdAndNothingWritten(string kind)
    {
        var x = await SetupAsync(fx, "r3b-idem-fmt");
        var id = kind switch
        {
            "4" => Guid.NewGuid(),
            "nil" => Guid.Empty,
            _ => Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8"), // a version 1 UUID
        };
        var orders = await fx.OrdersAsync(x.Org);
        var audits = await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.workorder.created'");

        await RefusedAsync(await CreateAsync(x.Admin, NewWo(x, id: id)), (HttpStatusCode)422, "invalid_id", $"v{kind} id");

        Assert.Equal(orders, await fx.OrdersAsync(x.Org));
        Assert.Equal(audits, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.workorder.created'"));
    }

    [Theory] // MOB-08-AC2: a malformed id string is refused with a format error (400 binding or 422 validation); nothing written
    [InlineData("not-a-guid")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0190f4a8-0000-7000-8000-00000000000")] // one digit short
    public async Task MOB08_AC2_GivenMalformedId_WhenPosted_ThenFormatErrorAndNothingWritten(string raw)
    {
        var x = await SetupAsync(fx, "r3b-idem-fmt");
        var orders = await fx.OrdersAsync(x.Org);
        var body = NewWo(x);
        body["id"] = raw;

        var res = await CreateAsync(x.Admin, body);

        Assert.True(res.StatusCode is HttpStatusCode.BadRequest or (HttpStatusCode)422, $"malformed id '{raw}': expected 400 or 422, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(orders, await fx.OrdersAsync(x.Org));
    }

    [Fact] // MOB-08-AC3: organization B posting A's id gets its own distinct record (201, B's number sequence, B's values); A's record is never returned to B and stays unchanged; the same body from A still replays A's own
    public async Task MOB08_AC3_GivenIdUsedInOrgA_WhenOrgBPostsIt_ThenDistinctRecordAndAIsNeverReturned()
    {
        var a = await SetupAsync(fx, "r3b-idem-ac3a");
        var b = await SetupAsync(fx, "r3b-idem-ac3b");
        var clientId = Guid.CreateVersion7();
        var aBody = NewWo(a, id: clientId, title: "Org A private order", description: "A's secret detail");
        var aView = await CreateOkAsync(a.Admin, aBody);

        var bRes = await CreateAsync(b.Admin, NewWo(b, id: clientId, title: "Org B own order"));
        var bText = await bRes.Content.ReadAsStringAsync();
        Assert.True(bRes.StatusCode == HttpStatusCode.Created, $"B gets a new record (201), not a replay: {(int)bRes.StatusCode} {bText}");
        Assert.False(bRes.Headers.Contains("Idempotent-Replayed"), "B's create is not a replay of A's");
        Assert.DoesNotContain("Org A private order", bText, StringComparison.Ordinal);
        Assert.DoesNotContain("A's secret detail", bText, StringComparison.Ordinal);

        var bSeen = await ViewAsync(b.Admin, clientId);
        Assert.Equal("Org B own order", (string?)bSeen["title"]);
        Assert.Equal(b.O.Org.SiteId, Guid.Parse((string)bSeen["siteId"]!));
        Assert.Equal("Org A private order", (string?)(await ViewAsync(a.Admin, clientId))["title"]);
        Assert.Equal(1L, await fx.CountAsync(a.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", clientId)));
        Assert.Equal(1L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", clientId)));

        // B posting A's exact body (with A's location and type ids) does not reach A's record: B's own location check refuses it
        var cross = await CreateAsync(b.Admin, aBody);
        Assert.NotEqual(HttpStatusCode.OK, cross.StatusCode);
        Assert.DoesNotContain("A's secret detail", await cross.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // control: A's replay still answers A's own record
        var replay = await OkAsync(await CreateAsync(a.Admin, aBody), "A replays");
        Assert.Equal("Org A private order", (string?)replay["title"]);
    }

    [Fact] // MOB-08-AC4: online create with a client id: the final number is assigned at creation, the client id is kept as the record id (the alias; provisional_alias stays null in 1a), and a cancelled draft's number is never reused
    public async Task MOB08_AC4_GivenClientIdOnline_WhenSavedAndDraftCancelled_ThenNumberAtCreationAndNoReuse()
    {
        var x = await SetupAsync(fx, "r3b-idem-ac4");
        var clientId = Guid.CreateVersion7();
        var body = NewWo(x, id: clientId, title: "Draft to cancel");

        var view = await CreateOkAsync(x.Admin, body);
        var number = (string)view["number"]!;
        Assert.Matches(@"^WO-\d{6}$", number);
        Assert.Equal(clientId, Id(view));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id = @w AND number = @n AND provisional_alias IS NULL", ("w", clientId), ("n", number)));

        var cancelled = await StepAsync(x.Admin, clientId, "cancel", reasonId: await R4Assets.ListValueAsync(fx, x.Org, ListCancel, "duplicate"));
        Assert.Equal("cancelled", (string?)cancelled["status"]);

        // replaying the original create after the cancel answers the original record and takes no number
        var replay = await OkAsync(await CreateAsync(x.Admin, body), "replay after cancel");
        Assert.Equal(number, (string?)replay["number"]);
        Assert.Equal("cancelled", (string?)replay["status"]);

        var next = await CreateOkAsync(x.Admin, NewWo(x, id: Guid.CreateVersion7(), title: "After the cancelled draft"));
        var n = int.Parse(number[3..], System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal($"WO-{n + 1:000000}", (string?)next["number"]);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE number = @n", ("n", number)));
    }

    [Fact] // MOB-08 (negative, unauthorized): a create with a client id and no session answers 401 and writes nothing; the id is never trusted to authorize
    public async Task MOB08_GivenNoSession_WhenPostingWithClientId_Then401AndNothingWritten()
    {
        var x = await SetupAsync(fx, "r3b-idem-anon");
        var clientId = Guid.CreateVersion7();
        var anonymous = new ApiClient(fx.Api);

        var res = await CreateAsync(anonymous, NewWo(x, id: clientId));

        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", clientId)));
    }

    [Fact] // MOB-08-AC1 (another user of the same organization): the record exists once; a second user re-sending the id with the same payload never creates a second record
    public async Task MOB08_AC1_GivenSecondUserSameIdAndPayload_WhenPosted_ThenStillOneRecord()
    {
        var x = await SetupAsync(fx, "r3b-idem-user2");
        var planner = await fx.WoUserAsync(x.O, Modules.Tenancy.Contracts.BaselineRoles.Planner, "idemplan");
        var clientId = Guid.CreateVersion7();
        var body = NewWo(x, id: clientId, title: "Two users one id");
        await CreateOkAsync(x.Admin, body);

        var res = await CreateAsync(planner.Client, body);

        Assert.NotEqual(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", clientId)));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.created", clientId));
    }
}
