using System.Windows;
using LensOffload.Core.Models;
using LensOffload.Core.Services;

namespace LensOffload.App.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly SettingsService _settingsService;

    public SettingsWindow(AppSettings settings, SettingsService settingsService)
    {
        InitializeComponent();
        _settings = settings;
        _settingsService = settingsService;

        HashAlgoComboBox.ItemsSource = Enum.GetValues<VerifyHashAlgorithm>();
        LoadFromSettings();
    }

    private void LoadFromSettings()
    {
        BaseDirTextBox.Text = _settings.BaseOutputDirectory;
        SuffixTextBox.Text = _settings.EventFolderSuffix;
        VerifyCheckBox.IsChecked = _settings.VerifyAfterCopy;
        HashAlgoComboBox.SelectedItem = _settings.HashAlgorithm;
        TransfersTextBox.Text = _settings.ParallelTransfers.ToString();
        StreamsTextBox.Text = _settings.MultiThreadStreams.ToString();
        AutoStartCheckBox.IsChecked = _settings.AutoStartOnCardDetected;
        AutoDeleteCheckBox.IsChecked = _settings.AutoDeleteSourceAfterVerify;
        AutoEjectCheckBox.IsChecked = _settings.AutoEjectInMultiDeviceMode;
        CloseLockingCheckBox.IsChecked = _settings.CloseLockingAppsOnEject;
        AutoUpdateCheckBox.IsChecked = _settings.AutoCheckUpdatesOnStartup;

        AliasesTextBox.Text = string.Join(
            Environment.NewLine,
            _settings.CustomCameraAliases.Select(kv => $"{kv.Key}={kv.Value}"));
    }

    private void BrowseBaseDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择导卡默认存放目录",
            InitialDirectory = BaseDirTextBox.Text
        };
        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            BaseDirTextBox.Text = dialog.FolderName;
        }
    }

    private void ResetDesktop_Click(object sender, RoutedEventArgs e)
    {
        BaseDirTextBox.Text = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(BaseDirTextBox.Text))
            _settings.BaseOutputDirectory = BaseDirTextBox.Text.Trim();

        _settings.EventFolderSuffix = string.IsNullOrWhiteSpace(SuffixTextBox.Text) ? "活动" : SuffixTextBox.Text.Trim();
        _settings.VerifyAfterCopy = VerifyCheckBox.IsChecked ?? true;
        if (HashAlgoComboBox.SelectedItem is VerifyHashAlgorithm algo)
            _settings.HashAlgorithm = algo;

        if (int.TryParse(TransfersTextBox.Text, out int t))
            _settings.ParallelTransfers = Math.Clamp(t, 1, 16);
        if (int.TryParse(StreamsTextBox.Text, out int s))
            _settings.MultiThreadStreams = Math.Clamp(s, 1, 16);

        _settings.AutoStartOnCardDetected = AutoStartCheckBox.IsChecked ?? true;
        _settings.AutoDeleteSourceAfterVerify = AutoDeleteCheckBox.IsChecked ?? false;
        _settings.AutoEjectInMultiDeviceMode = AutoEjectCheckBox.IsChecked ?? true;
        _settings.CloseLockingAppsOnEject = CloseLockingCheckBox.IsChecked ?? true;
        _settings.AutoCheckUpdatesOnStartup = AutoUpdateCheckBox.IsChecked ?? true;

        var newAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in AliasesTextBox.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int idx = rawLine.IndexOf('=');
            if (idx > 0 && idx < rawLine.Length - 1)
            {
                string k = rawLine[..idx].Trim();
                string v = rawLine[(idx + 1)..].Trim();
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                    newAliases[k] = v;
            }
        }
        _settings.CustomCameraAliases = newAliases;

        _settingsService.Save(_settings);
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
