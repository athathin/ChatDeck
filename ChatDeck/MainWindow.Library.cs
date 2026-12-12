using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ChatDeck.Services;

namespace ChatDeck;

/// <summary>
/// The Library page: what the Library keeps (files and pictures from chats, files from the user's folders), the folders it reads,
/// and whether chats recall from it.
/// </summary>
internal sealed partial class MainWindow
{
    /// <summary>Ollama has the Library's model (nomic-embed-text).</summary>
    private bool _hasEmbed;
    /// <summary>The Library caught up with past chats and read its folders once this run.</summary>
    private bool _libraryStarted;
    // the page's parts that change while it shows (made again each time it opens)
    private StackPanel _libraryItems = new();
    private TextBlock _libraryState = Muted("", 12.5);
    private TextBox _libraryFilter = new();

    /// <summary>Starts the Library's work once Ollama answers: past chats' files, then the folders (only what's new or changed).</summary>
    private void StartLibrary()
    {
        if (_libraryStarted || !_hasEmbed) return;
        _libraryStarted = true;
        Library.CatchUp();
        foreach (var folder in Store.Current.LibraryFolders) Library.ScanFolder(folder);
    }

    private void ShowLibrary()
    {
        _libraryItems = new StackPanel();
        _libraryState = Muted("", 12.5);
        _libraryFilter = new TextBox { Padding = new Thickness(4, 3, 4, 3) };   // the theme applies Padding twice
        var page = new StackPanel { Margin = new Thickness(36, 28, 36, 36), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left };
        page.Children.Add(new TextBlock { Text = "Library", FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        page.Children.Add(Muted("Files and pictures you send in chats are kept here, with the files of folders you add. When you ask something, ChatDeck looks here for what's close in meaning and gives it to the model, so it can recall them in any chat. It all stays on this PC.", margin: new Thickness(0, 0, 0, 18)));

        if (!_hasEmbed)
        {
            var get = new Button { Content = "Download it", Style = S("AccentButton"), HorizontalAlignment = HorizontalAlignment.Left };
            AutomationName(get, "Download the Library's model");
            get.Click += (_, _) =>
            {
                ShowModels();
                _pullName.Text = Ollama.EmbedModel;
                _ = PullAsync();
            };
            page.Children.Add(Card("One small model needed", $"The Library finds things by meaning with {Ollama.EmbedModel} (about 270 MB). It runs next to the chat model.", get));
        }

        var recall = Switch("Recall from the Library in chats", Store.Current.Recall, v => Store.Update(x => x.Recall = v));
        AutomationName(recall, "Recall from the Library");
        var recallPanel = new StackPanel();
        recallPanel.Children.Add(recall);
        recallPanel.Children.Add(_libraryState);
        _libraryState.Margin = new Thickness(0, 10, 0, 0);
        page.Children.Add(Card("Recall", "Under an answer that used the Library, ChatDeck says what was recalled. Pictures go to models that can see them; for the others, a description of the picture does.", recallPanel));

        // folders
        var folders = new StackPanel();
        void FillFolders()
        {
            folders.Children.Clear();
            foreach (var folder in Store.Current.LibraryFolders)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var remove = SmallButton("Remove", "Remove folder " + folder);
                var f = folder;
                remove.Click += (_, _) =>
                {
                    Store.Update(x => x.LibraryFolders.Remove(f));
                    Library.RemoveFolder(f);
                    FillFolders();
                };
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                var icon = Glyph("\uE8B7", 14);
                icon.Margin = new Thickness(0, 0, 10, 0);
                row.Children.Add(icon);
                row.Children.Add(new TextBlock { Text = folder, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                folders.Children.Add(row);
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            var add = new Button { Content = "Add a folder", IsEnabled = _hasEmbed };
            AutomationName(add, "Add a folder to the Library");
            add.Click += (_, _) =>
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Add a folder to the Library" };
                if (dialog.ShowDialog(this) != true) return;
                var path = dialog.FolderName;
                if (!Store.Current.LibraryFolders.Contains(path, StringComparer.OrdinalIgnoreCase)) Store.Update(x => x.LibraryFolders.Add(path));
                Library.ScanFolder(path);
                FillFolders();
            };
            buttons.Children.Add(add);
            if (Store.Current.LibraryFolders.Count > 0)
            {
                var again = new Button { Content = "Read them again", Margin = new Thickness(8, 0, 0, 0), IsEnabled = _hasEmbed };
                again.ToolTip = "Look for new, changed and removed files (also done each time ChatDeck starts)";
                again.Click += (_, _) => { foreach (var f in Store.Current.LibraryFolders) Library.ScanFolder(f); };
                buttons.Children.Add(again);
            }
            folders.Children.Add(buttons);
        }
        FillFolders();
        page.Children.Add(Card("Folders", "The text files, PDFs, Word documents and pictures in these folders (and the folders in them). Pictures get a description from a model that can see (like gemma3:4b): slow the first time.", folders));

        // what's in it
        AutomationName(_libraryFilter, "Filter the Library");
        _libraryFilter.ToolTip = "Show only what has these words in its name or text";
        _libraryFilter.TextChanged += (_, _) => FillLibrary();
        var items = new StackPanel();
        var hint = new TextBlock { Text = "Filter", FontSize = 13, Foreground = R("Muted"), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        _libraryFilter.TextChanged += (_, _) => hint.Visibility = _libraryFilter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var filterBox = new Grid { Width = 300, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 14) };
        filterBox.Children.Add(_libraryFilter);
        filterBox.Children.Add(hint);
        items.Children.Add(filterBox);
        items.Children.Add(_libraryItems);
        page.Children.Add(Card("In the Library", "Remove what you don't want recalled. Removing it here doesn't change your chats or files.", items));

        ShowPage("Library", new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page });
        FillLibrary();
    }

    /// <summary>The Library's items (newest first, at most 200 shown) and what its worker is doing. Also redrawn when it changes.</summary>
    private void FillLibrary()
    {
        var all = Library.All();
        _libraryState.Text = (all.Count == 1 ? "1 item" : $"{all.Count} items")
            + (Library.Doing.Length > 0 ? $"  ·  {Library.Doing}…" + (Library.Queued > 1 ? $" ({Library.Queued - 1} more waiting)" : "") : "");
        if (_onPage != "Library") return;
        var words = _libraryFilter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = all.Where(i => words.All(w => i.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase) || i.Caption.Contains(w, StringComparison.CurrentCultureIgnoreCase)
                                                    || i.Parts.Any(p => p.Text.Contains(w, StringComparison.CurrentCultureIgnoreCase)))).Take(200).ToList();
        _libraryItems.Children.Clear();
        if (shown.Count == 0) _libraryItems.Children.Add(Muted(all.Count == 0 ? "Nothing yet. Send a file or picture in a chat, or add a folder." : "Nothing matches."));
        foreach (var item in shown) _libraryItems.Children.Add(LibraryRow(item));
    }

    private UIElement LibraryRow(LibraryItem item)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var remove = SmallButton("Remove", "Remove " + item.Name + " from the Library");
        remove.VerticalAlignment = VerticalAlignment.Top;
        remove.Click += (_, _) => Library.Remove(item.Id);
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(remove);

        UIElement icon = item.IsPicture && Thumbnail(new Attachment { Kind = "image", File = item.File }, 48) is { } picture
            ? new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = picture, Width = 64, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top }
            : new TextBlock { Text = "", FontFamily = Icons, FontSize = 18, Foreground = R("Muted"), Width = 64, Margin = new Thickness(0, 2, 12, 0), TextAlignment = TextAlignment.Center };
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);

        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = item.Name, FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(Muted($"{item.Added:d MMM yyyy}  ·  {(item.Where.Length > 0 ? item.Where : "")}", 12));
        var about = item.IsPicture ? (item.Caption.Length > 0 ? item.Caption : "Not described yet: waits for a model that can see (like gemma3:4b).") : item.Parts.FirstOrDefault()?.Text ?? "";
        var preview = Muted(about.Replace('\n', ' '), 12.5, new Thickness(0, 3, 0, 0));
        preview.MaxHeight = 40;
        preview.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(preview);
        row.Children.Add(text);
        if (item.IsPicture || item.Path.Length > 0)
        {
            row.Cursor = System.Windows.Input.Cursors.Hand;
            row.Background = Brushes.Transparent;
            row.ToolTip = "Open it";
            row.MouseLeftButtonUp += (_, _) =>
            {
                var path = item.Path.Length > 0 && File.Exists(item.Path) ? item.Path : Path.Combine(Paths.Files, item.File);
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
                catch (Exception e) { Log.Write(e, "Open library item"); }
            };
        }
        return row;
    }
}
