using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ChatDeck.Services;

namespace ChatDeck;

/// <summary>
/// The chat on the right: its title on top, the messages in the middle (answers stream in, drawn from their Markdown), and at the
/// bottom one rounded card to write in, with Think, the model and Send/Stop under the text (Enter sends, Shift+Enter is a new line).
/// </summary>
internal sealed partial class MainWindow
{
    private const double ColumnWidth = 820;

    private readonly Grid _chatPane = new();
    private readonly TextBlock _chatTitle = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _messages = new() { MaxWidth = ColumnWidth, Margin = new Thickness(32, 24, 32, 24) };
    private readonly ScrollViewer _scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    // the composer: one rounded card holding the message box, and under it Think, the model and Send/Stop (like Claude's)
    private readonly Border _composer = new()
    {
        Background = R("Panel"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(16),
        Padding = new Thickness(16, 12, 10, 10),
        MaxWidth = ColumnWidth,
        Margin = new Thickness(32, 6, 32, 18),
        Cursor = Cursors.IBeam
    };
    private readonly TextBox _input = new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 26,
        MaxHeight = 240,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontSize = 14.5,
        Padding = new Thickness(0, 2, 0, 8)
    };
    private readonly TextBlock _placeholder = new() { FontSize = 14.5, Foreground = R("Muted"), Margin = new Thickness(2, 2, 0, 0), IsHitTestVisible = false };
    private readonly Button _thinkButton = new() { Background = Brushes.Transparent, Padding = new Thickness(10, 5, 10, 5), Cursor = Cursors.Hand };
    private readonly Button _modelButton = new() { Background = Brushes.Transparent, Padding = new Thickness(10, 5, 8, 5), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand };
    private readonly TextBlock _modelName = new() { FontSize = 13, Foreground = R("Muted"), VerticalAlignment = VerticalAlignment.Center };
    /// <summary>Send (an arrow), or Stop (a square) while an answer comes.</summary>
    private readonly Button _send = new();

    // how full the chat's context is: a small bar and a number in the composer, and a warning over it when it's nearly full
    private readonly StackPanel _context = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
    private readonly Border _contextFill = new() { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _contextText = new() { FontSize = 12, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _fullBanner = new()
    {
        CornerRadius = new CornerRadius(12),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(16, 10, 10, 10),
        MaxWidth = ColumnWidth,
        Margin = new Thickness(32, 6, 32, 0),
        Visibility = Visibility.Collapsed
    };
    private readonly TextBlock _fullText = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private const double ContextBarWidth = 44;

    // files waiting to go with the next message: chips over the box, the attach button under it
    private readonly List<Attachment> _pending = [];
    private readonly WrapPanel _pendingRow = new() { Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    private readonly Button _attachButton = new() { Background = Brushes.Transparent, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 4, 0), Cursor = Cursors.Hand };

    // the header's buttons, and the preset chip in the composer
    private readonly Button _pinButton = new() { Background = Brushes.Transparent, Width = 36, Height = 32, Padding = new Thickness(0) };
    private readonly Button _exportButton = new() { Background = Brushes.Transparent, Width = 36, Height = 32, Padding = new Thickness(0) };
    private readonly Button _presetButton = new() { Background = Brushes.Transparent, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 4, 0), Cursor = Cursors.Hand };
    /// <summary>The preset the open chat answers with (or a new chat will).</summary>
    private string _preset = "";

    private Chat? _chat;
    /// <summary>The model the open chat uses (or new chats start with).</summary>
    private string _model = "";
    private bool _canThink;
    /// <summary>The model can see pictures ("vision").</summary>
    private bool _canSee;

    // the answer being written
    private CancellationTokenSource? _answering;
    private LiveAnswer? _live;
    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };

    private bool Answering => _answering is not null;

    private void BuildChatPane()
    {
        _chatPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _chatPane.RowDefinitions.Add(new RowDefinition());
        _chatPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new DockPanel { Margin = new Thickness(24, 9, 14, 9) };
        _exportButton.Content = Glyph("\uEDE1", 15);
        _exportButton.ToolTip = "Export this chat (Markdown, text or web page)";
        AutomationName(_exportButton, "Export the chat");
        _exportButton.Click += (_, _) => { if (_chat is not null) ExportChat(_chat.Id); };
        _pinButton.Click += (_, _) => { if (_chat is not null) SetPinned(_chat.Id, !_chat.Pinned); };
        DockPanel.SetDock(_exportButton, Dock.Right);
        DockPanel.SetDock(_pinButton, Dock.Right);
        head.Children.Add(_exportButton);
        head.Children.Add(_pinButton);
        _chatTitle.Margin = new Thickness(0, 5, 0, 5);
        head.Children.Add(_chatTitle);
        _chatPane.Children.Add(new Border { BorderBrush = R("Line"), BorderThickness = new Thickness(0, 0, 0, 1), Child = head });

        _scroller.Content = _messages;
        // the wheel always scrolls the page, also over the selectable text boxes inside it (they'd keep it otherwise)
        _scroller.PreviewMouseWheel += (_, e) =>
        {
            _scroller.ScrollToVerticalOffset(_scroller.VerticalOffset - e.Delta * SystemParameters.WheelScrollLines * 16.0 / 120);
            e.Handled = true;
        };
        Grid.SetRow(_scroller, 1);
        _chatPane.Children.Add(_scroller);

        var bottom = new StackPanel();
        Grid.SetRow(bottom, 2);
        bottom.Children.Add(BuildFullBanner());
        _composer.Child = BuildComposer();
        bottom.Children.Add(_composer);
        _chatPane.Children.Add(bottom);

        _liveTimer.Tick += (_, _) => DrawLive();

        // files dropped anywhere on the chat go with the next message (Preview: before the message box takes them as text)
        _chatPane.AllowDrop = true;
        _chatPane.PreviewDragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        _chatPane.PreviewDrop += async (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            e.Handled = true;
            await AddFilesAsync(files);
        };
    }

