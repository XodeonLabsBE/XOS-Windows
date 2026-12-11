@echo off
setlocal
title XOS - The Portable OS
set "ROOT=%~dp0"

if not exist "%ROOT%xos-root.json" (
  echo XOS root marker is missing. Restore the release files before starting XOS.
  pause
  exit /b 2
)
if not exist "%ROOT%XOS.exe" (
  echo XOS.exe is missing from this folder.
  pause
  exit /b 2
)
if not exist "%ROOT%XOS-System\." (
  echo XOS-System is missing. This is not a complete XOS portable drive.
  pause
  exit /b 2
)

start "XOS" /wait "%ROOT%XOS.exe" --portable-root "%ROOT%"
set "XOS_EXIT=%ERRORLEVEL%"
if not "%XOS_EXIT%"=="0" (
  echo XOS closed with error code %XOS_EXIT%. See the Logs folder for details.
  pause
)
exit /b %XOS_EXIT%
