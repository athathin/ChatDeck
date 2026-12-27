using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using ChatDeck.Services;
using Forms = System.Windows.Forms;

namespace ChatDeck;

/// <summary>
/// Quick ask: a small box over everything, opened with the hotkey from any app. One question, one answer (no thinking, for speed),
/// not saved unless "Continue in ChatDeck" makes a chat of it. Esc or clicking elsewhere hides it; the answer goes on meanwhile.
/// </summary>
internal sealed class QuickWindow : Window
{
    private const double CardWidth = 680;

    private readonly TextBox _input = new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MaxHeight = 140,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontSize = 17,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _placeholder = new() { Text = "Ask anything…", FontSize = 17, Foreground = MainWindow.R("Muted"), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
    private readonly StackPanel _answerPart = new() { Visibility = Visibility.Collapsed };
    private readonly ScrollViewer _scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 440 };
    private readonly ContentControl _answerHost = new();
    private readonly TextBlock _note = MainWindow.Muted("", 12);
    private readonly Button _copy = MainWindow.SmallButton("Copy", "Copy the quick answer");
    private readonly Button _continue = MainWindow.SmallButton("Continue in ChatDeck", "Continue in ChatDeck");
    private readonly DispatcherTimer _drawTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };

    private readonly Action<Chat> _openChat;
    private CancellationTokenSource? _answering;
    private Render.Live? _live;
    private readonly StringBuilder _answer = new();
    private bool _changed;
    private string _question = "", _model = "";
    private bool _done;

    public QuickWindow(Action<Chat> openChat)
    {
        _openChat = openChat;
        Title = "ChatDeck quick ask";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.Height;
        Width = CardWidth + 40;
        Foreground = MainWindow.R("Text");
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;

        // the question row: ChatDeck's icon, the box
        _input.Style = MainWindow.S("BareInput");
        MainWindow.AutomationName(_input, "Quick question");
        _input.TextChanged += (_, _) => _placeholder.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _input.PreviewKeyDown += InputKey;
        var box = new Grid();
        box.Children.Add(_input);
        box.Children.Add(_placeholder);
        var top = new DockPanel();
        var icon = new TextBlock { Text = "", FontFamily = MainWindow.Icons, FontSize = 18, Foreground = MainWindow.R("AccentHover"), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(icon, Dock.Left);
        top.Children.Add(icon);
        top.Children.Add(box);

        // the answer: under a line, with Copy / Continue / the model's note
        _scroller.Content = _answerHost;
        _scroller.PreviewMouseWheel += (_, e) =>
        {
            _scroller.ScrollToVerticalOffset(_scroller.VerticalOffset - e.Delta * SystemParameters.WheelScrollLines * 16.0 / 120);
            e.Handled = true;
        };
        _copy.Click += (_, _) => { MainWindow.CopyText(_answer.ToString().Trim()); _copy.Content = "Copied"; };
        _continue.ToolTip = "Save this as a chat and open it in ChatDeck (Ctrl+Enter)";
        _continue.Click += (_, _) => Continue();
        var tools = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_copy);
        buttons.Children.Add(_continue);
        DockPanel.SetDock(buttons, Dock.Left);
        tools.Children.Add(buttons);
        _note.VerticalAlignment = VerticalAlignment.Center;
        _note.TextAlignment = TextAlignment.Right;
        _note.TextTrimming = TextTrimming.CharacterEllipsis;
        _note.TextWrapping = TextWrapping.NoWrap;
        tools.Children.Add(_note);
        _answerPart.Children.Add(new Border { Height = 1, Background = MainWindow.R("Line"), Margin = new Thickness(-22, 14, -22, 14) });
        _answerPart.Children.Add(_scroller);
        _answerPart.Children.Add(tools);

        var panel = new StackPanel();
        panel.Children.Add(top);
        panel.Children.Add(_answerPart);
        Content = new Border
        {
            Background = MainWindow.R("Panel"),
            BorderBrush = MainWindow.R("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(22, 16, 22, 16),
            Margin = new Thickness(20),
            Width = CardWidth,
            Child = panel,
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.5, Color = Colors.Black }
        };

        _drawTimer.Tick += (_, _) => Draw();
        // clicking elsewhere hides it (like the Start menu's search)
        Deactivated += (_, _) => Hide();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Hide(); }
        };
    }

    /// <summary>The hotkey: shows the box (in the top part of the screen the mouse is on), or hides it when it's in front.</summary>
    public void Toggle()
    {
        if (IsVisible && IsActive)
        {
            Hide();
            return;
        }
        Open();
    }

    /// <summary>Shows the box with a question another program was given, and answers it.</summary>
    public void Answer(string question)
    {
        if (question.Trim().Length == 0) return;
        _input.Text = question.Trim();
        Open();
        _ = AskAsync();
    }

    private void Open()
    {
        // placed once shown (the screen's scale is known then), seen only after
        Opacity = 0;
        Show();
        Place();
        Opacity = 1;
        Activate();
        _input.Focus();
        _input.SelectAll();
    }

    private void Place()
    {
        var screen = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
        var toWpf = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var topLeft = toWpf.Transform(new Point(screen.Left, screen.Top));
        var size = toWpf.Transform(new Point(screen.Width, screen.Height));
        Left = topLeft.X + (size.X - Width) / 2;
        Top = topLeft.Y + size.Y * 0.18;
    }

    private void InputKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;   // a new line
        e.Handled = true;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) Continue();
        else _ = AskAsync();
    }

    private async Task AskAsync()
    {
        var question = _input.Text.Trim();
        if (question.Length == 0) return;
        _answering?.Cancel();
        var cancel = (_answering = new CancellationTokenSource()).Token;

        _question = question;
        _answer.Clear();
        _done = false;
        _live = new Render.Live();
        _answerHost.Content = _live.Panel;
        _answerPart.Visibility = Visibility.Visible;
        _continue.IsEnabled = false;
        _copy.IsEnabled = false;
        _copy.Content = "Copy";
        _note.Foreground = MainWindow.R("Muted");
        _note.Text = "Starting…";

        if (!await Ollama.EnsureRunningAsync())
        {
            Fail("Ollama isn't running, and ChatDeck couldn't start it.");
            return;
        }
        var models = await Ollama.ChatModelsAsync();
        var want = Store.Current.ChatModel;
        _model = models.FirstOrDefault(m => m.Equals(want, StringComparison.OrdinalIgnoreCase)) ?? models.FirstOrDefault() ?? "";
        if (_model.Length == 0)
        {
            Fail("There are no models yet. " + Ollama.PullHint);
            return;
        }
        if (cancel.IsCancellationRequested) return;
        _note.Text = _model + "  ·  loading…";
        _drawTimer.Start();
        try
        {
            await foreach (var chunk in Ollama.ChatAsync(_model, Ask(question), think: false, cancel))
            {
                if (chunk.Error is not null)
                {
                    if (_answer.Length == 0) { Fail(chunk.Error); return; }
                    break;
                }
                if (chunk.Content.Length > 0)
                {
                    _answer.Append(chunk.Content);
                    _changed = true;
                }
            }
        }
        catch (Exception e)
        {
            Log.Write(e, "Quick ask");
            Fail("Something went wrong: " + e.Message);
            return;
        }
        if (cancel.IsCancellationRequested) return;   // a newer question took over
        _drawTimer.Stop();
        _changed = true;
        Draw();
        _done = true;
        _note.Text = _model;
        _copy.IsEnabled = _continue.IsEnabled = _answer.Length > 0;
    }

    /// <summary>The question, after the user's own instructions when there are some.</summary>
    private static List<Message> Ask(string question)
    {
        var list = new List<Message>();
        var system = Store.SystemText("");
        if (Store.Current.Memory && Memory.Brief() is { Length: > 0 } known) system = (system.Length > 0 ? system + "\n\n" : "") + known;
        if (system.Length > 0) list.Add(new Message { Role = "system", Content = system });
        list.Add(new Message { Role = "user", Content = question });
        return list;
    }

    private void Fail(string why)
    {
        _drawTimer.Stop();
        _note.Text = why;
        _note.Foreground = MainWindow.R("Danger");
    }

    private void Draw()
    {
        if (!_changed || _live is null) return;
        _changed = false;
        var atEnd = _scroller.VerticalOffset >= _scroller.ScrollableHeight - 40;
        _live.Update(_answer.ToString());
        if (atEnd) _scroller.ScrollToEnd();
        if (!_done) _note.Text = _model + "  ·  writing…";
    }

    /// <summary>Makes a chat of the question and its answer and opens it in ChatDeck's window.</summary>
    private void Continue()
    {
        if (!_done || _answer.Length == 0) return;
        var chat = new Chat
        {
            Title = Chats.TitleFrom(_question),
            Model = _model,
            Messages =
            [
                new Message { Role = "user", Content = _question },
                new Message { Role = "assistant", Content = _answer.ToString().Trim(), Note = _model + "  ·  quick ask" }
            ]
        };
        Chats.Save(chat);
        Hide();
        _input.Clear();
        _answerPart.Visibility = Visibility.Collapsed;
        _done = false;
        _openChat(chat);
    }

    /// <summary>Stops an answer being written (ChatDeck exits).</summary>
    public void Stop() => _answering?.Cancel();
}
