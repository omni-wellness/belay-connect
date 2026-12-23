using System.Windows;
using BelayConnect.Core;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace BelayConnect.Desktop;

public partial class App : Application
{
    private Mutex? _single;
    private Controller? _controller;
    private Forms.NotifyIcon? _tray;
    private MainWindow? _window;
    private string _lastTray = "";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, @"Local\BelayConnect.Desktop", out var first);
        if (!first)
        {
            Shutdown();
            return;
        }
        _controller = new Controller { AskToStart = AskAsync };
        _tray = new Forms.NotifyIcon { Visible = true, Text = "Belay Connect", Icon = Mark("#6B7773"), ContextMenuStrip = new Forms.ContextMenuStrip() };
        _tray.ContextMenuStrip.Items.Add("Open Belay Connect", null, (_, _) => Open());
        // The first thing in reach, and it works whether or not the service answers.
        _tray.ContextMenuStrip.Items.Add("Stop Belay now", null, (_, _) => Halt());
        _tray.DoubleClick += (_, _) => Open();
        _controller.Changed += status => Dispatcher.BeginInvoke(() => ShowTray(status));
        _window = new MainWindow(_controller);
        _controller.Start();
        if (!e.Args.Contains("--background")) Open();
    }

    private void Open()
    {
        _window!.ShowActivated = true;
        _window.Show();
        _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private async void Halt()
    {
        _controller!.StopNow();
        await _controller.TellAsync(IpcNames.Stop);
    }

    private void ShowTray(AgentStatus? status)
    {
        var (text, color) = status switch
        {
            null => ("Belay isn't running", "#6B7773"),
            { CheckNeeded: true } => ("Belay needs you to check its last step", "#B25E00"),
            { Hold: "used_from_belay", Person: { } person } => ($"{person} is using this computer from Belay"[..Math.Min(63, $"{person} is using this computer from Belay".Length)], "#A3231B"),
            { Hold.Length: > 0 } => ("Belay is waiting for you", "#B25E00"),
            { Task: not null } => ("Belay is working on this computer", "#A3231B"),
            { State: AgentStates.On, Connected: true } => ("Belay is ready", "#0B6B57"),
            { State: AgentStates.Stopped } => ("Belay is stopped", "#6B7773"),
            _ => ("Belay isn't connected", "#6B7773"),
        };
        if (text == _lastTray) return;
        var old = _tray!.Icon;
        (_tray.Text, _tray.Icon, _lastTray) = (text, Mark(color), text);
        old?.Dispose();
        if (status is { Task: { } task, Hold.Length: 0, CheckNeeded: false })
            new Banner("Belay has started", task).Show();
        // Shown, not activated: somebody may be typing in another program.
        if (status is { CheckNeeded: true } && !_window!.IsVisible)
        {
            _window.ShowActivated = false;
            _window.Show();
        }
    }

    private Task<bool> AskAsync(string purpose, CancellationToken ct) => Dispatcher.InvokeAsync(() =>
    {
        var ask = new StartDialog(purpose);
        using var gone = ct.Register(() => Dispatcher.BeginInvoke(ask.Close));
        return ask.ShowDialog() == true && !ct.IsCancellationRequested;
    }).Task;

    /// <summary>The same mark for the windows and the taskbar.</summary>
    internal static System.Windows.Media.ImageSource Picture()
    {
        using var mark = Mark("#0B6B57");
        return System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(mark.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
    }

    private static Drawing.Icon Mark(string color)
    {
        using var bitmap = new Drawing.Bitmap(32, 32);
        using (var canvas = Drawing.Graphics.FromImage(bitmap))
        using (var brush = new Drawing.SolidBrush(Drawing.ColorTranslator.FromHtml(color)))
        using (var font = new Drawing.Font("Segoe UI", 18, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel))
        {
            canvas.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            canvas.FillEllipse(brush, 1, 1, 30, 30);
            canvas.DrawString("B", font, Drawing.Brushes.White, 8, 4);
        }
        return Drawing.Icon.FromHandle(bitmap.GetHicon());
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        if (_controller is not null) await _controller.DisposeAsync();
        _single?.Dispose();
        base.OnExit(e);
    }
}
