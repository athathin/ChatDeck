using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace ChatDeck.Services;

/// <summary>One piece of a Library item, with its meaning as a vector (kept as base64 in the file).</summary>
internal sealed class LibraryPart
{
    public string Text { get; set; } = "";
    public string Vector { get; set; } = "";

    [JsonIgnore] private float[]? _values;
    [JsonIgnore]
    public float[] Values
    {
        get
        {
            if (_values is null)
            {
                var bytes = Convert.FromBase64String(Vector);
                _values = new float[bytes.Length / 4];
                Buffer.BlockCopy(bytes, 0, _values, 0, bytes.Length);
            }
            return _values;
        }
        set
        {
            _values = value;
            var bytes = new byte[value.Length * 4];
            Buffer.BlockCopy(value, 0, bytes, 0, bytes.Length);
            Vector = Convert.ToBase64String(bytes);
        }
    }
}

/// <summary>
/// Something the Library keeps: a text (a file sent in a chat, or one in a Library folder) or a picture (with a description written by
/// a model that can see). Found again by meaning in later chats.
/// </summary>
internal sealed class LibraryItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    /// <summary>"text" or "picture".</summary>
    public string Kind { get; set; } = "text";
    /// <summary>The chat it was sent in ("" for folder files).</summary>
    public string ChatId { get; set; } = "";
    public string ChatTitle { get; set; } = "";
    /// <summary>For folder files: the file's path and when it last changed.</summary>
    public string Path { get; set; } = "";
    public DateTime Modified { get; set; }
    /// <summary>Pictures: the file in files\, and what it shows ("" while no model that can see has looked at it yet).</summary>
    public string File { get; set; } = "";
    public string Caption { get; set; } = "";
    /// <summary>What it is, to know it again (a text's or picture file's hash).</summary>
    public string Key { get; set; } = "";
    public DateTime Added { get; set; } = DateTime.Now;
    public List<LibraryPart> Parts { get; set; } = [];

    public bool IsPicture => Kind == "picture";
    [JsonIgnore] public string Where => ChatTitle.Length > 0 ? $"from the chat \"{ChatTitle}\"" : Path.Length > 0 ? "from " + System.IO.Path.GetDirectoryName(Path) : "";
}

/// <summary>A Library piece found for a question, and how close it is in meaning (0–1).</summary>
internal sealed record LibraryHit(LibraryItem Item, LibraryPart Part, double Score);

