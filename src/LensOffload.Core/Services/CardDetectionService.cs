using System.Management;
using System.Text.RegularExpressions;
using LensOffload.Core.Models;
using LensOffload.Core.Native;

namespace LensOffload.Core.Services;

/// <summary>
/// Precision SD & CFexpress Type B (CFB) camera card detector.
/// - Dedicated brand optimization for CFB: CHIPFANCER, ZTYLUS, TOPSSD, 至誉科技 (Exascend) + standard CFB/NVMe bridges.
/// - Dedicated brand optimization for SD: SanDisk, Kingston, Samsung, Lexar + built-in SD/MMC slots & card readers.
/// - Strictly differentiates and ignores External HDDs / Portable SSDs (移动硬盘) and ordinary USB Flash Drives (U盘)
///   during both startup scan and hot-plug monitoring.
/// </summary>
public class CardDetectionService
{
    private const long MaxCommercialCfbBytes = 4_500_000_000_000L; // >4.5 TB on USB Fixed is an external HDD/array, not a CFB card

    private static readonly string[] PrimaryCameraDirs =
    {
        "DCIM",
        "PRIVATE\\M4ROOT",
        "M4ROOT",
        "PRIVATE\\AVCHD",
        "MP_ROOT",
        "XDROOT",
        "AVF_INFO",
        "CONTENTS",
        "CANONMSC",
        "NIKON"
    };

    private static readonly string[] SecondaryCameraDirs = { "MISC", "PRIVATE" };

    // Dedicated CFB brands requested by photographers + official hardware IDs
    private static readonly (string BrandDisplay, string[] Tokens)[] DedicatedCfbBrands =
    {
        ("CHIPFANCER", new[] { "CHIPFANCER", "CF-B", "CHIPF" }),
        ("ZTYLUS", new[] { "ZTYLUS" }),
        ("TOPSSD", new[] { "TOPSSD", "TOP-SSD", "TOPMORE" }),
        ("至誉科技", new[] { "EXASCEND", "EXA-", "ZHIYU", "至誉", "NITRO CF", "ELEMENT CF", "ESSENTIAL CF", "ARCHON" }),
        ("ProGrade", new[] { "PROGRADE" }),
        ("Angelbird", new[] { "ANGELBIRD", "AV PRO CF" }),
        ("Nextorage", new[] { "NEXTORAGE", "NX-B" }),
        ("Delkin", new[] { "DELKIN" }),
        ("Pergear", new[] { "PERGEAR" }),
        ("Sony", new[] { "MRW-G1", "MRW-G2", "CEB-G", "TOUGH CF", "XQD" }),
        ("Lexar", new[] { "LEXAR CF", "DIAMOND CF", "GOLD CF", "SILVER CF", "RW510", "RW550", "WF720" }),
        ("SanDisk", new[] { "SANDISK CF", "PRO-READER", "PRO-CINEMA" }),
        ("Kingston", new[] { "KINGSTON CF" })
    };

    // Dedicated SD card brands
    private static readonly (string BrandDisplay, string[] Tokens)[] DedicatedSdBrands =
    {
        ("SanDisk", new[] { "SANDISK", "EXTREME PRO", "EXTREME", "SDDR-" }),
        ("Kingston", new[] { "KINGSTON", "CANVAS", "MLP", "FCR-" }),
        ("Samsung", new[] { "SAMSUNG", "EVO PLUS", "PRO PLUS", "PRO ULTIMATE" }),
        ("Lexar", new[] { "LEXAR", "RW450", "RW470", "RW310", "RW520", "LRW" }),
        ("Sony", new[] { "SONY", "MRW-S1", "SF-G", "SF-M" }),
        ("ProGrade", new[] { "PROGRADE" }),
        ("Transcend", new[] { "TRANSCEND", "RDF" })
    };

