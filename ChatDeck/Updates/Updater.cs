using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace DeckUpdates;

/// <summary>
/// Keeps a Deck app up to date from its GitHub releases, the same way in every app (the same file is in each of them):
/// <list type="bullet">
/// <item>at start, when "Install updates automatically" is on, the latest release is looked up (4 s at most) and installed
///   when its version differs from the running one, higher or lower (set by the user: the latest release is the one to have);</item>
/// <item>while the app keeps running in the tray it looks again once a day and installs when its window is closed;</item>
/// <item>the new version has to start: one that fails to is replaced by the previous file again and not offered again;</item>
/// <item>after an update the release notes window shows what changed, once (unless turned off).</item>
/// </list>
/// The release file is "&lt;App&gt;-win-x64.exe" with its signature next to it (see Signing.cs). Only github.com is reached.
/// </summary>
public static class Updater
{
    private static string _app = "App";
    private static string _repo = "athathin/App";
    private static string _dataFolder = Path.GetTempPath();
    private static bool _enabled = true;
    private static readonly HttpClient Http = CreateClient();

    /// <summary>The argument a restarted app is given: wait for the process with this id (the old version) to end first.</summary>
    public const string WaitArgument = "--after-update=";

    /// <summary>
    /// Call first thing in Main. <paramref name="enabled"/> false (a test copy with its own data folder) never updates.
    /// Waits for the previous version to close when this start comes from an update.
    /// </summary>
    public static void Init(string appName, string dataFolder, string[] args, bool enabled = true)
    {
        _app = appName;
        _repo = "athathin/" + appName;
        _dataFolder = dataFolder;
        // (DECK_UPDATE_TEST=1 lets a test copy with its own data folder update too, to try updates out)
        _enabled = enabled || Environment.GetEnvironmentVariable("DECK_UPDATE_TEST") == "1";
        Theme.Load(dataFolder);

        if (args.FirstOrDefault(a => a.StartsWith(WaitArgument, StringComparison.Ordinal)) is { } wait &&
            int.TryParse(wait[WaitArgument.Length..], out var pid))
        {
            try { using var old = Process.GetProcessById(pid); old.WaitForExit(20000); }
            catch { /* already gone */ }
        }
    }

    public static string AppName => _app;
    /// <summary>The app's settings and data folder.</summary>
    public static string DataFolder => _dataFolder;
    public static string Repo => _repo;

    // ---------- settings (updates.json in the app's data folder) ----------

    private sealed class Settings
    {
        public bool AutoUpdate { get; set; } = true;
        public bool ShowReleaseNotes { get; set; } = true;
    }

    private static Settings? _settings;
    private static string SettingsPath => Path.Combine(_dataFolder, "updates.json");

    private static Settings Current
    {
        get
        {
            if (_settings is not null) return _settings;
            try { _settings = File.Exists(SettingsPath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) : null; }
            catch { }
            return _settings ??= new Settings();
        }
    }

