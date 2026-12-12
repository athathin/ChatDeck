using System.IO;
using System.Windows;
using System.Windows.Controls;
using ChatDeck.Services;

namespace ChatDeck;

/// <summary>
/// Code mode's card: pick a folder, a model and its window, then Open starts Claude Code there on that model (see <see cref="CodeMode"/>).
/// The first time for a model and window, Ollama makes a copy of the model with that window (seconds, no download).
/// </summary>
internal sealed class CodeWindow : Window
{
    // no 16K: Claude Code's own instructions are about 20K tokens
    private static readonly (string Label, int Tokens)[] Windows = [("32K (recommended)", 32768), ("64K (longer tasks, slower)", 65536)];

    private readonly TextBox _folder = new() { Width = 300 };
    private readonly ComboBox _model = new() { Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ComboBox _window = new() { Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _status = MainWindow.Muted("", 12.5, new Thickness(0, 14, 0, 0));
    private readonly Button _open;

    public CodeWindow(Window owner, IReadOnlyList<string> models)
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        var s = Store.Current;
        var panel = new StackPanel { Width = 440 };
        panel.Children.Add(MainWindow.Heading("Code mode"));
        panel.Children.Add(MainWindow.Muted(
            "Opens Claude Code in a terminal, in the folder you pick, running on a model on this PC instead of Anthropic's servers. Only that terminal is set up this way: your normal Claude Code stays as it is.",
            margin: new Thickness(0, 8, 0, 16)));

        // folder
        panel.Children.Add(Label("Folder"));
        _folder.Text = s.CodeFolder.Length > 0 && Directory.Exists(s.CodeFolder) ? s.CodeFolder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        MainWindow.AutomationName(_folder, "Folder");
        var browse = new Button { Content = "Browse…", Margin = new Thickness(8, 0, 0, 0) };
        MainWindow.AutomationName(browse, "Browse for a folder");
        browse.Click += (_, _) =>
        {
            var pick = new Microsoft.Win32.OpenFolderDialog { Title = "The folder Claude Code works in" };
            if (Directory.Exists(_folder.Text)) pick.InitialDirectory = _folder.Text;
            if (pick.ShowDialog(this) == true) _folder.Text = pick.FolderName;
        };
        var folderRow = new StackPanel { Orientation = Orientation.Horizontal };
        folderRow.Children.Add(_folder);
        folderRow.Children.Add(browse);
        panel.Children.Add(folderRow);

        // model (Claude Code needs one that can use tools: CheckToolsAsync says so)
        panel.Children.Add(Label("Model"));
        MainWindow.AutomationName(_model, "Code model");
        _model.ItemsSource = models;
        _model.SelectedItem = models.FirstOrDefault(m => m.Equals(s.CodeModel, StringComparison.OrdinalIgnoreCase)) ?? models.FirstOrDefault();
        _model.SelectionChanged += async (_, _) => await CheckToolsAsync();
        panel.Children.Add(_model);

        panel.Children.Add(Label("Context window"));
        MainWindow.AutomationName(_window, "Context window");
        _window.ItemsSource = Windows.Select(w => w.Label).ToList();
        _window.SelectedIndex = Math.Max(0, Array.FindIndex(Windows, w => w.Tokens == s.CodeContext));
        panel.Children.Add(_window);

        panel.Children.Add(_status);

        var (buttons, open, _) = Dialog.Buttons("Open", "Cancel");
        _open = open;
        MainWindow.AutomationName(_open, "Open Claude Code");
        _open.Click += async (_, _) => await OpenAsync();
        panel.Children.Add(buttons);

        Dialog.Card(this, owner, "Code mode", panel);
        Loaded += async (_, _) =>
        {
            if (CodeMode.FindClaude() is null)
            {
                Say(CodeMode.NotInstalled, bad: true);
                _open.IsEnabled = false;
            }
            else if (models.Count == 0)
            {
                Say("Ollama has no models yet. " + Ollama.PullHint, bad: true);
                _open.IsEnabled = false;
            }
            else await CheckToolsAsync();
        };
    }

    private static TextBlock Label(string text) => MainWindow.Muted(text, 12.5, new Thickness(0, 10, 0, 5));

    private void Say(string text, bool bad = false)
    {
        _status.Text = text;
        _status.Foreground = bad ? MainWindow.R("Danger") : MainWindow.R("Muted");
    }

    /// <summary>Claude Code only works with models that can call tools (read files, run commands): say so for the others.</summary>
    private async Task CheckToolsAsync()
    {
        if (_model.SelectedItem is not string model) return;
        var tools = (await Ollama.CapabilitiesAsync(model)).Contains("tools");
        if (_model.SelectedItem as string != model) return;
        Say(tools
            ? "The first answer takes a few minutes on this PC: the model reads Claude Code's instructions (about 20K tokens) first."
            : $"{model} can't use tools, so Claude Code can't read or change files with it. Pick a model that can, like qwen3:8b.", bad: !tools);
    }

    private async Task OpenAsync()
    {
        var folder = _folder.Text.Trim();
        if (_model.SelectedItem is not string model) return;
        if (!Directory.Exists(folder))
        {
            Say("That folder doesn't exist.", bad: true);
            return;
        }
        var context = Windows[Math.Max(0, _window.SelectedIndex)].Tokens;
        Store.Update(x => { x.CodeFolder = folder; x.CodeModel = model; x.CodeContext = context; });

        _open.IsEnabled = false;
        Say($"Getting {model} ready with a {context / 1024}K window…");
        try
        {
            var codeModel = await Ollama.EnsureCodeModelAsync(model, context);
            CodeMode.Open(folder, codeModel, context);
            Close();
        }
        catch (Exception e)
        {
            Log.Write(e, "Code mode");
            Say("Couldn't open Code mode: " + e.Message, bad: true);
            _open.IsEnabled = true;
        }
    }
}
