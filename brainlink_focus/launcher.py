"""Small interactive entry point shared by the Mac and Windows launchers."""
from pathlib import Path
import re
import subprocess
import sys

from brainlink.acquisition import find_brainlink_port, ports

ROOT = Path(__file__).resolve().parent

REASONS = {'in use by another program': '被其他程式占用（例如 115-1_brainlink.exe），請先關閉',
           'no data': '沒有資料'}


def ask_port():
    """自動偵測 BrainLink 的藍牙序列埠；找不到時說明原因，可重試或手動選擇。"""
    while True:
        print('自動偵測 BrainLink（逐一監聽各序列埠，每個約 3～8 秒）…', flush=True)
        port, report = find_brainlink_port(progress=lambda t: print(t, flush=True))
        if port:
            print(f'找到 BrainLink：{port}', flush=True)
            return port
        print('找不到正在傳送資料的 BrainLink：')
        for p, detail in report:
            print(f'  {p}：{REASONS.get(detail, detail)}')
        print('請確認頭戴已開機（指示燈亮）、已在 Windows 藍牙設定中配對，且沒有其他程式正在使用它。')
        available = ports()
        for i, p in enumerate(available, 1):
            print(f'{i}. {p["port"]} — {p["description"]}')
        text = input('直接按 Enter 重新偵測，或輸入連接埠編號／名稱手動指定：').strip()
        if text:
            return available[int(text) - 1]['port'] if text.isdigit() and 1 <= int(text) <= len(available) else text


def game_args(port):
    """BrainLink → 專注／放鬆 → Unity 飛鏢遊戲。每位玩家一個校正檔 players/<名稱>.json。"""
    bridge = [sys.executable, str(ROOT / 'game_bridge.py')]
    if not port:
        # 沒有裝置：重播 S09 的 放鬆／專注／放鬆／專注，校正各 15 秒（不寫入任何玩家的校正檔）
        rounds = [ROOT / f'data/training/S09/S09_{c}_{r}.txt' for c, r in ((1, 1), (2, 1), (1, 2), (2, 2))]
        return bridge + ['--calibrate', '--calibration-seconds', '15', '--replay', *map(str, rounds)]
    name = re.sub(r'[^\w-]', '', input('玩家名稱（英數字，例如 p1）：').strip()) or 'player'
    calibration = ROOT / 'players' / f'{name}.json'
    args = bridge + ['--port', port, '--calibration', str(calibration)]
    if not calibration.exists() or input(f'已有 {calibration.name}，重新校正？[y/N]：').strip().lower() == 'y':
        args.append('--calibrate')
    return args


def run_child(args):
    """Ctrl+C 也會送到子程式；讓它自己收尾（送出 eeg stopped、寫完紀錄檔），最多等 15 秒。"""
    child = subprocess.Popen(args, cwd=ROOT)
    try:
        return child.wait()
    except KeyboardInterrupt:
        try:
            return child.wait(timeout=15)
        except (subprocess.TimeoutExpired, KeyboardInterrupt):
            child.kill()
            raise


def main():
    print('\nBrainLink Lite · MLP 即時狀態（飛鏢遊戲現在會自己啟動 EEG 程式，玩遊戲不必選 4）'
          '\n1. 連接 BrainLink Lite\n2. 重播範例（不用裝置）\n3. 檢查解析套件（不用裝置）'
          '\n4. 連接遊戲：BrainLink → 專注度 → Unity 飛鏢\n5. 連接遊戲：重播範例（不用裝置）')
    choice = input('請選擇 [1/2/3/4/5]：').strip()
    args = [sys.executable, str(ROOT / 'realtime.py')]
    if choice in ('4', '5'):
        args = game_args(ask_port() if choice == '4' else None)
        print('連上後再在 Unity 按 Play（遊戲偵測到這個程式就不會自己再啟動一份，並自動改用外部專注度）。'
              '本機畫面 http://127.0.0.1:8765；按 Ctrl+C 結束。', flush=True)
        return run_child(args)
    if choice == '1':
        args += ['--port', ask_port(), '--keep-open']
    elif choice == '2':
        args += ['--replay', str(ROOT / 'data/training/S01/S01_2_1.txt'), '--keep-open']
    elif choice == '3':
        args += ['--check-sdk']
    else:
        raise ValueError('請選擇 1～5')
    if choice in ('1', '2'):
        print('啟動後請用瀏覽器開啟 http://127.0.0.1:8765；按 Ctrl+C 結束。', flush=True)
    return run_child(args)


if __name__ == '__main__':
    try:
        sys.exit(main())
    except (ValueError, KeyboardInterrupt) as exc:
        print(str(exc))
        sys.exit(1)
