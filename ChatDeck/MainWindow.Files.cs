using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChatDeck.Services;

namespace ChatDeck;

/// <summary>
/// Files sent with a message: picked with the attach button, dropped on the chat or pasted. Text files, PDFs and Word documents go in
/// as text (cut to what's left of the chat's context); pictures go to models that can see. Shown as chips over the message box and over
/// the message they went with.
/// </summary>
internal sealed partial class MainWindow
{
    /// <summary>Room kept for the answer when a file is cut to fit (tokens).</summary>
    private const int AnswerRoom = 1500;

    private async Task PickFilesAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Attach files",
            Multiselect = true,
            Filter = "Files ChatDeck can read|*.txt;*.md;*.pdf;*.docx;*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp;*.cs;*.py;*.js;*.ts;*.json;*.xml;*.html;*.css;*.csv;*.log;*.ini;*.yaml;*.yml;*.ps1;*.sh;*.bat;*.sql;*.java;*.c;*.cpp;*.h;*.rs;*.go|All files|*.*"
        };
        if (dialog.ShowDialog(this) == true) await AddFilesAsync(dialog.FileNames);
    }

    /// <summary>Reads files (away from the window's thread: a long PDF takes a moment) and adds them to the next message.</summary>
    private async Task AddFilesAsync(IReadOnlyList<string> paths)
    {
        var problems = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                problems.Add($"{Path.GetFileName(path)} is a folder: attach the files in it.");
                continue;
            }
            try
            {
                var attachment = await Task.Run(() => Attachments.Read(path));
                if (Fit(attachment) is { } problem) problems.Add(problem);
                else _pending.Add(attachment);
            }
            catch (InvalidDataException e) { problems.Add(e.Message); }
            catch (Exception e)
            {
                Log.Write(e, "Attach " + path);
                problems.Add($"ChatDeck couldn't open {Path.GetFileName(path)}: {e.Message}");
            }
        }
        AfterAdding();
        if (problems.Count > 0) Dialog.Tell(this, problems.Count == 1 ? "A file wasn't attached" : "Some files weren't attached", string.Join("\n\n", problems));
    }

    private void AddImage(BitmapSource image, string name)
    {
        try { _pending.Add(Attachments.Image(image, name)); }
        catch (Exception e)
        {
            Log.Write(e, "Paste picture");
            Dialog.Tell(this, "The picture wasn't attached", "ChatDeck couldn't read the picture on the clipboard.");
        }
        AfterAdding();
    }

    private void AfterAdding()
    {
        FillPending();
        UpdateComposer();
        _input.Focus();
    }

    /// <summary>Cuts a text file to what's left of the chat's context (keeping room for the answer); a reason when nothing fits.</summary>
    private string? Fit(Attachment a)
    {
        if (a.IsImage) return null;
        var room = (Ollama.ChatContext - ContextUsed() - AnswerRoom) * 4;
        if (room < 400) return $"There's no room left in this chat for {a.Name}. Start a new chat for it.";
        Attachments.CutTo(a, room);
        return null;
    }

    /// <summary>The chips of the files waiting to go, each with a remove button.</summary>
    private void FillPending()
    {
        _pendingRow.Children.Clear();
        foreach (var a in _pending)
        {
            var chip = Chip(a, removable: true);
            _pendingRow.Children.Add(chip);
        }
        _pendingRow.Visibility = _pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// A file's chip: a small picture or a document icon, the name (and "beginning only" when it was cut); pending ones have ×, a
    /// picture the model can't see is marked.
    /// </summary>
    private Border Chip(Attachment a, bool removable)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var blind = removable && a.IsImage && !_canSee && _model.Length > 0;
        if (a.IsImage && Thumbnail(a, 34) is { } picture) row.Children.Add(picture);
        else row.Children.Add(Glyph(a.IsImage ? "\uEB9F" : "\uE8A5", 15));
        var text = new StackPanel { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = a.Name, FontSize = 12.5, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis });
        var about = blind ? $"{_model} can't see pictures"
            : a.IsImage ? "Picture"
            : $"{a.Text.Length:N0} characters" + (a.Cut ? " · beginning only" : "");
        text.Children.Add(new TextBlock { Text = about, FontSize = 11, Foreground = blind ? R("Danger") : R("Muted") });
        row.Children.Add(text);
        if (removable)
        {
            var remove = new Button { Content = new TextBlock { Text = "", FontFamily = Icons, FontSize = 10 }, Background = Brushes.Transparent, Foreground = R("Muted"), Padding = new Thickness(6), Margin = new Thickness(6, 0, -4, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Remove" };
            AutomationName(remove, "Remove " + a.Name);
            remove.Click += (_, _) =>
            {
                _pending.Remove(a);
                FillPending();
                UpdateComposer();
            };
            row.Children.Add(remove);
        }
        var chip = new Border
        {
            Background = R("Card"),
            BorderBrush = blind ? R("Danger") : R("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 6, removable ? 6 : 12, 6),
            Margin = new Thickness(0, 0, 6, 6),
            VerticalAlignment = VerticalAlignment.Bottom,   // next to a big picture it stays chip-sized
            Child = row,
            ToolTip = a.IsImage ? null : Preview(a)
        };
        AutomationName(chip, "File: " + a.Name);
        if (a.IsImage)
        {
            chip.Cursor = Cursors.Hand;
            chip.ToolTip = "Open the picture";
            chip.MouseLeftButtonUp += (_, _) => OpenPicture(a);
        }
        return chip;
    }

    private static string Preview(Attachment a) => a.Text.Length <= 400 ? a.Text : a.Text[..400] + "…";

    /// <summary>A picture's thumbnail, read without keeping the file open (null when the file is gone).</summary>
    private static Image? Thumbnail(Attachment a, double height)
    {
        var path = Attachments.PathOf(a);
        if (!File.Exists(path)) return null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(path);
            bitmap.DecodePixelHeight = (int)(height * 2);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            return new Image { Source = bitmap, Height = height, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        }
        catch (Exception e)
        {
            Log.Write(e, "Thumbnail " + a.File);
            return null;
        }
    }

    private static void OpenPicture(Attachment a)
    {
        try { Process.Start(new ProcessStartInfo(Attachments.PathOf(a)) { UseShellExecute = true }); }
        catch (Exception e) { Log.Write(e, "Open picture"); }
    }

    /// <summary>The files a sent message went with: pictures shown bigger (a click opens them), text files as chips.</summary>
    private UIElement SentFiles(Message m)
    {
        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, -6, 2) };
        foreach (var a in m.Attachments)
        {
            if (a.IsImage && Thumbnail(a, 150) is { } picture)
            {
                var frame = new Border { CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand, ToolTip = a.Name, Child = picture, ClipToBounds = true };
                AutomationName(frame, "Picture: " + a.Name);
                frame.MouseLeftButtonUp += (_, _) => OpenPicture(a);
                row.Children.Add(frame);
            }
            else row.Children.Add(Chip(a, removable: false));
        }
        return row;
    }

    /// <summary>The words a chat is first named by: its first message, or its files' names when it's only files.</summary>
    internal static string FirstWords(Message m) =>
        Chats.TitleFrom(m.Content.Length > 0 ? m.Content : string.Join(", ", m.Attachments.Select(a => a.Name)));
}
