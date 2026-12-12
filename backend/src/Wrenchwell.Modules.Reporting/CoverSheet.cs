using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Run 9 R7 (PEN-48, AM-23; D1, D23, SAF-48a; contract R7Support T3): the cover sheet of a record packet (RPT-17 record_packet only). The
/// organization's open required items of the packet's record type that apply at the record's site (<see cref="IRequiredItemSource"/>, owned by
/// the pack content module; Reporting itself reads no pack state, RPT-06) are evaluated at the as-of
/// instant (the site-local date): present (found, and valid through on or after that date, or no date needed), expired (found, valid through
/// before it), missing (not found, or found without the date the item needs). The cover lists facts with a fixed footer; its strings carry no
/// claim that a requirement is met (structural scan). Items of a kind without a finder are missing (conservative).
/// </summary>
public sealed class CoverSheetBuilder(AppDbContext db, IEnumerable<IPacketItemFinder> finders, IRequiredItemSource source)
{
    public const string Footer = "This cover lists items found, not found and past their date in the records at the time shown. It is a list of facts. It is not a statement that any requirement is met.";
    public const string Present = "present";
    public const string Missing = "missing";
    public const string Expired = "expired";

    /// <summary>Run 13b R4 (HCF-40, RC10): the fourth status: found, but the next due date its source_ref's due_through_field names is before the as-of date (no later record).</summary>
    public const string Overdue = "overdue";
    public const string Title = "Cover sheet";

    /// <summary>U1: present, expired or missing at the site-local as-of date.</summary>
    public static string Status(bool found, bool needsValidThrough, DateOnly? validThrough, DateOnly asOfLocalDate)
    {
        if (!found) return Missing;
        if (!needsValidThrough) return Present;
        if (validThrough is not { } through) return Missing;
        return through >= asOfLocalDate ? Present : Expired;
    }

    /// <summary>
    /// Run 13b R4 (HCF-40): <see cref="Status(bool, bool, DateOnly?, DateOnly)"/>, then overdue when the newest record's next due date
    /// (<paramref name="dueThrough"/>) is before the as-of date. Missing and expired win over overdue.
    /// </summary>
    public static string Status(bool found, bool needsValidThrough, DateOnly? validThrough, DateOnly? dueThrough, DateOnly asOfLocalDate)
    {
        var status = Status(found, needsValidThrough, validThrough, asOfLocalDate);
        return status == Present && dueThrough is { } due && due < asOfLocalDate ? Overdue : status;
    }

    /// <summary>The cover object (cover.json and manifest.json "cover"), or null when no list applies or no listed pack is in force at the site.</summary>
    /// <remarks>Run 9 Gate 4 V3: the finders read with the visibility of <paramref name="requesterId"/> (the packet's requester), not the job's system actor.</remarks>
    public async Task<JsonObject?> BuildAsync(string recordType, Guid recordId, Guid? siteId, DateTimeOffset asOf, Guid requesterId, CancellationToken ct = default)
    {
        if (siteId is not { } site) return null;
        var items = await source.InForceAsync(recordType, site, ct);
        if (items.Count == 0) return null;

        var zone = await db.Database.SqlQuery<string>($"SELECT s.time_zone AS \"Value\" FROM app.site s WHERE s.id = {site}").SingleAsync(ct);
        var localDate = await R5Reads.LocalDateAsync(db, site, asOf, ct);
        var rows = new JsonArray();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal) { [Present] = 0, [Missing] = 0, [Expired] = 0, [Overdue] = 0 };
        foreach (var item in items)
        {
            var finder = finders.FirstOrDefault(f => f.ItemKind == item.ItemKind);
            var found = finder is null ? null : await finder.FindAsync(new PacketItemQuery(recordType, recordId, item.ItemCode, item.SourceRef, requesterId), ct);
            var status = Status(found is not null, item.NeedsValidThrough, found?.ValidThrough, found?.DueThrough, localDate);
            counts[status]++;
            rows.Add(new JsonObject
            {
                ["item_code"] = item.ItemCode, ["label"] = item.Label, ["item_kind"] = item.ItemKind, ["status"] = status, ["found_on"] = Day(found?.FoundOn),
                ["valid_through"] = Day(found?.ValidThrough), ["due_through"] = Day(found?.DueThrough), ["source_record_ref"] = found?.SourceRecordRef, ["pack_code"] = item.PackCode,
            });
        }

