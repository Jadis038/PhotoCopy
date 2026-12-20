using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using LensOffload.Core.Models;
using LensOffload.Core.Services;

namespace LensOffload.App.Views;

public partial class MainWindow : Window
{
    private const int WM_DEVICECHANGE = 0x0219;
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const int DBT_DEVNODES_CHANGED = 0x0007;
    private const int MaxLogLines = 500;

    private readonly AppSettings _settings;
    private readonly SettingsService _settingsService;
    private readonly CardDetectionService _cardDetector = new();
    private readonly RcloneCopyEngine _copyEngine = new();
    private readonly SafeEjectService _ejectService = new();
    private readonly AutoUpdateService _updateService = new();
    private readonly OffloadOrchestrator _orchestrator;

    private EventMode _currentMode;
    private DateTime _selectedDate = DateTime.Today;
    private bool _isJobRunning;
    private CancellationTokenSource? _jobCts;
    private OffloadJobResult? _lastCompletedJob;
    private string? _downloadedUpdateMsiPath;
    private Version? _downloadedUpdateVersion;

    private readonly HashSet<string> _processedMountedCardKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loggedIgnoredDriveKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<CardDriveInfo> _pendingCardQueue = new();
    private readonly LinkedList<string> _logBuffer = new();
    private DateTime _lastProgressUiTick = DateTime.MinValue;

    private readonly DispatcherTimer _deviceDebounceTimer;
    private readonly ObservableCollection<CardDriveInfo> _detectedCards = new();
    private readonly ObservableCollection<FileRowViewModel> _fileRows = new();

    public MainWindow(EventMode initialMode, AppSettings settings, SettingsService settingsService)
    {
        InitializeComponent();
        _currentMode = initialMode;
        _settings = settings;
        _settingsService = settingsService;
        _orchestrator = new OffloadOrchestrator(copyEngine: _copyEngine, ejectService: _ejectService);

        CardsListBox.ItemsSource = _detectedCards;
        FilesDataGrid.ItemsSource = _fileRows;

        var ver = GetAppVersion();
        VersionText.Text = $"v{ver.Major}.{ver.Minor}";

        if (!_copyEngine.IsEngineAvailable)
        {
            EngineBadgeText.Text = "未找到 rclone.exe 引擎";
            EngineBadge.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(68, 28, 36));
        }

        int screenCount = MonitorHelper.GetAllMonitors().Count;
        MonitorBadgeText.Text = screenCount > 1 ? $"双屏优化 · 1号屏全屏 ({screenCount}屏)" : "1号屏全屏";

        FilterDatePicker.SelectedDate = _selectedDate;
        SyncQuickOptionsFromSettings();
        UpdateModeUi();
        UpdateTargetFolderPreview();

