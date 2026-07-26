param(
    [Parameter(Mandatory = $true)]
    [string]$InstallDirectory,
    [Parameter(Mandatory = $true)]
    [string]$StagingDirectory,
    [Parameter(Mandatory = $true)]
    [string]$ExecutableName
)

$ErrorActionPreference = "Stop"
$installPath = [IO.Path]::GetFullPath($InstallDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar)
$stagingPath = [IO.Path]::GetFullPath($StagingDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar)
$installPrefix = $installPath + [IO.Path]::DirectorySeparatorChar
if (-not $stagingPath.StartsWith($installPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "The pending update directory must be inside the installation directory."
}

$targetExecutable = Join-Path $installPath $ExecutableName
$processName = [IO.Path]::GetFileNameWithoutExtension($ExecutableName)
$runningProcess = Get-Process -Name $processName -ErrorAction SilentlyContinue | Where-Object {
    try {
        [string]::Equals($_.Path, $targetExecutable, [StringComparison]::OrdinalIgnoreCase)
    }
    catch {
        $false
    }
}

if ($runningProcess) {
    Add-Type -AssemblyName System.Windows.Forms
    [System.Windows.Forms.MessageBox]::Show(
        "Please close the running Fund Dashboard, then open the desktop shortcut again to finish the update.",
        "Fund Dashboard update pending",
        [System.Windows.Forms.MessageBoxButtons]::OK,
        [System.Windows.Forms.MessageBoxIcon]::Information) | Out-Null
    exit 1
}

Get-ChildItem -LiteralPath $stagingPath | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $installPath -Recurse -Force
}

Remove-Item -LiteralPath $stagingPath -Recurse -Force

$shell = New-Object -ComObject WScript.Shell
$shortcutPath = Join-Path ([Environment]::GetFolderPath("Desktop")) "Personal Fund Dashboard.lnk"
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $targetExecutable
$shortcut.WorkingDirectory = $installPath
$shortcut.Description = "Personal fund market dashboard using official exchange data"
$shortcut.Save()

Start-Process -FilePath $targetExecutable -WorkingDirectory $installPath
