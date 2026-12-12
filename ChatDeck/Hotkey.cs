using System.Runtime.InteropServices;
using ChatDeck.Services;

namespace ChatDeck;

/// <summary>
/// One key combination that works from any app (Windows' RegisterHotKey), heard by a hidden message-only window. Another app may
/// already own the combination: <see cref="Set"/> then says false.
/// </summary>
internal sealed class Hotkey : IDisposable
{
    /// <summary>The choices offered in Settings: what's shown, and the Windows modifier and key codes ("Off" = none).</summary>
    public static readonly (string Name, uint Modifiers, uint Key)[] Choices =
    [
        ("Ctrl+Alt+Space", Alt | Control, 0x20),
        ("Ctrl+Shift+Space", Shift | Control, 0x20),
        ("Alt+Shift+A", Alt | Shift, 0x41),
        ("Ctrl+Alt+A", Alt | Control, 0x41),
        ("Off", 0, 0)
    ];

    private const uint Alt = 0x1, Control = 0x2, Shift = 0x4, NoRepeat = 0x4000;
    private const int WmHotkey = 0x0312, Id = 1;

    private readonly MessageWindow _window;
    private readonly Action _pressed;
    private bool _registered;

    public Hotkey(Action pressed)
    {
        _pressed = pressed;
        _window = new MessageWindow("ChatDeck hotkey", Hook);
    }

    /// <summary>Listens for the named combination instead of the one before ("Off" or unknown: none). False when it's taken.</summary>
    public bool Set(string name)
    {
        Clear();
        var choice = Choices.FirstOrDefault(c => c.Name == name);
        if (choice.Key == 0) return true;
        _registered = RegisterHotKey(_window.Handle, Id, choice.Modifiers | NoRepeat, choice.Key);
        if (!_registered) Log.Write($"Hotkey {name} is taken (error {Marshal.GetLastWin32Error()})");
        return _registered;
    }

    private void Clear()
    {
        if (_registered) UnregisterHotKey(_window.Handle, Id);
        _registered = false;
    }

    private void Hook(int msg, IntPtr wParam)
    {
        if (msg == WmHotkey && wParam.ToInt32() == Id) _pressed();
    }

    public void Dispose()
    {
        Clear();
        _window.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
