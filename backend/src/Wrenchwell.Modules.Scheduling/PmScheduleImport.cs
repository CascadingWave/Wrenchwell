using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;
using PS = Wrenchwell.Modules.Scheduling.Contracts.PmStates;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 4 R4 PM CSV export and import (PMS-18; Functional Spec PM v1 7.12, 8; Addendum D22; forks K61, K63, K65). One row per PM; the header
/// is server-defined (always "number" and "name"; number empty = a new PM). Export follows the PM list filters and the caller's sites, is
/// written by the server with formula neutralisation (SharedKernel CsvText) and audited scheduling.export.created with the filter and the
/// row count. Import: preview is a dry run that writes ONLY the pm_import_batch row (state previewed; the report and the planned changes in
/// its report, never the file content); commit applies every planned change in the request's one transaction (all-or-nothing): new PMs and
/// ordinary edits through the same create/edit paths (created_actor_kind import, import_batch_id, the audit actor stays the committing user
/// with audit source import_batch and the batch id in the payload); a row touching a protected attribute of a regulated PM becomes a
/// change proposal ("pending approval"). A cell equal to what the export writes for the PM leaves that attribute untouched, so exporting and
/// re-importing a file changes nothing. A committed batch is final (a second commit is 409).
/// </summary>
public sealed partial class PmScheduleService
{
    private const string ExportEntity = "pm_schedule_export";
    private const string ImportSource = "import_batch";
    private const string OpCreate = "create";
    private const string OpUpdate = "update";
    private const string OpProposal = "proposal";
    private const int FileNameMax = 255;
    private const char ListSeparator = ';';
    private const char PairSeparator = '@';

    private static readonly string[] Columns =
    [
        "number", "name", "description", "kind", "state", "regulated", "work_order_type_id", "priority_id", "checklist_template_id", "work_order_template_id",
        "procedure_revision", "estimated_hours", "assignee_team_id", "lead_time_days", "auto_approve", "open_order_policy", "season_months", "active_from", "active_to",
        "hard_max_value", "hard_max_unit", "earliest_allowed_value", "earliest_allowed_unit", "source_citation", "interval_effective_date", "hard_max_action",
        "early_completion_rule", "exclusion_roll", "parent_number", "asset_tags", "class_targets", "location_ids", "trigger_kind", "interval_n", "interval_unit", "mode",
        "anchor_date", "window_min_days", "window_max_days", "meter_id", "count_from", "event_code",
    ];

    private static readonly string[] TargetColumns = ["asset_tags", "class_targets", "location_ids"];

    private static readonly string[] TriggerColumns = ["trigger_kind", "interval_n", "interval_unit", "mode", "anchor_date", "window_min_days", "window_max_days", "meter_id", "count_from", "event_code"];

    private sealed record PlannedOp(int Line, string Kind, Guid? PmId, int? RowVersion, string? Number, string Name, PmScheduleInput Input);

    private sealed record StoredReport(int Rows, int Creates, int Updates, int Unchanged, int Proposals, List<PmImportError> Errors, List<string> PendingApproval, List<PlannedOp> Ops,
        string FileName);

    // ================================================================================================ export (spec 7.12, 8)

