@echo off
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0Build.ps1"
set "RESULT=%ERRORLEVEL%"
pause
exit /b %RESULT%
