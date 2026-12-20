using System.Reflection;
using System.Windows;
using LensOffload.Core.Models;
using LensOffload.Core.Services;

namespace LensOffload.App.Views;

public partial class ModePromptWindow : Window
{
    private readonly AppSettings _settings;
    private readonly SettingsService _settingsService;

    public EventMode SelectedMode { get; private set; } = EventMode.SingleDevice;

    public ModePromptWindow(AppSettings settings, SettingsService settingsService)
    {
        InitializeComponent();
        _settings = settings;
        _settingsService = settingsService;

        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        if (ver != null)
        {
            VersionBadge.Text = $"v{ver.Major}.{ver.Minor}";
        }

        MonitorStatusText.Text = MonitorHelper.GetMonitor1ResolutionLabel();
        RefreshOutputPreview();

        // Automatically open fullscreen on Monitor 1 adapted to screen resolution
        MonitorHelper.AttachFullscreenOnMonitor1(this);
    }

    private void RefreshOutputPreview()
    {
        OutputPreviewText.Text = SettingsService.GetEventOutputDirectory(_settings, DateTime.Today);
    }

    private void SingleDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedMode = EventMode.SingleDevice;
        DialogResult = true;
        Close();
    }

    private void MultiDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        SelectedMode = EventMode.MultiDevice;
        DialogResult = true;
        Close();
    }

    private void ChangeFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择导卡活动文件夹的默认存放根目录（默认桌面）",
            InitialDirectory = _settings.BaseOutputDirectory
        };

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _settings.BaseOutputDirectory = dialog.FolderName;
            _settingsService.Save(_settings);
            RefreshOutputPreview();
        }
    }
}