/// <summary>
/// The Library: files and pictures sent in chats, and the files in folders the user adds, kept with their meaning (embeddings from
/// <see cref="Ollama.EmbedModel"/>) so later questions can recall them. One worker adds things in order, waiting while an answer is
/// being written. Kept in library.json in the data folder.
/// </summary>
internal static partial class Library
{
    /// <summary>How close a piece must be to a question to be recalled (nomic-embed-text: related ≈ 0.6–0.8, unrelated &lt; 0.5).</summary>
    public const double RecallScore = 0.62;
    private const int PartSize = 1000, Overlap = 150, MaxFileText = 200_000, MaxFolderFiles = 3000;
    private static readonly HashSet<string> FolderTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".pdf", ".docx", ".csv", ".json", ".xml", ".html", ".log", ".cs", ".py", ".js", ".ts", ".ps1", ".sql", ".java", ".c", ".cpp", ".h", ".go", ".rs", ".yaml", ".yml", ".ini",
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp"
    };

    private static readonly object Gate = new();
    private static (string Dir, List<LibraryItem> Items)? _loaded;
    private static readonly Channel<Func<CancellationToken, Task>> Jobs = Channel.CreateUnbounded<Func<CancellationToken, Task>>();
    private static Task? _worker;
    private static int _queued;

    /// <summary>Something was added or removed, or the worker's state changed.</summary>
    public static event Action? Changed;
    /// <summary>While this says true (an answer is being written), the worker waits.</summary>
    public static Func<bool> Busy { get; set; } = () => false;
    /// <summary>What the worker is doing now ("" when idle).</summary>
    public static string Doing { get; private set; } = "";
    public static int Queued => _queued;

    private static string FilePath => System.IO.Path.Combine(Paths.Data, "library.json");

    private static List<LibraryItem> Items
    {
        get
        {
            var dir = Paths.Data;
            if (_loaded is { } l && l.Dir == dir) return l.Items;
            var items = new List<LibraryItem>();
            try
            {
                if (System.IO.File.Exists(FilePath)) items = DeckUpdates.SafeFile.Load(FilePath, f => JsonSerializer.Deserialize<List<LibraryItem>>(System.IO.File.ReadAllText(f))) ?? [];
            }
            catch (Exception e) { Log.Write(e, "Read library"); }
            _loaded = (dir, items);
            return items;
        }
    }

    public static List<LibraryItem> All()
    {
        lock (Gate) return Items.OrderByDescending(i => i.Added).ToList();
    }

    private static void Save()
    {
        string json;
        lock (Gate) json = JsonSerializer.Serialize(Items);
        try { Paths.WriteAtomic(FilePath, json); }
        catch (Exception e) { Log.Write(e, "Save library"); }
        Changed?.Invoke();
    }

    public static void Remove(string id)
    {
        lock (Gate) Items.RemoveAll(i => i.Id == id);
        Save();
    }

    /// <summary>Forgets what was read (tests switch the data folder).</summary>
    internal static void Reset() { lock (Gate) _loaded = null; }

    // ---------- the worker ----------

    private static void Enqueue(string what, Func<CancellationToken, Task> job)
    {
        Interlocked.Increment(ref _queued);
        Jobs.Writer.TryWrite(async cancel =>
        {
            Doing = what;
            Changed?.Invoke();
            try { await job(cancel); }
            catch (Exception e) { Log.Write(e, "Library: " + what); }
            finally
            {
                Interlocked.Decrement(ref _queued);
                Doing = "";
                Changed?.Invoke();
            }
        });
        _worker ??= Task.Run(WorkAsync);
    }

    private static async Task WorkAsync()
    {
        await foreach (var job in Jobs.Reader.ReadAllAsync())
        {
            while (Busy()) await Task.Delay(1000);
            await job(CancellationToken.None);
        }
    }

    /// <summary>Waits until everything asked for so far is done (tests).</summary>
    internal static async Task IdleAsync()
    {
        while (_queued > 0) await Task.Delay(50);
    }

    // ---------- adding ----------

    /// <summary>Keeps the files and pictures of a message sent in a chat (each once: the same text or picture again is skipped).</summary>
    public static void AddFrom(Chat chat, Message message, string? model)
    {
        foreach (var a in message.Attachments)
        {
            var attachment = a;
            Enqueue("Adding " + a.Name, async cancel =>
            {
                if (!await Ollama.HasEmbedModelAsync()) return;
                if (attachment.IsImage) await AddPictureAsync(attachment.Name, attachment.File, chat, "", default, model, cancel);
                else await AddTextAsync(attachment.Name, attachment.Text, chat, "", default, cancel);
            });
        }
    }

    /// <summary>Adds what the chats sent before the Library existed (once each; quick when there's nothing new).</summary>
    public static void CatchUp()
    {
        Enqueue("Looking through past chats", async cancel =>
        {
            if (!await Ollama.HasEmbedModelAsync()) return;
            HashSet<string> known;
            lock (Gate) known = Items.Select(i => i.Key).ToHashSet();
            foreach (var summary in Chats.All())
            {
                if (Chats.Get(summary.Id) is not { } chat) continue;
                foreach (var a in chat.Messages.SelectMany(m => m.Attachments))
                {
                    if (known.Contains(KeyOf(a))) continue;
                    known.Add(KeyOf(a));
                    if (a.IsImage) await AddPictureAsync(a.Name, a.File, chat, "", default, null, cancel);
                    else await AddTextAsync(a.Name, a.Text, chat, "", default, cancel);
                }
            }
            await DescribePicturesAsync(cancel);
        });
    }

    private static string KeyOf(Attachment a) => a.IsImage ? a.File : Hash(a.Text);

    private static string Hash(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16];

    private static bool Has(string key)
    {
        lock (Gate) return Items.Any(i => i.Key == key);
    }

    private static async Task AddTextAsync(string name, string text, Chat? chat, string path, DateTime modified, CancellationToken cancel)
    {
        var key = Hash(text);
        if (Has(key)) return;
        if (text.Length > MaxFileText) text = text[..MaxFileText];
        var pieces = Split(text);
        var item = new LibraryItem { Name = name, Kind = "text", ChatId = chat?.Id ?? "", ChatTitle = chat?.Title ?? "", Path = path, Modified = modified, Key = key };
        for (var i = 0; i < pieces.Count; i += 16)
        {
            var batch = pieces.Skip(i).Take(16).ToList();
            var vectors = await Ollama.EmbedAsync(batch.Select(p => $"search_document: {name}\n{p}").ToList(), cancel);
            for (var j = 0; j < batch.Count; j++) item.Parts.Add(new LibraryPart { Text = batch[j], Values = vectors[j] });
        }
        lock (Gate) Items.Add(item);
        Save();
    }

    private static async Task AddPictureAsync(string name, string file, Chat? chat, string path, DateTime modified, string? model, CancellationToken cancel)
    {
        if (Has(file)) return;
        var item = new LibraryItem { Name = name, Kind = "picture", ChatId = chat?.Id ?? "", ChatTitle = chat?.Title ?? "", Path = path, Modified = modified, File = file, Key = file };
        await DescribeAsync(item, model, cancel);
        lock (Gate) Items.Add(item);
        Save();
    }

    /// <summary>Has a model that can see describe the picture (when there is one), then keeps the description's meaning.</summary>
    private static async Task DescribeAsync(LibraryItem item, string? model, CancellationToken cancel)
    {
        var picture = System.IO.Path.Combine(Paths.Files, item.File);
        if (item.Caption.Length == 0 && System.IO.File.Exists(picture) && await Ollama.VisionModelAsync(model) is { } vision)
        {
            try { item.Caption = await Ollama.DescribeAsync(vision, Convert.ToBase64String(await System.IO.File.ReadAllBytesAsync(picture, cancel)), item.Name, cancel); }
            catch (Exception e) { Log.Write(e, "Describe " + item.Name); }
        }
        var text = item.Caption.Length > 0 ? $"Picture \"{item.Name}\": {item.Caption}" : $"Picture \"{item.Name}\"";
        var vector = (await Ollama.EmbedAsync([$"search_document: {text}"], cancel))[0];
        item.Parts = [new LibraryPart { Text = text, Values = vector }];
    }

    /// <summary>Describes the pictures kept before there was a model that could see them.</summary>
    private static async Task DescribePicturesAsync(CancellationToken cancel)
    {
        List<LibraryItem> waiting;
        lock (Gate) waiting = Items.Where(i => i.IsPicture && i.Caption.Length == 0).ToList();
        if (waiting.Count == 0 || await Ollama.VisionModelAsync() is null) return;
        foreach (var item in waiting)
        {
            while (Busy()) await Task.Delay(1000, cancel);
            await DescribeAsync(item, null, cancel);
            Save();
        }
    }

    /// <summary>Pieces of about <see cref="PartSize"/> characters, cut at paragraph or line ends where it can, overlapping a little.</summary>
    internal static List<string> Split(string text)
    {
        var parts = new List<string>();
        var start = 0;
        while (start < text.Length)
        {
            var end = Math.Min(text.Length, start + PartSize);
            if (end < text.Length)
            {
                var paragraph = text.LastIndexOf("\n\n", end, end - start, StringComparison.Ordinal);
                var line = text.LastIndexOf('\n', end - 1, end - start);
                if (paragraph > start + PartSize / 2) end = paragraph;
                else if (line > start + PartSize / 2) end = line;
            }
            var piece = text[start..end].Trim();
            if (piece.Length > 0) parts.Add(piece);
            if (end >= text.Length) break;
            start = Math.Max(start + 1, end - Overlap);
        }
        return parts;
    }

    // ---------- folders ----------

    /// <summary>Whether a file is inside a folder (or its folders): C:\Docs holds C:\Docs\a.txt, not C:\Docs2\a.txt.</summary>
    internal static bool InFolder(string path, string folder) =>
        path.Length > 0 && path.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(folder) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads a folder's files (and its folders'): new and changed ones are added, removed ones dropped.</summary>
    public static void ScanFolder(string folder)
    {
        Enqueue("Reading " + System.IO.Path.GetFileName(folder.TrimEnd('\\')), async cancel =>
        {
            if (!await Ollama.HasEmbedModelAsync() || !Directory.Exists(folder)) return;
            var files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Where(f => FolderTypes.Contains(System.IO.Path.GetExtension(f)))
                .Take(MaxFolderFiles)
                .ToList();
            var present = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
            lock (Gate) Items.RemoveAll(i => InFolder(i.Path, folder) && !present.Contains(i.Path));
            foreach (var path in files)
            {
                while (Busy()) await Task.Delay(1000, cancel);
                var modified = System.IO.File.GetLastWriteTime(path);
                LibraryItem? known;
                lock (Gate) known = Items.FirstOrDefault(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (known is not null && known.Modified == modified) continue;
                if (known is not null) lock (Gate) Items.Remove(known);
                Doing = "Reading " + System.IO.Path.GetFileName(path);
                Changed?.Invoke();
                try
                {
                    var a = await Task.Run(() => Attachments.Read(path), cancel);
                    if (a.IsImage) await AddPictureAsync(a.Name, a.File, null, path, modified, null, cancel);
                    else await AddTextAsync(a.Name, a.Text, null, path, modified, cancel);
                }
                catch (InvalidDataException) { }   // not readable: skipped
                catch (Exception e) { Log.Write(e, "Library file " + path); }
            }
            Save();
        });
    }

    /// <summary>Drops a folder's files from the Library.</summary>
    public static void RemoveFolder(string folder)
    {
        lock (Gate) Items.RemoveAll(i => InFolder(i.Path, folder));
        Save();
    }

    // ---------- recalling ----------

    /// <summary>
    /// The pieces closest in meaning to <paramref name="question"/> (at most <paramref name="max"/>, one per item, at least
    /// <see cref="RecallScore"/> close), leaving out what came from <paramref name="exceptChat"/> (it's in that chat already).
    /// </summary>
    public static async Task<List<LibraryHit>> RecallAsync(string question, string? exceptChat, int max = 4, CancellationToken cancel = default)
    {
        List<LibraryItem> items;
        lock (Gate) items = Items.Where(i => i.Parts.Count > 0 && (exceptChat is null || i.ChatId != exceptChat)).ToList();
        if (items.Count == 0 || question.Trim().Length == 0) return [];
        var queries = await Ollama.EmbedAsync(Queries(question).Select(q => $"search_query: {q}").ToList(), cancel);
        return Best(items, queries, max);
    }

    /// <summary>
    /// The question, and when it asks several things its parts too (sentences, and clauses joined by "and"): a question about two
    /// things is close to neither as a whole.
    /// </summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=[.?!;])\s+|\n+|,?\s+and\s+(?=(what|which|who|where|when|why|how|is|are|was|were|do|does|did|can|could|tell|show|give)\b)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex QuestionParts();

    internal static List<string> Queries(string question)
    {
        var list = new List<string> { question.Trim() };
        var parts = QuestionParts().Split(question)
            .Select(p => p.Trim().TrimEnd(',', ';'))
            .Where(p => p.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 3)
            .Distinct()
            .ToList();
        if (parts.Count > 1) list.AddRange(parts.Take(6));
        return list;
    }

    internal static List<LibraryHit> Best(IEnumerable<LibraryItem> items, float[] query, int max) => Best(items, [query], max);

    internal static List<LibraryHit> Best(IEnumerable<LibraryItem> items, IReadOnlyList<float[]> queries, int max) =>
        items.Select(i => i.Parts.Select(p => new LibraryHit(i, p, queries.Max(q => Dot(p.Values, q)))).MaxBy(h => h.Score)!)
            .Where(h => h.Score >= RecallScore)
            .OrderByDescending(h => h.Score)
            .Take(max)
            .ToList();

    private static double Dot(float[] a, float[] b)
    {
        double sum = 0;
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++) sum += a[i] * b[i];
        return sum;
    }

    /// <summary>What the model is told about the recalled pieces (in its system message).</summary>
    internal static string Brief(IReadOnlyList<LibraryHit> hits)
    {
        var text = new System.Text.StringBuilder("From the user's Library (files and pictures from earlier chats and their folders), these may help with the question. " +
                                                  "Use them only if they're relevant, and say which ones you used.\n");
        for (var i = 0; i < hits.Count; i++)
        {
            var h = hits[i];
            text.Append($"\n[{i + 1}] {(h.Item.IsPicture ? "Picture" : "File")} \"{h.Item.Name}\"{(h.Item.Where.Length > 0 ? " " + h.Item.Where : "")}, {h.Item.Added:d MMM yyyy}:\n");
            text.Append(h.Item.IsPicture ? (h.Item.Caption.Length > 0 ? h.Item.Caption : "(not described yet)") : h.Part.Text).Append('\n');
        }
        return text.ToString();
    }
}
