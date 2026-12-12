using System.ComponentModel.DataAnnotations.Schema;

namespace Wrenchwell.Data.Entities;

/// <summary>
/// Columns M021 adds to app.label_format (round R5, AST-24): where the labels sit on a sheet and the QR settings.
/// Hand-written because the generated entity follows the Gate 1 PDM; the column names are mapped by attribute.
/// </summary>
public partial class LabelFormat
{
    [Column("margin_top_mm", TypeName = "numeric(7,2)")]
    public decimal? MarginTopMm { get; set; }

    [Column("margin_left_mm", TypeName = "numeric(7,2)")]
    public decimal? MarginLeftMm { get; set; }

    [Column("gap_x_mm", TypeName = "numeric(7,2)")]
    public decimal? GapXMm { get; set; }

    [Column("gap_y_mm", TypeName = "numeric(7,2)")]
    public decimal? GapYMm { get; set; }

    [Column("qr_error_correction", TypeName = "text")]
    public string QrErrorCorrection { get; set; } = "M";

    [Column("quiet_zone_modules", TypeName = "smallint")]
    public short QuietZoneModules { get; set; } = 4;
}
