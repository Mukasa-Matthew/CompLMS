@echo off
rem LabMonitor Agent test package - step 2: install the agent as a Windows service that
rem reports to the TEST server below. Asks for administrator rights.
set "LM_SERVER_URL=https://192.168.82.131:5443/"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0files\LabMonitorTest.ps1" -Action Install -ServerUrl "%LM_SERVER_URL%"
