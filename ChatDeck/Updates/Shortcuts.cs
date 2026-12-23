using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace DeckUpdates;

/// <summary>
/// An app's own shortcuts on the desktop and in the Start menu, the same way in every Deck app (Settings › System) and in
/// AppDeck's ⋯ menu. A shortcut counts as the app's when it has the app's name and starts its program.
/// (IShellLink itself, not WScript.Shell: that one loses letters outside Windows' own code page, in a user's folder say.)
/// </summary>
public static class Shortcuts
{
    public static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    public static string StartMenu => Environment.GetFolderPath(Environment.SpecialFolder.Programs);

    private static string FileIn(string folder, string name) => Path.Combine(folder, name + ".lnk");

    /// <summary>Is there a shortcut with this name to this program in the folder?</summary>
    public static bool Exists(string folder, string name, string exe) =>
        string.Equals(Target(FileIn(folder, name)), exe, StringComparison.OrdinalIgnoreCase);

    /// <summary>Makes the shortcut (one with the same name is replaced).</summary>
    public static void Create(string folder, string name, string exe, string args = "")
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(exe);
            link.SetArguments(args);
            link.SetWorkingDirectory(Path.GetDirectoryName(exe) ?? "");
            link.SetIconLocation(exe, 0);
            Directory.CreateDirectory(folder);
            ((IPersistFile)link).Save(FileIn(folder, name), true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    /// <summary>Takes the shortcut away, if it's this program's.</summary>
    public static void Remove(string folder, string name, string exe)
    {
        if (Exists(folder, name, exe)) File.Delete(FileIn(folder, name));
    }

    /// <summary>The program a .lnk starts, or null (no such file, not a shortcut to a file).</summary>
    public static string? Target(string lnk)
    {
        if (!File.Exists(lnk)) return null;
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(lnk, 0);
            var path = new StringBuilder(1024);
            link.GetPath(path, path.Capacity, IntPtr.Zero, 0);
            return path.Length > 0 ? path.ToString() : null;
        }
        catch { return null; }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    // (every method up to the last one used, in the interface's order)
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr findData, uint flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder folder, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string file, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string file, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
