using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace BelayConnect.Desktop;

/// <summary>
/// Says that Belay has started, in the corner, without taking the keyboard. Not a Windows notification: those stay up while
/// nobody is at the computer and can hold the front, which then keeps Belay from the program it was asked to use.
/// </summary>
internal sealed class Banner : Window
{
    public Banner(string title, string text)
    {
        (WindowStyle, ResizeMode, ShowInTaskbar, ShowActivated, Topmost, Focusable) = (WindowStyle.None, ResizeMode.NoResize, false, false, true, false);
        (Width, SizeToContent, Background, IsHitTestVisible) = (320, SizeToContent.Height, Brushes.White, false);
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Content = new Border
        {
            BorderBrush = (Brush)Application.Current.Resources["Line"], BorderThickness = new Thickness(1),
            Child = new Border
            {
                BorderBrush = (Brush)Application.Current.Resources["Accent"], BorderThickness = new Thickness(4, 0, 0, 0), Padding = new Thickness(14),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold },
                        new TextBlock { Text = text, Margin = new Thickness(0, 4, 0, 0), Foreground = (Brush)Application.Current.Resources["Quiet"] },
                    },
                },
            },
        };
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            (Left, Top) = (area.Right - ActualWidth - 16, area.Bottom - ActualHeight - 16);
        };
        var close = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        close.Tick += (_, _) =>
        {
            close.Stop();
            Close();
        };
        close.Start();
    }
}
