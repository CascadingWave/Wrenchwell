using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run6;
using static Wrenchwell.Tests.Integration.Run7.R3Onb;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R3, ONB-R7-1 users import (pending invitations only), red first. Gate 3 decisions applied: each row goes through
/// UserService.InviteAsync; update mode is refused at the run (422 import_mode_not_supported); an existing email is a ROW error (AC5 wins over
/// spec 4.1); undo withdraws pending invitations (imports.administer) and is refused when a row was accepted; a service account is refused
/// 403 person_only; commit is refused 409 mail_not_configured without mail (the dry run warns); 200 rows per batch and a daily bound per
/// organization as rule data (imports.users max_rows / daily_max); site and role names resolve inside the caller's organization only (same
/// "not found" text). The daily bound is driven by lowering daily_max (rule data) rather than planting 2000 invitations. AC2's "Technician
/// on Site B" uses a small custom role the supervisor holds at Site A, so the refusal is the site ceiling and not the permission set.
/// Seams: R3OnboardingSupport (R3Q1-R3Q4). Each test owns its organization. Synthetic data only.
/// </summary>
public sealed class R3UsersImportTests(TestDatabase fx)
{
    private const string Kind = "users";
    private const string LinkMarker = "/invitation#";

    private static string Row(string key, string name, string email, string role = "", string allSites = "", string sites = "", string primary = "", string emp = "") =>
        $"{key},{name},{email},{emp},{role},{allSites},{sites},{primary}";

    private static string Email(string who, string tag) => $"{who}.{tag}@people.r3.test";

    private static Task<HttpResponseMessage> UploadAsync(ApiClient c, string csv) => R5Imports.UploadAsync(c, Kind, csv, "people.csv");

    private static async Task<Guid> StageAsync(ApiClient c, string csv) => R5Imports.Id(await R3.CreatedJsonAsync(await UploadAsync(c, csv)));

