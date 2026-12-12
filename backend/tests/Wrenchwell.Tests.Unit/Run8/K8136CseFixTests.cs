using System.Linq.Expressions;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Identity;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run8;

/// <summary>
/// Run 8 K8-136 (CSE final review cse_final_f86b3f3.md; Developer red-first). The new members are found by NAME
/// (reflection) so this project keeps building while they do not exist - each test is red with a named reason.
///   F1: POST /mobile/auth/refresh answers EVERY refusal as the same 401 (urn:wrenchwell:problem:unauthenticated, no code).
///       Now the refusal of a caller who proved the refresh token (hash and device match) names the two cases where the
///       person or the device is gone - code user_deactivated, code device_revoked - and every other refusal (expired
///       session, ended session, IP allow-list) stays the plain 401. MobileRefreshRefusal.For(userStatus, deviceStatus).
///   F2: DeviceQuarantineRow carries Replayed; SyncQuarantineItem.Replayed (M210) is set at accept; the device projection
///       answers true only for an accepted item the server really replayed.
///   F4: the offline-grant key is loaded at host start (OfflineGrantKeyCheck, an IHostedService) - a bad key refuses start
///       (K8-131 "an unsealable key refuses start"), instead of a cached first-use exception answering 500 until restart.
/// </summary>
public sealed class K8136CseFixTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("ww-k8136-");

    public void Dispose()
    {
        try { folder.Delete(true); } catch (IOException) { } // a temp folder; best effort
    }

    // ---------------------------------------------------------------- F1
    private static DomainException Refusal(string? userStatus, string? deviceStatus)
    {
        var type = typeof(MobileAuthService).Assembly.GetType("Wrenchwell.Modules.Identity.MobileRefreshRefusal");
        Assert.True(type is not null, "F1 not implemented: Wrenchwell.Modules.Identity.MobileRefreshRefusal");
        var m = type!.GetMethod("For", BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(string)]);
        Assert.True(m is not null, "F1 not implemented: MobileRefreshRefusal.For(string? userStatus, string? deviceStatus)");
        return (DomainException)m!.Invoke(null, [userStatus, deviceStatus])!;
    }

    [Fact] // K8-136 F1 / MOB-21-AC4: a deactivated person is named, so the phone hands the entries to the intake (K8-117 kept)
    public void K8136_F1_GivenDeactivatedUser_WhenRefreshRefused_Then401CodeUserDeactivated()
    {
        var e = Refusal("deactivated", "active");
        Assert.Equal(401, e.Status);
        Assert.Equal("user_deactivated", e.Code);
    }

    [Theory] // K8-136 F1: a revoked or wiping device is named device_revoked (the device-secret intake path, K8-60)
    [InlineData("revoked")]
    [InlineData("wipe_requested")]
    [InlineData("wiped")]
    public void K8136_F1_GivenDeviceGone_WhenRefreshRefused_Then401CodeDeviceRevoked(string deviceStatus)
    {
        var e = Refusal("active", deviceStatus);
        Assert.Equal(401, e.Status);
        Assert.Equal("device_revoked", e.Code);
    }

    [Theory] // K8-136 F1: everything else (expired or ended session, IP allow-list, unknown session) is the plain 401 - no code
    [InlineData("active", "active")]
    [InlineData(null, "active")]
    [InlineData("active", null)]
    [InlineData(null, null)]
    [InlineData("invited", "active")]
    public void K8136_F1_GivenPersonAndDeviceNotGone_WhenRefreshRefused_ThenPlainUnauthenticated(string? userStatus, string? deviceStatus)
    {
        var e = Refusal(userStatus, deviceStatus);
        Assert.IsType<UnauthenticatedException>(e);
        Assert.Null(e.Code);
    }

    // ---------------------------------------------------------------- F2
    [Fact] // K8-136 F2: the device row carries the replay outcome (additive, default false)
    public void K8136_F2_DeviceQuarantineRowCarriesReplayed()
    {
        var row = typeof(Wrenchwell.Modules.Mobile.Contracts.DeviceQuarantineRow);
        var p = row.GetProperty("Replayed");
        Assert.True(p is not null, "F2 not implemented: DeviceQuarantineRow.Replayed");
        Assert.Equal(typeof(bool), p!.PropertyType);
        Assert.True(typeof(SyncQuarantineItem).GetProperty("Replayed") is not null, "F2 not implemented: SyncQuarantineItem.Replayed (M210)");
    }

    public static TheoryData<string, bool?, bool> ProjectionCases() => new()
    {
        { "accepted", true, true },    // a time entry the server replayed
        { "accepted", false, false },  // a signature accepted for re-entry by an administrator
        { "accepted", null, false },   // never read as replayed when unknown
        { "held", null, false },
        { "rejected", null, false },
    };

    [Theory] // K8-136 F2: the device projection answers Replayed only for an accepted item the server really replayed
    [MemberData(nameof(ProjectionCases))]
    public void K8136_F2_GivenItem_WhenProjectedForDevice_ThenReplayedOnlyWhenReallyReplayed(string status, bool? replayed, bool expected)
    {
        var svc = typeof(Wrenchwell.Modules.Mobile.MobileQuarantineService);
        var f = svc.GetField("DeviceRow", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        Assert.True(f is not null, "F2 not implemented: MobileQuarantineService.DeviceRow (the device projection)");
        var projection = ((Expression<Func<SyncQuarantineItem, Wrenchwell.Modules.Mobile.Contracts.DeviceQuarantineRow>>)f!.GetValue(null)!).Compile();
        var item = new SyncQuarantineItem
        {
            OrgId = Guid.NewGuid(), Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), UserId = Guid.NewGuid(), ClientOperationId = "op-1",
            OpKind = "signature", Method = "POST", Path = "/api/v1/work-orders/x/signatures", ReasonCode = "auth_lost", Status = status,
            CreatedAt = DateTimeOffset.UnixEpoch,
        };
        typeof(SyncQuarantineItem).GetProperty("Replayed")!.SetValue(item, replayed);
        var row = projection(item);
        Assert.Equal(expected, (bool)typeof(Wrenchwell.Modules.Mobile.Contracts.DeviceQuarantineRow).GetProperty("Replayed")!.GetValue(row)!);
        Assert.Equal("op-1", row.OpId);
        Assert.Equal(status, row.Status);
    }

    // ---------------------------------------------------------------- F4
    private ServiceProvider Host(out DirectoryInfo keyPath)
    {
        keyPath = folder.CreateSubdirectory("keys");
        var pw = Path.Combine(folder.FullName, "app.pw");
        File.WriteAllText(pw, "unit-test-only");
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Db:Name"] = "ww_unit_k8136", ["Db:AppPasswordFile"] = pw,
            ["DataProtection:KeyPath"] = keyPath.FullName, ["Files:Root"] = folder.CreateSubdirectory("files").FullName,
        }).Build();
        var services = new ServiceCollection();
        var problems = services.AddWrenchwell(cfg, "wrenchwell-unit-k8136");
        Assert.Empty(problems);
        return services.BuildServiceProvider();
    }

    private static IHostedService KeyCheck(ServiceProvider sp)
    {
        var check = sp.GetServices<IHostedService>().FirstOrDefault(h => h.GetType().Name == "OfflineGrantKeyCheck");
        Assert.True(check is not null, "F4 not implemented: no OfflineGrantKeyCheck hosted service is registered by AddWrenchwell");
        return check!;
    }

    [Fact] // K8-136 F4 (K8-131): a key file that cannot be unsealed refuses host start - never a running host that answers 500
    public async Task K8136_F4_GivenUnsealableKeyFile_WhenHostStarts_ThenStartRefused()
    {
        using var sp = Host(out var keyPath);
        var grantFolder = keyPath.CreateSubdirectory("offline-grant");
        File.WriteAllText(Path.Combine(grantFolder.FullName, OfflineGrantSigner.KeyFileName), "not a sealed key");
        var check = KeyCheck(sp);
        await Assert.ThrowsAnyAsync<Exception>(() => check.StartAsync(CancellationToken.None));
    }

    [Fact] // K8-136 F4 control: a good (or first-run) key starts, and the signer then serves its public key
    public async Task K8136_F4_GivenNoKeyYet_WhenHostStarts_ThenKeyCreatedAndServed()
    {
        using var sp = Host(out var keyPath);
        await KeyCheck(sp).StartAsync(CancellationToken.None);
        Assert.True(File.Exists(Path.Combine(keyPath.FullName, "offline-grant", OfflineGrantSigner.KeyFileName)));
        Assert.False(string.IsNullOrWhiteSpace(sp.GetRequiredService<OfflineGrantSigner>().PublicKey.Kid));
    }
}
