using System.Text.Json;
using Autodesk.Revit.DB;
using Bimtech.RevitMcp.Commands;
using Bimtech.RevitMcp.Commands.Common;
using Bimtech.StructuralCore.Beams;

namespace Bimtech.RevitMcp.Planning.Actions;

// Writes the items of propose_beams_from_data: one beam group on a level.
//   { "levelId": "..", "offsetMm": 0, "typeId": "..." | null, "templateFamilyId": "..." | null,
//     "sizeBMm": 220, "sizeHMm": 600, "mark": "D1" | null,
//     "beams": [{ "x0": .., "y0": .., "x1": .., "y1": .., "mark": "D2-X1" | null,
//                 "cx": .., "cy": .., "r": .. }] }   (mm, model coordinates; cx/cy/r only for a curved beam:
//                 the arc of that circle counter-clockwise from (x0,y0) to (x1,y1))
// The beam top is at the level's ProjectElevation + offsetMm: the internal Z NewFamilyInstance expects, whatever the
// level's Elevation Base. Without typeId the b×h type is reused or created in templateFamilyId. A beam that runs along
// beams already in the model (BeamOverlap) is skipped when they cover most of it, otherwise placed; both are listed in
// "overlaps". The mark goes to the Mark parameter; a beam's own mark (propose_beams_from_data) wins over the item's.
public sealed class CreateBeamsAction : IPlanAction
{
    public string Action => "create_beams";

    private const int MaxIdsReturned = 500;
    private const int MaxOverlapRows = 50;
    private static readonly string[] OverlapCols = ["mark", "x0", "y0", "x1", "y1", "coveredMm", "lengthMm", "result"];

    public object Apply(Document document, JsonElement parameters)
    {
        var level = document.GetElement(ActionParams.Id(parameters, "levelId")) as Level
            ?? throw new PlanActionException("The level no longer exists.");
        if (!parameters.TryGetProperty("beams", out var beams) || beams.ValueKind != JsonValueKind.Array)
            throw new PlanActionException("The plan item has no 'beams'.");
        var z = level.ProjectElevation + ActionParams.Feet(ActionParams.Number(parameters, "offsetMm"));
        var zMm = UnitConvert.Length(z);
        var mark = ActionParams.OptionalText(parameters, "mark");

        try
        {
            var (symbol, typeCreated) = BeamType(document, parameters);
            var existing = BeamPlacer.CollectExistingBeamLines(document).Select(ToSegment).ToList();
            var existingArcs = BeamPlacer.CollectExistingBeamArcs(document).Select(ToArcAxis).ToList();
            var ids = new List<ElementId>();
            var overlaps = new List<object[]>();
            var (skipped, overlapCount, arcs) = (0, 0, 0);
            foreach (var beam in beams.EnumerateArray())
            {
                var (x0, y0, x1, y1) = (ActionParams.Number(beam, "x0"), ActionParams.Number(beam, "y0"),
                    ActionParams.Number(beam, "x1"), ActionParams.Number(beam, "y1"));
                var beamMark = ActionParams.OptionalText(beam, "mark") ?? mark;
                var start = new XYZ(ActionParams.Feet(x0), ActionParams.Feet(y0), z);
                var end = new XYZ(ActionParams.Feet(x1), ActionParams.Feet(y1), z);

                // True when the beam is skipped; any overlap is listed either way.
                bool Overlaps(double coveredMm, double lengthMm)
                {
                    if (coveredMm <= BeamOverlap.PositionToleranceMm) return false;
                    var skip = BeamOverlap.ShouldSkip(coveredMm, lengthMm);
                    overlapCount++;
                    if (overlaps.Count < MaxOverlapRows)
                        overlaps.Add([beamMark, x0, y0, x1, y1, Math.Round(coveredMm, 1), Math.Round(lengthMm, 1), skip ? "skipped" : "placed"]);
                    return skip;
                }

                if (OptionalNumber(beam, "r") is > 0 and var r && OptionalNumber(beam, "cx") is { } cx && OptionalNumber(beam, "cy") is { } cy)
                {
                    var arc = BeamPlacer.ArcThrough(start, end, new XYZ(ActionParams.Feet(cx), ActionParams.Feet(cy), z), ActionParams.Feet(r));
                    var axis = ToArcAxis(BeamPlacer.ToBeamArc(arc));
                    if (Overlaps(BeamOverlap.CoveredLength(axis, existingArcs), axis.Length))
                    {
                        skipped++;
                        continue;
                    }
                    ids.Add(BeamPlacer.PlaceBeamInTransaction(document, arc, symbol, level, beamMark));
                    existingArcs.Add(axis);
                    arcs++;
                    continue;
                }
                var segment = new BeamOverlap.Segment(x0, y0, zMm, x1, y1, zMm);
                if (Overlaps(BeamOverlap.CoveredLength(segment, existing), segment.Length))
                {
                    skipped++;
                    continue;
                }
                ids.Add(BeamPlacer.PlaceBeamInTransaction(document, start, end, symbol, level, beamMark));
                existing.Add(segment);
            }

            return new
            {
                created = ids.Count,
                curved = arcs,
                skippedExisting = skipped,
                overlaps = new { cols = OverlapCols, rows = overlaps, total = overlapCount, skipRatio = BeamOverlap.SkipCoveredRatio },
                type = new { id = RevitJson.Id(symbol.Id), name = symbol.Name, family = symbol.FamilyName, created = typeCreated },
                mark,
                beamIds = ids.Take(MaxIdsReturned).Select(RevitJson.Id).ToList(),
            };
        }
        catch (InvalidOperationException exception)
        {
            throw new PlanActionException(exception.Message);
        }
    }

    private static BeamOverlap.Segment ToSegment(BeamPlacer.BeamLine line) =>
        new(UnitConvert.Length(line.Start.X), UnitConvert.Length(line.Start.Y), UnitConvert.Length(line.Start.Z),
            UnitConvert.Length(line.End.X), UnitConvert.Length(line.End.Y), UnitConvert.Length(line.End.Z));

    private static BeamOverlap.ArcAxis ToArcAxis(BeamPlacer.BeamArc arc) =>
        new(UnitConvert.Length(arc.Center.X), UnitConvert.Length(arc.Center.Y), UnitConvert.Length(arc.Center.Z),
            UnitConvert.Length(arc.Radius), arc.StartAngle, arc.Sweep);

    private static double? OptionalNumber(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && double.IsFinite(value.GetDouble())
            ? value.GetDouble()
            : null;

    private static (FamilySymbol Symbol, bool Created) BeamType(Document document, JsonElement parameters)
    {
        if (ActionParams.OptionalText(parameters, "typeId") is not null)
            return document.GetElement(ActionParams.Id(parameters, "typeId")) is FamilySymbol symbol
                ? (symbol, false)
                : throw new PlanActionException("The beam type no longer exists.");
        var family = document.GetElement(ActionParams.Id(parameters, "templateFamilyId")) as Family
            ?? throw new PlanActionException("The beam family no longer exists.");
        return BeamPlacer.ResolveOrCreateBeamType(document,
            ActionParams.Number(parameters, "sizeBMm"), ActionParams.Number(parameters, "sizeHMm"), family);
    }
}
