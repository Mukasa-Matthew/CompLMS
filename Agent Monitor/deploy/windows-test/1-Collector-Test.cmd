@echo off
rem LabMonitor Agent - one-click Windows collector test.
rem Collects inventory once into C:\Temp\labmonitor-inventory.json. Installs nothing,
rem sends nothing over the network, and refuses to run without administrator rights.
setlocal
title LabMonitor Agent - Windows collector test

set "LM_SELF=%~f0"
set "LM_DIR=%~dp0"
set "LM_EXE=%~dp0files\LabMonitor.Agent.exe"
set "LM_OUT=C:\Temp\labmonitor-inventory.json"

rem fltmc succeeds only in an elevated administrator session.
fltmc >nul 2>&1
if not errorlevel 1 goto :elevated

echo Requesting administrator rights...
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "try { Start-Process -FilePath $env:LM_SELF -Verb RunAs -ErrorAction Stop } catch { exit 1 }"
if errorlevel 1 goto :denied
exit /b 0

:denied
echo.
echo This test must be run by an administrator.
echo Administrator rights were not granted, so nothing was done.
echo.
pause
exit /b 1

:elevated
cd /d "%LM_DIR%"
if not exist "%LM_EXE%" goto :missing

echo Preparing files...
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "Get-ChildItem -LiteralPath $env:LM_DIR -Recurse | Unblock-File"

echo.
echo LabMonitor Agent version:
"%LM_EXE%" --version
echo.

if not exist "C:\Temp" mkdir "C:\Temp"
if exist "%LM_OUT%" del /f /q "%LM_OUT%"

echo Collecting inventory, please wait...
echo.
"%LM_EXE%" --collect --output "%LM_OUT%"
set "LM_RC=%errorlevel%"
if not "%LM_RC%"=="0" goto :failed
if not exist "%LM_OUT%" goto :failed

echo.
echo ============================================================
echo  DONE. The result was saved to:
echo     %LM_OUT%
echo  A File Explorer window will open with the file selected.
echo  Please send that file back for review.
echo ============================================================
echo.
start "" explorer.exe /select,"%LM_OUT%"
pause
exit /b 0

:missing
echo.
echo files\LabMonitor.Agent.exe was not found next to this file.
echo Keep all files from the package together in one folder and try again.
echo.
pause
exit /b 1

:failed
echo.
echo ============================================================
echo  The collection FAILED - exit code %LM_RC%.
echo  Please take a screenshot of this window and send it back,
echo  together with the newest file in C:\ProgramData\LabMonitor\logs
echo ============================================================
echo.
pause
exit /b 1
