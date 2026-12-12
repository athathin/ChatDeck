using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ChatDeck.Services;

namespace ChatDeck;

/// <summary>
/// Talking instead of typing: the microphone button in the message box (or Ctrl+Shift+M) starts listening, a second press stops, and
/// what was said is written into the box (Whisper, on this PC). The first time, the speech model is downloaded (asked first).
/// </summary>
internal sealed partial class MainWindow
{
    private readonly Button _micButton = new() { Background = Brushes.Transparent, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 4, 0), Cursor = Cursors.Hand };
    private readonly DispatcherTimer _micTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private Voice.Recording? _recording;
    private bool _transcribing, _downloadingVoice;
    private double _micLevel;

    private void BuildMic(DockPanel bar)
    {
        AutomationName(_micButton, "Talk");
        _micButton.Click += async (_, _) => await ToggleMicAsync();
        DockPanel.SetDock(_micButton, Dock.Left);
        bar.Children.Add(_micButton);
        _micTimer.Tick += (_, _) => DrawMic();
        InputBindings.Add(new KeyBinding(new Command(() => _ = ToggleMicAsync()), Key.M, ModifierKeys.Control | ModifierKeys.Shift));
        DrawMic();
    }

    private async Task ToggleMicAsync()
    {
        if (_transcribing || _downloadingVoice) return;
        if (_recording is not null)
        {
            await StopMicAsync();
            return;
        }
        if (!Voice.HasModel())
        {
            var model = Voice.Models.First(m => m.Value == Voice.CurrentModel);
            if (!Dialog.Confirm(this, "Download the speech model?", $"Talking needs Whisper's speech model, downloaded once ({model.Label.Split(':')[1].Split(',')[0].Trim()}). After that it works without the internet, on this PC.", "Download")) return;
            if (!await DownloadVoiceAsync(Voice.CurrentModel)) return;
        }
        try
        {
            _recording = new Voice.Recording();
            _recording.Level += level => _micLevel = Math.Max(_micLevel * 0.6, level);
            _micTimer.Start();
        }
        catch (Exception e)
        {
            _recording = null;
            Log.Write(e, "Microphone");
            Dialog.Tell(this, "The microphone didn't start", e is InvalidOperationException ? e.Message : "Windows didn't let ChatDeck use the microphone. Check Settings › Privacy › Microphone.");
        }
        DrawMic();
    }

    private async Task StopMicAsync()
    {
        if (_recording is not { } recording) return;
        _recording = null;
        _micTimer.Stop();
        _transcribing = true;
        DrawMic();
        try
        {
            var samples = await recording.StopAsync();
            recording.Dispose();
            if (samples.Length < 16000 / 2) return;   // under half a second: a mis-click
            var text = await Task.Run(() => Voice.TranscribeAsync(samples));
            if (text.Length == 0) return;
            // what was said goes where the cursor is (with a space before it when it follows a word)
            var at = _input.CaretIndex;
            var before = at > 0 && !char.IsWhiteSpace(_input.Text[at - 1]) ? " " : "";
            _input.Text = _input.Text.Insert(at, before + text);
            _input.CaretIndex = at + before.Length + text.Length;
        }
        catch (Exception e)
        {
            Log.Write(e, "Transcribe");
            Dialog.Tell(this, "That wasn't understood", "Whisper couldn't turn the recording into text: " + e.Message);
        }
        finally
        {
            _transcribing = false;
            DrawMic();
            _input.Focus();
        }
    }

    /// <summary>The button: a microphone; while listening a red stop with the seconds and a level; while writing, dots.</summary>
    private void DrawMic()
    {
        if (_recording is { } recording)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new System.Windows.Shapes.Rectangle { Width = 9, Height = 9, RadiusX = 2, RadiusY = 2, Fill = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = $"{(int)recording.Length.TotalMinutes}:{recording.Length.Seconds:00}", FontSize = 12.5, Foreground = Brushes.White, Margin = new Thickness(7, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new Border { Width = 4, Height = 4 + 12 * Math.Min(1, _micLevel * 3), Background = Brushes.White, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center });
            _micLevel *= 0.7;
            _micButton.Content = row;
            _micButton.Background = R("Danger");
            _micButton.ToolTip = "Stop and write it down (Ctrl+Shift+M)";
            AutomationName(_micButton, "Stop talking");
            return;
        }
        _micButton.Background = Brushes.Transparent;
        _micButton.Content = new TextBlock
        {
            Text = _transcribing || _downloadingVoice ? "" : "",
            FontFamily = Icons,
            FontSize = 15,
            Foreground = R("Muted"),
            VerticalAlignment = VerticalAlignment.Center
        };
        _micButton.ToolTip = _transcribing ? "Writing down what you said…" : _downloadingVoice ? "Downloading the speech model…" : "Talk instead of typing (Ctrl+Shift+M)";
        AutomationName(_micButton, _transcribing ? "Writing it down" : "Talk");
    }

    /// <summary>Downloads a speech model, showing the progress in the message box's placeholder and the Settings card. True when it's there.</summary>
    private async Task<bool> DownloadVoiceAsync(string value, TextBlock? status = null)
    {
        _downloadingVoice = true;
        DrawMic();
        var progress = new Progress<double>(mb =>
        {
            var line = $"Downloading the speech model… {mb:0} MB";
            _placeholder.Text = line;
            if (status is not null) status.Text = line;
        });
        try
        {
            await Voice.DownloadAsync(value, progress, CancellationToken.None);
            if (status is not null) status.Text = "Downloaded.";
            return true;
        }
        catch (Exception e)
        {
            Log.Write(e, "Download voice model");
            Dialog.Tell(this, "The speech model wasn't downloaded", "Is the internet connected? " + e.Message);
            return false;
        }
        finally
        {
            _downloadingVoice = false;
            DrawMic();
            UpdateComposer();
        }
    }

    /// <summary>The Settings card: which speech model, and whether it's downloaded.</summary>
    private UIElement VoiceSettings()
    {
        var panel = new StackPanel();
        var pick = new ComboBox { Width = 380, HorizontalAlignment = HorizontalAlignment.Left, ItemsSource = Voice.Models.Select(m => m.Label).ToList() };
        AutomationName(pick, "Speech model");
        pick.SelectedIndex = Array.FindIndex(Voice.Models, m => m.Value == Voice.CurrentModel);
        var status = Muted("", 12.5, new Thickness(0, 8, 0, 0));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        void Fill()
        {
            var value = Voice.CurrentModel;
            row.Children.Clear();
            status.Text = Voice.HasModel(value) ? "Downloaded: talking works without the internet." : "Not downloaded yet: the first press of the microphone button offers it.";
            var button = Voice.HasModel(value) ? new Button { Content = "Remove it" } : new Button { Content = "Download now" };
            AutomationName(button, Voice.HasModel(value) ? "Remove the speech model" : "Download the speech model");
            button.Click += async (_, _) =>
            {
                if (Voice.HasModel(value)) Voice.Remove(value);
                else
                {
                    button.IsEnabled = false;
                    await DownloadVoiceAsync(value, status);
                }
                Fill();
            };
            row.Children.Add(button);
        }
        pick.SelectionChanged += (_, _) =>
        {
            if (pick.SelectedIndex < 0) return;
            Store.Update(x => x.VoiceModel = Voice.Models[pick.SelectedIndex].Value);
            Fill();
        };
        Fill();
        panel.Children.Add(pick);
        panel.Children.Add(status);
        panel.Children.Add(row);
        return panel;
    }
}
