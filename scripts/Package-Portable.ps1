param(
    [string]$Version = "0.1.2"
)

$ErrorActionPreference = "Stop"
$ProjectRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$OutputRoot = (Resolve-Path (Join-Path $ProjectRoot "..")).Path
$ReleaseRoot = Join-Path $ProjectRoot "release"
$StagePath = Join-Path $ReleaseRoot "Portable"
$PortableZip = Join-Path $OutputRoot "XOS-Portable-$Version-win-x64.zip"

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must use major.minor.patch format." }
if (-not (Test-Path (Join-Path $ProjectRoot "XOS.slnx"))) { throw "XOS.slnx was not found under $ProjectRoot" }

dotnet test (Join-Path $ProjectRoot "tests\XOS.Core.Tests\XOS.Core.Tests.csproj") --configuration Release
if ($LASTEXITCODE -ne 0) { throw "Automated tests failed with exit code $LASTEXITCODE." }
dotnet build (Join-Path $ProjectRoot "XOS.slnx") --configuration Release
if ($LASTEXITCODE -ne 0) { throw "Solution build failed with exit code $LASTEXITCODE." }

New-Item -ItemType Directory -Force -Path $ReleaseRoot | Out-Null
$ResolvedRelease = [IO.Path]::GetFullPath($ReleaseRoot).TrimEnd('\') + '\'
$ResolvedStage = [IO.Path]::GetFullPath($StagePath)
if (-not $ResolvedStage.StartsWith($ResolvedRelease, [StringComparison]::OrdinalIgnoreCase)) { throw "Refusing to clean a stage path outside the XOS release folder." }
if (Test-Path $StagePath) { Remove-Item -LiteralPath $StagePath -Recurse -Force }
if (Test-Path $PortableZip) { Remove-Item -LiteralPath $PortableZip -Force }

dotnet publish (Join-Path $ProjectRoot "src\XOS.App\XOS.App.csproj") -c Release -r win-x64 --self-contained true -p:Version=$Version -p:PublishSingleFile=false -o $StagePath
if ($LASTEXITCODE -ne 0) { throw "XOS app publish failed with exit code $LASTEXITCODE." }

$UpdaterOutput = Join-Path $ReleaseRoot "Updater"
$ResolvedUpdaterOutput = [IO.Path]::GetFullPath($UpdaterOutput)
if (-not $ResolvedUpdaterOutput.StartsWith($ResolvedRelease, [StringComparison]::OrdinalIgnoreCase)) { throw "Refusing to clean an updater publish path outside the XOS release folder." }
if (Test-Path $UpdaterOutput) { Remove-Item -LiteralPath $UpdaterOutput -Recurse -Force }
$UpdaterTarget = Join-Path $StagePath "XOS-System\Core\Updater"
New-Item -ItemType Directory -Force -Path $UpdaterTarget | Out-Null
dotnet publish (Join-Path $ProjectRoot "src\XOS.Updater\XOS.Updater.csproj") -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:Version=$Version -o $UpdaterOutput
if ($LASTEXITCODE -ne 0) { throw "Updater publish failed with exit code $LASTEXITCODE." }
Copy-Item -Path (Join-Path $UpdaterOutput "*") -Destination $UpdaterTarget -Recurse -Force

Copy-Item -LiteralPath (Join-Path $ProjectRoot "Start.bat") -Destination $StagePath -Force
Copy-Item -LiteralPath (Join-Path $ProjectRoot "xos-root.json") -Destination $StagePath -Force
foreach ($directory in @("Apps\Portable", "PersonalFiles", "Backups", "Logs", "XOS-System\Data", "XOS-System\Config", "XOS-System\Updates")) {
    New-Item -ItemType Directory -Force -Path (Join-Path $StagePath $directory) | Out-Null
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($StagePath, $PortableZip, [IO.Compression.CompressionLevel]::Optimal, $false)
Write-Host "Portable release created: $PortableZip"
& (Join-Path $PSScriptRoot "Verify-PortableRelease.ps1") -ArchivePath $PortableZip
if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "Portable release verification failed." }
Write-Host "Extract the archive to a writable USB drive and start Start.bat."
