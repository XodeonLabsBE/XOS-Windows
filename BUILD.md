# Build and release instructions

## Prerequisites

- Windows 10 or later, x64
- .NET 10 SDK
- PowerShell 7
- Network access on first restore if NuGet packages are not cached

The WPF application and updater target `win-x64`. The WebView2 SDK is restored from NuGet; its Evergreen Runtime is installed on the Windows host rather than bundled in the portable ZIP.

## Build and test

From the XOS project root:

```powershell
dotnet restore XOS.slnx
dotnet build XOS.slnx --configuration Release
dotnet test tests/XOS.Core.Tests/XOS.Core.Tests.csproj --configuration Release
```

## Create a portable release ZIP

```powershell
./scripts/Package-Portable.ps1 -Version 0.1.3
```

The script runs the automated test suite and Release build, publishes the app and separate updater as self-contained x64 applications, lays out the portable folders, adds `Start.bat` and the root marker, writes the ZIP in the parent `outputs` directory, then extracts it and checks startup persistence twice. Extract the verified ZIP to a writable USB drive; do not merge over an existing drive without first retaining its data.

## Create a staged update ZIP

Build a new XOS version first, then create its matching full package:

```powershell
./scripts/Package-Portable.ps1 -Version 0.1.3
```

The script publishes into `release/Portable`. Generate an update archive whose manifest version matches the published `XOS.dll`:

```powershell
./scripts/Build-UpdatePackage.ps1 -PortableRoot .\release\Portable -Version 0.1.3 -OutputPath ..\XOS-Update-0.1.3-win-x64.zip
```

The manifest is generated from file sizes and SHA-256 hashes. The script excludes user data, app folders, logs, backups, persistent data/configuration, and the updater executable. The package is unsigned; distribute it only through a trusted channel. Run the new release version higher than the installed version.

## Release checklist

Before a stable `1.0.0` label, test from a clean USB on two Windows PCs and different Windows accounts; verify profile, files, apps, settings, browser data, and wallpaper after moving the drive; test a low-space and failed-update recovery; and exercise every WPF action interactively. Do not mark the stable release complete until those acceptance checks pass.
