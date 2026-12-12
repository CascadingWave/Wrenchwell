using System.Text.Json;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Modules.Inventory;

/// <summary>
/// Run 15 R6 (FDA-24 to FDA-28; spec Pack D R6 3.2): the calibration_profile handler. One object per pack content (code, kinds, required fields of a
/// closed list, the tolerance modes, the tolerance parameter set, the out-of-tolerance handling and the return rule). Content-held: the manifest
/// validator checks its shape and its references inside the file; CalibrationProfileReads reads it from the content in force at a site, so nothing
/// is written at load. Core code names no pack: the profile is found by its key, never by a pack code.
/// </summary>
public sealed class CalibrationProfilePackHandler : IPackContentHandler
{
    public const string ManifestKey = "calibration_profile";

    public string Key => ManifestKey;

    public int Order => 95;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) yield return new PackProblem(fileName, path, "must be one calibration profile object");
    }

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}