        _deviceDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
        _deviceDebounceTimer.Tick += (_, _) =>
        {
            _deviceDebounceTimer.Stop();
            ScanCardsAndMaybeAutoImport(triggerAutoImport: true);
        };

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
    }

    private static Version GetAppVersion()
        => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 11, 0, 0);

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        // Auto-fullscreen strictly on Monitor 1 (Primary screen), optimized for dual-monitor setups!
        MonitorHelper.MaximizeOnMonitor1(this);

        if (PresentationSource.FromVisual(this) is HwndSource hwndSource)
        {
            hwndSource.AddHook(WndProc);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_DEVICECHANGE)
        {
            int evt = wParam.ToInt32();
            if (evt is DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE or DBT_DEVNODES_CHANGED)
            {
                _deviceDebounceTimer.Stop();
                _deviceDebounceTimer.Start();
            }
        }
        return IntPtr.Zero;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        AppendLog($"重影 v{GetAppVersion().Major}.{GetAppVersion().Minor} 启动完成（1号屏全屏），当前模式：{(_currentMode == EventMode.MultiDevice ? "多设备活动" : "单设备活动")}");
        AppendLog($"拷贝校验引擎：rclone ({_copyEngine.RcloneExecutablePath}) | 校验算法：{_settings.HashAlgorithm}");

        // 1. Immediately detect already-inserted SD / CFB cards
        ScanCardsAndMaybeAutoImport(triggerAutoImport: true);

        // 2. Background mirror-first update check (never blocks startup or offloading)
        if (_settings.AutoCheckUpdatesOnStartup)
        {
            _ = CheckAndAutoDownloadUpdateAsync(manualTrigger: false);
        }
    }

    private async Task CheckAndAutoDownloadUpdateAsync(bool manualTrigger)
    {
        try
        {
            if (manualTrigger)
            {
                CheckUpdateButton.IsEnabled = false;
                UpdateBanner.Visibility = Visibility.Visible;
                UpdateProgressBar.IsIndeterminate = true;
                UpdateStatusText.Text = "正在优先通过镜像站检查新版本...";
            }

            var currentVer = GetAppVersion();
            var check = await _updateService.CheckForUpdateAsync(
                currentVer,
                msg => Dispatcher.BeginInvoke(() => AppendLog(msg)));

            if (!check.HasUpdate || check.Manifest == null || check.LatestVersion == null)
            {
                if (manualTrigger)
                {
                    UpdateProgressBar.IsIndeterminate = false;
                    UpdateProgressBar.Value = 100;
                    UpdateStatusText.Text = check.Message;
                    await Task.Delay(3000);
                    UpdateBanner.Visibility = Visibility.Collapsed;
                }
                return;
            }

            // Newer version found -> benchmark mirrors & auto-download from fastest mirror!
            UpdateBanner.Visibility = Visibility.Visible;
            UpdateProgressBar.IsIndeterminate = true;
            UpdateStatusText.Text = $"发现新版本 v{check.LatestVersion.Major}.{check.LatestVersion.Minor}（来源：{check.SourceMirrorUsed}），正在测速筛选最快镜像...";

            var dlProgress = new Progress<(double Percent, double SpeedBytesPerSec, string MirrorName)>(p =>
            {
                UpdateProgressBar.IsIndeterminate = false;
                UpdateProgressBar.Value = Math.Clamp(p.Percent, 0, 100);
                string spd = p.SpeedBytesPerSec > 0 ? $" · {RcloneCopyEngine.FormatSpeed(p.SpeedBytesPerSec)}" : "";
                UpdateStatusText.Text = $"正在从最快镜像 [{p.MirrorName}] 自动下载 v{check.LatestVersion.Major}.{check.LatestVersion.Minor} ({p.Percent:F0}%{spd})";
            });

            string? msiPath = await _updateService.DownloadUpdateFromFastestMirrorAsync(
                check.Manifest,
                dlProgress,
                msg => Dispatcher.BeginInvoke(() => AppendLog(msg)));

            if (string.IsNullOrEmpty(msiPath))
            {
                UpdateProgressBar.IsIndeterminate = false;
                UpdateStatusText.Text = $"发现新版本 v{check.LatestVersion.Major}.{check.LatestVersion.Minor}，但镜像下载失败，请稍后重试。";
                return;
            }

            _downloadedUpdateMsiPath = msiPath;
            _downloadedUpdateVersion = check.LatestVersion;
            UpdateProgressBar.IsIndeterminate = false;
            UpdateProgressBar.Value = 100;
            UpdateStatusText.Text = $"新版本 v{check.LatestVersion.Major}.{check.LatestVersion.Minor} 已自动下载并校验完成！";
            InstallUpdateNowButton.Visibility = Visibility.Visible;

            // If no card offload is currently active, prompt/launch seamless update right away!
            if (!_isJobRunning)
            {
                PromptAndApplyDownloadedUpdate();
            }
            else
            {
                AppendLog("[自动更新] 新版本安装包已就绪，将在当前导卡任务完成后提示安装，避免中断拷贝。");
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[自动更新] 检查异常：{ex.Message}");
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private void PromptAndApplyDownloadedUpdate()
    {
        if (string.IsNullOrEmpty(_downloadedUpdateMsiPath) || !File.Exists(_downloadedUpdateMsiPath))
            return;

        string verStr = _downloadedUpdateVersion != null
            ? $"v{_downloadedUpdateVersion.Major}.{_downloadedUpdateVersion.Minor}"
            : "新版本";

        var ans = System.Windows.MessageBox.Show(
            $"已通过最快镜像自动下载重影 {verStr} 安装包。\n\n是否立即安装更新？（将关闭当前窗口并自动完成覆盖升级）",
            "发现新版本",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);

        if (ans == MessageBoxResult.Yes)
        {
            AutoUpdateService.LaunchMsiUpgrade(_downloadedUpdateMsiPath);
            System.Windows.Application.Current.Shutdown();
        }
    }

    private void InstallUpdateNowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isJobRunning)
        {
            System.Windows.MessageBox.Show("当前正在执行导卡校验任务，请等待完成后再安装更新。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        PromptAndApplyDownloadedUpdate();
    }

    private void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        _ = CheckAndAutoDownloadUpdateAsync(manualTrigger: true);
    }

    private void SyncQuickOptionsFromSettings()
    {
        QuickVerifyCheckBox.IsChecked = _settings.VerifyAfterCopy;
        QuickAutoCutCheckBox.IsChecked = _settings.AutoDeleteSourceAfterVerify;
        QuickAutoEjectCheckBox.IsChecked = _settings.AutoEjectInMultiDeviceMode;
        QuickVerifyCheckBox.Content = $"默认回读校验 (rclone {_settings.HashAlgorithm})";
    }

    private void UpdateModeUi()
    {
        if (_currentMode == EventMode.MultiDevice)
        {
            ModeToggleButton.Content = "当前：多设备活动（点击切换）";
        }
        else
        {
            ModeToggleButton.Content = "当前：单设备活动（点击切换）";
        }
    }

    private void UpdateTargetFolderPreview()
    {
        TargetFolderText.Text = SettingsService.GetEventOutputDirectory(_settings, _selectedDate);
    }

    private void ScanCardsAndMaybeAutoImport(bool triggerAutoImport)
    {
        CardScanReport scanReport;
        try
        {
            scanReport = _cardDetector.ScanDrivesDetailed(_settings.BaseOutputDirectory);
        }
        catch (Exception ex)
        {
            AppendLog($"[检测异常] 扫描存储卡失败: {ex.Message}");
            return;
        }

        var cards = scanReport.CameraCards;

        // Log newly filtered external HDDs & ordinary USB flash drives clearly so hot-plug precision is transparent
        var currentIgnoredKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ig in scanReport.IgnoredExternalDrives)
        {
            string igKey = $"{ig.DriveLetter}|{ig.DiskModel}|{ig.Category}";
            currentIgnoredKeys.Add(igKey);
            if (_loggedIgnoredDriveKeys.Add(igKey))
            {
                string catName = ig.Category == IgnoredDriveCategory.ExternalHddOrSsd ? "移动硬盘" : "普通 U 盘";
                AppendLog($"[精准过滤] 已忽略{catName} {ig.DriveLetter.TrimEnd('\\')} ({ig.VolumeLabel}) — {ig.Reason}");
            }
        }
        _loggedIgnoredDriveKeys.RemoveWhere(k => !currentIgnoredKeys.Contains(k));

        CardFilterSummaryText.Text = scanReport.IgnoredExternalDrives.Count > 0
            ? $" — 已识别 {cards.Count} 张相机卡（已自动过滤 {scanReport.IgnoredExternalDrives.Count} 个移动硬盘/U盘）"
            : $" — 已识别 {cards.Count} 张相机卡 · 热插拔监听中";

        var activeKeys = new HashSet<string>(cards.Select(BuildCardSessionKey), StringComparer.OrdinalIgnoreCase);
        _processedMountedCardKeys.RemoveWhere(k => !activeKeys.Contains(k));

        var prevSelectedDrive = (CardsListBox.SelectedItem as CardDriveInfo)?.DriveRoot;

        _detectedCards.Clear();
        foreach (var c in cards)
        {
            _detectedCards.Add(c);
        }

        if (_detectedCards.Count > 0)
        {
            EmptyCardBanner.Visibility = Visibility.Collapsed;
            CardsListBox.Visibility = Visibility.Visible;
            var match = _detectedCards.FirstOrDefault(c => c.DriveRoot.Equals(prevSelectedDrive, StringComparison.OrdinalIgnoreCase));
            CardsListBox.SelectedItem = match ?? _detectedCards[0];
        }
        else
        {
            CardsListBox.Visibility = Visibility.Collapsed;
            EmptyCardBanner.Visibility = Visibility.Visible;
            EmptyCardTitle.Text = (_currentMode == EventMode.MultiDevice && _lastCompletedJob?.EjectedSafely == true)
                ? "上一张存储卡已安全弹出 — 请直接插入下一张 SD / CFB 卡"
                : "等待插入 SD / CFexpress Type B 存储卡...";
        }

        if (triggerAutoImport && _settings.AutoStartOnCardDetected)
        {
            foreach (var card in cards)
            {
                string key = BuildCardSessionKey(card);
                if (_processedMountedCardKeys.Contains(key))
                    continue;
                if (_pendingCardQueue.Any(q => BuildCardSessionKey(q).Equals(key, StringComparison.OrdinalIgnoreCase)))
                    continue;

                AppendLog($"[检测到相机卡] {card.DriveNameShort} | {card.MediaKindDisplay} | {card.DiskModel} | {card.DetectionReason}");
                _pendingCardQueue.Enqueue(card);
            }

            _ = ProcessQueueAsync();
        }
    }

    private async Task ProcessQueueAsync()
    {
        if (_isJobRunning) return;

        while (_pendingCardQueue.Count > 0)
        {
            var card = _pendingCardQueue.Dequeue();
            if (!Directory.Exists(card.DriveRoot))
                continue;

            await RunOffloadForCardAsync(card);
        }
    }

    private async Task RunOffloadForCardAsync(CardDriveInfo card)
    {
        if (_isJobRunning) return;

        _isJobRunning = true;
        _jobCts = new CancellationTokenSource();
        CancelJobButton.IsEnabled = true;
        ManualImportButton.IsEnabled = false;
        DeleteOriginalsButton.IsEnabled = false;
        _fileRows.Clear();
        ModelSummaryText.Text = "--";
        SpeedStatsText.Text = "--";
        FileCountStatsText.Text = "0 / 0";
        MainProgressBar.Value = 0;

        string sessionKey = BuildCardSessionKey(card);
        _processedMountedCardKeys.Add(sessionKey);

        // Throttle progress UI updates to <= ~6Hz so older CPUs (Intel i5-7500) stay butter-smooth!
        var progress = new Progress<OffloadProgress>(p =>
        {
            var now = DateTime.UtcNow;
            bool forceUpdate = p.Phase is OffloadPhase.Completed or OffloadPhase.Failed or OffloadPhase.Cancelled or OffloadPhase.Ejecting or OffloadPhase.Verifying;
            if (!forceUpdate && (now - _lastProgressUiTick).TotalMilliseconds < 160)
                return;
            _lastProgressUiTick = now;

            StatusHeadlineText.Text = p.StatusMessage;
            MainProgressBar.Value = Math.Clamp(p.PercentComplete, 0, 100);
            SpeedStatsText.Text = p.SpeedBytesPerSecond > 0
                ? RcloneCopyEngine.FormatSpeed(p.SpeedBytesPerSecond)
                : (p.Phase == OffloadPhase.Verifying ? "回读校验中" : "--");
            FileCountStatsText.Text = p.TotalFiles > 0 ? $"{p.CompletedFiles} / {p.TotalFiles}" : "0 / 0";

            if (!string.IsNullOrWhiteSpace(p.CurrentFile))
            {
                string bytesInfo = p.TotalBytes > 0
                    ? $"（{OffloadOrchestrator.FormatBytes(p.TransferredBytes)} / {OffloadOrchestrator.FormatBytes(p.TotalBytes)}）"
                    : "";
                CurrentFileText.Text = $"当前处理：{p.CurrentFile} {bytesInfo}";
            }
        });

        try
        {
            var result = await _orchestrator.ExecuteOffloadAsync(
                card,
                _currentMode,
                _settings,
                _selectedDate,
                progress,
                msg => Dispatcher.BeginInvoke(() => AppendLog(msg)),
                _jobCts.Token);

            _lastCompletedJob = result;

            _fileRows.Clear();
            foreach (var f in result.Files)
            {
                _fileRows.Add(new FileRowViewModel(f));
            }

            FileCountStatsText.Text = $"{result.VerifiedCount} / {result.TotalFilesFound}";
            if (result.CreatedModelFolders.Count > 0)
            {
                var groups = result.Files
                    .GroupBy(f => f.CameraModelShort)
                    .Select(g => $"{g.Key}({g.Count()})");
                ModelSummaryText.Text = string.Join(" · ", groups);
            }
            else
            {
                ModelSummaryText.Text = _currentMode == EventMode.SingleDevice ? "单设备根目录" : "--";
            }

            StatusHeadlineText.Text = result.SummaryMessage;
            if (!string.IsNullOrWhiteSpace(result.EjectMessage))
            {
                CurrentFileText.Text = result.EjectMessage;
            }

            UpdateDeleteOriginalsButtonState();

            if (result.EjectedSafely)
            {
                await Task.Delay(500);
                ScanCardsAndMaybeAutoImport(triggerAutoImport: false);
            }
        }
        finally
        {
            _isJobRunning = false;
            _jobCts?.Dispose();
            _jobCts = null;
            CancelJobButton.IsEnabled = false;
            ManualImportButton.IsEnabled = true;

            // If an update finished downloading while copying was in progress, offer install now
            if (!string.IsNullOrEmpty(_downloadedUpdateMsiPath) && _pendingCardQueue.Count == 0)
            {
                PromptAndApplyDownloadedUpdate();
            }
        }
    }

    private void UpdateDeleteOriginalsButtonState()
    {
        if (_lastCompletedJob == null)
        {
            DeleteOriginalsButton.IsEnabled = false;
            return;
        }

        int deletable = _lastCompletedJob.Files.Count(f => f.IsVerified && !f.SourceDeleted && File.Exists(f.SourcePath));
        DeleteOriginalsButton.IsEnabled = deletable > 0 && !_isJobRunning;
        DeleteOriginalsButton.Content = deletable > 0
            ? $"一键删除卡内原文件 ({deletable} 个已校验)"
            : "一键删除卡内原文件 (仅删已校验)";
    }

    private void ModeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isJobRunning)
        {
            System.Windows.MessageBox.Show("当前有导入任务正在进行，请等待完成后再切换模式。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _currentMode = _currentMode == EventMode.SingleDevice ? EventMode.MultiDevice : EventMode.SingleDevice;
        UpdateModeUi();
        AppendLog($"[模式切换] 已切换为：{(_currentMode == EventMode.MultiDevice ? "多设备活动" : "单设备活动")}");
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var win = new SettingsWindow(_settings, _settingsService) { Owner = this };
        if (win.ShowDialog() == true)
        {
            SyncQuickOptionsFromSettings();
            UpdateTargetFolderPreview();
            AppendLog($"[设置已更新] 目标根目录：{_settings.BaseOutputDirectory} | 校验：{_settings.VerifyAfterCopy} ({_settings.HashAlgorithm})");
        }
    }

    private void QuickOption_Changed(object sender, RoutedEventArgs e)
    {
        _settings.VerifyAfterCopy = QuickVerifyCheckBox.IsChecked ?? true;
        _settings.AutoDeleteSourceAfterVerify = QuickAutoCutCheckBox.IsChecked ?? false;
        _settings.AutoEjectInMultiDeviceMode = QuickAutoEjectCheckBox.IsChecked ?? true;
        _settingsService.Save(_settings);
    }

    private void ChangeBaseDirButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择活动文件夹存放根目录（默认桌面）",
            InitialDirectory = _settings.BaseOutputDirectory
        };
        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _settings.BaseOutputDirectory = dialog.FolderName;
            _settingsService.Save(_settings);
            UpdateTargetFolderPreview();
            AppendLog($"[路径修改] 默认保存目录已更改为：{_settings.BaseOutputDirectory}");
        }
    }

    private void OpenTargetFolderButton_Click(object sender, RoutedEventArgs e)
    {
        string dir = SettingsService.GetEventOutputDirectory(_settings, _selectedDate);
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }

    private void FilterDatePicker_SelectedDateChanged(object? sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (FilterDatePicker.SelectedDate.HasValue)
        {
            _selectedDate = FilterDatePicker.SelectedDate.Value.Date;
            UpdateTargetFolderPreview();
        }
    }

    private void RefreshCardsButton_Click(object sender, RoutedEventArgs e)
    {
        _processedMountedCardKeys.Clear();
        _loggedIgnoredDriveKeys.Clear();
        ScanCardsAndMaybeAutoImport(triggerAutoImport: false);
        AppendLog($"[手动刷新] 当前检测到 {_detectedCards.Count} 张相机存储卡。");
    }

    private async void ManualImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isJobRunning) return;
        if (CardsListBox.SelectedItem is not CardDriveInfo selected)
        {
            System.Windows.MessageBox.Show("请先插入并选中一张 SD 或 CFB 存储卡。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        await RunOffloadForCardAsync(selected);
    }

    private async void ManualEjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isJobRunning)
        {
            System.Windows.MessageBox.Show("当前正在拷贝校验，请完成后再安全弹出。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (CardsListBox.SelectedItem is not CardDriveInfo selected)
        {
            System.Windows.MessageBox.Show("请先选中一张需要安全弹出的存储卡。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        StatusHeadlineText.Text = $"正在安全弹出 {selected.DriveNameShort} ...";
        var res = await _ejectService.SafeEjectDriveAsync(
            selected.DriveRoot,
            _settings.CloseLockingAppsOnEject,
            _lastCompletedJob?.Files.Select(f => f.SourcePath),
            msg => Dispatcher.BeginInvoke(() => AppendLog(msg)));

        StatusHeadlineText.Text = res.Message;
        if (res.Success)
        {
            await Task.Delay(500);
            ScanCardsAndMaybeAutoImport(triggerAutoImport: false);
        }
        else
        {
            System.Windows.MessageBox.Show(res.Message, "安全弹出提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void DeleteOriginalsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lastCompletedJob == null || _isJobRunning) return;

        var deletable = _lastCompletedJob.Files
            .Where(f => f.IsVerified && !f.SourceDeleted && File.Exists(f.SourcePath))
            .ToList();

        if (deletable.Count == 0)
        {
            UpdateDeleteOriginalsButtonState();
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            $"确定要删除内存卡中的 {deletable.Count} 个原文件吗？（相当于剪切）\n\n安全保障：仅删除本次已通过回读校验且目标盘完整存在的文件，未校验或失败的文件绝不会被删除。",
            "确认一键删除原文件",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes) return;

        DeleteOriginalsButton.IsEnabled = false;
        int deleted = await Task.Run(() => RcloneCopyEngine.DeleteVerifiedSourceFiles(
            deletable,
            new Progress<OffloadProgress>(p => Dispatcher.BeginInvoke(() =>
            {
                StatusHeadlineText.Text = p.StatusMessage;
                MainProgressBar.Value = p.PercentComplete;
            })),
            msg => Dispatcher.BeginInvoke(() => AppendLog(msg))));

        _fileRows.Clear();
        foreach (var f in _lastCompletedJob.Files)
            _fileRows.Add(new FileRowViewModel(f));

        StatusHeadlineText.Text = $"已安全删除 {deleted} 个已校验的内存卡原文件！";
        AppendLog($"[一键删除] 已安全删除 {deleted}/{deletable.Count} 个卡内原文件。");
        UpdateDeleteOriginalsButtonState();
    }

    private void CancelJobButton_Click(object sender, RoutedEventArgs e)
    {
        _jobCts?.Cancel();
        AppendLog("[用户操作] 正在取消当前导卡任务...");
    }

    private static string BuildCardSessionKey(CardDriveInfo card)
        => $"{card.DriveRoot}|{card.VolumeLabel}|{card.TotalSizeBytes}|{card.PhysicalDiskNumber}";

    private void AppendLog(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _logBuffer.AddLast(line);
        while (_logBuffer.Count > MaxLogLines)
        {
            _logBuffer.RemoveFirst();
        }
        LogTextBox.Text = string.Join(Environment.NewLine, _logBuffer);
        LogTextBox.ScrollToEnd();
    }

    public class FileRowViewModel
    {
        public string FileName { get; }
        public string Kind { get; }
        public string CameraModelShort { get; }
        public DateTime CaptureTime { get; }
        public string SizeMB { get; }
        public string StatusText { get; }
        public string DestinationPath { get; }

        public FileRowViewModel(MediaFileItem item)
        {
            FileName = item.FileName;
            Kind = item.Kind == MediaKind.Photo ? "照片" : "视频";
            CameraModelShort = item.CameraModelShort;
            CaptureTime = item.CaptureTime;
            SizeMB = (item.SizeBytes / (1024.0 * 1024.0)).ToString("F2");
            DestinationPath = item.DestinationPath;
            StatusText = item.Status switch
            {
                FileTransferStatus.Verified => "✓ 校验通过",
                FileTransferStatus.AlreadyExistsVerified => "✓ 已存在并校验",
                FileTransferStatus.DeletedSource => "✓ 已校验并删原件",
                FileTransferStatus.Copying => "拷贝中...",
                FileTransferStatus.Verifying => "校验中...",
                FileTransferStatus.Failed => $"✗ 失败: {item.ErrorMessage}",
                _ => "等待中"
            };
        }
    }
}
