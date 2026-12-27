using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace SampleLib;

public sealed class Catalog : IDisposable
{
    private readonly SqliteConnection db;

    public Catalog(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        db = new(
            new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()
        );
        db.Open();
        Execute("PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;");

        var version = Convert.ToInt32(Scalar("PRAGMA user_version;"), CultureInfo.InvariantCulture);
        if (version > 1)
            throw new InvalidOperationException("Catalogue created by a newer version");

        Execute(
            """
            CREATE TABLE IF NOT EXISTS libraries(id TEXT PRIMARY KEY, name TEXT NOT NULL, source TEXT);
            CREATE TABLE IF NOT EXISTS samples(
               rowid INTEGER PRIMARY KEY, id TEXT UNIQUE NOT NULL, library TEXT NOT NULL REFERENCES libraries(id),
               relative TEXT NOT NULL, name TEXT NOT NULL, kind TEXT NOT NULL, type TEXT NOT NULL,
               instrument TEXT NOT NULL, tags TEXT NOT NULL, note INTEGER, bpm REAL, musical_key TEXT,
               duration REAL, channels INTEGER, size INTEGER NOT NULL, modified INTEGER NOT NULL,
               scan_key TEXT NOT NULL, body TEXT NOT NULL, UNIQUE(library,relative));
            CREATE INDEX IF NOT EXISTS ix_samples_library ON samples(library,relative);
            CREATE INDEX IF NOT EXISTS ix_samples_filters ON samples(kind,type,note,bpm);
            CREATE TABLE IF NOT EXISTS overrides(id TEXT PRIMARY KEY REFERENCES samples(id), body TEXT NOT NULL);
            CREATE VIRTUAL TABLE IF NOT EXISTS search_index USING fts5(name,relative,instrument,tags, content='samples',content_rowid='rowid',tokenize='porter unicode61');
            CREATE TRIGGER IF NOT EXISTS samples_ai AFTER INSERT ON samples BEGIN
                INSERT INTO search_index(rowid,name,relative,instrument,tags) VALUES(new.rowid,new.name,new.relative,new.instrument,new.tags); END;
            CREATE TRIGGER IF NOT EXISTS samples_ad AFTER DELETE ON samples BEGIN
                INSERT INTO search_index(search_index,rowid,name,relative,instrument,tags) VALUES('delete',old.rowid,old.name,old.relative,old.instrument,old.tags); END;
            CREATE TRIGGER IF NOT EXISTS samples_au AFTER UPDATE ON samples BEGIN
                INSERT INTO search_index(search_index,rowid,name,relative,instrument,tags) VALUES('delete',old.rowid,old.name,old.relative,old.instrument,old.tags);
                INSERT INTO search_index(rowid,name,relative,instrument,tags) VALUES(new.rowid,new.name,new.relative,new.instrument,new.tags); END;
            CREATE TABLE IF NOT EXISTS conversions(signature TEXT PRIMARY KEY, output TEXT NOT NULL, created TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS patch_maps(id TEXT PRIMARY KEY, signature TEXT NOT NULL, body TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS analysis(id TEXT PRIMARY KEY, signature TEXT NOT NULL, version INTEGER NOT NULL,
               content TEXT NOT NULL, bpm REAL, musical_key TEXT, features TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_analysis_content ON analysis(content);
            CREATE TABLE IF NOT EXISTS copies(path TEXT PRIMARY KEY, source TEXT NOT NULL, id TEXT, library TEXT,
               relative TEXT, size INTEGER NOT NULL, hash TEXT NOT NULL, copied TEXT NOT NULL);
            PRAGMA user_version=1;
            """
        );

        // Catalogues made before stemming get the index rebuilt with it.
        if (Scalar("SELECT sql FROM sqlite_master WHERE name='search_index'") is string sql && !sql.Contains("porter"))
            Execute(
                """
                DROP TABLE search_index;
                CREATE VIRTUAL TABLE search_index USING fts5(name,relative,instrument,tags, content='samples',content_rowid='rowid',tokenize='porter unicode61');
                INSERT INTO search_index(search_index) VALUES('rebuild');
                """
            );
    }

    private SqliteCommand Cmd(string sql, params (string, object?)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;

        foreach (var (key, value) in args)
            cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);

