using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LensOffload.Core.Services;

public class UpdateManifest
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("tag")]
    public string Tag { get; set; } = string.Empty;

    [JsonPropertyName("msiFileName")]
    public string MsiFileName { get; set; } = string.Empty;

    [JsonPropertyName("downloadUrl")]
    public string DownloadUrl { get; set; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string? Sha256 { get; set; }

    [JsonPropertyName("notes")]
    public string? Notes { get; set; }
}

public class UpdateCheckResult
{
    public bool HasUpdate { get; set; }
    public Version? CurrentVersion { get; set; }
    public Version? LatestVersion { get; set; }
    public string SourceMirrorUsed { get; set; } = string.Empty;
    public UpdateManifest? Manifest { get; set; }
    public string Message { get; set; } = string.Empty;
}

public class MirrorSpeedResult
{
    public string MirrorName { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public double SpeedBytesPerSecond { get; set; }
    public long LatencyMs { get; set; }
    public bool Success { get; set; }
}

/// <summary>
/// Mirror-first automatic updater for Jadis038/PhotoCopy:
/// 1) Checks GitHub mirrors FIRST (jsDelivr / ghproxy.net / ghfast.top / gh-proxy.com), falling back to GitHub API.
/// 2) When a newer version is found, runs a parallel speed test across multiple download mirrors + GitHub.
/// 3) Automatically downloads the MSI from the fastest mirror, verifies SHA-256 (if provided), and launches seamless MSI upgrade.
/// </summary>
public class AutoUpdateService
{
    public const string RepoOwner = "Jadis038";
    public const string RepoName = "PhotoCopy";

    private static readonly (string Name, string Url)[] ManifestEndpoints =
    {
        ("jsDelivr 镜像", $"https://cdn.jsdelivr.net/gh/{RepoOwner}/{RepoName}@main/update.json"),
        ("ghproxy.net 镜像", $"https://ghproxy.net/https://raw.githubusercontent.com/{RepoOwner}/{RepoName}/main/update.json"),
        ("ghfast.top 镜像", $"https://ghfast.top/https://raw.githubusercontent.com/{RepoOwner}/{RepoName}/main/update.json"),
        ("gh-proxy.com 镜像", $"https://gh-proxy.com/https://raw.githubusercontent.com/{RepoOwner}/{RepoName}/main/update.json"),
        ("GitHub Raw 直连", $"https://raw.githubusercontent.com/{RepoOwner}/{RepoName}/main/update.json")
    };

    private static readonly (string Name, string Prefix)[] DownloadMirrors =
    {
        ("ghproxy.net", "https://ghproxy.net/"),
        ("ghfast.top", "https://ghfast.top/"),
        ("gh-proxy.com", "https://gh-proxy.com/"),
        ("gh.llkk.cc", "https://gh.llkk.cc/"),
        ("GitHub 直连", "")
    };

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(180)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ChongYing-AutoUpdater/1.11");
        return client;
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(
        Version currentVersion,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        var result = new UpdateCheckResult { CurrentVersion = currentVersion };
        UpdateManifest? manifest = null;
        string usedSource = string.Empty;

        // 1. Check mirrors FIRST (fast & avoids GitHub API rate limits)
        foreach (var (name, url) in ManifestEndpoints)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

                using var resp = await SharedHttpClient.GetAsync(url, timeoutCts.Token);
                if (!resp.IsSuccessStatusCode) continue;

                string json = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                var parsed = JsonSerializer.Deserialize<UpdateManifest>(json);
                if (parsed != null && !string.IsNullOrWhiteSpace(parsed.Version) && !string.IsNullOrWhiteSpace(parsed.DownloadUrl))
                {
                    manifest = parsed;
                    usedSource = name;
                    log?.Invoke($"[自动更新] 已通过 {name} 获取最新版本信息：v{parsed.Version}");
                    break;
                }
            }
            catch
            {
                // Try next mirror silently
            }
        }

