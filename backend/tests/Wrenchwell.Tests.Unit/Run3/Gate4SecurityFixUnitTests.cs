using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 Gate 4 security fixes, the pure rules (QA, red first). Contract: Runs/Run3/work/dev_scratch/briefs/G4_fix_contract.md.
/// CSE-8 (F150): the administrators' signature.failures notice is due when the failures inside the window are AT OR ABOVE the notice
/// count, not only equal (parallel failures can jump past the exact count). CSE-1 (F143): which scan statuses hold a file's bytes:
/// pending_scan and infected are held; a staff upload (not_scanned) and a cleared file (clean) are not. FileScan.IsHeld is the
/// Developer's rule type (Wrenchwell.Modules.Files.Contracts); "error" is the Developer's addition and is not asserted here.
/// </summary>
public sealed class Gate4SecurityFixUnitTests
{
    private static readonly SignatureThrottleRules Rules = new(ThrottleCount: 3, WindowMinutes: 10, ThrottleSeconds: 60, NoticeCount: 5);

    [Theory] // CSE-8 / F150: below the count no notice; at the count and above it the notice is due
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(12, true)]
    public void CSE_8_GivenFailuresInWindow_WhenNoticeAsked_ThenDueAtOrAboveThreshold(int failures, bool due) =>
        Assert.Equal(due, SignatureThrottle.NoticeDue(failures, Rules));

    [Theory] // CSE-1 / F143: held = waiting for the safety check or infected; staff uploads (not_scanned) and cleared files are served
    [InlineData("pending_scan", true)]
    [InlineData("infected", true)]
    [InlineData("clean", false)]
    [InlineData("not_scanned", false)]
    [InlineData(null, false)]
    public void CSE_1_GivenScanStatus_WhenAsked_ThenHeldOnlyWhilePendingOrInfected(string? status, bool held) =>
        Assert.Equal(held, FileScan.IsHeld(status));
}
