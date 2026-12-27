using System.IO;
using System.Text.Json;

namespace ChatDeck.Services;

/// <summary>One thing ChatDeck remembers about the user.</summary>
internal sealed class MemoryItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Text { get; set; } = "";
    public DateTime Added { get; set; } = DateTime.Now;
}

/// <summary>
/// The Memory (user, 2026-12-12, instead of "self-training": models' weights never change): facts and preferences the user shares,
/// saved by the model with the remember tool (on its own or when asked) or on the Memory page, and given to every chat in the system
/// message. memory.json in the data folder.
/// </summary>
internal static class Memory
{
    private static readonly object Gate = new();
    private static (string Path, List<MemoryItem> Items)? _loaded;
    /// <summary>The most facts kept (the chat window is 8K tokens).</summary>
    public const int Max = 80;

    public static event Action? Changed;

    private static string FilePath => Path.Combine(Paths.Data, "memory.json");

    private static List<MemoryItem> Items
    {
        get
        {
            var path = FilePath;
            if (_loaded is { } l && l.Path == path) return l.Items;
            var items = new List<MemoryItem>();
            try { if (File.Exists(path)) items = DeckUpdates.SafeFile.Load(path, f => JsonSerializer.Deserialize<List<MemoryItem>>(File.ReadAllText(f))) ?? []; }
            catch (Exception e) { Log.Write(e, "Memory"); }
            _loaded = (path, items);
            return items;
        }
    }

    public static List<MemoryItem> All() { lock (Gate) return Items.Select(i => new MemoryItem { Id = i.Id, Text = i.Text, Added = i.Added }).ToList(); }

    /// <summary>Adds a fact; says what happened (already known, added, full).</summary>
    public static string Add(string text)
    {
        text = text.Trim().TrimEnd('.').Trim();
        if (text.Length == 0) return "Nothing to remember.";
        if (text.Length > 300) text = text[..300];
        lock (Gate)
        {
            if (Items.Any(i => Same(i.Text, text))) return "Already remembered.";
            if (Items.Count >= Max) return $"The Memory is full ({Max} facts); the user can remove some on the Memory page.";
            Items.Add(new MemoryItem { Text = text });
            Save();
        }
        Changed?.Invoke();
        return "Remembered: " + text;
    }

    public static void Edit(string id, string text)
    {
        lock (Gate)
        {
            if (Items.FirstOrDefault(i => i.Id == id) is not { } item) return;
            item.Text = text.Trim();
            Save();
        }
        Changed?.Invoke();
    }

    public static void Remove(string id)
    {
        lock (Gate) { Items.RemoveAll(i => i.Id == id); Save(); }
        Changed?.Invoke();
    }

    public static void Clear()
    {
        lock (Gate) { Items.Clear(); Save(); }
        Changed?.Invoke();
    }

    /// <summary>Forgets the facts that contain <paramref name="what"/> (any case); says how many went.</summary>
    public static string Forget(string what)
    {
        what = what.Trim();
        int gone;
        lock (Gate)
        {
            gone = what.Length == 0 ? 0 : Items.RemoveAll(i => i.Text.Contains(what, StringComparison.OrdinalIgnoreCase) || Same(i.Text, what));
            if (gone > 0) Save();
        }
        if (gone > 0) Changed?.Invoke();
        return gone == 0 ? "No remembered fact matches that." : $"Forgot {gone} fact{(gone == 1 ? "" : "s")}.";
    }

    /// <summary>What goes into the system message (empty when nothing is remembered).</summary>
    public static string Brief()
    {
        var items = All();
        if (items.Count == 0) return "";
        return "What you remember about the user from earlier chats (use it when it helps; don't list it unless asked):\n" +
               string.Join("\n", items.Select(i => "- " + i.Text));
    }

    /// <summary>The instruction that goes with the remember tool.</summary>
    public const string ToolHint =
        "When the user tells you something lasting about themselves (name, work, likes, plans, how they want answers) or says " +
        "\"remember…\", save it with the remember tool, one short fact at a time, written about the user (\"The user …\"). " +
        "Don't save passing details, things already remembered, or passwords. When they ask you to forget something, use forget. " +
        "Saving is quiet: keep talking to the user as \"you\", and don't ask them for more to remember.";

    private static bool Same(string a, string b) => string.Equals(a.Trim().TrimEnd('.'), b.Trim().TrimEnd('.'), StringComparison.OrdinalIgnoreCase);

    private static void Save()
    {
        try { Paths.WriteAtomic(FilePath, JsonSerializer.Serialize(Items, Paths.Json)); }
        catch (Exception e) { Log.Write(e, "Memory"); }
    }
}
