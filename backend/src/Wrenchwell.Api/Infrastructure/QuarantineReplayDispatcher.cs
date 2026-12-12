using System.Text.Json;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Api.Infrastructure;

/// <summary>
/// Run 8 R2 (MR8-15-AC2, D13): replays an ACCEPTED quarantined fact op through its OWNING service as the original
/// user. Lives in the API layer because only this layer may reach every module; the quarantine service never
/// interprets op bodies. K8-26: in R2 the time-entry handler exists (the only fact op the mobile app can queue so
/// far); the remaining fact kinds gain their handler in the round that builds their mobile capture - until then an
/// acceptance records the reviewed note (visible, re-entered by the Administrator, never silently dropped).
/// </summary>
public sealed class QuarantineReplayDispatcher(TimeEntryService time) : IQuarantineReplayer
{
    public async Task<QuarantineReplayOutcome> ReplayAsync(QuarantineReplayItem item, string reason, CancellationToken ct = default)
    {
        switch (item.OpKind)
        {
            case "time_entry" when item.Method == "POST" && TimePath(item.Path) is { } workOrderId:
            {
                var body = Body(item.BodyJson);
                var occurred = Date(body, "occurredAt") ?? item.OccurredAt;
                var request = new AddTimeRequest(
                    UserId: null, // the service writes the ORIGINAL user explicitly
                    OccurredAt: occurred,
                    Hours: Number(body, "hours"),
                    Note: Text(body, "note"),
                    LateReason: Text(body, "lateReason") ?? Cap($"Accepted from quarantine: {reason}", 500),
                    Id: GuidOf(body, "id"));
                await time.AddQuarantineAcceptedAsync(workOrderId, request, item.OriginalUserId, ct);
                return QuarantineReplayOutcome.Replayed;
            }

            default:
                return QuarantineReplayOutcome.ReviewedOnly;
        }
    }

    private static Guid? TimePath(string path)
    {
        // POST /api/v1/work-orders/{id}/time (the only replayable time route; starts/stops are device-interactive)
        var parts = path.Trim('/').Split('/');
        return parts is ["api", "v1", "work-orders", var id, "time"] && Guid.TryParse(id, out var g) ? g : null;
    }

    private static JsonElement? Body(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static string? Text(JsonElement? body, string name) =>
        body is { ValueKind: JsonValueKind.Object } b && b.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static decimal? Number(JsonElement? body, string name) =>
        body is { ValueKind: JsonValueKind.Object } b && b.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDecimal() : null;

    private static Guid? GuidOf(JsonElement? body, string name) =>
        Text(body, name) is { } s && Guid.TryParse(s, out var g) ? g : null;

    private static DateTimeOffset? Date(JsonElement? body, string name) =>
        Text(body, name) is { } s && DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    private static string Cap(string s, int max) => s.Length <= max ? s : s[..max];
}
