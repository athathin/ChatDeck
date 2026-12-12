using System.Globalization;
using System.Text.Json.Nodes;

namespace ChatDeck.Services;

/// <summary>A tool the model used while answering: which, with what, and what it gave back (shown under the answer).</summary>
internal sealed class ToolUse
{
    public string Name { get; set; } = "";
    public string Input { get; set; } = "";
    public string Result { get; set; } = "";
    /// <summary>The user said no to this change.</summary>
    public bool Denied { get; set; }
}

/// <summary>
/// Tools the model may call while answering (models with Ollama's "tools" capability): a calculator (small models get sums wrong),
/// today's date and time (they don't know it), and a search of the Library. All local: nothing here reaches the internet.
/// </summary>
internal static class Tools
{
    /// <summary>How many times one answer may go back to the tools before it has to answer.</summary>
    public const int MaxRounds = 5;

    public static JsonArray Definitions(bool library, bool pc = false, bool memory = false)
    {
        var list = new JsonArray
        {
            Tool("calculate", "Work out a math expression exactly. Use it for any arithmetic instead of doing it in your head. Supports + - * / ^ %, parentheses, and sqrt, abs, round, floor, ceil, ln, log10, log2, exp, sin, cos, tan (radians), pi, e.",
                ("expression", "The expression, e.g. (1234.5 * 987) / 3.2 or sqrt(2)^10")),
            Tool("current_date_time", "Today's date, the day of the week, the time and the time zone on the user's PC.")
        };
        if (library)
            list.Add(Tool("search_library", "Search the user's Library (files and pictures from earlier chats, and the user's folders) by meaning. Use it when the user refers to something they gave you before or to their own documents.",
                ("query", "What to look for, in a few words")));
        if (memory)
        {
            list.Add(Tool("remember", "Save a lasting fact about the user (or something they asked you to remember) for all later chats.",
                ("fact", "One short fact, e.g. The user is a C# developer")));
            list.Add(Tool("forget", "Remove remembered facts that contain these words, when the user asks you to forget something.",
                ("what", "Words of the fact to forget")));
        }
        if (pc) foreach (var tool in PcTools.Definitions()) list.Add(tool);
        return list;
    }

    internal static JsonObject Tool(string name, string description, params (string Name, string About)[] parameters)
    {
        var properties = new JsonObject();
        foreach (var (p, about) in parameters) properties[p] = new JsonObject { ["type"] = "string", ["description"] = about };
        return new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = name,
                ["description"] = description,
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = properties,
                    ["required"] = new JsonArray(parameters.Select(p => (JsonNode)JsonValue.Create(p.Name)!).ToArray())
                }
            }
        };
    }

    /// <summary>Runs a tool the model asked for; what it gives back (an error is said in words, for the model to see).</summary>
    public static async Task<ToolUse> RunAsync(string name, JsonObject? arguments, string? exceptChat, CancellationToken cancel,
        Func<string, string, Task<bool>>? approve = null)
    {
        string Arg(string key) => arguments?[key] is JsonValue v ? v.ToString() : arguments?[key]?.ToJsonString() ?? "";
        var use = new ToolUse { Name = name };
        try
        {
            switch (name)
            {
                case "calculate":
                    use.Input = Arg("expression");
                    use.Result = Format(Calculator.Evaluate(use.Input));
                    break;
                case "current_date_time":
                    var now = DateTimeOffset.Now;
                    use.Result = $"{now:dddd, d MMMM yyyy, HH:mm} (time zone {TimeZoneInfo.Local.DisplayName}, UTC{now:zzz})";
                    break;
                case "search_library":
                    use.Input = Arg("query");
                    var hits = await Library.RecallAsync(use.Input, exceptChat, 4, cancel);
                    use.Result = hits.Count == 0 ? "Nothing in the Library matches." : Library.Brief(hits);
                    break;
                case "remember":
                    use.Input = Arg("fact");
                    use.Result = Memory.Add(use.Input);
                    break;
                case "forget":
                    use.Input = Arg("what");
                    use.Result = Memory.Forget(use.Input);
                    break;
                case var _ when PcTools.All.Contains(name):
                    await PcTools.RunAsync(use, Arg, approve, cancel);
                    break;
                default:
                    use.Result = $"There is no tool called {name}.";
                    break;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            use.Result = "Error: " + e.Message;
        }
        return use;
    }

    /// <summary>A number as the calculator gives it: up to 12 significant digits, no exponent for everyday sizes.</summary>
    internal static string Format(double value)
    {
        if (double.IsNaN(value)) return "not a number";
        if (double.IsInfinity(value)) return value > 0 ? "infinity" : "-infinity";
        var rounded = Math.Round(value, 10);
        return Math.Abs(rounded) is >= 1e15 or (> 0 and < 1e-6) ? value.ToString("G12", CultureInfo.InvariantCulture) : rounded.ToString("0.##########", CultureInfo.InvariantCulture);
    }

    /// <summary>A one-line summary of a tool use, for under the answer ("calculate: 2+2 = 4").</summary>
    public static string Describe(ToolUse use) => use.Name switch
    {
        "calculate" => $"Calculator: {use.Input} = {use.Result}",
        "current_date_time" => "Date and time: " + use.Result,
        "search_library" => $"Searched the Library for \"{use.Input}\"",
        "remember" => use.Result.StartsWith("Remembered") ? "Remembered: " + use.Input : "Memory: " + use.Result,
        "forget" => "Memory: " + use.Result,
        _ when PcTools.All.Contains(use.Name) => PcTools.Describe(use),
        _ => use.Name
    };
}

