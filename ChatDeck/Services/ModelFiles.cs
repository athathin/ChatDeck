using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ChatDeck.Services;

/// <summary>A .gguf model file found on the PC, and the name it would get in Ollama.</summary>
internal sealed record ModelFile(string Path, long Size, string Name);

/// <summary>
/// Looks for .gguf model files where they usually are: Downloads, Desktop, Documents, and the model folders of LM Studio, GPT4All,
/// Jan and Hugging Face. Skips the parts that aren't a model on their own (vision projectors "mmproj", split files after the first).
/// </summary>
internal static partial class ModelFiles
{
    public static IEnumerable<string> Places()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[]
        {
            Path.Combine(home, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(home, ".lmstudio", "models"),
            Path.Combine(home, ".cache", "lm-studio", "models"),
            Path.Combine(home, ".cache", "huggingface", "hub"),
            Path.Combine(local, "nomic.ai", "GPT4All"),
            Path.Combine(home, "jan", "models"),
            Path.Combine(home, "AppData", "Roaming", "Jan", "data", "models")
        }.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists);
    }

    /// <summary>The model files under <paramref name="places"/> (6 folders deep at most), biggest first. Slow on big folders: call off the UI thread.</summary>
    public static List<ModelFile> Find(IEnumerable<string> places, CancellationToken cancel = default)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        var found = new Dictionary<string, ModelFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var place in places)
        {
            foreach (var path in Directory.EnumerateFiles(place, "*.gguf", options))
            {
                cancel.ThrowIfCancellationRequested();
                if (!IsWholeModel(Path.GetFileName(path))) continue;
                try
                {
                    // Hugging Face's cache keeps links to the real files: the real one counts once
                    var info = new FileInfo(path);
                    var real = info.LinkTarget is not null ? info.ResolveLinkTarget(true)?.FullName ?? path : path;
                    var size = new FileInfo(real).Length;
                    if (size < 50L << 20) continue;   // too small for a model
                    found.TryAdd(real, new ModelFile(path, size, NameFor(Path.GetFileName(path))));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return found.Values.OrderByDescending(f => f.Size).ToList();
    }

    /// <summary>False for vision projectors and for the 2nd, 3rd, … part of a split model.</summary>
    internal static bool IsWholeModel(string fileName) =>
        !fileName.Contains("mmproj", StringComparison.OrdinalIgnoreCase)
        && (Split().Match(fileName) is not { Success: true } m || m.Groups[1].Value.TrimStart('0') == "1");

    /// <summary>
    /// The Ollama name for a file: lower case, letters/digits/._- only, the quantization as the tag.
    /// "Qwen3-4B-Instruct-Q4_K_M.gguf" → "qwen3-4b-instruct:q4_k_m".
    /// </summary>
    internal static string NameFor(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        stem = Split().Replace(stem, "");
        var tag = "latest";
        if (Quant().Match(stem) is { Success: true } q)
        {
            tag = q.Groups[1].Value.ToLowerInvariant();
            stem = stem[..q.Index];
        }
        var name = new StringBuilder();
        foreach (var c in stem.ToLowerInvariant())
            name.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '-');
        var clean = Regex.Replace(name.ToString(), "-{2,}", "-").Trim('-', '.', '_');
        return (clean.Length > 0 ? clean : "model") + ":" + tag;
    }

    /// <summary>"-00001-of-00003" in a split model's file name.</summary>
    [GeneratedRegex(@"-(\d{1,5})-of-\d{1,5}", RegexOptions.IgnoreCase)]
    private static partial Regex Split();

    /// <summary>A quantization at the end of the name: Q4_K_M, IQ3_XS, Q8_0, F16, BF16, …</summary>
    [GeneratedRegex(@"[-._]((?:I?Q\d[A-Z0-9_]*)|(?:B?F(?:16|32)))$", RegexOptions.IgnoreCase)]
    private static partial Regex Quant();
}
