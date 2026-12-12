using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ChatDeck.Services;

/// <summary>
/// One piece of a streamed answer: some thinking, some answer text, or the end (with its numbers). At the end,
/// <paramref name="PromptTokens"/> is how much of the context the chat took before the answer (the whole prompt).
/// </summary>
internal sealed record Chunk(string Thinking, string Content, bool Done, int? Tokens = null, double? Seconds = null, string? Error = null, int? PromptTokens = null)
{
    /// <summary>Tools the model asks to use (their name and arguments); the answer goes on after their results are sent back.</summary>
    public List<(string Name, JsonObject? Arguments)> ToolCalls { get; init; } = [];
}

/// <summary>A model in memory now: its name and how much of the graphics card it takes (bytes).</summary>
internal sealed record LoadedModel(string Name, long Vram, long Size);

/// <summary>
/// Talks to the local Ollama server (its own /api, not the OpenAI or Anthropic one): lists models, streams chats, makes Code mode's
/// bigger-window copy of a model, and starts Ollama when it isn't running. Nothing here leaves the PC.
/// </summary>
internal static partial class Ollama
{
    /// <summary>The prefix of the bigger-window models ChatDeck makes for Code mode; the chat list hides them.</summary>
    public const string CodePrefix = "chatdeck-code-";
    /// <summary>The chat window's context: room for a long chat that still fits a 6 GB graphics card with an 8B model.</summary>
    public const int ChatContext = 8192;
    /// <summary>How to get a first model, said wherever there's none.</summary>
    public const string PullHint = "Get one on the Models page.";

    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    /// <summary>One /api/show request per model, shared by everyone who asks (a failed one is asked again next time).</summary>
    private static readonly Dictionary<string, Task<string[]>> Capabilities = new(StringComparer.OrdinalIgnoreCase);

    private static string Url(string path) => Store.Current.OllamaUrl.TrimEnd('/') + path;

