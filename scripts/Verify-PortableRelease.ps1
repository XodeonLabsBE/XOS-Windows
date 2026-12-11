param(
    [Parameter(Mandatory = $true)][string]$ArchivePath
)

$ErrorActionPreference = "Stop"
$ProjectRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$ReleaseRoot = [IO.Path]::GetFullPath((Join-Path $ProjectRoot "release"))
$VerifyRoot = [IO.Path]::GetFullPath((Join-Path $ReleaseRoot "VerifyRun"))
$ReleasePrefix = $ReleaseRoot.TrimEnd('\') + '\'
if (-not $VerifyRoot.StartsWith($ReleasePrefix, [StringComparison]::OrdinalIgnoreCase)) { throw "Verification directory escapes the XOS release folder." }
$ArchivePath = (Resolve-Path $ArchivePath).Path

if (Test-Path $VerifyRoot) { Remove-Item -LiteralPath $VerifyRoot -Recurse -Force }
New-Item -ItemType Directory -Force -Path $VerifyRoot | Out-Null
try {
    Expand-Archive -LiteralPath $ArchivePath -DestinationPath $VerifyRoot
    foreach ($relative in @("XOS.exe", "xos-root.json", "Start.bat", "XOS-System\Core\Updater\XOS.Updater.exe")) {
        if (-not (Test-Path (Join-Path $VerifyRoot $relative))) { throw "Release ZIP is missing $relative" }
    }

    for ($run = 1; $run -le 2; $run++) {
        $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $VerifyRoot "XOS.exe"))
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        [void]$start.ArgumentList.Add("--portable-root")
        [void]$start.ArgumentList.Add($VerifyRoot)
        [void]$start.ArgumentList.Add("--verify-storage")
        $process = [Diagnostics.Process]::Start($start)
        if (-not $process.WaitForExit(30000)) {
            $process.Kill($true)
            throw "Storage verification run $run timed out."
        }
        if ($process.ExitCode -ne 0) { throw "Storage verification run $run exited with code $($process.ExitCode)." }
        Write-Host "Storage verification run $run passed."
        $process.Dispose()
    }

    if (-not (Test-Path (Join-Path $VerifyRoot "XOS-System\Data\xos.db"))) { throw "Packaged app did not create its portable database." }
    Write-Host "Archive extraction, required files, and profile/settings reopen passed."
} finally {
    if (Test-Path $VerifyRoot) { Remove-Item -LiteralPath $VerifyRoot -Recurse -Force }
}