    private UIElement BuildComposer()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _pendingRow.Cursor = Cursors.Arrow;
        grid.Children.Add(_pendingRow);
        Grid.SetRow(_input, 1);
        Grid.SetRow(_placeholder, 1);

        _input.Style = S("BareInput");
        AutomationName(_input, "Message");
        _input.PreviewKeyDown += InputKey;
        _input.TextChanged += (_, _) => UpdateSendState();
        _input.GotKeyboardFocus += (_, _) => _composer.BorderBrush = R("Muted");
        _input.LostKeyboardFocus += (_, _) => _composer.BorderBrush = R("Line");
        _composer.BorderBrush = R("Line");
        // a click anywhere on the card (not on its buttons) goes to the box
        _composer.MouseLeftButtonDown += (_, _) => _input.Focus();
        grid.Children.Add(_input);
        grid.Children.Add(_placeholder);

        var bar = new DockPanel { Margin = new Thickness(0, 4, 0, 0), Cursor = Cursors.Arrow };
        Grid.SetRow(bar, 2);

        // attach: files (text, code, PDF, Word) and pictures; also by dropping them on the chat or pasting (Ctrl+V)
        _attachButton.Content = Glyph("\uE723", 15);
        AutomationName(_attachButton, "Attach files");
        _attachButton.ToolTip = "Attach files or pictures (or drop them here, or paste with Ctrl+V)";
        _attachButton.Click += async (_, _) => await PickFilesAsync();
        DockPanel.SetDock(_attachButton, Dock.Left);
        bar.Children.Add(_attachButton);
        BuildMic(bar);

        // Think: a chip that's lit while on (only for models that can think)
        AutomationName(_thinkButton, "Think before answering");
        _thinkButton.ToolTip = "Let the model reason it through first: slower, often better";
        _thinkButton.Click += (_, _) => { Store.Update(x => x.Think = !x.Think); UpdateComposer(); };
        DockPanel.SetDock(_thinkButton, Dock.Left);
        bar.Children.Add(_thinkButton);

        // the preset: instructions with a name ("Coder", …), picked per chat
        AutomationName(_presetButton, "Preset");
        _presetButton.ToolTip = "Instructions the model follows in this chat";
        _presetButton.Click += (_, _) => ShowPresetMenu();
        DockPanel.SetDock(_presetButton, Dock.Left);
        bar.Children.Add(_presetButton);

        _send.Style = S("ComposerButton");
        _send.Click += (_, _) => { if (Answering) StopAnswer(); else Send(); };
        DockPanel.SetDock(_send, Dock.Right);
        bar.Children.Add(_send);

