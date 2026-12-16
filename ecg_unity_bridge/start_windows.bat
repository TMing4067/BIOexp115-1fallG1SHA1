@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo ECG to Unity
echo 1. Arduino ECG via COM port
echo 2. Simulated ECG - no hardware
echo 3. UDP monitor - close Unity receiver first
echo 4. List serial ports
echo 5. AD3 live ECG
echo 6. List AD3 devices
set /p ecg_choice=Choose 1 - 6: 
if "%ecg_choice%"=="1" (
  set /p ecg_port=Serial port, e.g. COM5 or auto: 
  call py -3 run.py --source serial --serial-port "%ecg_port%"
)
if "%ecg_choice%"=="2" py -3 run.py --source simulate
if "%ecg_choice%"=="3" py -3 tools/udp_monitor.py
if "%ecg_choice%"=="4" py -3 run.py --list-ports
if "%ecg_choice%"=="5" py -3 run.py --source ad3
if "%ecg_choice%"=="6" py -3 run.py --list-devices
pause
