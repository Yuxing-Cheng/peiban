@echo off
rem The one click file: installs, upgrades or repairs this computer. FamilySync\Install.ps1 decides which.
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0FamilySync\Install.ps1"
