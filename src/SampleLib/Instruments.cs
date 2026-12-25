using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SampleLib;

public static class Instruments
{
    private static readonly HashSet<string> FormatFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "kontakt",
        "nki",
        "exs",
        "exs24",
        "halion",
        "sfz",
        "soundfont",
        "sf2",
        "decentsampler",
        "samples",
        "wav",
        "wavs",
        "patches",
        "presets",
        "sampler",
        "sampler patches",
        "multisamples",
    };

    private static string Scope(string path) =>
        string.Join("/", Util.Parent(path).Split('/').Where(x => !FormatFolders.Contains(x)));

    public static List<Candidate> Discover(IEnumerable<Sample> samples)
    {
        var rows = samples.ToList();
        var groups = rows.GroupBy(s => (s.Library, Scope(s.Relative), Stem: s.Stem));
        var result = new List<Candidate>();

        foreach (var group in groups)
        {
            var audio = group
                .Where(x => x.Kind == "audio" && x.Type != "loop")
                .OrderBy(x => x.Relative, StringComparer.Ordinal)
                .ToList();
            var patches = group.Where(x => x.Kind == "patch").OrderBy(x => Priority(x)).ToList();
            var notes = audio.Where(x => x.Note != null).Select(x => x.Note).Distinct().Count();
            if (patches.Count == 0 && (audio.Count < 2 || notes < 2))
                continue;

            if (
                patches
                    .GroupBy(p => Path.GetExtension(p.Relative), StringComparer.OrdinalIgnoreCase)
                    .Any(g => g.Count() > 1)
            )
            {
                foreach (var patch in patches)
                    result.Add(
                        new(
                            Util.Id("patch:" + patch.Id),
                            Path.GetFileNameWithoutExtension(patch.Relative),
                            patch.Library,
                            "patch",
                            "low",
                            [],
                            [patch]
                        )
                    );

                if (audio.Count < 2 || notes < 2)
                    continue;

                patches = [];
            }

            var name =
                patches.Count > 0
                    ? Path.GetFileNameWithoutExtension(patches[0].Relative)
                    : group.Key.Stem.Replace('-', ' ');
            var id = Util.Id(group.Key.Library + "\n" + group.Key.Item2 + "\n" + group.Key.Stem);

            result.Add(
                new(
                    id,
                    name,
                    group.Key.Library,
                    patches.Count > 0 ? "patch" : "pitched",
                    patches.Count > 0 || notes >= 3 ? "high" : "medium",
                    audio,
                    patches
                )
            );
        }

        // Unpitched, explicitly classified one-shots: offer a bank, not a pitched instrument.
        foreach (
            var group in rows.Where(x => x.Kind == "audio" && x.Type == "oneshot" && x.Note == null)
                .GroupBy(x => (x.Library, Parent: Util.Parent(x.Relative)))
        )
        {
            var items = group.OrderBy(s => s.Relative, StringComparer.Ordinal).ToList();
            if (items.Count < 2)
                continue;

            var name = group.Key.Parent.Split('/').LastOrDefault() ?? "One-shots";

            result.Add(
                new(
                    Util.Id(group.Key.Library + "\n" + group.Key.Parent + "\nkit"),
                    name,
                    group.Key.Library,
                    "kit",
                    "medium",
                    items,
                    []
                )
            );
        }

        return result.OrderBy(x => x.Library).ThenBy(x => x.Name).ToList();
    }

    public static int Priority(Sample s) =>
        Path.GetExtension(s.Relative).ToLowerInvariant() switch
        {
            ".sfz" => 0,
            ".nki" => 1,
            ".exs" => 2,
            ".dspreset" => 3,
            ".sf2" => 4,
            _ => 10,
        };

    public static List<Region> Map(IEnumerable<Sample> input, string mode, int start)
    {
        var samples = input.DistinctBy(x => x.Id).ToList();
        if (samples.Count == 0)
            throw new ArgumentException("No samples selected");
        if (samples.Any(x => x.Resolved == null || !File.Exists(x.Resolved)))
            throw new IOException("Some samples are offline. Restore them before building.");
        if (samples.Any(x => x.Kind != "audio"))
            throw new ArgumentException("Input contains sampler patches");

        if (mode == "auto")
            mode =
                samples.All(x => x.Note != null) ? "pitched"
                : samples.All(x => x.Note == null) ? "kit"
                : throw new ArgumentException(
                    "Mixed known/unknown root notes: select a mapping mode"
                );

        if (mode == "kit")
        {
            if (start < 0 || start + samples.Count > 128)
                throw new ArgumentException("Kit exceeds MIDI range");

            return samples
                .Select((s, i) => new Region(s.Resolved!, start + i, start + i, start + i))
                .ToList();
        }

        if (mode != "pitched")
            throw new ArgumentException("Unknown mapping mode");
        if (samples.Any(x => x.Note is null or < 0 or > 127))
            throw new ArgumentException("Pitched mapping requires valid notes for every sample");

        var groups = samples.GroupBy(x => x.Note!.Value).OrderBy(g => g.Key).ToList();
        var result = new List<Region>();

        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            int low = i == 0 ? 0 : (groups[i - 1].Key + g.Key) / 2 + 1,
                high = i == groups.Count - 1 ? 127 : (g.Key + groups[i + 1].Key) / 2;

            if (g.Any(x => x.Velocity != null) && g.Any(x => x.Velocity == null))
                throw new ArgumentException($"Mixed known/unknown velocity layers at MIDI {g.Key}");

            var layers = g.GroupBy(x => x.Velocity ?? 0).OrderBy(x => x.Key).ToList();

            for (int v = 0; v < layers.Count; v++)
            {
                var layer = layers[v].OrderBy(x => x.RoundRobin).ToList();
                if (
                    layer.Count > 1
                    && (
                        layer.Any(x => x.RoundRobin == null)
                        || layer.Select(x => x.RoundRobin).Distinct().Count() != layer.Count
                    )
                )
                    throw new ArgumentException(
                        $"Ambiguous duplicate samples at MIDI {g.Key}; assign round robin or velocity metadata"
                    );

                for (int j = 0; j < layer.Count; j++)
                {
                    var s = layer[j];
                    int lv = 1 + v * 127 / layers.Count,
                        hv = (v + 1) * 127 / layers.Count;
                    result.Add(
                        new(
                            s.Resolved!,
                            g.Key,
                            low,
                            high,
                            lv,
                            hv,
                            layer.Count > 1 ? j + 1 : null,
                            layer.Count > 1 ? layer.Count : null,
                            s.Audio.LoopStart,
                            s.Audio.LoopEnd
                        )
                    );
                }
            }
        }

        return result;
    }

    public static string Write(
        string name,
        List<Region> regions,
        string output,
        bool portable,
        bool dryRun
    )
    {
        if (regions.Count == 0)
            throw new ArgumentException("No regions");

        string safe = Util.SafeName(name);
        if (safe == "")
            throw new ArgumentException("Instrument name is empty");

        string dir = Path.GetFullPath(output);
        string sfz = Path.Combine(dir, safe + ".sfz");

        if (dryRun)
            return sfz;
        if (File.Exists(sfz))
            throw new IOException("Output already exists: " + sfz);

        Directory.CreateDirectory(dir);

        var created = new List<string>();

        try
        {
            var text = new StringBuilder("// SampleLib generated instrument\n");
            var samples = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var r in regions)
            {
                string path = r.Path;

                if (portable)
                {
                    if (!samples.TryGetValue(r.Path, out path!))
                    {
                        // Stable filename unique for a specific source path; never overwrite different content.
                        string filename =
                            Util.Id(r.Path)[..12]
                            + "_"
                            + Util.SafeName(Path.GetFileNameWithoutExtension(r.Path))
                            + Path.GetExtension(r.Path);

                        path = Path.Combine(dir, safe + " Samples", filename);
                        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

                        using (var src = File.OpenRead(r.Path))
                        using (var dst = new FileStream(path, FileMode.CreateNew))
                        {
                            created.Add(path);
                            src.CopyTo(dst);
                        }

                        samples[r.Path] = path;
                    }
                }

                var rel = Util.Rel(Path.GetRelativePath(dir, path));

                if (Path.IsPathRooted(Path.GetRelativePath(dir, path)))
                    rel = path.Replace('\\', '/');

                if (
                    rel.IndexOfAny(['\r', '\n', '<', '>']) >= 0
                    || rel.Contains("//")
                    || rel.Contains('=')
                )
                    throw new ArgumentException("Path cannot be safely represented in SFZ: " + rel);

                text.AppendLine("<region>");
                text.AppendLine($"sample={rel}");
                text.AppendLine(
                    $"pitch_keycenter={r.Root} lokey={r.Low} hikey={r.High} lovel={r.LowVelocity} hivel={r.HighVelocity}"
                );

                if (r.Sequence != null)
                    text.AppendLine($"seq_length={r.SequenceLength} seq_position={r.Sequence}");
                if (r.LoopStart != null && r.LoopEnd != null)
                    text.AppendLine(
                        $"loop_mode=loop_continuous loop_start={r.LoopStart} loop_end={r.LoopEnd}"
                    );
            }

            var tmp = sfz + "." + Guid.NewGuid().ToString("N") + ".tmp";
            created.Add(tmp);
            File.WriteAllText(tmp, text.ToString(), new UTF8Encoding(false));
            File.Move(tmp, sfz);

            return sfz;
        }
        catch
        {
            foreach (var path in created)
                File.Delete(path);
            throw;
        }
    }
}

