using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SampleLib;

// One playable zone of a prepared patch. SampleId names a catalogue sample (portable between
// machines); Path is used only for audio the converter had to generate.
public sealed record Zone(
    string? SampleId,
    string? Path,
    int Root,
    int Low,
    int High,
    int LowVelocity = 1,
    int HighVelocity = 127
);

public sealed record PatchMap(
    string Status,
    string? Reason,
    string? Format,
    string? Source,
    List<Zone> Zones,
    List<string> Notes
)
{
    public bool Ready => Status == "ready";

    // One key per zone and no pitch range: the patch is a bank of hits, best handled as pads.
    public string Layout =>
        Zones.Count > 0
        && Zones.All(z => z.Low == z.High && z.Root == z.Low)
        && Zones.GroupBy(z => (z.Low, z.LowVelocity, z.HighVelocity)).All(g => g.Count() == 1)
            ? "pads"
            : "keys";
}

public sealed record PrepareResult(int Ready, int Failed, int Unchanged, int Offline);

// Minimal SFZ reader. It produces key/velocity zones and reports everything it does not
// translate, rather than guessing. Keyswitched and conditional patches are rejected.
public static class Sfz
{
    public sealed record Parsed(string Path, int Root, int Low, int High, int LowVelocity, int HighVelocity);

    private static readonly Regex Token = new(
        @"<(?<header>[A-Za-z_]+)>|(?<=^|\s)(?<name>[A-Za-z][A-Za-z0-9_]*)=",
        RegexOptions.Compiled | RegexOptions.Multiline
    );

    // Opcodes that only shape sound (envelopes, filters, modulation): RS5K cannot carry them.
    private static readonly HashSet<string> Mapping =
    [
        "sample", "default_path", "key", "lokey", "hikey", "pitch_keycenter", "lovel", "hivel",
        "note_offset", "octave_offset", "seq_length", "seq_position", "trigger", "loop_mode",
        "loop_start", "loop_end", "loopstart", "loopend", "offset", "end", "global_label",
        "group_label", "master_label", "region_label", "lorand", "hirand", "transpose",
    ];

    // Plain names for sound-shaping opcodes RS5K does not carry. Null: harmless to drop.
    private static string? Describe(string opcode) =>
        opcode switch
        {
            _ when opcode.StartsWith("ampeg_") => "amp envelope",
            _ when opcode.StartsWith("fil") || opcode.StartsWith("cutoff") || opcode.StartsWith("resonance") => "filter",
            _ when opcode.StartsWith("fileg_") => "filter envelope",
            _ when opcode.StartsWith("pitcheg_") => "pitch envelope",
            _ when opcode.Contains("lfo") => "LFO",
            _ when opcode.StartsWith("amp_vel") || opcode.StartsWith("amp_keytrack") => "velocity response",
            _ when opcode.StartsWith("eq") => "EQ",
            "pan" or "width" or "position" => "panning",
            "tune" => "fine tuning",
            "polyphony" or "note_polyphony" or "group" or "off_by" or "off_mode" => "voice choking",
            _ => null, // bend range, volume, labels and similar
        };

    public static int? Key(string value, int noteOffset = 0)
    {
        value = value.Trim();
        if (int.TryParse(value, out var n))
            return n + noteOffset is var k and >= 0 and <= 127 ? k : null;

        var m = Regex.Match(value, @"^([A-Ga-g])([#b]?)(-?\d+)$");
        if (!m.Success)
            return null;

        int pitch = "C D EF G A B".IndexOf(char.ToUpperInvariant(m.Groups[1].Value[0]))
            + (m.Groups[2].Value == "#" ? 1 : m.Groups[2].Value == "b" ? -1 : 0);
        int midi = (int.Parse(m.Groups[3].Value) + 1) * 12 + pitch + noteOffset; // SFZ: c4 = 60

        return midi is >= 0 and <= 127 ? midi : null;
    }

