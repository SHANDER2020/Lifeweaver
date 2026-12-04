using System.Globalization;

namespace Lifeweaver.Core;

/// <summary>Builds collision-free screenshot file names of the form <c>yyyy-MM-dd_HH-mm-ss[_N].png</c>.</summary>
public static class FileNaming
{
    /// <summary>
    /// First free path in <paramref name="folder"/> for a capture taken at <paramref name="now"/>.
    /// Pure: touches nothing on disk except through <paramref name="exists"/>.
    /// </summary>
    public static string NextPath(string folder, DateTime now, Func<string, bool> exists, string ext = ".png")
    {
        string stem = now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        string path = Path.Combine(folder, stem + ext);
        for (int n = 2; exists(path); n++)
            path = Path.Combine(folder, $"{stem}_{n}{ext}");
        return path;
    }
}
