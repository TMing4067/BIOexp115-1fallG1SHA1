#!/bin/bash
set -e
cd "$(dirname "$0")"
PYTHON_BIN="${BRAINLINK_PYTHON:-python3.11}"
if ! command -v "$PYTHON_BIN" >/dev/null 2>&1; then
  PYTHON_BIN=python3
fi
"$PYTHON_BIN" -c 'import sys,platform; assert sys.version_info[:2]==(3,11) and platform.machine()=="arm64", "需要 ARM64 Python 3.11（M 系列 Mac）"'
if [ ! -d .venv ]; then
  "$PYTHON_BIN" -m venv .venv
fi
.venv/bin/python -m pip install -r requirements.txt
.venv/bin/python realtime.py --check-sdk
echo '安裝完成，請執行 run_mac.command'
read -r -p '按 Enter 關閉'
