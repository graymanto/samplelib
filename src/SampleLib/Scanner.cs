using System.Text.Json;

namespace SampleLib;

public sealed record ScanResult(int AddedOrUpdated, int Unchanged, int Errors, int OfflineRoots, PrepareResult? Patches = null);

public static class Scanner
{
    public static ScanResult Scan(
        Catalog catalog,
        Settings settings,
        string? library,
        bool headers,
        bool force
    )
    {
        int updated = 0,
            skipped = 0,
            errors = 0,
            offline = 0;
        var key = Util.Id(
            JsonSerializer.Serialize(
                new
                {
                    settings.Rules,
                    settings.MiddleCOctave,
                    headers,
                    Version = 7,
                },
                Util.Json
            )
        );
        var richKey = Util.Id(
            JsonSerializer.Serialize(
                new
                {
                    settings.Rules,
                    settings.MiddleCOctave,
                    headers = true,
                    Version = 7,
                },
                Util.Json
            )
        );
        var locations = new Locations(settings);

        foreach (var map in settings.Roots.Where(x => library == null || x.Library == library))
        {
            if (!Directory.Exists(map.Path))
            {
                Console.Error.WriteLine("Offline: " + map.Path);
                offline++;
                continue;
            }

            catalog.Begin();
            int batch = 0;

            try
            {
                foreach (var path in Util.Walk(map.Path))
                {
                    var ext = Path.GetExtension(path);
                    if (
                        !Metadata.AudioExtensions.Contains(ext)
                        && !Metadata.PatchFormats.ContainsKey(ext)
                    )
                        continue;

                    try
                    {
                        var f = new FileInfo(path);
                        string rel = Util.SafeRel(
                            (map.Prefix.Length > 0 ? map.Prefix + "/" : "")
                                + Util.Rel(Path.GetRelativePath(map.Path, path))
                        );
                        var id = Util.Id(map.Library + "\n" + rel);

                        if (
                            locations.Resolve(map.Library, rel) is { } preferred
                            && !string.Equals(
                                Path.GetFullPath(path),
                                Path.GetFullPath(preferred),
                                OperatingSystem.IsWindows()
                                    ? StringComparison.OrdinalIgnoreCase
                                    : StringComparison.Ordinal
                            )
                        )
                        {
                            skipped++;
                            continue;
                        }

                        if (
                            !force
                            && (
                                catalog.Unchanged(id, f.Length, f.LastWriteTimeUtc.Ticks, key)
                                || (
                                    !headers
                                    && catalog.Unchanged(
                                        id,
                                        f.Length,
                                        f.LastWriteTimeUtc.Ticks,
                                        richKey
                                    )
                                )
                            )
                        )
                        {
                            skipped++;
                            continue;
                        }

                        catalog.Upsert(
                            Metadata.Describe(map.Library, rel, path, settings, headers),
                            key
                        );
                        updated++;
                        batch++;

                        if (batch >= 1000)
                        {
                            catalog.Commit();
                            catalog.Begin();
                            batch = 0;
                            Console.Error.WriteLine($"Indexed {updated}, unchanged {skipped}");
                        }
                    }
                    catch (Exception ex)
                        when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        errors++;
                        Console.Error.WriteLine($"{path}: {ex.Message}");
                    }
                }

                catalog.Commit();
            }
            catch
            {
                catalog.Rollback();
                throw;
            }
        }

        return new(updated, skipped, errors, offline);
    }
}