    private Task<long> UsersAsync(Guid org, string[] emails, string? status = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.app_user WHERE email = ANY(@e)" + (status is null ? string.Empty : " AND status = @s"), ("e", emails), ("s", status));

    private Task<long> InvitationsAsync(Guid org, string[] emails, string? status = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.invitation WHERE email = ANY(@e)" + (status is null ? string.Empty : " AND status = @s"), ("e", emails), ("s", status));

    private static string MessagesOf(JsonObject row) => R3Onb.Text(row["messages"]);

    private static async Task<List<JsonObject>> RowsAsync(ApiClient c, Guid batch) => await R5Imports.RowsAsync(c, batch);

    // ================================================================================================ AC1

    [Fact] // ONB-R7-1-AC1 (red): a valid 5-row file: the dry run writes nothing; the commit creates 5 invited users and 5 pending invitations, no password, no session, five user.invited events with import_batch_id and source import, five email outbox rows, and no answer, staged row, error file or audit payload carries an accept link
    public async Task ONB_R7_1_AC1_GivenValidFile_WhenDryRunThenCommit_ThenPendingInvitationsOnly()
    {
        var (o, admin) = await OrgAsync(fx, "r3u-ac1");
        await MailOnAsync(admin);
        var tag = Hex(8);
        var emails = Enumerable.Range(1, 5).Select(i => Email("p" + i, tag)).ToArray();
        var csv = Csv(UsersHeader,
            Row("U1-" + tag, "Pia One", emails[0]),
            Row("U2-" + tag, "Pia Two", emails[1]),
            Row("U3-" + tag, "Pia Three", emails[2], role: "Technician", sites: "MP"),
            Row("U4-" + tag, "Pia Four", emails[3], emp: "E-" + tag),
            Row("U5-" + tag, "Pia Five", emails[4]));
        var seq = await SeqAsync(fx, o.Org.OrgId);

        var upload = await UploadAsync(admin, csv);
        var uploadText = await BodyAsync(upload);
        Assert.True(upload.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"users upload: {(int)upload.StatusCode} {uploadText}");
        var batch = R5Imports.Id((JsonNode.Parse(uploadText) as JsonObject)!);
        var dry = await R5Imports.RunAsync(admin, batch, "dry-run");
        var dryText = await BodyAsync(dry);
        Assert.True(dry.StatusCode == HttpStatusCode.OK, $"dry run: {(int)dry.StatusCode} {dryText}");
        Assert.Equal(0L, await UsersAsync(o.Org.OrgId, emails));
        Assert.Equal(0L, await InvitationsAsync(o.Org.OrgId, emails));

        var commit = await R5Imports.RunAsync(admin, batch, "commit");
        var commitText = await BodyAsync(commit);
        Assert.True(commit.StatusCode == HttpStatusCode.OK, $"commit: {(int)commit.StatusCode} {commitText}");
        Assert.Equal("committed", (string?)(JsonNode.Parse(commitText) as JsonObject)?["status"]);

        Assert.Equal(5L, await UsersAsync(o.Org.OrgId, emails, "invited"));
        Assert.Equal(5L, await InvitationsAsync(o.Org.OrgId, emails, "pending"));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.credential c JOIN app.app_user u ON u.id = c.user_id WHERE u.email = ANY(@e)", ("e", emails)));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.session s JOIN app.app_user u ON u.id = s.user_id WHERE u.email = ANY(@e)", ("e", emails)));

        var invited = await PayloadsSinceAsync(fx, o.Org.OrgId, "user.invited", seq);
        Assert.Equal(5, invited.Count);
        Assert.All(invited, p =>
        {
            var j = JsonNode.Parse(p) as JsonObject;
            Assert.True((string?)j?["import_batch_id"] == batch.ToString(), "user.invited carries import_batch_id: " + p);
            Assert.True((string?)j?["source"] == "import", "user.invited carries source import: " + p);
        });
        Assert.Equal(5L, await fx.CountAsync(o.Org.OrgId, """
            SELECT count(*) FROM app.outbox_message m JOIN app.notification n ON n.org_id = m.org_id AND n.id = m.notification_id
            JOIN app.app_user u ON u.id = n.recipient_user_id WHERE u.email = ANY(@e) AND m.channel = 'email'
            """, ("e", emails)));

        var rows = await RowsAsync(admin, batch);
        var errorFile = await admin.GetAsync($"{ImportsPath}/{batch}/error-file");
        var errorText = errorFile.StatusCode == HttpStatusCode.OK ? await BodyAsync(errorFile) : string.Empty;
        var audit = await AllAuditTextSinceAsync(fx, o.Org.OrgId, seq);
        foreach (var (what, text) in new[]
                 {
                     ("upload answer", uploadText), ("dry run answer", dryText), ("commit answer", commitText), ("staged rows", string.Join("\n", rows.Select(R3Onb.Text))),
                     ("error file", errorText), ("audit payloads", audit),
                 })
        {
            Assert.False(text.Contains(LinkMarker, StringComparison.OrdinalIgnoreCase), $"{what} carries an accept link");
            Assert.DoesNotContain("acceptPath", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ================================================================================================ AC2

    [Fact] // ONB-R7-1-AC2 (red): a Site A supervisor (users.create, users.administer, imports.create at Site A): a row naming Administrator and a row naming a role on Site B are ROW errors naming role or sites with the ceiling text; with skip bad rows the other rows are created; without it nothing is created
    public async Task ONB_R7_1_AC2_GivenRoleAboveGrant_WhenImported_ThenRowErrorsAndOthersCreated()
    {
        var (o, admin) = await OrgAsync(fx, "r3u-ac2");
        await MailOnAsync(admin);
        var siteB = await fx.CreateSiteAsync(o.Org.OrgId, "R3 Depot " + Hex(4), "RB" + Hex(3).ToUpperInvariant());
        var siteBCode = (await R3Fix.SiteCodeAsync(fx, o.Org.OrgId, siteB))!;
        var reader = "QA R3 Reader " + Hex(6);
        await RoleAsync(admin, reader, "assets.view");
        var sup = await PersonAsync(fx, o, admin, "r3sup", [o.Org.SiteId], "users.view", "users.create", "users.administer", "imports.view", "imports.create", "assets.view");
        var tag = Hex(8);
        string[] Csvs(string t) =>
        [
            Row("A1-" + t, "Ann One", Email("a1", t)),
            Row("A2-" + t, "Ann Two", Email("a2", t), role: reader, sites: "MP"),
            Row("A3-" + t, "Ann Three", Email("a3", t), role: "Administrator", sites: "MP"),
            Row("A4-" + t, "Ann Four", Email("a4", t), role: reader, sites: siteBCode),
            Row("A5-" + t, "Ann Five", Email("a5", t)),
        ];

        // skip bad rows off: the whole batch is rejected, no invitation
        var strict = await StageAsync(sup.Client, Csv(UsersHeader, Csvs(tag)));
        await R5Imports.RunAsync(sup.Client, strict, "commit");
        var all = Enumerable.Range(1, 5).Select(i => Email("a" + i, tag)).ToArray();
        Assert.Equal(0L, await InvitationsAsync(o.Org.OrgId, all));

        // skip bad rows on: rows 3 and 4 are row errors, the others are created
        var tag2 = Hex(8);
        var skip = await StageAsync(sup.Client, Csv(UsersHeader, Csvs(tag2)));
        await R5Imports.DryRunAsync(sup.Client, skip, skip: true);
        var done = await R5Imports.CommitAsync(sup.Client, skip, skip: true);
        Assert.Equal("committed", (string?)done["status"]);
        var rows = await RowsAsync(sup.Client, skip);
        foreach (var n in new[] { 3, 4 })
        {
            var r = rows.Single(x => R3Onb.Text(x["rawValues"]).Contains(Email("a" + n, tag2), StringComparison.Ordinal));
            Assert.True(R3Onb.S(r, "outcome") is "error" or "skipped", $"row {n}: an error row: {r.ToJsonString()}");
            var msg = MessagesOf(r);
            Assert.True(msg.Contains("role", StringComparison.OrdinalIgnoreCase) || msg.Contains("sites", StringComparison.OrdinalIgnoreCase), $"row {n}: names role or sites: {msg}");
            Assert.Contains("only a role whose permissions you hold", msg, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(0L, await InvitationsAsync(o.Org.OrgId, [Email("a3", tag2), Email("a4", tag2)]));
        Assert.Equal(3L, await InvitationsAsync(o.Org.OrgId, [Email("a1", tag2), Email("a2", tag2), Email("a5", tag2)], "pending"));
    }

    // ================================================================================================ AC3

    [Fact] // ONB-R7-1-AC3 (red): users.create without users.administer: a row without a role becomes an invitation with no role; a row naming a role is the row error "Attaching a role needs the users administer permission"
    public async Task ONB_R7_1_AC3_GivenNoUsersAdminister_WhenRowNamesRole_ThenRowError()
    {
        var (o, admin) = await OrgAsync(fx, "r3u-ac3");
        await MailOnAsync(admin);
        var p = await PersonAsync(fx, o, admin, "r3create", [], "users.view", "users.create", "imports.view", "imports.create");
        var tag = Hex(8);
        var batch = await StageAsync(p.Client, Csv(UsersHeader, Row("N1-" + tag, "No Role", Email("n1", tag)), Row("N2-" + tag, "With Role", Email("n2", tag), role: "Technician", allSites: "yes")));
        await R5Imports.CommitAsync(p.Client, batch, skip: true);

        Assert.Equal(1L, await InvitationsAsync(o.Org.OrgId, [Email("n1", tag)], "pending"));
        Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.role_assignment ra JOIN app.app_user u ON u.id = ra.user_id WHERE u.email = @e", ("e", Email("n1", tag))));
        Assert.Equal(0L, await UsersAsync(o.Org.OrgId, [Email("n2", tag)]));
        var row = (await RowsAsync(p.Client, batch)).Single(r => R3Onb.Text(r["rawValues"]).Contains(Email("n2", tag), StringComparison.Ordinal));
        Assert.Contains("Attaching a role needs the users administer permission", MessagesOf(row), StringComparison.Ordinal);
    }

    // ================================================================================================ AC4

    [Fact] // ONB-R7-1-AC4 (red): no mail server: the dry run succeeds with a warning that invitations cannot be delivered; the commit answers 409 mail_not_configured; the batch stays a draft; no user is created
    public async Task ONB_R7_1_AC4_GivenNoMail_WhenCommitted_Then409AndNothingCreated()
    {
        var (o, admin) = await OrgAsync(fx, "r3u-ac4");
        var tag = Hex(8);
        var batch = await StageAsync(admin, Csv(UsersHeader, Row("M1-" + tag, "Mo Mail", Email("m1", tag))));
        var dry = await R5Imports.DryRunAsync(admin, batch);
        Assert.True(R3Onb.Text(dry["warnings"]).Contains("deliver", StringComparison.OrdinalIgnoreCase) || R3Onb.Text(dry["warnings"]).Contains("mail", StringComparison.OrdinalIgnoreCase),
            "the dry run warns that invitations cannot be delivered: " + dry.ToJsonString());

        await RefusedAsync(await R5Imports.RunAsync(admin, batch, "commit"), 409, "mail_not_configured", "commit without mail");
        Assert.Equal(0L, await UsersAsync(o.Org.OrgId, [Email("m1", tag)]));
        var status = (string?)(await R5Imports.DetailAsync(admin, batch))["status"];
        Assert.True(status is "validated" or "dry_run_done", "the batch stays a draft: " + status);
    }

    // ================================================================================================ AC5

    [Fact] // ONB-R7-1-AC5 (red): an existing active user's email is a ROW error "A user with this email already exists", a repeated email in the file is "Another row of this file has the same email"
    public async Task ONB_R7_1_AC5_GivenExistingAndRepeatedEmails_WhenDryRun_ThenRowErrors()
    {
        var (o, admin) = await OrgAsync(fx, "r3u-ac5a");
        await MailOnAsync(admin);
        var tag = Hex(8);
        var batch = await StageAsync(admin, Csv(UsersHeader,
            Row("D1-" + tag, "Theo Again", o.Org.TechEmail),
            Row("D2-" + tag, "Rae Repeat", Email("rep", tag)),
            Row("D3-" + tag, "Rae Repeat Two", Email("rep", tag))));
        await R5Imports.DryRunAsync(admin, batch);
        var rows = await RowsAsync(admin, batch);
        var texts = rows.Select(MessagesOf).ToList();
        Assert.Contains(texts, t => t.Contains("A user with this email already exists", StringComparison.Ordinal));
        Assert.Contains(texts, t => t.Contains("Another row of this file has the same email", StringComparison.Ordinal));
    }

    [Fact] // ONB-R7-1-AC5 (red): mode update answers 422 import_mode_not_supported (the mode arrives at the run); nothing is created
    public async Task ONB_R7_1_AC5_GivenUpdateMode_WhenRun_Then422ModeNotSupported()
    {
        var (o, admin) = await OrgAsync(fx, "r3u-ac5b");
        await MailOnAsync(admin);
        var tag = Hex(8);
        var batch = await StageAsync(admin, Csv(UsersHeader, Row("UP-" + tag, "Uma Update", Email("up", tag))));
        await RefusedAsync(await R5Imports.RunAsync(admin, batch, "dry-run", mode: "update"), 422, "import_mode_not_supported", "users dry run in update mode");
        await RefusedAsync(await R5Imports.RunAsync(admin, batch, "commit", mode: "update"), 422, "import_mode_not_supported", "users commit in update mode");
        Assert.Equal(0L, await UsersAsync(o.Org.OrgId, [Email("up", tag)]));
    }

    [Fact] // ONB-R7-1-AC5 (red): a 201-row users file answers 422 import_too_large with rowCount 201 and maxRows 200 (rule imports.users max_rows) and stores no batch
    public async Task ONB_R7_1_AC5_Given201Rows_WhenUploaded_Then422TooLargeNothingStored()
    {
        var (o, admin) = await OrgAsync(fx, "r3u-ac5c");
        var tag = Hex(8);
        var rows = Enumerable.Range(1, 201).Select(i => Row($"B{i}-{tag}", $"Bulk {i}", Email("b" + i, tag))).ToArray();
        var before = await BatchesOfKindAsync(fx, o.Org.OrgId, Kind);
        await SizeRefusalAsync(await UploadAsync(admin, Csv(UsersHeader, rows)), "import_too_large", "201-row users file", 201, 200);
        Assert.Equal(before, await BatchesOfKindAsync(fx, o.Org.OrgId, Kind));
    }

    [Fact] // ONB-R7-1-AC5 (red): the daily bound (rule imports.users daily_max, here lowered to 2) counts the organization's import invitations of the last 24 hours: after 2 invited by import, a further upload answers 422 import_too_large and stores nothing
    public async Task ONB_R7_1_AC5_GivenDailyBoundReached_WhenUploaded_Then422TooLarge()
    {
        var (o, admin) = await OrgAsync(fx, "r3u-ac5d");
        await MailOnAsync(admin);
        await R3Fix.RulesAsync(fx, o.Org.OrgId, o.Admin2Id, o.Org.AdminId, "imports.users", ("max_rows", 200), ("daily_max", 2));
        var tag = Hex(8);
        var first = await StageAsync(admin, Csv(UsersHeader, Row("Y1-" + tag, "Day One", Email("y1", tag)), Row("Y2-" + tag, "Day Two", Email("y2", tag))));
        Assert.Equal("committed", (string?)(await R5Imports.CommitAsync(admin, first))["status"]);

        var before = await BatchesOfKindAsync(fx, o.Org.OrgId, Kind);
        await SizeRefusalAsync(await UploadAsync(admin, Csv(UsersHeader, Row("Y3-" + tag, "Day Three", Email("y3", tag)))), "import_too_large", "over the daily bound");
        Assert.Equal(before, await BatchesOfKindAsync(fx, o.Org.OrgId, Kind));
    }

    // ================================================================================================ AC6

    [Fact] // ONB-R7-1-AC6 (red): a service account key holding imports.create uploading (a key cannot hold users.* at all: service-account scope rule, so the entry's "and users.create" is not constructible) a users file answers 403 person_only; no batch is stored and no import audit is written
    public async Task ONB_R7_1_AC6_GivenServiceAccount_WhenUploading_Then403PersonOnly()
    {
        var (o, admin) = await OrgAsync(fx, "r3u-ac6");
        var (_, key, _) = await R4Fix.KeyAsync(admin, o.Org.AdminId, "R3 people feed", "imports.view", "imports.create");
        var tag = Hex(8);
        var csv = Csv(UsersHeader, Row("K1-" + tag, "Kay Key", Email("k1", tag)));
        var before = await BatchesOfKindAsync(fx, o.Org.OrgId, Kind);
        var seq = await SeqAsync(fx, o.Org.OrgId);
        using var http = R6.Machine(fx, key);

        var res = await R6.PostJsonAsync(http, ImportsPath, new { kind = Kind, fileName = "people.csv", contentBase64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(csv)) });

        await RefusedAsync(res, 403, "person_only", "service account users upload");
        Assert.Equal(before, await BatchesOfKindAsync(fx, o.Org.OrgId, Kind));
        Assert.Equal(0L, await AuditSinceAsync(fx, o.Org.OrgId, "import_batch.uploaded", seq));
    }

    // ================================================================================================ AC7

    [Fact] // ONB-R7-1-AC7 (red): undo of a users batch where one person accepted: the check names the accepted row ("accepted") and undo is refused for the whole batch, nothing withdrawn
    public async Task ONB_R7_1_AC7_GivenAcceptedRow_WhenUndo_ThenRefusedForWholeBatch()
    {
        var (o, admin) = await OrgAsync(fx, "r3u-ac7a");
        await MailOnAsync(admin);
        var tag = Hex(8);
        var emails = new[] { Email("w1", tag), Email("w2", tag) };
        var batch = await StageAsync(admin, Csv(UsersHeader, Row("W1-" + tag, "Wes One", emails[0]), Row("W2-" + tag, "Wes Two", emails[1])));
        await R5Imports.CommitAsync(admin, batch);
        // setup: one person accepted (superuser, triggers off; the accept link never leaves the mail)
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.invitation SET status = 'accepted' WHERE org_id = @o AND email = @e", ("o", o.Org.OrgId), ("e", emails[0]));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.app_user SET status = 'active' WHERE org_id = @o AND email = @e", ("o", o.Org.OrgId), ("e", emails[0]));

        var check = await R2.OkJsonAsync(await admin.GetAsync($"{ImportsPath}/{batch}/undo-check"));
        Assert.False((bool)check["canUndo"]!, "an accepted row blocks the undo: " + check.ToJsonString());
        Assert.Contains("accepted", (string?)check["reason"] ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        var detail = await R5Imports.DetailAsync(admin, batch);
        var undo = await admin.PostAsync($"{ImportsPath}/{batch}/undo", new { reason = "Wrong file (QA R3)", rowVersion = (int)detail["rowVersion"]! });
        Assert.False(undo.IsSuccessStatusCode, $"undo refused: {(int)undo.StatusCode}");
        Assert.Equal(1L, await InvitationsAsync(o.Org.OrgId, [emails[1]], "pending"));
    }

    [Fact] // ONB-R7-1-AC7 (red): undo of a users batch with no accepted row withdraws every pending invitation, audits invitation.withdrawn per row, the people stay listed as invited and no user row is deleted
    public async Task ONB_R7_1_AC7_GivenNoAcceptedRow_WhenUndo_ThenInvitationsWithdrawnNothingDeleted()
    {
        var (o, admin) = await OrgAsync(fx, "r3u-ac7b");
        await MailOnAsync(admin);
        var tag = Hex(8);
        var emails = new[] { Email("v1", tag), Email("v2", tag) };
        var batch = await StageAsync(admin, Csv(UsersHeader, Row("V1-" + tag, "Val One", emails[0]), Row("V2-" + tag, "Val Two", emails[1])));
        await R5Imports.CommitAsync(admin, batch);
        var seq = await SeqAsync(fx, o.Org.OrgId);

        var check = await R2.OkJsonAsync(await admin.GetAsync($"{ImportsPath}/{batch}/undo-check"));
        Assert.True((bool)check["canUndo"]!, "undo possible: " + check.ToJsonString());
        var detail = await R5Imports.DetailAsync(admin, batch);
        await R2.OkJsonAsync(await admin.PostAsync($"{ImportsPath}/{batch}/undo", new { reason = "Wrong file (QA R3)", rowVersion = (int)detail["rowVersion"]! }));

        Assert.Equal(2L, await InvitationsAsync(o.Org.OrgId, emails, "withdrawn"));
        Assert.Equal(2L, await AuditSinceAsync(fx, o.Org.OrgId, "invitation.withdrawn", seq));
        Assert.Equal(2L, await UsersAsync(o.Org.OrgId, emails, "invited"));
    }

    // ================================================================================================ AC8

    private sealed record IsoFx(ApprovalOrg A, ApiClient AdminA, Guid Batch, ApprovalOrg B, ApiClient AdminB);

    private async Task<IsoFx> IsoAsync(string key)
    {
        var (a, adminA) = await OrgAsync(fx, key + "-a");
        var (b, adminB) = await OrgAsync(fx, key + "-b");
        await MailOnAsync(adminA);
        var tag = Hex(8);
        var batch = await StageAsync(adminA, Csv(UsersHeader, Row("I1-" + tag, "Ida One", Email("i1", tag)), Row("I2-" + tag, "Ida Two", "not-an-email")));
        await R5Imports.CommitAsync(adminA, batch, skip: true);
        return new IsoFx(a, adminA, batch, b, adminB);
    }

    [Fact] // ONB-R7-1-AC8 (red): organization B gets 404 on A's users batch, its rows and its error file
    public async Task ONB_R7_1_AC8_GivenOtherOrganization_WhenReadingUsersBatch_Then404()
    {
        var f = await IsoAsync("r3u-ac8");
        foreach (var path in new[] { $"{ImportsPath}/{f.Batch}", $"{ImportsPath}/{f.Batch}/rows", $"{ImportsPath}/{f.Batch}/error-file" })
        {
            await StatusAsync(await f.AdminB.GetAsync(path), HttpStatusCode.NotFound, "B reads " + path);
        }
    }

    [Fact] // NC1_ (negative control for AC8): A's own administrator reads the same batch, rows and error file (200), so the 404 above is isolation and not a missing route
    public async Task NC1_ONB_R7_1_AC8_GivenOwnOrganization_WhenReadingUsersBatch_Then200()
    {
        var f = await IsoAsync("r3u-nc1");
        foreach (var path in new[] { $"{ImportsPath}/{f.Batch}", $"{ImportsPath}/{f.Batch}/rows", $"{ImportsPath}/{f.Batch}/error-file" })
        {
            await StatusAsync(await f.AdminA.GetAsync(path), HttpStatusCode.OK, "A reads " + path);
        }
    }

    [Fact] // ONB-R7-1-AC8 (red, RB-7): an A user holding imports.view but not users.view sees the users batch header and counts, but its rows (and source and error files: Gate 3, stricter) answer 403
    public async Task ONB_R7_1_AC8_GivenImportsViewWithoutUsersView_WhenReadingRows_Then403()
    {
        var f = await IsoAsync("r3u-ac8v");
        var viewer = await PersonAsync(fx, f.A, f.AdminA, "r3impview", [], "imports.view");
        await R2.OkJsonAsync(await viewer.Client.GetAsync($"{ImportsPath}/{f.Batch}"));
        foreach (var path in new[] { $"{ImportsPath}/{f.Batch}/rows", $"{ImportsPath}/{f.Batch}/source-file", $"{ImportsPath}/{f.Batch}/error-file" })
        {
            await StatusAsync(await viewer.Client.GetAsync(path), HttpStatusCode.Forbidden, "imports.view only reads " + path);
        }
    }

    [Fact] // NC2_ (negative control for the row gate): an A user holding imports.view AND users.view reads the rows (200)
    public async Task NC2_ONB_R7_1_AC8_GivenImportsAndUsersView_WhenReadingRows_Then200()
    {
        var f = await IsoAsync("r3u-nc2");
        var viewer = await PersonAsync(fx, f.A, f.AdminA, "r3usrview", [], "imports.view", "users.view");
        await StatusAsync(await viewer.Client.GetAsync($"{ImportsPath}/{f.Batch}/rows"), HttpStatusCode.OK, "imports.view + users.view reads rows");
    }

    [Fact] // ONB-R7-1-AC8 (red, RB-8): a site code and a role name of organization B in A's file are the same "not found" row error as a typo
    public async Task ONB_R7_1_AC8_GivenOtherOrganizationNames_WhenImported_ThenSameNotFoundAsTypo()
    {
        var (a, adminA) = await OrgAsync(fx, "r3u-ac8n-a");
        var (b, adminB) = await OrgAsync(fx, "r3u-ac8n-b");
        await MailOnAsync(adminA);
        var siteB = await fx.CreateSiteAsync(b.Org.OrgId, "Bravo Only " + Hex(4), "BO" + Hex(3).ToUpperInvariant());
        var siteBCode = (await R3Fix.SiteCodeAsync(fx, b.Org.OrgId, siteB))!;
        var roleB = "QA R3 B Only " + Hex(6);
        await RoleAsync(adminB, roleB, "assets.view");
        var tag = Hex(8);
        var batch = await StageAsync(adminA, Csv(UsersHeader,
            Row("S1-" + tag, "Sam Site", Email("s1", tag), role: "Technician", sites: siteBCode),
            Row("S2-" + tag, "Sam Typo", Email("s2", tag), role: "Technician", sites: "ZZ" + Hex(4).ToUpperInvariant()),
            Row("S3-" + tag, "Rob Role", Email("s3", tag), role: roleB, sites: "MP"),
            Row("S4-" + tag, "Rob Typo", Email("s4", tag), role: "No Such Role " + Hex(4), sites: "MP")));
        await R5Imports.DryRunAsync(adminA, batch);
        var rows = await RowsAsync(adminA, batch);
        string Msg(string email, string token) => MessagesOf(rows.Single(r => R3Onb.Text(r["rawValues"]).Contains(email, StringComparison.Ordinal))).Replace(token, "X", StringComparison.Ordinal);

        var siteOther = Msg(Email("s1", tag), siteBCode);
        Assert.False(string.IsNullOrWhiteSpace(siteOther.Replace("[]", string.Empty, StringComparison.Ordinal)), "the other organization's site code is a row error");
        Assert.Contains("not found", siteOther, StringComparison.OrdinalIgnoreCase);
        var roleOther = Msg(Email("s3", tag), roleB);
        Assert.False(string.IsNullOrWhiteSpace(roleOther.Replace("[]", string.Empty, StringComparison.Ordinal)), "the other organization's role name is a row error");
        Assert.Equal(Normalise(Msg(Email("s2", tag), "ZZ")), Normalise(siteOther));
        Assert.Equal(Normalise(Msg(Email("s4", tag), "No Such Role")), Normalise(roleOther));
    }

    /// <summary>Message text with row-specific values reduced (digits and hex), so two refusals compare by wording.</summary>
    private static string Normalise(string s) => System.Text.RegularExpressions.Regex.Replace(s, "[0-9A-Fa-f]{3,}|\"rowNumber\":\\d+", "#");

    // ================================================================================================ AC9

    private static readonly string[] TwelveKinds =
    [
        "asset_classes", "locations", "assets", "meters", "meter_readings", "asset_hierarchy", "work_orders", "parts", "stock_levels", "vendors", "kpi_targets", "report_budgets",
    ];

    [Fact] // ONB-R7-1-AC9 (red): the template list has users (permission users.create) beside the twelve existing kinds; the users template CSV header is the spec 5.1 columns; the target_kind CHECK holds users and the twelve
    public async Task ONB_R7_1_AC9_GivenTemplates_WhenListed_ThenUsersAddedAndTwelveKept()
    {
        var (o, admin) = await OrgAsync(fx, "r3u-ac9");
        var list = await R2.OkArrayAsync(await admin.GetAsync($"{ImportsPath}/templates"));
        var kinds = list.Select(t => (string)t!["kind"]!).ToHashSet(StringComparer.Ordinal);
        Assert.All(TwelveKinds, k => Assert.Contains(k, kinds));
        var users = list.SingleOrDefault(t => (string?)t!["kind"] == Kind);
        Assert.True(users is not null, "the users template is listed: " + string.Join(", ", kinds));
        Assert.Equal("users", (string?)users!["permissionArea"]);
        Assert.Equal("create", (string?)users["permissionAction"]);

        var csv = await admin.GetAsync($"{ImportsPath}/templates/users/csv");
        await StatusAsync(csv, HttpStatusCode.OK, "users template CSV");
        Assert.Equal(UsersHeader, Lines(await BodyAsync(csv))[0]);

        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var def = await Sql.ScalarAsync<string>(owner, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'import_template_target_kind_check'");
        Assert.Contains("'users'", def, StringComparison.Ordinal);
        Assert.All(TwelveKinds, k => Assert.Contains($"'{k}'", def, StringComparison.Ordinal));
        _ = o;
    }

    [Fact] // ONB-R7-1-AC9 (regression net): the single invite on the Users screen still returns the accept link to the administrator once, and the Run 6 onboarding sequence kinds are unchanged (no users step kind)
    public async Task ONB_R7_1_AC9_GivenSingleInviteAndOnboarding_WhenUsed_ThenUnchanged()
    {
        var (o, admin) = await OrgAsync(fx, "r3u-ac9r");
        var tag = Hex(8);
        var invite = await R3.CreatedJsonAsync(await admin.PostAsync($"{ApiV1}/users", new
        {
            fullName = "Solo Invite", email = Email("solo", tag), employeeNumber = (string?)null, roleId = (Guid?)null, allSites = true, siteIds = (Guid[]?)null,
            reason = "QA R3 single invite", primarySiteId = (Guid?)null,
        }));
        Assert.Contains(LinkMarker, invite.ToJsonString(), StringComparison.Ordinal);

        await R4Fix.Ok2xxAsync(await Rpt.WriteAsync(admin, R4Fix.Onboarding, new Dictionary<string, object?> { ["kinds"] = null }), "start onboarding");
        var state = await R2.OkJsonAsync(await admin.GetAsync(R4Fix.Onboarding));
        var stepKinds = R4Fix.ItemsOf(state["steps"] ?? state["sequence"]?["steps"]).Select(s => R3Onb.S(s, "kind") ?? string.Empty).ToList();
        Assert.DoesNotContain(stepKinds, k => k.Equals(Kind, StringComparison.OrdinalIgnoreCase));
        _ = o;
    }
}