        // the model: its name with a little arrow; a click lists the others
        var model = new StackPanel { Orientation = Orientation.Horizontal };
        model.Children.Add(_modelName);
        model.Children.Add(new TextBlock { Text = "", FontFamily = Icons, FontSize = 10, Foreground = R("Muted"), Margin = new Thickness(7, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        _modelButton.Content = model;
        AutomationName(_modelButton, "Model");
        _modelButton.Click += (_, _) => ShowModelMenu();
        DockPanel.SetDock(_modelButton, Dock.Right);
        bar.Children.Add(_modelButton);

        // how full the context is
        _context.Children.Add(new Border { Width = ContextBarWidth, Height = 4, CornerRadius = new CornerRadius(2), Background = R("Card"), Child = _contextFill, VerticalAlignment = VerticalAlignment.Center });
        _context.Children.Add(_contextText);
        DockPanel.SetDock(_context, Dock.Right);
        bar.Children.Add(_context);
        bar.Children.Add(new Border());   // fills the middle

        grid.Children.Add(bar);
        return grid;
    }

    private UIElement BuildFullBanner()
    {
        _fullBanner.Background = R("Panel");
        var row = new DockPanel();
        var start = new Button { Content = "New chat", Padding = new Thickness(12, 5, 12, 5), FontSize = 12.5, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        AutomationName(start, "Start a new chat");
        start.Click += (_, _) => NewChat();
        DockPanel.SetDock(start, Dock.Right);
        row.Children.Add(start);
        var warning = Glyph("\uE7BA", 15, R("Warn"));
        warning.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(warning);
        row.Children.Add(_fullText);
        _fullBanner.Child = row;
        return _fullBanner;
    }

    /// <summary>
    /// About how much of the context the open chat fills (tokens): Ollama's count after the last answer, plus a guess (4 characters a
    /// token) for what came after it or for chats from before ChatDeck counted.
    /// </summary>
    private int ContextUsed()
    {
        var messages = _chat?.Messages ?? [];
        var last = messages.FindLastIndex(m => m.Role == "assistant" && m.ContextTokens > 0);
        var counted = last >= 0 ? messages[last].ContextTokens : 0;
        var guessed = messages.Skip(last + 1).Where(m => !m.Failed).Sum(m => Attachments.Compose(m).Length / 4 + m.Attachments.Count(a => a.IsImage) * 300);
        return counted + guessed + _pending.Sum(Attachments.Tokens);
    }

    /// <summary>The context bar and the warning over the message box when the chat is nearly full.</summary>
    private void UpdateContext()
    {
        var used = ContextUsed();
        if (used == 0)
        {
            _context.Visibility = Visibility.Collapsed;
            _fullBanner.Visibility = Visibility.Collapsed;
            return;
        }
        var share = Math.Min(1.0, used / (double)Ollama.ChatContext);
        var percent = (int)Math.Round(share * 100);
        var brush = percent >= 90 ? R("Danger") : percent >= 75 ? R("Warn") : R("Muted");
        _context.Visibility = Visibility.Visible;
        _contextFill.Width = Math.Max(2, ContextBarWidth * share);
        _contextFill.Background = brush;
        _contextText.Text = $"{percent}%";
        _contextText.Foreground = brush;
        _context.ToolTip = $"This chat fills about {percent}% of what the model can keep in mind ({used:N0} of {Ollama.ChatContext:N0} tokens). " +
                           "When it's full, the model starts forgetting the beginning of the chat.";
        AutomationName(_context, $"Context {percent}% full");

        _fullBanner.Visibility = percent >= 80 ? Visibility.Visible : Visibility.Collapsed;
        _fullBanner.BorderBrush = brush;
        _fullText.Text = percent >= 100
            ? "This chat is full: the model no longer sees how it began, so it may forget what was said there. A new chat starts fresh."
            : $"This chat is {percent}% full. Soon the model starts forgetting how it began. For something new, start a new chat.";
    }

    private async void InputKey(object sender, KeyEventArgs e)
    {
        // Ctrl+V with a picture or files on the clipboard attaches them (text pastes as usual)
        if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            try
            {
                if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
                {
                    e.Handled = true;
                    AddImage(image, "Pasted picture");
                }
                else if (Clipboard.ContainsFileDropList())
                {
                    e.Handled = true;
                    await AddFilesAsync(Clipboard.GetFileDropList().Cast<string>().ToList());
                }
            }
            catch (Exception ex) { Log.Write(ex, "Paste"); }
            return;
        }
        if (e.Key != Key.Enter) return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;   // a new line
        e.Handled = true;
        if (!Answering) Send();
    }

    /// <summary>Opens a chat made elsewhere (Quick ask's "Continue in ChatDeck"), and lets the model name it.</summary>
    public void OpenChat(Chat chat)
    {
        ShowChat(chat);
        if (Store.Current.AutoTitle && chat.Messages.Count == 2) _ = NameChatAsync(chat, chat.Model);
    }

    public void NewChat()
    {
        ShowChat(null);
        _input.Focus();
    }

    /// <summary>Shows a chat (null = a new, empty one). Leaving a chat stops the answer it's getting.</summary>
    private void ShowChat(Chat? chat)
    {
        if (Answering && chat?.Id != _chat?.Id) StopAnswer();
        if (_onPage is not null)
        {
            _onPage = null;
            BuildSidebar();   // no page button lit any more
        }
        _chat = chat;
        if (!_right.Children.Contains(_chatPane))
        {
            _right.Children.Clear();
            _right.Children.Add(_chatPane);
        }
        _chatTitle.Text = chat?.Title ?? "New chat";
        _preset = chat?.Preset ?? "";
        UpdateHeader();
        ChooseModel();
        DrawMessages();
        FillChatList();
        UpdateComposer();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => _input.Focus());
    }

    // ---------- the model ----------

    /// <summary>The open chat's model (even one that's gone since: Send says so), else the last one picked, else the first there is.</summary>
    private void ChooseModel()
    {
        var want = _chat?.Model is { Length: > 0 } m ? m : Store.Current.ChatModel;
        _model = _models.FirstOrDefault(n => n.Equals(want, StringComparison.OrdinalIgnoreCase))
            ?? (_chat is not null && want.Length > 0 ? want : _models.FirstOrDefault() ?? "");
        _ = UpdateThinkAsync();
    }

    private void ShowModelMenu()
    {
        if (_models.Count == 0)
        {
            ShowModels();
            return;
        }
        var menu = new ContextMenu { PlacementTarget = _modelButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var name in _models)
            menu.Items.Add(CheckItem(name, name.Equals(_model, StringComparison.OrdinalIgnoreCase), () => PickModel(name)));
        menu.Items.Add(new Separator());
        var manage = new MenuItem { Header = "Manage models…" };
        manage.Click += (_, _) => ShowModels();
        menu.Items.Add(manage);
        // right edges together, so it stays inside the window
        menu.Opened += (_, _) => menu.HorizontalOffset = _modelButton.ActualWidth - menu.ActualWidth;
        menu.IsOpen = true;
    }

    private void PickModel(string model)
    {
        _model = model;
        Store.Update(x => x.ChatModel = model);
        if (_chat is not null && _chat.Model != model)
        {
            _chat.Model = model;
            Chats.Save(_chat);
        }
        _ = UpdateThinkAsync();
        UpdateComposer();
    }

    /// <summary>The header's Pin and Export buttons (only for a saved chat).</summary>
    private void UpdateHeader()
    {
        var saved = _chat is { Messages.Count: > 0 };
        _pinButton.Visibility = _exportButton.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;
        var pinned = _chat?.Pinned == true;
        _pinButton.Content = Glyph(pinned ? "\uE77A" : "\uE718", 15, pinned ? R("AccentHover") : null);
        _pinButton.ToolTip = pinned ? "Unpin" : "Pin to the top of the list";
        AutomationName(_pinButton, pinned ? "Unpin the chat" : "Pin the chat");
    }

    private void ShowPresetMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _presetButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        menu.Items.Add(CheckItem("No preset", _preset == "", () => PickPreset("")));
        foreach (var p in Store.Current.Presets)
        {
            var name = p.Name;
            menu.Items.Add(CheckItem(name, name == _preset, () => PickPreset(name)));
        }
        menu.Items.Add(new Separator());
        var manage = new MenuItem { Header = "Manage presets…" };
        manage.Click += (_, _) => ShowSettings("Chat");
        menu.Items.Add(manage);
        menu.IsOpen = true;
    }