    private static void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(_dataFolder);
            SafeFile.Write(SettingsPath, JsonSerializer.Serialize(Current));
        }
        catch { }
    }

    /// <summary>Settings › Updates: install new versions by themselves.</summary>
    public static bool AutoUpdate
    {
        get => Current.AutoUpdate;
        set { Current.AutoUpdate = value; SaveSettings(); }
    }

    /// <summary>Show the release notes once after an update ("Don't show again" turns it off).</summary>
    public static bool ShowReleaseNotes
    {
        get => Current.ShowReleaseNotes;
        set { Current.ShowReleaseNotes = value; SaveSettings(); }
    }

    // ---------- versions ----------

    public static Version CurrentVersion { get; } = Normalize(
        (System.Reflection.Assembly.GetEntryAssembly() ?? typeof(Updater).Assembly).GetName().Version ?? new Version(0, 1, 0));

    public static string CurrentVersionText => VersionText(CurrentVersion);

    /// <summary>True when a release tag ("v0.1.0") names another version than <paramref name="current"/>: up or down.</summary>
    public static bool IsUpdate(string? tag, Version current, out Version latest)
    {
        if (Version.TryParse(tag?.TrimStart('v', 'V'), out var parsed))
        {
            latest = Normalize(parsed);
            return latest != Normalize(current);
        }
        latest = new Version(0, 0, 0, 0);
        return false;
    }

    public static string VersionText(Version v) =>
        v.Revision > 0 ? $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}" : $"{v.Major}.{v.Minor}.{v.Build}";

    private static Version Normalize(Version v) =>
        new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));

    private static string AssetName => $"{_app}-win-x64.exe";

    /// <summary>The project's new-issue page ("Report a bug, request a feature, or share a thought").</summary>
    public static string FeedbackUrl => $"https://github.com/{_repo}/issues/new/choose";

    /// <summary>Only a published build in a folder it may write to updates itself (never a Debug build or "dotnet App.dll").</summary>
    public static bool CanUpdate
    {
        get
        {
#if DEBUG
            return false;
#else
            if (!_enabled) return false;
            try
            {
                var exe = Environment.ProcessPath;
                if (exe is null || string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
                    return false;
                var probe = Path.Combine(Path.GetDirectoryName(exe)!, ".update-test-" + Environment.ProcessId);
                File.WriteAllBytes(probe, []);
                File.Delete(probe);
                return true;
            }
            catch { return false; }
#endif
        }
    }

    // ---------- looking for a new version ----------

    public sealed record Update(Version Version, string Url, long Size, string? Sha256, string? Notes, DateTimeOffset? Date, string? Signature = null);

    /// <summary>What a check found: a version to install, or none; <see cref="Failed"/> when GitHub couldn't be asked, <see cref="Unsigned"/>
    /// = a version that is there without the developer's signature: it isn't installed.</summary>
    public sealed record CheckResult(Update? Update, bool Failed, Version? Unsigned = null);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Deck-Updater");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static async Task<CheckResult> CheckAsync(TimeSpan timeout)
    {
        try
        {
            using var cancel = new CancellationTokenSource(timeout);
            using var response = await Http.GetAsync($"https://api.github.com/repos/{_repo}/releases/latest", cancel.Token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return new CheckResult(null, false);   // no release yet
            if (!response.IsSuccessStatusCode) return await CheckWithoutApiAsync(cancel.Token);

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancel.Token), cancellationToken: cancel.Token);
            var root = json.RootElement;
            if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return new CheckResult(null, false);
            if (root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return new CheckResult(null, false);
            if (!IsUpdate(root.GetProperty("tag_name").GetString(), CurrentVersion, out var latest)) return new CheckResult(null, false);
            if (LoadState().SkipVersion == VersionText(latest)) return new CheckResult(null, false);   // it failed to start before

            var notes = root.TryGetProperty("body", out var body) ? body.GetString() : null;
            if (notes is { Length: > 3000 }) notes = notes[..3000] + "…";

            foreach (var asset in root.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != AssetName) continue;
                var url = asset.GetProperty("browser_download_url").GetString();
                if (url is null || !url.StartsWith($"https://github.com/{_repo}/", StringComparison.OrdinalIgnoreCase))
                    return new CheckResult(null, true);   // only ever from the project's own releases
                string? sha = null;
                if (asset.TryGetProperty("digest", out var digest) && digest.GetString() is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    sha = d["sha256:".Length..];
                return await SignedAsync(new Update(latest, url, asset.GetProperty("size").GetInt64(), sha, notes, PublishedDate(root)), cancel.Token);
            }
            return new CheckResult(null, true);
        }
        catch
        {
            return new CheckResult(null, true);
        }
    }

    /// <summary>The update with its signature, when that is the developer's for this app, version and file.</summary>
    private static async Task<CheckResult> SignedAsync(Update update, CancellationToken cancel)
    {
        update = update with { Signature = await SignatureAsync(update.Url, cancel) };
        return IsSigned(update) ? new CheckResult(update, false) : new CheckResult(null, false, update.Version);
    }

    private static bool IsSigned(Update update) =>
        update.Sha256 is { } sha && Signing.IsValid(_app, VersionText(update.Version), AssetName, sha, update.Signature);

    /// <summary>The text of the .sig file next to a release's file; null when it has none. Throws when GitHub can't be reached.</summary>
    internal static async Task<string?> SignatureAsync(string url, CancellationToken cancel)
    {
        using var response = await Http.GetAsync(url + Signing.Extension, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return response.Content.Headers.ContentLength is <= 1024 ? await response.Content.ReadAsStringAsync(cancel) : null;
    }

    /// <summary>The notes and date of the running version's release (Settings › Release notes). Null when they can't be read.</summary>
    public static async Task<(string? Notes, DateTimeOffset? Date)?> FetchNotesAsync(TimeSpan timeout)
    {
        try
        {
            using var cancel = new CancellationTokenSource(timeout);
            using var response = await Http.GetAsync($"https://api.github.com/repos/{_repo}/releases/tags/v{CurrentVersionText}", cancel.Token);
            if (!response.IsSuccessStatusCode)
                return await ChangelogNotesAsync(CurrentVersionText, cancel.Token) is { } notes ? (notes, null) : null;
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancel.Token), cancellationToken: cancel.Token);
            var root = json.RootElement;
            return (root.TryGetProperty("body", out var body) ? body.GetString() : null, PublishedDate(root));
        }
        catch { return null; }
    }

    // ---------- without GitHub's API ----------
    // The API answers 60 questions an hour per PC, for all the Deck apps together (and AppDeck); after that it says 403 until
    // the hour is over. The release pages, downloads and files of github.com have no such limit, so a check goes on there.

    private static readonly HttpClient Pages = CreatePagesClient();

    private static HttpClient CreatePagesClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(1) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Deck-Updater");
        return client;
    }

    /// <summary>
    /// The newest release from github.com/…/releases/latest (it redirects to the release's tag) and its notes from the
    /// project's CHANGELOG.md (the release notes are made from it). The checksum comes from the release page's file list; the
    /// size isn't there, so the download is checked against the one it announces itself.
    /// </summary>
    internal static async Task<CheckResult> CheckWithoutApiAsync(CancellationToken cancel)
    {
        try
        {
            using var response = await Pages.GetAsync($"https://github.com/{_repo}/releases/latest", cancel);
            var location = response.Headers.Location?.ToString() ?? "";
            var at = location.LastIndexOf("/releases/tag/", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return new CheckResult(null, response.StatusCode != System.Net.HttpStatusCode.NotFound);
            var tag = Uri.UnescapeDataString(location[(at + "/releases/tag/".Length)..]);
            if (!IsUpdate(tag, CurrentVersion, out var latest)) return new CheckResult(null, false);
            if (LoadState().SkipVersion == VersionText(latest)) return new CheckResult(null, false);
            var digest = PageDigestAsync(_repo, tag, AssetName, cancel);
            var notes = await ChangelogNotesAsync(VersionText(latest), cancel);
            if (await digest is not { } sha) return new CheckResult(null, true);   // never installed unchecked
            if (notes is { Length: > 3000 }) notes = notes[..3000] + "…";
            return await SignedAsync(new Update(latest, $"https://github.com/{_repo}/releases/download/{Uri.EscapeDataString(tag)}/{AssetName}", 0, sha, notes, null), cancel);
        }
        catch
        {
            return new CheckResult(null, true);
        }
    }

    /// <summary>The SHA-256 GitHub lists for a release's file, from the release page's own file list (no API limit); null when it can't be read.</summary>
    internal static async Task<string?> PageDigestAsync(string repo, string tag, string asset, CancellationToken cancel)
    {
        try { return DigestFrom(await Pages.GetStringAsync($"https://github.com/{repo}/releases/expanded_assets/{Uri.EscapeDataString(tag)}", cancel), asset); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return null; }
    }

    /// <summary>The checksum on the file's own row of that list: the first one after its download link and before the next file's.</summary>
    internal static string? DigestFrom(string page, string asset)
    {
        var row = System.Text.RegularExpressions.Regex.Match(page,
            $@"href=""[^""]*/releases/download/[^""/]+/{System.Text.RegularExpressions.Regex.Escape(asset)}""(?:(?!href="").)*?sha256:([0-9a-fA-F]{{64}})",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        return row.Success ? row.Groups[1].Value : null;
    }

    /// <summary>A version's section of the project's CHANGELOG.md on GitHub; null when it can't be read.</summary>
    private static async Task<string?> ChangelogNotesAsync(string version, CancellationToken cancel)
    {
        try
        {
            var text = (await Pages.GetStringAsync($"https://raw.githubusercontent.com/{_repo}/HEAD/CHANGELOG.md", cancel)).Replace("\r\n", "\n");
            var section = System.Text.RegularExpressions.Regex.Match(text,
                $@"(?ms)^## {System.Text.RegularExpressions.Regex.Escape(version)}\b[^\n]*\n(.*?)(?=^## |\z)");
            return section.Success && section.Groups[1].Value.Trim() is { Length: > 0 } notes ? notes : null;
        }
        catch { return null; }
    }

    private static DateTimeOffset? PublishedDate(JsonElement release) =>
        release.TryGetProperty("published_at", out var at) && at.ValueKind == JsonValueKind.String &&
        DateTimeOffset.TryParse(at.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date : null;

    // ---------- installing ----------

    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Downloads the new version and swaps it in for the running file (renamed to .old). False: nothing changed.</summary>
    public static async Task<bool> InstallAsync(Update update, IProgress<double>? progress)
    {
        var exe = Environment.ProcessPath;
        if (exe is null || !IsSigned(update)) return false;   // only what the developer signed is installed
        var download = exe + ".new";
        var backup = exe + ".old";
        try
        {
            var size = update.Size;
            // a connection that goes quiet gives up: at start the app waits for this, and the client's own timeout ends with the headers
            using var stall = new CancellationTokenSource(StallTimeout);
            using (var response = await Http.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead, stall.Token))
            {
                response.EnsureSuccessStatusCode();
                if (size <= 0) size = response.Content.Headers.ContentLength ?? 0;   // a check without the API doesn't know it
                await using var source = await response.Content.ReadAsStreamAsync(stall.Token);
                await using var target = File.Create(download);
                var buffer = new byte[128 * 1024];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, stall.Token)) > 0)
                {
                    stall.CancelAfter(StallTimeout);
                    await target.WriteAsync(buffer.AsMemory(0, read));
                    done += read;
                    if (size > 0) progress?.Report((double)done / size);
                }
            }

            if (size <= 0 || new FileInfo(download).Length != size) throw new IOException("The download is incomplete.");
            {
                await using var file = File.OpenRead(download);
                if (!Convert.ToHexString(await SHA256.HashDataAsync(file)).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The download doesn't match its checksum.");
            }

            if (File.Exists(backup)) File.Delete(backup);
            File.Move(exe, backup);
            try { File.Move(download, exe); }
            catch { File.Move(backup, exe); throw; }

            SaveState(new State { PendingVersion = VersionText(update.Version), Notes = update.Notes, NotesDate = update.Date });
            return true;
        }
        catch
        {
            try { File.Delete(download); } catch { }
            return false;
        }
    }

    /// <summary>Starts the (new) program with the same arguments; it waits until this one has ended.</summary>
    public static void Restart(IEnumerable<string> args)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        foreach (var arg in args.Where(a => !a.StartsWith(WaitArgument, StringComparison.Ordinal))) info.ArgumentList.Add(arg);
        info.ArgumentList.Add(WaitArgument + Environment.ProcessId);
        Process.Start(info);
    }

    // ---------- the app's start ----------

    private static string[] _args = [];
    private static readonly DispatcherTimer Daily = new() { Interval = TimeSpan.FromHours(24) };
    private static Func<bool>? _isBusy;
    private static Action? _quit;

    /// <summary>
    /// Call at the start of OnStartup, with the rest of the start-up as <paramref name="then"/>. When a new version is there it
    /// is installed (a small progress window shows unless <paramref name="quiet"/>, e.g. started hidden in the tray) and the app
    /// restarts as it; otherwise <paramref name="then"/> runs.
    /// </summary>
    public static async void Start(Application app, string[] args, bool quiet, Action then)
    {
        _args = args;
        Theme.Apply(app);
        if (RollBackIfBroken())
        {
            try { Restart(args); } catch { }
            app.Shutdown();
            return;
        }

        if (AutoUpdate && CanUpdate)
        {
            var mode = app.ShutdownMode;
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var found = await CheckAsync(TimeSpan.FromSeconds(4));
            if (found.Update is { } update)
            {
                var window = quiet ? null : new UpdateWindow(update.Version);
                window?.Show();
                var ok = await InstallAsync(update, window is null ? null : new Progress<double>(window.SetProgress));
                window?.Close();
                if (ok)
                {
                    try { Restart(args); app.Shutdown(); return; }
                    catch { /* the new file is in place; it starts next time */ }
                }
            }
            app.ShutdownMode = mode;
        }

        CleanUp();
        then();
    }

    /// <summary>
    /// Call once the app is up. After 15 s the new version counts as working (the old file goes); its release notes show
    /// once (when on) as soon as the app's window is on screen. Then a look for a new version once a day: it is installed
    /// while no window is open (the app waits in the tray) and <paramref name="isBusy"/> says nothing is going on;
    /// <paramref name="quit"/> is the app's own way to exit (saves, removes the tray icon), called after the new one started.
    /// </summary>
    public static void AfterStart(Window main, Func<bool>? isBusy = null, Action? quit = null) => AfterStart(() => main, isBusy, quit);

    /// <summary>The same, for an app whose window is made only when it is first opened (null until then).</summary>
    public static void AfterStart(Func<Window?> main, Func<bool>? isBusy = null, Action? quit = null)
    {
        _isBusy = isBusy;
        _quit = quit;
        var healthy = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        timer.Tick += (_, _) =>
        {
            if (!healthy)
            {
                healthy = true;
                MarkHealthy();
            }
            if (!ShowReleaseNotes || !HasWhatsNew()) { timer.Stop(); return; }
            if (main() is not { IsVisible: true } window) return;   // wait for the window to be opened
            timer.Stop();
            if (TakeWhatsNew() is { } news) ShowNotes(window, news.Version, news.Date, news.Notes, afterUpdate: true);
        };
        timer.Start();
        if (Application.Current is { } app) app.Exit += (_, e) => { if (main() is not null) Exited(e.ApplicationExitCode); };

        Daily.Tick += async (_, _) =>
        {
            if (!AutoUpdate || !CanUpdate) return;
            if (main() is { IsVisible: true } || _isBusy?.Invoke() == true) { Daily.Interval = TimeSpan.FromHours(1); return; }
            Daily.Interval = TimeSpan.FromHours(24);
            if ((await CheckAsync(TimeSpan.FromSeconds(30))).Update is { } update && main() is not { IsVisible: true } && await InstallAsync(update, null))
            {
                try
                {
                    var args = _args.Contains("--tray", StringComparer.OrdinalIgnoreCase) ? _args : [.. _args, "--tray"];
                    Restart(args);
                    if (_quit is not null) _quit();
                    else Application.Current.Shutdown();
                }
                catch { }
            }
        };
        Daily.Start();
    }

    /// <summary>Starts the just-installed version and ends this one (the app's own exit when it gave one).</summary>
    public static void RestartNow()
    {
        try { Restart(_args); }
        catch { return; }
        if (_quit is not null) _quit();
        else Application.Current.Shutdown();
    }

    /// <summary>Ends the app the way it ends itself (its own exit when it gave one).</summary>
    public static void Quit()
    {
        if (_quit is not null) _quit();
        else Application.Current.Shutdown();
    }

    /// <summary>The release notes window in the app's colors.</summary>
    public static void ShowNotes(Window? owner, string version, DateTimeOffset? date, string? notes, bool afterUpdate)
    {
        var window = new ReleaseNotesWindow(owner, AppPalette(), _app, version, date, notes, FeedbackUrl, afterUpdate);
        window.ShowDialog();
        if (afterUpdate && window.DontShowAgain) ShowReleaseNotes = false;
    }

    /// <summary>The Deck theme's brushes (Bg, Line, Text, Muted, Accent), with the default colors when one is missing.</summary>
    internal static ReleaseNotesWindow.Palette AppPalette()
    {
        Brush R(string key, string fallback) =>
            Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallback));
        return new ReleaseNotesWindow.Palette(R("Bg", "#15161C"), R("Line", "#353948"), R("Text", "#F2F2F7"), R("Muted", "#9A9DB0"),
            R("Line", "#353948"), R("AccentHover", "#8F74FF"), R("Accent", "#7C5CFF"), Brushes.White);
    }

    // ---------- a version that doesn't start is rolled back ----------

    private sealed class State
    {
        public string? PendingVersion { get; set; }
        public int Starts { get; set; }
        public string? NotesFor { get; set; }
        public string? SkipVersion { get; set; }
        public string? Notes { get; set; }
        public DateTimeOffset? NotesDate { get; set; }
    }

    private static string StatePath => Path.Combine(_dataFolder, "update-state.json");

    private static State LoadState()
    {
        try { return File.Exists(StatePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) ?? new State() : new State(); }
        catch { return new State(); }
    }

    private static void SaveState(State state)
    {
        try
        {
            Directory.CreateDirectory(_dataFolder);
            SafeFile.Write(StatePath, JsonSerializer.Serialize(state));
        }
        catch { }
    }

    /// <summary>A just-installed version that was started 3 times without reaching <see cref="MarkHealthy"/> is swapped back.</summary>
    private static bool RollBackIfBroken()
    {
        try
        {
            var state = LoadState();
            if (state.PendingVersion != CurrentVersionText) return false;
            var exe = Environment.ProcessPath;
            var previous = exe + ".old";
            if (state.Starts < 3 || exe is null || !File.Exists(previous))
            {
                state.Starts++;
                SaveState(state);
                return false;
            }
            var bad = exe + ".bad";
            if (File.Exists(bad)) File.Delete(bad);
            File.Move(exe, bad);
            try { File.Move(previous, exe); }
            catch { File.Move(bad, exe); return false; }
            SaveState(new State { SkipVersion = CurrentVersionText });
            return true;
        }
        catch { return false; }
    }

    /// <summary>The app was opened and closed again in the normal way (maybe within the 15 s): this version works.</summary>
    internal static void Exited(int code)
    {
        if (code == 0) MarkHealthy();
    }

    private static void MarkHealthy()
    {
        var state = LoadState();
        if (state.PendingVersion != CurrentVersionText) return;
        SaveState(new State { SkipVersion = state.SkipVersion, Notes = state.Notes, NotesDate = state.NotesDate, NotesFor = CurrentVersionText });
        CleanUp();
    }

    private static bool HasWhatsNew()
    {
        var state = LoadState();
        return state.NotesFor == CurrentVersionText && !string.IsNullOrWhiteSpace(state.Notes);
    }

    private static (string Version, string Notes, DateTimeOffset? Date)? TakeWhatsNew()
    {
        var state = LoadState();
        if (state.NotesFor != CurrentVersionText || string.IsNullOrWhiteSpace(state.Notes)) return null;
        SaveState(new State { SkipVersion = state.SkipVersion });
        return (CurrentVersionText, state.Notes.Trim(), state.NotesDate);
    }

    /// <summary>Removes the files an update leaves (.old once the new version proved itself, .new, .bad), in the background.</summary>
    private static void CleanUp()
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return;
        var unproven = LoadState().PendingVersion == CurrentVersionText;
        _ = Task.Run(async () =>
        {
            for (var attempt = 0; attempt < 30; attempt++)
            {
                var pending = false;
                foreach (var leftover in unproven ? new[] { exe + ".new", exe + ".bad" } : [exe + ".old", exe + ".new", exe + ".bad"])
                {
                    try { if (File.Exists(leftover)) File.Delete(leftover); }
                    catch { pending = true; }
                }
                if (!pending) return;
                await Task.Delay(1000);
            }
        });
    }

    /// <summary>The small window shown while a new version downloads.</summary>
    private sealed class UpdateWindow : Window
    {
        private readonly ProgressBar _bar;
        private readonly TextBlock _status;

        public UpdateWindow(Version version)
        {
            var p = AppPalette();
            Title = _app;
            Width = 420;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            _status = new TextBlock { Text = "0%", Foreground = p.TextMuted, FontSize = 13, Margin = new Thickness(0, 8, 0, 0) };
            _bar = new ProgressBar
            {
                Height = 6, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 18, 0, 0),
                Foreground = p.Accent, Background = p.Line, BorderThickness = new Thickness(0)
            };
            Content = new Border
            {
                Background = p.Background, BorderBrush = p.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(28, 24, 28, 20),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = $"Updating {_app}…", Foreground = p.Text, FontSize = 20, FontWeight = FontWeights.SemiBold },
                        new TextBlock { Text = $"Version {VersionText(version)}", Foreground = p.TextMuted, FontSize = 14, Margin = new Thickness(0, 4, 0, 0) },
                        _bar,
                        _status
                    }
                }
            };
        }

        public void SetProgress(double fraction)
        {
            _bar.Value = fraction;
            _status.Text = fraction >= 1 ? "Installing…" : $"{fraction:P0}";
        }
    }
}
