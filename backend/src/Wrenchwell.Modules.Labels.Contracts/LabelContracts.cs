namespace Wrenchwell.Modules.Labels.Contracts;

/// <summary>Label format kinds and code kinds (CHECK-constrained in app.label_format).</summary>
public static class LabelKinds
{
    public const string Sheet = "sheet";
    public const string LabelPrinter = "label_printer";
    public const string Qr = "qr";
    public const string Code128 = "code128";
}

/// <summary>Print outputs: print-ready HTML pages (decision D58: no PDF library) or ZPL text for a label printer.</summary>
public static class LabelOutputs
{
    public const string Html = "html";
    public const string Zpl = "zpl";
}

/// <summary>How a scanned or typed code matched an asset (AST-24 S3, AST-05 S3/S4).</summary>
public static class ScanMatches
{
    public const string ShortCode = "short_code";
    public const string Tag = "tag";
    public const string OldTag = "old_tag";
}

/// <summary>A label format (ref-ast-label-formats): sheet grid or label-printer size, code kind and fields printed.</summary>
public sealed record LabelFormatView(
    Guid Id, string Name, string Kind, decimal PageWidthMm, decimal PageHeightMm, int? GridColumns, int? GridRows, string CodeKind,
    IReadOnlyList<string> FieldsPrinted, decimal MarginTopMm, decimal MarginLeftMm, decimal GapXMm, decimal GapYMm, string QrErrorCorrection,
    int QuietZoneModules, decimal LabelWidthMm, decimal LabelHeightMm, bool Active);

/// <summary>Which assets to label: an explicit selection, or a location subtree (scr-ast-label-print; R4 location detail link).</summary>
public sealed record LabelSelection(IReadOnlyList<Guid>? AssetIds, Guid? LocationId, bool IncludeBelow = true);

/// <summary>One asset offered for labelling, with the tag on its last printed label (reprint recommended when it differs).</summary>
public sealed record LabelCandidate(Guid AssetId, string ShortCode, string Tag, string Name, string LocationPath, string Status, string? LastPrintedTag,
    DateTimeOffset? LastPrintedAt, bool ReprintRecommended);

public sealed record LabelCandidates(IReadOnlyList<LabelCandidate> Items, int Total, bool Truncated);

public sealed record PreviewRequest(LabelSelection Selection, Guid FormatId);

/// <summary>One rendered label: the encoded payload (never the tag) and the text lines printed under it.</summary>
public sealed record RenderedLabel(Guid AssetId, string ShortCode, string Tag, string Name, string LocationPath, string Payload, string CodeSvg, bool ReprintRecommended);

/// <summary>Branding for printed output (PLT-38): the licensee name always, the logo only when stored and readable.</summary>
public sealed record PrintBranding(string LicenseeName, string? LogoDataUri);

public sealed record LabelPreview(LabelFormatView Format, PrintBranding Branding, IReadOnlyList<RenderedLabel> Labels);

/// <summary>Print or reprint: one label print record and one audit event per asset (AST-24 S1). A reason is required for an asset printed before.</summary>
public sealed record PrintRequest(LabelSelection Selection, Guid FormatId, int Copies = 1, string? ReprintReason = null, string? Output = null,
    string? DeviceId = null, DateTimeOffset? ClientTime = null);

public sealed record PrintResult(IReadOnlyList<Guid> RecordIds, string Output, string ContentType, string FileName, string Content);

/// <summary>One row of the label print record list (asset detail Labels section, label print screen).</summary>
public sealed record LabelPrintRow(Guid Id, Guid AssetId, DateTimeOffset PrintedAt, string PrintedBy, string FormatName, string CodePrinted, string TagPrinted,
    int Copies, string? ReprintReason, bool ReprintRecommended);

/// <summary>The asset a scanned or typed code opens (AST-04 S5, AST-24 S3): within the signed-in organization only.</summary>
/// <summary>Run 9 R5 (PEN-37-AC1, PEN-31-AC8, T8): the landing also carries the asset's open holds and the instant they were read (asOf, the PEN-53 cache field).</summary>
/// <summary>Run 12 R1d (SAF-22-AC1, AC4; S28): the procedures linked to the asset with the revision in force (an empty list when none, or without documents.view).</summary>
/// <summary>Run 12 R4 (SAF-58-AC1): the reason and since of the open out-of-service episode (null when in service), the scan banner.</summary>
public sealed record ScanResult(Guid AssetId, string ShortCode, string Tag, string Name, string Status, string LocationPath, string MatchedBy, bool ReprintRecommended,
    IReadOnlyList<ScanHoldView>? Holds = null, DateTimeOffset? AsOf = null, IReadOnlyList<ScanProcedureView>? Procedures = null,
    string? OutOfServiceReason = null, DateTimeOffset? OutOfServiceSince = null) // Run 12 R4 (SAF-58-AC1): the open out-of-service episode
{
    /// <summary>Run 15 R5 (FDA-05, spec Pack D R5 4.2): the asset's live pack flags in words (code and label), read-only; empty when none.</summary>
    public IReadOnlyList<ScanPackFlagView> PackFlags { get; init; } = [];

    /// <summary>
    /// Run 15 R7 (FDA-31, spec Pack D R7 4.1): the calibration status of a measuring instrument (current, due_soon, overdue, never) where a pack
    /// carrying a calibration profile is on at its site; null for any other asset or with no such pack on.
    /// </summary>
    public string? CalibrationStatus { get; init; }

    /// <summary>Run 15 R7 (FDA-31): true while the asset's clean-and-release checklist is open (R6 read); null where no pack shipping one is on.</summary>
    public bool? ReleasePending { get; init; }
}

/// <summary>Run 15 R5 (FDA-05): a live pack flag of the scanned asset (its code and the flag's label).</summary>
public sealed record ScanPackFlagView(string Code, string Label);

/// <summary>Run 12 R1d: a procedure of the scanned asset: identifier, title, the revision in force and its effective date (null while none is approved).</summary>
public sealed record ScanProcedureView(Guid DocumentId, string Identifier, string Title, int? RevisionNo, DateOnly? EffectiveDate, bool NewerRevisionApproved);

/// <summary>Run 9 R5: an open hold of the scanned asset.</summary>
/// <remarks>Run 13 R2 (FLT-30 AC4): additive: the who-to-call text of the hold's pack setting in force at its site (null when the hold names none).</remarks>
public sealed record ScanHoldView(Guid Id, string State, string ReasonLabel, string? ReasonNote, DateTimeOffset StartedAt, string? ContactText = null);

/// <summary>
/// Server-side code rendering (AST-24, PLT-53 badge print): SVG only, no third-party script or service. Implemented in
/// the labels module; the identity module uses it to print a badge QR.
/// </summary>
public interface ICodeRenderer
{
    /// <summary>A QR code of the payload as an SVG document (error correction L, M, Q or H; quiet zone in modules).</summary>
    string QrSvg(string payload, string errorCorrection = "M", int quietZoneModules = 4);

    /// <summary>A Code 128 (subset B) barcode of the payload as an SVG document.</summary>
    string Code128Svg(string payload, double heightModules = 40);
}
