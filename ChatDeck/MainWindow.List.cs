using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ChatDeck.Services;

namespace ChatDeck;

/// <summary>
/// The chat list's order: pinned chats first, then each folder (folding shut with a click), then the other chats by day. Right-click
/// a chat for Pin, Move to folder, Rename, Export and Delete; a folder for Rename and Delete.
/// </summary>
internal sealed partial class MainWindow
{
    private void FillGroups(List<ChatSummary> all)
    {
        var settings = Store.Current;
        var folders = settings.Folders.Concat(Chats.Folders()).Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (all.Count == 0 && folders.Count == 0)
        {
            _chatList.Children.Add(Muted("Your chats show up here.", margin: new Thickness(8, 10, 8, 0)));
            return;
        }

        void Group(string name) => _chatList.Children.Add(Muted(name, 12, new Thickness(8, _chatList.Children.Count == 0 ? 4 : 14, 0, 6)));

        var pinned = all.Where(c => c.Pinned).ToList();
        if (pinned.Count > 0)
        {
            Group("Pinned");
            foreach (var chat in pinned) _chatList.Children.Add(ChatButton(chat, null));
        }

        if (folders.Count > 0)
        {
            Group("Folders");
            foreach (var folder in folders)
            {
                var inside = all.Where(c => !c.Pinned && c.Folder.Equals(folder, StringComparison.CurrentCultureIgnoreCase)).ToList();
                var folded = settings.FoldedFolders.Contains(folder, StringComparer.CurrentCultureIgnoreCase);
                _chatList.Children.Add(FolderButton(folder, inside.Count, folded));
                if (folded) continue;
                foreach (var chat in inside)
                {
                    var b = ChatButton(chat, null);
                    b.Margin = new Thickness(16, 0, 0, 2);
                    _chatList.Children.Add(b);
                }
            }
        }

        var now = DateTime.Now;
        string? group = null;
        foreach (var chat in all.Where(c => !c.Pinned && c.Folder.Length == 0))
        {
            var g = Chats.Group(chat.Updated, now);
            if (g != group)
            {
                group = g;
                Group(g);
            }
            _chatList.Children.Add(ChatButton(chat, null));
        }
    }

