using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// Numbering sequences (PLT-36 AC5, ref-plt-numbering). Allocation is one UPDATE ... RETURNING, so the row lock
/// serializes concurrent callers: each gets a distinct number. Gap-tolerant (a rolled-back caller's number is simply
/// not used), never reusing: the next number only moves forward, a prefix change affects only future numbers, and a
/// yearly restart puts the year in the number.
/// </summary>
public sealed class NumberingService(AppDbContext db, ActorContext actor, IAuditWriter audit, IConfigChangeLog changes) : INumberingService
{
    public static readonly string[] RestartRules = ["never", "yearly"];

    private sealed class Allocated
    {
        public long Number { get; set; }
        public string? Prefix { get; set; }
        public short Digits { get; set; }
        public string RestartRule { get; set; } = string.Empty;
        public short? Year { get; set; }
    }

    public async Task<string> NextAsync(string appliesTo, Guid? siteId = null, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var year = (short)(await BusinessDate.TodayAsync(db, ct)).Year;
        var row = await db.Database.SqlQuery<Allocated>($"""
            UPDATE app.numbering_sequence SET
              next_number = CASE WHEN restart_rule = 'yearly' AND last_reset_year IS DISTINCT FROM {year} THEN 2 ELSE next_number + 1 END,
              last_reset_year = CASE WHEN restart_rule = 'yearly' THEN {year} ELSE last_reset_year END,
              row_version = row_version + 1,
              updated_by = {actor.ActorId}
            WHERE org_id = {orgId} AND applies_to = {appliesTo} AND site_id IS NOT DISTINCT FROM {siteId}
            RETURNING next_number - 1 AS "Number", prefix AS "Prefix", digits AS "Digits", restart_rule AS "RestartRule", last_reset_year AS "Year"
            """).ToListAsync(ct);
        if (row.Count == 0) throw new NotFoundException("Numbering sequence");
        var a = row[0];
        return Format(a.Prefix, a.Number, a.Digits, a.RestartRule, a.Year);
    }

    public async Task<IReadOnlyList<NumberingView>> ListAsync(CancellationToken ct = default)
    {
        var rows = await (from n in db.Set<NumberingSequence>()
                          join s in db.Set<LocationNode>() on n.SiteId equals (Guid?)s.Id into ss
                          from s in ss.DefaultIfEmpty()
                          orderby n.AppliesTo, n.SiteId
                          select new { n, SiteName = s == null ? null : s.Name }).ToListAsync(ct);
        var year = (short)(await BusinessDate.TodayAsync(db, ct)).Year;
        return rows.Select(r => View(r.n, r.SiteName, year)).ToList();
    }

    public async Task<NumberingView> UpdateAsync(Guid id, UpdateNumbering req, CancellationToken ct = default)
    {
        var n = await db.Set<NumberingSequence>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Numbering sequence");
        if (req.RowVersion != n.RowVersion) throw new ConcurrencyException();
        var errors = new Dictionary<string, string[]>();
        var prefix = string.IsNullOrWhiteSpace(req.Prefix) ? null : req.Prefix.Trim();
        if (prefix is { Length: > 20 }) errors["prefix"] = ["Keep the prefix to 20 characters."];
        if (req.Digits is < 1 or > 18) errors["digits"] = ["Digits must be between 1 and 18."];
        if (!RestartRules.Contains(req.RestartRule)) errors["restartRule"] = ["Choose a restart rule."];
        if (req.NextNumber is { } next && next < n.NextNumber) errors["nextNumber"] = [$"The next number can only move forward (it is {n.NextNumber}); numbers are never reused."];
        // switching to a yearly restart puts the year in every number, so earlier numbers cannot repeat
        if (errors.Count > 0) throw new ValidationException(errors);
        var old = new { n.Prefix, n.Digits, n.RestartRule, n.NextNumber };
        n.Prefix = prefix;
        n.Digits = (short)req.Digits;
        n.RestartRule = req.RestartRule;
        if (req.NextNumber is { } nn) n.NextNumber = nn;
        if (old.Prefix == n.Prefix && old.Digits == n.Digits && old.RestartRule == n.RestartRule && old.NextNumber == n.NextNumber) return await ViewAsync(n, ct);
        await db.SaveChangesAsync(ct);
        var note = ConfigChangeLog.CleanNote(req.Note);
        var a = await audit.WriteAsync(new AuditEntry("numbering_sequence.updated", "numbering_sequence", n.Id, old, new { n.Prefix, n.Digits, n.RestartRule, n.NextNumber }, note), ct);
        var what = new List<string>();
        if (old.Prefix != n.Prefix) what.Add($"prefix '{old.Prefix}' to '{n.Prefix}'");
        if (old.Digits != n.Digits) what.Add($"digits {old.Digits} to {n.Digits}");
        if (old.RestartRule != n.RestartRule) what.Add($"restart {old.RestartRule} to {n.RestartRule}");
        if (old.NextNumber != n.NextNumber) what.Add($"next number {old.NextNumber} to {n.NextNumber}");
        await changes.RecordAsync(ConfigItemTypes.Numbering, n.Id, $"{n.Name}: {string.Join(", ", what)}", note, a, ct);
        return await ViewAsync(n, ct);
    }

    private async Task<NumberingView> ViewAsync(NumberingSequence n, CancellationToken ct)
    {
        var site = n.SiteId is { } s ? await db.Set<LocationNode>().Where(x => x.Id == s).Select(x => x.Name).SingleOrDefaultAsync(ct) : null;
        return View(n, site, (short)(await BusinessDate.TodayAsync(db, ct)).Year);
    }

    private static NumberingView View(NumberingSequence n, string? siteName, short year)
    {
        var next = n.RestartRule == "yearly" && n.LastResetYear != year ? 1 : n.NextNumber;
        return new NumberingView(n.Id, n.Name, n.AppliesTo, n.Prefix, n.NextNumber, n.Digits, n.RestartRule, n.ScopeKind, n.SiteId, siteName,
            Format(n.Prefix, next, n.Digits, n.RestartRule, year), n.RowVersion);
    }

    public static string Format(string? prefix, long number, int digits, string restartRule, short? year) =>
        (prefix ?? string.Empty) + (restartRule == "yearly" && year is { } y ? y.ToString(CultureInfo.InvariantCulture) + "-" : string.Empty)
        + number.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
}
