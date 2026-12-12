using Npgsql;
using Wrenchwell.Data;

namespace Wrenchwell.Tests.Unit;

/// <summary>
/// Run 18 R1 FX18-11 (F1961, RS credentials): Db:SslMode and Db:RootCertificateFile reach the connection strings; with neither set the
/// connection string is exactly today's (no SSL Mode key); an unknown SslMode stops with InvalidOperationException naming Db:SslMode.
/// QA, red first: the two settings exist on DatabaseOptions but are not applied yet. The password file is a random value in a temp folder,
/// deleted after; it is never printed.
/// </summary>
public sealed class Run18RoundR1UnitTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ww-r18-unit-" + Guid.NewGuid().ToString("N"));
    private readonly string _pwFile;

    public Run18RoundR1UnitTests()
    {
        Directory.CreateDirectory(_folder);
        _pwFile = Path.Combine(_folder, "app.pw");
        File.WriteAllText(_pwFile, "Pw" + Guid.NewGuid().ToString("N"));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private DatabaseOptions Options(string? sslMode = null, string? root = null) => new()
    {
        Host = "db.example.test", Port = 5432, Name = "wrenchwell_unit", AppPasswordFile = _pwFile, SslMode = sslMode, RootCertificateFile = root,
    };

    [Fact] // FX18-11 AC1: SslMode VerifyFull and a root certificate file reach the application connection string
    public void FX18_11_AC1_GivenVerifyFullAndRootCertificate_WhenAppConnectionStringBuilt_ThenBothApplied()
    {
        var cs = new NpgsqlConnectionStringBuilder(Options("VerifyFull", @"C:\x\root.pem").AppConnectionString("unit"));
        Assert.Equal(SslMode.VerifyFull, cs.SslMode);
        Assert.Equal(@"C:\x\root.pem", cs.RootCertificate);
    }

    [Fact] // FX18-11 AC1: the same settings reach the owner and admin connection strings (every role connects the same way)
    public void FX18_11_AC1_GivenVerifyFull_WhenOwnerAndAdminConnectionStringsBuilt_ThenApplied()
    {
        var o = Options("VerifyFull", @"C:\x\root.pem");
        o.OwnerPasswordFile = _pwFile;
        o.AdminUser = "wwadmin";
        o.AdminPasswordFile = _pwFile;
        Assert.Equal(SslMode.VerifyFull, new NpgsqlConnectionStringBuilder(o.OwnerConnectionString("unit")).SslMode);
        Assert.Equal(SslMode.VerifyFull, new NpgsqlConnectionStringBuilder(o.AdminConnectionString("postgres", "unit")).SslMode);
    }

    [Fact] // FX18-11 AC2: with neither setting the connection string is exactly today's (no SSL Mode, no Root Certificate key)
    public void FX18_11_AC2_GivenNoSslSettings_WhenAppConnectionStringBuilt_ThenUnchanged()
    {
        var cs = Options().AppConnectionString("unit");
        var today = new NpgsqlConnectionStringBuilder
        {
            Host = "db.example.test", Port = 5432, Database = "wrenchwell_unit", Username = "ww_app", Password = File.ReadAllText(_pwFile).Trim(),
            ApplicationName = "unit", MaxPoolSize = 50, IncludeErrorDetail = false,
        }.ConnectionString;
        Assert.Equal(today, cs);
        Assert.DoesNotContain("SSL Mode", cs, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Root Certificate", cs, StringComparison.OrdinalIgnoreCase);
    }

    [Theory] // FX18-11 AC3: an unknown SslMode stops with InvalidOperationException naming Db:SslMode
    [InlineData("Sometimes")]
    [InlineData("verify-full-ish")]
    public void FX18_11_AC3_GivenInvalidSslMode_WhenConnectionStringBuilt_ThenInvalidOperationNamingSetting(string mode)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Options(mode).AppConnectionString("unit"));
        Assert.Contains("Db:SslMode", ex.Message, StringComparison.Ordinal);
    }
}
