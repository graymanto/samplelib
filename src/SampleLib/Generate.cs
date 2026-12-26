using System.Text.RegularExpressions;

namespace SampleLib;

// Kit and jam suggestions. Both return pools of shuffled alternatives per role, so a client can
// re-roll one slot locally and keep the slots it has locked.
public static class Kits
{
    public static readonly string[] Roles =
        ["kick", "snare", "clap", "hat", "open hat", "tom", "cymbal", "percussion"];

    private static readonly Regex OpenHat = new(
        @"(?i)(?<![a-z])(open|opn|oh)(?![a-z])",
        RegexOptions.Compiled
    );

    private static readonly HashSet<string> GenericWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "one", "shot", "shots", "oneshot", "oneshots", "drum", "drums", "hit", "hits", "kit", "kits",
        "sample", "samples", "sound", "sounds", "wav", "wavs", "single",
    };

    public static string? Role(Sample s)
    {
        if (s.Kind != "audio" || s.Type == "loop")
            return null;
        if (s.Instrument == "hat")
            return OpenHat.IsMatch(Util.Tokenize(Path.GetFileNameWithoutExtension(s.Relative))) ? "open hat" : "hat";
        return Roles.Contains(s.Instrument) ? s.Instrument : null;
    }

    private static bool Hit(Sample s) =>
        Role(s) != null && (s.Type == "oneshot" || (s.Type == "unknown" && s.Audio.Duration is null or <= 2.5));

    private static string Clean(string folder) => Regex.Replace(folder, @"\s*\([0-9a-f]{8,}\)$", "");

    // The folder's own name, prefixed by its parent's when it only says "One Shot Drums" or similar.
    public static string FolderName(string parent)
    {
        var parts = parent.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Clean).ToArray();
        if (parts.Length == 0)
            return "Kit";
        bool Generic(string part) => Util.Tokenize(part).Split(' ').All(GenericWords.Contains);
        if (!Generic(parts[^1]))
            return parts[^1];
        // Walk up past generic folders ("One_Shot/Drums") to the first named one.
        for (int i = parts.Length - 2; i >= 0; i--)
            if (!Generic(parts[i]))
                return parts[i] + " \u203a " + parts[^1];
        return parts[^1];
    }

    // Folders that already hold a complete kit: a kick, a snare or clap, and at least one more
    // kind of hit, with most of the folder made of drum hits.
    public static List<Candidate> Folders(IEnumerable<Sample> rows)
    {
        var result = new List<Candidate>();
        foreach (var g in rows.Where(s => s.Kind == "audio" && s.Type != "loop").GroupBy(s => (s.Library, Parent: Util.Parent(s.Relative))))
        {
            var hits = g.Where(Hit).OrderBy(s => s.Relative, StringComparer.Ordinal).ToList();
            var roles = hits.Select(Role).Select(r => r == "open hat" ? "hat" : r).Distinct().ToList();
            if (
                hits.Count is < 4 or > 64
                || hits.Count < g.Count() * 0.7
                || !roles.Contains("kick")
                || !(roles.Contains("snare") || roles.Contains("clap"))
                || roles.Count < 3
            )
                continue;

            result.Add(
                new(
                    Util.Id(g.Key.Library + "\n" + g.Key.Parent + "\nkit"),
                    FolderName(g.Key.Parent),
                    g.Key.Library,
                    "kit",
                    roles.Count >= 4 ? "high" : "medium",
                    hits,
                    [],
                    "pads"
                )
            );
        }
        return result.OrderBy(x => x.Library).ThenBy(x => x.Name).ToList();
    }

    public sealed record Folder(string Library, string Path, string Name, int Hits, int Local, bool Complete, List<string> Roles);

    // Every folder holding drum hits directly, for browsing kits and choosing where random kits come from.
    public static List<Folder> Tree(IEnumerable<Sample> rows) =>
        rows.Where(Hit)
            .GroupBy(s => (s.Library, Parent: Util.Parent(s.Relative)))
            .Select(g =>
            {
                var roles = g.Select(Role).Select(r => r == "open hat" ? "hat" : r!).Distinct().OrderBy(r => Array.IndexOf(Roles, r)).ToList();
                return new Folder(
                    g.Key.Library,
                    g.Key.Parent,
                    FolderName(g.Key.Parent),
                    g.Count(),
                    g.Count(s => s.Resolved != null),
                    g.Count() is >= 4 and <= 64 && roles.Contains("kick") && (roles.Contains("snare") || roles.Contains("clap")) && roles.Count >= 3,
                    roles
                );
            })
            .OrderBy(f => f.Library)
            .ThenBy(f => f.Path, StringComparer.Ordinal)
            .ToList();

    public sealed record Pool(string Scope, int Seed, Dictionary<string, List<Sample>> Roles);

    // Without a query, a random pack that can make a whole kit. With one, the matching hits.
    public static Pool Random(List<Sample> rows, bool scoped, int seed, int perRole)
    {
        var random = new Random(seed);
        var hits = rows.Where(Hit).ToList();
        string scope = "Search results";

        if (!scoped)
        {
            var packs = hits
                .GroupBy(s => (s.Library, Pack: s.Relative.Split('/')[0]))
                .Where(p =>
                {
                    var r = p.Select(Role).ToHashSet();
                    return r.Contains("kick") && (r.Contains("snare") || r.Contains("clap")) && r.Contains("hat");
                })
                .OrderBy(p => p.Key.Library)
                .ThenBy(p => p.Key.Pack, StringComparer.Ordinal)
                .ToList();
            if (packs.Count == 0)
                return new(scope, seed, []);
            var pick = packs[random.Next(packs.Count)];
            hits = pick.ToList();
            scope = Clean(pick.Key.Pack);
        }

        var roles = hits
            .GroupBy(s => Role(s)!)
            .ToDictionary(g => g.Key, g => g.OrderBy(_ => random.Next()).Take(perRole).ToList());
        return new(scope, seed, roles);
    }
}

