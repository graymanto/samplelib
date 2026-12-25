using System.Text.RegularExpressions;
using System.Globalization;
using System.Text.Json;
using SampleLib;

return await Cli.Run(args);

internal sealed class Arguments
{
    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal)
    {
        "json",
        "local",
        "offline",
        "fast",
        "force",
        "dry-run",
        "portable",
        "no-fallback",
        "all",
        "clear",
        "patches",
        "help",
        "recursive",
        "instruments",
        "replace",
        "verbose",
    };
    public List<string> Pos { get; } = [];
    private readonly Dictionary<string, string> options = new(StringComparer.Ordinal);

    public Arguments(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--")
            {
                Pos.AddRange(args[(i + 1)..]);
                break;
            }

            if (arg == "-h")
                arg = "--help";

            if (!arg.StartsWith("--"))
            {
                Pos.Add(arg);
                continue;
            }

            var pair = arg[2..].Split('=', 2);
            string key = pair[0];
            if (options.ContainsKey(key))
                throw new ArgumentException("Repeated option: " + key);

            if (pair.Length == 2)
                options[key] = pair[1];
            else if (Flags.Contains(key))
                options[key] = "true";
            else if (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
                options[key] = args[++i];
            else
                throw new ArgumentException("Option requires a value: " + arg);
        }
    }

    public string? Opt(string name) => options.GetValueOrDefault(name);

    public bool Has(string name) => options.ContainsKey(name);

    public string Req(string name) =>
        Opt(name) ?? throw new ArgumentException("Required option --" + name);

    public string At(int index) =>
        Pos.Count > index
            ? Pos[index]
            : throw new ArgumentException("Missing command argument; see samplib help");

    public int Int(string name, int fallback) =>
        Opt(name) is { } s ? int.Parse(s, CultureInfo.InvariantCulture) : fallback;

    public void Validate(params string[] permitted)
    {
        var allowed = permitted.Concat(["home", "json", "help"]).ToHashSet();
        var bad = options.Keys.FirstOrDefault(k => !allowed.Contains(k));
        if (bad != null)
            throw new ArgumentException("Unknown option --" + bad);
    }
}

internal static class Cli
{
    private const string CandidateColumns = """
        1. Candidate ID (first 12 characters, usable with instrument show)
        2. Mode (patch, multisample, or kit)
        3. Confidence (heuristic grouping confidence: low, medium, or high)
        4. Local samples / total samples (0/0 for a patch-only candidate)
        5. Patch count (number of catalogue patches in the candidate)
        6. Candidate name
        7. Library ID
        """;

