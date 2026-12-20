# Attempts to pin the installed Start Menu shortcut of 重影 to the Windows Start screen/menu.
# Runs in the current user's desktop shell session right after MSI file installation.
# Compatible with Windows 10 (21H2+) and Windows 11 (best-effort where Shell verb is exposed).

param(
    [string]$AppName = "重影"
)

try {
    $startPrograms = [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
    $candidates = @(
        (Join-Path (Join-Path $startPrograms $AppName) "$AppName.lnk"),
        (Join-Path $startPrograms "$AppName.lnk")
    )

    $shortcutPath = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $shortcutPath) {
        exit 0
    }

    $folderPath = Split-Path -Parent $shortcutPath
    $fileName = Split-Path -Leaf $shortcutPath

    $shell = New-Object -ComObject Shell.Application
    $folder = $shell.Namespace($folderPath)
    if ($null -eq $folder) { exit 0 }

    $item = $folder.ParseName($fileName)
    if ($null -eq $item) { exit 0 }

    # Match Chinese ("固定到“开始”屏幕" / "固定到“开始”" / "固定到开始") & English ("Pin to Start")
    $pinRegex = 'Pin to Start|固定到[“"''\s]*开始'
    $unpinRegex = 'Unpin|取消固定'

    $verbs = $item.Verbs()
    foreach ($verb in $verbs) {
        $cleanName = ($verb.Name -replace '&', '').Trim()
        if ($cleanName -match $pinRegex -and $cleanName -notmatch $unpinRegex) {
            $verb.DoIt()
            Start-Sleep -Milliseconds 350
            break
        }
    }
}
catch {
    # Never fail MSI installation if the OS build blocks programmatic Start pinning
}
exit 0
