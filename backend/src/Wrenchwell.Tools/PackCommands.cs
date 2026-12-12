using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Hosting;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tools;

/// <summary>
/// Run 12 R1b (SAF-14, SAF-15; spec R1 section 2.3.1; S2; F523, F552): the operator commands over the one production loader
/// (<see cref="IPackContentLoader"/>). load-packs loads the shipped content copied with the release (packs/&lt;family folder&gt;) and then the
/// configured folder (Packs:Folder); import-pack &lt;file&gt; [&lt;sig&gt;] verifies a licensee-signed file against Packs:SignedImport:Keys
/// ([{key_id, spki_base64}]) and loads it, in an installed deployment only (the installation profile's deployment mode). No network access.
/// </summary>
public static class PackCommands
{
    public const string KeysSection = "Packs:SignedImport:Keys";

    /// <summary>Run 12 Gate 4 (F1065, F1072): the development/tooling flag that lets load-packs load the configured Packs:Folder unsigned.</summary>
    public const string AllowUnsignedFolderKey = "Packs:AllowUnsignedFolder";

    /// <summary>The shipped Safety (and later) content folders next to the Tools binary (backend/src/Wrenchwell.Packs.Content copied to packs/).</summary>
    public static string ShippedRoot => Path.Combine(AppContext.BaseDirectory, "packs");

    public static async Task<int> LoadAsync(IConfiguration config, DatabaseOptions db)
    {
        await using var sp = PackContentRegistration.PackLoaderServices(db);
        var loader = sp.GetRequiredService<IPackContentLoader>();
        var folders = new List<string>();
        var refused = 0;
        if (Directory.Exists(ShippedRoot)) folders.AddRange(Directory.GetDirectories(ShippedRoot).Order(StringComparer.Ordinal));
        // Run 12 Gate 4 (CSE-30, Developer rulings F1065, F1072; S2 "folder load for shipped packs"): the configured folder is loaded UNSIGNED
        // only behind the explicit development/tooling flag Packs:AllowUnsignedFolder=true; otherwise it is refused here (a licensee's own
        // content goes through import-pack, signed). The shipped content keeps loading unsigned; no API route loads a folder.
        if (config["Packs:Folder"] is { Length: > 0 } configured)
        {
            if (string.Equals(config[AllowUnsignedFolderKey], "true", StringComparison.OrdinalIgnoreCase)) folders.Add(configured);
            else
            {
                Console.WriteLine($"packs: Refused {configured}: unsigned folder loading is a development tool ({AllowUnsignedFolderKey}=true); load a licensee file signed with import-pack");
                refused++;
            }
        }
        else Console.WriteLine("packs: no pack folder configured (Packs:Folder); shipped content only");
        foreach (var folder in folders)
        {
            var report = await loader.LoadFolderAsync(folder);
            foreach (var f in report.Files)
            {
                Console.WriteLine($"packs: {f.Outcome} {f.File} {f.PackCode} {f.Version}{(f.Code is null ? string.Empty : " " + f.Code)}");
                foreach (var p in f.Problems) Console.WriteLine($"packs:   {p.Path} {p.Message}");
                if (f.Outcome == PackFileOutcome.Refused) refused++;
            }
        }

        return refused == 0 ? 0 : 1;
    }

    public static async Task<int> ImportAsync(IConfiguration config, DatabaseOptions db, string[] args)
    {
        var file = args.Skip(1).FirstOrDefault() ?? throw new InvalidOperationException("import-pack needs <file> [<file>.sig].");
        var sig = args.Skip(2).FirstOrDefault() ?? file + ".sig";
        var keys = config.GetSection(KeysSection).GetChildren()
            .Select(k => new PackImportKey(k["key_id"] ?? string.Empty, k["spki_base64"] ?? string.Empty))
            .Where(k => k.KeyId.Length > 0 && k.SpkiBase64.Length > 0).ToList();
        var mode = await DeploymentModeAsync(db);
        await using var sp = PackContentRegistration.PackLoaderServices(db);
        var outcome = await sp.GetRequiredService<IPackContentLoader>().ImportSignedAsync(new PackImportRequest(file, sig, keys, mode));
        Console.WriteLine($"import-pack: {outcome.Outcome} {outcome.File} {outcome.PackCode} {outcome.Version}{(outcome.Code is null ? string.Empty : " " + outcome.Code)}");
        foreach (var p in outcome.Problems) Console.WriteLine($"import-pack:   {p.Path} {p.Message}");
        return outcome.Outcome == PackFileOutcome.Refused ? 1 : 0;
    }

    /// <summary>The existing deployment mode setting (platform.installation_profile.deployment_mode); none recorded reads as unknown (refused).</summary>
    private static async Task<string> DeploymentModeAsync(DatabaseOptions db)
    {
        await using var conn = new NpgsqlConnection(db.OwnerConnectionString("wrenchwell-tools"));
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT deployment_mode FROM platform.installation_profile LIMIT 1", conn);
        return await cmd.ExecuteScalarAsync() as string ?? "unknown";
    }
}
