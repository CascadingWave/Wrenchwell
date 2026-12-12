using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Run 12 RF D (fixitems_r3 item 1, RS scope): which pack-record rows a report reached through another source verb may show. A row whose subject
/// is a pack record (the review-task clock of a procedure inspection in cmp_clock_breaches and ds_clock_breaches) is shown only to a caller with
/// pack_records.view at the record's site AND whose record types are not hidden from them (PEN-32, IRecordVisibility); the counts follow the
/// same filter because it sits in the query's WHERE. The constant SQL fragment (written out in each query, over the LEFT JOINed pack_record pr)
/// reads three parameters: (pr.id IS NULL OR ((@pr_all OR pr.site_id = ANY(@pr_sites)) AND NOT EXISTS (record type of pr in @pr_hidden))). The system
/// actor sees every row (as ReportAccess.ScopeAsync); a scheduled delivery evaluates its recipient (ReportAccess.ActorId).
/// </summary>
internal static class PackRecordRowScope
{
    public const string All = "pr_all";
    public const string Sites = "pr_sites";
    public const string Hidden = "pr_hidden";

    private static readonly ReportSource PackRecordsView = new(Areas.PackRecords, Actions.View);

    /// <summary>A scope that shows no pack-record row (the defaults of a dataset that does not read the fragment).</summary>
    public static (bool All, Guid[] Sites, string[] Hidden) None => (false, [], []);

    public static async Task<(bool All, Guid[] Sites, string[] Hidden)> OfAsync(ReportAccess gate, IRecordVisibility visibility, CancellationToken ct)
    {
        if (gate.IsSystem) return (true, [], []);
        DatasetScope scope;
        try
        {
            scope = await gate.ScopeAsync(PackRecordsView, null, ct);
        }
        catch (DomainException)
        {
            return None; // no pack_records.view at any site: no pack-record row
        }

        var hidden = await visibility.HiddenTypesForAsync(gate.ActorId, ct);
        return (scope.Sites is null, scope.Sites?.ToArray() ?? [], [.. hidden]);
    }

    public static IReadOnlyDictionary<string, object?> Values((bool All, Guid[] Sites, string[] Hidden) s) =>
        new Dictionary<string, object?>(StringComparer.Ordinal) { [All] = s.All, [Sites] = s.Sites, [Hidden] = s.Hidden };

    public static NpgsqlParameter[] Parameters((bool All, Guid[] Sites, string[] Hidden) s) =>
    [
        new NpgsqlParameter(All, NpgsqlDbType.Boolean) { Value = s.All },
        new NpgsqlParameter(Sites, NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = s.Sites },
        new NpgsqlParameter(Hidden, NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = s.Hidden },
    ];
}
