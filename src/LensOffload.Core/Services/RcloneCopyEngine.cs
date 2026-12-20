using System.Diagnostics;
using System.Text;
using System.Text.Json;
using LensOffload.Core.Models;

namespace LensOffload.Core.Services;

/// <summary>
/// High-performance open-source copy & read-back checksum verification engine
/// powered by rclone (MIT License, https://github.com/rclone/rclone).
/// Supports multi-threaded transfers, live JSON speed/progress stats, and default post-copy
/// read-back hash verification (XXH3 / BLAKE3 / SHA-256 / MD5 / SHA-1).
/// </summary>
public class RcloneCopyEngine
{
    public string RcloneExecutablePath { get; }

    public RcloneCopyEngine(string? rclonePath = null)
    {
        RcloneExecutablePath = rclonePath ?? LocateRcloneExecutable();
    }

    public static string LocateRcloneExecutable()
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(baseDir, "engine", "rclone.exe"),
            Path.Combine(baseDir, "rclone.exe"),
            Path.Combine(Directory.GetCurrentDirectory(), "engine", "rclone.exe")
        };

        foreach (var path in candidates)
        {
            if (File.Exists(path))
                return path;
        }

        // Dev fallback: walk up to repo root
        var dir = new DirectoryInfo(baseDir);
        while (dir != null)
        {
            var probe = Path.Combine(dir.FullName, "engine", "rclone.exe");
            if (File.Exists(probe))
                return probe;
            dir = dir.Parent;
        }

        return candidates[0];
    }

    public bool IsEngineAvailable => File.Exists(RcloneExecutablePath);

    public async Task CopyAndVerifyAsync(
        List<MediaFileItem> items,
        AppSettings settings,
        string driveLetter,
        IProgress<OffloadProgress>? progress = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        if (items.Count == 0)
            return;

        if (!IsEngineAvailable)
            throw new FileNotFoundException($"找不到开源拷贝引擎 rclone.exe: {RcloneExecutablePath}");

        long grandTotalBytes = items.Sum(i => i.SizeBytes);
        long completedBytesBeforeBatch = 0;
        int completedFilesCount = 0;
        string hashFlag = MapHashName(settings.HashAlgorithm);

        // Assign destination paths & handle filename collisions gracefully
        var batchableItems = new List<MediaFileItem>();
        var renamedSingleItems = new List<MediaFileItem>();
        var assignedDestPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            Directory.CreateDirectory(item.DestinationDirectory);
            string preferredPath = Path.Combine(item.DestinationDirectory, item.FileName);

            if (!assignedDestPaths.Contains(preferredPath))
            {
                // If file already exists on destination with DIFFERENT size, disambiguate so we never overwrite another shot!
                if (File.Exists(preferredPath) && new FileInfo(preferredPath).Length != item.SizeBytes)
                {
                    item.DestinationPath = GenerateUniqueDestPath(item.DestinationDirectory, item.FileName, assignedDestPaths);
                    assignedDestPaths.Add(item.DestinationPath);
                    renamedSingleItems.Add(item);
                }
                else
                {
                    item.DestinationPath = preferredPath;
                    assignedDestPaths.Add(preferredPath);
                    batchableItems.Add(item);
                }
            }
            else
            {
                // Two files from different card folders (e.g. 100NIKON & 101NIKON) have same filename -> disambiguate
                item.DestinationPath = GenerateUniqueDestPath(item.DestinationDirectory, item.FileName, assignedDestPaths);
                assignedDestPaths.Add(item.DestinationPath);
                renamedSingleItems.Add(item);
            }
        }

        // Detect if destination is a mechanical HDD (e.g., i5-7500 + HDD) -> use sequential I/O to prevent disk head thrashing!
        bool destIsHdd = items.Count > 0 && CardDetectionService.IsPathOnMechanicalHdd(items[0].DestinationDirectory);
        int effectiveTransfers = destIsHdd ? 1 : Math.Clamp(settings.ParallelTransfers, 1, 16);
        int effectiveStreams = destIsHdd ? 1 : Math.Clamp(settings.MultiThreadStreams, 1, 16);
        int effectiveCheckers = destIsHdd ? 2 : 8;
        if (destIsHdd)
        {
            log?.Invoke("[性能自适应] 检测到目标盘为机械硬盘 (HDD)，已自动切换为低占用顺序写入模式，避免磁头寻道卡顿。");
        }

        // Group batchable items by (SourceDir, DestDir) so rclone copies directly into DestDir flatly at full parallel speed!
        var batches = batchableItems
            .GroupBy(i => (
                SrcDir: Path.GetDirectoryName(i.SourcePath)!,
                DstDir: i.DestinationDirectory))
            .ToList();

        string tempWorkDir = Path.Combine(Path.GetTempPath(), "LensOffload", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempWorkDir);

        try
        {
            int batchIdx = 0;
            foreach (var batch in batches)
            {
                ct.ThrowIfCancellationRequested();
                batchIdx++;
                var batchItems = batch.ToList();
                long batchBytes = batchItems.Sum(i => i.SizeBytes);

                string listFile = Path.Combine(tempWorkDir, $"files_{batchIdx}.txt");
                await File.WriteAllLinesAsync(listFile, batchItems.Select(i => i.FileName), new UTF8Encoding(false), ct);

                foreach (var it in batchItems)
                    it.Status = FileTransferStatus.Copying;

                log?.Invoke($"[rclone] 正在拷贝批次 {batchIdx}/{batches.Count}: {batchItems.Count} 个文件 -> {batch.Key.DstDir}");

                // 1) COPY via rclone
                var copyArgs = new List<string>
                {
                    "copy",
                    batch.Key.SrcDir,
                    batch.Key.DstDir,
                    "--files-from-raw", listFile,
                    "--no-traverse",
                    $"--transfers={effectiveTransfers}",
                    $"--multi-thread-streams={effectiveStreams}",
                    "--multi-thread-cutoff=64M",
                    "--buffer-size=16M",
                    "--retries=3",
                    "--low-level-retries=5",
                    "--stats=450ms",
                    "--stats-log-level=NOTICE",
                    "--use-json-log"
                };

                int copyExit = await RunRcloneWithProgressAsync(
                    copyArgs,
                    stats =>
                    {
                        long currentTotal = Math.Min(grandTotalBytes, completedBytesBeforeBatch + stats.Bytes);
                        double pct = grandTotalBytes > 0 ? (currentTotal * 100.0 / grandTotalBytes) : 0;
                        progress?.Report(new OffloadProgress
                        {
                            Phase = OffloadPhase.Copying,
                            DriveLetter = driveLetter,
                            StatusMessage = $"正在高速拷贝 ({completedFilesCount + stats.Transfers}/{items.Count}) — {FormatSpeed(stats.Speed)}",
                            TotalFiles = items.Count,
                            CompletedFiles = completedFilesCount + stats.Transfers,
                            TotalBytes = grandTotalBytes,
                            TransferredBytes = currentTotal,
                            SpeedBytesPerSecond = stats.Speed,
                            PercentComplete = pct,
                            CurrentFile = stats.CurrentFile
                        });
                    },
                    log,
                    ct);

                if (copyExit != 0)
                {
                    log?.Invoke($"[rclone] 拷贝批次 {batchIdx} 返回非零状态码 ({copyExit})，将在校验阶段精确核查每个文件。");
                }

                // 2) READ-BACK CHECKSUM VERIFICATION via rclone (enabled by default!)
                if (settings.VerifyAfterCopy)
                {
                    foreach (var it in batchItems)
                        it.Status = FileTransferStatus.Verifying;

                    progress?.Report(new OffloadProgress
                    {
                        Phase = OffloadPhase.Verifying,
                        DriveLetter = driveLetter,
                        StatusMessage = $"正在执行 {settings.HashAlgorithm} 回读校验 ({batchItems.Count} 个文件)...",
                        TotalFiles = items.Count,
                        CompletedFiles = completedFilesCount,
                        TotalBytes = grandTotalBytes,
                        TransferredBytes = completedBytesBeforeBatch + batchBytes,
                        PercentComplete = grandTotalBytes > 0 ? ((completedBytesBeforeBatch + batchBytes) * 100.0 / grandTotalBytes) : 0
                    });

                    await VerifyBatchWithRcloneAsync(
                        batch.Key.SrcDir,
                        batch.Key.DstDir,
                        listFile,
                        hashFlag,
                        effectiveCheckers,
                        batchItems,
                        tempWorkDir,
                        batchIdx,
                        log,
                        ct);
                }
                else
                {
                    foreach (var it in batchItems)
                    {
                        if (File.Exists(it.DestinationPath) && new FileInfo(it.DestinationPath).Length == it.SizeBytes)
                        {
                            it.Status = FileTransferStatus.Verified;
                            it.IsVerified = true;
                        }
                        else
                        {
                            it.Status = FileTransferStatus.Failed;
                            it.ErrorMessage = "目标文件不存在或大小不一致";
                        }
                    }
                }

                completedBytesBeforeBatch += batchBytes;
                completedFilesCount += batchItems.Count;
            }

            // 3) Process any collision-renamed individual files via rclone copyto + hashsum
            foreach (var item in renamedSingleItems)
            {
                ct.ThrowIfCancellationRequested();
                item.Status = FileTransferStatus.Copying;
                log?.Invoke($"[rclone] 处理重名文件: {item.FileName} -> {Path.GetFileName(item.DestinationPath)}");

                var copyToArgs = new List<string>
                {
                    "copyto",
                    item.SourcePath,
                    item.DestinationPath,
                    $"--multi-thread-streams={Math.Clamp(settings.MultiThreadStreams, 1, 16)}",
                    "--multi-thread-cutoff=64M",
                    "--retries=3"
                };

                int exit = await RunRcloneSimpleAsync(copyToArgs, ct);
                if (exit != 0)
                {
                    item.Status = FileTransferStatus.Failed;
                    item.ErrorMessage = $"rclone copyto 失败 (退出码 {exit})";
                    continue;
                }

                if (settings.VerifyAfterCopy)
                {
                    item.Status = FileTransferStatus.Verifying;
                    string? srcHash = await ComputeSingleFileHashAsync(item.SourcePath, hashFlag, ct);
                    string? dstHash = await ComputeSingleFileHashAsync(item.DestinationPath, hashFlag, ct);
                    if (!string.IsNullOrEmpty(srcHash) && string.Equals(srcHash, dstHash, StringComparison.OrdinalIgnoreCase))
                    {
                        item.Status = FileTransferStatus.Verified;
                        item.IsVerified = true;
                    }
                    else
                    {
                        item.Status = FileTransferStatus.Failed;
                        item.ErrorMessage = $"{settings.HashAlgorithm} 校验值不一致 (源:{srcHash} 目标:{dstHash})";
                    }
                }
                else
                {
                    item.Status = FileTransferStatus.Verified;
                    item.IsVerified = true;
                }

                completedBytesBeforeBatch += item.SizeBytes;
                completedFilesCount++;
            }
        }
        finally
        {
            try { Directory.Delete(tempWorkDir, true); } catch { }
        }
    }

    private async Task VerifyBatchWithRcloneAsync(
        string srcDir,
        string dstDir,
        string filesFromPath,
        string hashName,
        int checkers,
        List<MediaFileItem> batchItems,
        string tempWorkDir,
        int batchIdx,
        Action<string>? log,
        CancellationToken ct)
    {
        string sumFile = Path.Combine(tempWorkDir, $"src_{batchIdx}.{hashName}");
        string matchFile = Path.Combine(tempWorkDir, $"match_{batchIdx}.txt");
        string differFile = Path.Combine(tempWorkDir, $"differ_{batchIdx}.txt");
        string missingFile = Path.Combine(tempWorkDir, $"missing_{batchIdx}.txt");
        string errorFile = Path.Combine(tempWorkDir, $"error_{batchIdx}.txt");

        // Step 1: Compute source hashes with rclone hashsum
        var hashArgs = new List<string>
        {
            "hashsum", hashName,
            srcDir,
            "--files-from-raw", filesFromPath,
            "--no-traverse",
            "--output-file", sumFile
        };

        int hashExit = await RunRcloneSimpleAsync(hashArgs, ct);
        if (hashExit != 0 || !File.Exists(sumFile))
        {
            foreach (var it in batchItems)
            {
                it.Status = FileTransferStatus.Failed;
                it.IsVerified = false;
                it.ErrorMessage = $"源文件 {hashName} 校验计算失败 (退出码 {hashExit})";
            }
            return;
        }

        // Step 2: Verify destination files against source hashsum file (reads back every destination byte!)
        var checkArgs = new List<string>
        {
            "check",
            sumFile,
            dstDir,
            "--checkfile", hashName,
            "--one-way",
            "--no-traverse",
            $"--checkers={checkers}",
            "--match", matchFile,
            "--differ", differFile,
            "--missing-on-dst", missingFile,
            "--error", errorFile
        };

        int checkExit = await RunRcloneSimpleAsync(checkArgs, ct);

        var matchedNames = ReadLineSetSafe(matchFile);
        var differNames = ReadLineSetSafe(differFile);
        var missingNames = ReadLineSetSafe(missingFile);
        var errorNames = ReadLineSetSafe(errorFile);

        foreach (var it in batchItems)
        {
            if (matchedNames.Contains(it.FileName))
            {
                it.Status = FileTransferStatus.Verified;
                it.IsVerified = true;
            }
            else if (differNames.Contains(it.FileName))
            {
                it.Status = FileTransferStatus.Failed;
                it.IsVerified = false;
                it.ErrorMessage = $"{hashName.ToUpperInvariant()} 校验失败：目标文件与源文件哈希不一致";
            }
            else if (missingNames.Contains(it.FileName))
            {
                it.Status = FileTransferStatus.Failed;
                it.IsVerified = false;
                it.ErrorMessage = "目标文件缺失";
            }
            else if (errorNames.Contains(it.FileName))
            {
                it.Status = FileTransferStatus.Failed;
                it.IsVerified = false;
                it.ErrorMessage = "校验读取发生 I/O 错误";
            }
            else if (checkExit == 0 && File.Exists(it.DestinationPath))
            {
                it.Status = FileTransferStatus.Verified;
                it.IsVerified = true;
            }
            else
            {
                it.Status = FileTransferStatus.Failed;
                it.IsVerified = false;
                it.ErrorMessage = "校验状态未知";
            }
        }

        int okCount = batchItems.Count(x => x.IsVerified);
        log?.Invoke($"[rclone 校验] {hashName.ToUpperInvariant()} 回读校验完成: {okCount}/{batchItems.Count} 通过。");
    }

    public async Task<string?> ComputeSingleFileHashAsync(string filePath, string hashName, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = RcloneExecutablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("hashsum");
        psi.ArgumentList.Add(hashName);
        psi.ArgumentList.Add(filePath);

        using var proc = Process.Start(psi);
        if (proc == null) return null;

        string output = await proc.StandardOutput.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        if (proc.ExitCode != 0) return null;

        // Format: "<hash>  <filename>"
        var firstLine = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(firstLine)) return null;
        return firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
    }

    /// <summary>
    /// Safely deletes original source files ONLY when IsVerified == true and destination exists.
    /// </summary>
    public static int DeleteVerifiedSourceFiles(
        IEnumerable<MediaFileItem> items,
        IProgress<OffloadProgress>? progress = null,
        Action<string>? log = null)
    {
        var eligible = items.Where(i => i.IsVerified && !i.SourceDeleted && File.Exists(i.SourcePath) && File.Exists(i.DestinationPath)).ToList();
        int deleted = 0;
        int total = eligible.Count;

        for (int idx = 0; idx < total; idx++)
        {
            var item = eligible[idx];
            try
            {
                // Double-check destination file size matches before deleting source!
                if (new FileInfo(item.DestinationPath).Length != item.SizeBytes)
                {
                    log?.Invoke($"[安全保护] 拒绝删除 {item.FileName}：目标文件大小发生变化。");
                    continue;
                }

                // Clear ReadOnly attribute if camera locked the file
                var attrs = File.GetAttributes(item.SourcePath);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(item.SourcePath, attrs & ~FileAttributes.ReadOnly);
                }

                File.Delete(item.SourcePath);
                item.SourceDeleted = true;
                item.Status = FileTransferStatus.DeletedSource;
                deleted++;
            }
            catch (Exception ex)
            {
                log?.Invoke($"[删除失败] 无法删除原文件 {item.FileName}: {ex.Message}");
            }

            progress?.Report(new OffloadProgress
            {
                Phase = OffloadPhase.DeletingSources,
                StatusMessage = $"正在安全删除已校验原文件 ({deleted}/{total})...",
                TotalFiles = total,
                CompletedFiles = idx + 1,
                PercentComplete = total > 0 ? (idx + 1) * 100.0 / total : 100,
                CurrentFile = item.FileName
            });
        }

        return deleted;
    }

    private record RcloneStatsSnapshot(long Bytes, int Transfers, double Speed, string? CurrentFile);

    private async Task<int> RunRcloneWithProgressAsync(
        List<string> args,
        Action<RcloneStatsSnapshot> onStats,
        Action<string>? log,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = RcloneExecutablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 rclone.exe 进程");

        using var reg = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });

        var readErrTask = Task.Run(async () =>
        {
            while (!proc.StandardError.EndOfStream)
            {
                var line = await proc.StandardError.ReadLineAsync();
                if (string.IsNullOrWhiteSpace(line)) continue;
                TryParseRcloneJsonLog(line, onStats, log);
            }
        }, CancellationToken.None);

        var readOutTask = proc.StandardOutput.ReadToEndAsync();
        await proc.WaitForExitAsync(ct);
        await Task.WhenAll(readErrTask, readOutTask);
        return proc.ExitCode;
    }

    private async Task<int> RunRcloneSimpleAsync(List<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = RcloneExecutablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 rclone.exe 进程");
        using var reg = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });

        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync(ct);
        await Task.WhenAll(outTask, errTask);
        return proc.ExitCode;
    }

    private static void TryParseRcloneJsonLog(string line, Action<RcloneStatsSnapshot> onStats, Action<string>? log)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;

            if (root.TryGetProperty("stats", out var statsElem))
            {
                long bytes = statsElem.TryGetProperty("bytes", out var b) ? b.GetInt64() : 0;
                int transfers = statsElem.TryGetProperty("transfers", out var t) ? t.GetInt32() : 0;
                double speed = statsElem.TryGetProperty("speed", out var s) ? s.GetDouble() : 0;
                string? currentFile = null;
                if (statsElem.TryGetProperty("transferring", out var arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0)
                {
                    if (arr[0].TryGetProperty("name", out var nameProp))
                        currentFile = nameProp.GetString();
                }

                onStats(new RcloneStatsSnapshot(bytes, transfers, speed, currentFile));
            }
            else if (root.TryGetProperty("level", out var lvl) && lvl.GetString() == "error")
            {
                if (root.TryGetProperty("msg", out var msg))
                    log?.Invoke($"[rclone 错误] {msg.GetString()}");
            }
        }
        catch
        {
            // Ignore non-JSON log lines
        }
    }

    private static HashSet<string> ReadLineSetSafe(string path)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return set;
        foreach (var line in File.ReadAllLines(path))
        {
            var trimmed = line.Trim();
            if (!string.IsNullOrEmpty(trimmed))
                set.Add(trimmed);
        }
        return set;
    }

    private static string GenerateUniqueDestPath(string destDir, string fileName, HashSet<string> usedPaths)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        int counter = 2;
        while (true)
        {
            string candidate = Path.Combine(destDir, $"{stem}_{counter}{ext}");
            if (!usedPaths.Contains(candidate) && !File.Exists(candidate))
                return candidate;
            counter++;
        }
    }

    public static string MapHashName(VerifyHashAlgorithm algo) => algo switch
    {
        VerifyHashAlgorithm.XXH3 => "xxh3",
        VerifyHashAlgorithm.BLAKE3 => "blake3",
        VerifyHashAlgorithm.SHA256 => "sha256",
        VerifyHashAlgorithm.MD5 => "md5",
        VerifyHashAlgorithm.SHA1 => "sha1",
        _ => "xxh3"
    };

    public static string FormatSpeed(double bytesPerSecond)
    {
        if (bytesPerSecond >= 1024 * 1024 * 1024)
            return $"{bytesPerSecond / (1024 * 1024 * 1024):F2} GB/s";
        if (bytesPerSecond >= 1024 * 1024)
            return $"{bytesPerSecond / (1024 * 1024):F1} MB/s";
        if (bytesPerSecond >= 1024)
            return $"{bytesPerSecond / 1024:F0} KB/s";
        return $"{bytesPerSecond:F0} B/s";
    }
}
