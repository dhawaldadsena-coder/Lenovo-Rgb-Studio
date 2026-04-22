using Application = System.Windows.Application;
using StartupEventArgs = System.Windows.StartupEventArgs;

namespace LoqRgbStudio.Net6;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }
}
