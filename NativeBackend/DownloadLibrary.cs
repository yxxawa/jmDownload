using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace DesktopShell.NativeBackend;

// On-disk metadata always names the item and stores paths relative to its output.
// A title, a nonempty directory, or a marker filename alone is not proof of ownership.
internal static class DownloadLibrary
{
    internal const string Marker = ".jm-complete.json";
    private sealed record ImageManifest(string ItemId, Dictionary<string, List<string>> Pages);
    private sealed record ArchiveFile(string Name, string Digest);
    private sealed record Receipt(string ItemId, string Mode, List<string> Chapters, List<ArchiveFile> Files);

    private static void Save<T>(string path, T value)
    {
        OutputPaths.CheckLink(path);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(tmp, JsonSerializer.Serialize(value)); File.Move(tmp, path, true); }
        finally { File.Delete(tmp); }
    }

    internal static void Mark(string dir, string itemId, Dictionary<string, List<string>> pages)
        => Save(Path.Combine(dir, Marker), new ImageManifest(itemId,
            pages.ToDictionary(p => p.Key, p => p.Value.Select(f => Path.GetRelativePath(dir, f)).ToList())));

    internal static Dictionary<string, List<string>> ReadWritten(string dir) =>
        JsonSerializer.Deserialize<ImageManifest>(File.ReadAllText(Path.Combine(dir, Marker)))!.Pages.ToDictionary(
            p => p.Key, p => p.Value.Select(f => OutputPaths.Child(dir, f)).ToList());

    internal sealed record ImageSet(string Dir, Dictionary<string, List<string>> Pages, bool Complete);
    internal static ImageSet? FindImages(string root, string itemId, AlbumDetailDto album, string title, CancellationToken token)
    {
        ImageSet? repair = null;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            token.ThrowIfCancellationRequested();
            if (Path.GetFileName(dir).StartsWith(".jmdownload_", StringComparison.Ordinal)) continue;
            try
            {
                OutputPaths.CheckLink(dir);
                var marker = OutputPaths.Child(dir, Marker);
                if (!File.Exists(marker)) continue;
                var json = File.ReadAllText(marker);
                var m = JsonSerializer.Deserialize<ImageManifest>(json);
                Dictionary<string, List<string>>? pages;
                if (m?.ItemId is not null)
                {
                    if (m.ItemId != itemId) continue;
                    pages = m.Pages;
                }
                else
                {
                    // v1: accept only the exact title AND an exact set of chapter IDs;
                    // its absolute paths must still resolve under this very directory.
                    if (Path.GetFileName(dir) != title) continue;
                    pages = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json);
                }
                if (pages == null || pages.Count != album.Chapters.Count ||
                    !album.Chapters.All(c => pages.TryGetValue(c.Id, out var list) && list is { Count: > 0 })) continue;
                var resolved = pages.ToDictionary(p => p.Key, p => p.Value.Select(f =>
                    OutputPaths.Child(dir, m?.ItemId == null ? Path.GetRelativePath(dir, f) : f)).ToList());
                var files = resolved.Values.SelectMany(v => v).ToList();
                bool complete = files.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Count() == files.Count &&
                    files.All(f => { token.ThrowIfCancellationRequested(); return File.Exists(f) && JmImageDecoder.IsUsableImage(f); });
                var found = new ImageSet(dir, resolved, complete);
                if (complete) return found;
                repair ??= found;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        }
        return repair;
    }

    private static string ReceiptPath(string root, string id, string mode) => OutputPaths.Child(root, $".jm-export-{id}-{mode}.json");
    private static string Digest(string path) { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)); }
    internal static List<string>? ReadExport(string root, string id, string mode, AlbumDetailDto album)
    {
        try
        {
            var path = ReceiptPath(root, id, mode);
            if (!File.Exists(path)) return null;
            var r = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(path));
            var expected = mode == "chapters" ? album.Chapters.Count : 1;
            if (r?.ItemId != id || r.Mode != mode || r.Chapters == null || !r.Chapters.SequenceEqual(album.Chapters.Select(c => c.Id)) ||
                r.Files == null || r.Files.Count != expected) return null;
            var files = new List<string>();
            foreach (var file in r.Files)
            {
                if (file == null || string.IsNullOrEmpty(file.Name) || Path.GetFileName(file.Name) != file.Name ||
                    !file.Name.EndsWith(mode == "zip" ? ".zip" : ".pdf", StringComparison.OrdinalIgnoreCase)) return null;
                var f = OutputPaths.Child(root, file.Name);
                if (!File.Exists(f) || new FileInfo(f).Length == 0 || Digest(f) != file.Digest) return null;
                files.Add(f);
            }
            return files;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }
    internal static void RecordExport(string root, string id, string mode, AlbumDetailDto album, List<string> files)
        => Save(ReceiptPath(root, id, mode), new Receipt(id, mode, album.Chapters.Select(c => c.Id).ToList(),
            files.Select(f => new ArchiveFile(Path.GetFileName(f), Digest(f))).ToList()));

    internal static string Publish(string source, string root, string name, string? extension = null)
    {
        // Move, never overwrite. Collisions (including concurrent albums with the
        // same sanitized title) choose a new name rather than touching existing data.
        var safe = ArtifactTools.SafeFilename(name);
        for (int n = 1; ; n++)
        {
            var leaf = (n == 1 ? safe : $"{safe} ({n})") + extension;
            var dest = Path.Combine(root, leaf);
            if (File.Exists(dest) || Directory.Exists(dest)) continue;
            try
            {
                if (extension == null) Directory.Move(source, dest); else File.Move(source, dest);
                return dest;
            }
            catch (IOException) when (File.Exists(dest) || Directory.Exists(dest)) { }
        }
    }
}
