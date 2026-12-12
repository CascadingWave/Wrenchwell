using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R3 (QA, red first): the three new clock and PM allow-list codes (spec 4, 7, 9 "event-code dictionary lines"; Addendum S11; fork F509:
/// the disk shape, snake_case codes mapped to audit actions, both dictionaries updated together). The codes are read as strings so this file
/// compiles before the constants exist. QA reading: document_revision_approved maps to assets.documentrevision.approved (R1 approval event,
/// F509) and work_order_pinned to assets.documentpin.moved (the R1 pin at safety panel acknowledgment, F519); lockout_record_opened maps to the
/// R5 open event the Developer names at R3 build (F509 "decided at R3 build, logged") - here only that both dictionaries agree on it.
/// </summary>
public sealed class InspectionEventCodesTests
{
    public static TheoryData<string, string?> Codes => new()
    {
        { "document_revision_approved", "assets.documentrevision.approved" },
        { "work_order_pinned", "assets.documentpin.moved" },
        { "lockout_record_opened", null },
    };

    [Theory] // spec 4 / S11: each code is allowed by both dictionaries and maps to the same audit action in both
    [MemberData(nameof(Codes))]
    public void S11_GivenNewCode_WhenLookedUp_ThenBothDictionariesAgree(string code, string? action)
    {
        Assert.True(PmEventCodes.IsAllowed(code), $"PmEventCodes allows {code}");
        Assert.True(ClockEventCodes.AuditEventOf.TryGetValue(code, out var clock), $"ClockEventCodes maps {code}");
        Assert.True(PmEventCodes.AuditEventOf.TryGetValue(code, out var pm), $"PmEventCodes maps {code}");
        Assert.Equal(pm, clock);
        Assert.False(string.IsNullOrWhiteSpace(pm), $"{code} names an audit action");
        Assert.Equal(3, pm!.Split('.').Length);
        if (action is not null) Assert.Equal(action, pm);
    }
}
