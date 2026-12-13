using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DeckUpdates;

/// <summary>
/// "Release notes": what changed in a version, as a timeline with an "Update" or "Bug fix" label per group, a link to
/// report a bug or ask for a feature, and "Don't show again". The same file is in every Deck app; only the
/// <see cref="Palette"/> it is given differs.
/// </summary>
public sealed class ReleaseNotesWindow : Window
{
    /// <summary>The app's colors. Link is the "Report a bug" link; Accent/AccentText the Close button.</summary>
    public sealed record Palette(Brush Background, Brush Border, Brush Text, Brush TextMuted, Brush Line,
                                 Brush Link, Brush Accent, Brush AccentText);

    private static readonly Brush UpdateFill = Frozen("#3A3970"), UpdateText = Frozen("#C3C0FF"), UpdateDot = Frozen("#A9A4FF");
    private static readonly Brush FixFill = Frozen("#4D3D16"), FixText = Frozen("#F5C451"), FixDot = Frozen("#F5B82E");

    private readonly Palette _p;
    private bool _dontShow;

    /// <summary>True when the user ticked "Don't show again" before closing.</summary>
    public bool DontShowAgain => _dontShow;

    /// <param name="feedbackUrl">Where "Report a bug, request a feature, or share a thought" goes (the repo's new-issue page).</param>
    /// <param name="showDontShowAgain">False when the user opened the notes themselves (from Settings).</param>
    public ReleaseNotesWindow(Window? owner, Palette palette, string appName, string version, DateTimeOffset? date,
                              string? notes, string feedbackUrl, bool showDontShowAgain = true)
    {
        _p = palette;
        Title = $"{appName} release notes";
        Width = 780;
        SizeToContent = SizeToContent.Height;
        MaxHeight = Math.Max(400, SystemParameters.WorkArea.Height - 80);
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = owner is null;
        if (owner is { IsVisible: true })
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };

        var root = new DockPanel { Margin = new Thickness(28, 22, 28, 22) };

        // ---- the top: title and ✕ ----
        var close = new Button
        {
            Content = new TextBlock { Text = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15, Foreground = palette.TextMuted },
            Width = 34, Height = 34, Padding = new Thickness(0), Cursor = Cursors.Hand, Focusable = false, ToolTip = "Close",
            Template = FlatButton(Brushes.Transparent, new CornerRadius(6))
        };
        close.Click += (_, _) => Close();
        var top = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        top.Children.Add(close);
        top.Children.Add(new TextBlock
        {
            Text = "Release notes", FontSize = 24, FontWeight = FontWeights.Bold, Foreground = palette.Text,
            VerticalAlignment = VerticalAlignment.Center
        });
        top.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        // ---- the feedback link ----
        var link = new Hyperlink(new Run("Report a bug, request a feature, or share a thought"))
        {
            Foreground = palette.Link, TextDecorations = null, Cursor = Cursors.Hand
        };
        link.Click += (_, _) => Open(feedbackUrl);
        link.MouseEnter += (_, _) => link.TextDecorations = TextDecorations.Underline;
        link.MouseLeave += (_, _) => link.TextDecorations = null;
        var linkLine = new TextBlock(link) { FontSize = 14, Margin = new Thickness(0, 20, 0, 0) };
        DockPanel.SetDock(linkLine, Dock.Top);
        root.Children.Add(linkLine);

