namespace WhiteboardPro.Core.IO;

/// <summary>Crash-safe file writes: write a temp file, flush it to disk, then rename over the target.</summary>
public static class AtomicFile
{
    public static void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            fs.Write(data);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }

    public static void WriteAllText(string path, string text) => WriteAllBytes(path, System.Text.Encoding.UTF8.GetBytes(text));

    /// <summary>Reads a file written by <see cref="WriteAllBytes"/>, recovering a finished temp file if the rename never happened.</summary>
    public static string? ReadAllText(string path)
    {
        try
        {
            if (File.Exists(path)) return File.ReadAllText(path);
            var tmp = path + ".tmp";
            if (File.Exists(tmp)) return File.ReadAllText(tmp);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }
}
