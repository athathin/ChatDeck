using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace ChatDeck.Services;

/// <summary>
/// Tools that reach the PC (user, 2026-12-12: "full access to the PC"). Looking (folders, files, the disk, what runs, the system)
/// happens on its own; anything that changes the PC (writing, moving, deleting, running a command, opening something) first asks the
/// user through <c>approve</c>, and is refused when there's no one to ask. Deleting goes to the Recycle Bin.
/// </summary>
internal static class PcTools
{
    /// <summary>The most text one tool result gives back (the chat window is 8K tokens).</summary>
    internal const int MaxResult = 6000;
    private const int MaxFound = 60;

    /// <summary>The tools that change something: these ask first.</summary>
    public static readonly HashSet<string> Changing = ["write_file", "move_path", "delete_path", "make_folder", "run_command", "open"];
    public static readonly HashSet<string> All = ["list_folder", "read_file", "find_files", "running_programs", "system_info", .. Changing];

    public static IEnumerable<JsonObject> Definitions() =>
    [
        Tools.Tool("list_folder", "List what is in a folder on the user's PC: subfolders, files, their sizes and dates.",
            ("path", "The folder, e.g. C:\\Users\\me\\Downloads, or Desktop, Documents, Downloads")),
        Tools.Tool("read_file", "Read a file on the user's PC (text, code, PDF or Word document).",
            ("path", "The file's full path")),
        Tools.Tool("find_files", "Find files and folders by name on the user's PC. * and ? work as wildcards.",
            ("name", "The name or part of it, e.g. *.pdf or report"), ("folder", "Where to look (the user's folder when empty)")),
        Tools.Tool("running_programs", "The programs running now on the user's PC, with their memory use and window titles."),
        Tools.Tool("system_info", "The user's PC: Windows version, processor, memory, drives and free space, user and folder names."),
        Tools.Tool("write_file", "Create or overwrite a text file on the user's PC. The user is asked first.",
            ("path", "The file's full path"), ("content", "The whole text of the file")),
        Tools.Tool("move_path", "Move or rename a file or folder. The user is asked first.",
            ("from", "The current full path"), ("to", "The new full path")),
        Tools.Tool("delete_path", "Move a file or folder to the Recycle Bin. The user is asked first.",
            ("path", "The full path")),
        Tools.Tool("make_folder", "Create a folder. The user is asked first.",
            ("path", "The folder's full path")),
        Tools.Tool("run_command", "Run a PowerShell command on the user's PC and get its output (up to 60 seconds). The user is asked first. Use it for anything the other tools can't do.",
            ("command", "The PowerShell command")),
        Tools.Tool("open", "Open a file, folder, program or web address on the user's PC, as a double-click would. The user is asked first.",
            ("target", "A path, a program name like notepad, or a web address"))
    ];

