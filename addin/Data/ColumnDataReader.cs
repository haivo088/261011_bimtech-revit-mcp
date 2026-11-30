using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bimtech.RevitMcp.Data;

// Reads and validates a column/1.x file. Refuses another schema major version, a unit other than mm, missing
// columns, rotations away from 0 / 90 and non-positive sizes, instead of guessing.
// column/1.1 adds optional columns: "shape" ("rect" | "round"), "d" (diameter of a round column; b and h may then be
// null) and "name" (member name). One type name holds one shape and one size, else the file is refused.
// Small noise from CAD fits is accepted and reported (ColumnDataSet.Adjustments): a rotation within AngleToleranceDeg
// of 0 / 90 (mod 180) counts as 0 / 90; within a type name, sizes within SizeToleranceMm of the design size become the
// design size. The design size comes from the "types" table (column/1.1 [type, shape, b, h, d, count]), else from the
// type name (C300x600, D1300), else the nearest whole millimetre of the group's median.
public static class ColumnDataReader
{
    public const string SchemaPrefix = "column/1.";

    public const double AngleToleranceDeg = 0.01;
    public const double SizeToleranceMm = 1.0;

    private static readonly string[] RequiredColumns = ["type", "kind", "x", "y", "b", "h", "rotation_deg", "grid_ref"];

    public static ColumnDataSet Parse(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new DataFileException($"Not valid JSON: {exception.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            var meta = Json.RequireObject(root, "meta");
            var schema = Json.RequireString(meta, "schema", "meta");
            if (!schema.StartsWith(SchemaPrefix, StringComparison.Ordinal))
                throw new DataFileException($"meta.schema is '{schema}'; expected '{SchemaPrefix}x'.");
            var unit = Json.RequireString(meta, "unit", "meta");
            if (unit != "mm")
                throw new DataFileException($"meta.unit is '{unit}'; only 'mm' is supported.");
            var level = meta.TryGetProperty("level", out var lv) && lv.ValueKind == JsonValueKind.Object ? lv : (JsonElement?)null;

            var source = new ColumnDataSource(
                schema,
                Json.OptionalString(meta, "tool"),
                Json.OptionalString(meta, "src"),
                Json.OptionalString(meta, "src_hash"),
                Json.OptionalString(meta, "fix_file"),
                Json.OptionalString(meta, "origin"),
                Json.OptionalString(meta, "grid_file"),
                Json.OptionalString(meta, "grid_hash"),
                level is { } l ? Json.OptionalString(l, "base") : null,
                level is { } t ? Json.OptionalString(t, "top") : null);

            var checks = root.TryGetProperty("checks", out var c) && c.ValueKind == JsonValueKind.Object ? c : default;
            var (columns, adjust) = ReadColumns(Json.RequireObject(root, "columns"), ReadDesignSizes(root));
            var wallLike = root.TryGetProperty("wall_like", out var w) && w.ValueKind == JsonValueKind.Object
                && w.TryGetProperty("rows", out var wr) && wr.ValueKind == JsonValueKind.Array ? wr.GetArrayLength() : 0;
            return new ColumnDataSet(
                source,
                columns,
                new ColumnDataChecks(
                    Json.OptionalBool(checks, "rectangles") ?? false,
                    Json.OptionalBool(checks, "no_duplicates") ?? false,
                    (int)(Json.OptionalNumber(checks, "dyn_size_ok") ?? 0),
                    (int)(Json.OptionalNumber(checks, "overlaps") ?? 0)),
                Json.StringList(root, "empty_crossings"),
                wallLike,
                Json.StringList(root, "issues"),
                Json.StringList(root, "decisions"),
                adjust);
        }
    }

