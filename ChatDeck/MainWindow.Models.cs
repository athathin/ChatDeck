using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ChatDeck.Services;

namespace ChatDeck;

/// <summary>
/// The Models page: the models Ollama has (chat with one, remove one), downloading one by name from Ollama's library, and adding
/// .gguf model files found on the PC. Built once and kept, so a download goes on while you chat and shows where it is when you're back.
/// </summary>
internal sealed partial class MainWindow
{
    /// <summary>Models that run well on a 6 GB graphics card; the sizes are the downloads.</summary>
    private static readonly (string Name, string About)[] Suggested =
    [
        ("qwen3:4b", "2.5 GB · fast here, thinks"),
        ("qwen3:8b", "5.2 GB · stronger, thinks"),
        ("gemma3:4b", "3.3 GB · Google, reads images too"),
        ("llama3.2:3b", "2.0 GB · small and quick"),
        ("qwen2.5-coder:7b", "4.7 GB · for code"),
        ("deepseek-r1:8b", "5.2 GB · reasons step by step")
    ];

    private ScrollViewer? _modelsPage;
    private readonly StackPanel _installed = new();
    private readonly TextBlock _diskLine = Muted("", 12.5, new Thickness(0, 10, 0, 0));
    private readonly TextBox _pullName = new() { Width = 260 };
    private readonly Button _pullButton = new() { Content = "Download", Margin = new Thickness(8, 0, 0, 0) };
    private readonly JobView _pullJob = new();
    private readonly StackPanel _files = new();
    private readonly Button _scanButton = new() { Content = "Look for model files" };
    private readonly JobView _importJob = new();
    private List<InstalledModel> _installedModels = [];

    public void ShowModels()
    {
        _modelsPage ??= BuildModelsPage();
        ShowPage("Models", _modelsPage);
        FillInstalled();
    }

