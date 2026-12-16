#!/bin/bash
cd -- "$(dirname -- "$0")" || exit 1
printf 'ECG to Unity\n1. Arduino ECG via serial port\n2. Simulated ECG\n3. UDP monitor\n4. List serial ports\n5. AD3 live ECG\n6. List AD3 devices\n'
read -r -p 'Choose 1 - 6: ' ecg_choice
case "$ecg_choice" in
  1) read -r -p 'Serial port, e.g. /dev/cu.usbmodem1101: ' ecg_port
     python3 run.py --source serial --serial-port "$ecg_port" ;;
  2) python3 run.py --source simulate ;;
  3) python3 tools/udp_monitor.py ;;
  4) python3 run.py --list-ports ;;
  5) python3 run.py --source ad3 ;;
  6) python3 run.py --list-devices ;;
  *) printf 'No mode selected.\n' ;;
esac
read -r -p 'Press Enter to close…' ecg_finish