    private static readonly (string Command, string Arguments, string Description)[] HelpEntries =
    [
        ("help", "[COMMAND [VERB]]", "Show help for SampleLib or a specific command."),
        ("init", "", "Initialize the local catalogue and configuration."),
        ("doctor", "", "Show catalogue paths, converter status, and library root availability."),
        ("config set", "converter|output|middle-c-octave VALUE", "Update local configuration."),
        (
            "library add",
            "ID [--name NAME] [--source URL] [--root DIR]",
            "Register a logical library and optionally map its root."
        ),
        (
            "library map",
            "ID DIR [--prefix RELATIVE_PATH]",
            "Map a library or a portion of it to a local directory."
        ),
        ("library list", "", "List libraries and their local mappings."),
        (
            "library unmap",
            "ID DIR [--prefix RELATIVE_PATH]",
            "Remove a local mapping while retaining catalogue entries."
        ),
        (
            "scan",
            "[ID] [--fast] [--force]",
            "Index one or all mapped libraries. Use --fast to skip header reads or --force to rescan unchanged files."
        ),
        (
            "search",
            "[QUERY] [--local|--offline] [--patches] [--limit N] [--instruments]",
            """
            Search the catalogue. Use --patches to include sampler patches or --instruments to show candidates.
            Terms are ANDed. Quote phrases, prefix exclusions with -, and use trailing * for prefix matching.
            Fields include type, library, pack, instrument, key, kind, note, bpm, duration, and channels.
            Example query: flute type:oneshot -distorted bpm:90..125 duration:>=1

            Text output columns, left to right
            1. Record ID (first 12 characters, usable with sample show)
            2. Availability (local or offline)
            3. Type (catalogue classification)
            4. MIDI root note (- when unknown)
            5. Logical name
            6. Library ID and relative path (LIBRARY:PATH)

            With --instruments, the text output columns are
            """
                + "\n"
                + CandidateColumns
        ),
        (
            "sample show",
            "ID",
            "Show a sample's catalogue record. An unambiguous ID prefix is accepted."
        ),
        (
            "sample set",
            "ID FIELD (VALUE | --clear)",
            "Set a manual metadata override or remove one with --clear."
        ),
        (
            "rule add",
            "REGEX [--type TYPE] [--instrument NAME] [--tag TAG] [--name REPLACEMENT] [--group GROUP]",
            "Add a case-insensitive rule applied during scans."
        ),
        ("rule list", "", "List the configured metadata rules in application order."),
        (
            "discover",
            "[QUERY] [--local] [--limit N]",
            """
            Find instrument candidates in the catalogue.

            Text output columns, left to right
            """
                + "\n"
                + CandidateColumns
        ),
        ("instrument show", "ID", "Show a candidate's samples and patches."),
        (
            "instrument build",
            """
            (FILE_OR_FOLDER... | --candidate ID | --query QUERY)
                [--name NAME] [--mapping auto|pitched|kit] [--start-note MIDI]
                [--output DIR] [--portable] [--dry-run]
            """,
            "Build an SFZ instrument. Use --dry-run to preview or --portable to copy selected audio beside the SFZ."
        ),
        (
            "patches prepare",
            "[--force]",
            "Read SFZ patches and convert other sampler patches with ConvertWithMoss so they can be built. Runs after every scan."
        ),
        ("patches list", "[--failed]", "Show prepared sampler patches, and why others cannot be used."),
        (
            "kit folders",
            "[QUERY] [--local] [--limit N]",
            "Find folders that already hold a complete drum kit."
        ),
        (
            "kit random",
            "[QUERY] [--local] [--seed N] [--per-role N] [--library ID --folder PATH]",
            "Suggest kit pieces by role from a random pack, from the samples matching QUERY, or from under one folder."
        ),
        (
            "kit tree",
            "[QUERY] [--local]",
            "List the folders holding drum hits, with their counts and whether each is a complete kit."
        ),
        (
            "facets",
            "[QUERY] [--local] [--limit N]",
            "Count the values of sound, type, key, bpm and pack among the samples matching QUERY, for filters and autocomplete."
        ),
        (
            "jam",
            "[QUERY] [--bpm N|A..B] [--key KEY] [--library ID --folder PATH] [--local] [--seed N] [--per-role N]",
            "Suggest loops by role at one tempo and a compatible key. Unset tempo and key are chosen at random;\n"
                + "a BPM range picks one tempo inside it. --library and --folder limit it to one folder."
        ),
        (
            "folders",
            "[QUERY] [--local]",
            "List the folders holding samples that match, with counts and the jam roles found in each."
        ),
        (
            "convert",
            """
            [FOLDER | --query QUERY | --candidate ID] [--output DIR]
                [--format sfz] [--recursive] [--portable] [--no-fallback] [--dry-run]
            """,
            "Convert sampler patches to SFZ using the configured converter, with native fallback when possible."
        ),
        (
            "rename plan",
            "[QUERY] [--output FILE]",
            "Preview logical sample names and optionally save a rename plan."
        ),
        (
            "rename apply",
            "PLAN",
            "Apply a logical rename plan. Original audio files retain their names."
        ),
        ("catalog stats", "", "Show catalogue file and library counts."),
        ("catalog export", "FILE", "Write a SQLite catalogue snapshot."),
        (
            "catalog import",
            "FILE [--replace]",
            "Load a SQLite snapshot. Use --replace to replace an existing catalogue."
        ),
    ];

