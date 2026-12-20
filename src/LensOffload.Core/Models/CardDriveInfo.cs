namespace LensOffload.Core.Models;

public enum CardMediaKind
{
    Unknown,
    SdCard,
    CfExpressTypeB,
    CameraRemovableMedia
}

public enum IgnoredDriveCategory
{
    ExternalHddOrSsd,
    UsbFlashDrive,
    Other
}

public class IgnoredDriveInfo
{
    public string DriveLetter { get; set; } = string.Empty;
    public string VolumeLabel { get; set; } = string.Empty;
    public string DiskModel { get; set; } = string.Empty;
    public IgnoredDriveCategory Category { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public class CardScanReport
{
    public List<CardDriveInfo> CameraCards { get; set; } = new();
    public List<IgnoredDriveInfo> IgnoredExternalDrives { get; set; } = new();
}

public class CardDriveInfo
{
    public string DriveLetter { get; set; } = string.Empty;       // e.g. "E:\\"
    public string VolumeLabel { get; set; } = string.Empty;
    public string FileSystem { get; set; } = string.Empty;
    public long TotalSizeBytes { get; set; }
    public long FreeSpaceBytes { get; set; }
    public string DiskModel { get; set; } = string.Empty;
    public string BusType { get; set; } = string.Empty;
    public string PnpDeviceId { get; set; } = string.Empty;
    public int PhysicalDiskNumber { get; set; } = -1;
    public CardMediaKind MediaKind { get; set; } = CardMediaKind.Unknown;

    /// <summary>
    /// Recognized card/reader brand badge (e.g. "至誉科技", "CHIPFANCER", "TOPSSD", "ZTYLUS", "SanDisk", "Kingston", "Samsung", "Lexar").
    /// </summary>
    public string BrandTag { get; set; } = string.Empty;

    public bool HasCameraDirectory { get; set; }
    public List<string> DetectedCameraDirs { get; set; } = new();
    public string DetectionReason { get; set; } = string.Empty;

    public string DriveRoot => DriveLetter.EndsWith('\\') ? DriveLetter : DriveLetter + "\\";
    public string DriveNameShort => DriveLetter.TrimEnd('\\');

    public string MediaKindDisplay => MediaKind switch
    {
        CardMediaKind.CfExpressTypeB => string.IsNullOrEmpty(BrandTag) ? "CFexpress Type B" : $"{BrandTag} · CFB",
        CardMediaKind.SdCard => string.IsNullOrEmpty(BrandTag) ? "SD 存储卡" : $"{BrandTag} · SD",
        CardMediaKind.CameraRemovableMedia => string.IsNullOrEmpty(BrandTag) ? "相机存储卡" : $"{BrandTag} · 存储卡",
        _ => "可移动存储"
    };

    public string CapacityDisplay
    {
        get
        {
            double gb = TotalSizeBytes / (1024.0 * 1024.0 * 1024.0);
            double usedGb = (TotalSizeBytes - FreeSpaceBytes) / (1024.0 * 1024.0 * 1024.0);
            return $"{usedGb:F1} GB / {gb:F1} GB";
        }
    }
}
