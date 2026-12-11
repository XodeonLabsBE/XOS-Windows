# XOS development status

## Current status

Development build `0.1.4` (status checked 2026-12-11). The current source builds in Release. Core tests passed 17/17 on 0.1.3; they were not rerun after these UI-only personalization changes. This is not a stable `1.0.0` release: cross-PC acceptance, full interactive UI testing, the production-helper update test, and signed update packages remain open.

The solution source is in the repository root on GitHub `main`; the original website and release links remain in `README.md`. The XOS wiki is published separately at the repository Wiki.

## Phases

| Phase | Status | Notes |
| --- | --- | --- |
| 1. Foundation | Implemented | Solution/projects, portable root, SQLite, JSON settings, profile manager, Start.bat. Schema upgrade beyond v1 remains future work. |
| 2. Desktop | Partial | Source has a resizable borderless shell, top menu/status bar, configurable dock, five palettes, custom accent and wallpaper layouts, font controls, desktop icon arrangement, display toggles, immersive full-screen shortcuts, and resize-aware app windows. Full interactive review remains outstanding. |
| 3. Explorer | Implemented | Navigation, search, quick access, file operations, protected profile boundaries. |
| 4. Application manager | Implemented | Registration, metadata, categories, launch, pinned apps, working directory and arguments. |
| 5. Portable runtime | Partial | Standard and managed launch, profiles and compatibility messaging work. Arbitrary Windows applications are not isolated; only tested applications can be called portable. |
| 6. Browser | Implemented | WebView2 tabs, navigation, bookmarks, downloads, profile storage. Host WebView2 Runtime is required. |
| 7. Personalization | Implemented | Themes, wallpaper, accent, taskbar and window effects persist. |
| 8. Backups and updates | Partial | Backup, validation, new-profile restore, staged update manifest checks, helper installer and rollback exist. Core install/rollback tests pass; the production helper has not been exercised end to end. Publisher signing is not implemented. |
| 9. Testing | Partial | Automated core tests run locally. Cross-PC, different-account, USB throughput, low-space and full interactive acceptance tests remain. |
| 10. Release 1.0 | Partial | Self-contained x64 packaging scripts and docs are added. Stable 1.0 must wait for phase 9 acceptance. |

## Tests and build performed

- `dotnet test tests/XOS.Core.Tests/XOS.Core.Tests.csproj --configuration Release` — 17 passed, 0 failed, including update install, rollback, protected-path rejection, backup restore, and rejection of an update whose version is not newer.
- `dotnet build XOS.slnx --configuration Release` — passed with 0 warnings and 0 errors.
- After the 0.1.4 personalization and full-screen changes, the Release build passed with 0 warnings and 0 errors.
- Supplied portable ZIP `0.1.1` — extracted to an isolated verification folder; the packaged app's `--verify-storage` check passed twice, including the second profile/settings reopen.
- `scripts/Verify-PortableRelease.ps1` could not run because the machine's PowerShell execution policy rejected the unsigned script. Its destructive/cleanup behavior was not bypassed; the archive's documented headless storage check was run directly instead.
- The 0.1.4 source and portable build are produced from the same commit; release packages are to be published under the shared GitHub tag `releases`, keeping existing version releases available.
- The compatibility analyzer reports one of four explicit states; it currently assigns only `PartiallyPortable` or `NotPortable` because XOS has no trustworthy automatic evidence for higher claims.
- The XOS window launched from an isolated copy of the supplied ZIP, but both available computer-use interfaces rejected access with “Computer Use was not approved to use xos.” No interactive UI actions or visual acceptance results are claimed.
- A .NET 10 SDK was installed under the local temporary directory to run the build and tests; it is not part of the project or release.
- After the desktop changes, `dotnet build XOS.slnx --configuration Release` passed with 0 warnings and 0 errors; `dotnet test tests/XOS.Core.Tests/XOS.Core.Tests.csproj --configuration Release` passed all 17 tests.
- The updated source targets development version `0.1.4`. The 0.1.2 and 0.1.3 releases remain available. `Start.bat` no longer passes a redundant root path argument, so XOS derives the portable root from its own executable folder and avoids path-alias mismatches.

## Known limitations

- No signed update packages. ZIP hashes verify integrity relative to that ZIP's manifest, not the publisher's identity.
- No sandbox or guarantee that third-party applications keep all data on the USB. Windows traces and app writes can remain on the host.
- Profile selection has no password protection.
- WebView2 Runtime must exist on each host Windows PC.
- Database migration currently supports schema v1 initialization and backup scaffolding, not every future upgrade path.
- A writable drive and enough space for backup/rollback copies are required.

## Next tasks

1. Manually review the new WPF top bar, dock, resizing, keyboard shortcuts, and visible actions after computer-use access is available.
2. Generate a matching update ZIP and exercise the real updater helper through success, data preservation, failed install rollback, and restart paths. Current PowerShell execution policy blocks the repository packaging scripts.
3. Perform PC-to-PC and different-account acceptance, USB speed and low-space checks, and browser/runtime checks on a second Windows PC.
4. Finish the remaining phase 9/10 acceptance work before assigning stable version 1.0.0.
