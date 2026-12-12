using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Notifications;

/// <summary>
/// Review fix round 2 (R6j, decision D90), item C2: an escalation rule cannot forward a single-use link. The escalated copy
/// never reuses a protected body, rules for secret-carrying types are refused, and a template subject cannot carry the
/// link placeholder. Red on 04b2a0f (dev_scratch\r6j\logs\red_c2.log), green after the fix.
/// </summary>
public sealed class R6jEscalationSecretTests(TestDatabase fx)
{
    private static ApiClient Anonymous(TestDatabase fx)
    {
        var c = new ApiClient(R6.Host(fx));
        c.Headers[R6.RemoteIpHeader] = "198.51.100.41";
        return c;
    }

    /// <summary>An escalation rule written straight to the table, as one could exist before the fix (the API now refuses it).</summary>
    private Task<Guid> LegacyRuleAsync(Guid org, string typeCode, Guid targetUser) =>
        fx.RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var type = db.Set<NotificationType>().Single(t => t.Code == typeCode);
            var rule = new EscalationRule
            {
                OrgId = org, Id = Ids.New(), NotificationTypeId = type.Id, WaitMinutes = 1, TargetKind = "user", TargetUserId = targetUser, RepeatLimit = 1,
            };
            db.Add(rule);
            await db.SaveChangesAsync();
            return rule.Id;
        });

    private Task AgeNotificationsAsync(Guid org) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.notification SET created_at = created_at - interval '3 minutes' WHERE org_id = @o", ("o", org));

    [Fact] // PLT-27 AC3 (R6j C2): a password_reset escalation (legacy rule) never carries a decryptable body or the link: not in the copy row, not in the escalated mail, not in the inbox
    public async Task R6j_C2_GivenLegacyPasswordResetRule_WhenEscalated_ThenCopyCarriesNoticeAndNeverTheLink()
    {
        var o = await R2.OrgAsync(fx, "r6j-esc-secret");
        var admin = await fx.AdminAsync(o);
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink);
        var email = $"vera.{Guid.NewGuid():N}"[..18] + $"@{o.Org.Code}.test";
        var victim = await fx.CreateUserAsync(o.Org.OrgId, "Vera Victim", email, BaselineRoles.Technician);
        await LegacyRuleAsync(o.Org.OrgId, NotificationTypes.PasswordReset, o.Admin2Id);

        Assert.Equal(HttpStatusCode.Accepted, (await Anonymous(fx).PostAsync("/api/v1/auth/password-reset", new { organization = o.Org.Code, email })).StatusCode);
        await fx.MakeOutboxDueAsync(o.Org.OrgId);
        await fx.DeliverAsync(o.Org.OrgId);
        var original = Assert.Single(sink.Messages.Select(m => m.Unfold()), LinkTokens.HasResetLink);
        var link = System.Text.RegularExpressions.Regex.Match(original, @"/password-reset[/#][0-9a-f]{32}\.[A-Za-z0-9_\-]+").Value; // Run 2 C-16: fragment or path form
        Assert.NotEmpty(link); // control: the owner of the account receives the link by email
        var token = link[(link.LastIndexOf('.') + 1)..];

        await AgeNotificationsAsync(o.Org.OrgId);
        Assert.Equal(1, await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<EscalationService>().RunAsync()));
        var copy = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c,
            "SELECT subject || '|' || body FROM app.notification WHERE dedupe_key LIKE 'esc:%' AND recipient_user_id = @u", ("u", o.Admin2Id)));
        Assert.DoesNotContain("ww-protected:", copy, StringComparison.Ordinal);
        Assert.DoesNotContain(token, copy, StringComparison.Ordinal);
        Assert.Contains(ProtectedBody.InboxNotice, copy, StringComparison.Ordinal);

        await fx.MakeOutboxDueAsync(o.Org.OrgId);
        await fx.DeliverAsync(o.Org.OrgId);
        var escalatedMail = sink.Messages.Where(m => m.To.Contains(o.Admin2Email)).Select(m => m.Unfold()).ToList();
        Assert.NotEmpty(escalatedMail); // the escalation itself still reaches the target
        Assert.All(escalatedMail, m =>
        {
            Assert.DoesNotContain(token, m, StringComparison.Ordinal);
            Assert.False(LinkTokens.HasResetLink(m));
        });

        var bea = await fx.Admin2Async(o);
        var inbox = await R3.TextAsync(await bea.GetAsync("/api/v1/notifications"));
        Assert.DoesNotContain(token, inbox, StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.password_reset_request WHERE user_id = @u AND used_at IS NULL", ("u", victim)));
    }

    [Theory] // PLT-27 AC3 (R6j C2): an escalation rule for a type that carries a single-use secret is refused (422) and nothing is stored
    [InlineData("password_reset")]
    [InlineData("invitation")]
    public async Task R6j_C2_GivenSecretCarryingType_WhenAddingEscalationRule_ThenRefused(string typeCode)
    {
        var o = await R2.OrgAsync(fx, "r6j-esc-secret");
        var admin = await fx.AdminAsync(o);
        var before = await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.escalation_rule r JOIN platform.notification_type t ON t.id = r.notification_type_id WHERE t.code = @c", ("c", typeCode));
        var res = await admin.PostAsync("/api/v1/notifications/escalation-rules",
            new { typeCode, waitMinutes = 1, targetKind = "user", targetId = o.Org.AdminId, repeatLimit = 1 });
        var problem = await R3.ProblemAsync((HttpStatusCode)422, res);
        Assert.NotNull(problem["errors"]!["typeCode"]);
        Assert.Equal(before, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.escalation_rule r JOIN platform.notification_type t ON t.id = r.notification_type_id WHERE t.code = @c", ("c", typeCode)));
    }

    [Theory] // PLT-27 AC7 (R6j C2): the link placeholder is refused in a template override subject (the subject is shown in the inbox unprotected); the body keeps it
    [InlineData("password_reset")]
    [InlineData("invitation")]
    public async Task R6j_C2_GivenLinkPlaceholderInSubject_WhenSavingOrPreviewingOverride_ThenRefused(string typeCode)
    {
        var o = await R2.OrgAsync(fx, "r6j-esc-secret");
        var admin = await fx.AdminAsync(o);
        var bad = new { subject = "Your link {{link}}", body = "Open {{link}} to continue.", note = "R6j" };
        var problem = await R3.ProblemAsync((HttpStatusCode)422, await admin.PutAsync($"/api/v1/notifications/templates/{typeCode}", bad));
        Assert.NotNull(problem["errors"]!["subject"]);
        Assert.Null(problem["errors"]!["body"]);
        await R3.ProblemAsync((HttpStatusCode)422, await admin.PostAsync($"/api/v1/notifications/templates/{typeCode}/preview", bad));
        Assert.NotEmpty(TemplateSafety.Check("Hello {{ link }}", "Body", ["link"]).GetValueOrDefault("subject") ?? []);
        // control: the link in the body only is accepted
        var templates = await R2.OkArrayAsync(await admin.GetAsync("/api/v1/notifications/templates"));
        Assert.False((bool)templates.Single(t => (string)t!["typeCode"]! == typeCode)!["overridden"]!);
        Assert.Empty(TemplateSafety.Check("Plain subject", "Open {{link}} to continue.", ["link"]));
    }

    [Fact] // PLT-27 AC3 (R6j C2) control: a non-secret type still escalates with its subject and body
    public async Task R6j_C2_GivenNonSecretType_WhenEscalated_ThenCopyCarriesTheBody()
    {
        var o = await R2.OrgAsync(fx, "r6j-esc-plain");
        var admin = await fx.AdminAsync(o);
        await R2.OkJsonAsync(await admin.PostAsync("/api/v1/notifications/escalation-rules",
            new { typeCode = "transfer_requested", waitMinutes = 1, targetKind = "user", targetId = o.Admin2Id, repeatLimit = 1 }));
        var root = (await fx.NotifyAsync(o.Org.OrgId, NotificationTypes.TransferRequested, [o.Org.AdminId], new() { ["asset"] = "AST-R6J", ["from"] = "Bay 1", ["to"] = "Bay 2" },
            "app_user", o.Org.TechId)).Recipients[0].NotificationId;
        await AgeNotificationsAsync(o.Org.OrgId);
        Assert.Equal(1, await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<EscalationService>().RunAsync()));
        var rootBody = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT body FROM app.notification WHERE id = @n", ("n", root)));
        var copy = await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c,
            "SELECT subject || '|' || body FROM app.notification WHERE dedupe_key LIKE 'esc:%' AND recipient_user_id = @u", ("u", o.Admin2Id)));
        Assert.StartsWith("Escalation 1: Transfer requested: AST-R6J|", copy, StringComparison.Ordinal);
        Assert.EndsWith("|" + rootBody, copy, StringComparison.Ordinal);
        Assert.Contains("Bay 1", rootBody, StringComparison.Ordinal);
    }
}