    public static (List<Parsed> Zones, List<string> Notes) Read(string file)
    {
        var text = File.ReadAllText(file);
        text = Regex.Replace(text, @"/\*.*?\*/", " ", RegexOptions.Singleline);
        text = Regex.Replace(text, @"(?m)^\s*//.*$|(?<=\s)//[^\n]*", " ");

        if (Regex.IsMatch(text, @"(?m)^\s*#(include|define)\b"))
            throw new NotSupportedException("uses #include or #define");

        var control = new Dictionary<string, string>();
        var global = new Dictionary<string, string>();
        var master = new Dictionary<string, string>();
        var group = new Dictionary<string, string>();
        Dictionary<string, string>? region = null,
            current = null;
        var regions = new List<Dictionary<string, string>>();
        var ignored = new SortedSet<string>();

        void Close()
        {
            if (region == null)
                return;

            var merged = new Dictionary<string, string>(control);
            foreach (var scope in new[] { global, master, group, region })
                foreach (var (k, v) in scope)
                    merged[k] = v;
            regions.Add(merged);
            region = null;
        }

        var matches = Token.Matches(text);
        for (int i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            if (m.Groups["header"].Success)
            {
                Close();
                switch (m.Groups["header"].Value.ToLowerInvariant())
                {
                    case "control":
                        control = new();
                        current = control;
                        break;
                    case "global":
                        global = new();
                        master = new();
                        group = new();
                        current = global;
                        break;
                    case "master":
                        master = new();
                        group = new();
                        current = master;
                        break;
                    case "group":
                        group = new();
                        current = group;
                        break;
                    case "region":
                        region = new();
                        current = region;
                        break;
                    default:
                        current = null; // <curve>, <effect>, <midi>: not mapping data.
                        break;
                }
                continue;
            }

            if (current == null)
                continue;

            var name = m.Groups["name"].Value.ToLowerInvariant();
            int start = m.Index + m.Length,
                end = i + 1 < matches.Count ? matches[i + 1].Index : text.Length;
            var value = text[start..end].Trim();
            if (name is not ("sample" or "default_path"))
                value = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            else
                value = value.Split('\n')[0].Trim().Trim('"');

            current[name] = value;
        }
        Close();

        var notes = new List<string>();
        var zones = new List<Parsed>();
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file))!;
        bool reducedRoundRobin = false,
            droppedRelease = false,
            droppedLoops = false,
            droppedRandom = false;

        foreach (var r in regions)
        {
            if (r.Keys.Any(k => k.StartsWith("sw_")))
                throw new NotSupportedException("uses key switches");
            if (r.Keys.Any(k => Regex.IsMatch(k, @"^(lo|hi)(cc\d+|chan|bend|chanaft|polyaft|bpm|timer)$")))
                throw new NotSupportedException("uses controller-conditional regions");

            foreach (var k in r.Keys.Where(k => !Mapping.Contains(k)))
                ignored.Add(k);

            if (!r.TryGetValue("sample", out var sample) || sample.Length == 0)
                continue;
            if (sample.StartsWith('*'))
                throw new NotSupportedException("uses generated waveforms");

            if (r.TryGetValue("trigger", out var trigger) && trigger != "attack")
            {
                droppedRelease = true;
                continue;
            }

            if (r.TryGetValue("seq_position", out var seq) && int.TryParse(seq, out var position) && position > 1)
            {
                reducedRoundRobin = true;
                continue;
            }

            if (r.TryGetValue("lorand", out var lorand) && double.TryParse(lorand, System.Globalization.CultureInfo.InvariantCulture, out var lr) && lr > 0)
            {
                droppedRandom = true;
                continue;
            }

            if (r.TryGetValue("loop_mode", out var loop) && loop is "loop_continuous" or "loop_sustain")
                droppedLoops = true;

            int offset = (int.TryParse(r.GetValueOrDefault("note_offset"), out var no) ? no : 0)
                + 12 * (int.TryParse(r.GetValueOrDefault("octave_offset"), out var oo) ? oo : 0);
            var path = System.IO.Path.GetFullPath(
                System.IO.Path.Combine(
                    dir,
                    (r.GetValueOrDefault("default_path") ?? "").Replace('\\', '/')
                        + sample.Replace('\\', '/')
                )
            );

            int? key = r.TryGetValue("key", out var k1) ? Key(k1, offset) : null;
            int low = r.TryGetValue("lokey", out var lo) ? Key(lo, offset) ?? -1 : key ?? 0;
            int high = r.TryGetValue("hikey", out var hi) ? Key(hi, offset) ?? -1 : key ?? 127;
            int root;
            if (r.TryGetValue("pitch_keycenter", out var center))
                root = center.Equals("sample", StringComparison.OrdinalIgnoreCase)
                    ? Wave.Read(path).Root ?? 60
                    : Key(center, offset) ?? -1;
            else
                root = key ?? 60;
            // transpose shifts playback up, which is the same as a lower root.
            if (int.TryParse(r.GetValueOrDefault("transpose"), out var transpose))
                root -= transpose;

            int lowVelocity = int.TryParse(r.GetValueOrDefault("lovel"), out var lv) ? Math.Max(1, lv) : 1;
            int highVelocity = int.TryParse(r.GetValueOrDefault("hivel"), out var hv) ? hv : 127;

            if (low < 0 || high < 0 || root is < 0 or > 127 || low > high || lowVelocity > highVelocity || highVelocity > 127)
                throw new NotSupportedException("has an invalid key or velocity range");

            zones.Add(new(path, root, low, high, lowVelocity, highVelocity));
        }

        if (zones.Count == 0)
            throw new NotSupportedException("has no playable regions");

        if (reducedRoundRobin)
            notes.Add("Round robins reduced to the first variation");
        if (droppedRandom)
            notes.Add("Random alternates reduced to the first variation");
        if (droppedRelease)
            notes.Add("Release samples left out");
        if (droppedLoops)
            notes.Add("Sustain loops not applied");
        var lost = ignored.Select(Describe).OfType<string>().Distinct().ToList();
        if (lost.Count > 0)
            notes.Add("Not carried over: " + string.Join(", ", lost));

        return (zones, notes);
    }
}

