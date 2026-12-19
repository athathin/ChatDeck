using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using ChatDeck.Services;
using Block = ChatDeck.Services.Block;
using Span = ChatDeck.Services.Span;

namespace ChatDeck;

/// <summary>Turns an answer's Markdown (see <see cref="Markdown"/>) into WPF elements in ChatDeck's look.</summary>
internal static class Render
{
    public static readonly FontFamily Mono = new("Cascadia Mono, Cascadia Code, Consolas");
    private const double Size = 14;

    public static UIElement Answer(string text)
    {
        var live = new Live();
        live.Update(text);
        return live.Panel;
    }

    /// <summary>
    /// An answer that is still being written: each update draws only the blocks that changed (while streaming that's the last one or
    /// two), the finished ones before them stay as they are, so a long answer doesn't get rebuilt from the start each time.
    /// </summary>
    internal sealed class Live
    {
        public readonly StackPanel Panel = new();
        private readonly List<Block> _drawn = [];

        public void Update(string text)
        {
            var blocks = Markdown.Parse(text);
            var same = 0;
            while (same < _drawn.Count && same < blocks.Count && _drawn[same] == blocks[same]) same++;
            if (same < _drawn.Count)
            {
                Panel.Children.RemoveRange(same, _drawn.Count - same);
                _drawn.RemoveRange(same, _drawn.Count - same);
            }
            for (var i = same; i < blocks.Count; i++)
            {
                Panel.Children.Add(BlockElement(blocks[i]));
                _drawn.Add(blocks[i]);
            }
        }
    }

    private static UIElement BlockElement(Block b)
    {
        switch (b.Kind)
        {
            case BlockKind.Heading:
                return Text(b.Text, b.Level switch { 1 => 20, 2 => 17, _ => 15 }, FontWeights.SemiBold, new Thickness(0, 10, 0, 6));
            case BlockKind.Code:
                return Code(b.Text, b.Language);
            case BlockKind.Bullet:
            case BlockKind.Numbered:
                var row = new Grid { Margin = new Thickness(6 + b.Level * 20, 0, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(b.Kind == BlockKind.Bullet ? 16 : 26) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.Children.Add(new TextBlock { Text = b.Marker, FontSize = Size, Foreground = MainWindow.R("Muted"), LineHeight = 22 });
                var item = Text(b.Text, Size, FontWeights.Normal, new Thickness(0));
                Grid.SetColumn(item, 1);
                row.Children.Add(item);
                return row;
            case BlockKind.Quote:
                return new Border
                {
                    BorderBrush = MainWindow.R("Accent"),
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(12, 2, 0, 2),
                    Margin = new Thickness(0, 2, 0, 10),
                    Child = Text(b.Text, Size, FontWeights.Normal, new Thickness(0), muted: true)
                };
            case BlockKind.Rule:
                return new Border { Height = 1, Background = MainWindow.R("Line"), Margin = new Thickness(0, 8, 0, 14) };
            default:
                return Text(b.Text, Size, FontWeights.Normal, new Thickness(0, 0, 0, 10));
        }
    }

    private static TextBlock Text(string text, double size, FontWeight weight, Thickness margin, bool muted = false)
    {
        var t = new TextBlock
        {
            FontSize = size,
            FontWeight = weight,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = size + 8,
            Margin = margin,
            Foreground = muted ? MainWindow.R("Muted") : MainWindow.R("Text")
        };
        foreach (var span in Markdown.Spans(text))
        {
            Inline inline = span.Kind switch
            {
                SpanKind.Bold => new Bold(new Run(span.Text)),
                SpanKind.Italic => new Italic(new Run(span.Text)),
                SpanKind.Code => new Run(span.Text) { FontFamily = Mono, FontSize = size - 1, Background = MainWindow.R("Card") },
                SpanKind.Link => new Run(span.Text) { Foreground = MainWindow.R("AccentHover"), TextDecorations = TextDecorations.Underline },
                _ => new Run(span.Text)
            };
            t.Inlines.Add(inline);
        }
        return t;
    }

    /// <summary>A code block: its language and a Copy button on top, the code in a selectable box that scrolls sideways.</summary>
    private static UIElement Code(string code, string language)
    {
        var head = new DockPanel { Margin = new Thickness(12, 6, 6, 0) };
        var copy = MainWindow.CopyButton(code, "Copy code");
        DockPanel.SetDock(copy, Dock.Right);
        head.Children.Add(copy);
        var name = MainWindow.Muted(language.Length > 0 ? language : "code", 12);
        name.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(name);

        var box = new TextBox
        {
            Text = code,
            Style = MainWindow.S("SelectableText"),
            FontFamily = Mono,
            FontSize = 13,
            Padding = new Thickness(0, 4, 12, 10),
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        MainWindow.AutomationName(box, "Code");
        var panel = new StackPanel();
        panel.Children.Add(head);
        panel.Children.Add(box);
        return new Border
        {
            Background = DeckUpdates.Theme.Brush("#101218"),   // (the code panel: near-black, or light grey in the light look)
            BorderBrush = MainWindow.R("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 2, 0, 12),
            Child = panel
        };
    }
}
