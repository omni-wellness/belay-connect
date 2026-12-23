using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BelayConnect.Core;
using BelayConnect.Protocol;
using QRCoder;

namespace BelayConnect.Desktop;

public partial class MainWindow : Window
{
    private readonly Controller _controller;
    private string? _shownLink;
    private string _askProblem = "";
    private string? _shownState;

    public MainWindow(Controller controller)
    {
        _controller = controller;
        InitializeComponent();
        Icon = App.Picture();
        Show(controller.Status);
        controller.Changed += status => Dispatcher.BeginInvoke(() => Show(status));
        // Closing the window leaves Belay as it is, in the notification area.
        Closing += (_, e) =>
        {
            e.Cancel = true;
            Hide();
        };
    }

    private static Visibility When(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    private void Show(AgentStatus? status)
    {
        if (status is null)
        {
            (Headline.Text, Detail.Text) = ("Belay Connect isn't running", "Restart this computer. If that doesn't help, install Belay Connect again.");
            ConsentPanel.Visibility = PairPanel.Visibility = LivePanel.Visibility = Visibility.Collapsed;
            Dot.Fill = (Brush)FindResource("Off");
            return;
        }
        // What went wrong before belongs to how things stood then.
        if (_shownState != status.State) (_shownState, _askProblem) = (status.State, "");
        var needsConsent = !status.ConsentGiven;
        var pairing = !needsConsent && status.State is AgentStates.NotEnrolled or AgentStates.Enrolling or AgentStates.Revoked or AgentStates.Broken;
        ConsentPanel.Visibility = When(needsConsent);
        PairPanel.Visibility = When(pairing && !needsConsent);
        LivePanel.Visibility = When(!needsConsent && !pairing);
        (Headline.Text, Detail.Text) = Words(status, needsConsent);
        // Beside the words, never instead of them.
        Dot.Fill = (Brush)FindResource(needsConsent || pairing ? "Off" : status switch
        {
            { CheckNeeded: true } or { Hold.Length: > 0 } => "Waiting",
            { State: AgentStates.On, Connected: true } => "Accent",
            _ => "Off",
        });
        TaskBox.BorderBrush = (Brush)FindResource(status.CheckNeeded || status.Hold.Length > 0 ? "Waiting" : "Accent");

        PairButton.Visibility = When(status.Enrollment is null);
        CodePanel.Visibility = When(status.Enrollment is not null);
        if (status.Enrollment is { } view && view.Link != _shownLink)
        {
            _shownLink = view.Link;
            LinkText.Text = new Uri(view.Link).GetLeftPart(UriPartial.Path);
            UserCode.Text = view.UserCode;
            VerificationCode.Text = $"{view.VerificationCode[..3]} {view.VerificationCode[3..]}";
            using var data = QRCodeGenerator.GenerateQrCode(view.Scanned, QRCodeGenerator.ECCLevel.M);
            using var png = new MemoryStream(new PngByteQRCode(data).GetGraphic(8));
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = png;
            image.EndInit();
            Qr.Source = image;
        }

        BlockLink.Text = status.BlockedHere is { Count: > 0 } mine ? $"You block {mine.Count} {(mine.Count == 1 ? "thing" : "things")} from Belay" : "Block something from Belay";
        var held = status.Hold.Length > 0;
        TaskBox.Visibility = When(status.Task is not null || status.CheckNeeded || held);
        TaskTitle.Text = status.CheckNeeded ? "Please check the last step" : status.Task ?? "Belay won't start anything new yet";
        TaskDetail.Text = status.CheckNeeded
            ? "Belay couldn't confirm that its last step worked. Look at the open record, correct it if needed, then press \"I've checked it\"."
            : status.Hold switch
            {
                "you_took_over" => "Waiting, because you used the keyboard or mouse.",
                "paused" => "Paused.",
                "used_from_belay" => $"{status.Person} is doing a step from Belay. Use the keyboard or mouse to take over.",
                _ => status.Permissions.Contains(Scopes.Act) ? "Reading and making changes." : "Reading only.",
            };
        Apps.Text = status.Apps.Count == 0 ? "None yet. Your administrator chooses them in Belay." : string.Join(", ", status.Apps);
        ResumeButton.Visibility = When(held && !status.CheckNeeded);
        CheckedButton.Visibility = When(status.CheckNeeded);
        PauseButton.Visibility = When(status.Task is not null && !held);
        StopButton.Visibility = When(status.State is AgentStates.On or AgentStates.Suspended);
        TurnOnButton.Visibility = When(status.State == AgentStates.Stopped);
        UpdatePanel.Visibility = When(status.Update is not null);
        UpdateText.Text = "An update is ready. Belay stops while it installs.";
        Problem.Text = status.EnrollmentProblem switch
        {
            // What the person just tried stays said until they try something again.
            null => _askProblem,
            "denied" => "This computer was turned down on the phone.",
            "expired" => "That code ran out. Pair again for a new one.",
            "blocks_lost" => "What you had blocked from Belay couldn't be read and is gone. Block it again.",
            _ => "This computer couldn't be paired. Try again.",
        };
    }

    private static (string, string) Words(AgentStatus status, bool needsConsent) => status switch
    {
        _ when needsConsent => ("Before you start", "Belay can work in your clinic's desktop programs on this computer. Read this first."),
        { State: AgentStates.Enrolling } => ("Scan this with Capture", "On your phone, open Capture in Belay, take a photo of this code and tap Accept."),
        { State: AgentStates.NotEnrolled } => ("Not paired yet", "Pair this computer so your Belay can work in your desktop programs."),
        { State: AgentStates.Revoked } => ("Disconnected by your clinic", "Belay can no longer use this computer. Pair it again if you need it."),
        { State: AgentStates.Broken } => ("Needs to be paired again", "Something changed this computer's activity history, so Belay has stopped. Tell your administrator, then pair it again."),
        { State: AgentStates.Stopped } => ("Belay is stopped", "It can't see or use anything here until you turn it back on."),
        { State: AgentStates.Suspended } => ("Paused by your clinic", "Your administrator has paused Belay on this computer."),
        { Connected: false } => ("Connecting…", "If this takes long, check this computer's internet connection."),
        { CheckNeeded: true } or { Hold.Length: > 0 } => ("Belay is waiting", "It goes on when you say so."),
        { Task: not null } => ("Belay is working", "It stops when you use the keyboard or mouse."),
        { OrganizationName: { Length: > 0 } clinic } => ("Ready", $"Belay can work here for {clinic} when you ask it to."),
        _ => ("Ready", "Belay can work here when you ask it to."),
    };

    private async void Ask(string name, object? body = null) => await AskedAsync(name, body);

    private async Task AskedAsync(string name, object? body = null)
    {
        Problem.Text = _askProblem = "";
        if (await _controller.TellAsync(name, body)) return;
        Problem.Text = _askProblem = name is IpcNames.Enroll or IpcNames.InstallUpdate
            ? "Belay couldn't be reached. Check this computer's internet connection and try again."
            : "That didn't work. Try again.";
    }

    private void Block(object sender, RoutedEventArgs e) => new BlocksWindow(_controller) { Owner = this }.ShowDialog();
    private void Agree(object sender, RoutedEventArgs e) => Ask(IpcNames.Consent, new Answer(true));
    private async void Pair(object sender, RoutedEventArgs e)
    {
        // Belay is asked over the internet, which can take a while. Without a word the button would be pressed again.
        (PairButton.IsEnabled, PairButton.Content) = (false, "Getting a code…");
        await AskedAsync(IpcNames.Enroll, new EnrollRequest(Environment.MachineName));
        (PairButton.IsEnabled, PairButton.Content) = (true, "Pair this computer");
    }
    private void Resume(object sender, RoutedEventArgs e) => Ask(IpcNames.Resume);
    private void Checked(object sender, RoutedEventArgs e) => Ask(IpcNames.Checked);
    private void Pause(object sender, RoutedEventArgs e) => Ask(IpcNames.Pause);
    private void TurnOn(object sender, RoutedEventArgs e) => Ask(IpcNames.TurnOn);
    private void InstallUpdate(object sender, RoutedEventArgs e) => Ask(IpcNames.InstallUpdate);
    private void Withdraw(object sender, RoutedEventArgs e) => Ask(IpcNames.Consent, new Answer(false));

    private void Stop(object sender, RoutedEventArgs e)
    {
        _controller.StopNow();
        Ask(IpcNames.Stop);
    }

    private void Uninstall(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true });
}
