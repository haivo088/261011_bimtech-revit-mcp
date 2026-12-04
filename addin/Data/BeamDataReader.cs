using System.Text.Json;

namespace Bimtech.RevitMcp.Data;

// Reads and validates a beam/1.0 file. Refuses another schema major version, a unit other than mm, missing columns,
// a non-positive size and zero-length beams, instead of guessing. b / h may be null (no size in the drawing).
// Optional cx, cy, r (all three, or none): a curved beam; both ends must lie on that circle (within ArcEndToleranceMm).
// The arc is kept counter-clockwise from (x1,y1) to (x2,y2): when the row has a length, the direction whose arc length
// matches it is taken (ends swapped with their grid and support for a clockwise arc); without a length, an arc over half
// a circle is flagged ArcDirectionFlag for the reviewer, as is a length that matches neither direction.
public static class BeamDataReader
{
    public const string SchemaPrefix = "beam/1.";

    public const double ArcEndToleranceMm = 5;

    // A curved beam whose direction the data does not settle: the reviewer decides.
    public const string ArcDirectionFlag = "arc_direction";

    private static readonly string[] RequiredColumns = ["name", "type", "b", "h", "width", "x1", "y1", "x2", "y2", "grid_start", "grid_end"];

    public static BeamDataSet Parse(string json)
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
            var level = meta.TryGetProperty("level", out var lv) && lv.ValueKind == JsonValueKind.Object ? lv : default;

            var source = new BeamDataSource(
                schema,
                Json.OptionalString(meta, "tool"),
                Json.OptionalString(meta, "source"),
                Json.OptionalString(meta, "drawing"),
                Json.OptionalString(meta, "src"),
                Json.OptionalString(meta, "src_hash"),
                Json.OptionalString(meta, "origin"),
                Json.OptionalString(meta, "grid_file"),
                Json.OptionalString(meta, "grid_hash"),
                Json.OptionalString(level, "base"),
                Json.OptionalNumber(meta, "top_offset_mm"));
            return new BeamDataSet(source, ReadBeams(Json.RequireObject(root, "beams")),
                Json.StringList(root, "issues"), Json.StringList(root, "decisions"));
        }
    }

    private static List<DataBeam> ReadBeams(JsonElement table)
    {
        var (cols, rows) = Json.Table(table, "beams", RequiredColumns);
        int Col(string name) => cols.IndexOf(name);
        var list = new List<DataBeam>();
        var index = 0;
        foreach (var row in rows)
        {
            var where = $"beams.rows[{index++}]";
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != cols.Count)
                throw new DataFileException($"{where} does not have {cols.Count} values.");
            string? Text(string name) => Col(name) >= 0 && row[Col(name)].ValueKind == JsonValueKind.String ? row[Col(name)].GetString() : null;
            double? Maybe(string name) => Col(name) >= 0 && row[Col(name)].ValueKind == JsonValueKind.Number && double.IsFinite(row[Col(name)].GetDouble())
                ? row[Col(name)].GetDouble()
                : null;
            double Number(string name) => Maybe(name) ?? throw new DataFileException($"{where}.{name} is not a number.");
            var flags = Col("flags") >= 0 && row[Col("flags")].ValueKind == JsonValueKind.Array
                ? row[Col("flags")].EnumerateArray().Where(f => f.ValueKind == JsonValueKind.String).Select(f => f.GetString()!).ToList()
                : [];

            var (x1, y1, x2, y2) = (Number("x1"), Number("y1"), Number("x2"), Number("y2"));
            var (b, h) = (Maybe("b"), Maybe("h"));
            if (b is <= 0 || h is <= 0)
                throw new DataFileException($"{where}: b and h must be positive (or null when the drawing gives no size).");
            if (Math.Abs(x2 - x1) + Math.Abs(y2 - y1) < 1)
                throw new DataFileException($"{where}: the beam has no length.");
            var (supportStart, supportEnd) = (Text("support_start") ?? "free", Text("support_end") ?? "free");
            var (gridStart, gridEnd) = (Text("grid_start") ?? "", Text("grid_end") ?? "");
            var (cx, cy, r) = (Maybe("cx"), Maybe("cy"), Maybe("r"));
            if (cx is not null || cy is not null || r is not null)
            {
                if (cx is null || cy is null || r is not > 0)
                    throw new DataFileException($"{where}: a curved beam needs cx, cy and a positive r.");
                foreach (var (x, y) in new[] { (x1, y1), (x2, y2) })
                    if (Math.Abs(Math.Sqrt((x - cx.Value) * (x - cx.Value) + (y - cy.Value) * (y - cy.Value)) - r.Value) > ArcEndToleranceMm)
                        throw new DataFileException($"{where}: the end ({x}, {y}) is not on the arc (cx, cy, r).");

                var sweep = Math.Atan2(y2 - cy.Value, x2 - cx.Value) - Math.Atan2(y1 - cy.Value, x1 - cx.Value);
                if (sweep <= 0) sweep += 2 * Math.PI;
                var (counter, clockwise) = (r.Value * sweep, r.Value * (2 * Math.PI - sweep));
                if (Maybe("length") is > 0 and var length)
                {
                    if (Math.Abs(clockwise - length) < Math.Abs(counter - length))
                    {
                        (x1, y1, x2, y2) = (x2, y2, x1, y1);
                        (supportStart, supportEnd) = (supportEnd, supportStart);
                        (gridStart, gridEnd) = (gridEnd, gridStart);
                    }
                    if (Math.Min(Math.Abs(clockwise - length), Math.Abs(counter - length)) > Math.Max(2 * ArcEndToleranceMm, 0.02 * length))
                        flags.Add(ArcDirectionFlag);
                }
                else if (sweep > Math.PI)
                {
                    flags.Add(ArcDirectionFlag);
                }
            }
            list.Add(new DataBeam(Text("name"), Text("type") ?? "?", b, h, Number("width"), x1, y1, x2, y2,
                supportStart, supportEnd, gridStart, gridEnd, Text("size_from"), flags, cx, cy, r));
        }
        if (list.Count == 0)
            throw new DataFileException("beams.rows is empty.");
        return list;
    }
}
