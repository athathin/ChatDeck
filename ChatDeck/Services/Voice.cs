using System.IO;
using NAudio.Wave;
using Whisper.net;
using Whisper.net.Ggml;

namespace ChatDeck.Services;

/// <summary>
/// Talking instead of typing: records the microphone and turns it into text with Whisper, on this PC (Whisper.net, on the processor, so
/// the graphics card stays free for the chat model). The speech model is downloaded once into the data folder's voice\ folder.
/// </summary>
internal static partial class Voice
{
    /// <summary>The speech models offered: the setting's value, what's shown, and Whisper's type.</summary>
    public static readonly (string Value, string Label, GgmlType Type)[] Models =
    [
        ("base", "Base: 148 MB, quick", GgmlType.Base),
        ("small", "Small: 488 MB, better with accents and other languages", GgmlType.Small)
    ];

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (string Path, WhisperFactory Factory)? _factory;

    private static string Folder
    {
        get
        {
            var dir = Path.Combine(Paths.Data, "voice");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string ModelPath(string value) => Path.Combine(Folder, $"ggml-{value}.bin");

    public static string CurrentModel => Models.Any(m => m.Value == Store.Current.VoiceModel) ? Store.Current.VoiceModel : "base";

    public static bool HasModel(string? value = null) => File.Exists(ModelPath(value ?? CurrentModel));

    /// <summary>Downloads a speech model (once), reporting the megabytes so far. A cancelled or failed download leaves nothing behind.</summary>
    public static async Task DownloadAsync(string value, IProgress<double> megabytes, CancellationToken cancel)
    {
        var type = Models.First(m => m.Value == value).Type;
        var path = ModelPath(value);
        var part = path + ".part";
        try
        {
            await using (var source = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(type, QuantizationType.NoQuantization, cancel))
            await using (var target = File.Create(part))
            {
                var buffer = new byte[1 << 16];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancel)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                    total += read;
                    megabytes.Report(total / 1e6);
                }
            }
            File.Move(part, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(part); } catch { }
        }
    }

    public static void Remove(string value)
    {
        Gate.Wait();
        try
        {
            if (_factory is { } f && f.Path == ModelPath(value))
            {
                f.Factory.Dispose();
                _factory = null;
            }
        }
        finally { Gate.Release(); }
        try { File.Delete(ModelPath(value)); } catch (Exception e) { Log.Write(e, "Remove voice model"); }
    }

    /// <summary>Turns 16 kHz mono samples into text (the language is detected). Empty when nothing was said.</summary>
    public static async Task<string> TranscribeAsync(float[] samples, CancellationToken cancel = default)
    {
        await Gate.WaitAsync(cancel);
        try
        {
            var path = ModelPath(CurrentModel);
            if (_factory is not { } f || f.Path != path)
            {
                _factory?.Factory.Dispose();
                _factory = (path, WhisperFactory.FromPath(path));
            }
            await using var processor = _factory.Value.Factory.CreateBuilder().WithLanguage("auto").Build();
            var text = new System.Text.StringBuilder();
            await foreach (var segment in processor.ProcessAsync(samples, cancel)) text.Append(segment.Text);
            return Clean(text.ToString());
        }
        finally { Gate.Release(); }
    }

    /// <summary>Whisper's text made tidy: one space between words, and its "nothing heard" markers ([BLANK_AUDIO], (silence), …) dropped.</summary>
    internal static string Clean(string text)
    {
        text = NothingHeard().Replace(text, "");
        return Spaces().Replace(text, " ").Trim();
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\[[^\]]*\]|\((?:silence|music|inaudible|blank[^)]*)\)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex NothingHeard();

    [System.Text.RegularExpressions.GeneratedRegex(@"\s+")]
    private static partial System.Text.RegularExpressions.Regex Spaces();

    /// <summary>16-bit little-endian samples as Whisper's floats (-1 to 1).</summary>
    internal static float[] ToFloats(byte[] pcm)
    {
        var samples = new float[pcm.Length / 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;
        return samples;
    }

    /// <summary>One recording from the default microphone, 16 kHz mono (what Whisper wants), with the loudness as it comes in.</summary>
    internal sealed class Recording : IDisposable
    {
        private readonly WaveIn _input = new() { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 50 };
        private readonly MemoryStream _sound = new();
        private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The loudest moment of the last bit heard (0–1), for the button's level.</summary>
        public event Action<double>? Level;
        public TimeSpan Length => TimeSpan.FromSeconds(_sound.Length / 32000.0);

        /// <summary>Starts listening. Throws when there's no microphone.</summary>
        public Recording()
        {
            if (WaveIn.DeviceCount == 0) throw new InvalidOperationException("No microphone was found.");
            _input.DataAvailable += (_, e) =>
            {
                lock (_sound) _sound.Write(e.Buffer, 0, e.BytesRecorded);
                var peak = 0;
                for (var i = 0; i + 1 < e.BytesRecorded; i += 2) peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(e.Buffer, i)));
                Level?.Invoke(peak / 32768.0);
            };
            _input.RecordingStopped += (_, _) => _stopped.TrySetResult();
            _input.StartRecording();
        }

        /// <summary>Stops listening and gives what was heard as Whisper's samples.</summary>
        public async Task<float[]> StopAsync()
        {
            _input.StopRecording();
            await Task.WhenAny(_stopped.Task, Task.Delay(2000));
            lock (_sound) return ToFloats(_sound.ToArray());
        }

        public void Dispose()
        {
            _input.Dispose();
            _sound.Dispose();
        }
    }
}
