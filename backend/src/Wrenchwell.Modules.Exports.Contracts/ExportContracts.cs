namespace Wrenchwell.Modules.Exports.Contracts;

/// <summary>An export request; Run 9 R7 (PEN-48): <paramref name="Cover"/> is the record packet's cover choice (null: a cover when a list applies).</summary>
public sealed record ExportRequest(string Kind, string? EntityType, Guid? EntityId, DateOnly? From, DateOnly? To, IReadOnlyList<string> Formats, string? DeliveredTo, bool? Cover = null,
    bool? IncludeTamperCheck = null, // Run 13 R4 (FLT-50-AC3): the vehicle packet quotes the latest administrator-run chain check
    System.Text.Json.JsonElement? Filter = null); // Run 15 R3 (REC-36): the inspection_set filter {recordTypeCodes[], from, to, signerUserId?, meaning?, status?, siteId?}

/// <summary>Run 13 R5 FX13-4 F1112 (SA-65): GET /exports: at most the list cap of rows, saying when more exist (truncatedAt = the cap).</summary>
public sealed record ExportList(IReadOnlyList<ExportView> Items, bool Truncated, int? TruncatedAt);

public sealed record ExportView(
    Guid Id, string Reference, string Kind, string ScopeSummary, string RequestedByName, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt, string SchemaVersion,
    long? RowCount, int? FileCount, IReadOnlyList<string> Formats, string ChainResult, string? RetentionSummary, string? DeliveredTo, Guid? OutputFileId, string JobStatus, Guid? JobId = null);

public sealed record HashCheck(bool Passed, IReadOnlyList<string> Mismatches, int FilesChecked);

/// <summary>The kinds the export screen offers (the diagnostic bundle is produced elsewhere, PLT-05).</summary>
public static class ExportKinds
{
    public const string SingleRecord = "single_record";
    public const string AuditPacket = "audit_packet";
    public const string TenantFull = "tenant_full";
}

/// <summary>Run 9 R7 (PEN-49, D24): the protected download event and its problem codes.</summary>
public static class ExportR7Events
{
    public const string ProtectionApplied = "export.protection.applied";
}

public static class ExportProtectionCodes
{
    public const string KeyInvalid = "protection_key_invalid";
    public const string PassphraseTooShort = "passphrase_too_short";
    public const string KeyAmbiguous = "protection_key_ambiguous";
    public const string NotProtectable = "export_not_protectable";
    public const string NotReady = "export_not_ready";
}

/// <summary>POST /exports/{id}/protected-file: exactly one of a base64 32-byte key or a passphrase of at least 16 characters.</summary>
public sealed record ProtectExportRequest(string? KeyB64, string? Passphrase) { public override string ToString() => "ProtectExportRequest { [redacted] }"; /* Run 16 R3 (FX16-7): a credential member is never printed */ }
