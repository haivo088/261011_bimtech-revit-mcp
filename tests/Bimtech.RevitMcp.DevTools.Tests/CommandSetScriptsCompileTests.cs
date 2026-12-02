using Bimtech.RevitMcp.DevTools;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Bimtech.RevitMcp.DevTools.Tests;

// Every script saved in commandsets/ must compile the way send_code compiles it (same usings and method frame),
// so a broken script is caught by dotnet test instead of in Revit. Needs the Revit API DLLs (RevitInstallDir,
// default Revit 2025); without them the test has nothing to compile against and passes.
public sealed class CommandSetScriptsCompileTests
{
    private const string Prefix =
        "using System;\nusing System.Collections.Generic;\nusing System.Linq;\nusing System.Text;\n"
        + "using Autodesk.Revit.DB;\nusing Autodesk.Revit.DB.Structure;\nusing Autodesk.Revit.UI;\n"
        + "using Bimtech.RevitMcp.DevTools;\n"
        + "namespace BimtechDevQuery {\npublic static class Query {\npublic static object? Run(QueryContext ctx) {\n"
        + "var doc = ctx.Doc; var uidoc = ctx.UiDoc; var view = ctx.View;\n";
    private const string Suffix = "\nreturn null;\n}\n}\n}\n";

    [Fact]
    public void Every_saved_script_compiles()
    {
        var revit = Environment.GetEnvironmentVariable("RevitInstallDir") ?? @"C:\Program Files\Autodesk\Revit 2025";
        if (!File.Exists(Path.Combine(revit, "RevitAPI.dll"))) return;
        var root = FindRepoRoot();
        var paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(Path.Combine(revit, "RevitAPI.dll"))
            .Append(Path.Combine(revit, "RevitAPIUI.dll"))
            .Append(typeof(QueryGuard).Assembly.Location)
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "devtools", "bin"), "Bimtech.RevitMcp.DevTools.dll", SearchOption.AllDirectories).Take(1))
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "addin", "bin"), "Bimtech.RevitMcp.Addin.dll", SearchOption.AllDirectories).Take(1))
            .GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Select(g => g.First());
        var references = paths.Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToArray();

        var failures = new List<string>();
        var scripts = Directory.EnumerateFiles(Path.Combine(root, "commandsets"), "*.cs", SearchOption.AllDirectories).ToList();
        foreach (var script in scripts)
        {
            var tree = CSharpSyntaxTree.ParseText(Prefix + File.ReadAllText(script) + Suffix, new CSharpParseOptions(LanguageVersion.Latest));
            var compilation = CSharpCompilation.Create("Q" + Guid.NewGuid().ToString("N"), [tree], references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Disable));
            failures.AddRange(compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error).Take(5)
                .Select(d => $"{Path.GetRelativePath(root, script)}:{d.Location.GetLineSpan().StartLinePosition.Line + 1 - 10}: {d.Id} {d.GetMessage()}"));
        }

        Assert.NotEmpty(scripts);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "commandsets")) && Directory.Exists(Path.Combine(dir.FullName, "addin")))
                return dir.FullName;
        throw new DirectoryNotFoundException("commandsets/ not found above the test folder.");
    }
}