public static class Patches
{
    public const int Version = 1;
    public const int MaxZones = 256;

    // Formats tried in order. SFZ is read directly; the rest go through ConvertWithMoss.
    private static readonly string[] Formats =
        ["sfz", "decentsampler", "exs24", "sf2", "sxt", "nki", "bitwig", "mpc"];

    private static readonly Regex MissingSample = new(
        @"(?im)^.*?(?:Sample file does not exist|Could not find sample|Sample not found)\s*:?\s*(.+?)\s*$",
        RegexOptions.Compiled
    );

    public static string GroupId(Sample s) =>
        Util.Id(s.Library + "\n" + Instruments.Scope(s.Relative) + "\n" + s.Stem);

    public static string Generated(string home, bool explicitHome) =>
        explicitHome
            ? Path.Combine(home, "generated")
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SampleLib",
                "Generated"
            );

    private static string Normal(string path) =>
        OperatingSystem.IsLinux() ? Path.GetFullPath(path) : Path.GetFullPath(path).ToLowerInvariant();

    // Resolves audio paths named by a patch back to catalogue samples.
    private sealed class Audio
    {
        private readonly Dictionary<string, Sample> byPath = new();
        private readonly Dictionary<string, List<Sample>> byName = new(StringComparer.OrdinalIgnoreCase);

        // Converters may replace characters such as '&' in the files they write.
        public static string Loose(string name) =>
            Util.Slug(Path.GetFileNameWithoutExtension(name)) + Path.GetExtension(name).ToLowerInvariant();

        public Audio(IEnumerable<Sample> samples)
        {
            foreach (var s in samples.Where(s => s.Kind == "audio" && s.Resolved != null))
            {
                byPath[Normal(s.Resolved!)] = s;
                foreach (var name in new[] { Path.GetFileName(s.Resolved!), Loose(Path.GetFileName(s.Resolved!)) }.Distinct())
                {
                    if (!byName.TryGetValue(name, out var list))
                        byName[name] = list = [];
                    list.Add(s);
                }
            }
        }

        public Sample? Exact(string path) => byPath.GetValueOrDefault(Normal(path));

        // Same file name, preferring the sample nearest to the patch in its library.
        public Sample? Named(string name, Sample patch)
        {
            if (!byName.TryGetValue(name, out var list) && !byName.TryGetValue(Loose(name), out list))
                return null;

            return list
                .Where(s => s.Library == patch.Library)
                .OrderByDescending(s => Common(s.Relative, patch.Relative))
                .ThenBy(s => s.Relative, StringComparer.Ordinal)
                .FirstOrDefault();

            static int Common(string a, string b)
            {
                var x = a.Split('/');
                var y = b.Split('/');
                int n = 0;
                while (n < x.Length - 1 && n < y.Length - 1 && x[n] == y[n])
                    n++;
                return n;
            }
        }
    }

    private static PatchMap Zones(
        List<Sfz.Parsed> parsed,
        List<string> notes,
        string format,
        Sample patch,
        Func<string, (Sample? Sample, string? Path)> locate
    )
    {
        if (parsed.Count > MaxZones)
            return Failed($"{parsed.Count} zones (more than {MaxZones})", format, patch);

        var zones = new List<Zone>();
        foreach (var p in parsed)
        {
            var (sample, path) = locate(p.Path);
            if (sample == null && path == null)
                return Failed("missing sample " + Path.GetFileName(p.Path), format, patch);

            zones.Add(new(sample?.Id, sample == null ? path : null, p.Root, p.Low, p.High, p.LowVelocity, p.HighVelocity));
        }

        return new("ready", null, format, patch.Relative, zones, notes);
    }

    private static PatchMap Failed(string reason, string? format, Sample? patch) =>
        new("failed", reason, format, patch?.Relative, [], []);

    public static PrepareResult Prepare(
        Catalog catalog,
        Settings settings,
        List<Sample> rows,
        string generated,
        bool force
    )
    {
        var audio = new Audio(rows);
        var converter = Conversion.ResolveConverter(settings.Converter);
        var existing = catalog.PatchMaps();
        var groups = rows.Where(s => s.Kind == "patch").GroupBy(GroupId).ToList();
        foreach (var stale in existing.Keys.Except(groups.Select(g => g.Key)))
            catalog.RemovePatchMap(stale);
        var pending = new Dictionary<string, (List<Sample> Patches, string Signature)>();
        var results = new Dictionary<string, PatchMap>();
        int unchanged = 0,
            offline = 0;

        foreach (var g in groups)
        {
            var patches = g.ToList();
            if (patches.All(p => p.Resolved == null))
            {
                offline++;
                continue;
            }

            var signature = Util.Id(
                JsonSerializer.Serialize(
                    new
                    {
                        Version,
                        Converter = converter,
                        Files = patches.OrderBy(p => p.Id).Select(p => new { p.Id, p.Size, p.Modified, Online = p.Resolved != null }),
                    }
                )
            );
            if (!force && existing.TryGetValue(g.Key, out var known) && known.Signature == signature)
            {
                unchanged++;
                continue;
            }

            pending[g.Key] = (patches, signature);
        }

        foreach (var format in Formats)
        {
            var batch = pending
                .Where(p => !results.TryGetValue(p.Key, out var r) || !r.Ready)
                .SelectMany(p => p.Value.Patches
                    .Where(x => x.Resolved != null && Metadata.PatchFormats.GetValueOrDefault(Path.GetExtension(x.Relative)) == format)
                    .Select(x => (Group: p.Key, Patch: x)))
                .ToList();
            if (batch.Count == 0)
                continue;

            if (format == "sfz")
            {
                foreach (var (group, patch) in batch)
                    results[group] = ReadSfz(patch, format, audio, null);
                continue;
            }

            if (converter == null)
            {
                foreach (var (group, patch) in batch)
                    if (!results.ContainsKey(group))
                        results[group] = Failed("converter not found", format, patch);
                continue;
            }

            // ConvertWithMoss works per folder; convert each folder of this format once, then
            // once more with any samples it could not find linked beside the patches.
            foreach (var folder in batch.GroupBy(x => Path.GetDirectoryName(x.Patch.Resolved!)!))
            {
                Console.Error.WriteLine($"Preparing {folder.Count()} {format} patches in {folder.Key}");
                var outcome = ConvertFolder(converter, format, folder.Key, folder.Select(x => x.Patch).ToList(), audio, generated);
                foreach (var (group, patch) in folder)
                    if (!results.TryGetValue(group, out var previous) || !previous.Ready)
                        results[group] = outcome[patch.Id];
            }
        }

        int ready = 0,
            failed = 0;
        foreach (var (group, (patches, signature)) in pending)
        {
            var map = results.GetValueOrDefault(group) ?? Failed("no supported format", null, patches[0]);
            catalog.PatchMap(group, signature, map);
            if (map.Ready)
                ready++;
            else
                failed++;
        }

        return new(ready, failed, unchanged, offline);
    }

    private static PatchMap ReadSfz(Sample patch, string format, Audio audio, Dictionary<string, string>? staged)
    {
        try
        {
            var (parsed, notes) = Sfz.Read(patch.Resolved!);
            return Zones(parsed, notes, format, patch, path =>
            {
                if (staged != null && (staged.TryGetValue(Path.GetFileName(path), out var original) || staged.TryGetValue(Audio.Loose(Path.GetFileName(path)), out original)))
                    path = original;
                if (audio.Exact(path) is { } exact)
                    return (exact, null);
                if (staged != null && audio.Named(Path.GetFileName(path), patch) is { } named)
                    return (named, null);
                return File.Exists(path) ? (null, path) : (null, null);
            });
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return Failed(ex.Message, format, patch);
        }
    }

    private static Dictionary<string, PatchMap> ConvertFolder(
        string converter,
        string format,
        string folder,
        List<Sample> patches,
        Audio audio,
        string generated
    )
    {
        var result = patches.ToDictionary(p => p.Id, p => Failed("converter produced no SFZ", format, p));
        var temp = Path.Combine(Path.GetTempPath(), "samplib-" + Guid.NewGuid().ToString("N"));

        try
        {
            var first = Path.Combine(temp, "first");
            var (logs, sfz) = Run(converter, format, folder, first);
            var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in MissingSample.Matches(logs))
                missing.Add(Path.GetFileName(m.Groups[1].Value.Trim().Trim('\'', '"')));

            // A folder run that reports missing samples may still write SFZ files with zones
            // left out, so its output is trusted only when nothing was missing.
            if (missing.Count == 0)
                Take(patches, sfz, null, first);

            var retry = patches.Where(p => !result[p.Id].Ready).ToList();
            if (retry.Count > 0 && missing.Count > 0)
            {
                // Link the patches and the samples they name into one folder the converter can
                // read, then convert one patch at a time so missing audio is attributed exactly.
                var stage = Path.Combine(temp, "stage");
                Directory.CreateDirectory(stage);
                var staged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in retry)
                    Link(p.Resolved!, Path.Combine(stage, Path.GetFileName(p.Resolved!)));
                foreach (var name in missing)
                    if (audio.Named(name, retry[0]) is { Resolved: { } source } && !staged.ContainsKey(name))
                    {
                        Link(source, Path.Combine(stage, name));
                        staged[name] = source;
                        staged[Audio.Loose(name)] = source;
                    }

                for (int i = 0; i < retry.Count; i++)
                {
                    var p = retry[i];
                    var output = Path.Combine(temp, "patch" + i);
                    var (patchLogs, made) = Run(converter, format, Path.Combine(stage, Path.GetFileName(p.Resolved!)), output);
                    var lost = MissingSample.Matches(patchLogs).Select(m => Path.GetFileName(m.Groups[1].Value.Trim().Trim('\'', '"'))).Distinct().ToList();
                    if (lost.Count > 0)
                        result[p.Id] = Failed("missing sample " + lost[0] + (lost.Count > 1 ? $" and {lost.Count - 1} more" : ""), format, p);
                    else
                    {
                        Take([p], made, staged, output);
                        if (!result[p.Id].Ready && result[p.Id].Reason == "converter produced no SFZ")
                            result[p.Id] = Failed(Summary(patchLogs) ?? "converter produced no SFZ", format, p);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            foreach (var p in patches.Where(p => !result[p.Id].Ready))
                result[p.Id] = Failed(ex.Message, format, p);
        }
        finally
        {
            if (Directory.Exists(temp))
                Directory.Delete(temp, true);
        }

        return result;

        void Take(List<Sample> wanted, string[] outputs, Dictionary<string, string>? staged, string root)
        {
            foreach (var patch in wanted)
            {
                var stem = Util.Slug(Path.GetFileNameWithoutExtension(patch.Relative));
                var matches = outputs.Where(o => Util.Slug(Path.GetFileNameWithoutExtension(o)) == stem).ToList();
                if (matches.Count != 1)
                    continue;

                var map = ReadSfz(patch with { Resolved = matches[0] }, format, audio, staged ?? new());
                if (map.Ready && map.Zones.Any(z => z.Path != null))
                {
                    // Some audio exists only as converter output: keep it in the generated folder.
                    var target = Path.Combine(generated, Util.Id(folder + "\n" + format)[..16]);
                    Copy(root, target);
                    map = map with
                    {
                        Zones = map.Zones.Select(z => z.Path == null ? z : z with { Path = Path.Combine(target, Path.GetRelativePath(root, z.Path)) }).ToList(),
                        Notes = [.. map.Notes, "Uses audio generated from the patch"],
                    };
                }
                result[patch.Id] = map with { Source = patch.Relative };
            }
        }
    }

    private static string? Summary(string logs) =>
        logs.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.StartsWith("Finished") && !l.StartsWith("Looking for sample"));

    private static void Link(string source, string target)
    {
        try
        {
            File.CreateSymbolicLink(target, source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            File.Copy(source, target);
        }
    }

    private static void Copy(string source, string target)
    {
        foreach (var file in Util.Walk(source))
        {
            var dest = Path.Combine(target, Path.GetRelativePath(source, file));
            if (File.Exists(dest))
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }
    }

    private static (string Logs, string[] Sfz) Run(string converter, string format, string source, string output)
    {
        Directory.CreateDirectory(output);
        var psi = new ProcessStartInfo(converter)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in new[] { "-s", format, "-d", "sfz", source, output })
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi) ?? throw new IOException("Failed to start converter");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(10)))
        {
            process.Kill(true);
            throw new IOException("Converter timed out");
        }

        return (stdout.Result + "\n" + stderr.Result, Directory.GetFiles(output, "*.sfz", SearchOption.AllDirectories));
    }

    // Regions for a ready patch, resolved on this machine.
    public static List<Region> Regions(PatchMap map, IReadOnlyDictionary<string, Sample> samples)
    {
        var regions = new List<Region>();
        foreach (var z in map.Zones)
        {
            var path = z.SampleId != null ? samples.GetValueOrDefault(z.SampleId)?.Resolved : z.Path;
            if (path == null || !File.Exists(path))
                throw new IOException("Some samples are offline. Restore them before building.");
            regions.Add(new(path, z.Root, z.Low, z.High, z.LowVelocity, z.HighVelocity));
        }
        return regions;
    }

    public static bool Layered(IReadOnlyList<Region> regions)
    {
        for (int i = 0; i < regions.Count; i++)
            for (int k = i + 1; k < regions.Count; k++)
            {
                var a = regions[i];
                var b = regions[k];
                if (a.Low <= b.High && b.Low <= a.High && a.LowVelocity <= b.HighVelocity && b.LowVelocity <= a.HighVelocity)
                    return true;
            }
        return false;
    }
}
