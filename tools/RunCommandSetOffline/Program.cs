// run-commandset-offline: run a command set script outside Revit (scripts that only read/write files).
//   dotnet run --project tools/RunCommandSetOffline -- <set>/<script> [name=value ...] [--args args.json] [--out result.json]
// Arguments are bound by the add-in's own CommandSetStore.BindArgs (defaults, types, unknown names refused).
// name=value: the value is read as JSON (number, true/false, ["a","b"]) unless the parameter is a string.
// Prints the result as JSON (or writes it to --out), ctx.Print lines to stderr. Exit 0 ok, 1 refused/failed, 2 usage.
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Bimtech.RevitMcp.DevTools;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length < 1 || args[0].StartsWith('-'))
{
    Console.Error.WriteLine("Usage: run-commandset-offline <set>/<script> [name=value ...] [--args args.json] [--out result.json] [--root <commandsets dir>]");
    return 2;
}

string? argsFile = null, outFile = null, root = null;
var pairs = new List<(string Name, string Value)>();
for (var i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--args": argsFile = args[++i]; break;
        case "--out": outFile = args[++i]; break;
        case "--root": root = args[++i]; break;
        default:
            var eq = args[i].IndexOf('=');
            if (eq <= 0) { Console.Error.WriteLine($"Expected name=value, got \"{args[i]}\"."); return 2; }
            pairs.Add((args[i][..eq], args[i][(eq + 1)..]));
            break;
    }
}

root ??= FindCommandSets(Directory.GetCurrentDirectory()) ?? FindCommandSets(AppContext.BaseDirectory);
if (root is null) { Console.Error.WriteLine("commandsets/ not found above the current folder; pass --root."); return 2; }

try
{
    var store = new CommandSetStore(root);
    var (info, code) = store.Load(args[0]);
    var given = argsFile is null ? new JsonObject() : JsonNode.Parse(File.ReadAllText(argsFile))!.AsObject();
    foreach (var (name, value) in pairs)
        given[name] = info.Params.FirstOrDefault(p => p.Name == name)?.Type == "string" ? JsonValue.Create(value) : ParseValue(value);
    var bound = CommandSetStore.BindArgs(info, JsonSerializer.SerializeToElement(given));
    if (info.Write)
        Console.Error.WriteLine($"Note: {info.Id} is marked write=true (changes the model in Revit); outside Revit only its file work runs.");

    var run = Compile(code, out var errors);
    if (run is null)
    {
        Console.Error.WriteLine($"{info.Id} does not compile outside Revit:");
        foreach (var e in errors) Console.Error.WriteLine("  " + e);
        if (errors.Any(e => e.Contains("Autodesk") || e.Contains("'Doc'") || e.Contains("'doc'") || e.Contains("'UiDoc'") || e.Contains("'View'")))
            Console.Error.WriteLine("The script uses the Revit API: run it in Revit (send_code script=...).");
        return 1;
    }

    var ctx = new QueryContext(bound);
    var result = run(ctx);
    foreach (var line in ctx.Log) Console.Error.WriteLine(line);
    var json = JsonSerializer.Serialize(result, new JsonSerializerOptions
    {
        WriteIndented = true,
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
    if (outFile is null) Console.WriteLine(json);
    else { File.WriteAllText(outFile, json, new UTF8Encoding(false)); Console.WriteLine(outFile); }
    return 0;
}
catch (CommandSetException e) { Console.Error.WriteLine(e.Message); return 1; }
catch (TargetInvocationException e) when (e.InnerException is not null) { Console.Error.WriteLine("Run failed: " + e.InnerException); return 1; }
catch (Exception e) { Console.Error.WriteLine("Run failed: " + e); return 1; }

static string? FindCommandSets(string start)
{
    for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        if (Directory.Exists(Path.Combine(dir.FullName, "commandsets")) && Directory.Exists(Path.Combine(dir.FullName, "devtools")))
            return Path.Combine(dir.FullName, "commandsets");
    return null;
}

static JsonNode? ParseValue(string text)
{
    try { return JsonNode.Parse(text); }
    catch (JsonException) { return JsonValue.Create(text); }
}

// Same wrapping as devtools/QueryCompiler.cs, without the Revit usings and the doc/uidoc/view locals.
static Func<QueryContext, object?>? Compile(string code, out List<string> errors)
{
    const string prefix = "using System;\nusing System.Collections.Generic;\nusing System.Linq;\nusing System.Text;\n"
        + "using Bimtech.RevitMcp.DevTools;\n"
        + "namespace BimtechDevQuery {\npublic static class Query {\npublic static object? Run(QueryContext ctx) {\n";
    const string suffix = "\n#line hidden\nreturn null;\n}\n}\n}\n";
    var prefixLines = prefix.Count(c => c == '\n');
    var tree = CSharpSyntaxTree.ParseText(prefix + code + suffix, new CSharpParseOptions(LanguageVersion.Latest));
    var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Append(typeof(QueryContext).Assembly.Location)
        .Select(p => MetadataReference.CreateFromFile(p));
    var compilation = CSharpCompilation.Create("BimtechOfflineQuery", [tree], refs,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Disable));
    using var stream = new MemoryStream();
    var emitted = compilation.Emit(stream);
    errors = emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
        .Select(d => $"line {d.Location.GetLineSpan().StartLinePosition.Line + 1 - prefixLines}: {d.Id} {d.GetMessage()}")
        .ToList();
    if (!emitted.Success) return null;
    stream.Position = 0;
    var assembly = AssemblyLoadContext.Default.LoadFromStream(stream);
    var method = assembly.GetType("BimtechDevQuery.Query")!.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!;
    return method.CreateDelegate<Func<QueryContext, object?>>();
}
