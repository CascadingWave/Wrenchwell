using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Meters;
using Wrenchwell.Modules.Meters.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tools;

/// <summary>
/// Round R5 development seed for meters (synthetic data only), organization "acme": a running-hours meter on CWP-01 and
/// an odometer on VAN-01 (rollover at 1,000,000 miles), each with one reading a day over the last 30 days, recorded
/// through the reading service (so epochs, flags and audit events are real). The van's latest reading is a mistyped
/// lower value, so the demo shows a flagged decrease that needs a reason and its data-quality item. Idempotent:
/// skipped when CWP-01 already has a "Running hours" meter.
/// </summary>
public static class DevSeedMeters
{
    private sealed record SeedMeter(string AssetTag, string Name, string Kind, string Unit, decimal? Rollover, decimal Start, decimal[] Daily);

    private static readonly SeedMeter[] Meters =
    [
        new("CWP-01", "Running hours", MeterKinds.Cumulative, "hours", null, 4012.5m, [16m, 18.5m, 15m, 20m, 17.5m, 16m]),
        new("VAN-01", "Odometer", MeterKinds.Cumulative, "miles", 1_000_000m, 52_310m, [84m, 61m, 0m, 112m, 47m, 96m, 73m]),
    ];

    public static async Task RunAsync(IServiceProvider root, Guid orgId, string orgCode, CancellationToken ct = default)
    {
        if (orgCode != "acme") return;
        var uow = root.GetRequiredService<IUnitOfWork>();
        var seeded = await uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var cwp = await db.Set<Asset>().Where(a => a.TagNormalized == "cwp-01").Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
            if (cwp is null) return "assets missing; meters skipped";
            if (await db.Set<Meter>().AnyAsync(m => m.AssetId == cwp && m.NameNormalized == "running hours", ct)) return "meters already seeded; left unchanged";

            var planner = await db.Set<AppUser>().Where(u => u.EmailNormalized == "planner@acme.test").Select(u => (Guid?)u.Id).SingleOrDefaultAsync(ct);
            if (planner is { } plannerId) sp.GetRequiredService<ActorContext>().SetUser(orgId, plannerId, "Pat Planner", null);
            var meters = sp.GetRequiredService<MeterService>();
            var readings = sp.GetRequiredService<MeterReadingService>();
            var access = sp.GetRequiredService<MeterAccess>();
            var lookups = await meters.LookupsAsync(ct);
            var now = DateTimeOffset.UtcNow;
            var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddHours(13); // early morning in the US sites
            var count = 0;
            foreach (var s in Meters)
            {
                var assetId = await db.Set<Asset>().Where(a => a.TagNormalized == s.AssetTag.ToLowerInvariant()).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(ct);
                if (assetId is null) continue;
                var unit = lookups.Units.Single(u => u.Code == s.Unit);
                var created = await meters.CreateAsync(assetId.Value, new CreateMeter(s.Name, s.Kind, unit.Id, MeterSources.Manual, s.Rollover, null, null), ct);
                var value = s.Start;
                for (var day = 30; day >= 1; day--)
                {
                    var at = today.AddDays(-day);
                    value += s.Daily[day % s.Daily.Length];
                    var (meter, asset) = await access.MeterAsync(created.Id, ct, forUpdate: true);
                    await readings.SubmitAsync(meter, asset, value, at, $"seed:{s.AssetTag}:{day}", null, null, null, MeterSources.Manual, null, ct);
                    count++;
                }

                if (s.AssetTag == "VAN-01")
                {
                    // a mistyped reading (digits swapped) in the last hour: stored, flagged decrease, not current until a reason is given
                    var (meter, asset) = await access.MeterAsync(created.Id, ct, forUpdate: true);
                    await readings.SubmitAsync(meter, asset, value - 900m, now.AddHours(-1), "seed:VAN-01:typo", "Typed from the dashboard", null, null, MeterSources.Manual, null, ct);
                    count++;
                }
            }

            return $"{Meters.Length} meter(s) and {count} reading(s) seeded";
        }, ct);
        Console.WriteLine($"organization {orgCode}: {seeded}");
    }
}
