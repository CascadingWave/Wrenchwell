using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Data.Setup;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Modules.Exports.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tools;

/// <summary>Argument and actor helpers shared by the operations commands (round R6a, packaging and operations).</summary>
internal static class Cli
{
    public static string? Opt(string[] args, string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();

    public static string Req(string[] args, string name, string command) =>
        Opt(args, name) is { Length: > 0 } v ? v : throw new InvalidOperationException($"{command} needs {name} <value>.");

    public static void SystemJob(IServiceProvider sp, string what)
    {
        var actor = sp.GetRequiredService<ActorContext>();
        actor.ActorId = SystemActor.Id;
        actor.ActorKind = ActorKind.SystemJob;
        actor.ActorName = $"{SystemActor.Name} ({what})";
        actor.Source = "job";
    }

    public sealed record OrgRow(Guid Id, string Code, string Name, string Status, string DeploymentMode, string DefaultTimeZone, string DefaultLanguage, string DefaultCurrency);

    /// <summary>The registry columns the application role may read (it has column grants only, PDM Decision 2).</summary>
    public static async Task<OrgRow> OrganizationAsync(IServiceProvider root, string code, CancellationToken ct)
    {
        await using var scope = root.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var _ = db.UnscopedRegistryRead();
        return await db.Set<Organization>().AsNoTracking().Where(o => o.Code == code)
                   .Select(o => new OrgRow(o.Id, o.Code, o.Name, o.Status, o.DeploymentMode, o.DefaultTimeZone, o.DefaultLanguage, o.DefaultCurrency))
                   .SingleOrDefaultAsync(ct)
               ?? throw new InvalidOperationException("No organization with this code.");
    }

    public static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static async Task<string> Sha256FileAsync(string path, CancellationToken ct)
    {
        await using var s = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(s, ct));
    }
}

