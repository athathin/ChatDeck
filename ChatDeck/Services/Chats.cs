using System.IO;
using System.Text.Json;

namespace ChatDeck.Services;

/// <summary>One message: "user" or "assistant", what it says, and for answers the model's thinking and how fast it came.</summary>
internal sealed class Message
{
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
    public string Thinking { get; set; } = "";
    /// <summary>For answers: e.g. "412 tokens · 18.3 tokens/s", or why it failed.</summary>
    public string Note { get; set; } = "";
    public bool Failed { get; set; }
    /// <summary>For answers: how much of the model's context the chat filled with this answer (prompt + answer tokens; 0 = unknown).</summary>
    public int ContextTokens { get; set; }
    /// <summary>For answers: the tools the model used on the way.</summary>
    public List<ToolUse> Tools { get; set; } = [];
    /// <summary>For answers: the Library items recalled for it (their names).</summary>
    public List<string> Recalled { get; set; } = [];
    /// <summary>For questions: the files sent with it.</summary>
    public List<Attachment> Attachments { get; set; } = [];
}

/// <summary>One conversation, kept as chats\&lt;id&gt;.json in the data folder.</summary>
internal sealed class Chat
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Title { get; set; } = "New chat";
    public string Model { get; set; } = "";
    /// <summary>The model named the chat (not its first words, not the user): editing the first message names it again.</summary>
    public bool AutoNamed { get; set; }
    /// <summary>Shown at the top of the list.</summary>
    public bool Pinned { get; set; }
    /// <summary>The folder it's kept in ("" = none).</summary>
    public string Folder { get; set; } = "";
    /// <summary>The preset (instructions) the chat answers with ("" = none).</summary>
    public string Preset { get; set; } = "";
    public DateTime Updated { get; set; } = DateTime.Now;
    public List<Message> Messages { get; set; } = [];
}

/// <summary>What the chat list shows of a chat (its messages stay in its file).</summary>
internal sealed record ChatSummary(string Id, string Title, DateTime Updated, bool Pinned = false, string Folder = "");

/// <summary>A chat that matches a search, and a piece of the text around the first match (null when the title matched).</summary>
internal sealed record SearchHit(ChatSummary Chat, string? Snippet);

/// <summary>
/// The saved chats, each in its own file so one broken file loses one chat. The list (id, title, last change) is read from the files
/// once and then kept in memory: Save, Rename and Delete change it in place.
/// </summary>
internal static class Chats
{
    public static event Action? Changed;

    private static readonly object Gate = new();
    private static (string Dir, Dictionary<string, ChatSummary> List)? _index;
    /// <summary>Each chat's messages as one text, for searching: read from the files on the first search, then kept up to date.</summary>
    private static (string Dir, Dictionary<string, string> Text)? _texts;

    private static string FileOf(string id) => Path.Combine(Paths.Chats, id + ".json");

