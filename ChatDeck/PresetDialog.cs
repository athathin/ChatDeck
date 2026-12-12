using System.Windows;
using System.Windows.Controls;
using ChatDeck.Services;

namespace ChatDeck;

/// <summary>Adds or changes a preset: its name and its instructions. Renaming one also renames it in the chats that use it.</summary>
internal sealed class PresetDialog : Window
{
    private PresetDialog(Window owner, string? name)
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        var preset = name is null ? null : Store.Current.Presets.FirstOrDefault(p => p.Name == name);
        var panel = new StackPanel { Width = 480 };
        panel.Children.Add(MainWindow.Heading(preset is null ? "New preset" : "Edit preset"));
        panel.Children.Add(MainWindow.Muted("Name", 12.5, new Thickness(0, 12, 0, 4)));
        var nameBox = new TextBox { Text = preset?.Name ?? "" };
        MainWindow.AutomationName(nameBox, "Preset name");
        panel.Children.Add(nameBox);
        panel.Children.Add(MainWindow.Muted("Instructions", 12.5, new Thickness(0, 12, 0, 4)));
        var text = new TextBox { Text = preset?.Instructions ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        MainWindow.AutomationName(text, "Preset instructions");
        panel.Children.Add(text);
        var problem = MainWindow.Muted("", 12.5, new Thickness(0, 8, 0, 0));
        problem.Foreground = MainWindow.R("Danger");
        panel.Children.Add(problem);

        var (buttons, ok, _) = Dialog.Buttons("Save", "Cancel");
        ok.IsDefault = false;   // Enter makes new lines in the instructions
        ok.Click += (_, _) =>
        {
            var newName = nameBox.Text.Trim();
            if (newName.Length == 0) { problem.Text = "Give it a name."; return; }
            if (Store.Current.Presets.Any(p => p.Name.Equals(newName, StringComparison.CurrentCultureIgnoreCase) && p.Name != name)) { problem.Text = "There's a preset with that name already."; return; }
            if (text.Text.Trim().Length == 0) { problem.Text = "Write what the model should do."; return; }
            Store.Update(x =>
            {
                var at = name is null ? -1 : x.Presets.FindIndex(p => p.Name == name);
                var changed = new Preset { Name = newName, Instructions = text.Text.Trim() };
                if (at >= 0) x.Presets[at] = changed;
                else x.Presets.Add(changed);
            });
            if (name is not null && name != newName)
                foreach (var chat in Chats.All())
                    if (Chats.Get(chat.Id) is { } c && c.Preset == name) Chats.Change(c.Id, x => x.Preset = newName);
            Saved = newName;
            DialogResult = true;
        };
        panel.Children.Add(buttons);
        Dialog.Card(this, owner, "Preset", panel);
        Loaded += (_, _) => (name is null ? nameBox : text).Focus();
    }

    private string? Saved { get; set; }

    /// <summary>Shows the dialog for a preset (null: a new one). Its name when it was saved, else null.</summary>
    public static string? Edit(Window owner, string? name)
    {
        var dialog = new PresetDialog(owner, name);
        return dialog.ShowDialog() == true ? dialog.Saved : null;
    }
}
