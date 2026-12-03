using System.Globalization;
using Autodesk.Revit.DB;
using Bimtech.RevitMcp.Commands.Common;
using Bimtech.RevitMcp.Protocol;
using Bimtech.StructuralCore.Cad;
using Bimtech.StructuralCore;
using Bimtech.StructuralCore.Beams;
using Bimtech.StructuralCore.Columns;
using Bimtech.StructuralCore.Piles;

namespace Bimtech.RevitMcp.Commands.Structural;

// Shared lookups and JSON shapes for the structure commands.
internal static class StructuralJson
{
    public static object Ref(Element element) => new { id = RevitJson.Id(element.Id), name = ElementQuery.SafeName(element) };

    public static object ColumnType(FamilySymbol symbol) => new
    {
        id = RevitJson.Id(symbol.Id),
        name = symbol.Name,
        family = symbol.FamilyName,
        familyId = RevitJson.Id(symbol.Family.Id),
        bMm = Round(ColumnTypeMatcher.ReadLengthMm(symbol, ColumnTypeMatcher.ColumnBParam)),
        hMm = Round(ColumnTypeMatcher.ReadLengthMm(symbol, ColumnTypeMatcher.ColumnHParam)),
    };

    public const string UndoHint = "Call undo_batch with this batchId, or press Ctrl+Z once in Revit.";

    // A "types" value asking for a new company type for that group instead of an existing one.
    public const string NewType = "new";

    // The "types" map of propose_walls_from_data/propose_columns_from_data: each value is a type ID or "new".
    public static IReadOnlyDictionary<string, string> ReadTypeMap(CommandParams p, int maxCount)
    {
        var map = p.GetStringMap("types", maxCount, maxLength: 32);
        foreach (var (key, value) in map)
            if (value != NewType && !long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                throw RpcException.InvalidParams($"types.{key}", "expected a type ID such as \"12345\", or \"new\" for a new type.");
        return map;
    }

    // A type ID from a "types" map entry, checked to belong to the expected category.
    public static FamilySymbol RequireType(Document document, string idText, string param, BuiltInCategory category, string scanTool)
    {
        if (!long.TryParse(idText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id))
            throw RpcException.InvalidParams(param, "expected a type ID such as \"12345\".");
        if (document.GetElement(new ElementId(id)) is FamilySymbol symbol && symbol.Category?.BuiltInCategory == category)
            return symbol;
        throw RpcException.InvalidParams(param, $"is not a type of the right category. Use exactType/nearestType IDs from {scanTool}.");
    }

    public static Family RequireFamily(Document document, ElementId id, BuiltInCategory category) =>
        document.GetElement(id) is Family family && family.FamilyCategory?.BuiltInCategory == category
            ? family
            : throw RpcException.InvalidParams("templateFamilyId",
                "is not a family of the right category. Use the familyId of a type from the scan, or load_default_family.");

    public static object BeamType(FamilySymbol symbol) => new
    {
        id = RevitJson.Id(symbol.Id),
        name = symbol.Name,
        family = symbol.FamilyName,
        familyId = RevitJson.Id(symbol.Family.Id),
        bMm = Round(SymbolParameters.ReadLengthMm(symbol, BeamTypeMatcher.BeamBParam)),
        hMm = Round(SymbolParameters.ReadLengthMm(symbol, BeamTypeMatcher.BeamHParam)),
    };

    public static object PileType(FamilySymbol symbol) => new
    {
        id = RevitJson.Id(symbol.Id),
        name = symbol.Name,
        family = symbol.FamilyName,
        familyId = RevitJson.Id(symbol.Family.Id),
        diameterMm = Round(PileTypeMatcher.DiameterMm(symbol)),
    };

    public static object WallTypeRef(WallType type) => new
    {
        id = RevitJson.Id(type.Id),
        name = type.Name,
        thicknessMm = Round(UnitUtils.ConvertFromInternalUnits(type.Width, UnitTypeId.Millimeters)),
    };

    public static object SlabType(FloorType type) => new
    {
        id = RevitJson.Id(type.Id),
        name = type.Name,
        thicknessMm = Round(PileFoundationPlacer.CapThicknessFeet(type) is double feet
            ? UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters) : null),
    };

    // Keys of a "types"/"include"/"exclude" parameter that match no group of the scan.
    public static void RequireKnownKeys(IEnumerable<string> keys, IReadOnlyCollection<string> validKeys, string param)
    {
        var unknown = keys.Except(validKeys).ToList();
        if (unknown.Count > 0)
            throw RpcException.InvalidParams(param,
                $"unknown group key(s) {string.Join(", ", unknown)}. Valid keys: {string.Join(", ", validKeys)}.");
    }

    public static Level RequireLevel(Document document, ElementId id, string param) =>
        document.GetElement(id) as Level
        ?? throw RpcException.InvalidParams(param, "is not a level. Use get_levels to find level IDs.");

    private static double? Round(double? value) => value is null ? null : Math.Round(value.Value, 1);
}
