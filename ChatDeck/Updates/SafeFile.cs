using System.IO;

namespace DeckUpdates;

/// <summary>
/// Reading and writing an app's saved files without losing them: a file another program holds for a moment is waited for, one
/// that can't be read is kept aside before anything is saved over it, and writers of the same file don't get in each other's way.
/// </summary>
internal static class SafeFile
{
    private const int Tries = 15;

    /// <summary>
    /// What <paramref name="read"/> makes of the file (default when there's none). When it can't be read, a copy stays next to it
    /// (".broken-" and the time) and the error goes on to the caller.
    /// </summary>
    public static T? Load<T>(string path, Func<string, T?> read)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return File.Exists(path) ? read(path) : default; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < Tries) { Thread.Sleep(100); }
            catch
            {
                KeepAside(path);
                throw;
            }
        }
    }

    private static void KeepAside(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            // (read again before anything was saved: one copy is enough)
            foreach (var kept in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".broken-*"))
                if (new FileInfo(kept).Length == bytes.Length && File.ReadAllBytes(kept).AsSpan().SequenceEqual(bytes)) return;
            File.WriteAllBytes($"{path}.broken-{DateTime.Now:yyyyMMdd-HHmmss}", bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Writes a file whole or not at all, through a temporary file of its own (two writers at once: the last one stays).</summary>
    public static void Write(string path, byte[] bytes)
    {
        var temp = $"{path}.{Guid.NewGuid().ToString("N")[..8]}.tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            for (var attempt = 1; ; attempt++)
            {
                try { File.Move(temp, path, overwrite: true); return; }
                // another writer is putting its own in place right now, or a reader has it open
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < Tries) { Thread.Sleep(20); }
            }
        }
        catch
        {
            try { File.Delete(temp); } catch { }
            throw;
        }
    }

    public static void Write(string path, string text) => Write(path, System.Text.Encoding.UTF8.GetBytes(text));
}
