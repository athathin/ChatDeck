using System.Text;
using System.Text.RegularExpressions;

namespace ChatDeck.Services;

internal enum BlockKind { Paragraph, Heading, Code, Bullet, Numbered, Quote, Rule }

/// <summary>One block of an answer: a paragraph, heading (Level 1–3), code block (Language + Text), list item, quote or rule.</summary>
internal sealed record Block(BlockKind Kind, string Text, int Level = 0, string Language = "", string Marker = "");

internal enum SpanKind { Text, Bold, Italic, Code, Link }

/// <summary>A run of text inside a block, with its style.</summary>
internal sealed record Span(SpanKind Kind, string Text);

/// <summary>
/// The bit of Markdown that local models write: headings, paragraphs, fenced code (an unfinished fence while the answer streams is
/// still a code block), bullet and numbered lists, quotes, rules, **bold**, *italic*, `code` and [links](url). Everything else
/// stays plain text. Pure, so the window and the tests share it.
/// </summary>
internal static partial class Markdown
{
    public static List<Block> Parse(string text)
    {
        var blocks = new List<Block>();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var paragraph = new StringBuilder();

        void EndParagraph()
        {
            if (paragraph.Length > 0) blocks.Add(new Block(BlockKind.Paragraph, paragraph.ToString().Trim()));
            paragraph.Clear();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~"))
            {
                EndParagraph();
                var fence = trimmed[..3];
                var language = trimmed[3..].Trim();
                var code = new List<string>();
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith(fence)) code.Add(lines[i++]);
                blocks.Add(new Block(BlockKind.Code, string.Join("\n", code), Language: language));
                continue;
            }
            if (trimmed.Length == 0) { EndParagraph(); continue; }

            // "Title" with a line of === or --- under it is a heading too
            if (paragraph.Length > 0 && Underline().Match(trimmed) is { Success: true } u)
            {
                var para = paragraph.ToString();
                var cut = para.LastIndexOf('\n');
                paragraph.Length = Math.Max(cut, 0);
                EndParagraph();
                blocks.Add(new Block(BlockKind.Heading, para[(cut + 1)..].Trim(), Level: u.Value[0] == '=' ? 1 : 2));
                continue;
            }
            if (Heading().Match(trimmed) is { Success: true } h)
            {
                EndParagraph();
                blocks.Add(new Block(BlockKind.Heading, h.Groups[2].Value.Trim().TrimEnd('#').Trim(), Level: Math.Min(h.Groups[1].Length, 3)));
                continue;
            }
            if (Rule().IsMatch(trimmed))
            {
                EndParagraph();
                blocks.Add(new Block(BlockKind.Rule, ""));
                continue;
            }
            var indent = (line.Length - trimmed.Length) / 2;
            if (Bullet().Match(trimmed) is { Success: true } b)
            {
                EndParagraph();
                blocks.Add(new Block(BlockKind.Bullet, b.Groups[1].Value, Level: indent, Marker: "•"));
                continue;
            }
            if (Numbered().Match(trimmed) is { Success: true } n)
            {
                EndParagraph();
                blocks.Add(new Block(BlockKind.Numbered, n.Groups[2].Value, Level: indent, Marker: n.Groups[1].Value + "."));
                continue;
            }
            if (trimmed.StartsWith('>'))
            {
                EndParagraph();
                var quote = trimmed[1..].TrimStart();
                // a quote's next lines join it
                while (i + 1 < lines.Length && lines[i + 1].TrimStart().StartsWith('>')) quote += "\n" + lines[++i].TrimStart()[1..].TrimStart();
                blocks.Add(new Block(BlockKind.Quote, quote));
                continue;
            }
            if (paragraph.Length > 0) paragraph.Append('\n');
            paragraph.Append(line.TrimEnd());
        }
        EndParagraph();
        return blocks;
    }

    /// <summary>
    /// LaTeX maths the models write ($a \times b$, \(…\), $$…$$, \[…\]) as readable text: the delimiters go, and the common commands
    /// become symbols (×, ÷, ±, ≤, √, π, a/b, ², …). A lone $ (money: "$5 and $10") stays: only $…$ with a backslash, ^, _ or {
    /// inside counts as maths.
    /// </summary>
    internal static string MathText(string text)
    {
        if (!text.Contains('$') && !text.Contains("\\(") && !text.Contains("\\[")) return text;
        string Convert(Match m) => Simplify(m.Groups[1].Value);
        text = DisplayDollars().Replace(text, Convert);
        text = DisplayBrackets().Replace(text, Convert);
        text = InlineParens().Replace(text, Convert);
        return InlineDollars().Replace(text, Convert);
    }

    private static readonly (string Command, string Symbol)[] Symbols =
    [
        ("\\times", "×"), ("\\cdot", "·"), ("\\div", "÷"), ("\\pm", "±"), ("\\mp", "∓"), ("\\leq", "≤"), ("\\le", "≤"), ("\\geq", "≥"), ("\\ge", "≥"),
        ("\\neq", "≠"), ("\\ne", "≠"), ("\\approx", "≈"), ("\\equiv", "≡"), ("\\infty", "∞"), ("\\pi", "π"), ("\\theta", "θ"), ("\\alpha", "α"),
        ("\\beta", "β"), ("\\gamma", "γ"), ("\\delta", "δ"), ("\\Delta", "Δ"), ("\\lambda", "λ"), ("\\mu", "μ"), ("\\sigma", "σ"), ("\\Sigma", "Σ"),
        ("\\omega", "ω"), ("\\phi", "φ"), ("\\sum", "Σ"), ("\\prod", "Π"), ("\\int", "∫"), ("\\to", "→"), ("\\rightarrow", "→"), ("\\Rightarrow", "⇒"),
        ("\\leftarrow", "←"), ("\\in", "∈"), ("\\degree", "°"), ("\\circ", "°"), ("\\%", "%"), ("\\,", " "), ("\\;", " "), ("\\!", ""), ("\\quad", "  "),
        ("\\left", ""), ("\\right", ""), ("\\displaystyle", "")
    ];

    /// <summary>All the commands in one pattern (longest first, so \leq isn't read as \le + q), not followed by a letter.</summary>
    private static readonly Regex SymbolPattern = new(
        "(?:" + string.Join("|", Symbols.OrderByDescending(x => x.Command.Length).Select(x => Regex.Escape(x.Command))) + ")(?![a-zA-Z])",
        RegexOptions.Compiled);
    private static readonly Dictionary<string, string> SymbolOf = Symbols.ToDictionary(x => x.Command, x => x.Symbol);

    private static readonly Dictionary<char, char> Superscripts = new()
    {
        ['0'] = '⁰', ['1'] = '¹', ['2'] = '²', ['3'] = '³', ['4'] = '⁴', ['5'] = '⁵', ['6'] = '⁶', ['7'] = '⁷', ['8'] = '⁸', ['9'] = '⁹', ['+'] = '⁺', ['-'] = '⁻', ['n'] = 'ⁿ'
    };

    private static string Simplify(string math)
    {
        var s = math.Trim();
        // \frac{a}{b} → a/b (with brackets when a side has several terms), \sqrt{x} → √x, \text{…} → …
        for (var round = 0; round < 5 && s.Contains('\\'); round++)
        {
            s = Fraction().Replace(s, m => Wrap(m.Groups[1].Value) + "/" + Wrap(m.Groups[2].Value));
            s = SquareRoot().Replace(s, m => "√" + Wrap(m.Groups[1].Value));
            s = TextCommand().Replace(s, "$1");
        }
        s = SymbolPattern.Replace(s, m => SymbolOf[m.Value]);
        // x^2, x^{10} → x², x¹⁰ when every character has a superscript; else x^(…)
        s = Power().Replace(s, m =>
        {
            var power = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            return power.All(Superscripts.ContainsKey) ? string.Concat(power.Select(c => Superscripts[c])) : "^(" + power + ")";
        });
        s = Subscript().Replace(s, "_$1");
        return s.Replace("{", "").Replace("}", "");
    }

    private static string Wrap(string part) => SimpleTerm().IsMatch(part.Trim()) ? part.Trim() : "(" + part.Trim() + ")";

    [GeneratedRegex(@"\$\$(.+?)\$\$", RegexOptions.Singleline)]
    private static partial Regex DisplayDollars();

    [GeneratedRegex(@"\\\[(.+?)\\\]", RegexOptions.Singleline)]
    private static partial Regex DisplayBrackets();

    [GeneratedRegex(@"\\\((.+?)\\\)")]
    private static partial Regex InlineParens();

    [GeneratedRegex(@"\$(?=\S)([^$\n]*?[\\^_{][^$\n]*?)(?<=\S)\$")]
    private static partial Regex InlineDollars();

    [GeneratedRegex(@"\\[dt]?frac\{([^{}]*)\}\{([^{}]*)\}")]
    private static partial Regex Fraction();

    [GeneratedRegex(@"\\sqrt\{([^{}]*)\}")]
    private static partial Regex SquareRoot();

    [GeneratedRegex(@"\\(?:text|mathrm|mathbf|textbf|operatorname|boxed)\{([^{}]*)\}")]
    private static partial Regex TextCommand();

    [GeneratedRegex(@"\^\{([^{}]*)\}|\^(\w)")]
    private static partial Regex Power();

    [GeneratedRegex(@"_\{([^{}]*)\}")]
    private static partial Regex Subscript();

    [GeneratedRegex(@"^[\w.√²³]+$")]
    private static partial Regex SimpleTerm();

    /// <summary>The styled runs of one block's text.</summary>
    public static List<Span> Spans(string text)
    {
        text = MathText(text);
        var spans = new List<Span>();
        var plain = new StringBuilder();
        void Flush()
        {
            if (plain.Length > 0) spans.Add(new Span(SpanKind.Text, plain.ToString()));
            plain.Clear();
        }

        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '`' && text.IndexOf('`', i + 1) is var end and > 0)
            {
                Flush();
                spans.Add(new Span(SpanKind.Code, text[(i + 1)..end]));
                i = end + 1;
                continue;
            }
            if ((c == '*' || c == '_') && i + 1 < text.Length && text[i + 1] == c && text.IndexOf(new string(c, 2), i + 2, StringComparison.Ordinal) is var bold && bold > i + 2)
            {
                Flush();
                spans.Add(new Span(SpanKind.Bold, text[(i + 2)..bold]));
                i = bold + 2;
                continue;
            }
            // *italic* only when it hugs a word (so "2 * 3 * 4" stays as it is); _italic_ only at word edges (snake_case stays)
            if ((c == '*' || (c == '_' && (i == 0 || !char.IsLetterOrDigit(text[i - 1])))) && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && text[i + 1] != c
                && text.IndexOf(c, i + 1) is var italic && italic > i + 1 && !char.IsWhiteSpace(text[italic - 1])
                && (c == '*' || italic + 1 >= text.Length || !char.IsLetterOrDigit(text[italic + 1])))
            {
                Flush();
                spans.Add(new Span(SpanKind.Italic, text[(i + 1)..italic]));
                i = italic + 1;
                continue;
            }
            if (c == '[' && Link().Match(text, i) is { Success: true, Index: var at } link && at == i)
            {
                Flush();
                spans.Add(new Span(SpanKind.Link, link.Groups[1].Value));
                i += link.Length;
                continue;
            }
            plain.Append(c);
            i++;
        }
        Flush();
        return spans;
    }

    [GeneratedRegex(@"^(={3,}|-{3,})\s*$")]
    private static partial Regex Underline();

    [GeneratedRegex(@"^(#{1,6})\s+(.*)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(\*\s*\*\s*\*[\s*]*|-\s*-\s*-[\s-]*|_\s*_\s*_[\s_]*)$")]
    private static partial Regex Rule();

    [GeneratedRegex(@"^[-*+]\s+(.*)$")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"^(\d{1,3})[.)]\s+(.*)$")]
    private static partial Regex Numbered();

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")]
    private static partial Regex Link();
}
