using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Integration.Infrastructure;

/// <summary>Round R3 helpers: dispatch as a module would, run the worker steps, point an organization at an SMTP sink.</summary>
public static class R3
{
    /// <summary>Calls the notification service the way another module does: inside a unit of work as the system job actor.</summary>
    public static Task<NotifyResult> NotifyAsync(this TestDatabase fx, Guid org, string type, Guid[] recipients, Dictionary<string, string>? data = null,
        string? subjectType = null, Guid? subjectId = null, string? dedupe = null) =>
        fx.RunAsync(org, sp => sp.GetRequiredService<INotifier>().NotifyAsync(new NotifyRequest(type, recipients, data, subjectType, subjectId, dedupe)));

    /// <summary>One outbox delivery run for the organization (what the Worker does each cycle).</summary>
    public static Task<DeliveryRunResult> DeliverAsync(this TestDatabase fx, Guid org) =>
        fx.RunAsync(org, sp => sp.GetRequiredService<OutboxDelivery>().RunAsync());

    /// <summary>The whole notification cycle step of the Worker for one organization (delivery, escalation, job alerts).</summary>
    public static async Task NotificationCycleAsync(this TestDatabase fx, Guid org)
    {
        await using var scope = fx.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<NotificationJobs>().RunAsync(org, CancellationToken.None);
    }

    /// <summary>Makes every waiting outbox message of the organization due now (test stands in for the clock moving on).</summary>
    public static Task<int> MakeOutboxDueAsync(this TestDatabase fx, Guid org) =>
        fx.SuperExecAsync("UPDATE app.outbox_message SET next_attempt_at = now() - interval '1 second', row_version = row_version + 1 WHERE org_id = @o AND status IN ('pending','retrying')", ("o", org));

    /// <summary>Saves the organization's mail settings through the API, pointing at the sink.</summary>
    public static async Task<JsonObject> UseSinkAsync(ApiClient admin, SmtpSink sink, string security = "none", string? account = null, string? secret = null)
    {
        var current = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/settings/mail"));
        var res = await admin.PutAsync("/api/v1/settings/mail", new
        {
            host = "127.0.0.1", port = sink.Port, security, senderName = "Wrenchwell QA", senderAddress = "noreply@qa.test", accountName = account, secret,
            clearSecret = false, rowVersion = (int)current["rowVersion"]!,
        });
        return await R2.OkJsonAsync(res);
    }

    public static async Task<string> TextAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    public static async Task<JsonObject> ProblemAsync(HttpStatusCode expected, HttpResponseMessage res)
    {
        await R2.AssertStatusAsync(expected, res);
        return (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!;
    }

    /// <summary>Wall-clock HH:mm in a time zone, from the database (the same zone data the product uses).</summary>
    public static async Task<TimeOnly> LocalTimeAsync(this TestDatabase fx, string zone)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        var t = await Sql.ScalarAsync<string>(c, "SELECT to_char(now() AT TIME ZONE @z, 'HH24:MI')", ("z", zone));
        return TimeOnly.ParseExact(t, "HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }

    public static Guid NewId() => Ids.New();

    public static async Task<JsonObject> CreatedJsonAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"expected 201, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    /// <summary>A received message as readable text: header folding and quoted-printable soft breaks undone.</summary>
    public static string Unfold(this SinkMessage m) => m.Data.Replace("=\n", string.Empty, StringComparison.Ordinal).Replace("\n ", " ", StringComparison.Ordinal);
}
