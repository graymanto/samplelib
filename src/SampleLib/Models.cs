using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SampleLib;

public sealed record Library(string Id, string Name, string? Source = null);

public sealed record SavedSearch(string Name, string Query);

public sealed record RootMap(string Library, string Path, string Prefix = "");

public sealed record Rule(
    string Pattern,
    string? Type = null,
    string? Instrument = null,
    string? Tag = null,
    string? Rename = null,
    string? Group = null
);

public sealed class Settings
{
    public List<RootMap> Roots { get; set; } = [];
    public List<Rule> Rules { get; set; } = [];
    public string Converter { get; set; } =
        OperatingSystem.IsWindows() ? "ConvertWithMossCLI.exe" : "ConvertWithMoss";
    public int MiddleCOctave { get; set; } = 4;
    public string? Output { get; set; }
    public string? Pool { get; set; }  // the shared folder copies go to for every project
    public List<SavedSearch> Searches { get; set; } = [];
}

public sealed record AudioInfo(
    double? Duration = null,
    int? Rate = null,
    int? Channels = null,
    int? Bits = null,
    int? Root = null,
    long? LoopStart = null,
    long? LoopEnd = null,
    string? Embedded = null,
    bool? LoopEnabled = null,
    double? AcidTempo = null,
    int? AcidBeats = null,
    bool? AcidOneShot = null,
    double? Pitch = null
);

public sealed record Sample(
    string Id,
    string Library,
    string Relative,
    string Name,
    string Kind,
    long Size,
    long Modified,
    string Type,
    string Instrument,
    string Tags,
    int? Note,
    double? Bpm,
    string? Key,
    int? Velocity,
    int? RoundRobin,
    string Stem,
    double Confidence,
    string Evidence,
    AudioInfo Audio,
    string? Resolved = null,
    bool Favourite = false,
    // Values measured by analysis because the name and headers gave none: "bpm", "key".
    List<string>? Detected = null
);

public sealed record Candidate(
    string Id,
    string Name,
    string Library,
    string Mode,
    string Confidence,
    List<Sample> Samples,
    List<Sample> Patches,
    string Layout = "keys",
    List<string>? Notes = null
)
{
    public int Available => Samples.Count(x => x.Resolved != null);
}

public sealed record Region(
    string Path,
    int Root,
    int Low,
    int High,
    int LowVelocity = 1,
    int HighVelocity = 127,
    int? Sequence = null,
    int? SequenceLength = null,
    long? LoopStart = null,
    long? LoopEnd = null
);

public static class Util
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static string Id(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    public static string Rel(string text) => text.Replace('\\', '/').Trim('/');

    public static string SafeRel(string text)
    {
        var normalized = Rel(text);
        if (
            Path.IsPathRooted(text)
            // ':' is a legal filename character on macOS/Linux; on Windows it names a
            // drive or an alternate data stream.
            || (OperatingSystem.IsWindows() && text.Contains(':'))
            || normalized.Split('/').Any(x => x is ".." or ".")
        )
            throw new ArgumentException("Invalid relative path: " + text);

        return normalized;
    }

    public static string Parent(string rel) => rel.Contains('/') ? rel[..rel.LastIndexOf('/')] : "";

    public static string Slug(string value) =>
        Regex.Replace(value.ToLowerInvariant(), @"[^\p{L}\p{N}]+", "-").Trim('-');

    public static string SafeName(string value) =>
        Regex.Replace(value, "[^\\p{L}\\p{N} _.-]", "_").Trim(' ', '.');

    public static string Tokenize(string value) =>
        Regex
            .Replace(Regex.Replace(value, @"(?<=[a-z])(?=[A-Z])", " "), @"[^\p{L}\p{N}#]+|(?<![A-Ga-g])#", " ")
            .Trim();

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

        File.WriteAllText(temp, JsonSerializer.Serialize(value, Json));
        File.Move(temp, path, true);
    }

    public static IEnumerable<string> Walk(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.TryPop(out var dir))
        {
            string[] files,
                dirs;

            try
            {
                files = Directory.GetFiles(dir);
                dirs = Directory.GetDirectories(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Cannot scan {dir}: {ex.Message}");
                continue;
            }

            foreach (var file in files.Order(StringComparer.Ordinal))
                yield return file;

            foreach (var sub in dirs.OrderDescending(StringComparer.Ordinal))
                if (!File.GetAttributes(sub).HasFlag(FileAttributes.ReparsePoint))
                    pending.Push(sub);
        }
    }
}

public sealed class Locations(Settings settings)
{
    public string? Resolve(string library, string relative)
    {
        foreach (
            var root in settings
                .Roots.Where(r => r.Library == library)
                .OrderByDescending(r => r.Prefix.Length)
        )
        {
            var prefix = root.Prefix;
            if (prefix.Length > 0 && !relative.StartsWith(prefix + "/", StringComparison.Ordinal))
                continue;

            var tail = prefix.Length == 0 ? relative : relative[(prefix.Length + 1)..];
            var path = Path.Combine(
                root.Path,
                Util.SafeRel(tail).Replace('/', Path.DirectorySeparatorChar)
            );
            if (File.Exists(path))
                return path;
        }

        return null;
    }

    public Sample Resolve(Sample sample) =>
        sample with
        {
            Resolved = Resolve(sample.Library, sample.Relative),
        };
}
