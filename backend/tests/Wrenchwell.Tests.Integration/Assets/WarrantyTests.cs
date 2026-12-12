using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wrenchwell.Hosting;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Assets;

/// <summary>Warranty records with the expiry alert (AST-21, fn-ast-warranty-alert). Round R5c.</summary>
public sealed class WarrantyTests(TestDatabase fx)
{
    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    private async Task<(ApprovalOrg O, ApiClient Admin, Guid Asset)> SetupAsync(string key, string tag)
    {
        var o = await R2.OrgAsync(fx, key);
        var s = await fx.StructureAsync(o, " " + tag);
        var admin = await fx.AdminAsync(o);
        return (o, admin, await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Chiller " + tag, tag)));
    }

    [Fact] // AST-21 S1: two warranties with provider, start, end, terms and a document are both listed; each add writes one audit event
    public async Task AST21_S1_GivenAsset_WhenTwoWarrantiesAdded_ThenBothListedWithTheirDocuments()
    {
        var (o, admin, asset) = await SetupAsync("war-s1", "WAR-1");
        var doc = R4.Id(await R5Records.AddDocumentAsync(admin, asset, await fx.CategoryAsync(o.Org.OrgId, "certificate"), "Warranty certificate"));
        var today = await fx.TodayAsync(o.Org.OrgId);
        var w1 = await R3.CreatedJsonAsync(await admin.PostAsync($"/api/v1/assets/{asset}/warranties",
            R5Records.NewWarranty("Acme Pumps", today.AddMonths(-2), today.AddMonths(10), 30, "Parts only", [doc])));
        var w2 = await R3.CreatedJsonAsync(await admin.PostAsync($"/api/v1/assets/{asset}/warranties",
            R5Records.NewWarranty("Motor Works", today.AddMonths(-1), today.AddYears(3), 60, "Parts and labour", [doc])));
        var view = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets/{asset}/warranties"));
        var items = view["items"]!.AsArray();
        Assert.Equal(2, items.Count);
        Assert.Contains(items, w => (string)w!["provider"]! == "Acme Pumps" && (string)w["terms"]! == "Parts only" && (string)w["documents"]![0]!["title"]! == "Warranty certificate");
        Assert.Contains(items, w => (string)w!["provider"]! == "Motor Works" && (int)w["alertLeadDays"]! == 60 && (string)w["status"]! == "active");
        Assert.Equal(30, (int)view["defaultLeadDays"]!); // rule data assets.warranty_defaults
        foreach (var w in new[] { w1, w2 })
        {
            Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'warranty.added' AND entity_id = @id", ("id", R4.Id(w))));
        }

        Assert.Equal(2L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.warranty_document WHERE document_id = @d", ("d", doc)));
    }

    [Fact] // AST-21 S2: with a lead time of 30 days the daily job raises one notification on the day the lead time is reached, and none the next day
    public async Task AST21_S2_GivenLeadTime30_WhenDailyJobRunsOnTheDayAndTheNextDay_ThenOneNotificationNotRepeated()
    {
        var (o, admin, asset) = await SetupAsync("war-s2", "WAR-2");
        var end = (await fx.TodayAsync(o.Org.OrgId)).AddDays(400);
        var w = R4.Id(await R3.CreatedJsonAsync(await admin.PostAsync($"/api/v1/assets/{asset}/warranties", R5Records.NewWarranty("Acme Pumps", end.AddYears(-1), end, 30))));
        var uow = fx.Services.GetRequiredService<IUnitOfWork>();
        Task<Guid?> RunOn(DateOnly day, bool force = false) =>
            new WarrantyAlertJobs(uow, new FixedClock(new DateTimeOffset(day.AddDays(1).ToDateTime(new TimeOnly(3, 30)), TimeSpan.Zero)), NullLogger<WarrantyAlertJobs>.Instance)
                .RunIfDueAsync(o.Org.OrgId, force, default);
        // evening-pinned (Standards Guide Part 3): 03:30 UTC of the next day is the evening of `day` in America/Chicago, so a UTC-derived date would be one day late
        Task<long> Alerts() => fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.notification WHERE dedupe_key LIKE @k", ("k", $"warranty:{w:N}:%"));
        Task<long> Audited() => fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'warranty.expiry_alerted' AND entity_id = @id", ("id", w));

        Assert.NotNull(await RunOn(end.AddDays(-31), force: true)); // the day before the lead time is reached: nothing is due
        Assert.Equal(0L, await Alerts());

        Assert.NotNull(await RunOn(end.AddDays(-30), force: true)); // the day the lead time is reached
        var raised = await Alerts();
        Assert.True(raised > 0, "the administrators are told once");
        Assert.Equal(1L, await Audited());
        Assert.Null(await RunOn(end.AddDays(-30))); // a second cycle the same business day does not run again

        Assert.NotNull(await RunOn(end.AddDays(-29))); // the next day: the job runs, the alert is not repeated
        Assert.Equal(raised, await Alerts());
        Assert.Equal(1L, await Audited());
        Assert.Equal("succeeded", await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c,
            "SELECT status FROM app.background_job_record WHERE job_kind = 'warranty_expiry_alerts' ORDER BY queued_at DESC LIMIT 1")));
        Assert.Contains("expires on " + end.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c,
            "SELECT body FROM app.notification WHERE dedupe_key LIKE @k LIMIT 1", ("k", $"warranty:{w:N}:%"))));
    }

    [Fact] // AST-21 S3 (negative): an end date earlier than the start is refused with a field error and nothing is written
    public async Task AST21_S3_GivenAddWarranty_WhenEndBeforeStart_ThenRefusedWithFieldError()
    {
        var (o, admin, asset) = await SetupAsync("war-s3", "WAR-3");
        var before = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.warranty");
        var problem = await R5Records.ProblemAsync(await admin.PostAsync($"/api/v1/assets/{asset}/warranties",
            R5Records.NewWarranty("Acme Pumps", new DateOnly(2026, 6, 1), new DateOnly(2026, 5, 31))), (HttpStatusCode)422);
        Assert.Equal("The end date cannot be before the start date.", R5Records.FirstError(problem, "endDate"));
        var missing = await R5Records.ProblemAsync(await admin.PostAsync($"/api/v1/assets/{asset}/warranties", new { provider = "", alertLeadDays = -1 }), (HttpStatusCode)422);
        Assert.Equal("Provider is required.", R5Records.FirstError(missing, "provider"));
        Assert.Equal("Start date is required.", R5Records.FirstError(missing, "startDate"));
        Assert.Equal("End date is required.", R5Records.FirstError(missing, "endDate"));
        Assert.Equal("The lead time cannot be negative.", R5Records.FirstError(missing, "alertLeadDays"));
        Assert.Equal(before, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.warranty"));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'warranty.added' AND new_value::text LIKE '%' || @a || '%'", ("a", asset.ToString())));
    }

    [Fact] // AST-21 S4 (edge): an expired warranty remains, labelled expired, and cannot be deleted (no route; the database refuses)
    public async Task AST21_S4_GivenExpiredWarranty_WhenAssetOpened_ThenItRemainsLabelledExpired()
    {
        var (o, admin, asset) = await SetupAsync("war-s4", "WAR-4");
        var w = R4.Id(await R3.CreatedJsonAsync(await admin.PostAsync($"/api/v1/assets/{asset}/warranties",
            R5Records.NewWarranty("Old Provider", new DateOnly(2023, 1, 1), new DateOnly(2025, 1, 1)))));
        var item = (await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/assets/{asset}/warranties")))["items"]!.AsArray().Single()!;
        Assert.Equal("expired", (string)item["status"]!);
        Assert.False((await admin.SendAsync(HttpMethod.Delete, $"/api/v1/assets/{asset}/warranties", null)).IsSuccessStatusCode);
        Assert.Equal("WW002", (await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "DELETE FROM app.warranty WHERE id = @id", ("id", w)))).SqlState);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.warranty WHERE id = @id", ("id", w)));
    }

    [Fact] // AST-25: a recorded warranty appears on the asset timeline
    public async Task AST21_AST25_GivenWarrantyAdded_WhenTimelineOpened_ThenEventShown()
    {
        var (_, admin, asset) = await SetupAsync("war-tl", "WAR-5");
        await R3.CreatedJsonAsync(await admin.PostAsync($"/api/v1/assets/{asset}/warranties", R5Records.NewWarranty("Timeline Co", new DateOnly(2026, 1, 1), new DateOnly(2028, 1, 1))));
        var page = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/timeline/assets/{asset}?eventType=warranty"));
        Assert.Contains(page["items"]!.AsArray(), i => (string)i!["summary"]! == "Warranty from Timeline Co recorded (2026-01-01 to 2028-01-01)");
    }

    [Fact] // a warranty links only this asset's documents; a technician (no assets.edit) cannot add one
    public async Task AST21_GivenOtherAssetsDocumentOrTechnician_WhenAdding_ThenRefused()
    {
        var (o, admin, asset) = await SetupAsync("war-acc", "WAR-6");
        var s = await fx.StructureAsync(o, " WAR-6b");
        var other = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(s.PumpClass, s.Room1, "Other", "WAR-6B"));
        var foreign = R4.Id(await R5Records.AddDocumentAsync(admin, other, await fx.CategoryAsync(o.Org.OrgId), "Other manual"));
        var problem = await R5Records.ProblemAsync(await admin.PostAsync($"/api/v1/assets/{asset}/warranties",
            R5Records.NewWarranty("X", new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 1), documents: [foreign])), (HttpStatusCode)422);
        Assert.Equal("Choose documents of this asset.", R5Records.FirstError(problem, "documentIds"));
        var tech = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PostAsync($"/api/v1/assets/{asset}/warranties", R5Records.NewWarranty("X", new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 1))));
        Assert.False((bool)(await R2.OkJsonAsync(await tech.GetAsync($"/api/v1/assets/{asset}/warranties")))["canAdd"]!);
    }
}
