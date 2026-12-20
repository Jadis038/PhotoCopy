using System.Diagnostics;
using LensOffload.Core.Models;

namespace LensOffload.Core.Services;

/// <summary>
/// Orchestrates the complete photographer offload workflow:
/// 1) Creates today's event folder (e.g. "Desktop\2026年1月1日活动")
/// 2) Scans today's photos & videos on the detected SD / CFB card
/// 3) In Multi-Device mode, recognizes each file's camera model (Z8, 5D3, Action4, Pocket3, α6700, Z63, Air3S...) and creates model subfolders
/// 4) Copies via open-source rclone engine + performs default read-back checksum verification
/// 5) Optionally deletes verified original files on the card (cut mode)
/// 6) In Multi-Device mode, automatically safely ejects the card (closing locking user apps if needed) so the photographer can immediately insert the next card
/// </summary>
public class OffloadOrchestrator
{
    private readonly MediaScannerService _scanner;
    private readonly RcloneCopyEngine _copyEngine;
    private readonly SafeEjectService _ejectService;

    public OffloadOrchestrator(
        MediaScannerService? scanner = null,
        RcloneCopyEngine? copyEngine = null,
        SafeEjectService? ejectService = null)
    {
        _scanner = scanner ?? new MediaScannerService();
        _copyEngine = copyEngine ?? new RcloneCopyEngine();
        _ejectService = ejectService ?? new SafeEjectService();
    }

