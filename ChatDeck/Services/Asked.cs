using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace ChatDeck.Services;

/// <summary>
/// What another program asks of ChatDeck with a second start of it ("--ask why is the sky blue"). The request is left as a file for the
/// ChatDeck that is running; without one, the start that brought it goes on in the tray and does it.
/// </summary>
internal static class Asked
{
    private static readonly string[] Known = ["--ask"];
    /// <summary>One that waited longer than this is not wanted any more.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(2);
    private static FileSystemWatcher? _watcher;

    private static string Folder => Path.Combine(Paths.Data, "asked");

    public static bool Is(string[] args) => args.Length > 0 && Known.Contains(args[0], StringComparer.OrdinalIgnoreCase);

    /// <summary>The start's arguments without the request, so that a restart (an update) does not ask twice.</summary>
    public static string[] Rest(string[] args) => Is(args) ? ["--tray"] : args;

    public static void Leave(string[] args)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, DateTime.UtcNow.Ticks.ToString("x16") + "-" + Environment.ProcessId + ".json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(args));
            File.Move(path + ".tmp", path);
        }
        catch (Exception e) { Log.Write(e, "Request"); }
    }

    /// <summary>Does what was asked before now, and from now on.</summary>
    public static void Watch(Dispatcher ui, Action<string[]> act)
    {
        void Look()
        {
            foreach (var file in Directory.GetFiles(Folder, "*.json").Order(StringComparer.Ordinal))
            {
                try
                {
                    var old = DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > Fresh;
                    var args = JsonSerializer.Deserialize<string[]>(File.ReadAllText(file)) ?? [];
                    File.Delete(file);
                    if (!old && Is(args)) act(args);
                }
                catch (Exception e) { Log.Write(e, "Request"); }
            }
        }
        try
        {
            Directory.CreateDirectory(Folder);
            _watcher = new FileSystemWatcher(Folder, "*.json") { EnableRaisingEvents = true };
            _watcher.Renamed += (_, _) => ui.BeginInvoke(Look);
            ui.BeginInvoke(Look, DispatcherPriority.ApplicationIdle);
        }
        catch (Exception e) { Log.Write(e, "Request watcher"); }
    }
}