    private void PickPreset(string name)
    {
        _preset = name;
        if (_chat is { Messages.Count: > 0 } chat && chat.Preset != name)
        {
            chat.Preset = name;
            Chats.Save(chat);
        }
        UpdateComposer();
    }

    /// <summary>The Think chip is only there for models that can think.</summary>
    private async Task UpdateThinkAsync()
    {
        var model = _model;
        var capabilities = model.Length > 0 ? await Ollama.CapabilitiesAsync(model) : [];
        if (model != _model) return;
        _canThink = capabilities.Contains("thinking");
        _canSee = capabilities.Contains("vision");
        FillPending();   // pictures are marked when the model can't see them
        UpdateComposer();
    }

    private void UpdateComposer()
    {
        var mode = Answering ? "Stop" : "Send";
        if (_send.Tag as string != mode)
        {
            _send.Tag = mode;
            _send.Content = Answering
                ? new System.Windows.Shapes.Rectangle { Width = 11, Height = 11, RadiusX = 2, RadiusY = 2, Fill = Brushes.White }
                : new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M 6,14 L 6,1.5 M 1,6.5 L 6,1.5 L 11,6.5"),
                    Stroke = Brushes.White,
                    StrokeThickness = 2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round
                };
            _send.ToolTip = Answering ? "Stop the answer" : "Send (Enter)";
            AutomationName(_send, mode);
        }
        UpdateSendState();
        _placeholder.Text = !_ollamaUp ? "Ollama isn't running: start it at the bottom of the window."
            : _models.Count == 0 ? "No models yet. " + Ollama.PullHint
            : _chat is { Messages.Count: > 0 } ? "Reply…"
            : "How can I help you today?";

        _modelName.Text = _model.Length > 0 ? _model : "No model";
        var preset = _preset.Length > 0 && Store.Current.Presets.Any(p => p.Name == _preset) ? _preset : "";
        _presetButton.Content = IconLabel("\uE771", preset.Length > 0 ? preset : "Preset", preset.Length > 0 ? R("AccentHover") : R("Muted"));
        _presetButton.Background = preset.Length > 0 ? R("Card") : Brushes.Transparent;
        UpdateContext();
        _modelButton.IsEnabled = !Answering;

