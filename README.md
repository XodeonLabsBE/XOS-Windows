# XOS — The Portable OS

[Project website](https://xos.xodeonlabs.be) · [XOS Wiki](https://github.com/XodeonLabsBE/XOS/wiki) · [GitHub Releases](https://github.com/XodeonLabsBE/XOS/releases)

[![Download for Windows](https://github.com/XodeonLabsBE/XOS/raw/main/windows-button.png)](https://github.com/XodeonLabsBE/XOS/releases)

XOS is a Windows desktop environment designed to run from a removable drive. Its profile database, settings, browser profile, documents, and backups live under the selected XOS root. XOS is an application running on Windows, not a bootable operating system or a security boundary.

The desktop provides a macOS-inspired top bar, a customizable dock, and Windows-style Start, pinned apps, internal windows, and file workflows. Personalization includes five palettes, custom accent colors, wallpaper layouts, font family and size, icon visibility and arrangement, dock placement, opacity, labels and magnification, status and clock options, animation controls, and full-screen mode. Compatible Windows applications can be registered and launched, but XOS cannot guarantee that third-party software keeps its data on the USB drive.

## Current release state

This repository is a development build. The current assembly version is `0.1.4`; it is not presented as the stable `1.0.0` release. The compatibility analyzer reports what XOS can establish and does not guarantee that third-party software is fully portable. Cross-PC acceptance, interactive UI review, production-helper update testing, and signed update packages remain open before calling this stable.

## Build and launch

Requirements to build: Windows 10 or later, .NET 10 SDK, and PowerShell. Browser use also requires the Microsoft Edge WebView2 Runtime on the host. A self-contained portable package includes the .NET runtime. Build and test from this directory:

```powershell
dotnet build XOS.slnx --configuration Release
dotnet test tests/XOS.Core.Tests/XOS.Core.Tests.csproj --configuration Release
```

Run the app from a complete portable folder containing `XOS.exe`, `xos-root.json`, and `XOS-System`. `Start.bat` checks those essential files and launches XOS using its own folder as the root. On first launch, XOS creates the system database and default profile folders. It never formats the drive. Use a writable USB drive and eject it safely after closing XOS.

To make a self-contained x64 Windows package:

```powershell
./scripts/Package-Portable.ps1 -Version 0.1.4
```

The ZIP is written to the parent folder as `XOS-Portable-0.1.4-win-x64.zip`. Extract it to a writable USB drive and start `Start.bat`. A self-contained package includes the .NET runtime; the WebView2 Runtime is supplied by the host Windows installation.

## Data locations

- `XOS-System/Data/xos.db` — profile and application metadata (SQLite)
- `XOS-System/Updates/` — staged packages and update result messages
- `UserData/<profile>/` — per-profile files, settings, and browser data
- `Apps/` — app folders and shortcuts
- `PersonalFiles/` — shared files
- `Backups/` — ZIP backups and update rollback copies
- `Logs/` — rolling application logs

User files stay on the drive, but Windows and third-party applications can still write traces to the host PC. XOS does not promise to prevent those writes.

## Documentation

- [Architecture](ARCHITECTURE.md)
- [User guide](USER_GUIDE.md)
- [Build and release instructions](BUILD.md)
- [Development status](DEVELOPMENT_STATUS.md)