    public async Task<OffloadJobResult> ExecuteOffloadAsync(
        CardDriveInfo card,
        EventMode mode,
        AppSettings settings,
        DateTime? targetDate = null,
        IProgress<OffloadProgress>? progress = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        DateTime date = (targetDate ?? DateTime.Today).Date;
        string rootOutputDir = SettingsService.GetEventOutputDirectory(settings, date);

        var jobResult = new OffloadJobResult
        {
            DriveLetter = card.DriveRoot,
            CardLabel = $"{card.DriveNameShort} ({card.MediaKindDisplay})",
            Mode = mode,
            RootOutputDirectory = rootOutputDir
        };

        try
        {
            // 1. Ensure today's event root directory exists
            Directory.CreateDirectory(rootOutputDir);
            log?.Invoke($"[活动目录] 已就绪: {rootOutputDir}");

            // 2. Scan today's photos & videos on card (and identify camera models in Multi-Device mode)
            bool resolveModels = mode == EventMode.MultiDevice;
            var modelResolver = new CameraModelResolver(settings.CustomCameraAliases);

            progress?.Report(new OffloadProgress
            {
                Phase = OffloadPhase.Scanning,
                DriveLetter = card.DriveRoot,
                StatusMessage = $"正在扫描 {card.DriveNameShort} 中 {date:yyyy年M月d日} 的照片和视频..."
            });

            var mediaFiles = await Task.Run(() => _scanner.ScanMediaForDate(
                card.DriveRoot,
                date,
                resolveModels,
                modelResolver,
                progress,
                ct), ct);

            jobResult.Files = mediaFiles;

            if (mediaFiles.Count == 0)
            {
                sw.Stop();
                jobResult.Elapsed = sw.Elapsed;
                jobResult.Success = true;
                jobResult.SummaryMessage = $"在 {card.DriveNameShort} 中未找到 {date:yyyy年M月d日} 的照片或视频。";
                log?.Invoke($"[扫描完成] {jobResult.SummaryMessage}");

                progress?.Report(new OffloadProgress
                {
                    Phase = OffloadPhase.Completed,
                    DriveLetter = card.DriveRoot,
                    StatusMessage = jobResult.SummaryMessage,
                    PercentComplete = 100
                });
                return jobResult;
            }

            // 3. Assign destination directory (single-device -> rootOutputDir; multi-device -> rootOutputDir\<CameraModel>)
            if (mode == EventMode.MultiDevice)
            {
                var distinctModels = mediaFiles
                    .Select(f => f.CameraModelShort)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(x => x)
                    .ToList();

                foreach (var modelName in distinctModels)
                {
                    string modelDir = Path.Combine(rootOutputDir, modelName);
                    Directory.CreateDirectory(modelDir);
                    jobResult.CreatedModelFolders.Add(modelName);
                }

                foreach (var item in mediaFiles)
                {
                    item.DestinationDirectory = Path.Combine(rootOutputDir, item.CameraModelShort);
                }

                log?.Invoke($"[多设备分类] 已识别机型: {string.Join("、", distinctModels)}，共 {mediaFiles.Count} 个当日素材。");
            }
            else
            {
                foreach (var item in mediaFiles)
                {
                    item.DestinationDirectory = rootOutputDir;
                }
                log?.Invoke($"[单设备导入] 发现 {mediaFiles.Count} 个当日素材，准备直接拷贝到活动目录。");
            }

            // 4. Copy + Default Checksum Verification via open-source rclone engine
            await _copyEngine.CopyAndVerifyAsync(mediaFiles, settings, card.DriveRoot, progress, log, ct);

            jobResult.TotalBytesCopied = mediaFiles.Where(f => f.IsVerified).Sum(f => f.SizeBytes);

            // 5. Auto-delete verified source files if user enabled cut mode
            if (settings.AutoDeleteSourceAfterVerify && jobResult.FailedCount == 0 && jobResult.VerifiedCount > 0)
            {
                log?.Invoke($"[剪切模式] 所有文件校验通过，正在删除内存卡原文件...");
                int deleted = await Task.Run(() => RcloneCopyEngine.DeleteVerifiedSourceFiles(mediaFiles, progress, log), ct);
                log?.Invoke($"[剪切模式] 已安全删除 {deleted} 个原文件。");
            }

            jobResult.Success = jobResult.FailedCount == 0;

            // 6. Auto Safe Eject in Multi-Device Event Mode (only if ALL files succeeded & verified!)
            if (mode == EventMode.MultiDevice && settings.AutoEjectInMultiDeviceMode && jobResult.Success)
            {
                progress?.Report(new OffloadProgress
                {
                    Phase = OffloadPhase.Ejecting,
                    DriveLetter = card.DriveRoot,
                    StatusMessage = $"导入校验完成，正在安全弹出 {card.DriveNameShort}...",
                    PercentComplete = 98
                });

                var ejectRes = await _ejectService.SafeEjectDriveAsync(
                    card.DriveRoot,
                    settings.CloseLockingAppsOnEject,
                    mediaFiles.Select(f => f.SourcePath),
                    log,
                    ct);

                jobResult.EjectedSafely = ejectRes.Success;
                jobResult.EjectMessage = ejectRes.Message;
            }

            sw.Stop();
            jobResult.Elapsed = sw.Elapsed;

            string modeDesc = mode == EventMode.MultiDevice
                ? $"机型分类: {string.Join("/", jobResult.CreatedModelFolders)}"
                : "单设备模式";

            jobResult.SummaryMessage = jobResult.Success
                ? $"完成！共校验通过 {jobResult.VerifiedCount}/{jobResult.TotalFilesFound} 个文件 ({FormatBytes(jobResult.TotalBytesCopied)})，耗时 {sw.Elapsed.TotalSeconds:F1}s（{modeDesc}）"
                : $"部分失败：校验通过 {jobResult.VerifiedCount} 个，失败 {jobResult.FailedCount} 个。为保障安全未弹出存储卡。";

            progress?.Report(new OffloadProgress
            {
                Phase = jobResult.Success ? OffloadPhase.Completed : OffloadPhase.Failed,
                DriveLetter = card.DriveRoot,
                StatusMessage = jobResult.SummaryMessage,
                TotalFiles = jobResult.TotalFilesFound,
                CompletedFiles = jobResult.VerifiedCount,
                TotalBytes = mediaFiles.Sum(f => f.SizeBytes),
                TransferredBytes = jobResult.TotalBytesCopied,
                PercentComplete = 100
            });

            return jobResult;
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            jobResult.Elapsed = sw.Elapsed;
            jobResult.Success = false;
            jobResult.SummaryMessage = "任务已由用户取消。";
            progress?.Report(new OffloadProgress
            {
                Phase = OffloadPhase.Cancelled,
                DriveLetter = card.DriveRoot,
                StatusMessage = jobResult.SummaryMessage
            });
            return jobResult;
        }
        catch (Exception ex)
        {
            sw.Stop();
            jobResult.Elapsed = sw.Elapsed;
            jobResult.Success = false;
            jobResult.SummaryMessage = $"导入发生异常: {ex.Message}";
            log?.Invoke($"[异常] {ex}");
            progress?.Report(new OffloadProgress
            {
                Phase = OffloadPhase.Failed,
                DriveLetter = card.DriveRoot,
                StatusMessage = jobResult.SummaryMessage
            });
            return jobResult;
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
            return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        if (bytes >= 1024L * 1024)
            return $"{bytes / (1024.0 * 1024):F1} MB";
        if (bytes >= 1024L)
            return $"{bytes / 1024.0:F0} KB";
        return $"{bytes} B";
    }
}
