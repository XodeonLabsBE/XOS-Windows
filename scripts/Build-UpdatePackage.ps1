param(
    [Parameter(Mandatory = $true)][string]$PortableRoot,
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$OutputPath
)

$ErrorActionPreference = "Stop"
$PortableRoot = (Resolve-Path $PortableRoot).Path
if (-not (Test-Path (Join-Path $PortableRoot "XOS.exe")) -or -not (Test-Path (Join-Path $PortableRoot "xos-root.json"))) {
    throw "PortableRoot must point to a complete XOS release folder."
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must use major.minor.patch format." }
$assemblyPath = Join-Path $PortableRoot "XOS.dll"
if (-not (Test-Path $assemblyPath)) { throw "XOS.dll was not found. Build the matching release before creating its update package." }
$assemblyVersion = [Reflection.AssemblyName]::GetAssemblyName($assemblyPath).Version.ToString(3)
if ($Version -ne $assemblyVersion) { throw "Update manifest version $Version does not match the XOS application version $assemblyVersion." }

$OutputPath = [IO.Path]::GetFullPath($OutputPath)
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutputPath) | Out-Null
if (Test-Path $OutputPath) { Remove-Item -LiteralPath $OutputPath -Force }
$protectedPrefixes = @("UserData/", "PersonalFiles/", "Apps/", "Backups/", "Logs/", "XOS-System/Data/", "XOS-System/Config/", "XOS-System/Core/Updater/")
$files = Get-ChildItem -LiteralPath $PortableRoot -File -Recurse | Where-Object {
    $relative = [IO.Path]::GetRelativePath($PortableRoot, $_.FullName).Replace('\', '/')
    -not ($protectedPrefixes | Where-Object { $relative.StartsWith($_, [StringComparison]::OrdinalIgnoreCase) })
}
$records = foreach ($file in $files) {
    $relative = [IO.Path]::GetRelativePath($PortableRoot, $file.FullName).Replace('\', '/')
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    [pscustomobject]@{ path = $relative; size = $file.Length; sha256 = $hash }
}
$manifest = [pscustomobject]@{ product = "XOS"; formatVersion = 1; version = $Version; createdUtc = [DateTime]::UtcNow; files = @($records) }
$manifestJson = $manifest | ConvertTo-Json -Depth 8

Add-Type -AssemblyName System.IO.Compression
$stream = [IO.File]::Open($OutputPath, [IO.FileMode]::CreateNew)
try {
    $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $false)
    try {
        $entry = $archive.CreateEntry("xos-update.json", [IO.Compression.CompressionLevel]::Optimal)
        $writer = [IO.StreamWriter]::new($entry.Open(), [Text.UTF8Encoding]::new($false))
        try { $writer.Write($manifestJson) } finally { $writer.Dispose() }
        foreach ($file in $files) {
            $relative = [IO.Path]::GetRelativePath($PortableRoot, $file.FullName).Replace('\', '/')
            $entry = $archive.CreateEntry($relative, [IO.Compression.CompressionLevel]::Optimal)
            $input = [IO.File]::OpenRead($file.FullName)
            $target = $entry.Open()
            try { $input.CopyTo($target) } finally { $target.Dispose(); $input.Dispose() }
        }
    } finally { $archive.Dispose() }
} finally { $stream.Dispose() }

Write-Host "XOS update package created: $OutputPath"
Write-Host "Included $($files.Count) system files; personal data and the updater executable are excluded."
