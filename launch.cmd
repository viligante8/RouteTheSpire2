@echo off
cd /d "%~dp0"

echo === STS2 Overlay Clone ===
echo.

REM Kill stale instances
for /f "tokens=5" %%a in ('netstat -ano 2^>nul ^| findstr :19999') do taskkill /F /PID %%a >nul 2>&1
taskkill /F /FI "WINDOWTITLE eq STS2 Overlay*" >nul 2>&1
timeout /t 1 /nobreak >nul

REM Start scry server
echo Starting engine...
start "STS2-Engine" /MIN cmd /c "node overlay.mjs"
set tries=0
:wait
timeout /t 2 /nobreak >nul
powershell -Command "try {$r=Invoke-WebRequest 'http://127.0.0.1:19999/positions' -UseBasicParsing -TimeoutSec 2;exit 0}catch{exit 1}" >nul 2>&1
if %ERRORLEVEL% NEQ 0 (
    set /a tries+=1
    if %tries% GEQ 5 (
        echo ERROR: Engine failed to start. Is STS2 running?
        pause
        exit /b 1
    )
    goto wait
)
echo Engine OK.

REM Launch transparent overlay
echo Launching overlay...
start "STS2 Overlay" powershell -ExecutionPolicy Bypass -File "render.ps1"

echo.
echo Overlay active! Green border = working.
echo Close this window to stop.
pause >nul

REM Cleanup
taskkill /F /FI "WINDOWTITLE eq STS2 Overlay*" >nul 2>&1
for /f "tokens=5" %%a in ('netstat -ano 2^>nul ^| findstr :19999') do taskkill /F /PID %%a >nul 2>&1
echo Done.
