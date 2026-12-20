using System.Windows;
using LensOffload.App.Views;
using LensOffload.Core.Models;
using LensOffload.Core.Services;

namespace LensOffload.App;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var settingsService = new SettingsService();
        var settings = settingsService.Load();

        // Always prompt on launch: Single-Device vs Multi-Device Event mode
        var prompt = new ModePromptWindow(settings, settingsService);
        bool? dialogResult = prompt.ShowDialog();
        if (dialogResult != true)
        {
            Shutdown();
            return;
        }

        EventMode selectedMode = prompt.SelectedMode;
        var mainWindow = new MainWindow(selectedMode, settings, settingsService);
        MainWindow = mainWindow;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        mainWindow.Show();
    }
}
