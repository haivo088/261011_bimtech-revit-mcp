using System.Text.Json;

namespace Bimtech.RevitMcp.Data;

// Reads and validates a pile/1.x file together with the cap/1.x file its levels came from. Refuses another schema
// major version, a unit other than mm, missing columns, a missing pile length or embedment, a non-positive cap
// thickness and outlines with fewer than 3 points, instead of guessing. Files from different snapshots or grids are
// accepted with an issue for the reviewer.
public static class PileDataReader
{
    public const string PilePrefix = "pile/1.";
    public const string CapPrefix = "cap/1.";

    public static PileDataSet Parse(string pileJson, string capJson)
    {
        using var pileDoc = Open(pileJson, "pile file");
        using var capDoc = Open(capJson, "cap file");
        var (pileMeta, pileSchema) = ReadMeta(pileDoc.RootElement, PilePrefix, "pile file");
        var (capMeta, capSchema) = ReadMeta(capDoc.RootElement, CapPrefix, "cap file");
        if (pileSchema == "pile/1.0")
            throw new DataFileException("the pile file is pile/1.0 (no pile levels): run extract_cap, then extract_pile again.");

        var length = Json.OptionalNumber(pileMeta, "length_mm")
            ?? throw new DataFileException("pile file meta.length_mm is missing (no pile length in _fix.json?).");
        var embed = Json.OptionalNumber(pileMeta, "embed_mm")
            ?? throw new DataFileException("pile file meta.embed_mm is missing (no embedment in _fix.json?).");
        if (length <= embed)
            throw new DataFileException("pile file meta.length_mm must be longer than meta.embed_mm.");

        var issues = Json.StringList(pileDoc.RootElement, "issues").Concat(Json.StringList(capDoc.RootElement, "issues")).ToList();
        if (Json.OptionalString(pileMeta, "src_hash") != Json.OptionalString(capMeta, "src_hash"))
            issues.Add("The pile and cap files come from different snapshots (meta.src_hash): run extract_cap and extract_pile again.");
        if (Json.OptionalString(pileMeta, "grid_hash") != Json.OptionalString(capMeta, "grid_hash"))
            issues.Add("The pile and cap files use different grid files (meta.grid_hash).");

        var source = new PileDataSource(
            pileSchema, capSchema,
            Json.OptionalString(pileMeta, "source"),
            Json.OptionalString(pileMeta, "drawing"),
            Json.OptionalString(pileMeta, "src"),
            Json.OptionalString(pileMeta, "src_hash"),
            Json.OptionalString(pileMeta, "origin"),
            Json.OptionalString(pileMeta, "grid_file"));
        var caps = ReadCaps(Json.RequireObject(capDoc.RootElement, "caps"));
        var piles = ReadPiles(Json.RequireObject(pileDoc.RootElement, "piles"));
        return new PileDataSet(source, caps, piles, length, embed, Json.OptionalNumber(capMeta, "lean_mm") ?? 0, issues);
    }

    private static JsonDocument Open(string json, string what)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new DataFileException($"The {what} is not valid JSON: {exception.Message}");
        }
    }

    private static (JsonElement Meta, string Schema) ReadMeta(JsonElement root, string prefix, string what)
    {
        var meta = Json.RequireObject(root, "meta");
        var schema = Json.RequireString(meta, "schema", "meta");
        if (!schema.StartsWith(prefix, StringComparison.Ordinal))
            throw new DataFileException($"{what} meta.schema is '{schema}'; expected '{prefix}x'.");
        var unit = Json.RequireString(meta, "unit", "meta");
        if (unit != "mm")
            throw new DataFileException($"{what} meta.unit is '{unit}'; only 'mm' is supported.");
        return (meta, schema);
    }

    private static List<DataCap> ReadCaps(JsonElement table)
    {
        var (cols, rows) = Json.Table(table, "caps", ["name", "thickness", "top", "points"]);
        var list = new List<DataCap>();
        var index = 0;
        foreach (var row in rows)
        {
            var where = $"caps.rows[{index++}]";
            var cell = Cells(cols, row, where);
            var thickness = cell.Number("thickness") ?? throw new DataFileException($"{where}.thickness is not a number.");
            if (thickness <= 0) throw new DataFileException($"{where}.thickness must be positive.");
            var top = cell.Number("top") ?? throw new DataFileException($"{where}.top is not a number.");
            var lean = cell.Has("lean") && row[cols.IndexOf("lean")].ValueKind == JsonValueKind.Array
                ? ReadPoints(row[cols.IndexOf("lean")], $"{where}.lean")
                : null;
            list.Add(new DataCap(cell.Text("name"), cell.Text("block") ?? "", cell.Text("kind") ?? "none", thickness, top,
                cell.Number("bottom") ?? top - thickness, ReadPoints(row[cols.IndexOf("points")], $"{where}.points"), lean,
                cell.Text("grid_ref") ?? ""));
        }
        if (list.Count == 0) throw new DataFileException("caps.rows is empty.");
        return list;
    }

    private static List<DataPile> ReadPiles(JsonElement table)
    {
        var (cols, rows) = Json.Table(table, "piles", ["id", "diameter", "x", "y", "cap", "top"]);
        var list = new List<DataPile>();
        var index = 0;
        foreach (var row in rows)
        {
            var where = $"piles.rows[{index++}]";
            var cell = Cells(cols, row, where);
            list.Add(new DataPile(cell.Text("id") ?? $"P{index}", cell.Text("kind"), cell.Number("diameter"),
                cell.Number("x") ?? throw new DataFileException($"{where}.x is not a number."),
                cell.Number("y") ?? throw new DataFileException($"{where}.y is not a number."),
                cell.Text("grid_ref") ?? "", cell.Text("cap"), cell.Number("top"), cell.Number("tip")));
        }
        return list;
    }

    private sealed record Row(List<string> Cols, JsonElement Values)
    {
        public bool Has(string name) => Cols.Contains(name);
        public string? Text(string name) =>
            Has(name) && Values[Cols.IndexOf(name)].ValueKind == JsonValueKind.String ? Values[Cols.IndexOf(name)].GetString() : null;
        public double? Number(string name) =>
            Has(name) && Values[Cols.IndexOf(name)].ValueKind == JsonValueKind.Number ? Values[Cols.IndexOf(name)].GetDouble() : null;
    }

    private static Row Cells(List<string> cols, JsonElement row, string where) =>
        row.ValueKind == JsonValueKind.Array && row.GetArrayLength() == cols.Count
            ? new Row(cols, row)
            : throw new DataFileException($"{where} does not have {cols.Count} values.");

    private static List<(double X, double Y)> ReadPoints(JsonElement value, string where)
    {
        if (value.ValueKind != JsonValueKind.Array)
            throw new DataFileException($"{where} is not a list of [x, y].");
        var points = value.EnumerateArray().Select(p =>
            p.ValueKind == JsonValueKind.Array && p.GetArrayLength() == 2 && p[0].ValueKind == JsonValueKind.Number && p[1].ValueKind == JsonValueKind.Number
                ? (p[0].GetDouble(), p[1].GetDouble())
                : throw new DataFileException($"{where}: each point must be [x, y].")).ToList();
        if (points.Count < 3)
            throw new DataFileException($"{where} needs at least 3 points.");
        return points;
    }
}