        return new JsonObject
        {
            ["as_of_utc"] = asOf.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["as_of_local_date"] = Day(localDate),
            ["time_zone"] = zone,
            ["pack_codes"] = new JsonArray([.. items.Select(i => i.PackCode).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(c => (JsonNode)JsonValue.Create(c)!)]),
            ["counts"] = new JsonObject { [Present] = counts[Present], [Missing] = counts[Missing], [Expired] = counts[Expired], [Overdue] = counts[Overdue] },
            ["items"] = rows,
            ["footer"] = Footer,
        };
    }

    /// <summary>The first section of index.html: the cover table, the counts and the footer.</summary>
    public static void AppendHtml(StringBuilder sb, JsonObject cover)
    {
        ArgumentNullException.ThrowIfNull(sb);
        ArgumentNullException.ThrowIfNull(cover);
        static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
        static string T(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : string.Empty;
        sb.Append("<h2>").Append(Title).Append("</h2>");
        sb.Append("<p class=\"ww-cover-asof\">As of ").Append(E(T(cover["as_of_local_date"]))).Append(" (").Append(E(T(cover["time_zone"]))).Append("), ")
          .Append(E(T(cover["as_of_utc"]))).Append(".</p>");
        sb.Append("<table><thead><tr><th>Item</th><th>Status</th><th>Found on</th><th>Valid through</th><th>Due by</th></tr></thead><tbody>");
        foreach (var item in (cover["items"] as JsonArray ?? []).OfType<JsonObject>())
        {
            sb.Append("<tr><td>").Append(E(T(item["label"]))).Append("</td><td>").Append(E(T(item["status"]))).Append("</td><td>").Append(E(T(item["found_on"])))
              .Append("</td><td>").Append(E(T(item["valid_through"]))).Append("</td><td>").Append(E(T(item["due_through"]))).Append("</td></tr>");
        }

        sb.Append("</tbody></table>");
        var counts = cover["counts"] as JsonObject;
        sb.Append("<p>").Append(Present).Append(": ").Append(counts?[Present]?.ToJsonString()).Append(", ").Append(Missing).Append(": ").Append(counts?[Missing]?.ToJsonString())
          .Append(", ").Append(Expired).Append(": ").Append(counts?[Expired]?.ToJsonString()).Append(", ").Append(Overdue).Append(": ").Append(counts?[Overdue]?.ToJsonString() ?? "0").Append(".</p>");
        sb.Append("<p class=\"ww-cover-footer\">").Append(E(Footer)).Append("</p>");
    }

    private static string? Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>
/// Run 9 R7 (PEN-48 design, T3): GET /packet-required-items?record_type= (reports.view): the organization's open list (read only), ordered as
/// the cover shows it. An external account reads none.
/// </summary>
public sealed class PacketRequiredItemService(AppDbContext db, IActorContext actor)
{
    public async Task<IReadOnlyList<PacketRequiredItemView>> ListAsync(string? recordType, CancellationToken ct = default)
    {
        if (actor.ActorKind == ActorKind.User && await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct)) return [];
        var q = from i in db.Set<PacketRequiredItem>().AsNoTracking()
                join p in db.Set<Pack>().AsNoTracking() on i.PackId equals p.Id
                where i.EffectiveTo == null
                select new { i, p.Code };
        if (!string.IsNullOrWhiteSpace(recordType)) q = q.Where(x => x.i.RecordType == recordType.Trim());
        var rows = await q.OrderBy(x => x.i.RecordType).ThenBy(x => x.i.SortOrder).ThenBy(x => x.i.ItemCode).Take(1000).ToListAsync(ct);
        return [.. rows.Select(x => new PacketRequiredItemView(x.i.ItemCode, x.i.Label, x.i.ItemKind, x.i.NeedsValidThrough, x.Code, x.i.RecordType, x.i.SortOrder))];
    }
}
