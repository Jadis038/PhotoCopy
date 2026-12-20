using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using LensOffload.Core.Models;
using LensOffload.Core.Native;

namespace LensOffload.Core.Services;

/// <summary>
/// Safely ejects SD / CFexpress Type B (CFB) cards.
/// If Windows vetoes removal because files/folders are in use ("设备正在使用"),
/// this service gracefully closes File Explorer windows browsing that drive and
/// closes user-space locking applications discovered via Restart Manager & process inspection,
/// while NEVER closing itself or critical Windows system processes, and avoiding forced dismount.
/// </summary>
public class SafeEjectService
{
    private static readonly HashSet<string> ProtectedSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "svchost", "explorer", "dwm", "fontdrvhost",
        "sihost", "taskhostw", "ctfmon", "RuntimeBroker", "ShellExperienceHost",
        "StartMenuExperienceHost", "SearchHost", "SearchIndexer", "SearchApp",
        "MsMpEng", "NisSrv", "SecurityHealthService", "audiodg", "spoolsv",
        "conhost", "WmiPrvSE", "dllhost", "ApplicationFrameHost", "TextInputHost"
    };

    public async Task<SafeEjectResult> SafeEjectDriveAsync(
        string driveLetter,
        bool closeLockingApps = true,
        IEnumerable<string>? recentlyAccessedPaths = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        var result = new SafeEjectResult();
        string root = driveLetter.EndsWith('\\') ? driveLetter : driveLetter + "\\";
        string letterNoSlash = root.TrimEnd('\\'); // e.g. "E:"
        string volumeDevicePath = $"\\\\.\\{letterNoSlash}";

        log?.Invoke($"[安全弹出] 准备安全弹出 {letterNoSlash} ...");

        // Ensure GC / file handles from our own process are released
        GC.Collect();
        GC.WaitForPendingFinalizers();
        await Task.Delay(350, ct);

        // Flush filesystem buffers cleanly if possible
        TryFlushVolume(volumeDevicePath);

        // Attempt 1: Standard clean PnP device eject (same path as Windows "Safely Remove Hardware")
        if (TryPnpEject(letterNoSlash, out string? vetoReason, log))
        {
            result.Success = true;
            result.Message = $"已安全弹出 {letterNoSlash}，现在可安全拔卡并插入下一张卡。";
            log?.Invoke($"[安全弹出] {result.Message}");
            return result;
        }

        log?.Invoke($"[安全弹出] 首次弹出被阻止: {vetoReason ?? "设备正在使用"}");

        if (closeLockingApps)
        {
            // Step A: Close any Windows File Explorer windows currently open on this drive (never kill explorer.exe!)
            int closedExplorerWindows = CloseExplorerWindowsForDrive(root, log);
            if (closedExplorerWindows > 0)
            {
                result.ClosedProcesses.Add($"文件资源管理器窗口 x{closedExplorerWindows}");
            }

            // Step B: Find and close user-space applications locking files on this drive (never self, never system!)
            var closedApps = await CloseLockingUserProcessesAsync(root, recentlyAccessedPaths, log, ct);
            result.ClosedProcesses.AddRange(closedApps);

            // Give OS time to release handles after apps exit
            await Task.Delay(800, ct);

            // Retry clean PnP eject up to 3 times with backoff (NO forced dismount!)
            for (int attempt = 2; attempt <= 4; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                TryFlushVolume(volumeDevicePath);

                if (TryPnpEject(letterNoSlash, out vetoReason, log))
                {
                    result.Success = true;
                    result.Message = result.ClosedProcesses.Count > 0
                        ? $"已关闭占用程序 ({string.Join("、", result.ClosedProcesses)}) 并安全弹出 {letterNoSlash}。"
                        : $"已安全弹出 {letterNoSlash}。";
                    log?.Invoke($"[安全弹出] {result.Message}");
                    return result;
                }

                // Try clean lock + media eject (for multi-slot card readers where reader stays attached and media ejects)
                if (TryCleanLockAndMediaEject(volumeDevicePath, log))
                {
                    result.Success = true;
                    result.Message = $"已通过媒体安全弹出方式卸载 {letterNoSlash}，可安全拔卡。";
                    log?.Invoke($"[安全弹出] {result.Message}");
                    return result;
                }

                log?.Invoke($"[安全弹出] 第 {attempt} 次尝试仍被占用 ({vetoReason ?? "设备忙"})，等待重试...");
                await Task.Delay(1000, ct);
            }
        }
        else
        {
            // Still try clean non-forced lock+eject once for multi-slot readers
            if (TryCleanLockAndMediaEject(volumeDevicePath, log))
            {
                result.Success = true;
                result.Message = $"已安全弹出 {letterNoSlash}。";
                return result;
            }
        }

        // Did NOT force-dismount! Report cleanly so user can inspect and retry.
        result.Success = false;
        result.VetoReason = vetoReason ?? "仍有程序或系统服务正在使用此存储卡";
        result.Message = $"未能安全弹出 {letterNoSlash}（为保护数据安全未执行强制弹出）。原因：{result.VetoReason}。请检查后点击“重试安全弹出”。";
        log?.Invoke($"[安全弹出] {result.Message}");
        return result;
    }

    private static void TryFlushVolume(string volumeDevicePath)
    {
        try
        {
            using var h = Win32StorageInterop.CreateFileW(
                volumeDevicePath,
                Win32StorageInterop.GENERIC_READ | Win32StorageInterop.GENERIC_WRITE,
                Win32StorageInterop.FILE_SHARE_READ | Win32StorageInterop.FILE_SHARE_WRITE,
                IntPtr.Zero,
                Win32StorageInterop.OPEN_EXISTING,
                0,
                IntPtr.Zero);
            if (!h.IsInvalid)
            {
                Win32StorageInterop.FlushFileBuffers(h);
            }
        }
        catch { }
    }

    private static bool TryPnpEject(string letterNoSlash, out string? vetoReason, Action<string>? log)
    {
        vetoReason = null;
        string volumeDevicePath = $"\\\\.\\{letterNoSlash}";

        if (!Win32StorageInterop.TryGetStorageDeviceNumber(volumeDevicePath, out var targetDevNum))
        {
            // Volume may already be unmounted / gone!
            if (!Directory.Exists(letterNoSlash + "\\"))
                return true;
            vetoReason = "无法获取存储设备编号";
            return false;
        }

        uint diskDevInst = FindDiskDevInst(targetDevNum.DeviceNumber);
        if (diskDevInst == 0)
        {
            vetoReason = "无法定位设备的 PnP 实例节点";
            return false;
        }

        // Walk up to the removable parent device (e.g. USB Mass Storage / Card Reader parent)
        uint ejectTarget = FindBestEjectableDevInst(diskDevInst);

        var vetoNameBuf = new StringBuilder(512);
        uint cr = Win32StorageInterop.CM_Request_Device_EjectW(
            ejectTarget,
            out var vetoType,
            vetoNameBuf,
            (uint)vetoNameBuf.Capacity,
            0);

        if (cr == Win32StorageInterop.CR_SUCCESS)
        {
            return true;
        }

        // If parent eject wasn't supported (e.g. multi-slot USB reader hub), try ejecting the disk node itself
        if (ejectTarget != diskDevInst)
        {
            vetoNameBuf.Clear();
            cr = Win32StorageInterop.CM_Request_Device_EjectW(
                diskDevInst,
                out vetoType,
                vetoNameBuf,
                (uint)vetoNameBuf.Capacity,
                0);
            if (cr == Win32StorageInterop.CR_SUCCESS)
                return true;
        }

        string vetoName = vetoNameBuf.ToString().Trim();
        vetoReason = string.IsNullOrWhiteSpace(vetoName)
            ? $"PnP 阻止 ({vetoType}, 代码 0x{cr:X})"
            : $"{vetoType}: {vetoName}";
        return false;
    }

    /// <summary>
    /// Clean non-forced media eject: locks volume cleanly (fails cleanly if any handle is open; NEVER forces dismount!),
    /// allows media removal, and sends IOCTL_STORAGE_EJECT_MEDIA.
    /// </summary>
    private static bool TryCleanLockAndMediaEject(string volumeDevicePath, Action<string>? log)
    {
        try
        {
            using var h = Win32StorageInterop.CreateFileW(
                volumeDevicePath,
                Win32StorageInterop.GENERIC_READ | Win32StorageInterop.GENERIC_WRITE,
                Win32StorageInterop.FILE_SHARE_READ | Win32StorageInterop.FILE_SHARE_WRITE,
                IntPtr.Zero,
                Win32StorageInterop.OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (h.IsInvalid) return false;

            // FSCTL_LOCK_VOLUME ONLY succeeds when zero external open handles exist on the volume!
            bool locked = Win32StorageInterop.DeviceIoControl(
                h, Win32StorageInterop.FSCTL_LOCK_VOLUME,
                IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);

            if (!locked)
            {
                // Volume still has open handles -> do NOT force dismount!
                return false;
            }

            try
            {
                // Allow media removal
                var pmr = new Win32StorageInterop.PREVENT_MEDIA_REMOVAL { PreventMediaRemoval = false };
                IntPtr pmrPtr = Marshal.AllocHGlobal(Marshal.SizeOf<Win32StorageInterop.PREVENT_MEDIA_REMOVAL>());
                try
                {
                    Marshal.StructureToPtr(pmr, pmrPtr, false);
                    Win32StorageInterop.DeviceIoControl(
                        h, Win32StorageInterop.IOCTL_STORAGE_MEDIA_REMOVAL,
                        pmrPtr, (uint)Marshal.SizeOf<Win32StorageInterop.PREVENT_MEDIA_REMOVAL>(),
                        IntPtr.Zero, 0, out _, IntPtr.Zero);
                }
                finally
                {
                    Marshal.FreeHGlobal(pmrPtr);
                }

                // Eject media
                bool ejected = Win32StorageInterop.DeviceIoControl(
                    h, Win32StorageInterop.IOCTL_STORAGE_EJECT_MEDIA,
                    IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);

                return ejected;
            }
            finally
            {
                Win32StorageInterop.DeviceIoControl(
                    h, Win32StorageInterop.FSCTL_UNLOCK_VOLUME,
                    IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
            }
        }
        catch
        {
            return false;
        }
    }

    private static uint FindDiskDevInst(uint targetDeviceNumber)
    {
        Guid diskGuid = Win32StorageInterop.GUID_DEVINTERFACE_DISK;
        IntPtr hDevInfo = Win32StorageInterop.SetupDiGetClassDevsW(
            ref diskGuid,
            null,
            IntPtr.Zero,
            Win32StorageInterop.DIGCF_PRESENT | Win32StorageInterop.DIGCF_DEVICEINTERFACE);

        if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
            return 0;

        try
        {
            uint index = 0;
            while (true)
            {
                var ifaceData = new Win32StorageInterop.SP_DEVICE_INTERFACE_DATA
                {
                    cbSize = (uint)Marshal.SizeOf<Win32StorageInterop.SP_DEVICE_INTERFACE_DATA>()
                };

                if (!Win32StorageInterop.SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref diskGuid, index, ref ifaceData))
                    break;
                index++;

                var devInfoData = new Win32StorageInterop.SP_DEVINFO_DATA
                {
                    cbSize = (uint)Marshal.SizeOf<Win32StorageInterop.SP_DEVINFO_DATA>()
                };

                Win32StorageInterop.SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifaceData, IntPtr.Zero, 0, out uint reqSize, ref devInfoData);
                if (reqSize == 0) continue;

                IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                try
                {
                    // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W is 8 on x64, 6 on x86
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (Win32StorageInterop.SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifaceData, detailBuf, reqSize, out _, ref devInfoData))
                    {
                        string devicePath = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4)) ?? string.Empty;
                        if (Win32StorageInterop.TryGetStorageDeviceNumber(devicePath, out var num)
                            && num.DeviceNumber == targetDeviceNumber)
                        {
                            return devInfoData.DevInst;
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            Win32StorageInterop.SetupDiDestroyDeviceInfoList(hDevInfo);
        }

        return 0;
    }

    private static uint FindBestEjectableDevInst(uint diskDevInst)
    {
        uint current = diskDevInst;
        // Walk up up to 2 levels looking for the removable USB/card-reader device node
        for (int depth = 0; depth < 2; depth++)
        {
            if (IsNodeRemovable(current))
            {
                // Check if parent is also removable USB mass storage (common for CFB USB bridges)
                if (Win32StorageInterop.CM_Get_Parent(out uint parent, current, 0) == Win32StorageInterop.CR_SUCCESS
                    && IsNodeRemovable(parent))
                {
                    var idBuf = new StringBuilder(260);
                    if (Win32StorageInterop.CM_Get_Device_IDW(parent, idBuf, (uint)idBuf.Capacity, 0) == Win32StorageInterop.CR_SUCCESS
                        && idBuf.ToString().StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
                    {
                        return parent;
                    }
                }
                return current;
            }

            if (Win32StorageInterop.CM_Get_Parent(out uint nextParent, current, 0) != Win32StorageInterop.CR_SUCCESS)
                break;
            current = nextParent;
        }
        return diskDevInst;
    }

    private static bool IsNodeRemovable(uint devInst)
    {
        uint size = 4;
        IntPtr buf = Marshal.AllocHGlobal(4);
        try
        {
            if (Win32StorageInterop.CM_Get_DevNode_Registry_PropertyW(
                devInst, Win32StorageInterop.SPDRP_CAPABILITIES, out _, buf, ref size, 0) == Win32StorageInterop.CR_SUCCESS)
            {
                uint caps = (uint)Marshal.ReadInt32(buf);
                return (caps & Win32StorageInterop.CM_DEVCAP_REMOVABLE) != 0;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
        return false;
    }

    /// <summary>
    /// Closes ONLY Windows File Explorer windows currently displaying the target card drive.
    /// Never terminates explorer.exe itself.
    /// </summary>
    private static int CloseExplorerWindowsForDrive(string driveRoot, Action<string>? log)
    {
        int closed = 0;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null) return 0;

            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return 0;

            string drivePrefix1 = $"file:///{driveRoot.Replace('\\', '/')}".ToLowerInvariant();
            string drivePrefix2 = driveRoot.ToLowerInvariant();
            string driveLetterPrefix = driveRoot.Substring(0, 2).ToLowerInvariant();

            var toClose = new List<dynamic>();
            foreach (dynamic win in shell.Windows())
            {
                try
                {
                    string url = (string)(win.LocationURL ?? "");
                    string fullName = (string)(win.FullName ?? "");
                    if (!fullName.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string decoded = Uri.UnescapeDataString(url).ToLowerInvariant();
                    if (decoded.StartsWith(drivePrefix1) || decoded.StartsWith(drivePrefix2)
                        || decoded.StartsWith($"file:///{driveLetterPrefix}"))
                    {
                        toClose.Add(win);
                    }
                }
                catch { }
            }

            foreach (dynamic win in toClose)
            {
                try
                {
                    win.Quit();
                    closed++;
                }
                catch { }
            }

            if (closed > 0)
            {
                log?.Invoke($"[安全弹出] 已关闭 {closed} 个正在浏览 {driveRoot} 的文件资源管理器窗口。");
            }
        }
        catch
        {
            // COM unavailable in headless/service context
        }
        return closed;
    }

    /// <summary>
    /// Uses Restart Manager API + WMI CommandLine inspection to find user applications locking files on the card,
    /// then closes them gracefully (CloseMainWindow -> fallback Kill) while strictly protecting self and system processes.
    /// </summary>
    private static async Task<List<string>> CloseLockingUserProcessesAsync(
        string driveRoot,
        IEnumerable<string>? recentlyAccessedPaths,
        Action<string>? log,
        CancellationToken ct)
    {
        var closedNames = new List<string>();
        int selfPid = Environment.ProcessId;
        var candidatePids = new Dictionary<int, string>();

        // 1) Query Restart Manager for processes locking recently accessed files & camera directories on the drive
        var probeFiles = new List<string>();
        if (recentlyAccessedPaths != null)
        {
            probeFiles.AddRange(recentlyAccessedPaths.Where(File.Exists).Take(200));
        }

        // Also sample top files in DCIM / M4ROOT / root in case a viewer opened another file on the card
        try
        {
            foreach (var f in Directory.EnumerateFiles(driveRoot, "*.*", SearchOption.AllDirectories).Take(150))
            {
                probeFiles.Add(f);
            }
        }
        catch { }

        foreach (var (pid, appName) in FindLockingProcessesViaRestartManager(probeFiles.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()))
        {
            candidatePids.TryAdd(pid, appName);
        }

        // 2) Check processes whose CommandLine references the card drive (e.g. image viewer / terminal / video player opened on E:\)
        foreach (var (pid, name) in FindProcessesReferencingDrive(driveRoot))
        {
            candidatePids.TryAdd(pid, name);
        }

        // 3) Close safe user processes ONLY (never self, never system!)
        foreach (var (pid, displayName) in candidatePids)
        {
            ct.ThrowIfCancellationRequested();
            if (pid == selfPid || pid <= 4)
                continue;

            try
            {
                using var proc = Process.GetProcessById(pid);
                if (proc.HasExited) continue;

                string procName = proc.ProcessName;
                if (IsProtectedProcess(pid, procName))
                {
                    log?.Invoke($"[安全弹出] 跳过受保护进程: {procName} (PID {pid})");
                    continue;
                }

                string label = string.IsNullOrWhiteSpace(displayName) ? procName : $"{displayName} ({procName})";
                log?.Invoke($"[安全弹出] 检测到占用程序 {label} (PID {pid})，正在尝试安全关闭...");

                // Try graceful window close first
                bool exited = false;
                if (proc.MainWindowHandle != IntPtr.Zero)
                {
                    proc.CloseMainWindow();
                    exited = await WaitForExitAsync(proc, TimeSpan.FromSeconds(3), ct);
                }

                if (!exited && !proc.HasExited)
                {
                    proc.Kill(entireProcessTree: false);
                    exited = await WaitForExitAsync(proc, TimeSpan.FromSeconds(2), ct);
                }

                if (exited)
                {
                    closedNames.Add(label);
                    log?.Invoke($"[安全弹出] 已关闭占用程序: {label}");
                }
            }
            catch
            {
                // Process may already have exited or require higher privileges
            }
        }

        return closedNames;
    }

    private static List<(int Pid, string AppName)> FindLockingProcessesViaRestartManager(string[] filePaths)
    {
        var results = new List<(int, string)>();
        if (filePaths.Length == 0) return results;

        uint sessionHandle = 0;
        string sessionKey = Guid.NewGuid().ToString("N");
        if (Win32StorageInterop.RmStartSession(out sessionHandle, 0, sessionKey) != 0)
            return results;

        try
        {
            // Register files in chunks of 100
            const int chunkSize = 100;
            for (int i = 0; i < filePaths.Length; i += chunkSize)
            {
                var chunk = filePaths.Skip(i).Take(chunkSize).ToArray();
                int regRes = Win32StorageInterop.RmRegisterResources(
                    sessionHandle, (uint)chunk.Length, chunk, 0, null, 0, null);
                if (regRes != 0) continue;
            }

            uint needed = 0;
            uint count = 0;
            uint rebootReasons = Win32StorageInterop.RmRebootReasonNone;
            int res = Win32StorageInterop.RmGetList(sessionHandle, out needed, ref count, null, ref rebootReasons);
            if (res == 234 /* ERROR_MORE_DATA */ && needed > 0)
            {
                var infos = new Win32StorageInterop.RM_PROCESS_INFO[needed];
                count = needed;
                res = Win32StorageInterop.RmGetList(sessionHandle, out needed, ref count, infos, ref rebootReasons);
                if (res == 0)
                {
                    for (int i = 0; i < count; i++)
                    {
                        var info = infos[i];
                        if (info.ApplicationType == Win32StorageInterop.RM_APP_TYPE.RmCritical)
                            continue;
                        results.Add((info.Process.dwProcessId, info.strAppName));
                    }
                }
            }
        }
        finally
        {
            Win32StorageInterop.RmEndSession(sessionHandle);
        }

        return results;
    }

    private static List<(int Pid, string Name)> FindProcessesReferencingDrive(string driveRoot)
    {
        var results = new List<(int, string)>();
        string token1 = driveRoot;                         // "E:\"
        string token2 = driveRoot.TrimEnd('\\') + "/";     // "E:/"
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, Name, CommandLine FROM Win32_Process WHERE CommandLine IS NOT NULL");
            foreach (ManagementObject obj in searcher.Get())
            {
                string cmd = obj["CommandLine"]?.ToString() ?? string.Empty;
                if (cmd.Contains(token1, StringComparison.OrdinalIgnoreCase)
                    || cmd.Contains(token2, StringComparison.OrdinalIgnoreCase))
                {
                    int pid = Convert.ToInt32(obj["ProcessId"]);
                    string name = Path.GetFileNameWithoutExtension(obj["Name"]?.ToString() ?? "");
                    results.Add((pid, name));
                }
            }
        }
        catch { }
        return results;
    }

    private static bool IsProtectedProcess(int pid, string processName)
    {
        if (pid == Environment.ProcessId || pid <= 4)
            return true;

        if (ProtectedSystemProcesses.Contains(processName))
            return true;

        // Also protect our own app executable name explicitly
        if (processName.Equals("LensOffload", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("ChongYing", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("重影", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static async Task<bool> WaitForExitAsync(Process proc, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await proc.WaitForExitAsync(cts.Token);
            return true;
        }
        catch
        {
            return proc.HasExited;
        }
    }
}
