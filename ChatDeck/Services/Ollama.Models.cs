using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace ChatDeck.Services;

/// <summary>A model Ollama has, as the Models page shows it: e.g. qwen3:8b · 8.2B · Q4_K_M · 5.2 GB.</summary>
internal sealed record InstalledModel(string Name, long Size, string Family, string Parameters, string Quantization, DateTime Modified);

/// <summary>How far a download or import is: what's happening, and the share done (null while it can't be told).</summary>
internal sealed record Progress(string Status, double? Done);

/// <summary>Managing models: the list with details, downloading (pull), removing, and adding a .gguf file from the PC.</summary>
internal static partial class Ollama
{
    /// <summary>The models with their details, Code mode's copies left out, by name.</summary>
    public static async Task<List<InstalledModel>> InstalledAsync()
    {
        var json = JsonNode.Parse(await Http.GetStringAsync(Url("/api/tags")));
        return ParseInstalled(json);
    }

    internal static List<InstalledModel> ParseInstalled(JsonNode? json) =>
        (json?["models"]?.AsArray() ?? [])
            .Select(m => new InstalledModel(
                m?["name"]?.GetValue<string>() ?? "",
                m?["size"]?.GetValue<long>() ?? 0,
                m?["details"]?["family"]?.GetValue<string>() ?? "",
                m?["details"]?["parameter_size"]?.GetValue<string>() ?? "",
                m?["details"]?["quantization_level"]?.GetValue<string>() ?? "",
                DateTime.TryParse(m?["modified_at"]?.GetValue<string>(), out var t) ? t : default))
            .Where(m => m.Name.Length > 0 && !m.Name.StartsWith(CodePrefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Downloads a model from Ollama's library (needs the internet; e.g. "qwen3:4b"). Reports the share of all its parts done.
    /// Throws with Ollama's own message when it fails (a name that doesn't exist, no connection).
    /// </summary>
    public static async Task PullAsync(string model, IProgress<Progress> progress, CancellationToken cancel)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, Url("/api/pull")) { Content = JsonBody(new JsonObject { ["model"] = model, ["stream"] = true }) };
        using var response = await Http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException(await FailureAsync(response, cancel));
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancel));
        var parts = new Dictionary<string, (long Done, long Total)>();
        while (await reader.ReadLineAsync(cancel) is { } line)
        {
            if (line.Length == 0) continue;
            var json = JsonNode.Parse(line);
            if (json?["error"]?.GetValue<string>() is { } error) throw new InvalidOperationException(error);
            var status = json?["status"]?.GetValue<string>() ?? "";
            if (status == "success")
            {
                progress.Report(new Progress("Done", 1));
                return;
            }
            if (json?["digest"]?.GetValue<string>() is { } digest && json["total"]?.GetValue<long>() is > 0 and var total)
                parts[digest] = (json["completed"]?.GetValue<long>() ?? 0, total);
            progress.Report(PullProgress(status, parts.Values));
        }
        throw new InvalidOperationException("The download stopped before it was finished.");
    }

    internal static Progress PullProgress(string status, IEnumerable<(long Done, long Total)> parts)
    {
        long done = 0, total = 0;
        foreach (var (d, t) in parts) { done += d; total += t; }
        if (total == 0) return new Progress(status.Length > 0 ? char.ToUpper(status[0]) + status[1..] : "Starting…", null);
        return new Progress($"Downloading: {Size(done)} of {Size(total)}", (double)done / total);
    }

    public static async Task DeleteAsync(string model)
    {
        var message = new HttpRequestMessage(HttpMethod.Delete, Url("/api/delete")) { Content = JsonBody(new JsonObject { ["model"] = model }) };
        using var response = await Http.SendAsync(message);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException(await FailureAsync(response));
        lock (Capabilities) Capabilities.Remove(model);
    }

    /// <summary>
    /// Adds a .gguf file as an Ollama model: reads it once for its checksum, hands it to Ollama (which keeps its own copy: the
    /// file takes its size again on disk), then makes the model. Returns the model's name.
    /// </summary>
    public static async Task<string> ImportAsync(string file, string name, IProgress<Progress> progress, CancellationToken cancel)
    {
        var length = new FileInfo(file).Length;

        // 1. the checksum Ollama files it under
        string digest;
        await using (var read = new ProgressStream(File.OpenRead(file), length, share => progress.Report(new Progress($"Reading the file: {share:P0}", share * 0.5))))
            digest = "sha256:" + Convert.ToHexStringLower(await SHA256.HashDataAsync(read, cancel));

        // 2. the file itself (skipped when Ollama has it already)
        using (var head = await Http.SendAsync(new HttpRequestMessage(HttpMethod.Head, Url("/api/blobs/" + digest)), cancel))
        {
            if (!head.IsSuccessStatusCode)
            {
                await using var upload = new ProgressStream(File.OpenRead(file), length, share => progress.Report(new Progress($"Adding it to Ollama: {share:P0}", 0.5 + share * 0.45)));
                using var content = new StreamContent(upload, 1 << 20);
                using var sent = await Http.PostAsync(Url("/api/blobs/" + digest), content, cancel);
                if (!sent.IsSuccessStatusCode) throw new InvalidOperationException(await FailureAsync(sent, cancel));
            }
        }

        // 3. the model
        progress.Report(new Progress("Making the model…", 0.97));
        var request = new JsonObject { ["model"] = name, ["files"] = new JsonObject { [Path.GetFileName(file)] = digest }, ["stream"] = false };
        using var made = await Http.PostAsync(Url("/api/create"), JsonBody(request), cancel);
        if (!made.IsSuccessStatusCode) throw new InvalidOperationException(await FailureAsync(made, cancel));
        progress.Report(new Progress("Done", 1));
        return name;
    }

    /// <summary>"5.2 GB", "830 MB": in 1000s, like Ollama and its library show sizes.</summary>
    public static string Size(long bytes) =>
        bytes >= 1_000_000_000 ? $"{bytes / 1e9:0.0} GB" : $"{Math.Max(1, bytes / 1_000_000)} MB";

    /// <summary>A read-only stream that tells how much of it has been read (at most every 1%).</summary>
    private sealed class ProgressStream(Stream inner, long length, Action<double> report) : Stream
    {
        private long _read;
        private int _lastPercent = -1;

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default) => Count(await inner.ReadAsync(buffer, cancel));
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => Count(await inner.ReadAsync(buffer.AsMemory(offset, count), cancel));

        private int Count(int n)
        {
            _read += n;
            var percent = length > 0 ? (int)(_read * 100 / length) : 100;
            if (percent != _lastPercent) { _lastPercent = percent; report(percent / 100.0); }
            return n;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}
