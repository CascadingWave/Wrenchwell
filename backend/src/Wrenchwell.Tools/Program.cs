using Microsoft.Extensions.Configuration;
using Wrenchwell.Data;
using Wrenchwell.Data.Setup;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Tools;

// Wrenchwell.Tools: install and upgrade steps (TA section 14). Settings come from environment variables WW_* only
// (for example WW_Db__Name, WW_Db__OwnerPasswordFile). There is no default database name (D04).
//   bootstrap [--create-database]   superuser: roles, database owner, connect grants (D03)
//   bootstrap-managed [--create-database]  managed administrator (CREATEROLE, CREATEDB; no superuser): same roles and result (Run 18, E1a)
//   bootstrap-verify [--role r]...  ww_owner: PASS/FAIL per role and table class (no superuser, no BYPASSRLS, FORCE RLS); exit 1 on a FAIL
//   migrate                         ww_owner: EF migrations, audit partitions, idempotent system seed (D19)
//   partitions [--ahead N]          ww_owner: audit partitions ahead
//   load-packs                      ww_owner: shipped pack content (packs/) and Packs:Folder through the pack loader (Run 12 R1b)
//   import-pack <file> [<sig>]      ww_owner: a licensee-signed pack file (Packs:SignedImport:Keys; installed deployments only)
//   recreate-database --confirm <name> superuser: drop and create the local dev database (reset)
//   seed-dev --password-file <path> ww_operator + ww_app: two demo organizations (local only)
//   seed-perf --password-file <path> [--org perf8 --work-orders 200 --assets 300 --parts 25000 --devices 500]  Run 8 MR8-27 performance organization (local only)
//   break-glass-unlock --org c --email e --reason r  ww_app: clear a locked-out administrator's lockout (audited)
//   create-operator --email e --name n --password-file <path>  ww_operator: bootstrap console administrator (no default credentials)
// Operations commands (R6a; called by scripts/ops, see docs/install/README.md):
//   bootstrap-admin --org c --org-name n --time-zone z --email e --link-file <path> [--name n]  first organization + administrator invitation, once
//   audit-verify [--org c]          recompute the audit chain of every (or one) organization; exit 1 on a break
//   audit-verify --signatures [--org c]  verify every signature (Run 15 R3, REC-38); exit 1 on a mismatch, naming the first
//   migrations [--applied]          migrations this release knows, or those applied to WW_Db__Name
//   ops-record --kind ... --outcome ... --started ... --performed-by ...  one operations register row (backup, restore, restore test, upgrade)
//   tenant-export --org c --out <empty folder>                 complete organization export + organization.json, globals.json, SHA256SUMS
//   tenant-import --org c --from <folder> [--admin-email e --admin-password-file p]  load that export into a clean database (superuser)
//   files-archive --out <tar>       Run 18: every stored file through the configured provider into one tar (SHA-256 checked)
//   files-restore --from <tar>      Run 18: put a files-archive tar back (keys and hashes checked; nothing overwritten)
//   backup-put --from <folder>      Run 18: copy a finished backup folder to the AzureBlob/S3 backup container (write-once)
//   backup-get --name <folder> --to <parent>  Run 18: copy a backup back and verify its SHA256SUMS
//   dp-keys-rotate --backup-dir <folder outside the key folder>  C-15: re-protect plaintext Data Protection keys with the configured certificate
var config = new ConfigurationBuilder().AddEnvironmentVariables("WW_").Build();
var db = config.GetSection(DatabaseOptions.Section).Get<DatabaseOptions>() ?? new DatabaseOptions();
var command = args.FirstOrDefault() ?? "help";