    /// <summary>What the model is told about the PC, so it uses real paths.</summary>
    public static string Brief()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return "You run on the user's Windows PC and can look at and change it with your tools (list_folder, read_file, find_files, " +
               "running_programs, system_info, write_file, move_path, delete_path, make_folder, run_command, open). Use them instead of " +
               "guessing or telling the user to do it. Changes are shown to the user to allow first; if one is denied, don't try it another way. " +
               $"User: {Environment.UserName}. User folder: {home}. Desktop: {Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)}. " +
               $"Documents: {Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)}. Downloads: {Path.Combine(home, "Downloads")}.";
    }

    /// <summary>Runs one PC tool. <paramref name="approve"/> (title, details) says whether the user allows a change.</summary>
    public static async Task RunAsync(ToolUse use, Func<string, string> arg, Func<string, string, Task<bool>>? approve, CancellationToken cancel)
    {
        if (Changing.Contains(use.Name))
        {
            var (title, details) = Ask(use.Name, arg);
            use.Input = details;
            if (approve is null) { use.Result = "Not allowed here: changes can only be made from a chat in ChatDeck's window."; return; }
            if (!await approve(title, details)) { use.Result = "The user denied this. Don't do it; ask them what they want instead."; use.Denied = true; return; }
        }
        use.Result = use.Name switch
        {
            "list_folder" => ListFolder(use.Input = Full(arg("path"))),
            "read_file" => ReadFile(use.Input = Full(arg("path"))),
            "find_files" => await Task.Run(() => Find(use.Input = arg("name"), arg("folder"), cancel), cancel),
            "running_programs" => await Task.Run(Running, cancel),
            "system_info" => await Task.Run(SystemInfo, cancel),
            "write_file" => Write(Full(arg("path")), arg("content")),
            "move_path" => Move(Full(arg("from")), Full(arg("to"))),
            "delete_path" => Delete(Full(arg("path"))),
            "make_folder" => MakeFolder(Full(arg("path"))),
            "run_command" => await RunCommandAsync(arg("command"), cancel),
            "open" => Open(arg("target")),
            _ => $"There is no tool called {use.Name}."
        };
    }

    /// <summary>The card's title and what it shows for a change.</summary>
    internal static (string Title, string Details) Ask(string name, Func<string, string> arg) => name switch
    {
        "write_file" => (File.Exists(Full(arg("path"))) ? "Overwrite this file?" : "Create this file?", Full(arg("path")) + "\n\n" + Cut(arg("content"), 1500)),
        "move_path" => ("Move this?", Full(arg("from")) + "\n→ " + Full(arg("to"))),
        "delete_path" => NoBin(Full(arg("path"))) is { } why ? ("Delete this for good?", Full(arg("path")) + "\n\n" + why) : ("Move this to the Recycle Bin?", Full(arg("path"))),
        "make_folder" => ("Create this folder?", Full(arg("path"))),
        "run_command" => ("Run this command?", arg("command")),
        "open" => ("Open this?", arg("target")),
        _ => (name, "")
    };

    public static string Describe(ToolUse use)
    {
        var first = use.Input.Split('\n')[0];
        var line = use.Name switch
        {
            "list_folder" => "Looked in " + first,
            "read_file" => "Read " + first,
            "find_files" => $"Searched for \"{first}\"",
            "running_programs" => "Looked at the running programs",
            "system_info" => "Looked at the system",
            "write_file" => "Wrote " + first,
            "move_path" => "Moved " + first,
            "delete_path" => "Recycled " + first,
            "make_folder" => "Created the folder " + first,
            "run_command" => "Ran: " + first,
            "open" => "Opened " + first,
            _ => use.Name
        };
        if (use.Denied)
            line = use.Name switch
            {
                "write_file" => "write " + first,
                "move_path" => "move " + first,
                "delete_path" => "put " + first + " in the Recycle Bin",
                "make_folder" => "create the folder " + first,
                "run_command" => "run: " + first,
                "open" => "open " + first,
                _ => line
            };
        return use.Denied ? "You didn't allow it to " + line : line;
    }

    /// <summary>A path as the model gave it, made whole: "Desktop", "~\x", quotes and %VARS% are understood.</summary>
    internal static string Full(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"', '\''));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (path == "~" || path.StartsWith("~\\") || path.StartsWith("~/")) path = home + path[1..];
        var first = path.Split('\\', '/')[0];
        var known = first.ToLowerInvariant() switch
        {
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "downloads" => Path.Combine(home, "Downloads"),
            "pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            _ => null
        };
        if (known is not null && !Path.IsPathRooted(path)) path = known + path[first.Length..];
        if (path.Length == 0) return home;
        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(home, path));
    }

    internal static string Cut(string text, int max = MaxResult) =>
        text.Length <= max ? text : text[..max] + $"\n… ({text.Length - max:N0} more characters left out)";

    private static string Size(long bytes) => bytes switch
    {
        < 1000 => $"{bytes} B",
        < 1_000_000 => $"{bytes / 1e3:0.#} KB",
        < 1_000_000_000 => $"{bytes / 1e6:0.#} MB",
        _ => $"{bytes / 1e9:0.##} GB"
    };

    private static string ListFolder(string path)
    {
        var dir = new DirectoryInfo(path);
        if (!dir.Exists) return File.Exists(path) ? $"{path} is a file, not a folder." : $"There is no folder {path}.";
        var text = new StringBuilder($"{dir.FullName}\n");
        var folders = dir.EnumerateDirectories().OrderBy(d => d.Name).ToList();
        var files = dir.EnumerateFiles().OrderBy(f => f.Name).ToList();
        foreach (var d in folders.Take(150)) text.AppendLine($"[folder] {d.Name}");
        foreach (var f in files.Take(250)) text.AppendLine($"{f.Name}  ({Size(f.Length)}, {f.LastWriteTime:yyyy-MM-dd HH:mm})");
        if (folders.Count > 150 || files.Count > 250) text.AppendLine("… (more left out)");
        text.Append($"{folders.Count} folders, {files.Count} files.");
        return Cut(text.ToString());
    }

    private static string ReadFile(string path)
    {
        if (Directory.Exists(path)) return ListFolder(path);
        if (!File.Exists(path)) return $"There is no file {path}.";
        if (Attachments.IsImageFile(path)) return $"{path} is a picture ({Size(new FileInfo(path).Length)}); it can't be read as text.";
        try { return Cut(Attachments.Read(path).Text); }
        catch (InvalidDataException e) { return e.Message; }
    }

    private static string Find(string name, string folder, CancellationToken cancel)
    {
        var root = folder.Trim().Length == 0 ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : Full(folder);
        if (!Directory.Exists(root)) return $"There is no folder {root}.";
        var pattern = name.Contains('*') || name.Contains('?') ? name : $"*{name}*";
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint };
        var found = new List<string>();
        var watch = Stopwatch.StartNew();
        var skipTemp = !root.Contains("\\AppData\\Local\\Temp", StringComparison.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFileSystemEntries(root, pattern, options))
        {
            cancel.ThrowIfCancellationRequested();
            if (skipTemp && path.Contains("\\AppData\\Local\\Temp\\", StringComparison.OrdinalIgnoreCase)) continue;
            found.Add(path);
            if (found.Count >= MaxFound || watch.Elapsed.TotalSeconds > 20) break;
        }
        if (found.Count == 0) return $"Nothing called {pattern} in {root}.";
        var more = found.Count >= MaxFound ? $"\n(stopped at {MaxFound}; look in a smaller folder for more)" : watch.Elapsed.TotalSeconds > 20 ? "\n(stopped after 20 seconds)" : "";
        return string.Join("\n", found) + more;
    }

    private static string Running()
    {
        var rows = Process.GetProcesses()
            .Select(p =>
            {
                try { return (p.ProcessName, Memory: p.WorkingSet64, Title: p.MainWindowTitle, p.Id); }
                catch { return (p.ProcessName, Memory: 0L, Title: "", p.Id); }
            })
            .GroupBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Count: g.Count(), Memory: g.Sum(p => p.Memory), Titles: g.Select(p => p.Title).Where(t => t.Length > 0).ToList()))
            .OrderByDescending(g => g.Memory)
            .Take(60);
        var text = new StringBuilder("Name, processes, memory, windows:\n");
        foreach (var r in rows)
            text.AppendLine($"{r.Name}  ×{r.Count}  {Size(r.Memory)}" + (r.Titles.Count > 0 ? "  — " + string.Join(" | ", r.Titles) : ""));
        return Cut(text.ToString());
    }

    private static string SystemInfo()
    {
        var text = new StringBuilder();
        text.AppendLine($"Windows: {Environment.OSVersion.VersionString} ({(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")})");
        text.AppendLine($"PC name: {Environment.MachineName}, user: {Environment.UserName}");
        text.AppendLine($"Processor: {Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER")}, {Environment.ProcessorCount} threads");
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        text.AppendLine($"Memory: {Size(memory)}");
        text.AppendLine($"Up for: {TimeSpan.FromMilliseconds(Environment.TickCount64):d\\d\\ h\\h\\ m\\m}");
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady))
            text.AppendLine($"Drive {d.Name} {d.VolumeLabel} ({d.DriveType}, {d.DriveFormat}): {Size(d.AvailableFreeSpace)} free of {Size(d.TotalSize)}");
        text.Append($"User folder: {Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)}");
        return text.ToString();
    }

    private static string Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var existed = File.Exists(path);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return $"{(existed ? "Overwrote" : "Created")} {path} ({content.Length:N0} characters).";
    }

    private static string Move(string from, string to)
    {
        if (Directory.Exists(to) && !Directory.Exists(from)) to = Path.Combine(to, Path.GetFileName(from));
        if (File.Exists(from)) File.Move(from, to);
        else if (Directory.Exists(from)) Directory.Move(from, to);
        else return $"There is nothing at {from}.";
        return $"Moved {from} to {to}.";
    }

    private static string? NoBin(string path) => DeckUpdates.RecycleBin.WhyNot(path, File.Exists(path) ? new FileInfo(path).Length : 0);

    private static string Delete(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return $"There is nothing at {path}.";
        var forGood = NoBin(path) is not null;   // (the card said so)
        if (!DeckUpdates.RecycleBin.Delete(path, forGood)) return $"{path} wasn't deleted (it may be in use, or the user said no).";
        if (forGood) return $"Deleted {path} for good.";
        return $"Moved {path} to the Recycle Bin (it can be restored from there).";
    }

    private static string MakeFolder(string path)
    {
        if (Directory.Exists(path)) return $"{path} is already there.";
        Directory.CreateDirectory(path);
        return $"Created {path}.";
    }

    private static async Task<string> RunCommandAsync(string command, CancellationToken cancel)
    {
        // the command goes in encoded, so no quoting breaks it; output as UTF-8
        var script = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; $ProgressPreference = 'SilentlyContinue'\n" + command;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var start = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("PowerShell didn't start.");
        // read as it comes: a program the command started may keep the output open long after the command is done
        StringBuilder output = new(), errors = new();
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var pumps = Task.WhenAll(Pump(process.StandardOutput, output, reading.Token), Pump(process.StandardError, errors, reading.Token));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var timedOut = false;
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            if (cancel.IsCancellationRequested) throw;
            timedOut = true;
        }
        var text = new StringBuilder();
        reading.CancelAfter(TimeSpan.FromSeconds(2));
        await pumps;
        cancel.ThrowIfCancellationRequested();
        text.Append(output.ToString().TrimEnd());
        var err = errors.ToString().TrimEnd();
        if (err.Length > 0) text.Append((text.Length > 0 ? "\n" : "") + "Errors:\n" + err);
        if (timedOut) text.Append("\n(stopped after 60 seconds)");
        else text.Append((text.Length > 0 ? "\n" : "") + $"(exit code {process.ExitCode})");
        return Cut(text.ToString());
    }

    /// <summary>Reads until the end or until told to stop, keeping no more than could ever be shown.</summary>
    private static async Task Pump(StreamReader from, StringBuilder into, CancellationToken stop)
    {
        var buffer = new char[4096];
        try
        {
            int n;
            while ((n = await from.ReadAsync(buffer.AsMemory(), stop)) > 0)
                if (into.Length < MaxResult * 4) into.Append(buffer, 0, n);
        }
        catch (OperationCanceledException) { }
    }

    private static string Open(string target)
    {
        var t = target.Trim().Trim('"');
        var path = Uri.TryCreate(t, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "mailto" ? t
            : t.Contains('\\') || t.Contains('/') || t.StartsWith('~') || t.StartsWith('%') ? Full(t) : t;
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        return $"Opened {path}.";
    }
}
