@echo off
setlocal
cd /d "%~dp0"

set "PY=.venv\Scripts\python.exe"
if not exist "%PY%" (
    echo [INFO] .venv not found. Please run setup_windows.cmd first, or falling back to system python...
    set "PY=python"
)

echo ==================================================
echo   BCI Darts - Webcam Hand Tracking Bridge
echo ==================================================
echo   1. Start Webcam Hand Tracking (default camera 0)
echo   2. Start Webcam Hand Tracking (margin=0.12, easier corners)
echo   3. Simulate Mode (no camera needed, test UDP -^> Unity)
echo ==================================================
set /p "CHOICE=Select [1-3, default 1]: "
if "%CHOICE%"=="" set "CHOICE=1"

if "%CHOICE%"=="1" (
    "%PY%" hand_bridge.py --camera 0
) else if "%CHOICE%"=="2" (
    "%PY%" hand_bridge.py --camera 0 --margin 0.12
) else if "%CHOICE%"=="3" (
    "%PY%" hand_bridge.py --simulate
) else (
    echo Invalid choice.
)
pause
