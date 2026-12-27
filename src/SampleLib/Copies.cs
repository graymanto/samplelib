using System.Security.Cryptography;

namespace SampleLib;

// Copies of sample files made for projects or for the shared pool. The originals are never moved
// or changed: a copy goes beside them, and the catalogue records where it came from so the copy can
// still be traced to the sample.
public static class Copies
{
    // status: "copied" (a new file), "existing" (the same audio was already there), "inside" (the
    // source is already in the destination) or "missing" (the source could not be read).
    public sealed record Copied(
        string Source,
        string? Copy,
        string Status,
        string? Id = null,
        string? Library = null,
        string? Relative = null
    );

    // "flat": every file by its own name straight in the folder, as a project's media folder
    // wants. "pool": by library and path inside it, so one sound has one place for every project.
    public static List<Copied> Run(
        Catalog catalog,
        Settings settings,
        IEnumerable<string> files,
        string destination,
        string layout
    )
    {
        if (layout is not ("flat" or "pool"))
            throw new ArgumentException("Layout must be flat or pool");
        destination = Path.GetFullPath(destination);
        Directory.CreateDirectory(destination);
        var result = new List<Copied>();

        foreach (var given in files.Select(Path.GetFullPath).Distinct())
        {
            if (!File.Exists(given))
            {
                result.Add(new(given, null, "missing"));
                continue;
            }

            // Where it came from: a catalogued sample under a library root, or a copy made before.
            var (id, library, relative) = Identify(catalog, settings, given);
            if (Inside(given, destination))
            {
                result.Add(new(given, given, "inside", id, library, relative));
                continue;
            }

            var name = Path.GetFileName(given);
            var target =
                layout == "flat" || library == null || relative == null
                    ? Path.Combine(
                        destination,
                        layout == "pool" ? Path.Combine("other", Util.Id(given)[..12]) : "",
                        name
                    )
                    : Path.Combine(
                        destination,
                        Util.SafeRel(library),
                        Util.SafeRel(relative).Replace('/', Path.DirectorySeparatorChar)
                    );

            // A file already there with the same audio is reused; one with other audio keeps its
            // name, and this copy takes "name 2.wav".
            var hash = Hash(given);
            var status = "copied";
            var stem = Path.GetFileNameWithoutExtension(target);
            var extension = Path.GetExtension(target);
            var folder = Path.GetDirectoryName(target)!;
            for (int n = 2; File.Exists(target); n++)
            {
                if (new FileInfo(target).Length == new FileInfo(given).Length && Hash(target) == hash)
                {
                    status = "existing";
                    break;
                }
                target = Path.Combine(folder, $"{stem} {n}{extension}");
            }

            if (status == "copied")
            {
                Directory.CreateDirectory(folder);
                var temporary = target + ".part-" + Guid.NewGuid().ToString("N")[..8];
                try
                {
                    File.Copy(given, temporary);
                    File.SetLastWriteTimeUtc(temporary, File.GetLastWriteTimeUtc(given));
                    File.Move(temporary, target);
                }
                finally
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
            }

            catalog.RecordCopy(target, given, id, library, relative, new FileInfo(target).Length, hash);
            result.Add(new(given, target, status, id, library, relative));
        }

        return result;
    }

    // The sample a file is, by the library root it sits under, or by the copy it is.
    public static (string? Id, string? Library, string? Relative) Identify(
        Catalog catalog,
        Settings settings,
        string path
    )
    {
        if (catalog.CopyOrigin(path) is { } copy)
            return (copy.Id, copy.Library, copy.Relative);

        foreach (var root in settings.Roots.OrderByDescending(r => r.Path.Length))
        {
            if (!Inside(path, root.Path))
                continue;
            var tail = Util.Rel(Path.GetRelativePath(root.Path, path));
            var relative = root.Prefix.Length == 0 ? tail : root.Prefix + "/" + tail;
            if (catalog.Find(root.Library, relative) is { } id)
                return (id, root.Library, relative);
            return (null, root.Library, relative);
        }

        return (null, null, null);
    }

    private static bool Inside(string path, string folder)
    {
        var relative = Path.GetRelativePath(folder, path);
        return relative != "." && !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
