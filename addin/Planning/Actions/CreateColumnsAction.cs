using System.Text.Json;
using Autodesk.Revit.DB;
using Bimtech.RevitMcp.Commands;
using Bimtech.StructuralCore.Columns;

namespace Bimtech.RevitMcp.Planning.Actions;

// Writes the items of propose_columns_from_data: one column group between two levels.
//   { "baseLevelId": "..", "topLevelId": "..", "typeId": "..." | null, "templateFamilyId": "..." | null,
//     "sizeAMm": 300, "sizeBMm": 500, "mark": "C1" | null, "shape": "rect" | "round" | null, "diameterMm": 1300 | null,
//     "columns": [{ "x": .., "y": .., "angleDeg": 0, "lengthMm": 500, "widthMm": 300, "name": "C2" | null }] }   (mm)
// Without typeId the b×h type (a round one: D<d>, b = diameter) is reused or created in templateFamilyId. Columns
// already in the model at that spot (any family, overlapping heights) are skipped. The mark goes to the Mark parameter;
// a column's name goes to the project parameter BTC-TenCauKien (never Mark: Mark must be unique).
public sealed class CreateColumnsAction : IPlanAction
{
    public string Action => "create_columns";

    // Project parameter holding the member name (company rule, PL3).
    public const string MemberNameParam = "BTC-TenCauKien";

    private const int MaxIdsReturned = 500;

    public object Apply(Document document, JsonElement parameters)
    {
        var baseLevel = document.GetElement(ActionParams.Id(parameters, "baseLevelId")) as Level
            ?? throw new PlanActionException("The base level no longer exists.");
        var topLevel = document.GetElement(ActionParams.Id(parameters, "topLevelId")) as Level
            ?? throw new PlanActionException("The top level no longer exists.");
        if (!parameters.TryGetProperty("columns", out var columns) || columns.ValueKind != JsonValueKind.Array)
            throw new PlanActionException("The plan item has no 'columns'.");
        var mark = ActionParams.OptionalText(parameters, "mark");

        try
        {
            var (symbol, typeCreated) = ColumnType(document, parameters);
            var existing = new ColumnPlacer.DuplicateChecker(document, baseLevel, topLevel);
            var ids = new List<ElementId>();
            var skipped = 0;
            var named = 0;
            var nameNotWritten = 0;
            foreach (var column in columns.EnumerateArray())
            {
                var raw = new RawColumn
                {
                    Center = new XYZ(ActionParams.Feet(ActionParams.Number(column, "x")), ActionParams.Feet(ActionParams.Number(column, "y")), 0),
                    LengthFeet = ActionParams.Feet(ActionParams.Number(column, "lengthMm")),
                    WidthFeet = ActionParams.Feet(ActionParams.Number(column, "widthMm")),
                    AngleRadians = ActionParams.Number(column, "angleDeg") * Math.PI / 180,
                    Segments = [],
                };
                if (existing.Find(raw.Center) is not null)
                {
                    skipped++;
                    continue;
                }
                var id = ColumnPlacer.PlaceColumnInTransaction(document, raw, symbol, baseLevel, topLevel);
                if (mark is not null) document.GetElement(id)?.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.Set(mark);
                if (ActionParams.OptionalText(column, "name") is { } name)
                {
                    if (document.GetElement(id)?.LookupParameter(MemberNameParam) is { StorageType: StorageType.String, IsReadOnly: false } p
                        && p.Set(name))
                        named++;
                    else
                        nameNotWritten++;
                }
                ids.Add(id);
            }

            var warnings = new List<string>();
            if (nameNotWritten > 0)
                warnings.Add($"{nameNotWritten} column name(s) not written: the model has no text parameter {MemberNameParam} on "
                    + "Structural Columns (add it as a project parameter, then write the names again).");
            return new
            {
                created = ids.Count,
                skippedExisting = skipped,
                type = new { id = RevitJson.Id(symbol.Id), name = symbol.Name, family = symbol.FamilyName, created = typeCreated },
                mark,
                named,
                warnings,
                columnIds = ids.Take(MaxIdsReturned).Select(RevitJson.Id).ToList(),
            };
        }
        catch (InvalidOperationException exception)
        {
            throw new PlanActionException(exception.Message);
        }
    }

    private static (FamilySymbol Symbol, bool Created) ColumnType(Document document, JsonElement parameters)
    {
        if (ActionParams.OptionalText(parameters, "typeId") is not null)
            return document.GetElement(ActionParams.Id(parameters, "typeId")) is FamilySymbol symbol
                ? (symbol, false)
                : throw new PlanActionException("The column type no longer exists.");
        var family = document.GetElement(ActionParams.Id(parameters, "templateFamilyId")) as Family
            ?? throw new PlanActionException("The column family no longer exists.");
        if (ActionParams.OptionalText(parameters, "shape") == "round")
            return ColumnPlacer.ResolveOrCreateRoundColumnType(document,
                ActionParams.OptionalNumber(parameters, "diameterMm") ?? ActionParams.Number(parameters, "sizeAMm"), family);
        return ColumnPlacer.ResolveOrCreateColumnType(document,
            ActionParams.Number(parameters, "sizeAMm"), ActionParams.Number(parameters, "sizeBMm"), family);
    }
}
