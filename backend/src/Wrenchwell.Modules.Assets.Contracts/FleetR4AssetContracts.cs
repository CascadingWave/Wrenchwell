namespace Wrenchwell.Modules.Assets.Contracts;

// Run 13 R4 (FLT-48; Functional Spec Fleet R4 sections 3, 4, 7; Addendum FL21; build contract r4_contract.md item 7; F1224). The class key
// return_blocking_record_types names the pack record types whose open record blocks a return to service (no override); no pack or record type
// code is named here.

/// <summary>The R4 assets audit events (three segments; backticked rows of docs/audit/event-catalog.md).</summary>
public static class AssetsFleetR4Events
{
    /// <summary>An official order record set the vehicle out of service (payload episode_reused when an open episode was kept).</summary>
    public const string SetByOrder = "assets.outofservice.set_by_order";

    /// <summary>A return to service refused because an order record of a return_blocking_record_types type is open (names the open repairs).</summary>
    public const string ReturnRefusedOrder = "assets.outofservice.return_refused_order";
}

/// <summary>The R4 assets refusal codes and the disposal guard.</summary>
public static class AssetsFleetR4Codes
{
    /// <summary>409: the return is refused while an order record of a blocking type is open (no override).</summary>
    public const string OfficialOrderOpen = "official_order_open";

    /// <summary>The class pack_config disposal guard of an open order record (blocker kind out_of_service_order, M212).</summary>
    public const string GuardOpenOfficialOrder = "open_official_order";

    /// <summary>The asset_disposal_decision blocker kind of an open order record (M212 CHECK).</summary>
    public const string BlockerOutOfServiceOrder = "out_of_service_order";
}

/// <summary>An open order record that blocks a return (its title and the descriptions of its open repairs).</summary>
public sealed record OpenOrderRecord(Guid RecordId, string Title, IReadOnlyList<string> OpenRepairs);

/// <summary>Run 13 R4 (FLT-48): the open records of the given pack record types on an asset (owned by the records module).</summary>
public interface IOpenOrderRecords
{
    Task<IReadOnlyList<OpenOrderRecord>> OpenAsync(Guid assetId, IReadOnlyList<string> recordTypeCodes, CancellationToken ct = default);
}

/// <summary>The episode an order record set: started (a new status event) or reused (the vehicle was already out of service).</summary>
public sealed record OfficialOrderResult(bool Started, Guid? EventId, bool EpisodeReused);

/// <summary>Run 13 R4 (FLT-48): sets the asset out of service for an official order record (source official_order), in the caller's transaction.</summary>
public interface IOfficialOrderOutOfService
{
    Task<OfficialOrderResult> SetAsync(Guid assetId, Guid orderRecordId, string reasonText, string? reasonValueCode, CancellationToken ct = default);
}

/// <summary>PATCH /assets/{id}/disposal (FLT-51-AC6): the corrected disposal date of a disposed vehicle, with a reason and the row version read.</summary>
public sealed record CorrectDisposalDate(DateOnly? DisposalDate, string? Reason, int? RowVersion);