        var think = Store.Current.Think;
        _thinkButton.Visibility = _canThink ? Visibility.Visible : Visibility.Collapsed;
        _thinkButton.Background = think ? R("Card") : Brushes.Transparent;
        _thinkButton.Content = IconLabel("\uE82F", "Think", think ? R("AccentHover") : R("Muted"));
        AutomationName(_thinkButton, think ? "Think before answering: on" : "Think before answering: off");
    }

    /// <summary>What typing changes: whether Send works, and the placeholder (the rest of the composer stays as it is).</summary>
    private void UpdateSendState()
    {
        _send.IsEnabled = Answering || (_ollamaUp && _model.Length > 0 && (_input.Text.Trim().Length > 0 || _pending.Count > 0));
        _placeholder.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- drawing the messages ----------

    private void DrawMessages()
    {
        _messages.Children.Clear();
        if (_chat is null || _chat.Messages.Count == 0)
        {
            var empty = new StackPanel { Margin = new Thickness(0, 120, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            empty.Children.Add(new TextBlock { Text = "", FontFamily = Icons, FontSize = 40, Foreground = R("Accent"), HorizontalAlignment = HorizontalAlignment.Center });
            empty.Children.Add(new TextBlock { Text = "Ask anything", FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6), HorizontalAlignment = HorizontalAlignment.Center });
            empty.Children.Add(new TextBlock { Text = "Runs on your own PC through Ollama. Works without the internet.", FontSize = 13.5, Foreground = R("Muted"), HorizontalAlignment = HorizontalAlignment.Center });
            _messages.Children.Add(empty);
            return;
        }
        var last = _chat.Messages.FindLastIndex(m => m.Role == "assistant");
        // one element per message, in order (editing a message swaps its element by index)
        for (var i = 0; i < _chat.Messages.Count; i++)
            _messages.Children.Add(MessageElement(_chat.Messages[i], i, i == last));
        // the chat was drawn again while its answer comes in: keep showing it
        if (_live is { } live && live.ChatId == _chat.Id) _messages.Children.Add(live.Panel);
        _scroller.ScrollToEnd();
    }

    private UIElement MessageElement(Message m, int index, bool lastAnswer)
    {
        if (m.Role == "user")
        {
            var text = new TextBox { Text = m.Content, TextWrapping = TextWrapping.Wrap, Style = S("SelectableText") };
            AutomationName(text, "You said");
            var bubble = new Border
            {
                Background = R("Card"),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(14, 10, 14, 10),
                HorizontalAlignment = HorizontalAlignment.Right,
                Child = text
            };
            // Copy and Edit under the message, shown while the mouse is over it
            var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, -6, 0), Opacity = 0 };
            tools.Children.Add(CopyButton(m.Content, "Copy your message"));
            var edit = SmallButton("Edit", "Edit your message");
            edit.ToolTip = "Change this message and get a new answer (what came after it goes)";
            edit.Click += (_, _) => EditMessage(index);
            tools.Children.Add(edit);
            var block = new StackPanel { Margin = new Thickness(80, 6, 0, 8), Background = Brushes.Transparent };
            if (m.Attachments.Count > 0) block.Children.Add(SentFiles(m));
            if (m.Content.Length > 0) block.Children.Add(bubble);
            block.Children.Add(tools);
            block.MouseEnter += (_, _) => tools.Opacity = 1;
            block.MouseLeave += (_, _) => tools.Opacity = block.IsKeyboardFocusWithin ? 1 : 0;
            block.IsKeyboardFocusWithinChanged += (_, _) => tools.Opacity = block.IsKeyboardFocusWithin || block.IsMouseOver ? 1 : 0;
            return block;
        }

        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 22) };
        if (m.Thinking.Length > 0)
        {
            var (toggle, thinking) = ThinkingParts("Show thinking");
            thinking.Text = m.Thinking;
            panel.Children.Add(toggle);
            panel.Children.Add(thinking);
        }
        foreach (var use in m.Tools) panel.Children.Add(ToolLine(Tools.Describe(use)));
        if (m.Content.Length > 0) panel.Children.Add(Render.Answer(m.Content));
        if (m.Recalled.Count > 0)
        {
            var recalled = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 2) };
            recalled.Children.Add(Glyph("\uE8F1", 12));
            var names = Muted("Recalled from the Library: " + string.Join(", ", m.Recalled), 12, new Thickness(7, 0, 0, 0));
            names.MaxWidth = 640;
            recalled.Children.Add(names);
            AutomationName(recalled, "Recalled");
            panel.Children.Add(recalled);
        }
        panel.Children.Add(AnswerFooter(m, lastAnswer));
        return panel;
    }

    /// <summary>One tool the model used ("Calculator: 2+2 = 4"), small and quiet over the answer.</summary>
    private static UIElement ToolLine(string what)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(Glyph("\uE90F", 12));
        var text = Muted(what, 12.5, new Thickness(7, 0, 0, 0));
        text.MaxWidth = 700;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.TextWrapping = TextWrapping.NoWrap;
        text.ToolTip = what;
        row.Children.Add(text);
        AutomationName(row, "Tool: " + what);
        return row;
    }

    /// <summary>The model's thinking (hidden) and the button that shows or hides it.</summary>
    private static (Button Toggle, TextBlock Text) ThinkingParts(string label)
    {
        var text = Muted("", margin: new Thickness(14, 0, 0, 14));
        text.LineHeight = 20;
        text.Visibility = Visibility.Collapsed;
        var toggle = new Button
        {
            Content = label,
            Background = Brushes.Transparent,
            Foreground = R("Muted"),
            Padding = new Thickness(0, 2, 0, 8),
            FontSize = 12.5,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        toggle.Click += (_, _) =>
        {
            var show = text.Visibility != Visibility.Visible;
            text.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            toggle.Content = show ? "Hide thinking" : "Show thinking";
        };
        AutomationName(toggle, "Show or hide the thinking");
        return (toggle, text);
    }

    private UIElement AnswerFooter(Message m, bool lastAnswer)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        if (m.Content.Length > 0) row.Children.Add(CopyButton(m.Content, "Copy the answer"));
        if (lastAnswer && !Answering)
        {
            var retry = SmallButton("Try again", "Answer again");
            retry.Click += (_, _) => Retry();
            row.Children.Add(retry);
        }
        if (m.Note.Length > 0)
        {
            var note = Muted(m.Note, 12, new Thickness(8, 0, 0, 0));
            note.VerticalAlignment = VerticalAlignment.Center;
            note.MaxWidth = 560;
            if (m.Failed) note.Foreground = R("Danger");
            row.Children.Add(note);
        }
        return row;
    }

    // ---------- editing a message ----------

    /// <summary>
    /// Puts a box in place of message <paramref name="index"/> to change it. Sending it drops that message and everything after it, then
    /// asks again. An answer being written stops.
    /// </summary>
    private void EditMessage(int index)
    {
        if (_chat is not { } chat || index >= chat.Messages.Count || index >= _messages.Children.Count) return;
        StopAnswer();
        var message = chat.Messages[index];

        var box = new TextBox
        {
            Text = message.Content,
            Style = S("BareInput"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontSize = 14.5,
            Padding = new Thickness(0, 2, 0, 4)
        };
        AutomationName(box, "Edit your message");
        var (buttons, send, cancel) = Dialog.Buttons("Send", "Cancel");
        buttons.Margin = new Thickness(0, 8, 0, 0);
        // Enter and Esc are the box's own (below), not the window's default and cancel buttons
        send.IsDefault = false;
        cancel!.IsCancel = false;
        var panel = new StackPanel();
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        var editor = new Border
        {
            Background = R("Panel"),
            BorderBrush = R("Muted"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 10, 10, 10),
            Margin = new Thickness(80, 6, 0, 18),
            Child = panel
        };

        void Swap(UIElement element)
        {
            var at = _messages.Children.IndexOf(editor);
            if (at < 0) return;   // the chat was drawn again meanwhile
            _messages.Children.RemoveAt(at);
            _messages.Children.Insert(at, element);
        }
        void Cancel() => Swap(MessageElement(message, index, false));
        void Done()
        {
            var text = box.Text.Trim();
            if ((text.Length == 0 && message.Attachments.Count == 0) || Answering || !ReferenceEquals(_chat, chat) || index >= chat.Messages.Count) return;
            if (text == message.Content.Trim()) { Cancel(); return; }
            var model = _model;
            if (!CanAsk(model)) return;
            // the chat's name came from the first message or the model (not the user): it's named again from the new one
            var edited = new Message { Role = "user", Content = text, Attachments = message.Attachments };
            if (index == 0 && (chat.AutoNamed || chat.Title == FirstWords(message)))
            {
                _chatTitle.Text = chat.Title = FirstWords(edited);
                chat.AutoNamed = false;
            }
            chat.Messages.RemoveRange(index, chat.Messages.Count - index);
            chat.Messages.Add(edited);
            chat.Model = model;
            Chats.Save(chat);
            _ = AnswerAsync(chat, model);
        }
        send.Click += (_, _) => Done();
        cancel.Click += (_, _) => Cancel();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Cancel(); }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0) { e.Handled = true; Done(); }
        };

        _messages.Children.RemoveAt(index);
        _messages.Children.Insert(index, editor);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            box.Focus();
            box.CaretIndex = box.Text.Length;
        });
    }

    // ---------- sending and streaming ----------

    /// <summary>Whether a question can go to <paramref name="model"/> now (says so when the model is gone).</summary>
    private bool CanAsk(string model)
    {
        if (model.Length == 0 || !_ollamaUp || Answering) return false;
        if (_models.Contains(model, StringComparer.OrdinalIgnoreCase)) return true;
        Dialog.Tell(this, "That model is gone", $"Ollama doesn't have {model} any more. Pick another model below.");
        return false;
    }

    private void Send()
    {
        var question = _input.Text.Trim();
        var model = _model;
        if ((question.Length == 0 && _pending.Count == 0) || !CanAsk(model)) return;
        if (_pending.Any(a => a.IsImage) && !_canSee)
        {
            Dialog.Tell(this, $"{model} can't see pictures",
                "Pick a model that can with the model button (like gemma3:4b, on the Models page), or remove the picture.");
            return;
        }
        var message = new Message { Role = "user", Content = question, Attachments = [.. _pending] };
        var chat = _chat ?? new Chat { Title = FirstWords(message) };
        chat.Model = model;
        chat.Preset = _preset;
        chat.Messages.Add(message);
        _pending.Clear();
        FillPending();
        _input.Clear();
        if (message.Attachments.Count > 0) Library.AddFrom(chat, message, _canSee ? model : null);
        _chat = chat;
        _chatTitle.Text = chat.Title;
        Chats.Save(chat);
        UpdateHeader();
        _ = AnswerAsync(chat, model);
    }

    private void Retry()
    {
        if (_chat is null || Answering || !_ollamaUp) return;
        var last = _chat.Messages.FindLastIndex(m => m.Role == "assistant");
        if (last < 0) return;
        _chat.Messages.RemoveAt(last);
        Chats.Save(_chat);
        _ = AnswerAsync(_chat, _model);
    }

    private async Task AnswerAsync(Chat chat, string model)
    {
        // what the model sees: the questions and the answers that worked (no thinking, no failed answers)
        var history = chat.Messages.Where(m => !m.Failed && (m.Role == "user" || m.Content.Length > 0)).ToList();
        // the user's own instructions and the chat's preset go first, as the system message
        var system = Store.SystemText(chat.Preset);
        var answer = new Message { Role = "assistant" };
        _answering = new CancellationTokenSource();
        var cancel = _answering.Token;
        var live = _live = new LiveAnswer(chat.Id);
        DrawMessages();   // the new question, no "Try again" on the last answer, and the live answer
        _liveTimer.Start();
        UpdateComposer();
        var capabilities = await Ollama.CapabilitiesAsync(model);
        var think = Store.Current.Think && capabilities.Contains("thinking");
        var vision = capabilities.Contains("vision");

        // the Library: what's close in meaning to the question goes in too (pictures as pictures for models that can see)
        if (Store.Current.Recall && _hasEmbed && history.LastOrDefault(m => m.Role == "user") is { } question)
        {
            try
            {
                var asked = string.Join(" ", question.Attachments.Select(a => a.Name).Append(question.Content));
                var hits = await Library.RecallAsync(asked, chat.Id, cancel: cancel);
                if (hits.Count > 0)
                {
                    system = (system.Length > 0 ? system + "\n\n" : "") + Library.Brief(hits);
                    answer.Recalled = hits.Select(h => h.Item.Name).ToList();
                    var pictures = hits.Where(h => h.Item.IsPicture && vision).Select(h => new Attachment { Name = h.Item.Name, Kind = "image", File = h.Item.File }).ToList();
                    if (pictures.Count > 0)
                        history[history.LastIndexOf(question)] = new Message { Role = "user", Content = question.Content, Attachments = [.. question.Attachments, .. pictures] };
                }
            }
            catch (Exception e) { Log.Write(e, "Recall"); }
        }
        // tools (calculator, date and time, the Library, the Memory, the PC) for models that can use them; their results go back to
        // the model, which then goes on, up to Tools.MaxRounds times
        var settings = Store.Current;
        var canUseTools = settings.Tools && capabilities.Contains("tools");
        var pc = canUseTools && settings.PcAccess;
        var remember = canUseTools && settings.Memory;
        var extra = new List<string>();
        if (settings.Memory && Memory.Brief() is { Length: > 0 } known) extra.Add(known);
        if (remember) extra.Add(Memory.ToolHint);
        if (pc) extra.Add(PcTools.Brief());
        foreach (var part in extra) system = (system.Length > 0 ? system + "\n\n" : "") + part;
        if (system.Length > 0) history.Insert(0, new Message { Role = "system", Content = system });

        var started = DateTime.Now;
        var tools = canUseTools ? Services.Tools.Definitions(_hasEmbed, pc, remember) : null;
        var rounds = new List<System.Text.Json.Nodes.JsonNode>();
        try
        {
            for (var round = 0; ; round++)
            {
                var calls = new List<(string Name, System.Text.Json.Nodes.JsonObject? Arguments)>();
                var said = live.Content.Length;
                await foreach (var chunk in Ollama.ChatAsync(model, history, think, cancel, vision, round < Services.Tools.MaxRounds ? tools : null, rounds))
                {
                    if (chunk.Error is not null)
                    {
                        answer.Failed = live.Content.Length == 0;
                        answer.Note = chunk.Error;
                        break;
                    }
                    live.Add(chunk.Thinking, chunk.Content);
                    calls.AddRange(chunk.ToolCalls);
                    if (chunk.Done)
                    {
                        answer.Note = chunk.Tokens is { } t && chunk.Seconds is > 0 and var s
                            ? $"{model}  ·  {t} tokens  ·  {t / s:0.0} tokens/s  ·  {(DateTime.Now - started).TotalSeconds:0} s"
                            : model;
                        if (chunk.PromptTokens is { } prompt && chunk.Tokens is { } written)
                            answer.ContextTokens = prompt + KeptTokens(written, live.Content.Length, live.Thinking.Length);
                    }
                }
                if (calls.Count == 0 || answer.Failed || cancel.IsCancellationRequested) break;
                rounds.Add(Ollama.ToolCallMessage(live.Content.ToString()[said..], calls));
                foreach (var (name, arguments) in calls)
                {
                    var use = await Services.Tools.RunAsync(name, arguments, chat.Id, cancel, (title, details) => live.AskAsync(title, details, cancel));
                    answer.Tools.Add(use);
                    live.Used(Services.Tools.Describe(use));
                    rounds.Add(Ollama.ToolResultMessage(name, use.Result));
                }
            }
            if (cancel.IsCancellationRequested) answer.Note = "Stopped";
        }
        catch (Exception e)
        {
            Log.Write(e, "Answer");
            answer.Failed = live.Content.Length == 0;
            answer.Note = "Something went wrong: " + e.Message;
        }
        finally
        {
            _liveTimer.Stop();
            _answering.Dispose();
            _answering = null;
            _live = null;
        }

        answer.Content = live.Content.ToString().Trim();
        answer.Thinking = live.Thinking.ToString().Trim();
        if (answer.Content.Length == 0 && !answer.Failed && answer.Note != "Stopped") { answer.Failed = true; answer.Note = "The model gave no answer."; }
        chat.Messages.Add(answer);
        Chats.Save(chat);
        _ = UpdateMemoryAsync();
        if (chat.Messages.Count == 2 && !answer.Failed && answer.Content.Length > 0 && Store.Current.AutoTitle)
            _ = NameChatAsync(chat, model);
        if (_chat?.Id != chat.Id) return;
        // the finished answer takes the live one's place; the rest of the page stays as it is
        var at = _messages.Children.IndexOf(live.Panel);
        if (at >= 0 && ReferenceEquals(_chat, chat))
        {
            _messages.Children.RemoveAt(at);   // (setting Children[at] over a child throws)
            _messages.Children.Insert(at, MessageElement(answer, at, lastAnswer: true));
        }
        else
        {
            _chat = chat;
            DrawMessages();
        }
        UpdateComposer();
    }

    /// <summary>
    /// Of the <paramref name="written"/> tokens of an answer, about how many stay in the chat: the thinking isn't sent back, so only the
    /// answer's share (by characters) counts.
    /// </summary>
    internal static int KeptTokens(int written, int answerChars, int thinkingChars) =>
        thinkingChars == 0 || answerChars + thinkingChars == 0 ? written : (int)Math.Round(written * answerChars / (double)(answerChars + thinkingChars));

    /// <summary>
    /// After the first answer the model names the chat in a few words, unless it was renamed (or deleted) meanwhile. Runs on the side.
    /// </summary>
    private async Task NameChatAsync(Chat chat, string model)
    {
        var auto = FirstWords(chat.Messages[0]);
        if (chat.Title != auto) return;
        var title = await Ollama.TitleAsync(model, Attachments.Compose(chat.Messages[0]), chat.Messages[1].Content);
        if (title is null || title == auto || Chats.TitleOf(chat.Id) != auto) return;
        chat.Title = title;
        chat.AutoNamed = true;
        if (_chat is { } open && open.Id == chat.Id)
        {
            open.Title = title;
            open.AutoNamed = true;
            _chatTitle.Text = title;
        }
        Chats.Rename(chat.Id, title, byModel: true);
    }

    /// <summary>Ends the answer being written (it keeps what came so far).</summary>
    public void StopAnswer() => _answering?.Cancel();

    /// <summary>Redraws the answer being written (at most ~11 times a second).</summary>
    private void DrawLive()
    {
        if (_live is not { Changed: true } live) return;
        var atEnd = _scroller.VerticalOffset >= _scroller.ScrollableHeight - 40;
        live.Draw();
        if (atEnd) _scroller.ScrollToEnd();
    }

    /// <summary>
    /// The answer being written: what came so far, and its place on the page. The thinking shows while the model thinks and folds away
    /// when the answer starts; the answer's Markdown is drawn by <see cref="Render.Live"/> (only the part that changed).
    /// </summary>
    private sealed class LiveAnswer
    {
        public readonly string ChatId;
        public readonly StringBuilder Content = new(), Thinking = new();
        public readonly StackPanel Panel = new() { Margin = new Thickness(0, 0, 0, 22) };
        public bool Changed { get; private set; }

        private readonly Button _toggle;
        private readonly TextBlock _thinking;
        private readonly Render.Live _body = new();
        private readonly StackPanel _tools = new();
        private readonly TextBlock _note = Muted("Loading the model…", 12.5);
        private bool _folded;

        public LiveAnswer(string chatId)
        {
            ChatId = chatId;
            (_toggle, _thinking) = ThinkingParts("Thinking…");
            _toggle.Visibility = Visibility.Collapsed;
            Panel.Children.Add(_toggle);
            Panel.Children.Add(_thinking);
            Panel.Children.Add(_tools);
            Panel.Children.Add(_body.Panel);
            Panel.Children.Add(_note);
        }

        /// <summary>Shows a tool the model just used.</summary>
        public void Used(string what) => _tools.Children.Add(ToolLine(what));

        /// <summary>
        /// Asks the user, in a card inside the answer, whether the model may make a change (write a file, run a command, …). Stopping the
        /// answer says no. The card is replaced by the tool's line once answered.
        /// </summary>
        public Task<bool> AskAsync(string title, string details, CancellationToken cancel)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold });
            var text = new TextBox
            {
                Text = details,
                Style = S("SelectableText"),
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 260,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new Thickness(0, 8, 0, 0)
            };
            AutomationName(text, "What the model wants to do");
            panel.Children.Add(text);
            var (row, allow, deny) = Dialog.Buttons("Allow", "Deny");
            row.Margin = new Thickness(0, 12, 0, 0);
            allow.IsDefault = false;
            deny!.IsCancel = false;
            AutomationName(allow, "Allow");
            AutomationName(deny, "Deny");
            panel.Children.Add(row);
            var card = CardBorder(panel, new Thickness(16, 14, 16, 14));
            card.Margin = new Thickness(0, 0, 0, 12);
            card.BorderBrush = R("Warn");
            _tools.Children.Add(card);
            card.Loaded += (_, _) => card.BringIntoView();
            _note.Text = "Waiting for you to allow or deny…";
            var registration = cancel.Register(() => done.TrySetResult(false));
            allow.Click += (_, _) => done.TrySetResult(true);
            deny.Click += (_, _) => done.TrySetResult(false);
            return done.Task.ContinueWith(t =>
            {
                registration.Dispose();
                _tools.Children.Remove(card);
                _note.Text = "";
                return t.Result;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        public void Add(string thinking, string content)
        {
            if (thinking.Length == 0 && content.Length == 0) return;
            Thinking.Append(thinking);
            Content.Append(content);
            Changed = true;
        }

        public void Draw()
        {
            Changed = false;
            if (Thinking.Length > 0 && !_folded)
            {
                _toggle.Visibility = Visibility.Visible;
                _thinking.Text = Thinking.ToString().Trim();
                _thinking.Visibility = Content.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (Content.Length > 0)
                {
                    // the answer started: fold the thinking away
                    _folded = true;
                    _toggle.Content = "Show thinking";
                }
            }
            if (Content.Length > 0) _body.Update(Content.ToString());
            _note.Text = Content.Length > 0 ? "Writing…" : Thinking.Length > 0 ? "" : "Loading the model…";
        }
    }
}
