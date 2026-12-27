using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using ChatDeck.Services;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

using DeckUpdates;

namespace ChatDeck;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (FolderWindow.Asked(args)) return 0;
        Updater.Init("ChatDeck", Paths.Data, args, enabled: Environment.GetEnvironmentVariable("CHATDECK_DATA") is not { Length: > 0 });

        if (args.Contains("--quit", StringComparer.OrdinalIgnoreCase)) { QuitRunning(); return 0; }
        // a check that speech-to-text works in this build: "ChatDeck.exe --transcribe in.wav out.txt" (16 kHz mono 16-bit WAV)
        if (args.Length == 3 && args[0] == "--transcribe") return TranscribeFile(args[1], args[2]);

        var asked = Asked.Is(args);   // "--ask <question>"
        if (asked) Asked.Leave(args);

        // one ChatDeck per Windows user and data folder: a second start only brings the first one's window up
        // (a test copy with its own CHATDECK_DATA runs next to the user's)
        var key = Environment.GetEnvironmentVariable("CHATDECK_DATA") is { Length: > 0 } data
            ? "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data.ToLowerInvariant())))[..12]
            : "";
        using var mutex = new Mutex(false, @"Local\ChatDeck-SingleInstance" + key);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ChatDeck-Show" + key);
        bool first;
        try { first = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { first = true; }
        if (!first)
        {
            if (!asked) show.Set();
            return 0;
        }
        try
        {
            new App(startHidden: asked || args.Contains("--tray", StringComparer.OrdinalIgnoreCase), show).Run();
        }
        finally { mutex.ReleaseMutex(); }
        return 0;
    }

    private static int TranscribeFile(string wav, string output)
    {
        try
        {
            using var reader = new NAudio.Wave.WaveFileReader(wav);
            if (reader.WaveFormat.SampleRate != 16000 || reader.WaveFormat.Channels != 1 || reader.WaveFormat.BitsPerSample != 16)
                throw new InvalidDataException("The WAV must be 16 kHz mono 16-bit.");
            var bytes = new byte[reader.Length];
            reader.ReadExactly(bytes);
            File.WriteAllText(output, Voice.TranscribeAsync(Voice.ToFloats(bytes)).GetAwaiter().GetResult());
            return 0;
        }
        catch (Exception e)
        {
            File.WriteAllText(output, "ERROR " + e);
            return 1;
        }
    }

    /// <summary>"ChatDeck.exe --quit": asks the running ChatDeck to exit and waits up to 15 s for it to be gone.</summary>
    private static void QuitRunning()
    {
        var me = Environment.ProcessId;
        bool Running() => Process.GetProcessesByName("ChatDeck").Any(p => p.Id != me);
        if (!Running()) return;
        File.WriteAllText(Paths.QuitRequest, DateTime.UtcNow.ToString("O"));
        var until = DateTime.UtcNow.AddSeconds(15);
        while (Running() && DateTime.UtcNow < until) Thread.Sleep(200);
        try { File.Delete(Paths.QuitRequest); } catch { }
    }
}

/// <summary>ChatDeck: a tray app for chatting with local AI models through Ollama, and for opening Claude Code on one.</summary>
internal sealed class App : Application
{
    public static string VersionText =>
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly bool _startHidden;
    private readonly EventWaitHandle _show;
    private Forms.NotifyIcon? _tray;
    private MainWindow? _window;
    private bool _toldAboutTray;
    private bool _exiting;
    private FileSystemWatcher? _quitWatcher;
    private QuickWindow? _quick;
    private Hotkey? _hotkey;

    public App(bool startHidden, EventWaitHandle show)
    {
        _startHidden = startHidden;
        _show = show;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/ChatDeck;component/Theme.xaml") });
        // a new version installs first (and restarts as it); otherwise the start goes on
        Updater.Start(this, Asked.Rest(e.Args), quiet: _startHidden, then: Begin);
    }

