using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace ChatDeck;

/// <summary>
/// ChatDeck's own message box: a dark rounded card over the window (Windows' MessageBox is light and grey), a title, the
/// message, optionally a field, and the buttons on the right. Enter = the main button, Esc = Cancel. The buttons have normal UIA names.
/// </summary>
internal sealed class Dialog : Window
{
    private Dialog(Window owner, string title, string message, string yes, string? no, string yesStyle, UIElement? field = null)
    {
        SizeToContent = SizeToContent.WidthAndHeight;

        var panel = new StackPanel { Width = 380 };
        panel.Children.Add(MainWindow.Heading(title));
        panel.Children.Add(MainWindow.Muted(message, margin: new Thickness(0, 8, 0, field is null ? 0 : 10)));
        if (field is not null) panel.Children.Add(field);

        var (buttons, ok, cancel) = Buttons(yes, no, yesStyle);
        ok.Click += (_, _) => DialogResult = true;
        if (cancel is null) ok.IsCancel = true;
        panel.Children.Add(buttons);

        Card(this, owner, title, panel);
        // focus goes where Enter does the expected thing (Esc works through IsCancel)
        Loaded += (_, _) => (field ?? cancel ?? (UIElement)ok).Focus();
    }

    /// <summary>A card's button row on the right: [Cancel] [main button]. The main one is the default (Enter); Cancel is Esc.</summary>
    public static (StackPanel Row, Button Ok, Button? Cancel) Buttons(string yes, string? no, string yesStyle = "AccentButton")
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        Button? cancel = null;
        if (no is not null)
        {
            cancel = new Button { Content = no, IsCancel = true, MinWidth = 84, Margin = new Thickness(0, 0, 8, 0) };
            row.Children.Add(cancel);
        }
        var ok = new Button { Content = yes, IsDefault = true, MinWidth = 84, Style = MainWindow.S(yesStyle) };
        row.Children.Add(ok);
        return (row, ok, cancel);
    }

    /// <summary>
    /// Makes <paramref name="w"/> a dark rounded card over its owner, holding <paramref name="child"/> (also the Code mode
    /// window): no title bar, a shadow, and dragging the card moves it.
    /// </summary>
    public static void Card(Window w, Window owner, string title, UIElement child)
    {
        w.Owner = owner;
        w.Title = title;
        w.WindowStyle = WindowStyle.None;
        w.AllowsTransparency = true;
        w.Background = Brushes.Transparent;
        w.ResizeMode = ResizeMode.NoResize;
        w.ShowInTaskbar = false;
        w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        w.FontFamily = new FontFamily("Segoe UI");
        w.Foreground = MainWindow.R("Text");
        w.UseLayoutRounding = true;
        var card = MainWindow.CardBorder(child, new Thickness(22, 20, 22, 18));
        card.Margin = new Thickness(16);   // room for the shadow
        card.Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.5, Color = Colors.Black };
        w.Content = card;
        w.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is not Button) try { w.DragMove(); } catch (InvalidOperationException) { } };
    }

    /// <summary>Asks before something that can't be undone; true when the user picked <paramref name="yes"/> (a red button).</summary>
    public static bool Confirm(Window owner, string title, string message, string yes) =>
        new Dialog(owner, title, message, yes, "Cancel", "DangerFillButton").ShowDialog() == true;

    /// <summary>Asks for a line of text; null when the user cancels or leaves it empty.</summary>
    public static string? Ask(Window owner, string title, string message, string initial, string yes)
    {
        var box = new TextBox { Text = initial };
        MainWindow.AutomationName(box, title);
        box.GotKeyboardFocus += (_, _) => box.SelectAll();
        var answer = new Dialog(owner, title, message, yes, "Cancel", "AccentButton", box).ShowDialog() == true ? box.Text.Trim() : "";
        return answer.Length > 0 ? answer : null;
    }

    /// <summary>Tells something, with one OK button.</summary>
    public static void Tell(Window owner, string title, string message) =>
        new Dialog(owner, title, message, "OK", null, "AccentButton").ShowDialog();
}