/// <summary>A small, safe expression evaluator (no code runs: it only reads numbers, operators and a few functions).</summary>
internal static partial class Calculator
{
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=\d),(?=\d{3}(\D|$))")]
    private static partial System.Text.RegularExpressions.Regex ThousandsComma();

    public static double Evaluate(string expression)
    {
        var text = expression.Replace("×", "*").Replace("÷", "/").Replace("−", "-").Replace("**", "^");
        text = ThousandsComma().Replace(text, "");   // 1,234,567 (thousands)
        var at = 0;
        var value = Sum(text, ref at);
        Skip(text, ref at);
        if (at < text.Length) throw new FormatException($"I can't read \"{text[at..]}\".");
        return value;
    }

    private static void Skip(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

    private static double Sum(string s, ref int i)
    {
        var value = Product(s, ref i);
        while (true)
        {
            Skip(s, ref i);
            if (i < s.Length && s[i] == '+') { i++; value += Product(s, ref i); }
            else if (i < s.Length && s[i] == '-') { i++; value -= Product(s, ref i); }
            else return value;
        }
    }

    private static double Product(string s, ref int i)
    {
        var value = Unary(s, ref i);
        while (true)
        {
            Skip(s, ref i);
            if (i < s.Length && s[i] == '*') { i++; value *= Unary(s, ref i); }
            else if (i < s.Length && s[i] == '/') { i++; value /= Unary(s, ref i); }
            else if (i < s.Length && s[i] == '%') { i++; value %= Unary(s, ref i); }
            else return value;
        }
    }

    /// <summary>A sign binds looser than ^ (-2^2 = -4), but an exponent may have one (2^-1).</summary>
    private static double Unary(string s, ref int i)
    {
        Skip(s, ref i);
        if (i < s.Length && s[i] == '-') { i++; return -Unary(s, ref i); }
        if (i < s.Length && s[i] == '+') { i++; return Unary(s, ref i); }
        return Power(s, ref i);
    }

    private static double Power(string s, ref int i)
    {
        var value = Atom(s, ref i);
        Skip(s, ref i);
        if (i < s.Length && s[i] == '^')
        {
            i++;
            return Math.Pow(value, Unary(s, ref i));   // right to left: 2^3^2 = 2^9
        }
        return value;
    }

    private static double Atom(string s, ref int i)
    {
        Skip(s, ref i);
        if (i >= s.Length) throw new FormatException("The expression ends too early.");
        if (s[i] == '(')
        {
            i++;
            var inside = Sum(s, ref i);
            Skip(s, ref i);
            if (i >= s.Length || s[i] != ')') throw new FormatException("A ( isn't closed.");
            i++;
            return inside;
        }
        if (char.IsDigit(s[i]) || s[i] == '.')
        {
            var start = i;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E') && i + 1 < s.Length && (char.IsDigit(s[i + 1]) || s[i + 1] is '-' or '+'))
            {
                i += 2;
                while (i < s.Length && char.IsDigit(s[i])) i++;
            }
            return double.Parse(s[start..i], NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        if (char.IsLetter(s[i]))
        {
            var start = i;
            while (i < s.Length && char.IsLetterOrDigit(s[i])) i++;
            var name = s[start..i].ToLowerInvariant();
            if (name == "pi") return Math.PI;
            if (name == "e") return Math.E;
            var argument = Atom(s, ref i);
            return name switch
            {
                "sqrt" => Math.Sqrt(argument),
                "abs" => Math.Abs(argument),
                "round" => Math.Round(argument, MidpointRounding.AwayFromZero),
                "floor" => Math.Floor(argument),
                "ceil" => Math.Ceiling(argument),
                "ln" => Math.Log(argument),
                "log" or "log10" => Math.Log10(argument),
                "log2" => Math.Log2(argument),
                "exp" => Math.Exp(argument),
                "sin" => Math.Sin(argument),
                "cos" => Math.Cos(argument),
                "tan" => Math.Tan(argument),
                _ => throw new FormatException($"I don't know \"{name}\".")
            };
        }
        throw new FormatException($"I can't read \"{s[i..]}\".");
    }
}
