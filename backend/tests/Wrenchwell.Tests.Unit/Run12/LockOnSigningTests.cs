using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 R1c (QA, red first): lock on signing (S5f, F501; SAF-18 AC1, AC7). A regulated record whose layout sets lock_on_signing is locked by
/// the signature that completes its last required slot; optional slots never decide; a type without slot rules is locked by its one
/// record-level signature; a type that is not regulated, or whose layout does not lock, is never locked by a signature. Pure rule.
/// </summary>
public sealed class LockOnSigningTests
{
    private static readonly int[] TwoRequired = [1, 2];

    [Fact] // SAF-18-AC1: decided (slot 1) then reviewed (slot 2): slot 1 alone does not lock, slot 2 completes the required slots and locks
    public void SAF18_AC1_GivenTwoRequiredSlots_WhenSlotOneThenTwo_ThenLockOnlyAtTwo()
    {
        Assert.False(PackLockRule.LocksAt(true, true, TwoRequired, [1]));
        Assert.True(PackLockRule.LocksAt(true, true, TwoRequired, [1, 2]));
    }

    [Fact] // the order of signing does not matter for the rule (slot order is the signing service's check): the last required slot completes it
    public void S5f_GivenSlotsSignedOutOfListOrder_WhenComplete_ThenLocks() => Assert.True(PackLockRule.LocksAt(true, true, [1, 2, 3], [3, 1, 2]));

    [Fact] // an optional slot (not in the required set) neither locks nor holds back the lock
    public void S5f_GivenOptionalSlot_WhenSignedOrNot_ThenOnlyRequiredSlotsDecide()
    {
        Assert.False(PackLockRule.LocksAt(true, true, TwoRequired, [1, 3]));
        Assert.True(PackLockRule.LocksAt(true, true, TwoRequired, [1, 2]));
        Assert.True(PackLockRule.LocksAt(true, true, TwoRequired, [1, 2, 3]));
    }

    [Fact] // a type without slot rules signs at record level: its one signature is the final one and locks
    public void S5f_GivenNoSlotRules_WhenRecordLevelSignature_ThenLocks() => Assert.True(PackLockRule.LocksAt(true, true, [], []));

    [Theory] // never for a type that is not regulated or does not lock on signing (spec 2.2: lock_on_signing is valid only for a regulated type)
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void S5f_GivenNotRegulatedOrNoLock_WhenAllSigned_ThenNeverLocks(bool regulated, bool lockOnSigning) =>
        Assert.False(PackLockRule.LocksAt(regulated, lockOnSigning, TwoRequired, [1, 2]));

    [Fact] // boundary: nothing signed on a slotted type never locks
    public void Boundary_GivenNothingSigned_WhenChecked_ThenNoLock() => Assert.False(PackLockRule.LocksAt(true, true, TwoRequired, []));
}