public static class Folders
{
    // Every folder holding matching samples directly; the front end nests them into a tree.
    public static List<Kits.Folder> Tree(IEnumerable<Sample> rows) =>
        rows.Where(s => s.Kind == "audio")
            .GroupBy(s => (s.Library, Parent: Util.Parent(s.Relative)))
            .Select(g => new Kits.Folder(
                g.Key.Library,
                g.Key.Parent,
                Kits.FolderName(g.Key.Parent),
                g.Count(),
                g.Count(s => s.Resolved != null),
                false,
                g.Select(Jam.Role).Distinct().OrderBy(r => Array.IndexOf(Jam.Roles, r)).ToList()
            ))
            .OrderBy(f => f.Library)
            .ThenBy(f => f.Path, StringComparer.Ordinal)
            .ToList();
}

public static class Jam
{
    public static readonly string[] Roles = ["drums", "percussion", "bass", "music", "vocal", "fx"];

    private static readonly string[] Names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    public static string Role(Sample s) =>
        s.Instrument switch
        {
            "kick" or "snare" or "clap" or "hat" or "cymbal" or "tom" or "drum" => "drums",
            "percussion" => "percussion",
            "bass" => "bass",
            "vocal" => "vocal",
            "fx" => "fx",
            _ => "music",
        };

    // Pitch class and mode of a key such as "A minor" or "Db major".
    public static (int Pitch, bool Minor)? Key(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return null;
        var m = Regex.Match(key.Trim(), @"(?i)^([A-G])([#b]?)\s*(m|min|minor|maj|major)?$");
        if (!m.Success)
            return null;
        int pitch = "C D EF G A B".IndexOf(char.ToUpperInvariant(m.Groups[1].Value[0]))
            + (m.Groups[2].Value == "#" ? 1 : m.Groups[2].Value == "b" ? -1 : 0);
        var mode = m.Groups[3].Value.ToLowerInvariant();
        return ((pitch + 12) % 12, mode is "m" or "min" or "minor");
    }

    public static string KeyName((int Pitch, bool Minor) k) => Names[k.Pitch] + (k.Minor ? " minor" : " major");

    // Same key, or its relative major/minor.
    public static bool Compatible((int Pitch, bool Minor) a, (int Pitch, bool Minor) b) =>
        a == b || (a.Minor != b.Minor && (a.Minor ? (a.Pitch + 3) % 12 : (a.Pitch + 9) % 12) == b.Pitch);

    public static (double Low, double High)? Range(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var parts = text.Split("..", StringSplitOptions.TrimEntries);
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        if (parts.Length == 1 && double.TryParse(parts[0], ci, out var bpm))
            return (bpm - 0.5, bpm + 0.5);
        if (parts.Length == 2 && double.TryParse(parts[0], ci, out var lo) && double.TryParse(parts[1], ci, out var hi) && lo <= hi)
            return (lo, hi);
        throw new ArgumentException("BPM must be a number or a range such as 118..122");
    }

    public sealed record Pool(double Low, double High, string? Key, int Seed, Dictionary<string, List<Sample>> Roles);

