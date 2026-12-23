using System.Text;
using System.Text.RegularExpressions;

namespace SampleLib;

public static class Metadata
{
    public static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav",
        ".wave",
        ".aif",
        ".aiff",
        ".flac",
        ".ogg",
        ".mp3",
        ".ncw",
        ".caf",
    };
    public static readonly Dictionary<string, string> PatchFormats = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        [".sfz"] = "sfz",
        [".nki"] = "nki",
        [".nkm"] = "nki",
        [".exs"] = "exs24",
        [".dspreset"] = "decentsampler",
        [".sf2"] = "sf2",
        [".multisample"] = "bitwig",
        [".sxt"] = "sxt",
        [".xpm"] = "mpc",
        [".fxp"] = "unsupported",
        [".vstpreset"] = "unsupported",
        [".hsb"] = "unsupported",
        [".halion"] = "unsupported",
    };
    private static readonly Regex NotePattern = new(
        @"(?<![A-Za-z0-9])([A-Ga-g])([#♯b♭]?)(-?\d)(?![A-Za-z0-9])",
        RegexOptions.Compiled
    );
    private static readonly Regex BpmPattern = new(
        @"(?i)(?<!\d)(\d{2,3}(?:\.\d+)?)\s*bpm(?![A-Za-z0-9])|(?<![A-Za-z0-9])bpm[ _-]*(\d{2,3}(?:\.\d+)?)",
        RegexOptions.Compiled
    );
    private static readonly Regex VelPattern = new(
        @"(?i)(?<![a-z0-9])(?:vel(?:ocity)?|v)[ _-]*(\d{1,3})(?!\d)",
        RegexOptions.Compiled
    );
    private static readonly Regex RRPattern = new(
        @"(?i)(?<![a-z0-9])(?:rr|round[ _-]?robin)[ _-]*(\d{1,3})(?!\d)",
        RegexOptions.Compiled
    );
    private static readonly Regex KeyPattern = new(
        @"(?i)(?<![a-z0-9])([A-G][#b]?)[ _-]*(min(?:or)?|maj(?:or)?|m)(?![a-z0-9])",
        RegexOptions.Compiled
    );
    private static readonly Regex ShotPattern = new(
        @"(?i)\b(?:one[ _-]?shots?|single[ _-]?(?:hits?|notes?)|multisamples?)\b",
        RegexOptions.Compiled
    );
    private static readonly Regex LoopPattern = new(
        @"(?i)\b(?:loops?|phrases?)\b",
        RegexOptions.Compiled
    );
    private static readonly string[] Instruments =
    [
        "flute",
        "piano",
        "bass",
        "kick",
        "snare",
        "hihat",
        "hi hat",
        "hat",
        "clap",
        "cymbal",
        "percussion",
        "drum",
        "pad",
        "lead",
        "synth",
        "guitar",
        "strings",
        "violin",
        "cello",
        "brass",
        "trumpet",
        "sax",
        "vocal",
        "organ",
        "keys",
        "pluck",
        "fx",
    ];

    public static int? Note(string value, int middleC)
    {
        var m = NotePattern.Match(value);
        if (!m.Success)
            return null;

        int n = "C D EF G A B".IndexOf(char.ToUpperInvariant(m.Groups[1].Value[0]));

        n += m.Groups[2].Value switch
        {
            "#" or "♯" => 1,
            "b" or "♭" => -1,
            _ => 0,
        };

        int midi = 60 + (int.Parse(m.Groups[3].Value) - middleC) * 12 + n;

        return midi is >= 0 and <= 127 ? midi : null;
    }

    public static int? Number(Regex rx, string name) =>
        rx.Match(name) is { Success: true } m && int.TryParse(m.Groups[1].Value, out int n)
            ? n
            : null;

    public static Sample Describe(
        string library,
        string relative,
        string absolute,
        Settings settings,
        bool headers
    )
    {
        var f = new FileInfo(absolute);
        var ext = f.Extension;
        var stem = Path.GetFileNameWithoutExtension(f.Name);
        var tokens = Util.Tokenize(relative);
        var audio =
            headers
            && (
                ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".wave", StringComparison.OrdinalIgnoreCase)
            )
                ? Wave.Read(absolute)
                : new AudioInfo();
        var evidence = new List<string>();
        var isPatch = PatchFormats.ContainsKey(ext);
        var combined = tokens + " " + (audio.Embedded ?? "");
        var type = "unknown";
        double confidence = 0;

        if (isPatch)
        {
            type = "patch";
            confidence = 1;
        }
        else
        {
            var components = new[]
            {
                Util.Tokenize(stem),
                Util.Tokenize(audio.Embedded ?? ""),
            }.Concat(Util.Parent(relative).Split('/').Reverse().Select(Util.Tokenize));

            foreach (var component in components)
            {
                bool shot = ShotPattern.IsMatch(component),
                    loop = LoopPattern.IsMatch(component);
                if (!shot && !loop)
                    continue;

                if (shot == loop)
                {
                    evidence.Add("conflicting classification tokens");
                    break;
                }

                type = shot ? "oneshot" : "loop";
                confidence = shot ? .95 : .92;
                evidence.Add("classification token: " + component);
                break;
            }
        }

        int? pitch = Note(stem, settings.MiddleCOctave);
        if (pitch != null)
            evidence.Add("filename note");

        if (audio.Root != null)
        {
            pitch = audio.Root;
            evidence.Add("WAV root");
        }

        var bpmMatch = BpmPattern.Match(stem);
        double? bpm =
            bpmMatch.Success
            && double.TryParse(
                bpmMatch.Groups[1].Success ? bpmMatch.Groups[1].Value : bpmMatch.Groups[2].Value,
                System.Globalization.CultureInfo.InvariantCulture,
                out var b
            )
                ? b
                : null;
        if (bpm is < 20 or > 400)
            bpm = null;

        var keyMatch = KeyPattern.Match(stem);
        string? key = keyMatch.Success
            ? keyMatch.Groups[1].Value
                + (
                    keyMatch.Groups[2].Value.StartsWith("maj", StringComparison.OrdinalIgnoreCase)
                        ? " major"
                        : " minor"
                )
            : null;
        int? vel = Number(VelPattern, stem),
            rr = Number(RRPattern, stem);
        string group = isPatch
            ? Util.Slug(stem)
            : Util.Slug(
                RRPattern.Replace(VelPattern.Replace(NotePattern.Replace(stem, " "), " "), " ")
            );
        var instrument = Instruments.FirstOrDefault(x =>
            Regex.IsMatch(combined, @"(?i)\b" + Regex.Escape(x) + @"\b")
        ) ?? "";
        var tags = combined;
        string name = Util.Tokenize(stem);

        foreach (var rule in settings.Rules)
        {
            var rx = new Regex(
                rule.Pattern,
                RegexOptions.IgnoreCase,
                TimeSpan.FromMilliseconds(150)
            );
            if (!rx.IsMatch(relative + " " + audio.Embedded))
                continue;

            if (rule.Type != null && !isPatch)
            {
                type = rule.Type;
                confidence = 1;
            }

            if (rule.Instrument != null)
                instrument = rule.Instrument;
            if (rule.Tag != null)
                tags += " " + rule.Tag;
            if (rule.Rename != null)
                name = rx.Replace(stem, rule.Rename);
            if (rule.Group != null)
                group = Util.Slug(rule.Group);

            evidence.Add("rule: " + rule.Pattern);
        }

        return new Sample(
            Util.Id(library + "\n" + relative),
            library,
            relative,
            name,
            isPatch ? "patch" : "audio",
            f.Length,
            f.LastWriteTimeUtc.Ticks,
            type,
            instrument,
            tags,
            pitch,
            bpm,
            key,
            vel,
            rr,
            group,
            confidence,
            string.Join("; ", evidence),
            audio,
            absolute
        );
    }
}

