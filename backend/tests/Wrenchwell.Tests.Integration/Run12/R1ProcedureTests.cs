using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Proc;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1d, the procedure record and its revisions (SAF-16, SAF-19; carried SAF-24-AC1; the new write paths of SAF-23), red first, on the
/// SHIPPED energy control pack: a procedure is a register document of kind energy_control_procedure plus one header pack record per revision
/// (S5, S6); the approval is a person-only signature on the revision (F515) by someone other than the author (F516), after the header's
/// required-at-certify check (F503); the header locks at approval; a change is only a new revision (note 3 to 500, minor edit recorded).
/// Contract: R12ProcSupport.cs P1 to P3, P10; R12RecordSupport.cs E3, E5. Each new write path: happy path, refusal with code (and its audit
/// row where audited), cross-organization unknown-id 404 with NC1/NC2, and a replay or concurrency case.
/// </summary>
public sealed class R1ProcedureTests(TestDatabase fx)
{
    private static string Missing(params string[] codes) => "Complete these sections before approval: " + string.Join(", ", codes) + ".";

    private Task<long> DocsOfKindAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.document WHERE document_kind_code = @k", ("k", Kind));

    // ============================================================================ SAF-16

    [Fact] // SAF-16-AC1 (source acceptance) / F503: stored_energy_steps left empty: Dana's approval on 2027-03-01 is 422 required_fields_missing "Complete these sections before approval: stored_energy_steps."; nothing approved, no signature; once Marcus fills it the approval is accepted
    public async Task SAF16_AC1_GivenMissingSection_WhenApproved_ThenNamedThenAccepted()
    {
        var l = await LibAsync(fx, "p16-ac1");
        Now = Mar1.AddDays(-1);
        var p = await CreateOkAsync(l.Marcus.Client, l.X.South, "LOTO-PRESS-3");
        await CompleteAsync(l, p, "LOTO-PRESS-3", f => f.Remove("stored_energy_steps"));
        Now = Mar1;
        await R9Calc.RefusedAsync(await ApproveAsync(fx, l.Dana.Client, p.Doc, 1), 422, R12Rec.RequiredMissing, Missing("stored_energy_steps"), "approval with a section empty");
        Assert.StartsWith("draft|", await RevRowAsync(fx, l.X.Org, p.Doc, 1), StringComparison.Ordinal);
        Assert.Equal(0L, await SignaturesOfAsync(fx, l.X.Org, p.Doc));

        await R9Calc.OkAsync(await PatchHeaderAsync(l.Marcus.Client, p.Header, new() { ["stored_energy_steps"] = "Bleed accumulator to zero (QA synthetic)" }), "Marcus fills it");
        await R9Calc.OkAsync(await ApproveAsync(fx, l.Dana.Client, p.Doc, 1), "the approval once complete");
        Assert.StartsWith("approved|" + l.Dana.Id, await RevRowAsync(fx, l.X.Org, p.Doc, 1), StringComparison.Ordinal);
    }