    private static (List<DataColumn>, ColumnDataAdjust) ReadColumns(
        JsonElement table, IReadOnlyDictionary<string, (string Shape, double B, double H)> designSizes)
    {
        var (cols, rows) = Json.Table(table, "columns", RequiredColumns);
        int Col(string name) => cols.IndexOf(name);
        var list = new List<DataColumn>();
        var index = 0;
        var (anglesSnapped, maxAngleDev, worstAngle) = (0, 0.0, (string?)null);
        foreach (var row in rows)
        {
            var where = $"columns.rows[{index++}]";
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != cols.Count)
                throw new DataFileException($"{where} does not have {cols.Count} values.");
            string? Text(string name) => Col(name) >= 0 && row[Col(name)].ValueKind == JsonValueKind.String ? row[Col(name)].GetString() : null;
            double? MaybeNumber(string name) => Col(name) >= 0 && row[Col(name)].ValueKind == JsonValueKind.Number
                && double.IsFinite(row[Col(name)].GetDouble()) ? row[Col(name)].GetDouble() : null;
            double Number(string name) => MaybeNumber(name) ?? throw new DataFileException($"{where}.{name} is not a number.");

            var type = Text("type") ?? throw new DataFileException($"{where}.type is empty.");
            var shape = Text("shape") ?? DataColumn.Rect;
            double b, h, rotation;
            if (shape == DataColumn.Round)
            {
                // A round column: the diameter from "d" (else b), turned to nothing.
                var d = MaybeNumber("d") ?? MaybeNumber("b")
                    ?? throw new DataFileException($"{where}: a round column needs its diameter in d.");
                if (d <= 0)
                    throw new DataFileException($"{where}.d must be positive.");
                (b, h, rotation) = (d, d, 0);
            }
            else if (shape == DataColumn.Rect)
            {
                (b, h, rotation) = (Number("b"), Number("h"), Number("rotation_deg"));
                if (b <= 0 || h <= 0)
                    throw new DataFileException($"{where}: b and h must be positive.");
                var snapped = SnapRotation(rotation)
                    ?? throw new DataFileException($"{where}.rotation_deg is {rotation}; only 0 and 90 (within {AngleToleranceDeg} deg) are supported.");
                if (rotation != snapped)
                {
                    anglesSnapped++;
                    var dev = Math.Abs(AngleDiff(rotation, snapped));
                    if (dev >= maxAngleDev) (maxAngleDev, worstAngle) = (dev, Text("grid_ref"));
                    rotation = snapped;
                }
            }
            else
                throw new DataFileException($"{where}.shape is '{shape}'; expected 'rect' or 'round'.");
            list.Add(new DataColumn(
                type, Text("kind"), Number("x"), Number("y"), b, h, rotation, Text("grid_ref") ?? "", Text("handle"), Text("insert"),
                shape, Text("name")));
        }
        if (list.Count == 0)
            throw new DataFileException("columns.rows is empty.");
        // One review item (and one Revit type) per type name: it must not mix shapes, nor sizes beyond the tolerance.
        var (sizesSnapped, maxSizeDev, worstSize) = (0, 0.0, (string?)null);
        for (var i = 0; i < list.Count; i++)
        {
            var c = list[i];
            var group = list.Where(x => x.Type == c.Type).ToList();
            if (group.Select(x => x.Shape).Distinct().Count() > 1)
                throw new DataFileException($"type '{c.Type}' mixes shapes or sizes; give each its own type name.");
            var (d1, d2) = designSizes.TryGetValue(c.Type, out var d) && d.Shape == c.Shape ? (d.B, d.H)
                : SizeFromName(c.Type, c.Shape) ?? MedianSize(group);
            var (dMin, dMax) = (Math.Min(d1, d2), Math.Max(d1, d2));
            // Keep which side is which: b stays the side closer to the design's short side.
            var straight = Math.Abs(c.B - dMin) + Math.Abs(c.H - dMax) <= Math.Abs(c.B - dMax) + Math.Abs(c.H - dMin);
            var (b, h) = straight ? (dMin, dMax) : (dMax, dMin);
            var dev = Math.Max(Math.Abs(c.B - b), Math.Abs(c.H - h));
            if (dev > SizeToleranceMm)
                throw new DataFileException(FormattableString.Invariant(
                    $"type '{c.Type}' mixes shapes or sizes ({c.GridRef}: {c.B:0.##}x{c.H:0.##}, design {dMin:0.##}x{dMax:0.##}, ")
                    + FormattableString.Invariant($"off by {dev:0.##} mm > {SizeToleranceMm} mm); give each its own type name."));
            if (dev == 0) continue;
            sizesSnapped++;
            if (dev >= maxSizeDev) (maxSizeDev, worstSize) = (dev, c.GridRef);
            list[i] = c with { B = b, H = h };
        }
        return (list, new ColumnDataAdjust(anglesSnapped, maxAngleDev, worstAngle, sizesSnapped, maxSizeDev, worstSize));
    }

    // 0 or 90 when the rotation is within AngleToleranceDeg of it (mod 180), else null.
    public static double? SnapRotation(double rotation)
    {
        foreach (var target in new[] { 0.0, 90.0 })
            if (Math.Abs(AngleDiff(rotation, target)) <= AngleToleranceDeg)
                return target;
        return null;
    }

    // Signed difference a - b folded into (-90, 90].
    private static double AngleDiff(double a, double b)
    {
        var d = (a - b) % 180;
        if (d > 90) d -= 180;
        if (d <= -90) d += 180;
        return d;
    }

    // Design sizes from the column/1.1 "types" table [type, shape, b, h, d, count]; empty when it has no sizes.
    private static Dictionary<string, (string Shape, double B, double H)> ReadDesignSizes(JsonElement root)
    {
        var sizes = new Dictionary<string, (string, double, double)>(StringComparer.Ordinal);
        if (!root.TryGetProperty("types", out var types) || types.ValueKind != JsonValueKind.Object
            || !types.TryGetProperty("cols", out var cols) || cols.ValueKind != JsonValueKind.Array
            || !types.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
            return sizes;
        var names = cols.EnumerateArray().Select(c => c.ValueKind == JsonValueKind.String ? c.GetString() : null).ToList();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != names.Count) continue;
            JsonElement? Cell(string name) => names.IndexOf(name) is >= 0 and var i ? row[i] : null;
            double? Num(string name) => Cell(name) is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null;
            string? Str(string name) => Cell(name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
            if (Str("type") is not { } type) continue;
            var shape = Str("shape") ?? DataColumn.Rect;
            if (shape == DataColumn.Round && Num("d") is > 0 and var d)
                sizes[type] = (shape, d, d);
            else if (shape == DataColumn.Rect && Num("b") is > 0 and var b && Num("h") is > 0 and var h)
                sizes[type] = (shape, b, h);
        }
        return sizes;
    }

    // C300x600 / 300x600 -> (300, 600) for a rectangle, D1300 -> (1300, 1300) for a round column; null otherwise.
    public static (double, double)? SizeFromName(string type, string shape)
    {
        var culture = CultureInfo.InvariantCulture;
        if (shape == DataColumn.Round)
        {
            var m = Regex.Match(type, @"^[A-Za-z]*\s*(\d+(?:\.\d+)?)$");
            return m.Success && double.Parse(m.Groups[1].Value, culture) is > 0 and var d ? (d, d) : null;
        }
        var r = Regex.Match(type, @"(\d+(?:\.\d+)?)\s*[xX×]\s*(\d+(?:\.\d+)?)");
        if (!r.Success) return null;
        var (a, c) = (double.Parse(r.Groups[1].Value, culture), double.Parse(r.Groups[2].Value, culture));
        return a > 0 && c > 0 ? (a, c) : null;
    }

    // No design size known: the nearest whole millimetre of the median short / long side (design sizes are whole mm).
    private static (double, double) MedianSize(List<DataColumn> group)
    {
        static double Median(IEnumerable<double> values)
        {
            var v = values.OrderBy(x => x).ToList();
            return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
        }
        return (Math.Round(Median(group.Select(c => Math.Min(c.B, c.H)))), Math.Round(Median(group.Select(c => Math.Max(c.B, c.H)))));
    }
}
