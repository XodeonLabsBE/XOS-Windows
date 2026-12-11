# XOS user guide

## Start XOS

Extract the complete portable release to a writable USB drive and open `Start.bat`. Keep `XOS.exe`, `xos-root.json`, and `XOS-System` together in the same folder. On first run, XOS creates its database and default profile. The desktop and profile data are kept on that drive.

## Desktop and files

The top bar provides XOS navigation, current-window context, host battery/network/volume status, drive space, clock, and XOS window controls. The centered bottom dock opens Start, Files, Applications, and Browser, followed by pinned apps and running internal windows. Hover over the dock buttons for labels. When the dock is full, scroll it horizontally. The window can be resized; maximized internal windows track the desktop size.

Keyboard shortcuts: `Ctrl+Alt+S` opens Start, `Ctrl+Alt+E` opens Files, `Ctrl+Alt+B` opens Browser, `F1` opens Settings, and `Esc` closes the Start panel.

Use the desktop context menu to create items and open the file explorer. The explorer supports navigation, search, quick access, multi-select, copy, cut, paste, rename, delete, and folder creation within supported XOS file areas. Destructive file actions ask for confirmation by default. The profile's Desktop, Documents, Downloads, Pictures, Music, and Videos folders are available from the explorer.

## Applications

In Settings, open Application Manager to register an `.exe`, choose its working folder, arguments, category, profile mode, and whether it is pinned. Registered programs launch as the signed-in Windows user. Read the compatibility report: environment-variable redirection does not guarantee that an app stores all data on the USB. Programs that need installation, drivers, services, or administrator access may not work portably.

## Profiles and settings

Use Settings to change the theme, accent, wallpaper, taskbar, animations, hidden-file display, and delete confirmation. The Profile Manager can create and switch profiles. Profiles are separated by folders and metadata; they are not password-protected. Changes are saved on the XOS drive.

## Browser

Open Browser from the Start menu, use the address/search field, add bookmarks, open tabs, and download files to the active profile's Downloads folder. Browser data is stored in the profile. The host PC must have the Microsoft Edge WebView2 Runtime.

## Backups and updates

Open Settings → Backup Manager to create a ZIP backup or validate/restore a backup as a new profile. Keep backups on a drive with enough free space. Open Settings → Update XOS to choose a trusted update ZIP, stage it, review the manifest checks, and install. XOS closes during installation and restarts after the helper reports success or rollback. The updater refuses to replace user data.

## Move to another PC

Close XOS, safely eject the drive, connect it to another Windows PC, and open `Start.bat` again. The XOS root is discovered dynamically and registered app paths under the drive do not depend on a fixed drive letter. Third-party apps may depend on the host Windows installation, account, drivers, or permissions; test them on the target PC before relying on them.

## Troubleshooting

- If `Start.bat` reports missing essential files, restore the complete release files without replacing `UserData`, `Apps`, or `PersonalFiles`.
- If XOS reports an invalid database or missing profile, do not delete the database. Restore a known-good backup or inspect the rolling files in `Logs`.
- If browser startup reports a missing runtime, install or repair the Microsoft Edge WebView2 Runtime on the host PC.
- If an update fails, XOS reports the result on next launch. Rollback copies are stored under `Backups/updates`.
- Close XOS before unplugging the drive. Use a writable filesystem and retain free space for backups and update rollback copies.
