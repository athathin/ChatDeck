using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace DeckUpdates;

/// <summary>A settings section: its name, its icon (a Segoe MDL2 glyph) and its settings (built each time it's opened).</summary>
public sealed record SettingsSection(string Name, string Glyph, Func<UIElement> Body);

/// <summary>
/// The settings window every Deck app shares, laid out like GameDeck's: the sections on the left, the chosen one's settings
/// on the right as cards. After the app's own sections come Appearance (the theme), System (updates, uninstall) and Support.
/// The cards (<see cref="Card"/>, <see cref="Switch"/>, <see cref="Heading"/>) are for the app's own sections too.
/// </summary>
public static class SettingsKit
{
    /// <summary>The app's own extra cleanup (e.g. Explorer menu entries), run once the user said yes to uninstalling. (DiskDeck addition.)</summary>
    public static Action? BeforeUninstall;
    public const string DonateUrl = "https://www.paypal.com/paypalme/athathin";

    /// <summary>An app that needs administrator rights for everything it can do: why, its "ask at start" setting, and how it starts again with them.</summary>
    public sealed record AdminRights(string Why, Func<bool> Ask, Action<bool> SetAsk, Action Restart);
    public static AdminRights? Rights;

    /// <summary>The button's words, the same in every app.</summary>
    public const string RestartAsAdmin = "Restart as administrator";

    private static Window? _window;
    private static Action? _refresh;
    private static string? _last;
    private static bool _following;

