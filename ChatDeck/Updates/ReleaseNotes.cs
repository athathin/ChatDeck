using System.Text;
using System.Text.RegularExpressions;

namespace DeckUpdates;

/// <summary>
/// Turns a release's notes (a CHANGELOG.md section: headings such as "New:" or "Changed and fixed:" with "- " items under
/// them) into the rows of the release notes window: each item gets a kind, "Update" or "Bug fix". Pure, so it is shared
/// by all the Deck apps as it is.
/// </summary>
public static partial class ReleaseNotes
{
    public enum Kind { Update, BugFix }

    /// <summary>One line of the notes. <see cref="Text"/> may hold **bold** parts; links are already plain text.</summary>
    public sealed record Item(Kind Kind, string Text);

    public static IReadOnlyList<Item> Parse(string? notes)
    {
        var items = new List<Item>();
        if (string.IsNullOrWhiteSpace(notes)) return items;

        var kind = Kind.Update;
        StringBuilder? current = null;
        var currentIsBullet = false;

        void Flush()
        {
            if (current is null) return;
            var text = Clean(current.ToString());
            if (text.Length > 0) items.Add(new Item(kind, text));
            current = null;
        }

        foreach (var raw in notes.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            var trimmed = line.TrimStart();

            if (trimmed.Length == 0)
            {
                Flush();
                continue;
            }

            var bullet = BulletRegex().Match(trimmed);
            if (bullet.Success)
            {
                Flush();
                current = new StringBuilder(bullet.Groups[1].Value);
                currentIsBullet = true;
                continue;
            }

            // a heading: "## Fixed", "**New**", or a line of its own that ends with ':' ("Changed and fixed:")
            var heading = trimmed.StartsWith('#') ||
                          (trimmed.EndsWith(':') && (current is null || !currentIsBullet || !char.IsWhiteSpace(line[0])));
            if (heading)
            {
                Flush();
                kind = KindOf(trimmed);
                continue;
            }

            // more of the item above (an indented next line), or a plain sentence of its own
            if (current is not null && (currentIsBullet ? char.IsWhiteSpace(line[0]) : true))
            {
                current.Append(' ').Append(trimmed);
                continue;
            }

            Flush();
            current = new StringBuilder(trimmed);
            currentIsBullet = false;
        }

        Flush();
        return items;
    }

    /// <summary>A heading that speaks of fixes starts the "Bug fix" items; any other starts "Update" ones.</summary>
    internal static Kind KindOf(string heading) =>
        heading.Contains("fix", StringComparison.OrdinalIgnoreCase) || heading.Contains("bug", StringComparison.OrdinalIgnoreCase)
            ? Kind.BugFix
            : Kind.Update;

    /// <summary>[text](link) becomes text, `code` loses its marks, and runs of spaces become one.</summary>
    internal static string Clean(string text)
    {
        text = LinkRegex().Replace(text, "$1");
        text = text.Replace("`", "");
        return SpacesRegex().Replace(text, " ").Trim();
    }

    /// <summary>Splits "a **b** c" into ("a ", false), ("b", true), (" c", false).</summary>
    public static IEnumerable<(string Text, bool Bold)> Runs(string text)
    {
        var parts = text.Split("**");
        for (var i = 0; i < parts.Length; i++)
            if (parts[i].Length > 0)
                yield return (parts[i], i % 2 == 1 && i < parts.Length - (parts.Length % 2 == 0 ? 1 : 0));
    }

    [GeneratedRegex(@"^[-*•]\s+(.*)$")]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)")]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex SpacesRegex();
}