    // Known CFB / NVMe-over-USB bridge chipsets & generic CFB strings
    private static readonly string[] CfbBridgeTokens =
    {
        "CFEXPRESS", "CFB", "CFE", "XQD", "CFAST",
        "RTL9210", "JMS583", "ASM2362", "ASM2364", "VL716", "NVME"
    };

    // Known SD Card Reader bridge chipsets & labels
    private static readonly string[] SdReaderTokens =
    {
        "SDXC", "SDHC", "SD/MMC", "SD READER", "CARD READER", "UHS", "MICROSD",
        "RTS5329", "RTS522", "RTS530", "GL3227", "GL3232", "GL3224", "GL3220",
        "AU6477", "GENERIC- SD", "MULTI-CARD", "USB3.0-CRW", "CRW"
    };

    // Explicit External HDD / Portable SSD denylist (移动硬盘 — MUST NEVER be mistaken for CFB!)
    private static readonly string[] ExternalHddOrSsdDenylist =
    {
        "SEAGATE", "ST1000", "ST2000", "ST3000", "ST4000", "ST5000", "ST8000", "BACKUP PLUS", "ONE TOUCH", "EXPANSION", "BUP ",
        "WD MY PASSPORT", "MY PASSPORT", "WD ELEMENTS", "ELEMENTS ", "MY BOOK", "WDC WD", "WD_BLACK P10", "WD_BLACK P40", "WD_BLACK D",
        "TOSHIBA CANVIO", "CANVIO", "MQ01", "MQ04", "HDTB", "HDTC",
        "HGST", "LACIE", "G-DRIVE", "G-RAID",
        "SAMSUNG PSSD", "PSSD T5", "PSSD T7", "PSSD T9", "PORTABLE SSD T",
        "EXTREME 55AE", "EXTREME PRO 55AF", "PORTABLE SSD", "SANDISK EXTREME SSD",
        "CRUCIAL X6", "CRUCIAL X8", "CRUCIAL X9", "CRUCIAL X10",
        "KINGSTON XS1000", "KINGSTON XS2000",
        "LEXAR SL200", "LEXAR SL500", "LEXAR SL660", "LEXAR ARMOR 700",
        "ORICO HDD", "UGREEN HDD", "SABRENT EC-"
    };

    // Explicit Ordinary USB Flash Drive denylist (普通 U 盘 — MUST NEVER be mistaken for SD card!)
    private static readonly string[] UsbFlashDriveDenylist =
    {
        "DATATRAVELER", "DTSE9", "DT100", "DTMAX", "DTKN", "DTDUO", "DTX",
        "CRUZER", "ULTRA FIT", "ULTRA FLAIR", "ULTRA LUXE", "ULTRA DUAL", "CZ73", "CZ74", "CZ880", "CZ600", "CZ430", "CZ48", "CZ50",
        "BAR PLUS", "FIT PLUS", "DUO PLUS", "MUF-",
        "JUMPDRIVE", "S47", "S75", "S80", "M45", "V40", "V100",
        "USB FLASH", "FLASH DRIVE", "FLASH DISK", "UDISK", "THUMB DRIVE",
        "NETAC", "AIGO", "TECLAST", "HP V2", "KIOXIA U", "PHISON", "ALCOR MICRO USB"
    };

