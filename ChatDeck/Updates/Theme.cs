using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace DeckUpdates;

/// <summary>Dark, Light or Match Windows: the same three looks in every Deck app.</summary>
public enum ThemeMode { System, Dark, Light }

/// <summary>
/// The Deck apps' light look. The apps are drawn in the dark colors; in light mode <see cref="Apply"/> loads the app's
/// Theme.xaml again with every dark color swapped for its light one (<see cref="Map(Color)"/>), before any window exists.
/// The choice is kept in theme.txt in the app's data folder and takes effect when the app starts again.
/// </summary>
public static class Theme
{
    // the dark colors and their light ones (RRGGBB); a color not listed (accents, red, ...) stays as it is
    private static readonly Dictionary<int, int> Light = new()
    {
        [0x15161C] = 0xF3F4F7,   // Bg
        [0x1D1F28] = 0xFFFFFF,   // Panel
        [0x262935] = 0xEBEDF2,   // Card
        [0x30344A] = 0xDFE2EB,   // CardHover
        [0x353948] = 0xD0D4DE,   // Line
        [0xF2F2F7] = 0x1B1D24,   // Text
        [0x9A9DB0] = 0x5E6272,   // Muted
        [0x3DD68C] = 0x16935A,   // Good
        [0xF5A524] = 0xB06F00,   // Warn
        [0xFFB547] = 0xB06F00,
        [0xFF8A8E] = 0xC9343A,   // red text
        [0xF0666A] = 0xC9343A,   // red button, hovered
        [0xF0656A] = 0xC9343A,
        [0x3A3361] = 0xE3DCFF,   // a chosen row
        [0x433A70] = 0xD6CCFF,
        [0x55498F] = 0xB4A4FF,
        [0x101218] = 0xE8EAF0,
        [0x171A21] = 0xF0F1F5,
        [0x1E222B] = 0xE6E8EE,
        [0x1A1B24] = 0xFFFFFF,
        [0xD8D8E0] = 0x3A3D4A,
    };

    private static string _file = "";

    /// <summary>The look chosen in the settings.</summary>
    public static ThemeMode Mode { get; private set; } = ThemeMode.System;

    /// <summary>The look this run uses (Match Windows already resolved).</summary>
    public static bool IsLight { get; private set; }

    /// <summary>Reads the choice (the update kit calls this from <see cref="Updater.Init"/>).</summary>
    internal static void Load(string dataFolder)
    {
        _file = Path.Combine(dataFolder, "theme.txt");
        try { Mode = Enum.TryParse<ThemeMode>(File.ReadAllText(_file).Trim(), true, out var m) ? m : ThemeMode.System; }
        catch { Mode = ThemeMode.System; }
        IsLight = Mode == ThemeMode.Light || (Mode == ThemeMode.System && WindowsIsLight());
    }

    /// <summary>Keeps a new choice; it shows from the next start.</summary>
    public static void Save(ThemeMode mode)
    {
        Mode = mode;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, mode.ToString());
        }
        catch { }
    }

    /// <summary>True when the choice differs from the look on screen, so a restart would change it.</summary>
    public static bool RestartChangesLook =>
        IsLight != (Mode == ThemeMode.Light || (Mode == ThemeMode.System && WindowsIsLight()));

    /// <summary>Windows' own "app mode" (Settings › Personalization › Colors).</summary>
    public static bool WindowsIsLight()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int v && v != 0; }
        catch { return false; }
    }

    /// <summary>In light mode, swaps the app's Theme.xaml (merged into the app's resources) for its light copy.</summary>
    internal static void Apply(Application app)
    {
        if (!IsLight) return;
        var list = app.Resources.MergedDictionaries;
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Source?.OriginalString.EndsWith("Theme.xaml", StringComparison.OrdinalIgnoreCase) != true) continue;
            try
            {
                using var stream = System.Reflection.Assembly.GetEntryAssembly()?.GetManifestResourceStream("Theme.xaml");
                if (stream is not null)
                {
                    var text = Hex.Replace(new StreamReader(stream).ReadToEnd(), m => MapHex(m.Value));
                    // text takes its parent's color (dark on the light window, white on an accent button) instead of one
                    // color everywhere, which in the dark look was the same as white
                    text = TextStyle.Replace(text, "<Style TargetType=\"TextBlock\" />");
                    text = FilledButton.Replace(text, "$0<Setter Property=\"Foreground\" Value=\"White\" />");
                    list[i] = (ResourceDictionary)XamlReader.Parse(text);
                    return;
                }
            }
            catch { }
            // (no text copy built in: at least the named colors)
            foreach (var key in list[i].Keys.Cast<object>().ToList())
                if (list[i][key] is SolidColorBrush b) list[i][key] = Frozen(Map(b.Color));
            return;
        }
    }

    private static readonly Regex TextStyle = new(@"<Style TargetType=""TextBlock"">\s*<Setter Property=""Foreground"" Value=""\{StaticResource Text\}"" />\s*</Style>");
    private static readonly Regex FilledButton = new(@"<Style x:Key=""(AccentButton|DangerFillButton)""[^>]*>");
    private static readonly Regex Hex = new(@"#(?:[0-9A-Fa-f]{2})?[0-9A-Fa-f]{6}\b");

    private static string MapHex(string hex)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        var m = Map(c);
        return m == c ? hex : $"#{m.A:X2}{m.R:X2}{m.G:X2}{m.B:X2}";
    }

    /// <summary>A dark-look color as it is in the look on screen (the same color in dark mode).</summary>
    public static Color Map(Color c)
    {
        if (!IsLight) return c;
        var rgb = (c.R << 16) | (c.G << 8) | c.B;
        if (c.A < 0xFF && rgb == 0xFFFFFF) return Color.FromArgb((byte)(c.A * 2 / 3), 0, 0, 0);   // a white haze is a dark one
        return Light.TryGetValue(rgb, out var l) ? Color.FromArgb(c.A, (byte)(l >> 16), (byte)(l >> 8), (byte)l) : c;
    }

    /// <summary>The same for a Windows Forms color (the tray menu).</summary>
    public static System.Drawing.Color Map(System.Drawing.Color c)
    {
        var m = Map(Color.FromArgb(c.A, c.R, c.G, c.B));
        return System.Drawing.Color.FromArgb(m.A, m.R, m.G, m.B);
    }

    /// <summary>A frozen brush of a dark-look color ("#RRGGBB"), mapped to the look on screen.</summary>
    public static SolidColorBrush Brush(string hex) => Frozen(Map((Color)ColorConverter.ConvertFromString(hex)));

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    /// <summary>1 for Windows' dark title bar, 0 for its light one (DWMWA_USE_IMMERSIVE_DARK_MODE).</summary>
    public static int TitleBarDark => IsLight ? 0 : 1;
}
