@echo off
chcp 65001 >nul
cd /d "%~dp0"
if not exist .venv\Scripts\python.exe goto missing
.venv\Scripts\python.exe launcher.py
pause
exit /b
:missing
echo 請先執行 setup_windows.cmd 安裝環境。
pause
exit /b 1