/// <summary>
/// bootstrap-admin --org &lt;code&gt; --org-name &lt;name&gt; --time-zone &lt;IANA zone&gt; --email &lt;address&gt; --link-file &lt;path&gt; [--name &lt;full name&gt;]
/// One-time first-run step of an installed edition (PLT-01 AC1): creates the first organization (deployment mode
/// installed) with its baseline, and invites its first administrator. The invitation's one-time accept path is the
/// local token: it is written to the link file (never printed, never logged) and the administrator sets a password
/// and enrols the second factor in the browser. Refuses when the installation already has any organization, so it can
/// never add a second administrator behind the application's back; a run that stopped part-way (organization still
/// provisioning, no administrator invited yet) is resumed.
/// </summary>
public static class BootstrapAdmin
{
    public static async Task RunAsync(IServiceProvider root, string[] args, CancellationToken ct = default)
    {
        const string cmd = "bootstrap-admin";
        var code = Cli.Req(args, "--org", cmd).Trim().ToLowerInvariant();
        var orgName = Cli.Req(args, "--org-name", cmd).Trim();
        var zone = Cli.Req(args, "--time-zone", cmd).Trim();
        var email = Cli.Req(args, "--email", cmd).Trim();
        var linkFile = Cli.Req(args, "--link-file", cmd);
        var fullName = Cli.Opt(args, "--name")?.Trim() is { Length: > 0 } n ? n : "First administrator";
        if (!System.Text.RegularExpressions.Regex.IsMatch(code, "^[a-z0-9][a-z0-9-]{1,38}[a-z0-9]$")) throw new InvalidOperationException("--org: use 3 to 40 lower-case letters, digits or hyphens.");
        if (orgName.Length is 0 or > 200) throw new InvalidOperationException("--org-name: 1 to 200 characters.");
        if (!email.Contains('@') || email.Length > 254) throw new InvalidOperationException("--email: give a valid email address.");
        if (File.Exists(linkFile)) throw new InvalidOperationException("--link-file already exists; give a new path (the link is written once).");

        Guid orgId;
        await using (var scope = root.CreateAsyncScope())
        {
            var platform = scope.ServiceProvider.GetService<PlatformDbContext>() ?? throw new InvalidOperationException("WW_Db__OperatorPasswordFile is required for bootstrap-admin.");
            var orgs = await platform.Set<Organization>().AsNoTracking().ToListAsync(ct);
            var same = orgs.SingleOrDefault(o => o.Code == code);
            if (orgs.Any(o => o.Code != code) || (same is not null && same.Status != "provisioning"))
            {
                throw new InvalidOperationException("This installation already has an organization; bootstrap-admin runs only once. Invite administrators in the application, or use break-glass-unlock.");
            }

            if (!await platform.Database.SqlQuery<bool>($"SELECT EXISTS (SELECT 1 FROM pg_timezone_names WHERE name = {zone}) AS \"Value\"").SingleAsync(ct))
            {
                throw new InvalidOperationException("--time-zone: not a known IANA time zone name (for example America/Chicago).");
            }

            if (same is null)
            {
                var org = new Organization
                {
                    Id = Ids.New(), Code = code, Name = orgName, Status = "provisioning", DeploymentMode = "installed", DefaultTimeZone = zone,
                    CreatedBy = SystemActor.Id, UpdatedBy = SystemActor.Id,
                };
                platform.Add(org);
                await platform.SaveChangesAsync(ct);
                orgId = org.Id;
            }
            else
            {
                orgId = same.Id;
                Console.WriteLine($"bootstrap-admin: organization {code} was left in provisioning by an earlier run; resuming");
            }
        }

        var template = new TemplateContent("Installer bootstrap", 1, new Dictionary<string, object?>(), new Dictionary<string, string>(), [], null, null);
        TenantProvisionOutcome outcome;
        await using (var scope = root.CreateAsyncScope())
        {
            outcome = await scope.ServiceProvider.GetRequiredService<ITenantSideEffects>()
                .ProvisionAsync(orgId, orgName, email, fullName, template, new OperatorActor(SystemActor.Id, "installer (bootstrap-admin)", Ids.New(), null), ct);
        }

        if (outcome.InvitationAlreadyIssued || outcome.FirstAdminAcceptPath is null)
        {
            throw new InvalidOperationException("An administrator with this email already exists or was already invited; nothing was changed.");
        }

        await using (var scope = root.CreateAsyncScope())
        {
            var platform = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var org = await platform.Set<Organization>().SingleAsync(o => o.Id == orgId, ct);
            org.Status = "active";
            org.UpdatedBy = SystemActor.Id;
            org.RowVersion++;
            await platform.SaveChangesAsync(ct);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(linkFile))!);
        await using (var fs = new FileStream(linkFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await fs.WriteAsync(Encoding.UTF8.GetBytes(outcome.FirstAdminAcceptPath + "\n"), ct);
        }

        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(linkFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Console.WriteLine($"bootstrap-admin ok: organization {code} active; first administrator invited ({fullName}); " +
                          $"the one-time sign-up path was written to the link file (expires {outcome.FirstAdminInvitationExpiresAt:u}). " +
                          "Open https://<your host><path from the file>, then delete the file.");
    }
}

/// <summary>
/// audit-verify [--org &lt;code&gt;]: recomputes every organization's audit chain (or one) exactly as the nightly job does
/// and writes the verification record. Exit code 1 when any chain has a break. Used after a restore or an import.
/// Run 15 R3 (REC-38, F1623, F1624): audit-verify --signatures runs the one signature integrity service (ISignatureIntegrity.VerifyAllAsync,
/// trigger restore: one app.signature_verification_run row each) for every (or one) organization instead of the chain, and prints the first
/// mismatch's record id, signer user id and signing time (ids and times only, never content); exit code 1 on any mismatch. restore.sh step 8
/// runs the chain, step 8b this option.
/// </summary>
public static class AuditVerify
{
    public static async Task<int> RunAsync(IServiceProvider root, string[] args, CancellationToken ct = default)
    {
        var only = Cli.Opt(args, "--org")?.Trim().ToLowerInvariant();
        var signatures = args.Contains("--signatures");
        List<(Guid Id, string Code)> orgs;
        await using (var scope = root.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            using var _ = db.UnscopedRegistryRead();
            orgs = (await db.Set<Organization>().AsNoTracking().OrderBy(o => o.Code).Select(o => new { o.Id, o.Code }).ToListAsync(ct)).Select(o => (o.Id, o.Code)).ToList();
        }

        if (only is not null) orgs = orgs.Where(o => o.Code == only).ToList();
        if (orgs.Count == 0) throw new InvalidOperationException(only is null ? "No organizations." : "No organization with this code.");
        var breaks = 0;
        var mismatched = 0;
        foreach (var (id, code) in orgs)
        {
            if (signatures)
            {
                // Run 15 R3 (REC-38): every signature of the organization; the first mismatch is named by ids and time only (never record content)
                var s = await root.GetRequiredService<IUnitOfWork>().RunAsync(id, async sp =>
                {
                    Cli.SystemJob(sp, "audit-verify");
                    return await sp.GetRequiredService<Wrenchwell.Modules.Retention.Contracts.ISignatureIntegrity>()
                        .VerifyAllAsync(Wrenchwell.Data.Entities.Run15RecordsR1Values.TriggerRestore, ct);
                }, ct);
                if (s.MismatchCount > 0) mismatched++;
                Console.WriteLine($"audit-verify: {code} signatures {(s.MismatchCount == 0 ? "verified" : "MISMATCH")} ({s.Checked} checked, {s.Verified} verified, {s.MismatchCount} mismatched)");
                if (s.FirstMismatch is { } first)
                {
                    Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"audit-verify: {code} first mismatch: record_id {first.RecordId} signer_user_id {first.SignerUserId} signed_at {first.SignedAt:O} ({first.Store} {first.Kind}: {first.Result})"));
                }

                continue;
            }

