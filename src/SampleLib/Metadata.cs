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
        @"(?i)\b(?:one[ _-]?shots?|single[ _-]?(?:hits?|notes?|sounds?|shots?|samples?)|multisamples?)\b",
        RegexOptions.Compiled
    );
    private static readonly Regex LoopPattern = new(
        @"(?i)\b(?:loops?|phrases?)\b",
        RegexOptions.Compiled
    );
    // Canonical instrument names, most specific first. The first canonical name
    // matched in the nearest component (file name, embedded text, then folders
    // from the nearest outwards) wins, so "Bass Drum" is a kick, not a bass.
    private static readonly (string Name, Regex Pattern)[] Instruments = new (string, string)[]
        {
            ("kick", @"kicks?|kick ?drums?|bass ?drums?|bd"),
            ("snare", @"snares?|sd"),
            ("clap", @"claps?|hand ?claps?|snaps?"),
            ("hat", @"hi ?hats?|hihats?|hats?|hh"),
            ("cymbal", @"cymbals?|crash(?:es)?|rides?|splash(?:es)?"),
            ("tom", @"toms?"),
            ("percussion", @"perc(?:ussion)?s?|shakers?|congas?|bongos?|tambourines?|cowbells?|rims?|rimshots?|claves?|woodblocks?|triangles?"),
            ("drum", @"drums?|drum ?loops?|breaks?|breakbeats?"),
            ("bass", @"bass(?:es)?|basslines?|sub ?bass|808s?"),
            ("piano", @"pianos?|rhodes|wurli(?:tzer)?"),
            ("organ", @"organs?"),
            ("keys", @"keys"),
            ("pad", @"pads?"),
            ("lead", @"leads?"),
            ("pluck", @"plucks?"),
            ("synth", @"synths?|stabs?|chords?|arps?"),
            ("guitar", @"guitars?|gtr"),
            ("violin", @"violins?"),
            ("cello", @"cellos?"),
            ("strings", @"strings?|violas?|orchestra(?:l)?"),
            ("trumpet", @"trumpets?"),
            ("sax", @"sax(?:ophones?)?"),
            ("flute", @"flutes?"),
            ("brass", @"brass|horns?|trombones?"),
            ("vocal", @"vocals?|vox|voices?|choirs?"),
            ("fx", @"fx|sfx|risers?|impacts?|sweeps?|noises?"),
        }
        .Select(x =>
            (x.Item1, new Regex(@"(?i)(?<![a-z0-9])(?:" + x.Item2 + @")(?![a-z0-9])", RegexOptions.Compiled))
        )
        .ToArray();

    // Unpitched hits: a WAV root on these is usually a tool default (often 60), not a pitch.
    public static bool IsUnpitched(string instrument) => Unpitched.Contains(instrument);

    private static readonly HashSet<string> Unpitched =
    [
        "kick", "snare", "clap", "hat", "cymbal", "tom", "percussion", "drum",
    ];
    private static readonly Regex BareTempoPattern = new(
        @"(?<![A-Za-z0-9.])(\d{2,3})(?![A-Za-z0-9.])",
        RegexOptions.Compiled
    );
    private static readonly Regex EmbeddedTempoPattern = new(
        @"(?i)\btempo\s*[:=]?\s*(\d{2,3}(?:\.\d+)?)\b",
        RegexOptions.Compiled
    );

    public static string Instrument(IEnumerable<string> components) =>
        components
            .Select(c => Instruments.FirstOrDefault(x => x.Pattern.IsMatch(c)).Name)
            .FirstOrDefault(x => x != null) ?? "";

    // True when the duration is a whole number of beats (at least two) at this tempo.
    static bool FitsBeats(double bpm, double? duration) =>
        duration is > 0
        && duration.Value * bpm / 60 is var beats
        && beats >= 1.9
        && Math.Abs(beats - Math.Round(beats)) <= Math.Max(0.03, beats * 0.004);

    // Tempo sources in order of trust: "120bpm" in the name or folder, the ACID chunk,
    // a bare number in the name that fits the duration (or any 60-200 number on a
    // loop), then a "Tempo 120" label in embedded text that fits the duration.
    public static (double? Bpm, string? Evidence) Tempo(
        string stem,
        IEnumerable<string> folders,
        AudioInfo audio,
        string type
    )
    {
        foreach (var text in folders.Prepend(stem))
            if (BpmPattern.Match(text) is { Success: true } m && Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) is { } explicitBpm)
                return (explicitBpm, text == stem ? "filename tempo" : "folder tempo");

        // Exporters often leave the ACID tempo at a default such as 120 while the beat count is
        // right: a 16-beat loop of 8.89 s is 108 BPM whatever the chunk says. Trust the tempo
        // only when it agrees with beats and length.
        double? fromBeats = audio.AcidBeats is > 0 && audio.Duration is > 0 ? audio.AcidBeats.Value * 60 / audio.Duration.Value : null;
        if (audio.AcidTempo is { } acid && audio.AcidOneShot != true && Valid(acid) is { } acidBpm
            && (fromBeats is not { } counted || Math.Abs(acidBpm - counted) <= counted * 0.015))
            return (acidBpm, "ACID tempo");

        if (type == "oneshot")
            return (null, null);

        var bare = BareTempoPattern.Matches(stem).Select(m => Parse(m.Groups[1].Value)).OfType<double>().Where(x => x is >= 60 and <= 200).ToList();
        if (bare.FirstOrDefault(x => FitsBeats(x, audio.Duration)) is var fit and > 0)
            return (fit, "filename number fits duration");
        if (type == "loop" && bare.Count == 1)
            return (bare[0], "filename number on loop");

        if (EmbeddedTempoPattern.Match(audio.Embedded ?? "") is { Success: true } e && Parse(e.Groups[1].Value) is { } embedded && FitsBeats(embedded, audio.Duration))
            return (embedded, "embedded tempo fits duration");

        if (audio.AcidOneShot != true && fromBeats is { } beatsTempo && Valid(Math.Abs(beatsTempo - Math.Round(beatsTempo)) < 0.05 ? Math.Round(beatsTempo) : beatsTempo) is { } counted2)
            return (counted2, "ACID beat count and length");

        return (null, null);

        static double? Parse(string value) =>
            double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var b) ? Valid(b) : null;
        static double? Valid(double b) => b is >= 20 and <= 400 ? Math.Round(b, 3) : null;
    }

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

        var folders = Util.Parent(relative).Split('/').Reverse().Select(Util.Tokenize).ToList();
        var instrument = Instrument(
            new[] { Util.Tokenize(stem), Util.Tokenize(audio.Embedded ?? "") }.Concat(folders)
        );

        if (!isPatch && type == "unknown")
        {
            if (audio.AcidOneShot == true)
            {
                type = "oneshot";
                confidence = .9;
                evidence.Add("ACID one-shot flag");
            }
            else if (audio.AcidBeats is > 0)
            {
                type = "loop";
                confidence = .85;
                evidence.Add("ACID beat count");
            }
            else if (Unpitched.Contains(instrument) && instrument != "drum" && audio.Duration is null or <= 2.5)
            {
                // Named drum hits; duration only guards against long recordings.
                type = "oneshot";
                confidence = .6;
                evidence.Add("drum hit name: " + instrument);
            }
        }

        int? pitch = Note(stem, settings.MiddleCOctave);
        if (pitch != null)
            evidence.Add("filename note");

        if (audio.Root != null && Unpitched.Contains(instrument))
            evidence.Add("WAV root ignored for unpitched " + instrument);
        else if (audio.Root != null)
        {
            pitch = audio.Root;
            evidence.Add("WAV root");
        }

        // Last resort for tonal one-shots: measure the fundamental.
        if (
            pitch == null
            && headers
            && !isPatch
            && audio.Rate != null
            && !Unpitched.Contains(instrument)
            && instrument != "fx"
            && (type == "oneshot" || (type == "unknown" && audio.Duration is <= 4))
            && audio.Duration is > 0.05 and <= 12
            && Pitch.Detect(absolute) is { } hz
        )
        {
            pitch = Pitch.Note(hz);
            audio = audio with { Pitch = Math.Round(hz, 2) };
            evidence.Add($"detected pitch {hz:0.#} Hz");
        }

        var (bpm, tempoEvidence) = Tempo(stem, folders, audio, type);
        if (tempoEvidence != null)
            evidence.Add(tempoEvidence);

        var keyMatch = KeyPattern.Match(stem);
        string? key = keyMatch.Success
            ? keyMatch.Groups[1].Value
                + (
                    keyMatch.Groups[2].Value.StartsWith("maj", StringComparison.OrdinalIgnoreCase)
                        ? " major"
                        : " minor"
                )
            : null;
        // Loop names often give a bare note after the tempo ("110 Db Harmonium"): a major key.
        if (key == null && type == "loop" && bpm is { } tempo)
        {
            var bare = Regex.Match(
                stem,
                @"(?<![A-Za-z0-9.])0*" + Math.Round(tempo).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + @"(?:[ _-]*(?i:bpm))?[ _-]+([A-G][#b]?)(?![A-Za-z0-9#])"
            );
            if (bare.Success)
            {
                key = bare.Groups[1].Value + " major";
                evidence.Add("key named after the tempo");
            }
        }
        int? vel = Number(VelPattern, stem),
            rr = Number(RRPattern, stem);
        string group = isPatch
            ? Util.Slug(stem)
            : Util.Slug(
                RRPattern.Replace(VelPattern.Replace(NotePattern.Replace(stem, " "), " "), " ")
            );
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
            double? acidTempo = null;
            int? acidBeats = null;
            bool? acidOneShot = null;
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
                else if (type == "acid" && size >= 24)
                {
                    uint flags = r.ReadUInt32();
                    ushort acidRoot = r.ReadUInt16();
                    r.ReadUInt16();
                    r.ReadSingle();
                    uint beats = r.ReadUInt32();
                    r.ReadUInt16();
                    r.ReadUInt16();
                    float tempo = r.ReadSingle();
                    acidOneShot = (flags & 1) != 0;
                    if (beats > 0)
                        acidBeats = (int)beats;
                    if (float.IsFinite(tempo) && tempo > 0)
                        acidTempo = tempo;
                    if ((flags & 2) != 0 && acidRoot <= 127)
                        root ??= acidRoot;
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
                ls != null,
                acidTempo,
                acidBeats,
                acidOneShot
            );
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Metadata {path}: {ex.Message}");
            return new();
        }
    }
}