    private void Begin()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write(args.Exception, "UI");
            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) => { Log.Write(args.Exception, "Task"); args.SetObserved(); };

        _window = new MainWindow();
        _window.Closing += (_, args) =>
        {
            if (_exiting) return;
            args.Cancel = true;
            _window.Hide();
            if (!_toldAboutTray)
            {
                _toldAboutTray = true;
                _tray?.ShowBalloonTip(3000, "ChatDeck is still running",
                    "Open it from here, or right-click to exit.", Forms.ToolTipIcon.None);
            }
        };

        CreateTray();
        _quick = new QuickWindow(chat => { ShowWindow(); _window?.OpenChat(chat); });
        Asked.Watch(Dispatcher, args => _quick?.Answer(string.Join(' ', args.Skip(1))));
        try
        {
            _hotkey = new Hotkey(() => _quick?.Toggle());
            HotkeyWorks = _hotkey.Set(Store.Current.QuickKey);
        }
        catch (Exception ex) { Log.Write(ex, "Hotkey"); }
        if (!_startHidden) ShowWindow();
        Updater.AfterStart(() => _window, quit: Quit);
        WatchForQuit();

        new Thread(() =>
        {
            while (true)
            {
                try { _show.WaitOne(); }
                catch (ObjectDisposedException) { return; }
                Dispatcher.BeginInvoke(ShowWindow);
            }
        }) { IsBackground = true, Name = "ChatDeck show" }.Start();
    }

    private void CreateTray()
    {
        var iconStream = GetResourceStream(new Uri("pack://application:,,,/Assets/icon.ico"))!.Stream;
        var menu = new Forms.ContextMenuStrip();
        TrayMenu.Style(menu);
        menu.Items.Add(TrayMenu.Item("Open ChatDeck", TrayMenu.OpenGlyph, (_, _) => ShowWindow()));
        menu.Items.Add(TrayMenu.Item("New chat", TrayMenu.ChatGlyph, (_, _) => { ShowWindow(); _window?.NewChat(); }));
        menu.Items.Add(TrayMenu.Item("Quick ask", TrayMenu.QuickGlyph, (_, _) => _quick?.Toggle()));
        menu.Items.Add(TrayMenu.Item("Code mode…", TrayMenu.CodeGlyph, (_, _) => { ShowWindow(); _window?.OpenCodeMode(); }));
        menu.Items.Add(TrayMenu.Item("Free graphics memory", TrayMenu.FreeGlyph, async (_, _) => { if (_window is not null) await _window.FreeMemoryAsync(); }));
        menu.Items.Add(TrayMenu.Separator());
        menu.Items.Add(TrayMenu.Item("Exit", TrayMenu.ExitGlyph, (_, _) => Quit()));
        TrayMenu.Fit(menu);
        _tray = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(iconStream, Forms.SystemInformation.SmallIconSize),
            Text = "ChatDeck",
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) ShowWindow();
        };
    }

    /// <summary>"ChatDeck.exe --quit" leaves a request file: exit when it appears.</summary>
    private void WatchForQuit()
    {
        try
        {
            try { File.Delete(Paths.QuitRequest); } catch { }
            _quitWatcher = new FileSystemWatcher(Paths.Data, "*.request") { EnableRaisingEvents = true };
            void Seen(object _, FileSystemEventArgs e) => Dispatcher.BeginInvoke(() =>
            {
                if (!_exiting && string.Equals(e.FullPath, Paths.QuitRequest, StringComparison.OrdinalIgnoreCase)) Quit();
            });
            _quitWatcher.Created += Seen;
            _quitWatcher.Changed += Seen;
        }
        catch (Exception e) { Log.Write(e, "Quit watcher"); }
    }

    public void ShowWindow()
    {
        if (_window is null || _exiting) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>The Quick ask key combination is listened for (false: another app owns it).</summary>
    public static bool HotkeyWorks { get; private set; }

    /// <summary>Listens for another Quick ask combination (Settings). False when another app owns it.</summary>
    public static bool SetHotkey(string name)
    {
        if (Current is not App app || app._hotkey is null) return false;
        HotkeyWorks = app._hotkey.Set(name);
        return HotkeyWorks;
    }

    public void Quit()
    {
        _exiting = true;
        _window?.StopAnswer();
        _quick?.Stop();
        _hotkey?.Dispose();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        _window?.Close();
        Shutdown();
    }

    /// <summary>Gives a window Windows' dark title bar.</summary>
    public static void DarkTitleBar(Window window) =>
        window.SourceInitialized += (_, _) => Native.DarkTitleBar(new System.Windows.Interop.WindowInteropHelper(window).Handle);

    // ---------- start with Windows (HKCU Run, "--tray") ----------

    public static bool StartsWithWindows
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue("ChatDeck") is string;
            }
            catch { return false; }
        }
        set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (value && Environment.ProcessPath is { } exe) key.SetValue("ChatDeck", $"\"{exe}\" --tray");
                else key.DeleteValue("ChatDeck", throwOnMissingValue: false);
            }
            catch (Exception e) { Log.Write(e, "Start with Windows"); }
        }
    }
}
