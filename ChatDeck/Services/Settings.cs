using System.IO;
using System.Text.Json;

namespace ChatDeck.Services;

/// <summary>ChatDeck's settings (settings.json in the data folder).</summary>
/// <summary>Instructions with a name, picked per chat ("Coder", "Translator", …).</summary>
internal sealed class Preset
{
    public string Name { get; set; } = "";
    public string Instructions { get; set; } = "";
}

internal sealed class Settings
{
    /// <summary>Instructions every chat gets (about the user, how to answer).</summary>
    public string Instructions { get; set; } = "";
    /// <summary>The presets, in the order shown.</summary>
    public List<Preset> Presets { get; set; } =
    [
        new() { Name = "Coder", Instructions = "You are an experienced programmer. Answer with working code first, then a short explanation. Point out bugs and edge cases." },
        new() { Name = "Translator", Instructions = "Translate what the user writes: into English, or into the language they name. Give only the translation, keeping the tone and formatting." },
        new() { Name = "Proofreader", Instructions = "Correct the spelling, grammar and punctuation of what the user writes, in its own language. Give the corrected text, then a short list of what changed." },
        new() { Name = "Brief", Instructions = "Answer as briefly as possible: one or two sentences, no lists unless asked." }
    ];
    /// <summary>Models that can use tools get the calculator, the date and time, and the Library search.</summary>
    public bool Tools { get; set; } = true;
    /// <summary>Models that can use tools may also look at and change this PC (changes are asked first).</summary>
    public bool PcAccess { get; set; } = true;
    /// <summary>Chats get what the Memory keeps, and models that can use tools save new facts to it.</summary>
    public bool Memory { get; set; } = true;
    /// <summary>The speech model for talking instead of typing ("base" or "small").</summary>
    public string VoiceModel { get; set; } = "base";
    /// <summary>Questions look in the Library for what's close in meaning and give it to the model.</summary>
    public bool Recall { get; set; } = true;
    /// <summary>Folders whose files the Library reads.</summary>
    public List<string> LibraryFolders { get; set; } = [];
    /// <summary>Folders kept even while no chat is in them, and the folders folded shut in the list.</summary>
    public List<string> Folders { get; set; } = [];
    public List<string> FoldedFolders { get; set; } = [];
    /// <summary>Where Ollama answers.</summary>
    public string OllamaUrl { get; set; } = "http://localhost:11434";
    /// <summary>The model new chats start with (the last one picked; the first one Ollama lists when it's gone).</summary>
    public string ChatModel { get; set; } = "qwen3:8b";
    /// <summary>Let models that can (qwen3, …) think before answering. Their thinking is shown folded away.</summary>
    public bool Think { get; set; } = true;
    /// <summary>The model Code mode runs Claude Code on.</summary>
    public string CodeModel { get; set; } = "qwen3:8b";
    /// <summary>Code mode's context window in tokens. Claude Code's own instructions take about 20K.</summary>
    public int CodeContext { get; set; } = 32768;
    /// <summary>The left side shows only icons (Ctrl+B or its button).</summary>
    public bool SidebarCollapsed { get; set; }
    /// <summary>How long Ollama keeps a chat model in memory after an answer: "0" (free it at once), "1m", "5m" (Ollama's own), "30m", "-1" (until freed).</summary>
    public string KeepAlive { get; set; } = "5m";
    /// <summary>After the first answer the model names the chat (3 to 6 words) in place of its first words.</summary>
    public bool AutoTitle { get; set; } = true;
    /// <summary>The key combination that opens Quick ask from any app (one of <c>Hotkey.Choices</c>, or "Off").</summary>
    public string QuickKey { get; set; } = "Ctrl+Alt+Space";
    /// <summary>The folder Code mode last opened.</summary>
    public string CodeFolder { get; set; } = "";
}

internal static class Store
{
    private static readonly object Gate = new();
    private static Settings? _current;

    /// <summary>A copy of the settings as they are now.</summary>
    public static Settings Current
    {
        get
        {
            lock (Gate)
            {
                _current ??= Load();
                return Copy(_current);
            }
        }
    }

    public static void Update(Action<Settings> change)
    {
        lock (Gate)
        {
            var s = Copy(_current ??= Load());
            change(s);
            _current = s;
            try { Paths.WriteAtomic(Paths.Settings, JsonSerializer.Serialize(s, Paths.Json)); }
            catch (Exception e) { Log.Write(e, "Settings"); }
        }
    }

    /// <summary>What the model is told first: the user's own instructions, then the preset's (empty when there are none).</summary>
    public static string SystemText(string preset)
    {
        var s = Current;
        var parts = new List<string>();
        if (s.Instructions.Trim() is { Length: > 0 } mine) parts.Add(mine);
        if (preset.Length > 0 && s.Presets.FirstOrDefault(p => p.Name == preset) is { } p && p.Instructions.Trim().Length > 0) parts.Add(p.Instructions.Trim());
        return string.Join("\n\n", parts);
    }

    /// <summary>Forgets the settings read (tests switch the data folder).</summary>
    internal static void Reset() { lock (Gate) _current = null; }

    private static Settings Load()
    {
        try
        {
            if (File.Exists(Paths.Settings))
                return DeckUpdates.SafeFile.Load(Paths.Settings, f => JsonSerializer.Deserialize<Settings>(File.ReadAllText(f))) ?? new Settings();
        }
        catch (Exception e) { Log.Write(e, "Settings"); }
        return new Settings();
    }

    private static Settings Copy(Settings s) => JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(s))!;
}
