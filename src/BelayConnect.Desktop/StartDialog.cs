using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BelayConnect.Desktop;

/// <summary>Whether Belay may start one task. Not answering is a no, and Enter does not say yes by accident.</summary>
internal sealed class StartDialog : Window
{
    public StartDialog(string purpose)
    {
        (Title, Width, SizeToContent, Topmost, ResizeMode) = ("Belay Connect", 420, SizeToContent.Height, true, ResizeMode.NoResize);
        (WindowStartupLocation, Icon) = (WindowStartupLocation.CenterScreen, App.Picture());
        (Background, FontFamily, FontSize) = (Brushes.White, new FontFamily("Segoe UI Variable Text, Segoe UI"), 14);
        SetResourceReference(ForegroundProperty, "Ink");
        var yes = new Button { Content = "Allow", Style = (Style)Application.Current.Resources["Primary"] };
        var no = new Button { Content = "Not now", IsCancel = true };
        yes.Click += (_, _) => DialogResult = true;
        Content = new StackPanel
        {
            Margin = new Thickness(24),
            Children =
            {
                new TextBlock { Text = "Belay wants to start", FontSize = 20, FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = purpose, Margin = new Thickness(0, 8, 0, 6), FontSize = 15 },
                new TextBlock { Text = "It stops when you use the keyboard or mouse.", Margin = new Thickness(0, 0, 0, 20), Foreground = (Brush)Application.Current.Resources["Quiet"] },
                new StackPanel { Orientation = Orientation.Horizontal, Children = { yes, no } },
            },
        };
    }
}