    public static Pool Suggest(List<Sample> rows, string? bpm, string? key, int seed, int perRole)
    {
        var random = new Random(seed);
        var loops = rows.Where(s => s.Kind == "audio" && s.Type == "loop" && s.Bpm != null).ToList();
        if (loops.Count == 0)
            return new(0, 0, key, seed, []);

        // Unset tempo: pick one at random from the loops themselves. Loops play at their own
        // speed, so only the same whole BPM keeps them in time.
        (double Low, double High) range;
        if (Range(bpm) is { } given)
            range = given;
        else
        {
            var b = loops[random.Next(loops.Count)].Bpm!.Value;
            range = (Math.Round(b) - 0.5, Math.Round(b) + 0.5);
        }
        loops = loops.Where(s => s.Bpm >= range.Low && s.Bpm <= range.High).ToList();
        // A range is where to look, not a licence to mix tempos: settle on one whole BPM in it.
        if (loops.Count > 0 && range.High - range.Low > 1)
        {
            var b = Math.Round(loops[random.Next(loops.Count)].Bpm!.Value);
            range = (b - 0.5, b + 0.5);
            loops = loops.Where(s => s.Bpm >= range.Low && s.Bpm <= range.High).ToList();
        }

        var wanted = Key(key);
        if (key != null && wanted == null)
            throw new ArgumentException("Key must look like \"A minor\" or \"Eb major\"");

        // Tonal roles need a key: the given one, or one chosen from the keyed loops at this tempo.
        bool Tonal(Sample s) => Role(s) is "bass" or "music" or "vocal";
        var keyed = loops.Where(s => Tonal(s) && Key(s.Key) != null).ToList();
        if (wanted == null && keyed.Count > 0)
            wanted = Key(keyed[random.Next(keyed.Count)].Key);

        // Without any key information tonal loops are taken as they are.
        var pool = loops.Where(s =>
            !Tonal(s) || wanted == null || (Key(s.Key) is { } k && Compatible(wanted.Value, k))
        );

        var roles = pool
            .GroupBy(Role)
            .ToDictionary(g => g.Key, g => g.OrderBy(_ => random.Next()).Take(perRole).ToList());
        return new(range.Low, range.High, wanted is { } w ? KeyName(w) : null, seed, roles);
    }
}

// Values to filter on, counted over a set of samples. Each entry is the search token that selects it.
public static class Facets
{
    public sealed record Value(string Label, string Token, int Count);

    public static string Pack(Sample s) => Regex.Replace(s.Relative.Split('/')[0], @"\s*\([0-9a-f]{8,}\)$", "");

    private static string Quote(string v) => v.Contains(' ') ? "\"" + v + "\"" : v;

    public static Dictionary<string, List<Value>> Count(List<Sample> rows, int limit)
    {
        int favourites = rows.Count(s => s.Favourite);
        List<Value> Of(IEnumerable<(string Label, string Token)> values, bool byCount = true)
        {
            var groups = values.Where(v => v.Label.Length > 0).GroupBy(v => v.Token).Select(g => new Value(g.First().Label, g.Key, g.Count()));
            return (byCount ? groups.OrderByDescending(v => v.Count).ThenBy(v => v.Label) : groups.OrderBy(v => v.Label, StringComparer.OrdinalIgnoreCase)).Take(limit).ToList();
        }
        var audio = rows.Where(s => s.Kind == "audio").ToList();
        return new()
        {
            ["sound"] = Of(audio.Select(s => (s.Instrument, "sound:" + s.Instrument))),
            ["type"] = Of(audio.Where(s => s.Type != "unknown").Select(s => (s.Type == "oneshot" ? "one-shot" : s.Type, "type:" + s.Type))),
            ["key"] = Of(audio.Select(s => (s.Key ?? "", "key:" + Quote(s.Key ?? "")))),
            ["bpm"] = Of(audio.Where(s => s.Bpm != null).Select(s => (Math.Round(s.Bpm!.Value).ToString(System.Globalization.CultureInfo.InvariantCulture), "bpm:" + (Math.Round(s.Bpm!.Value) - 0.5).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".." + (Math.Round(s.Bpm!.Value) + 0.5).ToString(System.Globalization.CultureInfo.InvariantCulture))), false)
                .OrderBy(v => double.Parse(v.Label, System.Globalization.CultureInfo.InvariantCulture)).ToList(),
            ["pack"] = Of(audio.Select(s => (Pack(s), "pack:" + Quote(Pack(s))))),
            ["favourite"] = favourites > 0 ? [new("Favourites", "fav:yes", favourites)] : [],
        };
    }
}
