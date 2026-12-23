// Inserts blank lines between groups of statements inside blocks.
// Only ever adds a single end-of-line trivia before a statement; never changes code.
// Usage: dotnet run --project tooling/src/Ascom.Spacing -- [--check] <file-or-dir>...

using System.Text;
using Microsoft.CodeAnalysis;

if (args.Length == 0 || args.Any(arg => arg is "--help" or "-h"))
{
    Console.WriteLine("Usage: dotnet run --project tooling/src/Ascom.Spacing -- [--check] <file-or-dir>...");
    Console.WriteLine("Insert blank lines between groups of C# statements. Use --check to report pending changes.");
    return 0;
}

var check = args.Contains("--check");
var paths = args.Where(a => a != "--check").ToArray();

var files = paths
    .SelectMany(p =>
        Directory.Exists(p) ? Directory.EnumerateFiles(p, "*.cs", SearchOption.AllDirectories) : [p]
    )
    .Where(f => !IsExcluded(f))
    .ToArray();

var changed = 0;
var inserted = 0;

foreach (var file in files)
{
    var bytes = File.ReadAllBytes(file);
    var bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
    var text = new UTF8Encoding(false).GetString(bytes.AsSpan(bom ? 3 : 0));

    var (result, count) = Spacer.Process(text);

    if (count == 0)
        continue;

    changed++;
    inserted += count;
    Console.WriteLine($"{file}: {count}");

    if (!check)
        File.WriteAllText(file, result, new UTF8Encoding(bom));
}

Console.WriteLine($"{changed} files, {inserted} blank lines {(check ? "needed" : "inserted")}");
return check && changed > 0 ? 1 : 0;

// Generated code: build output, EF migrations and source-generator files.
static bool IsExcluded(string file)
{
    var parts = file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    return parts.Any(p => p is "obj" or "bin" or "Migrations")
        || file.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase);
}