try
{
    db.RequireName();
    switch (command)
    {
        case "bootstrap":
            await DatabaseSetup.BootstrapAsync(db, args.Contains("--create-database"));
            Console.WriteLine($"bootstrap ok: roles ww_owner, ww_app, ww_operator; database {db.Name} owned by ww_owner");
            break;
        case "bootstrap-managed":
            // Run 18 E1a (F1958): Azure flexible server, Amazon RDS: the administrator from WW_Db__AdminUser / WW_Db__AdminPasswordFile
            await DatabaseSetup.BootstrapManagedAsync(db, args.Contains("--create-database"));
            Console.WriteLine($"bootstrap-managed ok: roles ww_owner, ww_app, ww_operator, ww_reporting; database {db.Name} owned by ww_owner; administrator {db.AdminLogin} holds no SET or INHERIT membership in ww_owner (the ADMIN option a managed service gives the creator of a role stays)");
            break;
        case "bootstrap-verify":
        {
            // Run 18 E1a B2 (F1958): read-only catalog checks as ww_owner; one line per check, exit 1 when any line fails
            var extra = args.Select((a, i) => (a, i)).Where(x => x.a == "--role" && x.i + 1 < args.Length).Select(x => args[x.i + 1]).ToList();
            var report = await DatabaseVerify.VerifyAsync(db, extra);
            foreach (var l in report.Lines) Console.WriteLine($"{(l.Pass ? "PASS" : "FAIL")}  {l.Check} | {l.Subject} | {l.Detail}");
            Console.WriteLine(report.Passed ? "bootstrap-verify: PASS" : "bootstrap-verify: FAIL");
            return report.Passed ? 0 : 1;
        }
        case "migrate":
            var applied = await DatabaseSetup.MigrateAsync(db);
            Console.WriteLine($"migrate ok: {applied.Count} migration(s) applied{(applied.Count > 0 ? ": " + string.Join(", ", applied) : string.Empty)}");
            var made = await DatabaseSetup.EnsureAuditPartitionsAsync(db, 3);
            Console.WriteLine($"partitions ok: {made.Created} created");
            foreach (var line in made.WarningLines()) Console.WriteLine(line); // Run 16 R4 (FX16-14)
            await SystemSeeder.SeedAsync(db);
            Console.WriteLine("system seed ok");
            await PackCommands.LoadAsync(config, db); // Run 12 R1b (F523): a refused file is reported; existing content stays active
            break;
        case "load-packs":
            // Run 12 R1b (F523, F552): the shipped content and the configured folder through the one IPackContentLoader; exit 1 when a file is refused
            return await PackCommands.LoadAsync(config, db);
        case "import-pack":
            // Run 12 R1b (S2, SAF-14 AC2): import-pack <file> [<sig>]: keys from Packs:SignedImport:Keys, installed deployments only (IPackContentLoader)
            return await PackCommands.ImportAsync(config, db, args);
        case "partitions":
            var ahead = args.SkipWhile(a => a != "--ahead").Skip(1).Select(int.Parse).FirstOrDefault(3);
            var parts = await DatabaseSetup.EnsureAuditPartitionsAsync(db, ahead);
            Console.WriteLine($"partitions ok: {parts.Created} created");
            foreach (var line in parts.WarningLines()) Console.WriteLine(line); // Run 16 R4 (FX16-14)
            break;
        case "audit-repartition-default":
        {
                // Run 17 R2 (FX17-20, F1912): moves audit rows of skipped months out of the default partition by detach and attach (no row touched,
                // no guard lifted); a dry run unless --apply; refuses (and changes nothing) when the months are not contiguous or a partition overlaps
                // Run 17 R2 fix (R2F-1, F1912): each organization with rows in the default has its chain verified before (refusal chain_broken) and after
                var rpServices = new ServiceCollection();
                var rpProblems = rpServices.AddWrenchwell(config, "wrenchwell-tools");
                if (rpProblems.Count > 0) throw new InvalidOperationException("missing settings: " + string.Join(", ", rpProblems));
                await using var rpSp = rpServices.BuildServiceProvider();
                var uow = rpSp.GetRequiredService<IUnitOfWork>();
                var moved = await AuditDefaultRepartition.RunAsync(db, args.Contains("--apply"), default,
                    async (org, token) => (await uow.RunAsync(org, sp => sp.GetRequiredService<Wrenchwell.Modules.Audit.Contracts.IAuditChain>().VerifyAsync(token), token)).Result == "intact",
                    // Run 17 Gate 4 (G4-2): one audit record per organization whose rows moved, by the system actor (the operator command), with the
                    // months and the row counts; written after the commit in that organization's own scope, so it joins its chain
                    async (org, result, token) => await uow.RunAsync(org, async sp =>
                    {
                        var actor = sp.GetRequiredService<Wrenchwell.SharedKernel.ActorContext>();
                        actor.ActorId = Wrenchwell.SharedKernel.SystemActor.Id;
                        actor.ActorKind = Wrenchwell.SharedKernel.ActorKind.SystemJob;
                        actor.ActorName = $"{Wrenchwell.SharedKernel.SystemActor.Name} (audit-repartition-default)";
                        actor.Source = "job";
                        await sp.GetRequiredService<Wrenchwell.Modules.Audit.Contracts.IAuditWriter>().WriteAsync(new Wrenchwell.Modules.Audit.Contracts.AuditEntry(
                            AuditDefaultRepartition.MovedAction, "audit_partition", org, null,
                            new { months = result.Months, rowsMoved = result.RowsByOrganization.GetValueOrDefault(org), defaultRowsAfter = result.DefaultRowsAfter },
                            "Operator command audit-repartition-default: default-partition rows attached unchanged as their months' partition"), token);
                        return true;
                    }, token));
                Console.WriteLine(moved.RefusalCode is { } why
                    ? $"audit repartition refused: {why} (months {string.Join(", ", moved.Months)}; {moved.DefaultRowsBefore} row(s) in the default; nothing changed)"
                    : moved.Applied
                        ? $"audit repartition applied: months {string.Join(", ", moved.Months)}; {moved.DefaultRowsBefore} row(s) attached unchanged; default now {moved.DefaultRowsAfter}"
                        : $"audit repartition dry run (read-only, no lock): months {string.Join(", ", moved.Months)}; {moved.DefaultRowsBefore} row(s) would be attached unchanged (run with --apply in a maintenance window)");
                // Run 17 Gate 4 (G4-1): a move whose chains do not verify afterwards is a failure of the command, not a warning (exit code 3)
                if (moved.ChainIntactAfter == false)
                {
                    Console.WriteLine("audit repartition: FAILED the audit chain did not verify after the move; run the audit verification and investigate");
                    return 3;
                }

                // Gate 4 self-close review round 2 (CR2-5): the move is committed, but an organization's record could not be written (exit code 4)
                if (moved.RecordFailures.Count > 0)
                {
                    Console.WriteLine($"audit repartition: FAILED to write the move record for organization(s) {string.Join(", ", moved.RecordFailures)}; write the record by hand and investigate");
                    return 4;
                }

                if (moved.RefusalCode is not null && moved.RefusalCode != AuditDefaultRepartition.NothingToMove) return 1;
        }

            break;
        case "recreate-database":
            // local development reset only: the name must be repeated on the command line and be run-scoped
            var confirm = args.SkipWhile(a => a != "--confirm").Skip(1).FirstOrDefault();
            if (confirm != db.Name) throw new InvalidOperationException("recreate-database needs --confirm <the WW_Db__Name value>.");
            if (!db.Name!.StartsWith("wrenchwell_", StringComparison.Ordinal)) throw new InvalidOperationException("Only wrenchwell_* development databases can be recreated.");
            await DatabaseSetup.RecreateDatabaseAsync(db);
            Console.WriteLine($"recreate-database ok: {db.Name} dropped and created empty");
            break;
        case "seed-dev":
            DevSeedGuard.EnsureDevDatabase(db.Name); // Run 17 R4 (S17-20): demo users with known passwords only in a run-scoped dev database
            var pwFile = args.SkipWhile(a => a != "--password-file").Skip(1).FirstOrDefault()
                ?? throw new InvalidOperationException("seed-dev needs --password-file <path> (the dev users' password, never committed).");
            var services = new ServiceCollection();
            var problems = services.AddWrenchwell(config, "wrenchwell-tools");
            if (problems.Count > 0) throw new InvalidOperationException("missing settings: " + string.Join(", ", problems));
            await using (var sp = services.BuildServiceProvider())
            {
                await DevSeed.RunAsync(sp, pwFile);
            }

            break;
        case "seed-perf":
            // Run 8 MR8-27: the dedicated performance organization (local run-scoped dev database only; DevSeed.Perf.cs)
            DevSeedGuard.EnsureDevDatabase(db.Name); // Run 17 R4 (S17-20)
            var perfPw = args.SkipWhile(a => a != "--password-file").Skip(1).FirstOrDefault()
                ?? throw new InvalidOperationException("seed-perf needs --password-file <path> (the dev users' password, never committed).");
            var perfOptions = DevSeedPerf.ParseOptions(args);
            var perfServices = new ServiceCollection();
            var perfProblems = perfServices.AddWrenchwell(config, "wrenchwell-tools");
            if (perfProblems.Count > 0) throw new InvalidOperationException("missing settings: " + string.Join(", ", perfProblems));
            await using (var sp = perfServices.BuildServiceProvider())
            {
                await DevSeedPerf.RunAsync(sp, perfPw, perfOptions);
            }

            break;
        case "break-glass-unlock":
            var bgServices = new ServiceCollection();
            var bgProblems = bgServices.AddWrenchwell(config, "wrenchwell-tools");
            if (bgProblems.Count > 0) throw new InvalidOperationException("missing settings: " + string.Join(", ", bgProblems));
            await using (var sp = bgServices.BuildServiceProvider())
            {
                await BreakGlass.RunAsync(sp, args);
            }

            break;
        case "create-operator":
            var opServices = new ServiceCollection();
            var opProblems = opServices.AddWrenchwell(config, "wrenchwell-tools");
            if (opProblems.Count > 0) throw new InvalidOperationException("missing settings: " + string.Join(", ", opProblems));
            await using (var sp = opServices.BuildServiceProvider())
            {
                await CreateOperator.RunAsync(sp, args);
            }

            break;
        case "migrations":
            await MigrationList.RunAsync(db, args);
            break;
        case "dp-keys-rotate":
            return DpKeysRotate.Run(config, args);
        case "bootstrap-admin":
        case "audit-verify":
        case "ops-record":
        case "tenant-export":
        case "tenant-import":
        case "files-archive":
        case "files-restore":
        case "backup-put":
        case "backup-get":
            var opsServices = new ServiceCollection();
            var opsProblems = opsServices.AddWrenchwell(config, "wrenchwell-tools");
            if (opsProblems.Count > 0) throw new InvalidOperationException("missing settings: " + string.Join(", ", opsProblems));
            await using (var sp = opsServices.BuildServiceProvider())
            {
                switch (command)
                {
                    case "bootstrap-admin": await BootstrapAdmin.RunAsync(sp, args); break;
                    case "audit-verify": return await AuditVerify.RunAsync(sp, args);
                    case "ops-record": await OpsRecord.RunAsync(sp, args); break;
                    case "tenant-export": await TenantExport.RunAsync(sp, db, args); break;
                    case "tenant-import": return await TenantImport.RunAsync(sp, config, db, args);
                    // Run 18 R2 (E1b C4, F1966): stored files and backups through the configured provider (Local, AzureBlob or S3)
                    case "files-archive":
                        Console.WriteLine($"files-archive ok: {await StorageMaintenance.ArchiveFilesAsync(sp, Arg(args, "--out"))} file(s); rows without an object listed in the .missing.txt beside it");
                        break;
                    case "files-restore":
                        var (written, skipped) = await StorageMaintenance.RestoreFilesAsync(sp, Arg(args, "--from"));
                        Console.WriteLine($"files-restore ok: {written} written, {skipped} already present");
                        break;
                    case "backup-put":
                        Console.WriteLine($"backup-put ok: {await StorageMaintenance.PutBackupAsync(sp, Arg(args, "--from"))} object(s) in the backup container");
                        break;
                    case "backup-get":
                        Console.WriteLine($"backup-get ok: {await StorageMaintenance.GetBackupAsync(sp, Arg(args, "--name"), Arg(args, "--to"))} file(s), SHA256SUMS verified");
                        break;
                }
            }

            break;
        default:
            Console.WriteLine("usage: Wrenchwell.Tools bootstrap [--create-database] | migrate | load-packs | import-pack <file> [<sig>] | partitions [--ahead N] | seed-dev --password-file <path> | create-operator --email <e> --name <n> --password-file <path> | break-glass-unlock --org <code> --email <e> --reason <text> [--clear-ip-allow]");
            Console.WriteLine("       operations: bootstrap-admin --org <code> --org-name <name> --time-zone <zone> --email <e> --link-file <path> [--name <n>] | audit-verify [--signatures] [--org <code>] | migrations [--applied] | ops-record --kind <k> --outcome <o> --started <iso> --performed-by <text> [...] | tenant-export --org <code> --out <folder> | tenant-import --org <code> --from <folder> [--admin-email <e> --admin-password-file <path>] | files-archive --out <tar> | files-restore --from <tar> | backup-put --from <folder> | backup-get --name <folder> --to <parent> | dp-keys-rotate --backup-dir <folder>");
            return command == "help" ? 0 : 2;
    }

    return 0;
}
catch (Exception ex)
{
    // never echo connection strings; Npgsql messages do not carry passwords
    Console.Error.WriteLine($"{command} failed: {ex.GetType().Name}: {ex.Message}");
    for (var inner = ex.InnerException; inner is not null; inner = inner.InnerException) Console.Error.WriteLine($"  caused by {inner.GetType().Name}: {inner.Message}");
    return 1;
}

// Pack content (Run 12 R1b, F523): the shipped folders and Packs:Folder (WW_Packs__Folder) go through IPackContentLoader in PackCommands;
// a refused file is reported by path and leaves existing content active (PLT-37 AC4); signed import keys: Packs:SignedImport:Keys.

// Run 18 R2: the value after a named option (required)
static string Arg(string[] args, string name) =>
    args.SkipWhile(a => a != name).Skip(1).FirstOrDefault() is { Length: > 0 } v ? v : throw new ArgumentException($"{name} <value> is required.");
