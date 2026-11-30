namespace Bimtech.RevitMcp.Data;

// Clean column data produced outside Revit (schema "column/1.0"). Plain records, no Revit types.
// Coordinates are millimeters from the grid origin (e.g. A-1), the same origin as grid/1.0.

// One column. B = short side, H = long side; RotationDeg = direction of the long side vs. the X axis (0 or 90).
// Kind: "visible" (rises from this storey), "hidden" (storey below, not built here), "planted" (starts on a beam), null.
// Shape (column/1.1): "rect" (default) or "round"; a round column has B = H = its diameter and RotationDeg 0.
// Name (column/1.1): the member name on the drawing (C2, 4w5), written to BTC-TenCauKien, never to Mark.
public sealed record DataColumn(
    string Type,
    string? Kind,
    double X,
    double Y,
    double B,
    double H,
    double RotationDeg,
    string GridRef,
    string? Handle,
    string? Insert,
    string Shape = DataColumn.Rect,
    string? Name = null)
{
    public const string Rect = "rect";
    public const string Round = "round";

    public bool IsRound => Shape == Round;

    // Diameter of a round column, null for a rectangular one.
    public double? DiameterMm => IsRound ? B : null;

    // Size along the X axis and along the Y axis of the model.
    public double SizeXmm => RotationDeg == 90 ? B : H;
    public double SizeYmm => RotationDeg == 90 ? H : B;
}

public sealed record ColumnDataSource(
    string Schema,
    string? Tool,
    string? Src,
    string? SrcHash,
    string? FixFile,
    string? Origin,
    string? GridFile,
    string? GridHash,
    string? LevelBase,
    string? LevelTop);

// Results of the checks done outside Revit.
public sealed record ColumnDataChecks(bool Rectangles, bool NoDuplicates, int DynSizeOk, int Overlaps);

// What the reader evened out within its tolerances: rotations taken as 0 / 90 and sizes taken as the design size,
// with the largest change and the column (grid_ref) where it happened.
public sealed record ColumnDataAdjust(
    int AnglesSnapped, double MaxAngleDevDeg, string? WorstAngleAt, int SizesSnapped, double MaxSizeDevMm, string? WorstSizeAt)
{
    public static readonly ColumnDataAdjust None = new(0, 0, null, 0, 0, null);
    public bool Any => AnglesSnapped > 0 || SizesSnapped > 0;
}

public sealed record ColumnDataSet(
    ColumnDataSource Source,
    IReadOnlyList<DataColumn> Columns,
    ColumnDataChecks Checks,
    IReadOnlyList<string> EmptyCrossings,
    int WallLike,
    IReadOnlyList<string> Issues,
    IReadOnlyList<string> Decisions,
    ColumnDataAdjust? Adjust = null)
{
    public ColumnDataAdjust Adjustments => Adjust ?? ColumnDataAdjust.None;

    // Data checked well enough to start approved: rectangles, no duplicates, every design size equals the drawing.
    public bool IsChecked => Checks.Rectangles && Checks.NoDuplicates && Checks.Overlaps == 0 && Checks.DynSizeOk == Columns.Count;
}
