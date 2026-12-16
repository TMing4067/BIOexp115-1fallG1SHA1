"""
BCI 飛鏢 — Python → Unity 訊號傳送工具

在你們的分析程式裡：
    from bci_udp import DartsLink
    link = DartsLink()                 # 預設送到 127.0.0.1:5005
    link.gaze(x, y)                    # 視線，x y 皆 0~1，原點在螢幕左上角
    link.focus(0.8)                    # 專注度 0~1（分類器只有兩類就送 0 或 1）
    link.beat()                        # 偵測到 R 波時呼叫一次；也可 link.beat(72) 順便帶 BPM
    link.blink()                       # 偵測到刻意眨眼時呼叫一次
    link.eeg("ok")                     # EEG 狀態（game_bridge.py 每 0.25 秒送一次，顯示在遊戲左下角）
    link.receive()                     # 遊戲回傳的指令，例如 ["calibrate"]（主選單按 E）

直接執行本檔 (python bci_udp.py) 會送出假資料，用來測試 Unity 端是否收得到：
在遊戲中按 7 / 8 / 9 / 0 把對應通道切到「外部 UDP」即可看到效果。
"""
import math
import select
import socket
import time


class DartsLink:
    def __init__(self, host="127.0.0.1", port=5005):
        # 啟動時就解析位址：主機名稱打錯會在這裡報錯，而不是遊戲進行到一半
        self.addr = (socket.gethostbyname(host), port)
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.send_error = None

    def _send(self, text):
        # UDP 掉一個封包沒關係；網路錯誤不能讓呼叫端 (例如 EEG 分析執行緒) 停下來
        try:
            self.sock.sendto(text.encode("utf-8"), self.addr)
            self.send_error = None
        except OSError as exc:
            if self.send_error is None:
                print(f"[DartsLink] 無法送到 {self.addr[0]}:{self.addr[1]}：{exc}", flush=True)
            self.send_error = exc

    def receive(self):
        """遊戲回傳的指令 (例如主選單按 E 送出的 "calibrate")，不會等待；沒有就回傳 []。
        遊戲回覆到本 socket 送出時用的埠，所以至少要先送過一次訊息才收得到。
        只接受來自遊戲位址 (host:port) 的封包。"""
        lines = []
        while True:
            try:
                if not select.select([self.sock], [], [], 0)[0]:
                    break
                data, sender = self.sock.recvfrom(4096)
            except OSError:
                # 尚未送過訊息 (未綁定埠)，或 Windows 回報先前送到未開啟的埠 (ConnectionResetError)
                break
            if sender[:2] == self.addr:
                lines += [l.strip() for l in data.decode("utf-8", "replace").splitlines() if l.strip()]
        return lines

    def gaze(self, x, y):
        """x, y: 0~1，(0,0) = 螢幕左上角。像素座標請先除以螢幕寬高。"""
        self._send(f"gaze {x:.4f} {y:.4f}")

    def focus(self, value):
        self._send(f"focus {float(value):.3f}")

    def beat(self, bpm=None):
        self._send("beat" if bpm is None else f"beat {float(bpm):.1f}")

    def bpm(self, value):
        self._send(f"bpm {float(value):.1f}")

    def blink(self):
        self._send("blink")

    def eeg(self, status, *fields):
        """EEG 狀態，例如 eeg("warming_up", 0.4)、eeg("calibrating", "Relax", 0.35, "ok")、
        eeg("calibrated", "ok")。數字以小數點格式送出。"""
        parts = [status] + [f"{f:.3f}" if isinstance(f, float) else str(f) for f in fields]
        self._send("eeg " + " ".join(parts))


if __name__ == "__main__":
    link = DartsLink()
    print("傳送假資料到 127.0.0.1:5005，Ctrl+C 結束")
    t0 = time.time()
    next_beat = t0
    next_blink = t0 + 4.0
    while True:
        t = time.time() - t0
        # 視線繞著畫面中心畫圈
        link.gaze(0.5 + 0.12 * math.cos(t * 0.8), 0.5 + 0.2 * math.sin(t * 0.8))
        # 專注度在 0~1 之間緩慢起伏
        link.focus(0.5 + 0.5 * math.sin(t * 0.4))
        now = time.time()
        if now >= next_beat:           # 心率在 65~105 之間變化
            bpm = 85 + 20 * math.sin(t * 0.2)
            link.beat()
            next_beat = now + 60.0 / bpm
        if now >= next_blink:          # 每 4 秒眨眼一次
            link.blink()
            next_blink = now + 4.0
        time.sleep(1 / 60)
