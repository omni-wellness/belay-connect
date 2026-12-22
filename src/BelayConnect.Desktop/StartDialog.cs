using System.Windows;
using System.Windows.Controls;

namespace BelayConnect.Desktop;

/// <summary>Whether Belay may start one task. Not answering is a no, and Enter does not say yes by accident.</summary>
internal sealed class StartDialog : Window
{
    public StartDialog(string purpose)
    {
        (Title, Width, SizeToContent, Topmost, ResizeMode) = ("Belay Connect", 420, SizeToContent.Height, true, ResizeMode.NoResize);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var yes = new Button { Content = "Allow", Style = (Style)Application.Current.Resources["Primary"] };
        var no = new Button { Content = "Not now", IsCancel = true };
        yes.Click += (_, _) => DialogResult = true;
        Content = new StackPanel
        {
            Margin = new Thickness(24),
            Children =
            {
                new TextBlock { Text = "Belay wants to start", FontSize = 18, FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = purpose, Margin = new Thickness(0, 8, 0, 6), FontSize = 14 },
                new TextBlock { Text = "It stops when you use the keyboard or mouse.", Margin = new Thickness(0, 0, 0, 18) },
                new StackPanel { Orientation = Orientation.Horizontal, Children = { yes, no } },
            },
        };
    }
}