            var v = await root.GetRequiredService<IUnitOfWork>().RunAsync(id, async sp =>
            {
                Cli.SystemJob(sp, "audit-verify");
                return await sp.GetRequiredService<AuditChainService>().VerifyAsync(ct);
            }, ct);
            if (v.Result != "intact") breaks++;
            Console.WriteLine($"audit-verify: {code} {v.Result} ({v.EventsChecked} events; {v.Detail}){(v.BreakSeq is { } b ? $" break at {b}" : string.Empty)}");
        }

        if (signatures)
        {
            Console.WriteLine(mismatched == 0
                ? $"audit-verify --signatures ok: {orgs.Count} organization(s), every signature verified"
                : $"audit-verify --signatures FAILED: {mismatched} organization(s) with a signature mismatch");
            return mismatched == 0 ? 0 : 1;
        }

        Console.WriteLine(breaks == 0
            ? $"audit-verify ok: {orgs.Count} organization(s) intact"
            : $"audit-verify FAILED: {breaks} organization(s) with a break");
        return breaks == 0 ? 0 : 1;
    }
}

/// <summary>
/// migrations [--applied]: lists the migrations this release knows (one id per line), or those applied to WW_Db__Name.
/// The restore and upgrade scripts compare a backup's applied list with the release's list (PLT-02 AC5: a backup from a
/// newer version is refused).
/// </summary>
public static class MigrationList
{
    public static async Task RunAsync(DatabaseOptions db, string[] args, CancellationToken ct = default)
    {
        await using var ctx = DatabaseSetup.CreateMigrationContext(db);
        var ids = args.Contains("--applied") ? (await ctx.Database.GetAppliedMigrationsAsync(ct)).ToList() : ctx.Database.GetMigrations().ToList();
        foreach (var id in ids) Console.WriteLine(id);
    }
}

/// <summary>
/// ops-record: writes one row of the operations register (platform.backup_restore_record or platform.upgrade_record,
/// shown on scr-plt-opsregister-list) as ww_operator. Called by scripts/ops after a backup, restore, restore test or upgrade.
///   ops-record --kind backup|restore|restore_test --scope installation|organization [--org code] --outcome succeeded|failed
///              --started ISO --finished ISO --performed-by text [--checksum sha256] [--files-and-audit]
///   ops-record --kind upgrade --from-version v --to-version v --backup-record id --outcome succeeded|failed|rolled_back
///              --started ISO --finished ISO --performed-by text [--notes text]
/// </summary>
public static class OpsRecord
{
    public static async Task RunAsync(IServiceProvider root, string[] args, CancellationToken ct = default)
    {
        const string cmd = "ops-record";
        var kind = Cli.Req(args, "--kind", cmd);
        var outcome = Cli.Req(args, "--outcome", cmd);
        var started = DateTimeOffset.Parse(Cli.Req(args, "--started", cmd), System.Globalization.CultureInfo.InvariantCulture);
        var finished = Cli.Opt(args, "--finished") is { } f ? DateTimeOffset.Parse(f, System.Globalization.CultureInfo.InvariantCulture) : (DateTimeOffset?)null;
        var by = Cli.Req(args, "--performed-by", cmd).Trim();
        if (by.Length > 200) by = by[..200];
        await using var scope = root.CreateAsyncScope();
        var platform = scope.ServiceProvider.GetService<PlatformDbContext>() ?? throw new InvalidOperationException("WW_Db__OperatorPasswordFile is required for ops-record.");
        var id = Ids.New();
        if (kind == "upgrade")
        {
            var notes = Cli.Opt(args, "--notes");
            platform.Add(new UpgradeRecord
            {
                Id = id, FromVersion = Cli.Req(args, "--from-version", cmd), ToVersion = Cli.Req(args, "--to-version", cmd), StartedAt = started, FinishedAt = finished,
                BackupRecordId = Guid.Parse(Cli.Req(args, "--backup-record", cmd)), Outcome = outcome, PerformedBy = by,
                Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Length > 2000 ? notes[..2000] : notes, CreatedBy = SystemActor.Id, UpdatedBy = SystemActor.Id,
            });
        }
        else
        {
            var scopeKind = Cli.Req(args, "--scope", cmd);
            Guid? orgId = null;
            if (scopeKind == "organization")
            {
                var code = Cli.Req(args, "--org", cmd).Trim().ToLowerInvariant();
                orgId = await platform.Set<Organization>().Where(o => o.Code == code).Select(o => (Guid?)o.Id).SingleOrDefaultAsync(ct)
                    ?? throw new InvalidOperationException("No organization with this code.");
            }

            var checksum = Cli.Opt(args, "--checksum")?.Trim().ToLowerInvariant();
            platform.Add(new BackupRestoreRecord
            {
                Id = id, OrgId = orgId, Kind = kind, Scope = scopeKind, StartedAt = started, FinishedAt = finished, Outcome = outcome,
                ContentChecksum = string.IsNullOrEmpty(checksum) ? null : checksum, IncludesFilesAndAudit = args.Contains("--files-and-audit"), PerformedBy = by,
                CreatedBy = SystemActor.Id, UpdatedBy = SystemActor.Id,
            });
        }

        await platform.SaveChangesAsync(ct);
        Console.WriteLine($"ops-record ok: {kind} {outcome} {id}");
    }
}

