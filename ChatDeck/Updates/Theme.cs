using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace DeckUpdates;

/// <summary>Dark, Light or Match Windows: the same three looks in every Deck app.</summary>
public enum ThemeMode { System, Dark, Light }

/// <summary>
/// The Deck apps' light look. The apps are drawn in the dark colors; in light mode the app's Theme.xaml is loaded again with every
/// dark color swapped for its light one (<see cref="Map(Color)"/>). The choice is kept in theme.txt in the app's data folder.
/// A new choice shows at once: the colors are swapped, every open window's colors and styles are swapped with them, the title bars
/// repaint, and <see cref="Changed"/> tells the app to redraw what it paints itself. Match Windows follows Windows as it changes.
/// </summary>
public static class Theme
{
    // the dark colors and their light ones (RRGGBB); a color not listed (accents, red, ...) stays as it is.
    // Where two dark colors share a light one, the first is the one it goes back to.
    private static readonly (int Dark, int Light)[] Pairs =
    [
        (0x15161C, 0xF3F4F7),   // Bg
        (0x1D1F28, 0xFFFFFF),   // Panel
        (0x262935, 0xEBEDF2),   // Card
        (0x30344A, 0xDFE2EB),   // CardHover
        (0x353948, 0xD0D4DE),   // Line
        (0xF2F2F7, 0x1B1D24),   // Text
        (0x9A9DB0, 0x5E6272),   // Muted
        (0x3DD68C, 0x16935A),   // Good
        (0xF5A524, 0xB06F00),   // Warn
        (0xFFB547, 0xB06F00),
        (0xFF8A8E, 0xC9343A),   // red text
        (0xF0666A, 0xC9343A),   // red button, hovered
        (0xF0656A, 0xC9343A),
        (0x3A3361, 0xE3DCFF),   // a chosen row
        (0x433A70, 0xD6CCFF),
        (0x55498F, 0xB4A4FF),
        (0x101218, 0xE8EAF0),
        (0x171A21, 0xF0F1F5),
        (0x1E222B, 0xE6E8EE),
        (0x1A1B24, 0xFFFFFF),
        (0xD8D8E0, 0x3A3D4A),
    ];

    private static readonly Dictionary<int, int> Light = Pairs.GroupBy(p => p.Dark).ToDictionary(g => g.Key, g => g.First().Light);
    private static readonly Dictionary<int, int> Dark = Pairs.GroupBy(p => p.Light).ToDictionary(g => g.Key, g => g.First().Dark);

    private static string _file = "";
    private static Application? _app;
    private static int _slot = -1;                 // where Theme.xaml sits in the app's merged dictionaries
    private static ResourceDictionary? _darkSet;   // the dark Theme.xaml, kept for switching back
    private static bool _watching;

    /// <summary>The look chosen in the settings.</summary>
    public static ThemeMode Mode { get; private set; } = ThemeMode.System;

    /// <summary>The look on screen (Match Windows already resolved).</summary>
    public static bool IsLight { get; private set; }

    /// <summary>Raised after the look changed (the colors, the open windows and the title bars already have): the app redraws what
    /// it painted in code from colors it read before (a tray menu, a mixed color).</summary>
    public static event Action? Changed;

    /// <summary>Reads the choice (the update kit calls this from <see cref="Updater.Init"/>).</summary>
    internal static void Load(string dataFolder)
    {
        _file = Path.Combine(dataFolder, "theme.txt");
        try { Mode = Enum.TryParse<ThemeMode>(File.ReadAllText(_file).Trim(), true, out var m) ? m : ThemeMode.System; }
        catch { Mode = ThemeMode.System; }
        IsLight = Wanted;
    }

