using BelayConnect.Windows;

namespace BelayConnect.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is [OwnHands.Argument])
        {
            Hands.Serve();
            return 0;
        }
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
