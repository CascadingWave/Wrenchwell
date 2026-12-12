using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 review fix round 3, OR40 (orchestrator review at db32fb75; PackSourceReports.OutsideRowsAsync, PackSourceReports.cs:164-196 at db32fb75).
/// The outside-copy register ("Outside inspection copy missing", source pack_outside_copies) reads each layout's outside_copy block through
/// JsonText.StringOrNull: a missing or non-text kind_field / kind_value reads null, fields.GetValueOrDefault("") is null, and null != null is false,
/// so the kind test passes for EVERY signed record of the layout; a missing or non-text copy_field reads null != "true", so every record is "no copy
/// on file". A malformed block therefore lists signed records (own-shop ones included) as missing an outside copy: a wrong compliance list.
/// CONTRACT: a block whose kind_field, kind_value or copy_field is not non-empty text is skipped (the layout lists nothing).
/// World: the FLT-40 world (FleetR3Flt40Tests: InspectionWorldAsync, DanaW with the inspector verbs and reports.view, Pelican's outside report of
/// 15 February signed slot 2 on 16 February, no copy on file). record_type.layouts is PLATFORM data (rules.record_type, no org_id, shared by every
/// organization), so the shipped layout is NEVER altered: set-up APPENDS a clone of the record's own layout under a unique layout_version with the
/// malformed outside_copy block, points this test's locked record (superuser, triggers off) at that version, and removes the clone in finally.
/// Other organizations' records keep their own versions; the clone is checked to still be present after the run (no vacuous green).
/// Not reproducing (green at db32fb75, no test): kind_field missing alone or kind_value missing alone (a text on one side never equals null), and
/// kind_field "" with kind_value "" (GetValueOrDefault("") is null, never "").
/// </summary>
public sealed class Run16RoundFix3OutsideCopyTests(TestDatabase fx)
{
    private sealed record Ow(Pi P, R2Pack.Person Dana);

    private static readonly (string, string)[] FivePass = [("Service brakes", "pass"), ("Steering", "pass"), ("Tires", "pass"), ("Lighting", "pass"), ("Coupling devices", "pass")];

    private async Task<Ow> OutsideWorldAsync(string key)
    {
        var p = await InspectionWorldAsync(fx, key);
        var dana = await R4P.PersonAsync(fx, p.X, "DanaW", [p.North], [.. InspectorVerbs, "reports.view", "reports.export"]);
        return new Ow(p, dana);
    }

    /// <summary>Pelican's outside report of 15 February (no copy on file), signed slot 2 by Dana on 16 February.</summary>
    private async Task<Guid> SignedOutsideAsync(Ow o)
    {
        await MoveAsync(fx, o.P.W, At(2, 16, 10));
        var rec = await ReportAsync(o.Dana.Client, o.P.North, o.P.Trk101, OutsideFields(o.Dana.Id, Date(2, 15), o.P.Trk101), "PIR-PELICAN");
        await ComponentsAsync(o.Dana.Client, rec, FivePass);
        await SignOkAsync(fx, o.Dana, rec, 2, "Dana records the outside report");
        return rec;
    }

    private Task<int> LayoutVersionAsync(Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<int>(c, "SELECT layout_version FROM app.pack_record WHERE id = @r", ("r", record)));

    /// <summary>
    /// Appends a clone of layout <paramref name="from"/> of the periodic report record type under version <paramref name="to"/> with the outside_copy
    /// block <paramref name="block"/>, and points <paramref name="records"/> at it (set-up; the shipped layouts are untouched).
    /// </summary>
    private async Task CloneLayoutAsync(int from, int to, string block, params Guid[] records)
    {
        var n = await fx.SuperExecWithoutTriggersAsync("""
            UPDATE rules.record_type t
            SET layouts = t.layouts || jsonb_build_array(jsonb_set(jsonb_set(
                    (SELECT l FROM jsonb_array_elements(t.layouts) l WHERE l ->> 'layout_version' = @f::text LIMIT 1),
                    '{layout_version}', to_jsonb(@to::int)), '{outside_copy}', @b::jsonb, true))
            WHERE t.code = @c AND EXISTS (SELECT 1 FROM jsonb_array_elements(t.layouts) l WHERE l ->> 'layout_version' = @f::text)
            """, ("c", Report), ("f", from), ("to", to), ("b", block));
        Assert.True(n == 1, $"set-up: the {Report} record type carries layout version {from} (rows {n})");
        foreach (var r in records)
        {
            var m = await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET layout_version = @v WHERE id = @r", ("v", to), ("r", r));
            Assert.True(m == 1, $"set-up: record {r} points at the cloned layout {to}");
        }
    }

    private Task RemoveCloneAsync(int version) =>
        fx.SuperExecWithoutTriggersAsync("""
            UPDATE rules.record_type t
            SET layouts = (SELECT coalesce(jsonb_agg(e.l ORDER BY e.i), '[]'::jsonb) FROM jsonb_array_elements(t.layouts) WITH ORDINALITY e(l, i)
                           WHERE (e.l ->> 'layout_version') IS DISTINCT FROM @v::text)
            WHERE t.code = @c AND EXISTS (SELECT 1 FROM jsonb_array_elements(t.layouts) l WHERE l ->> 'layout_version' = @v::text)
            """, ("c", Report), ("v", version));

