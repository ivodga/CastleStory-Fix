@echo off
setlocal
title Castle Story Mod Manager - uninstall
rem Runs installer\install.ps1 with Windows PowerShell 5.1 (included in Windows 10 and 11).
if not exist "%~dp0installer\install.ps1" (
  echo.
  echo The zip is not extracted: right-click the zip, "Extract All",
  echo then run Uninstall.bat again from the extracted folder.
  echo.
  pause
  exit /b 1
)
set "PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if not exist "%PS%" set "PS=powershell.exe"
"%PS%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0installer\install.ps1" -Uninstall
rem Exit code 1: PowerShell stopped without a message (the script shows its own errors, exit code 2).
if errorlevel 1 if not errorlevel 2 pause
