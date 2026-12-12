using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13b R4 (HCF-38, spec 1.1 item 2 and 4.3): the generic close_preconditions layout key, evaluated before a pack record moves to its closing
/// status (beside the sign preconditions). Kinds (data, enumerated; unknown refused at load):
/// linked_order_closed_with_closeout {link: work_order}: every work order linked to the record is closed AND has a recorded closeout (status
/// closed alone is not enough; a record with no linked order fails); note_present {field, min, max}: the field's effective value has min to max
/// characters. Pack-neutral: the kinds and their fields are the layout's data. Closing the work order itself is never blocked from here (D4a).
/// </summary>
public static class ClosePreconditions
{
    public const string FailedCode = "close_precondition_failed";
    public const string RefusedEvent = "records.packrecord.close_refused";
    public const string LinkedOrderClosed = "linked_order_closed_with_closeout";
    public const string NotePresent = "note_present";
    public static readonly string[] Kinds = [LinkedOrderClosed, NotePresent];

    public sealed record Failure(string Kind, string? Field, string Text);

    /// <summary>The first failed item, or null when every precondition holds.</summary>
    public static async Task<Failure?> FailedAsync(AppDbContext db, PackRecord row, JsonArray preconditions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(preconditions);
        Dictionary<string, string?>? fields = null;
        foreach (var p in preconditions.OfType<JsonObject>())
        {
            switch ((string?)p["kind"])
            {
                case LinkedOrderClosed:
                {
                    var kind = (string?)p["link"] ?? "work_order";
                    var orders = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == row.Id && l.LinkKind == kind && l.EndedAt == null)
                        .Select(l => l.TargetId).ToListAsync(ct);
                    var ok = orders.Count > 0;
                    foreach (var o in orders)
                    {
                        var closed = await db.Set<WorkOrder>().AsNoTracking().AnyAsync(w => w.Id == o && w.Status == "closed", ct);
                        var closeout = await db.Set<WorkOrderCloseout>().AsNoTracking().AnyAsync(c => c.WorkOrderId == o, ct);
                        ok &= closed && closeout;
                    }

                    if (!ok) return new Failure(LinkedOrderClosed, null, "Close the linked work order with its closeout before closing this record.");
                    break;
                }

                case NotePresent:
                {
                    var field = (string?)p["field"] ?? "closing_note";
                    var min = (int?)p["min"] ?? 1;
                    var max = (int?)p["max"] ?? 2000;
                    fields ??= await PackRecordVehicles.EffectiveFieldsAsync(db, row.Id, row.Fields, ct);
                    var text = fields.GetValueOrDefault(field)?.Trim();
                    if (text is null || text.Length < min || text.Length > max)
                        return new Failure(NotePresent, field, $"Write the {field.Replace('_', ' ')} in {min} to {max} characters before closing.");
                    break;
                }
            }
        }

        return null;
    }
}
