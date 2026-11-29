namespace Bimtech.RevitMcp.Data;

// Clean pile and pile cap data produced outside Revit (schemas "pile/1.1" and "cap/1.0", read from the foundation plan
// through InnoCAD). Plain records, no Revit types. Coordinates are millimeters from the grid origin (e.g. A-1), the
// same origin as grid/1.0; levels are millimeters from +-0.000.

// One pile cap: outline, thickness, top and bottom levels, kind (the hatch pattern laid over it, "none" for plain caps)
// and the lean concrete outline drawn under it.
public sealed record DataCap(
    string? Name,
    string Block,
    string Kind,
    double Thickness,
    double Top,
    double Bottom,
    IReadOnlyList<(double X, double Y)> Points,
    IReadOnlyList<(double X, double Y)>? Lean,
    string GridRef);

// One pile: centre, diameter (null when the drawing gives none), drawing kind (e.g. KN1), the cap it stands in, and its
// head and toe levels (head = cap bottom + embedment, toe = head - length).
public sealed record DataPile(
    string Id,
    string? Kind,
    double? Diameter,
    double X,
    double Y,
    string GridRef,
    string? Cap,
    double? Top,
    double? Tip);

public sealed record PileDataSource(
    string Schema,
    string CapSchema,
    string? Source,
    string? Drawing,
    string? Src,
    string? SrcHash,
    string? Origin,
    string? GridFile);

public sealed record PileDataSet(
    PileDataSource Source,
    IReadOnlyList<DataCap> Caps,
    IReadOnlyList<DataPile> Piles,
    double LengthMm,
    double EmbedMm,
    double LeanMm,
    IReadOnlyList<string> Issues)
{
    public IReadOnlyList<DataPile> PilesOf(DataCap cap) =>
        cap.Name is null ? [] : Piles.Where(p => p.Cap == cap.Name).ToList();
}