    /// <summary>Ollama's version, or null when it doesn't answer.</summary>
    public static async Task<string?> VersionAsync(CancellationToken cancel = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var json = JsonNode.Parse(await Http.GetStringAsync(Url("/api/version"), timeout.Token));
            return json?["version"]?.GetValue<string>();
        }
        catch { return null; }
    }

    /// <summary>
    /// Makes sure Ollama answers: starts Ollama's own tray app (or "ollama serve" when there is none) and waits up to 20 s.
    /// </summary>
    public static async Task<bool> EnsureRunningAsync()
    {
        if (await VersionAsync() is not null) return true;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama");
        var app = Path.Combine(folder, "ollama app.exe");
        var cli = Path.Combine(folder, "ollama.exe");
        try
        {
            if (File.Exists(app)) Process.Start(new ProcessStartInfo(app) { UseShellExecute = true });
            else Process.Start(new ProcessStartInfo(File.Exists(cli) ? cli : "ollama", "serve") { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (Exception e)
        {
            Log.Write(e, "Start Ollama");
            return false;
        }
        for (var i = 0; i < 40; i++)
        {
            await Task.Delay(500);
            if (await VersionAsync() is not null) return true;
        }
        return false;
    }

    private const string FlashAttention = "OLLAMA_FLASH_ATTENTION", CacheType = "OLLAMA_KV_CACHE_TYPE";

    /// <summary>
    /// Ollama's memory saving for long chats: flash attention and an 8-bit context cache (about half the memory for the same window,
    /// barely any quality lost). Kept as the Windows user's environment variables, so it holds for every app that uses Ollama.
    /// </summary>
    public static bool SavesMemory =>
        Environment.GetEnvironmentVariable(FlashAttention, EnvironmentVariableTarget.User) == "1" &&
        Environment.GetEnvironmentVariable(CacheType, EnvironmentVariableTarget.User) == "q8_0";

    /// <summary>Turns the memory saving on or off, then restarts Ollama so it takes effect (an answer being written stops).</summary>
    public static async Task<bool> SetSavesMemoryAsync(bool on)
    {
        foreach (var target in new[] { EnvironmentVariableTarget.User, EnvironmentVariableTarget.Process })
        {
            Environment.SetEnvironmentVariable(FlashAttention, on ? "1" : null, target);
            Environment.SetEnvironmentVariable(CacheType, on ? "q8_0" : null, target);
        }
        foreach (var name in new[] { "ollama app", "ollama" })
            foreach (var p in Process.GetProcessesByName(name))
                using (p)
                {
                    try { p.Kill(); p.WaitForExit(5000); }
                    catch (Exception e) { Log.Write(e, "Stop Ollama"); }
                }
        lock (Capabilities) Capabilities.Clear();
        return await EnsureRunningAsync();   // started from ChatDeck, it gets the new values
    }

    /// <summary>The names of the models Ollama has, Code mode's copies included.</summary>
    public static async Task<List<string>> ModelsAsync()
    {
        var json = JsonNode.Parse(await Http.GetStringAsync(Url("/api/tags")));
        return ParseModels(json);
    }

    /// <summary>
    /// The models to chat with: not Code mode's copies, not embedding-only models (nomic-embed-text, … : they can't answer). A model
    /// whose capabilities Ollama can't tell stays in.
    /// </summary>
    public static async Task<List<string>> ChatModelsAsync(IReadOnlyList<string>? all = null)
    {
        var models = (all ?? await ModelsAsync()).Where(m => !m.StartsWith(CodePrefix, StringComparison.OrdinalIgnoreCase)).ToList();
        var capabilities = await Task.WhenAll(models.Select(CapabilitiesAsync));
        return models.Where((_, i) => capabilities[i].Length == 0 || capabilities[i].Contains("completion")).ToList();
    }

    internal static List<string> ParseModels(JsonNode? json) =>
        (json?["models"]?.AsArray() ?? [])
            .Select(m => m?["name"]?.GetValue<string>() ?? "")
            .Where(name => name.Length > 0)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>What a model can do ("thinking", "tools", …), from /api/show; empty when Ollama can't say.</summary>
    public static Task<string[]> CapabilitiesAsync(string model)
    {
        lock (Capabilities)
        {
            if (!Capabilities.TryGetValue(model, out var asked) || (asked.IsCompleted && asked.Result.Length == 0))
                Capabilities[model] = asked = AskCapabilitiesAsync(model);
            return asked;
        }
    }

    private static async Task<string[]> AskCapabilitiesAsync(string model)
    {
        try
        {
            using var answer = await Http.PostAsync(Url("/api/show"), JsonBody(new JsonObject { ["model"] = model }));
            var json = JsonNode.Parse(await answer.Content.ReadAsStringAsync());
            return (json?["capabilities"]?.AsArray() ?? []).Select(c => c?.GetValue<string>() ?? "").ToArray();
        }
        catch { return []; }
    }

    /// <summary>
    /// Streams the answer to a chat: each piece as it comes, then one Done chunk (or one with Error). Cancelling stops the model.
    /// </summary>
    public static async IAsyncEnumerable<Chunk> ChatAsync(string model, IReadOnlyList<Message> messages, bool think,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancel, bool vision = false,
        JsonArray? tools = null, IReadOnlyList<JsonNode>? toolRounds = null)
    {
        var request = BuildChatRequest(model, messages, think, vision, tools, toolRounds);
        HttpResponseMessage? response = null;
        string? error = null;
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, Url("/api/chat")) { Content = JsonBody(request) };
            response = await Http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!response.IsSuccessStatusCode)
                error = await FailureAsync(response, cancel);
        }
        catch (OperationCanceledException) { response?.Dispose(); yield break; }
        catch (HttpRequestException) { error = "Ollama isn't answering. Is it running?"; }

        if (error is not null || response is null)
        {
            response?.Dispose();
            yield return new Chunk("", "", true, Error: error);
            yield break;
        }

        using (response)
        {
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancel));
            while (true)
            {
                string? line;
                try { line = await reader.ReadLineAsync(cancel); }
                catch (OperationCanceledException) { yield break; }
                catch (IOException) { line = null; }
                if (line is null)
                {
                    yield return new Chunk("", "", true, Error: "The answer stopped before it was finished.");
                    yield break;
                }
                if (line.Length == 0) continue;
                var chunk = ParseChunk(line);
                if (chunk is null) continue;
                yield return chunk;
                if (chunk.Done) yield break;
            }
        }
    }

    /// <summary>The chat request: each message with its text files in its text, and its pictures when the model can see.</summary>
    internal static JsonObject BuildChatRequest(string model, IReadOnlyList<Message> messages, bool think, bool vision = false,
        JsonArray? tools = null, IReadOnlyList<JsonNode>? toolRounds = null)
    {
        var list = new JsonArray();
        foreach (var m in messages)
        {
            var message = new JsonObject { ["role"] = m.Role, ["content"] = Attachments.Compose(m) };
            if (vision && Attachments.Images(m) is { Count: > 0 } images)
                message["images"] = new JsonArray(images.Select(i => (JsonNode)JsonValue.Create(i)).ToArray());
            list.Add(message);
        }
        var request = new JsonObject
        {
            ["model"] = model,
            ["messages"] = list,
            ["stream"] = true,
            ["think"] = think,
            ["options"] = new JsonObject { ["num_ctx"] = ChatContext },
            ["keep_alive"] = KeepAlive
        };
        // this answer's tool calls and their results so far, after the messages
        foreach (var node in toolRounds ?? []) list.Add(node.DeepClone());
        if (tools is { Count: > 0 }) request["tools"] = tools.DeepClone();
        return request;
    }

    /// <summary>The assistant's turn that asked for tools, as Ollama wants it sent back.</summary>
    public static JsonObject ToolCallMessage(string content, IEnumerable<(string Name, JsonObject? Arguments)> calls) => new()
    {
        ["role"] = "assistant",
        ["content"] = content,
        ["tool_calls"] = new JsonArray(calls.Select(c => (JsonNode)new JsonObject
        {
            ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments?.DeepClone() ?? new JsonObject() }
        }).ToArray())
    };

    /// <summary>A tool's result, sent back to the model.</summary>
    public static JsonObject ToolResultMessage(string name, string result) => new() { ["role"] = "tool", ["tool_name"] = name, ["content"] = result };

    /// <summary>How long Ollama keeps the model in memory after an answer (the setting; "-1" = until it's freed).</summary>
    private static JsonNode KeepAlive => Store.Current.KeepAlive is "-1" ? JsonValue.Create(-1) : JsonValue.Create(Store.Current.KeepAlive);

    /// <summary>One line of Ollama's streamed answer (null when it isn't one).</summary>
    internal static Chunk? ParseChunk(string line)
    {
        JsonNode? json;
        try { json = JsonNode.Parse(line); }
        catch (JsonException) { return null; }
        if (json is null) return null;
        if (json["error"]?.GetValue<string>() is { } error) return new Chunk("", "", true, Error: error);
        var thinking = json["message"]?["thinking"]?.GetValue<string>() ?? "";
        var content = json["message"]?["content"]?.GetValue<string>() ?? "";
        var done = json["done"]?.GetValue<bool>() ?? false;
        var calls = (json["message"]?["tool_calls"]?.AsArray() ?? [])
            .Select(c => (Name: c?["function"]?["name"]?.GetValue<string>() ?? "", Arguments: c?["function"]?["arguments"] as JsonObject))
            .Where(c => c.Name.Length > 0)
            .Select(c => (c.Name, c.Arguments?.DeepClone() as JsonObject))
            .ToList();
        if (!done) return new Chunk(thinking, content, false) { ToolCalls = calls };
        var tokens = json["eval_count"]?.GetValue<int>();
        var nanos = json["eval_duration"]?.GetValue<long>();
        var prompt = json["prompt_eval_count"]?.GetValue<int>();
        return new Chunk(thinking, content, true, tokens, nanos is > 0 ? nanos / 1e9 : null, PromptTokens: prompt) { ToolCalls = calls };
    }

    /// <summary>The models in memory now (/api/ps); empty when Ollama doesn't answer.</summary>
    public static async Task<List<LoadedModel>> LoadedAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            return ParseLoaded(JsonNode.Parse(await Http.GetStringAsync(Url("/api/ps"), timeout.Token)));
        }
        catch { return []; }
    }

    internal static List<LoadedModel> ParseLoaded(JsonNode? json) =>
        (json?["models"]?.AsArray() ?? [])
            .Select(m => new LoadedModel(m?["name"]?.GetValue<string>() ?? "", m?["size_vram"]?.GetValue<long>() ?? 0, m?["size"]?.GetValue<long>() ?? 0))
            .Where(m => m.Name.Length > 0)
            .ToList();

    /// <summary>Takes a model out of memory now (keep_alive 0), freeing the graphics card.</summary>
    public static async Task UnloadAsync(string model)
    {
        using var answer = await Http.PostAsync(Url("/api/generate"), JsonBody(new JsonObject { ["model"] = model, ["keep_alive"] = 0 }));
        if (!answer.IsSuccessStatusCode) throw new InvalidOperationException(await FailureAsync(answer));
    }

    /// <summary>
    /// A short title for a chat, written by the model from its first question and answer (no thinking; the chat's own context size, so
    /// the loaded model is used as it is, not loaded again). Null when it fails or says nothing usable.
    /// </summary>
    public static async Task<string?> TitleAsync(string model, string question, string answer)
    {
        static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + "…";
        var ask = "Write a short title (3 to 6 words) for a chat that starts like this. Use the language of the question. " +
                  "Don't use the words chat or conversation. Reply with the title only: no quotes, no full stop.\n\nQuestion:\n" + Cut(question, 1500) + "\n\nAnswer:\n" + Cut(answer, 1500);
        try
        {
            return CleanTitle(await AskOnceAsync(model, new JsonObject { ["role"] = "user", ["content"] = ask }, maxTokens: 40));
        }
        catch (Exception e)
        {
            Log.Write(e, "Title");
            return null;
        }
    }

    /// <summary>The model's title made tidy: no thinking, quotes, "Title:", Markdown or full stop; one line, at most 60 characters.</summary>
    internal static string? CleanTitle(string text)
    {
        text = ThinkBlock().Replace(text, "");
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        line = TitleLabel().Replace(line, "");
        line = line.Trim().Trim('"', '\'', '“', '”', '«', '»', '*', '#', '`', ' ').TrimEnd('.', '。').Trim();
        if (line.Length == 0) return null;
        return line.Length <= 60 ? line : Chats.TitleFrom(line);
    }

    [System.Text.RegularExpressions.GeneratedRegex("<think>.*?</think>", System.Text.RegularExpressions.RegexOptions.Singleline)]
    private static partial System.Text.RegularExpressions.Regex ThinkBlock();

    [System.Text.RegularExpressions.GeneratedRegex("^(#+\\s*|\\*\\*)?(title|τίτλος)\\s*:\\s*", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex TitleLabel();

    /// <summary>The model the Library finds things with (by meaning): small (about 270 MB), runs next to a chat model.</summary>
    public const string EmbedModel = "nomic-embed-text";

    /// <summary>Whether Ollama has the Library's model.</summary>
    public static async Task<bool> HasEmbedModelAsync()
    {
        try { return HasEmbedModel(await ModelsAsync()); }
        catch { return false; }
    }

    /// <summary>Whether the Library's model is among <paramref name="models"/> (any tag).</summary>
    public static bool HasEmbedModel(IEnumerable<string> models) =>
        models.Any(m => m.Split(':')[0].Equals(EmbedModel, StringComparison.OrdinalIgnoreCase));

    /// <summary>The texts' meanings as vectors (Ollama returns them at length 1, so a dot product compares them).</summary>
    public static async Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancel = default)
    {
        var request = new JsonObject
        {
            ["model"] = EmbedModel,
            ["input"] = new JsonArray(texts.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
            ["truncate"] = true
        };
        using var answer = await Http.PostAsync(Url("/api/embed"), JsonBody(request), cancel);
        if (!answer.IsSuccessStatusCode) throw new InvalidOperationException(await FailureAsync(answer, cancel));
        var json = JsonNode.Parse(await answer.Content.ReadAsStringAsync(cancel));
        return (json?["embeddings"]?.AsArray() ?? []).Select(e => e!.AsArray().Select(x => x!.GetValue<float>()).ToArray()).ToArray();
    }

    /// <summary>The first chat model that can see pictures, or null.</summary>
    public static async Task<string?> VisionModelAsync(string? prefer = null)
    {
        var models = await ChatModelsAsync();
        if (prefer is not null && models.Contains(prefer, StringComparer.OrdinalIgnoreCase) && (await CapabilitiesAsync(prefer)).Contains("vision")) return prefer;
        foreach (var m in models)
            if ((await CapabilitiesAsync(m)).Contains("vision")) return m;
        return null;
    }

    /// <summary>A few sentences about a picture, written by a model that can see (no thinking; the chat's context size).</summary>
    public static async Task<string> DescribeAsync(string model, string pictureBase64, string name, CancellationToken cancel = default)
    {
        var ask = new JsonObject
        {
            ["role"] = "user",
            ["content"] = $"Describe this picture (\"{name}\") in 3 to 5 sentences: what is in it, any text it shows (word for word), colors and setting. Only the description.",
            ["images"] = new JsonArray(JsonValue.Create(pictureBase64))
        };
        return (await AskOnceAsync(model, ask, cancel: cancel)).Trim();
    }

    /// <summary>
    /// One message to a model and its whole reply (not streamed): no thinking, and the chat's context size and keep-alive, so the model
    /// already in memory is used as it is, not loaded again. Throws when Ollama refuses.
    /// </summary>
    private static async Task<string> AskOnceAsync(string model, JsonObject message, int? maxTokens = null, CancellationToken cancel = default)
    {
        var options = new JsonObject { ["num_ctx"] = ChatContext };
        if (maxTokens is { } max) options["num_predict"] = max;
        var request = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(message),
            ["stream"] = false,
            ["think"] = false,
            ["options"] = options,
            ["keep_alive"] = KeepAlive
        };
        using var answer = await Http.PostAsync(Url("/api/chat"), JsonBody(request), cancel);
        if (!answer.IsSuccessStatusCode) throw new InvalidOperationException(await FailureAsync(answer, cancel));
        var json = JsonNode.Parse(await answer.Content.ReadAsStringAsync(cancel));
        return json?["message"]?["content"]?.GetValue<string>() ?? "";
    }

    /// <summary>Why Ollama refused: its own "error" text, else the status code.</summary>
    private static async Task<string> FailureAsync(HttpResponseMessage response, CancellationToken cancel = default)
    {
        var body = await response.Content.ReadAsStringAsync(cancel);
        string? text;
        try { text = JsonNode.Parse(body)?["error"]?.GetValue<string>(); }
        catch { text = body.Length is > 0 and < 300 ? body : null; }
        return text ?? $"Ollama answered {(int)response.StatusCode}.";
    }

    /// <summary>The name of Code mode's copy of a model with a bigger window, e.g. "chatdeck-code-qwen3-8b-32k".</summary>
    public static string CodeModelName(string model, int context)
    {
        var name = new StringBuilder();
        foreach (var c in model.ToLowerInvariant())
            name.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' ? c : '-');
        return $"{CodePrefix}{name.ToString().Trim('-')}-{context / 1024}k";
    }

    /// <summary>
    /// Makes Code mode's copy of <paramref name="model"/> with a <paramref name="context"/>-token window (shares the model's files: no
    /// download, no extra disk) unless it's there already. Returns its name.
    /// </summary>
    public static async Task<string> EnsureCodeModelAsync(string model, int context)
    {
        var name = CodeModelName(model, context);
        var models = await ModelsAsync();
        if (models.Any(m => m.Equals(name, StringComparison.OrdinalIgnoreCase) || m.Equals(name + ":latest", StringComparison.OrdinalIgnoreCase)))
            return name;
        var request = new JsonObject
        {
            ["model"] = name,
            ["from"] = model,
            ["parameters"] = new JsonObject { ["num_ctx"] = context },
            ["stream"] = false
        };
        using var answer = await Http.PostAsync(Url("/api/create"), JsonBody(request));
        if (!answer.IsSuccessStatusCode)
            throw new InvalidOperationException(await FailureAsync(answer));
        return name;
    }

    private static StringContent JsonBody(JsonNode json) => new(json.ToJsonString(), Encoding.UTF8, "application/json");
}
