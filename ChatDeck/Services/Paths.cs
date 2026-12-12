using System.IO;
using System.Text.Json;

namespace ChatDeck.Services;

internal static class Paths
{
    private static (string? Env, string Dir)? _data;

    /// <summary>%AppData%\ChatDeck, or CHATDECK_DATA (tests). Created the first time it's asked for.</summary>
    public static string Data
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("CHATDECK_DATA");
            if (_data is { } d && d.Env == env) return d.Dir;
            var dir = string.IsNullOrWhiteSpace(env)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChatDeck")
                : env;
            Directory.CreateDirectory(dir);
            _data = (env, dir);
            return dir;
        }
    }

    /// <summary>Writes a file whole or not at all (a temp file, then moved over it): a crash never leaves half a file.</summary>
    public static void WriteAtomic(string path, string text)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }

    public static string Settings => Path.Combine(Data, "settings.json");
    public static string Chats
    {
        get
        {
            var dir = Path.Combine(Data, "chats");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
    /// <summary>Pictures sent with messages (made smaller, named by their content).</summary>
    public static string Files
    {
        get
        {
            var dir = Path.Combine(Data, "files");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
    public static string ErrorLog => Path.Combine(Data, "error.log");
    /// <summary>Left by "ChatDeck.exe --quit"; the running ChatDeck exits when it appears.</summary>
    public static string QuitRequest => Path.Combine(Data, "quit.request");

    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
}

internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(Exception error, string where) => Write($"{where}: {error}");

    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                var path = Paths.ErrorLog;
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