    private async Task CloneStillPresentAsync(int version)
    {
        var rows = await Run6.R4Fix.SuperScalarAsync(fx, """
            SELECT count(*)::text FROM rules.record_type t, jsonb_array_elements(t.layouts) l WHERE t.code = @c AND l ->> 'layout_version' = @v::text
            """, ("c", Report), ("v", version));
        Assert.True(rows == "1", $"set-up control: the cloned layout {version} is still in place after the run (rows {rows}); a reload removed it, the case proved nothing");
    }

    private static int UniqueVersion() => Random.Shared.Next(700_000, 799_999);

    private async Task<bool> ListedAsync(Ow o) =>
        RowOfTag(await RowsAsync(o.Dana.Client, await ReportCodeAsync(o.Dana.Client, OutsideTitle)), "TRK-101") is not null;

    // Pin (green at db32fb75): the clone mechanism itself; a clone with the shipped (well-formed) block lists TRK-101 exactly as the shipped layout.
    [Fact] // OR40 (control, pin): the record pointed at a clone of its layout with the shipped outside_copy block is still listed (TRK-101)
    public async Task OR40_GivenWellFormedClonedBlock_WhenRegisterRuns_ThenRecordListed()
    {
        var o = await OutsideWorldAsync("r16fx3-or40c");
        var rec = await SignedOutsideAsync(o);
        var version = UniqueVersion();
        await CloneLayoutAsync(await LayoutVersionAsync(o.P.Org, rec), version,
            """{"kind_field":"performed_by_kind","kind_value":"outside","copy_field":"copy_on_file","entity_field":"entity_name","date_field":"inspection_date"}""", rec);
        try
        {
            Assert.True(await ListedAsync(o), "the well-formed cloned block lists TRK-101 (outside, no copy on file)");
            await CloneStillPresentAsync(version);
        }
        finally
        {
            await RemoveCloneAsync(version);
        }
    }

    // Expected red (db32fb75): the outside record IS listed. copy_field missing / a number / "" reads null (StringOrNull), the copy lookup
    // fields[""] is null != "true"; kind_field and kind_value both missing (or kind_value a non-text with kind_field missing) read null == null, so
    // the kind test passes and the record is "no copy on file".
    [Theory] // OR40: the outside record's layout has a malformed outside_copy block (copy_field missing, a number or empty text; kind_field and kind_value missing; kind_field missing and kind_value a number): the block is skipped, TRK-101 is NOT listed
    [InlineData("copy-missing", """{"kind_field":"performed_by_kind","kind_value":"outside","entity_field":"entity_name","date_field":"inspection_date"}""")]
    [InlineData("copy-number", """{"kind_field":"performed_by_kind","kind_value":"outside","copy_field":5,"entity_field":"entity_name","date_field":"inspection_date"}""")]
    [InlineData("copy-empty", """{"kind_field":"performed_by_kind","kind_value":"outside","copy_field":"","entity_field":"entity_name","date_field":"inspection_date"}""")]
    [InlineData("kind-both-missing", """{"copy_field":"copy_on_file","entity_field":"entity_name","date_field":"inspection_date"}""")]
    [InlineData("kind-value-number", """{"kind_value":7,"copy_field":"copy_on_file","entity_field":"entity_name","date_field":"inspection_date"}""")]
    public async Task OR40_GivenMalformedOutsideCopyBlock_WhenRegisterRuns_ThenBlockSkipped(string key, string block)
    {
        var o = await OutsideWorldAsync("r16fx3-or40-" + key);
        var rec = await SignedOutsideAsync(o);
        var version = UniqueVersion();
        await CloneLayoutAsync(await LayoutVersionAsync(o.P.Org, rec), version, block, rec);
        try
        {
            Assert.False(await ListedAsync(o), $"a malformed outside_copy block ({key}) is skipped: TRK-101 is not listed as missing an outside copy");
            await CloneStillPresentAsync(version);
        }
        finally
        {
            await RemoveCloneAsync(version);
        }
    }

    // Expected red (db32fb75): with kind_field and kind_value missing the kind test is null == null, and copy_on_file is absent on an own-shop
    // report, so the OWN-SHOP record (never an outside inspection) is listed as missing an outside copy.
    [Fact] // OR40: an OWN-SHOP report (Luis, 16 February) on a layout whose outside_copy block lacks kind_field and kind_value: not listed
    public async Task OR40_GivenOwnShopRecordAndKindlessBlock_WhenRegisterRuns_ThenNotListed()
    {
        var o = await OutsideWorldAsync("r16fx3-or40o");
        var own = await SignedReportAsync(fx, o.P, Date(2, 16), FourPass, title: "PIR-OWN");
        Assert.False(await ListedAsync(o), "set-up control: a well-formed layout never lists the own-shop report");
        var version = UniqueVersion();
        await CloneLayoutAsync(await LayoutVersionAsync(o.P.Org, own), version, """{"copy_field":"copy_on_file","entity_field":"entity_name","date_field":"inspection_date"}""", own);
        try
        {
            Assert.False(await ListedAsync(o), "the kindless block is skipped: the own-shop report is not listed");
            await CloneStillPresentAsync(version);
        }
        finally
        {
            await RemoveCloneAsync(version);
        }
    }
}