    [Fact] // SAF-16-AC2 / S5c: IP-3 (pneumatic, "East wall air drop", "Ball valve 2 in", tag_only) is stored as the next entry seq with actor Marcus and records.packentry.added; a second IP-3 is 422 entry_duplicate "Isolation point IP-3 already exists in this procedure."; the header fields JSON is unchanged by either
    public async Task SAF16_AC2_GivenDraftHeader_WhenPointAddedTwice_ThenRowThenDuplicate()
    {
        var l = await LibAsync(fx, "p16-ac2");
        var p = await CreateOkAsync(l.Marcus.Client, l.X.South, "LOTO-PRESS-3");
        await CompleteAsync(l, p, "LOTO-PRESS-3");
        var before = (await R2Pack.GetAsync(l.Marcus.Client, p.Header))["fields"]!.ToJsonString();
        var maxSeq = (await R12Rec.EntriesAsync(l.Marcus.Client, p.Header)).Max(e => (int)e["seq"]!);

        var ip3 = await R12Rec.CreatedAsync(await PointAsync(l.Marcus.Client, p.Header, "IP-3", "pneumatic", "East wall air drop", "Ball valve 2 in", "tag_only"), "IP-3");
        Assert.Equal((maxSeq + 1, l.Marcus.Id), ((int)ip3["seq"]!, R9Calc.G(ip3, "actorUserId") ?? Guid.Empty));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, l.X.Org, R12Rec.EntryAdded, R9Calc.Id(ip3)));
        await R9Calc.RefusedAsync(await PointAsync(l.Marcus.Client, p.Header, "IP-3", "pneumatic", "West wall", "Ball valve 1 in"), 422, R12Rec.EntryDuplicate,
            "Isolation point IP-3 already exists in this procedure.", "a second IP-3");
        Assert.Equal(1L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM app.pack_record_entry WHERE pack_record_id = @r AND fields->>'code' = 'IP-3'", ("r", p.Header)));
        Assert.Equal(before, (await R2Pack.GetAsync(l.Marcus.Client, p.Header))["fields"]!.ToJsonString());
    }

    [Fact] // SAF-16-AC3: the attached form (LOTO-COMP-7, a PDF, intended use, one energy source, no step sections and no isolation points) passes the section check; the same with no energy source is refused naming energy_source
    public async Task SAF16_AC3_GivenAttachedForm_WhenApproved_ThenSectionsNotRequiredButEnergySourceIs()
    {
        var l = await LibAsync(fx, "p16-ac3");
        Now = Mar1.AddDays(-1);

        async Task<(Guid Doc, Guid Header)> AttachedAsync(string id)
        {
            var made = await R12Rec.CreatedAsync(await CreateAttachedAsync(l.Marcus.Client, l.X.South, id, "Air compressor 7 service"), $"attached procedure {id}");
            var doc = R9Calc.Id(made);
            var header = R9Calc.G(made, "headerRecordId") ?? await HeaderAsync(l.Marcus.Client, doc, 1);
            await R9Calc.OkAsync(await PatchHeaderAsync(l.Marcus.Client, header, new()
            {
                ["identifier"] = id, ["intended_use"] = "Air compressor 7 service", ["equipment_covered"] = "Compressor 7", ["form"] = "attached", ["approver"] = l.Dana.Id.ToString(),
            }), $"{id} header");
            return (doc, header);
        }

        var comp7 = await AttachedAsync("LOTO-COMP-7");
        await R12Rec.CreatedAsync(await EnergySourceAsync(l.Marcus.Client, comp7.Header, "pneumatic", "125 psi"), "one energy source");
        Now = Mar1;
        await R9Calc.OkAsync(await ApproveAsync(fx, l.Dana.Client, comp7.Doc, 1), "the attached procedure passes the section check");

        var bare = await AttachedAsync("LOTO-COMP-8");
        await R9Calc.RefusedAsync(await ApproveAsync(fx, l.Dana.Client, bare.Doc, 1), 422, R12Rec.RequiredMissing, "energy_source", "attached form without an energy source");
        Assert.StartsWith("draft|", await RevRowAsync(fx, l.X.Org, bare.Doc, 1), StringComparison.Ordinal);
    }

    [Fact] // SAF-16-AC4 / S5a / S5d: the header carries the layout version in force; a user_ref to a Bravo user is 422 field_ref_invalid; a status change carrying fields is 422 entry_immutable; a withdrawal with a reason sets withdrawn and keeps the row
    public async Task SAF16_AC4_GivenHeader_WhenForeignUserRefDeviceChangeAndWithdraw_ThenRefusedRefusedKept()
    {
        var b = await R12Pack.OrgAsync(fx, "rd-p16-ac4-b", Mar1);
        var bravoUser = await fx.CreateUserAsync(b.Org, "Bravo Planner", $"bp.{Hex(8)}@{b.O.Org.Code}.test", Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Planner);
        var l = await LibAsync(fx, "p16-ac4");
        var p = await CreateOkAsync(l.Marcus.Client, l.X.South, "LOTO-PRESS-3");
        await CompleteAsync(l, p, "LOTO-PRESS-3");

        var header = await R2Pack.GetAsync(l.Marcus.Client, p.Header);
        var current = await R12Pack.OwnerAsync<int>(fx, "SELECT current_layout_version FROM rules.record_type WHERE code = @c", ("c", Kind));
        Assert.Equal(current, (int?)header["layoutVersion"]);

        await R9Calc.RefusedAsync(await PatchHeaderAsync(l.Marcus.Client, p.Header, new() { ["approver"] = bravoUser.ToString() }), 422, FieldRefInvalid, null, "approver naming a Bravo user");
        Assert.Equal(l.Dana.Id.ToString(), R2Pack.Field(await R2Pack.GetAsync(l.Marcus.Client, p.Header), "approver"));

        var ip1 = (await R12Rec.EntriesAsync(l.Marcus.Client, p.Header)).Single(e => R9Calc.S(e["fields"], "code") == "IP-1");
        var ip1Id = R9Calc.Id(ip1);
        await R9Calc.RefusedAsync(await R12Rec.EntryStatusAsync(l.Marcus.Client, p.Header, ip1Id, new { status = "active", reason = "Device renamed", fields = new { device = "Main breaker" } }),
            422, R12Rec.EntryImmutable, null, "a device change through the status route");
        await R9Calc.OkAsync(await R12Rec.EntryStatusAsync(l.Marcus.Client, p.Header, ip1Id, new { status = "withdrawn", reason = "Disconnect moved to IP-2 panel" }), "withdraw IP-1");
        var row = await fx.AsAppAsync(l.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT status || '|' || coalesce(status_reason, '') || '|' || (fields->>'device') FROM app.pack_record_entry WHERE id = @e", ("e", ip1Id)));
        Assert.Equal("withdrawn|Disconnect moved to IP-2 panel|Electrical disconnect", row);
    }

    [Fact] // SAF-16-AC5 / A10: an Alpha user outside Plant 1 and Bravo's administrator reading the procedure and the header's entries get the unknown-id 404 body; NC1 Marcus reads (200); NC2 Marcus adds an entry (201)
    public async Task SAF16_AC5_GivenAlphaProcedure_WhenOutOfSiteAndOtherOrgRead_Then404AndNc()
    {
        var b = await R12Pack.OrgAsync(fx, "rd-p16-ac5-b", Mar1);
        var l = await LibAsync(fx, "p16-ac5");
        var p = await CreateOkAsync(l.Marcus.Client, l.X.South, "LOTO-PRESS-3");
        foreach (var (who, c) in new[] { ("out-of-site", l.X.OutOfSite), ("Bravo", b.AdminA) })
        {
            Assert.Equal(await R12Rec.NotFoundAsync(await c.GetAsync($"{Procedures}/{Guid.CreateVersion7()}"), $"{who}: random procedure"),
                await R12Rec.NotFoundAsync(await c.GetAsync($"{Procedures}/{p.Doc}"), $"{who}: Alpha's procedure"));
            Assert.Equal(await R12Rec.NotFoundAsync(await c.GetAsync(R12Rec.EntriesPath(Guid.CreateVersion7())), $"{who}: entries of a random record"),
                await R12Rec.NotFoundAsync(await c.GetAsync(R12Rec.EntriesPath(p.Header)), $"{who}: entries of Alpha's header"));
        }

        Assert.Equal("LOTO-PRESS-3", R9Calc.S(await ProcAsync(l.Marcus.Client, p.Doc), "identifier")); // NC1
        await R12Rec.CreatedAsync(await EnergySourceAsync(l.Marcus.Client, p.Header), "NC2: Marcus adds an entry");
    }

    [Fact] // SAF-16-AC6 / A1: POST /procedures twice with operation id 0192f0aa-2222-7000-8000-000000000016: one document and one header, the second answer 200 with the same ids
    public async Task SAF16_AC6_GivenSameOperationId_WhenCreatedTwice_ThenOneDocumentOneHeader()
    {
        var l = await LibAsync(fx, "p16-ac6");
        const string op = "0192f0aa-2222-7000-8000-000000000016";
        var first = await R12Rec.CreatedAsync(await CreateAsync(l.Marcus.Client, ProcBody(l.X.South, "LOTO-PRESS-3"), op), "first create");
        var again = await CreateAsync(l.Marcus.Client, ProcBody(l.X.South, "LOTO-PRESS-3"), op);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var second = await R9Calc.OkAsync(again, "replayed create");
        Assert.Equal((R9Calc.Id(first), R9Calc.G(first, "headerRecordId")), (R9Calc.Id(second), R9Calc.G(second, "headerRecordId")));
        Assert.Equal(1L, await DocsOfKindAsync(l.X.Org));
        Assert.Equal(1L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @k", ("k", Kind)));
    }

    [Fact] // SAF-16-AC6 (failing audit): with records.packrecord.created refused at the database, the create fails and no document, revision or header exists
    public async Task SAF16_AC6_GivenHeaderAuditFails_WhenCreated_ThenNothingStored()
    {
        var l = await LibAsync(fx, "p16-ac6f");
        var res = await R9Calc.WithAuditRefusedAsync(fx, l.X.Org, "records.packrecord.created", () => CreateAsync(l.Marcus.Client, ProcBody(l.X.South, "LOTO-PRESS-3")));
        Assert.False(res.IsSuccessStatusCode, $"create with its header audit refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await DocsOfKindAsync(l.X.Org));
        Assert.Equal(0L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM app.document_revision r JOIN app.document d ON d.id = r.document_id WHERE d.title LIKE 'LOTO-PRESS-3%'"));
        Assert.Equal(0L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @k", ("k", Kind)));
        await R12Rec.CreatedAsync(await CreateAsync(l.Marcus.Client, ProcBody(l.X.South, "LOTO-PRESS-3")), "control: the same create with the audit writable");
    }

    [Fact] // SAF-16-AC7 / A1: two authors save different section texts at the same row version in the same second: one 200, the other 409 carrying the current version; exactly one records.packrecord.updated for that change
    public async Task SAF16_AC7_GivenSameRowVersion_WhenTwoSaves_ThenOneWinsOneConflict()
    {
        var l = await LibAsync(fx, "p16-ac7");
        var eva = await R4P.PersonAsync(fx, l.X, "Eva", [l.X.South], AuthorVerbs);
        var p = await CreateOkAsync(l.Marcus.Client, l.X.South, "LOTO-PRESS-3");
        await CompleteAsync(l, p, "LOTO-PRESS-3");
        var rv = R2Pack.RowVersion(await R2Pack.GetAsync(l.Marcus.Client, p.Header));
        var seq = await R12Rec.SeqAsync(fx, l.X.Org);
        var both = await Task.WhenAll(
            R2Pack.PatchAsync(l.Marcus.Client, p.Header, new() { ["shutdown_steps"] = "Marcus: stop the press at the panel (QA)" }, rv),
            R2Pack.PatchAsync(eva.Client, p.Header, new() { ["shutdown_steps"] = "Eva: stop the press at the pendant (QA)" }, rv));
        Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.OK));
        var loser = both.Single(r => r.StatusCode != HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
        Assert.Contains("rowVersion", await BodyAsync(loser), StringComparison.OrdinalIgnoreCase);
        var updated = (await R12Rec.AuditSinceAsync(fx, l.X.Org, seq)).Count(r => r.StartsWith(PackRecordUpdated + "|", StringComparison.Ordinal));
        Assert.Equal(1, updated);
    }

    // ============================================================================ SAF-19

    [Fact] // SAF-19-AC1 (source acceptance) / F515 / S6: revision 1 approved 2027-03-01; Marcus drafts revision 2 on 2027-04-10 ("Added IP-3 air drop"); Dana approves on 2027-04-12: approved_by Dana, effective 2027-04-12, revision 1 superseded and still printable, one record_signature subject document_revision with a 32-byte hash, assets.documentrevision.signed once, the header of revision 2 locked by that signature
    public async Task SAF19_AC1_GivenDraftTwo_WhenDanaApproves_ThenSignedCurrentSupersededLocked()
    {
        var l = await LibAsync(fx, "p19-ac1");
        var (doc, headers) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Mar1);
        Now = Apr10;
        var made = await R12Rec.CreatedAsync(await NewRevisionAsync(l.Marcus.Client, doc, "Added IP-3 air drop"), "Marcus drafts revision 2");
        var header2 = R9Calc.G(made, "headerRecordId") ?? await HeaderAsync(l.Marcus.Client, doc, 2);
        Assert.NotEqual(headers[0], header2);
        Now = Apr12;
        await R9Calc.OkAsync(await ApproveAsync(fx, l.Dana.Client, doc, 2), "Dana approves revision 2");

        Assert.Equal($"approved|{l.Dana.Id}|2027-04-12|false||", await RevRowAsync(fx, l.X.Org, doc, 2));
        Assert.StartsWith("superseded|", await RevRowAsync(fx, l.X.Org, doc, 1), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await PrintAsync(l.Dana.Client, doc, 1)).StatusCode);
        var rev2 = await RevisionIdAsync(fx, l.X.Org, doc, 2);
        var sig = await fx.AsAppAsync(l.X.Org, c => Sql.RowsAsync(c, """
            SELECT id::text, subject_kind, octet_length(record_hash)::text, signer_user_id::text FROM app.record_signature WHERE document_revision_id = @r
            """, ("r", rev2)));
        Assert.True(sig.Count == 1, $"one approval signature on revision 2: {string.Join(" || ", sig)}");
        var s = sig[0].Split('|');
        Assert.Equal(("document_revision", "32", l.Dana.Id.ToString()), (s[1], s[2], s[3]));
        // REG-R12-05 (Developer correction, R1d build): the count is of revision 2's approval (revision 1's approval signs too: SAF21_AC6 counts one
        // signed row per approved revision); the organization-wide count of 1 contradicted SAF19_AC7 and SAF21_AC6
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, l.X.Org, RevSigned, rev2));
        var lockRow = await R12Rec.LockRowAsync(fx, l.X.Org, header2);
        Assert.Equal(("locked", Guid.Parse(s[0])), (lockRow.Status, lockRow.LockedBy ?? Guid.Empty));
    }

    [Fact] // SAF-19-AC2 / F516: Marcus (author, holding documents.approve) approving his own revision 2 is 409 document_approver_must_differ; it stays draft and no signature exists
    public async Task SAF19_AC2_GivenAuthorWithApprove_WhenApprovesOwn_Then409AndNothing()
    {
        var l = await LibAsync(fx, "p19-ac2");
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Mar1);
        var marcus = await R4P.PersonAsync(fx, l.X, "MarcusA", [l.X.South], [.. AuthorVerbs, "documents.approve"]);
        Now = Apr10;
        await R12Rec.CreatedAsync(await NewRevisionAsync(marcus.Client, doc, "Added IP-3 air drop"), "Marcus drafts revision 2");
        Now = Apr12;
        await R9Calc.RefusedAsync(await ApproveAsync(fx, marcus.Client, doc, 2), 409, ApproverMustDiffer, null, "the author approves his own revision");
        Assert.StartsWith("draft|", await RevRowAsync(fx, l.X.Org, doc, 2), StringComparison.Ordinal);
        Assert.Equal(1L, await SignaturesOfAsync(fx, l.X.Org, doc)); // revision 1's only
    }

    [Fact] // SAF-19-AC3: an edit of approved revision 2's header is 409 record_locked; a delete of the revision row through the database is refused; the row is unchanged
    public async Task SAF19_AC3_GivenApprovedRevision_WhenEditedOrDeleted_ThenRefusedAndUnchanged()
    {
        var l = await LibAsync(fx, "p19-ac3");
        var (doc, headers) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Mar1, Apr12);
        var before = await RevRowAsync(fx, l.X.Org, doc, 2);
        await R9Calc.RefusedAsync(await PatchHeaderAsync(l.Marcus.Client, headers[1], new() { ["release_steps"] = "Changed after approval (QA)" }), 409, R12Rec.RecordLocked, null,
            "edit of the approved revision's header");
        var rev2 = await RevisionIdAsync(fx, l.X.Org, doc, 2);
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            await using var tx = await owner.BeginTransactionAsync();
            var err = await R9Calc.TryAsync(owner, "DELETE FROM app.document_revision WHERE id = @r", ("r", rev2));
            Assert.True(err is not null, "a delete of the approved revision is refused by the database");
            Assert.True(err!.SqlState is "WW002" or "WW001" or PostgresErrorCodes.InsufficientPrivilege, $"refused by trigger or grant: {err.SqlState} {err.MessageText}");
            await tx.RollbackAsync();
        }

        Assert.Equal(before, await RevRowAsync(fx, l.X.Org, doc, 2));
    }

    [Fact] // SAF-19-AC4: a new revision with an empty reason is 422 revision_note_required (nothing drafted); "Typo in IP-2 location" with minor_edit true is drafted, shows minorEdit true, and its approval still creates the retraining task (minor does not waive)
    public async Task SAF19_AC4_GivenEmptyThenMinorNote_WhenDrafted_ThenRefusedThenMinorStillRetrains()
    {
        var l = await LibAsync(fx, "p19-ac4");
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Mar1, Apr1);
        await ScopedAsync(fx, l, l.Luis.Id, doc, 2, "authorized");
        Now = Apr10;
        foreach (var note in new[] { null, "", "   ", "ab" })
            await R9Calc.RefusedAsync(await NewRevisionAsync(l.Marcus.Client, doc, note), 422, RevisionNoteRequired, null, $"reason \"{note}\"");
        Assert.Equal(2, Revisions(await ProcAsync(l.Marcus.Client, doc)).Length);

        var (no, header) = await DraftAsync(l, doc, "Typo in IP-2 location", minor: true);
        Assert.Equal(3, no);
        Assert.Equal(true, (bool?)Rev(await ProcAsync(l.Marcus.Client, doc), 3)["minorEdit"]);
        Now = Apr12;
        await R9Calc.OkAsync(await ApproveAsync(fx, l.Dana.Client, doc, 3), "Dana approves the minor revision");
        Assert.Contains("|true|", await RevRowAsync(fx, l.X.Org, doc, 3), StringComparison.Ordinal);
        Assert.Equal(1L, await TasksAsync(fx, l.X.Org, header));
    }

    [Fact] // SAF-19-AC5 / S6: a fixture kind whose revision type carries a 24-month floor: revision 1 superseded on 2027-04-12 is stamped with the kind's revision type to 2029-04-12; proposing 12 months is 422 retention_below_floor; with a reason it needs a holder's acknowledgment (Run 12 R6, disclosed amendment, C-21): 409 without one, accepted with one
    public async Task SAF19_AC5_GivenFixtureKindFloor_WhenSupersededAndShorterProposed_ThenStampedAndFloorHolds()
    {
        var x = await R12Pack.OrgAsync(fx, "rd-p19-ac5", Mar1.AddDays(-SetUpLeadDays)); // REG-R12-04: the people are granted before the draft instant (Mar1 - 1 day)
        var pack = R12Pack.NewCode();
        await R12Pack.LoadedAsync("doc_kind_floor.pack.json", pack);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, await R12Pack.PackIdAsync(fx, pack), "on", null, "QA procedure kind with a floor"), "fixture pack on");
        var marcus = await R4P.PersonAsync(fx, x, "Marcus", [x.South], AuthorVerbs);
        var dana = await R4P.PersonAsync(fx, x, "Dana", [x.South], ApproverVerbs);
        var body = ProcBody(x.South, "QA-PROC-1");
        body["kind"] = pack + "_procedure";
        Now = Mar1.AddDays(-1);
        var made = await R12Rec.CreatedAsync(await CreateAsync(marcus.Client, body), "fixture-kind procedure");
        var doc = R9Calc.Id(made);
        var header = R9Calc.G(made, "headerRecordId") ?? await HeaderAsync(marcus.Client, doc, 1);
        await R9Calc.OkAsync(await PatchHeaderAsync(marcus.Client, header, new() { ["identifier"] = "QA-PROC-1" }), "header");
        Now = Mar1;
        await R9Calc.OkAsync(await ApproveAsync(fx, dana.Client, doc, 1), "revision 1");
        Now = Apr10;
        await R12Rec.CreatedAsync(await NewRevisionAsync(marcus.Client, doc, "Second revision (QA)"), "revision 2");
        Now = Apr12;
        await R9Calc.OkAsync(await ApproveAsync(fx, dana.Client, doc, 2), "revision 2 supersedes revision 1");
        var rev1 = await RevisionIdAsync(fx, x.Org, doc, 1);
        var stamp = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, """
            SELECT to_char(s.retain_until, 'YYYY-MM-DD') || '|' || t.code FROM rules.retention_stamp s JOIN rules.record_type t ON t.id = s.record_type_id WHERE s.record_id = @r
            """, ("r", rev1)));
        Assert.Equal([$"2029-04-12|{pack}_revision"], stamp);

        var type = await R2Pack.TypeIdAsync(fx, x.Org, pack + "_revision");
        await R9Calc.RefusedAsync(await R2Pack.ProposeAsync(x.AdminA, R2Pack.ProposalBody(type, 12, "month")), 422, "retention_below_floor", null, "12 months below the 24-month floor");
        // Run 12 R6 (disclosed amendment, C-21): the acknowledgment of a shorter period is a holder's (retention.acknowledge_floor, S23, F913). AdminA
        // (no verb) with a reason and no holder acknowledgment is 409 retention_acknowledgment_required and nothing is written; a Technician with the
        // safety_coordinator template at South acknowledges 12 months (201); AdminA's proposal then joins it and is accepted.
        const string reason = "Customer contract requires the shorter period (QA)";
        var seq = await R12Rec.SeqAsync(fx, x.Org);
        await R9Calc.RefusedAsync(await R2Pack.ProposeAsync(x.AdminA, R2Pack.ProposalBody(type, 12, "month", ackReason: reason)), 409, "retention_acknowledgment_required",
            "A person with the right to acknowledge a retention floor must approve a shorter period.", "AdminA without a holder acknowledgment");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM rules.retention_acknowledgment WHERE record_type_id = @t", ("t", type)));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, x.Org, seq)); // no proposal (retention_policy.proposed), no acknowledgment, no audit row
        var holder = await R6Ret.CoordinatorAsync(fx, x, "DanaHolder");
        await R12Rec.CreatedAsync(await R9Calc.OpPostAsync(holder.Client, R2Pack.Acknowledgments,
            new Dictionary<string, object?> { ["recordTypeId"] = type, ["periodValue"] = 12, ["periodUnit"] = "month", ["reason"] = reason }), "the holder acknowledges 12 months");
        await R9Calc.OkAsync(await R2Pack.ProposeAsync(x.AdminA, R2Pack.ProposalBody(type, 12, "month", ackReason: reason)), "with the holder's acknowledgment");
    }

    [Fact] // SAF-19-AC6 / A10: Bravo's administrator approving Alpha's revision and reading its signature gets the unknown-id 404 body; NC1 Dana approves (200); NC2 Marcus drafts revision 3 (201)
    public async Task SAF19_AC6_GivenAlphaRevision_WhenBravoApprovesAndReadsSignature_Then404AndNc()
    {
        var b = await R12Pack.OrgAsync(fx, "rd-p19-ac6-b", Mar1);
        var l = await LibAsync(fx, "p19-ac6");
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Mar1);
        Now = Apr10;
        await DraftAsync(l, doc, "Added IP-3 air drop");
        Now = Apr12;
        Assert.Equal(await R12Rec.NotFoundAsync(await ApproveAsync(fx, b.AdminA, Guid.CreateVersion7(), 2), "approve a random document"),
            await R12Rec.NotFoundAsync(await ApproveAsync(fx, b.AdminA, doc, 2), "Bravo approves Alpha's revision"));
        await R9Calc.OkAsync(await ApproveAsync(fx, l.Dana.Client, doc, 2), "NC1: Dana approves");
        var sig = await fx.AsAppAsync(l.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT s.id FROM app.record_signature s WHERE s.document_revision_id = (SELECT id FROM app.document_revision WHERE document_id = @d AND revision_no = 2)", ("d", doc)));
        Assert.Equal(await R12Rec.NotFoundAsync(await R3Sig.AsSignedRecAsync(b.AdminA, Guid.CreateVersion7()), "a random signature"),
            await R12Rec.NotFoundAsync(await R3Sig.AsSignedRecAsync(b.AdminA, sig), "Bravo reads Alpha's approval signature"));
        await DraftAsync(l, doc, "NC2: revision 3 (QA)");
    }

    [Fact] // SAF-19-AC7 / A1: two approvers submit in the same second: exactly one approval and one assets.documentrevision.signed; the other answer is 409 (revision_not_pending or document_revision_already_approved)
    public async Task SAF19_AC7_GivenTwoApprovers_WhenSameSecond_ThenOneApproval()
    {
        var l = await LibAsync(fx, "p19-ac7");
        var dana2 = await R4P.PersonAsync(fx, l.X, "Dina", [l.X.South], ApproverVerbs);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Mar1);
        Now = Apr10;
        await DraftAsync(l, doc, "Added IP-3 air drop");
        Now = Apr12;
        var signedBefore = await R9Calc.AuditAsync(fx, l.X.Org, RevSigned);
        var both = await Task.WhenAll(ApproveAsync(fx, l.Dana.Client, doc, 2), ApproveAsync(fx, dana2.Client, doc, 2));
        Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.OK));
        var loser = both.Single(r => r.StatusCode != HttpStatusCode.OK);
        var text = await BodyAsync(loser);
        Assert.True(loser.StatusCode == HttpStatusCode.Conflict && (text.Contains("revision_not_pending", StringComparison.Ordinal) || text.Contains("document_revision_already_approved", StringComparison.Ordinal)),
            $"the loser is 409 not pending: {(int)loser.StatusCode} {text}");
        Assert.Equal(signedBefore + 1, await R9Calc.AuditAsync(fx, l.X.Org, RevSigned));
        Assert.Equal(2L, await SignaturesOfAsync(fx, l.X.Org, doc));
    }

    [Fact] // SAF-19-AC7 (failing audit): with assets.documentrevision.signed refused at the database the approval fails: no signature, revision 2 stays draft, its header is not locked
    public async Task SAF19_AC7_GivenSignedAuditFails_WhenApproved_ThenNoSignatureStateOrLock()
    {
        var l = await LibAsync(fx, "p19-ac7f");
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Mar1);
        Now = Apr10;
        var (_, header2) = await DraftAsync(l, doc, "Added IP-3 air drop");
        Now = Apr12;
        var res = await R9Calc.WithAuditRefusedAsync(fx, l.X.Org, RevSigned, () => ApproveAsync(fx, l.Dana.Client, doc, 2));
        Assert.False(res.IsSuccessStatusCode, $"approval with its signature audit refused: {(int)res.StatusCode}");
        Assert.StartsWith("draft|", await RevRowAsync(fx, l.X.Org, doc, 2), StringComparison.Ordinal);
        Assert.Equal(1L, await SignaturesOfAsync(fx, l.X.Org, doc));
        Assert.NotEqual("locked", (await R12Rec.LockRowAsync(fx, l.X.Org, header2)).Status);
        Assert.StartsWith("approved|", await RevRowAsync(fx, l.X.Org, doc, 1), StringComparison.Ordinal);
    }

    [Fact] // spec 5 (documents.view; documents.create + pack_records.create): a client without a session is 401 on create and list; a documents.view-only user is 403 on create and on a new revision
    public async Task Spec5_GivenAnonymousOrViewOnly_WhenProcedureWrites_Then401Or403()
    {
        var l = await LibAsync(fx, "p-auth");
        var p = await CreateOkAsync(l.Marcus.Client, l.X.South, "LOTO-PRESS-3");
        var anon = new ApiClient(Host(fx));
        Assert.Equal(HttpStatusCode.Unauthorized, (await CreateAsync(anon, ProcBody(l.X.South, "LOTO-ANON"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(Procedures)).StatusCode);
        var viewer = await R4P.PersonAsync(fx, l.X, "Vera", [l.X.South], "documents.view", "pack_records.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateAsync(viewer.Client, ProcBody(l.X.South, "LOTO-VIEW"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await NewRevisionAsync(viewer.Client, p.Doc, "Viewer change (QA)")).StatusCode);
        Assert.Equal(1L, await DocsOfKindAsync(l.X.Org));
    }

    [Fact] // checklist (malformed, missing required): a create without title or identifier, an unknown kind and a missing site are 422; nothing stored
    public async Task Spec5_GivenMissingOrBadFields_WhenCreated_Then422AndNothing()
    {
        var l = await LibAsync(fx, "p-bad");
        foreach (var (field, value) in new (string, object?)[] { ("title", null), ("identifier", "   "), ("kind", "spaceship_manual"), ("siteId", null), ("identifier", new string('X', 41)) })
        {
            var body = ProcBody(l.X.South, "LOTO-BAD");
            body[field] = value;
            await R9Calc.RefusedAsync(await CreateAsync(l.Marcus.Client, body), 422, null, null, $"{field} = {value}");
        }

        Assert.Equal(0L, await DocsOfKindAsync(l.X.Org));
    }

    // ============================================================================ SAF-24-AC1 (carried from R1c) and SAF-23 on the new write paths

    [Fact] // SAF-24-AC1 (source acceptance): Marcus (documents.create, edit at Plant 1 only) drafts at Plant 1 (201); Dana (documents.approve at Plant 1 and Plant 2) approves (200); Eva (documents.view at Plant 2 only) reads the Plant 1 procedure (404); Marcus drafting at Plant 2 is 403
    public async Task SAF24_AC1_GivenPerSiteVerbs_WhenDraftApproveReadDraftElsewhere_Then201_200_404_403()
    {
        var x = await R12Pack.OrgAsync(fx, "rd-s24-ac1", Mar1.AddDays(-SetUpLeadDays)); // REG-R12-04: the people are granted before the draft instant (Mar1 - 1 day)
        await R12Rec.ShippedOnAsync(fx, x, x.South, x.Main);
        var marcus = await R4P.PersonAsync(fx, x, "Marcus", [x.South], AuthorVerbs);
        var dana = await R4P.PersonAsync(fx, x, "Dana", [x.South, x.Main], ApproverVerbs);
        var eva = await R4P.PersonAsync(fx, x, "Eva", [x.Main], "documents.view", "pack_records.view");
        var l = new Lib(x, marcus, dana, marcus, Guid.Empty);
        Now = Mar1.AddDays(-1);
        var p = await CreateOkAsync(marcus.Client, x.South, "LOTO-PRESS-3", "Marcus drafts at Plant 1 (201)");
        await CompleteAsync(l, p, "LOTO-PRESS-3");
        Now = Mar1;
        await R9Calc.OkAsync(await ApproveAsync(fx, dana.Client, p.Doc, 1), "Dana approves (200)");
        Assert.Equal(await R12Rec.NotFoundAsync(await eva.Client.GetAsync($"{Procedures}/{Guid.CreateVersion7()}"), "Eva: random id"),
            await R12Rec.NotFoundAsync(await eva.Client.GetAsync($"{Procedures}/{p.Doc}"), "Eva reads the Plant 1 procedure"));
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateAsync(marcus.Client, ProcBody(x.Main, "LOTO-MAIN-1"))).StatusCode);
    }

    [Fact] // SAF-23-AC1 / F502 / F522 (the new write paths): an AI actor creating a procedure and drafting a new revision through the procedure service is refused 403 regulated_action_person_only, one records.regulatedaction.refused each, nothing stored; control: a person drafts (201)
    public async Task SAF23_AC1_GivenAiActor_WhenCreateProcedureOrRevision_ThenPersonOnlyAndNothing()
    {
        var l = await LibAsync(fx, "p23-ai");
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Mar1);
        Now = Apr10;
        var ai = Guid.CreateVersion7();
        var seq = await R12Rec.SeqAsync(fx, l.X.Org);
        var create = await R12Rec.InvokeAsync(l.X.Org, ActorKind.Ai, ai, "ai", "ProcedureService", "CreateAsync", ProcBody(l.X.South, "LOTO-AI-1"));
        Assert.True(R12Rec.IsPersonOnly(create), "AI create: " + R12Rec.Show(create));
        await R12Rec.OneRefusalAsync(fx, l.X.Org, seq, "ai", "AI creates a procedure");
        seq = await R12Rec.SeqAsync(fx, l.X.Org);
        var revise = await R12Rec.InvokeAsync(l.X.Org, ActorKind.Ai, ai, "ai", "ProcedureService", "CreateRevisionAsync", new { revisionNote = "AI rewrite of the steps", minorEdit = false }, [doc]);
        Assert.True(R12Rec.IsPersonOnly(revise), "AI revision: " + R12Rec.Show(revise));
        await R12Rec.OneRefusalAsync(fx, l.X.Org, seq, "ai", "AI drafts a revision");
        Assert.Equal(1L, await DocsOfKindAsync(l.X.Org));
        Assert.Single(Revisions(await ProcAsync(l.Marcus.Client, doc)));
        await DraftAsync(l, doc, "A person drafts revision 2 (control)");
    }
}