    private static void ShowHelp(IEnumerable<string> path)
    {
        using var words = path.GetEnumerator();

        if (!words.MoveNext())
        {
            Console.WriteLine("samplib — personal sample catalogue and instrument builder");
            Console.WriteLine("Usage: samplib [--home DIR] [--json] COMMAND [ARGUMENTS]");
            Console.WriteLine(
                "Commands: "
                    + string.Join(
                        ", ",
                        HelpEntries.Select(entry => entry.Command.Split(' ')[0]).Distinct()
                    )
            );
            Console.WriteLine("Run samplib COMMAND [VERB] --help for usage.");

            return;
        }

        var command = words.Current;
        var subcommands = HelpEntries
            .Where(entry => entry.Command.StartsWith(command + " ", StringComparison.Ordinal))
            .ToArray();
        if (subcommands.Length > 0 && words.MoveNext())
            command += " " + words.Current;

        var details = HelpEntries.Where(entry => entry.Command == command).ToArray();
        if (details.Length == 0)
            details = subcommands
                .Where(entry => entry.Command.StartsWith(command + " ", StringComparison.Ordinal))
                .ToArray();

        if (details.Length == 0)
            throw new ArgumentException("Unknown help topic: " + command);

        foreach (var entry in details)
        {
            Console.WriteLine($"Usage: samplib {entry.Command} {entry.Arguments}".TrimEnd());
            Console.WriteLine(entry.Description);
        }

        Console.WriteLine("Global options: --home DIR (or SAMPLIB_HOME), --json, --help (-h)");
    }

    public static async Task<int> Run(string[] input)
    {
        try
        {
            var a = new Arguments(input);

            if (a.Pos.Count == 0 || a.Pos[0] == "help" || a.Has("help"))
            {
                bool hasHelpTopic =
                    a.Pos.FirstOrDefault() == "help" && (a.Pos.Count > 1 || !a.Has("help"));
                ShowHelp(hasHelpTopic ? a.Pos.Skip(1) : a.Pos);
                return 0;
            }

            bool explicitHome = a.Opt("home") != null || Environment.GetEnvironmentVariable("SAMPLIB_HOME") != null;
            var home = Path.GetFullPath(
                a.Opt("home")
                    ?? Environment.GetEnvironmentVariable("SAMPLIB_HOME")
                    ?? Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "samplib"
                    )
            );

            Directory.CreateDirectory(home);

            var configPath = Path.Combine(home, "config.json");
            var dbPath = Path.Combine(home, "catalog.db");
            var settings = File.Exists(configPath)
                ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(configPath), Util.Json)
                    ?? new()
                : new Settings();

            void Save() => Util.Save(configPath, settings);

            void Print(object o) => Console.WriteLine(JsonSerializer.Serialize(o, Util.Json));

            var locations = new Locations(settings);

            int Limit() =>
                a.Int("limit", 100) is var n && n >= 0
                    ? n
                    : throw new ArgumentException("Limit must be nonnegative");

            // Converter output is addressed by absolute path, not through a library root.
            IEnumerable<Sample> Resolve(IEnumerable<Sample> source) =>
                source.Select(s => s.Library == "generated" ? s : locations.Resolve(s));

            bool MatchLocal(Sample s) => !a.Has("local") || s.Resolved != null;

            if (a.Pos[0] == "catalog" && a.At(1) == "import")
            {
                a.Validate("replace");
                var file = Path.GetFullPath(a.At(2));
                if (file == dbPath)
                    throw new ArgumentException("Source and destination identical");
                if (!File.Exists(file))
                    throw new IOException("Snapshot not found");
                if (File.Exists(dbPath) && !a.Has("replace"))
                    throw new IOException(
                        "Existing catalogue; back it up and use --replace explicitly"
                    );

                // Open staged copy, schema-check, then atomically replace. No live database files are copied.
                var temp = dbPath + ".import-" + Guid.NewGuid().ToString("N");

                try
                {
                    File.Copy(file, temp);
                    Catalog.ValidateSnapshot(temp);

                    if (File.Exists(dbPath + "-wal") || File.Exists(dbPath + "-journal"))
                        throw new IOException("Database appears in use; close other instances");

                    File.Move(temp, dbPath, true);
                }
                finally
                {
                    if (File.Exists(temp))
                        File.Delete(temp);
                }

                Print(new { imported = file });
                return 0;
            }

            using var catalog = new Catalog(dbPath);

            IEnumerable<Sample> Search(string q, bool patches = false) =>
                Resolve(catalog.Search(q, patches));

            string generated = Patches.Generated(home, explicitHome);

