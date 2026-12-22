using System.Windows;
using System.Windows.Input;
using BelayConnect.Core;
using BelayConnect.Protocol;
using BelayConnect.Windows;

namespace BelayConnect.Desktop;

/// <summary>The person's own list of what Belay must leave alone here. The service keeps it and applies it.</summary>
public partial class BlocksWindow : Window
{
    private sealed record Line(Block Block, string Says)
    {
        public string RemoveName => $"Remove {Says}";
    }

    private readonly Controller _controller;
    private readonly List<ProgramName> _open;
    private IReadOnlyList<Block> _blocks;

    public BlocksWindow(Controller controller)
    {
        _controller = controller;
        _blocks = controller.Status?.BlockedHere ?? [];
        // Programs no clinic can allow are not worth a choice.
        _open = [.. TopWindows.All().Select(window => window.ProcessId).Distinct().Select(ProcessInspector.Named).OfType<ProgramName>()
            .Where(program => !Sensitivity.NeverControlled(program.ExecutableName)).OrderBy(program => program.DisplayName)];
        InitializeComponent();
        var clinic = controller.Status?.BlockedByClinic ?? [];
        Clinic.Text = clinic.Count == 0 ? "" : $"Your clinic also blocks: {string.Join(", ", clinic.Select(Says))}.";
        Clinic.Visibility = clinic.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Draw();
    }

    private string Says(Block block) => block.Kind == Blocks.Program
        ? Known().FirstOrDefault(program => Same(program.ExecutableName, block.Text))?.DisplayName ?? ProcessInspector.Named(block.Text)
        : $"“{block.Text}”";

    private static bool Same(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    private void Draw()
    {
        Items.ItemsSource = _blocks.Select(block => new Line(block, Says(block))).ToList();
        Nothing.Visibility = _blocks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Programs.ItemsSource = Choices();
        AddProgram.IsEnabled = Programs.Items.Count > 0;
        Programs.SelectedIndex = Programs.Items.Count > 0 ? 0 : -1;
    }

    /// <summary>What the clinic allows first, then whatever else is open.</summary>
    private IEnumerable<ProgramName> Known() => (_controller.Status?.Programs ?? []).Concat(_open).DistinctBy(item => item.ExecutableName.ToUpperInvariant());

    private List<ProgramName> Choices() =>
        [.. Known().Where(item => !_blocks.Any(block => block.Kind == Blocks.Program && Same(block.Text, item.ExecutableName)))];

    private async Task KeepAsync(IReadOnlyList<Block> next)
    {
        Problem.Text = "";
        if (await _controller.TellAsync(IpcNames.Block, new BlockList(next)))
        {
            _blocks = next;
            Draw();
        }
        else Problem.Text = "That wasn't saved, so nothing has changed. Try again.";
    }

    private async void BlockProgram(object sender, RoutedEventArgs e)
    {
        if (Programs.SelectedItem is ProgramName program) await KeepAsync([.. _blocks, new Block(Blocks.Program, program.ExecutableName)]);
    }

    private async void BlockWords(object sender, RoutedEventArgs e) => await WordsAsync();

    private async void WordsKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) await WordsAsync();
    }

    private async Task WordsAsync()
    {
        var words = Words.Text.Trim();
        if (words.Length < 2)
        {
            Problem.Text = "Type at least two letters.";
            return;
        }
        if (!_blocks.Any(block => block.Kind == Blocks.Words && Same(block.Text, words))) await KeepAsync([.. _blocks, new Block(Blocks.Words, words)]);
        if (Problem.Text.Length == 0) Words.Text = "";
    }

    private async void Remove(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Line line }) await KeepAsync([.. _blocks.Where(block => block != line.Block)]);
    }
}
