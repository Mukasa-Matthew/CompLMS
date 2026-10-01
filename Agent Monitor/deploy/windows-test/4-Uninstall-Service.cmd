@echo off
rem LabMonitor Agent test package - step 4: remove the service, its data folder and the
rem test server certificate. Asks for administrator rights.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0files\LabMonitorTest.ps1" -Action Uninstall