public sealed record ConversionResult(
    string Candidate,
    string Status,
    string? Output,
    List<string> Messages
);

public static class Conversion
{
    private const string MacLauncher = "Contents/MacOS/ConvertWithMoss";

    public static string? ResolveConverter(string configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
            return null;

        if (
            OperatingSystem.IsMacOS()
            && configured.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
        )
            configured = Path.Combine(configured, MacLauncher);

        if (Path.IsPathRooted(configured) || Path.GetFileName(configured) != configured)
            return File.Exists(configured) ? Path.GetFullPath(configured) : null;

        foreach (
            var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(
                Path.PathSeparator,
                StringSplitOptions.RemoveEmptyEntries
            )
        )
        {
            var path = Path.Combine(directory, configured);

            if (File.Exists(path))
                return Path.GetFullPath(path);
        }

        if (OperatingSystem.IsMacOS() && configured == "ConvertWithMoss")
        {
            var path = Path.Combine("/Applications/ConvertWithMoss.app", MacLauncher);

            if (File.Exists(path))
                return path;
        }

        return null;
    }

    private static void ValidateConverted(string sfz, string stage)
    {
        var text = File.ReadAllText(sfz);

        // Converter normally emits plain region definitions. Reject constructs not handled here,
        // rather than publishing an apparently successful but broken instrument.
        if (Regex.IsMatch(text, @"(?im)^\s*#include\b"))
            throw new IOException(
                "Converted SFZ includes other definitions; validation is not implemented for these"
            );

        string defaultPath = "";
        var baseDir = Path.GetDirectoryName(sfz)!;
        int count = 0;

        foreach (
            Match m in Regex.Matches(
                text,
                @"(?im)(?:^|(?<=[\s>]))(default_path|sample)\s*=\s*(.+?)(?=\s+[A-Za-z_][A-Za-z0-9_]*\s*=|\r?$|<)"
            )
        )
        {
            var value = m.Groups[2]
                .Value.Trim()
                .Trim('"')
                .Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);

            if (m.Groups[1].Value == "default_path")
            {
                defaultPath = value;
                continue;
            }

            if (value.StartsWith('*'))
            {
                count++;
                continue;
            }

            if (Path.IsPathRooted(value) || Path.IsPathRooted(defaultPath))
                throw new IOException("Converted SFZ contains nonportable absolute sample paths");

            var file = Path.GetFullPath(Path.Combine(baseDir, defaultPath, value));
            var rel = Path.GetRelativePath(stage, file);
            if (
                Path.IsPathRooted(rel)
                || rel == ".."
                || rel.StartsWith(".." + Path.DirectorySeparatorChar)
                || !File.Exists(file)
            )
                throw new IOException(
                    "Converted SFZ sample missing/outside staged library: " + value
                );

            count++;
        }

