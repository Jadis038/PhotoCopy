namespace LensOffload.Core.Models;

public enum OffloadPhase
{
    Idle,
    Scanning,
    AnalyzingMetadata,
    Copying,
    Verifying,
    DeletingSources,
    Ejecting,
    Completed,
    Failed,
    Cancelled
}

public class OffloadProgress
{
    public OffloadPhase Phase { get; set; }
    public string DriveLetter { get; set; } = string.Empty;
    public string StatusMessage { get; set; } = string.Empty;
    public int TotalFiles { get; set; }
    public int CompletedFiles { get; set; }
    public long TotalBytes { get; set; }
    public long TransferredBytes { get; set; }
    public double SpeedBytesPerSecond { get; set; }
    public double PercentComplete { get; set; }
    public string? CurrentFile { get; set; }
}

public class OffloadJobResult
{
    public string DriveLetter { get; set; } = string.Empty;
    public string CardLabel { get; set; } = string.Empty;
    public EventMode Mode { get; set; }
    public string RootOutputDirectory { get; set; } = string.Empty;
    public List<string> CreatedModelFolders { get; set; } = new();
    public List<MediaFileItem> Files { get; set; } = new();
    public int TotalFilesFound => Files.Count;
    public int VerifiedCount => Files.Count(f => f.IsVerified);
    public int FailedCount => Files.Count(f => f.Status == FileTransferStatus.Failed);
    public int DeletedSourceCount => Files.Count(f => f.SourceDeleted);
    public long TotalBytesCopied { get; set; }
    public TimeSpan Elapsed { get; set; }
    public bool Success { get; set; }
    public bool EjectedSafely { get; set; }
    public string SummaryMessage { get; set; } = string.Empty;
    public string? EjectMessage { get; set; }
}

public class SafeEjectResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public List<string> ClosedProcesses { get; set; } = new();
    public string? VetoReason { get; set; }
}
