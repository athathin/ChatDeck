using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DeckUpdates;

/// <summary>
/// The Recycle Bin. Where there is none (USB sticks, network places) Windows deletes for good without a word when its questions
/// are off: <see cref="WhyNot"/> says so beforehand, and <see cref="Delete"/> has Windows ask before it destroys anything.
/// </summary>
internal static class RecycleBin
{
    /// <summary>Why this file or folder can't go to the Recycle Bin, or null when it can.</summary>
    public static string? WhyNot(string path, long size = 0)
    {
        var root = Path.GetPathRoot(path) ?? "";
        if (root.Length == 0 || root.StartsWith(@"\\")) return "Network places have no Recycle Bin.";
        try
        {
            switch (new DriveInfo(root).DriveType)
            {
                case DriveType.Network: return "Network drives have no Recycle Bin.";
                case DriveType.Removable: return "USB sticks and memory cards have no Recycle Bin.";
                case DriveType.CDRom: return "This drive has no Recycle Bin.";
            }
            using var global = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket");
            var name = new System.Text.StringBuilder(64);
            using var volume = GetVolumeNameForVolumeMountPoint(root, name, name.Capacity) && name.ToString().IndexOf('{') is >= 0 and var i
                ? global?.OpenSubKey(@"Volume\" + name.ToString()[i..].TrimEnd('\\')) : null;
            if ((volume?.GetValue("NukeOnDelete") ?? global?.GetValue("NukeOnDelete")) is 1)
                return "The Recycle Bin is turned off on this drive.";
            if ((volume?.GetValue("MaxCapacity") ?? global?.GetValue("MaxCapacity")) is int mb && mb > 0 && size > mb * 1024L * 1024L)
                return "It's too big for this drive's Recycle Bin.";
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Moves a file or folder to the Recycle Bin (or, with <paramref name="forGood"/>, deletes it). Windows asks first if it would
    /// have to delete it for good, and shows its own errors. False when it's still there.
    /// </summary>
    public static bool Delete(string path, bool forGood = false)
    {
        var op = new FileOp
        {
            Func = 3,   // FO_DELETE
            From = path + "\0\0",
            // SILENT | NOCONFIRMATION, and ALLOWUNDO | WANTNUKEWARNING
            Flags = (ushort)(0x04 | 0x10 | (forGood ? 0 : 0x40 | 0x4000))
        };
        return SHFileOperation(ref op) == 0 && !op.Aborted && !File.Exists(path) && !Directory.Exists(path);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOp
    {
        public IntPtr Window;
        public uint Func;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public IntPtr NameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref FileOp op);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, System.Text.StringBuilder name, int size);
}
