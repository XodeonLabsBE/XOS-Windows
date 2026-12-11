# XOS architecture

## Projects

- `XOS.Core` — portable paths, storage session, SQLite schema, JSON settings, profiles, file operations, app launch and compatibility reports, backups, and update validation/installation.
- `XOS.App` — WPF desktop, internal window host, start menu, taskbar, file explorer, application manager, browser, profile/settings dialogs, backup manager, and update manager.
- `XOS.Updater` — separate helper that waits for XOS to exit, installs verified staged system files, writes an outcome record, and restarts XOS.
- `XOS.Core.Tests` — automated tests for storage, persistence, file boundaries, launching, backups, and update safeguards.

## Startup and portable root

`Start.bat` resolves its own directory through `%~dp0`. `PortableRootLocator` checks that the command-line root equals the directory containing the running executable, then verifies `XOS.exe`, `XOS-System`, and the `xos-root.json` marker. `PortableLayout` builds all persistent paths from that root and rejects root traversal. A mutex derived from the normalized path prevents two instances from writing the same drive at once.

On a new root, `StorageSession` initializes the SQLite database and a default profile. If an existing database or profile is missing or fails integrity checks, startup reports an error instead of silently replacing it. SQLite holds relational metadata; JSON files hold user preferences, written atomically with a prior `.bak` copy. Schema version 1 is present; later schema migrations need additional migration code.

## Runtime and applications

The app registry stores launch path, arguments, working directory, category, pin state, and execution mode. Paths inside the portable root are stored as `$XOS$/...` references so an app path survives a drive-letter change. Windows apps launch under the current user token without silent elevation. Managed mode sets documented environment variables and a profile working directory; this does not capture registry writes, services, drivers, or arbitrary app-specific paths. Compatibility results avoid calling an untested app fully portable.

The embedded browser uses WebView2 with its user data folder under the active profile. Windows must provide the WebView2 Runtime; XOS does not bundle it.

## Backups and updates

Backups include user/profile files, selected metadata, and a SHA-256 manifest. Restore creates a new profile and keeps the source profile intact. The update manager validates a ZIP manifest, file sizes, hashes, version, root marker, and protected paths before staging. The updater makes rollback copies before replacing system files and restores them on a failed install.

Update manifest hashes detect accidental or in-package changes, but the package is not publisher-signed. Install only packages from a trusted source. The updater refuses paths under `UserData`, `Apps`, `PersonalFiles`, `Backups`, `Logs`, configuration/database folders, and its own executable folder.

## Security boundaries and limits

XOS validates paths and launches apps without elevation. Applications still run with the Windows user's permissions and may write to the host profile, registry, services, or other system locations. The profile selector is not a password boundary. Arbitrary Windows apps cannot be sandboxed or made portable by XOS alone.
