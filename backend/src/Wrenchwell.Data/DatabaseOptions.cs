using Npgsql;

namespace Wrenchwell.Data;

/// <summary>
/// Database settings (TA section 17). Bound from configuration section "Db" (environment WW_Db__*). The database name has
/// no default anywhere in the product: a missing name stops start-up with the setting named (decision D04).
/// Passwords are only ever read from files (*PasswordFile); they never appear in configuration values, logs or URLs.
/// </summary>
public sealed class DatabaseOptions
{
    public const string Section = "Db";

    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5432;
    public string? Name { get; set; }
    public string AppUser { get; set; } = "ww_app";
    public string? AppPasswordFile { get; set; }
    public string OperatorUser { get; set; } = "ww_operator";
    public string? OperatorPasswordFile { get; set; }
    public string OwnerUser { get; set; } = "ww_owner";
    public string? OwnerPasswordFile { get; set; }
    public string SuperUser { get; set; } = "postgres";
    public string? SuperPasswordFile { get; set; }
    public int MaxPoolSize { get; set; } = 50;

    /// <summary>Run 18 E1a (F1958): the managed-service administrator used by bootstrap-managed (CREATEROLE and CREATEDB, not a
    /// superuser; Azure flexible server or AWS RDS). Empty: <see cref="SuperUser"/> and <see cref="SuperPasswordFile"/> are used.</summary>
    public string? AdminUser { get; set; }
    public string? AdminPasswordFile { get; set; }

    /// <summary>Run 18 (F1961, RS credentials): TLS to the database server. Empty: the driver default (unchanged behaviour).
    /// One of Disable, Allow, Prefer, Require, VerifyCA, VerifyFull. The cloud kits set VerifyFull.</summary>
    public string? SslMode { get; set; }

    /// <summary>Run 18 (F1961): root certificate file (PEM) used to verify the server under VerifyCA or VerifyFull.</summary>
    public string? RootCertificateFile { get; set; }

    public IReadOnlyList<string> Validate(bool needsOperator = false, bool needsOwner = false)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(Name)) missing.Add("Db:Name (WW_Db__Name)");
        if (string.IsNullOrWhiteSpace(AppPasswordFile)) missing.Add("Db:AppPasswordFile (WW_Db__AppPasswordFile)");
        if (needsOperator && string.IsNullOrWhiteSpace(OperatorPasswordFile)) missing.Add("Db:OperatorPasswordFile (WW_Db__OperatorPasswordFile)");
        if (needsOwner && string.IsNullOrWhiteSpace(OwnerPasswordFile)) missing.Add("Db:OwnerPasswordFile (WW_Db__OwnerPasswordFile)");
        // Gate 4 (CSE-B-6): an invalid TLS mode is named at start-up, not at the first connection
        if (!string.IsNullOrWhiteSpace(SslMode) && !SslModes.Any(m => string.Equals(m, SslMode.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            missing.Add("Db:SslMode (WW_Db__SslMode: Disable, Allow, Prefer, Require, VerifyCA or VerifyFull)");
        }
        return missing;
    }

    public string RequireName() =>
        string.IsNullOrWhiteSpace(Name) ? throw new InvalidOperationException("Setting Db:Name (WW_Db__Name) is required; there is no default database name.") : Name;

    public string AppConnectionString(string applicationName) => Build(AppUser, AppPasswordFile, RequireName(), applicationName);

    public string OperatorConnectionString(string applicationName) => Build(OperatorUser, OperatorPasswordFile, RequireName(), applicationName);

    public string OwnerConnectionString(string applicationName) => Build(OwnerUser, OwnerPasswordFile, RequireName(), applicationName);

    public string SuperConnectionString(string database, string applicationName) => Build(SuperUser, SuperPasswordFile, database, applicationName);

    /// <summary>Run 18 (F1958): the managed administrator's connection (AdminUser, else SuperUser).</summary>
    public string AdminConnectionString(string database, string applicationName) =>
        string.IsNullOrWhiteSpace(AdminUser) ? SuperConnectionString(database, applicationName) : Build(AdminUser, AdminPasswordFile, database, applicationName);

    /// <summary>The login name bootstrap-managed acts as.</summary>
    public string AdminLogin => string.IsNullOrWhiteSpace(AdminUser) ? SuperUser : AdminUser;

    private string Build(string user, string? passwordFile, string database, string applicationName)
    {
        if (string.IsNullOrWhiteSpace(passwordFile))
        {
            throw new InvalidOperationException($"A password file for database user {user} is required (Db:*PasswordFile).");
        }

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = Host,
            Port = Port,
            Database = database,
            Username = user,
            Password = ReadSecretFile(passwordFile),
            ApplicationName = applicationName,
            MaxPoolSize = MaxPoolSize,
            IncludeErrorDetail = false,
        };
        // Run 18 (F1961): TLS settings only when configured, so an installation without them keeps today's connection string
        if (!string.IsNullOrWhiteSpace(SslMode)) builder.SslMode = ParseSslMode(SslMode);
        if (!string.IsNullOrWhiteSpace(RootCertificateFile)) builder.RootCertificate = RootCertificateFile.Trim();
        return builder.ConnectionString;
    }

    private static readonly string[] SslModes = ["Disable", "Allow", "Prefer", "Require", "VerifyCA", "VerifyFull"];

    private static Npgsql.SslMode ParseSslMode(string value)
    {
        var name = SslModes.FirstOrDefault(m => string.Equals(m, value.Trim(), StringComparison.OrdinalIgnoreCase))
                   ?? throw new InvalidOperationException("Setting Db:SslMode (WW_Db__SslMode) must be one of " + string.Join(", ", SslModes) + ".");
        return Enum.Parse<Npgsql.SslMode>(name);
    }

    public static string ReadSecretFile(string path)
    {
        if (!File.Exists(path)) throw new InvalidOperationException("A configured password file does not exist (path not shown).");
        return File.ReadAllText(path).Trim();
    }
}
