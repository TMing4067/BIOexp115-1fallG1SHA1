@echo off
chcp 65001 >nul
cd /d "%~dp0"
py -3.11 -c "import platform,struct; assert platform.machine().lower() in ('amd64','x86_64') and struct.calcsize('P')==8, '需要 x64 Python 3.11'"
if errorlevel 1 goto failed
if not exist .venv\Scripts\python.exe py -3.11 -m venv .venv
if errorlevel 1 goto failed
.venv\Scripts\python.exe -m pip install -r requirements.txt
if errorlevel 1 goto failed
.venv\Scripts\python.exe realtime.py --check-sdk
if errorlevel 1 goto failed
echo 安裝完成，請執行 run_windows.cmd
pause
exit /b 0
:failed
echo 安裝失敗，請確認已安裝 Python 3.11 x64，並檢查上方訊息。
pause
exit /b 1
