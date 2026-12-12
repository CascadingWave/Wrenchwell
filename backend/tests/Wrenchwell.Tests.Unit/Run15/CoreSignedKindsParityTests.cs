using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run15;

/// <summary>
/// Run 15 R1 (F1629, Developer): Packs.Contracts cannot reference Work.Contracts, so the closed list of core signed kinds is held twice
/// (CoreSignedKinds for the level read, PackManifestValidation.CoreSignedRecordTypes for the signature_level_suggestions check). This pins them equal.
/// </summary>
public sealed class CoreSignedKindsParityTests
{
    [Fact]
    public void F1629_GivenBothCoreKindLists_WhenCompared_ThenEqual()
    {
        // PackManifestValidation is internal: read the field by reflection
        var t = typeof(PackManifestKeys).Assembly.GetType("Wrenchwell.Packs.Contracts.PackManifestValidation", throwOnError: true)!;
        var held = (string[])t.GetField("CoreSignedRecordTypes", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        Assert.Equal(CoreSignedKinds.SubjectsByRecordType.Keys.OrderBy(k => k, StringComparer.Ordinal), held.OrderBy(k => k, StringComparer.Ordinal));
    }
}
