using System.Text.Json;

namespace Bimtech.RevitMcp.DevTools;

// Stand-in for devtools/QueryContext.cs without Revit: the argument readers and Print are the same; Doc, UiDoc, View,
// Id, Ids, Mm, Feet are left out, so a script that needs Revit fails to compile here and says so.
public sealed class QueryContext(JsonElement args)
{
    private const int MaxLogLines = 200;

    public JsonElement Args { get; } = args.ValueKind == JsonValueKind.Object ? args : JsonDocument.Parse("{}").RootElement;

    public CancellationToken Cancellation { get; } = CancellationToken.None;

    public List<string> Log { get; } = [];

    public void Print(object? value)
    {
        if (Log.Count >= MaxLogLines) return;
        Log.Add(value switch
        {
            null => "null",
            string text => text,
            _ => TryJson(value) ?? value.ToString() ?? "",
        });
    }

    public bool Has(string name) => Args.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;
    public string Str(string name) => Arg(name).GetString() ?? "";
    public double Num(string name) => Arg(name).GetDouble();
    public bool Bool(string name) => Arg(name).GetBoolean();
    public List<string> Strs(string name) => Arg(name).EnumerateArray().Select(v => v.GetString() ?? "").ToList();

    private JsonElement Arg(string name) =>
        Args.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value
            : throw new ArgumentException($"Missing argument \"{name}\".");

    private static string? TryJson(object value)
    {
        try { return JsonSerializer.Serialize(value); }
        catch (Exception) { return null; }
    }
}
