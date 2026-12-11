@echo off
setlocal DisableDelayedExpansion
set "APP=%~dp0TabletMonitor-0.2.3-win-x64.exe"
if not exist "%APP%" set "APP=%~dp0TabletMonitor.exe"
if not exist "%APP%" goto missing_exe
set "HOOK=%~dp0TabletMonitorLockFix.dll"
if not exist "%HOOK%" goto missing_dll
rem Check only the current interactive session.
powershell.exe -NoProfile -Command "$sid=(Get-Process -Id $PID).SessionId; if(Get-Process -Name 'TabletMonitor','TabletMonitor-0.2.3-win-x64' -ErrorAction SilentlyContinue | Where-Object {$_.SessionId -eq $sid}){exit 2}else{exit 0}"
if errorlevel 1 (
    echo Exit the existing TabletMonitor application first.
    pause
    exit /b 2
)
set "DOTNET_STARTUP_HOOKS=%HOOK%"
pushd "%~dp0" || exit /b 3
start "" "%APP%"
if errorlevel 1 (
    echo Failed to start TabletMonitor.
    popd
    pause
    exit /b 3
)
popd
exit /b 0
:missing_exe
echo ERROR: TabletMonitor executable not found.
echo Directory: "%~dp0"
pause
exit /b 1
:missing_dll
echo ERROR: TabletMonitorLockFix.dll not found.
pause
exit /b 1