    /// <summary>Only the list's fields are read from each file.</summary>
    private sealed class Header
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public DateTime Updated { get; set; }
        public bool Pinned { get; set; }
        public string Folder { get; set; } = "";
    }

    /// <summary>The list, read from the files the first time (and again when the data folder moves: tests).</summary>
    private static Dictionary<string, ChatSummary> Index
    {
        get
        {
            var dir = Paths.Chats;
            if (_index is { } i && i.Dir == dir) return i.List;
            var list = new Dictionary<string, ChatSummary>();
            foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
            {
                try
                {
                    if (JsonSerializer.Deserialize<Header>(File.ReadAllText(file)) is { Id.Length: > 0 } h)
                        list[h.Id] = new ChatSummary(h.Id, h.Title, h.Updated, h.Pinned, h.Folder ?? "");
                }
                catch (Exception e) { Log.Write(e, "Read chat " + Path.GetFileName(file)); }
            }
            _index = (dir, list);
            return list;
        }
    }

    /// <summary>The chats, newest first.</summary>
    public static List<ChatSummary> All()
    {
        lock (Gate) return Index.Values.OrderByDescending(c => c.Updated).ToList();
    }

    public static string? TitleOf(string id)
    {
        lock (Gate) return Index.TryGetValue(id, out var c) ? c.Title : null;
    }

    public static Chat? Get(string id)
    {
        try { return File.Exists(FileOf(id)) ? JsonSerializer.Deserialize<Chat>(File.ReadAllText(FileOf(id))) : null; }
        catch (Exception e)
        {
            Log.Write(e, "Read chat " + id);
            return null;
        }
    }

    /// <summary>Saves a chat that has messages (an empty new chat isn't kept).</summary>
    public static void Save(Chat chat)
    {
        if (chat.Messages.Count == 0) return;
        chat.Updated = DateTime.Now;
        Write(chat, "Save chat");
    }

    /// <summary>Changes a saved chat without making it newer (pin, folder, …).</summary>
    public static void Change(string id, Action<Chat> change)
    {
        if (Get(id) is not { } chat) return;
        change(chat);
        Write(chat, "Change chat");
    }

    /// <summary>The folders chats are in, by name.</summary>
    public static List<string> Folders()
    {
        lock (Gate) return Index.Values.Select(c => c.Folder).Where(f => f.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static void Rename(string id, string title, bool byModel = false)
    {
        if (string.IsNullOrWhiteSpace(title) || Get(id) is not { } chat) return;
        chat.Title = title.Trim();
        chat.AutoNamed = byModel;
        Write(chat, "Rename chat");
    }

    public static void Delete(string id)
    {
        try { File.Delete(FileOf(id)); }
        catch (Exception e) { Log.Write(e, "Delete chat"); }
        lock (Gate)
        {
            Index.Remove(id);
            _texts?.Text.Remove(id);
        }
        Changed?.Invoke();
    }

    private static void Write(Chat chat, string what)
    {
        try { Paths.WriteAtomic(FileOf(chat.Id), JsonSerializer.Serialize(chat, Paths.Json)); }
        catch (Exception e) { Log.Write(e, what); }
        lock (Gate)
        {
            Index[chat.Id] = new ChatSummary(chat.Id, chat.Title, chat.Updated, chat.Pinned, chat.Folder);
            if (_texts is { } t && t.Dir == Paths.Chats) t.Text[chat.Id] = TextOf(chat);
        }
        Changed?.Invoke();
    }

    /// <summary>What a search looks through: the questions and answers (not the thinking), one paragraph each.</summary>
    private static string TextOf(Chat chat) => string.Join("\n", chat.Messages.Where(m => !m.Failed).Select(m => string.Join(" ", m.Attachments.Select(a => a.Name).Append(m.Content))));

    /// <summary>
    /// The chats whose title or messages hold every word of <paramref name="query"/> (any case), newest first. The first search reads
    /// every chat's file once; later ones look only in memory.
    /// </summary>
    public static List<SearchHit> Search(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return [];
        List<ChatSummary> chats;
        Dictionary<string, string> texts;
        lock (Gate)
        {
            chats = Index.Values.OrderByDescending(c => c.Updated).ToList();
            if (_texts is not { } t || t.Dir != Paths.Chats) _texts = t = (Paths.Chats, new Dictionary<string, string>());
            texts = t.Text;
        }
        // read the chats not yet in memory (outside the lock: a save meanwhile only adds a newer text)
        var missing = new Dictionary<string, string>();
        lock (Gate) foreach (var c in chats) if (!texts.ContainsKey(c.Id)) missing[c.Id] = "";
        foreach (var id in missing.Keys.ToList()) missing[id] = Get(id) is { } chat ? TextOf(chat) : "";
        var hits = new List<SearchHit>();
        lock (Gate)
        {
            foreach (var (id, text) in missing) texts.TryAdd(id, text);
            foreach (var c in chats)
            {
                var text = texts.GetValueOrDefault(c.Id, "");
                if (!words.All(w => c.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase) || text.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
                    continue;
                var inTitle = words.All(w => c.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase));
                hits.Add(new SearchHit(c, inTitle ? null : Snippet(text, words)));
            }
        }
        return hits;
    }

    /// <summary>One line of <paramref name="text"/> around the first of <paramref name="words"/> found in it (about 90 characters).</summary>
    internal static string? Snippet(string text, string[] words)
    {
        var at = words.Select(w => text.IndexOf(w, StringComparison.CurrentCultureIgnoreCase)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
        if (at < 0) return null;
        var start = Math.Max(0, at - 30);
        if (start > 0 && text.LastIndexOf(' ', at, at - start) is > 0 and var space) start = space + 1;
        var end = Math.Min(text.Length, start + 90);
        var piece = string.Join(' ', text[start..end].Split((char[])['\n', '\r', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
        return (start > 0 ? "…" : "") + piece + (end < text.Length ? "…" : "");
    }

    /// <summary>A chat's title from its first question: the first line, at most 48 characters, cut at a word.</summary>
    public static string TitleFrom(string question)
    {
        var line = question.Trim().Split('\n', 2)[0].Trim();
        if (line.Length == 0) return "New chat";
        if (line.Length <= 48) return line;
        var cut = line[..48];
        var space = cut.LastIndexOf(' ');
        return (space > 20 ? cut[..space] : cut).TrimEnd(',', '.', ';', ':', ' ') + "…";
    }

    /// <summary>"Today", "Yesterday", "Previous 7 days", "Older": the group a chat shows under in the list.</summary>
    public static string Group(DateTime updated, DateTime now) =>
        updated.Date == now.Date ? "Today"
        : updated.Date == now.Date.AddDays(-1) ? "Yesterday"
        : updated.Date > now.Date.AddDays(-7) ? "Previous 7 days"
        : "Older";
}
