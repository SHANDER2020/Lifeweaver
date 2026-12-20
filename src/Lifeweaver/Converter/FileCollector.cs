namespace Lifeweaver.Converter;

/// <summary>Turns dropped or picked paths (files and folders) into the list of files to look at.</summary>
public static class FileCollector
{
    static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        // Junctions and symlinks are not followed (no loops, no wandering off the folder); hidden/system files skipped.
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
        ReturnSpecialDirectories = false,
    };

    /// <summary>
    /// Every file among <paramref name="paths"/> and, for folders, every file under them (recursively), as full paths
    /// in a stable order: files as given, each folder's files sorted. Duplicates (also against
    /// <paramref name="alreadyListed"/>) and paths that do not exist are left out.
    /// </summary>
    public static List<string> Expand(IEnumerable<string> paths, IEnumerable<string>? alreadyListed = null, CancellationToken cancel = default)
    {
        var seen = new HashSet<string>(alreadyListed ?? [], StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        void Add(string file)
        {
            string full = Path.GetFullPath(file);
            if (seen.Add(full)) result.Add(full);
        }

        foreach (var raw in paths)
        {
            cancel.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string path;
            try { path = Path.GetFullPath(raw); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }

            if (File.Exists(path)) Add(path);
            else if (Directory.Exists(path))
            {
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(path, "*", Recursive).Order(StringComparer.OrdinalIgnoreCase).ToList(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                foreach (var f in files)
                {
                    cancel.ThrowIfCancellationRequested();
                    Add(f);
                }
            }
        }
        return result;
    }
}
