using Wrenchwell.Modules.Notifications.Contracts;

namespace Wrenchwell.Modules.Notifications;

/// <summary>
/// The push payload builder (PLT-27-R8-AC2, D17, R8-45, R8-48; key names per K8-57(2)). Pure: the lock screen shows only the
/// generic line; the app uses only the opaque notification id and fetches the detail after unlock. Payload mode wo_number
/// adds the work order NUMBER and nothing else; any other mode fails closed to the minimal keys.
/// </summary>
public static class PushPayload
{
    public const string GenericText = "You have a new notification";

    public static IReadOnlyDictionary<string, string> Build(Guid notificationId, string typeCode, string payloadMode, string? workOrderNumber)
    {
        var payload = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["text"] = GenericText,
            ["notificationId"] = notificationId.ToString(),
            ["type"] = typeCode,
        };
        if (payloadMode == PushProviders.PayloadWoNumber && !string.IsNullOrWhiteSpace(workOrderNumber)) payload["number"] = workOrderNumber.Trim();
        return payload;
    }
}