/// <summary>
/// tenant-export --org &lt;code&gt; --out &lt;empty folder&gt; (PLT-41, PLT-46): produces the organization's complete export
/// with the application's own export service (the same zip as the console's complete export: every tenant table as
/// JSON lines, every stored file, schema.json and a manifest of SHA-256 hashes with the chain result), then writes into
/// the folder: the zip, organization.json (the registry row and the migrations applied at the source, which the zip
/// does not carry), globals.json (the source ids of installation-wide reference rows such as permissions and record
/// types, by natural key, so an import into another installation can map them) and SHA256SUMS over the three files.
/// The export request and completion are audit events of the organization, as in the application.
/// </summary>
public static class TenantExport
{
    public static async Task RunAsync(IServiceProvider root, DatabaseOptions dbo, string[] args, CancellationToken ct = default)
    {
        const string cmd = "tenant-export";
        var code = Cli.Req(args, "--org", cmd).Trim().ToLowerInvariant();
        var outDir = Path.GetFullPath(Cli.Req(args, "--out", cmd));
        if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any()) throw new InvalidOperationException("--out must be a new or empty folder.");
        Directory.CreateDirectory(outDir);
        var org = await Cli.OrganizationAsync(root, code, ct);
        var uow = root.GetRequiredService<IUnitOfWork>();
        var started = DateTimeOffset.UtcNow;

        var manifestId = await uow.RunAsync(org.Id, async sp =>
        {
            Cli.SystemJob(sp, cmd);
            return await sp.GetRequiredService<ExportService>().RequestAsync(
                new ExportRequest(ExportKinds.TenantFull, null, null, null, null, ["electronic"], "Wrenchwell.Tools tenant-export (operations script)"), ct);
        }, ct);

