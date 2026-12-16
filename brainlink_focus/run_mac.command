#!/bin/bash
cd "$(dirname "$0")"
if [ ! -x .venv/bin/python ]; then
  echo '請先執行 setup_mac.command 安裝環境。'
else
  .venv/bin/python launcher.py
fi
read -r -p '按 Enter 關閉'