    /// <summary>Keeps a new choice and shows it at once.</summary>
    public static void Save(ThemeMode mode)
    {
        Mode = mode;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, mode.ToString());
        }
        catch { }
        Switch(Wanted);
    }

    private static bool Wanted => Mode == ThemeMode.Light || (Mode == ThemeMode.System && WindowsIsLight());

    /// <summary>Windows' own "app mode" (Settings › Personalization › Colors).</summary>
    public static bool WindowsIsLight()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int v && v != 0; }
        catch { return false; }
    }

    /// <summary>At the start, before any window: in light mode, swaps the app's Theme.xaml for its light copy. From then on Match
    /// Windows follows Windows' app mode.</summary>
    internal static void Apply(Application app)
    {
        _app = app;
        var list = app.Resources.MergedDictionaries;
        for (var i = 0; i < list.Count; i++)
            if (list[i].Source?.OriginalString.EndsWith("Theme.xaml", StringComparison.OrdinalIgnoreCase) == true) { _slot = i; break; }
        if (_slot >= 0)
        {
            _darkSet = list[_slot];
            if (IsLight) list[_slot] = BuildSet(light: true, _darkSet);
        }

        if (_watching) return;
        _watching = true;
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General && Mode == ThemeMode.System)
                app.Dispatcher.BeginInvoke(() => Switch(Wanted));
        };
    }

    /// <summary>Puts the light (or dark) look on screen now.</summary>
    private static void Switch(bool light)
    {
        if (light == IsLight || _app is null) return;
        var list = _app.Resources.MergedDictionaries;
        var old = _slot >= 0 && _slot < list.Count ? list[_slot] : null;

        IsLight = light;
        if (old is not null)
        {
            _darkSet ??= BuildSet(light: false, old);
            var set = light ? BuildSet(light: true, old) : _darkSet;
            // the styles set by name in code (an accent button) are swapped for the new ones of the same name
            var styles = new Dictionary<Style, object>();
            foreach (var key in old.Keys) if (old[key] is Style s) styles[s] = key;
            list[_slot] = set;
            Remap(styles, set);
        }
        else Remap([], null);

        foreach (Window w in _app.Windows) TitleBar(w);
        Changed?.Invoke();
    }

    /// <summary>Theme.xaml in the light look (every dark color swapped), or the dark one as it is built in.</summary>
    private static ResourceDictionary BuildSet(bool light, ResourceDictionary fallback)
    {
        try
        {
            using var stream = System.Reflection.Assembly.GetEntryAssembly()?.GetManifestResourceStream("Theme.xaml");
            if (stream is not null)
            {
                var text = new StreamReader(stream).ReadToEnd();
                if (light)
                {
                    text = Hex.Replace(text, m => MapHex(m.Value));
                    // text takes its parent's color (dark on the light window, white on an accent button) instead of one
                    // color everywhere, which in the dark look was the same as white
                    text = TextStyle.Replace(text, "<Style TargetType=\"TextBlock\" />");
                    text = FilledButton.Replace(text, "$0<Setter Property=\"Foreground\" Value=\"White\" />");
                }
                return (ResourceDictionary)XamlReader.Parse(text);
            }
        }
        catch { }
        // (no text copy built in: at least the named colors)
        var copy = new ResourceDictionary();
        foreach (var key in fallback.Keys)
            copy[key] = fallback[key] is SolidColorBrush b ? Frozen(Convert(b.Color, light)) : fallback[key];
        return copy;
    }

    private static readonly Regex TextStyle = new(@"<Style TargetType=""TextBlock"">\s*<Setter Property=""Foreground"" Value=""\{StaticResource Text\}"" />\s*</Style>");
    private static readonly Regex FilledButton = new(@"<Style x:Key=""(AccentButton|DangerFillButton)""[^>]*>");
    private static readonly Regex Hex = new(@"#(?:[0-9A-Fa-f]{2})?[0-9A-Fa-f]{6}\b");

    private static string MapHex(string hex)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        var m = Convert(c, light: true);
        return m == c ? hex : $"#{m.A:X2}{m.R:X2}{m.G:X2}{m.B:X2}";
    }

    // ---------- the open windows ----------

    // the color each swapped brush had before, so switching back gives exactly it again
    private static readonly ConditionalWeakTable<Brush, StrongBox<Color>> Before = new();

    // WPF's own named brushes (Brushes.White, Transparent...): code that sets one means that color in both looks
    // (white text on the accent, a QR code's white), so they stay; theme brushes are never these shared ones
    private static readonly HashSet<Brush> Named = typeof(Brushes).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Select(p => (Brush)p.GetValue(null)!).ToHashSet();

    /// <summary>Goes through every open window (and the menus and tips set on its parts) and swaps each color set in code
    /// (a brush read from the theme once, a color of the list) and each style taken from the old Theme.xaml by name.</summary>
    private static void Remap(Dictionary<Style, object> styles, ResourceDictionary? set)
    {
        var seen = new HashSet<DependencyObject>();
        foreach (Window w in _app!.Windows) Walk(w, seen, styles, set);
    }

    private static void Walk(DependencyObject o, HashSet<DependencyObject> seen, Dictionary<Style, object> styles, ResourceDictionary? set)
    {
        if (!seen.Add(o)) return;
        var changes = new List<(DependencyProperty, object)>();
        var inner = new List<DependencyObject>();
        var e = o.GetLocalValueEnumerator();
        while (e.MoveNext())
        {
            var entry = e.Current;
            if (entry.Property.ReadOnly) continue;
            switch (entry.Value)
            {
                case Brush b when Swap(b) is { } swapped: changes.Add((entry.Property, swapped)); break;
                case Style s when set is not null && styles.TryGetValue(s, out var key) && set[key] is Style now: changes.Add((entry.Property, now)); break;
                case System.Windows.Controls.ContextMenu or System.Windows.Controls.ToolTip: inner.Add((DependencyObject)entry.Value); break;
            }
        }
        foreach (var (property, value) in changes)
        {
            try { o.SetValue(property, value); } catch { }
        }
        foreach (var d in inner) Walk(d, seen, styles, set);
        foreach (var child in LogicalTreeHelper.GetChildren(o)) if (child is DependencyObject d) Walk(d, seen, styles, set);
        if (o is Visual or System.Windows.Media.Media3D.Visual3D)
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Walk(VisualTreeHelper.GetChild(o, i), seen, styles, set);
    }

    /// <summary>The brush in the look now on screen, or null when it stays as it is.</summary>
    private static Brush? Swap(Brush brush)
    {
        if (Named.Contains(brush)) return null;
        switch (brush)
        {
            case SolidColorBrush s:
                var color = !IsLight && Before.TryGetValue(s, out var was) ? was.Value : Convert(s.Color, IsLight);
                if (color == s.Color) return null;
                var swapped = new SolidColorBrush(color) { Opacity = s.Opacity };
                if (IsLight) Before.AddOrUpdate(swapped, new StrongBox<Color>(s.Color));
                swapped.Freeze();
                return swapped;
            case GradientBrush g:
                var stops = g.GradientStops.Select(st => Convert(st.Color, IsLight)).ToList();
                if (stops.SequenceEqual(g.GradientStops.Select(st => st.Color))) return null;
                var copy = g.CloneCurrentValue();
                for (var i = 0; i < copy.GradientStops.Count; i++) copy.GradientStops[i].Color = stops[i];
                copy.Freeze();
                return copy;
            default:
                return null;
        }
    }

    /// <summary>A color of one look in the other: dark to light (<paramref name="light"/>) or light back to dark.</summary>
    private static Color Convert(Color c, bool light)
    {
        var rgb = (c.R << 16) | (c.G << 8) | c.B;
        if (light && c.A < 0xFF && rgb == 0xFFFFFF) return Color.FromArgb((byte)(c.A * 2 / 3), 0, 0, 0);   // a white haze is a dark one
        return (light ? Light : Dark).TryGetValue(rgb, out var l) ? Color.FromArgb(c.A, (byte)(l >> 16), (byte)(l >> 8), (byte)l) : c;
    }

    // ---------- for the app's own drawing ----------

    /// <summary>A dark-look color as it is in the look on screen (the same color in dark mode).</summary>
    public static Color Map(Color c) => IsLight ? Convert(c, light: true) : c;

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

    /// <summary>Gives an open window the title bar of the look on screen.</summary>
    public static void TitleBar(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            var dark = TitleBarDark;
            DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        }
        catch { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
