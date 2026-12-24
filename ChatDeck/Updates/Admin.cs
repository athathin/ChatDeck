using System.Diagnostics;
using System.IO;
using System.Security.Principal;

namespace DeckUpdates;

/// <summary>
/// For the apps that can run as administrator. Any program of the user can write to the app's own folder and to %TEMP%, so an
/// administrator copy must not load or start anything from there: <see cref="Harden"/> moves what .NET unpacks out of %TEMP%, and
/// an app that starts with Windows as administrator does so from a copy in Program Files (<see cref="MakeProtectedCopy"/>).
/// </summary>
public static class Admin
{
    private const string UnpackVariable = "DOTNET_BUNDLE_EXTRACT_BASE_DIR";
    private const string HomeFile = "installed-from.txt";

    public static bool IsAdmin { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    private static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private static string UnpackFolder => Path.Combine(ProgramFiles, "Deck apps", "unpacked");

    /// <summary>A Windows program by its full path (a bare "schtasks.exe" is looked for next to the app first).</summary>
    public static string SystemExe(string name) => Path.Combine(Environment.SystemDirectory, name);
    public static string PowerShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    public static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    // ---------- what .NET unpacks ----------

    /// <summary>
    /// First thing in Main. A one-file program unpacks its native DLLs to %TEMP% and loads them from there: as administrator it
    /// starts again with them in a folder only administrators can change. True: the new one is running, return from Main.
    /// (Main itself runs before any of them is loaded.)
    /// </summary>
    public static bool Harden(string[] args)
    {
        if (!IsAdmin) return false;
#pragma warning disable IL3000 // empty in a one-file program: that's what is asked here
        if (typeof(Admin).Assembly.Location.Length > 0) return false;
#pragma warning restore IL3000
        if (string.Equals(Environment.GetEnvironmentVariable(UnpackVariable), UnpackFolder, StringComparison.OrdinalIgnoreCase))
        {
            // it did its work before Main: the programs this app starts don't get it
            Environment.SetEnvironmentVariable(UnpackVariable, null);
            _ = Task.Run(RemoveOldUnpacked);
            return false;
        }
        try
        {
            Directory.CreateDirectory(UnpackFolder);
            var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            info.Environment[UnpackVariable] = UnpackFolder;
            using var again = Process.Start(info);
            return again is not null;
        }
        catch { return false; }   // it runs as it did before
    }

    /// <summary>Each version unpacks into a folder of its own: the ones of older versions go.</summary>
    private static void RemoveOldUnpacked()
    {
        try
        {
            var used = AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string ?? "";
            var mine = Path.Combine(UnpackFolder, Path.GetFileNameWithoutExtension(Environment.ProcessPath!));
            if (!Directory.Exists(mine) || !used.Contains(mine, StringComparison.OrdinalIgnoreCase)) return;
            foreach (var folder in Directory.GetDirectories(mine))
                if (!used.Contains(folder, StringComparison.OrdinalIgnoreCase))
                    try { Directory.Delete(folder, recursive: true); } catch { /* in use */ }
        }
        catch { /* only tidying up */ }
    }

    // ---------- the copy in Program Files ----------

    /// <summary>Program Files\App: where the copy that starts with Windows as administrator is.</summary>
    public static string ProtectedFolder(string app) => Path.Combine(ProgramFiles, app);
    public static string ProtectedExe(string app) => Path.Combine(ProtectedFolder(app), app + ".exe");

    public static bool IsProtectedCopy(string app) => string.Equals(Environment.ProcessPath, ProtectedExe(app), StringComparison.OrdinalIgnoreCase);

    /// <summary>The app's exe where the user has it: this one, or for the copy in Program Files the one it was made from.</summary>
    public static string HomeExe(string app)
    {
        var exe = Environment.ProcessPath!;
        if (!IsProtectedCopy(app)) return exe;
        try { return File.ReadAllText(Path.Combine(ProtectedFolder(app), HomeFile)).Trim() is { Length: > 0 } home && File.Exists(home) ? home : exe; }
        catch { return exe; }
    }

    /// <summary>Puts this exe in Program Files (or brings the copy there up to date) and returns its path. Needs administrator; throws when it fails.</summary>
    public static string MakeProtectedCopy(string app)
    {
        var target = ProtectedExe(app);
        if (IsProtectedCopy(app)) return target;
#pragma warning disable IL3000
        if (typeof(Admin).Assembly.Location.Length > 0) throw new InvalidOperationException("This is a test build: only the published app can start with Windows as administrator.");
#pragma warning restore IL3000
        var exe = Environment.ProcessPath!;
        Directory.CreateDirectory(ProtectedFolder(app));
        File.WriteAllText(Path.Combine(ProtectedFolder(app), HomeFile), exe);
        if (IsSameFile(exe, target)) return target;   // (not tens of MB again at every start)
        File.Copy(exe, target + ".tmp", overwrite: true);
        File.Move(target + ".tmp", target, overwrite: true);
        return target;
    }

    /// <summary>Whether <paramref name="copy"/> was made from <paramref name="file"/> as it is now: a copy keeps the size and the time.</summary>
    internal static bool IsSameFile(string file, string copy)
    {
        FileInfo a = new(file), b = new(copy);
        return a.Exists && b.Exists && a.Length == b.Length && a.LastWriteTimeUtc == b.LastWriteTimeUtc;
    }

    /// <summary>Removes the copy in Program Files (not while it is the one running).</summary>
    public static void RemoveProtectedCopy(string app)
    {
        if (!IsAdmin || IsProtectedCopy(app) || !File.Exists(ProtectedExe(app))) return;
        try { Directory.Delete(ProtectedFolder(app), recursive: true); } catch { /* the next start tries again */ }
    }

    // ---------- starting others ----------

    /// <summary>Starts a program, or opens a link, with the user's normal rights although this app runs as administrator: Explorer
    /// (which has them) is asked to. Throws when it can't be asked.</summary>
    public static void StartAsUser(string file, string args = "")
    {
        // the desktop's Shell.Application lives in Explorer's own process
        dynamic windows = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), throwOnError: true)!)!;
        object desktop = 0, none = Type.Missing;
        var handle = 0;
        dynamic view = windows.FindWindowSW(ref desktop, ref none, 8 /* SWC_DESKTOP */, ref handle, 1 /* SWFO_NEEDDISPATCH */);
        view.Document.Application.ShellExecute(file, args, Path.GetDirectoryName(file) ?? "", "open", 1);
    }
}
