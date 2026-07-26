$ErrorActionPreference = "Stop"
$projectDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
$projectFile = Join-Path $projectDirectory "FundQuantDashboard.csproj"
$nugetConfig = Join-Path $projectDirectory "NuGet.Config"
$outputDirectory = Join-Path $projectDirectory "dist"
$projectPath = [IO.Path]::GetFullPath($projectDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar)
$outputPath = [IO.Path]::GetFullPath($outputDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar)
if (-not $outputPath.StartsWith($projectPath + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw "The publish directory must be inside the project directory."
}

dotnet restore $projectFile --configfile $nugetConfig
if ($LASTEXITCODE -ne 0) {
    throw "dotnet restore failed with exit code $LASTEXITCODE."
}

if (Test-Path -LiteralPath $outputPath) {
    Remove-Item -LiteralPath $outputPath -Recurse -Force
}

dotnet publish $projectFile --configuration Release --no-restore --output $outputDirectory
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

Write-Host "Build complete: $outputDirectory"