    // Regex matching standard camera DCIM subfolders (e.g. 100NIKON, 100NCZ_8, 100CANON, 100MSDCF, 100MEDIA, DJI_001, 100GOPRO, 100_FUJI, Camera01)
    private static readonly Regex CameraDcimSubfolderRegex = new(
        @"^(\d{3}[A-Z0-9_]{2,}|DJI_\d+|Camera\d+|DCIM)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private record DiskHardwareMeta(int DiskIndex, string Model, string InterfaceType, string MediaType, string PnpDeviceId);

    public List<CardDriveInfo> DetectCameraCards(string? excludedOutputDirectory = null)
        => ScanDrivesDetailed(excludedOutputDirectory).CameraCards;

    public CardScanReport ScanDrivesDetailed(string? excludedOutputDirectory = null)
    {
        var report = new CardScanReport();
        string systemDriveRoot = Path.GetPathRoot(Environment.SystemDirectory)?.ToUpperInvariant() ?? "C:\\";
        string? excludedDriveRoot = null;
        if (!string.IsNullOrWhiteSpace(excludedOutputDirectory))
        {
            excludedDriveRoot = Path.GetPathRoot(Path.GetFullPath(excludedOutputDirectory))?.ToUpperInvariant();
        }

        var diskMetaByIndex = QueryPhysicalDisksViaWmi();

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady)
                    continue;

                if (drive.DriveType is not (DriveType.Removable or DriveType.Fixed))
                    continue;

                string rootUpper = drive.Name.ToUpperInvariant();
                if (rootUpper == systemDriveRoot)
                    continue;

                if (!string.IsNullOrEmpty(excludedDriveRoot) && rootUpper == excludedDriveRoot)
                    continue;

                string letterNoSlash = drive.Name.TrimEnd('\\');
                string volumeDevicePath = $"\\\\.\\{letterNoSlash}";

                int diskNumber = -1;
                if (Win32StorageInterop.TryGetStorageDeviceNumber(volumeDevicePath, out var devNum))
                {
                    diskNumber = (int)devNum.DeviceNumber;
                }

                Win32StorageInterop.TryGetHotplugInfo(volumeDevicePath, out var hotplug);

                uint busType = 0;
                bool removableMedia = false;
                if (diskNumber >= 0)
                {
                    Win32StorageInterop.TryGetStorageBusAndRemovable($"\\\\.\\PhysicalDrive{diskNumber}", out busType, out removableMedia);
                }
                else
                {
                    Win32StorageInterop.TryGetStorageBusAndRemovable(volumeDevicePath, out busType, out removableMedia);
                }

                diskMetaByIndex.TryGetValue(diskNumber, out var wmiDisk);
                string diskModel = wmiDisk?.Model ?? string.Empty;
                string pnpId = wmiDisk?.PnpDeviceId ?? string.Empty;
                string busName = Win32StorageInterop.StorageBusTypeToName(busType);

                // Strictly exclude internal non-hotplug drives (internal SATA/NVMe/RAID system/data disks)
                bool isSdMmcBus = busType is 12 or 13;
                bool isUsbBus = busType == 7 || string.Equals(wmiDisk?.InterfaceType, "USB", StringComparison.OrdinalIgnoreCase);
                bool isExternalOrRemovable =
                    drive.DriveType == DriveType.Removable
                    || removableMedia
                    || isSdMmcBus
                    || isUsbBus
                    || hotplug.DeviceHotplug
                    || hotplug.MediaHotplug
                    || hotplug.MediaRemovable;

                if (!isExternalOrRemovable)
                    continue;

                var eval = EvaluateDriveCandidate(
                    drive.Name,
                    drive.VolumeLabel,
                    drive.DriveFormat,
                    drive.TotalSize,
                    drive.AvailableFreeSpace,
                    drive.DriveType,
                    busType,
                    busName,
                    removableMedia,
                    diskModel,
                    pnpId,
                    diskNumber,
                    drive.RootDirectory.FullName);

                if (eval.Card != null)
                {
                    report.CameraCards.Add(eval.Card);
                }
                else if (eval.Ignored != null)
                {
                    report.IgnoredExternalDrives.Add(eval.Ignored);
                }
            }
            catch
            {
                // Skip unreadable/disconnecting drives
            }
        }

        return report;
    }

    /// <summary>
    /// Core pure-logic classifier (also unit-testable!) that accurately distinguishes:
    /// 1) Dedicated CFB cards (CHIPFANCER / ZTYLUS / TOPSSD / 至誉科技 Exascend / standard CFB readers)
    /// 2) Dedicated SD cards (SanDisk / Kingston / Samsung / Lexar / built-in SD slots / card readers)
    /// 3) External HDDs & Portable SSDs (移动硬盘) -> Ignored
    /// 4) Ordinary USB Flash Drives (普通 U 盘) -> Ignored
    /// </summary>
    public (CardDriveInfo? Card, IgnoredDriveInfo? Ignored) EvaluateDriveCandidate(
        string driveLetter,
        string volumeLabel,
        string fileSystem,
        long totalSizeBytes,
        long freeSpaceBytes,
        DriveType driveType,
        uint busType,
        string busName,
        bool removableMedia,
        string diskModel,
        string pnpId,
        int diskNumber,
        string? inspectRootPath = null,
        List<string>? preScannedCameraDirs = null,
        bool? preScannedHasCameraDcimSubfolder = null)
    {
        string hwText = $"{diskModel} {pnpId} {volumeLabel}".ToUpperInvariant();
        bool isSdMmcBus = busType is 12 or 13;
        bool isCameraFs = fileSystem.Equals("exFAT", StringComparison.OrdinalIgnoreCase)
                          || fileSystem.Equals("FAT32", StringComparison.OrdinalIgnoreCase);

        // Inspect camera directories on disk (or use injected test metadata)
        List<string> primaryDirs;
        bool hasCameraDcimSubfolder;
        if (preScannedCameraDirs != null)
        {
            primaryDirs = preScannedCameraDirs;
            hasCameraDcimSubfolder = preScannedHasCameraDcimSubfolder ?? (primaryDirs.Count > 0);
        }
        else if (!string.IsNullOrEmpty(inspectRootPath))
        {
            (primaryDirs, hasCameraDcimSubfolder) = InspectCameraDirectorySignatures(inspectRootPath);
        }
        else
        {
            primaryDirs = new List<string>();
            hasCameraDcimSubfolder = false;
        }

        bool hasStrongCameraStructure = primaryDirs.Any(d => !d.Equals("DCIM", StringComparison.OrdinalIgnoreCase))
                                        || hasCameraDcimSubfolder;
        bool hasAnyCameraDir = primaryDirs.Count > 0;

        // --- STEP 1: Hard Reject External HDD / Portable SSD (移动硬盘) ---
        if (!isSdMmcBus && MatchesAny(hwText, ExternalHddOrSsdDenylist))
        {
            return (null, new IgnoredDriveInfo
            {
                DriveLetter = driveLetter,
                VolumeLabel = volumeLabel,
                DiskModel = diskModel,
                Category = IgnoredDriveCategory.ExternalHddOrSsd,
                Reason = $"识别为移动硬盘/移动固态 ({diskModel})，已自动排除"
            });
        }

        // Cameras NEVER format SD or CFexpress cards as NTFS!
        if (fileSystem.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
        {
            var cat = driveType == DriveType.Fixed ? IgnoredDriveCategory.ExternalHddOrSsd : IgnoredDriveCategory.UsbFlashDrive;
            return (null, new IgnoredDriveInfo
            {
                DriveLetter = driveLetter,
                VolumeLabel = volumeLabel,
                DiskModel = diskModel,
                Category = cat,
                Reason = $"文件系统为 NTFS（相机存储卡仅使用 exFAT/FAT32），判定为{(cat == IgnoredDriveCategory.ExternalHddOrSsd ? "移动硬盘" : "普通 U 盘")}并忽略"
            });
        }

        if (driveType == DriveType.Fixed && totalSizeBytes > MaxCommercialCfbBytes)
        {
            return (null, new IgnoredDriveInfo
            {
                DriveLetter = driveLetter,
                VolumeLabel = volumeLabel,
                DiskModel = diskModel,
                Category = IgnoredDriveCategory.ExternalHddOrSsd,
                Reason = $"容量超过 4TB ({totalSizeBytes / (1024.0 * 1024 * 1024 * 1024):F1} TB)，判定为移动硬盘并忽略"
            });
        }

        // --- STEP 2: Hard Reject Ordinary USB Flash Drives (普通 U 盘) ---
        if (!isSdMmcBus && MatchesAny(hwText, UsbFlashDriveDenylist))
        {
            return (null, new IgnoredDriveInfo
            {
                DriveLetter = driveLetter,
                VolumeLabel = volumeLabel,
                DiskModel = diskModel,
                Category = IgnoredDriveCategory.UsbFlashDrive,
                Reason = $"识别为普通 U 盘 ({diskModel})，已自动排除"
            });
        }

        // --- STEP 3: Dedicated CFB Brand & Bridge Identification ---
        string? cfbBrand = MatchBrand(hwText, DedicatedCfbBrands);
        bool matchesCfbBridge = MatchesAny(hwText, CfbBridgeTokens);
        string? sdBrand = MatchBrand(hwText, DedicatedSdBrands);
        bool matchesSdReader = isSdMmcBus || MatchesAny(hwText, SdReaderTokens);

        // Priority A: Explicitly optimized CFB brands (CHIPFANCER / ZTYLUS / TOPSSD / 至誉科技 Exascend / ProGrade / Angelbird / Nextorage / Delkin / Sony MRW-G)
        bool isPriorityCfbBrand = cfbBrand is "CHIPFANCER" or "ZTYLUS" or "TOPSSD" or "至誉科技" or "ProGrade" or "Angelbird" or "Nextorage" or "Delkin" or "Pergear";

        if (isPriorityCfbBrand && isCameraFs && (hasAnyCameraDir || matchesCfbBridge || driveType == DriveType.Fixed || removableMedia))
        {
            return (BuildCardInfo(
                driveLetter, volumeLabel, fileSystem, totalSizeBytes, freeSpaceBytes,
                diskModel, busName, pnpId, diskNumber,
                CardMediaKind.CfExpressTypeB, cfbBrand!, primaryDirs,
                hasAnyCameraDir
                    ? $"精准识别 {cfbBrand} CFB 卡 ({string.Join(", ", primaryDirs)})"
                    : $"精准识别 {cfbBrand} 专用 CFB 存储卡 ({fileSystem})"), null);
        }

        // Priority B: NVMe-over-USB / Thunderbolt Fixed disk CFB reader (distinguished from external HDD by exFAT/FAT32 + strict camera directory structure + bridge/brand)
        if (driveType == DriveType.Fixed && isCameraFs)
        {
            if (hasStrongCameraStructure || (hasAnyCameraDir && (matchesCfbBridge || cfbBrand != null)))
            {
                string brand = cfbBrand ?? sdBrand ?? "";
                return (BuildCardInfo(
                    driveLetter, volumeLabel, fileSystem, totalSizeBytes, freeSpaceBytes,
                    diskModel, busName, pnpId, diskNumber,
                    CardMediaKind.CfExpressTypeB, brand, primaryDirs,
                    $"精准识别 CFexpress Type B 读卡器 ({string.Join(", ", primaryDirs)})"), null);
            }

            // Fixed USB disk with NO camera folder structure and NOT a known CFB brand -> External SSD/HDD!
            return (null, new IgnoredDriveInfo
            {
                DriveLetter = driveLetter,
                VolumeLabel = volumeLabel,
                DiskModel = diskModel,
                Category = IgnoredDriveCategory.ExternalHddOrSsd,
                Reason = $"外接固定磁盘且无相机目录结构，判定为移动硬盘/固态并忽略 ({diskModel})"
            });
        }

        // Priority C: Built-in SD/MMC bus OR Dedicated SD brands (SanDisk / Kingston / Samsung / Lexar) OR Card Reader
        if (isSdMmcBus)
        {
            if (isCameraFs && (hasAnyCameraDir || totalSizeBytes > 0))
            {
                string brand = sdBrand ?? "";
                return (BuildCardInfo(
                    driveLetter, volumeLabel, fileSystem, totalSizeBytes, freeSpaceBytes,
                    diskModel, busName, pnpId, diskNumber,
                    CardMediaKind.SdCard, brand, primaryDirs,
                    hasAnyCameraDir
                        ? $"内置 SD 卡槽 ({string.Join(", ", primaryDirs)})"
                        : $"内置 SD/MMC 卡槽 ({fileSystem})"), null);
            }
        }

        // USB Removable media: distinguish SD Card Reader vs ordinary USB Flash Drive!
        if (driveType == DriveType.Removable && isCameraFs)
        {
            // If it's a CFB card reader reporting as Removable (some readers report Removable!)
            if (cfbBrand != null || matchesCfbBridge)
            {
                if (hasAnyCameraDir || isPriorityCfbBrand)
                {
                    return (BuildCardInfo(
                        driveLetter, volumeLabel, fileSystem, totalSizeBytes, freeSpaceBytes,
                        diskModel, busName, pnpId, diskNumber,
                        CardMediaKind.CfExpressTypeB, cfbBrand ?? "", primaryDirs,
                        $"精准识别 CFB 存储卡 ({string.Join(", ", primaryDirs)})"), null);
                }
            }

            // Genuine SD card: MUST have camera card folder structure (DCIM with camera subfolder, M4ROOT, NIKON, CANONMSC, etc.)
            // OR be an explicit SD card reader with camera dir — this eliminates false positives on ordinary U盘!
            if (hasStrongCameraStructure || (matchesSdReader && hasAnyCameraDir))
            {
                string brand = sdBrand ?? "";
                string tag = string.IsNullOrEmpty(brand) ? "SD 卡" : $"{brand} SD 卡";
                return (BuildCardInfo(
                    driveLetter, volumeLabel, fileSystem, totalSizeBytes, freeSpaceBytes,
                    diskModel, busName, pnpId, diskNumber,
                    CardMediaKind.SdCard, brand, primaryDirs,
                    $"精准识别 {tag} ({string.Join(", ", primaryDirs)})"), null);
            }

            // Removable USB drive without camera directory structure -> Ordinary USB Flash Drive (普通 U 盘)!
            return (null, new IgnoredDriveInfo
            {
                DriveLetter = driveLetter,
                VolumeLabel = volumeLabel,
                DiskModel = diskModel,
                Category = IgnoredDriveCategory.UsbFlashDrive,
                Reason = $"未检测到相机目录结构 (DCIM/M4ROOT 等)，判定为普通 U 盘并忽略 ({diskModel})"
            });
        }

        return (null, null);
    }

    /// <summary>
    /// Detects whether the destination path resides on a mechanical HDD (MediaType = 3) so rclone
    /// can switch to HDD-friendly sequential writes on older PCs (e.g. Intel i5-7500 + HDD + 8GB RAM).
    /// </summary>
    public static bool IsPathOnMechanicalHdd(string targetPath)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(targetPath));
            if (string.IsNullOrWhiteSpace(root)) return false;
            string volPath = $"\\\\.\\{root.TrimEnd('\\')}";
            if (!Win32StorageInterop.TryGetStorageDeviceNumber(volPath, out var devNum))
                return false;

            using var searcher = new ManagementObjectSearcher(
                @"\\.\root\Microsoft\Windows\Storage",
                $"SELECT MediaType FROM MSFT_PhysicalDisk WHERE DeviceId = '{devNum.DeviceNumber}'");
            foreach (ManagementObject obj in searcher.Get())
            {
                if (obj["MediaType"] != null)
                {
                    int mediaType = Convert.ToInt32(obj["MediaType"]);
                    // MSFT_PhysicalDisk.MediaType: 3 = HDD, 4 = SSD, 5 = SCM
                    return mediaType == 3;
                }
            }
        }
        catch
        {
            // Fallback gracefully
        }
        return false;
    }

    private static CardDriveInfo BuildCardInfo(
        string driveLetter,
        string volumeLabel,
        string fileSystem,
        long totalSizeBytes,
        long freeSpaceBytes,
        string diskModel,
        string busName,
        string pnpId,
        int diskNumber,
        CardMediaKind mediaKind,
        string brandTag,
        List<string> detectedDirs,
        string reason)
    {
        return new CardDriveInfo
        {
            DriveLetter = driveLetter,
            VolumeLabel = string.IsNullOrWhiteSpace(volumeLabel) ? "未命名存储卡" : volumeLabel,
            FileSystem = fileSystem,
            TotalSizeBytes = totalSizeBytes,
            FreeSpaceBytes = freeSpaceBytes,
            DiskModel = string.IsNullOrWhiteSpace(diskModel) ? $"{busName} 存储设备" : diskModel,
            BusType = busName,
            PnpDeviceId = pnpId,
            PhysicalDiskNumber = diskNumber,
            MediaKind = mediaKind,
            BrandTag = brandTag,
            HasCameraDirectory = detectedDirs.Count > 0,
            DetectedCameraDirs = detectedDirs,
            DetectionReason = reason
        };
    }

    private static (List<string> PrimaryDirs, bool HasCameraDcimSubfolder) InspectCameraDirectorySignatures(string rootPath)
    {
        var found = new List<string>();
        bool hasCameraDcimSub = false;

        foreach (var relDir in PrimaryCameraDirs)
        {
            try
            {
                var full = Path.Combine(rootPath, relDir);
                if (Directory.Exists(full))
                {
                    found.Add(relDir);
                    if (relDir.Equals("DCIM", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var sub in Directory.EnumerateDirectories(full))
                        {
                            string subName = Path.GetFileName(sub);
                            if (CameraDcimSubfolderRegex.IsMatch(subName))
                            {
                                hasCameraDcimSub = true;
                                break;
                            }
                        }
                        // Also count DCIM containing camera media directly (e.g. some action cams)
                        if (!hasCameraDcimSub)
                        {
                            hasCameraDcimSub = Directory.EnumerateFiles(full, "*.*", SearchOption.AllDirectories)
                                .Take(20)
                                .Any(f => MediaScannerService.IsSupportedMediaExtension(Path.GetExtension(f)));
                        }
                    }
                }
            }
            catch { }
        }

        if (found.Count == 0)
        {
            foreach (var sec in SecondaryCameraDirs)
            {
                try
                {
                    if (Directory.Exists(Path.Combine(rootPath, sec)))
                        found.Add(sec);
                }
                catch { }
            }
        }

        return (found, hasCameraDcimSub);
    }

    private static string? MatchBrand(string upperText, (string BrandDisplay, string[] Tokens)[] brands)
    {
        foreach (var (display, tokens) in brands)
        {
            foreach (var token in tokens)
            {
                if (upperText.Contains(token, StringComparison.OrdinalIgnoreCase))
                    return display;
            }
        }
        return null;
    }

    private static bool MatchesAny(string text, string[] keywords)
    {
        foreach (var kw in keywords)
        {
            if (text.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static Dictionary<int, DiskHardwareMeta> QueryPhysicalDisksViaWmi()
    {
        var dict = new Dictionary<int, DiskHardwareMeta>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Index, Model, InterfaceType, MediaType, PNPDeviceID FROM Win32_DiskDrive");
            foreach (ManagementObject obj in searcher.Get())
            {
                if (obj["Index"] == null) continue;
                int index = Convert.ToInt32(obj["Index"]);
                string model = obj["Model"]?.ToString()?.Trim() ?? string.Empty;
                string iface = obj["InterfaceType"]?.ToString()?.Trim() ?? string.Empty;
                string media = obj["MediaType"]?.ToString()?.Trim() ?? string.Empty;
                string pnp = obj["PNPDeviceID"]?.ToString()?.Trim() ?? string.Empty;
                dict[index] = new DiskHardwareMeta(index, model, iface, media, pnp);
            }
        }
        catch { }
        return dict;
    }
}
