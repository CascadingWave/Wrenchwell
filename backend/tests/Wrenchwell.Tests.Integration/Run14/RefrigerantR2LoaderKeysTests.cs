using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run14.R14;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R2 regression (QA H8, after the E2E finding of 2026-11-24: Tools load-packs refused content 1.0.1 with pack_content_invalid,
/// "calculation_parameter_sets / calculation_test_vectors has no handler in this build"; Developer fix F1381). The STANDALONE loader the install
/// and upgrade commands use (PackContentRegistration.PackLoaderServices, the Tools path, not the API host) must handle every top-level content key
/// of the shipped hvac_refrigerant.pack.json, and loading the shipped folder through it must never be refused. The API host's loader passing
/// is not enough: the two service graphs are built separately.
/// </summary>
public sealed class RefrigerantR2LoaderKeysTests(TestDatabase fx)
{
    private static string[] ContentKeys() =>
        [.. Content(HvacRoot()).Select(p => p.Key).Where(k => !PackManifestKeys.Metadata.Contains(k))];

    [Fact] // F1381 / RC1: the Tools loader's Schema.HandledKeys contains every content key of the shipped file (calculation_parameter_sets and calculation_test_vectors included)
    public async Task F1381_GivenToolsLoader_WhenSchemaRead_ThenEveryShippedKeyHandled()
    {
        await using var sp = PackContentRegistration.PackLoaderServices(fx.Db);
        var schema = sp.GetRequiredService<IPackContentLoader>().Schema;
        var keys = ContentKeys();
        Assert.Contains("calculation_parameter_sets", keys); // detector control: the R2 keys are in the file
        Assert.Contains("calculation_test_vectors", keys);
        var missing = keys.Where(k => !schema.HandledKeys.Contains(k)).ToList();
        Assert.True(missing.Count == 0, "content keys without a handler in the Tools loader: " + string.Join(", ", missing));
    }

    [Fact] // F1381: loading the shipped hvac_refrigerant folder through the Tools loader is Loaded or Unchanged, never refused (pack_content_invalid)
    public async Task F1381_GivenToolsLoader_WhenShippedFolderLoaded_ThenNotRefused()
    {
        _ = HvacRoot();
        await using var sp = PackContentRegistration.PackLoaderServices(fx.Db);
        var report = await sp.GetRequiredService<IPackContentLoader>().LoadFolderAsync(HvacFolder);
        Assert.NotEmpty(report.Files);
        Assert.All(report.Files, f => Assert.True(f.Outcome is PackFileOutcome.Loaded or PackFileOutcome.Unchanged,
            "the Tools loader loads the shipped HVAC content: " + Run12.R12Pack.Show(f)));
    }
}