    /// <summary>Opens the settings window (or brings it up when it's open), on <paramref name="section"/> or the last one used.</summary>
    public static Window Show(Window? owner, string? section = null, params SettingsSection[] own)
    {
        if (_window is { IsLoaded: true } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return open;
        }

        if (!_following)
        {
            // a new look: the cards are built again (their buttons' style comes from the theme); the rest has been swapped
            _following = true;
            Theme.Changed += () =>
            {
                _cardButton = null;
                RefreshSoon();
            };
        }

        var sections = own.ToList();
        var appearance = sections.FindIndex(s => s.Name == "Appearance");
        if (appearance >= 0)
        {
            var theirs = sections[appearance];
            sections[appearance] = theirs with { Body = () => Stack(ThemeCards(), theirs.Body()) };
        }
        else sections.Add(new SettingsSection("Appearance", "", ThemeCards));
        sections.Add(new SettingsSection("System", "", SystemCards));
        sections.Add(new SettingsSection("Support", "", SupportCards));

        // a normal window of its own (taskbar button, can go behind other windows, minimizes to the taskbar):
        // owned only while it opens, to be centred on the app's window, then let go
        var shown = owner is { IsVisible: true };
        var window = new Window
        {
            Title = $"{Updater.AppName} Settings", Width = 1000, Height = 700, MinWidth = 720, MinHeight = 460, ShowInTaskbar = true,
            Owner = shown ? owner : null, Icon = owner?.Icon,
            WindowStartupLocation = shown ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
        };
        window.SetResourceReference(Window.BackgroundProperty, "Bg");
        window.SourceInitialized += (_, _) => Theme.TitleBar(window);
        window.Loaded += (_, _) => window.Owner = null;
        if (owner is not null)
        {
            // it closes with the app's window, as it did while it was owned
            EventHandler closeToo = (_, _) => window.Close();
            owner.Closed += closeToo;
            window.Closed += (_, _) => owner.Closed -= closeToo;
        }
        window.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { window.Close(); e.Handled = true; } };
        window.Closed += (_, _) => { if (_window == window) { _window = null; _refresh = null; } };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        var nav = new StackPanel();
        var left = new DockPanel();
        var heading = new TextBlock { Text = "Settings", FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(28, 0, 0, 18), Foreground = R("Text") };
        DockPanel.SetDock(heading, Dock.Top);
        left.Children.Add(heading);
        left.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = nav, Focusable = false });
        var navBox = new Border { Padding = new Thickness(0, 26, 0, 16), Child = left };
        navBox.SetResourceReference(Border.BackgroundProperty, "Panel");
        grid.Children.Add(navBox);

        var right = new DockPanel { Margin = new Thickness(36, 26, 12, 0) };
        Grid.SetColumn(right, 1);
        var title = new TextBlock { FontSize = 28, FontWeight = FontWeights.SemiBold, Foreground = R("Text"), Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(title, Dock.Top);
        right.Children.Add(title);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        right.Children.Add(scroll);
        grid.Children.Add(right);

        var items = new List<(SettingsSection Section, Button Item)>();
        void Open(SettingsSection s, bool keepScroll = false)
        {
            _last = s.Name;
            title.Text = s.Name;
            foreach (var (sec, item) in items) Mark(item, sec == s);
            var offset = scroll.VerticalOffset;
            UIElement body;
            try { body = s.Body(); }
            catch (Exception e) { body = Note($"This section couldn't be shown ({e.Message})."); }
            scroll.Content = new ContentControl { Content = body, Margin = new Thickness(0, 10, 20, 24), Focusable = false };
            if (keepScroll) scroll.Dispatcher.BeginInvoke(() => scroll.ScrollToVerticalOffset(offset), System.Windows.Threading.DispatcherPriority.Loaded);
            else scroll.ScrollToTop();
            _refresh = () => Open(s, keepScroll: true);
        }
        foreach (var s in sections)
        {
            var item = NavItem(s.Name, s.Glyph);
            item.Click += (_, _) => Open(s);
            items.Add((s, item));
            nav.Children.Add(item);
        }
        window.Content = grid;
        _window = window;
        Open(sections.FirstOrDefault(s => s.Name == (section ?? _last)) ?? sections[0]);
        window.Show();
        return window;
    }

    /// <summary>Builds the open section again (after a change that alters what it shows).</summary>
    public static void Refresh() => _refresh?.Invoke();

    private static bool _refreshing;

    /// <summary>The same once the click that asked for it is over (one rebuild for several asks).</summary>
    private static void RefreshSoon()
    {
        if (_refreshing || _window is null) return;
        _refreshing = true;
        _window.Dispatcher.BeginInvoke(() => { _refreshing = false; _refresh?.Invoke(); });
    }

    /// <summary>The settings window while it's open.</summary>
    public static Window? Open => _window;

    // ---------- cards ----------

    /// <summary>A small heading over a group of cards.</summary>
    public static TextBlock Heading(string text, bool first = false) => new()
    {
        Text = text, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = R("Text"), TextWrapping = TextWrapping.Wrap,
        Margin = first ? new Thickness(2, 0, 0, 10) : new Thickness(2, 24, 0, 10)
    };

    /// <summary>A setting's card: its name, a line about it, and what sets it (below, or <paramref name="right"/> on the right).</summary>
    public static Border Card(string title, string? note, UIElement? content = null, UIElement? right = null)
    {
        var text = new StackPanel();
        if (title.Length > 0) text.Children.Add(new TextBlock { Text = title, FontSize = 15, Foreground = R("Text"), TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(note)) text.Children.Add(Note(note));
        if (content is not null)
        {
            if (content is FrameworkElement f && f.Margin == default && text.Children.Count > 0) f.Margin = new Thickness(0, 12, 0, 0);
            text.Children.Add(content);
        }
        UIElement child = text;
        if (right is not null)
        {
            var dock = new DockPanel();
            DockPanel.SetDock(right, Dock.Right);
            if (right is FrameworkElement r) { r.VerticalAlignment = VerticalAlignment.Center; r.Margin = new Thickness(20, 0, 0, 0); }
            dock.Children.Add(right);
            dock.Children.Add(text);
            child = dock;
        }
        var card = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(20, 14, 16, 14), Margin = new Thickness(0, 0, 0, 6), Child = child };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        // plain buttons on a card get the window's color (they have the card's own otherwise, and can't be seen)
        _cardButton ??= CardButtonStyle();
        if (_cardButton is not null) card.Resources[typeof(Button)] = _cardButton;
        return card;
    }

    private static Style? _cardButton;

    private static Style? CardButtonStyle()
    {
        if (Application.Current?.TryFindResource(typeof(Button)) is not Style plain) return null;
        var style = new Style(typeof(Button), plain);
        style.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Bg")));
        return style;
    }

    private static ControlTemplate? _switchTemplate;

    /// <summary>An on/off setting: the whole card is the switch (the toggle on the right).</summary>
    public static CheckBox Switch(string title, string? note, bool on, Action<bool> changed)
    {
        _switchTemplate ??= (ControlTemplate)XamlReader.Parse(
            "<ControlTemplate TargetType='CheckBox' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
            "<Border x:Name='card' Background='{DynamicResource Card}' CornerRadius='6' Padding='20,12,16,12' MinHeight='58' BorderThickness='1' BorderBrush='Transparent'>" +
            "<DockPanel><Border x:Name='track' DockPanel.Dock='Right' Width='46' Height='24' CornerRadius='12' Margin='20,0,0,0' VerticalAlignment='Center' Background='{DynamicResource Muted}' Opacity='0.75'>" +
            "<Ellipse x:Name='knob' Width='18' Height='18' Fill='White' Margin='3,0' HorizontalAlignment='Left'/></Border>" +
            "<ContentPresenter VerticalAlignment='Center' RecognizesAccessKey='False'/></DockPanel></Border>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsChecked' Value='True'><Setter TargetName='track' Property='Background' Value='{DynamicResource Accent}'/><Setter TargetName='track' Property='Opacity' Value='1'/><Setter TargetName='knob' Property='HorizontalAlignment' Value='Right'/></Trigger>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='card' Property='Background' Value='{DynamicResource CardHover}'/></Trigger>" +
            "<Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='card' Property='BorderBrush' Value='{DynamicResource Accent}'/></Trigger>" +
            "<Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate>");
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontSize = 15, Foreground = R("Text"), TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(note)) text.Children.Add(Note(note));
        var box = new CheckBox { Content = text, IsChecked = on, Template = _switchTemplate, Cursor = Cursors.Hand, FocusVisualStyle = null, Margin = new Thickness(0, 0, 0, 6) };
        System.Windows.Automation.AutomationProperties.SetName(box, title);
        box.Checked += (_, _) => changed(true);
        box.Unchecked += (_, _) => changed(false);
        return box;
    }

    /// <summary>A button for a card (the window's background color, so it shows on the card).</summary>
    public static Button CardButton(string label, Action click, bool danger = false)
    {
        var b = new Button { Content = label, MinWidth = 96, Padding = new Thickness(16, 7, 16, 7) };
        b.SetResourceReference(Control.BackgroundProperty, "Bg");
        if (danger) b.SetResourceReference(Control.ForegroundProperty, "Danger");
        System.Windows.Automation.AutomationProperties.SetName(b, label);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Several cards (and headings) one under the other.</summary>
    public static StackPanel Stack(params UIElement[] children)
    {
        var s = new StackPanel();
        foreach (var c in children) s.Children.Add(c);
        return s;
    }

    // ---------- Appearance ----------

    private static UIElement ThemeCards()
    {
        var row = new WrapPanel();
        foreach (var (mode, label) in new[] { (ThemeMode.Dark, "Dark"), (ThemeMode.Light, "Light"), (ThemeMode.System, "Follow Windows") })
        {
            var radio = Radio(label, Theme.Mode == mode);
            if (row.Children.Count > 0) radio.Margin = new Thickness(32, 0, 0, 0);
            radio.Checked += (_, _) => { Theme.Save(mode); RefreshSoon(); };
            row.Children.Add(radio);
        }
        var body = Stack(row);
        if (Theme.Mode == ThemeMode.System)
        {
            var note = Note("Uses Windows' app mode (Settings › Personalization › Colors) and changes with it.");
            note.Margin = new Thickness(0, 12, 0, 0);
            body.Children.Add(note);
        }
        body.Margin = new Thickness(0, 12, 0, 0);
        return Stack(Heading("Colors", first: true), Card("Theme", null, body));
    }

    private static ControlTemplate? _radioTemplate;

    private static RadioButton Radio(string label, bool on)
    {
        _radioTemplate ??= (ControlTemplate)XamlReader.Parse(
            "<ControlTemplate TargetType='RadioButton' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
            "<StackPanel Orientation='Horizontal' Background='Transparent'>" +
            "<Border x:Name='box' Width='18' Height='18' CornerRadius='9' VerticalAlignment='Center' Background='{DynamicResource Bg}' BorderBrush='{DynamicResource Line}' BorderThickness='1'>" +
            "<Ellipse x:Name='dot' Width='8' Height='8' Fill='White' Visibility='Collapsed'/></Border>" +
            "<ContentPresenter Margin='10,0,0,0' VerticalAlignment='Center' RecognizesAccessKey='False'/></StackPanel>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='box' Property='BorderBrush' Value='{DynamicResource Accent}'/></Trigger>" +
            "<Trigger Property='IsChecked' Value='True'><Setter TargetName='box' Property='Background' Value='{DynamicResource Accent}'/><Setter TargetName='box' Property='BorderBrush' Value='{DynamicResource Accent}'/><Setter TargetName='dot' Property='Visibility' Value='Visible'/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate>");
        var r = new RadioButton { Content = new TextBlock { Text = label, FontSize = 15, Foreground = R("Text") }, IsChecked = on, GroupName = "DeckTheme", Template = _radioTemplate, Cursor = Cursors.Hand, FocusVisualStyle = null };
        System.Windows.Automation.AutomationProperties.SetName(r, label);
        return r;
    }

    // ---------- System ----------

    private static UIElement SystemCards()
    {
        var app = Updater.AppName;
        var page = new StackPanel();
        AddRights(page);
        page.Children.Add(Heading("Updates", first: Rights is null));
        page.Children.Add(Switch($"Install updates automatically when {app} starts", $"New versions come from github.com/{Updater.Repo} (also checked once a day while {app} waits in the tray).",
            Updater.AutoUpdate, v => Updater.AutoUpdate = v));

        var status = Note($"You have {app} {Updater.CurrentVersionText}.");
        Button? check = null;
        check = CardButton("Check now", async () =>
        {
            check!.IsEnabled = false;
            status.Text = "Looking for a new version…";
            var found = await Updater.CheckAsync(TimeSpan.FromSeconds(20));
            if (found.Update is not { } update)
            {
                status.Text = found.Failed ? "GitHub couldn't be reached. Try again later."
                    : found.Unsigned is { } unsigned ? $"Version {Updater.VersionText(unsigned)} is on GitHub without the developer's signature, so it isn't installed. Try again later."
                    : $"{app} {Updater.CurrentVersionText} is the latest version.";
                check.IsEnabled = true;
                return;
            }
            var version = Updater.VersionText(update.Version);
            if (!Updater.CanUpdate)
            {
                status.Text = $"Version {version} is out, but this copy can't update itself (a test build, or a folder it can't write to).";
                check.IsEnabled = true;
                return;
            }
            status.Text = $"Downloading {version}…";
            if (await Updater.InstallAsync(update, new Progress<double>(f => status.Text = $"Downloading {version}… {f:P0}")))
            {
                status.Text = $"Starting {version}…";
                Updater.RestartNow();
            }
            else
            {
                status.Text = "The download didn't work. Try again later.";
                check.IsEnabled = true;
            }
        });
        page.Children.Add(Card("Check for updates", null, status, check));

        Button? show = null;
        show = CardButton("Show", async () =>
        {
            show!.IsEnabled = false;
            var found = await Updater.FetchNotesAsync(TimeSpan.FromSeconds(20));
            show.IsEnabled = true;
            Updater.ShowNotes(_window, Updater.CurrentVersionText, found?.Date,
                found?.Notes ?? "The notes of this version couldn't be read from GitHub (no internet, or a version that was never released).",
                afterUpdate: false);
        });
        page.Children.Add(Card("Release notes", "What changed in the version you have.", null, show));
        page.Children.Add(Switch("Show the release notes after an update", "Once, the first time the new version opens.",
            Updater.ShowReleaseNotes, v => Updater.ShowReleaseNotes = v));

        page.Children.Add(Heading("Shortcuts"));
        page.Children.Add(ShortcutSwitch("Desktop shortcut", $"Opens {app} from the desktop.", Shortcuts.Desktop));
        page.Children.Add(ShortcutSwitch("Start menu shortcut", $"Puts {app} in the Start menu's list of apps, where Windows' search finds it too.", Shortcuts.StartMenu));

        page.Children.Add(Heading("Uninstall"));
        page.Children.Add(Card($"Remove {app} from this PC completely",
            AppDeckExe() is not null
                ? $"AppDeck does it: everything {app} put on this PC goes (start with Windows, right-click menus, shortcuts), backed up so it can be put back. You choose whether its settings and data go too."
                : $"Moves {app}'s program folder to the Recycle Bin and takes away its start with Windows entry and shortcuts. You choose whether its settings and data go too.",
            null, CardButton($"Uninstall {app}…", () => Uninstall(_window), danger: true)));
        return page;
    }

    /// <summary>On while the app's shortcut is in the folder; it says why when Windows refuses the change.</summary>
    private static CheckBox ShortcutSwitch(string title, string note, string folder)
    {
        var app = Updater.AppName;
        var exe = Admin.HomeExe(app);
        return Switch(title, note, Shortcuts.Exists(folder, app, exe), on =>
        {
            try
            {
                if (on) Shortcuts.Create(folder, app, exe);
                else Shortcuts.Remove(folder, app, exe);
            }
            catch (Exception e)
            {
                System.Windows.MessageBox.Show($"The shortcut couldn't be {(on ? "made" : "removed")}: {e.Message}", app);
                RefreshSoon();   // (the switch shows what's really there again)
            }
        });
    }

    /// <summary>Whether the app asks for administrator rights when it starts, and a way to get them now.</summary>
    private static void AddRights(StackPanel page)
    {
        if (Rights is not { } rights) return;
        var app = Updater.AppName;
        page.Children.Add(Heading("Administrator rights", first: true));
        page.Children.Add(Switch($"Start {app} as administrator", $"{rights.Why} Windows asks each time; say No to run without them.", rights.Ask(), rights.SetAsk));
        page.Children.Add(Admin.IsAdmin
            ? Card($"{app} is running as administrator", null)
            : Card($"{app} isn't running as administrator", "Some of what it does isn't available now.", null, CardButton(RestartAsAdmin, rights.Restart)));
    }

    // ---------- Support ----------

    private static UIElement SupportCards()
    {
        var app = Updater.AppName;
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = $"Enjoying {app}?", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = R("Text") });
        var text = Note($"{app} is free, with no ads, no account and no tracking. If it makes your days a little easier, a donation helps keep it and the other Deck apps going: new features and fixes.");
        text.FontSize = 14;
        text.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(text);
        var donate = new Button { Content = "♥  Donate with PayPal", FontSize = 15, FontWeight = FontWeights.SemiBold, Padding = new Thickness(22, 10, 22, 10), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 0) };
        if (Application.Current?.TryFindResource("AccentButton") is Style accent) donate.Style = accent;
        donate.Foreground = Brushes.White;
        donate.Click += (_, _) => OpenUrl(DonateUrl);
        body.Children.Add(donate);
        var after = Note("Opens paypal.me/athathin in your browser. Any amount is welcome, and thank you!");
        after.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(after);

        var links = new WrapPanel();
        links.Children.Add(CardButton("GitHub page", () => OpenUrl($"https://github.com/{Updater.Repo}")));
        var report = CardButton("Report a problem", () => OpenUrl($"https://github.com/{Updater.Repo}/issues/new"));
        report.Margin = new Thickness(8, 0, 0, 0);
        links.Children.Add(report);

        var card = Card("", null, body);
        card.Padding = new Thickness(24, 22, 24, 22);
        return Stack(card, Heading("About"), Card($"{app} {Updater.CurrentVersionText}", $"Its code, its changes and a place to tell about a problem: github.com/{Updater.Repo}.", links));
    }

    // ---------- uninstalling ----------

    /// <summary>AppDeck's exe next to this app's folder (Apps\AppDeck\AppDeck.exe beside Apps\ThisApp), if installed.</summary>
    internal static string? AppDeckExe()
    {
        if (Updater.AppName.StartsWith("AppDeck", StringComparison.OrdinalIgnoreCase)) return null;   // (AppDeck, and its Beta, uninstall themselves)
        try
        {
            var parent = Path.GetDirectoryName(Path.GetDirectoryName(Admin.HomeExe(Updater.AppName)));
            var exe = parent is null ? null : Path.Combine(parent, "AppDeck", "AppDeck.exe");
            return exe is not null && File.Exists(exe) ? exe : null;
        }
        catch { return null; }
    }

    /// <summary>Hands the uninstall to AppDeck when it's installed (it asks, ends this app and cleans up everything), else asks
    /// here and moves the app's folder (and, if ticked, its data) to the Recycle Bin once it has ended.</summary>
    public static void Uninstall(Window? owner)
    {
        if (AppDeckExe() is { } appDeck)
        {
            try
            {
                if (Admin.IsAdmin) Admin.StartAsUser(appDeck, "--uninstall " + Updater.AppName);   // (it isn't given this app's rights)
                else Process.Start(new ProcessStartInfo(appDeck, "--uninstall " + Updater.AppName) { UseShellExecute = false })?.Dispose();
                return;
            }
            catch { /* AppDeck didn't start: uninstall here */ }
        }

        var exe = Admin.HomeExe(Updater.AppName);
        var folder = Path.GetDirectoryName(exe)!;
        var ownFolder = string.Equals(Path.GetFileName(folder), Updater.AppName, StringComparison.OrdinalIgnoreCase);
        var data = Updater.DataFolder;
        var ownData = Directory.Exists(data) && data.Contains(Updater.AppName, StringComparison.OrdinalIgnoreCase);

        var shown = owner is { IsVisible: true };
        var window = new Window
        {
            Title = $"Uninstall {Updater.AppName}", Width = 480, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
            Owner = shown ? owner : null, WindowStartupLocation = shown ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
        };
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = $"Uninstall {Updater.AppName}?", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = R("Text") });
        var what = Note($"{Updater.AppName} closes, and {(ownFolder ? folder : exe)} goes to the Recycle Bin, with its start with Windows entry and shortcuts.");
        what.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(what);
        CheckBox? alsoData = null;
        if (ownData)
        {
            alsoData = new CheckBox { Content = new TextBlock { Text = $"Also move its settings and data to the Recycle Bin ({data})", TextWrapping = TextWrapping.Wrap, Foreground = R("Text") }, Margin = new Thickness(0, 14, 0, 0) };
            body.Children.Add(alsoData);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        var cancel = new Button { Content = "Cancel", MinWidth = 96, IsCancel = true };
        cancel.Click += (_, _) => window.Close();
        var go = new Button { Content = "Uninstall", MinWidth = 110, Margin = new Thickness(8, 0, 0, 0) };
        if (Application.Current?.TryFindResource("DangerFillButton") is Style fill) go.Style = fill;
        var yes = false;
        go.Click += (_, _) => { yes = true; window.Close(); };
        buttons.Children.Add(cancel);
        buttons.Children.Add(go);
        body.Children.Add(buttons);
        body.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) window.DragMove(); };
        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(26, 22, 26, 22), Child = body };
        frame.SetResourceReference(Border.BackgroundProperty, "Bg");
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        window.Content = frame;
        window.ShowDialog();
        if (!yes) return;
        try { BeforeUninstall?.Invoke(); } catch { /* the app's own extra cleanup: never blocks the uninstall */ }

        // start with Windows, shortcuts
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            foreach (var name in run?.GetValueNames() ?? [])
                if (run!.GetValue(name) is string v && v.Contains(exe, StringComparison.OrdinalIgnoreCase)) run.DeleteValue(name, false);
        }
        catch { }
        foreach (var dir in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Startup })
            try { File.Delete(Path.Combine(Environment.GetFolderPath(dir), Updater.AppName + ".lnk")); } catch { }

        // the files go once this app has ended (a running exe can't be moved)
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        const string fs = "[Microsoft.VisualBasic.FileIO.FileSystem]";
        var script = $"Wait-Process -Id {Environment.ProcessId} -Timeout 30 -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds 500; " +
                     "Add-Type -AssemblyName Microsoft.VisualBasic; " +
                     (ownFolder ? $"{fs}::DeleteDirectory({Q(folder)}, 'OnlyErrorDialogs', 'SendToRecycleBin'); " : $"{fs}::DeleteFile({Q(exe)}, 'OnlyErrorDialogs', 'SendToRecycleBin'); ") +
                     (alsoData?.IsChecked == true ? $"{fs}::DeleteDirectory({Q(data)}, 'OnlyErrorDialogs', 'SendToRecycleBin')" : "");
        if (Admin.IsAdmin && File.Exists(Admin.ProtectedExe(Updater.AppName)))
            script += $"; Remove-Item -LiteralPath {Q(Admin.ProtectedFolder(Updater.AppName))} -Recurse -Force";
        try
        {
            var info = new ProcessStartInfo(Admin.PowerShell) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory };
            foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command", script }) info.ArgumentList.Add(a);
            Process.Start(info);
        }
        catch { return; }
        _window?.Close();
        Updater.Quit();
    }

    // ---------- pieces ----------

    private static Brush R(string key) => Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;

    private static TextBlock Note(string text) =>
        new() { Text = text, FontSize = 13, Foreground = R("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };

    private static ControlTemplate? _navTemplate;

    /// <summary>A section in the left column: its icon and its name.</summary>
    private static Button NavItem(string name, string glyph)
    {
        _navTemplate ??= (ControlTemplate)XamlReader.Parse(
            "<ControlTemplate TargetType='Button' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
            "<Border Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'><ContentPresenter VerticalAlignment='Center'/></Border></ControlTemplate>");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16, Width = 32, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = name, FontSize = 15, VerticalAlignment = VerticalAlignment.Center });
        var item = new Button { Template = _navTemplate, Padding = new Thickness(28, 11, 16, 11), Margin = new Thickness(0, 1, 0, 1), Background = Brushes.Transparent, Cursor = Cursors.Hand, Content = row, FocusVisualStyle = null, HorizontalContentAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetName(item, name);
        item.MouseEnter += (_, _) => { if (item.Tag is not true) item.Background = R("CardHover"); };
        item.MouseLeave += (_, _) => { if (item.Tag is not true) item.Background = Brushes.Transparent; };
        return item;
    }

    private static void Mark(Button item, bool on)
    {
        item.Tag = on;
        item.Background = on ? R("Card") : Brushes.Transparent;
        foreach (var t in ((StackPanel)item.Content).Children.OfType<TextBlock>())
        {
            t.Foreground = on ? R("Text") : R("Muted");
            t.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