            Dictionary<string, PatchMap> Maps() =>
                catalog.PatchMaps().ToDictionary(x => x.Key, x => x.Value.Map);

            PrepareResult Prepare(bool force) =>
                Patches.Prepare(catalog, settings, Resolve(catalog.Search("", true)).ToList(), generated, force);

            List<Sample> Pool(string query) =>
                Resolve(catalog.Search(query)).Where(MatchLocal).ToList();

            // --library and --folder narrow to one folder and everything below it.
            (List<Sample> Rows, string? Folder) InFolder(List<Sample> rows)
            {
                var folder = a.Opt("folder")?.Trim('/');
                if (folder == null && a.Opt("library") == null)
                    return (rows, null);
                return (
                    rows.Where(s =>
                            (a.Opt("library") is not { } lib || s.Library == lib)
                            && (string.IsNullOrEmpty(folder) || s.Relative.StartsWith(folder + "/", StringComparison.Ordinal))
                        )
                        .ToList(),
                    folder
                );
            }

            int Seed() => a.Opt("seed") is { } text ? int.Parse(text, CultureInfo.InvariantCulture) : System.Random.Shared.Next();

            List<Candidate> Candidates(string query) => Filter(Instruments.Discover(catalog.Search("", true), Maps()), query);

            List<Candidate> Filter(List<Candidate> candidates, string query)
            {
                if (query.Length > 0)
                {
                    var hits = catalog.Search(query, true).Select(s => s.Id).ToHashSet();
                    candidates = candidates
                        .Where(c => c.Samples.Concat(c.Patches).Any(s => hits.Contains(s.Id)))
                        .ToList();
                }

                return candidates
                    .Select(c =>
                        c with
                        {
                            Samples = Resolve(c.Samples).ToList(),
                            Patches = Resolve(c.Patches).ToList(),
                        }
                    )
                    .ToList();
            }

