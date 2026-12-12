using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DeckUpdates;

/// <summary>
/// The "Updates" settings, the same in every Deck app: install automatically, check now, release notes and whether they
/// show after an update. Put <see cref="Create"/> in the app's settings card; it uses the theme's Switch, AccentButton,
/// Text and Muted.
/// </summary>
public static class UpdatesPanel
{
    public static StackPanel Create(Window owner)
    {
        var panel = new StackPanel();

        panel.Children.Add(Switch("Install updates automatically", Updater.AutoUpdate, v => Updater.AutoUpdate = v));
        panel.Children.Add(Note($"You have {Updater.AppName} {Updater.CurrentVersionText}. New versions come from github.com/{Updater.Repo}, " +
                                "and install when the app starts (or once a day while it waits in the tray).", new Thickness(0, 4, 0, 0)));

        var status = Note("", new Thickness(0, 8, 0, 0));
        status.Visibility = Visibility.Collapsed;
        void Say(string text)
        {
            status.Text = text;
            status.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        var check = Button("Check now");
        check.Click += async (_, _) =>
        {
            check.IsEnabled = false;
            Say("Looking for a new version…");
            var found = await Updater.CheckAsync(TimeSpan.FromSeconds(20));
            if (found.Update is not { } update)
            {
                Say(found.Failed ? "GitHub couldn't be reached. Try again later." : $"{Updater.AppName} {Updater.CurrentVersionText} is the latest version.");
                check.IsEnabled = true;
                return;
            }

            var version = Updater.VersionText(update.Version);
            if (!Updater.CanUpdate)
            {
                Say($"Version {version} is out, but this copy can't update itself (a test build, or a folder it can't write to).");
                check.IsEnabled = true;
                return;
            }

            Say($"Downloading {version}…");
            if (await Updater.InstallAsync(update, new Progress<double>(f => Say($"Downloading {version}… {f:P0}"))))
            {
                Say($"Starting {version}…");
                Updater.RestartNow();
            }
            else
            {
                Say("The download didn't work. Try again later.");
                check.IsEnabled = true;
            }
        };
        panel.Children.Add(Row("Check for updates", check, new Thickness(0, 16, 0, 0)));
        panel.Children.Add(status);

        var notes = Button("Show");
        notes.Click += async (_, _) =>
        {
            notes.IsEnabled = false;
            var found = await Updater.FetchNotesAsync(TimeSpan.FromSeconds(20));
            notes.IsEnabled = true;
            Updater.ShowNotes(owner, Updater.CurrentVersionText, found?.Date,
                found?.Notes ?? "The notes of this version couldn't be read from GitHub (no internet, or a version that was never released).",
                afterUpdate: false);
        };
        panel.Children.Add(Row("Release notes of this version", notes, new Thickness(0, 12, 0, 0)));

        var show = Switch("Show the release notes after an update", Updater.ShowReleaseNotes, v => Updater.ShowReleaseNotes = v);
        show.Margin = new Thickness(0, 16, 0, 0);
        panel.Children.Add(show);
        return panel;
    }

    /// <summary>The same settings in a small window of their own, for an app without a settings page.</summary>
    public static void ShowWindow(Window owner)
    {
        var p = Updater.AppPalette();
        var window = new Window
        {
            Title = $"{Updater.AppName} updates", Width = 520, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
            Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var close = Button("Close");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 22, 0, 0);
        close.IsCancel = true;
        close.Click += (_, _) => window.Close();
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = "Updates", FontSize = 22, FontWeight = FontWeights.Bold, Foreground = p.Text, Margin = new Thickness(0, 0, 0, 14) });
        body.Children.Add(Create(window));
        body.Children.Add(close);
        body.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) window.DragMove(); };
        window.Content = new Border
        {
            Background = p.Background, BorderBrush = p.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(26, 22, 26, 22), Child = body
        };
        window.ShowDialog();
    }

    private static CheckBox Switch(string label, bool on, Action<bool> changed)
    {
        var box = new CheckBox { Content = label, IsChecked = on };
        if (Application.Current?.TryFindResource("Switch") is Style style) box.Style = style;
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        box.Checked += (_, _) => changed(true);
        box.Unchecked += (_, _) => changed(false);
        return box;
    }

    private static Button Button(string label)
    {
        var button = new Button { Content = label, MinWidth = 110 };
        if (Application.Current?.TryFindResource("AccentButton") is Style style) button.Style = style;
        System.Windows.Automation.AutomationProperties.SetName(button, label);
        return button;
    }

    private static DockPanel Row(string label, Button button, Thickness margin)
    {
        var row = new DockPanel { Margin = margin };
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(new TextBlock
        {
            Text = label, FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Application.Current?.TryFindResource("Text") as Brush ?? Brushes.White
        });
        return row;
    }

    private static TextBlock Note(string text, Thickness margin) => new()
    {
        Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = margin,
        Foreground = Application.Current?.TryFindResource("Muted") as Brush ?? Brushes.Gray
    };
}
