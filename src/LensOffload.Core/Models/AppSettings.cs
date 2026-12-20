using System.Text.Json.Serialization;

namespace LensOffload.Core.Models;

public enum EventMode
{
    SingleDevice = 0,
    MultiDevice = 1
}

public enum VerifyHashAlgorithm
{
    XXH3,
    SHA256,
    MD5,
    SHA1,
    BLAKE3
}

public class AppSettings
{
    /// <summary>
    /// Base destination directory. Defaults to user Desktop.
    /// </summary>
    public string BaseOutputDirectory { get; set; } =
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    /// <summary>
    /// Whether checksum verification is enabled (default: true).
    /// </summary>
    public bool VerifyAfterCopy { get; set; } = true;

    /// <summary>
    /// Hash algorithm used by rclone verification (default: XXH3 for maximum CFB/SD speed).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public VerifyHashAlgorithm HashAlgorithm { get; set; } = VerifyHashAlgorithm.XXH3;

    /// <summary>
    /// Auto-delete verified source files on the card after copy+verify completes (cut mode).
    /// Users can also trigger one-click delete manually after offloading.
    /// </summary>
    public bool AutoDeleteSourceAfterVerify { get; set; } = false;

    /// <summary>
    /// Auto-start offloading immediately when a camera card is detected.
    /// </summary>
    public bool AutoStartOnCardDetected { get; set; } = true;

    /// <summary>
    /// Auto-eject card safely after multi-device offload completes.
    /// </summary>
    public bool AutoEjectInMultiDeviceMode { get; set; } = true;

    /// <summary>
    /// Attempt to close user applications locking the drive when safe eject is vetoed.
    /// Never closes itself or Windows critical processes; avoids forced dismount.
    /// </summary>
    public bool CloseLockingAppsOnEject { get; set; } = true;

    /// <summary>
    /// Number of parallel rclone transfers.
    /// </summary>
    public int ParallelTransfers { get; set; } = 4;

    /// <summary>
    /// Multi-thread streams for large video files (>64MB).
    /// </summary>
    public int MultiThreadStreams { get; set; } = 4;

    /// <summary>
    /// Optional custom camera model alias mappings (raw EXIF/metadata token -> short folder name).
    /// </summary>
    public Dictionary<string, string> CustomCameraAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Folder suffix appended to date, e.g. "活动" -> "2026年1月1日活动".
    /// </summary>
    public string EventFolderSuffix { get; set; } = "活动";

    /// <summary>
    /// Check GitHub mirrors & releases on startup and auto-download newer versions.
    /// </summary>
    public bool AutoCheckUpdatesOnStartup { get; set; } = true;
}