        // claim the queued job (row_version makes the claim atomic); if a running Worker took it first, wait for it
        var claimed = await uow.RunAsync(org.Id, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var job = await db.Set<BackgroundJobRecord>().SingleAsync(j => j.RelatedId == manifestId, ct);
            if (job.Status != "queued") return false;
            job.Status = "running";
            job.StartedAt = DateTimeOffset.UtcNow;
            job.Attempts++;
            try { await db.SaveChangesAsync(ct); return true; }
            catch (DbUpdateException) { return false; }
        }, ct);
        if (claimed)
        {
            try
            {
                await uow.RunAsync(org.Id, async sp =>
                {
                    Cli.SystemJob(sp, cmd);
                    await sp.GetRequiredService<ExportService>().RunTenantFullAsync(manifestId, ct);
                    return 0;
                }, ct);
                await SetJobAsync(uow, org.Id, manifestId, "succeeded", null, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await SetJobAsync(uow, org.Id, manifestId, "failed", ex.GetType().Name + ": " + ex.Message, ct);
                throw;
            }
        }
        else
        {
            Console.WriteLine("tenant-export: the Worker picked up the export; waiting for it to finish");
            for (var i = 0; ; i++)
            {
                var status = await uow.RunAsync(org.Id, sp => sp.GetRequiredService<AppDbContext>().Set<BackgroundJobRecord>()
                    .Where(j => j.RelatedId == manifestId).Select(j => j.Status).SingleAsync(ct), ct);
                if (status == "succeeded") break;
                if (status == "failed" || i > 1800) throw new InvalidOperationException($"The export job ended as {status}.");
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }

        var (zipName, content, rows, fileCount, chain) = await uow.RunAsync(org.Id, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var m = await db.Set<ExportManifest>().AsNoTracking().SingleAsync(x => x.Id == manifestId, ct);
            var read = await sp.GetRequiredService<IFileService>().ReadAsync(m.OutputFileId ?? throw new InvalidOperationException("The export has no output file."), ct)
                ?? throw new InvalidOperationException("The export file is missing from the file store.");
            var result = m.ChainVerificationId is { } v
                ? await db.Set<AuditChainVerification>().Where(x => x.Id == v).Select(x => x.Result).SingleAsync(ct)
                : "not verified";
            return (read.File.OriginalName, read.Content, m.RowCount ?? 0, m.FileCount ?? 0, result);
        }, ct);

        await File.WriteAllBytesAsync(Path.Combine(outDir, zipName), content, ct);
        await using var owner = new NpgsqlConnection(dbo.OwnerConnectionString("wrenchwell-tenant-export"));
        await owner.OpenAsync(ct);
        var migrations = new List<string>();
        await using (var cmdM = new NpgsqlCommand("SELECT \"MigrationId\" FROM platform.__ef_migrations_history ORDER BY \"MigrationId\"", owner))
        await using (var r = await cmdM.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct)) migrations.Add(r.GetString(0));
        }

        DateTimeOffset createdAt;
        await using (var cmdC = new NpgsqlCommand("SELECT created_at FROM platform.organization WHERE id = @id", owner))
        {
            cmdC.Parameters.AddWithValue("id", org.Id);
            createdAt = (DateTimeOffset)(DateTime)(await cmdC.ExecuteScalarAsync(ct))!;
        }

        var organization = new
        {
            format = TenantImport.Format, manifest_id = manifestId, exported_at = started, id = org.Id, code = org.Code, name = org.Name, status = org.Status,
            deployment_mode = org.DeploymentMode, default_time_zone = org.DefaultTimeZone, default_language = org.DefaultLanguage, default_currency = org.DefaultCurrency,
            created_at = createdAt, migrations, zip = zipName,
        };
        var json = new JsonSerializerOptions { WriteIndented = true };
        await File.WriteAllTextAsync(Path.Combine(outDir, "organization.json"), JsonSerializer.Serialize(organization, json), new UTF8Encoding(false), ct);
        var globals = new Dictionary<string, Dictionary<string, string>>();
        foreach (var g in TenantImport.GlobalKeys) globals[g.Table] = await TenantImport.GlobalMapAsync(owner, g, byId: true, ct);
        await File.WriteAllTextAsync(Path.Combine(outDir, "globals.json"), JsonSerializer.Serialize(globals, json), new UTF8Encoding(false), ct);

        var sums = new StringBuilder();
        foreach (var f in new[] { zipName, "organization.json", "globals.json" }) sums.Append(await Cli.Sha256FileAsync(Path.Combine(outDir, f), ct)).Append("  ").Append(f).Append('\n');
        await File.WriteAllTextAsync(Path.Combine(outDir, "SHA256SUMS"), sums.ToString(), new UTF8Encoding(false), ct);
        Console.WriteLine($"tenant-export ok: organization {code}, manifest {manifestId}, {rows} rows, {fileCount} files in the zip, audit chain {chain} at export; written {zipName}, organization.json, globals.json, SHA256SUMS");
    }

    private static Task SetJobAsync(IUnitOfWork uow, Guid org, Guid manifestId, string status, string? detail, CancellationToken ct) =>
        uow.RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var job = await db.Set<BackgroundJobRecord>().SingleAsync(j => j.RelatedId == manifestId, ct);
            job.Status = status;
            job.FinishedAt = DateTimeOffset.UtcNow;
            job.FailureDetail = detail is null ? null : detail.Length > 2000 ? detail[..2000] : detail;
            await db.SaveChangesAsync(ct);
            return 0;
        }, ct);
}