    /// <summary>A folder's row: an arrow (open or shut), the folder icon, its name and how many chats are in it.</summary>
    private Button FolderButton(string folder, int count, bool folded)
    {
        var row = new DockPanel();
        var number = new TextBlock { Text = count.ToString(), FontSize = 12, Foreground = R("Muted"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(number, Dock.Right);
        row.Children.Add(number);
        row.Children.Add(new TextBlock { Text = folded ? "" : "", FontFamily = Icons, FontSize = 9, Foreground = R("Muted"), Width = 16, VerticalAlignment = VerticalAlignment.Center });
        var folderIcon = Glyph("\uE8B7", 14);
        folderIcon.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(folderIcon);
        row.Children.Add(new TextBlock { Text = folder, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button
        {
            Content = row,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 2),
            Background = Brushes.Transparent
        };
        AutomationName(b, "Folder: " + folder);
        b.Click += (_, _) =>
        {
            Store.Update(x =>
            {
                if (x.FoldedFolders.RemoveAll(f => f.Equals(folder, StringComparison.CurrentCultureIgnoreCase)) == 0) x.FoldedFolders.Add(folder);
            });
            FillChatList();
        };
        var menu = new ContextMenu();
        menu.Items.Add(MenuEntry("Rename folder", () => RenameFolder(folder)));
        menu.Items.Add(MenuEntry("Delete folder", () => DeleteFolder(folder)));
        b.ContextMenu = menu;
        return b;
    }

    private static MenuItem MenuEntry(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        AutomationName(item, header);
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>A chat's right-click menu.</summary>
    private ContextMenu ChatMenu(ChatSummary chat)
    {
        var id = chat.Id;
        var menu = new ContextMenu();
        menu.Items.Add(MenuEntry(chat.Pinned ? "Unpin" : "Pin", () => SetPinned(id, !chat.Pinned)));
        var move = new MenuItem { Header = "Move to folder" };
        AutomationName(move, "Move to folder");
        foreach (var folder in Store.Current.Folders.Concat(Chats.Folders()).Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase))
        {
            if (folder.Equals(chat.Folder, StringComparison.CurrentCultureIgnoreCase)) continue;
            move.Items.Add(MenuEntry(folder, () => MoveToFolder(id, folder)));
        }
        if (move.Items.Count > 0) move.Items.Add(new Separator());
        move.Items.Add(MenuEntry("New folder…", () =>
        {
            if (Dialog.Ask(this, "New folder", "Its name in the list.", "", "Create") is { } name && name.Trim().Length > 0)
                MoveToFolder(id, name.Trim());
        }));
        if (chat.Folder.Length > 0) move.Items.Add(MenuEntry("Out of the folder", () => MoveToFolder(id, "")));
        menu.Items.Add(move);
        menu.Items.Add(MenuEntry("Rename", () => RenameChat(id)));
        menu.Items.Add(MenuEntry("Export…", () => ExportChat(id)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuEntry("Delete", () => DeleteChat(id)));
        return menu;
    }

    /// <summary>Changes a saved chat (not making it newer), and the open copy of it too (it's saved again after each answer).</summary>
    private void ChangeChat(string id, Action<Chat> change)
    {
        if (_chat?.Id == id) change(_chat);
        Chats.Change(id, change);
    }

    private void SetPinned(string id, bool pinned)
    {
        ChangeChat(id, c => c.Pinned = pinned);
        UpdateHeader();
    }

    private void MoveToFolder(string id, string folder)
    {
        if (folder.Length > 0)
            Store.Update(x => { if (!x.Folders.Contains(folder, StringComparer.CurrentCultureIgnoreCase)) x.Folders.Add(folder); });
        ChangeChat(id, c => c.Folder = folder);
    }

    private void RenameFolder(string folder)
    {
        if (Dialog.Ask(this, "Rename folder", "Its name in the list.", folder, "Rename") is not { } name || name.Trim().Length == 0) return;
        name = name.Trim();
        Store.Update(x =>
        {
            x.Folders.RemoveAll(f => f.Equals(folder, StringComparison.CurrentCultureIgnoreCase));
            if (!x.Folders.Contains(name, StringComparer.CurrentCultureIgnoreCase)) x.Folders.Add(name);
            if (x.FoldedFolders.RemoveAll(f => f.Equals(folder, StringComparison.CurrentCultureIgnoreCase)) > 0) x.FoldedFolders.Add(name);
        });
        foreach (var chat in Chats.All().Where(c => c.Folder.Equals(folder, StringComparison.CurrentCultureIgnoreCase)))
            ChangeChat(chat.Id, c => c.Folder = name);
        FillChatList();
    }

    /// <summary>Deletes a folder; its chats stay, out of any folder.</summary>
    private void DeleteFolder(string folder)
    {
        var inside = Chats.All().Where(c => c.Folder.Equals(folder, StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (inside.Count > 0 && !Dialog.Confirm(this, "Delete this folder?", $"Its {(inside.Count == 1 ? "chat stays" : inside.Count + " chats stay")}, out of any folder.", "Delete folder")) return;
        Store.Update(x =>
        {
            x.Folders.RemoveAll(f => f.Equals(folder, StringComparison.CurrentCultureIgnoreCase));
            x.FoldedFolders.RemoveAll(f => f.Equals(folder, StringComparison.CurrentCultureIgnoreCase));
        });
        foreach (var chat in inside) ChangeChat(chat.Id, c => c.Folder = "");
        FillChatList();
    }

    // ---------- export ----------

    private void ExportChat(string id)
    {
        var chat = _chat?.Id == id ? _chat : Chats.Get(id);
        if (chat is null || chat.Messages.Count == 0) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export chat",
            FileName = Export.FileName(chat.Title),
            DefaultExt = ".md",
            Filter = "Markdown|*.md|Text|*.txt|Web page|*.html",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            Export.Save(chat, dialog.FileName);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{dialog.FileName}\"") { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Log.Write(e, "Export");
            Dialog.Tell(this, "The chat wasn't exported", e.Message);
        }
    }
}
