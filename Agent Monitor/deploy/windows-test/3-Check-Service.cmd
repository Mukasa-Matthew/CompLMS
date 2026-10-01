@echo off
rem LabMonitor Agent test package - step 3: write a service health report to
rem C:\Temp\labmonitor-service-check.txt and open it. Asks for administrator rights.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0files\LabMonitorTest.ps1" -Action Check