    private ScrollViewer BuildModelsPage()
    {
        var page = new StackPanel { Margin = new Thickness(36, 28, 36, 36), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        page.Children.Add(new TextBlock { Text = "Models", FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 18) });

        // what's there
        var installed = new StackPanel();
        installed.Children.Add(_installed);
        installed.Children.Add(_diskLine);
        page.Children.Add(Card("On this PC", "The models Ollama has. They all run here, without the internet.", installed));

        // download
        var pull = new StackPanel();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        AutomationName(_pullName, "Model to download");
        _pullName.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) _ = PullAsync(); };
        _pullName.TextChanged += (_, _) => _pullButton.IsEnabled = !_pullJob.Running && _pullName.Text.Trim().Length > 0;
        _pullButton.Style = S("AccentButton");
        _pullButton.IsEnabled = false;
        AutomationName(_pullButton, "Download");
        _pullButton.Click += async (_, _) => await PullAsync();
        row.Children.Add(_pullName);
        row.Children.Add(_pullButton);
        pull.Children.Add(row);
        pull.Children.Add(_pullJob.Panel);
        pull.Children.Add(Muted("Good ones for this PC (a click puts the name in the box):", 12.5, new Thickness(0, 14, 0, 6)));
        var chips = new WrapPanel();
        foreach (var (name, about) in Suggested)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = name, FontSize = 13 });
            text.Children.Add(new TextBlock { Text = about, FontSize = 11.5, Foreground = R("Muted") });
            var chip = new Button { Content = text, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 8) };
            AutomationName(chip, "Suggested: " + name);
            chip.Click += (_, _) => { _pullName.Text = name; _pullName.Focus(); _pullName.CaretIndex = name.Length; };
            chips.Children.Add(chip);
        }
        pull.Children.Add(chips);
        var library = SmallButton("All models: ollama.com/library", "Open Ollama's model library");
        library.HorizontalAlignment = HorizontalAlignment.Left;
        library.Margin = new Thickness(-10, 2, 0, 0);
        library.Click += (_, _) => Open("https://ollama.com/library");
        pull.Children.Add(library);
        page.Children.Add(Card("Download a model",
            "Type a name from Ollama's library, like qwen3:4b. Downloading needs the internet; after that the model works offline. Models over about 5 GB run partly on the processor here, so they're slower.",
            pull));

        // files
        var files = new StackPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        AutomationName(_scanButton, "Look for model files");
        _scanButton.Click += async (_, _) => await ScanAsync();
        var choose = new Button { Content = "Choose a file…", Margin = new Thickness(8, 0, 0, 0) };
        AutomationName(choose, "Choose a model file");
        choose.Click += async (_, _) => await ChooseFileAsync();
        buttons.Children.Add(_scanButton);
        buttons.Children.Add(choose);
        files.Children.Add(buttons);
        files.Children.Add(_importJob.Panel);
        files.Children.Add(_files);
        page.Children.Add(Card("Model files on this PC",
            "Adds .gguf files (from Hugging Face, LM Studio, GPT4All, Jan…) to Ollama. It looks in Downloads, Desktop, Documents and those apps' model folders. Ollama keeps its own copy, so the file takes its size again: you can delete the original afterwards.",
            files));

        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page };
    }

    // ---------- the installed models ----------

    private async void FillInstalled()
    {
        try
        {
            _installedModels = await Ollama.InstalledAsync();
        }
        catch (Exception e)
        {
            Log.Write(e, "Installed models");
            _installed.Children.Clear();
            _installed.Children.Add(Muted("Ollama isn't answering, so the models can't be listed. Start it at the bottom of the window."));
            _diskLine.Text = "";
            return;
        }
        _installed.Children.Clear();
        if (_installedModels.Count == 0)
            _installed.Children.Add(Muted("None yet: download one below, or add a model file."));
        foreach (var m in _installedModels)
            _installed.Children.Add(InstalledRow(m));

        var total = _installedModels.Sum(m => m.Size);
        _diskLine.Text = $"{_installedModels.Count} {(_installedModels.Count == 1 ? "model" : "models")}, {Ollama.Size(total)} in all.";
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(ModelsFolder())!);
            _diskLine.Text += $"  {Ollama.Size(drive.AvailableFreeSpace)} free on {drive.Name.TrimEnd('\\')}.";
        }
        catch (Exception) { }
        FillFiles(null);   // "Added" marks follow the list
    }

    /// <summary>Where Ollama keeps its models (OLLAMA_MODELS moves it).</summary>
    private static string ModelsFolder() =>
        Environment.GetEnvironmentVariable("OLLAMA_MODELS") is { Length: > 0 } moved ? moved
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama", "models");

    private UIElement InstalledRow(InstalledModel m)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var remove = SmallButton("Remove", "Remove " + m.Name);
        remove.Click += async (_, _) => await RemoveAsync(m);
        var chat = SmallButton("Chat with it", "Chat with " + m.Name);
        chat.Click += (_, _) => { NewChat(); PickModel(m.Name); };
        DockPanel.SetDock(remove, Dock.Right);
        DockPanel.SetDock(chat, Dock.Right);
        row.Children.Add(remove);
        row.Children.Add(chat);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = new StackPanel { Orientation = Orientation.Horizontal };
        name.Children.Add(new TextBlock { Text = m.Name, FontSize = 14, FontWeight = FontWeights.SemiBold });
        if (m.Name.Equals(Store.Current.ChatModel, StringComparison.OrdinalIgnoreCase))
            name.Children.Add(new Border
            {
                Background = R("Card"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 1, 7, 2),
                Margin = new Thickness(8, 0, 0, 0),
                Child = new TextBlock { Text = "new chats", FontSize = 11, Foreground = R("Muted") }
            });
        text.Children.Add(name);
        var details = new[] { m.Parameters, m.Quantization, m.Family, Ollama.Size(m.Size) }.Where(x => x.Length > 0);
        text.Children.Add(Muted(string.Join("  ·  ", details), 12, new Thickness(0, 2, 0, 0)));
        row.Children.Add(text);
        return row;
    }

    private async Task RemoveAsync(InstalledModel m)
    {
        if (!Dialog.Confirm(this, $"Remove {m.Name}?", $"It frees {Ollama.Size(m.Size)} unless another model shares its files. Chats that used it stay; to use them again, pick another model or download it again.", "Remove"))
            return;
        try
        {
            await Ollama.DeleteAsync(m.Name);
            // Code mode's bigger-window copies of it go too (they'd keep its files on disk)
            var copy = Ollama.CodeModelName(m.Name, 1024)[..^2];   // "chatdeck-code-<model>-"
            foreach (var name in (await Ollama.ModelsAsync()).Where(n => n.StartsWith(copy, StringComparison.OrdinalIgnoreCase)))
                await Ollama.DeleteAsync(name);
        }
        catch (Exception e)
        {
            Log.Write(e, "Remove model");
            Dialog.Tell(this, "Couldn't remove it", e.Message);
        }
        await RefreshModelsAsync();
        FillInstalled();
    }

    // ---------- downloading ----------

    private async Task PullAsync()
    {
        var name = _pullName.Text.Trim();
        if (name.Length == 0 || _pullJob.Running) return;
        if (name.StartsWith("ollama pull ", StringComparison.OrdinalIgnoreCase)) name = name[12..].Trim();   // pasted from a web page
        _pullButton.IsEnabled = false;
        var ok = await _pullJob.RunAsync($"Downloading {name}", (progress, cancel) => Ollama.PullAsync(name, progress, cancel));
        _pullButton.IsEnabled = _pullName.Text.Trim().Length > 0;
        if (!ok) return;
        _pullName.Text = "";
        _pullJob.Say($"{name} is ready: pick it under the message box, or press Chat with it above.");
        await RefreshModelsAsync();
        FillInstalled();
    }

    // ---------- model files ----------

    private List<ModelFile>? _found;

    private async Task ScanAsync()
    {
        _scanButton.IsEnabled = false;
        _scanButton.Content = "Looking…";
        try
        {
            _found = await Task.Run(() => ModelFiles.Find(ModelFiles.Places()));
        }
        catch (Exception e)
        {
            Log.Write(e, "Find model files");
            _found = [];
        }
        _scanButton.Content = "Look again";
        _scanButton.IsEnabled = true;
        FillFiles(_found);
    }

    /// <summary>Lists the files found (null: the last list again, e.g. to update the "Added" marks).</summary>
    private void FillFiles(List<ModelFile>? found)
    {
        found ??= _found;
        if (found is null) return;
        _files.Children.Clear();
        if (found.Count == 0)
        {
            _files.Children.Add(Muted("No model files there. Choose one yourself if it's somewhere else.", 12.5, new Thickness(0, 12, 0, 0)));
            return;
        }
        _files.Children.Add(Muted($"Found {found.Count}:", 12.5, new Thickness(0, 14, 0, 6)));
        foreach (var f in found)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var added = _installedModels.Any(m => m.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase));
            var add = SmallButton(added ? "Added" : "Add", "Add " + Path.GetFileName(f.Path));
            add.IsEnabled = !added;
            add.Click += async (_, _) => await ImportAsync(f.Path);
            DockPanel.SetDock(add, Dock.Right);
            row.Children.Add(add);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = Path.GetFileName(f.Path), FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock
            {
                Text = $"{Ollama.Size(f.Size)}  ·  {Path.GetDirectoryName(f.Path)}",
                FontSize = 12,
                Foreground = R("Muted"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = f.Path
            });
            row.Children.Add(text);
            _files.Children.Add(row);
        }
    }

    private async Task ChooseFileAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose a model file", Filter = "Model files (*.gguf)|*.gguf" };
        if (dialog.ShowDialog(this) == true) await ImportAsync(dialog.FileName);
    }

    private async Task ImportAsync(string file)
    {
        if (_importJob.Running) return;
        // a name of its own: a model with the same name would be replaced
        var name = ModelFiles.NameFor(Path.GetFileName(file));
        var taken = (await Ollama.ModelsAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (stem, tag) = (name[..name.LastIndexOf(':')], name[(name.LastIndexOf(':') + 1)..]);
        for (var i = 2; taken.Contains(name); i++) name = $"{stem}-{i}:{tag}";

        var ok = await _importJob.RunAsync($"Adding {Path.GetFileName(file)} as {name}", (progress, cancel) => Ollama.ImportAsync(file, name, progress, cancel));
        if (!ok) return;
        _importJob.Say($"Added as {name}. It's in the model list under the message box.");
        await RefreshModelsAsync();
        FillInstalled();
    }

    private static void Open(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) { Log.Write(e, "Open " + url); }
    }

    /// <summary>A long job's line on the page: what it does, a progress bar, Cancel; afterwards what came of it.</summary>
    private sealed class JobView
    {
        public readonly StackPanel Panel = new() { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
        private readonly TextBlock _title = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
        private readonly ProgressBar _bar = new() { Maximum = 1, Margin = new Thickness(0, 8, 0, 6) };
        private readonly DockPanel _line = new();
        private readonly TextBlock _status = Muted("", 12);
        private readonly Button _cancel = SmallButton("Cancel", "Cancel");
        private CancellationTokenSource? _running;

        public bool Running => _running is not null;

        public JobView()
        {
            _cancel.Click += (_, _) => _running?.Cancel();
            DockPanel.SetDock(_cancel, Dock.Right);
            _line.Children.Add(_cancel);
            _line.Children.Add(_status);
            Panel.Children.Add(_title);
            Panel.Children.Add(_bar);
            Panel.Children.Add(_line);
        }

        /// <summary>Runs the job with its progress shown; false when it failed or was cancelled (and says so).</summary>
        public async Task<bool> RunAsync(string title, Func<IProgress<Progress>, CancellationToken, Task> job)
        {
            _running = new CancellationTokenSource();
            Panel.Visibility = Visibility.Visible;
            _title.Text = title;
            _title.Foreground = R("Text");
            _bar.Visibility = _cancel.Visibility = Visibility.Visible;
            _bar.IsIndeterminate = false;
            _bar.Value = 0;
            _status.Text = "Starting…";
            // Progress<T> reports on the UI thread (made here)
            var progress = new Progress<Progress>(p =>
            {
                if (_running is null) return;
                _status.Text = p.Status;
                if (p.Done is { } done) _bar.Value = done;
            });
            try
            {
                await job(progress, _running.Token);
                return true;
            }
            catch (OperationCanceledException)
            {
                Say("Cancelled.");
                return false;
            }
            catch (Exception e)
            {
                Log.Write(e, title);
                Say(Friendly(e), failed: true);
                return false;
            }
            finally
            {
                _running.Dispose();
                _running = null;
            }
        }

        /// <summary>Ends with a line of text in place of the progress.</summary>
        public void Say(string text, bool failed = false)
        {
            Panel.Visibility = Visibility.Visible;
            _title.Text = text;
            _title.Foreground = failed ? R("Danger") : R("Text");
            _bar.Visibility = _cancel.Visibility = Visibility.Collapsed;
            _status.Text = "";
        }

        private static string Friendly(Exception e) => e switch
        {
            System.Net.Http.HttpRequestException => "Couldn't reach Ollama or the internet: " + e.Message,
            _ when e.Message.Contains("file does not exist", StringComparison.OrdinalIgnoreCase) => "There's no model with that name in Ollama's library. Check the spelling on ollama.com/library.",
            _ => e.Message
        };
    }
}
