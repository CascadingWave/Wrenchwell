using System.Text.Json;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// Run 13 R2 (FL10, FL33; F1217): the pack_settings handler. Items {key, label, type, default, choices?, min?, max?, max_length?, protected}:
/// the protected settings of a pack a site or the organization may change through a reasoned draft and a second administrator's approval
/// (app.pack_site_setting, PackSiteSettingService). Content-held: the item shapes are checked by the manifest validator; the default in force
/// is read from the content version the site's switch-on pinned, so nothing is written at load.
/// </summary>
public sealed class PackSettingsPackHandler : IPackContentHandler
{
    public string Key => "pack_settings";

    public int Order => 16;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => [];

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Run 13b R4 (HCF-40): the site_file handler: an object mapping a section code of the site file packet to a list of record type codes (data
/// read by the packet engine; nothing written at load). Validated with the file and path.
/// </summary>
public sealed class SiteFilePackHandler : IPackContentHandler
{
    public string Key => "site_file";

    public int Order => 53;

    /// <summary>The section codes of the site file packet (PacketSectionRules.SiteFileSections; the structural test keeps the two lists equal).</summary>
    internal static readonly string[] Sections =
    [
        "plan", "plan_checklists", "agency_inspections", "agency_findings", "impairments", "life_safety_tests", "door_rounds", "door_exceptions",
        "editions_and_waivers", "outside_party_reports", "retention", "holds_and_flags",
        "food_calibration", "food_sanitation", "food_corrective_actions", "food_lubricants", "food_reviews", // Run 15 R8 (FDA-52, PD29): appended in the core list's order
    ];

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            yield return new PackProblem(fileName, path, "must be an object of section code to record type codes");
            yield break;
        }

        foreach (var p in value.EnumerateObject())
        {
            if (!Sections.Contains(p.Name, StringComparer.Ordinal))
                yield return new PackProblem(fileName, $"{path}.{p.Name}", "is not a site file section");
            else if (p.Value.ValueKind != JsonValueKind.Array || p.Value.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String))
                yield return new PackProblem(fileName, $"{path}.{p.Name}", "must be a list of record type codes");
        }
    }

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Run 13 R2 (FL11, FLT-34): the request_intake_targets handler. Items {code, record_type, layout, applies_to_class, source, status,
/// auto_convert_setting}: the pack record a staff defect request on an asset of the class becomes (IRequestRecordIntake). Content-held.
/// </summary>
public sealed class RequestIntakeTargetsPackHandler : IPackContentHandler
{
    public string Key => "request_intake_targets";

    public int Order => 52;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => [];

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Run 15 R1 (REC-09, PD6; spec Pack D R1 3.3): the signing_statements handler: items {code, version, effective_from, citation, text_status, body?}
/// read from the pinned content version by SigningStatementResolver (a placeholder is never shown as a statement). Content-held: the manifest
/// validator checks the shapes; nothing is written at load.
/// </summary>
public sealed class SigningStatementsPackHandler : IPackContentHandler
{
    public string Key => "signing_statements";

    public int Order => 58;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => [];

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Run 15 R1 (REC-03, RD2; spec Pack D R1 3.3): the signature_level_suggestions handler: advice only, {record_type, level, citation}; nothing is
/// materialized (the customer confirms or changes a level through the level routes; the pack never decides applicability). Content-held.
/// </summary>
public sealed class SignatureLevelSuggestionsPackHandler : IPackContentHandler
{
    public string Key => "signature_level_suggestions";

    public int Order => 59;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => [];

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}
