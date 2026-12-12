using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ChatDeck.Services;

namespace ChatDeck;

/// <summary>
/// ChatDeck's window: the chats on the left (newest first, grouped by day; New chat, Models, Code mode and Settings; it folds to a
/// strip of icons with its button or Ctrl+B), the open chat or a page on the right, and a status line saying whether Ollama answers.
/// </summary>
internal sealed partial class MainWindow : Window
{
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly StackPanel _chatList = new() { Margin = new Thickness(10, 4, 10, 10) };
    private readonly Grid _right = new();
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Ellipse _statusDot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _startOllama = new() { Content = "Start Ollama", Padding = new Thickness(10, 3, 10, 3), FontSize = 12, Margin = new Thickness(12, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _version = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };

    /// <summary>The models Ollama has for chatting (Code mode's copies left out).</summary>
    private List<string> _models = [];
    private bool _ollamaUp;
    /// <summary>The page on the right other than a chat ("Models", "Settings"), or null for the chat.</summary>
    private string? _onPage;
    private readonly Border _sidebar = new() { BorderThickness = new Thickness(0, 0, 1, 0) };
    private readonly ColumnDefinition _sidebarColumn = new();
    private readonly ScrollViewer _chatScroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    // searching the chats: the box (kept between side bar rebuilds), and a short wait after typing before it looks
    private readonly TextBox _search = new() { Padding = new Thickness(15, 3, 4, 3), FontSize = 13.5 };   // the theme applies Padding twice: 30 left in all
    private readonly Grid _searchBox = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly System.Windows.Threading.DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    /// <summary>Counts the list's fillings, so a search that ends after a newer one is dropped.</summary>
    private int _listRun;

    // the footer's line about the model in memory, with its Free button
    private readonly StackPanel _memoryRow = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 16, 0) };
    private readonly TextBlock _memory = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    private readonly Button _free = new() { Content = "Free memory", Padding = new Thickness(10, 3, 10, 3), FontSize = 12, Margin = new Thickness(10, 0, 0, 0) };
    private readonly System.Windows.Threading.DispatcherTimer _memoryTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private List<LoadedModel> _loaded = [];

    public MainWindow()
    {
        Title = "ChatDeck";
        Width = 1180;
        Height = 820;
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = R("Bg");
        Foreground = R("Text");
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.ico"));
        App.DarkTitleBar(this);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var body = new Grid();
        body.ColumnDefinitions.Add(_sidebarColumn);
        body.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(body);
        _chatScroller.Content = _chatList;
        _sidebar.Background = R("Panel");
        _sidebar.BorderBrush = R("Line");
        body.Children.Add(_sidebar);
        Grid.SetColumn(_right, 1);
        body.Children.Add(_right);

        var footer = Footer();
        Grid.SetRow(footer, 1);
        root.Children.Add(footer);
        Content = root;

        BuildChatPane();
        BuildSearch();
        BuildSidebar();
        InputBindings.Add(new System.Windows.Input.KeyBinding(new Command(ToggleSidebar), System.Windows.Input.Key.B, System.Windows.Input.ModifierKeys.Control));
        InputBindings.Add(new System.Windows.Input.KeyBinding(new Command(FocusSearch), System.Windows.Input.Key.F, System.Windows.Input.ModifierKeys.Control));
        Chats.Changed += () => Dispatcher.BeginInvoke(FillChatList);
        // the Library waits while an answer is written (one model at a time on a 6 GB card), and its page follows its work
        Library.Busy = () => Dispatcher.Invoke(() => Answering);
        Library.Changed += () => Dispatcher.BeginInvoke(() => { if (_onPage == "Library") FillLibrary(); });
        Memory.Changed += () => Dispatcher.BeginInvoke(() => { if (_onPage == "Memory") FillMemory(); });
        ShowChat(null);   // also fills the chat list
        Loaded += async (_, _) => await ConnectAsync(start: true);
        // coming back to the window (say after "ollama pull" in a terminal): look again, new models show up in the list
        Activated += async (_, _) =>
        {
            if (_connecting) return;
            if (_ollamaUp) await RefreshModelsAsync();
            else await ConnectAsync(start: false);
            await UpdateMemoryAsync();
        };
        // what's in memory changes by itself (Ollama frees a model after a while): look again now and then while the window shows
        _memoryTimer.Tick += async (_, _) =>
        {
            if (IsVisible && WindowState != WindowState.Minimized) await UpdateMemoryAsync();
        };
        _memoryTimer.Start();
    }

    internal static Brush R(string key) => (Brush)Application.Current.Resources[key];

    internal static Style S(string key) => (Style)Application.Current.Resources[key];

    internal static void AutomationName(DependencyObject element, string name) => System.Windows.Automation.AutomationProperties.SetName(element, name);

    /// <summary>Puts text on the clipboard (another app may hold it for a moment).</summary>
    internal static void CopyText(string text)
    {
        for (var i = 0; i < 5; i++)
        {
            try
            {
                Clipboard.SetText(text);
                return;
            }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(50); }
        }
    }

    // ---------- the left side ----------

    private bool Collapsed => Store.Current.SidebarCollapsed;

    private void ToggleSidebar()
    {
        Store.Update(x => x.SidebarCollapsed = !x.SidebarCollapsed);
        BuildSidebar();
    }

    /// <summary>The left side, open (logo, New chat, the chats, the pages) or folded to a strip of icons with tooltips.</summary>
    private void BuildSidebar()
    {
        var collapsed = Collapsed;
        _sidebarColumn.Width = new GridLength(collapsed ? 64 : 270);
        var dock = new DockPanel();

        var top = new StackPanel { Margin = collapsed ? new Thickness(10, 14, 10, 10) : new Thickness(16, 14, 12, 10) };
        var toggle = IconButton("\uE700", collapsed ? "Open the side bar (Ctrl+B)" : "Close the side bar (Ctrl+B)", ToggleSidebar);
        AutomationName(toggle, collapsed ? "Open the side bar" : "Close the side bar");
        if (collapsed)
        {
            toggle.HorizontalAlignment = HorizontalAlignment.Center;
            toggle.Margin = new Thickness(0, 0, 0, 12);
            top.Children.Add(toggle);
            var plus = IconButton("\uE710", "New chat", NewChat);
            plus.Style = S("AccentButton");
            plus.ClearValue(BackgroundProperty);   // the accent fill, not IconButton's transparent one
            plus.HorizontalAlignment = HorizontalAlignment.Center;
            AutomationName(plus, "New chat");
            top.Children.Add(plus);
        }
        else
        {
            var title = new DockPanel { Margin = new Thickness(4, 0, 0, 14) };
            DockPanel.SetDock(toggle, Dock.Right);
            title.Children.Add(toggle);
            title.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/icon-256.png")), Width = 28, Height = 28 });
            title.Children.Add(new TextBlock { Text = "ChatDeck", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            top.Children.Add(title);
            var newChat = new Button { Content = IconText("\uE710", "New chat"), Style = S("AccentButton"), Padding = new Thickness(14, 9, 14, 9) };
            AutomationName(newChat, "New chat");
            newChat.Click += (_, _) => NewChat();
            top.Children.Add(newChat);
        }
        // the search box only fits the open side bar (one box, moved between rebuilds: it keeps what's typed)
        if (_searchBox.Parent is Panel searchParent) searchParent.Children.Remove(_searchBox);
        if (!collapsed) top.Children.Add(_searchBox);
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);

        var bottom = new StackPanel { Margin = new Thickness(10, 8, 10, 12) };
        bottom.Children.Add(NavButton("\uE8F1", "Library", ShowLibrary, collapsed, _onPage == "Library"));
        bottom.Children.Add(NavButton("\uE77B", "Memory", ShowMemory, collapsed, _onPage == "Memory"));
        bottom.Children.Add(NavButton("\uE964", "Models", ShowModels, collapsed, _onPage == "Models"));
        bottom.Children.Add(NavButton("\uE943", "Code mode", OpenCodeMode, collapsed, false));
        bottom.Children.Add(NavButton("\uE713", "Settings", ShowSettings, collapsed, _onPage == "Settings"));
        var bottomBorder = new Border { BorderBrush = R("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Child = bottom };
        DockPanel.SetDock(bottomBorder, Dock.Bottom);
        dock.Children.Add(bottomBorder);

        // the chats only fit the open side bar (one scroller, moved between rebuilds: it keeps its place)
        if (_chatScroller.Parent is Panel old) old.Children.Remove(_chatScroller);
        _chatScroller.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        dock.Children.Add(_chatScroller);
        _sidebar.Child = dock;
    }

    /// <summary>A square quiet button with one icon (the side bar's).</summary>
    private static Button IconButton(string glyph, string tip, Action click)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 16 },
            Width = 40,
            Height = 38,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            ToolTip = tip
        };
        b.Click += (_, _) => click();
        return b;
    }

    private static StackPanel IconText(string glyph, string text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White });
        row.Children.Add(new TextBlock { Text = text, FontSize = 14, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White });
        return row;
    }

    /// <summary>A page's button at the bottom of the side bar: icon and name, or only the icon (name as tooltip) when folded.</summary>
    private static Button NavButton(string glyph, string label, Action click, bool iconOnly, bool current)
    {
        var icon = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 15, Width = iconOnly ? double.NaN : 22, VerticalAlignment = VerticalAlignment.Center, Foreground = current ? R("Text") : R("Muted") };
        Button b;
        if (iconOnly)
        {
            b = new Button { Content = icon, Width = 40, Height = 38, Padding = new Thickness(0), Margin = new Thickness(0, 0, 0, 2), ToolTip = label };
        }
        else
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(icon);
            row.Children.Add(new TextBlock { Text = label, FontSize = 14, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            b = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 2) };
        }
        b.Background = current ? R("Card") : Brushes.Transparent;
        AutomationName(b, label);
        b.Click += (_, _) => click();
        return b;
    }

    // ---------- searching the chats ----------

    private void BuildSearch()
    {
        AutomationName(_search, "Search chats");
        _search.ToolTip = "Search the chats' names and messages (Ctrl+F)";
        var icon = Glyph("\uE721", 13);
        icon.Margin = new Thickness(11, 0, 0, 0);
        icon.IsHitTestVisible = false;
        var hint = new TextBlock { Text = "Search chats", FontSize = 13.5, Foreground = R("Muted"), Margin = new Thickness(33, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        _searchBox.Children.Add(_search);
        _searchBox.Children.Add(icon);
        _searchBox.Children.Add(hint);
        _search.TextChanged += (_, _) =>
        {
            hint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _searchTimer.Stop();
            _searchTimer.Start();
        };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            FillChatList();
        };
        _search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape && _search.Text.Length > 0)
            {
                _search.Clear();
                e.Handled = true;
            }
            else if (e.Key == System.Windows.Input.Key.Enter)
            {
                // Enter opens the first chat found
                _searchTimer.Stop();
                e.Handled = true;
                var query = _search.Text.Trim();
                if (query.Length > 0 && Chats.Search(query).FirstOrDefault() is { } hit) ShowChat(Chats.Get(hit.Chat.Id));
            }
        };
    }

    /// <summary>Ctrl+F: opens the side bar if it's folded and puts the cursor in the search box.</summary>
    private void FocusSearch()
    {
        if (Collapsed) ToggleSidebar();
        _search.Focus();
        _search.SelectAll();
    }

    /// <summary>The chats matching the search box (looked for away from the window's thread), with a line of where it matched.</summary>
    private async Task FillSearchAsync(string query, int run)
    {
        List<SearchHit> hits;
        try { hits = await Task.Run(() => Chats.Search(query)); }
        catch (Exception e)
        {
            Log.Write(e, "Search");
            hits = [];
        }
        if (run != _listRun) return;   // the box changed meanwhile: a newer filling is on its way
        _chatList.Children.Clear();
        _chatList.Children.Add(Muted(hits.Count == 0 ? "No chats match." : hits.Count == 1 ? "1 chat" : $"{hits.Count} chats", 12, new Thickness(8, 4, 0, 6)));
        foreach (var hit in hits) _chatList.Children.Add(ChatButton(hit.Chat, hit.Snippet));
    }

    /// <summary>The saved chats, grouped Today / Yesterday / Previous 7 days / Older (or those the search finds); right-click for Rename and Delete.</summary>
    private void FillChatList()
    {
        var run = ++_listRun;
        var query = _search.Text.Trim();
        if (query.Length > 0)
        {
            _ = FillSearchAsync(query, run);
            return;
        }
        _chatList.Children.Clear();
        FillGroups(Chats.All());
    }

    /// <summary>A chat in the list: its title (and under it, when searching, where the words were found).</summary>
    private Button ChatButton(ChatSummary chat, string? snippet)
    {
        var id = chat.Id;
        var current = _onPage is null && _chat?.Id == id;
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = chat.Title, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis });
        if (snippet is not null)
            content.Children.Add(new TextBlock { Text = snippet, FontSize = 12, Foreground = R("Muted"), TextWrapping = TextWrapping.Wrap, MaxHeight = 34, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
        var b = new Button
        {
            Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 2),
            Background = current ? R("Card") : Brushes.Transparent,
            ToolTip = chat.Title.Length > 30 ? chat.Title : null
        };
        AutomationName(b, "Chat: " + chat.Title);
        b.Click += (_, _) => ShowChat(Chats.Get(id));
        b.ContextMenu = ChatMenu(chat);
        return b;
    }

    private void RenameChat(string id)
    {
        if (Chats.TitleOf(id) is not { } title) return;
        if (Dialog.Ask(this, "Rename chat", "The name in the list.", title, "Rename") is not { } name) return;
        // the open chat is a copy: it keeps the new name too (it's saved again after each answer)
        if (_chat?.Id == id)
        {
            _chatTitle.Text = _chat.Title = name;
            _chat.AutoNamed = false;
        }
        Chats.Rename(id, name);
    }

    private void DeleteChat(string id)
    {
        if (Chats.TitleOf(id) is not { } title) return;
        if (!Dialog.Confirm(this, "Delete this chat?", $"\"{title}\" will be gone for good.", "Delete")) return;
        if (_chat?.Id == id) ShowChat(null);   // stops its answer too
        Chats.Delete(id);
    }

    // ---------- footer: Ollama's state ----------

    private UIElement Footer()
    {
        var bar = new DockPanel { Margin = new Thickness(20, 7, 20, 8) };
        DockPanel.SetDock(_version, Dock.Right);
        bar.Children.Add(_version);
        _memory.Foreground = R("Muted");
        AutomationName(_free, "Free graphics memory");
        _free.ToolTip = "Take the model out of memory now, so games and other apps get the graphics card back. The next message loads it again (a few seconds).";
        _free.Click += async (_, _) => await FreeMemoryAsync();
        _memoryRow.Children.Add(_memory);
        _memoryRow.Children.Add(_free);
        DockPanel.SetDock(_memoryRow, Dock.Right);
        bar.Children.Add(_memoryRow);
        bar.Children.Add(_statusDot);
        _startOllama.Click += async (_, _) => await ConnectAsync(start: true);
        AutomationName(_startOllama, "Start Ollama");
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(_status);
        left.Children.Add(_startOllama);
        bar.Children.Add(left);
        _version.Foreground = R("Muted");
        _version.Text = "ChatDeck " + App.VersionText;
        SetStatus(false, "Looking for Ollama…");
        return new Border { Background = R("Panel"), BorderBrush = R("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Child = bar };
    }

    private void SetStatus(bool good, string text, bool offerStart = false)
    {
        _statusDot.Fill = good ? R("Good") : offerStart ? R("Danger") : R("Muted");
        _status.Text = text;
        _status.Foreground = R("Muted");
        _startOllama.Visibility = offerStart ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool _connecting;

    /// <summary>Finds Ollama (starting it when <paramref name="start"/>), then reads its models.</summary>
    private async Task ConnectAsync(bool start)
    {
        if (_connecting) return;
        _connecting = true;
        try
        {
            SetStatus(false, start ? "Starting Ollama…" : "Looking for Ollama…");
            var up = start ? await Ollama.EnsureRunningAsync() : await Ollama.VersionAsync() is not null;
            if (!up)
            {
                _ollamaUp = false;
                SetStatus(false, "Ollama isn't running.", offerStart: true);
                UpdateComposer();
                return;
            }
            await RefreshModelsAsync();
            await UpdateMemoryAsync();
        }
        finally { _connecting = false; }
    }

    /// <summary>Reads Ollama's models again; the model list is only refilled when they changed.</summary>
    private async Task RefreshModelsAsync()
    {
        var changed = true;
        try
        {
            var version = Ollama.VersionAsync();
            var all = await Ollama.ModelsAsync();   // read once: the chat models and the Library's model both come from it
            var models = await Ollama.ChatModelsAsync(all);
            changed = !_ollamaUp || !models.SequenceEqual(_models);
            _hasEmbed = Ollama.HasEmbedModel(all);
            _models = models;
            _ollamaUp = true;
            SetStatus(true, _models.Count == 0
                ? $"Ollama {await version} is running, but has no models yet. {Ollama.PullHint}"
                : $"Ollama {await version}  ·  {_models.Count} {(_models.Count == 1 ? "model" : "models")}  ·  everything stays on this PC");
        }
        catch (Exception e)
        {
            Log.Write(e, "Models");
            _ollamaUp = false;
            SetStatus(false, "Ollama isn't answering.", offerStart: true);
        }
        if (_ollamaUp) StartLibrary();
        if (changed)
        {
            ChooseModel();
            if (_onPage == "Models") FillInstalled();
        }
        UpdateComposer();
    }

    // ---------- the model in memory ----------

    /// <summary>Shows in the footer which models Ollama has in memory now and how much of the graphics card they take.</summary>
    private async Task UpdateMemoryAsync()
    {
        _loaded = _ollamaUp ? await Ollama.LoadedAsync() : [];
        if (_loaded.Count == 0)
        {
            _memoryRow.Visibility = Visibility.Collapsed;
            return;
        }
        var vram = _loaded.Sum(m => m.Vram);
        var names = string.Join(", ", _loaded.Select(m => m.Name.StartsWith(Ollama.CodePrefix, StringComparison.OrdinalIgnoreCase) ? "Code mode's model" : m.Name));
        _memory.Text = vram > 0 ? $"{names} in memory  ·  {vram / 1e9:0.0} GB of graphics memory" : $"{names} in memory";
        _memory.ToolTip = string.Join("\n", _loaded.Select(m => $"{m.Name}: {m.Vram / 1e9:0.0} GB on the graphics card, {Math.Max(0, m.Size - m.Vram) / 1e9:0.0} GB in RAM"));
        _memoryRow.Visibility = Visibility.Visible;
    }

    /// <summary>Takes every model out of memory now (an answer being written stops first). Also the tray menu's.</summary>
    public async Task FreeMemoryAsync()
    {
        StopAnswer();
        _free.IsEnabled = false;
        try
        {
            foreach (var model in await Ollama.LoadedAsync())
            {
                try { await Ollama.UnloadAsync(model.Name); }
                catch (Exception e) { Log.Write(e, "Free " + model.Name); }
            }
        }
        finally { _free.IsEnabled = true; }
        await UpdateMemoryAsync();
    }

    // ---------- settings ----------

    /// <summary>Puts a page (not a chat) on the right; an answer being written stops.</summary>
    private void ShowPage(string name, UIElement page)
    {
        StopAnswer();
        _onPage = name;
        FillChatList();
        BuildSidebar();
        _right.Children.Clear();
        _right.Children.Add(page);
    }

    private void ShowSettings()
    {

        var page = new StackPanel { Margin = new Thickness(36, 28, 36, 36), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        page.Children.Add(new TextBlock { Text = "Settings", FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 18) });
        var s = Store.Current;

        // Ollama
        var url = new TextBox { Text = s.OllamaUrl, Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationName(url, "Ollama address");
        var check = new Button { Content = "Check", Margin = new Thickness(8, 0, 0, 0) };
        var checkResult = Muted("", 12.5, new Thickness(12, 0, 0, 0));
        checkResult.VerticalAlignment = VerticalAlignment.Center;
        check.Click += async (_, _) =>
        {
            var value = url.Text.Trim();
            if (!Uri.TryCreate(value, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https"))
            {
                checkResult.Text = "That isn't a web address (like http://localhost:11434).";
                return;
            }
            Store.Update(x => x.OllamaUrl = value);
            checkResult.Text = "Checking…";
            var version = await Ollama.VersionAsync();
            checkResult.Text = version is null ? "Nothing answers there." : $"Ollama {version} answers.";
            if (version is not null) await RefreshModelsAsync();
        };
        var urlRow = new StackPanel { Orientation = Orientation.Horizontal };
        urlRow.Children.Add(url);
        urlRow.Children.Add(check);
        urlRow.Children.Add(checkResult);
        page.Children.Add(Card("Updates", "New versions of ChatDeck, from its GitHub page.", DeckUpdates.UpdatesPanel.Create(this)));
        page.Children.Add(Card("Ollama", "Where ChatDeck finds Ollama. Leave it as it is unless Ollama runs on another PC.", urlRow));

        // chatting
        var think = Switch("Let models think before answering", s.Think, v => Store.Update(x => x.Think = v));
        var titles = Switch("Let the model name new chats", s.AutoTitle, v => Store.Update(x => x.AutoTitle = v));
        titles.Margin = new Thickness(0, 10, 0, 0);
        var toolSwitch = Switch("Let models use tools (calculator, date and time, Library search)", s.Tools, v => Store.Update(x => x.Tools = v));
        toolSwitch.Margin = new Thickness(0, 10, 0, 0);
        var pcSwitch = Switch("Let models use this PC (files, programs, commands)", s.PcAccess, v => Store.Update(x => x.PcAccess = v));
        pcSwitch.Margin = new Thickness(36, 10, 0, 0);
        var chatting = new StackPanel();
        chatting.Children.Add(think);
        chatting.Children.Add(titles);
        chatting.Children.Add(toolSwitch);
        chatting.Children.Add(pcSwitch);
        page.Children.Add(Card("Chat", "Models that can think (like qwen3) first reason it through: slower, often better. Their thinking is folded away under each answer. You can also switch it with the Think button in the message box. After the first answer, the model can give the chat a short name (a second or two). Models that can use tools (like qwen3) work out sums with a calculator instead of guessing, know today's date, and can search the Library. With this PC on, they can also look through your folders and files, see what's running, and, after you allow it each time, write or move files, put things in the Recycle Bin, run commands and open programs.", chatting));

        // instructions and presets
        var mine = new TextBox { Text = s.Instructions, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80, MaxHeight = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationName(mine, "Your instructions");
        mine.LostKeyboardFocus += (_, _) => Store.Update(x => x.Instructions = mine.Text.Trim());
        page.Children.Add(Card("Your instructions", "Every chat gets these first: things about you, or how you like answers (\"I'm a C# developer\", \"answer in British English\"). Leave it empty for none.", mine));

        var presets = new StackPanel();
        void FillPresets()
        {
            presets.Children.Clear();
            foreach (var preset in Store.Current.Presets)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var edit = SmallButton("Edit", "Edit preset " + preset.Name);
                var name = preset.Name;
                edit.Click += (_, _) =>
                {
                    if (PresetDialog.Edit(this, name) is not { } saved) return;
                    // the open chat (a copy) follows a renamed preset too
                    if (_preset == name) _preset = saved;
                    if (_chat?.Preset == name) _chat.Preset = saved;
                    FillPresets();
                };
                var delete = SmallButton("Delete", "Delete preset " + preset.Name);
                delete.Click += (_, _) =>
                {
                    if (!Dialog.Confirm(this, "Delete this preset?", $"\"{name}\" will be gone. Chats that used it answer without a preset.", "Delete")) return;
                    Store.Update(x => x.Presets.RemoveAll(p => p.Name == name));
                    FillPresets();
                };
                buttons.Children.Add(edit);
                buttons.Children.Add(delete);
                DockPanel.SetDock(buttons, Dock.Right);
                row.Children.Add(buttons);
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = preset.Name, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
                text.Children.Add(new TextBlock { Text = preset.Instructions.Split('\n')[0], FontSize = 12.5, Foreground = R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
                row.Children.Add(text);
                presets.Children.Add(row);
            }
            var add = new Button { Content = "Add a preset", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
            AutomationName(add, "Add a preset");
            add.Click += (_, _) => { if (PresetDialog.Edit(this, null) is not null) FillPresets(); };
            presets.Children.Add(add);
        }
        FillPresets();
        page.Children.Add(Card("Presets", "Instructions with a name, picked per chat with the Preset button in the message box.", presets));

        // quick ask
        var keyNote = Muted("", 12.5, new Thickness(0, 8, 0, 0));
        void ShowKeyState(string name)
        {
            var off = name == "Off";
            var works = off || App.HotkeyWorks;
            keyNote.Text = off ? "Quick ask is only in the tray menu." : works ? $"Press {name} in any app." : $"Another app already uses {name}: pick another.";
            keyNote.Foreground = works ? R("Muted") : R("Danger");
        }
        var key = new ComboBox { Width = 300, HorizontalAlignment = HorizontalAlignment.Left, ItemsSource = Hotkey.Choices.Select(c => c.Name).ToList() };
        AutomationName(key, "Quick ask key");
        key.SelectedItem = Hotkey.Choices.Any(c => c.Name == s.QuickKey) ? s.QuickKey : "Off";
        key.SelectionChanged += (_, _) =>
        {
            if (key.SelectedItem is not string name) return;
            Store.Update(x => x.QuickKey = name);
            App.SetHotkey(name);
            ShowKeyState(name);
        };
        ShowKeyState((string)key.SelectedItem);
        var quick = new StackPanel();
        quick.Children.Add(key);
        quick.Children.Add(keyNote);
        page.Children.Add(Card("Quick ask", "A small box over any app for a quick question: Enter asks, Esc closes, Ctrl+Enter keeps it as a chat. It answers without thinking, for speed, and nothing is saved unless you keep it.", quick));

        // talking
        page.Children.Add(Card("Talking", "The microphone button in the message box (or Ctrl+Shift+M) listens until you press it again, then writes what you said into the box. Whisper does it on this PC's processor, in any language.", VoiceSettings()));

        // graphics memory
        (string Label, string Value)[] keeps =
        [
            ("Free it right after each answer", "0"),
            ("1 minute", "1m"),
            ("5 minutes (Ollama's own choice)", "5m"),
            ("30 minutes", "30m"),
            ("Until I free it", "-1")
        ];
        var keep = new ComboBox { Width = 300, HorizontalAlignment = HorizontalAlignment.Left, ItemsSource = keeps.Select(k => k.Label).ToList() };
        AutomationName(keep, "Keep the model in memory");
        keep.SelectedIndex = Math.Max(0, Array.FindIndex(keeps, k => k.Value == s.KeepAlive));
        keep.SelectionChanged += (_, _) => { if (keep.SelectedIndex >= 0) Store.Update(x => x.KeepAlive = keeps[keep.SelectedIndex].Value); };
        var savingNote = Muted("", 12.5, new Thickness(0, 8, 0, 0));
        CheckBox? saving = null;
        saving = Switch("Use less memory for long chats", Ollama.SavesMemory, async on =>
        {
            saving!.IsEnabled = false;
            StopAnswer();
            savingNote.Text = "Restarting Ollama…";
            var up = await Ollama.SetSavesMemoryAsync(on);
            savingNote.Text = up ? (on ? "On: Ollama restarted with it." : "Off: Ollama restarted without it.") : "Ollama didn't start again: press Start Ollama at the bottom.";
            saving.IsEnabled = true;
            await ConnectAsync(start: false);
        });
        AutomationName(saving, "Use less memory for long chats");
        var memory = new StackPanel();
        memory.Children.Add(keep);
        saving.Margin = new Thickness(0, 14, 0, 0);
        memory.Children.Add(saving);
        memory.Children.Add(Muted("Ollama's flash attention and 8-bit context memory: about half the memory for long chats and Code mode, with barely any difference in answers. It's a Windows setting for Ollama itself, so other apps using Ollama get it too. Switching restarts Ollama.", 12.5, new Thickness(0, 6, 0, 0)));
        memory.Children.Add(savingNote);
        page.Children.Add(Card("Graphics memory", "How long the model stays in memory after an answer. While it's there, the next answer starts at once, but the graphics card has less room for games. Loading it again takes a few seconds. The Free memory button at the bottom of the window (and in the tray menu) frees it right away.", memory));

        // Code mode
        var claude = CodeMode.FindClaude();
        var claudeLine = Muted(claude is null ? CodeMode.NotInstalled : "Claude Code: " + claude, 12.5);
        if (claude is null) claudeLine.Foreground = R("Danger");
        page.Children.Add(Card("Code mode",
            "Code mode opens Claude Code in a folder, running on a local model through Ollama, so it works without the internet. Small local models are much weaker than Claude and slow on a laptop GPU: good for simple edits and questions about files. The model and window are picked each time you open it.",
            claudeLine));

        // this PC
        var startup = Switch("Start ChatDeck with Windows (in the tray)", App.StartsWithWindows, v => App.StartsWithWindows = v);
        var data = new Button { Content = "Open the data folder", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        data.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(Paths.Data) { UseShellExecute = true }); } catch (Exception e) { Log.Write(e, "Open data folder"); } };
        var pc = new StackPanel();
        pc.Children.Add(startup);
        pc.Children.Add(data);
        page.Children.Add(Card("This PC", "Chats are saved as files in ChatDeck's data folder. Nothing is sent anywhere.", pc));

        ShowPage("Settings", new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page });
    }

    /// <summary>A settings card: a title, what it's about, then its controls.</summary>
    private static Border Card(string title, string text, UIElement child)
    {
        var panel = new StackPanel();
        panel.Children.Add(Heading(title));
        panel.Children.Add(Muted(text, margin: new Thickness(0, 6, 0, 12)));
        panel.Children.Add(child);
        var card = CardBorder(panel, new Thickness(20, 18, 20, 18));
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    /// <summary>A labelled on/off switch.</summary>
    private static CheckBox Switch(string label, bool on, Action<bool> changed)
    {
        var box = new CheckBox { Content = label, IsChecked = on, Style = S("Switch") };
        box.Checked += (_, _) => changed(true);
        box.Unchecked += (_, _) => changed(false);
        return box;
    }

    // ---------- shared pieces (also used by Render, Dialog and CodeWindow) ----------

    /// <summary>The rounded panel-colored box of cards and dialogs.</summary>
    internal static Border CardBorder(UIElement child, Thickness padding) => new()
    {
        Background = R("Panel"),
        BorderBrush = R("Line"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = padding,
        Child = child
    };

    /// <summary>A card's or dialog's title.</summary>
    internal static TextBlock Heading(string text) =>
        new() { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };

    /// <summary>Quieter, wrapping text: explanations, hints, notes.</summary>
    internal static TextBlock Muted(string text, double size = 13, Thickness? margin = null) =>
        new() { Text = text, FontSize = size, Foreground = R("Muted"), TextWrapping = TextWrapping.Wrap, Margin = margin ?? new Thickness(0) };

    /// <summary>One icon from the icon font, centered on its line (quiet gray unless a brush is given).</summary>
    internal static TextBlock Glyph(string glyph, double size, Brush? brush = null) =>
        new() { Text = glyph, FontFamily = Icons, FontSize = size, Foreground = brush ?? R("Muted"), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>An icon and a label side by side, in one color (the composer's chips).</summary>
    internal static StackPanel IconLabel(string glyph, string label, Brush brush, double size = 13)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Glyph(glyph, size, brush));
        row.Children.Add(new TextBlock { Text = label, FontSize = size, Foreground = brush, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    /// <summary>A menu item with a tick on the right when it's the current choice (the theme's menus draw no check marks).</summary>
    internal static MenuItem CheckItem(string label, bool current, Action click)
    {
        var header = new DockPanel { MinWidth = 200 };
        var check = Glyph(current ? "\uE73E" : "", 12, R("AccentHover"));
        check.Margin = new Thickness(16, 0, 0, 0);
        DockPanel.SetDock(check, Dock.Right);
        header.Children.Add(check);
        header.Children.Add(new TextBlock { Text = label });
        var item = new MenuItem { Header = header };
        AutomationName(item, label);
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>A small quiet button (Copy, Try again, …).</summary>
    internal static Button SmallButton(string text, string name)
    {
        var b = new Button { Content = text, FontSize = 12, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), Background = Brushes.Transparent, Foreground = R("Muted") };
        AutomationName(b, name);
        return b;
    }

    /// <summary>A small Copy button that puts <paramref name="text"/> on the clipboard and then says "Copied".</summary>
    internal static Button CopyButton(string text, string name)
    {
        var b = SmallButton("Copy", name);
        b.Click += (_, _) => { CopyText(text); b.Content = "Copied"; };
        return b;
    }

    // ---------- Code mode ----------

    public async void OpenCodeMode()
    {
        if (_ollamaUp) await RefreshModelsAsync();   // a model pulled a moment ago is in the list too
        if (!_ollamaUp)
        {
            Dialog.Tell(this, "Ollama isn't running", "Code mode runs Claude Code on a model in Ollama. Start Ollama first (the button at the bottom).");
            return;
        }
        new CodeWindow(this, _models).ShowDialog();
    }
}

/// <summary>A command that runs an action (for keyboard shortcuts).</summary>
internal sealed class Command(Action run) : System.Windows.Input.ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run();
}