    public async Task<PmCsvFile> ExportAsync(string? state, string? q, bool? regulated = null, CancellationToken ct = default)
    {
        // the list filters and the caller's sites (scheduling.view); no state = the list screen's default (retired left out), state=all = every state
        var st = string.IsNullOrWhiteSpace(state) ? null : state.Trim();
        var all = await ListAsync(st is null || st == PmStates.AnyState ? null : st, q, regulated, ct);
        IReadOnlyList<PmScheduleSummary> list = st is null ? [.. all.Where(s => PmStates.ListDefault.Contains(s.State))] : all;
        // review fix round 1 F10 (S3, RS): rows and targets only at the caller's scheduling.export sites within its view sites
        var exportSites = await ExportSitesAsync(ct);
        // Run 7 CO-R7-13 (CSE-R6-50): the per-PM live-target check stops at max + 1 PMs; the exact total is not computed past the cap
        var max = await ExportPlan.MaxRowsAsync(rules, ExportPlan.ExportsRuleSet, ct);
        var ids = new List<Guid>();
        foreach (var s in list)
        {
            if (await LiveTargetAtAsync(s.Id, exportSites, ct)) ids.Add(s.Id); // a PM with no live target at an export site is not in the file
            if (ids.Count > max)
                throw SizeRefusal.ExportTooLarge(ids.Count, max, // Run 7 ONB-R7-7 (RB-17): the one size-refusal shape
                    $"This export has more than {max.ToString(CultureInfo.InvariantCulture)} rows; one export takes at most {max.ToString(CultureInfo.InvariantCulture)}. Narrow the filter and export again.");
        }

        // Run 6 R3a (CO-R6-6, K313): the count (the PMs in the file) and the cap (rule exports max_rows) before the first byte; the event is
        // committed before streaming; each PM's cells are read while the response streams (never every row in memory)
        await ExportPlan.EnsureCapAsync(rules, ExportPlan.ExportsRuleSet, ids.Count, ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.ExportCreated, ExportEntity, Ids.New(), null,
            new { filter = new { q, state = st ?? string.Join(",", PmStates.ListDefault), regulated }, row_count = ids.Count, format = "csv", columns = Columns.Length }), ct);
        log.LogInformation("PM export of {Rows} rows", ids.Count);
        return new PmCsvFile(await ExportPlan.StreamAsync(db, $"pm-schedules-{clock.UtcNow:yyyyMMdd-HHmmss}.csv", Columns, ExportRowsAsync(ids, exportSites, ct), ct, rules: rules), ids.Count);
    }

    private async IAsyncEnumerable<IReadOnlyList<object?>> ExportRowsAsync(List<Guid> ids, SiteSet? exportSites,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var id in ids)
        {
            var p = await db.Set<PmSchedule>().AsNoTracking().SingleAsync(x => x.Id == id, ct);
            var cells = await ExportCellsAsync(p, exportSites, ct);
            yield return [.. Columns.Select(c => (object?)cells[c])];
        }
    }

    public PmCsvFile Template() => new(new CsvStream("pm-import-template.csv", Columns, CsvStream.FromList([])), 0);

    /// <summary>
    /// The cells of one PM as the export writes them (raw text; CsvText neutralises and quotes when writing). G4-B5 (CSE-B5): only the targets at
    /// <paramref name="viewSites"/> are written; a target at another site never appears (no tag, no id). Review fix F10: the export passes the caller's
    /// export sites (<see cref="ExportSitesAsync"/>); the import comparison passes the view sites (review fix round 2, G2).
    /// </summary>
    private async Task<Dictionary<string, string>> ExportCellsAsync(PmSchedule p, SiteSet? viewSites, CancellationToken ct)
    {
        var i = await CurrentInputAsync(p, ct);
        var hidden = await HiddenTargetsAsync(p.Id, viewSites, ct);
        if (hidden.Count > 0) i = i with { Targets = [.. (i.Targets ?? []).Where(t => !hidden.Contains(TargetKey(t)))] };
        var assetIds = (i.Targets ?? []).Where(t => t.TargetType == PmTargetTypes.Asset && t.AssetId != null).Select(t => t.AssetId!.Value).ToList();
        var tags = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Tag, ct);
        var parent = p.ParentPmScheduleId is { } pid ? await db.Set<PmSchedule>().AsNoTracking().Where(x => x.Id == pid).Select(x => x.Number).SingleOrDefaultAsync(ct) : null;
        var d = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["number"] = p.Number, ["name"] = i.Name ?? string.Empty, ["description"] = i.Description ?? string.Empty, ["kind"] = i.Kind ?? string.Empty, ["state"] = p.State,
            ["regulated"] = (i.Regulated ?? false) ? "true" : "false", ["work_order_type_id"] = G(i.WorkOrderTypeId), ["priority_id"] = G(i.PriorityId),
            ["checklist_template_id"] = G(i.ChecklistTemplateId), ["work_order_template_id"] = G(i.WorkOrderTemplateId), ["procedure_revision"] = i.ProcedureRevision ?? string.Empty,
            ["estimated_hours"] = N(i.EstimatedHours), ["assignee_team_id"] = G(i.AssigneeTeamId), ["lead_time_days"] = N(i.LeadTimeDays), ["auto_approve"] = i.AutoApprove ?? string.Empty,
            ["open_order_policy"] = i.OpenOrderPolicy ?? string.Empty, ["season_months"] = i.SeasonMonths is null ? string.Empty : string.Join(ListSeparator, i.SeasonMonths),
            ["active_from"] = Dt(i.ActiveFrom), ["active_to"] = Dt(i.ActiveTo), ["hard_max_value"] = N(i.HardMaxValue), ["hard_max_unit"] = i.HardMaxValue is null ? string.Empty : i.HardMaxUnit ?? string.Empty,
            ["earliest_allowed_value"] = N(i.EarliestAllowedValue), ["earliest_allowed_unit"] = i.EarliestAllowedUnit ?? string.Empty, ["source_citation"] = i.SourceCitation ?? string.Empty,
            ["interval_effective_date"] = Dt(i.IntervalEffectiveDate), ["hard_max_action"] = i.HardMaxAction ?? string.Empty, ["early_completion_rule"] = i.EarlyCompletionRule ?? string.Empty,
            ["exclusion_roll"] = i.ExclusionRoll ?? PmExclusionRolls.Forward, ["parent_number"] = parent ?? string.Empty,
            ["asset_tags"] = string.Join(ListSeparator, (i.Targets ?? []).Where(t => t.TargetType == PmTargetTypes.Asset && t.AssetId != null).Select(t => tags.GetValueOrDefault(t.AssetId!.Value) ?? string.Empty)),
            ["class_targets"] = string.Join(ListSeparator, (i.Targets ?? []).Where(t => t.TargetType == PmTargetTypes.AssetClass).Select(t => $"{t.AssetClassId}{PairSeparator}{t.SiteId}")),
            ["location_ids"] = string.Join(ListSeparator, (i.Targets ?? []).Where(t => t.TargetType == PmTargetTypes.Location).Select(t => G(t.LocationId))),
        };
        foreach (var c in TriggerColumns) d[c] = string.Empty;
        if ((i.Triggers ?? []).FirstOrDefault(t => t.Active ?? true) is { } first)
        {
            d["trigger_kind"] = first.Kind;
            if (first.Kind == PmTriggerKinds.Calendar && first.Calendar is { } cal)
            {
                d["interval_n"] = N(cal.IntervalN);
                d["interval_unit"] = cal.IntervalUnit;
                d["mode"] = cal.Mode;
                d["anchor_date"] = Dt(cal.AnchorDate);
                d["window_min_days"] = N(cal.WindowMinDays);
                d["window_max_days"] = N(cal.WindowMaxDays);
            }
            else if (first.Kind == PmTriggerKinds.Meter && first.Params is { } mp)
            {
                d["interval_n"] = (string?)mp[PmMeterParams.IntervalValue]?.ToJsonString() ?? string.Empty;
                d["meter_id"] = (string?)mp[PmMeterParams.MeterId] ?? string.Empty;
                d["count_from"] = (string?)mp[PmMeterParams.CountFrom] ?? string.Empty;
            }
            else if (first.Kind == PmTriggerKinds.Event && first.Params is { } ep)
            {
                d["event_code"] = (string?)ep[PmEventParams.EventCode] ?? string.Empty;
            }
        }

        return d;
    }

    private static string G(Guid? g) => g?.ToString() ?? string.Empty;

    // G4 self-review (CR-2): a class target is per site (class|site), so its key carries the site; asset and location targets have one site each
    private static (string, Guid?, Guid?, Guid?, Guid?) TargetKey(PmTargetInput t) =>
        (t.TargetType, t.AssetId, t.AssetClassId, t.LocationId, t.TargetType == PmTargetTypes.AssetClass ? t.SiteId : null);

    /// <summary>G4-B5: the live targets of the PM at sites outside <paramref name="viewSites"/> (empty for an all-sites caller), with their full input.</summary>
    private async Task<List<PmTargetInput>> OutOfScopeTargetsAsync(Guid pmId, SiteSet? viewSites, CancellationToken ct)
    {
        if (viewSites is null || viewSites.AllSites) return [];
        var rows = await db.Set<PmTarget>().AsNoTracking().Where(t => t.PmScheduleId == pmId && t.RemovedAt == null && t.TargetType != PmStopValues.TargetType)
            .OrderBy(t => t.Sequence).ToListAsync(ct);
        return [.. rows.Where(t => !viewSites.SiteIds.Contains(t.SiteId))
            .Select(t => new PmTargetInput(t.TargetType, t.AssetId, t.AssetClassId, t.LocationId, t.TargetType == PmTargetTypes.AssetClass ? t.SiteId : null))];
    }

    /// <summary>
    /// Review fix round 1 F10 (S3): the sites the PM CSV export writes, scheduling.export intersected with scheduling.view (null for a system actor).
    /// Export only: the import compares and replaces against the view sites (review fix round 2, G2).
    /// </summary>
    private async Task<SiteSet?> ExportSitesAsync(CancellationToken ct)
    {
        var view = await SitesAsync(Actions.View, ct);
        var export = await SitesAsync(Actions.Export, ct);
        return view is null ? export : export is null ? view : view.Intersect(export);
    }

    private async Task<bool> LiveTargetAtAsync(Guid pmId, SiteSet? sites, CancellationToken ct)
    {
        if (sites is null || sites.AllSites) return true;
        var ids = sites.SiteIds.ToList();
        return await db.Set<PmTarget>().AsNoTracking().AnyAsync(t => t.PmScheduleId == pmId && t.RemovedAt == null && ids.Contains(t.SiteId), ct);
    }

    private async Task<HashSet<(string, Guid?, Guid?, Guid?, Guid?)>> HiddenTargetsAsync(Guid pmId, SiteSet? viewSites, CancellationToken ct) =>
        [.. (await OutOfScopeTargetsAsync(pmId, viewSites, ct)).Select(TargetKey)];

    private static string N(decimal? v) => v?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static string N(int? v) => v?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static string Dt(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;

    // ================================================================================================ import preview (dry run)

    public async Task<PmImportReport> PreviewAsync(string? fileName, byte[] content, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        RefuseAi();
        var name = Clean(fileName) ?? "import.csv";
        if (name.Length > FileNameMax) name = name[..FileNameMax];
        // G4-B6 (CSE-B6): the upload limit is the platform rule data file.max_bytes, checked before the file is parsed
        // Run 7 ONB-R7-7 (RB-17): every size refusal in the one shape (422 with code, numbers, extensions and errors.file)
        var maxBytes = await rules.IntAsync(RuleSets.Operational, "file.max_bytes", ct);
        if (content.Length > maxBytes) throw SizeRefusal.FileTooLarge(content.Length, maxBytes);

        var (header, records) = ParseCsv(content);
        var max = await rules.IntAsync(PmRuleKeys.RuleSet, PmRuleKeys.ImportMaxRows, ct);
        if (records.Count == 0) throw new ValidationException("file", "The file has a header but no rows.");
        if (records.Count > max) throw SizeRefusal.ImportRows(records.Count, max, "PM import");
        // Run 7 ONB-R7-7-AC3 (BR-30): the organization's limits as the framework applies them: limit.import_rows (422 import_too_large) and
        // the file storage limit (its existing refusal), before anything is stored
        try
        {
            await limits.EnsureWithinAsync(Wrenchwell.Modules.Operations.Contracts.LimitKinds.ImportRows, records.Count, ct);
        }
        catch (Wrenchwell.Modules.Operations.Contracts.TenantLimitExceededException e) when (e.Kind == Wrenchwell.Modules.Operations.Contracts.LimitKinds.ImportRows)
        {
            var limit = (long)e.Limit;
            throw SizeRefusal.ImportTooLarge(records.Count, limit,
                $"The file has {records.Count.ToString(CultureInfo.InvariantCulture)} rows; your organization's limit is {limit.ToString(CultureInfo.InvariantCulture)} rows per import. Split it into smaller files.");
        }

        await limits.EnsureWithinAsync(Wrenchwell.Modules.Operations.Contracts.LimitKinds.FileStorageBytes, content.LongLength, ct);
        var col = header.Select((h, k) => (Key: Norm(h), k)).GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.First().k, StringComparer.Ordinal);
        if (!col.ContainsKey(Norm("name")) || !col.ContainsKey(Norm("number")))
        {
            throw new ValidationException("file", "The header must hold the columns number and name (download the template).");
        }

        var errors = new List<PmImportError>();
        var ops = new List<PlannedOp>();
        var pending = new List<string>();
        int creates = 0, updates = 0, unchanged = 0, proposals = 0;
        var namesInFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // review fix round 2 (G2): the caller's site sets once per request (never an access lookup per row)
        var view = await SitesAsync(Actions.View, ct);
        // review fix round 3 (H1): a caller who can export at ANY site compares and keeps against the sites they can export (the same
        // set the export wrote, so their own file never drops a target it could not contain); a caller with no usable export (import only)
        // compares against the view sites (G2).
        // Run 5 R4 (CO-R5-2 O1/O2): "can export" is the USABLE export set (scheduling.export intersected with scheduling.view, ExportSitesAsync),
        // never the raw export grant: an export grant at a site the caller cannot view is not usable, and a target at such a site is outside the
        // compare set (treated as unknown, kept and never revealed).
        var usableExport = await ExportSitesAsync(ct);
        var holdsExport = usableExport is null || usableExport.AllSites || usableExport.SiteIds.Count > 0;
        var compare = holdsExport ? usableExport : view;
        var scope = new ImportScope(view, await SitesAsync(Actions.Create, ct), await SitesAsync(Actions.Edit, ct), compare);
        foreach (var (line, cells) in records)
        {
            string Cell(string c) => col.TryGetValue(Norm(c), out var k) && k < cells.Count ? CsvText.Restore(cells[k]) : string.Empty;
            bool Has(string c) => col.ContainsKey(Norm(c));
            var rowErrors = new List<PmImportError>();
            var op = await PlanRowAsync(line, Cell, Has, rowErrors, scope, ct);
            if (op is not null && !namesInFile.Add(op.Name)) rowErrors.Add(new PmImportError(line, "name", "Another row of this file has the same name."));
            if (rowErrors.Count > 0)
            {
                errors.AddRange(rowErrors);
                continue;
            }

            switch (op!.Kind)
            {
                case OpCreate: creates++; ops.Add(op); break;
                case OpUpdate: updates++; ops.Add(op); break;
                case OpProposal:
                    proposals++;
                    ops.Add(op);
                    pending.Add($"{op.Number} {op.Name}");
                    break;
                default: unchanged++; break;
            }
        }

        var stored = new StoredReport(records.Count, creates, updates, unchanged, proposals, errors, pending, ops, name);
        var batch = new PmImportBatch { Id = Ids.New(), FileName = name, RowCount = records.Count, State = Run4PmR4Values.ImportPreviewed, Report = JsonSerializer.Serialize(stored, Json) };
        db.Add(batch);
        await db.SaveChangesAsync(ct);
        if (errors.Count > 0)
        {
            // Run 7 ONB-R7-7-AC4 (RB-18): the failed rows as a file, stored once with the batch (kept with pm_import_batch), so every download is the same bytes
            await files.StoreAsync(ErrorFileName(name), "text/csv", ErrorFile(header, records, errors), ErrorFileOwner, batch.Id, ct);
        }

        log.LogInformation("PM import {BatchId} previewed: {Rows} rows, {Creates} creates, {Updates} updates, {Proposals} proposals, {Errors} errors",
            batch.Id, records.Count, creates, updates, proposals, errors.Count);
        return new PmImportReport(batch.Id, batch.State, records.Count, creates, updates, unchanged, proposals, errors, pending);
    }

    /// <summary>Review fix round 2 (G2): the caller's scheduling.view, create and edit sites, read once per import preview.</summary>
    /// <summary>The caller's site sets for one import request; <see cref="Compare"/> is the set targets are compared, replaced and kept against (H1).</summary>
    private sealed record ImportScope(SiteSet? View, SiteSet? Create, SiteSet? Edit, SiteSet? Compare);

    /// <summary>One row: the PM it names (number, else name), the input it asks for, validated as the create/edit paths would; null with errors when refused.</summary>
    private async Task<PlannedOp?> PlanRowAsync(int line, Func<string, string> cell, Func<string, bool> has, List<PmImportError> errors, ImportScope scope, CancellationToken ct)
    {
        void Err(string field, string reason) => errors.Add(new PmImportError(line, field, reason));
        var number = Clean(cell("number"));
        var rowName = Clean(cell("name"));
        PmSchedule? existing = null;
        var viewSites = scope.View;
        if (number is not null)
        {
            existing = await db.Set<PmSchedule>().AsNoTracking().SingleOrDefaultAsync(x => x.Number == number, ct);
            if (existing is null || !await VisibleToAsync(existing.Id, viewSites, ct))
            {
                Err("number", "No PM of yours has this number. Leave the number empty to create a new PM.");
                return null;
            }
        }
        else if (rowName is not null)
        {
            var lower = rowName.ToLower();
            existing = await db.Set<PmSchedule>().AsNoTracking().SingleOrDefaultAsync(x => x.State != PS.Retired && x.Name.ToLower() == lower, ct);
            if (existing is not null && !await VisibleToAsync(existing.Id, viewSites, ct)) existing = null;
        }

        if (existing is { State: PS.Retired })
        {
            Err("number", "This PM is retired and cannot be changed.");
            return null;
        }

        var current = existing is null ? null : await CurrentInputAsync(existing, ct);
        // G4-B5 / review fix round 2 (G2): the row is compared with the PM as the caller can VIEW it (only targets at their view sites); the export's
        // narrowing to the export sites (F10) is not applied here, so an import-only caller (no scheduling.export) compares against what they can see
        var exported = existing is null ? null : await ExportCellsAsync(existing, scope.Compare, ct);
        // a cell equal to the export of the PM keeps the attribute as it is (round trip = no change); a missing column too
        bool Changed(string c) => has(c) && (exported is null || !string.Equals(cell(c), exported[c], StringComparison.Ordinal));
        var i = current ?? new PmScheduleInput(null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null,
            null, null, [], [], null, null, null);

        string? Text(string c) => Clean(cell(c));
        Guid? Id(string c)
        {
            var t = Text(c);
            if (t is null) return null;
            if (Guid.TryParse(t, out var g)) return g;
            Err(c, "Enter an id from the export (a UUID).");
            return null;
        }

        int? Int(string c)
        {
            var t = Text(c);
            if (t is null) return null;
            if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return v;
            Err(c, "Enter a whole number.");
            return null;
        }

        decimal? Dec(string c)
        {
            var t = Text(c);
            if (t is null) return null;
            if (decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) return v;
            Err(c, "Enter a number.");
            return null;
        }

        DateOnly? Day(string c)
        {
            var t = Text(c);
            if (t is null) return null;
            if (DateOnly.TryParseExact(t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
            Err(c, "Enter a date as yyyy-mm-dd (site-local).");
            return null;
        }

        bool? Bool(string c)
        {
            var t = Text(c);
            if (t is null) return null;
            if (bool.TryParse(t, out var b)) return b;
            Err(c, "Enter true or false.");
            return null;
        }

        if (Changed("name")) i = i with { Name = Text("name") };
        if (Changed("description")) i = i with { Description = Text("description") };
        if (Changed("kind")) i = i with { Kind = Text("kind") };
        if (Changed("regulated")) i = i with { Regulated = Bool("regulated") };
        if (Changed("work_order_type_id")) i = i with { WorkOrderTypeId = Id("work_order_type_id") };
        if (Changed("priority_id")) i = i with { PriorityId = Id("priority_id") };
        if (Changed("checklist_template_id")) i = i with { ChecklistTemplateId = Id("checklist_template_id") };
        if (Changed("work_order_template_id")) i = i with { WorkOrderTemplateId = Id("work_order_template_id") };
        if (Changed("procedure_revision")) i = i with { ProcedureRevision = Text("procedure_revision") };
        if (Changed("estimated_hours")) i = i with { EstimatedHours = Dec("estimated_hours") };
        if (Changed("assignee_team_id")) i = i with { AssigneeTeamId = Id("assignee_team_id") };
        if (Changed("lead_time_days")) i = i with { LeadTimeDays = Int("lead_time_days") };
        if (Changed("auto_approve")) i = i with { AutoApprove = Text("auto_approve") };
        if (Changed("open_order_policy")) i = i with { OpenOrderPolicy = Text("open_order_policy") };
        if (Changed("season_months"))
        {
            var months = new List<int>();
            foreach (var m in (Text("season_months") ?? string.Empty).Split(ListSeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(m, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) months.Add(v);
                else Err("season_months", "List the months as numbers 1 to 12 separated by ;.");
            }

            i = i with { SeasonMonths = months.Count == 0 ? null : months };
        }

        if (Changed("active_from")) i = i with { ActiveFrom = Day("active_from") };
        if (Changed("active_to")) i = i with { ActiveTo = Day("active_to") };
        if (Changed("hard_max_value")) i = i with { HardMaxValue = Int("hard_max_value") };
        if (Changed("hard_max_unit")) i = i with { HardMaxUnit = Text("hard_max_unit") };
        if (Changed("earliest_allowed_value")) i = i with { EarliestAllowedValue = Int("earliest_allowed_value") };
        if (Changed("earliest_allowed_unit")) i = i with { EarliestAllowedUnit = Text("earliest_allowed_unit") };
        if (Changed("source_citation")) i = i with { SourceCitation = Text("source_citation") };
        if (Changed("interval_effective_date")) i = i with { IntervalEffectiveDate = Day("interval_effective_date") };
        if (Changed("hard_max_action")) i = i with { HardMaxAction = Text("hard_max_action") };
        if (Changed("early_completion_rule")) i = i with { EarlyCompletionRule = Text("early_completion_rule") };
        if (Changed("exclusion_roll")) i = i with { ExclusionRoll = Text("exclusion_roll") };
        if (Changed("parent_number"))
        {
            Guid? parent = null;
            if (Text("parent_number") is { } pn)
            {
                parent = await db.Set<PmSchedule>().AsNoTracking().Where(x => x.Number == pn).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
                if (parent is null) Err("parent_number", "No PM has this number.");
            }

            i = i with { ParentPmScheduleId = parent };
        }

        if (TargetColumns.Any(Changed))
        {
            // G4-B5 / G2 / H1: the file replaces only the targets at the compare sites (export sites when the caller exports, else view sites); the
            // targets at other sites are kept as they are
            // (once: a kept target the file also names is not doubled)
            var fileTargets = await TargetsOfAsync(cell, Err, ct);
            var named = fileTargets.Select(TargetKey).ToHashSet();
            var kept = existing is null ? [] : (await OutOfScopeTargetsAsync(existing.Id, scope.Compare, ct)).Where(t => !named.Contains(TargetKey(t)));
            i = i with { Targets = [.. fileTargets, .. kept] };
        }
        if (TriggerColumns.Any(Changed)) i = i with { Triggers = TriggersOf(cell, i.Triggers ?? [], Err) };
        if (errors.Count > 0) return null;

        CheckedInput checkedInput;
        try
        {
            // Run 12 R4: an import row keeps its row errors (an unknown or out-of-scope target is a row error here, never the whole file's 404)
            importingRow = true;
            checkedInput = await ValidateAsync(i, existing, ct);
        }
        catch (ValidationException ve)
        {
            foreach (var (field, messages) in ve.Errors) Err(field, string.Join(" ", messages));
            return null;
        }
        catch (CodedException ce) when (ce.Status == 422)
        {
            Err(ce.Code == PmBasisCodes.BasisNoteRequired ? "basisNote" : "basisKind", ce.Message); // Run 12 R4 (SAF-05): the basis refusal is the row's
            return null;
        }
        finally
        {
            importingRow = false;
        }

        var mine = existing is null ? scope.Create : scope.Edit;
        var sites = checkedInput.Targets.Select(t => t.SiteId).Concat(existing is null ? [] : await db.Set<PmTarget>().AsNoTracking()
            .Where(t => t.PmScheduleId == existing.Id && t.RemovedAt == null).Select(t => t.SiteId).ToListAsync(ct)).Distinct().ToList();
        if (mine is not null && !mine.AllSites && sites.Any(s => !mine.SiteIds.Contains(s)))
        {
            Err(TargetColumns[0], existing is null ? "You cannot create PM schedules at one of these sites." : "You cannot edit this PM schedule at one of its sites.");
            return null;
        }

        var lowerName = checkedInput.Name.ToLower();
        if (await db.Set<PmSchedule>().AnyAsync(x => x.State != PS.Retired && x.Name.ToLower() == lowerName && x.Id != (existing == null ? Guid.Empty : existing.Id), ct))
        {
            Err("name", "Another PM schedule already has this name.");
            return null;
        }

        if (existing is null) return new PlannedOp(line, OpCreate, null, null, null, checkedInput.Name, checkedInput.Input);
        var changes = AllChanges(current!, checkedInput);
        if (changes.Count == 0) return new PlannedOp(line, "unchanged", existing.Id, existing.RowVersion, existing.Number, checkedInput.Name, checkedInput.Input);
        // Gate 4 CSE-R7-G4-03 (RS): an update that makes an Active or Suspended PM regulated is a proposal too, as on the screen
        if ((existing.Regulated || changes.Contains("regulated")) && existing.State != PS.Draft && changes.Any(k => ProtectedNames.Contains(k)))
        {
            if (existing.State is not (PS.Active or PS.Suspended)) Err("number", "This regulated PM changes only through an approved proposal once it is active.");
            else if (await db.Set<PmChangeProposal>().AnyAsync(x => x.PmScheduleId == existing.Id && x.State == PmProposalStates.Proposed, ct))
            {
                Err("number", "A change to this PM is already waiting for approval.");
            }

            return errors.Count > 0 ? null : new PlannedOp(line, OpProposal, existing.Id, existing.RowVersion, existing.Number, checkedInput.Name, checkedInput.Input);
        }

        return new PlannedOp(line, OpUpdate, existing.Id, existing.RowVersion, existing.Number, checkedInput.Name, checkedInput.Input);
    }

    private async Task<List<PmTargetInput>> TargetsOfAsync(Func<string, string> cell, Action<string, string> err, CancellationToken ct)
    {
        var result = new List<PmTargetInput>();
        foreach (var tag in Split(cell("asset_tags")))
        {
            var lower = tag.ToLower();
            var asset = await db.Set<Asset>().AsNoTracking().Where(a => a.Tag.ToLower() == lower).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
            if (asset is null) err("asset_tags", $"No asset has the tag {tag}.");
            else result.Add(new PmTargetInput(PmTargetTypes.Asset, asset, null, null, null));
        }

        foreach (var pair in Split(cell("class_targets")))
        {
            var parts = pair.Split(PairSeparator);
            if (parts.Length == 2 && Guid.TryParse(parts[0], out var cls) && Guid.TryParse(parts[1], out var site)) result.Add(new PmTargetInput(PmTargetTypes.AssetClass, null, cls, null, site));
            else err("class_targets", "Write a class target as classId@siteId.");
        }

        foreach (var loc in Split(cell("location_ids")))
        {
            if (Guid.TryParse(loc, out var l)) result.Add(new PmTargetInput(PmTargetTypes.Location, null, null, l, null));
            else err("location_ids", "Write a location target as its id.");
        }

        return result;
    }

    /// <summary>The first active trigger rebuilt from the trigger columns (its id kept when the kind is the same); the PM's other triggers are kept.</summary>
    private static List<PmTriggerInput> TriggersOf(Func<string, string> cell, IReadOnlyList<PmTriggerInput> existing, Action<string, string> err)
    {
        var first = existing.FirstOrDefault(t => t.Active ?? true);
        var others = existing.Where(t => !ReferenceEquals(t, first)).ToList();
        var kind = Clean(cell("trigger_kind")) ?? (Clean(cell("interval_n")) is not null && Clean(cell("event_code")) is null ? PmTriggerKinds.Calendar : null);
        var intervalText = Clean(cell("interval_n"));
        PmTriggerInput? rebuilt = null;
        switch (kind)
        {
            case PmTriggerKinds.Calendar:
            {
                if (intervalText is null)
                {
                    err("interval_n", "Enter the trigger interval.");
                    break;
                }

                if (!int.TryParse(intervalText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                {
                    err("interval_n", "Enter the interval as a whole number.");
                    break;
                }

                int? Opt(string c) => int.TryParse(Clean(cell(c)), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
                DateOnly? anchor = DateOnly.TryParseExact(Clean(cell("anchor_date")) ?? string.Empty, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var a) ? a : null;
                var baseCal = first?.Kind == PmTriggerKinds.Calendar ? first.Calendar : null;
                var cal = baseCal is null
                    ? new CalendarTrigger(n, Clean(cell("interval_unit")) ?? string.Empty, Clean(cell("mode")) ?? PmCalendarModes.Fixed, anchor, WindowMinDays: Opt("window_min_days"),
                        WindowMaxDays: Opt("window_max_days"))
                    : baseCal with
                    {
                        IntervalN = n, IntervalUnit = Clean(cell("interval_unit")) ?? string.Empty, Mode = Clean(cell("mode")) ?? baseCal.Mode, AnchorDate = anchor,
                        WindowMinDays = Opt("window_min_days"), WindowMaxDays = Opt("window_max_days"),
                    };
                rebuilt = new PmTriggerInput(baseCal is null ? null : first!.Id, PmTriggerKinds.Calendar, cal, null, true);
                break;
            }

            case PmTriggerKinds.Meter:
            {
                var prm = first?.Kind == PmTriggerKinds.Meter && first.Params is { } old ? (JsonObject)old.DeepClone() : [];
                prm[PmMeterParams.MeterId] = Clean(cell("meter_id"));
                prm[PmMeterParams.IntervalValue] = decimal.TryParse(intervalText, NumberStyles.Number, CultureInfo.InvariantCulture, out var iv) ? iv : null;
                if (Clean(cell("count_from")) is { } cf) prm[PmMeterParams.CountFrom] = cf;
                rebuilt = new PmTriggerInput(first?.Kind == PmTriggerKinds.Meter ? first.Id : null, PmTriggerKinds.Meter, null, prm, true);
                break;
            }

            case PmTriggerKinds.Event:
                rebuilt = new PmTriggerInput(first?.Kind == PmTriggerKinds.Event ? first.Id : null, PmTriggerKinds.Event, null,
                    new JsonObject { [PmEventParams.EventCode] = Clean(cell("event_code")) }, true);
                break;
            default:
                err("trigger_kind", "Give the trigger: calendar (with interval_n), meter or event.");
                break;
        }

        return rebuilt is null ? [.. existing] : [rebuilt, .. others];
    }

    private static IEnumerable<string> Split(string text) => text.Split(ListSeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static string Norm(string s) => string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    // ================================================================================================ import commit (all-or-nothing)

    public async Task<PmImportReport> CommitAsync(Guid batchId, CancellationToken ct = default)
    {
        RefuseAi();
        var batch = await db.Set<PmImportBatch>().SingleOrDefaultAsync(b => b.Id == batchId, ct) ?? throw new NotFoundException("Import batch");
        // G4-B7 (CSE-B7): a batch is committed only by the person who previewed it; anyone else gets the same 404 as for a batch that does not exist
        if (batch.CreatedBy != Me) throw new NotFoundException("Import batch");
        if (batch.State != Run4PmR4Values.ImportPreviewed) throw new CodedException(409, SchedulingCodes.InvalidTransition, $"This import is already {batch.State}.");
        var stored = JsonSerializer.Deserialize<StoredReport>(batch.Report, Json) ?? throw new ConflictException("This import has no report.");
        if (stored.Errors.Count > 0)
        {
            throw new CodedException(409, SchedulingCodes.InvalidTransition, "This import has rows with errors. Fix the file and preview it again.");
        }

        var ctx = actor as ActorContext;
        var source = ctx?.Source;
        _importBatchId = batch.Id;
        if (ctx is not null) ctx.Source = ImportSource; // K65: the audit actor stays the committing user, audit source import_batch
        try
        {
            foreach (var op in stored.Ops)
            {
                var reason = $"Import {stored.FileName} line {op.Line.ToString(CultureInfo.InvariantCulture)} (batch {batch.Id})";
                switch (op.Kind)
                {
                    case OpCreate:
                        await CreateAsync(new CreatePmSchedule(Ids.New(), op.Input), ct);
                        break;
                    case OpUpdate:
                        await UpdateAsync(op.PmId!.Value, new UpdatePmSchedule(op.Input, op.RowVersion!.Value, reason), ct);
                        break;
                    case OpProposal:
                        await ProposeAsync(op.PmId!.Value, new ProposePmChange(op.Input, reason, null, op.RowVersion!.Value), ct); // created_actor_kind import, the batch id
                        break;
                }
            }

            batch.State = Run4PmR4Values.ImportCommitted;
            batch.CommittedBy = Me;
            batch.CommittedAt = clock.UtcNow;
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "WW001" })
            {
                // M049 tg_a_pm_import_batch_state: a committed batch is final (a second commit at the same moment)
                throw new CodedException(409, SchedulingCodes.InvalidTransition, "This import was committed at the same moment by someone else.");
            }
        }
        finally
        {
            _importBatchId = null;
            if (ctx is not null) ctx.Source = source!;
        }

        log.LogInformation("PM import {BatchId} committed: {Creates} creates, {Updates} updates, {Proposals} proposals", batch.Id, stored.Creates, stored.Updates, stored.Proposals);
        return new PmImportReport(batch.Id, batch.State, stored.Rows, stored.Creates, stored.Updates, stored.Unchanged, stored.Proposals, [], stored.PendingApproval);
    }

    // ================================================================================================ error file (Run 7 ONB-R7-7, RB-18)

    /// <summary>The file_object attachment type of a PM import error file (attached_to_id = the pm_import_batch id; no value CHECK, M003).</summary>
    public const string ErrorFileOwner = "pm_import_batch";

    private const string RowNumberColumn = "row_number";
    private const string ErrorColumn = "error";

    /// <summary>
    /// The failed rows of the caller's OWN preview (the commit's rule: anyone else, and another organization, gets the same 404 as a missing
    /// batch); 404 too when the preview had no failed row. Downloadable while the batch exists (retention of pm_import_batch).
    /// </summary>
    public async Task<PmImportErrorFile> ErrorFileAsync(Guid batchId, CancellationToken ct = default)
    {
        var batch = await db.Set<PmImportBatch>().AsNoTracking().SingleOrDefaultAsync(b => b.Id == batchId, ct) ?? throw new NotFoundException("Import batch");
        if (batch.CreatedBy != Me) throw new NotFoundException("Import batch");
        var fileId = await db.Set<FileObject>().AsNoTracking().Where(f => f.AttachedToType == ErrorFileOwner && f.AttachedToId == batchId)
            .OrderByDescending(f => f.CreatedAt).Select(f => (Guid?)f.Id).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Error file");
        var stored = await files.ReadAsync(fileId, ct) ?? throw new NotFoundException("Error file");
        return new PmImportErrorFile(stored.Content, stored.File.OriginalName);
    }

    /// <summary>ONB-R7-7: the error file of a PM import (built by <see cref="PmImportErrorCsv"/>; a stored import artifact, not an export).</summary>
    private static byte[] ErrorFile(List<string> header, List<(int Line, List<string> Cells)> records, List<PmImportError> errors) =>
        PmImportErrorCsv.Build(header, records, errors, RowNumberColumn, ErrorColumn);

    private static string ErrorFileName(string source)
    {
        var stem = Path.GetFileNameWithoutExtension(source);
        if (stem.Length > 150) stem = stem[..150];
        return $"{stem}-errors.csv";
    }

    // ================================================================================================ CSV reading (RFC 4180)

    /// <summary>UTF-8 (a byte-order mark dropped), comma, double quotes, CRLF or LF; records numbered as the user counts them (the header is line 1); blank records skipped.</summary>
    private static (List<string> Header, List<(int Line, List<string> Cells)> Rows) ParseCsv(byte[] content)
    {
        string text;
        try
        {
            var offset = content.Length >= 3 && content[0] == 0xEF && content[1] == 0xBB && content[2] == 0xBF ? 3 : 0;
            text = new UTF8Encoding(false, true).GetString(content, offset, content.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            throw new ValidationException("file", "The file is not UTF-8 text. Save it as CSV UTF-8 and upload it again.");
        }

        var records = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var k = 0; k < text.Length; k++)
        {
            var ch = text[k];
            if (quoted)
            {
                if (ch == '"' && k + 1 < text.Length && text[k + 1] == '"')
                {
                    cell.Append('"');
                    k++;
                }
                else if (ch == '"')
                {
                    quoted = false;
                }
                else
                {
                    cell.Append(ch);
                }

                continue;
            }

            switch (ch)
            {
                case '"': quoted = true; break;
                case ',': row.Add(cell.ToString()); cell.Clear(); break;
                case '\r': break;
                case '\n':
                    row.Add(cell.ToString());
                    cell.Clear();
                    records.Add(row);
                    row = [];
                    break;
                default: cell.Append(ch); break;
            }
        }

        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            records.Add(row);
        }

        if (records.Count == 0 || records[0].All(string.IsNullOrWhiteSpace)) throw new ValidationException("file", "The file is empty. It needs the header row and at least one row.");
        var header = records[0].Select(h => h.Trim()).ToList();
        var rows = new List<(int, List<string>)>();
        for (var k = 1; k < records.Count; k++)
        {
            if (records[k].All(string.IsNullOrWhiteSpace)) continue;
            rows.Add((k + 1, records[k]));
        }

        return (header, rows);
    }
}
