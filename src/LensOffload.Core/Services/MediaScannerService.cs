using LensOffload.Core.Models;

namespace LensOffload.Core.Services;

/// <summary>
/// Scans a detected SD / CFB card for today's (or selected date's) photos and videos,
/// resolves camera models in multi-device mode, and applies folder-level model fallback for untagged videos.
/// </summary>
public class MediaScannerService
{
    private static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".heif", ".heic", ".hif", ".png", ".tif", ".tiff",
        ".dng", ".nef", ".nrw", ".cr2", ".cr3", ".crw", ".arw", ".srf", ".sr2",
        ".raf", ".orf", ".rw2", ".pef", ".srw", ".3fr", ".fff", ".iiq", ".rwl", ".x3f"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".mxf", ".mts", ".m2ts", ".avi", ".mkv",
        ".insv", ".r3d", ".braw", ".nev", ".crm"
    };

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "System Volume Information",
        "$RECYCLE.BIN",
        ".Spotlight-V100",
        ".Trashes",
        ".fseventsd",
        "THMBNL"
    };

    public static bool IsPhotoExtension(string ext) => PhotoExtensions.Contains(ext);
    public static bool IsVideoExtension(string ext) => VideoExtensions.Contains(ext);
    public static bool IsSupportedMediaExtension(string ext) => PhotoExtensions.Contains(ext) || VideoExtensions.Contains(ext);

    public List<MediaFileItem> ScanMediaForDate(
        string cardRootPath,
        DateTime targetDate,
        bool resolveCameraModels,
        CameraModelResolver modelResolver,
        IProgress<OffloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var result = new List<MediaFileItem>();
        var dateOnly = targetDate.Date;

        var candidatePaths = EnumerateMediaFilesSafe(cardRootPath, ct).ToList();
        int totalCandidates = candidatePaths.Count;
        int processed = 0;

        foreach (var filePath in candidatePaths)
        {
            ct.ThrowIfCancellationRequested();
            processed++;

            FileInfo fi;
            try
            {
                fi = new FileInfo(filePath);
                if (!fi.Exists || fi.Length == 0)
                    continue;
            }
            catch
            {
                continue;
            }

            string ext = fi.Extension.ToLowerInvariant();
            var kind = IsPhotoExtension(ext) ? MediaKind.Photo : MediaKind.Video;

            // Fast date check first: most files on a camera card have LastWriteTime in local camera time.
            // To guard against edge cases where EXIF DateTimeOriginal differs from LastWriteTime by 1 day,
            // inspect EXIF if LastWriteTime is within ±1 day of targetDate (or when resolving models).
            DateTime fileWriteTime = fi.LastWriteTime;
            bool withinWindow = Math.Abs((fileWriteTime.Date - dateOnly).TotalDays) <= 1;

            if (!withinWindow)
                continue;

            string? rawModel = null;
            string shortModel = "未知机型";
            DateTime captureTime = fileWriteTime;

            bool needMetadataRead = resolveCameraModels || (kind == MediaKind.Photo && fileWriteTime.Date != dateOnly);
            if (needMetadataRead || kind == MediaKind.Photo)
            {
                var (rm, sm, exifDt) = modelResolver.InspectFile(filePath);
                rawModel = rm;
                shortModel = sm;
                if (exifDt.HasValue)
                {
                    captureTime = exifDt.Value;
                }
            }

            if (captureTime.Date != dateOnly)
                continue;

            result.Add(new MediaFileItem
            {
                SourcePath = filePath,
                FileName = fi.Name,
                Extension = ext,
                SizeBytes = fi.Length,
                CaptureTime = captureTime,
                Kind = kind,
                RawCameraModel = rawModel,
                CameraModelShort = shortModel
            });

            if (processed % 10 == 0 || processed == totalCandidates)
            {
                progress?.Report(new OffloadProgress
                {
                    Phase = resolveCameraModels ? OffloadPhase.AnalyzingMetadata : OffloadPhase.Scanning,
                    DriveLetter = cardRootPath,
                    StatusMessage = $"正在扫描并识别素材 ({processed}/{totalCandidates})，已匹配当日文件 {result.Count} 个...",
                    TotalFiles = totalCandidates,
                    CompletedFiles = processed,
                    PercentComplete = totalCandidates > 0 ? processed * 100.0 / totalCandidates : 0,
                    CurrentFile = fi.Name
                });
            }
        }

        // In Multi-Device mode, apply smart directory/card-level fallback for untagged videos
        // (e.g. if a card has 50 Z8 photos and 2 videos missing EXIF tags, inherit Z8 instead of "未知机型")
        if (resolveCameraModels && result.Count > 0)
        {
            ApplyCardLevelModelFallback(result);
        }

        return result;
    }

    private static void ApplyCardLevelModelFallback(List<MediaFileItem> items)
    {
        // 1. Same parent folder dominant model
        var dirDominant = items
            .Where(i => i.CameraModelShort != "未知机型")
            .GroupBy(i => Path.GetDirectoryName(i.SourcePath) ?? "", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(x => x.CameraModelShort).OrderByDescending(x => x.Count()).First().Key,
                StringComparer.OrdinalIgnoreCase);

        // 2. Whole-card dominant model
        var cardDominant = items
            .Where(i => i.CameraModelShort != "未知机型")
            .GroupBy(i => i.CameraModelShort)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault();

        foreach (var item in items.Where(i => i.CameraModelShort == "未知机型"))
        {
            string dir = Path.GetDirectoryName(item.SourcePath) ?? "";
            if (dirDominant.TryGetValue(dir, out var dirModel))
            {
                item.CameraModelShort = dirModel;
            }
            else if (!string.IsNullOrWhiteSpace(cardDominant))
            {
                item.CameraModelShort = cardDominant;
            }
        }
    }

    private static IEnumerable<string> EnumerateMediaFilesSafe(string rootPath, CancellationToken ct)
    {
        var stack = new Stack<string>();
        stack.Push(rootPath);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string current = stack.Pop();

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                string name = Path.GetFileName(file);
                // Ignore macOS AppleDouble resource fork files (._DSC0001.JPG)
                if (name.StartsWith("._", StringComparison.Ordinal))
                    continue;

                if (IsSupportedMediaExtension(Path.GetExtension(file)))
                {
                    yield return file;
                }
            }

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(current);
            }
            catch
            {
                continue;
            }

            foreach (var dir in subDirs)
            {
                string dirName = Path.GetFileName(dir);
                if (IgnoredDirectories.Contains(dirName) || dirName.StartsWith('.'))
                    continue;
                stack.Push(dir);
            }
        }
    }
}
