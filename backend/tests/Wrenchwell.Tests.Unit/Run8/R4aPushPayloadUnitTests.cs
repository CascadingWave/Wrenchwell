using System.Collections;
using System.Reflection;

namespace Wrenchwell.Tests.Unit.Run8;

/// <summary>
/// Run 8 R4a, the pure push payload builder (PLT-27-R8-AC2, D17, R8-45, R8-48; PushAndVersion spec fn-psh-payload). RED FIRST:
/// reached BY NAME so this project compiles before the builder exists.
/// Contract (QA; the Developer rules on a name difference and updates PayloadType/Build below only):
///   public static class Wrenchwell.Modules.Notifications.PushPayload
///     public static IReadOnlyDictionary&lt;string, string&gt; Build(Guid notificationId, string typeCode, string payloadMode, string? workOrderNumber)
///   minimal -> exactly {text: "You have a new notification", notificationId, type}; wo_number -> the same plus {number} when a
///   number is known; any other mode fails closed (minimal keys, or an ArgumentException) - never more text.
/// Spec-accuracy: PH-6 (FunctionalSpec_Wrenchwell_PushAndVersion_v1.md section 5) spells the payload {v, id, t, title, body};
/// the entry's AC2 (keys exactly text, notificationId, type) is encoded here as the binding spec.
/// </summary>
public sealed class R4aPushPayloadUnitTests
{
    private const string PayloadType = "PushPayload";
    private const string Generic = "You have a new notification";

    private static IReadOnlyDictionary<string, string> Build(Guid id, string type, string mode, string? number)
    {
        var asm = typeof(Wrenchwell.Modules.Notifications.Notifier).Assembly;
        var t = asm.GetTypes().FirstOrDefault(x => x.Name == PayloadType);
        Assert.True(t is not null, $"{PayloadType} exists in {asm.GetName().Name}");
        var m = t!.GetMethod("Build", BindingFlags.Public | BindingFlags.Static, [typeof(Guid), typeof(string), typeof(string), typeof(string)]);
        Assert.True(m is not null, "PushPayload.Build(Guid, string, string, string?) exists");
        var result = m!.Invoke(null, [id, type, mode, number]);
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in (IEnumerable)result!)
        {
            var k = (string)kv.GetType().GetProperty("Key")!.GetValue(kv)!;
            dict[k] = kv.GetType().GetProperty("Value")!.GetValue(kv)?.ToString() ?? string.Empty;
        }

        return dict;
    }

    [Fact] // AC2 default mode: exactly the generic line, the opaque id and the type code - a known number is NOT added
    public void Minimal_GivenNumberKnown_WhenBuilt_ThenOnlyGenericKeys()
    {
        var id = Guid.CreateVersion7();
        var p = Build(id, "work_order_assigned", "minimal", "WO-2026-001482");
        Assert.Equal(["notificationId", "text", "type"], p.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(Generic, p["text"]);
        Assert.Equal("work_order_assigned", p["type"]);
        Assert.Equal(id, Guid.Parse(p["notificationId"]));
        Assert.DoesNotContain(p.Values, v => v.Contains("WO-2026", StringComparison.Ordinal));
    }

    [Fact] // AC2 licensee mode: the work order NUMBER is the only addition
    public void WoNumber_GivenNumber_WhenBuilt_ThenNumberAddedOnly()
    {
        var p = Build(Guid.CreateVersion7(), "work_order_emergency", "wo_number", "WO-2026-001482");
        Assert.Equal(["notificationId", "number", "text", "type"], p.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("WO-2026-001482", p["number"]);
        Assert.Equal(Generic, p["text"]); // PS5: an emergency uses the same generic body
    }

    [Fact] // boundary: wo_number with no number known (a non work-order type) adds nothing; an empty or whitespace number adds nothing
    public void WoNumber_GivenNoNumber_WhenBuilt_ThenMinimalKeys()
    {
        foreach (var number in new string?[] { null, string.Empty, "   " })
        {
            var p = Build(Guid.CreateVersion7(), "account_locked", "wo_number", number);
            Assert.Equal(["notificationId", "text", "type"], p.Keys.Order(StringComparer.Ordinal).ToArray());
        }
    }

    [Fact] // fail closed: an unknown mode never yields more than the minimal payload
    public void UnknownMode_WhenBuilt_ThenFailsClosed()
    {
        IReadOnlyDictionary<string, string>? p = null;
        try
        {
            p = Build(Guid.CreateVersion7(), "work_order_assigned", "everything", "WO-2026-001482");
        }
        catch (TargetInvocationException e) when (e.InnerException is ArgumentException)
        {
            return; // refused outright: acceptable
        }

        Assert.Equal(["notificationId", "text", "type"], p!.Keys.Order(StringComparer.Ordinal).ToArray());
    }
}
