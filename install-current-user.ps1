$ErrorActionPreference = "Stop"
$projectDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
$sourceDirectory = Join-Path $projectDirectory "dist"
$sourceExecutable = Get-ChildItem -LiteralPath $sourceDirectory -Filter "*.exe" -File | Select-Object -First 1

if (-not $sourceExecutable) {
    throw "Run build.ps1 before installing."
}

$installDirectory = Join-Path $env:LOCALAPPDATA "FundQuantDashboard"
New-Item -ItemType Directory -Path $installDirectory -Force | Out-Null

$targetExecutable = Join-Path $installDirectory $sourceExecutable.Name
$processName = [IO.Path]::GetFileNameWithoutExtension($sourceExecutable.Name)
$runningProcess = Get-Process -Name $processName -ErrorAction SilentlyContinue | Where-Object {
    try {
        [string]::Equals($_.Path, $targetExecutable, [StringComparison]::OrdinalIgnoreCase)
    }
    catch {
        $false
    }
}

$shell = New-Object -ComObject WScript.Shell
$shortcutPath = Join-Path ([Environment]::GetFolderPath("Desktop")) "Personal Fund Dashboard.lnk"
if ($runningProcess) {
    $stagingDirectory = Join-Path $installDirectory "PendingUpdate"
    $installPath = [IO.Path]::GetFullPath($installDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar)
    $stagingPath = [IO.Path]::GetFullPath($stagingDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar)
    if (-not $stagingPath.StartsWith($installPath + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "The pending update directory must be inside the installation directory."
    }

    if (Test-Path -LiteralPath $stagingPath) {
        Remove-Item -LiteralPath $stagingPath -Recurse -Force
    }
    New-Item -ItemType Directory -Path $stagingPath -Force | Out-Null
    Get-ChildItem -LiteralPath $sourceDirectory | ForEach-Object {
        if ($_.Name -ne "Data") {
            Copy-Item -LiteralPath $_.FullName -Destination $stagingPath -Recurse -Force
        }
    }

    $updaterSource = Join-Path $projectDirectory "complete-pending-update.ps1"
    $updaterDestination = Join-Path $installDirectory "complete-pending-update.ps1"
    Copy-Item -LiteralPath $updaterSource -Destination $updaterDestination -Force

    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = (Get-Command powershell.exe).Source
    $shortcut.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$updaterDestination`" -InstallDirectory `"$installDirectory`" -StagingDirectory `"$stagingPath`" -ExecutableName `"$($sourceExecutable.Name)`""
    $shortcut.WorkingDirectory = $installDirectory
    $shortcut.Description = "Complete the pending Personal Fund Dashboard update"
    $shortcut.Save()

    Write-Host "The app is running. The update is staged and will finish the next time the desktop shortcut is opened."
    return
}

Get-ChildItem -LiteralPath $sourceDirectory | ForEach-Object {
    if ($_.Name -ne "Data") {
        Copy-Item -LiteralPath $_.FullName -Destination $installDirectory -Recurse -Force
    }
}

if (Test-Path -LiteralPath $shortcutPath) {
    Remove-Item -LiteralPath $shortcutPath -Force
}

$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = Join-Path $installDirectory $sourceExecutable.Name
$shortcut.WorkingDirectory = $installDirectory
$shortcut.Description = "Personal fund market dashboard using official exchange data"
$shortcut.Save()

Write-Host "Installation complete: $shortcutPath"
