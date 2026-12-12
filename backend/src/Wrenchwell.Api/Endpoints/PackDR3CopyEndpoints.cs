using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 15 R3 (Pack D copies; spec Pack D R3 4.5, REC-37): the verify-copy action of a stored packet. The inspection_set request itself rides
/// POST /exports {kind record_packet, entityType inspection_set, filter} (RecordsEndpoints); the audit filter is GET /audit/events?relatedToRecordId=.
/// Another organization's packet id is the unknown-id 404 (RLS) with no audit row.
/// </summary>
public static class PackDR3CopyEndpoints
{
    public static void MapPackDR3Copy(this RouteGroupBuilder api)
    {
        // REC-37 (E8): re-hash the stored packet file and every manifest entry; {passed, filesChecked, mismatches[]}; 410 packet_expired; one
        // reporting.packet.hashes_verified per run
        api.MapPost("/packets/{id:guid}/verify", async (Guid id, RecordPacketService packets, CancellationToken ct) => Results.Ok(await packets.VerifyAsync(id, ct)))
            .Requires(Areas.Records, Actions.Export);
    }
}
