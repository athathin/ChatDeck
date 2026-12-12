using System.Diagnostics;
using System.IO;
using System.Text;

namespace ChatDeck.Services;

/// <summary>
/// Code mode: opens Claude Code in a terminal, in a folder, running on a local Ollama model instead of Anthropic's servers. The settings
/// are set only inside that terminal (the user's normal Claude Code is untouched):
/// <list type="bullet">
/// <item>ANTHROPIC_BASE_URL = Ollama (it speaks the Anthropic Messages API), ANTHROPIC_AUTH_TOKEN = any text, no ANTHROPIC_API_KEY;</item>
/// <item>the Haiku/Sonnet/Opus aliases = the same local model, so Claude Code's background requests and /model stay local;</item>
/// <item>CLAUDE_CODE_MAX_CONTEXT_TOKENS = the copy's real window (otherwise Claude Code assumes 1M for an unknown model and never
/// compacts in time);</item>
/// <item>CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC = 1 (no update checks or telemetry).</item>
/// </list>
/// </summary>
internal static class CodeMode
{
    /// <summary>Where Claude Code is: on PATH, or its usual install place. Null when it isn't installed.</summary>
    public static string? FindClaude()
    {
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
        if (File.Exists(local)) return local;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in new[] { "claude.exe", "claude.cmd" })
            {
                try
                {
                    var path = Path.Combine(dir.Trim(), name);
                    if (File.Exists(path)) return path;
                }
                catch (ArgumentException) { }
            }
        }
        return null;
    }

    /// <summary>The PowerShell script the terminal runs.</summary>
    internal static string Script(string claude, string model, int context, string ollamaUrl)
    {
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var s = new StringBuilder();
        s.AppendLine($"$env:ANTHROPIC_BASE_URL = {Q(ollamaUrl.TrimEnd('/'))}");
        s.AppendLine("$env:ANTHROPIC_AUTH_TOKEN = 'ollama'");
        s.AppendLine("Remove-Item Env:ANTHROPIC_API_KEY -ErrorAction SilentlyContinue");
        foreach (var alias in new[] { "HAIKU", "SONNET", "OPUS" })
            s.AppendLine($"$env:ANTHROPIC_DEFAULT_{alias}_MODEL = {Q(model)}");
        s.AppendLine($"$env:CLAUDE_CODE_MAX_CONTEXT_TOKENS = '{context}'");
        s.AppendLine("$env:CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC = '1'");
        s.AppendLine($"$Host.UI.RawUI.WindowTitle = {Q("ChatDeck Code · " + model)}");
        s.AppendLine($"Write-Host {Q($"Claude Code on {model} (local, {context / 1024}K context). The first answer takes a while: the model reads Claude Code's instructions first.")} -ForegroundColor DarkGray");
        s.AppendLine($"& {Q(claude)} --model {Q(model)}");
        return s.ToString();
    }

    /// <summary>The terminal to start: Windows Terminal when there is one, else a PowerShell window. The script goes encoded, so no quoting can break it.</summary>
    internal static ProcessStartInfo StartInfo(string folder, string script, bool windowsTerminal)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var args = $"-NoExit -NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}";
        // "C:\" would end in \" and escape the closing quote
        var dir = folder.EndsWith('\\') ? folder + "." : folder;
        return windowsTerminal
            ? new ProcessStartInfo("wt.exe", $"-d \"{dir}\" powershell.exe {args}") { UseShellExecute = true, WorkingDirectory = folder }
            : new ProcessStartInfo("powershell.exe", args) { UseShellExecute = true, WorkingDirectory = folder };
    }

    /// <summary>Said wherever Code mode can't start because Claude Code is missing.</summary>
    public const string NotInstalled = "Claude Code isn't installed on this PC, so Code mode can't open.";

    private static bool HasWindowsTerminal() =>
        File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe"));

    /// <summary>Opens the terminal. Throws with a message for the user when it can't.</summary>
    public static void Open(string folder, string model, int context)
    {
        var claude = FindClaude() ?? throw new InvalidOperationException(NotInstalled);
        if (!Directory.Exists(folder)) throw new InvalidOperationException("That folder doesn't exist any more.");
        var script = Script(claude, model, context, Store.Current.OllamaUrl);
        try { Process.Start(StartInfo(folder, script, HasWindowsTerminal())); }
        catch (Exception) when (HasWindowsTerminal())
        {
            Process.Start(StartInfo(folder, script, windowsTerminal: false));
        }
    }
}
