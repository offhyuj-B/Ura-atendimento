using UraDialer.Services;
using UraDialer.Views;
using System.Windows;

namespace UraDialer;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var activationWindow = new LicenseWindow(new LicenseService(), new HardwareIdService());
        MainWindow = activationWindow;
        activationWindow.Show();
    }
}

