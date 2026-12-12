using System.Windows;
using System.Windows.Controls;
using ChatDeck.Services;

namespace ChatDeck;

/// <summary>The Memory page: what ChatDeck remembers about the user, to see, change, add and remove.</summary>
internal sealed partial class MainWindow
{
    private StackPanel _memoryItems = new();

    private void ShowMemory()
    {
        _memoryItems = new StackPanel();
        var page = new StackPanel { Margin = new Thickness(36, 28, 36, 36), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left };
        page.Children.Add(new TextBlock { Text = "Memory", FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        page.Children.Add(Muted("Models don't learn by themselves: what they know stays the same. So ChatDeck keeps what you tell it about yourself here and gives it to every chat. Models that can use tools (like qwen3) save new things on their own, or when you say \"remember…\"; \"forget…\" removes them. It all stays on this PC.", margin: new Thickness(0, 0, 0, 18)));

        var use = Switch("Use the Memory in chats", Store.Current.Memory, v => Store.Update(x => x.Memory = v));
        AutomationName(use, "Use the Memory");
        page.Children.Add(Card("Memory", "When it's off, chats neither see nor save anything here.", use));

        var add = new TextBox { Padding = new Thickness(4, 3, 4, 3) };
        AutomationName(add, "Something to remember");
        var addButton = new Button { Content = "Add", Style = S("AccentButton"), Margin = new Thickness(8, 0, 0, 0), MinWidth = 70 };
        void Add()
        {
            if (add.Text.Trim().Length == 0) return;
            var said = Memory.Add(add.Text);
            if (!said.StartsWith("Remembered")) Dialog.Tell(this, "Not added", said);
            else add.Clear();
        }
        addButton.Click += (_, _) => Add();
        add.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Add(); } };
        var addRow = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(addButton, Dock.Right);
        addRow.Children.Add(addButton);
        addRow.Children.Add(add);
        var list = new StackPanel();
        list.Children.Add(addRow);
        list.Children.Add(_memoryItems);
        page.Children.Add(Card("What ChatDeck remembers", "One fact a line, like \"The user is a C# developer\".", list));

        ShowPage("Memory", new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        FillMemory();
    }

    private void FillMemory()
    {
        _memoryItems.Children.Clear();
        var items = Memory.All();
        if (items.Count == 0)
        {
            _memoryItems.Children.Add(Muted("Nothing yet.", 12.5));
            return;
        }
        foreach (var item in items)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var edit = SmallButton("Edit", "Edit memory " + item.Text);
            var id = item.Id;
            edit.Click += (_, _) =>
            {
                if (Dialog.Ask(this, "Change this memory", "What ChatDeck should remember instead:", item.Text, "Save") is { } text) Memory.Edit(id, text);
            };
            var remove = SmallButton("Remove", "Remove memory " + item.Text);
            remove.Click += (_, _) => Memory.Remove(id);
            buttons.Children.Add(edit);
            buttons.Children.Add(remove);
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = item.Text, FontSize = 13.5, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(Muted(item.Added.ToString("d MMM yyyy"), 11.5));
            row.Children.Add(text);
            _memoryItems.Children.Add(row);
        }
        var clear = new Button { Content = "Forget everything", Style = S("DangerButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        AutomationName(clear, "Forget everything");
        clear.Click += (_, _) => { if (Dialog.Confirm(this, "Forget everything?", $"All {items.Count} facts will be gone.", "Forget")) Memory.Clear(); };
        _memoryItems.Children.Add(clear);
    }
}