        // 2. Fallback to GitHub Releases API if manifest unavailable
        if (manifest == null)
        {
            manifest = await TryFetchFromGitHubReleasesApiAsync(ct);
            if (manifest != null)
            {
                usedSource = "GitHub Releases API";
                log?.Invoke($"[自动更新] 已通过 GitHub API 获取最新版本：v{manifest.Version}");
            }
        }

        if (manifest == null || !TryParseCleanVersion(manifest.Version, out var latestVer))
        {
            result.Message = "未能连接更新服务器（离线环境下不影响正常导卡）。";
            return result;
        }

        result.LatestVersion = latestVer;
        result.Manifest = manifest;
        result.SourceMirrorUsed = usedSource;

        var normCurrent = NormalizeVersion(currentVersion);
        var normLatest = NormalizeVersion(latestVer);

        if (normLatest > normCurrent)
        {
            result.HasUpdate = true;
            result.Message = $"发现新版本 v{latestVer.Major}.{latestVer.Minor}（当前 v{currentVersion.Major}.{currentVersion.Minor}）";
        }
        else
        {
            result.HasUpdate = false;
            result.Message = $"当前已是最新版本 v{currentVersion.Major}.{currentVersion.Minor}";
        }

        return result;
    }

    /// <summary>
    /// Runs a parallel micro-range speed test (64 KB probe) across all mirrors and GitHub direct,
    /// returning candidates sorted fastest-first.
    /// </summary>
    public async Task<List<MirrorSpeedResult>> BenchmarkDownloadMirrorsAsync(
        string canonicalGithubUrl,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        var tasks = DownloadMirrors.Select(m => ProbeMirrorAsync(m.Name, m.Prefix + canonicalGithubUrl, ct)).ToList();
        var results = (await Task.WhenAll(tasks)).ToList();

        var ordered = results
            .OrderByDescending(r => r.Success)
            .ThenByDescending(r => r.SpeedBytesPerSecond)
            .ThenBy(r => r.LatencyMs)
            .ToList();

        foreach (var r in ordered.Where(x => x.Success))
        {
            log?.Invoke($"[镜像测速] {r.MirrorName}: {RcloneCopyEngine.FormatSpeed(r.SpeedBytesPerSecond)} (延迟 {r.LatencyMs} ms)");
        }

        return ordered;
    }

    public async Task<string?> DownloadUpdateFromFastestMirrorAsync(
        UpdateManifest manifest,
        IProgress<(double Percent, double SpeedBytesPerSec, string MirrorName)>? progress = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        var benchmark = await BenchmarkDownloadMirrorsAsync(manifest.DownloadUrl, log, ct);
        var candidates = benchmark.Where(b => b.Success).ToList();
        if (candidates.Count == 0)
        {
            // Fallback: try direct URL + first mirror sequentially
            candidates = DownloadMirrors.Select(m => new MirrorSpeedResult
            {
                MirrorName = m.Name,
                Url = m.Prefix + manifest.DownloadUrl,
                Success = true
            }).ToList();
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "ChongYingUpdate");
        Directory.CreateDirectory(tempDir);
        string safeFileName = string.IsNullOrWhiteSpace(manifest.MsiFileName)
            ? $"ChongYing-v{manifest.Version}-win-x64.msi"
            : Path.GetFileName(manifest.MsiFileName);
        string destPath = Path.Combine(tempDir, safeFileName);

        foreach (var mirror in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                log?.Invoke($"[自动更新] 正在从最快节点 [{mirror.MirrorName}] 下载新版本安装包...");
                if (File.Exists(destPath)) File.Delete(destPath);

                using var resp = await SharedHttpClient.GetAsync(mirror.Url, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!resp.IsSuccessStatusCode) continue;

                long totalBytes = resp.Content.Headers.ContentLength ?? -1;
                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fileStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

                byte[] buffer = new byte[81920];
                long readTotal = 0;
                var sw = Stopwatch.StartNew();
                var lastReport = TimeSpan.Zero;

                int bytesRead;
                while ((bytesRead = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                    readTotal += bytesRead;

                    if (sw.Elapsed - lastReport >= TimeSpan.FromMilliseconds(200))
                    {
                        lastReport = sw.Elapsed;
                        double speed = sw.Elapsed.TotalSeconds > 0 ? readTotal / sw.Elapsed.TotalSeconds : 0;
                        double pct = totalBytes > 0 ? (readTotal * 100.0 / totalBytes) : 0;
                        progress?.Report((pct, speed, mirror.MirrorName));
                    }
                }
                await fileStream.FlushAsync(ct);
                fileStream.Close();

                // Verify SHA-256 if manifest includes it
                if (!string.IsNullOrWhiteSpace(manifest.Sha256))
                {
                    string actualSha = await ComputeFileSha256Async(destPath, ct);
                    if (!actualSha.Equals(manifest.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        log?.Invoke($"[自动更新] 节点 [{mirror.MirrorName}] 文件校验不匹配，切换下一镜像...");
                        continue;
                    }
                }

                progress?.Report((100, 0, mirror.MirrorName));
                log?.Invoke($"[自动更新] 下载并校验完成: {destPath}");
                return destPath;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log?.Invoke($"[自动更新] 节点 [{mirror.MirrorName}] 下载失败 ({ex.Message})，尝试下一个镜像...");
            }
        }

        return null;
    }

    public static void LaunchMsiUpgrade(string msiPath)
    {
        // Launch passive MSI upgrade so the installer updates seamlessly and relaunches cleanly
        Process.Start(new ProcessStartInfo
        {
            FileName = "msiexec.exe",
            Arguments = $"/i \"{msiPath}\" /passive /norestart",
            UseShellExecute = true
        });
    }

    private static async Task<MirrorSpeedResult> ProbeMirrorAsync(string name, string url, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Range = new RangeHeaderValue(0, 65535); // 64 KB speed probe

            using var resp = await SharedHttpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode)
                return new MirrorSpeedResult { MirrorName = name, Url = url, Success = false };

            long ttfb = sw.ElapsedMilliseconds;
            var dlSw = Stopwatch.StartNew();
            await using var stream = await resp.Content.ReadAsStreamAsync(timeoutCts.Token);
            byte[] buf = new byte[16384];
            long totalRead = 0;
            while (totalRead < 65536)
            {
                int n = await stream.ReadAsync(buf, timeoutCts.Token);
                if (n <= 0) break;
                totalRead += n;
            }
            dlSw.Stop();

            double speed = dlSw.Elapsed.TotalSeconds > 0.005
                ? totalRead / dlSw.Elapsed.TotalSeconds
                : totalRead / 0.005;

            return new MirrorSpeedResult
            {
                MirrorName = name,
                Url = url,
                LatencyMs = ttfb,
                SpeedBytesPerSecond = speed,
                Success = totalRead > 0
            };
        }
        catch
        {
            return new MirrorSpeedResult { MirrorName = name, Url = url, Success = false };
        }
    }

    private static async Task<UpdateManifest?> TryFetchFromGitHubReleasesApiAsync(CancellationToken ct)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));
            using var resp = await SharedHttpClient.GetAsync(
                $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest", timeoutCts.Token);
            if (!resp.IsSuccessStatusCode) return null;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(timeoutCts.Token));
            var root = doc.RootElement;
            string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                    {
                        string dl = a.TryGetProperty("browser_download_url", out var d) ? d.GetString() ?? "" : "";
                        return new UpdateManifest
                        {
                            Version = tag.TrimStart('v', 'V'),
                            Tag = tag,
                            MsiFileName = name,
                            DownloadUrl = dl,
                            Notes = notes
                        };
                    }
                }
            }
        }
        catch { }
        return null;
    }

    public static bool TryParseCleanVersion(string raw, out Version version)
    {
        string cleaned = raw.Trim().TrimStart('v', 'V');
        return Version.TryParse(cleaned, out version!);
    }

    private static Version NormalizeVersion(Version v)
        => new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));

    private static async Task<string> ComputeFileSha256Async(string path, CancellationToken ct)
    {
        await using var fs = File.OpenRead(path);
        byte[] hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
