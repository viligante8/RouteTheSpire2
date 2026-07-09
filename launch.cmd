@echo off
REM Same as launch.vbs but with a brief console confirmation.
cd /d "%~dp0"
wscript launch.vbs
echo Tray app started. Right-click the gold circle icon in the system tray.
timeout /t 3 >nul
