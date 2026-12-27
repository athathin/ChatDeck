using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace DeckUpdates;

/// <summary>
/// Shows files in the program the user opens folders with: File Explorer, or whatever they put in its place. That one always runs
/// with the user's own rights, also when this app runs as administrator: then the desktop starts it.
/// </summary>
public static class FolderWindow
{
    private const string Argument = "--show-in-folder";

    /// <summary>First thing in Main: true when this start was only to show a file (see <see cref="Show"/>).</summary>
    public static bool Asked(string[] args)
    {
        if (args is not [Argument, var path]) return false;
        path = path.TrimEnd('"');   // ("C:\" in quotes arrives as C:")
        Select(path.EndsWith(':') ? path + "\\" : path);
        return true;
    }

    /// <summary>Opens the folder of a file (or folder) with it selected. Doesn't wait for it.</summary>
    public static void Show(string path)
    {
        if (!Admin.IsAdmin) { InBackground(() => Select(path)); return; }
        InBackground(() => { if (!AsUser(Environment.ProcessPath!, $"{Argument} \"{path}\"")) WithExplorer(path); });
    }

    /// <summary>Opens a folder. Doesn't wait for it.</summary>
    public static void Open(string folder)
    {
        if (Admin.IsAdmin) InBackground(() => { if (!AsUser(folder)) Process.Start(Admin.Explorer, $"\"{folder}\"").Dispose(); });
        else Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>Has the desktop start something, which gives it the user's own rights. False when there is no desktop to ask.</summary>
    public static bool AsUser(string file, string args = "")
    {
        try
        {
            AllowSetForegroundWindow(-1);
            var windows = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!;
            object?[] find = [0, null, 8, 0, 1];   // the desktop, as an object
            var byRef = new ParameterModifier(5);
            byRef[3] = true;
            var desktop = windows.GetType().InvokeMember("FindWindowSW", BindingFlags.InvokeMethod, null, windows, find, [byRef], null, null);
            var shell = Get(Get(desktop, "Document"), "Application");
            if (shell is null) return false;
            shell.GetType().InvokeMember("ShellExecute", BindingFlags.InvokeMethod, null, shell, [file, args, "", "", 1]);
            return true;
        }
        catch (Exception e) when (e is COMException or TargetInvocationException or InvalidCastException or MissingMethodException) { return false; }
    }

    private static object? Get(object? of, string name) => of?.GetType().InvokeMember(name, BindingFlags.GetProperty, null, of, null);

    private static void Select(string path)
    {
        var item = IntPtr.Zero;
        try
        {
            AllowSetForegroundWindow(-1);   // the other program may come to the front
            if (SHParseDisplayName(path, IntPtr.Zero, out item, 0, out _) != 0 || SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0) != 0) WithExplorer(path);
        }
        finally { Marshal.FreeCoTaskMem(item); }
    }

    private static void WithExplorer(string path)
    {
        try { Process.Start(Admin.Explorer, $"/select,\"{path}\"").Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException) { /* nothing left to show it with */ }
    }

    /// <summary>On a thread as Windows' shell wants it: the other program may take its time to answer.</summary>
    private static void InBackground(Action action)
    {
        var thread = new Thread(() => { try { action(); } catch { /* it couldn't be opened */ } }) { IsBackground = true, Name = "Show in folder" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr item, uint ask, out uint got);
    [DllImport("shell32.dll")] private static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr items, uint flags);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);
}