public static class Wave
{
    public static AudioInfo Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var r = new BinaryReader(stream, Encoding.ASCII);

            string Four() => Encoding.ASCII.GetString(r.ReadBytes(4));

            if (Four() != "RIFF")
                return new();

            r.ReadUInt32();

            if (Four() != "WAVE")
                return new();

            int? channels = null,
                rate = null,
                bits = null,
                root = null;
            uint? bytesPerSecond = null;
            long? data = null,
                ls = null,
                le = null;
            var tags = new List<string>();

            while (stream.Position + 8 <= stream.Length)
            {
                string type = Four();
                uint size = r.ReadUInt32();
                long start = stream.Position;
                if (start + size > stream.Length)
                    break;

                if (type == "fmt " && size >= 16)
                {
                    r.ReadUInt16();
                    channels = r.ReadUInt16();
                    rate = (int)r.ReadUInt32();
                    bytesPerSecond = r.ReadUInt32();
                    r.ReadUInt16();
                    bits = r.ReadUInt16();
                }
                else if (type == "data")
                    data = size;
                else if (type == "smpl" && size >= 36)
                {
                    r.ReadUInt32();
                    r.ReadUInt32();
                    r.ReadUInt32();
                    uint note = r.ReadUInt32();
                    if (note <= 127)
                        root = (int)note;

                    r.ReadUInt32();
                    r.ReadUInt32();
                    r.ReadUInt32();
                    uint loops = r.ReadUInt32();
                    r.ReadUInt32();

                    if (loops > 0 && size >= 60)
                    {
                        r.ReadUInt32();
                        uint loopType = r.ReadUInt32();
                        uint a = r.ReadUInt32(),
                            b = r.ReadUInt32();
                        if (loopType == 0 && b > a)
                        {
                            ls = a;
                            le = b;
                        }
                    }
                }
                else if (type == "inst" && size >= 7)
                {
                    byte note = r.ReadByte();
                    if (note <= 127)
                        root = note;
                }
                else if (
                    (
                        type == "LIST"
                        || type == "bext"
                        || type == "iXML"
                        || type == "id3 "
                        || type == "ID3 "
                    )
                    && size <= 1024 * 1024
                )
                    tags.Add(
                        Regex.Replace(
                            Encoding.UTF8.GetString(r.ReadBytes((int)size)),
                            @"[^\p{L}\p{N}#_ -]+",
                            " "
                        )
                    );

                stream.Position = Math.Min(stream.Length, start + size + (size % 2));
            }

            return new(
                data.HasValue && bytesPerSecond > 0
                    ? (double)data.Value / bytesPerSecond.Value
                    : null,
                rate,
                channels,
                bits,
                root,
                ls,
                le,
                string.Join(" ", tags),
                ls != null
            );
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Metadata {path}: {ex.Message}");
            return new();
        }
    }
}