        return cmd;
    }

    private void Execute(string sql, params (string, object?)[] args)
    {
        using var c = Cmd(sql, args);
        c.ExecuteNonQuery();
    }

    private object? Scalar(string sql, params (string, object?)[] args)
    {
        using var c = Cmd(sql, args);
        return c.ExecuteScalar();
    }

    public void AddLibrary(Library l) =>
        Execute(
            "INSERT INTO libraries VALUES($id,$name,$source) ON CONFLICT(id) DO UPDATE SET name=excluded.name,source=COALESCE(excluded.source,libraries.source)",
            ("$id", l.Id),
            ("$name", l.Name),
            ("$source", l.Source)
        );

    public List<Library> Libraries()
    {
        using var c = Cmd("SELECT id,name,source FROM libraries ORDER BY id");
        using var r = c.ExecuteReader();
        var list = new List<Library>();
        while (r.Read())
            list.Add(new(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)));
        return list;
    }

    public bool LibraryExists(string id) =>
        Scalar("SELECT 1 FROM libraries WHERE id=$id", ("$id", id)) != null;

    public void Begin() => Execute("BEGIN IMMEDIATE");

    public void Commit() => Execute("COMMIT");

    public void Rollback() => Execute("ROLLBACK");

    public bool Unchanged(string id, long size, long modified, string scanKey) =>
        Scalar(
            "SELECT 1 FROM samples WHERE id=$id AND size=$size AND modified=$modified AND scan_key=$scan",
            ("$id", id),
            ("$size", size),
            ("$modified", modified),
            ("$scan", scanKey)
        ) != null;

    private Dictionary<string, string> Overrides(string id)
    {
        var item = Scalar("SELECT body FROM overrides WHERE id=$id", ("$id", id)) as string;
        return item == null
            ? new()
            : JsonSerializer.Deserialize<Dictionary<string, string>>(item, Util.Json)!;
    }

    public void Upsert(Sample input, string scanKey)
    {
        var s = Apply(input, Overrides(input.Id));

        Execute(
            """
            INSERT INTO samples(id,library,relative,name,kind,type,instrument,tags,note,bpm,musical_key,duration,channels,size,modified,scan_key,body)
            VALUES($id,$lib,$rel,$name,$kind,$type,$inst,$tags,$note,$bpm,$key,$duration,$channels,$size,$modified,$scan,$body)
            ON CONFLICT(id) DO UPDATE SET name=excluded.name,type=excluded.type,instrument=excluded.instrument,tags=excluded.tags,note=excluded.note,bpm=excluded.bpm,musical_key=excluded.musical_key,duration=excluded.duration,channels=excluded.channels,size=excluded.size,modified=excluded.modified,scan_key=excluded.scan_key,body=excluded.body
            """,
            ("$id", s.Id),
            ("$lib", s.Library),
            ("$rel", s.Relative),
            ("$name", s.Name),
            ("$kind", s.Kind),
            ("$type", s.Type),
            ("$inst", s.Instrument),
            ("$tags", s.Tags),
            ("$note", s.Note),
            ("$bpm", s.Bpm),
            ("$key", s.Key),
            ("$duration", s.Audio.Duration),
            ("$channels", s.Audio.Channels),
            ("$size", s.Size),
            ("$modified", s.Modified),
            ("$scan", scanKey),
            ("$body", JsonSerializer.Serialize(input with { Resolved = null }, Util.Json))
        );
    }

    private static Sample Apply(Sample s, Dictionary<string, string> o)
    {
        string Get(string k, string v) => o.GetValueOrDefault(k, v);

        int? Int(string k, int? v) =>
            o.TryGetValue(k, out var text)
                ? text == ""
                    ? null
                    : int.Parse(text, CultureInfo.InvariantCulture)
                : v;

        double? Double(string k, double? v) =>
            o.TryGetValue(k, out var text)
                ? text == ""
                    ? null
                    : double.Parse(text, CultureInfo.InvariantCulture)
                : v;

        return s with
        {
            Name = Get("name", s.Name),
            Type = Get("type", s.Type),
            Instrument = Get("instrument", s.Instrument),
            Stem = Get("group", s.Stem),
            Tags = s.Tags + " " + Get("tags", ""),
            Note = Int("note", s.Note),
            Bpm = Double("bpm", s.Bpm),
            Key = Get("key", s.Key ?? ""),
            Velocity = Int("velocity", s.Velocity),
            RoundRobin = Int("rr", s.RoundRobin),
            Confidence = o.ContainsKey("type") ? 1 : s.Confidence,
            Favourite = o.ContainsKey("favourite"),
            Evidence =
                o.Count > 0 ? s.Evidence + "; manual: " + string.Join(",", o.Keys) : s.Evidence,
        };
    }

    public Sample Get(string id)
    {
        if (id.Length < 4 || !id.All(Uri.IsHexDigit))
            throw new ArgumentException("Use at least four hex digits of the sample ID");

        var matches = Read(
                SampleColumns + " WHERE s.id LIKE $id LIMIT 2",
                ("$id", id + "%")
            )
            .ToList();
        return matches.Count == 1
            ? matches[0]
            : throw new ArgumentException(
                matches.Count == 0 ? "Unknown sample" : "Ambiguous ID prefix"
            );
    }

    public void Set(string id, string field, string value, bool clear)
    {
        var existing = Get(id);
        string[] fields =
        [
            "name",
            "type",
            "instrument",
            "tags",
            "note",
            "bpm",
            "key",
            "velocity",
            "rr",
            "group",
            "favourite",
        ];
        if (!fields.Contains(field))
            throw new ArgumentException("Unknown metadata field");

        if (!clear)
        {
            if (
                field == "type"
                && !new[] { "oneshot", "loop", "unknown", "patch", "fx" }.Contains(value)
            )
                throw new ArgumentException("Unknown type");
            if (
                field is "note" or "velocity" or "rr"
                && value != ""
                && (!int.TryParse(value, out int n) || n < 0 || n > 127)
            )
                throw new ArgumentException("Expected MIDI integer 0–127");
            if (field == "favourite")
            {
                if (value is not ("yes" or "true" or "1"))
                    throw new ArgumentException("Set favourite to yes, or remove it with --clear");
                value = "yes";
            }
            if (
                field == "bpm"
                && value != ""
                && (
                    !double.TryParse(value, CultureInfo.InvariantCulture, out var b)
                    || !double.IsFinite(b)
                    || b <= 0
                )
            )
                throw new ArgumentException("Expected positive BPM");
        }

        var raw = JsonSerializer.Deserialize<Sample>(
            (string)Scalar("SELECT body FROM samples WHERE id=$id", ("$id", existing.Id))!,
            Util.Json
        )!;
        var scan = (string)
            Scalar("SELECT scan_key FROM samples WHERE id=$id", ("$id", existing.Id))!;
        var o = Overrides(existing.Id);
        if (clear)
            o.Remove(field);
        else
            o[field] = value;

        Begin();

        try
        {
            Execute(
                "INSERT INTO overrides VALUES($id,$body) ON CONFLICT(id) DO UPDATE SET body=excluded.body",
                ("$id", existing.Id),
                ("$body", JsonSerializer.Serialize(o, Util.Json))
            );
            Upsert(raw, scan);
            Commit();
        }
        catch
        {
            Rollback();
            throw;
        }
    }

    // Columns every sample read selects: the record, its manual overrides and what analysis of the
    // current file detected. Analysis of an older version of the file is ignored.
    private const string SampleColumns =
        "SELECT s.body,o.body,a.bpm,a.musical_key FROM samples s LEFT JOIN overrides o ON s.id=o.id "
        + "LEFT JOIN analysis a ON a.id=s.id AND a.signature=(s.size||':'||s.modified)";

    private IEnumerable<Sample> Read(string sql, params (string, object?)[] args)
    {
        using var c = Cmd(sql, args);
        using var r = c.ExecuteReader();

        while (r.Read())
        {
            var item = Apply(
                JsonSerializer.Deserialize<Sample>(r.GetString(0), Util.Json)!,
                r.IsDBNull(1)
                    ? new()
                    : JsonSerializer.Deserialize<Dictionary<string, string>>(
                        r.GetString(1),
                        Util.Json
                    )!
            );
            List<string> detected = [];
            if (item.Bpm == null && !r.IsDBNull(2))
            {
                item = item with { Bpm = r.GetDouble(2), Evidence = item.Evidence + "; detected tempo" };
                detected.Add("bpm");
            }
            if (string.IsNullOrEmpty(item.Key) && !r.IsDBNull(3))
            {
                item = item with { Key = r.GetString(3), Evidence = item.Evidence + "; detected key" };
                detected.Add("key");
            }
            yield return detected.Count > 0 ? item with { Detected = detected } : item;
        }
    }

    public IEnumerable<Sample> Search(string query, bool includePatches = false)
    {
        var where = new List<string>();
        var args = new List<(string, object?)>();
        var order = "s.library,s.relative";

        if (!includePatches)
            where.Add("s.kind='audio'");

        foreach (Match match in Regex.Matches(query, @"(?:[^\s""]|""[^""]*"")+"))
        {
            var token = match.Value.Replace("\"", "");
            bool not = token.StartsWith('-');
            if (not)
                token = token[1..];

            int colon = token.IndexOf(':');
            string field = colon > 0 ? token[..colon] : "";
            string value = colon > 0 ? token[(colon + 1)..] : token;
            if (string.IsNullOrWhiteSpace(value))
                continue;

            string param = "$p" + args.Count;
            string clause;
            string? column = field switch
            {
                "type" => "type",
                "library" => "library",
                "instrument" or "sound" => "instrument",
                "key" => "musical_key",
                "kind" => "kind",
                "note" => "note",
                "bpm" => "bpm",
                "duration" => "duration",
                "channels" => "channels",
                _ => null,
            };

            // Detected tempo and key stand in where the sample has none of its own.
            string Column(string c) =>
                c switch
                {
                    "bpm" => "COALESCE(s.bpm,a.bpm)",
                    "musical_key" => "COALESCE(NULLIF(s.musical_key,''),a.musical_key)",
                    _ => "s." + c,
                };

            if (column is "note" or "bpm" or "duration" or "channels")
            {
                if (value.Contains(".."))
                {
                    var parts = value.Split("..", StringSplitOptions.None);
                    if (parts.Length != 2)
                        throw new ArgumentException("Invalid range");

                    clause = $"{Column(column)} BETWEEN {param} AND {param}b";
                    args.Add((param, double.Parse(parts[0], CultureInfo.InvariantCulture)));
                    args.Add((param + "b", double.Parse(parts[1], CultureInfo.InvariantCulture)));
                }
                else
                {
                    var m = Regex.Match(value, @"^(>=|<=|>|<|=)?(.+)$");
                    clause =
                        $"{Column(column)} {(m.Groups[1].Success ? m.Groups[1].Value : "=")} {param}";
                    args.Add(
                        (param, double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))
                    );
                }
            }
            else if (column != null)
            {
                clause = $"{Column(column)} = {param} COLLATE NOCASE";
                args.Add((param, value));
            }
            else if (field is "fav" or "favourite" or "favorite")
            {
                bool yes = value.ToLowerInvariant() switch
                {
                    "yes" or "true" or "1" => true,
                    "no" or "false" or "0" => false,
                    _ => throw new ArgumentException("Use fav:yes or fav:no"),
                };
                clause = (yes ? "" : "NOT ") + "EXISTS(SELECT 1 FROM overrides f WHERE f.id=s.id AND json_extract(f.body,'$.favourite') IS NOT NULL)";
            }
            else if (field == "pack")
            {
                clause = $"instr(lower(s.relative),lower({param})) > 0";
                args.Add((param, value));
            }
            else if (field.Length > 0)
                throw new ArgumentException("Unknown search field: " + field);
            else
            {
                // Words match as prefixes of stemmed words ("hindustan", "strings"), and
                // longer fragments anywhere in a name.
                clause =
                    $"(s.rowid IN (SELECT rowid FROM search_index WHERE search_index MATCH {param})"
                    + (value.Length >= 3 ? $" OR instr(lower(s.name),lower({param}s)) > 0)" : ")");
                args.Add((param, "\"" + value.TrimEnd('*').Replace("\"", "\"\"") + "\"*"));
                if (value.Length >= 3)
                    args.Add((param + "s", value.TrimEnd('*')));
            }

            where.Add(not ? $"NOT ({clause})" : clause);
        }

        return Read(
            SampleColumns
                + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "")
                + " ORDER BY "
                + order,
            args.ToArray()
        );
    }

    public static void ValidateSnapshot(string path)
    {
        using var conn = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString()
        );

        conn.Open();
        using var c = conn.CreateCommand();
        c.CommandText = "PRAGMA user_version";
        if (Convert.ToInt32(c.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
            throw new IOException("Not a supported SampleLib snapshot");

        c.CommandText = "PRAGMA quick_check";
        if ((string?)c.ExecuteScalar() != "ok")
            throw new IOException("Snapshot integrity check failed");

        c.CommandText = "SELECT count(*) FROM samples";
        _ = c.ExecuteScalar();
        c.CommandText = "SELECT count(*) FROM libraries";
        _ = c.ExecuteScalar();
    }

    public long Count() =>
        Convert.ToInt64(Scalar("SELECT count(*) FROM samples"), CultureInfo.InvariantCulture);

    public string? Converted(string key) =>
        Scalar("SELECT output FROM conversions WHERE signature=$k", ("$k", key)) as string;

    public void Converted(string key, string output) =>
        Execute(
            "INSERT OR REPLACE INTO conversions VALUES($k,$o,$d)",
            ("$k", key),
            ("$o", output),
            ("$d", DateTime.UtcNow.ToString("O"))
        );

    public sealed record StoredPatch(string Signature, PatchMap Map);

    public Dictionary<string, StoredPatch> PatchMaps()
    {
        using var c = Cmd("SELECT id,signature,body FROM patch_maps");
        using var r = c.ExecuteReader();
        var result = new Dictionary<string, StoredPatch>();
        while (r.Read())
            if (JsonSerializer.Deserialize<PatchMap>(r.GetString(2), Util.Json) is { } map)
                result[r.GetString(0)] = new(r.GetString(1), map);
        return result;
    }

    public void RemovePatchMap(string id) => Execute("DELETE FROM patch_maps WHERE id=$id", ("$id", id));

    public void PatchMap(string id, string signature, PatchMap map) =>
        Execute(
            "INSERT OR REPLACE INTO patch_maps VALUES($id,$sig,$body)",
            ("$id", id),
            ("$sig", signature),
            ("$body", JsonSerializer.Serialize(map, Util.Json))
        );

    public void Export(string path)
    {
        if (File.Exists(path))
            throw new IOException("Backup already exists");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        using var dst = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()
        );
        dst.Open();
        db.BackupDatabase(dst);
    }

    public static string Signature(Sample s) => s.Size + ":" + s.Modified;

    // Samples whose current file has no analysis at this version.
    public HashSet<string> Analysed()
    {
        using var c = Cmd(
            "SELECT a.id FROM analysis a JOIN samples s ON s.id=a.id AND a.signature=(s.size||':'||s.modified) WHERE a.version=$v",
            ("$v", Analysis.Version)
        );
        using var r = c.ExecuteReader();
        var result = new HashSet<string>();
        while (r.Read())
            result.Add(r.GetString(0));
        return result;
    }

    public void SaveAnalysis(Sample s, Analysis.Result result) =>
        Execute(
            "INSERT OR REPLACE INTO analysis VALUES($id,$sig,$v,$content,$bpm,$key,$features)",
            ("$id", s.Id),
            ("$sig", Signature(s)),
            ("$v", Analysis.Version),
            ("$content", result.Content),
            ("$bpm", result.Bpm),
            ("$key", result.Key),
            ("$features", JsonSerializer.Serialize(result.Features))
        );

    public sealed record Measured(string Content, double[] Features);

    // Fingerprints and feature vectors of the current files, by sample ID.
    public Dictionary<string, Measured> Measurements()
    {
        using var c = Cmd(
            "SELECT a.id,a.content,a.features FROM analysis a JOIN samples s ON s.id=a.id AND a.signature=(s.size||':'||s.modified)"
        );
        using var r = c.ExecuteReader();
        var result = new Dictionary<string, Measured>();
        while (r.Read())
            result[r.GetString(0)] = new(r.GetString(1), JsonSerializer.Deserialize<double[]>(r.GetString(2)) ?? []);
        return result;
    }

    // A sample by its library and path, or null when it is not catalogued.
    public string? Find(string library, string relative) =>
        Scalar(
            "SELECT id FROM samples WHERE library=$lib AND relative=$rel",
            ("$lib", library),
            ("$rel", relative)
        ) as string;

    public sealed record CopyRecord(
        string Path,
        string Source,
        string? Id,
        string? Library,
        string? Relative,
        string Copied
    );

    public void RecordCopy(string path, string source, string? id, string? library, string? relative, long size, string hash) =>
        Execute(
            """
            INSERT INTO copies VALUES($path,$source,$id,$lib,$rel,$size,$hash,$copied)
            ON CONFLICT(path) DO UPDATE SET size=excluded.size,hash=excluded.hash,
               id=COALESCE(copies.id,excluded.id),library=COALESCE(copies.library,excluded.library),
               relative=COALESCE(copies.relative,excluded.relative)
            """,
            ("$path", path),
            ("$source", source),
            ("$id", id),
            ("$lib", library),
            ("$rel", relative),
            ("$size", size),
            ("$hash", hash),
            ("$copied", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture))
        );

    public CopyRecord? CopyOrigin(string path)
    {
        using var c = Cmd("SELECT path,source,id,library,relative,copied FROM copies WHERE path=$path", ("$path", path));
        using var r = c.ExecuteReader();
        if (!r.Read())
            return null;
        string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        return new(r.GetString(0), r.GetString(1), Text(2), Text(3), Text(4), r.GetString(5));
    }

    public void Dispose() => db.Dispose();
}
