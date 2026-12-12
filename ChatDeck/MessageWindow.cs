using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace ChatDeck;

/// <summary>
/// A hidden message-only window (HWND_MESSAGE) for window messages such as hotkeys. A WPF HwndSource would do the same but
/// starts WPF's GPU renderer (~45 MB, ~30 threads) even though nothing is ever drawn; this plain Win32 window doesn't, so the
/// app stays small in the tray until a window is opened. An error in the handler goes to WPF's usual unhandled-error path.
/// </summary>
internal sealed class MessageWindow : Forms.NativeWindow, IDisposable
{
    private readonly Action<int, IntPtr> _onMessage;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    public MessageWindow(string name, Action<int, IntPtr> onMessage)
    {
        _onMessage = onMessage;
        CreateHandle(new Forms.CreateParams { Caption = name, Parent = new IntPtr(-3) });
    }

    protected override void WndProc(ref Forms.Message m)
    {
        try { _onMessage(m.Msg, m.WParam); }
        catch (Exception e)
        {
            var error = ExceptionDispatchInfo.Capture(e);
            _dispatcher.BeginInvoke(error.Throw);
        }
        base.WndProc(ref m);
    }

    public void Dispose() => DestroyHandle();
}