            Candidate FindCandidate(string id)
            {
                var list = Candidates("")
                    .Where(c => c.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase))
                    .Take(2)
                    .ToList();
                return list.Count == 1
                    ? list[0]
                    : throw new ArgumentException("Candidate ID unknown or ambiguous");
            }

            List<Sample> FromPaths(IEnumerable<string> paths)
            {
                var result = new List<Sample>();

                foreach (var path in paths.Select(Path.GetFullPath))
                {
                    if (Directory.Exists(path))
                    {
                        foreach (
                            var f in Util.Walk(path)
                                .Where(f =>
                                    Metadata.AudioExtensions.Contains(Path.GetExtension(f))
                                    || Metadata.PatchFormats.ContainsKey(Path.GetExtension(f))
                                )
                        )
                            result.Add(
                                Metadata.Describe(
                                    "adhoc-" + Util.Id(path)[..12],
                                    Util.Rel(Path.GetRelativePath(path, f)),
                                    f,
                                    settings,
                                    true
                                )
                            );
                    }
                    else if (
                        File.Exists(path)
                        && (
                            Metadata.AudioExtensions.Contains(Path.GetExtension(path))
                            || Metadata.PatchFormats.ContainsKey(Path.GetExtension(path))
                        )
                    )
                        result.Add(
                            Metadata.Describe(
                                "adhoc-" + Util.Id(Path.GetDirectoryName(path)!)[..12],
                                Path.GetFileName(path),
                                path,
                                settings,
                                true
                            )
                        );
                    else
                        throw new IOException("Not a supported file or folder: " + path);
                }

                return result.DistinctBy(x => x.Resolved).ToList();
            }

            void ShowSamples(IEnumerable<Sample> source)
            {
                var rows = source.Take(Limit()).ToList();

                if (a.Has("json"))
                    Print(rows);
                else
                    foreach (var s in rows)
                        Console.WriteLine(
                            $"{s.Id[..12]}\t{(s.Resolved != null ? "local" : "offline")}\t{s.Type}\t{s.Note?.ToString() ?? "-"}\t{s.Name}\t{s.Library}:{s.Relative}"
                        );
            }

            bool CandidateLocal(Candidate c) =>
                c.Samples.Count > 0
                    ? c.Available == c.Samples.Count
                    : c.Patches.Any(p => p.Resolved != null);

            void ShowCandidates(IEnumerable<Candidate> source)
            {
                var rows = source
                    .Where(c => !a.Has("local") || CandidateLocal(c))
                    .Take(Limit())
                    .ToList();

                if (a.Has("json"))
                    Print(rows);
                else
                    foreach (var c in rows)
                        Console.WriteLine(
                            $"{c.Id[..12]}\t{c.Mode}\t{c.Confidence}\t{c.Available}/{c.Samples.Count}\t{c.Patches.Count} patches\t{c.Name}\t{c.Library}"
                        );
            }

            string Output() =>
                Path.GetFullPath(
                    a.Opt("output") ?? settings.Output ?? Path.Combine(home, "instruments")
                );

            switch (a.Pos[0])
            {
                case "init":
                    a.Validate();
                    if (!File.Exists(configPath))
                        Save();
                    Print(
                        new
                        {
                            home,
                            configPath,
                            dbPath,
                        }
                    );
                    return 0;
                case "doctor":
                    a.Validate();
                    var converterPath = Conversion.ResolveConverter(settings.Converter);
                    Print(
                        new
                        {
                            home,
                            dbPath,
                            converter = settings.Converter,
                            converterOnPath = converterPath != null,
                            converterPath,
                            roots = settings.Roots.Select(r => new
                            {
                                r.Library,
                                r.Path,
                                r.Prefix,
                                available = Directory.Exists(r.Path),
                            }),
                        }
                    );
                    return 0;
                case "config":
                    a.Validate();
                    if (a.At(1) != "set")
                        throw new ArgumentException("Unknown config verb");

                    switch (a.At(2))
                    {
                        case "converter":
                            settings.Converter = a.At(3);
                            break;
                        case "output":
                            settings.Output = Path.GetFullPath(a.At(3));
                            break;
                        case "middle-c-octave":
                            settings.MiddleCOctave = int.Parse(
                                a.At(3),
                                CultureInfo.InvariantCulture
                            );
                            break;
                        default:
                            throw new ArgumentException("Unknown setting");
                    }

                    Save();
                    Print(settings);
                    return 0;
                case "library":
                    switch (a.At(1))
                    {
                        case "add":
                            a.Validate("root", "name", "source");

                            var id = a.At(2);
                            if (Util.Slug(id) != id || id.Length == 0)
                                throw new ArgumentException(
                                    "Use a lowercase library ID, e.g. loopmasters"
                                );

                            catalog.AddLibrary(new(id, a.Opt("name") ?? id, a.Opt("source")));

                            if (a.Opt("root") is { } root)
                            {
                                var map = new RootMap(id, Path.GetFullPath(root));
                                if (!settings.Roots.Contains(map))
                                    settings.Roots.Add(map);
                                Save();
                            }

                            Print(new { library = id });
                            return 0;
                        case "map":
                            a.Validate("prefix");

                            if (!catalog.LibraryExists(a.At(2)))
                                throw new ArgumentException("Unknown library");

                            var mapping = new RootMap(
                                a.At(2),
                                Path.GetFullPath(a.At(3)),
                                Util.SafeRel(a.Opt("prefix") ?? "")
                            );
                            if (!settings.Roots.Contains(mapping))
                                settings.Roots.Add(mapping);
                            Save();
                            Print(mapping);
                            return 0;
                        case "unmap":
                            a.Validate("prefix");
                            var removed = settings.Roots.RemoveAll(r =>
                                r
                                == new RootMap(
                                    a.At(2),
                                    Path.GetFullPath(a.At(3)),
                                    Util.SafeRel(a.Opt("prefix") ?? "")
                                )
                            );
                            Save();
                            Print(new { removed });
                            return 0;
                        case "list":
                            a.Validate();
                            Print(
                                catalog
                                    .Libraries()
                                    .Select(l => new
                                    {
                                        library = l,
                                        roots = settings.Roots.Where(r => r.Library == l.Id),
                                    })
                            );
                            return 0;
                        default:
                            throw new ArgumentException("Unknown library verb");
                    }
                case "scan":
                    a.Validate("fast", "force");

                    var lib = a.Pos.ElementAtOrDefault(1);
                    if (lib != null && !catalog.LibraryExists(lib))
                        throw new ArgumentException("Unknown library");

                    var scan = Scanner.Scan(catalog, settings, lib, !a.Has("fast"), a.Has("force"));
                    var prepared = Prepare(a.Has("force"));
                    Print(scan with { Patches = prepared });
                    return scan.Errors > 0 ? 2 : 0;
                case "patches":
                    switch (a.At(1))
                    {
                        case "prepare":
                            a.Validate("force");
                            Print(Prepare(a.Has("force")));
                            return 0;
                        case "list":
                            a.Validate("failed");
                            var stored = catalog.PatchMaps();
                            Print(
                                stored
                                    .Where(x => !a.Has("failed") || !x.Value.Map.Ready)
                                    .Select(x => new
                                    {
                                        id = x.Key,
                                        x.Value.Map.Status,
                                        x.Value.Map.Reason,
                                        x.Value.Map.Format,
                                        x.Value.Map.Source,
                                        x.Value.Map.Layout,
                                        zones = x.Value.Map.Zones.Count,
                                        x.Value.Map.Notes,
                                    })
                                    .OrderBy(x => x.Source, StringComparer.Ordinal)
                            );
                            return 0;
                        default:
                            throw new ArgumentException("Unknown patches verb");
                    }
                case "kit":
                    switch (a.At(1))
                    {
                        case "folders":
                            a.Validate("local", "limit");
                            ShowCandidates(Filter(Kits.Folders(catalog.Search("", false)), string.Join(" ", a.Pos.Skip(2))));
                            return 0;
                        case "random":
                            a.Validate("local", "seed", "per-role", "library", "folder");
                            var kitQuery = string.Join(" ", a.Pos.Skip(2));
                            var (kitRows, folder) = InFolder(Pool(kitQuery));
                            var random = Kits.Random(kitRows, kitQuery.Trim().Length > 0 || folder != null, Seed(), a.Int("per-role", 16));
                            if (folder is { Length: > 0 })
                                random = random with { Scope = Regex.Replace(folder.Split('/')[^1], @"\s*\([0-9a-f]{8,}\)$", "") };
                            Print(random);
                            return 0;
                        case "tree":
                            a.Validate("local");
                            // Whole folders, so counts and completeness do not shrink to the hits a search matched.
                            var treeQuery = string.Join(" ", a.Pos.Skip(2)).Trim();
                            var tree = Kits.Tree(Pool(""));
                            if (treeQuery.Length > 0)
                            {
                                var matched = Pool(treeQuery).Select(s => (s.Library, Util.Parent(s.Relative))).ToHashSet();
                                tree = tree.Where(f => matched.Contains((f.Library, f.Path))).ToList();
                            }
                            Print(tree);
                            return 0;
                        default:
                            throw new ArgumentException("Unknown kit verb");
                    }
                case "facets":
                    a.Validate("local", "limit");
                    Print(Facets.Count(Pool(string.Join(" ", a.Pos.Skip(1))), a.Int("limit", 200)));
                    return 0;
                case "jam":
                    a.Validate("local", "seed", "per-role", "bpm", "key", "library", "folder");
                    Print(Jam.Suggest(InFolder(Pool(string.Join(" ", a.Pos.Skip(1)))).Rows, a.Opt("bpm"), a.Opt("key"), Seed(), a.Int("per-role", 16)));
                    return 0;
                case "folders":
                    a.Validate("local");
                    Print(Folders.Tree(Pool(string.Join(" ", a.Pos.Skip(1)))));
                    return 0;
                case "search":
                    a.Validate("local", "offline", "limit", "patches", "instruments");

                    if (a.Has("local") && a.Has("offline"))
                        throw new ArgumentException("Choose --local or --offline");

                    var query = string.Join(" ", a.Pos.Skip(1));

                    if (a.Has("instruments"))
                        ShowCandidates(
                            Candidates(query).Where(c => !a.Has("offline") || !CandidateLocal(c))
                        );
                    else
                        ShowSamples(
                            Search(query, a.Has("patches"))
                                .Where(s =>
                                    MatchLocal(s) && (!a.Has("offline") || s.Resolved == null)
                                )
                        );

                    return 0;
                case "sample":
                    switch (a.At(1))
                    {
                        case "show":
                            a.Validate();
                            Print(locations.Resolve(catalog.Get(a.At(2))));
                            return 0;
                        case "set":
                            a.Validate("clear");
                            catalog.Set(
                                a.At(2),
                                a.At(3),
                                a.Has("clear") ? "" : a.At(4),
                                a.Has("clear")
                            );
                            Print(locations.Resolve(catalog.Get(a.At(2))));
                            return 0;
                        default:
                            throw new ArgumentException("Unknown sample verb");
                    }
                case "rule":
                    switch (a.At(1))
                    {
                        case "add":
                            a.Validate("type", "instrument", "tag", "name", "group");
                            _ = new System.Text.RegularExpressions.Regex(a.At(2));

                            var rule = new Rule(
                                a.At(2),
                                a.Opt("type"),
                                a.Opt("instrument"),
                                a.Opt("tag"),
                                a.Opt("name"),
                                a.Opt("group")
                            );
                            if (
                                rule.Type != null
                                && !new[] { "oneshot", "loop", "unknown", "fx" }.Contains(rule.Type)
                            )
                                throw new ArgumentException("Invalid type");

                            settings.Rules.Add(rule);
                            Save();
                            Print(rule);
                            return 0;
                        case "list":
                            a.Validate();
                            Print(settings.Rules);
                            return 0;
                        default:
                            throw new ArgumentException("Unknown rule verb");
                    }
                case "discover":
                    a.Validate("local", "limit");
                    ShowCandidates(Candidates(string.Join(" ", a.Pos.Skip(1))));
                    return 0;
                case "instrument":
                    if (a.At(1) == "show")
                    {
                        a.Validate();
                        Print(FindCandidate(a.At(2)));
                        return 0;
                    }

                    if (a.At(1) != "build")
                        throw new ArgumentException("Unknown instrument verb");

                    a.Validate(
                        "candidate",
                        "query",
                        "name",
                        "mapping",
                        "start-note",
                        "output",
                        "portable",
                        "dry-run"
                    );

                    var candidateId = a.Opt("candidate");
                    var candidate = candidateId != null ? FindCandidate(candidateId) : null;
                    var inputs = a.Pos.Skip(2).ToList();
                    if (
                        (candidate != null ? 1 : 0)
                            + (a.Has("query") ? 1 : 0)
                            + (inputs.Count > 0 ? 1 : 0)
                        != 1
                    )
                        throw new ArgumentException("Select one input: paths, query or candidate");

                    if (candidate?.Mode == "patch")
                    {
                        var map = Maps().GetValueOrDefault(candidate.Id)
                            ?? throw new ArgumentException("Patch is not prepared");
                        var byId = Resolve(catalog.Search("", false)).ToDictionary(x => x.Id);
                        var patchRegions = Patches.Regions(map, byId);
                        var patchOutput = Instruments.Write(
                            a.Opt("name") ?? candidate.Name,
                            patchRegions,
                            Output(),
                            a.Has("portable"),
                            a.Has("dry-run")
                        );
                        Print(
                            new
                            {
                                status = a.Has("dry-run") ? "planned" : "built",
                                output = patchOutput,
                                layout = map.Layout,
                                layers = Patches.Layered(patchRegions),
                                notes = map.Notes,
                                regions = patchRegions,
                            }
                        );
                        return 0;
                    }

                    var selected = candidate?.Samples
                        ?? (
                            a.Opt("query") is { } q
                                ? Search(q).ToList()
                                : FromPaths(inputs).Where(s => s.Kind == "audio").ToList()
                        );
                    if (selected.Any(s => s.Type == "loop") && !a.Has("mapping"))
                        throw new ArgumentException(
                            "Selection contains loops; explicitly choose mapping"
                        );

                    string name = a.Opt("name")
                        ?? candidate?.Name
                        ?? (
                            inputs.Count == 1
                                ? Path.GetFileNameWithoutExtension(
                                    Path.TrimEndingDirectorySeparator(inputs[0])
                                )
                                : "Custom Instrument"
                        );
                    string mode = a.Opt("mapping") ?? (candidate?.Mode == "kit" ? "kit" : "auto");
                    if (
                        mode == "auto"
                        && selected.All(s => s.Note != null)
                        && selected.Select(s => s.Stem).Distinct().Count() > 1
                    )
                        throw new ArgumentException(
                            "Selection contains different instrument groups; use --mapping pitched to combine explicitly"
                        );

                    var regions = Instruments.Map(selected, mode, a.Int("start-note", 36));
                    var sfz = Instruments.Write(
                        name,
                        regions,
                        Output(),
                        a.Has("portable"),
                        a.Has("dry-run")
                    );

                    Print(
                        new
                        {
                            status = a.Has("dry-run") ? "planned" : "built",
                            output = sfz,
                            regions,
                        }
                    );
                    return 0;
                case "convert":
                    a.Validate(
                        "candidate",
                        "query",
                        "output",
                        "portable",
                        "dry-run",
                        "no-fallback",
                        "recursive",
                        "format"
                    );

                    if (a.Opt("format") is { } format && format != "sfz")
                        throw new ArgumentException("Only SFZ output is implemented");
                    if (
                        (a.Has("candidate") ? 1 : 0)
                            + (a.Has("query") ? 1 : 0)
                            + (a.Pos.Count > 1 ? 1 : 0)
                        > 1
                    )
                        throw new ArgumentException("Select one input");

                    var convertCandidates =
                        a.Has("candidate") ? [FindCandidate(a.Req("candidate"))]
                        : a.Pos.Count > 1 ? Instruments.Discover(FromPaths(a.Pos.Skip(1)))
                        : Candidates(a.Opt("query") ?? "");
                    if (convertCandidates.Count == 0)
                        throw new ArgumentException("No instrument candidates");

                    var conversions = new List<ConversionResult>();

                    foreach (var c in convertCandidates)
                        conversions.Add(
                            await Conversion.Run(
                                c,
                                settings,
                                catalog,
                                Output(),
                                a.Has("dry-run"),
                                !a.Has("no-fallback"),
                                a.Has("portable")
                            )
                        );

                    Print(conversions);
                    return conversions.Any(c => c.Status == "failed") ? 2 : 0;
                case "rename":
                    switch (a.At(1))
                    {
                        case "plan":
                            a.Validate("output");

                            var plan = Search(string.Join(" ", a.Pos.Skip(2)))
                                .Where(s => s.Type == "oneshot" && s.Note != null)
                                .Select(s => new RenameEntry(s.Id, s.Name, LogicalName(s)))
                                .Where(e => e.Old != e.New)
                                .ToList();

                            if (a.Opt("output") is { } planFile)
                                Util.Save(planFile, plan);
                            Print(plan);
                            return 0;
                        case "apply":
                            a.Validate();

                            var entries = JsonSerializer.Deserialize<List<RenameEntry>>(
                                File.ReadAllText(a.At(2)),
                                Util.Json
                            ) ?? [];

                            foreach (var e in entries)
                                if (catalog.Get(e.Id).Name != e.Old)
                                    throw new ArgumentException("Stale plan for " + e.Id);

                            foreach (var e in entries)
                                catalog.Set(e.Id, "name", e.New, false);

                            Print(new { updated = entries.Count, physicalFilesChanged = 0 });
                            return 0;
                        default:
                            throw new ArgumentException("Unknown rename verb");
                    }
                case "catalog":
                    switch (a.At(1))
                    {
                        case "stats":
                            a.Validate();
                            Print(
                                new
                                {
                                    files = catalog.Count(),
                                    libraries = catalog.Libraries().Count,
                                }
                            );
                            return 0;
                        case "export":
                            a.Validate();
                            catalog.Export(a.At(2));
                            Print(new { exported = Path.GetFullPath(a.At(2)) });
                            return 0;
                        default:
                            throw new ArgumentException("Unknown catalogue verb");
                    }
                default:
                    throw new ArgumentException("Unknown command: " + a.Pos[0]);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static string LogicalName(Sample s) =>
        $"{s.Stem.Replace('-', '_')}_MIDI{s.Note:D3}"
        + (s.Velocity != null ? $"_V{s.Velocity:D2}" : "")
        + (s.RoundRobin != null ? $"_RR{s.RoundRobin:D2}" : "");

    private sealed record RenameEntry(string Id, string Old, string New);
}
