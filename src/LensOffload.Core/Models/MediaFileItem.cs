namespace LensOffload.Core.Models;

public enum MediaKind
{
    Photo,
    Video
}

public enum FileTransferStatus
{
    Pending,
    Copying,
    Verifying,
    Verified,
    AlreadyExistsVerified,
    Failed,
    DeletedSource
}

public class MediaFileItem
{
    public string SourcePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public DateTime CaptureTime { get; set; }
    public MediaKind Kind { get; set; }

    /// <summary>
    /// Raw camera model extracted from EXIF / QuickTime / Sony XML / DJI metadata.
    /// </summary>
    public string? RawCameraModel { get; set; }

    /// <summary>
    /// Normalized concise camera model folder name (e.g. "Z8", "5D3", "Action4", "Pocket3", "α6700", "Z63", "Air3S").
    /// </summary>
    public string CameraModelShort { get; set; } = "未知机型";

    public string DestinationDirectory { get; set; } = string.Empty;
    public string DestinationPath { get; set; } = string.Empty;

    public FileTransferStatus Status { get; set; } = FileTransferStatus.Pending;
    public bool IsVerified { get; set; }
    public bool SourceDeleted { get; set; }
    public string? ErrorMessage { get; set; }
}