        // ---- the version and its date ----
        var heading = new TextBlock { FontSize = 16, Margin = new Thickness(0, 28, 0, 18) };
        heading.Inlines.Add(new Run($"Version {version}") { FontWeight = FontWeights.Bold, Foreground = palette.Text });
        if (date is { } d)
            heading.Inlines.Add(new Run("    " + d.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture))
                { Foreground = palette.TextMuted });
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);

        // ---- the bottom: Don't show again, Close ----
        var bottom = new DockPanel { Margin = new Thickness(0, 22, 0, 0), LastChildFill = false };
        var closeButton = new Button
        {
            Content = new TextBlock { Text = "Close", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = palette.AccentText },
            Padding = new Thickness(22, 10, 22, 10), Cursor = Cursors.Hand, IsDefault = true,
            Template = FlatButton(palette.Accent, new CornerRadius(6))
        };
        closeButton.Click += (_, _) => Close();
        DockPanel.SetDock(closeButton, Dock.Right);
        bottom.Children.Add(closeButton);
        if (showDontShowAgain) bottom.Children.Add(DontShowAgainBox());
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        // ---- the notes ----
        root.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = Timeline(ReleaseNotes.Parse(notes))
        });

        Content = new Border
        {
            Background = palette.Background, BorderBrush = palette.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Child = root
        };
        Loaded += (_, _) => closeButton.Focus();
    }

    /// <summary>Label, dot and line, text: one row per item; the label only on the first item of a group.</summary>
    private UIElement Timeline(IReadOnlyList<ReleaseNotes.Item> items)
    {
        if (items.Count == 0)
            return new TextBlock { Text = "No notes were written for this version.", FontSize = 14, Foreground = _p.TextMuted };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var first = i == 0 || items[i - 1].Kind != item.Kind;
            var last = i == items.Count - 1 || items[i + 1].Kind != item.Kind;
            var fix = item.Kind == ReleaseNotes.Kind.BugFix;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            if (first)
            {
                var pill = new Border
                {
                    Background = fix ? FixFill : UpdateFill, CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(9, 2, 9, 3), HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 0, 0),
                    Child = new TextBlock { Text = fix ? "Bug fix" : "Update", FontSize = 13, Foreground = fix ? FixText : UpdateText }
                };
                Place(grid, pill, i, 0);
            }

            var rail = new Grid();
            rail.Children.Add(new Ellipse
            {
                Width = 6, Height = 6, Fill = fix ? FixDot : UpdateDot, VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0)
            });
            if (!last)
                rail.Children.Add(new Rectangle
                {
                    Width = 1, Fill = _p.Line, HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 20, 0, 2)
                });
            Place(grid, rail, i, 1);

            var text = new TextBlock
            {
                FontSize = 14, Foreground = _p.Text, TextWrapping = TextWrapping.Wrap, LineHeight = 21,
                Margin = new Thickness(0, 0, 0, last && i < items.Count - 1 ? 24 : 20)
            };
            foreach (var (part, bold) in ReleaseNotes.Runs(item.Text))
                text.Inlines.Add(new Run(part) { FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal });
            Place(grid, text, i, 2);
        }

        return grid;
    }

    private UIElement DontShowAgainBox()
    {
        var check = new TextBlock
        {
            Text = "\uE73E", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11, Foreground = _p.AccentText,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Hidden
        };
        var box = new Border
        {
            Width = 16, Height = 16, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1.5),
            BorderBrush = _p.TextMuted, Background = Brushes.Transparent, Child = check
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Children = { box, new TextBlock { Text = "Don't show again", FontSize = 14, Foreground = _p.TextMuted, Margin = new Thickness(10, 0, 0, 1) } }
        };
        row.MouseLeftButtonUp += (_, _) =>
        {
            _dontShow = !_dontShow;
            check.Visibility = _dontShow ? Visibility.Visible : Visibility.Hidden;
            box.Background = _dontShow ? _p.Accent : Brushes.Transparent;
            box.BorderBrush = _dontShow ? _p.Accent : _p.TextMuted;
        };
        return row;
    }

    private static void Place(Grid grid, UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    /// <summary>A plain rounded button that lightens a little under the mouse.</summary>
    private static ControlTemplate FlatButton(Brush fill, CornerRadius corners)
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border), "Bg");
        border.SetValue(Border.BackgroundProperty, fill);
        border.SetValue(Border.CornerRadiusProperty, corners);
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        template.VisualTree = border;
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(OpacityProperty, 0.85, "Bg"));
        template.Triggers.Add(hover);
        if (fill == Brushes.Transparent)
        {
            var hoverBg = new Trigger { Property = IsMouseOverProperty, Value = true };
            hoverBg.Setters.Add(new Setter(Border.BackgroundProperty, Frozen("#22FFFFFF"), "Bg"));
            template.Triggers.Add(hoverBg);
        }
        return template;
    }

    /// <summary>The badge colors, light ones in the light look.</summary>
    private static Color LightBadge(string hex) => !Theme.IsLight ? (Color)ColorConverter.ConvertFromString(hex) : (Color)ColorConverter.ConvertFromString(hex switch
    {
        "#3A3970" => "#E6E3FF", "#C3C0FF" => "#4B3FC4", "#A9A4FF" => "#6A5CFF",
        "#4D3D16" => "#FFF1CC", "#F5C451" => "#8A5A00", "#F5B82E" => "#C98A00",
        "#22FFFFFF" => "#14000000", _ => hex
    });

    private static Brush Frozen(string hex)
    {
        var brush = new SolidColorBrush(LightBadge(hex));
        brush.Freeze();
        return brush;
    }

    private static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { /* no browser: nothing to do */ }
    }
}