        if (count == 0)
            throw new IOException("Converted SFZ has no validated sample references");
    }

    public static async Task<ConversionResult> Run(
        Candidate candidate,
        Settings settings,
        Catalog catalog,
        string output,
        bool dry,
        bool fallback,
        bool portable
    )
    {
        var messages = new List<string>();

        // Do not equate same-named patches across separate scopes or skip different mappings by sample list alone.
        var fingerprint = Util.Id(
            JsonSerializer.Serialize(
                new
                {
                    candidate.Id,
                    output = Path.GetFullPath(output),
                    portable,
                    fallback,
                    settings.Converter,
                    Version = 1,
                    Files = candidate
                        .Patches.Concat(candidate.Samples)
                        .Select(s => new
                        {
                            s.Id,
                            s.Size,
                            s.Modified,
                            s.Note,
                            s.Velocity,
                            s.RoundRobin,
                            s.Audio.LoopStart,
                            s.Audio.LoopEnd,
                            s.Resolved,
                            Current = s.Resolved != null && File.Exists(s.Resolved)
                                ? new FileInfo(s.Resolved).LastWriteTimeUtc.Ticks
                                : 0,
                        }),
                },
                Util.Json
            )
        );

        var previous = catalog.Converted(fingerprint);
        if (previous != null && File.Exists(previous))
            return new(
                candidate.Id,
                "skipped",
                previous,
                ["Previously converted (same indexed inputs/options)"]
            );

        var folder = Path.Combine(output, Util.SafeName(candidate.Name) + "-" + candidate.Id[..10]);

        if (dry)
            return new(
                candidate.Id,
                "planned",
                folder,
                candidate
                    .Patches.Select(p =>
                        Metadata.PatchFormats.GetValueOrDefault(Path.GetExtension(p.Relative))
                        + ": "
                        + p.Relative
                    )
                    .Append("Fallback: " + candidate.Samples.Count + " samples")
                    .ToList()
            );
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            return new(
                candidate.Id,
                "failed",
                null,
                [
                    "Output folder already exists; choose a new output or remove old output explicitly",
                ]
            );

        var converter = ResolveConverter(settings.Converter);

        foreach (var patch in candidate.Patches.OrderBy(Instruments.Priority))
        {
            if (patch.Resolved == null)
            {
                messages.Add("Offline patch: " + patch.Relative);
                continue;
            }

            string format = Metadata.PatchFormats[Path.GetExtension(patch.Relative)];

            if (format == "unsupported")
            {
                messages.Add("Unsupported source format: " + patch.Relative);
                continue;
            }

            if (converter == null)
            {
                messages.Add("Converter not found: " + settings.Converter);
                break;
            }

            var stage = Path.Combine(Path.GetTempPath(), "samplib-" + Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(stage);

            string? publish = null;

            try
            {
                // Converter operates on directories. Preserve original patch context; select only an unambiguous output.
                var psi = new ProcessStartInfo(converter)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };

                foreach (
                    var arg in new[]
                    {
                        "-s",
                        format,
                        "-d",
                        "sfz",
                        Path.GetDirectoryName(patch.Resolved)!,
                        stage,
                    }
                )
                    psi.ArgumentList.Add(arg);

                using var process = Process.Start(psi)
                    ?? throw new IOException("Failed to start converter");
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(30));

                try
                {
                    await process.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    process.Kill(true);
                    await process.WaitForExitAsync();
                    throw new IOException("Converter timed out");
                }

                var logs = (await stdout) + "\n" + (await stderr);
                var files = Directory.GetFiles(stage, "*.sfz", SearchOption.AllDirectories);
                var target = files
                    .Where(p =>
                        Util.Slug(Path.GetFileNameWithoutExtension(p))
                        == Util.Slug(Path.GetFileNameWithoutExtension(patch.Relative))
                    )
                    .ToList();

                // If there is only one patch of this format under the actual input directory, one output is unambiguous.
                if (
                    target.Count == 0
                    && files.Length == 1
                    && Util.Walk(Path.GetDirectoryName(patch.Resolved)!)
                        .Count(p =>
                            Metadata.PatchFormats.GetValueOrDefault(Path.GetExtension(p)) == format
                        ) == 1
                )
                    target.Add(files[0]);

                if (process.ExitCode != 0 || target.Count != 1)
                {
                    messages.Add(
                        $"Converter failed/ambiguous for {patch.Relative} (exit {process.ExitCode}, {target.Count} matching SFZ files). {logs}"
                    );
                    continue;
                }

                var chosen = target[0];

                ValidateConverted(chosen, stage);

                // Keep supporting files and relative structure; suppress unrelated generated patch definitions.
                foreach (var file in files.Where(p => p != chosen))
                    File.Delete(file);

                Directory.CreateDirectory(output);
                publish = Path.Combine(output, ".samplib-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(publish);

                foreach (var file in Util.Walk(stage))
                {
                    var dest = Path.Combine(publish, Path.GetRelativePath(stage, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(file, dest, false);
                }

                var result = Path.Combine(folder, Path.GetRelativePath(stage, chosen));

                File.WriteAllText(Path.Combine(publish, "conversion.log"), logs);

                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                    Directory.Delete(folder);

                Directory.Move(publish, folder);
                catalog.Converted(fingerprint, result);
                messages.Add("Converted original patch: " + patch.Relative);

                return new(candidate.Id, "converted", result, messages);
            }
            catch (Exception ex)
                when (ex
                        is IOException
                            or UnauthorizedAccessException
                            or System.ComponentModel.Win32Exception
                )
            {
                messages.Add(patch.Relative + ": " + ex.Message);
            }
            finally
            {
                Directory.Delete(stage, true);
                if (publish != null && Directory.Exists(publish))
                    Directory.Delete(publish, true);
            }
        }

        if (fallback)
        {
            try
            {
                var mode = candidate.Mode == "kit" ? "kit" : "pitched";
                var regions = Instruments.Map(candidate.Samples, mode, 36);
                var sfz = Instruments.Write(candidate.Name, regions, folder, portable, false);

                catalog.Converted(fingerprint, sfz);
                messages.Add(
                    "Built new mapping from WAV metadata; original patch features not preserved"
                );

                return new(candidate.Id, "built", sfz, messages);
            }
            catch (Exception ex)
                when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                messages.Add("Fallback: " + ex.Message);
            }
        }

        return new(candidate.Id, "failed", null, messages);
    }
}
