#!/usr/bin/env python3
"""Run this instead of Unity to inspect loopback UDP messages."""
import argparse
import json
import socket
import time


def main():
    p = argparse.ArgumentParser(description="顯示 ECG 程式送出的本機 UDP 訊息（與 Unity 擇一使用）")
    p.add_argument("--port", type=int, default=5005)
    p.add_argument("--duration", type=float, default=0, help="秒；0 表示持續接收")
    args = p.parse_args()
    if not 1 <= args.port <= 65535 or args.duration < 0:
        p.error("port 必須為 1～65535，duration >= 0")
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
        sock.bind(("127.0.0.1", args.port))
        sock.settimeout(0.25)
        print(f"正在接收 127.0.0.1:{args.port}。Ctrl+C 停止。", flush=True)
        begin = time.monotonic()
        while args.duration == 0 or time.monotonic() - begin < args.duration:
            try:
                data, _ = sock.recvfrom(8192)
                packet = json.loads(data)
                print(json.dumps(packet, ensure_ascii=False), flush=True)
            except socket.timeout:
                pass
            except (UnicodeDecodeError, ValueError):
                print("忽略非 JSON 封包", flush=True)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        pass
    except OSError as exc:
        raise SystemExit(f"無法監聽：{exc}。請確認 Unity 或另一個監聽工具未占用此連接埠。")
